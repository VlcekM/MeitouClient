using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Content;
using Meitou.Data.World;
using Meitou.Game.Host.Cameras;
using Meitou.Game.Host.Replica;
using Meitou.Localisation;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replays;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host.Replays;

/// <summary>
/// One replay file listed in the Replays dialog.
/// </summary>
/// <param name="Path">Full path to the <c>.mrep</c> file.</param>
/// <param name="Metadata">Metadata parsed from the file's footer.</param>
/// <param name="SizeBytes">File size in bytes.</param>
public sealed record ReplayEntry(string Path, ReplayMetadata Metadata, long SizeBytes);

/// <summary>
/// Host controller for the Meitou replay system: coordinates single-player (<see cref="WorldReplayRecorder"/>) and multiplayer
/// (<see cref="ReplicaReplayRecorder"/>) recording, the rolling instant-replay RAM buffer (<see cref="ReplayBuffer"/>), standalone <c>.mrep</c>
/// playback (<see cref="OpenFile"/> / <see cref="Leave"/>), and in-place live rewind inside Photo Mode (<see cref="EnterLiveRewind"/> /
/// <see cref="ExitLiveRewind"/>) without losing the live save or server connection.
/// </summary>
sealed class ReplayHost(GameHost host) : IDisposable
{
    #region State

    /// <summary>
    /// Rolling instant-replay RAM buffer shared by single-player and multiplayer live sessions.
    /// </summary>
    readonly ReplayBuffer _buffer = new();

    /// <summary>
    /// Shared loose-sound id resolver for loaded code mods, reused by both <see cref="WorldReplayRecorder"/> and every <see cref="ReplaySession"/>
    /// so a mod sound gets the same id when recorded and when played back.
    /// </summary>
    readonly ModSoundAssets _soundAssets = new(() => host.Modding.Mods?.Mods ?? []);

    /// <summary>
    /// Single-player / listen-server recorder.
    /// </summary>
    WorldReplayRecorder? _worldRecorder;

    /// <summary>
    /// Multiplayer client recorder.
    /// </summary>
    ReplicaReplayRecorder? _replicaRecorder;

    /// <summary>
    /// Last live session epoch seen (resets rolling buffer on world/save swap).
    /// </summary>
    long _recordedEpoch;

    /// <summary>
    /// Metadata captured when manual recording began (initial camera, day, hour, name).
    /// </summary>
    ReplayMetadata? _recordingTemplate;

    /// <summary>
    /// Stashed live session while Photo Mode is temporarily rewinding the rolling RAM buffer.
    /// </summary>
    ClientSession? _stashedLive;

    /// <summary>
    /// Saved camera rig of <see cref="_stashedLive"/> before entering live rewind.
    /// </summary>
    CameraRig.Saved _stashedRig;

    /// <summary>
    /// Whether a standalone replay exit transition is already in flight.
    /// </summary>
    bool _leaving;

    /// <summary>
    /// Transient status toast shown after starting/stopping/saving a replay.
    /// </summary>
    string _notice = "";

    /// <summary>
    /// Timestamp (<see cref="Environment.TickCount64"/>) when <see cref="_notice"/> expires.
    /// </summary>
    long _noticeUntil;

    /// <summary>
    /// Pending destination path for a replay thumbnail PNG requested on the next rendered frame (null when none).
    /// </summary>
    string? _pendingThumbnailPath;

    /// <summary>
    /// Monotonically incremented each time a replay thumbnail PNG finishes writing on disk so the gallery reloads it.
    /// </summary>
    int _thumbnailVersion;

    /// <summary>
    /// True when the next GPU frame should capture a 16:9 thumbnail PNG for a newly started or saved replay.
    /// </summary>
    internal bool ThumbnailRequested => _pendingThumbnailPath is not null;

    /// <summary>
    /// Incremented whenever a new thumbnail finishes writing to disk.
    /// </summary>
    internal int ThumbnailVersion => Volatile.Read(ref _thumbnailVersion);

    /// <summary>
    /// Standalone and live-rewind replay playback bar drawn along the top-center of the screen outside Photo Mode.
    /// </summary>
    public ReplayBar Bar { get; } = new();

    /// <summary>
    /// Folder where <c>.mrep</c> replay files are stored.
    /// </summary>
    public static string Folder => DataFolder.Folder("replays");

    /// <summary>
    /// The active <see cref="ReplaySession"/> if currently viewing a standalone replay or rewinding live inside Photo Mode; null otherwise.
    /// </summary>
    public ReplaySession? ActiveSession => host.Session as ReplaySession;

    /// <summary>
    /// True while viewing either a standalone <c>.mrep</c> replay or a live Photo Mode rewind.
    /// </summary>
    public bool InReplay => ActiveSession is not null;

