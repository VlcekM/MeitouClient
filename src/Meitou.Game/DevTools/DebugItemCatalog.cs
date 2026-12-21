using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Combat;

namespace Meitou.Game.DevTools;

/// <summary>
/// One item record the debug menu's item picker offers: its string id, name, record type, category (by record type) and sub-category (by the
/// record's own data: a weapon's skill category, an armour's slot, an item's function, a limb's slot, a blueprint's research category; empty for
/// none).
/// </summary>
sealed record DebugItemEntry(string Id, string Name, FcsRecordType Type, string Group, string Sub)
{
    /// <summary>
    /// Whether the item takes a quality (<see cref="DebugGiveItem.QualityTypes"/>).
    /// </summary>
    public bool HasQuality => DebugGiveItem.QualityTypes.Contains(Type);
}

/// <summary>
/// One quality the picker offers for an item: its label and the <see cref="DebugPlaceItem.Quality"/> (0 to 100) that gives it; a weapon model
/// also names its maker and model (<see cref="DebugPlaceItem.Exact"/>), which the quality alone cannot say.
/// </summary>
sealed record DebugItemQuality(string Label, int Quality, DebugWeaponGrade? Exact = null);

/// <summary>
/// The item records of the game data for the debug menu's item picker (docs/game/ui-input.md "Debug menu"), grouped by record type and then by the
/// record's own category field (docs/formats/fcs-mod.md "Item categories"), and the qualities each kind of item can be placed at. A record a
/// code mod gave a category of its own (<see cref="Modding.ModContext.AddItemPickerCategory"/>, read from <paramref name="mods"/> when the
/// entries are made) stands under that instead.
/// </summary>
sealed class DebugItemCatalog(Func<Modding.ModObjects?> mods)
{
    #region Categories

    /// <summary>
    /// The categories in the order shown, by the record types they hold. Blueprints come from <see cref="FcsRecordType.Research"/> because no
    /// <see cref="FcsRecordType.Blueprint"/> record exists in the data (<see cref="Simulation.Items.ItemFactory.Blueprint"/>).
    /// </summary>
    static readonly (string Group, FcsRecordType Type)[] Groups =
    [
        ("Weapons", FcsRecordType.Weapon), ("Crossbows", FcsRecordType.Crossbow), ("Armour", FcsRecordType.Armour),
        ("Items", FcsRecordType.Item), ("Containers", FcsRecordType.Container), ("Limb replacements", FcsRecordType.LimbReplacement),
        ("Blueprints", FcsRecordType.Research), ("Maps", FcsRecordType.MapItem),
    ];

    /// <summary>
    /// The record types offered by the picker (<see cref="Groups"/>).
    /// </summary>
    static readonly HashSet<FcsRecordType> GroupTypes = [.. Groups.Select(g => g.Type)];

    /// <summary>
    /// The <c>item function</c> of blueprint ITEMs (<c>BLUEPRINT_ITEM</c> look-templates, plus standalone research items such as Engineering
    /// Research).
    /// </summary>
    const int BlueprintItemFunction = 11;

    /// <summary>
    /// Blank blueprint look-template ITEMs used by <see cref="Simulation.Items.ItemFactory.Blueprint"/> and
    /// <see cref="GameDatabase.AddGearBlueprints"/>; every <see cref="FcsRecordType.Research"/> record's <c>blueprint item</c> target is added to
    /// this set in <see cref="BlueprintTemplates"/>.
    /// </summary>
    static readonly string[] BaseBlueprintTemplates = ["BLUEPRINT_ITEM", "BLUEPRINT_ITEM_ARMOUR", "BLUEPRINT_ITEM_GEAR"];

    /// <summary>
    /// The template RESEARCH record copied by <see cref="GameDatabase.AddGearBlueprints"/>, excluded from the blueprint list.
    /// </summary>
    const string ResearchTemplateId = "RESEARCH_TEMPLATE";

    /// <summary>
    /// The item function names (<c>ItemFunction</c> of the FCS editor), by value; one that is not listed is "Other".
    /// </summary>
    static readonly string[] FunctionNames =
    [
        "Other", "First aid", "Splint kits", "Food", "Containers", "Weapons", "Clothing", "Other", "Narcotics", "Tools", "Other", "Blueprints",
        "Robot repair", "Books", "Money", "Raw food", "Ammunition", "Severed limbs",
    ];

    /// <summary>
    /// The weapon skill category names (<c>WeaponCategory</c> of the FCS editor), by value 0 to 8; 9 to 20 are creature attacks.
    /// </summary>
    static readonly string[] WeaponCategoryNames =
        ["Katanas", "Sabres", "Blunt", "Heavy weapons", "Hackers", "Unarmed", "Bows", "Turrets", "Polearms"];

    /// <summary>
    /// The limb replacement slot names, from <c>LimbSlot</c> 50.
    /// </summary>
    static readonly string[] LimbNames = ["Left arm", "Right arm", "Left leg", "Right leg"];

