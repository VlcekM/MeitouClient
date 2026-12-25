using System.Numerics;

namespace Meitou.Data.Ogre;

/// <summary>
/// Classifies a headgear <see cref="OgreMesh"/> in <c>Head</c>-bone local space and builds its cached 40×40×40 <see cref="HeadgearSdf"/> grid.
/// </summary>
public static class HeadgearSdfBuilder
{
    #region Constants

    /// <summary>
    /// Safety clearance inset beneath a crown, hat or hood inner shell (1.0 cm in Kenshi units where 1 unit = 10 cm).
    /// </summary>
    public const float DefaultCrownMargin = 0.10f;

    /// <summary>
    /// Lighter clearance margin for face/eye accessories (0.8 cm) so straps clear hair without flattening the hairline.
    /// </summary>
    public const float DefaultAccessoryMargin = 0.08f;

    /// <summary>
    /// Maximum ray reach from the skull centre when classifying headgear coverage or checking shell occlusion, in model units.
    /// </summary>
    internal const float RayReach = 4.2f;

    /// <summary>
    /// Half-extent cap around <see cref="HeadBounds.SkullCenter"/> for the SDF bounding box so wide outer hat brims do not dilute voxel precision
    /// around the brow rim and cranium.
    /// </summary>
    static readonly Vector3 GridHalfExtentCap = new(2.2f, 2.2f, 2.2f);

    /// <summary>
    /// Deterministic Fibonacci-sphere directions for headgear angular coverage classification.
    /// </summary>
    static readonly Vector3[] ClassificationRays = BuildFibonacciDirections(192);

    #endregion

    #region Entry points

    /// <summary>
    /// Classifies <paramref name="headgear"/> against <paramref name="head"/> and builds its 40×40×40 <see cref="HeadgearSdf"/> in
    /// <c>Head</c>-bone local space; returns null when the mesh has no drawable triangles.
    /// </summary>
    public static HeadgearSdf? Build(OgreMesh headgear, HeadBounds head, float? marginOverride = null)
    {
        var tris = ReadHeadLocalTriangles(headgear, head.Origin, out var meshMin, out var meshMax, out var shellSkin, out var singleBone);
        if (tris.Length < 3) return null;

        var accel = new TriangleGrid(tris, meshMin, meshMax);
        var kind = Classify(accel, head, meshMax.Y);
        if (kind == HeadgearKind.FullEnclosure) return new HeadgearSdf(HeadgearKind.FullEnclosure, head.SkullCenter);

        float margin = marginOverride ?? (kind == HeadgearKind.FaceAccessory ? DefaultAccessoryMargin : DefaultCrownMargin);
        var pad = new Vector3(margin + 0.65f);
        var capMin = head.SkullCenter - GridHalfExtentCap;
        var capMax = head.SkullCenter + GridHalfExtentCap;
        var gridMin = Vector3.Max(meshMin - pad, capMin);
        var gridMax = Vector3.Min(meshMax + pad, capMax);

        // Ensure a valid volume even if an accessory sits slightly beyond the default cap on one side.
        if (gridMax.X <= gridMin.X + 0.2f || gridMax.Y <= gridMin.Y + 0.2f || gridMax.Z <= gridMin.Z + 0.2f)
        {
            gridMin = meshMin - pad;
            gridMax = meshMax + pad;
        }

        var grid = Voxelize(accel, gridMin, gridMax, head.SkullCenter, margin);
        return new HeadgearSdf(kind, gridMin, gridMax, head.SkullCenter, margin, grid, accel, shellSkin, singleBone);
    }

    #endregion

    #region Classification

