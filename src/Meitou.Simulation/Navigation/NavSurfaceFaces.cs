using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The loaded navmesh's faces as <see cref="SurfaceFace"/>s for the town refit's 3D snap (<see cref="IWalkability.SurfaceFaces"/>).
/// </summary>
static class NavSurfaceFaces
{
    /// <summary>
    /// Loaded meshes are immutable. Replacing a zone also replaces its faces and the triangles prepared for those faces.
    /// </summary>
    static readonly ConditionalWeakTable<ZoneNavMesh, ConcurrentDictionary<int, SurfaceFace>> Faces = new();

    /// <summary>
    /// Share faces only with internal read-only snap queries. Public callers of IWalkability still receive independent corner and edge arrays.
    /// </summary>
    internal static IReadOnlyList<SurfaceFace>? ForSnap(IWalkability walk, Vector3 centre, float reach) =>
        walk is NavAdapter adapter ? Of(adapter.Navmesh.World, centre, reach, true) : walk.SurfaceFaces(centre, reach);

    /// <summary>
    /// The loaded meshes whose zones the square of half size <paramref name="reach"/> round <paramref name="centre"/> touches, by zone: all that
    /// <see cref="ForSnap"/> reads there. Null when the zone under the centre is not loaded, or the walkability is a stand-in without a navmesh.
    /// </summary>
    internal static List<ZoneNavMesh>? MeshesNear(IWalkability walk, Vector3 centre, float reach)
    {
        if (walk is not NavAdapter adapter) return null;

        var world = adapter.Navmesh.World;
        if (!world.Contains(WorldLayout.ZoneOf(centre.X, centre.Z))) return null;

        var low = WorldLayout.ZoneOf(centre.X - reach, centre.Z - reach);
        var high = WorldLayout.ZoneOf(centre.X + reach, centre.Z + reach);
        var meshes = new List<ZoneNavMesh>();
        for (int y = low.Y; y <= high.Y; y++)
        {
            for (int x = low.X; x <= high.X; x++)
                if (world.Find(new ZoneCoordinate(x, y)) is { } mesh) meshes.Add(mesh);
        }

        return meshes;
    }

    /// <summary>
    /// Whether any face of the loaded navmesh, the water's and the doors' too, lies over <paramref name="at"/> (<c>FUN_1403a2930</c>, the test of
    /// <see cref="GateFaces.TryFaceAbove"/>); false when the walkability is a stand-in without a navmesh.
    /// </summary>
    internal static bool LiesUnder(IWalkability walk, Vector3 at) =>
        walk is NavAdapter adapter && GateFaces.TryFaceAbove(adapter.Navmesh.World, at, out _);

    /// <summary>
    /// Whether <paramref name="at"/>, a point on the navmesh, lies on a face of the terrain that reaches out over the water: a terrain triangle
    /// (<see cref="NavTerrainTriangles"/>, 36 units wide) with one corner under the water is dry ground to the navmesh. False on a deck or a rock
    /// over the water, and when the walkability is a stand-in without a navmesh.
    /// </summary>
    internal static bool IsShore(IWalkability walk, Vector3 at) =>
        walk is NavAdapter adapter
        && adapter.TerrainHeight(at.X, at.Z) < WorldWater.Height
        && adapter.Navmesh.World.Find(WorldLayout.ZoneOf(at.X, at.Z))?.Terrain is { } ground
        && NavTerrainTriangles.TryHeightAt(ground, at.X, at.Z, out float height)
        && MathF.Abs(at.Y - height) <= ShoreSlack;

    /// <summary>
    /// How far (units) a navmesh face of the terrain may lie from the terrain triangle under it (engine choice: the mesh's own height steps are 0.5,
    /// a deck a character walks under is much higher).
    /// </summary>
    const float ShoreSlack = 2;

