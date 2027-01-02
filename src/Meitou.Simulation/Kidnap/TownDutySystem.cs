using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// Settings of the <see cref="TownDutySystem"/>; engine choices unless a doc label says otherwise.
/// </summary>
public sealed record TownDutySettings
{
    /// <summary>
    /// Each member looks for intruders and food once in this many ticks, on its slot's turn.
    /// </summary>
    public int LookEveryTicks { get; init; } = 15;
    /// <summary>
    /// A member looks for an intruder within its sight: the finders walk its sensed list, which holds what its vision range sees (1500 x the race's
    /// <c>vision range mult</c>, <c>FUN_140851bc0</c>, <b>Verified</b>; <see cref="AggroSystem.RangeOf"/> with <see cref="CharacterFacts.Perceives"/>
    /// standing in for the list).
    /// </summary>
    public float Sight { get; init; } = AggroSystem.OutdoorSight;
}

/// <summary>
/// What a town errand is.
/// </summary>
public enum TownDutyKind : byte
{
    /// <summary>
    /// 273 Remove Intruder: lifting an intruder.
    /// </summary>
    Lift,
    /// <summary>
    /// 274 Throwing out: carrying it outside the town.
    /// </summary>
    Out,
    /// <summary>
    /// 112 / 281: carrying it to a cage.
    /// </summary>
    Cage,
    /// <summary>
    /// 243 Getting food: fetching food from a store.
    /// </summary>
    Food,
    /// <summary>
    /// Looting the stolen goods off a caged prisoner.
    /// </summary>
    Confiscate,
    /// <summary>
    /// Looting food and stuff from a store.
    /// </summary>
    LootFood,
    /// <summary>
    /// Shooing strangers out of the member's building.
    /// </summary>
    Shoo,
    /// <summary>
    /// Running round the town looking for people.
    /// </summary>
    Ransack,
    /// <summary>
    /// Putting loot in storage.
    /// </summary>
    Stash,
    /// <summary>
    /// Getting rid of the resources it carries.
    /// </summary>
    Ditch,
    /// <summary>
    /// 223 Remove Home Intruder: lifting a home intruder.
    /// </summary>
    HomeLift,
    /// <summary>
    /// 224: carrying it past the home's first door.
    /// </summary>
    HomeOut,
    /// <summary>
    /// 138 Find corpses: lifting a dead body.
    /// </summary>
    CorpseLift,
    /// <summary>
    /// 137 Corpse disposal: carrying a dead body to a disposal and feeding it in (136).
    /// </summary>
    Corpse,
    /// <summary>
    /// 106 Find and put in bed: carrying a body to a bed and laying it in (the bed system's put-in walk, <see cref="BedSystem.PutIn"/>).
    /// </summary>
    Bed,
    /// <summary>
    /// Fetching a machine's input from a loose item or a storage (the plan's step 92 on row 94's source).
    /// </summary>
    Fetch,
}

/// <summary>
/// One member's errand of the <see cref="TownDutySystem"/>: an intruder it lifts and carries out or to a cage, or a store it fetches food from.
/// </summary>
public sealed class TownDuty
{
    /// <summary>
    /// The member running the errand.
    /// </summary>
    public required CharacterId Member { get; init; }
    /// <summary>
    /// The intruder (none for a food run).
    /// </summary>
    public CharacterId Body { get; init; } = CharacterId.None;
    /// <summary>
    /// The member's faction.
    /// </summary>
    public required int Faction { get; init; }
    /// <summary>
    /// The town of the errand.
    /// </summary>
    public required CampaignTown Town { get; init; }
    /// <summary>
    /// What the errand is.
    /// </summary>
    public TownDutyKind Kind { get; set; }
    /// <summary>
    /// Where the member walks.
    /// </summary>
    public Vector2 Goal { get; set; }
    /// <summary>
    /// The cage's fixture id, or the store's (a machine's site id, else a container's fixture id).
    /// </summary>
    public string? Target { get; set; }
    /// <summary>
    /// A shoo's start (game hours) and its next event (game seconds of the errand); a confiscation's seconds at the cage; a lift's seconds walking to
    /// the body.
    /// </summary>
    public double Since { get; set; }
    /// <summary>
    /// A confiscation's seconds at the cage (see <see cref="Since"/>).
    /// </summary>
    public float Next { get; set; }
    /// <summary>
    /// A corpse disposal errand's machine (its id is <see cref="Target"/>).
    /// </summary>
    public CorpseMachine? Machine { get; set; }
    /// <summary>
    /// The record a fetch takes.
    /// </summary>
    public string? Record { get; init; }
    /// <summary>
    /// A fetch's loose item, its <see cref="Items.GroundItems"/> id (-1: the fetch is at the storage <see cref="Target"/>).
    /// </summary>
    public int Item { get; init; } = -1;

    /// <summary>
    /// The chooser's goal the errand acts out (<see cref="TownGoals"/>); <see cref="TaskType.None"/> for the errand no goal holds: a ditch the plan's
    /// step 93 asked for, held by that step (<see cref="AiSystem.RunsDitchStep"/>).
    /// </summary>
    public TaskType Chosen { get; init; } = TaskType.None;

    /// <summary>
    /// The target the goal's plan carried at the start: its finder gives it again while the goal holds the member.
    /// </summary>
    internal PlanTarget Planned { get; init; }

    /// <summary>
    /// Adds the errand to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(Member);
        h.Add(Body);
        h.Add(Faction);
        h.Add(Town.Site);
        h.Add(Town.PlayerTown);
        h.Add((int)Kind);
        h.Add(Goal);
        h.Add(Target is { } t ? Rng.StableHash(t) : 0UL);
        if (Chosen != TaskType.None)
        {
            h.Add((int)Chosen);
            h.Add((int)Planned.Kind);
            h.Add(Planned.Position);
            h.Add(Planned.Character ?? CharacterId.None);
        }
        if (Kind == TownDutyKind.Shoo) h.Add(Since);

        if (Kind == TownDutyKind.Confiscate) h.Add(Next);
        if (Kind != TownDutyKind.Fetch) return;

        h.Add(Rng.StableHash(Record ?? ""));
        h.Add(Item);
    }
}

