using Meitou.Data.Gameplay.Construction;
using Meitou.Localisation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Publishing;

namespace Meitou.Simulation.Production;

/// <summary>
/// A recipe input of a machine (docs/game/buildings-production.md "Production", Recipes): the items waiting in its section and the level drawn from
/// them.
/// </summary>
public sealed class InputSlot(RecipeInput recipe)
{
    /// <summary>
    /// The recipe input the section is for.
    /// </summary>
    public RecipeInput Recipe { get; } = recipe;
    /// <summary>
    /// The item the section takes: the recipe's, or for a crafting bench the current craft's ingredient (docs/game/buildings-production.md
    /// "Crafting").
    /// </summary>
    public string Item { get; set; } = recipe.Item;
    /// <summary>
    /// Units drawn per unit of work (the recipe's rate, or the craft's ingredient rate).
    /// </summary>
    public float Rate { get; set; } = recipe.Rate;
    /// <summary>
    /// Items held in the section (no quality: inputs and crops have none, engine choice).
    /// </summary>
    public int Count { get; set; }
    /// <summary>
    /// The level taken from items, one item = 1 (the save's <c>consumption amount-&lt;k&gt;</c>).
    /// </summary>
    public float Level { get; set; }

    /// <summary>
    /// A crafting bench's section the bound craft takes nothing from (<b>Verified</b>, <c>CraftingBuilding::vfunc_182</c> <c>FUN_1402bb470</c>):
    /// the original clears its item and disables it while it is empty, so it takes no item.
    /// </summary>
    public bool Idle { get; set; }

    /// <summary>
    /// A crafting bench section's items of other records than <see cref="Item"/>, oldest first: a recipe switch leaves them in the section
    /// (<b>Verified</b>, <c>FUN_1402bb470</c> only changes the section's filter), where they block the bench until an operator takes them
    /// (docs/game/buildings-production.md "Crafting", Leftover ingredients).
    /// </summary>
    public List<StrayStack> Strays { get; } = [];

    /// <summary>
    /// Whether the section takes units of <paramref name="record"/>: its item, unless it is <see cref="Idle"/>.
    /// </summary>
    public bool Takes(string record) => !Idle && Item == record;

    /// <summary>
    /// The units an operator puts into the section (the Auto haul fill): its capacity less what it holds, leftovers included, 0 when it draws
    /// nothing (rate 0) or its capacity is not positive.
    /// </summary>
    public int FillRoom => Rate > 0 ? Math.Max(0, Recipe.Capacity - Count - StrayCount) : 0;

    /// <summary>
    /// The units of <see cref="Strays"/>.
    /// </summary>
    public int StrayCount => Strays.Sum(s => s.Count);

    /// <summary>
    /// Whether the section's leftovers stop its bench: it draws its item (<c>CraftingBuilding::isAnyInputsInvalidType</c> <c>FUN_1402b5560</c>,
    /// <b>Verified</b>: a section with a rate and an item whose first item is of another record).
    /// </summary>
    public bool Invalid => Rate > 0 && !Idle && Strays.Count > 0;

    /// <summary>
    /// Adds <paramref name="count"/> leftover units of <paramref name="item"/> to the section, joining a leftover stack of that record.
    /// </summary>
    public void AddStray(string item, int count)
    {
        if (count <= 0) return;

        if (Strays.Find(s => s.Item == item) is { } stack) stack.Count += count;
        else Strays.Add(new StrayStack(item) { Count = count });
    }

    /// <summary>
    /// Takes up to <paramref name="count"/> leftover units of <paramref name="item"/> out of the section; returns how many it took.
    /// </summary>
    public int TakeStray(string item, int count)
    {
        if (Strays.Find(s => s.Item == item) is not { } stack) return 0;

        int n = Math.Min(count, stack.Count);
        stack.Count -= n;
        if (stack.Count <= 0) Strays.Remove(stack);

        return n;
    }
}

/// <summary>
/// Leftover units of one record in a crafting bench's section (<see cref="InputSlot.Strays"/>).
/// </summary>
public sealed class StrayStack(string item)
{
    /// <summary>
    /// The record of the units.
    /// </summary>
    public string Item { get; } = item;
    /// <summary>
    /// How many units the section holds.
    /// </summary>
    public int Count { get; set; }
}

/// <summary>
/// The output of a machine: the items made so far (at most <see cref="RecipeOutput.Capacity"/>) and the progress to the next (the save's
/// <c>production amount</c>).
/// </summary>
public sealed class OutputSlot(RecipeOutput recipe)
{
    /// <summary>
    /// The recipe output the slot is for.
    /// </summary>
    public RecipeOutput Recipe { get; } = recipe;
    /// <summary>
    /// Items made so far, at most the recipe's capacity.
    /// </summary>
    public int Count { get; set; }
    /// <summary>
    /// The progress to the next item, 0..1 (the save's <c>production amount</c>).
    /// </summary>
    public float Progress { get; set; }
    /// <summary>
    /// Whether the output holds its capacity.
    /// </summary>
    public bool Full => Count >= Recipe.Capacity;
}

/// <summary>
/// What a farm reports (<b>Observed</b>, FarmBuilding <c>+0x468</c>).
/// </summary>
public enum FarmStatus : byte
{
    /// <summary>
    /// Out of water (state 0).
    /// </summary>
    NoWater = 0,
    /// <summary>
    /// The harvest waits for room in the output (state 1).
    /// </summary>
    OutputFull = 1,
    /// <summary>
    /// Ripe or dead: there is a harvest to work (state 2).
    /// </summary>
    Harvest = 2,
    /// <summary>
    /// Growing (state 3).
    /// </summary>
    Growing = 3
}

/// <summary>
/// A farm's crop (docs/game/buildings-production.md "Farming"). Growth 0..1 grows, 1..2 ripe, 2 and up rots; <see cref="Death"/> 1 loses the crop.
/// </summary>
public sealed class FarmState(int plants)
{
    /// <summary>
    /// Each plant's growth; a harvested plant is -10.
    /// </summary>
    public float[] Plants { get; } = new float[plants];
    /// <summary>
    /// The farm's growth (<c>plant growth</c>): the lowest growing plant while below 1, then ripening up to 2.
    /// </summary>
    public float Growth { get; set; }
    /// <summary>
    /// <c>plant death</c>.
    /// </summary>
    public float Death { get; set; }
    /// <summary>
    /// <c>plant start</c>: the lowest growth at replanting.
    /// </summary>
    public float Start { get; set; }
    /// <summary>
    /// <c>plants harvested</c>: also the plant worked next.
    /// </summary>
    public int Harvested { get; set; }
    /// <summary>
    /// The work progress of the plant being harvested; at 1 it is harvested.
    /// </summary>
    public float HarvestProgress { get; set; }
    /// <summary>
    /// Eating by animals (<c>FarmBuilding::eat</c>, the accumulator <c>+0x514</c>): past 1 a plant is destroyed. Not saved.
    /// </summary>
    public float EatProgress { get; set; }
    /// <summary>
    /// The clearing progress of the crop, reset to 0 at replanting.
    /// </summary>
    public float ClearProgress { get; set; }
    /// <summary>
    /// What the farm reports (<see cref="FarmStatus"/>).
    /// </summary>
    public FarmStatus Status { get; set; } = FarmStatus.Growing;
    /// <summary>
    /// Plants replanted so far, the roll counter of the replanting draws.
    /// </summary>
    public int Plantings { get; set; }
    /// <summary>
    /// Plant rolls made so far, the roll counter of the harvest draws.
    /// </summary>
    public int Rolls { get; set; }
    /// <summary>
    /// The game hour the farm last updated (the save's <c>save time</c>); NaN: not known yet.
    /// </summary>
    public double LiveHours { get; set; } = double.NaN;
}

/// <summary>
/// One queued craft (docs/game/buildings-production.md "Crafting"): what, its recipe, the work seconds it takes (hours x G/24), its progress 0..1 and
/// its critical roll.
/// </summary>
public sealed class CraftJob(CraftRecipe recipe)
{
    /// <summary>
    /// The immutable bill and settlement counts at the last latch check. A queue edit can replace the bill without changing either count.
    /// </summary>
    (CraftBill? Bill, IReadOnlyDictionary<string, int>? Totals, IReadOnlyDictionary<string, int>? Graded) _checkedStock;

