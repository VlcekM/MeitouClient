using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Sky;
using Meitou.Modding;

namespace Meitou.Game.Rendering.Post;

/// <summary>
/// The seam's post chain for a backend whose targets are top-down: the game's exposure, tone map and grade
/// (<see cref="PostProcessShaders.Luminance"/>, <see cref="PostProcessShaders.Adapt"/>, <see cref="PostProcessShaders.Composite"/>),
/// the scene's fog volumes and SSAO, and the final FXAA and heat-haze passes. <see cref="PostProcess"/> stays the Vulkan path's
/// native chain; this is the part of it the Metal host runs today, with the same shaders and the same order.
/// </summary>
sealed class PostComposite : IDisposable
{
    #region Setup

    /// <summary>
    /// The luminance measure's side in pixels, and its mip count (256 down to 1).
    /// </summary>
    const int LuminanceSize = 256, LuminanceLevels = 9;

    /// <summary>
    /// The device the passes run on.
    /// </summary>
    readonly IGpuContext _ctx;
    /// <summary>
    /// Whether the fullscreen passes run with <c>vUv</c> flipped (Metal's top-down targets), so a pass that rebuilds a ray from <c>vUv</c> or a pixel's
    /// row has the clip y negated: <see cref="UpAxis"/> turns the camera's up axis to match.
    /// </summary>
    readonly bool _flipY;

    /// <summary>
    /// The full-screen vertex every pass of the chain is compiled against (<see cref="_flipY"/>'s variant).
    /// </summary>
    readonly string _vertex;

    /// <summary>
    /// The letterbox's program (<see cref="PostProcessShaders.Letterbox"/>), made the first frame it draws.
    /// </summary>
    LegacyProgram? _letterboxProgram;

    /// <summary>
    /// The volumetric clouds over distant opaque geometry pass (<see cref="RunCloudComposite"/>), made on first use.
    /// </summary>
    CloudCompositePass? _cloudCompositeP;

    /// <summary>
    /// The composite, luminance and adaptation programs.
    /// </summary>
    readonly LegacyProgram _composite, _luminance, _adapt;
    /// <summary>
    /// The composite program's uniforms.
    /// </summary>
    readonly UniformHandle _exposure, _useAo, _dither, _auto, _tone, _toneMix, _toneCurve, _grade, _saturation, _contrast, _gradeCurve, _night,
        _balance, _sceneSize, _hdrPeak;
    /// <summary>
    /// The composite program's fire light: its sampler, whether there is any and the jitter it was drawn with.
    /// </summary>
    readonly SamplerSlot _fireSlot;
    /// <summary>
    /// See <see cref="_fireSlot"/>.
    /// </summary>
    readonly UniformHandle _useFire, _fireOffset;
    /// <summary>
    /// The composite program's look uniforms: photo mode's filter, the vignette and the film grain (<see cref="CompositeLook"/>).
    /// </summary>
    readonly UniformHandle _filterR, _filterG, _filterB, _filterContrast, _vignette, _grain;
    /// <summary>
    /// The luminance program's cell size, and the adaptation program's level, blend, band and Adaptive exposure's scale and floor.
    /// </summary>
    readonly UniformHandle _lumCell, _adaptLevel, _adaptBlend, _adaptBand, _adaptShade;
    /// <summary>
    /// The samplers: the composite's scene, occlusion and adapted luminance, the luminance pass's scene, the adaptation pass's luminance and last
    /// value.
    /// </summary>
    readonly SamplerSlot _sceneSlot, _aoSlot, _adaptedSlot, _lumSceneSlot, _lumSlot, _lastSlot;

    /// <summary>
    /// The SSAO pass.
    /// </summary>
    readonly SsaoPass _ssao;
    /// <summary>
    /// The SSAO blur pass.
    /// </summary>
    readonly BlurPass _blur;
    /// <summary>
    /// The occlusion's multiply pass.
    /// </summary>
    readonly ApplyPass _apply;

    /// <summary>
    /// GTAO, in place of the SSAO's gather while it is asked for (<see cref="ApplyScene"/>'s <c>gtao</c>).
    /// </summary>
    readonly CompositeGtao _gtao;

    /// <summary>
    /// The light shafts' inject pass.
    /// </summary>
    readonly ShaftInjectPass _shaftInjectP;
    /// <summary>
    /// The light shafts' integrate pass.
    /// </summary>
    readonly ShaftIntegratePass _shaftIntegrateP;
    /// <summary>
    /// The light shafts' scatter pass.
    /// </summary>
    readonly ShaftScatterPass _shaftScatterP;
    /// <summary>
    /// The shafts' integrate and scatter as one compute kernel (<see cref="LightShaftShaders.Scan"/>, as the Vulkan chain's <c>shafts-scan</c>):
    /// each cell column walks its slices once, where the fragment passes looped from the eye to every slice in every cell (slices squared reads).
    /// <c>MEITOU_METAL_SHAFT_SCAN=0</c>: the fragment passes.
    /// </summary>
    static readonly bool ShaftScan = Environment.GetEnvironmentVariable("MEITOU_METAL_SHAFT_SCAN") != "0";
    /// <summary>
    /// The scan kernel's program and pipeline, made the first time it runs.
    /// </summary>
    (GpuProgram Program, GpuComputePipeline Pipeline)? _shaftScan;
    /// <summary>
    /// The merged scene layers at half the render size (fog volumes, and the shafts' apply while fog is in view).
    /// </summary>
    readonly LayersHalfPass _layersHalfP;
    /// <summary>
    /// The merged scene layers pass: the shafts' apply, the fog volumes and the occlusion in one blend over the scene colour.
    /// </summary>
    readonly SceneLayersPass _sceneLayersP;
    /// <summary>
    /// The merged scene layers pass with GTAO (<see cref="PostProcessShaders.SceneLayersGtao"/>), used when GTAO runs without traced sun kept out
    /// of the occlusion.
    /// </summary>
    readonly SceneLayersGtaoPass _sceneLayersGtaoP;
    /// <summary>
    /// The characters' mask at the occlusion's half size.
    /// </summary>
    readonly OccludersPass _occludersP;
    /// <summary>
    /// The FXAA pass.
    /// </summary>
    readonly FxaaPass _fxaa;
    /// <summary>
    /// The nearest-pixel stretch of a picture to a larger target.
    /// </summary>
    readonly StretchPass _stretch;
    /// <summary>
    /// SMAA's three passes.
    /// </summary>
    readonly SmaaPasses _smaa;
    /// <summary>
    /// SMAA's area and search textures.
    /// </summary>
    readonly SmaaLookup _smaaLookup;
    /// <summary>
    /// The heat haze pass.
    /// </summary>
    readonly HeatHazePass _haze;
    /// <summary>
    /// The low-resolution particles' depth downsample pass.
    /// </summary>
    readonly ParticleDepthPass _particleDepthP;
    /// <summary>
    /// The low-resolution particles' composite pass.
    /// </summary>
    readonly ParticleCompositePass _particleCompositeP;
    /// <summary>
    /// The low-resolution particles' coverage pass.
    /// </summary>
    readonly ParticleCoveragePass _particleCoverageP;
    /// <summary>
    /// The pass pipelines made so far, by program, target format and state.
    /// </summary>
    readonly Dictionary<(GpuProgram Program, InternalFormat Format, DrawState State), GraphicsPipelineDesc> _pipelines = [];

    /// <summary>
    /// Cached two-colour-target fullscreen pipelines (e.g. GTAO gather writing both occlusion and guide).
    /// </summary>
    readonly Dictionary<(GpuProgram Program, InternalFormat Format, InternalFormat Extra, DrawState State), GraphicsPipelineDesc> _pipelinesBoth = [];
    /// <summary>
    /// The clamped samplers: linear (the scene), mipmapped nearest (the luminance), linear, nearest and trilinear.
    /// </summary>
    readonly SampledTexture _sceneSampler, _luminanceSampler, _plainSampler, _pointSampler, _linearMipSampler;

    /// <summary>
    /// The luminance measure (mipmapped) and the adapted value (1 × 1, ping-pong).
    /// </summary>
    GpuTexture? _luminanceTarget, _adaptA, _adaptB;
    /// <summary>
    /// The LDR picture, FXAA's (or SMAA's) output, and SMAA's edges and weights; made when a frame needs them.
    /// </summary>
    GpuTexture? _ldr, _ldrFxaa, _smaaEdges, _smaaWeights;
    /// <summary>
    /// The SSAO's half-size targets, and the characters' mask (R8) the occlusion's taps read.
    /// </summary>
    GpuTexture? _aoA, _aoB, _aoOccluders;
    /// <summary>
    /// The half-size scene layers texture (RGBA16F: colour and factor), made when fog volumes are in view.
    /// </summary>
    GpuTexture? _layerHalf;
    /// <summary>
    /// The shafts' apply held back for the merged pass this frame (null: none).
    /// </summary>
    PendingShafts? _pendingShafts;
    /// <summary>
    /// The light shafts' injected, light and scatter atlases.
    /// </summary>
    GpuTexture? _shaftInjected, _shaftLight, _shaftScatter;
    /// <summary>
    /// The heat haze's FlowHAZE.dds and Perturber.dds (null: not found, no heat haze).
    /// </summary>
    GpuTexture? _flowTexture, _perturbationTexture;
    /// <summary>
    /// This frame's shafts' grid, range, tan and darkening, which the fog volumes' shadow reads (default: no shafts).
    /// </summary>
    (Vector4 Grid, Vector4 Range, Vector2 Tan, float Darkening) _shaftFrame;
    /// <summary>
    /// The scene and display sizes the targets were made for.
    /// </summary>
    int _sceneWidth, _sceneHeight, _displayWidth, _displayHeight;
    /// <summary>
    /// The timestamp of the last adaptation (0: none yet), for the smoothing.
    /// </summary>
    long _adaptClock;
    /// <summary>
    /// Whether the adapted target holds a value.
    /// </summary>
    bool _adaptedValid;
    /// <summary>
    /// Adaptation passes since the targets were made (up to 2: both ping-pong targets seeded).
    /// </summary>
    int _adaptedFrames;
    /// <summary>
    /// Frames remaining to hold the last adapted exposure in <see cref="_adaptB"/> without re-running luminance/adaptation (tiled and high-res shots).
    /// </summary>
    int _exposureHoldFrames;

    /// <summary>
    /// The shafts' apply parameters (the air layer, the darkening and the sky's weight) and their atlas size, kept for the merged scene layers.
    /// </summary>
    readonly record struct PendingShafts(Vector4 Air, Vector4 Params, int AtlasWidth, int AtlasHeight);

    /// <summary>
    /// What <see cref="ApplyScene"/> and <see cref="Draw"/> need from the frame's camera.
    /// </summary>
    /// <remarks>
    /// <c>HaveScene</c>: a scene was drawn this frame (the vignette and the grain are not for a frame that is none).
    /// </remarks>
    public readonly record struct SceneInputs(Vector3 Eye, Matrix4x4 View, float FieldOfView, float Aspect, float Near, float Far,
        bool CharactersDrawn = true, float? WaterHeight = null, int SsaoTaps = PostOptions.DefaultSsaoTaps, bool HaveScene = true);

