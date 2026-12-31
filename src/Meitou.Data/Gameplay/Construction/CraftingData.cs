using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Combat;
using Meitou.Localisation;

namespace Meitou.Data.Gameplay.Construction;

/// <summary>
/// The crafts lists of a BUILDING_FUNCTIONALITY (fcs.def, <b>Verified</b>): what kind of record a bench makes.
/// </summary>
public enum CraftKind : byte
{
    /// <summary>
    /// <c>item crafts</c>: ITEMs.
    /// </summary>
    Item,
    /// <summary>
    /// <c>armour crafts</c>: ARMOURs.
    /// </summary>
    Armour,
    /// <summary>
    /// <c>weapon crafts</c>: weapon models, each offered for the weapon types unlocked by research.
    /// </summary>
    Weapon,
    /// <summary>
    /// <c>crossbow crafts</c>: CROSSBOWs.
    /// </summary>
    Crossbow,
    /// <summary>
    /// <c>backpack crafts</c>: CONTAINERs.
    /// </summary>
    Backpack,
    /// <summary>
    /// <c>robotics crafts</c>: LIMB_REPLACEMENTs.
    /// </summary>
    Robotics
}

/// <summary>
/// Something a crafting bench can queue (docs/game/buildings-production.md "Crafting"): the record made, for a weapon the MATERIAL_SPECS_WEAPON model
/// and its level (the <c>PLAYER_WEAPONS</c> manufacturer's <c>weapon models</c> val0), and how many finished items the bench output holds (<c>item
/// crafts</c> val0; 1 for the others, engine choice).
/// </summary>
public sealed record CraftOption(CraftKind Kind, string Item, string? Model, int Level, int Store)
{
    /// <summary>
    /// The queue's key: the item, and for a weapon its model.
    /// </summary>
    public string Key => Model is null ? Item : Item + "|" + Model;
}

/// <summary>
/// The input an item being crafted draws: the ITEM and the units per crafted item.
/// </summary>
public readonly record struct CraftInput(string Item, float PerItem);

/// <summary>
/// A craft's cost and time, computed when it starts (<b>Observed</b>, <c>FUN_1402b5ca0</c> and <c>CraftingBuilding::vfunc_182</c>).
/// </summary>
public sealed record CraftRecipe(CraftOption Option, string Name, float Hours, IReadOnlyList<CraftInput> Inputs, float Quality)
{
    /// <summary>
    /// <see cref="Name"/> as the mods' text sources show it (<see cref="ShownText.Record"/>): the item's record name, then for a weapon ", " and its
    /// model's (<see cref="CraftBench.RowName"/>). Display only: the ITEMS and QUEUE rows.
    /// </summary>
    public string ShownName(GameDatabase db)
    {
        if (!ShownText.Any || db.Find(Option.Item) is not { } item) return Name;

        string? model = Option.Model is { } id && db.Find(id) is { } spec ? spec.ShownName() : null;
        return CraftBench.RowName(item.ShownName(), model);
    }

    /// <summary>
    /// The made item's own name, as the mods' text sources show it: its record's, for a weapon the WEAPON type's without the model (the item's
    /// name and record, <c>FUN_1400d3ce0</c> / <c>FUN_1400d1d70</c>). The bench's <c>Crafting:</c> line, <c>CraftingName</c> and <c>OutputText</c>.
    /// </summary>
    public string ItemName(GameDatabase db) => db.Find(Option.Item) is { } item ? item.ShownName() : Option.Item;
}

/// <summary>
/// A crafting bench (function 10, <c>CraftingBuilding</c>; docs/game/buildings-production.md "Crafting"): its crafts lists, the <c>tech level</c>,
/// its input sections (<c>consumes</c>) and whether they override the items' own ingredients.
/// </summary>
public sealed record CraftBench
{
    /// <summary>
    /// The WEAPON_MANUFACTURER that supplies the smith's model levels.
    /// </summary>
    public const string PlayerWeapons = "PLAYER_WEAPONS";

