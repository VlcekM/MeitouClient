using System.Diagnostics;
using System.Numerics;
using Meitou.Game.Host.Input;
using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// A session that shows a server's world and plays one seat of it (docs/replication.md "Replica session"): no world of its own, no ticks. The
/// snapshots are rebuilt from the frames the server sends (<see cref="ReplicaConnection"/>), the frame is drawn between the last two of them
/// slightly behind the newest, the commands go to the server, and the seat's inputs go up in one interest message. The clocks are the server's: the
/// speed and pause buttons ask for a speed (<see cref="SetTimeScale"/>) and the clock shows what the snapshot says.
/// </summary>
public sealed class ReplicaSession : ClientSession
{
    #region Session

    /// <summary>
    /// The connection to the server.
    /// </summary>
    readonly ReplicaConnection _connection;

    /// <summary>
    /// The walkability of the client's own navmesh round the camera.
    /// </summary>
    readonly IWalkability _walkability;

    /// <summary>
    /// What the shown snapshot pair is made of; the newest the receive thread made until the game's thread takes it (<see cref="AdvanceSimulation"/>).
    /// </summary>
    ReplicaFrame _frame;

    /// <summary>
    /// The epoch of the world the camera was last placed in: a frame of another (the server loaded a game or started one) puts it on the seat's
    /// characters again.
    /// </summary>
    long _cameraEpoch;

    /// <summary>
    /// A session that shows the server <paramref name="connection"/> holds, which has applied its first frame; the camera rig works over
    /// <paramref name="ground"/> and the nearby picks ask <paramref name="walkability"/>.
    /// </summary>
    public ReplicaSession(ReplicaConnection connection, Vector3 focus, (double X0, double Z0, double X1, double Z1) region,
        Func<float, float, float> ground, double tickRate, IWalkability walkability, InputBindings? bindings = null)
        : base(focus, region, ground, tickRate, bindings)
    {
        _connection = connection;
        _walkability = walkability;
        _frame = connection.Latest ?? throw new InvalidOperationException("the replica has no frame yet");
        _cameraEpoch = _frame.Epoch;
        _events = new ReplicaSessionEvents(() => ShownTick);
        connection.Events = _events.Feed;
        _events.WantedChanged += _ => _interestDue = true;
        Simulation = new SimulationClock();
        Clock = _frame.Current.Clock.ToGameClock();
        TakeClock(_frame.Current.Clock);
    }

    /// <summary>
    /// The seat this session plays on the server.
    /// </summary>
    public int Seat => _connection.Welcome?.Seat ?? 0;

    /// <summary>
    /// The server's address.
    /// </summary>
    public string Remote => _connection.Remote;

    /// <summary>
    /// What the link counts (frames applied and failed, bytes), for the log.
    /// </summary>
    public ReplicaLink Link => _connection.Link;

    /// <inheritdoc/>
    public override void Dispose()
    {
        Ragdolls?.Dispose();
        _connection.Dispose();
    }

    #endregion

    #region Shown frame

    /// <summary>
    /// The server's terrain and map patches, put in the layer the readers follow.
    /// </summary>
    readonly ReplicaGround _ground = new();

    /// <summary>
    /// How far between the previous and the current snapshot the frame is: the time since the newest frame came over the time frames come at.
    /// </summary>
    float _alpha;

    /// <inheritdoc/>
    public override WorldSnapshot CurrentSnapshot => _frame.Current;

    /// <inheritdoc/>
    public override WorldSnapshot PreviousSnapshot => _frame.Previous;

    /// <inheritdoc/>
    public override long ShownTick => _frame.Tick;

    /// <inheritdoc/>
    public override float SimulationAlpha => _alpha;

    /// <inheritdoc/>
    public override long Epoch => _frame.Epoch;

    /// <summary>
    /// The replica's own ragdolls (docs/replication.md "Ragdolls on a replica"), which put the bones of every whole body, limb and carried body on
    /// the snapshots shown; null: the server's bones are shown as they come.
    /// </summary>
    public ReplicaRagdolls? Ragdolls { get; set; }