    /// <summary>
    /// Compiles the composite, exposure and fullscreen pass programs and looks up their uniforms.
    /// </summary>
    /// <param name="flipY">The backend's render targets are not stored flipped (Metal's are not: the present flips the picture,
    /// where Vulkan's negative viewport does the flip into the target itself), so the fullscreen passes sample the scene bottom-up.</param>
    public PostComposite(IGpuContext ctx, bool flipY = false)
    {
        this._ctx = ctx;
        _flipY = flipY;
        var vertex = flipY
            ? PostProcessShaders.Vertex.Replace("vUv = p * 0.5 + 0.5;", "vUv = vec2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);")
            : PostProcessShaders.Vertex;
        _vertex = vertex;
        _composite = LegacyProgram.Create(ctx, vertex, PostProcessShaders.Composite, "post composite");
        _luminance = LegacyProgram.Create(ctx, vertex, PostProcessShaders.Luminance, "post luminance");
        _adapt = LegacyProgram.Create(ctx, vertex, PostProcessShaders.Adapt, "post exposure adapted");
        _ssao = new SsaoPass(ctx, vertex);
        _blur = new BlurPass(ctx, vertex);
        _apply = new ApplyPass(ctx, vertex);
        _gtao = new CompositeGtao(ctx, vertex);
        _shaftInjectP = new ShaftInjectPass(ctx, vertex);
        _shaftIntegrateP = new ShaftIntegratePass(ctx, vertex);
        _shaftScatterP = new ShaftScatterPass(ctx, vertex);
        _layersHalfP = new LayersHalfPass(ctx, vertex);
        _sceneLayersP = new SceneLayersPass(ctx, vertex);
        _sceneLayersGtaoP = new SceneLayersGtaoPass(ctx, vertex);
        _occludersP = new OccludersPass(ctx, vertex);
        _fxaa = new FxaaPass(ctx, vertex);
        _stretch = new StretchPass(ctx, vertex);
        _smaa = new SmaaPasses(ctx, vertex);
        _smaaLookup = new SmaaLookup(ctx);
        _haze = new HeatHazePass(ctx, vertex);
        _particleDepthP = new ParticleDepthPass(ctx, vertex);
        _particleCompositeP = new ParticleCompositePass(ctx, vertex);
        _particleCoverageP = new ParticleCoveragePass(ctx, vertex);
        var c = _composite;
        _exposure = c.Uniform("uExposure");
        _useAo = c.Uniform("uUseAo");
        _dither = c.Uniform("uDither");
        _auto = c.Uniform("uAuto");
        _tone = c.Uniform("uTone");
        _toneMix = c.Uniform("uToneMix");
        _toneCurve = c.Uniform("uToneCurve");
        _grade = c.Uniform("uGrade");
        _saturation = c.Uniform("uSaturation");
        _contrast = c.Uniform("uContrast");
        _gradeCurve = c.Uniform("uGradeCurve");
        _night = c.Uniform("uNight");
        _balance = c.Uniform("uBalance");
        _sceneSize = c.Uniform("uSceneSize");
        _hdrPeak = c.Uniform("uHdrPeak");
        (_filterR, _filterG, _filterB, _filterContrast) = (c.Uniform("uFilterR"), c.Uniform("uFilterG"), c.Uniform("uFilterB"),
            c.Uniform("uFilterContrast"));
        (_vignette, _grain) = (c.Uniform("uVignette"), c.Uniform("uGrain"));
        (_fireSlot, _useFire, _fireOffset) = (c.Sampler("uFire"), c.Uniform("uUseFire"), c.Uniform("uFireOffset"));
        _sceneSlot = c.Sampler("uScene");
        _aoSlot = c.Sampler("uAo");
        _adaptedSlot = c.Sampler("uAdapted");
        _lumSceneSlot = _luminance.Sampler("uScene");
        _lumCell = _luminance.Uniform("uCell");
        _lumSlot = _adapt.Sampler("uLuminance");
        _lastSlot = _adapt.Sampler("uLast");
        _adaptLevel = _adapt.Uniform("uLevel");
        _adaptBlend = _adapt.Uniform("uBlend");
        _adaptBand = _adapt.Uniform("uBand");
        _adaptShade = _adapt.Uniform("uShade");
        _sceneSampler = Sample(TextureMinFilter.Linear, TextureMagFilter.Linear);
        _luminanceSampler = Sample(TextureMinFilter.LinearMipmapNearest, TextureMagFilter.Linear);
        _plainSampler = Sample(TextureMinFilter.Linear, TextureMagFilter.Linear);
        _pointSampler = Sample(TextureMinFilter.Nearest, TextureMagFilter.Nearest);
        _linearMipSampler = Sample(TextureMinFilter.LinearMipmapLinear, TextureMagFilter.Linear);
    }

    #endregion

    #region Heat haze

    /// <summary>
    /// This frame's fire light and the jitter it was drawn with, in the picture's 0..1 (the chain sets it before <see cref="Draw"/>); null: no
    /// fire in view, or the game's clamp. The composite keeps the fire's share of a pixel out of the Meitou tone curve.
    /// </summary>
    public (GpuTexture Light, Vector2 Offset)? FireLight { get; set; }

    /// <summary>
    /// The game's shared <c>heatHaze</c> this frame (the caller moves it towards the weather's target); 0 skips the pass.
    /// </summary>
    public float HeatHazeAmount { get; set; }
    /// <summary>
    /// The game's <c>gameTime</c>: game hours since the load, which the haze's layers cycle on (× 100).
    /// </summary>
    public double HeatHazeHours { get; set; }
    /// <summary>
    /// The game's far clip D, which its G-buffer depth is divided by.
    /// </summary>
    public float HeatHazeFarClip { get; set; } = 10 * Data.World.HeatHaze.ViewDistanceSetting;
    /// <summary>
    /// Whether the heat-haze textures were found (else the pass never runs).
    /// </summary>
    public bool HasHeatHaze => _flowTexture is not null && _perturbationTexture is not null;

    /// <summary>
    /// The heat-haze textures the game uses (<c>materials/FlowHAZE.dds</c>, <c>Perturber.dds</c>).
    /// </summary>
    public void LoadHeatHaze(AssetLocator assets)
    {
        try
        {
            if (assets.Find("FlowHAZE.dds") is not { } flow || assets.Find("Perturber.dds") is not { } perturbation)
            {
                Console.WriteLine("warning   heat haze: FlowHAZE.dds or Perturber.dds not found, no heat haze");
                return;
            }
            _flowTexture = HazeTexture(DdsReader.ReadFile(flow), "post heat haze flow");
            _perturbationTexture = HazeTexture(DdsReader.ReadFile(perturbation), "post heat haze perturbation");
        }
        catch (Exception e) when (e is DdsFormatException or IOException)
        {
            Console.WriteLine($"warning   heat haze textures: {e.Message}");
        }
    }

    #endregion

    #region Drawing

    /// <summary>
    /// The light shafts' apply, the placed fog volumes and the SSAO over the finished scene, before the temporal resolve (<see cref="ApplyLayers"/>). A
    /// separate native segment or the caller's command list may record it; the passes load the scene colour instead of clearing it. With
    /// <paramref name="gtao"/> GTAO stands in for the SSAO: when traced sun is not kept out of the occlusion and shafts or fog volumes are pending,
    /// its depth-upsampled visibility merges into the scene layers pass (<see cref="PostProcessShaders.SceneLayersGtao"/>), saving a full-resolution
    /// load+store pass; otherwise the layers run without occlusion and GTAO applies over them.
    /// </summary>
    public void ApplyScene(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs inputs, bool volumes, bool ssaoOn,
        Vector4 contact = default, CompositeGtao.Frame? gtao = null)
    {
        EnsureScene(scene.Desc.Width, scene.Desc.Height);
        if (ssaoOn && gtao is { } g)
        {
            if (g.ApplyKeepingSun is null && (volumes || ShaftsPending))
            {
                ApplyLayersWithGtao(cmd, scene, depth, inputs, volumes, g);
                return;
            }

            ApplyLayers(cmd, scene, depth, inputs, volumes, false, contact);
            RunGtao(cmd, scene, depth, inputs, g);
            return;
        }

        ApplyLayers(cmd, scene, depth, inputs, volumes, ssaoOn, contact);
    }

    /// <summary>
    /// Whether <see cref="RunLightShafts"/> left its apply for <see cref="ApplyScene"/> (which then has to run this frame).
    /// </summary>
    public bool ShaftsPending => _pendingShafts is not null;

    /// <summary>
    /// Holds the last adapted exposure in <see cref="_adaptB"/> for the next <paramref name="frames"/> draws (skipping luminance and adaptation while
    /// a valid adapted target already exists), keeping exposure identical across tiled or supersampled screenshot frames.
    /// </summary>
    public void HoldExposure(int frames) => _exposureHoldFrames = Math.Max(frames, 0);

    /// <summary>
    /// Consumes one frame of <see cref="_exposureHoldFrames"/>; returns true while exposure remains pinned.
    /// </summary>
    internal bool ConsumeExposureHold()
    {
        if (_exposureHoldFrames <= 0) return false;

        _exposureHoldFrames--;
        return true;
    }

    /// <summary>
    /// Draws the scene through exposure and the tone map, then FXAA and the heat haze, into <paramref name="target"/>. <paramref name="shade"/>:
    /// Adaptive exposure's scale and floor (<see cref="IWorldPostChain.ShadeExposure"/>).
    /// </summary>
    public void Draw(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, GpuTexture target, PostOptions o, (float Min, float Max) band,
        in SceneInputs inputs, bool temporal = false, (float Scale, float Floor) shade = default)
    {
        EnsureDisplay(target.Desc.Width, target.Desc.Height);
        MakeTargets(o, temporal);
        bool hdr = o.HdrPeak > 1;
        var pictureFormat = hdr ? InternalFormat.Rgba16F : InternalFormat.Rgba8;
        var view = new PostPassView(inputs.HaveScene ? depth : null, null, inputs.Eye, inputs.View, inputs.FieldOfView, inputs.Aspect,
            inputs.Near, inputs.Far, inputs.HaveScene, Hdr: hdr);
        scene = RunScenePasses(cmd, scene, o, view);
        if (!ConsumeExposureHold() || !_adaptedValid || _adaptB is null)
        {
            RunLuminance(cmd, scene);
            RunAdaptation(cmd, band, shade, PostProcess.Rate(o));
        }
        if (BeginModPasses(PostStage.Picture, o, view, target.Desc.Width, target.Desc.Height, pictureFormat) == 0)
        {
            DrawPicture(cmd, scene, depth, target, o, inputs, temporal);
            return;
        }

        // The mods' picture passes: the game's passes end in a picture theirs read, and the last of theirs draws into the target.
        var input = _modPasses!.PictureInput;
        DrawPicture(cmd, scene, depth, input, o, inputs, temporal);
        (_modCmd, _modFinal) = (cmd, target);
        _modPasses.Run(PostStage.Picture, input, view, toTarget: true, _modDraw ??= DrawModPass);
        (_modCmd, _modFinal) = (null, null);
    }

    /// <summary>
    /// The exposed scene through the composite, then FXAA or SMAA and the heat haze, into <paramref name="target"/>.
    /// </summary>
    void DrawPicture(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, GpuTexture target, PostOptions o, in SceneInputs inputs,
        bool temporal)
    {
        // The composite: auto exposure (0.55 / adapted), the game's tone map, grade and dither.
        bool smaaOn = o.Smaa && !temporal && _ldr is not null;
        bool fxaaOn = o.Fxaa && !smaaOn && !temporal && _ldr is not null;
        bool hazeOn = o.HeatHaze && HasHeatHaze && HeatHazeAmount * o.HeatHazeScale > 0 && _ldr is not null;
        var compositeTarget = fxaaOn || smaaOn || hazeOn ? _ldr! : target;
        RunComposite(cmd, scene, o, compositeTarget, inputs.HaveScene);

        GpuTexture picture = compositeTarget;
        if (fxaaOn) picture = RunFxaa(cmd, picture, target, hazeOn);
        if (smaaOn)
        {
            RunSmaa(cmd, target, hazeOn, o);
            picture = hazeOn ? _ldrFxaa! : target;
        }
        if (hazeOn) RunHeatHaze(cmd, depth, target, picture, o, inputs);
        DrawLetterbox(cmd, target, o, inputs.HaveScene);
    }

    /// <summary>
    /// The letterbox's bars over the finished picture in <paramref name="target"/> (<see cref="Letterbox"/>); nothing while it has none.
    /// </summary>
    void DrawLetterbox(IGpuCommandList cmd, GpuTexture target, PostOptions o, bool haveScene)
    {
        bool whole = haveScene && ViewWindow.Current.IsWhole && !o.CameraEffectsHeld;
        var bars = Letterbox.Bars(o, whole, target.Desc.Width, target.Desc.Height);
        if (bars == Vector2.Zero) return;

        _letterboxProgram ??= LegacyProgram.Create(_ctx, _vertex, PostProcessShaders.Letterbox, "post letterbox");
        _letterboxProgram.Set(_letterboxProgram.Uniform("uBars"), bars);
        Fullscreen(cmd, _letterboxProgram, target, target.Desc.Width, target.Desc.Height, load: LoadOp.Load);
    }

    /// <summary>
    /// <paramref name="picture"/> copied into <paramref name="target"/> at the target's size with the nearest pixel (no filtering: a render size that
    /// divides the target's is shown as exact blocks of pixels).
    /// </summary>
    public void Stretch(IGpuCommandList cmd, GpuTexture picture, GpuTexture target)
    {
        var s = _stretch;
        s.P.Bind(s.Image, _pointSampler with { View = picture.View() });
        Fullscreen(cmd, s.P, target, target.Desc.Width, target.Desc.Height);
    }

    /// <summary>
    /// The luminance: 16 taps of the scene into 256², then the mip chain down to 1×1.
    /// </summary>
    void RunLuminance(IGpuCommandList cmd, GpuTexture scene)
    {
        _luminance.Bind(_lumSceneSlot, _sceneSampler with { View = scene.View() });
        _luminance.Set(_lumCell, 1f / LuminanceSize, 1f / LuminanceSize);
        Fullscreen(cmd, _luminance, _luminanceTarget!, LuminanceSize, LuminanceSize);
        cmd.GenerateMips(_luminanceTarget!);
        cmd.Order();
    }

