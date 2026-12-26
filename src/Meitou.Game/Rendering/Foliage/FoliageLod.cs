using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using Meitou.Data.World;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// Generated mesh levels of one foliage mesh (docs/formats/foliage.md, "Generated levels"). The game ships no LOD levels for these meshes; the levels
/// are Meitou's own, made by <see cref="MeshSimplifier"/> (so every level indexes the part's one vertex buffer) and kept with the deviation each one
/// has from the original surface, in mesh units. Level 0 is the original and is not stored.
/// </summary>
public sealed class FoliageLodSet
{
    /// <summary>
    /// Per level above 0: the part's index list (<c>[part][level - 1]</c>); parts with nothing to reduce repeat their original.
    /// </summary>
    public required uint[][][] Indices { get; init; }
    /// <summary>
    /// The deviation of each level, in mesh units (<c>Errors[0]</c> is 0): the largest distance between the original surface and the level's, both
    /// ways, over all parts, never decreasing with the level.
    /// </summary>
    public required float[] Errors { get; init; }
    /// <summary>
    /// The shading deviation of each level in radians (<c>NormalAngles[0]</c> is 0): the angle between the interpolated normals of the level and of
    /// the original (97th percentile over samples; <see cref="FoliageLodBuilder.Measure"/>), over all parts, never decreasing.
    /// </summary>
    public required float[] NormalAngles { get; init; }
    /// <summary>
    /// Triangles per level, summed over the parts.
    /// </summary>
    public required int[] Triangles { get; init; }
    /// <summary>
    /// Levels including level 0.
    /// </summary>
    public int Levels => Errors.Length;
    /// <summary>
    /// Bytes of the levels' indices on the GPU.
    /// </summary>
    public long IndexBytes => Indices.Sum(p => p.Sum(l => (long)l.Length * sizeof(uint)));
}

/// <summary>
/// Makes <see cref="FoliageLodSet"/>s: <see cref="MeshSimplifier.Chain"/> to 50 %, 25 % and 10 % of the triangles (floor <see cref="Floor"/>), the
/// deviation of each level measured against the original, and levels that do not pay (hardly fewer triangles than the one before, or a deviation
/// beyond <see cref="MaxRelativeError"/> of the mesh's radius) left out.
/// </summary>
public static class FoliageLodBuilder
{
    /// <summary>
    /// Bumped when the simplifier, the fractions or the error measure change: it is part of the disk cache's key.
    /// </summary>
    public const int Version = 4;
    /// <summary>
    /// The share of the triangles each level keeps: 50 %, 25 % and 10 %.
    /// </summary>
    public static readonly float[] Fractions = [0.5f, 0.25f, 0.1f];
    /// <summary>
    /// The fewest triangles a level reduces a part to; a part with fewer than twice this is not reduced.
    /// </summary>
    public const int Floor = 48;
    /// <summary>
    /// Meshes with fewer triangles get no levels: the few triangles a level would save cost more in shading changes (low-poly cliffs and boulders)
    /// than they gain.
    /// </summary>
    public const int MinTriangles = 500;
    /// <summary>
    /// A level whose deviation is more than this share of the mesh's radius is not kept (it could only ever show far away, where the level before is
    /// cheap enough).
    /// </summary>
    public const float MaxRelativeError = 0.25f;
    /// <summary>
    /// A level whose shading deviates more than this many radians (97 degrees; was 0.6 = 34 until 2026-10-09, which left the thin swamp plant without
    /// its 25 % level) is not kept. The cull weighs the angle by 0.02 radii a radian, so a rough level is only used far away.
    /// </summary>
    public const float MaxNormalAngle = 1.7f;
    /// <summary>
    /// The limit before 2026-10-09: the levels with a shading deviation above it are the ones the <c>lod-far</c> switch (off) leaves out again.
    /// </summary>
    public const float LegacyMaxNormalAngle = 0.6f;
    /// <summary>
    /// A level must have at most this share of the triangles of the level before it.
    /// </summary>
    public const float MinGain = 0.8f;
    /// <summary>
    /// The most sample points the deviation is measured on (<see cref="Subsample"/>).
    /// </summary>
    const int MaxSamples = 1500;

