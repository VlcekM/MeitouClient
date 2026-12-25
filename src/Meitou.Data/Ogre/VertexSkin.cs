using System.Numerics;

namespace Meitou.Data.Ogre;

/// <summary>
/// Compact 4-bone normalized skinning influence (zero heap allocation) used to transfer headgear shell bone weights onto covered hair vertices.
/// </summary>
internal struct VertexSkin
{
    #region Data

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

    #endregion

    #region Operations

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
        FillFromAssignments(result, assignments);
        return result;
    }

    /// <summary>
    /// Populates <paramref name="result"/> with per-vertex normalized <see cref="VertexSkin"/> entries from <paramref name="assignments"/> using
    /// pooled scratch buffers.
    /// </summary>
    public static void FillFromAssignments(Span<VertexSkin> result, List<OgreBoneAssignment> assignments)
    {
        int vertexCount = result.Length;
        result.Clear();
        if (assignments.Count == 0 || vertexCount == 0) return;

        // Bucket assignment indices per vertex so every vertex keeps its exact top 4 bones regardless of assignment order.
        var counts = System.Buffers.ArrayPool<int>.Shared.Rent(vertexCount);
        var offsets = System.Buffers.ArrayPool<int>.Shared.Rent(vertexCount + 1);
        var cursor = System.Buffers.ArrayPool<int>.Shared.Rent(vertexCount + 1);
        (ushort Bone, float Weight)[]? packed = null;
        try
        {
            Array.Clear(counts, 0, vertexCount);
            for (int i = 0; i < assignments.Count; i++)
            {
                uint v = assignments[i].VertexIndex;
                if (v < (uint)vertexCount && assignments[i].Weight > 1e-6f) counts[v]++;
            }

            offsets[0] = 0;
            for (int i = 0; i < vertexCount; i++) offsets[i + 1] = offsets[i] + counts[i];

            int total = offsets[vertexCount];
            if (total == 0) return;

            Array.Copy(offsets, cursor, vertexCount + 1);
            packed = System.Buffers.ArrayPool<(ushort Bone, float Weight)>.Shared.Rent(total);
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
        }
        finally
        {
            System.Buffers.ArrayPool<int>.Shared.Return(counts);
            System.Buffers.ArrayPool<int>.Shared.Return(offsets);
            System.Buffers.ArrayPool<int>.Shared.Return(cursor);
            if (packed is not null) System.Buffers.ArrayPool<(ushort Bone, float Weight)>.Shared.Return(packed);
        }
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

    #endregion
}
