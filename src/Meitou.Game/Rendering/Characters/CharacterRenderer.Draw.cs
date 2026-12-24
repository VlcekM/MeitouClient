using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Ogre;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Shadows;
using Meitou.Game.Rendering.Sky;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;
using Vk = Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// The characters' drawing: batches by (mesh part, level, sidedness), each view's batches gathered in chunks of characters on workers, the parts
/// placed once a frame for all views, and the jobs that record a view's draws.
/// </summary>
internal sealed unsafe partial class CharacterRenderer
{
    // ------------------------------------------------------------------ drawing

    /// <summary>
    /// One view's instances of one (mesh part, level, sidedness), drawn with one instanced draw.
    /// </summary>
    internal sealed class Batch
    {
        /// <summary>
        /// The mesh part drawn.
        /// </summary>
        public required GpuObjectPart Part;
        /// <summary>
        /// The mesh LOD level drawn (an index into the part's offsets and counts).
        /// </summary>
        public int Level;
        /// <summary>
        /// Drawn without back-face culling.
        /// </summary>
        public bool DoubleSided;
        /// <summary>
        /// The batch's id (<see cref="_batchIds"/>).
        /// </summary>
        public int Id;
        /// <summary>
        /// The instances gathered this frame (the first <see cref="Count"/>), grown as needed.
        /// </summary>
        public CharInstance[] Data = new CharInstance[16];
        /// <summary>
        /// How many instances are gathered, and where the batch's first sits among the view's instance rows (its draw's first instance).
        /// </summary>
        public int Count, Offset;

        /// <summary>
        /// Appends an instance, growing <see cref="Data"/> as needed.
        /// </summary>
        public void Add(in CharInstance i)
        {
            if (Count == Data.Length) Array.Resize(ref Data, Count * 2);
            Data[Count++] = i;
        }
    }

    // A batch is named by an id per (mesh part, level, sidedness), the same in every view; each view keeps its own Batch per id (ViewBatches).
    /// <summary>
    /// The batch id of each (mesh part, level, sidedness), assigned in first-seen order; locked when a worker adds one.
    /// </summary>
    readonly Dictionary<(GpuObjectPart, int, bool), int> _batchIds = [];
    /// <summary>
    /// The (mesh part, level, sidedness) of each batch id, the inverse of <see cref="_batchIds"/>.
    /// </summary>
    readonly List<(GpuObjectPart Part, int Level, bool TwoSided)> _batchKeys = [];

    /// <summary>
    /// One view's batches by id, those it fills, its chunks of gathered instances and its instance rows.
    /// </summary>
    sealed class ViewBatches
    {
        /// <summary>
        /// The view's batch by id (null: not made yet), grown as needed.
        /// </summary>
        public Batch?[] ById = new Batch?[256];
        /// <summary>
        /// The batches that have instances in this frame's gathering.
        /// </summary>
        public readonly List<Batch> Active = [];
        /// <summary>
        /// The chunks of gathered instances, one per <see cref="ChunkCharacters"/> characters.
        /// </summary>
        public readonly List<Chunk> Chunks = [];
        /// <summary>
        /// The view's instance rows in this frame's host-visible memory, every batch contiguous.
        /// </summary>
        public Transient Instances;
        /// <summary>
        /// The characters and part instances gathered, and how many chunks hold them.
        /// </summary>
        public int Characters, Parts, ChunkCount;
        /// <summary>
        /// A shadow cascade's (<see cref="PrepareDepth"/>): the update, GPU frame and frustum it was gathered for.
        /// </summary>
        public long Stamp = -1, Frame = -1;
        /// <summary>
        /// The frustum a shadow cascade's batches were gathered for (see <see cref="Stamp"/>).
        /// </summary>
        public Vector4[]? Frustum;

        /// <summary>
        /// Empties the active batches and the counts for a new gathering (the batches are kept for their ids).
        /// </summary>
        public void Begin()
        {
            foreach (var b in Active) b.Count = 0;
            Active.Clear();
            Characters = Parts = ChunkCount = 0;
        }

        /// <summary>
        /// The batch of <paramref name="id"/>, made by <paramref name="owner"/> on first use.
        /// </summary>
        public Batch Get(int id, CharacterRenderer owner)
        {
            if (id >= ById.Length) Array.Resize(ref ById, Math.Max(id + 1, ById.Length * 2));
            return ById[id] ??= owner.NewBatch(id);
        }
    }

    /// <summary>
    /// A new batch for the key of <paramref name="id"/> (under the ids' lock: workers add ids).
    /// </summary>
    Batch NewBatch(int id)
    {
        lock (_batchIds)
        {
            var (part, level, twoSided) = _batchKeys[id];
            return new Batch { Part = part, Level = level, DoubleSided = twoSided, Id = id };
        }
    }

    /// <summary>
    /// The batches of the colour and motion views (and of any view not prepared ahead).
    /// </summary>
    readonly ViewBatches _mainView = new();

    /// <summary>
    /// The shadow cascades' views by cascade index (<see cref="PrepareDepth"/>).
    /// </summary>
    ViewBatches?[] _cascadeViews = [];
    /// <summary>
    /// The pass being drawn: depth only (shadows, prepass) or motion vectors; neither is the colour pass.
    /// </summary>
    bool _depthPass, _motionPass;

    /// <summary>
    /// The pass being drawn has last frame's matrices in its rows: the motion pass, and the id pass whose rows the motion is read from
    /// (<see cref="CharacterVisibility.DrawMotion"/>).
    /// </summary>
    bool WithPrevious => _motionPass || _visibilityPass && Motion;

    /// <summary>
    /// A view the placed parts are gathered for: its frustum, the shadow LOD floor and smallest caster radius (a depth view), and its batches.
    /// </summary>
    struct GatherView
    {
        /// <summary>
        /// The view's frustum planes.
        /// </summary>
        public Vector4[] Frustum;
        /// <summary>
        /// The view's shadow LOD floor and the smallest caster radius it draws (0 for a colour view).
        /// </summary>
        public float LodFloor, MinRadius;
        /// <summary>
        /// The batches the view's instances are gathered into.
        /// </summary>
        public ViewBatches Batches;
    }

    /// <summary>
    /// Scratch for gathering a single view.
    /// </summary>
    readonly GatherView[] _oneView = new GatherView[1];
    /// <summary>
    /// Scratch for gathering the shadow cascades' views together, grown as needed and cleared after use.
    /// </summary>
    GatherView[] _depthViews = [];

    /// <summary>
    /// The fog cull (set once by the world frame; the colour and motion passes use it, not the shadow cascades): characters wholly hidden by the fog
    /// the eye is in are skipped.
    /// </summary>
    internal FogVolumes? FogCull { get; set; }

    /// <summary>
    /// Room masks used to give indoor characters the same indirect-light gain as their surroundings.
    /// </summary>
    internal WorldObjectRenderer? InteriorObjects { get; set; }

    /// <summary>
    /// Draws the characters seen from <paramref name="eye"/> through <paramref name="frustum"/> into the open pass. <paramref name="relative"/>, when
    /// the caller has it, is the same view-projection for positions relative to the eye (the view's rotation only): exact, where one made from
    /// <paramref name="viewProjection"/> carries the rounding of the eye's world position (<see cref="DrawView"/>).
    /// </summary>
    public void Draw(Matrix4x4 viewProjection, Vector3 eye, Vector4[] frustum, Vector3 light, Vector3 fogColour, float fogDistance,
        Matrix4x4? relative = null)
    {
        _shownLight = light;
        var view = new ViewConstants
        {
            ViewProjection = viewProjection,
            Eye = eye,
            LightDir = light,
            FogColour = fogColour,
            FogDistance = fogDistance,
        };
        _seeThroughMode = BlendSeeThrough && !_seeThroughFaulted ? 1u : 0u;
        try
        {
            DrawView(view, eye, frustum, relative: relative);
        }
        finally
        {
            _seeThroughMode = 0;
        }
    }

    #region See-through items (the blended pass)

    /// <summary>
    /// The blended pass's pipeline name, also the name its driver fault is guarded under (<see cref="IGpuContext.GuardPipelines"/>).
    /// </summary>
    const string SeeThroughPipeline = "characters see-through";

    /// <summary>
    /// Whether the driver faulted making the blended pass's pipeline on an earlier run (#2596, as the buildings' see-through one did on an RTX 5050):
    /// the see-through items are then dithered into the opaque scene, as with the blended pass off.
    /// </summary>
    readonly bool _seeThroughFaulted;

    /// <summary>
    /// The batch ids that have held a see-through item's part (<see cref="PartMaterial.SeeThrough"/>): the blended pass draws these batches of the
    /// main view again. Locked: the gathering's workers add to it.
    /// </summary>
    readonly HashSet<int> _seeThroughBatches = [];

    /// <summary>
    /// One held batch of the blended pass: the batch's part, level, sidedness and instance range as the main colour pass laid them out.
    /// </summary>
    readonly record struct BlendedBatch(GpuObjectPart Part, int Level, bool TwoSided, int Offset, int Count);

    /// <summary>
    /// The main colour pass's batches that hold see-through parts, waiting for <see cref="DrawSeeThrough"/>.
    /// </summary>
    readonly List<BlendedBatch> _blended = [];

    /// <summary>
    /// The held batches' view, as the main colour pass drew it.
    /// </summary>
    ViewConstants _blendedView;

