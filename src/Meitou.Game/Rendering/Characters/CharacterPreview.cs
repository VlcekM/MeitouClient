using System.Numerics;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Post;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// How the editor's stage and the squad portraits are finished (docs/character-renderer.md "Meitou stage and portraits"). Faithful
/// (<see cref="Enhanced"/> false): drawn straight into their 8-bit pictures as the original's. Enhanced: drawn unclamped into a half-float picture
/// <see cref="Supersample"/> times larger each way, then tone mapped, graded, averaged down and dithered as the world's composite
/// (<see cref="PostProcessShaders.Composite"/>) finishes the world.
/// </summary>
public readonly record struct PreviewLook(bool Enhanced, int Supersample, ToneMapOperator Tone, float ToneMix, bool Grade, bool Dither,
    bool Studio = false)
{
    /// <summary>
    /// Custom tone curve parameters (<c>toe, slope, shoulder</c>) when <see cref="Tone"/> is <see cref="ToneMapOperator.Custom"/>.
    /// </summary>
    public Vector3 ToneCurve { get; init; } = new(PostOptions.DefaultToneToe, PostOptions.DefaultToneSlope, PostOptions.DefaultToneShoulder);

    /// <summary>
    /// Colour grading saturation multiplier.
    /// </summary>
    public float Saturation { get; init; } = PostOptions.Saturation;

    /// <summary>
    /// Colour grading contrast exponent.
    /// </summary>
    public float Contrast { get; init; } = PostOptions.Contrast;

    /// <summary>
    /// Colour grading shadow and highlight curve shifts (<c>shadows, highlights</c>).
    /// </summary>
    public Vector2 GradeCurve { get; init; }

    /// <summary>
    /// The look of the world's options: enhanced when its tone map, grade or anti-aliasing is Meitou's, supersampled twice with Meitou's
    /// anti-aliasing.
    /// </summary>
    public static PreviewLook Of(PostOptions o)
    {
        bool aa = o.Upscale.Kind != UpscalerKind.Off;
        bool enhanced = aa || o.GradeUsed || o.ToneMapUsed != ToneMapOperator.Clamp;

        // Studio: the previewsun switch (PreviewStudio.Sun), part of the look so a change redraws the portraits.
        return enhanced
            ? new PreviewLook(true, aa ? 2 : 1, o.ToneMapUsed, Math.Clamp(o.ToneMix, 0, 1), o.GradeUsed, o.Dither, PreviewStudio.Sun)
            {
                ToneCurve = new(Math.Clamp(o.ToneToe, 0, 1), Math.Clamp(o.ToneSlope, 0.05f, 4f), Math.Clamp(o.ToneShoulder, 0, 1)),
                Saturation = Math.Clamp(o.GradeSaturation, 0, 2),
                Contrast = Math.Clamp(o.GradeContrast, 0.5f, 2),
                GradeCurve = new(Math.Clamp(o.GradeShadows, -0.5f, 0.5f), Math.Clamp(o.GradeHighlights, -0.5f, 0.5f)),
            }
            : default;
    }
}

