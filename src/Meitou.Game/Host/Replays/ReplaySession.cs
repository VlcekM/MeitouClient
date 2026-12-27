using System.Numerics;
using Meitou.Game.Host.Input;
using Meitou.Game.Host.Replica;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Ragdolls;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replays;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host.Replays;

/// <summary>
/// A read-only <see cref="ClientSession"/> that plays back a recorded replay (<see cref="IReplaySource"/>: either a saved <c>.mrep</c> file on disk
/// or an in-memory snapshot of the rolling instant-replay buffer for live Photo Mode rewind). Drives smooth sub-tick interpolation at display refresh
/// rate (including 0.05x slow motion), random-access scrubbing, single-tick stepping, A-B looping, world events (audio, blood, sparks, dialogue
/// bubbles), and client-side <see cref="ReplicaAnimations"/> / <see cref="ReplicaRagdolls"/> for multiplayer recordings.
/// </summary>
public sealed class ReplaySession : ClientSession
{
    #region State

    /// <summary>
    /// Minimum and maximum playback speeds (matching Photo Mode's time controls).
    /// </summary>
    public const double MinSpeed = 0.05, MaxSpeed = 5.0;

    /// <summary>
    /// Underlying replay frame source (file reader or memory buffer snapshot).
    /// </summary>
    readonly IReplaySource _source;

    /// <summary>
    /// Whether disposing this session also disposes <see cref="_source"/>.
    /// </summary>
    readonly bool _ownsSource;

    /// <summary>
    /// Keyframe-accelerated frame decoder.
    /// </summary>
    readonly ReplayDecoder _decoder;

    /// <summary>
    /// Walkability used for camera clearance and picking.
    /// </summary>
    readonly IWalkability _walkability;

    /// <summary>
    /// Terrain and map patch publisher.
    /// </summary>
    readonly ReplicaGround _ground = new();

    /// <summary>
    /// Event sink fed with decoded replay events during forward playback.
    /// </summary>
    readonly ReplicaSessionEvents _events;

    /// <summary>
    /// Unique session epoch so renderers reset caches cleanly on entry and exit.
    /// </summary>
    readonly long _epoch;

    /// <summary>
    /// Game-second timestamp of the first frame in the clip.
    /// </summary>
    readonly double _startGameSeconds;

    /// <summary>
    /// Total duration of the clip in game seconds.
    /// </summary>
    readonly double _durationSeconds;

    /// <summary>
    /// Current continuous playhead position relative to the start of the clip, in game seconds.
    /// </summary>
    double _playheadSeconds;

    /// <summary>
    /// Playback speed multiplier (<see cref="MinSpeed"/> .. <see cref="MaxSpeed"/>).
    /// </summary>
    double _speed = 1.0;

    /// <summary>
    /// Whether playback is currently advancing.
    /// </summary>
    bool _playing = true;

    /// <summary>
    /// Interpolation factor in <c>[0, 1]</c> between <see cref="_previous"/> and <see cref="_current"/>.
    /// </summary>
    float _alpha = 1f;

    /// <summary>
    /// Shown snapshot pair (after optional <see cref="Animations"/> and <see cref="Ragdolls"/>).
    /// </summary>
    WorldSnapshot _previous = WorldSnapshot.Empty, _current = WorldSnapshot.Empty;

    /// <summary>
    /// Last snapshot produced by <see cref="Animations"/> (null before first animated frame or after a discontinuous seek).
    /// </summary>
    WorldSnapshot? _animatedBefore;

    /// <summary>
    /// Last snapshot produced by <see cref="Ragdolls"/> (null before first ragdolled frame or after a discontinuous seek).
    /// </summary>
    WorldSnapshot? _ragdolledBefore;

    /// <summary>
    /// Base snapshots before applying local replay viewer selection/inspection overrides.
    /// </summary>
    WorldSnapshot _basePrevious = WorldSnapshot.Empty, _baseCurrent = WorldSnapshot.Empty;

    /// <summary>
    /// Whether the viewer has overridden selection or inspection locally in Replay Mode.
    /// </summary>
    bool _hasLocalSelection;

    /// <summary>
    /// Locally selected character ids while viewing a replay.
    /// </summary>
    readonly HashSet<CharacterId> _localSelected = [];

