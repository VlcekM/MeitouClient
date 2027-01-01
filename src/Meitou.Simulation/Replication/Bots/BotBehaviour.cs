using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Bots;

/// <summary>
/// A seeded player driving only the replica link. Decisions use the current snapshot and the worker's monotonic clock.
/// </summary>
internal sealed class BotBehaviour
{
    #region Schedule

    /// <summary>
    /// A role uses its own random sequence independent of other players' arrival times.
    /// </summary>
    readonly Random _random;

    /// <summary>
    /// Mean time between decisions, in seconds.
    /// </summary>
    readonly double _interval;

    /// <summary>
    /// Optional distance distribution from the workload.
    /// </summary>
    readonly double[]? _walkMix;

    /// <summary>
    /// Next decision in seconds, staggered after seeing our first playable replica.
    /// </summary>
    double? _next;

    /// <summary>
    /// The last tick acted on, so a stalled replica cannot issue repeat orders.
    /// </summary>
    long _lastTick = -1;

    /// <summary>
    /// Optional state for jobs, machines and trading.
    /// </summary>
    readonly BotEconomy? _economy;

    /// <summary>
    /// Optional state for combat and treatment.
    /// </summary>
    readonly BotCombat? _combat;

    /// <summary>
    /// Workload assigned to this player.
    /// </summary>
    internal string Role { get; }

    /// <summary>
    /// This player's aggregate counters.
    /// </summary>
    internal BotActivity Activity { get; } = new();

    /// <summary>
    /// Bound to the profile's slot, independent of how many earlier connections succeeded.
    /// </summary>
    internal BotBehaviour(BotProfile plan, int index, double orderEvery)
    {
        Role = plan.Roles[index];
        _random = new Random(unchecked(plan.Seed * 397 + index));
        _interval = Math.Max(0.5, orderEvery / plan.Pace.GetValueOrDefault(Role, 1));
        _walkMix = plan.WalkMix;

        if (Role is "manager" or "trader") _economy = new BotEconomy();
        if (Role == "warrior") _combat = new BotCombat();
    }

    /// <summary>
    /// Only issue decisions when time and replica progress both allow it. AFK players keep their view and connection without orders.
    /// </summary>
    internal bool Due(double now, long tick) => Role != "afk" && now >= _next && tick != _lastTick;

    /// <summary>
    /// Follow the last ordered character, then make one decision. Reporting takes the same lock only when reading this player's counters.
    /// </summary>
    internal void Step(ReplicaLink link, WorldSnapshot view, List<CharacterSnapshot> mine, double now, bool created)
    {
        lock (Activity.Gate)
        {
            _next ??= now + Math.Min(5, _interval) * _random.NextDouble();
            Observe(link, mine);
            if (Role == "afk") Activity.Started(created);
            if (!Due(now, view.Tick)) return;

            _lastTick = view.Tick;
            _next = now + _interval * (0.5 + _random.NextDouble());

            Decide(link, view, mine);
            if (Activity.Actions > 0) Activity.Started(created);
        }
    }

    /// <summary>
    /// Preserve ongoing work. When an active player has nothing it can do yet, establish a selection without cancelling its current job.
    /// </summary>
    void Decide(ReplicaLink link, WorldSnapshot view, List<CharacterSnapshot> mine)
    {
        if (_economy is not null || _combat is not null)
        {
            bool sent = Role switch
            {
                "manager" => _economy!.Manager(view, mine, link, _random),
                "trader" => _economy!.Trader(view, mine, link, _random),
                _ => _combat!.Warrior(view, mine, link, _random),
            };

            if (sent) Activity.Record(_economy?.LastAction ?? _combat!.LastAction, false);
            else if (_combat?.Busy == true || _economy?.Busy == true) Wait(link, view, mine[0]);
            else Move(link, view, mine, fallback: true);
            return;
        }

        if (Role == "casual" && Browse(link, view, mine)) return;
        if (Role == "explorer" && Travelling(mine)) return;

        Move(link, view, mine, fallback: false);
    }

    /// <summary>
    /// Record a genuine active selection on first use and otherwise leave the player alone.
    /// </summary>
    void Wait(ReplicaLink link, WorldSnapshot view, CharacterSnapshot character)
    {
        if (Activity.Actions != 0) Activity.Waits++;
        else Send(link, new SelectCommand([character.Id]) { Tick = view.Tick }, "select");
    }

    /// <summary>
    /// Send a single decision and record its local enqueue result.
    /// </summary>
    bool Send(ReplicaLink link, SimCommand command, string name, bool fallback = false)
    {
        if (!link.SendCommand(command))
        {
            Activity.Failed++;
            return false;
        }

        Activity.Record(name, fallback);
        return true;
    }

    #endregion

    #region Travel and inspection

    /// <summary>
    /// Which of the visible squads to activate next.
    /// </summary>
    int _squad;

    /// <summary>
    /// Next panel or walk for a casual player.
    /// </summary>
    int _panel;

    /// <summary>
    /// Character followed by the camera.
    /// </summary>
    CharacterId _focus = CharacterId.None;

    /// <summary>
    /// Last camera position sent.
    /// </summary>
    Vector3? _camera;

