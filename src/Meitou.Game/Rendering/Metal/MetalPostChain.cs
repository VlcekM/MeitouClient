#if MEITOU_METAL
using System.Diagnostics;
using System.Numerics;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Metal;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Particles;
using Meitou.Game.Rendering.Post;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// Metal's slice of the shared post-chain seam: <see cref="PostComposite"/> (exposure, tone map, grade, fog volumes, SSAO, shafts,
/// FXAA, heat haze) and <see cref="PostTaa"/> (velocity, MetalFX or TAA). <see cref="WorldFrame.Draw"/> drives it like Vulkan's
/// <see cref="PostProcess"/>; the scene colour is the chain's own target, while Metal's frame owns the depth, albedo and backbuffer.
/// </summary>
sealed class MetalPostChain : IWorldPostChain, IDisposable
{
    /// <summary>
    /// Diagnostic A/B for TAA's particle coverage: MEITOU_METAL_NO_PARTICLE_COVERAGE=1 leaves the particle
    /// colour draw in place but stops it invalidating TAA's motion alpha. MetalFX never receives particle coverage.
    /// </summary>
    static readonly bool ParticleCoverageEnabled =
        Environment.GetEnvironmentVariable("MEITOU_METAL_NO_PARTICLE_COVERAGE") is not ("1" or "true");

    /// <summary>
    /// The Metal context the passes record through.
    /// </summary>
    readonly MetalContext _ctx;
    /// <summary>
    /// The shared composite slice: exposure, tone map, grade, fog volumes, SSAO, shafts, FXAA, heat haze and the particle passes.
    /// </summary>
    readonly PostComposite _composite;
    /// <summary>
    /// The shared temporal slice: velocity, then MetalFX or TAA.
    /// </summary>
    readonly PostTaa _taa;
    /// <summary>
    /// The depth of field, made the first time it runs (docs/render-post.md "Depth of field").
    /// </summary>
    DepthOfField? _depthOfField;
    /// <summary>
    /// The fire's light for the composite (<see cref="MetalFireLight"/>).
    /// </summary>
    readonly MetalFireLight _fireLight;
    /// <summary>
    /// The post options the chain reads.
    /// </summary>
    readonly PostOptions _options;
    /// <summary>
    /// Whether TAA (and MetalFX) is off this frame.
    /// </summary>
    readonly Func<bool> _noTaa;
    /// <summary>
    /// Whether a temporal reconstruction runs.
    /// </summary>
    readonly Func<bool> _temporal;
    /// <summary>
    /// The scene projection's jitter in pixels for a frame number, scene width and display width.
    /// </summary>
    readonly Func<long, int, int, Vector2> _jitter;
    /// <summary>
    /// The clock the exposure adaptation's time step is read from.
    /// </summary>
    readonly Stopwatch _adaptationClock = Stopwatch.StartNew();

    /// <summary>
    /// The scene colour target (RGBA16F, the scene size); null before the first frame.
    /// </summary>
    GpuTexture? _sceneColour;
    /// <summary>
    /// The display size of the current frame.
    /// </summary>
    int _displayWidth, _displayHeight;
    /// <summary>
    /// The number of frames begun.
    /// </summary>
    long _frame;
    /// <summary>
    /// The adaptation clock's time at the last <see cref="DeltaSeconds"/>.
    /// </summary>
    double _lastAdaptation;
    /// <summary>
    /// The low-resolution particle targets at 1/2 and 1/4 size.
    /// </summary>
    readonly LowTarget[] _lowTargets = [new(2), new(4)];

    /// <summary>
    /// The main camera's eye.
    /// </summary>
    Vector3 _eye;
    /// <summary>
    /// The main camera's view matrix.
    /// </summary>
    Matrix4x4 _view;
    /// <summary>
    /// The scene's field of view (radians), aspect ratio and near and far planes.
    /// </summary>
    float _fov = Data.World.KenshiCamera.FieldOfView, _aspect = 1, _nearPlane = 1, _farPlane = 1000;
    /// <summary>
    /// Whether <see cref="RunFogVolumes"/> asked for the fog volumes, until <see cref="ApplySsao"/> draws them.
    /// </summary>
    bool _volumesPending;
    /// <summary>
    /// Whether <see cref="BeginScene"/> ran this frame: a frame that drew no scene gets no vignette or film grain.
    /// </summary>
    bool _haveScene;

    /// <summary>
    /// One low-resolution particle size: its accumulation and depth targets, drawn against each block's nearest and farthest depth.
    /// </summary>
    sealed class LowTarget(int divisor)
    {
        /// <summary>
        /// The size divisor (2 or 4).
        /// </summary>
        public readonly int Divisor = divisor;
        /// <summary>
        /// The draw tested against each block's nearest depth, and the one tested against its farthest.
        /// </summary>
        public GpuTexture? Accum, Depth, AccumFar, DepthFar;
        /// <summary>
        /// The pass targets of the near and far draws, cleared at the pass start.
        /// </summary>
        public PassTargets Targets = null!, TargetsFar = null!;
        /// <summary>
        /// Whether the particles were drawn into the targets this frame (only then is their coverage added for TAA).
        /// </summary>
        public bool Drawn;
    }

    /// <summary>
    /// The low-resolution targets for <paramref name="divisor"/>: 1/4 for 4 and over, else 1/2.
    /// </summary>
    LowTarget LowFor(int divisor) => divisor >= 4 ? _lowTargets[1] : _lowTargets[0];

    /// <summary>
    /// A chain over the shared slices; the frame's jitter, TAA and temporal switches come from the callers.
    /// </summary>
    public MetalPostChain(MetalContext ctx, PostComposite composite, PostTaa taa, PostOptions options, Func<bool> noTaa, Func<bool> temporal,
        Func<long, int, int, Vector2> jitter)
    {
        this._ctx = ctx;
        this._composite = composite;
        this._taa = taa;
        this._options = options;
        this._noTaa = noTaa;
        this._temporal = temporal;
        this._jitter = jitter;
        _fireLight = new MetalFireLight(ctx);
        CharactersDrawn = true;
    }

    /// <summary>
    /// The Metal context.
    /// </summary>
    public IGpuContext Context => _ctx;
    /// <summary>
    /// The post options the chain reads.
    /// </summary>
    public PostOptions Options => _options;
    /// <summary>
    /// The frame's particles (their coverage goes into TAA's motion alpha).
    /// </summary>
    public ParticleRenderer? Particles { get; set; }
    /// <summary>
    /// The finished picture target; set in <see cref="Begin"/> to <see cref="TargetOverride"/> when present, else <see cref="MetalContext.Picture"/>.
    /// </summary>
    public GpuTexture? Target { get; set; }
    /// <summary>
    /// Optional offscreen target that <see cref="Begin"/> keeps in <see cref="Target"/> instead of <see cref="MetalContext.Picture"/> (used by
    /// supersampled and tiled screenshots).
    /// </summary>
    internal GpuTexture? TargetOverride { get; set; }
    /// <summary>
    /// The scene colour with Metal's own depth and albedo targets.
    /// </summary>
    public PassTargets SceneTargets { get; private set; } = null!;
    /// <summary>
    /// The scene colour and depth, without the albedo attachment.
    /// </summary>
    public PassTargets SceneTargetsForParticles { get; private set; } = null!;
    /// <summary>
    /// The scene colour target; throws outside a frame.
    /// </summary>
    public GpuTexture SceneColour => _sceneColour ?? throw new InvalidOperationException("no Metal post frame is open");
    /// <summary>
    /// The context's depth target.
    /// </summary>
    public GpuTexture SceneDepth => _ctx.Depth;

