using System.Globalization;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;

namespace Meitou.Simulation.Combat;

/// <summary>
/// The armour lines of an item tooltip (docs/game/ui-screens.md "Item tooltip"): the grade, the class and material, the resistances, the coverage and
/// the skill effects. The numbers are the ones the hit code uses (<see cref="ArmourPiece.Create"/>), so what the tooltip says is what the armour
/// does.
/// </summary>
public static class ArmourTooltip
{
    /// <summary>
    /// The armour grade names by grade 0 to 5 (the six crafting tiers of <c>CraftBench.ArmourQualities</c>, 5 to 95 per cent).
    /// </summary>
    public static readonly string[] GradeNames = ["Prototype", "Shoddy", "Standard", "High", "Specialist", "Masterwork"];

    /// <summary>
    /// The quality of each grade 0 to 5 (per cent): where <see cref="GradeOf"/> starts each grade.
    /// </summary>
    public static readonly int[] GradeQualities = [5, 20, 40, 60, 80, 95];

    /// <summary>
    /// The grade of a quality (0 to 100): the highest grade whose quality it reaches; below the first grade's quality it is grade 0. The cut-offs
    /// between grades are <b>Unknown</b> (items made or found have exactly the six qualities).
    /// </summary>
    public static int GradeOf(float quality)
    {
        int grade = 0;
        for (int i = 1; i < GradeQualities.Length; i++) if (quality >= GradeQualities[i]) grade = i;
        return grade;
    }

    /// <summary>
    /// How a line is shown: a heading as is, a statistic with its label in the accent colour, a grade in the colour of its grade, a skill effect with
    /// its label in the accent colour and its value in the bad colour below neutral and the good colour above.
    /// </summary>
    public enum LineKind
    {
        /// <summary>
        /// A heading, shown as is.
        /// </summary>
        Plain,
        /// <summary>
        /// A statistic: its label in the accent colour.
        /// </summary>
        Stat,
        /// <summary>
        /// A grade: in the colour of its grade.
        /// </summary>
        Grade,
        /// <summary>
        /// A skill effect: its label in the accent colour, its value in the bad colour below neutral and the good colour above.
        /// </summary>
        Effect
    }

    /// <summary>
    /// One tooltip line: a label and a value (empty for a heading); <paramref name="Grade"/> is the grade of a <see cref="LineKind.Grade"/> line, and
    /// -1 or 1 (a penalty or a bonus) for an <see cref="LineKind.Effect"/> line. <see cref="Amount"/> is the printed number, for item comparison.
    /// </summary>
    public readonly record struct Line(string Label, string Value, LineKind Kind = LineKind.Plain, int Grade = 0)
    {
        /// <summary>
        /// The number the value prints; null for a heading or a line that is not a number.
        /// </summary>
        public float? Amount { get; init; }

        /// <summary>
        /// Decimal places of <see cref="Amount"/>.
        /// </summary>
        public int AmountDecimals { get; init; }

        /// <summary>
        /// The unit printed after <see cref="Amount"/> (<c>%</c>, <c>pts</c>, <c>x</c>); "" none.
        /// </summary>
        public string AmountSuffix { get; init; } = "";
    }

    /// <summary>
    /// <paramref name="v"/> in the invariant culture with <paramref name="format"/> (up to two decimals by default).
    /// </summary>
    static string Number(float v, string format = "0.##") => v.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>
    /// The decimal places of a <paramref name="printed"/> number (<see cref="Number"/>).
    /// </summary>
    static int DecimalsOf(string printed) => printed.IndexOf('.') is >= 0 and var dot ? printed.Length - dot - 1 : 0;

    /// <summary>
    /// A resistance as the original prints it: whole numbers, truncated (<b>Observed</b>: 61.75 % reads 61 %, 73.56 % reads 73 %, 85.5 pts reads 85
    /// pts).
    /// </summary>
    static string Percent(float fraction) => ((int)(fraction * 100)).ToString(CultureInfo.InvariantCulture) + "%";

