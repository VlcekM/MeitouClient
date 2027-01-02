using System.Collections.Concurrent;
using Meitou.Data.Fcs;
using Meitou.Localisation;

namespace Meitou.Data.Gameplay.Construction;

/// <summary>
/// An input of a production recipe (a <c>consumes</c> entry): the ITEM, how many items its section holds (v0) and the level it loses per unit of work
/// (v1 / 100, or the made item's <c>ingredients</c> v0 / 100 when those apply, <c>MachineData.DrawIngredients</c>).
/// </summary>
public readonly record struct RecipeInput(string Item, int Capacity, float Rate);

/// <summary>
/// The output of a production recipe (the first <c>produces</c> entry): the ITEM and how many items the output holds (v0).
/// </summary>
public readonly record struct RecipeOutput(string Item, int Capacity);

/// <summary>
/// What a BUILDING does once built (docs/game/buildings-production.md "Production", "Farming", "Research"): its functionality's work and the recipe,
/// the farm data and the storage. Null from <see cref="From"/> for a building that neither works nor stores.
/// </summary>
public sealed record MachineData
{
    /// <summary>
    /// The game day at speed 1 in seconds, G (<b>Verified</b>, <c>FUN_14066cd50</c>): 24 x 1200/11.
    /// </summary>
    public const float DaySeconds = 24 * 1200f / 11f;

    /// <summary>
    /// The BuildingFunction values of a functionality's <c>function</c> the code branches on (1 mine, 2 resource storage, 13 general storage, 3
    /// research, 4 refinery, 5 generator, 14 item furnace, 23 battery, 26 rain collector, 27 natural mine, 7 training).
    /// </summary>
    public const int MineFunction = 1, ResourceStorageFunction = 2, GeneralStorageFunction = 13, ResearchFunction = 3, RefineryFunction = 4,
        GeneratorFunction = 5, ItemFurnaceFunction = 14, BatteryFunction = 23, RainCollectorFunction = 26, NaturalMineFunction = 27,
        TrainingFunction = 7;

    /// <summary>
    /// <c>MiningResource</c> WATER and GROUND (<b>Verified</b>, editor enum).
    /// </summary>
    public const int WaterResource = 5, GroundResource = 6;

    /// <summary>
    /// The BUILDING's string id.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The BUILDING's name in the active language.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The functionality's <c>function</c> (BuildingFunction); -1 without a functionality.
    /// </summary>
    public int Function { get; init; } = -1;

    /// <summary>
    /// The BUILDING_FUNCTIONALITY record (string id; null without one): its <c>animation events</c> ride on the operator's clip (docs/audio.md
    /// "Character tasks").
    /// </summary>
    public string? Functionality { get; init; }

    /// <summary>
    /// The functionality's <c>flags</c>; a chair's facing rule.
    /// </summary>
    public int FunctionFlags { get; init; }

    /// <summary>
    /// <c>stat used</c> (a <c>StatsEnumerated</c> value); 0 for none.
    /// </summary>
    public int Stat { get; init; }

    /// <summary>
    /// How many characters may work it at once: the BUILDING's <c>max operators</c>, else the functionality's (at least 1).
    /// </summary>
    public int MaxOperators { get; init; } = 1;

    /// <summary>
    /// The work per second of one operator at skill factor 1, before P: BUILDING <c>output rate</c> x functionality <c>production mult</c>, / (2G)
    /// when <c>output per day</c> (except research and crafting), / the raw <c>max operators</c> when above 1, so a full crew makes one rate
    /// (<b>Verified</b>, loaders <c>FUN_14029e460</c>, <c>FUN_14029e7b0</c>, <c>FUN_1402b9aa0</c>).
    /// </summary>
    public float Rate { get; init; }

    /// <summary>
    /// <c>use range</c>: how near an operator works.
    /// </summary>
    public float UseRange { get; init; } = 20;

    /// <summary>
    /// <c>world resource mining</c> (MiningResource); 0 none.
    /// </summary>
    public int Resource { get; init; }

    /// <summary>
    /// The functionality's <c>tech level</c> (a research bench's level).
    /// </summary>
    public int TechLevel { get; init; }

    /// <summary>
    /// The <c>animation</c> clip operators play (default <c>stonemine</c>, <b>Observed</b>: <c>Task_OperateMachine</c>).
    /// </summary>
    public string Animation { get; init; } = "stonemine";

    /// <summary>
    /// The <c>special tool</c> ITEM operators hold in the <c>hands</c> point on the job (a mine's Pickaxe, a farm's Hoe); null for none.
    /// </summary>
    public string? Tool { get; init; }

    /// <summary>
    /// The functionality's <c>hunger rate</c>: the operator's hunger factor while it works standing still (mines and sword training 1.2; 1
    /// by default).
    /// </summary>
    public float HungerRate { get; init; } = 1;

    /// <summary>
    /// The functionality's <c>string</c>: the text that floats over the machine when a body is fed into it
    /// ("Incinerating"; docs/game/buildings-production.md).
    /// </summary>
    public string Label { get; init; } = "";

    /// <summary>
    /// <see cref="Label"/> as the mods' text sources show it (<see cref="ShownText.Record"/>, the functionality record's
    /// <c>string</c> field). Display only.
    /// </summary>
    public string ShownLabel() => Functionality is { } f ? ShownText.Record(f, Label, "string") : Label;

    /// <summary>
    /// The recipe's input sections (<c>consumes</c>, plus a bench's added sections), in order.
    /// </summary>
    public IReadOnlyList<RecipeInput> Inputs { get; init; } = [];

    /// <summary>
    /// A crafting bench's raw <c>consumes</c> entries before <see cref="Inputs"/> adds sections for wider recipes; empty for other machines.
    /// </summary>
    public IReadOnlyList<RecipeInput> CraftConsumes { get; init; } = [];

    /// <summary>
    /// The recipe's output (the first <c>produces</c> entry); null when it has none.
    /// </summary>
    public RecipeOutput? Output { get; init; }

    /// <summary>
    /// The BUILDING's <c>farm data</c>; null for a building that is no farm.
    /// </summary>
    public FarmData? Farm { get; init; }

    /// <summary>
    /// <c>has inventory</c>: a storage grid of <see cref="StorageWidth"/> x <see cref="StorageHeight"/>.
    /// </summary>
    public bool HasInventory { get; init; }

    /// <summary>
    /// The storage grid's width in cells (<see cref="StorageGrid"/>).
    /// </summary>
    public int StorageWidth { get; init; } = 18;

    /// <summary>
    /// The storage grid's height in cells (<see cref="StorageGrid"/>).
    /// </summary>
    public int StorageHeight { get; init; } = 18;

