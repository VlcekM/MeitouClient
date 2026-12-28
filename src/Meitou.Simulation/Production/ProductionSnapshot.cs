using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Production;

/// <summary>
/// A recipe slot as the host shows it: the item, how many are held of how many, the level (input) or progress (output) 0..1, the section's size in
/// cells, whether it is a bench section the bound craft takes nothing from (<see cref="InputSlot.Idle"/>) and the item's footprint (0: the section's).
/// </summary>
public readonly record struct MachineSlotView(string Item, string Name, int Count, int Capacity, float Fill, int Width = 1, int Height = 1,
    bool Idle = false, int ItemWidth = 0, int ItemHeight = 0)
{
    /// <summary>
    /// The held stack as the item it comes out as (null while empty): what its cell's item tooltip lists, as an inventory item's.
    /// </summary>
    public InventoryItemView? Held { get; init; }
    /// <summary>
    /// A bench section's first leftover stack (<see cref="InputSlot.Strays"/>), shown in the section in place of its ingredient; null with none.
    /// </summary>
    public MachineStrayView? Stray { get; init; }
}

/// <summary>
/// A leftover stack in a bench section as the host shows it: its item, name, count and footprint, and the item a take hands out.
/// </summary>
public readonly record struct MachineStrayView(string Item, string Name, int Count, int ItemWidth, int ItemHeight, InventoryItemView? Held);

/// <summary>
/// A farm as the host shows it (docs/simulation.md "Production"); <c>HarvestProgress</c> is the plant being harvested, 0..1 (the building window's
/// output bar).
/// </summary>
public readonly record struct FarmView(float Growth, float Death, int Harvested, int Plants, FarmStatus Status, float Fertility, float CropMatch,
    float HarvestProgress)
{
    /// <summary>
    /// Each plant's growth (a copy; -10 harvested): what its crop mesh is drawn at.
    /// </summary>
    public IReadOnlyList<float> PlantGrowth { get; init; } = [];
    /// <summary>
    /// The crop's immutable data, for the farm panel's growth time and death threshold.
    /// </summary>
    public FarmData? Data { get; init; }
    /// <summary>
    /// The lowest growth at planting: the Growing bar measures progress from this value to 1.
    /// </summary>
    public float Start { get; init; }
    /// <summary>
    /// The operators' average effective Farming level divided by 100; 1 with no operators (the original panel's default).
    /// </summary>
    public float FarmerSkill { get; init; } = 1;
    /// <summary>
    /// The first water input's level is nonzero: a dry ripe crop keeps its harvest time text but has no time bar.
    /// </summary>
    public bool Watered { get; init; } = true;
}

/// <summary>
/// The power of the level building the HUD shows when it draws power (docs/game/ui-screens.md "Selected building"): what it asks of its town's frame
/// now (0 for a light outdoors by day) and what the frame grants it. Display only.
/// </summary>
public readonly record struct LevelPowerView(string Instance, float Demand, float Granted);

/// <summary>
/// The resource richness of the building the HUD shows (docs/game/ui-screens.md "Selected building"): a mine's or rock's <c>world resource mining</c>
/// and its yield, for the stats panel's first line. Display only.
/// </summary>
public readonly record struct RichnessView(string Instance, int Resource, float Yield)
{
    /// <summary>
    /// A rock nobody has mined yet: its efficiency lines (a mined rock's and a mine's are its machine's, <see cref="MachineSnapshot.Efficiency"/>).
    /// </summary>
    public EfficiencyView? Efficiency { get; init; }
    /// <summary>
    /// A rock's owner faction: -1 (the original's <c>nofac</c>) until a player character has worked it, then the player's faction; -1 for a player's
    /// mine.
    /// </summary>
    public int Owner { get; init; } = -1;
    /// <summary>
    /// The player town a worked rock joined; null for none.
    /// </summary>
    public string? TownName { get; init; }
}

/// <summary>
/// The inputs of a building's Workers and Efficiency lines (slots 155 / 154, docs/game/ui-screens.md "Selected building", Production building): its
/// operators over the raw <c>max operators</c>, health (progress / target), the power factor (granted / demand, 1 without demand), whether it draws
/// power, and the rate (<c>output rate</c> x the research production multiplier) and the yield (1 without a resource).
/// </summary>
public readonly record struct EfficiencyView(int Operators, int MaxOperators, float Health, float Power, bool Consumer, float Rate, float Yield)
{
    /// <summary>
    /// A farm out of water (production state 0): its Efficiency is x <see cref="Drought"/>, its <c>drought multiplier</c>, with a <c>No Water:</c>
    /// row.
    /// </summary>
    public bool Starved { get; init; }
    /// <summary>
    /// The farm's <c>drought multiplier</c>, the Efficiency's factor while <see cref="Starved"/>.
    /// </summary>
    public float Drought { get; init; } = 1;
    /// <summary>
    /// A rain collector's <c>Rain strength:</c> (its slot 156 <c>FUN_14030b460</c>): the <c>wetness</c> of its region's weather, 0 under acid rain or
    /// indoors; null for other classes.
    /// </summary>
    public float? Rain { get; init; }
    /// <summary>
    /// Slot 164: false for a light building outdoors by day, which works at 0 (<see cref="Machine.Active"/>).
    /// </summary>
    public bool Active { get; init; } = true;
}

