using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Player;
using Meitou.Simulation.Session;

namespace Meitou.Game.Host;

/// <summary>
/// The clock of a server with players connected (docs/replication.md "Replica session"). A seat asks for a speed or a pause with
/// <see cref="SetTimeScale"/>; in <see cref="PlayerMode.SharedCoop"/> the world runs at the slowest speed any present seat asks and is paused
/// while any present seat holds pause; in <see cref="PlayerMode.FreeClans"/> the voters must agree: the slowest speed among the present seats that
/// asked (one who asked nothing, or took the vote back, does not hold the others back), 1x while none asked, and paused while an admin holds pause
/// (the hub takes the pause out of anyone else's request, <c>CommandGate</c>). An admin's forced request (Shift+click, <see cref="SetTimeScale.Forced"/>):
/// in either mode the clock follows it over every vote. A seat that is away or still making its character asks for nothing, so a player who leaves
/// does not keep the world paused. With <c>--release-normal-speed on</c> (off by default), a seat's non-forced 1x vote is withdrawn after
/// 30 unpaused seconds (or <c>--release-normal-seconds</c>) while its faction is not in combat. With <c>--pause-when-empty</c> the clock stops
/// while no player is connected, in either mode. A speed the load leaves nothing of is stepped down (<see cref="LoadSpeedLimit"/>), an admin's
/// forced one too. An operator's clock (<see cref="Operator"/>) overrides all of it. Run once per loop frame, before the world's ticks.
/// </summary>
sealed class ServerClockPolicy(bool pauseWhenEmpty, bool releaseNormalSpeed = false,
    double normalSpeedTimeoutSeconds = ServerClockPolicy.NormalSpeedTimeoutSeconds)
{
    #region Policy

    /// <summary>
    /// Default unpaused real seconds a seat's non-forced 1x vote may stand while its faction is not in combat before it is withdrawn.
    /// </summary>
    public const double NormalSpeedTimeoutSeconds = 30;

    /// <summary>
    /// Least <c>--release-normal-seconds</c> takes.
    /// </summary>
    public const double MinNormalSpeedTimeoutSeconds = 1;

    /// <summary>
    /// Most <c>--release-normal-seconds</c> takes.
    /// </summary>
    public const double MaxNormalSpeedTimeoutSeconds = 3600;

    /// <summary>
    /// Longest single frame time counted towards the normal-speed timeout, so a save or load hitch does not eat the window.
    /// </summary>
    internal const double MaxTrackedFrameSeconds = 0.25;

    /// <summary>
    /// The 1x vote tracked for a seat and how many unpaused seconds its faction has been out of combat since it was set or last fought.
    /// </summary>
    readonly record struct IdleVote(PlayerSeat.ClockRequest Request, double Seconds);

    /// <summary>
    /// What the present seats asked for as a whole when the clock was last set (null: none asked), so only a change of it touches the clock.
    /// </summary>
    PlayerSeat.ClockRequest? _applied;

    /// <summary>
    /// The clock was stopped because no player is connected (<c>--pause-when-empty</c>).
    /// </summary>
    bool _emptyPaused;

    /// <summary>
    /// Out-of-combat time for each present seat holding a non-forced 1x vote, keyed by <see cref="PlayerSeat.Id"/>.
    /// </summary>
    readonly Dictionary<int, IdleVote> _normalVotes = [];

    /// <summary>
    /// Factions with normal votes, dropping each one as soon as one of its members needs combat protection.
    /// </summary>
    readonly HashSet<PlayerFaction> _idleFactions = [];

    /// <summary>
    /// Reusable list of tracked seat ids pruned when they no longer hold a non-forced 1x vote.
    /// </summary>
    readonly List<int> _staleSeats = [];

    /// <summary>
    /// The clock followed <see cref="Operator"/> at the last call, so letting go of it puts the speed back to 1x before the votes count again.
    /// </summary>
    bool _operatorHeld;

    /// <summary>
    /// Steps the speed the seats set down while the server's load leaves nothing of it.
    /// </summary>
    readonly LoadSpeedLimit _load = new();

    /// <summary>
    /// A server operator's clock (RCON <c>speed</c>, docs/dedicated-server.md "RCON"): followed over every vote, an admin's forced request, the
    /// empty server's pause and the load's limit until set back to null. Not saved.
    /// </summary>
    public PlayerSeat.ClockRequest? Operator { get; set; }

    /// <summary>
    /// Sets <paramref name="clock"/> from the present seats' requests in <paramref name="world"/> when they changed since the last call, first
    /// withdrawing any non-forced 1x vote whose faction has been out of combat for the configured unpaused seconds; then steps the speed down
    /// while a world tick of <paramref name="tickMs"/> (smoothed; 0: not measured) leaves nothing of it. Says on the clock what it follows instead
    /// of the requests (<see cref="SimulationClock.Hold"/>).
    /// </summary>
    public void Apply(World world, SimulationClock clock, double dt = 0, double tickMs = 0)
    {
        if (Operator is { } held)
        {
            // Forgotten so the empty server's pause applies again once the operator lets go.
            _emptyPaused = false;
            _operatorHeld = true;
            _load.Forget();
            Follow(held, clock);
            clock.Hold = ClockHold.Operator;
            return;
        }

        if (_operatorHeld) LetGo(clock);
        clock.Hold = ClockHold.None;

        if (PausedEmpty(world, clock)) return;

        if (releaseNormalSpeed) ReleaseIdleNormalVotes(world, clock, dt);

        var wanted = Forced(world.Players) ?? (world.Players.Mode == PlayerMode.FreeClans ? Agreed(world.Players) : Combined(world.Players));
        Follow(wanted, clock);

        _load.Apply(clock, tickMs, dt);
        if (_load.Holds) clock.Hold = ClockHold.Load;
    }

    #endregion

    #region Steps

    /// <summary>
    /// The operator let go of the clock: it runs at 1x until the votes (or the empty server's pause) set it again, so no seat inherits the
    /// operator's speed.
    /// </summary>
    void LetGo(SimulationClock clock)
    {
        _operatorHeld = false;
        _applied = null;
        _load.Forget();
        clock.SetSpeed(1);
    }

    /// <summary>
    /// Sets <paramref name="clock"/> to <paramref name="wanted"/> when it changed since the last call; null releases what was held.
    /// </summary>
    void Follow(PlayerSeat.ClockRequest? wanted, SimulationClock clock)
    {
        if (Equals(wanted, _applied)) return;

        var previous = _applied;
        _applied = wanted;
        _load.Forget();
        if (wanted is null) Release(previous, clock);
        else Set(wanted, clock);
    }

    /// <summary>
    /// With <c>--pause-when-empty</c>: stops the clock when the last player has left (a pause, so the paused interface step still seats a joiner) and
    /// starts it again when one is back, forgetting what was applied so the seats' requests are set anew. True while it is stopped so.
    /// </summary>
    bool PausedEmpty(World world, SimulationClock clock)
    {
        bool empty = pauseWhenEmpty && !world.Players.AnyPresent();
        if (empty == _emptyPaused) return empty;

        _emptyPaused = empty;
        _load.Forget();
        if (empty)
        {
            _normalVotes.Clear();
            clock.SetSpeed(0);
            return true;
        }

        _applied = null;
        clock.SetSpeed(clock.LastNonZeroSpeed);
        return false;
    }

    /// <summary>
    /// Withdraws any present seat's non-forced 1x vote once its faction has spent the configured unpaused seconds out of combat; resets a
    /// seat's timer whenever it asks anew or its faction fights.
    /// </summary>
    void ReleaseIdleNormalVotes(World world, SimulationClock clock, double dt)
    {
        if (!CollectVoters(world.Players))
        {
            _normalVotes.Clear();
            return;
        }

        double step = clock.IsPaused || dt <= 0 ? 0 : Math.Min(dt, MaxTrackedFrameSeconds);
        ExcludeFightingFactions(world);
        PruneNormalVotes(world.Players);

        foreach (var (seat, request) in world.Players.ClockRequests())
        {
            if (!IsNormalVote(request)) continue;

            if (!_idleFactions.Contains(seat.Faction))
            {
                _normalVotes[seat.Id] = new(request, 0);
                continue;
            }

            double elapsed = _normalVotes.TryGetValue(seat.Id, out var tracked) && ReferenceEquals(tracked.Request, request)
                ? tracked.Seconds + step
                : 0;

            if (elapsed >= normalSpeedTimeoutSeconds)
            {
                seat.TimeRequest = null;
                _normalVotes.Remove(seat.Id);
            }
            else
            {
                _normalVotes[seat.Id] = new(request, elapsed);
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="request"/> is a plain, unpaused 1x speed vote eligible for automatic withdrawal.
    /// </summary>
    static bool IsNormalVote(PlayerSeat.ClockRequest request) => !request.Paused && !request.Forced && request.Speed == 1;

    /// <summary>
    /// Whether any present seat currently holds a vote that <see cref="IsNormalVote"/> matches.
    /// </summary>
    bool CollectVoters(PlayerRoster players)
    {
        _idleFactions.Clear();
        foreach (var (seat, request) in players.ClockRequests())
        {
            if (IsNormalVote(request)) _idleFactions.Add(seat.Faction);
        }

        return _idleFactions.Count != 0;
    }

    /// <summary>
    /// Only a faction with a normal vote needs a live check for combat or an immediate melee threat.
    /// </summary>
    void ExcludeFightingFactions(World world)
    {
        var table = world.Characters;
        var factions = table.FactionColumn;
        var player = table.ColumnOf(ColdColumn.Player);
        var combat = world.SystemOf<CombatSystem>();
        var players = world.Players;

        // A player without a mapped faction belongs to the first side. NPCs with a mapped faction count too.
        bool fallback = _idleFactions.Contains(players.Factions[0]);
        int first = int.MaxValue;
        int last = int.MinValue;
        foreach (var voter in _idleFactions)
        {
            first = Math.Min(first, voter.Index);
            last = Math.Max(last, voter.Index);
        }

        for (int s = 0; s < factions.Length; s++)
        {
            int index = factions[s];
            if ((index < first || index > last) && !(fallback && player[s] != 0)) continue;
            if (players.OfCharacter(index, player[s] != 0) is not { } faction || !_idleFactions.Contains(faction))
                continue;
            if (!table.Next[s].Alive || table.Cold(s) is not { DiedTick: < 0, Medical: not { Dead: true } } cold)
                continue;

            var id = table.IdOf(s);
            if (!CharacterFacts.InCombat(world, combat, id, s, cold) && (combat is null || !combat.ImmediateThreat(world, s)))
                continue;

            _idleFactions.Remove(faction);
            if (_idleFactions.Count == 0) break;
        }
    }

    /// <summary>
    /// Drops seats from <see cref="_normalVotes"/> that are no longer present with a non-forced 1x vote.
    /// </summary>
    void PruneNormalVotes(PlayerRoster players)
    {
        if (_normalVotes.Count == 0) return;

        _staleSeats.Clear();
        foreach (int id in _normalVotes.Keys)
        {
            if (players.Seat(id) is not { Away: false } seat
                || OfflineProtection.Held(seat)
                || seat.TimeRequest is not { } request
                || !IsNormalVote(request))
            {
                _staleSeats.Add(id);
            }
        }

        foreach (int id in _staleSeats) _normalVotes.Remove(id);
    }

    /// <summary>
    /// The first present admin's forced request (<see cref="PlayerSeat.ClockRequest.Forced"/>), which the clock follows over every vote; null when
    /// no admin forces it.
    /// </summary>
    static PlayerSeat.ClockRequest? Forced(PlayerRoster players)
    {
        foreach (var (_, request) in players.ClockRequests())
        {
            if (request.Forced) return request;
        }

        return null;
    }

    /// <summary>
    /// The slowest speed and whether any present seat holds pause, among the seats that asked; null when none has.
    /// </summary>
    static PlayerSeat.ClockRequest? Combined(PlayerRoster players)
    {
        PlayerSeat.ClockRequest? combined = null;
        foreach (var (_, request) in players.ClockRequests())
        {
            combined = combined is null
                ? request
                : new PlayerSeat.ClockRequest(combined.Paused || request.Paused, Math.Min(combined.Speed, request.Speed));
        }

        return combined;
    }

    /// <summary>
    /// What the voters agree on (<see cref="PlayerMode.FreeClans"/>): the slowest speed among the present seats that asked, paused while any of them
    /// holds pause (only an admin's request keeps one); 1x while none asked.
    /// </summary>
    static PlayerSeat.ClockRequest Agreed(PlayerRoster players) => Combined(players) ?? new(false, 1);

    /// <summary>
    /// Runs the clock at the requested speed, or pauses it (the speed kept for the resume).
    /// </summary>
    static void Set(PlayerSeat.ClockRequest wanted, SimulationClock clock)
    {
        clock.SetSpeed(wanted.Speed);
        if (wanted.Paused) clock.SetSpeed(0);
    }

    /// <summary>
    /// Nobody asks any more: a pause the seats held ends; a speed they chose stays.
    /// </summary>
    static void Release(PlayerSeat.ClockRequest? previous, SimulationClock clock)
    {
        if (previous is { Paused: true }) clock.SetSpeed(clock.LastNonZeroSpeed);
    }

    #endregion
}
