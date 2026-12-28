using System.Globalization;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Population;

/// <summary>
/// The stats a server gives its players' start characters (<c>--start-stats</c>; docs/dedicated-server.md "Server config"): one level for every
/// stat, or each stat rolled on its own between two levels. Engine choice, not in the original.
/// </summary>
/// <param name="Low">The lowest level a stat starts at.</param>
/// <param name="High">The highest level a stat starts at; <paramref name="Low"/> itself for one fixed level.</param>
public readonly record struct StartStats(int Low, int High)
{
    /// <summary>
    /// The bounds of a level, those of a custom start's (<see cref="StartKitDressing.ApplyStats"/>).
    /// </summary>
    public const int MinLevel = 1, MaxLevel = 100;

    /// <summary>
    /// Reads <c>15</c> (every stat 15) or <c>10-20</c> (each stat from 10 to 20); null for anything else.
    /// </summary>
    public static StartStats? Parse(string text)
    {
        string[] ends = text.Split('-', StringSplitOptions.TrimEntries);
        if (ends.Length is not (1 or 2)) return null;
        if (Level(ends[0]) is not { } low || Level(ends[^1]) is not { } high || low > high) return null;

        return new StartStats(low, high);
    }

    /// <summary>
    /// Sets every record stat of the person <paramref name="cold"/>, a whole level each; an animal keeps its own. <paramref name="character"/> is the
    /// character's own number, so members of one start differ, and one start in one world always gives the same stats.
    /// </summary>
    internal void Apply(CharacterCold cold, ulong seed, ulong character)
    {
        if (cold.Animal is not null || cold.Stats is not { } stats) return;

        foreach (var stat in StatsInfo.RecordStats)
        {
            ulong roll = Rng.Hash(seed, character, RngPurpose.Spawn, SeedSalts.PlayerStartStats + (ulong)stat);
            stats[stat] = Low + Rng.Int(roll, High - Low + 1);
        }
    }

    /// <summary>
    /// A level within the bounds; null for anything else.
    /// </summary>
    static int? Level(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int level) && level is >= MinLevel and <= MaxLevel ? level : null;
}