/// <summary>
/// Which Workers and Efficiency lines a building's stats panels draw (each class's slot 40, docs/game/ui-screens.md "Selected building", Production
/// building): Workers, Efficiency and Max efficiency in Stats 1; a farm its own Workers and, hydroponic only, one Efficiency line; a bed (BF_BED)
/// <c>Healing bonus</c> instead; a training dummy (BF_TRAINING) Workers and <c>Max Skill Level</c>; a turret Efficiency in Stats 1 and Workers and
/// Efficiency in Stats 2; a furnace (its slot 40 hands every section but its own 0xf to the production one) the Production lines.
/// </summary>
public enum MachinePanel : byte
{
    /// <summary>
    /// The Production lines (a production building or a furnace).
    /// </summary>
    Production,
    /// <summary>
    /// A farm's Workers and, hydroponic only, one Efficiency line.
    /// </summary>
    Farm,
    /// <summary>
    /// A bed's <c>Healing bonus</c>.
    /// </summary>
    Bed,
    /// <summary>
    /// A training dummy's Workers and <c>Max Skill Level</c>.
    /// </summary>
    Training,
    /// <summary>
    /// A turret's Efficiency in Stats 1 and Workers and Efficiency in Stats 2.
    /// </summary>
    Turret
}

/// <summary>
/// A crafting bench as the host shows it, including completed and paused bills and the finished items waiting in its output.
/// </summary>
public sealed record CraftView(IReadOnlyList<(string Key, string Name, float Progress, float Hours)> Queue, bool Repeat,
    IReadOnlyList<InventoryItemView> Done)
{
    /// <summary>
    /// The queue's structural revision, captured when a drag starts so completing and repeating an identical recipe invalidates the drop.
    /// </summary>
    public long QueueRevision { get; init; }

    /// <summary>
    /// Remaining quantities indexed by queue position. Null entries are legacy crafts.
    /// </summary>
    public IReadOnlyList<CraftBill?> Bills { get; init; } = [];

    /// <summary>
    /// Quantities of each item stored in this bench's settlement.
    /// </summary>
    public IReadOnlyDictionary<string, int> BaseStock { get; init; } = new Dictionary<string, int>();

    /// <summary>
    /// Quantities of graded gear stored in this bench's settlement, keyed by <see cref="CraftStock.GradeKey"/>.
    /// </summary>
    public IReadOnlyDictionary<string, int> GradedStock { get; init; } = new Dictionary<string, int>();

    /// <summary>
    /// The bill at the queue index, if this row represents a bill.
    /// </summary>
    public CraftBill? BillAt(int index) => (uint)index < (uint)Bills.Count ? Bills[index] : null;

    /// <summary>
    /// The row the bench works on, mirroring <see cref="CraftState.NextCraft"/>. Legacy crafts always run. Returns -1 when the bench is idle.
    /// </summary>
    internal int ActiveIndex()
    {
        for (int i = 0; i < Queue.Count; i++)
        {
            if (BillAt(i)?.Active != false) return i;
        }

        return -1;
    }

    /// <summary>
    /// Finds a persistent bill after a queue change, or returns -1 if it is gone.
    /// </summary>
    internal int BillIndex(Guid id)
    {
        for (int i = 0; i < Bills.Count; i++)
        {
            if (Bills[i]?.Id == id) return i;
        }

        return -1;
    }

    /// <summary>
    /// The output section's width in cells (<c>CraftBench.OutputWidth</c>).
    /// </summary>
    public int OutputWidth { get; init; } = 1;
    /// <summary>
    /// The output section's height in cells (<c>CraftBench.OutputHeight</c>).
    /// </summary>
    public int OutputHeight { get; init; } = 1;
    /// <summary>
    /// The footprint width in cells of the active craft's item (1 when idle).
    /// </summary>
    public int FrontWidth { get; init; } = 1;
    /// <summary>
    /// The footprint height in cells of the active craft's item (1 when idle).
    /// </summary>
    public int FrontHeight { get; init; } = 1;
    /// <summary>
    /// The name of the active craft's item, a weapon's without its model (<c>CraftRecipe.ItemName</c>). Null when idle.
    /// </summary>
    public string? FrontName { get; init; }
}

/// <summary>
/// A station of the overview's Craft tab (<see cref="ProductionSystem.CraftStationsView"/>): its machine's site and the name it shows.
/// </summary>
public readonly record struct CraftStationView(string Site, string Name)
{
    /// <summary>
    /// The <see cref="Construction.PlayerTown.Number"/> of the player town its building belongs to (<see cref="OutpostSnapshot.Number"/>); 0 for none.
    /// </summary>
    public int Town { get; init; }
}

