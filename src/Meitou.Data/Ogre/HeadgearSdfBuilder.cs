using System.Numerics;
using Meitou.Data.Characters;

namespace Meitou.Data.Ogre;

/// <summary>
/// Heuristic classification of a headgear mesh relative to the wearer's head in bind pose: decides whether hair is hidden as in vanilla or fitted
/// procedurally inside the headgear's signed distance field.
/// </summary>
public enum HeadgearKind
{
    /// <summary>
    /// Covers both the upper cranium and the lower face/jaw (full helmets, masks, tagelmusts): hides hair completely (vanilla behaviour).
    /// </summary>
    FullEnclosure,

    /// <summary>
    /// Overlaps the upper cranium while leaving the face or neck open (hats, crowns, hoods, bandanas): compresses intersecting hair inside the SDF.
    /// </summary>
    CrownOrHood,

    /// <summary>
    /// Sits around the eyes, nose or mouth without enclosing the upper cranium (goggles, eyepatches, dust masks): keeps full hair visible with
    /// gentle localized clearance.
    /// </summary>
    FaceAccessory,
}

/// <summary>
/// Bind-pose head frame and inner skull collider in <c>Head</c>-bone local space (<c>p_local = p_model - Origin</c>, Y up, +Z front, 1 unit = 10 cm).
/// </summary>
/// <param name="Origin"><c>Bip01 Head</c> bind position in model space.</param>
/// <param name="SkullCenter">Centre of the inner skull ellipsoid in head-local space.</param>
/// <param name="SkullRadii">Semi-axes of the inner skull ellipsoid in head-local space.</param>
/// <param name="MinY">Lowest head vertex height in head-local space.</param>
/// <param name="MaxY">Highest head vertex height in head-local space.</param>
public readonly record struct HeadBounds(Vector3 Origin, Vector3 SkullCenter, Vector3 SkullRadii, float MinY, float MaxY)
{
    /// <summary>
    /// Approximate ear height separating the upper cranium from the jaw and face.
    /// </summary>
    public float EarLevel => MinY + 0.45f * (MaxY - MinY);

    /// <summary>
    /// Anatomical fallback for a human head when a body mesh has too few head-weighted vertices.
    /// </summary>
    public static HeadBounds Default(Vector3 headOrigin) =>
        new(headOrigin, new Vector3(0f, 0.90f, 0.10f), new Vector3(0.78f, 1.02f, 0.92f), -0.25f, 2.05f);

    /// <summary>
    /// Fits <see cref="HeadBounds"/> from <paramref name="body"/>'s head-weighted vertices in <paramref name="headOrigin"/>-local space, applying
    /// any matching <paramref name="poseWeights"/> morph deltas so character-creator head morphs shape the inner skull collider.
    /// </summary>
    public static HeadBounds FromBody(OgreMesh body, Vector3 headOrigin, Func<ushort, bool>? isHeadBone,
        IReadOnlyDictionary<string, float>? poseWeights = null)
    {
        var pts = CollectHeadVertices(body, headOrigin, isHeadBone, poseWeights);
        if (pts.Count < 8) return Default(headOrigin);

        var xs = new float[pts.Count];
        var ys = new float[pts.Count];
        var zs = new float[pts.Count];
        for (int i = 0; i < pts.Count; i++) (xs[i], ys[i], zs[i]) = (pts[i].X, pts[i].Y, pts[i].Z);

        Array.Sort(xs);
        Array.Sort(ys);
        Array.Sort(zs);

        // Trim the extreme 4% tails so neck-seam skirts or tall horns do not inflate the cranium ellipsoid.
        float loX = Percentile(xs, 0.04f), hiX = Percentile(xs, 0.96f);
        float loY = Percentile(ys, 0.04f), hiY = Percentile(ys, 0.96f);
        float loZ = Percentile(zs, 0.04f), hiZ = Percentile(zs, 0.96f);
        var center = new Vector3((loX + hiX) * 0.5f, (loY + hiY) * 0.5f, (loZ + hiZ) * 0.5f);
        var radii = new Vector3(
            Math.Clamp((hiX - loX) * 0.48f + 0.02f, 0.45f, 1.6f),
            Math.Clamp((hiY - loY) * 0.48f + 0.02f, 0.55f, 1.8f),
            Math.Clamp((hiZ - loZ) * 0.48f + 0.02f, 0.45f, 1.7f));
        return new HeadBounds(headOrigin, center, radii, loY, hiY);
    }

    /// <summary>
    /// Head-local vertices of <paramref name="body"/> weighted to a head bone (or above <paramref name="headOrigin"/> when unskinned), with any
    /// <paramref name="poseWeights"/> pose offsets applied.
    /// </summary>
    static List<Vector3> CollectHeadVertices(OgreMesh body, Vector3 headOrigin, Func<ushort, bool>? isHeadBone,
        IReadOnlyDictionary<string, float>? poseWeights)
    {
        var pts = new List<Vector3>();
        if (body.SharedVertexData?.ReadPositions() is { } shared && body.SubMeshes.Any(s => s.UseSharedVertices))
        {
            ApplyPoses(shared, body.Poses, target: 0, poseWeights);
            AddHeadPoints(pts, shared, body.BoneAssignments, headOrigin, isHeadBone);
        }

        for (int s = 0; s < body.SubMeshes.Count; s++)
        {
            var sub = body.SubMeshes[s];
            if (sub.UseSharedVertices || sub.VertexData?.ReadPositions() is not { } own) continue;
            ApplyPoses(own, body.Poses, target: s + 1, poseWeights);
            AddHeadPoints(pts, own, sub.BoneAssignments, headOrigin, isHeadBone);
        }

        return pts;
    }

    /// <summary>
    /// Adds weighted Ogre pose deltas targeting <paramref name="target"/> into <paramref name="positions"/>.
    /// </summary>
    internal static void ApplyPoses(Vector3[] positions, List<OgrePose> poses, int target, IReadOnlyDictionary<string, float>? poseWeights)
    {
        if (poseWeights is null || poseWeights.Count == 0 || poses.Count == 0) return;

        foreach (var pose in poses)
        {
            if (pose.Target != target) continue;
            if (!poseWeights.TryGetValue(pose.Name, out float stored)) continue;
            if (CharacterShape.BakeWeight(pose.Name, stored, cutHorns: false) is not { } weight) continue;

            foreach (var v in pose.Vertices)
                if (v.Index < positions.Length) positions[v.Index] += v.Offset * weight;
        }
    }

    /// <summary>
    /// Filters <paramref name="positions"/> to vertices whose strongest bone satisfies <paramref name="isHeadBone"/> (or vertices near/above the
    /// head origin when unweighted) and translates them into <paramref name="headOrigin"/>-local space.
    /// </summary>
    static void AddHeadPoints(List<Vector3> into, Vector3[] positions, List<OgreBoneAssignment> weights, Vector3 headOrigin,
        Func<ushort, bool>? isHeadBone)
    {
        if (isHeadBone is null || weights.Count == 0)
        {
            for (int i = 0; i < positions.Length; i++)
                if (positions[i].Y >= headOrigin.Y - 0.4f) into.Add(positions[i] - headOrigin);
            return;
        }

        var strongest = new (ushort Bone, float Weight)[positions.Length];
        Array.Fill(strongest, (ushort.MaxValue, -1f));
        foreach (var a in weights)
        {
            if (a.VertexIndex < positions.Length && a.Weight > strongest[a.VertexIndex].Weight)
                strongest[a.VertexIndex] = (a.BoneIndex, a.Weight);
        }

        for (int i = 0; i < positions.Length; i++)
            if (strongest[i].Weight > 0f && isHeadBone(strongest[i].Bone)) into.Add(positions[i] - headOrigin);
    }

    /// <summary>
    /// Linearly interpolated percentile of sorted <paramref name="sorted"/> in [0, 1].
    /// </summary>
    static float Percentile(float[] sorted, float p)
    {
        float f = Math.Clamp(p, 0f, 1f) * (sorted.Length - 1);
        int i = (int)f;
        int j = Math.Min(i + 1, sorted.Length - 1);
        return sorted[i] + (sorted[j] - sorted[i]) * (f - i);
    }
}

