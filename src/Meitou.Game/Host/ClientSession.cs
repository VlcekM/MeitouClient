using System.Numerics;
using Meitou.Game.Host.Cameras;
using Meitou.Game.Host.Input;
using Meitou.Game.Host.WorldSync;
using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// What the host's game side holds of any session, with a world or without one: the focus the data was loaded round, the input, the bindings, the
/// camera rig, the real-time control tick, and the simulation as the interface sees it (<see cref="ISessionView"/>). <see cref="WorldSession"/> runs a
/// world of its own; the replica session shows a server's. Code that serves both (the interface, the effects, the sync classes) is typed on this class,
/// so it cannot reach a <c>World</c>: what only a session with a world may do is asked of the host's <c>LocalSession</c> (docs/replication.md "Client
/// session seam").
/// </summary>
public abstract class ClientSession : ISessionView, IDisposable
{
    #region Session

    /// <summary>
    /// Makes the session's client side: the control tick, the bindings and the camera rig over the ground or the sea.
    /// </summary>
    protected ClientSession(Vector3 focus, (double X0, double Z0, double X1, double Z1) region, Func<float, float, float> ground, double tickRate,
        InputBindings? bindings)
    {
        Focus = focus;
        Region = region;
        Ticks = new FixedStepClock(tickRate);
        Bindings = bindings ?? new InputBindings();

        // The game keeps its strategy camera above the water surface (docs/formats/camera.md); when Underwater view is on, the free/photo camera
        // follows the real seabed so it can dive below Y=100.
        Camera = new CameraRig(
            (x, z) => MathF.Max(ground(x, z), Data.World.WorldWater.Height),
            settings: null,
            freeGround: (x, z) => Rendering.Water.WaterFeatures.Underwater ? ground(x, z) : MathF.Max(ground(x, z), Data.World.WorldWater.Height));
    }

    /// <summary>
    /// The point the data was loaded around.
    /// </summary>
    public Vector3 Focus { get; }

    /// <summary>
    /// The loaded region in world X/Z (the detail streams with the camera beyond it).
    /// </summary>
    public (double X0, double Z0, double X1, double Z1) Region { get; }

    /// <summary>
    /// The real-time control tick (input actions, camera, UI).
    /// </summary>
    public FixedStepClock Ticks { get; }

    /// <summary>
    /// The input the host feeds from its window; each control tick consumes it.
    /// </summary>
    public InputState Input { get; } = new();

    /// <summary>
    /// The key and button bindings of the actions.
    /// </summary>
    public InputBindings Bindings { get; }

    /// <summary>
    /// The strategy and free cameras, moved by the control ticks.
    /// </summary>
    public CameraRig Camera { get; }

    /// <summary>
    /// Where the frame is between the previous and the current control tick (camera interpolation).
    /// </summary>
    public float Alpha => (float)Ticks.Alpha;

    /// <summary>
    /// The speed: 0 while paused by the player, else the speed the clock runs at.
    /// </summary>
    public double TimeScale => Simulation.Speed;

    /// <summary>
    /// The camera to draw this frame.
    /// </summary>
    public CameraState CameraAt() => Camera.At(Alpha);

    /// <summary>
    /// Called for each control tick's actions after the session's own handling (pause, speed, camera); the host's actions (quit, screenshot...).
    /// </summary>
    public event Action<ActionState>? Ticked;

    /// <summary>
    /// The snapshot the server's last frame made, without what the replica shows ahead of it (docs/replication.md "Responsiveness"): the shown snapshot
    /// itself for a session that runs its world.
    /// </summary>
    public virtual WorldSnapshot ServerSnapshot => CurrentSnapshot;

    /// <summary>
    /// Whether the panels shown for a selected or inspected character (health, skills, meters) are the world's own. False on a replica while it still
    /// shows them as they last came, until the server sends the newly picked character's (docs/replication.md "Responsiveness").
    /// </summary>
    internal virtual bool PanelsAreCurrent(CharacterId id) => true;

    /// <summary>
    /// The link's latency as one line (the round trip and how far the picture is held back); null for a session with no link. The fps counter
    /// shows the round trip by itself (<see cref="RoundTripSeconds"/>).
    /// </summary>
    public virtual string? NetStatusText => null;

