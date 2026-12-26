using System.Numerics;
using DotRecast.Recast;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Removes the walkable spans of a tile's compact heightfield that lie inside solids, inside map feature meshes or under the terrain
/// (docs/game/pathfinding.md, "Solids", "Map features").
/// </summary>
internal static class NavSolidCarving
{
    /// <summary>
    /// How far below an upward face of a solid a span's floor has to be to count as inside (engine choice: one height cell). Recast rounds a span's
    /// top up to the highest point of its surface over the cell, so a span on the solid's own top is on or above that face and stays.
    /// </summary>
    internal const float SolidTopInset = 1;

    /// <summary>
    /// The height over a span's floor its enclosure rays run at (engine choice: just over the ground, under a gravel pile's skirt).
    /// </summary>
    const float EncloseRayHeight = 1;

    /// <summary>
    /// How many of the <see cref="EncloseDirections"/> must hit the mesh for a span to be walled in (engine choice).
    /// </summary>
    const int EncloseHits = 4;

    /// <summary>
    /// The eight horizontal directions of the enclosure rays.
    /// </summary>
    static readonly Vector3[] EncloseDirections =
        [.. Enumerable.Range(0, 8).Select(k => new Vector3(StrictMathF.Cos(k * MathF.PI / 4), 0, StrictMathF.Sin(k * MathF.PI / 4)))];

    /// <summary>
    /// A mesh crossing of a cell's middle line: its height, whether that triangle faces up, how far over it the floor of a span standing on it can lie
    /// (<see cref="StandOver"/>), and the cell's next crossing (-1: none) in <see cref="CellCrossings.All"/>.
    /// </summary>
    record struct Crossing(float Y, bool Up, float Over, int Next);

    /// <summary>
    /// The crossings of a box of cells, each cell's in the order they were added. One per building thread, reused by every solid: a list a cell was a
    /// large share of what a server allocated while it built zones.
    /// </summary>
    sealed class CellCrossings
    {
        /// <summary>
        /// Every cell's crossings.
        /// </summary>
        public readonly List<Crossing> All = [];

        /// <summary>
        /// Each cell's first and last crossing in <see cref="All"/> (-1: none).
        /// </summary>
        (int First, int Last)[] _ends = [];

        /// <summary>
        /// Forgets the crossings and makes room for <paramref name="cells"/> cells.
        /// </summary>
        public void Reset(int cells)
        {
            All.Clear();
            if (_ends.Length < cells) _ends = new (int, int)[cells];
            Array.Fill(_ends, (-1, -1), 0, cells);
        }

        /// <summary>
        /// The first crossing of <paramref name="cell"/> in <see cref="All"/>, -1 when it has none.
        /// </summary>
        public int First(int cell) => _ends[cell].First;

        /// <summary>
        /// Adds a crossing after the others of <paramref name="cell"/>.
        /// </summary>
        public void Add(int cell, float y, bool up, float over)
        {
            ref var ends = ref _ends[cell];
            int at = All.Count;
            All.Add(new Crossing(y, up, over, -1));

            if (ends.First < 0) ends.First = at;
            else All[ends.Last] = All[ends.Last] with { Next = at };

            ends.Last = at;
        }
    }

    /// <summary>
    /// The building thread's crossings (<see cref="Crossings"/>).
    /// </summary>
    [ThreadStatic]
    static CellCrossings? s_crossings;

    /// <summary>
    /// Removes the walkable spans whose floor, at the middle of their cell, lies inside the solid (docs/game/pathfinding.md, "Solids").
    /// </summary>
    internal static void RemoveInside(NavSolid solid, RcCompactHeightfield chf)
    {
        float cs = chf.cs, ch = chf.ch;
        int x0 = Math.Max(0, (int)MathF.Floor((solid.Min.X - chf.bmin.X) / cs));
        int x1 = Math.Min(chf.width - 1, (int)MathF.Floor((solid.Max.X - chf.bmin.X) / cs));
        int z0 = Math.Max(0, (int)MathF.Floor((solid.Min.Y - chf.bmin.Z) / cs));
        int z1 = Math.Min(chf.height - 1, (int)MathF.Floor((solid.Max.Y - chf.bmin.Z) / cs));
        for (int z = z0; z <= z1; z++)
        {
            for (int x = x0; x <= x1; x++)
            {
                var cell = chf.cells[x + z * chf.width];
                for (int i = cell.index, end = cell.index + cell.count; i < end; i++)
                {
                    if (chf.areas[i] == NavArea.Null) continue;

                    var p = new Vector3(chf.bmin.X + (x + 0.5f) * cs, chf.bmin.Y + chf.spans[i].y * ch, chf.bmin.Z + (z + 0.5f) * cs);
                    bool inside = true;
                    foreach (var plane in solid.Planes)
                    {
                        if (plane.X * p.X + plane.Y * p.Y + plane.Z * p.Z + plane.W >= (plane.Y > 0 ? -SolidTopInset : 0))
                        {
                            inside = false;
                            break;
                        }
                    }

                    if (inside) chf.areas[i] = NavArea.Null;
                }
            }
        }
    }