/// <summary>
/// The enhanced preview's resolve: a supersampled half-float picture into a region of an 8-bit one, per <see cref="PreviewLook"/>.
/// </summary>
internal sealed class PreviewResolve : IDisposable
{
    /// <summary>
    /// The resolve's fragment shader: each destination pixel averages its <c>uScale</c> × <c>uScale</c> source samples, each tone mapped first and
    /// weighted by coverage, then grades and dithers per the look.
    /// </summary>
    const string Fragment = "#version 330 core\n" + PostProcessShaders.SoftShoulder + "\n" + PostProcessShaders.AgX + "\n"
        + PostProcessShaders.CustomCurveAndGrade + """
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uSource;
        uniform vec4 uRect;       // the destination region: x, y, width, height (pixels); the source holds it uScale times larger from its corner (0, 0)
        uniform int uScale, uTone, uGrade, uDither;
        uniform float uToneMix, uSaturation, uContrast;
        uniform vec3 uToneCurve;
        uniform vec2 uGradeCurve;

        float ign(vec2 p) { return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715)))); }
        vec3 aces(vec3 x) { return clamp((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0); }
        vec3 hybrid(vec3 c)
        {
            return mix(clamp(c, 0.0, 1.0), aces(c * 0.7), uToneMix * smoothstep(vec3(0.0), vec3(0.25), c));
        }
        // The composite's tone curves, on the stage light's values (its exposure is in them).
        vec3 tone(vec3 c)
        {
            if (uTone == 1) c = shoulder(c);
            else if (uTone == 2) c = aces(c);
            else if (uTone == 3) c = hybrid(c);
            else if (uTone == 4) c = agx(c);
            else if (uTone == 5) c = customCurve(c, uToneCurve);
            return clamp(c, 0.0, 1.0);
        }

        void main()
        {
            ivec2 local = ivec2(floor(vUv * uRect.zw)), p = ivec2(uRect.xy) + local;
            // Each sample tone mapped before the average (a bright highlight does not swamp its pixel), weighted by its coverage: the edges come out anti-aliased
            // against the transparent background the interface draws over.
            vec3 sum = vec3(0.0);
            float covered = 0.0;
            for (int y = 0; y < uScale; y++)
                for (int x = 0; x < uScale; x++)
                {
                    vec4 s = texelFetch(uSource, local * uScale + ivec2(x, y), 0);
                    sum += tone(max(s.rgb, 0.0)) * s.a;
                    covered += s.a;
                }
            float n = float(uScale * uScale);
            if (covered <= 0.0) { fragColour = vec4(0.0); return; }
            vec3 c = sum / covered;
            if (uGrade != 0)
            {
                c = gradeToneCurve(c, uGradeCurve.x, uGradeCurve.y, 1.0);
                c = mix(vec3(dot(c, vec3(0.299, 0.587, 0.114))), c, uSaturation);
                c = gradeContrast(c, uContrast, 1.0);
            }
            if (uDither != 0) c += (ign(vec2(p)) + ign(vec2(p) + 17.0) - 1.0) / 255.0;
            fragColour = vec4(c, covered / n);
        }
        """;

    /// <summary>
    /// The device the resolve draws on.
    /// </summary>
    readonly IGpuContext _gpu;
    /// <summary>
    /// The resolve's shader program.
    /// </summary>
    readonly LegacyProgram _program;
    /// <summary>
    /// The supersampled source picture's sampler slot.
    /// </summary>
    readonly SamplerSlot _source;
    /// <summary>
    /// The program's uniforms: the destination rectangle, the supersampling scale, the tone curve and its mix, the grade with its saturation and
    /// contrast, and the dither switch.
    /// </summary>
    readonly UniformHandle _rect, _scale, _tone, _toneMix, _toneCurve, _grade, _saturation, _contrast, _gradeCurve, _dither;
    /// <summary>
    /// The resolve's pipeline by destination format, made on first use.
    /// </summary>
    readonly Dictionary<InternalFormat, GpuPipeline> _pipelines = [];

    /// <summary>
    /// Compiles the resolve program and finds its sampler and uniforms.
    /// </summary>
    public PreviewResolve(IGpuContext gpu)
    {
        this._gpu = gpu;
        _program = LegacyProgram.Create(gpu, PostProcessShaders.Vertex, Fragment, "character preview resolve");
        _source = _program.Sampler("uSource");
        (_rect, _scale, _tone, _toneMix, _toneCurve) = (_program.Uniform("uRect"), _program.Uniform("uScale"), _program.Uniform("uTone"),
            _program.Uniform("uToneMix"), _program.Uniform("uToneCurve"));
        (_grade, _saturation, _contrast, _gradeCurve, _dither) = (_program.Uniform("uGrade"), _program.Uniform("uSaturation"),
            _program.Uniform("uContrast"), _program.Uniform("uGradeCurve"), _program.Uniform("uDither"));
    }

