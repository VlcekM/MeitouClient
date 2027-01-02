using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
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
    /// excluded), 0 when the world has none. A tie goes to the player town, then to the lower index. The seat search of an idle character asks it of
    /// every seat, so the level's towns are looked up in a grid (<see cref="PopulationData.NonNestIndex"/>).
    /// </summary>
    public static int NearestKey(World world, Vector3 at)
    {
        var here = new Vector2(at.X, at.Z);
        var (town, best) = world.Buildings.NearestTown(here);
        int found = town?.Number ?? 0;

        if (world.SystemOf<PopulationSystem>()?.Data is not { } data) return found;

        var (site, d2) = data.NonNestIndex.Nearest(here);
        return site >= 0 && d2 < best ? -(data.Sites[site].Index + 1) : found;
    }

    /// <summary>
    /// The index of the closest non-nest level town in <paramref name="data"/> whose radius contains <paramref name="at"/> (horizontal distance),
    /// with its distance in <paramref name="bestDistance"/>; -1 when none contains it.
    /// </summary>
    internal static int ClosestContainingLevelSite(PopulationData data, Vector3 at, out float bestDistance)
    {
        int closest = -1;
        bestDistance = float.MaxValue;
        foreach (var town in data.Sites)
        {
            if (town.Town.Type is TownType.Nest or TownType.NestMarker) continue;

            float distance = Vector2.Distance(new Vector2(town.Position.X, town.Position.Z), new Vector2(at.X, at.Z));
            if (distance > town.Radius || distance >= bestDistance) continue;

            (closest, bestDistance) = (town.Index, distance);
        }

        return closest;
    }

    /// <summary>
    /// An outpost the faction owns in the live world, excluding placed towns and hibernated settlements.
    /// </summary>
    internal static bool IsOwnedOutpost(World world, PlayerTown town, int faction) =>
        town.Owner == faction && IsActiveOutpost(world, town);

    /// <summary>
    /// Count the outposts the faction sees in Plots, optionally stopping at the raid scaling limit.
    /// </summary>
    internal static int CountOutposts(World world, int faction, int limit = int.MaxValue)
    {
        int count = 0;
        foreach (var town in world.Buildings.Towns)
        {
            if (!IsOwnedOutpost(world, town, faction)) continue;
            if (++count == limit) break;
        }

        return count;
    }

    /// <summary>
    /// A player-built settlement present in the live world.
    /// </summary>
    internal static bool IsActiveOutpost(World world, PlayerTown town) =>
        !town.Twin && !world.Buildings.IsTownHibernated(town.Number);

    /// <summary>
    /// The town a building belongs to: its outpost (<see cref="MemberKey"/>: its own, else its root building's, as furniture and mounted turrets
    /// can be saved without one) while that exists; a building of the level data without one is <see cref="LevelOwned"/> (its level town's, by its
    /// saved handle in the original), and so is one whose saved handle names a live town that is no player outpost
    /// (<see cref="BuildSite.ForeignTown"/>: a level town or NO_TOWN), its root's counting as its own; any other building (a handle that is null or
    /// dangling, as after an overlapping outpost was removed on load) takes the town nearest its root (<see cref="NearestKey"/>).
    /// </summary>
    public static int KeyOf(World world, BuildSite site)
    {
        if (site.Town != 0 && world.Buildings.FindTown(site.Town) is not null) return site.Town;

        var root = world.Buildings.TownRoot(site);
        if (site.Town == 0 && root.Town != 0 && world.Buildings.FindTown(root.Town) is not null) return root.Town;

        return root.LevelPlacement is not null || (site.ForeignTown ?? root.ForeignTown) is not null
            ? LevelOwned
            : NearestKey(world, root.Position);
    }

    /// <summary>
    /// The town <paramref name="site"/> belongs to (<see cref="KeyOf"/>) as a <see cref="CampaignTown"/> (<see cref="TownOfKey"/>): a house of the
    /// level data the player holds, and what stands in it, that house's level town (<see cref="Locks.FixtureRegistry.LevelTownOf"/>).
    /// </summary>
    public static CampaignTown TownOf(World world, BuildSite site)
    {
        int key = KeyOf(world, site);
        return key == LevelOwned && world.Buildings.TownRoot(site) is { LevelPlacement: not null } house
            ? world.Fixtures.LevelTownOf(house.Id)
            : TownOfKey(key);
    }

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
    /// Adds to <paramref name="byFaction"/> every faction's held plot outposts from the buildings <paramref name="from"/> up to
    /// <paramref name="to"/> of <see cref="BuildingRegistry.All"/>: one pass for every faction.
    /// </summary>
    internal static void CollectPlotOutposts(World world, Dictionary<int, HashSet<int>> byFaction, int from, int to)
    {
        if (!world.Landlords) return;

        for (int i = from; i < to; i++)
        {
            var site = world.Buildings.All[i];
            if (site.Owner < 0 || site.Container is not null) continue;

            // The plot's own outpost, its root's, before its record tests, which cost more: nearly every building stands in none or its owner's.
            if (MemberTown(world, world.Buildings.TownRoot(site)) is not { } member || member.Owner == site.Owner) continue;
            if (PropertyScope.PlotRefOf(world, site.Id, site.Owner) is not { } plot || plot.Town <= 0) continue;
            if (world.Buildings.FindTown(plot.Town) is not { } town || town.Owner == site.Owner) continue;

            if (!byFaction.TryGetValue(site.Owner, out var set)) byFaction[site.Owner] = set = [];
            set.Add(plot.Town);
        }
    }

    /// <summary>
    /// The outpost <paramref name="site"/> is a plot of when <paramref name="faction"/> owns it (<see cref="PropertyScope.PlotRefOf"/>); 0 otherwise.
    /// </summary>
    static int PlotTown(World world, BuildSite site, int faction) =>
        site.Owner == faction && site.Container is null && PropertyScope.PlotRefOf(world, site.Id, faction) is { } plot ? plot.Town : 0;

    /// <summary>
    /// The canonical building key of <paramref name="site"/>'s <see cref="BuildSite.Container"/> (a player site's id, or a level building's
    /// zone-qualified <see cref="BuildingKey"/>), or null when <paramref name="site"/> has no container. Furniture placed in Meitou names a level
    /// building by its bare instance id, whereas saves from the original and <see cref="Locks.FixtureRegistry"/> key by <see cref="BuildingKey"/>.
    /// </summary>
    internal static string? ContainerKeyOf(World world, BuildSite site) =>
        site.Container is { Length: > 0 } container ? HostKeyOf(world, site, container) : null;

    /// <summary>
    /// The canonical building key of <paramref name="site"/>'s <see cref="BuildSite.Parent"/> (<see cref="ContainerKeyOf"/>), or null when
    /// <paramref name="site"/> stands outdoors.
    /// </summary>
    internal static string? ParentKeyOf(World world, BuildSite site) =>
        site.Parent is { Length: > 0 } parent ? HostKeyOf(world, site, parent) : null;

    /// <summary>
    /// The zone whose file a save being written lists <paramref name="site"/> in: that of the building it stands in, which can reach over a zone
    /// border (docs/formats/save.md "Player-built buildings"), else its own (<see cref="BuildSite.OwnFileZone"/>).
    /// </summary>
    internal static ZoneCoordinate FileZoneOf(World world, BuildSite site)
    {
        const int maxDepth = 64;
        var current = site;
        for (int depth = 0; depth < maxDepth; depth++)
        {
            if (ParentKeyOf(world, current) is not { } host || host == current.Id) return current.OwnFileZone;
            if (world.Buildings.Find(host) is { } built)
            {
                current = built;
                continue;
            }

            return BuildingKey.ZoneOf(host) ?? current.OwnFileZone;
        }

        return current.OwnFileZone;
    }

    /// <summary>
    /// <paramref name="site"/>'s <see cref="BuildingKey"/> in a save being written (<see cref="FileZoneOf"/>).
    /// </summary>
    internal static string FileKeyOf(World world, BuildSite site) => BuildingKey.Of(FileZoneOf(world, site), site.Id);

    /// <summary>
    /// The one way to read which building <paramref name="container"/> (<see cref="BuildSite.Parent"/> or <see cref="BuildSite.MountedOn"/>) of
    /// <paramref name="site"/> names, as its canonical key; never qualify the id with the site's own zone directly, as a house on a zone border is
    /// the next zone's and a building of the site's zone can carry the same id (#4175). A full <see cref="BuildingKey"/> or player site id is taken
    /// as it is, else a bare level instance id is qualified with the zone of the nearest building with that id
    /// (<see cref="PopulationData.NearestBuilding"/>, or a property outside the towns), or <paramref name="site"/>'s zone when none is known.
    /// </summary>
    internal static string HostKeyOf(World world, BuildSite site, string container)
    {
        if (container.Contains(':') || world.Buildings.Find(container) is not null) return container;

        int buildings = world.SystemOf<PopulationSystem>()?.Data?.BuildingsRevision ?? -1;
        long ids = world.Fixtures.IdsRevision;
        if (site.Host is { } known && known.Container == container && known.At == site.Position && known.Buildings == buildings && known.Ids == ids)
            return known.Key;

        string key = NearestHostKey(world, site, container);
        site.Host = new(container, site.Position, buildings, ids, key);
        return key;
    }

    /// <summary>
    /// The key of the building nearest <paramref name="site"/> with instance id <paramref name="container"/> (<see cref="HostKeyOf"/>).
    /// </summary>
    static string NearestHostKey(World world, BuildSite site, string container)
    {
        string sameZone = BuildingKey.Of(site.Zone, container);
        if (ConstructionSystem.NearestLevelBuilding(world, container, site.Position)?.Building is not { } nearest || nearest.Key == sameZone)
            return sameZone;

        return world.Fixtures.PropertyPosition(sameZone) is { } pos
            && DistanceSquaredXz(pos, site.Position) < DistanceSquaredXz(nearest.Position, site.Position) ? sameZone : nearest.Key;
    }

    /// <summary>
    /// Squared horizontal distance between <paramref name="a"/> and <paramref name="b"/>.
    /// </summary>
    static float DistanceSquaredXz(Vector3 a, Vector3 b) => Vector2.DistanceSquared(new(a.X, a.Z), new(b.X, b.Z));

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
