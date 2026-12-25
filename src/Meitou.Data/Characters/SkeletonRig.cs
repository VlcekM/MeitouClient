using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.Ogre;

namespace Meitou.Data.Characters;

/// <summary>
/// One bone's keyframes of an animation as flat arrays (what the sampler binary-searches).
/// </summary>
public sealed class BoneTrack(float[] times, Vector3[] translation, Quaternion[] rotation, Vector3[] scale)
{
    /// <summary>
    /// The key times in seconds, ascending.
    /// </summary>
    public readonly float[] Times = times;

    /// <summary>
    /// The translation of each key, relative to the binding pose.
    /// </summary>
    public readonly Vector3[] Translation = translation;

    /// <summary>
    /// The rotation of each key, relative to the binding pose.
    /// </summary>
    public readonly Quaternion[] Rotation = rotation;

    /// <summary>
    /// The scale of each key.
    /// </summary>
    public readonly Vector3[] Scale = scale;
}

/// <summary>
/// An Ogre animation with its tracks indexed by bone handle (null: the animation does not move that bone).
/// </summary>
public sealed class AnimationClip(string name, float length, BoneTrack?[] tracks)
{
    /// <summary>
    /// The Ogre animation's name.
    /// </summary>
    public readonly string Name = name;

    /// <summary>
    /// The animation's length in seconds.
    /// </summary>
    public readonly float Length = length;

    /// <summary>
    /// The track of each bone handle; null where the animation does not move the bone.
    /// </summary>
    public readonly BoneTrack?[] Tracks = tracks;

    /// <summary>
    /// The tracks as posing reads them.
    /// </summary>
    internal readonly ClipKeys Keys = new(tracks);
}

/// <summary>
/// An animation as a layer of a pose: the clip with the tracks its ANIMATION record deletes and the bones it overrides
/// (docs/animation.md, "Startup preprocessing"). Immutable, one per (skeleton, record or animation name).
/// </summary>
public sealed class LayerDef(AnimationClip clip, bool[]? excluded, int[] overrides, string label, int rootMotionBone = -1)
{
    /// <summary>
    /// The clip the layer samples.
    /// </summary>
    public readonly AnimationClip Clip = clip;

    /// <summary>
    /// By bone handle: tracks ignored while sampling (null: none).
    /// </summary>
    public readonly bool[]? Excluded = excluded;

    /// <summary>
    /// The handles of the bones the layer overrides (blended in the second pass).
    /// </summary>
    public readonly int[] Override = overrides;

    /// <summary>
    /// A readable name: the record name with the clip name when they differ, else the clip name.
    /// </summary>
    public readonly string Label = label;

    /// <summary>
    /// The handle of <c>Bip01</c> when the clip moves the character (<see cref="AnimationMask.Relocates"/>), else -1: that track keeps only its
    /// height, as a state with translation disabled in Kenshi's Ogre (docs/formats/ogre-skeleton.md), and the simulation moves the character by
    /// the rest.
    /// </summary>
    public readonly int RootMotionBone = rootMotionBone;

    /// <summary>
    /// The lanes of the clip's rows the layer moves (<see cref="ClipKeys.LanesWithout"/>).
    /// </summary>
    internal readonly int[] Moved = clip.Keys.LanesWithout(excluded);

    /// <summary>
    /// The handles of <see cref="Override"/> that the layer moves, each once.
    /// </summary>
    internal readonly int[] Pulled = [.. overrides.Distinct().Intersect(clip.Keys.Bones).Where(h => excluded is null || !excluded[h])];
}

/// <summary>
/// One animation of a pose: its definition, the time in seconds and the blend weight.
/// </summary>
public readonly record struct ActiveLayer(LayerDef Def, float Time, float Weight)
{
    /// <summary>
    /// Whether <see cref="Time"/> wraps modulo the clip length (true, looping) or clamps to <c>0..length</c> (false, one-shot), matching Ogre's
    /// <c>AnimationState::setTimePosition</c>.
    /// </summary>
    public bool Loops { get; init; } = true;
}

/// <summary>
/// Bone transforms in model space (the skeleton's own space, before the character's placement) that replace the animated ones when posing
/// (<see cref="PoseScratch.PoseDerived"/>), by bone handle: a ragdoll's bodies. Only a root bone (no parent) takes <see cref="Position"/>; the others
/// keep their offset from the parent. <see cref="Weight"/> blends from the animated pose (0) to these (1).
/// </summary>
public sealed class BonePose(int boneCount)
{
    /// <summary>
    /// By bone handle: whether the bone takes this pose.
    /// </summary>
    public readonly bool[] Set = new bool[boneCount];

    /// <summary>
    /// By bone handle: the model-space rotation.
    /// </summary>
    public readonly Quaternion[] Rotation = new Quaternion[boneCount];

    /// <summary>
    /// By bone handle: the model-space position (used for root bones only).
    /// </summary>
    public readonly Vector3[] Position = new Vector3[boneCount];

    /// <summary>
    /// The blend from the animated pose (0) to this one (1).
    /// </summary>
    public float Weight = 1;
}

/// <summary>
/// Kenshi's two extra per-bone vectors and the movement scale that the body-shape sliders set (<see cref="CharacterShape"/>).
/// </summary>
public sealed class BodyShapeData(Vector3[] boneSize, Vector3[] positionalSize, float movementScale)
{
    /// <summary>
    /// The bone size vector per handle (1 where no slider sets it).
    /// </summary>
    public readonly Vector3[] BoneSize = boneSize;

