using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// The stats window's skill columns a code mod's skill can join, named after each column's first heading; the skill goes at the column's foot,
/// under its last heading (Weapons, Ranged, Athletics, Trades).
/// </summary>
public enum SkillColumn
{
    /// <summary>
    /// The first skill column: the weapon skills.
    /// </summary>
    Weapons = 1,
    /// <summary>
    /// The second: the combat skills, then the ranged ones.
    /// </summary>
    Combat = 2,
    /// <summary>
    /// The third: thievery, then athletics.
    /// </summary>
    Thievery = 3,
    /// <summary>
    /// The fourth: the sciences, then the trades.
    /// </summary>
    Sciences = 4,
}

/// <summary>
/// A skill a code mod added (docs/modding.md "Skills"): its id (the save's key), its name and place on the stats window, its description pane's
/// texts, and each character's level, kept in its <see cref="CharacterStats.ModSkills"/> and trained on the game's curve.
/// </summary>
/// <param name="Id">
/// The skill's stable id: 1 to 48 letters, digits, '_', '.' or '-'; saved as the STATS key <c>meitou skill &lt;id&gt;</c>.
/// </param>
/// <param name="Label">
/// The skill's name on the stats window.
/// </param>
/// <param name="Column">
/// The column it is listed in.
/// </param>
public sealed record ModSkill(string Id, string Label, SkillColumn Column)
{
    /// <summary>
    /// The description pane's text.
    /// </summary>
    public string Description { get; init; } = "";

    /// <summary>
    /// The description pane's "Affects" lines.
    /// </summary>
    public IReadOnlyList<string> Affects { get; init; } = [];

    /// <summary>
    /// The description pane's "Training" lines.
    /// </summary>
    public IReadOnlyList<string> Training { get; init; } = [];

    /// <summary>
    /// The heading the skill is listed under on the stats window: empty for the column's last heading; a name (at most 32 characters) lists it
    /// under a heading of its own, <c>-Name-</c>, after the column's ungrouped skills, with every skill of the column that names the same group
    /// (case-insensitive), whichever mod added it.
    /// </summary>
    public string Group { get; init; } = "";

    /// <summary>
    /// The level of a character that was never given one.
    /// </summary>
    public float Start { get; init; } = 1;

    /// <summary>
    /// The stat number the skill answers to once added (<see cref="ModSkills.FirstStat"/> up, in registration order;
    /// <see cref="StatsEnumerated.None"/> before, and for a copy): <see cref="CharacterStats"/>' indexer, <c>Stored</c> and <c>Gain</c> read
    /// and train the skill under it, and a weapon naming the skill (WEAPON <c>meitou skill</c>) uses it as its skill. Not saved: it follows the
    /// mods' load order, so keep the id, not the number. Computed, so it takes no part in the record's equality.
    /// </summary>
    public StatsEnumerated Stat => ModSkills.StatOf(this);

    /// <summary>
    /// <paramref name="stats"/>' level in the skill.
    /// </summary>
    public float Level(CharacterStats stats) => stats.ModSkillsOrNull?.Get(Id) ?? Start;

    /// <summary>
    /// Sets <paramref name="stats"/>' level in the skill; from the mod's system in the tick (the character's own partition in a parallel phase, where
    /// no other character's levels may be read).
    /// </summary>
    public void Set(CharacterStats stats, float level) => stats.ModSkills.Set(Id, level);

    /// <summary>
    /// Trains the skill by <paramref name="amount"/> on the game's curve (<see cref="CharacterStats.CoreGain"/>: full rate at 1, slower towards 101);
    /// returns the new level. A NaN level stays NaN, as a vanilla stat's does. The character's XP rate applies as to a vanilla stat
    /// (<see cref="CharacterStats.XpRate"/>). The code mods' experience filters are asked as for a vanilla stat, the gain's skill being
    /// <see cref="Stat"/> and its source <see cref="ExperienceSource.Other"/>.
    /// </summary>
    public float Gain(CharacterStats stats, float amount) => Gain(stats, amount, CharacterStats.XpCap, ExperienceSource.Other);