    /// <summary>
    /// The main colour pass's instance rows and storage bindings (bones, materials, morphs, previous bones, bulge deltas), kept for the blended pass:
    /// the frame's own allocations, alive until its jobs have run.
    /// </summary>
    readonly GpuBufferBinding[] _blendedRows = new GpuBufferBinding[CharacterShaders.InstanceRows], _blendedStorage = new GpuBufferBinding[5];

    /// <summary>
    /// The main colour pass's push block.
    /// </summary>
    CharacterPush _blendedPush;

    /// <summary>
    /// The colour program's mode for the view being drawn (<see cref="CharacterPush.SeeThrough"/>).
    /// </summary>
    uint _seeThroughMode;

    /// <summary>
    /// The colour program and scene formats the blended pass's pipeline was made for ahead of any see-through draw
    /// (<see cref="PrepareSeeThroughPipeline"/>).
    /// </summary>
    (GpuProgram Program, AttachmentFormats Formats)? _seeThroughPrepared;

    /// <summary>
    /// Set by the world frame around the main view's <see cref="Draw"/>: see-through items are left out of it and drawn by
    /// <see cref="DrawSeeThrough"/>, blended, instead of being dithered (docs/render-objects.md "See-through items").
    /// </summary>
    public bool BlendSeeThrough { get; set; }

    /// <summary>
    /// Whether the main view left see-through items for <see cref="DrawSeeThrough"/> this frame.
    /// </summary>
    public bool HasSeeThrough => _blended.Count > 0;

    /// <summary>
    /// Makes the blended pass's pipeline for the scene's <paramref name="targets"/> before any see-through item is in view: every item shares it (one
    /// vertex layout), and made the first time a character brought one in, it held that frame for seconds with a cold driver cache (#1857).
    /// </summary>
    public void PrepareSeeThroughPipeline(PassTargets targets)
    {
        if (_seeThroughFaulted || _seeThroughPrepared == (_colourProg.P, targets.Formats)) return;

        _seeThroughPrepared = (_colourProg.P, targets.Formats);
        Span<LegacyProgram.Attribute?> attributes = stackalloc LegacyProgram.Attribute?[16];
        GpuVertex.CharacterFormats().AsSpan().CopyTo(attributes);
        AddInstanceAttributes(attributes);
        var state = SeeThroughState(SceneHost.PassState(targets));
        Gpu.Pipelines.Get(state.Pipeline(_colourProg.P, _colourProg.Layout(attributes), PrimitiveType.Triangles, targets.Formats,
            SeeThroughPipeline));
    }

    /// <summary>
    /// The blended pass's state in the scene's pass of <paramref name="pass"/>: both faces (the draws pick theirs), no depth written, blended by
    /// the opacity.
    /// </summary>
    static DrawState SeeThroughState(DrawState pass) =>
        pass with { Cull = CullMode.None, DepthWrite = false, Blend = OpacityDither.Blend, ColourMask = DrawState.Rgb };

    /// <summary>
    /// Notes that batch <paramref name="id"/> holds a see-through item's part (any thread).
    /// </summary>
    void NoteSeeThrough(int id)
    {
        lock (_seeThroughBatches) _seeThroughBatches.Add(id);
    }

    /// <summary>
    /// Keeps what the blended pass needs of the colour job just filled: the view, the instance rows, the storage bindings, the push block and the
    /// batches that hold see-through parts.
    /// </summary>
    void HoldSeeThrough(DrawJob colour, ViewBatches vb, in ViewConstants view, ReadOnlySpan<GpuBufferBinding> storage)
    {
        _blended.Clear();
        lock (_seeThroughBatches)
        {
            if (_seeThroughBatches.Count == 0) return;

            foreach (var b in vb.Active)
                if (_seeThroughBatches.Contains(b.Id)) _blended.Add(new BlendedBatch(b.Part, b.Level, b.DoubleSided, b.Offset, b.Count));
        }
        if (_blended.Count == 0) return;

        (_blendedView, _blendedPush) = (view, colour.Push with { SeeThrough = 2 });
        colour.Rows.CopyTo(_blendedRows, 0);
        storage.CopyTo(_blendedStorage);
    }

    /// <summary>
    /// Draws the see-through items the main view left out into the open pass (the scene's colour and depth), blended over it by their opacity,
    /// tested against the scene's depth and writing neither depth nor the character mask; front faces only unless the material is double-sided.
    /// The frame constants are those of now: the sun the opaque scene left to a later pass is in the lighting again.
    /// </summary>
    public void DrawSeeThrough()
    {
        if (_blended.Count == 0) return;

        var targets = Gpu.CurrentTargets();
        var state = SeeThroughState(Gpu.CurrentState());
        var job = _drawJobs.Rent();
        (job.Owner, job.Targets, job.State, job.Program, job.Count) = (this, targets, state, _colourProg.P, 0);
        job.Frame = _nativeFrame.Prepare(in _blendedView, _blendedStorage);
        (job.Cull, job.Push) = (CullMode.Back, _blendedPush);
        _blendedRows.CopyTo(job.Rows, 0);
        if (job.Draws.Length < _blended.Count) job.Draws = new DrawJob.Draw[Math.Max(_blended.Count, job.Draws.Length * 2)];

        foreach (var b in _blended) job.Draws[job.Count++] = BlendedDraw(b, state, targets.Formats);
        Gpu.Record(SeeThroughPipeline, job);
        _blended.Clear();
    }

    /// <summary>
    /// One held batch's draw: the colour program's buffers with the blended state's pipeline.
    /// </summary>
    DrawJob.Draw BlendedDraw(BlendedBatch b, DrawState state, AttachmentFormats formats)
    {
        var part = b.Part;
        ref var native = ref part.ColourNative;
        Current(ref native, part, _colourProg);
        return new DrawJob.Draw
        {
            Pipeline = Gpu.Pipelines.Get(state.Pipeline(_colourProg.P, native.Layout!, PrimitiveType.Triangles, formats, "characters see-through")),
            Vertices = native.Vertices,
            Elements = new GpuBufferBinding(native.Elements.Buffer, native.Elements.Offset + (ulong)part.Offset[b.Level] * 4),
            IndexCount = (uint)part.Count[b.Level],
            Instances = (uint)b.Count,
            FirstInstance = (uint)b.Offset,
            TwoSided = b.TwoSided,
        };
    }

    #endregion

    /// <summary>
    /// The main view's colour through the visibility buffer (<see cref="CharacterVisibility"/>) when the device has it; off: the colour pass draws
    /// it. The picture is the same either way to the eye, not to the bit (docs/character-renderer.md "Visibility buffer").
    /// </summary>
    public static bool VisibilityBuffer => VisibilityMode == 1 || VisibilityMode == 2 && s_visibilityCrowd;

    /// <summary>
    /// The visibility buffer's choice: 0 never, 1 always, 2 by the main view's triangles (<see cref="MainViewDrawn"/>). The environment's
    /// <c>MEITOU_CHARACTER_VISIBILITY</c> sets 0 or 1.
    /// </summary>
    public static int VisibilityMode { get; set; } = Environment.GetEnvironmentVariable("MEITOU_CHARACTER_VISIBILITY") switch
    {
        "0" => 0,
        "1" => 1,
        _ => 2,
    };

    /// <summary>
    /// Past this many triangles in the main view the visibility buffer draws it. **Observed** (RTX 4090, 2560x1440, the colour pass against the
    /// visibility buffer): 1.7 million in a crowded bar 6.5 against 2.1 ms, 1.6 million in a town street 1.75 against 1.43 ms; 69 thousand in a
    /// close-up 0.53 against 0.65 ms, 53 thousand in the desert 0.10 against 0.17 ms.
    /// </summary>
    const int VisibilityAbove = 400_000;

    /// <summary>
    /// Under this many triangles in the main view the colour pass draws it again: apart from <see cref="VisibilityAbove"/>, since a change of way
    /// builds the materials' table anew.
    /// </summary>
    const int VisibilityBelow = 250_000;

    /// <summary>
    /// The main view held a crowd's triangles when last drawn (<see cref="MainViewDrawn"/>).
    /// </summary>
    static bool s_visibilityCrowd;

    /// <summary>
    /// The main view's draw is done: its triangles say which way draws the next one (<see cref="VisibilityMode"/> 2).
    /// </summary>
    public void MainViewDrawn()
    {
        if (DrawnTriangles > VisibilityAbove) s_visibilityCrowd = true;
        else if (DrawnTriangles < VisibilityBelow) s_visibilityCrowd = false;
    }

    /// <summary>
    /// The visibility buffer (made when first used).
    /// </summary>
    CharacterVisibility? _visibility;

    /// <summary>
    /// The pass being drawn is the visibility buffer's id pass.
    /// </summary>
    bool _visibilityPass;

    /// <summary>
    /// <see cref="VisibilityBuffer"/> on this device: one lost by it (<see cref="CharacterVisibility.LosesDevice"/>) has it on only when told to
    /// (<see cref="VisibilityMode"/> 1), as if the mode were 0 otherwise.
    /// </summary>
    bool VisibilityOn => VisibilityBuffer && (VisibilityMode == 1 || !CharacterVisibility.LosesDevice(Gpu));

    /// <summary>
    /// Whether the main view's characters go through the visibility buffer this frame (<see cref="DrawVisible"/>): it is on, the device has it and
    /// <paramref name="post"/> is the Vulkan chain.
    /// </summary>
    public bool VisibilityWanted(IWorldPostChain post) =>
        VisibilityOn && post is PostProcess && _portraitLive < 0 && CharacterVisibility.Supported(Gpu);