    /// <summary>
    /// The adaptation: this frame's mean against the last output, blended at the game's rate (instant for a still)
    /// inside the band. adaptB is the target written last frame; the swap below makes it adaptA.
    /// </summary>
    void RunAdaptation(IGpuCommandList cmd, (float Min, float Max) band, (float Scale, float Floor) shade, float rate)
    {
        var previous = _adaptB;
        (_adaptA, _adaptB) = (_adaptB, _adaptA);
        long now = Stopwatch.GetTimestamp();
        float dt = _adaptClock == 0 ? 0 : (float)Stopwatch.GetElapsedTime(_adaptClock, now).TotalSeconds;
        _adaptClock = now;

        // Both history targets must be seeded before the smoothing starts: the second ping-pong target is read on
        // the next frame, and an undefined texture there makes the exposure alternate dark/bright as it converges.
        float blend = !_adaptedValid || _adaptedFrames < 2 ? 1 : 1 - MathF.Exp(-dt * rate);
        _adapt.Bind(_lumSlot, _luminanceSampler with { View = _luminanceTarget!.View() });
        _adapt.Bind(_lastSlot, previous is { } last ? _plainSampler with { View = last.View() } : _ctx.Dummy(_adapt.SamplerInfo(_lastSlot)));
        _adapt.Set(_adaptLevel, MathF.Log2(LuminanceSize));
        _adapt.Set(_adaptBlend, blend);
        _adapt.Set(_adaptBand, band.Min, band.Max);
        _adapt.Set(_adaptShade, shade.Scale, shade.Floor);
        Fullscreen(cmd, _adapt, _adaptB!, 1, 1);
        _adaptedValid = true;
        _adaptedFrames = Math.Min(_adaptedFrames + 1, 2);
    }

    /// <summary>
    /// The composite pass of the scene into <paramref name="compositeTarget"/>: auto exposure, the tone map, grade, photo mode's filter, the vignette,
    /// the film grain and dither.
    /// </summary>
    void RunComposite(IGpuCommandList cmd, GpuTexture scene, PostOptions o, GpuTexture compositeTarget, bool haveScene)
    {
        var p = _composite;
        p.Bind(_sceneSlot, _sceneSampler with { View = scene.View() });
        p.Bind(_aoSlot, _ctx.Dummy(p.SamplerInfo(_aoSlot)));
        p.Bind(_adaptedSlot, _plainSampler with { View = _adaptB!.View() });
        p.Set(_exposure, o.ExposureApplied);
        p.Set(_useAo, 0);
        p.Set(_dither, o.Dither ? 1 : 0);
        p.Set(_auto, 1);
        p.Set(_tone, (int)o.ToneMapUsed);
        p.Set(_toneMix, Math.Clamp(o.ToneMix, 0, 1));
        p.Set(_toneCurve, Math.Clamp(o.ToneToe, 0, 1), Math.Clamp(o.ToneSlope, 0.05f, 4f), Math.Clamp(o.ToneShoulder, 0, 1));
        p.Set(_grade, o.GradeUsed ? 1 : 0);
        p.Set(_saturation, Math.Clamp(o.GradeSaturation, 0, 2));
        p.Set(_contrast, Math.Clamp(o.GradeContrast, 0.5f, 2));
        p.Set(_gradeCurve, Math.Clamp(o.GradeShadows, -0.5f, 0.5f), Math.Clamp(o.GradeHighlights, -0.5f, 0.5f));
        p.Set(_night, Math.Clamp(o.NightGradeAmount, 0, 1));
        p.Set(_balance, o.Balance);
        p.Set(_sceneSize, 0f, 0f);
        p.Set(_hdrPeak, o.HdrPeak);
        SetFireLight(p);
        SetLook(p, o, haveScene, compositeTarget);
        Fullscreen(cmd, _composite, compositeTarget, compositeTarget.Desc.Width, compositeTarget.Desc.Height);
    }

    /// <summary>
    /// The composite's fire light (<see cref="FireLight"/>), or none.
    /// </summary>
    void SetFireLight(LegacyProgram p)
    {
        var fire = FireLight;
        p.Bind(_fireSlot, fire is { } f ? _plainSampler with { View = f.Light.View() } : _ctx.Dummy(p.SamplerInfo(_fireSlot)));
        p.Set(_useFire, fire is null ? 0 : 1);
        p.Set(_fireOffset, fire?.Offset.X ?? 0f, fire?.Offset.Y ?? 0f);
    }

    /// <summary>
    /// The composite's look (<see cref="CompositeLook"/>) for a picture the size of <paramref name="target"/>, as <see cref="PostProcess"/> sets it:
    /// the vignette and the grain only in a whole view of a scene.
    /// </summary>
    void SetLook(LegacyProgram p, PostOptions o, bool haveScene, GpuTexture target)
    {
        bool whole = haveScene && ViewWindow.Current.IsWhole && !o.CameraEffectsHeld;
        var look = CompositeLook.Of(o, whole, target.Desc.Width, target.Desc.Height, _ctx.Frame.Number);
        p.Set(_filterR, look.FilterR);
        p.Set(_filterG, look.FilterG);
        p.Set(_filterB, look.FilterB);
        p.Set(_filterContrast, look.FilterContrast);
        p.Set(_vignette, look.Vignette);
        p.Set(_grain, look.Grain);
    }

    /// <summary>
    /// FXAA of <paramref name="picture"/> into the heat haze's input or the target; returns what it drew into.
    /// </summary>
    GpuTexture RunFxaa(IGpuCommandList cmd, GpuTexture picture, GpuTexture target, bool hazeOn)
    {
        var f = _fxaa;
        f.P.Bind(f.Image, _plainSampler with { View = picture.View() });
        f.P.Set(f.Texel, 1f / target.Desc.Width, 1f / target.Desc.Height);
        var output = hazeOn ? _ldrFxaa! : target;
        Fullscreen(cmd, f.P, output, output.Desc.Width, output.Desc.Height);
        return output;
    }

    /// <summary>
    /// The heat haze of <paramref name="picture"/> into the target, its distortion cut by the scene depth.
    /// </summary>
    void RunHeatHaze(IGpuCommandList cmd, GpuTexture depth, GpuTexture target, GpuTexture picture, PostOptions o, in SceneInputs inputs)
    {
        var h = _haze;
        h.P.Bind(h.Flow, _linearMipSampler with { View = _flowTexture!.View() });
        h.P.Bind(h.Perturbation, _linearMipSampler with { View = _perturbationTexture!.View() });
        h.P.Bind(h.Depth, _pointSampler with { View = depth.View() });
        h.P.Bind(h.Image, _plainSampler with { View = picture.View() });
        double phase = HeatHazeHours * 100;
        h.P.Set(h.Phase, (float)(phase - Math.Floor(phase)));
        h.P.Set(h.Amount, HeatHazeAmount * o.HeatHazeScale);
        float tanY = MathF.Tan(inputs.FieldOfView * 0.5f);
        h.P.Set(h.Tan, ViewWindow.Tan(tanY * inputs.Aspect, tanY));
        h.P.Set(h.NearFar, inputs.Near, inputs.Far);
        h.P.Set(h.FarClip, HeatHazeFarClip);
        h.P.Set(h.HasDepth, 1f);
        Fullscreen(cmd, h.P, target, target.Desc.Width, target.Desc.Height);
    }

    /// <summary>
    /// SMAA on the composite's LDR picture: edges, blending weights, then the blend into the heat haze's input or the target.
    /// </summary>
    void RunSmaa(IGpuCommandList cmd, GpuTexture target, bool haze, PostOptions o)
    {
        var s = _smaa;
        s.Edges.Set(s.Threshold, o.SmaaThreshold);
        s.Weights.Set(s.MaxSteps, o.SmaaSearchSteps);
        s.Edges.Bind(s.EdgesImage, _plainSampler with { View = _ldr!.View() });
        Fullscreen(cmd, s.Edges, _smaaEdges!, _displayWidth, _displayHeight);
        s.Weights.Bind(s.WeightsEdges, _plainSampler with { View = _smaaEdges!.View() });
        s.Weights.Bind(s.WeightsArea, _smaaLookup.Area);
        s.Weights.Bind(s.WeightsSearch, _smaaLookup.Search);
        Fullscreen(cmd, s.Weights, _smaaWeights!, _displayWidth, _displayHeight);
        s.Blend.Bind(s.BlendImage, _plainSampler with { View = _ldr!.View() });
        s.Blend.Bind(s.BlendWeights, _pointSampler with { View = _smaaWeights!.View() });
        var output = haze ? _ldrFxaa! : target;
        Fullscreen(cmd, s.Blend, output, target.Desc.Width, target.Desc.Height);
    }

    /// <summary>
    /// The low-resolution particles' coverage into <paramref name="target"/>'s <paramref name="mask"/> channels: the
    /// accumulation's opacity or brightest channel (no gain: rain and fire are always full size), upsampled by depth so a near edge does not mark
    /// itself reactive. The full-size particles write their own coverage; <see cref="PostTaa"/> calls this for the
    /// low-resolution accumulations after that pass.
    /// </summary>
    public void ParticleCoverage(IGpuCommandList cmd, GpuTexture accum, GpuTexture lowDepth, GpuTexture accumFar, GpuTexture lowDepthFar,
        GpuTexture sceneDepth,
        GpuTexture target, int divisor, float near, float far, ColorMask mask)
    {
        var c = _particleCoverageP;
        c.P.Bind(c.Accum, _plainSampler with { View = accum.View() });
        c.P.Bind(c.LowDepth, _pointSampler with { View = lowDepth.View() });
        c.P.Bind(c.AccumFar, _plainSampler with { View = accumFar.View() });
        c.P.Bind(c.LowDepthFar, _pointSampler with { View = lowDepthFar.View() });
        c.P.Bind(c.Depth, _pointSampler with { View = sceneDepth.View() });
        c.P.Set(c.LowSize, (float)accum.Desc.Width, (float)accum.Desc.Height);
        c.P.Set(c.NearPlanes, near, far);
        c.P.Set(c.Div, (float)divisor);
        c.P.Set(c.FullSize, (float)target.Desc.Width, (float)target.Desc.Height);
        c.P.Set(c.Limit, mask == ColorMask.A ? 2f : 1f);   // the TAA takes half the motion target's alpha, so 2 is "all current frame"
        var formats = new AttachmentFormats(target.Desc.Format, InternalFormat.None);

        // The MetalFX reactive mask must stay in [0, 1]; several particle accumulations/overlaps must not add past
        // that. TAA's motion alpha keeps the additive 2 = all-current-frame convention.
        var blend = mask == ColorMask.R
            ? new BlendState(true, BlendingFactor.One, BlendingFactor.One, BlendOperation.Max, BlendOperation.Max)
            : new BlendState(true, BlendingFactor.One, BlendingFactor.One);
        var state = DrawState.For(formats, false) with { Blend = blend, ColourMask = mask };
        Fullscreen(cmd, c.P, target, target.Desc.Width, target.Desc.Height, state, LoadOp.Load);
    }

    #endregion

    #region Light shafts, fog and SSAO

    /// <summary>
    /// Composites this frame's volumetric clouds in front of distant opaque geometry that pierces or rises above the cloud slab (e.g. the Ashlands
    /// space elevator), before the light shafts and placed fog volumes.
    /// </summary>
    public void RunCloudComposite(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs i, CloudVolume clouds)
    {
        if (clouds.Image.IsNull) return;

        var p = _cloudCompositeP ??= new CloudCompositePass(_ctx, _vertex);
        BindOrDummy(p.P, p.NearDepth, depth, _pointSampler);
        p.P.Bind(p.Clouds, clouds.Image);
        p.P.Set(p.NearPlanes, i.Near, i.Far);
        float tanY = MathF.Tan(i.FieldOfView * 0.5f);
        var r = i.View with { M41 = 0, M42 = 0, M43 = 0 };
        p.P.Set(p.Tan, ViewWindow.Tan(tanY * i.Aspect, tanY));
        p.P.Set(p.Right, r.M11, r.M21, r.M31);
        p.P.Set(p.Up, UpAxis(r));
        p.P.Set(p.Back, ViewWindow.BackFor(r, i.FieldOfView, i.Aspect));
        p.P.Set(p.Eye, i.Eye);
        p.P.Set(p.CloudSlab, clouds.Bottom, clouds.Top, clouds.Coverage, _flipY ? 1f : 0f);
        p.P.ApplyGlobals();

        var state = DrawState.For(new AttachmentFormats(scene.Desc.Format, InternalFormat.None), false) with
        {
            Blend = new BlendState(true, BlendingFactor.One, BlendingFactor.SrcAlpha),
            ColourMask = DrawState.Rgb,
        };
        Fullscreen(cmd, p.P, scene, scene.Desc.Width, scene.Desc.Height, state, LoadOp.Load);
    }