/// <summary>
/// Something a bench can craft, with its hours and inputs per item, and whether research and the bench level allow it now.
/// </summary>
public sealed record CraftOptionView(string Key, string Name, CraftKind Kind, int Level, float Hours,
    IReadOnlyList<(string Name, float PerItem)> Inputs, bool Unlocked)
{
    /// <summary>
    /// Item record ids matching <see cref="Inputs"/> in order.
    /// </summary>
    public IReadOnlyList<string> IngredientRecords { get; init; } = [];

    /// <summary>
    /// Research entries that unlock the item, as (name, tech level).
    /// </summary>
    public IReadOnlyList<(string Name, int Level)> ItemResearch { get; init; } = [];

    /// <summary>
    /// Research entries that unlock the weapon model, as (name, tech level).
    /// </summary>
    public IReadOnlyList<(string Name, int Level)> ModelResearch { get; init; } = [];

    /// <summary>
    /// Mod name that defined the item, or null for base game content.
    /// </summary>
    public string? AddedBy { get; init; }

    /// <summary>
    /// The item a hovered ITEMS row describes (<c>FUN_1402b79b0</c>, <b>Verified</b>, decompile): made by the item factory as the craft would make
    /// it, armour at the quality of level 40 (Standard), a weapon of the option's model; null when the record is missing.
    /// </summary>
    public InventoryItemView? Product { get; init; }

    /// <summary>
    /// The row's <c>-Materials Cost:</c> (armour: <c>total coverage</c> x 0.01) or <c>-Materials Costs:</c> (a weapon's <c>material cost</c>);
    /// -1 for the other kinds.
    /// </summary>
    public float MaterialCost { get; init; } = -1;

    /// <summary>
    /// An armour row's <c>-Fabrics Cost:</c>: <see cref="MaterialCost"/> x the record's <c>fabrics amount</c>; -1 for the other kinds.
    /// </summary>
    public float FabricsCost { get; init; } = -1;

    /// <summary>
    /// Whether the ITEMS list shows the row. The item must be researched and a weapon's model must be one the bench lists
    /// (<c>FUN_1402bbd20</c>, see <c>ProductionSystem.ListedModels</c>). A hidden option still supplies its queued craft's description.
    /// </summary>
    public bool Listed { get; init; } = true;
}

/// <summary>
/// What a bench's current smith would make of one queued craft (<c>FUN_1402bcf60</c>): <paramref name="Quality"/> the armour or crossbow quality (5
/// to 95; -1 for the other kinds); for a weapon <paramref name="Model"/> the predicted model's name (null for the other kinds),
/// <paramref name="ModelChanged"/> when it differs from the queued one and <paramref name="MaterialCost"/> the weapon's <c>material cost</c>;
/// <paramref name="Critical"/> the shown critical chance in percent (-1: no row).
/// </summary>
public readonly record struct CraftPrediction(int Quality, string? Model, bool ModelChanged, int MaterialCost, int Critical)
{
    /// <summary>
    /// Predicted weapon model record id, when crafting a weapon.
    /// </summary>
    public string? ModelId { get; init; }

    /// <summary>
    /// Predicted weapon model level, when crafting a weapon.
    /// </summary>
    public int ModelLevel { get; init; }
}

/// <summary>
/// A crafting bench's current smith (<see cref="Machine.Smith"/>): his name, his effective level of the bench's stat, the stat multiplier's penalty
/// in percent (0: none) and the prediction per queued craft.
/// </summary>
public sealed record CraftSmithView(string Name, int Skill, int Penalty, IReadOnlyList<CraftPrediction> Entries)
{
    /// <summary>
    /// The bench's stat (<see cref="MachineData.Stat"/>), which picks the critical chance's threshold (<see cref="CraftBench.CriticalChance"/>).
    /// </summary>
    public int Stat { get; init; }
}

/// <summary>
/// What a <see cref="PowerView"/> shows: a consumer's demand and grant, a generator's output and load, a battery's flow and store
/// (docs/game/buildings-production.md "Power").
/// </summary>
public enum PowerKind : byte
{
    /// <summary>
    /// A consumer: its demand and grant.
    /// </summary>
    Consumer,
    /// <summary>
    /// A generator: its output and load.
    /// </summary>
    Generator,
    /// <summary>
    /// A battery: its flow and store.
    /// </summary>
    Battery
}

/// <summary>
/// A machine's power as the host shows it: its kind, a consumer's demand and grant, a generator's load, a battery's charge and store, whether it has
/// fuel, and its <c>power on</c> and <c>gets battery</c> switches.
/// </summary>
public readonly record struct PowerView(PowerKind Kind, float Demand, float Granted, float Usage, float Charge, float Store, bool Fueled,
    bool PowerOn = true, bool GetsBattery = true)
{
    /// <summary>
    /// A battery's town grid: whether it has one and whether its batteries charged or drained this tick (<see cref="Machine.GridCharging"/>).
    /// </summary>
    public bool OnGrid { get; init; }
    /// <summary>
    /// <see cref="Machine.NoTown"/>: its building belongs to no town, so it is on no power frame.
    /// </summary>
    public bool NoTown { get; init; }
    /// <summary>
    /// Whether the battery's town grid charged its batteries this tick (see <see cref="OnGrid"/>).
    /// </summary>
    public bool GridCharging { get; init; }
    /// <summary>
    /// Whether the battery's town grid drained its batteries this tick (see <see cref="OnGrid"/>).
    /// </summary>
    public bool GridDraining { get; init; }
    /// <summary>
    /// A generator's or battery's rated output (<see cref="Machine.Rated"/>), the divisor of its panel's power bars.
    /// </summary>
    public float Rated { get; init; }
    /// <summary>
    /// A generator's output now (<see cref="Machine.OutputNow"/>), its panel's <c>Power Output</c>.
    /// </summary>
    public float Output { get; init; }
}

/// <summary>
/// What the host tells a machine's sound emitter (docs/audio.md "Point emitters"): the efficiency and whether it is powered, as the exe's
/// <c>FUN_140258c20</c> takes them.
/// </summary>
public readonly record struct MachineSound(float Efficiency, bool Powered);

