using Meitou.Data.World;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Towns;

/// <summary>
/// Town buildings added and taken away while the world runs (the level editor, docs/game/level-editor.md "Simulation side"), on the simulation thread
/// at a tick boundary (<see cref="DebugPlaceBuilding"/>, <see cref="DebugClearBuilding"/>). The town's list in <see cref="PopulationData"/> is
/// replaced by a changed copy; a town the registries already hold (<see cref="Locks.FixtureRegistry.IsRegistered"/>) gets the building registered or
/// removed at once, any other when it is first registered, from the list. So are whole towns (<see cref="DebugPutTown"/>,
/// <see cref="DebugRemoveTown"/>).
/// </summary>
static class TownEdits
{
    /// <summary>
    /// Places <paramref name="building"/> in <paramref name="town"/>, replacing a building of the same key, and registers it when the town
    /// is registered. A building the level editor moved (<paramref name="movedFrom"/>, its key before) replaces that one and keeps its containers'
    /// contents; where its layout was edited too, <paramref name="pieces"/> says which object each is now (<see
    /// cref="DebugPlaceBuilding.Pieces"/>).
    /// </summary>
    public static void Place(World world, PopulationData data, string town, TownBuilding building, string? movedFrom = null,
        IReadOnlyDictionary<string, string>? pieces = null)
    {
        var contents = movedFrom is null ? null : Renamed(world.Fixtures.ContentsOf(movedFrom), pieces);
        if (movedFrom is not null && movedFrom != building.Key) Clear(world, data, movedFrom, takeSlotItems: true);
        Clear(world, data, building.Key, takeSlotItems: movedFrom is not null);   // a key placed again replaces the old one

        if (data.PutBuilding(town, building) is not (>= 0 and var site)) return;
        world.Fixtures.RegisterAdded(world, data, site, building);
        if (contents is not null) world.Fixtures.RestoreContents(building.Key, contents);
        world.Fixtures.RelistRuin(building);
        world.ItemSlots.PlaceBuilding(world, data, site, building);
    }

    /// <summary>
    /// The containers' contents by the ids the containers have in the edited layouts, those of the objects that are gone left out; as they are
    /// without <paramref name="pieces"/>.
    /// </summary>
    static Dictionary<string, List<Items.ItemInstance>> Renamed(Dictionary<string, List<Items.ItemInstance>> contents,
        IReadOnlyDictionary<string, string>? pieces)
    {
        if (pieces is null) return contents;

        var renamed = new Dictionary<string, List<Items.ItemInstance>>(StringComparer.Ordinal);
        foreach (var (id, items) in contents)
        {
            // The building's own store has no id after its key.
            if (id.Length == 0) renamed[id] = items;
            else if (pieces.TryGetValue(id, out string? now)) renamed[now] = items;
        }

        return renamed;
    }

    /// <summary>
    /// Takes the building of <paramref name="key"/> away, and removes it from the registries when its town is registered; with
    /// <paramref name="takeSlotItems"/> the items lying in its item slots go too (a building the level editor moved), else they stay on the ground.
    /// </summary>
    public static void Clear(World world, PopulationData data, string key, bool takeSlotItems = false)
    {
        if (data.TakeBuilding(key) is not ( >= 0 and var site, { } taken)) return;
        if (!world.Fixtures.IsRegistered(site)) return;
        world.Fixtures.RemoveBuilding(world, key);
        if (takeSlotItems) world.ItemSlots.EmptyBuilding(world, taken);
        else world.ItemSlots.RemoveBuilding(taken);
    }

    /// <summary>
    /// Places <paramref name="town"/>, or stands the one of its instance id elsewhere, with nobody made for it: as in the original, only a zone
    /// loading makes a town's residents.
    /// </summary>
    public static void PutTown(World world, PopulationData data, TownPlacement town, IReadOnlyList<ZoneCoordinate> zones)
    {
        int count = data.Sites.Count;
        if (data.PutTown(town, zones) is not (>= 0 and var site)) return;

        world.SystemOf<PopulationSystem>()?.TownPut(world, site);
        if (site == count) world.SystemOf<Trading.TradeSystem>()?.TownAdded(world);
    }

    /// <summary>
    /// Takes the town with placement id <paramref name="town"/> off the map; its people stay where they are.
    /// </summary>
    public static void RemoveTown(World world, PopulationData data, string town)
    {
        if (data.RemoveTown(town) is >= 0 and var site) world.SystemOf<PopulationSystem>()?.TownsMoved(site);
    }
}