    /// <summary>
    /// The positional size vector per handle (1 where no slider sets it).
    /// </summary>
    public readonly Vector3[] PositionalSize = positionalSize;

    /// <summary>
    /// The movement scale the sliders set; it scales the animated translations.
    /// </summary>
    public readonly float MovementScale = movementScale;
}

/// <summary>
/// An Ogre skeleton prepared for posing many characters: bones by handle, parents before children, the binding pose, the animations as
/// arrays and the layer definitions found so far. Immutable once built except for those caches (<see cref="Layer"/>), which any thread may
/// fill (the renderer and the simulation's ragdolls share rigs); posing itself (<see cref="PoseScratch"/>) only reads.
/// Maths: <see cref="PoseScratch.Pose"/> (Ogre's v1 node maths with Kenshi's changes, docs/formats/ogre-skeleton.md).
/// </summary>
public sealed class SkeletonRig
{
    /// <summary>
    /// The Ogre skeleton the rig was built from.
    /// </summary>
    public readonly OgreSkeleton Skeleton;

    /// <summary>
    /// The number of handles (the highest bone handle + 1).
    /// </summary>
    public readonly int BoneCount;

    /// <summary>
    /// The bone of each handle; null for handles no bone uses.
    /// </summary>
    public readonly OgreBone?[] ByHandle;

    /// <summary>
    /// Handles, parents before children.
    /// </summary>
    public readonly int[] Order;

    /// <summary>
    /// Parent handle per handle, -1 for roots.
    /// </summary>
    public readonly int[] Parent;

    /// <summary>
    /// The binding rotation and position of each handle relative to its parent, in <see cref="BoneLanes"/>: where posing starts. Handles no bone uses
    /// are neutral.
    /// </summary>
    internal readonly float[] LocalRest;

    /// <summary>
    /// The binding scale of each handle (see <see cref="LocalRest"/>).
    /// </summary>
    internal readonly Vector3[] LocalScale;

    /// <summary>
    /// The blend mode the file stores (average in every base-game file). Kenshi switches every character's skeleton instance to cumulative when it
    /// attaches its animation controller (docs/formats/ogre-skeleton.md, <b>Verified</b>), so posing never uses it.
    /// </summary>
    public readonly bool AverageBlend;

    /// <summary>
    /// Bone handles by name (the first bone of a name wins).
    /// </summary>
    readonly Dictionary<string, int> _handles = new(StringComparer.Ordinal);

    /// <summary>
    /// A compiled clip together with whether Kenshi's startup preprocessing applies to its source skeleton (<c>ANIMATION_FILE.preprocess</c>, true
    /// for base skeletons).
    /// </summary>
    readonly record struct ResolvedClip(AnimationClip Clip, bool Preprocess);

    /// <summary>
    /// What a key of <see cref="_layers"/> names: a humanoid animation, an animal's, or an exact record.
    /// </summary>
    enum LayerKey : byte
    {
        Name,
        Animal,
        Record,
    }

    /// <summary>
    /// The keys of <see cref="_layers"/>, their text case-insensitive.
    /// </summary>
    sealed class LayerKeys : IEqualityComparer<(string Key, LayerKey Kind)>
    {
        /// <summary>
        /// The one comparer.
        /// </summary>
        public static readonly LayerKeys Instance = new();

        /// <summary>
        /// Whether both name the same layer.
        /// </summary>
        public bool Equals((string Key, LayerKey Kind) a, (string Key, LayerKey Kind) b) =>
            a.Kind == b.Kind && string.Equals(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The hash of the text without its case, and of the kind.
        /// </summary>
        public int GetHashCode((string Key, LayerKey Kind) key) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(key.Key), key.Kind);
    }

    /// <summary>
    /// The compiled clips by name (case-insensitive), null for a name no source has.
    /// </summary>
    readonly ConcurrentDictionary<string, ResolvedClip?> _clips = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The layer definitions by name or record id, null for one without a clip.
    /// </summary>
    readonly ConcurrentDictionary<(string Key, LayerKey Kind), LayerDef?> _layers = new(LayerKeys.Instance);

    /// <summary>
    /// The binding pose in model space, with neutral shape: what the skin matrices are relative to (Ogre's <c>OldBone::_getOffsetTransform</c>).
    /// </summary>
    public readonly Vector3[] BindPosition = [], BindScale = [];

    /// <summary>
    /// The inverse of each bone's binding rotation in model space (see <see cref="BindPosition"/>).
    /// </summary>
    public readonly Quaternion[] BindRotationInverse = [];

    /// <summary>
    /// The neck and head bones' handles (-1: the skeleton has none, as an animal's), and the unit axis through the character's sides in model space
    /// (from the right thigh to the left one in the binding pose): what a head pitch turns about (<see cref="PoseScratch.PoseDerived"/>).
    /// </summary>
    public readonly int NeckBone = -1, HeadBone = -1;

    /// <summary>
    /// The unit axis through the character's sides in model space (see <see cref="NeckBone"/>).
    /// </summary>
    public readonly Vector3 SideAxis = Vector3.UnitX;

    /// <summary>
    /// The skeletons the instance links (docs/animation.md, "Animation files"), in link order: a clip is looked for in them before the
    /// skeleton's own. Each is read when a lookup first reaches it.
    /// </summary>
    readonly IReadOnlyList<Lazy<OgreSkeleton?>> _linked;

