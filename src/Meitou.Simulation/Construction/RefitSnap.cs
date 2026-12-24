using System.Numerics;
using System.Runtime.InteropServices;

namespace Meitou.Simulation.Construction;

/// <summary>
/// The original's two-step snap of a point onto the navmesh (<b>Verified</b>, the closest-point wrapper <c>FUN_1403a2fa0</c> / <c>FUN_1403a2300</c>,
/// docs/game/pathfinding.md "Refit snap"): the 3D closest point within a cube of the call's reach, then the nearest point kept the call's extent
/// clear of the mesh's boundary. A town's centre is snapped with <see cref="Reach"/> and <see cref="Clearance"/>, a rock's walk point with its own
/// (<c>getPosWithinChoppingRange</c>, docs/game/buildings-production.md "Work distance"), a prisoner leaving a cage with the hold clear's
/// (docs/game/locks.md "Exit spot").
/// </summary>
static class RefitSnap
{
    /// <summary>
    /// The half size of the cube the town refit's 3D closest-point query searches (500 units, 50 in Havok space).
    /// </summary>
    public const float Reach = 500;
    /// <summary>
    /// The town refit's clearance extent (2 Havok = 20 units): the clearance step's distance from the mesh's boundary, its first search box's half
    /// size and its vertical reach (the up component stays at the extent).
    /// </summary>
    public const float Clearance = 20;
    /// <summary>
    /// The clearance step's search boxes: the extent doubled on each of three iterations (1, 2 and 4 extents); the first box that finds a point wins.
    /// </summary>
    const int Iterations = 3;
    /// <summary>
    /// The spacing of the clearance search's candidate grid (engine choice; the original solves the 2D problem exactly).
    /// </summary>
    const float GridStep = 0.25f;

    /// <summary>
    /// The snapped point for <paramref name="centre"/> on <paramref name="faces"/>: step 1 within <paramref name="reach"/>, then the clearance step
    /// of <paramref name="extent"/> from its point (step 1's point when no box finds one); null when no unfiltered face lies within the reach (no
    /// snap). The defaults are the town refit's.
    /// </summary>
    public static Vector3? Snap(IReadOnlyList<SurfaceFace> faces, Vector3 centre, float reach = Reach, float extent = Clearance)
    {
        var first = Closest(faces, centre, reach);
        if (first is null) return null;

        return Clear(faces, first.Value, extent) ?? first;
    }

    /// <summary>
    /// <see cref="Snap(IReadOnlyList{SurfaceFace}, Vector3, float, float)"/> over the faces <paramref name="walk"/> knows round <paramref name="at"/>,
    /// taken out to the cube plus the clearance step's largest box and its edge reach (5 extents), which may lie round a point found at the cube's
    /// side. False when the walkability knows no faces there (a stand-in without a navmesh); <paramref name="snapped"/> is null then, and also when
    /// no face lies within the reach.
    /// </summary>
    public static bool TrySnap(IWalkability walk, Vector3 at, float reach, float extent, out Vector3? snapped)
    {
        snapped = null;
        if (Navigation.NavSurfaceFaces.ForSnap(walk, at, reach + 5 * extent) is not { } faces) return false;

        snapped = Snap(faces, at, reach, extent);
        return true;
    }

    #region Step 1

    /// <summary>
    /// The point of the unfiltered faces nearest to <paramref name="at"/> in 3D, among the faces whose box meets the cube of half size
    /// <paramref name="reach"/> round it.
    /// </summary>
    public static Vector3? Closest(IReadOnlyList<SurfaceFace> faces, Vector3 at, float reach = Reach)
    {
        Vector3? best = null;
        float bestDistance = float.MaxValue;
        foreach (var face in faces)
        {
            if (face.Filtered || !BoxMeets(face, at.X, at.Z, reach, at.Y, reach)) continue;

            foreach (var (a, b, c) in For(face).Triangles)
            {
                var point = ClosestOnTriangle(at, a, b, c);
                float d = Vector3.DistanceSquared(at, point);
                if (d >= bestDistance) continue;

                bestDistance = d;
                best = point;
            }
        }

        return best;
    }

