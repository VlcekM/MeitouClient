using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;
using Meitou.Simulation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// Builder, pruner and queries on synthetic zones (no game install needed).
/// </summary>
public class NavigationTests
{
    static readonly NavBuildSettings Settings = new() { Threads = 4 };

    /// <summary>
    /// A zone with flat ground at the given height; add obstacles and seeds, then build.
    /// </summary>
    sealed class Scene
    {
        public readonly ZoneGeometry G;

        public Scene(ZoneCoordinate zone, float groundY = 10)
        {
            var (ox, oz) = WorldLayout.ZoneOrigin(zone);
            G = new ZoneGeometry
            {
                Zone = zone,
                ZoneMin = new((float)ox, (float)oz),
                ZoneMax = new((float)ox + WorldLayout.ZoneSize, (float)oz + WorldLayout.ZoneSize),
                Margin = 72,
            };
            float m = 72;
            Quad(new(G.ZoneMin.X - m, groundY, G.ZoneMin.Y - m), new(G.ZoneMax.X + m, groundY, G.ZoneMax.Y + m), NavArea.Ground);
        }

        public float X0 => G.ZoneMin.X;
        public float Z0 => G.ZoneMin.Y;

        /// <summary>
        /// A horizontal rectangle facing up.
        /// </summary>
        public void Quad(Vector3 min, Vector3 max, byte area)
        {
            int a = G.AddVertex(new(min.X, min.Y, min.Z)), b = G.AddVertex(new(max.X, min.Y, min.Z));
            int c = G.AddVertex(new(max.X, min.Y, max.Z)), d = G.AddVertex(new(min.X, min.Y, max.Z));
            G.AddTriangle(a, d, c, area);
            G.AddTriangle(a, c, b, area);
        }

        /// <summary>
        /// A solid obstacle: the six faces as cutting triangles, outward-facing.
        /// </summary>
        public void Box(Vector3 min, Vector3 max)
        {
            var v = new int[8];
            for (int i = 0; i < 8; i++)
                v[i] = G.AddVertex(new((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z));

            int[][] quads = [[0, 4, 6, 2], [1, 3, 7, 5], [0, 1, 5, 4], [2, 6, 7, 3], [0, 2, 3, 1], [4, 5, 7, 6]];

            foreach (var q in quads)
            {
                G.AddTriangle(v[q[0]], v[q[1]], v[q[2]], NavArea.Null);
                G.AddTriangle(v[q[0]], v[q[2]], v[q[3]], NavArea.Null);
            }

            G.Carvers.Add(new NavVolume([new(min.X, min.Z), new(max.X, min.Z), new(max.X, max.Z), new(min.X, max.Z)], min.Y, max.Y));
        }

        public ZoneNavMesh Build(bool dropPruned = true)
        {
            var mesh = ZoneNavMeshBuilder.Build(G, Settings, out _);
            return dropPruned ? mesh.WithoutPruned() : mesh;
        }
    }

    static PathResult Route(NavWorld w, Vector3 a, Vector3 b, NavAgent? agent = null) => new NavQuery(w).FindPath(a, b, agent);

    static float Length(IReadOnlyList<Vector3> p)
    {
        float l = 0;
        for (int i = 1; i < p.Count; i++) l += Vector3.Distance(p[i - 1], p[i]);

        return l;
    }

    static bool CoversPoint(ZoneNavMesh m, float x, float z)
    {
        var l = new List<int>();
        m.PolygonsAt(x, z, l);
        return l.Count > 0;
    }

    [Fact]
    public void An_obstacle_is_cut_out_and_paths_go_around_it()
    {
        var s = new Scene(new(32, 32));
        float cx = s.X0 + 2300, cz = s.Z0 + 2300;
        s.Box(new(cx - 100, 0, cz - 100), new(cx + 100, 80, cz + 100));
        s.G.Seeds.Add(new(s.X0 + 500, 10, s.Z0 + 500));
        var mesh = s.Build();
        Assert.False(CoversPoint(mesh, cx, cz));
        Assert.True(CoversPoint(mesh, cx + 140, cz));
        var world = NavWorld.Empty.With(mesh);
        var a = new Vector3(cx - 400, 10, cz);
        var b = new Vector3(cx + 400, 10, cz);
        var path = Route(world, a, b);
        Assert.True(path.Found);
        Assert.True(Length(path.Points) > 800 + 30, $"length {Length(path.Points)}");   // round a corner: at least 832

        // No leg of the path passes through the box.
        for (int i = 1; i < path.Points.Count; i++)
        {
            for (int k = 0; k <= 20; k++)
            {
                var p = Vector3.Lerp(path.Points[i - 1], path.Points[i], k / 20f);
                Assert.False(Math.Abs(p.X - cx) < 98 && Math.Abs(p.Z - cz) < 98, $"point {p}");
            }
        }
    }