    /// <summary>
    /// <c>limit inventory</c>: the only ITEMs the storage takes (empty: any).
    /// </summary>
    public IReadOnlyList<string> StorageLimit { get; init; } = [];

    /// <summary>
    /// <c>inventory content name</c>: what a storage's window calls its contents ("Food Items"; empty: none given).
    /// </summary>
    public string ContentName { get; init; } = "";

    /// <summary>
    /// <c>itemtype limit</c>: the record type the storage takes (fcs.def default ITEM).
    /// </summary>
    public FcsRecordType ItemTypeLimit { get; init; } = FcsRecordType.Item;

    /// <summary>
    /// <c>stackable bonus mult</c>: stacks inside are this many times larger (fcs.def).
    /// </summary>
    public float StackBonusMult { get; init; } = 1;

    /// <summary>
    /// A storage building (function 2 or 13 with an inventory) operators haul to and from (docs/game/buildings-production.md "Hauling").
    /// </summary>
    public bool IsStorage => HasInventory && Function is ResourceStorageFunction or GeneralStorageFunction;

    /// <summary>
    /// A storage the AI's storage pick and the fetch count reach (<c>FUN_14059acd0</c>, <c>FUN_140356db0</c>, <b>Verified</b>): a function 2
    /// <c>StorageBuilding</c>, which their vfunc <c>0x2f8</c> cast returns; a function 13 store is a plain <c>UseableStuff</c>, which it does not.
    /// </summary>
    public bool IsStorageBuilding => IsStorage && Function == ResourceStorageFunction;

    /// <summary>
    /// Whether the original makes this a <c>ProductionBuilding</c>, which its vfunc <c>0x2f8</c> cast returns (<b>Verified</b>, the building factory
    /// <c>FUN_14057cc70</c> by <c>function</c> and the classes' vtables): 1 and 4 <c>ProductionBuilding</c>, 2 <c>StorageBuilding</c>, 10
    /// <c>CraftingBuilding</c>, 14 <c>FurnaceBuilding</c>, 26 <c>RainCollectorBuilding</c>; a function 13 general storage or a research bench is not.
    /// </summary>
    public bool IsProductionBuilding => Function is MineFunction or RefineryFunction or ResourceStorageFunction or CraftBench.CraftingFunction
        or ItemFurnaceFunction or RainCollectorFunction;

    /// <summary>
    /// Whether the storage takes an item of this record and type from a hauler (<see cref="Accepts(FcsRecordType, IReadOnlyList{string}, string,
    /// FcsRecordType)"/>).
    /// </summary>
    public bool Accepts(string item, FcsRecordType type) => ItemKeeping.Holds(Id, item) && Accepts(ItemTypeLimit, StorageLimit, item, type);

    /// <summary>
    /// Whether a storage of type <paramref name="limit"/> with the list <paramref name="listed"/> (empty: none) takes an item of this record and
    /// type when a character hauls to it: without a list one of its type, with one a listed item, of any type when the storage's is ITEM and of its
    /// own type otherwise. <b>Verified</b>: the finder (<c>FUN_1402988c0</c>) asks the list alone, but the deposit (<c>FUN_140344510</c>) takes the
    /// listed records only into an ITEM storage (<c>FUN_140340f10</c>) and gathers the items of the storage's type for any other
    /// (<c>FUN_140343780</c>). Engine choice: the trip the original's finder starts with an item the deposit then leaves is not started.
    /// </summary>
    public static bool Accepts(FcsRecordType limit, IReadOnlyList<string> listed, string item, FcsRecordType type) =>
        listed.Count == 0 ? type == limit : (limit == FcsRecordType.Item || type == limit) && listed.Contains(item);

    /// <summary>
    /// Whether a "Hauling to" job fills the storage with any item of its <see cref="ItemTypeLimit"/>: a storage for one kind of gear (ARMOUR,
    /// WEAPON, CROSSBOW) with no <see cref="StorageLimit"/>, such as the Armour Storage. Engine choice (Meitou): a hauler brings it the loose and
    /// carried gear of that type, where a storage with no list otherwise wants nothing from the ground.
    /// </summary>
    public bool HaulsAnyOfType => StorageLimit.Count == 0 && ItemTypeLimit != FcsRecordType.Item;

    /// <summary>
    /// Whether the player may put an item of this record and type into the storage by hand (docs/game/buildings-production.md "Storage"): a listed
    /// item when there is a <see cref="StorageLimit"/>, else what its inventory section takes (<see cref="InventoryTakes"/>); never an item a mod
    /// keeps out of it (<see cref="ItemKeeping"/>).
    /// </summary>
    public bool TakesByHand(string item, FcsRecordType type) =>
        ItemKeeping.Holds(Id, item)
        && (StorageLimit.Count > 0
            ? StorageLimit.Contains(item)
            : InventoryTakes(ItemTypeLimit, type));

    /// <summary>
    /// <see cref="TakesByHand(string, FcsRecordType)"/> of a building read from its record alone: a town's container, which is no machine, or a
    /// building the interface shows.
    /// </summary>
    public static bool TakesByHand(GameDatabase db, GameRecord building, string item, FcsRecordType type)
    {
        if (!ItemKeeping.Holds(building.StringId, item)) return false;

        var limits = Limits(db, building);
        return limits.Count > 0
            ? limits.Any(r => r.TargetStringId == item)
            : InventoryTakes((FcsRecordType)building.GetInt("itemtype limit", (int)FcsRecordType.Item), type);
    }

    /// <summary>
    /// Whether a building's inventory section takes an item of <paramref name="type"/> (<c>FUN_14074bc30</c>, by record <c>FUN_14074ad80</c>,
    /// <b>Verified</b>): only ARMOUR when the building's <c>itemtype limit</c> is ARMOUR (<c>FUN_140554530</c> sets the section's
    /// <c>armourOnly</c> flag <c>+0x38</c> then), only weapons when it is WEAPON (the section's type is 0 then; Meitou reads that as the item being
    /// a weapon), anything otherwise (type 7 "any").
    /// </summary>
    public static bool InventoryTakes(FcsRecordType itemTypeLimit, FcsRecordType type) =>
        itemTypeLimit is not (FcsRecordType.Weapon or FcsRecordType.Armour) || type == itemTypeLimit;

    /// <summary>
    /// Whether 184 Ditching loot puts an item of this record and type in the storage (<c>FUN_14059b040</c> asks the building's slot <c>0x4a0</c>,
    /// <b>Verified</b>): a function 2 <c>StorageBuilding</c> as <see cref="Accepts"/>; any other storage is a plain <c>UseableStuff</c>
    /// (<c>FUN_140296ee0</c>) whose inventory takes what the player's hand may put in (<see cref="TakesByHand"/>).
    /// </summary>
    public bool TakesLoot(string item, FcsRecordType type) => Function == ResourceStorageFunction ? Accepts(item, type) : TakesByHand(item, type);

