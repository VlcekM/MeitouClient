using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Factions;

namespace Meitou.Game.DevTools;

/// <summary>
/// What a squad template makes, for <c>--wiki-export</c>'s <c>squads.json</c>: each member list with its names and count ranges by the squad
/// factory's rules (docs/game/factions-squads-towns.md section 5.1), with the Squad size multiplier at 1. Facts only: names, record ids, counts.
/// </summary>
static class WikiSquadComposition
{
    /// <summary>
    /// The template's composition as one JSON object: <c>leader</c>, <c>squad</c>, <c>squad2</c>, <c>random</c>, <c>animals</c>, <c>animals2</c>,
    /// <c>slaves</c>, <c>prisoners</c> and <c>housemates</c>, each left out when the template has none.
    /// </summary>
    public static SortedDictionary<string, object?> Of(GameDatabase db, SquadTemplate template)
    {
        var composition = new SortedDictionary<string, object?>(StringComparer.Ordinal);

        if (template.Leader is { } leader && Named(db, leader.Id) is { } leaderName)
            composition["leader"] = Entry(leaderName, leader.Id, 1, 1);

        AddCounted(composition, "squad", db, template.Squad, SquadFactory.MemberRange);
        AddCounted(composition, "squad2", db, template.Squad2, SquadFactory.MemberRange);
        if (Random(db, template) is { } random) composition["random"] = random;
        AddCounted(composition, "animals", db, template.Animals, SquadFactory.MemberRange);
        AddCounted(composition, "animals2", db, template.Animals2, SquadFactory.MemberRange);

        AddNamed(composition, "slaves", db, template.Slaves);
        AddNamed(composition, "prisoners", db, template.Prisoners);
        AddCounted(composition, "housemates", db, template.Housemates, SquadFactory.HousemateRange);

        return composition;
    }

    /// <summary>
    /// Adds one list under <paramref name="key"/>: its entries that make anyone, each with the fewest and most <paramref name="range"/> gives
    /// (characters or animals for a member list, whole squads for housemates).
    /// </summary>
    static void AddCounted(SortedDictionary<string, object?> into, string key, GameDatabase db, IReadOnlyList<RecordLink> list,
        Func<RecordLink, (int Least, int Most)> range)
    {
        var entries = new List<object>();
        foreach (var link in list)
        {
            var (least, most) = range(link);
            if (most <= 0 || Named(db, link.Id) is not { } name) continue;

            entries.Add(Entry(name, link.Id, Math.Max(least, 0), most));
        }

        if (entries.Count > 0) into[key] = entries;
    }

    /// <summary>
    /// Adds a list of squads made once per entry (slaves, prisoners) under <paramref name="key"/>: names and record ids.
    /// </summary>
    static void AddNamed(SortedDictionary<string, object?> into, string key, GameDatabase db, IReadOnlyList<RecordLink> list)
    {
        var entries = new List<object>();
        foreach (var link in list)
        {
            if (Named(db, link.Id) is not { } name) continue;

            entries.Add(new SortedDictionary<string, object?>(StringComparer.Ordinal) { ["name"] = name, ["record"] = link.Id });
        }

        if (entries.Count > 0) into[key] = entries;
    }

    /// <summary>
    /// The random picks: how many (<c>num random chars</c> to <c>num random chars max</c>) and the characters drawn from, with their weights
    /// (v0, 0 counting as 100; entries of no weight left out). Null when the template draws nobody.
    /// </summary>
    static SortedDictionary<string, object?>? Random(GameDatabase db, SquadTemplate template)
    {
        int least = template.NumRandomChars;
        int most = Math.Max(template.NumRandomChars, template.NumRandomCharsMax);
        if (most <= 0 || template.ChooseFrom.Count == 0) return null;

        var from = new List<object>();
        foreach (var link in template.ChooseFrom)
        {
            int weight = SquadFactory.PickWeight(link);
            if (weight <= 0 || Named(db, link.Id) is not { } name) continue;

            from.Add(new SortedDictionary<string, object?>(StringComparer.Ordinal) { ["name"] = name, ["record"] = link.Id, ["weight"] = weight });
        }

        if (from.Count == 0) return null;

        return new SortedDictionary<string, object?>(StringComparer.Ordinal) { ["min"] = Math.Max(least, 0), ["max"] = most, ["from"] = from };
    }

    /// <summary>
    /// One named entry with its count range.
    /// </summary>
    static SortedDictionary<string, object?> Entry(string name, string record, int min, int max) =>
        new(StringComparer.Ordinal) { ["name"] = name, ["record"] = record, ["min"] = min, ["max"] = max };

    /// <summary>
    /// The name of the record <paramref name="id"/>; null when it is missing or has no name.
    /// </summary>
    static string? Named(GameDatabase db, string id) => db.Find(id)?.Name is { Length: > 0 } name ? name : null;
}