    /// <summary>
    /// The lines above the weight: grade, class and material, resistances. <paramref name="quality"/> is the item's <c>level</c> (0 to 100), the
    /// grade's quality (95 for Masterwork): a saved item has <c>quality</c> 100 whatever its grade, and the original's numbers follow the level
    /// (<b>Observed</b>: the Samurai Legplates, level 95, resistances of 0.95). A piece that lists no coverage (sandals, goggles) gets none of them
    /// (<see cref="ShowsGrade"/>, <c>FUN_1407a1650</c>).
    /// </summary>
    public static IReadOnlyList<Line> Head(ArmourData a, float quality)
    {
        var lines = new List<Line>();
        if (ShowsGrade(a, quality)) lines.Add(GradeLine(quality));
        if (a.Coverage.Count == 0) return lines;

        // level x 0.01 in single precision, as the original (80 x 0.01 is just below 0.8: 71 pts, not 72)
        var piece = ArmourPiece.Create(a, ArmourPiece.QualityOf(a, quality), ArmourPiece.Graded(a, quality));
        string material = a.Material == ArmourType.MetalPlate ? "Metal Plate" : a.Material.ToString();
        lines.Add(new($"[{a.Class} Armour Class]", $"[{material}]"));
        lines.Add(Stat("-Blunt resistance", Percent(piece.BluntDefence), (int)(piece.BluntDefence * 100), "%"));
        lines.Add(Stat("-Cut resistance", Percent(piece.CutDefence), (int)(piece.CutDefence * 100), "%"));

        // The efficiency line only appears below 100 per cent (<b>Observed</b>: the wiki's vanilla Legplates print 90 %, the same item with cut into
        // stun 0 prints none).
        if (piece.CutIntoStun > 0)
            lines.Add(Stat("-Cut resistance efficiency", Percent(1 - piece.CutIntoStun), (int)((1 - piece.CutIntoStun) * 100), "%"));

        int harpoon = (int)piece.PierceDefence;
        lines.Add(Stat("-Harpoon resistance", harpoon.ToString(CultureInfo.InvariantCulture) + " pts", harpoon, "pts"));
        return lines;
    }

    /// <summary>
    /// Whether the tooltip names the piece's grade (<c>FUN_1407a1650</c>, <b>Verified</b> in the decompile): its coverage map holds a part and its
    /// level is above 0 and below 100.
    /// </summary>
    public static bool ShowsGrade(ArmourData a, float quality) => a.Coverage.Count > 0 && quality is > 0 and < 100;

    /// <summary>
    /// The <c>[&lt;Grade&gt; Grade]</c> line of <paramref name="quality"/>, in the colour of its grade.
    /// </summary>
    static Line GradeLine(float quality)
    {
        int grade = GradeOf(quality);
        return new("[" + Loc.Tr("{1} Grade", Loc.Tr(GradeNames[grade])) + "]", "", LineKind.Grade, grade);
    }

    /// <summary>
    /// The lines below the price: the coverage by part and the skill effects that are not neutral (<b>Verified</b> against <c>FUN_1407a33a0</c>
    /// and <c>FUN_140898e90</c>, docs/game/ui-screens.md "Item tooltip"; checked against the six grades of the Samurai Armour and Legplates).
    /// Stealth effect is <see cref="ArmourPiece.StealthOf"/>, Athletics effect is <see cref="ArmourPiece.AthleticsOf"/> (hidden between 0.97 and
    /// 1), Combat speed effect is <see cref="ArmourPiece.CombatSpeedOf"/>, and leg pieces (slot 6) zero their melee attack and defence bonuses.
    /// A part whose <paramref name="partOf"/> template is null keeps its record order, after the parts that have one.
    /// </summary>
    public static IReadOnlyList<Line> Tail(ArmourData a, Func<string, string?> partName, Func<string, BodyPartTemplate?> partOf, float quality)
    {
        float t = ArmourPiece.QualityOf(a, quality) + a.LevelBonus * 0.01f;   // level 0: full strength, t = 1 (Observed)
        var lines = new List<Line>();
        lines.AddRange(CoverageLines(a, partName, partOf));

        var skills = SkillLines(a, t, ArmourPiece.Graded(a, quality));
        if (skills.Count > 0)
        {
            lines.Add(new("[Skills]", ""));
            lines.AddRange(skills);
        }

        return lines;
    }

    /// <summary>
    /// The <c>Tail</c> without part templates: every part keeps its record order.
    /// </summary>
    public static IReadOnlyList<Line> Tail(ArmourData a, Func<string, string?> partName, float quality) => Tail(a, partName, _ => null, quality);