    /// <summary>
    /// Removes spans inside a triangle mesh (<see cref="NavMeshSolid"/>). The span must stand off the mesh's own upward faces and see the back of
    /// the nearest triangle more than <see cref="SolidTopInset"/> above the floor at the cell centre (<see cref="SeesBack"/>). Walkable meshes
    /// must also wall the span in (<see cref="Enclosed"/>, docs/game/pathfinding.md, "Map features").
    /// </summary>
    internal static void RemoveInside(NavMeshSolid solid, RcCompactHeightfield chf)
    {
        float cs = chf.cs;
        int x0 = Math.Max(0, (int)MathF.Floor((solid.Min.X - chf.bmin.X) / cs));
        int x1 = Math.Min(chf.width - 1, (int)MathF.Floor((solid.Max.X - chf.bmin.X) / cs));
        int z0 = Math.Max(0, (int)MathF.Floor((solid.Min.Y - chf.bmin.Z) / cs));
        int z1 = Math.Min(chf.height - 1, (int)MathF.Floor((solid.Max.Y - chf.bmin.Z) / cs));
        if (x0 > x1 || z0 > z1) return;

        var hits = Crossings(solid, chf, x0, x1, z0, z1);
        RemoveCovered(solid, chf, hits, x0, x1, z0, z1);
    }

    /// <summary>
    /// The mesh's crossings of each cell's middle line in the box; the thread's own, valid until its next call.
    /// </summary>
    static CellCrossings Crossings(NavMeshSolid solid, RcCompactHeightfield chf, int x0, int x1, int z0, int z1)
    {
        float cs = chf.cs;
        float walkableCos = StrictMathF.Cos(solid.WalkableSlope * MathF.PI / 180);
        int w = x1 - x0 + 1;
        var hits = s_crossings ??= new CellCrossings();
        hits.Reset(w * (z1 - z0 + 1));
        var t = solid.Triangles;
        for (int i = 0; i < t.Length; i += 3)
        {
            Vector3 a = t[i], b = t[i + 1], c = t[i + 2];
            float area = (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
            if (MathF.Abs(area) < 1e-6f) continue;

            // Counter-clockwise seen from above (+Y) is a face whose normal points up.
            bool up = area < 0;
            float over = up ? StandOver(a, b, c, walkableCos, chf) : -1;
            int cx0 = Math.Max(x0, (int)MathF.Ceiling((MathF.Min(a.X, MathF.Min(b.X, c.X)) - chf.bmin.X) / cs - 0.5f));
            int cx1 = Math.Min(x1, (int)MathF.Floor((MathF.Max(a.X, MathF.Max(b.X, c.X)) - chf.bmin.X) / cs - 0.5f));
            int cz0 = Math.Max(z0, (int)MathF.Ceiling((MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) - chf.bmin.Z) / cs - 0.5f));
            int cz1 = Math.Min(z1, (int)MathF.Floor((MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) - chf.bmin.Z) / cs - 0.5f));
            for (int z = cz0; z <= cz1; z++)
            {
                for (int x = cx0; x <= cx1; x++)
                {
                    float px = chf.bmin.X + (x + 0.5f) * cs, pz = chf.bmin.Z + (z + 0.5f) * cs;
                    if (!NavGeometry.Barycentric(px, pz, a, b, c, out float u, out float v, out float wt) || u < 0 || v < 0 || wt < 0)
                        continue;

                    hits.Add((z - z0) * w + x - x0, u * a.Y + v * b.Y + wt * c.Y, up, over);
                }
            }
        }

