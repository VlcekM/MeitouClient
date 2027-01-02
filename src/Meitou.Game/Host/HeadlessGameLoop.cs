using System.Diagnostics;
using System.Numerics;
using Meitou.Game.DevTools;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Particles;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Ui;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// The game loop without a graphics device (<c>--no-gpu</c>, docs/launch-options.md "Without a GPU"): the world boots on the CPU
/// (<see cref="GameBoot.BootWithoutGpu"/>) and each frame steps what the rendered loops step besides drawing: the world's ticks and what follows
/// them, the camera rig, the interface's controls, the code mods' frames (the Lua mods run in the world's tick), the weather and hazards the
/// simulation reads, the interior view and the control channel. No Vulkan, Metal, window or sound is loaded; frames run at the frame limit (30
/// unless <c>--fps-limit</c>, 0 uncapped).
/// </summary>
sealed class HeadlessGameLoop(GameHost host)
{
    #region Run

    /// <summary>
    /// The frame rate without <c>--fps-limit</c>: the control tick's.
    /// </summary>
    const int DefaultFpsLimit = 30;

    /// <summary>
    /// The exit code of a server that cannot open a port of its own (<see cref="StartServer"/>; docs/dedicated-server.md).
    /// </summary>
    internal const int ListenFailedExit = 8;

    /// <summary>
    /// The frame limit (0: uncapped).
    /// </summary>
    int _fpsLimit;

    /// <summary>
    /// The run's clock, from the first frame.
    /// </summary>
    readonly Stopwatch _clock = new();

    /// <summary>
    /// The clock's seconds at the last frame.
    /// </summary>
    double _last;

    /// <summary>
    /// The frames stepped.
    /// </summary>
    long _frames;

    /// <summary>
    /// The world's effect groups (null with <c>--no-particles</c>, as the renderer's).
    /// </summary>
    HeadlessEffects? _effects;

    /// <summary>
    /// The world's buildings (null with <c>--no-objects</c>, as the renderer's).
    /// </summary>
    HeadlessObjects? _objects;

    /// <summary>
    /// The points <see cref="_objects"/> lays out zones around (the camera's target, the player's characters), refilled each frame.
    /// </summary>
    readonly List<Vector3> _objectPoints = [];

    /// <summary>
    /// The replication hub of <c>--server --listen</c> (null without it).
    /// </summary>
    ServerHubHost? _hub;

    /// <summary>
    /// Source RCON TCP server for <c>--rcon-port</c> (null when disabled).
    /// </summary>
    Multiplayer.RconServer? _rcon;

    /// <summary>
    /// Dedicated HTTP listener and its frame-thread queue.
    /// </summary>
    Administration.AdminSite? _site;

    /// <summary>
    /// Operator commands executed over <see cref="_rcon"/> (null when disabled).
    /// </summary>
    Multiplayer.RconCommands? _rconCommands;

    /// <summary>
    /// The end of a server whose host has gone (<c>--stop-with-host</c>): its game saved, then the run ends; null until then.
    /// </summary>
    Multiplayer.HostedServerStop? _hostedStop;

    /// <summary>
    /// The server's clock as its players ask for it (null without a hub).
    /// </summary>
    ServerClockPolicy? _clockPolicy;

    /// <summary>
    /// The dedicated server's load controller, absent in a hosted game and in local headless runs.
    /// </summary>
    ServerWorkload? _workload;

    /// <summary>
    /// Loop costs between hub reports on a dedicated server.
    /// </summary>
    ServerLoopProfile? _loopProfile;

    /// <summary>
    /// Background paced Linux huge-page promoter (null when disabled or on non-Linux hosts).
    /// </summary>
    Platform.LinuxHugePages? _hugePages;

    /// <summary>
    /// Dedicated-server background GC safety net (null outside dedicated servers).
    /// </summary>
    ServerGcMonitor? _gcMonitor;

    /// <summary>
    /// The run ends after this frame (the exit button, Esc, the script's end).
    /// </summary>
    bool _quit;

