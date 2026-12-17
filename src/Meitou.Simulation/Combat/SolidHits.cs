using System.Numerics;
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
    /// The fraction of <paramref name="seg"/> from <paramref name="from"/> where it first meets a building's collision, -1 for none;
    /// <paramref name="ready"/> false while some of it is still being read.
    /// </summary>
    public static float BuildingHit(IRagdollEnvironment buildings, Vector3 from, Vector3 seg, out bool ready, bool includeFeatures = true)
    {
        ready = true;
        return Buildings(buildings, from, seg, 1, false, ref ready, features: includeFeatures);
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
    /// <paramref name="foliage"/> a foliage object's) before <paramref name="limit"/>, -1 for none; <paramref name="ready"/> turns false when a piece
    /// of it asked for collision still being read. <paramref name="roofs"/> tests the passable parts alone.
    /// </summary>
    static float Buildings(IRagdollEnvironment env, Vector3 from, Vector3 seg, float limit, bool roofs, ref bool ready, bool features,
        bool foliage = false)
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
            ready &= env.VisitBuildings(lo, hi, roofs, ref scan);
            if (!roofs && features) ready &= env.VisitFeatures(lo, hi, ref scan);
            if (!roofs && foliage) ready &= env.VisitFoliage(lo, hi, ref scan);

            if (scan.Best <= t1) return scan.Best;
        }

        return -1;
    }

    /// <summary>
    /// One piece's test (<see cref="Buildings"/>): the nearest crossing of the whole segment within the piece's span of it, over the runs of
    /// triangles the environment hands it in order (read where they are kept, not copied).
    /// </summary>
    struct PieceScan(Vector3 from, Vector3 seg, float t0, float t1) : ITriangleVisitor
    {
        /// <summary>
        /// The nearest crossing found within the piece (a fraction of the segment); infinity for none yet.
        /// </summary>
        public float Best = float.PositiveInfinity;

        /// <summary>
        /// Tests a run's triangles against the segment, keeping the nearest crossing within the piece.
        /// </summary>
        public void Visit(ReadOnlySpan<Vector3> run)
        {
            for (int i = 0; i + 2 < run.Length; i += 3)
                if (Crosses(from, seg, run[i], run[i + 1], run[i + 2], out float t) && t >= t0 && t <= t1 && t < Best) Best = t;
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
        if (MathF.Abs(det) < 1e-9f) return false;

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
}
