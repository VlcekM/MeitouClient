using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using Meitou.Data.Ogre;
using Meitou.Data.World;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// Generated mesh levels for placed objects and buildings (the <c>object-lod-gen</c> A/B switch; docs/render-objects.md, "Generated levels"). Most
/// building parts ship with no reduced level or only 4000 / 8000 ones, so a platform of 13 000 triangles is drawn whole up to 4000 units, where its
/// triangles are far under a pixel. The levels are made by
/// <see cref="Characters.MeshSimplifier"/> (texture-coordinate aware, so a level indexes the part's own vertices) with
/// <see cref="FoliageLodBuilder"/>'s measures, cached on disk (<see cref="Root"/>), and put among the file's levels by the distance the screen-size
/// rule gives (<see cref="Distances"/>, the rule of <see cref="FoliageScreenLod"/>).
/// </summary>
public static class ObjectLodGen
{
    /// <summary>
    /// The switch: on by default (the <c>object-lod-gen</c> A/B turns it off, and nothing is generated); off draws the file's levels only.
    /// </summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>
    /// Bumped when the simplifier, the steps or the error measure change (the disk cache's key).
    /// </summary>
    public const int Version = 6;

    /// <summary>
    /// The steps (share of a part's triangles), floor per part, limits and the texture-coordinate guard objects are built with.
    /// </summary>
    public static readonly FoliageLodBuilder.Settings Settings = new([0.5f, 0.25f, 0.12f, 0.06f], 24, 0.03f, 0.7f, 0.85f, true, true)
    {
        MinBoundaryCos = 0.99f,
    };

    /// <summary>
    /// Meshes with fewer triangles (all parts) get no levels.
    /// </summary>
    public const int MinTriangles = 1500;

    /// <summary>
    /// How many pixels a generated level may deviate from the original surface.
    /// </summary>
    public static float Tolerance { get; set; } = 0.5f;

    /// <summary>
    /// Square pixels under which a mean triangle counts as not seen, and the multiple of the tolerance a level may deviate by then (as the foliage's
    /// <c>screen-lod</c>).
    /// </summary>
    public static float TriPixels { get; set; } = 1f;

    /// <summary>
    /// The multiple of the tolerance a level may deviate by when its mean triangle is under <see cref="TriPixels"/> (see there).
    /// </summary>
    public static float Multiple { get; set; } = 1.5f;

    /// <summary>
    /// How many radii one radian of shading deviation counts as in a level's deviation (as <c>FoliageRenderer.LodNormalWeight</c>).
    /// </summary>
    public static float NormalWeight { get; set; } = 0.004f;

    /// <summary>
    /// The object LOD bias of the settings (the inverse of the "Object LOD distance x" slider, set each frame). Above 1 it brings the levels nearer,
    /// a mesh file's own ones only as far as <see cref="LodCurve.Near"/> lets them.
    /// </summary>
    public static float Bias { get; set; } = 1;

    /// <summary>
    /// How many pixels a mesh file's own level may stray from the original surface, per unit of <see cref="Bias"/>, where the bias draws it nearer
    /// than the file says (an engine choice: 8 pixels at the lowest setting, where the generated levels may stray by 2).
    /// </summary>
    public static float FileTolerance { get; set; } = 2f;

    /// <summary>
    /// The disk cache of the levels: <c>MEITOU_OBJECT_LOD_CACHE</c>, else <see cref="LoadCaches.Root"/>'s <c>objlods</c>.
    /// </summary>
    public static string Root
    {
        get => s_root ?? Environment.GetEnvironmentVariable("MEITOU_OBJECT_LOD_CACHE") ?? LoadCaches.Folder("objlods");
        set => s_root = value;
    }

    /// <summary>
    /// The folder <see cref="Root"/> was set to; null for the default.
    /// </summary>
    static string? s_root;

    /// <summary>
    /// Counters for the load-time report: meshes built, read from the cache, and the milliseconds the builds took (all threads summed).
    /// </summary>
    public static int Built, Cached, Skipped;

    /// <summary>
    /// The <see cref="System.Diagnostics.Stopwatch"/> ticks the builds took, all threads summed (see <see cref="Built"/>).
    /// </summary>
    public static long BuildTicks;