    /// <summary>
    /// The snapshot last shown with the ragdolls' bones on it (the frame before the newest), and the epoch they belong to.
    /// </summary>
    WorldSnapshot? _shownBefore;

    /// <summary>
    /// The epoch of the frames the ragdolls last ran on.
    /// </summary>
    long _ragdollEpoch;

    /// <summary>
    /// Takes the newest frame the receive thread applied, sets the clocks from it, places the frame between the last two and sends the seat's interest.
    /// Returns 1 when the picture moved on (a tick of the server's came over), else 0.
    /// </summary>
    public override int AdvanceSimulation(double realSeconds)
    {
        int moved = 0;
        if (_connection.Latest is { } latest && !ReferenceEquals(latest, _frame))
        {
            _frame = WithRagdolls(latest);
            if (latest.Epoch != _cameraEpoch) FollowNewWorld(latest);

            TakeClock(latest.Current.Clock);
            _ground.Take(latest.Current, latest.Epoch);
            _derived?.Derive(latest.Current, latest.Epoch);
            moved = 1;
        }

        double sinceArrival = Stopwatch.GetElapsedTime(_frame.ArrivedAt).TotalSeconds;
        _alpha = (float)Math.Clamp(sinceArrival / Math.Max(_frame.Interval, 0.005), 0, 1);
        SendInterest();
        return moved;
    }

    /// <summary>
    /// The server's world changed: the camera goes to the leader of the seat's active squad, keeping its heading, pitch and distance (as a load of
    /// the host's does).
    /// </summary>
    void FollowNewWorld(ReplicaFrame latest)
    {
        _cameraEpoch = latest.Epoch;
        if (ReplicaStart.SeatLeader(latest.Current) is not { } lead) return;

        var view = Camera.Current;
        Camera.Place(new Vector2(lead.Position.X, lead.Position.Z), view.Yaw, view.Pitch, view.Distance, lead.Position.Y);
    }

    /// <summary>
    /// <paramref name="latest"/> with the replica's own ragdolls stepped to its tick and their bones on its snapshot; the pair is the last snapshot shown
    /// and this one. The frame itself without ragdolls (<see cref="Ragdolls"/>).
    /// </summary>
    ReplicaFrame WithRagdolls(ReplicaFrame latest)
    {
        if (Ragdolls is not { } ragdolls) return latest;

        if (latest.Epoch != _ragdollEpoch)
        {
            ragdolls.Reset();
            (_ragdollEpoch, _shownBefore) = (latest.Epoch, null);
        }

        var shown = ragdolls.Take(latest.Current, latest.Previous, ViewEye ?? Camera.Current.Target);
        var before = _shownBefore ?? shown;
        _shownBefore = shown;

        return latest with { Previous = before, Current = shown };
    }

    /// <inheritdoc/>
    public override long CommandTick => Math.Max(_connection.Latest?.Tick ?? 0, _frame.Tick);

    /// <summary>
    /// The world's events as the server sent them, released as the shown tick reaches them.
    /// </summary>
    readonly ReplicaSessionEvents _events;

    /// <inheritdoc/>
    public override ISessionEvents Events => _events;

    /// <summary>
    /// The effects made from the snapshots (null until <see cref="Derive"/>).
    /// </summary>
    ReplicaDerivedEvents? _derived;

    /// <summary>
    /// Makes the combat sounds, the parries' sparks and the blood of the characters in view from the snapshots instead of receiving them from the
    /// server (docs/replication.md "Derived effects"); the game data and the animation library are read when they are loaded.
    /// </summary>
    public void Derive(Func<Meitou.Data.GameDatabase?> database, Func<Meitou.Data.Gameplay.AnimationLibrary?> library)
    {
        _derived = new ReplicaDerivedEvents(database, library, _events.FeedDerived, _events.Stats.Saw);
        _events.Derives = true;
        _events.WantedChangedByMode();
    }