    /// <summary>
    /// True while viewing a standalone <c>.mrep</c> replay (not a live Photo Mode rewind).
    /// </summary>
    public bool InStandaloneReplay => ActiveSession is { IsLiveRewind: false };

    /// <summary>
    /// True while temporarily rewinding the live RAM rolling buffer inside Photo Mode.
    /// </summary>
    public bool InLiveRewind => ActiveSession is { IsLiveRewind: true };

    /// <summary>
    /// True when manual disk recording is currently running.
    /// </summary>
    public bool IsRecording => (_worldRecorder?.IsRecordingFile ?? false) || (_replicaRecorder?.IsRecordingFile ?? false);

    /// <summary>
    /// True when the rolling RAM buffer has enough frames to rewind or save an instant-replay clip.
    /// </summary>
    public bool HasBufferedFrames => _buffer.FrameCount > 1;

    /// <summary>
    /// Duration currently held in the rolling RAM buffer, in game seconds.
    /// </summary>
    public double BufferedDurationSeconds => _buffer.DurationSeconds;

    /// <summary>
    /// Number of frames currently held in the rolling RAM buffer.
    /// </summary>
    public int BufferedFrameCount => _buffer.FrameCount;

    /// <summary>
    /// Compressed bytes currently held in the rolling RAM buffer.
    /// </summary>
    public long BufferedBytes => _buffer.TotalBytes;

    /// <summary>
    /// Active transient status message, or empty when none is showing.
    /// </summary>
    public string Notice => Environment.TickCount64 < _noticeUntil ? _notice : "";

    /// <summary>
    /// Duration of the active manual disk recording in game seconds (0 when not recording).
    /// </summary>
    public double RecordingDurationSeconds => _worldRecorder is { IsRecordingFile: true } w ? w.FileDurationSeconds
        : _replicaRecorder is { IsRecordingFile: true } r ? r.FileDurationSeconds
        : 0;

    /// <summary>
    /// Short HUD label shown in the corner while manually recording (null when idle).
    /// </summary>
    public string? RecordingIndicator => !IsRecording ? null : Loc.Tr("REC  {1}", FormatTime(RecordingDurationSeconds));

    #endregion

    #region Per-frame capture

    /// <summary>
    /// Called once per frame after simulation ticks: keeps buffer settings in sync, captures local world ticks, and attaches multiplayer recording
    /// when a replica link is live.
    /// </summary>
    public void StepFrame()
    {
        if (host.GameOptions.Server || host.Duel.IsDuel || host.GameOptions.PlayBench is not null || host.GameOptions.NoPopulation)
            return;

        bool titleOrLoading = host.TitleScreen.TitleVisible || host.Transitions.Covered || host.Transitions.ActiveSceneLoad is not null;
        if (InReplay || titleOrLoading) return;

        // A timed screenshot exits without consuming the instant replay. Keep explicit file recordings and the user's preference intact.
        if (host.Transitions.CaptureOnly && !IsRecording) return;

        SyncBufferConfig();

        if (host.Session is WorldSession local)
        {
            if (_recordedEpoch != local.Epoch) ResetForNewSession(local.Epoch);
            _replicaRecorder?.Detach();
            EnsureWorldRecorder().CaptureIfDue(local.World);
        }
        else if (host.Replica is { } replica && host.Session is ReplicaSession)
        {
            if (_recordedEpoch != host.Session.Epoch) ResetForNewSession(host.Session.Epoch);
            _worldRecorder?.ResetWorld();
            var rec = EnsureReplicaRecorder();
            rec.BufferEnabled = host.Config.InstantReplay;
            rec.Attach(replica.Link);
        }
    }

    /// <summary>
    /// Synchronizes an active <see cref="ReplaySession"/> when a Cinema camera flight or PNG sequence recording begins: seeks to the A marker (or
    /// keeps the current position when none is set) and starts playback so camera motion and world action advance in lockstep.
    /// </summary>
    public void SyncCinemaStart(bool recording)
    {
        if (ActiveSession is not { } replay) return;

        if (replay.LoopInFrame is { } start) replay.SeekToFrame(start);
        else if (recording && replay.CurrentFrame >= replay.FrameCount - 1) replay.SeekToFrame(0);

        replay.Playing = true;
    }

    /// <summary>
    /// Pauses the replay when a Cinema PNG sequence recording finishes.
    /// </summary>
    public void SyncCinemaRecordingEnd()
    {
        if (ActiveSession is { } replay) replay.Playing = false;
    }

