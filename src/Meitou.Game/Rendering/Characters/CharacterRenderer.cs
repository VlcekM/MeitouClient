using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
using Meitou.Data.Ogre;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Profiling;
using Meitou.Modding;
using Vk = Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// Draws the characters of a <see cref="CharacterDrawList"/> (docs/character-renderer.md): skinned meshes with their clothing, hair,
/// head and bone-attached weapons, posed from the animation layers the host gives, lit like the world's buildings.
/// <list type="bullet">
/// <item><see cref="Update"/> once per frame, before the shadow cascades: asks the host's <see cref="Source"/> for the list, builds assets for
/// appearances not seen yet, poses every character in range in parallel into the frame's bone-palette buffer, and writes the materials of the
/// parts in view.</item>
/// <item><see cref="Draw"/> / <see cref="DrawDepth"/> for each view (the scene, a shadow cascade): cull, pick each part's mesh LOD, group
/// the instances by (mesh part, level) and record one instanced draw each.</item>
/// </list>
/// </summary>
internal sealed unsafe partial class CharacterRenderer : IDisposable
{
    /// <summary>
    /// Display-side character pose modifiers registered by code mods (<see cref="ModContext.AddPoseModifier"/>); null when none.
    /// </summary>
    internal ModPoseModifiers? PoseModifiers { get; set; }

    /// <summary>
    /// The device everything is drawn on.
    /// </summary>
    internal IGpuContext Gpu { get; }

    /// <summary>
    /// Zeroed host-visible memory of this frame (the bone palettes, the material table and the instances are written into it), cleared in place: a
    /// managed array of this size (megabytes with a crowd) would land on the large object heap every frame and force gen2 collections.
    /// </summary>
    Transient AllocateConstants(ulong bytes, ulong alignment)
    {
        var slice = Gpu.Frame.AllocateConstants(Math.Max(bytes, 1), alignment);
        slice.Bytes.Clear();
        return slice;
    }

    /// <summary>
    /// The native model's sets the three programs are made with and bound through (with four extra storage buffers).
    /// </summary>
    readonly NativeFrame _nativeFrame;
    /// <summary>
    /// The programs of the colour pass, the depth-only passes (shadows, prepass) and the motion-vector pass.
    /// </summary>
    ReflectedProgram _colourProg;
    readonly ReflectedProgram _depthProg, _motionProg;

    /// <summary>
    /// The silhouette program for normal hover-outline masks: same cut-out discards as <see cref="PrepassProg"/>, alpha 1, no lighting or shadows.
    /// </summary>
    readonly ReflectedProgram _hoverMaskProg;

    /// <summary>
    /// World colour program variants by after-prepass, GPU texture feedback and lighting mode (<see cref="LightingMode"/>), made on first use.
    /// </summary>
    readonly Dictionary<(bool AfterPrepass, bool Feedback, LightingMode Lighting), ReflectedProgram> _worldColourVariants = [];

    /// <summary>
    /// The colour program with studio, portrait and icon lighting (<c>CHAR_WORLD_ONLY</c> unset), made on first portrait/icon/editor draw.
    /// </summary>
    ReflectedProgram? _portraitProg;

    /// <summary>
    /// The depth prepass's program (made when first used).
    /// </summary>
    ReflectedProgram? _prepassProg;
    /// <summary>
    /// Shared GPU texture mip feedback buffer (null when disabled or not wired).
    /// </summary>
    readonly TextureFeedback? _feedback;
    /// <summary>
    /// The meshes, textures, rigs, morphs and material table the assets are built from.
    /// </summary>
    readonly CharacterContent _content;
    /// <summary>
    /// GPU timers of the colour and the depth passes, for the statistics.
    /// </summary>
    readonly PassTimer _colourTimer, _depthTimer;
    /// <summary>
    /// The built asset of each appearance by reference (null: it could not be built); kept between frames.
    /// </summary>
    readonly Dictionary<CharacterAppearance, CharacterAsset?> _assets = new(ReferenceEqualityComparer.Instance);
    /// <summary>
    /// Last observed <see cref="HairFit.Version"/>; a change evicts hatted appearances so they rebuild live.
    /// </summary>
    int _hairFitVersion = HairFit.Version;

    /// <summary>
    /// The characters of this frame: filled by <see cref="Source"/> inside <see cref="Update"/>, or by the host before it.
    /// </summary>
    public CharacterDrawList Draws { get; } = new();
    /// <summary>
    /// Called at the start of <see cref="Update"/> with the (cleared) list to fill; null: the host fills <see cref="Draws"/> itself.
    /// </summary>
    public Action<CharacterDrawList>? Source { get; set; }

    /// <summary>
    /// Characters farther than this from the eye are neither posed nor drawn.
    /// </summary>
    public float DrawDistance { get; set; } = 6000;
    /// <summary>
    /// The range of the game's NPC View Range slider (docs/formats/settings.md), which <see cref="DrawDistance"/> is set from.
    /// </summary>
    public const float MinDrawDistance = 1000, MaxDrawDistance = 8000;
    /// <summary>
    /// While the eye is above the game's camera heights (<see cref="EyeLift"/>): characters farther than this are neither built, posed nor drawn
    /// (engine choice: a few pixels tall there).
    /// </summary>
    public float LiftedReach { get; set; } = 3000;
    /// <summary>
    /// The ground's height under the eye (set each frame; unknown: none), for <see cref="LiftedReach"/>.
    /// </summary>
    public float GroundUnderEye { get; set; } = float.NegativeInfinity;
    /// <summary>
    /// A character flight's arrival eye and the player's kept points: characters within <see cref="KeptReach"/> of them are built ahead (their meshes
    /// and textures), the eye's own being only those it can draw.
    /// </summary>
    public Vector3? Ahead { get; set; }
    /// <summary>
    /// The player's kept points (see <see cref="Ahead"/>), in world units.
    /// </summary>
    public IReadOnlyList<Vector3> Kept { get; set; } = [];
    /// <summary>
    /// The ground distance from <see cref="Ahead"/> or a kept point within which characters are built ahead, in world units.
    /// </summary>
    public float KeptReach { get; set; } = 3000;
    /// <summary>
    /// The camera's distance to its target: a kept character's texture needs count from at least this far (the view a jump there would have).
    /// </summary>
    public float KeptViewDistance { get; set; }
    /// <summary>
    /// Places kept loaded (<see cref="WorldTextureCache.Areas"/>): the character textures' mark (and so <see cref="CharacterTextureBudget"/>) scales
    /// with it.
    /// </summary>
    public int Areas { set => _content.Textures.Areas = value; }
    /// <summary>
    /// Built characters out of the eye's reach but within <see cref="KeptReach"/> of a kept point, with that distance: their textures are offered
    /// (and so marked used) as if seen from there, or the cache's idle limit unloaded them before a jump there.
    /// </summary>
    readonly List<(CharacterAsset Asset, float Distance)> _keptLooks = [];
    /// <summary>
    /// The ground (X/Z) distance from <paramref name="p"/> to the nearest kept point; infinity with none.
    /// </summary>
    float NearKept(Vector3 p)
    {
        float d = float.PositiveInfinity;
        var kept = Kept;
        for (int k = 0; k < kept.Count; k++) d = MathF.Min(d, Vector2.Distance(new Vector2(kept[k].X, kept[k].Z), new Vector2(p.X, p.Z)));
        return d;
    }
    /// <summary>
    /// Added to the reach for building, so a character is ready a little before it is drawn.
    /// </summary>
    const float BuildMargin = 300;

    /// <summary>
    /// Whether <paramref name="c"/>'s look is built: within <paramref name="reach"/> (and the margin) of the eye, or within <see cref="KeptReach"/>
    /// of the arrival or a kept point. Every loaded character is in the draw list; built all, they loaded the textures of the whole loaded world.
    /// </summary>
    bool WantsAsset(in CharacterInstance c, Vector3 eye, float reach)
    {
        if (Vector3.Distance(eye, c.Position) <= reach + BuildMargin) return true;
        var at = new Vector2(c.Position.X, c.Position.Z);
        if (Ahead is { } a && Vector2.Distance(new Vector2(a.X, a.Z), at) <= KeptReach) return true;
        var kept = Kept;
        for (int k = 0; k < kept.Count; k++) if (Vector2.Distance(new Vector2(kept[k].X, kept[k].Z), at) <= KeptReach) return true;
        return false;
    }
    /// <summary>
    /// A presentation fill light (linear colour, 0 in play): added ambient, three times as strong at the silhouette, so a backlit figure reads.
    /// </summary>
    public Vector3 Fill { get; set; }
    /// <summary>
    /// Assets built per <see cref="Update"/> (0: all of them, for stills), and no new one once <see cref="BuildBudgetMs"/> went on them.
    /// </summary>
    public int LoadBudget { get; set; } = 4;
    /// <summary>
    /// A frame's building time after which it starts no other (the first is always built). A new appearance takes 20-40 ms on the render thread (its
    /// item materials and race rig), and four of them in one frame of a town filling up held it 150 ms (docs/bench.md "Play benchmark").
    /// </summary>
    public const double BuildBudgetMs = 4;
    /// <summary>
    /// The view is under the loading screen (the host sets it each frame): its frames need not be smooth, so textures upload and appearances build
    /// for up to <see cref="CoveredBudgetMs"/> a frame instead of the play budgets, whose trickle of texture uploads held a town's loading screen up
    /// 10 s.
    /// </summary>
    public bool Covered { get; set; }
    /// <summary>
    /// The per-frame budget for texture uploads and builds while <see cref="Covered"/>, in milliseconds.
    /// </summary>
    const double CoveredBudgetMs = 16;
    /// <summary>
    /// Ogre's camera LOD bias as a distance factor (above 1: coarser levels sooner).
    /// </summary>
    public float LodBias { get; set; } = 1;
    /// <summary>
    /// The lens's share of the LOD value (<see cref="MeshLod.LensFactor"/>, set with the view): under 1 through a lens longer than the game's.
    /// </summary>
    public float LensLod { get; private set; } = 1;
    /// <summary>
    /// Further factor on the LOD value in the shadow cascades (a shadow hides detail: coarser levels sooner).
    /// </summary>
    public float ShadowLodBias { get; set; } = 2;
    /// <summary>
    /// Meitou's generated levels (four reductions, the shadows' own bias and floors; the <c>charlod</c> switch's Meitou side); off: the mesh files'
    /// own levels as the original picks them (Faithful).
    /// </summary>
    public bool GeneratedLod { get; set; } = true;

    /// <summary>
    /// Pre-integrated skin scattering on people's bare skin (the <c>skin</c> switch's Meitou side, docs/character-renderer.md "Skin"); off: the plain
    /// N.L of the game. A change redraws the portraits.
    /// </summary>
    public bool SkinShading
    {
        get => _skinShading;
        set
        {
            if (_skinShading == value) return;
            _skinShading = value;
            _portraitShown.Clear();
            _materialEpoch++;
        }
    }
    /// <summary>
    /// Backing field of <see cref="SkinShading"/>.
    /// </summary>
    bool _skinShading = true;

    /// <summary>
    /// The <c>chars2</c> shading (<see cref="CharacterSurface"/>, off by default). A change redraws the portraits.
    /// </summary>
    public bool Chars2
    {
        get => _chars2;
        set
        {
            if (_chars2 == value) return;
            _chars2 = value;
            _portraitShown.Clear();
        }
    }

    /// <summary>
    /// Backing field of <see cref="Chars2"/>.
    /// </summary>
    bool _chars2;

    /// <summary>
    /// Which parts of the <c>chars2</c> shading are on (the settings' rows under Advanced materials): 1 hair highlights, 2 cloth sheen, 4 skin,
    /// 8 eyes, 16 metal, 32 water beads, 64 polished armour. A change redraws the portraits.
    /// </summary>
    public int SurfaceParts
    {
        get => _surfaceParts;
        set
        {
            if (_surfaceParts == value) return;
            _surfaceParts = value;
            _portraitShown.Clear();
        }
    }

    /// <summary>
    /// The <see cref="SurfaceParts"/> bits: hair highlights, cloth sheen, skin, eyes, metal, water beads, polished armour (worn plate shines
    /// wherever gloss is painted, not as much as it says), and the ones on at start (all but polished armour).
    /// </summary>
    public const int SurfaceHair = 1, SurfaceCloth = 2, SurfaceSkin = 4, SurfaceEyes = 8, SurfaceMetal = 16, SurfaceBeads = 32, SurfacePolished = 64,
        SurfaceAll = 63;

    /// <summary>
    /// Backing field of <see cref="SurfaceParts"/>.
    /// </summary>
    int _surfaceParts = SurfaceAll;

    /// <summary>
    /// The skin scattering table's bindless index while the Skin switch is on, else 0 (a severed limb's skin: <see cref="DebrisRenderer"/>).
    /// </summary>
    public uint SkinTable => SkinShading ? _skinScattering.Index : 0;

    /// <summary>
    /// Whether the skin shading applies to the race <paramref name="race"/> (RACE string id): the Skin page's choice, else
    /// <paramref name="byDefault"/>.
    /// </summary>
    public bool SkinOn(string? race, bool byDefault) => race is not null && _skinRaces is not null && _skinRaces.TryGetValue(race,
        out bool chosen) ? chosen : byDefault;
    /// <summary>
    /// The skin scattering table (<see cref="SkinTable"/>).
    /// </summary>
    readonly SkinScattering _skinScattering;

    /// <summary>
    /// The skin per race, chosen against its default (RACE string id to on or off; the settings' Skin page): a race not in it takes
    /// <see cref="SkinByDefault"/>. Read as the materials are written each frame, so a change shows at once; setting it (also the same, changed,
    /// dictionary) redraws the portraits.
    /// </summary>
    public IReadOnlyDictionary<string, bool>? SkinRaces
    {
        get => _skinRaces;
        set { _skinRaces = value; _portraitShown.Clear(); _materialEpoch++; }
    }
    /// <summary>
    /// Backing field of <see cref="SkinRaces"/>.
    /// </summary>
    IReadOnlyDictionary<string, bool>? _skinRaces;

    /// <summary>
    /// Whether a race's bodies scatter light unless chosen otherwise: every person race but a robot one (RACE <c>is robot</c>: skeletons, metal).
    /// </summary>
    public static bool SkinByDefault(GameRecord race) => !race.GetBool("is robot");

    /// <summary>
    /// Whether the skin shading applies to a body material's race: the Skin page's choice, else the material's default.
    /// </summary>
    bool SkinFor(PartMaterial m) => m.Race is not null && _skinRaces is not null && _skinRaces.TryGetValue(m.Race,
        out bool chosen) ? chosen : m.SkinDefault;

    /// <summary>
    /// The person races of the loaded data (base game and mods) for the Skin page: every RACE record no ANIMAL_CHARACTER uses, by name, with its
    /// default.
    /// </summary>
    public static IReadOnlyList<(string Id, string Name, bool Default)> PersonRaces(GameDatabase db)
    {
        var animal = db.Records.Values.Where(r => r.Type == Data.Fcs.FcsRecordType.AnimalCharacter)
            .SelectMany(r => r.GetReferences("race").Select(x => x.TargetStringId)).ToHashSet();
        return [.. db.Records.Values.Where(r => r.Type == Data.Fcs.FcsRecordType.Race && !animal.Contains(r.StringId))
            .OrderBy(r => r.Name.Trim(), StringComparer.OrdinalIgnoreCase).Select(r => (r.StringId, r.Name.Trim(), SkinByDefault(r)))];
    }

    // Statistics of the last Update / Draw.
    /// <summary>
    /// Characters posed in the last update.
    /// </summary>
    public int Posed => _posed;

    /// <summary>
    /// See <see cref="Posed"/>; counted up by the pose jobs.
    /// </summary>
    int _posed;

    /// <summary>
    /// Characters drawn in the last view.
    /// </summary>
    public int DrawnCharacters { get; private set; }
    /// <summary>
    /// Part instances drawn in the last view.
    /// </summary>
    public int DrawnParts { get; private set; }
    /// <summary>
    /// Triangles drawn in the last view.
    /// </summary>
    public long DrawnTriangles { get; private set; }
    /// <summary>
    /// Draw calls recorded in the last view.
    /// </summary>
    public int DrawCalls { get; private set; }
    /// <summary>
    /// Part instances drawn by mesh LOD level in the last view, and their triangles.
    /// </summary>
    public readonly int[] LevelParts = new int[8];
    /// <summary>
    /// Triangles drawn by mesh LOD level in the last view (see <see cref="LevelParts"/>).
    /// </summary>
    public readonly long[] LevelTriangles = new long[8];
    /// <summary>
    /// CPU time of the last <see cref="Update"/>, in milliseconds.
    /// </summary>
    public double LastUpdateMs { get; private set; }
    /// <summary>
    /// CPU time the last update spent posing, in milliseconds.
    /// </summary>
    public double LastPoseMs { get; private set; }
    /// <summary>
    /// CPU time of the last view's draw recording, in milliseconds.
    /// </summary>
    public double LastDrawCpuMs { get; private set; }
    /// <summary>
    /// How many appearances have a built asset (counted on each read).
    /// </summary>
    public int Assets => _assets.Count(a => a.Value is not null);
    /// <summary>
    /// Loads waiting: the looks drawn this frame that the last <see cref="Update"/> is going to build but has not yet, and the character textures
    /// still to stream in. A look beyond the build reach (a far town's, listed for its portrait or a later approach) is not built until the eye comes
    /// near, so it is not counted: it would keep the background-loading bar up for good.
    /// </summary>
    public int PendingLoads
    {
        get
        {
            // A reused set: the background-loading bar asks every frame.
            _pendingLooks.Clear();
            foreach (var c in Draws.Items)
            {
                if (!_assets.ContainsKey(c.Appearance) && BuildsLook(c, _buildEye, _buildReach))
                    _pendingLooks.Add(c.Appearance);
            }

            foreach (var c in Draws.Distant)
            {
                if (!_assets.ContainsKey(c.Appearance) && BuildsLook(c, _buildEye, _buildReach))
                    _pendingLooks.Add(c.Appearance);
            }

            return _pendingLooks.Count + _content.Textures.AwaitedCount + _content.Textures.UnresidentUsedCount;
        }
    }
    /// <summary>
    /// The set <see cref="PendingLoads"/> counts the waiting looks in, reused between reads.
    /// </summary>
    readonly HashSet<CharacterAppearance> _pendingLooks = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The eye and build reach of the last <see cref="GatherLive"/>, for <see cref="PendingLoads"/> (before the first update nothing is near).
    /// </summary>
    Vector3 _buildEye;
    /// <summary>
    /// The build reach of the last <see cref="GatherLive"/> (see <see cref="_buildEye"/>).
    /// </summary>
    float _buildReach;

    /// <summary>
    /// Whether an update seeing <paramref name="eye"/> and <paramref name="reach"/> builds <paramref name="c"/>'s look when it is missing:
    /// a requested portrait even for a distant squad member, a wanted look (<see cref="WantsAsset"/>) or one the loading screen waits for (any not
    /// deferred while a focus is set: the eye's reach is not the focus's, and one waited for but never built held the screen up for good). The one
    /// rule of <see cref="AssetFor"/>, <see cref="UpdateDistant"/> and <see cref="PendingLoads"/>.
    /// </summary>
    bool BuildsLook(in CharacterInstance c, Vector3 eye, float reach) =>
        _portraitKeys.Contains(c.Key) || !Deferred(c) && (LoadingFocus is not null || WantsAsset(c, eye, reach));