    /// <summary>
    /// <c>power output</c>: a generator's output, a battery's discharge and charge rate, a consumer's draw when negative
    /// (docs/game/buildings-production.md "Power").
    /// </summary>
    public float PowerOutput { get; init; }

    /// <summary>
    /// <c>power capacity</c>: a battery's store, in seconds at its rate (fcs.def).
    /// </summary>
    public float PowerCapacity { get; init; }

    /// <summary>
    /// The raw <c>max operators</c> (building, else functionality; 0 none): a consumer's draw is x operators / this when it is above 0
    /// (<b>Observed</b>, <c>vfunc_163</c>).
    /// </summary>
    public int PowerOperators { get; init; }

    /// <summary>
    /// An automatic machine: the raw <c>max operators</c> is 0 (<b>Verified</b>, <c>FUN_1402a3750</c>). It works with nobody at it
    /// (<c>ProductionBuilding::vfunc_28</c>), and its menu order is 152 "Operating automatic machine" (Auto-Haul) instead of 87.
    /// </summary>
    public bool IsAutomatic { get; init; }

    /// <summary>
    /// Works with nobody at it (the exe's "has operators" flag +0x3a9 clear): the raw <c>max operators</c> is 0, or the BUILDING's and the
    /// functionality's are both below 0 (<b>Verified</b>, <c>FUN_1402a3750</c>, <c>FUN_14029e460</c>; <c>ProductionBuilding::vfunc_28</c>
    /// <c>FUN_14029ad90</c>). The menu order follows <see cref="IsAutomatic"/> alone. No base-game pair is negative on both (<b>Verified</b>, probe),
    /// so only mods.
    /// </summary>
    public bool Unattended { get; init; }

    /// <summary>
    /// A wind generator: function 5 without <c>consumes</c> (<b>Observed</b>, the factory <c>FUN_14057cc70</c>).
    /// </summary>
    public bool IsWind { get; init; }

    /// <summary>
    /// The BUILDING's raw <c>output rate</c> (the exe's <c>+0x1a8</c>), a factor of the efficiency its sound emitter is told (docs/audio.md "Point
    /// emitters"); 1 without one.
    /// </summary>
    public float OutputRate { get; init; } = 1;

    /// <summary>
    /// The exe's output value <c>+0x1a4</c> (<b>Verified</b>, loader <c>FUN_14029e460</c>): <c>output rate</c> x the functionality's <c>production
    /// mult</c>, / the raw <c>max operators</c> when above 1. A bed's <c>Healing bonus</c>, a training dummy's skill cap, a turret's damage.
    /// </summary>
    public float OutputValue { get; init; } = 1;

    /// <summary>
    /// The BUILDING's <c>is interior furniture</c> (the exe's <c>+0xf8</c>): standing in a building it is indoors (Building slot 59
    /// <c>isIndoors</c>).
    /// </summary>
    public bool InteriorFurniture { get; init; }

    /// <summary>
    /// A light building (BF_LIGHT 15): outdoors it works only while it is not daytime (LightBuilding slot 164).
    /// </summary>
    public bool IsLight => Function == World.WorldLights.LightFunction;

    /// <summary>
    /// A battery: it has a power capacity.
    /// </summary>
    public bool IsBattery => PowerCapacity > 0;

    /// <summary>
    /// A generator: it outputs power and is no battery.
    /// </summary>
    public bool IsGenerator => PowerOutput > 0 && !IsBattery;

    /// <summary>
    /// A power consumer: its power output is negative.
    /// </summary>
    public bool IsConsumer => PowerOutput < 0;

    /// <summary>
    /// A research bench (function 3).
    /// </summary>
    public bool IsResearch => Function == ResearchFunction;

    /// <summary>
    /// A training dummy (function 7, BF_TRAINING): its user trains <see cref="Stat"/> up to the cap <see cref="OutputValue"/> (the "Max Skill Level"
    /// of its panel is one less, docs/game/ai-tasks.md "Finders of the jobs").
    /// </summary>
    public bool IsTraining => Function == TrainingFunction && Stat > 0;

    /// <summary>
    /// A chair or a throne (BF_CHAIR and BF_THRONE, functions 17 and 24; docs/game/ai-tasks.md "Town goals"): a seat a character sits on.
    /// </summary>
    public bool IsSeat => Function is Meitou.Data.World.TownBuildings.ChairFunction or Meitou.Data.World.TownBuildings.ThroneFunction;

    /// <summary>
    /// A mine, well or refinery: inputs (if any) into one output (functions 1, 4 and 27, <b>Verified</b> enum; the stone and ore processors are 4).
    /// </summary>
    public bool IsProducer =>
        Function is MineFunction or RefineryFunction or NaturalMineFunction or RainCollectorFunction && Farm is null && Output is not null;

    /// <summary>
    /// An item furnace (function 14, <c>FurnaceBuilding</c>): burns the items of its input grid into its output (docs/game/buildings-production.md
    /// "Item furnace").
    /// </summary>
    public bool IsFurnace => Function == ItemFurnaceFunction && Output is not null;

    /// <summary>
    /// A crafting bench (function 10): its crafts lists.
    /// </summary>
    public CraftBench? Craft { get; init; }

    /// <summary>
    /// A crafting bench (<see cref="Craft"/> is set).
    /// </summary>
    public bool IsCrafting => Craft is not null;

    /// <summary>
    /// An automatic fuelled generator (function 5 with <c>consumes</c>, raw <c>max operators</c> 0): its menu order is 152 Auto-Haul, whose job's
    /// hauler fills its fuel (the GeneratorBuilding class's slot 131, docs/game/ui-input.md "Building picking and selection"). <b>Verified</b> (probe of the merged
    /// base data): Small Generator and Generator II have BUILDING <c>max operators</c> -1 and functionality 0, Fuel 10 at rate 100.
    /// </summary>
    public bool IsFuelGenerator => Function == GeneratorFunction && Inputs.Count > 0 && IsAutomatic;

    /// <summary>
    /// A machine characters work by hand (87) that makes nothing: no farm and no <see cref="Output"/>, such as a mod's fire to sit at, bench, guard
    /// post or treadmill (no base-game building is one, <b>Verified</b>, probe). The original asks for no product anywhere on the way
    /// (<b>Verified</b>): not for the order (<see cref="OperatedOnClick"/>), nor in the states row 87 needs (73 <c>FUN_140598de0</c>, 63
    /// <c>FUN_140296fb0</c>, false without an output), nor in <c>Task_OperateMachine</c>, whose update (<c>FUN_14035bc90</c>) plays the clip and
    /// gives the XP whatever the work step makes, its start (<c>FUN_14035b430</c>) having set the hunger rate.
    /// </summary>
    public bool IsProductless { get; init; }

