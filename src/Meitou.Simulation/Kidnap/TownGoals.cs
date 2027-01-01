using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// The town duties as goals of the one chooser (docs/simulation.md "Town duties", "Engine goals"): the intruder and corpse lifts 273, 223 and 138,
/// the carried body's goals 112, 281, 274, 224, 106 and 137, the store runs 243, 131 and 184, the confiscation 212, the shoos 158 and 283 and the
/// ransack 216. The finders' picks are kept in a slow-world look for the think to read (<see cref="Look"/>: serial, a server's a look round); a goal
/// the chooser starts is acted out by <see cref="TownDutySystem"/>, which ends it with <see cref="DutyGoals.Done"/> at the original's own end.
/// </summary>
internal sealed class TownGoals(TownDutySystem owner) : IRoundLook<TownGoals.TownLook>
{
    #region Picks

    /// <summary>
    /// A body a lift finder found (273, 223, 138), or none, and whether the goal's desire lets it be lifted: 273's by the asker's town
    /// (<see cref="TownDutySystem.TownLets"/>), 223's by <see cref="BackInHome"/>.
    /// </summary>
    readonly record struct BodyPick(CharacterId Id, CharacterId Body, Vector3 At, bool Lets);

    /// <summary>
    /// A carrier's body as its goals weigh it: dead, friendly, the desires of the cage (112 / 281), throw-out (224 / 274) and bed (106) goals and
    /// the cage and bed their finders found.
    /// </summary>
    readonly record struct LoadPick(CharacterId Id, CharacterId Body, bool Dead, bool Friendly, float Cage, float ThrowOut, float Bed, Fixture? CageAt,
        Fixture? BedAt);

    /// <summary>
    /// A store a store finder found (243, 131, 184): its id (a machine's site or a container), where the member walks, 243's desire, and the room
    /// and allies-fighting states of the take (82, 12).
    /// </summary>
    readonly record struct StorePick(CharacterId Id, string Store, Vector3 At, float Want, bool Room, bool AlliesFighting);

    /// <summary>
    /// A character or building a watch finder found (212 a prisoner and its cage, 158 / 283 a stranger, 216 a building and the door it bashes).
    /// </summary>
    readonly record struct WatchPick(CharacterId Id, CharacterId Who, Vector3 At, string? Key, string? Door);

    /// <summary>
    /// What one look found for its slot (null: none, so the slot's pick goes), and whether a look made on a worker needs the tick thread instead.
    /// </summary>
    struct TownLook
    {
        /// <summary>
        /// A look made on a worker met a step that writes or may run a mod's code (<see cref="Find"/>): its picks are dropped and the grant looks
        /// again on the tick thread.
        /// </summary>
        public bool Serial;

        /// <summary>
        /// 273's pick.
        /// </summary>
        public BodyPick? Intruder;

        /// <summary>
        /// 223's pick.
        /// </summary>
        public BodyPick? Guest;

        /// <summary>
        /// 138's pick.
        /// </summary>
        public BodyPick? Corpse;

        /// <summary>
        /// 137's disposal.
        /// </summary>
        public (CharacterId Id, CorpseMachine Machine)? Disposal;

        /// <summary>
        /// The carried body's pick.
        /// </summary>
        public LoadPick? Load;

        /// <summary>
        /// 243's store.
        /// </summary>
        public StorePick? Food;

        /// <summary>
        /// 131's store.
        /// </summary>
        public StorePick? Loot;

        /// <summary>
        /// 184's storage.
        /// </summary>
        public StorePick? Stash;

        /// <summary>
        /// 212's prisoner.
        /// </summary>
        public WatchPick? Prisoner;

        /// <summary>
        /// 158 / 283's stranger.
        /// </summary>
        public WatchPick? Stranger;

        /// <summary>
        /// 216's building.
        /// </summary>
        public WatchPick? Raid;

        /// <summary>
        /// A look that found nothing only has to forget a previous pick.
        /// </summary>
        public readonly bool Empty => Intruder is null && Guest is null && Corpse is null && Disposal is null && Load is null
            && Food is null && Loot is null && Stash is null && Prisoner is null && Stranger is null && Raid is null;
    }

    /// <summary>
    /// The character a look is for: its slot, id and record, its squad, where it stands, the town there, its weighed-goal bitmask
    /// (<see cref="GoalTypes"/>), and <paramref name="ReadOnly"/> for a server's proposal on a worker (<see cref="Find"/>).
    /// </summary>
    readonly record struct Looker(World World, int Slot, CharacterId Id, CharacterCold Cold, Squad Squad, Vector3 At, CampaignTown Town,
        bool ReadOnly, uint Goals)
    {
        /// <summary>
        /// Whether this looker weighs the goal at bit <paramref name="bit"/>.
        /// </summary>
        public bool Weighs(uint bit) => (Goals & bit) != 0;
    }

    /// <summary>
    /// Goal types queried during a <see cref="Find"/> pass, evaluated once per looker via <see cref="AiSystem.WeighsMask"/>.
    /// </summary>
    static readonly TaskType[] GoalTypes =
    [
        TaskType.PickupIntrudersTown,
        TaskType.PickupIntruders,
        TaskType.FindADeadGuy,
        TaskType.DeadGuysGoInThePot,
        TaskType.FindCageAndPutIn,
        TaskType.FindCageAndPutDeadguyIn,
        TaskType.TakeIntruderOutside,
        TaskType.TakeIntruderOutsideTown,
        TaskType.FindBedAndPutIn,
        TaskType.AquireFoodAtHomebase,
        TaskType.LootFoodAndStuff,
        TaskType.PutLootInStorage,
        TaskType.LootStolenGoods,
        TaskType.ShooStrangersOutOfMyBuilding,
        TaskType.ShooStrangersOutOfMyBuildingIfPrivate,
        TaskType.RunAroundTownLookingForPeople,
    ];

    /// <summary>
    /// Bitmasks matching <see cref="GoalTypes"/>.
    /// </summary>
    const uint
        BitPickupIntrudersTown = 1u << 0,
        BitPickupIntruders = 1u << 1,
        BitFindADeadGuy = 1u << 2,
        BitDeadGuysGoInThePot = 1u << 3,
        BitFindCageAndPutIn = 1u << 4,
        BitFindCageAndPutDeadguyIn = 1u << 5,
        BitTakeIntruderOutside = 1u << 6,
        BitTakeIntruderOutsideTown = 1u << 7,
        BitFindBedAndPutIn = 1u << 8,
        BitAquireFoodAtHomebase = 1u << 9,
        BitLootFoodAndStuff = 1u << 10,
        BitPutLootInStorage = 1u << 11,
        BitLootStolenGoods = 1u << 12,
        BitShooStrangers = 1u << 13,
        BitShooStrangersPrivate = 1u << 14,
        BitRunAroundTown = 1u << 15;

    /// <summary>
    /// 273's pick by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, BodyPick> _intruders = [];

    /// <summary>
    /// 223's pick by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, BodyPick> _guests = [];

    /// <summary>
    /// 138's pick (also 137's row 138) by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, BodyPick> _corpses = [];

    /// <summary>
    /// 137's disposal by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, (CharacterId Id, CorpseMachine Machine)> _disposals = [];

    /// <summary>
    /// The carriers' bodies by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, LoadPick> _loads = [];

    /// <summary>
    /// 243's store by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, StorePick> _food = [];

    /// <summary>
    /// 131's store by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, StorePick> _loot = [];

    /// <summary>
    /// 184's storage by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, StorePick> _stash = [];

    /// <summary>
    /// 212's prisoner by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, WatchPick> _prisoners = [];

    /// <summary>
    /// 158 / 283's stranger by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, WatchPick> _strangers = [];

    /// <summary>
    /// 216's building by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, WatchPick> _raids = [];

    /// <summary>
    /// Slots whose last look kept at least one pick. Forgetting any other slot is a flag test.
    /// </summary>
    bool[] _looked = [];

    /// <summary>
    /// A server's round of the look (<see cref="Look"/>).
    /// </summary>
    readonly LookRound<TownLook> _round = new(slotsPerJob: 2);

    /// <summary>
    /// Scratch list of slots due to look this tick so <see cref="TownDutySystem.BeginLook"/> is skipped completely on ticks with no due slots.
    /// </summary>
    readonly List<int> _dueSlots = [];

    /// <summary>
    /// Character table removal count at the last <see cref="PruneAll"/> pass (-1: never pruned).
    /// </summary>
    long _prunedRemovals = -1;

    /// <summary>
    /// Notes that the slot's look found something, so its picks are dropped when it is forgotten.
    /// </summary>
    void MarkLooked(int slot)
    {
        if (slot >= _looked.Length) Array.Resize(ref _looked, Math.Max(slot + 1, _looked.Length * 2));

        _looked[slot] = true;
    }