    /// <summary>
    /// <see cref="Gain(CharacterStats, float)"/> with the curve's cap and the gain's source (<see cref="CharacterStats.Gain"/> passes its own).
    /// </summary>
    internal float Gain(CharacterStats stats, float amount, float cap, ExperienceSource source)
    {
        float level = Level(stats);
        if (float.IsNaN(level)) return level;

        float rated = stats.Rated(level, amount, cap);
        var (filtered, top) = Stat == StatsEnumerated.None ? (rated, cap) : stats.Filtered(Stat, level, rated, cap, source);
        float next = CharacterStats.CoreGain(level, filtered, top);
        Set(stats, next);
        return next;
    }
}

/// <summary>
/// The skills code mods added, in registration order. Filled at startup before the first world is built and never changed while one runs; empty
/// without mods, so the stats window and saves stay the game's.
/// </summary>
public static class ModSkills
{
    /// <summary>
    /// The stat number of the first skill added (<see cref="ModSkill.Stat"/>), past every number the game or its data uses (0 to 38).
    /// </summary>
    public const int FirstStat = 1000;

    /// <summary>
    /// The skills in registration order.
    /// </summary>
    static readonly List<ModSkill> Skills = [];

    /// <summary>
    /// The skills in registration order.
    /// </summary>
    public static IReadOnlyList<ModSkill> All => Skills;