    /// <summary>
    /// The steps and limits of a build: the fractions of the triangles each level keeps (descending), the fewest triangles a part is reduced to, the
    /// limits on a level's deviation (share of the mesh radius, radians of shading), the least gain a level must have over the one before, and
    /// whether collapses must keep the texture coordinates (<see cref="MeshSimplifier.Chain"/>'s <c>uvPerWorld</c>).
    /// </summary>
    public readonly record struct Settings(float[] Fractions, int Floor, float MaxRelativeError, float MaxNormalAngle, float MinGain, bool UvAware,
        bool TwoSided = false)
    {
        /// <summary>
        /// When above -1, an open border vertex only collapses along two nearly collinear open edges with at least this direction cosine.
        /// </summary>
        public float MinBoundaryCos { get; init; } = -1f;
    }

    /// <summary>
    /// What the foliage meshes are built with.
    /// </summary>
    public static readonly Settings Foliage = new(Fractions, Floor, MaxRelativeError, MaxNormalAngle, MinGain, false);

    /// <summary>
    /// Builds the levels of a model (the parts with indices, in order). Null when no level pays.
    /// </summary>
    public static FoliageLodSet? Build(Model model, float radius) => Build(model, radius, Foliage);

    /// <summary>
    /// Builds the levels of a model with the given steps and limits (<see cref="Settings"/>); the foliage uses <see cref="Foliage"/>.
    /// </summary>
    public static FoliageLodSet? Build(Model model, float radius, Settings settings)
    {
        var parts = model.Parts.Where(p => p.Indices.Length > 0).ToList();
        int steps = settings.Fractions.Length;
        var chains = new uint[parts.Count][][];
        var errors = new float[parts.Count][];
        var angles = new float[parts.Count][];
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            if (part.Indices.Length / 3 < 2 * settings.Floor)
            {
                chains[p] = [.. Enumerable.Repeat(part.Indices, steps)];
                errors[p] = new float[steps];
                angles[p] = new float[steps];
                continue;
            }
            chains[p] = MeshSimplifier.Chain(part.Vertices, part.Indices, settings.Fractions, settings.Floor,
                settings.UvAware ? MeshSimplifier.UvPerWorld(part.Vertices, part.Indices) : 0, settings.MinBoundaryCos);
            errors[p] = new float[steps];
            angles[p] = new float[steps];
        }

        // Which of the steps become levels; the steps after the first one over a limit are not measured.
        var kept = new List<int>();
        long previous = parts.Sum(p => (long)p.Indices.Length / 3);
        for (int k = 0; k < steps; k++)
        {
            long triangles = 0;
            float error = 0, angle = 0;
            for (int p = 0; p < parts.Count; p++)
            {
                var part = parts[p];
                if (chains[p][k].Length != part.Indices.Length)
                    (errors[p][k], angles[p][k]) = Measure(part.Vertices, part.Indices, chains[p][k], settings.TwoSided);
                triangles += chains[p][k].Length / 3;
                error = Math.Max(error, errors[p][k]);
                angle = Math.Max(angle, angles[p][k]);
            }
            if (error > settings.MaxRelativeError * radius || angle > settings.MaxNormalAngle) break;
            if (triangles > previous * settings.MinGain) continue;
            kept.Add(k);
            previous = triangles;
        }
        if (kept.Count == 0) return null;

