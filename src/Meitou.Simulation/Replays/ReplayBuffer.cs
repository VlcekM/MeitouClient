namespace Meitou.Simulation.Replays;

/// <summary>
/// One recorded frame held in memory inside <see cref="ReplayBuffer"/> or <see cref="ReplayMemorySource"/>.
/// </summary>
/// <param name="Tick">Simulation tick of the frame.</param>
/// <param name="GameSeconds">Total game seconds at this frame.</param>
/// <param name="IsKeyframe">Whether <paramref name="Payload"/> is a self-contained seek keyframe.</param>
/// <param name="Payload">Raw <see cref="Replication.ReplicationFrame"/> bytes.</param>
public readonly record struct ReplayBufferedFrame(long Tick, double GameSeconds, bool IsKeyframe, byte[] Payload);

/// <summary>
/// Thread-safe rolling RAM ring buffer for instant replays: groups frames into keyframe-rooted chunks so trimming old history drops whole chunks
/// without ever breaking seekability, and taking a snapshot for Photo Mode rewind or saving a clip is O(chunks) with zero frame re-encoding.
/// </summary>
public sealed class ReplayBuffer
{
    #region State

    /// <summary>
    /// Guards all buffer mutations and snapshots (multiplayer recording runs on the replica receive thread).
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// Chronological list of keyframe-rooted frame chunks; chunk 0 is oldest, the last chunk receives incoming frames.
    /// </summary>
    readonly List<List<ReplayBufferedFrame>> _chunks = [];

    /// <summary>
    /// Cached total frame count across all chunks.
    /// </summary>
    int _frameCount;

    /// <summary>
    /// Cached total compressed payload bytes across all chunks.
    /// </summary>
    long _totalBytes;

    /// <summary>
    /// Maximum game-second span kept in RAM before dropping the oldest keyframe chunk.
    /// </summary>
    double _maxSeconds;

    /// <summary>
    /// Hard memory ceiling in bytes (default 256 MB) so pathological high-population battles never exhaust RAM.
    /// </summary>
    readonly long _maxBytes;

    /// <summary>
    /// Creates a rolling buffer retaining up to <paramref name="maxSeconds"/> of game time and <paramref name="maxBytes"/> of compressed payloads.
    /// </summary>
    public ReplayBuffer(double maxSeconds = 120, long maxBytes = 256L * 1024 * 1024)
    {
        _maxSeconds = Math.Max(10, maxSeconds);
        _maxBytes = Math.Max(8L * 1024 * 1024, maxBytes);
    }

    /// <summary>
    /// Maximum retention duration in game seconds.
    /// </summary>
    public double MaxSeconds
    {
        get { lock (_gate) return _maxSeconds; }
        set
        {
            lock (_gate)
            {
                _maxSeconds = Math.Max(10, value);
                TrimLocked();
            }
        }
    }

    /// <summary>
    /// Number of frames currently buffered.
    /// </summary>
    public int FrameCount
    {
        get { lock (_gate) return _frameCount; }
    }

    /// <summary>
    /// Total compressed payload bytes currently held in RAM.
    /// </summary>
    public long TotalBytes
    {
        get { lock (_gate) return _totalBytes; }
    }

    /// <summary>
    /// Total buffered game-time duration in seconds.
    /// </summary>
    public double DurationSeconds
    {
        get
        {
            lock (_gate)
            {
                if (_frameCount < 2 || _chunks.Count == 0) return 0;

                double first = _chunks[0][0].GameSeconds;
                double last = _chunks[^1][^1].GameSeconds;
                return Math.Max(0, last - first);
            }
        }
    }

    #endregion

    #region Mutation

    /// <summary>
    /// Appends one recorded frame to the rolling buffer (a keyframe starts a new chunk; delta frames before the first keyframe are ignored).
    /// </summary>
    public void Append(long tick, double gameSeconds, bool isKeyframe, byte[] payload)
    {
        lock (_gate)
        {
            if (isKeyframe)
            {
                _chunks.Add(new List<ReplayBufferedFrame>(ReplayFormat.DefaultKeyframeIntervalTicks));
            }
            else if (_chunks.Count == 0)
            {
                return;
            }

            // If game time jumped backwards (e.g. a load without an explicit clear), drop stale pre-load chunks at the keyframe boundary.
            if (isKeyframe && _chunks.Count > 1 && _chunks[^2].Count > 0 && gameSeconds < _chunks[^2][^1].GameSeconds)
            {
                var fresh = _chunks[^1];
                _chunks.Clear();
                _chunks.Add(fresh);
                (_frameCount, _totalBytes) = (0, 0);
            }

            _chunks[^1].Add(new ReplayBufferedFrame(tick, gameSeconds, isKeyframe, payload));
            _frameCount++;
            _totalBytes += payload.Length;
            TrimLocked();
        }
    }

