namespace Meitou.Simulation.Replication;

/// <summary>
/// One send's stream. The first fan-out worker to need a keyframe or a packed payload makes it for every client of this stream.
/// </summary>
internal abstract class ReplicationStream
{
    /// <summary>
    /// Shared by all three caches. A worker packing a keyframe can take it again to build the keyframe.
    /// </summary>
    Lock? _gate;

    /// <summary>
    /// The whole stream, published after its bytes are complete.
    /// </summary>
    volatile byte[]? _keyframe;

    /// <summary>
    /// The keyframe as it goes on the wire.
    /// </summary>
    volatile PackedSegment? _packedKeyframe;

    /// <summary>
    /// The delta as it goes on the wire.
    /// </summary>
    PackedSegment? _packedDelta;

    /// <summary>
    /// Only streams used by a client need a lock.
    /// </summary>
    Lock Gate => LazyInitializer.EnsureInitialized(ref _gate);

    /// <summary>
    /// The change since the preceding send.
    /// </summary>
    public abstract byte[] Delta { get; }

    /// <summary>
    /// The whole stream, written once on demand.
    /// </summary>
    public byte[] Keyframe
    {
        get
        {
            if (_keyframe is { } ready) return ready;

            lock (Gate) return _keyframe ??= BuildKeyframe();
        }
    }

    /// <summary>
    /// The keyframe packed once on demand.
    /// </summary>
    public PackedSegment PackedKeyframe
    {
        get
        {
            if (_packedKeyframe is { } ready) return ready;

            lock (Gate) return _packedKeyframe ??= SegmentPacking.Pack(Keyframe);
        }
    }

    /// <summary>
    /// Only deltas large enough for compression need a lock. Smaller streams can publish their immutable wrapper directly.
    /// </summary>
    public PackedSegment PackedDelta
    {
        get
        {
            if (Volatile.Read(ref _packedDelta) is { } ready) return ready;

            var delta = Delta;
            if (delta.Length < SegmentPacking.DeltaMinLength)
            {
                var packed = SegmentPacking.PackDelta(delta);
                return Interlocked.CompareExchange(ref _packedDelta, packed, null) ?? packed;
            }

            lock (Gate)
            {
                if (_packedDelta is { } cached) return cached;

                var packed = SegmentPacking.PackDelta(delta);
                Volatile.Write(ref _packedDelta, packed);
                return packed;
            }
        }
    }

    /// <summary>
    /// Writes all the stream's members.
    /// </summary>
    protected abstract byte[] BuildKeyframe();
}