/// <summary>
/// Exact morphed head/upper-neck triangle surface of a body mesh in <c>Head</c>-bone local space, used by <see cref="HairDeformer"/> to clamp
/// compressed hair cleanly outside the actual forehead, brow, temples and skull skin.
/// </summary>
public sealed class HeadSurface
{
    #region Data

    /// <summary>
    /// Spatial acceleration grid over the head/upper-neck triangles in head-local space.
    /// </summary>
    readonly HeadgearSdfBuilder.TriangleGrid _grid;

    /// <summary>
    /// Flattened smooth outward vertex normals (3 per triangle, matching the triangle corners in <see cref="_grid"/>).
    /// </summary>
    readonly Vector3[] _normals;

    /// <summary>
    /// Number of indexed head triangles.
    /// </summary>
    public int TriangleCount => _grid.TriangleCount;

    /// <summary>
    /// Stores the accelerated morphed head surface.
    /// </summary>
    HeadSurface(HeadgearSdfBuilder.TriangleGrid grid, Vector3[] normals) => (_grid, _normals) = (grid, normals);

    #endregion

    #region Construction and queries

    /// <summary>
    /// Extracts the head and upper-neck triangles of <paramref name="body"/> in <paramref name="headOrigin"/>-local space, applying any matching
    /// <paramref name="poseWeights"/> morph deltas. Returns null when no head triangles are found.
    /// </summary>
    public static HeadSurface? FromBody(OgreMesh body, Vector3 headOrigin, Func<ushort, bool>? isHeadBone,
        IReadOnlyDictionary<string, float>? poseWeights = null, Vector3? skullCenterHint = null)
    {
        var tris = new List<Vector3>();
        var norms = new List<Vector3>();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var centerHint = skullCenterHint ?? new Vector3(0f, 0.90f, 0.10f);

        if (body.SharedVertexData is { VertexCount: > 0 } shared && body.SubMeshes.Any(s => s.UseSharedVertices))
        {
            var sharedIdx = new List<uint>();
            foreach (var sub in body.SubMeshes)
                if (sub.UseSharedVertices) sharedIdx.AddRange(TriangulateSub(sub));
            AddHeadTriangles(shared, sharedIdx, body.BoneAssignments, body.Poses, target: 0, headOrigin, isHeadBone, poseWeights, centerHint,
                tris, norms, ref min, ref max);
        }

        for (int s = 0; s < body.SubMeshes.Count; s++)
        {
            var sub = body.SubMeshes[s];
            if (sub.UseSharedVertices || sub.VertexData is not { VertexCount: > 0 } own) continue;
            AddHeadTriangles(own, TriangulateSub(sub), sub.BoneAssignments, body.Poses, target: s + 1, headOrigin, isHeadBone, poseWeights,
                centerHint, tris, norms, ref min, ref max);
        }

        if (tris.Count < 3) return null;
        return new HeadSurface(new HeadgearSdfBuilder.TriangleGrid([.. tris], min, max), [.. norms]);
    }

    /// <summary>
    /// Allocates a reusable per-thread scratch stamp array for <see cref="SignedDepth(Vector3, int[], ref int, out Vector3, out Vector3)"/>.
    /// </summary>
    public int[] CreateScratch() => new int[_grid.TriangleCount];

    /// <summary>
    /// Signed distance from <paramref name="p"/> to the closest morphed head triangle along its interpolated outward normal (positive outside the
    /// skin, negative inside the head).
    /// </summary>
    public float SignedDepth(Vector3 p, int[] stamps, ref int stamp, out Vector3 closestPoint, out Vector3 outwardNormal)
    {
        int tri = _grid.ClosestPoint(p, stamps, ref stamp, out closestPoint, out var bary);
        if (tri < 0)
        {
            outwardNormal = Vector3.UnitY;
            return 1f;
        }

        var n = _normals[tri * 3] * bary.X + _normals[tri * 3 + 1] * bary.Y + _normals[tri * 3 + 2] * bary.Z;
        float lenSq = n.LengthSquared();
        outwardNormal = lenSq > 1e-8f ? n / MathF.Sqrt(lenSq) : Vector3.UnitY;
        return Vector3.Dot(p - closestPoint, outwardNormal);
    }

    /// <summary>
    /// Adds morphed head/upper-neck triangles and outward vertex normals from one vertex block into <paramref name="tris"/> and
    /// <paramref name="norms"/>.
    /// </summary>
    static void AddHeadTriangles(OgreVertexData data, IReadOnlyList<uint> indices, List<OgreBoneAssignment> weights, List<OgrePose> poses,
        int target, Vector3 headOrigin, Func<ushort, bool>? isHeadBone, IReadOnlyDictionary<string, float>? poseWeights, Vector3 centerHint,
        List<Vector3> tris, List<Vector3> norms, ref Vector3 min, ref Vector3 max)
    {
        if (indices.Count < 3 || data.ReadPositions() is not { } positions) return;

        HeadBounds.ApplyPoses(positions, poses, target, poseWeights);
        var vertNormals = ReadVertexNormals(data, positions.Length);
        var isHead = MarkHeadVertices(positions, weights, headOrigin, isHeadBone);

        for (int i = 0; i + 2 < indices.Count; i += 3)
        {
            uint ia = indices[i], ib = indices[i + 1], ic = indices[i + 2];
            if (ia >= positions.Length || ib >= positions.Length || ic >= positions.Length) continue;
            if (!(isHead[ia] || isHead[ib] || isHead[ic])) continue;

            var a = positions[ia] - headOrigin;
            var b = positions[ib] - headOrigin;
            var c = positions[ic] - headOrigin;
            var face = Vector3.Cross(b - a, c - a);
            float faceLenSq = face.LengthSquared();
            if (faceLenSq < 1e-12f) continue;

            var faceN = face / MathF.Sqrt(faceLenSq);
            var mid = (a + b + c) * (1f / 3f);
            if (Vector3.Dot(faceN, mid - centerHint) < 0f) faceN = -faceN;

            var na = vertNormals is not null ? AlignNormal(vertNormals[ia], faceN) : faceN;
            var nb = vertNormals is not null ? AlignNormal(vertNormals[ib], faceN) : faceN;
            var nc = vertNormals is not null ? AlignNormal(vertNormals[ic], faceN) : faceN;

            tris.Add(a);
            tris.Add(b);
            tris.Add(c);
            norms.Add(na);
            norms.Add(nb);
            norms.Add(nc);
            min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
            max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
        }
    }

    /// <summary>
    /// Marks vertices belonging to the head or upper-neck band (head bones, or within 1.0 unit below <paramref name="headOrigin"/>).
    /// </summary>
    static bool[] MarkHeadVertices(Vector3[] positions, List<OgreBoneAssignment> weights, Vector3 headOrigin, Func<ushort, bool>? isHeadBone)
    {
        var mark = new bool[positions.Length];
        if (isHeadBone is not null && weights.Count > 0)
        {
            var strongest = new (ushort Bone, float Weight)[positions.Length];
            Array.Fill(strongest, (ushort.MaxValue, -1f));
            foreach (var a in weights)
            {
                if (a.VertexIndex < positions.Length && a.Weight > strongest[a.VertexIndex].Weight)
                    strongest[a.VertexIndex] = (a.BoneIndex, a.Weight);
            }

            for (int i = 0; i < positions.Length; i++)
                mark[i] = (strongest[i].Weight > 0f && isHeadBone(strongest[i].Bone)) || positions[i].Y >= headOrigin.Y - 0.8f;
            return mark;
        }

        for (int i = 0; i < positions.Length; i++) mark[i] = positions[i].Y >= headOrigin.Y - 1.0f;
        return mark;
    }