    /// <summary>
    /// The recipe of the craft.
    /// </summary>
    public CraftRecipe Recipe { get; } = recipe;

    /// <summary>
    /// Player settings and persistent identity. Null identifies a legacy single craft.
    /// </summary>
    public CraftBill? Bill { get; set; }

    /// <summary>
    /// Whether this entry currently needs production.
    /// </summary>
    public bool Runnable => Bill?.Active ?? true;
    /// <summary>
    /// The bench option the craft is of.
    /// </summary>
    public CraftOption Option => Recipe.Option;
    /// <summary>
    /// The work seconds the craft takes: its hours at the game's day length.
    /// </summary>
    public float Seconds => Recipe.Hours * (MachineData.DaySeconds / 24);
    /// <summary>
    /// The craft's progress, 0..1.
    /// </summary>
    public float Progress { get; set; }
    /// <summary>
    /// The save's <c>crit</c>: 2 not rolled yet, 1 a critical, 0 none (<b>Observed</b>, <c>CraftingBuilding::vfunc_17</c>).
    /// </summary>
    public byte Critical { get; set; } = 2;

    /// <summary>
    /// Updates a stock-target bill only when its settings or its settlement's published quantities changed. Returns whether its latch changed.
    /// </summary>
    internal bool UpdateStock(CraftStock stock)
    {
        if (Bill is not { Settings.StockTarget: not null } bill) return false;
        if (ReferenceEquals(bill, _checkedStock.Bill) && stock.Totals == _checkedStock.Totals && stock.GradedTotals == _checkedStock.Graded)
            return false;

        int current = CraftBillSettings.CountStock(stock.Totals, stock.GradedTotals, Option.Kind, Option.Item, Option.Level, bill.Settings);
        Bill = bill.WithStock(current);
        _checkedStock = (Bill, stock.Totals, stock.GradedTotals);

        return !ReferenceEquals(Bill, bill);
    }
}

/// <summary>
/// A crafting bench's queue, its repeat flag (the save's <c>repeat</c>) and the finished items waiting in its output.
/// </summary>
public sealed class CraftState
{
    /// <summary>
    /// The queued crafts, the one worked first.
    /// </summary>
    public List<CraftJob> Queue { get; } = [];

    /// <summary>
    /// First runnable queue entry, skipping completed bills without moving them.
    /// </summary>
    public CraftJob? NextCraft => Queue.Find(job => job.Runnable);

    /// <summary>
    /// Published settlement inventory for bill ingredient and stock counts.
    /// </summary>
    internal IReadOnlyDictionary<string, int> BillStock { get; set; } = new Dictionary<string, int>();