    /// <summary>
    /// The finders' look (the town duty step), for each NPC with a full mind of its own in a squad on its slot's turn every
    /// <paramref name="every"/> ticks, and every tick (a server: <see cref="ServerSpread"/>) for a carrier no goal holds (it chooses its
    /// body's goal at once): the finders of the goals its role, slave or race list holds in the hour (<see cref="AiSystem.WeighsGoal"/>) keep what
    /// they find; the think's desire, finder and states read the picks (engine: the original's finders run at each score, so a pick is at most a look period old). Serial in slot order; a server's runs
    /// as a look round (<see cref="LookRound{T}"/>): no finder reads another slot's pick, so each slot's picks are what the serial look keeps,
    /// as of the pass's start.
    /// </summary>
    internal void Look(World world, int every)
    {
        CollectDue(world, every);
        if (_dueSlots.Count > 0)
        {
            owner.BeginLook(world);
            try
            {
                bool round = _round.Applies(world);
                if (round)
                {
                    _round.Begin();
                    for (int i = 0; i < _dueSlots.Count; i++) _round.Take(_dueSlots[i]);
                    RunRound(world);
                }
                else
                {
                    for (int i = 0; i < _dueSlots.Count; i++)
                    {
                        int s = _dueSlots[i];
                        LookAt(world, s, world.Characters.Cold(s)!);
                    }
                }
            }
            finally
            {
                owner.EndLook();
            }
        }

        var table = world.Characters;
        if (table.Removals != _prunedRemovals)
        {
            _prunedRemovals = table.Removals;
            PruneAll(table);
        }
    }

    /// <summary>
    /// Over how many ticks a server spreads the slots' tests for a mind and the carriers' looks out of turn (<see cref="CollectDue"/>).
    /// </summary>
    const int ServerSpread = 4;

    /// <summary>
    /// Forgets slots the look no longer serves and collects the minded slots due this tick into <see cref="_dueSlots"/> in slot order.
    /// </summary>
    void CollectDue(World world, int every)
    {
        _dueSlots.Clear();
        var table = world.Characters;
        var nextTask = table.NextTaskColumn;
        var posture = table.ColumnOf(ColdColumn.Posture);
        var held = table.ColumnOf(ColdColumn.Held);
        var carried = table.ColumnOf(ColdColumn.Carried);
        var mindCol = table.ColumnOf(ColdColumn.Mind);
        var carrying = table.ColumnOf(ColdColumn.Carrying);

        // A server spreads what is asked of the character's own record, and a carrier that found nothing asks again some ticks later, not on the
        // next (engine: with a few hundred bodies carried, the carriers' cage searches were most of this look).
        int spread = world.Settings.Server is null ? 1 : ServerSpread;

        // Minded admits player-side minds for Getting food (243), including directly controlled characters.
        int forgetLimit = Math.Min(_looked.Length, table.HighWater);
        for (int s = 0; s < forgetLimit; s++)
        {
            if (!_looked[s]) continue;
            if (nextTask[s] == HotColumns.DeadTask || mindCol[s] == 0
                || (posture[s] & (byte)PostureBits.Incapacitated) != 0 || held[s] == (byte)Locks.HeldState.Imprisoned || carried[s] != 0
                || (world.Tick + s) % spread == 0 && Minded(world, s) is null)
            {
                Forget(s);
            }
        }

        // Test turn arithmetic and the carrying column BEFORE touching CharacterCold or AiMind.
        foreach (int s in table.Slots(ColdColumn.Mind))
        {
            if ((carrying[s] == 0 || (world.Tick + s) % spread != 0) && !world.RoutineTurn(s, every)) continue;
            if (nextTask[s] == HotColumns.DeadTask
                || (posture[s] & (byte)PostureBits.Incapacitated) != 0 || held[s] == (byte)Locks.HeldState.Imprisoned || carried[s] != 0)
            {
                continue;
            }

            var cold = Minded(world, s);
            if (cold is null) continue;

            bool choosing = carrying[s] != 0 && cold.Ai!.Duty is null;
            if (choosing || world.RoutineTurn(s, every)) _dueSlots.Add(s);
        }
    }

    /// <summary>
    /// The round of the turns taken: the finders' state readied on the tick thread, the proposals on the workers, the grants in slot order.
    /// </summary>
    void RunRound(World world)
    {
        owner.PrepareRound(world);
        _round.Run(world, this);
    }

    /// <summary>
    /// A server's proposal for <paramref name="slot"/>: its look made read-only (<see cref="Find"/>).
    /// </summary>
    void IRoundLook<TownLook>.Propose(World world, int slot, ref TownLook look) => Find(LookerOf(world, slot, true), ref look);

    /// <summary>
    /// Keeps <paramref name="slot"/>'s proposed picks, or looks again on the tick thread for a proposal that needed it.
    /// </summary>
    void IRoundLook<TownLook>.Grant(World world, int slot, ref TownLook look)
    {
        if (look.Serial) LookAgain(world, slot);
        else Keep(slot, look);
    }

    /// <summary>
    /// The look of one slot again after its act-out ended (serial), so its next choice reads what it finds now; nothing for a slot the look skips.
    /// </summary>
    internal void LookAgain(World world, int slot)
    {
        if (Minded(world, slot) is { } cold) LookAt(world, slot, cold);
    }

    /// <summary>
    /// The character at <paramref name="slot"/> when the look serves it: alive, not dormant, and an NPC with a full mind of its own in a squad with a
    /// blackboard or a player-faction mind (<see cref="AiMind.PlayerSide"/>, which weighs only the types on the chooser's rungs,
    /// <see cref="AiSystem.WeighsGoal"/>); else null.
    /// </summary>
    static CharacterCold? Minded(World world, int slot)
    {
        var table = world.Characters;
        if (!table.Next[slot].Alive || table.Next[slot].Dormant) return null;

        var cold = table.Cold(slot);
        return cold is { Ai.PlayerSide: true } or { IsPlayer: false, Ai: { Player: false, Squad.Ai: not null } } ? cold : null;
    }

    /// <summary>
    /// The look of the slot on the tick thread: every finder of its goals (<see cref="Find"/>), whose picks it keeps.
    /// </summary>
    void LookAt(World world, int slot, CharacterCold cold)
    {
        var look = new TownLook();
        Find(LookerOf(world, slot, false, cold), ref look);
        Keep(slot, look);
    }

    /// <summary>
    /// The character in <paramref name="slot"/> as a look sees it (<paramref name="cold"/>: its record, the table's when not given).
    /// </summary>
    Looker LookerOf(World world, int slot, bool readOnly, CharacterCold? cold = null)
    {
        var table = world.Characters;
        cold ??= table.Cold(slot)!;
        var at = table.Next[slot].Position;
        var town = owner.TownOf(world, slot);
        uint goals = AiSystem.WeighsMask(world, slot, GoalTypes);
        return new Looker(world, slot, table.IdOf(slot), cold, cold.Ai!.Squad, at, town, readOnly, goals);
    }

    /// <summary>
    /// Every finder of the slot's goals into <paramref name="look"/>: a carrier's body goals, else the lifts; then the disposal, the stores and the
    /// watches. The finders read no pick, so a look writes only <paramref name="look"/> (and, on the tick thread, a town's fixtures registered on
    /// first need). A read-only look (a server's proposal on a worker) does no step that writes or may run a mod's code: it marks the look
    /// <see cref="TownLook.Serial"/> instead.
    /// </summary>
    void Find(in Looker me, ref TownLook look)
    {
        if (me.ReadOnly && NeedsTickThread(me))
        {
            look.Serial = true;
            return;
        }

        if (me.Cold.Carrying.IsNone) FindBodies(me, ref look);
        else FindLoad(me, ref look);
        if (look.Serial) return;

        FindDisposal(me, ref look);
        if (look.Serial) return;

        FindStores(me, ref look);
        if (look.Serial) return;

        FindWatches(me, ref look);
    }

    /// <summary>
    /// Whether a read-only look of <paramref name="me"/> must be left to the tick thread whatever it finds: a carrier's (the bed search's node
    /// borrowing and bed filters, the cage finder's registration), and a store finder's while a code mod's storage filter or priority system is
    /// registered.
    /// </summary>
    static bool NeedsTickThread(in Looker me)
    {
        if (!me.Cold.Carrying.IsNone) return true;
        if (!me.World.StorageHooks.Active) return false;

        return me.Weighs(BitAquireFoodAtHomebase | BitLootFoodAndStuff | BitPutLootInStorage);
    }

