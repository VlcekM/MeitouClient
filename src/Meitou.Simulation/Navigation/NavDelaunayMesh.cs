using DotRecast.Core;
using DotRecast.Recast;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Builds a tile's polygon mesh from its contours with constrained Delaunay edge flipping before convex polygon merging. Recast's
/// <see cref="RcMeshs.BuildPolyMesh"/> ear-clips each contour by shortest 2D diagonal, which fans collinear vertices along a tile edge to a nearby
/// notch a few cells in, creating long near-vertical sliver triangles on curved ground (docs/game/pathfinding.md, "Tile seams"). Flipping internal
/// diagonals within each region to satisfy the 2D Delaunay in-circle condition turns those slivers into well-shaped triangles spanning the region
/// before merging them back into convex polygons.
/// </summary>
internal static class NavDelaunayMesh
{
    /// <summary>
    /// Empty slot / open edge marker in <see cref="RcPolyMesh.polys"/>.
    /// </summary>
    const int NullIndex = RcRecast.RC_MESH_NULL_IDX;

    /// <summary>
    /// Builds a polygon mesh of at most <paramref name="maxVertsPerPoly"/> vertices per polygon from <paramref name="contours"/>: Recast
    /// triangulates and welds vertices (<c>nvp = 3</c>), internal diagonals within each region are flipped to constrained Delaunay, and adjacent
    /// same-region triangles are greedily merged into convex polygons.
    /// </summary>
    internal static RcPolyMesh Build(RcContext ctx, RcContourSet contours, int maxVertsPerPoly)
    {
        var tris = RcMeshs.BuildPolyMesh(ctx, contours, 3);
        if (tris.npolys == 0) return tris;

        FlipDelaunay(tris);
        return MergePolygons(tris, maxVertsPerPoly);
    }

    #region Delaunay flipping

    /// <summary>
    /// Lawson edge-flipping on the triangle mesh <paramref name="m"/> (with <c>nvp == 3</c>): flips any shared internal diagonal within one region
    /// and area whose opposite corner lies strictly inside the other triangle's circumcircle (exact integer arithmetic in cell coordinates).
    /// </summary>
    static void FlipDelaunay(RcPolyMesh m)
    {
        int n = m.npolys;
        var verts = m.verts;
        var polys = m.polys;
        var regs = m.regs;
        var areas = m.areas;

        var queue = new Queue<int>(n);
        var inQueue = new bool[n];
        for (int p = 0; p < n; p++)
        {
            queue.Enqueue(p);
            inQueue[p] = true;
        }

        // Guard against any degenerate non-planar self-overlap in malformed input: Lawson flipping on a planar triangulation terminates well below
        // O(n²), typically in < 2 flips per triangle.
        int maxFlips = Math.Max(n * 8, 64);
        int flips = 0;
        while (queue.Count > 0 && flips < maxFlips)
        {
            int p = queue.Dequeue();
            inQueue[p] = false;
            for (int e = 0; e < 3; e++)
            {
                int q = polys[p * 6 + 3 + e];
                if (q >= n || regs[p] != regs[q] || areas[p] != areas[q]) continue;

                if (!TryFlip(verts, polys, p, e, q)) continue;

                flips++;
                Enqueue(p, queue, inQueue);
                Enqueue(q, queue, inQueue);
                for (int k = 0; k < 3; k++)
                {
                    int np = polys[p * 6 + 3 + k];
                    if (np < n) Enqueue(np, queue, inQueue);
                    int nq = polys[q * 6 + 3 + k];
                    if (nq < n) Enqueue(nq, queue, inQueue);
                }
                break;
            }
        }
    }

