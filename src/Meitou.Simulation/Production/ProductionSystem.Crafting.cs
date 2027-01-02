using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Production;

/// <summary>
/// Crafting benches (docs/game/buildings-production.md "Crafting", docs/simulation.md "Production"): a queue per bench, worked by its operators; each
/// craft binds the bench's input sections to its ingredients, draws them as the work goes, and puts the finished item into the bench's output.
/// </summary>
public sealed partial class ProductionSystem
{
    /// <summary>
    /// How many crafts a bench's queue holds (engine choice; the original's limit is Unknown).
    /// </summary>
    public const int MaxCraftQueue = 20;

    /// <summary>
    /// The cache of <see cref="EverEnabled"/>.
    /// </summary>
    HashSet<(CraftKind, string)>? _everEnabled;

    /// <summary>
    /// The benches' published craft options (<see cref="CraftsView(World, PlayerFaction)"/>), one cache per human faction by
    /// <see cref="PlayerFaction.Ordinal"/> (the unlocks are the faction's).
    /// </summary>
    readonly List<CraftOptionsCache> _craftOptions = [];

    /// <summary>
    /// The benches' published smiths (<see cref="SmithsView"/>).
    /// </summary>
    readonly SmithViewCache _smiths;

    /// <summary>
    /// The crafting stations each human faction lists (<see cref="CraftStationsView(World, PlayerFaction)"/>): found once for the factions of a
    /// send, and a faction's list handed out again while unchanged.
    /// </summary>
    CraftStationViews CraftStations => field ??= new CraftStationViews(StandingStation, this, StationName);

    /// <summary>
    /// The machines contributing to each settlement's crafting bills.
    /// </summary>
    CraftBillStocks BillStocks => field ??= new CraftBillStocks(this);

    /// <summary>
    /// The crafts some research can unlock; a record no research enables is never offered (<see cref="EverOffered"/>).
    /// </summary>
    HashSet<(CraftKind, string)> EverEnabled()
    {
        if (_everEnabled is not null) return _everEnabled;
        _allResearch ??= ResearchData.LoadAll(_db);
        return _everEnabled = [.. _allResearch.SelectMany(r => r.EnableCrafts.Select(e => (e.Kind, e.Id)))];
    }

    /// <summary>
    /// Whether a finished research has enabled the craft: the original's bench keeps of each of its lists only the records the research has
    /// unlocked (<c>FUN_1402bbd20</c> -> <c>FUN_1402ca390</c> over <c>FUN_14082f1b0</c>, <b>Verified</b> by disassembly), so a record no research enables
    /// (the Thief Arm and the Stable Arm, #1338) is never made.
    /// </summary>
    static bool Unlocked(ResearchState research, CraftKind kind, string id) => research.UnlockedCrafts.Contains((kind, id));

    /// <summary>
    /// Whether the player can queue an option now: its record (and a weapon's model) unlocked. A weapon's type and model must each have been
    /// enabled by a finished research: the original's bench lists only the research-unlocked WEAPON and MATERIAL_SPECS_WEAPON records its
    /// <c>weapon crafts</c> hold (<c>FUN_1402bbd20</c> over <c>FUN_14082f1b0</c>, <b>Verified</b>), so a model no research enables (Edge Type 2
    /// and 3) is never made to order (#1227). The bench's <c>tech level</c> refuses nothing (<see cref="CraftBench.TechLevel"/>, #3956).
    /// </summary>
    public bool CanCraft(World world, CraftBench bench, CraftOption option) => CanCraft(world.Research, bench, option);

    /// <summary>
    /// <see cref="CanCraft(World, CraftBench, CraftOption)"/> by the research <paramref name="research"/>.
    /// </summary>
    public bool CanCraft(ResearchState research, CraftBench bench, CraftOption option) =>
        (option.Kind == CraftKind.Weapon ? Researched(research, option.Item) : Unlocked(research, option.Kind, option.Item))
            && (option.Model is null || Researched(research, option.Model));

    /// <summary>
    /// Whether a finished research has enabled the weapon type or model <paramref name="id"/>.
    /// </summary>
    static bool Researched(ResearchState research, string id) => research.UnlockedCrafts.Contains((CraftKind.Weapon, id));

    /// <summary>
    /// Whether some research could enable the option: its record (a weapon's type and model each) is in a research's enable lists. The original's
    /// bench never lists one that cannot be (<see cref="CanCraft"/>), so the Craft tab leaves it out.
    /// </summary>
    bool EverOffered(CraftOption option) =>
        EverEnabled().Contains((option.Kind, option.Item))
            && (option.Model is null || EverEnabled().Contains((CraftKind.Weapon, option.Model)));

    /// <summary>
    /// The recipe of a bench option on the machine.
    /// </summary>
    CraftRecipe RecipeOf(Machine m, CraftOption option) => m.Data.Craft!.Recipe(_db, _constants, option, m.Data.CraftConsumes);

    /// <summary>
    /// The research of the human faction that owns the machine's building, the first's for a machine of none.
    /// </summary>
    ResearchState BenchOwnerResearch(World world, Machine m) => world.Players.ResearchOf(Site(world, m)?.Owner ?? -1);

