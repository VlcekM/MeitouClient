using System.Numerics;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Sky;
using Vk = Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// One outline mask: what is outlined in one colour, drawn alone (<see cref="CharacterRenderer.DrawHoverMasks"/>,
/// <see cref="WorldObjectRenderer.DrawSelectionMask"/>).
/// </summary>
/// <param name="Colour">Its colour target, alpha 1 where something outlined is.</param>
/// <param name="Depth">Its depth, from the projection <paramref name="Near"/>..<paramref name="Far"/>.</param>
/// <param name="Tint">The outline's and tint's colour (alpha: their strength).</param>
/// <param name="Spheres">The bounding spheres of what is in it.</param>
/// <param name="Through">Drawn through walls (a mod's tint, docs/modding.md "Glow"): its characters as drawn in the mask where the scene hides them,
/// blended towards the tint, with no outline and nothing where they are seen.</param>
public readonly record struct HoverMask(GpuTexture Colour, GpuTexture Depth, float Near, float Far, Vector4 Tint,
    IReadOnlyList<(Vector3 Centre, float Radius)> Spheres, bool Through = false)
{
    /// <summary>
    /// Draws only the silhouette outline with no interior colour tint (Meitou build mode ghosts: normal material colour + white highlight with a
    /// clean green/red/brass outline). What the scene or the water's surface covers is only faintly filled and gets no outline, so its depth reads.
    /// </summary>
    public bool OutlineOnly { get; init; }
    /// <summary>
    /// The signature before <c>Through</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public HoverMask(GpuTexture colour, GpuTexture depth, float near, float far, Vector4 tint, IReadOnlyList<(Vector3 Centre, float Radius)> spheres)
        : this(colour, depth, near, far, tint, spheres, false)
    {
    }

    /// <summary>
    /// The signature before <c>Through</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Deconstruct(
        out GpuTexture colour, out GpuTexture depth, out float near, out float far, out Vector4 tint,
        out IReadOnlyList<(Vector3 Centre, float Radius)> spheres)
    {
        colour = Colour;
        depth = Depth;
        near = Near;
        far = Far;
        tint = Tint;
        spheres = Spheres;
    }
}

/// <summary>
/// The hover outline (Meitou only, docs/game/ui-input.md "Hover outline"): the character under the mouse (and, with Alt held, those near) and the
/// selected building, drawn alone into masks (<see cref="CharacterRenderer.DrawHoverMasks"/>, <see cref="WorldObjectRenderer.DrawSelectionMask"/>),
/// are outlined in their colours and their visible parts tinted in them, over the finished picture. The outline shows through walls (a building
/// ghost's does not, <see cref="HoverMask.OutlineOnly"/>); the tint only where the scene's depth does not cover them.
/// </summary>
public sealed class HoverOutlineRenderer : IDisposable
{
    /// <summary>
    /// The vertex shader: a full-screen triangle.
    /// </summary>
    const string Vertex = """
        #version 330 core
        void main() { gl_Position = vec4(vec2((gl_VertexID << 1) & 2, gl_VertexID & 2) * 2.0 - 1.0, 0.0, 1.0); }
        """;