    /// <summary>
    /// Reads unit vertex normals from <paramref name="data"/>, or null when no normal element exists.
    /// </summary>
    static Vector3[]? ReadVertexNormals(OgreVertexData data, int count)
    {
        var el = data.Find(OgreVertexSemantic.Normal);
        if (el is null) return null;
        int nc = el.Type.ComponentCount();
        if (nc < 3) return null;

        var raw = data.ReadFloats(el);
        var result = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            var n = new Vector3(raw[i * nc], raw[i * nc + 1], raw[i * nc + 2]);
            float lenSq = n.LengthSquared();
            result[i] = lenSq > 1e-8f ? n / MathF.Sqrt(lenSq) : Vector3.Zero;
        }

        return result;
    }

    /// <summary>
    /// Returns <paramref name="vertexNormal"/> if valid and consistent with <paramref name="faceNormal"/>, else <paramref name="faceNormal"/>.
    /// </summary>
    static Vector3 AlignNormal(Vector3 vertexNormal, Vector3 faceNormal)
    {
        if (vertexNormal.LengthSquared() < 1e-6f) return faceNormal;
        return Vector3.Dot(vertexNormal, faceNormal) < -0.25f ? -vertexNormal : vertexNormal;
    }

    /// <summary>
    /// Submesh triangle list via <see cref="OgreMeshArmourFit.GeometryBlocks"/> semantics (list, strip or fan).
    /// </summary>
    static uint[] TriangulateSub(OgreSubMesh sub)
    {
        var src = sub.Indices.Indices;
        if (src.Length < 3) return [];
        if (sub.Operation == OgreOperationType.TriangleList) return src;
        if (sub.Operation == OgreOperationType.TriangleStrip)
        {
            var list = new List<uint>((src.Length - 2) * 3);
            for (int i = 2; i < src.Length; i++)
            {
                if (i % 2 == 0) list.AddRange([src[i - 2], src[i - 1], src[i]]);
                else list.AddRange([src[i - 1], src[i - 2], src[i]]);
            }

            return [.. list];
        }

        if (sub.Operation == OgreOperationType.TriangleFan)
        {
            var list = new List<uint>((src.Length - 2) * 3);
            for (int i = 2; i < src.Length; i++) list.AddRange([src[0], src[i - 1], src[i]]);
            return [.. list];
        }

        return [];
    }

    #endregion
}

/// <summary>
/// Compact 4-bone normalized skinning influence (zero heap allocation) used to transfer headgear shell bone weights onto covered hair vertices.
/// </summary>
internal struct VertexSkin
{
    /// <summary>
    /// Strongest bone handle.
    /// </summary>
    public ushort B0;

    /// <summary>
    /// Second strongest bone handle.
    /// </summary>
    public ushort B1;

    /// <summary>
    /// Third strongest bone handle.
    /// </summary>
    public ushort B2;

    /// <summary>
    /// Fourth strongest bone handle.
    /// </summary>
    public ushort B3;

    /// <summary>
    /// Normalized weight for <see cref="B0"/>.
    /// </summary>
    public float W0;

    /// <summary>
    /// Normalized weight for <see cref="B1"/>.
    /// </summary>
    public float W1;

    /// <summary>
    /// Normalized weight for <see cref="B2"/>.
    /// </summary>
    public float W2;

    /// <summary>
    /// Normalized weight for <see cref="B3"/>.
    /// </summary>
    public float W3;

    /// <summary>
    /// Whether this skinning entry carries no positive bone weights.
    /// </summary>
    public readonly bool IsEmpty => W0 <= 1e-6f;

    /// <summary>
    /// Creates a 100% single-bone influence on <paramref name="bone"/>.
    /// </summary>
    public static VertexSkin Single(ushort bone) => new() { B0 = bone, W0 = 1f };

    /// <summary>
    /// Whether this influence is effectively 100% on <paramref name="bone"/>.
    /// </summary>
    public readonly bool IsSingleBone(ushort bone) => W0 > 0.9999f && B0 == bone && W1 <= 1e-5f;

    /// <summary>
    /// Adds all non-zero bone weights of this influence scaled by <paramref name="scale"/> into <paramref name="acc"/>, merging matching bone
    /// handles.
    /// </summary>
    public readonly void AddTo(Span<(ushort Bone, float Weight)> acc, ref int count, float scale)
    {
        if (scale <= 1e-6f) return;
        if (W0 > 1e-6f) AddTerm(acc, ref count, B0, W0 * scale);
        if (W1 > 1e-6f) AddTerm(acc, ref count, B1, W1 * scale);
        if (W2 > 1e-6f) AddTerm(acc, ref count, B2, W2 * scale);
        if (W3 > 1e-6f) AddTerm(acc, ref count, B3, W3 * scale);
    }

    /// <summary>
    /// Appends one bone/weight term into <paramref name="acc"/>, merging into an existing entry when <paramref name="bone"/> is already present.
    /// </summary>
    public static void AddTerm(Span<(ushort Bone, float Weight)> acc, ref int count, ushort bone, float weight)
    {
        if (weight <= 1e-6f) return;

        for (int i = 0; i < count; i++)
        {
            if (acc[i].Bone != bone) continue;
            acc[i] = (bone, acc[i].Weight + weight);
            return;
        }

        if (count < acc.Length) acc[count++] = (bone, weight);
    }

    /// <summary>
    /// Builds a normalized top-4 <see cref="VertexSkin"/> from accumulated (<c>Bone</c>, <c>Weight</c>) terms.
    /// </summary>
    public static VertexSkin FromAccumulated(ReadOnlySpan<(ushort Bone, float Weight)> acc, int count)
    {
        if (count <= 0) return default;

        // Selection-sort the top 4 entries in descending weight order on a tiny stack copy.
        Span<(ushort Bone, float Weight)> top = stackalloc (ushort, float)[4];
        int filled = 0;

        for (int i = 0; i < count; i++)
        {
            var term = acc[i];
            if (term.Weight <= 1e-6f) continue;

            int pos = filled;
            while (pos > 0 && top[pos - 1].Weight < term.Weight)
            {
                if (pos < 4) top[pos] = top[pos - 1];
                pos--;
            }

            if (pos < 4)
            {
                top[pos] = term;
                if (filled < 4) filled++;
            }
        }

        if (filled == 0) return default;

        float sum = 0f;
        for (int i = 0; i < filled; i++) sum += top[i].Weight;
        if (sum <= 1e-6f) return default;

        float inv = 1f / sum;
        var res = new VertexSkin { B0 = top[0].Bone, W0 = top[0].Weight * inv };
        if (filled > 1) (res.B1, res.W1) = (top[1].Bone, top[1].Weight * inv);
        if (filled > 2) (res.B2, res.W2) = (top[2].Bone, top[2].Weight * inv);
        if (filled > 3) (res.B3, res.W3) = (top[3].Bone, top[3].Weight * inv);
        return res;
    }

    /// <summary>
    /// Barycentrically interpolates three triangle-corner influences (<paramref name="a"/>, <paramref name="b"/>, <paramref name="c"/>) by
    /// <paramref name="bary"/>.
    /// </summary>
    public static VertexSkin Interpolate(in VertexSkin a, in VertexSkin b, in VertexSkin c, Vector3 bary)
    {
        Span<(ushort Bone, float Weight)> acc = stackalloc (ushort, float)[12];
        int count = 0;
        a.AddTo(acc, ref count, bary.X);
        b.AddTo(acc, ref count, bary.Y);
        c.AddTo(acc, ref count, bary.Z);
        return FromAccumulated(acc, count);
    }

    /// <summary>
    /// Linearly blends <paramref name="orig"/> toward <paramref name="target"/> by <paramref name="alpha"/> in [0, 1], keeping the normalized
    /// top 4 bones.
    /// </summary>
    public static VertexSkin Blend(in VertexSkin orig, in VertexSkin target, float alpha)
    {
        if (alpha <= 1e-5f) return orig;
        if (alpha >= 1f - 1e-5f) return target;

        Span<(ushort Bone, float Weight)> acc = stackalloc (ushort, float)[8];
        int count = 0;
        orig.AddTo(acc, ref count, 1f - alpha);
        target.AddTo(acc, ref count, alpha);
        return FromAccumulated(acc, count);
    }