    /// <summary>
    /// One level of a mesh's merged list: from the file or generated, which of those, where it starts and how many triangles it has.
    /// </summary>
    public readonly record struct Entry(bool Generated, int Source, float Distance, int Triangles);

    /// <summary>
    /// The merged levels of a mesh and the two ways to pick among them (<see cref="LodCurve"/>).
    /// </summary>
    public sealed class Plan
    {
        /// <summary>
        /// The merged levels, the file's first.
        /// </summary>
        public required Entry[] Levels;

        /// <summary>
        /// How a draw picks among them, with or without the generated ones.
        /// </summary>
        public required LodCurve Curve;

        /// <summary>
        /// The generated levels' index lists (from the cache or built).
        /// </summary>
        public required FoliageLodSet Set;
    }

    /// <summary>
    /// Each mesh's plan by pixel scale and key (null: no generated levels), made once per scale and kept.
    /// </summary>
    static readonly ConcurrentDictionary<int, ConcurrentDictionary<string, Plan?>> Plans = new();

    /// <summary>
    /// The generated levels by cache file (null: the mesh gets none), shared by every mesh name with the same content: the first to ask makes them,
    /// one that asks meanwhile waits for it.
    /// </summary>
    static readonly ConcurrentDictionary<string, Lazy<FoliageLodSet?>> Sets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// How far each level of a mesh file strays from its level 0 (mesh units, level 0 first), by mesh key.
    /// </summary>
    static readonly ConcurrentDictionary<string, float[]> Strays = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The plan of a mesh (null: it gets no generated levels), made once per mesh and pixel scale and kept, so a mesh remade with another
    /// finest level keeps its level numbers. Only a mesh of unskinned parts without manual levels qualifies.
    /// </summary>
    /// <param name="variant">The disk cache's name part for how the mesh was decoded (<see cref="MeshWeld.CacheVariant"/>).</param>
    public static Plan? PlanFor(string key, string path, Model model, float radius, IReadOnlyList<MeshLodLevel> fileLevels, float pixelsPerRadian,
        string variant = "")
    {
        if (!Enabled) return null;
        int scale = Math.Max(1, (int)MathF.Round(pixelsPerRadian));
        var map = Plans.GetOrAdd(scale, _ => new ConcurrentDictionary<string, Plan?>(StringComparer.OrdinalIgnoreCase));
        if (map.TryGetValue(key, out var known)) return known;
        var plan = Make(path, model, radius, fileLevels, pixelsPerRadian, variant);
        map[key] = plan;
        return plan;
    }

    /// <summary>
    /// Makes a mesh's plan: none for a mesh with skinned parts, manual levels or fewer than <see cref="MinTriangles"/> triangles; else its generated
    /// levels (<see cref="Load"/>) merged with the file's.
    /// </summary>
    static Plan? Make(string path, Model model, float radius, IReadOnlyList<MeshLodLevel> fileLevels, float pixelsPerRadian, string variant)
    {
        var parts = model.Parts.Where(p => p.Indices.Length > 0).ToList();
        if (parts.Count == 0 || parts.Any(p => p.Skinned) || fileLevels.Any(l => l.ManualMesh is not null))
        {
            Interlocked.Increment(ref Skipped);
            return null;
        }
        int full = parts.Sum(p => p.Indices.Length / 3);
        if (full < MinTriangles)
        {
            Interlocked.Increment(ref Skipped);
            return null;
        }
        var set = Load(path, model, radius, variant);
        if (set is null) return null;
        var file = FileTriangles(model, fileLevels);
        var generated = Distances(set, TriangleExtent(parts), radius, pixelsPerRadian);
        return Merge(fileLevels.Select(l => l.Distance).ToArray(), file, generated, set.Triangles, set);
    }

    /// <summary>
    /// The mesh's generated levels: from an earlier mesh with the same content or the disk cache, else built and saved there (null when the mesh
    /// file cannot be read). They are kept by content alone: a code mod writes its meshes again under new names, most of them unchanged.
    /// </summary>
    static FoliageLodSet? Load(string path, Model model, float radius, string variant)
    {
        byte[] digest;
        try { digest = FoliageLodCache.DigestOf(path); }
        catch (IOException) { return null; }
        string file = FoliageLodCache.PathForDigest("", digest, Root, Version, variant);
        var made = new Lazy<FoliageLodSet?>(() => ReadOrBuild(file, FoliageLodCache.PathForDigest(path, digest, Root, Version, variant), model,
                radius));
        var kept = Sets.GetOrAdd(file, made);
        if (kept != made) Interlocked.Increment(ref Cached);
        try { return kept.Value; }
        catch
        {
            Sets.TryRemove(new(file, kept));   // a Lazy keeps its exception: the next mesh with this content tries again
            throw;
        }
    }