    /// <summary>
    /// Locally inspected character id while viewing a replay (<see cref="CharacterId.None"/>: none).
    /// </summary>
    CharacterId _localInspected = CharacterId.None;

    /// <summary>
    /// Chronological index of persistent blood marks (<see cref="BloodMarkKind"/> except <see cref="BloodMarkKind.Explosion"/>) across the clip so
    /// backward seeks and jumps rebuild ground, surface, and weapon blood deterministically at the exact target frame. Published atomically when
    /// background scanning finishes.
    /// </summary>
    (int Frame, long Tick, BloodMark Mark)[] _bloodTimeline = [];

    /// <summary>
    /// Incremented whenever the playhead jumps discontinuously (backward seek, scrub jump, or loop wrap) so visual effect pools clear stale future
    /// particles, debris, trails, floaters, and rebuild persistent blood up to <see cref="CurrentFrame"/>.
    /// </summary>
    int _seekGeneration;

    /// <summary>
    /// Incremented whenever the playhead jumps discontinuously (backward seek, scrub jump, or loop wrap) so visual effect pools clear stale future
    /// particles, debris, trails, floaters, and rebuild persistent blood up to <see cref="CurrentFrame"/>.
    /// </summary>
    public int SeekGeneration => Volatile.Read(ref _seekGeneration);

    /// <summary>
    /// Coalesced timeline scrub target queued from high-rate pointer move events and executed once per rendered frame in
    /// <see cref="AdvanceSimulation"/>.
    /// </summary>
    float? _pendingScrub;

    /// <summary>
    /// True while the user is actively dragging a replay timeline slider (lets expensive GPU decal rebuilds throttle cleanly until release).
    /// </summary>
    public bool IsScrubbing { get; set; }

    /// <summary>
    /// Optional local animation driver for dedicated-server multiplayer replays using <c>AnimationIntent</c>.
    /// </summary>
    public ReplicaAnimations? Animations { get; set; }

    /// <summary>
    /// Optional local ragdoll driver for dedicated-server multiplayer replays using <c>RagdollInfo</c>.
    /// </summary>
    public ReplicaRagdolls? Ragdolls { get; set; }

    /// <summary>
    /// Optional derived combat/blood event generator for multiplayer recordings.
    /// </summary>
    ReplicaDerivedEvents? _derived;

    /// <summary>
    /// True when this session temporarily rewinds a paused live session inside Photo Mode rather than viewing a standalone <c>.mrep</c> file.
    /// </summary>
    public bool IsLiveRewind { get; }

    /// <summary>
    /// File path of the loaded <c>.mrep</c> file, or null for an in-memory live rewind.
    /// </summary>
    public string? FilePath { get; }

    /// <summary>
    /// Backing replay source (for exporting slices to disk).
    /// </summary>
    public IReplaySource Source => _source;

    /// <summary>
    /// Summary metadata of this replay.
    /// </summary>
    public ReplayMetadata Metadata => _source.Metadata;

    /// <summary>
    /// Total number of frames in the replay.
    /// </summary>
    public int FrameCount => _source.FrameCount;

    /// <summary>
    /// Zero-based index of the currently shown frame.
    /// </summary>
    public int CurrentFrame => Math.Max(0, _decoder.CurrentIndex);

    /// <summary>
    /// Total replay duration in game seconds.
    /// </summary>
    public double DurationSeconds => _durationSeconds;

    /// <summary>
    /// Current playhead offset from the start of the clip, in game seconds.
    /// </summary>
    public double PlayheadSeconds => _playheadSeconds;

    /// <summary>
    /// Normalized playhead position in <c>[0, 1]</c>.
    /// </summary>
    public float Progress => _durationSeconds > 1e-6
        ? (float)Math.Clamp(_playheadSeconds / _durationSeconds, 0, 1)
        : FrameCount <= 1 ? 1f : (float)CurrentFrame / (FrameCount - 1);

    /// <summary>
    /// Whether the replay is currently playing forward.
    /// </summary>
    public bool Playing
    {
        get => _playing;
        set
        {
            _playing = value;
            SyncSimulationClock();
        }
    }