    /// <summary>
    /// Classifies headgear by casting <see cref="ClassificationRays"/> from <paramref name="head"/>'s skull centre into three orthogonal anatomical
    /// zones: upper cranium, lower face (mouth/chin/jaw below goggles and brims), and rear/lower occiput. Only headgear covering all three zones
    /// classifies as <see cref="HeadgearKind.FullEnclosure"/>.
    /// </summary>
    static HeadgearKind Classify(TriangleGrid accel, HeadBounds head, float meshMaxY)
    {
        int upperTotal = 0, upperHits = 0;
        int lowerFaceTotal = 0, lowerFaceHits = 0;
        int backSidesTotal = 0, backSidesHits = 0;
        float faceReach = head.SkullRadii.Z + 0.85f;
        float backReach = head.SkullRadii.Z + 0.95f;
        var stamps = new int[accel.TriangleCount];
        int stamp = 0;

        for (int i = 0; i < ClassificationRays.Length; i++)
        {
            var dir = ClassificationRays[i];
            bool upper = dir.Y > 0.18f;
            bool lowerFace = dir.Z >= 0.55f && dir.Y >= -0.58f && dir.Y <= -0.14f;
            bool backSides = dir.Z <= -0.20f && dir.Y >= -0.28f && dir.Y <= 0.30f;
            if (!upper && !lowerFace && !backSides) continue;

            if (upper)
            {
                upperTotal++;
                if (accel.NearestRayHit(head.SkullCenter, dir, RayReach, stamps, ref stamp) < RayReach) upperHits++;
            }

            if (lowerFace)
            {
                lowerFaceTotal++;
                if (accel.NearestRayHit(head.SkullCenter, dir, faceReach, stamps, ref stamp) < faceReach) lowerFaceHits++;
            }

            if (backSides)
            {
                backSidesTotal++;
                if (accel.NearestRayHit(head.SkullCenter, dir, backReach, stamps, ref stamp) < backReach) backSidesHits++;
            }
        }

        float upperCov = upperTotal > 0 ? (float)upperHits / upperTotal : 0f;
        float lowerFaceCov = lowerFaceTotal > 0 ? (float)lowerFaceHits / lowerFaceTotal : 0f;
        float backSidesCov = backSidesTotal > 0 ? (float)backSidesHits / backSidesTotal : 0f;

        if (upperCov >= 0.65f && lowerFaceCov >= 0.60f && backSidesCov >= 0.60f) return HeadgearKind.FullEnclosure;
        if (upperCov >= 0.15f || (meshMaxY > head.EarLevel + 0.35f && upperCov >= 0.08f)) return HeadgearKind.CrownOrHood;
        return HeadgearKind.FaceAccessory;
    }

    /// <summary>
    /// Uniformly distributed unit vectors on the unit sphere (Fibonacci lattice).
    /// </summary>
    static Vector3[] BuildFibonacciDirections(int count)
    {
        var dirs = new Vector3[count];
        float goldenAngle = MathF.PI * (3f - MathF.Sqrt(5f));
        for (int i = 0; i < count; i++)
        {
            float y = 1f - (i + 0.5f) * (2f / count);
            float r = MathF.Sqrt(Math.Max(0f, 1f - y * y));
            float theta = goldenAngle * i;
            dirs[i] = new Vector3(MathF.Cos(theta) * r, y, MathF.Sin(theta) * r);
        }

        return dirs;
    }

    #endregion

    #region Voxelization

    /// <summary>
    /// Evaluates the 40×40×40 signed distance grid over [<paramref name="gridMin"/>, <paramref name="gridMax"/>]: voxels on or beyond the headgear
    /// shell along rays from <paramref name="skullCenter"/> are strictly negative; voxels beneath the shell subtract <paramref name="margin"/>;
    /// voxels in open air outside openings stay positive.
    /// </summary>
    static float[] Voxelize(TriangleGrid accel, Vector3 gridMin, Vector3 gridMax, Vector3 skullCenter, float margin)
    {
        const int n = HeadgearSdf.Resolution;
        var grid = new float[n * n * n];
        var step = (gridMax - gridMin) / (n - 1);
        var options = new ParallelOptions
        {
            TaskScheduler = TaskScheduler.Default,
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
        };

        Parallel.For(0, n, options, () => (Stamps: new int[accel.TriangleCount], Stamp: 0), (z, _, scratch) =>
        {
            float pz = gridMin.Z + z * step.Z;
            int zOff = z * n * n;
            var stamps = scratch.Stamps;
            int stamp = scratch.Stamp;

            for (int y = 0; y < n; y++)
            {
                float py = gridMin.Y + y * step.Y;
                int yOff = zOff + y * n;
                for (int x = 0; x < n; x++)
                {
                    var q = new Vector3(gridMin.X + x * step.X, py, pz);
                    float unsignedDist = accel.NearestDistance(q, stamps, ref stamp, RayReach);

                    var fromSkull = q - skullCenter;
                    float distFromSkull = fromSkull.Length();
                    if (distFromSkull < 1e-4f)
                    {
                        grid[yOff + x] = MathF.Max(unsignedDist - margin, 0f);
                        continue;
                    }

                    var dir = fromSkull / distFromSkull;
                    float hitDist = accel.NearestRayHit(skullCenter, dir, RayReach, stamps, ref stamp);
                    if (hitDist <= distFromSkull)
                    {
                        // Voxel is on or past the hat shell (poking out through the crown/brim): strictly negative.
                        grid[yOff + x] = -unsignedDist - margin;
                    }
                    else if (hitDist < RayReach)
                    {
                        // Voxel sits inside the cavity beneath the hat: enforce inner safety clearance margin.
                        grid[yOff + x] = unsignedDist - margin;
                    }
                    else
                    {
                        // Open air outside face/neck openings (bangs, sideburns, hanging ponytails): safe positive distance.
                        grid[yOff + x] = unsignedDist;
                    }
                }
            }

            return (stamps, stamp);
        }, _ => { });

        return grid;
    }