    [Fact]
    public void A_landing_crossing_a_zone_border_does_not_keep_the_rail_beside_it()
    {
        var west = new ZoneCoordinate(31, 32);
        var east = new ZoneCoordinate(32, 32);
        var full = new Dictionary<ZoneCoordinate, ZoneNavMesh>
        {
            [west] = Landing(31, -20, true),
            [east] = Landing(32, 0, false),
        };

        var kept = ZoneKeptClosure.Resolve(full, Settings);
        Assert.Equal(new[] { true, false }, kept[west]);
        Assert.Equal(new[] { true, false }, kept[east]);

        // The landing and the rail each continue across x = 0. Only the west landing has a seed.
        static ZoneNavMesh Landing(int zoneX, float x, bool seeded) => new()
        {
            ZoneX = zoneX, ZoneZ = 32, BoundsMin = new(x, 0), BoundsMax = new(x + 20, 60),
            Vertices =
            [
                new(x, 30, 10), new(x + 20, 30, 10), new(x + 20, 30, 40), new(x, 30, 40),
                new(x, 45, 40), new(x + 20, 45, 40), new(x + 20, 45, 50), new(x, 45, 50),
            ],
            Polygons = [[0, 1, 2, 3], [4, 5, 6, 7]],
            Neighbours = [[-1, -1, -1, -1], [-1, -1, -1, -1]],
            Areas = [NavArea.Ground, NavArea.Ground],
            Kept = [seeded, false],
        };
    }

    [Fact]
    public void Paths_cross_a_zone_border()
    {
        var left = new Scene(new(31, 32));
        var right = new Scene(new(32, 32));
        left.G.Seeds.Add(new(left.X0 + 500, 10, left.Z0 + 500));
        right.G.Seeds.Add(new(right.X0 + 500, 10, right.Z0 + 500));
        var world = NavWorld.Empty.With(left.Build()).With(right.Build());
        var a = new Vector3(left.X0 + 4000, 10, left.Z0 + 2000);
        var b = new Vector3(right.X0 + 600, 10, right.Z0 + 2600);
        var path = Route(world, a, b);
        Assert.True(path.Found);
        Assert.InRange(Length(path.Points), Vector3.Distance(a, b) - 0.5f, Vector3.Distance(a, b) * 1.03f);
        Assert.True(world.TryGroundHeight(right.X0 + 100, right.Z0 + 100, out float h));
        Assert.InRange(h, 9, 11);

        // Removing a zone leaves the other usable and unlinked.
        var alone = world.Without(new ZoneCoordinate(32, 32));
        Assert.False(alone.Contains(new ZoneCoordinate(32, 32)));
        Assert.False(Route(alone, a, b).Found);
        Assert.True(Route(alone, a, new Vector3(left.X0 + 100, 10, left.Z0 + 100)).Found);
    }

    [Fact]
    public void Doors_are_open_ground_that_a_closed_door_blocks()
    {
        var s = new Scene(new(32, 32));
        float cx = s.X0 + 2300, cz = s.Z0 + 2300;

        // A wall across the whole zone with a 40-unit gate painted as a door.
        s.Box(new(s.X0 - 72, 0, cz - 10), new(cx - 20, 80, cz + 10));
        s.Box(new(cx + 20, 0, cz - 10), new(s.G.ZoneMax.X + 72, 80, cz + 10));
        s.G.Painters.Add(new NavVolume([new(cx - 20, cz - 10), new(cx + 20, cz - 10), new(cx + 20, cz + 10), new(cx - 20, cz + 10)], 0, 40)
        {
            Owner = "gate-1",
        });
        s.G.Seeds.Add(new(s.X0 + 500, 10, s.Z0 + 500));
        var mesh = s.Build();
        Assert.Contains(NavArea.Door, mesh.Areas);
        var world = NavWorld.Empty.With(mesh);
        var a = new Vector3(cx, 10, cz - 300);
        var b = new Vector3(cx, 10, cz + 300);
        var open = Route(world, a, b);
        Assert.True(open.Found);
        Assert.Equal(600, Length(open.Points), 0);
        Assert.False(Route(world, a, b, new NavAgent { DoorsClosed = true }).Found);

        // Live state: the door of one building instance closes and opens without a rebuild, and the cache keeps which polygons belong to it.
        Assert.Equal(["gate-1"], mesh.DoorIds!);
        Assert.All(Enumerable.Range(0, mesh.PolygonCount).Where(p => mesh.Areas[p] == NavArea.Door), p => Assert.Equal(0, mesh.DoorOf![p]));
        var doors = new NavDoors();
        var query = new NavQuery(world, doors);
        Assert.True(query.FindPath(a, b).Found);
        int version = doors.Version;
        doors.Close("gate-1");
        Assert.True(doors.Version > version);
        Assert.False(query.FindPath(a, b).Found);
        doors.Close("some-other-door");
        doors.Open("gate-1");
        Assert.True(query.FindPath(a, b).Found);

        var walk = new NavmeshWalkability((x, z) => 10);
        walk.SetWorld(world);
        Assert.True(walk.FindPath(a, b).Found);
        walk.Doors.Close("gate-1");

        // Shut out: no path, as the original moves no walker at a goal behind a locked door (docs/game/pathfinding.md "Unreachable goals").
        var shut = walk.FindPath(a, b);
        Assert.False(shut.Found);
        Assert.True(shut.Unreachable);
    }