    /// <summary>
    /// Whether the session shows the player's commands before the server has applied them (a replica's local echo, docs/replication.md
    /// "Responsiveness"): the interface then draws a placed item where it was put until the world shows it. False for a session whose world applies
    /// a command in the next tick.
    /// </summary>
    public virtual bool Predicts => false;

    /// <summary>
    /// A purely visual world-space offset added to <paramref name="id"/> while it stands free on its feet (a replica's start-of-walk prediction);
    /// zero for a session that runs its world.
    /// </summary>
    public virtual Vector3 VisualOffset(CharacterId id) => Vector3.Zero;

    /// <summary>
    /// How long the interface waits for the world to apply a held-item command before it shows the world's held item again, in seconds.
    /// </summary>
    public virtual double HeldWaitSeconds => 1;

    /// <summary>
    /// The smoothed round trip to the server in seconds; null for a session that has none.
    /// </summary>
    public virtual double? RoundTripSeconds => null;

    /// <summary>
    /// Whether the session runs a world of its own (a <see cref="WorldSession"/>): the saves, loads, scenes and editors need one.
    /// </summary>
    public virtual bool HasWorld => false;

    /// <summary>
    /// Ends the session: gives its resources back.
    /// </summary>
    public abstract void Dispose();

    /// <summary>
    /// Hands the control tick's handlers (<see cref="Ticked"/>) to <paramref name="next"/>, the session that replaces this one in the same window (a server
    /// joined or left in this process); the bindings go with its constructor.
    /// </summary>
    internal void HandTo(ClientSession next)
    {
        next.Ticked = Ticked;
        Ticked = null;
    }

    #endregion

    #region Frame advance

    /// <summary>
    /// The drawn frame's length in seconds, smoothed over the last ten or so frames (the strategy camera's turn and tilt averaging counts in it).
    /// </summary>
    double _frameSeconds;

    /// <summary>
    /// Epoch and cumulative camera offset last applied from <see cref="WorldSnapshot.MapOriginShiftSeq"/>.
    /// </summary>
    long _originEpoch = -1, _originShiftSeq = -1;
    (double X, double Z) _originCamOffset;

    /// <summary>
    /// Whether <see cref="AdvanceSimulation"/> runs before the frame's control ticks (true on a replica, whose snapshot interpolation and visual
    /// clocks feed the camera leash before <see cref="Tick"/> runs; false on a local world so inputs enqueued in <see cref="Tick"/> run this frame).
    /// </summary>
    internal virtual bool AdvanceSimulationBeforeTicks => false;

    /// <summary>
    /// Runs one frame's worth of real time: the control ticks it holds, then what moves the picture on; returns the control ticks.
    /// </summary>
    public int Advance(double realSeconds)
    {
        _frameSeconds = _frameSeconds == 0 ? realSeconds : _frameSeconds + (realSeconds - _frameSeconds) * 0.1;
        Camera.Strategy.DrawnFrameSeconds = (float)_frameSeconds;

        if (AdvanceSimulationBeforeTicks) AdvanceSimulation(realSeconds);
        int n = Ticks.Advance(realSeconds);
        for (int i = 0; i < n; i++) Tick();
        if (!AdvanceSimulationBeforeTicks) AdvanceSimulation(realSeconds);
        ApplyOriginCameraShift();
        return n;
    }

    /// <summary>
    /// Applies any pending <see cref="Meitou.Simulation.Ground.SetMapOrigin"/> camera shift on the same frame the snapshot publishes so the camera
    /// moves atomically with shifted characters, buildings, terrain and foliage.
    /// </summary>
    void ApplyOriginCameraShift()
    {
        var snap = CurrentSnapshot;
        long epoch = Epoch;
        if (_originEpoch != epoch)
        {
            _originEpoch = epoch;
            _originShiftSeq = snap.MapOriginShiftSeq;
            _originCamOffset = snap.MapOriginCameraOffset;
            return;
        }

        if (snap.MapOriginShiftSeq == _originShiftSeq) return;

        float dx = (float)(snap.MapOriginCameraOffset.X - _originCamOffset.X);
        float dz = (float)(snap.MapOriginCameraOffset.Z - _originCamOffset.Z);
        _originShiftSeq = snap.MapOriginShiftSeq;
        _originCamOffset = snap.MapOriginCameraOffset;
        if (dx == 0f && dz == 0f) return;

        if (!Camera.IsFree)
        {
            var s = Camera.Strategy;
            Camera.Place(s.PivotXz + new Vector2(dx, dz), s.Yaw, s.Pitch, s.Distance);
        }
        else
        {
            var cur = Camera.Free.State;
            var delta = new Vector3(dx, 0f, dz);
            Camera.TakeOver(cur with { Eye = cur.Eye + delta, Target = cur.Target + delta }, strategy: false);
        }
    }

