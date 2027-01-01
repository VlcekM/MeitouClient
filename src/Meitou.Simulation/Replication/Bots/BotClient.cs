using System.Diagnostics;
using System.Numerics;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Bots;

/// <summary>
/// A scripted player with no world (docs/replication.md "Transport and fan-out", "Bots"): it joins through a <see cref="ReplicaLink"/>, keeps its view
/// on its characters, and now and then selects them and orders them to walk to a random place near where they stand. It reads the characters it sees
/// from its replica's snapshot, as a client would.
/// </summary>
public sealed class BotClient : IDisposable
{
    #region Bot

    /// <summary>
    /// Seconds between the view messages.
    /// </summary>
    const double InterestEvery = 0.5;

    /// <summary>
    /// Seconds between keep-alives (a bot that sends nothing else).
    /// </summary>
    const double KeepAliveEvery = 5;

    /// <summary>
    /// The nearest a move order's target is to the characters' leader.
    /// </summary>
    const float MinWalk = 80;

    /// <summary>
    /// The furthest a move order's target is from the characters' leader.
    /// </summary>
    const float MaxWalk = 500;

    /// <summary>
    /// The link.
    /// </summary>
    readonly ReplicaLink _link;

    /// <summary>
    /// Makes the choices.
    /// </summary>
    readonly Random _random;

    /// <summary>
    /// The bot index distributes new characters across the server's offered starting towns.
    /// </summary>
    readonly int _index;

    /// <summary>
    /// Creation already confirmed, while its acknowledgement is still in flight.
    /// </summary>
    CharacterId _confirmed = CharacterId.None;

    /// <summary>
    /// The mean seconds between orders.
    /// </summary>
    readonly double _orderEvery;

    /// <summary>
    /// The clock (seconds) the next order is due at.
    /// </summary>
    double _nextOrder;

    /// <summary>
    /// The clock the next view message is due at.
    /// </summary>
    double _nextInterest;

    /// <summary>
    /// The clock the next keep-alive is due at.
    /// </summary>
    double _nextKeepAlive;

    /// <summary>
    /// The view last sent.
    /// </summary>
    Vector3? _lastView;

    /// <summary>
    /// The streams a bot asks for: what a rendered client plays and draws.
    /// </summary>
    const EventStreams WantedStreams = EventStreams.Sounds | EventStreams.Blood | EventStreams.Sparks | EventStreams.Floaters | EventStreams.Notices;

    /// <summary>
    /// The seat interest that asks for <see cref="WantedStreams"/> and says nothing else (the view goes by the interest messages).
    /// </summary>
    internal static readonly SeatInterestMessage WantedInterest =
        new(null, CharacterId.None, null, [], false, null, 0, 0, false, false, WantedStreams);

    /// <summary>
    /// Reads the event segments (a bot has no mods, so no loose sound files).
    /// </summary>
    readonly WorldEventDecoder _decoder = new();

    /// <summary>
    /// Whether the streams were asked for.
    /// </summary>
    bool _askedForEvents;

    /// <summary>
    /// The stopwatch timestamp the last frame was applied at (0 before the first).
    /// </summary>
    long _lastFrameAt;

    /// <summary>
    /// The longest stopwatch time between two applied frames since <see cref="TakeWorstFrameGapMs"/> last ran.
    /// </summary>
    long _worstGap;

    /// <summary>
    /// Optional benchmark driver. A regular bot retains its original random walk.
    /// </summary>
    internal BotBehaviour? Behaviour { get; }

    /// <summary>
    /// A bot on <paramref name="connection"/> for the player <paramref name="playerId"/>; <paramref name="seed"/> makes its choices,
    /// <paramref name="orderEvery"/> is the mean seconds between its orders.
    /// </summary>
    public BotClient(IConnection connection, string playerId, IWireRecords records, int seed, double orderEvery = 6)
        : this(connection, playerId, records, seed, orderEvery, null, null)
    {
    }

    /// <summary>
    /// A benchmark bot using its own synthetic identity and a deterministic role. The swarm's caller owns a supplied key.
    /// </summary>
    internal BotClient(IConnection connection, string playerId, IWireRecords records, int seed, double orderEvery, BotProfile? profile, PlayerKey? key)
    {
        _link = new ReplicaLink(connection, playerId, records, null, null, key);
        if (profile is not null) Behaviour = new BotBehaviour(profile, seed, orderEvery);

        _index = seed;
        _random = new Random(seed);
        _orderEvery = orderEvery;
        _nextOrder = orderEvery * _random.NextDouble();
        _link.FrameApplied += CountEvents;
    }

    /// <summary>
    /// The link (its state, replica and counters).
    /// </summary>
    public ReplicaLink Link => _link;

    /// <summary>
    /// Orders sent. Profiled bots count successful decisions, with the per-action breakdown in the activity report.
    /// </summary>
    public int Orders
    {
        get => Behaviour?.Activity.Actions ?? field;
        private set;
    }

    /// <summary>
    /// World events received.
    /// </summary>
    public long EventsSeen { get; private set; }

    /// <summary>
    /// The longest time in milliseconds between two applied frames since the last call (a stall on the link shows here), and starts the next period.
    /// </summary>
    public double TakeWorstFrameGapMs() => Stopwatch.GetElapsedTime(0, Interlocked.Exchange(ref _worstGap, 0)).TotalMilliseconds;

