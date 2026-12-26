using System.Numerics;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Items;

/// <summary>
/// The loose-item pass of the source finder <c>FUN_14059d000</c> (<b>Verified</b>; docs/game/buildings-production.md "Material delivery"), shared by
/// its callers: the building-materials finder (115) and the fill finder (94). Pure reads, safe in the parallel think.
/// </summary>
internal static class LooseSource
{
    /// <summary>
    /// Loose items are looked for within this far of the character (<c>FUN_14059d000</c>, <b>Verified</b>).
    /// </summary>
    public const float Radius = 1200;

    /// <summary>
    /// The nearest loose item of <paramref name="record"/> within <see cref="Radius"/> (3D, inclusive) of <paramref name="at"/>: with some in it and
    /// no contents, not in the character's ignore map (<see cref="Key"/>, asked before the ownership test) and passing the ownership test
    /// (<see cref="ItemOwnership.MayTake"/>, <c>FUN_140997d80</c>); null when none. Engine choice: the nearest, where the original takes the first
    /// its grid query meets. The tests are pure, so their order changes no answer: the record index (<see cref="GroundItems.RecordsLying"/>), the item's own
    /// fields and the distance come first, so the ignore-map key is made only for a nearer item of the record. With <paramref name="ownOnly"/> an
    /// item another faction owns is skipped even where the ownership test would let the character take it (a player hauler's pick, so it steals
    /// nothing: <see cref="Production.ProductionSystem"/> "Hauling to").
    /// </summary>
    public static GroundItem? Nearest(World world, PopulationData? data, CharacterCold cold, Vector3 at, string record, bool ownOnly = false) =>
        Find(world, data, cold, at, record, null, ownOnly);

    /// <summary>
    /// <see cref="Nearest(World, PopulationData?, CharacterCold, Vector3, string, bool)"/> for the items <paramref name="wanted"/> answers yes
    /// for (a pure test, asked before the distance) in place of one record.
    /// </summary>
    public static GroundItem? Nearest(World world, PopulationData? data, CharacterCold cold, Vector3 at, Func<GroundItem, bool> wanted,
        bool ownOnly = false) => Find(world, data, cold, at, null, wanted, ownOnly);

    /// <summary>
    /// Walks the requested record's chain or all items for a general predicate, retaining the oldest on a distance tie.
    /// </summary>
    static GroundItem? Find(World world, PopulationData? data, CharacterCold cold, Vector3 at, string? record, Func<GroundItem, bool>? wanted,
        bool ownOnly)
    {
        var all = world.GroundItems.All;
        var index = record is null ? null : world.GroundItems.RecordsLying();
        int first = index is null ? 0 : index.First.GetValueOrDefault(record!, -1);

        GroundItem? loose = null;
        float best = Radius * Radius;
        for (int k = first; (uint)k < (uint)all.Count; k = index is null ? k + 1 : index.Next[k])
        {
            var g = all[k];
            if (g.Item.Quantity <= 0 || g.Item.Contents is not null || wanted is not null && !wanted(g)) continue;
            if (ownOnly && (g.OwnedBy >= 0 && g.OwnedBy != cold.Faction || InForeignBuilding(world, cold, g))) continue;

            float d = Vector3.DistanceSquared(g.Position, at);
            if (!(d <= best && (loose is null || d < best))) continue;
            if (cold.IsUnreachable(Key(g.Id), world.Tick) || !ItemOwnership.MayTake(world, data, cold, at, g)) continue;

            (loose, best) = (g, d);
        }

        return loose;
    }

    /// <summary>
    /// Whether <paramref name="g"/> belongs to or lies inside a building not owned by <paramref name="cold"/>'s side, so player haul jobs do not
    /// raid ownerless items sitting in NPC/city buildings (#3756).
    /// </summary>
    static bool InForeignBuilding(World world, CharacterCold cold, GroundItem g)
    {
        if (ItemSlots.BuildingOf(g.Slot) is { } slotBuilding && !OwnBuilding(world, cold, slotBuilding)) return true;
        if (world.Sight.PlaceAt(g.Position) is >= 0 and var place && !OwnBuilding(world, cold, world.Sight.PlaceKey(place))) return true;

        return false;
    }

    /// <summary>
    /// Whether building <paramref name="key"/> (a player-built site or a bought town house) is owned by <paramref name="cold"/>'s side.
    /// </summary>
    static bool OwnBuilding(World world, CharacterCold cold, string key)
    {
        if (world.Buildings.Find(key) is { } site) return world.Players.SideOwns(cold, site.Owner);

        return world.Fixtures.OwnerOf(key) is >= 0 and var owner && world.Players.SideOwns(cold, owner);
    }

    /// <summary>
    /// The ignore-map key of a loose item (<see cref="CharacterCold.NoteUnreachable"/>): a walk to it that ended short leaves it out for 20 s.
    /// </summary>
    public static string Key(int id) => "item:" + id;
}
