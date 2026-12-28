using System.Numerics;
using Meitou.Game.Host.Cameras;
using Meitou.Game.Host.Input;
using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// A running world: what is loaded (the region around <see cref="Focus"/>), the two clocks, the game clock, the input and the
/// camera. The host feeds <see cref="Input"/> from its window and calls <see cref="Advance"/> once per displayed frame.
/// <list type="bullet">
/// <item>The <b>control tick</b> (<see cref="Ticks"/>, 30 Hz of real time, whatever the speed) consumes the input, handles pause and
/// speed and moves the camera, so the camera moves while the game is paused. The renderer draws <see cref="Camera"/> at <see cref="Alpha"/>.</item>
/// <item>The <b>simulation tick</b> (<see cref="Simulation"/>, 1/30 s of game time, 30/60/150 per real second at 1x/2x/5x, none while
/// paused) advances <see cref="Clock"/>. Within a frame all control ticks run first (they may change the speed), then the
/// simulation ticks the speed they left allows (docs/simulation.md "Time model").</item>
/// </list>
/// </summary>
public sealed class WorldSession : ClientSession
{
    #region Session

    /// <summary>
    /// The world settings every world of the session is made with (<see cref="ReplaceWorld"/> too).
    /// </summary>
    readonly WorldSettings _worldSettings;
    /// <summary>
    /// The walkability every world of the session uses (open ground when none was given).
    /// </summary>
    readonly IWalkability _worldWalkability;

    /// <summary>
    /// Makes the session: the clocks (the world's tick must be the simulation clock's), the game clock, the bindings, the camera rig over the ground
    /// or the sea, and the world with its systems and walkability.
    /// </summary>
    public WorldSession(Vector3 focus, (double X0, double Z0, double X1, double Z1) region, Func<float, float, float> ground,
        double startHour = GameClock.DefaultStartHour, double tickRate = FixedStepClock.DefaultTickRate, InputBindings? bindings = null,
        GameClock? clock = null, WorldSettings? simulation = null, IEnumerable<ITickSystem>? systems = null,
        IWalkability? walkability = null)
        : base(focus, region, ground, tickRate, bindings)
    {
        // The game clock advances by the simulation clock's tick and the world by its own: they must be the same length.
        var settings = simulation ?? new WorldSettings();
        if (Math.Abs(settings.TickSeconds - Simulation.TickSeconds) > 1e-6)
            throw new ArgumentException(
                $"the world ticks {settings.TickSeconds} s but the simulation clock {Simulation.TickSeconds} s", nameof(simulation));
        Clock = clock ?? new GameClock(startHour);
        _worldSettings = settings;
        _worldWalkability = walkability ?? new OpenGroundWalkability(ground);
        World = new World(settings, _worldWalkability, systems);
        Events = new WorldSessionEvents(() => World);
        _epoch = SessionEpochs.Next();
        World.Terrain.PublishTo(Data.World.TerrainEditLayer.Shared);
        World.Maps.PublishTo(Data.World.TerrainEditLayer.Shared);
        World.Fixtures.Doors = _worldWalkability as Simulation.Locks.IDoorGate;
    }

    /// <inheritdoc/>
    public override GameClock Clock { get; }
    /// <summary>
    /// The simulated world; it ticks with the simulation clock. Replaced as a whole by <see cref="ReplaceWorld"/> (a loaded save); read it again
    /// after a frame, do not keep it.
    /// </summary>
    public World World { get; private set; }
    /// <summary>
    /// The snapshot the last simulation tick published and the one before it, for interpolating by <see cref="SimulationAlpha"/>. While ticks run
    /// ahead (<see cref="BeginTickAhead"/>) or wait to fall due, the pair from before them: the picture moves on only when the clock reaches the last
    /// of them.
    /// </summary>
    public override WorldSnapshot CurrentSnapshot => _held ? _heldCurrent! : World.Snapshot;
    /// <summary>
    /// The snapshot before <see cref="CurrentSnapshot"/> (held while ticks run ahead).
    /// </summary>
    public override WorldSnapshot PreviousSnapshot => _held ? _heldPrevious! : World.PreviousSnapshot;

