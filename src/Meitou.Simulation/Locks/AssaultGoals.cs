using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Locks;

/// <summary>
/// Goal 270 <c>ASSAULT_FORTIFICATIONS_PREFER_GATES</c> as a goal of the one chooser (docs/game/locks.md "Gates", docs/simulation.md
/// "Engine goals"): desire 1.0 in a non-destroyed, player-owned, non-allied status town (AI slot 68 <c>FUN_140597a20</c>); its finder
/// (<c>FUN_1405a3f60</c>) takes the nearest intact shut gate on the route from the character's gate region to the town centre's
/// (<c>FUN_1405a28e0</c>), else the town's nearest wall touching the character's region; its plan (<c>270 -&gt; 272 Smashing -&gt; 6 / 67</c>) bashes
/// the gate or smashes the wall until an open route leads in or the target falls.
/// </summary>
internal sealed class AssaultGoals(LockSystem locks)
{
    #region Picks

    /// <summary>
    /// Radii sampled when a town centre or wall centre sits on a navmesh cutout.
    /// </summary>
    static readonly float[] SampleRadii = [20, 40];

    /// <summary>
    /// Unit directions sampled round a wall or cutout centre.
    /// </summary>
    static readonly Vector2[] SampleDirs =
    [
        new(1, 0), new(-1, 0), new(0, 1), new(0, -1),
        new(0.70710677f, 0.70710677f), new(-0.70710677f, 0.70710677f),
        new(0.70710677f, -0.70710677f), new(-0.70710677f, -0.70710677f),
    ];

    /// <summary>
    /// One member's cached target: who looked and the gate door or wall site found.
    /// </summary>
    readonly record struct Pick(CharacterId Id, PlanTarget Target);

    /// <summary>
    /// The lock system whose gate regions and bash loops drive the assault.
    /// </summary>
    readonly LockSystem _locks = locks;

    /// <summary>
    /// Cached finder picks by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, Pick> _picks = [];

    /// <summary>
    /// Population data resolved on first look.
    /// </summary>
    PopulationData? _data;

    /// <summary>
    /// Server look round for parallel goal 270 target computation (<see cref="Look"/>).
    /// </summary>
    readonly LookRound<PlanTarget> _round = new(slotsPerJob: 2);

    /// <summary>
    /// Updates cached 270 targets every <see cref="WardenGoals.LookEveryTicks"/> and prunes gone slots (serial, the lock step; on servers,
    /// proposals run on workers via <see cref="_round"/>).
    /// </summary>
    internal void Look(World world)
    {
        ResolveData(world);
        var table = world.Characters;
        if (_round.Applies(world))
        {
            _round.Begin();
            foreach (int s in world.SlowTurns(WardenGoals.LookEveryTicks))
            {
                var cold = table.Next[s].Alive ? table.Cold(s) : null;
                if (cold is not { IsPlayer: false, IsImprisoned: false, Ai: { Player: false } })
                {
                    _picks.Remove(s);
                    continue;
                }

                _round.Take(s);
            }

            _round.Run(world, new RoundLook(this));
        }
        else
        {
            foreach (int s in world.SlowTurns(WardenGoals.LookEveryTicks)) LookAt(world, s);
        }

        Prune(table, _picks);
    }

    /// <summary>
    /// Adapter for <see cref="LookRound{T}"/> evaluating goal 270 targets read-only on workers.
    /// </summary>
    readonly struct RoundLook(AssaultGoals owner) : IRoundLook<PlanTarget>
    {
        /// <summary>
        /// Proposes goal 270's target for <paramref name="slot"/> on a worker.
        /// </summary>
        public void Propose(World world, int slot, ref PlanTarget proposal)
        {
            if (!AiSystem.WeighsGoal(world, slot, TaskType.AssaultFortificationsPreferGates)) return;

            var table = world.Characters;
            proposal = owner.PickTarget(world, table.Cold(slot)!, table.Next[slot].Position);
        }

        /// <summary>
        /// Stores or clears <paramref name="slot"/>'s proposed target on the tick thread.
        /// </summary>
        public void Grant(World world, int slot, ref PlanTarget proposal) =>
            Keep(owner._picks, slot, world.Characters.IdOf(slot), proposal);
    }