    /// <summary>
    /// Builds per-vertex normalized <see cref="VertexSkin"/> entries for <paramref name="vertexCount"/> vertices from <paramref name="assignments"/>.
    /// </summary>
    public static VertexSkin[] FromAssignments(int vertexCount, List<OgreBoneAssignment> assignments)
    {
        var result = new VertexSkin[vertexCount];
        if (assignments.Count == 0 || vertexCount == 0) return result;

        // Bucket assignment indices per vertex so every vertex keeps its exact top 4 bones regardless of assignment order.
        var counts = new int[vertexCount];
        for (int i = 0; i < assignments.Count; i++)
        {
            uint v = assignments[i].VertexIndex;
            if (v < (uint)vertexCount && assignments[i].Weight > 1e-6f) counts[v]++;
        }

        var offsets = new int[vertexCount + 1];
        for (int i = 0; i < vertexCount; i++) offsets[i + 1] = offsets[i] + counts[i];

        int total = offsets[vertexCount];
        if (total == 0) return result;

        var cursor = (int[])offsets.Clone();
        var packed = new (ushort Bone, float Weight)[total];
        for (int i = 0; i < assignments.Count; i++)
        {
            var a = assignments[i];
            if (a.VertexIndex >= (uint)vertexCount || a.Weight <= 1e-6f) continue;
            packed[cursor[a.VertexIndex]++] = (a.BoneIndex, a.Weight);
        }

        Span<(ushort Bone, float Weight)> acc = stackalloc (ushort, float)[16];
        for (int v = 0; v < vertexCount; v++)
        {
            int start = offsets[v], end = offsets[v + 1];
            if (start == end) continue;

            int count = 0;
            for (int k = start; k < end; k++) AddTerm(acc, ref count, packed[k].Bone, packed[k].Weight);
            result[v] = FromAccumulated(acc, count);
        }

        return result;
    }

    /// <summary>
    /// Appends this vertex's non-zero bone assignments for <paramref name="vertexIndex"/> into <paramref name="into"/>.
    /// </summary>
    public readonly void WriteAssignments(List<OgreBoneAssignment> into, uint vertexIndex)
    {
        if (W0 > 1e-5f) into.Add(new OgreBoneAssignment(vertexIndex, B0, W0));
        if (W1 > 1e-5f) into.Add(new OgreBoneAssignment(vertexIndex, B1, W1));
        if (W2 > 1e-5f) into.Add(new OgreBoneAssignment(vertexIndex, B2, W2));
        if (W3 > 1e-5f) into.Add(new OgreBoneAssignment(vertexIndex, B3, W3));
    }
}

/// <summary>
/// Cached <see cref="Resolution"/>³ 3D signed distance field of a headgear mesh in <c>Head</c>-bone local space. Positive values denote safe
/// unobstructed space (inside the cavity beneath the hat or in open air outside openings); negative values denote the headgear shell, its safety
/// inset margin, and space poking out beyond the shell.
/// </summary>
public sealed class HeadgearSdf
{
    #region Data

    /// <summary>
    /// Number of voxel samples along each axis (40³ = 64,000 floats, 256 KB).
    /// </summary>
    public const int Resolution = 40;

    /// <summary>
    /// Flat voxel grid indexed as <c>(z * Resolution + y) * Resolution + x</c>; empty for <see cref="HeadgearKind.FullEnclosure"/>.
    /// </summary>
    readonly float[] _grid;

    /// <summary>
    /// Optional triangle acceleration grid of the headgear mesh in head-local space for exact shell-hit verification without voxel rim blur.
    /// </summary>
    readonly HeadgearSdfBuilder.TriangleGrid? _shell;

    /// <summary>
    /// Per-triangle-corner bone skinning weights parallel to <see cref="_shell"/> (3 entries per triangle); null when unskinned or when
    /// <see cref="_singleShellBone"/> carries a single uniform bone.
    /// </summary>
    readonly VertexSkin[]? _shellSkin;

    /// <summary>
    /// Single uniform bone handle when every skinned headgear triangle corner is 100% weighted to one bone (e.g. rigid <c>Bip01 Head</c> helmets).
    /// </summary>
    readonly ushort? _singleShellBone;

    /// <summary>
    /// Heuristic category of the headgear mesh.
    /// </summary>
    public HeadgearKind Kind { get; }

    /// <summary>
    /// Minimum corner of the voxel grid in <c>Head</c>-bone local space.
    /// </summary>
    public Vector3 BoundsMin { get; }

    /// <summary>
    /// Maximum corner of the voxel grid in <c>Head</c>-bone local space.
    /// </summary>
    public Vector3 BoundsMax { get; }

    /// <summary>
    /// Reciprocal of <c>BoundsMax - BoundsMin</c>, for fast grid coordinate mapping.
    /// </summary>
    public Vector3 InvExtent { get; }

    /// <summary>
    /// Spacing between adjacent voxel centres along each axis.
    /// </summary>
    public Vector3 VoxelSize { get; }

    /// <summary>
    /// Head skull centre used when signing the field.
    /// </summary>
    public Vector3 SkullCenter { get; }

    /// <summary>
    /// Inner surface safety margin baked into the SDF, in model units (1 unit = 10 cm).
    /// </summary>
    public float Margin { get; }

    /// <summary>
    /// Whether this SDF holds a populated voxel grid (false for <see cref="HeadgearKind.FullEnclosure"/>).
    /// </summary>
    public bool HasGrid => _grid.Length == Resolution * Resolution * Resolution;

    /// <summary>
    /// Whether this SDF retains the headgear's exact triangle acceleration grid for shell-ray checks.
    /// </summary>
    internal bool HasShell => _shell is not null;

    /// <summary>
    /// Whether this SDF retains headgear skinning weights for bone-weight conformity on covered hair vertices.
    /// </summary>
    internal bool HasShellSkin => _shell is not null && (_singleShellBone.HasValue || _shellSkin is not null);

    /// <summary>
    /// Uniform single bone handle of the headgear shell when all skinned vertices share one bone, else null.
    /// </summary>
    internal ushort? SingleShellBone => _singleShellBone;

    /// <summary>
    /// Creates an enclosure-only entry with no voxel grid (hair is hidden as in vanilla).
    /// </summary>
    internal HeadgearSdf(HeadgearKind kind, Vector3 skullCenter)
    {
        Kind = kind;
        SkullCenter = skullCenter;
        _grid = [];
    }

    /// <summary>
    /// Creates a populated 3D SDF grid over [<paramref name="boundsMin"/>, <paramref name="boundsMax"/>] paired with <paramref name="shell"/> and
    /// optional shell bone skinning (<paramref name="shellSkin"/> or <paramref name="singleShellBone"/>).
    /// </summary>
    internal HeadgearSdf(HeadgearKind kind, Vector3 boundsMin, Vector3 boundsMax, Vector3 skullCenter, float margin, float[] grid,
        HeadgearSdfBuilder.TriangleGrid? shell = null, VertexSkin[]? shellSkin = null, ushort? singleShellBone = null)
    {
        Kind = kind;
        BoundsMin = boundsMin;
        BoundsMax = boundsMax;
        var extent = Vector3.Max(boundsMax - boundsMin, new Vector3(1e-4f));
        InvExtent = Vector3.One / extent;
        VoxelSize = extent / (Resolution - 1);
        SkullCenter = skullCenter;
        Margin = margin;
        _grid = grid;
        _shell = shell;
        _shellSkin = shellSkin;
        _singleShellBone = singleShellBone;
    }

    #endregion

    #region Queries