    /// <summary>
    /// Why <paramref name="skill"/> cannot be added after <paramref name="pending"/> more of the registering mod: a bad id, label or column, or an id
    /// another skill has (case-insensitive); null when it can. The column's room is the stats window's to judge.
    /// </summary>
    public static string? Refusal(ModSkill skill, IEnumerable<ModSkill> pending)
    {
        if (skill.Id.Length is 0 or > 48 || !skill.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-'))
            return $"Skill id '{skill.Id}' must be 1 to 48 letters, digits, '_', '.' or '-'.";
        if (string.IsNullOrWhiteSpace(skill.Label) || skill.Label.Length > 32) return "A skill's label is 1 to 32 characters.";
        if (!Enum.IsDefined(skill.Column)) return $"Skill column {(int)skill.Column} is not a column of the stats window.";
        if (Skills.Concat(pending).Any(s => string.Equals(s.Id, skill.Id, StringComparison.OrdinalIgnoreCase)))
            return $"Skill id '{skill.Id}' is taken.";
        if (!float.IsFinite(skill.Start)) return "A skill's start level is a number.";
        if (skill.Group is null || skill.Group.Length > 32) return "A skill's group is at most 32 characters.";
        return null;
    }

    /// <summary>
    /// Adds <paramref name="skill"/> after the others; throws when <see cref="Refusal"/> refuses it.
    /// </summary>
    public static void Add(ModSkill skill)
    {
        if (Refusal(skill, []) is { } refusal) throw new ArgumentException(refusal, nameof(skill));

        Skills.Add(skill);
    }

    /// <summary>
    /// The stat number of <paramref name="skill"/> (this very instance) once added; <see cref="StatsEnumerated.None"/> otherwise.
    /// </summary>
    public static StatsEnumerated StatOf(ModSkill skill)
    {
        for (int i = 0; i < Skills.Count; i++)
            if (ReferenceEquals(Skills[i], skill)) return (StatsEnumerated)(FirstStat + i);
        return StatsEnumerated.None;
    }

    /// <summary>
    /// The skill whose <see cref="ModSkill.Stat"/> is <paramref name="stat"/>; null for any other number (every number below
    /// <see cref="FirstStat"/>, and every number without mods).
    /// </summary>
    public static ModSkill? Of(StatsEnumerated stat) =>
        (uint)((int)stat - FirstStat) < (uint)Skills.Count ? Skills[(int)stat - FirstStat] : null;

    /// <summary>
    /// The skill with id <paramref name="id"/> (case-insensitive, as ids are unique); null when no mod added one.
    /// </summary>
    public static ModSkill? Find(string id)
    {
        foreach (var skill in Skills)
            if (string.Equals(skill.Id, id, StringComparison.OrdinalIgnoreCase)) return skill;
        return null;
    }

    /// <summary>
    /// One log line per skill id that a WEAPON's <c>meitou skill</c> of <paramref name="db"/> names and no running code mod added (docs/modding.md
    /// "Weapon types"): usually a misspelled id or a removed mod; such weapons use their category's skill. Run once, after the code mods added
    /// their skills. Nothing is made when every named id is added.
    /// </summary>
    public static void WarnUnknown(GameDatabase db)
    {
        Dictionary<string, (string First, int Count)>? unknown = null;
        foreach (var record in db.OfType(FcsRecordType.Weapon))
        {
            if (WeaponData.ModSkillOf(record) is not { } id || Find(id) is not null) continue;

            unknown ??= new(StringComparer.OrdinalIgnoreCase);
            unknown[id] = unknown.TryGetValue(id, out var seen) ? (seen.First, seen.Count + 1) : (record.StringId, 1);
        }

        if (unknown is null) return;

        foreach (var (id, (first, count)) in unknown)
        {
            string weapons = count == 1 ? $"{first} uses its" : $"{first} and {count - 1} more use their";
            Console.WriteLine($"warning   weapon skill '{id}' (meitou skill): no running code mod adds it, so {weapons} category's skill");
        }
    }

    /// <summary>
    /// The skills of <paramref name="skills"/> in <paramref name="column"/>, in the order the stats window lists them: the ungrouped ones first,
    /// under the column's last heading, then each group (<see cref="ModSkill.Group"/>, case-insensitive) under its own heading, in the order its first
    /// skill came; within a heading, in the order they came. Each entry is the skill's index in <paramref name="skills"/> and the heading it opens
    /// (the group as its first skill names it), or null when it opens none.
    /// </summary>
    public static IReadOnlyList<(int Index, string? Heading)> Listed(IReadOnlyList<ModSkill> skills, SkillColumn column)
    {
        var groups = new List<List<int>>();
        var ungrouped = new List<int>();

        for (int i = 0; i < skills.Count; i++)
        {
            if (skills[i].Column != column) continue;
            if (skills[i].Group.Length == 0)
            {
                ungrouped.Add(i);
                continue;
            }

            var group = groups.Find(g => string.Equals(skills[g[0]].Group, skills[i].Group, StringComparison.OrdinalIgnoreCase));
            if (group is null) groups.Add([i]);
            else group.Add(i);
        }

        var listed = new List<(int Index, string? Heading)>();
        listed.AddRange(ungrouped.Select(i => (i, (string?)null)));
        foreach (var group in groups)
            listed.AddRange(group.Select((index, n) => (index, n == 0 ? skills[index].Group : null)));

        return listed;
    }

    /// <summary>
    /// The stats window lines <paramref name="skills"/>' skills of <paramref name="column"/> take: one each, and one for each group's heading.
    /// </summary>
    public static int Lines(IReadOnlyList<ModSkill> skills, SkillColumn column) =>
        Listed(skills, column).Sum(entry => entry.Heading is null ? 1 : 2);

    /// <summary>
    /// <paramref name="stats"/>' levels in every skill, in registration order.
    /// </summary>
    public static float[] Levels(CharacterStats stats)
    {
        var levels = new float[Skills.Count];
        for (int i = 0; i < levels.Length; i++) levels[i] = Skills[i].Level(stats);
        return levels;
    }

    /// <summary>
    /// Removes every skill (tests).
    /// </summary>
    internal static void Clear() => Skills.Clear();
}