    /// <summary>
    /// The terrain's resolved colour's own targets (made the first frame that asks; <see cref="TerrainResolveTargets"/>).
    /// </summary>
    MetalTerrainResolve? _terrainResolve;

    /// <summary>
    /// Nothing: Metal records no aliasing barrier for a target it makes, so <see cref="TerrainResolveTargets"/> makes them inside the scene's pass.
    /// </summary>
    public void MakeTerrainResolveTargets(bool relief)
    {
    }

    /// <summary>
    /// The terrain's resolved colour's targets (docs/render-terrain.md "Resolved colour"): the prepass's own and the relief pass's, the scene's colour
    /// targets for the colour pass. Off with <c>MEITOU_TERRAIN_RESOLVE=0</c> (<see cref="Post.PostProcess.TerrainResolve"/>), or outside a frame.
    /// </summary>
    public bool TerrainResolveTargets(bool relief, out PassTargets prepass, out PassTargets colour, out PassTargets? reliefTargets,
        out TerrainResolveIndices inputs)
    {
        (prepass, colour, reliefTargets, inputs) = (null!, null!, null, default);
        if (!Post.PostProcess.TerrainResolve || _sceneColour is null) return false;

        _terrainResolve ??= new MetalTerrainResolve(_ctx);
        _terrainResolve.Targets(SceneTargets, _ctx.Depth, relief, out prepass, out colour, out reliefTargets, out inputs);
        return true;
    }

    /// <summary>
    /// The scene colour's width (0 before the first frame).
    /// </summary>
    public int RenderWidth => _sceneColour?.Desc.Width ?? 0;
    /// <summary>
    /// The scene colour's height (0 before the first frame).
    /// </summary>
    public int RenderHeight => _sceneColour?.Desc.Height ?? 0;
    /// <summary>
    /// The scene projection's jitter in pixels this frame.
    /// </summary>
    public Vector2 JitterPixels { get; private set; }
    /// <summary>
    /// Whether a temporal reconstruction runs.
    /// </summary>
    public bool Temporal => _temporal();
    /// <summary>
    /// Warm-up frames needed after a history reset for temporal accumulation to settle before capturing an offscreen screenshot or tile.
    /// </summary>
    public int WarmupFrames => Temporal ? Math.Max(32, 2 * Jitter.PhaseCount(Math.Max(_ctx.SceneWidth, 1), Math.Max(_displayWidth, 1))) : 0;
    /// <summary>
    /// Still frames snap adaptation and weather timers.
    /// </summary>
    public bool InstantAdaptation { get; set; } = true;
    /// <summary>
    /// The GI resolve divisor of the render size (0: off, the lit fragments read the probes themselves). Set before <see cref="Begin"/>.
    /// </summary>
    public int GiResolve { get; set; }

    /// <summary>
    /// Whether the probes light the world: false, the scene targets serve the traced sun and lamps alone and <see cref="RunGiResolve"/> does not run.
    /// </summary>
    public bool GiShade { get; set; } = true;

    /// <summary>
    /// The sky's exposure band; cleared at each <see cref="Begin"/>.
    /// </summary>
    public (float Min, float Max)? AutoExposure { get; set; }

    /// <summary>
    /// Adaptive exposure's scale and floor (<see cref="IWorldPostChain.ShadeExposure"/>).
    /// </summary>
    public (float Scale, float Floor) ShadeExposure { get; set; }
    /// <summary>
    /// The water plane the fog volumes and SSAO reconstruct against (null: no water); cleared at each <see cref="Begin"/>.
    /// </summary>
    public float? WaterHeight { get; set; }
    /// <summary>
    /// Whether the scene drew characters (the SSAO character mask); true at each <see cref="Begin"/>.
    /// </summary>
    public bool CharactersDrawn { get; set; }
    /// <summary>
    /// The heat haze's amount (the composite's).
    /// </summary>
    public float HeatHazeAmount
    {
        get => _composite.HeatHazeAmount;
        set => _composite.HeatHazeAmount = value;
    }

    /// <summary>
    /// The heat haze's animation hour (the composite's).
    /// </summary>
    public double HeatHazeHours
    {
        get => _composite.HeatHazeHours;
        set => _composite.HeatHazeHours = value;
    }
    /// <summary>
    /// The heat haze's far clip (the composite's).
    /// </summary>
    public float HeatHazeFarClip
    {
        get => _composite.HeatHazeFarClip;
        set => _composite.HeatHazeFarClip = value;
    }
    /// <summary>
    /// Whether big weather particles draw into low-resolution targets (the options' switch).
    /// </summary>
    public bool LowResParticles => Options.LowResParticles;

    /// <summary>
    /// Moving geometry's own motion over the camera's (TAA's hook).
    /// </summary>
    public Action<MotionTargets>? ObjectMotion
    {
        get => _taa.ObjectMotion;
        set => _taa.ObjectMotion = value;
    }