    /// <summary>
    /// Per entry of <see cref="_linked"/>: whether startup track preprocessing runs on that skeleton (<c>ANIMATION_FILE.preprocess</c>); null means
    /// true for all entries.
    /// </summary>
    readonly bool[]? _linkedPreprocess;

    /// <summary>
    /// Reads the skeleton a skeleton file's own animation link names (null: not in the install), for the clips the skeleton lacks.
    /// </summary>
    readonly Func<string, OgreSkeleton?>? _linkSource;

    /// <summary>
    /// How deep a clip lookup follows skeleton files' animation links: a cycle of links ends there (engine choice).
    /// </summary>
    const int MaxLinkDepth = 8;

    /// <summary>
    /// The scratches given back, shared by every thread.
    /// </summary>
    readonly ConcurrentBag<PoseScratch> _scratches = [];

    /// <summary>
    /// The scratch the thread gave back last, kept on the thread: a crowd of one rig posed in parallel then takes no lock (the shared bag's
    /// were contended).
    /// </summary>
    [ThreadStatic] static PoseScratch? s_threadScratch;

    /// <summary>
    /// A rig of <paramref name="skeleton"/>: its bones by handle, the parents-first order and the binding pose.
    /// </summary>
    /// <param name="linked">The linked animation sources in link order: a clip is taken from the first that has it, its tracks applied by bone
    /// handle, and from the skeleton itself only when none does.</param>
    /// <param name="linkSource">Reads a skeleton that a skeleton file's own animation link names; null follows no such link.</param>
    public SkeletonRig(OgreSkeleton skeleton, IReadOnlyList<Lazy<OgreSkeleton?>>? linked = null, Func<string, OgreSkeleton?>? linkSource = null)
        : this(skeleton, linked, null, linkSource)
    {
    }

    /// <summary>
    /// A rig of <paramref name="skeleton"/> with per-source <c>preprocess</c> flags for <paramref name="linked"/>.
    /// </summary>
    internal SkeletonRig(OgreSkeleton skeleton, IReadOnlyList<Lazy<OgreSkeleton?>>? linked, bool[]? linkedPreprocess,
        Func<string, OgreSkeleton?>? linkSource = null)
    {
        Skeleton = skeleton;
        this._linked = linked ?? [];
        _linkedPreprocess = linkedPreprocess;
        _linkSource = linkSource;
        BoneCount = skeleton.Bones.Count == 0 ? 0 : skeleton.Bones.Max(b => b.Handle) + 1;
        ByHandle = new OgreBone?[BoneCount];
        Parent = new int[BoneCount];
        Array.Fill(Parent, -1);
        foreach (var b in skeleton.Bones)
        {
            ByHandle[b.Handle] = b;
            _handles.TryAdd(b.Name, b.Handle);
        }
        foreach (var b in skeleton.Bones)
            if (b.Parent is { } p && p < BoneCount && ByHandle[p] is not null) Parent[b.Handle] = p;
        var sorted = new List<int>();
        var placed = new bool[BoneCount];
        void Place(OgreBone b)
        {
            if (placed[b.Handle]) return;
            placed[b.Handle] = true;
            if (Parent[b.Handle] >= 0) Place(ByHandle[Parent[b.Handle]]!);
            sorted.Add(b.Handle);
        }
        foreach (var b in skeleton.Bones) Place(b);
        Order = [.. sorted];
        AverageBlend = skeleton.BlendMode == OgreSkeletonBlendMode.Average;

        LocalRest = new float[BoneLanes.SizeOf(BoneCount)];
        BoneLanes.Clear(LocalRest);
        for (int h = 0; h < BoneCount; h++)
        {
            if (ByHandle[h] is not { } bone) continue;
            BoneLanes.SetRotation(LocalRest, h, bone.Orientation);
            BoneLanes.SetPosition(LocalRest, h, bone.Position);
        }

        LocalScale = [.. ByHandle.Select(b => b?.Scale ?? Vector3.One)];

        // The binding pose: derived transforms of the rest pose with neutral shape.
        var scratch = new PoseScratch(this);
        scratch.PoseDerived(null, []);
        BindPosition = [.. scratch.DerivedPosition.AsSpan(0, BoneCount)];
        BindScale = [.. scratch.DerivedScale.AsSpan(0, BoneCount)];
        BindRotationInverse = new Quaternion[BoneCount];
        for (int h = 0; h < BoneCount; h++) BindRotationInverse[h] = Quaternion.Inverse(scratch.DerivedRotation[h]);

        (NeckBone, HeadBone) = (Handle("Bip01 Neck") ?? -1, Handle("Bip01 Head") ?? -1);
        if (Handle("Bip01 L Thigh") is { } left && Handle("Bip01 R Thigh") is { } right
            && (BindPosition[left] - BindPosition[right]) is var across && across.LengthSquared() > 1e-8f)
            SideAxis = Vector3.Normalize(across);
    }

    /// <summary>
    /// The signature before <c>linkSource</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public SkeletonRig(OgreSkeleton skeleton, IReadOnlyList<Lazy<OgreSkeleton?>>? linked)
        : this(skeleton, linked, null)
    {
    }