    /// <summary>
    /// A half-float colour target and its depth for <paramref name="width"/> × <paramref name="height"/> destination pixels at
    /// <paramref name="look"/>'s supersampling. <paramref name="streamed"/>: they come and go, so their memory is kept apart from the long-lived
    /// targets' and goes back whole (<see cref="TextureDesc"/>).
    /// </summary>
    public static (GpuTexture Colour, GpuTexture Depth, SampledTexture Sampled) Targets(IGpuContext gpu, int width, int height, PreviewLook look,
        string name, bool streamed = false)
    {
        int s = Math.Max(look.Supersample, 1);
        var colour = gpu.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, width * s, height * s,
            Use: TextureUse.Sampled | TextureUse.ColourTarget, Name: name, Streamed: streamed));

        // Sampled: the studio's occlusion reads it (CharacterRenderer.Studio).
        var depth = gpu.CreateTexture(new TextureDesc(InternalFormat.DepthComponent24, width * s, height * s,
            Use: TextureUse.DepthTarget | TextureUse.Sampled, Name: name + " depth", Streamed: streamed));
        var sampled = new SampledTexture(gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest)), colour.View());
        return (colour, depth, sampled);
    }

    /// <summary>
    /// Resolves <paramref name="from"/> into the <paramref name="regions"/> of <paramref name="into"/> (each its destination pixels; the source holds
    /// each from its corner, <see cref="PreviewLook.Supersample"/> times larger), outside any pass; the rest of <paramref name="into"/> keeps what it
    /// holds.
    /// </summary>
    public void Run(SampledTexture from, GpuTexture into, PreviewLook look, ReadOnlySpan<PixelRect> regions)
    {
        if (regions.Length == 0) return;
        var targets = PassTargets.Of(into, null);
        var state = DrawState.For(targets.Formats, false);
        if (!_pipelines.TryGetValue(into.Desc.Format, out var pipeline))
        {
            _pipelines[into.Desc.Format] = pipeline = _gpu.Pipelines.Get(state.Pipeline(_program.Program, _program.VertexLayout([]),
                    PrimitiveType.Triangles, targets.Formats, _program.Name));
        }

        var cmd = _gpu.BeginNative("character preview resolve");
        cmd.Order();   // the source was just drawn
        cmd.BeginRendering(new RenderingDesc(targets.Colour, default, targets.Width, targets.Height));
        cmd.SetRaster(state.Cull, state.Front);
        cmd.SetDepth(state.DepthTest, state.DepthWrite, state.Compare);
        cmd.SetDepthBias(state.BiasEnable, state.BiasConstant, state.BiasSlope);
        cmd.BindPipeline(pipeline);
        _program.Bind(_source, from);
        _program.Set(_scale, Math.Max(look.Supersample, 1));
        _program.Set(_tone, (int)look.Tone);
        _program.Set(_toneMix, look.ToneMix);
        _program.Set(_toneCurve, look.ToneCurve);
        _program.Set(_grade, look.Grade ? 1 : 0);
        _program.Set(_saturation, look.Saturation);
        _program.Set(_contrast, look.Contrast);
        _program.Set(_gradeCurve, look.GradeCurve);
        _program.Set(_dither, look.Dither ? 1 : 0);
        foreach (var r in regions)
        {
            cmd.SetViewport(new PixelViewport(r.X, r.Y, r.Width, r.Height, 0, 1));
            cmd.SetScissor(r);
            _program.Set(_rect, new Vector4(r.X, r.Y, r.Width, r.Height));
            _program.Flush(cmd);
            cmd.Draw(3);
        }
        cmd.EndRendering();
        cmd.Order();
        _gpu.EndNative(cmd);
    }

    /// <summary>
    /// Frees the program (the pipelines belong to the device's cache).
    /// </summary>
    public void Dispose() => _program.Dispose();
}