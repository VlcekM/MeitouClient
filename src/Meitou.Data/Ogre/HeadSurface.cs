using System.Buffers;
using System.Numerics;

namespace Meitou.Data.Ogre;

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
    readonly TriangleGrid _grid;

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
    HeadSurface(TriangleGrid grid, Vector3[] normals) => (_grid, _normals) = (grid, normals);

    #endregion

    #region Construction and queries

    /// <summary>
    /// Thread-local scratch lists reused by <see cref="FromBody"/>.
    /// </summary>
    [ThreadStatic]
    static (List<Vector3> Tris, List<Vector3> Norms, List<uint> SharedIdx)? s_surfaceScratch;

    /// <summary>
    /// Extracts the head and upper-neck triangles of <paramref name="body"/> in <paramref name="headOrigin"/>-local space, applying any matching
    /// <paramref name="poseWeights"/> morph deltas. Returns null when no head triangles are found.
    /// </summary>
    public static HeadSurface? FromBody(OgreMesh body, Vector3 headOrigin, Func<ushort, bool>? isHeadBone,
        IReadOnlyDictionary<string, float>? poseWeights = null, Vector3? skullCenterHint = null)
    {
        var scratch = s_surfaceScratch ??= ([], [], []);
        var tris = scratch.Tris;
        var norms = scratch.Norms;
        var sharedIdx = scratch.SharedIdx;
        tris.Clear();
        norms.Clear();
        sharedIdx.Clear();

        try
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            var centerHint = skullCenterHint ?? new Vector3(0f, 0.90f, 0.10f);

            if (body.SharedVertexData is { VertexCount: > 0 } shared && body.SubMeshes.Any(s => s.UseSharedVertices))
            {
                foreach (var sub in body.SubMeshes)
                    if (sub.UseSharedVertices) sharedIdx.AddRange(OgreMeshArmourFit.Triangulate(sub));

                AddHeadTriangles(shared, sharedIdx, body.BoneAssignments, body.Poses, target: 0, headOrigin, isHeadBone, poseWeights, centerHint,
                    tris, norms, ref min, ref max);
            }

            for (int s = 0; s < body.SubMeshes.Count; s++)
            {
                var sub = body.SubMeshes[s];
                if (sub.UseSharedVertices || sub.VertexData is not { VertexCount: > 0 } own) continue;
                AddHeadTriangles(own, OgreMeshArmourFit.Triangulate(sub), sub.BoneAssignments, body.Poses, target: s + 1, headOrigin, isHeadBone,
                    poseWeights, centerHint, tris, norms, ref min, ref max);
            }

            if (tris.Count < 3) return null;
            return new HeadSurface(new TriangleGrid([.. tris], min, max), [.. norms]);
        }
        finally
        {
            tris.Clear();
            norms.Clear();
            sharedIdx.Clear();
        }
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
        int count = (int)data.VertexCount;
        if (indices.Count < 3 || count <= 0 || data.Find(OgreVertexSemantic.Position) is null) return;

        var posBuf = ArrayPool<Vector3>.Shared.Rent(count);
        var normBuf = ArrayPool<Vector3>.Shared.Rent(count);
        var isHeadBuf = ArrayPool<bool>.Shared.Rent(count);
        try
        {
            var positions = posBuf.AsSpan(0, count);
            if (!data.ReadPositions(positions)) return;

            HeadBounds.ApplyPoses(positions, poses, target, poseWeights);
            bool hasNormals = ReadVertexNormals(data, normBuf.AsSpan(0, count));
            MarkHeadVertices(positions, weights, headOrigin, isHeadBone, isHeadBuf.AsSpan(0, count));

            for (int i = 0; i + 2 < indices.Count; i += 3)
            {
                uint ia = indices[i], ib = indices[i + 1], ic = indices[i + 2];
                if (ia >= (uint)count || ib >= (uint)count || ic >= (uint)count) continue;
                if (!(isHeadBuf[(int)ia] || isHeadBuf[(int)ib] || isHeadBuf[(int)ic])) continue;

                var a = positions[(int)ia] - headOrigin;
                var b = positions[(int)ib] - headOrigin;
                var c = positions[(int)ic] - headOrigin;
                var face = Vector3.Cross(b - a, c - a);
                float faceLenSq = face.LengthSquared();
                if (!(faceLenSq > 1e-12f)) continue;

                var faceN = face / MathF.Sqrt(faceLenSq);
                var mid = (a + b + c) * (1f / 3f);
                if (Vector3.Dot(faceN, mid - centerHint) < 0f) faceN = -faceN;

                var na = hasNormals ? AlignNormal(normBuf[(int)ia], faceN) : faceN;
                var nb = hasNormals ? AlignNormal(normBuf[(int)ib], faceN) : faceN;
                var nc = hasNormals ? AlignNormal(normBuf[(int)ic], faceN) : faceN;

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
        finally
        {
            ArrayPool<Vector3>.Shared.Return(posBuf);
            ArrayPool<Vector3>.Shared.Return(normBuf);
            ArrayPool<bool>.Shared.Return(isHeadBuf);
        }
    }

    /// <summary>
    /// Marks vertices belonging to the head or upper-neck band (head bones, or within 1.0 unit below <paramref name="headOrigin"/>).
    /// </summary>
    static void MarkHeadVertices(ReadOnlySpan<Vector3> positions, List<OgreBoneAssignment> weights, Vector3 headOrigin,
        Func<ushort, bool>? isHeadBone, Span<bool> mark)
    {
        if (isHeadBone is not null && weights.Count > 0)
        {
            var strongest = ArrayPool<(ushort Bone, float Weight)>.Shared.Rent(positions.Length);
            try
            {
                OgreMeshArmourFit.FillStrongestBones(strongest.AsSpan(0, positions.Length), weights);
                for (int i = 0; i < positions.Length; i++)
                    mark[i] = (strongest[i].Weight > 0f && isHeadBone(strongest[i].Bone)) || positions[i].Y >= headOrigin.Y - 0.8f;
            }
            finally
            {
                ArrayPool<(ushort Bone, float Weight)>.Shared.Return(strongest);
            }
            return;
        }

        for (int i = 0; i < positions.Length; i++) mark[i] = positions[i].Y >= headOrigin.Y - 1.0f;
    }

    /// <summary>
    /// Reads unit vertex normals from <paramref name="data"/> into <paramref name="result"/>; false when no normal element exists.
    /// </summary>
    static bool ReadVertexNormals(OgreVertexData data, Span<Vector3> result)
    {
        int count = result.Length;
        var el = data.Find(OgreVertexSemantic.Normal);
        if (el is null) return false;

        int nc = el.Type.ComponentCount();
        if (nc < 3 || !CanReadFloats(el.Type)) return false;
        if (!data.Buffers.TryGetValue(el.Source, out var vb)) return false;
        if (vb.VertexSize == 0 || el.Offset + el.Type.Size() > vb.VertexSize) return false;
        if ((uint)count > data.VertexCount || vb.Data.Length < (long)data.VertexCount * vb.VertexSize) return false;

        int rawLen = (int)data.VertexCount * nc;
        var raw = ArrayPool<float>.Shared.Rent(rawLen);
        try
        {
            var rawSpan = raw.AsSpan(0, rawLen);
            data.ReadFloats(el, rawSpan);
            for (int i = 0; i < count; i++)
            {
                var n = new Vector3(rawSpan[i * nc], rawSpan[i * nc + 1], rawSpan[i * nc + 2]);
                float lenSq = n.LengthSquared();
                result[i] = lenSq > 1e-8f ? n / MathF.Sqrt(lenSq) : Vector3.Zero;
            }

            return true;
        }
        finally
        {
            ArrayPool<float>.Shared.Return(raw);
        }
    }

    /// <summary>
    /// Whether <see cref="OgreVertexData.ReadFloats"/> supports decoding <paramref name="type"/>.
    /// </summary>
    static bool CanReadFloats(OgreVertexElementType type) => type is
        (>= OgreVertexElementType.Float1 and <= OgreVertexElementType.Float4)
        or (>= OgreVertexElementType.Short1 and <= OgreVertexElementType.Short4)
        or (>= OgreVertexElementType.UShort1 and <= OgreVertexElementType.UShort4)
        or OgreVertexElementType.UByte4 or OgreVertexElementType.Colour
        or OgreVertexElementType.ColourArgb or OgreVertexElementType.ColourAbgr;

    /// <summary>
    /// Returns <paramref name="vertexNormal"/> if valid and consistent with <paramref name="faceNormal"/>, else <paramref name="faceNormal"/>.
    /// </summary>
    static Vector3 AlignNormal(Vector3 vertexNormal, Vector3 faceNormal)
    {
        if (!(vertexNormal.LengthSquared() > 1e-6f)) return faceNormal;
        return Vector3.Dot(vertexNormal, faceNormal) < -0.25f ? -vertexNormal : vertexNormal;
    }

    #endregion
}