    /// <summary>
    /// Whether a step that registers a town's fixtures on first need writes nothing (<paramref name="registered"/>), or the look is on the tick
    /// thread; a read-only look with a town to register is marked <see cref="TownLook.Serial"/> and skips the step.
    /// </summary>
    static bool MayRegister(in Looker me, bool registered, ref TownLook look)
    {
        if (!me.ReadOnly || registered) return true;

        look.Serial = true;
        return false;
    }

    /// <summary>
    /// The lift finders of a member carrying nothing: 273's intruder in its own town (with the town test of 273's desire), 223's in its home, 138's
    /// corpse (also 137's provider).
    /// </summary>
    void FindBodies(in Looker me, ref TownLook look)
    {
        var (world, slot, cold) = (me.World, me.Slot, me.Cold);
        int intruder = -1;
        if (me.Weighs(BitPickupIntrudersTown) && !me.Town.IsNone && owner.MyTown(world, me.Squad, me.Town))
            intruder = owner.Intruder(world, slot, cold, me.Town);

        // 273's pick is kept while its goal holds the member too, for the town test of its desire.
        bool lifting = owner.ActOf(me.Id, TaskType.PickupIntrudersTown) is not null;
        bool lets = (intruder >= 0 || lifting) && owner.TownLets(world, cold, me.Town);
        look.Intruder = BodyPickOf(world, me.Id, intruder, lifting, lets);

        int guest = me.Squad.HomeBuilding is { } home && me.Weighs(BitPickupIntruders)
            ? owner.HomeIntruder(world, slot, cold, home) : -1;
        if (guest >= 0 && me.ReadOnly)
        {
            look.Serial = true;   // the way out's gate cache and the cage finder's registration
            return;
        }

        look.Guest = BodyPickOf(world, me.Id, guest, false, guest < 0 || !BackInHome(me, guest));

        bool corpses = me.Weighs(BitFindADeadGuy | BitDeadGuysGoInThePot);
        bool seeks = corpses && (cold.Orders & CharacterOrders.Hold) == 0
            && MayRegister(me, me.ReadOnly && owner.CandidateTownsRegistered(world, slot, cold), ref look);
        look.Corpse = BodyPickOf(world, me.Id, seeks ? owner.Corpse(world, slot, cold) : -1, false, true);
    }

    /// <summary>
    /// Whether the body in <paramref name="body"/>, lifted for 223, would only come to lie in the member's home again: its way out ends inside
    /// that home (<see cref="OutIsInHome"/>) and no cage takes it, so 223 would find and lift it again without end. Engine choice (#4626, as
    /// #3443): the desire is then 0. The original's finder (<c>FUN_14099c110</c>) and way out (<c>FUN_140335480</c>) hold no such test
    /// (<b>Verified</b>).
    /// </summary>
    bool BackInHome(in Looker me, int body)
    {
        if (!OutIsInHome(me)) return false;
        if (!me.Weighs(BitFindCageAndPutIn | BitFindCageAndPutDeadguyIn)) return true;

        return owner.ScoreCaging(me.World, me.Slot, body, out int poleSite) <= 0
            || owner.Cage(me.World, me.Slot, me.Cold, me.At, poleSite) is null;
    }

    /// <summary>
    /// Whether 224, or 274 for a member without it, would let a body go inside the member's own home
    /// (<see cref="TownDutySystem.OutIsInHome"/>), with the Fixes option <see cref="Crime.ArrestSettings.LiftFix"/>.
    /// </summary>
    bool OutIsInHome(in Looker me)
    {
        if (me.World.SystemOf<Crime.ArrestSystem>() is { LiftFix: false }) return false;

        bool door = me.Weighs(BitTakeIntruderOutside);
        return (door || me.Weighs(BitTakeIntruderOutsideTown)) && owner.OutIsInHome(me.World, me.Cold, door, me.Town);
    }

    /// <summary>
    /// A lift finder's pick of the body in <paramref name="body"/>; -1: none, or one with no body when <paramref name="always"/>.
    /// </summary>
    static BodyPick? BodyPickOf(World world, CharacterId id, int body, bool always, bool lets)
    {
        if (body >= 0) return new BodyPick(id, world.Characters.IdOf(body), world.Characters.Next[body].Position, lets);

        return always ? new BodyPick(id, CharacterId.None, default, lets) : null;
    }

    /// <summary>
    /// A carrier's body as its goals weigh it (<see cref="LoadPick"/>); none for a body it no longer holds.
    /// </summary>
    void FindLoad(in Looker me, ref TownLook look)
    {
        var (world, slot, cold) = (me.World, me.Slot, me.Cold);
        var table = world.Characters;
        if (!table.TryResolveNext(cold.Carrying, out int b) || table.Cold(b) is not { Medical: { } medical } body || body.CarriedBy != me.Id) return;

        bool cages = me.Weighs(BitFindCageAndPutIn | BitFindCageAndPutDeadguyIn);
        int poleSite = -1;
        float cage = cages ? owner.ScoreCaging(world, slot, b, out poleSite) : 0;
        bool outs = me.Weighs(BitTakeIntruderOutside | BitTakeIntruderOutsideTown);
        float throwOut = outs ? owner.ThrowOutDesire(world, slot, b) : 0;
        var beds = me.Weighs(BitFindBedAndPutIn) ? owner.Beds(world) : null;
        float bed = beds?.PutInDesire(world, slot) ?? 0;

        var cageAt = cage > 0 ? owner.Cage(world, slot, cold, me.At, poleSite) : null;
        var bedAt = bed > 0 ? beds!.FindForCarrier(world, slot) : null;

        // A way out that ends in the home again gives way to the free cage, whatever the tiers of the two goals.
        if (throwOut > 0 && cageAt is not null && OutIsInHome(me)) throwOut = 0;

        look.Load = new LoadPick(me.Id, cold.Carrying, medical.Dead, owner.Carry.Friendly(cold, body), cage, throwOut, bed, cageAt, bedAt);
    }

    /// <summary>
    /// 137's disposal (<see cref="TownDutySystem.DisposalFor"/>) for a member weighing 137.
    /// </summary>
    void FindDisposal(in Looker me, ref TownLook look)
    {
        var (world, slot) = (me.World, me.Slot);
        if (!me.Weighs(BitDeadGuysGoInThePot)) return;
        if (!MayRegister(me, me.ReadOnly && owner.DisposalsReady(world, slot, me.Cold), ref look)) return;

        if (owner.DisposalFor(world, slot) is { } machine) look.Disposal = (me.Id, machine);
    }

    /// <summary>
    /// The store finders: 243's food store (a player-faction character's among its faction's stores, <see cref="TownDutySystem.FoodPick"/>), 131's
    /// store to loot and 184's storage for stolen goods.
    /// </summary>
    void FindStores(in Looker me, ref TownLook look)
    {
        var (world, slot, cold) = (me.World, me.Slot, me.Cold);

        // 243 and 131 search the blackboard's target town (SquadTown.Target), else the current one, else the 3 x 3 zone cells round the member
        // (FUN_1408cb650).
        if (me.Weighs(BitAquireFoodAtHomebase | BitLootFoodAndStuff))
        {
            var foodTown = Ai.SquadTown.Target(world, me.Squad.Ai) is { IsNone: false } target ? target : me.Town;
            if (me.Weighs(BitAquireFoodAtHomebase))
                look.Food = StorePickOf(me.Id, owner.FoodPick(world, slot, cold, me.At, me.Town, foodTown));

            if (me.Weighs(BitLootFoodAndStuff))
                look.Loot = StorePickOf(me.Id, owner.LootPick(world, cold, me.At, foodTown));
        }

        bool stash = !me.Town.IsNone && me.Weighs(BitPutLootInStorage)
            && MayRegister(me, me.ReadOnly && owner.StashRegistered(world, me.Squad, cold, me.Town), ref look);
        if (stash) look.Stash = StorePickOf(me.Id, owner.StashStore(world, me.Squad, cold, me.At, me.Town));
    }

    /// <summary>
    /// A store finder's pick for <paramref name="id"/> (none: none).
    /// </summary>
    static StorePick? StorePickOf(CharacterId id, (string Id, Vector2 Spot, float Want, bool Room, bool Fighting)? found) =>
        found is var (store, spot, want, room, fighting) ? new StorePick(id, store, Spot(spot), want, room, fighting) : null;

    /// <summary>
    /// A storage the stash finder found (its room and desire are the goal's own).
    /// </summary>
    static StorePick? StorePickOf(CharacterId id, (string Id, Vector2 Spot)? found) =>
        StorePickOf(id, found is var (store, spot) ? (store, spot, 0, true, false) : null);