    /// <summary>
    /// Published settlement graded gear counts, keyed by <see cref="CraftStock.GradeKey"/>.
    /// </summary>
    internal IReadOnlyDictionary<string, int> GradedBillStock { get; set; } = new Dictionary<string, int>();
    /// <summary>
    /// Changes when jobs are added, removed or reordered, even when their recipes are identical. Not saved; guards a pending UI drag.
    /// </summary>
    internal long QueueRevision { get; set; }
    /// <summary>
    /// Whether a finished craft is queued again (the save's <c>repeat</c>).
    /// </summary>
    public bool Repeat { get; set; }
    /// <summary>
    /// The finished items waiting in the bench's output.
    /// </summary>
    public List<ItemInstance> Done { get; } = [];
    /// <summary>
    /// The craft the input sections are set for (its key), so they are rebound when the first job changes.
    /// </summary>
    public string? Bound { get; set; }
    /// <summary>
    /// Critical rolls made so far, the roll counter.
    /// </summary>
    public int Rolls { get; set; }
    /// <summary>
    /// The levels of ingredients no section holds now (the original's item-to-level map, <b>Verified</b> <c>FUN_1402bb470</c>): a recipe switch
    /// stores each section's level under its item and a section taking an item gets its level back; saved as <c>craft partial item ...</c>. Only
    /// levels above 0 are kept.
    /// </summary>
    public Dictionary<string, float> Partial { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// A complete player building that works or stores (docs/simulation.md "Production"): its recipe slots, storage grid and farm. Made by
/// <see cref="ProductionSystem"/> when the site completes (or loads complete) and dropped with the site; serial phases only.
/// </summary>
public sealed class Machine : IPowerDraw
{
    /// <summary>
    /// The site id of the building.
    /// </summary>
    public required string Site { get; init; }
    /// <summary>
    /// The site <see cref="ProductionSystem"/> last resolved for <see cref="Site"/>, with the stamp of the site sources it was resolved at (null:
    /// not resolved yet, or not kept); replaced whole, so a reader on any thread sees a stamp with its own site. Not saved, not hashed.
    /// </summary>
    internal ProductionSystem.ResolvedSite? Resolved { get; set; }
    /// <summary>
    /// The key the building's fixtures are registered under (<see cref="ProductionSystem.WorkplaceKey"/> of <see cref="Site"/>): a town machine's
    /// building or layout object, any other's site id. Made on first use. Not saved, not hashed.
    /// </summary>
    internal string Place => _place ??= ProductionSystem.WorkplaceKey(Site);
    /// <summary>
    /// The value of <see cref="Place"/> once made.
    /// </summary>
    string? _place;
    /// <summary>
    /// Cached level-town site index of a town-work machine (<see cref="int.MinValue"/>: not resolved yet, -1: none). Not saved, not hashed.
    /// </summary>
    internal int TownSiteIndex { get; set; } = int.MinValue;
    /// <summary>
    /// The building's machine data.
    /// </summary>
    public required MachineData Data { get; init; }
    /// <summary>
    /// Where the building stands (its items drop here when it goes); it moves with a carrier that carries the building (docs/modding.md
    /// "Carriers").
    /// </summary>
    public System.Numerics.Vector3 Position
    {
        get => _position;
        init => _position = value;
    }
    /// <summary>
    /// <see cref="Position"/>'s value.
    /// </summary>
    System.Numerics.Vector3 _position;

    /// <summary>
    /// Cached index in <see cref="MachineRegistry.All"/> (-1 when not registered).
    /// </summary>
    internal int ListIndex { get; set; } = -1;

    /// <summary>
    /// Moves it with the carrier carrying its building (serial phases).
    /// </summary>
    public void MoveTo(System.Numerics.Vector3 position)
    {
        int before = MachineRegistry.ZoneOf(this);
        _position = position;
        Registry?.NoteMove(this, before);
    }

    /// <summary>
    /// The registry the machine was added to, which counts its moves (<see cref="MachineRegistry.Moves"/>); null before.
    /// </summary>
    internal MachineRegistry? Registry { get; set; }

    /// <summary>
    /// The items the machine held as saved once its saved inventory was read (null: none read); a save that finds them unchanged leaves that
    /// record as it was (<c>Saving/MachineSave</c>).
    /// </summary>
    public IReadOnlyList<Meitou.Data.Save.SaveItem>? LoadedItems { get; set; }
    /// <summary>
    /// The recipe inputs, by section.
    /// </summary>
    public InputSlot[] Inputs { get; init; } = [];
    /// <summary>
    /// The recipe output (null: none).
    /// </summary>
    public OutputSlot? Output { get; init; }
    /// <summary>
    /// The storage grid of a building with <c>has inventory</c> (a research bench's books).
    /// </summary>
    public Inventory? Storage { get; init; }
    /// <summary>
    /// A farm's crop (null: not a farm).
    /// </summary>
    public FarmState? Farm { get; init; }
    /// <summary>
    /// A crafting bench's queue and output.
    /// </summary>
    public CraftState? Craft { get; init; }
    /// <summary>
    /// A storage with its grid: what the storage finders pick from (<c>ProductionSystem.BestStore</c>). Fixed for the machine, as its data and grid
    /// are.
    /// </summary>
    internal bool IsStore => Data.IsStorage && Storage is not null;
    /// <summary>
    /// A machine the per-item storage finder may put output into (<c>ProductionSystem.TakesOutput</c>): a function 2 storage, or a machine of the
    /// fill finder's mask (<see cref="FillSources.InMask"/>) that is no storage. Fixed for the machine, as its data is.
    /// </summary>
    internal bool IsPutTarget => Data.IsStorage ? Data.IsStorageBuilding : FillSources.InMask(Data.Function);
    /// <summary>
    /// A machine a fetch may take its item from (<c>ProductionSystem.NearestSource</c>): no storage, with an output or a bench's finished items.
    /// Fixed for the machine, as its data and slots are.
    /// </summary>
    internal bool IsSupplier => !Data.IsStorage && (Output is not null || Craft is not null);
    /// <summary>
    /// The resource yield (<c>resource mult</c>): 1 without a resource, else the ground's value (0 becomes 0.5); for a farm its fertility factor.
    /// </summary>
    public float Yield { get; set; } = 1;
    /// <summary>
    /// A farm's crop match with the biome (C).
    /// </summary>
    public float CropMatch { get; set; } = 1;
    /// <summary>
    /// A farm's water draw per second: <c>consumption rate</c> / G x the biome's <c>farm water usage</c>.
    /// </summary>
    public float WaterRate { get; set; }
    /// <summary>
    /// Production status (<c>+0x468</c>, docs/game/buildings-production.md "Blocked output"): 2 ready or working (a producer starts there), 1 output
    /// full (blocked: the planner's states 63 / 64 read it), 0 nothing to work with. Not saved (the original saves no such key). Hashed.
    /// </summary>
    public byte Status { get; set; }

    /// <summary>
    /// The inputs row 94's finder walks, in list order (<c>FUN_14059d9b0</c>, <b>Verified</b>): those that rate and hold none of their item (slot
    /// <c>0x560</c>, <c>FUN_140299d00</c>), else, with none such, those with room (slot <c>0x568</c>, <c>FUN_140299b60</c>). An idle bench section
    /// has no item (<see cref="InputSlot.Idle"/>) and is left out.
    /// </summary>
    public IEnumerable<InputSlot> FillOrder
    {
        get
        {
            bool unstocked = HasUnstockedInput;
            return Inputs.Where(i => InFillOrder(i, unstocked));
        }
    }

    /// <summary>
    /// Whether some input rates and holds none of its item (slot <c>0x560</c> lists one): <see cref="FillOrder"/> then holds only such inputs.
    /// </summary>
    public bool HasUnstockedInput
    {
        get
        {
            foreach (var input in Inputs)
                if (InFillOrder(input, unstocked: true)) return true;
            return false;
        }
    }

    /// <summary>
    /// The first active input of this record, optionally requiring a positive consumption rate. Missing inputs return -1.
    /// </summary>
    internal int InputIndex(string record, bool positiveRate = false)
    {
        for (int i = 0; i < Inputs.Length; i++)
        {
            var input = Inputs[i];
            if (input.Takes(record) && (!positiveRate || input.Rate > 0)) return i;
        }

        return -1;
    }

    /// <summary>
    /// Whether <paramref name="input"/> is one of <see cref="FillOrder"/>'s, given <see cref="HasUnstockedInput"/> as <paramref name="unstocked"/>.
    /// </summary>
    public static bool InFillOrder(InputSlot input, bool unstocked) =>
        !input.Idle && (unstocked ? input.Rate > 0 && input.Count == 0 : input.Count < input.Recipe.Capacity);

    /// <summary>
    /// Whether <paramref name="input"/> is spent (<c>FUN_140298b70</c>, <b>Verified</b>): rated, holds no item and its level is 0.001 or less.
    /// </summary>
    public static bool IsEmptyInput(InputSlot input) => input.Rate > 0 && input.Count == 0 && input.Level <= 0.001f;

    /// <summary>
    /// Whether a farm's crop is ripe or dead with plants left to harvest or clear: the operator works it without water (the farm's slot 149
    /// <c>FUN_1400df280</c> and <c>dontNeedWorkRightNow</c> <c>FUN_1400f6e00</c>, <b>Verified</b>). False for any other machine.
    /// </summary>
    public bool CropDue =>
        Farm is { } f && f.Harvested < f.Plants.Length && (f.Growth >= 1 || f.Death >= Data.Farm!.DeathThreshold);

    /// <summary>
    /// <c>machineHasEmptyInputs</c> (slot 149 <c>FUN_140298b70</c>, <b>Verified</b>): some rated input holds no item and its level is spent (0.001
    /// or less). A farm's own (<c>FUN_1400df280</c>, <b>Verified</b>) is false while its crop is due (<see cref="CropDue"/>).
    /// </summary>
    public bool HasEmptyInputs
    {
        get
        {
            if (CropDue) return false;

            foreach (var input in Inputs)
                if (IsEmptyInput(input)) return true;
            return false;
        }
    }

    /// <summary>
    /// <c>isMachineOutputFull</c>, the output half of <c>isMachineJammed</c> (slot 175, <c>FUN_140296fb0</c>, <b>Verified</b>): a production machine
    /// with an output whose status is 1. Farms, benches and storages have variants of their own that Meitou does not evaluate (false).
    /// </summary>
    public bool OutputBlocked => Status == 1 && Output is not null && Farm is null && Craft is null && !Data.IsStorage;

    /// <summary>
    /// <c>isMachineJammed</c> (<c>FUN_1405a2e60</c>, <b>Verified</b>): an empty input, else a blocked output.
    /// </summary>
    public bool Jammed => HasEmptyInputs || OutputBlocked;
    /// <summary>
    /// Characters working it this tick (derived; not saved, not hashed).
    /// </summary>
    public int Operators
    {
        get;
        set
        {
            SetOperators(ref field, value);
            if (value != 0) EmptyBedWorked?.Invoke();
        }
    }

    /// <summary>
    /// An empty skeleton bed must still override a worker count assigned independently of its sleepers, including a direct mod edit.
    /// </summary>
    internal Action? EmptyBedWorked { get; set; }

    /// <summary>
    /// The farm operators' effective Farming levels divided by 100, summed this tick for its panel. Derived; not saved or hashed.
    /// </summary>
    public float FarmerSkillTotal { get; set; }
    /// <summary>
    /// The character that last worked a crafting bench: the exe's operator hand (building <c>+0x4d0</c>, written by each operator's tick in
    /// <c>FUN_1402b5a40</c> and never cleared), which the Craft tab's Current Smith reads. Derived; not saved, not hashed (the original's handle is
    /// not saved either).
    /// </summary>
    public CharacterId Smith { get; set; } = CharacterId.None;
    /// <summary>
    /// Operators last tick: what a consumer's draw is scaled by (the grid runs after the operators, so its result applies one tick later).
    /// </summary>
    public int LastOperators { get; set => SetOperators(ref field, value); }

    /// <summary>
    /// Machines worked this tick or last take part in every server publish.
    /// </summary>
    internal bool WorkedRecently => Operators > 0 || LastOperators > 0;

    /// <summary>
    /// Keep the registry's publish set current even when a mod writes either count directly.
    /// </summary>
    void SetOperators(ref int count, int value)
    {
        bool before = WorkedRecently;
        count = value;
        if (WorkedRecently != before) Registry?.NoteOperators(this);
    }

    /// <summary>
    /// The power factor its work is scaled by: granted / demand for a consumer (1 with no demand); health is <see cref="Health"/>
    /// (docs/game/buildings-production.md "Power").
    /// </summary>
    public float Power { get; set; } = 1;
    /// <summary>
    /// A consumer's demand and the share granted, a generator's output, a battery's flow (+ charging, - draining).
    /// </summary>
    public float Demand { get; set; }
    /// <summary>
    /// The share of <see cref="Demand"/> the grid granted (see <see cref="Demand"/>).
    /// </summary>
    public float Granted { get; set => SetBatteryValue(ref field, value); }

    /// <summary>
    /// The bank integrating this battery's last grant. Null outside a grid and on every other kind of machine.
    /// </summary>
    internal BatteryBank? Bank { get; set; }

    /// <summary>
    /// Wakes the grid's batteries on a change, including direct edits from code mods.
    /// </summary>
    void SetBatteryValue(ref float current, float value)
    {
        if (current != value) Bank?.Invalidate();
        current = value;
    }

    /// <summary>
    /// A generator's load (<c>vfunc_167</c>): the share of its output the grid uses; fuel burns at this rate.
    /// </summary>
    public float Usage { get; set; }
    /// <summary>
    /// A battery's store in seconds at its rate (the save's <c>batterycharge</c>).
    /// </summary>
    public float Charge { get; set => SetBatteryValue(ref field, value); }
    /// <summary>
    /// A battery's town grid this tick (the town's power object, slot 0x268): whether there is one, and whether its batteries charged (+0x488) or
    /// drained (+0x484) overall, which the battery's header word reads (<c>FUN_140300b40</c>). Derived each tick; not saved, not hashed.
    /// </summary>
    public bool OnGrid { get; set; }
    /// <summary>
    /// Its building belongs to no town at all (NO_TOWN, docs/game/buildings-production.md "Town at materialization"), so no power frame runs it and a
    /// machine that draws power gets none. Derived each tick; not saved, not hashed.
    /// </summary>
    public bool NoTown { get; set; }
    /// <summary>
    /// Whether the battery's town grid charged its batteries overall this tick (see <see cref="OnGrid"/>).
    /// </summary>
    public bool GridCharging { get; set; }
    /// <summary>
    /// Whether the battery's town grid drained its batteries overall this tick (see <see cref="OnGrid"/>).
    /// </summary>
    public bool GridDraining { get; set; }
    /// <summary>
    /// A battery's capacity now (data + research), for the view.
    /// </summary>
    public float Store { get; set => SetBatteryValue(ref field, value); }
    /// <summary>
    /// A generator's or battery's rated output (<c>UseableStuff::getMaxPower</c> <c>FUN_1402976a0</c>: <c>power output</c> + the research
    /// increase, no health), for its panel's bars. Derived each tick; not saved, not hashed.
    /// </summary>
    public float Rated { get; set; }
    /// <summary>
    /// A generator's output now (slot 166, <c>GeneratorBuilding::getPowerOutput</c>), whether or not a town frame ran it this tick, for its panel's
    /// <c>Power Output</c> bar. Derived each tick; not saved, not hashed.
    /// </summary>
    public float OutputNow { get; set; }
    /// <summary>
    /// The power share its work is scaled by (slot 109 <c>FUN_140296e00</c>: the grant over the demand of slot 163 <c>FUN_140299630</c>, 1 with no
    /// demand, <b>Verified</b>): <see cref="Power"/>; a battery below its capacity now (<see cref="Store"/>) asks its whole |rated output|, so it works
    /// at its grant over that (0 while it charges from nothing, negative while it drains), and at its capacity it asks nothing and works at 1. A
    /// battery's reads <see cref="Rated"/> and <see cref="Store"/> of this tick.
    /// </summary>
    public float PowerShare
    {
        get
        {
            if (!Data.IsBattery) return Power;

            float rate = MathF.Abs(Rated);
            return rate > 0 && Charge < Store ? Granted / rate : 1;
        }
    }
    /// <summary>
    /// The save's <c>gets battery</c>: a consumer short of generator power draws from batteries (default on).
    /// </summary>
    public bool GetsBattery { get; set; } = true;
    /// <summary>
    /// The save's <c>power on</c> (default on; no UI switch yet).
    /// </summary>
    public bool PowerOn { get; set; } = true;
    /// <summary>
    /// A storage's put priority, the player's setting on its panel (<see cref="Items.StoragePriority"/>; save key <c>meitou put priority</c>):
    /// where the game's searches put things first. Normal by default. Engine setting, not in the original.
    /// </summary>
    public Items.StoragePriority PutPriority { get; internal set; }
    /// <summary>
    /// A storage's take priority, the player's setting on its panel (save key <c>meitou take priority</c>): where the game's searches take
    /// things from first. Normal by default. Engine setting, not in the original.
    /// </summary>
    public Items.StoragePriority TakePriority { get; internal set; }

    /// <summary>
    /// Whether either direction overrides the default ordering of storage candidates.
    /// </summary>
    internal bool HasStoragePriority => PutPriority != Items.StoragePriority.Normal || TakePriority != Items.StoragePriority.Normal;
    /// <summary>
    /// A storage's shop stock toggle, the player's setting on its panel (save key <c>meitou shop stock</c>): when on, its inventory is available
    /// to the player's owned shop alongside its shop counters. Off by default. Engine setting, not in the original.
    /// </summary>
    public bool ShopStock { get; internal set; }

    /// <summary>
    /// The storage's priority for <paramref name="use"/> (<see cref="PutPriority"/> or <see cref="TakePriority"/>).
    /// </summary>
    public Items.StoragePriority PriorityFor(Items.StorageUse use) => use == Items.StorageUse.Put ? PutPriority : TakePriority;
    /// <summary>
    /// The save's <c>broken</c> (UseableStuff <c>+0x3b6</c>, docs/game/buildings-production.md "Broken machines"): set by every dismantle step
    /// (<c>Building::addDismantleProgress</c>), cleared by a build step that leaves progress above 0, by completion and by the ruin's first tick. A
    /// broken turret cannot be manned.
    /// </summary>
    public bool Broken { get; set; }
    /// <summary>
    /// What the machine tells its sound emitter (docs/audio.md "Point emitters"): the exe's efficiency (<c>FarmBuilding::vfunc_108</c>) and whether
    /// it has power (<c>FUN_140299370</c>). Derived every tick for the host's display; not saved, not hashed.
    /// </summary>
    public float Efficiency { get; set; }
    /// <summary>
    /// Whether the machine has power, for its sound emitter (see <see cref="Efficiency"/>).
    /// </summary>
    public bool HasPower { get; set; }
    /// <summary>
    /// Building health, a factor of its work (the exe's slot 109, <c>FUN_140296e00</c>): construction progress / target capped at 1 (1 for a rock or
    /// a target of 0), and the research production multiplier. Derived each tick; not saved, not hashed.
    /// </summary>
    public float Health { get; set => SetBatteryValue(ref field, value); } = 1;
    /// <summary>
    /// Building slot 59 (<c>isIndoors</c>) is set and it is not under the open sky: its record is <c>is interior furniture</c> and it stands in a
    /// building, not on an open roof (<c>BuildSite.Outside</c>; a farm's crop match reads slot 59 alone); and slot 164: it works now
    /// (a light building outdoors only while it is not daytime, every other always). An inactive machine draws no power and its efficiency is 0.
    /// A place a code mod closes in counts too (<see cref="Weather.Shelter.Enclosed"/>). Derived each tick; not saved, not hashed.
    /// </summary>
    public bool Indoors { get; set; }
    /// <summary>
    /// No rain falls on it: it is <see cref="Indoors"/> or under a code mod's roof (<see cref="Weather.Shelter.Roof"/>). Derived each tick; not
    /// saved, not hashed.
    /// </summary>
    public bool Roofed { get; set; }
    /// <summary>
    /// Whether it works now (slot 164; see <see cref="Indoors"/>): an inactive machine draws no power and its efficiency is 0.
    /// </summary>
    public bool Active { get; set; } = true;
    /// <summary>
    /// The research production multiplier of the machine's building, set each tick.
    /// </summary>
    public float ProductionMult { get; set; } = 1;
    /// <summary>
    /// A wind generator's share of its output: its blade's <see cref="Meitou.Data.World.RotorSpec.WindShare"/> of the wind at the site (derived each
    /// tick; not saved, not hashed).
    /// </summary>
    public float Wind { get; set; }
    /// <summary>
    /// The wind range of the rotor this placement spawned (<see cref="Meitou.Data.World.WorldObjectLayout.WindRotor"/>; derived at creation, not
    /// saved); null: the share is 0.
    /// </summary>
    public (float Min, float Max)? WindRotor { get; init; }
    /// <summary>
    /// A wind generator's wind speed at the site (units/s) and its rated output (data + research), for its panel; derived each tick.
    /// </summary>
    public float WindSpeed { get; set; }
    /// <summary>
    /// A wind generator's rated output (data + research), for its panel (see <see cref="WindSpeed"/>).
    /// </summary>
    public float WindRated { get; set; }
    /// <summary>
    /// A rain collector's rain strength (<c>FUN_140298400</c>): the <c>wetness</c> of the current weather of the region at the site unless that
    /// weather's <c>affect type</c> is acid (2), 0 without weather; derived each tick for its panel.
    /// </summary>
    public float Rain { get; set; }
    /// <summary>
    /// What its parts with <c>rotation function</c> ROTATION_OUTPUT turn by (<c>getOutputBasedRotationSpeedMult</c>,
    /// docs/game/buildings-production.md "Rotating parts"): a generator's output x 0.01 while switched on, every other machine's
    /// <see cref="Efficiency"/>. Derived each tick for the host's display; not saved, not hashed.
    /// </summary>
    public float Rotation { get; set; }
    /// <summary>
    /// An item furnace's <c>active</c> (FurnaceBuilding <c>+0x490</c>): it is burning its grid (<see cref="Storage"/>), which is closed meanwhile.
    /// Not saved (the original's save keeps no such key, so a loaded furnace is idle).
    /// </summary>
    public bool Burning { get; set; }
    /// <summary>
    /// An item furnace's input level (1 when it starts burning, down to 0; the save's <c>consumption amount-0</c>).
    /// </summary>
    public float BurnLevel { get; set; }
    /// <summary>
    /// A burning furnace's grid takes and gives nothing (<c>InventorySection::setEnabled</c> off).
    /// </summary>
    public bool Closed => Burning && Data.IsFurnace;
    /// <summary>
    /// An item furnace's grid metal (<see cref="ProductionSystem.FurnaceMetal"/>), for its panel; derived each tick and after commands applied while
    /// paused, not saved, not hashed.
    /// </summary>
    public float Metal { get; set; }
    /// <summary>
    /// The view last published and the values it was made from (<see cref="MachineRegistry.Published"/>); not saved, not hashed.
    /// </summary>
    internal MachineViewCache View { get; } = new();

    /// <summary>
    /// The view last made with the storage's items for a seat that shows the machine on a server's world, and the values it was made from
    /// (<see cref="World.ShownMachines"/>): apart from <see cref="View"/>, which there holds the view with no storage shown. Made on first use;
    /// not saved, not hashed.
    /// </summary>
    internal MachineViewCache ShownView => field ??= new MachineViewCache();

    /// <summary>
    /// A player-built bed's effective healing bonus from its sleeping fixture. Other panels keep the data's output value.
    /// </summary>
    internal float? HealingBonus(World world)
    {
        if (Data.Function != Meitou.Data.World.TownBuildings.BedFunction) return null;

        foreach (var fixture in world.Fixtures.OfBuilding(Site))
        {
            if (fixture.Kind != Locks.FixtureKind.Bed) continue;

            return world.SystemOf<Bodies.BodySystem>()?.BedEffect(world, fixture).Factor;
        }

        return null;
    }

    /// <summary>
    /// Adds the machine's state to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(Rng.StableHash(Site));
        h.Add(Yield);
        h.Add(Status);
        h.Add(Power);
        h.Add(Charge);
        h.Add(Granted);
        if (Broken) h.Add(0x42726B6E);
        if (HasStoragePriority)
        {
            h.Add(0x50726931);
            h.Add((int)PutPriority);
            h.Add((int)TakePriority);
        }
        if (ShopStock) h.Add(0x53685374);

        if (Data.IsFurnace) { h.Add(Burning ? 1 : 0); h.Add(BurnLevel); }
        foreach (var i in Inputs)
        {
            h.Add(i.Count);
            h.Add(i.Level);

            // Leftovers join only when present, so hashes without them stay as they were.
            if (i.Strays.Count > 0) h.Add(0x53747279);
            foreach (var stray in i.Strays)
            {
                h.Add(Rng.StableHash(stray.Item));
                h.Add(stray.Count);
            }
        }
        if (Output is { } o) { h.Add(o.Count); h.Add(o.Progress); }
        if (Storage is { } s)
        {
            h.Add(s.Items.Count);
            foreach (var item in s.Items)
            {
                h.Add(Rng.StableHash(item.Record));
                h.Add(item.Quantity);
                h.Add(item.X);
                h.Add(item.Y);
            }
        }

        if (Farm is { } f)
        {
            h.Add(f.Growth);
            h.Add(f.Death);
            h.Add(f.Start);
            h.Add(f.Harvested);
            h.Add(f.HarvestProgress);
            h.Add(f.ClearProgress);
            h.Add((byte)f.Status);
            foreach (var p in f.Plants) h.Add(p);
            if (f.EatProgress != 0) h.Add(f.EatProgress);
        }

        if (Craft is { } c)
        {
            h.Add(c.Queue.Count);
            h.Add(c.Repeat ? 1 : 0);
            h.Add(c.Done.Count);
            foreach (var j in c.Queue)
            {
                h.Add(Rng.StableHash(j.Option.Key));
                h.Add(j.Progress);
                h.Add(j.Critical);
                if (j.Bill is { } bill)
                {
                    h.Add(Rng.StableHash(bill.Id.ToString("N")));
                    h.Add(Rng.StableHash(bill.Settings.Name));
                    h.Add(bill.Settings.Remaining);
                    h.Add(bill.Settings.StockTarget ?? -1);
                    h.Add(bill.Settings.ResumeAt ?? -1);
                    h.Add(bill.Settings.StockGrade);
                    h.Add(bill.Settings.ExactGrade ? 1 : 0);
                    h.Add(bill.StockPaused ? 1 : 0);
                }
            }
            foreach (var d in c.Done) { h.Add(Rng.StableHash(d.Record)); h.Add(d.Quantity); h.Add(d.Quality); }

            // Remembered levels of items no section holds (the held ones are in Inputs), sorted: a loaded map also lists the held ones.
            if (c.Partial.Count > 0)
            {
                foreach (var (item, level) in c.Partial.OrderBy(p => p.Key, StringComparer.Ordinal))
                    if (!Inputs.Any(i => i.Item == item)) { h.Add(Rng.StableHash(item)); h.Add(level); }
            }
        }
    }
}

/// <summary>
/// The machines of the player's buildings, by site id, in the order they were made. Hashed only while it holds one.
/// </summary>
public sealed class MachineRegistry
{
    /// <summary>
    /// The machines in the order they were made.
    /// </summary>
    readonly List<Machine> _all = [];
    /// <summary>
    /// The seats among the machines (<see cref="MachineData.IsSeat"/>), in the order they were made: the chair search walks these, not every
    /// machine. Made again at each change of the set.
    /// </summary>
    readonly List<Machine> _seats = [];
    /// <summary>
    /// The storages among the machines (<see cref="Machine.IsStore"/>), in the order they were made: the storage searches walk these. Made again
    /// at each change of the set.
    /// </summary>
    readonly List<Machine> _stores = [];
    /// <summary>
    /// The machines of <see cref="Inventories"/>. Made again at each change of the set.
    /// </summary>
    readonly List<Machine> _inventories = [];
    /// <summary>
    /// The machines of <see cref="Counters"/>.
    /// </summary>
    readonly List<Machine> _counters = [];
    /// <summary>
    /// The machines the per-item storage finder may put output into (<see cref="Machine.IsPutTarget"/>), in the order they were made. Made again
    /// at each change of the set.
    /// </summary>
    readonly List<Machine> _putTargets = [];
    /// <summary>
    /// The machines a fetch may take from (<see cref="Machine.IsSupplier"/>), in the order they were made. Made again at each change of the set.
    /// </summary>
    readonly List<Machine> _suppliers = [];

