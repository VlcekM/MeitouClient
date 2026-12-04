using Meitou.Data.Fcs;

namespace Meitou.Data.Gameplay.Bodies;

/// <summary>
/// The RACE_GROUP each RACE belongs to (the editor's race; the RACE is its subrace): the group whose <c>races</c> list names it, the last such
/// group in data order when several do, as the race loader keeps it (as <see cref="SpecialFood.EatenBy"/> and the dialogue's race tests read it).
/// </summary>
public static class RaceGroups
{
    /// <summary>
    /// The map from RACE string id to RACE_GROUP string id per database, with the <see cref="GameDatabase.Version"/> it was built at.
    /// </summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameDatabase, Built> Cache = new();

    /// <summary>
    /// The RACE_GROUP string id of RACE <paramref name="raceId"/>, or empty when no group lists it. Rebuilt when the database has changed since
    /// (a mod's data pass adding a race to a group).
    /// </summary>
    public static string Of(GameDatabase db, string raceId)
    {
        if (!Cache.TryGetValue(db, out var built) || built.Version != db.Version)
        {
            built = new Built(db.Version, Build(db));
            Cache.AddOrUpdate(db, built);
        }

        return built.Groups.GetValueOrDefault(raceId, "");
    }

    /// <summary>
    /// Every race's group in <paramref name="db"/>, a later group replacing an earlier one.
    /// </summary>
    static Dictionary<string, string> Build(GameDatabase db)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in db.OfType(FcsRecordType.RaceGroup))
            foreach (var race in group.GetReferences("races")) map[race.TargetStringId] = group.StringId;
        return map;
    }

    /// <summary>
    /// A built map and the database version it reflects.
    /// </summary>
    sealed record Built(int Version, IReadOnlyDictionary<string, string> Groups);
}