    /// <summary>
    /// Boots the world, connects the interface and the control channel, then steps frames until the run ends; returns the exit code.
    /// </summary>
    internal int Run()
    {
        bool dedicated = host.GameOptions.Server && !host.GameOptions.StopWithHost;
        var serverOptions = host.GameOptions.ServerSettings();
        if (dedicated && serverOptions is { PinCores: true })
        {
            Platform.LinuxAffinity.Configure(enabled: true);
            Platform.LinuxAffinity.PinCurrentToTick();
        }

        if (LoadWorld() is { } exit) return exit;

        ConnectInterface();
        host.AgentChannel.InitControl();
        ConnectPlayBench();
        if (StartServer() is { } failed) return failed;

        _fpsLimit = host.GameOptions.FpsLimit ?? DefaultFpsLimit;
        if (host.Nav is not null) host.Nav.Covered = false;
        WorldFrame.FinishLoadingGc(sustainedLowLatency: !host.GameOptions.Server);
        using var profile = _workload is null ? null : new ServerLoopProfile();
        _loopProfile = profile;
        if (dedicated) _gcMonitor = new ServerGcMonitor();
        if (dedicated && serverOptions is { HugePages: true }) _hugePages = Platform.LinuxHugePages.Start();
        Console.WriteLine($"no-gpu    world ready; frame limit {(_fpsLimit > 0 ? _fpsLimit + " fps" : "none")}, "
            + $"control tick {host.Session.Ticks.TickRate:0} Hz, world tick {SimulationClock.TickRate:0} per game second");

        _clock.Start();
        while (!_quit && Frame()) { }

        ShutDown();
        return host.AgentChannel.ControlExitCode;
    }

    /// <summary>
    /// Starts the hub of <c>--listen</c>, then RCON and the admin page when set; the exit code <see cref="ListenFailedExit"/> when one of them cannot
    /// open its port (<see cref="ListenFailure"/>), the reason logged in one line, else null. The Host dialog points its player to that log.
    /// </summary>
    int? StartServer()
    {
        try
        {
            StartListeners();
            return null;
        }
        catch (ListenFailedException e)
        {
            Console.Error.WriteLine($"{e.Service,-10}cannot listen: {e.Message}");
            host.ServerHub = null;
            _rcon?.Dispose();
            _hub?.Dispose();
            return ListenFailedExit;
        }
    }

    /// <summary>
    /// <see cref="StartServer"/>'s listeners, which throw what they meet: the hub, then RCON and the admin page, which act through the host's
    /// actions and the server's clock.
    /// </summary>
    void StartListeners()
    {
        var hostActions = new Multiplayer.ServerHostActions(host);
        var commands = host.Modding.WorldExtensions?.Commands;
        _hub = ServerHubHost.Start(host.Install, host.GameOptions, () => host.Modding.Mods?.Mods ?? [], commands, ServerParity, hostActions);
        host.ServerHub = _hub;
        if (_hub is null) return;

        _clockPolicy = new ServerClockPolicy(host.GameOptions.PauseWhenEmpty, host.GameOptions.ReleaseNormalSpeed ?? false,
            host.GameOptions.ReleaseNormalSeconds ?? ServerClockPolicy.NormalSpeedTimeoutSeconds);
        if (!host.GameOptions.StopWithHost)
            _workload = new ServerWorkload(host.GameOptions.Slowshift != SlowshiftMode.Off);

        _rcon = Multiplayer.RconServer.Start(host.GameOptions);
        _site = Administration.AdminSite.Start(host, _hub.Hub, _workload);
        if (_rcon is not null || _site is not null) _rconCommands = new Multiplayer.RconCommands(host, hostActions, _clockPolicy);
        if (_rconCommands is not null && _site is not null) _rconCommands.Audit = _site.Audit;
    }

    /// <summary>
    /// The server's mod manifest (docs/replication.md "Mod parity"), made from the game data the world was read with.
    /// </summary>
    Data.Parity.ModParityManifest ServerParity() => Replica.ModParityLocal.Of(host.Install, host.PopData?.Db ?? host.Scene.Database!);

