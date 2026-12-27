using Meitou.Game.Rendering.Frame;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;

using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;

namespace Meitou.Game.Rendering.Post;

/// <summary>
/// Ground-truth ambient occlusion (<c>gtao</c>; docs/render-post.md "GTAO"), a separate program from the SSAO: the same targets, mask and blur. It
/// goes onto the scene by its own pass, after the merged layers: that pass upsamples by depth and multiplies a colour, which the merged pass's grey
/// factor cannot carry.
/// </summary>
public sealed unsafe partial class PostProcess
{
    #region GTAO pass programs

    /// <summary>
    /// The horizon search (<see cref="GtaoShaders.Gather"/>).
    /// </summary>
    sealed class GtaoGatherPass : FullscreenProgram
    {
        /// <summary>
        /// The packed depth and the GI resolve's surface target.
        /// </summary>
        public readonly SamplerSlot Packed, Surface;

        /// <summary>
        /// The coarsest level a tap may read and the reach a level rises by.
        /// </summary>
        public readonly UniformHandle Levels;

        /// <summary>
        /// The character's share as an occluder, the view, the reach, the march, the fade, the camera's axes and eye, the water's height.
        /// </summary>
        public readonly UniformHandle CharacterOccluder, Tan, NearFar, Size, Reach, March, FadeStart, FadeEnd, Right, Up, Back, Eye, WaterY;

        /// <summary>
        /// Compiles the gather, reading the surface target for its normals when <paramref name="surface"/>, and looks up its slots.
        /// </summary>
        public GtaoGatherPass(GpuContext gpu, bool surface) : this(gpu, GtaoShaders.Gather(surface), "post gtao")
        {
        }

        /// <summary>
        /// Compiles <paramref name="source"/>, a program with the gather's declarations (the blur's guide), and looks up its slots.
        /// </summary>
        public GtaoGatherPass(GpuContext gpu, string source, string name) : base(gpu, source, name)
        {
            (Packed, Surface) = (P.Sampler("uPacked"), P.Sampler("uSurface"));
            Levels = P.Uniform("uLevels");
            (CharacterOccluder, Tan, NearFar, Size) = (P.Uniform("uCharacterOccluder"), P.Uniform("uTan"), P.Uniform("uNearFar"), P.Uniform("uSize"));
            (Reach, March, FadeStart, FadeEnd) = (P.Uniform("uReach"), P.Uniform("uMarch"), P.Uniform("uFadeStart"), P.Uniform("uFadeEnd"));
            (Right, Up, Back, Eye, WaterY) = (P.Uniform("uRight"), P.Uniform("uUp"), P.Uniform("uBack"), P.Uniform("uGtaoEye"), P.Uniform("uWaterY"));
        }
    }

    /// <summary>
    /// The depth and characters' mask packed into one target (<see cref="GtaoShaders.Pack"/>).
    /// </summary>
    sealed class GtaoPackPass : FullscreenProgram
    {
        /// <summary>
        /// The scene depth, colour (its alpha marks characters), and optional surface target (fillet bit).
        /// </summary>
        public readonly SamplerSlot Depth, Scene, Surface;

        /// <summary>
        /// The scene depth's planes.
        /// </summary>
        public readonly UniformHandle NearFar;

        /// <summary>
        /// Compiles the pack and looks up its slots.
        /// </summary>
        public GtaoPackPass(GpuContext gpu, bool surface) : base(gpu, GtaoShaders.Pack(surface), "post gtao pack") =>
            (Depth, Scene, Surface, NearFar) = (P.Sampler("uDepth"), P.Sampler("uScene"), P.Sampler("uSurface"), P.Uniform("uNearFar"));
    }

    /// <summary>
    /// A coarser level of the packed depth (<see cref="GtaoShaders.DepthLevel"/>).
    /// </summary>
    sealed class GtaoDepthLevelPass : FullscreenProgram
    {
        /// <summary>
        /// The packed depth, read at the level before.
        /// </summary>
        public readonly SamplerSlot Packed;

