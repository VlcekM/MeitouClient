using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Gates (docs/game/locks.md "Gates"): the gate codes (<see cref="IGateRegions"/>) and the states between them, which
/// DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS reads, and the NPC attackers that bash a locked gate between them and their target
/// (<see cref="GatePlan"/>). Without gate codes (headless, before the first labelling) nothing is blocked.
/// </summary>
public sealed partial class LockSystem
{
    /// <summary>
    /// The gate codes now (null: none yet, every destination counts as reachable).
    /// </summary>
    public IGateRegions? Regions { get; private set; }

    /// <summary>
    /// Unique across worlds: workers can outlive a world and must not keep its navigation meshes alive.
    /// </summary>
    static long s_lastGatePass;

    /// <summary>
    /// The immutable labelling installed by the last <see cref="GateInputs"/>.
    /// </summary>
    long _gatePass;

    /// <summary>
    /// One exact position, including height, and its <see cref="AssaultGoals.CodeOrNear"/> result (including unknown).
    /// </summary>
    readonly record struct AttackerCode(long Pass, Vector3 Position, int Code);

    /// <summary>
    /// Entries per worker. Keep a power of two so the low hash bits select a slot.
    /// </summary>
    const int AttackerCodeCount = 1024;

    /// <summary>
    /// Bounded direct-mapped storage. A collision costs a lookup, never a change of region.
    /// </summary>
    [InlineArray(AttackerCodeCount)]
    struct AttackerCodes
    {
        /// <summary>
        /// The first position in the inline array.
        /// </summary>
        AttackerCode _first;
    }

    /// <summary>
    /// Repeated fight checks can sample the same attacker's position up to seventeen times per call near a cutout.
    /// </summary>
    [ThreadStatic]
    static AttackerCodes s_attackerCodes;

    /// <summary>
    /// The gate states of the codes' pairs, rebuilt once a check (<see cref="BashCheckTicks"/>) from the gates' doors; null when not yet asked this
    /// check.
    /// </summary>
    Dictionary<int, List<(int To, int State, GateLink Gate)>>? _gateGraph;

    /// <summary>
    /// The codes the last passes gave each gate, by building: its first door's (<c>+0x378</c>) and the building's own (Building slot 35 / RootObject
    /// <c>+0xA0</c>). Kept here as well as on the door fixture, so a gate whose site registers after the labelling still holds them.
    /// </summary>
    readonly Dictionary<string, (int Door, int Building)> _gateCodes = new(StringComparer.Ordinal);

    /// <summary>
    /// Takes the host's gate regions and applies them as <c>FUN_1402f03e0</c> does: each listed gate's first door gets the first code, the building
    /// the second; the gate graph is built again.
    /// </summary>
    void GateInputs(World world, GateRegionsCommand command)
    {
        Regions = command.Regions;
        _gatePass = Interlocked.Increment(ref s_lastGatePass);
        if (_gatePass <= 0) Environment.FailFast("Gate pass exhausted");

        _gateGraph = null;
        foreach (var gate in command.Regions.Gates)
        {
            if (gate.Codes.Length == 0) continue;

            if (FirstDoor(world, gate.Building) is { } door) door.GateCode = gate.Codes[0];
            _gateCodes[gate.Building] = (gate.Codes[0], gate.Codes[^1]);
        }
    }

    /// <summary>
    /// Gives a gate building's first door the first code the last labelling gave it, for a site registered after that labelling (its restore sets
    /// -1 first); a building no labelling listed keeps what it has.
    /// </summary>
    internal void ApplyGateCode(World world, string building)
    {
        if (_gateCodes.TryGetValue(building, out var codes) && FirstDoor(world, building) is { } door) door.GateCode = codes.Door;
    }

    /// <summary>
    /// The codes Town slot 96 compares for a gate: its first door's and the building's own, from the last pass that listed it; else the door
    /// fixture's own code (0 new, -1 restored) and the building's -1.
    /// </summary>
    public (int Door, int Building) GateCodes(string building, Fixture door) =>
        _gateCodes.TryGetValue(building, out var codes) ? codes : (door.GateCode, -1);