    /// <summary>
    /// Queues a craft (its count, up to <see cref="MaxCraftQueue"/>) when the bench offers it and the player can craft it, and binds the sections to
    /// the first job. The research of the faction that orders it counts, which its ITEMS list is made by (<see cref="CraftsView(World, PlayerFaction)"/>),
    /// so an ally's bench makes what is listed there (#4163); its owner's counts too.
    /// </summary>
    void QueueCraft(World world, QueueCraft order)
    {
        if (world.Machines.Find(order.Site) is not { Craft: { } state, Data.Craft: { } bench } m) return;
        if (bench.Options.FirstOrDefault(o => o.Key == order.Option) is not { } option) return;
        if (!(world.Players.SeatOf(order) is { } seat && CanCraft(seat.Faction.Research, bench, option))
            && !CanCraft(BenchOwnerResearch(world, m), bench, option)) return;

        int add = order.RowsToAdd(state.Queue.Count);
        if (add <= 0) return;

        var recipe = RecipeOf(m, option);
        var bill = order.NewBill();
        if (bill is not null)
        {
            if (state.Queue.Any(job => job.Bill?.Id == bill.Id)) return;

            state.Queue.Add(new CraftJob(recipe) { Bill = bill });
        }
        else
        {
            for (int i = 0; i < add; i++) state.Queue.Add(new CraftJob(recipe));
        }

        state.QueueRevision++;
        if (bill is not null) RefreshCraftBills(world);
        if (state.NextCraft is { } next) Bind(world, m, state, next);
        world.Machines.Touch();
    }

    /// <summary>
    /// Adjusts a bill while preserving its progress and place in the queue.
    /// </summary>
    void AdjustBill(World world, AdjustCraftBill order)
    {
        if (!order.HasValidDelta || world.Machines.Find(order.Site) is not { Craft: { } state } m
            || state.Queue.Find(job => job.Bill?.Id == order.BillId) is not { Bill: { } bill } job) return;

        ReplaceBill(world, m, state, job, bill.Adjusted(order.Delta));
    }

    /// <summary>
    /// Applies an edit to the matching bill, keeping any in-progress work.
    /// </summary>
    void EditBill(World world, EditCraftBill order)
    {
        if (world.Machines.Find(order.Site) is not { Craft: { } state } m || order.Settings is null
            || state.Queue.Find(job => job.Bill?.Id == order.BillId) is not { Bill: { } bill } job) return;

        ReplaceBill(world, m, state, job, bill.Edited(order.Settings, order.PreserveRemaining));
    }

    /// <summary>
    /// Gives <paramref name="job"/> its changed <paramref name="bill"/>, with its stock counted again and the bench's sections bound to the craft
    /// that runs now. A finished bill turned from a stock target back to a count starts its next round if the bench repeats.
    /// </summary>
    void ReplaceBill(World world, Machine m, CraftState state, CraftJob job, CraftBill bill)
    {
        job.Bill = state.Repeat ? bill.NextRound() ?? bill : bill;
        RefreshCraftBills(world);
        if (state.NextCraft is { } next) Bind(world, m, state, next);
        world.Machines.Touch();
    }

    /// <summary>
    /// Sets a bench's repeat flag (<see cref="CraftState.SetRepeat"/>) and binds its sections to the craft that runs now.
    /// </summary>
    void SetRepeat(World world, Machine m, CraftState state, bool repeat)
    {
        state.SetRepeat(repeat);
        if (state.NextCraft is { } next) Bind(world, m, state, next);
        world.Machines.Touch();
    }

    /// <summary>
    /// Recounts each settlement with crafting bills once and updates its stock-target latches.
    /// </summary>
    void RefreshCraftBills(World world)
    {
        foreach (var (machine, stock) in BillStocks.Count(world, SiteStamp(world)))
        {
            var craft = machine.Craft!;
            craft.BillStock = stock.Totals;
            craft.GradedBillStock = stock.GradedTotals;

            var before = craft.NextCraft;
            bool latchChanged = false;
            foreach (var job in craft.Queue)
            {
                if (job.UpdateStock(stock)) latchChanged = true;
            }

            if (!latchChanged) continue;

            if (craft.NextCraft is { } next && next != before) Bind(world, machine, craft, next);
            world.Machines.Touch();
        }
    }

    /// <summary>
    /// Whether <paramref name="cold"/> keeps <paramref name="item"/>, which a stock bill of its <paramref name="bench"/> makes, because no storage
    /// in the <paramref name="reach"/> of its job there takes it (<see cref="TakeToPack"/> put it in the bag for good).
    /// </summary>
    internal bool KeepsMade(World world, CharacterCold cold, Machine bench, ItemInstance item, Player.HaulReach? reach) =>
        bench.Craft is { } craft && StocksItem(craft, item.Record) && Site(world, bench.Site) is { } site
            && StorageFor(world, site, item, cold, reach: reach) is null;

