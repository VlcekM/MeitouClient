using System.Numerics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Subtracts solids in geometry order from one walkable triangle at a time. Only the emitted corners outlive a triangle.
/// </summary>
sealed class SurfaceClipper
{
    /// <summary>
    /// Polygon buffers shared across all triangles of this build. No list escapes into the mesh.
    /// </summary>
    readonly List<List<Vector3>> _buffers = [];

    /// <summary>
    /// First buffer still free for this triangle.
    /// </summary>
    int _used;

    /// <summary>
    /// Convex pieces left by the preceding solid.
    /// </summary>
    List<List<Vector3>> _pieces = [];

    /// <summary>
    /// Pieces outside the current solid, in clipping order.
    /// </summary>
    List<List<Vector3>> _next = [];

    /// <summary>
    /// Release every intermediate polygon of the previous triangle and start with the three supplied corners.
    /// </summary>
    internal void Begin(Vector3 a, Vector3 b, Vector3 c)
    {
        _used = 0;
        _pieces.Clear();

        var triangle = Take();
        triangle.Add(a);
        triangle.Add(b);
        triangle.Add(c);
        _pieces.Add(triangle);
    }

    /// <summary>
    /// Remove the portion inside the solid. False when no pieces remain.
    /// </summary>
    internal bool Subtract(NavSolid solid)
    {
        _next.Clear();
        foreach (var piece in _pieces) Outside(piece, solid);

        (_pieces, _next) = (_next, _pieces);
        return _pieces.Count > 0;
    }

    /// <summary>
    /// Emit triangles as a fan from each piece's first corner.
    /// </summary>
    internal void AppendTo(List<Vector3> triangles)
    {
        foreach (var piece in _pieces)
        {
            for (int k = 1; k + 1 < piece.Count; k++)
            {
                triangles.Add(piece[0]);
                triangles.Add(piece[k]);
                triangles.Add(piece[k + 1]);
            }
        }
    }

    /// <summary>
    /// Allocate only when a triangle needs more scratch than any earlier one in the build.
    /// </summary>
    List<Vector3> Take()
    {
        if (_used == _buffers.Count) _buffers.Add([]);

        var polygon = _buffers[_used++];
        polygon.Clear();
        return polygon;
    }

    /// <summary>
    /// Keep a polygon wholly outside one face intact (most polygons near a solid, its own top among them).
    /// Otherwise keep the outside part at each face and pass the inside part to the next face.
    /// </summary>
    void Outside(List<Vector3> polygon, NavSolid solid)
    {
        foreach (var plane in solid.Planes)
        {
            if (!Beyond(polygon, plane)) continue;

            _next.Add(polygon);
            return;
        }

        foreach (var plane in solid.Planes)
        {
            var outside = Take();
            var inside = Take();
            Split(polygon, plane, outside, inside);
            if (outside.Count >= 3) _next.Add(outside);
            if (inside.Count < 3) return;

            polygon = inside;
        }
    }

    /// <summary>
    /// Inside means below every face, by more than the builder's inset under upward faces so the solid's own top stays.
    /// </summary>
    static (Vector3 Normal, float Offset) Face(Vector4 plane) =>
        (new Vector3(plane.X, plane.Y, plane.Z), plane.W + (plane.Y > 0 ? NavSolidCarving.SolidTopInset : 0));

    /// <summary>
    /// Whether every corner is on or outside this face.
    /// </summary>
    static bool Beyond(List<Vector3> polygon, Vector4 plane)
    {
        var (n, d) = Face(plane);
        foreach (var p in polygon)
            if (Vector3.Dot(n, p) + d < 0) return false;

        return true;
    }

    /// <summary>
    /// Keep winding and add the same intersection to both polygons at a plane crossing.
    /// </summary>
    static void Split(List<Vector3> polygon, Vector4 plane, List<Vector3> outside, List<Vector3> inside)
    {
        var (n, d) = Face(plane);
        for (int i = 0; i < polygon.Count; i++)
        {
            var p = polygon[i];
            var q = polygon[(i + 1) % polygon.Count];
            float dp = Vector3.Dot(n, p) + d;
            float dq = Vector3.Dot(n, q) + d;
            (dp >= 0 ? outside : inside).Add(p);
            if ((dp >= 0) == (dq >= 0)) continue;

            var cut = Vector3.Lerp(p, q, dp / (dp - dq));
            outside.Add(cut);
            inside.Add(cut);
        }
    }
}
