using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replays;

/// <summary>
/// Captures incoming server frames from a multiplayer <see cref="ReplicaLink"/> into an optional rolling <see cref="ReplayBuffer"/> and/or a manual
/// <see cref="ReplayWriter"/>. Stores raw wire frames as received and emits periodic self-contained keyframes via
/// <see cref="Replication.ReplicaAssembler"/> so multiplayer replays support fast random-access scrubbing.
/// </summary>
public sealed class ReplicaReplayRecorder : IDisposable
{
    #region State

    /// <summary>
    /// Guards writer lifecycle against the replica receive thread.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// Optional rolling RAM ring buffer.
    /// </summary>
    readonly ReplayBuffer? _buffer;

    /// <summary>
    /// Game seconds between periodic synthetic keyframes.
    /// </summary>
    readonly double _keyframeSeconds;

    /// <summary>
    /// Attached replica link (null when detached).
    /// </summary>
    ReplicaLink? _link;

    /// <summary>
    /// Active manual file writer (null when not recording to disk).
    /// </summary>
    ReplayWriter? _writer;

    /// <summary>
    /// Last recorded epoch and tick.
    /// </summary>
    int _lastEpoch = -1;

    /// <summary>
    /// Last recorded tick.
    /// </summary>
    long _lastTick = -1;

    /// <summary>
    /// Game seconds at the last emitted keyframe.
    /// </summary>
    double _lastKeyframeSeconds = double.NegativeInfinity;

    /// <summary>
    /// Whether the next recorded frame must be written as a full synthetic keyframe.
    /// </summary>
    bool _forceKeyframe = true;

    /// <summary>
    /// Whether rolling instant-replay buffering is enabled.
    /// </summary>
    volatile bool _bufferEnabled;

    /// <summary>
    /// Whether rolling instant-replay buffering is enabled.
    /// </summary>
    public bool BufferEnabled
    {
        get => _bufferEnabled;
        set
        {
            if (_bufferEnabled == value) return;

            _bufferEnabled = value;
            lock (_gate) _forceKeyframe = true;
        }
    }

    /// <summary>
    /// Whether manual disk recording is currently active.
    /// </summary>
    public bool IsRecordingFile
    {
        get { lock (_gate) return _writer is not null; }
    }

    /// <summary>
    /// Path of the active manual recording file (null when none).
    /// </summary>
    public string? RecordingPath
    {
        get { lock (_gate) return _writer?.Path; }
    }

    /// <summary>
    /// Frames written to the current manual recording file.
    /// </summary>
    public int FileFrameCount
    {
        get { lock (_gate) return _writer?.FrameCount ?? 0; }
    }

    /// <summary>
    /// Game-second duration of the current manual recording file.
    /// </summary>
    public double FileDurationSeconds
    {
        get { lock (_gate) return _writer?.DurationSeconds ?? 0; }
    }

    /// <summary>
    /// Peak character count observed during the current manual recording.
    /// </summary>
    public int PeakCharacters { get; private set; }

    /// <summary>
    /// Creates a multiplayer replay recorder feeding <paramref name="buffer"/> with keyframes every <paramref name="keyframeSeconds"/> game seconds.
    /// </summary>
    public ReplicaReplayRecorder(ReplayBuffer? buffer, double keyframeSeconds = 2.0)
    {
        _buffer = buffer;
        _keyframeSeconds = Math.Max(1.0, keyframeSeconds);
    }

    #endregion

    #region Attachment and lifecycle

    /// <summary>
    /// Attaches to <paramref name="link"/> to capture incoming server frames on its receive thread.
    /// </summary>
    public void Attach(ReplicaLink link)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_link, link)) return;

            DetachLocked();
            _link = link;
            _lastEpoch = -1;
            _lastTick = -1;
            _lastKeyframeSeconds = double.NegativeInfinity;
            _forceKeyframe = true;
            link.RawFrameApplied += OnRawFrame;
        }
    }

    /// <summary>
    /// Detaches from the current replica link.
    /// </summary>
    public void Detach()
    {
        lock (_gate) DetachLocked();
    }

    /// <summary>
    /// Starts streaming multiplayer frames directly to <paramref name="path"/> on disk.
    /// </summary>
    public void StartFile(string path)
    {
        lock (_gate)
        {
            StopFileLocked(null);
            _writer = new ReplayWriter(path, ReplayFormat.FlagHasEvents | ReplayFormat.FlagMultiplayer);
            PeakCharacters = 0;
            _forceKeyframe = true;
        }
    }

    /// <summary>
    /// Finalizes and closes the active manual recording file, returning its metadata (null when none was open).
    /// </summary>
    public ReplayMetadata? StopFile(ReplayMetadata? metadata)
    {
        lock (_gate) return StopFileLocked(metadata);
    }

    /// <summary>
    /// Detaches and closes any open manual recording.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            DetachLocked();
            StopFileLocked(null);
        }
    }

    /// <summary>
    /// Detaches under <see cref="_gate"/>.
    /// </summary>
    void DetachLocked()
    {
        if (_link is not null) _link.RawFrameApplied -= OnRawFrame;
        _link = null;
    }

    /// <summary>
    /// Stops the active file writer under <see cref="_gate"/>.
    /// </summary>
    ReplayMetadata? StopFileLocked(ReplayMetadata? metadata)
    {
        if (_writer is not { } writer) return null;

        _writer = null;
        var final = metadata ?? new ReplayMetadata { Name = Path.GetFileNameWithoutExtension(writer.Path), Multiplayer = true };
        return writer.Finish(final with { Multiplayer = true, CharacterCount = Math.Max(final.CharacterCount, PeakCharacters) });
    }

    #endregion

    #region Frame capture

    /// <summary>
    /// Receives one applied frame from <see cref="ReplicaLink"/> on the receive thread.
    /// </summary>
    void OnRawFrame(ReadOnlyMemory<byte> rawFrame, WorldSnapshot snapshot, long tick, int epoch, bool wasReset, Func<byte[]> buildKeyframe)
    {
        lock (_gate)
        {
            bool buffering = _bufferEnabled && _buffer is not null;
            bool writing = _writer is not null;
            if (!buffering && !writing) return;

            // Avoid recording duplicate paused frames; mark that a clean keyframe is needed once time moves again so deltas stay consistent.
            if (snapshot.Clock.IsPaused && epoch == _lastEpoch && tick == _lastTick && !_forceKeyframe)
            {
                _forceKeyframe = true;
                return;
            }

            double gameSeconds = tick / Session.SimulationClock.TickRate;
            bool epochChanged = epoch != _lastEpoch;
            bool keyframeDue = _forceKeyframe || wasReset || epochChanged || (gameSeconds - _lastKeyframeSeconds) >= _keyframeSeconds
                || gameSeconds < _lastKeyframeSeconds;

            byte[] payload = keyframeDue && !wasReset ? buildKeyframe() : rawFrame.ToArray();

            _lastEpoch = epoch;
            _lastTick = tick;
            if (keyframeDue)
            {
                _lastKeyframeSeconds = gameSeconds;
                _forceKeyframe = false;
            }

            if (snapshot.Characters.Count > PeakCharacters) PeakCharacters = snapshot.Characters.Count;

            if (buffering) _buffer!.Append(tick, gameSeconds, keyframeDue, payload);
            _writer?.WriteFrame(tick, gameSeconds, keyframeDue, payload);
        }
    }

    #endregion
}