    /// <summary>
    /// Current appearances still being prepared/uploaded (<see cref="LooksPending"/>), or textures still being loaded.
    /// </summary>
    public bool ContentPending => LooksPending || _content.Textures.AwaitedCount > 0 || _content.Textures.UnresidentUsedCount > 0;

    /// <summary>
    /// Current appearances still being prepared/uploaded. Failed assets count as finished. Only looks an update builds (<see cref="BuildsLook"/>)
    /// count: one out of the eye's reach on the title, never built, held its screen up for good.
    /// </summary>
    public bool LooksPending => Draws.Items.Any(c => !_assets.ContainsKey(c.Appearance) && BuildsLook(c, _buildEye, _buildReach))
        || Draws.Distant.Any(c => !_assets.ContainsKey(c.Appearance) && BuildsLook(c, _buildEye, _buildReach));

    /// <summary>
    /// Whether the last draw list holds a character under <paramref name="key"/> (its own instance, not a hidden one listed beside it). With
    /// <see cref="ContentPending"/> false, a listed character's look is prepared or waits for the loading screen to lift (<see cref="Deferred"/>):
    /// what a loading screen waiting for particular characters asks, so it reads the look and place they are drawn with.
    /// </summary>
    public bool Lists(long key)
    {
        foreach (var c in Draws.Items)
            if (c.Key == key) return true;

        return false;
    }

    /// <summary>
    /// While set (a game's loading screen): portraits and characters within <see cref="LoadingReach"/> of this point (x, z) are prepared and counted by
    /// <see cref="ContentPending"/>; the rest wait until it is cleared. The original's loaded zones (the camera's 3 x 3 block) can hold hundreds of
    /// NPCs, and preparing every one of their meshes (their generated levels: up to seconds each) kept the screen up two minutes for a view that
    /// shows a few dozen.
    /// </summary>
    public Vector2? LoadingFocus { get; set; }
    /// <summary>
    /// How far from <see cref="LoadingFocus"/> the loading screen's characters reach (world units).
    /// </summary>
    public float LoadingReach { get; set; } = 3000;

    /// <summary>
    /// Whether <paramref name="c"/> waits for the loading screen to lift (<see cref="LoadingFocus"/>).
    /// </summary>
    bool Deferred(in CharacterInstance c) =>
        LoadingFocus is { } f && Vector2.DistanceSquared(new Vector2(c.Position.X, c.Position.Z), f) > LoadingReach * LoadingReach;
    /// <summary>
    /// The appearance was uploaded or failed with a diagnostic; either completes its loading request.
    /// </summary>
    public bool IsPrepared(CharacterAppearance appearance) => _assets.ContainsKey(appearance);
    /// <summary>
    /// <see cref="IsPrepared"/>, with the hair under its hat fitted too (<see cref="CharacterAsset.HairPending"/>): nothing of the look changes any
    /// more, so it can take another's place on screen.
    /// </summary>
    public bool IsFinished(CharacterAppearance appearance) => _assets.TryGetValue(appearance, out var asset) && asset is not { HairPending: true };
    /// <summary>
    /// Start preparing a scene's essential characters ahead of the world streaming queue, with the hair fitted under their hats unless
    /// <paramref name="withHair"/> is false: then they are drawn first and have it fitted after (render thread).
    /// </summary>
    public void Prefetch(CharacterAppearance appearance, bool withHair = true) => _content.Fetched(appearance, urgent: true, withHair);
    /// <summary>
    /// Prepares a look's meshes without keeping the request (the character editor's next looks), on the urgent queue or the ordinary one; a
    /// close-up's without generated levels. Render thread.
    /// </summary>
    public void Warm(CharacterAppearance appearance, bool urgent, bool close = false) => _content.Warm(appearance, urgent, close);
    /// <summary>
    /// Starts preparing a look urgently as a close-up (the character editor's): its meshes without generated levels, which take nearly all of a
    /// mesh's preparation. Render thread.
    /// </summary>
    public void PrefetchCloseUp(CharacterAppearance appearance) => _content.Prefetch(appearance, close: true);
    /// <summary>
    /// The character editor has closed: drops the close-up preparations it warmed and never showed. Render thread.
    /// </summary>
    public void ReleaseCloseUps()
    {
        _content.ReleaseCloseUps();
        ReleaseStage();
    }
    /// <summary>
    /// Problems met while loading the characters' content (<see cref="CharacterContent.Messages"/>).
    /// </summary>
    public List<string> Messages => _content.Messages;

    /// <summary>
    /// One character in range this frame.
    /// </summary>
    struct Live
    {
        /// <summary>
        /// The asset it is drawn with.
        /// </summary>
        public CharacterAsset Asset;
        /// <summary>
        /// Its model-to-world transform this frame.
        /// </summary>
        public Matrix4x4 World;
        /// <summary>
        /// The bone of another character its node is placed on once the poses are known (<see cref="PlaceAnchored"/>); null: none.
        /// </summary>
        public CharacterAnchor? Anchor;
        /// <summary>
        /// The size it is drawn at (<see cref="CharacterInstance.Scale"/>).
        /// </summary>
        public float Scale;
        /// <summary>
        /// Its bounding sphere's centre in the world.
        /// </summary>
        public Vector3 Centre;
        /// <summary>
        /// Its bounding sphere's radius in the world.
        /// </summary>
        public float Radius;
        /// <summary>
        /// The water's mark on the character, as its instances' flags carry it (<see cref="SoakBits"/>).
        /// </summary>
        public uint Soak;
        /// <summary>
        /// Where its bones start in this frame's palette, and its attach matrices in <see cref="CharacterRenderer._attach"/>.
        /// </summary>
        public int BoneBase, AttachBase;
        /// <summary>
        /// The clips it plays this frame (<see cref="CharacterInstance.Poses"/>).
        /// </summary>
        public IReadOnlyList<CharacterPose>? Poses;
        /// <summary>
        /// Its parts' first entry in <see cref="CharacterRenderer._partFrames"/> (one per asset part).
        /// </summary>
        public int PartBase;
        /// <summary>
        /// What the renderer keeps of it between frames.
        /// </summary>
        public CharState State;
        /// <summary>
        /// <c>Repose</c>: posed this frame (else its last palette is held); the others: the weapon drawn, that weapon the crossbow, the back melee
        /// weapon (as <see cref="AssetPart.ShowsWith"/> takes them).
        /// </summary>
        public bool Repose, WeaponDrawn, RangedDrawn, BackDrawn, WeaponsHidden;
        /// <summary>
        /// The head's pitch in radians (<see cref="CharacterInstance.HeadPitch"/>).
        /// </summary>
        public float HeadPitch;
        /// <summary>
        /// The clips' translations at scale 1 (<see cref="CharacterInstance.UnitMovement"/>) and whether the character is in a player faction
        /// (<see cref="CharacterInstance.IsPlayer"/>).
        /// </summary>
        public bool UnitMovement, IsPlayer;
        /// <summary>
        /// How procedural full-body IK treats this character (<see cref="CharacterIkMode"/>), and how far its world matrix lowers it below its
        /// standing ground position (<see cref="Lowering"/>).
        /// </summary>
        public CharacterIkMode Ik;
        /// <summary>
        /// See <see cref="Ik"/>.
        /// </summary>
        public float Lowering;
        /// <summary>
        /// Deep-water surface placement for a swimming human (<see cref="CharacterInstance.Swim"/>).
        /// </summary>
        public SwimFloat? Swim;
        /// <summary>
        /// The blood of its first 8 body parts, a byte each (<see cref="CharacterInstance.Blood"/>).
        /// </summary>
        public ulong Blood;
        /// <summary>
        /// The body regions the code mods' live layers hide (<see cref="CharacterInstance.HiddenRegions"/>).
        /// </summary>
        public BodyRegions HiddenRegions;
        /// <summary>
        /// The body regions the code mods' live layers show whatever hides them (<see cref="CharacterInstance.ShownRegions"/>).
        /// </summary>
        public BodyRegions ShownRegions;
        /// <summary>
        /// The blood its worn items show, a byte per part as <see cref="Blood"/>: the wound's, or the stain the items kept if more (<see cref="GearBlood"/>).
        /// </summary>
        public ulong WornBlood;
        /// <summary>
        /// Its weapon's blood this frame (<see cref="GearBlood"/>): the colour as 24 bits, the amount and wetness as two bytes.
        /// </summary>
        public float GearColour, GearAmounts;
        /// <summary>
        /// Which of its weapons took the blood of <see cref="GearColour"/>: true the back melee weapon (as <see cref="BackDrawn"/>), false the other.
        /// </summary>
        public bool GearBack;
        /// <summary>
        /// The mods' glows on it this frame (<see cref="Glows"/>; null: none).
        /// </summary>
        public CharacterGlow? Glow;
        /// <summary>
        /// The mods' surface hook values on it this frame (<see cref="SurfaceValues"/>; null: none).
        /// </summary>
        public Dictionary<(int Hook, AttachSlot Slot), Vector4>? Surface;
        /// <summary>
        /// Posed this frame whatever the thinning (the player's, a ragdoll, a new asset or a first pose).
        /// </summary>
        public bool MustPose;
        /// <summary>
        /// How tall it is on screen, in pixels (its diameter over its distance by the view's pixels per radian): the thinning's priority.
        /// </summary>
        public float Pixels;
        /// <summary>
        /// The bolts loaded in its crossbow (<see cref="AssetPart.ShownShots"/>).
        /// </summary>
        public int Shots;
        /// <summary>
        /// The bolts stuck in it, drawn on their bones (<see cref="CharState.BoltLocal"/>).
        /// </summary>
        public IReadOnlyList<StuckBoltMesh> Bolts;
        /// <summary>
        /// The limb held at its <c>mouth</c> point (<see cref="CharacterInstance.Mouth"/>; null: none).
        /// </summary>
        public MouthMesh? Mouth;
        /// <summary>
        /// The rigid meshes code mods hang on its bones (<see cref="CharacterInstance.BoneMeshes"/>).
        /// </summary>
        public IReadOnlyList<Simulation.BoneMesh> BoneMeshes;
        /// <summary>
        /// The ragdoll's bones over the animation (null: none).
        /// </summary>
        public BonePose? Bones;
        /// <summary>
        /// Its <see cref="CharacterInstance.Key"/>.
        /// </summary>
        public long Key;
        /// <summary>
        /// Its <see cref="CharacterInstance.Character"/>.
        /// </summary>
        public Simulation.CharacterId? Character;
        /// <summary>
        /// Beyond <see cref="DrawDistance"/> (or <see cref="CharacterInstance.Hidden"/>) but posed for its portrait (<see cref="PortraitRequests"/>):
        /// not drawn in the world.
        /// </summary>
        public bool PortraitOnly;
        /// <summary>
        /// In a loaded building's interior (<see cref="WorldObjectRenderer.InteriorAt"/>), found once a frame for every view.
        /// </summary>
        public bool Interior;
        /// <summary>
        /// In a loaded building's room (<see cref="WorldObjectRenderer.InteriorAt(Vector3, ref WorldObjectRenderer.InteriorMemo)"/>), under a roof or
        /// not, whose interior mask cuts the terrain (<see cref="WorldObjectRenderer.CutsItsGround"/>): where the IK keeps one that stands on a floor
        /// to the floors (<see cref="IkGround.OnRoomFloor"/>).
        /// </summary>
        public bool InCutRoom;
        /// <summary>
        /// In a building interior whose roof is currently closed (not in <see cref="WorldObjectRenderer.InteriorView"/>): its textures are not
        /// forced to full resolution beyond the 8 m close bubble unless GPU feedback sees them through a doorway.
        /// </summary>
        public bool ClosedInterior;
        /// <summary>
        /// Holds bones taken from another character (<see cref="CharacterInstance.FreezeFrom"/>): never posed.
        /// </summary>
        public bool Frozen;
        /// <summary>
        /// Neither it, its shadow nor its mirror image can be in view (<see cref="Shown"/>), and it is no portrait: not posed, its last palette held.
        /// </summary>
        public bool OffScreen;
        /// <summary>
        /// Posed this frame with no motion from its last palette: it has none yet, or it comes back on screen after poses were skipped.
        /// </summary>
        public bool Snap;
        /// <summary>
        /// Whether its parts are placed for this update (<see cref="Place"/>) and their draw rows complete (<see cref="Dress(ref Live)"/>).
        /// </summary>
        public bool Placed, Dressed;
    }

    /// <summary>
    /// What the renderer keeps of a character between frames (by <see cref="CharacterInstance.Key"/>): its last posed palette and the one before.
    /// </summary>
    sealed class CharState
    {
        /// <summary>
        /// The last posed bone palette and the one before it (for motion vectors), and the same for the attach matrices.
        /// </summary>
        public Matrix4x4[] Bones = [], Previous = [], Attach = [], PreviousAttach = [];
        /// <summary>
        /// The last drawn model-to-world transform and the one before it.
        /// </summary>
        public Matrix4x4 World, PreviousWorld;
        /// <summary>
        /// Whether <see cref="World"/> has been set (the first frame's previous transform is the current one).
        /// </summary>
        public bool HasWorld;
        /// <summary>
        /// The update stamp in which it still waits to be placed on its carrier's bone, and the last one it was placed on it in
        /// (<see cref="PlaceAnchored"/>).
        /// </summary>
        public long AnchorDue = -1, Anchored = -1;
        /// <summary>
        /// The current palette's stamp (-1 before its first pose) and the last update seen (<see cref="EvictStates"/> forgets it after 60).
        /// </summary>
        public long Posed = -1, Seen;
        /// <summary>
        /// Whether the ray tracer took this palette and can reuse its skinned geometry if the next pose matches.
        /// </summary>
        public bool Traced;
        /// <summary>
        /// Its index in <see cref="CharacterRenderer._live"/> in the update it was last seen in (<see cref="LiveIndex"/>).
        /// </summary>
        public int Live;
        /// <summary>
        /// Its capsules in the world for the ground trails, and the update stamp they were taken in (<see cref="TakeContacts"/>).
        /// </summary>
        public BodyCapsule[] Contacts = [];
        /// <summary>
        /// See <see cref="Contacts"/>.
        /// </summary>
        public long ContactsAt = -1;
        /// <summary>
        /// The layer each entry of the character's poses last named, so a clip that plays on is not looked up by its name again
        /// (<see cref="LayerOf"/>).
        /// </summary>
        public (string Animation, string? RecordId, LayerDef? Def)[] Layers = [];
        /// <summary>
        /// The rig <see cref="Layers"/> are of.
        /// </summary>
        public SkeletonRig? LayersRig;
        /// <summary>
        /// The pose-rate period the character was last seen in (<see cref="PosePixelSteps"/>).
        /// </summary>
        public long PoseBucket = long.MinValue;
        /// <summary>
        /// What the last update drew it with, for picking (<see cref="RayHit"/>): its asset, weapon, bounding sphere, and whether it is drawn in the
        /// world.
        /// </summary>
        public CharacterAsset? Asset;
        /// <summary>
        /// The weapon state of the last update (see <see cref="Live.Repose"/>), and whether it is drawn in the world.
        /// </summary>
        public bool WeaponDrawn, RangedDrawn, BackDrawn, WeaponsHidden, InWorld;
        /// <summary>
        /// Each stuck bolt's transform in its bone's frame, fixed the first time it was drawn (by bolt id).
        /// </summary>
        public readonly Dictionary<int, Matrix4x4> BoltLocal = [];
        /// <summary>
        /// Each bone mesh's debris identity by its key (<see cref="AddBoneMeshes"/>), so the temporal upscalers get its motion; null before the first.
        /// </summary>
        public Dictionary<string, long>? BoneMeshIds;
        /// <summary>
        /// The bounding sphere's centre in the world at the last update (<see cref="RayHit"/>).
        /// </summary>
        public Vector3 Centre;
        /// <summary>
        /// The bounding sphere's radius at the last update.
        /// </summary>
        public float Radius;
        /// <summary>
        /// Its last indoors answer (<see cref="Live.Interior"/>), asked again once it has moved.
        /// </summary>
        public WorldObjectRenderer.InteriorMemo Interior;
        /// <summary>
        /// The room whose roof cover (<see cref="InteriorVolume.CoveredWhenReady"/>) was last checked for <see cref="Live.Interior"/>, where it was
        /// checked and the answer; cleared while its floor collision is still building.
        /// </summary>
        public InteriorVolume? CoverRoom;
        /// <summary>
        /// See <see cref="CoverRoom"/>.
        /// </summary>
        public Vector3 CoverAt;
        /// <summary>
        /// See <see cref="CoverRoom"/>.
        /// </summary>
        public bool Covered;
        /// <summary>
        /// Its bones were taken from another character (<see cref="Freeze"/>) and are never posed.
        /// </summary>
        public bool Frozen;
        /// <summary>
        /// The ragdoll bones it was last posed with: the same object again (a frozen ragdoll) needs no pose every frame.
        /// </summary>
        public BonePose? PosedRagdoll;
        /// <summary>
        /// Off screen at the last update (<see cref="Live.OffScreen"/>).
        /// </summary>
        public bool OffScreen;
        /// <summary>
        /// Last posed derived <c>Bip01 Head</c> Y (scaled by the character's node scale) while swimming, reused on frames poses are thinned.
        /// </summary>
        public float SwimHeadY;
        /// <summary>
        /// Whether <see cref="SwimHeadY"/> holds a value from the current asset's swim pose.
        /// </summary>
        public bool HasSwimHeadY;
        /// <summary>
        /// The walk its parts' materials were last seen in (<see cref="_materialWalk"/>) and what it showed then (<see cref="ShownParts"/>).
        /// </summary>
        public int MaterialWalk;
        /// <summary>
        /// See <see cref="MaterialWalk"/>.
        /// </summary>
        public ShownParts MaterialParts;
        /// <summary>
        /// The textures the parts in <see cref="MaterialParts"/> can read, by bucket (<see cref="PartMaterial.TextureBit"/>).
        /// </summary>
        public Vector256<ulong> MaterialTextures;
        /// <summary>
        /// The water's mark (<see cref="Soaked"/>): how high it reaches up the body's own mesh, its strength (1 down to 0) and the seconds left
        /// before it fades.
        /// </summary>
        public float SoakHeight = -1, SoakStrength, SoakTimer;
        /// <summary>
        /// The clock the water's mark was last stepped at (NaN: never).
        /// </summary>
        public double SoakAt = double.NaN;
        /// <summary>
        /// The hanging gear's swing per sway point of its asset (<see cref="GearSway"/>) and the motion clock it was last stepped at (NaN: never).
        /// </summary>
        public GearSway.State[] Sway = [];
        /// <summary>
        /// How many of <see cref="Bones"/> are its rig's: the first ones; past them come the copies swinging gear is skinned to
        /// (<see cref="CharacterAsset.SwayPalette"/>).
        /// </summary>
        public int RigBones;
        /// <summary>
        /// See <see cref="Sway"/>.
        /// </summary>
        public double SwayAt = double.NaN;
        /// <summary>
        /// Optional bobblehead spring state (<see cref="BigHeadMode"/>).
        /// </summary>
        public BigHeadMode.State Bobble;
        /// <summary>
        /// Persistent procedural IK state for this character (<see cref="CharacterIk"/>).
        /// </summary>
        public readonly CharacterIk.State Ik = new();
    }