    /// <summary>
    /// Empties the rolling buffer (e.g. when switching worlds or loading a different save).
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            _chunks.Clear();
            _frameCount = 0;
            _totalBytes = 0;
        }
    }

    /// <summary>
    /// Drops oldest keyframe chunks while at least two chunks exist and either the time span exceeds <see cref="_maxSeconds"/> or payload bytes
    /// exceed <see cref="_maxBytes"/>.
    /// </summary>
    void TrimLocked()
    {
        while (_chunks.Count > 1)
        {
            var oldest = _chunks[0];
            var newest = _chunks[^1];
            if (oldest.Count == 0 || newest.Count == 0) break;

            double span = newest[^1].GameSeconds - _chunks[1][0].GameSeconds;
            bool overTime = span >= _maxSeconds;
            bool overBytes = _totalBytes > _maxBytes;
            if (!overTime && !overBytes) break;

            long removedBytes = 0;
            for (int i = 0; i < oldest.Count; i++) removedBytes += oldest[i].Payload.Length;

            _chunks.RemoveAt(0);
            _frameCount -= oldest.Count;
            _totalBytes -= removedBytes;
        }
    }

    #endregion

    #region Snapshots and export

    /// <summary>
    /// Captures an immutable <see cref="ReplayMemorySource"/> covering all frames currently in the buffer (shares payload byte arrays, zero copy).
    /// Returns null when the buffer is empty.
    /// </summary>
    public ReplayMemorySource? Snapshot(ReplayMetadata template)
    {
        ReplayBufferedFrame[] flat;
        lock (_gate)
        {
            if (_frameCount == 0) return null;

            flat = new ReplayBufferedFrame[_frameCount];
            int at = 0;
            for (int c = 0; c < _chunks.Count; c++)
            {
                var chunk = _chunks[c];
                for (int i = 0; i < chunk.Count; i++) flat[at++] = chunk[i];
            }
        }

        double duration = flat.Length < 2 ? 0 : Math.Max(0, flat[^1].GameSeconds - flat[0].GameSeconds);
        var meta = template with
        {
            FrameCount = flat.Length,
            DurationSeconds = duration,
            StartTick = flat[0].Tick,
            EndTick = flat[^1].Tick,
        };
        return new ReplayMemorySource(meta, flat);
    }

    /// <summary>
    /// Saves the currently buffered frames (or the keyframe-aligned slice covering <paramref name="fromFrame"/>..<paramref name="toFrame"/>) directly
    /// to <paramref name="path"/>; returns null when the buffer is empty.
    /// </summary>
    public ReplayMetadata? SaveClip(string path, ReplayMetadata template, int? fromFrame = null, int? toFrame = null)
    {
        using var source = Snapshot(template);
        if (source is null || source.FrameCount == 0) return null;

        return source.SaveSlice(path, template, fromFrame, toFrame);
    }

    #endregion
}

/// <summary>
/// Immutable in-memory <see cref="IReplaySource"/> created from <see cref="ReplayBuffer.Snapshot"/> for instant Photo Mode rewind and clip export.
/// </summary>
public sealed class ReplayMemorySource : IReplaySource
{
    #region State

    /// <summary>
    /// Flat array of frames.
    /// </summary>
    readonly ReplayBufferedFrame[] _frames;

    /// <summary>
    /// Sorted keyframe indices.
    /// </summary>
    readonly int[] _keyframes;

    /// <inheritdoc/>
    public ReplayMetadata Metadata { get; }

    /// <inheritdoc/>
    public int FrameCount => _frames.Length;

    /// <summary>
    /// Creates an in-memory replay source from <paramref name="frames"/>.
    /// </summary>
    public ReplayMemorySource(ReplayMetadata metadata, ReplayBufferedFrame[] frames)
    {
        Metadata = metadata;
        _frames = frames;
        var keys = new List<int>();
        for (int i = 0; i < frames.Length; i++)
        {
            if (frames[i].IsKeyframe) keys.Add(i);
        }

        _keyframes = [.. keys];
    }

    #endregion

    #region Access and export

    /// <inheritdoc/>
    public ReplayFrameInfo FrameAt(int index)
    {
        var f = _frames[index];
        return new ReplayFrameInfo(f.Tick, f.GameSeconds, f.IsKeyframe);
    }

    /// <inheritdoc/>
    public byte[] ReadPayload(int index) => _frames[index].Payload;

    /// <inheritdoc/>
    public int KeyframeAtOrBefore(int index)
    {
        if (_keyframes.Length == 0) return 0;

        int pos = Array.BinarySearch(_keyframes, index);
        if (pos >= 0) return _keyframes[pos];

        int before = ~pos - 1;
        return before >= 0 ? _keyframes[before] : 0;
    }

    /// <summary>
    /// Saves the slice <paramref name="fromFrame"/>..<paramref name="toFrame"/> (expanding the start back to its preceding keyframe so the clip is
    /// self-contained) to <paramref name="path"/>.
    /// </summary>
    public ReplayMetadata SaveSlice(string path, ReplayMetadata template, int? fromFrame = null, int? toFrame = null)
    {
        int start = fromFrame is { } f ? KeyframeAtOrBefore(Math.Clamp(f, 0, _frames.Length - 1)) : 0;
        int end = toFrame is { } t ? Math.Clamp(t, start, _frames.Length - 1) : _frames.Length - 1;
        var slice = new ReplayBufferedFrame[end - start + 1];
        Array.Copy(_frames, start, slice, 0, slice.Length);

        ushort flags = (ushort)(ReplayFormat.FlagHasEvents | (template.Multiplayer ? ReplayFormat.FlagMultiplayer : 0));
        return ReplayWriter.WriteAll(path, template, slice, flags);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    #endregion
}