    /// <summary>
    /// A gate's state as the gate-code pass records it (docs/game/pathfinding.md "Gate codes", <b>Observed</b>): 1 when a door is broken, open or
    /// opening, 2 when one is closed but not locked, 3 when all are locked. A gate without door fixtures (a town not spawned) counts as open (engine
    /// choice).
    /// </summary>
    public static int GateState(FixtureRegistry fixtures, string building)
    {
        int state = 0;
        foreach (var f in fixtures.OfBuilding(building))
        {
            if (f.Kind != FixtureKind.Door) continue;
            int s = f.OpenForEntry ? 1
                : f.Lock is { EffectivelyLocked: true } ? 3
                : 2;
            state = state == 0 ? s : Math.Min(state, s);
        }

        return state == 0 ? 1 : state;
    }

    /// <summary>
    /// The lock the gate graph is built under.
    /// </summary>
    readonly object _gateGraphLock = new();

    /// <summary>
    /// The gate graph: each gate region's links to the others, with the state of the gates between. Built on first use; the combat step asks from its
    /// workers (CombatSystem.ImmediateThreat), so the graph is built under a lock and published whole.
    /// </summary>
    Dictionary<int, List<(int To, int State, GateLink Gate)>> GateGraph(World world)
    {
        if (Volatile.Read(ref _gateGraph) is { } built) return built;
        lock (_gateGraphLock)
        {
            if (_gateGraph is { } raced) return raced;
            var graph = new Dictionary<int, List<(int To, int State, GateLink Gate)>>();
            if (Regions is not null)
            {
                foreach (var gate in Regions.Gates)
                    AddGateEdges(graph, gate, GateState(world.Fixtures, gate.Building));
            }

            Volatile.Write(ref _gateGraph, graph);
            return graph;
        }
    }

    /// <summary>
    /// Adds a gate to the graph between its two codes (<c>FUN_1402eebb0</c> keys a gate by the pair of its codes); a gate whose codes are equal
    /// joins nothing.
    /// </summary>
    static void AddGateEdges(Dictionary<int, List<(int To, int State, GateLink Gate)>> graph, GateLink gate, int state)
    {
        foreach (int from in gate.Codes)
        {
            foreach (int to in gate.Codes)
            {
                if (from == to) continue;
                if (!graph.TryGetValue(from, out var list)) graph[from] = list = [];

                list.Add((to, state, gate));
            }
        }
    }

    /// <summary>
    /// Whether the walker encounters a barred gate and has no other way to the open world. Unlike the NPC route score, permission to pass
    /// depends on the walker at each gate, including gates beyond the first courtyard.
    /// </summary>
    internal bool ExitBlocked(World world, int from, Func<Fixture, bool> barred)
    {
        var graph = GateGraph(world);
        var seen = new HashSet<int> { from };
        var pending = new Queue<int>();
        pending.Enqueue(from);
        bool blocked = false;

        while (pending.TryDequeue(out int code))
        {
            if (!graph.TryGetValue(code, out var edges)) continue;

            foreach (var (next, _, gate) in edges)
            {
                if (next < 0 || seen.Contains(next)) continue;
                if (FirstDoor(world, gate.Building) is { } door && barred(door))
                {
                    blocked = true;
                    continue;
                }

                if (next == 0) return false;

                seen.Add(next);
                pending.Enqueue(next);
            }
        }

        return blocked;
    }