    [Fact]
    public void An_interior_is_a_separate_mesh_joined_to_the_street_through_its_door()
    {
        var s = new Scene(new(32, 32));
        float cx = s.X0 + 2300, cz = s.Z0 + 2300;
        Vector2[] hull = [new(cx - 60, cz - 40), new(cx + 60, cz - 40), new(cx + 60, cz + 40), new(cx - 60, cz + 40)];

        // The street side: the hull is a hole, walled all round except a doorway in the west wall, which is painted as the house's door.
        s.G.Carvers.Add(new NavVolume(hull, 0, 60));
        s.Box(new(cx - 66, 0, cz - 46), new(cx + 66, 60, cz - 40));
        s.Box(new(cx - 66, 0, cz + 40), new(cx + 66, 60, cz + 46));
        s.Box(new(cx + 60, 0, cz - 40), new(cx + 66, 60, cz + 40));
        s.Box(new(cx - 66, 0, cz - 40), new(cx - 60, 60, cz - 8));
        s.Box(new(cx - 66, 0, cz + 8), new(cx - 60, 60, cz + 40));
        s.G.Painters.Add(HouseDoor(cx, cz));
        s.G.Seeds.Add(new(s.X0 + 500, 10, s.Z0 + 500));
        var exterior = ZoneNavMeshBuilder.Build(s.G, Settings, out _);

        var inside = HouseInterior(hull, cx, cz);
        Assert.Contains(NavArea.Door, inside.Areas);

        var combined = NavInteriors.Combine(exterior, [new(inside)]);
        Assert.True(combined.PolygonCount > exterior.PolygonCount);
        var world = NavWorld.Empty.With(combined.WithoutPruned());
        var street = new Vector3(cx - 200, 10, cz);
        var room = new Vector3(cx + 30, 10, cz + 10);
        var doors = new NavDoors();
        var query = new NavQuery(world, doors);

        var inward = query.FindPath(street, room);
        Assert.True(inward.Found, "no way in");

        // Straight through the doorway, not through the walls, and the way back is the same.
        Assert.InRange(Length(inward.Points), 230, 260);
        Assert.All(inward.Points.Where(p => p.X > cx - 66 && p.X < cx - 60), p => Assert.InRange(p.Z, cz - 8, cz + 8));
        var outward = query.FindPath(room, street);
        Assert.True(outward.Found, "no way out");
        Assert.InRange(Length(outward.Points), 230, 260);

        // The room is not reachable over the walls, and closing the door shuts it.
        doors.Close("house");
        Assert.False(query.FindPath(street, room).Found);
        doors.Open("house");
        Assert.True(query.FindPath(street, room).Found);

        // Cache round trip keeps the polygons and the door links.
        var dir = Path.Combine(Path.GetTempPath(), "meitou-nav-int-" + Guid.NewGuid().ToString("N"));

        try
        {
            var cache = new NavMeshCache(dir);
            uint settings = NavMeshCache.SettingsHash(Settings);
            var pruned = combined.WithoutPruned();
            cache.Save(pruned, 5, settings);
            var back = NavWorld.Empty.With(cache.TryLoad(32, 32, 5, settings)!);
            Assert.True(new NavQuery(back, doors).FindPath(street, room).Found);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// The house's doorway in its west wall, painted as the house's door.
    /// </summary>
    static NavVolume HouseDoor(float cx, float cz) =>
        new([new(cx - 72, cz - 8), new(cx - 54, cz - 8), new(cx - 54, cz + 8), new(cx - 72, cz + 8)], 0, 40) { Owner = "house" };

    /// <summary>
    /// The inside: its own floor, clipped to the hull, seeded at its inner door marker; built as one tile (the box is 192 units).
    /// </summary>
    static ZoneNavMesh HouseInterior(Vector2[] hull, float cx, float cz)
    {
        var lo = new Vector2(cx - 72, cz - 52);
        var interior = new ZoneGeometry
        {
            Zone = new(32, 32), ZoneMin = lo, ZoneMax = lo + new Vector2(192), Margin = 8,
            InteriorHull = new NavVolume(hull, 0, 60), InteriorOf = "house",
        };
        int a = interior.AddVertex(new(lo.X - 8, 10, lo.Y - 8)), b = interior.AddVertex(new(lo.X + 200, 10, lo.Y - 8));
        int c = interior.AddVertex(new(lo.X + 200, 10, lo.Y + 200)), d = interior.AddVertex(new(lo.X - 8, 10, lo.Y + 200));
        interior.AddTriangle(a, d, c, NavArea.Ground);
        interior.AddTriangle(a, c, b, NavArea.Ground);
        ZoneGeometryGatherer.AddOutsideCarvers(interior, hull);
        interior.Painters.Add(HouseDoor(cx, cz));
        interior.Seeds.Add(new(cx, 10, cz));
        return ZoneNavMeshBuilder.Build(interior, Settings with { TileCells = 96 }, out _);   // one tile: the box is 192 units
    }

    [Fact]
    public void A_doorless_interior_is_joined_through_its_open_doorway_and_a_destroyed_one_stays_an_island()
    {
        var s = new Scene(new(32, 32));
        float cx = s.X0 + 2300, cz = s.Z0 + 2300;
        Vector2[] hull = [new(cx - 60, cz - 40), new(cx + 60, cz - 40), new(cx + 60, cz + 40), new(cx - 60, cz + 40)];

        // A Hive hut: the hull is a hole in the street, walled all round except an open doorway in the west wall, with no door and no painter.
        s.G.Carvers.Add(new NavVolume(hull, 0, 60));
        s.Box(new(cx - 66, 0, cz - 46), new(cx + 66, 60, cz - 40));
        s.Box(new(cx - 66, 0, cz + 40), new(cx + 66, 60, cz + 46));
        s.Box(new(cx + 60, 0, cz - 40), new(cx + 66, 60, cz + 40));
        s.Box(new(cx - 66, 0, cz - 40), new(cx - 60, 60, cz - 8));
        s.Box(new(cx - 66, 0, cz + 8), new(cx - 60, 60, cz + 40));
        s.G.Seeds.Add(new(s.X0 + 500, 10, s.Z0 + 500));
        var exterior = ZoneNavMeshBuilder.Build(s.G, Settings, out _);

        var lo = new Vector2(cx - 72, cz - 52);
        var interior = new ZoneGeometry
        {
            Zone = new(32, 32), ZoneMin = lo, ZoneMax = lo + new Vector2(192), Margin = 8,
            InteriorHull = new NavVolume(hull, 0, 60), InteriorOf = "hut",
        };
        int a = interior.AddVertex(new(lo.X - 8, 10, lo.Y - 8)), b = interior.AddVertex(new(lo.X + 200, 10, lo.Y - 8));
        int c = interior.AddVertex(new(lo.X + 200, 10, lo.Y + 200)), d = interior.AddVertex(new(lo.X - 8, 10, lo.Y + 200));
        interior.AddTriangle(a, d, c, NavArea.Ground);
        interior.AddTriangle(a, c, b, NavArea.Ground);
        ZoneGeometryGatherer.AddOutsideCarvers(interior, hull);
        interior.Seeds.Add(new(cx, 10, cz));
        var inside = ZoneNavMeshBuilder.Build(interior, Settings with { TileCells = 96 }, out _);   // one tile: the box is 192 units
        Assert.DoesNotContain(NavArea.Door, inside.Areas);

        var street = new Vector3(cx - 200, 10, cz);
        var room = new Vector3(cx + 30, 10, cz + 10);
        var open = new NavQuery(NavWorld.Empty.With(NavInteriors.Combine(exterior, [new(inside, Doorless: true)]).WithoutPruned()));
        var inward = open.FindPath(street, room);
        Assert.True(inward.Found, "no way in");

        // Through the doorway, not over the walls, and back out.
        Assert.InRange(Length(inward.Points), 230, 260);
        Assert.All(inward.Points.Where(p => p.X > cx - 66 && p.X < cx - 60), p => Assert.InRange(p.Z, cz - 8, cz + 8));
        Assert.True(open.FindPath(room, street).Found, "no way out");

        // A destroyed building's interior (not doorless) is not joined.
        var island = new NavQuery(NavWorld.Empty.With(NavInteriors.Combine(exterior, [new(inside)]).WithoutPruned()));
        Assert.False(island.FindPath(street, room).Found);
    }
}
