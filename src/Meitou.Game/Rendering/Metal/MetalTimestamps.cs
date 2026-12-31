using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using SharpMetal.Foundation;
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// Per-frame GPU timestamps on Metal backed by per-slot <see cref="MTLCounterSampleBuffer"/>s (<see cref="MTLCounterSamplingPoint.AtStageBoundary"/>).
/// Apple Silicon TBDR GPUs sample counters at encoder stage boundaries rather than mid-render-pass draws, so <see cref="MetalCommandList"/> attaches
/// start/end counter samples to each render, compute and blit pass descriptor and maps <see cref="QuerySlot"/> timestamps onto those boundaries.
/// Devices or OS versions without timestamp counter support fall back cleanly to no-op (<see cref="Enabled"/> false). Render thread only.
/// </summary>
sealed unsafe class MetalTimestamps : IGpuTimestamps, IDisposable
{
    #region State

    /// <summary>
    /// Maximum query slots handed out per frame slot (matches Vulkan's <see cref="QueryArena.Capacity"/>).
    /// </summary>
    public const uint Capacity = 4096;

    /// <summary>
    /// Hardware counter sample slots per frame ring buffer (2048 × 8 B = 16 KB per ring slot).
    /// </summary>
    const int SampleCapacity = 2048;

    /// <summary>
    /// Metal's <c>MTLCounterDontSample</c> sentinel for an unused stage-boundary sample attachment slot.
    /// </summary>
    internal const ulong CounterDontSample = ulong.MaxValue;

    /// <summary>
    /// Distinct command-list streams tracked per frame (0 = main scene commands, 1 = separate pre-frame commands).
    /// </summary>
    const int StreamCount = 2;

    /// <summary>
    /// Selector for <c>-[MTLDevice sampleTimestamps:gpuTimestamp:]</c>, used for CPU/GPU clock calibration and stale-sample filtering.
    /// </summary>
    static readonly Selector SampleTimestamps = new("sampleTimestamps:gpuTimestamp:");

    /// <summary>
    /// Selector for <c>-[NSData bytes]</c> on the buffer returned by <see cref="MTLCounterSampleBuffer.ResolveCounterRange"/>.
    /// </summary>
    static readonly Selector NsDataBytes = new("bytes");

    /// <summary>
    /// Selector for <c>-[NSData length]</c> on the buffer returned by <see cref="MTLCounterSampleBuffer.ResolveCounterRange"/>.
    /// </summary>
    static readonly Selector NsDataLength = new("length");

    /// <summary>
    /// One query slot's mapping onto hardware counter sample indices within its frame slot's <see cref="MTLCounterSampleBuffer"/>.
    /// </summary>
    struct QueryBinding
    {
        /// <summary>
        /// An unbound query slot (neither primary nor fallback sample assigned).
        /// </summary>
        public static readonly QueryBinding Empty = new() { PrimaryA = -1, PrimaryB = -1, FallbackStart = -1 };

        /// <summary>
        /// First hardware sample index for this query (-1 when unbound).
        /// </summary>
        public int PrimaryA;

        /// <summary>
        /// Optional second hardware sample index (e.g. render <c>EndOfFragment</c> paired with <c>EndOfVertex</c>; -1 when unused).
        /// </summary>
        public int PrimaryB;

        /// <summary>
        /// Next encoder's start sample index used if both primary samples remained unwritten on an empty encoder (-1 when unused).
        /// </summary>
        public int FallbackStart;

        /// <summary>
        /// Command-list stream id (0 = scene, 1 = pre-frame) for monotonic ordering within a stream.
        /// </summary>
        public byte Stream;
    }

    /// <summary>
    /// The Metal device whose counter sample buffers and timestamp clock are read.
    /// </summary>
    readonly MTLDevice _device;