    /// <summary>
    /// A productless machine another faction's town lets a character work too (87): any of a production class, whose order (Building slot 131
    /// <c>FUN_140546d90</c>) asks for neither owner nor inventory; a <c>UseableStuff</c> or light only without an inventory, since
    /// <c>FUN_140299230</c> gives another faction's with one 26, its inventory (<b>Verified</b>, both and the classes' vtables).
    /// </summary>
    public bool IsProductlessInTown => IsProductless && (!HasInventory
        || Function is MineFunction or RefineryFunction or GeneratorFunction or BatteryFunction or RainCollectorFunction);

    /// <summary>
    /// Whether the original's quick order on a complete building of this <c>function</c> is 87 or 152 (Building slot 131, <b>Verified</b>:
    /// <c>FUN_140546d90</c> for the production classes, the last case of <c>FUN_140299230</c> for <c>UseableStuff</c>), leaving out the functions
    /// with a use of their own here: research and crafting benches, seats and training dummies. The factory (<c>FUN_14057cc70</c>) makes a machine
    /// of every function but 0 and 18.
    /// </summary>
    static bool OperatedOnClick(int function) => function is MineFunction or RefineryFunction or GeneratorFunction or BatteryFunction
        or RainCollectorFunction or NaturalMineFunction or World.WorldLights.LightFunction or (>= 19 and <= 22) or (>= 28 and <= 30);

    /// <summary>
    /// A building characters can operate (or, automatic, haul for).
    /// </summary>
    public bool Operable => IsResearch || Farm is not null || IsProducer || IsCrafting || IsFuelGenerator || IsProductless;

    /// <summary>
    /// <see cref="Operable"/> where another faction's town owns the building: a productless one only by <see cref="IsProductlessInTown"/>.
    /// </summary>
    public bool OperableInTown => Operable && (!IsProductless || IsProductlessInTown);

    /// <summary>
    /// Whether the building has an inventory the Inventory or Loot row (26) opens: input sections, an output section, a storage grid or a crafting
    /// bench's output (a wind generator, battery, light, turret or training dummy has none).
    /// </summary>
    public bool OpensInventory => Inputs.Count > 0 || Output is not null || HasInventory || IsCrafting;

    /// <summary>
    /// An automatic machine whose hauler fills its inputs and carries its output away (the 152 job and its 124 companion): a producer or a fuelled
    /// generator.
    /// </summary>
    public bool IsHauledAutomatic => IsAutomatic && (IsProducer || IsFuelGenerator);

    /// <summary>
    /// Whether the exe's class updates its sound emitter every frame (<c>ProductionBuilding::vfunc_28</c>: mines, wells, refineries, generators,
    /// batteries, furnaces, rain collectors); the others (benches, research, farms, anything else) power it once when built
    /// (<c>FarmBuilding::vfunc_72</c>). <b>Observed</b>: the class follows the function (the factory <c>FUN_14057cc70</c>).
    /// </summary>
    public bool PowersEmitterEachFrame => !IsCrafting && !IsResearch
        && (Function == MineFunction ? Farm is null
            : Function is RefineryFunction or GeneratorFunction or ItemFurnaceFunction or BatteryFunction or RainCollectorFunction
                or NaturalMineFunction);

    /// <summary>
    /// The cells of a building's own inventory. A resource storage whose <c>limit inventory</c> names exactly one item is as big as that item's
    /// <c>inventory footprint</c> (the <c>StorageBuilding</c> constructor <c>FUN_1402a30d0</c>, <c>cmp count, 1</c>; two or more items, or none,
    /// take <c>storage size</c>; Observed), so a storage for steel bars is 6 x 1.
    /// </summary>
    public static (int Width, int Height) StorageGrid(GameDatabase db, GameRecord building)
    {
        if (Limits(db, building) is [var only] && db.Find(only.TargetStringId) is { } item)
            return (Math.Max(1, item.GetInt("inventory footprint width", 1)), Math.Max(1, item.GetInt("inventory footprint height", 1)));
        return (Math.Max(1, building.GetInt("storage size width", 18)), Math.Max(1, building.GetInt("storage size height", 18)));
    }

    /// <summary>
    /// The field of <see cref="ContentName"/>.
    /// </summary>
    const string ContentNameField = "inventory content name";

    /// <summary>
    /// <see cref="StorageWindow(string, IReadOnlyList{string}, string, float, Func{string, string})"/> read from <paramref name="building"/> itself.
    /// </summary>
    public static (string? Heading, int Capacity) StorageWindow(GameDatabase db, GameRecord building) =>
        StorageWindow(building.StringId, [.. Limits(db, building).Select(r => r.TargetStringId)], building.GetString(ContentNameField),
            building.GetFloat("stackable bonus mult", 1), item => db.Find(item)?.ShownName() ?? item);

    /// <summary>
    /// The one way to say what a storage's window shows for the <paramref name="limits"/> on building <paramref name="record"/>
    /// (<see cref="StorageLimit"/>), as <c>BuildingContainerInventoryLayout::setupSections</c> (<c>FUN_14014fc00</c>, <b>Verified</b>): no heading
    /// and no capacity without a list; else the building's <paramref name="contentName"/> as heading, or without one the single item's name
    /// (<paramref name="itemName"/> by record); and <c>Max Capacity</c> (<paramref name="stackBonusMult"/>) only when the list names exactly one
    /// item, since the others fill a grid. Capacity 0: none shown.
    /// </summary>
    public static (string? Heading, int Capacity) StorageWindow(string record, IReadOnlyList<string> limits, string contentName, float stackBonusMult,
        Func<string, string> itemName)
    {
        if (limits.Count == 0) return (null, 0);

        string? heading = contentName.Length > 0 ? ShownText.Record(record, contentName, ContentNameField)
            : limits.Count == 1 ? itemName(limits[0])
            : null;
        return (heading, limits.Count == 1 ? Math.Max(1, (int)stackBonusMult) : 0);
    }

    /// <summary>
    /// The building's <c>limit inventory</c> list where the original reads it: only a function 2 BF_RESOURCE_STORAGE building is a
    /// <c>StorageBuilding</c>, whose constructor (<c>FUN_1402a30d0</c>) reads the list (the factory <c>FUN_14057cc70</c>, <b>Verified</b>). Any other
    /// building's inventory (<c>FUN_140554530</c>) is its <c>storage size</c> with no list, so the Wooden Barrel (function 13, list: Cactus Rum)
    /// is a plain 10 x 10 container (docs/game/buildings-production.md "Storage").
    /// </summary>
    public static IReadOnlyList<GameReference> Limits(GameDatabase db, GameRecord building)
    {
        var function = building.GetReferences("functionality") is [var link, ..] ? db.Find(link.TargetStringId) : null;
        if (function?.GetInt("function", -1) != ResourceStorageFunction) return [];

        return [.. building.GetReferences("limit inventory").Where(r => db.Find(r.TargetStringId) is not null)];
    }

