using System.Buffers;
using System.Numerics;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// Reduces a triangle list by edge collapses chosen by quadric error, for the mesh levels a character mesh does not ship with
/// (docs/character-renderer.md, "Generated LOD"). It only ever re-points triangle corners at vertices the part already has, so the
/// vertex buffer, the skinning weights and every level share one upload. Vertices that sit at one position (UV or normal seams) are one
/// point for the topology; a corner moved onto a seamed point takes the vertex of that point with the nearest UV and normal.
/// </summary>
internal static class MeshSimplifier
{
    /// <summary>
    /// With the texture guard: the most a corner's texture coordinate may differ from what its triangle's mapping gives at the corner's new position
    /// (texture units).
    /// </summary>
    const float UvTolerance = 0.01f;

    /// <summary>
    /// The triangle lists after reducing to each of <paramref name="fractions"/> of the input triangles (descending), in one run: a list is a
    /// snapshot, so each is the previous one reduced further. Stops early at <paramref name="floor"/> triangles (the remaining lists then repeat the
    /// last). With <paramref name="uvPerWorld"/> above 0 (a switch; <see cref="UvPerWorld"/> gives the part's value) a collapse is refused when a
    /// corner it moves has no vertex at the new point whose texture coordinate is within <see cref="UvTolerance"/> of what the corner's triangle
    /// mapping gives there, and the corner takes the best such vertex: a texture would show a jump to another UV island, or a stretched mapping, as a
    /// smear. When <paramref name="minBoundaryCos"/> is above -1, an open border vertex only collapses along two nearly collinear open edges.
    /// </summary>
    public static uint[][] Chain(Vertex[] vertices, uint[] indices, float[] fractions, int floor, float uvPerWorld = 0, float minBoundaryCos = -1f)
    {
        int triCount = indices.Length / 3;
        var result = new uint[fractions.Length][];
        if (triCount == 0)
        {
            Array.Fill(result, indices);
            return result;
        }

        using var run = new Collapses(vertices, indices, uvPerWorld, minBoundaryCos);
        run.AddPlanes();
        run.AddOpenEdges();
        run.QueueEdges();
        run.Reduce(result, fractions, floor);
        return result;
    }

    /// <summary>
    /// Thread-local pool of cleared <see cref="List{T}"/> instances reused by <see cref="Collapses"/> for per-point vertex/triangle buckets.
    /// </summary>
    [ThreadStatic]
    static Stack<List<int>>? s_listPool;

    /// <summary>
    /// Rents a cleared <see cref="List{T}"/> from the thread-local pool.
    /// </summary>
    static List<int> RentList() => s_listPool is { Count: > 0 } pool ? pool.Pop() : [];

    /// <summary>
    /// Clears and returns <paramref name="list"/> to the thread-local pool (up to 8192 entries per thread).
    /// </summary>
    static void ReturnList(List<int> list)
    {
        list.Clear();
        var pool = s_listPool ??= new Stack<List<int>>();
        if (pool.Count < 8192) pool.Push(list);
    }

    /// <summary>
    /// One run of <see cref="Chain"/>: the welded topology, the points' quadrics, the queue of candidate collapses and the collapses done.
    /// </summary>
    sealed class Collapses : IDisposable
    {
        #region Topology

        /// <summary>
        /// Thread-local reusable scratch collections shared across <see cref="Collapses"/> runs on the same thread.
        /// </summary>
        [ThreadStatic]
        static Dictionary<Vector3, int>? s_points;

        /// <summary>
        /// Thread-local reusable edge use map.
        /// </summary>
        [ThreadStatic]
        static Dictionary<(int, int), int>? s_edgeUse;

        /// <summary>
        /// Thread-local reusable snapshot pick cache.
        /// </summary>
        [ThreadStatic]
        static Dictionary<(int Vertex, int Group), int>? s_pick;

