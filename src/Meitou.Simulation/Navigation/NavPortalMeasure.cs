using System.Numerics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Measures the narrow portals of a zone's exterior between the collision shapes at their ends (docs/game/pathfinding.md, "Measured portals").
/// A triangle marks every cell it touches, so a shape's hole in the mesh stands up to a cell and a half outside the shape and a passage between
/// two shapes comes out narrower than it is; the original's generator cuts the triangles themselves.
/// </summary>
internal static class NavPortalMeasure
{
    /// <summary>
    /// Portals at least this long are not measured (engine choice: a search reads a width only where the edge is under twice its radius, and a
    /// walker wider than 6 that finds no path is asked again at <see cref="NavAgent.SqueezeRadius"/>).
    /// </summary>
    public const float MeasuredBelow = 12;

    /// <summary>
    /// How many cells outside a shape its hole's vertices may stand: a face at 45° marks cells up to 1.41 cells out, and the vertex is rounded
    /// to the grid.
    /// </summary>
    const float ReachCells = 1.5f;

    /// <summary>
    /// The measured widths of <paramref name="mesh"/>'s portals shorter than <see cref="MeasuredBelow"/> whose two ends are wall vertices beside
    /// two different shapes of <paramref name="geometry"/> that stand further apart than the edge is long; null when there are none.
    /// </summary>
    public static NavPortalWidths? Measure(ZoneNavMesh mesh, ZoneGeometry geometry, NavBuildSettings settings)
    {
        if (geometry.Solids.Count == 0) return null;

        var shapes = new ShapeFootprints(geometry, settings.CellSize * ReachCells, settings.AgentHeight);
        var beside = new Dictionary<int, List<(int Shape, Vector2[] Outline)>>();
        var entries = new List<NavPortalWidth>();
        for (int p = 0; p < mesh.PolygonCount; p++)
        {
            var polygon = mesh.Polygons[p];
            for (int k = 0; k < polygon.Length; k++)
            {
                // Each shared edge once.
                if (mesh.Neighbours[p][k] <= p) continue;

                int ia = polygon[k];
                int ib = polygon[(k + 1) % polygon.Length];
                if (MeasureEdge(mesh, shapes, beside, ia, ib) is { } entry) entries.Add(entry);
            }
        }

        return entries.Count > 0 ? new NavPortalWidths([.. entries]) : null;
    }

    /// <summary>
    /// The measured width of the edge between vertices <paramref name="ia"/> and <paramref name="ib"/>; null when it is long, has an end off the
    /// walls, has no two shapes beside its ends, or the shapes are no further apart than its length.
    /// </summary>
    static NavPortalWidth? MeasureEdge(
        ZoneNavMesh mesh, ShapeFootprints shapes, Dictionary<int, List<(int Shape, Vector2[] Outline)>> beside, int ia, int ib)
    {
        var a = mesh.Vertices[ia];
        var b = mesh.Vertices[ib];
        float length = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
        if (length >= MeasuredBelow || !mesh.IsWallVertex(ia) || !mesh.IsWallVertex(ib)) return null;

        var besideA = BesideOf(mesh, shapes, beside, ia);
        if (besideA.Count == 0) return null;

        var besideB = BesideOf(mesh, shapes, beside, ib);
        if (Apart(besideA, besideB) is not { } width || width <= length) return null;

        // The shapes' holes stand at most the reach outside them at either end.
        return new NavPortalWidth(new(a.X, a.Z), new(b.X, b.Z), MathF.Min(width, length + 2 * shapes.Reach));
    }

    /// <summary>
    /// The shapes beside vertex <paramref name="vertex"/>, looked up once (<paramref name="beside"/> keeps them per vertex).
    /// </summary>
    static List<(int Shape, Vector2[] Outline)> BesideOf(
        ZoneNavMesh mesh, ShapeFootprints shapes, Dictionary<int, List<(int Shape, Vector2[] Outline)>> beside, int vertex)
    {
        if (!beside.TryGetValue(vertex, out var found)) beside[vertex] = found = shapes.Beside(mesh.Vertices[vertex]);
        return found;
    }

