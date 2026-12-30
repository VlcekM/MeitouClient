using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Ragdolls;

namespace Meitou.Simulation.Combat;

/// <summary>
/// Where a bolt or a line of fire meets the world's solid parts: the terrain (the walkability's <see cref="IWalkability.TerrainHeight"/>, not its
/// walkable surfaces, which put a roof over whoever stands under one) and the buildings' collision (the ragdolls'
/// <see cref="IRagdollEnvironment.Buildings"/>) with the map features', and with <c>foliage</c> the foliage's own collision too (the original's bolt
/// flight mask holds it, docs/game/combat.md "Shot origin and flight collision"). Safe to call from the partitioned phases. A building whose
/// collision is still being read is not there yet (it is gathered on a worker, about 0.1-0.2 s a zone; a zone loads only once its own buildings'
/// collision is read): the hit says so (its <c>ready</c>), and the yes-or-no tests (sight, line of fire) take such a segment for blocked; a flying
/// bolt passes it, as the original's flight ray meets only what its physics scene holds.
/// </summary>
static class SolidHits
{
    /// <summary>
    /// Length of the pieces a segment is cut into for the buildings' 32-unit collision cells (units).
    /// </summary>
    const float Chunk = 32;
    /// <summary>
    /// Below this determinant (absolute) a segment runs parallel to a triangle's plane and crosses nothing (<see cref="Crosses"/>).
    /// </summary>
    const float MinDeterminant = 1e-9f;

    /// <summary>
    /// The fraction of <paramref name="seg"/> from <paramref name="from"/> where it first meets the terrain, a building or a map feature (with
    /// <paramref name="foliage"/>, foliage too), -1 when it meets none.
    /// </summary>
    public static float Hit(IWalkability walk, IRagdollEnvironment? buildings, Vector3 from, Vector3 seg, float terrainStep,
        out bool building, bool roofs = false, bool foliage = false) =>
        Hit(walk, buildings, from, seg, terrainStep, out building, out _, roofs, foliage);

    /// <summary>
    /// <see cref="Hit(IWalkability, IRagdollEnvironment?, Vector3, Vector3, float, out bool, bool, bool)"/>, and whether all the buildings' collision
    /// before the hit (the whole segment for none) was known (<paramref name="ready"/> false: some of it is still being read, and a nearer hit may
    /// be missing).
    /// </summary>
    public static float Hit(IWalkability walk, IRagdollEnvironment? buildings, Vector3 from, Vector3 seg, float terrainStep,
        out bool building, out bool ready, bool roofs = false, bool foliage = false)
    {
        float ground = Terrain(walk, buildings, from, seg, terrainStep);
        ready = true;
        float limit = ground < 0 ? 1 : ground;
        float wall = buildings is null ? -1 : Buildings(buildings, from, seg, limit, roofs, ref ready, features: true, foliage: foliage);
        building = wall >= 0;

        return building ? wall : ground;
    }

    /// <summary>
    /// The fraction of <paramref name="seg"/> from <paramref name="from"/> where it goes under the terrain, whatever buildings stand there (sampled
    /// every <paramref name="step"/> units), -1 when it stays above it.
    /// </summary>
    public static float GroundHit(IWalkability walk, Vector3 from, Vector3 seg, float step) => Terrain(walk, null, from, seg, step);

    /// <summary>
    /// The fraction of <paramref name="seg"/> from <paramref name="from"/> where it first meets a building's collision (and with
    /// <paramref name="includeFeatures"/> map features and group-14 walkable foliage), -1 for none; <paramref name="ready"/> false while some of it
    /// is still being read.
    /// </summary>
    public static float BuildingHit(IRagdollEnvironment buildings, Vector3 from, Vector3 seg, out bool ready, bool includeFeatures = true)
    {
        ready = true;
        return Buildings(buildings, from, seg, 1, false, ref ready, features: includeFeatures, walkableFoliage: includeFeatures);
    }

    /// <summary>
    /// Whether a line straight up from <paramref name="from"/> over <paramref name="height"/> units meets a shelter's roof
    /// (<see cref="IRagdollEnvironment.Roofs"/>); <paramref name="ready"/> false while collision near it is still being read. One look at the cell
    /// column over the point.
    /// </summary>
    public static bool RoofOver(IRagdollEnvironment buildings, Vector3 from, float height, out bool ready)
    {
        var seg = new Vector3(0, height, 0);
        var scan = new PieceScan(from, seg, 0, 1);
        RagdollGeometry.RayCells cells = default;
        try
        {
            ready = Visit(buildings, from - Vector3.One, from + seg + Vector3.One, roofs: true, features: false, foliage: false, walkableFoliage: false,
                ref scan, ref cells);
        }
        finally
        {
            cells.Dispose();
        }

        return scan.Best <= 1;
    }