    /// <summary>
    /// The one way to read the ITEM (string id) a BUILDING_FUNCTIONALITY's user holds in the <c>hands</c> point: its first <c>special tool</c>, which
    /// <c>Task_OperateMachine</c>'s set-up attaches for every use of the piece, seats included (docs/game/buildings-production.md "Held tool"); null
    /// for none. Never read the <c>special tool</c> references directly.
    /// </summary>
    public static string? ToolOf(GameRecord? function) =>
        function?.GetReferences("special tool") is [var tool, ..] ? tool.TargetStringId : null;

    /// <summary>
    /// The original's <c>numOperatorsMax</c> (<c>+0x3ac</c>, <b>Verified</b> <c>FUN_1402a3750</c>): the BUILDING record's <c>max operators</c>
    /// unless below 0, else its functionality's (<paramref name="missing"/> when neither sets it).
    /// </summary>
    public static int RawMaxOperators(GameRecord building, GameRecord? function, int missing = -1)
    {
        int own = building.GetInt("max operators", -1);
        return own >= 0 ? own : function?.GetInt("max operators", missing) ?? missing;
    }

    /// <summary>
    /// What <paramref name="building"/> does: its first <c>functionality</c>, recipe, farm, crew, rate and storage; null when it has no functionality
    /// and no inventory.
    /// </summary>
    public static MachineData? From(GameDatabase db, GameRecord building)
    {
        var function = building.GetReferences("functionality") is [var link, ..] ? db.Find(link.TargetStringId) : null;
        bool stores = building.GetBool("has inventory");
        if (function is null && !stores) return null;
        int fn = function?.GetInt("function", -1) ?? -1;
        var farm = building.GetReferences("farm data") is [var farmLink, ..]
            && db.Find(farmLink.TargetStringId) is { Type: FcsRecordType.FarmData } fd
            ? FarmData.From(db, fd)
            : null;
        float rate = building.GetFloat("output rate", 1);
        if (function is not null)
        {
            rate *= function.GetFloat("production mult", 1);
            if (fn is not (ResearchFunction or CraftBench.CraftingFunction) && function.GetBool("output per day")) rate /= 2 * DaySeconds;
        }
        var inputs = new List<RecipeInput>();
        RecipeOutput? output = function is null ? null : ReadRecipe(db, function, farm, inputs);
        int rawOperators = RawMaxOperators(building, function);
        bool wind = fn == GeneratorFunction && inputs.Count == 0;
        int maxOperators = rawOperators > 0 ? rawOperators : Math.Max(1, function?.GetInt("max operators", 1) ?? 1);
        // Every machine's rate is shared by its operators: / the raw max operators when above 1, so a machine whose BUILDING says 0 is never divided
        // (Verified, FUN_14029e460, FUN_14029e7b0, FUN_1402b9aa0; each operator then adds the divided rate).
        if (rawOperators > 1) rate /= rawOperators;
        var craft = function is not null ? CraftBench.From(db, function) : null;
        IReadOnlyList<RecipeInput> craftConsumes = craft is null ? [] : [.. inputs];
        // A bench gets a section per ingredient of its widest recipe when it lists fewer (engine choice: the original's section count for such
        // benches is Unknown).
        if (craft is not null && !craft.OverridesIngredients) AddBenchSections(db, craft, inputs);
        var limits = Limits(db, building);
        var (storageWidth, storageHeight) = StorageGrid(db, building);
        return new MachineData
        {
            Id = building.StringId,
            Name = building.Name,
            Function = fn,
            Functionality = function?.StringId,
            FunctionFlags = function?.GetInt("flags") ?? 0,
            Stat = function?.GetInt("stat used") ?? 0,
            MaxOperators = maxOperators,
            Rate = rate,
            UseRange = function?.GetFloat("use range", 20) ?? 20,
            Resource = function?.GetInt("world resource mining") ?? 0,
            TechLevel = function?.GetInt("tech level") ?? 0,
            Animation = function?.GetReferences("animation") is [var anim, ..] && db.Find(anim.TargetStringId) is { } clip ? clip.BaseName : "stonemine",
            Tool = ToolOf(function),
            HungerRate = function?.GetFloat("hunger rate", 1) ?? 1,
            Label = function?.GetString("string") ?? "",
            Inputs = inputs,
            CraftConsumes = craftConsumes,
            Output = output,
            Farm = farm,
            Craft = craft,
            HasInventory = stores,
            StorageWidth = storageWidth,
            StorageHeight = storageHeight,
            StorageLimit = [.. limits.Select(r => r.TargetStringId)],
            ContentName = building.GetString(ContentNameField),
            ItemTypeLimit = (FcsRecordType)building.GetInt("itemtype limit", (int)FcsRecordType.Item),
            StackBonusMult = building.GetFloat("stackable bonus mult", 1),
            PowerOutput = building.GetInt("power output"),
            PowerCapacity = building.GetInt("power capacity"),
            PowerOperators = Math.Max(0, rawOperators),
            IsAutomatic = rawOperators == 0,
            Unattended = rawOperators == 0
                || function is not null && building.GetInt("max operators", -1) < 0 && function.GetInt("max operators", -1) < 0,
            IsWind = wind,
            // A wall or a wall gate is no machine whatever its functionality (the factory FUN_14057cc70 tests them first). A functionality without
            // the max operators field reads 0, automatic (Verified, the map read FUN_14006cf30 adds a missing key as 0).
            IsProductless = output is null && farm is null && OperatedOnClick(fn) && RawMaxOperators(building, function, missing: 0) != 0
                && !building.GetBool("links together") && !building.GetBool("is wall gate"),
            OutputRate = building.GetFloat("output rate", 1),
            OutputValue = building.GetFloat("output rate", 1) * (function?.GetFloat("production mult", 1) ?? 1)
                / (rawOperators > 1 ? rawOperators : 1),
            InteriorFurniture = building.GetBool("is interior furniture"),
        };
    }