        /// <summary>
        /// Thread-local reusable collapse priority queue.
        /// </summary>
        [ThreadStatic]
        static PriorityQueue<(int From, int To, int VersionFrom, int VersionTo), double>? s_queue;

        /// <summary>
        /// Thread-local reusable list of group vertex lists.
        /// </summary>
        [ThreadStatic]
        static List<List<int>>? s_groupVertices;

        /// <summary>
        /// The part's vertices.
        /// </summary>
        readonly Vertex[] _vertices;

        /// <summary>
        /// The input's triangle count.
        /// </summary>
        readonly int _triCount;

        /// <summary>
        /// Each vertex's welded point.
        /// </summary>
        readonly int[] _groupOf;

        /// <summary>
        /// Each point's vertices.
        /// </summary>
        readonly List<List<int>> _groupVertices;

        /// <summary>
        /// The point count.
        /// </summary>
        readonly int _groups;

        /// <summary>
        /// Each triangle corner's point (moved by the collapses).
        /// </summary>
        readonly int[] _tg;

        /// <summary>
        /// Each triangle corner's input vertex.
        /// </summary>
        readonly int[] _tv;

        /// <summary>
        /// With the texture guard: each triangle corner's vertex now (moved with its corner, <see cref="MoveCorner"/>); null without it.
        /// </summary>
        readonly int[]? _cv;

        /// <summary>
        /// Whether a triangle survives (degenerate ones on welded points never do).
        /// </summary>
        readonly bool[] _alive;

        /// <summary>
        /// Each point's position.
        /// </summary>
        readonly Vector3[] _position;

        /// <summary>
        /// The triangles at each point (dead ones are pruned lazily).
        /// </summary>
        readonly List<int>[] _incident;

        /// <summary>
        /// The surviving triangle count.
        /// </summary>
        int _live;

        /// <summary>
        /// Topology on welded points.
        /// </summary>
        public Collapses(Vertex[] vertices, uint[] indices, float uvPerWorld, float minBoundaryCos = -1f)
        {
            _vertices = vertices;
            _triCount = indices.Length / 3;
            _groupOf = ArrayPool<int>.Shared.Rent(vertices.Length);
            _groupVertices = s_groupVertices ??= [];
            _groupVertices.Clear();
            var points = s_points ??= [];
            points.Clear();
            for (int v = 0; v < vertices.Length; v++)
            {
                if (!points.TryGetValue(vertices[v].Position, out int g))
                {
                    points[vertices[v].Position] = g = _groupVertices.Count;
                    _groupVertices.Add(RentList());
                }

                _groupOf[v] = g;
                _groupVertices[g].Add(v);
            }
            points.Clear();

            _groups = _groupVertices.Count;
            _tg = ArrayPool<int>.Shared.Rent(_triCount * 3);
            _tv = ArrayPool<int>.Shared.Rent(_triCount * 3);
            _alive = ArrayPool<bool>.Shared.Rent(_triCount);
            Array.Clear(_alive, 0, _triCount);
            _position = ArrayPool<Vector3>.Shared.Rent(_groups);
            for (int g = 0; g < _groups; g++) _position[g] = vertices[_groupVertices[g][0]].Position;
            _incident = ArrayPool<List<int>>.Shared.Rent(_groups);
            for (int g = 0; g < _groups; g++) _incident[g] = RentList();
            AddTriangles(indices);
            if (uvPerWorld > 0)
            {
                _cv = ArrayPool<int>.Shared.Rent(_triCount * 3);
                _tv.AsSpan(0, _triCount * 3).CopyTo(_cv);
            }
            _q = ArrayPool<Quadric>.Shared.Rent(_groups);
            Array.Clear(_q, 0, _groups);
            _version = ArrayPool<int>.Shared.Rent(_groups);
            Array.Clear(_version, 0, _groups);
            _valid = ArrayPool<bool>.Shared.Rent(_groups);
            Array.Fill(_valid, true, 0, _groups);
            _edgeUse = s_edgeUse ??= [];
            _edgeUse.Clear();
            _edgeUse.EnsureCapacity(_triCount * 3 / 2);
            _queue = s_queue ??= new();
            _queue.Clear();
            _normalWeight = uvPerWorld > 0 ? 1f : 0.05f;
            _minBoundaryCos = minBoundaryCos;
        }