    /// <summary>
    /// Whether multi-tick frames also publish the second-to-last tick for renderer interpolation; headless loops set this false.
    /// </summary>
    internal bool PublishPrevious { get; set; } = true;

    /// <summary>
    /// When true (dedicated servers), simulation ticks skip <see cref="World.Publish"/> and <c>HubSender</c> publishes lazily only when a send is
    /// actually due.
    /// </summary>
    internal bool DeferPublish { get; set; }
    /// <summary>
    /// The world tick the shown snapshot is of (<see cref="World.Tick"/> less the ticks run ahead).
    /// </summary>
    public override long ShownTick => _held ? _heldTick : World.Tick;

    /// <summary>
    /// Where the frame is between the previous and the current simulation tick (the snapshots' alpha, not the camera's).
    /// </summary>
    public override float SimulationAlpha => Simulation.Alpha;

    /// <inheritdoc/>
    public override SimulationClock Simulation { get; } = new();

    /// <summary>
    /// Swaps in a new world made from <paramref name="systems"/> (same settings and walkability) at a tick boundary, for a loaded save. <paramref
    /// name="setup"/> fills the new world (before its first tick, as <c>SaveLoader.Load</c> needs); when it throws the old world stays and the new
    /// one and its systems are disposed. The old world and its systems are disposed after the swap. The control tick, the camera, the input and the
    /// simulation clock carry on; the game clock is the caller's to set. Call it between frames or from a control tick's handler, never from inside a
    /// world tick.
    /// </summary>
    public World ReplaceWorld(IEnumerable<ITickSystem> systems, Action<World>? setup = null)
    {
        EnsureNotRunning();
        var list = systems.ToList();
        var next = new World(_worldSettings, _worldWalkability, list);
        next.Floaters = World.Floaters;   // the events keep their floater queue across the swap (setup raises some before it is plugged again)
        (next.NearRadius, next.GiganticNearRadius) = (World.NearRadius, World.GiganticNearRadius);   // the host's (NearReach)
        next.FormationDrag = World.FormationDrag;
        next.SquadFormations = World.SquadFormations;
        WorldSwitch.CopyAll(World, next);
        next.GroundItems.Limit = World.GroundItems.Limit;
        next.GroupTravel = World.GroupTravel;
        next.ActionLog = World.ActionLog;
        next.Economy = World.Economy;
        next.Terrain.Ground = World.Terrain.Ground;   // the host's heightmap, which moves the characters standing on patched ground
        try
        {
            setup?.Invoke(next);
        }
        catch
        {
            Discard(next);
            throw;
        }
        var old = World;
        // The replacement starts at its configured tick length even when the previous world was overloaded.
        if (Simulation.Slowshift)
        {
            Simulation.Slowshift = false;
            Simulation.MaxTicksPerFrame = SimulationClock.DefaultMaxTicksPerFrame;
        }

        World = next;
        _epoch = SessionEpochs.Next();
        old.Terrain.PublishTo(null);
        old.Maps.PublishTo(null);
        next.Terrain.PublishTo(Data.World.TerrainEditLayer.Shared);   // the save's patches, already published under the loading screen
        next.Maps.PublishTo(Data.World.TerrainEditLayer.Shared);
        Camera.Bounds = null;
        // Ticks the old world ran ahead go with it, and so does its loading pause.
        (_aheadTicks, _held, _heldPrevious, _heldCurrent) = (0, false, null, null);
        (_workloadDt, _workloadWork) = (0, 0);
        (Simulation.LoadingHold, _zonesLoading) = (false, false);
        Discard(old);
        // The navmesh door table follows the new world: the old one's locked doors are forgotten, the new one's told.
        if (_worldWalkability is Simulation.Locks.IDoorGate gate)
        {
            gate.ResetDoors();
            next.Fixtures.Doors = gate;
        }
        return next;
    }

    /// <summary>
    /// Disposes a world and its systems that own resources.
    /// </summary>
    static void Discard(World world)
    {
        world.Dispose();
        foreach (var s in world.Systems) (s as IDisposable)?.Dispose();
    }