    /// <summary>
    /// The fragment shader. Inside the mask: a tint where the character is in front of the scene (both depths made linear; the scene's is jittered
    /// and at the render size, hence the tolerance). Outside it: the outline, strongest next to the silhouette, fading over <c>uRadius</c> pixels.
    /// Most of the scissor is far from the silhouette: there one bilinear tap at the corner of each 2 x 2 texels of the outline's square reads the
    /// mask's alpha (never negative), and all of them 0 means no texel in the square is covered (the full search would find none either).
    /// </summary>
    const string Fragment = """
        #version 330 core
        out vec4 fragColour;
        uniform sampler2D uMask;
        uniform sampler2D uMaskLinear;   // the mask through a linear sampler (the empty test)
        uniform sampler2D uMaskDepth;
        uniform sampler2D uSceneDepth;
        uniform vec2 uDepthScale;
        uniform vec2 uMaskPlanes;
        uniform vec2 uScenePlanes;
        uniform vec4 uColour;
        uniform int uRadius;
        uniform int uThrough;            // 1: the characters as drawn where the scene hides them, no outline (HoverMask.Through); 3: no tint
        uniform vec4 uWater;             // the water's surface (WaterSurface)
        uniform vec2 uToClip;            // the picture's pixels to clip space, from -1 at its first row and column
        """ + DepthConvention.Glsl + """
        float coverage(ivec2 p)
        {
            ivec2 size = textureSize(uMask, 0);
            return texelFetch(uMask, clamp(p, ivec2(0), size - 1), 0).a;
        }
        bool emptyAround(ivec2 p)
        {
            vec2 texel = 1.0 / vec2(textureSize(uMask, 0));
            float any = 0.0;
            for (int y = -uRadius; y <= uRadius; y += 2)
                for (int x = -uRadius; x <= uRadius; x += 2)
                    any += textureLod(uMaskLinear, vec2(p + ivec2(x, y) + 1) * texel, 0.0).a;
            return any == 0.0;
        }
        // Whether the scene covers the mask's texel p; a ghost's also where the water's surface does (it writes no depth).
        bool covered(ivec2 p)
        {
            vec2 centre = vec2(p) + 0.5;
            float own = depthViewZ(texelFetch(uMaskDepth, p, 0).r, uMaskPlanes);
            float scene = depthViewZ(texelFetch(uSceneDepth, ivec2(centre * uDepthScale), 0).r, uScenePlanes);
            if (own > scene * 1.01 + 1.0) return true;
            return uThrough == 2 && own * dot(uWater.xyz, vec3(centre * uToClip - 1.0, 1.0)) < uWater.w;
        }
        void main()
        {
            ivec2 p = ivec2(gl_FragCoord.xy);
            if (coverage(p) > 0.5)
            {
                if (uThrough == 3) discard;
                bool hidden = covered(p);
                if (uThrough == 1)
                {
                    if (!hidden) discard;
                    vec3 seen = mix(texelFetch(uMask, p, 0).rgb, uColour.rgb, 0.5);
                    fragColour = vec4(seen * uColour.a, uColour.a);
                    return;
                }
                if (uThrough == 2)
                {
                    vec3 maskCol = texelFetch(uMask, p, 0).rgb;
                    if (hidden)
                    {
                        vec3 seen = mix(maskCol, uColour.rgb, 0.45);
                        float a = uColour.a * 0.22;
                        fragColour = vec4(seen * a, a);
                        return;
                    }
                    vec3 seen = mix(maskCol, uColour.rgb, 0.14);
                    float a = uColour.a * 0.58;
                    fragColour = vec4(seen * a, a);
                    return;
                }
                if (hidden) discard;
                float a = uColour.a * 0.11;
                fragColour = vec4(uColour.rgb * a, a);
                return;
            }
            if (uThrough == 1 || emptyAround(p)) discard;
            float nearest = 1e9;
            ivec2 edge = p;
            for (int y = -uRadius; y <= uRadius; y++)
                for (int x = -uRadius; x <= uRadius; x++)
                {
                    float d2 = float(x * x + y * y);
                    if (d2 < nearest && coverage(p + ivec2(x, y)) > 0.5)
                    {
                        nearest = d2;
                        edge = p + ivec2(x, y);
                    }
                }
            float d = sqrt(nearest);
            if (d > float(uRadius) + 0.5) discard;
            if (uThrough == 2 && covered(clamp(edge, ivec2(0), textureSize(uMask, 0) - 1))) discard;
            float strength = uThrough == 2 ? 0.85 : 0.6;
            float a = uColour.a * strength * clamp(1.0 - (d - 1.0) / (float(uRadius) + 0.5), 0.0, 1.0);
            fragColour = vec4(uColour.rgb * a, a);
        }
        """;

    /// <summary>
    /// The device the outline is drawn on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The outline's program (<see cref="Vertex"/>, <see cref="Fragment"/>).
    /// </summary>
    readonly LegacyProgram _program;

    /// <summary>
    /// The outline's pipelines.
    /// </summary>
    readonly NativeSegment _segment;

    /// <summary>
    /// The program's uniforms: the scene depth's scale, the mask's and the scene's depth planes, the mask's colour, the outline's radius, the mask's
    /// kind, the water's surface and the scale to clip space.
    /// </summary>
    readonly UniformHandle _depthScale, _maskPlanes, _scenePlanes, _colour, _radius, _through, _water, _toClip;

    /// <summary>
    /// The program's slots: the mask's colour and depth, and the scene's depth.
    /// </summary>
    readonly SamplerSlot _mask, _maskLinear, _maskDepth, _sceneDepth;

    /// <summary>
    /// Whether a mask's visible parts are tinted in its colour (Advanced → Outline tint, <c>UserConfig.OutlineTint</c>); off leaves only the outline.
    /// Build mode ghosts and through-wall masks keep their own look.
    /// </summary>
    internal bool Tints { get; set; } = true;