        /// <summary>
        /// Returns all rented arrays and thread-local lists.
        /// </summary>
        public void Dispose()
        {
            for (int g = 0; g < _groups; g++)
            {
                ReturnList(_groupVertices[g]);
                if (_incident[g] is { Count: > 0 } || _valid[g]) ReturnList(_incident[g]);
                _incident[g] = null!;
            }
            _groupVertices.Clear();
            _edgeUse.Clear();
            _queue.Clear();

            ArrayPool<int>.Shared.Return(_groupOf);
            ArrayPool<int>.Shared.Return(_tg);
            ArrayPool<int>.Shared.Return(_tv);
            if (_cv is not null) ArrayPool<int>.Shared.Return(_cv);
            ArrayPool<bool>.Shared.Return(_alive);
            ArrayPool<Vector3>.Shared.Return(_position);
            ArrayPool<List<int>>.Shared.Return(_incident);
            ArrayPool<Quadric>.Shared.Return(_q);
            ArrayPool<int>.Shared.Return(_version);
            ArrayPool<bool>.Shared.Return(_valid);
        }

        /// <summary>
        /// The triangles' corners on their points; a triangle with two corners on one point is dead from the start.
        /// </summary>
        void AddTriangles(uint[] indices)
        {
            for (int t = 0; t < _triCount; t++)
            {
                for (int k = 0; k < 3; k++)
                {
                    int v = (int)indices[t * 3 + k];
                    _tv[t * 3 + k] = v;
                    _tg[t * 3 + k] = _groupOf[v];
                }

                if (_tg[t * 3] == _tg[t * 3 + 1] || _tg[t * 3 + 1] == _tg[t * 3 + 2] || _tg[t * 3] == _tg[t * 3 + 2]) continue;
                _alive[t] = true;
                _live++;
                for (int k = 0; k < 3; k++) _incident[_tg[t * 3 + k]].Add(t);
            }
        }

        #endregion

        #region Quadrics

        /// <summary>
        /// Each point's error quadric.
        /// </summary>
        readonly Quadric[] _q;

        /// <summary>
        /// How many surviving triangles use each edge (point pair, lower first).
        /// </summary>
        readonly Dictionary<(int, int), int> _edgeUse;

        /// <summary>
        /// Quadrics: the planes of the triangles at each point, and heavy planes along open edges (silhouettes and cut-outs).
        /// </summary>
        public void AddPlanes()
        {
            for (int t = 0; t < _triCount; t++)
            {
                if (!_alive[t]) continue;
                var (a, b, c) = (_position[_tg[t * 3]], _position[_tg[t * 3 + 1]], _position[_tg[t * 3 + 2]]);
                var n = Vector3.Cross(b - a, c - a);
                float area2 = n.Length();
                if (area2 < 1e-12f) continue;
                n /= area2;
                var plane = Quadric.Plane(n, -Vector3.Dot(n, a), area2 * 0.5f);
                for (int k = 0; k < 3; k++) _q[_tg[t * 3 + k]].Add(plane);
                for (int k = 0; k < 3; k++)
                {
                    int x = _tg[t * 3 + k], y = _tg[t * 3 + (k + 1) % 3];
                    var key = x < y ? (x, y) : (y, x);
                    _edgeUse[key] = _edgeUse.GetValueOrDefault(key) + 1;
                }
            }
        }