    /// <summary>
    /// The BUILDING_FUNCTIONALITY <c>function</c> of a crafting bench.
    /// </summary>
    public const int CraftingFunction = 10;

    /// <summary>
    /// The Fabrics item, which armour draws at <c>fabrics amount</c> of its main material (<b>Verified</b>: the id is hard-coded in
    /// <c>CraftingBuilding::setProductionItem</c>, vtable slot 182).
    /// </summary>
    public const string Fabrics = "584-gamedata.base";

    /// <summary>
    /// The model a weapon critical gives when no model of <see cref="PlayerWeapons"/> is above the level it starts from, Rusted Junk in the base game
    /// (<b>Verified</b>: the id is hard-coded in <c>FUN_1402bb2b0</c>).
    /// </summary>
    public const string CriticalFallbackModel = "913-gamedata.base";

    /// <summary>
    /// The armour qualities by crafting tier (<b>Verified</b>, the jump table of <c>FUN_14082e6b0</c>): prototype to masterwork.
    /// </summary>
    public static readonly int[] ArmourQualities = [5, 20, 40, 60, 80, 95];

    /// <summary>
    /// What the bench can queue, in list order (<c>item crafts</c>, <c>armour crafts</c>, <c>crossbow crafts</c>, <c>backpack crafts</c>, <c>robotics
    /// crafts</c>, then the weapons).
    /// </summary>
    public IReadOnlyList<CraftOption> Options { get; init; } = [];

    /// <summary>
    /// Every <c>weapon models</c> entry of <see cref="PlayerWeapons"/> in list order, whatever the bench lists or research has enabled: where a
    /// weapon critical picks its model (<see cref="CriticalModel"/>). Empty on a bench without <c>weapon crafts</c>.
    /// </summary>
    public IReadOnlyList<WeaponModelEntry> MakerModels { get; init; } = [];

    /// <summary>
    /// <c>tech level</c> (0 is read as 100). It limits no craft: the original's bench stores it (<c>+0x490</c>, <c>FUN_1402b9aa0</c>) and never reads
    /// it (<b>Verified</b>, disassembly), so a mod's bench makes models above it (#3956).
    /// </summary>
    public int TechLevel { get; init; } = 100;

    /// <summary>
    /// <c>overrides ingredients</c>: the bench's own input sections replace the items' <c>ingredients</c>.
    /// </summary>
    public bool OverridesIngredients { get; init; }

    /// <summary>
    /// The <c>out</c> section's width in cells (<b>Verified</b>, <c>FUN_1402b9aa0</c>): the widest <c>inventory footprint width</c> of what the
    /// bench's lists name, with <c>weapon crafts</c> of every WEAPON too; at least 1.
    /// </summary>
    public int OutputWidth { get; init; } = 1;

    /// <summary>
    /// The <c>out</c> section's height in cells: the tallest <c>inventory footprint height</c>, as <see cref="OutputWidth"/>.
    /// </summary>
    public int OutputHeight { get; init; } = 1;

    /// <summary>
    /// Whether the input sections start with the first record's items and take each item's footprint (every record draws the same items); otherwise
    /// they start with none and are <see cref="InputWidth"/> x <see cref="InputHeight"/>.
    /// </summary>
    public bool PresetInputs { get; init; } = true;

    /// <summary>
    /// The width in cells of a bench's input sections when not <see cref="PresetInputs"/>: the widest footprint of all the items its records draw.
    /// </summary>
    public int InputWidth { get; init; } = 1;

    /// <summary>
    /// The height in cells of the input sections, as <see cref="InputWidth"/>.
    /// </summary>
    public int InputHeight { get; init; } = 1;

    /// <summary>
    /// How many input sections the original bench has (<b>Verified</b>, <c>FUN_1402b9aa0</c>): min(the largest count its records draw, 2), at
    /// least 1. Armour takes Fabrics at <c>fabrics amount</c> only on a bench with 2 (<see cref="Recipe"/>).
    /// </summary>
    public int Sections { get; init; } = 1;