    /// <summary>
    /// <see cref="Draw"/> for the main view through the visibility buffer, outside the scene's pass (the caller closes it): the id pass over
    /// <paramref name="post"/>'s depth, then the resolve into its colour targets. <paramref name="stage"/>: the profiler stage the id pass counts
    /// towards.
    /// </summary>
    public void DrawVisible(IWorldPostChain post, int stage, Matrix4x4 viewProjection, Vector3 eye, Vector4[] frustum, Vector3 light,
        Vector3 fogColour, float fogDistance, Matrix4x4 relative)
    {
        _visibility ??= new CharacterVisibility((GpuContext)Gpu, _nativeFrame, _feedback);
        _visibility.Open(post, stage);
        _visibilityPass = true;
        try
        {
            Draw(viewProjection, eye, frustum, light, fogColour, fogDistance, relative);
        }
        finally
        {
            _visibilityPass = false;
            _visibility.Close();
        }

        _visibility.Resolve(post.SceneTargets);
    }

    /// <summary>
    /// Draws the characters' depth for a shadow cascade (<see cref="CharacterShaders.DepthFragment"/>); levels chosen from <paramref name="lodEye"/>,
    /// never finer than <paramref name="lodFloor"/> (<see cref="ShadowLod.ObjectLodFloor"/> of a far cascade's texel; 0: the distance rule alone), as
    /// the objects. A part whose bounding radius is under <paramref name="minRadius"/> (a far cascade: half a texel, so it would cover less than one;
    /// 0: none) casts nothing there: hair, beards, small attachments and weapons leave the far maps, as the foliage's small meshes do
    /// (<c>ShadowPass.MinFoliageCasterTexels</c>).
    /// </summary>
    /// <param name="cascade">The shadow cascade's index: its instances as <see cref="PrepareDepth"/> gathered them this frame, when it did (-1:
    /// gathered here).</param>
    public void DrawDepth(Matrix4x4 worldToClip, Vector3 lodEye, Vector4[] frustum, float lodFloor = 0, float minRadius = 0, int cascade = -1)
    {
        ViewBatches? prepared = null;
        if ((uint)cascade < (uint)_cascadeViews.Length && _cascadeViews[cascade] is { } cv && cv.Stamp == _updateStamp && cv.Frame == Gpu.Frame.Number
            && cv.Frustum == frustum)
        {
            prepared = cv;
        }

        _depthPass = true;
        try
        {
            DrawView(new ViewConstants { ViewProjection = worldToClip, Eye = lodEye }, lodEye, frustum, lodFloor, minRadius, prepared);
        }
        finally
        {
            _depthPass = false;
        }
    }

    /// <summary>
    /// The update's characters a shadow cascade may hold, added to the lists: their bounding spheres (xyz centre, w radius) and, where a
    /// turning point is asked, their centres.
    /// </summary>
    public void MoverCasters(List<Vector4> spheres, List<Vector3> turns)
    {
        for (int i = 0; i < _liveCount; i++)
        {
            ref var l = ref _live[i];
            if (l.PortraitOnly) continue;

            spheres.Add(new Vector4(l.Centre, l.Radius));
            turns.Add(l.Centre);
        }
    }

    /// <summary>
    /// The shadow cascades about to be drawn this frame, gathered together from the update's placed parts (<paramref name="lodEye"/> is its eye;
    /// another eye gathers in each <see cref="DrawDepth"/>): one walk over the characters in parallel chunks, each character and part tested against
    /// every cascade, then each cascade's batches and instance rows filled in parallel. <see cref="DrawDepth"/> with a cascade's index then only
    /// records. In the frame, before the cascades.
    /// </summary>
    public void PrepareDepth(Vector3 lodEye, ReadOnlySpan<(int Index, Vector4[] Frustum, float LodFloor, float MinRadius)> cascades)
    {
        if (cascades.IsEmpty || _portraitLive >= 0 || _partStamp != _updateStamp || lodEye != _partOrigin) return;
        if (_depthViews.Length < cascades.Length) _depthViews = new GatherView[cascades.Length];
        foreach (var (index, frustum, lodFloor, minRadius) in cascades)
            if (index >= _cascadeViews.Length) Array.Resize(ref _cascadeViews, index + 1);
        for (int k = 0; k < cascades.Length; k++)
        {
            var (index, frustum, lodFloor, minRadius) = cascades[k];
            var vb = _cascadeViews[index] ??= new ViewBatches();
            vb.Begin();
            (vb.Stamp, vb.Frame, vb.Frustum) = (_updateStamp, Gpu.Frame.Number, frustum);
            _depthViews[k] = new GatherView { Frustum = frustum, LodFloor = lodFloor, MinRadius = minRadius, Batches = vb };
        }
        int views = cascades.Length;
        int chunkCount = Gather(_depthViews, views, depth: true);
        var gathered = _depthViews;
        OnJobs(views, _liveCount * views, k => AssignSlots(gathered[k].Batches));
        for (int k = 0; k < views; k++) AllocateRows(_depthViews[k].Batches);
        OnJobs(views * chunkCount, _liveCount * views, n => Scatter(gathered[n / chunkCount].Batches, n % chunkCount));
        for (int k = 0; k < views; k++) _depthViews[k] = default;
    }

    /// <summary>
    /// Draws the characters of one view in the current pass (colour, depth or motion), positions relative to <paramref name="worldView"/>'s eye:
    /// gathers them unless <paramref name="prepared"/> holds a gathered view, then records one draw per batch (<see cref="RecordDraws"/>). Sets the
    /// draw statistics.
    /// </summary>
    void DrawView(in ViewConstants worldView, Vector3 eye, Vector4[] frustum, float lodFloor = 0, float minRadius = 0, ViewBatches? prepared = null,
        Matrix4x4? relative = null, Matrix4x4? previousRelative = null)
    {
        var cpu = Stopwatch.StartNew();

        var view = FromEye(in worldView, relative, previousRelative);
        DrawCalls = 0;
        DrawnTriangles = 0;
        Array.Clear(LevelParts);
        Array.Clear(LevelTriangles);

        var vb = prepared ?? _mainView;
        if (prepared is null) Collect(vb, eye, worldView.Eye, frustum, lodFloor, minRadius);
        (DrawnCharacters, DrawnParts) = (vb.Characters, vb.Parts);
        if (!_depthPass && !_motionPass && _portraitLive < 0) (_countedFrustum, _countedFog) = (frustum, FogCull);
        if (vb.Active.Count > 0) RecordDraws(in view, vb);
        else if (!_depthPass && !_motionPass && !_hoverMaskPass && !_visibilityPass && _portraitLive < 0) WarmWorldPipelines();

        LastDrawCpuMs = cpu.Elapsed.TotalMilliseconds;
        if (!_depthPass && _portraitLive < 0 && vb.Active.Count > 0) _drawCpu.Add(LastDrawCpuMs);
    }

    /// <summary>
    /// Warms the world prepass and colour pipelines for the current pass targets when no characters are visible in the view (for example,
    /// water reflections during loading warm-up) so the first character entering the view does not compile pipelines mid-gameplay.
    /// </summary>
    void WarmWorldPipelines()
    {
        if (_cachedColourLayout is not { } layout) return;

        var targets = Gpu.CurrentTargets();
        bool prepass = PrepassWanted;
        bool wantFeedback = _feedback is { ActiveThisFrame: true };
        var prog = ColourProg(prepass, wantFeedback);
        LightingMode lighting = LeanLighting.ModeFor(usesWetWorld: false);
        string label = "characters" + LeanLighting.Suffix(lighting) + (prepass ? " after prepass" : "") + (wantFeedback ? " feedback" : "");
        var state = Gpu.CurrentState() with { Cull = CullMode.None, ColourMask = DrawState.Rgba };
        if (prepass)
        {
            Gpu.Pipelines.Get(PrepassState(state).Pipeline(PrepassProg().P, layout, PrimitiveType.Triangles, targets.Formats, "characters prepass"));
            state = ShadedState(state);
        }
        Gpu.Pipelines.Get(state.Pipeline(prog.P, layout, PrimitiveType.Triangles, targets.Formats, label));
    }