    /// <summary>
    /// Research benches, in registry order.
    /// </summary>
    readonly List<Machine> _researchBenches = [];

    /// <summary>
    /// Machines that require per-tick stepping (farms, producers, furnaces), in registry order.
    /// </summary>
    readonly List<Machine> _steppable = [];

    /// <summary>
    /// Power generators, in registry order.
    /// </summary>
    readonly List<Machine> _generators = [];

    /// <summary>
    /// Cages and skeleton beds, whose operators are the characters in them, in registry order.
    /// </summary>
    readonly List<Machine> _occupied = [];

    /// <summary>
    /// Crafting stations (<see cref="Machine.Craft"/> non-null), in registry order.
    /// </summary>
    readonly List<Machine> _craftStations = [];

    /// <summary>
    /// The machines by site id.
    /// </summary>
    readonly Dictionary<string, Machine> _bySite = new(StringComparer.Ordinal);
    /// <summary>
    /// The machines' views last published, kept while none of them changed.
    /// </summary>
    BlockList<MachineSnapshot> _published = BlockList<MachineSnapshot>.Empty;

    /// <summary>
    /// The <see cref="Revision"/> of <see cref="_published"/>: while it stands, each machine keeps its place there.
    /// </summary>
    long _publishedRevision = -1;

    /// <summary>
    /// Machines that crossed zones or replaced a published entry, including id reuse between sends.
    /// </summary>
    readonly HashSet<Machine> _crossings = [];