    /// <summary>
    /// The state between two codes (<c>FUN_1402eb070</c>): 0 the same code, -1 when either is unknown, else the route through the gates whose worst
    /// gate is best (<b>Observed</b>; several gates between one pair keep the lowest state, <b>Verified</b> <c>FUN_1402eebb0</c>). Two codes no gates
    /// join count as locked (3; what the original answers is <b>Unknown</b>). <paramref name="first"/> is the first gate on the route that is not
    /// open (<c>FUN_1402ebdd0</c>, <b>Verified</b> by decompile: it passes over the codes the walker reaches through open gates and takes the gate
    /// beyond them, so raiders behind an open outer gate go for the shut inner one, #2059); on an open route the gate it leaves
    /// <paramref name="from"/> by. Among the equally good gates leaving <paramref name="from"/>, the one nearest <paramref name="near"/>.
    /// </summary>
    public int RouteState(World world, int from, int to, Vector2 near, out GateLink? first)
    {
        first = null;
        if (from == to) return 0;
        if (from < 0 || to < 0) return -1;
        var graph = GateGraph(world);
        if (!graph.TryGetValue(from, out var start)) return 3;

        var best = SeedRoutes(world, start, near, out var open);
        return SearchRoutes(graph, best, open, from, to, out first);
    }

    /// <summary>
    /// A code reached by <see cref="RouteState"/>'s search: the worst gate state on the best route to it, the gate that route leaves the walker's
    /// code by, and its first gate that is not open (null while every gate so far is).
    /// </summary>
    readonly record struct RouteStep(int State, GateLink Leave, GateLink? Shut);

    /// <summary>
    /// The codes one gate from the walker's, each by its best gate (the lowest state, then the one nearer <paramref name="near"/>), queued.
    /// </summary>
    static Dictionary<int, RouteStep> SeedRoutes(World world, List<(int To, int State, GateLink Gate)> start, Vector2 near,
        out PriorityQueue<int, int> open)
    {
        var best = new Dictionary<int, RouteStep>();
        open = new PriorityQueue<int, int>();
        foreach (var (next, state, gate) in start)
        {
            if (best.TryGetValue(next, out var known) && (known.State < state || known.State == state && Nearer(world, known.Leave, gate, near)))
                continue;

            best[next] = new RouteStep(state, gate, state == 1 ? null : gate);
            open.Enqueue(next, state);
        }

        return best;
    }

    /// <summary>
    /// The widest-path search from the seeded codes to <paramref name="to"/>: a code's value is the worst gate on the best route to it. Returns that
    /// value (3 when no route reaches it) and the route's first gate that is not open, else the gate it leaves by.
    /// </summary>
    static int SearchRoutes(Dictionary<int, List<(int To, int State, GateLink Gate)>> graph, Dictionary<int, RouteStep> best,
        PriorityQueue<int, int> open, int from, int to, out GateLink? first)
    {
        first = null;
        var done = new HashSet<int> { from };

        // States only grow along a route, so a code's first dequeue is its best.
        while (open.TryDequeue(out int code, out _))
        {
            if (!done.Add(code)) continue;
            var step = best[code];
            if (code == to)
            {
                first = step.Shut ?? step.Leave;
                return step.State;
            }

            if (!graph.TryGetValue(code, out var edges)) continue;
            foreach (var (next, state, gate) in edges)
            {
                int s = Math.Max(step.State, state);
                if (done.Contains(next) || best.TryGetValue(next, out var known) && known.State <= s) continue;

                var shut = step.Shut ?? (state == 1 ? null : gate);
                best[next] = new RouteStep(s, step.Leave, shut);
                open.Enqueue(next, s);
            }
        }

        return 3;
    }

    /// <summary>
    /// True when <paramref name="known"/>'s door is nearer <paramref name="near"/> than <paramref name="other"/>'s (or the other has none).
    /// </summary>
    static bool Nearer(World world, GateLink known, GateLink other, Vector2 near)
            => GateDistance(world, known, near) <= GateDistance(world, other, near);

    /// <summary>
    /// The distance from <paramref name="near"/> to the gate's main door leaf (infinity without one).
    /// </summary>
    static float GateDistance(World world, GateLink gate, Vector2 near) =>
        MainGateDoor(world, gate.Building) is { } d ? Vector2.Distance(near, Flat(d.Spot.Centre)) : float.MaxValue;