        /// <summary>
        /// The heavy planes along the open edges (used by one triangle), standing on the edge across the triangle's plane.
        /// </summary>
        public void AddOpenEdges()
        {
            for (int t = 0; t < _triCount; t++)
            {
                if (!_alive[t]) continue;
                var (a, b, c) = (_position[_tg[t * 3]], _position[_tg[t * 3 + 1]], _position[_tg[t * 3 + 2]]);
                var cross = Vector3.Cross(b - a, c - a);
                if (cross.LengthSquared() < 1e-18f) continue;
                var n = Vector3.Normalize(cross);
                for (int k = 0; k < 3; k++)
                {
                    int x = _tg[t * 3 + k], y = _tg[t * 3 + (k + 1) % 3];
                    if (_edgeUse[x < y ? (x, y) : (y, x)] != 1) continue;
                    var e = _position[y] - _position[x];
                    var side = Vector3.Cross(e, n);
                    if (side.LengthSquared() < 1e-18f) continue;
                    side = Vector3.Normalize(side);
                    var plane = Quadric.Plane(side, -Vector3.Dot(side, _position[x]), 20 * e.LengthSquared());
                    _q[x].Add(plane);
                    _q[y].Add(plane);
                }
            }
        }

        #endregion

        #region Queue

        /// <summary>
        /// Each point's change count: a queued collapse made before the last change is stale.
        /// </summary>
        readonly int[] _version;

        /// <summary>
        /// Whether a point still exists (not collapsed into another).
        /// </summary>
        readonly bool[] _valid;

        /// <summary>
        /// The candidate collapses by cost.
        /// </summary>
        readonly PriorityQueue<(int From, int To, int VersionFrom, int VersionTo), double> _queue;

        /// <summary>
        /// The scratch set of a point's neighbours.
        /// </summary>
        readonly HashSet<int> _neighbours = [];

        /// <summary>
        /// Queues every edge once (from its lower point).
        /// </summary>
        public void QueueEdges()
        {
            for (int g = 0; g < _groups; g++)
            {
                _neighbours.Clear();
                foreach (int t in _incident[g])
                {
                    for (int k = 0; k < 3; k++)
                        if (_tg[t * 3 + k] > g) _neighbours.Add(_tg[t * 3 + k]);
                }

                foreach (int n in _neighbours) Push(g, n);
            }
        }

        /// <summary>
        /// The error of moving point <paramref name="from"/> onto <paramref name="to"/>.
        /// </summary>
        double Cost(int from, int to)
        {
            var sum = _q[from];
            sum.Add(_q[to]);
            double cost = sum.Evaluate(_position[to]);

            // A collapse across different skinning weights stretches the surface once posed: charged like a displacement of that size.
            float stretch = SkinDifference(_vertices[_groupVertices[from][0]], _vertices[_groupVertices[to][0]]);
            return cost + stretch * (_position[from] - _position[to]).LengthSquared() * 0.5;
        }

        /// <summary>
        /// Queues the cheaper direction of the edge <paramref name="a"/>-<paramref name="b"/>.
        /// </summary>
        void Push(int a, int b)
        {
            double forward = Cost(a, b), backward = Cost(b, a);
            if (forward <= backward) _queue.Enqueue((a, b, _version[a], _version[b]), forward);
            else _queue.Enqueue((b, a, _version[b], _version[a]), backward);
        }

        #endregion

        #region Collapse

        /// <summary>
        /// The point being collapsed (<see cref="CanCollapse"/>, <see cref="Collapse"/>): its corners are the ones the texture guard moves.
        /// </summary>
        int _moving = -1;

        /// <summary>
        /// With the texture guard (buildings: front and back of a sheet sit on one point with the same UV and opposite normals) the normal
        /// counts as much as the UV.
        /// </summary>
        readonly float _normalWeight;

        /// <summary>
        /// When above -1, an open border point only collapses onto one of two nearly collinear open edges with at least this direction cosine.
        /// </summary>
        readonly float _minBoundaryCos;

        /// <summary>
        /// Scratch sets for <see cref="EdgeTopologyHolds"/>: third points of live triangles sharing the collapsed edge, and all non-edge
        /// neighbours of the collapsed point.
        /// </summary>
        readonly HashSet<int> _edgeOpposite = [], _fromRing = [];

