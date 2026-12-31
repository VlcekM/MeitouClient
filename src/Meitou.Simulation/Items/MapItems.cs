using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Items;

/// <summary>
/// Read a map item (inventory right click, docs/game/ui-screens.md "Map"): adds its towns to the player's map.
/// </summary>
public sealed record ReadMapItem(CharacterId Character, InventoryItemToken Item) : SimCommand;

/// <summary>
/// The towns a MAP_ITEM reveals (docs/game/ui-screens.md "Map"). Per <c>towns</c> link: the placed towns of that record, without nests and ones
/// already discovered; v0 of them at random when v0 is above 0 and below their number. Then <c>unlock count</c> weighted draws by v1 without repeats,
/// or all of them when it is 0 or not less than the candidates. The original seeds the draws from the item; Meitou from the world seed and the item
/// record (engine choice), so the tooltip's list is what a read reveals.
/// </summary>
public static class MapItems
{
    /// <summary>
    /// Reads the map item <paramref name="item"/> for <paramref name="faction"/>: the towns it reveals become discovered and recently discovered,
    /// with a notice either way; false when it revealed nothing (its record unknown, every town known, or under Learn in place a map the faction
    /// read already, <see cref="ReadAgain"/>). The caller decides whether it is used up; under Learn in place it stays, and the faction has read it.
    /// </summary>
    internal static bool Read(World world, PopulationData data, PlayerFaction faction, ItemInstance item)
    {
        if (item.Type != Meitou.Data.Fcs.FcsRecordType.MapItem || data.Db.Find(item.Record) is not { } record) return false;

        var sites = ReadAgain(world.LearnInPlace, faction.MapsRead, record.StringId) ? [] : Reveals(data, record, faction.Towns, world.Seed);
        if (sites.Count == 0)
        {
            world.Post(faction, "You already know all these locations, no new information can be learned.");
            return false;
        }

        if (world.LearnInPlace) faction.ReadMap(record.StringId);

        foreach (int site in sites)
        {
            faction.Know(site, TownKnowledge.Discovered | TownKnowledge.Recent);
        }

        world.Post(faction, Loc.Plural("{1,num} location added to the map.", "{1,num} locations added to the map.", sites.Count, sites.Count));
        return true;
    }

    /// <summary>
    /// Whether a faction that read the maps <paramref name="mapsRead"/> (<see cref="PlayerFaction.MapsRead"/>) read <paramref name="map"/> (a
    /// MAP_ITEM id) already under Learn in place, where a read map stays: reading it again reveals nothing. The host's read and the tooltip ask it.
    /// </summary>
    internal static bool ReadAgain(bool learnInPlace, IReadOnlyList<string> mapsRead, string map) =>
        learnInPlace && mapsRead.Contains(map, StringComparer.Ordinal);

    /// <summary>
    /// The placed town sites reading <paramref name="map"/> reveals to a player who knows <paramref name="known"/>, drawn from
    /// <paramref name="seed"/> and the record.
    /// </summary>
    public static List<int> Reveals(PopulationData data, GameRecord map, IReadOnlyList<TownKnowledge> known, ulong seed)
    {
        ulong key = Rng.StableHash(map.StringId);
        int roll = 0;
        ulong Next() => Rng.Hash(seed, key, RngPurpose.MapItem, (ulong)roll++);
        var pool = new List<(int Site, float Weight)>();
        foreach (var link in map.GetReferences("towns"))
        {
            var candidates = data.Sites
                .Where(s => s.Town.Id == link.TargetStringId && OnMap(s) && !Discovered(known, s))
                .Select(s => s.Index)
                .ToList();
            int count = link.Values.Value0;
            while (count > 0 && count < candidates.Count) candidates.RemoveAt(Rng.Int(Next(), candidates.Count));
            foreach (var site in candidates) pool.Add((site, Math.Max(0, link.Values.Value1)));
        }
        int unlock = map.GetInt("unlock count", 1);
        if (unlock <= 0 || unlock >= pool.Count) return [.. pool.Select(p => p.Site)];
        var chosen = new List<int>();
        while (chosen.Count < unlock && pool.Count > 0)
        {
            float total = pool.Sum(p => p.Weight);
            int pick = pool.Count - 1;
            if (total > 0)
            {
                float r = Rng.Float(Next()) * total;
                for (int i = 0; i < pool.Count; i++) { if (r < pool[i].Weight) { pick = i; break; } r -= pool[i].Weight; }
            }
            else pick = Rng.Int(Next(), pool.Count);
            chosen.Add(pool[pick].Site);
            pool.RemoveAt(pick);
        }
        return chosen;
    }

    /// <summary>
    /// Whether a map can reveal <paramref name="site"/>: a placed town, not a nest.
    /// </summary>
    internal static bool OnMap(TownSite site) => site.Town.Type is not (TownType.Nest or TownType.NestMarker or TownType.Null);

    /// <summary>
    /// Whether <paramref name="known"/> has <paramref name="site"/> discovered.
    /// </summary>
    internal static bool Discovered(IReadOnlyList<TownKnowledge> known, TownSite site) =>
        site.Index < known.Count && (known[site.Index] & TownKnowledge.Discovered) != 0;
}