    /// <summary>
    /// A rig of this skeleton with <paramref name="extra"/> bones after its own, for a code mod that drives bones of its own (a cape, a tail): the
    /// skeleton's bones keep their handles and binding pose, and the new rig takes this one's animations, linked sources and link reader, so it
    /// plays the same clips. This rig is not changed; an empty list gives this rig back. Built once per rig, not per pose: each added bone costs
    /// its share of every later pose. Engine API, not in the original.
    /// </summary>
    /// <param name="extra">The bones to add, at handles <see cref="BoneCount"/> onwards in list order; each one's parent is a bone of this
    /// skeleton or an earlier added bone.</param>
    /// <exception cref="ArgumentException">A handle out of order, a name that is empty or already used, or a parent that is missing or not
    /// before the bone.</exception>
    public SkeletonRig WithExtraBones(IReadOnlyList<OgreBone> extra)
    {
        ArgumentNullException.ThrowIfNull(extra);
        if (extra.Count == 0) return this;

        ValidateExtraBones(extra);

        var skeleton = new OgreSkeleton { Version = Skeleton.Version, StoredBlendMode = Skeleton.StoredBlendMode };
        skeleton.Bones.AddRange(Skeleton.Bones);
        skeleton.Bones.AddRange(extra);
        skeleton.Animations.AddRange(Skeleton.Animations);
        skeleton.AnimationLinks.AddRange(Skeleton.AnimationLinks);

        return new SkeletonRig(skeleton, _linked, _linkedPreprocess, _linkSource);
    }

    /// <summary>
    /// Throws <see cref="ArgumentException"/> unless every added bone has the next handle, a new non-empty name and a parent before it.
    /// </summary>
    void ValidateExtraBones(IReadOnlyList<OgreBone> extra)
    {
        var names = new HashSet<string>(_handles.Keys, StringComparer.Ordinal);
        for (int i = 0; i < extra.Count; i++)
        {
            var bone = extra[i] ?? throw new ArgumentException($"added bone {i} is null", nameof(extra));
            int handle = BoneCount + i;
            if (bone.Handle != handle)
                throw new ArgumentException($"added bone '{bone.Name}' has handle {bone.Handle}, expected {handle}", nameof(extra));
            if (string.IsNullOrEmpty(bone.Name) || !names.Add(bone.Name))
                throw new ArgumentException($"added bone {handle} has an empty or already used name '{bone.Name}'", nameof(extra));

            // A parent among the skeleton's own bones or the bones added before it: no forward reference, so no cycle.
            bool parentOk = bone.Parent is { } p && (p < BoneCount ? ByHandle[p] is not null : p < handle);
            if (parentOk) continue;

            string parent = bone.Parent?.ToString() ?? "none";
            throw new ArgumentException($"added bone '{bone.Name}' has parent {parent}, not a bone before it", nameof(extra));
        }
    }

    /// <summary>
    /// A working set for posing on the calling thread; give it back with <see cref="Return"/>.
    /// </summary>
    public PoseScratch Rent()
    {
        if (s_threadScratch is { } kept && kept.Rig == this)
        {
            s_threadScratch = null;
            return kept;
        }
        return _scratches.TryTake(out var s) ? s : new PoseScratch(this);
    }

    /// <summary>
    /// Gives <paramref name="scratch"/> back: it stays on the thread, and the one kept before goes to its rig's shared bag.
    /// </summary>
    public void Return(PoseScratch scratch)
    {
        if (s_threadScratch is { } kept) kept.Rig._scratches.Add(kept);
        s_threadScratch = scratch;
    }

    /// <summary>
    /// Handle of the bone called <paramref name="name"/>, or null.
    /// </summary>
    public int? Handle(string name) => _handles.TryGetValue(name, out var h) ? h : null;

    /// <summary>
    /// The animation called <paramref name="name"/> as arrays: the first linked source's that has it, else the skeleton's own, else the one its
    /// file's animation links reach (null: none has it). A mod's animation file so replaces a base clip of the same name (docs/animation.md,
    /// "Animation files").
    /// </summary>
    public AnimationClip? Clip(string name) => ResolveClip(name)?.Clip;

    /// <summary>
    /// Resolves and caches <paramref name="name"/> together with whether its source skeleton is preprocessed.
    /// </summary>
    ResolvedClip? ResolveClip(string name)
    {
        if (_clips.TryGetValue(name, out var cached)) return cached;

        var found = FindLinked(name) ?? (FindOwn(Skeleton, name, 0) is { } own ? (own, true) : ((OgreAnimation, bool)?)null);
        return _clips[name] = found is { } f ? new ResolvedClip(Compile(f.Item1), f.Item2) : null;
    }

    /// <summary>
    /// The animation called <paramref name="name"/> of <paramref name="skeleton"/>, else of the skeletons its file links, depth first in link order
    /// (Ogre's <c>Skeleton::_getAnimationImpl</c>; docs/formats/ogre-skeleton.md "Animation links"); null when none has it.
    /// </summary>
    OgreAnimation? FindOwn(OgreSkeleton skeleton, string name, int depth)
    {
        if (Find(skeleton, name) is { } own) return own;
        if (_linkSource is null || depth >= MaxLinkDepth) return null;

        foreach (var link in skeleton.AnimationLinks)
            if (_linkSource(link.SkeletonName) is { } source && FindOwn(source, name, depth + 1) is { } animation) return animation;

        return null;
    }

    /// <summary>
    /// The animation called <paramref name="name"/> of the first linked source that has it, with that source's <c>preprocess</c> flag, or null.
    /// </summary>
    (OgreAnimation Animation, bool Preprocess)? FindLinked(string name)
    {
        for (int i = 0; i < _linked.Count; i++)
        {
            if (_linked[i].Value is { } source && Find(source, name) is { } animation)
                return (animation, _linkedPreprocess is null || i >= _linkedPreprocess.Length || _linkedPreprocess[i]);
        }

        return null;
    }