    /// <summary>
    /// DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS (90; <c>FUN_140597160</c>, <b>Verified</b>): the walker's code is the destination's, or either is
    /// unknown, or the route between them is open (state 1). Engine reading: the codes are those of the positions (the original keeps each object's
    /// on the object, updated by the pass).
    /// </summary>
    public bool NotBlocked(World world, Vector3 from, Vector3 to)
    {
        if (Regions is null) return true;
        int a = Regions.CodeAt(from), b = Regions.CodeAt(to);
        return a == b || a < 0 || b < 0 || RouteState(world, a, b, Flat(from), out _) == 1;
    }

    /// <summary>
    /// Whether the route from <paramref name="from"/> to <paramref name="to"/> is locked (state 3: a locked gate, or walls no gate opens): an NPC's
    /// melee row 4 gets there only through its 90 provider, the gate bash or the wall smash (<see cref="GatePlan"/>), never by walking.
    /// </summary>
    public bool LockedBetween(World world, Vector3 from, Vector3 to)
    {
        if (Regions is null) return false;
        int a = Regions.CodeAt(from), b = Regions.CodeAt(to);
        return a != b && a >= 0 && b >= 0 && RouteState(world, a, b, Flat(from), out _) == 3;
    }

    /// <summary>
    /// The door of the shut gate an NPC's walk has to go through: every walk row's list B has 90, whose provider 122 Open gate finds the first gate
    /// on the route that is not open and needs it unlocked (!54), which 78 Unlocking door gives at a gate of its own (70 <c>isObjectMine</c>;
    /// <b>Verified</b>, row table). Null when its walk did find a path, for a patroller (<see cref="Patrols"/>), at a locked gate of another
    /// faction that does not let it through (<see cref="Admits"/>; bashing one is the fights' and the raids'), while someone already works the gate, or while its owner is frozen offline. A goal up on
    /// the walls counts as inside its town (<see cref="AssaultGoals.TownCodeAt"/>), as the fights take a gunner there.
    /// </summary>
    Fixture? GateOnTheWay(World world, int s)
    {
        if (Regions is null || FreeWalker(world, s) is not { PathFailed: true, IsPlayer: false } c) return null;

        ref var n = ref world.Characters.Next[s];
        bool onFloor = c.GoalHeightAt == n.Goal && !float.IsNaN(c.GoalHeight);
        var to = new Vector3(n.Goal.X, onFloor ? c.GoalHeight : n.Position.Y, n.Goal.Y);
        int a = AssaultGoals.CodeOrNear(Regions, n.Position), b = Regions.CodeAt(to);
        if (b < 0) b = AssaultGoals.TownCodeAt(world, Regions, to);
        if (RouteState(world, a, b, Flat(n.Position), out var gate) is not (2 or 3) || gate is not { } shut) return null;
        if (MainGateDoor(world, shut.Building) is not { } main || Targeted(shut.Building) || Worked(world, main.Door)) return null;
        if (world.Offline.Frozen(main.Door.Owner)) return null;

        bool locked = main.Door.Lock is { EffectivelyLocked: true };
        return locked && !Admits(WayThrough(world, s, shut.Building, main.Door)) ? null : main.Door;
    }