    /// <summary>
    /// Applies current <see cref="UserConfig"/> instant-replay settings to the buffer and recorders.
    /// </summary>
    void SyncBufferConfig()
    {
        bool enabled = host.Config.InstantReplay;
        _buffer.MaxSeconds = Math.Clamp(host.Config.InstantReplaySeconds, 15, 600);
        if (_worldRecorder is not null) _worldRecorder.BufferEnabled = enabled;
        if (_replicaRecorder is not null) _replicaRecorder.BufferEnabled = enabled;
        if (!enabled && _buffer.FrameCount > 0) _buffer.Clear();
    }

    /// <summary>
    /// Resets rolling buffer and active manual recording when switching worlds or saves.
    /// </summary>
    void ResetForNewSession(long nextEpoch)
    {
        if (IsRecording) StopRecording();
        _buffer.Clear();
        _worldRecorder?.ResetWorld();
        _recordedEpoch = nextEpoch;
    }

    /// <summary>
    /// Lazily creates <see cref="_worldRecorder"/>.
    /// </summary>
    WorldReplayRecorder EnsureWorldRecorder()
    {
        _worldRecorder ??= new WorldReplayRecorder(_buffer, ReplayFormat.DefaultKeyframeIntervalTicks) { SoundAssets = _soundAssets };
        _worldRecorder.BufferEnabled = host.Config.InstantReplay;
        return _worldRecorder;
    }

    /// <summary>
    /// Lazily creates <see cref="_replicaRecorder"/>.
    /// </summary>
    ReplicaReplayRecorder EnsureReplicaRecorder()
    {
        _replicaRecorder ??= new ReplicaReplayRecorder(_buffer, keyframeSeconds: 2.0);
        _replicaRecorder.BufferEnabled = host.Config.InstantReplay;
        return _replicaRecorder;
    }

    #endregion

    #region Manual recording and instant clips

    /// <summary>
    /// Starts or stops manual <c>.mrep</c> recording.
    /// </summary>
    public bool ToggleRecording()
    {
        if (IsRecording)
        {
            StopRecording();
            return false;
        }

        return StartRecording() is not null;
    }

    /// <summary>
    /// Starts streaming a new <c>.mrep</c> file to <see cref="Folder"/> for the active single-player or multiplayer session; returns the file path or
    /// null when recording cannot start.
    /// </summary>
    public string? StartRecording(string? name = null)
    {
        if (InReplay || host.TitleScreen.TitleVisible || host.Transitions.Covered)
        {
            Say(Loc.Tr("Cannot record a replay here."));
            return null;
        }

        if (IsRecording) StopRecording();

        string displayName = string.IsNullOrWhiteSpace(name) ? DefaultClipName("Replay") : name.Trim();
        string path = UniqueFilePath(displayName);
        _recordingTemplate = BuildMetadata(displayName, multiplayer: host.Replica is not null);

        if (host.Session is WorldSession local)
        {
            var rec = EnsureWorldRecorder();
            rec.StartFile(path);
            rec.CaptureIfDue(local.World);
        }
        else if (host.Replica is { } replica)
        {
            var rec = EnsureReplicaRecorder();
            rec.Attach(replica.Link);
            rec.StartFile(path);
        }
        else
        {
            return null;
        }

        RequestThumbnail(path);
        Console.WriteLine($"replay    recording to {path}");
        Say(Loc.Tr("Recording replay..."));
        return path;
    }

    /// <summary>
    /// Stops manual recording and finalizes the <c>.mrep</c> file; returns its saved path or null if not recording.
    /// </summary>
    public string? StopRecording()
    {
        string? path = _worldRecorder?.RecordingPath ?? _replicaRecorder?.RecordingPath;
        var template = _recordingTemplate;
        _recordingTemplate = null;

        ReplayMetadata? saved = null;
        if (_worldRecorder is { IsRecordingFile: true } w) saved = w.StopFile(template);
        else if (_replicaRecorder is { IsRecordingFile: true } r) saved = r.StopFile(template);

        if (saved is null || path is null) return null;

        if (!File.Exists(ThumbnailPathOf(path))) RequestThumbnail(path);
        Console.WriteLine($"replay    saved {path} ({saved.FrameCount} frames, {saved.DurationSeconds:0.0} s)");
        Say(Loc.Tr("Saved replay: {1}", saved.Name));
        return path;
    }

