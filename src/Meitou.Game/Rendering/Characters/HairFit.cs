using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// Dynamic procedural SDF hair-fitting under headgear (Graphics → Characters <c>hairfit</c> switch, docs/character-renderer.md): caches per-headgear
/// 40×40×40 <see cref="HeadgearSdf"/> volumes in <c>Head</c>-bone local space, classifies headgear (full enclosure vs. open crown/hood vs. face
/// accessory), hashes quantized head morphs for deformed vertex-buffer caching, and invokes <see cref="HairDeformer"/> on worker threads.
/// </summary>
public static class HairFit
{
    #region State

    /// <summary>
    /// Backing field of <see cref="Enabled"/> (on by default in the Meitou look; off in Faithful).
    /// </summary>
    static bool s_enabled = true;

    /// <summary>
    /// Incremented whenever <see cref="Enabled"/> changes so <see cref="CharacterRenderer"/> rebuilds hatted looks live.
    /// </summary>
    static int s_version;

    /// <summary>
    /// Cached 40×40×40 headgear SDFs keyed by headgear mesh, body mesh, quantized head origin and head-bone bitmask.
    /// </summary>
    static readonly ConcurrentDictionary<SdfKey, HeadgearSdf?> Sdfs = new();

    /// <summary>
    /// Cached morphed <see cref="HeadModel"/> (ellipsoid bounds + exact head triangle surface) keyed by body mesh, quantized head origin, head-bone
    /// bitmask and quantized head-morph hash.
    /// </summary>
    static readonly ConcurrentDictionary<HeadKey, HeadModel> Heads = new();

    /// <summary>
    /// Quantized head pose weights stored by their deterministic 64-bit FNV-1a hash (<see cref="Spec.HeadMorphHash"/>).
    /// </summary>
    static readonly ConcurrentDictionary<ulong, IReadOnlyDictionary<string, float>> MorphsByHash = new();

    /// <summary>
    /// Whether dynamic procedural hair fitting under headgear is active (false: vanilla binary hair culling).
    /// </summary>
    public static bool Enabled
    {
        get => Volatile.Read(ref s_enabled);
        set
        {
            if (Volatile.Read(ref s_enabled) == value) return;
            Volatile.Write(ref s_enabled, value);
            Interlocked.Increment(ref s_version);
        }
    }

    /// <summary>
    /// Change counter bumped on each <see cref="Enabled"/> toggle for live <see cref="CharacterRenderer"/> invalidation.
    /// </summary>
    internal static int Version => Volatile.Read(ref s_version);

    #endregion

    #region Keys and decisions

    /// <summary>
    /// Cache key for a headgear mesh's head-local SDF.
    /// </summary>
    readonly record struct SdfKey(string HeadgearPath, string BodyPath, int HeadOriginX, int HeadOriginY, int HeadOriginZ, ulong HeadBones);

    /// <summary>
    /// Cache key for a body mesh's (optionally morphed) inner skull bounds and exact head skin surface.
    /// </summary>
    readonly record struct HeadKey(string BodyPath, int HeadOriginX, int HeadOriginY, int HeadOriginZ, ulong HeadBones, ulong HeadMorphHash);

    /// <summary>
    /// Cached morphed skull bounds paired with the exact head/upper-neck triangle surface used by <see cref="HairDeformer"/>.
    /// </summary>
    readonly record struct HeadModel(HeadBounds Bounds, HeadSurface? Surface);

    /// <summary>
    /// Cache key for a deformed hair vertex buffer in <see cref="CharacterContent"/>: uniquely identifies the headgear mesh, body skull reference,
    /// quantized <c>Head</c>-bone origin, head-bone mask and quantized head morphs.
    /// </summary>
    internal sealed record Spec(string HeadgearPath, string BodyPath, int HeadOriginX, int HeadOriginY, int HeadOriginZ, ulong HeadMorphHash,
        ulong HeadBones)
    {
        /// <summary>
        /// Quantized <c>Head</c>-bone bind origin in model space.
        /// </summary>
        public Vector3 HeadOrigin => new(HeadOriginX * 0.01f, HeadOriginY * 0.01f, HeadOriginZ * 0.01f);
    }