    /// <summary>
    /// Verification: the server sends the derived kinds too and the derived events are only logged, to be paired with them.
    /// </summary>
    public bool ComparingEvents
    {
        get => _events.Comparing;
        set
        {
            _events.Comparing = value;
            _events.WantedChangedByMode();
        }
    }

    /// <summary>
    /// What the event feed carried, by kind.
    /// </summary>
    public ReplicaEventStats EventStats => _events.Stats;

    /// <summary>
    /// The bytes of the Events segments received so far.
    /// </summary>
    public long EventBytes => _connection.EventBytes;

    #endregion

    #region Commands and clocks

    /// <summary>
    /// The command types that were dropped because a remote seat cannot send them (each is named once in the log).
    /// </summary>
    readonly HashSet<Type> _dropped = [];

    /// <summary>
    /// The server's speed and pause as the snapshot says, kept in the clock the interface reads.
    /// </summary>
    public override SimulationClock Simulation { get; }

    /// <summary>
    /// The server's game time as the snapshot says.
    /// </summary>
    public override GameClock Clock { get; }

    /// <summary>
    /// Sends a command to the server unless a remote seat could not send it (a world-wide one: the server derives those).
    /// </summary>
    public override void Enqueue(SimCommand command)
    {
        if (CommandWire.EntryOf(command.GetType()) is { Access: not CommandAccess.Seat })
        {
            if (_dropped.Add(command.GetType())) Console.WriteLine($"replica   {command.GetType().Name} is not sent: a remote seat cannot give it");
            return;
        }

        try
        {
            _connection.Send(command);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException or WireException)
        {
            if (_dropped.Add(command.GetType())) Console.WriteLine($"replica   {command.GetType().Name} is not sent: {e.Message}");
        }
    }

    /// <summary>
    /// Puts the clocks at what the snapshot's view says.
    /// </summary>
    void TakeClock(ClockView view)
    {
        var mode = view.Mode;
        var speeds = Simulation.Speeds;
        if (mode.Speeds.Count >= 3 && (speeds[1] != mode.Speeds[1] || speeds[2] != mode.Speeds[2])) Simulation.SetFastSpeeds(mode.Speeds[1], mode.Speeds[2]);

        Simulation.RestoreSpeeds(new SimulationClock.SpeedState(mode.Speed, mode.LastSpeed, mode.LastSpeed));
        Simulation.RequestedPause = mode.RequestedPause;
        Simulation.LoadingHold = mode.LoadingHold;
        Clock.SetTotalHours(view.GameHours);
    }

    /// <inheritdoc/>
    public override void RequestSpeed(double speed) => Enqueue(new SetTimeScale(speed == 0, speed == 0 ? Simulation.LastNonZeroSpeed : speed) { Tick = CommandTick });

    /// <inheritdoc/>
    public override void RequestPause() => Enqueue(new SetTimeScale(true, Simulation.LastNonZeroSpeed) { Tick = CommandTick });

    /// <inheritdoc/>
    public override void RequestTogglePause() => Enqueue(new SetTimeScale(Simulation.Speed > 0, Simulation.LastNonZeroSpeed) { Tick = CommandTick });

    /// <inheritdoc/>
    public override bool PausesForWindows => false;

    /// <summary>
    /// No menu or build mode holds the server's game (a shared game is not paused for one player's window); the flag reads false.
    /// </summary>
    public override bool MenuPauseRequested
    {
        get => false;
        set { }
    }

    /// <summary>
    /// The pause and speed keys ask the server for the speed.
    /// </summary>
    protected override void TakeClockActions(ActionState actions)
    {
        if (actions.Pressed(InputAction.Pause)) RequestTogglePause();
        if (actions.Pressed(InputAction.Speed1)) RequestSpeed(1);
        if (actions.Pressed(InputAction.Speed2)) RequestSpeed(Simulation.Speeds[1]);
        if (actions.Pressed(InputAction.Speed3)) RequestSpeed(Simulation.Speeds[2]);
        if (actions.Pressed(InputAction.TimeFaster)) RequestSpeed(Simulation.Speeds.FirstOrDefault(s => s > Simulation.LastNonZeroSpeed, Simulation.Speeds[^1]));
        if (actions.Pressed(InputAction.TimeSlower)) RequestSpeed(Simulation.Speeds.LastOrDefault(s => s < Simulation.LastNonZeroSpeed, Simulation.Speeds[0]));
    }