    /// <summary>
    /// Saves the rolling RAM instant-replay buffer (or the active replay's A-B range) immediately to a <c>.mrep</c> file on disk.
    /// </summary>
    public string? SaveInstantReplay(string? name = null, int? fromFrame = null, int? toFrame = null)
    {
        string displayName = string.IsNullOrWhiteSpace(name) ? DefaultClipName("Clip") : name.Trim();
        string path = UniqueFilePath(displayName);

        // Inside a replay (live rewind or standalone), export the active A..B slice or whole replay.
        if (ActiveSession is { } active)
        {
            int start = fromFrame ?? active.LoopInFrame ?? 0;
            int end = toFrame ?? active.LoopOutFrame ?? (active.FrameCount - 1);
            var meta = BuildMetadata(displayName, multiplayer: active.Metadata.Multiplayer) with
            {
                InitialCamera = CaptureCamera(),
                StartGameDay = active.Metadata.StartGameDay,
                StartHourOfDay = active.Metadata.StartHourOfDay,
                CharacterCount = active.Metadata.CharacterCount,
                SeatId = active.Metadata.SeatId,
                FrameRate = active.Metadata.FrameRate,
                WireVersion = active.Metadata.WireVersion > 0 ? active.Metadata.WireVersion : HubProtocol.Version,
            };

            if (active.Source is ReplayMemorySource mem)
            {
                var saved = mem.SaveSlice(path, meta, start, end);
                RequestThumbnail(path);
                Console.WriteLine($"replay    saved clip {path} ({saved.FrameCount} frames, {saved.DurationSeconds:0.0} s)");
                Say(Loc.Tr("Saved clip: {1}", saved.Name));
                return path;
            }

            // Export slice from an open disk ReplayReader.
            int alignedStart = active.Source.KeyframeAtOrBefore(Math.Clamp(start, 0, active.FrameCount - 1));
            int clampedEnd = Math.Clamp(end, alignedStart, active.FrameCount - 1);
            var slice = new List<ReplayBufferedFrame>(clampedEnd - alignedStart + 1);
            for (int i = alignedStart; i <= clampedEnd; i++)
            {
                var info = active.Source.FrameAt(i);
                slice.Add(new ReplayBufferedFrame(info.Tick, info.GameSeconds, info.IsKeyframe, active.Source.ReadPayload(i)));
            }

            ushort flags = (ushort)(ReplayFormat.FlagHasEvents | (meta.Multiplayer ? ReplayFormat.FlagMultiplayer : 0));
            var exported = ReplayWriter.WriteAll(path, meta, slice, flags);
            RequestThumbnail(path);
            Console.WriteLine($"replay    exported clip {path} ({exported.FrameCount} frames, {exported.DurationSeconds:0.0} s)");
            Say(Loc.Tr("Saved clip: {1}", exported.Name));
            return path;
        }

        if (_buffer.FrameCount < 2)
        {
            Say(Loc.Tr("Instant replay buffer is empty."));
            return null;
        }

        var template = BuildMetadata(displayName, multiplayer: host.Replica is not null);
        if (_buffer.SaveClip(path, template, fromFrame, toFrame) is not { } result)
        {
            Say(Loc.Tr("Instant replay buffer is empty."));
            return null;
        }

        RequestThumbnail(path);
        Console.WriteLine($"replay    saved instant clip {path} ({result.FrameCount} frames, {result.DurationSeconds:0.0} s)");
        Say(Loc.Tr("Saved clip: {1}", result.Name));
        return path;
    }

    #endregion

    #region Live Photo Mode rewind

    /// <summary>
    /// Switches <see cref="GameHost.Session"/> temporarily to an in-memory <see cref="ReplaySession"/> snapshot of the rolling RAM buffer while
    /// keeping the live <see cref="WorldSession"/> or <see cref="ReplicaSession"/> alive and paused behind it. Calling <see cref="ExitLiveRewind"/>
    /// (or leaving Photo Mode) restores the live session seamlessly.
    /// </summary>
    public bool EnterLiveRewind(double? seekBackSeconds = null)
    {
        if (InReplay) return true;
        if (host.Replica is { Ended: true }) return false;
        if (_buffer.FrameCount < 2) return false;

        var live = host.Session;
        var template = BuildMetadata("Live Rewind", multiplayer: host.Replica is not null);
        var source = _buffer.Snapshot(template);
        if (source is null || source.FrameCount < 2) return false;

        var (ground, walkability) = host.BootHost.SessionBase;
        var bounds = (host.Scene.X0, host.Scene.Z0, host.Scene.X1, host.Scene.Z1);
        var records = BuildRecords();
        var replay = new ReplaySession(source, records, _soundAssets, host.Scene.Focus, bounds, ground, host.Config.TickRate,
            walkability, live.Bindings, isLiveRewind: true, filePath: null, startAtEnd: true, ownsSource: true);

        AttachDrivers(replay, walkability, source.Metadata.Multiplayer);

        _stashedLive = live;
        _stashedRig = live.Camera.Save();

        // Keep the exact Photo Mode free camera pose and controls when swapping to the rewind session.
        replay.Camera.Restore(_stashedRig);
        replay.Camera.Free.Photo = live.Camera.Free.Photo;
        replay.Camera.Free.Roll = live.Camera.Free.Roll;

        host.BloodDecals.StashLiveBlood();
        live.HandTo(replay);
        host.Session = replay;
        host.Player.UseSession(replay);
        host.BloodDecals.BeginLiveRewind(replay);

        if (seekBackSeconds is { } back && back > 0)
            replay.SeekToSeconds(Math.Max(0, replay.DurationSeconds - back));

        Bar.Visible = true;
        Console.WriteLine($"replay    live rewind entered ({replay.FrameCount} frames, {replay.DurationSeconds:0.0} s)");
        return true;
    }

