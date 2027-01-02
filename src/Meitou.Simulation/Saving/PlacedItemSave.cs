using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The items lying in the slots of the towns' houses (<see cref="ItemSlots"/>) through the places of the houses' saved interiors, as the original
/// keeps them (docs/formats/save.md "Zone files", loose items): a place holds its item, or the hour the next one comes. Listed as loose items
/// instead, they would lie beside the ones the original puts in its places.
/// </summary>
internal static class PlacedItemSave
{
    /// <summary>
    /// Writes each registered slot into its place, one that is as it was read left alone, and returns the ids of the ground items the places hold
    /// now; a slot of a house whose interior the save does not hold has none, and its item stays a listed one. After the interiors
    /// (<see cref="InteriorSave"/>) and the ruins, before the loose items. <paramref name="poses"/>: <see cref="GroundItemSave.PoseOf"/>.
    /// </summary>
    public static HashSet<int> Write(SaveGame game, World world, IReadOnlyDictionary<string, FcsRecord> buildings,
        Func<int, (Vector3 Position, Quaternion Rotation)?>? poses)
    {
        var placed = new HashSet<int>();
        var houses = world.ItemSlots.ByBuilding(world)
            .Where(h => buildings.TryGetValue(h.Key, out var state) && FurnitureInventorySave.Keeps(state.Ints))
            .ToList();
        if (houses.Count == 0) return placed;

        var zones = houses.Select(h => Hand.Read(buildings[h.Key], "handle").C).ToHashSet();
        var places = new SavedPlaces(game.Zones.Values.Where(z => zones.Contains(z.ContainerId)));
        var owners = Owners(world);
        var changed = new List<Change>();
        foreach (var house in houses)
        {
            foreach (var slot in house)
            {
                if (places.Take(world, buildings[house.Key], slot.GroupId, slot.Position) is not { } place) continue;

                if (slot.Item is { } item) placed.Add(item.Id);
                if (Changes(world, place, slot, poses)) changed.Add(new Change(place, slot, house.Key));
            }
        }

        foreach (var zone in changed.GroupBy(c => c.Place.Zone)) WriteZone(world, zone.Key, [.. zone], buildings, owners, poses);

        return placed;
    }

    /// <summary>
    /// A place to write anew, with its slot and the key of its house.
    /// </summary>
    sealed record Change(SavedPlace Place, ItemSlots.Held Slot, string House);

    /// <summary>
    /// Whether a place no longer holds what its slot has. An empty one whose time has come is the same whatever hour it was.
    /// </summary>
    static bool Changes(World world, SavedPlace place, ItemSlots.Held slot, Func<int, (Vector3, Quaternion)?>? poses)
    {
        if (slot.Item is { } item) return !GroundItemSave.AsSaved(item, GroundItemSave.PoseOf(item, poses), place.Item);

        return place.Group.Instances.Count > 0 || DueHour(world, slot.DueAt) != DueHour(world, place.RespawnTime);
    }

    /// <summary>
    /// The <c>respawn time</c> of an empty place: the hour its next item comes, 0 once that is past (the place fills as one not filled yet does).
    /// </summary>
    static float DueHour(World world, double due) => due > world.GameHours ? (float)due : 0;

    /// <summary>
    /// Writes the changed places of one zone.
    /// </summary>
    static void WriteZone(World world, SaveZone zone, List<Change> changes, IReadOnlyDictionary<string, FcsRecord> buildings,
        Dictionary<string, StolenMark> owners, Func<int, (Vector3, Quaternion)?>? poses)
    {
        var entries = new List<(FcsRecord Group, (Vector3 Position, Quaternion Rotation, SaveItem Item)? Held)>();
        foreach (var (place, slot, house) in changes)
        {
            place.Group.Floats["respawn time"] = slot.Item is null ? DueHour(world, slot.DueAt) : 0;
            if (slot.Item is not { } item)
            {
                entries.Add((place.Group, null));
                continue;
            }

            var entry = GroundItemSave.SavedEntry(item, poses);
            entries.Add((place.Group, entry));

            // The residents' leader owns it, once its handle is known; an item of somebody else keeps its owner.
            if (owners.TryGetValue(house, out var owner) && (item.OwnedBy < 0 || item.OwnedBy == owner.Faction) && !item.Item.Mark.KnowsOwner)
                SavedKit.OwnerNotes?.Add((entry.Item, owner));
        }

        SaveGroundItems.WritePlaced(zone, entries);
        for (int k = 0; k < changes.Count; k++)
            if (entries[k].Held?.Item.Written is { } record) Hand.Read(buildings[changes[k].House], "handle").Write(record, "insideBuilding");
    }

    /// <summary>
    /// The leader of the residents of each house, in the world or stored with its town, by the house's key: the owner of the items the original puts
    /// there (<see cref="CrimeSystem.ResidentMark(World, string)"/>).
    /// </summary>
    static Dictionary<string, StolenMark> Owners(World world)
    {
        var owners = new Dictionary<string, StolenMark>(StringComparer.Ordinal);
        foreach (var platoon in world.Platoons.All)
        {
            if (platoon.Stored is not { HomeBuilding: { } home } stored || platoon.TemplateId != world.Fixtures.ResidentsTemplate(home)) continue;
            if (stored.Members.Find(m => m.Leader) is { } leader) owners[home.Key] = StolenMark.Of(leader.Cold, CharacterId.None);
        }

        foreach (var squad in world.Squads.All)
        {
            if (CrimeSystem.ResidentHome(world, squad) is { } home && CrimeSystem.ResidentMark(world, squad) is { KnowsOwner: true } mark)
                owners[home.Key] = mark;
        }

        return owners;
    }
}