    /// <summary>
    /// The point of triangle (a, b, c) nearest to <paramref name="p"/>.
    /// </summary>
    static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;

        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;

        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));

        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;

        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));

        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));

        float denominator = 1 / (va + vb + vc);
        return a + ab * (vb * denominator) + ac * (vc * denominator);
    }

    #endregion

    #region Step 2

    /// <summary>
    /// The clearance step of <paramref name="extent"/> from <paramref name="start"/>: for each search box in turn the faces in it (horizontally the
    /// box, vertically the extent), then the point nearest the start in X/Z that lies on one of them and is at least the extent from every open edge
    /// of them; null when no box has one. Engine choice: plain distance to the open edges, where the original grows the 2D convex hull of each
    /// boundary loop by the extent with 8 segments per corner (docs/game/pathfinding.md "Refit snap").
    /// </summary>
    static Vector3? Clear(IReadOnlyList<SurfaceFace> faces, Vector3 start, float extent)
    {
        float box = extent;
        for (int k = 0; k < Iterations; k++, box *= 2)
        {
            var near = faces.Where(f => BoxMeets(f, start.X, start.Z, box, start.Y, extent)).ToList();
            var edges = OpenEdges(near, start, box + extent);
            var found = Nearest(near, edges, start, box, extent);
            if (found is not null) return found;
        }

        return null;
    }

    /// <summary>
    /// The open edges (X/Z ends) of the faces that lie within <paramref name="reach"/> of the start's X/Z.
    /// </summary>
    static List<(Vector2 A, Vector2 B)> OpenEdges(List<SurfaceFace> near, Vector3 start, float reach)
    {
        var edges = new List<(Vector2, Vector2)>();
        var at = new Vector2(start.X, start.Z);
        foreach (var face in near)
        {
            for (int k = 0; k < face.Corners.Length; k++)
            {
                if (!face.OpenEdges[k]) continue;

                var a = new Vector2(face.Corners[k].X, face.Corners[k].Z);
                var b = new Vector2(face.Corners[(k + 1) % face.Corners.Length].X, face.Corners[(k + 1) % face.Corners.Length].Z);
                if (SegmentDistance(at, a, b) < reach) edges.Add((a, b));
            }
        }

        return edges;
    }

    /// <summary>
    /// The candidate nearest the start on the grid of <see cref="GridStep"/> over the box that stands on a face and clears every edge; its height is
    /// the face's, the one nearest the start's height where faces stack. Null when none. <paramref name="extent"/> is the clearance and the vertical
    /// reach.
    /// </summary>
    static Vector3? Nearest(List<SurfaceFace> near, List<(Vector2 A, Vector2 B)> edges, Vector3 start, float box, float extent)
    {
        int n = (int)(box / GridStep);
        if (near.Count == 0) return null;

        var search = new ClearanceSearch(near, edges, start, extent);
        search.Search(-n, n, -n, n);
        return search.Best;
    }

    /// <summary>
    /// Subdivide the grid around the start. Reject a tile when even its closest sample loses, no face lies under it or one edge excludes the entire
    /// tile. Each tile tests only the faces and edges of its parent's that reach it.
    /// </summary>
    sealed class ClearanceSearch
    {
        /// <summary>
        /// How far (units) beyond a tile a face or an edge's clearance may end and still be tested there: rounding at world scale.
        /// </summary>
        const float Slack = 1;

        /// <summary>
        /// The point searched round.
        /// </summary>
        readonly Vector3 _start;

        /// <summary>
        /// The clearance and the vertical reach.
        /// </summary>
        readonly float _extent;

        /// <summary>
        /// The faces of the tiles from the whole grid down to the one searched now, each tile's after its parent's, in the caller's order.
        /// </summary>
        readonly List<SurfaceFace> _faces;

        /// <summary>
        /// The open edges, laid out as <see cref="_faces"/>.
        /// </summary>
        readonly List<(Vector2 A, Vector2 B)> _edges;

        /// <summary>
        /// Squared grid distance and original scan order for equal distances.
        /// </summary>
        (int Distance, int X, int Z) _best = (int.MaxValue, 0, 0);

        /// <summary>
        /// A search over <paramref name="faces"/> and <paramref name="edges"/> round <paramref name="start"/>.
        /// </summary>
        public ClearanceSearch(List<SurfaceFace> faces, List<(Vector2 A, Vector2 B)> edges, Vector3 start, float extent)
        {
            _start = start;
            _extent = extent;
            _faces = [.. faces];
            _edges = [.. edges];
        }

        /// <summary>
        /// The winning sample so far.
        /// </summary>
        public Vector3? Best { get; private set; }

        /// <summary>
        /// Searches the grid samples from (<paramref name="left"/>, <paramref name="low"/>) to (<paramref name="right"/>, <paramref name="high"/>).
        /// </summary>
        public void Search(int left, int right, int low, int high) => Visit(left, right, low, high, 0, 0);

        /// <summary>
        /// Searches one tile; its parent's faces and edges start at <paramref name="firstFace"/> and <paramref name="firstEdge"/>.
        /// </summary>
        void Visit(int left, int right, int low, int high, int firstFace, int firstEdge)
        {
            int x = Math.Clamp(0, left, right);
            int z = Math.Clamp(0, low, high);
            var key = (x * x + z * z, x, z);
            if (key.CompareTo(_best) >= 0) return;

            if (left == right && low == high)
            {
                Test(key, firstFace, firstEdge);
                return;
            }

            int faces = _faces.Count, edges = _edges.Count;
            NarrowFaces(Point(left, low), Point(right, high), firstFace);
            if (_faces.Count > faces)
            {
                NarrowEdges(Point(left, low), Point(right, high), firstEdge);
                if (!Blocked(left, right, low, high, edges)) Split(left, right, low, high, faces, edges);
            }

            _faces.RemoveRange(faces, _faces.Count - faces);
            _edges.RemoveRange(edges, _edges.Count - edges);
        }

        /// <summary>
        /// Takes the sample <paramref name="key"/> names when it stands on a face and clears every edge.
        /// </summary>
        void Test((int Distance, int X, int Z) key, int firstFace, int firstEdge)
        {
            var p = Point(key.X, key.Z);
            if (!ClearOf(CollectionsMarshal.AsSpan(_edges)[firstEdge..], p, _extent)) return;
            if (!TryHeight(CollectionsMarshal.AsSpan(_faces)[firstFace..], p, _start.Y, _extent, out float y)) return;

            _best = key;
            Best = new Vector3(p.X, y, p.Y);
        }

        /// <summary>
        /// Search the half nearer the origin first along the longer axis.
        /// </summary>
        void Split(int left, int right, int low, int high, int firstFace, int firstEdge)
        {
            if (right - left > high - low)
            {
                int mid = left + (right - left) / 2;
                if (mid < 0) Visit(mid + 1, right, low, high, firstFace, firstEdge);
                Visit(left, mid, low, high, firstFace, firstEdge);
                if (mid >= 0) Visit(mid + 1, right, low, high, firstFace, firstEdge);
                return;
            }

            int split = low + (high - low) / 2;
            if (split < 0) Visit(left, right, split + 1, high, firstFace, firstEdge);
            Visit(left, right, low, split, firstFace, firstEdge);
            if (split >= 0) Visit(left, right, split + 1, high, firstFace, firstEdge);
        }

        /// <summary>
        /// Appends the parent's faces whose box, seen from above, meets the tile from <paramref name="lo"/> to <paramref name="hi"/>.
        /// </summary>
        void NarrowFaces(Vector2 lo, Vector2 hi, int first)
        {
            int end = _faces.Count;
            for (int i = first; i < end; i++)
            {
                var (min, max) = For(_faces[i]).Plan;
                if (min.X > hi.X + Slack || max.X < lo.X - Slack || min.Y > hi.Y + Slack || max.Y < lo.Y - Slack) continue;

                _faces.Add(_faces[i]);
            }
        }

        /// <summary>
        /// Appends the parent's edges whose clearance reaches the circle round the tile from <paramref name="lo"/> to <paramref name="hi"/>.
        /// </summary>
        void NarrowEdges(Vector2 lo, Vector2 hi, int first)
        {
            var middle = (lo + hi) / 2;
            float reach = Vector2.Distance(lo, hi) / 2 + _extent + Slack;
            int end = _edges.Count;
            for (int i = first; i < end; i++)
            {
                var (a, b) = _edges[i];
                if (SegmentDistance(middle, a, b) < reach) _edges.Add((a, b));
            }
        }

        /// <summary>
        /// World coordinates of a grid sample.
        /// </summary>
        Vector2 Point(int x, int z) => new(_start.X + x * GridStep, _start.Z + z * GridStep);

        /// <summary>
        /// The clearance capsule of a segment is convex. Leave a margin for rounding at world scale and test borderline samples individually.
        /// </summary>
        bool Blocked(int left, int right, int low, int high, int firstEdge)
        {
            float limit = _extent - 0.125f;
            foreach (var (a, b) in CollectionsMarshal.AsSpan(_edges)[firstEdge..])
            {
                if (SegmentDistance(Point(left, low), a, b) >= limit || SegmentDistance(Point(right, high), a, b) >= limit) continue;
                if (SegmentDistance(Point(right, low), a, b) < limit && SegmentDistance(Point(left, high), a, b) < limit) return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Whether <paramref name="p"/> is at least <paramref name="clearance"/> from every edge.
    /// </summary>
    static bool ClearOf(ReadOnlySpan<(Vector2 A, Vector2 B)> edges, Vector2 p, float clearance)
    {
        foreach (var (a, b) in edges)
        {
            if (SegmentDistance(p, a, b) < clearance) return false;
        }

        return true;
    }

    /// <summary>
    /// The height at X/Z of the face under it whose surface is nearest <paramref name="nearY"/> (within <paramref name="reach"/>); false when no
    /// face lies under the point.
    /// </summary>
    static bool TryHeight(ReadOnlySpan<SurfaceFace> near, Vector2 p, float nearY, float reach, out float height)
    {
        height = 0;
        bool found = false;
        foreach (var face in near)
        {
            if (!HeightAt(face, p, out float y) || MathF.Abs(y - nearY) > reach) continue;
            if (found && MathF.Abs(y - nearY) >= MathF.Abs(height - nearY)) continue;

            height = y;
            found = true;
        }

        return found;
    }

    /// <summary>
    /// The height of the face's surface at X/Z, false when the point is outside it seen from above.
    /// </summary>
    static bool HeightAt(SurfaceFace face, Vector2 p, out float y)
    {
        var c = face.Corners;
        for (int k = 1; k + 1 < c.Length; k++)
        {
            if (!Barycentric(p, c[0], c[k], c[k + 1], out float u, out float v, out float w)) continue;
            if (u < -1e-5f || v < -1e-5f || w < -1e-5f) continue;

            y = face.SurfaceHeight?.Invoke(p.X, p.Y) ?? u * c[0].Y + v * c[k].Y + w * c[k + 1].Y;
            return true;
        }

        y = 0;
        return false;
    }

    /// <summary>
    /// The barycentric coordinates of X/Z in triangle (a, b, c) seen from above; false for a degenerate triangle.
    /// </summary>
    static bool Barycentric(Vector2 p, Vector3 a, Vector3 b, Vector3 c, out float u, out float v, out float w)
    {
        float denominator = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
        u = v = w = 0;
        if (MathF.Abs(denominator) < 1e-9f) return false;

        u = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Y - c.Z)) / denominator;
        v = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Y - c.Z)) / denominator;
        w = 1 - u - v;
        return true;
    }

    #endregion

    #region Shared

    /// <summary>
    /// Whether the face's box meets the box of half size <paramref name="half"/> round (<paramref name="x"/>, <paramref name="z"/>) and
    /// <paramref name="halfY"/> round <paramref name="y"/>.
    /// </summary>
    static bool BoxMeets(SurfaceFace face, float x, float z, float half, float y, float halfY)
    {
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        foreach (var c in face.Corners)
        {
            lo = Vector3.Min(lo, c);
            hi = Vector3.Max(hi, c);
        }

        if (hi.X < x - half || lo.X > x + half || hi.Z < z - half || lo.Z > z + half) return false;
        if (face.SurfaceHeight is not null) (lo.Y, hi.Y) = For(face).HeightRange;

        return hi.Y >= y - halfY && lo.Y <= y + halfY;
    }

    /// <summary>
    /// The distance from <paramref name="p"/> to the segment (a, b).
    /// </summary>
    static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float length = ab.LengthSquared();
        float t = length < 1e-12f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / length, 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    #endregion

    #region Surface

    /// <summary>
    /// The triangles each face is queried as, kept per face (a face is queried many times in one snap).
    /// </summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SurfaceFace, Prepared> Cache = new();

    /// <summary>
    /// The longest triangle edge the surface is cut to where a face knows its own heights: twice the 18-unit terrain sample spacing, the
    /// resolution the original's terrain mesh is generated at (every second height sample).
    /// </summary>
    const float SurfaceEdge = 36;

    /// <summary>
    /// A face's query triangles, the height range they cover and the face's box seen from above.
    /// </summary>
    sealed record Prepared(List<(Vector3 A, Vector3 B, Vector3 C)> Triangles, (float Lo, float Hi) HeightRange, (Vector2 Min, Vector2 Max) Plan);

    /// <summary>
    /// The face's triangles: the fan over its corners, cut to <see cref="SurfaceEdge"/> with the heights of <see cref="SurfaceFace.SurfaceHeight"/> at
    /// every corner when the face has them (a navmesh polygon spans slopes its corner heights do not follow: Goonrock's live 3D snap landed 15 units
    /// from the one on the original's terrain mesh).
    /// </summary>
    static Prepared For(SurfaceFace face) => Cache.GetValue(face, Build);

    /// <summary>
    /// <see cref="For"/> without the cache.
    /// </summary>
    static Prepared Build(SurfaceFace face)
    {
        var triangles = new List<(Vector3, Vector3, Vector3)>();
        var c = face.Corners;
        for (int k = 1; k + 1 < c.Length; k++)
        {
            if (face.SurfaceHeight is { } height) Cut(triangles, height, c[0], c[k], c[k + 1], 0);
            else triangles.Add((c[0], c[k], c[k + 1]));
        }

        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var (a, b, d) in triangles)
        {
            lo = MathF.Min(lo, MathF.Min(a.Y, MathF.Min(b.Y, d.Y)));
            hi = MathF.Max(hi, MathF.Max(a.Y, MathF.Max(b.Y, d.Y)));
        }

        return new Prepared(triangles, (lo, hi), PlanOf(c));
    }

    /// <summary>
    /// The box of <paramref name="corners"/> seen from above (X/Z).
    /// </summary>
    static (Vector2 Min, Vector2 Max) PlanOf(Vector3[] corners)
    {
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var c in corners)
        {
            min = Vector2.Min(min, new Vector2(c.X, c.Z));
            max = Vector2.Max(max, new Vector2(c.X, c.Z));
        }

        return (min, max);
    }

    /// <summary>
    /// Adds triangle (a, b, c) to the list, cut into four at its edge midpoints (heights from <paramref name="height"/>) until no edge is longer than
    /// <see cref="SurfaceEdge"/>.
    /// </summary>
    static void Cut(List<(Vector3, Vector3, Vector3)> list, Func<float, float, float> height, Vector3 a, Vector3 b, Vector3 c, int depth)
    {
        float longest = MathF.Max(Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z)),
            MathF.Max(Vector2.Distance(new(b.X, b.Z), new(c.X, c.Z)), Vector2.Distance(new(c.X, c.Z), new(a.X, a.Z))));
        if (longest <= SurfaceEdge || depth >= 6)
        {
            list.Add((OnSurface(height, a), OnSurface(height, b), OnSurface(height, c)));
            return;
        }

        var ab = (a + b) / 2;
        var bc = (b + c) / 2;
        var ca = (c + a) / 2;
        Cut(list, height, a, ab, ca, depth + 1);
        Cut(list, height, ab, b, bc, depth + 1);
        Cut(list, height, ca, bc, c, depth + 1);
        Cut(list, height, ab, bc, ca, depth + 1);
    }

    /// <summary>
    /// The point with the surface's height at its X/Z.
    /// </summary>
    static Vector3 OnSurface(Func<float, float, float> height, Vector3 p) => p with { Y = height(p.X, p.Z) };

    #endregion
}
