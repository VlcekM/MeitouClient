using System.Numerics;
using System.Runtime.InteropServices;

namespace Meitou.Data.Ogre;

/// <summary>
/// Result of procedural hair fitting (<see cref="HairDeformer.Deform"/>): how many vertices moved and optional per-block interior shadowing factors
/// (<c>1.0</c> untouched exterior hair, down to <see cref="HairDeformer.MinInteriorAo"/> for vertices tucked deep beneath a hat or hood).
/// </summary>
/// <param name="MovedVertices">Total vertices moved across all geometry blocks.</param>
/// <param name="AoByBlock">Per-vertex AO array keyed by each deformed <see cref="OgreVertexData"/> block; null when nothing moved.</param>
public readonly record struct HairDeformResult(int MovedVertices, IReadOnlyDictionary<OgreVertexData, float[]>? AoByBlock);

/// <summary>
/// SIMD-accelerated <see cref="Vector3"/> procedural hair shrink-wrap deformer: projects intersecting hair vertices inside a cached
/// <see cref="HeadgearSdf"/>, clamps against the wearer's morphed head skin (<see cref="HeadSurface"/>) or inner skull ellipsoid
/// (<see cref="HeadBounds"/>), lifts hair-card triangles bowing across curved foreheads, smoothly blends compressed normals, and computes interior AO
/// while leaving exterior hair (ponytails, braids, bangs) and all UVs/skin weights intact.
/// </summary>
public static class HairDeformer
{
    #region Constants

    /// <summary>
    /// Lowest interior shadowing multiplier applied to hair vertices compressed deep inside hats or hoods.
    /// </summary>
    public const float MinInteriorAo = 0.62f;

    /// <summary>
    /// Default upper bound on inward displacement for a crown, hat or hood, in model units (40 cm, enough for tall mohawks and large pigtails).
    /// </summary>
    public const float DefaultMaxPush = 4.00f;

    /// <summary>
    /// Tighter upper bound on inward displacement for a <see cref="HeadgearKind.FaceAccessory"/> (4.5 cm).
    /// </summary>
    public const float AccessoryMaxPush = 0.45f;

    /// <summary>
    /// Minimum outward clearance kept between compressed hair vertices and the morphed head skin surface, in model units (5 mm).
    /// </summary>
    const float SkinClearance = 0.05f;

    /// <summary>
    /// Minimum outward clearance kept for deformed hair-card edge midpoints and centroids over curved forehead skin, in model units (2.5 mm).
    /// </summary>
    const float MidpointClearance = 0.025f;

    /// <summary>
    /// Minimum inward clearance enforced against the exact headgear triangle shell along rays from <see cref="HeadBounds.SkullCenter"/> (4 mm).
    /// </summary>
    const float ExactShellClearance = 0.04f;

    /// <summary>
    /// Minimum inward clearance enforced for hair-card edge midpoints and centroids bridging across a curved headgear rim or plate (2.5 mm).
    /// </summary>
    const float RimMidpointClearance = 0.025f;

    /// <summary>
    /// Maximum inward tuck depth beneath occluded skin permitted only where a <see cref="HeadgearKind.CrownOrHood"/> shell physically covers the
    /// vertex (-8 mm).
    /// </summary>
    const float SnugShellTuckDepth = -0.08f;

    /// <summary>
    /// Minimum normalized skull-ellipsoid radius allowed when tucking hair under an ultra-snug cap when no <see cref="HeadSurface"/> is available.
    /// </summary>
    const float SnugCrownMinRadius = 0.85f;

    #endregion

    #region Entry points

    /// <summary>
    /// Deforms <paramref name="hair"/>'s vertex buffers in place against <paramref name="sdf"/> and <paramref name="head"/>, preserving UVs and
    /// bone weights. Returns the moved-vertex count and per-block interior AO arrays for upload into vertex colour W.
    /// </summary>
    public static HairDeformResult Deform(OgreMesh hair, HeadgearSdf sdf, HeadBounds head, float? maxPush = null, int maxIterations = 8,
        int smoothRings = 1) =>
        Deform(hair, sdf, head, headSurface: null, maxPush, maxIterations, smoothRings);

