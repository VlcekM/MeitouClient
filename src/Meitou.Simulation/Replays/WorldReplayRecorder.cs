using Meitou.Simulation.Replication;

namespace Meitou.Simulation.Replays;

/// <summary>
/// Captures ticks from a local <see cref="World"/> (single-player or listen server) into an optional rolling <see cref="ReplayBuffer"/> and/or an
/// active manual <see cref="ReplayWriter"/> using the existing <see cref="ReplicationSend"/> encoder and <see cref="WorldEventCollector"/> log.
/// Never calls <see cref="WorldEventCollector.Seal"/> so listen-server replication and <c>WorldSessionEvents</c> remain completely unaffected.
/// </summary>
public sealed class WorldReplayRecorder : IDisposable
{
    #region State

    /// <summary>
    /// Event streams captured into replays: sounds, blood marks, combat bursts, block sparks, floaters and dialogue bubbles.
    /// </summary>
    const EventStreams CapturedStreams =
        EventStreams.Sounds | EventStreams.Blood | EventStreams.Bursts | EventStreams.Sparks | EventStreams.Floaters | EventStreams.Notices;

    /// <summary>
    /// Optional rolling RAM ring buffer.
    /// </summary>
    readonly ReplayBuffer? _buffer;

    /// <summary>
    /// Ticks between periodic seek keyframes.
    /// </summary>
    readonly int _keyframeInterval;

    /// <summary>
    /// Active manual file writer (null when not manually recording to disk).
    /// </summary>
    ReplayWriter? _writer;

    /// <summary>
    /// World currently attached to the recorder.
    /// </summary>
    World? _world;

    /// <summary>
    /// Event collector on <see cref="_world"/>.
    /// </summary>
    WorldEventCollector? _collector;

    /// <summary>
    /// Independent cursor into <see cref="_collector"/>'s event log.
    /// </summary>
    long _eventCursor;

    /// <summary>
    /// Previous <see cref="ReplicationSend"/> for delta encoding.
    /// </summary>
    ReplicationSend? _previousSend;

    /// <summary>
    /// Zone keys currently live in the encoded stream.
    /// </summary>
    readonly HashSet<int> _activeZones = [];

    /// <summary>
    /// Last captured world tick (-1 before first capture).
    /// </summary>
    long _lastTick = -1;

    /// <summary>
    /// Ticks captured since the last keyframe.
    /// </summary>
    int _ticksSinceKeyframe;

    /// <summary>
    /// Whether the next captured tick must start a fresh keyframe (e.g. when manual recording starts mid-session).
    /// </summary>
    bool _forceKeyframe = true;

    /// <summary>
    /// Whether the rolling buffer is enabled for capture.
    /// </summary>
    public bool BufferEnabled { get; set; }

    /// <summary>
    /// Optional loose-sound id resolver for loaded code mods, assigned to the attached <see cref="WorldEventCollector"/> when none is set yet.
    /// </summary>
    public IModSoundAssets? SoundAssets { get; set; }

    /// <summary>
    /// Whether manual disk recording is active.
    /// </summary>
    public bool IsRecordingFile => _writer is not null;

    /// <summary>
    /// Current manual recording path (null when not recording to a file).
    /// </summary>
    public string? RecordingPath => _writer?.Path;

    /// <summary>
    /// Frames written to the current manual recording (0 when none).
    /// </summary>
    public int FileFrameCount => _writer?.FrameCount ?? 0;

    /// <summary>
    /// Duration in game seconds of the current manual recording (0 when none).
    /// </summary>
    public double FileDurationSeconds => _writer?.DurationSeconds ?? 0;

    /// <summary>
    /// Peak character count observed during the current manual recording.
    /// </summary>
    public int PeakCharacters { get; private set; }

    /// <summary>
    /// Creates a local world recorder feeding <paramref name="buffer"/> (optional) with keyframes every <paramref name="keyframeIntervalTicks"/> ticks.
    /// </summary>
    public WorldReplayRecorder(ReplayBuffer? buffer, int keyframeIntervalTicks = ReplayFormat.DefaultKeyframeIntervalTicks)
    {
        _buffer = buffer;
        _keyframeInterval = Math.Max(30, keyframeIntervalTicks);
    }

    #endregion

    #region Lifecycle

    /// <summary>
    /// Starts streaming frames directly to <paramref name="path"/> on disk (forcing a clean keyframe on the next tick).
    /// </summary>
    public void StartFile(string path)
    {
        StopFile(null);
        _writer = new ReplayWriter(path, ReplayFormat.FlagHasEvents);
        PeakCharacters = 0;
        _forceKeyframe = true;
    }

    /// <summary>
    /// Finalizes and closes the active manual recording file, returning its completed metadata (or null if none was active).
    /// </summary>
    public ReplayMetadata? StopFile(ReplayMetadata? metadata)
    {
        if (_writer is not { } writer) return null;

        _writer = null;
        var final = metadata ?? new ReplayMetadata { Name = Path.GetFileNameWithoutExtension(writer.Path) };
        var result = writer.Finish(final with { CharacterCount = Math.Max(final.CharacterCount, PeakCharacters) });
        SyncCollectorWanted();
        return result;
    }