        var indices = new uint[parts.Count][][];
        var levelErrors = new float[kept.Count + 1];
        var levelAngles = new float[kept.Count + 1];
        var levelTriangles = new int[kept.Count + 1];
        levelTriangles[0] = parts.Sum(p => p.Indices.Length / 3);
        for (int p = 0; p < parts.Count; p++) indices[p] = new uint[kept.Count][];
        float monotone = 0, monotoneAngle = 0;
        for (int i = 0; i < kept.Count; i++)
        {
            int k = kept[i];
            float error = 0, angle = 0;
            for (int p = 0; p < parts.Count; p++)
            {
                indices[p][i] = chains[p][k];
                levelTriangles[i + 1] += chains[p][k].Length / 3;
                error = Math.Max(error, errors[p][k]);
                angle = Math.Max(angle, angles[p][k]);
            }
            monotone = Math.Max(monotone, error);
            monotoneAngle = Math.Max(monotoneAngle, angle);
            levelErrors[i + 1] = monotone;
            levelAngles[i + 1] = monotoneAngle;
        }
        return new FoliageLodSet { Indices = indices, Errors = levelErrors, NormalAngles = levelAngles, Triangles = levelTriangles };
    }

    // ---- the deviation of a level from the original surface ----

    /// <summary>
    /// The geometric deviation of <see cref="Measure"/> alone.
    /// </summary>
    internal static float Deviation(Vertex[] vertices, uint[] original, uint[] level) => Measure(vertices, original, level).Distance;

    /// <summary>
    /// Bounded shared pool of <see cref="MeasureScratch"/> workspaces reused across worker and <see cref="ThreadPool"/> threads.
    /// </summary>
    static readonly MeasureScratch?[] MeasurePool = new MeasureScratch?[Math.Max(Environment.ProcessorCount * 2, 16)];

    /// <summary>
    /// Rents a reusable <see cref="MeasureScratch"/> workspace from <see cref="MeasurePool"/>.
    /// </summary>
    static MeasureScratch RentMeasureScratch()
    {
        var slots = MeasurePool;
        int start = Environment.CurrentManagedThreadId % slots.Length;
        for (int i = 0; i < slots.Length; i++)
        {
            int idx = (start + i) % slots.Length;
            if (slots[idx] is not null && Interlocked.Exchange(ref slots[idx], null) is { } s) return s;
        }
        return new MeasureScratch();
    }

    /// <summary>
    /// Returns a <see cref="MeasureScratch"/> workspace to <see cref="MeasurePool"/> if a free slot is available.
    /// </summary>
    static void ReturnMeasureScratch(MeasureScratch scratch)
    {
        var slots = MeasurePool;
        int start = Environment.CurrentManagedThreadId % slots.Length;
        for (int i = 0; i < slots.Length; i++)
        {
            int idx = (start + i) % slots.Length;
            if (slots[idx] is null && Interlocked.CompareExchange(ref slots[idx], scratch, null) is null) return;
        }
    }

    /// <summary>
    /// Maximum triangle buffer capacity retained per thread in <see cref="MeasureScratch"/>.
    /// </summary>
    const int MaxRetainedMeasureTris = 262_144;

    /// <summary>
    /// Reusable lists and scratch arrays for <see cref="Measure"/> so LOD deviation checks avoid LOH churn.
    /// </summary>
    sealed class MeasureScratch
    {
        /// <summary>
        /// Sampled original-surface points and normals.
        /// </summary>
        public readonly List<(Vector3 P, Vector3 N)> FromOriginal = [];

        /// <summary>
        /// Sampled reduced-level points and normals (used directly when total sample points fit within <see cref="MaxSamples"/>).
        /// </summary>
        public readonly List<(Vector3 P, Vector3 N)> FromLevel = new(MaxSamples);

        /// <summary>
        /// Evenly subsampled points passed to <see cref="Farthest"/>.
        /// </summary>
        public readonly List<(Vector3 P, Vector3 N)> Subsample = new(MaxSamples);

        /// <summary>
        /// Deduplication flags indexed by vertex index for the original index buffer.
        /// </summary>
        public bool[] Used = [];

        /// <summary>
        /// Reusable triangle array for the original LOD level.
        /// </summary>
        public Tri[] OrigTris = [];

        /// <summary>
        /// Reusable triangle array for the simplified LOD level.
        /// </summary>
        public Tri[] LvlTris = [];

        /// <summary>
        /// Reusable block bounds of the original's and the level's triangles (<see cref="FillBlocks"/>).
        /// </summary>
        public Box[] OrigBlocks = [], LvlBlocks = [];

        /// <summary>
        /// Normal deviation angles collected across both surfaces.
        /// </summary>
        public readonly List<float> Angles = new(MaxSamples * 2);

        /// <summary>
        /// Prepares reusable buffers sized for at least <paramref name="origCount"/> original triangles, <paramref name="lvlCount"/> level
        /// triangles, and <paramref name="vertexCount"/> vertex flags.
        /// </summary>
        public (Tri[] Orig, Tri[] Lvl, bool[] Used) Prepare(int origCount, int lvlCount, int vertexCount)
        {
            var orig = OrigTris.Length >= origCount ? OrigTris : new Tri[origCount];
            if (orig.Length <= MaxRetainedMeasureTris) OrigTris = orig;

            var lvl = LvlTris.Length >= lvlCount ? LvlTris : new Tri[lvlCount];
            if (lvl.Length <= MaxRetainedMeasureTris) LvlTris = lvl;

            var used = Used.Length >= vertexCount ? Used : new bool[vertexCount];
            if (used.Length <= MaxRetainedMeasureTris) Used = used;
            Array.Clear(used, 0, vertexCount);

            return (orig, lvl, used);
        }

        /// <summary>
        /// Clears all scratch collections while retaining backing capacity.
        /// </summary>
        public void Clear()
        {
            FromOriginal.Clear();
            FromLevel.Clear();
            Subsample.Clear();
            Angles.Clear();
        }
    }

    /// <summary>
    /// How far a level is from the original, both ways: <c>Distance</c>, the largest distance between the two surfaces (from sampled points of the
    /// original, its used vertices and triangle centres, to the level's triangles, and from points of the level, centres and edge midpoints, to the
    /// original's; a thin part the level loses shows in the first, a bridge over a gap in the second), and <c>Angle</c>, the angle in radians between
    /// the interpolated vertex normals at triangle centres of one surface and at the nearest point of the other, the 97th percentile (a collapse
    /// moves corners onto vertices that keep their own normals, so the shading of a flat-shaded or hard-edged mesh changes where the shape hardly
    /// does).
    /// </summary>
    internal static (float Distance, float Angle) Measure(Vertex[] vertices, uint[] original, uint[] level, bool twoSided = false)
    {
        int origCount = original.Length / 3, lvlCount = level.Length / 3;
        if (lvlCount == 0) return (float.MaxValue, MathF.PI);

        var scratch = RentMeasureScratch();
        scratch.Clear();
        var (origTris, lvlTris, used) = scratch.Prepare(origCount, lvlCount, vertices.Length);
        try
        {
            FillTriangles(vertices, original, origTris.AsSpan(0, origCount));
            FillTriangles(vertices, level, lvlTris.AsSpan(0, lvlCount));
            var originalSpan = origTris.AsSpan(0, origCount);
            var levelSpan = lvlTris.AsSpan(0, lvlCount);
            var originalBlocks = FillBlocks(originalSpan, ref scratch.OrigBlocks);
            var levelBlocks = FillBlocks(levelSpan, ref scratch.LvlBlocks);

            var fromOriginal = scratch.FromOriginal;
            fromOriginal.EnsureCapacity(Math.Min(vertices.Length, original.Length) + origCount);
            foreach (uint i in original)
            {
                if (!used[i])
                {
                    used[i] = true;
                    fromOriginal.Add((vertices[i].Position, Vector3.Zero));
                }
            }
            foreach (ref readonly var t in originalSpan) fromOriginal.Add(((t.A + t.B + t.C) / 3, Normalized(t.Na + t.Nb + t.Nc)));

            var angles = scratch.Angles;
            float a = Farthest(Subsample(fromOriginal, scratch.Subsample), levelSpan, levelBlocks, angles, twoSided);

            int totalLevel = lvlCount * 4;
            List<(Vector3, Vector3)> levelPoints;
            if (totalLevel <= MaxSamples)
            {
                var fromLevel = scratch.FromLevel;
                foreach (ref readonly var t in levelSpan)
                {
                    fromLevel.Add(((t.A + t.B + t.C) / 3, Normalized(t.Na + t.Nb + t.Nc)));
                    fromLevel.Add(((t.A + t.B) / 2, Vector3.Zero));
                    fromLevel.Add(((t.B + t.C) / 2, Vector3.Zero));
                    fromLevel.Add(((t.C + t.A) / 2, Vector3.Zero));
                }
                levelPoints = fromLevel;
            }
            else
            {
                var sub = scratch.Subsample;
                sub.Clear();
                for (int i = 0; i < MaxSamples; i++)
                {
                    int idx = (int)((long)i * totalLevel / MaxSamples);
                    ref readonly var t = ref levelSpan[idx >> 2];
                    sub.Add((idx & 3) switch
                    {
                        0 => ((t.A + t.B + t.C) / 3, Normalized(t.Na + t.Nb + t.Nc)),
                        1 => ((t.A + t.B) / 2, Vector3.Zero),
                        2 => ((t.B + t.C) / 2, Vector3.Zero),
                        _ => ((t.C + t.A) / 2, Vector3.Zero),
                    });
                }
                levelPoints = sub;
            }

            float b = Farthest(levelPoints, originalSpan, originalBlocks, angles, twoSided);
            angles.Sort();
            float angle = angles.Count == 0 ? 0 : angles[Math.Min(angles.Count - 1, (int)(angles.Count * 0.97))];
            return (Math.Max(a, b), angle);
        }
        finally
        {
            scratch.Clear();
            ReturnMeasureScratch(scratch);
        }
    }

    /// <summary>
    /// <paramref name="v"/> normalised; zero for a near-zero vector.
    /// </summary>
    static Vector3 Normalized(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.Zero;

    /// <summary>
    /// At most <see cref="MaxSamples"/> of <paramref name="points"/>, evenly spread into <paramref name="scratch"/>.
    /// </summary>
    static List<(Vector3, Vector3)> Subsample(List<(Vector3, Vector3)> points, List<(Vector3, Vector3)> scratch)
    {
        if (points.Count <= MaxSamples) return points;
        scratch.Clear();
        for (int i = 0; i < MaxSamples; i++) scratch.Add(points[(int)((long)i * points.Count / MaxSamples)]);
        return scratch;
    }

    /// <summary>
    /// A triangle for the deviation measure: its corners, their normals and its bounding box.
    /// </summary>
    readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, Vector3 Na, Vector3 Nb, Vector3 Nc, Vector3 Min, Vector3 Max);

    /// <summary>
    /// Fills <paramref name="result"/> with the triangles of an index list with their corner normals and bounding boxes.
    /// </summary>
    static void FillTriangles(Vertex[] vertices, uint[] indices, Span<Tri> result)
    {
        for (int t = 0; t < result.Length; t++)
        {
            ref readonly var va = ref vertices[indices[t * 3]];
            ref readonly var vb = ref vertices[indices[t * 3 + 1]];
            ref readonly var vc = ref vertices[indices[t * 3 + 2]];
            result[t] = new Tri(va.Position, vb.Position, vc.Position, va.Normal, vb.Normal, vc.Normal,
                Vector3.Min(va.Position, Vector3.Min(vb.Position, vc.Position)), Vector3.Max(va.Position, Vector3.Max(vb.Position, vc.Position)));
        }
    }

    /// <summary>
    /// How many triangles in a row share a bounding box (<see cref="FillBlocks"/>).
    /// </summary>
    const int BlockTriangles = 32;

    /// <summary>
    /// A bounding box.
    /// </summary>
    readonly record struct Box(Vector3 Min, Vector3 Max);

    /// <summary>
    /// The bounds of each run of <see cref="BlockTriangles"/> triangles, into <paramref name="boxes"/> (grown when too short).
    /// </summary>
    static ReadOnlySpan<Box> FillBlocks(ReadOnlySpan<Tri> triangles, ref Box[] boxes)
    {
        int count = (triangles.Length + BlockTriangles - 1) / BlockTriangles;
        if (boxes.Length < count) boxes = new Box[count];
        for (int b = 0; b < count; b++)
        {
            int start = b * BlockTriangles;
            Vector3 min = triangles[start].Min, max = triangles[start].Max;
            foreach (ref readonly var t in triangles[start..Math.Min(start + BlockTriangles, triangles.Length)])
            {
                min = Vector3.Min(min, t.Min);
                max = Vector3.Max(max, t.Max);
            }
            boxes[b] = new Box(min, max);
        }
        return boxes.AsSpan(0, count);
    }

    /// <summary>
    /// The squared distance from <paramref name="p"/> to a bounding box, 0 inside it.
    /// </summary>
    static float BoxDistanceSquared(Vector3 p, Vector3 min, Vector3 max) =>
        Vector3.Max(Vector3.Zero, Vector3.Max(min - p, p - max)).LengthSquared();

    /// <summary>
    /// The largest over <paramref name="points"/> of the distance to the nearest of <paramref name="triangles"/>; for a point with a normal, the
    /// angle to the nearest triangle's normal there is added to <paramref name="angles"/>. A block of triangles (<paramref name="blocks"/>) no
    /// nearer than the best so far is passed over whole: the answer is the one of a walk over every triangle.
    /// </summary>
    static float Farthest(List<(Vector3 P, Vector3 N)> points, ReadOnlySpan<Tri> triangles, ReadOnlySpan<Box> blocks, List<float> angles,
        bool twoSided = false)
    {
        float worst = 0;
        foreach (var (p, n) in points)
        {
            float best = float.MaxValue;
            int bestTriangle = -1;
            for (int b = 0; b < blocks.Length; b++)
            {
                if (BoxDistanceSquared(p, blocks[b].Min, blocks[b].Max) >= best) continue;
                int end = Math.Min((b + 1) * BlockTriangles, triangles.Length);
                for (int i = b * BlockTriangles; i < end; i++)
                {
                    ref readonly var t = ref triangles[i];
                    if (BoxDistanceSquared(p, t.Min, t.Max) >= best) continue;
                    float d = DistanceSquared(p, t.A, t.B, t.C);
                    if (d < best)
                    {
                        best = d;
                        bestTriangle = i;
                    }
                }
            }
            if (best > worst) worst = best;
            if (n != Vector3.Zero && bestTriangle >= 0)
            {
                ref readonly var t = ref triangles[bestTriangle];
                var (u, v, w) = Barycentric(ClosestPoint(p, t.A, t.B, t.C), t.A, t.B, t.C);
                var other = Normalized(t.Na * u + t.Nb * v + t.Nc * w);
                if (other != Vector3.Zero)
                    angles.Add(MathF.Acos(Math.Clamp(twoSided ? MathF.Abs(Vector3.Dot(n, other)) : Vector3.Dot(n, other), -1f, 1f)));
            }
        }
        return MathF.Sqrt(worst);
    }

    /// <summary>
    /// The barycentric coordinates of <paramref name="p"/> in the triangle (<paramref name="a"/>, <paramref name="b"/>, <paramref name="c"/>); (1, 0,
    /// 0) for a degenerate one.
    /// </summary>
    static (float, float, float) Barycentric(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 v0 = b - a, v1 = c - a, v2 = p - a;
        float d00 = Vector3.Dot(v0, v0), d01 = Vector3.Dot(v0, v1), d11 = Vector3.Dot(v1, v1), d20 = Vector3.Dot(v2, v0), d21 = Vector3.Dot(v2, v1);
        float denominator = d00 * d11 - d01 * d01;
        if (MathF.Abs(denominator) < 1e-20f) return (1, 0, 0);
        float v = (d11 * d20 - d01 * d21) / denominator, w = (d00 * d21 - d01 * d20) / denominator;
        return (1 - v - w, v, w);
    }

    /// <summary>
    /// The squared distance from <paramref name="p"/> to a triangle.
    /// </summary>
    internal static float DistanceSquared(Vector3 p, Vector3 a, Vector3 b, Vector3 c) => (p - ClosestPoint(p, a, b, c)).LengthSquared();

    /// <summary>
    /// The point of a triangle nearest <paramref name="p"/> (by the regions of its Voronoi diagram).
    /// </summary>
    internal static Vector3 ClosestPoint(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + d1 / (d1 - d3) * ab;
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + d2 / (d2 - d6) * ac;
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (d4 - d3) / (d4 - d3 + (d5 - d6)) * (c - b);
        float denominator = 1 / (va + vb + vc);
        return a + ab * (vb * denominator) + ac * (vc * denominator);
    }
}