    /// <summary>
    /// Per-frame thread-safe terrain and floor sampler captured before parallel posing (<see cref="PrepareGround"/>).
    /// </summary>
    readonly IkGround _ikGround = new();

    /// <summary>
    /// Captures the terrain height snapshot and nearby building/feature surfaces for this frame's procedural character IK (<see cref="CharacterIk"/>).
    /// Call on the render thread before <see cref="Update"/>, which uses it once.
    /// </summary>
    public void PrepareGround(Terrain.TerrainRenderer? terrain, WorldObjects? objects, Vector3 centre)
    {
        if (CharacterIk.Enabled) _ikGround.Capture(terrain, objects, centre, CharacterIk.GroundCaptureRadius);
        else _ikGround.Capture(null, null, centre, 0);
    }

    /// <summary>
    /// The simulation's seconds between the ticks (stopped while paused, faster at the fast speeds, smooth from frame to frame): what the hanging
    /// gear swings by (<see cref="GearSway"/>). The pose clock without one.
    /// </summary>
    public Func<double>? MotionClock { get; set; }

    /// <summary>
    /// <see cref="MotionClock"/> at the start of this update.
    /// </summary>
    double _motionSeconds;

    /// <summary>
    /// The game's seconds (stopped while paused, faster at the fast speeds): what the water's mark dries by. The pose clock without one.
    /// </summary>
    public Func<double>? SoakClock { get; set; }

    /// <summary>
    /// <see cref="SoakClock"/> now, or the pose clock's seconds.
    /// </summary>
    double SoakNow => SoakClock?.Invoke() ?? _poseSeconds;

    /// <summary>
    /// <see cref="SoakNow"/> at the start of this update.
    /// </summary>
    double _soakSeconds;

    /// <summary>
    /// The mark the water leaves on a character (docs/character-renderer.md "Wetness"; the game's <c>waterLine</c>): it reaches 1.1 times as high up
    /// the body as the water was deep over the character's place, at full strength for 300 s after the deepest wade, the last 40 fading; while it
    /// fades in shallower water its height comes down a unit a second. A character first seen is marked by the water it stands in.
    /// </summary>
    void Soaked(ref Live l, CharState state)
    {
        const float lasts = 300, fades = 40;
        double now = _soakSeconds;
        float depth = 1.1f * (Meitou.Data.World.WorldWater.Height - l.World.Translation.Y);

        if (double.IsNaN(state.SoakAt))
        {
            (state.SoakHeight, state.SoakStrength, state.SoakTimer) = depth > 0 ? (depth, 1, lasts) : (-1, 0, 0);
        }
        else if (depth >= state.SoakHeight)
        {
            (state.SoakHeight, state.SoakStrength, state.SoakTimer) = (MathF.Max(depth, -1), 1, lasts);
        }
        else if (state.SoakStrength > 0)
        {
            float dt = (float)Math.Clamp(now - state.SoakAt, 0, 1);
            state.SoakTimer -= dt;
            if (state.SoakTimer < fades) state.SoakStrength = MathF.Max(state.SoakStrength - dt / fades, 0);
            if (state.SoakStrength < 0.9f && depth > 0) state.SoakHeight -= dt;
        }

        state.SoakAt = now;
        l.Soak = SoakBits(state.SoakHeight, state.SoakStrength);
    }

    /// <summary>
    /// A mark in the instance flags' bits 1 to 11 (CharacterShaders.Vertex): its height in half units (6 bits: 31.5 units and up is the whole body),
    /// then its strength (5 bits).
    /// </summary>
    internal static uint SoakBits(float height, float strength)
    {
        uint h = (uint)Math.Clamp(MathF.Round(height * 2), 0, 63), s = (uint)MathF.Round(Math.Clamp(strength, 0, 1) * 31);
        return h == 0 || s == 0 ? 0 : (h | s << 6) << 1;
    }

    /// <summary>
    /// Gives the character <paramref name="key"/> the bones of <paramref name="from"/> as last posed, held from now on and never posed (a cut-off
    /// head keeps the pose of the moment it was cut, taken before its own look is ready). False when <paramref name="from"/> has no posed bones.
    /// Render thread, between updates.
    /// </summary>
    public bool HoldPose(long key, long from)
    {
        if (!_states.TryGetValue(from, out var source) || source.Posed < 0 || source.Bones.Length == 0) return false;
        int bones = source.RigBones > 0 ? source.RigBones : source.Bones.Length;
        _states[key] = new CharState { Bones = source.Bones.AsSpan(0, bones).ToArray(), Previous = source.Bones.AsSpan(0, bones).ToArray(),
            RigBones = bones, Posed = _updateStamp, Seen = _updateStamp, Frozen = true };
        return true;
    }

    /// <summary>
    /// <see cref="CharacterInstance.FreezeFrom"/>: the held bones (<see cref="HoldPose"/>, taken now if they were not), sized for
    /// <paramref name="asset"/>; false while there are none for its skeleton, and the character is not drawn.
    /// </summary>
    bool Freeze(long key, long from, CharacterAsset asset)
    {
        if ((!_states.TryGetValue(key, out var own) || !own.Frozen) && (!HoldPose(key, from) || !_states.TryGetValue(key, out own)))
            return false;
        int bones = asset.Rig.BoneCount;
        if ((own.RigBones > 0 ? own.RigBones : own.Bones.Length) != bones) return false;
        if (own.Bones.Length != asset.PaletteCount)
        {
            // The held bones, with unswung copies when the asset's gear is skinned to copies.
            var held = new Matrix4x4[asset.PaletteCount];
            for (int at = 0; at < held.Length; at += bones) own.Bones.AsSpan(0, bones).CopyTo(held.AsSpan(at));
            (own.Bones, own.Previous, own.RigBones) = (held, [.. held], bones);
        }
        if (own.Attach.Length != asset.AttachCount)
            (own.Attach, own.PreviousAttach) = (new Matrix4x4[asset.AttachCount], new Matrix4x4[asset.AttachCount]);
        return true;
    }

    /// <summary>
    /// What is kept of each character between frames, by <see cref="CharacterInstance.Key"/>; evicted once unseen (<see cref="EvictStates"/>).
    /// </summary>
    readonly Dictionary<long, CharState> _states = [];
    /// <summary>
    /// The thinning by size on screen (engine choice, a performance measure: the original poses every animated character every frame): a character at
    /// least as many pixels tall as the first step is posed every frame, smaller ones at most 30, 15 and 7.5 times a second past each step (a skipped
    /// frame holds the last palette), each on a phase of its own so the poses spread over the frames. At most <see cref="FullRateBudget"/>
    /// characters, the largest on screen first, take the full rate; the next ones at least the second rate.
    /// <see cref="CharacterInstance.FullRateAnimation"/> (the player's first characters and the selected one) always keeps the full rate.
    /// </summary>
    public float[] PosePixelSteps { get; set; } = [100, 50, 25];
    /// <summary>
    /// The most characters posed at the full rate by their size alone (the nearest, largest first).
    /// </summary>
    public int FullRateBudget { get; set; } = 48;
    /// <summary>
    /// Pixels per radian of the view (<see cref="SetView"/>), for <see cref="Live.Pixels"/>.
    /// </summary>
    float _viewPixelsPerRadian = Data.World.TerrainLod.ProjectionScale(1080, MeshLod.GameLens);
    /// <summary>
    /// With fewer characters than this drawn in the world, none is thinned: every one is posed every frame.
    /// </summary>
    const int ThinFromCharacters = 100;
    /// <summary>
    /// The pose rate inside the first step's distance, halved past each step (in poses per second, a frame rate above it poses every frame).
    /// </summary>
    const double PoseRateHz = 60;
    /// <summary>
    /// The seconds the pose rates count in (the game's animation clock, which a recorded flight steps by its frame time, so a take poses the same
    /// however slowly it is drawn); null: the real time.
    /// </summary>
    public Func<double>? PoseClock { get; set; }

    /// <summary>
    /// The pose clock's seconds at the start of this update (<see cref="PoseClock"/>, else the real time), for the thinning's buckets.
    /// </summary>
    double _poseSeconds;

    /// <summary>
    /// Whether a character placed at <paramref name="position"/> can come within <see cref="DrawDistance"/> of <paramref name="eye"/> this frame,
    /// with a margin for the largest bodies' size: the host leaves out the poses and the ragdoll of the rest, which <see cref="Update"/> never reads
    /// (only their look and place, for loading).
    /// </summary>
    public bool InReach(Vector3 position, Vector3 eye, float distanceScale = 1) =>
        Vector3.DistanceSquared(position, eye) <= NearReachAt(distanceScale) * NearReachAt(distanceScale);
    /// <summary>
    /// The margin added to <see cref="DrawDistance"/> for the largest bodies' size, in world units.
    /// </summary>
    const float ReachMargin = 2000;
    /// <summary>
    /// The distance within which a character may be drawn this frame (<see cref="DrawDistance"/> plus the margin): the simulation's near radius for
    /// its far cadence.
    /// </summary>
    public float NearReach => NearReachAt(1);

    /// <summary>
    /// The distance within which a character drawn <paramref name="distanceScale"/> times further (<see cref="CharacterInstance.DrawDistanceScale"/>)
    /// may be drawn this frame.
    /// </summary>
    public float NearReachAt(float distanceScale) => NearReachOf(DrawDistance, distanceScale);

    /// <summary>
    /// <see cref="NearReachAt"/> for a draw distance, the one place the draw distance and its margin make a reach: also the simulation's near radius
    /// in a run without the renderer (<c>--no-gpu</c>).
    /// </summary>
    internal static float NearReachOf(float drawDistance, float distanceScale) => drawDistance * distanceScale + ReachMargin;

    /// <summary>
    /// The planes of the view the characters are shown in this frame (the host sets them before <see cref="Update"/>), for the off-screen rule
    /// (<see cref="Shown"/>); null: every character in range counts as shown.
    /// </summary>
    public Vector4[]? ShownView { get; set; }
    /// <summary>
    /// The water's height while the water reflection shows characters (else null): a character whose mirror image is in view counts as shown.
    /// </summary>
    public float? ShownMirror { get; set; }
    /// <summary>
    /// The light the last colour view was drawn with (towards the sun or moon): its shadows are cast away from it.
    /// </summary>
    Vector3 _shownLight = Vector3.UnitY;

    /// <summary>
    /// Lit lamps whose light spheres intersect <see cref="ShownView"/>: an off-screen character standing inside one can still cast a traced lamp
    /// shadow into the view, so <see cref="Shown"/> keeps it posed and in <see cref="RayCharacters"/>.
    /// </summary>
    readonly List<(Vector3 Position, float Radius)> _shownLamps = [];

    /// <summary>
    /// World-space bounding box enclosing every sphere in <see cref="_shownLamps"/>, for fast rejection in <see cref="Shown"/>.
    /// </summary>
    Vector3 _shownLampsMin, _shownLampsMax;

    /// <summary>
    /// Updates the frustum-visible lamps checked by <see cref="Shown"/> when traced lamp shadows are active (empty when off or no lamps are lit).
    /// </summary>
    internal void SetShownLamps(WorldLamps? lamps, Vector4[]? frustum)
    {
        _shownLamps.Clear();
        if (lamps is not { InGrid: > 0 } || frustum is null) return;

        lamps.CollectInFrustum(frustum, _shownLamps);
        if (_shownLamps.Count == 0) return;

        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < _shownLamps.Count; i++)
        {
            var (p, radius) = _shownLamps[i];
            var r = new Vector3(radius);
            min = Vector3.Min(min, p - r);
            max = Vector3.Max(max, p + r);
        }