    /// <summary>
    /// Called when the session is disposed, for the systems that own threads; the world stops publishing its ground patches, so a session that
    /// replaces this one (a server's replica) owns the shared layer.
    /// </summary>
    public override void Dispose()
    {
        // A tick still ahead finishes first; what it threw no longer matters.
        if (_running)
        {
            _running = false;
            try
            {
                _runner!.Wait();
            }
            catch (Exception)
            {
            }
        }
        _runner?.Dispose();
        World.Terrain.PublishTo(null);
        World.Maps.PublishTo(null);
        Discard(World);
    }

    #endregion

    #region Seam

    /// <summary>
    /// The epoch of the world shown (see <see cref="Epoch"/>).
    /// </summary>
    long _epoch;

    /// <inheritdoc/>
    public override long Epoch => _epoch;

    /// <summary>
    /// The world's events for the consumers; follows the world through <see cref="ReplaceWorld"/>.
    /// </summary>
    public override ISessionEvents Events { get; }

    /// <inheritdoc/>
    public override long CommandTick => World.Tick;

    /// <inheritdoc/>
    public override void Enqueue(SimCommand command) => World.Commands.Enqueue(command);

    /// <inheritdoc/>
    public override void RequestSpeed(double speed) => Simulation.SetSpeed(speed);

    /// <inheritdoc/>
    public override void RequestPause() => Simulation.Pause();

    /// <inheritdoc/>
    public override void RequestTogglePause() => Simulation.TogglePause();

    /// <inheritdoc/>
    public override bool PausesForWindows => true;

    /// <inheritdoc/>
    public override bool MenuPauseRequested
    {
        get => Simulation.RequestedPause;
        set => Simulation.RequestedPause = value;
    }

    #endregion

    #region Host settings and answers

    /// <inheritdoc/>
    public override IWalkability Walkability => World.Walkability;

    /// <inheritdoc/>
    public override bool InsideCutRoom(Vector3 at) => World.Sight.InsideCutRoom(at);

    /// <inheritdoc/>
    public override (IReadOnlyList<FactionInfoLine> Contracts, IReadOnlyList<FactionInfoLine> Events) FactionInfo(Func<int, string?> factionName)
    {
        var events = World.SystemOf<Simulation.Population.PopulationSystem>()?.UpcomingEvents(World, factionName) ?? [];
        return (World.ActiveContracts(factionName), events);
    }

    /// <inheritdoc/>
    public override bool ThievesGuildMember => World.SystemOf<Simulation.Population.PopulationSystem>()?.Data is { } data
        && data.ThievesGuildMember(data.PlayerFactionOf(World));

    /// <inheritdoc/>
    public override bool Luckyren
    {
        get => World.Luckyren;
        set => World.Luckyren = value;
    }

    /// <summary>
    /// Reads the local setting immediately, even when the paused world has yet to publish a new snapshot.
    /// </summary>
    internal override bool RotateItems => World.RotateItems;

    /// <inheritdoc/>
    public override int GroundItemLimit
    {
        set => World.GroundItems.Limit = value;
    }

    /// <inheritdoc/>
    public override bool InteriorLampsAllDay
    {
        set => World.Sight.InteriorLampsAllDay = value;
    }

    #endregion

    #region Seat interest

    /// <inheritdoc/>
    public override CharacterId Pointed
    {
        get => World.Player.Pointed;
        set => World.Player.Pointed = value;
    }

    /// <inheritdoc/>
    public override Vector3? HighlightCentre
    {
        get => World.Player.HighlightCentre;
        set => World.Player.HighlightCentre = value;
    }