    /// <summary>
    /// The kept polygons of the loaded zones whose box meets the cube of half size <paramref name="reach"/> round <paramref name="centre"/>; null
    /// when the zone under the centre has no mesh loaded yet. A polygon's edge is open when no kept polygon lies behind it, it has no link and it
    /// is not on the zone's border (the next zone continues there). Door and water polygons are filtered (the original's hit filter skips them).
    /// </summary>
    public static IReadOnlyList<SurfaceFace>? Of(NavWorld world, Vector3 centre, float reach, bool share = false)
    {
        if (!world.Contains(WorldLayout.ZoneOf(centre.X, centre.Z))) return null;

        var faces = new List<SurfaceFace>();
        foreach (var zone in world.Zones)
        {
            var mesh = world.Find(zone)!;
            if (!ZoneReaches(mesh, centre, reach)) continue;

            var cache = share ? Faces.GetOrCreateValue(mesh) : null;
            foreach (int p in Candidates(mesh, centre, reach))
            {
                if (!mesh.Kept[p] || !Reaches(mesh, p, centre, reach)) continue;

                faces.Add(cache is null ? FaceOf(mesh, p) : cache.GetOrAdd(p, static (id, m) => FaceOf(m, id), mesh));
            }
        }

        return faces;
    }

    /// <summary>
    /// Query the mesh's existing cells. Polygons can span several cells. Restore mesh order for equal-distance ties.
    /// </summary>
    static List<int> Candidates(ZoneNavMesh mesh, Vector3 centre, float reach)
    {
        var index = mesh.Index;
        int left = index.Col(centre.X - reach - mesh.BoundsMin.X);
        int right = index.Col(centre.X + reach - mesh.BoundsMin.X);
        int low = index.Row(centre.Z - reach - mesh.BoundsMin.Y);
        int high = index.Row(centre.Z + reach - mesh.BoundsMin.Y);
        var found = new HashSet<int>();

        for (int z = low; z <= high; z++)
            for (int x = left; x <= right; x++)
                foreach (int p in index.CellAt(z * index.Columns + x)) found.Add(p);

        var ordered = found.ToList();
        ordered.Sort();

        return ordered;
    }

    /// <summary>
    /// Whether the zone's box meets the square round the centre.
    /// </summary>
    static bool ZoneReaches(ZoneNavMesh mesh, Vector3 centre, float reach) =>
        mesh.BoundsMax.X >= centre.X - reach && mesh.BoundsMin.X <= centre.X + reach
        && mesh.BoundsMax.Y >= centre.Z - reach && mesh.BoundsMin.Y <= centre.Z + reach;

    /// <summary>
    /// Whether the polygon's box meets the cube round the centre.
    /// </summary>
    static bool Reaches(ZoneNavMesh mesh, int polygon, Vector3 centre, float reach)
    {
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        foreach (int i in mesh.Polygons[polygon])
        {
            lo = Vector3.Min(lo, mesh.Vertices[i]);
            hi = Vector3.Max(hi, mesh.Vertices[i]);
        }

        return hi.X >= centre.X - reach && lo.X <= centre.X + reach && hi.Z >= centre.Z - reach && lo.Z <= centre.Z + reach
            && hi.Y >= centre.Y - reach && lo.Y <= centre.Y + reach;
    }

    /// <summary>
    /// The polygon's corners, open edges and filter flag.
    /// </summary>
    static SurfaceFace FaceOf(ZoneNavMesh mesh, int polygon)
    {
        var poly = mesh.Polygons[polygon];
        var corners = new Vector3[poly.Length];
        var open = new bool[poly.Length];
        for (int k = 0; k < poly.Length; k++)
        {
            corners[k] = mesh.Vertices[poly[k]];
            open[k] = IsOpen(mesh, polygon, k);
        }

        byte area = mesh.Areas[polygon];
        bool filtered = area is NavArea.Door or NavArea.Water or NavArea.WaterWaist or NavArea.WaterDeep;
        return new SurfaceFace(corners, open, filtered, (x, z) => mesh.HeightAt(polygon, x, z));
    }

    /// <summary>
    /// Whether edge <paramref name="edge"/> of the polygon ends the walkable surface: no kept neighbour, no link, not on the zone's border.
    /// </summary>
    static bool IsOpen(ZoneNavMesh mesh, int polygon, int edge)
    {
        int behind = mesh.Neighbours[polygon][edge];
        if (behind >= 0 && mesh.Kept[behind]) return false;
        if (mesh.HasLink(polygon, edge)) return false;

        return !mesh.OnZoneBorder(polygon, edge);
    }
}