    /// <summary>
    /// The sub-category of a record: empty for the types that have none.
    /// </summary>
    static string SubOf(GameRecord r) => r.Type switch
    {
        FcsRecordType.Weapon => WeaponCategoryName(r.GetInt("skill category")),
        FcsRecordType.Armour => ArmourSlotName(r.GetInt("slot", (int)AttachSlot.Body)),
        FcsRecordType.Item => FunctionName(r.GetInt("item function")),
        FcsRecordType.LimbReplacement => LimbName(r.GetInt("slot")),
        FcsRecordType.Research => ResearchCategoryName(r.GetString("category")),
        _ => "",
    };

    /// <summary>
    /// A weapon skill category's name.
    /// </summary>
    static string WeaponCategoryName(int category) => category switch
    {
        >= 0 and < 9 => WeaponCategoryNames[category],
        >= 9 and < 21 => "Creature attacks",
        _ => "Other",
    };

    /// <summary>
    /// An armour slot's name ("Other" for none).
    /// </summary>
    static string ArmourSlotName(int slot) => (AttachSlot)slot switch
    {
        AttachSlot.None => "Other",
        var named when Enum.IsDefined(named) => named.ToString(),
        _ => "Other",
    };

    /// <summary>
    /// An item function's name.
    /// </summary>
    static string FunctionName(int function) => function >= 0 && function < FunctionNames.Length ? FunctionNames[function] : "Other";

    /// <summary>
    /// A limb replacement slot's name.
    /// </summary>
    static string LimbName(int slot) => slot is >= 50 and < 54 ? LimbNames[slot - 50] : "Other";

    /// <summary>
    /// A research record's category name ("Other" when blank).
    /// </summary>
    static string ResearchCategoryName(string category) => category.Trim() is { Length: > 0 } name ? name : "Other";

    /// <summary>
    /// The string ids of blank blueprint look-template ITEMs in <paramref name="db"/>: <see cref="BaseBlueprintTemplates"/> plus every
    /// <c>blueprint item</c> target referenced by a <see cref="FcsRecordType.Research"/> record, so standalone items that share
    /// <see cref="BlueprintItemFunction"/> (such as Engineering Research) remain offered.
    /// </summary>
    static HashSet<string> BlueprintTemplates(GameDatabase db)
    {
        var templates = new HashSet<string>(BaseBlueprintTemplates, StringComparer.Ordinal);
        foreach (var research in db.OfType(FcsRecordType.Research))
            foreach (var r in research.GetReferences("blueprint item"))
                templates.Add(r.TargetStringId);
        return templates;
    }

    /// <summary>
    /// Whether <paramref name="r"/> is offered by the picker: one of <see cref="GroupTypes"/> with a name, leaving out
    /// <see cref="ResearchTemplateId"/> and blank blueprint look-template ITEMs (<paramref name="blueprintTemplates"/>).
    /// </summary>
    static bool Include(GameRecord r, HashSet<string> blueprintTemplates)
    {
        if (r.Name.Length == 0 || !GroupTypes.Contains(r.Type)) return false;
        if (r.Type == FcsRecordType.Research) return r.StringId != ResearchTemplateId;
        if (r.Type == FcsRecordType.Item && r.GetInt("item function") == BlueprintItemFunction
            && blueprintTemplates.Contains(r.StringId))
        {
            return false;
        }

        return true;
    }

    #endregion

    #region Entries

    /// <summary>
    /// The game data the entries were made from; the entries are made again for another database.
    /// </summary>
    GameDatabase? _database;

    /// <summary>
    /// Every item record with a name, by name then id.
    /// </summary>
    List<DebugItemEntry> _entries = [];

    /// <summary>
    /// The category names in the order shown, as of the last <see cref="Entries"/>: the game's, then the mods' own.
    /// </summary>
    List<string> _groupNames = [.. Groups.Select(g => g.Group)];

    /// <summary>
    /// The entries by string id.
    /// </summary>
    Dictionary<string, DebugItemEntry> _byId = [];

