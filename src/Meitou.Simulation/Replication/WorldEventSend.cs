namespace Meitou.Simulation.Replication;

/// <summary>
/// The events of one replication send: every tick since the previous send, immutable, from which each client's segment is made by its
/// <see cref="EventViewer"/> (docs/replication.md "World events"). Each event is encoded once, when the first client that gets it asks (the bytes
/// are cached; any thread), and a client's segment is those bytes put together.
/// </summary>
public sealed class WorldEventSend
{
    /// <summary>
    /// Scratch writer for encoding individual events on first use, one per thread.
    /// </summary>
    [ThreadStatic]
    static WireWriter? s_event;

    /// <summary>
    /// The events, oldest tick first.
    /// </summary>
    readonly WorldEvent[] _events;

    /// <summary>
    /// Each event's encoded bytes, made on first use.
    /// </summary>
    readonly byte[]?[] _encoded;

    /// <summary>
    /// The assets the encoding names loose sound files by.
    /// </summary>
    readonly IModSoundAssets? _assets;

    /// <summary>
    /// A send at <paramref name="tick"/> of <paramref name="events"/>.
    /// </summary>
    internal WorldEventSend(long tick, WorldEvent[] events, IModSoundAssets? assets)
    {
        Tick = tick;
        _events = events;
        _encoded = new byte[events.Length][];
        _assets = assets;
    }

    /// <summary>
    /// The tick of the snapshot the send goes with (the tick the events' ticks count back from).
    /// </summary>
    public long Tick { get; }

    /// <summary>
    /// The events of the send, for every client (the host of a listen server reads them from here too).
    /// </summary>
    public IReadOnlyList<WorldEvent> Events => _events;

    /// <summary>
    /// The segment of <paramref name="viewer"/>: its count, the send's tick and the encoded events it is sent; empty when it is sent none (the
    /// hub adds no segment then).
    /// </summary>
    public ReadOnlyMemory<byte> Segment(EventViewer viewer)
    {
        if (_events.Length == 0) return default;

        using var writer = new WireWriter();
        var segment = WriteSegment(viewer, writer, []);
        return segment.IsEmpty ? default : segment.ToArray();
    }

    /// <summary>
    /// Builds the segment in the caller's scratch space. The caller must copy the bytes before reusing or disposing the writer.
    /// </summary>
    internal ReadOnlyMemory<byte> WriteSegment(EventViewer viewer, WireWriter writer, List<int> admitted)
    {
        admitted.Clear();
        for (int i = 0; i < _events.Length; i++)
        {
            if (viewer.Admits(_events[i])) admitted.Add(i);
        }

        if (admitted.Count == 0) return default;

        writer.Reset();
        writer.WriteVarUInt((ulong)admitted.Count);
        writer.WriteVarInt(Tick);
        foreach (int index in admitted) WriteEvent(writer, index, viewer);

        return writer.WrittenMemory;
    }

    /// <summary>
    /// Writes event <paramref name="index"/> for <paramref name="viewer"/>, reusing the cached bytes when viewer resolution leaves it unchanged.
    /// </summary>
    void WriteEvent(WireWriter writer, int index, EventViewer viewer)
    {
        if (_events[index] is FloaterWorldEvent floater)
        {
            var resolved = floater.ForViewer(viewer);
            if (!ReferenceEquals(resolved, floater))
            {
                var scratch = s_event ??= new WireWriter(64);
                scratch.Reset();
                WorldEventEncoder.Write(scratch, resolved, Tick, _assets);
                writer.WriteBytes(scratch.Written);
                return;
            }
        }

        writer.WriteBytes(EncodedAt(index));
    }

    /// <summary>
    /// The encoded bytes of event <paramref name="index"/>, made once.
    /// </summary>
    byte[] EncodedAt(int index)
    {
        if (Volatile.Read(ref _encoded[index]) is { } done) return done;

        var writer = s_event ??= new WireWriter(64);
        writer.Reset();
        WorldEventEncoder.Write(writer, _events[index], Tick, _assets);
        return Interlocked.CompareExchange(ref _encoded[index], writer.ToArray(), null) ?? _encoded[index]!;
    }
}