    /// <summary>
    /// The bench of BUILDING_FUNCTIONALITY <paramref name="function"/>, null when its <c>function</c> is not <see cref="CraftingFunction"/>: every
    /// listed record the database has, the candidate weapon recipes and the tech level.
    /// </summary>
    public static CraftBench? From(GameDatabase db, GameRecord function)
    {
        if (function.GetInt("function", -1) != CraftingFunction) return null;
        var options = new List<CraftOption>();
        void List(string field, CraftKind kind)
        {
            foreach (var r in function.GetReferences(field))
                if (db.Find(r.TargetStringId) is not null)
                    options.Add(new CraftOption(kind, r.TargetStringId, null, 0, kind == CraftKind.Item ? Math.Max(1, r.Values.Value0) : 1));
        }
        List("item crafts", CraftKind.Item);
        List("armour crafts", CraftKind.Armour);
        List("crossbow crafts", CraftKind.Crossbow);
        List("backpack crafts", CraftKind.Backpack);
        List("robotics crafts", CraftKind.Robotics);

        var makerModels = AddWeapons(db, function, options);
        int tech = function.GetInt("tech level");
        bool overrides = function.GetBool("overrides ingredients");
        var made = Made(db, function);
        var (width, height) = Footprint(made);
        var inputs = InputSections(db, function, made, overrides);
        return new CraftBench
        {
            Options = options,
            MakerModels = makerModels,
            TechLevel = tech > 0 ? tech : 100,
            OverridesIngredients = overrides,
            OutputWidth = width,
            OutputHeight = height,
            PresetInputs = inputs.Preset,
            InputWidth = inputs.Width,
            InputHeight = inputs.Height,
            Sections = inputs.Sections,
        };
    }

    /// <summary>
    /// Adds candidate recipes for the bench's models and returns the manufacturer's full model list for critical crafts. Research can unlock types
    /// absent from the manufacturer (#2112). Keep its existing options as well so saved queues can still bind their recipes.
    /// </summary>
    static IReadOnlyList<WeaponModelEntry> AddWeapons(GameDatabase db, GameRecord function, List<CraftOption> options)
    {
        var models = function.GetReferences("weapon crafts").Select(r => r.TargetStringId).ToHashSet(StringComparer.Ordinal);
        if (models.Count == 0 || db.Find(PlayerWeapons) is not { } maker) return [];

        var makerModels = maker.GetReferences("weapon models")
            .Select(m => new WeaponModelEntry(m.TargetStringId, m.Values.Value0, m.Values.Value1)).ToList();
        var levels = makerModels.Where(m => models.Contains(m.ModelStringId)).OrderBy(m => m.Level).ToList();
        if (levels.Count == 0) return makerModels;

        var learned = db.OfType(FcsRecordType.Research).SelectMany(r => r.GetReferences("enable weapon type"));
        var types = maker.GetReferences("weapon types").Concat(learned).Select(r => r.TargetStringId).Distinct(StringComparer.Ordinal);
        foreach (string type in types)
        {
            if (db.Find(type)?.Type != FcsRecordType.Weapon) continue;

            foreach (var model in levels)
                options.Add(new CraftOption(CraftKind.Weapon, type, model.ModelStringId, model.Level, 1));
        }

        return makerModels;
    }

    /// <summary>
    /// The records of <paramref name="function"/>'s crafts lists; a bench with <c>weapon crafts</c> counts every WEAPON of the database, not only the
    /// ones it can make.
    /// </summary>
    static List<GameRecord> Made(GameDatabase db, GameRecord function)
    {
        string[] lists = ["item crafts", "armour crafts", "crossbow crafts", "backpack crafts", "robotics crafts"];
        var made = lists
            .SelectMany(list => function.GetReferences(list))
            .Select(r => db.Find(r.TargetStringId))
            .OfType<GameRecord>();
        if (function.GetReferences("weapon crafts").Count > 0) made = made.Concat(db.OfType(FcsRecordType.Weapon));
        return [.. made];
    }