    /// <summary>
    /// One shared-storage timestamp counter sample buffer per frame ring slot.
    /// </summary>
    readonly MTLCounterSampleBuffer[] _buffers = new MTLCounterSampleBuffer[MetalContext.FrameRingDepth];

    /// <summary>
    /// Frame number recorded into each frame ring slot.
    /// </summary>
    readonly long[] _slotFrame = new long[MetalContext.FrameRingDepth];

    /// <summary>
    /// Number of query slots handed out in each frame ring slot.
    /// </summary>
    readonly int[] _slotQueryCount = new int[MetalContext.FrameRingDepth];

    /// <summary>
    /// Number of hardware counter samples reserved in each frame ring slot.
    /// </summary>
    readonly int[] _slotSampleCount = new int[MetalContext.FrameRingDepth];

    /// <summary>
    /// Device GPU timestamp sampled when each ring slot began recording, rejecting stale counter values left over from earlier frames.
    /// </summary>
    readonly ulong[] _slotMinRaw = new ulong[MetalContext.FrameRingDepth];

    /// <summary>
    /// Frame number whose resolved nanosecond timestamps currently sit in <see cref="_results"/> for each ring slot (0 when none).
    /// </summary>
    readonly long[] _collectedFrame = new long[MetalContext.FrameRingDepth];

    /// <summary>
    /// Resolved nanosecond timestamps per ring slot and query index (0 = not written).
    /// </summary>
    readonly ulong[][] _results = new ulong[MetalContext.FrameRingDepth][];

    /// <summary>
    /// Per-slot mapping from query index to hardware counter sample indices.
    /// </summary>
    readonly QueryBinding[][] _bindings = new QueryBinding[MetalContext.FrameRingDepth][];

    /// <summary>
    /// Calibration baseline from <c>sampleTimestamps:gpuTimestamp:</c> (CPU nanoseconds and matching GPU timestamp).
    /// </summary>
    ulong _calCpu, _calGpu;

    /// <summary>
    /// Nanoseconds per raw GPU counter tick (1.0 exact on Apple Silicon; calibrated dynamically on devices whose GPU counter domain differs).
    /// </summary>
    double _nsPerTick = 1.0;

    /// <summary>
    /// Current open frame's number.
    /// </summary>
    long _frame;

    /// <summary>
    /// Current open frame's ring slot (-1 before the first frame).
    /// </summary>
    int _slot = -1;

    /// <summary>
    /// Query slots handed out so far in the current frame.
    /// </summary>
    int _cursor;

    /// <summary>
    /// Whether <see cref="Dispose"/> has released the counter sample buffers.
    /// </summary>
    bool _disposed;

    /// <summary>
    /// Whether hardware stage-boundary timestamp sampling is active on this device.
    /// </summary>
    internal bool Enabled { get; private set; }

    /// <summary>
    /// How many query slots the current frame has handed out.
    /// </summary>
    public int Count => _cursor;

    /// <summary>
    /// The current frame slot's counter sample buffer (valid only while <see cref="Enabled"/> is true and a frame is open).
    /// </summary>
    internal MTLCounterSampleBuffer CurrentBuffer => _buffers[_slot];

    #endregion

    #region Construction and disposal

    /// <summary>
    /// Creates per-slot timestamp counter sample buffers on <paramref name="device"/> when stage-boundary timestamp counters are supported;
    /// falls back cleanly to no-op otherwise.
    /// </summary>
    public MetalTimestamps(MTLDevice device)
    {
        this._device = device;
        for (int i = 0; i < MetalContext.FrameRingDepth; i++)
        {
            _results[i] = new ulong[Capacity];
            _bindings[i] = new QueryBinding[Capacity];
        }

        Enabled = TryInitBuffers(device);
    }

