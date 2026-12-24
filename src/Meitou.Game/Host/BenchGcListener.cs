using System.Buffers.Binary;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace Meitou.Game.Host;

/// <summary>
/// The play benchmark's view of the garbage collector (PlayBench), from the runtime's own events in process: the allocation samples by type
/// (one about every 100 KB allocated, so each stands for about 100 KB), and every collection's generation, reason and pause (the runtime suspended to
/// restarted). Started and stopped around the script; read after.
/// </summary>
sealed class BenchGcListener : EventListener
{
    #region Core tracking

    /// <summary>
    /// A collection: when the runtime was suspended for it (ms, <see cref="NowMs"/>'s clock), its generation and reason, and the pause until
    /// restarted (ms).
    /// </summary>
    public readonly record struct Collection(double AtMs, int Generation, int Reason, double PauseMs);

    /// <summary>
    /// Accumulated travel-window allocation sample totals for one type.
    /// </summary>
    readonly record struct TravelSample(long Bytes, long LohBytes, int Count);

    /// <summary>
    /// Guards the samples and collections: the runtime's events arrive on its own thread.
    /// </summary>
    readonly object _gate = new();
    /// <summary>
    /// The bytes allocated by type name, summed from the allocation samples.
    /// </summary>
    readonly Dictionary<string, long> _allocated = [];
    /// <summary>
    /// Travel-window-only allocation samples by type name when <c>MEITOU_ALLOC_TRACE=1</c> is set.
    /// </summary>
    readonly Dictionary<string, TravelSample> _travelAllocated = [];
    /// <summary>
    /// The collections, in order.
    /// </summary>
    readonly List<Collection> _collections = [];
    /// <summary>
    /// When the runtime was last suspended (ms); -1 when no suspension is open.
    /// </summary>
    double _suspendAt = -1;
    /// <summary>
    /// The generation and reason of the collection in progress; -1 when none.
    /// </summary>
    int _depth = -1, _reason = -1;
    /// <summary>
    /// Whether the travel-only allocation window is currently active.
    /// </summary>
    bool _travelActive;
    /// <summary>
    /// Start and end timestamps (ms on <see cref="NowMs"/>) of the travel-only allocation window.
    /// </summary>
    double _travelStartedMs, _travelStoppedMs;
    /// <summary>
    /// When the listener started, the clock's zero.
    /// </summary>
    readonly DateTime _started = DateTime.UtcNow;

    /// <summary>
    /// Milliseconds since the listener started (the collections' <see cref="Collection.AtMs"/>).
    /// </summary>
    public double NowMs => (DateTime.UtcNow - _started).TotalMilliseconds;