    /// <summary>
    /// Deforms <paramref name="hair"/>'s vertex buffers in place against <paramref name="sdf"/>, clamping compressed vertices against
    /// <paramref name="headSurface"/> (falling back to <paramref name="head"/>'s ellipsoid when null) and lifting triangles that bow into curved
    /// forehead skin.
    /// </summary>
    public static HairDeformResult Deform(OgreMesh hair, HeadgearSdf sdf, HeadBounds head, HeadSurface? headSurface, float? maxPush = null,
        int maxIterations = 8, int smoothRings = 1)
    {
        if (!sdf.HasGrid) return new HairDeformResult(0, null);

        var blocks = OgreMeshArmourFit.GeometryBlocks(hair);
        if (blocks.Count == 0) return new HairDeformResult(0, null);

        float pushLimit = maxPush ?? (sdf.Kind == HeadgearKind.FaceAccessory ? AccessoryMaxPush : DefaultMaxPush);
        int totalMoved = 0;
        var aoByBlock = new Dictionary<OgreVertexData, float[]>(blocks.Count);

        for (int b = 0; b < blocks.Count; b++)
        {
            var (data, tris) = blocks[b];
            totalMoved += DeformBlock(data, tris, sdf, head, headSurface, pushLimit, maxIterations, smoothRings, out var ao);
            aoByBlock[data] = ao;
        }

        return new HairDeformResult(totalMoved, totalMoved > 0 ? aoByBlock : null);
    }

    #endregion

    #region Vertex projection

    /// <summary>
    /// Projects one geometry block's welded vertices inside <paramref name="sdf"/>, clamps them outside <paramref name="headSurface"/> (or
    /// <paramref name="head"/>'s skull ellipsoid), lifts bowing triangles, blends normals of moved vertices, writes back into <paramref name="data"/>,
    /// and fills <paramref name="vertexAo"/>.
    /// </summary>
    static int DeformBlock(OgreVertexData data, uint[] tris, HeadgearSdf sdf, HeadBounds head, HeadSurface? headSurface, float maxPush,
        int maxIterations, int smoothRings, out float[] vertexAo)
    {
        int n = (int)data.VertexCount;
        vertexAo = new float[n];
        Array.Fill(vertexAo, 1f);
        if (!OgreMeshArmourFit.TryLocatePositions(data, out var posBuf, out int posStride, out int posOffset)) return 0;

        var orig = OgreMeshArmourFit.ReadVertexPositions(posBuf, posStride, posOffset, n);
        var welded = OgreMeshArmourFit.Weld(orig, tris);
        int nw = welded.Positions.Length;
        var localOrig = new Vector3[nw];
        var localNew = new Vector3[nw];
        var disp = new Vector3[nw];
        var hit = new bool[nw];

        var invRadii = Vector3.One / Vector3.Max(head.SkullRadii, new Vector3(0.2f));
        float stepCap = MathF.Max(MathF.Max(sdf.VoxelSize.X, MathF.Max(sdf.VoxelSize.Y, sdf.VoxelSize.Z)) * 1.5f, 0.15f);
        var shellStamps = sdf.CreateShellScratch();
        int shellStamp = 0;
        bool anyHit = false;

        for (int i = 0; i < nw; i++)
        {
            var p0 = welded.Positions[i] - head.Origin;
            localOrig[i] = p0;
            var p = ProjectPoint(p0, sdf, head.SkullCenter, maxPush, stepCap, maxIterations, shellStamps, ref shellStamp, out bool moved);
            localNew[i] = p;
            disp[i] = p - p0;
            hit[i] = moved;
            if (moved) anyHit = true;
        }

        if (!anyHit) return 0;

        if (smoothRings > 0)
            SmoothBoundary(localOrig, localNew, disp, hit, welded.Adjacency, sdf, maxPush, smoothRings, shellStamps, ref shellStamp);

        var clampedLocal = new Vector3[nw];
        var headStamps = headSurface?.CreateScratch();
        int headStamp = 0;

        for (int i = 0; i < nw; i++)
        {
            clampedLocal[i] = headSurface is not null
                ? ClampToHeadSurface(localOrig[i], localNew[i], sdf, head, headSurface, headStamps!, ref headStamp, shellStamps,
                    ref shellStamp, hit[i])
                : ClampToSkull(localOrig[i], localNew[i], sdf, head, invRadii, shellStamps, ref shellStamp, hit[i]);
        }

        if (headSurface is not null)
        {
            LiftBowingTriangles(localOrig, clampedLocal, tris, welded.Inverse, headSurface, headStamps!, ref headStamp, sdf, shellStamps,
                ref shellStamp);
        }

        if (sdf.Kind == HeadgearKind.CrownOrHood && sdf.HasShell)
        {
            TuckShellBridgingTriangles(localOrig, clampedLocal, hit, tris, welded.Inverse, head, headSurface, headStamps, ref headStamp, sdf,
                shellStamps, ref shellStamp);
        }

        var wOut = new Vector3[nw];
        var wAo = new float[nw];
        var wBlend = new float[nw];

        for (int i = 0; i < nw; i++)
        {
            var p = clampedLocal[i];
            wOut[i] = p + head.Origin;

            float movedDist = Vector3.Distance(p, localOrig[i]);
            wBlend[i] = Math.Clamp(movedDist / 0.60f, 0f, 0.65f);
            wAo[i] = ComputeInteriorAo(movedDist, sdf.Kind);
        }

        int movedCount = OgreMeshArmourFit.WriteMovedPositions(posBuf, posStride, posOffset, orig, wOut, welded.Inverse);
        if (movedCount == 0) return 0;

        for (int i = 0; i < n; i++) vertexAo[i] = wAo[welded.Inverse[i]];
        BlendNormals(data, wOut, wBlend, welded.Inverse, head.Origin + head.SkullCenter);
        return movedCount;
    }