    /// <summary>
    /// Flips the shared diagonal <paramref name="e"/> between triangles <paramref name="p"/> and <paramref name="q"/> when the quad is strictly
    /// convex in plan and violates the Delaunay in-circle test; updates both triangles and their four exterior neighbours.
    /// </summary>
    static bool TryFlip(int[] verts, int[] polys, int p, int e, int q)
    {
        int pe = p * 6, qe = q * 6;
        int e1 = (e + 1) % 3, e2 = (e + 2) % 3;
        int u = polys[pe + e], v = polys[pe + e1], a = polys[pe + e2];

        // Locate the reversed edge (v -> u) on q.
        int f = -1;
        for (int k = 0; k < 3; k++)
            if (polys[qe + k] == v && polys[qe + (k + 1) % 3] == u) { f = k; break; }
        if (f < 0) return false;

        int f1 = (f + 1) % 3, f2 = (f + 2) % 3;
        int b = polys[qe + f2];
        if (a == b || a == u || a == v || b == u || b == v) return false;

        // Both original triangles and both flipped triangles must have strictly positive area in Recast's winding (Turn < 0).
        // Quad boundary in Recast winding is u -> b -> v -> a -> u, so the flipped triangles are (a, u, b) and (b, v, a).
        if (Turn(verts, u, v, a) >= 0 || Turn(verts, v, u, b) >= 0) return false;
        if (Turn(verts, a, u, b) >= 0 || Turn(verts, b, v, a) >= 0) return false;
        if (InCircleDet(verts, u, v, a, b) >= 0) return false;

        // Neighbours across the four outer edges of the quad:
        // p had: e=(u->v, q), e1=(v->a, nVA), e2=(a->u, nAU)
        // q had: f=(v->u, p), f1=(u->b, nUB), f2=(b->v, nBV)
        int nVA = polys[pe + 3 + e1], nAU = polys[pe + 3 + e2];
        int nUB = polys[qe + 3 + f1], nBV = polys[qe + 3 + f2];
        if (nVA == q || nAU == q || nUB == p || nBV == p) return false;

        polys[pe] = a;
        polys[pe + 1] = u;
        polys[pe + 2] = b;
        polys[pe + 3] = nAU;
        polys[pe + 4] = nUB;
        polys[pe + 5] = q;

        polys[qe] = b;
        polys[qe + 1] = v;
        polys[qe + 2] = a;
        polys[qe + 3] = nBV;
        polys[qe + 4] = nVA;
        polys[qe + 5] = p;

        ReplaceNeighbour(polys, nUB, q, p, b, u);
        ReplaceNeighbour(polys, nVA, p, q, a, v);
        return true;
    }

    /// <summary>
    /// Replaces neighbour reference <paramref name="from"/> with <paramref name="to"/> on the edge (<paramref name="ea"/> → <paramref name="eb"/>)
    /// of triangle <paramref name="tri"/> (if valid).
    /// </summary>
    static void ReplaceNeighbour(int[] polys, int tri, int from, int to, int ea, int eb)
    {
        if (tri >= 0x8000) return;

        int o = tri * 6;
        for (int k = 0; k < 3; k++)
            if (polys[o + k] == ea && polys[o + (k + 1) % 3] == eb && polys[o + 3 + k] == from)
            {
                polys[o + 3 + k] = to;
                return;
            }
    }

    /// <summary>
    /// Enqueues triangle <paramref name="tri"/> for re-checking if not already queued.
    /// </summary>
    static void Enqueue(int tri, Queue<int> queue, bool[] inQueue)
    {
        if (inQueue[tri]) return;

        inQueue[tri] = true;
        queue.Enqueue(tri);
    }

    #endregion

    #region Convex merge

    /// <summary>
    /// Greedily merges adjacent same-region, same-area convex polygons of <paramref name="tris"/> up to <paramref name="nvp"/> vertices (longest
    /// shared edge first, as Recast's <c>BuildPolyMesh</c>), then rebuilds polygon adjacency.
    /// </summary>
    static RcPolyMesh MergePolygons(RcPolyMesh tris, int nvp)
    {
        int n = tris.npolys;
        var verts = tris.verts;
        // A triangle occupies six entries (three vertices then three neighbours). Adjacency is rebuilt below, so its
        // slots can hold extra vertices. Retain the general path for wider or narrower output polygons.
        bool rentedVerts = nvp != 6;
        var polyVerts = rentedVerts ? NavTilePool.Ints.Rent(n * nvp) : tris.polys;
        var polyCounts = NavTilePool.Ints.Rent(n);
        try
        {
            for (int p = 0; p < n; p++)
            {
                if (rentedVerts) tris.polys.AsSpan(p * 6, 3).CopyTo(polyVerts.AsSpan(p * nvp));
                polyVerts.AsSpan(p * nvp + 3, nvp - 3).Fill(NullIndex);
                polyCounts[p] = 3;
            }

            // Group polygon indices by (region, area) so each merge pass only tests polygons within one region (as Recast does per contour).
            var byRegion = new Dictionary<(int Reg, int Area), List<int>>();
            for (int p = 0; p < n; p++)
            {
                var key = (tris.regs[p], tris.areas[p]);
                if (!byRegion.TryGetValue(key, out var list)) byRegion[key] = list = [];
                list.Add(p);
            }

            var merged = new int[nvp];
            foreach (var group in byRegion.Values)
                MergeGroup(group, verts, polyVerts, polyCounts, nvp, merged);

            return PackMesh(tris, polyVerts, polyCounts, n, nvp);
        }
        finally
        {
            if (rentedVerts) NavTilePool.Ints.Return(polyVerts);
            NavTilePool.Ints.Return(polyCounts);
        }
    }