/// <summary>
/// A wind generator as its panel shows it (docs/game/buildings-production.md "Wind generators"): its blades' wind share, the wind speed at the
/// site (units/s), the blades' operating range (null without a ROTATION_WIND_SPEED part), its rated output (data + research) and whether it is
/// switched on.
/// </summary>
public readonly record struct WindView(float Share, float Speed, (float Min, float Max)? Range, float Rated, bool PowerOn);

/// <summary>
/// An item furnace's panel (<c>FurnaceBuilding::getGUIData</c> section 0xf): whether it burns (<see cref="Machine.Burning"/>) and its grid's metal
/// (<c>Total Metals:</c>).
/// </summary>
public readonly record struct FurnaceView(bool Burning, float Metal);

/// <summary>
/// A machine of a complete player building after a tick (docs/simulation.md "Production"); <see cref="Site"/> is the building's instance id.
/// <see cref="Storage"/>'s items are published only for a machine the host shows (<see cref="PlayerState.ShownMachines"/>, docs/simulation.md
/// "Snapshots"); every other machine's is null and <see cref="StorageSize"/> and <see cref="StorageEmpty"/> stand in.
/// </summary>
public sealed record MachineSnapshot(string Site, string Record, IReadOnlyList<MachineSlotView> Inputs, MachineSlotView? Output,
    InventoryView? Storage, FarmView? Farm, byte Status, int Operators, int MaxOperators)
{
    /// <summary>
    /// Its storage grid's width and height in cells, published for every machine (null: no storage); <see cref="Storage"/>'s when that is set.
    /// </summary>
    public (int Width, int Height)? StorageSize { get => Storage is { } s ? (s.Width, s.Height) : field; init; }
    /// <summary>
    /// It has a storage grid (<see cref="StorageSize"/> set), shown or not.
    /// </summary>
    public bool HasStorage => StorageSize is not null;
    /// <summary>
    /// It has a storage grid holding no item, published for every machine; <see cref="Storage"/>'s when that is set.
    /// </summary>
    public bool StorageEmpty { get => Storage is { } s ? s.Items.Count == 0 : field; init; }
    /// <summary>
    /// A container of a building's interior, open (<see cref="PlayerState.OpenContainer"/>): <see cref="Site"/> is its fixture id; no research,
    /// recipe or power.
    /// </summary>
    public bool IsContainer { get; init; }
    /// <summary>
    /// The research bench's tech level (0 for other machines).
    /// </summary>
    public int TechLevel { get; init; }
    /// <summary>
    /// Characters can work it (a well, farm or research bench).
    /// </summary>
    public bool Operable { get; init; }
    /// <summary>
    /// An automatic machine: works unattended; its menu order is Auto-Haul (152) instead of Use.
    /// </summary>
    public bool IsAutomatic { get; init; }
    /// <summary>
    /// <see cref="Machine.HasEmptyInputs"/>: with status 0 the panel reads Out of resource.
    /// </summary>
    public bool InputsEmpty { get; init; }
    /// <summary>
    /// A storage (function 2 or 13 with an inventory).
    /// </summary>
    public bool IsStorage { get; init; }
    /// <summary>
    /// A function 2 storage, the one an Auto-Haul order can name (<see cref="MachineData.IsStorageBuilding"/>).
    /// </summary>
    public bool IsStorageBuilding { get; init; }
    /// <summary>
    /// A building of the original's StorageBuilding cast, which Shift on Inventory gives a "Hauling to" job: a function 2 storage or a production
    /// building (<see cref="MachineData.IsProductionBuilding"/>).
    /// </summary>
    public bool IsProductionBuilding { get; init; }
    /// <summary>
    /// A storage's put priority, set on its panel (<see cref="Machine.PutPriority"/>).
    /// </summary>
    public Items.StoragePriority PutPriority { get; init; }
    /// <summary>
    /// A storage's take priority, set on its panel (<see cref="Machine.TakePriority"/>).
    /// </summary>
    public Items.StoragePriority TakePriority { get; init; }
    /// <summary>
    /// Whether this storage's inventory is available to its owner's shop (<see cref="Machine.ShopStock"/>).
    /// </summary>
    public bool ShopStock { get; init; }
    /// <summary>
    /// Its BUILDING_FUNCTIONALITY <c>function</c> (-1: none; 12 a turret, 14 a furnace).
    /// </summary>
    public int Function { get; init; } = -1;
    /// <summary>
    /// A limited storage's heading in its window (<see cref="MachineData.StorageWindow"/>), else null.
    /// </summary>
    public string? StorageLimitName { get; init; }
    /// <summary>
    /// The <c>Max Capacity</c> of a storage limited to one item (<see cref="MachineData.StorageWindow"/>); 0 for every other.
    /// </summary>
    public int StorageCapacity { get; init; }
    /// <summary>
    /// The crafting bench state (null for other machines).
    /// </summary>
    public CraftView? Craft { get; init; }
    /// <summary>
    /// Its power (null for a building outside the grid).
    /// </summary>
    public PowerView? Power { get; init; }
    /// <summary>
    /// What its sound emitter is told each frame (docs/audio.md "Point emitters").
    /// </summary>
    public MachineSound Sound { get; init; }
    /// <summary>
    /// What its ROTATION_OUTPUT parts turn by (<see cref="Machine.Rotation"/>).
    /// </summary>
    public float Rotation { get; init; }
    /// <summary>
    /// A wind generator's wind (null for other machines).
    /// </summary>
    public WindView? Wind { get; init; }
    /// <summary>
    /// Its Workers and Efficiency lines' inputs (slots 155 / 154); which of them its panels draw is <see cref="Panel"/>.
    /// </summary>
    public EfficiencyView? Efficiency { get; init; }
    /// <summary>
    /// Which Workers and Efficiency lines its class draws.
    /// </summary>
    public MachinePanel Panel { get; init; }
    /// <summary>
    /// The exe's output value <c>+0x1a4</c> (<see cref="MachineData.OutputValue"/>): a training dummy's skill cap. Beds show their effective healing bonus.
    /// </summary>
    public float OutputValue { get; init; }
    /// <summary>
    /// The research multiplier of its building (<c>FUN_14082ec70</c>; the player's buildings only): <see cref="OutputValue"/> x this is Building slot
    /// 120, a turret's "Default damage".
    /// </summary>
    public float Research { get; init; } = 1;
    /// <summary>
    /// <see cref="Machine.Broken"/> (UseableStuff <c>+0x3b6</c>): the header reads Broken and a finished one offers Repair
    /// (docs/game/buildings-production.md "Broken machines").
    /// </summary>
    public bool Broken { get; init; }
    /// <summary>
    /// A hydroponic farm (its FARM_DATA's <c>fertility effect</c> is 0, the exe's FarmBuilding <c>+0x558</c>): the only farms with an Efficiency
    /// line.
    /// </summary>
    public bool Hydroponic { get; init; }
    /// <summary>
    /// An item furnace's state (null for other machines).
    /// </summary>
    public FurnaceView? Furnace { get; init; }

    /// <summary>
    /// The panel of a machine's class: farms; BF_BED 6; BF_TRAINING 7; BF_TURRET 12; every other class (furnaces too) Production.
    /// </summary>
    static MachinePanel PanelOf(MachineData d) => d.Farm is not null ? MachinePanel.Farm : d.Function switch
    {
        6 => MachinePanel.Bed,
        MachineData.TrainingFunction => MachinePanel.Training,
        12 => MachinePanel.Turret,
        _ => MachinePanel.Production,
    };

    /// <summary>
    /// An input section's view: a bench whose sections start empty has them all <see cref="CraftBench.InputWidth"/> x
    /// <see cref="CraftBench.InputHeight"/>, any other section is its item's footprint.
    /// </summary>
    static MachineSlotView InputView(Machine m, InputSlot i, ItemFactory items)
    {
        var info = items.Info(i.Item);
        int itemWidth = info?.Width ?? 1, itemHeight = info?.Height ?? 1;
        var (width, height) = m.Data.Craft is { PresetInputs: false } bench ? (bench.InputWidth, bench.InputHeight) : (itemWidth, itemHeight);

        return new MachineSlotView(i.Item, info?.Name ?? i.Item, i.Count, i.Recipe.Capacity, Math.Clamp(i.Level, 0, 1), width, height, i.Idle,
            itemWidth, itemHeight) { Held = HeldView(i.Item, i.Count, items), Stray = StrayView(i, items) };
    }

    /// <summary>
    /// A section's first leftover stack; null with none.
    /// </summary>
    static MachineStrayView? StrayView(InputSlot i, ItemFactory items)
    {
        if (i.Strays.Count == 0) return null;

        var stray = i.Strays[0];
        var info = items.Info(stray.Item);

        return new MachineStrayView(stray.Item, info?.Name ?? stray.Item, stray.Count, info?.Width ?? 1, info?.Height ?? 1,
            HeldView(stray.Item, stray.Count, items));
    }

    /// <summary>
    /// The output section's view, its item's footprint.
    /// </summary>
    static MachineSlotView OutputView(OutputSlot o, ItemFactory items)
    {
        var info = items.Info(o.Recipe.Item);

        return new MachineSlotView(o.Recipe.Item, info?.Name ?? o.Recipe.Item, o.Count, o.Recipe.Capacity, Math.Clamp(o.Progress, 0, 1),
            info?.Width ?? 1, info?.Height ?? 1) { Held = HeldView(o.Recipe.Item, o.Count, items) };
    }

    /// <summary>
    /// A slot's stack made as the item a take or a drop hands out (<see cref="ItemFactory.Create"/>); null while empty.
    /// </summary>
    static InventoryItemView? HeldView(string record, int count, ItemFactory items) =>
        count > 0 && items.Create(record, count) is { } item ? InventoryItemView.Of(0, item) : null;

    /// <summary>
    /// A storage grid's view with its items, each in section "main", stolen marked for the owner of <paramref name="site"/> by
    /// <paramref name="holders"/> (null: no marks).
    /// </summary>
    static InventoryView StorageView(Inventory grid, string site, StorageHolders? holders)
    {
        int holder = holders?.HolderOf(site) ?? -1;
        return new(grid.Width, grid.Height, 0, 0, Array.AsReadOnly(grid.Items.Select(StorageItem).ToArray()));

        InventoryItemView StorageItem(ItemInstance item, int index)
        {
            var view = InventoryItemView.Of(index, item) with { Section = "main" };
            return holders is null ? view : holders.Marked(view, item, holder);
        }
    }

    /// <summary>
    /// Retains the immutable plant array across changes to other farm fields. Compare bits to preserve the published floats exactly.
    /// </summary>
    static IReadOnlyList<float> PlantGrowthOf(float[] plants, FarmView? previous)
    {
        if (previous?.PlantGrowth is not { } held || held.Count != plants.Length) return [.. plants];

        for (int i = 0; i < plants.Length; i++)
        {
            if (BitConverter.SingleToInt32Bits(held[i]) != BitConverter.SingleToInt32Bits(plants[i])) return [.. plants];
        }

        return held;
    }

    /// <summary>
    /// The host's view of a machine: its slots with their items, its storage, farm, crafting, power and efficiency. Every machine state read here
    /// (or in the helpers it calls) is also recorded by <see cref="MachineViewCache"/>, which reuses the view while none changed; keep them in step.
    /// </summary>
    /// <param name="m">The machine.</param>
    /// <param name="items">The item data its slots and grid are named from.</param>
    /// <param name="storageItems">Whether <see cref="Storage"/> is made with its items (a machine the host shows); else only
    /// <see cref="StorageSize"/> and <see cref="StorageEmpty"/> are.</param>
    /// <param name="holders">What marks the storage's items stolen for its owner (null: no marks).</param>
    /// <param name="panelOutput">The effective output for a bed with a sleeping fixture.</param>
    /// <param name="previousFarm">The last published farm on this machine, for sharing unchanged plant growth.</param>
    internal static MachineSnapshot Of(Machine m, ItemFactory items, bool storageItems = true, StorageHolders? holders = null,
        float? panelOutput = null, FarmView? previousFarm = null)
    {
        string Name(string record) => items.Info(record) is { } info ? ShownText.Record(record, info.Name) : record;
        var (heading, capacity) = MachineData.StorageWindow(m.Data.Id, m.Data.StorageLimit, m.Data.ContentName, m.Data.StackBonusMult, Name);
        MachineSlotView[] inputs;
        if (m.Inputs.Length == 0) inputs = [];
        else
        {
            inputs = new MachineSlotView[m.Inputs.Length];
            for (int k = 0; k < m.Inputs.Length; k++) inputs[k] = InputView(m, m.Inputs[k], items);
        }
        MachineSlotView? output = m.Output is { } o ? OutputView(o, items) : null;
        InventoryView? storage = storageItems && m.Storage is { } s ? StorageView(s, m.Site, holders) : null;
        FarmView? farm = m.Farm is { } f && m.Data.Farm is { } fd
            ? new FarmView(f.Growth, f.Death, f.Harvested, f.Plants.Length, f.Status, m.Yield, m.CropMatch,
                Math.Clamp(f.HarvestProgress, 0, 1))
            {
                PlantGrowth = PlantGrowthOf(f.Plants, previousFarm),
                Data = fd,
                Start = f.Start,
                FarmerSkill = m.Operators > 0 ? m.FarmerSkillTotal / m.Operators : 1,
                Watered = m.Inputs.Length == 0 || m.Inputs[0].Level != 0,
            }
            : null;

        // The classes that update their emitter every frame tell it the efficiency and the power; the others powered it once, when built, with no
        // operators (efficiency 0).
        var sound = m.Data.PowersEmitterEachFrame ? new MachineSound(m.Efficiency, m.HasPower && m.Efficiency > 0) : new MachineSound(0, true);
        return new MachineSnapshot(m.Site, m.Data.Id, inputs, output, storage, farm, m.Status, m.Operators, m.Data.MaxOperators)
        {
            Sound = sound,
            Rotation = m.Rotation,
            Wind = m.Data.IsWind ? new WindView(m.Wind, m.WindSpeed, m.WindRotor, m.WindRated, m.PowerOn) : null,
            TechLevel = m.Data.IsResearch ? m.Data.TechLevel : 0,
            Operable = m.Data.Operable,
            IsAutomatic = m.Data.IsAutomatic,
            InputsEmpty = m.HasEmptyInputs,
            IsStorage = m.Data.IsStorage,
            IsStorageBuilding = m.Data.IsStorageBuilding,
            IsProductionBuilding = m.Data.IsProductionBuilding,
            PutPriority = m.PutPriority,
            TakePriority = m.TakePriority,
            ShopStock = m.ShopStock,
            Function = m.Data.Function,
            StorageLimitName = heading,
            StorageCapacity = capacity,
            StorageSize = m.Storage is { } grid ? (grid.Width, grid.Height) : null,
            StorageEmpty = m.Storage is { Items.Count: 0 },
            Craft = Crafting(m, items),
            Power = PowerOf(m),
            Panel = PanelOf(m.Data),
            OutputValue = panelOutput ?? m.Data.OutputValue,
            Research = m.ProductionMult,
            Broken = m.Broken,
            Hydroponic = m.Data.Farm is { Indoor: true },
            Furnace = m.Data.IsFurnace ? new FurnaceView(m.Burning, m.Metal) : null,
            Efficiency = new(m.Operators, m.Data.PowerOperators, m.Health, m.PowerShare, m.Data.IsConsumer,
                m.Data.OutputRate * m.ProductionMult, m.Yield)
            {
                Starved = m.Farm is { Status: FarmStatus.NoWater },
                Drought = m.Data.Farm?.DroughtMultiplier ?? 1,
                Rain = m.Data.Function == MachineData.RainCollectorFunction ? m.Rain : null,
                Active = m.Active,
            }
        };
    }

    /// <summary>
    /// The power panel of a consumer, generator or battery; null for any other machine.
    /// </summary>
    static PowerView? PowerOf(Machine m) => m.Data.IsConsumer || m.Data.IsGenerator || m.Data.IsBattery
        ? new PowerView(m.Data.IsBattery ? PowerKind.Battery : m.Data.IsGenerator ? PowerKind.Generator : PowerKind.Consumer, m.Demand, m.Granted,
            m.Usage, m.Charge, m.Store, m.Inputs.Length == 0 || Array.Exists(m.Inputs, i => i.Level > 0 || i.Count > 0), m.PowerOn, m.GetsBattery)
        {
            OnGrid = m.OnGrid,
            GridCharging = m.GridCharging,
            GridDraining = m.GridDraining,
            NoTown = m.NoTown,
            Rated = m.Rated,
            Output = m.OutputNow
        }
        : null;

    /// <summary>
    /// The crafting bench's view: its queue with each craft's progress, the repeat flag and the finished items; null when it is not a bench.
    /// </summary>
    static CraftView? Crafting(Machine m, ItemFactory items) => m.Craft is { } c
        ? new CraftView([.. c.Queue.Select(j => (j.Option.Key, j.Recipe.ShownName(items.Db), Math.Clamp(j.Progress, 0, 1), j.Recipe.Hours))],
            c.Repeat, [.. c.Done.Select((item, index) => InventoryItemView.Of(index, item) with { Section = "out", X = 0, Y = 0 })])
        {
            QueueRevision = c.QueueRevision,
            Bills = [.. c.Queue.Select(job => job.Bill)],
            BaseStock = c.BillStock,
            GradedStock = c.GradedBillStock,
            OutputWidth = m.Data.Craft?.OutputWidth ?? 1,
            OutputHeight = m.Data.Craft?.OutputHeight ?? 1,
            FrontWidth = c.NextCraft is { } front ? items.Info(front.Option.Item)?.Width ?? 1 : 1,
            FrontHeight = c.NextCraft is { } first ? items.Info(first.Option.Item)?.Height ?? 1 : 1,
            FrontName = c.NextCraft is { } made ? made.Recipe.ItemName(items.Db) : null,
        }
        : null;
}