    /// <summary>
    /// Projects <paramref name="p0"/> inside <paramref name="sdf"/> using an exact radial shell check (eliminating voxel-rim blur and compressing
    /// distant spikes/pigtails in one step) followed by adaptive inward SDF gradient descent up to <paramref name="maxPush"/>.
    /// </summary>
    static Vector3 ProjectPoint(Vector3 p0, HeadgearSdf sdf, Vector3 skullCenter, float maxPush, float stepCap, int maxIterations,
        int[]? shellStamps, ref int shellStamp, out bool moved)
    {
        bool shellHit = sdf.ExceedsShell(p0, ExactShellClearance, shellStamps, ref shellStamp, out float hitDist, out float distFromSkull);
        float d = sdf.Sample(p0);
        if (!shellHit && d >= 0f)
        {
            moved = false;
            return p0;
        }

        var p = p0;
        if (shellHit && distFromSkull > 1e-4f)
        {
            float targetR = MathF.Max(0.25f, hitDist - sdf.Margin);
            float pull = MathF.Min(distFromSkull - targetR, maxPush);
            if (pull > 0f)
            {
                p = p0 - (p0 - skullCenter) * (pull / distFromSkull);
                d = sdf.Sample(p);
            }
        }

        float maxPushSq = maxPush * maxPush;
        for (int iter = 0; iter < maxIterations && d < -1e-4f; iter++)
        {
            var toCenter = skullCenter - p;
            float distCenterSq = toCenter.LengthSquared();
            var inward = distCenterSq > 1e-8f ? toCenter / MathF.Sqrt(distCenterSq) : -Vector3.UnitY;

            var grad = sdf.Gradient(p);
            float gradLenSq = grad.LengthSquared();
            Vector3 dir;
            if (gradLenSq > 1e-8f)
            {
                var gUnit = grad / MathF.Sqrt(gradLenSq);
                float align = Vector3.Dot(gUnit, inward);
                dir = align >= 0.15f ? gUnit : Vector3.Normalize(Vector3.Lerp(inward, gUnit, Math.Clamp((align + 0.25f) * 2.5f, 0f, 1f)));
            }
            else
            {
                dir = inward;
            }

            float step = MathF.Min(-d * 0.95f + 0.01f, MathF.Max(stepCap, -d * 0.65f));
            p += dir * step;

            var total = p - p0;
            float totalSq = total.LengthSquared();
            if (totalSq > maxPushSq)
            {
                p = p0 + total * (maxPush / MathF.Sqrt(totalSq));
                break;
            }

            d = sdf.Sample(p);
        }

        if (sdf.ExceedsShell(p, ExactShellClearance, shellStamps, ref shellStamp, out hitDist, out distFromSkull) && distFromSkull > 1e-4f)
        {
            float pull = distFromSkull - MathF.Max(0.25f, hitDist - ExactShellClearance);
            if (pull > 0f)
            {
                var cand = p - (p - skullCenter) * (pull / distFromSkull);
                var total = cand - p0;
                float totalSq = total.LengthSquared();
                p = totalSq > maxPushSq ? p0 + total * (maxPush / MathF.Sqrt(totalSq)) : cand;
            }
        }

        moved = Vector3.DistanceSquared(p, p0) > 1e-10f;
        return p;
    }