    /// <summary>
    /// Makes the program, its pipelines and its uniform and sampler handles.
    /// </summary>
    public HoverOutlineRenderer(IGpuContext gpu)
    {
        this._gpu = gpu;
        _program = LegacyProgram.Create(gpu, Vertex, Fragment, "hover outline");
        _segment = new NativeSegment(gpu, _program, PrimitiveType.Triangles, "hover outline");
        _depthScale = _program.Uniform("uDepthScale");
        _maskPlanes = _program.Uniform("uMaskPlanes");
        _scenePlanes = _program.Uniform("uScenePlanes");
        _colour = _program.Uniform("uColour");
        _radius = _program.Uniform("uRadius");
        _through = _program.Uniform("uThrough");
        _water = _program.Uniform("uWater");
        _toClip = _program.Uniform("uToClip");
        _mask = _program.Sampler("uMask");
        _maskLinear = _program.Sampler("uMaskLinear");
        _maskDepth = _program.Sampler("uMaskDepth");
        _sceneDepth = _program.Sampler("uSceneDepth");
    }

    /// <summary>
    /// Blends the outline of each of <paramref name="masks"/> over <paramref name="picture"/> (<paramref name="width"/> × <paramref name="height"/>)
    /// in its tint, only inside its characters' projected bounding spheres (<paramref name="viewProjection"/>, unjittered) widened by the outline,
    /// the overlapping ones joined so no pixel is blended twice. <paramref name="sceneDepthTexture"/> is the scene's depth (planes
    /// <paramref name="sceneNear"/>..<paramref name="sceneFar"/>),
    /// <paramref name="renderWidth"/> × <paramref name="renderHeight"/> of it used. <paramref name="water"/> is the water's surface
    /// (<see cref="WaterSurface"/>), which covers the ghosts under it.
    /// </summary>
    internal void Record(GpuTexture picture, int width, int height, IReadOnlyList<HoverMask> masks,
        GpuTexture sceneDepthTexture, int renderWidth, int renderHeight, float sceneNear, float sceneFar, Matrix4x4 viewProjection,
        Vector4 water)
    {
        int outline = Math.Clamp((int)MathF.Round(2.5f * height / 1080f), 1, 6);
        var nearest = _gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest));
        var linear = _gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear));
        var viewport = new PixelViewport(0, 0, width, height, 0, 1);
        foreach (var hover in masks)
        {
            var rects = new List<PixelRect>();
            foreach (var (centre, sphereRadius) in hover.Spheres)
                if (Bounds(centre, sphereRadius, viewProjection, width, height, outline + 1, _gpu.RenderTargetsBottomUp) is { } r) rects.Add(r);
            Join(rects, height);
            foreach (var scissor in rects)
            {
                var cmd = _gpu.BeginNative("hover outline");
                var over = PassTargets.Of(picture, null).At(viewport, scissor);
                cmd.BeginRendering(over.Rendering);
                _program.Bind(_mask, new SampledTexture(nearest, hover.Colour.View()));
                _program.Bind(_maskLinear, new SampledTexture(linear, hover.Colour.View()));
                _program.Bind(_maskDepth, new SampledTexture(nearest, hover.Depth.View()));
                _program.Bind(_sceneDepth, new SampledTexture(nearest, sceneDepthTexture.View()));
                _program.Set(_depthScale, renderWidth / (float)width, renderHeight / (float)height);
                _program.Set(_maskPlanes, hover.Near, hover.Far);
                _program.Set(_scenePlanes, sceneNear, sceneFar);
                _program.Set(_colour, hover.Tint.X, hover.Tint.Y, hover.Tint.Z, hover.Tint.W);
                _program.Set(_radius, outline);
                _program.Set(_through, Mode(hover, Tints));
                _program.Set(_water, water.X, _gpu.RenderTargetsBottomUp ? water.Y : -water.Y, water.Z, water.W);
                _program.Set(_toClip, 2f / width, 2f / height);
                var state = DrawState.For(over.Formats, _gpu.DepthClamp,
                    blend: new BlendState(true, BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha));
                state.Record(cmd, over);
                cmd.BindPipeline(_segment.Get(state, over.Formats, null));
                _program.Flush(cmd);
                cmd.Draw(3);
                cmd.EndRendering();
                _gpu.EndNative(cmd);
            }
        }
    }

    /// <summary>
    /// The shader's mode for <paramref name="mask"/>: 1 through walls, 2 a build ghost's outline, 0 outline and tint, 3 the outline alone (no
    /// tint, <paramref name="tints"/> off).
    /// </summary>
    internal static int Mode(HoverMask mask, bool tints) => mask.Through ? 1
        : mask.OutlineOnly ? 2
        : tints ? 0
        : 3;

    /// <summary>
    /// The water's surface at <paramref name="height"/> for <see cref="Record"/>, seen from <paramref name="eye"/>: XYZ times (clip x, clip y, 1) is
    /// how far a view ray climbs per unit of view depth, W the surface's height over the eye; a point whose climb is less is under water. Nothing is
    /// when there is no water (null) or the eye itself is under it.
    /// </summary>
    internal static Vector4 WaterSurface(float? height, Vector3 eye, in Matrix4x4 view, in Matrix4x4 projection) =>
        height is { } surface && eye.Y > surface
            ? new Vector4(view.M21 / projection.M11, view.M22 / projection.M22, -view.M23, surface - eye.Y)
            : new Vector4(0, 0, 0, -1);

    /// <summary>
    /// The planes of a mask's projection, close round its <paramref name="spheres"/> seen from <paramref name="eye"/> along
    /// <paramref name="view"/>: by view depth, as the projection clips. The straight distance is longer the further a sphere is from the middle of
    /// the picture, so planes set by it cut away what stands at the sides (#4447).
    /// </summary>
    internal static (float Near, float Far) Planes(IReadOnlyList<(Vector3 Centre, float Radius)> spheres, Vector3 eye, in Matrix4x4 view)
    {
        var forward = -new Vector3(view.M13, view.M23, view.M33);
        float near = float.MaxValue, far = 0;
        foreach (var (centre, radius) in spheres)
        {
            float depth = Vector3.Dot(centre - eye, forward);
            (near, far) = (Math.Min(near, depth - radius * 2), Math.Max(far, depth + radius * 2));
        }

        near = Math.Max(0.25f, near);
        return (near, Math.Max(far, near + 1));
    }

    /// <summary>
    /// Replaces overlapping rectangles by their bounding rectangle until none overlap.
    /// </summary>
    static void Join(List<PixelRect> rects, int height)
    {
        for (bool joined = true; joined;)
        {
            joined = false;
            for (int i = 0; i < rects.Count && !joined; i++)
            {
                for (int j = i + 1; j < rects.Count && !joined; j++)
                {
                    var (a, b) = (rects[i], rects[j]);
                    int left = Math.Min(a.X, b.X), right = Math.Max(a.X + (int)a.Width, b.X + (int)b.Width);
                    int bottom = Math.Min(a.Y, b.Y), top = Math.Max(a.Y + (int)a.Height, b.Y + (int)b.Height);
                    if (a.X >= b.X + (int)b.Width || b.X >= a.X + (int)a.Width ||
                        a.Y >= b.Y + (int)b.Height || b.Y >= a.Y + (int)a.Height) continue;
                    rects[i] = new PixelRect(left, bottom, (uint)(right - left), (uint)(top - bottom));
                    rects.RemoveAt(j);
                    joined = true;
                }
            }
        }
    }

    /// <summary>
    /// Frees the program.
    /// </summary>
    public void Dispose() => _program.Dispose();

    /// <summary>
    /// The scissor round the sphere's projection, <paramref name="pad"/> pixels wider, in the picture's attachment rows: measured from the bottom
    /// when <paramref name="bottomUp"/> (Vulkan's targets), else from the top (Metal's, <see cref="IGpuContext.RenderTargetsBottomUp"/> false); the
    /// whole picture when the sphere reaches behind the eye, null when it is off screen.
    /// </summary>
    internal static PixelRect? Bounds(Vector3 centre, float radius, Matrix4x4 viewProjection, int width, int height, int pad, bool bottomUp)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        for (int corner = 0; corner < 8; corner++)
        {
            var p = centre + new Vector3((corner & 1) == 0 ? -radius : radius, (corner & 2) == 0 ? -radius : radius,
                (corner & 4) == 0 ? -radius : radius);
            var clip = Vector4.Transform(new Vector4(p, 1), viewProjection);
            if (clip.W <= 0.01f) return new PixelRect(0, 0, (uint)width, (uint)height);
            float x = (clip.X / clip.W * 0.5f + 0.5f) * width, y = (0.5f - clip.Y / clip.W * 0.5f) * height;   // top-left pixels
            (x0, y0, x1, y1) = (MathF.Min(x0, x), MathF.Min(y0, y), MathF.Max(x1, x), MathF.Max(y1, y));
        }
        int left = Math.Max(0, (int)MathF.Floor(x0) - pad), right = Math.Min(width, (int)MathF.Ceiling(x1) + pad);
        int top = Math.Max(0, (int)MathF.Floor(y0) - pad), bottom = Math.Min(height, (int)MathF.Ceiling(y1) + pad);
        if (right <= left || bottom <= top) return null;
        return new PixelRect(left, bottomUp ? height - bottom : top, (uint)(right - left), (uint)(bottom - top));
    }
}