    /// <summary>
    /// The LOD value from which each level of a mesh file (level 0 first) strays by no more than <see cref="FileTolerance"/>, for
    /// <see cref="LodCurve.Near"/>. Some of Kenshi's files lose whole pieces at their reduced levels (the Skeleton Limb Bench its limbs, floors half
    /// of their few triangles), which shows when the levels are brought nearer. For an instance of scale 1, as <see cref="Distances"/>. Measured once
    /// per mesh and kept on disk beside the generated levels; null where the bias of now (1 or less) does not ask for it.
    /// </summary>
    public static float[]? FileNear(string key, string path, Model model, float radius, IReadOnlyList<MeshLodLevel> fileLevels, float pixelsPerRadian,
        string variant)
    {
        var result = new float[fileLevels.Count];
        if (fileLevels.Count < 2 || fileLevels.Any(l => l.ManualMesh is not null)) return result;
        if (!Strays.TryGetValue(key, out var strays))
        {
            if (Bias <= 1) return null;
            strays = LoadStrays(path, model, fileLevels, variant);
            Strays[key] = strays;
        }
        for (int l = 1; l < result.Length && l < strays.Length; l++) result[l] = strays[l] * pixelsPerRadian / FileTolerance - radius;
        return result;
    }

    /// <summary>
    /// The file levels' deviations (<see cref="Strays"/>) from the disk cache, else measured and saved there.
    /// </summary>
    static float[] LoadStrays(string path, Model model, IReadOnlyList<MeshLodLevel> fileLevels, string variant)
    {
        string? file = null;
        try
        {
            file = Path.ChangeExtension(FoliageLodCache.PathForDigest("", FoliageLodCache.DigestOf(path), Root, FoliageLodBuilder.Version, variant),
                ".stray");
            if (File.Exists(file) && File.ReadAllBytes(file) is { } bytes && bytes.Length == fileLevels.Count * sizeof(float))
                return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var strays = MeasureStrays(model, fileLevels);
        if (file is null) return strays;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temporary = $"{file}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(temporary, System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(strays).ToArray());
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return strays;
    }

    /// <summary>
    /// How far each file level strays from level 0 (<see cref="FoliageLodBuilder.Measure"/>), the worst of the parts.
    /// </summary>
    static float[] MeasureStrays(Model model, IReadOnlyList<MeshLodLevel> fileLevels)
    {
        var result = new float[fileLevels.Count];
        foreach (var part in model.Parts)
        {
            if (part.Indices.Length == 0) continue;
            uint[] before = part.Indices;
            float stray = 0;
            for (int l = 1; l < result.Length; l++)
            {
                var own = LevelIndices(part, fileLevels[l], before);
                if (own != before && !own.AsSpan().SequenceEqual(before))
                    stray = Math.Max(stray, FoliageLodBuilder.Measure(part.Vertices, part.Indices, own, twoSided: true).Distance);
                before = own;
                result[l] = Math.Max(result[l], stray);
            }
        }
        return result;
    }

    /// <summary>
    /// The levels in cache file <paramref name="file"/>, else built and saved there. A file under the mesh's own name
    /// (<paramref name="named"/>), as older versions wrote them, is renamed and used.
    /// </summary>
    static FoliageLodSet? ReadOrBuild(string file, string named, Model model, float radius)
    {
        if (!File.Exists(file) && File.Exists(named))
        {
            try { File.Move(named, file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var parts = model.Parts.Count(p => p.Indices.Length > 0);
        var (hit, cached) = FoliageLodCache.TryLoad(file, parts, Version);
        if (hit)
        {
            Interlocked.Increment(ref Cached);
            return cached;
        }
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        var built = FoliageLodBuilder.Build(model, radius, Settings);
        Interlocked.Add(ref BuildTicks, System.Diagnostics.Stopwatch.GetTimestamp() - start);
        Interlocked.Increment(ref Built);
        FoliageLodCache.Save(file, built, parts, Version);
        return built;
    }

    /// <summary>
    /// The mean triangle edge of a mesh's parts (mesh units): the square root of their mean area.
    /// </summary>
    public static float TriangleExtent(IReadOnlyList<ModelPart> parts)
    {
        double area = 0;
        long triangles = 0;
        foreach (var part in parts)
            for (int t = 0; t + 2 < part.Indices.Length; t += 3)
            {
                var a = part.Vertices[part.Indices[t]].Position;
                area += Vector3.Cross(part.Vertices[part.Indices[t + 1]].Position - a,
                    part.Vertices[part.Indices[t + 2]].Position - a).Length() * 0.5;
                triangles++;
            }
        return FoliageScreenLod.TriangleExtent(area, (int)Math.Min(triangles, int.MaxValue));
    }

    /// <summary>
    /// The one way to read a part's triangles at a level: the level's own list for its submesh, or the level before's
    /// (<paramref name="before"/>) where it has none or no triangle list; never index <see cref="MeshLodLevel.Indices"/> directly.
    /// </summary>
    internal static uint[] LevelIndices(ModelPart part, MeshLodLevel level, uint[] before)
    {
        var own = part.SubMeshIndex < level.Indices.Count ? level.Indices[part.SubMeshIndex] : null;
        return own is { Length: > 0 } && own.Length % 3 == 0 ? own : before;
    }

    /// <summary>
    /// The triangles of each file level (level 0 first), summed over the parts (<see cref="LevelIndices"/>).
    /// </summary>
    public static int[] FileTriangles(Model model, IReadOnlyList<MeshLodLevel> levels)
    {
        var result = new int[levels.Count];
        foreach (var part in model.Parts)
        {
            var indices = part.Indices;
            result[0] += indices.Length / 3;
            for (int l = 1; l < levels.Count; l++)
            {
                indices = LevelIndices(part, levels[l], indices);
                result[l] += indices.Length / 3;
            }
        }
        return result;
    }

    /// <summary>
    /// The value (the game's LOD distance: camera to the bounds' centre minus the radius) from which each generated level is used, level 0 first (0):
    /// the screen-size rule of the foliage (<see cref="FoliageScreenLod.EffectiveErrors"/>): a level is used where its deviation (and shading
    /// deviation weighed as radii) is under
    /// <see cref="Tolerance"/> pixels, or under <see cref="Multiple"/> times that where the level before has triangles under <see cref="TriPixels"/>
    /// square pixels. For an instance of scale 1; the distance to the centre is <c>error * radius * pixelsPerRadian / tolerance</c>, less the radius.
    /// </summary>
    public static float[] Distances(FoliageLodSet set, float triangleExtent, float radius, float pixelsPerRadian)
    {
        int n = set.Levels;
        var relative = new float[n];
        var subPixel = new float[n];
        for (int k = 0; k < n; k++)
        {
            if (k > 0) relative[k] = Math.Max(relative[k - 1], Math.Max(set.Errors[k] / radius, NormalWeight * set.NormalAngles[k]));
            subPixel[k] = FoliageScreenLod.SubPixelDistance(FoliageScreenLod.LevelExtent(triangleExtent, set.Triangles[0], set.Triangles[k]) / radius,
                TriPixels);
        }
        var errors = FoliageScreenLod.EffectiveErrors(relative, subPixel, Tolerance, Multiple);
        var result = new float[n];
        for (int k = 1; k < n; k++)
        {
            float distance = errors[k] * radius * pixelsPerRadian / Tolerance - radius;
            result[k] = Math.Max(distance, result[k - 1] + 1e-3f);
        }
        return result;
    }

    /// <summary>
    /// The merged level list. <paramref name="file"/> are the file's level distances (level 0 first) with their triangles,
    /// <paramref name="generated"/> the generated ones (level 0 is the original, the same mesh). Two ways through it: the generated one takes, by
    /// ascending distance, every level (file or generated) with fewer triangles than the one before it (a generated level at most <c>0.85</c> of it);
    /// the plain one only the file's levels (the switch off). The merged list holds both, by distance.
    /// </summary>
    public static Plan Merge(float[] fileDistances, int[] fileTriangles, float[] generatedDistances, int[] generatedTriangles, FoliageLodSet set)
    {
        var candidates = new List<Entry>();
        for (int k = 1; k < fileDistances.Length; k++) candidates.Add(new Entry(false, k, fileDistances[k], fileTriangles[k]));
        for (int k = 1; k < generatedDistances.Length; k++) candidates.Add(new Entry(true, k, generatedDistances[k], generatedTriangles[k]));
        candidates = [.. candidates.OrderBy(c => c.Distance).ThenBy(c => c.Triangles)];
        var viaGenerated = new HashSet<Entry>();
        int last = fileTriangles[0];
        foreach (var c in candidates)
            if (c.Generated ? c.Triangles <= last * 0.85 : c.Triangles < last)
            {
                viaGenerated.Add(c);
                last = c.Triangles;
            }
        var merged = new List<Entry> { new(false, 0, 0, fileTriangles[0]) };
        merged.AddRange(candidates.Where(c => !c.Generated || viaGenerated.Contains(c)));
        var mapGenerated = new List<int> { 0 };
        var mapPlain = new List<int> { 0 };
        for (int i = 1; i < merged.Count; i++)
        {
            if (viaGenerated.Contains(merged[i])) mapGenerated.Add(i);
            if (!merged[i].Generated) mapPlain.Add(i);
        }
        return new Plan
        {
            Levels = [.. merged],
            Set = set,
            Curve = new LodCurve([.. merged.Select(m => m.Distance)], [.. merged.Select(m => m.Generated)],
                    [.. mapGenerated.Select(i => merged[i].Distance)], [.. mapGenerated], [.. mapPlain.Select(i => merged[i].Distance)],
                    [.. mapPlain]),
        };
    }

    /// <summary>
    /// The merged level list as <see cref="MeshLodLevel"/>s: the file's levels as they are, the generated ones with the set's index lists by submesh.
    /// </summary>
    public static List<MeshLodLevel> Apply(Plan plan, Model model, IReadOnlyList<MeshLodLevel> fileLevels)
    {
        var parts = model.Parts.Where(p => p.Indices.Length > 0).ToList();
        int submeshes = Math.Max(fileLevels[0].Indices.Count, model.Parts.Count == 0 ? 0 : model.Parts.Max(p => p.SubMeshIndex) + 1);
        var result = new List<MeshLodLevel>(plan.Levels.Length) { fileLevels[0] };
        for (int i = 1; i < plan.Levels.Length; i++)
        {
            var e = plan.Levels[i];
            if (!e.Generated)
            {
                result.Add(fileLevels[e.Source]);
                continue;
            }
            var indices = new uint[]?[submeshes];
            for (int p = 0; p < parts.Count; p++) indices[parts[p].SubMeshIndex] = plan.Set.Indices[p][e.Source - 1];
            result.Add(new MeshLodLevel(e.Distance, indices));
        }
        return result;
    }
}

/// <summary>
/// How an object picks among the levels of its mesh: the level distances (the game's LOD value), either all of the merged list
/// (<see cref="ObjectLodGen.Enabled"/>) or the file's only, each with the merged index of its levels. A mesh without generated levels has one list.
/// </summary>
public sealed class LodCurve(float[] all, bool[] isGenerated, float[] generated, int[] generatedMap, float[] plain, int[] plainMap)
{
    /// <summary>
    /// A list of distances to pick among with the merged level of each.
    /// </summary>
    sealed record Picks(float Bias, float[] Distances, int[] Map);

    /// <summary>
    /// The list with the generated levels, and the file's only.
    /// </summary>
    readonly Picks _generated = new(1, generated, generatedMap), _plain = new(1, plain, plainMap);

    /// <summary>
    /// Both lists with the file's levels held back (<see cref="HeldBack"/>), each remade when <see cref="ObjectLodGen.Bias"/> changes.
    /// </summary>
    Picks? _heldGenerated, _heldPlain;

    /// <summary>
    /// A mesh with only the distances it came with.
    /// </summary>
    public static LodCurve Of(float[] distances)
    {
        int[] identity = [.. Enumerable.Range(0, distances.Length)];
        return new LodCurve(distances, new bool[distances.Length], distances, identity, distances, identity);
    }

    /// <summary>
    /// The same curve with its file levels held back (<see cref="Near"/>): <paramref name="fileNear"/> is <see cref="ObjectLodGen.FileNear"/>, one
    /// value per level of the file (null: not measured).
    /// </summary>
    public LodCurve With(float[]? fileNear)
    {
        float[]? near = null;
        if (fileNear is not null)
        {
            near = new float[all.Length];
            for (int i = 0, file = 0; i < near.Length; i++)
                if (!isGenerated[i] && file < fileNear.Length) near[i] = fileNear[file++];
        }
        return new LodCurve(all, isGenerated, generated, generatedMap, plain, plainMap) { Near = near };
    }

    /// <summary>
    /// The distances of every merged level.
    /// </summary>
    public float[] All => all;

    /// <summary>
    /// For each merged level, the LOD value from which a mesh file's own level is close enough to the original to be drawn nearer than the file says
    /// (<see cref="ObjectLodGen.FileNear"/>; 0 for a generated one); null while not measured: a bias then brings every level nearer alike.
    /// </summary>
    public float[]? Near { get; private init; }

    /// <summary>
    /// The list picked from: with the generated levels when <see cref="ObjectLodGen.Enabled"/>, else the file's only.
    /// </summary>
    Picks Active => ObjectLodGen.Enabled ? Held(_generated, ref _heldGenerated) : Held(_plain, ref _heldPlain);

    /// <summary>
    /// <paramref name="picks"/> as it is at the bias of now: itself up to 1, above it with the file's levels held back (kept in
    /// <paramref name="held"/>).
    /// </summary>
    Picks Held(Picks picks, ref Picks? held)
    {
        float bias = ObjectLodGen.Bias;
        if (bias <= 1 || Near is null) return picks;
        var kept = held;
        if (kept is null || kept.Bias != bias) held = kept = HeldBack(picks, bias);
        return kept;
    }

    /// <summary>
    /// The list for a value times <paramref name="bias"/> with a file's level coming no nearer than <see cref="Near"/>, but never later than the
    /// file says. A level that a coarser one overtakes this way is left out, so a generated level does not wait for a file's.
    /// </summary>
    Picks HeldBack(Picks picks, float bias)
    {
        var distances = new List<float>();
        var map = new List<int>();
        float next = float.PositiveInfinity;
        for (int i = picks.Map.Length - 1; i > 0; i--)
        {
            float d = picks.Distances[i], held = Math.Max(d, Math.Min(d * bias, Near![picks.Map[i]]));
            if (held >= next) continue;
            distances.Insert(0, next = held);
            map.Insert(0, picks.Map[i]);
        }
        return new Picks(bias, [0, .. distances], [0, .. map]);
    }

    /// <summary>
    /// The merged level for a LOD value (<see cref="MeshLod.Select(ReadOnlySpan{float}, float)"/>).
    /// </summary>
    public int Select(float value)
    {
        var active = Active;
        return active.Map[MeshLod.Select(active.Distances, value)];
    }

    /// <summary>
    /// The pair of levels to draw (<see cref="MeshLod.Blend"/>), as merged level numbers. A generated level is never cross-faded (its deviation is
    /// held under a pixel or two, and the dither of two near-identical levels shows as grain), so a pair with one switches at the distance, as the
    /// foliage's levels do.
    /// </summary>
    public LodBlend Blend(float value)
    {
        var active = Active;
        var b = MeshLod.Blend(active.Distances, value);
        var map = active.Map;
        int lower = map[b.Lower], upper = map[b.Upper];
        if (b.IsBlending && (isGenerated[lower] || isGenerated[upper])) lower = upper = map[MeshLod.Select(active.Distances, value)];
        return new LodBlend(lower, upper, lower == upper ? 0 : b.T);
    }

    /// <summary>
    /// The finest merged level that either way of picking can draw at a LOD value (<see cref="ObjectMeshCache.LevelFor"/>): what a mesh has to hold,
    /// so that switching
    /// <see cref="ObjectLodGen.Enabled"/> (the A/B switch) does not make every mesh remake itself. The file's own list counts as it is without the
    /// holding back, which would keep the finest level of a mesh that draws a generated one.
    /// </summary>
    public int LevelFor(float value)
    {
        float v = Math.Max(value, 0) / 1.07f;
        var withGenerated = Held(_generated, ref _heldGenerated);
        return Math.Min(withGenerated.Map[MeshLod.Select(withGenerated.Distances, v)], plainMap[MeshLod.Select(plain, v)]);
    }
}