        /// <summary>
        /// Scratch neighbour incident counts for <see cref="BoundaryHolds"/> (one live triangle means an open border edge).
        /// </summary>
        readonly Dictionary<int, int> _neighborUse = [];

        /// <summary>
        /// Collapses the cheapest edges, taking a snapshot into <paramref name="result"/> each time the triangle count reaches the next
        /// fraction's target; the lists left when the queue runs dry repeat the last.
        /// </summary>
        public void Reduce(uint[][] result, float[] fractions, int floor)
        {
            int next = 0;
            int TargetFor(int i) => Math.Max(floor, (int)(_triCount * fractions[i]));
            while (next < fractions.Length)
            {
                while (next < fractions.Length && _live <= TargetFor(next)) result[next++] = Snapshot();
                if (next >= fractions.Length || _queue.Count == 0) break;
                var (from, to, vf, vt) = _queue.Dequeue();
                if (!_valid[from] || !_valid[to] || _version[from] != vf || _version[to] != vt) continue;
                if (!CanCollapse(from, to)) continue;
                Collapse(from, to);
            }

            while (next < fractions.Length) result[next++] = Snapshot();
        }

        /// <summary>
        /// Moves every triangle of <paramref name="from"/> to <paramref name="to"/> (the ones holding both disappear) and queues the merged
        /// point's edges again.
        /// </summary>
        void Collapse(int from, int to)
        {
            foreach (int t in _incident[from])
            {
                if (!_alive[t]) continue;
                if (ContainsTriangleVertex(t, to))
                {
                    _alive[t] = false;
                    _live--;
                    continue;
                }

                for (int k = 0; k < 3; k++)
                {
                    if (_tg[t * 3 + k] != from) continue;
                    if (_cv is not null)
                    {
                        _moving = from;
                        _cv[t * 3 + k] = MoveCorner(t, k, to).Vertex;
                    }
                    _tg[t * 3 + k] = to;
                }
                _incident[to].Add(t);
            }

            ReturnList(_incident[from]);
            _incident[from] = null!;
            _valid[from] = false;

            _q[to].Add(_q[from]);
            _version[to]++;
            _incident[to].RemoveAll(t => !_alive[t]);
            _neighbours.Clear();
            foreach (int t in _incident[to])
            {
                for (int k = 0; k < 3; k++)
                    if (_tg[t * 3 + k] != to) _neighbours.Add(_tg[t * 3 + k]);
            }

            foreach (int n in _neighbours) Push(to, n);
        }

        /// <summary>
        /// A collapse is refused when it would break manifold topology, pull a pinned open corner, move a UV seam off-island, or flip or crush
        /// a surviving triangle.
        /// </summary>
        bool CanCollapse(int from, int to)
        {
            if (!EdgeTopologyHolds(from, to)) return false;

            _moving = from;
            foreach (int t in _incident[from])
            {
                if (!_alive[t] || ContainsTriangleVertex(t, to)) continue;
                if (_cv is not null && !UvHolds(t, to)) return false;
                if (!TriangleHolds(t, from, to)) return false;
            }

            return true;
        }

        /// <summary>
        /// Link condition and boundary turn check: every shared neighbour of <paramref name="from"/> and <paramref name="to"/> must belong to a
        /// live triangle on edge (<paramref name="from"/>, <paramref name="to"/>), so collapsing cannot pinch non-manifold fins or overlap
        /// coplanar triangles.
        /// </summary>
        bool EdgeTopologyHolds(int from, int to)
        {
            _edgeOpposite.Clear();
            _fromRing.Clear();
            _neighborUse.Clear();

            foreach (int t in _incident[from])
            {
                if (!_alive[t]) continue;
                bool hasTo = ContainsTriangleVertex(t, to);
                for (int k = 0; k < 3; k++)
                {
                    int v = _tg[t * 3 + k];
                    if (v == from) continue;
                    _neighborUse[v] = _neighborUse.GetValueOrDefault(v) + 1;
                    if (hasTo)
                    {
                        if (v != to) _edgeOpposite.Add(v);
                    }
                    else _fromRing.Add(v);
                }
            }

            if (_edgeOpposite.Count == 0) return false;
            if (_minBoundaryCos > -1f && !BoundaryHolds(from, to)) return false;

            foreach (int t in _incident[to])
            {
                if (!_alive[t] || ContainsTriangleVertex(t, from)) continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = _tg[t * 3 + k];
                    if (v != to && _fromRing.Contains(v) && !_edgeOpposite.Contains(v)) return false;
                }
            }