    /// <summary>
    /// Resolved hair state for one <see cref="CharacterAppearance"/>: optional procedural <see cref="Fit"/>, the <see cref="EffectiveHair"/> record
    /// whose scalp head-overlay texture should render on the body, and <see cref="RestoredPart"/> when a hat-hidden hair part is restored.
    /// </summary>
    internal readonly record struct Decision(Spec? Fit, GameRecord? EffectiveHair, CharacterPart? RestoredPart);

    #endregion

    #region Resolution and fitting

    /// <summary>
    /// Whether <paramref name="c"/> wears a hat and has hair (visible or hat-hidden) that may need dynamic hair fitting.
    /// </summary>
    internal static bool AppliesTo(CharacterAppearance c) =>
        Enabled && c.Animal is null && !c.Headless && (c.Hair is not null || c.HiddenHair is not null) && FindHatPart(c) is not null;

    /// <summary>
    /// Non-blocking check used on the render thread by <see cref="CharacterContent"/>: returns whether the headgear SDF for <paramref name="c"/> is
    /// already cached and, if so, outputs the resolved <see cref="Decision"/> without performing disk I/O or voxelization.
    /// </summary>
    internal static bool TryPeekDecision(CharacterAppearance c, Vector3 headOrigin, ulong headBones, string bodyPath,
        Func<string, string?> findMesh, out Decision decision)
    {
        decision = new Decision(null, c.Hair, null);
        if (!AppliesTo(c)) return true;

        var hatPart = FindHatPart(c);
        if (hatPart is null || findMesh(hatPart.Mesh) is not { } hatPath) return true;
        if (c.Hair is null && hatPart.Record.GetBool("force hide hair")) return true;

        var (ox, oy, oz) = QuantizeOrigin(headOrigin);
        var sdfKey = new SdfKey(hatPath, bodyPath, ox, oy, oz, headBones);
        if (!Sdfs.TryGetValue(sdfKey, out var sdf)) return false;

        decision = DecideFromSdf(c, sdf, hatPath, bodyPath, ox, oy, oz, headBones);
        return true;
    }

    /// <summary>
    /// Classifies <paramref name="c"/>'s worn headgear (building and caching its 40×40×40 <see cref="HeadgearSdf"/> if needed) and returns whether
    /// hair should be hidden, shown untouched, or deformed via <see cref="Spec"/>. Safe to call on worker threads.
    /// </summary>
    internal static Decision Resolve(CharacterAppearance c, SkeletonRig rig, string bodyPath, Func<string, string?> findMesh)
    {
        if (!AppliesTo(c)) return new Decision(null, c.Hair, null);

        var hatPart = FindHatPart(c);
        if (hatPart is null || findMesh(hatPart.Mesh) is not { } hatPath) return new Decision(null, c.Hair, null);
        if (c.Hair is null && hatPart.Record.GetBool("force hide hair")) return new Decision(null, null, null);

        if (!TryHeadFrame(rig, out var origin, out ulong headBones)) return new Decision(null, c.Hair, null);

        var (ox, oy, oz) = QuantizeOrigin(origin);
        var sdf = GetOrBuildSdf(hatPath, bodyPath, ox, oy, oz, headBones);
        return DecideFromSdf(c, sdf, hatPath, bodyPath, ox, oy, oz, headBones);
    }