    /// <summary>
    /// Trilinearly interpolated signed distance at head-local point <paramref name="p"/>; outside the voxel box, extends radially from
    /// <see cref="SkullCenter"/> so tall spikes/mohawks stay negative while open exterior regions (hanging ponytails) stay positive.
    /// </summary>
    public float Sample(Vector3 p)
    {
        if (!HasGrid) return 1f;
        if (p.X < BoundsMin.X || p.Y < BoundsMin.Y || p.Z < BoundsMin.Z
            || p.X > BoundsMax.X || p.Y > BoundsMax.Y || p.Z > BoundsMax.Z)
        {
            return SampleExterior(p);
        }

        return SampleInsideBox(p);
    }

    /// <summary>
    /// Central finite-difference gradient of the SDF at <paramref name="p"/>, pointing toward increasing SDF (from penetrating space back into the
    /// safe interior cavity).
    /// </summary>
    public Vector3 Gradient(Vector3 p)
    {
        if (!HasGrid) return Vector3.Zero;

        float dx = VoxelSize.X;
        float dy = VoxelSize.Y;
        float dz = VoxelSize.Z;
        float gx = (Sample(p + new Vector3(dx, 0f, 0f)) - Sample(p - new Vector3(dx, 0f, 0f))) / (2f * dx);
        float gy = (Sample(p + new Vector3(0f, dy, 0f)) - Sample(p - new Vector3(0f, dy, 0f))) / (2f * dy);
        float gz = (Sample(p + new Vector3(0f, 0f, dz)) - Sample(p - new Vector3(0f, 0f, dz))) / (2f * dz);
        return new Vector3(gx, gy, gz);
    }

    /// <summary>
    /// Allocates a per-call scratch stamp array for <see cref="TryRayShellHit"/> and <see cref="ExceedsShell"/>.
    /// </summary>
    internal int[]? CreateShellScratch() => _shell is not null ? new int[_shell.TriangleCount] : null;

    /// <summary>
    /// Casts an exact ray from <see cref="SkullCenter"/> toward <paramref name="p"/> against the headgear mesh up to
    /// <c>distFromSkull + extraReach</c>.
    /// </summary>
    internal bool TryRayShellHit(Vector3 p, float extraReach, int[]? stamps, ref int stamp, out float hitDist, out float distFromSkull)
    {
        var fromSkull = p - SkullCenter;
        distFromSkull = fromSkull.Length();
        if (_shell is null || stamps is null || distFromSkull < 1e-4f)
        {
            hitDist = float.MaxValue;
            return false;
        }

        var dir = fromSkull / distFromSkull;
        float maxDist = distFromSkull + MathF.Max(extraReach, 0.05f);
        hitDist = _shell.NearestRayHit(SkullCenter, dir, maxDist, stamps, ref stamp);
        return hitDist < maxDist;
    }

    /// <summary>
    /// Whether <paramref name="p"/> sits outside or within <paramref name="clearance"/> of the exact headgear shell along the ray from
    /// <see cref="SkullCenter"/>.
    /// </summary>
    internal bool ExceedsShell(Vector3 p, float clearance, int[]? stamps, ref int stamp, out float hitDist, out float distFromSkull) =>
        TryRayShellHit(p, clearance + 0.05f, stamps, ref stamp, out hitDist, out distFromSkull) && distFromSkull > hitDist - clearance;

    /// <summary>
    /// Whether the headgear shell forms a broad flush opaque surface around <paramref name="p"/> (at least 3 of 4 tangent-offset rays at
    /// <paramref name="probeRadius"/> hit within <paramref name="maxShellGap"/> beyond <paramref name="p"/>), distinguishing solid flush helmet
    /// plates/bands from thin goggle straps, narrow lens rims, or overhanging cap visors.
    /// </summary>
    internal bool IsLocallyOccluded(Vector3 p, float probeRadius, int[]? stamps, ref int stamp, float maxShellGap = 0.08f)
    {
        var fromSkull = p - SkullCenter;
        float dist = fromSkull.Length();
        if (_shell is null || stamps is null || dist < 1e-4f) return false;

        var dir = fromSkull / dist;
        var refAxis = MathF.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var t1 = Vector3.Normalize(Vector3.Cross(refAxis, dir)) * probeRadius;
        var t2 = Vector3.Cross(dir, t1);
        float reach = dist + maxShellGap;

        int hits = 0;
        if (ProbeShell(p + t1, reach, stamps, ref stamp)) hits++;
        if (ProbeShell(p - t1, reach, stamps, ref stamp)) hits++;
        if (ProbeShell(p + t2, reach, stamps, ref stamp)) hits++;
        if (ProbeShell(p - t2, reach, stamps, ref stamp)) hits++;
        return hits >= 3;
    }

    /// <summary>
    /// Whether <paramref name="p"/> lies beneath the headgear shell along the ray from <see cref="SkullCenter"/>: checks the farthest shell hit
    /// so double-walled helmets with an inner liner inside the skull still count as covering the scalp while far-hanging tips in open air do not.
    /// </summary>
    internal bool IsCoveredByShell(Vector3 p, int[]? stamps, ref int stamp, float tolerance = 0.15f)
    {
        var fromSkull = p - SkullCenter;
        float dist = fromSkull.Length();
        if (_shell is null || stamps is null || dist < 1e-4f) return false;

        var dir = fromSkull / dist;
        float farthest = _shell.FarthestRayHit(SkullCenter, dir, HeadgearSdfBuilder.RayReach, stamps, ref stamp);
        return farthest > 0f && farthest >= dist - tolerance;
    }

    /// <summary>
    /// Samples the headgear shell's interpolated bone skinning at the triangle closest to <paramref name="p"/> within <paramref name="maxDist"/>,
    /// returning false when no shell skinning exists or the closest triangle is farther than <paramref name="maxDist"/>.
    /// </summary>
    internal bool TrySampleClosestShellSkin(Vector3 p, float maxDist, int[]? stamps, ref int stamp, out float dist, out VertexSkin skin)
    {
        dist = float.MaxValue;
        skin = default;
        if (!HasShellSkin || _shell is null || stamps is null) return false;

        if (maxDist < float.MaxValue)
        {
            float boxD2 = DistanceSquaredToBox(p, _shell.BoundsMin, _shell.BoundsMax);
            if (boxD2 > maxDist * maxDist) return false;
        }

        int tri = _shell.ClosestPoint(p, stamps, ref stamp, out var closest, out var bary);
        if (tri < 0) return false;

        dist = Vector3.Distance(p, closest);
        if (dist > maxDist) return false;

        if (_singleShellBone is { } single)
        {
            skin = VertexSkin.Single(single);
            return true;
        }

        skin = VertexSkin.Interpolate(_shellSkin![tri * 3], _shellSkin[tri * 3 + 1], _shellSkin[tri * 3 + 2], bary);
        return !skin.IsEmpty;
    }

    /// <summary>
    /// Squared Euclidean distance from <paramref name="p"/> to the axis-aligned box [<paramref name="min"/>, <paramref name="max"/>] (0 inside).
    /// </summary>
    static float DistanceSquaredToBox(Vector3 p, Vector3 min, Vector3 max)
    {
        var clamped = Vector3.Clamp(p, min, max);
        return Vector3.DistanceSquared(p, clamped);
    }

    /// <summary>
    /// Whether the ray from <see cref="SkullCenter"/> through <paramref name="q"/> hits <see cref="_shell"/> within <paramref name="reach"/>.
    /// </summary>
    bool ProbeShell(Vector3 q, float reach, int[] stamps, ref int stamp)
    {
        var delta = q - SkullCenter;
        float lenSq = delta.LengthSquared();
        if (lenSq < 1e-8f) return false;

        var dir = delta / MathF.Sqrt(lenSq);
        return _shell!.NearestRayHit(SkullCenter, dir, reach, stamps, ref stamp) < reach;
    }

