using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// A zone rebuilt with the tiles of its last build (<see cref="NavTileReuse"/>, docs/simulation.md "Server scaling") is the mesh a build from scratch
/// gives, and the kept tiles stay within <see cref="NavTileStates.Capacity"/> zones. Synthetic zones, no game install.
/// </summary>
public class NavTileReuseTests
{
    /// <summary>
    /// The build settings (small tiles, 64 cells of 2 units, so that a zone builds in a moment).
    /// </summary>
    static readonly NavBuildSettings Settings = new() { Threads = 4, TileCells = 64 };

    /// <summary>
    /// The zone the scenes are of.
    /// </summary>
    static readonly ZoneCoordinate Zone = new(32, 32);

    /// <summary>
    /// The tiles of the scenes' zone, 4 x 4 (a real zone's 8 x 8 of 576 units takes seconds to build: the logic is the same).
    /// </summary>
    const int Tiles = TilesPerSide * TilesPerSide;

    /// <summary>
    /// The tiles along the zone's side.
    /// </summary>
    const int TilesPerSide = 4;

    /// <summary>
    /// A tile's side in world units (64 cells of 2).
    /// </summary>
    const float TileSide = 128;

    /// <summary>
    /// Where the scenes' first and second box stand, from the zone's corner.
    /// </summary>
    static readonly Vector2 Near = new(100, 100), Far = new(400, 300);

    /// <summary>
    /// Flat ground over the zone with the given obstacles (<paramref name="cutters"/>: carvers with no faces of their own, as a foliage cutter)
    /// and a seed on it.
    /// </summary>
    static ZoneGeometry Scene(Vector2[] boxes, params Vector2[] cutters)
    {
        var (ox, oz) = WorldLayout.ZoneOrigin(Zone);
        var g = new ZoneGeometry
        {
            Zone = Zone,
            ZoneMin = new((float)ox, (float)oz),
            ZoneMax = new((float)ox + TilesPerSide * TileSide, (float)oz + TilesPerSide * TileSide),
            Margin = 72,
        };
        AddGround(g);
        foreach (var box in boxes)
            AddBox(g, box);

        foreach (var cutter in cutters)
            AddCutter(g, cutter);

        g.Seeds.Add(new(g.ZoneMin.X + 250, 10, g.ZoneMin.Y + 250));
        return g;
    }

    /// <summary>
    /// The ground quad over the zone and its margin, at height 10.
    /// </summary>
    static void AddGround(ZoneGeometry g)
    {
        float m = g.Margin;
        int a = g.AddVertex(new(g.ZoneMin.X - m, 10, g.ZoneMin.Y - m)), b = g.AddVertex(new(g.ZoneMax.X + m, 10, g.ZoneMin.Y - m));
        int c = g.AddVertex(new(g.ZoneMax.X + m, 10, g.ZoneMax.Y + m)), d = g.AddVertex(new(g.ZoneMin.X - m, 10, g.ZoneMax.Y + m));
        g.AddTriangle(a, d, c, NavArea.Ground);
        g.AddTriangle(a, c, b, NavArea.Ground);
    }