    /// <summary>
    /// The least distance between a shape of <paramref name="besideA"/> and a different shape of <paramref name="besideB"/>; null with no such
    /// pair.
    /// </summary>
    static float? Apart(List<(int Shape, Vector2[] Outline)> besideA, List<(int Shape, Vector2[] Outline)> besideB)
    {
        float? least = null;
        foreach (var (shapeA, outlineA) in besideA)
        {
            foreach (var (shapeB, outlineB) in besideB)
            {
                if (shapeA == shapeB) continue;

                float d = ConvexOutline.Distance(outlineA, outlineB);
                if (least is null || d < least) least = d;
            }
        }

        return least;
    }
}

/// <summary>
/// The outlines on (X, Z) of a zone's convex collision shapes at a height, in zone-local coordinates (world floats are too coarse at the map's
/// far corners).
/// </summary>
internal sealed class ShapeFootprints
{
    /// <summary>
    /// How far over a vertex the slab starts in which a shape counts as standing beside it (engine choice: over the skirt of the ground).
    /// </summary>
    const float FloorInset = 1;

    /// <summary>
    /// The side of a cell of <see cref="_cells"/>.
    /// </summary>
    const float CellSide = 64;

    /// <summary>
    /// The zone's gathered geometry: its solids and its corner, the origin of the local coordinates.
    /// </summary>
    readonly ZoneGeometry _geometry;

    /// <summary>
    /// The height of the slab over a vertex.
    /// </summary>
    readonly float _agentHeight;

    /// <summary>
    /// Per grid cell, the solids whose box, grown by the reach, touches it.
    /// </summary>
    readonly Dictionary<(int, int), List<int>> _cells = [];

    /// <summary>
    /// Per solid, its corners and edges; made when a vertex first comes near its box.
    /// </summary>
    readonly ShapeFrame?[] _frames;

    /// <summary>
    /// The outlines made so far, by solid and vertex height.
    /// </summary>
    readonly Dictionary<(int, float), Vector2[]> _outlines = [];

    /// <summary>
    /// How far outside a shape its hole's vertices may stand.
    /// </summary>
    public float Reach { get; }

    /// <summary>
    /// The footprints of <paramref name="geometry"/>'s solids for vertices within <paramref name="reach"/> of them.
    /// </summary>
    public ShapeFootprints(ZoneGeometry geometry, float reach, float agentHeight)
    {
        _geometry = geometry;
        _agentHeight = agentHeight;
        _frames = new ShapeFrame?[geometry.Solids.Count];
        Reach = reach;
        for (int i = 0; i < geometry.Solids.Count; i++) AddToCells(i);
    }

    /// <summary>
    /// The shapes whose outline, in the slab a walker standing at <paramref name="vertex"/> fills, lies within <see cref="Reach"/> of it: each
    /// shape's index and outline.
    /// </summary>
    public List<(int Shape, Vector2[] Outline)> Beside(Vector3 vertex)
    {
        var found = new List<(int, Vector2[])>();
        if (!_cells.TryGetValue(CellOf(vertex.X, vertex.Z), out var near)) return found;

        var at = new Vector2(vertex.X - _geometry.ZoneMin.X, vertex.Z - _geometry.ZoneMin.Y);
        foreach (int i in near)
        {
            var solid = _geometry.Solids[i];
            bool inBox = vertex.X >= solid.Min.X - Reach && vertex.X <= solid.Max.X + Reach
                && vertex.Z >= solid.Min.Y - Reach && vertex.Z <= solid.Max.Y + Reach;
            if (!inBox) continue;

            var outline = OutlineAt(i, vertex.Y);
            if (outline.Length >= 3 && ConvexOutline.Distance(outline, at) <= Reach) found.Add((i, outline));
        }

        return found;
    }

    /// <summary>
    /// The outline of solid <paramref name="index"/> in the slab over a vertex at <paramref name="height"/>, made once per height (mesh
    /// vertices stand on the height grid, so many share one).
    /// </summary>
    Vector2[] OutlineAt(int index, float height)
    {
        var key = (index, height);
        if (_outlines.TryGetValue(key, out var outline)) return outline;

        var frame = _frames[index] ??= new ShapeFrame(_geometry.Solids[index], _geometry.ZoneMin);
        return _outlines[key] = frame.Outline(height + FloorInset, height + _agentHeight);
    }