            return true;
        }

        /// <summary>
        /// True when <paramref name="from"/> has no open border edges (used by one live triangle) or only sits between two nearly collinear open
        /// edges and collapses onto one of them, keeping wall borders and corners intact.
        /// </summary>
        bool BoundaryHolds(int from, int to)
        {
            int openCount = 0, openA = -1, openB = -1;
            foreach (var (v, use) in _neighborUse)
            {
                if (use != 1) continue;
                openCount++;
                if (openCount == 1) openA = v;
                else if (openCount == 2) openB = v;
                else return false;
            }

            if (openCount == 0) return true;
            if (openCount != 2 || (to != openA && to != openB)) return false;

            var d1 = _position[from] - _position[openA];
            var d2 = _position[openB] - _position[from];
            if (d1.LengthSquared() < 1e-14f || d2.LengthSquared() < 1e-14f) return false;

            return Vector3.Dot(Vector3.Normalize(d1), Vector3.Normalize(d2)) >= _minBoundaryCos;
        }

        /// <summary>
        /// True when moving <paramref name="from"/> onto <paramref name="to"/> neither crushes triangle <paramref name="t"/> to zero area nor
        /// turns its normal past 75 degrees.
        /// </summary>
        bool TriangleHolds(int t, int from, int to)
        {
            Vector3 p0 = _position[_tg[t * 3]], p1 = _position[_tg[t * 3 + 1]], p2 = _position[_tg[t * 3 + 2]];
            Vector3 m0 = _tg[t * 3] == from ? _position[to] : p0;
            Vector3 m1 = _tg[t * 3 + 1] == from ? _position[to] : p1;
            Vector3 m2 = _tg[t * 3 + 2] == from ? _position[to] : p2;
            var before = Vector3.Cross(p1 - p0, p2 - p0);
            var after = Vector3.Cross(m1 - m0, m2 - m0);
            if (before.LengthSquared() < 1e-14f) return true;
            if (after.LengthSquared() < 1e-14f) return false;
            return Vector3.Dot(Vector3.Normalize(before), Vector3.Normalize(after)) >= 0.25f;
        }

        /// <summary>
        /// True when live or candidate triangle <paramref name="t"/> holds point group <paramref name="vertex"/>.
        /// </summary>
        bool ContainsTriangleVertex(int t, int vertex) =>
            _tg[t * 3] == vertex || _tg[t * 3 + 1] == vertex || _tg[t * 3 + 2] == vertex;

        /// <summary>
        /// The texture guard: a corner moved onto point <paramref name="to"/> takes the vertex there whose texture coordinate best matches what the
        /// triangle's own mapping (extended over its plane) gives at that position, and the collapse is refused when even that one is further off
        /// than <see cref="UvTolerance"/>.
        /// </summary>
        (int Vertex, float Error) MoveCorner(int t, int k, int to)
        {
            var own = _vertices[_cv![t * 3 + k]];
            var expected = ExpectedUv(t, to, own.Uv);

            int best = _groupVertices[to][0];
            float bestKey = float.MaxValue, bestError = float.MaxValue;
            foreach (int c in _groupVertices[to])
            {
                float error = Vector2.Distance(_vertices[c].Uv, expected);
                float key = (error > UvTolerance ? 1000f + error : 0f) + Vector3.DistanceSquared(_vertices[c].Normal, own.Normal);
                if (key >= bestKey) continue;
                (bestKey, best, bestError) = (key, c, error);
            }

            return (best, bestError);
        }