    /// <summary>
    /// Toggles live-rewind Replay Mode from a live game (or exits standalone replay back to the title screen).
    /// </summary>
    public bool ToggleReplayMode()
    {
        if (InLiveRewind)
        {
            ExitLiveRewind();
            return false;
        }

        if (InStandaloneReplay)
        {
            Leave();
            return false;
        }

        if (host.TitleScreen.TitleVisible || host.Transitions.Covered) return false;

        if (!EnterLiveRewind())
        {
            Say(Loc.Tr("Instant replay buffer is empty."));
            return false;
        }

        return true;
    }

    /// <summary>
    /// Restores a saved simulation clock speed state onto the stashed live session (used when Photo Mode exits while live rewind remains open).
    /// </summary>
    internal void RestoreStashedLiveClock(SimulationClock.SpeedState saved) => _stashedLive?.Simulation.RestoreSpeeds(saved);

    /// <summary>
    /// Leaves live Photo Mode rewind and restores the stashed live session untouched.
    /// </summary>
    public void ExitLiveRewind()
    {
        if (_stashedLive is not { } live) return;

        var rewind = host.Session as ReplaySession;
        var photoControls = rewind?.Camera.Free.Photo;
        float roll = rewind?.Camera.Free.Roll ?? 0;
        var saved = rewind?.Camera.Save();

        _stashedLive = null;
        if (rewind is not null) rewind.HandTo(live);
        host.Session = live;
        host.Player.UseSession(live);

        if (saved is { } rig) live.Camera.Restore(rig);
        live.Camera.Free.Photo = photoControls;
        live.Camera.Free.Roll = roll;

        // Re-publish live world's terrain/map patches so any rewind patches are replaced.
        if (live is WorldSession ws)
        {
            ws.World.Terrain.PublishTo(TerrainEditLayer.Shared);
            ws.World.Maps.PublishTo(TerrainEditLayer.Shared);
        }
        else if (live is ReplicaSession rs)
        {
            rs.RepublishGround();
        }

        host.BloodDecals.RestoreLiveBlood(live);
        rewind?.Dispose();
        Console.WriteLine("replay    returned to live session");
    }

    #endregion

    #region Standalone .mrep playback