    /// <summary>
    /// Each machine's view as of the last publish, by place, for the workers of the next to compare theirs with (<see cref="MakeViews"/>).
    /// </summary>
    MachineSnapshot?[] _views = [];

    /// <summary>
    /// By place, whether the publish found another view or zone for the machine than the last one did.
    /// </summary>
    bool[] _viewChanged = [];

    /// <summary>
    /// Places needing an extra view between their usual server turns, updated when worker counts change.
    /// </summary>
    bool[] _operatorViews = [];

    /// <summary>
    /// The changed views of the publish with their places, reused.
    /// </summary>
    readonly List<(int Index, MachineSnapshot View)> _viewChanges = [];

    /// <summary>
    /// The publishes a server takes to look at every idle machine again (<see cref="LooksAgain"/>).
    /// </summary>
    const int ServerViewTurns = 4;
    /// <summary>
    /// The turns the machines' views are looked at in: 1, all at every publish, but on a server.
    /// </summary>
    int _viewTurns = 1;
    /// <summary>
    /// The turn of this publish, below <see cref="_viewTurns"/>.
    /// </summary>
    int _viewTurn;

    /// <summary>
    /// The machines one worker job makes the views of, a multiple of <see cref="ServerViewTurns"/> so each block starts on turn zero.
    /// </summary>
    const int ViewBlock = 256;