    /// <summary>
    /// Leaves the server.
    /// </summary>
    public void Dispose() => _link.Dispose();

    #endregion

    #region Step

    /// <summary>
    /// One turn of the bot's loop at <paramref name="now"/> seconds: takes what arrived, then sends what is due.
    /// </summary>
    public void Step(double now)
    {
        _link.Pump();
        if (_link.State != LinkState.Seated || _link.Assembler?.Current is not { } snapshot) return;

        if (!_askedForEvents) _askedForEvents = _link.SendSeatInterest(WantedInterest);

        if (!snapshot.Viewer.Starter.IsNone) ConfirmCreation(snapshot);
        else if (Behaviour is { } driver) Drive(driver, snapshot, now);
        else if (now >= _nextInterest || now >= _nextOrder)
        {
            var mine = OwnCharacters(snapshot);
            if (mine.Count > 0 && now >= _nextInterest) SendInterest(now, mine);
            if (mine.Count > 0 && now >= _nextOrder) Order(now, mine);
        }

        if (now >= _nextKeepAlive)
        {
            _link.SendKeepAlive();
            _nextKeepAlive = now + KeepAliveEvery;
        }
    }

    /// <summary>
    /// Drive only squads this player controls and only after creation has ended.
    /// </summary>
    void Drive(BotBehaviour driver, WorldSnapshot snapshot, double now)
    {
        if (now < _nextInterest && !driver.Due(now, snapshot.Tick)) return;

        _nextInterest = now + InterestEvery;
        var controlled = OwnCharacters(snapshot, checkControl: true);
        if (controlled.Count > 0) driver.Step(_link, snapshot, controlled, now, !_confirmed.IsNone);
    }

    /// <summary>
    /// Confirm the default squad as the editor does. A seated character still in creation cannot participate in the simulation.
    /// </summary>
    void ConfirmCreation(WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        if (_confirmed == viewer.Starter) return;

        int town = Math.Abs(_index % Math.Max(1, viewer.SpawnTowns.Count));
        var finish = new Editing.FinishCreation { Tick = _link.Assembler!.Tick, SpawnTown = town };
        if (_link.SendCommand(finish)) _confirmed = viewer.Starter;
    }

    /// <summary>
    /// The characters of the squads the seat leads that the replica shows (those in the zones round the view).
    /// </summary>
    static List<CharacterSnapshot> OwnCharacters(WorldSnapshot snapshot, bool checkControl = false)
    {
        int seat = snapshot.Viewer.SeatId;
        bool owner = checkControl && snapshot.Players.Any(p => p.Seat == seat && p.Role == FactionRole.Owner);
        var members = snapshot.PlayerSquads.Where(squad => !checkControl || squad.ControlledBy(seat, owner))
            .SelectMany(squad => squad.Members)
            .ToHashSet();

        return snapshot.Characters.Where(c => members.Contains(c.Id)).ToList();
    }

    /// <summary>
    /// Notes the time since the last applied frame when it is the longest of the period.
    /// </summary>
    void NoteFrameGap()
    {
        long now = Stopwatch.GetTimestamp();
        long gap = _lastFrameAt == 0 ? 0 : now - _lastFrameAt;
        _lastFrameAt = now;
        if (gap > Volatile.Read(ref _worstGap)) Volatile.Write(ref _worstGap, gap);
    }

    /// <summary>
    /// Counts the events of a frame's segments.
    /// </summary>
    void CountEvents(WorldSnapshot snapshot, long tick, int epoch, IReadOnlyList<ReadOnlyMemory<byte>> events)
    {
        NoteFrameGap();
        foreach (var segment in events) EventsSeen += _decoder.Decode(segment).Count;
    }

    #endregion

    #region Messages

    /// <summary>
    /// Looks at the first of the bot's characters, when it is more than a zone's tenth from where the last view message looked.
    /// </summary>
    void SendInterest(double now, List<CharacterSnapshot> mine)
    {
        _nextInterest = now + InterestEvery;
        var view = mine[0].Position;
        if (_lastView is { } last && Vector3.DistanceSquared(last, view) < 400 * 400) return;

        _lastView = view;
        _link.SendInterest(view);
    }

    /// <summary>
    /// Selects the bot's characters and sends them to a random place near the first.
    /// </summary>
    void Order(double now, List<CharacterSnapshot> mine)
    {
        _nextOrder = now + _orderEvery * (0.5 + _random.NextDouble());
        long tick = _link.Assembler!.Tick;
        var ids = mine.Select(c => c.Id).ToList();

        _link.SendCommand(new SelectCommand(ids) { Tick = tick });
        var target = RandomTarget(_random, mine[0].Position, MinWalk, MaxWalk);
        if (_link.SendCommand(new MoveOrder(ids, target) { Tick = tick })) Orders++;
    }

    /// <summary>
    /// A place a distance between <paramref name="min"/> and <paramref name="max"/> from the start in a random direction.
    /// </summary>
    internal static Vector3 RandomTarget(Random random, Vector3 from, float min, float max)
    {
        var direction = new Vector2((float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1);
        direction = direction.LengthSquared() < 0.01f ? Vector2.UnitX : Vector2.Normalize(direction);

        float distance = min + (float)random.NextDouble() * (max - min);
        return new Vector3(from.X + direction.X * distance, from.Y, from.Z + direction.Y * distance);
    }

    #endregion
}