    /// <summary>
    /// Trilinearly interpolates <see cref="_grid"/> at a point known to lie inside [<see cref="BoundsMin"/>, <see cref="BoundsMax"/>].
    /// </summary>
    float SampleInsideBox(Vector3 p)
    {
        var u = (p - BoundsMin) * InvExtent * (Resolution - 1);
        int x0 = Math.Clamp((int)u.X, 0, Resolution - 2);
        int y0 = Math.Clamp((int)u.Y, 0, Resolution - 2);
        int z0 = Math.Clamp((int)u.Z, 0, Resolution - 2);
        float fx = Math.Clamp(u.X - x0, 0f, 1f);
        float fy = Math.Clamp(u.Y - y0, 0f, 1f);
        float fz = Math.Clamp(u.Z - z0, 0f, 1f);

        const int n = Resolution;
        const int n2 = n * n;
        int i000 = z0 * n2 + y0 * n + x0;
        float c00 = _grid[i000] + (_grid[i000 + 1] - _grid[i000]) * fx;
        float c10 = _grid[i000 + n] + (_grid[i000 + n + 1] - _grid[i000 + n]) * fx;
        float c01 = _grid[i000 + n2] + (_grid[i000 + n2 + 1] - _grid[i000 + n2]) * fx;
        float c11 = _grid[i000 + n2 + n] + (_grid[i000 + n2 + n + 1] - _grid[i000 + n2 + n]) * fx;

        float c0 = c00 + (c10 - c00) * fy;
        float c1 = c01 + (c11 - c01) * fy;
        return c0 + (c1 - c0) * fz;
    }

    /// <summary>
    /// Analytic radial extension of the SDF outside [<see cref="BoundsMin"/>, <see cref="BoundsMax"/>] along the ray from
    /// <see cref="SkullCenter"/> to <paramref name="p"/>.
    /// </summary>
    float SampleExterior(Vector3 p)
    {
        var delta = p - SkullCenter;
        float tExit = RayBoxExit(SkullCenter, delta, BoundsMin, BoundsMax);
        if (tExit <= 0f || tExit >= 1f) return 1f;

        var pBound = Vector3.Clamp(SkullCenter + delta * (tExit * 0.999f), BoundsMin, BoundsMax);
        float dBound = SampleInsideBox(pBound);
        float extra = Vector3.Distance(p, pBound);
        return dBound < 0f ? dBound - extra : dBound + extra;
    }

    /// <summary>
    /// Returns the exit parameter in (0, 1) where the segment <paramref name="origin"/> to <paramref name="origin"/> + <paramref name="delta"/>
    /// leaves [<paramref name="boxMin"/>, <paramref name="boxMax"/>], or -1 when the segment does not intersect the box.
    /// </summary>
    static float RayBoxExit(Vector3 origin, Vector3 delta, Vector3 boxMin, Vector3 boxMax)
    {
        float tMin = 0f, tMax = 1f;
        if (!Slab(origin.X, delta.X, boxMin.X, boxMax.X, ref tMin, ref tMax)) return -1f;
        if (!Slab(origin.Y, delta.Y, boxMin.Y, boxMax.Y, ref tMin, ref tMax)) return -1f;
        if (!Slab(origin.Z, delta.Z, boxMin.Z, boxMax.Z, ref tMin, ref tMax)) return -1f;
        return tMax;
    }

    /// <summary>
    /// Clips [<paramref name="tMin"/>, <paramref name="tMax"/>] against one axis slab.
    /// </summary>
    static bool Slab(float o, float d, float bMin, float bMax, ref float tMin, ref float tMax)
    {
        if (MathF.Abs(d) < 1e-8f) return o >= bMin && o <= bMax;
        float inv = 1f / d;
        float t0 = (bMin - o) * inv;
        float t1 = (bMax - o) * inv;
        if (t0 > t1) (t0, t1) = (t1, t0);
        if (t0 > tMin) tMin = t0;
        if (t1 < tMax) tMax = t1;
        return tMin <= tMax;
    }

