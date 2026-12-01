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
    /// The share of a foliage cutter's width its solid post takes (engine choice): the cutter's square spans the crown's low branches, the trunk
    /// is far thinner.
    /// </summary>
    const float PostShare = 0.3f;
    /// <summary>
    /// The sides of a cutter's post.
    /// </summary>
    const int PostSides = 8;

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
    /// The solid foliage round <paramref name="zone"/> for a mod's bodies (<see cref="RagdollGeometry.Foliage"/>), three points per triangle, world
    /// space, each in one zone only: the collision of the objects with a collision file (rocks, some trunks; walkable foliage too) whose triangles'
    /// centres lie in it, as the map features' are, and a post for each object with only a navmesh cutter (most trees) standing in it.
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
    /// Adds the triangles of one foliage object's collision that fall in <paramref name="zone"/>, in world space; a cutter's post instead
    /// (<see cref="AddCutterPost"/>).
    /// </summary>
    void AddFoliageTriangles(ZoneCoordinate zone, FoliageObstacles.FoliageObstacle o, List<Vector3> output)
    {
        if (o.Collision is null)
        {
            if (o.Cutter > 0 && WorldLayout.ZoneOf(o.Position.X, o.Position.Z) == zone) AddCutterPost(o.Position, o.Cutter, output);
            return;
        }

        if (_collision.Get(o.Collision) is not { } prepared) return;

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

    /// <summary>
    /// A foliage cutter as a solid: an upright eight-sided post round <paramref name="at"/>, <see cref="PostShare"/> of the cutter's width across
    /// (<paramref name="half"/> its half width) and as tall as its carver (<see cref="CutterHalfHeight"/> up and down), so a mod's body stops at
    /// the trunk.
    /// </summary>
    static void AddCutterPost(Vector3 at, float half, List<Vector3> output)
    {
        float radius = half * PostShare;
        Vector3 down = at - new Vector3(0, CutterHalfHeight, 0), up = at + new Vector3(0, CutterHalfHeight, 0);
        for (int k = 0; k < PostSides; k++)
        {
            float a0 = MathF.Tau * k / PostSides, a1 = MathF.Tau * (k + 1) / PostSides;
            var r0 = new Vector3(StrictMathF.Cos(a0), 0, StrictMathF.Sin(a0)) * radius;
            var r1 = new Vector3(StrictMathF.Cos(a1), 0, StrictMathF.Sin(a1)) * radius;
            output.AddRange([down + r0, down + r1, up + r1, down + r0, up + r1, up + r0, up, up + r0, up + r1, down, down + r1, down + r0]);
        }
    }

    #endregion
}