/// <summary>
/// A research the player may queue, with its cost and whether the benches can pay it and the bench level allows it.
/// </summary>
public readonly record struct ResearchOption(string Id, string Name, string Category, int Level, float Hours, bool Affordable, bool BenchTooLow,
    float Progress)
{
    /// <summary>
    /// The research's description.
    /// </summary>
    public string Description { get; init; } = "";
    /// <summary>
    /// The items paid at queue time (empty once paid), each with whether the research benches hold enough of it.
    /// </summary>
    public IReadOnlyList<(string Name, int Count, bool Held)> Cost { get; init; } = [];
    /// <summary>
    /// Its cost was paid already, so queuing it is free.
    /// </summary>
    public bool Paid { get; init; }
    /// <summary>
    /// The RESEARCH it requires by name, each finished or in the queue (the description's colours).
    /// </summary>
    public IReadOnlyList<(string Name, bool Finished, bool Queued)> Requirements { get; init; } = [];
    /// <summary>
    /// At least one requirement is neither finished nor in the queue (<c>FUN_1408359e0</c>, <b>Verified</b>): the row is red and cannot be queued.
    /// </summary>
    public bool RequirementsUnmet { get; init; }
    /// <summary>
    /// The records it unlocks by name, with their <see cref="Meitou.Data.Gameplay.Construction.ResearchData.UnlockFields"/> field.
    /// </summary>
    public IReadOnlyList<(string Field, string Name)> Unlocks { get; init; } = [];
}