    /// <summary>
    /// Smooths displacement across <paramref name="rings"/> adjacency hops at the hat-rim boundary so strands exiting beneath a brim curve
    /// smoothly instead of kinking, while never pulling a displaced vertex back outside the exact headgear shell or into <c>SDF &lt; 0</c>.
    /// </summary>
    static void SmoothBoundary(Vector3[] localOrig, Vector3[] localNew, Vector3[] disp, bool[] hit, int[][] adj, HeadgearSdf sdf, float maxPush,
        int rings, int[]? shellStamps, ref int shellStamp)
    {
        int nw = localOrig.Length;
        var cur = disp;
        for (int ring = 0; ring < rings; ring++)
        {
            var nxt = new Vector3[nw];
            for (int i = 0; i < nw; i++)
            {
                var nb = adj[i];
                if (nb.Length == 0)
                {
                    nxt[i] = cur[i];
                    continue;
                }

                var avg = Vector3.Zero;
                for (int k = 0; k < nb.Length; k++) avg += cur[nb[k]];
                avg /= nb.Length;

                if (hit[i])
                {
                    var cand = cur[i] * 0.75f + avg * 0.25f;
                    var candPos = localOrig[i] + cand;
                    bool shellOk = !sdf.ExceedsShell(candPos, ExactShellClearance, shellStamps, ref shellStamp, out _, out _);
                    nxt[i] = shellOk && sdf.Sample(candPos) >= sdf.Sample(localOrig[i] + cur[i]) - 0.01f ? cand : cur[i];
                }
                else if (avg.LengthSquared() > 1e-8f)
                {
                    // Feather neighbouring vertices just outside the rim inward slightly so cards do not crease sharply at the rim edge.
                    var feathered = cur[i] * 0.82f + avg * 0.18f;
                    float mag = feathered.Length();
                    if (mag > maxPush) feathered *= maxPush / mag;
                    nxt[i] = feathered;
                }
                else
                {
                    nxt[i] = cur[i];
                }
            }

            cur = nxt;
        }

        for (int i = 0; i < nw; i++) localNew[i] = localOrig[i] + cur[i];
    }