    /// <summary>
    /// Begins a frame: remakes the scene colour at a new scene size, sets the scene targets, the jitter and the mip bias (only while temporal), and
    /// clears the per-frame inputs.
    /// </summary>
    public void Begin(int width, int height)
    {
        _displayWidth = Math.Max(width, 1);
        _displayHeight = Math.Max(height, 1);
        int sceneWidth = Math.Max(_ctx.SceneWidth, 1), sceneHeight = Math.Max(_ctx.SceneHeight, 1);
        if (_sceneColour is null || _sceneColour.Desc.Width != sceneWidth || _sceneColour.Desc.Height != sceneHeight)
        {
            _sceneColour?.Dispose();
            _sceneColour = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, sceneWidth, sceneHeight,
                Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "scene colour"));
        }

        // The scene targets are Metal's own depth and albedo (the GI resolve is off, but the lit programs always write albedo).
        var lamps = (_linearLight ??= new LinearLightPass(_ctx)).Light(sceneWidth, sceneHeight, read: GiResolve > 0);
        SceneTargets = PassTargets.Of(_sceneColour, _ctx.Depth, _ctx.Albedo, EnsureTracedTerm(sceneWidth, sceneHeight)).WithLampLight(lamps);

        // The full-size particles draw after the GI resolve and were built without the albedo attachment on Metal.
        SceneTargetsForParticles = PassTargets.Of(_sceneColour, _ctx.Depth);
        Target = TargetOverride ?? _ctx.Picture;
        foreach (var low in _lowTargets) low.Drawn = false;
        _tracedSunRan = false;
        _frame++;
        JitterPixels = _jitter(_frame, sceneWidth, _displayWidth);

        // As the old Metal loop: mip bias only while a temporal reconstruction runs; spatial and native sample at full detail.
        _ctx.LodBias = Temporal ? MathF.Log2(sceneWidth / (float)_displayWidth) - 0.5f : 0f;
        AutoExposure = null;
        WaterHeight = null;
        _ctx.StoreSurface = GiResolve > 0 || SsrSurfaces;
        _giResolved = false;
        _reflected = false;
        CharactersDrawn = true;
        _haveScene = false;
    }

    /// <summary>
    /// The main camera for the exposure, fog volumes, shafts and reprojection (<paramref name="eyeResidual"/>: unused here).
    /// </summary>
    public void SetCamera(Vector3 eye, Matrix4x4 view, float fieldOfView, float aspect, Vector3 eyeResidual = default)
    {
        this._eye = eye;
        this._view = view;
        _fov = fieldOfView;
        this._aspect = aspect;
    }

    /// <summary>
    /// The scene's projection; the scene targets (one depth, ctx.Depth) are set by Begin.
    /// </summary>
    public void BeginScene(float near, float far, float fieldOfView, float aspect)
    {
        _nearPlane = near;
        _farPlane = far;
        _fov = fieldOfView;
        this._aspect = aspect;
        _haveScene = true;
    }

    /// <summary>
    /// The targets unchanged: Metal has no fog shading rate.
    /// </summary>
    public PassTargets WithShadingRate(PassTargets targets) => targets;

    /// <summary>
    /// None: Metal has no depth pyramid for the foliage cull.
    /// </summary>
    public OcclusionView OcclusionFor(Vector3 eye) => default;

    #region GI resolve

    /// <summary>
    /// The GI resolve's passes (made on first use) and whether it ran this frame.
    /// </summary>
    Gi.MetalGiResolve? _giResolve;

    /// <summary>
    /// See <see cref="_giResolve"/>.
    /// </summary>
    bool _giResolved;

    /// <summary>
    /// The probes the GI resolve's radiance cache traces with (null: no GI).
    /// </summary>
    internal Gi.MetalProbeGi? Probes { get; set; }

    /// <summary>
    /// Swaps the sky's ambient for the probes' light on the surfaces that wrote their surface (docs/render-gi.md "Resolve"), once a frame: after the
    /// scene, or over the opaque scene before the water copies it (<paramref name="early"/>).
    /// </summary>
    public void RunGiResolve(bool early = false)
    {
        if (_giResolved || GiResolve <= 0 || !GiShade || _sceneColour is null || !_haveScene) return;

        _giResolved = true;
        _giResolve ??= new Gi.MetalGiResolve(_ctx);
        var view = new Gi.MetalGiResolve.View(_eye, _view, _fov, _aspect, _nearPlane, _farPlane, JitterPixels);
        var cache = Options.GiCaching ? RunGiCache(view) : null;
        _giResolve.Run(_sceneColour, _ctx.Depth, _ctx.Albedo, view, GiResolve, Options.GiRelocating, cache);
    }

    /// <summary>
    /// The radiance cache for this frame's resolve (the <c>gihybrid</c> switch's <c>cache</c> part): its gathered light, or null.
    /// </summary>
    GpuTexture? RunGiCache(in Gi.MetalGiResolve.View view)
    {
        if (Probes is not { } probes || _sceneColour is null) return null;

        var cacheView = Gi.MetalGiResolve.CacheView(view, _sceneColour.Desc.Width, _sceneColour.Desc.Height, GiResolve);
        return probes.Cache?.Run(_ctx.Depth, _ctx.Albedo, cacheView, Options.GiRelocating, Options.GiCloudShadowing, TracedSunMap);
    }

    #endregion

    #region Traced sun

    /// <summary>
    /// This frame's sun is traced (set before <see cref="Begin"/>; needs <see cref="GiResolve"/>): the scene targets carry the sun term's target.
    /// </summary>
    public bool TracedSun { get; set; }

    /// <summary>
    /// This frame's traced sun map lookup once <c>TracedSunVolume</c> has run, else null.
    /// </summary>
    public Shadows.ShadowPass.SunMapLookup? TracedSunMap { get; set; }

    /// <summary>
    /// <c>--debug-shadows 4</c>: the traced share and the rays' mask drawn over the scene (<see cref="Gi.TracedSunShaders.Debug"/>).
    /// </summary>
    public bool TracedDebug { get; set; }

    /// <summary>
    /// The sun term the lit fragments write while the sun is traced (RGBA32F: the alpha packs three levels, <see cref="Gi.MetalGiResolve"/>'s
    /// shaders read it back), made on the first frame that wants it.
    /// </summary>
    GpuTexture? _tracedTerm;

    /// <summary>
    /// The traced sun's add pass and its samplers (made on first use).
    /// </summary>
    (Gi.MetalGiResolve.Pass Pass, SamplerSlot Term, SamplerSlot Mask)? _tracedAdd;

    /// <summary>
    /// The traced sun's debug view (<c>--debug-shadows 4</c>) and its samplers (made on first use).
    /// </summary>
    (Gi.MetalGiResolve.Pass Pass, SamplerSlot Term, SamplerSlot Mask)? _tracedDebug;

    /// <summary>
    /// The traced sun over the opaque scene (docs/render-shadows.md "Traced sun"): the rays and the penumbra filter over the scene's depth, surface
    /// and sun term, then term x mask x the haze's multiplier added. <paramref name="sceneToEye"/>: NDC to the position relative to the eye.
    /// </summary>
    internal void RunTracedSun(Gi.MetalGiScene scene, Matrix4x4 sceneToEye, Vector3 toSun)
    {
        if (_tracedTerm is not { } term || _sceneColour is null || !TracedSun || GiResolve <= 0) return;

        // The kernels compute NDC with row 0 at the bottom (Vulkan's targets); Metal's row 0 is the top: y turned round before the inverse.
        var inverse = Matrix4x4.CreateScale(1, -1, 1) * sceneToEye;
        int width = _sceneColour.Desc.Width, height = _sceneColour.Desc.Height;
        float pixelSlope = 2 * MathF.Tan(_fov * 0.5f) / height;
        var sun = ((Gi.MetalProbeGi)Probes!).Sun;
        sun.Run(scene, _ctx.Depth, _ctx.Albedo, term, inverse, _eye, toSun, pixelSlope);
        if (sun.Filtered is null) return;

        _giResolve ??= new Gi.MetalGiResolve(_ctx);
        var view = new Gi.MetalGiResolve.View(_eye, _view, _fov, _aspect, _nearPlane, _farPlane, JitterPixels);
        var cmd = (MetalCommandList)_ctx.BeginNative("traced sun add");
        DrawTracedSun(cmd);
        _tracedSunRan = true;
        if (TracedDebug)
        {
            var dbg = _tracedDebug ??= MakeTracedDebug(_giResolve);
            _giResolve.SetView(dbg.Pass, _ctx.Depth, _ctx.Albedo, view, width, height, 1);
            dbg.Pass.P.Bind(dbg.Term, new SampledTexture(_giResolve.Point, term.View()));
            dbg.Pass.P.Bind(dbg.Mask, new SampledTexture(_giResolve.Point, sun.Mask!.View()));
            _giResolve.Fullscreen(cmd, dbg.Pass.P, _sceneColour, blend: false, load: true);
        }
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// Whether the traced sun was added to the scene this frame (<see cref="RunTracedSun"/>).
    /// </summary>
    bool _tracedSunRan;

    /// <summary>
    /// The sun the rays let through (term x mask x the haze's multiplier) added over the scene colour.
    /// </summary>
    void DrawTracedSun(MetalCommandList cmd)
    {
        var sun = ((Gi.MetalProbeGi)Probes!).Sun;
        if (_tracedTerm is not { } term || sun.Filtered is not { } filtered || _sceneColour is null) return;

        var resolve = _giResolve ??= new Gi.MetalGiResolve(_ctx);
        var add = _tracedAdd ??= MakeTracedAdd(resolve);
        var view = new Gi.MetalGiResolve.View(_eye, _view, _fov, _aspect, _nearPlane, _farPlane, JitterPixels);
        resolve.SetView(add.Pass, _ctx.Depth, _ctx.Albedo, view, _sceneColour.Desc.Width, _sceneColour.Desc.Height, 1);
        add.Pass.P.Bind(add.Term, new SampledTexture(resolve.Point, term.View()));
        add.Pass.P.Bind(add.Mask, new SampledTexture(resolve.Point, filtered.View()));
        add.Pass.P.ApplyGlobals();
        resolve.Fullscreen(cmd, add.Pass.P, _sceneColour, blend: true, load: true);
    }

    /// <summary>
    /// GTAO's apply pass keeping the traced sun out of the occlusion and its slots (made on first use).
    /// </summary>
    (Gi.MetalGiResolve.Pass Pass, SamplerSlot Ao, SamplerSlot Term, SamplerSlot Mask, UniformHandle AoSize, UniformHandle Curve)? _gtaoTraced;

    /// <summary>
    /// <see cref="Post.GtaoShaders.ApplyTracedSun"/>'s blend: <c>sun * (1 - v) + scene * v</c> over red, green and blue.
    /// </summary>
    static readonly BlendState AoKeepSun = new(true, BlendingFactor.One, BlendingFactor.SrcAlpha);

    /// <summary>
    /// GTAO keeps the sun out of its occlusion (docs/render-post.md "GTAO"): while the sun was traced this frame, the occlusion <paramref name="ao"/>
    /// multiplied onto the scene with the traced sun kept out of it in one pass, <c>(scene - sun) * v + sun</c> (Vulkan's
    /// <c>DrawGtaoApplyTraced</c>); false while the sun stays in the colour (the plain multiply then).
    /// </summary>
    bool ApplyOcclusionKeepingSun(IGpuCommandList cmd, GpuTexture ao)
    {
        if (!_tracedSunRan || Probes is not Gi.MetalProbeGi probes || _tracedTerm is not { } term
            || probes.Sun.Filtered is not { } filtered || _sceneColour is not { } scene)
            return false;

        var resolve = _giResolve ??= new Gi.MetalGiResolve(_ctx);
        var a = _gtaoTraced ??= MakeGtaoTraced(resolve);
        var view = new Gi.MetalGiResolve.View(_eye, _view, _fov, _aspect, _nearPlane, _farPlane, JitterPixels);
        int width = scene.Desc.Width, height = scene.Desc.Height;
        resolve.SetView(a.Pass, _ctx.Depth, _ctx.Albedo, view, width, height, 1);
        a.Pass.P.Bind(a.Ao, new SampledTexture(resolve.Point, ao.View()));
        a.Pass.P.Bind(a.Term, new SampledTexture(resolve.Point, term.View()));
        a.Pass.P.Bind(a.Mask, new SampledTexture(resolve.Point, filtered.View()));
        a.Pass.P.Set(a.AoSize, (float)ao.Desc.Width, (float)ao.Desc.Height);

        // A half-size texel's gather read the depth texel past its centre (GtaoShaders' floor): a quarter of that texel, as the plain apply.
        float shift = ao.Desc.Width < width ? 0.25f : 0f;
        a.Pass.P.Set(a.Curve, PostOptions.GtaoPower, PostOptions.GtaoStrength, 0f, shift);
        a.Pass.P.ApplyGlobals();
        resolve.Fullscreen((MetalCommandList)cmd, a.Pass.P, scene, AoKeepSun, load: true);
        return true;
    }

    /// <summary>
    /// <see cref="Post.GtaoShaders.ApplyTracedSun"/> and its slots.
    /// </summary>
    static (Gi.MetalGiResolve.Pass, SamplerSlot, SamplerSlot, SamplerSlot, UniformHandle, UniformHandle) MakeGtaoTraced(Gi.MetalGiResolve resolve)
    {
        var pass = resolve.Program(Post.GtaoShaders.ApplyTracedSun, "metal gtao apply traced");
        var p = pass.P;
        return (pass, p.Sampler("uAo"), p.Sampler("uTerm"), p.Sampler("uMask"), p.Uniform("uAoSize"), p.Uniform("uCurve"));
    }

    /// <summary>
    /// The sun term's target at the scene's size, while the sun is traced and the resolve runs (else null).
    /// </summary>
    GpuTexture? EnsureTracedTerm(int width, int height)
    {
        if (!TracedSun || GiResolve <= 0) return null;
        if (_tracedTerm is { } made && made.Desc.Width == width && made.Desc.Height == height) return made;

        _tracedTerm?.Dispose();
        _tracedTerm = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba32F, width, height, Use: TextureUse.ColourTarget | TextureUse.Sampled,
            Name: "traced sun term"));
        return _tracedTerm;
    }

    /// <summary>
    /// The traced sun's add pass (<see cref="Gi.TracedSunShaders.Add"/>) and its samplers.
    /// </summary>
    static (Gi.MetalGiResolve.Pass, SamplerSlot, SamplerSlot) MakeTracedAdd(Gi.MetalGiResolve resolve)
    {
        var pass = resolve.Program(Rendering.Gi.TracedSunShaders.Add, "metal traced sun add");
        return (pass, pass.P.Sampler("uTerm"), pass.P.Sampler("uMask"));
    }

    /// <summary>
    /// The traced sun's debug view (<see cref="Gi.TracedSunShaders.Debug"/>) and its samplers.
    /// </summary>
    static (Gi.MetalGiResolve.Pass, SamplerSlot, SamplerSlot) MakeTracedDebug(Gi.MetalGiResolve resolve)
    {
        var pass = resolve.Program(Rendering.Gi.TracedSunShaders.Debug, "metal traced sun debug");
        return (pass, pass.P.Sampler("uTerm"), pass.P.Sampler("uMask"));
    }

    #endregion

    #region Lamp shadows

    /// <summary>
    /// The lamps' traced shadows (made on first use) and their apply and floor passes.
    /// </summary>
    Gi.MetalLampShadows? _lampShadows;

    /// <summary>
    /// See <see cref="_lampShadows"/>.
    /// </summary>
    (Gi.MetalGiResolve.Pass Pass, SamplerSlot Lost, SamplerSlot Total, SamplerSlot Total1, SamplerSlot Specular,
        UniformHandle SpecularOn, UniformHandle LampLinear)? _lampApply;

    /// <summary>
    /// The floor pass after a take-back (made on first use), shared with the characters' light apply.
    /// </summary>
    Gi.MetalGiResolve.Pass? _lampFloor;

    /// <summary>
    /// The scene minus the source, red, green and blue (what occluded lamps gave is taken back); then the larger of the two (no pixel below black).
    /// </summary>
    static readonly BlendState LampTakeBack = new(true, BlendingFactor.One, BlendingFactor.One, BlendOperation.ReverseSubtract),
        LampFloor = new(true, BlendingFactor.One, BlendingFactor.One, BlendOperation.Max);

    /// <summary>
    /// Linear lighting's lamps (docs/render-lights.md "Linear lighting"): their light target (while linear lighting is on) and the scene's copy.
    /// </summary>
    LinearLightPass? _linearLight;

    /// <summary>
    /// Linear lighting's merge (<see cref="LinearLightPass.Merge"/>) and its samplers, made on first use.
    /// </summary>
    (Gi.MetalGiResolve.Pass Pass, SamplerSlot Scene, SamplerSlot Lamps)? _linearMerge;

    /// <summary>
    /// The merge written over the scene's red, green and blue as it is.
    /// </summary>
    static readonly BlendState LinearReplace = new(true, BlendingFactor.One, BlendingFactor.Zero);

    /// <summary>
    /// The lamps' traced shadows after the GI resolve (docs/render-lights.md "Traced lamp shadows"): what occluded lamps gave a surface is taken back
    /// off the scene.
    /// </summary>
    internal void RunLampShadows(Gi.MetalGiScene scene, Objects.WorldLamps lamps, Matrix4x4 sceneToEye, uint skinTable)
    {
        if (!Options.LampShadows || GiResolve <= 0 || _sceneColour is null || !_haveScene) return;
        if (scene.Top is null || lamps.Grid.W <= 0) return;

        int width = _sceneColour.Desc.Width, height = _sceneColour.Desc.Height;
        float tanY = MathF.Tan(_fov * 0.5f);
        var rot = _view with { M41 = 0, M42 = 0, M43 = 0 };
        var view = new Gi.MetalLampShadows.View(new Vector3(rot.M11, rot.M21, rot.M31), new Vector3(rot.M12, rot.M22, rot.M32),
            ViewWindow.BackFor(rot, _fov, _aspect), _eye, new Vector2(_nearPlane, _farPlane), ViewWindow.Tan(tanY * _aspect, tanY), width, height,
            2 * tanY / height);
        var inverse = Matrix4x4.CreateScale(1, -1, 1) * sceneToEye;
        _lampShadows ??= new Gi.MetalLampShadows(_ctx, Probes!.Sun);
        _lampShadows.Run(scene, lamps, _ctx.Depth, _ctx.Albedo, view, inverse, skinTable);
        if (_lampShadows.Result is { } result)
            ApplyLampShadows(result.Filtered, result.Total, result.Total1, width, height);
    }

    /// <summary>
    /// The filtered lost light times the albedo and the haze off the scene (<see cref="Rendering.Gi.LampShadowShaders.Apply"/>), then the floor.
    /// </summary>
    void ApplyLampShadows(GpuTexture filtered, GpuTexture total, GpuTexture total1, int width, int height)
    {
        _giResolve ??= new Gi.MetalGiResolve(_ctx);
        var resolve = _giResolve;
        var a = _lampApply ??= MakeLampApply(resolve);
        var view = new Gi.MetalGiResolve.View(_eye, _view, _fov, _aspect, _nearPlane, _farPlane, JitterPixels);
        resolve.SetView(a.Pass, _ctx.Depth, _ctx.Albedo, view, width, height, 1);
        var term = TracedSun ? _tracedTerm : null;   // its alpha: the lamps' highlights a fragment took
        foreach (var (slot, texture) in (ReadOnlySpan<(SamplerSlot, GpuTexture)>)[(a.Lost, filtered), (a.Total, total), (a.Total1, total1),
            (a.Specular, term ?? total)])
        {
            a.Pass.P.Bind(slot, new SampledTexture(resolve.Point, texture.View()));
        }

        a.Pass.P.Set(a.SpecularOn, term is not null ? 1f : 0f);

        // Linear lighting's lamps written apart: the lost light comes off their own light, unhazed.
        var apart = LampsApart;
        a.Pass.P.Set(a.LampLinear, apart is not null ? Sky.LightModel.LampResponse : 0f);
        a.Pass.P.ApplyGlobals();
        var target = apart ?? _sceneColour!;
        var cmd = (MetalCommandList)_ctx.BeginNative("lamp shadows apply");
        resolve.Fullscreen(cmd, a.Pass.P, target, LampTakeBack, load: true);
        if (apart is null)
        {
            var floor = _lampFloor ??= resolve.Program(Rendering.Gi.LampShadowShaders.Floor, "metal lamp shadow floor");
            resolve.Fullscreen(cmd, floor.P, target, LampFloor, load: true);
        }
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// Linear lighting's lamps written apart this frame: their light target, else null.
    /// </summary>
    GpuTexture? LampsApart => _linearLight?.Apart;

    /// <summary>
    /// See <see cref="IWorldPostChain.RunLinearLight"/>.
    /// </summary>
    public void RunLinearLight()
    {
        if (LampsApart is not { } light || _sceneColour is not { } scene || !_haveScene) return;

        _giResolve ??= new Gi.MetalGiResolve(_ctx);
        var resolve = _giResolve;
        var m = _linearMerge ??= MakeLinearMerge(resolve);
        int width = scene.Desc.Width, height = scene.Desc.Height;
        var view = new Gi.MetalGiResolve.View(_eye, _view, _fov, _aspect, _nearPlane, _farPlane, JitterPixels);
        resolve.SetView(m.Pass, _ctx.Depth, _ctx.Albedo, view, width, height, 1);

        var cmd = (MetalCommandList)_ctx.BeginNative("linear lamps");
        var copy = _linearLight!.Copy(cmd, scene);
        m.Pass.P.Bind(m.Scene, new SampledTexture(resolve.Point, copy.View()));
        m.Pass.P.Bind(m.Lamps, new SampledTexture(resolve.Point, light.View()));
        m.Pass.P.ApplyGlobals();   // the haze
        resolve.Fullscreen(cmd, m.Pass.P, scene, LinearReplace, load: true);
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// Linear lighting's merge pass and its samplers.
    /// </summary>
    static (Gi.MetalGiResolve.Pass, SamplerSlot, SamplerSlot) MakeLinearMerge(Gi.MetalGiResolve resolve)
    {
        var pass = resolve.Program(LinearLightPass.Merge, "metal linear lamps");
        return (pass, pass.P.Sampler("uScene"), pass.P.Sampler("uLamps"));
    }

    /// <summary>
    /// The lamp shadows' apply pass and its handles.
    /// </summary>
    static (Gi.MetalGiResolve.Pass, SamplerSlot, SamplerSlot, SamplerSlot, SamplerSlot, UniformHandle, UniformHandle) MakeLampApply(
        Gi.MetalGiResolve resolve)
    {
        var pass = resolve.Program(Rendering.Gi.LampShadowShaders.Apply, "metal lamp shadows");
        var p = pass.P;
        return (pass, p.Sampler("uLost"), p.Sampler("uTotal"), p.Sampler("uTotal1"), p.Sampler("uSpecular"),
            p.Uniform("uSpecularOn"), p.Uniform("uLampLinear"));
    }

    #endregion

    #region Reflections

    /// <summary>
    /// The reflections (made on first use).
    /// </summary>
    Gi.MetalReflections? _reflections;

    /// <summary>
    /// Whether this frame's reflections ran (<see cref="RunReflections"/> once a frame).
    /// </summary>
    bool _reflected;

    /// <summary>
    /// See <see cref="IWorldPostChain.SsrSurfaces"/>.
    /// </summary>
    public bool SsrSurfaces { get; set; }

    /// <summary>
    /// The reflections over the scene (docs/render-gi.md "Reflections"), once a frame, after the GI resolve and the lamps' and characters' passes and
    /// before the shafts, the fog volumes and the occlusion (<see cref="ApplySsao"/>): at the resolve's size, half without it; the rays while the
    /// probes traced this frame.
    /// </summary>
    void RunReflections()
    {
        if (_reflected || !SsrSurfaces || _sceneColour is null || !_haveScene) return;

        _reflected = true;
        int width = _sceneColour.Desc.Width, height = _sceneColour.Desc.Height;
        _giResolve ??= new Gi.MetalGiResolve(_ctx);
        _reflections ??= new Gi.MetalReflections(_ctx);
        if (Probes is { } probes) _screenRays ??= new Gi.MetalScreenRays(_ctx, probes);
        var view = new Gi.MetalGiResolve.View(_eye, _view, _fov, _aspect, _nearPlane, _farPlane, JitterPixels);
        var resolved = GiResolve > 0 && _giResolved ? _giResolve.Results : null;
        var frame = new Gi.MetalReflections.Frame(_sceneColour, _ctx.Depth, _ctx.Albedo, view, ScreenRayView(width, height),
            GiResolve > 0 ? GiResolve : 2, resolved);
        _reflections.Run(_giResolve, _screenRays, frame);
    }

    #endregion

    #region Characters' gathered light

    /// <summary>
    /// The characters' gather (made on first use) and its apply pass.
    /// </summary>
    Gi.MetalScreenRays? _screenRays;

    /// <summary>
    /// See <see cref="_screenRays"/>.
    /// </summary>
    (Gi.MetalGiResolve.Pass Pass, SamplerSlot Traced, UniformHandle Strength, SamplerSlot Term, UniformHandle TermOn)? _characterApply;

    /// <summary>
    /// The characters' gathered light runs this frame: its switch and the GI resolve, as on Vulkan.
    /// </summary>
    public bool CharacterOcclusionWanted => Options.CharacterOcclusion && GiResolve > 0 && GiShade;

    /// <summary>
    /// The characters' indirect light gathered by rays (docs/render-gi.md "Characters"), after the lamps' shadows: the gather, then the ambient light
    /// the fragments took swapped for it (<see cref="Rendering.Gi.CharacterOcclusionPass.Apply"/>) and the floor.
    /// </summary>
    internal void RunCharacterOcclusion(Gi.MetalProbeGi probes)
    {
        if (!CharacterOcclusionWanted || _sceneColour is null || !_haveScene || probes.Scene.CharactersShown == 0) return;

        int width = _sceneColour.Desc.Width, height = _sceneColour.Desc.Height;
        _screenRays ??= new Gi.MetalScreenRays(_ctx, probes);
        if (_screenRays.GatherCharacters(_ctx.Depth, _ctx.Albedo, ScreenRayView(width, height), Options is { Ssao: true, Gtao: true }) is { } gathered)
            ApplyCharacterLight(gathered, width, height);
    }

    /// <summary>
    /// The camera as the screen's ray kernels read it. They rebuild a ray from a pixel's row with ndc y = -1 at row 0: Metal's row 0 is the top, so
    /// the up axis is turned round.
    /// </summary>
    Gi.MetalScreenRays.View ScreenRayView(int width, int height)
    {
        float tanY = MathF.Tan(_fov * 0.5f);
        var rot = _view with { M41 = 0, M42 = 0, M43 = 0 };
        return new Gi.MetalScreenRays.View(_eye, new Vector3(rot.M11, rot.M21, rot.M31), -new Vector3(rot.M12, rot.M22, rot.M32),
            ViewWindow.DepthBack(rot, tanY * _aspect, tanY, JitterPixels, width, height), ViewWindow.Tan(tanY * _aspect, tanY),
            new Vector2(_nearPlane, _farPlane), width, height);
    }

    /// <summary>
    /// The gathered light over the characters' pixels (the scene minus the apply's difference), then the floor; the sun's term gives the share of
    /// the sky the fragment took beside its diffuse light while the sun is traced.
    /// </summary>
    void ApplyCharacterLight(GpuTexture gathered, int width, int height)
    {
        _giResolve ??= new Gi.MetalGiResolve(_ctx);
        var resolve = _giResolve;
        var a = _characterApply ??= MakeCharacterApply(resolve);
        var view = new Gi.MetalGiResolve.View(_eye, _view, _fov, _aspect, _nearPlane, _farPlane, JitterPixels);
        resolve.SetView(a.Pass, _ctx.Depth, _ctx.Albedo, view, width, height, 1);
        a.Pass.P.Bind(a.Traced, new SampledTexture(resolve.Point, gathered.View()));
        a.Pass.P.Set(a.Strength, PostOptions.CharacterOcclusionStrength);

        var term = TracedSun ? _tracedTerm : null;
        a.Pass.P.Bind(a.Term, new SampledTexture(resolve.Point, (term ?? gathered).View()));
        a.Pass.P.Set(a.TermOn, term is not null ? 1f : 0f);
        a.Pass.P.ApplyGlobals();   // the probes, the sky's ambient and the haze

        var floor = _lampFloor ??= resolve.Program(Rendering.Gi.LampShadowShaders.Floor, "metal lamp shadow floor");
        var cmd = (MetalCommandList)_ctx.BeginNative("character light apply");
        resolve.Fullscreen(cmd, a.Pass.P, _sceneColour!, LampTakeBack, load: true);
        resolve.Fullscreen(cmd, floor.P, _sceneColour!, LampFloor, load: true);
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// The characters' apply pass and its handles.
    /// </summary>
    static (Gi.MetalGiResolve.Pass, SamplerSlot, UniformHandle, SamplerSlot, UniformHandle) MakeCharacterApply(Gi.MetalGiResolve resolve)
    {
        var pass = resolve.Program(Rendering.Gi.CharacterOcclusionPass.Apply, "metal character light");
        var p = pass.P;
        return (pass, p.Sampler("uTraced"), p.Uniform("uTracedStrength"), p.Sampler("uTerm"), p.Uniform("uTermOn"));
    }

    #endregion

    /// <summary>
    /// Composites this frame's volumetric clouds in front of distant opaque geometry that reaches into or above the cloud slab.
    /// </summary>
    public void RunCloudComposite(Sky.CloudVolume? clouds)
    {
        if (clouds is not { } c || c.Image.IsNull || _sceneColour is null || !_haveScene) return;

        var cmd = (MetalCommandList)_ctx.BeginNative("post cloud composite");
        _composite.RunCloudComposite(cmd, _sceneColour, _ctx.Depth, Inputs, c);
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// Darkens the haze where the sun is shadowed along the view (the composite's light shafts).
    /// </summary>
    public void RunLightShafts(float darkening, float far, float groundY, float airByTime = 1)
    {
        if (_sceneColour is null) return;
        var cmd = (MetalCommandList)_ctx.BeginNative("post shafts");
        _composite.RunLightShafts(cmd, _sceneColour, _ctx.Depth, Inputs, Options, darkening, far, groundY, airByTime, Temporal);
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// Marks the fog volumes for <see cref="ApplySsao"/>.
    /// </summary>
    public void RunFogVolumes(bool volumes) => _volumesPending = volumes;

    /// <summary>
    /// Vulkan's fog shading-rate image has no Metal equivalent: fog, shafts and the scene render at full rate. This is a
    /// performance difference, not a missing visual pass (MEP-1 decided not to expose a no-op FogRate setting on Metal).
    /// </summary>
    public void BuildShadingRate(Vector3 eye) { }

    /// <summary>
    /// The reflections first (<see cref="RunReflections"/>), then the pending light shafts and fog volumes and the occlusion (SSAO, or GTAO while
    /// <c>gtao</c> is on) applied to the scene colour, when any is on.
    /// </summary>
    public void ApplySsao()
    {
        RunReflections();
        if (_sceneColour is null || (!_volumesPending && !Options.Ssao && !_composite.ShaftsPending)) return;
        var cmd = (MetalCommandList)_ctx.BeginNative("post scene effects");
        _composite.ApplyScene(cmd, _sceneColour, _ctx.Depth, Inputs, _volumesPending, Options.Ssao, Options.ContactParams, GtaoFrame);
        _ctx.EndNative(cmd);
        _volumesPending = false;
    }

    /// <summary>
    /// GTAO's march this frame (null: the SSAO): the quality's slices, steps and size, the noise moving over the frames with a temporal resolve to
    /// average them (a still pattern without one: moving noise would shimmer), and the surface target's normals and albedos while the GI resolve
    /// writes them.
    /// </summary>
    Post.CompositeGtao.Frame? GtaoFrame
    {
        get
        {
            if (!Options.Gtao) return null;

            float noise = Temporal ? _frame % 64 * 5.588238f : 0f;
            var surface = GiResolve > 0 ? _ctx.Albedo : null;
            Func<IGpuCommandList, GpuTexture, bool>? keepingSun = _tracedSunRan && Probes is Gi.MetalProbeGi { Sun.Filtered: not null }
                && _tracedTerm is not null
                ? ApplyOcclusionKeepingSun
                : null;
            return new Post.CompositeGtao.Frame(Options.GtaoSlices, Options.GtaoSteps, Options.GtaoFullSize, noise, surface, keepingSun);
        }
    }

    /// <summary>
    /// The render size in pixels of one world unit at distance 1 while the low-resolution particles are on; else 0.
    /// </summary>
    public float ParticlePixelsPerUnit(float projectionM22) =>
        LowResParticles ? projectionM22 * (_sceneColour?.Desc.Height ?? 0) * 0.5f : 0f;

    /// <summary>
    /// The low-resolution pass's near-depth targets for <paramref name="divisor"/>.
    /// </summary>
    public PassTargets ParticleTargets(int divisor) => LowFor(divisor).Targets;
    /// <summary>
    /// The low-resolution pass's far-depth targets for <paramref name="divisor"/>.
    /// </summary>
    public PassTargets? ParticleTargetsFar(int divisor) => LowFor(divisor).TargetsFar;

    /// <summary>
    /// Makes the low-resolution targets at the size for <paramref name="divisor"/>, writes each block's nearest and farthest scene depth into them,
    /// and sets their cleared pass targets.
    /// </summary>
    public void BeginParticlesLow(int divisor)
    {
        if (_sceneColour is null) return;
        var low = LowFor(divisor);
        int div = low.Divisor;
        int w = Math.Max((_sceneColour.Desc.Width + div - 1) / div, 1);
        int h = Math.Max((_sceneColour.Desc.Height + div - 1) / div, 1);
        if (low.Accum is null || low.Accum.Desc.Width != w || low.Accum.Desc.Height != h)
        {
            low.Accum?.Dispose();
            low.Depth?.Dispose();
            low.AccumFar?.Dispose();
            low.DepthFar?.Dispose();
            low.Accum = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, w, h,
                Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: $"post particle accumulation 1/{div}"));
            low.Depth = _ctx.CreateTexture(new TextureDesc(InternalFormat.DepthComponent24, w, h,
                Use: TextureUse.DepthTarget | TextureUse.Sampled, Name: $"post particle depth 1/{div}"));
            low.AccumFar = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, w, h,
                Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: $"post particle accumulation far 1/{div}"));
            low.DepthFar = _ctx.CreateTexture(new TextureDesc(InternalFormat.DepthComponent24, w, h,
                Use: TextureUse.DepthTarget | TextureUse.Sampled, Name: $"post particle depth far 1/{div}"));
        }

        // Twice: each block's nearest depth, then its farthest; the particles are drawn against each (ParticleTargetsFar) and the composite takes
        // each pixel's own surface from either (PostProcessShaders.ParticleUpsample).
        var depthCmd = (MetalCommandList)_ctx.BeginNative("post particle depth");
        _composite.ParticleDepth(depthCmd, _ctx.Depth, low.Depth!, _sceneColour.Desc.Width, _sceneColour.Desc.Height, div, low.Accum, layer: 1,
            near: _nearPlane, far: _farPlane);
        _composite.ParticleDepth(depthCmd, _ctx.Depth, low.DepthFar!, _sceneColour.Desc.Width, _sceneColour.Desc.Height, div, low.AccumFar, layer: 2,
            near: _nearPlane, far: _farPlane);
        _ctx.EndNative(depthCmd);
        low.Drawn = false;
        var targets = PassTargets.Of(low.Accum, low.Depth);
        low.Targets = targets with { Colour = targets.Colour with { Load = LoadOp.Clear, Clear = default } };
        var far = PassTargets.Of(low.AccumFar!, low.DepthFar);
        low.TargetsFar = far with { Colour = far.Colour with { Load = LoadOp.Clear, Clear = default } };
    }

    /// <summary>
    /// Composites the low-resolution particles into the scene colour.
    /// </summary>
    public void CompositeParticlesLow(int divisor)
    {
        if (_sceneColour is null) return;
        var low = LowFor(divisor);
        var cmd = (MetalCommandList)_ctx.BeginNative("post particle composite");
        _composite.ParticleComposite(cmd, low.Accum!, low.Depth!, low.AccumFar!, low.DepthFar!, _ctx.Depth, _sceneColour, low.Divisor, _nearPlane,
            _farPlane);
        _ctx.EndNative(cmd);
        low.Drawn = true;
    }

    /// <summary>
    /// Nothing on Metal.
    /// </summary>
    public void MarkParticleDraws() { }
    /// <summary>
    /// Nothing on Metal.
    /// </summary>
    public void MarkParticles() { }

    /// <summary>
    /// Forgets the temporal upscaler's history (MetalFX / TAA and previous camera): the next frame starts afresh.
    /// </summary>
    public void ResetHistory() => _taa.ResetHistory();

    /// <summary>
    /// Pins the adapted exposure on GPU for the next <paramref name="frames"/> frames (<see cref="PostComposite.HoldExposure"/>).
    /// </summary>
    public void HoldExposure(int frames) => _composite.HoldExposure(frames);

    /// <summary>
    /// Runs TAA (unless it is off), the depth of field when it is on, then the composite into <see cref="Target"/>.
    /// </summary>
    public void End()
    {
        if (_sceneColour is null) throw new InvalidOperationException("no Metal post frame is open");
        var target = Target ?? _ctx.Picture;
        GpuTexture resolved = _sceneColour;
        SetFireLight(_sceneColour);
        if (!_noTaa())
        {
            _taa.Particles = Particles;
            _taa.ParticleCoverage = ParticleCoverageEnabled ? DrawParticleCoverage : null;
            var taaCmd = (MetalCommandList)_ctx.BeginNative("post taa");
            resolved = _taa.Draw(taaCmd, _sceneColour, _ctx.Depth, _eye, _view, _fov, _aspect, _nearPlane, _farPlane, JitterPixels,
                _displayWidth, _displayHeight, DeltaSeconds(), WaterHeight);
            _ctx.EndNative(taaCmd);
            if (_taa.ExternalRan) DrawLateStreaks(resolved);
        }
        resolved = RunDepthOfField(resolved);
        var cmd = (MetalCommandList)_ctx.BeginNative("post composite");
        _composite.Draw(cmd, resolved, _ctx.Depth, target, Options, AutoExposure ?? (0f, 0f), Inputs, temporal: !_noTaa(),
            shade: ShadeExposure);
        _ctx.EndNative(cmd);
        _ctx.LodBias = 0f;
    }

    /// <summary>
    /// Draws the frame's fire light and hands it to the composite with the jitter it was drawn with, before TAA resolves the scene.
    /// </summary>
    void SetFireLight(GpuTexture scene)
    {
        var (width, height) = (scene.Desc.Width, scene.Desc.Height);
        var light = _fireLight.Run(Particles, Options, _haveScene, width, height);
        _composite.FireLight = light is null ? null : (light, new Vector2(JitterPixels.X / width, JitterPixels.Y / height));
    }

    /// <summary>
    /// The picture through the lens, or <paramref name="picture"/> when the depth of field does not run: it is off, or the camera is not one of the
    /// camera effects' (the free and the cinematic cameras, the strategy camera by the player's choice), or the view is a tile of a screenshot.
    /// It comes after the upscaler and before the exposure's measure, as on Vulkan.
    /// </summary>
    GpuTexture RunDepthOfField(GpuTexture picture)
    {
        if (!Options.DepthOfFieldOn || !Options.CameraEffectsAllowed || !ViewWindow.Current.IsWhole) return picture;

        _depthOfField ??= new DepthOfField(_ctx);
        var cmd = (MetalCommandList)_ctx.BeginNative("post dof");
        var camera = new DepthOfField.Camera(_fov, _nearPlane, _farPlane, JitterPixels);
        var result = _depthOfField.Run(cmd, picture, _ctx.Depth, Options, camera);
        _ctx.EndNative(cmd);

        return result;
    }

    /// <summary>
    /// Whether the particles' streaks (sparks, rain, bolt tracers) are drawn over MetalFX's output instead of the scene it upscales
    /// (<see cref="ParticleRenderer.StreaksAfterUpscale"/>, docs/render-post.md "Streaks").
    /// </summary>
    public bool StreaksAfterUpscale => !_noTaa() && _taa.External is not null;

    /// <summary>
    /// The streaks kept for after the upscaler into MetalFX's <paramref name="output"/>, tested against the scene's depth. On the frame MetalFX
    /// fails (the TAA takes over from the next) they are not drawn.
    /// </summary>
    void DrawLateStreaks(GpuTexture output)
    {
        if (Particles is not { HasLateStreaks: true } particles || _sceneColour is null) return;

        var point = _ctx.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.Nearest, TextureMagFilter.Nearest, TextureWrapMode.ClampToEdge,
            TextureWrapMode.ClampToEdge, TextureWrapMode.Repeat, false, DepthFunction.Lequal, false, 1, false, 0));
        var sceneDepth = new ParticleRenderer.SoftDepth(new SampledTexture(point, _ctx.Depth.View()), _nearPlane, _farPlane);
        var targets = PassTargets.Of(output, null);
        var cmd = (MetalCommandList)_ctx.BeginNative("post particle streaks");
        cmd.BeginRendering(targets.Rendering);
        _ctx.BeginHostPass(cmd, targets, DrawState.For(targets.Formats, _ctx.DepthClamp, mask: DrawState.Rgb));
        particles.DrawStreaks(sceneDepth, (float)_sceneColour.Desc.Width / output.Desc.Width);
        cmd.EndRendering();
        _ctx.EndHostPass(cmd);
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// TAA's particle coverage: the full-size quads into the motion alpha, plus the low-resolution accumulations.
    /// <see cref="PostTaa"/> calls this after its velocity and object-motion passes; the target is the motion image's
    /// alpha. MetalFX gets no particle coverage: the reactive-mask history rejection made distant objects shimmer.
    /// </summary>
    void DrawParticleCoverage(IGpuCommandList cmd, GpuTexture target, ColorMask mask, bool clear)
    {
        if (Particles is not { } particles) return;
        var targets = PassTargets.Of(target, _ctx.Depth);
        if (clear) targets = targets with { Colour = targets.Colour with { Load = LoadOp.Clear, Clear = default } };
        cmd.BeginRendering(targets.Rendering);
        _ctx.BeginHostPass((MetalCommandList)cmd, targets,
            DrawState.For(targets.Formats, _ctx.DepthClamp, depthTest: true, depthWrite: false, compare: DepthConvention.SceneCompare, mask: mask));
        particles.DrawCoverage(mask, depthTest: true);
        cmd.EndRendering();
        _ctx.EndHostPass(cmd);
        cmd.Order();

        // The low-resolution accumulations go to TAA's motion alpha. This path is never used for MetalFX, whose
        // reactive mask deliberately has no particle coverage.
        foreach (var low in _lowTargets)
        {
            if (!low.Drawn || low.Accum is null || low.Depth is null || low.AccumFar is null || low.DepthFar is null) continue;
            _composite.ParticleCoverage(cmd, low.Accum, low.Depth, low.AccumFar, low.DepthFar, _ctx.Depth, target, low.Divisor, _nearPlane, _farPlane,
                mask);
        }
    }

    /// <summary>
    /// The scene inputs the composite reads: the camera, projection, characters and water.
    /// </summary>
    PostComposite.SceneInputs Inputs => new(_eye, _view, _fov, _aspect, _nearPlane, _farPlane, CharactersDrawn, WaterHeight, Options.SsaoTaps, _haveScene);

    /// <summary>
    /// The seconds since the last call, for the exposure adaptation.
    /// </summary>
    float DeltaSeconds()
    {
        double now = _adaptationClock.Elapsed.TotalSeconds;
        float dt = (float)(now - _lastAdaptation);
        _lastAdaptation = now;
        return dt;
    }

    /// <summary>
    /// Releases the scene colour, the depth of field and the low-resolution targets.
    /// </summary>
    public void Dispose()
    {
        _depthOfField?.Dispose();
        _fireLight.Dispose();
        _giResolve?.Dispose();
        _lampShadows?.Dispose();
        _linearLight?.Dispose();
        _screenRays?.Dispose();
        _reflections?.Dispose();
        _tracedTerm?.Dispose();
        _terrainResolve?.Dispose();
        _sceneColour?.Dispose();
        foreach (var low in _lowTargets)
        {
            low.Accum?.Dispose();
            low.Depth?.Dispose();
            low.AccumFar?.Dispose();
            low.DepthFar?.Dispose();
        }
    }
}
#endif