    /// <summary>
    /// The animation of <paramref name="skeleton"/> called <paramref name="name"/> (case-insensitive), or null.
    /// </summary>
    static OgreAnimation? Find(OgreSkeleton skeleton, string name) =>
        skeleton.Animations.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The animation as flat per-bone track arrays; tracks of handles past <see cref="BoneCount"/> and empty ones are dropped.
    /// </summary>
    AnimationClip Compile(OgreAnimation animation)
    {
        var tracks = new BoneTrack?[BoneCount];
        foreach (var t in animation.Tracks)
        {
            if (t.Bone >= BoneCount || t.KeyFrames.Count == 0) continue;
            var keys = t.KeyFrames;
            tracks[t.Bone] = new BoneTrack([.. keys.Select(k => k.Time)], [.. keys.Select(k => k.Translation)], [.. keys.Select(k => k.Rotation)],
                    [.. keys.Select(k => k.Scale)]);
        }
        return new AnimationClip(animation.Name, animation.Length, tracks);
    }

    /// <summary>
    /// The layer for an ANIMATION record name or an Ogre animation name, with that record's deleted tracks and override bones
    /// (<see cref="AnimationMask.Find(GameDatabase?, string)"/>), cached; null when the skeleton has no such animation.
    /// </summary>
    /// <param name="animal">The rig of an animal: <paramref name="name"/> is a creature technique's record name or a clip of its own skeleton, never
    /// a humanoid ANIMATION (whose masks, <c>delete tail</c> above all, would hit the animal's like-named bones); ANIMAL_ANIMATION records are not
    /// preprocessed, so a clip plays whole.</param>
    public LayerDef? Layer(GameDatabase? db, string name, bool animal = false) => Layer(db, name, null, animal);

    /// <summary>
    /// The layer for an ANIMATION or COMBAT_TECHNIQUE record, preferring the exact record identified by <paramref name="recordId"/> when supplied.
    /// </summary>
    public LayerDef? Layer(GameDatabase? db, string name, string? recordId, bool animal = false)
    {
        var key = animal ? (name, LayerKey.Animal) : string.IsNullOrEmpty(recordId) ? (name, LayerKey.Name) : (recordId, LayerKey.Record);
        if (_layers.TryGetValue(key, out var cached)) return cached;

        var def = Build(db, name, recordId, animal);
        _layers[key] = def;
        return def;
    }

    /// <summary>
    /// The layer of <paramref name="name"/>: the record's mask (a creature technique's or a plain one for an animal), its clip, deleted tracks,
    /// override bones and root-motion bone; null when no clip is found. Clips from an ANIMATION_FILE with <c>preprocess</c> false skip track
    /// deletion and override marking, matching Kenshi's startup pass (<c>kenshi_x64.exe @ 0x1408725d3</c>).
    /// </summary>
    LayerDef? Build(GameDatabase? db, string name, string? recordId, bool animal)
    {
        var mask = !animal ? AnimationMask.Find(db, name, recordId)
            : db?.OfType(Fcs.FcsRecordType.CombatTechnique).FirstOrDefault(r => r.BaseName == name) is { } technique
                    ? AnimationMask.FromTechnique(technique)
            : AnimationMask.Plain(name);
        var resolved = ResolveClip(mask.AnimationName) ?? ResolveClip(name);
        if (resolved is not { } entry) return null;

        var clip = entry.Clip;
        bool[]? excluded = null;
        int[] overrides = [];
        if (entry.Preprocess)
        {
            foreach (var bone in mask.DeletedBones)
                if (Handle(bone) is { } h) (excluded ??= new bool[BoneCount])[h] = true;

            overrides = [.. mask.OverrideBones.Select(Handle).OfType<int>()];
        }

        string label = mask.RecordName is { } r && r != clip.Name ? $"{r} ({clip.Name})" : clip.Name;
        int rootMotion = mask.Relocates && Handle("Bip01") is { } root ? root : -1;
        return new LayerDef(clip, excluded, overrides, label, rootMotion);
    }

    /// <summary>
    /// The body-shape vectors by handle for the sliders' result (<see cref="CharacterShape.Compute"/>); bones not named stay 1.
    /// </summary>
    public BodyShapeData Shape(IReadOnlyDictionary<string, Vector3> sizes, IReadOnlyDictionary<string, Vector3> positionalSizes, float movementScale)
    {
        var size = new Vector3[BoneCount];
        var positional = new Vector3[BoneCount];
        Array.Fill(size, Vector3.One);
        Array.Fill(positional, Vector3.One);
        foreach (var (name, v) in sizes) if (Handle(name) is { } h) size[h] = v;
        foreach (var (name, v) in positionalSizes) if (Handle(name) is { } h) positional[h] = v;
        return new BodyShapeData(size, positional, movementScale);
    }
}

/// <summary>
/// Poses a <see cref="SkeletonRig"/>: one per thread (it holds the working arrays). Follows Ogre's v1 node maths with Kenshi's changes
/// (docs/formats/ogre-skeleton.md; the removed viewer's <c>Animator</c>, docs/character-viewer.md "Posing"): keyframes relative to the
/// binding pose, average blending with override bones in a second pass, rotations interpolated by nlerp, derived scale not inherited, and
/// skin matrices in Ogre's <c>OldBone::_getOffsetTransform</c> form.
/// </summary>
public sealed class PoseScratch
{
    /// <summary>
    /// The rig being posed.
    /// </summary>
    readonly SkeletonRig _rig;