    /// <summary>
    /// The scene, the weather, the ground and the boot; the exit code when the run ends here (the scene could not be read), else null.
    /// </summary>
    int? LoadWorld()
    {
        // The game's methods compiled ahead (with code mods: once they are initialized), as the rendered loops do.
        if (!host.GameOptions.NoPrecompile) host.Modding.StartWarmup();
        if (host.LoadScene is { } readScene)
        {
            if (readScene() is not { } scene) return 1;
            host.Scene = host.OwnedScene = scene;
        }

        // The whole heightmap under the patches is the ground the picks and the session stand on (the renderers stream a window of it).
        var weather = host.Scene.Database is { } db ? WorldWeather.Create(db, host.Install, host.WorldOptions) : null;
        var effects = host.WorldOptions.NoParticles
            ? null
            : HeadlessEffects.Create(host.Install, host.Assets, host.Scene, host.Scene.GroundAt, weather, hazardsOnly: host.GameOptions.Server);
        var objects = host.Scene.Objects is { } placed ? new HeadlessObjects(placed) : null;
        host.KeepCpuWorld(weather, host.Scene.GroundAt, effects, objects);
        (_effects, _objects) = (effects, objects);
        if (Boot() is { } exit) return exit;

        host.Transitions.BeginWarm();
        return null;
    }