        /// <summary>
        /// The gather's reach, and the level read with a pixel's width per unit of depth.
        /// </summary>
        public readonly UniformHandle Reach, From;

        /// <summary>
        /// Compiles the depth filter and looks up its slots.
        /// </summary>
        public GtaoDepthLevelPass(GpuContext gpu) : base(gpu, GtaoShaders.DepthLevel, "post gtao depth level") =>
            (Packed, Reach, From) = (P.Sampler("uPacked"), P.Uniform("uReach"), P.Uniform("uFrom"));
    }

    /// <summary>
    /// One direction of the occlusion's blur (<see cref="GtaoShaders.Blur"/>).
    /// </summary>
    sealed class GtaoBlurPass : FullscreenProgram
    {
        /// <summary>
        /// The occlusion to blur, its guide and the characters' mask.
        /// </summary>
        public readonly SamplerSlot Ao, Guide, Mask;

        /// <summary>
        /// One tap's step and how much occlusion the characters keep.
        /// </summary>
        public readonly UniformHandle Step, CharacterAo;

        /// <summary>
        /// Compiles the blur and looks up its slots.
        /// </summary>
        public GtaoBlurPass(GpuContext gpu) : base(gpu, GtaoShaders.Blur, "post gtao blur")
        {
            (Ao, Guide, Mask) = (P.Sampler("uAo"), P.Sampler("uGuide"), P.Sampler("uMask"));
            (Step, CharacterAo) = (P.Uniform("uStep"), P.Uniform("uCharacterAo"));
        }
    }

    /// <summary>
    /// The occlusion onto the scene (<see cref="GtaoShaders.Apply"/>).
    /// </summary>
    sealed class GtaoApplyPass : FullscreenProgram
    {
        /// <summary>
        /// The blurred occlusion and the scene depth.
        /// </summary>
        public readonly SamplerSlot Ao, Depth;

        /// <summary>
        /// The render size, the occlusion's size, the depth's planes and the contrast curve.
        /// </summary>
        public readonly UniformHandle Size, AoSize, NearFar, Curve;

        /// <summary>
        /// Compiles the apply and looks up its slots.
        /// </summary>
        public GtaoApplyPass(GpuContext gpu) : base(gpu, GtaoShaders.Apply, "post gtao apply")
        {
            (Ao, Depth) = (P.Sampler("uAo"), P.Sampler("uDepth"));
            (Size, AoSize, NearFar, Curve) = (P.Uniform("uSize"), P.Uniform("uAoSize"), P.Uniform("uNearFar"), P.Uniform("uCurve"));
        }
    }

    /// <summary>
    /// Single-pass GTAO apply keeping the traced sun out of the occlusion (<see cref="GtaoShaders.ApplyTracedSun"/>).
    /// </summary>
    sealed class GtaoApplyTracedPass : GiPass
    {
        /// <summary>
        /// The blurred occlusion, the sun term and the filtered sun mask.
        /// </summary>
        public readonly SamplerSlot Ao, Term, Mask;

        /// <summary>
        /// The occlusion's size and the contrast curve.
        /// </summary>
        public readonly UniformHandle AoSize, Curve;

        /// <summary>
        /// Compiles the fused apply and looks up its slots.
        /// </summary>
        public GtaoApplyTracedPass(GpuContext gpu) : base(gpu, GtaoShaders.ApplyTracedSun, "post gtao apply traced")
        {
            (Ao, Term, Mask) = (P.Sampler("uAo"), P.Sampler("uTerm"), P.Sampler("uMask"));
            (AoSize, Curve) = (P.Uniform("uAoSize"), P.Uniform("uCurve"));
        }
    }

    /// <summary>
    /// Hardware blend for <see cref="GtaoShaders.ApplyTracedSun"/>: <c>sun * (1 - v) + scene * v = (scene - sun) * v + sun</c> over RGB only.
    /// </summary>
    static readonly DrawState AoKeepSunState = PassState with
    {
        Blend = new BlendState(true, BlendingFactor.One, BlendingFactor.SrcAlpha),
        ColourMask = DrawState.Rgb,
    };