    /// <summary>
    /// Clamps <paramref name="p"/> outside the wearer's exact morphed <paramref name="headSurface"/> skin triangles with
    /// <see cref="SkinClearance"/> (preserving originally embedded scalp roots). Only when the clamped point physically hits a
    /// <see cref="HeadgearKind.CrownOrHood"/> shell (meaning the skin behind it is occluded by the helmet/band) is it tucked behind the shell down
    /// to <see cref="SnugShellTuckDepth"/>.
    /// </summary>
    static Vector3 ClampToHeadSurface(Vector3 p0, Vector3 p, HeadgearSdf sdf, HeadBounds head, HeadSurface headSurface, int[] stamps,
        ref int stamp, int[]? shellStamps, ref int shellStamp, bool wasHit)
    {
        if (!wasHit && Vector3.DistanceSquared(p, p0) <= 1e-10f) return p;

        float s0 = headSurface.SignedDepth(p0, stamps, ref stamp, out _, out _);
        float minClearance = MathF.Min(SkinClearance, s0);
        var clamped = p;

        for (int pass = 0; pass < 2; pass++)
        {
            float s = headSurface.SignedDepth(clamped, stamps, ref stamp, out _, out var surfNrm);
            if (s >= minClearance) break;
            clamped += surfNrm * (minClearance - s);
        }

        if (wasHit && sdf.Kind == HeadgearKind.CrownOrHood
            && sdf.ExceedsShell(clamped, ExactShellClearance, shellStamps, ref shellStamp, out float hitDist, out float distFromSkull))
        {
            var target = clamped;
            float pull = distFromSkull - MathF.Max(0.25f, hitDist - ExactShellClearance);
            if (pull > 0f && distFromSkull > 1e-4f) target = clamped - (clamped - head.SkullCenter) * (pull / distFromSkull);

            float tuckFloor = MathF.Min(minClearance, SnugShellTuckDepth);
            float s = headSurface.SignedDepth(target, stamps, ref stamp, out _, out var surfNrm);
            return s >= tuckFloor ? target : target + surfNrm * (tuckFloor - s);
        }

        return clamped;
    }