    /// <inheritdoc/>
    public override float HighlightReach
    {
        get => World.Player.HighlightReach;
        set => World.Player.HighlightReach = value;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> ShownMachines
    {
        get => World.Player.ShownMachines;
        set => World.Player.ShownMachines = value;
    }

    /// <inheritdoc/>
    public override bool AllSelectedGrids
    {
        get => World.Player.AllSelectedGrids;
        set => World.Player.AllSelectedGrids = value;
    }

    /// <inheritdoc/>
    public override bool FormationDrag
    {
        get => World.FormationDrag;
        set => World.FormationDrag = value;
    }

    /// <inheritdoc/>
    public override bool SquadFormations
    {
        get => World.SquadFormations;
        set => World.SquadFormations = value;
    }

    /// <inheritdoc/>
    public override bool VoiceMuted
    {
        get => World.Player.VoiceMuted;
        set => World.Player.VoiceMuted = value;
    }

    // The next four are held by the session and handed to the world at each tick's start (TakeViewInputs).

    /// <inheritdoc/>
    public override Vector3? ViewEye { get; set; }

    /// <inheritdoc/>
    public override IReadOnlySet<string>? ShownInteriors { get; set; }

    /// <inheritdoc/>
    public override bool StorageLevelsApply { get; set; } = true;

    /// <inheritdoc/>
    public override Func<(float Near, float Gigantic)?>? NearReach { get; set; }

    #endregion

    #region Frame advance

    /// <summary>
    /// Backing field of <see cref="AutoSlowshift"/>.
    /// </summary>
    bool _autoSlowshift;

    /// <summary>
    /// Whether this session runs <see cref="ServerWorkload"/> slowshift (15 Hz under sustained simulation load) automatically; enabled for local
    /// interactive play when <see cref="UserConfig.Downshift"/> is on, off for dedicated servers (which own their own workload controller), benches
    /// and tests. Turning it off while slowshifted restores the normal tick rate immediately.
    /// </summary>
    public bool AutoSlowshift
    {
        get => _autoSlowshift;
        set
        {
            if (_autoSlowshift == value) return;

            _autoSlowshift = value;
            if (value) return;

            SettleAhead();
            (_workloadDt, _workloadWork) = (0, 0);
            if (!Simulation.Slowshift) return;

            double tickBefore = Simulation.TickSeconds;
            Simulation.Slowshift = false;
            Simulation.MaxTicksPerFrame = SimulationClock.DefaultMaxTicksPerFrame;
            Simulation.MaxBacklog = 0;
            World.SetTickSeconds(World.Settings.TickSeconds);
            World.ReduceBackgroundWork = false;
            _owedPerFrame *= tickBefore / Simulation.TickSeconds;
        }
    }

    /// <summary>
    /// A world tick's wall time (ms), smoothed over the last ten or so ticks, whether run in the frame or ahead (the host's dynamic tick ahead reads
    /// it).
    /// </summary>
    public override double TickMs => _tickMs;

    /// <summary>
    /// The smoothed tick time (see <see cref="TickMs"/>).
    /// </summary>
    double _tickMs;
    /// <summary>
    /// Local slowshift controller, created lazily when <see cref="AutoSlowshift"/> is enabled.
    /// </summary>
    ServerWorkload? _workload;
    /// <summary>
    /// Real frame time and simulation work (seconds) accumulated until no ticks remain buffered ahead, then fed to <see cref="_workload"/>.
    /// </summary>
    double _workloadDt, _workloadWork;
    /// <summary>
    /// Folds a tick's wall time into <see cref="TickMs"/> (a tenth of the change each tick).
    /// </summary>
    void Measure(double ms) => _tickMs = _tickMs == 0 ? ms : _tickMs + (ms - _tickMs) * 0.1;

    /// <summary>
    /// Feeds real time to the simulation clock only and runs the ticks it owes; returns how many ran.
    /// </summary>
    public override int AdvanceSimulation(double realSeconds)
    {
        EnsureNotRunning();
        StepLoadingPause();
        int n = Simulation.Advance(realSeconds);
        TakeClockMode();
        if (!Simulation.IsPaused)
        {
            // A speed change scales the estimate at once: a batch sized for 5x would hold the picture for frames at 1x.
            if (_owedSpeed > 0 && Math.Abs(Simulation.Speed - _owedSpeed) > 0.0001) _owedPerFrame *= Simulation.Speed / _owedSpeed;
            _owedSpeed = Simulation.Speed;
            double maxOwed = Math.Ceiling(Simulation.MaxTicksPerFrame * Simulation.Speed);
            double owed = Math.Min(Math.Min(realSeconds, Simulation.FrameLimitSeconds) * Simulation.Speed / Simulation.TickSeconds, maxOwed);
            _owedPerFrame += (owed - _owedPerFrame) * 0.25;
        }
        int run = n;
        // Ticks run ahead are the first ones owed; the shown pair moves on once the last of them is due. Paused, they are taken at once (the shown
        // pair jumps), so what the interface changes shows.
        if (_aheadTicks > 0 && (n > 0 || Simulation.IsPaused))
        {
            int take = Simulation.IsPaused ? _aheadTicks : Math.Min(n, _aheadTicks);
            for (int i = 0; i < take; i++) Clock.Advance(Simulation.TickSeconds);
            _aheadTicks -= take;
            run -= Math.Min(run, take);
            if (_aheadTicks == 0) (_held, _heldPrevious, _heldCurrent) = (false, null, null);
        }
        // Only a frame's last two ticks publish: the host draws between those two snapshots, and the ones before would go unseen. Of the two only
        // the last is shown whole; the host reads the one before for its motion alone. Without a renderer (PublishPrevious = false) only the last
        // tick publishes; on a dedicated server (DeferPublish = true) HubSender publishes right before a send captures.
        int publishFrom = DeferPublish ? run : PublishPrevious ? run - 2 : run - 1;
        for (int i = 0; i < run; i++) SimulationTick(publish: i >= publishFrom, views: i == run - 1);
        if (Simulation.IsPaused) RunPausedStep();
        ObserveWorkload(realSeconds);
        return n;
    }

    /// <summary>
    /// Feeds accumulated frame time and simulation work to <see cref="_workload"/> once no pre-simulated ahead ticks remain buffered, adjusting
    /// <see cref="_owedPerFrame"/> immediately if slowshift changes the tick period.
    /// </summary>
    void ObserveWorkload(double realSeconds)
    {
        if (!AutoSlowshift) return;

        _workloadDt += realSeconds;
        if (_aheadTicks > 0) return;

        _workload ??= new ServerWorkload(slowshift: true);
        double tickBefore = Simulation.TickSeconds;
        _workload.Observe(World, Simulation, _workloadDt, _workloadWork);
        (_workloadDt, _workloadWork) = (0, 0);
        if (Simulation.TickSeconds != tickBefore) _owedPerFrame *= tickBefore / Simulation.TickSeconds;
    }

    /// <summary>
    /// Runs <paramref name="ticks"/> simulation ticks now while the clock is paused (the agent control channel's <c>step</c>); only the last two
    /// publish a snapshot. Returns the world's tick afterwards.
    /// </summary>
    public override long Step(int ticks)
    {
        EnsureNotRunning();
        if (!Simulation.IsPaused) throw new InvalidOperationException("step needs the simulation paused");
        SettleAhead();
        for (int i = 0; i < ticks; i++) SimulationTick(publish: i >= ticks - 2, views: i == ticks - 1);
        return World.Tick;
    }

    /// <summary>
    /// While the clock is paused: applies the interface commands queued so far now (<see cref="World.ApplyPausedInterfaceCommands"/>) and publishes
    /// the snapshot, so the control channel's reply already shows their effect. Returns false (nothing done) while the game runs; its next tick takes
    /// them.
    /// </summary>
    public override bool ApplyPausedCommandsNow()
    {
        EnsureNotRunning();
        if (!Simulation.IsPaused) return false;
        SettleAhead();
        RunPausedStep();
        return true;
    }

    /// <summary>
    /// The paused interface step. A world with a collector (a server's, or one whose replay is recorded) hands on its sounds, floaters and messages
    /// at a tick's end, so what was posted while paused is collected here.
    /// </summary>
    void RunPausedStep()
    {
        World.ApplyPausedInterfaceCommands();
        World.EventCollector?.Sweep();
    }

    /// <summary>
    /// Hands the world what the clocks do besides the hours (<see cref="World.ClockMode"/>): the speed, the pause, the loading hold and the speed
    /// buttons, which its snapshot shows.
    /// </summary>
    void TakeClockMode() => World.ClockMode = ClockMode.Of(Simulation, Clock, World.ClockMode, _tickMs);

    /// <summary>
    /// Hands the world the host's view inputs at a tick's start: the eye, the near radius, the interiors shown and whether the storage levels count.
    /// </summary>
    void TakeViewInputs()
    {
        World.ViewPosition = ViewEye ?? Camera.Current.Eye;
        if (NearReach?.Invoke() is { } near) (World.NearRadius, World.GiganticNearRadius) = near;
        World.ShownInteriors = ShownInteriors;
        World.StorageLevelsApply = StorageLevelsApply;
    }

    /// <summary>
    /// One simulation tick: the world runs its phases (publishing its snapshot when <paramref name="publish"/>, its views too when
    /// <paramref name="views"/>), the game clock moves by one tick of game time.
    /// </summary>
    void SimulationTick(bool publish, bool views)
    {
        TakeClockMode();
        World.GameHours = Clock.TotalHours;
        World.Daytime = Clock.IsDaytime;
        // the ragdoll physics steps in real time
        World.PhysicsSpeed = (float)(Simulation.Speed > 0 ? Simulation.Speed : Simulation.LastNonZeroSpeed);
        TakeViewInputs();
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        World.RunTick(publish, views);
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(t0);
        Measure(elapsed.TotalMilliseconds);
        if (AutoSlowshift) _workloadWork += elapsed.TotalSeconds;
        Clock.Advance(Simulation.TickSeconds);
    }

    #endregion

    #region Loading pause

    /// <summary>
    /// The original's loading pause is on (Advanced settings "Pause while loading", its Faithful side; <c>UserConfig.LoadingPause</c>): the game is
    /// held while the zones round the camera load (<see cref="SimulationClock.LoadingHold"/>, docs/game/game-loop.md "Loading pause").
    /// </summary>
    public override bool LoadingPause { get; set; }
    /// <summary>
    /// With <see cref="LoadingPause"/> on, the camera's load is under way: the HUD shows the original's <c>Loading...</c> panel.
    /// </summary>
    public override bool ZonesLoading => _zonesLoading;

    /// <summary>
    /// Whether the load is under way (see <see cref="ZonesLoading"/>).
    /// </summary>
    bool _zonesLoading;

    /// <summary>
    /// The frame's loading pause, before its ticks are counted: off, nothing is held; on, the world holds or lets go
    /// (<see cref="World.StepLoadingPause"/>). A world paused otherwise is not held, as the original tests only while its paused flag is clear, but its
    /// zones go on loading.
    /// </summary>
    void StepLoadingPause()
    {
        if (!LoadingPause)
        {
            (Simulation.LoadingHold, _zonesLoading) = (false, false);
            return;
        }

        bool held = Simulation.LoadingHold;
        (Simulation.LoadingHold, _zonesLoading) = World.StepLoadingPause(held, !held && Simulation.IsPaused);
    }

    #endregion

    #region Tick ahead

    /// <summary>
    /// Whether the shown snapshot pair and its tick are held while ticks run ahead (docs/simulation.md "Tick ahead").
    /// </summary>
    bool _held;
    /// <summary>
    /// The world tick of the held pair.
    /// </summary>
    long _heldTick;
    /// <summary>
    /// The ticks run ahead and not yet due.
    /// </summary>
    int _aheadTicks;
    /// <summary>
    /// The ticks a frame owes, smoothed (how many the next batch runs ahead), and the speed they were owed at.
    /// </summary>
    double _owedPerFrame = 1, _owedSpeed;
    /// <summary>
    /// The snapshot pair shown while ticks run ahead.
    /// </summary>
    WorldSnapshot? _heldCurrent, _heldPrevious;
    /// <summary>
    /// The thread ticks run ahead on, made on first use.
    /// </summary>
    TickRunner? _runner;
    /// <summary>
    /// Whether ticks run ahead now (between <see cref="BeginTickAhead"/> and <see cref="EndTickAhead"/>); nothing may touch the world then.
    /// </summary>
    bool _running;

    /// <summary>
    /// Wall-time budget (ms) for one tick-ahead batch so fast speeds stay responsive instead of spiraling into multi-tick stalls on slower CPUs
    /// (at least one tick always runs).
    /// </summary>
    const double AheadBudgetMs = 20;

    /// <summary>
    /// The wall time (ms) of the last ticks run ahead, until <see cref="TakeAheadMs"/> takes it.
    /// </summary>
    double _aheadMs;

    /// <summary>
    /// The wall time (ms) of the last ticks run ahead, 0 once taken (for the profiler).
    /// </summary>
    public override double TakeAheadMs()
    {
        double ms = _aheadMs;
        _aheadMs = 0;
        return ms;
    }

    /// <summary>
    /// The last ticks run ahead's ms, left for <see cref="TakeAheadMs"/>.
    /// </summary>
    public override double AheadMs => _aheadMs;

    /// <summary>
    /// Starts the next simulation ticks on a thread of their own, ahead of the clock (docs/simulation.md "Tick ahead"), while the host draws the
    /// world from the shown snapshots; <see cref="EndTickAhead"/> waits for them. As many run as a frame has owed lately (at least one, at most the
    /// frame budget), so at 2x and 5x a frame's ticks overlap the draw too. Nothing may touch <see cref="World"/> in between. Does nothing while
    /// paused or with ticks already ahead.
    /// </summary>
    public override void BeginTickAhead()
    {
        EnsureNotRunning();
        if (_aheadTicks > 0 || Simulation.IsPaused) return;
        // Origin shifts must run synchronously on the host thread so the shifted snapshot, terrain layer and camera move publish together.
        if (World.Commands.AnyPending(static c => c is Meitou.Simulation.Ground.SetMapOrigin)) return;
        // Rounded down (a tick short runs in the next frame; one too many holds the picture a frame), including the fractional tick already
        // accumulated in Simulation.Alpha plus a small jitter margin so non-integer rates (e.g. 1.5 at 3x/60 fps, 2.5 at 5x/60 fps) predict
        // the extra tick on the frames where Alpha crosses the threshold. The limit at least 1: under half speed (photo mode's slow motion) it fell
        // below the least.
        double limit = Math.Max(1, Simulation.MaxTicksPerFrame * Simulation.Speed);
        int count = (int)Math.Clamp(Math.Floor(_owedPerFrame + Simulation.Alpha + 0.08), 1, limit);
        if (_tickMs > 0) count = Math.Min(count, Math.Max(1, (int)Math.Floor(AheadBudgetMs / _tickMs)));
        (_heldPrevious, _heldCurrent, _heldTick, _held) = (World.PreviousSnapshot, World.Snapshot, World.Tick, true);
        // Each tick's start, as SimulationTick sets it (the clock summed tick by tick); the game clock moves when the ticks fall due.
        var starts = new (double Hours, bool Daytime)[count];
        double seconds = Clock.GameSeconds;
        for (int i = 0; i < count; i++, seconds += Simulation.TickSeconds) starts[i] = (Clock.TotalHoursAt(seconds), Clock.IsDaytimeAt(seconds));
        World.PhysicsSpeed = (float)Simulation.Speed;   // the ragdoll physics steps in real time
        TakeViewInputs();
        _runner ??= new TickRunner();
        _runner.Start(World, starts);
        _running = true;
        _aheadTicks = count;
    }

    /// <summary>
    /// Waits for the ticks <see cref="BeginTickAhead"/> started (rethrowing what they threw); they then wait to fall due.
    /// </summary>
    public override void EndTickAhead()
    {
        if (!_running) return;
        _running = false;
        _aheadMs = _runner!.Wait();   // one batch a frame at most: the last one, whether or not the profiler took the one before
        Measure(_aheadMs / _aheadTicks);
        if (AutoSlowshift) _workloadWork += _aheadMs / 1000;
    }

    /// <summary>
    /// Takes the ticks run ahead as run now: the game clock moves by them and the snapshots shown are the world's again (before a save, say).
    /// </summary>
    public void SettleAhead()
    {
        EnsureNotRunning();
        if (_aheadTicks == 0) return;
        for (; _aheadTicks > 0; _aheadTicks--) Clock.Advance(Simulation.TickSeconds);
        (_held, _heldPrevious, _heldCurrent) = (false, null, null);
    }

    /// <summary>
    /// Throws while ticks run ahead: nothing may touch the world then.
    /// </summary>
    void EnsureNotRunning()
    {
        if (_running) throw new InvalidOperationException("a simulation tick is running ahead: call EndTickAhead first");
    }

    /// <summary>
    /// The thread ticks run ahead on (one per session, idle between batches).
    /// </summary>
    sealed class TickRunner : IDisposable
    {
        /// <summary>
        /// The runner's thread.
        /// </summary>
        readonly Thread _thread;
        /// <summary>
        /// Released to start a batch, and when the batch is done.
        /// </summary>
        readonly SemaphoreSlim _start = new(0), _done = new(0);
        /// <summary>
        /// The world the batch ticks; null between batches.
        /// </summary>
        World? _world;
        /// <summary>
        /// Each tick's game hour and daytime, the clock's as the ticks would run in the frame.
        /// </summary>
        (double Hours, bool Daytime)[] _starts = [];
        /// <summary>
        /// The batch's wall time in ms.
        /// </summary>
        double _ms;
        /// <summary>
        /// What the batch threw, rethrown by <see cref="Wait"/>.
        /// </summary>
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? _failure;
        /// <summary>
        /// Set by <see cref="Dispose"/> to end the thread.
        /// </summary>
        volatile bool _stopping;

        /// <summary>
        /// Starts the runner's background thread, above normal like the render thread: it takes simulation items itself, so it
        /// must not sit below its own WorkerPool helpers and get preempted mid-phase.
        /// </summary>
        public TickRunner()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "Meitou.Tick", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        /// <summary>
        /// Starts a batch: the world's ticks with these start times.
        /// </summary>
        public void Start(World w, (double Hours, bool Daytime)[] tickStarts)
        {
            (_world, _starts, _failure) = (w, tickStarts, null);
            _start.Release();
        }

        /// <summary>
        /// Waits for the batch; rethrows what it threw, else returns its wall time in ms.
        /// </summary>
        public double Wait()
        {
            _done.Wait();
            _world = null;
            _failure?.Throw();
            return _ms;
        }

        /// <summary>
        /// The thread's loop: waits for a batch, runs its ticks (only the last two publish), keeps a failure and the time.
        /// </summary>
        void Run()
        {
            while (true)
            {
                _start.Wait();
                if (_stopping) return;
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    // Only the last two publish, as in a frame, the last one whole (the shown pair keeps its buffers: World's snapshot ring).
                    for (int i = 0; i < _starts.Length; i++)
                    {
                        (_world!.GameHours, _world.Daytime) = _starts[i];
                        _world.RunTick(publish: i >= _starts.Length - 2, views: i == _starts.Length - 1);
                    }
                }
                catch (Exception e)
                {
                    _failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e);
                }
                _ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                _done.Release();
            }
        }

        /// <summary>
        /// Ends the thread after any batch running.
        /// </summary>
        public void Dispose()
        {
            _stopping = true;
            _start.Release();
        }
    }

    #endregion

    #region Control tick

    /// <inheritdoc/>
    public override bool HasWorld => true;

    /// <summary>
    /// The pause and speed keys set the session's own clock.
    /// </summary>
    protected override void TakeClockActions(ActionState actions)
    {
        if (actions.Pressed(InputAction.Pause)) Simulation.PauseKey();
        if (actions.Pressed(InputAction.Speed1)) Simulation.SetSpeed(1);
        if (actions.Pressed(InputAction.Speed2)) Simulation.SetSpeed(Simulation.Speeds[1]);
        if (actions.Pressed(InputAction.Speed3)) Simulation.SetSpeed(Simulation.Speeds[2]);
        if (actions.Pressed(InputAction.TimeFaster)) Simulation.Faster();
        if (actions.Pressed(InputAction.TimeSlower)) Simulation.Slower();
    }

    #endregion
}