    #endregion
}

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
        var kind = Classify(accel, head, meshMin, meshMax);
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
    static HeadgearKind Classify(TriangleGrid accel, HeadBounds head, Vector3 meshMin, Vector3 meshMax)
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
        if (upperCov >= 0.15f || (meshMax.Y > head.EarLevel + 0.35f && upperCov >= 0.08f)) return HeadgearKind.CrownOrHood;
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

        Parallel.For(0, n, () => (Stamps: new int[accel.TriangleCount], Stamp: 0), (z, _, scratch) =>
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
                    float unsignedDist = accel.NearestDistance(q, stamps, ref stamp);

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

    #region Geometry and acceleration

    /// <summary>
    /// Flattens <paramref name="mesh"/>'s drawable triangles into <paramref name="headOrigin"/>-local space (3 vertices per triangle), extracting
    /// optional per-corner bone skinning (<paramref name="shellSkin"/>, or <paramref name="singleBone"/> when every skinned vertex uses one bone).
    /// </summary>
    static Vector3[] ReadHeadLocalTriangles(OgreMesh mesh, Vector3 headOrigin, out Vector3 min, out Vector3 max, out VertexSkin[]? shellSkin,
        out ushort? singleBone)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);
        var corners = new List<Vector3>();
        var cornerSkins = new List<VertexSkin>();
        bool anySkinned = false;
        bool uniformSingle = true;
        ushort firstBone = 0;

        foreach (var (data, tris, assigns) in OgreMeshArmourFit.SkinnedGeometryBlocks(mesh))
        {
            if (data.ReadPositions() is not { } positions) continue;

            var blockSkin = assigns.Count > 0 ? VertexSkin.FromAssignments(positions.Length, assigns) : null;
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                uint ia = tris[i], ib = tris[i + 1], ic = tris[i + 2];
                if (ia >= positions.Length || ib >= positions.Length || ic >= positions.Length) continue;

                var a = positions[ia] - headOrigin;
                var b = positions[ib] - headOrigin;
                var c = positions[ic] - headOrigin;
                corners.Add(a);
                corners.Add(b);
                corners.Add(c);
                min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
                max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));

                var sa = blockSkin is not null ? blockSkin[ia] : default;
                var sb = blockSkin is not null ? blockSkin[ib] : default;
                var sc = blockSkin is not null ? blockSkin[ic] : default;
                cornerSkins.Add(sa);
                cornerSkins.Add(sb);
                cornerSkins.Add(sc);

                TrackSingleBone(sa, ref anySkinned, ref uniformSingle, ref firstBone);
                TrackSingleBone(sb, ref anySkinned, ref uniformSingle, ref firstBone);
                TrackSingleBone(sc, ref anySkinned, ref uniformSingle, ref firstBone);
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

    /// <summary>
    /// Compact uniform 3D grid over a triangle soup for fast nearest-triangle distance, closest-point and ray-triangle intersection queries.
    /// </summary>
    internal sealed class TriangleGrid
    {
        /// <summary>
        /// Grid cells per axis (16³ = 4,096 cells).
        /// </summary>
        const int Cells = 16;

        /// <summary>
        /// Flattened triangle corners (3 per triangle).
        /// </summary>
        readonly Vector3[] _tris;

        /// <summary>
        /// Minimum corner of the accelerated bounds.
        /// </summary>
        readonly Vector3 _min;

        /// <summary>
        /// Maximum corner of the accelerated bounds.
        /// </summary>
        readonly Vector3 _max;

        /// <summary>
        /// Cell edge lengths along each axis.
        /// </summary>
        readonly Vector3 _cellSize;

        /// <summary>
        /// Inverse cell edge lengths.
        /// </summary>
        readonly Vector3 _invCell;

        /// <summary>
        /// Minimum cell edge length, for shell-expansion early-out in nearest-distance queries.
        /// </summary>
        readonly float _minCellSize;

        /// <summary>
        /// Triangle indices per cell; null for empty cells.
        /// </summary>
        readonly List<int>?[] _buckets = new List<int>?[Cells * Cells * Cells];

        /// <summary>
        /// Number of triangles in the mesh.
        /// </summary>
        public int TriangleCount => _tris.Length / 3;

        /// <summary>
        /// Minimum corner of the accelerated bounds.
        /// </summary>
        public Vector3 BoundsMin => _min;

        /// <summary>
        /// Maximum corner of the accelerated bounds.
        /// </summary>
        public Vector3 BoundsMax => _max;

        /// <summary>
        /// Indexes <paramref name="tris"/> across [<paramref name="min"/>, <paramref name="max"/>].
        /// </summary>
        public TriangleGrid(Vector3[] tris, Vector3 min, Vector3 max)
        {
            _tris = tris;
            var pad = new Vector3(0.05f);
            _min = min - pad;
            var extent = Vector3.Max((max + pad) - _min, new Vector3(0.1f));
            _max = _min + extent;
            _cellSize = extent / Cells;
            _invCell = Vector3.One / _cellSize;
            _minCellSize = MathF.Min(_cellSize.X, MathF.Min(_cellSize.Y, _cellSize.Z));

            int triCount = tris.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                var a = tris[t * 3];
                var b = tris[t * 3 + 1];
                var c = tris[t * 3 + 2];
                var lo = CellOf(Vector3.Min(a, Vector3.Min(b, c)));
                var hi = CellOf(Vector3.Max(a, Vector3.Max(b, c)));

                for (int z = lo.Z; z <= hi.Z; z++)
                {
                    int zOff = z * Cells * Cells;
                    for (int y = lo.Y; y <= hi.Y; y++)
                    {
                        int yOff = zOff + y * Cells;
                        for (int x = lo.X; x <= hi.X; x++)
                        {
                            ref var list = ref _buckets[yOff + x];
                            list ??= [];
                            list.Add(t);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Clamped cell index containing <paramref name="p"/>.
        /// </summary>
        (int X, int Y, int Z) CellOf(Vector3 p)
        {
            var c = (p - _min) * _invCell;
            return (
                Math.Clamp((int)MathF.Floor(c.X), 0, Cells - 1),
                Math.Clamp((int)MathF.Floor(c.Y), 0, Cells - 1),
                Math.Clamp((int)MathF.Floor(c.Z), 0, Cells - 1));
        }

        /// <summary>
        /// Nearest Euclidean distance from <paramref name="p"/> to any triangle in the mesh.
        /// </summary>
        public float NearestDistance(Vector3 p, int[] stamps, ref int stamp)
        {
            var (cx, cy, cz) = CellOf(p);
            float bestD2 = float.MaxValue;
            int s = ++stamp;

            for (int rad = 0; rad < Cells; rad++)
            {
                int x0 = Math.Max(0, cx - rad), x1 = Math.Min(Cells - 1, cx + rad);
                int y0 = Math.Max(0, cy - rad), y1 = Math.Min(Cells - 1, cy + rad);
                int z0 = Math.Max(0, cz - rad), z1 = Math.Min(Cells - 1, cz + rad);

                for (int z = z0; z <= z1; z++)
                {
                    bool zEdge = z == cz - rad || z == cz + rad;
                    int zOff = z * Cells * Cells;
                    for (int y = y0; y <= y1; y++)
                    {
                        bool yzEdge = zEdge || y == cy - rad || y == cy + rad;
                        int yOff = zOff + y * Cells;
                        for (int x = x0; x <= x1; x++)
                        {
                            if (rad > 0 && !yzEdge && x != cx - rad && x != cx + rad) continue;
                            if (_buckets[yOff + x] is not { } list) continue;

                            for (int k = 0; k < list.Count; k++)
                            {
                                int t = list[k];
                                if (stamps[t] == s) continue;
                                stamps[t] = s;
                                float d2 = PointTriangleDistanceSquared(p, _tris[t * 3], _tris[t * 3 + 1], _tris[t * 3 + 2]);
                                if (d2 < bestD2) bestD2 = d2;
                            }
                        }
                    }
                }

                // Stop expanding shells once the best distance is closer than the minimum possible distance to the next shell.
                if (bestD2 < float.MaxValue && rad > 0)
                {
                    float shellMin = (rad - 1) * _minCellSize;
                    if (bestD2 <= shellMin * shellMin) break;
                }
            }

            return bestD2 < float.MaxValue ? MathF.Sqrt(Math.Max(bestD2, 0f)) : RayReach;
        }

        /// <summary>
        /// Index of the triangle nearest <paramref name="p"/> along with its exact <paramref name="closest"/> point and barycentric weights
        /// <paramref name="bary"/>; returns -1 when the grid is empty.
        /// </summary>
        public int ClosestPoint(Vector3 p, int[] stamps, ref int stamp, out Vector3 closest, out Vector3 bary)
        {
            var (cx, cy, cz) = CellOf(p);
            int bestTri = -1;
            float bestD2 = float.MaxValue;
            closest = Vector3.Zero;
            bary = new Vector3(1f, 0f, 0f);
            int s = ++stamp;

            for (int rad = 0; rad < Cells; rad++)
            {
                int x0 = Math.Max(0, cx - rad), x1 = Math.Min(Cells - 1, cx + rad);
                int y0 = Math.Max(0, cy - rad), y1 = Math.Min(Cells - 1, cy + rad);
                int z0 = Math.Max(0, cz - rad), z1 = Math.Min(Cells - 1, cz + rad);

                for (int z = z0; z <= z1; z++)
                {
                    bool zEdge = z == cz - rad || z == cz + rad;
                    int zOff = z * Cells * Cells;
                    for (int y = y0; y <= y1; y++)
                    {
                        bool yzEdge = zEdge || y == cy - rad || y == cy + rad;
                        int yOff = zOff + y * Cells;
                        for (int x = x0; x <= x1; x++)
                        {
                            if (rad > 0 && !yzEdge && x != cx - rad && x != cx + rad) continue;
                            if (_buckets[yOff + x] is not { } list) continue;

                            for (int k = 0; k < list.Count; k++)
                            {
                                int t = list[k];
                                if (stamps[t] == s) continue;
                                stamps[t] = s;
                                float d2 = ClosestPointOnTriangle(p, _tris[t * 3], _tris[t * 3 + 1], _tris[t * 3 + 2], out var pt, out var bw);
                                if (d2 < bestD2)
                                {
                                    bestD2 = d2;
                                    bestTri = t;
                                    closest = pt;
                                    bary = bw;
                                }
                            }
                        }
                    }
                }

                if (bestTri >= 0 && rad > 0)
                {
                    float shellMin = (rad - 1) * _minCellSize;
                    if (bestD2 <= shellMin * shellMin) break;
                }
            }

            return bestTri;
        }

        /// <summary>
        /// Nearest positive hit distance along ray (<paramref name="origin"/>, unit <paramref name="dir"/>) up to <paramref name="maxDist"/> via
        /// exact 3D DDA traversal clipped to the grid AABB, or <paramref name="maxDist"/> when no triangle is hit.
        /// </summary>
        public float NearestRayHit(Vector3 origin, Vector3 dir, float maxDist, int[] stamps, ref int stamp) =>
            TraceRay(origin, dir, maxDist, stamps, ref stamp, farthest: false);

        /// <summary>
        /// Farthest positive hit distance along ray (<paramref name="origin"/>, unit <paramref name="dir"/>) strictly below
        /// <paramref name="maxDist"/> via exact 3D DDA traversal, or <c>-1</c> when no triangle is hit.
        /// </summary>
        public float FarthestRayHit(Vector3 origin, Vector3 dir, float maxDist, int[] stamps, ref int stamp) =>
            TraceRay(origin, dir, maxDist, stamps, ref stamp, farthest: true);

        /// <summary>
        /// Exact 3D DDA ray traversal returning either the nearest hit (or <paramref name="maxDist"/> on miss) or the farthest hit below
        /// <paramref name="maxDist"/> (or <c>-1</c> on miss).
        /// </summary>
        float TraceRay(Vector3 origin, Vector3 dir, float maxDist, int[] stamps, ref int stamp, bool farthest)
        {
            if (!ClipRay(origin, dir, maxDist, out float tEnter, out float tExit)) return farthest ? -1f : maxDist;

            float limit = MathF.Min(maxDist, tExit + 1e-4f);
            float best = farthest ? -1f : maxDist;
            int s = ++stamp;
            var start = origin + dir * tEnter;
            var (x, y, z) = CellOf(start);

            int stepX = dir.X > 0f ? 1 : dir.X < 0f ? -1 : 0;
            int stepY = dir.Y > 0f ? 1 : dir.Y < 0f ? -1 : 0;
            int stepZ = dir.Z > 0f ? 1 : dir.Z < 0f ? -1 : 0;

            float tDeltaX = stepX != 0 ? MathF.Abs(_cellSize.X / dir.X) : float.PositiveInfinity;
            float tDeltaY = stepY != 0 ? MathF.Abs(_cellSize.Y / dir.Y) : float.PositiveInfinity;
            float tDeltaZ = stepZ != 0 ? MathF.Abs(_cellSize.Z / dir.Z) : float.PositiveInfinity;

            float tMaxX = stepX > 0 ? tEnter + (_min.X + (x + 1) * _cellSize.X - start.X) / dir.X
                : stepX < 0 ? tEnter + (_min.X + x * _cellSize.X - start.X) / dir.X
                : float.PositiveInfinity;
            float tMaxY = stepY > 0 ? tEnter + (_min.Y + (y + 1) * _cellSize.Y - start.Y) / dir.Y
                : stepY < 0 ? tEnter + (_min.Y + y * _cellSize.Y - start.Y) / dir.Y
                : float.PositiveInfinity;
            float tMaxZ = stepZ > 0 ? tEnter + (_min.Z + (z + 1) * _cellSize.Z - start.Z) / dir.Z
                : stepZ < 0 ? tEnter + (_min.Z + z * _cellSize.Z - start.Z) / dir.Z
                : float.PositiveInfinity;

            float tCurrent = tEnter;
            while (tCurrent <= (farthest ? limit : MathF.Min(best, limit)) && (uint)x < Cells && (uint)y < Cells && (uint)z < Cells)
            {
                if (_buckets[(z * Cells + y) * Cells + x] is { } list)
                {
                    for (int k = 0; k < list.Count; k++)
                    {
                        int t = list[k];
                        if (stamps[t] == s) continue;
                        stamps[t] = s;
                        float hit = RayTriangleHit(origin, dir, _tris[t * 3], _tris[t * 3 + 1], _tris[t * 3 + 2]);
                        if (hit <= 1e-4f || hit >= maxDist) continue;
                        if (farthest ? hit > best : hit < best) best = hit;
                    }
                }

                if (tMaxX <= tMaxY && tMaxX <= tMaxZ)
                {
                    tCurrent = tMaxX;
                    tMaxX += tDeltaX;
                    x += stepX;
                }
                else if (tMaxY <= tMaxZ)
                {
                    tCurrent = tMaxY;
                    tMaxY += tDeltaY;
                    y += stepY;
                }
                else
                {
                    tCurrent = tMaxZ;
                    tMaxZ += tDeltaZ;
                    z += stepZ;
                }
            }

            return best;
        }

        /// <summary>
        /// Slab intersection of ray (<paramref name="origin"/>, <paramref name="dir"/>) against [<see cref="_min"/>, <see cref="_max"/>] within
        /// [0, <paramref name="maxDist"/>].
        /// </summary>
        bool ClipRay(Vector3 origin, Vector3 dir, float maxDist, out float tEnter, out float tExit)
        {
            tEnter = 0f;
            tExit = maxDist;
            if (!ClipAxis(origin.X, dir.X, _min.X, _max.X, ref tEnter, ref tExit)) return false;
            if (!ClipAxis(origin.Y, dir.Y, _min.Y, _max.Y, ref tEnter, ref tExit)) return false;
            return ClipAxis(origin.Z, dir.Z, _min.Z, _max.Z, ref tEnter, ref tExit);
        }

        /// <summary>
        /// Clips [<paramref name="tEnter"/>, <paramref name="tExit"/>] against one AABB slab [<paramref name="lo"/>, <paramref name="hi"/>].
        /// </summary>
        static bool ClipAxis(float o, float d, float lo, float hi, ref float tEnter, ref float tExit)
        {
            if (MathF.Abs(d) < 1e-8f) return o >= lo && o <= hi;

            float inv = 1f / d;
            float t0 = (lo - o) * inv;
            float t1 = (hi - o) * inv;
            if (t0 > t1) (t0, t1) = (t1, t0);
            if (t0 > tEnter) tEnter = t0;
            if (t1 < tExit) tExit = t1;
            return tEnter <= tExit;
        }

        /// <summary>
        /// Moller-Trumbore ray-triangle intersection (double-sided); returns -1 on miss.
        /// </summary>
        static float RayTriangleHit(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
        {
            var e1 = b - a;
            var e2 = c - a;
            var pv = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, pv);
            if (MathF.Abs(det) < 1e-10f) return -1f;

            float inv = 1f / det;
            var tv = o - a;
            float u = Vector3.Dot(tv, pv) * inv;
            if (u < 0f || u > 1f) return -1f;

            var qv = Vector3.Cross(tv, e1);
            float v = Vector3.Dot(d, qv) * inv;
            if (v < 0f || u + v > 1f) return -1f;

            return Vector3.Dot(e2, qv) * inv;
        }

        /// <summary>
        /// Exact squared Euclidean distance from <paramref name="p"/> to triangle (<paramref name="a"/>, <paramref name="b"/>, <paramref name="c"/>)
        /// (Ericson, Real-Time Collision Detection §5.1.5).
        /// </summary>
        static float PointTriangleDistanceSquared(Vector3 p, Vector3 a, Vector3 b, Vector3 c) =>
            ClosestPointOnTriangle(p, a, b, c, out _, out _);

        /// <summary>
        /// Exact closest point <paramref name="closest"/> and barycentric coordinates <paramref name="bary"/> on triangle (<paramref name="a"/>,
        /// <paramref name="b"/>, <paramref name="c"/>) from <paramref name="p"/>, returning squared distance (Ericson §5.1.5).
        /// </summary>
        static float ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 closest, out Vector3 bary)
        {
            var ab = b - a;
            var ac = c - a;
            var ap = p - a;
            float d1 = Vector3.Dot(ab, ap);
            float d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f)
            {
                closest = a;
                bary = new Vector3(1f, 0f, 0f);
                return Vector3.DistanceSquared(p, a);
            }

            var bp = p - b;
            float d3 = Vector3.Dot(ab, bp);
            float d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3)
            {
                closest = b;
                bary = new Vector3(0f, 1f, 0f);
                return Vector3.DistanceSquared(p, b);
            }

            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f)
            {
                float v = d1 / (d1 - d3);
                closest = a + ab * v;
                bary = new Vector3(1f - v, v, 0f);
                return Vector3.DistanceSquared(p, closest);
            }

            var cp = p - c;
            float d5 = Vector3.Dot(ab, cp);
            float d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6)
            {
                closest = c;
                bary = new Vector3(0f, 0f, 1f);
                return Vector3.DistanceSquared(p, c);
            }

            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f)
            {
                float w = d2 / (d2 - d6);
                closest = a + ac * w;
                bary = new Vector3(1f - w, 0f, w);
                return Vector3.DistanceSquared(p, closest);
            }

            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
            {
                float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                closest = b + (c - b) * w;
                bary = new Vector3(0f, 1f - w, w);
                return Vector3.DistanceSquared(p, closest);
            }

            float denom = 1f / (va + vb + vc);
            float vn = vb * denom;
            float wn = vc * denom;
            closest = a + ab * vn + ac * wn;
            bary = new Vector3(1f - vn - wn, vn, wn);
            return Vector3.DistanceSquared(p, closest);
        }
    }

    #endregion
}