    /// <summary>
    /// Feeds real time to the simulation's side only (a world runs its ticks, a replica takes what arrived); returns how many ticks ran.
    /// </summary>
    public abstract int AdvanceSimulation(double realSeconds);

    /// <summary>
    /// A simulation tick's wall time (ms), smoothed (the host's dynamic tick ahead reads it); 0 where no tick runs here.
    /// </summary>
    public virtual double TickMs => 0;

    /// <summary>
    /// The wall time (ms) of the last ticks run ahead; 0 where none run here.
    /// </summary>
    public virtual double AheadMs => 0;

    /// <summary>
    /// The wall time (ms) of the last ticks run ahead, 0 once taken (for the profiler).
    /// </summary>
    public virtual double TakeAheadMs() => 0;

    /// <summary>
    /// Starts the next simulation ticks beside the draw (docs/simulation.md "Tick ahead"); nothing where no tick runs here.
    /// </summary>
    public virtual void BeginTickAhead()
    {
    }

    /// <summary>
    /// Waits for the ticks <see cref="BeginTickAhead"/> started.
    /// </summary>
    public virtual void EndTickAhead()
    {
    }

    /// <summary>
    /// With <see cref="LoadingPause"/> on, the camera's load is under way: the HUD shows the original's <c>Loading...</c> panel.
    /// </summary>
    public virtual bool ZonesLoading => false;

    /// <summary>
    /// The original's loading pause is on (the game is held while the zones round the camera load); only a session with a world holds.
    /// </summary>
    public virtual bool LoadingPause { get; set; }

    /// <summary>
    /// Runs <paramref name="ticks"/> simulation ticks now while the game is paused (the control channel's <c>step</c>); a session without a world
    /// cannot, and returns the tick it shows.
    /// </summary>
    public virtual long Step(int ticks) => ShownTick;

    /// <summary>
    /// While the game is paused: applies the commands queued so far at once and publishes the snapshot, so the control channel's reply already shows
    /// their effect. A session without a world cannot (the server applies them between its loop frames); returns false, nothing done.
    /// </summary>
    public virtual bool ApplyPausedCommandsNow() => false;

    /// <summary>
    /// The control ticks' wall time since the host last cleared it: the input and camera.
    /// </summary>
    public double CameraMs { get; set; }

    /// <summary>
    /// The host's <see cref="Ticked"/> handlers' wall time (ms) since the host last cleared it.
    /// </summary>
    public double HandlersMs { get; set; }

    #endregion

    #region Control tick

    /// <summary>
    /// Local seasonal preference, including when connected to another player's world.
    /// </summary>
    internal Func<int>? ChristmasMask { get; set; }

    /// <summary>
    /// Intersect the local Christmas preferences with the active world rules.
    /// </summary>
    internal int ChristmasParts => CurrentSnapshot.Rules.Christmas.Parts & (ChristmasMask?.Invoke() ?? -1);

    /// <summary>
    /// One control tick: the actions from the input (pause, speed), then the camera.
    /// </summary>
    public ActionState Tick()
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var actions = Bindings.Resolve(Input.Consume());
        TakeClockActions(actions);
        Camera.Update((float)Ticks.TickSeconds, actions);
        long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        Ticked?.Invoke(actions);
        long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
        CameraMs += (t1 - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        HandlersMs += (t2 - t1) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        return actions;
    }

    /// <summary>
    /// The pause and speed keys of a control tick: a world's session sets its own clock, a replica asks the server.
    /// </summary>
    protected abstract void TakeClockActions(ActionState actions);

    #endregion

    #region Host settings and answers