    /// <summary>
    /// Resets stream state when the host swaps or reloads its <see cref="World"/>.
    /// </summary>
    public void ResetWorld()
    {
        DetachCollector();
        _world = null;
        _previousSend = null;
        _activeZones.Clear();
        _lastTick = -1;
        _ticksSinceKeyframe = 0;
        _forceKeyframe = true;
    }

    /// <summary>
    /// Releases the event collector request and finalizes any open file writer.
    /// </summary>
    public void Dispose()
    {
        StopFile(null);
        DetachCollector();
    }

    #endregion

    #region Per-tick capture

    /// <summary>
    /// Captures <paramref name="world"/>'s latest published snapshot if recording or buffering is active and the world tick advanced.
    /// </summary>
    public void CaptureIfDue(World world)
    {
        bool active = (BufferEnabled && _buffer is not null) || _writer is not null;
        if (!active)
        {
            if (_collector is not null) _collector.ReplayWanted = EventStreams.None;
            return;
        }

        if (!ReferenceEquals(world, _world)) AttachWorld(world);
        SyncCollectorWanted();

        var snapshot = world.Snapshot;
        if (snapshot.Tick <= _lastTick && _lastTick >= 0) return;

        // Wait until at least one player seat exists.
        if (world.Players.Seats.Count == 0) return;

        var seat = world.Players.Seats[0];
        bool isKeyframe = _forceKeyframe || _previousSend is null || _ticksSinceKeyframe >= _keyframeInterval;

        var capture = ReplicationCapture.Take(world, [seat.Id]);
        var send = ReplicationSend.Encode(capture, isKeyframe ? null : _previousSend, isKeyframe, world.ParallelFor);
        _previousSend?.DetachSources(send);
        _previousSend = send;

        var eventSegment = ReadEventSegment(world, seat.Id, seat.Faction.Index);
        byte[] payload = ReplayFramePacker.Pack(send, seat.Id, seat.Faction.Index, isKeyframe, _activeZones, eventSegment);

        double gameSeconds = snapshot.Tick / Session.SimulationClock.TickRate;
        _lastTick = snapshot.Tick;
        _ticksSinceKeyframe = isKeyframe ? 0 : _ticksSinceKeyframe + 1;
        _forceKeyframe = false;

        if (snapshot.Characters.Count > PeakCharacters) PeakCharacters = snapshot.Characters.Count;

        if (BufferEnabled && _buffer is not null) _buffer.Append(snapshot.Tick, gameSeconds, isKeyframe, payload);
        _writer?.WriteFrame(snapshot.Tick, gameSeconds, isKeyframe, payload);
    }

    /// <summary>
    /// Attaches to <paramref name="world"/>'s <see cref="WorldEventCollector"/> (creating one if absent) and resets the independent log cursor.
    /// </summary>
    void AttachWorld(World world)
    {
        DetachCollector();
        _world = world;
        _previousSend = null;
        _activeZones.Clear();
        _lastTick = -1;
        _ticksSinceKeyframe = 0;
        _forceKeyframe = true;

        _collector = world.EventCollector ?? new WorldEventCollector(world);
        if (_collector.Assets is null && SoundAssets is not null) _collector.Assets = SoundAssets;
        _eventCursor = _collector.Log.Next;
    }

    /// <summary>
    /// Updates <see cref="WorldEventCollector.ReplayWanted"/> based on whether recording or buffering is currently active.
    /// </summary>
    void SyncCollectorWanted()
    {
        if (_collector is null) return;

        bool active = (BufferEnabled && _buffer is not null) || _writer is not null;
        var wanted = active ? CapturedStreams : EventStreams.None;
        if (_collector.ReplayWanted != wanted) _collector.ReplayWanted = wanted;
    }

    /// <summary>
    /// Clears our replay event request from the currently attached collector.
    /// </summary>
    void DetachCollector()
    {
        if (_collector is not null) _collector.ReplayWanted = EventStreams.None;
        _collector = null;
    }

    /// <summary>
    /// Reads new events from <see cref="_collector"/> using our independent cursor and encodes them for <paramref name="seatId"/>.
    /// </summary>
    ReadOnlyMemory<byte> ReadEventSegment(World world, int seatId, int factionIndex)
    {
        if (_collector is null) return default;

        _collector.Sweep();
        var batches = _collector.Log.Since(_eventCursor, out _eventCursor);
        if (batches.Count == 0) return default;

        int total = 0;
        for (int i = 0; i < batches.Count; i++) total += batches[i].Events.Count;
        if (total == 0) return default;

        var events = new WorldEvent[total];
        int at = 0;
        for (int i = 0; i < batches.Count; i++)
        {
            var list = batches[i].Events;
            for (int j = 0; j < list.Count; j++) events[at++] = list[j];
        }

        var send = new WorldEventSend(world.Tick, events, _collector.Assets);
        return send.Segment(new EventViewer(factionIndex, seatId, CapturedStreams, null));
    }

    #endregion
}