    protected override void OnEventSourceCreated(EventSource source)
    {
        // The GC keyword (1) at verbose level brings the allocation ticks too.
        if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Verbose, (EventKeywords)1);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        lock (_gate)
        {
            switch (e.EventName)
            {
                case "GCAllocationTick_V4" or "GCAllocationTick_V3" or "GCAllocationTick_V2":
                    var names = e.PayloadNames;
                    string type = names is not null && names.IndexOf("TypeName") is var t and >= 0 ? e.Payload![t] as string ?? "?" : "?";
                    long amount = names is not null && names.IndexOf("AllocationAmount64") is var a and >= 0
                        ? Convert.ToInt64(e.Payload![a]) : 100_000;
                    _allocated[type] = _allocated.GetValueOrDefault(type) + amount;
                    if (_travelActive)
                    {
                        int kind = names is not null && names.IndexOf("AllocationKind") is var k and >= 0
                            ? Convert.ToInt32(e.Payload![k]) : 0;
                        var prev = _travelAllocated.GetValueOrDefault(type);
                        _travelAllocated[type] = new TravelSample(
                            prev.Bytes + amount,
                            prev.LohBytes + (kind == 1 ? amount : 0),
                            prev.Count + 1);
                    }
                    break;
                case "GCSuspendEEBegin_V1":
                    _suspendAt = Ms(e);
                    break;
                case "GCStart_V2" or "GCStart_V1" or "GCStart":
                    _depth = Payload<int>(e, "Depth");
                    _reason = Payload<int>(e, "Reason");
                    break;
                case "GCRestartEEEnd_V1" when _suspendAt >= 0:
                    if (_depth >= 0) _collections.Add(new Collection(_suspendAt, _depth, _reason, Ms(e) - _suspendAt));
                    (_suspendAt, _depth, _reason) = (-1, -1, -1);
                    break;
            }
        }
    }

    /// <summary>
    /// The event's own time (the runtime's events reach the listener in batches, later), in this clock.
    /// </summary>
    double Ms(EventWrittenEventArgs e) => (e.TimeStamp.ToUniversalTime() - _started).TotalMilliseconds;

    /// <summary>
    /// A payload field of an event by name, converted to <typeparamref name="T"/>; default when the event has no such field.
    /// </summary>
    static T Payload<T>(EventWrittenEventArgs e, string name) =>
        e.PayloadNames is { } n && n.IndexOf(name) is var i and >= 0 ? (T)Convert.ChangeType(e.Payload![i]!, typeof(T)) : default!;

    /// <summary>
    /// A copy of the allocations and collections so far.
    /// </summary>
    public (Dictionary<string, long> Allocated, List<Collection> Collections) Take()
    {
        lock (_gate) return (new(_allocated), [.. _collections]);
    }

    #endregion

    #region Travel allocation trace

    /// <summary>
    /// Whether travel-only allocation tracing is requested via <c>MEITOU_ALLOC_TRACE=1</c>.
    /// </summary>
    internal static bool AllocTraceEnabled => Environment.GetEnvironmentVariable("MEITOU_ALLOC_TRACE") == "1";

    /// <summary>
    /// Active EventPipe IPC socket used for capturing travel-only allocation stacks; null when inactive.
    /// </summary>
    Socket? _pipeSocket;

    /// <summary>
    /// Background task streaming the travel EventPipe session to <see cref="_tracePath"/>.
    /// </summary>
    Task? _pipeTask;

    /// <summary>
    /// Diagnostic socket path and EventPipe session id for the active travel trace.
    /// </summary>
    string? _diagSockPath, _tracePath;

    /// <summary>
    /// EventPipe session handle returned by <c>CollectTracing2</c>.
    /// </summary>
    ulong _pipeSessionId;

    /// <summary>
    /// Cached formatted report produced at the end of the travel window.
    /// </summary>
    string? _travelReport;

    /// <summary>
    /// Resets and begins travel-only allocation sampling (and EventPipe stack capture when available).
    /// </summary>
    internal void BeginTravelTrace()
    {
        if (!AllocTraceEnabled) return;

        lock (_gate)
        {
            _travelAllocated.Clear();
            _travelStartedMs = NowMs;
            _travelStoppedMs = _travelStartedMs;
            _travelActive = true;
            _travelReport = null;
        }
        StartEventPipeCapture();
    }

    /// <summary>
    /// Ends travel-only allocation sampling, decodes captured EventPipe stacks, and prints Top 25 types + Top 20 stacks.
    /// </summary>
    internal void EndTravelTrace()
    {
        if (!AllocTraceEnabled) return;

        bool wasActive;
        lock (_gate)
        {
            wasActive = _travelActive;
            _travelActive = false;
            if (wasActive) _travelStoppedMs = NowMs;
        }
        if (!wasActive && _pipeSocket is null) return;

        string stackSection = StopAndDecodeEventPipe();
        _travelReport = BuildTravelReport(stackSection);
        Console.WriteLine(_travelReport);
    }

    /// <summary>
    /// Returns the formatted travel-only allocation trace report, or empty if tracing was not run.
    /// </summary>
    internal string FormatTravelTrace() => _travelReport ?? "";

    /// <summary>
    /// Opens an in-process EventPipe IPC session (<c>GC</c> + <c>JIT</c>) for the travel window only.
    /// </summary>
    void StartEventPipeCapture()
    {
        try
        {
            int pid = Environment.ProcessId;
            var matches = Directory.GetFiles("/tmp", $"dotnet-diagnostic-{pid}-*-socket");
            if (matches.Length == 0) return;

            _diagSockPath = matches[0];
            _tracePath = Path.Combine(Path.GetTempPath(), $"meitou-travel-alloc-{pid}.nettrace");
            var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(_diagSockPath));
            byte[] req = BuildCollectTracing2Request();
            client.Send(req);

            byte[] hdr = ReadExact(client, 20);
            ushort sz = BinaryPrimitives.ReadUInt16LittleEndian(hdr.AsSpan(14, 2));
            byte[] payload = ReadExact(client, sz - 20);
            if (hdr[16] != 0xFF || hdr[17] != 0x00 || payload.Length < 8)
            {
                client.Dispose();
                return;
            }

            _pipeSessionId = BinaryPrimitives.ReadUInt64LittleEndian(payload);
            _pipeSocket = client;
            string outPath = _tracePath;
            _pipeTask = Task.Run(() =>
            {
                using var fs = File.Create(outPath);
                byte[] buf = new byte[65536];
                int n;
                while ((n = client.Receive(buf)) > 0) fs.Write(buf, 0, n);
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"bench     travel alloc stack capture skipped: {ex.Message}");
            _pipeSocket?.Dispose();
            _pipeSocket = null;
        }
    }

    /// <summary>
    /// Stops the EventPipe IPC session, decodes captured <c>GCAllocationTick</c> stacks, and deletes the temp trace.
    /// </summary>
    string StopAndDecodeEventPipe()
    {
        if (_pipeSocket is null || _diagSockPath is null || _tracePath is null) return "";

        try
        {
            using (var stop = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                stop.Connect(new UnixDomainSocketEndPoint(_diagSockPath));
                byte[] req = new byte[28];
                Encoding.ASCII.GetBytes("DOTNET_IPC_V1\0").CopyTo(req, 0);
                BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(14, 2), 28);
                req[16] = 0x02;
                req[17] = 0x01;
                BinaryPrimitives.WriteUInt64LittleEndian(req.AsSpan(20, 8), _pipeSessionId);
                stop.Send(req);
                _ = ReadExact(stop, 20);
            }
            _pipeTask?.Wait(TimeSpan.FromSeconds(15));
            _pipeSocket.Dispose();
            _pipeSocket = null;

            if (!File.Exists(_tracePath)) return "";
            return DecodeTopStacks(File.ReadAllBytes(_tracePath));
        }
        catch (Exception ex)
        {
            return $"\nTravel EventPipe stack decode failed: {ex.Message}\n";
        }
        finally
        {
            _pipeSocket?.Dispose();
            _pipeSocket = null;
            _pipeTask = null;
            try
            {
                if (_tracePath is not null && File.Exists(_tracePath)) File.Delete(_tracePath);
            }
            catch
            {
                // Best-effort temp file cleanup.
            }
        }
    }

    /// <summary>
    /// Builds the <c>DOTNET_IPC_V1</c> <c>CollectTracing2</c> payload enabling <c>GC</c> (0x1) and <c>JIT</c> (0x10) with rundown.
    /// </summary>
    static byte[] BuildCollectTracing2Request()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.Unicode, leaveOpen: true);
        bw.Write(Encoding.ASCII.GetBytes("DOTNET_IPC_V1\0"));
        bw.Write((ushort)0);
        bw.Write((byte)0x02);
        bw.Write((byte)0x03);
        bw.Write((ushort)0);
        bw.Write((uint)128);
        bw.Write((uint)1);
        bw.Write((byte)1);
        bw.Write((uint)2);
        WriteProvider(bw, 0x1, 5);
        WriteProvider(bw, 0x10, 5);
        byte[] buf = ms.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(14, 2), (ushort)buf.Length);
        return buf;

        static void WriteProvider(BinaryWriter w, ulong keywords, uint level)
        {
            const string provider = "Microsoft-Windows-DotNETRuntime";
            w.Write(keywords);
            w.Write(level);
            w.Write((uint)(provider.Length + 1));
            w.Write(Encoding.Unicode.GetBytes(provider));
            w.Write((ushort)0);
            w.Write((uint)0);
        }
    }

    /// <summary>
    /// Reads <paramref name="count"/> bytes from <paramref name="socket"/>.
    /// </summary>
    static byte[] ReadExact(Socket socket, int count)
    {
        byte[] buf = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = socket.Receive(buf, read, count - read, SocketFlags.None);
            if (n <= 0) throw new EndOfStreamException("Diagnostic IPC socket closed.");
            read += n;
        }
        return buf;
    }

    /// <summary>
    /// Builds the combined Top 25 types + Top 20 stacks report for the travel window.
    /// </summary>
    string BuildTravelReport(string stackSection)
    {
        Dictionary<string, TravelSample> snapshot;
        double seconds;
        lock (_gate)
        {
            snapshot = new(_travelAllocated);
            seconds = Math.Max((_travelStoppedMs - _travelStartedMs) / 1000.0, 0.001);
        }

        var ci = CultureInfo.InvariantCulture;
        long totalBytes = snapshot.Values.Sum(v => v.Bytes);
        long lohBytes = snapshot.Values.Sum(v => v.LohBytes);
        int totalCount = snapshot.Values.Sum(v => v.Count);
        var sb = new StringBuilder();
        sb.Append(ci, $"\n## Travel-only allocation trace ({seconds:0.1} s)\n\n");
        sb.Append(ci, $"- Sampled total: {totalBytes / 1048576.0:0.1} MB ({totalBytes / 1048576.0 / seconds:0.1} MB/s), "
            + $"{totalCount} ticks, LOH {lohBytes / 1048576.0:0.1} MB.\n\n");
        sb.Append("Top 25 allocating types during `travel`:\n\n| type | MB | LOH MB | share | samples |\n|---|---|---|---|---|\n");
        foreach (var (type, sample) in snapshot.OrderByDescending(kv => kv.Value.Bytes).Take(25))
        {
            sb.Append(ci, $"| `{type}` | {sample.Bytes / 1048576.0:0.00} | {sample.LohBytes / 1048576.0:0.00} | "
                + $"{100.0 * sample.Bytes / Math.Max(totalBytes, 1):0.1}% | {sample.Count} |\n");
        }
        sb.Append(stackSection);
        return sb.ToString();
    }

    /// <summary>
    /// Decodes a NetTrace buffer and formats the Top 20 allocating managed call stacks.
    /// </summary>
    static string DecodeTopStacks(byte[] data)
    {
        if (data.Length < 64) return "";
        int pos = 8;
        pos += 4 + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
        var objs = new List<string> { "Trace", "TraceType" };
        pos += 11;
        int traceNameLen = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
        pos += 4 + traceNameLen + 1 + 48 + 1;

        var meta = new Dictionary<uint, (string Provider, uint EventId, uint Version)>();
        var stacks = new Dictionary<uint, ulong[]>();
        var methods = new List<(ulong Start, ulong End, string Name)>();
        var allocs = new List<(uint StackId, string TypeName, long Amount, bool IsLoh)>();

        while (pos < data.Length)
        {
            byte tag = data[pos++];
            if (tag == 0x01 || tag == 0x06) continue;
            if (tag != 0x05) break;
            objs.Add("b");
            byte bt = data[pos++];
            string btype;
            if (bt == 0x05)
            {
                pos += 9;
                int nl = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
                btype = Encoding.UTF8.GetString(data, pos + 4, nl);
                pos += 4 + nl + 1;
                objs.Add(btype);
            }
            else if (bt == 0x04)
            {
                btype = objs[BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos))];
                pos += 4;
            }
            else
            {
                break;
            }

            int blockSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos));
            pos += 4;
            pos += (4 - (pos & 3)) & 3;
            if (pos + blockSize > data.Length) break;
            var span = data.AsSpan(pos, blockSize);
            pos += blockSize;
            if (pos < data.Length && data[pos] == 0x06) pos++;

            if (btype == "MetadataBlock") ParseMetadataBlock(span, meta);
            else if (btype == "StackBlock") ParseStackBlock(span, stacks);
            else if (btype == "EventBlock") ParseEventBlock(span, meta, methods, allocs);
        }

        if (allocs.Count == 0) return "";
        var sortedMethods = methods.OrderBy(m => m.Start).ToArray();
        var grouped = new Dictionary<string, (long Bytes, long LohBytes, int Count, Dictionary<string, long> Types)>();
        foreach (var (stackId, typeName, amount, isLoh) in allocs)
        {
            string stackKey = FormatManagedStack(stackId, stacks, sortedMethods);
            if (!grouped.TryGetValue(stackKey, out var entry))
                entry = (0, 0, 0, []);
            entry.Bytes += amount;
            if (isLoh) entry.LohBytes += amount;
            entry.Count++;
            entry.Types[typeName] = entry.Types.GetValueOrDefault(typeName) + amount;
            grouped[stackKey] = entry;
        }

        var ci = CultureInfo.InvariantCulture;
        long total = allocs.Sum(a => a.Amount);
        var sb = new StringBuilder();
        sb.Append(ci, $"\nTop 20 allocating call stacks during `travel` ({allocs.Count} EventPipe samples, {total / 1048576.0:0.1} MB):\n\n");
        int rank = 1;
        foreach (var (stackKey, entry) in grouped.OrderByDescending(kv => kv.Value.Bytes).Take(20))
        {
            string topTypes = string.Join(", ", entry.Types.OrderByDescending(t => t.Value).Take(3)
                .Select(t => string.Create(ci, $"{t.Key} ({t.Value / 1048576.0:0.00} MB)")));
            sb.Append(ci, $"### #{rank++}: {entry.Bytes / 1048576.0:0.00} MB ({100.0 * entry.Bytes / Math.Max(total, 1):0.1}%, "
                + $"LOH {entry.LohBytes / 1048576.0:0.00} MB, {entry.Count} samples) — {topTypes}\n```\n{stackKey}\n```\n\n");
        }
        return sb.ToString();
    }

    /// <summary>
    /// Parses a NetTrace <c>MetadataBlock</c> into event metadata descriptors.
    /// </summary>
    static void ParseMetadataBlock(ReadOnlySpan<byte> span, Dictionary<uint, (string Provider, uint EventId, uint Version)> meta)
    {
        ParseEventRecords(span, (_, payload, _) =>
        {
            int o = 0;
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(payload[o..]); o += 4;
            string prov = ReadUtf16Z(payload, ref o);
            uint evId = BinaryPrimitives.ReadUInt32LittleEndian(payload[o..]); o += 4;
            _ = ReadUtf16Z(payload, ref o);
            uint version = 0;
            if (o + 12 <= payload.Length)
            {
                o += 8;
                version = BinaryPrimitives.ReadUInt32LittleEndian(payload[o..]);
            }
            meta[id] = (prov, evId, version);
        });
    }

    /// <summary>
    /// Parses a NetTrace <c>StackBlock</c> into stack-id-to-IP-array entries.
    /// </summary>
    static void ParseStackBlock(ReadOnlySpan<byte> span, Dictionary<uint, ulong[]> stacks)
    {
        uint firstId = BinaryPrimitives.ReadUInt32LittleEndian(span);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(span[4..]);
        int o = 8;
        for (uint i = 0; i < count && o + 4 <= span.Length; i++)
        {
            int sz = BinaryPrimitives.ReadInt32LittleEndian(span[o..]);
            o += 4;
            if (sz < 0 || o + sz > span.Length) break;
            int n = sz / 8;
            var ips = new ulong[n];
            for (int k = 0; k < n; k++) ips[k] = BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(o + k * 8, 8));
            o += sz;
            stacks[firstId + i] = ips;
        }
    }

    /// <summary>
    /// Parses a NetTrace <c>EventBlock</c> for allocation ticks and JIT/rundown method symbols.
    /// </summary>
    static void ParseEventBlock(
        ReadOnlySpan<byte> span,
        Dictionary<uint, (string Provider, uint EventId, uint Version)> meta,
        List<(ulong Start, ulong End, string Name)> methods,
        List<(uint StackId, string TypeName, long Amount, bool IsLoh)> allocs)
    {
        ParseEventRecords(span, (metaId, payload, stackId) =>
        {
            if (!meta.TryGetValue(metaId & 0x7FFFFFFF, out var m)) return;
            if (m.Provider == "Microsoft-Windows-DotNETRuntime" && m.EventId == 10 && payload.Length >= 18)
            {
                uint amt = BinaryPrimitives.ReadUInt32LittleEndian(payload[0..]);
                uint kind = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
                long amt64 = amt;
                int po = 18;
                if (m.Version >= 4 && payload.Length >= 28)
                {
                    amt64 = (long)BinaryPrimitives.ReadUInt64LittleEndian(payload[10..]);
                    po = 26;
                }
                string tname = ReadUtf16Z(payload, ref po);
                allocs.Add((stackId, string.IsNullOrEmpty(tname) ? "?" : tname, amt64, kind == 1));
            }
            else if (((m.Provider == "Microsoft-Windows-DotNETRuntime" && m.EventId == 143)
                || (m.Provider == "Microsoft-Windows-DotNETRuntimeRundown" && (m.EventId == 144 || m.EventId == 143)))
                && payload.Length >= 36)
            {
                int po = 16;
                ulong start = BinaryPrimitives.ReadUInt64LittleEndian(payload[po..]); po += 8;
                uint msz = BinaryPrimitives.ReadUInt32LittleEndian(payload[po..]); po += 4;
                po += 8;
                string ns = ReadUtf16Z(payload, ref po);
                string nm = ReadUtf16Z(payload, ref po);
                if (start > 0 && msz > 0)
                    methods.Add((start, start + msz, string.IsNullOrEmpty(ns) ? nm : $"{ns}.{nm}"));
            }
        });
    }

    /// <summary>
    /// Formats up to 10 resolved managed stack frames for <paramref name="stackId"/>.
    /// </summary>
    static string FormatManagedStack(uint stackId, Dictionary<uint, ulong[]> stacks, (ulong Start, ulong End, string Name)[] sortedMethods)
    {
        if (stackId == 0 || !stacks.TryGetValue(stackId, out var ips) || ips.Length == 0) return "<no-stack>";
        var frames = new List<string>(10);
        for (int i = 0; i < ips.Length && frames.Count < 10; i++)
        {
            if (ResolveMethod(sortedMethods, ips[i]) is { } name) frames.Add(name);
        }
        return frames.Count > 0 ? string.Join('\n', frames) : $"<unresolved:{ips.Length}-frames>";
    }

    /// <summary>
    /// Binary-searches sorted JIT/rundown method address ranges for <paramref name="ip"/>.
    /// </summary>
    static string? ResolveMethod((ulong Start, ulong End, string Name)[] methods, ulong ip)
    {
        int lo = 0, hi = methods.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (ip < methods[mid].Start) hi = mid - 1;
            else if (ip >= methods[mid].End) lo = mid + 1;
            else return methods[mid].Name;
        }
        return null;
    }

    /// <summary>
    /// Iterates compressed or uncompressed NetTrace v4 event records in <paramref name="block"/>.
    /// </summary>
    static void ParseEventRecords(ReadOnlySpan<byte> block, Action<uint, ReadOnlySpan<byte>, uint> onEvent)
    {
        int hdrSz = BinaryPrimitives.ReadUInt16LittleEndian(block);
        bool compressed = (BinaryPrimitives.ReadUInt16LittleEndian(block[2..]) & 1) != 0;
        int o = hdrSz;
        uint lastMeta = 0, lastStack = 0, lastLen = 0;
        while (o < block.Length)
        {
            uint metaId, stackId, payloadSize;
            if (!compressed)
            {
                if (o + 80 > block.Length) break;
                o += 4;
                metaId = BinaryPrimitives.ReadUInt32LittleEndian(block[o..]); o += 4;
                o += 28;
                stackId = BinaryPrimitives.ReadUInt32LittleEndian(block[o..]); o += 4;
                o += 40;
                payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(block[o..]); o += 4;
            }
            else
            {
                byte cf = block[o++];
                if ((cf & 1) != 0) lastMeta = ReadVarU32(block, ref o);
                if ((cf & 2) != 0) { _ = ReadVarU32(block, ref o); _ = ReadVarU64(block, ref o); _ = ReadVarU64(block, ref o); }
                if ((cf & 4) != 0) _ = ReadVarU64(block, ref o);
                if ((cf & 8) != 0) lastStack = ReadVarU32(block, ref o);
                _ = ReadVarU64(block, ref o);
                if ((cf & 16) != 0) o += 16;
                if ((cf & 32) != 0) o += 16;
                if ((cf & 128) != 0) lastLen = ReadVarU32(block, ref o);
                metaId = lastMeta;
                stackId = lastStack;
                payloadSize = lastLen;
            }
            if (o + (int)payloadSize > block.Length) break;
            onEvent(metaId, block.Slice(o, (int)payloadSize), stackId);
            o += (int)payloadSize;
        }
    }

    /// <summary>
    /// Reads an unsigned LEB128 32-bit integer from <paramref name="buf"/>.
    /// </summary>
    static uint ReadVarU32(ReadOnlySpan<byte> buf, ref int o)
    {
        uint v = 0;
        int s = 0;
        while (o < buf.Length)
        {
            byte x = buf[o++];
            v |= (uint)(x & 0x7F) << s;
            if ((x & 0x80) == 0) return v;
            s += 7;
        }
        return v;
    }

    /// <summary>
    /// Reads an unsigned LEB128 64-bit integer from <paramref name="buf"/>.
    /// </summary>
    static ulong ReadVarU64(ReadOnlySpan<byte> buf, ref int o)
    {
        ulong v = 0;
        int s = 0;
        while (o < buf.Length)
        {
            byte x = buf[o++];
            v |= (ulong)(x & 0x7F) << s;
            if ((x & 0x80) == 0) return v;
            s += 7;
        }
        return v;
    }

    /// <summary>
    /// Reads a NUL-terminated UTF-16LE string from <paramref name="buf"/>.
    /// </summary>
    static string ReadUtf16Z(ReadOnlySpan<byte> buf, ref int o)
    {
        int start = o;
        while (o + 1 < buf.Length && (buf[o] != 0 || buf[o + 1] != 0)) o += 2;
        string s = Encoding.Unicode.GetString(buf[start..o]);
        if (o + 1 < buf.Length) o += 2;
        return s;
    }

    #endregion
}