    /// <summary>
    /// Playback speed multiplier (<see cref="MinSpeed"/> .. <see cref="MaxSpeed"/>).
    /// </summary>
    public double Speed
    {
        get => _speed;
        set
        {
            double clamped = Math.Clamp(Math.Round(value * 100) / 100, MinSpeed, MaxSpeed);
            _speed = Math.Abs(clamped - 1.0) <= 0.03 ? 1.0 : clamped;
            SyncSimulationClock();
        }
    }

    /// <summary>
    /// Whether playback wraps around at the end of the clip or the B loop marker.
    /// </summary>
    public bool Loop { get; set; } = true;

    /// <summary>
    /// Optional A-B loop start frame index (inclusive); null: start of clip.
    /// </summary>
    public int? LoopInFrame { get; private set; }

    /// <summary>
    /// Optional A-B loop end frame index (inclusive); null: end of clip.
    /// </summary>
    public int? LoopOutFrame { get; private set; }

    /// <summary>
    /// Character followed locally by the strategy camera in standalone replay mode; null: free/unfollowed.
    /// </summary>
    public CharacterId? FollowTarget { get; set; }

    #endregion

    #region Construction

    /// <summary>
    /// Creates a playback session over <paramref name="source"/> positioned at <paramref name="startAtEnd"/> (true for live rewind, false for
    /// standalone files). When <paramref name="bloodTimeline"/> is omitted for an in-memory source, blood indexing runs on a background worker so the
    /// main thread never stalls.
    /// </summary>
    public ReplaySession(IReplaySource source, IWireRecords? records, IModSoundAssets? soundAssets, Vector3 focus,
        (double X0, double Z0, double X1, double Z1) region, Func<float, float, float> ground, double tickRate, IWalkability walkability,
        InputBindings? bindings = null, bool isLiveRewind = false, string? filePath = null, bool startAtEnd = false, bool ownsSource = true,
        (int Frame, long Tick, BloodMark Mark)[]? bloodTimeline = null)
        : base(focus, region, ground, tickRate, bindings)
    {
        _source = source;
        _ownsSource = ownsSource;
        _walkability = walkability;
        IsLiveRewind = isLiveRewind;
        FilePath = filePath;
        _epoch = SessionEpochs.Next();
        _decoder = new ReplayDecoder(source, records, soundAssets);
        _events = new ReplicaSessionEvents(() => ShownTick);

        if (source.FrameCount > 0)
        {
            _startGameSeconds = source.FrameAt(0).GameSeconds;
            _durationSeconds = Math.Max(0, source.FrameAt(source.FrameCount - 1).GameSeconds - _startGameSeconds);
        }

        Simulation = new SimulationClock();
        Clock = new GameClock();

        if (bloodTimeline is not null)
        {
            _bloodTimeline = bloodTimeline;
        }
        else if (source is ReplayMemorySource mem)
        {
            // Memory sources are immutable: scan on a background thread so entering live rewind is instant on the main thread.
            _ = Task.Run(() =>
            {
                var scanned = ScanBloodTimeline(mem, soundAssets);
                Volatile.Write(ref _bloodTimeline, scanned);
                if (scanned.Length > 0 && Volatile.Read(ref _seekGeneration) > 0) Interlocked.Increment(ref _seekGeneration);
            });
        }
        else
        {
            _bloodTimeline = ScanBloodTimeline(source, soundAssets);
        }

        int initialFrame = startAtEnd && source.FrameCount > 0 ? source.FrameCount - 1 : 0;
        _playing = !startAtEnd;
        SeekToFrame(initialFrame);
        Volatile.Write(ref _seekGeneration, 0);
        if (_current.Clock.GameHours > 0) Clock = _current.Clock.ToGameClock();
        SyncSimulationClock();
    }

