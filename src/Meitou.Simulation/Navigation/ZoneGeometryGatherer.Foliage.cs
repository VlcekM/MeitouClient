using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Data.Physics;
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
    /// The least height (units) of a cutter's post over its object's position, where the mesh's top is lower (engine choice: a flat object
    /// still has an edge to strike).
    /// </summary>
    const float PostMinTop = 1;
    /// <summary>
    /// How far walkable ground can rise between a cutter square's samples (its centre and corners), per unit of its half width: the terrain's
    /// slope limit over the half diagonal.
    /// </summary>
    static readonly float CarverRise = TerrainSlopeRise * MathF.Sqrt(2);

    /// <summary>
    /// The bounds box of each cutter mesh in its own space, by mesh path, read once each; null when the file is missing or its bounds unreadable.
    /// </summary>
    readonly ConcurrentDictionary<string, (Vector3 Min, Vector3 Max)?> _cutterMeshBounds =
        new(StringComparer.Ordinal);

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
            g.Carvers.Add(new NavVolume(corners, p.Y - CutterHalfHeight, p.Y + CarverTop(o)));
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

            // Walkable domes cut the ground inside even when open below. Obstacle foliage must be closed: a boulder encloses terrain
            // (#3525), an open canopy leaves it walkable (docs/game/pathfinding.md, "Foliage meshes").
            AddShape(g, shape, o.Transform, o.Walkable ? TerrainSlopeDegrees : 0, carve: Carves(o.Walkable),
                meshSolid: o.Walkable || shape.IsClosedMesh);
        }

        for (int k = solids; k < g.Solids.Count; k++)
            g.Solids[k].Feature = true;
    }

    /// <summary>
    /// The foliage's own collision round <paramref name="zone"/> (<see cref="RagdollGeometry.Foliage"/>, <see cref="RagdollGeometry.VisitFoliage"/>),
    /// three points per triangle, world space, each in one zone only: the collision of the objects with a collision file (rocks, some trunks;
    /// walkable foliage too, collision groups 6 and 14) whose triangles' centres lie in it, as the map features' are.
    /// </summary>
    public void FoliageTriangles(ZoneCoordinate zone, List<Vector3> output)
    {
        TakeTerrain();
        foreach (var objects in _foliage.Of(FoliageRing(zone)))
        {
            foreach (var o in objects)
                AddFoliageTriangles(zone, o, output);
        }
    }

    /// <summary>
    /// The group-14 foliage collision round <paramref name="zone"/> (<see cref="RagdollGeometry.WalkableFoliage"/>): objects with a collision file
    /// that are <c>walkable</c> or own a resource <c>building type</c> (<c>FUN_1406d2410</c>, docs/game/ragdolls.md "Collision groups"), three points
    /// per triangle, world space, each in one zone only. Outdoor ragdolls (group 3) collide with these shapes, while indoor ragdolls (group 4) skip
    /// them and non-walkable group-6 foliage is left out.
    /// </summary>
    public void WalkableFoliageTriangles(ZoneCoordinate zone, List<Vector3> output)
    {
        TakeTerrain();
        foreach (var objects in _foliage.Of(FoliageRing(zone)))
        {
            foreach (var o in objects)
                if (o.Walkable || o.HasBuilding) AddFoliageTriangles(zone, o, output);
        }
    }

    /// <summary>
    /// A post for each foliage object with only a navmesh cutter (most trees) standing in <paramref name="zone"/>, for a mod's bodies
    /// (<see cref="RagdollGeometry.Foliage"/>, <see cref="AddCutterPost"/>): such objects have no collision in the original's scene, so no ray meets
    /// them.
    /// </summary>
    public void CutterPosts(ZoneCoordinate zone, List<Vector3> output)
    {
        TakeTerrain();
        foreach (var objects in _foliage.Of(FoliageRing(zone)))
        {
            foreach (var o in objects)
            {
                if (o.Collision is null && o.Cutter > 0 && WorldLayout.ZoneOf(o.Position.X, o.Position.Z) == zone)
                    AddCutterPost(o.Position, o.Cutter, PostTop(o), output);
            }
        }
    }

    /// <summary>
    /// Adds the triangles of one foliage object's collision that fall in <paramref name="zone"/>, in world space; none for an object without a
    /// collision file.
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

    /// <summary>
    /// A foliage cutter as a solid: an upright eight-sided post round <paramref name="at"/>, <see cref="PostShare"/> of the cutter's width across
    /// (<paramref name="half"/> its half width), from its carver's foot (<see cref="CutterHalfHeight"/> down) to <paramref name="top"/> over
    /// <paramref name="at"/>, so a mod's body stops at the trunk and passes over a low stone.
    /// </summary>
    static void AddCutterPost(Vector3 at, float half, float top, List<Vector3> output)
    {
        float radius = half * PostShare;
        Vector3 down = at - new Vector3(0, CutterHalfHeight, 0), up = at + new Vector3(0, top, 0);
        for (int k = 0; k < PostSides; k++)
        {
            float a0 = MathF.Tau * k / PostSides, a1 = MathF.Tau * (k + 1) / PostSides;
            var r0 = new Vector3(StrictMathF.Cos(a0), 0, StrictMathF.Sin(a0)) * radius;
            var r1 = new Vector3(StrictMathF.Cos(a1), 0, StrictMathF.Sin(a1)) * radius;
            output.AddRange([down + r0, down + r1, up + r1, down + r0, up + r1, up + r0, up, up + r0, up + r1, down, down + r1, down + r0]);
        }
    }

    /// <summary>
    /// How high a cutter's navmesh carver reaches over its object's position: the original's <see cref="CutterHalfHeight"/>, cut down to the higher
    /// of the object's top (<see cref="PostTop"/>) and the ground under its square (<see cref="SquareGroundTop"/>), plus a walker's height
    /// (<see cref="NavBuildSettings.DefaultAgentHeight"/>) and the most walkable ground can rise between the ground's samples (engine choice:
    /// the original builds its exterior tiles once, without mods' foliage, so a mod's low stone under a walkway took the walkway 90 units over
    /// it; a surface a walker can stand on over the object is kept, the ground or water round it is cut as before).
    /// </summary>
    float CarverTop(FoliageObstacles.FoliageObstacle o)
    {
        float under = MathF.Max(PostTop(o), SquareGroundTop(o.Position, o.Cutter) - o.Position.Y);
        return MathF.Min(CutterHalfHeight, under + NavBuildSettings.DefaultAgentHeight + o.Cutter * CarverRise);
    }

    /// <summary>
    /// The highest walking surface of the open ground under a cutter's square: the terrain at its centre and corners, or the water surface over
    /// terrain under it (as the seeds take it).
    /// </summary>
    float SquareGroundTop(Vector3 at, float half)
    {
        float top = float.MinValue;
        for (int k = 0; k < 5; k++)
        {
            float x = k == 0 ? at.X : at.X + ((k & 1) == 0 ? -half : half);
            float z = k == 0 ? at.Z : at.Z + (k < 3 ? -half : half);
            top = MathF.Max(top, _map.HeightAt(x, z));
        }

        return MathF.Max(top, WorldWater.Height);
    }

    /// <summary>
    /// How high a cutter's post stands over its object's position: its mesh's top, the bounds box's corners placed as the object is (turned
    /// and scaled), at least <see cref="PostMinTop"/>; the carver's <see cref="CutterHalfHeight"/> when the mesh's bounds cannot be read.
    /// </summary>
    float PostTop(FoliageObstacles.FoliageObstacle o)
    {
        if (o.Mesh is null || _cutterMeshBounds.GetOrAdd(o.Mesh, ReadCutterMeshBounds) is not { } bounds)
            return CutterHalfHeight;

        var (min, max) = bounds;
        float top = float.MinValue;
        for (int corner = 0; corner < 8; corner++)
        {
            var point = new Vector3((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z);
            top = MathF.Max(top, Vector3.Transform(point, o.Transform).Y);
        }

        return MathF.Max(top - o.Position.Y, PostMinTop);
    }

    /// <summary>
    /// A cutter mesh's stored bounds: read without the geometry, else (when stored chunk lengths stop that walk) from the whole file; null when the
    /// file is missing or neither read gives a finite box. A file the whole read cannot parse is null too, so it never breaks a gather.
    /// </summary>
    (Vector3 Min, Vector3 Max)? ReadCutterMeshBounds(string meshPath)
    {
        if (CollisionPaths.Resolve(_install, meshPath) is not { } file) return null;

        try
        {
            var bounds = OgreMeshReader.TryReadBounds(file, out var fast)
                ? fast
                : OgreMeshReader.ReadFile(file).Bounds;
            if (bounds is not { } b) return null;
            if (!float.IsFinite(b.Min.X + b.Min.Y + b.Min.Z + b.Max.X + b.Max.Y + b.Max.Z)) return null;

            return b.Max.X >= b.Min.X && b.Max.Y >= b.Min.Y && b.Max.Z >= b.Min.Z ? (b.Min, b.Max) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OgreFormatException or ArgumentException
            or IndexOutOfRangeException or OverflowException or OutOfMemoryException)
        {
            return null;
        }
    }

    #endregion
}