    /// <summary>
    /// The inputs (<c>consumes</c>, added to <paramref name="inputs"/>) and the output (the first <c>produces</c> item the database has) of
    /// a functionality; outside a farm, the output's <c>ingredients</c> then set the inputs' rates (<see cref="DrawIngredients"/>).
    /// </summary>
    static RecipeOutput? ReadRecipe(GameDatabase db, GameRecord function, FarmData? farm, List<RecipeInput> inputs)
    {
        foreach (var c in function.GetReferences("consumes"))
            if (db.Find(c.TargetStringId) is not null)
                inputs.Add(new RecipeInput(c.TargetStringId, c.Values.Value0, farm is not null ? 1 : c.Values.Value1 * 0.01f));

        if (function.GetReferences("produces") is not [var p, ..] || db.Find(p.TargetStringId) is not { } made)
            return null;

        if (farm is null) DrawIngredients(function, made, inputs);

        return new RecipeOutput(p.TargetStringId, p.Values.Value0);
    }

    /// <summary>
    /// The production building's item binding (<b>Verified</b>, <c>ProductionBuilding</c> slot 182 <c>FUN_1402a3c90</c>, which the loader
    /// <c>FUN_14029e7b0</c> calls with the first <c>produces</c> item): when the made item has <c>ingredients</c> and the functionality does not
    /// override them, every input's rate becomes 0 and each ingredient sets the input of its item to v0 / 100 (matched by item, not position);
    /// otherwise the inputs keep the <c>consumes</c> v1 / 100. A crafting bench binds its crafts by its own slot 182 (<c>FUN_1402bb470</c>,
    /// <see cref="CraftBench.Recipe"/>), which matches by position instead, so the two stay apart.
    /// </summary>
    static void DrawIngredients(GameRecord function, GameRecord made, List<RecipeInput> inputs)
    {
        var ingredients = made.GetReferences("ingredients");
        if (ingredients.Count == 0 || function.GetBool("overrides ingredients")) return;

        for (int k = 0; k < inputs.Count; k++) inputs[k] = inputs[k] with { Rate = 0 };

        foreach (var ingredient in ingredients)
            for (int k = 0; k < inputs.Count; k++)
                if (inputs[k].Item == ingredient.TargetStringId)
                    inputs[k] = inputs[k] with { Rate = ingredient.Values.Value0 * 0.01f };
    }

    /// <summary>
    /// Adds to <paramref name="inputs"/> one section per ingredient of the bench's widest recipe that the list does not already have.
    /// </summary>
    static void AddBenchSections(GameDatabase db, CraftBench craft, List<RecipeInput> inputs)
    {
        int capacity = inputs.Count > 0 ? inputs[0].Capacity : 5;
        foreach (var option in craft.Options.Where(o => o.Kind != CraftKind.Armour))
            if (db.Find(option.Item)?.GetReferences("ingredients") is { } list)
                for (int k = inputs.Count; k < list.Count; k++)
                    inputs.Add(new RecipeInput(list[k].TargetStringId, capacity, 0));
    }
}

/// <summary>
/// A FARM_DATA record (docs/game/buildings-production.md "Farming"). Times in game hours, rates per game day as in the data.
/// </summary>
public sealed record FarmData
{
    /// <summary>
    /// The FARM_DATA's string id.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// <c>amount</c>: the plants asked for; the farm has <see cref="FarmLayout.Count"/> (a grid can hold fewer).
    /// </summary>
    public int Plants { get; init; } = 1;

    /// <summary>
    /// The plant layout (docs/game/buildings-production.md "Farm plants"): <c>layout</c> 0 grid, 1 ring, 2 random, with <c>spacing</c>,
    /// <c>jitter</c>, <c>aspect</c>.
    /// </summary>
    public int Layout { get; init; }

    /// <summary>
    /// <c>spacing</c> between plants (default 10).
    /// </summary>
    public float Spacing { get; init; } = 10;

    /// <summary>
    /// <c>jitter</c> of the plant positions (default 0).
    /// </summary>
    public float Jitter { get; init; }

    /// <summary>
    /// <c>aspect</c> of a grid layout (default 1).
    /// </summary>
    public float Aspect { get; init; } = 1;

    /// <summary>
    /// <c>inside</c>: the plants stand at the building's height, not on the ground.
    /// </summary>
    public bool Inside { get; init; }

    /// <summary>
    /// <c>death colour</c> (ARGB): the tint of a dying crop.
    /// </summary>
    public uint DeathColour { get; init; } = 0xFFFFFFFF;

    /// <summary>
    /// The <c>plants</c> list: the FARM_PART meshes the plants are made of.
    /// </summary>
    public IReadOnlyList<FarmPart> Parts { get; init; } = [];

    /// <summary>
    /// <c>growth time</c> (game hours, default 1).
    /// </summary>
    public float GrowthTime { get; init; } = 1;

    /// <summary>
    /// <c>harvest time</c> (game hours, default 1; 0 or less reads as 1e-6).
    /// </summary>
    public float HarvestTime { get; init; } = 1;

    /// <summary>
    /// <c>death time</c> (game hours, default 1).
    /// </summary>
    public float DeathTime { get; init; } = 1;

    /// <summary>
    /// <c>drought death time</c> (game hours, default 0).
    /// </summary>
    public float DroughtDeathTime { get; init; }

    /// <summary>
    /// <c>drought multiplier</c> (default 0).
    /// </summary>
    public float DroughtMultiplier { get; init; }

    /// <summary>
    /// <c>death threshold</c> (default 0.4).
    /// </summary>
    public float DeathThreshold { get; init; } = 0.4f;

    /// <summary>
    /// <c>consumption rate</c> (per game day, default 0).
    /// </summary>
    public float ConsumptionRate { get; init; }

    /// <summary>
    /// <c>harvest rate</c> (per game day, default 0).
    /// </summary>
    public float HarvestRate { get; init; }

    /// <summary>
    /// <c>clear rate</c> (per game day, default 0).
    /// </summary>
    public float ClearRate { get; init; }

    /// <summary>
    /// <c>output per plant</c> (default 1).
    /// </summary>
    public float OutputPerPlant { get; init; } = 1;

    /// <summary>
    /// <c>fertility effect</c> (default 0; 0 makes the farm <see cref="Indoor"/>).
    /// </summary>
    public float FertilityEffect { get; init; }

    /// <summary>
    /// <c>minimum fertility</c> (default 0): at or below it the fertility factor is 0.
    /// </summary>
    public float MinimumFertility { get; init; }

    /// <summary>
    /// Crop weights for the biome's <c>arid</c>, <c>green</c> and <c>swamp</c> coverages.
    /// </summary>
    public float Arid { get; init; }

    /// <summary>
    /// The crop weight for the biome's <c>green</c> coverage.
    /// </summary>
    public float Green { get; init; }

    /// <summary>
    /// The crop weight for the biome's <c>swamp</c> coverage.
    /// </summary>
    public float Swamp { get; init; }