    /// <summary>
    /// The item entries of <paramref name="db"/>, sorted by name; made once per database.
    /// </summary>
    public IReadOnlyList<DebugItemEntry> Entries(GameDatabase db)
    {
        if (ReferenceEquals(_database, db)) return _entries;

        _database = db;
        var given = mods()?.ItemCategories();
        var blueprintTemplates = BlueprintTemplates(db);
        _groupNames = [.. Groups.Select(g => g.Group).Concat(mods()?.ItemCategoryNames() ?? []).Distinct(StringComparer.Ordinal)];
        _entries = [.. db.Records.Values
            .Where(r => Include(r, blueprintTemplates))
            .Select(r => EntryOf(r, given))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Id, StringComparer.Ordinal)];
        _byId = _entries.ToDictionary(e => e.Id);
        return _entries;
    }

    /// <summary>
    /// The entry of record <paramref name="r"/>: under the category a code mod gave it (<paramref name="given"/>), else the game's grouping.
    /// </summary>
    static DebugItemEntry EntryOf(GameRecord r, Dictionary<string, (string Category, string Sub)>? given) =>
        given is not null && given.TryGetValue(r.StringId, out var own)
            ? new DebugItemEntry(r.StringId, r.Name, r.Type, own.Category, own.Sub)
            : new DebugItemEntry(r.StringId, r.Name, r.Type, GroupOf(r.Type), SubOf(r));

    /// <summary>
    /// The entry of a string id; null when there is none.
    /// </summary>
    public DebugItemEntry? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>
    /// The sub-categories of <paramref name="group"/> that hold items, by name with "Other" last; none for a group without any.
    /// </summary>
    public IReadOnlyList<string> Subs(GameDatabase db, string group) =>
    [
        .. Entries(db)
            .Where(e => e.Group == group && e.Sub.Length > 0)
            .Select(e => e.Sub)
            .Distinct()
            .OrderBy(s => s == "Other")
            .ThenBy(s => s, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// The entries of <paramref name="group"/> (of its sub-category <paramref name="sub"/> when given), by name.
    /// </summary>
    public IEnumerable<DebugItemEntry> InCategory(GameDatabase db, string group, string? sub) =>
        Entries(db).Where(e => e.Group == group && (sub is null || e.Sub == sub));

    /// <summary>
    /// The entries whose name holds <paramref name="text"/> (any part, ignoring case), by name.
    /// </summary>
    public IEnumerable<DebugItemEntry> Matching(GameDatabase db, string text) =>
        Entries(db).Where(e => e.Name.Contains(text, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The category names of <paramref name="db"/>'s entries in the order shown.
    /// </summary>
    public IReadOnlyList<string> GroupNames(GameDatabase db)
    {
        Entries(db);
        return _groupNames;
    }

    /// <summary>
    /// The category name of a record type.
    /// </summary>
    static string GroupOf(FcsRecordType type) => Groups.First(g => g.Type == type).Group;

    #endregion

    #region Qualities

    /// <summary>
    /// The qualities of a crafted piece, by grade: the grade names of <see cref="ArmourTooltip.GradeNames"/>, at its grade's quality.
    /// </summary>
    static IEnumerable<DebugItemQuality> CraftGrades() =>
        ArmourTooltip.GradeNames.Select((name, i) => new DebugItemQuality(
            $"{name}  (quality {ArmourTooltip.GradeQualities[i]})", ArmourTooltip.GradeQualities[i]));

    /// <summary>
    /// The qualities an item can be placed at, lowest first: every weapon model of every maker for a weapon, the six grades for armour, crossbows
    /// and limbs; none for an item without a quality, or a weapon with no models in the data.
    /// </summary>
    public IReadOnlyList<DebugItemQuality> Qualities(DebugItemEntry entry, GameDatabase db)
    {
        if (!entry.HasQuality) return [];

        return entry.Type == FcsRecordType.Weapon ? [.. WeaponModels(db)] : [.. CraftGrades()];
    }

    /// <summary>
    /// The weapon models any WEAPON_MANUFACTURER lists (<c>weapon models</c>, value 0 the level), each once, with the first maker that lists it (the
    /// player's own first), by level then name. A model of level 0 (the creatures' own) is left out. Includes the models only other makers have, such
    /// as Rebirth's Meitou grade (level 100), which the player's maker lacks.
    /// </summary>
    static IEnumerable<(string Maker, string Model, string Name, int Level)> Models(GameDatabase db)
    {
        var models = new Dictionary<string, (string Maker, string Name, int Level)>();
        var makers = db.Records.Values.Where(r => r.Type == FcsRecordType.WeaponManufacturer).OrderBy(r => r.StringId != CraftBench.PlayerWeapons);
        foreach (var maker in makers)
        {
            foreach (var reference in maker.GetReferences("weapon models"))
            {
                if (reference.Values.Value0 < 1 || db.Find(reference.TargetStringId) is not { } model) continue;

                models.TryAdd(model.StringId, (maker.StringId, model.Name, reference.Values.Value0));
            }
        }

        return models
            .OrderBy(m => m.Value.Level)
            .ThenBy(m => m.Value.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => (m.Value.Maker, m.Key, m.Value.Name, m.Value.Level));
    }

    /// <summary>
    /// The weapon models of <see cref="Models"/> as the qualities a weapon can be placed at.
    /// </summary>
    static IEnumerable<DebugItemQuality> WeaponModels(GameDatabase db) =>
        Models(db).Select(m => new DebugItemQuality($"{m.Name}  (level {m.Level})", m.Level, new DebugWeaponGrade(m.Maker, m.Model, m.Level)));

    #endregion
}