/// <summary>
/// The disk cache of generated levels: <c>%LOCALAPPDATA%\Meitou\lods\&lt;name&gt;_&lt;key&gt;.mlod</c> (<see cref="Root"/>; never inside the
/// repository; objects leave the name out), keyed by the mesh file's content hash and <see cref="FoliageLodBuilder.Version"/>.
/// Written to a temporary name and moved into place. A mesh that gets no level is cached too (an empty set), so it is not worked out again.
/// </summary>
public static class FoliageLodCache
{
    /// <summary>
    /// The cache file's magic, "MLOD".
    /// </summary>
    const uint Magic = 0x444F4C4D;

    /// <summary>
    /// The cache's folder; set by a test, else <see cref="LoadCaches.Root"/>'s <c>lods</c>.
    /// </summary>
    public static string Root
    {
        get => s_root ?? LoadCaches.Folder("lods");
        set => s_root = value;
    }

    /// <summary>
    /// The folder <see cref="Root"/> was set to; null for the default.
    /// </summary>
    static string? s_root;

    /// <summary>
    /// The cache file of a mesh: its name made safe and cut to 40 characters, a hash of its bytes, the variant and the version.
    /// </summary>
    public static string PathFor(string name, byte[] fileBytes, string? root = null, int version = FoliageLodBuilder.Version, string variant = "") =>
        PathForDigest(name, SHA256.HashData(fileBytes), root, version, variant);

