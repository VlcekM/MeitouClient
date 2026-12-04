using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The live kept sets of the loaded zones. Each cached mesh is pruned by its own seeds only (so it does not depend on what else was loaded); when
/// the loaded set changes, every zone's kept set is resolved again: its own, the regions a walker stands on
/// (<see cref="NavMeshService.KeepAt"/>), the regions reaching its border at ground level toward a side whose neighbour is not loaded
/// (<see cref="SeedPruner.ExtendBorder"/>), and what the loaded neighbours' kept border edges reach (<see cref="SeedPruner.ExtendAcross"/>), until
/// nothing grows. The result is the same in any load order (docs/game/pathfinding.md, "Zone borders"; the original's generator takes the midpoints of already built neighbours' border
/// edges as seeds, order dependent, but ships prebuilt tiles).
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
        var keep = full.ToDictionary(kv => kv.Key, kv => (bool[])kv.Value.Kept.Clone());
        foreach (var (zone, mesh) in full)
        {
            if (standing?.GetValueOrDefault(zone) is { Count: > 0 } points)
                SeedPruner.ExtendAcross(mesh, keep[zone], points, s);

            foreach (var (dx, dz) in Sides)
            {
                if (!full.ContainsKey(new ZoneCoordinate(zone.X + dx, zone.Y + dz)))
                    SeedPruner.ExtendBorder(mesh, keep[zone], dx, dz);
            }
        }

        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var (a, ma) in full)
            {
                foreach (var (dx, dz) in Sides)
                {
                    var b = new ZoneCoordinate(a.X + dx, a.Y + dz);
                    if (!full.TryGetValue(b, out var mb)) continue;

                    grew |= SeedPruner.ExtendAcross(mb, keep[b], BorderSeeds(ma, keep[a], dx, dz, s.SeedDistance), s);
                }
            }
        }

        return keep;
    }

    /// <summary>
    /// Whether any polygon kept in <paramref name="after"/> and not in <paramref name="before"/> has an open edge on a zone border whose neighbour
    /// is inside the world grid and not in <paramref name="full"/>: a pruned region that reaches no unloaded border is a closed island (a parapet,
    /// wall top or rock), not ground waiting for an unloaded neighbour's seed (#1891).
    /// </summary>
    public static bool ReachesUnloadedBorder(
        IReadOnlyDictionary<ZoneCoordinate, ZoneNavMesh> full,
        IReadOnlyDictionary<ZoneCoordinate, bool[]> before,
        IReadOnlyDictionary<ZoneCoordinate, bool[]> after)
    {
        foreach (var (zone, mesh) in full)
        {
            var prev = before.GetValueOrDefault(zone);
            var next = after[zone];
            foreach (var (dx, dz) in Sides)
            {
                var neighbour = new ZoneCoordinate(zone.X + dx, zone.Y + dz);
                if (!neighbour.IsInsideGrid || full.ContainsKey(neighbour)) continue;

                foreach (var (p, _) in mesh.BorderEdges(dx, dz, skipLinked: false, keep: next))
                {
                    if (prev is null || !prev[p]) return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The middle of each kept edge of <paramref name="mesh"/> on its border facing (dx, dz) and two points <paramref name="reach"/> (the claim's
    /// <see cref="NavBuildSettings.SeedDistance"/>) in from its ends (all three at the middle on an edge under twice that), so on an edge of 2 x
    /// reach or more an end point no longer claims past its own edge's end: one a unit in claimed the floor behind the Ancient Lab's base wall in
    /// Heft, 2.7 past the end of the ramp's edge on the 46.16/47.16 border, which the original's tile lacks, and a guard pushed there could leave
    /// it no more (#1971).
    /// </summary>
    static List<Vector3> BorderSeeds(ZoneNavMesh mesh, bool[] keep, int dx, int dz, float reach)
    {
        var seeds = new List<Vector3>();
        foreach (var (p, k) in mesh.BorderEdges(dx, dz, skipLinked: true, keep))
        {
            var poly = mesh.Polygons[p];
            var va = mesh.Vertices[poly[k]];
            var vb = mesh.Vertices[poly[(k + 1) % poly.Length]];
            float length = Vector3.Distance(va, vb);
            if (length < 1e-3f) continue;

            float t = Math.Min(0.5f, reach / length);
            seeds.Add(Vector3.Lerp(va, vb, t));
            seeds.Add(Vector3.Lerp(va, vb, 0.5f));
            seeds.Add(Vector3.Lerp(va, vb, 1 - t));
        }

        return seeds;
    }
}