        (_shownLampsMin, _shownLampsMax) = (min, max);
    }

    /// <summary>
    /// Whether a character's sphere can show in this frame's view (engine choice, a performance measure): the sphere itself, its shadow (the sphere
    /// swept away from the light as far as a shadow of its size can fall, at a light at least 3° high), its mirror image in the water, or its overlap
    /// with a frustum-visible lamp while traced lamp shadows are on. A character not shown is not posed: its held palette is still drawn (a far
    /// shadow cascade is kept for up to 32 frames, and would miss it when it comes into view), and it is posed again, with no motion from that
    /// palette, the frame it comes back.
    /// </summary>
    bool Shown(Vector3 centre, float radius)
    {
        if (ShownView is not { } planes) return true;
        var r = new Vector3(radius);
        if (WorldCamera.Intersects(planes, centre - r, centre + r)) return true;
        var light = _shownLight;
        float up = MathF.Max(MathF.Abs(light.Y), 0.05f);
        var tip = centre - new Vector3(light.X, up, light.Z) * (2 * radius / up);
        if (WorldCamera.Intersects(planes, Vector3.Min(centre, tip) - r, Vector3.Max(centre, tip) + r)) return true;
        if (ShownMirror is { } water)
        {
            var mirrored = new Vector3(centre.X, 2 * water - centre.Y, centre.Z);
            if (WorldCamera.Intersects(planes, mirrored - r, mirrored + r)) return true;
        }

        if (_shownLamps.Count == 0) return false;
        if (centre.X + radius < _shownLampsMin.X || centre.X - radius > _shownLampsMax.X
            || centre.Y + radius < _shownLampsMin.Y || centre.Y - radius > _shownLampsMax.Y
            || centre.Z + radius < _shownLampsMin.Z || centre.Z - radius > _shownLampsMax.Z)
            return false;

        for (int i = 0; i < _shownLamps.Count; i++)
        {
            var (p, lampRadius) = _shownLamps[i];
            float reach = lampRadius + radius;
            if (Vector3.DistanceSquared(centre, p) <= reach * reach) return true;
        }

        return false;
    }

    /// <summary>
    /// The pose interval, in steps of the full rate, for a character <paramref name="pixels"/> tall: doubled past each of
    /// <see cref="PosePixelSteps"/>.
    /// </summary>
    int PoseInterval(float pixels)
    {
        int interval = 1;
        foreach (float step in PosePixelSteps)
            if (pixels < step) interval *= 2;
        return interval;
    }

    /// <summary>
    /// This frame's characters in range (the first <see cref="_liveCount"/>), grown as needed and reused.
    /// </summary>
    Live[] _live = new Live[256];
    /// <summary>
    /// Scratch buffer of live assets passed to <see cref="CharacterBulgeArena.BakeFrame"/>, reused across frames.
    /// </summary>
    CharacterAsset[] _bulgeAssets = [];
    /// <summary>
    /// What the gather's jobs found of each entry of the draw list, by its index there (<see cref="Find"/>).
    /// </summary>
    Found[] _found = [];
    /// <summary>
    /// Where each live character comes from and goes to, by its index in <see cref="_live"/> (<see cref="Enlist"/>).
    /// </summary>
    Entry[] _entries = [];
    /// <summary>
    /// How many of <see cref="_live"/> are characters (the first ones, then the icons), and how many of those can show.
    /// </summary>
    int _characterCount, _onScreen;
    /// <summary>
    /// Whether this update thins the poses out by size (<see cref="PosePixelSteps"/>), and from how many pixels on a character may keep the full rate
    /// (<see cref="FullRateBudget"/>).
    /// </summary>
    bool _thinned;
    /// <summary>
    /// See <see cref="_thinned"/>.
    /// </summary>
    float _fullRatePixels;
    /// <summary>
    /// Scratch: the sizes on screen that ask for the full rate.
    /// </summary>
    readonly List<float> _fullRates = [];
    /// <summary>
    /// The live characters that show other parts than at the last whole walk (<see cref="CollectSlotParts"/>), those with loose meshes
    /// (<see cref="CollectBolts"/>) and those that carry a light (<see cref="CollectLamps"/>).
    /// </summary>
    readonly LiveMarks _partsChanged = new(), _withMeshes = new(), _withLamps = new();
    /// <summary>
    /// How many entries of <see cref="_live"/> are this frame's.
    /// </summary>
    int _liveCount;
    /// <summary>
    /// The animation layers of the character this thread is posing (<see cref="LayersOf"/>).
    /// </summary>
    [ThreadStatic] static List<ActiveLayer>? s_layers;
    /// <summary>
    /// This frame's attach matrices of every live character (the first <see cref="_attachCount"/>), grown as needed.
    /// </summary>
    Matrix4x4[] _attach = new Matrix4x4[256];
    /// <summary>
    /// How many entries of <see cref="_attach"/> are this frame's.
    /// </summary>
    int _attachCount;
    /// <summary>
    /// This frame's bone palettes and the previous ones, in host-visible frame memory (the same slice when motion vectors are off).
    /// </summary>
    Transient _bones, _previousBones;
    /// <summary>
    /// The parts shown on the live characters walked this frame (<see cref="CollectSlotParts"/>), each once, whose materials the update writes.
    /// </summary>
    readonly List<AssetPart> _slotParts = [];
    /// <summary>
    /// The textures this update's offers found unloaded, asked for again on the render thread (<see cref="OfferTextureNeeds"/>).
    /// </summary>
    readonly ConcurrentQueue<WorldTexture> _unloaded = new();
    /// <summary>
    /// The count of walks over the live characters, which marks the characters whose materials the last one checked
    /// (<see cref="CharState.MaterialWalk"/>).
    /// </summary>
    int _materialWalk;
    /// <summary>
    /// The update and material epoch of the last whole walk.
    /// </summary>
    (long Stamp, int Epoch) _materialWalked = (long.MinValue, 0);
    /// <summary>
    /// The most updates between two whole walks: the material table retires what was not used for <see cref="CharacterMaterialTable.IdleUpdates"/>.
    /// </summary>
    const int MaterialWalkUpdates = CharacterMaterialTable.IdleUpdates / 4;
    /// <summary>
    /// The update's count, the stamp the states, materials and parts are marked with.
    /// </summary>
    long _updateStamp;
    /// <summary>
    /// The character textures' memory governor.
    /// </summary>
    readonly CharacterTextureBudget _budget = new();
    /// <summary>
    /// Unit horizontal camera look direction on XZ for the 201° off-camera texture pre-warm cone (<see cref="Vector2.Zero"/> when unknown).
    /// </summary>
    internal Vector2 EyeForward { get; set; }
    /// <summary>
    /// Camera XZ forward at the last texture-budget commit, to trigger an immediate rescan when turning past
    /// <see cref="PrewarmCone.TurnedPastRescan"/>.
    /// </summary>
    Vector2 _lastBudgetForward;

    /// <summary>
    /// Tells the character textures' mip streaming the camera: the render size in pixels and the vertical field of view (the upscaler's LOD bias is
    /// the context's).
    /// </summary>
    public void SetView(int width, int height, float fieldOfView)
    {
        _content.Textures.Mips.SetView(width, height, fieldOfView, Gpu.LodBias);

        // The generated levels are placed by their deviation in rendered pixels, at the game's lens at the narrowest: a longer lens (photo mode,
        // the cinema's zoom) draws a far character large, and the levels, picked by distance, then come as much sooner as the lens is narrower
        // (LensLod).
        _content.LodPixelsPerRadian = Data.World.TerrainLod.ProjectionScale(height, MathF.Max(fieldOfView, MeshLod.GameLens));
        _viewPixelsPerRadian = Data.World.TerrainLod.ProjectionScale(height, fieldOfView);
        LensLod = MeshLod.LensFactor(fieldOfView);
        _viewKnown = true;
    }

    /// <summary>
    /// Whether <see cref="SetView"/> has been called: until then nothing is thinned or culled as tiny.
    /// </summary>
    bool _viewKnown;
    /// <summary>
    /// Wait, at the next <see cref="Update"/> after <see cref="SetView"/>, for every asset and texture (stills).
    /// </summary>
    public bool SettleFirst { get; set; }
    /// <summary>
    /// The device's texture LOD bias at the start of this update, which the bindless texture indices are made for.
    /// </summary>
    float _textureBias;
    /// <summary>
    /// The device's stand-in texture for slots whose texture is missing or not resident.
    /// </summary>
    uint _textureStandIn;

    /// <summary>
    /// What every material record depends on besides its material: the bias, the stand-in, the samplers and whether the visibility buffer is on
    /// (its hair entry). A change (or a skin setting's) starts a new epoch, and each record is written again when next used.
    /// </summary>
    (float, uint, int, bool) _materialInputs;
    /// <summary>
    /// The last texture cache version checked for changed material bindings (<see cref="ChangedTextures"/>).
    /// </summary>
    int _textureVersion;
    /// <summary>
    /// The material records' epoch (see <see cref="_materialInputs"/>); a record written in an older one is written again.
    /// </summary>
    int _materialEpoch = 1;
    /// <summary>
    /// Last observed <see cref="ItemColours.ColouriseAll"/>; a change clears cached portraits and starts a new material epoch.
    /// </summary>
    bool _colouriseAll = ItemColours.ColouriseAll;

    /// <summary>
    /// The check for records drawn with a freed texture index (<c>MEITOU_DIAG_FAULT=1</c>, issue #319); null otherwise.
    /// </summary>
    readonly StaleMaterialCheck? _staleCheck;

    /// <summary>
    /// Compiles the colour, depth and motion programs and makes the content, the skin table and the pass timers.
    /// </summary>
    public CharacterRenderer(IGpuContext gpu, GameInstall install, GameDatabase db, AssetLocator assetLocator, CharacterRigs? rigs = null,
        TextureFeedback? feedback = null)
    {
        Gpu = gpu;
        _feedback = feedback is { Enabled: true } ? feedback : null;
        _nativeFrame = new NativeFrame(gpu, extraStorage: 5);
        var colourFragment = CharacterShaders.Fragment(gpu.Shaders.DiscardNeedsLateDepth, worldOnly: true);
        _colourProg = new ReflectedProgram(gpu, _nativeFrame, CharacterShaders.Vertex(),
            Gi.GiResolveShaders.WithAlbedo(colourFragment, inShader: true), "characters", CharacterShaders.InstanceLocation);
        _depthProg = new ReflectedProgram(gpu, _nativeFrame, CharacterShaders.DepthVertex(), CharacterShaders.DepthFragment(), "characters depth",
            CharacterShaders.InstanceLocation);
        _motionProg = new ReflectedProgram(gpu, _nativeFrame, CharacterShaders.MotionVertex(), CharacterShaders.MotionFragment(), "characters motion",
            CharacterShaders.InstanceLocation);
        _hoverMaskProg = new ReflectedProgram(gpu, _nativeFrame, CharacterShaders.Vertex(), CharacterShaders.PrepassFragment(maskAlpha: true),
            "characters hover mask", CharacterShaders.InstanceLocation);   // made here, not at the first hover: it would compile in that frame
        _content = new CharacterContent(gpu, install, db, assetLocator, rigs, _feedback);
        _skinScattering = new SkinScattering(gpu);
        if (gpu.Bindless is BindlessTable { Freed: { } freed }) _staleCheck = new StaleMaterialCheck(freed);
        _colourTimer = new PassTimer(gpu);
        _depthTimer = new PassTimer(gpu);
        _seeThroughFaulted = gpu.GuardPipelines(SeeThroughPipeline) == PipelineRecord.Faulted;
    }

    /// <summary>
    /// The VRAM guard the character texture cache answers to (null: none).
    /// </summary>
    public VramGuard? Guard { get => _content.Textures.Guard; set => _content.Textures.Guard = value; }
    /// <summary>
    /// The characters' texture cache (the VRAM dump lists it).
    /// </summary>
    public WorldTextureCache Textures => _content.Textures;

    /// <summary>
    /// The skeleton rigs and pose setups the characters are drawn with; the simulation's ragdolls pose from the same ones.
    /// </summary>
    public CharacterRigs Rigs => _content.Rigs;

    /// <summary>
    /// Rigs that find files as the renderer does, to share with the simulation
    /// (<see cref="CharacterRenderer(IGpuContext, GameInstall, GameDatabase, AssetLocator, CharacterRigs?)"/>).
    /// </summary>
    public static CharacterRigs CreateRigs(GameDatabase db, AssetLocator assets) => CharacterContent.CreateRigs(db, assets);

    // ------------------------------------------------------------------ per frame

    /// <summary>
    /// How far back along its flight a stuck bolt sits from its bone's origin (engine choice: the original takes 0.6 times a random vertex of the
    /// body near the bone).
    /// </summary>
    const float BoltDepth = 2;

    /// <summary>
    /// The bolts stuck in this update's posed characters (docs/game/combat.md "Bolt visuals"), as loose meshes into <paramref name="into"/> (cleared
    /// first), after <see cref="Update"/>: each fixed to its bone the first time it is seen, its +z along the flight and pulled back from the bone's
    /// origin by <see cref="BoltDepth"/>, then carried by the bone (a ragdoll's included), as the original attaches it to the bone keeping its world
    /// orientation (<c>FUN_14052bfa0</c>). An animal's held limb and the code mods' bone meshes come with them (<see cref="AddMouth"/>,
    /// <see cref="AddBoneMeshes"/>; <paramref name="centreOf"/>: a debris mesh's bounds centre in its own space, loading it).
    /// </summary>
    public void CollectBolts(List<DebrisPiece> into, Func<string, Vector3?> centreOf)
    {
        into.Clear();
        foreach (int i in _withMeshes.InOrder())
        {
            ref var l = ref _live[i];
            AddMouth(ref l, into);
            AddBoneMeshes(ref l, into, centreOf);
            var state = l.State;
            if (l.Bolts is not { Count: > 0 } bolts || l.PortraitOnly)
            {
                if (l.Bolts is not { Count: > 0 }) state.BoltLocal.Clear();
                continue;
            }
            var rig = l.Asset.Rig;
            if (state.Bones.Length != l.Asset.PaletteCount) continue;
            if (state.BoltLocal.Count > bolts.Count)
            {
                foreach (int id in state.BoltLocal.Keys.ToArray())
                    if (!bolts.Any(b => b.Id == id)) state.BoltLocal.Remove(id);
            }

            int root = rig.Skeleton.Bones.FirstOrDefault(b => b.Parent is null)?.Handle ?? 0;
            foreach (var bolt in bolts)
            {
                int h = rig.Handle(bolt.Bone) ?? root;
                if ((uint)h >= (uint)state.Bones.Length) continue;

                // The bone's posed frame: its binding transform times its skin matrix (which is relative to the binding), placed in the world.
                var bind = Matrix4x4.CreateScale(rig.BindScale[h]) * Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(rig.BindRotationInverse[h]))
                    * Matrix4x4.CreateTranslation(rig.BindPosition[h]);
                var bone = bind * state.Bones[h] * l.World;
                if (!state.BoltLocal.TryGetValue(bolt.Id, out var local))
                {
                    var flight = Vector3.TransformNormal(bolt.Direction, l.World);
                    if (flight.LengthSquared() < 1e-8f || !Matrix4x4.Invert(bone, out var inverse)) continue;
                    flight = Vector3.Normalize(flight);
                    var placed = Matrix4x4.CreateFromQuaternion(TurnZ(flight)) * Matrix4x4.CreateTranslation(bone.Translation - flight * BoltDepth);
                    state.BoltLocal[bolt.Id] = local = placed * inverse;
                }
                if (!Matrix4x4.Decompose(local * bone, out _, out var rotation, out var position)) continue;
                into.Add(new DebrisPiece(bolt.Mesh, 1, rotation, position));
            }
        }
    }

    /// <summary>
    /// Whether <see cref="CollectBolts"/> has something to add for the character, or to forget.
    /// </summary>
    static bool HasMeshes(in Live l, CharState state) =>
        l.Bolts.Count > 0 || l.Mouth is not null || l.BoneMeshes.Count > 0 || state.BoltLocal.Count > 0 || state.BoneMeshIds is not null;

    /// <summary>
    /// The limb an animal holds (<see cref="CharacterInstance.Mouth"/>) as a loose mesh at its posed <c>mouth</c> point
    /// (<see cref="CharacterAsset.Mouth"/>), sized with the animal; nothing when its race has no such point (docs/game/character-stats.md "Mouth").
    /// </summary>
    void AddMouth(ref Live l, List<DebrisPiece> into)
    {
        if (l.Mouth is not { } held || l.PortraitOnly || l.Asset.Mouth is not { } mouth || l.State is not { Posed: >= 0 } state)
            return;
        if (mouth.AttachIndex >= state.Attach.Length || !Matrix4x4.Decompose(state.Attach[mouth.AttachIndex] * l.World, out var scale,
                out var rotation, out var position))
            return;
        into.Add(new DebrisPiece(held.Mesh, scale.X, rotation, position, 1, held.Look));
    }

    /// <summary>
    /// The code mods' bone meshes (<see cref="CharacterInstance.BoneMeshes"/>) as loose meshes, each with its origin at its posed bone moved and turned
    /// as it says (<see cref="BoneAnchor.Node(SkeletonRig, Matrix4x4[], in Matrix4x4, string, Vector3, Quaternion)"/>) and sized with the character;
    /// a mesh whose bone the skeleton lacks, or that does not load, is left out.
    /// </summary>
    void AddBoneMeshes(ref Live l, List<DebrisPiece> into, Func<string, Vector3?> centreOf)
    {
        var state = l.State;
        if (l.BoneMeshes is not { Count: > 0 } meshes)
        {
            state.BoneMeshIds = null;
            return;
        }
        if (l.PortraitOnly || state.Posed < 0 || state.Bones.Length != l.Asset.PaletteCount) return;

        float scale = l.World.ScaleLength();
        var ids = state.BoneMeshIds ??= [];
        if (ids.Count > meshes.Count) ids.Clear();
        foreach (var mesh in meshes)
        {
            if (BoneAnchor.Node(l.Asset.Rig, state.Bones, l.World, mesh.Bone, mesh.Offset, mesh.Rotation) is not var (origin, rotation)) continue;
            if (centreOf(mesh.Mesh) is not { } centre) continue;

            // A loose mesh is drawn centred on its bounds (DebrisRenderer): its middle goes where the posed origin puts it.
            if (!ids.TryGetValue(mesh.Key, out long id)) ids[mesh.Key] = id = DebrisPiece.NewId();
            var middle = origin + Vector3.Transform(centre * scale, rotation);
            into.Add(new DebrisPiece(mesh.Mesh, scale, rotation, middle, Id: id));
        }
    }

    /// <summary>
    /// The rotation that turns +z onto <paramref name="to"/> (unit length).
    /// </summary>
    static Quaternion TurnZ(Vector3 to)
    {
        var axis = Vector3.Cross(Vector3.UnitZ, to);
        float s = axis.Length();
        if (s < 1e-5f) return to.Z > 0 ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        return Quaternion.CreateFromAxisAngle(axis / s, MathF.Atan2(s, to.Z));
    }

    /// <summary>
    /// Adds the carried lights of this update's posed characters to <paramref name="into"/>, at their world positions (after <see cref="Update"/>).
    /// </summary>
    public void CollectLamps(List<Data.World.WorldLight> into)
    {
        foreach (int i in _withLamps.InOrder())
        {
            ref var l = ref _live[i];
            foreach (var lamp in l.Asset.Lamps)
            {
                if (lamp.AttachIndex < l.State.Attach.Length)
                    into.Add(lamp.Light with { Position = (l.State.Attach[lamp.AttachIndex] * l.World).Translation });
            }
        }
    }

    /// <summary>
    /// The frame's characters: the list from <see cref="Source"/>, assets built for new appearances (at most <see cref="LoadBudget"/>), every
    /// character within <see cref="DrawDistance"/> of <paramref name="eye"/> posed in parallel into the frame's bone palettes, the textures'
    /// bindless indices and the parts' materials written. Render thread; before the frame's first <see cref="Draw"/> or <see cref="DrawDepth"/>.
    /// </summary>
    public void Update(Vector3 eye)
    {
        if (SettleFirst && _viewKnown) SettleNow(eye);
        PollTimers();
        var watch = Stopwatch.StartNew();
        Draws.Clear();
        Source?.Invoke(Draws);
        StageClock.Part(StageClock.PartFill);

        GatherPortraitKeys();
        SyncHairFit();
        _content.TrimMeshes();
        _content.Textures.Pump(wait: LoadBudget == 0, max: Covered ? 64 : 8, budgetMs: Covered ? CoveredBudgetMs : 1.0);
        StageClock.Part(StageClock.PartTextures);

        _textureBias = Gpu.LodBias;
        _textureStandIn = Gpu.StandIn2D;
        _updateStamp++;
        _poseSeconds = PoseClock?.Invoke() ?? Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        _motionSeconds = MotionClock?.Invoke() ?? _poseSeconds;
        _soakSeconds = SoakNow;

        // 1. Assets and the characters in range.
        var (boneTotal, partTotal) = GatherLive(eye);
        GatherIcons(eye, ref _attachCount);
        if (_attach.Length < _attachCount) _attach = new Matrix4x4[Math.Max(_attachCount, _attach.Length * 2)];
        FlushMessages();
        StageClock.Part(StageClock.PartGather);
        double gatherMs = watch.Elapsed.TotalMilliseconds;

        // 2. The characters brought up to date and their bone palettes posed, in parallel straight into the frame's memory.
        PoseLive(eye, boneTotal, partTotal);
        if (_updateStamp % 120 == 0) EvictStates();
        _ikGround.Expire();
        PoseIcons();
        StageClock.Part(StageClock.PartPose);

        // 3. The materials of the parts in range, then any new or gliding GPU bulge deltas.
        WriteMaterials(eye);
        BakeBulges();
        StageClock.Part(StageClock.PartMaterials);

        LastUpdateMs = watch.Elapsed.TotalMilliseconds;
        _updateCount++;
        _updateCpu.Add(LastUpdateMs);
        _poseCpu.Add(LastPoseMs);
        _gatherCpu.Add(gatherMs);
    }

    /// <summary>
    /// Runs the GPU bulge delta bake for any live character whose look carries bulges (zero CPU loop and zero GPU work when no bulged asset exists).
    /// </summary>
    void BakeBulges()
    {
        if (!_content.AnyBulgedAssetBuilt && _content.Bulges.Entries == 0) return;
        if (_liveCount == 0 && _content.Bulges.Entries == 0) return;

        if (_bulgeAssets.Length < _liveCount) _bulgeAssets = new CharacterAsset[Math.Max(_liveCount, 64)];
        for (int i = 0; i < _liveCount; i++) _bulgeAssets[i] = _live[i].Asset;
        var assets = _bulgeAssets.AsSpan(0, _liveCount);
        _content.Bulges.BakeFrame(assets, _content.Morphs.Binding(Gpu.Frame), _updateStamp);
        assets.Clear();
    }

    /// <summary>
    /// The first update after <see cref="SettleFirst"/> and the view: every asset and texture waited for (stills).
    /// </summary>
    void SettleNow(Vector3 eye)
    {
        SettleFirst = false;
        var watch = Stopwatch.StartNew();
        Settle(eye);
        Console.WriteLine($"characters built and loaded: {Describe()} ({watch.ElapsedMilliseconds} ms)");
        FlushMessages();
    }

    /// <summary>
    /// The content's and the character textures' messages to the console (20 at most), then cleared. Decode workers add to the lists meanwhile,
    /// so each is drained under its own lock.
    /// </summary>
    void FlushMessages()
    {
        string[] content = WarningLines.Drain(Messages), textures = WarningLines.Drain(_content.Textures.Messages);
        if (content.Length + textures.Length == 0) return;
        foreach (var m in content.Concat(textures).Distinct().Take(20)) Console.WriteLine($"warning   {m}");
    }

    /// <summary>
    /// The live list: each drawn character within reach (or with a portrait) whose asset is built; those beyond reach near a kept point go to
    /// <see cref="_keptLooks"/>. The jobs look every entry of the draw list up (<see cref="Find"/>); then, in the list's order, new assets are built
    /// under the budget and the characters given their places (<see cref="Enlist"/>), which the pose jobs fill (<see cref="Enter"/>). Then the
    /// distant list's share (<see cref="UpdateDistant"/>). Returns the bone and part totals.
    /// </summary>
    (int Bones, int Parts) GatherLive(Vector3 eye)
    {
        _attachCount = _characterCount = _onScreen = 0;
        _anchored.Clear();
        _keptLooks.Clear();
        _fullRates.Clear();
        (_tinyBefore, _tinyNow) = (_tinyNow, _tinyBefore);
        _tinyNow.Clear();

        int count = Draws.Items.Count;
        if (_found.Length < count)
        {
            _found = new Found[Math.Max(count, _found.Length * 2)];
            _entries = new Entry[_found.Length];
        }

        float reach = EyeLift.Of(eye, GroundUnderEye) > 0 ? Math.Min(DrawDistance, LiftedReach) : DrawDistance;
        OnJobs(ChunksOf(count), count, c => FindChunk(c, count, eye, reach));

        int built = 0, bones = 0, parts = 0, inWorld = 0;
        double buildMs = 0;
        // The list's own storage, each instance by reference: copied out one by one (a wide struct of references) they were 2 % of the render thread
        // in a town. Nothing below adds to the list.
        var items = CollectionsMarshal.AsSpan(Draws.Items);
        for (int i = 0; i < items.Length; i++)
        {
            ref var f = ref _found[i];
            if (f.Tiny) _tinyNow.Add(items[i].Key);
            if (f.Tiny || !f.Ready && !Prepare(in items[i], ref f, eye, reach, ref built, ref buildMs)) continue;

            if (f.Far && !f.Portrait)
            {
                if (Kept.Count > 0 && !items[i].Hidden && NearKept(f.Centre) is var kept && kept <= KeptReach) _keptLooks.Add((f.Asset!, kept));
                continue;
            }

            if (!f.Far) inWorld++;
            Enlist(i, in items[i], ref f, ref bones, ref parts);
        }

        _liveCount = _characterCount;
        if (_live.Length < _liveCount) _live = new Live[Math.Max(_liveCount, _live.Length * 2)];
        ThinPoses(inWorld);

        (_buildEye, _buildReach) = (eye, reach);
        UpdateDistant(eye, reach, ref built, ref buildMs);
        return (bones, parts);
    }

    /// <summary>
    /// What is known of an entry of the draw list before the live list is laid out.
    /// </summary>
    struct Found
    {
        /// <summary>
        /// The asset of its look: null when none is built.
        /// </summary>
        public CharacterAsset? Asset;
        /// <summary>
        /// What is kept of the character: null when it was not seen before.
        /// </summary>
        public CharState? State;
        /// <summary>
        /// Its bounding sphere's centre in the world.
        /// </summary>
        public Vector3 Centre;
        /// <summary>
        /// Its bounding sphere's radius in the world, the size it is drawn at, and how tall it is on screen (<see cref="Live.Pixels"/>).
        /// </summary>
        public float Radius, Scale, Pixels;
        /// <summary>
        /// Its look was built before, or failed to; it is too small to show (<see cref="IsTiny"/>); nothing is left to do for its asset
        /// (<see cref="Prepare"/>).
        /// </summary>
        public bool Known, Tiny, Ready;
        /// <summary>
        /// It is beyond the draw distance or hidden, has a portrait, and cannot show (<see cref="Live.OffScreen"/>).
        /// </summary>
        public bool Far, Portrait, OffScreen;
    }

    /// <summary>
    /// A live character's place: its index in the draw list, where its bones, parts and attach matrices start, and whether a code mod wants it posed.
    /// </summary>
    readonly record struct Entry(int Item, int BoneBase, int PartBase, int AttachBase, bool Forced);

    /// <summary>
    /// How many chunks of <see cref="ChunkCharacters"/> hold <paramref name="count"/> characters.
    /// </summary>
    static int ChunksOf(int count) => (count + ChunkCharacters - 1) / ChunkCharacters;

    /// <summary>
    /// Looks up chunk <paramref name="c"/> of the draw list's <paramref name="count"/> entries (any thread).
    /// </summary>
    void FindChunk(int c, int count, Vector3 eye, float reach)
    {
        var items = CollectionsMarshal.AsSpan(Draws.Items);
        int to = Math.Min(count, (c + 1) * ChunkCharacters);
        for (int i = c * ChunkCharacters; i < to; i++) Find(in items[i], ref _found[i], eye, reach);
    }

    /// <summary>
    /// Looks an entry of the draw list up: its asset, whether it is too small to show (Meitou's choice, docs/character-renderer.md "Tiny characters":
    /// no build, pose or draw; the simulation and the host's lists still hold it), and once its asset is ready its measures. Any thread: changes
    /// <paramref name="f"/> alone.
    /// </summary>
    void Find(in CharacterInstance inst, ref Found f, Vector3 eye, float reach)
    {
        f = default;
        f.Known = _assets.TryGetValue(inst.Appearance, out f.Asset);
        f.Tiny = IsTiny(in inst, eye, f.Asset);
        if (f.Tiny || f.Asset is not { } asset) return;

        f.Ready = inst.FreezeFrom is null && inst.BlendFrom is null && !asset.Blending && !asset.HairPending
            && (inst.Build is not { } build || HasBuild(asset, build));
        if (f.Ready) Measure(in inst, asset, ref f, eye, reach);
    }

    /// <summary>
    /// What <see cref="Find"/> could not do for an entry on the jobs: its asset built, its held bones taken, its body build and glide applied. False
    /// when it is not drawn. Render thread.
    /// </summary>
    bool Prepare(in CharacterInstance inst, ref Found f, Vector3 eye, float reach, ref int built, ref double buildMs)
    {
        // Another entry may have built the same look since.
        if (!f.Known && !_assets.TryGetValue(inst.Appearance, out f.Asset))
            f.Asset = BuildAsset(in inst, eye, reach * inst.DrawDistanceScale, ref built, ref buildMs);
        if (f.Asset is { HairPending: true } unfitted) f.Asset = WithFittedHair(in inst, unfitted, eye, reach, ref built, ref buildMs);
        if (f.Asset is not { } asset || inst.FreezeFrom is { } freezeFrom && !Freeze(inst.Key, freezeFrom, asset)) return false;

        if (inst.Build is { } build) ApplyBuild(asset, build);
        if (inst.BlendFrom is { } blendFrom && inst.Blend < 1 && _assets.TryGetValue(blendFrom, out var fromAsset) && fromAsset is not null)
            ApplyBlend(asset, fromAsset, inst.Blend);
        else RestoreBlend(asset);

        Measure(in inst, asset, ref f, eye, reach);
        return true;
    }

    /// <summary>
    /// The character's bounding sphere and size on screen, whether it is within reach and whether it can show, and what is kept of it. Any thread:
    /// changes <paramref name="f"/> alone.
    /// </summary>
    void Measure(in CharacterInstance inst, CharacterAsset asset, ref Found f, Vector3 eye, float reach)
    {
        f.Scale = inst.Scale > 0 ? inst.Scale : 1;
        f.Centre = inst.Position + new Vector3(0, asset.Height * 0.5f * f.Scale, 0);
        f.Radius = asset.Radius * f.Scale;
        if (inst.Bones is { } bones) AroundRagdoll(in inst, asset, bones, ref f);

        // FUN_1405c9f60: the position's distance, skipped for a gigantic race.
        float distance = Vector3.Distance(eye, f.Centre);
        f.Far = inst.Hidden || distance - f.Radius > reach * inst.DrawDistanceScale
            || inst.DrawDistanceScale <= 1 && Vector3.DistanceSquared(eye, inst.Position) > reach * reach;
        f.Portrait = _portraitKeys.Contains(inst.Key);
        if (f.Far && !f.Portrait) return;

        f.Pixels = 2 * asset.Radius * f.Scale * _viewPixelsPerRadian / MathF.Max(1, distance);
        f.State = _states.GetValueOrDefault(inst.Key);
        f.OffScreen = f.State is not { Frozen: true } && !f.Portrait && !Shown(f.Centre, f.Radius);
    }

    /// <summary>
    /// Moves the sphere of a whole ragdoll to where its body lies. On a client that can be far from the character's place, which is the server's
    /// (docs/replication.md "Ragdolls on a replica"): the click test missed a corpse lying beside the sphere (#3657). The sphere is about the root
    /// bone then, so it grows by how far that bone is from its middle. Limbs that hang by themselves leave the root to the animation, and it stays.
    /// </summary>
    static void AroundRagdoll(in CharacterInstance inst, CharacterAsset asset, BonePose bones, ref Found f)
    {
        if (asset.Rig.Handle("Bip01") is not int root || root >= bones.Set.Length || !bones.Set[root]) return;

        var body = Vector3.Transform(bones.Position[root], WorldOf(in inst, asset, f.Scale));
        f.Centre = Vector3.Lerp(f.Centre, body, Math.Clamp(bones.Weight, 0, 1));
        f.Radius += MathF.Abs(asset.Rig.BindPosition[root].Y - asset.Height * 0.5f) * f.Scale;
    }

    /// <summary>
    /// Gives the draw list's entry <paramref name="item"/> the next place in the live list (<see cref="_entries"/>), its bones and parts starting at
    /// <paramref name="bones"/> and <paramref name="parts"/>, which move on past them. Render thread.
    /// </summary>
    void Enlist(int item, in CharacterInstance inst, ref Found f, ref int bones, ref int parts)
    {
        var asset = f.Asset!;
        if (f.State is null && !_states.TryGetValue(inst.Key, out f.State)) _states[inst.Key] = f.State = new CharState();

        bool forced = PoseModifiers is { Any: true } mods && !f.State.Frozen && mods.NeedsRepose(inst.Key, inst.Character);
        _entries[_characterCount] = new Entry(item, bones, parts, _attachCount, forced);
        bones += asset.PaletteCount;
        parts += asset.Parts.Count;
        _attachCount += asset.AttachCount;

        if (!f.OffScreen)
        {
            _onScreen++;
            if (PoseInterval(f.Pixels) == 1) _fullRates.Add(f.Pixels);
        }

        if (inst.World is null && inst.Anchor is not null)
        {
            _anchored.Add(_characterCount);
            f.State.AnchorDue = _updateStamp;
        }

        _characterCount++;
    }

    /// <summary>
    /// Whether this update thins the poses out (from <see cref="ThinFromCharacters"/> characters <paramref name="inWorld"/> on), and how large the
    /// <see cref="FullRateBudget"/>th largest on screen is: those smaller take the second rate at most.
    /// </summary>
    void ThinPoses(int inWorld)
    {
        _thinned = inWorld >= ThinFromCharacters;
        _fullRatePixels = 0;
        if (_fullRates.Count <= FullRateBudget) return;

        _fullRates.Sort();
        _fullRatePixels = FullRateBudget > 0 ? _fullRates[^FullRateBudget] : float.PositiveInfinity;
    }

    /// <summary>
    /// The character's missing asset, built now when it is wanted (at most <see cref="LoadBudget"/> a frame, within the build budget); null when
    /// it is not built (deferred, not wanted, over budget, or a failed build).
    /// </summary>
    CharacterAsset? BuildAsset(in CharacterInstance inst, Vector3 eye, float reach, ref int built, ref double buildMs)
    {
        if (!BuildsLook(inst, eye, reach)) return null;

        // Interactive: the files are read and the meshes prepared on a worker first (CharacterContent.Fetched), then a few a frame are uploaded.
        bool overBudget = !Covered && built >= LoadBudget || buildMs >= (Covered ? CoveredBudgetMs : BuildBudgetMs);
        if (LoadBudget > 0 && (!_content.Fetched(inst.Appearance) || overBudget)) return null;

        long buildStart = Stopwatch.GetTimestamp();
        var asset = _content.Build(inst.Appearance, waitForHair: LoadBudget == 0);
        buildMs += Stopwatch.GetElapsedTime(buildStart).TotalMilliseconds;
        _assets[inst.Appearance] = asset;
        if (asset is null)
        {
            Console.WriteLine($"characters a look failed to build and its characters are not drawn: {string.Join("; ", Messages.TakeLast(3))}");
            Messages.Clear();
        }

        if (asset is not null && inst.Appearance?.BodyMesh is { Length: > 0 } body)
            _bodyHeights[body] = Math.Max(_bodyHeights.GetValueOrDefault(body), asset.Height);
        built++;
        return asset;
    }

    /// <summary>
    /// The asset to draw for a look whose hair is still to be fitted under its hat: <paramref name="asset"/> until the fitting an entry that would be
    /// built (<see cref="BuildsLook"/>) starts is done, then the look built again with it, within the build budget (at once without one: a still waits
    /// for everything). Hair that could not be fitted stays as it is.
    /// </summary>
    CharacterAsset? WithFittedHair(in CharacterInstance inst, CharacterAsset asset, Vector3 eye, float reach, ref int built, ref double buildMs)
    {
        // Another entry may have built the same look again since.
        if (_assets.TryGetValue(inst.Appearance, out var current) && current is { HairPending: false }) return current;
        if (!BuildsLook(inst, eye, reach * inst.DrawDistanceScale)) return asset;

        bool still = LoadBudget == 0;
        if (!still && !_content.HairFitDone(asset)) return asset;
        if (!still && (!Covered && built >= LoadBudget || buildMs >= (Covered ? CoveredBudgetMs : BuildBudgetMs))) return asset;

        long buildStart = Stopwatch.GetTimestamp();
        var fitted = _content.Build(inst.Appearance, waitForHair: still) ?? asset;
        buildMs += Stopwatch.GetElapsedTime(buildStart).TotalMilliseconds;
        built++;

        // Still pending after a fitting that worked: the caches let it go before this frame, so it is fitted again.
        if (ReferenceEquals(fitted, asset) || !still && asset.HairTask is { Result: false }) fitted.HairPending = false;
        _assets[inst.Appearance] = fitted;
        return fitted;
    }

    /// <summary>
    /// Projected height, in render pixels, under which a character is not built, posed or drawn; it comes back above <see cref="TinyOff"/>
    /// (hysteresis, so one at the edge does not flicker).
    /// </summary>
    const float TinyOn = 1.5f, TinyOff = 2.0f;
    /// <summary>
    /// The tallest asset built per body mesh, so a look not built yet can be judged before its build.
    /// </summary>
    readonly Dictionary<string, float> _bodyHeights = [];
    /// <summary>
    /// The characters left out as tiny in the last update and in this one (swapped each update), for the hysteresis of <see cref="IsTiny"/>.
    /// </summary>
    HashSet<long> _tinyBefore = [], _tinyNow = [];

    /// <summary>
    /// Whether the character's projected height is under <see cref="TinyOn"/> render pixels (<see cref="TinyOff"/> once it was): a speck the original
    /// draws and Meitou does not. Never the player's, a portrait's, a hidden or an editor character, not one near a kept point (its look is built
    /// ahead), and none under a game's loading screen (it waits for their looks, <see cref="LoadingFocus"/>). Without a built asset the body mesh's
    /// known height is used.
    /// </summary>
    bool IsTiny(in CharacterInstance inst, Vector3 eye, CharacterAsset? asset)
    {
        if (!_viewKnown || LoadingFocus is not null || inst.FullRateAnimation || inst.Hidden || _portraitKeys.Contains(inst.Key))
            return false;
        float height = asset?.Height ?? (inst.Appearance.BodyMesh is { Length: > 0 } body && _bodyHeights.TryGetValue(body, out var h) ? h : 0);
        if (height <= 0) return false;
        float scale = inst.Scale > 0 ? inst.Scale : 1;
        float distance = MathF.Max(1, Vector3.Distance(eye, inst.Position));
        float pixels = height * scale * _viewPixelsPerRadian / distance;
        if (pixels >= (_tinyBefore.Contains(inst.Key) ? TinyOff : TinyOn)) return false;
        return asset is not null || Ahead is null && Kept.Count == 0;
    }

    /// <summary>
    /// Fills live character <paramref name="n"/> from the draw list and what the gather found of it, brings what is kept of it up to date and decides
    /// whether it is posed. Any thread, one at a time for a character: changes its own entries alone.
    /// </summary>
    ref Live Enter(int n)
    {
        ref readonly var entry = ref _entries[n];
        ref readonly var inst = ref CollectionsMarshal.AsSpan(Draws.Items)[entry.Item];
        ref readonly var f = ref _found[entry.Item];
        ref var l = ref _live[n];
        var asset = f.Asset!;

        l.Asset = asset;
        (l.Key, l.PortraitOnly) = (inst.Key, f.Far);
        l.World = WorldOf(in inst, asset, f.Scale);
        (l.Anchor, l.Scale) = (inst.World is null ? inst.Anchor : null, f.Scale);
        (l.WeaponDrawn, l.RangedDrawn, l.BackDrawn, l.Shots, l.Bolts) = (inst.WeaponDrawn, inst.RangedDrawn, inst.BackDrawn, inst.Shots, inst.Bolts);
        (l.WeaponsHidden, l.HeadPitch, l.UnitMovement, l.IsPlayer) = (inst.WeaponsHidden, inst.HeadPitch, inst.UnitMovement, inst.IsPlayer);
        l.Lowering = Lowering(in inst, asset);
        l.Swim = inst.Swim;
        l.Ik = inst.World is not null || inst.Anchor is not null ? CharacterIkMode.None : inst.Ik;
        (l.Mouth, l.BoneMeshes) = (inst.Mouth, inst.BoneMeshes);
        (l.Centre, l.Radius, l.Pixels) = (f.Centre, f.Radius, f.Pixels);
        (l.BoneBase, l.PartBase, l.AttachBase) = (entry.BoneBase, entry.PartBase, entry.AttachBase);
        (l.Bones, l.Character) = (inst.Bones, inst.Character);
        l.Blood = l.WornBlood = inst.Blood;
        (l.HiddenRegions, l.ShownRegions) = (inst.HiddenRegions, inst.ShownRegions);
        (l.GearColour, l.GearAmounts) = (0, 0);
        (l.Poses, l.Placed, l.Dressed) = (inst.Poses, false, false);

        Track(ref l, n, in inst, in f);
        l.Repose = Reposes(in l, entry.Forced);
        return ref l;
    }

    /// <summary>
    /// The character's world matrix: lowered by its ground offset (CharacterAsset.GroundOffset, the original's body height for its shape); an
    /// animal scaled by its size (its node's scale). A carried body's whole rotation lowers it in its own frame (CharacterRigs.Placement, as the
    /// simulation poses its ragdoll).
    /// </summary>
    static Matrix4x4 WorldOf(in CharacterInstance inst, CharacterAsset asset, float scale)
    {
        if (inst.World is { } world) return world;
        if (inst.Rotation is { } rotation) return Turned(inst.Position, rotation, scale, Lowering(inst, asset));

        var placed = Matrix4x4.CreateRotationY(inst.Yaw) * Matrix4x4.CreateTranslation(inst.Position - new Vector3(0, Lowering(inst, asset), 0));
        return scale != 1 ? Matrix4x4.CreateScale(scale) * placed : placed;
    }

    /// <summary>
    /// How far the character is drawn below its position: the ground offset, but in a bed (<see cref="CharacterInstance.UnitMovement"/>) only
    /// less the feet's lift, as the original lays the root bone at the node whatever the body shape (a short-legged paladin's 1.23 put its back
    /// through the mattress, docs/game/locks.md "Heights").
    /// </summary>
    static float Lowering(in CharacterInstance inst, CharacterAsset asset) => inst.UnitMovement ? -asset.FeetLift : asset.GroundOffset;

    /// <summary>
    /// The world matrix of a node at <paramref name="position"/> turned by its whole <paramref name="rotation"/>: lowered by
    /// <paramref name="lowering"/> in its own frame, then turned and moved.
    /// </summary>
    static Matrix4x4 Turned(Vector3 position, Quaternion rotation, float scale, float lowering)
    {
        var placed = Matrix4x4.CreateTranslation(0, -lowering, 0) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);
        return scale != 1 ? Matrix4x4.CreateScale(scale) * placed : placed;
    }

    /// <summary>
    /// The character's kept state brought up to date, and whether it must be posed this frame and whether it can show.
    /// </summary>
    void Track(ref Live l, int n, in CharacterInstance inst, in Found f)
    {
        var (asset, state, far) = (f.Asset!, f.State!, f.Far);
        (state.Seen, state.Live) = (_updateStamp, n);
        l.State = state;
        var upright = inst.Position + new Vector3(0, asset.Height * 0.5f * f.Scale, 0);   // a room's volume may begin above a lying body
        var room = !far ? InteriorObjects?.InteriorAt(upright, ref state.Interior) : null;
        bool interior = room is not null && CoveredIn(room, upright, state);
        (l.Interior, l.InCutRoom) = (interior, room is not null && InteriorObjects!.CutsItsGround(room));
        l.ClosedInterior = interior && InteriorObjects is { AllFloors: false } io && !io.InteriorView.ContainsKey(room!.PlacementId);

        bool newAsset = !ReferenceEquals(state.Asset, asset);
        if (newAsset) state.Traced = false;

        if (l.Swim is { } swim && state.HasSwimHeadY && !newAsset)
            ShiftWorldY(ref l, SwimNodeY(in swim, state.SwimHeadY));
        else if (l.Swim is null || newAsset)
            state.HasSwimHeadY = false;

        (state.Asset, state.WeaponDrawn, state.RangedDrawn, state.BackDrawn) = (asset, inst.WeaponDrawn, inst.RangedDrawn, inst.BackDrawn);
        (state.InWorld, state.Centre, state.Radius, state.WeaponsHidden) = (!far, l.Centre, l.Radius, inst.WeaponsHidden);
        state.PreviousWorld = state.HasWorld ? state.World : l.World;
        (state.World, state.HasWorld) = (l.World, true);
        if (far)
        {
            l.Soak = 0;
            l.Glow = null;
            l.Surface = null;
        }
        else
        {
            Soaked(ref l, state);
            GlowOf(ref l);
            l.Surface = SurfaceValues.Count > 0 ? SurfaceValues.GetValueOrDefault(l.Key) : null;
        }

        // A moving ragdoll is posed every frame: its bones move by physics, not by a clip the thinning could thin out (a frozen one hands over the
        // same bones). A new asset (other gear, another rig) is posed at once: its parts' attach matrices and its arrays' sizes come from it. The
        // rest are thinned by their size on screen (Reposes).
        l.Frozen = state.Frozen;
        bool newRagdollPose = inst.Bones is not null && !ReferenceEquals(inst.Bones, state.PosedRagdoll);
        l.MustPose = !l.Frozen && (inst.FullRateAnimation || newRagdollPose || state.Posed < 0 || newAsset);

        // Off screen: no pose but the first one of an asset (its palette's size); back on screen: posed now, without motion from the held palette.
        l.OffScreen = f.OffScreen;
        l.Snap = !l.OffScreen && state.OffScreen;
        if (l.OffScreen) l.MustPose = state.Posed < 0 || newAsset;
        else if (l.Snap) l.MustPose = !l.Frozen;
        state.OffScreen = l.OffScreen;
    }

    /// <summary>
    /// Whether <paramref name="at"/> sits under <paramref name="room"/>'s roof cover (as <see cref="WorldObjectRenderer"/> lights indoor objects and
    /// <see cref="Host.WorldSync.InteriorView"/> hides closed interiors): false on walkable roofs and uncovered exterior stairs inside the hull, so
    /// characters there take outdoor GI and rain. Cached on <paramref name="state"/> while the character moves within 1 unit inside the same room.
    /// </summary>
    static bool CoveredIn(InteriorVolume room, Vector3 at, CharState state)
    {
        if (!room.KnowsCover) return true;
        if (ReferenceEquals(state.CoverRoom, room) && Vector3.DistanceSquared(at, state.CoverAt) <= 1f) return state.Covered;

        bool covered = room.CoveredWhenReady(at);
        (state.CoverRoom, state.CoverAt, state.Covered) = (room.CoverReady ? room : null, at, covered);
        return covered;
    }

    /// <summary>
    /// The character's fixed posture layers (enabled at body creation in the original, so first in Ogre's enabled state list), then the animation
    /// layers it plays this frame. Any thread; the span holds until the thread's next call.
    /// </summary>
    ReadOnlySpan<ActiveLayer> LayersOf(in Live l)
    {
        var layers = s_layers ??= [];
        layers.Clear();
        foreach (var (def, time) in l.Asset.Fixed) layers.Add(new ActiveLayer(def, time, 1));
        if (l.Poses is not { } poses) return CollectionsMarshal.AsSpan(layers);

        for (int p = 0; p < poses.Count; p++)
        {
            var pose = poses[p];
            if (LayerOf(l.State, l.Asset, p, in pose) is { } def)
                layers.Add(new ActiveLayer(def, pose.Time, pose.Weight) { Loops = pose.Loops });
        }

        return CollectionsMarshal.AsSpan(layers);
    }

    /// <summary>
    /// The layer of entry <paramref name="p"/> of the character's poses: the one kept from its last pose while it names the same clip, else looked up
    /// on the rig (null: the skeleton has no such animation).
    /// </summary>
    LayerDef? LayerOf(CharState state, CharacterAsset asset, int p, in CharacterPose pose)
    {
        if (!ReferenceEquals(state.LayersRig, asset.Rig)) (state.LayersRig, state.Layers) = (asset.Rig, []);
        if (p >= state.Layers.Length) Array.Resize(ref state.Layers, Math.Max(p + 1, 4));

        ref var kept = ref state.Layers[p];
        if (!ReferenceEquals(kept.Animation, pose.Animation) || !ReferenceEquals(kept.RecordId, pose.RecordId))
            kept = (pose.Animation, pose.RecordId, asset.Rig.Layer(_content.Database, pose.Animation, pose.RecordId, asset.Animal));
        return kept.Def;
    }

    /// <summary>
    /// Whether the character is posed this frame, its last palette held otherwise: every one that can show while fewer than
    /// <see cref="ThinFromCharacters"/> are in the world, else one that must be (<see cref="Live.MustPose"/>, <paramref name="forced"/>: a code mod
    /// wants it) or is due by its size on screen (<see cref="ThinPoses"/>).
    /// </summary>
    bool Reposes(in Live l, bool forced)
    {
        bool must = l.MustPose || forced;
        if (!_thinned) return !l.Frozen && (!l.OffScreen || must);
        if (l.OffScreen) return must;

        int interval = PoseInterval(l.Pixels);
        if (interval == 1 && l.Pixels < _fullRatePixels) interval = 2;

        // In time, not frames (a slow frame rate must not thin the poses out further): a new pose each time the character's own clock enters a
        // new period.
        double phase = unchecked((ulong)l.Key * 0x9E3779B97F4A7C15UL) / 18446744073709551616.0;
        long bucket = interval == 1 ? _updateStamp : (long)Math.Floor(_poseSeconds * PoseRateHz / interval + phase);
        bool due = bucket != l.State.PoseBucket;
        l.State.PoseBucket = bucket;
        return !l.Frozen && (must || due);
    }

    /// <summary>
    /// The live characters filled in and brought up to date (<see cref="Enter"/>) and the frame's bone palettes (and, with motion, last frame's):
    /// each character posed or its held palette copied in parallel, then its parts placed.
    /// </summary>
    void PoseLive(Vector3 eye, int boneTotal, int partTotal)
    {
        var watch = Stopwatch.StartNew();

        // Not cleared: every live character's range is written below (an icon has none), so zeroing megabytes first was wasted.
        _bones = Gpu.Frame.AllocateConstants((ulong)Math.Max(boneTotal, 1) * 64, 256);
        nint bonePointer = (nint)_bones.Pointer;
        _previousBones = Motion ? Gpu.Frame.AllocateConstants((ulong)Math.Max(boneTotal, 1) * 64, 256) : _bones;
        nint previousPointer = (nint)_previousBones.Pointer;
        bool motion = Motion;
        if (_partFrames.Length < partTotal) _partFrames = new PartFrame[Math.Max(partTotal, _partFrames.Length * 2)];
        (_partStamp, _partOrigin, _partMotion) = (_updateStamp, eye, motion);
        _partsChanged.Begin(_characterCount);
        _withMeshes.Begin(_characterCount);
        _withLamps.Begin(_characterCount);

        _posed = 0;
        OnJobs(ChunksOf(_characterCount), _characterCount + _onScreen * ReposeWork, c => PoseChunk(c, bonePointer, previousPointer, motion));
        BloodyGear();
        PlaceAnchored();
        _paletteFrame = Gpu.Frame.Number;
        LastPoseMs = watch.Elapsed.TotalMilliseconds;
    }

    /// <summary>
    /// Chunk <paramref name="c"/>'s characters (<see cref="ChunkCharacters"/> each), one after another (any thread).
    /// </summary>
    void PoseChunk(int c, nint bonePointer, nint previousPointer, bool motion)
    {
        int to = Math.Min(_characterCount, (c + 1) * ChunkCharacters), posed = 0;
        for (int n = c * ChunkCharacters; n < to; n++)
        {
            ref var l = ref Enter(n);
            PoseOne(ref l, bonePointer, previousPointer, motion);
            Mark(n, in l);
            if (l.Repose) posed++;
        }

        Interlocked.Add(ref _posed, posed);
    }

    /// <summary>
    /// Notes live character <paramref name="n"/> for the steps on the render thread that need only a few of a crowd. Any thread.
    /// </summary>
    void Mark(int n, in Live l)
    {
        var state = l.State;
        if (NeedsParts(in l, _materialWalk)) _partsChanged.Add(n);
        if (HasMeshes(in l, state)) _withMeshes.Add(n);
        if (l.Asset.Lamps.Count > 0 && !l.PortraitOnly) _withLamps.Add(n);
    }

    /// <summary>
    /// One character's palette: posed again when it reposes (its attach points and lamps too), then copied into the frame's palettes.
    /// </summary>
    void PoseOne(ref Live l, nint bonePointer, nint previousPointer, bool motion)
    {
        var asset = l.Asset;
        var state = l.State;
        if (l.Repose) Repose(ref l, state);

        state.Bones.CopyTo(new Span<Matrix4x4>((byte*)bonePointer + (long)l.BoneBase * 64, asset.PaletteCount));
        state.Attach.CopyTo(_attach, l.AttachBase);
        if (motion)
        {
            // Last frame's palette: what was posed before this repose, or the current one when this frame did not repose (no bone motion).
            (l.Repose ? state.Previous : state.Bones).CopyTo(
                new Span<Matrix4x4>((byte*)previousPointer + (long)l.BoneBase * 64, asset.PaletteCount));
            if (!l.Repose) state.Attach.CopyTo(state.PreviousAttach, 0);
        }

        TakeContactsNear(in l, state);

        // One out of view is placed when a view asks for it after all (a far shadow cascade): most of a crowd behind the camera never is.
        if (!l.PortraitOnly && !l.OffScreen && l.Anchor is null) Place(ref l);
    }

    /// <summary>
    /// The live characters anchored to another's bone this update (<see cref="Live.Anchor"/>), by index.
    /// </summary>
    readonly List<int> _anchored = [];

    /// <summary>
    /// How deep a chain of anchors is followed in order (a body carried by a rider on a mount is 2); a deeper or circular one is placed on its
    /// carrier as that one stands then.
    /// </summary>
    const int AnchorDepth = 4;

    /// <summary>
    /// Places the anchored characters on their carriers' bones as just posed (a carrier whose pose was held this frame: on its held palette, as it
    /// is drawn), then their parts. A carrier that is anchored itself is placed first. One whose carrier is not drawn in the world this update, or
    /// lacks the bone, stays where the draw list put it.
    /// </summary>
    void PlaceAnchored()
    {
        for (int pass = 0; pass < AnchorDepth; pass++)
        {
            foreach (int i in _anchored)
            {
                ref var l = ref _live[i];
                if (l.State.AnchorDue != _updateStamp) continue;

                _states.TryGetValue(l.Anchor!.Value.Carrier, out var carrier);
                if (carrier?.AnchorDue == _updateStamp && pass < AnchorDepth - 1) continue;

                if (carrier is not null && NodeOn(carrier, l.Anchor.Value) is var (position, rotation)) MoveTo(ref l, position, rotation);
                l.State.AnchorDue = -1;
                if (!l.PortraitOnly) Place(ref l);
            }
        }
    }

    /// <summary>
    /// The node <paramref name="anchor"/> gives on <paramref name="carrier"/> as it is drawn in the world this update; null when it is not, or
    /// has no such bone.
    /// </summary>
    (Vector3 Position, Quaternion Rotation)? NodeOn(CharState carrier, in CharacterAnchor anchor)
    {
        if (carrier.Seen != _updateStamp || !carrier.InWorld || carrier.Posed < 0 || carrier.Asset is not { IsIcon: false } asset) return null;

        // The palette holds the rig's bones first (then their swung copies for a carrier with swaying gear, CharacterAsset.SwayPalette).
        if (carrier.Bones.Length != asset.PaletteCount) return null;

        return BoneAnchor.Node(asset.Rig, carrier.Bones, in carrier.World, in anchor);
    }

    /// <summary>
    /// Moves an anchored character's node to <paramref name="position"/> / <paramref name="rotation"/>: its world matrix and bounding sphere, and
    /// what is kept of them. The first update on the anchor has no motion from where the draw list had put it.
    /// </summary>
    void MoveTo(ref Live l, Vector3 position, Quaternion rotation)
    {
        var state = l.State;
        l.World = Turned(position, rotation, l.Scale, l.Asset.GroundOffset);
        l.Centre = position + new Vector3(0, l.Asset.Height * 0.5f * l.Scale, 0);

        (state.World, state.Centre) = (l.World, l.Centre);
        if (state.Anchored != _updateStamp - 1) state.PreviousWorld = l.World;
        state.Anchored = _updateStamp;
    }

    /// <summary>
    /// Poses the character's bones, attach points and lamps; the last pose becomes the previous one, or the new one does on a first pose or a snap.
    /// </summary>
    void Repose(ref Live l, CharState state)
    {
        var asset = l.Asset;
        var rig = asset.Rig;
        if (state.Bones.Length != asset.PaletteCount || state.Attach.Length != asset.AttachCount)
        {
            state.Bones = new Matrix4x4[asset.PaletteCount];
            state.Previous = new Matrix4x4[asset.PaletteCount];
            state.RigBones = rig.BoneCount;
            state.Attach = new Matrix4x4[asset.AttachCount];
            state.PreviousAttach = new Matrix4x4[asset.AttachCount];
            state.Posed = -1;
        }
        (state.Bones, state.Previous) = (state.Previous, state.Bones);
        state.Attach.CopyTo(state.PreviousAttach, 0);

        // The code mods' pose modifiers (docs/modding.md "Pose modifiers"): a replacement pose before the skinning, the palette after the sway.
        bool snap = state.Posed < 0 || l.Snap;
        var poseMods = PoseModifiers is { Any: true } mods ? mods : null;
        var poseContext = poseMods is null ? default : PoseContextOf(in l, rig, snap);
        var bones = poseMods is null ? l.Bones : poseMods.ResolveBonePose(in poseContext, l.Bones);

        var scratch = rig.Rent();
        scratch.PoseDerived(asset.Shape, LayersOf(in l), bones, (l.HeadPitch * 0.4f, l.HeadPitch * 0.6f),
            l.UnitMovement);
        poseMods?.AdjustPose(in poseContext, new PosedSkeleton(rig, scratch));
        ApplySwimHeight(ref l, state, scratch);
        if (!l.PortraitOnly)
        {
            CharacterIk.Solve(scratch, rig, asset.Shape, asset, in l.World, l.Scale, l.Lowering, asset.Height, l.Pixels, l.Ik, bones, snap,
                _motionSeconds, _ikGround, state.Ik, l.InCutRoom);
        }
        scratch.WriteSkin(state.Bones);
        foreach (var part in asset.Parts)
            if (part.AttachIndex >= 0) state.Attach[part.AttachIndex] = scratch.TagTransform(part.Bone, part.Offset);
        foreach (var lamp in asset.Lamps) state.Attach[lamp.AttachIndex] = lamp.Offset * scratch.BoneTransform(lamp.Bone);
        if (asset.Mouth is { } mouth) state.Attach[mouth.AttachIndex] = scratch.TagTransform(mouth.Bone, mouth.Offset);
        Sway(in l, state, scratch);
        rig.Return(scratch);

        poseMods?.ModifyPalette(in poseContext, state.Bones.AsSpan(0, asset.PaletteCount));

        if (BigHeadMode.Enabled)
        {
            BigHeadMode.Apply(asset, state.Bones, state.Attach, in l.World, _motionSeconds, snap, bones is not null, ref state.Bobble);
        }
        else
        {
            state.Bobble.Valid = false;
        }

        FinishPose(state, bones, snap);
    }

    /// <summary>
    /// Keeps the ray tracer's pose stamp when the final palette matches bit for bit. Both backends check part placement and morphs separately.
    /// </summary>
    void FinishPose(CharState state, BonePose? bones, bool snap)
    {
        if (snap || !state.Traced || !MemoryMarshal.AsBytes(state.Bones.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(state.Previous.AsSpan())))
            state.Posed = _updateStamp;

        state.Traced = false;
        state.PosedRagdoll = bones;

        if (!snap) return;

        state.Bones.CopyTo(state.Previous, 0);
        state.Attach.CopyTo(state.PreviousAttach, 0);
    }

    /// <summary>
    /// Places a swimming human's body node so <c>Bip01 Head</c> sits at the water surface (never below the seabed), matching the original's
    /// <c>AnimationClassHuman</c> slot <c>0x38</c> (<c>FUN_1405b5590</c>, docs/game/pathfinding.md "Water states").
    /// </summary>
    static void ApplySwimHeight(ref Live l, CharState state, PoseScratch scratch)
    {
        if (l.Swim is not { } swim || l.Asset.HeadBone < 0 || l.PortraitOnly) return;

        float headY = scratch.BoneTransform(l.Asset.HeadBone).Translation.Y * l.Scale;
        (state.SwimHeadY, state.HasSwimHeadY) = (headY, true);
        ShiftWorldY(ref l, SwimNodeY(in swim, headY));
        (state.World, state.Centre) = (l.World, l.Centre);
        if (state.Posed < 0 || l.Snap) state.PreviousWorld = l.World;
    }

    /// <summary>
    /// Target world Y of a swimming human's body node for derived head height <paramref name="headY"/> (<c>FUN_1405b5590</c>).
    /// </summary>
    static float SwimNodeY(in SwimFloat swim, float headY)
    {
        float floatY = swim.SurfaceY - headY;
        float y = (1 - swim.Weight) * swim.BedY + swim.Weight * floatY;
        return headY + y < swim.SurfaceY ? floatY : y;
    }

    /// <summary>
    /// Moves <paramref name="l"/>'s world matrix and bounding sphere vertically to <paramref name="targetY"/>.
    /// </summary>
    static void ShiftWorldY(ref Live l, float targetY)
    {
        float shift = targetY - l.World.Translation.Y;
        l.World.Translation = l.World.Translation with { Y = targetY };
        l.Centre.Y += shift;
        l.Lowering -= shift;
    }

    /// <summary>
    /// What the pose modifiers are told of character <paramref name="l"/> being posed on <paramref name="rig"/>.
    /// </summary>
    PoseModifierContext PoseContextOf(in Live l, SkeletonRig rig, bool snap) => new()
    {
        CharacterKey = l.Key,
        Character = l.Character,
        Animations = l.Poses,
        WeaponDrawn = l.WeaponDrawn,
        IsRagdoll = l.Bones is not null,
        Rig = rig,
        World = l.World,
        Scale = l.Scale,
        IsInterior = l.Interior,
        IsPortrait = l.PortraitOnly,
        Snap = snap,
        MotionSeconds = _motionSeconds,
    };

    /// <summary>
    /// The hanging gear's swing (<see cref="GearSway"/>, the <c>sway</c> switch): each sway point of a person posed at a readable size, out of a
    /// ragdoll, is stepped from its last pose to this one and its parts turned about the point by the swing: a bone-attached part by its attach
    /// matrix, skinned gear (a backpack) by the bones' copies in the palette (<see cref="CharacterAsset.SwayPalette"/>), which are the bones after
    /// a turn of the mesh about the gear's pivot. Else the gear stays as posed (the copies equal the bones) and starts at rest the next time.
    /// </summary>
    void Sway(in Live l, CharState state, PoseScratch scratch)
    {
        var asset = l.Asset;
        int bones = asset.Rig.BoneCount;
        if (!GearSway.Enabled || asset.Sways.Count == 0 || asset.Animal || l.Bones is not null || l.Pixels < GearSway.MinPixels
            || l.PortraitOnly)
        {
            state.SwayAt = double.NaN;
            if (asset.SwayPalette) state.Bones.AsSpan(0, bones).CopyTo(state.Bones.AsSpan(bones));
            return;
        }
        if (state.Sway.Length != asset.Sways.Count) state.Sway = new GearSway.State[asset.Sways.Count];
        // A first step, a snap back on screen or a clock that went back by more than a frame's jitter (a load) starts every point at rest.
        float dt = double.IsNaN(state.SwayAt) || l.Snap ? -1 : (float)(_motionSeconds - state.SwayAt);
        if (dt is < 0 and > -0.05f) dt = 0;
        else state.SwayAt = _motionSeconds;

        Span<Quaternion> swing = stackalloc Quaternion[asset.Sways.Count];
        var skin = state.Bones.AsSpan(0, bones);
        bool any = false;
        for (int g = 0; g < asset.Sways.Count; g++)
        {
            var point = asset.Sways[g];
            if (point.Skinned)
            {
                // The mesh's own frame at the pivot, carried by the bone that holds most of the gear; its +Z is the wearer's front, where the back is.
                var frame = Matrix4x4.CreateTranslation(point.Pivot) * state.Bones[point.Bone] * l.World;
                var wall = Vector3.TransformNormal(Vector3.UnitZ, frame);
                wall = wall.LengthSquared() > 1e-12f ? Vector3.Normalize(wall) : Vector3.Zero;
                swing[g] = GearSway.Update(ref state.Sway[g], frame, point.Lever, dt, GearSway.Pack, wall);
                if (swing[g].IsIdentity)
                {
                    state.Bones.AsSpan(0, bones).CopyTo(state.Bones.AsSpan(bones));
                }
                else
                {
                    var turn = Matrix4x4.CreateTranslation(-point.Pivot) * Matrix4x4.CreateFromQuaternion(swing[g])
                        * Matrix4x4.CreateTranslation(point.Pivot);
                    for (int b = 0; b < bones; b++) state.Bones[bones + b] = turn * state.Bones[b];
                }
                continue;
            }
            var tag = scratch.TagTransform(point.Bone, point.Offset);

            // Out of the wearer first: the pose fixes the gear to one bone, and the others move into it (a long blade on the back goes through the
            // hips and the legs in a stance that pushes them back). It is turned about its pivot, away from the bone it hangs from, by the least
            // that clears the limbs (smoothed over time so folded limbs do not snap it); the swing then hangs from there.
            var push = Quaternion.Identity;
            var hung = Vector3.Transform(point.Pivot, tag);
            var lever3 = Vector3.TransformNormal(point.Lever, tag);
            float targetPush = 0;
            var pushAxisLocal = Vector3.Zero;
            if (asset.SwayColliders.Length > 0 && point.SpanFrom != point.SpanTo && lever3.LengthSquared() > 1e-10f)
            {
                var unitLever = Vector3.Normalize(lever3);
                var out3 = hung - scratch.DerivedPosition[point.Bone];
                out3 -= unitLever * Vector3.Dot(out3, unitLever);
                var axis = Vector3.Cross(unitLever, out3);
                if (axis.LengthSquared() > 1e-12f && Matrix4x4.Invert(tag, out var toPoint))
                {
                    axis = Vector3.Normalize(axis);
                    targetPush = GearSway.PushAngle(asset.SwayColliders, skin, point.Bone, hung, Vector3.Transform(point.SpanFrom, tag),
                        Vector3.Transform(point.SpanTo, tag), Vector3.TransformNormal(point.Side, tag), axis, point.Thickness, point.RestClearance);
                    var local = Vector3.TransformNormal(axis, toPoint);
                    if (local.LengthSquared() > 1e-12f) pushAxisLocal = Vector3.Normalize(local);
                }
            }
            float angle = GearSway.SmoothPush(ref state.Sway[g], targetPush, dt);
            if (angle > 0 && pushAxisLocal.LengthSquared() > 0.5f) push = Quaternion.CreateFromAxisAngle(pushAxisLocal, angle);
            var world = Matrix4x4.CreateFromQuaternion(push) * Matrix4x4.CreateTranslation(point.Pivot) * tag * l.World;

            // Towards the wearer: from the gear's pivot to the bone it hangs from, across the lever (the way the mass can move), so a
            // weapon on the back is stopped towards the back however the trunk leans, and one at the hip towards the thigh.
            var arm = Vector3.TransformNormal(point.Lever, world);
            var inward = (scratch.BoneTransform(point.Bone) * l.World).Translation - world.Translation;
            if (arm.LengthSquared() > 1e-10f)
            {
                var unitArm = Vector3.Normalize(arm);
                inward -= unitArm * Vector3.Dot(inward, unitArm);
            }
            inward = inward.LengthSquared() > 1e-8f ? Vector3.Normalize(inward) : Vector3.Zero;
            swing[g] = Quaternion.Concatenate(GearSway.Update(ref state.Sway[g], world, point.Lever, dt, GearSway.Weapon, inward), push);
            any |= !swing[g].IsIdentity;
        }
        if (!any) return;
        foreach (var part in asset.Parts)
        {
            if (part.SwayGroup < 0 || part.AttachIndex < 0 || swing[part.SwayGroup].IsIdentity) continue;
            var pivot = asset.Sways[part.SwayGroup].Pivot;
            state.Attach[part.AttachIndex] = scratch.TagTransform(part.Bone, part.SwayLocal * Matrix4x4.CreateTranslation(-pivot)
                * Matrix4x4.CreateFromQuaternion(swing[part.SwayGroup]) * Matrix4x4.CreateTranslation(pivot) * part.SwayPoint);
        }
    }

    /// <summary>
    /// The materials of the parts shown in range: their texture needs offered when they are due (<see cref="OfferTextureNeeds"/>), then each record
    /// written again only when something it reads changed (material epoch, texture images or the material's own fields), and uploaded into the
    /// table only when it came out different or the material has no slot. Between whole walks only characters with changes to their shown
    /// parts or materials need a check (every part of thousands of characters was over 10 ms a frame).
    /// </summary>
    void WriteMaterials(Vector3 eye)
    {
        if (_budget.Due || PrewarmCone.TurnedPastRescan(EyeForward, _lastBudgetForward))
        {
            _lastBudgetForward = EyeForward;
            OfferTextureNeeds(eye);
            _budget.Commit(_content.Textures);
        }

        AdvanceMaterialEpoch();
        bool whole = WalkIsOld();
        CollectSlotParts(whole, ChangedTextures(whole));
        if (whole) _materialWalked = (_updateStamp, _materialEpoch);

        var table = _content.Materials;
        table.BeginFrame();
        if (_updateStamp % 120 == 0) table.Sweep(_updateStamp - CharacterMaterialTable.IdleUpdates);

        CharacterMaterialRecord record = default;
        foreach (var part in _slotParts) WriteMaterial(table, part.Material, ref record);
        table.Flush();
    }

    /// <summary>
    /// A new epoch affects every material. A periodic walk keeps the table from retiring slots still in use.
    /// </summary>
    bool WalkIsOld() => _materialWalked.Epoch != _materialEpoch
        || _updateStamp - _materialWalked.Stamp >= MaterialWalkUpdates;

    /// <summary>
    /// Starts a new material epoch when something every record reads changed (<see cref="_materialInputs"/>, the colourise setting).
    /// </summary>
    void AdvanceMaterialEpoch()
    {
        bool colouriseAll = ItemColours.ColouriseAll;
        if (colouriseAll != _colouriseAll)
        {
            _colouriseAll = colouriseAll;
            _portraitShown.Clear();
            _materialEpoch++;
        }

        var inputs = (_textureBias, _textureStandIn, Gpu.Samplers.Generation, VisibilityOn);
        if (inputs != _materialInputs) (_materialInputs, _materialEpoch) = (inputs, _materialEpoch + 1);
    }

    /// <summary>
    /// Textures with a changed image or a load to retry. A whole walk already checks every shown part.
    /// </summary>
    Vector256<ulong> ChangedTextures(bool whole)
    {
        int previous = _textureVersion;
        _textureVersion = _content.Textures.Version;
        if (whole || previous == _textureVersion) return default;
        if (previous > _textureVersion) return Vector256<ulong>.AllBitsSet;

        Vector256<ulong> changed = default;
        foreach (var t in _content.Textures.Textures)
            if (PartMaterial.NeedsBinding(t, previous)) changed |= PartMaterial.TextureBit(t);

        return changed;
    }

    /// <summary>
    /// Writes <paramref name="m"/>'s record when its epoch or textures changed, placing it in the table when it came out different or has no slot.
    /// <paramref name="record"/> is scratch.
    /// </summary>
    void WriteMaterial(CharacterMaterialTable table, PartMaterial m, ref CharacterMaterialRecord record)
    {
        m.SlotUsed = _updateStamp;
        if (!m.NeedsRecord(_materialEpoch, _textureVersion))
        {
            if (m.Slot < 0) table.Place(m);
            return;
        }

        Write(m, ref record);
        bool decals = BindDecals(m);
        m.RecordEpoch = _materialEpoch;
        if (m.Slot >= 0 && !decals && SameRecord(in record, in m.Record)) return;

        m.Record = record;
        table.Place(m);
    }

    /// <summary>
    /// <paramref name="m"/>'s code mod images' bindless indices and a bit per resident one (<see cref="PartMaterial.Bound"/>), for the tint companion
    /// (<see cref="CharacterLookTints"/>); true when they changed since the record was last placed.
    /// </summary>
    bool BindDecals(PartMaterial m)
    {
        var bound = default(CharacterLookDecals);
        for (int i = 0; i < m.Decals.Count && i < ModLooks.MaxDecals; i++)
        {
            bound.Index[i] = Index(m.DecalTex[i], out bool present);
            if (present) bound.Mask |= 1u << i;
        }

        if (bound.Same(in m.Bound)) return false;

        m.Bound = bound;
        return true;
    }

    /// <summary>
    /// What decides which of a character's parts are shown, in the world and in a portrait (<see cref="ShowsNow"/>, <see cref="ShowsInPortrait"/>),
    /// and changes to those materials (<see cref="PartMaterial.IsPlayer"/>, <see cref="CharacterAsset.MaterialVersion"/>).
    /// </summary>
    readonly record struct ShownParts(CharacterAsset? Asset, bool WeaponDrawn, bool RangedDrawn, bool BackDrawn, bool WeaponsHidden, int Shots,
        bool Portrait, bool IsPlayer, int StudioWeapon, int MaterialVersion);

    /// <summary>
    /// What the character <paramref name="l"/> shows this update.
    /// </summary>
    ShownParts PartsShown(in Live l) => new(l.Asset, l.WeaponDrawn, l.RangedDrawn, l.BackDrawn, l.WeaponsHidden, l.Shots,
        _portraitKeys.Contains(l.Key), l.IsPlayer, PreviewStudio.DrawnWeapon, l.Asset.MaterialVersion);

    /// <summary>
    /// The character missed the last check or now shows different parts or materials.
    /// </summary>
    bool NeedsParts(in Live l, int walk) => l.State.MaterialWalk != walk || l.State.MaterialParts != PartsShown(in l);

    /// <summary>
    /// The parts this update draws of the live characters into <see cref="_slotParts"/>, each once: of all the characters when
    /// <paramref name="whole"/>, else of those with changed parts or materials (<see cref="Mark"/>) or possibly changed texture bindings. Icons always.
    /// </summary>
    void CollectSlotParts(bool whole, Vector256<ulong> changed)
    {
        _slotParts.Clear();

        // The stage can recolour a shared look after the pose jobs marked changed parts. Check its users again before writing materials.
        bool dyed = ApplyStageDye();
        if (whole || dyed || changed != Vector256<ulong>.Zero)
        {
            // Advance even on a texture change alone. Characters absent now must recheck their bindings when they return.
            int previous = _materialWalk++;
            for (int n = 0; n < _characterCount; n++)
            {
                ref var l = ref _live[n];
                bool affected = (l.State.MaterialTextures & changed) != Vector256<ulong>.Zero;
                if (whole || affected || NeedsParts(in l, previous)) CollectParts(ref l);
                else l.State.MaterialWalk = _materialWalk;
            }
        }
        else
        {
            foreach (int n in _partsChanged.InOrder()) CollectParts(ref _live[n]);
        }

        for (int n = _characterCount; n < _liveCount; n++) CollectParts(ref _live[n]);
    }

    /// <summary>
    /// The parts drawn of <paramref name="l"/> into <see cref="_slotParts"/>: the ones shown in the world and the ones a portrait shows instead.
    /// </summary>
    void CollectParts(ref Live l)
    {
        var shows = PartsShown(in l);
        Vector256<ulong> textures = default;

        foreach (var part in l.Asset.Parts)
        {
            if (!ShowsAnywhere(part, in l, shows.Portrait)) continue;

            if (part.Material.IsPlayer != l.IsPlayer)
            {
                part.Material.IsPlayer = l.IsPlayer;
                l.Asset.MarkStale(part.Material);
            }

            textures |= part.Material.TextureMask();
            if (part.MaterialFrame == _updateStamp) continue;

            part.MaterialFrame = _updateStamp;
            _slotParts.Add(part);
        }

        // An icon has no state.
        if (l.State is { } state) (state.MaterialWalk, state.MaterialParts, state.MaterialTextures) = (_materialWalk, shows, textures);
    }

    /// <summary>
    /// Whether the part is drawn in the world or in the character's <paramref name="portrait"/>, which shows the weapon stowed whatever is in the hands
    /// (<see cref="ShowsInPortrait"/>): a part drawn without being listed has a stale record, or none (slot -1). The stage's character is listed too,
    /// though drawn as in the world.
    /// </summary>
    bool ShowsAnywhere(AssetPart part, in Live l, bool portrait) =>
        ShowsNow(part.Showing, in l) || portrait && l.WeaponDrawn && ShowsInPortrait(part, in l);

    /// <summary>
    /// Mip streaming: each texture's nearest user over how large a texel of its part is there; textures load at the size that need allows. Offered on
    /// the frame the budget commits them (every 500 ms or on a camera turn past 5°), which also marks the textures used, long before the cache's idle
    /// limits; the kept points' looks too. On the jobs: every part of 5,000 characters stopped the render thread for 16 ms, twice a second.
    /// </summary>
    void OfferTextureNeeds(Vector3 eye)
    {
        OnJobs(ChunksOf(_liveCount), _liveCount * ReposeWork, c => OfferChunk(c, eye));

        foreach (var (asset, distance) in _keptLooks)
        {
            float near = Math.Max(Math.Max(distance, KeptViewDistance) - asset.Radius * 0.5f, 0.5f);
            _budget.Note(near, near);
            foreach (var part in asset.Parts) OfferPart(part, _budget.Need(near, part.UvScale));
        }

        while (_unloaded.TryDequeue(out var texture)) _ = texture.Key;

        RequestStageTextures();
        RequestPortraitTextures();
    }

    /// <summary>
    /// Offers the textures of chunk <paramref name="c"/>'s live characters (any thread). Parts only used strictly behind the 201° pre-warm cone or
    /// inside shut buildings offer a coarse need, so they stay resident without holding full-res mips.
    /// </summary>
    void OfferChunk(int c, Vector3 eye)
    {
        bool hasForward = PrewarmCone.HasForward(EyeForward);
        float nearest = float.PositiveInfinity, farthest = 0;
        int to = Math.Min(_liveCount, (c + 1) * ChunkCharacters);
        for (int n = c * ChunkCharacters; n < to; n++)
        {
            ref var l = ref _live[n];
            bool portrait = _portraitKeys.Contains(l.Key);
            float distance = Vector3.Distance(eye, l.Centre);
            bool fine = (portrait || !hasForward || PrewarmCone.Contains(l.Centre, l.Radius, eye, EyeForward))
                && (portrait || !l.ClosedInterior || distance <= PrewarmCone.CloseBubble);

            float near = Math.Max(distance - l.Radius * 0.5f, 0.5f);
            if (fine) (nearest, farthest) = (Math.Min(nearest, near), Math.Max(farthest, near));
            foreach (var part in l.Asset.Parts)
                if (ShowsAnywhere(part, in l, portrait)) OfferPart(part, fine ? _budget.Need(near, part.UvScale) : 1e6f);
        }

        _budget.Note(nearest, farthest);
    }

    /// <summary>
    /// Offers <paramref name="need"/> to the part's textures. Any thread.
    /// </summary>
    void OfferPart(AssetPart part, float need)
    {
        // Negative attachment bias needs finer resident mips as well as biased sampling.
        if (part.Material.MipmapBias != 0) need *= MathF.Pow(2, part.Material.MipmapBias);
        foreach (var texture in part.Material.Tex)
            if (texture is not null && !texture.OfferShared(need)) _unloaded.Enqueue(texture);
        foreach (var texture in part.Material.DecalTex)
            if (texture is not null && !texture.OfferShared(need)) _unloaded.Enqueue(texture);
    }

    /// <summary>
    /// Whether two material records are equal byte for byte (an unchanged record is not written again).
    /// </summary>
    static bool SameRecord(in CharacterMaterialRecord a, in CharacterMaterialRecord b) =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<CharacterMaterialRecord>(in a))
            .SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<CharacterMaterialRecord>(in b)));

    /// <summary>
    /// Scratch for <see cref="EvictStates"/>: the keys to forget.
    /// </summary>
    readonly List<long> _staleKeys = [];

    // The distant list's share of an update (CharacterDrawList.Distant): what it asks for, found when it or what it is judged by changes.
    /// <summary>
    /// The distant looks to build ahead.
    /// </summary>
    readonly List<CharacterAppearance> _distantBuilds = [];
    /// <summary>
    /// The built distant characters near a kept point, with their distance from it.
    /// </summary>
    readonly List<(CharacterAsset Asset, float Distance)> _distantKept = [];
    /// <summary>
    /// The draw list's distant version and the hash of the rules the last scan was made with ((-1, 0): never scanned).
    /// </summary>
    (int Version, int Inputs) _distantScanned = (-1, 0);

    /// <summary>
    /// The characters beyond reach (<see cref="CharacterDrawList.Distant"/>): scanned when the host refills them or the rules for them change (the
    /// loading focus, the arrival, the kept points), for the looks to build ahead (<see cref="WantsAsset"/>) and the built ones near a kept point
    /// (<see cref="_keptLooks"/>); every update then builds what is left of the first under the same budget as the drawn ones and adds the second.
    /// Touches no character state: such a character may also be drawn.
    /// </summary>
    void UpdateDistant(Vector3 eye, float reach, ref int built, ref double buildMs)
    {
        var distant = Draws.Distant;
        var inputs = new HashCode();
        inputs.Add(LoadingFocus);
        inputs.Add(Ahead is { } a ? Quantized(a) : default);
        foreach (var k in Kept) inputs.Add(Quantized(k));
        var key = (Draws.DistantVersion, inputs.ToHashCode());
        if (key != _distantScanned)
        {
            _distantScanned = key;
            _distantBuilds.Clear();
            _distantKept.Clear();
            foreach (ref readonly var d in CollectionsMarshal.AsSpan(distant))
            {
                if (!_assets.TryGetValue(d.Appearance, out var asset))
                {
                    if (BuildsLook(d, eye, reach)) _distantBuilds.Add(d.Appearance);
                    continue;
                }
                if (asset is null) continue;
                if (d.Build is { } build) ApplyBuild(asset, build);
                float scale = d.Scale > 0 ? d.Scale : 1;
                if (!d.Hidden && Kept.Count > 0 && NearKept(d.Position + new Vector3(0, asset.Height * 0.5f * scale, 0)) is var dk && dk <= KeptReach)
                    _distantKept.Add((asset, dk));
            }
        }
        for (int i = 0; i < _distantBuilds.Count; i++)
        {
            var look = _distantBuilds[i];
            if (_assets.ContainsKey(look))
            {
                _distantBuilds.RemoveAt(i--);
                continue;
            }

            if (LoadBudget > 0
                && (!_content.Fetched(look) || !Covered && built >= LoadBudget || buildMs >= (Covered ? CoveredBudgetMs : BuildBudgetMs)))
            {
                continue;
            }
            long buildStart = Stopwatch.GetTimestamp();
            _assets[look] = _content.Build(look, waitForHair: LoadBudget == 0);
            buildMs += Stopwatch.GetElapsedTime(buildStart).TotalMilliseconds;
            built++;
        }
        _keptLooks.AddRange(_distantKept);

        // A kept point or the arrival moving less than this keeps the scan: KeptReach is 3000.
        static (int, int) Quantized(Vector3 p) => ((int)MathF.Floor(p.X / 250), (int)MathF.Floor(p.Z / 250));
    }

    /// <summary>
    /// Evicts built assets wearing a hat whenever <see cref="HairFit.Enabled"/> toggles so world characters and portraits rebuild live.
    /// </summary>
    void SyncHairFit()
    {
        int version = HairFit.Version;
        if (_hairFitVersion == version) return;

        _hairFitVersion = version;
        var stale = _assets.Keys.Where(HairFit.IsCandidate).ToArray();
        foreach (var look in stale) _assets.Remove(look);
        _distantScanned = default;
        _portraitShown.Clear();
        _materialEpoch++;
    }

    /// <summary>
    /// Forgets the characters not seen for 60 updates.
    /// </summary>
    void EvictStates()
    {
        _staleKeys.Clear();
        foreach (var (key, state) in _states)
            if (_updateStamp - state.Seen > (state.Frozen ? 600 : 60)) _staleKeys.Add(key);   // a held pose waits longer for its look to be ready
        foreach (var key in _staleKeys) _states.Remove(key);
        if (_weaponBlood.Count > 0 && !GearBlood.Enabled) _weaponBlood.Clear();
    }

    /// <summary>
    /// The bindless index of a texture for this frame's bias; the stand-in when it is null or has no key (<paramref name="present"/> false).
    /// </summary>
    uint Index(WorldTexture? t, out bool present)
    {
        uint key = t?.Key ?? 0;
        present = key != 0;
        return present ? _content.Textures.Index(key, _textureBias, _textureStandIn) : _textureStandIn;
    }

    /// <summary>
    /// Whether <see cref="ApplyBuild"/> has nothing to do for <paramref name="build"/>: an animal has none, else it is applied with its maps.
    /// </summary>
    static bool HasBuild(CharacterAsset asset, BodyBuild build) =>
        asset.Animal || asset.PendingNormals is null && asset.AppliedBuild is { } applied && applied.Near(build);

    /// <summary>
    /// A person's stat-driven body (docs/animation.md "Stat-driven body"), applied when it has changed by more than 0.01: the bone shape and ground
    /// offset with its muscle and starvation, and the body-shaded parts' normal maps (<see cref="CharacterShape.NormalBlend"/>: base, blend and
    /// weight), as <c>FUN_140531820</c> sets them. The maps change once both are resident, so a body is not drawn without one while it loads.
    /// </summary>
    void ApplyBuild(CharacterAsset asset, BodyBuild build)
    {
        if (HasBuild(asset, build)) return;
        if (asset.AppliedBuild is not { } applied || !applied.Near(build))
        {
            asset.AppliedBuild = build;
            var c = asset.Appearance;
            if (_content.Rigs.Reshape(c, build) is { } reshaped)
            {
                // A glide mixes the rest values (CharacterRenderer.Blend), so the build goes there too, or the end of a glide would bring back an
                // older one.
                if (asset.Rest is { } rest) (rest.Shape, rest.GroundOffset) = reshaped;
                if (!asset.Blending) (asset.Shape, asset.GroundOffset) = reshaped;
            }
            var (baseField, blendField, weight) = CharacterShape.NormalBlend(c.Female, build.Definition, build.Starvation);
            string? File(string field) => field.EndsWith(" strong", StringComparison.Ordinal) ? c.BodyNormalStrong : field.EndsWith(" skinny",
                StringComparison.Ordinal) ? c.BodyNormalSkinny : c.BodyNormal;

            // A race without the strong or skinny map keeps its own as the base.
            asset.PendingNormals = (_content.BodyTexture(File(baseField) ?? c.BodyNormal), _content.BodyTexture(File(blendField)), weight);
        }
        if (asset.PendingNormals is not { } p || !Ready(p.Normal) || !Ready(p.Blend)) return;
        asset.PendingNormals = null;
        foreach (var part in asset.Parts)
        {
            if (part.Material.Shading == CharacterShaders.ShadeBody)
            {
                part.Material.Tex[CharacterShaders.SlotNormal] = p.Normal;
                part.Material.Tex[CharacterShaders.SlotBlendNormal] = p.Blend;
                part.Material.MuscleBlend = p.Weight;
                asset.MarkStale(part.Material);
            }
        }

        // Reading the key asks for the texture; a missing file never becomes resident.
        static bool Ready(WorldTexture? t) => t is null || t.Key != 0 || t.State == WorldTexture.Residency.Missing;
    }

    /// <summary>
    /// Writes a material's record: its textures' bindless indices, the flags of what is present, pending, worn, dyed, skinned, bloody or wounded, the
    /// vest mask and the colours.
    /// </summary>
    void Write(PartMaterial m, ref CharacterMaterialRecord r)
    {
        r = default;
        Span<bool> has = stackalloc bool[CharacterShaders.Slots];
        for (int i = 0; i < CharacterShaders.Slots; i++) r.Tex[i] = Index(m.Tex[i], out has[i]);
        for (int i = CharacterShaders.Slots; i < CharacterShaders.TextureSlotCount; i++) r.Tex[i] = _textureStandIn;

        bool colouriseAll = _colouriseAll && m.IsPlayer;
        uint hook = (uint)Math.Clamp(m.SurfaceHook, 0, (int)CharacterSurfaceHooks.HookMask) << (int)CharacterSurfaceHooks.HookShift;
        r.Shading = m.Shading;
        r.Flags = MaterialFlags(m, has, colouriseAll);
        r.VestCount = hook | (m.Overlay ? CharacterSurfaceHooks.Overlay : 0);
        r.AlphaThreshold = m.AlphaThreshold;
        r.ShirtColour = new Vector4(colouriseAll ? m.AllShirtColour : m.ShirtColour, m.GlossMult);
        r.SkinTone = new Vector4(m.SkinTone, has[CharacterShaders.SlotBlendNormal] ? m.MuscleBlend : 0);
        r.HairColour = new Vector4(m.HairColour, m.MipmapBias);
        r.HairAlpha = m.HairAlpha;
        r.HairMult = m.HairMult;
        r.BeardAlpha = m.BeardAlpha;
        r.DiffuseChannel = m.Shading == CharacterShaders.ShadeHair ? m.DiffuseChannel : m.Sheen;
        r.AlphaChannel = m.AlphaChannel;
        r.Colour1 = m.Colour1;
        r.Colour2 = m.Colour2;

        if (m.Shading != CharacterShaders.ShadeHair) WritePbr(m, has, ref r);
        if (m.Shading == CharacterShaders.ShadeBody) WriteBody(m, has, colouriseAll, ref r);

        if (m.GearBlood)
        {
            // An item has no hair: the gear blood's values ride in its hair fields (CharacterShaders, "Blood on gear").
            r.HairColour = new Vector4(m.GearColour, 0);
            r.HairAlpha = m.Worn ? new Vector4(m.GearScale, 0, 0) : new Vector4(m.BladeAxis, 0);
            r.HairMult = new Vector4(m.BladeLow, m.BladeScale, m.SplatScale, 0);
        }
    }

    /// <summary>
    /// The item or body's channel word is an exact integer in a float. Legacy MEWA flips only an unswizzled body normal.
    /// </summary>
    static void WritePbr(PartMaterial m, ReadOnlySpan<bool> has, ref CharacterMaterialRecord r)
    {
        r.AlphaChannel.W = m.PbrChannels.Packed;
        r.VestCount |= PbrMaterialMode.PackEmissiveMult7(m.EmissiveMult) << CharacterShaders.EmissiveMultShift;
        if (has[CharacterShaders.SlotOrm]) r.VestCount |= CharacterShaders.HasOrmBit;
        if (has[CharacterShaders.SlotEmissive]) r.VestCount |= CharacterShaders.HasEmissiveMapBit;

        bool swizzled = (r.Flags & CharacterShaders.NormalSwizzled) != 0;
        bool body = m.Shading == CharacterShaders.ShadeBody;
        if (m.Pbr.ShouldFlipNormalGreen(bodyOrHead: body, swizzled: swizzled))
            r.VestCount |= CharacterShaders.PbrFlipNormalGreenBit;
    }

    /// <summary>
    /// The head has its own mask, normal packing and emission. The body uses neither the hair cut-out threshold nor the dye channels
    /// beyond the blood colour and blood UV scales. The look tint slot occupies AlphaChannel.X.
    /// </summary>
    static void WriteBody(PartMaterial m, ReadOnlySpan<bool> has, bool colouriseAll, ref CharacterMaterialRecord r)
    {
        var head = m.HeadPbr ?? m.Pbr;
        bool swizzled = !head.IsPbr || m.Tex[CharacterShaders.SlotHeadNormal] is { Swizzled: true };

        r.AlphaChannel.Y = head.Channels.Packed;
        r.AlphaThreshold = PbrMaterialMode.PackEmissiveMult7(head.EmissiveMult) * 0.125f;
        if (swizzled) r.VestCount |= CharacterShaders.HeadSwizzledBit;
        if (head.ShouldFlipNormalGreen(bodyOrHead: true, swizzled: swizzled))
            r.VestCount |= CharacterShaders.HeadFlipNormalGreenBit;
        if (has[CharacterShaders.SlotHeadOrm]) r.VestCount |= CharacterShaders.HasHeadOrmBit;
        if (has[CharacterShaders.SlotHeadEmissive]) r.VestCount |= CharacterShaders.HasHeadEmissiveBit;

        // A wildcard without a sidecar reads the race's own mask. Never interpret a vanilla mask as PBR while a sidecar streams in.
        if (m.PbrChannels.HasWildcard && m.Tex[CharacterShaders.SlotOrm] is null && has[CharacterShaders.SlotBodyMask])
        {
            r.Tex[CharacterShaders.SlotOrm] = r.Tex[CharacterShaders.SlotBodyMask];
            r.VestCount |= CharacterShaders.HasOrmBit;
        }

        if (head.Channels.HasWildcard && m.Tex[CharacterShaders.SlotHeadOrm] is null && has[CharacterShaders.SlotHeadMask])
        {
            r.Tex[CharacterShaders.SlotHeadOrm] = r.Tex[CharacterShaders.SlotHeadMask];
            r.VestCount |= CharacterShaders.HasHeadOrmBit;
        }

        WriteVests(m, has, colouriseAll, ref r);
    }

    /// <summary>
    /// Each vest uses its own wildcard layout. The body reserves Colour2.XY for blood scales and can reuse the hair mip bias for three 7-bit intensities.
    /// </summary>
    static void WriteVests(PartMaterial m, ReadOnlySpan<bool> has, bool colouriseAll, ref CharacterMaterialRecord r)
    {
        r.AlphaChannel.Z = m.VestPbr[0].Channels.Packed;
        r.Colour2.Z = m.VestPbr[1].Channels.Packed;
        r.Colour2.W = m.VestPbr[2].Channels.Packed;
        uint intensities = 0;

        for (int i = 0; i < 3; i++)
        {
            int s = CharacterShaders.SlotVest + 3 * i;
            if (has[s] && has[s + 1]) r.VestCount |= 1u << i;

            bool wildcard = m.VestPbr[i].Channels.HasWildcard;
            if (wildcard) intensities |= PbrMaterialMode.PackEmissiveMult7(m.VestPbr[i].EmissiveMult) << (7 * i);
            if (has[s + 2] && wildcard) r.VestCount |= 1u << (CharacterShaders.PbrVestMaskShift + i);
            if (m.VestColoured[i] && (!m.VestExempt[i] || colouriseAll) && (has[s + 2] || wildcard))
                r.Flags |= CharacterShaders.Vest0Coloured << i;
        }

        r.HairColour.W = intensities;
    }

    /// <summary>
    /// A material record's flags (<see cref="Write"/>) but the vest layers' colour maps: the textures present (<paramref name="has"/>), the
    /// swizzle and cut-out, worn, dyed, skinned, bloody, wounded and the metal hints, and the textures still pending.
    /// </summary>
    uint MaterialFlags(PartMaterial m, ReadOnlySpan<bool> has, bool colouriseAll)
    {
        uint flags = 0;
        if (has[CharacterShaders.SlotDiffuse]) flags |= CharacterShaders.HasDiffuse;
        if (has[CharacterShaders.SlotNormal]) flags |= CharacterShaders.HasNormal;
        if (m.Swizzled || m.Tex[CharacterShaders.SlotNormal] is { Swizzled: true })
            flags |= CharacterShaders.NormalSwizzled;
        if (has[CharacterShaders.SlotHeadDiffuse]) flags |= CharacterShaders.HasHead;
        if (has[CharacterShaders.SlotHeadNormal]) flags |= CharacterShaders.HasHeadNormal;
        if (has[CharacterShaders.SlotHeadMask]) flags |= CharacterShaders.HasHeadMask;
        if (has[CharacterShaders.SlotBodyMask]) flags |= CharacterShaders.HasBodyMask;
        if (has[CharacterShaders.SlotHairOverlay]) flags |= CharacterShaders.HasHair;
        if (has[CharacterShaders.SlotBeardOverlay]) flags |= CharacterShaders.HasBeard;
        if (CharacterLookTints.Needed(m)) flags |= CharacterLookTints.Flag;
        if (m.ClipOnNormalAlpha && has[CharacterShaders.SlotNormal]) flags |= CharacterShaders.ClipNormalAlpha;
        if (m.Dyed && (!m.DyeExempt || colouriseAll) && (has[CharacterShaders.SlotColourMap] || m.PbrChannels.HasWildcard))
            flags |= CharacterShaders.Dyed;
        if (m.Worn) flags |= CharacterShaders.Worn;
        if (m.Skin && SkinFor(m)) flags |= CharacterShaders.Skin;
        if (m.VertexColoured) flags |= CharacterShaders.VertexColoured;
        if (m.HairAo) flags |= CharacterShaders.HairAo;
        if (m.Strands) flags |= CharacterShaders.Strands;
        if (m.Animal) flags |= CharacterShaders.Animal;
        if (m.Bloody && has[CharacterShaders.SlotBlood])
            flags |= CharacterShaders.Bloody;
        if (m.Emissive && has[CharacterShaders.SlotNormal]) flags |= CharacterShaders.Emissive;
        if (m.GearBlood && has[CharacterShaders.SlotBlood]) flags |= CharacterShaders.GearBloody;
        if (m.Wound) flags |= CharacterShaders.Wound;
        if (m.Mechanical) flags |= CharacterShaders.Mechanical;
        if (m.Scabbard) flags |= CharacterShaders.Scabbard;
        if (m.ArmourMetal) flags |= CharacterShaders.ArmourMetal;
        if (m.LimbMetal) flags |= CharacterShaders.LimbMetal;
        if (m.MetalMap && has[CharacterShaders.SlotColourMap]) flags |= CharacterShaders.HasMetalMap;

        // Solid until the opacity map is resident.
        if (m.SeeThrough && has[CharacterShaders.SlotOpacity]) flags |= CharacterShaders.SeeThrough;

        if (AlphaPending(m)) flags |= CharacterShaders.AlphaPending;
        if (m.Tex[CharacterShaders.SlotHeadDiffuse] is not null && !has[CharacterShaders.SlotHeadDiffuse])
            flags |= CharacterShaders.HeadPending;
        if (m.Tex[CharacterShaders.SlotHeadNormal] is not null && !has[CharacterShaders.SlotHeadNormal])
            flags |= CharacterShaders.HeadNormalPending;
        return flags;
    }

    /// <summary>
    /// The shader discards the whole part until its cut-out is resident. A missing normal file leaves the template's flat.dds, which cuts
    /// nothing (docs/characters.md, the clip). Hair still needs its assigned diffuse.
    /// </summary>
    static bool AlphaPending(PartMaterial m) =>
        m.Shading == CharacterShaders.ShadeHair && m.Tex[CharacterShaders.SlotDiffuse] is { Native: null }
        || m.ClipOnNormalAlpha && m.Tex[CharacterShaders.SlotNormal] is { Native: null, State: not WorldTexture.Residency.Missing };

    /// <summary>
    /// Waits for everything wanted to be built and loaded (stills): every appearance of the list, every texture.
    /// </summary>
    public void Settle(Vector3 eye, int timeoutMs = 120000)
    {
        int old = LoadBudget;
        LoadBudget = 0;
        try
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMs)
            {
                Update(eye);
                _content.Textures.Pump(wait: true);
                if (_content.Textures.PendingCount == 0) break;
                Display.WindowKeepAlive.Tick();
                Thread.Sleep(1);
            }
            Update(eye);   // the indices of what has just landed
        }
        finally
        {
            LoadBudget = old;
        }
    }

    /// <summary>
    /// A line about the content for the statistics: appearances, meshes and their memory, the texture cache and the governor's pivot.
    /// </summary>
    public string Describe() =>
        $"{Assets} appearances, {_content.MeshCount} meshes ({_content.MeshBytes / 1048576.0:0.0} MB), {_content.Textures.Describe()}, " +
        $"texture pivot {(float.IsFinite(_budget.Pivot) ? _budget.Pivot.ToString("0.##") : "off")} (mark {_content.Textures.MarkMb:0} MB)";

    /// <summary>
    /// Prints the statistics when anything was drawn, then frees the programs, the frame sets, the content, the skin table, the portraits, the stage,
    /// the hover masks and the icons.
    /// </summary>
    public void Dispose()
    {
        if (_updateCount > 0) Console.WriteLine($"characters {Statistics()}");
        _visibility?.Dispose();
        _colourProg.Dispose();
        foreach (var variant in _worldColourVariants.Values) variant.Dispose();
        _portraitProg?.Dispose();
        _prepassProg?.Dispose();
        _hoverMaskProg.Dispose();
        _depthProg.Dispose();
        _motionProg.Dispose();
        _nativeFrame.Dispose();
        _content.Dispose();
        _skinScattering.Dispose();
        DisposePortraits();
        DisposeStage();
        DisposeStudio();
        DisposeHover();
        DisposeIcons();
    }
}