    /// <summary>
    /// The zone key of each machine as of the last publish, by place, so <see cref="Published"/> marks only changed or removed machine zones dirty.
    /// </summary>
    int[] _publishedZones = [];

    /// <summary>
    /// Per-zone mutation counters incremented whenever a machine's published snapshot changes, is added, or is removed.
    /// </summary>
    readonly Dictionary<int, long> _zoneRevisions = [];

    /// <summary>
    /// Frozen snapshot of <see cref="_zoneRevisions"/> until the next <see cref="TouchZone"/>.
    /// </summary>
    Dictionary<int, long>? _publishedZoneRevisions;

    /// <summary>
    /// Cached set of item records made or crafted by non-town-work suppliers, keyed by <see cref="SuppliersRevision"/>.
    /// </summary>
    sealed record MadeRecordsCache(long Revision, HashSet<string> Records);

    /// <summary>
    /// Current <see cref="MadeRecordsCache"/> built lazily for <see cref="PlayerSupplierMakes"/>.
    /// </summary>
    volatile MadeRecordsCache? _madeRecords;

    /// <summary>
    /// Serializes lazy rebuilds of <see cref="_madeRecords"/> across parallel decision-look workers.
    /// </summary>
    readonly Lock _madeRecordsGate = new();

    /// <summary>
    /// The <see cref="Stores"/> by gatherer's search area.
    /// </summary>
    readonly Locks.TownAreaIndex<Machine> _storesByArea = new(static m => m.Position);

    /// <summary>
    /// The <see cref="PutTargets"/> by gatherer's search area.
    /// </summary>
    readonly Locks.TownAreaIndex<Machine> _putTargetsByArea = new(static m => m.Position);

    /// <summary>
    /// The number of machines.
    /// </summary>
    public int Count => _all.Count;
    /// <summary>
    /// The machines in the order they were made.
    /// </summary>
    public IReadOnlyList<Machine> All => _all;
    /// <summary>
    /// The machines that are seats (<see cref="MachineData.IsSeat"/>), in the order they were made.
    /// </summary>
    public IReadOnlyList<Machine> Seats => _seats;
    /// <summary>
    /// The machines that are storages (<see cref="Machine.IsStore"/>), in the order they were made.
    /// </summary>
    internal IReadOnlyList<Machine> Stores => _stores;
    /// <summary>
    /// The machines with an inventory of their own (<see cref="Machine.Storage"/>), storages or not, in the order they were made.
    /// </summary>
    internal IReadOnlyList<Machine> Inventories => _inventories;
    /// <summary>
    /// The machines the per-item storage finder may put output into (<see cref="Machine.IsPutTarget"/>), in the order they were made.
    /// </summary>
    internal IReadOnlyList<Machine> PutTargets => _putTargets;
    /// <summary>
    /// The <see cref="Stores"/> in <paramref name="area"/>, in their order.
    /// </summary>
    internal IReadOnlyList<Machine> StoresIn(in Locks.FixtureRegistry.TownArea area) => _storesByArea.In(area, _stores);
    /// <summary>
    /// The <see cref="PutTargets"/> in <paramref name="area"/>, in their order.
    /// </summary>
    internal IReadOnlyList<Machine> PutTargetsIn(in Locks.FixtureRegistry.TownArea area) => _putTargetsByArea.In(area, _putTargets);
    /// <summary>
    /// The machines a fetch may take from (<see cref="Machine.IsSupplier"/>), in the order they were made.
    /// </summary>
    internal IReadOnlyList<Machine> Suppliers => _suppliers;
    /// <summary>
    /// The shop counters (<see cref="Meitou.Data.World.TownBuildings.ShopFunction"/>), in the order they were made.
    /// </summary>
    internal IReadOnlyList<Machine> Counters => _counters;

    /// <summary>
    /// Research benches, in registry order. Callers reading storage must check <see cref="Machine.Storage"/>.
    /// </summary>
    internal IReadOnlyList<Machine> ResearchBenches => _researchBenches;

    /// <summary>
    /// Machines that require per-tick stepping (farms, producers, furnaces), in registry order.
    /// </summary>
    internal IReadOnlyList<Machine> Steppable => _steppable;

    /// <summary>
    /// Power generators, in registry order.
    /// </summary>
    internal IReadOnlyList<Machine> Generators => _generators;

    /// <summary>
    /// Cages and skeleton beds, whose operators are the characters in them, in registry order.
    /// </summary>
    internal IReadOnlyList<Machine> Occupied => _occupied;

    /// <summary>
    /// Crafting stations (<see cref="Machine.Craft"/> non-null), in registry order.
    /// </summary>
    internal IReadOnlyList<Machine> CraftStations => _craftStations;

    /// <summary>
    /// Whether any non-storage, non-town-work machine makes or crafts <paramref name="record"/>. Thread-safe during look rounds.
    /// </summary>
    internal bool PlayerSupplierMakes(string record)
    {
        long rev = SuppliersRevision;
        var cache = _madeRecords;
        if (cache is null || cache.Revision != rev)
        {
            lock (_madeRecordsGate)
            {
                cache = _madeRecords;
                if (cache is null || cache.Revision != rev)
                {
                    var records = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < _suppliers.Count; i++)
                    {
                        var s = _suppliers[i];
                        if (ProductionSystem.IsTownWork(s.Site)) continue;
                        if (s.Output is { } output) records.Add(output.Recipe.Item);
                        if (s.Data.Craft is { } craft)
                        {
                            for (int c = 0; c < craft.Options.Count; c++) records.Add(craft.Options[c].Item);
                        }
                    }

                    _madeRecords = cache = new MadeRecordsCache(rev, records);
                }
            }
        }

        return cache.Records.Contains(record);
    }

    /// <summary>
    /// The machine of site <paramref name="site"/>; null when it has none.
    /// </summary>
    public Machine? Find(string site) => _bySite.GetValueOrDefault(site);
    /// <summary>
    /// Whether any machine has a storage priority other than Normal (<see cref="Machine.PutPriority"/>, <see cref="Machine.TakePriority"/>), so the
    /// game's storage searches rank storages (<see cref="World.StorageMayOutrank"/>). Recounted between ticks, whenever the machines or a priority
    /// change.
    /// </summary>
    public bool AnyStoragePriority { get; private set; }
    /// <summary>
    /// Bumped on every change the host shows (items, progress, status): by <see cref="Touch"/> and by a <see cref="Published"/> whose views changed.
    /// </summary>
    public long Version { get; private set; }
    /// <summary>
    /// Bumped every tick the machines work (<see cref="ProductionSystem.SlowWorld"/>): the views that also read the characters at the machines (the
    /// smiths, the research) refresh on it as well as on <see cref="Version"/>.
    /// </summary>
    public long Worked { get; private set; }
    /// <summary>
    /// Bumped whenever a machine is added, replaced or removed (not by <see cref="Touch"/>): what a cache of the machine set compares. Never goes
    /// down.
    /// </summary>
    internal long Revision { get; private set; }