    /// <summary>
    /// Whether <paramref name="m"/> works with <paramref name="record"/> now: an input of it, at a crafting bench of the craft it is on.
    /// </summary>
    internal static bool UsesUp(Machine m, string record)
    {
        if (m.Craft is { NextCraft: null }) return false;

        foreach (var input in m.Inputs)
        {
            if (input.Takes(record)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether a bill of <paramref name="craft"/> keeps a stock of <paramref name="record"/>.
    /// </summary>
    static bool StocksItem(CraftState craft, string record)
    {
        foreach (var job in craft.Queue)
        {
            if (job.Option.Item == record && job.Bill?.Settings.StockTarget is not null) return true;
        }

        return false;
    }

    /// <summary>
    /// Takes a craft off a bench's queue and binds the sections to the new first job.
    /// </summary>
    void CancelCraft(World world, CancelCraft order)
    {
        if (world.Machines.Find(order.Site) is not { Craft: { } state } m) return;

        int index = order.ResolveIndex(state.QueueRevision, id => state.Queue.FindIndex(job => job.Bill?.Id == id));
        if ((uint)index >= (uint)state.Queue.Count) return;

        state.Queue.RemoveAt(index);
        state.QueueRevision++;
        if (state.NextCraft is { } next) Bind(world, m, state, next);
        world.Machines.Touch();
    }

    /// <summary>
    /// Moves the existing job, retaining its progress and critical roll. A craft finishing between the press and drop can invalidate the row indices.
    /// </summary>
    void MoveCraft(World world, MoveCraft order)
    {
        if (world.Machines.Find(order.Site) is not { Craft: { } state } machine) return;

        var keys = state.Queue.Select(job => job.Option.Key).ToArray();
        if (order.InsertionIndex(state.QueueRevision, keys) is not int insert) return;

        order.MoveRows(state.Queue, insert);
        state.QueueRevision++;
        if (state.NextCraft is { } next) Bind(world, machine, state, next);
        world.Machines.Touch();
    }

    /// <summary>
    /// Whether the bench's output takes no more of this option: the option's store is held, or the output holds an item and no stack of the option's
    /// item with room. <b>Observed</b> with the harness (cooking stove, Dried Gristle Flaps, stackable 1): one finished item makes it "Output full" and
    /// nothing more is made until it is taken (<c>FUN_1402bcac0</c> adds the item only while the <c>out</c> section holds less than its minimum
    /// stack, 1), by the operator too (<see cref="TakeFullBench"/>). Asked each tick for each operator, so it allocates nothing.
    /// </summary>
    internal static bool OutputFull(CraftState state, CraftOption option)
    {
        if (DoneCount(state, option.Item) >= option.Store) return true;

        foreach (var done in state.Done)
        {
            if (done.Record == option.Item && done.Quantity < done.StackLimit) return false;
        }

        return state.Done.Count > 0;
    }

    /// <summary>
    /// Sets the input sections for the first craft (<b>Verified</b>, <c>CraftingBuilding::setProductionItem</c> <c>FUN_1402bb470</c>): section k
    /// takes ingredient k at its per-item amount; sections it does not use draw nothing. Done when the first craft changes (queued, cancelled,
    /// finished). The sections keep their items: only the two-section swap (<see cref="SwapCrossed"/>) moves any, and items of another record than
    /// the new ingredient stay as leftovers (<see cref="InputSlot.Strays"/>). Each section's level moves with its item: all sections store their
    /// level under their old item first, then a section taking an item gets the level stored for it (0 when none), so switching to another recipe
    /// and back returns the partly drawn ingredient.
    /// </summary>
    void Bind(World world, Machine m, CraftState state, CraftJob job)
    {
        if (state.Bound == job.Option.Key) return;

        foreach (var held in m.Inputs) Remember(state, held.Item, held.Level);
        var contents = TakeContents(m);
        SwapCrossed(world, m, job, contents);
        Apply(m, state, job);
        PutContents(m, contents);
        for (int k = 0; k < job.Recipe.Inputs.Count && k < m.Inputs.Length; k++)
        {
            if (state.Partial.Remove(m.Inputs[k].Item, out float level)) m.Inputs[k].Level = level;
            else m.Inputs[k].Level = 0;
        }
    }

    /// <summary>
    /// Empties each section into a list of its stacks, oldest first: its leftovers, then its own item.
    /// </summary>
    static List<(string Item, int Count)>[] TakeContents(Machine m)
    {
        var contents = new List<(string Item, int Count)>[m.Inputs.Length];
        for (int k = 0; k < m.Inputs.Length; k++)
        {
            var slot = m.Inputs[k];
            contents[k] = [.. slot.Strays.Select(s => (s.Item, s.Count))];
            if (slot.Count > 0) contents[k].Add((slot.Item, slot.Count));

            slot.Strays.Clear();
            slot.Count = 0;
            slot.Level = 0;
        }

        return contents;
    }

    /// <summary>
    /// The two-section swap of <c>FUN_1402bb470</c> (<b>Verified</b>, decompile): when neither of the first two sections' first stack is its new
    /// ingredient, the first stacks trade sections if one is the other section's new ingredient, or if section 2 gets no ingredient, holds nothing
    /// and section 1 holds something. A stack its new section has no room for falls on the ground at the bench (the building's drop,
    /// <c>FUN_14054e630</c>).
    /// </summary>
    void SwapCrossed(World world, Machine m, CraftJob job, List<(string Item, int Count)>[] contents)
    {
        if (m.Inputs.Length < 2) return;

        string? new0 = job.Recipe.Inputs.Count > 0 ? job.Recipe.Inputs[0].Item : null;
        string? new1 = job.Recipe.Inputs.Count > 1 ? job.Recipe.Inputs[1].Item : null;
        var first0 = contents[0].Count > 0 ? contents[0][0] : ((string Item, int Count)?)null;
        var first1 = contents[1].Count > 0 ? contents[1][0] : ((string Item, int Count)?)null;
        if (first0?.Item == new0 && new0 is not null || first1?.Item == new1 && new1 is not null) return;

        bool crossed = first0 is { } a && a.Item == new1 || first1 is { } b && b.Item == new0;
        bool intoSpare = new1 is null && first0 is not null && first1 is null;
        if (!crossed && !intoSpare) return;

        if (first0 is not null) contents[0].RemoveAt(0);
        if (first1 is not null) contents[1].RemoveAt(0);
        if (first1 is { } to0) MoveInto(world, m, contents, 0, to0);
        if (first0 is { } to1) MoveInto(world, m, contents, 1, to1);
    }

    /// <summary>
    /// Puts a swapped stack after section <paramref name="k"/>'s stacks, or on the ground at the bench when the section has no room for it.
    /// </summary>
    void MoveInto(World world, Machine m, List<(string Item, int Count)>[] contents, int k, (string Item, int Count) stack)
    {
        int capacity = m.Inputs[k].Recipe.Capacity;
        int held = contents[k].Sum(s => s.Count);
        if (capacity <= 0 || held + stack.Count <= capacity)
        {
            contents[k].Add(stack);
            return;
        }

        if (_items.Create(stack.Item, stack.Count) is { } dropped) world.GroundItems.Drop(dropped, m.Position, 0);
    }

    /// <summary>
    /// Puts the sections' stacks back after the craft's items are set: a section's own ingredient as its items, anything else (and all an unused
    /// section holds) as leftovers.
    /// </summary>
    static void PutContents(Machine m, List<(string Item, int Count)>[] contents)
    {
        for (int k = 0; k < m.Inputs.Length; k++)
        {
            var slot = m.Inputs[k];
            foreach (var (item, count) in contents[k])
            {
                if (!slot.Idle && item == slot.Item) slot.Count += count;
                else slot.AddStray(item, count);
            }
        }
    }

    /// <summary>
    /// Stores a section's level under its item (a level of 0 forgets it).
    /// </summary>
    static void Remember(CraftState state, string item, float level)
    {
        if (level > 0) state.Partial[item] = level;
        else state.Partial.Remove(item);
    }

    /// <summary>
    /// A remembered level read from a save (an item that is not in the game is dropped).
    /// </summary>
    internal void RestorePartial(Machine m, string item, float level)
    {
        if (m.Craft is { } state && level > 0 && _items.Info(item) is not null) state.Partial[item] = level;
    }

    /// <summary>
    /// The item of section <paramref name="k"/> for a craft: the recipe's ingredient, else the section's own item.
    /// </summary>
    static string ItemOf(Machine m, CraftJob job, int k) => k < job.Recipe.Inputs.Count ? job.Recipe.Inputs[k].Item : m.Inputs[k].Recipe.Item;

    /// <summary>
    /// Sets the sections' items and rates for a craft (also on load, before the saved section items are read back).
    /// </summary>
    static void Apply(Machine m, CraftState state, CraftJob job)
    {
        state.Bound = job.Option.Key;
        for (int k = 0; k < m.Inputs.Length; k++)
        {
            m.Inputs[k].Item = ItemOf(m, job, k);
            m.Inputs[k].Rate = k < job.Recipe.Inputs.Count ? job.Recipe.Inputs[k].PerItem : 0;
            m.Inputs[k].Idle = k >= job.Recipe.Inputs.Count;
        }
    }

    /// <summary>
    /// Each bench whose first queued craft a code mod holds gets its first craft whose item is free moved to the front of the queue and its sections
    /// bound to it (docs/modding.md "Production holds"); nothing without a hold, while the front craft is free, or when every queued item is held.
    /// </summary>
    void FrontUnheld(World world)
    {
        if (!world.ProductionHolds.Active) return;

        foreach (var m in world.Machines.All)
        {
            if (m.Craft is not { NextCraft: { } front } state || !Held(world, m, front.Option.Item)) continue;

            int k = state.Queue.FindIndex(j => j.Runnable && !Held(world, m, j.Option.Item));
            if (k <= 0) continue;

            var job = state.Queue[k];
            state.Queue.RemoveAt(k);
            state.Queue.Insert(0, job);
            state.QueueRevision++;
            Bind(world, m, state, job);
            world.Machines.Touch();
        }
    }

    /// <summary>
    /// One operator's work on a bench (<b>Observed</b>, <c>CraftingBuilding::vfunc_150</c>): <c>rate x s x option x P x dt / seconds</c> of the first
    /// craft, clamped to the inputs; the critical is rolled when the craft first gets work; at 0.999 the item is made. <paramref name="fast"/>: the
    /// operator's faction has the debug "1s craft" on (<see cref="PlayerFaction.FastCraft"/>), so the craft takes
    /// <see cref="DebugCheats.FastWorkSeconds"/>, its inputs still drawn.
    /// </summary>
    bool CraftStep(World world, Machine m, float skill, float s, float dt, bool fast)
    {
        var state = m.Craft!;
        if (state.NextCraft is not { } job)
        {
            m.Status = 0;
            return false;
        }

        // Every queued item held (FrontUnheld brought any other forward): the bench waits (a code mod's production hold).
        if (Held(world, m, job.Option.Item)) return false;

        if (OutputFull(state, job.Option))
        {
            m.Status = 1;
            return false;
        }

        Bind(world, m, state, job);

        // Leftovers in a drawn section stop the bench (CraftingBuilding::update FUN_1402b5680, Verified: status 2 becomes 0) until taken.
        if (Array.Exists(m.Inputs, i => i.Invalid))
        {
            m.Status = 0;
            return false;
        }

        if (job.Critical == 2)
        {
            float chance = CraftBench.CriticalChance(Math.Max(0, skill), m.Data.Stat, job.Option.Level);
            float roll = Rng.Float(Rng.Hash(world.RollSeed, Rng.StableHash(m.Site), RngPurpose.Craft, (ulong)(uint)state.Rolls++));
            job.Critical = (byte)(roll < chance ? 1 : 0);
        }

        float amount = fast ? dt / DebugCheats.FastWorkSeconds
            : m.Data.Rate * WorkFactor(world, m) * s * Settings.ProductionOption * _constants.ProductionSpeed * dt / MathF.Max(1e-3f, job.Seconds);
        foreach (var input in m.Inputs)
            if (input.Rate > 0 && input.Level + input.Count < input.Rate * amount) amount = (input.Level + input.Count) / input.Rate;
        amount = MathF.Min(amount, 1 - job.Progress);
        if (amount <= 1e-9f)
        {
            m.Status = 0;
            return false;
        }

        m.Status = 2;
        foreach (var input in m.Inputs)
        {
            if (input.Rate <= 0) continue;
            float need = input.Rate * amount;
            while (input.Level < need && input.Count > 0) TakeInput(world, m, input);
            input.Level = MathF.Max(0, input.Level - need);
        }

        job.Progress += amount;
        if (job.Progress >= 0.999f) Finish(world, m, state, job, skill);
        return true;
    }

    /// <summary>
    /// Completes one unit of a bill, which with repeat on goes to the end of the queue at its full count once that is made. A legacy craft leaves
    /// the queue and with repeat on goes back to its end.
    /// </summary>
    void Finish(World world, Machine m, CraftState state, CraftJob job, float skill)
    {
        var made = MakeCraftedItem(world, m, job, skill);
        if (job.Bill is { } bill)
        {
            job.Progress = 0;
            job.Critical = 2;
            if (made is not null && !bill.Settings.StockTarget.HasValue)
            {
                job.Bill = bill with { Settings = bill.Settings with { Remaining = Math.Max(0, bill.Settings.Remaining - 1) } };
                state.RepeatFinished(job);
            }
        }
        else
        {
            state.Queue.Remove(job);
            state.QueueRevision++;
            if (state.Repeat) state.Queue.Add(new CraftJob(RecipeOf(m, job.Option)));
        }

        if (made is not null)
        {
            StoreCraftedItem(world, m, state, made);
            if (HasStockTarget(world, job.Option.Item)) RefreshCraftBills(world);
        }

        if (job.Bill is not null && state.NextCraft is { } next) Bind(world, m, state, next);
        world.Machines.Touch();
    }

    /// <summary>
    /// A finished craft (<b>Observed</b>, <c>FUN_1402bcac0</c>): armour of the crafter's tier (one better on a critical), whatever the bench's
    /// tech level (<b>Verified</b>, disassembly: no bench field reaches the factory), and a robotic limb or crossbow of that grade as its level;
    /// a weapon of the next model up on a critical, else of the queued model, or when the crafter's skill is below its level, of the best model of
    /// the bench at or below the skill (<see cref="WeaponModel"/>); other items as they are. Gear carries the smith's name as its crafter.
    /// </summary>
    ItemInstance? MakeCraftedItem(World world, Machine m, CraftJob job, float skill)
    {
        var option = job.Option;
        var bench = m.Data.Craft!;
        bool critical = job.Critical == 1;
        ItemInstance? made;
        switch (option.Kind)
        {
            case CraftKind.Armour:
                // the factory gives an armour piece its level from that quality
                made = _items.Create(option.Item, 1, CraftBench.ArmourQuality(skill, critical));
                break;
            case CraftKind.Robotics or CraftKind.Crossbow:
                made = _items.Create(option.Item, 1);
                if (made is not null) made.Level = CraftBench.ArmourQuality(skill, critical);
                break;
            case CraftKind.Weapon:
                var model = WeaponModel(bench, option, skill, critical);
                made = _items.Create(option.Item, 1);
                if (made is not null)
                {
                    made.Level = model.Level;
                    made.MaterialId = model.Model ?? "";
                    made.CompanyId = CraftBench.PlayerWeapons;
                }

                break;
            default:
                made = _items.Create(option.Item, 1);
                break;
        }

        // Gear (armour, weapons, crossbows, robotic limbs; not items or backpacks) is signed with the smith's name, the tooltip's "Crafted by"
        // (FUN_1402bcac0 through Item slot 0x2c0, which only the Gear classes answer: Verified, decompile and vtables).
        if (made is not null && option.Kind is not (CraftKind.Item or CraftKind.Backpack)) CraftSignature.Sign(world, made, m.Smith);

        return made;
    }

    /// <summary>
    /// Reports the new item and puts it in the first compatible output stack with room, or starts a stack.
    /// </summary>
    void StoreCraftedItem(World world, Machine m, CraftState state, ItemInstance made)
    {
        ItemCreatedObservers.Report(world, ItemCreatedKind.Crafted, made, m.Smith);
        made.Section = "out";

        bool Fits(ItemInstance item) => Inventory.SameStack(item, made) && item.Quality == made.Quality && item.Quantity < item.StackLimit;

        if (state.Done.Find(Fits) is { } stack) stack.Quantity++;
        else state.Done.Add(made);

        world.Economy?.Produced(world, Site(world, m)?.Owner ?? -1, m, 1, made);
    }

    /// <summary>
    /// A finished item can pause a stock bill on another bench before its operator works this tick.
    /// </summary>
    static bool HasStockTarget(World world, string item)
    {
        foreach (var machine in world.Machines.CraftStations)
        {
            if (StocksItem(machine.Craft!, item)) return true;
        }

        return false;
    }

    /// <summary>
    /// The model a weapon craft comes out as (<b>Verified</b>, <c>FUN_1402bcac0</c>): on a critical the next model up (<see cref="CraftBench.CriticalModel"/>);
    /// otherwise the queued one, or below the crafter's skill the best model of the bench at or below the skill (else its lowest).
    /// </summary>
    internal static CraftOption WeaponModel(CraftBench bench, CraftOption option, float skill, bool critical)
    {
        if (critical)
        {
            var up = bench.CriticalModel(option.Level, skill);
            return option with { Model = up.ModelStringId, Level = up.Level };
        }

        if (skill >= option.Level) return option;
        return bench.Options.Where(o => o.Kind == CraftKind.Weapon && o.Item == option.Item && o.Level <= skill)
                .OrderByDescending(o => o.Level)
                .FirstOrDefault()
            ?? bench.Options.Where(o => o.Kind == CraftKind.Weapon && o.Item == option.Item).OrderBy(o => o.Level).First();
    }

    /// <summary>
    /// The Craft tab's Current Smith per bench: his name, effective level of the bench's stat and its multiplier's penalty, and for each queued craft
    /// what he would make (<see cref="CraftPrediction"/>). A bench's view is made again when its smith, his level or penalty, or its queue changed
    /// (<see cref="SmithViewCache"/>).
    /// </summary>
    public IReadOnlyDictionary<string, CraftSmithView> SmithsView(World world) => _smiths.Of(world);

    /// <summary>
    /// The options of the crafting stations the player's faction lists (<see cref="CraftStationsView(World)"/>), by site: one list per bench record, made
    /// again when research unlocks change (<see cref="CraftOptionsCache"/>).
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<CraftOptionView>> CraftsView(World world) => CraftsView(world, world.Players.Factions[0]);

    /// <summary>
    /// <see cref="CraftsView(World)"/> for the stations <paramref name="faction"/> lists and the options its research unlocked.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<CraftOptionView>> CraftsView(World world, PlayerFaction faction) =>
        CraftsView(world, faction, CraftStationsView(world, faction));

    /// <summary>
    /// <see cref="CraftsView(World, PlayerFaction)"/> with the faction's <paramref name="stations"/> at hand.
    /// </summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<CraftOptionView>> CraftsView(World world, PlayerFaction faction,
        IReadOnlyList<CraftStationView> stations) =>
        CraftOptionsOf(faction).Of(world, faction.Research, stations);

    /// <summary>
    /// What a bench can craft, for its Craft tab: every option with its recipe and whether it can be queued now.
    /// </summary>
    public IReadOnlyList<CraftOptionView> CraftOptions(World world, string site) =>
        CraftOptionsOf(world.Players.Factions[0]).Of(world, world.Research, site);

    /// <summary>
    /// The craft options cache of <paramref name="faction"/>.
    /// </summary>
    CraftOptionsCache CraftOptionsOf(PlayerFaction faction)
    {
        while (_craftOptions.Count <= faction.Ordinal) _craftOptions.Add(new CraftOptionsCache(BuildCraftOptions));

        return _craftOptions[faction.Ordinal];
    }

    /// <summary>
    /// The crafting stations the overview's Craft tab lists, in the machines' order: the original's STATIONS (<c>FUN_1402bed80</c>, <b>Verified</b>,
    /// decompile) collects the loaded buildings of crafting functionality whose faction is the player's or an ally of it (<c>FUN_1406b2630</c>), so a
    /// town's bench of another faction is left out (#1445). The same list while unchanged.
    /// </summary>
    public IReadOnlyList<CraftStationView> CraftStationsView(World world) => CraftStationsView(world, world.Players.Factions[0]);

    /// <summary>
    /// <see cref="CraftStationsView(World)"/> for <paramref name="faction"/>: the stations it may order crafts at (<see cref="MayCraftAt(World, PlayerFaction, string)"/>).
    /// </summary>
    public IReadOnlyList<CraftStationView> CraftStationsView(World world, PlayerFaction faction) => CraftStations.Of(world, faction);

    /// <summary>
    /// The site of a crafting machine's station while it stands: null for a machine whose site is gone and for a town building's that is destroyed.
    /// Which faction lists it (<see cref="MayCraftAt(World, PlayerFaction, int, Data.Gameplay.AccessTier, int)"/>) is
    /// <see cref="CraftStationViews"/>'s to say.
    /// </summary>
    BuildSite? StandingStation(World world, Machine m)
    {
        if (Site(world, m) is not { } site) return null;
        if (IsTownWork(m.Site) && TownBuildingOf(m.Site[TownWorkPrefix.Length..]) is { } found && world.Fixtures.IsDestroyed(found.Building))
            return null;

        return site;
    }

    /// <summary>
    /// The name a station of <paramref name="site"/> shows: its site's, else its record's.
    /// </summary>
    string StationName(BuildSite site) => site.Name.Length > 0 ? site.Name : RecordName(site.Record);

    /// <summary>
    /// A record's shown name; its id when it is missing.
    /// </summary>
    string RecordName(string record) => _db.Find(record) is { } r ? ShownText.Record(record, r.Name) : record;

    /// <summary>
    /// Changes to the relations used by <see cref="IsFriendlyOwner"/> and to the treaties and coalitions used for site access. A world
    /// without a population system can still have production data with its own standings.
    /// </summary>
    internal (long Standing, int Sides) AlliesStamp(World world, PlayerFaction faction) =>
        (_towns?.Relations.StandingVersion(faction.Index) ?? -1, world.Players.Relations?.SidesRevision ?? -1);

    /// <summary>
    /// Whether <paramref name="owner"/> is <paramref name="faction"/> (a human player's) or one it regards as an ally (relation 50 or more,
    /// <c>FUN_1406b2630</c>).
    /// </summary>
    bool PlayerOrAlly(World world, PlayerFaction faction, int owner)
    {
        int player = faction.Index;
        if (player < 0 || owner < 0) return false;
        if (owner == player) return true;

        return _towns?.Relations is { } r && r.Contains(player) && r.Contains(owner) && r.IsAlly(player, owner);
    }

    /// <summary>
    /// The faction that owns the building the machine at <paramref name="site"/> belongs to (-1: none or unknown).
    /// </summary>
    internal int OwnerOfSite(World world, string site) => Site(world, site)?.Owner ?? -1;

    /// <summary>
    /// Whether a building of faction <paramref name="owner"/> is <paramref name="faction"/>'s or an ally's (<see cref="PlayerOrAlly"/>): the buildings
    /// whose machines the faction's windows list.
    /// </summary>
    internal bool IsFriendlyOwner(World world, PlayerFaction faction, int owner) => PlayerOrAlly(world, faction, owner);

    /// <summary>
    /// Whether <paramref name="faction"/> may order crafts at a bench of faction <paramref name="owner"/> whose use is open to
    /// <paramref name="tier"/> and that is leased to faction <paramref name="tenant"/> (-1: to none): where it may use the site
    /// (<see cref="PlayerRoster.MayUseSite(int, int, Data.Gameplay.AccessTier, int)"/>), and an NPC ally's, which has no access to set. The one
    /// test for the stations its Craft tab lists and the orders a server takes; never ask the owner or the access alone for either.
    /// </summary>
    internal bool MayCraftAt(World world, PlayerFaction faction, int owner, Data.Gameplay.AccessTier tier, int tenant) =>
        world.Players.MayUseSite(faction.Index, owner, tier, tenant)
            || tenant < 0 && !world.Players.IsPlayed(owner) && IsFriendlyOwner(world, faction, owner);

    /// <summary>
    /// <see cref="MayCraftAt(World, PlayerFaction, int, Data.Gameplay.AccessTier, int)"/> for the bench of site <paramref name="site"/>, a town
    /// building's included; false for none.
    /// </summary>
    internal bool MayCraftAt(World world, PlayerFaction faction, string site) =>
        Site(world, site) is { } found
            && MayCraftAt(world, faction, found.Owner, found.UseAccess, world.Players.InnRentals.TenantOfSite(found.Id));

    /// <summary>
    /// Every option of a crafting machine's bench with its recipe, whether it can be queued now and whether the ITEMS list shows it
    /// (<see cref="ListedModels"/>; <see cref="CraftOptionsCache"/> keeps them), in the ITEMS list's order (<c>FUN_1402bbd20</c>, <b>Verified</b>,
    /// decompile and disassembly of <c>FUN_1402ca390</c>): the kinds' blocks (<see cref="CraftBench.ListBlock"/>), the other kinds' records in their
    /// bench list's order, each weapon type's models best first. The original takes the weapon types in the order of the research manager's
    /// unlocked list, which it fills by walking a hash set of record addresses (<c>FUN_1408333b0</c>), so no data gives it; Meitou sorts them by name.
    /// </summary>
    IReadOnlyList<CraftOptionView> BuildCraftOptions(World world, ResearchState research, Machine m)
    {
        if (m.Data.Craft is not { } bench) return [];

        var listed = ListedModels(research, bench);
        return [.. bench.Options
            .Where(EverOffered)
            .OrderBy(o => CraftBench.ListBlock(o.Kind))
            .ThenBy(o => o.Kind == CraftKind.Weapon ? RecordName(o.Item) : "", StringComparer.Ordinal)
            .ThenByDescending(o => o.Kind == CraftKind.Weapon ? o.Level : 0)
            .Select(o => OptionView(research, m, bench, o) with
            {
                Listed = Unlocked(research, o.Kind, o.Item) && (o.Model is null || listed.Contains(o.Model)),
            })];
    }

    /// <summary>
    /// The weapon models a bench's ITEMS list shows (<c>FUN_1402bbd20</c>, <b>Verified</b>, decompile): of the models its <c>weapon crafts</c> hold
    /// that research has unlocked, the one scored highest (<c>FUN_1402b82a0</c>: its <c>PLAYER_WEAPONS</c> <c>weapon models</c> val0 plus that
    /// maker's <c>overall level</c>, the same for every model) and every one whose record has <c>craft list fixed</c>. Meitou takes the first in the
    /// maker's list of models tied for the highest.
    /// </summary>
    HashSet<string> ListedModels(ResearchState research, CraftBench bench)
    {
        var unlocked = bench.Options
            .Where(o => o.Kind == CraftKind.Weapon && o.Model is not null && Researched(research, o.Model))
            .DistinctBy(o => o.Model)
            .ToList();
        var listed = unlocked
            .Where(o => _db.Find(o.Model!)?.GetBool("craft list fixed") == true)
            .Select(o => o.Model!)
            .ToHashSet(StringComparer.Ordinal);

        if (unlocked.MaxBy(o => o.Level) is { Model: { } best }) listed.Add(best);
        return listed;
    }

    /// <summary>
    /// One option of a bench as its Craft tab shows it.
    /// </summary>
    CraftOptionView OptionView(ResearchState research, Machine m, CraftBench bench, CraftOption option)
    {
        var recipe = RecipeOf(m, option);
        var inputs = recipe.Inputs.Select(i => (ShownItemName(i.Item), i.PerItem)).ToArray();
        bool can = CanCraft(research, bench, option);
        var view = new CraftOptionView(option.Key, recipe.ShownName(_db), option.Kind, option.Level, recipe.Hours, inputs, can)
        {
            Product = Product(option) is { } made ? InventoryItemView.Of(0, made) : null,
            IngredientRecords = [.. recipe.Inputs.Select(input => input.Item)],
            ItemResearch = BillResearch(option.Kind, option.Item),
            ModelResearch = option.Model is { } model ? BillResearch(CraftKind.Weapon, model) : [],
            AddedBy = _db.Find(option.Item) is { } record && !Meitou.Data.LoadOrder.BaseFiles.Contains(record.DefinedBy)
                ? System.IO.Path.GetFileNameWithoutExtension(record.DefinedBy) : null,
        };

        return option.Kind switch
        {
            CraftKind.Armour => ArmourCosts(view, option),
            CraftKind.Weapon => view with { MaterialCost = _items.Db.Find(option.Item)?.GetInt("material cost", 4) ?? 4 },
            _ => view,
        };
    }

    /// <summary>
    /// Research entries that independently unlock the given item or model.
    /// </summary>
    IReadOnlyList<(string Name, int Level)> BillResearch(CraftKind kind, string item)
    {
        _allResearch ??= ResearchData.LoadAll(_db);
        return [.. _allResearch.Where(r => r.EnableCrafts.Any(e => e.Kind == kind && e.Id == item))
            .Select(r => (ShownText.Record(r.Id, r.Name), r.Level))];
    }

    /// <summary>
    /// The item a hovered ITEMS row describes (<b>Verified</b>, <c>FUN_1402b79b0</c>): the item factory's item of the option's record, armour at the
    /// quality <c>FUN_14082e6b0</c> gives level 40 with no critical, the other kinds at 0, a weapon of the option's model from the player's
    /// manufacturer.
    /// </summary>
    ItemInstance? Product(CraftOption option)
    {
        float quality = option.Kind == CraftKind.Armour ? CraftBench.ArmourQuality(40, false) : 0;
        var made = _items.Create(option.Item, 1, quality);
        if (made is null || option.Kind != CraftKind.Weapon) return made;

        made.Level = option.Level;
        made.MaterialId = option.Model ?? "";
        made.CompanyId = CraftBench.PlayerWeapons;
        return made;
    }

    /// <summary>
    /// An armour row's costs (<b>Verified</b>, <c>FUN_1402b79b0</c> and <c>FUN_1402b7800</c>): <c>total coverage</c> x 0.01, and that x the
    /// record's <c>fabrics amount</c>.
    /// </summary>
    CraftOptionView ArmourCosts(CraftOptionView view, CraftOption option)
    {
        var record = _items.Db.Find(option.Item);
        float materials = CraftBench.TotalCoverage(record) * 0.01f;
        return view with { MaterialCost = materials, FabricsCost = materials * (record?.GetFloat("fabrics amount", 0.2f) ?? 0.2f) };
    }

    /// <summary>
    /// A queued craft read from a save (dropped when the bench no longer offers it). <paramref name="extra"/> is the save's
    /// <c>currentExtraData</c>: it picks a weapon's model; for any other craft it names the item's material, or nothing in a save Meitou wrote,
    /// and picks nothing.
    /// </summary>
    internal void RestoreCraft(Machine m, string item, string? extra, float progress, byte critical, CraftBill? bill = null)
    {
        bool Queued(CraftOption o) => o.Item == item && (o.Kind != CraftKind.Weapon || o.Model == extra);

        if (m.Craft is not { } state || m.Data.Craft?.Options.FirstOrDefault(Queued) is not { } option) return;

        bool firstActive = state.NextCraft is null;
        var restored = new CraftJob(RecipeOf(m, option))
        {
            Progress = Math.Clamp(progress, 0, 1),
            Critical = critical,
            Bill = bill,
        };
        state.Queue.Add(restored);
        state.QueueRevision++;
        if (firstActive && (restored.Runnable || state.Queue.Count == 1)) Apply(m, state, restored);
    }

    /// <summary>
    /// Restores the input filters that were bound when saved, including on a bench with only paused bills.
    /// </summary>
    internal void RestoreCraftBinding(Machine m, string key)
    {
        if (m.Craft is not { } state || m.Data.Craft?.Options.FirstOrDefault(o => o.Key == key) is not { } option) return;

        Apply(m, state, new CraftJob(RecipeOf(m, option)));
    }

    /// <summary>
    /// The finished item <paramref name="take"/> names (at most its count, 0: all) taken from a bench's output into a character's inventory, its bag
    /// first with <paramref name="bagFirst"/>, or on its back when it is a weapon too wide for the grids (<see cref="PutOnBack"/>; what does not fit
    /// stays, <see cref="PostNoRoom"/> when nothing fits). The units taken get
    /// <paramref name="mark"/> when it is a theft (<see cref="CaughtTaking"/>).
    /// </summary>
    void TakeCrafted(World world, CraftState state, CharacterCold cold, TakeFromMachine take, StolenMark mark, bool bagFirst)
    {
        var root = cold.Inventory!;
        bool mainShut = InventoryCommands.MainClosed(cold);
        int index = take.Index;
        if (index < 0 || index >= state.Done.Count) return;

        var item = state.Done[index];
        var kept = item.Mark;
        var taken = kept == StolenMark.None ? mark : kept;
        if (take.Count > 0 && take.Count < item.Quantity)
        {
            var unit = item.WithQuantity(take.Count);
            unit.Mark = taken;
            int placed = Placed(root, unit, bagFirst, mainShut);
            if (placed == 0 && PutOnBack(cold, root, unit)) placed = 1;
            item.Quantity -= placed;
            if (placed == 0) PostNoRoom(world, cold, item);
            world.Machines.Touch();
            return;
        }

        int units = item.Quantity;
        state.Done.RemoveAt(index);
        item.Mark = taken;
        int moved = Placed(root, item, bagFirst, mainShut);
        if (moved == 0 && PutOnBack(cold, root, item)) moved = units;
        if (moved == 0) PostNoRoom(world, cold, item);
        if (moved < units && item.Quantity > 0)
        {
            item.Mark = kept;   // what stayed keeps its mark
            state.Done.Insert(index, item);
        }

        world.Machines.Touch();
    }
}