    #endregion

    #region GTAO

    /// <summary>
    /// The coarsest level of the gather's depth.
    /// </summary>
    const int GtaoLevels = 4;

    /// <summary>
    /// What a tap's reach in pixels (as a power of two) gives up before its level rises (XeGTAO's 3.3).
    /// </summary>
    const float GtaoLevelOffset = 3.3f;

    /// <summary>
    /// The depth filter, made when first used.
    /// </summary>
    GtaoDepthLevelPass? _gtaoDepthLevel;

    /// <summary>
    /// The packs, each made when first used: [0] without the surface target, [1] with it.
    /// </summary>
    readonly GtaoPackPass?[] _gtaoPack = new GtaoPackPass?[2];

    /// <summary>
    /// The gather's depth at the render size (<see cref="GtaoShaders.Pack"/>).
    /// </summary>
    Target2D? _gtaoPacked;

    /// <summary>
    /// The gathers (writing both the occlusion and the blur's guide), each made when first used: [0] without the surface target, [1] with it.
    /// </summary>
    readonly GtaoGatherPass?[] _gtaoGather = new GtaoGatherPass?[2];

    /// <summary>
    /// The blur, made when first used.
    /// </summary>
    GtaoBlurPass? _gtaoBlur;

    /// <summary>
    /// The blur's guide at the occlusion's size: each texel's normal and view depth, written alongside the gather.
    /// </summary>
    Target2D? _gtaoGuideTarget;

    /// <summary>
    /// The apply, made when first used.
    /// </summary>
    GtaoApplyPass? _gtaoApply;

    /// <summary>
    /// The fused traced-sun apply, made when first used.
    /// </summary>
    GtaoApplyTracedPass? _gtaoApplyTraced;

    /// <summary>
    /// The gather's far taps read coarser levels of its depth (docs/render-post.md "GTAO"; <c>MEITOU_GTAO_LEVELS=0</c>: every tap reads the pixels,
    /// for comparing).
    /// </summary>
    public static bool GtaoDepthLevels { get; set; } = Environment.GetEnvironmentVariable("MEITOU_GTAO_LEVELS") != "0";

    /// <summary>
    /// GTAO stands in for the SSAO this frame: it is <c>ao</c>'s method, so it needs that switch on too.
    /// </summary>
    bool GtaoOn => Options is { Ssao: true, Gtao: true };

    /// <summary>
    /// The surface target holds this frame's normals and albedos (the GI resolve is on).
    /// </summary>
    bool SurfaceReady => GiResolve > 0 && _giAlbedo is not null;

    /// <summary>
    /// The occlusion's targets at the size this frame asks for (half the render size, or full at GTAO's top quality), allocated lazily while
    /// <see cref="PostOptions.Ssao"/> is enabled and released when disabled.
    /// </summary>
    void EnsureAoSize()
    {
        if (!Options.Ssao)
        {
            if (_occlusion.A is not null) _occlusion.Release();
            return;
        }

        bool full = GtaoOn && Options.GtaoFullSize;
        int hw = Math.Max((_width + 1) / 2, 1), hh = Math.Max((_height + 1) / 2, 1);
        int w = full ? _width : hw, h = full ? _height : hh;
        if (_occlusion.A is null)
        {
            using var init = Gpu.Uploads.Begin();
            _occlusion.Allocate(init, w, h, hw, hh);
            return;
        }

        if (_occlusion.A.Width == w && _occlusion.A.Height == h) return;

        _occlusion.A.Texture.Dispose();   // released after the frames in flight
        _occlusion.B?.Texture.Dispose();

        using var batch = Gpu.Uploads.Begin();
        var aoLife = new TransientLifetime(TransientPhase.FogAndAo, TransientPhase.PostUpscale);
        _occlusion.A = Make(batch, w, h, InternalFormat.Rg16F, TextureMinFilter.Linear, "post ssao", transient: aoLife);
        _occlusion.B = Make(batch, w, h, InternalFormat.Rg16F, TextureMinFilter.Linear, "post ssao", transient: aoLife);
    }

