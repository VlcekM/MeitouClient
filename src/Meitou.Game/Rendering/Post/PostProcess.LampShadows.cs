using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Frame;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;
using System.Numerics;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;

namespace Meitou.Game.Rendering.Post;

/// <summary>
/// The lamps' traced shadows (docs/render-lights.md "Traced lamp shadows"): after the GI resolve, what occluded lamps gave a surface is taken back
/// off the scene. Needs the surface target, the traced scene and a storage target; without one of them nothing runs.
/// </summary>
public sealed unsafe partial class PostProcess
{
    #region Lamp shadow pass programs

    /// <summary>
    /// The occluded lamps' light off the scene (<see cref="Gi.LampShadowShaders.Apply"/>).
    /// </summary>
    sealed class LampShadowApplyPass : GiPass
    {
        /// <summary>
        /// The per-lamp trace's lost light, or the full-screen trace's first total, its filtered flags and its second total.
        /// </summary>
        public readonly SamplerSlot Total, Lost, Total1;

        /// <summary>
        /// The sun's term target (its alpha: the lamps' light a fragment took) and the per-lamp trace's highlights.
        /// </summary>
        public readonly SamplerSlot Specular, Plain;

        /// <summary>
        /// 1 while <see cref="Specular"/> is bound.
        /// </summary>
        public readonly UniformHandle SpecularOn;

        /// <summary>
        /// Linear lighting's lamps written apart: their response (<c>uLampLinear</c>), else 0.
        /// </summary>
        public readonly UniformHandle LampLinear;

        /// <summary>
        /// Compiles the apply of the per-lamp trace or of the full-screen one and looks up its slots.
        /// </summary>
        public LampShadowApplyPass(GpuContext gpu, bool perLamp) : base(gpu,
            perLamp ? Gi.LampShadowShaders.ApplyPerLamp : Gi.LampShadowShaders.Apply,
            perLamp ? "post lamp shadows tiled" : "post lamp shadows") =>
            (Total, Lost, Total1, Specular, Plain, SpecularOn, LampLinear) = (P.Sampler("uTotal"), P.Sampler("uLost"), P.Sampler("uTotal1"),
                P.Sampler("uSpecular"), P.Sampler("uPlain"), P.Uniform("uSpecularOn"), P.Uniform("uLampLinear"));
    }

    /// <summary>
    /// The floor under the lamp shadows (<see cref="Gi.LampShadowShaders.Floor"/>).
    /// </summary>
    sealed class LampShadowFloorPass(GpuContext gpu) : FullscreenProgram(gpu, Gi.LampShadowShaders.Floor, "post lamp shadow floor");

    /// <summary>
    /// Debug: a target shown over the scene (<see cref="Gi.LampShadowShaders.ShowTarget"/>).
    /// </summary>
    sealed class LampShowPass : FullscreenProgram
    {
        /// <summary>
        /// The target shown.
        /// </summary>
        public readonly SamplerSlot Shown;

        /// <summary>
        /// Compiles the show pass and looks up its slot.
        /// </summary>
        public LampShowPass(GpuContext gpu) : base(gpu, Gi.LampShadowShaders.ShowTarget, "post lamp show") => Shown = P.Sampler("uShown");
    }

    #endregion

    #region Lamp shadows

    /// <summary>
    /// How many frames the sample pattern moves through under a temporal resolve; without one it holds still.
    /// </summary>
    const int LampShadowPhases = 16;

    /// <summary>
    /// The debug show pass, made when first used.
    /// </summary>
    LampShowPass? _lampShow;

    /// <summary>
    /// The trace, made when first used.
    /// </summary>
    Gi.LampShadowPass? _lampShadowTrace;

    /// <summary>
    /// The apply for full-screen mode and the one for tiled per-lamp mode, each made when first used.
    /// </summary>
    LampShadowApplyPass? _lampShadowApply, _lampShadowApplyTiled;

    /// <summary>
    /// The floor pass, made when first used.
    /// </summary>
    LampShadowFloorPass? _lampShadowFloor;

    /// <summary>
    /// The trace's targets at the render size: the lost light, the totals, the filter's scratch and its result.
    /// </summary>
    Target2D? _lampLost, _lampTotal, _lampTotal1, _lampScratch, _lampFiltered;

    /// <summary>
    /// Scene colour format for which the tiled lamp-shadow apply and floor pipelines were last warmed.
    /// </summary>
    InternalFormat _lampShadowWarmedFormat;

    /// <summary>
    /// The layers the last frame's lamps were dealt into and the rounds they were worked in (0 before the pass ran).
    /// </summary>
    public (int Layers, int Rounds) LampShadowLayers => _lampShadowTrace is { } t ? (t.LayersLast, t.RoundsLast) : default;