/// <summary>
/// Availability state of a node in the full research tech tree (<see cref="ResearchTreeNode"/>).
/// </summary>
public enum ResearchTreeNodeState
{
    /// <summary>
    /// Future research: prerequisites unmet, tech level above current, or awaits a blueprint.
    /// </summary>
    Locked,

    /// <summary>
    /// Offered in the research list, but cannot be queued right now (bench level too low, unaffordable, or unmet requirement).
    /// </summary>
    Blocked,

    /// <summary>
    /// Ready to queue immediately.
    /// </summary>
    Available,

    /// <summary>
    /// Currently in the research queue.
    /// </summary>
    Queued,

    /// <summary>
    /// All repetitions completed.
    /// </summary>
    Completed,
}

/// <summary>
/// A node in the full research tech tree (<see cref="ResearchSnapshot.Tree"/>), including completed, queued, available, blocked, and locked
/// researches along with their prerequisite <see cref="PrerequisiteIds"/> edges.
/// </summary>
public readonly record struct ResearchTreeNode(
    string Id,
    string Name,
    string Category,
    int Level,
    float Hours,
    int TimesDone,
    int MaxRepeats,
    float Progress,
    ResearchTreeNodeState State,
    bool IsLevelUpgrade,
    bool BlueprintOnly,
    bool Affordable,
    bool BenchTooLow,
    bool RequirementsUnmet)
{
    /// <summary>
    /// The RESEARCH record string IDs that must precede this node.
    /// </summary>
    public IReadOnlyList<string> PrerequisiteIds { get; init; } = [];

    /// <summary>
    /// The research's description.
    /// </summary>
    public string Description { get; init; } = "";

    /// <summary>
    /// The items paid at queue time (empty once paid or completed), each with whether the benches hold enough.
    /// </summary>
    public IReadOnlyList<(string Name, int Count, bool Held)> Cost { get; init; } = [];

    /// <summary>
    /// Its cost was paid already, so queuing it is free.
    /// </summary>
    public bool Paid { get; init; }

    /// <summary>
    /// The RESEARCH it requires by name, each finished or queued.
    /// </summary>
    public IReadOnlyList<(string Name, bool Finished, bool Queued)> Requirements { get; init; } = [];

    /// <summary>
    /// The records it unlocks by name, with their <see cref="Meitou.Data.Gameplay.Construction.ResearchData.UnlockFields"/> field.
    /// </summary>
    public IReadOnlyList<(string Field, string Name)> Unlocks { get; init; } = [];

    /// <summary>
    /// Enriched unlock previews for tree cards, carrying each unlocked building/item name and (for weapon grade models) its Kenshi item grade tier
    /// (<c>0..5</c>, matching <c>ItemGrade0..4</c>).
    /// </summary>
    public IReadOnlyList<ResearchUnlockPreview> UnlockPreviews { get; init; } = [];
}

