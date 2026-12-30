using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The live kept sets of the loaded zones. Each cached mesh is pruned by its own seeds only (so it does not depend on what else was loaded); when
/// the loaded set changes, every zone's kept set is resolved again: its own, the regions a walker stands on
/// (<see cref="NavMeshService.KeepAt"/>), the regions reaching its border at ground level toward a side whose neighbour is not loaded
/// (<see cref="SeedPruner.ExtendBorder"/>), and what the loaded neighbours' kept border edges are linked to (<see cref="GrowAcross"/>), until
/// nothing grows. The result is the same in any load order (docs/game/pathfinding.md, "Zone borders"; the original's generator takes the midpoints of
/// already built neighbours' border edges as seeds, order dependent, but ships prebuilt tiles).
/// </summary>
internal static class ZoneKeptClosure
{
    /// <summary>
    /// The four neighbours of a zone: -X, +X, -Z, +Z.
    /// </summary>
    static readonly (int Dx, int Dz)[] Sides = [(-1, 0), (1, 0), (0, -1), (0, 1)];

    /// <summary>
    /// The kept polygons of a zone built alone, as the game publishes it with no neighbour loaded (its own seeds and the border rule on every side).
    /// </summary>
    public static ZoneNavMesh ResolveAlone(ZoneNavMesh mesh, NavBuildSettings s)
    {
        var zone = new ZoneCoordinate(mesh.ZoneX, mesh.ZoneZ);
        return mesh.WithKept(Resolve(new Dictionary<ZoneCoordinate, ZoneNavMesh> { [zone] = mesh }, s)[zone]).WithoutPruned();
    }

    /// <summary>
    /// The kept set of every zone in <paramref name="full"/> (meshes with their pruned polygons); <paramref name="standing"/>: points whose region is
    /// kept too.
    /// </summary>
    public static Dictionary<ZoneCoordinate, bool[]> Resolve(
        IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full,
        NavBuildSettings s,
        IReadOnlyDictionary<ZoneCoordinate, List<Vector3>>? standing = null)
    {
        var keep = full.ToDictionary(kv => kv.Key, kv => BaseKept(full, kv.Key, kv.Value, s, standing));
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var (a, ma) in full)
            {
                foreach (var (dx, dz) in Sides)
                {
                    var b = new ZoneCoordinate(a.X + dx, a.Y + dz);
                    if (full.TryGetValue(b, out var mb)) grew |= GrowAcross(ma, keep[a], mb, keep[b], dx, dz);
                }
            }
        }

        return keep;
    }

    /// <summary>
    /// The kept set of <paramref name="mesh"/> (zone <paramref name="zone"/>) before anything grows across its borders: its own, the regions
    /// <paramref name="standing"/> points stand on, and the regions reaching the border toward each side whose neighbour is not in
    /// <paramref name="full"/> (<see cref="SeedPruner.ExtendBorder"/>). <see cref="Resolve"/> and <see cref="ZoneKeptSolver"/> both start from it.
    /// </summary>
    public static bool[] BaseKept(
        IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full,
        ZoneCoordinate zone,
        ZoneNavMesh mesh,
        NavBuildSettings s,
        IReadOnlyDictionary<ZoneCoordinate, List<Vector3>>? standing)
    {
        var keep = (bool[])mesh.Kept.Clone();
        if (standing?.GetValueOrDefault(zone) is { Count: > 0 } points)
            SeedPruner.ExtendAcross(mesh, keep, points, s);

        foreach (var (dx, dz) in Sides)
        {
            if (!full.ContainsKey(new ZoneCoordinate(zone.X + dx, zone.Y + dz)))
                SeedPruner.ExtendBorder(mesh, keep, dx, dz);
        }

        return keep;
    }

    /// <summary>
    /// What the kept border edges of <paramref name="from"/> on its side toward (<paramref name="dx"/>, <paramref name="dz"/>) are linked to in the
    /// neighbour <paramref name="to"/> (<see cref="NavWorld.EdgesMeet"/>) is kept there too, with what that reaches: true when
    /// <paramref name="keepTo"/> grew. Only what a link joins: a polygon claimed from near the border line, across a wall from it, was kept joined to
    /// nothing and a walker on it got no path (#3437: a stone processor's floor 2 units past the line, claimed by a point of the next zone's edge
    /// beyond its wall).
    /// </summary>
    public static bool GrowAcross(ZoneNavMesh from, bool[] keepFrom, ZoneNavMesh to, bool[] keepTo, int dx, int dz) =>
        GrowBorder(from, keepFrom, to, keepTo, dx, dz, copy: false) is not null;

    /// <summary>
    /// Returns null when nothing grew, otherwise the grown set (a new array when <paramref name="copy"/> is set).
    /// </summary>
    internal static bool[]? GrowBorder(ZoneNavMesh from, bool[] keepFrom, ZoneNavMesh to, bool[] keepTo, int dx, int dz, bool copy)
    {
        var sources = from.BorderEdges(dx, dz);
        if (sources.IsEmpty) return null;

        bool alongX = dz != 0; // the shared border line runs along X when the zones are stacked in Z
        Queue<int>? reached = null;
        foreach (var edge in to.BorderEdges(-dx, -dz))
        {
            if (keepTo[edge.Polygon]) continue;

            foreach (var source in sources)
            {
                if (!keepFrom[source.Polygon] || !NavWorld.EdgesMeet(from, source, to, edge, alongX)) continue;

                // Forked solvers share the old array. Only copy it when the neighbour actually grows.
                if (reached is null && copy) keepTo = (bool[])keepTo.Clone();

                keepTo[edge.Polygon] = true;
                (reached ??= new Queue<int>()).Enqueue(edge.Polygon);
                break;
            }
        }

        if (reached is null) return null;

        SeedPruner.SpreadKept(to, keepTo, reached);
        return keepTo;
    }

    /// <summary>
    /// The four sides of a zone as (dx, dz): -X, +X, -Z, +Z.
    /// </summary>
    public static IReadOnlyList<(int Dx, int Dz)> SideOffsets => Sides;

    /// <summary>
    /// Whether any polygon kept in <paramref name="after"/> and not in <paramref name="before"/> has an open edge on a zone border whose neighbour
    /// is inside the world grid and not in <paramref name="full"/> (only <paramref name="zones"/> are looked at when given, the others' sets
    /// being the same in both): a pruned region that reaches no unloaded border is a closed island (a parapet,
    /// wall top or rock), not ground waiting for an unloaded neighbour's seed (#1891).
    /// </summary>
    public static bool ReachesUnloadedBorder(
        IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full,
        IReadOnlyDictionary<ZoneCoordinate, bool[]> before,
        IReadOnlyDictionary<ZoneCoordinate, bool[]> after,
        IEnumerable<ZoneCoordinate>? zones = null)
    {
        foreach (var zone in zones ?? full.Keys)
        {
            var mesh = full[zone];
            var prev = before.GetValueOrDefault(zone);
            var next = after[zone];
            foreach (var (dx, dz) in Sides)
            {
                var neighbour = new ZoneCoordinate(zone.X + dx, zone.Y + dz);
                if (!neighbour.IsInsideGrid || full.ContainsKey(neighbour)) continue;

                foreach (var (p, _) in mesh.BorderEdges(dx, dz))
                {
                    if (next[p] && (prev is null || !prev[p])) return true;
                }
            }
        }

        return false;
    }
}