    /// <summary>
    /// Bumped whenever a machine is removed or the registry is cleared, so site-to-machine creation scans skip machine additions.
    /// </summary>
    internal long Removals { get; private set; }

    /// <summary>
    /// Bumped whenever <see cref="Seats"/> membership changes.
    /// </summary>
    internal long SeatsRevision { get; private set; }

    /// <summary>
    /// Bumped whenever <see cref="Stores"/> membership changes.
    /// </summary>
    internal long StoresRevision { get; private set; }

    /// <summary>
    /// Membership of <see cref="Inventories"/>, including machines with inventory outside the storage finder.
    /// </summary>
    internal long InventoriesRevision { get; private set; }

    /// <summary>
    /// Machines that can supply ingredients or finished goods to a settlement stock count.
    /// </summary>
    internal long StockRevision { get; private set; }

    /// <summary>
    /// Bumped whenever <see cref="Suppliers"/> membership changes.
    /// </summary>
    internal long SuppliersRevision { get; private set; }

    /// <summary>
    /// Bumped whenever <see cref="PutTargets"/> membership changes.
    /// </summary>
    internal long PutTargetsRevision { get; private set; }

    /// <summary>
    /// Bumped whenever a machine moves (<see cref="Machine.MoveTo"/>): what a cache of the machines' places compares with <see cref="Revision"/>.
    /// </summary>
    internal long Moves { get; private set; }

    /// <summary>
    /// Only crossings change zone membership without a structural registry edit.
    /// </summary>
    internal long ZoneMoves { get; private set; }

    /// <summary>
    /// Count a move and wake the spatial publisher when the machine leaves its zone.
    /// </summary>
    internal void NoteMove(Machine machine, int previousZone)
    {
        Moves++;
        DropAreas();
        if (ZoneOf(machine) == previousZone) return;

        int index = machine.ListIndex;
        if ((uint)index >= (uint)_all.Count || _all[index] != machine) return;

        ZoneMoves++;
        _crossings.Add(machine);
    }

    /// <summary>
    /// A change of places rebuilds the marks at publication. In between, update only the machine that started or stopped work.
    /// </summary>
    internal void NoteOperators(Machine machine)
    {
        if (_publishedRevision != Revision) return;

        int i = machine.ListIndex;
        if ((uint)i < (uint)_all.Count && _all[i] == machine) _operatorViews[i] = machine.WorkedRecently;
    }

    /// <summary>
    /// Notes a machine added, replaced or removed, once the lists by kind have it.
    /// </summary>
    void NoteSetChange()
    {
        Revision++;
        DropAreas();
    }

    /// <summary>
    /// Forgets which machines stand in which search area.
    /// </summary>
    void DropAreas()
    {
        _storesByArea.Clear();
        _putTargetsByArea.Clear();
    }

    /// <summary>
    /// Notes a change the host shows: bumps <see cref="Version"/>. The machines' views need no touch (each publish compares them value by value);
    /// the views made from other state too read the version.
    /// </summary>
    public void Touch() => Version++;

    /// <summary>
    /// Notes a tick of the machines' work: bumps <see cref="Worked"/>.
    /// </summary>
    internal void Work() => Worked++;

    /// <summary>
    /// Sets a storage's priority for <paramref name="use"/> and recounts <see cref="AnyStoragePriority"/>; serial phases only.
    /// </summary>
    internal void SetPriority(Machine machine, Items.StorageUse use, Items.StoragePriority level)
    {
        if (use == Items.StorageUse.Put) machine.PutPriority = level;
        else machine.TakePriority = level;

        RecountPriorities();
        Touch();
    }

    /// <summary>
    /// Sets whether a storage's inventory is available to its owner's shop; serial phases only.
    /// </summary>
    internal void SetShopStock(Machine machine, bool on)
    {
        if (machine.ShopStock == on) return;

        machine.ShopStock = on;
        Touch();
    }

    /// <summary>
    /// Recounts <see cref="AnyStoragePriority"/> from the machines; serial phases only.
    /// </summary>
    internal void RecountPriorities() => AnyStoragePriority = _all.Any(m => m.HasStoragePriority);

    /// <summary>
    /// Adds a machine.
    /// </summary>
    internal void Add(Machine machine)
    {
        machine.ListIndex = _all.Count;
        machine.Registry = this;
        if (machine.ListIndex < _published.Count) _crossings.Add(machine);
        _all.Add(machine);
        _bySite[machine.Site] = machine;
        AddToKinds(machine);
        BumpKindRevisions(machine);
        NoteSetChange();
        AnyStoragePriority |= machine.HasStoragePriority;
        Touch();
    }

    /// <summary>
    /// Puts <paramref name="machine"/> in place of its site's machine, keeping its place in the order (an upgraded building's machine for its new
    /// record).
    /// </summary>
    internal void Replace(Machine machine)
    {
        int at = _bySite.TryGetValue(machine.Site, out var existing) ? existing.ListIndex : -1;
        machine.Registry = this;
        if (at < 0)
        {
            machine.ListIndex = _all.Count;
            _all.Add(machine);
        }
        else
        {
            machine.ListIndex = at;
            _all[at] = machine;
        }
        if (existing is not null) _crossings.Remove(existing);
        if (machine.ListIndex < _published.Count) _crossings.Add(machine);
        _bySite[machine.Site] = machine;
        CollectKinds();
        BumpAllKindRevisions();
        NoteSetChange();
        RecountPriorities();
        Touch();
    }

    /// <summary>
    /// Drops the machine of site <paramref name="site"/>; false when it has none.
    /// </summary>
    internal bool Remove(string site)
    {
        if (!_bySite.Remove(site, out var m)) return false;
        _crossings.Remove(m);
        int at = m.ListIndex;
        m.ListIndex = -1;
        if ((uint)at < (uint)_all.Count && ReferenceEquals(_all[at], m))
        {
            _all.RemoveAt(at);
            for (int i = at; i < _all.Count; i++) _all[i].ListIndex = i;
        }
        else
        {
            _all.Remove(m);
            for (int i = 0; i < _all.Count; i++) _all[i].ListIndex = i;
        }
        CollectKinds();
        BumpKindRevisions(m);
        Removals++;
        NoteSetChange();
        RecountPriorities();
        Touch();
        return true;
    }

    /// <summary>
    /// Drops every machine.
    /// </summary>
    internal void Clear()
    {
        for (int i = 0; i < _all.Count; i++) _all[i].ListIndex = -1;
        _all.Clear();
        _crossings.Clear();
        ClearKinds();
        _bySite.Clear();
        BumpAllKindRevisions();
        Removals++;
        NoteSetChange();
        AnyStoragePriority = false;
        Touch();
    }

    /// <summary>
    /// Bumps the per-kind revisions matching <paramref name="m"/>.
    /// </summary>
    void BumpKindRevisions(Machine m)
    {
        if (m.Data.IsSeat) SeatsRevision++;
        if (m.IsStore) StoresRevision++;
        if (m.Storage is not null) InventoriesRevision++;
        if (CraftStock.CanHoldStock(m)) StockRevision++;
        if (m.IsSupplier) SuppliersRevision++;
        if (m.IsPutTarget) PutTargetsRevision++;
    }

    /// <summary>
    /// Bumps every per-kind revision after a bulk change or replacement.
    /// </summary>
    void BumpAllKindRevisions()
    {
        SeatsRevision++;
        StoresRevision++;
        InventoriesRevision++;
        StockRevision++;
        SuppliersRevision++;
        PutTargetsRevision++;
    }

    /// <summary>
    /// Rebuilds each list by kind in registry order during serial phases.
    /// </summary>
    void CollectKinds()
    {
        ClearKinds();
        foreach (var m in _all) AddToKinds(m);
    }

    /// <summary>
    /// Empties the lists of <see cref="CollectKinds"/>.
    /// </summary>
    void ClearKinds()
    {
        _seats.Clear();
        _stores.Clear();
        _inventories.Clear();
        _counters.Clear();
        _putTargets.Clear();
        _suppliers.Clear();
        _researchBenches.Clear();
        _steppable.Clear();
        _generators.Clear();
        _occupied.Clear();
        _craftStations.Clear();
    }

