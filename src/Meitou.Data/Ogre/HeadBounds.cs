using System.Numerics;
using Meitou.Data.Characters;

namespace Meitou.Data.Ogre;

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

        var strongest = OgreMeshArmourFit.StrongestBones(positions.Length, weights);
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