    /// <summary>
    /// 3. One draw per batch, into a job recorded with the pass's program. The instances were laid out when the view was gathered (AllocateRows),
    /// each batch contiguous and reached by firstInstance. A colour pass with the depth prepass (<see cref="PrepassWanted"/>) draws the prepass first,
    /// then shades only what lies at its depth.
    /// </summary>
    void RecordDraws(in ViewConstants view, ViewBatches vb)
    {
        var targets = Gpu.CurrentTargets();
        bool prepass = PrepassWanted;
        bool wantFeedback = !_motionPass && !_depthPass && !_visibilityPass && _portraitLive < 0 && _feedback is { ActiveThisFrame: true };
        var prog = _hoverMaskPass ? _hoverMaskProg
            : _motionPass ? _motionProg
            : _depthPass ? _depthProg
            : _visibilityPass ? _visibility!.Ids(targets.Formats.ShadingRate)
            : ColourProg(prepass, wantFeedback);
        string label = _hoverMaskPass ? "characters hover mask"
            : _motionPass ? "characters motion" : _depthPass ? "characters depth" : _visibilityPass ? "characters ids" : "characters";
        var state = Gpu.CurrentState() with { Cull = CullMode.None };

        // The colour pass writes alpha 1 (the scene host masks it off for everything else): the SSAO character mask (PostProcess). The id pass
        // writes all four channels of its targets.
        if (!_depthPass && !_motionPass) state = state with { ColourMask = DrawState.Rgba };

        var morphs = _content.Morphs.Binding(Gpu.Frame);
        ReadOnlySpan<GpuBufferBinding> storage =
            [_bones.Binding, _content.Materials.Binding(Gpu.Frame), morphs, _previousBones.Binding, _content.Bulges.Binding(Gpu.Frame, morphs)];
        var frame = _nativeFrame.Prepare(in view, storage);
        var push = new CharacterPush { DepthIndex = _motionPass ? _motionDepth : 0, Fill = new(Fill, Chars2 ? SurfaceParts : 0),
            SkinLut = SkinShading ? _skinScattering.Index : 0, SeeThrough = _seeThroughMode };
        var timer = _depthPass ? _depthTimer : _colourTimer;
        if (_portraitLive < 0) timer.Begin();
        if (prepass)
        {
            Gpu.Record("characters prepass", Job(vb, PrepassProg(), PrepassState(state), targets, frame, push, "characters prepass", count: false));
            state = ShadedState(state);
        }

        var job = Job(vb, prog, state, targets, frame, push, label, count: true, feedbackSet: wantFeedback ? _feedback!.Set : default);
        if (_visibilityPass) _visibility!.Keep(in view, in job.Push, storage, vb.Instances, vb.Active);
        if (_seeThroughMode == 1) HoldSeeThrough(job, vb, in view, storage);
        Gpu.Record(label, job);
        if (_portraitLive < 0) timer.End();
    }

    /// <summary>
    /// A job of <paramref name="vb"/>'s batches with <paramref name="prog"/> in <paramref name="state"/>: the motion pass's meshes, the depth pass's, or
    /// the colour pass's (its prepass's too: the same vertex program). <paramref name="count"/>: the draws go into the view's statistics.
    /// </summary>
    DrawJob Job(ViewBatches vb, ReflectedProgram prog, DrawState state, PassTargets targets, FrameBinding frame, CharacterPush push, string label,
        bool count, GpuSet feedbackSet = default)
    {
        var active = vb.Active;
        var instances = vb.Instances;
        var job = _drawJobs.Rent();
        (job.Owner, job.Targets, job.State, job.Program, job.Count, job.Frame, job.Push, job.FeedbackSet) =
            (this, targets, state, prog.P, 0, frame, push, feedbackSet);
        job.Cull = _depthPass ? CullMode.None : CullMode.Back;
        for (int a = 0; a < job.Rows.Length; a++) job.Rows[a] = new GpuBufferBinding(instances.Handle, instances.Offset + (ulong)(16 * a));
        if (job.Draws.Length < active.Count) job.Draws = new DrawJob.Draw[Math.Max(active.Count, job.Draws.Length * 2)];

        int n = 0;
        foreach (var b in active)
        {
            var part = b.Part;
            ref var native = ref (_motionPass ? ref MotionNative(part) : ref _depthPass ? ref part.DepthNative : ref part.ColourNative);
            Current(ref native, part, prog);
            if (!_motionPass && !_depthPass && _portraitLive < 0) _cachedColourLayout ??= native.Layout;
            job.Draws[n++] = new DrawJob.Draw
            {
                Pipeline = Gpu.Pipelines.Get(state.Pipeline(prog.P, native.Layout!, PrimitiveType.Triangles, targets.Formats, label)),
                Vertices = native.Vertices,
                Elements = new GpuBufferBinding(native.Elements.Buffer, native.Elements.Offset + (ulong)part.Offset[b.Level] * 4),
                IndexCount = (uint)part.Count[b.Level],
                Instances = (uint)b.Count,
                FirstInstance = (uint)b.Offset,
                TwoSided = b.DoubleSided,
            };
            if (count) CountDraw(part.Count[b.Level], b.Level, b.Count);
        }
        job.Count = n;

        return job;
    }

    /// <summary>
    /// The colour pass's program: the portrait/studio/icon program while <see cref="_portraitLive"/> is set, else a world-only program
    /// (<c>CHAR_WORLD_ONLY</c>) for this frame's <see cref="LeanLighting.Mode"/>; <paramref name="afterPrepass"/> selects the one without late depth
    /// (<see cref="PrepassWanted"/>).
    /// </summary>
    ReflectedProgram ColourProg(bool afterPrepass, bool feedback = false)
    {
        if (_portraitLive >= 0)
            return _portraitProg ??= MakeColour(LightingMode.Full, Gpu.Shaders.DiscardNeedsLateDepth, feedback: false, worldOnly: false);

        LightingMode lighting = LeanLighting.ModeFor(usesWetWorld: false);
        if (!afterPrepass && !feedback && lighting == LightingMode.Full) return _colourProg;

        var key = (afterPrepass, feedback, lighting);
        if (_worldColourVariants.TryGetValue(key, out var prog)) return prog;

        bool earlyDepth = afterPrepass && !Gpu.Shaders.DiscardNeedsLateDepth;
        prog = MakeColour(lighting, afterPrepass ? false : Gpu.Shaders.DiscardNeedsLateDepth, feedback, worldOnly: true, earlyDepth: earlyDepth);
        _worldColourVariants[key] = prog;
        return prog;
    }

    /// <summary>
    /// A colour program for <paramref name="lighting"/>, with or without <see cref="CharacterShaders.Fragment"/>'s late depth, GPU texture mip
    /// feedback, <c>CHAR_WORLD_ONLY</c>, and forced <c>early_fragment_tests</c> (when drawn after the depth prepass on Vulkan with depth writes off).
    /// </summary>
    ReflectedProgram MakeColour(LightingMode lighting, bool lateDepth, bool feedback = false, bool worldOnly = true, bool earlyDepth = false)
    {
        string fragment = ColourFragment(lighting, lateDepth, feedback, worldOnly, earlyDepth);
        string name = (worldOnly ? "characters" : "characters studio") + LeanLighting.Suffix(lighting) + (lateDepth ? "" : " after prepass")
            + (feedback ? " feedback" : "");
        GpuSetLayout[] extraSets = feedback ? [_feedback!.SetLayout] : [];
        return new ReflectedProgram(Gpu, _nativeFrame, CharacterShaders.Vertex(), fragment, name, CharacterShaders.InstanceLocation, extraSets);
    }

    /// <summary>
    /// A colour variant's fragment text (<see cref="MakeColour"/>'s), also what <see cref="WorldShaderPrecompile"/> warms under the loading screen.
    /// </summary>
    internal static string ColourFragment(LightingMode lighting, bool lateDepth, bool feedback, bool worldOnly, bool earlyDepth)
    {
        string text = CharacterShaders.Fragment(lateDepth, worldOnly);
        string fragment = Gi.GiResolveShaders.WithAlbedo(LeanLighting.Define(text, lighting), inShader: true);
        if (feedback) return TextureFeedback.EnableShader(fragment, earlyDepth: earlyDepth);

        return earlyDepth ? fragment.Insert(fragment.IndexOf('\n') + 1, "layout(early_fragment_tests) in;\n") : fragment;
    }

    #region Imprint warmup

    /// <summary>
    /// Whether the trail-imprint pipeline (<see cref="_portraitProg"/> on <c>Rgba8</c>/<c>DepthComponent32F</c>) has been warmed.
    /// </summary>
    bool _imprintPipelineWarmed;

    /// <summary>
    /// Compiles the trail-imprint pipeline (<see cref="RenderImprints"/>) ahead of the first walking character imprint.
    /// </summary>
    public void PrepareImprintPipeline()
    {
        if (_imprintPipelineWarmed) return;

        _imprintPipelineWarmed = true;
        var prog = _portraitProg ??= MakeColour(LightingMode.Full, Gpu.Shaders.DiscardNeedsLateDepth, feedback: false, worldOnly: false);
        Span<LegacyProgram.Attribute?> attributes = stackalloc LegacyProgram.Attribute?[16];
        GpuVertex.CharacterFormats().AsSpan().CopyTo(attributes);
        AddInstanceAttributes(attributes);
        var formats = new AttachmentFormats(InternalFormat.Rgba8, InternalFormat.DepthComponent32F, 1);
        var state = DrawState.Scene(formats) with { Cull = CullMode.None, ColourMask = DrawState.Rgba };
        Gpu.Pipelines.Get(state.Pipeline(prog.P, prog.Layout(attributes), PrimitiveType.Triangles, formats, "characters"));
    }

    #endregion

    #region Depth prepass

    /// <summary>
    /// The main view's colour pass draws a depth prepass first (docs/character-renderer.md "Depth prepass"): <see cref="CharacterShaders.Fragment"/>
    /// contains <c>discard</c> (and on Metal writes depth itself), which disables hardware Early-Z so overlapping body/armour layers and crowds behind
    /// the front character would all be shaded in full whenever the visibility buffer is off. Not for the depth, motion, id, hover or portrait passes.
    /// </summary>
    bool PrepassWanted => CharacterPrepass.Enabled && !_depthPass && !_motionPass && !_visibilityPass && _portraitLive < 0;

