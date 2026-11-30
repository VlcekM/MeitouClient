using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The foliage of a gather: the foliage objects of the zone and its neighbours, as cutters or collision shapes.
/// </summary>
internal sealed partial class ZoneGeometryGatherer
{
    #region Foliage

    /// <summary>
    /// How far (units) past the margin a foliage object may stand and still be used (engine choice; its collision reaches into the margin).
    /// </summary>
    const float FoliageReach = 200;

    /// <summary>
    /// The zone and its eight neighbours inside the grid: objects across the border reach into the margin.
    /// </summary>
    static List<ZoneCoordinate> FoliageRing(ZoneCoordinate zone)
    {
        var zones = new List<ZoneCoordinate>();
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                var z = new ZoneCoordinate(zone.X + dx, zone.Y + dz);
                if (z.IsInsideGrid) zones.Add(z);
            }
        }

        return zones;
    }

    /// <summary>
    /// Adds the foliage objects of the zone's ring that stand near the zone.
    /// </summary>
    void AddFoliage(ZoneGeometry g, FoliageObstacles.FoliageObstacle[][] all)
    {
        float margin = g.Margin;
        foreach (var list in all)
        {
            foreach (var o in list)
                AddFoliageObstacle(g, o, margin);
        }
    }

    /// <summary>
    /// Adds one foliage object near the zone: its cutter square, or its collision shapes.
    /// </summary>
    void AddFoliageObstacle(ZoneGeometry g, FoliageObstacles.FoliageObstacle o, float margin)
    {
        var p = o.Position;
        if (p.X < g.ZoneMin.X - margin - FoliageReach || p.X > g.ZoneMax.X + margin + FoliageReach
            || p.Z < g.ZoneMin.Y - margin - FoliageReach || p.Z > g.ZoneMax.Y + margin + FoliageReach)
            return;

        if (o.Collision is null)
        {
            float cutter = o.Cutter;
            g.Stats.FoliageCutters++;
            var corners = new[]
            {
                new Vector2(p.X - cutter, p.Z - cutter),
                new Vector2(p.X + cutter, p.Z - cutter),
                new Vector2(p.X + cutter, p.Z + cutter),
                new Vector2(p.X - cutter, p.Z + cutter),
            };
            g.Carvers.Add(new NavVolume(corners, p.Y - CutterHalfHeight, p.Y + CutterHalfHeight));
            return;
        }

        var prepared = _collision.Get(o.Collision);
        if (prepared is null) return;

        g.Stats.FoliageInstances++;
        int solids = g.Solids.Count;
        foreach (var shape in prepared.Shapes)
        {
            g.Stats.FoliageShapes++;
            if (!shape.IsConvex) g.Stats.FoliageMeshes++;

            // Walkable foliage meshes (swamp tree domes, open below) hold no ground under them in the original's tiles (docs/game/pathfinding.md,
            // "Map features").
            AddShape(g, shape, o.Transform, o.Walkable ? TerrainSlopeDegrees : 0, carve: CarveConvexObstacles && !o.Walkable, meshSolid: o.Walkable);
        }

        for (int k = solids; k < g.Solids.Count; k++)
            g.Solids[k].Feature = true;
    }

    /// <summary>
    /// The collision triangles of the foliage objects with a collision file (rocks, trees; walkable foliage too) round <paramref name="zone"/> whose
    /// triangles' centres lie in it, three points each, world space: what a mod's bodies may hit (<see cref="RagdollGeometry.Foliage"/>), each
    /// triangle in one zone only, as the map features' are.
    /// </summary>
    public void FoliageTriangles(ZoneCoordinate zone, List<Vector3> output)
    {
        foreach (var objects in _foliage.Of(FoliageRing(zone)))
        {
            foreach (var o in objects)
                AddFoliageTriangles(zone, o, output);
        }
    }

    /// <summary>
    /// Adds the triangles of one foliage object's collision that fall in <paramref name="zone"/>, in world space; none without a collision file.
    /// </summary>
    void AddFoliageTriangles(ZoneCoordinate zone, FoliageObstacles.FoliageObstacle o, List<Vector3> output)
    {
        if (o.Collision is null || _collision.Get(o.Collision) is not { } prepared) return;

        foreach (var shape in prepared.Shapes)
        {
            for (int t = 0; t + 2 < shape.Indices.Length; t += 3)
            {
                Vector3 a = Vector3.Transform(shape.Vertices[shape.Indices[t]], o.Transform);
                Vector3 b = Vector3.Transform(shape.Vertices[shape.Indices[t + 1]], o.Transform);
                Vector3 c = Vector3.Transform(shape.Vertices[shape.Indices[t + 2]], o.Transform);
                var centre = (a + b + c) / 3;
                if (WorldLayout.ZoneOf(centre.X, centre.Z) != zone) continue;

                output.Add(a);
                output.Add(b);
                output.Add(c);
            }
        }
    }

    #endregion
}