    /// <summary>
    /// The [Coverage] block: each part's name and percentage in the health panel's order (<see cref="BodyPartTemplate.PartOrder"/>, #2165). A part
    /// with no template (its record is missing) follows them in record order. Empty when the piece covers no part.
    /// </summary>
    static List<Line> CoverageLines(ArmourData a, Func<string, string?> partName, Func<string, BodyPartTemplate?> partOf)
    {
        var lines = new List<Line>();
        if (a.Coverage.Count == 0) return lines;

        lines.Add(new("[Coverage]", ""));
        var parts = a.Coverage.Select(c => (Name: partName(c.PartStringId) ?? c.PartStringId, Part: partOf(c.PartStringId), c.Percent)).ToList();
        var known = parts.Where(p => p.Part is not null).OrderBy(p => p.Part!, BodyPartTemplate.PartOrder);
        foreach (var (name, _, percent) in known.Concat(parts.Where(p => p.Part is null)))
            lines.Add(Stat("-" + name, percent + "%", percent, "%"));
        return lines;
    }

    /// <summary>
    /// The non-neutral <c>[Skills]</c> rows of <paramref name="a"/> in <c>FUN_1407a33a0</c> order.
    /// </summary>
    static List<Line> SkillLines(ArmourData a, float t, bool graded)
    {
        var skills = new List<Line>();

        // A multiplier row is skipped at exactly 1 (Athletics also between 0.97 and 1); the colour follows the side of neutral.
        void Multiplier(string label, float mult, bool hideNearOne = false)
        {
            if (mult == 1 || hideNearOne && mult is >= 0.97f and <= 1f) return;
            skills.Add(new("-" + label, Number(mult, "0.00") + "x", LineKind.Effect, mult < 1 ? -1 : 1)
            {
                Amount = mult, AmountDecimals = 2, AmountSuffix = "x",
            });
        }

        // Signed integer rows (FUN_14079f650): positive values carry a leading '+', 0 is skipped.
        void Bonus(string label, int bonus)
        {
            if (bonus == 0) return;
            string value = (bonus > 0 ? "+" : "") + bonus.ToString(CultureInfo.InvariantCulture);
            skills.Add(new("-" + label, value, LineKind.Effect, bonus < 0 ? -1 : 1) { Amount = bonus });
        }

        Multiplier("Stealth effect", ArmourPiece.StealthOf(a, t, graded));
        Multiplier("Crossbows effect", a.RangedSkillMult);
        Multiplier("Dodge skill effect", a.DodgeMult);
        Multiplier("Athletics effect", ArmourPiece.AthleticsOf(a, t), hideNearOne: true);
        Multiplier("Combat speed effect", ArmourPiece.CombatSpeedOf(a, t));
        Multiplier("Dexterity effect", a.DexterityMult);
        Multiplier("Attack damage effect", a.DamageOutputMult);
        Multiplier("Assassination skill", a.AssassinationMult);

        if (a.FistInjuryMult < 1f)
        {
            float fist = (1f - a.FistInjuryMult) * 100f;
            string printed = Number(fist);
            skills.Add(new("-Fist protection", printed + "%", LineKind.Effect, 1)
            {
                Amount = fist, AmountDecimals = DecimalsOf(printed), AmountSuffix = "%",
            });
        }

        // Leg pieces (slot 6) zero both melee attack and defence bonuses in the armour loader (FUN_140898e90).
        int attack = a.Slot == 6 ? 0 : a.CombatAttackBonus;
        int defence = a.Slot == 6 ? 0 : a.CombatDefenceBonus;

        if (attack != 0)
            Bonus(attack == defence ? "Melee attack/defence bonus" : "Melee attack bonus", attack);

        if (defence != 0 && defence != attack)
            Bonus("Melee defence bonus", defence);

        Bonus("Martial arts bonus", a.UnarmedBonus);
        Bonus("Perception bonus", a.PerceptionBonus);
        return skills;
    }

    /// <summary>
    /// A statistic line whose printed number is <paramref name="amount"/>.
    /// </summary>
    static Line Stat(string label, string value, float amount, string suffix) =>
        new(label, value, LineKind.Stat) { Amount = amount, AmountSuffix = suffix };
}