    /// <summary>
    /// The last frame's per-lamp shadow areas, the pixels of their rectangles and of their cells summed, and the movers.
    /// </summary>
    public (int Areas, long Pixels, long CellPixels, int Movers) LampShadowAreas =>
        _lampShadowTrace is { } t ? (t.AreasLast, t.AreaPixelsLast, t.CellPixelsLast, t.MoversLast) : default;

    /// <summary>
    /// NDC, jittered as the scene was drawn, to the position relative to the eye (set by the world frame before the scene; the penumbra filters
    /// reconstruct with it).
    /// </summary>
    internal Matrix4x4 SceneToEye { get; set; }

    /// <summary>
    /// Takes the occluded lamps' diffuse light off the scene. <paramref name="scene"/> must hold this frame's traced scene.
    /// </summary>
    internal void RunLampShadows(Gi.GiScene? scene, WorldLamps? lamps)
    {
        var (colour, depth, surface) = (_sceneColour, _sceneDepth, _giAlbedo);
        if (!Options.LampShadows || GiResolve <= 0 || surface is null || colour is null || depth is null || !_haveScene) return;
        if (!SupportsStorage(InternalFormat.Rgba16F)) return;

        WarmLampShadowApplyPipelines(colour.Format);
        if (scene?.Top is null || lamps is null || lamps.Grid.W <= 0) return;

        MarkScene();
        var trace = _lampShadowTrace ??= new Gi.LampShadowPass(Gpu, SharedPenumbra());
        if (lamps.DebugReference is { } reference && lamps.RowOf(reference.Lamp) is { } debugRow)
        {
            var lost = _lampLost ??= MakeLampLost();
            CloseSegment();
            trace.RunReference(scene, lamps, depth.Texture, surface.Texture, lost.Texture, LampShadowViewNow(), debugRow, reference.Truth);
            ShowLampShadowReference(colour, lost);
            return;
        }

        // With the tiles the rays are for what moves alone, a lamp at a time: total1 sums their lost light and total their lost highlights, without
        // _lampLost, _lampScratch or _lampFiltered.
        bool perLamp = lamps.Tiles is not null;
        _lampTotal ??= MakeLampLost();
        var total1 = _lampTotal1 ??= MakeLampLost();
        if (perLamp)
        {
            ReleaseFullScreenLampTargets();
        }
        else
        {
            _lampLost ??= MakeLampLost();
            _lampScratch ??= MakeLampLost();
            _lampFiltered ??= MakeLampLost();
        }
        CloseSegment();

        if (!TraceLampShadows(trace, scene, lamps, depth, surface, perLamp)) return;

        ApplyLampShadows(colour, perLamp ? null : _lampFiltered, perLamp ? total1 : _lampTotal, total1,
            TracedTermTarget is not null ? _tracedTerm : null, perLamp);
    }

    /// <summary>
    /// Ensures the tiled lamp-shadow apply and floor pipelines exist and are compiled for both the scene colour and linear lamps-apart formats.
    /// </summary>
    void WarmLampShadowApplyPipelines(InternalFormat colourFormat)
    {
        if (_lampShadowApplyTiled is not null && _lampShadowWarmedFormat == colourFormat) return;

        _lampShadowWarmedFormat = colourFormat;
        _lampShadowApplyTiled ??= new LampShadowApplyPass(Gpu, perLamp: true);
        WarmPass(_lampShadowApplyTiled.P, colourFormat, GiSubtractState);
        if (colourFormat != InternalFormat.R11FG11FB10F)
            WarmPass(_lampShadowApplyTiled.P, InternalFormat.R11FG11FB10F, GiSubtractState);

        if (colourFormat != InternalFormat.R11FG11FB10F)
        {
            _lampShadowFloor ??= new LampShadowFloorPass(Gpu);
            WarmPass(_lampShadowFloor.P, colourFormat, LampShadowFloorState);
        }
    }

    /// <summary>
    /// Releases the full-screen-only lamp shadow targets (<see cref="_lampLost"/>, <see cref="_lampScratch"/>, <see cref="_lampFiltered"/>) when
    /// running in tiled per-lamp mode.
    /// </summary>
    void ReleaseFullScreenLampTargets()
    {
        _lampLost?.Texture.Dispose();
        _lampScratch?.Texture.Dispose();
        _lampFiltered?.Texture.Dispose();
        _lampLost = _lampScratch = _lampFiltered = null;
    }

    /// <summary>
    /// Releases all lamp shadow targets and the trace's slice arrays when <see cref="PostOptions.LampShadows"/> is off.
    /// </summary>
    void ReleaseDisabledLampShadows()
    {
        if (Options.LampShadows) return;

        ReleaseFullScreenLampTargets();
        _lampTotal?.Texture.Dispose();
        _lampTotal1?.Texture.Dispose();
        _lampTotal = _lampTotal1 = null;
        _lampShadowTrace?.ReleaseTargets();
    }