    /// <summary>
    /// The prepass's program (made when first used).
    /// </summary>
    ReflectedProgram PrepassProg() => _prepassProg ??= new ReflectedProgram(Gpu, _nativeFrame, CharacterShaders.Vertex(),
        CharacterShaders.PrepassFragment(), "characters prepass", CharacterShaders.InstanceLocation);

    /// <summary>
    /// The prepass's state: the colour pass's, its depth written, no colour.
    /// </summary>
    static DrawState PrepassState(DrawState colour) => colour with { ColourMask = ColorMask.None };

    /// <summary>
    /// The colour pass's state after the prepass: no depth written, and on Vulkan depth <see cref="DepthFunction.Equal"/> so hardware Early-Z rejects
    /// both occluded layers and front cut-out pixels discarded by the prepass (Metal keeps the scene compare as tested in docs/character-renderer.md).
    /// No bias: the two pipelines' depths are the same (an invariant position, <see cref="CharacterShaders.Vertex"/>, and the rasterizer's depth in
    /// both; a pull of 4 units with slope let a head through its helmet, the prepass's depth written by its fragment program let a near-clipped plate
    /// dither away, **Observed**).
    /// </summary>
    DrawState ShadedState(DrawState colour) => Gpu.Shaders.DiscardNeedsLateDepth
        ? colour with { DepthWrite = false }
        : colour with { DepthWrite = false, Compare = DepthFunction.Equal };

    #endregion

    /// <summary>
    /// The statistics of one draw: <paramref name="instances"/> of a level of <paramref name="indices"/> indices.
    /// </summary>
    void CountDraw(int indices, int level, int instances)
    {
        long triangles = (long)indices / 3 * instances;
        DrawCalls++;
        DrawnTriangles += triangles;
        LevelParts[Math.Min(level, 7)] += instances;
        LevelTriangles[Math.Min(level, 7)] += triangles;
    }

    /// <summary>
    /// 1. and 2. of a view gathered on its own: cull, choose each part's level and group the instances by (mesh part, level, sidedness), then lay out
    /// the instance rows. The world's views from the update's eye take the parts it placed and gather in parallel; a portrait (portraitLive, that one
    /// character, unculled) or another eye places its own.
    /// </summary>
    void Collect(ViewBatches vb, Vector3 eye, Vector3 origin, Vector4[] frustum, float lodFloor, float minRadius)
    {
        vb.Begin();
        bool placed = _portraitLive < 0 && _partStamp == _updateStamp && origin == _partOrigin && eye == origin && (_partMotion || !WithPrevious);
        if (placed)
        {
            CollectPlaced(vb, frustum, lodFloor, minRadius);
            return;
        }

        int start = _portraitLive >= 0 ? _portraitLive : 0, end = _portraitLive >= 0 ? _portraitLive + 1 : _liveCount;
        for (int i = start; i < end; i++)
        {
            ref var l = ref _live[i];
            if (_portraitLive < 0 && (l.PortraitOnly || !FrustumTests.SphereVisible(frustum, l.Centre, l.Radius)))
                continue;
            if (!_depthPass && _portraitLive < 0 && FogCull?.Hidden(l.Centre, l.Radius, FogVolumes.CullKind.Characters) == true)
                continue;
            vb.Characters++;
            CollectCharacter(vb, in l, eye, origin, lodFloor, minRadius);
        }

        if (vb.Active.Count == 0) return;
        AllocateRows(vb);
        var target = new Span<byte>(vb.Instances.Pointer, vb.Active.Sum(b => b.Count) * CharInstance.Size);
        foreach (var b in vb.Active)
            MemoryMarshal.AsBytes(b.Data.AsSpan(0, b.Count)).CopyTo(target[(b.Offset * CharInstance.Size)..]);
    }

    /// <summary>
    /// Cached world colour vertex layout used to warm prepass and colour pipelines for empty views (such as water reflections) under the cover.
    /// </summary>
    VertexLayout? _cachedColourLayout;

    /// <summary>
    /// The view from the parts <see cref="Update"/> placed: gathered in parallel chunks, then the slots and rows laid out and scattered.
    /// </summary>
    void CollectPlaced(ViewBatches vb, Vector4[] frustum, float lodFloor, float minRadius)
    {
        _oneView[0] = new GatherView { Frustum = frustum, LodFloor = lodFloor, MinRadius = minRadius, Batches = vb };
        Gather(_oneView, 1, _depthPass);
        _oneView[0] = default;
        AssignSlots(vb);
        if (vb.Active.Count == 0) return;
        AllocateRows(vb);
        OnJobs(vb.ChunkCount, _liveCount, c => Scatter(vb, c));
    }

    /// <summary>
    /// Whether a part of <paramref name="showing"/> shows with the character's weapons as drawn now (the preview studio's drawn weapon counts too,
    /// photo mode's hidden weapons too).
    /// </summary>
    static bool ShowsNow(PartShowing showing, in Live l)
    {
        bool drawn = l.WeaponDrawn || PreviewStudio.DrawnWeapon != 0;
        bool back = l.BackDrawn || PreviewStudio.DrawnWeapon == 2;
        return showing.With(drawn, l.RangedDrawn, l.Shots, back, l.WeaponsHidden);
    }

    /// <summary>
    /// Whether <paramref name="part"/> is drawn now (<see cref="ShowsNow"/>): not the hair or beard of a head the code mods' live layers hide and
    /// none shows (docs/characters.md "Hidden body regions"; a look that hides the head has none).
    /// </summary>
    static bool Shows(in PartRow part, in Live l) =>
        ShowsNow(part.Showing, in l) && !(part.Is(PartTraits.HeadHair) && (l.HiddenRegions & ~l.ShownRegions & BodyRegions.Head) != 0);

    /// <summary>
    /// The body's hidden regions as the w of its draw row's last-frame matrix and its traced job's matrix carry them: the mask's bits as a whole
    /// number (exact below 2^24; raw bits would be a subnormal float that flush-to-zero can drop), read back with <c>uint(w + 0.5)</c>; 0 for
    /// the other parts. The look's and the code mods' live layers', less what a layer shows (docs/characters.md "Hidden body regions").
    /// </summary>
    static float HiddenRegionsValue(in PartRow part, in Live l) => part.Is(PartTraits.Body) ? HiddenRegionsMask(in part, in l) : 0;

    /// <summary>
    /// The body's hidden regions as a mask (<see cref="HiddenRegionsValue"/>): the look's and the live layers', less what a layer shows.
    /// </summary>
    static uint HiddenRegionsMask(in PartRow part, in Live l) => (part.HiddenRegions | (uint)l.HiddenRegions) & ~(uint)l.ShownRegions;

    /// <summary>
    /// One character's shown parts placed relative to <paramref name="origin"/>, each part's level chosen and its instance added to the batches.
    /// </summary>
    void CollectCharacter(ViewBatches vb, in Live l, Vector3 eye, Vector3 origin, float lodFloor, float minRadius)
    {
        bool interior = _portraitLive < 0 && l.Interior;
        var world = Relative(l.World, origin);
        float worldScale = world.ScaleLength();
        foreach (ref readonly var part in l.Asset.Rows.AsSpan())
        {
            if (!Shows(in part, in l)) continue;

            var model = part.Shared ? world : _attach[l.AttachBase + part.Attach] * world;
            float modelScale = part.Shared ? worldScale : model.ScaleLength();
            if (_depthPass && part.Radius * modelScale < minRadius) continue;

            // The model is relative to the view's eye (above), so the LOD eye is too: with the world eye every part far from the origin took its last
            // level.
            var centre = Vector3.Transform(part.Centre, model);
            int level;
            if (!GeneratedLod)
                level = FileLevel(in part, MeshLod.Value(eye - origin, centre, part.FileRadius * modelScale));
            else
            {
                float value = MeshLod.Value(eye - origin, centre, part.Radius * modelScale,
                    (_depthPass ? LodBias * ShadowLodBias : LodBias) * LensLod);
                if (_depthPass)
                    value = Math.Max(part.Is(PartTraits.ShadowHair) ? value * CharacterContent.HairLodScale : value, lodFloor);
                level = GeneratedLevel(in part, value, _depthPass);
            }

            var instance = new CharInstance { Model = model };
            if (WithPrevious)
            {
                var previousWorld = Relative(l.State.PreviousWorld, origin);
                instance.PreviousModel = part.Shared ? previousWorld : l.State.PreviousAttach[part.Attach] * previousWorld;
            }

            Dress(in part, in l, interior, ref instance);
            _staleCheck?.Check(part.Part, Gpu.Frame.Number, _materialEpoch, _updateStamp, PassName(_depthPass, _motionPass));

            vb.Parts++;
            var groups = part.Mesh.Parts;
            for (int g = 0; g < groups.Count; g++)
            {
                if (GroupLevel(groups[g], level) is not int lv) continue;

                instance.MorphBase = MorphBaseOf(l.Asset, in part, g);
                var batch = vb.Get(BatchId(in part, groups[g], lv), this);
                if (batch.Count == 0) vb.Active.Add(batch);
                batch.Add(in instance);
            }
        }
    }

    /// <summary>
    /// Faithful: the file's own level for its distance_sphere value (its stored radius, bias 1), the shadow passes as the picture (docs/characters.md
    /// "LOD of character meshes").
    /// </summary>
    static int FileLevel(in PartRow part, float fileLod) =>
        part.FileDistances is { } fileLevels && MeshLod.Select(fileLevels, fileLod) is int f && f > 0 ? part.FileFirst + f - 1 : 0;