    /// <summary>
    /// An indoor farm (<c>fertility effect</c> 0): the ground counts only at or below <c>minimum fertility</c>, the crop match is 1; the biome's
    /// water usage still applies (<b>Verified</b>, ctor <c>FUN_1400e8420</c>, <c>FUN_1400e4320</c>).
    /// </summary>
    public bool Indoor => FertilityEffect == 0;

    /// <summary>
    /// Reads a FARM_DATA record and its <c>plants</c> FARM_PARTs (entries naming no FARM_PART are left out).
    /// </summary>
    public static FarmData From(GameDatabase db, GameRecord r) => new()
    {
        Id = r.StringId,
        Plants = Math.Max(1, r.GetInt("amount", 1)),
        Layout = r.GetInt("layout"),
        Spacing = r.GetFloat("spacing", 10),
        Jitter = r.GetFloat("jitter"),
        Aspect = r.GetFloat("aspect", 1),
        Inside = r.GetBool("inside"),
        DeathColour = unchecked((uint)r.GetInt("death colour", -1)),
        Parts = [.. r.GetReferences("plants").Select(p => db.Find(p.TargetStringId) is { Type: FcsRecordType.FarmPart } part
            ? FarmPart.From(db, part, p.Values.Value0, p.Values.Value1) : null).OfType<FarmPart>()],
        GrowthTime = r.GetFloat("growth time", 1),
        HarvestTime = r.GetFloat("harvest time", 1) is > 0 and var h ? h : 1e-6f,
        DeathTime = r.GetFloat("death time", 1),
        DroughtDeathTime = r.GetFloat("drought death time"),
        DroughtMultiplier = r.GetFloat("drought multiplier"),
        DeathThreshold = r.GetFloat("death threshold", 0.4f),
        ConsumptionRate = r.GetFloat("consumption rate"),
        HarvestRate = r.GetFloat("harvest rate"),
        ClearRate = r.GetFloat("clear rate"),
        OutputPerPlant = r.GetFloat("output per plant", 1),
        FertilityEffect = r.GetFloat("fertility effect"),
        MinimumFertility = r.GetFloat("minimum fertility"),
        Arid = r.GetFloat("arid"),
        Green = r.GetFloat("green"),
        Swamp = r.GetFloat("swamp"),
    };

    /// <summary>
    /// The fertility factor F = <c>1 - (1 - f) x fertility effect</c>, 0 when f is at or below <c>minimum fertility</c> (<b>Observed</b>,
    /// <c>FUN_1400e4320</c>).
    /// </summary>
    public float FertilityFactor(float fertility) => fertility <= MinimumFertility ? 0 : 1 - (1 - fertility) * FertilityEffect;
}

/// <summary>
/// The resources of the ground at a position (docs/game/buildings-production.md "Resources"): the BIOME_GROUP of the areas map names an
/// ENVIRONMENT_RESOURCES record whose <c>water</c> / <c>farming</c> fields give the WATER and GROUND values by height, and whose coverages weigh
/// the crops.
/// </summary>
public sealed class ResourceField
{
    /// <summary>
    /// The areas map that gives each cell's BIOME_GROUP; null without one.
    /// </summary>
    readonly BiomeMap? _map;

    /// <summary>
    /// The database the groups and resources records are found in.
    /// </summary>
    readonly GameDatabase _db;

    /// <summary>
    /// The world's rocks; null when unknown.
    /// </summary>
    readonly IResourceNodes? _nodes;

    /// <summary>
    /// The ENVIRONMENT_RESOURCES record of each BIOME_GROUP index (null for none), cached; asked from several threads at once.
    /// </summary>
    readonly ConcurrentDictionary<int, GameRecord?> _resourcesOf = new();

    /// <summary>
    /// How far a mine finds a rock of its resource (<b>Observed</b>, <c>uses_resources</c>: 1500², 2.25e6).
    /// </summary>
    public const float NodeRange = 1500;

    /// <summary>
    /// The MiningResource numbers of the rock resources (<c>world resource mining</c>).
    /// </summary>
    public const int IronResource = 1, StoneResource = 2, CopperResource = 3, CarbonResource = 4;

    /// <summary>
    /// The resources of <paramref name="db"/>'s ground by <paramref name="map"/>, with the rocks of <paramref name="nodes"/> when known.
    /// </summary>
    public ResourceField(GameDatabase db, BiomeMap? map, IResourceNodes? nodes = null)
    {
        this._db = db;
        this._map = map;
        this._nodes = nodes;
    }

    /// <summary>
    /// Whether there is an areas map (without one every value is 0).
    /// </summary>
    public bool HasMap => _map is not null;

    /// <summary>
    /// Whether rocks are known (without them IRON, COPPER and CARBON are 0).
    /// </summary>
    public bool HasNodes => _nodes is not null;

    /// <summary>
    /// The field prefix of a MiningResource (<c>read_stone_n3</c>).
    /// </summary>
    static string Prefix(int resource) => resource switch
    {
        IronResource => "iron",
        StoneResource => "stone",
        CopperResource => "copper",
        CarbonResource => "carbon",
        MachineData.WaterResource => "water",
        MachineData.GroundResource => "farming",
        _ => "",
    };

    /// <summary>
    /// A player building's <c>world resource mining</c> yield at a position (<b>Observed</b>, <c>uses_world_resource_mining</c> ->
    /// <c>uses_resources</c>): WATER and GROUND as <see cref="Value"/>; STONE the coverage noise (<c>Foliage_NoiseHashC</c>: scale <c>stone noise
    /// zoom</c> x 1000, cutoff <c>stone noise cutoff</c>, boost 3 and cap 1, <b>Verified</b> bytes) x <c>stone mult</c>; IRON, COPPER and CARBON the
    /// nearest rock of the resource within <see cref="NodeRange"/>: its own yield x (1 - falloff), falloff = (d² - r²) / (1500² - r²) clamped, r² at
    /// least 625. Nothing (0) without a resources record or a rock; the original's 0.5 for nothing applies to buildings not the player's.
    /// </summary>
    public float Yield(int resource, System.Numerics.Vector3 at)
    {
        if (resource is MachineData.WaterResource or MachineData.GroundResource or StoneResource)
            return FieldYield(resource, at, at);
        if (Resources(at.X, at.Z) is not { } r) return 0;
        if (_nodes is null || Prefix(resource).Length == 0) return 0;
        ResourceNode? best = null;
        float bestD = float.MaxValue;
        foreach (var node in _nodes.Near(resource, at.X, at.Z, NodeRange))
        {
            float d = System.Numerics.Vector3.DistanceSquared(node.Position, at);
            if (d < bestD) (best, bestD) = (node, d);
        }
        const float range2 = NodeRange * NodeRange;
        if (best is not { } n || bestD > range2) return 0;
        float r2 = Math.Min(range2, MathF.Max(625, n.Radius * n.Radius));
        float falloff = Math.Clamp((bestD - r2) / (range2 - r2), 0, 1);
        return NodeYield(resource, n.Position) * (1 - falloff);
    }