    /// <summary>
    /// The fraction of the segment where it goes under the terrain outside any cut-away building interior, -1 when it stays above or inside cut
    /// rooms (sampled every <paramref name="step"/> units).
    /// </summary>
    static float Terrain(IWalkability walk, IRagdollEnvironment? buildings, Vector3 from, Vector3 seg, float step)
    {
        float length = seg.Length();
        int n = Math.Max(1, (int)MathF.Ceiling(length / step));
        float before = from.Y - walk.TerrainHeight(from.X, from.Z);
        bool wasCut = before < 0 && buildings?.IsInsideCutInterior(from) == true;
        if (before < 0 && !wasCut) return 0;

        for (int k = 1; k <= n; k++)
        {
            var p = from + seg * (k / (float)n);
            float above = p.Y - walk.TerrainHeight(p.X, p.Z);
            if (above < 0)
            {
                if (buildings?.IsInsideCutInterior(p) == true)
                {
                    before = above;
                    wasCut = true;
                    continue;
                }

                return wasCut || before <= 0 ? (k - 1) / (float)n : (k - 1 + before / (before - above)) / n;
            }

            before = above;
            wasCut = false;
        }

        return -1;
    }

    /// <summary>
    /// The fraction of the segment where it first crosses a building's collision triangle (with <paramref name="features"/> a map feature's, with
    /// <paramref name="foliage"/> any foliage object's, or with <paramref name="walkableFoliage"/> a group-14 foliage object's) before
    /// <paramref name="limit"/>, -1 for none; <paramref name="ready"/> turns false when a piece of it asked for collision still being read.
    /// <paramref name="roofs"/> tests the passable parts alone.
    /// </summary>
    static float Buildings(IRagdollEnvironment env, Vector3 from, Vector3 seg, float limit, bool roofs, ref bool ready, bool features,
        bool foliage = false, bool walkableFoliage = false)
    {
        RagdollGeometry.RayCells cells = default;
        try
        {
            return ScanPieces(env, from, seg, limit, roofs, ref ready, features, foliage, walkableFoliage, ref cells);
        }
        finally
        {
            cells.Dispose();
        }
    }

    /// <summary>
    /// Visits the ray in order, sharing each zone's reader across its pieces until a hit ends the scan.
    /// </summary>
    static float ScanPieces(IRagdollEnvironment env, Vector3 from, Vector3 seg, float limit, bool roofs, ref bool ready, bool features,
        bool foliage, bool walkableFoliage, ref RagdollGeometry.RayCells cells)
    {
        int pieces = Math.Max(1, (int)MathF.Ceiling(seg.Length() * limit / Chunk));
        for (int k = 0; k < pieces; k++)
        {
            float t0 = limit * k / pieces;
            float t1 = limit * (k + 1) / pieces;
            Vector3 a = from + seg * t0, b = from + seg * t1;
            var lo = Vector3.Min(a, b) - Vector3.One;
            var hi = Vector3.Max(a, b) + Vector3.One;
            var scan = new PieceScan(from, seg, t0, t1);
            ready &= Visit(env, lo, hi, roofs, !roofs && features, !roofs && foliage, !roofs && walkableFoliage, ref scan, ref cells);

            if (scan.Best <= t1) return scan.Best;
        }

        return -1;
    }

    /// <summary>
    /// Hands the scan the piece's triangles: the buildings' (<paramref name="roofs"/>: the roofs alone), then with <paramref name="features"/> the
    /// map features', with <paramref name="foliage"/> all foliage's, or with <paramref name="walkableFoliage"/> the group-14 foliage's.
    /// <see cref="RagdollGeometry"/> hands its cells' columns, tested several triangles a step; any other environment hands points.
    /// </summary>
    static bool Visit(IRagdollEnvironment env, Vector3 lo, Vector3 hi, bool roofs, bool features, bool foliage, bool walkableFoliage,
        ref PieceScan scan, ref RagdollGeometry.RayCells cells)
    {
        if (env is RagdollGeometry geometry)
            return cells.VisitColumns(geometry, lo, hi, roofs, features, foliage, walkableFoliage, ref scan);

        // The kinds and their order of RayCells.VisitColumns, asked through the environment's interface.
        bool ready = env.VisitBuildings(lo, hi, roofs, ref scan);
        if (features) ready &= env.VisitFeatures(lo, hi, ref scan);
        if (foliage) ready &= env.VisitFoliage(lo, hi, ref scan);
        else if (walkableFoliage) ready &= env.VisitWalkableFoliage(lo, hi, ref scan);

        return ready;
    }