    /// <summary>
    /// Position before the most recent successful travel send.
    /// </summary>
    Vector3? _origin;

    /// <summary>
    /// Explorer's destination and previous distance to it, for continuing long trips while the character makes progress.
    /// </summary>
    (Vector3 Target, float Distance)? _trip;

    /// <summary>
    /// A displacement on a subsequent frame is evidence of motion even when the path later fails.
    /// </summary>
    void Observe(ReplicaLink link, List<CharacterSnapshot> mine)
    {
        var followed = mine.Find(c => c.Id == _focus);
        if (followed is not null && _origin is { } origin && Vector3.DistanceSquared(origin, followed.Position) >= 1)
        {
            Activity.ObservedMoved++;
            _origin = null;
        }

        var position = (followed ?? mine[0]).Position;
        if (_camera is { } last && (Role == "afk" || Vector3.DistanceSquared(last, position) < 40 * 40)) return;
        if (!link.SendInterest(position)) return;

        _camera = position;
        Activity.Interests++;
    }

    /// <summary>
    /// Update the hovered character and open inventory grids without dropping the client's event subscriptions.
    /// </summary>
    void Panel(ReplicaLink link, CharacterId pointed, bool inventory)
    {
        var message = BotClient.WantedInterest with { Pointed = pointed, AllSelectedGrids = inventory };
        if (link.SendSeatInterest(message)) Activity.Interests++;
        else Activity.Failed++;
    }

    /// <summary>
    /// Inspect a nearby NPC, open a character's inventory, close it and then take a walk.
    /// </summary>
    bool Browse(ReplicaLink link, WorldSnapshot view, List<CharacterSnapshot> mine)
    {
        var character = mine[_random.Next(mine.Count)];
        switch (_panel++ % 4)
        {
            case 0:
                var other = view.Characters.FirstOrDefault(c => !c.IsPlayer && Vector3.DistanceSquared(c.Position, character.Position) < 300 * 300);
                if (other is null) return false;

                Panel(link, other.Id, false);
                Send(link, new InspectCommand(other.Id) { Tick = view.Tick }, "inspect");
                break;
            case 1:
                Panel(link, character.Id, true);
                Send(link, new ShowInventoryCommand([character.Id]) { Tick = view.Tick }, "inventory");
                break;
            case 2:
                Panel(link, CharacterId.None, false);
                Send(link, new ShowInventoryCommand([]) { Tick = view.Tick }, "closeInventory");
                break;
            default:
                return false;
        }

        return true;
    }

    /// <summary>
    /// Let an explorer continue its journey until it arrives or stops making progress.
    /// </summary>
    bool Travelling(List<CharacterSnapshot> mine)
    {
        if (_trip is not { } trip || mine.Find(c => c.Id == _focus) is not { } character) return false;

        float distance = Vector3.Distance(character.Position, trip.Target);
        if (distance < 30 || distance >= trip.Distance - 1) return false;

        _trip = (trip.Target, distance);
        Activity.Waits++;
        return true;
    }

    /// <summary>
    /// Issue independent orders to successive squads. Other roles travel with just the first available group.
    /// </summary>
    void Move(ReplicaLink link, WorldSnapshot view, List<CharacterSnapshot> mine, bool fallback)
    {
        var squads = mine.Where(c => c.Conscious && !c.Down && !c.Imprisoned && !c.Asleep)
            .GroupBy(c => c.SquadId)
            .ToArray();
        if (squads.Length == 0)
        {
            Wait(link, view, mine[0]);
            return;
        }

        var squad = squads[Role == "squad" ? _squad++ % squads.Length : 0];
        if (Role == "squad" && !link.SendCommand(new ActiveSquadCommand(squad.Key) { Tick = view.Tick }))
            Activity.Failed++;

        var ids = squad.Select(c => c.Id).ToArray();
        if (!link.SendCommand(new SelectCommand(ids) { Tick = view.Tick })) Activity.Failed++;

        var lead = squad.First();
        var target = Target(lead.Position);
        if (!Send(link, new MoveOrder(ids, target) { Tick = view.Tick }, "move", fallback)) return;

        _focus = lead.Id;
        _origin = lead.Position;
        _trip = (target, Vector3.Distance(target, lead.Position));
    }

    /// <summary>
    /// Use role-specific distances unless a recorded distribution supplies the short, medium and long trip weights.
    /// </summary>
    Vector3 Target(Vector3 start)
    {
        var (min, max) = Role switch
        {
            "explorer" => (1500, 6500),
            "squad" => (200, 1500),
            "trader" => (250, 1000),
            _ => (30, 240),
        };

        if (_walkMix is { } mix)
        {
            double sample = _random.NextDouble() * mix.Sum();
            if (sample < mix[0]) (min, max) = (30, 250);
            else if (sample < mix[0] + mix[1]) (min, max) = (250, 1000);
            else (min, max) = (1000, 6500);
        }

        var target = BotClient.RandomTarget(_random, start, min, max);
        const int edge = WorldLayout.HalfWorldSize - 1;
        return new Vector3(Math.Clamp(target.X, -edge, edge), target.Y, Math.Clamp(target.Z, -edge, edge));
    }

    #endregion
}