    /// <summary>
    /// <see cref="PathFor"/> computed by streaming <paramref name="filePath"/> incrementally without allocating a whole-file <see cref="byte"/>
    /// buffer.
    /// </summary>
    public static string PathForFile(string name, string filePath, string? root = null, int version = FoliageLodBuilder.Version,
        string variant = "") => PathForDigest(name, DigestOf(filePath), root, version, variant);

    /// <summary>
    /// The hash of a file's bytes, read a piece at a time.
    /// </summary>
    internal static byte[] DigestOf(string filePath)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var handle = File.OpenHandle(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
        Span<byte> buffer = stackalloc byte[4096];
        long offset = 0;
        while (true)
        {
            int n = RandomAccess.Read(handle, buffer, offset);
            if (n == 0) break;
            hasher.AppendData(buffer[..n]);
            offset += n;
        }
        return hasher.GetHashAndReset();
    }

    /// <summary>
    /// Formats the cache path from the 256-bit <paramref name="digest"/> of the mesh key; without the name part for an empty
    /// <paramref name="name"/>.
    /// </summary>
    internal static string PathForDigest(string name, ReadOnlySpan<byte> digest, string? root, int version, string variant)
    {
        var hash = Convert.ToHexString(digest)[..24].ToLowerInvariant();
        var safe = new string(Path.GetFileNameWithoutExtension(name).Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        if (safe.Length > 40) safe = safe[..40];
        return Path.Combine(root ?? Root, $"{(safe.Length > 0 ? safe + "_" : "")}{hash}{variant}_v{version}.mlod");
    }

    /// <summary>
    /// The cached levels (null in the result's <c>Set</c>: the mesh has none), or <c>Hit</c> false when there is no readable file.
    /// </summary>
    public static (bool Hit, FoliageLodSet? Set) TryLoad(string path, int partCount, int version = FoliageLodBuilder.Version)
    {
        try
        {
            if (!File.Exists(path)) return (false, null);
            using var reader = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    1 << 16));
            if (reader.ReadUInt32() != Magic || reader.ReadInt32() != version) return (false, null);
            int levels = reader.ReadInt32(), parts = reader.ReadInt32();
            if (levels == 0) return (true, null);
            if (parts != partCount || levels < 2 || levels > 16) return (false, null);
            var errors = new float[levels];
            var triangles = new int[levels];
            for (int i = 0; i < levels; i++) errors[i] = reader.ReadSingle();
            var normals = new float[levels];
            for (int i = 0; i < levels; i++) normals[i] = reader.ReadSingle();
            for (int i = 0; i < levels; i++) triangles[i] = reader.ReadInt32();
            var indices = new uint[parts][][];
            for (int p = 0; p < parts; p++)
            {
                indices[p] = new uint[levels - 1][];
                bool wide = reader.ReadBoolean();
                for (int l = 0; l < levels - 1; l++)
                {
                    var list = new uint[reader.ReadInt32()];
                    for (int i = 0; i < list.Length; i++) list[i] = wide ? reader.ReadUInt32() : reader.ReadUInt16();
                    indices[p][l] = list;
                }
            }
            return (true, new FoliageLodSet { Indices = indices, Errors = errors, NormalAngles = normals, Triangles = triangles });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException or OverflowException or OutOfMemoryException)
        {
            return (false, null);
        }
    }

    /// <summary>
    /// Writes the levels (none: an empty set) to a temporary file and moves it into place; the file's size, 0 when it could not be written.
    /// </summary>
    public static long Save(string path, FoliageLodSet? set, int partCount, int version = FoliageLodBuilder.Version)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ".tmp";
            using (var writer = new BinaryWriter(new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)))
            {
                writer.Write(Magic);
                writer.Write(version);
                writer.Write(set?.Levels ?? 0);
                writer.Write(partCount);
                if (set is not null)
                {
                    foreach (float e in set.Errors) writer.Write(e);
                    foreach (float e in set.NormalAngles) writer.Write(e);
                    foreach (int t in set.Triangles) writer.Write(t);
                    foreach (var part in set.Indices)
                    {
                        bool wide = part.Any(l => l.Any(i => i > ushort.MaxValue));
                        writer.Write(wide);
                        foreach (var list in part)
                        {
                            writer.Write(list.Length);
                            foreach (uint i in list)
                            {
                                if (wide) writer.Write(i);
                                else writer.Write((ushort)i);
                            }
                        }
                    }
                }
            }
            File.Move(temporary, path, overwrite: true);
            return new FileInfo(path).Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }
}