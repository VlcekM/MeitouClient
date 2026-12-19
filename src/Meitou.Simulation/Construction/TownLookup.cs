using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Which town a building or a point belongs to (<c>FUN_1400f6c20</c>, <c>FUN_1409f9100</c>, <c>FUN_1409f9180</c>, <b>Observed</b>): the town of the
/// building's root object when its handle resolves (a player outpost, a level town or NO_TOWN), else the NEAREST non-nest town by horizontal
/// distance, whatever its owner and however far (a null handle, or one whose town is gone).
/// </summary>
public static class TownLookup
{
    /// <summary>
    /// The key <see cref="KeyOf"/> gives a building of a town of the level data that has no player town number (a bought NPC-town house).
    /// </summary>
    public const int LevelOwned = int.MinValue;

    /// <summary>
    /// The nearest town to <paramref name="at"/> by horizontal distance: a player town's number, a town of the level data <c>-(index + 1)</c> (nests
    /// excluded), 0 when the world has none. A tie goes to the player town, then to the lower index.
    /// </summary>
    public static int NearestKey(World world, Vector3 at)
    {
        int found = 0;
        float best = float.MaxValue;
        var here = new Vector2(at.X, at.Z);
        foreach (var t in world.Buildings.Towns)
        {
            float d = Vector2.DistanceSquared(new Vector2(t.Position.X, t.Position.Z), here);
            if (d < best) (found, best) = (t.Number, d);
        }

        if (world.SystemOf<PopulationSystem>()?.Data.Sites is not { } sites) return found;

        foreach (var t in sites)
        {
            if (t.Town.Type is TownType.Nest or TownType.NestMarker) continue;

            float d = Vector2.DistanceSquared(new Vector2(t.Position.X, t.Position.Z), here);
            if (d < best) (found, best) = (-(t.Index + 1), d);
        }

        return found;
    }

    /// <summary>
    /// The town a building belongs to: its <see cref="BuildSite.Town"/> while that outpost exists; a building of the level data without one is
    /// <see cref="LevelOwned"/> (its level town's, by its saved handle in the original), and so is a building whose saved handle names a live town that
    /// is no player outpost (<see cref="BuildSite.ForeignTown"/>: a level town or NO_TOWN); any other building (a handle that is null or dangling, as
    /// after an overlapping outpost was removed on load) takes the nearest town (<see cref="NearestKey"/>).
    /// </summary>
    public static int KeyOf(World world, BuildSite site)
    {
        if (site.Town != 0 && world.Buildings.FindTown(site.Town) is not null) return site.Town;

        return site.LevelPlacement is not null || site.ForeignTown is not null ? LevelOwned : NearestKey(world, site.Position);
    }

    /// <summary>
    /// The town <paramref name="site"/> belongs to (<see cref="KeyOf"/>) as a <see cref="CampaignTown"/> (<see cref="TownOfKey"/>).
    /// </summary>
    public static CampaignTown TownOf(World world, BuildSite site) => TownOfKey(KeyOf(world, site));

    /// <summary>
    /// A town key of <see cref="KeyOf"/> or <see cref="NearestKey"/> as a <see cref="CampaignTown"/>: a player outpost, a town of the level data; none
    /// for 0 (no town) and for <see cref="LevelOwned"/>, whose town the key does not name.
    /// </summary>
    public static CampaignTown TownOfKey(int key) =>
        key > 0
            ? CampaignTown.OfPlayer(key)
            : key is < 0 and not LevelOwned
                ? CampaignTown.OfSite(-key - 1)
                : CampaignTown.None;

    /// <summary>
    /// The player outpost a building belongs to (<see cref="KeyOf"/>); null when it belongs to a town of the level data or to none.
    /// </summary>
    public static PlayerTown? PlayerTownOf(World world, BuildSite site) =>
        KeyOf(world, site) is > 0 and var key ? world.Buildings.FindTown(key) : null;

    /// <summary>
    /// The outpost number <paramref name="site"/> belongs to by membership, never by distance: its own <see cref="BuildSite.Town"/>, else its root
    /// building's (furniture loaded without one); 0 for none.
    /// </summary>
    public static int MemberKey(BuildingRegistry reg, BuildSite site) => site.Town != 0 ? site.Town : reg.TownRoot(site).Town;

    /// <summary>
    /// The outpost <paramref name="site"/> belongs to by membership (<see cref="MemberKey"/>); null for none or one that is gone.
    /// </summary>
    public static PlayerTown? MemberTown(World world, BuildSite site) =>
        MemberKey(world.Buildings, site) is > 0 and var key ? world.Buildings.FindTown(key) : null;

    /// <summary>
    /// Whether <paramref name="faction"/>, not the owner of outpost <paramref name="town"/>, holds a house of it as a plot (bought on the house
    /// market or given, docs/simulation.md "Eminent domain", <see cref="PropertyScope.PlotRefOf"/>): its characters may come and go there.
    /// </summary>
    public static bool HoldsIn(World world, PlayerTown town, int faction)
    {
        if (faction < 0 || faction == town.Owner) return false;
        if (world.Players.InnRentals.HasTenantInTown(world, town.Number, faction)) return true;

        foreach (var site in world.Buildings.All)
        {
            if (PlotTown(world, site, faction) == town.Number) return true;
        }

        return false;
    }

    /// <summary>
    /// Adds to <paramref name="into"/> every outpost <paramref name="faction"/> holds a house in (<see cref="HoldsIn"/>), in one pass over the
    /// buildings.
    /// </summary>
    public static void HeldOutposts(World world, int faction, HashSet<int> into)
    {
        if (faction < 0) return;

        world.Players.InnRentals.TenantTowns(world, faction, into);
        foreach (var site in world.Buildings.All)
        {
            if (PlotTown(world, site, faction) is > 0 and var town) into.Add(town);
        }

        into.RemoveWhere(number => world.Buildings.FindTown(number) is not { } town || town.Owner == faction);
    }

    /// <summary>
    /// The outpost <paramref name="site"/> is a plot of when <paramref name="faction"/> owns it (<see cref="PropertyScope.PlotRefOf"/>); 0 otherwise.
    /// </summary>
    static int PlotTown(World world, BuildSite site, int faction) =>
        site.Owner == faction && site.Container is null && PropertyScope.PlotRefOf(world, site.Id, faction) is { } plot ? plot.Town : 0;

    /// <summary>
    /// The outpost whose gate <paramref name="building"/> is (by membership), when <paramref name="faction"/> holds a house in it
    /// (<see cref="HoldsIn"/>): the faction may open and close that gate; null otherwise.
    /// </summary>
    public static PlayerTown? HeldGateTown(World world, string? building, int faction)
    {
        if (building is null || world.Buildings.Find(building) is not { Container: null } site) return null;
        if (world.SystemOf<ConstructionSystem>()?.FunctionKey(site.Record) != TownRefit.Gate) return null;

        return MemberTown(world, site) is { Twin: false } town && town.Owner == site.Owner && HoldsIn(world, town, faction) ? town : null;
    }
}