    /// <summary>
    /// The walkability the picks, the formation preview and the effects ask the ground and the floors of: the world's own, or a replica's, which holds
    /// the navmesh zones round the camera and the buildings the snapshot shows.
    /// </summary>
    public abstract IWalkability Walkability { get; }

    /// <summary>
    /// Whether <paramref name="at"/> lies inside an intact basement building whose interior mask cuts the terrain (the effects skip the ground there).
    /// </summary>
    public abstract bool InsideCutRoom(Vector3 at);

    /// <summary>
    /// The Faction tab's contracts and upcoming events (<see cref="World.ActiveContracts"/>, the population's <c>UpcomingEvents</c>) for the seat's
    /// faction, with the faction names as <paramref name="factionName"/> gives them; a replica asks the server and shows the last answer.
    /// </summary>
    public abstract (IReadOnlyList<FactionInfoLine> Contracts, IReadOnlyList<FactionInfoLine> Events) FactionInfo(Func<int, string?> factionName);

    /// <summary>
    /// Whether the player is in the Thieves Guild (the Faction tab's Information); a replica shows the last <see cref="FactionInfo"/> answer's.
    /// </summary>
    public virtual bool ThievesGuildMember => false;

    /// <summary>
    /// The Luckyren blood setting the host hands the simulation; on a replica a server rule, so a write is ignored.
    /// </summary>
    public abstract bool Luckyren { get; set; }

    /// <summary>
    /// Whether the player may rotate inventory items. A local world answers directly so a change takes effect even while paused.
    /// </summary>
    internal virtual bool RotateItems => CurrentSnapshot.Rules.RotateItems;

    /// <summary>
    /// The most ground items the world keeps (the setting, applied at the next drop); on a replica a server rule, so a write is ignored.
    /// </summary>
    public abstract int GroundItemLimit { set; }

    /// <summary>
    /// Whether the simulation's sight counts the interior lamps as lit all day (the renderer's <c>interiorlamps</c> switch); ignored on a replica.
    /// </summary>
    public abstract bool InteriorLampsAllDay { set; }

    #endregion

    #region Seam

    /// <summary>
    /// One index for the shown characters, shared by the interface, audio and character draw list on the render thread.
    /// </summary>
    readonly SnapshotIndex _shownCharacters = new();

    /// <summary>
    /// Finds a character by slot and generation in the current snapshot or the one a draw is already reading.
    /// </summary>
    internal CharacterSnapshot? CharacterOf(CharacterId id, WorldSnapshot? shown = null)
    {
        _shownCharacters.Index(shown ?? CurrentSnapshot);
        return _shownCharacters.TryGetValue(id, out var found) ? found : null;
    }

    /// <summary>
    /// Releases the old snapshot on a change of world.
    /// </summary>
    internal void ClearCharacterIndex() => _shownCharacters.Clear();

    /// <inheritdoc/>
    public abstract WorldSnapshot CurrentSnapshot { get; }

    /// <inheritdoc/>
    public abstract WorldSnapshot PreviousSnapshot { get; }

    /// <inheritdoc/>
    public abstract long ShownTick { get; }

    /// <inheritdoc/>
    public abstract float SimulationAlpha { get; }

    /// <summary>
    /// Continuous visual game seconds since the session started (still while paused, scaled with game speed): smooth at display frame rate on both
    /// local worlds and replicas, decoupled from the server send rate.
    /// </summary>
    public virtual double ShownGameSeconds => Clock.GameSeconds + SimulationAlpha * Simulation.TickSeconds;

    /// <summary>
    /// Continuous visual game hours since the session started (<see cref="ShownGameSeconds"/> in game hours), for water waves, heat haze and stars.
    /// </summary>
    public double ShownHoursSinceStart => ShownGameSeconds / GameClock.SecondsPerGameHour;

    /// <summary>
    /// Continuous visual total game hours (<c>day x 24 + hourOfDay</c>) for the sun, moon, sky and weather schedule.
    /// </summary>
    public virtual double ShownTotalHours => Clock.TotalHoursAt(ShownGameSeconds);