    #endregion

    #region Geometry extraction

    /// <summary>
    /// Thread-local corner and skin scratch lists reused by <see cref="ReadHeadLocalTriangles"/>.
    /// </summary>
    [ThreadStatic]
    static (List<Vector3> Corners, List<VertexSkin> Skins)? s_triangleScratch;

    /// <summary>
    /// Flattens <paramref name="mesh"/>'s drawable triangles into <paramref name="headOrigin"/>-local space (3 vertices per triangle), extracting
    /// optional per-corner bone skinning (<paramref name="shellSkin"/>, or <paramref name="singleBone"/> when every skinned vertex uses one bone).
    /// </summary>
    static Vector3[] ReadHeadLocalTriangles(OgreMesh mesh, Vector3 headOrigin, out Vector3 min, out Vector3 max, out VertexSkin[]? shellSkin,
        out ushort? singleBone)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);
        var scratch = s_triangleScratch ??= ([], []);
        var corners = scratch.Corners;
        var cornerSkins = scratch.Skins;
        corners.Clear();
        cornerSkins.Clear();
        bool anySkinned = false;
        bool uniformSingle = true;
        ushort firstBone = 0;

        try
        {
            foreach (var (data, tris, assigns) in OgreMeshArmourFit.SkinnedGeometryBlocks(mesh))
            {
                int vcount = (int)data.VertexCount;
                if (vcount == 0) continue;

                var posBuf = System.Buffers.ArrayPool<Vector3>.Shared.Rent(vcount);
                VertexSkin[]? skinBuf = null;
                try
                {
                    var positions = posBuf.AsSpan(0, vcount);
                    if (!data.ReadPositions(positions)) continue;

                    if (assigns.Count > 0)
                    {
                        skinBuf = System.Buffers.ArrayPool<VertexSkin>.Shared.Rent(vcount);
                        VertexSkin.FillFromAssignments(skinBuf.AsSpan(0, vcount), assigns);
                    }

                    corners.EnsureCapacity(corners.Count + tris.Length);
                    cornerSkins.EnsureCapacity(cornerSkins.Count + tris.Length);
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        uint ia = tris[i], ib = tris[i + 1], ic = tris[i + 2];
                        if (ia >= (uint)vcount || ib >= (uint)vcount || ic >= (uint)vcount) continue;

                        var a = positions[(int)ia] - headOrigin;
                        var b = positions[(int)ib] - headOrigin;
                        var c = positions[(int)ic] - headOrigin;
                        if (!(Vector3.Cross(b - a, c - a).LengthSquared() > 1e-12f)) continue;

                        corners.Add(a);
                        corners.Add(b);
                        corners.Add(c);
                        min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
                        max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));

                        var sa = skinBuf is not null ? skinBuf[(int)ia] : default;
                        var sb = skinBuf is not null ? skinBuf[(int)ib] : default;
                        var sc = skinBuf is not null ? skinBuf[(int)ic] : default;
                        cornerSkins.Add(sa);
                        cornerSkins.Add(sb);
                        cornerSkins.Add(sc);

                        TrackSingleBone(sa, ref anySkinned, ref uniformSingle, ref firstBone);
                        TrackSingleBone(sb, ref anySkinned, ref uniformSingle, ref firstBone);
                        TrackSingleBone(sc, ref anySkinned, ref uniformSingle, ref firstBone);
                    }
                }
                finally
                {
                    System.Buffers.ArrayPool<Vector3>.Shared.Return(posBuf);
                    if (skinBuf is not null) System.Buffers.ArrayPool<VertexSkin>.Shared.Return(skinBuf);
                }
            }

            if (!anySkinned)
            {
                shellSkin = null;
                singleBone = null;
            }
            else if (uniformSingle)
            {
                shellSkin = null;
                singleBone = firstBone;
            }
            else
            {
                shellSkin = [.. cornerSkins];
                singleBone = null;
            }

            return [.. corners];
        }
        finally
        {
            corners.Clear();
            cornerSkins.Clear();
        }
    }

    /// <summary>
    /// Updates single-bone tracking state across headgear triangle corners so rigid single-bone helmets avoid storing a per-corner skin array.
    /// </summary>
    static void TrackSingleBone(in VertexSkin skin, ref bool anySkinned, ref bool uniformSingle, ref ushort firstBone)
    {
        if (skin.IsEmpty) return;

        if (!anySkinned)
        {
            anySkinned = true;
            firstBone = skin.B0;
            if (!skin.IsSingleBone(firstBone)) uniformSingle = false;
            return;
        }

        if (uniformSingle && !skin.IsSingleBone(firstBone)) uniformSingle = false;
    }

    #endregion
}
