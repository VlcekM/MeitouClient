using System.Buffers;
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
/// (<see cref="HeadBounds"/>), lifts hair-card triangles bowing across curved foreheads, conforms skinning weights of covered and rim-adjacent hair
/// to the covering headgear shell, smoothly blends compressed normals, and computes interior AO while leaving exterior hair (ponytails, braids,
/// bangs) and all UVs intact.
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
    /// Tighter inward clearance used when tucking under a flush headgear shell whose gap to the skin is narrower than
    /// <see cref="SkinClearance"/> + <see cref="ExactShellClearance"/> (2.2 mm), minimizing sub-skin tucking behind cap brows and plates.
    /// </summary>
    const float SnugShellClearance = 0.022f;

    /// <summary>
    /// Minimum inward clearance enforced for hair-card edge midpoints and centroids bridging across a curved headgear rim or plate (2.5 mm).
    /// </summary>
    const float RimMidpointClearance = 0.025f;

    /// <summary>
    /// Tangent-plane probe radius around a shell-hit vertex used to verify broad opaque headgear occlusion (1.4 cm), separating solid helmet
    /// plates and bands from thin goggle straps or narrow lens rims.
    /// </summary>
    const float OcclusionProbeRadius = 0.14f;

    /// <summary>
    /// Maximum inward tuck depth beneath occluded skin permitted only where a broad <see cref="HeadgearKind.CrownOrHood"/> shell physically covers
    /// the vertex (-8 mm).
    /// </summary>
    const float SnugShellTuckDepth = -0.08f;

    /// <summary>
    /// Exponential edge-length falloff distance for multi-ring harmonic boundary smoothing (5 cm): short edges near a rim or temple bang blend
    /// smoothly while long edges stretching to hanging ponytails decay rapidly.
    /// </summary>
    const float FeatherFalloff = 0.50f;

    /// <summary>
    /// Harmonic rest stiffness pulling feathered exterior vertices back toward zero displacement so rim transitions taper naturally over 2–3 rings.
    /// </summary>
    const float FeatherRestStiffness = 0.45f;

    /// <summary>
    /// Minimum normalized skull-ellipsoid radius allowed when tucking hair under an ultra-snug cap when no <see cref="HeadSurface"/> is available.
    /// </summary>
    const float SnugCrownMinRadius = 0.85f;

    #endregion

    #region Entry points

    /// <summary>
    /// Deforms <paramref name="hair"/>'s vertex buffers in place against <paramref name="sdf"/> and <paramref name="head"/>, conforming covered
    /// and rim-adjacent bone weights to the headgear shell while preserving UVs and exterior hair. Returns the moved-vertex count and per-block
    /// interior AO arrays for upload into vertex colour W.
    /// </summary>
    public static HairDeformResult Deform(OgreMesh hair, HeadgearSdf sdf, HeadBounds head, float? maxPush = null, int maxIterations = 8,
        int smoothRings = 3) =>
        Deform(hair, sdf, head, headSurface: null, maxPush, maxIterations, smoothRings);

    /// <summary>
    /// Deforms <paramref name="hair"/>'s vertex buffers in place against <paramref name="sdf"/>, clamping compressed vertices against
    /// <paramref name="headSurface"/> (falling back to <paramref name="head"/>'s ellipsoid when null), lifting triangles that bow into curved
    /// forehead skin, and conforming covered and rim-adjacent bone weights to the headgear shell.
    /// </summary>
    public static HairDeformResult Deform(OgreMesh hair, HeadgearSdf sdf, HeadBounds head, HeadSurface? headSurface, float? maxPush = null,
        int maxIterations = 8, int smoothRings = 3)
    {
        if (!sdf.HasGrid) return new HairDeformResult(0, null);

        var blocks = OgreMeshArmourFit.SkinnedGeometryBlocks(hair);
        if (blocks.Count == 0) return new HairDeformResult(0, null);

        float pushLimit = maxPush ?? (sdf.Kind == HeadgearKind.FaceAccessory ? AccessoryMaxPush : DefaultMaxPush);
        int totalMoved = 0;
        var aoByBlock = new Dictionary<OgreVertexData, float[]>(blocks.Count);

        for (int b = 0; b < blocks.Count; b++)
        {
            var (data, tris, boneAssignments) = blocks[b];
            totalMoved += DeformBlock(data, tris, boneAssignments, sdf, head, headSurface, pushLimit, maxIterations, smoothRings, out var ao);
            aoByBlock[data] = ao;
        }

        return new HairDeformResult(totalMoved, totalMoved > 0 ? aoByBlock : null);
    }

    /// <summary>
    /// Stack-allocated per-block deformation context holding shared spatial queries and reusable triangle-stamp cursors.
    /// </summary>
    ref struct DeformState
    {
        /// <summary>
        /// Headgear signed distance field and optional exact triangle shell.
        /// </summary>
        public readonly HeadgearSdf Sdf;

        /// <summary>
        /// Wearer's bind-pose head frame and inner skull ellipsoid fallback.
        /// </summary>
        public readonly HeadBounds Head;

        /// <summary>
        /// Optional exact morphed head/upper-neck triangle surface.
        /// </summary>
        public readonly HeadSurface? HeadSurface;

        /// <summary>
        /// Reciprocal semi-axes of <see cref="Head"/>'s inner skull ellipsoid.
        /// </summary>
        public readonly Vector3 InvRadii;

        /// <summary>
        /// Maximum allowed inward vertex displacement in model units.
        /// </summary>
        public readonly float MaxPush;

        /// <summary>
        /// Per-triangle visit stamps for headgear shell queries.
        /// </summary>
        public readonly int[]? ShellStamps;

        /// <summary>
        /// Current stamp generation for <see cref="ShellStamps"/>.
        /// </summary>
        public int ShellStamp;

        /// <summary>
        /// Per-triangle visit stamps for <see cref="HeadSurface"/> queries.
        /// </summary>
        public readonly int[]? HeadStamps;

        /// <summary>
        /// Current stamp generation for <see cref="HeadStamps"/>.
        /// </summary>
        public int HeadStamp;

        /// <summary>
        /// Precomputed signed skin depths of the original welded vertices when <see cref="HeadSurface"/> is present.
        /// </summary>
        public float[]? OrigSkinDepth;

        /// <summary>
        /// Initializes stack state for one geometry block.
        /// </summary>
        public DeformState(HeadgearSdf sdf, HeadBounds head, HeadSurface? headSurface, float maxPush)
        {
            Sdf = sdf;
            Head = head;
            HeadSurface = headSurface;
            InvRadii = Vector3.One / Vector3.Max(head.SkullRadii, new Vector3(0.2f));
            MaxPush = maxPush;
            ShellStamps = sdf.CreateShellScratch();
            ShellStamp = 0;
            HeadStamps = headSurface?.CreateScratch();
            HeadStamp = 0;
            OrigSkinDepth = null;
        }

        /// <summary>
        /// Signed depth from <paramref name="p"/> to <see cref="HeadSurface"/> along its interpolated outward normal.
        /// </summary>
        public float SignedHeadDepth(Vector3 p, out Vector3 normal) =>
            HeadSurface!.SignedDepth(p, HeadStamps!, ref HeadStamp, out _, out normal);

        /// <summary>
        /// Whether <paramref name="p"/> exceeds or lies within <paramref name="clearance"/> of the exact headgear shell.
        /// </summary>
        public bool ExceedsShell(Vector3 p, float clearance, out float hitDist, out float distFromSkull) =>
            Sdf.ExceedsShell(p, clearance, ShellStamps, ref ShellStamp, out hitDist, out distFromSkull);

        /// <summary>
        /// Whether <paramref name="p"/> is occluded by a broad flush headgear surface.
        /// </summary>
        public bool IsLocallyOccluded(Vector3 p) =>
            Sdf.IsLocallyOccluded(p, OcclusionProbeRadius, ShellStamps, ref ShellStamp);

        /// <summary>
        /// Whether <paramref name="p"/> lies radially beneath the headgear shell.
        /// </summary>
        public bool IsCoveredByShell(Vector3 p) =>
            Sdf.IsCoveredByShell(p, ShellStamps, ref ShellStamp);

        /// <summary>
        /// Samples the closest headgear shell triangle's bone skinning within <paramref name="maxDist"/> of <paramref name="p"/>.
        /// </summary>
        public bool TrySampleClosestShellSkin(Vector3 p, float maxDist, out float dist, out VertexSkin skin) =>
            Sdf.TrySampleClosestShellSkin(p, maxDist, ShellStamps, ref ShellStamp, out dist, out skin);
    }

    #endregion

    #region Projection and clamping

    /// <summary>
    /// Projects one geometry block's welded vertices inside <paramref name="sdf"/>, clamps them outside <paramref name="headSurface"/> (or
    /// <paramref name="head"/>'s skull ellipsoid), lifts bowing triangles, conforms skinning weights under <see cref="HeadgearKind.CrownOrHood"/>
    /// shells, blends normals of moved vertices, writes back into <paramref name="data"/>, and fills <paramref name="vertexAo"/>.
    /// </summary>
    static int DeformBlock(OgreVertexData data, uint[] tris, List<OgreBoneAssignment> boneAssignments, HeadgearSdf sdf, HeadBounds head,
        HeadSurface? headSurface, float maxPush, int maxIterations, int smoothRings, out float[] vertexAo)
    {
        int n = (int)data.VertexCount;
        vertexAo = new float[n];
        Array.Fill(vertexAo, 1f);
        if (!OgreMeshArmourFit.TryLocatePositions(data, out var posBuf, out int posStride, out int posOffset)) return 0;

        var orig = OgreMeshArmourFit.ReadVertexPositions(posBuf, posStride, posOffset, n);
        var welded = OgreMeshArmourFit.Weld(orig, tris);
        int nw = welded.Positions.Length;
        var localOrig = ArrayPool<Vector3>.Shared.Rent(nw);
        var localNew = ArrayPool<Vector3>.Shared.Rent(nw);
        var hit = ArrayPool<bool>.Shared.Rent(nw);
        float[]? origDepth = null;
        Vector3[]? clampedLocal = null;

        try
        {
            var state = new DeformState(sdf, head, headSurface, maxPush);
            float stepCap = MathF.Max(MathF.Max(sdf.VoxelSize.X, MathF.Max(sdf.VoxelSize.Y, sdf.VoxelSize.Z)) * 1.5f, 0.15f);
            bool anyHit = false;

            for (int i = 0; i < nw; i++)
            {
                var p0 = welded.Positions[i] - head.Origin;
                localOrig[i] = p0;
                localNew[i] = ProjectPoint(ref state, p0, stepCap, maxIterations, out bool moved);
                hit[i] = moved;
                if (moved) anyHit = true;
            }

            if (!anyHit)
            {
                ConformBoneWeights(ref state, localOrig, hit, welded.Inverse, welded.Adjacency, boneAssignments, n, nw);
                return 0;
            }

            if (headSurface is not null)
            {
                origDepth = ArrayPool<float>.Shared.Rent(nw);
                for (int i = 0; i < nw; i++) origDepth[i] = state.SignedHeadDepth(localOrig[i], out _);
                state.OrigSkinDepth = origDepth;
            }

            clampedLocal = ArrayPool<Vector3>.Shared.Rent(nw);
            for (int i = 0; i < nw; i++)
            {
                clampedLocal[i] = headSurface is not null
                    ? ClampToHeadSurface(ref state, i, localOrig[i], localNew[i], hit[i])
                    : ClampToSkull(ref state, localOrig[i], localNew[i], hit[i]);
            }

            if (smoothRings > 0) SmoothTransition(ref state, localOrig, clampedLocal, hit, welded.Adjacency, smoothRings, nw);
            if (headSurface is not null) LiftBowingTriangles(ref state, localOrig, clampedLocal, tris, welded.Inverse, nw);
            if (sdf.Kind == HeadgearKind.CrownOrHood && sdf.HasShell)
                TuckShellBridgingTriangles(ref state, localOrig, clampedLocal, hit, tris, welded.Inverse, nw);

            ConformBoneWeights(ref state, clampedLocal, hit, welded.Inverse, welded.Adjacency, boneAssignments, n, nw);
            return WriteBlockResult(data, posBuf, posStride, posOffset, orig, localOrig, clampedLocal, welded.Inverse, sdf.Kind, head, vertexAo, nw);
        }
        finally
        {
            ArrayPool<Vector3>.Shared.Return(localOrig);
            ArrayPool<Vector3>.Shared.Return(localNew);
            ArrayPool<bool>.Shared.Return(hit);
            if (origDepth is not null) ArrayPool<float>.Shared.Return(origDepth);
            if (clampedLocal is not null) ArrayPool<Vector3>.Shared.Return(clampedLocal);
        }
    }

    /// <summary>
    /// Projects <paramref name="p0"/> inside <paramref name="state"/>'s SDF using an exact radial shell check (eliminating voxel-rim blur and
    /// compressing distant spikes/pigtails in one step) followed by adaptive inward SDF gradient descent up to <see cref="DeformState.MaxPush"/>.
    /// </summary>
    static Vector3 ProjectPoint(ref DeformState state, Vector3 p0, float stepCap, int maxIterations, out bool moved)
    {
        var sdf = state.Sdf;
        var skullCenter = state.Head.SkullCenter;
        float maxPush = state.MaxPush;

        bool shellHit = state.ExceedsShell(p0, ExactShellClearance, out float hitDist, out float distFromSkull);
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

        if (state.ExceedsShell(p, ExactShellClearance, out hitDist, out distFromSkull) && distFromSkull > 1e-4f)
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
    /// Smooths actual post-clamp displacements across <paramref name="rings"/> edge-length-weighted harmonic relaxation passes so strands exiting
    /// beneath a cap rim or past goggles curve smoothly instead of forming a squared step, while re-clamping newly feathered vertices outside the
    /// head skin and never pulling hit vertices back outside the exact headgear shell.
    /// </summary>
    static void SmoothTransition(ref DeformState state, Vector3[] localOrig, Vector3[] clampedLocal, bool[] hit, int[][] adj, int rings, int nw)
    {
        int totalEdges = 0;
        for (int i = 0; i < nw; i++) totalEdges += adj[i].Length;

        var cur = ArrayPool<Vector3>.Shared.Rent(nw);
        var nxt = ArrayPool<Vector3>.Shared.Rent(nw);
        var edgeWeights = totalEdges > 0 ? ArrayPool<float>.Shared.Rent(totalEdges) : [];
        try
        {
            int edgeOffset = 0;
            for (int i = 0; i < nw; i++)
            {
                cur[i] = clampedLocal[i] - localOrig[i];
                var nb = adj[i];
                for (int k = 0; k < nb.Length; k++)
                    edgeWeights[edgeOffset++] = MathF.Exp(-Vector3.Distance(localOrig[i], localOrig[nb[k]]) / FeatherFalloff);
            }

            for (int ring = 0; ring < rings; ring++)
            {
                edgeOffset = 0;
                for (int i = 0; i < nw; i++)
                {
                    var nb = adj[i];
                    if (nb.Length == 0)
                    {
                        nxt[i] = cur[i];
                        continue;
                    }

                    var wSumVec = Vector3.Zero;
                    float wSum = 0f;
                    for (int k = 0; k < nb.Length; k++)
                    {
                        float w = edgeWeights[edgeOffset++];
                        wSumVec += cur[nb[k]] * w;
                        wSum += w;
                    }

                    if (hit[i])
                    {
                        if (wSum <= 1e-6f)
                        {
                            nxt[i] = cur[i];
                            continue;
                        }

                        var cand = cur[i] * 0.78f + (wSumVec / wSum) * 0.22f;
                        var candPos = localOrig[i] + cand;
                        bool shellOk = !state.ExceedsShell(candPos, ExactShellClearance, out _, out _);
                        if (shellOk && state.Sdf.Sample(candPos) >= state.Sdf.Sample(localOrig[i] + cur[i]) - 0.01f)
                        {
                            bool allowTuck = state.Sdf.Kind == HeadgearKind.CrownOrHood && state.IsLocallyOccluded(candPos);
                            var safePos = ClampToSkinFloor(ref state, i, localOrig[i], candPos, allowTuck);
                            nxt[i] = safePos - localOrig[i];
                        }
                        else
                        {
                            nxt[i] = cur[i];
                        }
                    }
                    else if (wSumVec.LengthSquared() > 1e-10f)
                    {
                        var feathered = wSumVec / (wSum + FeatherRestStiffness);
                        float mag = feathered.Length();
                        if (mag > state.MaxPush) feathered *= state.MaxPush / mag;

                        var safePos = ClampToSkinFloor(ref state, i, localOrig[i], localOrig[i] + feathered, allowSnugTuck: false);
                        nxt[i] = safePos - localOrig[i];
                    }
                    else
                    {
                        nxt[i] = cur[i];
                    }
                }

                (cur, nxt) = (nxt, cur);
            }

            for (int i = 0; i < nw; i++) clampedLocal[i] = localOrig[i] + cur[i];
        }
        finally
        {
            ArrayPool<Vector3>.Shared.Return(cur);
            ArrayPool<Vector3>.Shared.Return(nxt);
            if (totalEdges > 0) ArrayPool<float>.Shared.Return(edgeWeights);
        }
    }

    /// <summary>
    /// Clamps <paramref name="p"/> outside <see cref="DeformState.HeadSurface"/> (or <see cref="DeformState.Head"/>'s ellipsoid fallback) while
    /// preserving originally embedded scalp roots.
    /// </summary>
    static Vector3 ClampToSkinFloor(ref DeformState state, int idx, Vector3 p0, Vector3 p, bool allowSnugTuck)
    {
        if (state.HeadSurface is not null)
        {
            float minClearance = MathF.Min(SkinClearance, state.OrigSkinDepth![idx]);
            float floor = allowSnugTuck ? MathF.Min(minClearance, SnugShellTuckDepth) : minClearance;
            return PushAboveSurfaceFloor(ref state, p, floor, passes: 2);
        }

        var u0 = (p0 - state.Head.SkullCenter) * state.InvRadii;
        var u = (p - state.Head.SkullCenter) * state.InvRadii;
        float r0 = u0.Length();
        float r = u.Length();
        float minR = allowSnugTuck ? MathF.Min(MathF.Min(1.0f, r0), SnugCrownMinRadius) : MathF.Min(1.0f, r0);
        return r >= minR || r < 1e-5f ? p : state.Head.SkullCenter + u * (minR / r) / state.InvRadii;
    }

    /// <summary>
    /// Pushes <paramref name="p"/> outward along <see cref="DeformState.HeadSurface"/>'s normal up to <paramref name="passes"/> times until its
    /// signed depth is at least <paramref name="floor"/>.
    /// </summary>
    static Vector3 PushAboveSurfaceFloor(ref DeformState state, Vector3 p, float floor, int passes)
    {
        var clamped = p;
        for (int pass = 0; pass < passes; pass++)
        {
            float s = state.SignedHeadDepth(clamped, out var surfNrm);
            if (s >= floor) break;
            clamped += surfNrm * (floor - s);
        }

        return clamped;
    }

    /// <summary>
    /// Clamps <paramref name="p"/> outside the wearer's exact morphed <see cref="DeformState.HeadSurface"/> skin triangles with
    /// <see cref="SkinClearance"/> (preserving originally embedded scalp roots). Only when the clamped point physically hits a
    /// <see cref="HeadgearKind.CrownOrHood"/> shell (meaning the skin behind it is occluded by the helmet/band) is it tucked behind the shell down
    /// to <see cref="SnugShellTuckDepth"/>.
    /// </summary>
    static Vector3 ClampToHeadSurface(ref DeformState state, int idx, Vector3 p0, Vector3 p, bool wasHit)
    {
        if (!wasHit && Vector3.DistanceSquared(p, p0) <= 1e-10f) return p;

        float minClearance = MathF.Min(SkinClearance, state.OrigSkinDepth![idx]);
        var clamped = PushAboveSurfaceFloor(ref state, p, minClearance, passes: 2);

        if (wasHit && state.Sdf.Kind == HeadgearKind.CrownOrHood
            && state.ExceedsShell(clamped, ExactShellClearance, out float hitDist, out float distFromSkull)
            && state.IsLocallyOccluded(clamped))
        {
            var target = clamped;
            float pull = distFromSkull - MathF.Max(0.25f, hitDist - SnugShellClearance);
            if (pull > 0f && distFromSkull > 1e-4f) target = clamped - (clamped - state.Head.SkullCenter) * (pull / distFromSkull);

            float tuckFloor = MathF.Min(minClearance, SnugShellTuckDepth);
            return PushAboveSurfaceFloor(ref state, target, tuckFloor, passes: 1);
        }

        return clamped;
    }

    /// <summary>
    /// Clamps <paramref name="p"/> outside the wearer's inner skull ellipsoid when no <see cref="HeadSurface"/> is available (keeping originally
    /// embedded scalp roots from popping outward), tucking beneath the scalp only where a <see cref="HeadgearKind.CrownOrHood"/> shell occludes
    /// the clamped point.
    /// </summary>
    static Vector3 ClampToSkull(ref DeformState state, Vector3 p0, Vector3 p, bool wasHit)
    {
        if (!wasHit && Vector3.DistanceSquared(p, p0) <= 1e-10f) return p;

        var u0 = (p0 - state.Head.SkullCenter) * state.InvRadii;
        var u = (p - state.Head.SkullCenter) * state.InvRadii;
        float r0 = u0.Length();
        float r = u.Length();

        // Embedded hair roots authored inside the scalp keep their original depth; exterior hair stays outside the skull (r >= 1).
        float minR = MathF.Min(1.0f, r0);
        if (r >= minR || r < 1e-5f) return p;

        var clamped = state.Head.SkullCenter + u * (minR / r) / state.InvRadii;

        // Ultra-snug crown caps/plates: if clamping to the scalp pushes hair back through the exact headgear shell, permit tucking slightly
        // beneath the occluded scalp (never on face accessories or uncovered openings).
        bool occludedByShell = state.Sdf.HasShell
            ? state.ExceedsShell(clamped, ExactShellClearance, out _, out _)
            : state.Sdf.Sample(clamped) < -state.Sdf.Margin;
        if (wasHit && state.Sdf.Kind == HeadgearKind.CrownOrHood && occludedByShell)
        {
            float snugMinR = MathF.Min(minR, SnugCrownMinRadius);
            return r >= snugMinR ? p : state.Head.SkullCenter + u * (snugMinR / r) / state.InvRadii;
        }

        return clamped;
    }

    #endregion

    #region Triangle refinement

    /// <summary>
    /// Lifts moved vertices of hair-card triangles whose deformed centroid or edge midpoints bow below <see cref="MidpointClearance"/> over a curved
    /// visible forehead or temple while their original hair card sat clear of the skin.
    /// </summary>
    static void LiftBowingTriangles(ref DeformState state, Vector3[] localOrig, Vector3[] clampedLocal, uint[] tris, int[] inv, int nw)
    {
        var moved = ArrayPool<bool>.Shared.Rent(nw);
        var liftDirSum = ArrayPool<Vector3>.Shared.Rent(nw);
        var liftMax = ArrayPool<float>.Shared.Rent(nw);
        try
        {
            for (int i = 0; i < nw; i++) moved[i] = Vector3.DistanceSquared(clampedLocal[i], localOrig[i]) > 1e-10f;

            for (int pass = 0; pass < 2; pass++)
            {
                Array.Clear(liftDirSum, 0, nw);
                Array.Clear(liftMax, 0, nw);
                bool anyLift = false;

                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    uint ia = tris[t], ib = tris[t + 1], ic = tris[t + 2];
                    if (ia >= (uint)inv.Length || ib >= (uint)inv.Length || ic >= (uint)inv.Length) continue;
                    int a = inv[ia], b = inv[ib], c = inv[ic];
                    if (!(moved[a] || moved[b] || moved[c])) continue;

                    anyLift |= CheckMidpointLift(ref state, (localOrig[a] + localOrig[b]) * 0.5f, (clampedLocal[a] + clampedLocal[b]) * 0.5f,
                        a, b, -1, moved, liftDirSum, liftMax);
                    anyLift |= CheckMidpointLift(ref state, (localOrig[b] + localOrig[c]) * 0.5f, (clampedLocal[b] + clampedLocal[c]) * 0.5f,
                        b, c, -1, moved, liftDirSum, liftMax);
                    anyLift |= CheckMidpointLift(ref state, (localOrig[c] + localOrig[a]) * 0.5f, (clampedLocal[c] + clampedLocal[a]) * 0.5f,
                        c, a, -1, moved, liftDirSum, liftMax);
                    anyLift |= CheckMidpointLift(ref state, (localOrig[a] + localOrig[b] + localOrig[c]) * (1f / 3f),
                        (clampedLocal[a] + clampedLocal[b] + clampedLocal[c]) * (1f / 3f), a, b, c, moved, liftDirSum, liftMax);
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
        finally
        {
            ArrayPool<bool>.Shared.Return(moved);
            ArrayPool<Vector3>.Shared.Return(liftDirSum);
            ArrayPool<float>.Shared.Return(liftMax);
        }
    }

    /// <summary>
    /// Tests one hair-card edge midpoint or triangle centroid against <see cref="DeformState.HeadSurface"/> and records outward lift on the
    /// participating moved vertices when deformation caused the card to bow into visible skin without poking through the headgear shell.
    /// </summary>
    static bool CheckMidpointLift(ref DeformState state, Vector3 origMid, Vector3 curMid, int v0, int v1, int v2, bool[] moved,
        Vector3[] liftDirSum, float[] liftMax)
    {
        float s = state.SignedHeadDepth(curMid, out var surfNrm);
        if (s >= MidpointClearance) return false;

        float s0 = state.SignedHeadDepth(origMid, out _);
        float target = MathF.Min(MidpointClearance, s0);
        if (s >= target || s0 <= s + 0.005f) return false;

        float lift = MathF.Min(target - s, 0.08f);
        var lifted = curMid + surfNrm * lift;
        if (state.ExceedsShell(lifted, SnugShellClearance, out _, out _) && state.IsLocallyOccluded(lifted)) return false;

        int movedCount = (moved[v0] ? 1 : 0) + (moved[v1] ? 1 : 0) + (v2 >= 0 && moved[v2] ? 1 : 0);
        int totalCount = v2 >= 0 ? 3 : 2;
        float movedLift = movedCount > 0 ? MathF.Min(lift * totalCount / movedCount, 0.10f) : lift;
        float rimLift = MathF.Min(lift, 0.04f);

        AccumulateDisplacement(v0, moved[v0] ? movedLift : rimLift, surfNrm, liftDirSum, liftMax);
        AccumulateDisplacement(v1, moved[v1] ? movedLift : rimLift, surfNrm, liftDirSum, liftMax);
        if (v2 >= 0) AccumulateDisplacement(v2, moved[v2] ? movedLift : rimLift, surfNrm, liftDirSum, liftMax);
        return true;
    }

    /// <summary>
    /// Tucks hair-card triangles whose deformed edge midpoints or centroid bridge outward through a curved headgear plate or headband (such as a
    /// hachigane or flared/spike helmet rim), keeping exposed neck vertices outside the head surface.
    /// </summary>
    static void TuckShellBridgingTriangles(ref DeformState state, Vector3[] localOrig, Vector3[] clampedLocal, bool[] hit, uint[] tris, int[] inv, int nw)
    {
        var tuckDirSum = ArrayPool<Vector3>.Shared.Rent(nw);
        var tuckMax = ArrayPool<float>.Shared.Rent(nw);
        try
        {
            for (int pass = 0; pass < 2; pass++)
            {
                Array.Clear(tuckDirSum, 0, nw);
                Array.Clear(tuckMax, 0, nw);
                bool anyTuck = false;

                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    uint ia = tris[t], ib = tris[t + 1], ic = tris[t + 2];
                    if (ia >= (uint)inv.Length || ib >= (uint)inv.Length || ic >= (uint)inv.Length) continue;
                    int a = inv[ia], b = inv[ib], c = inv[ic];
                    if (!(hit[a] || hit[b] || hit[c])) continue;

                    anyTuck |= CheckMidpointShellTuck(ref state, (clampedLocal[a] + clampedLocal[b]) * 0.5f, a, b, -1, hit, tuckDirSum, tuckMax);
                    anyTuck |= CheckMidpointShellTuck(ref state, (clampedLocal[b] + clampedLocal[c]) * 0.5f, b, c, -1, hit, tuckDirSum, tuckMax);
                    anyTuck |= CheckMidpointShellTuck(ref state, (clampedLocal[c] + clampedLocal[a]) * 0.5f, c, a, -1, hit, tuckDirSum, tuckMax);
                    anyTuck |= CheckMidpointShellTuck(ref state, (clampedLocal[a] + clampedLocal[b] + clampedLocal[c]) * (1f / 3f),
                        a, b, c, hit, tuckDirSum, tuckMax);
                }

                if (!anyTuck) break;

                for (int i = 0; i < nw; i++)
                {
                    if (tuckMax[i] <= 0f) continue;
                    float lenSq = tuckDirSum[i].LengthSquared();
                    if (lenSq <= 1e-10f) continue;

                    var cand = clampedLocal[i] + tuckDirSum[i] * (tuckMax[i] / MathF.Sqrt(lenSq));
                    bool allowTuck = hit[i] && state.IsLocallyOccluded(clampedLocal[i]);
                    clampedLocal[i] = ClampToSkinFloor(ref state, i, localOrig[i], cand, allowTuck);
                }
            }
        }
        finally
        {
            ArrayPool<Vector3>.Shared.Return(tuckDirSum);
            ArrayPool<float>.Shared.Return(tuckMax);
        }
    }

    /// <summary>
    /// Tests one hair-card midpoint or centroid against the exact headgear shell and accumulates an inward radial tuck when the ribbon cuts through
    /// a plate or band.
    /// </summary>
    static bool CheckMidpointShellTuck(ref DeformState state, Vector3 curMid, int v0, int v1, int v2, bool[] hit, Vector3[] tuckDirSum,
        float[] tuckMax)
    {
        if (!state.ExceedsShell(curMid, RimMidpointClearance, out float hitDist, out float distFromSkull)) return false;
        if (distFromSkull < 1e-4f || !state.IsLocallyOccluded(curMid)) return false;

        float pen = distFromSkull - MathF.Max(0.25f, hitDist - RimMidpointClearance);
        float tuck = MathF.Min(pen + 0.01f, 0.18f);
        var inward = (state.Head.SkullCenter - curMid) / distFromSkull;

        AccumulateDisplacement(v0, hit[v0] ? tuck : MathF.Min(tuck * 0.65f, 0.15f), inward, tuckDirSum, tuckMax);
        AccumulateDisplacement(v1, hit[v1] ? tuck : MathF.Min(tuck * 0.65f, 0.15f), inward, tuckDirSum, tuckMax);
        if (v2 >= 0) AccumulateDisplacement(v2, hit[v2] ? tuck : MathF.Min(tuck * 0.65f, 0.15f), inward, tuckDirSum, tuckMax);
        return true;
    }

    /// <summary>
    /// Accumulates a weighted displacement direction and maximum magnitude on welded vertex <paramref name="v"/>.
    /// </summary>
    static void AccumulateDisplacement(int v, float amount, Vector3 dir, Vector3[] dirSum, float[] maxMag)
    {
        if (amount <= 0f) return;
        dirSum[v] += dir * amount;
        if (amount > maxMag[v]) maxMag[v] = amount;
    }

    #endregion

    #region Bone-weight conformity

    /// <summary>
    /// Euclidean distance from a <see cref="HeadgearKind.CrownOrHood"/> shell within which hair vertices lock 100% to the nearby headgear's bone
    /// weights (2.2 cm), preventing rim-adjacent strands from shearing through a helmet skirt during posture shifts or breathing.
    /// </summary>
    const float RimWeightLockDist = 0.22f;

    /// <summary>
    /// Outer Euclidean distance from a headgear shell at which proximity-based bone-weight conformity fades to zero (6.0 cm).
    /// </summary>
    const float RimWeightFadeDist = 0.60f;

    /// <summary>
    /// Edge-length exponential falloff for harmonic bone-weight feathering along hair strands exiting beneath a headgear rim (5.5 cm).
    /// </summary>
    const float WeightFeatherFalloff = 0.55f;

    /// <summary>
    /// Harmonic rest stiffness pulling feathered exterior hair vertices smoothly back toward their original skinning weights.
    /// </summary>
    const float WeightFeatherRest = 0.40f;

    /// <summary>
    /// Number of harmonic relaxation rings propagating headgear bone weights down connected strands past a rim.
    /// </summary>
    const int WeightFeatherRings = 4;

    /// <summary>
    /// Conforms <paramref name="boneAssignments"/> of hair vertices covered by or adjacent to a <see cref="HeadgearKind.CrownOrHood"/> shell to
    /// match the headgear's interpolated bone weights, smoothly feathering back to original weights along free hanging strands so multi-bone hairs
    /// deform in lockstep with helmets and draping coifs across animations and posture sliders.
    /// </summary>
    static void ConformBoneWeights(ref DeformState state, Vector3[] localPos, bool[] hit, int[] inv, int[][] adj,
        List<OgreBoneAssignment> boneAssignments, int vertexCount, int nw)
    {
        if (state.Sdf.Kind != HeadgearKind.CrownOrHood || !state.Sdf.HasShellSkin || boneAssignments.Count == 0) return;
        if (state.Sdf.SingleShellBone is { } hatBone && AllAssignmentsOnBone(boneAssignments, hatBone)) return;

        var locked = ArrayPool<bool>.Shared.Rent(nw);
        var blend = ArrayPool<float>.Shared.Rent(nw);
        var hatSkin = ArrayPool<VertexSkin>.Shared.Rent(nw);
        try
        {
            Array.Clear(locked, 0, nw);
            Array.Clear(blend, 0, nw);
            Array.Clear(hatSkin, 0, nw);

            if (!SeedShellWeights(ref state, localPos, hit, locked, blend, hatSkin, nw)) return;

            PropagateShellWeights(localPos, adj, locked, ref blend, ref hatSkin, nw);
            RewriteBoneAssignments(boneAssignments, vertexCount, inv, blend, hatSkin);
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(locked);
            ArrayPool<float>.Shared.Return(blend);
            ArrayPool<VertexSkin>.Shared.Return(hatSkin);
        }
    }

    /// <summary>
    /// Whether every positive weight in <paramref name="assignments"/> already belongs exclusively to <paramref name="bone"/>.
    /// </summary>
    static bool AllAssignmentsOnBone(List<OgreBoneAssignment> assignments, ushort bone)
    {
        for (int i = 0; i < assignments.Count; i++)
            if (assignments[i].Weight > 1e-5f && assignments[i].BoneIndex != bone) return false;

        return true;
    }

    /// <summary>
    /// Seeds per-welded-vertex headgear skinning weights and blend factors from radial shell coverage and Euclidean proximity to the shell.
    /// </summary>
    static bool SeedShellWeights(ref DeformState state, Vector3[] localPos, bool[] hit, bool[] locked, float[] blend, VertexSkin[] hatSkin, int nw)
    {
        bool any = false;
        for (int i = 0; i < nw; i++)
        {
            var p = localPos[i];
            bool covered = hit[i] || state.IsCoveredByShell(p);
            float maxDist = covered ? float.MaxValue : RimWeightFadeDist;
            if (!state.TrySampleClosestShellSkin(p, maxDist, out float dist, out var skin)) continue;

            if (covered || dist <= RimWeightLockDist)
            {
                locked[i] = true;
                blend[i] = 1f;
                hatSkin[i] = skin;
                any = true;
            }
            else if (dist < RimWeightFadeDist)
            {
                float t = 1f - (dist - RimWeightLockDist) / (RimWeightFadeDist - RimWeightLockDist);
                blend[i] = t * t * (3f - 2f * t);
                hatSkin[i] = skin;
                any = true;
            }
        }

        return any;
    }

    /// <summary>
    /// Propagates headgear bone-weight blends along connected welded edges for <see cref="WeightFeatherRings"/> rings so strands exiting a rim
    /// transition smoothly back to their natural spine/neck skinning.
    /// </summary>
    static void PropagateShellWeights(Vector3[] localPos, int[][] adj, bool[] locked, ref float[] blend, ref VertexSkin[] hatSkin, int nw)
    {
        var nextBlend = ArrayPool<float>.Shared.Rent(nw);
        var nextSkin = ArrayPool<VertexSkin>.Shared.Rent(nw);
        try
        {
            Span<(ushort Bone, float Weight)> acc = stackalloc (ushort, float)[32];

            for (int ring = 0; ring < WeightFeatherRings; ring++)
            {
                Array.Copy(blend, nextBlend, nw);
                Array.Copy(hatSkin, nextSkin, nw);
                bool anyChange = false;

                for (int i = 0; i < nw; i++)
                {
                    if (locked[i]) continue;
                    var nb = adj[i];
                    if (nb.Length == 0) continue;

                    float wSum = 0f, bSum = 0f;
                    int accCount = 0;
                    for (int k = 0; k < nb.Length; k++)
                    {
                        int j = nb[k];
                        float edge = Vector3.Distance(localPos[i], localPos[j]);
                        float w = MathF.Exp(-edge / WeightFeatherFalloff);
                        wSum += w;

                        if (blend[j] <= 1e-4f || hatSkin[j].IsEmpty) continue;
                        bSum += blend[j] * w;
                        hatSkin[j].AddTo(acc, ref accCount, blend[j] * w);
                    }

                    if (bSum <= 1e-5f) continue;

                    float prop = bSum / (wSum + WeightFeatherRest);
                    if (prop <= nextBlend[i] + 1e-4f) continue;

                    nextBlend[i] = prop;
                    if (nextSkin[i].IsEmpty && accCount > 0) nextSkin[i] = VertexSkin.FromAccumulated(acc, accCount);
                    anyChange = true;
                }

                (blend, nextBlend) = (nextBlend, blend);
                (hatSkin, nextSkin) = (nextSkin, hatSkin);
                if (!anyChange) break;
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(nextBlend);
            ArrayPool<VertexSkin>.Shared.Return(nextSkin);
        }
    }

    /// <summary>
    /// Rewrites <paramref name="boneAssignments"/> for vertices with positive conformity blend while copying untouched exterior vertices verbatim.
    /// </summary>
    static void RewriteBoneAssignments(List<OgreBoneAssignment> boneAssignments, int vertexCount, int[] inv, float[] blend, VertexSkin[] hatSkin)
    {
        int existingCount = boneAssignments.Count;
        var origSkins = ArrayPool<VertexSkin>.Shared.Rent(vertexCount);
        var existing = ArrayPool<OgreBoneAssignment>.Shared.Rent(existingCount);
        try
        {
            VertexSkin.FillFromAssignments(origSkins.AsSpan(0, vertexCount), boneAssignments);
            boneAssignments.CopyTo(existing);
            boneAssignments.Clear();

            for (int i = 0; i < existingCount; i++)
            {
                var a = existing[i];
                if (a.VertexIndex >= (uint)vertexCount)
                {
                    boneAssignments.Add(a);
                    continue;
                }

                int wi = inv[a.VertexIndex];
                if (blend[wi] <= 1e-4f || hatSkin[wi].IsEmpty) boneAssignments.Add(a);
            }

            for (int v = 0; v < vertexCount; v++)
            {
                int wi = inv[v];
                float alpha = blend[wi];
                if (alpha <= 1e-4f || hatSkin[wi].IsEmpty || origSkins[v].IsEmpty) continue;

                var blended = VertexSkin.Blend(origSkins[v], hatSkin[wi], alpha);
                blended.WriteAssignments(boneAssignments, (uint)v);
            }
        }
        finally
        {
            ArrayPool<VertexSkin>.Shared.Return(origSkins);
            ArrayPool<OgreBoneAssignment>.Shared.Return(existing);
        }
    }

    #endregion

    #region Shading and normals

    /// <summary>
    /// Writes deformed model-space positions back into <paramref name="posBuf"/>, populates <paramref name="vertexAo"/>, and blends moved vertex
    /// normals toward the outward skull direction.
    /// </summary>
    static int WriteBlockResult(OgreVertexData data, byte[] posBuf, int posStride, int posOffset, Vector3[] orig, Vector3[] localOrig,
        Vector3[] clampedLocal, int[] inv, HeadgearKind kind, HeadBounds head, float[] vertexAo, int nw)
    {
        var wOut = ArrayPool<Vector3>.Shared.Rent(nw);
        var wAo = ArrayPool<float>.Shared.Rent(nw);
        var wBlend = ArrayPool<float>.Shared.Rent(nw);
        try
        {
            for (int i = 0; i < nw; i++)
            {
                var p = clampedLocal[i];
                wOut[i] = p + head.Origin;

                float movedDist = Vector3.Distance(p, localOrig[i]);
                wBlend[i] = Math.Clamp(movedDist / 0.60f, 0f, 0.65f);
                wAo[i] = ComputeInteriorAo(movedDist, kind);
            }

            int movedCount = OgreMeshArmourFit.WriteMovedPositions(posBuf, posStride, posOffset, orig, wOut, inv);
            if (movedCount == 0) return 0;

            for (int i = 0; i < vertexAo.Length; i++) vertexAo[i] = wAo[inv[i]];
            BlendNormals(data, wOut, wBlend, inv, head.Origin + head.SkullCenter);
            return movedCount;
        }
        finally
        {
            ArrayPool<Vector3>.Shared.Return(wOut);
            ArrayPool<float>.Shared.Return(wAo);
            ArrayPool<float>.Shared.Return(wBlend);
        }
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
        if (vb.VertexSize < nEl.Offset + 12 || vb.Data.Length < (long)data.VertexCount * vb.VertexSize) return;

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
            if (!(outLenSq > 1e-8f)) continue;

            var blended = Vector3.Lerp(origN, outDir / MathF.Sqrt(outLenSq), blend);
            float lenSq = blended.LengthSquared();
            if (!(lenSq > 1e-8f)) continue;

            var unit = blended / MathF.Sqrt(lenSq);
            MemoryMarshal.Write(span, in unit);
        }
    }

    #endregion
}