    /// <summary>
    /// The rig being posed (the scratch pool checks it).
    /// </summary>
    internal SkeletonRig Rig => _rig;

    /// <summary>
    /// The local rotation and position of each bone while posing, in <see cref="BoneLanes"/>.
    /// </summary>
    readonly float[] _local;

    /// <summary>
    /// The local scale of each bone while posing.
    /// </summary>
    readonly Vector3[] _scale;

    /// <summary>
    /// The posed model-space position and scale of each bone.
    /// </summary>
    public readonly Vector3[] DerivedPosition, DerivedScale;

    /// <summary>
    /// The posed model-space rotation of each bone.
    /// </summary>
    public readonly Quaternion[] DerivedRotation;

    /// <summary>
    /// A scratch with arrays sized for <paramref name="rig"/>.
    /// </summary>
    public PoseScratch(SkeletonRig rig)
    {
        this._rig = rig;
        int n = rig.BoneCount;
        _local = new float[rig.LocalRest.Length];
        _scale = new Vector3[n];

        DerivedPosition = new Vector3[n];
        DerivedScale = new Vector3[n];
        DerivedRotation = new Quaternion[n];
    }

    /// <summary>
    /// Poses the skeleton with <paramref name="layers"/> (empty: the binding pose) and the body shape <paramref name="shape"/> (null: neutral);
    /// writes each bone's skin matrix into <paramref name="skin"/> (<see cref="SkeletonRig.BoneCount"/> entries, System.Numerics row-vector form,
    /// the memory a GLSL <c>mat4</c> reads as its column-vector form). <paramref name="unitMovement"/>: the tracks' translations at scale 1, not the
    /// shape's movement scale (<see cref="PoseDerived"/>).
    /// </summary>
    public void Pose(BodyShapeData? shape, ReadOnlySpan<ActiveLayer> layers, Span<Matrix4x4> skin, BonePose? overrides = null,
        (float Neck, float Head) pitch = default, bool unitMovement = false)
    {
        PoseDerived(shape, layers, overrides, pitch, unitMovement);
        WriteSkin(skin);
    }

    /// <summary>
    /// Writes each bone's skinning matrix from the current derived transforms (<see cref="DerivedPosition"/>, <see cref="DerivedRotation"/>,
    /// <see cref="DerivedScale"/>) into <paramref name="skin"/> (<see cref="SkeletonRig.BoneCount"/> entries).
    /// </summary>
    public void WriteSkin(Span<Matrix4x4> skin)
    {
        for (int h = 0; h < _rig.BoneCount; h++) skin[h] = Offset(h);
    }