    /// <summary>
    /// The generated level for <paramref name="value"/>; in a shadow pass the body's shadow-only levels where it has them.
    /// </summary>
    static int GeneratedLevel(in PartRow part, float value, bool depth)
    {
        int level = MeshLod.Select(part.Mesh.Distances, value);
        if (depth && part.ShadowDistances is { } shadowLevels && MeshLod.Select(shadowLevels, value) is int s && s > 0)
            level = part.ShadowFirst + s - 1;
        return level;
    }

    /// <summary>
    /// The mesh group's level for <paramref name="level"/>: the nearest coarser-or-equal one it has indices for, null when it has none.
    /// </summary>
    static int? GroupLevel(GpuObjectPart gp, int level)
    {
        int lv = Math.Min(level, gp.Count.Length - 1);
        while (lv > 0 && gp.Count[lv] == 0) lv--;
        return gp.Count[lv] == 0 ? null : lv;
    }

    // ------------------------------------------------------------------ parts placed once a frame

    /// <summary>
    /// One part of a character in range as <see cref="Update"/> placed it, relative to its eye (<see cref="CharacterRenderer._partOrigin"/>): the
    /// colour, motion and shadow views are all drawn from that eye, so they share the draw row and the distance the levels are chosen by.
    /// </summary>
    struct PartFrame
    {
        /// <summary>
        /// The part's draw row. Its matrix, relative to the eye, and last frame's (with motion only) are there once it is placed; the rest from the
        /// first view that gathers the character (<see cref="Dress(ref Live)"/>).
        /// </summary>
        public CharInstance Instance;
        /// <summary>
        /// The model's largest axis scale.
        /// </summary>
        public float Scale;
        /// <summary>
        /// The LOD value at bias 1 (<see cref="MeshLod.Value"/>): by the bounds radius for the generated levels, by the file's radius for its own
        /// (<see cref="GeneratedLod"/>).
        /// </summary>
        public float Lod;
        /// <summary>
        /// Shown with the character's weapon state (<see cref="ShowsNow"/>) and not <see cref="PartTraits.Severed"/>; the rest is not set when not.
        /// </summary>
        public bool Shows;
    }

    /// <summary>
    /// The parts placed this update (by <see cref="Live.PartBase"/>), grown as needed.
    /// </summary>
    PartFrame[] _partFrames = new PartFrame[1024];
    /// <summary>
    /// The update the parts were placed in (-1: never); a view of another update or eye places them itself.
    /// </summary>
    long _partStamp = -1;
    /// <summary>
    /// The eye the parts were placed relative to.
    /// </summary>
    Vector3 _partOrigin;
    /// <summary>
    /// Whether last frame's matrices were placed too.
    /// </summary>
    bool _partMotion;

    /// <summary>
    /// Places <paramref name="l"/>'s parts for this update, once. Any thread, one at a time for a character.
    /// </summary>
    void Place(ref Live l)
    {
        if (l.Placed) return;

        PlaceParts(in l, _partOrigin, _partMotion);
        l.Placed = true;
    }

    /// <summary>
    /// Places <paramref name="l"/>'s parts relative to <paramref name="origin"/> (and last frame's too, for <paramref name="motion"/>). Any thread:
    /// writes its own entries only.
    /// </summary>
    void PlaceParts(in Live l, Vector3 origin, bool motion)
    {
        var world = Relative(l.World, origin);
        float worldScale = world.ScaleLength();
        var previousWorld = motion ? Relative(l.State.PreviousWorld, origin) : default;
        var rows = l.Asset.Rows;
        for (int p = 0; p < rows.Length; p++)
        {
            ref readonly var part = ref rows[p];
            ref var f = ref _partFrames[l.PartBase + p];
            f.Shows = !part.Is(PartTraits.Severed) && Shows(in part, in l);
            if (!f.Shows) continue;

            ref var model = ref f.Instance.Model;
            model = part.Shared ? world : _attach[l.AttachBase + part.Attach] * world;
            f.Scale = part.Shared ? worldScale : model.ScaleLength();
            var centre = Vector3.Transform(part.Centre, model);
            f.Lod = MeshLod.Value(Vector3.Zero, centre, (GeneratedLod ? part.Radius : part.FileRadius) * f.Scale);
            f.Instance.PreviousModel = !motion ? default
                : part.Shared ? previousWorld
                : l.State.PreviousAttach[part.Attach] * previousWorld;
        }
    }

    /// <summary>
    /// Completes the draw rows of <paramref name="l"/>'s placed parts, once an update: when the first view gathers it, as the materials' slots and
    /// the blood on its gear are only known once every character is posed. Any thread, one at a time for a character.
    /// </summary>
    void Dress(ref Live l)
    {
        if (l.Dressed) return;

        var rows = l.Asset.Rows;
        for (int p = 0; p < rows.Length; p++)
        {
            ref var f = ref _partFrames[l.PartBase + p];
            if (!f.Shows) continue;

            Dress(in rows[p], in l, l.Interior, ref f.Instance);
            _staleCheck?.Check(rows[p].Part, Gpu.Frame.Number, _materialEpoch, _updateStamp, PassName(_depthPass, _motionPass));
        }

        l.Dressed = true;
    }

    /// <summary>
    /// Completes a draw row that holds the part's matrices: the palette, material and flags, and what travels in the matrices' w (blood, a glow, a
    /// surface hook's value, the body's hidden regions).
    /// </summary>
    static void Dress(in PartRow part, in Live l, bool interior, ref CharInstance row)
    {
        row.BoneBase = (uint)l.BoneBase;
        row.Material = (uint)part.Material.Slot;
        row.Flags = (interior ? 1u : 0u) | l.Soak | part.Hidden;
        row.MorphBase = part.Is(PartTraits.Morphed) ? l.Asset.MorphBase : 0;

        if (part.Is(PartTraits.BodyBlood)) PutBlood(ref row.Model, l.Blood);
        else PutGearBlood(in part, in l, ref row);
        PutGlow(part.Part, in l, ref row);
        if (part.Is(PartTraits.Hooked)) PutSurfaceValue(part.Part, in l, ref row.PreviousModel);
        if (part.Is(PartTraits.Body)) row.PreviousModel.M44 = HiddenRegionsValue(in part, in l);
    }

    /// <summary>
    /// An instance as one chunk of characters gathered it.
    /// </summary>
    struct Gathered
    {
        /// <summary>
        /// The batch's id.
        /// </summary>
        public int Batch;
        /// <summary>
        /// Its place among the batch's instances (set in character order).
        /// </summary>
        public int Slot;
        /// <summary>
        /// The placed part (<see cref="_partFrames"/>) whose draw row it takes.
        /// </summary>
        public int Part;
        /// <summary>
        /// The mesh group's morph base (<see cref="MorphBaseOf"/>), which may differ from the part's.
        /// </summary>
        public uint MorphBase;
    }

    /// <summary>
    /// What one chunk of <see cref="ChunkCharacters"/> characters adds to a view, in order.
    /// </summary>
    sealed class Chunk
    {
        /// <summary>
        /// The gathered instances (the first <see cref="Count"/>), grown as needed.
        /// </summary>
        public Gathered[] Items = new Gathered[256];
        /// <summary>
        /// How many instances, characters and part instances the chunk gathered.
        /// </summary>
        public int Count, Characters, Parts;

        /// <summary>
        /// Appends the placed part <paramref name="part"/> to batch <paramref name="batch"/> (its slot is set later).
        /// </summary>
        public void Add(int batch, int part, uint morphBase)
        {
            if (Count == Items.Length) Array.Resize(ref Items, Count * 2);
            ref var g = ref Items[Count++];
            (g.Batch, g.Part, g.MorphBase) = (batch, part, morphBase);
        }
    }

    /// <summary>
    /// How many characters one chunk gathers.
    /// </summary>
    const int ChunkCharacters = 16;
    /// <summary>
    /// The least work, in characters times views, a loop wakes the render jobs for (<see cref="OnJobs"/>; engine choice, not measured): a
    /// shorter loop runs on the render thread, which would otherwise wait for every job thread it woke to be scheduled.
    /// </summary>
    const int JobWork = 64;
    /// <summary>
    /// A reposed character's share of <see cref="JobWork"/>: its pose against a held palette's copy (engine choice, not measured).
    /// </summary>
    const int ReposeWork = 8;

    /// <summary>
    /// The views' instances from the placed parts (<see cref="PartFrame"/>): chunks of characters in parallel, each character culled and its parts'
    /// levels chosen for every view in turn. Returns the number of chunks; the views' batches are filled by <see cref="AssignSlots"/>.
    /// </summary>
    int Gather(GatherView[] views, int viewCount, bool depth)
    {
        int count = (_liveCount + ChunkCharacters - 1) / ChunkCharacters;
        for (int k = 0; k < viewCount; k++)
        {
            var chunks = views[k].Batches.Chunks;
            while (chunks.Count < count) chunks.Add(new Chunk());
            views[k].Batches.ChunkCount = count;
        }
        OnJobs(count, _liveCount * viewCount, c => GatherChunk(c, views, viewCount, depth));
        return count;
    }

