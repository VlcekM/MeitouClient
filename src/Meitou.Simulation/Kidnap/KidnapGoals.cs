using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// Goal 254 "Find and kidnap (with cages) urgent" as a goal of the one chooser (docs/simulation.md "Kidnapping", "Engine goals"): plan
/// <c>[1, 68, 132, 254]</c> on 132's victim (254's list B wants 153, a carried victim with a cage desire, and 154, carrying nothing: only 153 is unmet
/// while the goal is wanted, as its desire is 0 while carrying). A serial look keeps each member's victim for the think; a chosen goal's act-out is
/// the lift and is done when the lift ends. The carried victim is then the carrier's own goals' (112 / 281 put it in a cage).
/// </summary>
internal sealed class KidnapGoals(KidnapSystem kidnap, CarrySystem carry, PopulationData data) : IRoundLook<int>
{
    #region Picks

    /// <summary>
    /// What a member's look found: who looked, its victim and where, and 254's desire factor of its town (<see cref="TownFactor"/>).
    /// </summary>
    readonly record struct Pick(CharacterId Id, CharacterId Victim, Vector3 At, float TownFactor);

    /// <summary>
    /// The victim each member that weighs 254 found at its last look (132's finder <c>FUN_1408cd5c0</c>), by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, Pick> _picks = [];

    /// <summary>
    /// Victims indexed at their post-movement positions for this round only.
    /// </summary>
    readonly SpatialGrid _victims = new(AggroSystem.OutdoorSight);

    /// <summary>
    /// The ordered search proposals. Only the grant may consult town fixtures.
    /// </summary>
    readonly LookRound<int> _round = new(slotsPerJob: 4);

    /// <summary>
    /// Scratch for the census of current pick-ups and available victims.
    /// </summary>
    readonly HashSet<CharacterId> _claimed = [];

    /// <summary>
    /// Candidate slots, reused each round.
    /// </summary>
    readonly List<int> _candidates = [];

    /// <summary>
    /// Parallel census of pick-ups and possible victims in one pass.
    /// </summary>
    readonly SlotFinder _census = new();

    /// <summary>
    /// Where <see cref="Relevant"/> may hold.
    /// </summary>
    static readonly SlotGate RelevantGate = new(PostureBits.Incapacitated, ColdColumn.CarryTarget, ColdColumn.Held);

    /// <summary>
    /// Gather only characters weighing 254, then find victims from one stable view and resolve town factors in slot order.
    /// </summary>
    internal void Look(World world, int every)
    {
        var table = world.Characters;
        _round.Begin();
        bool any = false;
        foreach (int s in world.SlowTurns(every))
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { IsPlayer: false, Ai: { Player: false, Squad.Ai: not null } }
                || !AiSystem.WeighsGoal(world, s, TaskType.FinalKidnapperCageJob))
            {
                _picks.Remove(s);
                _holds.Remove(s);
                continue;
            }

