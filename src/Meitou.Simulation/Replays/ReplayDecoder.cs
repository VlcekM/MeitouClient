using Meitou.Simulation.Replication;

namespace Meitou.Simulation.Replays;

/// <summary>
/// Stateful random-access decoder over an <see cref="IReplaySource"/>: maintains a <see cref="ReplicaAssembler"/>, a bounded LRU cache of composed
/// <see cref="WorldSnapshot"/>s for instant O(1) backward/back-and-forth scrubbing, and a <see cref="WorldEventDecoder"/>. Intermediate delta frames
/// during random-access seeks skip snapshot composition and event unpacking.
/// </summary>
public sealed class ReplayDecoder
{
    #region State

    /// <summary>
    /// Maximum delta frames decoded forward from the assembler's position before jumping to a closer keyframe instead.
    /// </summary>
    const int MaxLinearStep = 30;

    /// <summary>
    /// Maximum composed snapshots kept in the scrubbing cache (shares immutable unchanged <see cref="CharacterSnapshot"/> references).
    /// </summary>
    const int MaxCachedSnapshots = 240;

    /// <summary>
    /// Backing replay source (disk or RAM).
    /// </summary>
    readonly IReplaySource _source;

    /// <summary>
    /// Reconstructs <see cref="WorldSnapshot"/> instances from recorded <see cref="ReplicationFrame"/> payloads.
    /// </summary>
    readonly ReplicaAssembler _assembler;

    /// <summary>
    /// Decodes recorded event segments into <see cref="WorldEvent"/> lists.
    /// </summary>
    readonly WorldEventDecoder _eventDecoder;

    /// <summary>
    /// Cached immutable snapshots by frame index for zero-decode backward and back-and-forth scrubbing.
    /// </summary>
    readonly Dictionary<int, (WorldSnapshot Snapshot, long Used)> _cache = [];

    /// <summary>
    /// Monotonic access counter for LRU eviction in <see cref="_cache"/>.
    /// </summary>
    long _cacheStamp;

    /// <summary>
    /// Currently shown frame index (-1 before first decode).
    /// </summary>
    int _index = -1;

    /// <summary>
    /// Frame index the underlying <see cref="_assembler"/> currently holds (-1 before first apply or after reset).
    /// </summary>
    int _assemblerIndex = -1;

    /// <summary>
    /// Snapshot of the frame immediately before <see cref="Current"/> (equals <see cref="Current"/> on frame 0 or right after a seek).
    /// </summary>
    public WorldSnapshot Previous { get; private set; } = WorldSnapshot.Empty;

    /// <summary>
    /// Snapshot of the current decoded frame.
    /// </summary>
    public WorldSnapshot Current { get; private set; } = WorldSnapshot.Empty;

    /// <summary>
    /// Current decoded frame index (0..<see cref="FrameCount"/>-1, or -1 before first decode).
    /// </summary>
    public int CurrentIndex => _index;

    /// <summary>
    /// Total frames available in the replay.
    /// </summary>
    public int FrameCount => _source.FrameCount;

    /// <summary>
    /// Metadata of the underlying replay source.
    /// </summary>
    public ReplayMetadata Metadata => _source.Metadata;

    /// <summary>
    /// Creates a decoder over <paramref name="source"/> resolving records through <paramref name="records"/> and mod sound paths through
    /// <paramref name="soundAssets"/>.
    /// </summary>
    public ReplayDecoder(IReplaySource source, IWireRecords? records, IModSoundAssets? soundAssets = null)
    {
        _source = source;
        _assembler = new ReplicaAssembler(source.Metadata.SeatId, records);
        _eventDecoder = new WorldEventDecoder(soundAssets);
    }

    #endregion

    #region Decoding and seeking