    /// <summary>
    /// Releases the per-slot counter sample buffers.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        Enabled = false;
        for (int i = 0; i < _buffers.Length; i++)
        {
            if (_buffers[i].NativePtr != IntPtr.Zero) _buffers[i].Dispose();
            _buffers[i] = default;
        }
    }

    /// <summary>
    /// Probes stage-boundary timestamp counter support on <paramref name="device"/> and allocates one shared counter sample buffer per ring slot.
    /// </summary>
    bool TryInitBuffers(MTLDevice device)
    {
        if (device.NativePtr == IntPtr.Zero || !device.SupportsCounterSampling(MTLCounterSamplingPoint.AtStageBoundary))
            return false;

        if (!TryFindTimestampCounterSet(device, out var counterSet)) return false;

        var descriptor = new MTLCounterSampleBufferDescriptor
        {
            CounterSet = counterSet,
            SampleCount = SampleCapacity,
            StorageMode = MTLStorageMode.Shared,
        };
        try
        {
            for (int i = 0; i < MetalContext.FrameRingDepth; i++)
            {
                descriptor.Label = (NSString)$"Meitou timestamps {i}";
                NSError error = default;
                var buffer = device.NewCounterSampleBuffer(descriptor, ref error);
                if (error.NativePtr != IntPtr.Zero || buffer.NativePtr == IntPtr.Zero)
                {
                    for (int j = 0; j < i; j++)
                    {
                        _buffers[j].Dispose();
                        _buffers[j] = default;
                    }

                    return false;
                }

                _buffers[i] = buffer;
            }
        }
        finally
        {
            descriptor.Dispose();
        }

        SampleDeviceTimestamps(out _calCpu, out _calGpu);
        return true;
    }

    /// <summary>
    /// Finds the device's <c>timestamp</c> counter set (<c>MTLCommonCounterSetTimestamp</c>); false when absent.
    /// </summary>
    static bool TryFindTimestampCounterSet(MTLDevice device, out MTLCounterSet found)
    {
        found = default;
        var sets = device.CounterSets;
        if (sets.NativePtr == IntPtr.Zero) return false;

        ulong count = sets.Count;
        for (ulong i = 0; i < count; i++)
        {
            var set = new MTLCounterSet(sets.Object(i));
            if (string.Equals(set.Name.ToString(), "timestamp", StringComparison.OrdinalIgnoreCase))
            {
                found = set;
                return true;
            }
        }

        return false;
    }

    #endregion

    #region Frame lifecycle

    /// <summary>
    /// Starts a new frame in <paramref name="frameSlot"/>: collects the previous completed frame's counter samples for that slot, updates clock
    /// calibration, and resets the slot's cursors.
    /// </summary>
    internal void Begin(int frameSlot, long frameNumber, bool previousCompleted)
    {
        if (Enabled)
        {
            if (previousCompleted) Collect(frameSlot);
            else ClearCollected(frameSlot);

            UpdateCalibration(out ulong minGpu);
            _slotMinRaw[frameSlot] = minGpu;
            _slotSampleCount[frameSlot] = 0;
            _slotQueryCount[frameSlot] = 0;
        }

        (_slot, _frame) = (frameSlot, frameNumber);
        _slotFrame[frameSlot] = frameNumber;
        _cursor = 0;
    }

    /// <summary>
    /// Closes the current frame's query count so the next wrap of this slot resolves only the queries handed out.
    /// </summary>
    internal void End()
    {
        if (_slot >= 0) _slotQueryCount[_slot] = Math.Min(_cursor, (int)Capacity);
    }

    /// <summary>
    /// Reserves <paramref name="count"/> contiguous hardware counter sample slots in the current frame's buffer.
    /// </summary>
    internal bool TryReserveSamples(int count, out int firstIndex)
    {
        if (!Enabled || _slot < 0 || _slotSampleCount[_slot] + count > SampleCapacity)
        {
            firstIndex = -1;
            return false;
        }

        firstIndex = _slotSampleCount[_slot];
        _slotSampleCount[_slot] += count;
        return true;
    }

    /// <summary>
    /// Maps query <paramref name="q"/> onto the primary hardware counter sample indices (<paramref name="primaryA"/>, optional
    /// <paramref name="primaryB"/>) on command stream <paramref name="stream"/>.
    /// </summary>
    internal void BindQuery(in QuerySlot q, byte stream, int primaryA, int primaryB)
    {
        if (!Enabled || !q.IsValid || q.Frame != _frame || q.Slot != _slot || q.Index >= Capacity) return;

        _bindings[q.Slot][q.Index] = new QueryBinding
        {
            PrimaryA = primaryA,
            PrimaryB = primaryB,
            FallbackStart = -1,
            Stream = stream,
        };
    }

    /// <summary>
    /// Supplies the next encoder's start sample index for query <paramref name="q"/> (used directly when <paramref name="q"/> had no preceding
    /// encoder, or as a fallback if the preceding encoder produced no GPU work).
    /// </summary>
    internal void SetFallbackStart(in QuerySlot q, int startSample)
    {
        if (!Enabled || !q.IsValid || q.Frame != _frame || q.Slot != _slot || q.Index >= Capacity) return;

        ref var binding = ref _bindings[q.Slot][q.Index];
        if (binding.PrimaryA < 0) binding.PrimaryA = startSample;
        else if (binding.FallbackStart < 0) binding.FallbackStart = startSample;
    }

    #endregion

    #region Queries and resolution

    /// <summary>
    /// Hands out the frame's next query slot (invalid when no frame is open or <see cref="Capacity"/> is reached).
    /// </summary>
    public QuerySlot Allocate()
    {
        if (_slot < 0 || _cursor >= Capacity) return default;

        int index = _cursor++;
        _bindings[_slot][index] = QueryBinding.Empty;
        return new QuerySlot(_frame, _slot, (uint)index);
    }

    /// <summary>
    /// Returns the resolved timestamp in nanoseconds once <paramref name="q"/>'s frame has completed and been collected, else false.
    /// </summary>
    public bool TryRead(in QuerySlot q, out ulong nanoseconds)
    {
        nanoseconds = 0;
        if (!Enabled || !q.IsValid || q.Index >= Capacity || _collectedFrame[q.Slot] != q.Frame)
            return false;

        nanoseconds = _results[q.Slot][q.Index];
        return nanoseconds != 0;
    }

    /// <summary>
    /// Resolves <paramref name="slot"/>'s completed counter sample buffer into nanosecond query results, discarding stale samples older than
    /// <see cref="_slotMinRaw"/> and enforcing per-stream monotonic ordering so unsigned caller spans never underflow.
    /// </summary>
    void Collect(int slot)
    {
        int queryCount = _slotQueryCount[slot];
        int sampleCount = _slotSampleCount[slot];
        ClearCollected(slot);
        if (!Enabled || queryCount == 0 || sampleCount == 0) return;

        using var pool = new NSAutoreleasePool();
        var data = _buffers[slot].ResolveCounterRange(new NSRange { location = 0, length = (ulong)sampleCount });
        if (data.NativePtr == IntPtr.Zero) return;

        ulong byteLength = ObjectiveC.ulong_objc_msgSend(data.NativePtr, NsDataLength);
        if (byteLength < (ulong)sampleCount * sizeof(ulong)) return;

        ulong* rawPtr = (ulong*)ObjectiveC.IntPtr_objc_msgSend(data.NativePtr, NsDataBytes);
        if (rawPtr is null) return;

        var raw = new ReadOnlySpan<ulong>(rawPtr, sampleCount);
        ulong minRaw = _slotMinRaw[slot];
        var bindings = _bindings[slot];
        var results = _results[slot];
        Span<ulong> streamLast = stackalloc ulong[StreamCount];

        for (int i = 0; i < queryCount; i++)
        {
            var b = bindings[i];
            ulong picked = PickSample(raw, minRaw, b.PrimaryA, b.PrimaryB);
            if (picked == 0) picked = PickSample(raw, minRaw, b.FallbackStart, -1);
            if (picked == 0) continue;

            ulong ns = ConvertRawToNanoseconds(picked, _calGpu, _calCpu, _nsPerTick);
            int stream = b.Stream < StreamCount ? b.Stream : 0;
            if (ns < streamLast[stream]) ns = streamLast[stream];
            else streamLast[stream] = ns;

            results[i] = ns;
        }

        _collectedFrame[slot] = _slotFrame[slot];
    }

    /// <summary>
    /// Clears previously collected query results for <paramref name="slot"/>.
    /// </summary>
    void ClearCollected(int slot)
    {
        int count = _slotQueryCount[slot];
        if (count > 0) Array.Clear(_results[slot], 0, count);
        _collectedFrame[slot] = 0;
    }

    /// <summary>
    /// Picks the latest valid counter sample among <paramref name="indexA"/> and <paramref name="indexB"/>, treating samples below
    /// <paramref name="minRaw"/> as stale/unwritten (0).
    /// </summary>
    internal static ulong PickSample(ReadOnlySpan<ulong> raw, ulong minRaw, int indexA, int indexB)
    {
        ulong a = (uint)indexA < (uint)raw.Length ? raw[indexA] : 0;
        ulong b = (uint)indexB < (uint)raw.Length ? raw[indexB] : 0;
        if (a < minRaw) a = 0;
        if (b < minRaw) b = 0;
        return Math.Max(a, b);
    }

    /// <summary>
    /// Converts a raw GPU counter timestamp to nanoseconds using the calibrated <paramref name="nsPerTick"/> ratio and baseline.
    /// </summary>
    internal static ulong ConvertRawToNanoseconds(ulong raw, ulong gpuBase, ulong cpuBase, double nsPerTick)
    {
        if (raw == 0) return 0;
        if (nsPerTick == 1.0) return Math.Max(1ul, raw);

        double delta = raw >= gpuBase ? (raw - gpuBase) * nsPerTick : -((double)(gpuBase - raw) * nsPerTick);
        double ns = cpuBase + delta;
        return ns > 1.0 ? (ulong)ns : 1ul;
    }

    /// <summary>
    /// Refreshes the GPU-to-nanosecond calibration factor from <c>sampleTimestamps:gpuTimestamp:</c> and returns the current GPU timestamp.
    /// </summary>
    void UpdateCalibration(out ulong currentGpu)
    {
        SampleDeviceTimestamps(out ulong cpu, out currentGpu);
        if (_calCpu == 0 || _calGpu == 0)
        {
            (_calCpu, _calGpu) = (cpu, currentGpu);
            return;
        }

        if (cpu <= _calCpu || currentGpu <= _calGpu) return;

        ulong dCpu = cpu - _calCpu, dGpu = currentGpu - _calGpu;
        if (dCpu < 10_000_000) return;

        double scale = (double)dCpu / dGpu;
        if (scale is > 0.01 and < 1000.0)
            _nsPerTick = Math.Abs(scale - 1.0) < 0.002 ? 1.0 : scale;
    }

    /// <summary>
    /// Samples correlated CPU (nanoseconds) and GPU timestamps from the Metal device.
    /// </summary>
    void SampleDeviceTimestamps(out ulong cpu, out ulong gpu) =>
        SampleTimestamps_objc_msgSend(_device.NativePtr, SampleTimestamps.SelPtr, out cpu, out gpu);

    /// <summary>
    /// Direct <c>objc_msgSend</c> for <c>-[MTLDevice sampleTimestamps:gpuTimestamp:]</c> (SharpMetal 1.1.0 binds its out-pointer parameters by value).
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void SampleTimestamps_objc_msgSend(IntPtr receiver, IntPtr selector, out ulong cpuTimestamp, out ulong gpuTimestamp);

    #endregion
}