        /// <summary>
        /// The texture coordinate triangle <paramref name="t"/>'s mapping, extended over its plane, gives at point <paramref name="to"/>'s position
        /// (<paramref name="fallback"/> for a degenerate triangle).
        /// </summary>
        Vector2 ExpectedUv(int t, int to, Vector2 fallback)
        {
            var p0 = _position[_tg[t * 3]];
            var e1 = _position[_tg[t * 3 + 1]] - p0;
            var e2 = _position[_tg[t * 3 + 2]] - p0;
            var q = _position[to] - p0;
            float d00 = Vector3.Dot(e1, e1), d01 = Vector3.Dot(e1, e2), d11 = Vector3.Dot(e2, e2);
            float den = d00 * d11 - d01 * d01;
            if (den <= 1e-20f * Math.Max(1f, d00 * d11)) return fallback;

            float d20 = Vector3.Dot(q, e1), d21 = Vector3.Dot(q, e2);
            float s = (d11 * d20 - d01 * d21) / den, u = (d00 * d21 - d01 * d20) / den;

            var uv0 = _vertices[_cv![t * 3]].Uv;
            return uv0 + s * (_vertices[_cv[t * 3 + 1]].Uv - uv0) + u * (_vertices[_cv[t * 3 + 2]].Uv - uv0);
        }

        /// <summary>
        /// Whether every corner of triangle <paramref name="t"/> on the moving point finds a vertex on <paramref name="to"/> within the tolerance.
        /// </summary>
        bool UvHolds(int t, int to)
        {
            for (int k = 0; k < 3; k++)
            {
                if (_tg[t * 3 + k] != to && _alive[t] && IsFrom(t, k) && MoveCorner(t, k, to).Error > UvTolerance) return false;
            }

            return true;
        }

        /// <summary>
        /// Whether corner <paramref name="k"/> of triangle <paramref name="t"/> is on the moving point.
        /// </summary>
        bool IsFrom(int t, int k) => _tg[t * 3 + k] == _moving;

        #endregion

        #region Snapshot

        /// <summary>
        /// The surviving triangles as an index list, each corner on the vertex of its point nearest its own (per vertex and point, once).
        /// </summary>
        uint[] Snapshot()
        {
            var arr = new uint[_live * 3];
            int count = 0;
            var pick = s_pick ??= [];
            pick.Clear();
            for (int t = 0; t < _triCount; t++)
            {
                if (!_alive[t]) continue;
                int c0 = 0, c1 = 0, c2 = 0;
                for (int k = 0; k < 3; k++)
                {
                    int g = _tg[t * 3 + k], v = _cv is null ? _tv[t * 3 + k] : _cv[t * 3 + k];
                    if (_cv is null && _groupOf[v] != g)
                    {
                        if (!pick.TryGetValue((v, g), out int chosen))
                            pick[(v, g)] = chosen = Nearest(_vertices[v], _groupVertices[g]);
                        v = chosen;
                    }

                    if (k == 0) c0 = v;
                    else if (k == 1) c1 = v;
                    else c2 = v;
                }

                if (c0 == c1 || c1 == c2 || c0 == c2) continue;
                arr[count++] = (uint)c0;
                arr[count++] = (uint)c1;
                arr[count++] = (uint)c2;
            }

            return count == arr.Length ? arr : arr[..count];
        }

        /// <summary>
        /// The candidate vertex nearest <paramref name="like"/> in UV and (weighted) normal.
        /// </summary>
        int Nearest(in Vertex like, List<int> candidates)
        {
            int best = candidates[0];
            float bestScore = float.MaxValue;
            foreach (int c in candidates)
            {
                float score = Vector2.DistanceSquared(_vertices[c].Uv, like.Uv)
                    + _normalWeight * Vector3.DistanceSquared(_vertices[c].Normal, like.Normal);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }

            return best;
        }