    /// <summary>
    /// Decodes frame <paramref name="targetIndex"/> and returns any world events emitted on that frame when <paramref name="collectEvents"/> is true
    /// (false during scrubbing/seeking so audio and burst particles do not spam). When <paramref name="singleFrameOnly"/> is true (scrubbing while
    /// paused), only <paramref name="targetIndex"/> composes a snapshot (intermediate delta frames skip composition and event unpacking).
    /// </summary>
    public IReadOnlyList<WorldEvent> DecodeTo(int targetIndex, bool collectEvents, bool singleFrameOnly = false)
    {
        if (_source.FrameCount == 0) return [];

        targetIndex = Math.Clamp(targetIndex, 0, _source.FrameCount - 1);
        if (targetIndex == _index && _index >= 0) return [];

        // O(1) instant cache hit when scrubbing/seeking without needing event playback.
        if (!collectEvents && TryCached(targetIndex, out var cached))
        {
            Current = cached;
            Previous = !singleFrameOnly && targetIndex > 0 && TryCached(targetIndex - 1, out var prevCached) ? prevCached : cached;
            _index = targetIndex;
            return [];
        }

        // Fast path: stepping forward from the assembler's already-decoded frame when no closer keyframe intervenes.
        if (_assemblerIndex >= 0 && targetIndex > _assemblerIndex)
        {
            int keyframe = _source.KeyframeAtOrBefore(targetIndex);
            bool keyframeCloser = keyframe > _assemblerIndex && targetIndex - _assemblerIndex > MaxLinearStep;
            if (!keyframeCloser)
                return StepForward(_assemblerIndex + 1, targetIndex, collectEvents, singleFrameOnly);
        }

        // Random-access seek: jump to the nearest keyframe <= targetIndex and replay deltas forward.
        int start = _source.KeyframeAtOrBefore(targetIndex);
        _assembler.ResetForSeek();
        _assemblerIndex = -1;
        Previous = WorldSnapshot.Empty;
        Current = WorldSnapshot.Empty;

        var events = StepForward(start, targetIndex, collectEvents: false, singleFrameOnly, includeLastEvents: collectEvents);
        if (start == targetIndex || singleFrameOnly) Previous = Current;
        return collectEvents ? DecodeCurrentEvents() : events;
    }

    /// <summary>
    /// Decodes frames <paramref name="from"/> through <paramref name="to"/> inclusive, skipping intermediate snapshot composition and event unpacking
    /// when not needed.
    /// </summary>
    IReadOnlyList<WorldEvent> StepForward(int from, int to, bool collectEvents, bool singleFrameOnly, bool includeLastEvents = false)
    {
        List<WorldEvent>? events = null;
        int composeFrom = singleFrameOnly ? to : Math.Max(from, to - 1);

        for (int i = from; i <= to; i++)
        {
            bool compose = i >= composeFrom;
            bool includeEvents = collectEvents || (includeLastEvents && i == to);
            var prev = compose ? _assembler.Current : null;

            byte[] payload = _source.ReadPayload(i);
            _assembler.Apply(payload, compose, includeEvents);
            _assemblerIndex = i;

            if (compose)
            {
                var cur = _assembler.Current ?? WorldSnapshot.Empty;
                Cache(i, cur);
                Previous = prev ?? cur;
                Current = cur;
                _index = i;
            }

            if (collectEvents)
            {
                var segments = _assembler.CopyEventSegments();
                if (segments.Count > 0)
                {
                    events ??= [];
                    for (int s = 0; s < segments.Count; s++)
                        events.AddRange(_eventDecoder.Decode(segments[s]));
                }
            }
        }

        return events is null ? [] : events;
    }

    /// <summary>
    /// Decodes events attached to the currently applied frame in <see cref="_assembler"/>.
    /// </summary>
    IReadOnlyList<WorldEvent> DecodeCurrentEvents()
    {
        var segments = _assembler.CopyEventSegments();
        if (segments.Count == 0) return [];

        var list = new List<WorldEvent>();
        for (int i = 0; i < segments.Count; i++) list.AddRange(_eventDecoder.Decode(segments[i]));

        return list;
    }

    /// <summary>
    /// Looks up a previously composed snapshot in <see cref="_cache"/> and refreshes its LRU timestamp.
    /// </summary>
    bool TryCached(int index, out WorldSnapshot snapshot)
    {
        if (_cache.TryGetValue(index, out var entry))
        {
            _cache[index] = (entry.Snapshot, ++_cacheStamp);
            snapshot = entry.Snapshot;
            return true;
        }

        snapshot = WorldSnapshot.Empty;
        return false;
    }

    /// <summary>
    /// Stores <paramref name="snapshot"/> in <see cref="_cache"/>, evicting the least-recently-used entries if over capacity.
    /// </summary>
    void Cache(int index, WorldSnapshot snapshot)
    {
        _cache[index] = (snapshot, ++_cacheStamp);
        if (_cache.Count <= MaxCachedSnapshots) return;

        int oldestKey = -1;
        long oldestStamp = long.MaxValue;
        foreach (var (key, entry) in _cache)
        {
            if (entry.Used < oldestStamp)
            {
                oldestStamp = entry.Used;
                oldestKey = key;
            }
        }

        if (oldestKey >= 0) _cache.Remove(oldestKey);
    }

    #endregion
}