    /// <summary>
    /// The door of the shut house of its own that a character walks into, the player's too, or onto (a post on its roof is in the house too, as the
    /// original's location has it): 59 DESTINATION_IS_ACCESSIBLE in every walk row's list B puts 78 Unlocking door ahead of the walk, so the original
    /// goes to the house's door first, wherever it comes from (<b>Verified</b>, docs/game/locks.md "Locked doors on the way"). A path into a shut
    /// house ends at the reachable point nearest the goal, which need not be at its door (for a bed upstairs, the town wall beside it), or is not
    /// found at all. Null in the house or on its roof already (<see cref="ShutIn"/>), at a door not its own (one that would break in does so where
    /// its path ends at the door, <see cref="AtLockedDoor"/>), shut in another house without a way out (<see cref="CanLeave"/>), while a round works
    /// the house, while its owner is frozen offline, or behind a shut gate, which comes first (90, <see cref="NotBlocked"/>, in the same list B;
    /// <see cref="GateOnTheWay"/>). <paramref name="asks"/>: it asks for its path now, whatever task walks it (a job's own walk).
    /// A house that lets it through counts as its own (<see cref="Admits"/>).
    /// </summary>
    Fixture? HouseOnTheWay(World world, int s, bool asks = false)
    {
        ref var n = ref world.Characters.Next[s];
        if (FreeWalker(world, s, asks) is not { } c || !c.PathFailed && (n.Flags & (ushort)MoveFlags.AnyPath) == 0) return null;

        bool onFloor = c.GoalHeightAt == n.Goal && !float.IsNaN(c.GoalHeight);
        float y = onFloor ? c.GoalHeight : world.Walkability.GroundHeight(n.Goal.X, n.Goal.Y, n.Position.Y);
        if (DestinationAccess.BuildingAt(world, new Vector3(n.Goal.X, y, n.Goal.Y)) is not { } building) return null;
        if (building == world.Sight.LocationBuildingOf(s) || !world.Fixtures.IsShut(building) || Targeted(building)) return null;
        if (!CanLeave(world, s, n.Goal)) return null;
        if (MainDoor(world, building) is not { IsGate: false } door || world.Offline.Frozen(door.Owner)) return null;
        if (!Admits(WayThrough(world, s, building, door)) || world.Fixtures.DoorSpotOf(door) is not { } spot) return null;

        var at = StandSpot(door, spot);
        return NotBlocked(world, n.Position, new Vector3(at.X, spot.Foot, at.Y)) ? door : null;
    }

    /// <summary>
    /// The character in slot <paramref name="s"/> when it walks and could work a door on its way: not a patroller (<see cref="Patrols"/>), not in a
    /// fight, no round's worker, and of a kind that opens doors. Null for anyone else. <paramref name="anyTask"/>: any walk with an aim
    /// (not a fight's, nor a wanderer's, whose goal is a random point), not a move alone.
    /// </summary>
    CharacterCold? FreeWalker(World world, int s, bool anyTask = false)
    {
        byte task = world.Characters.Next[s].Task;
        if (task != (byte)CharacterTask.GoTo && (!anyTask || task is (byte)CharacterTask.Attack or (byte)CharacterTask.Wander)) return null;
        if (world.Characters.Cold(s) is not { InCombat: false } c || Patrols(c)) return null;

        return Busy(world.Characters.IdOf(s)) || !TaskStart.Eligible(world, c, TaskType.OpenDoor) ? null : c;
    }

    /// <summary>
    /// Whether an attacker in <paramref name="s"/> reaches target <paramref name="t"/> only by bashing a gate or wall: locked route (state 3),
    /// closed unlocked gate for a bandit-level attacker (state 2, aggression above 1), or a turret gunner on a wall behind closed fortifications
    /// after the walk failed.
    /// </summary>
    internal bool BlockedForFight(World world, int s, int t, CharacterCold c)
    {
        var next = world.Characters.Next;
        return BlockedForFight(world, next[s].Position, t, next[t].Position, c);
    }

    /// <summary>
    /// <see cref="BlockedForFight(World, int, int, CharacterCold)"/> for an attacker at <paramref name="from"/> and its target <paramref name="t"/>
    /// at <paramref name="to"/> (the AI's think passes the last tick's positions).
    /// </summary>
    internal bool BlockedForFight(World world, Vector3 from, int t, Vector3 to, CharacterCold c)
    {
        if (!ResolveFightRegions(world, from, t, to, c, out int a, out int b)) return false;

        int state = RouteState(world, a, b, Flat(from), out var gate);
        if (state == 3) return true;
        if (state != 2 || gate is not { } g || MainGateDoor(world, g.Building) is not { } main) return false;

        return DoorPlan.AggressiveTowards(world, Combat, c, g.Building, main.Door.Position) > 1;
    }

