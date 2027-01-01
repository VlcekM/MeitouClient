using System.Buffers;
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
    /// Maximum cached headgear SDF entries retained in <see cref="Sdfs"/> before LRU eviction.
    /// </summary>
    internal const int MaxCachedSdfs = 128;

    /// <summary>
    /// Maximum cached neutral (unmorphed) <see cref="HeadModel"/> entries retained in <see cref="NeutralHeads"/> before LRU eviction.
    /// </summary>
    internal const int MaxCachedNeutralHeads = 32;

    /// <summary>
    /// Maximum cached morphed <see cref="HeadModel"/> entries retained in <see cref="MorphedHeads"/> before LRU eviction.
    /// </summary>
    internal const int MaxCachedMorphedHeads = 64;

    /// <summary>
    /// Backing field of <see cref="Enabled"/> (on by default in the Meitou look; off in Faithful).
    /// </summary>
    static bool s_enabled = true;

    /// <summary>
    /// Incremented whenever <see cref="Enabled"/> changes so <see cref="CharacterRenderer"/> rebuilds hatted looks live.
    /// </summary>
    static int s_version;

    /// <summary>
    /// Ordinal comparer used to sort pooled quantized head-morph entries without delegate allocations.
    /// </summary>
    static readonly Comparer<(string Name, int Steps)> MorphNameComparer =
        Comparer<(string Name, int Steps)>.Create(static (a, b) => string.CompareOrdinal(a.Name, b.Name));

    /// <summary>
    /// Bounded LRU cache of 40×40×40 headgear SDFs keyed by headgear mesh, body mesh, quantized head origin and head-bone bitmask.
    /// </summary>
    static readonly BoundedLazyCache<SdfKey, HeadgearSdf?> Sdfs = new(MaxCachedSdfs);

    /// <summary>
    /// Cached <see cref="HeadgearKind"/> by hat record id and body mesh name so UI toggles can read fitting decisions without I/O.
    /// </summary>
    static readonly ConcurrentDictionary<(string HatId, string BodyMesh), HeadgearKind> Kinds = new();

    /// <summary>
    /// Bounded LRU cache of neutral (unmorphed) <see cref="HeadModel"/> entries kept separate so slider drags never evict base race heads.
    /// </summary>
    static readonly BoundedLazyCache<HeadKey, HeadModel> NeutralHeads = new(MaxCachedNeutralHeads);

    /// <summary>
    /// Bounded LRU cache of morphed <see cref="HeadModel"/> entries keyed by body mesh, quantized head origin, head-bone bitmask and morph hash.
    /// </summary>
    static readonly BoundedLazyCache<HeadKey, HeadModel> MorphedHeads = new(MaxCachedMorphedHeads);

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

    /// <summary>
    /// Current entry count in <see cref="Sdfs"/>.
    /// </summary>
    internal static int CachedSdfCount => Sdfs.Count;

    /// <summary>
    /// Current entry count across <see cref="NeutralHeads"/> and <see cref="MorphedHeads"/>.
    /// </summary>
    internal static int CachedHeadCount => NeutralHeads.Count + MorphedHeads.Count;

    /// <summary>
    /// Current entry count in <see cref="MorphedHeads"/>.
    /// </summary>
    internal static int CachedMorphedHeadCount => MorphedHeads.Count;

    /// <summary>
    /// Clears all cached headgear SDFs and head surfaces (called on <see cref="CharacterContent.Dispose"/>).
    /// </summary>
    internal static void ClearCaches()
    {
        Sdfs.Clear();
        NeutralHeads.Clear();
        MorphedHeads.Clear();
        Kinds.Clear();
    }

    /// <summary>
    /// Evicts non-neutral morphed head surfaces while keeping neutral base heads (called when closing the character editor).
    /// </summary>
    internal static void ClearMorphedHeads() => MorphedHeads.Clear();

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
        /// Quantized head pose weights paired with <see cref="HeadMorphHash"/> (null when neutral or during render-thread lookup); excluded from
        /// record equality and hashing so <see cref="TryPeekDecision"/> keys match worker-resolved specs without allocating dictionaries.
        /// </summary>
        public IReadOnlyDictionary<string, float>? HeadMorphs { get; init; }

        /// <summary>
        /// Quantized <c>Head</c>-bone bind origin in model space.
        /// </summary>
        public Vector3 HeadOrigin => new(HeadOriginX * 0.01f, HeadOriginY * 0.01f, HeadOriginZ * 0.01f);

        /// <summary>
        /// Returns a copy without <see cref="HeadMorphs"/> so long-lived GPU mesh cache keys do not retain morph dictionaries.
        /// </summary>
        public Spec WithoutMorphs() => HeadMorphs is null ? this : this with { HeadMorphs = null };

        /// <inheritdoc/>
        public bool Equals(Spec? other) =>
            other is not null
            && HeadOriginX == other.HeadOriginX
            && HeadOriginY == other.HeadOriginY
            && HeadOriginZ == other.HeadOriginZ
            && HeadMorphHash == other.HeadMorphHash
            && HeadBones == other.HeadBones
            && string.Equals(HeadgearPath, other.HeadgearPath, StringComparison.Ordinal)
            && string.Equals(BodyPath, other.BodyPath, StringComparison.Ordinal);

        /// <inheritdoc/>
        public override int GetHashCode() =>
            HashCode.Combine(HeadgearPath, BodyPath, HeadOriginX, HeadOriginY, HeadOriginZ, HeadMorphHash, HeadBones);
    }

    /// <summary>
    /// Resolved hair state for one <see cref="CharacterAppearance"/>: optional procedural <see cref="Fit"/>, the <see cref="EffectiveHair"/> record
    /// whose scalp head-overlay texture should render on the body, and <see cref="RestoredPart"/> when a hat-hidden hair part is restored.
    /// </summary>
    internal readonly record struct Decision(Spec? Fit, GameRecord? EffectiveHair, CharacterPart? RestoredPart);

    #endregion

    #region Resolution and fitting

    /// <summary>
    /// Whether <paramref name="c"/> is a non-animal, headed character wearing a hat with hair (visible or hat-hidden), regardless of
    /// <see cref="Enabled"/>; headgear made to be worn over its hair (<see cref="MadeForHair"/>), a head the look hides
    /// (<see cref="CharacterAppearance.HidesHead"/>) or forced hair off (<see cref="HeadgearHairMode.Hide"/>) has no hair to fit.
    /// </summary>
    internal static bool IsCandidate(CharacterAppearance c) =>
        c.Animal is null
        && !c.Headless
        && !c.HidesHead
        && c.HeadgearHair != HeadgearHairMode.Hide
        && (c.Hair is not null || c.HiddenHair is not null)
        && FindHatPart(c) is { } hat
        && !MadeForHair(hat.Record);

    /// <summary>
    /// Whether <paramref name="hat"/> shows the hair and was made to: its maker, the base game or the mod that defines it, gave it
    /// <c>hide hair = false</c> (the Bandana, a helmet with ear slots for a mod's race). Its hair is drawn as modelled, as in the original. A hat
    /// made to hide the hair, which another mod changed to show it, was not shaped for hair and is fitted like any other.
    /// </summary>
    static bool MadeForHair(GameRecord hat) => !hat.GetBool("hide hair", true) && !hat.GetMadeBool("hide hair", true);

    /// <summary>
    /// Whether <paramref name="c"/>'s hair is currently displayed (directly or restored by <see cref="HairFit"/> for a classified open hat).
    /// </summary>
    internal static bool ShowsHair(CharacterAppearance c) => ShowsHair(c, c.HeadgearHair);

    /// <summary>
    /// Whether <paramref name="c"/>'s hair is displayed under <paramref name="overrideMode"/> (using <paramref name="overrideMode"/> instead of
    /// <see cref="CharacterAppearance.HeadgearHair"/> so client echoes stay consistent before the rebuilt appearance arrives).
    /// </summary>
    internal static bool ShowsHair(CharacterAppearance c, HeadgearHairMode overrideMode) => overrideMode switch
    {
        HeadgearHairMode.Show => true,
        HeadgearHairMode.Hide => false,
        _ => DefaultShowsHair(c),
    };

    /// <summary>
    /// Whether <paramref name="c"/>'s hair would be displayed under <see cref="HeadgearHairMode.Default"/> with the current <see cref="Enabled"/>
    /// setting.
    /// </summary>
    internal static bool DefaultShowsHair(CharacterAppearance c)
    {
        var hatPart = FindHatPart(c);
        if (hatPart is null) return true;
        if (!hatPart.Record.GetBool("hide hair", true)) return true;
        if (!Enabled || c.Animal is not null || c.Headless || c.HidesHead) return false;
        if (hatPart.Record.GetBool("force hide hair")) return false;

        return Kinds.TryGetValue((hatPart.Record.StringId, c.BodyMesh), out var kind) && kind != HeadgearKind.FullEnclosure;
    }

    /// <summary>
    /// Computes the next <see cref="HeadgearHairMode"/> that flips hair visibility relative to what is currently shown under
    /// <paramref name="overrideMode"/>, returning <see cref="HeadgearHairMode.Default"/> whenever that matches the headgear's natural state.
    /// </summary>
    internal static HeadgearHairMode NextMode(CharacterAppearance c, HeadgearHairMode overrideMode)
    {
        bool currentlyShown = ShowsHair(c, overrideMode);
        bool defaultShown = DefaultShowsHair(c);
        if (currentlyShown)
            return defaultShown ? HeadgearHairMode.Hide : HeadgearHairMode.Default;

        return defaultShown ? HeadgearHairMode.Default : HeadgearHairMode.Show;
    }

    /// <summary>
    /// Whether dynamic hair fitting applies to <paramref name="c"/> right now.
    /// </summary>
    internal static bool AppliesTo(CharacterAppearance c) => Enabled && IsCandidate(c);

    /// <summary>
    /// Non-blocking check used on the render thread by <see cref="CharacterContent"/>: returns whether the headgear SDF for <paramref name="c"/> is
    /// already cached and, if so, outputs the resolved <see cref="Decision"/> without performing disk I/O, voxelization or morph dictionary
    /// allocation.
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
        if (!Sdfs.TryPeek(sdfKey, out var sdf)) return false;

        decision = DecideFromSdf(c, sdf, hatPath, bodyPath, ox, oy, oz, headBones, includePoses: false);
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
        return DecideFromSdf(c, sdf, hatPath, bodyPath, ox, oy, oz, headBones, includePoses: true);
    }

    /// <summary>
    /// Applies <paramref name="spec"/> to a freshly loaded hair <see cref="OgreMesh"/> in place on a worker thread, returning the deformed vertex
    /// count and per-block interior shadowing AO factors.
    /// </summary>
    internal static HairDeformResult Apply(OgreMesh hairMesh, Spec spec)
    {
        var sdf = GetOrBuildSdf(spec.HeadgearPath, spec.BodyPath, spec.HeadOriginX, spec.HeadOriginY, spec.HeadOriginZ, spec.HeadBones);
        if (sdf is null || !sdf.HasGrid) return new HairDeformResult(0, null);

        var head = GetOrBuildHead(spec.BodyPath, spec.HeadOriginX, spec.HeadOriginY, spec.HeadOriginZ, spec.HeadBones, spec.HeadMorphHash,
            spec.HeadMorphs);
        return HairDeformer.Deform(hairMesh, sdf, head.Bounds, head.Surface);
    }

    /// <summary>
    /// Computes a deterministic 64-bit quantized hash of <paramref name="c"/>'s bind-pose head morph weights
    /// (<see cref="CharacterAppearance.PoseWeights"/>, 0 when neutral) with zero heap allocations. GPU bone-scale sliders are excluded because they
    /// do not alter bind-pose vertex geometry.
    /// </summary>
    public static ulong ComputeHeadMorphHash(CharacterAppearance c) => ComputeHeadMorphs(c, buildPoses: false).Hash;

    #endregion

    #region Helpers

    /// <summary>
    /// Computes the quantized head-morph hash of <paramref name="c"/> and, when <paramref name="buildPoses"/> is true and non-neutral, builds its
    /// quantized pose weight dictionary.
    /// </summary>
    static (ulong Hash, IReadOnlyDictionary<string, float>? Poses) ComputeHeadMorphs(CharacterAppearance c, bool buildPoses)
    {
        var weights = c.PoseWeights;
        if (weights.Count == 0) return (0UL, null);

        int count = 0;
        string singleName = "";
        int singleSteps = 0;
        foreach (var (name, raw) in weights)
        {
            if (!float.IsFinite(raw)) continue;

            int steps = (int)Math.Clamp(MathF.Round(raw * 20f), -100_000f, 100_000f);
            if (steps == 0) continue;

            count++;
            if (count == 1)
            {
                singleName = name;
                singleSteps = steps;
            }
        }

        if (count == 0) return (0UL, null);

        ulong hash = 14695981039346656037UL;
        if (count == 1)
        {
            HashString(ref hash, singleName);
            HashInt(ref hash, singleSteps);
            var singlePoses = buildPoses ? new Dictionary<string, float>(1, StringComparer.Ordinal) { [singleName] = singleSteps * 0.05f } : null;
            return (hash, singlePoses);
        }

        var buffer = ArrayPool<(string Name, int Steps)>.Shared.Rent(count);
        try
        {
            int filled = 0;
            foreach (var (name, raw) in weights)
            {
                if (!float.IsFinite(raw)) continue;

                int steps = (int)Math.Clamp(MathF.Round(raw * 20f), -100_000f, 100_000f);
                if (steps == 0) continue;

                buffer[filled++] = (name, steps);
            }

            Array.Sort(buffer, 0, filled, MorphNameComparer);
            Dictionary<string, float>? poses = buildPoses ? new Dictionary<string, float>(filled, StringComparer.Ordinal) : null;
            for (int i = 0; i < filled; i++)
            {
                var (name, steps) = buffer[i];
                HashString(ref hash, name);
                HashInt(ref hash, steps);
                if (poses is not null) poses[name] = steps * 0.05f;
            }

            return (hash, poses);
        }
        finally
        {
            Array.Clear(buffer, 0, count);
            ArrayPool<(string Name, int Steps)>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Converts a resolved <paramref name="sdf"/> into the final <see cref="Decision"/> for <paramref name="c"/>.
    /// </summary>
    static Decision DecideFromSdf(CharacterAppearance c, HeadgearSdf? sdf, string hatPath, string bodyPath, int ox, int oy, int oz,
        ulong headBones, bool includePoses)
    {
        if (sdf is null) return new Decision(null, c.Hair, null);
        var hat = FindHatPart(c);
        if (hat is not null) Kinds[(hat.Record.StringId, c.BodyMesh)] = sdf.Kind;

        // Headgear made for visible hair leaves it untouched whatever its class.
        if (hat is not null && MadeForHair(hat.Record)) return new Decision(null, c.Hair, null);

        if (sdf.Kind == HeadgearKind.FullEnclosure)
        {
            // Full enclosure hides hair under Default; hair shown by force (HeadgearHairMode.Show) or by a mod's change stays visible untouched.
            return c.Hair is null ? new Decision(null, null, null) : new Decision(null, c.Hair, null);
        }

        var (morphHash, poses) = ComputeHeadMorphs(c, buildPoses: includePoses);
        var spec = new Spec(hatPath, bodyPath, ox, oy, oz, morphHash, headBones) { HeadMorphs = poses };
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
    /// Builds or fetches the cached 40×40×40 <see cref="HeadgearSdf"/> for one headgear mesh (deduplicated across concurrent workers).
    /// </summary>
    static HeadgearSdf? GetOrBuildSdf(string hatPath, string bodyPath, int ox, int oy, int oz, ulong headBones) =>
        Sdfs.GetOrAdd(new SdfKey(hatPath, bodyPath, ox, oy, oz, headBones), static key =>
        {
            var hat = ArmourClipFix.ReferenceMesh(key.HeadgearPath);
            if (hat is null) return null;

            var head = GetOrBuildHead(key.BodyPath, key.HeadOriginX, key.HeadOriginY, key.HeadOriginZ, key.HeadBones, 0UL, null);
            return HeadgearSdfBuilder.Build(hat, head.Bounds);
        });

    /// <summary>
    /// Builds or fetches the cached inner skull <see cref="HeadModel"/> for a body mesh and quantized head-morph hash (deduplicated across
    /// concurrent workers).
    /// </summary>
    static HeadModel GetOrBuildHead(string bodyPath, int ox, int oy, int oz, ulong headBones, ulong morphHash,
        IReadOnlyDictionary<string, float>? poses)
    {
        var cache = morphHash == 0UL ? NeutralHeads : MorphedHeads;
        return cache.GetOrAdd(new HeadKey(bodyPath, ox, oy, oz, headBones, morphHash), poses, static (key, p) =>
        {
            var origin = new Vector3(key.HeadOriginX * 0.01f, key.HeadOriginY * 0.01f, key.HeadOriginZ * 0.01f);
            var body = ArmourClipFix.ReferenceMesh(key.BodyPath);
            if (body is null) return new HeadModel(HeadBounds.Default(origin), null);

            Func<ushort, bool>? isHead = key.HeadBones != 0 ? bone => bone < 64 && (key.HeadBones & (1UL << bone)) != 0 : null;
            var bounds = HeadBounds.FromBody(body, origin, isHead, p);
            var surface = HeadSurface.FromBody(body, origin, isHead, p, bounds.SkullCenter);
            return new HeadModel(bounds, surface);
        });
    }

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

    /// <summary>
    /// Thread-safe bounded LRU cache that deduplicates concurrent builds via <see cref="Lazy{T}"/> without holding its lock during factory
    /// execution.
    /// </summary>
    sealed class BoundedLazyCache<TKey, TValue>(int capacity) where TKey : notnull
    {
        /// <summary>
        /// One cached key/lazy pair stored in <see cref="_lru"/>.
        /// </summary>
        readonly record struct Entry(TKey Key, Lazy<TValue> Lazy);

        /// <summary>
        /// Synchronizes <see cref="_map"/> and <see cref="_lru"/> (never held while evaluating <see cref="Lazy{T}.Value"/>).
        /// </summary>
        readonly Lock _gate = new();

        /// <summary>
        /// Maximum number of retained entries.
        /// </summary>
        readonly int _capacity = capacity;

        /// <summary>
        /// Lookup table from cache key to its LRU node.
        /// </summary>
        readonly Dictionary<TKey, LinkedListNode<Entry>> _map = [];

        /// <summary>
        /// Recency list (most recently used at the front, eviction candidates at the back).
        /// </summary>
        readonly LinkedList<Entry> _lru = [];

        /// <summary>
        /// Current number of cached entries.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_gate) return _map.Count;
            }
        }

        /// <summary>
        /// Non-blocking lookup that returns true only when <paramref name="key"/> is cached and its <see cref="Lazy{T}"/> has already completed.
        /// </summary>
        public bool TryPeek(TKey key, out TValue value)
        {
            Lazy<TValue>? lazy;
            lock (_gate)
            {
                if (!_map.TryGetValue(key, out var node) || !node.Value.Lazy.IsValueCreated)
                {
                    value = default!;
                    return false;
                }

                _lru.Remove(node);
                _lru.AddFirst(node);
                lazy = node.Value.Lazy;
            }

            value = lazy.Value;
            return true;
        }

        /// <summary>
        /// Returns the cached value for <paramref name="key"/>, deduplicating concurrent builds with <see cref="Lazy{T}"/>.
        /// </summary>
        public TValue GetOrAdd(TKey key, Func<TKey, TValue> factory) =>
            GetOrAdd(key, factory, static (k, f) => f(k));

        /// <summary>
        /// Returns the cached value for <paramref name="key"/>, passing <paramref name="arg"/> to <paramref name="factory"/> on a miss.
        /// </summary>
        public TValue GetOrAdd<TArg>(TKey key, TArg arg, Func<TKey, TArg, TValue> factory)
        {
            Lazy<TValue> lazy;
            lock (_gate)
            {
                if (_map.TryGetValue(key, out var node))
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                    lazy = node.Value.Lazy;
                }
                else
                {
                    lazy = new Lazy<TValue>(() => factory(key, arg), LazyThreadSafetyMode.ExecutionAndPublication);
                    _map[key] = _lru.AddFirst(new Entry(key, lazy));
                    while (_map.Count > _capacity && _lru.Last is { } oldest)
                    {
                        _lru.RemoveLast();
                        _map.Remove(oldest.Value.Key);
                    }
                }
            }

            try
            {
                return lazy.Value;
            }
            catch
            {
                lock (_gate)
                {
                    if (_map.TryGetValue(key, out var node) && ReferenceEquals(node.Value.Lazy, lazy))
                    {
                        _lru.Remove(node);
                        _map.Remove(key);
                    }
                }

                throw;
            }
        }

        /// <summary>
        /// Drops every cached entry.
        /// </summary>
        public void Clear()
        {
            lock (_gate)
            {
                _map.Clear();
                _lru.Clear();
            }
        }
    }

    #endregion
}