    /// <summary>
    /// Scans only <see cref="SegmentKind.Events"/> segments across <paramref name="source"/> (skipping all other compressed segments and any corrupt
    /// frames) to build a chronological persistent blood index for deterministic blood rewind.
    /// </summary>
    public static (int Frame, long Tick, BloodMark Mark)[] ScanBloodTimeline(IReplaySource source, IModSoundAssets? soundAssets = null)
    {
        if (source.FrameCount == 0) return [];

        var list = new List<(int Frame, long Tick, BloodMark Mark)>();
        var decoder = new WorldEventDecoder(soundAssets);
        var segments = new List<ReadOnlyMemory<byte>>(2);
        for (int i = 0; i < source.FrameCount; i++)
        {
            segments.Clear();
            try
            {
                byte[] payload = source.ReadPayload(i);
                ReplicationFrame.ReadKind(payload, SegmentKind.Events, segments);
                if (segments.Count == 0) continue;

                long tick = source.FrameAt(i).Tick;
                for (int s = 0; s < segments.Count; s++)
                {
                    var events = decoder.Decode(segments[s]);
                    for (int e = 0; e < events.Count; e++)
                    {
                        if (events[e] is BloodWorldEvent blood && blood.Mark.Kind != BloodMarkKind.Explosion)
                            list.Add((i, tick, blood.Mark));
                    }
                }
            }
            catch (Exception e) when (e is WireException or InvalidDataException or EndOfStreamException or IOException or ArgumentException)
            {
                // Skip corrupt event segments so damaged frames never abort opening or indexing a replay.
            }
        }

        return [.. list];
    }

    /// <summary>
    /// Returns the number of persistent blood marks recorded at or before <paramref name="frameIndex"/>.
    /// </summary>
    public int BloodCountUpTo(int frameIndex)
    {
        var timeline = Volatile.Read(ref _bloodTimeline);
        int lo = 0, hi = timeline.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (timeline[mid].Frame <= frameIndex) lo = mid + 1;
            else hi = mid;
        }

