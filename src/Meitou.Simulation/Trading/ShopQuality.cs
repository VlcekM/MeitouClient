using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Economy;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Trading;

/// <summary>
/// Quality tier rules for player shop counter buy orders and market listings: maps weapons, armour, crossbows, and robotic limbs onto Kenshi's six
/// quality grades (<c>0..5</c>), matches candidate items against a minimum or exact grade requirement, and formats display labels.
/// </summary>
public static class ShopQuality
{
    /// <summary>
    /// Representative weapon model levels for grades <c>0..5</c> (<see cref="WeaponGrade"/>), used when estimating default item value from a grade.
    /// </summary>
    static readonly int[] WeaponGradeLevels = [10, 25, 43, 58, 73, 90];

    /// <summary>
    /// Default quality tier (Standard / Catun) used when computing a graded item's default value for <see cref="Any"/>.
    /// </summary>
    const int DefaultValueGrade = 2;
    /// <summary>
    /// Sentinel grade meaning any item quality is accepted (no filter).
    /// </summary>
    public const sbyte Any = -1;

    /// <summary>
    /// Highest quality tier (Masterwork for armour/crossbows/limbs, Meitou for weapons).
    /// </summary>
    public const sbyte MaxGrade = 5;

    /// <summary>
    /// Whether items of <paramref name="type"/> carry a Kenshi quality grade (weapons, armour, crossbows, robotic limbs).
    /// </summary>
    public static bool HasQuality(FcsRecordType type) =>
        type is FcsRecordType.Weapon or FcsRecordType.Armour or FcsRecordType.Crossbow or FcsRecordType.LimbReplacement;

    /// <summary>
    /// Clamps <paramref name="grade"/> to a valid quality tier for <paramref name="type"/>, returning <see cref="Any"/> for non-graded item types.
    /// </summary>
    public static sbyte NormalizeGrade(FcsRecordType type, sbyte grade) =>
        !HasQuality(type) || grade < 0 ? Any : (sbyte)Math.Clamp((int)grade, 0, MaxGrade);

    /// <summary>
    /// Normalizes the exact-match flag: only meaningful for grades <c>0..4</c> (grade 5 is already the highest tier).
    /// </summary>
    public static bool NormalizeExact(sbyte grade, bool exact) => grade >= 0 && grade < MaxGrade && exact;

    /// <summary>
    /// Maps a weapon's model level to its Kenshi quality grade <c>0..5</c> (<c>FUN_1401625c0</c>: below 16, 36, 51, 66, up to 80, above 80).
    /// </summary>
    public static int WeaponGrade(int level) =>
        level < 16 ? 0 : level < 36 ? 1 : level < 51 ? 2 : level < 66 ? 3 : level <= 80 ? 4 : 5;

    /// <summary>
    /// Returns the quality grade <c>0..5</c> of an item of <paramref name="type"/> at <paramref name="level"/>, or <c>-1</c> for non-graded items.
    /// </summary>
    public static int GradeOf(FcsRecordType type, int level) => type switch
    {
        FcsRecordType.Weapon => WeaponGrade(level),
        FcsRecordType.Armour or FcsRecordType.Crossbow or FcsRecordType.LimbReplacement => ArmourTooltip.GradeOf(level),
        _ => Any,
    };

    /// <summary>
    /// Returns whether <paramref name="item"/> satisfies a buy order requiring <paramref name="grade"/> (<see cref="Any"/> accepts everything).
    /// </summary>
    public static bool Matches(ItemInstance item, sbyte grade, bool exact)
    {
        if (grade < 0 || !HasQuality(item.Type)) return true;

        int itemGrade = GradeOf(item.Type, item.GearLevel);
        return exact ? itemGrade == grade : itemGrade >= grade;
    }

    /// <summary>
    /// Localized tier name for <paramref name="grade"/> (<c>0..5</c>) on an item of <paramref name="type"/>.
    /// </summary>
    public static string GradeName(FcsRecordType type, int grade)
    {
        int clamped = Math.Clamp(grade, 0, MaxGrade);
        if (type == FcsRecordType.Weapon) return WeaponGradeName(clamped);

        return Loc.Tr(ArmourTooltip.GradeNames[clamped]);
    }