    /// <summary>
    /// Repeatedly merges the convex pair in <paramref name="group"/> with the longest shared edge until no more pairs can merge within
    /// <paramref name="nvp"/> vertices.
    /// </summary>
    static void MergeGroup(List<int> group, int[] verts, int[] polyVerts, int[] polyCounts, int nvp, int[] merged)
    {
        while (group.Count > 1)
        {
            int bestLen = -1, bestI = -1, bestJ = -1, bestEa = -1, bestEb = -1;
            for (int i = 0; i < group.Count - 1; i++)
            {
                int pa = group[i], na = polyCounts[pa];
                for (int j = i + 1; j < group.Count; j++)
                {
                    int pb = group[j], nb = polyCounts[pb];
                    if (na + nb - 2 > nvp) continue;

                    int len = MergeScore(verts, polyVerts, pa * nvp, na, pb * nvp, nb, out int ea, out int eb);
                    if (len <= bestLen) continue;

                    bestLen = len;
                    bestI = i;
                    bestJ = j;
                    bestEa = ea;
                    bestEb = eb;
                }
            }

            if (bestLen < 0) break;

            int a = group[bestI], b = group[bestJ];
            int naBest = polyCounts[a], nbBest = polyCounts[b];
            int count = 0;
            for (int k = 0; k < naBest - 1; k++)
                merged[count++] = polyVerts[a * nvp + (bestEa + 1 + k) % naBest];
            for (int k = 0; k < nbBest - 1; k++)
                merged[count++] = polyVerts[b * nvp + (bestEb + 1 + k) % nbBest];

            for (int k = 0; k < count; k++) polyVerts[a * nvp + k] = merged[k];
            for (int k = count; k < nvp; k++) polyVerts[a * nvp + k] = NullIndex;
            polyCounts[a] = count;
            polyCounts[b] = 0;
            group.RemoveAt(bestJ);
        }
    }

    /// <summary>
    /// Squared length in cells of the shared edge if polygons <paramref name="oa"/> and <paramref name="ob"/> merge into a strictly convex polygon,
    /// else -1.
    /// </summary>
    static int MergeScore(int[] verts, int[] polyVerts, int oa, int na, int ob, int nb, out int ea, out int eb)
    {
        ea = eb = -1;
        for (int i = 0; i < na; i++)
        {
            int va0 = polyVerts[oa + i];
            int va1 = polyVerts[oa + (i + 1 == na ? 0 : i + 1)];
            for (int j = 0; j < nb; j++)
            {
                int vb0 = polyVerts[ob + j];
                int vb1 = polyVerts[ob + (j + 1 == nb ? 0 : j + 1)];
                if (va0 != vb1 || va1 != vb0) continue;

                ea = i;
                eb = j;
                break;
            }

            if (ea >= 0) break;
        }

        if (ea < 0) return -1;

        // Both corners where the two polygons meet must remain strictly convex (Turn < 0).
        int aPrev = polyVerts[oa + (ea + na - 1) % na];
        int aCurr = polyVerts[oa + ea];
        int bNext = polyVerts[ob + (eb + 2) % nb];
        if (Turn(verts, aPrev, aCurr, bNext) >= 0) return -1;

        int bPrev = polyVerts[ob + (eb + nb - 1) % nb];
        int bCurr = polyVerts[ob + eb];
        int aNext = polyVerts[oa + (ea + 2) % na];
        if (Turn(verts, bPrev, bCurr, aNext) >= 0) return -1;

        int dx = verts[aCurr * 3] - verts[bCurr * 3];
        int dz = verts[aCurr * 3 + 2] - verts[bCurr * 3 + 2];
        return dx * dx + dz * dz;
    }