        return hits;
    }

    /// <summary>
    /// How far over an upward face, at a cell's middle, the floor of a span standing on it can lie: Recast rounds a span's top up to the highest point
    /// of its surface over the cell, half a cell's diagonal up the face's slope, plus one height cell. -1 for a face too steep to stand on.
    /// </summary>
    static float StandOver(Vector3 a, Vector3 b, Vector3 c, float walkableCos, RcCompactHeightfield chf)
    {
        var n = Vector3.Cross(b - a, c - a);
        float rise = MathF.Abs(n.Y);
        float run = MathF.Sqrt(n.X * n.X + n.Z * n.Z);
        if (rise < walkableCos * n.Length()) return -1;

        return chf.cs * MathF.Sqrt(0.5f) * run / rise + chf.ch;
    }

    /// <summary>
    /// Removes the walkable spans of the box that see the mesh's back (<see cref="SeesBack"/>) and that it walls in.
    /// </summary>
    static void RemoveCovered(NavMeshSolid solid, RcCompactHeightfield chf, CellCrossings hits, int x0, int x1, int z0, int z1)
    {
        float cs = chf.cs, ch = chf.ch;
        int w = x1 - x0 + 1;
        for (int z = z0; z <= z1; z++)
        {
            for (int x = x0; x <= x1; x++)
            {
                int first = hits.First((z - z0) * w + x - x0);
                if (first < 0) continue;

                var cell = chf.cells[x + z * chf.width];
                for (int i = cell.index, end = cell.index + cell.count; i < end; i++)
                {
                    if (chf.areas[i] == NavArea.Null) continue;

                    float floor = chf.bmin.Y + chf.spans[i].y * ch;
                    if (!SeesBack(hits.All, first, floor)) continue;

                    // Obstacle meshes (zero slope) are admitted only when closed, so seeing the back already proves enclosure. Walkable
                    // meshes can be open: under a single-sided top (a trestle bridge's deck) the ground stays unless the mesh walls it in.
                    var rayFrom = new Vector3(chf.bmin.X + (x + 0.5f) * cs, floor + EncloseRayHeight, chf.bmin.Z + (z + 0.5f) * cs);
                    if (solid.WalkableSlope == 0 || Enclosed(solid.AtHeight(rayFrom.Y), rayFrom)) chf.areas[i] = NavArea.Null;
                }
            }
        }
    }

    /// <summary>
    /// Whether a span with this floor sees the mesh's back: its nearest crossing (its cell's start at <paramref name="first"/>) more than <see cref="SolidTopInset"/> over the floor faces up. A span
    /// standing on an upward face of the mesh itself (a walkable one crossing from its <see cref="StandOver"/> under the floor to
    /// <see cref="SolidTopInset"/> over it) is on the mesh, not in it, whatever lies above: a closed mesh is open air over each of its upward faces,
    /// and a stair ramp's lower landings and flights lie under its upper ones (#2362).
    /// </summary>
    static bool SeesBack(List<Crossing> crossings, int first, float floor)
    {
        float nearest = float.MaxValue;
        bool up = false;
        for (int at = first; at >= 0; at = crossings[at].Next)
        {
            var (y, faceUp, over, _) = crossings[at];
            if (over >= 0 && y >= floor - over && y <= floor + SolidTopInset) return false;

            if (y > floor + SolidTopInset && y < nearest)
            {
                nearest = y;
                up = faceUp;
            }
        }

        return up;
    }

    /// <summary>
    /// Whether a point is walled in by a triangle mesh: at least <see cref="EncloseHits"/> of eight horizontal rays from it hit one of its triangles.
    /// </summary>
    static bool Enclosed(Vector3[] t, Vector3 at)
    {
        int hits = 0;
        for (int d = 0; d < EncloseDirections.Length; d++)
        {
            if (RayHitsMesh(t, at, EncloseDirections[d])) hits++;

            if (hits >= EncloseHits) return true;

            if (hits + EncloseDirections.Length - 1 - d < EncloseHits) return false;
        }

        return false;
    }

    /// <summary>
    /// Whether the ray from <paramref name="from"/> along <paramref name="dir"/> crosses one of the mesh's triangles.
    /// </summary>
    static bool RayHitsMesh(Vector3[] t, Vector3 from, Vector3 dir)
    {
        for (int i = 0; i < t.Length; i += 3)
        {
            if (RayHits(from, dir, t[i], t[i + 1], t[i + 2])) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the ray from <paramref name="o"/> along <paramref name="d"/> crosses the triangle (a, b, c), Moller-Trumbore.
    /// </summary>
    static bool RayHits(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-6f) return false;

        float inv = 1 / det;
        Vector3 s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return false;

        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        return v >= 0 && u + v <= 1 && Vector3.Dot(e2, q) * inv > 0;
    }

    /// <summary>
    /// Removes the walkable spans more than <paramref name="depth"/> (the agent's height) under the terrain at the middle of their cell: the top of a
    /// building part buried in the ground, which has headroom under the terrain's surface (Observed: zone 24.27 by Bad Teeth's gate, a face at 120
    /// under ground at 159; docs/game/pathfinding.md, "Solids"). Only columns with more than one span can hold one; the exterior mesh only.
    /// </summary>
    internal static void RemoveUnderground(HeightWindow terrain, float depth, RcCompactHeightfield chf)
    {
        for (int z = 0; z < chf.height; z++)
        {
            for (int x = 0; x < chf.width; x++)
            {
                var cell = chf.cells[x + z * chf.width];
                if (cell.count < 2) continue;

                float ground = float.NaN;
                for (int i = cell.index, end = cell.index + cell.count; i < end; i++)
                {
                    if (chf.areas[i] == NavArea.Null) continue;

                    if (float.IsNaN(ground) && !terrain.TryHeightAt(chf.bmin.X + (x + 0.5f) * chf.cs, chf.bmin.Z + (z + 0.5f) * chf.cs, out ground))
                        break;

                    if (chf.bmin.Y + chf.spans[i].y * chf.ch < ground - depth) chf.areas[i] = NavArea.Null;
                }
            }
        }
    }
}