    /// <summary>
    /// Resolves the gate regions of an attacker at <paramref name="from"/> and its target <paramref name="t"/> at <paramref name="to"/> for combat
    /// bashing, including turret gunners on walls behind closed fortifications when the attacker's path has failed.
    /// </summary>
    bool ResolveFightRegions(World world, Vector3 from, int t, Vector3 to, CharacterCold c, out int a, out int b)
    {
        (a, b) = (-1, -1);
        if (Regions is null) return false;

        // Only the attacker's region belongs to the immutable pass. Recheck the route, doors and turret fallback on every call.
        ref var entry = ref s_attackerCodes[from.GetHashCode() & (AttackerCodeCount - 1)];
        if (entry.Pass != _gatePass || entry.Position != from)
            entry = new AttackerCode(_gatePass, from, AssaultGoals.CodeOrNear(Regions, from));

        a = entry.Code;
        b = Regions.CodeAt(to);
        if ((a == b || b < 0) && c.WalkEnd == Movement.WalkEnd.Failed && world.Characters.Cold(t) is { Gunning: not null })
            b = AssaultGoals.TownCodeAt(world, Regions, to);

        return a >= 0 && b >= 0 && a != b;
    }

    /// <summary>
    /// Whether a character at <paramref name="at"/> is shut in: it stands inside town walls (gate code above 0) and the state from its code to the
    /// open world (code 0) is locked (<c>FUN_1402eb070</c> = 3, <b>Verified</b>: <c>FUN_1405a34e0</c> and <c>FUN_1405a3710</c> give no desire then;
    /// the stand-in for the location test <c>FUN_1405a2710</c>'s gate half).
    /// </summary>
    public bool WallsLocked(World world, Vector3 at)
    {
        if (Regions is null) return false;
        int code = Regions.CodeAt(at);
        return code > 0 && RouteState(world, code, 0, Flat(at), out _) == 3;
    }

    /// <summary>
    /// Whether a building of the record joins its town's gate set and stays in Town slots 96 / 97's scans: <c>is gateway</c> adds it when it is
    /// made (Building slot 138 <c>FUN_140551b20</c>, run from the constructor) and <c>is wall gate</c> makes it a GatewayBuilding (the factory
    /// <c>FUN_14057cc70</c>), the class the scans keep (Building slot 123), <b>Verified</b> (docs/game/dialogue.md, DC 49 / 58).
    /// </summary>
    public static bool InGateSet(GameRecord record) => record.GetBool("is gateway") && record.GetBool("is wall gate");

    /// <summary>
    /// Whether the placed town's walls are locked up (Town slot 96, <see cref="GatesLockedUp"/>) over its buildings.
    /// </summary>
    public static bool TownLockedUp(World world, TownSite site) => GatesLockedUp(world, site.Buildings.Select(b => b.Key));

    /// <summary>
    /// Whether the player town of the number <paramref name="town"/> has its walls locked up (Town slot 96, <see cref="GatesLockedUp"/>): an outpost
    /// is a town like any other, over its buildings.
    /// </summary>
    internal static bool PlayerTownLockedUp(World world, int town) =>
        GatesLockedUp(world, world.Buildings.All.Where(s => s.Town == town).Select(s => s.Id));

    /// <summary>
    /// Town slot 96 (<c>FUN_140929820</c>, <b>Verified</b>), shared by DC 58 and the campaign assault's breach test: over the town's buildings in
    /// the gate set (<see cref="InGateSet"/>) that have a first door (Building slot 124; a ruin has none) whose gate splits two gate codes
    /// (<see cref="SplitsCodes"/>), true when there is at least one and none of those first doors is open (state 1); closed, opening and closing
    /// count as locked, and nothing else (a broken door, the lock) is read.
    /// </summary>
    public static bool GatesLockedUp(World world, IEnumerable<string> buildings)
    {
        var locks = world.SystemOf<LockSystem>();
        bool any = false;
        foreach (string building in buildings)
        {
            if (FirstDoor(world, building) is not { InGateSet: true } door || !SplitsCodes(locks, building, door)) continue;
            if (door.Motion == DoorMotion.Open) return false;

            any = true;
        }

        return any;
    }

