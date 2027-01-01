using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;

namespace Meitou.Simulation.Saving;

/// <summary>
/// The places for loose items of the houses whose interior a save holds: the building-list entries with an ITEM_PLACEMENT_GROUP, by the house they
/// stand in (docs/formats/save.md "Zone files", serialised interiors). Each layout slot (<see cref="TownItemSlot"/>) is matched to the entry of its
/// group at its spot, and an entry serves one slot once: a house furnished again later starts with new places. Serial phases only.
/// </summary>
internal sealed class SavedPlaces
{
    /// <summary>
    /// How near in XZ an entry must stand to its slot (<b>Observed</b>: 0, as the furniture of <see cref="SavedPieces"/>).
    /// </summary>
    const float Reach = SavedPieces.Reach;

    /// <summary>
    /// The entries no slot has taken, by their house's handle (container and slot).
    /// </summary>
    readonly Dictionary<(int C, int I), List<SavedPlace>> _byHouse = [];

    /// <summary>
    /// Indexes the places of <paramref name="zones"/>; a zone that loads fresh has none (<see cref="SavedPiece.Fresh"/>).
    /// </summary>
    public SavedPlaces(IEnumerable<SaveZone> zones)
    {
        foreach (var zone in zones)
            if (zone.BuildingList is { } list && !list.Bools.ContainsKey("imported")) Add(zone, list);
    }

    /// <summary>
    /// Takes the entry of <paramref name="slot"/> in the house of saved state <paramref name="house"/>: the nearest of its group within
    /// <see cref="Reach"/>, its height compared as the original saves it (<see cref="InteriorSave.GroupPosition"/>); null for none.
    /// </summary>
    public SavedPlace? Take(World world, FcsRecord house, TownItemSlot slot) => Take(world, house, slot.GroupId, slot.Position);

    /// <summary>
    /// <see cref="Take(World, FcsRecord, TownItemSlot)"/> for a slot of group <paramref name="groupId"/> at <paramref name="position"/>.
    /// </summary>
    public SavedPlace? Take(World world, FcsRecord house, string groupId, Vector3 position)
    {
        var hand = Hand.Read(house, "handle");
        if (hand.IsNull || !_byHouse.TryGetValue((hand.C, hand.I), out var places)) return null;

        var at = InteriorSave.GroupPosition(world, position);
        SavedPlace? found = null;
        float best = float.MaxValue;
        foreach (var place in places)
        {
            var spot = place.Entry.Position;
            if (place.Entry.Target != groupId || Vector2.DistanceSquared(new(spot.X, spot.Z), new(at.X, at.Z)) > Reach * Reach) continue;

            float d = Vector3.DistanceSquared(spot, at);
            if (d < best) (found, best) = (place, d);
        }

        if (found is not null) places.Remove(found);
        return found;
    }

    /// <summary>
    /// Drops the entries of a zone that starts again (a replaced town's, <see cref="Items.ItemSlots.ResetZone"/>).
    /// </summary>
    public void Forget(ZoneCoordinate zone)
    {
        foreach (var places in _byHouse.Values) places.RemoveAll(p => p.Zone.Coordinate == zone);
    }

    /// <summary>
    /// Indexes the entries of one zone's building list.
    /// </summary>
    void Add(SaveZone zone, FcsRecord list)
    {
        var byId = new Dictionary<string, FcsRecord>(zone.File.Records.Count, StringComparer.Ordinal);
        bool any = false;
        foreach (var r in zone.File.Records)
        {
            byId.TryAdd(r.StringId, r);
            any |= r.RecordType == FcsRecordType.ItemPlacementGroup;
        }

        if (!any) return;

        foreach (var entry in list.Instances)
        {
            foreach (string id in entry.States)
            {
                if (!byId.TryGetValue(id, out var group) || group.RecordType != FcsRecordType.ItemPlacementGroup) continue;

                var house = Hand.Read(group, "isInsideBuilding");
                if (!_byHouse.TryGetValue((house.C, house.I), out var places)) _byHouse[(house.C, house.I)] = places = [];
                places.Add(new SavedPlace(zone, entry, group, SaveGroundItems.ReadPlaced(zone.File, byId, group)));
            }
        }
    }
}

/// <summary>
/// A place for a loose item in a saved interior (<see cref="SavedPlaces"/>): its zone file, building-list entry and ITEM_PLACEMENT_GROUP, and the
/// item it holds (null: none).
/// </summary>
internal sealed record SavedPlace(SaveZone Zone, FcsInstance Entry, FcsRecord Group, SaveGroundItem? Item)
{
    /// <summary>
    /// The absolute game hour the next item comes at (0 while it holds one, and for a place not filled yet).
    /// </summary>
    public float RespawnTime => Group.Floats.GetValueOrDefault("respawn time");
}