    /// <summary>
    /// The Meitou light shafts (docs/render-shafts.md): the shadow samples in a froxel grid, their sums front to back and
    /// the air layer's scatter, then the darkening of the haze over the scene. The fragment integrate/scatter path runs here;
    /// the compute scan is Vulkan-only.
    /// </summary>
    public void RunLightShafts(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, SceneInputs i, PostOptions o,
        float darkening, float far, float groundY, float airByTime, bool temporal)
    {
        _shaftFrame = default;
        _pendingShafts = null;
        if (!o.LightShafts || darkening <= 0) return;
        int across = Math.Clamp(o.ShaftCells, 8, 1024), slices = Math.Clamp(o.ShaftSlices, 8, 256);
        int down = Math.Max(1, (int)MathF.Round(across * scene.Desc.Height / (float)Math.Max(scene.Desc.Width, 1)));
        int columns = LightShaftShaders.AtlasColumns, rows = (slices + columns - 1) / columns;
        int aw = across * columns, ah = down * rows;
        EnsureShaftTargets(aw, ah);
        float near = Math.Clamp(PostOptions.ShaftNear, 1, far * 0.5f);
        var grid = new Vector4(across, down, slices, columns);
        var range = new Vector4(near, far, MathF.Log(far / near), temporal ? _ctx.Frame.Number % 4096 : 0);
        float tanY = MathF.Tan(i.FieldOfView * 0.5f);
        var tan = new Vector2(tanY * i.Aspect, tanY);
        var air = new Vector4(MathF.Max(o.ShaftAir, 0) * MathF.Max(airByTime, 0) * PostOptions.ShaftAirDensity,
            groundY, MathF.Max(PostOptions.ShaftAirHeight, 1), Math.Clamp(PostOptions.ShaftAirPhase, 0, 0.95f));
        var r = i.View with { M41 = 0, M42 = 0, M43 = 0 };

        void Common(ShaftPass s)
        {
            s.P.Set(s.Grid, grid);
            s.P.Set(s.Range, range);
            s.P.Set(s.Eye, i.Eye);
            s.P.Set(s.Tan, tan);
            s.P.Set(s.Right, r.M11, r.M21, r.M31);
            s.P.Set(s.Up, UpAxis(r));
            s.P.Set(s.Back, r.M13, r.M23, r.M33);
        }

        var inject = _shaftInjectP;
        Common(inject);
        inject.P.Set(inject.Samples, Math.Clamp(o.ShaftSamples, 1, 16));
        inject.P.ApplyGlobals();
        Fullscreen(cmd, inject.P, _shaftInjected!, aw, ah);

        // The apply is the merged scene layers' (ApplyScene); the frame's grid is what the fog's shadow reads.
        _shaftFrame = (grid, range, tan, Math.Clamp(darkening, 0, 1));
        _pendingShafts = new PendingShafts(air, new Vector4(Math.Clamp(darkening, 0, 1), PostOptions.ShaftSky, 0f, 0f), aw, ah);
        if (ShaftScan)
        {
            var scan = ShaftScanParams.For(_ctx.Globals, grid, range, i.Eye, new Vector3(r.M11, r.M21, r.M31), UpAxis(r),
                new Vector3(r.M13, r.M23, r.M33), tan, air.X > 0 ? air : default);
            RunShaftScan(cmd, in scan, across, down);
            return;
        }

        var integrate = _shaftIntegrateP;
        Common(integrate);
        integrate.P.Bind(integrate.Injected, _pointSampler with { View = _shaftInjected!.View() });
        Fullscreen(cmd, integrate.P, _shaftLight!, aw, ah);

        bool withAir = air.X > 0;
        if (withAir)
        {
            var scatter = _shaftScatterP;
            Common(scatter);
            scatter.P.Bind(scatter.Injected, _pointSampler with { View = _shaftInjected!.View() });
            scatter.P.Set(scatter.Air, air);
            scatter.P.ApplyGlobals();
            Fullscreen(cmd, scatter.P, _shaftScatter!, aw, ah);
        }
    }

    /// <summary>
    /// The light atlas and, with the air layer on (the block's <c>uShaftAir</c>), the scatter atlas from the injected one, in one dispatch over
    /// the <paramref name="across"/> × <paramref name="down"/> cell columns.
    /// </summary>
    void RunShaftScan(IGpuCommandList cmd, in ShaftScanParams scan, int across, int down)
    {
        var (program, pipeline) = _shaftScan ??= MakeShaftScan();
        var cube = _ctx.Globals.Texture("uAtmoIrradiance")?.Invoke() ?? default;
        if (cube.IsNull) cube = _ctx.Dummy(FrameGlobals.Sampler2D("uAtmoIrradiance", cube: true));

        var data = _ctx.Frame.WriteConstants(MemoryMarshal.AsBytes(new ReadOnlySpan<ShaftScanParams>(in scan)), 256);
        Span<GpuBinding> bindings =
        [
            GpuBinding.Sampled(0, _pointSampler with { View = _shaftInjected!.View() }),
            GpuBinding.StorageImage(1, new SampledTexture(default, _shaftLight!.View())),
            GpuBinding.StorageImage(2, new SampledTexture(default, _shaftScatter!.View())),
            GpuBinding.Sampled(3, cube),
            GpuBinding.Uniform(4, new GpuBufferBinding(data.Handle, data.Offset, (ulong)Marshal.SizeOf<ShaftScanParams>())),
        ];
        cmd.Order();
        cmd.BindPipeline(pipeline);
        cmd.BindProgramResources(program, 0, bindings);
        cmd.Dispatch((uint)((across + 7) / 8), (uint)((down + 7) / 8));
        cmd.Order();
    }

    /// <summary>
    /// The scan kernel's program and pipeline.
    /// </summary>
    (GpuProgram, GpuComputePipeline) MakeShaftScan()
    {
        var program = _ctx.Shaders.Compute(LightShaftShaders.Scan, "post shafts scan");
        return (program, _ctx.Pipelines.Get(new ComputePipelineDesc(program, "post shafts scan")));
    }