    /// <summary>
    /// A flat spot as a plan target's place (any floor).
    /// </summary>
    static Vector3 Spot(Vector2 spot) => new(spot.X, float.NaN, spot.Y);

    /// <summary>
    /// The watch finders: 212's prisoner with stolen goods in a cage of the member's own town, 158 / 283's stranger in its home, 216's building.
    /// </summary>
    void FindWatches(in Looker me, ref TownLook look)
    {
        var (world, slot) = (me.World, me.Slot);
        bool confiscates = me.Weighs(BitLootStolenGoods) && !me.Town.IsNone && owner.MyTown(world, me.Squad, me.Town)
            && MayRegister(me, me.ReadOnly && TownDutySystem.SiteRegistered(world, me.Town), ref look);
        if (confiscates && owner.Contraband(world, me.Town, me.Cold, me.ReadOnly) is ({ } cage, var prisoner))
            look.Prisoner = new WatchPick(me.Id, prisoner, cage.Position, cage.Id, null);

        bool shoos = me.Weighs(BitShooStrangers | BitShooStrangersPrivate);
        var stranger = shoos ? owner.Stranger(world, slot, me.Squad) : CharacterId.None;
        if (!stranger.IsNone) look.Stranger = new WatchPick(me.Id, stranger, world.Characters.Next[stranger.Slot].Position, null, null);

        if (me.Weighs(BitRunAroundTown) && owner.RansackTarget(world, me.Squad, slot, me.ReadOnly) is var (key, raid, door))
            look.Raid = new WatchPick(me.Id, CharacterId.None, raid, key, door);
    }

    /// <summary>
    /// Keeps a look's picks for <paramref name="slot"/>: each finder's pick, or none (the slot's pick goes).
    /// </summary>
    void Keep(int slot, in TownLook look)
    {
        if (look.Empty)
        {
            Forget(slot);
            return;
        }

        MarkLooked(slot);
        Set(_intruders, slot, look.Intruder);
        Set(_guests, slot, look.Guest);
        Set(_corpses, slot, look.Corpse);
        Set(_disposals, slot, look.Disposal);
        Set(_loads, slot, look.Load);
        Set(_food, slot, look.Food);
        Set(_loot, slot, look.Loot);
        Set(_stash, slot, look.Stash);
        Set(_prisoners, slot, look.Prisoner);
        Set(_strangers, slot, look.Stranger);
        Set(_raids, slot, look.Raid);
    }

    /// <summary>
    /// Keeps <paramref name="pick"/> for the slot, or drops the slot's pick for none.
    /// </summary>
    static void Set<T>(SortedDictionary<int, T> picks, int slot, T? pick) where T : struct
    {
        if (pick is { } kept) picks[slot] = kept;
        else picks.Remove(slot);
    }

    /// <summary>
    /// Drops every pick of the slot.
    /// </summary>
    void Forget(int slot)
    {
        if (slot >= _looked.Length || !_looked[slot]) return;

        _looked[slot] = false;
        _intruders.Remove(slot);
        _guests.Remove(slot);
        _corpses.Remove(slot);
        _disposals.Remove(slot);
        _loads.Remove(slot);
        _food.Remove(slot);
        _loot.Remove(slot);
        _stash.Remove(slot);
        _prisoners.Remove(slot);
        _strangers.Remove(slot);
        _raids.Remove(slot);
    }

    /// <summary>
    /// Drops the picks of slots that no longer hold the character that looked.
    /// </summary>
    void PruneAll(CharacterTable table)
    {
        GoalPicks.Prune(table, _intruders, static p => p.Id);
        GoalPicks.Prune(table, _guests, static p => p.Id);
        GoalPicks.Prune(table, _corpses, static p => p.Id);
        GoalPicks.Prune(table, _disposals, static p => p.Id);
        GoalPicks.Prune(table, _loads, static p => p.Id);
        GoalPicks.Prune(table, _food, static p => p.Id);
        GoalPicks.Prune(table, _loot, static p => p.Id);
        GoalPicks.Prune(table, _stash, static p => p.Id);
        GoalPicks.Prune(table, _prisoners, static p => p.Id);
        GoalPicks.Prune(table, _strangers, static p => p.Id);
        GoalPicks.Prune(table, _raids, static p => p.Id);
    }

    /// <summary>
    /// The asker's pick in <paramref name="picks"/>; null for none or another character's.
    /// </summary>
    static T? PickOf<T>(SortedDictionary<int, T> picks, in DutyAsk ask, Func<T, CharacterId> looker) where T : struct =>
        picks.TryGetValue(ask.Slot, out var pick) && looker(pick) == ask.Id ? pick : null;