    /// <summary>
    /// Runs <paramref name="body"/> for 0 .. <paramref name="count"/> - 1 and returns when all are done: on the render jobs when the loop's
    /// <paramref name="work"/> (characters times views) reaches <see cref="JobWork"/>, else here. Render thread. Not the thread pool: on a busy
    /// machine its normal-priority threads are not scheduled and the render thread waits for the items they hold (<see cref="RenderJobs"/>).
    /// </summary>
    static void OnJobs(int count, int work, Action<int> body)
    {
        if (work >= JobWork)
        {
            RenderJobs.For(count, body);
            return;
        }

        for (int i = 0; i < count; i++) body(i);
    }

    /// <summary>
    /// Chunk <paramref name="c"/>'s characters (<see cref="ChunkCharacters"/> each) into each view's chunk: culled per view, then their parts.
    /// </summary>
    void GatherChunk(int c, GatherView[] views, int viewCount, bool depth)
    {
        int from = c * ChunkCharacters, to = Math.Min(_liveCount, (c + 1) * ChunkCharacters);
        for (int k = 0; k < viewCount; k++)
        {
            var chunk = views[k].Batches.Chunks[c];
            chunk.Count = chunk.Characters = chunk.Parts = 0;
        }

        float bias = (depth ? LodBias * ShadowLodBias : LodBias) * LensLod;
        for (int i = from; i < to; i++)
        {
            ref var l = ref _live[i];
            if (l.PortraitOnly) continue;
            uint seen = SeenBy(in l, c, views, viewCount, depth);
            if (seen == 0) continue;

            Place(ref l);
            Dress(ref l);
            var rows = l.Asset.Rows;
            for (int p = 0; p < rows.Length; p++)
                if (_partFrames[l.PartBase + p].Shows) GatherPart(l.Asset, in rows[p], l.PartBase + p, c, seen, views, viewCount, depth, bias);
        }
    }

    /// <summary>
    /// The views (a bit each) whose frustum holds the character and, outside the shadow passes, whose fog does not hide it; counted in their chunks.
    /// </summary>
    uint SeenBy(in Live l, int c, GatherView[] views, int viewCount, bool depth)
    {
        uint seen = 0;
        for (int k = 0; k < viewCount; k++)
        {
            if (!FrustumTests.SphereVisible(views[k].Frustum, l.Centre, l.Radius)) continue;
            if (!depth && FogCull?.Hidden(l.Centre, l.Radius, FogVolumes.CullKind.Characters) == true) continue;
            seen |= 1u << k;
            views[k].Batches.Chunks[c].Characters++;
        }
        return seen;
    }

    /// <summary>
    /// The placed part <paramref name="index"/>, <paramref name="part"/> of <paramref name="asset"/>, added to the chunk of every view in
    /// <paramref name="seen"/> at the level that view chooses.
    /// </summary>
    void GatherPart(CharacterAsset asset, in PartRow part, int index, int c, uint seen, GatherView[] views, int viewCount, bool depth, float bias)
    {
        ref readonly var f = ref _partFrames[index];
        float lod = f.Lod * bias;
        if (depth && part.Is(PartTraits.ShadowHair)) lod *= CharacterContent.HairLodScale;

        var groups = part.Mesh.Parts;
        for (int k = 0; k < viewCount; k++)
        {
            if ((seen & 1u << k) == 0) continue;
            ref readonly var v = ref views[k];
            if (depth && part.Radius * f.Scale < v.MinRadius) continue;

            int level = !GeneratedLod ? FileLevel(in part, f.Lod) : GeneratedLevel(in part, depth ? Math.Max(lod, v.LodFloor) : lod, depth);
            var chunk = v.Batches.Chunks[c];
            chunk.Parts++;
            for (int g = 0; g < groups.Count; g++)
                if (GroupLevel(groups[g], level) is int lv) chunk.Add(BatchId(in part, groups[g], lv), index, MorphBaseOf(asset, in part, g));
        }
    }

    /// <summary>
    /// The shader <c>MorphBase</c> for submesh <paramref name="group"/> of <paramref name="part"/> on <paramref name="asset"/>: its GPU bulge delta
    /// base (bit 31 set) when bulged, otherwise the asset's face morph base when morphed, else 0.
    /// </summary>
    static uint MorphBaseOf(CharacterAsset asset, in PartRow part, int group)
    {
        if (asset.ActiveBulges is not null && part.Part.BulgeBases is { } bulges && (uint)group < (uint)bulges.Length) return bulges[group];

        return part.Is(PartTraits.Morphed) ? asset.MorphBase : 0u;
    }

    /// <summary>
    /// The draw's name in <see cref="StaleMaterialCheck"/>'s log line.
    /// </summary>
    string PassName(bool depth, bool motion) => _portraitLive >= 0 ? "portrait" : depth ? "shadow" : motion ? "motion" : "colour";

    /// <summary>
    /// Gives each gathered instance of <paramref name="vb"/> its place in its batch in character order (the order one thread adds them in), and the
    /// batches their counts.
    /// </summary>
    void AssignSlots(ViewBatches vb)
    {
        for (int c = 0; c < vb.ChunkCount; c++)
        {
            var chunk = vb.Chunks[c];
            vb.Characters += chunk.Characters;
            vb.Parts += chunk.Parts;
            for (int k = 0; k < chunk.Count; k++)
            {
                ref var g = ref chunk.Items[k];
                var batch = vb.Get(g.Batch, this);
                if (batch.Count == 0) vb.Active.Add(batch);
                g.Slot = batch.Count++;
            }
        }
    }

    /// <summary>
    /// The view's instance rows: its batches ordered (single-sided first, then the double-sided: the cull mode changes once) and laid out one after
    /// another in the frame's constants (the draws reach a batch by firstInstance).
    /// </summary>
    void AllocateRows(ViewBatches vb)
    {
        var active = vb.Active;
        active.Sort((a, b) => a.DoubleSided.CompareTo(b.DoubleSided));
        int total = 0;
        foreach (var b in active)
        {
            b.Offset = total;
            total += b.Count;
        }

        // 256-byte aligned: CharacterVisibility binds the rows as a storage buffer (minStorageBufferOffsetAlignment is at most 256 in Vulkan).
        vb.Instances = Gpu.Frame.AllocateConstants((ulong)Math.Max(total, 1) * CharInstance.Size, 256);
    }

    /// <summary>
    /// The batch id of <paramref name="part"/>'s mesh group <paramref name="group"/> at level <paramref name="lv"/>, noted when the blended pass
    /// draws it again (any thread).
    /// </summary>
    int BatchId(in PartRow part, GpuObjectPart group, int lv)
    {
        int id = BatchId(group, lv, part.Is(PartTraits.TwoSided));
        if (part.Is(PartTraits.Blended)) NoteSeeThrough(id);
        return id;
    }

    /// <summary>
    /// The batch id of <paramref name="group"/> at level <paramref name="lv"/>: the one it keeps (<see cref="GpuObjectPart.CharacterBatches"/>), else
    /// made or found under the lock (any thread).
    /// </summary>
    int BatchId(GpuObjectPart group, int lv, bool twoSided)
    {
        int slot = lv * 2 + (twoSided ? 1 : 0);
        if (group.CharacterBatches is { } kept && kept[slot] > 0) return kept[slot] - 1;

        lock (_batchIds)
        {
            var key = (group, lv, twoSided);
            if (!_batchIds.TryGetValue(key, out int id))
            {
                _batchIds[key] = id = _batchKeys.Count;
                _batchKeys.Add(key);
            }

            (group.CharacterBatches ??= new int[group.Count.Length * 2])[slot] = id + 1;
            return id;
        }
    }

    /// <summary>
    /// Writes chunk <paramref name="c"/>'s gathered instances into the view's instance rows, each at its batch's offset plus its place (any thread).
    /// </summary>
    void Scatter(ViewBatches vb, int c)
    {
        var chunk = vb.Chunks[c];
        var byId = vb.ById;
        var rows = (CharInstance*)vb.Instances.Pointer;
        foreach (ref readonly var g in chunk.Items.AsSpan(0, chunk.Count))
        {
            var row = rows + byId[g.Batch]!.Offset + g.Slot;
            *row = _partFrames[g.Part].Instance;
            row->MorphBase = g.MorphBase;
        }
    }

    /// <summary>
    /// <paramref name="worldView"/> for positions relative to its eye (the vertex program adds it back for the shading): skinned in world floats, an
    /// animated vertex far from the origin (the Hub, tens of thousands of units out) rounds to a different step every frame and the character visibly
    /// jiggles. The view-projections are the caller's rotation-only ones when it has them: <see cref="FromOrigin"/> can cancel the eye's coordinates
    /// exactly, but not the rounding already in a matrix built with them (about 0.004 units at 50000, a different error every frame: 0.3 px at the
    /// closest zoom, and as much noise in the velocity).
    /// </summary>
    static ViewConstants FromEye(in ViewConstants worldView, Matrix4x4? relative, Matrix4x4? previousRelative)
    {
        var view = worldView;
        view.ViewProjection = relative ?? FromOrigin(worldView.Eye, worldView.ViewProjection);
        view.PreviousViewProjection = previousRelative ?? FromOrigin(worldView.Eye, worldView.PreviousViewProjection);
        return view;
    }

    /// <summary>
    /// <paramref name="world"/> with <paramref name="origin"/> taken off its translation.
    /// </summary>
    static Matrix4x4 Relative(Matrix4x4 world, Vector3 origin)
    {
        world.Translation -= origin;
        return world;
    }

