using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// Interiors joined to the street, on zones of the install built alone (docs/game/pathfinding.md "Door painters", "Join sweep", "Inner seams"): door
/// painters swept into the hull and the polygon winding in double give the Sho-Battai Longhouses, Storm House Lagoon and Heft's bar their door joins,
/// the seed ray rule on floor-0/1 parts keeps the Hive village's ground, and the seam rule joins Storm House 27.22's ramp to its door landing.
/// </summary>
[Slow]
[Collection(InstallNavmeshCollection.Name)]
public class DoorJoinTests
{
    /// <summary>
    /// Guards <see cref="SitesCache"/>.
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// Each zone's interior sites by key, gathered once.
    /// </summary>
    static readonly Dictionary<ZoneCoordinate, Dictionary<string, Site>> SitesCache = [];

    /// <summary>
    /// An interior site's gathered door painters and kind.
    /// </summary>
    sealed record Site(int Painters, bool Doorless, bool Destroyed);

    /// <summary>
    /// The interior sites of <paramref name="zone"/> by key, gathered with the shared settings.
    /// </summary>
    static Dictionary<string, Site> Sites(ZoneCoordinate zone)
    {
        lock (Gate)
        {
            if (SitesCache.TryGetValue(zone, out var cached)) return cached;

            using var gatherer = InstallNavmesh.Gatherer();
            var settings = InstallNavmesh.Settings;
            var step = NavMeshPipeline.InteriorTileStep * settings.CellSize;
            var sites = new Dictionary<string, Site>();
            foreach (var site in gatherer.InteriorSites(zone))
            {
                if (gatherer.GatherInterior(site, step, agentHeight: settings.AgentHeight) is { InteriorOf: { } key } g)
                    sites[key] = new Site(g.Painters.Count, g.InteriorDoorless, g.InteriorDestroyed);
            }

            return SitesCache[zone] = sites;
        }
    }

    /// <summary>
    /// The zone with its kept set resolved as the game publishes a zone loaded alone, for path queries.
    /// </summary>
    static NavQuery Query(BuiltZoneNav b) => new(NavWorld.Empty.With(b.Alone));

    /// <summary>
    /// Each interior's polygon range in the combined mesh (the exterior's polygons come first).
    /// </summary>
    static IEnumerable<(InteriorMesh Interior, int First)> Ranges(BuiltZoneNav b)
    {
        int first = b.Full.PolygonCount - b.Inner.Sum(i => i.Mesh.PolygonCount);
        foreach (var interior in b.Inner)
        {
            yield return (interior, first);
            first += interior.Mesh.PolygonCount;
        }
    }

    static readonly (int X, int Z, int Painted, string[] DoorToDoor)[] DoorZones =
    [
        (43, 11, 21, ["43.11:12-Newwworld-INGAME", "43.11:5563-Newwworld-INGAME", "43.11:5565-Newwworld-INGAME", "43.11:2-Newwworld-INGAME"]),
        (47, 16, 10, ["47.16:241-Newwworld-INGAME"]),
        (48, 45, 6, ["48.45:9-rebirth-INGAME"]),
    ];

    [Fact]
    public void Every_intact_interior_with_a_door_painter_is_joined_to_the_exterior()
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found");
        Assert.All(DoorZones, d => AllJoined(d.X, d.Z, d.Painted, d.DoorToDoor));
    }

    static void AllJoined(int x, int z, int painted, string[] doorToDoor)
    {
        var zone = new ZoneCoordinate(x, z);
        var b = InstallNavmesh.Zone(zone);
        var mesh = b.Full;
        int exterior = mesh.PolygonCount - b.Inner.Sum(i => i.Mesh.PolygonCount);
        var expected = Sites(zone)
            .Where(s => s.Value.Painters > 0 && !s.Value.Doorless && !s.Value.Destroyed)
            .Select(s => s.Key)
            .ToHashSet();
        Assert.Equal(painted, expected.Count);
        Assert.Superset(doorToDoor.ToHashSet(), expected);
        var unjoined = new List<string>();
        var doorJoined = new HashSet<string>();
        foreach (var (interior, first) in Ranges(b))
        {
            if (interior.Key is not { } key || !expected.Remove(key)) continue;
            bool joined = false;
            for (int p = first; p < first + interior.Mesh.PolygonCount; p++)
            {
                var links = mesh.LinksOf(p);
                for (int i = 1; i < links.Length; i += 2)
                {
                    if (links[i] >= exterior) continue;
                    joined = true;
                    if (mesh.Areas[p] == NavArea.Door && mesh.Areas[links[i]] == NavArea.Door) doorJoined.Add(key);
                }
            }
            if (!joined) unjoined.Add(key);
        }
        // A painted interior that built no polygon is not in the build at all.
        Assert.True(expected.Count == 0, $"{x}.{z}: interiors with a door painter missing from the build: {string.Join(", ", expected)}");
        Assert.True(unjoined.Count == 0, $"{x}.{z}: interiors with a door painter joining nothing: {string.Join(", ", unjoined)}");
        // The interiors the painter sweep and the winding fix mended join door polygon to door polygon
        // (not only through the doorway or approach fallbacks).
        var notDoorJoined = doorToDoor.Where(k => !doorJoined.Contains(k));
        Assert.True(doorToDoor.All(doorJoined.Contains), $"{x}.{z}: no door-to-door join for {string.Join(", ", notDoorJoined)}");
    }

    [Fact]
    public void A_path_from_the_street_reaches_the_upper_floor_of_hefts_bar()
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found");
        // Heft's bar, the Outpost s-III 47.16:241-Newwworld-INGAME (issue #130): its door leaf stands outside the hull;
        // the street south of its door, the upper floor at 1187 over the ground floor at 1141.
        var heft = InstallNavmesh.Zone(new ZoneCoordinate(47, 16));
        var path = Query(heft).FindPath(new Vector3(70150, 1104, -70800), new Vector3(70200, 1187, -70660));
        Assert.True(path.Found, "no path from the street to the bar's upper floor");
        Assert.InRange(path.Points[^1].Y, 1185f, 1189f);
        Assert.InRange(path.Points[0].Y, 1100f, 1108f);
    }
}