    /// <summary>
    /// Opens a saved <c>.mrep</c> file as a standalone replay viewer under the loading screen (from Title, Pause menu, <c>--replay</c>, or console).
    /// </summary>
    public bool OpenFile(string path)
    {
        if (!File.Exists(path))
        {
            Say(Loc.Tr("Replay file not found."));
            return false;
        }

        if (host.Transitions.ActiveSceneLoad is not null || _leaving) return false;
        if (IsRecording) StopRecording();
        if (InLiveRewind) ExitLiveRewind();

        ReplayReader reader;
        try
        {
            reader = ReplayReader.Open(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Say(Loc.Tr("Could not open replay: {1}", e.Message));
            return false;
        }

        if (reader.FrameCount == 0)
        {
            reader.Dispose();
            Say(Loc.Tr("Replay file has no frames."));
            return false;
        }

        if (reader.Metadata.WireVersion is > 0 and not HubProtocol.Version)
        {
            int recorded = reader.Metadata.WireVersion;
            reader.Dispose();
            Say(Loc.Tr("Incompatible replay version ({1}, current {2}).", recorded, HubProtocol.Version));
            return false;
        }

        // Validate frame 0 before leaving the active world or disconnecting from a multiplayer server.
        try
        {
            var probe = new ReplicaAssembler(reader.Metadata.SeatId, BuildRecords());
            probe.Apply(reader.ReadPayload(0), compose: false, includeEvents: false);
        }
        catch (Exception e) when (e is WireException or InvalidDataException or EndOfStreamException or ArgumentException or KeyNotFoundException)
        {
            reader.Dispose();
            Say(Loc.Tr("Could not decode replay: {1}", e.Message));
            return false;
        }

        host.Photo?.Abandon();
        host.Sound.AudioGameStarts();
        Vector3? focus = reader.Metadata.InitialCamera?.Target;
        bool fromTitle = host.Player.TitleOpen;
        (int Frame, long Tick, BloodMark Mark)[]? bloodTimeline = null;

        host.Transitions.StartSceneLoad(fromTitle, null,
            SceneTransitions.Stage("navmesh", () => PrepareNavmesh(reader, focus)),
            SceneTransitions.Stage("index", () => Task.Run(() => bloodTimeline = ReplaySession.ScanBloodTimeline(reader, _soundAssets))),
            SceneTransitions.Stage("build", () =>
            {
                SwapToReplay(reader, path, bloodTimeline);
                return null;
            }));
        host.Transitions.SkyArrival?.ClimbAtOnce();
        return true;
    }

    /// <summary>
    /// Prepares empty navmesh zones around <paramref name="focus"/> for standalone replay playback.
    /// </summary>
    Task PrepareNavmesh(ReplayReader reader, Vector3? focus)
    {
        var load = host.Transitions.ActiveSceneLoad;
        if (load is not null) load.Rollback = reader.Dispose;

        var task = host.Saves.PrepareEmptyNavmesh(focus, out var rollback);
        if (load is not null)
        {
            load.Rollback = () =>
            {
                host.Saves.RestoreNavmesh(rollback);
                reader.Dispose();
            };
        }

        return task;
    }

    /// <summary>
    /// Installs the standalone <see cref="ReplaySession"/> in place of the current session.
    /// </summary>
    void SwapToReplay(ReplayReader reader, string path, (int Frame, long Tick, BloodMark Mark)[]? bloodTimeline)
    {
        var (ground, walkability) = host.BootHost.SessionBase;
        var bounds = (host.Scene.X0, host.Scene.Z0, host.Scene.X1, host.Scene.Z1);
        var records = BuildRecords();
        var session = new ReplaySession(reader, records, _soundAssets, host.Scene.Focus, bounds, ground, host.Config.TickRate,
            walkability, host.Session.Bindings, isLiveRewind: false, filePath: path, startAtEnd: false, ownsSource: true,
            bloodTimeline: bloodTimeline);

        if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = null;
        AttachDrivers(session, walkability, reader.Metadata.Multiplayer);

        _replicaRecorder?.Detach();
        if (host.Replica is not null) host.Servers.DisconnectForReplay();
        if (host.ServerHub is not null)
        {
            host.ServerHub.Dispose();
            host.ServerHub = null;
        }

        var old = host.Session;
        old.HandTo(session);
        host.Session = session;
        host.Player.UseSession(session);
        host.Player.MessageRoller.Clear();
        SettingsLink.ApplyUserConfig(host, null);
        old.Dispose();

        host.Population = null;
        host.PlayerSquad = null;
        host.Saves.StartedNew();
        host.BootHost.ConfigureSession();

        PlaceInitialCamera(session, reader.Metadata.InitialCamera);
        Bar.Visible = true;
        host.Transitions.SettleServerWorld();
        Console.WriteLine($"replay    playing {path} ({session.FrameCount} frames, {session.DurationSeconds:0.0} s)");
    }

    /// <summary>
    /// Places the replay camera at <paramref name="saved"/> or at the first character in frame 0.
    /// </summary>
    static void PlaceInitialCamera(ReplaySession session, ReplayCamera? saved)
    {
        if (saved is not null)
        {
            if (saved.IsFree)
            {
                var forward = Vector3.Normalize(saved.Target - saved.Eye);
                if (!float.IsFinite(forward.X)) forward = Vector3.UnitZ;
                session.Camera.TakeOver(new CameraState(saved.Eye, forward, Vector3.UnitY, saved.Target, saved.Yaw, saved.Pitch, saved.Distance, true),
                    strategy: false);
            }
            else
            {
                session.Camera.Place(new Vector2(saved.TargetX, saved.TargetZ), saved.Yaw, saved.Pitch, Math.Max(40, saved.Distance), saved.TargetY);
            }

            return;
        }

        if (session.CurrentSnapshot.Characters.Count > 0)
        {
            var c = session.CurrentSnapshot.Characters[0];
            session.Camera.Place(new Vector2(c.Position.X, c.Position.Z), 0, 0.45f, 180, c.Position.Y);
        }
    }

    /// <summary>
    /// Leaves a standalone replay and reloads the title world under the loading screen.
    /// </summary>
    public void Leave()
    {
        if (_leaving || !InStandaloneReplay || host.Transitions.ActiveSceneLoad is not null) return;

        host.Photo?.Abandon();
        _leaving = true;
        host.NewGame.LoadTitleWorld(InstallTitleSession, notice: null, then: () => null);
        if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = () => _leaving = false;
    }

    /// <summary>
    /// Swaps the standalone <see cref="ReplaySession"/> back to a fresh title <see cref="WorldSession"/>.
    /// </summary>
    void InstallTitleSession(StandardSystemSet built)
    {
        var view = host.Session.Camera.Current;
        var (ground, walkability) = host.BootHost.SessionBase;
        var constants = host.PopData?.Bodies.Constants;
        var session = host.BootHost.MakeWorldSession(ground, walkability, built.Systems, constants, host.Session.Bindings);
        if (host.Transitions.ActiveSceneLoad is { } load) load.Rollback = null;

        _leaving = false;
        var old = host.Session;
        old.HandTo(session);
        host.Session = session;
        host.Player.UseSession(session);
        SettingsLink.ApplyUserConfig(host, null);
        old.Dispose();

        host.Session.Camera.Place(new Vector2(view.Target.X, view.Target.Z), view.Yaw, view.Pitch, view.Distance, view.Target.Y);
        host.BootHost.ConfigureWorldSession();
        host.BootHost.ConfigureLevelEditor();
        Console.WriteLine("replay    left replay viewer");
    }

    #endregion

    #region Library and helpers

    /// <summary>
    /// Lists all valid <c>.mrep</c> files in <see cref="Folder"/>, newest first.
    /// </summary>
    public static List<ReplayEntry> ListReplays()
    {
        var list = new List<ReplayEntry>();
        if (!Directory.Exists(Folder)) return list;

        foreach (string path in Directory.EnumerateFiles(Folder, "*" + ReplayFormat.Extension))
        {
            if (ReplayReader.TryReadMetadata(path) is not { } meta) continue;

            long size = new FileInfo(path).Length;
            list.Add(new ReplayEntry(path, meta, size));
        }

        list.Sort(static (a, b) => b.Metadata.CreatedUtc.CompareTo(a.Metadata.CreatedUtc));
        return list;
    }

    /// <summary>
    /// Sibling thumbnail PNG path for a <c>.mrep</c> replay file.
    /// </summary>
    public static string ThumbnailPathOf(string mrepPath) => Path.ChangeExtension(mrepPath, ".png");

    /// <summary>
    /// Requests a 16:9 thumbnail PNG capture on the next rendered frame for <paramref name="mrepPath"/>.
    /// </summary>
    internal void RequestThumbnail(string mrepPath)
    {
        if (host.WorldOptions.Headless) return;

        _pendingThumbnailPath = ThumbnailPathOf(mrepPath);
    }

    /// <summary>
    /// Receives the captured world framebuffer pixels for a pending replay thumbnail and writes a downscaled 16:9 PNG on a background worker.
    /// </summary>
    internal void CompleteThumbnail(byte[]? rgba, int width, int height)
    {
        string? dest = _pendingThumbnailPath;
        _pendingThumbnailPath = null;
        if (dest is null || rgba is null || width <= 0 || height <= 0) return;

        _ = Task.Run(() =>
        {
            try
            {
                byte[] png = GameSaves.EncodePreviewPng(rgba, width, height);
                Directory.CreateDirectory(Path.GetDirectoryName(dest) ?? Folder);
                string tmp = dest + ".tmp";
                File.WriteAllBytes(tmp, png);
                File.Move(tmp, dest, overwrite: true);
                Interlocked.Increment(ref _thumbnailVersion);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Best-effort preview thumbnail; replay file itself is unaffected.
            }
        });
    }

    /// <summary>
    /// Deletes a saved replay file and its sibling thumbnail PNG (if any) from disk.
    /// </summary>
    public bool DeleteReplay(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            string thumb = ThumbnailPathOf(path);
            if (File.Exists(thumb)) File.Delete(thumb);
            Say(Loc.Tr("Replay deleted."));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say(Loc.Tr("Could not delete replay: {1}", e.Message));
            return false;
        }
    }