    /// <summary>
    /// Packs the surviving merged polygons into a fresh <see cref="RcPolyMesh"/> with full half-edge adjacency.
    /// </summary>
    static RcPolyMesh PackMesh(RcPolyMesh source, int[] polyVerts, int[] polyCounts, int polyCount, int nvp)
    {
        int outCount = 0;
        for (int p = 0; p < polyCount; p++)
            if (polyCounts[p] > 0) outCount++;

        var polys = new int[outCount * nvp * 2];
        var regs = new int[outCount];
        var areas = new int[outCount];
        var flags = new int[outCount];
        Array.Fill(polys, NullIndex);

        var edges = new Dictionary<(int A, int B), (int Poly, int Edge)>(outCount * 4);
        int idx = 0;
        for (int p = 0; p < polyCount; p++)
        {
            int count = polyCounts[p];
            if (count == 0) continue;

            int dst = idx * nvp * 2;
            for (int k = 0; k < count; k++)
                polys[dst + k] = polyVerts[p * nvp + k];

            for (int k = 0; k < count; k++)
            {
                int va = polys[dst + k];
                int vb = polys[dst + (k + 1 == count ? 0 : k + 1)];
                if (edges.Remove((vb, va), out var other))
                {
                    polys[dst + nvp + k] = other.Poly;
                    polys[other.Poly * nvp * 2 + nvp + other.Edge] = idx;
                }
                else
                {
                    edges.TryAdd((va, vb), (idx, k));
                }
            }

            regs[idx] = source.regs[p];
            areas[idx] = source.areas[p];
            flags[idx] = source.flags[p];
            idx++;
        }

        return new RcPolyMesh
        {
            verts = source.verts,
            polys = polys,
            regs = regs,
            flags = flags,
            areas = areas,
            nverts = source.nverts,
            npolys = outCount,
            nvp = nvp,
            maxpolys = outCount,
            bmin = source.bmin,
            bmax = source.bmax,
            cs = source.cs,
            ch = source.ch,
            borderSize = source.borderSize,
            maxEdgeError = source.maxEdgeError,
        };
    }

    #endregion

    #region Geometry

    /// <summary>
    /// Signed 2D turn of (<paramref name="a"/>, <paramref name="b"/>, <paramref name="c"/>) in cell X/Z; negative is convex in Recast's winding.
    /// </summary>
    static long Turn(int[] verts, int a, int b, int c)
    {
        int ao = a * 3, bo = b * 3, co = c * 3;
        return (long)(verts[bo] - verts[ao]) * (verts[co + 2] - verts[bo + 2])
            - (long)(verts[bo + 2] - verts[ao + 2]) * (verts[co] - verts[bo]);
    }

    /// <summary>
    /// Exact integer 2D in-circle determinant for triangle (<paramref name="a"/>, <paramref name="b"/>, <paramref name="c"/>) with Recast winding
    /// (<see cref="Turn"/> &lt; 0) and test point <paramref name="d"/>; negative when <paramref name="d"/> lies strictly inside the circumcircle.
    /// Exact in a <c>long</c> while the points span under about 29,000 cells (a tile spans a few hundred).
    /// </summary>
    static long InCircleDet(int[] verts, int a, int b, int c, int d)
    {
        int ao = a * 3, bo = b * 3, co = c * 3, dO = d * 3;
        long dx = verts[dO], dz = verts[dO + 2];
        long ax = verts[ao] - dx, az = verts[ao + 2] - dz, a2 = ax * ax + az * az;
        long bx = verts[bo] - dx, bz = verts[bo + 2] - dz, b2 = bx * bx + bz * bz;
        long cx = verts[co] - dx, cz = verts[co + 2] - dz, c2 = cx * cx + cz * cz;
        return a2 * (bx * cz - bz * cx) + b2 * (cx * az - cz * ax) + c2 * (ax * bz - az * bx);
    }

    #endregion
}