    /// <summary>
    /// WATER, GROUND or STONE at <paramref name="at"/> by the resources record of the ground at <paramref name="recordAt"/> (the prospecting map
    /// reads every cell by the spot's record, <b>Verified</b>, <c>FUN_14049cd60</c> passes the group it looked up once). 0 for another resource or
    /// without a record.
    /// </summary>
    public float FieldYield(int resource, System.Numerics.Vector3 at, System.Numerics.Vector3 recordAt)
    {
        if (Resources(recordAt.X, recordAt.Z) is not { } r) return 0;
        if (resource == StoneResource)
        {
            float zoom = r.GetFloat("stone noise zoom") * 1000;
            return World.FoliageNoise.Coverage(at.X, at.Z, zoom, r.GetFloat("stone noise cutoff"), 3) * r.GetFloat("stone mult");
        }

        return resource is MachineData.WaterResource or MachineData.GroundResource ? Value(r, resource, at.Y) : 0;
    }

    /// <summary>
    /// A rock's own yield (its natural site's, <c>FarmBuilding::vfunc_92</c>; <b>Observed</b>, <c>uses_world_resource_mining</c> ->
    /// <c>FUN_140a12ff0</c>): WATER and GROUND as <see cref="Value"/>, STONE the stone noise x <c>stone mult</c> as <see cref="Yield"/>, the others
    /// the resources record's <c>&lt;p&gt; mult</c> where it stands; at least 0.1 (<b>Verified</b>, <c>FUN_14029c670</c>'s natural branch).
    /// </summary>
    public float NodeYield(int resource, System.Numerics.Vector3 at)
    {
        float v;
        if (resource is MachineData.WaterResource or MachineData.GroundResource or StoneResource)
            v = Yield(resource, at);
        else
        {
            string key = Prefix(resource) + " mult";
            v = Resources(at.X, at.Z) is { } r && r.Floats.ContainsKey(key) ? r.GetFloat(key) : 0;
        }
        return MathF.Max(0.1f, v);
    }

    /// <summary>
    /// The BIOME_GROUP record of the areas map's cell at (<paramref name="x"/>, <paramref name="z"/>); null outside the map or without one.
    /// </summary>
    GameRecord? Group(float x, float z)
    {
        if (_map is null) return null;
        var (cx, cz) = World.WeatherAreas.CellOf(x, z);
        int g = _map.GroupOf(cx, cz);
        return g >= 0 ? _db.Find(_map.Groups[g].Id) : null;
    }

    /// <summary>
    /// The ENVIRONMENT_RESOURCES record the BIOME_GROUP of the cell at (<paramref name="x"/>, <paramref name="z"/>) names in <c>resources</c> (cached
    /// per group); null when none.
    /// </summary>
    GameRecord? Resources(float x, float z)
    {
        if (_map is null) return null;
        var (cx, cz) = World.WeatherAreas.CellOf(x, z);
        int g = _map.GroupOf(cx, cz);
        if (_resourcesOf.TryGetValue(g, out var cached)) return cached;
        var record = g >= 0 && _db.Find(_map.Groups[g].Id) is { } group && group.GetReferences("resources") is [var link, ..]
            ? _db.Find(link.TargetStringId)
            : null;
        _resourcesOf[g] = record;
        return record;
    }

    /// <summary>
    /// The WATER or GROUND value at a position (<b>Observed</b>, <c>FUN_140a12ff0</c>): band x <c>&lt;p&gt; mult</c> + <c>&lt;p&gt; min</c>, the band
    /// 1 between the altitude min and max and ramping to 0 over the fade beyond them. 0 without a resources record.
    /// </summary>
    public float Value(int resource, float x, float y, float z) => Resources(x, z) is { } r ? Value(r, resource, y) : 0;

    /// <summary>
    /// The WATER or GROUND value of resources record <paramref name="r"/> at height <paramref name="y"/>; 0 for another resource.
    /// </summary>
    static float Value(GameRecord r, int resource, float y)
    {
        string p = resource == MachineData.WaterResource ? "water" : resource == MachineData.GroundResource ? "farming" : "";
        if (p.Length == 0) return 0;
        float min = r.GetInt(p + " altitude min"), max = r.GetInt(p + " altitude max"), fade = r.GetInt(p + " altitude fade");
        float band;
        if (y >= min && y <= max) band = 1;
        else if (fade <= 0) band = 0;
        else if (y < min) band = Math.Clamp((y - (min - fade)) / fade, 0, 1);
        else band = Math.Clamp(((max + fade) - y) / fade, 0, 1);
        return band * r.GetFloat(p + " mult") + r.GetFloat(p + " min");
    }

    /// <summary>
    /// The farm's crop match C = <c>arid</c> x the arid coverage + <c>green</c> x green + <c>swamp</c> x swamp; 1 when the farm stands in or on a
    /// building, an open roof included (<b>Verified</b>, <c>FUN_1400dfe10</c>: only its isIndoors handle (slot 59) decides, not the farm's
    /// fertility effect 0 nor its outside byte).
    /// </summary>
    public float CropMatch(FarmData farm, float x, float z, bool indoors)
    {
        if (indoors || !HasMap) return 1;   // without an areas map (a bare sandbox) there is no biome to match: engine choice
        if (Resources(x, z) is not { } r) return 0;
        return farm.Arid * r.GetFloat("arid") + farm.Green * r.GetFloat("green") + farm.Swamp * r.GetFloat("swamp");
    }

    /// <summary>
    /// The name of the BIOME_GROUP at a position (null without an areas map) as the mods' text sources show it: what the prospecting window shows
    /// as the zone. Display only.
    /// </summary>
    public string? ZoneName(float x, float z) => Group(x, z)?.ShownName();

    /// <summary>
    /// The crop coverages (<c>green</c>, <c>arid</c>, <c>swamp</c>) of the ground at a position (<b>Observed</b>, the prospecting window's
    /// Environment); all 0 without a resources record.
    /// </summary>
    public (float Green, float Arid, float Swamp) Coverage(float x, float z) =>
        Resources(x, z) is { } r ? (r.GetFloat("green"), r.GetFloat("arid"), r.GetFloat("swamp")) : default;

    /// <summary>
    /// The biome group's <c>farm water usage</c> (1 without a group).
    /// </summary>
    public float WaterUsage(float x, float z) =>
        Group(x, z) is { } g && g.Floats.ContainsKey("farm water usage") ? g.GetFloat("farm water usage") : 1;
}