/// <summary>
/// A single research unlock preview entry for the tech tree: its unlock field, localized record name, optional Kenshi quality grade tier
/// (<c>0..5</c> for weapon models; <see langword="null"/> for buildings and items), unlocked FCS record ID for icon lookup, and optional
/// material record ID (for weapon model grades).
/// </summary>
public readonly record struct ResearchUnlockPreview(string Field, string Name, int? Grade = null, string RecordId = "", string? MaterialId = null);

/// <summary>
/// The research state as the host shows it (docs/simulation.md "Production", Research).
/// </summary>
public sealed record ResearchSnapshot(int TechLevel, int BenchLevel, IReadOnlyList<(string Id, string Name, float Progress, float Hours)> Queue,
    float Rate,
    IReadOnlyList<ResearchOption> Available)
{
    /// <summary>
    /// How many researches have been finished (counting repeats): the host plays the notification when it grows.
    /// </summary>
    public int Finished { get; init; }
    /// <summary>
    /// The researches finished at least once and those whose requirements are met strictly, as a blueprint learns them (a blueprint's tooltip state,
    /// <c>FUN_1407ab430</c>).
    /// </summary>
    public IReadOnlySet<string> Known { get; init; } = new HashSet<string>();
    /// <summary>
    /// The researches whose requirements are met strictly (see <see cref="Known"/>).
    /// </summary>
    public IReadOnlySet<string> RequirementsMet { get; init; } = new HashSet<string>();
    /// <summary>
    /// The full tech tree (completed, queued, available, blocked, and locked research nodes with prerequisite edges).
    /// </summary>
    public IReadOnlyList<ResearchTreeNode> Tree { get; init; } = [];
    /// <summary>
    /// The state before any research: tech level 1, no bench, nothing queued or available.
    /// </summary>
    public static ResearchSnapshot Empty { get; } = new(1, 0, [], 0, []);
}