    /// <summary>
    /// One piece's test (<see cref="Buildings"/>): the nearest crossing of the whole segment within the piece's span of it, over the runs of
    /// triangles the environment hands it in order; of two at the same fraction the first handed.
    /// </summary>
    struct PieceScan(Vector3 from, Vector3 seg, float t0, float t1) : ITriangleVisitor, ITriangleColumnsVisitor
    {
        /// <summary>
        /// The nearest crossing found within the piece (a fraction of the segment); infinity for none yet.
        /// </summary>
        public float Best = float.PositiveInfinity;

        /// <summary>
        /// Tests a run's triangles (three points each) against the segment, keeping the nearest crossing within the piece.
        /// </summary>
        public void Visit(ReadOnlySpan<Vector3> run)
        {
            for (int i = 0; i + 2 < run.Length; i += 3)
                if (Crosses(from, seg, run[i], run[i + 1], run[i + 2], out float t)) Take(t);
        }

        /// <summary>
        /// Tests a run of columns against the segment, whole vectors of triangles a step (<see cref="CrossingLanes"/>) and the rest one at a time,
        /// keeping the nearest crossing within the piece; the same crossings in the same order as one at a time.
        /// </summary>
        public void Visit(in TriangleColumns run)
        {
            int i = Vector.IsHardwareAccelerated ? VisitVectors(run) : 0;
            for (; i < run.Count; i++) TakeOne(run, i);
        }

        /// <summary>
        /// Tests the run's whole vectors of triangles, taking each lane's crossing in lane order; returns the first triangle left over.
        /// </summary>
        int VisitVectors(in TriangleColumns run)
        {
            int width = Vector<float>.Count;
            int i = 0;
            for (; i + width <= run.Count; i += width)
            {
                var hits = CrossingLanes(run, i, from, seg, out var t);
                if (Vector.EqualsAll(hits, Vector<int>.Zero)) continue;

                for (int lane = 0; lane < width; lane++)
                {
                    if (hits[lane] == 0) continue;

                    // A crossing at 0 is taken from the one-at-a-time test: Vector3.Dot may sum a zero product with another sign of zero.
                    if (t[lane] == 0)
                        TakeOne(run, i + lane);
                    else
                        Take(t[lane]);
                }
            }

            return i;
        }

        /// <summary>
        /// Tests triangle <paramref name="i"/> of the run alone (<see cref="Crosses"/>).
        /// </summary>
        void TakeOne(in TriangleColumns run, int i)
        {
            if (Crosses(from, seg, run.A(i), run.B(i), run.C(i), out float t)) Take(t);
        }

        /// <summary>
        /// Keeps a crossing at <paramref name="t"/> when it lies within the piece and before the nearest so far.
        /// </summary>
        void Take(float t)
        {
            if (t >= t0 && t <= t1 && t < Best) Best = t;
        }
    }

    /// <summary>
    /// The fraction of <paramref name="seg"/> from <paramref name="from"/> where it first crosses one of <paramref name="triangles"/> (three points
    /// each, world space), -1 when it crosses none.
    /// </summary>
    public static float FirstCrossing(ReadOnlySpan<Vector3> triangles, Vector3 from, Vector3 seg)
    {
        float best = -1;
        for (int i = 0; i + 2 < triangles.Length; i += 3)
            if (Crosses(from, seg, triangles[i], triangles[i + 1], triangles[i + 2], out float t) && (best < 0 || t < best)) best = t;

        return best;
    }