    /// <summary>
    /// Localized weapon tier label for grade <c>0..5</c>.
    /// </summary>
    public static string WeaponGradeName(int grade) => Math.Clamp(grade, 0, MaxGrade) switch
    {
        0 => Loc.Tr("Rusted"),
        1 => Loc.Tr("Refitted"),
        2 => Loc.Tr("Catun"),
        3 => Loc.Tr("Mk"),
        4 => Loc.Tr("Edge"),
        _ => Loc.Tr("Meitou"),
    };

    /// <summary>
    /// Compact badge label for a buy order's quality filter (e.g. <c>Specialist+</c>, <c>Specialist</c>, <c>Masterwork</c>, <c>Edge+</c>,
    /// <c>Meitou</c>), or empty when <paramref name="grade"/> is <see cref="Any"/>.
    /// </summary>
    public static string FilterLabel(FcsRecordType type, sbyte grade, bool exact)
    {
        if (grade < 0 || !HasQuality(type)) return "";

        string name = GradeName(type, grade);
        return exact || grade >= MaxGrade ? name : name + "+";
    }

    /// <summary>
    /// Compact grade label for a specific <paramref name="item"/> instance, or empty for non-graded items.
    /// </summary>
    public static string ItemGradeLabel(ItemInstance item)
    {
        if (!HasQuality(item.Type)) return "";

        int grade = GradeOf(item.Type, item.GearLevel);
        return grade >= 0 ? GradeName(item.Type, grade) : "";
    }

    /// <summary>
    /// The one way to name a graded item in a trade row: its name with its grade tag (<c>Samurai Armour [Specialist]</c>, <c>Katana [Edge]</c>),
    /// or the name alone for an ungraded item; never show a trade row's item by <see cref="ItemInstance.ShownName"/> alone.
    /// </summary>
    public static string LabelWithGrade(ItemInstance item)
    {
        string grade = ItemGradeLabel(item);
        return grade.Length > 0 ? Loc.Tr("{1} [{2}]", item.ShownName(), grade) : item.ShownName();
    }

    /// <summary>
    /// Compact label for the shop owner's quality selector before an item is chosen (armour/limb tier name, with <c>+</c> for minimum match).
    /// </summary>
    public static string SelectorLabel(sbyte grade, bool exact)
    {
        if (grade < 0) return Loc.Tr("Any");

        string name = Loc.Tr(ArmourTooltip.GradeNames[Math.Clamp((int)grade, 0, MaxGrade)]);
        return exact || grade >= MaxGrade ? name : name + "+";
    }

    /// <summary>
    /// Combined armour and weapon summary for the shop quality picker (e.g. <c>Specialist+ / Edge+</c>, <c>Masterwork / Meitou</c>, or <c>Any</c>).
    /// </summary>
    public static string CombinedSelectorLabel(sbyte grade, bool exact)
    {
        if (grade < 0) return Loc.Tr("Any");

        string suffix = exact || grade >= MaxGrade ? "" : "+";
        string armour = Loc.Tr(ArmourTooltip.GradeNames[Math.Clamp((int)grade, 0, MaxGrade)]) + suffix;
        string weapon = WeaponGradeName(grade) + suffix;
        return armour + " / " + weapon;
    }

    /// <summary>
    /// Computes the default game value in cats of <paramref name="record"/> at <paramref name="qualityGrade"/> (using Standard / Catun when
    /// <paramref name="qualityGrade"/> is <see cref="Any"/> on graded gear), returning 0 when the record has no positive value.
    /// </summary>
    public static int DefaultValue(GameDatabase db, GameRecord record, sbyte qualityGrade) =>
        DefaultValue(db, record, qualityGrade, PriceConstants.FromDatabase(db));

    /// <summary>
    /// Computes the default game value in cats of <paramref name="record"/> at <paramref name="qualityGrade"/> using cached
    /// <paramref name="constants"/>.
    /// </summary>
    public static int DefaultValue(GameDatabase db, GameRecord record, sbyte qualityGrade, PriceConstants constants)
    {
        float quality = 0f;
        if (HasQuality(record.Type))
        {
            int tier = qualityGrade >= 0 ? Math.Clamp((int)qualityGrade, 0, MaxGrade) : DefaultValueGrade;
            quality = record.Type == FcsRecordType.Weapon ? WeaponGradeLevels[tier] : ArmourTooltip.GradeQualities[tier];
        }

        return Math.Max(0, ItemValue.Of(db, record, quality, applyCategoryMult: true, constants));
    }
}