    /// <summary>
    /// Continuous visual time of day in <c>[0, 24)</c>, derived from <see cref="ShownTotalHours"/>.
    /// </summary>
    public double ShownHourOfDay
    {
        get
        {
            double h = ShownTotalHours % 24;
            if (h < 0) h += 24;
            return h >= 24 ? 0 : h;
        }
    }

    /// <summary>
    /// Visual game day matching <see cref="ShownHourOfDay"/> (derived from <see cref="ShownTotalHours"/> so midnight never steps backwards).
    /// </summary>
    public long ShownDay => (long)Math.Floor(ShownTotalHours / 24);

    /// <summary>
    /// Continuous visual simulation tick position (fractional ticks) for effects timed against simulation ticks.
    /// </summary>
    public virtual double ShownTickPosition => ShownTick + SimulationAlpha;

    /// <inheritdoc/>
    public abstract long Epoch { get; }

    /// <inheritdoc/>
    public abstract long CommandTick { get; }

    /// <summary>
    /// Whether this session's debug commands (the cheats) reach a world: always for a world of its own; on a server's client only once the server
    /// made the connection an admin's (docs/replication.md "Host and join").
    /// </summary>
    public virtual bool MayCheat => true;

    /// <summary>
    /// Whether the server holds this client's camera near its own squads (<see cref="Simulation.Session.WorldRules.ForceCameraLeash"/>); an
    /// admin's (the host's among them) follows its own setting.
    /// </summary>
    public bool LeashForced => CurrentSnapshot.Rules.ForceCameraLeash && !MayCheat;

    /// <summary>
    /// Whether the last <see cref="Enqueue"/> call updated a local inventory grid echo (so <c>InventoryWindows</c> does not also hide/draw a
    /// duplicate lift or placement ghost).
    /// </summary>
    internal virtual bool EchoedLastInventory => false;

    /// <summary>
    /// The item left on the cursor by a locally predicted <c>PlaceHeld</c> swap or stack-limit remainder, or null when the cursor cleared.
    /// </summary>
    internal virtual Simulation.Items.HeldItemView? EchoedHeldItem => null;

    /// <inheritdoc/>
    public abstract ISessionEvents Events { get; }

    /// <inheritdoc/>
    public abstract void Enqueue(SimCommand command);

    /// <inheritdoc/>
    public abstract SimulationClock Simulation { get; }

    /// <inheritdoc/>
    public abstract GameClock Clock { get; }

    /// <inheritdoc/>
    public abstract void RequestSpeed(double speed);

    /// <inheritdoc/>
    public abstract void RequestPause();

    /// <inheritdoc/>
    public abstract void RequestTogglePause();

    /// <inheritdoc/>
    public abstract bool MenuPauseRequested { get; set; }

    /// <inheritdoc/>
    public abstract bool PausesForWindows { get; }

    #endregion

    #region Seat interest

    /// <inheritdoc/>
    public abstract CharacterId Pointed { get; set; }

    /// <inheritdoc/>
    public abstract Vector3? HighlightCentre { get; set; }

    /// <summary>
    /// How far from <see cref="HighlightCentre"/> the held Highlight key outlines characters (the player's setting): the simulation publishes the
    /// outline colours' talk facts within it.
    /// </summary>
    public virtual float HighlightReach { get; set; } = Meitou.Simulation.Player.PlayerSeat.DefaultHighlightReach;

    /// <inheritdoc/>
    public abstract IReadOnlyList<string> ShownMachines { get; set; }

    /// <inheritdoc/>
    public abstract bool AllSelectedGrids { get; set; }

    /// <inheritdoc/>
    public abstract Vector3? ViewEye { get; set; }

    /// <inheritdoc/>
    public abstract IReadOnlySet<string>? ShownInteriors { get; set; }

    /// <inheritdoc/>
    public abstract bool StorageLevelsApply { get; set; }

    /// <inheritdoc/>
    public abstract Func<(float Near, float Gigantic)?>? NearReach { get; set; }

    /// <inheritdoc/>
    public abstract bool FormationDrag { get; set; }

    /// <inheritdoc/>
    public abstract bool SquadFormations { get; set; }

    /// <summary>
    /// Whether this player has muted their microphone or disabled proximity voice chat (replicated to other players' overhead name tags).
    /// </summary>
    public virtual bool VoiceMuted { get; set; }

    #endregion
}