    /// <summary>
    /// The signature before <c>unitMovement</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Pose(
        BodyShapeData? shape, ReadOnlySpan<ActiveLayer> layers, Span<Matrix4x4> skin, BonePose? overrides, (float Neck, float Head) pitch) =>
        Pose(shape, layers, skin, overrides, pitch, false);

    /// <summary>
    /// The posed derived (model-space) transform of a bone: scale, rotation, translation.
    /// </summary>
    public Matrix4x4 BoneTransform(int h) =>
        Placed(DerivedScale[h], DerivedRotation[h], DerivedPosition[h]);

    /// <summary>
    /// An object attached to bone <paramref name="h"/> at <paramref name="offset"/> (rotation and translation): Kenshi's tag point takes the bone's
    /// rotation and position, its offset scaled by the bone's Y scale like a child bone's, but not the bone's scale (docs/formats/ogre-skeleton.md
    /// "Binding worn meshes to the character"), so a weapon keeps its shape.
    /// </summary>
    public Matrix4x4 TagTransform(int h, Matrix4x4 offset)
    {
        offset.Translation *= DerivedScale[h].Y;
        return offset * Placed(Vector3.One, DerivedRotation[h], DerivedPosition[h]);
    }

    /// <summary>
    /// The matrix that scales, then rotates, then moves: composed directly, not by multiplying the three (one per bone and part of every pose).
    /// </summary>
    static Matrix4x4 Placed(Vector3 scale, Quaternion rotation, Vector3 position)
    {
        var m = Matrix4x4.CreateFromQuaternion(rotation);
        m.X *= scale.X;
        m.Y *= scale.Y;
        m.Z *= scale.Z;
        m.Translation = position;
        return m;
    }

    /// <summary>
    /// Turns a posed bone and everything under it about the bone's joint by <paramref name="turn"/>, in model space (+X left, +Y up, +Z
    /// forward). For after <see cref="PoseDerived"/> and before the skin matrices are written.
    /// </summary>
    public void Turn(int bone, Quaternion turn)
    {
        var pivot = DerivedPosition[bone];
        foreach (int h in _rig.Order)
        {
            if (!Under(h, bone)) continue;

            DerivedRotation[h] = Quaternion.Normalize(turn * DerivedRotation[h]);
            DerivedPosition[h] = pivot + Vector3.Transform(DerivedPosition[h] - pivot, turn);
        }
    }

    /// <summary>
    /// Moves a posed bone and everything under it by <paramref name="offset"/> in model space.
    /// </summary>
    public void Move(int bone, Vector3 offset)
    {
        foreach (int h in _rig.Order)
        {
            if (Under(h, bone)) DerivedPosition[h] += offset;
        }
    }

    /// <summary>
    /// Turns <paramref name="bone"/> only as far as needed for the line from it to <paramref name="tip"/> to lean at least
    /// <paramref name="radians"/> towards <paramref name="toward"/> (the lean: the line's angle out of the plane square to that direction). A
    /// limb that already leans that far stays, so callers asking for one direction get the largest request and not their sum.
    /// <paramref name="weight"/> (0 to 1) is the share of the missing angle that is turned. Nothing happens unless the tip is under the bone,
    /// as turning the bone would not move it.
    /// </summary>
    public void LeanAtLeast(int bone, int tip, Vector3 toward, float radians, float weight = 1)
    {
        var along = DerivedPosition[tip] - DerivedPosition[bone];
        if (!Under(tip, bone) || along.LengthSquared() < 1e-12f || toward.LengthSquared() < 1e-12f) return;

        along = Vector3.Normalize(along);
        toward = Vector3.Normalize(toward);
        float missing = Math.Min(radians, MathF.PI / 2) - MathF.Asin(Math.Clamp(Vector3.Dot(along, toward), -1, 1));
        var axis = Vector3.Cross(along, toward);
        if (missing <= 0 || axis.LengthSquared() < 1e-12f) return;

        Turn(bone, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), missing * Math.Clamp(weight, 0, 1)));
    }

    /// <summary>
    /// Whether bone <paramref name="h"/> is <paramref name="bone"/> or a descendant of it.
    /// </summary>
    bool Under(int h, int bone)
    {
        while (h >= 0 && h != bone) h = _rig.Parent[h];
        return h == bone;
    }

    /// <summary>
    /// Poses the derived transforms; <paramref name="overrides"/> (null: none) replaces the model-space rotations of some bones afterwards, and their
    /// children follow. <paramref name="unitMovement"/>: the translations at scale 1 whatever the shape's movement scale (the original sets the
    /// skeleton's to 1 while the character lies in a bed, <c>FUN_14052bb10</c>, docs/animation.md "In a bed or a cage").
    /// </summary>
    public void PoseDerived(BodyShapeData? shape, ReadOnlySpan<ActiveLayer> layers, BonePose? overrides = null, (float Neck, float Head) pitch = default,
        bool unitMovement = false)
    {
        BindLocal();
        float movement = unitMovement ? 1 : shape?.MovementScale ?? 1;
        BlendLayers(layers, movement);
        Derive(shape, overrides, pitch);
    }

    /// <summary>
    /// The signature before <c>unitMovement</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void PoseDerived(BodyShapeData? shape, ReadOnlySpan<ActiveLayer> layers, BonePose? overrides, (float Neck, float Head) pitch) =>
        PoseDerived(shape, layers, overrides, pitch, false);

    /// <summary>
    /// Starts every bone's local transform at its binding one.
    /// </summary>
    void BindLocal()
    {
        _rig.LocalRest.CopyTo(_local, 0);
        _rig.LocalScale.CopyTo(_scale, 0);
    }

    /// <summary>
    /// Adds the layers' weighted keys to the local transforms: the layers without override bones first, then those with.
    /// </summary>
    void BlendLayers(ReadOnlySpan<ActiveLayer> layers, float movement)
    {
        // Cumulative blending (Kenshi sets it on every character's skeleton): each layer adds its weighted keys; the simulation keeps each body
        // half's weights at a total of 1 (AnimationSystem.Publish), and the posture libraries add on top.
        for (int pass = 0; pass < 2; pass++)
        {
            bool overridePass = pass == 1;
            foreach (var layer in layers)
            {
                if ((layer.Def.Override.Length > 0) != overridePass) continue;
                float w = Math.Max(layer.Weight, 0);
                if (w <= 0) continue;
                AddLayer(layer, w, movement);
            }
        }
    }

    /// <summary>
    /// Adds one layer's keys at its time, weighted by <paramref name="w"/>, to the local transforms of the bones it does not exclude. For an
    /// override bone with an active track, pulls its accumulated rotation toward the binding orientation by <paramref name="w"/> first (snapping at
    /// 0.99 and above, slerping below; <c>OgreMain_x64.dll</c> <c>OldNodeAnimationTrack::applyToNode</c>).
    /// </summary>
    void AddLayer(in ActiveLayer layer, float w, float movement)
    {
        var clip = layer.Def.Clip;
        float time = clip.Length <= 0 ? 0
            : layer.Loops ? ((layer.Time % clip.Length) + clip.Length) % clip.Length
            : Math.Clamp(layer.Time, 0, clip.Length);
        if (clip.Keys.Times.Length == 0) return;

        PullOverrides(layer.Def, w);
        AddKeys(layer.Def, ClipKeys.KeysAt(clip.Keys.Times, time), w, movement);
    }

    /// <summary>
    /// Adds the keys of <paramref name="def"/>'s clip between the rows <paramref name="at"/> gives (<see cref="AddLayer"/>).
    /// </summary>
    void AddKeys(LayerDef def, (int From, int To, float Share) at, float w, float movement)
    {
        // Of the bone that moves the character only the height is kept.
        int root = def.RootMotionBone;
        var held = root >= 0 ? BoneLanes.Position(_local, root) : default;

        var keys = def.Clip.Keys;
        BoneLanes.Add(_local, keys.Values.AsSpan(at.From * keys.Row, keys.Row), keys.Values.AsSpan(at.To * keys.Row, keys.Row), def.Moved, at.Share, w,
            w * movement);

        if (root >= 0) BoneLanes.SetPosition(_local, root, held with { Y = BoneLanes.Position(_local, root).Y });
        if (keys.Scale is not null) AddScales(def, keys.Scale, at, w);
    }

    /// <summary>
    /// Pulls the rotation of the bones <paramref name="def"/> overrides toward the binding one (<see cref="AddLayer"/>).
    /// </summary>
    void PullOverrides(LayerDef def, float w)
    {
        foreach (int h in def.Pulled)
        {
            if (_rig.ByHandle[h] is not { } bone) continue;

            var pulled = w >= 0.99f ? bone.Orientation : Quaternion.Slerp(BoneLanes.Rotation(_local, h), bone.Orientation, w);
            BoneLanes.SetRotation(_local, h, pulled);
        }
    }

    /// <summary>
    /// Adds a clip's scales between the rows <paramref name="at"/> gives, weighted by <paramref name="w"/>.
    /// </summary>
    void AddScales(LayerDef def, Vector3[] scales, (int From, int To, float Share) at, float w)
    {
        var bones = def.Clip.Keys.Bones;
        for (int k = 0; k < bones.Length; k++)
        {
            int h = bones[k];
            if (def.Moved[h] == 0) continue;

            var scale = Vector3.Lerp(scales[at.From * bones.Length + k], scales[at.To * bones.Length + k], at.Share);
            _scale[h] *= Vector3.One + (scale - Vector3.One) * w;
        }
    }

    /// <summary>
    /// The derived (model-space) transforms from the local ones, parents first, with the body shape's sizes; then the overrides.
    /// </summary>
    void Derive(BodyShapeData? shape, BonePose? overrides, (float Neck, float Head) pitch)
    {
        var boneSize = shape?.BoneSize;
        var positionalSize = shape?.PositionalSize;
        foreach (int h in _rig.Order)
        {
            int parent = _rig.Parent[h];
            var (position, rotation) = (BoneLanes.Position(_local, h), BoneLanes.Rotation(_local, h));

            // A shape made for a smaller rig (a code mod's rig with bones added after the body's) has no entry for the added handles: they
            // take the neutral size, as bones no slider sets do.
            var size = boneSize is null || h >= boneSize.Length ? Vector3.One : boneSize[h];
            if (parent < 0)
            {
                DerivedPosition[h] = position;
                DerivedRotation[h] = rotation;
                DerivedScale[h] = size * _scale[h];
            }
            else
            {
                // Kenshi's modified Ogre: derived scale = bone size × own scale (not inherited); the child's offset × its positional size
                // is scaled by the Y component of the parent's derived scale on all axes.
                var positional = positionalSize is null || h >= positionalSize.Length ? Vector3.One : positionalSize[h];
                DerivedRotation[h] = DerivedRotation[parent] * rotation;
                DerivedScale[h] = size * _scale[h];
                DerivedPosition[h] = Vector3.Transform(position * positional * DerivedScale[parent].Y,
                        DerivedRotation[parent]) + DerivedPosition[parent];
            }

            if (overrides is not null && h < overrides.Set.Length && overrides.Set[h]) ApplyOverride(overrides, h, parent);

            // A pitch (radians, positive looks up) turns the bone about the sides' axis in model space; the head, below the neck, follows the neck's.
            float angle = h == _rig.NeckBone ? pitch.Neck : h == _rig.HeadBone ? pitch.Head : 0;
            if (angle != 0) DerivedRotation[h] = Quaternion.Normalize(SimRotation.AroundAxis(_rig.SideAxis, angle) * DerivedRotation[h]);
        }
    }

    /// <summary>
    /// Blends bone <paramref name="h"/>'s derived rotation (and a root bone's position) to the override's.
    /// </summary>
    void ApplyOverride(BonePose overrides, int h, int parent)
    {
        // A ragdoll's body sets its bone's rotation (and a root bone's position) in model space, as Kenshi writes a simulated body's
        // orientation into its manually controlled bone (docs/game/ragdolls.md, "Per frame"); the weight blends from the animated pose (the
        // 0.75 s of getting up).
        float w = overrides.Weight;
        DerivedRotation[h] = w >= 1 ? overrides.Rotation[h] : Nlerp(DerivedRotation[h], overrides.Rotation[h], w);
        if (parent < 0)
            DerivedPosition[h] = Vector3.Lerp(DerivedPosition[h], overrides.Position[h], Math.Clamp(w, 0, 1));
    }

    /// <summary>
    /// Ogre's (and Kenshi's) skinning transform: the vertex relative to the bone's binding position is scaled by derived scale / binding
    /// scale in the binding pose's model axes, rotated by derived × inverse binding orientation and moved to the derived position.
    /// </summary>
    Matrix4x4 Offset(int h)
    {
        var s = DerivedScale[h] / _rig.BindScale[h];
        var r = DerivedRotation[h] * _rig.BindRotationInverse[h];
        var m = Placed(s, r, DerivedPosition[h]);
        m.Translation -= Vector3.TransformNormal(_rig.BindPosition[h], m);
        return m;
    }

    /// <summary>
    /// Normalised linear interpolation from <paramref name="a"/> to <paramref name="b"/>, on the shorter arc.
    /// </summary>
    static Quaternion Nlerp(Quaternion a, Quaternion b, float f)
    {
        if (Quaternion.Dot(a, b) < 0) b = -b;
        return Quaternion.Normalize(a + (b - a) * f);
    }
}
