using System.Numerics;
using Meitou.Data.Textures;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Project the baked masks in prop space so detail follows each attachment without UV seams.
/// </summary>
sealed class ChristmasMaterial : IDisposable
{
    /// <summary>
    /// Keep projection coordinates in Blender prop units and light in world space.
    /// </summary>
    const string Vertex = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        uniform mat4 uViewProjection;
        uniform mat4 uRotation;
        uniform vec3 uOffset;
        uniform vec3 uSun;
        uniform vec4 uPaint;
        out vec3 vLocal;
        out vec3 vWeight;
        out vec2 vLight;
        void main()
        {
            vec3 relative = uOffset + mat3(uRotation) * aPos;
            gl_Position = uViewProjection * vec4(relative, 1.0);
            bool textured = uPaint.a >= 5.0;
            vLocal = textured ? vec3(aNormal.xy, 0.0) : aPos;
            vWeight = textured ? vec3(0.0) : aNormal * aNormal;
            vec3 rgb = mod(floor(aNormal.z / vec3(1.0, 256.0, 65536.0)), 256.0);
            vec3 n = normalize(mat3(uRotation) * (textured ? rgb / 127.5 - 1.0 : aNormal));
            float diffuse = max(dot(n, uSun), 0.0);
            float highlight = max(dot(n, normalize(uSun - normalize(relative))), 0.0);
            vLight = vec2(0.52 + 0.4 * diffuse + 0.11 * n.y, highlight);
        }
        """;

    /// <summary>
    /// Finishes 5 through 7 use the sleigh, tree and Skeleton Arm atlases. The remaining finishes share the weathering masks.
    /// </summary>
    const string Fragment = """
        #version 330 core
        in vec3 vLocal;
        in vec3 vWeight;
        in vec2 vLight;
        uniform vec4 uPaint;
        uniform sampler2D uMasks;
        uniform sampler2D uSceneDepth;
        uniform vec2 uDepthScale;
        out vec4 fragColour;
        """ + DepthConvention.Glsl + """
        void main()
        {
            float scene = texelFetch(uSceneDepth, ivec2(gl_FragCoord.xy * uDepthScale), 0).r;
            if (depthNearerThan(scene, gl_FragCoord.z)) discard;

            if (uPaint.a >= 5.0)
            {
                vec4 texel = texture(uMasks, vLocal.xy);
                float light = uPaint.a == 6.0 ? 0.81 + 0.36 * vLight.x : 0.53 + 0.69 * vLight.x;
                fragColour = vec4(texel.rgb * light, 1.0);
                return;
            }

            vec3 w = vWeight * vWeight;
            w /= max(dot(w, vec3(1.0)), 0.0001);
            vec3 p = vLocal * (uPaint.a == 3.0 ? 0.42 : 0.114);
            if (uPaint.a < 0.0) p = vLocal * 0.32;
            vec4 mask = texture(uMasks, p.zy) * w.x + texture(uMasks, p.xz) * w.y + texture(uMasks, p.xy) * w.z;
            // Packed snow keeps blue shadows and small highlights in the grain, without the workshop's ochre weathering.
            if (uPaint.a < 0.0)
            {
                float light = smoothstep(0.35, 1.05, vLight.x);
                vec3 ice = mix(vec3(0.56, 0.68, 0.84), vec3(0.98, 1.0, 1.0), light);
                vec3 crystal = fract(floor(vLocal * 6.0) * vec3(0.1031, 0.1030, 0.0973));
                crystal += dot(crystal, crystal.yzx + 33.33);
                float fleck = fract((crystal.x + crystal.y) * crystal.z);
                float grain = (mask.r - 0.5) * 0.39 + (fleck - 0.5) * 0.105;
                float sparkle = smoothstep(0.94, 1.0, fleck) * (0.08 + 0.16 * vLight.y);
                fragColour = vec4(ice + grain + sparkle, 1.0);
                return;
            }

            vec3 base = uPaint.rgb;
            float dust = mask.r - 0.5;
            vec3 worn = mix(base, vec3(0.64, 0.51, 0.34), 0.16);
            vec3 colour = mix(worn, vec3(0.44, 0.31, 0.19), mask.g * 0.67);
            if (uPaint.a == 1.0)
                colour = mix(worn, vec3(0.19, 0.22, 0.16), mask.g * 0.78) + pow(vLight.y, 18.0) * 0.38;
            if (uPaint.a == 2.0)
                colour = worn * (0.53 + mask.b * 0.93);
            if (uPaint.a == 3.0)
                colour = worn * (0.76 + mask.a * 0.48);
            colour = (colour * (1.0 + dust * 0.59) + vec3(0.065, 0.045, 0.028)) * vLight.x;
            fragColour = vec4(uPaint.a == 4.0 ? base : colour, 1.0);
        }
        """;

    /// <summary>
    /// Pipelines for the marker targets and vertex layout.
    /// </summary>
    internal readonly NativeSegment Segment;

    /// <summary>
    /// Seasonal shader and its draw parameters.
    /// </summary>
    readonly LegacyProgram _program;

    /// <summary>
    /// Per-frame camera, light and resolution followed by the rigid placement and material.
    /// </summary>
    readonly UniformHandle _vp, _sun, _depthScale, _offset, _rotation, _paint;

    /// <summary>
    /// Scene depth for occlusion.
    /// </summary>
    readonly SamplerSlot _depth;

    /// <summary>
    /// The repeating detail map with a full mip chain.
    /// </summary>
    readonly GpuTexture _texture, _boards, _treeAtlas;

    /// <summary>
    /// Optional installed Skeleton Arm texture.
    /// </summary>
    readonly GpuTexture? _arms;

    /// <summary>
    /// Shared binding for the two repeating maps.
    /// </summary>
    readonly SamplerSlot _masks;

    /// <summary>
    /// Views with the same linear mip-filtering sampler.
    /// </summary>
    readonly SampledTexture _weathering, _timber, _tree, _limbs;

    /// <summary>
    /// Prepare the tile views once for both backends.
    /// </summary>
    internal ChristmasMaterial(IGpuContext gpu, ChristmasModels models)
    {
        _program = LegacyProgram.Create(gpu, Vertex, Fragment, "Christmas");
        Segment = new NativeSegment(gpu, _program, PrimitiveType.Triangles, "Christmas");
        _vp = _program.Uniform("uViewProjection");
        _sun = _program.Uniform("uSun");
        _depthScale = _program.Uniform("uDepthScale");
        _offset = _program.Uniform("uOffset");
        _rotation = _program.Uniform("uRotation");
        _paint = _program.Uniform("uPaint");
        _depth = _program.Sampler("uSceneDepth");

        _texture = Upload(gpu, models.Masks, "Christmas weathering");
        _boards = Upload(gpu, models.Boards, "Sleigh planks");
        _treeAtlas = Upload(gpu, models.TreeAtlas, "Christmas tree");
        const TextureWrapMode wrap = TextureWrapMode.Repeat;
        var sampler = gpu.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.LinearMipmapLinear, TextureMagFilter.Linear,
            wrap, wrap, wrap, false, DepthFunction.Lequal, false, 1, false, 0));
        _masks = _program.Sampler("uMasks");
        _weathering = new SampledTexture(sampler, _texture.View());
        _tree = new SampledTexture(sampler, _treeAtlas.View());
        _timber = new SampledTexture(sampler, _boards.View());

        if (models.Arms is { } arms) _arms = Upload(gpu, arms, "Skeleton Arms");
        _limbs = _arms is null ? _weathering : new SampledTexture(sampler, _arms.View());
    }

    /// <summary>
    /// Average each channel independently as linear data.
    /// </summary>
    static GpuTexture Upload(IGpuContext gpu, RgbaImage image, string name)
    {
        var levels = TerrainTextures.Mips(image.Pixels, image.Width, image.Height);
        using var batch = gpu.Uploads.Begin();
        var texture = batch.Create(new TextureDesc(InternalFormat.Rgba8, image.Width, image.Height, levels.Length,
            Use: TextureUse.Sampled | TextureUse.TransferDst, Name: name));

        for (int i = 0; i < levels.Length; i++)
        {
            uint width = (uint)Math.Max(1, image.Width >> i);
            uint height = (uint)Math.Max(1, image.Height >> i);
            batch.Write(texture, i, 0, new PixelRect(0, 0, width, height), levels[i]);
        }

        return texture;
    }

    /// <summary>
    /// Share the marker camera and scene depth.
    /// </summary>
    internal void Frame(Matrix4x4 vp, Vector3 sun, SampledTexture depth, float x, float y)
    {
        _program.Set(_vp, in vp);
        _program.Set(_sun, sun);
        _program.Set(_depthScale, x, y);
        _program.Bind(_depth, depth);
    }

    /// <summary>
    /// Draw one material group in the visible pass.
    /// </summary>
    internal void Draw(IGpuCommandList cmd, ChristmasModels.Surface surface, Vector3 relative, Matrix4x4 turn)
    {
        _program.Set(_offset, relative);
        _program.Set(_rotation, in turn);
        _program.Set(_paint, surface.Paint);
        _program.Bind(_masks, surface.Paint.W switch
        {
            5 => _timber,
            6 => _tree,
            SnowmanArms.Finish => _limbs,
            _ => _weathering,
        });
        _program.Flush(cmd);
        cmd.Draw((uint)surface.Count, 1, (uint)surface.First, 0);
    }

    /// <summary>
    /// Release the material resources with the marker renderer.
    /// </summary>
    public void Dispose()
    {
        _program.Dispose();
        _texture.Dispose();
        _boards.Dispose();
        _treeAtlas.Dispose();
        _arms?.Dispose();
    }
}