    /// <summary>
    /// Whether the segment crosses the triangle (either side), at fraction <paramref name="t"/> of it (Möller–Trumbore).
    /// </summary>
    static bool Crosses(Vector3 from, Vector3 seg, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0;
        var e1 = b - a;
        var e2 = c - a;
        var p = Vector3.Cross(seg, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < MinDeterminant) return false;

        float inv = 1 / det;
        var s = from - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return false;

        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(seg, q) * inv;
        if (v < 0 || u + v > 1) return false;

        t = Vector3.Dot(e2, q) * inv;
        return t is >= 0 and <= 1;
    }

    /// <summary>
    /// <see cref="Crosses"/> on <see cref="Vector{T}.Count"/> triangles of the run from entry <paramref name="i"/> at once: each lane through the
    /// same float operations in the same order (a cross product's two products and their difference, a dot product's three products summed from
    /// X, no fused multiply-add), its rejections as lane masks. The lanes <see cref="Crosses"/> accepts, and their fractions in
    /// <paramref name="t"/>; a fraction may differ only in a zero's sign.
    /// </summary>
    static Vector<int> CrossingLanes(in TriangleColumns run, int i, Vector3 from, Vector3 seg, out Vector<float> t)
    {
        var ax = Vector.LoadUnsafe(ref MemoryMarshal.GetReference(run.Ax), (nuint)i);
        var ay = Vector.LoadUnsafe(ref MemoryMarshal.GetReference(run.Ay), (nuint)i);
        var az = Vector.LoadUnsafe(ref MemoryMarshal.GetReference(run.Az), (nuint)i);
        var e1x = Vector.LoadUnsafe(ref MemoryMarshal.GetReference(run.Bx), (nuint)i) - ax;
        var e1y = Vector.LoadUnsafe(ref MemoryMarshal.GetReference(run.By), (nuint)i) - ay;
        var e1z = Vector.LoadUnsafe(ref MemoryMarshal.GetReference(run.Bz), (nuint)i) - az;
        var e2x = Vector.LoadUnsafe(ref MemoryMarshal.GetReference(run.Cx), (nuint)i) - ax;
        var e2y = Vector.LoadUnsafe(ref MemoryMarshal.GetReference(run.Cy), (nuint)i) - ay;
        var e2z = Vector.LoadUnsafe(ref MemoryMarshal.GetReference(run.Cz), (nuint)i) - az;

        var dx = new Vector<float>(seg.X);
        var dy = new Vector<float>(seg.Y);
        var dz = new Vector<float>(seg.Z);
        var px = dy * e2z - dz * e2y;
        var py = dz * e2x - dx * e2z;
        var pz = dx * e2y - dy * e2x;
        var det = Dot(e1x, e1y, e1z, px, py, pz);
        var inv = Vector<float>.One / det;

        var sx = new Vector<float>(from.X) - ax;
        var sy = new Vector<float>(from.Y) - ay;
        var sz = new Vector<float>(from.Z) - az;
        var u = Dot(sx, sy, sz, px, py, pz) * inv;
        var qx = sy * e1z - sz * e1y;
        var qy = sz * e1x - sx * e1z;
        var qz = sx * e1y - sy * e1x;
        var v = Dot(dx, dy, dz, qx, qy, qz) * inv;
        t = Dot(e2x, e2y, e2z, qx, qy, qz) * inv;

        return Accepted(det, u, v, t);
    }

    /// <summary>
    /// The lanes <see cref="Crosses"/>' tests let through: not parallel, inside the triangle, within the segment (each rejection as written there,
    /// so a NaN rejects as it does there).
    /// </summary>
    static Vector<int> Accepted(Vector<float> det, Vector<float> u, Vector<float> v, Vector<float> t)
    {
        var one = Vector<float>.One;
        var zero = Vector<float>.Zero;
        var rejected = Vector.LessThan(Vector.Abs(det), new Vector<float>(MinDeterminant))
            | Vector.LessThan(u, zero)
            | Vector.GreaterThan(u, one)
            | Vector.LessThan(v, zero)
            | Vector.GreaterThan(u + v, one);
        var within = Vector.GreaterThanOrEqual(t, zero) & Vector.LessThanOrEqual(t, one);

        return Vector.AndNot(within, rejected);
    }

    /// <summary>
    /// The lanes' dot products summed as <see cref="Vector3.Dot"/> sums them: X's product plus Y's, then Z's.
    /// </summary>
    static Vector<float> Dot(Vector<float> ax, Vector<float> ay, Vector<float> az, Vector<float> bx, Vector<float> by, Vector<float> bz) =>
        ax * bx + ay * by + az * bz;
}