    /// <summary>
    /// Renames a saved replay's display name in its metadata footer.
    /// </summary>
    public bool RenameReplay(string path, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0) return false;

        bool ok = ReplayReader.TryUpdateName(path, newName);
        if (ok) Say(Loc.Tr("Renamed replay to {1}", newName));
        return ok;
    }

    /// <summary>
    /// Opens <see cref="Folder"/> in the operating system's file browser.
    /// </summary>
    public void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            if (host.WorldOptions.Headless)
            {
                Say(Folder);
                return;
            }

            Process.Start(new ProcessStartInfo { FileName = Folder, UseShellExecute = true })?.Dispose();
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Say(Loc.Tr("Cannot open replays folder: {1}", e.Message));
        }
    }

    /// <summary>
    /// Shows a short transient status message on screen.
    /// </summary>
    public void Say(string text, int durationMs = 3000)
    {
        _notice = text;
        _noticeUntil = Environment.TickCount64 + durationMs;
    }

    /// <summary>
    /// Attaches client-side animation, ragdoll, and derived event drivers to <paramref name="session"/> for multiplayer recordings (single-player
    /// recordings already store exact per-frame animation layers and ragdoll <see cref="Data.Characters.BonePose"/> snapshots directly).
    /// </summary>
    void AttachDrivers(ReplaySession session, IWalkability walkability, bool multiplayer)
    {
        if (!multiplayer) return;

        session.Derive(() => host.Scene.Database, () => host.AnimationLibrary);

        if (host.AnimationLibrary is { } library && host.AnimationLengths is { } lengths && host.PopData is { } animData)
            session.Animations = new ReplicaAnimations(library, lengths, host.CharacterRigs, animData.Bodies.Constants.AnimationBlendRate);

        if (host.CharacterRigs is { } rigs && host.PopData is { } data)
            session.Ragdolls = new ReplicaRagdolls(rigs, host.RagdollGeometry, data.BodyOptions, walkability);
    }

    /// <summary>
    /// Builds the record lookup table used by <see cref="ReplicaAssembler"/> to resolve appearances and items.
    /// </summary>
    WorldRecords? BuildRecords()
    {
        if (host.Scene.Database is not { } db) return null;

        return new WorldRecords(db, host.SaveLevels ?? WorldLevelData.Load(host.Install));
    }

    /// <summary>
    /// Captures the current camera pose for replay metadata.
    /// </summary>
    ReplayCamera CaptureCamera()
    {
        var cam = host.Camera;
        return new ReplayCamera(cam.Target.X, cam.Target.Y, cam.Target.Z, cam.Yaw, cam.Pitch, cam.Distance, host.Session.Camera.IsFree,
            cam.Eye.X, cam.Eye.Y, cam.Eye.Z);
    }

    /// <summary>
    /// Builds a <see cref="ReplayMetadata"/> template from the active session.
    /// </summary>
    ReplayMetadata BuildMetadata(string name, bool multiplayer)
    {
        var snap = host.Session.CurrentSnapshot;
        var mods = host.Player?.TitleMenu.Mods?.Rows.Where(static r => !r.Separator).Select(static r => r.Name).ToArray() ?? [];
        return new ReplayMetadata
        {
            Name = name,
            CreatedUtc = DateTime.UtcNow,
            FrameRate = multiplayer ? (host.Replica?.Welcome?.SendRate ?? 15) : SimulationClock.TickRate,
            WireVersion = HubProtocol.Version,
            StartTick = snap.Tick,
            EndTick = snap.Tick,
            StartGameDay = host.Session.ShownDay,
            StartHourOfDay = host.Session.ShownHourOfDay,
            CharacterCount = snap.Characters.Count,
            SeatId = snap.Viewer.SeatId,
            Multiplayer = multiplayer,
            InitialCamera = CaptureCamera(),
            Mods = mods,
        };
    }

    /// <summary>
    /// Default timestamped name for a replay or instant-replay clip.
    /// </summary>
    static string DefaultClipName(string prefix) =>
        string.Create(CultureInfo.InvariantCulture, $"{prefix} {DateTime.Now:yyyy-MM-dd HH-mm-ss}");

    /// <summary>
    /// Sanitizes <paramref name="displayName"/> into a unique <c>.mrep</c> path inside <see cref="Folder"/>.
    /// </summary>
    static string UniqueFilePath(string displayName)
    {
        Directory.CreateDirectory(Folder);
        var invalid = Path.GetInvalidFileNameChars();
        string safe = new([.. displayName.Select(c => invalid.Contains(c) ? '_' : c)]);
        if (string.IsNullOrWhiteSpace(safe)) safe = DefaultClipName("Replay");

        string candidate = Path.Combine(Folder, safe + ReplayFormat.Extension);
        for (int n = 2; File.Exists(candidate); n++)
            candidate = Path.Combine(Folder, $"{safe} ({n}){ReplayFormat.Extension}");

        return candidate;
    }

    /// <summary>
    /// Formats a replay duration in seconds as <c>mm:ss</c> or <c>h:mm:ss</c>.
    /// </summary>
    public static string FormatTime(double seconds, bool tenths = false)
    {
        seconds = Math.Max(0, seconds);
        int totalSeconds = (int)Math.Floor(seconds);
        int hours = totalSeconds / 3600;
        int minutes = (totalSeconds % 3600) / 60;
        int secs = totalSeconds % 60;
        int tenth = (int)Math.Floor((seconds - totalSeconds) * 10);

        if (hours > 0)
            return tenths ? $"{hours}:{minutes:00}:{secs:00}.{tenth}" : $"{hours}:{minutes:00}:{secs:00}";

        return tenths ? $"{minutes:00}:{secs:00}.{tenth}" : $"{minutes:00}:{secs:00}";
    }

    /// <summary>
    /// Stops any active recording and releases recorders.
    /// </summary>
    public void Dispose()
    {
        if (InLiveRewind) ExitLiveRewind();
        _worldRecorder?.Dispose();
        _replicaRecorder?.Dispose();
    }

    #endregion
}