    /// <summary>
    /// The shafts' atlases (injected samples, their sums, the air's scatter) at <paramref name="aw"/> x <paramref name="ah"/>, remade on a resize.
    /// </summary>
    void EnsureShaftTargets(int aw, int ah)
    {
        if (_shaftInjected is not null && _shaftInjected.Desc.Width == aw && _shaftInjected.Desc.Height == ah) return;
        _shaftInjected?.Dispose();
        _shaftLight?.Dispose();
        _shaftScatter?.Dispose();
        _shaftInjected = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, aw, ah,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "post shafts injected"));
        var written = TextureUse.ColourTarget | TextureUse.Sampled | (ShaftScan ? TextureUse.Storage : 0);
        _shaftLight = _ctx.CreateTexture(new TextureDesc(InternalFormat.R32F, aw, ah, Use: written, Name: "post shafts light"));
        _shaftScatter = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, aw, ah, Use: written, Name: "post shafts scatter"));
    }

    /// <summary>
    /// The SSAO at half size and its two blur passes (<paramref name="contact"/>: the contact shadows' terms); the finished factor is in <see
    /// cref="_aoA"/>.
    /// </summary>
    void RunSsaoGather(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs i, Vector4 contact)
    {
        int w = Math.Max((scene.Desc.Width + 1) / 2, 1), h = Math.Max((scene.Desc.Height + 1) / 2, 1);
        EnsureOcclusionTargets(w, h);
        KeepOccluders(cmd, scene, depth, i, w, h);
        var s = _ssao;
        s.P.Bind(s.Depth, _pointSampler with { View = depth.View() });
        s.P.Bind(s.Occluders, _pointSampler with { View = _aoOccluders!.View() });
        s.P.Set(s.OccluderSize, (float)w, (float)h);
        s.P.Set(s.CharacterOccluder, PostOptions.SsaoCharacterOccluder);
        float tanY = MathF.Tan(i.FieldOfView * 0.5f);
        s.P.Set(s.Tan, ViewWindow.Tan(tanY * i.Aspect, tanY));
        s.P.Set(s.NearFar, i.Near, i.Far);
        s.P.Set(s.Size, (float)scene.Desc.Width, (float)scene.Desc.Height);
        s.P.Set(s.Radius, PostOptions.SsaoRadius);
        s.P.Set(s.Strength, PostOptions.SsaoStrength);
        s.P.Set(s.Taps, i.SsaoTaps);
        s.P.Set(s.FadeStart, PostOptions.SsaoFadeStart);
        s.P.Set(s.FadeEnd, PostOptions.SsaoFadeEnd);
        var r = i.View with { M41 = 0, M42 = 0, M43 = 0 };
        s.P.Set(s.Right, r.M11, r.M21, r.M31);
        s.P.Set(s.Up, UpAxis(r));
        s.P.Set(s.Back, ViewWindow.BackFor(r, i.FieldOfView, i.Aspect));
        s.P.Set(s.Eye, i.Eye);
        s.P.Set(s.WaterY, i.WaterHeight ?? float.MinValue);
        s.P.Set(s.Contact, contact);
        s.P.ApplyGlobals();
        Fullscreen(cmd, s.P, _aoA!, w, h);
        BlurOcclusion(cmd, scene, i, w, h);
    }

    /// <summary>
    /// GTAO's gather at half or full size and its blur into <see cref="_aoA"/>.
    /// </summary>
    void RunGtaoGather(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs i, in CompositeGtao.Frame f)
    {
        int w = f.FullSize ? scene.Desc.Width : Math.Max((scene.Desc.Width + 1) / 2, 1);
        int h = f.FullSize ? scene.Desc.Height : Math.Max((scene.Desc.Height + 1) / 2, 1);
        EnsureOcclusionTargets(w, h);

        _gtao.Gather(this, cmd, scene, depth, _aoA!, i, f, UpAxis(i.View));
        _gtao.Blur(this, cmd, scene, _aoA!, _aoB!, i, f, UpAxis(i.View));
    }

    /// <summary>
    /// GTAO's gather at half or full size, its blur, and its apply over <paramref name="scene"/>.
    /// </summary>
    void RunGtao(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs i, in CompositeGtao.Frame f)
    {
        RunGtaoGather(cmd, scene, depth, i, f);
        if (f.ApplyKeepingSun?.Invoke(cmd, _aoA!) != true) _gtao.Apply(this, cmd, scene, depth, _aoA!, i);
    }

    /// <summary>
    /// The occlusion's two blur passes, from <see cref="_aoA"/> back into it; the second takes the occlusion off the characters' pixels.
    /// </summary>
    void BlurOcclusion(IGpuCommandList cmd, GpuTexture scene, in SceneInputs i, int w, int h)
    {
        var b = _blur;
        b.P.Bind(b.Ao, _plainSampler with { View = _aoA!.View() });
        b.P.Bind(b.Mask, _ctx.Dummy(b.P.SamplerInfo(b.Mask)));
        b.P.Set(b.Step, 1f / w, 0f);
        b.P.Set(b.CharacterAo, 1f);
        Fullscreen(cmd, b.P, _aoB!, w, h);
        b.P.Bind(b.Ao, _plainSampler with { View = _aoB!.View() });
        b.P.Bind(b.Mask, i.CharactersDrawn ? _sceneSampler with { View = scene.View() } : _ctx.Dummy(b.P.SamplerInfo(b.Mask)));
        b.P.Set(b.Step, 0f, 1f / h);
        b.P.Set(b.CharacterAo, i.CharactersDrawn ? PostOptions.SsaoCharacterStrength : 1f);
        Fullscreen(cmd, b.P, _aoA!, w, h);
    }

    /// <summary>
    /// The half-size occlusion targets and the occluders, made again at a new size.
    /// </summary>
    void EnsureOcclusionTargets(int w, int h)
    {
        if (_aoA is not null && _aoA.Desc.Width == w && _aoA.Desc.Height == h) return;
        _aoA?.Dispose();
        _aoB?.Dispose();
        _aoOccluders?.Dispose();
        _aoA = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rg16F, w, h,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "post ssao"));
        _aoB = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rg16F, w, h,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "post ssao"));
        _aoOccluders = _ctx.CreateTexture(new TextureDesc(InternalFormat.R16F, w, h,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "post ssao occluders"));
    }

    /// <summary>
    /// The occluders the SSAO's taps read, at its half size (<see cref="PostProcessShaders.SsaoOccluders"/>).
    /// </summary>
    void KeepOccluders(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs i, int w, int h)
    {
        var o = _occludersP;
        o.P.Bind(o.Depth, _pointSampler with { View = depth.View() });
        o.P.Bind(o.Scene, i.CharactersDrawn ? _sceneSampler with { View = scene.View() } : _ctx.Dummy(o.P.SamplerInfo(o.Scene)));
        o.P.Set(o.NearFar, i.Near, i.Far);
        o.P.Set(o.Size, (float)scene.Desc.Width, (float)scene.Desc.Height);
        o.P.Set(o.Characters, i.CharactersDrawn ? 1f : 0f);
        Fullscreen(cmd, o.P, _aoOccluders!, w, h);
    }

    /// <summary>
    /// The finished occlusion (<see cref="_aoA"/>) multiplied into <paramref name="scene"/>.
    /// </summary>
    void ApplyOcclusion(IGpuCommandList cmd, GpuTexture scene)
    {
        var a = _apply;
        a.P.Bind(a.Ao, _plainSampler with { View = _aoA!.View() });
        var state = DrawState.For(new AttachmentFormats(scene.Desc.Format, InternalFormat.None), false) with
        {
            Blend = new BlendState(true, BlendingFactor.Zero, BlendingFactor.SrcColor),
            ColourMask = DrawState.Rgb,
        };
        Fullscreen(cmd, a.P, scene, scene.Desc.Width, scene.Desc.Height, state, LoadOp.Load);
    }

    #endregion

    #region Merged scene layers

    /// <summary>
    /// The shafts' apply (held back by <see cref="RunLightShafts"/>), the fog volumes and the occlusion over <paramref name="scene"/> in one pass
    /// (<see cref="PostProcessShaders.SceneLayers"/>, as the Vulkan chain's <c>layer-merge</c>): each is a (colour, factor) the scene is blended by,
    /// so the three compose to one blend. With fog volumes in view they are computed first at half the render size, the shafts' apply with them
    /// (<see cref="PostProcessShaders.LayersHalf"/>), and the merged pass upsamples them by depth, computing a pixel no texel fits at full size.
    /// </summary>
    void ApplyLayers(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs i, bool volumes, bool ssaoOn, Vector4 contact)
    {
        if (ssaoOn) RunSsaoGather(cmd, scene, depth, i, contact);

        var shafts = _pendingShafts;
        _pendingShafts = null;
        if (!volumes && shafts is null)
        {
            if (ssaoOn) ApplyOcclusion(cmd, scene);
            return;
        }

        if (volumes) RunLayersHalf(cmd, scene, depth, i, shafts);
        RunSceneLayers(cmd, scene, depth, i, shafts, volumes, ssaoOn);
    }

    /// <summary>
    /// GTAO gather and blur followed by the merged shafts, fog volumes and depth-upsampled GTAO pass in one blend over <paramref name="scene"/>
    /// (<see cref="PostProcessShaders.SceneLayersGtao"/>).
    /// </summary>
    void ApplyLayersWithGtao(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs i, bool volumes, in CompositeGtao.Frame g)
    {
        RunGtaoGather(cmd, scene, depth, i, g);

        var shafts = _pendingShafts;
        _pendingShafts = null;
        if (volumes) RunLayersHalf(cmd, scene, depth, i, shafts);
        RunSceneLayersGtao(cmd, scene, depth, i, shafts, volumes);
    }

    /// <summary>
    /// The fog volumes (and the shafts' apply, when pending) at half the render size: each texel is the pixel at twice its coordinates.
    /// </summary>
    void RunLayersHalf(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs i, PendingShafts? shafts)
    {
        int w = Math.Max((scene.Desc.Width + 1) / 2, 1), h = Math.Max((scene.Desc.Height + 1) / 2, 1);
        if (_layerHalf is null || _layerHalf.Desc.Width != w || _layerHalf.Desc.Height != h)
        {
            _layerHalf?.Dispose();
            _layerHalf = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, w, h,
                Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "post layers half"));
        }

        var p = _layersHalfP;
        SetLayerCommon(p, scene, depth, i, shafts);
        p.P.Set(p.Layers, shafts is null ? 0f : 1f, 1f, 0f, 0f);
        p.P.ApplyGlobals();
        Fullscreen(cmd, p.P, _layerHalf, w, h);
    }

    /// <summary>
    /// The merged pass over the scene colour, blended as <c>scene * factor + colour</c> (the fog volumes' state).
    /// </summary>
    void RunSceneLayers(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs i, PendingShafts? shafts, bool volumes,
        bool ssaoOn)
    {
        var p = _sceneLayersP;
        SetLayerCommon(p, scene, depth, i, shafts);
        BindOrDummy(p.P, p.Half, volumes ? _layerHalf : null, _pointSampler);
        BindOrDummy(p.P, p.Ao, ssaoOn ? _aoA : null, _plainSampler);
        p.P.Set(p.Layers, shafts is null ? 0f : 1f, volumes ? 1f : 0f, ssaoOn ? 1f : 0f, 0f);
        p.P.Set(p.HalfHolds, volumes && shafts is not null ? 1f : 0f, volumes ? 1f : 0f, 0f, 0f);
        p.P.ApplyGlobals();

        var state = DrawState.For(new AttachmentFormats(scene.Desc.Format, InternalFormat.None), false) with
        {
            Blend = new BlendState(true, BlendingFactor.One, BlendingFactor.SrcAlpha),
            ColourMask = DrawState.Rgb,
        };
        Fullscreen(cmd, p.P, scene, scene.Desc.Width, scene.Desc.Height, state, LoadOp.Load);
    }

    /// <summary>
    /// The merged shafts, fog volumes and GTAO pass over the scene colour, blended as <c>(scene * factor + colour) * visibility</c>.
    /// </summary>
    void RunSceneLayersGtao(IGpuCommandList cmd, GpuTexture scene, GpuTexture depth, in SceneInputs i, PendingShafts? shafts, bool volumes)
    {
        var p = _sceneLayersGtaoP;
        SetLayerCommon(p, scene, depth, i, shafts);
        BindOrDummy(p.P, p.Half, volumes ? _layerHalf : null, _pointSampler);
        p.P.Bind(p.Ao, _pointSampler with { View = _aoA!.View() });
        p.P.Set(p.AoSize, (float)_aoA.Desc.Width, (float)_aoA.Desc.Height);

        // A half-size texel's gather read the depth texel past its centre (GtaoShaders' floor): a quarter of that texel.
        float shift = _aoA.Desc.Width < scene.Desc.Width ? 0.25f : 0f;
        p.P.Set(p.Curve, PostOptions.GtaoPower, PostOptions.GtaoStrength, 0f, shift);
        p.P.Set(p.Layers, shafts is null ? 0f : 1f, volumes ? 1f : 0f, 0f, 0f);
        p.P.Set(p.HalfHolds, volumes && shafts is not null ? 1f : 0f, volumes ? 1f : 0f, 0f, 0f);
        p.P.ApplyGlobals();

        var state = DrawState.For(new AttachmentFormats(scene.Desc.Format, InternalFormat.None), false) with
        {
            Blend = new BlendState(true, BlendingFactor.One, BlendingFactor.SrcAlpha),
            ColourMask = DrawState.Rgb,
        };
        Fullscreen(cmd, p.P, scene, scene.Desc.Width, scene.Desc.Height, state, LoadOp.Load);
    }

    /// <summary>
    /// What both layer passes share: the depth, the camera's ray rebuild, the water plane, this frame's shafts' grid (the fog's shadow reads its
    /// first atlas) and, when pending, the shafts' apply inputs.
    /// </summary>
    void SetLayerCommon(LayerPass p, GpuTexture scene, GpuTexture depth, in SceneInputs i, PendingShafts? shafts)
    {
        BindOrDummy(p.P, p.NearDepth, depth, _pointSampler);
        p.P.Set(p.NearPlanes, i.Near, i.Far);
        p.P.Set(p.WaterY, i.WaterHeight ?? float.MinValue);
        p.P.Set(p.FullSize, (float)scene.Desc.Width, (float)scene.Desc.Height);
        float tanY = MathF.Tan(i.FieldOfView * 0.5f);
        var r = i.View with { M41 = 0, M42 = 0, M43 = 0 };
        p.P.Set(p.Tan, ViewWindow.Tan(tanY * i.Aspect, tanY));
        p.P.Set(p.Right, r.M11, r.M21, r.M31);
        p.P.Set(p.Up, UpAxis(r));
        p.P.Set(p.Back, ViewWindow.BackFor(r, i.FieldOfView, i.Aspect));
        p.P.Set(p.Eye, i.Eye);
        var frame = _shaftFrame;
        p.P.Set(p.Grid, frame.Grid);
        p.P.Set(p.Range, frame.Range);
        bool injected = frame.Darkening > 0 && _shaftInjected is not null;
        BindOrDummy(p.P, p.ShaftInjected, injected ? _shaftInjected : null, _plainSampler);
        p.P.Set(p.ShaftFog, frame.Darkening, _shaftInjected?.Desc.Width ?? 1, _shaftInjected?.Desc.Height ?? 1, 0f);

        // The shafts' own layer: its atlases and parameters (read only where the pass applies the shafts).
        bool withAir = shafts is { } s && s.Air.X > 0;
        BindOrDummy(p.P, p.Light, shafts is null ? null : _shaftLight, _plainSampler);
        BindOrDummy(p.P, p.Scatter, withAir ? _shaftScatter : null, _plainSampler);
        p.P.Set(p.Atlas, shafts?.AtlasWidth ?? 1, shafts?.AtlasHeight ?? 1);
        p.P.Set(p.Params, shafts?.Params ?? default);
        p.P.Set(p.Air, shafts?.Air ?? default);
    }

    /// <summary>
    /// The camera's up axis for the passes that rebuild a ray from <c>vUv</c> or a pixel's row (<c>ndc = uv * 2 - 1</c>). Vulkan's rows run up with clip y;
    /// Metal's (<see cref="_flipY"/>) run down, so those passes see the clip y negated and are given the negated axis: <c>-up * -y</c> is the true ray. The
    /// shafts' atlases follow, built and read through the same <c>vUv</c> and axis.
    /// </summary>
    Vector3 UpAxis(in Matrix4x4 rotation) =>
        _flipY ? new Vector3(-rotation.M12, -rotation.M22, -rotation.M32) : new Vector3(rotation.M12, rotation.M22, rotation.M32);

    /// <summary>
    /// Binds <paramref name="texture"/> to <paramref name="slot"/> of <paramref name="program"/> through <paramref name="sampler"/>, or a stand-in
    /// where it is null (a layer this frame does not use); nothing where the program has no such sampler.
    /// </summary>
    void BindOrDummy(LegacyProgram program, SamplerSlot slot, GpuTexture? texture, SampledTexture sampler)
    {
        if (!slot.IsValid) return;
        program.Bind(slot, texture is null ? _ctx.Dummy(program.SamplerInfo(slot)) : sampler with { View = texture.View() });
    }

    #endregion

    #region Targets

    /// <summary>
    /// A clamped sampler with the GL filters <paramref name="min"/> and <paramref name="mag"/>, no LOD bias.
    /// </summary>
    SampledTexture Sample(TextureMinFilter min, TextureMagFilter mag) =>
        new(_ctx.Samplers.Get(SamplerDesc.FromGl(min, mag, TextureWrapMode.ClampToEdge, TextureWrapMode.ClampToEdge, TextureWrapMode.Repeat,
            false, DepthFunction.Lequal, false, 1, false, 0)), default);

    /// <summary>
    /// Notes the scene size; a new one drops the SSAO targets.
    /// </summary>
    void EnsureScene(int w, int h)
    {
        if (w == _sceneWidth && h == _sceneHeight) return;
        _sceneWidth = w;
        _sceneHeight = h;

        // SSAO targets are made at the first ApplyScene/End for this size.
        _aoA?.Dispose();
        _aoB?.Dispose();
        _aoOccluders?.Dispose();
        _layerHalf?.Dispose();
        _aoA = _aoB = _aoOccluders = _layerHalf = null;
    }

    /// <summary>
    /// Notes the display size; a new one drops the LDR, FXAA and SMAA targets.
    /// </summary>
    void EnsureDisplay(int w, int h)
    {
        if (w == _displayWidth && h == _displayHeight) return;
        _displayWidth = w;
        _displayHeight = h;
        _ldr?.Dispose();
        _ldrFxaa?.Dispose();
        _smaaEdges?.Dispose();
        _smaaWeights?.Dispose();
        _ldr = _ldrFxaa = _smaaEdges = _smaaWeights = null;
    }

    /// <summary>
    /// Makes the exposure targets once, and the LDR, FXAA and SMAA targets the options need.
    /// </summary>
    void MakeTargets(PostOptions o, bool temporal)
    {
        if (_luminanceTarget is null)
        {
            _luminanceTarget = _ctx.CreateTexture(new TextureDesc(InternalFormat.R16F, LuminanceSize, LuminanceSize, LuminanceLevels,
                Use: TextureUse.ColourTarget | TextureUse.Sampled | TextureUse.TransferSrc | TextureUse.TransferDst, Name: "post luminance"));
            _adaptA = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rg32F, 1, 1,
                Use: TextureUse.ColourTarget | TextureUse.Sampled | TextureUse.TransferSrc, Name: "post exposure adapted"));
            _adaptB = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rg32F, 1, 1,
                Use: TextureUse.ColourTarget | TextureUse.Sampled | TextureUse.TransferSrc, Name: "post exposure adapted"));
            (_adaptedValid, _adaptedFrames) = (false, 0);
        }
        if (_displayWidth <= 0 || _displayHeight <= 0) return;

        // The pictures between the composite and the target carry the highlights in HDR output.
        var ldrFormat = o.HdrPeak > 1 ? InternalFormat.Rgba16F : InternalFormat.Rgba8;
        if ((_ldr is not null && _ldr.Desc.Format != ldrFormat) || (_ldrFxaa is not null && _ldrFxaa.Desc.Format != ldrFormat))
        {
            _ldr?.Dispose();
            _ldrFxaa?.Dispose();
            _ldr = _ldrFxaa = null;
        }

        // LDR and FXAA targets only exist when the composite actually needs them: a temporal upscaler bypasses both, and SMAA is not allocated
        // unless it is the selected anti-aliasing path. This keeps MetalFX from carrying ~60 MiB of never-bound display-size textures.
        bool wantLdr = o.HeatHaze || (!temporal && (o.Fxaa || o.Smaa));
        if (wantLdr && _ldr is null)
        {
            _ldr = _ctx.CreateTexture(new TextureDesc(ldrFormat, _displayWidth, _displayHeight,
                Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "post ldr"));
        }
        if (wantLdr && !temporal && (o.Fxaa || o.Smaa) && _ldrFxaa is null)
        {
            _ldrFxaa = _ctx.CreateTexture(new TextureDesc(ldrFormat, _displayWidth, _displayHeight,
                Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "post ldr fxaa"));
        }
        if (!temporal && o.Smaa) _smaaLookup.Ensure();
        if (!temporal && o.Smaa && _smaaEdges is null)
        {
            _smaaEdges = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba8, _displayWidth, _displayHeight,
                Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "post smaa edges"));
            _smaaWeights = _ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba8, _displayWidth, _displayHeight,
                Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "post smaa weights"));
        }
    }

    /// <summary>
    /// Uploads a heat haze texture: BC1 as it is, else decoded to RGBA8, with its mips.
    /// </summary>
    GpuTexture HazeTexture(DdsFile dds, string name)
    {
        bool bc1 = dds.Format == DdsFormat.Bc1;
        var top = dds.Surface(0, 0);
        var format = bc1 ? InternalFormat.CompressedRgbaS3TcDxt1Ext : InternalFormat.Rgba8;
        using var batch = _ctx.Uploads.Begin();
        var texture = batch.Create(new TextureDesc(format, top.Width, top.Height, dds.MipCount, Name: name));
        for (int level = 0; level < dds.MipCount; level++)
        {
            if (bc1)
            {
                var s = dds.Surface(0, level);
                batch.Write(texture, level, 0, new PixelRect(0, 0, (uint)s.Width, (uint)s.Height), dds.Data.AsSpan(s.Offset, s.Length));
            }
            else
            {
                var img = DdsDecoder.Decode(dds, 0, level);
                batch.Write(texture, level, 0, new PixelRect(0, 0, (uint)img.Width, (uint)img.Height), img.Pixels);
            }
        }
        return texture;
    }

    #endregion

    #region Passes and particles

    /// <summary>
    /// One fullscreen triangle of <paramref name="program"/> into <paramref name="target"/> (its uniforms and samplers set before).
    /// </summary>
    void Fullscreen(IGpuCommandList cmd, LegacyProgram program, GpuTexture target, int w, int h, DrawState? state = null,
        LoadOp load = LoadOp.DontCare) =>
        Fullscreen(cmd, program, target.Attachment(), target.Desc.Format, w, h, state, load);

    /// <summary>
    /// One fullscreen triangle of <paramref name="program"/> into <paramref name="attachment"/> (a texture's level) of <paramref name="format"/>.
    /// </summary>
    internal void Fullscreen(IGpuCommandList cmd, LegacyProgram program, GpuView attachment, InternalFormat format, int w, int h,
        DrawState? state = null, LoadOp load = LoadOp.DontCare)
    {
        var formats = new AttachmentFormats(format, InternalFormat.None);
        var s = state ?? DrawState.For(formats, false);
        if (!_pipelines.TryGetValue((program.Program, formats.Colour, s), out var desc))
        {
            _pipelines[(program.Program, formats.Colour, s)] = desc = s.Pipeline(program.Program, program.VertexLayout([]), PrimitiveType.Triangles,
                    formats, program.Name);
        }
        cmd.BeginRendering(new RenderingDesc(new RenderTarget(attachment, load, default), default, w, h));
        cmd.SetViewport(new PixelViewport(0, 0, w, h, 0, 1));
        cmd.SetScissor(new PixelRect(0, 0, (uint)w, (uint)h));
        cmd.SetRaster(CullMode.None, FrontFaceDirection.Ccw);
        cmd.SetDepth(false, false, DepthFunction.Always);
        cmd.SetDepthBias(false, 0, 0);
        cmd.BindPipeline(_ctx.Pipelines.Get(desc));
        program.Flush(cmd);
        cmd.Draw(3);
        cmd.EndRendering();
        cmd.Order();
    }

    /// <summary>
    /// One fullscreen triangle of <paramref name="program"/> writing into two colour targets (<paramref name="first"/> and <paramref name="second"/>).
    /// </summary>
    internal void FullscreenBoth(IGpuCommandList cmd, LegacyProgram program, GpuTexture first, GpuTexture second, int w, int h)
    {
        var formats = new AttachmentFormats(first.Desc.Format, InternalFormat.None, Extra: second.Desc.Format);
        var s = DrawState.For(formats, false);
        if (!_pipelinesBoth.TryGetValue((program.Program, formats.Colour, formats.Extra, s), out var desc))
        {
            _pipelinesBoth[(program.Program, formats.Colour, formats.Extra, s)] = desc = s.Pipeline(program.Program, program.VertexLayout([]),
                PrimitiveType.Triangles, formats, program.Name);
        }
        cmd.BeginRendering(new RenderingDesc(new RenderTarget(first.Attachment(), LoadOp.DontCare, default), default, w, h,
            Extra: new RenderTarget(second.Attachment(), LoadOp.DontCare, default)));
        cmd.SetViewport(new PixelViewport(0, 0, w, h, 0, 1));
        cmd.SetScissor(new PixelRect(0, 0, (uint)w, (uint)h));
        cmd.SetRaster(CullMode.None, FrontFaceDirection.Ccw);
        cmd.SetDepth(false, false, DepthFunction.Always);
        cmd.SetDepthBias(false, 0, 0);
        cmd.BindPipeline(_ctx.Pipelines.Get(desc));
        program.Flush(cmd);
        cmd.Draw(3);
        cmd.EndRendering();
        cmd.Order();
    }

    /// <summary>
    /// The low-resolution particles' depth pass: the scene's depth reduced to the target's size, each block's nearest (<paramref name="layer"/> 1) or
    /// farthest (2) depth (<see cref="PostProcessShaders.ParticleDepth"/>). The caller opens the native segment and gives the target; this draws a
    /// fullscreen triangle with no colour attachment.
    /// </summary>
    public void ParticleDepth(IGpuCommandList cmd, GpuTexture sceneDepth, GpuTexture target, int fullWidth, int fullHeight, int divisor,
        GpuTexture? colour = null, int layer = 1, float near = 1, float far = 1000)
    {
        var d = _particleDepthP;
        d.P.Bind(d.Depth, _pointSampler with { View = sceneDepth.View() });
        d.P.Set(d.FullSize, (float)fullWidth, (float)fullHeight);
        d.P.Set(d.Div, (float)divisor);
        d.P.Set(d.Layer, layer);
        d.P.Set(d.Planes, near, far);
        FullscreenDepth(cmd, d.P, target, colour, target.Desc.Width, target.Desc.Height);
    }

    /// <summary>
    /// The low-resolution accumulations (drawn against each block's nearest and farthest depth) upsampled over the scene (depth-aware, as the Vulkan
    /// chain).
    /// </summary>
    public void ParticleComposite(IGpuCommandList cmd, GpuTexture accum, GpuTexture lowDepth, GpuTexture accumFar, GpuTexture lowDepthFar,
        GpuTexture sceneDepth,
        GpuTexture scene, int divisor, float near, float far)
    {
        var c = _particleCompositeP;
        c.P.Bind(c.Accum, _plainSampler with { View = accum.View() });
        c.P.Bind(c.LowDepth, _pointSampler with { View = lowDepth.View() });
        c.P.Bind(c.AccumFar, _plainSampler with { View = accumFar.View() });
        c.P.Bind(c.LowDepthFar, _pointSampler with { View = lowDepthFar.View() });
        c.P.Bind(c.Depth, _pointSampler with { View = sceneDepth.View() });
        c.P.Set(c.LowSize, (float)accum.Desc.Width, (float)accum.Desc.Height);
        c.P.Set(c.NearPlanes, near, far);
        c.P.Set(c.Div, (float)divisor);
        c.P.Set(c.Scale, 1f);   // over the scene, at its size
        c.P.Set(c.Footprint, 0);
        var formats = new AttachmentFormats(scene.Desc.Format, InternalFormat.None);
        var state = DrawState.For(formats, false) with
        {
            Blend = new BlendState(true, BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha),
            ColourMask = DrawState.Rgb,
        };
        Fullscreen(cmd, c.P, scene, scene.Desc.Width, scene.Desc.Height, state, LoadOp.Load);
    }

    /// <summary>
    /// A depth-only fullscreen triangle (the low-resolution particle depth pass); a colour target keeps Metal's pipeline valid (the shader writes
    /// black).
    /// </summary>
    void FullscreenDepth(IGpuCommandList cmd, LegacyProgram program, GpuTexture target, GpuTexture? colour, int w, int h)
    {
        var formats = new AttachmentFormats(colour?.Desc.Format ?? InternalFormat.None, target.Desc.Format);
        var state = DrawState.For(formats, false, depthTest: true, depthWrite: true, compare: DepthFunction.Always);
        if (!_pipelines.TryGetValue((program.Program, formats.Colour, state), out var desc))
        {
            _pipelines[(program.Program, formats.Colour, state)] = desc = state.Pipeline(program.Program, program.VertexLayout([]),
                PrimitiveType.Triangles, formats, program.Name);
        }
        cmd.BeginRendering(new RenderingDesc(colour is null ? default : new RenderTarget(colour.Attachment(), LoadOp.Clear, default),
            new RenderTarget(target.Attachment(), LoadOp.Clear, default, DepthConvention.Clear), w, h));
        cmd.SetViewport(new PixelViewport(0, 0, w, h, 0, 1));
        cmd.SetScissor(new PixelRect(0, 0, (uint)w, (uint)h));
        cmd.SetRaster(CullMode.None, FrontFaceDirection.Ccw);
        cmd.SetDepth(true, true, DepthFunction.Always);
        cmd.SetDepthBias(false, 0, 0);
        cmd.BindPipeline(_ctx.Pipelines.Get(desc));
        program.Flush(cmd);
        cmd.Draw(3);
        cmd.EndRendering();
        cmd.Order();
    }

    #endregion

    #region Mod passes (PostPassRunner)

    /// <summary>
    /// The code mods' post passes (docs/modding.md "Post passes"), made the first frame a mod has any.
    /// </summary>
    PostPassRunner? _modPasses;

    /// <summary>
    /// The segment and the frame's target <see cref="DrawModPass"/> draws with, set while the passes run.
    /// </summary>
    IGpuCommandList? _modCmd;

    /// <summary>
    /// See <see cref="_modCmd"/>.
    /// </summary>
    GpuTexture? _modFinal;

    /// <summary>
    /// <see cref="DrawModPass"/> as the runner calls it, made once.
    /// </summary>
    PostPassDraw? _modDraw;

    /// <summary>
    /// Readies the mods' passes of a stage for a picture of the size and format; how many draw this frame. None in a tile of a larger picture.
    /// </summary>
    int BeginModPasses(PostStage stage, PostOptions o, in PostPassView view, int width, int height, InternalFormat format)
    {
        if (o.ModPasses is not { } passes || !ViewWindow.Current.IsWhole) return 0;

        _modPasses ??= new PostPassRunner(_ctx, _vertex, topDown: _flipY);
        return _modPasses.Begin(stage, passes, view, width, height, format);
    }

    /// <summary>
    /// The scene after the mods' scene passes, or <paramref name="scene"/> when none is on.
    /// </summary>
    GpuTexture RunScenePasses(IGpuCommandList cmd, GpuTexture scene, PostOptions o, in PostPassView view)
    {
        if (BeginModPasses(PostStage.Scene, o, view, scene.Desc.Width, scene.Desc.Height, scene.Desc.Format) == 0) return scene;

        _modCmd = cmd;
        var picture = _modPasses!.Run(PostStage.Scene, scene, view, toTarget: false, _modDraw ??= DrawModPass)!;
        _modCmd = null;

        return picture;
    }

    /// <summary>
    /// One mod pass drawn into its picture, or into the frame's target (<paramref name="target"/> null). Metal's chain takes no GPU times.
    /// </summary>
    void DrawModPass(LegacyProgram p, GpuTexture? target, string stamp)
    {
        var into = target ?? _modFinal!;
        Fullscreen(_modCmd!, p, into, into.Desc.Width, into.Desc.Height);
    }

    #endregion

    /// <summary>
    /// Frees the targets, the textures, the programs and the passes.
    /// </summary>
    public void Dispose()
    {
        _modPasses?.Dispose();
        _letterboxProgram?.Dispose();
        _cloudCompositeP?.P.Dispose();
        _luminanceTarget?.Dispose();
        _adaptA?.Dispose();
        _adaptB?.Dispose();
        _ldr?.Dispose();
        _ldrFxaa?.Dispose();
        _smaaEdges?.Dispose();
        _smaaWeights?.Dispose();
        _aoA?.Dispose();
        _aoB?.Dispose();
        _aoOccluders?.Dispose();
        _layerHalf?.Dispose();
        _shaftInjected?.Dispose();
        _shaftLight?.Dispose();
        _shaftScatter?.Dispose();
        if (_shaftScan is { } scan) _ctx.Shaders.Dispose(scan.Program);
        _flowTexture?.Dispose();
        _perturbationTexture?.Dispose();
        _composite.Dispose();
        _luminance.Dispose();
        _adapt.Dispose();
        _ssao.P.Dispose();
        _blur.P.Dispose();
        _apply.P.Dispose();
        _gtao.Dispose();
        _shaftInjectP.P.Dispose();
        _shaftIntegrateP.P.Dispose();
        _shaftScatterP.P.Dispose();
        _layersHalfP.P.Dispose();
        _sceneLayersP.P.Dispose();
        _sceneLayersGtaoP.P.Dispose();
        _occludersP.P.Dispose();
        _fxaa.P.Dispose();
        _stretch.P.Dispose();
        _smaa.Dispose();
        _smaaLookup.Dispose();
        _haze.P.Dispose();
        _particleDepthP.P.Dispose();
        _particleCompositeP.P.Dispose();
        _particleCoverageP.P.Dispose();
    }

    #region Pass classes

    /// <summary>
    /// One full-screen program: the vertex shader given with a fragment shader.
    /// </summary>
    abstract class Pass(IGpuContext ctx, string vertex, string fragment, string name)
    {
        /// <summary>
        /// The program.
        /// </summary>
        public readonly LegacyProgram P = LegacyProgram.Create(ctx, vertex, fragment, name);
    }

    /// <summary>
    /// The SSAO (<see cref="PostProcessShaders.Ssao"/>).
    /// </summary>
    sealed class SsaoPass : Pass
    {
        /// <summary>
        /// The program's samplers <c>uDepth</c>, <c>uOccluders</c>.
        /// </summary>
        public readonly SamplerSlot Depth, Occluders;
        /// <summary>
        /// The program's uniforms <c>uTan</c>, <c>uNearFar</c>, <c>uSize</c>, <c>uRadius</c>, <c>uStrength</c>, <c>uFadeStart</c>, <c>uFadeEnd</c>,
        /// <c>uRight</c>, <c>uUp</c>, <c>uBack</c>, <c>uSsaoEye</c>, <c>uCharacterOccluder</c>, <c>uWaterY</c>, <c>uContact</c>, <c>uSsaoTaps</c>,
        /// <c>uOccluderSize</c>.
        /// </summary>
        public readonly UniformHandle Tan, NearFar, Size, Radius, Strength, FadeStart, FadeEnd, Right, Up, Back, Eye, CharacterOccluder, WaterY,
            Contact, Taps, OccluderSize;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public SsaoPass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.Ssao, "post ssao")
        {
            (Depth, Occluders, OccluderSize) = (P.Sampler("uDepth"), P.Sampler("uOccluders"), P.Uniform("uOccluderSize"));
            (CharacterOccluder, WaterY) = (P.Uniform("uCharacterOccluder"), P.Uniform("uWaterY"));
            (Tan, NearFar, Size, Radius, Strength, FadeStart, FadeEnd) = (P.Uniform("uTan"), P.Uniform("uNearFar"), P.Uniform("uSize"),
                P.Uniform("uRadius"), P.Uniform("uStrength"), P.Uniform("uFadeStart"), P.Uniform("uFadeEnd"));
            (Right, Up, Back, Eye) = (P.Uniform("uRight"), P.Uniform("uUp"), P.Uniform("uBack"), P.Uniform("uSsaoEye"));
            (Contact, Taps) = (P.Uniform("uContact"), P.Uniform("uSsaoTaps"));
        }
    }

    /// <summary>
    /// Volumetric clouds composited over distant opaque geometry (<see cref="PostProcessShaders.CloudComposite"/>).
    /// </summary>
    sealed class CloudCompositePass : Pass
    {
        /// <summary>
        /// The program's samplers <c>uNearDepth</c>, <c>uClouds</c>.
        /// </summary>
        public readonly SamplerSlot NearDepth, Clouds;
        /// <summary>
        /// The program's uniforms <c>uNearPlanes</c>, <c>uTan</c>, <c>uRight</c>, <c>uUp</c>, <c>uBack</c>, <c>uEye</c>, <c>uCloudSlab</c>.
        /// </summary>
        public readonly UniformHandle NearPlanes, Tan, Right, Up, Back, Eye, CloudSlab;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public CloudCompositePass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.CloudComposite, "post cloud composite")
        {
            (NearDepth, Clouds) = (P.Sampler("uNearDepth"), P.Sampler("uClouds"));
            (NearPlanes, Tan, Right, Up, Back, Eye, CloudSlab) = (P.Uniform("uNearPlanes"), P.Uniform("uTan"),
                P.Uniform("uRight"), P.Uniform("uUp"), P.Uniform("uBack"), P.Uniform("uEye"), P.Uniform("uCloudSlab"));
        }
    }

    /// <summary>
    /// The SSAO's blur (<see cref="PostProcessShaders.SsaoBlur"/>).
    /// </summary>
    sealed class BlurPass : Pass
    {
        /// <summary>
        /// The program's samplers <c>uAo</c>, <c>uMask</c>.
        /// </summary>
        public readonly SamplerSlot Ao, Mask;
        /// <summary>
        /// The program's uniforms <c>uStep</c>, <c>uCharacterAo</c>.
        /// </summary>
        public readonly UniformHandle Step, CharacterAo;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public BlurPass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.SsaoBlur, "post ssao blur") =>
            (Ao, Mask, Step, CharacterAo) = (P.Sampler("uAo"), P.Sampler("uMask"), P.Uniform("uStep"), P.Uniform("uCharacterAo"));
    }

    /// <summary>
    /// The occlusion multiplied into the scene colour (<see cref="PostProcessShaders.SsaoApply"/>).
    /// </summary>
    sealed class ApplyPass : Pass
    {
        /// <summary>
        /// The program's sampler <c>uAo</c>.
        /// </summary>
        public readonly SamplerSlot Ao;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public ApplyPass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.SsaoApply, "post ssao apply") =>
            Ao = P.Sampler("uAo");
    }

    /// <summary>
    /// A light shafts pass: the grid's shared uniforms.
    /// </summary>
    abstract class ShaftPass : Pass
    {
        /// <summary>
        /// The program's uniforms <c>uShaftGrid</c>, <c>uShaftRange</c>, <c>uShaftEye</c>, <c>uShaftTan</c>, <c>uShaftRight</c>, <c>uShaftUp</c>,
        /// <c>uShaftBack</c>.
        /// </summary>
        public readonly UniformHandle Grid, Range, Eye, Tan, Right, Up, Back;
        /// <summary>
        /// Compiles the program and resolves the shared uniforms.
        /// </summary>
        protected ShaftPass(IGpuContext ctx, string vertex, string fragment, string name) : base(ctx, vertex, fragment, name)
        {
            (Grid, Range, Eye, Tan) = (P.Uniform("uShaftGrid"), P.Uniform("uShaftRange"), P.Uniform("uShaftEye"), P.Uniform("uShaftTan"));
            (Right, Up, Back) = (P.Uniform("uShaftRight"), P.Uniform("uShaftUp"), P.Uniform("uShaftBack"));
        }
    }

    /// <summary>
    /// The shafts' inject pass (<see cref="LightShaftShaders.Inject"/>).
    /// </summary>
    sealed class ShaftInjectPass : ShaftPass
    {
        /// <summary>
        /// The program's uniform <c>uShaftSamples</c>.
        /// </summary>
        public readonly UniformHandle Samples;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public ShaftInjectPass(IGpuContext ctx, string vertex) : base(ctx, vertex, LightShaftShaders.Inject, "post shafts inject") =>
            Samples = P.Uniform("uShaftSamples");
    }

    /// <summary>
    /// The shafts' integrate pass (<see cref="LightShaftShaders.Integrate"/>).
    /// </summary>
    sealed class ShaftIntegratePass : ShaftPass
    {
        /// <summary>
        /// The program's sampler <c>uShaftInjected</c>.
        /// </summary>
        public readonly SamplerSlot Injected;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public ShaftIntegratePass(IGpuContext ctx, string vertex) : base(ctx, vertex, LightShaftShaders.Integrate, "post shafts integrate") =>
            Injected = P.Sampler("uShaftInjected");
    }

    /// <summary>
    /// The shafts' scatter pass (<see cref="LightShaftShaders.Scatter"/>).
    /// </summary>
    sealed class ShaftScatterPass : ShaftPass
    {
        /// <summary>
        /// The program's sampler <c>uShaftInjected</c>.
        /// </summary>
        public readonly SamplerSlot Injected;
        /// <summary>
        /// The program's uniform <c>uShaftAir</c>.
        /// </summary>
        public readonly UniformHandle Air;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public ShaftScatterPass(IGpuContext ctx, string vertex) : base(ctx, vertex, LightShaftShaders.Scatter, "post shafts scatter") =>
            (Injected, Air) = (P.Sampler("uShaftInjected"), P.Uniform("uShaftAir"));
    }

    /// <summary>
    /// A merged scene layers pass: the ray and distance rebuild, the shafts' camera and grid, and the fog's shadow from the shafts' first atlas.
    /// </summary>
    abstract class LayerPass : Pass
    {
        /// <summary>
        /// The program's samplers <c>uNearDepth</c>, <c>uShaftInjected</c>, <c>uShaftLight</c>, <c>uShaftScatter</c>.
        /// </summary>
        public readonly SamplerSlot NearDepth, ShaftInjected, Light, Scatter;
        /// <summary>
        /// The program's uniforms <c>uNearPlanes</c>, <c>uWaterY</c>, <c>uFullSize</c>, <c>uShaftGrid</c>, <c>uShaftRange</c>, <c>uShaftEye</c>,
        /// <c>uShaftRight</c>, <c>uShaftUp</c>, <c>uShaftBack</c>, <c>uShaftTan</c>, <c>uShaftFog</c>, <c>uShaftAtlas</c>, <c>uShaftParams</c>,
        /// <c>uShaftAir</c>, <c>uLayers</c>.
        /// </summary>
        public readonly UniformHandle NearPlanes, WaterY, FullSize, Grid, Range, Eye, Right, Up, Back, Tan, ShaftFog, Atlas, Params, Air, Layers;
        /// <summary>
        /// Compiles the program and resolves the shared handles.
        /// </summary>
        protected LayerPass(IGpuContext ctx, string vertex, string fragment, string name) : base(ctx, vertex, fragment, name)
        {
            (NearDepth, ShaftInjected, Light, Scatter) = (P.Sampler("uNearDepth"), P.Sampler("uShaftInjected"), P.Sampler("uShaftLight"),
                P.Sampler("uShaftScatter"));
            (NearPlanes, WaterY, FullSize) = (P.Uniform("uNearPlanes"), P.Uniform("uWaterY"), P.Uniform("uFullSize"));
            (Grid, Range, Eye, Tan, ShaftFog) = (P.Uniform("uShaftGrid"), P.Uniform("uShaftRange"), P.Uniform("uShaftEye"),
                P.Uniform("uShaftTan"), P.Uniform("uShaftFog"));
            (Right, Up, Back) = (P.Uniform("uShaftRight"), P.Uniform("uShaftUp"), P.Uniform("uShaftBack"));
            (Atlas, Params, Air, Layers) = (P.Uniform("uShaftAtlas"), P.Uniform("uShaftParams"), P.Uniform("uShaftAir"), P.Uniform("uLayers"));
        }
    }

    /// <summary>
    /// The layers at half the render size (<see cref="PostProcessShaders.LayersHalf"/>).
    /// </summary>
    sealed class LayersHalfPass(IGpuContext ctx, string vertex) : LayerPass(ctx, vertex, PostProcessShaders.LayersHalf, "post layers half");

    /// <summary>
    /// The merged pass over the scene colour (<see cref="PostProcessShaders.SceneLayers"/>).
    /// </summary>
    sealed class SceneLayersPass : LayerPass
    {
        /// <summary>
        /// The program's samplers <c>uLayerHalf</c>, <c>uAo</c>.
        /// </summary>
        public readonly SamplerSlot Half, Ao;
        /// <summary>
        /// The program's uniform <c>uHalf</c>: which layers the half-size texture holds.
        /// </summary>
        public readonly UniformHandle HalfHolds;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public SceneLayersPass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.SceneLayers, "post scene layers")
        {
            (Half, Ao) = (P.Sampler("uLayerHalf"), P.Sampler("uAo"));
            HalfHolds = P.Uniform("uHalf");
        }
    }

    /// <summary>
    /// The merged shafts, fog volumes and GTAO pass over the scene colour (<see cref="PostProcessShaders.SceneLayersGtao"/>).
    /// </summary>
    sealed class SceneLayersGtaoPass : LayerPass
    {
        /// <summary>
        /// The program's samplers <c>uLayerHalf</c>, <c>uAo</c>.
        /// </summary>
        public readonly SamplerSlot Half, Ao;
        /// <summary>
        /// The program's uniforms <c>uHalf</c>, <c>uAoSize</c>, <c>uCurve</c>.
        /// </summary>
        public readonly UniformHandle HalfHolds, AoSize, Curve;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public SceneLayersGtaoPass(IGpuContext ctx, string vertex)
            : base(ctx, vertex, PostProcessShaders.SceneLayersGtao, "post scene layers gtao")
        {
            (Half, Ao) = (P.Sampler("uLayerHalf"), P.Sampler("uAo"));
            (HalfHolds, AoSize, Curve) = (P.Uniform("uHalf"), P.Uniform("uAoSize"), P.Uniform("uCurve"));
        }
    }

    /// <summary>
    /// The SSAO's occluders at its half size (<see cref="PostProcessShaders.SsaoOccluders"/>).
    /// </summary>
    sealed class OccludersPass : Pass
    {
        /// <summary>
        /// The program's samplers <c>uDepth</c>, <c>uScene</c>.
        /// </summary>
        public readonly SamplerSlot Depth, Scene;
        /// <summary>
        /// The program's uniforms <c>uNearFar</c>, <c>uSize</c>, <c>uCharacters</c>.
        /// </summary>
        public readonly UniformHandle NearFar, Size, Characters;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public OccludersPass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.SsaoOccluders, "post ssao occluders")
        {
            (Depth, Scene) = (P.Sampler("uDepth"), P.Sampler("uScene"));
            (NearFar, Size, Characters) = (P.Uniform("uNearFar"), P.Uniform("uSize"), P.Uniform("uCharacters"));
        }
    }

    /// <summary>
    /// The game's FXAA (<see cref="PostProcessShaders.Fxaa"/>).
    /// </summary>
    sealed class FxaaPass : Pass
    {
        /// <summary>
        /// The program's sampler <c>uImage</c>.
        /// </summary>
        public readonly SamplerSlot Image;
        /// <summary>
        /// The program's uniform <c>uTexel</c>.
        /// </summary>
        public readonly UniformHandle Texel;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public FxaaPass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.Fxaa, "post fxaa") =>
            (Image, Texel) = (P.Sampler("uImage"), P.Uniform("uTexel"));
    }

    /// <summary>
    /// The stretch (<see cref="PostProcessShaders.Stretch"/>).
    /// </summary>
    sealed class StretchPass : Pass
    {
        /// <summary>
        /// The program's sampler <c>uImage</c>.
        /// </summary>
        public readonly SamplerSlot Image;
        /// <summary>
        /// Compiles the program and resolves its sampler.
        /// </summary>
        public StretchPass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.Stretch, "post stretch") =>
            Image = P.Sampler("uImage");
    }

    /// <summary>
    /// SMAA's three passes, with the seam's flipped vertex shader on Metal.
    /// </summary>
    sealed class SmaaPasses
    {
        /// <summary>
        /// The edges, weights and blend programs.
        /// </summary>
        public readonly LegacyProgram Edges, Weights, Blend;
        /// <summary>
        /// The samplers: the edges pass's <c>uImage</c>, the weights pass's <c>uEdges</c>, <c>uArea</c> and <c>uSearch</c>, the blend pass's
        /// <c>uImage</c> and <c>uWeights</c>.
        /// </summary>
        public readonly SamplerSlot EdgesImage, WeightsEdges, WeightsArea, WeightsSearch, BlendImage, BlendWeights;
        /// <summary>
        /// The edges pass's <c>uThreshold</c> and the weights pass's <c>uMaxSteps</c>.
        /// </summary>
        public readonly UniformHandle Threshold, MaxSteps;
        /// <summary>
        /// Compiles the three programs and resolves their samplers.
        /// </summary>
        public SmaaPasses(IGpuContext ctx, string vertex)
        {
            Edges = LegacyProgram.Create(ctx, vertex, PostProcessShaders.SmaaEdges, "post smaa edges");
            Weights = LegacyProgram.Create(ctx, vertex, PostProcessShaders.SmaaWeights, "post smaa weights");
            Blend = LegacyProgram.Create(ctx, vertex, PostProcessShaders.SmaaBlend, "post smaa blend");
            (EdgesImage, WeightsEdges) = (Edges.Sampler("uImage"), Weights.Sampler("uEdges"));
            (WeightsArea, WeightsSearch) = (Weights.Sampler("uArea"), Weights.Sampler("uSearch"));
            (Threshold, MaxSteps) = (Edges.Uniform("uThreshold"), Weights.Uniform("uMaxSteps"));
            (BlendImage, BlendWeights) = (Blend.Sampler("uImage"), Blend.Sampler("uWeights"));
        }

        /// <summary>
        /// Frees the three programs.
        /// </summary>
        public void Dispose() { Edges.Dispose(); Weights.Dispose(); Blend.Dispose(); }
    }

    /// <summary>
    /// The game's heat haze (<see cref="PostProcessShaders.HeatHaze"/>).
    /// </summary>
    sealed class HeatHazePass : Pass
    {
        /// <summary>
        /// The program's samplers <c>uFlow</c>, <c>uPerturbation</c>, <c>uDepth</c>, <c>uImage</c>.
        /// </summary>
        public readonly SamplerSlot Flow, Perturbation, Depth, Image;
        /// <summary>
        /// The program's uniforms <c>uPhase</c>, <c>uAmount</c>, <c>uTan</c>, <c>uNearFar</c>, <c>uFarClip</c>, <c>uHasDepth</c>.
        /// </summary>
        public readonly UniformHandle Phase, Amount, Tan, NearFar, FarClip, HasDepth;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public HeatHazePass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.HeatHaze, "post heat haze")
        {
            (Flow, Perturbation, Depth, Image) = (P.Sampler("uFlow"), P.Sampler("uPerturbation"), P.Sampler("uDepth"), P.Sampler("uImage"));
            (Phase, Amount, Tan, NearFar, FarClip, HasDepth) = (P.Uniform("uPhase"), P.Uniform("uAmount"), P.Uniform("uTan"), P.Uniform("uNearFar"),
                P.Uniform("uFarClip"), P.Uniform("uHasDepth"));
        }
    }

    /// <summary>
    /// The low-resolution particles' depth downsample (<see cref="PostProcessShaders.ParticleDepth"/>).
    /// </summary>
    sealed class ParticleDepthPass : Pass
    {
        /// <summary>
        /// The program's sampler <c>uDepth</c>.
        /// </summary>
        public readonly SamplerSlot Depth;
        /// <summary>
        /// The program's uniforms <c>uFullSize</c>, <c>uDiv</c>, <c>uLayer</c>, <c>uPlanes</c>.
        /// </summary>
        public readonly UniformHandle FullSize, Div, Layer, Planes;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public ParticleDepthPass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.ParticleDepth, "post particle depth") =>
            (Depth, FullSize, Div, Layer, Planes) = (P.Sampler("uDepth"), P.Uniform("uFullSize"), P.Uniform("uDiv"), P.Uniform("uLayer"),
                    P.Uniform("uPlanes"));
    }

    /// <summary>
    /// The low-resolution particles over the scene (<see cref="PostProcessShaders.ParticleComposite"/>).
    /// </summary>
    sealed class ParticleCompositePass : Pass
    {
        /// <summary>
        /// The program's samplers <c>uAccum</c>, <c>uLowDepth</c>, <c>uAccumFar</c>, <c>uLowDepthFar</c>, <c>uDepth</c>.
        /// </summary>
        public readonly SamplerSlot Accum, LowDepth, AccumFar, LowDepthFar, Depth;
        /// <summary>
        /// The program's uniforms <c>uLowSize</c>, <c>uNearPlanes</c>, <c>uDiv</c>, <c>uScale</c>, <c>uFootprint</c>.
        /// </summary>
        public readonly UniformHandle LowSize, NearPlanes, Div, Scale, Footprint;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public ParticleCompositePass(IGpuContext ctx, string vertex) : base(ctx, vertex,
            PostProcessShaders.ParticleComposite, "post particle composite")
        {
            (Accum, LowDepth, Depth) = (P.Sampler("uAccum"), P.Sampler("uLowDepth"), P.Sampler("uDepth"));
            (AccumFar, LowDepthFar) = (P.Sampler("uAccumFar"), P.Sampler("uLowDepthFar"));
            (LowSize, NearPlanes, Div) = (P.Uniform("uLowSize"), P.Uniform("uNearPlanes"), P.Uniform("uDiv"));
            (Scale, Footprint) = (P.Uniform("uScale"), P.Uniform("uFootprint"));
        }
    }

    /// <summary>
    /// The low-resolution particles' coverage for the reactive mask (<see cref="PostProcessShaders.ParticleCoverage"/>).
    /// </summary>
    sealed class ParticleCoveragePass : Pass
    {
        /// <summary>
        /// The program's samplers <c>uAccum</c>, <c>uLowDepth</c>, <c>uAccumFar</c>, <c>uLowDepthFar</c>, <c>uDepth</c>.
        /// </summary>
        public readonly SamplerSlot Accum, LowDepth, AccumFar, LowDepthFar, Depth;
        /// <summary>
        /// The program's uniforms <c>uLowSize</c>, <c>uNearPlanes</c>, <c>uDiv</c>, <c>uFullSize</c>, <c>uLimit</c>.
        /// </summary>
        public readonly UniformHandle LowSize, NearPlanes, Div, FullSize, Limit;
        /// <summary>
        /// Compiles the program and resolves its handles.
        /// </summary>
        public ParticleCoveragePass(IGpuContext ctx, string vertex) : base(ctx, vertex, PostProcessShaders.ParticleCoverage, "post particle coverage")
        {
            (Accum, LowDepth, Depth) = (P.Sampler("uAccum"), P.Sampler("uLowDepth"), P.Sampler("uDepth"));
            (AccumFar, LowDepthFar) = (P.Sampler("uAccumFar"), P.Sampler("uLowDepthFar"));
            (LowSize, NearPlanes, Div, FullSize, Limit) = (P.Uniform("uLowSize"), P.Uniform("uNearPlanes"), P.Uniform("uDiv"),
                P.Uniform("uFullSize"), P.Uniform("uLimit"));
        }
    }

    #endregion
}