/// <summary>
/// A town grid's totals after a tick (docs/game/buildings-production.md "Power"): the generators' output and the consumers' demand (the
/// original's Town +0x474, +0x47c), what charged the batteries and what was drawn from them (+0x488, +0x484), and the batteries' charge and
/// capacity (+0x48c, +0x490).
/// </summary>
public readonly record struct TownPower(float Generated, float Demand, float Charging, float Draining, float Charge, float Capacity);

/// <summary>
/// A player outpost as the town panel shows it (docs/game/ui-screens.md "Town panel").
/// </summary>
public sealed record OutpostSnapshot(int Number, string Name, System.Numerics.Vector3 Position, float Radius, int Owner, bool Public, TownPower Power)
{
    /// <summary>
    /// Whether it is a placed town's twin (<see cref="Construction.PlayerTown.Twin"/>), which the world map shows as that town, not as an outpost.
    /// </summary>
    public bool Twin { get; init; }
    /// <summary>
    /// Its town level (Town +0x388, <see cref="Population.PopulationSystem.TownLevel"/>), which picks its world map marker.
    /// </summary>
    public int Level { get; init; }
    /// <summary>
    /// The placed town a twin stands for (its site index), -1 for an outpost the player built.
    /// </summary>
    public int Site { get; init; } = -1;

    /// <summary>
    /// What its level is worked out from (<see cref="Population.PopulationSystem.LevelCountsOf"/>), for the tier tooltip: a twin's can be ahead of
    /// <see cref="Level"/>, which follows them at the close of build mode.
    /// </summary>
    public Population.TownLevelCounts LevelCounts { get; init; }

    /// <summary>
    /// Controls whether everyone or only allied factions can see this outpost's location and shop orders in multiplayer trading.
    /// </summary>
    public Construction.OutpostTradeVisibility TradeVisibility { get; init; }

    /// <summary>
    /// Controls whether allied factions may build inside this outpost in multiplayer (placed structures belong to the outpost owner).
    /// </summary>
    public Construction.OutpostBuildAccess AllyBuildAccess { get; init; }
}