    /// <summary>
    /// Makes the world; exit code 2 when the server's <c>--pvp-zone</c> names no biome group of it
    /// (<see cref="Simulation.Factions.PvpZone.SpecException"/>), else null.
    /// </summary>
    int? Boot()
    {
        try
        {
            host.BootHost.BootWithoutGpu();
            return null;
        }
        catch (Simulation.Factions.PvpZone.SpecException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    /// <summary>
    /// The interface's settings from the config, its screens' actions, the control tick's actions and a clipboard of the run's own.
    /// </summary>
    void ConnectInterface()
    {
        SettingsLink.ApplyUserConfig(host, host.Player);
        host.Player.ScreenAction += OnScreenAction;
        host.Session.Ticked += OnTicked;

        string? clipboard = null;
        host.Player.ClipboardRead = () => clipboard;
        host.Player.ClipboardWrite = text => clipboard = text;
    }

    /// <summary>
    /// The play benchmark's description of the run and its video memory: none without a device.
    /// </summary>
    void ConnectPlayBench()
    {
        host.PlayBench.RunDescription = () => $"no GPU (--no-gpu), frame limit {(_fpsLimit > 0 ? _fpsLimit + " fps" : "none")}";
        host.PlayBench.VideoMemoryMb = () => double.NaN;
    }

    /// <summary>
    /// An action of the game's screens: the host takes it; the exit button ends the run (there is no settings panel to open).
    /// </summary>
    void OnScreenAction(MyGuiEvent e)
    {
        if (host.Input.TakeScreenAction(e) == HostInput.ScreenActionRest.Exit) _quit = true;
    }

    /// <summary>
    /// After each control tick, its game actions; Esc ends the run as in the Vulkan loop (not in the duel), and panning lets go of the followed
    /// character.
    /// </summary>
    void OnTicked(ActionState actions)
    {
        if (actions.Pressed(InputAction.Quit) && !host.Duel.IsDuel && host.GameOptions.TerrainSandbox is null) _quit = true;
        if (actions.Held(InputAction.MoveForward) || actions.Held(InputAction.MoveBack) || actions.Held(InputAction.MoveLeft)
            || actions.Held(InputAction.MoveRight) || actions.Pressed(InputAction.ToggleFreeCamera)) host.Player.Follow = null;
        host.Input.TakeGameActions(actions);
    }

    /// <summary>
    /// The play bench's report, the save in flight and the run's logs; the settings are left as they were (the run changes none).
    /// </summary>
    void ShutDown()
    {
        host.PlayBench.WritePlayBench(new(host.WorldOptions.Width, host.WorldOptions.Height));
        // A save still being written finishes before the game closes, as in the rendered loops.
        try
        {
            host.Saves.SaveWrite?.Wait();
        }
        catch (AggregateException)
        {
        }

        if (SpikeLog.Enabled) SpikeLog.PrintSummary();
        _hugePages?.Dispose();
        _hugePages = null;
        host.Player.DisposeUi();
        _site?.Dispose();
        _rcon?.Dispose();
        host.ServerHub = null;
        _hub?.Dispose();
        double seconds = Math.Max(_clock.Elapsed.TotalSeconds, 1e-3);
        Console.WriteLine($"no-gpu    {_frames} frames in {seconds:0.0} s: {_frames / seconds:0} fps on average, "
            + $"{host.Session.Simulation.TotalTicks} simulation ticks, game time {host.Session.Clock.TimeText}");
    }

    #endregion

    #region Frame

    /// <summary>
    /// One frame: the time, the world's ticks, the camera, the control channel and the pointer, the world's per-frame feeds and the interface;
    /// false ends the run.
    /// </summary>
    bool Frame()
    {
        Rendering.Frame.FrameTick.Advance();
        SteamSession.Current?.Frame();
        host.PlayBench.BenchLap(PlayBench.BenchTail);
        if (host.RunStopping()) return false;

        double now = _clock.Elapsed.TotalSeconds, dt = now - _last;
        _last = now;
        long work = Stopwatch.GetTimestamp();
        if (!BeginFrameTime(dt)) return false;

        AdvanceWorld(dt);
        MoveCamera(dt);
        host.AgentChannel.PollControl();
        if (_rconCommands is not null)
        {
            _site?.Poll(_rconCommands);
            _rcon?.Poll(_rconCommands.Execute);
            _rconCommands.Tick();
            if (_rconCommands.StopRequested) _quit = true;
        }
        StepPointer();
        UpdateWorldFeeds();
        UpdateInterface();
        RefusePictures();

        var elapsed = Stopwatch.GetElapsedTime(work);
        ObserveServer(dt, elapsed.TotalSeconds);

        _gcMonitor?.Observe();
        host.PlayBench.PlayBenchRendered(elapsed.TotalMilliseconds, 0);
        _frames++;

        if (host.GameOptions.QuitAfter is { } quitAfter && now >= quitAfter) return false;
        if (_fpsLimit > 0) GameLoop.Limit(_clock, now, FramePeriod());
        return true;
    }

    /// <summary>
    /// Charge the complete frame before the limiter sleeps, including frames that only pumped clients between two steps.
    /// </summary>
    void ObserveServer(double dt, double work)
    {
        if (_workload is null || _hub is null || _loopProfile is null) return;
        if (host.Transitions.Covered || host.LocalWorld is not { } world)
        {
            _loopProfile.BreakInterval();
            return;
        }

        var clock = host.Session.Simulation;
        _workload.Observe(world, clock, dt, work, _loopProfile);
        _hub.Hub.ObserveLoopWork(work);
        host.Nav?.BackgroundBudget.Observe(_workload.Read(world, clock)?.WorkMs, clock.TickSeconds * 1000 / Math.Max(1, clock.Speed));
        _loopProfile.Report(_hub.LastReport);
    }

    /// <summary>
    /// The seconds from this frame's start to the next one's. A dedicated server wakes for its next step's deadline: a frame after a long one then
    /// makes up the time it lost, where a full limiter interval would add a sleep to it. An explicit frame cap still wins. Under a load's cover
    /// no step falls due.
    /// </summary>
    double FramePeriod()
    {
        double period = 1.0 / _fpsLimit;
        var clock = host.Session.Simulation;
        if (_workload is null || host.Transitions.Covered || clock.IsPaused || host.GameOptions.FpsLimit is not null) return period;

        return Math.Min(period, (1 - clock.Alpha) * clock.TickSeconds / clock.Speed);
    }

    /// <summary>
    /// The frame's time for the scene loads, the scenarios and the play benchmark; false once the benchmark's script is done.
    /// </summary>
    bool BeginFrameTime(double dt)
    {
        // A covered frame lets a scene load's next stage run (nothing is drawn under the cover here).
        if (host.Transitions.Covered) host.Transitions.CoveredFrame(dt);
        host.Transitions.AdvanceSkyArrival(dt);
        host.Duel.DuelFrame(false);
        host.Battle.BattleFrame();

        bool goesOn = host.PlayBench.PlayBenchFrame(dt, null);
        host.PlayBench.BenchLap(0);
        return goesOn;
    }

    /// <summary>
    /// Whether this loop is currently running as a headless dedicated server with no local viewer (<see cref="AnyoneLooks"/> false).
    /// </summary>
    bool IsUnwatchedServer => _hub is not null && host.GameOptions.Server && !AnyoneLooks();

    /// <summary>
    /// The world's ticks for the frame, then what follows them between ticks: news, saves, loads, the navmesh and the buildings.
    /// </summary>
    void AdvanceWorld(double dt)
    {
        long started = Stopwatch.GetTimestamp();
        bool headlessServer = IsUnwatchedServer;
        host.Session.Camera.Strategy.EdgePointer = null;   // no window edge to scroll at
        if (headlessServer)
        {
            var leash = host.Session.Camera.Leash;
            leash.Restricted = false;
            leash.Enabled = false;
        }
        else host.CameraSync.UpdateCameraLeash(false);

        // A server's hub logs the tick profile after its line (ServerHubHost.LogTickProfile); measuring costs a few clock reads per system,
        // phase and parallel job a tick.
        if (host.LocalWorld is { } world)
            world.Profile.Enabled = host.GameOptions.PlayBench is not null || SpikeLog.Enabled || _hub is not null;

        host.CameraSync.UpdateLoadingPause();

        if (host.LocalWorld is { } clockWorld) _clockPolicy?.Apply(clockWorld, host.Session.Simulation, host.Transitions.Covered ? 0 : dt, host.Session.TickMs);

        bool hasMods = host.Modding.Mods is not null || host.Modding.Lua is { HasRunningMods: true };
        if (host.Session is WorldSession local)
        {
            local.PublishPrevious = false;
            local.DeferPublish = headlessServer && !hasMods;
        }
        if (host.LocalWorld is { } pubWorld) pubWorld.PublicOnlyPublish = headlessServer;
        if (!host.Transitions.Covered) host.Session.Advance(dt);   // a load preserves the loaded world's exact time

        if (!host.Transitions.Covered && host.LocalWorld is { } hubWorld)
            _hub?.Frame(hubWorld, host.Session.TickMs, _workload?.IsOverloaded(hubWorld, host.Session.Simulation) == true);
        if (_hub?.StopRequested == true && !_quit) _quit = (_hostedStop ??= new Multiplayer.HostedServerStop(host)).Step();   // saved first

        host.Duel.DuelHoldClock();
        double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        host.AdvanceTotal += ms;
        host.PlayBench.PlayBenchUpdated(ms);
        host.PlayBench.BenchLap(1);
        host.FrameRunner.StepBetweenTicks(dt);
        if (host.LocalWorld is { } syncWorld && syncWorld.Tick != syncWorld.Snapshot.Tick
            && syncWorld.Buildings.Revision != syncWorld.Snapshot.BuildingsRevision)
        {
            syncWorld.EnsurePublished();
        }
        host.BuildingSync.UpdateBuildings(visual: !headlessServer);
        host.PlayBench.BenchLap(2);
    }

    /// <summary>
    /// The camera: the rig's, a timed control-channel move, the mods' camera modifiers, the scenes that place it themselves (the sandbox, the
    /// editor, the title), then the focus and the view the streaming and the simulation's far cadence read.
    /// </summary>
    void MoveCamera(double dt)
    {
        if (IsUnwatchedServer)
        {
            host.PlayBench.BenchLap(3);
            return;
        }

        host.AgentWorld.ControlCameraMoveTick();
        host.CameraSync.ApplyCamera(host.Session.CameraAt());

        // The code mods' camera modifiers (docs/modding.md "Camera modifiers"): no cinema, photo mode or camera effects without a renderer.
        if (!host.TitleScreen.TitleVisible && host.Modding?.Mods?.CameraModifiers is { Any: true } cameraMods)
        {
            bool free = host.Session.Camera.IsFree;
            cameraMods.Apply(host.Camera, dt, free, isCinemaActive: false, isPhotoModeActive: false, cinematicView: free);
        }
        host.Session.ViewEye = null;
        host.Session.StorageLevelsApply = host.Player.UiMode == Data.Ui.UiMode.Meitou;   // the storages' own levels are the Meitou UI's

        host.CameraSync.SendFocus();
        host.Sandbox.SandboxFollowCamera();
        host.Sandbox.FollowCamera();
        host.CharacterEditor.EditorCamera();
        host.CharacterEditor.OpenPendingEditor();
        host.CharacterEditor.ResumeAfterCreation();
        host.TitleScreen.ApplyTitleCamera();

        int width = host.WorldOptions.Width, height = host.WorldOptions.Height;
        host.CameraSync.ViewAspect = width / (float)Math.Max(height, 1);
        host.CameraSync.SendView();
        host.CameraSync.UpdateView(width, height);
        host.PlayBench.BenchLap(3);
    }

    /// <summary>
    /// What the world reads from the host each frame besides its ticks, in the rendered frame's order: the buildings near the camera and the
    /// player's characters, the interior view (the buildings it shows the simulation; what it hides only while <see cref="AnyoneLooks"/>), the
    /// weather's clocks, the code mods' frames and the Lua mods' view, the weather and hazards the simulation reads (<see cref="WeatherFeed"/>), then
    /// the weather scheduler and the effect groups stepped, as the world's draw steps them.
    /// </summary>
    void UpdateWorldFeeds()
    {
        if (host.TitleScreen.TitleVisible)
        {
            host.Player.Highlight.Reset();
            return;
        }
        if (host.Player.CharacterEditor.EditorOpen)
        {
            host.Modding.UpdateModsEditorFrame();
            return;
        }

        host.Player.AltHeld = host.Input.HighlightHeld();
        bool highlightAllowed = !host.Transitions.Covered && host.Player.UiVisible && !host.Session.Camera.IsFree;
        host.Player.Highlight.Update(host.Player.AltHeld, host.Config.HighlightToggles, highlightAllowed);

        bool unwatched = IsUnwatchedServer;
        if (!unwatched)
        {
            StepObjects();
            host.Interiors.UpdateInteriorView(AnyoneLooks());
        }

        host.FrameRunner.FeedFrameClocks();
        host.Modding.UpdateModsFrame();
        host.WeatherFeed.UpdateWeatherSource();
        StepWeather();
        StepEffects();
        host.PlayBench.BenchLap(4);
    }

    /// <summary>
    /// Lays out the buildings' zones around the camera's target and the player's characters, as the object renderer streams them around the eye.
    /// </summary>
    void StepObjects()
    {
        if (_objects is null) return;

        _objectPoints.Clear();
        _objectPoints.Add(host.Camera.Target);
        foreach (var c in host.Session.CurrentSnapshot.Characters)
            if (host.Player.IsViewers(c)) _objectPoints.Add(host.Characters.DrawnPosition(c));
        _objects.Update(_objectPoints);
    }

    /// <summary>
    /// The weather scheduler at the camera and the game's hour, as the renderer's frame steps it.
    /// </summary>
    void StepWeather()
    {
        if (host.ActiveWeather is not { } weather) return;

        float hour = host.FrameRunner.ShownHourOfDay();
        weather.Update(host.Camera, hour, host.Scene.Clock, held: false);
    }

    /// <summary>
    /// The effect groups on the shown game time (still while paused), at the camera, as the renderer's particles step.
    /// </summary>
    void StepEffects()
    {
        if (_effects is null) return;

        var eye = host.Camera.Eye;
        double seconds = host.FrameRunner.ShownGameTime() * WorldFrame.SecondsPerTimeUnit;
        _effects.Update(seconds, host.Camera, eye.Y - host.ActiveGround(eye.X, eye.Z), host.ActiveWeather);
    }

    /// <summary>
    /// The interface's frame without a picture: steering, its per-frame polls and its controls arranged (what the control channel's
    /// <c>ui-tree</c> and clicks read), as the rendered loops' interface draw does. A frame nothing reads the arrangement of
    /// (<see cref="AnyoneLooks"/>) only follows the world (<see cref="PlayerInterface.SyncUi"/>).
    /// </summary>
    void UpdateInterface()
    {
        if (IsUnwatchedServer)
        {
            host.PlayBench.BenchLap(5);
            return;
        }

        bool covered = host.Transitions.Covered;
        host.Player.UiVisible = !host.AgentChannel.InterfaceHidden && !covered && !host.GameOptions.NoPopulation;
        if (!host.GameOptions.NoPopulation && !covered)
        {
            host.Input.UpdateSharedPress();
            host.Player.Steer();
        }
        host.Player.MoveMarker.FadeMarker();

        host.Player.PollFrame(host.WorldOptions.Width, host.WorldOptions.Height);
        if (host.Player.UiVisible && AnyoneLooks()) host.Player.ArrangeUi();
        else if (host.Player.UiVisible) host.Player.SyncUi();
        host.PlayBench.BenchLap(5);
    }

    /// <summary>
    /// Whether anything may read what this frame shows (the arranged controls, the characters and ground items the interior view hides): always but
    /// on a server with a hub (<c>--listen</c>), where nobody sees the world or the interface; there only while the agent's orders can run
    /// (<see cref="DevTools.Agents.AgentChannel.OrdersCanRun"/>; a dedicated server has no debug listener), the play benchmark runs, a pointer
    /// step waits or a screen is open.
    /// </summary>
    bool AnyoneLooks() =>
        _hub is null
        || host.AgentChannel.OrdersCanRun
        || host.GameOptions.PlayBench is not null
        || host.DevConsoleHost.PointerSteps.Count > 0
        || host.Player.FaithfulScreens.HasWindows;

    /// <summary>
    /// The pictures a frame would be saved as: refused (the control channel's screenshot says why), and the feedback form opens without one.
    /// </summary>
    void RefusePictures()
    {
        if (host.ScreenshotRequested && host.AgentChannel.ShotPath is not null)
            host.AgentChannel.ControlShotFailed("--no-gpu draws no picture (use --headless for screenshots)");
        host.ScreenshotRequested = false;

        if (host.FeedbackCapture.FeedbackShotRequested)
            host.FeedbackCapture.FeedbackCaptured(null, host.WorldOptions.Width, host.WorldOptions.Height);
    }

    #endregion

    #region Pointer

    /// <summary>
    /// The control channel's pointer last put into the interface (<see cref="DevTools.DevConsoleHost.HeadlessMouse"/>).
    /// </summary>
    Vector2? _appliedMouse;

    /// <summary>
    /// The control channel's pointer: its <c>mouse</c> position, then one step of a <c>click</c>, <c>press</c> or <c>release</c> per frame, through the
    /// interface's own pointer path.
    /// </summary>
    void StepPointer()
    {
        host.DevConsoleHost.PumpPendingSay();
        FeedMouse();
        if (host.DevConsoleHost.PointerSteps.Count == 0) return;

        var (kind, right, at) = host.DevConsoleHost.PointerSteps.Dequeue();
        var button = right ? MouseButton.Right : MouseButton.Left;
        if (kind == 'm') MovePointer(at);
        else if (kind == 'd' && !host.Transitions.Covered) PointerDown(button, at);
        else if (kind == 'u' && !host.Transitions.Covered) PointerUp(button, at);
    }

    /// <summary>
    /// The control channel's <c>mouse</c> position, when it changed.
    /// </summary>
    void FeedMouse()
    {
        if (host.DevConsoleHost.HeadlessMouse is not { } fed || _appliedMouse == fed) return;

        _appliedMouse = fed;
        MovePointer(fed);
    }

    /// <summary>
    /// The pointer moves to <paramref name="at"/> (screen pixels of <c>--size</c>).
    /// </summary>
    void MovePointer(Vector2 at)
    {
        host.DevConsoleHost.HeadlessMouse = _appliedMouse = at;
        host.DevConsoleHost.ConsolePointer = at;
        host.Session.Input.SetMousePosition(at.X, at.Y);
        if (!host.Transitions.Covered)
        {
            host.Input.SharedPointerMove(at);
            host.Player.MouseMove(at);
        }
    }

    /// <summary>
    /// A pointer button's press: the interface first, else the camera's bindings.
    /// </summary>
    void PointerDown(MouseButton button, Vector2 at)
    {
        host.Session.Input.SetPointer(button, true);
        host.Player.UiVisible = !host.AgentChannel.InterfaceHidden && !host.GameOptions.NoPopulation;
        bool alt = host.Input.HighlightHeld();
        var seen = host.Input.PressedButton(button, at);
        if (host.Input.SharedPointerDown(button, seen, at, false, false, alt)) return;
        if (host.Player.MouseDown(seen, at, false, false, alt)) return;

        host.Session.Input.SetMouseButton(button, true);
    }

    /// <summary>
    /// A pointer button's release (see <see cref="PointerDown"/>).
    /// </summary>
    void PointerUp(MouseButton button, Vector2 at)
    {
        host.Session.Input.SetPointer(button, false);
        if (!host.Input.SharedPointerUp(button)) host.Player.MouseUp(host.Input.ReleasedButton(button), at, false);
        host.Session.Input.SetMouseButton(button, false);
    }

    #endregion
}