    /// <summary>
    /// Releases the trace, the shared penumbra filter and the pass programs.
    /// </summary>
    void DisposeLampShadows()
    {
        _lampShadowTrace?.Dispose();
        _penumbra?.Dispose();
        _lampShadowApply?.P.Dispose();
        _lampShadowApplyTiled?.P.Dispose();
        _lampShadowFloor?.P.Dispose();
        _lampShow?.P.Dispose();
    }

    /// <summary>
    /// One of the trace's targets at the render size.
    /// </summary>
    Target2D MakeLampLost()
    {
        using var batch = Gpu.Uploads.Begin();
        return Make(batch, _width, _height, InternalFormat.Rgba16F, TextureMinFilter.Nearest, "post lamp shadows", storage: true,
            transient: TransientLifetime.Single(TransientPhase.LampShadows));
    }

    /// <summary>
    /// Debug (console <c>lamps refview</c>): the reference trace's <paramref name="shown"/> drawn over the scene.
    /// </summary>
    void ShowLampShadowReference(Target2D colour, Target2D shown)
    {
        var show = _lampShow ??= new LampShowPass(Gpu);
        Bind(show.P, show.Shown, shown);
        Draw(show.P, colour.Attachment, colour.Format, _width, _height, _width, _height, PassState);
        Stamp("lamp shadows");
        CloseSegment();
    }

    /// <summary>
    /// The trace into the targets: a lamp at a time over the cells the depth pyramid allows when <paramref name="perLamp"/>, else all lamps at
    /// once. False: nothing to do.
    /// </summary>
    bool TraceLampShadows(Gi.LampShadowPass trace, Gi.GiScene scene, WorldLamps lamps, Target2D depth, Target2D surface, bool perLamp)
    {
        var (total, total1) = (_lampTotal!.Texture, _lampTotal1!.Texture);
        if (!perLamp)
        {
            trace.Run(scene, lamps, depth.Texture, surface.Texture, _lampLost!.Texture, total, total1, _lampScratch!.Texture, _lampFiltered!.Texture,
                LampShadowViewNow(), SceneToEye);
            return true;
        }

        // This frame's depth pyramid tells each lamp's pass which cells of the screen can hold a mover's shadow.
        var pyramid = BuildHiz() ? Hiz!.ThisFrame() : default;
        return trace.RunPerLamp(scene, lamps, depth.Texture, surface.Texture, total, total1, LampShadowViewNow(), SceneToEye, pyramid);
    }

    /// <summary>
    /// The filtered lost light off the scene, then the floor pass; with linear lighting's lamps written apart, off their light
    /// (<see cref="LampsApart"/>).
    /// </summary>
    void ApplyLampShadows(Target2D colour, Target2D? filtered, Target2D total, Target2D total1, Target2D? specular, bool perLamp)
    {
        var a = perLamp
            ? (_lampShadowApplyTiled ??= new LampShadowApplyPass(Gpu, perLamp: true))
            : (_lampShadowApply ??= new LampShadowApplyPass(Gpu, perLamp: false));
        SetGiView(a);
        Bind(a.P, a.Total, total);
        if (perLamp) Bind(a.P, a.Plain, _lampTotal);
        else
        {
            Bind(a.P, a.Lost, filtered);
            Bind(a.P, a.Total1, total1);
        }

        Bind(a.P, a.Specular, specular);
        a.P.Set(a.SpecularOn, specular is not null ? 1f : 0f);
        var apart = LampsApart;
        a.P.Set(a.LampLinear, apart is not null ? Sky.LightModel.LampResponse : 0f);
        a.P.ApplyGlobals();   // the haze's uniforms
        var (target, format) = apart is not null ? (new RenderTarget(apart.Attachment(), LoadOp.Load, default), apart.Desc.Format)
            : (colour.Attachment, colour.Format);
        Draw(a.P, target, format, _width, _height, _width, _height, GiSubtractState);

        if (apart is null && format != InternalFormat.R11FG11FB10F)
        {
            var floor = _lampShadowFloor ??= new LampShadowFloorPass(Gpu);
            Draw(floor.P, target, format, _width, _height, _width, _height, LampShadowFloorState);
        }
        Stamp("lamp shadows");
        CloseSegment();
    }

    /// <summary>
    /// The camera as the trace reads it: its axes, eye, depth planes, frustum tangents, render size, a pixel's width per unit of depth and the
    /// sample pattern's phase.
    /// </summary>
    Gi.LampShadowView LampShadowViewNow()
    {
        float tanY = MathF.Tan(_fovNow * 0.5f);
        var r = _viewRotation;
        var right = new Vector3(r.M11, r.M21, r.M31);
        var up = new Vector3(r.M12, r.M22, r.M32);
        var phase = Temporal ? _frameIndex % LampShadowPhases : 0;

        return new Gi.LampShadowView(right, up, ViewWindow.BackFor(r, _fovNow, _aspectNow), _eyeNow, _planes, ViewWindow.Tan(tanY * _aspectNow, tanY),
            new Vector2(_width, _height), 2 * tanY / _height, phase);
    }

    #endregion
}