    /// <summary>
    /// Appends <paramref name="m"/> to each list of <see cref="CollectKinds"/> it belongs to.
    /// </summary>
    void AddToKinds(Machine m)
    {
        if (m.Data.IsSeat) _seats.Add(m);
        if (m.IsStore) _stores.Add(m);
        if (m.Storage is not null) _inventories.Add(m);
        if (m.Data.Function == Meitou.Data.World.TownBuildings.ShopFunction) _counters.Add(m);
        if (m.IsPutTarget) _putTargets.Add(m);
        if (m.IsSupplier) _suppliers.Add(m);
        if (m.Data.IsResearch) _researchBenches.Add(m);
        if (m.Farm is not null || m.Data.IsProducer || (m.Data.IsFurnace && m.Storage is not null)) _steppable.Add(m);
        if (m.Data.IsGenerator) _generators.Add(m);
        if (m.Data.Function is Meitou.Data.World.TownBuildings.CageFunction or Meitou.Data.World.TownBuildings.SkeletonBedFunction) _occupied.Add(m);
        if (m.Craft is not null) _craftStations.Add(m);
    }

    /// <summary>
    /// Adds every machine to the world's state hash.
    /// </summary>
    internal void Hash(ref StateHasher h)
    {
        h.Add(0x4D616368);
        h.Add(_all.Count);
        foreach (var m in _all) m.Hash(ref h);
    }

    /// <summary>
    /// Frozen per-zone machine revisions for incremental spatial replication. Machine edits need no copy until they change a published zone.
    /// </summary>
    internal IReadOnlyDictionary<int, long> PublishedZoneRevisions() => _publishedZoneRevisions ??= new Dictionary<int, long>(_zoneRevisions);

    /// <summary>
    /// Marks <paramref name="zone"/> dirty in <see cref="_zoneRevisions"/>.
    /// </summary>
    void TouchZone(int zone)
    {
        _zoneRevisions[zone] = _zoneRevisions.GetValueOrDefault(zone) + 1;
        _publishedZoneRevisions = null;
    }

    /// <summary>
    /// The machines as the host shows them: each machine's view is made again only when a value it shows changed
    /// (<see cref="MachineViewCache"/>), and the list and <see cref="Version"/> only when a view or the set of machines changed. Only the machines
    /// of <paramref name="shown"/> (sites) get their storage's items, stolen marked for their owner by <paramref name="holders"/> (null: no marks).
    /// A server looks at an idle machine only at one publish in <see cref="ServerViewTurns"/>, and at all of them when a tick is published again (<see cref="World.RepeatedPublish"/>).
    /// </summary>
    internal IReadOnlyList<MachineSnapshot> Published(World world, ItemFactory items, IReadOnlyList<string> shown, StorageHolders? holders = null)
    {
        _viewTurns = world.Settings.Server is null || world.RepeatedPublish ? 1 : ServerViewTurns;
        _viewTurn = (_viewTurn + 1) % _viewTurns;

        // Places shift when a machine comes or goes: the zones of all that moved up are sent again.
        bool samePlaces = _publishedRevision == Revision;
        int before = _published.Count;
        for (int i = _all.Count; i < before; i++) TouchZone(_publishedZones[i]);

        PrepareViews(before, samePlaces);
        MakeViews(world, items, shown, holders, samePlaces);
        CollectChanges(before);
        _publishedRevision = Revision;
        if (_viewChanges.Count == 0 && before == _all.Count) return _published;

        _published = samePlaces ? _published.With(_viewChanges) : BlockList<MachineSnapshot>.Of(_views.AsSpan(0, _all.Count)!, _published);
        Version++;
        return _published;
    }

    /// <summary>
    /// Realign the operator marks and release references beyond the new end only when the machine list changes.
    /// </summary>
    void PrepareViews(int before, bool samePlaces)
    {
        if (samePlaces) return;

        int count = _all.Count;
        if (_views.Length < count)
        {
            int room = Math.Max(count, _views.Length * 2);
            Array.Resize(ref _views, room);
            Array.Resize(ref _viewChanged, room);
            Array.Resize(ref _operatorViews, room);
            Array.Resize(ref _publishedZones, room);
        }

        if (count < before) Array.Clear(_views, count, before - count);
        for (int i = 0; i < count; i++) _operatorViews[i] = _all[i].WorkedRecently;
    }

    /// <summary>
    /// Refresh the due views and mark changes. Stolen marks and mod text sources require the full list in order on the calling thread.
    /// Otherwise each worker reads the world and updates only its machines' caches.
    /// </summary>
    void MakeViews(World world, ItemFactory items, IReadOnlyList<string> shown, StorageHolders? holders, bool samePlaces)
    {
        int count = _all.Count;
        if (shown.Count > 0 || ShownText.Any)
        {
            for (int i = 0; i < count; i++) TakeView(i, _all[i].View.ViewOf(world, _all[i], items, shown.Contains(_all[i].Site), holders));
            return;
        }

        world.ParallelFor((count + ViewBlock - 1) / ViewBlock, parallelFrom: 2, job =>
        {
            int start = job * ViewBlock;
            int end = Math.Min((job + 1) * ViewBlock, count);
            if (samePlaces && _viewTurns == ServerViewTurns)
            {
                MakeServerViews(world, items, start, end);
                return;
            }

            for (int i = start; i < end; i++)
            {
                var m = _all[i];
                TakeView(i, LooksAgain(m, i) ? m.View.ViewOf(world, m, items, shown: false) : m.View.Last!);
            }
        });
    }

    /// <summary>
    /// With fixed places every machine already has a view. Visit just this turn and the worked machines due outside it, once each.
    /// </summary>
    void MakeServerViews(World world, ItemFactory items, int start, int end)
    {
        for (int i = start + _viewTurn; i < end; i += ServerViewTurns) Refresh(i);

        var worked = _operatorViews.AsSpan(0, end);
        for (int i = NextMark(worked, start - 1); i >= 0; i = NextMark(worked, i))
            if (i % ServerViewTurns != _viewTurn) Refresh(i);

        void Refresh(int i)
        {
            var m = _all[i];
            TakeView(i, m.View.ViewOf(world, m, items, shown: false));
        }
    }

    /// <summary>
    /// Puts <paramref name="view"/> in place <paramref name="i"/> of <see cref="_views"/> and marks whether it is another one than the last publish's
    /// or, on the machine's turn, its zone is. Writes that place alone.
    /// </summary>
    void TakeView(int i, MachineSnapshot view)
    {
        _viewChanged[i] = !ReferenceEquals(view, _views[i]);
        _views[i] = view;
    }

    /// <summary>
    /// Lists the marked views in <see cref="_viewChanges"/> and marks their zones dirty; <paramref name="before"/> machines were published last.
    /// </summary>
    void CollectChanges(int before)
    {
        foreach (var machine in _crossings)
        {
            int i = machine.ListIndex;
            if ((uint)i >= (uint)_all.Count || _all[i] != machine) continue;
            if (ZoneOf(machine) != _publishedZones[i]) _viewChanged[i] = true;
        }

        _crossings.Clear();
        _viewChanges.Clear();
        var marked = _viewChanged.AsSpan(0, _all.Count);
        for (int i = NextMark(marked, -1); i >= 0; i = NextMark(marked, i))
        {
            marked[i] = false;
            _viewChanges.Add((i, _views[i]!));

            int zone = ZoneOf(_all[i]);
            TouchZone(zone);
            if (i < before && _publishedZones[i] != zone) TouchZone(_publishedZones[i]);

            _publishedZones[i] = zone;
        }
    }

    /// <summary>
    /// The first marked place strictly after <paramref name="from"/>, or -1 at the end of the range.
    /// </summary>
    static int NextMark(ReadOnlySpan<bool> marks, int from) => marks[(from + 1)..].IndexOf(true) is >= 0 and var next ? from + 1 + next : -1;

    /// <summary>
    /// The key of the zone <paramref name="m"/> stands in.
    /// </summary>
    internal static int ZoneOf(Machine m) => Replication.ZoneKeys.KeyAt(m.Position.X, m.Position.Z);

    /// <summary>
    /// Whether this publish looks at whether machine <paramref name="m"/>, number <paramref name="index"/>, changed: on its turn, while somebody works
    /// it, and before its first view. The others keep their last view meanwhile (a machine whose window is open has a view of its own,
    /// <see cref="World.ShownMachines"/>).
    /// </summary>
    bool LooksAgain(Machine m, int index) =>
        index % _viewTurns == _viewTurn || m.WorkedRecently || m.View.Last is null;
}
