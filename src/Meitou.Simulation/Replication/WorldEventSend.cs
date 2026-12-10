namespace Meitou.Simulation.Replication;

/// <summary>
/// The events of one replication send: every tick since the previous send, immutable, from which each client's segment is made by its
/// <see cref="EventViewer"/> (docs/replication.md "World events"). Each event is encoded once, when the first client that gets it asks (the bytes
/// are cached; any thread), and a client's segment is those bytes put together.
/// </summary>
public sealed class WorldEventSend
{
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
        var admitted = new List<byte[]>();
        for (int i = 0; i < _events.Length; i++)
        {
            if (viewer.Admits(_events[i])) admitted.Add(EncodedAt(i));
        }
        if (admitted.Count == 0) return default;

        using var writer = new WireWriter();
        writer.WriteVarUInt((ulong)admitted.Count);
        writer.WriteVarInt(Tick);
        foreach (var bytes in admitted) writer.WriteBytes(bytes);
        return writer.ToArray();
    }

    /// <summary>
    /// The encoded bytes of event <paramref name="index"/>, made once.
    /// </summary>
    byte[] EncodedAt(int index)
    {
        if (Volatile.Read(ref _encoded[index]) is { } done) return done;

        using var writer = new WireWriter(64);
        WorldEventEncoder.Write(writer, _events[index], Tick, _assets);
        return Interlocked.CompareExchange(ref _encoded[index], writer.ToArray(), null) ?? _encoded[index]!;
    }
}