    /// <summary>
    /// Computes the target of the character at <paramref name="s"/> when it weighs goal 270, else drops any cached pick.
    /// </summary>
    void LookAt(World world, int s)
    {
        var table = world.Characters;
        var cold = table.Next[s].Alive ? table.Cold(s) : null;
        if (cold is not { IsPlayer: false, IsImprisoned: false, Ai: { Player: false } }
                || !AiSystem.WeighsGoal(world, s, TaskType.AssaultFortificationsPreferGates))
        {
            _picks.Remove(s);
            return;
        }

        var id = table.IdOf(s);
        Keep(_picks, s, id, PickTarget(world, cold, table.Next[s].Position));
    }

    /// <summary>
    /// Stores <paramref name="target"/> for <paramref name="slot"/> or clears it when none.
    /// </summary>
    static void Keep(SortedDictionary<int, Pick> picks, int slot, CharacterId id, PlanTarget target)
    {
        if (target.IsNone) picks.Remove(slot);
        else picks[slot] = new Pick(id, target);
    }

    /// <summary>
    /// Drops slots whose owner has changed or died.
    /// </summary>
    static void Prune(CharacterTable table, SortedDictionary<int, Pick> picks)
    {
        if (picks.Count == 0) return;

        List<int>? stale = null;
        foreach (var (slot, pick) in picks)
            if (!table.TryResolveNext(pick.Id, out int at) || at != slot) (stale ??= []).Add(slot);

        if (stale is not null) foreach (int slot in stale) picks.Remove(slot);
    }

    /// <summary>
    /// Goal 270's finder (<c>FUN_1405a3f60</c>): the nearest intact shut gate between the attacker and its hostile player status town, else the
    /// town's nearest wall facing the attacker's region.
    /// </summary>
    PlanTarget PickTarget(World world, CharacterCold cold, Vector3 pos)
    {
        var data = ResolveData(world);
        if (data is null || _locks.Regions is not { } regions) return default;

        var town = AiSystem.HeldStatusTown(data, world, cold, pos);
        if (!IsHostilePlayerTown(world, data, cold, town) || TownCenter(world, data, town) is not { } centre) return default;

        int from = CharacterCode(regions, pos);
        int to = TownCode(world, data, regions, town, centre);
        if (from < 0 || to < 0 || from == to) return default;

        if (_locks.RouteState(world, from, to, Flat(pos), out var gate) == 1) return default;

        var main = gate is { } g ? LockSystem.MainGateDoor(world, g.Building) : null;
        if (main is { } m && WantsGateBash(m.Door) && !IsIgnored(world, cold, m.Door.Id)) return PlanTarget.OfFixture(m.Door.Id, m.Spot.Centre);

        if (_locks.NearestWall(world, pos, from, town.PlayerTown, cold) is { } wall)
            return PlanTarget.OfFixture(wall.Id, wall.Position);

        return default;
    }

    /// <summary>
    /// Whether <paramref name="target"/> still needs bashing for <paramref name="cold"/> (an intact shut door or intact wall while blocked from
    /// the town centre).
    /// </summary>
    bool StillWanted(World world, int slot, CharacterCold cold, in PlanTarget target)
    {
        if (target.Fixture is not { } id) return false;
        if (NotBlockedToTown(world, slot, cold) != false) return false;

        if (world.Fixtures.Find(id) is { } door) return WantsGateBash(door);

        return LockSystem.LineOf(world, id) is { Destroyed: false };
    }

    /// <summary>
    /// Whether the character's route to its hostile player status town is open (<c>true</c>), blocked (<c>false</c>), or not applicable
    /// (<c>null</c>: not in a hostile player town or missing gate regions).
    /// </summary>
    bool? NotBlockedToTown(World world, int slot, CharacterCold cold)
    {
        var data = ResolveData(world);
        if (data is null || _locks.Regions is not { } regions) return null;

        var pos = world.Characters.Previous[slot].Position;
        var town = AiSystem.HeldStatusTown(data, world, cold, pos);
        if (!IsHostilePlayerTown(world, data, cold, town) || TownCenter(world, data, town) is not { } centre) return null;

        int from = CharacterCode(regions, pos);
        int to = TownCode(world, data, regions, town, centre);
        if (from < 0 || to < 0 || from == to) return true;

        return _locks.RouteState(world, from, to, Flat(pos), out _) == 1;
    }