/// <summary>
/// The town duties (docs/simulation.md "Town duties", docs/game/carry-loot.md 3.2, ai-tasks.md "Finders of the jobs"): the act-outs of the town goals
/// the chooser weighs for NPCs with a mind of their own (<see cref="TownGoals"/>: the intruder and corpse lifts, the carried body's cage, throw-out,
/// bed and disposal goals, the store runs, the confiscation, the shoos and the ransack), the finders those goals' picks come from and the ditch the
/// plan's step 93 asks for. Serial, in <c>SlowWorld</c> after the carry system; on a server the finders' look runs as a look round
/// (<see cref="TownGoals.Look"/>).
/// </summary>
public sealed class TownDutySystem(PopulationData data, PopulationSystem population, CarrySystem carry, TownDutySettings? settings = null)
        : ITickSystem, IStateHashed, IDutyRelease, IDutyGoalOwner
{
    #region State and wiring

    /// <summary>
    /// Makes a member's fighter and look again when loot it wore goes into a store (<see cref="StashHere"/>).
    /// </summary>
    readonly CharacterAssembly _assembly = new(data);

    /// <summary>
    /// The errands under way, in the order they were taken up.
    /// </summary>
    readonly List<TownDuty> _duties = [];

    /// <summary>
    /// The town goals' picks and goals (the chooser's side).
    /// </summary>
    TownGoals? _goals;

    /// <summary>
    /// The engine goals of the world (the AI's), resolved at the first step.
    /// </summary>
    DutyGoals? _goalDuties;

    /// <summary>
    /// The downed characters that may be lifted, as of <see cref="_countedTick"/> (<see cref="CountBodies"/>).
    /// </summary>
    readonly List<int> _downed = [];

    /// <summary>
    /// Post-movement positions, stable only inside the server look round.
    /// </summary>
    readonly SpatialGrid _intruders = new(AggroSystem.OutdoorSight);

    /// <summary>
    /// Corpse candidates stored alongside the round's lift census.
    /// </summary>
    readonly CorpseCandidates _dead = new();

    /// <summary>
    /// The bodies an errand, a refusal or a carrier holds, as of <see cref="_countedTick"/>: no lift finder offers them.
    /// </summary>
    readonly HashSet<CharacterId> _reserved = [];

    /// <summary>
    /// The bodies the corpse finder (138) chooses among, gathered for a pass of looks (<see cref="BeginLook"/>); null outside one.
    /// </summary>
    CorpseCandidates? _corpseView;

    /// <summary>
    /// The occupied towns for the food finder (243), valid during the same pass as <see cref="_corpseView"/>.
    /// </summary>
    readonly HashSet<CampaignTown> _occupied = [];

    /// <summary>
    /// The finder of the characters the census has something to note of (<see cref="CountsInCensus"/>).
    /// </summary>
    readonly SlotFinder _census = new();

    /// <summary>
    /// Where <see cref="CountsInCensus"/> or <see cref="CorpseCandidates.IsBody"/> may hold.
    /// </summary>
    static readonly SlotGate CensusGate = new(PostureBits.Incapacitated, ColdColumn.CarryTarget, ColdColumn.Carrying);

    /// <summary>
    /// A single pass finds both requests. Ditches still run first and both phases recheck the request before acting.
    /// </summary>
    readonly List<int> _requests = [];

    /// <summary>
    /// The tick the bodies were last counted (-1: never).
    /// </summary>
    long _countedTick = -1;

    /// <summary>
    /// The lock system (resolved in the serial step), for the ransack's door bashing and the town walls.
    /// </summary>
    LockSystem? _locks;

    /// <summary>
    /// The bed system (resolved in the serial step), for goal 106's desire and its walk to a bed.
    /// </summary>
    BedSystem? _beds;

    /// <summary>
    /// The settings (the defaults when none were given).
    /// </summary>
    public TownDutySettings Settings { get; } = settings ?? new TownDutySettings();

    /// <summary>
    /// The relation event of a caging (<see cref="FactionDeeds.Caged"/>, <c>FUN_140358670</c>); null: none.
    /// </summary>
    public FactionDeeds? Deeds { get; set; }

    /// <summary>
    /// The bounty claim after a caging (<see cref="Crime.ArrestSystem.Claim"/>, <c>FUN_140330d50</c>); it pays only a carrier of the player's
    /// faction. Null: none.
    /// </summary>
    public Crime.ArrestSystem? Arrests { get; set; }

    /// <summary>
    /// The errands under way.
    /// </summary>
    public IReadOnlyList<TownDuty> Duties => _duties;

    /// <summary>
    /// The population data.
    /// </summary>
    internal PopulationData PopulationData => data;

    /// <summary>
    /// The carry system.
    /// </summary>
    internal CarrySystem Carry => carry;

    /// <summary>
    /// The population system the world was made with.
    /// </summary>
    internal PopulationSystem Population => population;

    /// <summary>
    /// The town goals, made on first use.
    /// </summary>
    TownGoals Goals => _goals ??= new TownGoals(this);

    /// <summary>
    /// Registers the town goals (<see cref="TownGoals.Register"/>).
    /// </summary>
    void IDutyGoalOwner.RegisterGoals(DutyGoals goals) => Goals.Register(goals);

    /// <summary>
    /// The serial step: every errand steps on (an ended one is dropped, a goal's done), then the town goals' look and the ditches asked for.
    /// </summary>
    public void SlowWorld(World world)
    {
        var ai = world.SystemOf<AiSystem>();
        _goalDuties ??= ai?.Duties;
        for (int k = 0; k < _duties.Count;)
        {
            var d = _duties[k];
            if (Step(world, d)) k++;
            else
            {
                _duties.RemoveAt(k);
                Finish(world, d);
            }
        }

        // Each member looks once in LookEveryTicks, on its slot's turn (slot mod the period): the looks spread over the ticks (docs/simulation.md
        // "Spread sweeps").
        int every = world.Every(Settings.LookEveryTicks);
        Goals.Look(world, every);
        if (ai is not null && !ai.TakeDitchOrFetchRequests()) return;

        _requests.Clear();
        var table = world.Characters;
        foreach (int slot in table.Slots(ColdColumn.TownRequest))
        {
            if (table.Next[slot].Alive) _requests.Add(slot);
        }

        StartRequestedDitches(world, _requests);
        StartRequestedFetches(world, _requests);
    }

    /// <summary>
    /// Refreshes the town goals' picks for <paramref name="slot"/> immediately after a goal ends, so the next tick's replan sees live picks
    /// (for example, a carrier's <see cref="TownGoals.FindLoad"/> right after goal 204 finishes lifting a bounty).
    /// </summary>
    internal void LookAgain(World world, int slot) => Goals.LookAgain(world, slot);

    /// <summary>
    /// An errand is over: a goal's is done (<see cref="DutyGoals.Done"/>), and its member's picks are looked at again for its next choice.
    /// </summary>
    void Finish(World world, TownDuty d)
    {
        if (d.Chosen == TaskType.None || !world.Characters.TryResolveNext(d.Member, out int g)) return;

        _goalDuties?.Done(world, g, d.Chosen);
        LookAgain(world, g);
    }

    /// <summary>
    /// A point on the ground plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    /// <summary>
    /// Hashes the errands, the refusals, the food waits, the lifts given up and the town goals' picks (only while there are any).
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        _goals?.Hash(ref hasher);

        // only while one runs, so worlds without them hash as before
        if (_duties.Count == 0) return;

        hasher.Add(0x546F776E);
        hasher.Add(_duties.Count);
        foreach (var d in _duties) d.Hash(ref hasher);
    }

    #endregion

    #region Ditches

    /// <summary>
    /// Row 114's finder (<c>FUN_1405a70a0</c>, which is row 242's <c>FUN_1405a59a0</c>, <b>Verified</b>): the nearest storage in reach that takes one
    /// of the character's carried items (<see cref="Production.ProductionSystem.Ditchable"/>), among those of its own faction or of the player it works
    /// for. Engine choice: only those of the town it stands in (<see cref="StoreFor"/>). <paramref name="register"/> false is a read-only look (the
    /// planner's, on a worker).
    /// </summary>
    public (string Id, Vector2 Spot)? DitchStore(World world, Squad squad, CharacterCold cold, Vector3 at, bool register)
    {
        var town = AiSystem.HeldStatusTown(data, world, cold, at);
        if (town.IsNone || cold.Inventory is not { } inv) return null;
        return StoreFor(world, squad, cold, at, town, [.. Production.ProductionSystem.Ditchable(world, cold, inv)], register, loot: false);
    }

    /// <summary>
    /// The storage the per-item storage finder (<c>FUN_14059acd0</c>, state 89's) finds for the carried stacks of <paramref name="record"/>, as
    /// <see cref="DitchStore"/> searches; null when none takes them. A read-only look (the planner's).
    /// </summary>
    internal (string Id, Vector2 Spot)? OutputStore(World world, Squad squad, CharacterCold cold, Vector3 at, string record)
    {
        var town = AiSystem.HeldStatusTown(data, world, cold, at);
        if (town.IsNone || cold.Inventory is not { } inv) return null;

        var ditchable = Production.ProductionSystem.Ditchable(world, cold, inv).Where(i => i.Record == record);
        return StoreFor(world, squad, cold, at, town, [.. ditchable], register: false, loot: false);
    }

    /// <summary>
    /// The plan's step 93 Filling machine at a storage (<see cref="AiMind.DitchRequest"/>, set by the think when the plan's first step walks to or
    /// fills the ditch target): a <see cref="TownDutyKind.Ditch"/> errand walks there and puts the carried items in while the AI holds the character on
    /// that step (<see cref="AiSystem.RunsDitchStep"/>); the AI plans again when it ends.
    /// </summary>
    void StartRequestedDitches(World world, IReadOnlyList<int> requests)
    {
        var table = world.Characters;
        foreach (int s in requests)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { Ai: { DitchRequest: true } mind } c) continue;
            mind.DitchRequest = false;
            var id = table.IdOf(s);
            if (c.InCombat || !AiSystem.Holds(table.Next[s], c) || !AiSystem.RunsDitchStep(c) || mind.Duty is not null || Busy(id))
                continue;

            var at = table.Next[s].Position;
            // No storage takes what is left (the plan's look found one before the items it took went in): the step fails, and a failed task
            // asks the original's replan, which drops the plan (AskReplan). A plain think would keep the plan and run this step again every tick,
            // the character standing on its goal (243 Getting food with a full inventory).
            if (DitchStore(world, mind.Squad, c, at, register: true) is not var (storeId, spot))
            {
                mind.AskReplan();
                continue;
            }

            StartDitch(world, s, c, TownOf(world, s), storeId, spot);
        }
    }

    /// <summary>
    /// The speed mode of a food, loot, stash, fetch or ditch run's walk and of a carrier's to a cage: the act each plan ends in needs state 1 (rows
    /// 244, 284, 92, 93 and 108, <see cref="TaskDataTable"/>), which row 1 Moving gives, a <c>Task_Move</c> with no mode of its own. So a character
    /// of the player's faction keeps its own mode (the HUD's speed selector) and anyone else moves as its move start leaves the mover
    /// (<see cref="MoveStart.Start"/>, docs/game/pathfinding.md "Force speed").
    /// </summary>
    static byte ErrandMode(CharacterCold cold) => MoveStart.Start(cold);

    /// <summary>
    /// Starts a ditch errand: the member walks to the store spot to empty its inventory there.
    /// </summary>
    void StartDitch(World world, int slot, CharacterCold cold, CampaignTown town, string storeId, Vector2 spot)
    {
        _duties.Add(new TownDuty { Member = world.Characters.IdOf(slot), Faction = cold.Faction, Town = town, Kind = TownDutyKind.Ditch,
                Target = storeId, Goal = spot });
        WalkToStore(world, slot, storeId, spot, ErrandMode(cold), DitchRow);
    }

    /// <summary>
    /// The plan's step 92 Collecting resource from row 94's loose item or storage (<see cref="AiMind.FetchRequest"/>, set by the think when the plan's
    /// first step walks to or takes from that source): a <see cref="TownDutyKind.Fetch"/> errand takes it while the AI holds the character on that
    /// step (<see cref="AiSystem.RunsFetchStep"/>); the AI plans again when it ends, anew when it took nothing.
    /// </summary>
    void StartRequestedFetches(World world, IReadOnlyList<int> requests)
    {
        var table = world.Characters;
        foreach (int s in requests)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { Ai: { FetchRequest: true } mind } c) continue;

            mind.FetchRequest = false;
            if (c.InCombat || !AiSystem.Holds(table.Next[s], c) || mind.Duty is not null || Busy(table.IdOf(s))) continue;
            if (AiSystem.FetchStepOf(c) is not { Record: { } record } source) continue;

            bool started = source.Item >= 0 ? StartPickUp(world, s, c, source.Item, record) : StartTake(world, s, c, source, record);
            if (!started) mind.AskReplan();
        }
    }

    /// <summary>
    /// A fetch from a loose item: row 3's pick-up (<see cref="Items.PickUps"/>, <c>Task_Pickup</c>, the class row 92 builds for an item target),
    /// a walk to it or the take where it stands within reach; false when the item is gone or another character fetches it.
    /// </summary>
    bool StartPickUp(World world, int slot, CharacterCold cold, int item, string record)
    {
        var table = world.Characters;
        if (world.GroundItems.Find(item) is not { } loose || carry.Claimed(world).Contains(item)) return false;

        var task = Items.PickUps.InReach(table.Next[slot].Position, loose.Position) ? CharacterTask.Idle : CharacterTask.GoTo;
        var request = new TaskRequest(task, TaskType.Pickup, TaskSource.Goal) { Point = loose.Position, Detail = item };
        if (TaskStart.Start(world, slot, request) != StartResult.Started) return false;

        _duties.Add(new TownDuty { Member = table.IdOf(slot), Faction = cold.Faction, Town = TownOf(world, slot), Kind = TownDutyKind.Fetch,
                Goal = Flat(loose.Position), Record = record, Item = item });
        return true;
    }

    /// <summary>
    /// A fetch from a storage (<c>Task_EmptyMachine</c>, the class row 92 builds for a building target): the walk to it, the take on arrival
    /// (<see cref="StepFetch"/>); false when the storage is gone.
    /// </summary>
    bool StartTake(World world, int slot, CharacterCold cold, PlanTarget source, string record)
    {
        if (source.Fixture is not { } storeId || StoreInventory(world, storeId) is null) return false;

        var spot = Flat(source.Position);
        _duties.Add(new TownDuty { Member = world.Characters.IdOf(slot), Faction = cold.Faction, Town = TownOf(world, slot),
                Kind = TownDutyKind.Fetch, Target = storeId, Goal = spot, Record = record });
        WalkToStore(world, slot, storeId, spot, ErrandMode(cold), FetchRow);
        return true;
    }

    #endregion

    #region Finders

    /// <summary>
    /// The census of the lift finders, once a tick when one first needs it (<see cref="CountBodies"/>).
    /// </summary>
    void EnsureCounted(World world)
    {
        if (_countedTick == world.Tick) return;

        _countedTick = world.Tick;
        CountBodies(world, _census.Find(world, CensusGate, CountsInCensus));
    }

    /// <summary>
    /// The lift finders' census: the bodies an errand or a refusal holds or a carrier carries or goes to pick up are taken (not an intruder its
    /// lifter still walks to, <see cref="WalksToIntruder(CharacterTable, TownDuty)"/>), and the downed that may be lifted are listed.
    /// </summary>
    void CountBodies(World world, IReadOnlyList<int> census)
    {
        var table = world.Characters;
        _downed.Clear();
        _reserved.Clear();

        // An intruder a member still walks to is nobody's yet: the original's finders (223, 273) leave out only a carried body, so every member
        // that senses it goes for it and the first in reach lifts it (Observed, original 1.0.65, #1024: three thralls converged on one body).
        foreach (var d in _duties)
            if (!d.Body.IsNone && !WalksToIntruder(table, d)) _reserved.Add(d.Body);

        foreach (int s in census)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { } c) continue;

            bool lifts = table.Next[s].Task == (byte)CharacterTask.PickUp && !c.CarryTarget.IsNone;
            if (lifts && !WalksToIntruder(table, s, c)) _reserved.Add(c.CarryTarget);
            if (!c.Carrying.IsNone) _reserved.Add(c.Carrying);

            if (c is { Medical: { Unconscious: true, Dead: false } } && c.InSomething != HeldState.Imprisoned && CarrySystem.CanBeLifted(c))
                _downed.Add(s);
        }
    }

    /// <summary>
    /// Whether the census notes the character at <paramref name="s"/>: it lifts a body, carries one, or is a downed that may be lifted.
    /// </summary>
    static bool CountsInCensus(CharacterTable table, int s) =>
        table.Next[s].Alive && table.Cold(s) is { } c
        && (table.Next[s].Task == (byte)CharacterTask.PickUp && !c.CarryTarget.IsNone || !c.Carrying.IsNone
            || c is { Medical: { Unconscious: true, Dead: false } } && c.InSomething != HeldState.Imprisoned && CarrySystem.CanBeLifted(c));

    /// <summary>
    /// Whether <paramref name="id"/> runs an errand.
    /// </summary>
    bool Busy(CharacterId id)
    {
        foreach (var d in _duties)
            if (d.Member == id) return true;
        return false;
    }

    /// <summary>
    /// Whether errand <paramref name="d"/> is an intruder's lift whose member still walks to the body (its lift clip has not started).
    /// </summary>
    static bool WalksToIntruder(CharacterTable table, TownDuty d) =>
        d.Kind is TownDutyKind.Lift or TownDutyKind.HomeLift
        && table.TryResolveNext(d.Member, out int g)
        && table.Next[g].Task == (byte)CharacterTask.PickUp
        && table.Cold(g)!.LiftTime < 0;

    /// <summary>
    /// Whether the character in <paramref name="slot"/> still walks to an intruder it lifts for an errand
    /// (<see cref="WalksToIntruder(CharacterTable, TownDuty)"/>).
    /// </summary>
    bool WalksToIntruder(CharacterTable table, int slot, CharacterCold cold)
    {
        if (cold.LiftTime >= 0) return false;

        var id = table.IdOf(slot);
        foreach (var d in _duties)
            if (d.Member == id) return WalksToIntruder(table, d);
        return false;
    }

    /// <summary>
    /// <c>Ownerships::isMyTown</c> (<c>FUN_1406211e0</c>, <b>Verified</b> by decompile): the squad's home town, the town its occupation holds
    /// (<c>Ownerships +0x80</c>, which the occupation's start declares), or a town of its faction.
    /// </summary>
    internal bool MyTown(World world, Squad squad, CampaignTown town)
    {
        if (town.Site >= 0)
            return town.Site == squad.Town || squad.Faction >= 0 && data.FactionOfSite(town.Site) == squad.Faction;

        if (squad.Ai is { CurrentClass: PackageClass.OccupyTown } board && board.Destination == town) return true;
        return world.Buildings.FindTown(town.PlayerTown) is { } t && t.Owner == squad.Faction;
    }

    /// <summary>
    /// The town test of 273's desire (AI slot 60 <c>FUN_140597f20</c>, <b>Verified</b> by decompile): in a current town (status <c>+0x88</c>) the
    /// desire is 0 when the town is no Town (vfunc <c>0x268</c>, null for a TownBase), has no gates (<c>Town::hasGates</c>, <see cref="HasGates"/>),
    /// or has its walls locked up (Town slot 96, <see cref="LockSystem.TownLockedUp"/>, <see cref="LockSystem.PlayerTownLockedUp"/>) and the member is
    /// of the player's faction; outside a town the lift desire stands. The player's job 273 asks it too
    /// (<c>ProductionSystem.FindTownIntruder</c>). The town builder (<c>FUN_140581770</c>, <b>Verified</b>) makes a TownBase only for a TOWN record
    /// of type 0 (a nest); every other type, and every player town, is a Town.
    /// </summary>
    internal bool TownLets(World world, CharacterCold cold, CampaignTown town)
    {
        if (town.IsNone) return true;
        if (town.Site >= 0 && data.Sites[town.Site].Town.Type == Data.Gameplay.TownType.Nest) return false;
        if (!HasGates(world, town)) return false;

        if (!world.Players.IsPlayed(cold.Faction)) return true;

        return town.Site >= 0
            ? !LockSystem.TownLockedUp(world, data.Sites[town.Site])
            : !LockSystem.PlayerTownLockedUp(world, town.PlayerTown);
    }

    /// <summary>
    /// 223's finder (<c>FUN_14099c110</c>, docs/game/ai-tasks.md): the nearest knocked-out character the member senses
    /// (<see cref="CharacterFacts.Perceives"/>) within its sight inside the squad's home building, not carried, caged or in a bed (special state
    /// 0), not one another errand lifts or carries, and not one the member regards as friendly (the
    /// sensed filter leaves out SENSE_ALLY; a dead one is tagged dead alone and fails it too). -1: none.
    /// </summary>
    internal int HomeIntruder(World world, int slot, CharacterCold cold, Meitou.Data.World.TownBuilding home)
    {
        return FindIntruder(world, slot, cold, home.Key, default);
    }

    /// <summary>
    /// 273's finder (<c>FUN_14099c250</c>, <b>Verified</b> by decompile): the nearest downed intruder the member senses
    /// (<see cref="CharacterFacts.Perceives"/>, the finder walks the sensed list) within its sight in its town inside the walls
    /// (<see cref="InsideWalls"/>), not carried or caged, not of its faction or an ally (an engine reading of the sensed-list classes); -1: none.
    /// Meitou: one in a bed is left alone (the original skips only the caged, so guards threw patients
    /// out of rented beds, issue 751).
    /// </summary>
    internal int Intruder(World world, int slot, CharacterCold cold, CampaignTown town)
    {
        return FindIntruder(world, slot, cold, null, town);
    }

    /// <summary>
    /// One member's search of the current census, by building or by town.
    /// </summary>
    record struct IntruderSearch(World World, int Slot, CharacterCold Cold, string? Home, CampaignTown Town, Vector2 At, float Distance, int Best);

    /// <summary>
    /// Inside a server round positions are fixed. Outside it, use the same test against live positions.
    /// </summary>
    int FindIntruder(World world, int slot, CharacterCold cold, string? home, CampaignTown town)
    {
        EnsureCounted(world);
        var at = Flat(world.Characters.Next[slot].Position);
        float range = MathF.Abs(AggroSystem.RangeOf(cold, Settings.Sight));
        var search = new IntruderSearch(world, slot, cold, home, town, at, range * range, -1);

        if (_corpseView == _dead) _intruders.Query(at.X, at.Y, range, ref search, ConsiderIntruder);
        else
        {
            foreach (int v in _downed) ConsiderIntruder(v, ref search);
        }

        return search.Best;
    }

    /// <summary>
    /// Preserve the last qualifying slot on ties even when cells are visited out of slot order.
    /// </summary>
    void ConsiderIntruder(int v, ref IntruderSearch search)
    {
        if (v == search.Slot) return;

        var world = search.World;
        var table = world.Characters;
        var p = table.Next[v].Position;
        float distance = Vector2.DistanceSquared(search.At, Flat(p));
        if (distance > search.Distance || distance == search.Distance && v < search.Best) return;

        var body = table.Cold(v)!;
        if (_reserved.Contains(table.IdOf(v))) return;
        if (search.Home is { } home)
        {
            if (body.InSomething != HeldState.None || world.Sight.BuildingOf(v) != home) return;
        }
        else if (body.InSomething == HeldState.Bed) return;

        if (carry.Friendly(search.Cold, body) || !CharacterFacts.Perceives(world, search.Slot, v)) return;
        if (search.Home is null && (TownOf(world, v) != search.Town || !InsideWalls(world, search.Town, p))) return;

        search.Distance = distance;
        search.Best = v;
    }

    /// <summary>
    /// 138's finder (<see cref="CorpseDisposal.FindCorpse"/>): a corpse among the member's town candidates within its sight, not one an errand, a
    /// refusal or a carrier holds; -1: none.
    /// </summary>
    internal int Corpse(World world, int slot, CharacterCold cold)
    {
        EnsureCounted(world);
        var at = world.Characters.Next[slot].Position;
        var inReach = world.Fixtures.TownCandidates(world, data, cold, at);
        float sight = AggroSystem.RangeOf(cold, Settings.Sight);
        var body = CorpseDisposal.FindCorpse(world, slot, f => inReach(f.Position), sight, _reserved.Contains, _corpseView);
        return body.IsNone ? -1 : body.Slot;
    }

    /// <summary>
    /// Gathers the dead and the occupied towns for <see cref="TownGoals.Look"/>. No finder moves a body or changes a squad's occupation.
    /// </summary>
    internal void BeginLook(World world)
    {
        _occupied.Clear();
        foreach (var squad in world.Squads.All)
        {
            if (AiSystem.OccupationOf(squad) is { } town) _occupied.Add(town);
        }

        if (world.Settings.Server is null)
        {
            _corpseView = CorpseCandidates.Gather(world);
            return;
        }

        var census = _census.Find(world, CensusGate,
            static (table, slot) => CountsInCensus(table, slot) || CorpseCandidates.IsBody(table, slot));
        _dead.Refresh(world.Characters, census, _occupiedCages.Read(world.Fixtures));
        _corpseView = _dead;
        if (_countedTick != world.Tick)
        {
            _countedTick = world.Tick;
            CountBodies(world, census);
        }

        _intruders.BuildCurrent(world.Characters, _downed);
        _foodPrepared = !world.StorageHooks.Active;
        if (_foodPrepared) _foodStores.Prepare(world);
    }

    /// <summary>
    /// Ends the pass of looks. A single look outside the pass reads the current state.
    /// </summary>
    internal void EndLook()
    {
        _corpseView = null;
        _foodPrepared = false;
    }

    /// <summary>
    /// 243's pick: its desire (<see cref="NpcFoodDesire"/>), the nearest store with food of the target or current town (<see cref="FoodStore"/>),
    /// room for the item the take moves (state 82, <see cref="FoodRoom"/>) and a sensed ally fighting (state 12, <see cref="AiSystem.AlliesFighting"/>);
    /// null when it wants no food or finds no store.
    /// </summary>
    internal (string Id, Vector2 Spot, float Want, bool Room, bool Fighting)? FoodPick(World world, int slot, CharacterCold cold, Vector3 at,
        CampaignTown town, CampaignTown foodTown)
    {
        float want = NpcFoodDesire(world, slot, cold, at, town);
        if (want <= 0 || FoodStore(world, cold, at, foodTown) is not var (id, spot)) return null;

        bool fighting = world.SystemOf<AiSystem>()?.AlliesFighting(world, slot) == true;
        return (id, spot, want, FoodRoom(world, id, cold), fighting);
    }

    /// <summary>
    /// 243's store (<see cref="Store"/>): for a player-faction character only its faction's stores, raw food counting for an animal (engine reading
    /// of the finder's owner and animal tests, #762), else any store with food.
    /// </summary>
    (string Id, Vector2 Spot)? FoodStore(World world, CharacterCold cold, Vector3 at, CampaignTown town)
    {
        if (!world.Players.Includes(cold)) return Store(world, at, town, asker: cold);

        bool animal = cold.Medical is { HasStatsObject: false };
        return Store(world, at, town, owner: cold.Faction, animal: animal, race: cold.Race, asker: cold);
    }

    /// <summary>
    /// State 82 for 243's take: room for one unit of the item the take moves; a player-faction character's read on the take's own pick
    /// (<see cref="TakeFits"/>), anyone else's on <see cref="FoodFits"/>. With <see cref="World.FullBagStoreEatFix"/> a store the
    /// character would eat from now (<see cref="FeedSystem.StoreBite"/>) counts as room, so a full bag still starts the run and eats at the store
    /// (<see cref="FeedSystem.EatFromStore"/>).
    /// </summary>
    bool FoodRoom(World world, string storeId, CharacterCold cold)
    {
        bool fits = world.Players.Includes(cold) ? TakeFits(world, storeId, cold) : FoodFits(world, storeId, cold);
        if (fits || !world.FullBagStoreEatFix) return fits;

        return StoreInventory(world, storeId) is { } store && FeedSystem.StoreBite(world, cold, store) is not null;
    }

    /// <summary>
    /// 131's pick: the nearest store with food of the target or current town not of the looter's faction (<see cref="Store"/>), and room for a
    /// unit of its first record (state 82, the take's pick, <see cref="LootFirstFood"/>); null with none.
    /// </summary>
    internal (string Id, Vector2 Spot, float Want, bool Room, bool Fighting)? LootPick(World world, CharacterCold cold, Vector3 at,
        CampaignTown foodTown)
    {
        if (Store(world, at, foodTown, looter: cold.Faction, asker: cold) is not var (id, spot)) return null;

        bool room = StoreInventory(world, id)?.Items.FirstOrDefault() is { } first && cold.Inventory?.HasRoomFor(first) == true;
        return (id, spot, 1, room, false);
    }

    /// <summary>
    /// Whether a human faction owns property (a building) in the town at <paramref name="site"/>: where "the player lives" for 243's desire.
    /// </summary>
    static bool HumanOwnsPropertyIn(World world, int site) => world.Fixtures.HumanOwnsPropertyIn(site, world.Players);

    /// <summary>
    /// 243's desire (AI slots 26, 24, 25, <b>Verified</b>, docs/game/character-stats.md "Food from storage"): 0 for an animal while Feed Animals is
    /// off, outside a town, and in a town neither of its faction nor the player's faction's nor one where the player lives; in a town with occupiers
    /// while it senses an enemy 0.2 inside the walls whatever its hunger, 0 outside them when the town has gates; else slot 25
    /// (<see cref="FeedSystem.EatDesire"/>).
    /// </summary>
    float NpcFoodDesire(World world, int slot, CharacterCold c, Vector3 at, CampaignTown town)
    {
        if (c is not { Medical: { Dead: false } med } || c.Race is { } race && !FeedSystem.CanEat(world, race)) return 0;
        if (!med.HasStatsObject && (SquadAiRules.For(world, c) & SquadAi.Feed) == 0) return 0;

        if (town.IsNone) return 0;

        int owner = town.Owner(world, data);
        if (owner != c.Faction && !world.Players.IsPlayed(owner) && !HumanOwnsPropertyIn(world, town.Site)) return 0;

        bool occupied = _corpseView is null ? AiSystem.Occupied(world, town) : _occupied.Contains(town);
        if (occupied && SensesEnemy(world, slot, c))
        {
            if (InsideWalls(world, town, at)) return 0.2f;
            if (HasGates(world, town)) return 0;
        }

        return FeedSystem.EatDesire(world, slot, c);
    }

    #endregion

    #region Look round

    /// <summary>
    /// Unclaimed prisoners with inventories by cage town, in cage order for the workers of this look round.
    /// </summary>
    readonly Dictionary<CampaignTown, List<(Fixture Cage, CharacterCold Prisoner)>> _prisoners = [];

    /// <summary>
    /// Nonempty cages in fixture order. The prisoner, town and claims are resolved afresh for each round or serial search.
    /// </summary>
    readonly OccupiedCages _occupiedCages = new();

    /// <summary>
    /// Readies a server's look round of the town goals (<see cref="TownGoals.Look"/>, docs/simulation.md "Look rounds") on the tick thread, so the
    /// finders its workers call write nothing: the lift finders' census of the tick, the lock system, the shoo finder's senses and the status town's
    /// placed nests, and the prisoners guards can search.
    /// </summary>
    internal void PrepareRound(World world)
    {
        EnsureCounted(world);
        Locks(world);
        _watch.PrepareRound(world);
        world.Fixtures.PrepareOutlyingContainers(world, data);
        _ = (_disposals ??= new CorpseMachineCache(Settings.LookEveryTicks)).Get(world, data);
        _ = world.SystemOf<PopulationSystem>()?.PlacedNests;
        GatherPrisoners(world);
    }

    /// <summary>
    /// Checks occupancy, claims and town once for the read-only proposals. Each guard still checks the items it can take.
    /// </summary>
    void GatherPrisoners(World world)
    {
        foreach (var list in _prisoners.Values) list.Clear();

        foreach (var cage in _occupiedCages.Read(world.Fixtures))
        {
            if (SearchablePrisoner(world.Characters, cage) is not { } prisoner) continue;

            var town = world.Fixtures.TownOfFixture(world, cage);
            if (!_prisoners.TryGetValue(town, out var list)) _prisoners.Add(town, list = []);

            list.Add((cage, prisoner));
        }
    }

    /// <summary>
    /// Whether the town candidates of the character in <paramref name="slot"/> (<see cref="FixtureRegistry.TownCandidates"/>, which the corpse and
    /// disposal finders read) are registered, so those finders register nothing.
    /// </summary>
    internal bool CandidateTownsRegistered(World world, int slot, CharacterCold cold) =>
        world.Fixtures.CandidateTownsRegistered(world, data, cold, world.Characters.Next[slot].Position);

    /// <summary>
    /// Whether 137's finder (<see cref="DisposalFor"/>) writes nothing for the character in <paramref name="slot"/>: the disposals are gathered for
    /// this look period and its town candidates are registered.
    /// </summary>
    internal bool DisposalsReady(World world, int slot, CharacterCold cold) =>
        _disposals?.Fresh(world) == true && CandidateTownsRegistered(world, slot, cold);

    /// <summary>
    /// Whether 184's finder (<see cref="StashStore"/>) registers nothing for <paramref name="cold"/>, a member of <paramref name="squad"/> standing in
    /// <paramref name="town"/>.
    /// </summary>
    internal bool StashRegistered(World world, Squad squad, CharacterCold cold, CampaignTown town) =>
        SiteRegistered(world, StoreSearch(world, squad, cold, town, loot: true).Search);

    /// <summary>
    /// Whether <paramref name="town"/>'s fixtures need no registering: it is no placed town, or it is registered.
    /// </summary>
    internal static bool SiteRegistered(World world, CampaignTown town) => town.Site < 0 || world.Fixtures.IsRegistered(town.Site);

    #endregion

    #region Goal act-outs

    /// <summary>
    /// The errand of <paramref name="member"/>'s goal <paramref name="goal"/>, or null (the think reads it: only serial steps change the errands).
    /// </summary>
    internal TownDuty? ActOf(CharacterId member, TaskType goal)
    {
        foreach (var d in _duties)
            if (d.Member == member && d.Chosen == goal) return d;
        return null;
    }

    /// <summary>
    /// The first finder's target the plan carries (null: none).
    /// </summary>
    static PlanTarget? PlanTargetOf(IReadOnlyList<PlanStep> plan)
    {
        foreach (var step in plan)
            if (step.Target.Kind == PlanTarget.Found) return step.Target;
        return null;
    }

    /// <summary>
    /// The town the member in <paramref name="slot"/> is in: its status town (<see cref="AiSystem.HeldStatusTown(PopulationData, World, int)"/>).
    /// </summary>
    internal CampaignTown TownOf(World world, int slot) => AiSystem.HeldStatusTown(data, world, slot);

    /// <summary>
    /// 273, 223 and 138's act-out (and 137's while it carries no corpse): the lift of the plan's body as a goal's task on the goal's row; false when
    /// the body is carried, another member's lift has reached it, or the lift does not start (<see cref="CarrySystem.BeginPickUp"/>). 138's finder
    /// gives a corpse in a cage of the member's faction, which the lift takes out (<see cref="CarrySystem.InOpenCage(World, CharacterCold, CharacterCold?)"/>).
    /// </summary>
    internal bool StartLift(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan, TownDutyKind kind)
    {
        var table = world.Characters;
        if (PlanTargetOf(plan) is not { Character: { } body } target || !table.TryResolveNext(body, out int b)) return false;
        if (table.Cold(b) is not { CarriedBy.IsNone: true } || LiftStarted(table, body)) return false;

        var cold = table.Cold(ask.Slot)!;
        if (!CarrySystem.CanCarry(world, cold, TaskType.PickupIntruders)) return false;
        if (!carry.BeginPickUp(world, ask.Slot, body, CharacterTask.Idle, source: TaskSource.Goal, row: ask.Type)) return false;

        _duties.Add(new TownDuty
        {
            Member = ask.Id, Body = body, Faction = cold.Faction, Town = TownOf(world, ask.Slot), Kind = kind, Chosen = ask.Type, Planned = target,
        });
        return true;
    }

    /// <summary>
    /// Whether another member's lift of <paramref name="body"/> is past its walk (its clip started).
    /// </summary>
    bool LiftStarted(CharacterTable table, CharacterId body)
    {
        foreach (var d in _duties)
            if (d.Body == body && d.Kind is TownDutyKind.Lift or TownDutyKind.HomeLift or TownDutyKind.CorpseLift && !WalksToIntruder(table, d))
                return true;
        return false;
    }

    /// <summary>
    /// 137's act-out: a carrier of a corpse walks it onto the floor of the disposal at the plan's place (the one its finder found,
    /// <paramref name="picked"/>); one carrying none lifts the plan's corpse (<see cref="StartLift"/>; the plan ends with the lift). False when the
    /// disposal is no longer the plan's or its operator places are taken.
    /// </summary>
    internal bool StartDisposal(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan, CorpseMachine? picked)
    {
        var cold = world.Characters.Cold(ask.Slot)!;
        if (cold.Carrying.IsNone) return StartLift(world, ask, plan, TownDutyKind.CorpseLift);
        if (PlanTargetOf(plan) is not { } target || picked is not { } machine || Flat(machine.Position) != Flat(target.Position)) return false;
        if (Operators(world, machine, null) >= MaxOperators(world, machine)) return false;

        _duties.Add(new TownDuty
        {
            Member = ask.Id, Body = cold.Carrying, Faction = cold.Faction, Town = TownOf(world, ask.Slot), Kind = TownDutyKind.Corpse,
            Target = machine.Id, Machine = machine, Goal = Flat(machine.Position), Chosen = ask.Type, Planned = target,
        });
        WalkToDisposal(world, ask.Slot, machine, ask.Type);
        return true;
    }

    /// <summary>
    /// 112 / 281's act-out: the carrier walks its body onto the floor of the plan's cage (<see cref="WalkToCage"/>); false when the cage is gone,
    /// taken, or another errand's.
    /// </summary>
    internal bool StartCage(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan)
    {
        var table = world.Characters;
        var cold = table.Cold(ask.Slot)!;
        if (cold.Carrying.IsNone || PlanTargetOf(plan) is not { Fixture: { } id } target || world.Fixtures.Find(id) is not { } cage) return false;
        if (!FixtureRegistry.IsFree(table, cage) || CageTaken(world, cage.Id, ask.Id, cold.SquadId)) return false;
        if (Arrests?.CageReserved(world, cage.Id, cold.SquadId) == true) return false;

        _duties.Add(new TownDuty
        {
            Member = ask.Id, Body = cold.Carrying, Faction = cold.Faction, Town = TownOf(world, ask.Slot), Kind = TownDutyKind.Cage, Target = cage.Id,
            Goal = Flat(cage.Position), Chosen = ask.Type, Planned = target,
        });
        WalkToCage(world, ask.Slot, cage, ErrandMode(cold), ask.Type);
        return true;
    }

    /// <summary>
    /// Whether an errand of another member of <paramref name="squad"/> than <paramref name="member"/> takes a body to the cage <paramref name="cage"/>
    /// (an arrest order's cage finder skips it too): the squad's work count <c>FUN_1402690e0</c>, which reads only the asker's own platoon
    /// blackboard (<b>Verified</b>).
    /// </summary>
    internal bool CageTaken(World world, string cage, CharacterId member, int squad)
    {
        foreach (var d in _duties)
            if (d.Target == cage && OfSquadMate(world, d, member, squad)) return true;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="duty"/> is another member's of <paramref name="squad"/> than <paramref name="member"/>.
    /// </summary>
    static bool OfSquadMate(World world, TownDuty duty, CharacterId member, int squad) =>
        duty.Member != member && Crime.ArrestSystem.InSquad(world, duty.Member, squad);

    /// <summary>
    /// 224 and 274's act-out (<c>Task_TakeIntruderOutside</c> and <c>Task_TakeIntruderOutsideTown</c>, <b>Verified</b>: slots 5 / 7
    /// <c>FUN_14033da80</c> / <c>FUN_1403356e0</c> are shared, slot 2 is <c>FUN_1403355e0</c> for 224 and <c>FUN_140335830</c> for 274): 224 walks
    /// the body past its home's first door (<see cref="HomeDoor"/>) at <see cref="CarryOutMode"/>, 274 runs it to its town's point outside the
    /// gates (<see cref="Outside"/>, the same for every carrier; <see cref="MoveStart.ThrowOut"/>); false with no such point (no home, no town).
    /// </summary>
    internal bool StartCarryOut(World world, in DutyAsk ask)
    {
        var cold = world.Characters.Cold(ask.Slot)!;
        if (cold.Carrying.IsNone) return false;

        var town = TownOf(world, ask.Slot);
        bool home = ask.Type == TaskType.TakeIntruderOutside;
        if (WayOut(world, cold, home, town) is not { } spot) return false;

        _duties.Add(new TownDuty
        {
            Member = ask.Id, Body = cold.Carrying, Faction = cold.Faction, Town = town, Kind = home ? TownDutyKind.HomeOut : TownDutyKind.Out,
            Goal = spot, Chosen = ask.Type,
        });
        byte mode = home ? CarryOutMode : MoveStart.ThrowOut(cold);
        TaskStart.Walk(world, ask.Slot, spot, mode, ask.Type, TaskSource.Goal);
        return true;
    }

    /// <summary>
    /// Where 224 takes the body: the point past the home's first door (<see cref="AiSystem.LeavePoint"/>, <c>FUN_140296a40</c>); a home with no door
    /// has the exit point (<see cref="Outside"/>) of the home's own town (<see cref="HomeTown"/>), not the carrier's (<b>Verified</b>
    /// <c>FUN_140335480</c>: the building's <c>FUN_1400f6c20</c>), so a carrier in a home beyond its town's radius has a point too (#2705). Null
    /// without a home, or with neither door nor town.
    /// </summary>
    Vector2? HomeDoor(World world, CharacterCold cold)
    {
        if (world.Squads.Find(cold.SquadId) is not { HomeBuilding: { } home } squad) return null;
        if (AiSystem.LeavePoint(world, home) is { } door) return door;

        var town = HomeTown(world, squad, home);
        return town.IsNone ? null : Outside(world, town);
    }

    /// <summary>
    /// Where a body is carried out to: past the home's door for 224 (<paramref name="home"/>, <see cref="HomeDoor"/>), else 274's point outside
    /// the gates of <paramref name="town"/> (<see cref="Outside"/>); null with no such point.
    /// </summary>
    Vector2? WayOut(World world, CharacterCold cold, bool home, CampaignTown town)
    {
        if (home) return HomeDoor(world, cold);

        return town.IsNone ? null : Outside(world, town);
    }

    /// <summary>
    /// Whether 224 (<paramref name="home"/>) or 274 would let a body go inside the member's own home: the point it walks to lies in that home's
    /// indoor volume. So it is in a home with no door that stands over the centre of a town with no gates, which is that town's exit point.
    /// </summary>
    internal bool OutIsInHome(World world, CharacterCold cold, bool home, CampaignTown town) =>
        world.Squads.Find(cold.SquadId) is { HomeBuilding: { } building } && WayOut(world, cold, home, town) is { } spot
        && world.Sight.Covers(building.Key, spot.X, spot.Y);

    /// <summary>
    /// The town a home building belongs to (<c>FUN_1400f6c20</c>: its root object's town, else the nearest town): a player-built one's by
    /// <see cref="Construction.TownLookup.KeyOf"/>; a level building its squad's town, whose buildings it was given from, when that town lists it;
    /// else the nearest town (<see cref="Construction.TownLookup.NearestKey"/>).
    /// </summary>
    CampaignTown HomeTown(World world, Squad squad, Meitou.Data.World.TownBuilding home)
    {
        if (world.Buildings.Find(home.Key) is { } site && Construction.TownLookup.TownOf(world, site) is { IsNone: false } built)
            return built;

        bool listed = (uint)squad.Town < (uint)data.Sites.Count && data.Sites[squad.Town].Buildings.Any(b => b.Key == home.Key);
        if (listed) return CampaignTown.OfSite(squad.Town);

        int nearest = Construction.TownLookup.NearestKey(world, home.Position);
        return Construction.TownLookup.TownOfKey(nearest);
    }

    /// <summary>
    /// 106's act-out: the bed system walks the carrier to the bed its search finds and lays the body in (<see cref="BedSystem.PutIn"/>, row 106, a
    /// goal's task); false with no bed.
    /// </summary>
    internal bool StartBed(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan)
    {
        var cold = world.Characters.Cold(ask.Slot)!;
        if (cold.Carrying.IsNone || Beds(world)?.PutIn(world, ask.Slot) is not { } bed) return false;

        _duties.Add(new TownDuty
        {
            Member = ask.Id, Body = cold.Carrying, Faction = cold.Faction, Town = TownOf(world, ask.Slot), Kind = TownDutyKind.Bed, Target = bed.Id,
            Goal = Flat(bed.Position), Chosen = ask.Type, Planned = PlanTarget.OfFixture(bed.Id, bed.Position),
        });
        return true;
    }

    /// <summary>
    /// 243, 131 and 184's act-out: the walk to the plan's store (<paramref name="picked"/>, the one the finder found there) at
    /// <see cref="ErrandMode"/>; false when the store is no longer the plan's.
    /// </summary>
    internal bool StartStoreRun(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan, TownDutyKind kind, (string Id, Vector3 At)? picked)
    {
        if (PlanTargetOf(plan) is not { } target || picked is not var (store, at) || Flat(at) != Flat(target.Position)) return false;

        var cold = world.Characters.Cold(ask.Slot)!;
        var spot = Flat(at);
        _duties.Add(new TownDuty
        {
            Member = ask.Id, Faction = cold.Faction, Town = TownOf(world, ask.Slot), Kind = kind, Target = store, Goal = spot, Chosen = ask.Type,
            Planned = target,
        });
        WalkToStore(world, ask.Slot, store, spot, ErrandMode(cold), ask.Type);
        return true;
    }

    /// <summary>
    /// 212's act-out: the walk to the cage of the plan's prisoner; false when it is no longer caged there or another errand works it.
    /// </summary>
    internal bool StartConfiscate(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan)
    {
        var table = world.Characters;
        if (PlanTargetOf(plan) is not { Character: { } prisoner } target || !table.TryResolveNext(prisoner, out int p) || HasDutyOn(prisoner))
            return false;
        if (table.Cold(p)?.InWhat is not { } cageId || world.Fixtures.Find(cageId) is not { Kind: FixtureKind.Cage } cage || cage.Occupant != prisoner)
            return false;

        var goal = Flat(cage.Position);
        _duties.Add(new TownDuty
        {
            Member = ask.Id, Body = prisoner, Faction = table.Cold(ask.Slot)!.Faction, Town = TownOf(world, ask.Slot), Kind = TownDutyKind.Confiscate,
            Target = cage.Id, Goal = goal, Chosen = ask.Type, Planned = target,
        });
        WalkToCage(world, ask.Slot, cage, SpeedMode.Walk, ask.Type);
        return true;
    }

    /// <summary>
    /// 158 / 283's act-out: the shoo of the plan's stranger (<see cref="StepShoo"/> walks at it); false when it is gone or another errand shoos it.
    /// </summary>
    internal bool StartShoo(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan)
    {
        if (PlanTargetOf(plan) is not { Character: { } stranger } target || !world.Characters.IsAlive(stranger) || HasDutyOn(stranger)) return false;

        _duties.Add(new TownDuty
        {
            Member = ask.Id, Body = stranger, Faction = world.Characters.Cold(ask.Slot)!.Faction, Town = TownOf(world, ask.Slot),
            Kind = TownDutyKind.Shoo, Since = world.GameHours, Chosen = ask.Type, Planned = target,
        });
        return true;
    }

    /// <summary>
    /// 216's act-out (156 into the drawn building): the move to the plan's building in the mode 156's update leaves the mover in, a raid
    /// package's run (<see cref="MoveStart.EnterBuilding"/>), its door bashed first when its way in needs it
    /// (<see cref="LockSystem.BashForErrand"/>); false when the building is no longer the plan's.
    /// </summary>
    internal bool StartRansack(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan, (string Key, string? Door, Vector3 At)? picked)
    {
        if (PlanTargetOf(plan) is not { } target || picked is not var (key, door, at) || Flat(at) != Flat(target.Position)) return false;

        var cold = world.Characters.Cold(ask.Slot)!;
        _locks ??= world.Systems.OfType<LockSystem>().FirstOrDefault();
        if (door is not null) _locks?.BashForErrand(cold, door);

        var goal = Flat(at);
        _duties.Add(new TownDuty
        {
            Member = ask.Id, Faction = cold.Faction, Town = AiSystem.TownAt(data, world, at), Kind = TownDutyKind.Ransack, Target = key, Goal = goal,
            Chosen = ask.Type, Planned = target,
        });
        TaskStart.Walk(world, ask.Slot, goal, MoveStart.EnterBuilding(cold), ask.Type, TaskSource.Goal);
        return true;
    }

    /// <summary>
    /// A town goal ended (serial, <see cref="IDutyGoal.End"/>): its errand goes. Every end, an order's too, leaves a carried body on the shoulder:
    /// the carry link persists whatever happens to the task, and only a put-down task, an unlink or a knock-out release it (docs/game/carry-loot.md
    /// "Lift and put-down timing", <b>Verified</b>). A ransacker's door bash stops.
    /// </summary>
    internal void EndGoal(World world, int slot, CharacterId id, DutyEnd why)
    {
        int k = _duties.FindIndex(d => d.Member == id && d.Chosen != TaskType.None);
        if (k < 0) return;

        var d = _duties[k];
        _duties.RemoveAt(k);
        if (why == DutyEnd.Gone || world.Characters.Cold(slot) is not { } cold) return;

        if (d.Kind == TownDutyKind.Ransack && cold.BashErrand && !cold.BashOrdered && cold.DoorWay is null)
            (cold.Bashing, cold.BashErrand, cold.BashTime) = (null, false, 0);
    }

    #endregion

    #region Town walls and exits

    /// <summary>
    /// The gate test's cache of records, by id (<see cref="Data.World.TownBuildings.IsGate"/>); derived from the data.
    /// </summary>
    readonly Dictionary<string, Data.GameRecord?> _gateFunctions = new(StringComparer.Ordinal);

    /// <summary>
    /// The original's <c>amInsideTownWalls</c> &gt; 0 (docs/game/pathfinding.md "Gate codes"): the point's gate code is a walled region. Where the
    /// codes are not known (no navmesh labelled yet, off the mesh, a headless world) the town's built-up area stands in (<see cref="BuiltUp"/>).
    /// </summary>
    bool InsideWalls(World world, CampaignTown town, Vector3 p) =>
        Locks(world)?.Regions?.CodeAt(p) is { } code and >= 0 ? code > 0 : BuiltUp(world, town, Flat(p));

    /// <summary>
    /// The lock system, resolved on first use (a server's look round resolves it before its workers ask).
    /// </summary>
    LockSystem? Locks(World world) => _locks ??= world.Systems.OfType<LockSystem>().FirstOrDefault();

    /// <summary>
    /// <c>amInsideTownWalls</c> &gt; 0 at a point, whatever town it is in (the context menu's Throw out of town): the gate code where known, else the
    /// built-up area of the town the point is in (<see cref="InsideWalls"/>); outside every town without codes, no. The host asks between ticks.
    /// </summary>
    public bool AmInsideTownWalls(World world, Vector3 p)
    {
        var town = AiSystem.TownAt(data, world, p);
        return Locks(world)?.Regions?.CodeAt(p) is { } code and >= 0 ? code > 0 : !town.IsNone && BuiltUp(world, town, Flat(p));
    }

    /// <summary>
    /// The original's <c>SensoryData::numEnemies</c> &gt; 0 (<see cref="BodySystem.Senses"/>).
    /// </summary>
    static bool SensesEnemy(World world, int slot, CharacterCold c) =>
        world.SystemOf<Combat.CombatSystem>() is { } combat && BodySystem.Senses(world, combat, slot, c).Enemies > 0;

    /// <summary>
    /// <c>Town::hasGates</c> (<see cref="TownExit.HasGates"/>).
    /// </summary>
    bool HasGates(World world, CampaignTown town) => TownExit.HasGates(world, data, town);

    /// <summary>
    /// The intruder finder's stand-in for <c>amInsideTownWalls</c> where the gate codes are unknown (<b>engine reading</b>): a placed town's radius,
    /// a player town's farthest building from its centre. A body put down at the exit point is normally outside it.
    /// </summary>
    bool BuiltUp(World world, CampaignTown town, Vector2 p) => Vector2.Distance(p, Centre(world, town)) <= Reach(world, town);

    /// <summary>
    /// The centre of a town (its site's, else its player town's).
    /// </summary>
    Vector2 Centre(World world, CampaignTown town) => TownExit.Centre(world, data, town);

    /// <summary>
    /// The reach of a town: a placed town's radius, a player town's farthest building from its centre.
    /// </summary>
    float Reach(World world, CampaignTown town)
    {
        if (town.Site >= 0) return data.Sites[town.Site].Radius;
        var centre = Centre(world, town);
        float far = 0;
        foreach (var site in world.Buildings.All)
            if (site.Town == town.PlayerTown) far = MathF.Max(far, Vector2.Distance(centre, Flat(site.Position)));
        return far;
    }

    /// <summary>
    /// Where an intruder is put down: the town's waypoint (<see cref="TownExit"/>, Town vfunc <c>0x38</c>, called by <c>FUN_140335480</c>,
    /// <b>Verified</b>), the same for every carrier. A player town's is found over its sites built or not, ruins left out: a gate outside the
    /// walls, or a wall with an interior.
    /// </summary>
    Vector2 Outside(World world, CampaignTown town) => TownExit.Of(world, data, Locks(world)?.Regions, town, _gateFunctions);

    #endregion

    #region Stores

    /// <summary>
    /// The storage facts of a container's record, by record id (<see cref="StorageFacts"/>). Derived from the data. Filled on first ask from the
    /// planner's workers too (its storage finders' read-only look), so concurrent.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, StorageFacts> _storageRecords = new(StringComparer.Ordinal);

    /// <summary>
    /// Complete player machines holding food at the start of the server's town look, with their resolved site and town key, in registry order.
    /// </summary>
    readonly TownFoodStores _foodStores = new();

    /// <summary>
    /// Whether this pass began with a fresh food list. A failing storage hook can switch itself off mid-pass.
    /// </summary>
    bool _foodPrepared;

    /// <summary>
    /// State 149 gotAFoodItem (<c>FUN_140597e20</c>): a limb in the mouth, or live edible food among its items or in its worn bag.
    /// </summary>
    internal static bool HoldsFood(CharacterCold cold) => FeedSystem.HoldsFood(cold);

    /// <summary>
    /// The nearest store of the town with food in it (<c>BuildingFinder_LootFoodAndStuff</c>, its filter only partly read: buildings with an
    /// inventory holding food): a complete player storage of the town (for a player-faction character's 243 also one in a placed town's bought
    /// house), or a container that is not locked inside the town. Its id and where the member walks. With <paramref name="owner"/> (a player-faction
    /// character's 243) only stores of that faction; for an <paramref name="animal"/> raw food counts too and a store inside another building is
    /// skipped (the finder's animal tests). A store the storage filters refuse <paramref name="asker"/> is skipped
    /// (<see cref="Items.IStorageFilter"/>), and with an owner one rented out to another faction (<see cref="Construction.InnRentals"/>); of the rest,
    /// the one of the highest take priority wins (<see cref="Items.IStoragePriority"/>, engine API), the nearest among equals.
    /// </summary>
    (string Id, Vector2 Spot)? Store(World world, Vector3 at, CampaignTown town, int looter = -1, int owner = -1, bool animal = false,
            RaceData? race = null, CharacterCold? asker = null)
    {
        var here = Flat(at);
        (string, Vector2)? best = null;
        float bestD = float.MaxValue;
        var bestRank = StoragePriority.Forbidden;

        // A player-faction character's 243 also takes the player's storages in a placed town, standing in a house the player owns there (#762).
        if (town.PlayerTown > 0 || town.IsNone || owner >= 0)
        {
            if (_foodPrepared && !world.StorageHooks.Active && _foodStores.Current(world))
            {
                var stores = _foodStores.Candidates(town);
                while (stores.TryTake(out var store))
                {
                    var (m, site, townKey) = store;
                    if (owner >= 0 && site.Owner != owner || animal && site.Parent is not null) continue;
                    if (!InScope(world, town, at, site.Position, townKey)) continue;
                    if (m.Storage is not { } inventory || !HasFood(inventory, animal, race)) continue;

                    Consider(m.Site, site.Position);
                }
            }
            else
            {
                foreach (var m in world.Machines.Inventories)
                {
                    if (m.Storage is not { } inventory || !HasFood(inventory, animal, race)) continue;
                    if (world.Buildings.Find(m.Site) is not { Complete: true } site) continue;
                    if (owner >= 0 && site.Owner != owner || animal && site.Parent is not null) continue;
                    if (!InScope(world, town, at, site.Position, Construction.TownLookup.MemberKey(world.Buildings, site))) continue;

                    Consider(m.Site, site.Position);
                }
            }
        }

        var state = new FoodContainerScan(world, town, at, here, looter, owner, animal, race, asker, best, bestD, bestRank,
            best is not null ? -1 : int.MaxValue);
        if (town.IsNone) world.Fixtures.ForEachContainerNearZone(at.X, at.Z, ref state, VisitFoodContainer);
        else if (AiSystem.TownCircle(data, world, town) is { } area)
        {
            world.Fixtures.ForEachContainerInRange(area.Centre.X, area.Centre.Y, area.Radius, ref state, VisitFoodContainer);
            world.Fixtures.ForEachOutlyingContainer(world, data, ref state, VisitFoodContainer);
        }

        return state.Best;

        void Consider(string id, Vector3 position)
        {
            if (asker?.IsUnreachable(id, world.Tick) == true || owner >= 0 && world.Players.InnRentals.IsBlockedFor(id, owner)) return;

            var spot = Flat(position);
            float d = Vector2.DistanceSquared(here, spot);
            if (Outranks(FoodRank(world, asker, id, d, bestD, bestRank), d, bestD, bestRank) is { } rank)
                (best, bestD, bestRank) = ((id, spot), d, rank);
        }
    }

    /// <summary>
    /// State for scanning spatially indexed containers in <see cref="Store"/> without closure allocations.
    /// </summary>
    struct FoodContainerScan(World world, CampaignTown town, Vector3 at, Vector2 here, int looter, int owner, bool animal, RaceData? race,
        CharacterCold? asker, (string, Vector2)? best, float bestD, StoragePriority bestRank, int bestOrder)
    {
        /// <summary>
        /// Simulation world.
        /// </summary>
        public readonly World World = world;

        /// <summary>
        /// Target town filter.
        /// </summary>
        public readonly CampaignTown Town = town;

        /// <summary>
        /// Searcher world position.
        /// </summary>
        public readonly Vector3 At = at;

        /// <summary>
        /// Searcher 2D position.
        /// </summary>
        public readonly Vector2 Here = here;

        /// <summary>
        /// Looter faction excluded from own containers (-1: none).
        /// </summary>
        public readonly int Looter = looter;

        /// <summary>
        /// Required container owner (-1: any).
        /// </summary>
        public readonly int Owner = owner;

        /// <summary>
        /// Whether searcher is an animal.
        /// </summary>
        public readonly bool Animal = animal;

        /// <summary>
        /// Searcher race for special food.
        /// </summary>
        public readonly RaceData? Race = race;

        /// <summary>
        /// Asking character for storage filters and unreachable checks.
        /// </summary>
        public readonly CharacterCold? Asker = asker;

        /// <summary>
        /// Best store found so far.
        /// </summary>
        public (string, Vector2)? Best = best;

        /// <summary>
        /// Best squared 2D distance found so far.
        /// </summary>
        public float BestD = bestD;

        /// <summary>
        /// Best storage priority rank found so far.
        /// </summary>
        public StoragePriority BestRank = bestRank;

        /// <summary>
        /// Registration order of <see cref="Best"/> (-1 for machines, container index otherwise) for exact tie-breaking.
        /// </summary>
        public int BestOrder = bestOrder;
    }

    /// <summary>
    /// Evaluates one spatially indexed container for <see cref="Store"/>, preserving exact registration-order tie-breaking.
    /// </summary>
    static void VisitFoodContainer(Fixture f, int order, ref FoodContainerScan s)
    {
        if (s.Looter >= 0 && f.Owner == s.Looter || s.Owner >= 0 && f.Owner != s.Owner) return;
        if (f.Lock is { EffectivelyLocked: true }) return;

        var spot = Flat(f.Position);
        float d = Vector2.DistanceSquared(s.Here, spot);
        bool beatsDist = d < s.BestD || d == s.BestD && order < s.BestOrder;
        if (!beatsDist && !s.World.StorageMayOutrank(s.BestRank)) return;

        if (!HasFood(f.Contents!, s.Animal, s.Race) || !InScope(s.World, s.Town, s.At, f)) return;
        if (s.Asker?.IsUnreachable(f.Id, s.World.Tick) == true) return;

        var rank = s.Asker is null ? StoragePriority.Normal : s.World.StorageRank(s.Asker, f.Id, StorageUse.Take, null);
        if (rank == StoragePriority.Forbidden) return;

        if (rank > s.BestRank || rank == s.BestRank && beatsDist)
            (s.Best, s.BestD, s.BestRank, s.BestOrder) = ((f.Id, spot), d, rank, order);
    }

    /// <summary>
    /// Checks the live stacks without allocating a predicate for each inventory.
    /// </summary>
    internal static bool HasFood(Inventory inventory, bool animal, RaceData? race)
    {
        foreach (var item in inventory.Items)
            if (Edible(item, animal, race)) return true;

        return false;
    }

    /// <summary>
    /// How much <paramref name="asker"/> prefers taking food from the store <paramref name="id"/> at squared distance <paramref name="d"/>
    /// (<see cref="World.StorageRank(CharacterCold, string, StorageUse, string?)"/>: Forbidden when a storage filter refuses it); Normal with no
    /// asker. Forbidden, unasked, for a store no nearer than the best while no farther one can outrank it.
    /// </summary>
    static StoragePriority FoodRank(World world, CharacterCold? asker, string id, float d, float bestD, StoragePriority bestRank)
    {
        if (d >= bestD && !world.StorageMayOutrank(bestRank)) return StoragePriority.Forbidden;

        return asker is null ? StoragePriority.Normal : world.StorageRank(asker, id, StorageUse.Take, null);
    }

    /// <summary>
    /// A store's rank when it beats the best so far (a higher priority, or the same and nearer: a tie keeps the first); null when it is forbidden
    /// or does not.
    /// </summary>
    static StoragePriority? Outranks(StoragePriority rank, float d, float bestD, StoragePriority bestRank) =>
        rank != StoragePriority.Forbidden && (rank > bestRank || rank == bestRank && d < bestD) ? rank : null;

    /// <summary>
    /// Whether a store belongs to the food finder's search (<c>FUN_1408cb650</c> over <c>FUN_1409fc540</c>, <b>Verified</b>): in the given town, or,
    /// with no town, within the 3 x 3 zone cells round the looter. A machine's explicit player town takes precedence over its position.
    /// </summary>
    bool InScope(World world, CampaignTown town, Vector3 at, Vector3 position, int playerTown = 0)
    {
        if (town.IsNone) return Data.World.WorldLayout.WithinOneZone(at.X, at.Z, position.X, position.Z);

        return playerTown > 0 ? CampaignTown.OfPlayer(playerTown) == town : AiSystem.TownAt(data, world, position) == town;
    }

    /// <summary>
    /// <see cref="InScope(World, CampaignTown, Vector3, Vector3, int)"/> for a container: by the town of its building
    /// (<see cref="FixtureRegistry.TownOfFixture(World, Fixture)"/>), so one in a house past its town's radius, or in a nest, belongs to it.
    /// </summary>
    static bool InScope(World world, CampaignTown town, Vector3 at, Fixture f) =>
        town.IsNone
            ? Data.World.WorldLayout.WithinOneZone(at.X, at.Z, f.Position.X, f.Position.Z)
            : world.Fixtures.TownOfFixture(world, f) == town;

    /// <summary>
    /// Food the finder looks for (<c>FUN_14042ee50</c>): <c>item function</c> 3, and raw food (15) for an animal or when the race's special food
    /// lists it.
    /// </summary>
    static bool Edible(ItemInstance item, bool animal, RaceData? race = null) =>
        item.IsFood || item.ItemFunction == FeedSystem.RawFoodFunction && (animal || race?.SpecialFood.Contains(item.Record) == true);

    /// <summary>
    /// Whether the member has room for the item <see cref="StepFood"/> would take from the store (<see cref="Inventory.HasRoomFor"/>).
    /// </summary>
    bool FoodFits(World world, string storeId, CharacterCold cold) =>
        StoreInventory(world, storeId) is { } store && cold.Inventory is { } inv
                && store.Items.FirstOrDefault(i => Edible(i, false, cold.Race)) is { } item && inv.HasRoomFor(item);

    /// <summary>
    /// The inventory of a store: a machine's storage, else a fixture's contents.
    /// </summary>
    Inventory? StoreInventory(World world, string id) => world.Machines.Find(id)?.Storage ?? world.Fixtures.Find(id)?.Contents;

    /// <summary>
    /// What state 121 CARRYING_EXCESS_LOOT counts (<c>FUN_14059b7b0</c>): the items of the character's inventory and worn backpack that are stolen
    /// for it (<c>FUN_14079e550</c>, docs/game/carry-loot.md "Stolen ownership"); none for a lawless holder (the predicate's own exemption). The
    /// worn backpack itself is not listed (its section is a container slot, <c>FUN_140749720</c>); a bag lying in a grid is, as one item: what it
    /// holds is not. <b>Verified</b>.
    /// </summary>
    public static IEnumerable<ItemInstance> LootOf(World world, CharacterCold c)
    {
        if (c.Inventory is not { } inv || world.SystemOf<Crime.CrimeSystem>()?.Factions.Lawless(c.Faction) == true)
            yield break;

        var worn = inv.Backpack;
        foreach (var item in inv.Items)
            if (item != worn && item.IsStolenFor(c.Faction, null)) yield return item;
        if (worn?.Contents is not { } bag) yield break;

        foreach (var item in bag.Items)
            if (item.IsStolenFor(c.Faction, null)) yield return item;
    }

    /// <summary>
    /// State 121 CARRYING_EXCESS_LOOT (<see cref="LootOf"/>).
    /// </summary>
    public static bool CarriesLoot(World world, CharacterCold c) => LootOf(world, c).Any();

    /// <summary>
    /// Whether a fixture is a store, with the item type and the items it is limited to (cached by record; any thread).
    /// </summary>
    StorageFacts StorageOf(Fixture f) => _storageRecords.GetOrAdd(f.RecordId, static (id, self) => self.FactsOf(id), this);

    /// <summary>
    /// The storage facts of record <paramref name="id"/> (<see cref="_storageRecords"/>). Its functionality is looked up without the shared gate
    /// cache, which only the serial phases fill.
    /// </summary>
    StorageFacts FactsOf(string id)
    {
        var record = data.Db.Find(id);
        var functions = new Dictionary<string, Data.GameRecord?>(StringComparer.Ordinal);
        int function = record is null ? -1 : Data.World.TownBuildings.FunctionOf(data.Db, record, functions)?.GetInt("function") ?? -1;
        if (function is not (Data.World.TownBuildings.ResourceStorageFunction or Data.World.TownBuildings.GeneralStorageFunction))
            return new StorageFacts(false, false, Data.Fcs.FcsRecordType.Item, []);

        var type = (Data.Fcs.FcsRecordType)record!.GetInt("itemtype limit", (int)Data.Fcs.FcsRecordType.Item);
        string[] limit = [.. Data.Gameplay.Construction.MachineData.Limits(data.Db, record).Select(r => r.TargetStringId)];
        return new StorageFacts(true, function == Data.World.TownBuildings.GeneralStorageFunction, type, limit);
    }

    /// <summary>
    /// Whether a container's record takes <paramref name="item"/> at all: it is a store, the item lies in a carrier's grid
    /// (<see cref="ProductionSystem.InGrid"/>), and its type and the store's list allow it.
    /// </summary>
    bool Accepts(Fixture f, ItemInstance item)
    {
        var facts = StorageOf(f);
        return facts.Storage && f.Contents is not null && ProductionSystem.InGrid(item) && facts.Lists(item);
    }

    /// <summary>
    /// Whether 184 Ditching loot's finder puts <paramref name="item"/> in the container (<c>FUN_14059b040</c> asks each candidate's slot
    /// <c>0x4a0</c>, <b>Verified</b>): a function 2 store is a <c>StorageBuilding</c> (<see cref="Takes"/>); a function 13 one is a plain
    /// <c>UseableStuff</c> (<c>FUN_140296ee0</c>), whose inventory takes any item it has room for as the player's hand does
    /// (<see cref="Data.Gameplay.Construction.MachineData.InventoryTakes"/>), so a Secure Wooden Chest (ITEM) takes armour (#1713). What of the
    /// worn gear goes in: <see cref="ProductionSystem.MovesLoot"/>.
    /// </summary>
    bool TakesLoot(Fixture f, ItemInstance item)
    {
        var facts = StorageOf(f);
        if (!facts.Storage || f.Contents is not { } store || !ProductionSystem.MovesLoot(item, facts.General, facts.Type)) return false;

        return (facts.General ? Data.Gameplay.Construction.MachineData.InventoryTakes(facts.Type, item.Type) : facts.Lists(item))
            && store.HasRoomIn("main", item);
    }

    /// <summary>
    /// Whether the store has room for any carried item under this finder's rules.
    /// </summary>
    static bool StoresAny(Machine machine, List<ItemInstance> carried, bool loot)
    {
        foreach (var item in carried)
        {
            if (Stores(machine, item, loot)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a player town's storage machine takes the loose stack: 184's acceptance (<see cref="ProductionSystem.StoresLoot"/>) for
    /// <paramref name="loot"/>, else the storage finder's (<see cref="ProductionSystem.Stores"/>), which reaches only a function 2 store
    /// (<see cref="Data.Gameplay.Construction.MachineData.IsStorageBuilding"/>).
    /// </summary>
    static bool Stores(Machine m, ItemInstance item, bool loot) =>
        loot ? ProductionSystem.StoresLoot(m, item) : m.Data.IsStorageBuilding && ProductionSystem.Stores(m, item);

    /// <summary>
    /// A container takes a loose stack (<c>StorageBuilding</c> slot 0x4a0, <c>FUN_1402988c0</c>, <b>Observed</b>): its <c>itemtype limit</c> and
    /// <c>limit inventory</c> list allow the item (<see cref="StorageFacts.Lists"/>) and there is room (a stack of it with space, or a free cell).
    /// Same test as <see cref="Production.ProductionSystem.Stores"/> for a machine; a building shop's stock containers hold its goods, so
    /// what goes into one is for sale. Never a function 13 store: the finders that ask it (the storage pick <c>FUN_14059acd0</c>, the ditch finder
    /// <c>FUN_1405a59a0</c>, the fetch count <c>FUN_140356db0</c>) cast each building through vfunc <c>0x2f8</c>, null for a plain
    /// <c>UseableStuff</c> (<c>FUN_1402adb10</c>, <b>Verified</b>), so a Secure Wooden Chest or a barrel is no candidate.
    /// </summary>
    internal bool Takes(Fixture f, ItemInstance item)
    {
        if (StorageOf(f).General || !Accepts(f, item)) return false;

        // The stacking rule the put follows (Inventory.SameStack), so a container chosen for a stack always takes some of it.
        return f.Contents!.HasRoomIn("main", item);
    }

    /// <summary>
    /// 184 Ditching loot's finder (<c>FUN_14059b040</c>, <b>Verified</b>): with stolen goods carried and a current town, the storage buildings
    /// (functions 2 and 13) that take one of them, the nearest by squared 3D distance within
    /// <see cref="Production.ProductionSystem.JobRangeSq"/> (the default ROAM_FAR bound); its id (a player town's machine, else a container's
    /// fixture) and where the member walks. A member with a home building standing in a TOWN-type town reads that building's storages (any owner);
    /// otherwise the current town's, owned by the member's faction alone, so a slaver passing through a town leaves its storages alone.
    /// </summary>
    internal (string Id, Vector2 Spot)? StashStore(World world, Squad squad, CharacterCold cold, Vector3 at, CampaignTown town)
            => StoreFor(world, squad, cold, at, town, [.. LootOf(world, cold)], register: true, loot: true);

    /// <summary>
    /// The storage <see cref="StashStore"/>'s search finds for <paramref name="carried"/> (any carried items), among those the storage filters let
    /// the member put them in (<see cref="Items.IStorageFilter"/>); <paramref name="register"/> false is a read-only look (the planner's finder, run
    /// on a worker). <paramref name="loot"/>: 184's acceptance (<see cref="TakesLoot"/>), else the storage finder's (<see cref="Takes"/>).
    /// </summary>
    (string Id, Vector2 Spot)? StoreFor(World world, Squad squad, CharacterCold cold, Vector3 at, CampaignTown town, List<ItemInstance> carried,
            bool register, bool loot)
    {
        if (carried.Count == 0) return null;
        var (home, search) = StoreSearch(world, squad, cold, town, loot);
        if (register && search.Site >= 0) world.Fixtures.RegisterSite(world, data, search.Site);
        string? record = world.StorageHooks.Active ? Items.StorageHooks.OneRecord(carried) : null;
        (string, Vector2)? best = null;
        float bestD = float.MaxValue;
        var bestRank = StoragePriority.Forbidden;
        if (home is not null || search.PlayerTown > 0)
        {
            foreach (var m in home is null ? _foodStores.StorageFor(world, search.PlayerTown) : world.Machines.Stores)
            {
                if (Vector3.DistanceSquared(at, m.Position) > Production.ProductionSystem.JobRangeSq) continue;
                if (world.Buildings.Find(m.Site) is not { Complete: true } site) continue;
                if (home is null
                        ? Construction.TownLookup.MemberKey(world.Buildings, site) != search.PlayerTown || !StoreOwner(world, cold, site.Owner, loot)
                        : !AiSystem.PlacedIn(world, site, home))
                    continue;

                float d = Vector3.DistanceSquared(at, site.Position);
                if (d > Production.ProductionSystem.JobRangeSq || d >= bestD && !world.StorageMayOutrank(bestRank)) continue;
                if (!StoresAny(m, carried, loot)) continue;

                var rank = world.StorageRank(cold, m.Site, StorageUse.Put, record);
                if (Outranks(rank, d, bestD, bestRank) is { } better) (best, bestD, bestRank) = ((m.Site, Flat(site.Position)), d, better);
            }
        }

        var scan = new StashContainerScan(this, world, cold, at, search, carried, home, loot, record, best, bestD, bestRank,
            best is not null ? -1 : int.MaxValue);
        world.Fixtures.ForEachContainerInRange(at.X, at.Z, MathF.Sqrt(Production.ProductionSystem.JobRangeSq), ref scan, VisitStashContainer);
        return scan.Best;
    }

    /// <summary>
    /// State for scanning spatially indexed containers in <see cref="StoreFor"/> without closure allocations.
    /// </summary>
    struct StashContainerScan(TownDutySystem self, World world, CharacterCold cold, Vector3 at, CampaignTown search, List<ItemInstance> carried,
        string? home, bool loot, string? record, (string, Vector2)? best, float bestD, StoragePriority bestRank, int bestOrder)
    {
        /// <summary>
        /// Owning duty system.
        /// </summary>
        public readonly TownDutySystem Self = self;

        /// <summary>
        /// Simulation world.
        /// </summary>
        public readonly World World = world;

        /// <summary>
        /// Storing character.
        /// </summary>
        public readonly CharacterCold Cold = cold;

        /// <summary>
        /// Storing character world position.
        /// </summary>
        public readonly Vector3 At = at;

        /// <summary>
        /// Town being searched.
        /// </summary>
        public readonly CampaignTown Search = search;

        /// <summary>
        /// Items to store.
        /// </summary>
        public readonly List<ItemInstance> Carried = carried;

        /// <summary>
        /// The home building whose storages alone are searched, whoever owns them; null: the town's.
        /// </summary>
        public readonly string? Home = home;

        /// <summary>
        /// Whether using 184 loot acceptance rules.
        /// </summary>
        public readonly bool Loot = loot;

        /// <summary>
        /// Single item record for storage hooks, if any.
        /// </summary>
        public readonly string? Record = record;

        /// <summary>
        /// Best store found so far.
        /// </summary>
        public (string, Vector2)? Best = best;

        /// <summary>
        /// Best squared 3D distance found so far.
        /// </summary>
        public float BestD = bestD;

        /// <summary>
        /// Best storage priority rank found so far.
        /// </summary>
        public StoragePriority BestRank = bestRank;

        /// <summary>
        /// Registration order of <see cref="Best"/> (-1 for machines, container index otherwise) for exact tie-breaking.
        /// </summary>
        public int BestOrder = bestOrder;
    }

    /// <summary>
    /// Evaluates one spatially indexed container for <see cref="StoreFor"/>, preserving exact registration-order tie-breaking.
    /// </summary>
    static void VisitStashContainer(Fixture f, int order, ref StashContainerScan s)
    {
        if (s.Home is { } home ? f.Building != home : !StoreOwner(s.World, s.Cold, f.Owner, s.Loot)) return;

        float d = Vector3.DistanceSquared(s.At, f.Position);
        if (d > Production.ProductionSystem.JobRangeSq) return;

        bool beatsDist = d < s.BestD || d == s.BestD && order < s.BestOrder;
        if (!beatsDist && !s.World.StorageMayOutrank(s.BestRank)) return;
        if (s.Home is null && s.World.Fixtures.TownOfFixture(s.World, f) != s.Search) return;

        bool accepts = false;
        for (int i = 0; i < s.Carried.Count; i++)
        {
            if (s.Loot ? s.Self.TakesLoot(f, s.Carried[i]) : s.Self.Takes(f, s.Carried[i]))
            {
                accepts = true;
                break;
            }
        }

        if (!accepts) return;

        var rank = s.World.StorageRank(s.Cold, f.Id, StorageUse.Put, s.Record);
        if (rank == StoragePriority.Forbidden) return;

        if (rank > s.BestRank || rank == s.BestRank && beatsDist)
            (s.Best, s.BestD, s.BestRank, s.BestOrder) = ((f.Id, Flat(f.Position)), d, rank, order);
    }

    /// <summary>
    /// Whether <see cref="StoreFor"/> may use a storage of faction <paramref name="owner"/>: for 184 (<paramref name="loot"/>) the character's own
    /// alone, else the storage finder's test (<see cref="Production.ProductionSystem.FinderOwns"/>).
    /// </summary>
    static bool StoreOwner(World world, CharacterCold cold, int owner, bool loot) =>
        loot ? owner == cold.Faction : Production.ProductionSystem.FinderOwns(world, cold, owner);

    /// <summary>
    /// What <see cref="StoreFor"/> searches for a member standing in <paramref name="town"/>: that town's storages, or for 184
    /// (<paramref name="loot"/>) those in the home building its Ownerships name (<c>Building::findAllFurnitureWithFunction</c> <c>FUN_1408ca520</c>
    /// on <c>+0x38</c>, <b>Verified</b>; the player faction's for one of its characters, else its squad's) when it has one and stands in a
    /// TOWN-type town. Search is the town whose fixtures the search needs registered: with a home, the home's.
    /// </summary>
    (string? Home, CampaignTown Search) StoreSearch(World world, Squad squad, CharacterCold cold, CampaignTown town, bool loot)
    {
        if (!loot || town.Site < 0 || data.Sites[town.Site].Town.Type != Data.Gameplay.TownType.Town) return (null, town);

        string? home = world.Players.Of(cold.Faction) is { } side ? side.Home : Crime.CrimeSystem.HomeKey(squad);
        if (home is null) return (null, town);

        var at = world.Fixtures.LevelTownOf(home);
        if (at.IsNone) at = squad.Town >= 0 ? CampaignTown.OfSite(squad.Town) : town;   // a home not registered yet, or a placed one

        return (home, at);
    }

    #endregion

    #region Errands

    /// <summary>
    /// The row the errand no goal holds walks on (<see cref="TaskStart.Walk(World, int, Vector2, byte, TaskType, TaskSource)"/>): 114's, for the ditch
    /// of its plan's step. A fight may interrupt its walk; the errand waits for the fight's end and walks on (<see cref="Ai.AiSystem"/>'s pre-emption).
    /// </summary>
    const TaskType DitchRow = TaskType.GetRidOfResourcesInMyInventory;

    /// <summary>
    /// Whether the character walks its ditch errand now (its plan's ditch step, <see cref="StartRequestedDitches"/>): the AI waits for it.
    /// </summary>
    internal static bool Ditches(in CharacterHot n, CharacterCold cold) =>
        n.Task == (byte)CharacterTask.GoTo && cold.Running is { Source: TaskSource.Goal } run && run.Row == DitchRow;

    /// <summary>
    /// The row a fetch's walk to its storage acts out: 92 Collecting resource, the plan's step.
    /// </summary>
    const TaskType FetchRow = TaskType.CollectOutputResource;

    /// <summary>
    /// Whether the character runs its fetch errand's task now (<see cref="StartRequestedFetches"/>): the walk to a storage, or a loose item's pick-up
    /// (row 3, while <see cref="CharacterCold.PickingUpItem"/> is set). The AI waits for it.
    /// </summary>
    internal static bool Fetches(in CharacterHot n, CharacterCold cold) => cold.Running is { Source: TaskSource.Goal } run
        && (run.Row == FetchRow && n.Task == (byte)CharacterTask.GoTo || run.Row == TaskType.Pickup && cold.PickingUpItem is not null);

    /// <summary>
    /// The mode 224 carries a body out of its home in: its update sets the mover of a character of no player faction to walk
    /// (<c>FUN_1403355e0</c>, <b>Verified</b>), and <see cref="MovementSystem.CarriesOutAtWalk"/> keeps it from the carrier's raise to a jog. 274
    /// has an update of its own, which runs (<see cref="MoveStart.ThrowOut"/>).
    /// </summary>
    const byte CarryOutMode = SpeedMode.Walk;

    /// <summary>
    /// Whether a walk's row is the errand's that no goal holds (<see cref="DitchRow"/>): a fight may interrupt it.
    /// </summary>
    internal static bool IsErrandRow(TaskType row) => row == DitchRow;

    /// <summary>
    /// The row an errand's walks act out: its goal's (the goal's row is its act-out's, <see cref="TaskSource.Goal"/>), else the ditch's.
    /// </summary>
    static TaskType RowFor(TownDuty d) => d.Chosen != TaskType.None ? d.Chosen : DitchRow;

    /// <summary>
    /// One tick of an errand; false when it is over. A goal's act-out goes on only while its goal holds the member (<see cref="DutyGoals.Runs"/>):
    /// a fight, an order on its body, an order or another goal ends the goal, whose end drops the errand (<see cref="EndGoal"/>). A ditch goes on only
    /// while its plan's step runs (<see cref="AiSystem.RunsDitchStep"/>): another goal the AI chose ends it.
    /// </summary>
    bool Step(World world, TownDuty d)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(d.Member, out int g) || table.Cold(g) is not { Medical.Incapacitated: false } gc)
            return End(world, d);

        if (d.Chosen != TaskType.None)
        {
            if (_goalDuties?.Runs(world, g, d.Chosen) != true) return true;
        }
        else if (d.Kind == TownDutyKind.Ditch && !AiSystem.RunsDitchStep(gc))
            return End(world, d);
        else if (d.Kind == TownDutyKind.Fetch && !AiSystem.RunsFetchStep(gc))
            return End(world, d);
        else if (ErrandWaits(gc) is { } waits)
            return waits || End(world, d);

        if (d.Kind == TownDutyKind.Fetch) return StepFetch(world, d, g, gc);
        if (d.Kind is TownDutyKind.Food or TownDutyKind.LootFood) return StepFood(world, d, g, gc);
        if (d.Kind is TownDutyKind.Stash or TownDutyKind.Ditch) return StepStash(world, d, g, gc);
        if (d.Kind == TownDutyKind.Confiscate) return StepConfiscate(world, d, g, gc);
        if (d.Kind == TownDutyKind.Shoo) return StepShoo(world, d, g, gc);
        if (d.Kind == TownDutyKind.Ransack) return StepRansack(world, d, g);

        return StepBody(world, d, g, gc);
    }

    /// <summary>
    /// An errand no goal holds over a fight or an order on its body: true while it waits for a fight to be over (a reaction; its walks would end
    /// it, as a new task drops the fight task), false when it ends (a stumble or a get-up plans the AI anew); null when it steps on.
    /// </summary>
    static bool? ErrandWaits(CharacterCold gc)
    {
        if (gc.InCombat) return true;

        return PlayerOrders.BodyHolds(gc) ? false : null;
    }

    /// <summary>
    /// One tick of a body's errand: a lift (<see cref="StepLift"/>), else the carried body's walk (to a bed, a cage, a disposal, or out); over once
    /// the body is gone or caged (a corpse lift takes its body out of a cage, <see cref="StartLift"/>), or the member no longer carries it (fought
    /// off, pushed away).
    /// </summary>
    bool StepBody(World world, TownDuty d, int g, CharacterCold gc)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(d.Body, out int b) || table.Cold(b) is not { Medical: not null } body
            || body.IsImprisoned && d.Kind != TownDutyKind.CorpseLift)
        {
            carry.LetGo(world, g);
            return End(world, d);
        }

        if (d.Kind is TownDutyKind.Lift or TownDutyKind.HomeLift or TownDutyKind.CorpseLift) return StepLift(world, d, g, gc);
        if (gc.Carrying != d.Body) return End(world, d);

        return d.Kind switch
        {
            TownDutyKind.Bed => Beds(world)?.PuttingIn(d.Member) == true,
            TownDutyKind.Cage => StepCage(world, d, g, b),
            TownDutyKind.Corpse => StepCorpse(world, d, g),
            _ => StepOut(world, d, g),
        };
    }

    /// <summary>
    /// One tick of a lift (273, 223, 138, 137's corpse): over once the pick-up is (the body on the shoulder, or fought off or pushed away: the
    /// carried body's goals take it on); a lift whose body no path reaches (<see cref="CarrySystem.LiftWalkFails"/>) is a lost walk on the body
    /// (<see cref="Lost"/>). The walk has no time limit: <c>Task_LiftSomething</c> times only its clip (<c>FUN_140354ff0</c>, <b>Verified</b>).
    /// </summary>
    bool StepLift(World world, TownDuty d, int g, CharacterCold gc)
    {
        if (world.Characters.Next[g].Task != (byte)CharacterTask.PickUp) return End(world, d);
        if (gc.LiftTime >= 0) return true;

        return !carry.LiftWalkFails(world, g) || Lost(world, d, g, IgnoreKey.Of(d.Body));
    }

    /// <summary>
    /// One tick of 224 or 274's walk. The task's update (<c>FUN_1403356e0</c>, <b>Verified</b>) does nothing while the carrier moves and lets the
    /// body go (<see cref="LetGo"/>) once the movement says the walk is over (<c>CharMovement</c> slot 12 <c>FUN_14065edb0</c>: no path, or the path
    /// followed to its end), wherever that is. A walk whose path failed is the plan step's lost walk (<c>FUN_14050d970</c>: a failed mover away
    /// from the step's place, <c>isAtLocation</c> <c>FUN_1405a2450</c>: within 12 flat), with no target (the rows have none, <see cref="Lost"/>),
    /// the body kept on the shoulder. Engine choice: one that failed within 12 of its point lets go at once (the update's 5 minutes standing are
    /// not kept).
    /// </summary>
    bool StepOut(World world, TownDuty d, int g)
    {
        ref var gn = ref world.Characters.Next[g];
        if (gn.Task == (byte)CharacterTask.GoTo) return true;

        bool failed = world.Characters.Cold(g)!.WalkEnd == WalkEnd.Failed;
        return failed && !AtPoint(gn.Position, d.Goal) ? Lost(world, d, g, null) : LetGo(world, d, g);
    }

    /// <summary>
    /// 184 and 114 at their storage (row 93 Filling machine, <c>FUN_140344510</c>, <b>Verified</b>: a target with no production component is a
    /// storage that takes the carried items): for 184 every stolen item the storage takes (engine choice: what list A <c>!121</c> asks for), for 114
    /// what the finder's collection lists (<see cref="Production.ProductionSystem.Ditchable"/>), whole stacks while there is room; what does not fit
    /// stays carried.
    /// </summary>
    bool StepStash(World world, TownDuty d, int g, CharacterCold gc)
    {
        var table = world.Characters;
        ref var gn = ref table.Next[g];
        var machine = d.Target is { } id ? world.Machines.Find(id) : null;
        var box = d.Target is { } fid && machine is null ? world.Fixtures.Find(fid) : null;
        var store = machine?.Storage ?? box?.Contents;
        if (store is null || gc.Inventory is not { } inv) return End(world, d);
        if (AtStore(world, gn, d.Target!))
        {
            TaskStart.Stand(table, g);
            StashHere(world, d.Kind == TownDutyKind.Ditch, gc, inv, machine, box, store, gn.Position);
            return End(world, d);
        }

        // A walk that ends short puts the store on the ignore map (20 s) the finders skip (FUN_1405b0290 in FUN_1408dac20).
        return gn.Task == (byte)CharacterTask.GoTo || Lost(world, d, g, TargetKey(d));
    }

    /// <summary>
    /// One tick of a fetch: a loose item's while its pick-up runs (<see cref="Items.PickUps.PickUpWorkers"/> walks and takes it); a storage's walk,
    /// and on arrival the take (<see cref="TakeAt"/>). Over with the item taken (the AI plans on), else failed (<see cref="FetchFailed"/>).
    /// </summary>
    bool StepFetch(World world, TownDuty d, int g, CharacterCold gc)
    {
        var table = world.Characters;
        if (d.Item >= 0)
        {
            if (gc.PickingUpItem == d.Item) return true;

            var left = world.GroundItems.Find(d.Item);
            if (left is null && Production.ProductionSystem.Carries(gc, d.Record!)) return FetchTaken(world, d, gc);

            bool lost = left is not null && !Items.PickUps.InReach(table.Next[g].Position, left.Position);
            return FetchFailed(world, d, gc, lost);
        }

        ref var gn = ref table.Next[g];
        if (d.Target is not { } id || !AtStore(world, gn, id))
            return gn.Task == (byte)CharacterTask.GoTo || FetchFailed(world, d, gc, lost: true);

        TaskStart.Stand(table, g);
        return TakeAt(world, d, gc, gn.Position) > 0 ? FetchTaken(world, d, gc) : FetchFailed(world, d, gc, lost: false);
    }

    /// <summary>
    /// A fetch that took its item: the task ends by itself, so the plan goes on to its next step (the walk to the machine), as the original's
    /// queue moves on when a task ends (<see cref="AiSystem.FetchDone"/>). False, for the step.
    /// </summary>
    static bool FetchTaken(World world, TownDuty d, CharacterCold gc)
    {
        AiSystem.FetchDone(gc);
        return End(world, d);
    }

    /// <summary>
    /// A fetch's take at its storage (<see cref="Production.FillDemand.TakeStored"/>, <c>Task_EmptyMachine</c> with flag 0):
    /// the first record the storage lists that the town wants, up to that count, whatever the machine the plan fills next needs; the units moved.
    /// </summary>
    int TakeAt(World world, TownDuty d, CharacterCold gc, Vector3 at)
    {
        if (d.Target is not { } id || StoreInventory(world, id) is not { } store || gc.Inventory is not { } inv) return 0;

        var machine = world.Machines.Find(id);
        string record = machine?.Data.Id ?? world.Fixtures.Find(id)?.RecordId ?? "";
        int taken = Production.FillDemand.TakeStored(world, data, gc, at, store, id, record, inv);
        if (taken > 0 && machine is not null) world.Machines.Touch();
        return taken;
    }

    /// <summary>
    /// A fetch that took nothing: the source emptied or taken by another, no room, or its walk ended short. As <c>Task_EmptyMachine</c>'s and
    /// <c>Task_Pickup</c>'s failed flag (<c>AITaskSytem</c> <c>+0x26d</c>, <c>FUN_14001953d</c>, <b>Verified</b>) its handler <c>FUN_14050d080</c>
    /// asks a replan (<see cref="AiMind.AskReplan"/>); a walk that ended short also puts the source in the ignore map for 20 s
    /// (<c>FUN_14050d970</c>), which the finder reads for loose items only (<see cref="Items.LooseSource.Nearest"/>). False, for the step.
    /// </summary>
    bool FetchFailed(World world, TownDuty d, CharacterCold gc, bool lost)
    {
        IgnoreKey? key = d.Item >= 0 ? new IgnoreKey(Items.LooseSource.Key(d.Item), default) : TargetKey(d);
        long until = world.Tick + (long)MathF.Ceiling(Construction.ConstructionSystem.UnreachableSeconds / world.TickSeconds);
        if (lost && key is { } k) gc.Ignore(k, until);

        End(world, d);
        gc.Ai?.AskReplan();
        return false;
    }

    /// <summary>
    /// The errand's member at its store puts the items in, whole stacks while there is room: for a ditch (<paramref name="ditch"/>) what the
    /// ditch's collection lists, else its loot. What goes into a building shop's stock container is for sale: the shop's stock is what the home's
    /// containers hold (docs/game/economy.md "Building shops"), and the ditch finder takes a shop's storages as any other. Loot it wore
    /// comes off, only once the store has room for it.
    /// </summary>
    void StashHere(World world, bool ditch, CharacterCold gc, Inventory inv, Production.Machine? machine, Fixture? box, Inventory store, Vector3 at)
    {
        var carried = ditch ? Production.ProductionSystem.Ditchable(world, gc, inv) : LootOf(world, gc);
        bool undressed = false;
        foreach (var item in carried.Where(i => PutsIn(machine, box, i, loot: !ditch)).ToList())
        {
            if (!PutsIn(machine, box, item, loot: !ditch)) continue;   // the items before it took the room

            undressed |= !InventoryCommands.IsGridSection(item.Section);
            inv.Remove(item);
            if (store.Add(item)) continue;
            if (!inv.Add(item)) world.GroundItems.Drop(item, at, 0);
            break;
        }

        if (undressed) _assembly.RefreshEquipment(gc);
        if (machine is not null) world.Machines.Touch();
    }

    /// <summary>
    /// Whether the errand's store takes the carried stack: 184's acceptance for a stash (<paramref name="loot"/>), the storage finder's for a ditch.
    /// </summary>
    bool PutsIn(Machine? machine, Fixture? box, ItemInstance item, bool loot) =>
        machine is not null ? Stores(machine, item, loot)
            : loot ? TakesLoot(box!, item)
            : Takes(box!, item);

    /// <summary>
    /// One tick of the cage errand (112 / 281, then 108): the carrier walks onto the cage's floor (<see cref="WalkToCage"/>) and locks the body up
    /// there. A cage gone or taken, or a walk that ends short (a lost walk: the cage is ignored for 20 s, <see cref="Lost"/>), ends it with the body
    /// on the shoulder: the carrier's next choice takes it on. The goal's desire drop is the chooser's (another goal displaces it).
    /// </summary>
    bool StepCage(World world, TownDuty d, int g, int b)
    {
        var table = world.Characters;
        ref var gn = ref table.Next[g];
        var cage = d.Target is { } id ? world.Fixtures.Find(id) : null;
        if (cage is null || !FixtureRegistry.IsFree(table, cage)) return End(world, d);

        bool walking = gn.Task == (byte)CharacterTask.GoTo;
        if (world.Fixtures.AtCage(cage, gn.Position, walking, world.Walkability)) return LockUp(world, d, g, b, cage);

        return walking || Lost(world, d, g, TargetKey(d));
    }

    /// <summary>
    /// At the cage: the body goes in with the put-in's sentence; every put-in by this task makes the captive's squad remember the putter as captor,
    /// sends the relation event and then the bounty claim (<c>FUN_140358670</c>).
    /// </summary>
    bool LockUp(World world, TownDuty d, int g, int b, Fixture cage)
    {
        var table = world.Characters;
        TaskStart.Stand(table, g);
        carry.LetGo(world, g);
        if (!world.Fixtures.Imprison(world, d.Body, cage, data.Bodies.Constants.PrisonTime, d.Member))
            return End(world, d);

        Deeds?.Caged(world, g, b);
        Arrests?.Claim(world, g, d.Body, cage);
        if (table.Cold(b) is { IsPlayer: true } body)
            world.PostAbout(body,
                Loc.Tr("{1} has been locked in a cage by {2}", world.ShownName(body, ShownPlace.Notice), World.ShownName(data.FactionRecord(d.Faction))));
        return End(world, d);
    }

    /// <summary>
    /// The walk to a cage, onto its floor (<see cref="MovementSystem.GoToFloor"/>): a flat goal would end under a cage on an upper storey, out of
    /// <see cref="FixtureRegistry.AtCage"/>'s height.
    /// </summary>
    static void WalkToCage(World world, int g, Fixture cage, byte speed, TaskType row) =>
        TaskStart.Walk(world, g, FixtureRegistry.CageApproach(world, g, cage), speed, row, TaskSource.Goal);

    /// <summary>
    /// 224 and 274 at the end of their walk: the body is let go where the carrier stands, without the put-down task and its knock-out (their update
    /// <c>FUN_1403356e0</c> calls the unlink <c>FUN_1405ce1e0</c>, <b>Verified</b>; <b>Observed</b>, original 1.0.65, #1024: a body that came round
    /// on the shoulder stayed conscious where it was dropped at the exit).
    /// </summary>
    bool LetGo(World world, TownDuty d, int g)
    {
        carry.LetGo(world, g);
        return End(world, d);
    }

    /// <summary>
    /// The errand's walk ended short of its place (or its lift found no path): as the original's plan step answers a running step whose mover is
    /// idle away from its target (<c>FUN_14050d970</c>, <b>Verified</b>), the target goes into the member's ignore map for 20 s and the goal ends
    /// for a replan (<see cref="DutyGoals.LostWalk"/>; no tries, no back-off). The errand no goal holds (a ditch) marks its
    /// target the same way and ends. A carried body stays on the shoulder. False, for the step.
    /// </summary>
    bool Lost(World world, TownDuty d, int g, IgnoreKey? key)
    {
        if (d.Chosen != TaskType.None) _goalDuties?.LostWalk(world, g, d.Chosen, key);
        else if (key is { } k && world.Characters.Cold(g) is { } cold)
            cold.Ignore(k, world.Tick + (long)MathF.Ceiling(Construction.ConstructionSystem.UnreachableSeconds / world.TickSeconds));

        return End(world, d);
    }

    /// <summary>
    /// The ignore-map key of the errand's fixture or store (<see cref="TownDuty.Target"/>); none without one.
    /// </summary>
    static IgnoreKey? TargetKey(TownDuty d) => d.Target is { } id ? new IgnoreKey(id, default) : null;

    /// <summary>
    /// An order takes the member (<see cref="IDutyRelease"/>): each errand no goal holds that it runs ends (a goal's errand ends with its goal,
    /// <see cref="EndGoal"/>).
    /// </summary>
    void IDutyRelease.ReleaseForOrder(World world, int slot)
    {
        var id = world.Characters.IdOf(slot);
        for (int k = _duties.Count - 1; k >= 0; k--)
        {
            var d = _duties[k];
            if (d.Member != id || d.Chosen != TaskType.None) continue;

            End(world, d);
            _duties.RemoveAt(k);
        }
    }

    /// <summary>
    /// Ends an errand (false, for the step): a ditch's member plans again (its walk stands only while it is still the ditch's); a goal's is done by
    /// <see cref="Finish"/>, which stops what is left of its act-out.
    /// </summary>
    static bool End(World world, TownDuty d)
    {
        if (d.Chosen != TaskType.None) return false;

        var table = world.Characters;
        if (!table.TryResolveNext(d.Member, out int g) || table.Cold(g) is not { } gc) return false;

        // the plan's step 93 or 92 is done: the planner asks again with the inventory as it is now
        bool walks = d.Kind == TownDutyKind.Fetch ? Fetches(table.Next[g], gc) : Ditches(table.Next[g], gc);
        if (walks) TaskStart.Stand(table, g);
        if (gc.Ai is { } mind) mind.Replan = true;
        return false;
    }

    #endregion

    #region Corpse disposal

    /// <summary>
    /// The disposals the finder offers, gathered once per look period.
    /// </summary>
    CorpseMachineCache? _disposals;

    /// <summary>
    /// 137's finder (<c>FUN_1408d1090</c>, <b>Verified</b>: 1.0 when <see cref="CorpseDisposal.Find"/> finds a disposal, else 0): the disposal the
    /// member in slot <paramref name="g"/> takes a body to, leaving out one it cannot get to (its path-failure list, 20 s) and one whose operator
    /// places other errands hold (the squad blackboard's claims, <c>FUN_1402690e0</c>).
    /// </summary>
    internal CorpseMachine? DisposalFor(World world, int g, TownDuty? self = null)
    {
        var cold = world.Characters.Cold(g)!;
        var at = world.Characters.Next[g].Position;
        _disposals ??= new CorpseMachineCache(Settings.LookEveryTicks);

        return _disposals.Find(world, data, g, at,
            m => cold.IsUnreachable(m.Id, world.Tick) || Operators(world, m, self) >= MaxOperators(world, m));
    }

    /// <summary>
    /// The errands other than <paramref name="self"/> taking a body to the disposal.
    /// </summary>
    int Operators(World world, CorpseMachine m, TownDuty? self)
    {
        int n = 0;
        foreach (var d in _duties)
            if (!ReferenceEquals(d, self) && d.Kind == TownDutyKind.Corpse && d.Target == m.Id) n++;
        return n;
    }

    /// <summary>
    /// The disposal's operator places (its BUILDING's <c>max operators</c>, 1 when unknown).
    /// </summary>
    static int MaxOperators(World world, CorpseMachine m) =>
        world.SystemOf<Production.ProductionSystem>()?.Data(m.RecordId)?.MaxOperators ?? 1;

    /// <summary>
    /// The walk to a disposal, onto its floor (one in a lab's upper storey), on the goal's row.
    /// </summary>
    static void WalkToDisposal(World world, int g, CorpseMachine machine, TaskType row) =>
        TaskStart.Walk(world, g, machine.Position, SpeedMode.Free, row, TaskSource.Goal);

    /// <summary>
    /// One tick of 137's walk (136 at the machine, its list B <c>isAtLocation</c>): at the disposal the body is fed in
    /// (<see cref="CorpseDisposal.Feed"/>); a walk that ends short puts the machine on the carrier's ignore map for 20 s (<c>FUN_1405b0290</c>,
    /// <see cref="Lost"/>) and the carrier keeps the body for its next choice.
    /// </summary>
    bool StepCorpse(World world, TownDuty d, int g)
    {
        var table = world.Characters;
        ref var gn = ref table.Next[g];
        if (d.Machine is not { } machine) return End(world, d);

        if (AtDisposal(world, gn, machine))
        {
            TaskStart.Stand(table, g);
            string label = world.SystemOf<Production.ProductionSystem>()?.Data(machine.RecordId)?.ShownLabel() ?? "";
            CorpseDisposal.Feed(world, carry, g, machine.Position, label);
            return End(world, d);
        }

        return gn.Task == (byte)CharacterTask.GoTo || Lost(world, d, g, new IgnoreKey(machine.Id, default));
    }

    /// <summary>
    /// Whether the carrier at <paramref name="n"/> is at the disposal: the player's corpse job's test
    /// (<see cref="Production.ProductionSystem.AtDisposal"/>, <c>AI::isWithinChoppingRange</c>: the BUILDING's use range, doubled once stopped, on
    /// its storey).
    /// </summary>
    internal static bool AtDisposal(World world, in CharacterHot n, CorpseMachine machine) =>
        world.SystemOf<Production.ProductionSystem>()?.AtDisposal(world, n, machine) == true;

    #endregion

    #region Cages

    /// <summary>
    /// The desire for a carried body outside any town (<c>DAT_14167fad0</c>, <b>Verified</b>).
    /// </summary>
    public const float OutsideTownDesire = 0.1f;

    /// <summary>
    /// The desire of a law enforcer for a carried slave it holds no bounty on (<c>DAT_14169bb48</c>), of a dead body (<c>DAT_14167e8d8</c>) and of a
    /// living one (<c>DAT_141682ad0</c>).
    /// </summary>
    public const float PoliceSlaveDesire = 1.4f, DeadDesire = 0.5f, AliveDesire = 2;

    /// <summary>
    /// The desire of goals 112 and 281 for the body the carrier in slot <paramref name="carrier"/> holds (<c>AI::scorePutCarriedDudeInCage</c>
    /// <c>FUN_1405a1140</c> with <c>FUN_1405a0f10</c>, <b>Verified</b>), tests in the original's order: the carrier has no status town
    /// (<see cref="AiSystem.HeldStatusTown"/>, a nest too: <see cref="AiSystem.TownAt"/> knows none, #3349) 0.1; an animal
    /// 0; a law enforcer (<see cref="Crime.CrimeSystem.IsPoliceLike"/>) carrying a slave or escapee it has no bounty on 1.4; a body the carrier
    /// regards as friendly (vfunc <c>0x3f0</c> with 1, slot 126: <see cref="Dialogue.DialogueSystem.RegardsFriendly(World, CharacterId, CharacterCold, CharacterId, CharacterCold, bool)"/>,
    /// else <see cref="CarrySystem.Friendly"/>) 0; a dead one 0.5; else 2. Before the animal test, 0 while the running package's
    /// mission town (<see cref="SquadTown.MissionTown"/>) is set and is not that status town, except for <see cref="GuardBackHome"/> and the
    /// optional visiting Fogmen rule (<see cref="VisitingFogman"/>).
    /// </summary>
    public float CageDesire(World world, int carrier, int body) => ScoreCaging(world, carrier, body, out _);

    /// <summary>
    /// Scores the carried body and limits the finder to prisoner poles of wild site <paramref name="poleSite"/> when the Fogmen fix
    /// allows an otherwise blocked errand. A negative site keeps the regular cage search.
    /// </summary>
    internal float ScoreCaging(World world, int carrier, int body, out int poleSite)
    {
        poleSite = -1;
        var table = world.Characters;
        if (table.Cold(carrier) is not { } c || table.Cold(body) is not { } b) return 0;

        var here = AiSystem.HeldStatusTown(data, world, c, table.Next[carrier].Position);
        if (here.IsNone) return OutsideTownDesire;

        var mission = OtherMissionTown(world, c.SquadId, here);
        if (!mission.IsNone && !GuardBackHome(world, carrier, here, mission))
        {
            if (b.Medical is { Dead: true } || !VisitingFogman(world, c, here)) return 0;

            poleSite = here.Nest - 1;
        }

        if (b.Fighter is { IsAnimal: true }) return 0;
        if (b.SlaveState != 0 && Crime.CrimeSystem.BountyWith(world, body, c.Faction) < 1
                && world.SystemOf<Crime.CrimeSystem>()?.IsPoliceLike(world, c) == true)
            return PoliceSlaveDesire;

        bool friendly = world.SystemOf<Dialogue.DialogueSystem>() is { } dialogue
            ? dialogue.RegardsFriendly(world, table.IdOf(carrier), c, table.IdOf(body), b, disguise: true)
            : carry.Friendly(c, b);

        // A disguise can start working again on the shoulder. With the lift fix the arresting guard still knows its prisoner.
        if (friendly && world.SystemOf<Crime.ArrestSystem>()?.IsGuardPrisoner(world, carrier, c, body, b) != true) return 0;

        return b.Medical is { Dead: true } ? DeadDesire : AliveDesire;
    }

    /// <summary>
    /// A Fogman in another nest of its faction can use that nest's poles with the fix on (#4253).
    /// </summary>
    bool VisitingFogman(World world, CharacterCold carrier, CampaignTown here) =>
        world.FogmenPolesFix && here.Nest > 0 && carrier.Faction >= 0 && carrier.Faction == data.FactionIndex("18893-rebirth.mod")
        && AiSystem.AtFactionTown(data, world, here, carrier.Faction);

    /// <summary>
    /// The running package's mission town if it differs from <paramref name="here"/>, otherwise no town
    /// (<c>FUN_1405a0f10</c> compares the hands with <c>FUN_1405944e0</c>, <b>Verified</b>; <see cref="SquadTown.MissionTown"/>).
    /// </summary>
    internal static CampaignTown OtherMissionTown(World world, int squadId, CampaignTown here)
    {
        if (world.Squads.Find(squadId) is not { Ai: { } board } squad) return CampaignTown.None;

        var mission = SquadTown.MissionTown(world, squad, board);
        return mission == here ? CampaignTown.None : mission;
    }

    /// <summary>
    /// An overlapping outpost can remain the guard's status town all the way to the jail. With the arrest lift fix, a bounty guard physically
    /// back in its assigned home town can choose a cage there. The status town stays unchanged for all other decisions.
    /// </summary>
    bool GuardBackHome(World world, int carrier, CampaignTown here, CampaignTown mission)
    {
        if (here.PlayerTown <= 0 || mission.Site < 0) return false;
        if (world.SystemOf<Crime.ArrestSystem>() is not { LiftFix: true }) return false;
        if (world.Buildings.FindTown(here.PlayerTown) is not { Twin: false }) return false;
        if (Crime.ArrestGoals.BountyGuard(world, carrier) is not { Ai: { } mind }) return false;
        if (SquadTown.OwnedHome(world, mind.Squad) != mission) return false;

        return AiSystem.TownAt(data, world, world.Characters.Next[carrier].Position) == mission;
    }

    /// <summary>
    /// The desire of 224 and 274 (both rows' desire stub jumps to <c>FUN_1405a13a0</c>, <b>Verified</b> by decompile and disassembly): 0 unless the
    /// carrier carries a resolvable character, 0 when it regards that one as friendly (vfunc <c>0x3f0</c>, <see cref="CarrySystem.Friendly"/>),
    /// else <see cref="AliveDesire"/> (<c>DAT_141682ad0</c>, 2). No town, animal or death test.
    /// </summary>
    public float ThrowOutDesire(World world, int carrier, int body)
    {
        var table = world.Characters;
        if (table.Cold(carrier) is not { } c || table.Cold(body) is not { } b || c.Carrying != table.IdOf(body)) return 0;

        return carry.Friendly(c, b) ? 0 : AliveDesire;
    }

    /// <summary>
    /// The bed system, resolved on first use (null in a world without one).
    /// </summary>
    internal BedSystem? Beds(World world) => _beds ??= world.SystemOf<BedSystem>();

    /// <summary>
    /// The cage finder of 112 and 281 (<c>FUN_1408d0d30</c>, 1.0 with a free cage, <b>Verified</b>): the best free cage among the carrier's town
    /// candidates (<see cref="FixtureRegistry.CageCandidates"/>; an occupier may use the occupied town's, its use test passing for that town,
    /// <c>FUN_140621230</c>) by <see cref="FixtureRegistry.FindCage"/>'s weights (its squad's home x100), not another squad member's errand's nor
    /// arrest order's (<see cref="Crime.ArrestSystem.CageReserved"/>).
    /// </summary>
    internal Fixture? Cage(World world, int slot, CharacterCold carrier, Vector3 at, int poleSite = -1)
    {
        var town = TownOf(world, slot);
        if (town.Site >= 0) world.Fixtures.RegisterSite(world, data, town.Site);

        var id = world.Characters.IdOf(slot);

        // A carrier's look asks every few ticks. Visit only cages in reach of its towns before checking reservations, and gather the squad's
        // reservations once a search: each cage asking alone walks every errand and arrest of the world.
        HashSet<string>? claimed = null;
        return world.Fixtures.FindCageAmong(world, carrier, at, FixtureRegistry.HomeOf(world, carrier), data, Skip);

        bool Skip(Fixture f)
        {
            if (poleSite >= 0 && (f.Wild != poleSite || f.Owner != carrier.Faction || f.RecordId != StockBuildings.PrisonerPole))
                return true;

            return (claimed ??= ClaimedCages(world, id, carrier.SquadId)).Contains(f.Id);
        }
    }

    /// <summary>
    /// The cages <see cref="CageTaken"/> or <see cref="Crime.ArrestSystem.CageReserved"/> tells <paramref name="member"/> of
    /// <paramref name="squad"/> are claimed (an errand's machine, no cage, may be among them).
    /// </summary>
    HashSet<string> ClaimedCages(World world, CharacterId member, int squad)
    {
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in _duties)
        {
            if (d.Target is { } target && OfSquadMate(world, d, member, squad)) claimed.Add(target);
        }

        Arrests?.AddReservedCages(world, squad, claimed);
        return claimed;
    }

    #endregion

    #region Food and confiscation

    /// <summary>
    /// Units of one record the looting task (Task_EmptyMachine 284, <c>FUN_14033cd10</c>) takes per run.
    /// </summary>
    public const int LootUnits = 10;

    /// <summary>
    /// Looting food from a store (284, <c>FUN_14033cd10</c>, <b>Verified</b>): the first record the store lists, whatever it is (the storage's list,
    /// vfunc <c>0x548</c> <c>FUN_140299990</c>, is the distinct records of its inventory in item order, with no food filter once the task's looting
    /// flag is set; the finder only checked that some food is held), one unit at a time while the store still holds it and there is room, at most
    /// <see cref="LootUnits"/> in all.
    /// </summary>
    static void LootFirstFood(Inventory store, Inventory into)
    {
        if (store.Items.FirstOrDefault()?.Record is not { } record) return;
        int budget = LootUnits;
        foreach (var item in store.Items.Where(i => i.Record == record).ToList())
        {
            int moved = InventoryCommands.MoveInto(store, item, budget, into, bagFirst: true, out _);
            budget -= moved;
            if (moved == 0 || budget <= 0) break;
        }
    }

    /// <summary>
    /// Grabbing one food (244, <c>FUN_140340850</c>, <b>Verified</b>): the first raw-food item (function 15) the character accepts (an animal, or the
    /// race's special food), else the first food (function 3); one unit goes into the worn backpack when it takes it, else the character's inventory.
    /// Returns the units moved (0: nothing to take, or no room).
    /// </summary>
    static int GrabFood(Inventory store, CharacterCold c, Inventory into) =>
        FoodToTake(store, c) is { } item
            ? InventoryCommands.MoveInto(store, item, 1, into, bagFirst: true, out _)
            : 1;   // nothing listed is no failure of room

    /// <summary>
    /// The item <see cref="GrabFood"/> takes: the first raw-food item the character accepts, else the first food; null when the store lists none.
    /// </summary>
    static ItemInstance? FoodToTake(Inventory store, CharacterCold c)
    {
        bool animal = c.Medical is { HasStatsObject: false };
        return store.Items.FirstOrDefault(i => i.ItemFunction == FeedSystem.RawFoodFunction && Edible(i, animal, c.Race))
            ?? store.Items.FirstOrDefault(i => i.IsFood);
    }

    /// <summary>
    /// State 82 of a player-faction character's 243 (<see cref="FoodRoom"/>): one unit of the item the take would move has room in the character's inventory or
    /// worn bag (<see cref="Inventory.HasRoomFor"/>). Read on the take's own pick, not <see cref="FoodFits"/>'s, so a player animal's raw food and a
    /// race's special food are tested as they would be taken.
    /// </summary>
    bool TakeFits(World world, string storeId, CharacterCold c) =>
        StoreInventory(world, storeId) is { } store && c.Inventory is { } inv && FoodToTake(store, c) is { } item && inv.HasRoomFor(item);

    /// <summary>
    /// One tick of a food run: walking to the store, then taking one food item; false when it is over.
    /// </summary>
    bool StepFood(World world, TownDuty d, int g, CharacterCold gc)
    {
        var table = world.Characters;
        ref var gn = ref table.Next[g];
        if (d.Target is not { } id || StoreInventory(world, id) is not { } store || gc.Inventory is not { } into)
            return End(world, d);
        if (gc.IsPlayer && world.Players.InnRentals.IsBlockedFor(id, gc.Faction)) return Lost(world, d, g, TargetKey(d));

        if (AtStore(world, gn, id))
        {
            TaskStart.Stand(table, g);
            bool loot = d.Kind == TownDutyKind.LootFood;
            bool listed = !loot && FoodToTake(store, gc) is not null;
            bool grabbed = loot || GrabFood(store, gc, into) > 0;
            bool ateFromStore = false;
            if (!loot && listed && !grabbed) ateFromStore = FeedSystem.EatFromStore(world, g, id, store);
            if (ateFromStore) grabbed = true;
            if (loot) LootFirstFood(store, into);
            world.Machines.Touch();

            // The food a food run hands over is bitten at once (FeedSystem.EatNow), before a job can move it.
            if (listed && grabbed && !ateFromStore) FeedSystem.EatNow(world, g);

            // No food moved although the pick found room (room lost on the walk, or a stack the move refuses, as one carrying a trade receipt):
            // the take fails, which only asks a replan (Task_grabOneFood FUN_140340850 sets the failed flag, FUN_14050d080 clears the target and
            // replans: no ignore, Verified).
            return grabbed ? End(world, d) : Lost(world, d, g, key: null);
        }

        return gn.Task == (byte)CharacterTask.GoTo || Lost(world, d, g, TargetKey(d));
    }

    /// <summary>
    /// Whether an errand holds <paramref name="body"/>. Plain loops, not lambdas: Contraband looks at every cage each pass, and the captures made two
    /// closures per cage.
    /// </summary>
    internal bool HasDutyOn(CharacterId body)
    {
        foreach (var d in _duties)
            if (d.Body == body) return true;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="guard"/> has room to confiscate at least one stolen item from <paramref name="prisoner"/> (#3771).
    /// </summary>
    internal bool CanConfiscate(World world, CharacterCold guard, CharacterCold prisoner) =>
        carry.CanConfiscate(guard, prisoner, world.BagSearchFix);

    /// <summary>
    /// <c>AI::findPrisonerWithContraband</c> (<c>FUN_1408cf6a0</c>, goal 212): the first cage of the town, in list order (no distance weighting),
    /// whose occupant carries a stolen item that <paramref name="guard"/> has room to take and is not another errand's (#3771).
    /// </summary>
    internal (Fixture? Cage, CharacterId Prisoner) Contraband(World world, CampaignTown town, CharacterCold guard, bool readOnly = false)
    {
        if (readOnly)
        {
            if (!_prisoners.TryGetValue(town, out var list)) return (null, CharacterId.None);

            foreach (var (cage, prisoner) in list)
                if (CanConfiscate(world, guard, prisoner)) return (cage, cage.Occupant);

            return (null, CharacterId.None);
        }

        // A serial look can register new cages or follow one that did. Read the live list.
        if (town.Site >= 0) world.Fixtures.RegisterSite(world, data, town.Site);
        foreach (var f in _occupiedCages.Read(world.Fixtures))
        {
            if (SearchablePrisoner(world.Characters, f) is not { } c) continue;
            if (world.Fixtures.TownOfFixture(world, f) != town) continue;
            if (!CanConfiscate(world, guard, c)) continue;

            return (f, f.Occupant);
        }

        return (null, CharacterId.None);
    }

    /// <summary>
    /// The prisoner a guard could search, before checking the cage town and the guard's own room.
    /// </summary>
    CharacterCold? SearchablePrisoner(CharacterTable table, Fixture cage)
    {
        if (FixtureRegistry.IsFree(table, cage) || !table.TryResolveNext(cage.Occupant, out int slot)) return null;
        if (HasDutyOn(cage.Occupant)) return null;

        return table.Cold(slot) is { Inventory: not null } prisoner ? prisoner : null;
    }

    /// <summary>
    /// A confiscation (212; its effect is row 3 "Collecting item" acted out by <c>Task_Loot_AI</c>, whose law-enforcement branch it is,
    /// <b>Observed</b>): at the cage the guard waits <see cref="CarrySystem.ConfiscateSeconds"/>, then takes one unit of each stolen item of the
    /// prisoner (<see cref="CarrySystem.Confiscate"/>). Engine choice: every 212 runner confiscates (the base data lists 212 only in the
    /// law-enforcement add-on packages).
    /// </summary>
    bool StepConfiscate(World world, TownDuty d, int g, CharacterCold gc)
    {
        var table = world.Characters;
        ref var gn = ref table.Next[g];
        var cage = d.Target is { } id ? world.Fixtures.Find(id) : null;
        if (cage is null || cage.Occupant != d.Body || !table.TryResolveNext(d.Body, out int p) || table.Cold(p)?.Inventory is null
                || gc.Inventory is null)
            return End(world, d);

        bool walking = gn.Task == (byte)CharacterTask.GoTo;
        if (world.Fixtures.AtCage(cage, gn.Position, walking, world.Walkability))
        {
            TaskStart.Stand(table, g);
            if ((d.Next += world.TickSeconds) <= CarrySystem.ConfiscateSeconds) return true;
            int moved = carry.Confiscate(gc, table.Cold(p)!, world.BagSearchFix);
            return moved > 0 ? End(world, d) : Lost(world, d, g, DutyGoals.KeyOf(d.Planned));
        }

        return walking || Lost(world, d, g, DutyGoals.KeyOf(d.Planned));
    }

    #endregion

    #region Shooing and ransacking

    /// <summary>
    /// The finders of the shoo's stranger and the ransack's building.
    /// </summary>
    readonly TownWatchFinders _watch = new(data);

    /// <summary>
    /// Event 9 EV_SHOO_FROM_MY_BUILDING, 17 EV_INTRUDER_FOUND (for an enemy), 60 EV_GIVE_UP_CHASE (docs/game/dialogue.md "Enums").
    /// </summary>
    const int ShooEvent = 9, IntruderFound = 17, GiveUpChase = 60;

    /// <summary>
    /// The shoo's stranger in the squad's home building (goals 158 / 283, <see cref="TownWatchFinders.Stranger"/>); none: none.
    /// </summary>
    internal CharacterId Stranger(World world, int slot, Squad squad) => _watch.Stranger(world, slot, squad, _duties);

    /// <summary>
    /// A shoo (161 <c>Task_TalktoPlayer</c> with the row event 9): the shooer walks at the stranger and sends it event 9 (or 17, <see cref="ShooEventFor"/>)
    /// every tick, as the task's update fires it at every character update (<c>FUN_14034c7c0</c>, <b>Verified</b>): the dialogue refuses it while
    /// the shooer still talks, and the lines' own chances and limits pace the rest (lines that follow, time out and turn violent). After 25 game minutes,
    /// once the stranger is getting away (fleeing or walking off), it gives up with event 60. Over when the stranger is no longer in the home
    /// building, is down or caged.
    /// </summary>
    bool StepShoo(World world, TownDuty d, int g, CharacterCold gc)
    {
        var table = world.Characters;
        var squad = world.Squads.Find(gc.SquadId);
        if (squad is null || Crime.CrimeSystem.HomeOf(squad) is not { } home || !table.TryResolveNext(d.Body, out int t)
                || table.Cold(t) is not { Medical.Incapacitated: false, IsImprisoned: false } tc
            || world.Sight.BuildingOf(t) != home.Key)
            return End(world, d);

        ref var gn = ref table.Next[g];
        var to = new Vector2(table.Next[t].Position.X, table.Next[t].Position.Z);
        if (Vector2.Distance(Flat(gn.Position), to) > Dialogue.DialogueSystem.TalkReach
                && (gn.Task != (byte)CharacterTask.GoTo || Vector2.Distance(gn.Goal, to) > Dialogue.DialogueSystem.TalkReach))
            TaskStart.Walk(world, g, to, SpeedMode.Walk, RowFor(d), TaskSource.Goal);

        world.Defer(new Dialogue.DialogueEvent(d.Member, d.Body, ShooEventFor(world, g, gc, t, tc, home)) { Tick = world.Tick + 1 });

        bool away = tc.Fleeing || table.Next[t].Task == (byte)CharacterTask.GoTo
                && Vector2.Distance(table.Next[t].Goal, Flat(gn.Position)) > Vector2.Distance(to, Flat(gn.Position));
        if ((world.GameHours - d.Since) * 60 > 25 && away)
        {
            world.Defer(new Dialogue.DialogueEvent(d.Member, d.Body, GiveUpChase) { Tick = world.Tick + 1 });
            return End(world, d);
        }

        return true;
    }

    /// <summary>
    /// The shoo's event (<c>FUN_140335e00</c>, <b>Verified</b>): 17 EV_INTRUDER_FOUND when the shooer regards the stranger as an enemy (slot 125 with
    /// its disguise flag set,
    /// <see cref="CharacterFacts.RegardsEnemy(World, Dialogue.SquadMemory?, FactionRelations?, int, CharacterCold, int, CharacterCold, bool)"/>),
    /// or when the shooer's house is locked up (<see cref="LockSystem.IsHouseLocked"/>,
    /// the squad's <c>homelok</c>) and it does not regard the stranger as friendly (slot 126 with the disguise flag,
    /// <see cref="Dialogue.DialogueSystem.RegardsFriendly(World, int, int, bool)"/>); else 9.
    /// </summary>
    int ShooEventFor(World world, int g, CharacterCold gc, int t, CharacterCold tc, Meitou.Data.World.TownBuilding home)
    {
        var talk = world.SystemOf<Dialogue.DialogueSystem>();
        if (CharacterFacts.RegardsEnemy(world, talk?.Memory, data.Relations, g, gc, t, tc, disguise: true)) return IntruderFound;

        bool locked = Locks(world)?.IsHouseLocked(world, home.Key) == true;
        return locked && talk?.RegardsFriendly(world, g, t, disguise: true) == false ? IntruderFound : ShooEvent;
    }

    /// <summary>
    /// The ransack's building (goal 216, <see cref="TownWatchFinders.RansackTarget"/>); null: none.
    /// </summary>
    internal (string Key, Vector3 At, string? Door)? RansackTarget(World world, Squad squad, int slot, bool readOnly = false) =>
        _watch.FindTarget(world, squad, slot, Locks(world), readOnly);

    /// <summary>
    /// 216 Ransacking town (156 into the drawn building, then <c>Task_PatrolTownViolent</c>, which only sets running): the member runs into the
    /// building; once inside the errand ends and the next look draws another, so the raiders run from building to building. 156's update
    /// (<c>Task_EnterBuilding</c> slot 2 <c>FUN_1403359a0</c>, <b>Verified</b>) walks at the building and ends only once the character's building is
    /// it; a walk whose path failed is a lost walk (the building ignored 20 s, <see cref="Lost"/>). Engine choice: a walk followed to its end
    /// outside ends the errand too (the original's update walks on). A bash of the way in that ended (the door or gate broke, or the basher gave
    /// it up) leaves the walk at the door with no path to follow or ask for: the run to the building goes on, as the plan's next step, 156, walks
    /// there (#1570).
    /// </summary>
    bool StepRansack(World world, TownDuty d, int g)
    {
        var table = world.Characters;
        var cold = table.Cold(g)!;
        if (cold.Bashing is not null) return true;   // bashing the door first (the lock system walks and swings)
        if (world.Sight.LocationBuildingOf(g) == d.Target) return End(world, d);

        ref var n = ref table.Next[g];
        if (n.Task == (byte)CharacterTask.GoTo)
        {
            if ((n.Flags & (ushort)MoveFlags.AnyPath) == 0)
                TaskStart.Walk(world, g, d.Goal, MoveStart.EnterBuilding(cold), d.Chosen, TaskSource.Goal);

            return true;
        }

        return cold.WalkEnd == WalkEnd.Finished ? End(world, d) : Lost(world, d, g, TargetKey(d));
    }

    #endregion

    #region Arrival

    /// <summary>
    /// <see cref="AtPoint"/>'s squared flat distance (<c>DAT_1416ad830</c>, <b>Verified</b>).
    /// </summary>
    const float PointReachSq = 144;

    /// <summary>
    /// Whether the character at <paramref name="n"/> is at the store <paramref name="id"/>: <c>isAtLocation</c> for a building
    /// (<c>AI::isWithinChoppingRange</c> <c>FUN_14059c6d0</c>, <b>Verified</b>; docs/game/buildings-production.md "Work distance"): a player
    /// machine's operator test (<see cref="Production.ProductionSystem.AtMachine"/>), a container's use test (<see cref="FixtureRegistry.AtFixture"/>):
    /// its use range, doubled once the character stops, at its height, and for a container inside a building from its room
    /// (<see cref="FixtureRegistry.InStoreRoom"/>), or that range from its use node on its floor, as the player's characters open it
    /// (<see cref="Items.ContainerAccess.AtUseNode"/>). No slack: a walk that ends out of it is a lost walk.
    /// </summary>
    internal static bool AtStore(World world, in CharacterHot n, string id)
    {
        if (world.Machines.Find(id) is not null) return world.SystemOf<Production.ProductionSystem>()?.AtMachine(world, n, id) == true;

        if (world.Fixtures.Find(id) is not { } box) return false;
        if (FixtureRegistry.AtFixture(box, n.Position, n.Task == (byte)CharacterTask.GoTo) && FixtureRegistry.InStoreRoom(world, box, n.Position))
            return true;

        var apart = n.Position - box.Position;
        return apart.X * apart.X + apart.Z * apart.Z <= Items.ContainerAccess.TradingRange * Items.ContainerAccess.TradingRange
            && Items.ContainerAccess.SameFloor(world, box, n.Position) && Items.ContainerAccess.AtUseNode(world, id, n);
    }

    /// <summary>
    /// Where a walk from <paramref name="from"/> to the store <paramref name="id"/> ends, on its floor: a player machine's operator spot
    /// (<see cref="Production.ProductionSystem.MachineGoal"/>), a container's walk spot (<see cref="FixtureRegistry.WalkSpot"/>), so where
    /// <see cref="AtStore"/> passes; null when there is no such store.
    /// </summary>
    internal static Vector3? StoreSpot(World world, Data.GameDatabase db, string id, Vector3 from) =>
        world.SystemOf<Production.ProductionSystem>()?.MachineGoal(world, id, from) ?? FixtureRegistry.WalkSpot(world, db, id, from);

    /// <summary>
    /// The walk to the store <paramref name="id"/> at <paramref name="spot"/>, onto its floor (<see cref="MovementSystem.GoToFloor"/>): a flat goal
    /// would end under a store on an upper storey, out of <see cref="AtStore"/>'s height. It ends at its <see cref="StoreSpot"/>, never the middle
    /// of the store.
    /// </summary>
    void WalkToStore(World world, int slot, string id, Vector2 spot, byte mode, TaskType row)
    {
        var from = world.Characters.Next[slot].Position;
        if (StoreSpot(world, data.Db, id, from) is { } floor) TaskStart.Walk(world, slot, floor, mode, row, TaskSource.Goal);
        else TaskStart.Walk(world, slot, spot, mode, row, TaskSource.Goal);
    }

    /// <summary>
    /// The place test of <c>isAtLocation</c> for a position (<c>FUN_1405a2450</c>, <b>Verified</b>): flat squared distance below 144; its height
    /// test (|dy| below 20, <c>DAT_141683188</c>) is not made, the errand's point being flat.
    /// </summary>
    static bool AtPoint(Vector3 at, Vector2 point) => Vector2.DistanceSquared(Flat(at), point) < PointReachSq;

    #endregion
}

/// <summary>
/// A container record's storage facts: whether it is a store (function 2 BF_RESOURCE_STORAGE or 13 BF_GENERAL_STORAGE), whether it is 13 (a plain
/// <c>UseableStuff</c>, not a <c>StorageBuilding</c>), its <c>itemtype limit</c> and its <c>limit inventory</c> list.
/// </summary>
readonly record struct StorageFacts(bool Storage, bool General, Data.Fcs.FcsRecordType Type, string[] Limit)
{
    /// <summary>
    /// Whether the store takes <paramref name="item"/> by its type and list, as a player's storage does
    /// (<see cref="Data.Gameplay.Construction.MachineData.Accepts(Data.Fcs.FcsRecordType, IReadOnlyList{string}, string, Data.Fcs.FcsRecordType)"/>).
    /// </summary>
    public bool Lists(ItemInstance item) => Data.Gameplay.Construction.MachineData.Accepts(Type, Limit, item.Record, item.Type);
}