    /// <summary>
    /// A building's first door (door index 0, Building slot 124), or null.
    /// </summary>
    internal static Fixture? FirstDoor(World world, string building)
    {
        // By index: a gate guard asks every tick, and a foreach over the read-only list would allocate an enumerator.
        var fixtures = world.Fixtures.OfBuilding(building);
        for (int i = 0; i < fixtures.Count; i++)
            if (fixtures[i] is { Kind: FixtureKind.Door, DoorIndex: 0 } door) return door;

        return null;
    }

    /// <summary>
    /// <c>FUN_140547930</c>: the first door's gate code (<c>+0x378</c>, read as a word) differs from the gate building's own code (slot 35). After a
    /// pass these are the gate's first and second codes; before one the door holds 0 (new) or 0xffff (restored from a state, -1 as a word) and the
    /// building -1 (Meitou's lock system knows no navmesh face before the first labelling, so the building's door point finds none).
    /// </summary>
    static bool SplitsCodes(LockSystem? locks, string building, Fixture door)
    {
        var (doorCode, buildingCode) = locks?.GateCodes(building, door) ?? (door.GateCode, -1);
        return (uint)(doorCode & 0xffff) != (uint)buildingCode;
    }

    /// <summary>
    /// A gate's main door (lowest door index with a known leaf) and its leaf.
    /// </summary>
    internal static (Fixture Door, DoorSpot Spot)? MainGateDoor(World world, string building)
    {
        (Fixture, DoorSpot)? main = null;
        foreach (var f in world.Fixtures.OfBuilding(building))
        {
            if (f.Kind == FixtureKind.Door && world.Fixtures.DoorSpotOf(f) is { } spot && (main is null || f.DoorIndex < main.Value.Item1.DoorIndex))
                main = (f, spot);
        }

        return main;
    }

    /// <summary>
    /// Gives the free NPC attackers whose target is in another region behind a route that is not open the first gate on that route that is not
    /// open to bash, when the planner says so (<see cref="GatePlan"/>), or to unlock when it is their own faction's (<see cref="UnlocksOwn"/>);
    /// false when it gave none (the house doors are looked at then).
    /// </summary>
    bool FindGateBasher(World world, int s, int t, CharacterCold c)
    {
        var next = world.Characters.Next;
        if (!ResolveFightRegions(world, next[s].Position, t, next[t].Position, c, out int a, out int b)) return false;
        int state = RouteState(world, a, b, Flat(next[s].Position), out var gate);
        if (state == 1) return false;

        // No gate leads there: 270 falls back to a wall of the attacker's region (FUN_1405a3f60), planned through 272 Smashing.
        if (gate is null) return FindWallBasher(world, s, t, c, a);
        if (gate is not { } g || MainGateDoor(world, g.Building) is not { } main) return false;
        if (world.Offline.StructureProtected(main.Door.Owner, c)) return false;
        if (state == 2 && !c.BashErrand && DoorPlan.AggressiveTowards(world, Combat, c, g.Building, main.Door.Position) <= 1) return false;

        // Its own faction's locked gate is unlocked at the leaf, not bashed (see UnlocksOwn).
        if (!UnlocksOwn(main.Door, c, world.Characters.Cold(t)) && !ThreadGatePlan().PlansBash(world, Combat, this, s, t, g.Building, main.Door, main.Spot))
            return false;
        c.Bashing = main.Door.Id;
        c.BashTime = 0;
        return true;
    }

    /// <summary>
    /// Thread-local planner view of an attacker whose target is behind a gate, safe for concurrent server look rounds.
    /// </summary>
    [ThreadStatic]
    static GatePlan? s_gatePlan;

    /// <summary>
    /// Returns this thread's reusable <see cref="GatePlan"/>.
    /// </summary>
    static GatePlan ThreadGatePlan() => s_gatePlan ??= new GatePlan();