    /// <summary>
    /// Resolves the town centre gate code of a position inside a placed or player town (-1 when outside any town or without a code).
    /// </summary>
    internal static int TownCodeAt(World world, IGateRegions regions, Vector3 at)
    {
        if (world.SystemOf<PopulationSystem>()?.Data is not { } data) return -1;

        var town = AiSystem.TownAt(data, world, at);
        if (town.IsNone || TownCenter(world, data, town) is not { } centre) return -1;

        return TownCode(world, data, regions, town, centre);
    }

    /// <summary>
    /// Resolves <see cref="_data"/> once from the world's population system.
    /// </summary>
    PopulationData? ResolveData(World world) => _data ??= world.SystemOf<PopulationSystem>()?.Data;

    /// <summary>
    /// Desire condition of 270 (<c>FUN_140597a20</c>): non-destroyed, owned by a human faction, non-allied town.
    /// </summary>
    static bool IsHostilePlayerTown(World world, PopulationData data, CharacterCold cold, CampaignTown town)
    {
        if (town.IsNone) return false;

        int owner = town.Owner(world, data);
        int player = data.PlayerFactionOf(world);
        if (owner < 0 || owner != player && !world.Players.IsHuman(owner)) return false;

        return !(cold.Faction >= 0 && data.Relations.Knows(cold.Faction) && data.Relations.IsAlly(cold.Faction, owner));
    }

    /// <summary>
    /// The world-space centre of <paramref name="town"/> (outpost position or level-town position), or null when gone.
    /// </summary>
    static Vector3? TownCenter(World world, PopulationData data, CampaignTown town)
    {
        if (town.PlayerTown > 0) return world.Buildings.FindTown(town.PlayerTown)?.Position;
        if (town.Site >= 0 && town.Site < data.Sites.Count) return data.Sites[town.Site].Position;

        return null;
    }

    /// <summary>
    /// Gate code at <paramref name="pos"/>, sampling nearby ground when on a gate quad or seam.
    /// </summary>
    static int CharacterCode(IGateRegions regions, Vector3 pos) => CodeOrNear(regions, pos);

    /// <summary>
    /// Gate code of <paramref name="town"/>'s centre, falling back to its buildings when the town centre sits on a cutout.
    /// </summary>
    internal static int TownCode(World world, PopulationData data, IGateRegions regions, CampaignTown town, Vector3 centre)
    {
        int code = CodeOrNear(regions, centre);
        if (code >= 0) return code;

        if (town.PlayerTown > 0)
        {
            foreach (var site in world.Buildings.All)
            {
                if (site.Destroyed || TownLookup.PlayerTownOf(world, site)?.Number != town.PlayerTown) continue;
                code = BuildingCode(world, regions, site.Id, site.Position);
                if (code >= 0) return code;
            }
        }
        else if (town.Site >= 0 && town.Site < data.Sites.Count)
        {
            foreach (var b in data.Sites[town.Site].Buildings)
            {
                if (b.Destroyed) continue;
                code = BuildingCode(world, regions, b.Key, b.Position);
                if (code >= 0) return code;
            }
        }

        return -1;
    }

    /// <summary>
    /// Whether any ground sample around <paramref name="pos"/> lies in gate region <paramref name="code"/>.
    /// </summary>
    internal static bool TouchesCode(IGateRegions regions, Vector3 pos, int code)
    {
        foreach (float r in SampleRadii)
        {
            foreach (var dir in SampleDirs)
                if (regions.CodeAt(new Vector3(pos.X + dir.X * r, pos.Y, pos.Z + dir.Y * r)) == code) return true;
        }

        return false;
    }