    /// <summary>
    /// <paramref name="m"/> (world to clip) for positions relative to <paramref name="origin"/>: translation(origin) × m, in double so the origin's
    /// large coordinates cancel exactly.
    /// </summary>
    static Matrix4x4 FromOrigin(Vector3 origin, in Matrix4x4 m)
    {
        double x = origin.X, y = origin.Y, z = origin.Z;
        var r = m;
        r.M41 = (float)(x * m.M11 + y * m.M21 + z * m.M31 + m.M41);
        r.M42 = (float)(x * m.M12 + y * m.M22 + z * m.M32 + m.M42);
        r.M43 = (float)(x * m.M13 + y * m.M23 + z * m.M33 + m.M43);
        r.M44 = (float)(x * m.M14 + y * m.M24 + z * m.M34 + m.M44);
        return r;
    }

    /// <summary>
    /// Each part's native state for the motion program, made on first use.
    /// </summary>
    readonly Dictionary<GpuObjectPart, MotionHolder> _motionNatives = [];
    /// <summary>
    /// A box for a part's motion native state, so it can be returned by reference.
    /// </summary>
    sealed class MotionHolder
    {
        /// <summary>
        /// The part's native state for the motion program.
        /// </summary>
        public ObjectNativeMesh Native;
    }

    /// <summary>
    /// The motion program's native state of <paramref name="part"/> by reference, its holder made on first use.
    /// </summary>
    ref ObjectNativeMesh MotionNative(GpuObjectPart part)
    {
        if (!_motionNatives.TryGetValue(part, out var h)) _motionNatives[part] = h = new MotionHolder();
        return ref h.Native;
    }

    /// <summary>
    /// A part's native state for <paramref name="p"/>, made on first use: the vertex layout (the per-instance rows at 7 to 10 and the data at 11 are
    /// bound once per segment).
    /// </summary>
    static void Current(ref ObjectNativeMesh n, GpuObjectPart part, ReflectedProgram p)
    {
        if (n.Layout is not null) return;
        Span<LegacyProgram.Attribute?> attributes = stackalloc LegacyProgram.Attribute?[16];
        part.Attributes.AsSpan().CopyTo(attributes);
        AddInstanceAttributes(attributes);
        n.Layout = p.Layout(attributes);
        n.Vertices = p.Buffers(attributes, p.Own);
        n.Elements = new GpuBufferBinding(part.Indices.Handle, 0, part.Indices.Size);
        n.SegA = n.SegB = 0;
        n.PipeA = n.PipeB = null;
    }

    /// <summary>
    /// The per-instance attributes: the matrix's four rows, the data word and the previous frame's four rows.
    /// </summary>
    static void AddInstanceAttributes(Span<LegacyProgram.Attribute?> attributes)
    {
        for (int a = 0; a < 4; a++)
            attributes[CharacterShaders.InstanceLocation + a] = new LegacyProgram.Attribute(default, InternalFormat.Rgba32F, CharInstance.Size, true);
        attributes[CharacterShaders.DataLocation] = new LegacyProgram.Attribute(default, InternalFormat.Rgba32Ui, CharInstance.Size, true);
        for (int a = 0; a < 4; a++)
            attributes[CharacterShaders.PreviousLocation + a] = new LegacyProgram.Attribute(default, InternalFormat.Rgba32F, CharInstance.Size, true);
    }

    /// <summary>
    /// A part a code mod's surface hook runs on gets that mod's value for the wearer's slot (<see cref="SurfaceValues"/>, zero when none) in the
    /// w of last frame's matrix rows, which the motion vectors do not read.
    /// </summary>
    static void PutSurfaceValue(AssetPart part, in Live l, ref Matrix4x4 previous)
    {
        Vector4 v = default;
        AttachSlot? slot = part.IsBody ? null : part.Slot;
        if (l.Surface is { } values && slot is { } s) values.TryGetValue((part.Material.SurfaceHook - 1, s), out v);
        (previous.M14, previous.M24, previous.M34, previous.M44) = (v.X, v.Y, v.Z, v.W);
    }

    /// <summary>
    /// Puts the body's blood amounts in the w of the matrix's four rows (the vertex program reads only their xyz): two parts a float, part 2j in
    /// the low byte and part 2j + 1 in the next of row j's w, as an exact integer (CharacterShaders: <c>vBloodAmount</c>).
    /// </summary>
    static void PutBlood(ref Matrix4x4 m, ulong blood)
    {
        if (blood == 0) return;

        static float Pair(ulong b, int j) => (float)((b >> (16 * j)) & 0xFFFF);
        m.M14 = Pair(blood, 0);
        m.M24 = Pair(blood, 1);
        m.M34 = Pair(blood, 2);
        m.M44 = Pair(blood, 3);
    }

    /// <summary>
    /// The pool of draw jobs, each returned after recording.
    /// </summary>
    readonly JobPool<DrawJob> _drawJobs = new();

    /// <summary>
    /// One characters segment as prepared (<see cref="DrawView"/>): recorded on any thread.
    /// </summary>
    sealed class DrawJob : RecordJob
    {
        /// <summary>
        /// One instanced draw of a batch.
        /// </summary>
        public struct Draw
        {
            /// <summary>
            /// The pipeline it is drawn with.
            /// </summary>
            public GpuPipeline Pipeline;
            /// <summary>
            /// The part's vertex buffers.
            /// </summary>
            public GpuBufferBinding[] Vertices;
            /// <summary>
            /// The index buffer at the level's first index.
            /// </summary>
            public GpuBufferBinding Elements;
            /// <summary>
            /// The level's index count, the batch's instance count and its first instance among the rows.
            /// </summary>
            public uint IndexCount, Instances, FirstInstance;
            /// <summary>
            /// Drawn without back-face culling.
            /// </summary>
            public bool TwoSided;
        }

        /// <summary>
        /// The renderer whose pool the job returns to.
        /// </summary>
        public CharacterRenderer Owner = null!;
        /// <summary>
        /// The pass targets (viewport and scissor).
        /// </summary>
        public PassTargets Targets = null!;
        /// <summary>
        /// The pass's depth, bias and raster state.
        /// </summary>
        public DrawState State = null!;
        /// <summary>
        /// The pass's program.
        /// </summary>
        public GpuProgram Program = default;
        /// <summary>
        /// The native frame sets of the segment.
        /// </summary>
        public FrameBinding Frame;
        /// <summary>
        /// Set-2 GPU texture mip feedback descriptor set when recording with a feedback colour program (default/null otherwise).
        /// </summary>
        public GpuSet FeedbackSet;
        /// <summary>
        /// The face culling of single-sided draws (none for the depth passes).
        /// </summary>
        public CullMode Cull;
        /// <summary>
        /// The instance row bindings, one per 16-byte column of an instance, all bound in every pass (<see cref="CharacterShaders.InstanceRows"/>).
        /// </summary>
        public readonly GpuBufferBinding[] Rows = new GpuBufferBinding[CharacterShaders.InstanceRows];
        /// <summary>
        /// The push constants: the motion depth, the fill light and the skin table.
        /// </summary>
        public CharacterPush Push;
        /// <summary>
        /// The draws (the first <see cref="Count"/>), grown as needed.
        /// </summary>
        public Draw[] Draws = new Draw[64];
        /// <summary>
        /// How many draws are recorded.
        /// </summary>
        public int Count;
        /// <inheritdoc/>
        public override int Size => Count;

        public override void Record(IGpuCommandList cmd)
        {
            var (targets, state) = (Targets, State);
            cmd.SetViewport(targets.Viewport);
            cmd.SetScissor(targets.Scissor);
            cmd.SetDepth(state.DepthTest, state.DepthWrite, state.Compare);
            cmd.SetDepthBias(state.BiasEnable, state.BiasConstant, state.BiasSlope);
            NativeFrame.Record(cmd, Program, in Frame);
            if (!FeedbackSet.IsNull) cmd.BindSets(Program, 2, [FeedbackSet], []);
            cmd.BindVertexBuffers(CharacterShaders.InstanceLocation, Rows);
            var push = Push;
            cmd.PushConstants(Program, GpuStage.Vertex | GpuStage.Fragment, in push);
            bool? twoSided = null;
            for (int i = 0; i < Count; i++)
            {
                ref readonly var d = ref Draws[i];
                if (twoSided != d.TwoSided)
                {
                    cmd.SetRaster(d.TwoSided ? CullMode.None : Cull, state.Front);
                    twoSided = d.TwoSided;
                }
                cmd.BindPipeline(d.Pipeline);
                cmd.BindVertexBuffers(0, d.Vertices);
                cmd.BindIndexBuffer(d.Elements, IndexKind.U32);
                cmd.DrawIndexed(d.IndexCount, d.Instances, 0, 0, d.FirstInstance);
            }
        }

        public override void Release()
        {
            Array.Clear(Draws, 0, Count);
            Count = 0;
            FeedbackSet = default;
            Owner._drawJobs.Return(this);
        }
    }
}

/// <summary>
/// Helpers on <see cref="Matrix4x4"/> for the characters' drawing.
/// </summary>
static class MatrixExtensions
{
    /// <summary>
    /// The largest axis scale of a transform's upper 3x3 (a bounding radius through it).
    /// </summary>
    public static float ScaleLength(this in Matrix4x4 m) =>
        MathF.Sqrt(Math.Max(new Vector3(m.M11, m.M12, m.M13).LengthSquared(),
            Math.Max(new Vector3(m.M21, m.M22, m.M23).LengthSquared(), new Vector3(m.M31, m.M32, m.M33).LengthSquared())));
}