    /// <summary>
    /// Adds the picks to the state hash, only while there are any.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (_intruders.Count + _guests.Count + _corpses.Count + _disposals.Count + _loads.Count + _food.Count + _loot.Count + _stash.Count
            + _prisoners.Count + _strangers.Count + _raids.Count == 0)
        {
            return;
        }

        hasher.Add(0x546F476C);   // "ToGl"
        HashBodies(ref hasher, _intruders);
        HashBodies(ref hasher, _guests);
        HashBodies(ref hasher, _corpses);
        HashDisposals(ref hasher);
        HashLoads(ref hasher);
        HashStores(ref hasher, _food);
        HashStores(ref hasher, _loot);
        HashStores(ref hasher, _stash);
        HashWatches(ref hasher, _prisoners);
        HashWatches(ref hasher, _strangers);
        HashWatches(ref hasher, _raids);
    }

    /// <summary>
    /// Hashes body picks.
    /// </summary>
    static void HashBodies(ref StateHasher hasher, SortedDictionary<int, BodyPick> picks)
    {
        hasher.Add(picks.Count);
        foreach (var (slot, p) in picks)
        {
            hasher.Add(slot);
            hasher.Add(p.Id);
            hasher.Add(p.Body);
            hasher.Add(p.At);
            hasher.Add(p.Lets);
        }
    }

    /// <summary>
    /// Hashes the disposal picks.
    /// </summary>
    void HashDisposals(ref StateHasher hasher)
    {
        hasher.Add(_disposals.Count);
        foreach (var (slot, p) in _disposals)
        {
            hasher.Add(slot);
            hasher.Add(p.Id);
            hasher.Add(Rng.StableHash(p.Machine.Id));
        }
    }

    /// <summary>
    /// Hashes the carriers' body picks.
    /// </summary>
    void HashLoads(ref StateHasher hasher)
    {
        hasher.Add(_loads.Count);
        foreach (var (slot, p) in _loads)
        {
            hasher.Add(slot);
            hasher.Add(p.Id);
            hasher.Add(p.Body);
            hasher.Add(p.Dead);
            hasher.Add(p.Friendly);
            hasher.Add(p.Cage);
            hasher.Add(p.ThrowOut);
            hasher.Add(p.Bed);
            hasher.Add(p.CageAt is { } cage ? Rng.StableHash(cage.Id) : 0UL);
            hasher.Add(p.BedAt is { } bed ? Rng.StableHash(bed.Id) : 0UL);
        }
    }

    /// <summary>
    /// Hashes store picks.
    /// </summary>
    static void HashStores(ref StateHasher hasher, SortedDictionary<int, StorePick> picks)
    {
        hasher.Add(picks.Count);
        foreach (var (slot, p) in picks)
        {
            hasher.Add(slot);
            hasher.Add(p.Id);
            hasher.Add(Rng.StableHash(p.Store));
            hasher.Add(p.Want);
            hasher.Add(p.Room);
            hasher.Add(p.AlliesFighting);
        }
    }

    /// <summary>
    /// Hashes watch picks.
    /// </summary>
    static void HashWatches(ref StateHasher hasher, SortedDictionary<int, WatchPick> picks)
    {
        hasher.Add(picks.Count);
        foreach (var (slot, p) in picks)
        {
            hasher.Add(slot);
            hasher.Add(p.Id);
            hasher.Add(p.Who);
            hasher.Add(p.At);
            hasher.Add(p.Key is { } key ? Rng.StableHash(key) : 0UL);
            hasher.Add(p.Door is { } door ? Rng.StableHash(door) : 0UL);
        }
    }

    #endregion

    #region Asking

    /// <summary>
    /// The desire of row 68 Lifting and of 223 (AI slot 59 <c>FUN_14059e1a0</c>, <b>Verified</b>) for a target that is no character
    /// (<c>DAT_14167e8d8</c>): the scorer clears a fresh candidate's target before it asks, so a new 273 or 223 scores this.
    /// </summary>
    const float LiftOther = 0.5f;

    /// <summary>
    /// The desire of 184 Ditching loot (<b>Verified</b>, its registration in <c>FUN_140319a60</c>).
    /// </summary>
    const float StashWant = 2;

    /// <summary>
    /// The town duty system that acts the goals out and owns the finders.
    /// </summary>
    TownDutySystem Owner => owner;

    /// <summary>
    /// The act-out record of the asker's goal, or null while the goal does not hold it.
    /// </summary>
    TownDuty? Held(in DutyAsk ask) => owner.ActOf(ask.Id, ask.Type);

    /// <summary>
    /// Row 68's desire (AI slot 59, <b>Verified</b>): 0 while the asker carries something, 1.0 for a character target, else <see cref="LiftOther"/>.
    /// The goal's own ask has the target the goal holds while it holds the asker (<paramref name="held"/>), none for a fresh candidate.
    /// </summary>
    static float LiftDesire(World world, in DutyAsk ask, bool held)
    {
        if (world.Characters.Cold(ask.Slot) is not { Carrying.IsNone: true }) return 0;

        return held || ask.Target.Character is not null ? 1 : LiftOther;
    }

    /// <summary>
    /// Whether the character weighs a goal that takes any carried body on, living or dead: to a cage (281) or out (224, 274).
    /// </summary>
    static bool TakesAnyBodyOn(World world, int slot) =>
        AiSystem.WeighsGoal(world, slot, TaskType.FindCageAndPutDeadguyIn)
        || AiSystem.WeighsGoal(world, slot, TaskType.TakeIntruderOutside)
        || AiSystem.WeighsGoal(world, slot, TaskType.TakeIntruderOutsideTown);

    /// <summary>
    /// Whether a living body the character lifts for 204, 273 or 223 has nowhere to go: it weighs none of the goals that take one on (112, 281,
    /// 224, 274). The lift goals end with the body on the shoulder, so such a carrier's next goal puts it down (69, for a list B's <c>!47</c>) and the
    /// finder gives it again, without end. Engine choice (#3443, as #2265 for corpses), with the Fixes option
    /// <see cref="Crime.ArrestSettings.LiftFix"/>: the lift's desire is then 0. The original lifts either way; in the base data every package with
    /// a lift goal has 112, so only a mod's package comes to this.
    /// </summary>
    internal static bool NowhereToTake(World world, int slot) =>
        world.SystemOf<Crime.ArrestSystem>() is not { LiftFix: false }
        && !AiSystem.WeighsGoal(world, slot, TaskType.FindCageAndPutIn) && !TakesAnyBodyOn(world, slot);

    /// <summary>
    /// <see cref="NowhereToTake"/> widened for 254's kidnap factor to the carried-body goals on any package of the squad's blackboard, not only
    /// the running package's lists (<see cref="NowhereToTake"/> itself is unchanged for 68/204/223/273, which ask for the running lists). A
    /// modded squad with 254 on a patrol, plain or override package and 112 (or 281, 224, 274) on a CannibalRetreat or CannibalsAtHome package
    /// of the same board otherwise deadlocks under <see cref="Crime.ArrestSettings.LiftFix"/>: CannibalRetreat starts only once someone
    /// carries, so refusing the lift until 112 is weighed prevents the very package holding 112 from starting.
    /// </summary>
    internal static bool NowhereToTakeOnBlackboard(World world, int slot, Blackboard board) =>
        NowhereToTake(world, slot) && !BlackboardListsBodyGoal(world, slot, board);

    /// <summary>
    /// Whether any slot package of <paramref name="board"/> holds a cage or carry-out goal (112, 281, 224, 274) in the member's own role list
    /// in this hour's window (the list that member would weigh if that package were the running one).
    /// </summary>
    static bool BlackboardListsBodyGoal(World world, int slot, Blackboard board)
    {
        if (world.Characters.Cold(slot) is not { Ai: { } mind } cold) return false;

        int role = (int)AiSystem.RoleOf(world, mind.Squad, world.Characters.IdOf(slot), cold);
        int hour = world.Hour;
        return board.AnySlottedPackage((Role: role, Hour: hour), static (key, package) =>
            key.Role < package.Roles.Length && ListTakesBodyOn(package.Roles[key.Role], key.Hour));
    }

    /// <summary>
    /// Whether <paramref name="goals"/> holds 112, 281, 224 or 274 in <paramref name="hour"/>'s window (pure read, no allocation).
    /// </summary>
    static bool ListTakesBodyOn(IReadOnlyList<AiGoal>? goals, int hour)
    {
        if (goals is null) return false;

        for (int i = 0; i < goals.Count; i++)
        {
            var g = goals[i];
            if (!g.InWindow(hour)) continue;
            if (g.Task.Type is TaskType.FindCageAndPutIn or TaskType.FindCageAndPutDeadguyIn
                or TaskType.TakeIntruderOutside or TaskType.TakeIntruderOutsideTown)
                return true;
        }

        return false;
    }

    /// <summary>
    /// A finder's answer: the act-out's planned target while the goal holds the asker (the original keeps the current goal's finder hand), else
    /// <paramref name="picked"/>; factor 1 with a target, else 0.
    /// </summary>
    float Find(in DutyAsk ask, PlanTarget picked, out PlanTarget target)
    {
        target = Held(ask) is { } held ? held.Planned : picked;
        return target.IsNone ? 0 : 1;
    }

    /// <summary>
    /// The states of a found character target (parallel: the last tick's places, cold state only serial steps write): 1 and 46 at it (the lift's
    /// reach), 7 down, 48 carried by the asker; null for the rest.
    /// </summary>
    bool? BodyState(World world, in DutyAsk ask, CharacterId body, StateType state)
    {
        var table = world.Characters;
        var cold = table.IsAlive(body) ? table.Cold(body.Slot) : null;
        return state switch
        {
            StateType.IsAtLocation or StateType.IsAtLocation46 => cold is not null && owner.Carry.AtBody(world, ask.Slot, body.Slot),
            StateType.IsTargetDown => CharacterFacts.TargetDown(cold),
            StateType.IsCarryingTarget => table.Cold(ask.Slot)?.Carrying == body,
            _ => null,
        };
    }

    /// <summary>
    /// The carried body's states, for any target: 99 the carried body is dead; 77, 81 and 100 (in a bed, a cage, a disposal) read as the asker
    /// carrying nothing any more (the put-in, lock-up or feed let it go); null for the rest.
    /// </summary>
    static bool? LoadState(World world, in DutyAsk ask, StateType state)
    {
        var table = world.Characters;
        var cold = table.Cold(ask.Slot);
        return state switch
        {
            StateType.IsCarriedDudeDead => cold is { Carrying.IsNone: false } c && table.IsAlive(c.Carrying)
                && table.Cold(c.Carrying.Slot)?.Medical is { Dead: true },
            StateType.IsCarriedDudeInBed or StateType.CarriedDudeNowInCage or StateType.CarriedDudeNowInDisposalMachine =>
                cold?.Carrying.IsNone ?? true,
            _ => null,
        };
    }

    /// <summary>
    /// State 1 at a found store, bed or disposal (the last tick's place): <c>isAtLocation</c> for a building (<c>AI::isWithinChoppingRange</c>
    /// <c>FUN_14059c6d0</c>, <b>Verified</b>), the act-out's own arrival test (<see cref="TownDutySystem.AtStore"/>,
    /// <see cref="FixtureRegistry.AtFixture"/>, <see cref="TownDutySystem.AtDisposal"/>); false without the building.
    /// </summary>
    static bool AtBuilding(World world, in DutyAsk ask, string? store = null, Fixture? bed = null, CorpseMachine? disposal = null)
    {
        ref readonly var me = ref world.Characters.Previous[ask.Slot];
        if (store is not null) return TownDutySystem.AtStore(world, me, store);
        if (bed is not null) return FixtureRegistry.AtFixture(bed, me.Position, me.Task == (byte)Movement.CharacterTask.GoTo);

        return disposal is { } machine && TownDutySystem.AtDisposal(world, me, machine);
    }

    /// <summary>
    /// The asker's carried body pick while it still carries that body, or null.
    /// </summary>
    LoadPick? Load(World world, in DutyAsk ask) =>
        PickOf(_loads, ask, p => p.Id) is { } load && world.Characters.Cold(ask.Slot)?.Carrying == load.Body ? load : null;

    /// <summary>
    /// The target of a found character pick (none without a body).
    /// </summary>
    static PlanTarget TargetOf(BodyPick? pick) => pick is { Body.IsNone: false } p ? PlanTarget.OfCharacter(p.Body, p.At) : default;

    /// <summary>
    /// The states of a found body target or, for any target, the carried body's (<see cref="BodyState"/>, <see cref="LoadState"/>).
    /// </summary>
    bool? LiftState(World world, in DutyAsk ask, StateType state) =>
        ask.Target is { Kind: PlanTarget.Found, Character: { } body } && BodyState(world, ask, body, state) is { } own
            ? own
            : LoadState(world, ask, state);

    #endregion

    #region Registration

    /// <summary>
    /// Registers the town goals with the rows of their plans the act-outs carry out (<see cref="DutyGoals.Register"/>).
    /// </summary>
    internal void Register(DutyGoals goals)
    {
        goals.Register(TaskType.PickupIntrudersTown, new Lifting(this, _intruders, TownDutyKind.Lift), TaskType.LiftPerson);
        goals.Register(TaskType.PickupIntruders, new Lifting(this, _guests, TownDutyKind.HomeLift), TaskType.LiftPerson);
        goals.Register(TaskType.FindADeadGuy, new Lifting(this, _corpses, TownDutyKind.CorpseLift), TaskType.LiftPerson);
        goals.Register(TaskType.DeadGuysGoInThePot, new Disposing(this), TaskType.FeedCorpseIntoMachine, TaskType.FindADeadGuy, TaskType.LiftPerson);
        goals.Register(TaskType.FindCageAndPutIn, new Caging(this), TaskType.PutInCage);
        goals.Register(TaskType.FindCageAndPutDeadguyIn, new Caging(this), TaskType.PutInCage);
        goals.Register(TaskType.TakeIntruderOutside, new CarryingOut(this));
        goals.Register(TaskType.TakeIntruderOutsideTown, new CarryingOut(this));
        goals.Register(TaskType.FindBedAndPutIn, new Bedding(this), TaskType.PutSomeoneInBed);
        goals.Register(TaskType.AquireFoodAtHomebase, new FoodRun(this), TaskType.GrabOneFood);
        goals.Register(TaskType.LootFoodAndStuff, new FoodLooting(this), TaskType.LootContainer);
        goals.Register(TaskType.PutLootInStorage, new Stashing(this), TaskType.FillMachine);
        goals.Register(TaskType.LootStolenGoods, new Confiscating(this), TaskType.Pickup);
        goals.Register(TaskType.ShooStrangersOutOfMyBuilding, new Shooing(this), TaskType.SendDialogueSignalWithoutMoving);
        goals.Register(TaskType.ShooStrangersOutOfMyBuildingIfPrivate, new Shooing(this), TaskType.SendDialogueSignalWithoutMoving);
        goals.Register(TaskType.RunAroundTownLookingForPeople, new Ransacking(this), TaskType.EnterBuilding);
    }

    #endregion

    #region Lifts and the carried body

    /// <summary>
    /// 273 Remove Intruder, 223 Remove Home Intruder and 138 Find corpses (plan <c>[67, 68, goal]</c>, the finder on the goal's row): the member
    /// lifts the body its finder gives; the goal is done once the body is on its shoulder (the goal row's list A is empty, so the plan ends with
    /// row 68), and the carried body's goals take it on.
    /// </summary>
    sealed class Lifting(TownGoals goals, SortedDictionary<int, BodyPick> picks, TownDutyKind kind) : IDutyGoal
    {
        /// <summary>
        /// Row 68's desire (<see cref="LiftDesire"/>); 223's is the same (slot 59); 273's (AI slot 60 <c>FUN_140597f20</c>, <b>Verified</b>) is
        /// that, 0 where its town test fails (<see cref="TownDutySystem.TownLets"/>); 138's (<b>Verified</b>) 1.0, 0 on Hold or while carrying, and
        /// (engine choice, #2265) 0 when the member has no usable free disposal and weighs no other carried-corpse goal (281, 224, 274) so it does
        /// not lift a corpse only for another goal to put it down again in a loop. 273's and 223's are 0 too while no goal takes the body on
        /// (<see cref="NowhereToTake"/>), and 223's while the body would come back to the home (<see cref="BackInHome"/>).
        /// </summary>
        public float Desire(World world, in DutyAsk ask)
        {
            if (ask.Row == TaskType.LiftPerson) return LiftDesire(world, ask, false);
            if (ask.Type == TaskType.FindADeadGuy)
                return HasCorpseDestination(world, ask) ? CorpseDesire(world, ask) : 0;

            float lift = LiftDesire(world, ask, goals.Held(ask) is not null);
            if (lift <= 0 || NowhereToTake(world, ask.Slot)) return 0;

            var pick = PickOf(picks, ask, p => p.Id);
            if (ask.Type == TaskType.PickupIntruders) return pick is { Lets: false } ? 0 : lift;

            return pick is { Lets: true } ? lift : 0;
        }

        /// <summary>
        /// Whether the member has somewhere to take a lifted corpse: a usable free disposal for 137, or another carried-corpse goal (281, 224, 274).
        /// </summary>
        bool HasCorpseDestination(World world, in DutyAsk ask) =>
            PickOf(goals._disposals, ask, p => p.Id) is not null || TakesAnyBodyOn(world, ask.Slot);

        /// <summary>
        /// The body the goal's finder gives (273 <c>FUN_14099c250</c>, 223 <c>FUN_14099c110</c>, 138 <see cref="CorpseDisposal.FindCorpse"/>).
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target) => goals.Find(ask, TargetOf(PickOf(picks, ask, p => p.Id)), out target);

        /// <summary>
        /// The body's states (<see cref="LiftState"/>).
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state) => goals.LiftState(world, ask, state);

        /// <summary>
        /// Lifts the plan's body (<see cref="TownDutySystem.StartLift"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) => goals.Owner.StartLift(world, ask, plan, kind);

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    /// <summary>
    /// 138's desire (AI slot <c>FUN_140599480</c>, <b>Verified</b>), also as row 138 of 137's plan: 1.0, 0 on Hold or while carrying.
    /// </summary>
    static float CorpseDesire(World world, in DutyAsk ask) =>
        world.Characters.Cold(ask.Slot) is { Carrying.IsNone: true } cold && (cold.Orders & CharacterOrders.Hold) == 0 ? 1 : 0;

    /// <summary>
    /// 137 Corpse disposal (list B 99 a dead body carried; plan <c>[1, 136, 137]</c> while carrying one, else <c>[67, 68, 138, 137]</c>): a carrier
    /// walks the corpse to the disposal its finder gives and feeds it in; a member carrying none lifts the corpse row 138's finder gives first
    /// (the plan ends with the lift, as row 138 is skipped once its list A holds) and weighs 137 again with it on its shoulder.
    /// </summary>
    sealed class Disposing(TownGoals goals) : IDutyGoal
    {
        /// <summary>
        /// 137's desire (AI slot 43 <c>FUN_1406415a0</c>, <b>Verified</b>) and row 136's (slot 19) 1.0; row 138's <see cref="CorpseDesire"/>; row
        /// 68's <see cref="LiftDesire"/>.
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => ask.Row switch
        {
            TaskType.FindADeadGuy => CorpseDesire(world, ask),
            TaskType.LiftPerson => LiftDesire(world, ask, false),
            _ => 1,
        };

        /// <summary>
        /// Row 137's disposal (<c>FUN_1408d1090</c> over <see cref="CorpseDisposal.Find"/>), or row 138's corpse.
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target)
        {
            if (ask.Row == TaskType.FindADeadGuy) return goals.Find(ask, TargetOf(PickOf(goals._corpses, ask, p => p.Id)), out target);

            var picked = PickOf(goals._disposals, ask, p => p.Id) is { } d ? PlanTarget.OfPlace(d.Machine.Position) : default;
            return goals.Find(ask, picked, out target);
        }

        /// <summary>
        /// The corpse's states (<see cref="LiftState"/>); at the disposal (state 1) for its place.
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state)
        {
            if (ask.Target is { Kind: PlanTarget.Found, Character: null } && state is StateType.IsAtLocation)
                return AtBuilding(world, ask, disposal: goals.Held(ask)?.Machine ?? PickOf(goals._disposals, ask, p => p.Id)?.Machine);

            return goals.LiftState(world, ask, state);
        }

        /// <summary>
        /// Walks the carried corpse to the disposal, or lifts the plan's corpse (<see cref="TownDutySystem.StartDisposal"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) =>
            goals.Owner.StartDisposal(world, ask, plan, PickOf(goals._disposals, ask, p => p.Id)?.Machine);

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    /// <summary>
    /// 112 FIND_CAGE_AND_PUT_IN (a living body, list B <c>!99</c>) and 281 FIND_CAGE_AND_PUT_DEADGUY_IN (plan <c>[1, 108, goal]</c>): the carrier
    /// walks the body to the cage its finder gives and locks it up there.
    /// </summary>
    sealed class Caging(TownGoals goals) : IDutyGoal
    {
        /// <summary>
        /// The goal's desire, <see cref="TownDutySystem.CageDesire"/> (<b>Verified</b>), as of the look; row 108's (slot 19) 1.0.
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => ask.Row == TaskType.PutInCage ? 1 : goals.Load(world, ask)?.Cage ?? 0;

        /// <summary>
        /// The cage finder's pick (<c>FUN_1408d0d30</c>: 1.0 with a free cage, <see cref="TownDutySystem.Cage"/>).
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target)
        {
            var picked = goals.Load(world, ask) is { CageAt: { } cage } ? PlanTarget.OfFixture(cage.Id, cage.Position) : default;
            return goals.Find(ask, picked, out target);
        }

        /// <summary>
        /// At the cage (state 1, <see cref="FixtureRegistry.AtCage"/>), the cage free (73), and the carried body's states.
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state)
        {
            if (ask.Target is { Kind: PlanTarget.Found, Fixture: { } id } && world.Fixtures.Find(id) is { } cage)
            {
                var at = world.Characters.Previous[ask.Slot].Position;
                if (state == StateType.IsAtLocation) return world.Fixtures.AtCage(cage, at, false, world.Walkability);
                if (state == StateType.MachineHasFreeOperatorSlot) return FixtureRegistry.IsFree(world.Characters, cage);
            }

            return LoadState(world, ask, state);
        }

        /// <summary>
        /// Walks the body to the plan's cage (<see cref="TownDutySystem.StartCage"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) => goals.Owner.StartCage(world, ask, plan);

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    /// <summary>
    /// 224 Intruder out and 274 Throwing out (the goal row acts; list A 137 / 164, list B 47): the carrier walks the body past its home's first
    /// door (224) or to its town's point outside the gates (274) and lets it go there.
    /// </summary>
    sealed class CarryingOut(TownGoals goals) : IDutyGoal
    {
        /// <summary>
        /// <see cref="TownDutySystem.ThrowOutDesire"/> (<b>Verified</b>), as of the look.
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => goals.Load(world, ask)?.ThrowOut ?? 0;

        /// <summary>
        /// 137 INTRUDER_IS_OUTSIDE (<c>FUN_140598ef0</c>) and 164 INTRUDER_IS_OUTSIDE_GATES (<c>FUN_140598fa0</c>, both <b>Verified</b>), of the
        /// carried body when the target is none: true with no intruder or a friendly one, false while the asker carries it (both need it no longer
        /// carried by the asker); the carried body's other states.
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state)
        {
            if (state is not (StateType.IntruderIsOutside or StateType.IntruderIsOutsideGates)) return LoadState(world, ask, state);
            if (world.Characters.Cold(ask.Slot) is not { Carrying.IsNone: false }) return true;

            return goals.Load(world, ask) is { Friendly: true };
        }

        /// <summary>
        /// Walks the body out (<see cref="TownDutySystem.StartCarryOut"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) => goals.Owner.StartCarryOut(world, ask);

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    /// <summary>
    /// 106 Find and put in bed (plan <c>[1, 99, 106]</c>): the carrier walks the body to the bed its finder gives and lays it in
    /// (<see cref="BedSystem.PutIn"/>).
    /// </summary>
    sealed class Bedding(TownGoals goals) : IDutyGoal
    {
        /// <summary>
        /// The goal's desire, <see cref="BedSystem.PutInDesire"/> (<c>FUN_1405a0d50</c>, <b>Verified</b>), as of the look; row 99's (slot 19) 1.0.
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => ask.Row == TaskType.PutSomeoneInBed ? 1 : goals.Load(world, ask)?.Bed ?? 0;

        /// <summary>
        /// The bed search's pick (<c>FUN_1408cfe00</c>, <see cref="BedSystem.FindForCarrier"/>).
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target)
        {
            var picked = goals.Load(world, ask) is { BedAt: { } bed } ? PlanTarget.OfFixture(bed.Id, bed.Position) : default;
            return goals.Find(ask, picked, out target);
        }

        /// <summary>
        /// At the bed (state 1) and the carried body's states.
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state)
        {
            if (state == StateType.IsAtLocation && ask.Target is { Kind: PlanTarget.Found } bed)
                return AtBuilding(world, ask, bed: bed.Fixture is { } id ? world.Fixtures.Find(id) : null);

            return LoadState(world, ask, state);
        }

        /// <summary>
        /// Walks the body to a bed (<see cref="TownDutySystem.StartBed"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) => goals.Owner.StartBed(world, ask, plan);

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    #endregion

    #region Stores

    /// <summary>
    /// 243 Getting food (plan <c>[1, 244, 243]</c>; a ditch first when 244's room test fails, the planner's 114 and 93): the member walks to the
    /// store its finder gives and takes one food item (244).
    /// </summary>
    sealed class FoodRun(TownGoals goals) : IDutyGoal
    {
        /// <summary>
        /// 243's desire (AI slots 26, 24, 25, <b>Verified</b>, docs/game/character-stats.md "Food from storage"), as of the look; row 244's 1.0.
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => ask.Row == TaskType.GrabOneFood ? 1 : PickOf(goals._food, ask, p => p.Id)?.Want ?? 0;

        /// <summary>
        /// The food store finder's pick (<c>FUN_1408cb650</c>, <see cref="TownDutySystem.Store"/>).
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target) => goals.FindStore(goals._food, ask, out target);

        /// <summary>
        /// At the store (1), food carried (149, <c>gotAFoodItem</c>), room for the item (82) and allies fighting (12) as of the look.
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state) => state switch
        {
            StateType.GotAFoodItem => world.Characters.Cold(ask.Slot) is { } cold && TownDutySystem.HoldsFood(cold),
            StateType.GotInventoryRoomForResources => PickOf(goals._food, ask, p => p.Id)?.Room ?? true,
            StateType.IsAlliesFighting => PickOf(goals._food, ask, p => p.Id)?.AlliesFighting ?? false,
            _ => goals.StoreState(world, ask, state, goals._food),
        };

        /// <summary>
        /// Walks to the plan's store (<see cref="TownDutySystem.StartStoreRun"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) =>
            goals.Owner.StartStoreRun(world, ask, plan, TownDutyKind.Food, goals.StoreOf(goals._food, ask));

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    /// <summary>
    /// 131 Looting food (plan <c>[1, 284, 131]</c>): the member walks to the store its finder gives and loots its first record (284).
    /// </summary>
    sealed class FoodLooting(TownGoals goals) : IDutyGoal
    {
        /// <summary>
        /// 131's desire and row 284's (slot 19) 1.0.
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => 1;

        /// <summary>
        /// The food store finder's pick (<c>FUN_1408cb650</c>, a looter's: the looter's own stores left out).
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target) => goals.FindStore(goals._loot, ask, out target);

        /// <summary>
        /// At the store (1), loot taken (68, <see cref="LootFrom"/>) and room (82) as of the look.
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state) => state switch
        {
            StateType.HaveSomeLootFrom => LootFrom(world, ask),
            StateType.GotInventoryRoomForResources => PickOf(goals._loot, ask, p => p.Id)?.Room ?? true,
            _ => goals.StoreState(world, ask, state, goals._loot),
        };

        /// <summary>
        /// Walks to the plan's store (<see cref="TownDutySystem.StartStoreRun"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) =>
            goals.Owner.StartStoreRun(world, ask, plan, TownDutyKind.LootFood, goals.StoreOf(goals._loot, ask));

        /// <summary>
        /// State 68 <c>HAVE_SOME_LOOT_FROM</c>: the evaluator of state 66 (<c>FUN_140597530</c>, the same function in the state table
        /// <c>FUN_140610250</c>, <b>Verified</b>), the looter carries the store's output item
        /// (<see cref="Production.ProductionSystem.CarriesOutputOf"/>); a container, with no storage cast, has none, so false.
        /// </summary>
        bool LootFrom(World world, in DutyAsk ask) =>
            goals.StoreOf(goals._loot, ask) is { } store && world.Machines.Find(store.Id) is { } machine
            && world.Characters.Cold(ask.Slot) is { } cold && Production.ProductionSystem.CarriesOutputOf(cold, machine);

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    /// <summary>
    /// 184 Ditching loot (list A <c>!121</c>, plan <c>[1, 93, 184]</c>): the member walks to the storage its finder gives and puts its stolen goods in
    /// (93).
    /// </summary>
    sealed class Stashing(TownGoals goals) : IDutyGoal
    {
        /// <summary>
        /// 184's desire <see cref="StashWant"/>; row 93's 1.0.
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => ask.Row == TaskType.FillMachine ? 1 : StashWant;

        /// <summary>
        /// The storage finder's pick (<c>FUN_14059b040</c>, <see cref="TownDutySystem.StashStore"/>).
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target) => goals.FindStore(goals._stash, ask, out target);

        /// <summary>
        /// At the storage (1); 62 and 67 of the storage read as stolen goods still carried (the finder found it taking one), 63 never.
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state) => state switch
        {
            StateType.MachineHasEmptyInputs or StateType.HaveSomeResourcesFor when ask.Target.Kind == PlanTarget.Found =>
                world.Characters.Cold(ask.Slot) is { } cold && TownDutySystem.CarriesLoot(world, cold),
            StateType.IsMachineOutputFull when ask.Target.Kind == PlanTarget.Found => false,
            _ => goals.StoreState(world, ask, state, goals._stash),
        };

        /// <summary>
        /// Walks to the plan's storage (<see cref="TownDutySystem.StartStoreRun"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) =>
            goals.Owner.StartStoreRun(world, ask, plan, TownDutyKind.Stash, goals.StoreOf(goals._stash, ask));

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    /// <summary>
    /// A store finder's answer (<see cref="Find(in DutyAsk, PlanTarget, out PlanTarget)"/>) from <paramref name="picks"/>.
    /// </summary>
    float FindStore(SortedDictionary<int, StorePick> picks, in DutyAsk ask, out PlanTarget target)
    {
        var picked = PickOf(picks, ask, p => p.Id) is { } pick ? PlanTarget.OfPlace(pick.At) : default;
        return Find(ask, picked, out target);
    }

    /// <summary>
    /// The store of the asker's pick in <paramref name="picks"/> and where it walks, or null.
    /// </summary>
    (string Id, Vector3 At)? StoreOf(SortedDictionary<int, StorePick> picks, in DutyAsk ask) =>
        PickOf(picks, ask, p => p.Id) is { } pick ? (pick.Store, pick.At) : null;

    /// <summary>
    /// At a found store (state 1, <see cref="AtBuilding"/>): the held errand's store, else the asker's pick in <paramref name="picks"/>; null for
    /// the rest.
    /// </summary>
    bool? StoreState(World world, in DutyAsk ask, StateType state, SortedDictionary<int, StorePick> picks)
    {
        if (state != StateType.IsAtLocation || ask.Target.Kind != PlanTarget.Found) return null;

        return AtBuilding(world, ask, store: Held(ask)?.Target ?? PickOf(picks, ask, p => p.Id)?.Store);
    }

    #endregion

    #region Watches

    /// <summary>
    /// 212 Confiscating goods (plan <c>[1, 3, 212]</c>): the guard walks to the cage of the prisoner its finder gives and takes the stolen goods.
    /// </summary>
    sealed class Confiscating(TownGoals goals) : IDutyGoal
    {
        /// <summary>
        /// 212's desire (slot 19) 1.0; row 3's (AI slot 72 <c>FUN_140792650</c>, <b>Verified</b>) 0 while the guard is down, else 1.0.
        /// </summary>
        public float Desire(World world, in DutyAsk ask)
        {
            if (ask.Row != TaskType.Pickup) return 1;

            return world.Characters.Cold(ask.Slot) is { } cold && !CharacterFacts.Down(cold) ? 1 : 0;
        }

        /// <summary>
        /// <c>AI::findPrisonerWithContraband</c>'s pick (<c>FUN_1408cf6a0</c>, <see cref="TownDutySystem.Contraband"/>): the prisoner at its cage.
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target)
        {
            var picked = PickOf(goals._prisoners, ask, p => p.Id) is { } p ? PlanTarget.OfCharacter(p.Who, p.At) : default;
            return goals.Find(ask, picked, out target);
        }

        /// <summary>
        /// At the prisoner's cage (1), its stolen goods still there (15) or taken (3).
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state)
        {
            if (ask.Target is not { Kind: PlanTarget.Found, Character: { } prisoner }) return null;

            var table = world.Characters;
            var guard = table.Cold(ask.Slot);
            var held = table.IsAlive(prisoner) ? table.Cold(prisoner.Slot) : null;
            var cage = held?.InWhat is { } id ? world.Fixtures.Find(id) : null;
            bool stolen = guard is not null && held is { Inventory: not null } && goals.Owner.CanConfiscate(world, guard, held);
            return state switch
            {
                StateType.IsAtLocation => cage is not null && world.Fixtures.AtCage(cage, table.Previous[ask.Slot].Position, false, world.Walkability),
                StateType.IsItemLootable => stolen,
                StateType.IsSubjectInInventory => !stolen,
                _ => null,
            };
        }

        /// <summary>
        /// Walks to the prisoner's cage (<see cref="TownDutySystem.StartConfiscate"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) => goals.Owner.StartConfiscate(world, ask, plan);

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    /// <summary>
    /// 158 / 283 Shooing (list A <c>!108</c>, plan <c>[161, goal]</c>): the member walks at the stranger its finder gives and sends it the shoo event
    /// until it leaves.
    /// </summary>
    sealed class Shooing(TownGoals goals) : IDutyGoal
    {
        /// <summary>
        /// 158's desire and row 161's (slot 19) 1.0; 283's (AI slot 71, <b>Verified</b>) 1.0 while the squad's home resolves and is not public.
        /// </summary>
        public float Desire(World world, in DutyAsk ask)
        {
            if (ask.Row != TaskType.ShooStrangersOutOfMyBuildingIfPrivate) return 1;

            return Crime.CrimeSystem.HomeOf(ask.Squad) is { } home && !world.Fixtures.IsPublic(home.Key) ? 1 : 0;
        }

        /// <summary>
        /// <c>AI::findStrangersInMyBuilding</c>'s pick (<c>FUN_1408ced70</c>, <see cref="TownDutySystem.Stranger"/>).
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target)
        {
            var picked = PickOf(goals._strangers, ask, p => p.Id) is { } p ? PlanTarget.OfCharacter(p.Who, p.At) : default;
            return goals.Find(ask, picked, out target);
        }

        /// <summary>
        /// 110 (the dialogue delivered) false while the shoo runs: the act-out ends the goal.
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state) =>
            state == StateType.IsDialogDelivered110 && ask.Target.Kind == PlanTarget.Found ? false : null;

        /// <summary>
        /// Starts the shoo of the plan's stranger (<see cref="TownDutySystem.StartShoo"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) => goals.Owner.StartShoo(world, ask, plan);

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    /// <summary>
    /// 216 Ransacking town (list B 5, plan <c>[156, 216]</c>, <c>[6, 156, 216]</c> with no weapon drawn: the AI's step 6 draws it): the member runs
    /// into the building its finder draws; the goal is done once inside.
    /// </summary>
    sealed class Ransacking(TownGoals goals) : IDutyGoal
    {
        /// <summary>
        /// 216's desire (slot 19) 1.0; row 156's (<c>FUN_140317c00</c>, <b>Verified</b>) 0 once inside the target building (state 107,
        /// <c>FUN_14059a4b0</c>, as <see cref="State"/> reads it), else 1.0.
        /// </summary>
        public float Desire(World world, in DutyAsk ask) =>
            ask.Row == TaskType.EnterBuilding && State(world, ask, StateType.AmInsideTargetBuilding) == true ? 0 : 1;

        /// <summary>
        /// <c>AI::findRandomBuildingInTown</c>'s draw (<c>FUN_1408cb510</c>, <see cref="TownDutySystem.RansackTarget"/>), one per look.
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target)
        {
            var picked = PickOf(goals._raids, ask, p => p.Id) is { } p ? PlanTarget.OfPlace(p.At) : default;
            return goals.Find(ask, picked, out target);
        }

        /// <summary>
        /// Inside the building (107); its way in (59, 90) as the finder found it (a building without one is not drawn).
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state)
        {
            if (ask.Target.Kind != PlanTarget.Found) return null;

            return state switch
            {
                StateType.AmInsideTargetBuilding => world.Sight.LocationBuildingOf(ask.Slot) is { } inside && inside == goals.RaidKey(ask),
                StateType.DestinationIsAccessible or StateType.DestinationNotBlockedByFortifications => true,
                _ => null,
            };
        }

        /// <summary>
        /// Runs to the plan's building (<see cref="TownDutySystem.StartRansack"/>).
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) =>
            goals.Owner.StartRansack(world, ask, plan, PickOf(goals._raids, ask, p => p.Id) is { } p ? (p.Key!, p.Door, p.At) : null);

        /// <summary>
        /// The member is no longer held.
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Owner.EndGoal(world, slot, id, why);
    }

    /// <summary>
    /// The building of the asker's ransack: its act-out's while the goal holds it, else its pick's.
    /// </summary>
    string? RaidKey(in DutyAsk ask) => Held(ask)?.Target ?? PickOf(_raids, ask, p => p.Id)?.Key;

    #endregion
}