    /// <summary>
    /// A solid box 60 wide and 80 high on the ground at (<paramref name="at"/> from the zone's corner): its faces and a carver.
    /// </summary>
    static void AddBox(ZoneGeometry g, Vector2 at)
    {
        Vector3 min = new(g.ZoneMin.X + at.X - 30, 0, g.ZoneMin.Y + at.Y - 30), max = new(min.X + 60, 80, min.Z + 60);
        var v = new int[8];
        for (int i = 0; i < 8; i++)
            v[i] = g.AddVertex(new((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z));

        int[][] quads = [[0, 4, 6, 2], [1, 3, 7, 5], [0, 1, 5, 4], [2, 6, 7, 3], [0, 2, 3, 1], [4, 5, 7, 6]];
        foreach (var q in quads)
        {
            g.AddTriangle(v[q[0]], v[q[1]], v[q[2]], NavArea.Null);
            g.AddTriangle(v[q[0]], v[q[2]], v[q[3]], NavArea.Null);
        }

        g.Carvers.Add(new NavVolume([new(min.X, min.Z), new(max.X, min.Z), new(max.X, max.Z), new(min.X, max.Z)], min.Y, max.Y));
    }

    /// <summary>
    /// A carver 80 wide at (<paramref name="at"/> from the zone's corner) with no faces: it cuts the ground but no triangle of the tile changes.
    /// </summary>
    static void AddCutter(ZoneGeometry g, Vector2 at)
    {
        float x = g.ZoneMin.X + at.X, z = g.ZoneMin.Y + at.Y;
        g.Carvers.Add(new NavVolume([new(x - 40, z - 40), new(x + 40, z - 40), new(x + 40, z + 40), new(x - 40, z + 40)], 0, 80));
    }

    /// <summary>
    /// A zone built, taking tiles from <paramref name="previous"/> (null: none); returns what the build kept.
    /// </summary>
    static (ZoneNavMesh Mesh, NavTileReuse Reuse) BuildReusing(ZoneGeometry g, NavTileState? previous)
    {
        var reuse = new NavTileReuse { Previous = previous };
        return (ZoneNavMeshBuilder.Build(g, Settings, out _, reuse), reuse);
    }

    /// <summary>
    /// A zone rebuilt after its buildings changed takes the tiles the change did not reach from the build before and gives the mesh a build from
    /// scratch gives; a rebuild after no change takes every tile, and a build with nothing before takes none.
    /// </summary>
    [Theory]
    [InlineData("nothing", true)]
    [InlineData("a box added", false)]
    [InlineData("a box moved", false)]
    [InlineData("a box removed", false)]
    [InlineData("a box added on a tile border", false)]
    [InlineData("a cutter added", false)]
    public void A_rebuilt_zone_equals_one_built_from_scratch(string change, bool takesEveryTile)
    {
        var first = BuildReusing(Scene([Near, Far]), previous: null);
        Assert.Equal(0, first.Reuse.ReusedTiles);

        var changed = Changed(change);
        var rebuilt = BuildReusing(changed, first.Reuse.Result);
        var scratch = ZoneNavMeshBuilder.Build(changed, Settings, out _);

        AssertSameMesh(scratch, rebuilt.Mesh);
        Assert.Equal(takesEveryTile, rebuilt.Reuse.ReusedTiles == Tiles);
        Assert.True(rebuilt.Reuse.ReusedTiles > 0, "a change to a few buildings leaves tiles to take");
        Assert.Equal(Tiles, rebuilt.Reuse.Result!.Keys.Count(k => k != 0));
    }

    /// <summary>
    /// The scene after <paramref name="change"/> to the one of the first build.
    /// </summary>
    static ZoneGeometry Changed(string change) => change switch
    {
        "a box added" => Scene([Near, Far, new Vector2(200, 450)]),
        "a box moved" => Scene([Near, new Vector2(400, 340)]),
        "a box removed" => Scene([Near]),
        "a box added on a tile border" => Scene([Near, Far, new Vector2(TileSide, TileSide)]),
        "a cutter added" => Scene([Near, Far], new Vector2(200, 450)),
        _ => Scene([Near, Far]),
    };

    /// <summary>
    /// Fails when two meshes differ in anything the builder makes: polygons, their joins, areas, kept set, links and height samples.
    /// </summary>
    static void AssertSameMesh(ZoneNavMesh expected, ZoneNavMesh actual)
    {
        Assert.Equal(expected.Vertices, actual.Vertices);
        Assert.Equal(expected.Polygons.Length, actual.Polygons.Length);
        for (int p = 0; p < expected.Polygons.Length; p++)
        {
            Assert.Equal(expected.Polygons[p], actual.Polygons[p]);
            Assert.Equal(expected.Neighbours[p], actual.Neighbours[p]);
            Assert.Equal(expected.Links?[p], actual.Links?[p]);
            Assert.Equal(HeightsOf(expected, p), HeightsOf(actual, p));
        }

        Assert.Equal(expected.Areas, actual.Areas);
        Assert.Equal(expected.Kept, actual.Kept);
        Assert.Equal(expected.DoorIds, actual.DoorIds);
        Assert.Equal(expected.DoorOf, actual.DoorOf);
    }

    /// <summary>
    /// A polygon's height samples with the grid's origin, step and size in front; empty when it has none.
    /// </summary>
    static float[] HeightsOf(ZoneNavMesh mesh, int polygon) =>
        mesh.Heights?[polygon] is { } grid ? [grid.X0, grid.Z0, grid.Step, grid.Columns, grid.Rows, .. grid.Values] : [];

    /// <summary>
    /// The default of the server's tile reuse is 64 zones.
    /// </summary>
    [Fact]
    public void A_server_keeps_the_tiles_of_64_zones_by_default()
    {
        Assert.Equal(64, ServerScaling.Default.NavTileReuseZones);
    }

    /// <summary>
    /// A state with nothing in it, to stand for a zone's kept tiles.
    /// </summary>
    static NavTileState State() => new([], [], [], []);

    /// <summary>
    /// The zones whose state <paramref name="states"/> holds among <paramref name="zones"/>.
    /// </summary>
    static List<ZoneCoordinate> Held(NavTileStates states, IEnumerable<ZoneCoordinate> zones) => [.. zones.Where(z => states.Get(z) is not null)];

    /// <summary>
    /// Keeping more zones than the limit drops the least recently kept: 100 kept with room for 64, the last 64 are held and no more.
    /// </summary>
    [Fact]
    public void The_kept_tiles_do_not_exceed_the_limit_and_the_oldest_go_first()
    {
        var states = new NavTileStates { Capacity = 64 };
        var zones = Enumerable.Range(0, 100).Select(i => new ZoneCoordinate(i % 10, i / 10)).ToList();

        foreach (var zone in zones)
            states.Put(zone, State());

        Assert.Equal(zones.Skip(36), Held(states, zones));
    }

    /// <summary>
    /// A zone kept again counts as the most recent (the oldest go, not it), a zone removed makes room, and lowering the limit drops the oldest at once.
    /// </summary>
    [Fact]
    public void A_zone_kept_again_is_the_most_recent_and_a_lower_limit_trims_at_once()
    {
        var states = new NavTileStates { Capacity = 3 };
        ZoneCoordinate a = new(1, 1), b = new(2, 1), c = new(3, 1), d = new(4, 1), e = new(5, 1);
        foreach (var zone in new[] { a, b, c })
            states.Put(zone, State());

        states.Put(a, State());
        states.Put(d, State());
        Assert.Equal([a, c, d], Held(states, [a, b, c, d]));

        states.Remove(c);
        states.Put(e, State());
        Assert.Equal([a, d, e], Held(states, [a, b, c, d, e]));

        states.Capacity = 1;
        Assert.Equal([e], Held(states, [a, b, c, d, e]));

        states.Capacity = 0;
        states.Put(a, State());
        Assert.Empty(Held(states, [a, b, c, d, e]));
    }
}
