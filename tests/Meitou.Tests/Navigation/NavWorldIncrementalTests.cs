using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// A <see cref="NavWorld"/> changed by <see cref="NavWorld.With"/> and <see cref="NavWorld.Without"/> (only the links of the zones the change reaches
/// are made again, the other zones' tables carry over) has the links a world made from scratch of the same zones has, on synthetic zones.
/// </summary>
public class NavWorldIncrementalTests
{
    /// <summary>
    /// The zones of the starting world: a 3 x 3 block.
    /// </summary>
    static readonly ZoneCoordinate[] Block =
        [.. from y in new[] { 10, 11, 12 } from x in new[] { 10, 11, 12 } select new ZoneCoordinate(x, y)];

    /// <summary>
    /// A zone's mesh, one variant of it for each <paramref name="variant"/>: its cells' heights make some borders link and some not.
    /// </summary>
    static ZoneNavMesh Mesh(ZoneCoordinate zone, int variant = 0)
    {
        var mesh = SyntheticZoneGrid.Zone(zone, variant, SyntheticZoneGrid.Mixed);
        return mesh.WithKept(Enumerable.Repeat(true, mesh.PolygonCount).ToArray());
    }

    /// <summary>
    /// A world of <paramref name="meshes"/> added one after the other in the order given.
    /// </summary>
    static NavWorld Built(IEnumerable<ZoneNavMesh> meshes) => meshes.Aggregate(NavWorld.Empty, (world, mesh) => world.With(mesh));

    /// <summary>
    /// Every link of <paramref name="world"/> as a line naming its two polygons by zone, so worlds with their zones in other slots compare.
    /// </summary>
    static List<string> Links(NavWorld world)
    {
        var links = new List<string>();
        for (int slot = 0; slot < world.ZoneCount; slot++)
        {
            var mesh = world.Mesh(slot);
            for (int polygon = 0; polygon < mesh.PolygonCount; polygon++)
            {
                foreach (var link in world.LinksOf(new NavRef(slot, polygon)))
                {
                    var to = world.Mesh(link.To.Zone);
                    links.Add($"{mesh.ZoneX}.{mesh.ZoneZ}:{polygon}/{link.Edge} -> {to.ZoneX}.{to.ZoneZ}:{link.To.Polygon}");
                }
            }
        }

        links.Sort(StringComparer.Ordinal);
        return links;
    }

    /// <summary>
    /// Fails when <paramref name="incremental"/> is not the world of <paramref name="meshes"/> made from scratch, in the reverse order (the slots
    /// differ), in its zones, their meshes and every link.
    /// </summary>
    static void AssertSameAsFresh(NavWorld incremental, IReadOnlyCollection<ZoneNavMesh> meshes)
    {
        var fresh = Built(meshes.Reverse());

        Assert.Equal(fresh.ZoneCount, incremental.ZoneCount);
        foreach (var mesh in meshes)
            Assert.Same(mesh, incremental.Find(new ZoneCoordinate(mesh.ZoneX, mesh.ZoneZ)));

        Assert.Equal(Links(fresh), Links(incremental));
    }

    /// <summary>
    /// After a zone was added, replaced by another mesh, removed, or after a run of those, the links are the ones of a world made from scratch of the
    /// zones left, and the world before the change is as it was.
    /// </summary>
    [Theory]
    [InlineData("added at the edge of the block")]
    [InlineData("added in the middle of a gap")]
    [InlineData("replaced in the middle")]
    [InlineData("replaced in a corner")]
    [InlineData("removed from the middle")]
    [InlineData("removed from a corner")]
    [InlineData("a run of changes")]
    public void The_links_after_a_change_are_those_of_a_world_made_from_scratch(string change)
    {
        var meshes = Block.Where(z => change != "added in the middle of a gap" || z != new ZoneCoordinate(11, 11)).Select(z => Mesh(z)).ToList();
        var before = Built(meshes);
        var linksBefore = Links(before);

        // Some of the 96 possible links between the block's border cells are made, not all: heights decide.
        Assert.InRange(linksBefore.Count, 1, 95);

        var (after, final) = Apply(before, meshes, change);

        AssertSameAsFresh(after, final);
        Assert.Equal(linksBefore, Links(before));
    }

    /// <summary>
    /// <paramref name="world"/> after <paramref name="change"/>, with the meshes it holds.
    /// </summary>
    static (NavWorld World, List<ZoneNavMesh> Meshes) Apply(NavWorld world, List<ZoneNavMesh> meshes, string change)
    {
        var final = new List<ZoneNavMesh>(meshes);
        switch (change)
        {
            case "added at the edge of the block":
                return Add(world, final, Mesh(new(13, 11)));
            case "added in the middle of a gap":
                return Add(world, final, Mesh(new(11, 11)));
            case "replaced in the middle":
                return Replace(world, final, Mesh(new(11, 11), variant: 1));
            case "replaced in a corner":
                return Replace(world, final, Mesh(new(10, 10), variant: 1));
            case "removed from the middle":
                return Remove(world, final, new(11, 11));
            case "removed from a corner":
                return Remove(world, final, new(12, 12));
            default:
                return Run(world, final);
        }
    }

    /// <summary>
    /// <paramref name="world"/> with <paramref name="mesh"/> added.
    /// </summary>
    static (NavWorld, List<ZoneNavMesh>) Add(NavWorld world, List<ZoneNavMesh> meshes, ZoneNavMesh mesh) => (world.With(mesh), [.. meshes, mesh]);

    /// <summary>
    /// <paramref name="world"/> with the zone of <paramref name="mesh"/> replaced by it.
    /// </summary>
    static (NavWorld, List<ZoneNavMesh>) Replace(NavWorld world, List<ZoneNavMesh> meshes, ZoneNavMesh mesh)
    {
        meshes.RemoveAll(m => (m.ZoneX, m.ZoneZ) == (mesh.ZoneX, mesh.ZoneZ));
        return (world.With(mesh), [.. meshes, mesh]);
    }

    /// <summary>
    /// <paramref name="world"/> without <paramref name="zone"/>.
    /// </summary>
    static (NavWorld, List<ZoneNavMesh>) Remove(NavWorld world, List<ZoneNavMesh> meshes, ZoneCoordinate zone)
    {
        meshes.RemoveAll(m => (m.ZoneX, m.ZoneZ) == (zone.X, zone.Y));
        return (world.Without(zone), meshes);
    }

    /// <summary>
    /// A world with a zone removed, one added, two replaced and the removed one added again, as the nav service publishes them over a session.
    /// </summary>
    static (NavWorld, List<ZoneNavMesh>) Run(NavWorld world, List<ZoneNavMesh> meshes)
    {
        (world, meshes) = Remove(world, meshes, new(11, 11));
        (world, meshes) = Add(world, meshes, Mesh(new(13, 12)));
        (world, meshes) = Replace(world, meshes, Mesh(new(12, 11), variant: 2));
        (world, meshes) = Replace(world, meshes, Mesh(new(11, 10), variant: 1));
        return Add(world, meshes, Mesh(new(11, 11), variant: 3));
    }
}