    /// <summary>
    /// Lifts moved vertices of hair-card triangles whose deformed centroid or edge midpoints bow below <see cref="MidpointClearance"/> over a curved
    /// visible forehead or temple while their original hair card sat clear of the skin.
    /// </summary>
    static void LiftBowingTriangles(Vector3[] localOrig, Vector3[] clampedLocal, uint[] tris, int[] inv, HeadSurface headSurface, int[] stamps,
        ref int stamp, HeadgearSdf sdf, int[]? shellStamps, ref int shellStamp)
    {
        int nw = localOrig.Length;
        var moved = new bool[nw];
        for (int i = 0; i < nw; i++) moved[i] = Vector3.DistanceSquared(clampedLocal[i], localOrig[i]) > 1e-10f;

        for (int pass = 0; pass < 2; pass++)
        {
            var liftDirSum = new Vector3[nw];
            var liftMax = new float[nw];
            bool anyLift = false;

            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = inv[tris[t]], b = inv[tris[t + 1]], c = inv[tris[t + 2]];
                if (!(moved[a] || moved[b] || moved[c])) continue;

                anyLift |= CheckMidpointLift((localOrig[a] + localOrig[b]) * 0.5f, (clampedLocal[a] + clampedLocal[b]) * 0.5f, a, b, -1,
                    moved, headSurface, stamps, ref stamp, sdf, shellStamps, ref shellStamp, liftDirSum, liftMax);
                anyLift |= CheckMidpointLift((localOrig[b] + localOrig[c]) * 0.5f, (clampedLocal[b] + clampedLocal[c]) * 0.5f, b, c, -1,
                    moved, headSurface, stamps, ref stamp, sdf, shellStamps, ref shellStamp, liftDirSum, liftMax);
                anyLift |= CheckMidpointLift((localOrig[c] + localOrig[a]) * 0.5f, (clampedLocal[c] + clampedLocal[a]) * 0.5f, c, a, -1,
                    moved, headSurface, stamps, ref stamp, sdf, shellStamps, ref shellStamp, liftDirSum, liftMax);
                anyLift |= CheckMidpointLift((localOrig[a] + localOrig[b] + localOrig[c]) * (1f / 3f),
                    (clampedLocal[a] + clampedLocal[b] + clampedLocal[c]) * (1f / 3f), a, b, c,
                    moved, headSurface, stamps, ref stamp, sdf, shellStamps, ref shellStamp, liftDirSum, liftMax);
            }

            if (!anyLift) break;

            for (int i = 0; i < nw; i++)
            {
                if (liftMax[i] <= 0f) continue;
                float lenSq = liftDirSum[i].LengthSquared();
                if (lenSq <= 1e-10f) continue;
                clampedLocal[i] += liftDirSum[i] * (liftMax[i] / MathF.Sqrt(lenSq));
            }
        }
    }

    /// <summary>
    /// Tests one hair-card edge midpoint or triangle centroid against <paramref name="headSurface"/> and records outward lift on the participating
    /// moved vertices when deformation caused the card to bow into visible skin without poking through the headgear shell.
    /// </summary>
    static bool CheckMidpointLift(Vector3 origMid, Vector3 curMid, int v0, int v1, int v2, bool[] moved, HeadSurface headSurface, int[] stamps,
        ref int stamp, HeadgearSdf sdf, int[]? shellStamps, ref int shellStamp, Vector3[] liftDirSum, float[] liftMax)
    {
        float s = headSurface.SignedDepth(curMid, stamps, ref stamp, out _, out var surfNrm);
        if (s >= MidpointClearance) return false;

        float s0 = headSurface.SignedDepth(origMid, stamps, ref stamp, out _, out _);
        float target = MathF.Min(MidpointClearance, s0);
        if (s >= target || s0 <= s + 0.005f) return false;

        float lift = MathF.Min(target - s, 0.08f);
        if (sdf.ExceedsShell(curMid + surfNrm * lift, ExactShellClearance, shellStamps, ref shellStamp, out _, out _)) return false;

        int movedCount = (moved[v0] ? 1 : 0) + (moved[v1] ? 1 : 0) + (v2 >= 0 && moved[v2] ? 1 : 0);
        int totalCount = v2 >= 0 ? 3 : 2;
        float vertexLift = movedCount > 0 ? MathF.Min(lift * totalCount / movedCount, 0.10f) : lift;

        AccumulateLift(v0, moved, surfNrm, vertexLift, liftDirSum, liftMax);
        AccumulateLift(v1, moved, surfNrm, vertexLift, liftDirSum, liftMax);
        if (v2 >= 0) AccumulateLift(v2, moved, surfNrm, vertexLift, liftDirSum, liftMax);
        return true;
    }

    /// <summary>
    /// Accumulates an outward lift direction and maximum lift distance on <paramref name="v"/> if <paramref name="v"/> was moved.
    /// </summary>
    static void AccumulateLift(int v, bool[] moved, Vector3 normal, float lift, Vector3[] liftDirSum, float[] liftMax)
    {
        if (!moved[v]) return;
        liftDirSum[v] += normal * lift;
        if (lift > liftMax[v]) liftMax[v] = lift;
    }

    /// <summary>
    /// Tucks hair-card triangles whose deformed edge midpoints or centroid bridge outward through a curved headgear plate or headband (such as a
    /// hachigane or flared/spike helmet rim), keeping exposed neck vertices outside <paramref name="headSurface"/>.
    /// </summary>
    static void TuckShellBridgingTriangles(Vector3[] localOrig, Vector3[] clampedLocal, bool[] hit, uint[] tris, int[] inv, HeadBounds head,
        HeadSurface? headSurface, int[]? headStamps, ref int headStamp, HeadgearSdf sdf, int[]? shellStamps, ref int shellStamp)
    {
        int nw = localOrig.Length;

        for (int pass = 0; pass < 2; pass++)
        {
            var tuckDirSum = new Vector3[nw];
            var tuckMax = new float[nw];
            bool anyTuck = false;

            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = inv[tris[t]], b = inv[tris[t + 1]], c = inv[tris[t + 2]];
                if (!(hit[a] || hit[b] || hit[c])) continue;

                anyTuck |= CheckMidpointShellTuck((clampedLocal[a] + clampedLocal[b]) * 0.5f, a, b, -1, hit, head.SkullCenter, sdf, shellStamps,
                    ref shellStamp, tuckDirSum, tuckMax);
                anyTuck |= CheckMidpointShellTuck((clampedLocal[b] + clampedLocal[c]) * 0.5f, b, c, -1, hit, head.SkullCenter, sdf, shellStamps,
                    ref shellStamp, tuckDirSum, tuckMax);
                anyTuck |= CheckMidpointShellTuck((clampedLocal[c] + clampedLocal[a]) * 0.5f, c, a, -1, hit, head.SkullCenter, sdf, shellStamps,
                    ref shellStamp, tuckDirSum, tuckMax);
                anyTuck |= CheckMidpointShellTuck((clampedLocal[a] + clampedLocal[b] + clampedLocal[c]) * (1f / 3f), a, b, c, hit,
                    head.SkullCenter, sdf, shellStamps, ref shellStamp, tuckDirSum, tuckMax);
            }

            if (!anyTuck) break;

            for (int i = 0; i < nw; i++)
            {
                if (tuckMax[i] <= 0f) continue;
                float lenSq = tuckDirSum[i].LengthSquared();
                if (lenSq <= 1e-10f) continue;

                var cand = clampedLocal[i] + tuckDirSum[i] * (tuckMax[i] / MathF.Sqrt(lenSq));
                if (headSurface is not null && headStamps is not null)
                {
                    float s0 = headSurface.SignedDepth(localOrig[i], headStamps, ref headStamp, out _, out _);
                    float minClear = MathF.Min(SkinClearance, s0);
                    float floor = hit[i] ? MathF.Min(minClear, SnugShellTuckDepth) : minClear;
                    float s = headSurface.SignedDepth(cand, headStamps, ref headStamp, out _, out var surfNrm);
                    if (s < floor) cand += surfNrm * (floor - s);
                }

                clampedLocal[i] = cand;
            }
        }
    }

    /// <summary>
    /// Tests one hair-card midpoint or centroid against the exact headgear shell and accumulates an inward radial tuck when the ribbon cuts through
    /// a plate or band.
    /// </summary>
    static bool CheckMidpointShellTuck(Vector3 curMid, int v0, int v1, int v2, bool[] hit, Vector3 skullCenter, HeadgearSdf sdf,
        int[]? shellStamps, ref int shellStamp, Vector3[] tuckDirSum, float[] tuckMax)
    {
        if (!sdf.ExceedsShell(curMid, RimMidpointClearance, shellStamps, ref shellStamp, out float hitDist, out float distFromSkull))
            return false;
        if (distFromSkull < 1e-4f) return false;

        float pen = distFromSkull - MathF.Max(0.25f, hitDist - RimMidpointClearance);
        float tuck = MathF.Min(pen + 0.01f, 0.18f);
        var inward = (skullCenter - curMid) / distFromSkull;

        AccumulateTuck(v0, hit[v0] ? tuck : MathF.Min(tuck * 0.65f, 0.15f), inward, tuckDirSum, tuckMax);
        AccumulateTuck(v1, hit[v1] ? tuck : MathF.Min(tuck * 0.65f, 0.15f), inward, tuckDirSum, tuckMax);
        if (v2 >= 0) AccumulateTuck(v2, hit[v2] ? tuck : MathF.Min(tuck * 0.65f, 0.15f), inward, tuckDirSum, tuckMax);
        return true;
    }

    /// <summary>
    /// Accumulates an inward radial tuck direction and maximum distance on <paramref name="v"/>.
    /// </summary>
    static void AccumulateTuck(int v, float tuck, Vector3 inward, Vector3[] tuckDirSum, float[] tuckMax)
    {
        if (tuck <= 0f) return;
        tuckDirSum[v] += inward * tuck;
        if (tuck > tuckMax[v]) tuckMax[v] = tuck;
    }

    /// <summary>
    /// Clamps <paramref name="p"/> outside the wearer's inner skull ellipsoid when no <see cref="HeadSurface"/> is available (keeping originally
    /// embedded scalp roots from popping outward), tucking beneath the scalp only where a <see cref="HeadgearKind.CrownOrHood"/> shell occludes
    /// the clamped point.
    /// </summary>
    static Vector3 ClampToSkull(Vector3 p0, Vector3 p, HeadgearSdf sdf, HeadBounds head, Vector3 invRadii, int[]? shellStamps, ref int shellStamp,
        bool wasHit)
    {
        if (!wasHit && Vector3.DistanceSquared(p, p0) <= 1e-10f) return p;

        var u0 = (p0 - head.SkullCenter) * invRadii;
        var u = (p - head.SkullCenter) * invRadii;
        float r0 = u0.Length();
        float r = u.Length();

        // Embedded hair roots authored inside the scalp keep their original depth; exterior hair stays outside the skull (r >= 1).
        float minR = MathF.Min(1.0f, r0);
        if (r >= minR || r < 1e-5f) return p;

        var clamped = head.SkullCenter + u * (minR / r) / invRadii;

        // Ultra-snug crown caps/plates: if clamping to the scalp pushes hair back through the exact headgear shell, permit tucking slightly
        // beneath the occluded scalp (never on face accessories or uncovered openings).
        bool occludedByShell = sdf.HasShell
            ? sdf.ExceedsShell(clamped, ExactShellClearance, shellStamps, ref shellStamp, out _, out _)
            : sdf.Sample(clamped) < -sdf.Margin;
        if (wasHit && sdf.Kind == HeadgearKind.CrownOrHood && occludedByShell)
        {
            float snugMinR = MathF.Min(minR, SnugCrownMinRadius);
            return r >= snugMinR ? p : head.SkullCenter + u * (snugMinR / r) / invRadii;
        }

        return clamped;
    }

    /// <summary>
    /// Interior shadowing factor from inward compression distance: untouched and lightly feathered hair stays at 1.0, hair tucked deep under hats
    /// or hoods darkens smoothly down to <see cref="MinInteriorAo"/>.
    /// </summary>
    static float ComputeInteriorAo(float dispLength, HeadgearKind kind)
    {
        if (dispLength <= 0.06f) return 1f;

        float t = Math.Clamp((dispLength - 0.06f) / 0.44f, 0f, 1f);
        float smooth = t * t * (3f - 2f * t);
        float maxDarken = kind == HeadgearKind.FaceAccessory ? 0.15f : 1f - MinInteriorAo;
        return 1f - maxDarken * smooth;
    }

    /// <summary>
    /// Smoothly blends vertex normals of compressed hair vertices toward the outward skull direction so tucked hair cards shade evenly beneath
    /// headgear without hard facets.
    /// </summary>
    static void BlendNormals(OgreVertexData data, Vector3[] weldedPos, float[] weldedBlend, int[] inv, Vector3 skullCenterModel)
    {
        var nEl = data.Find(OgreVertexSemantic.Normal);
        if (nEl is null || nEl.Type != OgreVertexElementType.Float3) return;
        if (!data.Buffers.TryGetValue(nEl.Source, out var vb)) return;
        if (vb.Data.Length < data.VertexCount * vb.VertexSize) return;

        var buf = vb.Data;
        int stride = vb.VertexSize;
        int offset = nEl.Offset;
        int count = (int)data.VertexCount;

        for (int i = 0; i < count; i++)
        {
            int wi = inv[i];
            float blend = weldedBlend[wi];
            if (blend <= 1e-4f) continue;

            var span = buf.AsSpan(i * stride + offset, 12);
            var origN = MemoryMarshal.Read<Vector3>(span);
            var outDir = weldedPos[wi] - skullCenterModel;
            float outLenSq = outDir.LengthSquared();
            if (outLenSq < 1e-8f) continue;

            var blended = Vector3.Lerp(origN, outDir / MathF.Sqrt(outLenSq), blend);
            float lenSq = blended.LengthSquared();
            if (lenSq < 1e-8f) continue;

            var unit = blended / MathF.Sqrt(lenSq);
            MemoryMarshal.Write(span, in unit);
        }
    }

    #endregion
}