    /// <summary>
    /// <see cref="ApplySsao"/> with GTAO: the pending layers first (the old order: shafts, fog, occlusion), then the occlusion over them.
    /// </summary>
    void ApplyGtao()
    {
        if (MergeLayers) ApplyLayers(false);
        if (!_haveScene || _sceneColour is null || _occlusion.A is null) return;

        RunGtao();
        if (_tracedSunRan && _tracedTerm is not null && _tracedMask is not null && _giAlbedo is not null)
        {
            DrawGtaoApplyTraced();
        }
        else
        {
            KeepSunOutOfOcclusion(GiSubtractState);
            DrawGtaoApply();
            KeepSunOutOfOcclusion(GiAddState);
        }
        Stamp("ssao");
        CloseSegment();
        _aoApplied = true;
    }

    /// <summary>
    /// The sun written apart this frame drawn over the scene with <paramref name="state"/>: taken off before the occlusion's multiply and put back
    /// after it, so GTAO darkens the ambient, bounced and lamp light and not the sun, as KenshiNative's occlusion (docs/render-post.md "GTAO"). The
    /// traced sun's pass or the contact shadows' sun draws the same light it added; nothing where the sun stayed in the colour (no GI resolve).
    /// </summary>
    void KeepSunOutOfOcclusion(DrawState state)
    {
        if (_tracedSunRan) DrawTracedSun(state);
        else if (_contactSunRan) DrawContactSun(state);
    }

    /// <summary>
    /// GTAO keeps the sun out of its occlusion: the sun is written apart for it whenever the GI resolve runs (<see cref="ContactSun"/>), as for the
    /// contact shadows.
    /// </summary>
    internal bool OcclusionWantsSunApart => GtaoOn;

    /// <summary>
    /// The occlusion into <see cref="AmbientOcclusion.B"/>, as <see cref="RunSsao"/> leaves it: the mask, the gather, the blur.
    /// </summary>
    void RunGtao()
    {
        bool characters = _sceneColour is not null && (CharactersDrawn || !MaskSkip);

        PackGtaoDepth();
        if (GtaoDepthLevels) BuildGtaoDepthLevels();

        GtaoGather(characters);
        if (AmbientOcclusion.Stamps) Stamp("gtao gen");
        GtaoBlur(characters);
    }

    /// <summary>
    /// Releases the pass programs.
    /// </summary>
    void DisposeGtao()
    {
        foreach (var p in _gtaoGather) p?.P.Dispose();
        _gtaoBlur?.P.Dispose();
        _gtaoApply?.P.Dispose();
        _gtaoApplyTraced?.P.Dispose();
        foreach (var p in _gtaoPack) p?.P.Dispose();
        _gtaoDepthLevel?.P.Dispose();
    }

    /// <summary>
    /// Single-pass GTAO apply keeping the traced sun out of the occlusion.
    /// </summary>
    void DrawGtaoApplyTraced()
    {
        var p = _gtaoApplyTraced ??= new GtaoApplyTracedPass(Gpu);
        SetGiView(p);
        Bind(p.P, p.Ao, _occlusion.B);
        Bind(p.P, p.Term, _tracedTerm);
        Bind(p.P, p.Mask, _tracedMask);
        p.P.Set(p.AoSize, (float)_occlusion.B!.Width, (float)_occlusion.B.Height);
        float shift = _occlusion.B.Width < _width ? 0.25f : 0f;
        p.P.Set(p.Curve, PostOptions.GtaoPower, PostOptions.GtaoStrength, 0f, shift);
        p.P.ApplyGlobals();   // the haze's uniforms, through the frame globals
        Draw(p.P, _sceneColour!.Attachment, _sceneColour.Format, _width, _height, _width, _height, AoKeepSunState);
    }