    /// <summary>
    /// The largest footprint width and height, each on its own, of <paramref name="records"/>; at least 1 x 1.
    /// </summary>
    static (int Width, int Height) Footprint(IEnumerable<GameRecord> records)
    {
        int width = 1, height = 1;

        foreach (var record in records)
        {
            width = Math.Max(width, record.GetInt("inventory footprint width"));
            height = Math.Max(height, record.GetInt("inventory footprint height"));
        }

        return (width, height);
    }

    /// <summary>
    /// The input sections (<b>Verified</b>, the bench constructor <c>FUN_1402b9aa0</c>): each made record draws its <c>ingredients</c>, or the bench's
    /// <c>consumes</c> when it has none or the bench overrides them. The bench has min(largest count, 2) sections (at least 1); they start with the
    /// first record's items only when every record draws that many and all draw the same ones; otherwise every section is as large as the largest
    /// footprint (width and height each on its own) of all the drawn items.
    /// </summary>
    static (bool Preset, int Width, int Height, int Sections) InputSections(GameDatabase db, GameRecord function, List<GameRecord> made, bool overrides)
    {
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        int most = 0, least = 10;
        bool consumes = false;

        foreach (var record in made)
        {
            var ingredients = record.GetReferences("ingredients");
            if (ingredients.Count < 1 || overrides)
            {
                consumes = true;
                continue;
            }

            foreach (var i in ingredients) drawn.Add(i.TargetStringId);
            most = Math.Max(most, ingredients.Count);
            least = Math.Min(least, ingredients.Count);
        }

        if (consumes)
        {
            var list = function.GetReferences("consumes");
            foreach (var c in list) drawn.Add(c.TargetStringId);
            most = Math.Max(most, list.Count);
            least = Math.Min(least, list.Count);
        }

        int sections = Math.Max(1, Math.Min(most, 2));
        var (width, height) = Footprint(drawn.Select(db.Find).OfType<GameRecord>());
        return (least == sections && drawn.Count == sections, width, height, sections);
    }

    /// <summary>
    /// The armour quality a crafter of <paramref name="skill"/> makes (<b>Verified</b>, <c>FUN_14082e6b0</c>): tier 1 from 20, 2 from 40, 3 from 60,
    /// 4 from 80, one more on a critical, capped at 5, and the tier's quality.
    /// </summary>
    public static int ArmourQuality(float skill, bool critical)
    {
        int s = (int)skill, tier = s > 79 ? 4 : s > 59 ? 3 : s > 39 ? 2 : s > 19 ? 1 : 0;
        if (critical && tier < 5) tier++;
        return ArmourQualities[tier];
    }

    /// <summary>
    /// The model a weapon critical makes (<b>Verified</b>, <c>FUN_1402bcac0</c> -> <c>FUN_1402bb2b0</c>, decompile): of <see cref="MakerModels"/>, the
    /// lowest level above the smaller of the queued weapon's <paramref name="level"/> and the int <paramref name="skill"/> (the first listed of equal
    /// levels), whatever the bench lists or research has enabled; with none above, <see cref="CriticalFallbackModel"/>. A Mk II (55) from a smith above
    /// 55 comes out a Mk III (60); an Edge Type 3 (80, the base game's highest) comes out Rusted Junk.
    /// </summary>
    public WeaponModelEntry CriticalModel(int level, float skill)
    {
        int from = Math.Min(level, (int)skill);
        WeaponModelEntry? best = null;
        foreach (var model in MakerModels)
            if (model.Level > from && (best is null || model.Level < best.Value.Level)) best = model;

        if (best is { } found) return found;
        return MakerModels.FirstOrDefault(m => m.ModelStringId == CriticalFallbackModel, new WeaponModelEntry(CriticalFallbackModel, 0, 0));
    }