            Weigh(world, s);
            _round.Take(s);
            any = true;
        }

        if (any)
        {
            Gather(world);
            _round.Run(world, this);
        }

        GoalPicks.Prune(table, _picks, static p => p.Id);
        GoalPicks.Prune(table, _holds, static h => h.Id);
    }

    /// <summary>
    /// Exclude claims once per victim before any finder checks faction relations.
    /// </summary>
    void Gather(World world)
    {
        var table = world.Characters;
        _claimed.Clear();
        _candidates.Clear();
        foreach (var act in _acting.Values) _claimed.Add(act.Victim);

        foreach (int s in _census.Find(world, RelevantGate, Relevant))
        {
            if (table.Next[s].Task == (byte)CharacterTask.PickUp && table.Cold(s)!.CarryTarget is { IsNone: false } target)
                _claimed.Add(target);

            if (IsDowned(table, s)) _candidates.Add(s);
        }

        _candidates.RemoveAll(s => _claimed.Contains(table.IdOf(s)));
        _victims.BuildCurrent(table, _candidates);
    }

    /// <summary>
    /// Both sides of the pick-up census: who lifts someone, and the downed.
    /// </summary>
    static bool Relevant(CharacterTable table, int s) =>
        table.Next[s].Alive && (table.Next[s].Task == (byte)CharacterTask.PickUp && !table.Cold(s)!.CarryTarget.IsNone || IsDowned(table, s));

    /// <summary>
    /// A living downed character of a carriable race, including a sleeper.
    /// </summary>
    static bool IsDowned(CharacterTable table, int s) =>
        table.Cold(s) is { Medical.Dead: false, Race.Carriable: true, IsImprisoned: false } c && c.CarriedBy.IsNone
        && (c.Medical.Incapacitated || c.InSomething == HeldState.Bed);

    /// <summary>
    /// Local state of a single read-only victim search.
    /// </summary>
    record struct Search(World World, KidnapSystem System, int Slot, int Faction, Vector2 At, float Distance, int Best);

    /// <summary>
    /// Find a victim within sight without mutating any picks.
    /// </summary>
    void IRoundLook<int>.Propose(World world, int slot, ref int proposal)
    {
        var cold = world.Characters.Cold(slot)!;
        var at = Flat(world.Characters.Next[slot].Position);
        float range = MathF.Abs(AggroSystem.RangeOf(cold, kidnap.Settings.Sight));
        var search = new Search(world, kidnap, slot, cold.Faction, at, range * range, -1);

        _victims.Query(at.X, at.Y, range, ref search, Consider);
        proposal = search.Best;
    }

    /// <summary>
    /// Equal distances go to the last slot as in the ascending census, independent of cell order.
    /// </summary>
    static void Consider(int v, ref Search search)
    {
        if (v == search.Slot) return;

        float distance = Vector2.DistanceSquared(search.At, Flat(search.World.Characters.Next[v].Position));
        if (distance > search.Distance || distance == search.Distance && v < search.Best) return;
        if (!search.System.IsVictim(search.World, v, search.Faction)) return;

        search.Distance = distance;
        search.Best = v;
    }

    /// <summary>
    /// Apply the result and evaluate the cage finder on the tick thread.
    /// </summary>
    void IRoundLook<int>.Grant(World world, int slot, ref int victim)
    {
        if (victim < 0)
        {
            _picks.Remove(slot);
            return;
        }

        var table = world.Characters;
        var cold = table.Cold(slot)!;
        float factor = TownFactor(world, slot, cold, cold.Ai!.Squad.Ai!);
        _picks[slot] = new Pick(table.IdOf(slot), table.IdOf(victim), table.Next[victim].Position, factor);
    }

    /// <summary>
    /// 254's desire factor of the member's status town (<c>FUN_1405a1280</c>, <b>Verified</b>): in its squad's home town or nest the cage desire of an
    /// empty target (<c>FUN_1405a0f10</c>: 0 while the running package's mission town is set and is not this town,
    /// <see cref="TownDutySystem.OtherMissionTown"/>; else 1.0) times the free-cage finder (<c>FUN_1408d0d30</c>: 1.0 with a free cage it may use,
    /// <see cref="KidnapSystem.HasCage"/>, else 0); anywhere else 1.0, or 0 with nowhere to take the victim
    /// (<see cref="KidnapSystem.NowhereToTake"/>, engine choice). Under <see cref="Crime.ArrestSettings.LiftFix"/>, also returns 0 outside war
    /// assaults when the member weighs no goal that takes a carried body on in the running lists or on another package of the blackboard
    /// (<see cref="TownGoals.NowhereToTakeOnBlackboard"/>).
    /// </summary>
    float TownFactor(World world, int slot, CharacterCold cold, Blackboard board)
    {
        if (board.CurrentClass is not (PackageClass.WarAssault or PackageClass.WarAssaultCannibal)
            && TownGoals.NowhereToTakeOnBlackboard(world, slot, board))
            return 0;

        var at = world.Characters.Next[slot].Position;
        var here = AiSystem.HeldStatusTown(data, world, cold, at);
        var squad = cold.Ai!.Squad;
        if (here.IsNone || here != SquadTown.Home(world, squad, board)) return kidnap.NowhereToTake(world, squad, board, at, cold) ? 0 : 1;
        if (!TownDutySystem.OtherMissionTown(world, cold.SquadId, here).IsNone) return 0;

        return kidnap.HasCage(world, slot, at, cold) ? 1 : 0;
    }

    /// <summary>
    /// The pick of the asker; null for none or another character's.
    /// </summary>
    Pick? PickOf(in DutyAsk ask) => _picks.TryGetValue(ask.Slot, out var pick) && pick.Id == ask.Id ? pick : null;

    /// <summary>
    /// A point on the ground plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    #endregion

    #region Act-outs

    /// <summary>
    /// A member 254 holds: who, the victim it lifts and where the plan had it.
    /// </summary>
    readonly record struct ActOut(CharacterId Id, CharacterId Victim, Vector3 At)
    {
        /// <summary>
        /// The act-out's target as the plan holds it.
        /// </summary>
        public PlanTarget Target => PlanTarget.OfCharacter(Victim, At);
    }

    /// <summary>
    /// The members 254 holds, by slot: added at the start, removed at the end or when done (hashed).
    /// </summary>
    readonly SortedDictionary<int, ActOut> _acting = [];

    /// <summary>
    /// The engine goals of the world (the AI's), resolved at the first step.
    /// </summary>
    DutyGoals? _duties;

    /// <summary>
    /// Scratch: the act-outs done in a step.
    /// </summary>
    readonly List<int> _done = [];

    /// <summary>
    /// Registers 254 with the rows of its plan the act-out carries out: 132 (its finder) and 68 Lifting (<see cref="DutyGoals.Register"/>).
    /// </summary>
    internal void Register(DutyGoals goals) =>
        goals.Register(TaskType.FinalKidnapperCageJob, new Kidnapping(this), TaskType.FindAndKidnap, TaskType.LiftPerson);

    /// <summary>
    /// The act-outs' step (serial, the kidnap step): each member 254 still holds whose lift has ended (the body on its shoulder, or the lift given
    /// up) is done (<see cref="DutyGoals.Done"/>), and one whose walk to the victim no path reaches (<see cref="CarrySystem.LiftWalkFails"/>) is a
    /// lost walk on the victim (<see cref="DutyGoals.LostWalk"/>); one the goal no longer holds is left to the AI's sweep, which ends it. Then the
    /// lifts are pruned.
    /// </summary>
    internal void Step(World world)
    {
        PruneLifts(world);
        if (_acting.Count == 0) return;

        _duties ??= world.SystemOf<AiSystem>()?.Duties;
        _done.Clear();
        foreach (var (slot, act) in _acting)
        {
            if (_duties?.Runs(world, slot, TaskType.FinalKidnapperCageJob) != true) continue;
            if (world.Characters.Next[slot].Task != (byte)CharacterTask.PickUp || carry.LiftWalkFails(world, slot)) _done.Add(slot);
        }

        foreach (int slot in _done) Finish(world, slot);
    }

    /// <summary>
    /// A held member's lift is over: a lift still walking found no path (a lost walk on the victim), else the lift ended and the goal is done.
    /// </summary>
    void Finish(World world, int slot)
    {
        var act = _acting[slot];
        _acting.Remove(slot);
        if (world.Characters.Next[slot].Task == (byte)CharacterTask.PickUp)
        {
            _duties!.LostWalk(world, slot, TaskType.FinalKidnapperCageJob, IgnoreKey.Of(act.Victim));
            return;
        }

        Lifted(world, slot, act);
        _duties!.Done(world, slot, TaskType.FinalKidnapperCageJob);
    }

    /// <summary>
    /// The act-out's start (serial): the lift (row 68) of the plan's victim, back to standing; false when the victim is no longer one, another
    /// member's act-out works it, or the lift cannot start. A sleeper in a bed is lifted through the kidnap roll
    /// (<see cref="CarrySystem.BeginPickUp"/> with <c>kidnap</c>).
    /// </summary>
    bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan)
    {
        if (VictimOf(plan) is not { Character: { } victim } target || Worked(ask.Slot, victim)) return false;

        var table = world.Characters;
        if (!table.TryResolveNext(victim, out int v) || !kidnap.IsVictim(world, v, table.Cold(ask.Slot)!.Faction)) return false;
        if (!carry.BeginPickUp(world, ask.Slot, victim, CharacterTask.Idle, kidnap: true, source: TaskSource.Goal, row: TaskType.LiftPerson))
            return false;

        _acting[ask.Slot] = new ActOut(ask.Id, victim, target.Position);
        return true;
    }

    /// <summary>
    /// The victim in the plan: the target of its first step on a character (the walk to it, the lift).
    /// </summary>
    static PlanTarget? VictimOf(IReadOnlyList<PlanStep> plan)
    {
        foreach (var step in plan)
            if (step.Target.Kind == PlanTarget.Found && step.Target.Character is not null) return step.Target;
        return null;
    }

    /// <summary>
    /// Whether another member's act-out lifts <paramref name="victim"/>.
    /// </summary>
    bool Worked(int slot, CharacterId victim)
    {
        foreach (var (other, act) in _acting)
            if (other != slot && act.Victim == victim) return true;

        return false;
    }

    /// <summary>
    /// The goal ended (displaced, an order, a replan, taken, gone): the member is no longer held. A body already on its shoulder stays there (and
    /// counts as lifted, <see cref="Lifted"/>), as the original's carrier keeps it whatever it chooses next; the lift still walking is stopped by the
    /// foundation or replaced by what ended the goal.
    /// </summary>
    void End(World world, int slot, CharacterId id)
    {
        if (!_acting.TryGetValue(slot, out var act) || act.Id != id) return;

        _acting.Remove(slot);
        if (world.Characters.IdOf(slot) == id) Lifted(world, slot, act);
    }

    /// <summary>
    /// 132's finder for the asker: its act-out's victim while 254 holds it, else its pick while the victim is still down and free (the original's
    /// finder runs at each score); factor 1.0 with one (<c>DAT_14167c308</c>), else 0.
    /// </summary>
    float Find(World world, in DutyAsk ask, out PlanTarget target)
    {
        if (_acting.TryGetValue(ask.Slot, out var act) && act.Id == ask.Id) target = act.Target;
        else if (PickOf(ask) is { } pick && StillDown(world, pick.Victim)) target = PlanTarget.OfCharacter(pick.Victim, pick.At);
        else target = default;

        return target.IsNone ? 0 : 1;
    }

    /// <summary>
    /// Whether a picked victim is still alive, uncarried, uncaged and down or in a bed (cold state only serial steps write).
    /// </summary>
    static bool StillDown(World world, CharacterId victim)
    {
        var table = world.Characters;
        return table.IsAlive(victim) && table.Cold(victim.Slot) is { IsImprisoned: false, Medical.Dead: false } c && c.CarriedBy.IsNone
            && (c.Medical.Incapacitated || c.InSomething == HeldState.Bed);
    }

    #endregion

    #region Desires and states

    /// <summary>
    /// The desires of 254 and its rows for the asker (parallel: its own cold state, its squad mates' carry links, its pick).
    /// </summary>
    float Desire(World world, in DutyAsk ask)
    {
        if (world.Characters.Cold(ask.Slot) is not { } cold) return 0;

        return ask.Row switch
        {
            TaskType.LiftPerson => LiftDesire(world, ask, cold),
            TaskType.FindAndKidnap => CarriesOrMatesDo(world, ask.Squad, cold) ? 0 : 1,
            _ => CarriesOrMatesDo(world, ask.Squad, cold) ? 0 : PickOf(ask)?.TownFactor ?? 1,
        };
    }

    /// <summary>
    /// The test 254's and 132's desires share (<c>FUN_1405a1280</c>, <c>FUN_14059a600</c>, <b>Verified</b>): the member carries someone (Character
    /// <c>+0x348</c>), or two members of its squad already do.
    /// </summary>
    internal static bool CarriesOrMatesDo(World world, Squad squad, CharacterCold cold)
    {
        return !cold.Carrying.IsNone || TwoCarry(world, squad, CharacterId.None);
    }

    /// <summary>
    /// Whether two members of the squad, <paramref name="except"/> left out, carry someone.
    /// </summary>
    static bool TwoCarry(World world, Squad squad, CharacterId except)
    {
        var table = world.Characters;
        int carriers = 0;
        foreach (var member in squad.Members)
        {
            if (member == except) continue;
            if (table.IsAlive(member) && table.Cold(member.Slot) is { Carrying.IsNone: false } && ++carriers > 1) return true;
        }

        return false;
    }

    /// <summary>
    /// 68 Lifting's desire, AI slot 59 <c>FUN_14059e1a0</c> (<b>Verified</b>): 0 while the member carries someone; 0.5 for a target that is no
    /// character; 0 for one it carries already; else 1.
    /// </summary>
    static float LiftDesire(World world, in DutyAsk ask, CharacterCold cold)
    {
        if (!cold.Carrying.IsNone) return 0;
        if (ask.Target.Character is not { } body || !world.Characters.IsAlive(body)) return 0.5f;

        return world.Characters.Cold(body.Slot)!.CarriedBy == ask.Id ? 0 : 1;
    }

    /// <summary>
    /// The states of the rows for the asker (parallel: <c>Previous</c> places, cold state only serial steps write): for the victim 1 within the lift's
    /// reach (<see cref="CarrySystem.AtBody"/>), 7 down (<see cref="CharacterFacts.TargetDown"/>, a sleeper in a bed included), 48 carried by the
    /// asker; for the goal's own row 153 and 154 (<see cref="RootState"/>); null for the rest.
    /// </summary>
    bool? State(World world, in DutyAsk ask, StateType state)
    {
        var target = ask.Target;
        if (target.Kind != PlanTarget.Found) return RootState(world, ask.Slot, state);
        if (target.Character is not { } victim) return null;

        var table = world.Characters;
        bool alive = table.IsAlive(victim);
        return state switch
        {
            StateType.IsAtLocation or StateType.IsAtLocation46 => alive && carry.AtBody(world, ask.Slot, victim.Slot),
            StateType.IsTargetDown => CharacterFacts.TargetDown(alive ? table.Cold(victim.Slot) : null),
            StateType.IsCarryingTarget => table.Cold(ask.Slot)?.Carrying == victim,
            _ => null,
        };
    }

    /// <summary>
    /// 254's list B states: 153 FINAL_GOT_A_KIDNAP_VICTIM (<c>FUN_1405a3980</c>, <b>Verified</b>: the put-in-cage desire of the carried body,
    /// <c>FUN_1405a1140</c>, above 0: <see cref="TownDutySystem.CageDesire"/> of a carried character) and 154 FINAL_FOUND_AND_PUT_CARRIED_IN_A_CAGE
    /// (<c>140598d00</c>, <b>Verified</b>: the carried hand is empty); null for the rest.
    /// </summary>
    static bool? RootState(World world, int slot, StateType state)
    {
        var table = world.Characters;
        if (state is not (StateType.FinalGotAKidnapVictim or StateType.FinalFoundAndPutCarriedInACage) || table.Cold(slot) is not { } cold)
            return null;
        if (state == StateType.FinalFoundAndPutCarriedInACage) return cold.Carrying.IsNone;

        return table.IsAlive(cold.Carrying) && world.SystemOf<TownDutySystem>() is { } duties && duties.CageDesire(world, slot, cold.Carrying.Slot) > 0;
    }

    #endregion

    #region Lifts

    /// <summary>
    /// A victim a 254 act-out lifted, while its carrier carries it: the carrier, the victim and the carrier's faction.
    /// </summary>
    readonly record struct Lift(CharacterId Carrier, CharacterId Victim, int Faction);

    /// <summary>
    /// The lifted victims by their carrier's slot (hashed): the caging that follows marks the victim kidnapped (<see cref="PruneLifts"/>).
    /// </summary>
    readonly SortedDictionary<int, Lift> _lifts = [];

    /// <summary>
    /// Scratch: the lifts that went stale in a step.
    /// </summary>
    readonly List<int> _stale = [];

    /// <summary>
    /// A done act-out whose carrier holds its victim: the lift is logged, told for a player victim and kept for the caging.
    /// </summary>
    void Lifted(World world, int slot, in ActOut act)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { } carrier || carrier.Carrying != act.Victim) return;

        kidnap.Note(world, KidnapEventKind.Lifted, act.Id, act.Victim, carrier.Faction);
        if (table.TryResolveNext(act.Victim, out int v) && table.Cold(v) is { IsPlayer: true } victim)
            world.PostAbout(victim, Loc.Tr("{1} is carrying {2} away", world.ShownName(carrier, ShownPlace.Notice), world.ShownName(victim, ShownPlace.Notice)));

        _lifts[slot] = new Lift(act.Id, act.Victim, carrier.Faction);
        Weigh(world, slot);
    }

    /// <summary>
    /// Drops the lifts whose carrier is gone or no longer carries its victim; a victim that left the shoulder into a cage since the last step (the
    /// carrier's own 112 / 281 put it there) is caged as kidnapped (<see cref="Caged"/>).
    /// </summary>
    void PruneLifts(World world)
    {
        if (_lifts.Count == 0) return;

        var table = world.Characters;
        _stale.Clear();
        foreach (var (slot, lift) in _lifts)
        {
            if (!table.TryResolveNext(lift.Carrier, out int at) || at != slot || table.Cold(slot)?.Carrying != lift.Victim) _stale.Add(slot);
        }

        foreach (int slot in _stale)
        {
            Caged(world, _lifts[slot]);
            _lifts.Remove(slot);
        }
    }

    /// <summary>
    /// A lifted victim now held in a cage: held without a sentence in a cage of its kidnapper's own faction (<see cref="CharacterCold.Kidnapped"/>;
    /// in another faction's cage, a public barracks' the carrier may use, it is that faction's prisoner, whose jailers free it once served, #628), a
    /// player victim is told and the caging logged. Nothing for a victim that is not in a cage.
    /// </summary>
    void Caged(World world, in Lift lift)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(lift.Victim, out int v) || table.Cold(v) is not { IsImprisoned: true, InWhat: { } id } victim) return;
        if (world.Fixtures.Find(id) is not { Kind: FixtureKind.Cage } cage) return;

        victim.Kidnapped = cage.Owner == lift.Faction;
        if (victim.IsPlayer)
            world.PostAbout(victim,
                Loc.Tr("{1} has been kidnapped by {2}", world.ShownName(victim, ShownPlace.Notice), World.ShownName(data.FactionRecord(lift.Faction))));
        kidnap.Note(world, KidnapEventKind.Caged, lift.Carrier, lift.Victim, lift.Faction);
    }

    #endregion

    #region Bodies held

    /// <summary>
    /// A carrier that weighs 254, and the body it carries where 254 wants a victim (<see cref="TownFactor"/>).
    /// </summary>
    readonly record struct Hold(CharacterId Id, CharacterId Body);

    /// <summary>
    /// The holds by the carrier's slot (hashed): weighed at the lift and at each look, a carrier's of a loaded game too.
    /// </summary>
    readonly SortedDictionary<int, Hold> _holds = [];

    /// <summary>
    /// Notes the body the member carries, one 254 takes (<see cref="KidnapSystem.IsVictimKind"/>), while 254 wants a victim where it stands; else
    /// drops the note. Serial steps only.
    /// </summary>
    void Weigh(World world, int slot)
    {
        var table = world.Characters;
        if (table.Cold(slot) is { Carrying.IsNone: false, Ai.Squad.Ai: { } board } cold
            && table.TryResolveNext(cold.Carrying, out int body) && table.Cold(body) is { } carried && kidnap.IsVictimKind(carried, cold.Faction)
            && TownFactor(world, slot, cold, board) > 0)
            _holds[slot] = new Hold(world.Characters.IdOf(slot), cold.Carrying);
        else
            _holds.Remove(slot);
    }

    /// <summary>
    /// Whether 254 would lift the body the member carries again, were it laid down: it is still down, 254 wants a victim there and no two squad
    /// mates carry one. Parallel.
    /// </summary>
    internal bool WantsAgain(World world, int slot, CharacterCold cold)
    {
        var table = world.Characters;
        if (!_holds.TryGetValue(slot, out var hold) || hold.Id != table.IdOf(slot) || hold.Body != cold.Carrying) return false;
        if (cold.Ai is not { } mind) return false;
        if (!table.IsAlive(hold.Body) || table.Cold(hold.Body.Slot) is not { Medical: { Dead: false, Incapacitated: true } }) return false;

        return !TwoCarry(world, mind.Squad, hold.Id);
    }

    #endregion

    #region The goal

    /// <summary>
    /// Goal 254 FINAL_KIDNAPPER_CAGE_JOB as the chooser weighs it (tier and weight from the package's AI_TASK record; no commitment): plan
    /// <c>[1, 68, 132, 254]</c>. Its own row neither acts nor has an effect, so it is planned afresh at each think and ends by displacement or
    /// <see cref="DutyGoals.Done"/>.
    /// </summary>
    sealed class Kidnapping(KidnapGoals goals) : IDutyGoal
    {
        /// <summary>
        /// 254's desire <c>FUN_1405a1280</c>, 132's <c>FUN_14059a600</c> (1.0 unless the shared test) and 68's (<see cref="KidnapGoals.Desire"/>).
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => goals.Desire(world, ask);

        /// <summary>
        /// 132's finder (<see cref="KidnapGoals.Find"/>).
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target) => goals.Find(world, ask, out target);

        /// <summary>
        /// The victim's states and 254's own (<see cref="KidnapGoals.State"/>).
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state) => goals.State(world, ask, state);

        /// <summary>
        /// Lifts the plan's victim.
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) => goals.Start(world, ask, plan);

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.End(world, slot, id);
    }

    #endregion

    /// <summary>
    /// Adds the picks, the act-outs and the lifts to the state hash, only while there are any.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (_picks.Count == 0 && _acting.Count == 0 && _lifts.Count == 0 && _holds.Count == 0) return;

        hasher.Add(0x4B476F6C);   // "KGol"
        hasher.Add(_picks.Count);
        foreach (var (slot, pick) in _picks)
        {
            hasher.Add(slot);
            hasher.Add(pick.Id);
            hasher.Add(pick.Victim);
            hasher.Add(pick.At);
            hasher.Add(pick.TownFactor);
        }

        HashActing(ref hasher);
        HashLifts(ref hasher);
        HashHolds(ref hasher);
    }

    /// <summary>
    /// Adds the act-outs to the state hash.
    /// </summary>
    void HashActing(ref StateHasher hasher)
    {
        hasher.Add(_acting.Count);
        foreach (var (slot, act) in _acting)
        {
            hasher.Add(slot);
            hasher.Add(act.Id);
            hasher.Add(act.Victim);
            hasher.Add(act.At);
        }
    }

    /// <summary>
    /// Adds the lifts to the state hash.
    /// </summary>
    void HashLifts(ref StateHasher hasher)
    {
        hasher.Add(_lifts.Count);
        foreach (var (slot, lift) in _lifts)
        {
            hasher.Add(slot);
            hasher.Add(lift.Carrier);
            hasher.Add(lift.Victim);
            hasher.Add(lift.Faction);
        }
    }

    /// <summary>
    /// Adds the bodies held to the state hash, while there are any.
    /// </summary>
    void HashHolds(ref StateHasher hasher)
    {
        if (_holds.Count == 0) return;

        hasher.Add(_holds.Count);
        foreach (var (slot, hold) in _holds)
        {
            hasher.Add(slot);
            hasher.Add(hold.Id);
            hasher.Add(hold.Body);
        }
    }
}