    /// <summary>
    /// Gate code at a building's main door outer/inner point or position.
    /// </summary>
    static int BuildingCode(World world, IGateRegions regions, string id, Vector3 pos)
    {
        if (LockSystem.FirstDoor(world, id) is { } door && world.Fixtures.DoorSpotOf(door) is { } spot)
        {
            var outer = DoorPoints.Outer(spot, door.Position);
            int code = regions.CodeAt(new Vector3(outer.X, spot.Centre.Y, outer.Y));
            if (code >= 0) return code;

            var inner = DoorPoints.Inner(spot, door.Position);
            code = regions.CodeAt(new Vector3(inner.X, spot.Centre.Y, inner.Y));
            if (code >= 0) return code;
        }

        return CodeOrNear(regions, pos);
    }

    /// <summary>
    /// <see cref="IGateRegions.CodeAt"/> at <paramref name="pos"/>, else the first non-negative sample in <see cref="SampleRadii"/>.
    /// </summary>
    internal static int CodeOrNear(IGateRegions regions, Vector3 pos)
    {
        int direct = regions.CodeAt(pos);
        if (direct >= 0) return direct;

        foreach (float r in SampleRadii)
        {
            foreach (var dir in SampleDirs)
            {
                int sample = regions.CodeAt(new Vector3(pos.X + dir.X * r, pos.Y, pos.Z + dir.Y * r));
                if (sample >= 0) return sample;
            }
        }

        return -1;
    }

    /// <summary>
    /// Whether an intact gate door needs bashing (neither broken nor open or opening).
    /// </summary>
    static bool WantsGateBash(Fixture door) => !door.OpenForEntry;

    #endregion

    #region Act-outs

    /// <summary>
    /// A character held by 270: who, its target door or wall, and whether the target is a wall.
    /// </summary>
    readonly record struct ActOut(CharacterId Id, PlanTarget Target, bool IsWall);

    /// <summary>
    /// Characters currently held by 270, keyed by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, ActOut> _acting = [];

    /// <summary>
    /// Engine goals registry resolved on first step.
    /// </summary>
    DutyGoals? _duties;

    /// <summary>
    /// Scratch: slots whose act-out ended in a step.
    /// </summary>
    readonly List<(int Slot, bool Lost)> _done = [];

    /// <summary>
    /// Registers goal 270 with its planner rows (272 Smashing, 67 Running, 6 Equipping weapon).
    /// </summary>
    internal void Register(DutyGoals goals) =>
        goals.Register(TaskType.AssaultFortificationsPreferGates, new Assaulting(this),
            TaskType.SmashBuilding, TaskType.MoveOnFreeWillFast, TaskType.EquipWeapon);

    /// <summary>
    /// Advances 270's act-outs (serial, the lock step): completes or drops any whose bash stopped or whose target opened or broke.
    /// </summary>
    internal void Step(World world)
    {
        if (_acting.Count == 0) return;

        _duties ??= world.SystemOf<AiSystem>()?.Duties;
        _done.Clear();
        var table = world.Characters;
        foreach (var (slot, act) in _acting)
        {
            if (_duties?.Runs(world, slot, TaskType.AssaultFortificationsPreferGates) != true) continue;
            if (Over(world, table, slot, act, out bool lost)) _done.Add((slot, lost));
        }

        foreach (var (slot, lost) in _done)
        {
            var act = _acting[slot];
            _acting.Remove(slot);
            if (table.Cold(slot) is { BashOrdered: false, BashErrand: true } cold && table.IdOf(slot) == act.Id)
                LockSystem.StopBash(table, slot, cold);

            if (lost) _duties!.LostWalk(world, slot, TaskType.AssaultFortificationsPreferGates, DutyGoals.KeyOf(act.Target));
            else _duties!.Done(world, slot, TaskType.AssaultFortificationsPreferGates);

            LookAt(world, slot);
        }
    }

    /// <summary>
    /// Whether an active assault on <paramref name="act"/> has finished or been aborted.
    /// </summary>
    bool Over(World world, CharacterTable table, int slot, in ActOut act, out bool lost)
    {
        lost = false;
        if (!table.Next[slot].Alive || table.IdOf(slot) != act.Id) return true;
        if (table.Cold(slot) is not { Medical.Incapacitated: false, IsImprisoned: false } c) return true;
        if (!StillWanted(world, slot, c, act.Target)) return true;
        if (c.Bashing == act.Target.Fixture) return false;

        lost = c.WalkEnd == WalkEnd.Failed || !AtTarget(world, slot, act.Target.Fixture, current: true);
        return true;
    }