    /// <summary>
    /// The chance of a critical (one tier or model better; <b>Observed</b>, <c>FUN_1402b5900</c>): (skill - threshold) / 50, nothing below 0. Armour
    /// smiths' threshold is the floor of their skill's tier (80, 60, 40, 20, else 5); for the other benches it is the item's level.
    /// </summary>
    public static float CriticalChance(float skill, int stat, int level)
    {
        float threshold = stat is 8 or 38 ? (skill >= 80 ? 80 : skill >= 60 ? 60 : skill >= 40 ? 40 : skill >= 20 ? 20 : 5) : level;
        return skill - threshold < 0 ? 0 : Math.Clamp((skill - threshold) / 50f, 0, 1);
    }

    /// <summary>
    /// A craft's ITEMS and QUEUE row text (<b>Verified</b>, <c>FUN_1402be110</c> and <c>FUN_1402b5ca0</c>, and the original's Craft tab): the item's
    /// record name, for a weapon then ", " and its model's name ("Flesh Cleaver, Refitted Blade").
    /// </summary>
    public static string RowName(string item, string? model) => model is null ? item : item + ", " + model;

    /// <summary>
    /// The block of the ITEMS list a kind's rows stand in (<b>Verified</b>, <c>FUN_1402bbd20</c>, decompile): the weapons first, then the
    /// <c>item crafts</c>, <c>armour crafts</c>, <c>crossbow crafts</c>, <c>backpack crafts</c> and <c>robotics crafts</c>.
    /// </summary>
    public static int ListBlock(CraftKind kind) => kind switch
    {
        CraftKind.Weapon => 0,
        CraftKind.Item => 1,
        CraftKind.Armour => 2,
        CraftKind.Crossbow => 3,
        CraftKind.Backpack => 4,
        _ => 5,
    };

    /// <summary>
    /// The craft's inputs and hours (<b>Verified</b>, decompile of <c>setProductionItem</c> <c>FUN_1402bb470</c>, vtable slot 182): the first
    /// <see cref="Sections"/> <c>ingredients</c> entries at v0 / 100 per item (the bench's <c>consumes</c> at v1 / 100 when the bench overrides
    /// ingredients or the item has none), times the item's material cost (a weapon's <c>material cost</c>, else 1); armour draws the same items, each
    /// at its <c>total coverage</c> / 100 whatever the list's value, Fabrics at that times <c>fabrics amount</c> on a bench of 2 sections. Hours: an
    /// ITEM's <c>production time</c>, a crossbow's or robotic limb's <c>craft time hrs</c> / P, a weapon's clamp(q^2 x 100 x <c>value</c> / 300 x 2 / P, 2, 32) at q = its
    /// level / 100 (<c>FUN_1402b76f0</c>), armour's below; a container's 4 (the field default, engine reading).
    /// </summary>
    public CraftRecipe Recipe(GameDatabase db, GameConstants constants, CraftOption option, IReadOnlyList<RecipeInput> consumes)
    {
        var record = db.Find(option.Item);
        string name = RowName(record?.Name ?? option.Item, option.Model is { } model ? db.Find(model)?.Name : null);
        float p = constants.ProductionSpeed > 0 ? constants.ProductionSpeed : 2;
        float quality = option.Kind == CraftKind.Weapon ? option.Level : option.Kind == CraftKind.Armour ? ArmourQuality(50, false) : 0;
        float hours = option.Kind switch
        {
            CraftKind.Item => record?.GetInt("production time", 4) ?? 4,
            CraftKind.Crossbow or CraftKind.Robotics => (record?.GetFloat("craft time hrs", option.Kind == CraftKind.Crossbow ? 20 : 10) ?? 10) / p,
            CraftKind.Weapon => Math.Clamp(
                option.Level / 100f * (option.Level / 100f) * 100 * ((record?.GetInt("value") ?? 0) / 300f) * 2 / p, 2, 32),
            CraftKind.Armour => ArmourHours(record, quality / 100f),
            _ => 4,
        };
        float cost = option.Kind == CraftKind.Weapon ? record?.GetInt("material cost", 4) ?? 4 : 1;
        var inputs = Drawn(record, consumes, cost);
        if (option.Kind == CraftKind.Armour) inputs = ArmourAmounts(record, inputs);
        return new CraftRecipe(option, name, hours, inputs, quality);
    }