    /// <summary>
    /// Enters solid <paramref name="index"/> in every cell its box, grown by the reach, touches.
    /// </summary>
    void AddToCells(int index)
    {
        var solid = _geometry.Solids[index];
        var (x0, z0) = CellOf(solid.Min.X - Reach, solid.Min.Y - Reach);
        var (x1, z1) = CellOf(solid.Max.X + Reach, solid.Max.Y + Reach);
        for (int x = x0; x <= x1; x++)
        {
            for (int z = z0; z <= z1; z++)
            {
                if (!_cells.TryGetValue((x, z), out var list)) _cells[(x, z)] = list = [];
                list.Add(index);
            }
        }
    }

    /// <summary>
    /// The grid cell of a world point.
    /// </summary>
    static (int X, int Z) CellOf(float x, float z) => ((int)MathF.Floor(x / CellSide), (int)MathF.Floor(z / CellSide));
}

/// <summary>
/// A convex collision shape as its edges, in zone-local coordinates on (X, Z) and world heights.
/// </summary>
internal sealed class ShapeFrame
{
    /// <summary>
    /// How far outside a plane a line may run and still be on the shape (float planes at world coordinates).
    /// </summary>
    const double PlaneSlack = 0.02;

    /// <summary>
    /// The edges: where two planes meet inside all the others. Two planes that nearly coincide give lines across a face as well, which lie in
    /// the shape all the same.
    /// </summary>
    readonly List<(Vector3 A, Vector3 B)> _edges = [];

    /// <summary>
    /// The frame of <paramref name="solid"/>, local to <paramref name="origin"/> on (X, Z).
    /// </summary>
    public ShapeFrame(NavSolid solid, Vector2 origin)
    {
        var planes = new (Vector3d Normal, double D)[solid.Planes.Length];
        for (int i = 0; i < planes.Length; i++)
        {
            var p = solid.Planes[i];
            planes[i] = (new(p.X, p.Y, p.Z), p.W + (double)p.X * origin.X + (double)p.Z * origin.Y);
        }

        for (int i = 0; i < planes.Length; i++)
        {
            for (int j = i + 1; j < planes.Length; j++)
            {
                if (Edge(planes, i, j) is { } edge) _edges.Add(edge);
            }
        }
    }

    /// <summary>
    /// The outline on (X, Z) of the shape's part between the heights <paramref name="bottom"/> and <paramref name="top"/>: the hull of the
    /// edge ends in the slab and of the points where edges cross its two levels (fewer than three points when the shape does not reach into it).
    /// </summary>
    public Vector2[] Outline(float bottom, float top)
    {
        var points = new List<Vector2>();
        foreach (var (a, b) in _edges)
        {
            if (a.Y >= bottom && a.Y <= top) points.Add(new(a.X, a.Z));
            if (b.Y >= bottom && b.Y <= top) points.Add(new(b.X, b.Z));
            AddCrossing(points, a, b, bottom);
            AddCrossing(points, a, b, top);
        }

        return NavGeometry.ConvexHull2D(points);
    }

    /// <summary>
    /// Adds the point where the segment from <paramref name="a"/> to <paramref name="b"/> crosses <paramref name="height"/>, if it does.
    /// </summary>
    static void AddCrossing(List<Vector2> points, Vector3 a, Vector3 b, float height)
    {
        if ((a.Y - height) * (b.Y - height) >= 0) return;

        var at = Vector3.Lerp(a, b, (height - a.Y) / (b.Y - a.Y));
        points.Add(new(at.X, at.Z));
    }

    /// <summary>
    /// The part of the line planes <paramref name="i"/> and <paramref name="j"/> meet in that is inside every other plane; null when they are
    /// parallel or no part is.
    /// </summary>
    static (Vector3 A, Vector3 B)? Edge((Vector3d Normal, double D)[] planes, int i, int j)
    {
        var (ni, di) = planes[i];
        var (nj, dj) = planes[j];
        var along = Vector3d.Cross(ni, nj);
        double lengthSquared = Vector3d.Dot(along, along);
        if (lengthSquared < 1e-8) return null;

        // The point of the line nearest the origin.
        var start = (Vector3d.Cross(nj, along) * -di + Vector3d.Cross(along, ni) * -dj) / lengthSquared;
        double from = double.NegativeInfinity;
        double to = double.PositiveInfinity;
        for (int k = 0; k < planes.Length; k++)
        {
            if (k == i || k == j) continue;

            var (n, d) = planes[k];
            double slope = Vector3d.Dot(n, along);
            double side = Vector3d.Dot(n, start) + d;
            if (Math.Abs(slope) < 1e-9)
            {
                if (side > PlaneSlack) return null;
                continue;
            }

            if (slope > 0) to = Math.Min(to, -side / slope);
            else from = Math.Max(from, -side / slope);

            if (from >= to) return null;
        }

        if (double.IsInfinity(from) || double.IsInfinity(to)) return null;

        return ((start + along * from).ToVector3(), (start + along * to).ToVector3());
    }
}