    /// <summary>
    /// Starts 270's act-out (serial): begins a bash errand on the planned gate door or wall.
    /// </summary>
    bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan)
    {
        if (PlanTargetOf(plan) is not { } target || target.Fixture is not { } id) return false;

        var table = world.Characters;
        if (!table.Next[ask.Slot].Alive || table.Cold(ask.Slot) is not { } c || c.InCombat || c.Medical is { Incapacitated: true })
            return false;
        if (!StillWanted(world, ask.Slot, c, target)) return false;
        if (LockSystem.BashersAt(world, id) - (c.Bashing == id ? 1 : 0) >= GatePlan.CrowdLimit) return false;

        bool isWall = world.Fixtures.Find(id) is null;
        if (isWall && LockSystem.LineOf(world, id) is not { Destroyed: false }) return false;

        LockSystem.DrawWeaponForBash(c);
        WalkThere(world, ask.Slot, c, id, isWall);
        (c.Bashing, c.BashWall, c.BashErrand, c.BashTime) = (id, isWall, true, 0);
        _acting[ask.Slot] = new ActOut(ask.Id, target, isWall);
        return true;
    }

    /// <summary>
    /// Starts 272's walk (as 67 Running) to where the bash loop swings from: the gate leaf's stand spot on the walker's side, or the wall. The walk
    /// needs its goal: a GoTo without one walks to the world's origin, and the bash loop, seeing a path, never sets its own (#2026).
    /// </summary>
    static void WalkThere(World world, int slot, CharacterCold c, string id, bool isWall)
    {
        var from = Flat(world.Characters.Next[slot].Position);
        var goal = isWall ? WallGoal(world, id, from) : GateGoal(world, id, from);
        var walk = new TaskRequest(CharacterTask.GoTo, TaskType.SmashBuilding, TaskSource.Goal)
        {
            Goal = goal,
            Mode = MoveStart.Start(c, MoveStart.Running)
        };

        if (TaskStart.Start(world, slot, walk) == StartResult.NotEligible)
            TaskStart.Become(world, slot, CharacterTask.Idle, TaskType.Idle, TaskSource.Goal);
    }

    /// <summary>
    /// The stand spot <see cref="LockSystem.BashStandOff"/> out from gate door <paramref name="id"/>'s leaf on the side of
    /// <paramref name="from"/>, as the bash loop walks to; the door's position without a leaf.
    /// </summary>
    static Vector2 GateGoal(World world, string id, Vector2 from)
    {
        var door = world.Fixtures.Find(id)!;
        return world.Fixtures.DoorSpotOf(door) is { } spot ? LockSystem.GateStandSpot(spot, from) : Flat(door.Position);
    }

    /// <summary>
    /// Wall <paramref name="id"/>'s position, as the smash loop walks to; <paramref name="from"/> when the wall is gone.
    /// </summary>
    static Vector2 WallGoal(World world, string id, Vector2 from) => world.Buildings.Find(id) is { } wall ? Flat(wall.Position) : from;

    /// <summary>
    /// Extracts the gate/wall target from the plan (prefers 272's target, else the first found target).
    /// </summary>
    static PlanTarget? PlanTargetOf(IReadOnlyList<PlanStep> plan)
    {
        foreach (var step in plan)
            if (step.Type == TaskType.SmashBuilding && step.Target.Kind == PlanTarget.Found) return step.Target;
        foreach (var step in plan)
            if (step.Target.Kind == PlanTarget.Found) return step.Target;

        return null;
    }

    /// <summary>
    /// Ends 270's hold on <paramref name="slot"/> and clears any errand bash left running on it.
    /// </summary>
    void End(World world, int slot, CharacterId id, DutyEnd why)
    {
        if (_acting.TryGetValue(slot, out var act) && act.Id == id) _acting.Remove(slot);

        var table = world.Characters;
        if (!table.TryResolveNext(id, out int s) || s != slot || table.Cold(s) is not { BashOrdered: false, BashErrand: true } c) return;

        if (why == DutyEnd.Displaced) LockSystem.StopBash(table, s, c);
        else (c.Bashing, c.BashWall, c.BashErrand, c.BashTime) = (null, false, false, 0);
    }

    /// <summary>
    /// Desire of goal 270 (slot 68) and its plan rows (272 slot 37 <c>GateBashDesire</c>; walks/equip 1.0).
    /// </summary>
    float GoalDesire(World world, in DutyAsk ask)
    {
        if (world.Characters.Cold(ask.Slot) is not { } cold) return 0;

        if (ask.Row == TaskType.AssaultFortificationsPreferGates)
        {
            var data = ResolveData(world);
            if (data is null) return 0;

            var pos = world.Characters.Previous[ask.Slot].Position;
            var town = AiSystem.HeldStatusTown(data, world, cold, pos);
            return IsHostilePlayerTown(world, data, cold, town) ? 1 : 0;
        }

        if (ask.Row != TaskType.SmashBuilding) return 1;
        if (ask.Target.Fixture is not { } id) return 0;

        string building;
        Vector3 at;
        if (world.Fixtures.Find(id) is { } door)
            (building, at) = (door.Building, door.Position);
        else if (world.Buildings.Find(id) is { } site)
            (building, at) = (site.Id, site.Position);
        else
            return 0;

        float agg = DoorPlan.AggressiveTowards(world, _locks.Combat, cold, building, at);
        int mates = LockSystem.MatesBashing(world, ask.Squad, id, ask.Slot);
        return RowDesires.GateBashDesire(agg, mates);
    }

    /// <summary>
    /// Finder target for 270: the active act-out's target while held, else the latest valid pick (falling back to a read-only lookup before the first
    /// look cadence tick).
    /// </summary>
    float Find(World world, in DutyAsk ask, out PlanTarget target)
    {
        if (world.Characters.Cold(ask.Slot) is not { } cold)
        {
            target = default;
            return 0;
        }

        if (_acting.TryGetValue(ask.Slot, out var act) && act.Id == ask.Id && Keeps(world, ask.Slot, cold, act.Target))
            target = act.Target;
        else if (_picks.TryGetValue(ask.Slot, out var pick) && pick.Id == ask.Id && Keeps(world, ask.Slot, cold, pick.Target))
            target = pick.Target;
        else
            target = PickTarget(world, cold, world.Characters.Previous[ask.Slot].Position);

        return target.IsNone ? 0 : 1;
    }

    /// <summary>
    /// Planner states for goal 270 and row 272 (90, 163, 70, 165, 158, 5, 46); null lets the planner evaluate standard character states.
    /// </summary>
    bool? State(World world, in DutyAsk ask, StateType state)
    {
        if (world.Characters.Cold(ask.Slot) is not { } cold) return null;

        if (state == StateType.DestinationNotBlockedByFortifications)
        {
            if (ask.Target.IsNone) return NotBlockedToTown(world, ask.Slot, cold) ?? true;
            return true;
        }

        string? id = ask.Target.Fixture;
        return state switch
        {
            StateType.IsBuildingDestroyed => BuildingDestroyed(world, id),
            StateType.IsObjectMine => BuildingIsMine(world, cold, id),
            StateType.CrowdLimit8 => id is null || LockSystem.BashersAt(world, id) - (cold.Bashing == id ? 1 : 0) < GatePlan.CrowdLimit,
            StateType.IAmBeingMeleeAttackedImmediate => _locks.Combat is { } combat && CharacterFacts.ImmediateThreat(combat, world, ask.Slot),
            StateType.HasWeaponEquipped => DoorPlan.BasherHolds(StateType.HasWeaponEquipped, cold),
            StateType.IsAtLocation46 => AtTarget(world, ask.Slot, id),
            _ => null,
        };
    }

    /// <summary>
    /// Whether target fixture or wall <paramref name="id"/> is already destroyed or opened.
    /// </summary>
    static bool BuildingDestroyed(World world, string? id)
    {
        if (id is null) return true;
        if (world.Fixtures.Find(id) is { } door) return !WantsGateBash(door);

        return LockSystem.LineOf(world, id) is not { Destroyed: false };
    }

    /// <summary>
    /// Whether target fixture or wall <paramref name="id"/> belongs to <paramref name="cold"/>'s faction or squad.
    /// </summary>
    static bool BuildingIsMine(World world, CharacterCold cold, string? id)
    {
        if (id is null) return false;
        if (world.Fixtures.Find(id) is { } door) return door.Owner == cold.Faction || LockSystem.IsMine(world, cold, door.Building);

        return world.Buildings.Find(id) is { } site && site.Owner == cold.Faction;
    }

    /// <summary>
    /// Whether the character in <paramref name="slot"/> stands within bash/smash reach of <paramref name="id"/>.
    /// </summary>
    bool AtTarget(World world, int slot, string? id, bool current = false)
    {
        if (id is null) return false;

        ref readonly var hot = ref (current ? ref world.Characters.Next[slot] : ref world.Characters.Previous[slot]);
        if (world.Fixtures.Find(id) is { } door)
        {
            return world.Fixtures.DoorSpotOf(door) is { } spot
                ? GatePlan.AtGate(hot, spot)
                : Vector2.DistanceSquared(Flat(hot.Position), Flat(door.Position)) <= LockSystem.DoorWorkReach * LockSystem.DoorWorkReach;
        }

        return world.Buildings.Find(id) is { } wall && GatePlan.AtWall(world, _locks, wall, hot);
    }

    /// <summary>
    /// Whether a target already planned or acted on stays the character's: still wanted and not in its unreachable-target ignore map.
    /// </summary>
    bool Keeps(World world, int slot, CharacterCold cold, in PlanTarget target)
        => StillWanted(world, slot, cold, target) && !IsIgnored(world, cold, target.Fixture);

    /// <summary>
    /// Whether <paramref name="id"/> is currently in <paramref name="cold"/>'s unreachable-target ignore map.
    /// </summary>
    static bool IsIgnored(World world, CharacterCold cold, string? id)
        => id is not null && cold.IsIgnored(new IgnoreKey(id, default), world.Tick);

    /// <summary>
    /// Flat (X, Z) coordinates of a 3D point.
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    #endregion

    #region Goal

    /// <summary>
    /// Goal 270 <c>ASSAULT_FORTIFICATIONS_PREFER_GATES</c> registered on <see cref="DutyGoals"/>.
    /// </summary>
    sealed class Assaulting(AssaultGoals goals) : IDutyGoal
    {
        /// <summary>
        /// Desire of 270 and its plan steps (<see cref="GoalDesire"/>).
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => goals.GoalDesire(world, ask);

        /// <summary>
        /// 270's gate or wall finder (<see cref="Find"/>).
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target) => goals.Find(world, ask, out target);

        /// <summary>
        /// Evaluates 270/272 states (<see cref="AssaultGoals.State"/>).
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state) => goals.State(world, ask, state);

        /// <summary>
        /// Starts bashing the planned gate or smashing the wall (<see cref="AssaultGoals.Start"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) => goals.Start(world, ask, plan);

        /// <summary>
        /// Releases the character and stops its bash errand (<see cref="AssaultGoals.End"/>).
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.End(world, slot, id, why);
    }

    #endregion

    /// <summary>
    /// Adds cached picks and active act-outs to the deterministic world hash only when populated.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (_picks.Count == 0 && _acting.Count == 0) return;

        hasher.Add(0x41736C74);   // "Aslt"
        hasher.Add(_picks.Count);
        foreach (var (slot, pick) in _picks)
        {
            hasher.Add(slot);
            hasher.Add(pick.Id);
            hasher.Add(Rng.StableHash(pick.Target.Fixture ?? ""));
            hasher.Add(pick.Target.Position);
        }

        hasher.Add(_acting.Count);
        foreach (var (slot, act) in _acting)
        {
            hasher.Add(slot);
            hasher.Add(act.Id);
            hasher.Add(Rng.StableHash(act.Target.Fixture ?? ""));
            hasher.Add(act.IsWall ? 1 : 0);
        }
    }
}