        return lo;
    }

    /// <summary>
    /// Copies all persistent blood marks recorded at or before <paramref name="frameIndex"/> into <paramref name="dest"/>.
    /// </summary>
    public void CopyBloodUpTo(int frameIndex, List<(long Tick, BloodMark Mark)> dest)
    {
        dest.Clear();
        var timeline = Volatile.Read(ref _bloodTimeline);
        int lo = 0, hi = timeline.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (timeline[mid].Frame <= frameIndex) lo = mid + 1;
            else hi = mid;
        }

        for (int i = 0; i < lo; i++)
        {
            var entry = timeline[i];
            dest.Add((entry.Tick, entry.Mark));
        }
    }

    /// <summary>
    /// Enables client-side derived combat/blood event synthesis for multiplayer recordings.
    /// </summary>
    public void Derive(Func<Data.GameDatabase?> database, Func<Data.Gameplay.AnimationLibrary?> library)
    {
        _derived = new ReplicaDerivedEvents(database, library, _events.FeedDerived, _events.Stats.Saw);
        _events.Derives = true;
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        Ragdolls?.Dispose();
        if (_ownsSource) _source.Dispose();
    }

    #endregion

    #region Playback and seeking

    /// <summary>
    /// Toggles between playing and paused; if paused at the very end, restarts from the A marker or frame 0.
    /// </summary>
    public void TogglePlaying()
    {
        if (!_playing && FrameCount > 1)
        {
            int end = LoopOutFrame ?? (FrameCount - 1);
            if (CurrentFrame >= end) SeekToFrame(LoopInFrame ?? 0);
        }

        Playing = !_playing;
    }

    /// <summary>
    /// Returns the clip-relative time in game seconds of frame <paramref name="frame"/>.
    /// </summary>
    public double FrameSeconds(int frame)
    {
        if (FrameCount == 0) return 0;

        int clamped = Math.Clamp(frame, 0, FrameCount - 1);
        return Math.Max(0, _source.FrameAt(clamped).GameSeconds - _startGameSeconds);
    }

    /// <summary>
    /// Sets the A loop-in marker to the current frame (or <paramref name="frame"/> when specified), keeping at least one frame before B.
    /// </summary>
    public void SetLoopIn(int? frame = null)
    {
        if (FrameCount == 0) return;

        int target = Math.Clamp(frame ?? CurrentFrame, 0, FrameCount - 1);
        LoopInFrame = target;
        if (LoopOutFrame is { } b && b <= target) LoopOutFrame = null;
    }

    /// <summary>
    /// Sets the B loop-out marker to the current frame (or <paramref name="frame"/> when specified), keeping at least one frame after A.
    /// </summary>
    public void SetLoopOut(int? frame = null)
    {
        if (FrameCount == 0) return;

        int target = Math.Clamp(frame ?? CurrentFrame, 0, FrameCount - 1);
        LoopOutFrame = target;
        if (LoopInFrame is { } a && a >= target) LoopInFrame = null;
    }

    /// <summary>
    /// Clears the clip/loop start marker while leaving any end marker intact.
    /// </summary>
    public void ClearLoopIn() => LoopInFrame = null;

    /// <summary>
    /// Clears the clip/loop end marker while leaving any start marker intact.
    /// </summary>
    public void ClearLoopOut() => LoopOutFrame = null;

    /// <summary>
    /// Clears both A and B loop markers.
    /// </summary>
    public void ClearLoopRange() => (LoopInFrame, LoopOutFrame) = (null, null);

    /// <summary>
    /// Steps forward or backward by <paramref name="deltaFrames"/> frames and pauses playback for exact frame inspection.
    /// </summary>
    public void StepFrames(int deltaFrames)
    {
        if (FrameCount == 0) return;

        Playing = false;
        SeekToFrame(Math.Clamp(CurrentFrame + deltaFrames, 0, FrameCount - 1));
    }

    /// <summary>
    /// Seeks immediately to frame <paramref name="frame"/> (firing events when stepping one frame forward; silencing events and bumping
    /// <see cref="SeekGeneration"/> on backward seeks or jumps so visual effect pools rewind cleanly).
    /// </summary>
    public void SeekToFrame(int frame, bool singleFrameOnly = false)
    {
        if (FrameCount == 0) return;

        _pendingScrub = null;
        frame = Math.Clamp(frame, 0, FrameCount - 1);
        int delta = frame - _decoder.CurrentIndex;
        bool jump = delta < 0 || delta > 12;
        bool sequential = !singleFrameOnly && delta == 1 && _decoder.CurrentIndex >= 0;
        bool discontinuous = _decoder.CurrentIndex >= 0 && delta != 0 && !sequential;

        if (!sequential) _events.Clear(EventStreams.All);
        if (jump)
        {
            Animations?.Reset();
            Ragdolls?.Reset();
            _derived?.Reset();
        }

        if (!sequential) (_animatedBefore, _ragdolledBefore) = (null, null);
        if (discontinuous) Interlocked.Increment(ref _seekGeneration);

        IReadOnlyList<WorldEvent> events;
        try
        {
            events = _decoder.DecodeTo(frame, collectEvents: sequential, singleFrameOnly: singleFrameOnly);
        }
        catch (Exception e) when (e is WireException or InvalidDataException or EndOfStreamException or ArgumentException or KeyNotFoundException)
        {
            Playing = false;
            Console.Error.WriteLine($"replay    failed to decode frame {frame}: {e.Message}");
            return;
        }

        _playheadSeconds = Math.Max(0, _source.FrameAt(frame).GameSeconds - _startGameSeconds);
        _alpha = 1f;
        ApplyDecoded(_decoder.Previous, _decoder.Current, events, derive: sequential);
    }

    /// <summary>
    /// Seeks to <paramref name="seconds"/> from the start of the clip, preserving sub-frame interpolation.
    /// </summary>
    public void SeekToSeconds(double seconds, bool singleFrameOnly = false)
    {
        if (FrameCount == 0) return;

        seconds = Math.Clamp(seconds, 0, _durationSeconds);
        int idx = FrameAtOrAfter(_startGameSeconds + seconds);
        SeekToFrame(idx, singleFrameOnly);
        _playheadSeconds = seconds;
        if (!singleFrameOnly) UpdateAlpha(idx);
    }

    /// <summary>
    /// Seeks to normalized timeline position <paramref name="fraction"/> in <c>[0, 1]</c>.
    /// </summary>
    public void SeekToFraction(float fraction, bool singleFrameOnly = false)
    {
        if (FrameCount == 0) return;

        fraction = Math.Clamp(fraction, 0f, 1f);
        if (_durationSeconds > 1e-6) SeekToSeconds(fraction * _durationSeconds, singleFrameOnly);
        else SeekToFrame((int)MathF.Round(fraction * (FrameCount - 1)), singleFrameOnly);
    }

    /// <summary>
    /// Coalesces rapid timeline slider drags: updates the displayed playhead immediately while deferring decoding to at most once per frame inside
    /// <see cref="AdvanceSimulation"/>.
    /// </summary>
    public void ScrubToFraction(float fraction)
    {
        if (FrameCount == 0) return;

        Playing = false;
        fraction = Math.Clamp(fraction, 0f, 1f);
        _pendingScrub = fraction;
        _playheadSeconds = _durationSeconds > 1e-6 ? fraction * _durationSeconds : 0;
    }

    /// <summary>
    /// Advances replay time by <paramref name="realSeconds"/> (scaled by <see cref="Speed"/> when <see cref="Playing"/>), first applying any
    /// coalesced slider scrub queued since the previous frame.
    /// </summary>
    public override int AdvanceSimulation(double realSeconds)
    {
        if (_pendingScrub is { } scrub)
        {
            _pendingScrub = null;
            SeekToFraction(scrub, singleFrameOnly: true);
            return 1;
        }

        if (!_playing || FrameCount <= 1 || realSeconds <= 0) return 0;

        int startIdx = LoopInFrame ?? 0;
        int endIdx = LoopOutFrame ?? (FrameCount - 1);
        double minTime = Math.Max(0, _source.FrameAt(startIdx).GameSeconds - _startGameSeconds);
        double maxTime = Math.Max(minTime, _source.FrameAt(endIdx).GameSeconds - _startGameSeconds);

        double next = _playheadSeconds + Math.Min(realSeconds, 0.25) * _speed;
        if (next > maxTime)
        {
            if (Loop && maxTime > minTime)
            {
                double wrapped = minTime + (next - minTime) % (maxTime - minTime);
                SeekToFrame(startIdx);
                _playheadSeconds = wrapped;
                int wrapIdx = FrameAtOrAfter(_startGameSeconds + wrapped);
                if (wrapIdx > startIdx)
                {
                    var ev = _decoder.DecodeTo(wrapIdx, collectEvents: true);
                    ApplyDecoded(_decoder.Previous, _decoder.Current, ev, derive: true);
                }

                UpdateAlpha(wrapIdx);
                return 1;
            }

            SeekToFrame(endIdx);
            Playing = false;
            return 1;
        }

        _playheadSeconds = next;
        int target = FrameAtOrAfter(_startGameSeconds + _playheadSeconds);
        int moved = 0;

        if (target != _decoder.CurrentIndex)
        {
            bool forward = target > _decoder.CurrentIndex;
            var ev = _decoder.DecodeTo(target, collectEvents: forward);
            ApplyDecoded(_decoder.Previous, _decoder.Current, ev, derive: forward);
            moved = 1;
        }

        UpdateAlpha(target);
        return moved;
    }

    /// <summary>
    /// Computes <see cref="_alpha"/> between frame <paramref name="index"/> - 1 and <paramref name="index"/> for <see cref="_playheadSeconds"/>.
    /// </summary>
    void UpdateAlpha(int index)
    {
        if (index <= 0)
        {
            _alpha = 1f;
            return;
        }

        double t0 = _source.FrameAt(index - 1).GameSeconds - _startGameSeconds;
        double t1 = _source.FrameAt(index).GameSeconds - _startGameSeconds;
        double span = t1 - t0;
        _alpha = span > 1e-6 ? (float)Math.Clamp((_playheadSeconds - t0) / span, 0, 1) : 1f;
    }

    /// <summary>
    /// Binary-searches for the first frame whose <see cref="ReplayFrameInfo.GameSeconds"/> is at or after <paramref name="targetGameSeconds"/>.
    /// </summary>
    int FrameAtOrAfter(double targetGameSeconds)
    {
        int lo = 0, hi = FrameCount - 1;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_source.FrameAt(mid).GameSeconds < targetGameSeconds) lo = mid + 1;
            else hi = mid;
        }

        return lo;
    }

    /// <summary>
    /// Applies decoded snapshots through optional client animations/ragdolls, updates the game clock, terrain patches, and feeds events.
    /// </summary>
    void ApplyDecoded(WorldSnapshot previous, WorldSnapshot current, IReadOnlyList<WorldEvent> events, bool derive)
    {
        if (Animations is { } anims)
        {
            var shown = anims.Take(current, previous);
            previous = _animatedBefore ?? shown;
            _animatedBefore = shown;
            current = shown;
        }

        if (Ragdolls is { } ragdolls && NeedsReplicaRagdolls(current, ragdolls))
        {
            var shown = ragdolls.Take(current, previous, ViewEye ?? Camera.Current.Target);
            previous = _ragdolledBefore ?? shown;
            _ragdolledBefore = shown;
            current = shown;
        }

        _basePrevious = previous;
        _baseCurrent = current;
        RefreshShownSelection();

        if (events.Count > 0) _events.Feed(events);
        UpdateGameClock(current.Clock);
        _ground.Take(current, _epoch);
        if (derive) _derived?.Derive(current, _epoch);
    }

    /// <summary>
    /// Re-applies local replay selection/inspection overrides onto <see cref="_basePrevious"/> and <see cref="_baseCurrent"/>.
    /// </summary>
    void RefreshShownSelection()
    {
        if (!_hasLocalSelection)
        {
            _previous = _basePrevious;
            _current = _baseCurrent;
            return;
        }

        _previous = WithLocalSelection(_basePrevious);
        _current = WithLocalSelection(_baseCurrent);
    }

    /// <summary>
    /// Returns a copy of <paramref name="snapshot"/> with <see cref="_localSelected"/> and <see cref="_localInspected"/> applied.
    /// </summary>
    WorldSnapshot WithLocalSelection(WorldSnapshot snapshot)
    {
        var chars = snapshot.Characters;
        if (chars.Count == 0) return snapshot;

        CharacterSnapshot[]? copies = null;
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            bool sel = _localSelected.Contains(c.Id);
            bool insp = !_localInspected.IsNone && c.Id == _localInspected;
            if (c.Selected == sel && c.Inspected == insp) continue;

            copies ??= [.. chars];
            var copy = c.Copy();
            copy.Selected = sel;
            copy.Inspected = insp;
            copies[i] = copy;
        }

        return copies is null ? snapshot : snapshot with { Characters = copies };
    }

    /// <summary>
    /// Returns true when <paramref name="ragdolls"/> should step for <paramref name="snapshot"/>: either shadows are already active or a character
    /// carries <see cref="CharacterSnapshot.RagdollInfo"/> without server-recorded <see cref="CharacterSnapshot.Ragdoll"/> bones.
    /// </summary>
    static bool NeedsReplicaRagdolls(WorldSnapshot snapshot, ReplicaRagdolls ragdolls)
    {
        if (ragdolls.Count > 0) return true;

        var chars = snapshot.Characters;
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            if (c.Ragdoll is null && c.RagdollInfo is { Parts: not RagdollPart.None }) return true;
        }

        return false;
    }

    /// <summary>
    /// Mirrors <paramref name="view"/> into <see cref="Clock"/>.
    /// </summary>
    void UpdateGameClock(ClockView view)
    {
        if (view.GameHours > 0) Clock.SetTotalHours(view.GameHours);
    }

    /// <summary>
    /// Mirrors playback state into <see cref="Simulation"/> so ambient clocks (foliage sway, water, weather) pause and scale smoothly.
    /// </summary>
    void SyncSimulationClock()
    {
        Simulation.SetSpeed(_playing ? _speed : 0);
    }

    #endregion

    #region ClientSession overrides

    /// <inheritdoc/>
    internal override bool AdvanceSimulationBeforeTicks => true;

    /// <inheritdoc/>
    public override WorldSnapshot CurrentSnapshot => _current;

    /// <inheritdoc/>
    public override WorldSnapshot PreviousSnapshot => _previous;

    /// <inheritdoc/>
    public override long ShownTick => _current.Tick;

    /// <inheritdoc/>
    public override float SimulationAlpha => _alpha;

    /// <inheritdoc/>
    public override double ShownGameSeconds
    {
        get
        {
            double s0 = _previous.Clock.GameHours * GameClock.SecondsPerGameHour;
            double s1 = _current.Clock.GameHours * GameClock.SecondsPerGameHour;
            return s0 + (s1 - s0) * _alpha;
        }
    }

    /// <inheritdoc/>
    public override double ShownTotalHours
    {
        get
        {
            double h0 = _previous.Clock.GameHours;
            double h1 = _current.Clock.GameHours;
            return h0 + (h1 - h0) * _alpha;
        }
    }

    /// <inheritdoc/>
    public override double ShownTickPosition => _previous.Tick + (_current.Tick - _previous.Tick) * _alpha;

    /// <inheritdoc/>
    public override long Epoch => _epoch;

    /// <inheritdoc/>
    public override long CommandTick => _current.Tick;

    /// <inheritdoc/>
    public override bool MayCheat => false;

    /// <inheritdoc/>
    public override ISessionEvents Events => _events;

    /// <inheritdoc/>
    public override void Enqueue(SimCommand command)
    {
        switch (command)
        {
            case SelectCommand select:
                _hasLocalSelection = true;
                if (!select.Additive) _localSelected.Clear();
                foreach (var id in select.Characters)
                {
                    if (select.Toggle && select.Additive)
                    {
                        if (!_localSelected.Remove(id)) _localSelected.Add(id);
                    }
                    else
                    {
                        _localSelected.Add(id);
                    }
                }

                if (select.Characters.Count > 0) _localInspected = CharacterId.None;
                RefreshShownSelection();
                break;

            case InspectCommand inspect:
                _hasLocalSelection = true;
                _localInspected = inspect.Target;
                RefreshShownSelection();
                break;
        }
    }

    /// <inheritdoc/>
    public override SimulationClock Simulation { get; }

    /// <inheritdoc/>
    public override GameClock Clock { get; }

    /// <inheritdoc/>
    public override void RequestSpeed(double speed)
    {
        if (speed <= 0) Playing = false;
        else
        {
            Speed = speed;
            Playing = true;
        }
    }

    /// <inheritdoc/>
    public override void RequestPause() => Playing = false;

    /// <inheritdoc/>
    public override void RequestTogglePause() => TogglePlaying();

    /// <inheritdoc/>
    public override bool MenuPauseRequested { get; set; }

    /// <inheritdoc/>
    public override bool PausesForWindows => false;

    /// <inheritdoc/>
    protected override void TakeClockActions(ActionState actions)
    {
        if (actions.Pressed(InputAction.Pause)) TogglePlaying();
        if (actions.Pressed(InputAction.Speed1)) RequestSpeed(1);
        if (actions.Pressed(InputAction.Speed2)) RequestSpeed(2);
        if (actions.Pressed(InputAction.Speed3)) RequestSpeed(5);
    }

    /// <inheritdoc/>
    public override IWalkability Walkability => _walkability;

    /// <inheritdoc/>
    public override bool InsideCutRoom(Vector3 at) => false;

    /// <inheritdoc/>
    public override (IReadOnlyList<FactionInfoLine> Contracts, IReadOnlyList<FactionInfoLine> Events) FactionInfo(Func<int, string?> factionName) =>
        ([], []);

    /// <inheritdoc/>
    public override bool Luckyren { get; set; }

    /// <inheritdoc/>
    public override int GroundItemLimit { set { } }

    /// <inheritdoc/>
    public override bool InteriorLampsAllDay { set { } }

    /// <inheritdoc/>
    public override CharacterId Pointed { get; set; }

    /// <inheritdoc/>
    public override Vector3? HighlightCentre { get; set; }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ShownMachines { get; set; } = [];

    /// <inheritdoc/>
    public override bool AllSelectedGrids { get; set; }

    /// <inheritdoc/>
    public override Vector3? ViewEye { get; set; }

    /// <inheritdoc/>
    public override IReadOnlySet<string>? ShownInteriors { get; set; }

    /// <inheritdoc/>
    public override bool StorageLevelsApply { get; set; }

    /// <inheritdoc/>
    public override Func<(float Near, float Gigantic)?>? NearReach { get; set; }

    /// <inheritdoc/>
    public override bool FormationDrag { get; set; }

    /// <inheritdoc/>
    public override bool SquadFormations { get; set; }

    #endregion
}