    /// <summary>
    /// How a ransacker (goal 216) at <paramref name="from"/> gets past the gates between it and a building at <paramref name="to"/>, by the planner
    /// (<see cref="GatePlan.PlansEntry"/>): a walk when no gate is closed on the route (or the codes are unknown), the gate's door to bash (row 123 /
    /// 290), or none when the plan finds no way (a locked gate it does not want to bash, or no gate on the route).
    /// </summary>
    internal (DoorPlan.Entry Entry, string? Door) GateEntry(World world, int s, Vector3 from, Vector3 to)
    {
        if (Regions is null) return (DoorPlan.Entry.Walk, null);
        int a = Regions.CodeAt(from), b = Regions.CodeAt(to);
        if (a == b || a < 0 || b < 0 || RouteState(world, a, b, Flat(from), out var gate) == 1)
            return (DoorPlan.Entry.Walk, null);

        if (gate is not { } g || MainGateDoor(world, g.Building) is not { } main) return (DoorPlan.Entry.Blocked, null);
        if (world.Characters.Cold(s) is { } actor && world.Offline.StructureProtected(main.Door.Owner, actor))
            return (DoorPlan.Entry.Blocked, null);
        var entry = ThreadGatePlan().PlansEntry(world, Combat, this, s, to, g.Building, main.Door, main.Spot);
        return (entry, entry == DoorPlan.Entry.Bash ? main.Door.Id : null);
    }

    /// <summary>
    /// How many members of <paramref name="squad"/> but the one in slot <paramref name="self"/> work on the door or wall <paramref name="doorId"/>
    /// (<c>howManyGuysWorkingOnThisSubTarget</c> <c>FUN_1402690e0</c>, the squad's count of the sub-target).
    /// </summary>
    internal static int MatesBashing(World world, Squad squad, string doorId, int self)
    {
        int n = 0;
        var table = world.Characters;
        foreach (var member in squad.Members)
        {
            if (member.Slot != self && table.IsAlive(member) && table.Cold(member.Slot) is { Bashing: { } id } && id == doorId) n++;
        }

        return n;
    }

    /// <summary>
    /// How many characters bash the gate whose door is <paramref name="doorId"/> now (crowdLimit8).
    /// </summary>
    internal static int BashersAt(World world, string doorId)
    {
        int n = 0;
        var table = world.Characters;
        foreach (int s in table.Slots(ColdColumn.Bashing))
            if (table.Next[s].Alive && table.Cold(s) is { Bashing: { } id } && id == doorId) n++;
        return n;
    }

    /// <summary>
    /// Exposes <see cref="StopBashing"/> to the lock system's duty goal act-outs.
    /// </summary>
    internal static void StopBash(CharacterTable table, int s, CharacterCold c) => StopBashing(table, s, c);

    /// <summary>
    /// Exposes <see cref="DrawForBash"/> to the lock system's duty goal act-outs.
    /// </summary>
    internal static bool DrawWeaponForBash(CharacterCold c) => DrawForBash(c);

    /// <summary>
    /// The spot <see cref="BashStandOff"/> out from the leaf of gate <paramref name="building"/> on the walker's side (a gate has no inside to be
    /// away from): the side whose ground has the walker's gate code, since one outside the wall can stand past the plane of the gate; without
    /// codes that tell the sides apart, the side of that plane it stands on.
    /// </summary>
    internal static Vector2 GateStandSpot(IGateRegions? regions, string building, DoorSpot spot, Vector3 walker)
    {
        var from = Flat(walker);
        if (regions?.SidesOf(building) is { } sides && regions.CodeAt(walker) is >= 0 and var code)
        {
            bool first = regions.CodeAt(sides.First) == code, second = regions.CodeAt(sides.Second) == code;
            if (first != second) from = Flat(first ? sides.First : sides.Second);
        }

        var n = new Vector2(spot.Normal.X, spot.Normal.Z);
        if (n.LengthSquared() < 1e-6f) n = Vector2.UnitY;
        n = Vector2.Normalize(n);
        var centre = Flat(spot.Centre);
        if (Vector2.Dot(from - centre, n) < 0) n = -n;
        return centre + n * BashStandOff;
    }
}