/// <summary>
/// A vector of doubles: plane arithmetic at world coordinates.
/// </summary>
internal readonly record struct Vector3d(double X, double Y, double Z)
{
    /// <summary>
    /// The sum.
    /// </summary>
    public static Vector3d operator +(Vector3d a, Vector3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    /// <summary>
    /// The vector scaled.
    /// </summary>
    public static Vector3d operator *(Vector3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    /// <summary>
    /// The vector divided.
    /// </summary>
    public static Vector3d operator /(Vector3d a, double s) => new(a.X / s, a.Y / s, a.Z / s);

    /// <summary>
    /// The dot product.
    /// </summary>
    public static double Dot(Vector3d a, Vector3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>
    /// The cross product.
    /// </summary>
    public static Vector3d Cross(Vector3d a, Vector3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>
    /// As floats.
    /// </summary>
    public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);
}

/// <summary>
/// Distances between convex outlines on a plane (counter-clockwise, three points or more).
/// </summary>
internal static class ConvexOutline
{
    /// <summary>
    /// The distance from <paramref name="point"/> to <paramref name="outline"/>; 0 inside it.
    /// </summary>
    public static float Distance(Vector2[] outline, Vector2 point)
    {
        if (Contains(outline, point)) return 0;

        float least = float.MaxValue;
        for (int i = 0; i < outline.Length; i++)
            least = MathF.Min(least, ToSegment(point, outline[i], outline[(i + 1) % outline.Length]));

        return least;
    }

    /// <summary>
    /// The distance between two outlines; 0 where they overlap.
    /// </summary>
    public static float Distance(Vector2[] a, Vector2[] b)
    {
        if (Crosses(a, b)) return 0;

        float least = float.MaxValue;
        foreach (var point in a) least = MathF.Min(least, Distance(b, point));
        foreach (var point in b) least = MathF.Min(least, Distance(a, point));
        return least;
    }

    /// <summary>
    /// Whether <paramref name="point"/> is inside <paramref name="outline"/> or on it.
    /// </summary>
    static bool Contains(Vector2[] outline, Vector2 point)
    {
        for (int i = 0; i < outline.Length; i++)
        {
            if (Cross(outline[i], outline[(i + 1) % outline.Length], point) < 0) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether an edge of <paramref name="a"/> crosses an edge of <paramref name="b"/> (two outlines can overlap with no corner inside the
    /// other).
    /// </summary>
    static bool Crosses(Vector2[] a, Vector2[] b)
    {
        for (int i = 0; i < a.Length; i++)
        {
            for (int j = 0; j < b.Length; j++)
            {
                if (SegmentsCross(a[i], a[(i + 1) % a.Length], b[j], b[(j + 1) % b.Length])) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the segments p0 p1 and q0 q1 cross each other properly.
    /// </summary>
    static bool SegmentsCross(Vector2 p0, Vector2 p1, Vector2 q0, Vector2 q1)
    {
        float d1 = Cross(p0, p1, q0);
        float d2 = Cross(p0, p1, q1);
        float d3 = Cross(q0, q1, p0);
        float d4 = Cross(q0, q1, p1);
        return d1 * d2 < 0 && d3 * d4 < 0;
    }

    /// <summary>
    /// The distance from <paramref name="point"/> to the segment from <paramref name="a"/> to <paramref name="b"/>.
    /// </summary>
    static float ToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var along = b - a;
        float lengthSquared = along.LengthSquared();
        float t = lengthSquared > 0 ? Math.Clamp(Vector2.Dot(point - a, along) / lengthSquared, 0, 1) : 0;
        return Vector2.Distance(point, a + along * t);
    }

    /// <summary>
    /// Twice the signed area of the triangle a b c: positive when c is left of a b.
    /// </summary>
    static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
}