        #endregion
    }

    /// <summary>
    /// Texture-coordinate units per world unit over a triangle list: the square root of the summed texture-space area over the summed surface area; 0
    /// for a list without either.
    /// </summary>
    public static float UvPerWorld(Vertex[] vertices, uint[] indices)
    {
        double uv = 0, world = 0;
        for (int t = 0; t + 2 < indices.Length; t += 3)
        {
            ref readonly var a = ref vertices[indices[t]];
            ref readonly var b = ref vertices[indices[t + 1]];
            ref readonly var c = ref vertices[indices[t + 2]];
            world += Vector3.Cross(b.Position - a.Position, c.Position - a.Position).Length() * 0.5;
            var u = b.Uv - a.Uv;
            var v = c.Uv - a.Uv;
            uv += Math.Abs(u.X * v.Y - u.Y * v.X) * 0.5;
        }
        return world > 1e-12 && uv > 0 ? (float)Math.Sqrt(uv / world) : 0;
    }

    /// <summary>
    /// How different two vertices' skinning is, 0 (same bones and weights) to 2.
    /// </summary>
    static float SkinDifference(in Vertex a, in Vertex b)
    {
        float diff = 0;
        for (int i = 0; i < 4; i++)
        {
            uint bone = (a.Bones >> (8 * i)) & 0xff;
            float wa = Weight(a.Weights, i), wb = 0;
            for (int j = 0; j < 4; j++) if (((b.Bones >> (8 * j)) & 0xff) == bone) wb += Weight(b.Weights, j);
            diff += MathF.Abs(wa - wb);
        }
        return diff;
    }

    /// <summary>
    /// Component <paramref name="i"/> (0 to 3) of a vertex's bone weights.
    /// </summary>
    static float Weight(Vector4 w, int i) => i switch { 0 => w.X, 1 => w.Y, 2 => w.Z, _ => w.W };

    /// <summary>
    /// The symmetric 4x4 error matrix of a set of weighted planes.
    /// </summary>
    struct Quadric
    {
        /// <summary>
        /// The matrix's ten distinct entries, row by row of its upper triangle: <c>_a</c> to <c>_d</c> the first row (xx, xy, xz, x·offset), then yy,
        /// yz, y·offset, zz, z·offset and offset·offset.
        /// </summary>
        double _a, _b, _c, _d, _e, _f, _g, _h, _i, _j;

        /// <summary>
        /// The quadric of the plane n·p + <paramref name="offset"/> = 0, scaled by <paramref name="weight"/>.
        /// </summary>
        public static Quadric Plane(Vector3 n, float offset, float weight)
        {
            double x = n.X, y = n.Y, z = n.Z, o = offset, w = weight;
            return new Quadric { _a = w * x * x, _b = w * x * y, _c = w * x * z, _d = w * x * o, _e = w * y * y, _f = w * y * z, _g = w * y * o,
                _h = w * z * z, _i = w * z * o, _j = w * o * o };
        }

        /// <summary>
        /// Adds another quadric's entries (the sum is the error of both sets of planes).
        /// </summary>
        public void Add(in Quadric o)
        {
            _a += o._a;
            _b += o._b;
            _c += o._c;
            _d += o._d;
            _e += o._e;
            _f += o._f;
            _g += o._g;
            _h += o._h;
            _i += o._i;
            _j += o._j;
        }

        /// <summary>
        /// The weighted sum of the squared distances from <paramref name="p"/> to the planes.
        /// </summary>
        public readonly double Evaluate(Vector3 p)
        {
            double x = p.X, y = p.Y, z = p.Z;
            return _a * x * x + 2 * _b * x * y + 2 * _c * x * z + 2 * _d * x + _e * y * y + 2 * _f * y * z + 2 * _g * y + _h * z * z + 2 * _i * z + _j;
        }
    }
}