    /// <summary>
    /// The blurred occlusion multiplied onto the scene colour, upsampled by depth.
    /// </summary>
    void DrawGtaoApply()
    {
        var p = _gtaoApply ??= new GtaoApplyPass(Gpu);
        Bind(p.P, p.Ao, _occlusion.B);
        Bind(p.P, p.Depth, _sceneDepth);

        p.P.Set(p.Size, (float)_width, (float)_height);
        p.P.Set(p.AoSize, (float)_occlusion.B!.Width, (float)_occlusion.B.Height);
        p.P.Set(p.NearFar, _nearPlane, _farPlane);

        // A half-size texel's gather read the depth texel past its centre (GtaoShaders.GatherMain's floor): a quarter of that texel.
        float shift = _occlusion.B.Width < _width ? 0.25f : 0f;
        p.P.Set(p.Curve, PostOptions.GtaoPower, PostOptions.GtaoStrength, 0f, shift);
        Draw(p.P, _sceneColour!.Attachment, _sceneColour.Format, _width, _height, _width, _height, AoMultiplyState);
    }

    /// <summary>
    /// The depth and the characters' mask in one target for the gather's taps.
    /// </summary>
    void PackGtaoDepth()
    {
        if (_gtaoPacked is null || _gtaoPacked.Width != _width || _gtaoPacked.Height != _height)
        {
            _gtaoPacked?.Texture.Dispose();   // released after the frames in flight
            using var batch = Gpu.Uploads.Begin();
            _gtaoPacked = Make(batch, _width, _height, InternalFormat.R32F, TextureMinFilter.Nearest, "post gtao depth", GtaoLevels + 1,
                transient: TransientLifetime.Single(TransientPhase.FogAndAo));
        }

        Gpu.BeginTransientPhase(TransientPhase.FogAndAo);

        bool surface = SurfaceReady;
        var pack = _gtaoPack[surface ? 1 : 0] ??= new GtaoPackPass(Gpu, surface);
        Bind(pack.P, pack.Depth, _sceneDepth);
        Bind(pack.P, pack.Scene, _sceneColour);
        if (surface) Bind(pack.P, pack.Surface, _giAlbedo);
        pack.P.Set(pack.NearFar, _nearPlane, _farPlane);
        Draw(pack.P, _gtaoPacked);
    }

    /// <summary>
    /// The packed depth's coarser levels, each from the one before.
    /// </summary>
    void BuildGtaoDepthLevels()
    {
        var level = _gtaoDepthLevel ??= new GtaoDepthLevelPass(Gpu);
        for (int m = 1; m <= GtaoLevels; m++)
        {
            int w = Math.Max(_width >> m, 1);
            int h = Math.Max(_height >> m, 1);
            Bind(level.P, level.Packed, _gtaoPacked);
            SetGtaoReach(level.P, level.Reach);
            level.P.Set(level.From, m - 1, 2 * MathF.Tan(_fovY * 0.5f) / _height);
            Draw(level.P, new RenderTarget(_gtaoPacked!.Texture.Attachment(m), LoadOp.Load, default), _gtaoPacked.Format, w, h, w, h);
        }
    }

    /// <summary>
    /// The horizon search into the occlusion's first target.
    /// </summary>
    void GtaoGather(bool characters)
    {
        var ao = _occlusion.A!;
        EnsureGtaoGuide(ao.Width, ao.Height);
        bool surface = SurfaceReady;
        var g = _gtaoGather[surface ? 1 : 0] ??= new GtaoGatherPass(Gpu, surface);
        Bind(g.P, g.Packed, _gtaoPacked);
        g.P.Set(g.Levels, GtaoDepthLevels ? GtaoLevels : 0, GtaoLevelOffset);
        if (surface) Bind(g.P, g.Surface, _giAlbedo);

        g.P.Set(g.CharacterOccluder, characters ? PostOptions.SsaoCharacterOccluder : 1f);
        SetGtaoView(g);
        SetGtaoMarch(g);
        g.P.ApplyGlobals();   // the atmosphere's and the fog volumes' uniforms, through the frame globals
        DrawBoth(g.P, ao, _gtaoGuideTarget!);
    }