    #endregion

    #region Seat interest

    /// <summary>
    /// The least seconds between interest messages.
    /// </summary>
    const double InterestEvery = 0.05;

    /// <summary>
    /// The message last sent.
    /// </summary>
    SeatInterestMessage? _sent;

    /// <summary>
    /// The clock the last message was sent at (<see cref="Stopwatch.GetTimestamp"/>).
    /// </summary>
    long _sentAt;

    /// <summary>
    /// Whether something that is not part of the message changed that the server should hear of at once.
    /// </summary>
    bool _interestDue;

    /// <inheritdoc/>
    public override CharacterId Pointed { get; set; } = CharacterId.None;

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
    public override bool StorageLevelsApply { get; set; } = true;

    /// <inheritdoc/>
    public override Func<(float Near, float Gigantic)?>? NearReach { get; set; }

    /// <inheritdoc/>
    public override bool FormationDrag { get; set; }

    /// <inheritdoc/>
    public override bool SquadFormations { get; set; }

    /// <summary>
    /// Sends the interest message when it differs from the last one (at most every <see cref="InterestEvery"/> seconds).
    /// </summary>
    void SendInterest()
    {
        if (Stopwatch.GetElapsedTime(_sentAt).TotalSeconds < InterestEvery) return;

        var message = InterestNow();
        if (message.Says(_sent) && !_interestDue) return;

        (_sent, _sentAt, _interestDue) = (message, Stopwatch.GetTimestamp(), false);
        _connection.Send(message);
    }

    /// <summary>
    /// What the seat looks at and wants now.
    /// </summary>
    SeatInterestMessage InterestNow()
    {
        var near = NearReach?.Invoke();
        var view = ViewEye ?? Camera.Current.Target;
        return new SeatInterestMessage(view, Pointed, HighlightCentre, ShownMachines, AllSelectedGrids, ShownInteriors, near?.Near ?? 0,
            near?.Gigantic ?? 0, FormationDrag, SquadFormations, _events.ServerWanted);
    }

    #endregion

    #region Host settings and answers

    /// <summary>
    /// The seconds between the Faction tab's questions while it is open.
    /// </summary>
    const double FactionInfoEvery = 1;

    /// <summary>
    /// When the Faction tab's lists were asked for last (<see cref="Stopwatch.GetTimestamp"/>).
    /// </summary>
    long _askedAt;

    /// <inheritdoc/>
    public override IWalkability Walkability => _walkability;

    /// <inheritdoc/>
    public override bool InsideCutRoom(Vector3 at) => false;

    /// <summary>
    /// The server's Luckyren rule; a write is ignored.
    /// </summary>
    public override bool Luckyren
    {
        get => CurrentSnapshot.Rules.Luckyren;
        set { }
    }

    /// <summary>
    /// A server rule: ignored.
    /// </summary>
    public override int GroundItemLimit
    {
        set { }
    }

    /// <summary>
    /// The server's own setting: ignored.
    /// </summary>
    public override bool InteriorLampsAllDay
    {
        set { }
    }

    /// <inheritdoc/>
    public override (IReadOnlyList<FactionInfoLine> Contracts, IReadOnlyList<FactionInfoLine> Events) FactionInfo(Func<int, string?> factionName)
    {
        if (Stopwatch.GetElapsedTime(_askedAt).TotalSeconds >= FactionInfoEvery)
        {
            _askedAt = Stopwatch.GetTimestamp();
            _connection.AskFactionInfo();
        }

        return _connection.FactionInfo ?? ([], []);
    }

    #endregion
}