    /// <summary>
    /// The items a craft draws and their amounts per item: the record's <c>ingredients</c> at v0 / 100, or the bench's <c>consumes</c> at v1 / 100 when
    /// the bench overrides ingredients or the record has none, times <paramref name="cost"/>. Section k takes entry k, so entries past the bench's
    /// <see cref="Sections"/> are never charged (<b>Verified</b>, <c>FUN_1402bb470</c>).
    /// </summary>
    List<CraftInput> Drawn(GameRecord? record, IReadOnlyList<RecipeInput> consumes, float cost)
    {
        var ingredients = record?.GetReferences("ingredients") ?? [];
        if (OverridesIngredients || ingredients.Count == 0)
            return [.. consumes.Take(Sections).Select(c => new CraftInput(c.Item, c.Rate * cost))];

        return [.. ingredients.Take(Sections).Select(i => new CraftInput(i.TargetStringId, i.Values.Value0 * 0.01f * cost))];
    }

    /// <summary>
    /// Armour's amounts (<b>Verified</b>, <c>FUN_1402bb470</c> after it picks the items): every drawn item at <c>total coverage</c> / 100 per item,
    /// Fabrics at that times <c>fabrics amount</c> when the bench has 2 sections; the items stay the ones <see cref="Drawn"/> picked.
    /// </summary>
    List<CraftInput> ArmourAmounts(GameRecord? armour, List<CraftInput> drawn)
    {
        float coverage = TotalCoverage(armour) * 0.01f;
        float fabrics = armour?.GetFloat("fabrics amount", 0.2f) ?? 0.2f;
        return [.. drawn.Select(i => i with { PerItem = i.Item == Fabrics && Sections > 1 ? coverage * fabrics : coverage })];
    }

    /// <summary>
    /// An armour's <c>total coverage</c> (<b>Observed</b>, <c>FUN_14082fd80</c>): the sum of its <c>part coverage</c> v0, the chest
    /// (<c>101-gamedata.quack</c>) x 1.5 truncated; 100 when that is 0.
    /// </summary>
    public static int TotalCoverage(GameRecord? armour)
    {
        int total = 0;
        foreach (var part in armour?.GetReferences("part coverage") ?? [])
            total += part.TargetStringId == "101-gamedata.quack" ? (int)(part.Values.Value0 * 1.5) : part.Values.Value0;
        return total == 0 ? 100 : total;
    }

    /// <summary>
    /// Armour hours (<b>Verified</b>, the ARMOUR constructor <c>FUN_140898e90</c>, disassembly and the original's Craft tab): 3 for a piece without
    /// <c>part coverage</c> (most clothes), else <see cref="CoveredHours"/>; chain (material type 2) x 2 either way.
    /// </summary>
    static float ArmourHours(GameRecord? armour, float q)
    {
        if (armour is null) return 3;

        float hours = armour.GetReferences("part coverage").Count > 0 ? CoveredHours(armour, q) : 3;
        if (armour.GetInt("material type") == 2) hours *= 2;
        return hours;
    }

    /// <summary>
    /// The hours of armour that covers something, before the chain factor: <c>total coverage</c> / 100 x lerp(q, 1, 5), at least 1; hats x 0.6,
    /// leggings x 0.45, shirts x 3, boots x 0.5.
    /// </summary>
    static float CoveredHours(GameRecord armour, float q)
    {
        float hours = MathF.Max(1, TotalCoverage(armour) * 0.01f * (1 + 4 * q));
        return hours * armour.GetInt("slot", 5) switch { 3 => 0.6f, 6 => 0.45f, 8 => 3, 9 => 0.5f, _ => 1 };
    }
}