    /// <summary>
    /// The gather's view: the frustum's tangents, the depth's planes, the render size, the camera's axes and eye, the water's height.
    /// </summary>
    void SetGtaoView(GtaoGatherPass g)
    {
        float tanY = MathF.Tan(_fovY * 0.5f);
        var r = _viewRotation;
        g.P.Set(g.Tan, ViewWindow.Tan(tanY * _aspect, tanY));
        g.P.Set(g.NearFar, _nearPlane, _farPlane);
        g.P.Set(g.Size, (float)_width, (float)_height);
        g.P.Set(g.Right, r.M11, r.M21, r.M31);
        g.P.Set(g.Up, r.M12, r.M22, r.M32);
        g.P.Set(g.Back, ViewWindow.BackFor(r, _fovY, _aspect));
        g.P.Set(g.Eye, _eyeNow.X, _eyeNow.Y, _eyeNow.Z);
        g.P.Set(g.WaterY, WaterHeight ?? float.MinValue);
    }

    /// <summary>
    /// The gather's reach, march and fade.
    /// </summary>
    void SetGtaoMarch(GtaoGatherPass g)
    {
        var o = Options;
        SetGtaoReach(g.P, g.Reach);

        // Over the frames with a temporal resolve to average them; a still pattern without one (moving noise would shimmer).
        float offset = Temporal ? _frameIndex % 64 * 5.588238f : 0f;
        g.P.Set(g.March, o.GtaoSlices, o.GtaoSteps, PostOptions.GtaoThickness, offset);
        g.P.Set(g.FadeStart, PostOptions.SsaoFadeStart);
        g.P.Set(g.FadeEnd, PostOptions.SsaoFadeEnd);
    }

    /// <summary>
    /// The gather's reach as the gather and the depth filter read it: the radius in world units, the most and the least pixels, the full-weight share.
    /// </summary>
    void SetGtaoReach(LegacyProgram program, UniformHandle reach) =>
        program.Set(reach, PostOptions.GtaoReach(_height, Options.GtaoFullSize));

    /// <summary>
    /// KenshiNative's blur over the gather (<see cref="GtaoShaders.Blur"/>) after its guide; the second pass takes the occlusion off the characters'
    /// pixels. Leaves the result in <see cref="AmbientOcclusion.B"/>.
    /// </summary>
    void GtaoBlur(bool characters)
    {
        var a = _occlusion.A!;
        var b = _occlusion.B!;
        var bl = _gtaoBlur ??= new GtaoBlurPass(Gpu);
        float spacing = PostOptions.GtaoBlurSpacing(Options.GtaoFullSize);
        Bind(bl.P, bl.Guide, _gtaoGuideTarget);

        Bind(bl.P, bl.Ao, a);
        Bind(bl.P, bl.Mask, null);
        bl.P.Set(bl.Step, spacing / a.Width, 0f);
        bl.P.Set(bl.CharacterAo, 1f);
        Draw(bl.P, b);

        Bind(bl.P, bl.Ao, b);
        Bind(bl.P, bl.Mask, characters ? _sceneColour : null);
        bl.P.Set(bl.Step, 0f, spacing / a.Height);
        bl.P.Set(bl.CharacterAo, characters ? PostOptions.SsaoCharacterStrength : 1f);
        Draw(bl.P, a);
        if (AmbientOcclusion.Stamps) Stamp("gtao blur");

        (_occlusion.A, _occlusion.B) = (_occlusion.B, _occlusion.A);
    }

    /// <summary>
    /// Ensures the blur's guide target at the occlusion's size <paramref name="w"/> x <paramref name="h"/>, written alongside the gather.
    /// </summary>
    void EnsureGtaoGuide(int w, int h)
    {
        if (_gtaoGuideTarget is not null && _gtaoGuideTarget.Width == w && _gtaoGuideTarget.Height == h) return;

        _gtaoGuideTarget?.Texture.Dispose();   // released after the frames in flight
        using var batch = Gpu.Uploads.Begin();
        _gtaoGuideTarget = Make(batch, w, h, InternalFormat.Rgba16F, TextureMinFilter.Nearest, "post gtao guide",
            transient: TransientLifetime.Single(TransientPhase.FogAndAo));
    }

    #endregion
}