    /// <summary>
    /// Applies <paramref name="spec"/> to a freshly loaded hair <see cref="OgreMesh"/> in place on a worker thread, returning the deformed vertex
    /// count and per-block interior shadowing AO factors.
    /// </summary>
    internal static HairDeformResult Apply(OgreMesh hairMesh, Spec spec)
    {
        var sdf = GetOrBuildSdf(spec.HeadgearPath, spec.BodyPath, spec.HeadOriginX, spec.HeadOriginY, spec.HeadOriginZ, spec.HeadBones);
        if (sdf is null || !sdf.HasGrid) return new HairDeformResult(0, null);

        var head = GetOrBuildHead(spec.BodyPath, spec.HeadOriginX, spec.HeadOriginY, spec.HeadOriginZ, spec.HeadBones, spec.HeadMorphHash);
        return HairDeformer.Deform(hairMesh, sdf, head.Bounds, head.Surface);
    }

    /// <summary>
    /// Computes a deterministic 64-bit quantized hash of <paramref name="c"/>'s head-affecting morph weights and head bone sliders (0 when neutral),
    /// and registers the quantized pose dictionary in <see cref="MorphsByHash"/> when non-neutral.
    /// </summary>
    public static ulong ComputeHeadMorphHash(CharacterAppearance c)
    {
        Dictionary<string, float>? quantized = null;
        ulong hash = 14695981039346656037UL;
        bool any = false;

        if (c.PoseWeights.Count > 0)
        {
            foreach (var (name, raw) in c.PoseWeights.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                float q = MathF.Round(raw * 20f) * 0.05f;
                if (MathF.Abs(q) < 0.025f) continue;

                quantized ??= new Dictionary<string, float>(StringComparer.Ordinal);
                quantized[name] = q;
                HashString(ref hash, name);
                HashInt(ref hash, (int)MathF.Round(q * 20f));
                any = true;
            }
        }

        // Quantize non-neutral head sliders (100 = neutral, 5-unit buckets) so extreme head scaling/shape creates a distinct cache key.
        var sliders = c.Shape?.Sliders ?? (IReadOnlyDictionary<string, float>?)c.Body?.Floats;
        if (sliders is not null)
        {
            foreach (string key in (ReadOnlySpan<string>)["Head size", "Head shape", "Jaw"])
            {
                if (!sliders.TryGetValue(key, out float raw)) continue;
                int bucket = (int)MathF.Round((raw - 100f) / 5f);
                if (bucket == 0) continue;

                HashString(ref hash, key);
                HashInt(ref hash, bucket);
                any = true;
            }
        }

        if (!any) return 0UL;
        if (quantized is not null) MorphsByHash.TryAdd(hash, quantized);
        return hash;
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Converts a resolved <paramref name="sdf"/> into the final <see cref="Decision"/> for <paramref name="c"/>.
    /// </summary>
    static Decision DecideFromSdf(CharacterAppearance c, HeadgearSdf? sdf, string hatPath, string bodyPath, int ox, int oy, int oz,
        ulong headBones)
    {
        if (sdf is null) return new Decision(null, c.Hair, null);

        if (sdf.Kind == HeadgearKind.FullEnclosure)
        {
            // Full enclosure hides hair when FCS hide hair is true; if FCS explicitly set hide hair = false, keep hair visible untouched.
            return c.Hair is null ? new Decision(null, null, null) : new Decision(null, c.Hair, null);
        }

        ulong morphHash = ComputeHeadMorphHash(c);
        var spec = new Spec(hatPath, bodyPath, ox, oy, oz, morphHash, headBones);
        return c.Hair is not null
            ? new Decision(spec, c.Hair, null)
            : new Decision(spec, c.HiddenHair, c.HiddenHairPart);
    }

    /// <summary>
    /// Returns the worn hat-slot ARMOUR part of <paramref name="c"/>, or null if none is worn.
    /// </summary>
    static CharacterPart? FindHatPart(CharacterAppearance c)
    {
        foreach (var part in c.Parts)
        {
            if (part.Mode == AttachMode.SharedSkeleton && part.Slot == AttachSlot.Hat && part.Record.Type == FcsRecordType.Armour)
                return part;
        }

        return null;
    }

    /// <summary>
    /// Extracts the <c>Head</c>-bone bind origin and head-subtree bone bitmask from <paramref name="rig"/> via <see cref="BigHeadMode.RigOf"/>.
    /// </summary>
    internal static bool TryHeadFrame(SkeletonRig rig, out Vector3 origin, out ulong headBones)
    {
        var headRig = BigHeadMode.RigOf(rig);
        if (headRig.HeadBone < 0 || headRig.HeadBone >= rig.BindPosition.Length)
        {
            origin = Vector3.Zero;
            headBones = 0;
            return false;
        }

        origin = rig.BindPosition[headRig.HeadBone];
        ulong mask = 0;
        foreach (int b in headRig.Bones)
            if ((uint)b < 64) mask |= 1UL << b;

        headBones = mask;
        return true;
    }

    /// <summary>
    /// Quantizes a bind-pose head origin to 0.01 model units (1 mm) for stable cache keys.
    /// </summary>
    static (int X, int Y, int Z) QuantizeOrigin(Vector3 origin) =>
        ((int)MathF.Round(origin.X * 100f), (int)MathF.Round(origin.Y * 100f), (int)MathF.Round(origin.Z * 100f));

    /// <summary>
    /// Builds or fetches the cached 40×40×40 <see cref="HeadgearSdf"/> for one headgear mesh.
    /// </summary>
    static HeadgearSdf? GetOrBuildSdf(string hatPath, string bodyPath, int ox, int oy, int oz, ulong headBones) =>
        Sdfs.GetOrAdd(new SdfKey(hatPath, bodyPath, ox, oy, oz, headBones), static key =>
        {
            var hat = ArmourClipFix.ReferenceMesh(key.HeadgearPath);
            if (hat is null) return null;

            var head = GetOrBuildHead(key.BodyPath, key.HeadOriginX, key.HeadOriginY, key.HeadOriginZ, key.HeadBones, 0UL);
            return HeadgearSdfBuilder.Build(hat, head.Bounds);
        });

    /// <summary>
    /// Builds or fetches the cached inner skull <see cref="HeadModel"/> for a body mesh and quantized head-morph hash.
    /// </summary>
    static HeadModel GetOrBuildHead(string bodyPath, int ox, int oy, int oz, ulong headBones, ulong morphHash) =>
        Heads.GetOrAdd(new HeadKey(bodyPath, ox, oy, oz, headBones, morphHash), static key =>
        {
            var origin = new Vector3(key.HeadOriginX * 0.01f, key.HeadOriginY * 0.01f, key.HeadOriginZ * 0.01f);
            var body = ArmourClipFix.ReferenceMesh(key.BodyPath);
            if (body is null) return new HeadModel(HeadBounds.Default(origin), null);

            MorphsByHash.TryGetValue(key.HeadMorphHash, out var poses);
            Func<ushort, bool>? isHead = key.HeadBones != 0 ? bone => bone < 64 && (key.HeadBones & (1UL << bone)) != 0 : null;
            var bounds = HeadBounds.FromBody(body, origin, isHead, poses);
            var surface = HeadSurface.FromBody(body, origin, isHead, poses, bounds.SkullCenter);
            return new HeadModel(bounds, surface);
        });

    /// <summary>
    /// Mixes an ASCII/UTF-16 string into FNV-1a 64-bit <paramref name="hash"/>.
    /// </summary>
    static void HashString(ref ulong hash, string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            hash ^= text[i];
            hash *= 1099511628211UL;
        }

        hash ^= 0xFF;
        hash *= 1099511628211UL;
    }

    /// <summary>
    /// Mixes a 32-bit integer into FNV-1a 64-bit <paramref name="hash"/>.
    /// </summary>
    static void HashInt(ref ulong hash, int value)
    {
        uint u = unchecked((uint)value);
        for (int i = 0; i < 4; i++)
        {
            hash ^= (u >> (i * 8)) & 0xFF;
            hash *= 1099511628211UL;
        }
    }

    #endregion
}
