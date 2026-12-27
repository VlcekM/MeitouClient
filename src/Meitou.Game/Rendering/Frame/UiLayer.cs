using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Post;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// The interface's own picture: the overlays draw into <see cref="Texture"/> (transparent, display size, premultiplied alpha) instead of the
/// world's backbuffer, and <see cref="Composite"/> lays it over the backbuffer just before the present. The same colours come out as when the
/// overlays drew straight onto the backbuffer (a straight-alpha blend onto a cleared target, with the alpha channel accumulating
/// <c>a + dst.a * (1 - a)</c>, is the premultiplied "over" operator, and the composite is <c>ui + back * (1 - ui.a)</c>); the point is that
/// a later stage (frame generation) can take the world picture without the interface. The composite writes the finished picture into a texture
/// of its own, <see cref="Final"/>, top-down (row 0 is the top, like the swapchain image and like the depth and motion vectors frame generation
/// reads, which the post chain makes bottom-up in GL's convention but whose layout the FidelityFX inputs take as D3D's): the flip the present
/// blit made now happens here, in the sampling of the two textures.
/// </summary>
public sealed class UiLayer : IDisposable
{
    /// <summary>
    /// The composite's fragment shader: the interface over the world picture (<c>ui + back * (1 - ui.a)</c>), both read bottom-up and written
    /// top-down.
    /// </summary>
    const string Fragment = """
        #version 330 core
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uUi;
        uniform sampler2D uBack;
        void main()
        {
            // Both textures are bottom-up; the picture written is top-down.
            vec2 uv = vec2(vUv.x, 1.0 - vUv.y);
            vec4 ui = texture(uUi, uv);
            fragColour = vec4(ui.rgb + texture(uBack, uv).rgb * (1.0 - ui.a), 1.0);
        }
        """;

    /// <summary>
    /// Shared Rec.709 gamma-2.2 to BT.2020 ST.2084 PQ helper for HDR10 output (docs/render-post.md "HDR output").
    /// </summary>
    const string HdrEncodeGlsl = """
        vec3 toHdr10Pq(vec3 gamma709, float paperNits)
        {
            const float M1 = 0.1593017578125, M2 = 78.84375, C1 = 0.8359375, C2 = 18.8515625, C3 = 18.6875;
            const mat3 TO_2020 = mat3(0.6274, 0.0691, 0.0164, 0.3293, 0.9195, 0.0880, 0.0433, 0.0114, 0.8956);
            vec3 linear709 = pow(max(gamma709, 0.0), vec3(2.2));
            vec3 y = pow(clamp(TO_2020 * linear709 * paperNits / 10000.0, 0.0, 1.0), vec3(M1));
            return pow((C1 + C2 * y) / (1.0 + C3 * y), vec3(M2));
        }
        """;

    /// <summary>
    /// The same composite for HDR output (docs/render-post.md "HDR output"): the picture's gamma undone, paper white placed, BT.2020 primaries, PQ.
    /// </summary>
    const string HdrFragment =
        """
        #version 330 core
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uUi;
        uniform sampler2D uBack;
        uniform float uPaperNits;
        """ + "\n" + HdrEncodeGlsl + "\n" + """
        void main()
        {
            vec2 uv = vec2(vUv.x, 1.0 - vUv.y);
            vec4 ui = texture(uUi, uv);
            vec3 c = ui.rgb + max(texture(uBack, uv).rgb, 0.0) * (1.0 - ui.a);
            fragColour = vec4(toHdr10Pq(c, uPaperNits), 1.0);
        }
        """;

    /// <summary>
    /// Encodes the bottom-up world backbuffer alone into a top-down BT.2020 PQ picture, for HDR10 frame generation (AMD swapchain and DLSS-G
    /// HUD-less colour).
    /// </summary>
    const string HdrWorldFragment =
        """
        #version 330 core
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uBack;
        uniform float uPaperNits;
        """ + "\n" + HdrEncodeGlsl + "\n" + """
        void main()
        {
            vec2 uv = vec2(vUv.x, 1.0 - vUv.y);
            fragColour = vec4(toHdr10Pq(texture(uBack, uv).rgb, uPaperNits), 1.0);
        }
        """;

    /// <summary>
    /// Encodes the bottom-up premultiplied SDR interface layer into a top-down premultiplied BT.2020 PQ picture (RGBA16F, keeping full alpha
    /// precision for AMD's UI composition and DLSS-G's UI recomposition).
    /// </summary>
    const string HdrUiFragment =
        """
        #version 330 core
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uUi;
        uniform float uPaperNits;
        """ + "\n" + HdrEncodeGlsl + "\n" + """
        void main()
        {
            vec2 uv = vec2(vUv.x, 1.0 - vUv.y);
            vec4 ui = texture(uUi, uv);
            vec3 straight = ui.a > 1e-5 ? clamp(ui.rgb / ui.a, 0.0, 1.0) : vec3(0.0);
            vec3 pqRgb = toHdr10Pq(straight, uPaperNits);
            fragColour = vec4(pqRgb * ui.a, ui.a);
        }
        """;

    /// <summary>
    /// Composites an already top-down premultiplied UI texture over an already top-down world texture (<c>ui + back * (1 - ui.a)</c>), matching
    /// DLSS-G's UI recomposition and AMD's UI composition shader identically.
    /// </summary>
    const string TopDownCompositeFragment = """
        #version 330 core
        in vec2 vUv;
        out vec4 fragColour;
        uniform sampler2D uUi;
        uniform sampler2D uBack;
        void main()
        {
            vec4 ui = texture(uUi, vUv);
            fragColour = vec4(ui.rgb + texture(uBack, vUv).rgb * (1.0 - ui.a), 1.0);
        }
        """;

    /// <summary>
    /// The device the textures and the composite run on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The composite program (<see cref="Fragment"/> on the full-screen post vertex shader).
    /// </summary>
    readonly LegacyProgram _program;

    /// <summary>
    /// The HDR composite and split-encoding programs, made on first HDR use.
    /// </summary>
    LegacyProgram? _hdrProgram, _hdrWorldProgram, _hdrUiProgram, _topDownCompositeProgram;

    /// <summary>
    /// The composite's samplers: the interface (<c>uUi</c>) and the world picture (<c>uBack</c>).
    /// </summary>
    readonly SamplerSlot _samplerUi, _samplerBack;

    /// <summary>
    /// The nearest-filtered, edge-clamped sampler both textures are read with.
    /// </summary>
    readonly SampledTexture _pointSampler;

    /// <summary>
    /// The interface picture (<see cref="Texture"/>), the composite's output (<see cref="Final"/>), and the HDR composite and split world/UI outputs;
    /// null until first made, remade at a new size.
    /// </summary>
    GpuTexture? _texture, _final, _hdrFinal, _hdrWorld, _hdrUi;

    /// <summary>
    /// Builds the composite program and its point sampler on <paramref name="gpu"/>.
    /// </summary>
    public UiLayer(IGpuContext gpu)
    {
        this._gpu = gpu;
        _program = LegacyProgram.Create(gpu, PostProcessShaders.Vertex, Fragment, "ui composite");
        _samplerUi = _program.Sampler("uUi");
        _samplerBack = _program.Sampler("uBack");
        _pointSampler = new(gpu.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.Nearest, TextureMagFilter.Nearest, TextureWrapMode.ClampToEdge,
            TextureWrapMode.ClampToEdge, TextureWrapMode.Repeat, false, DepthFunction.Lequal, false, 1, false, 0)), default);
    }

    /// <summary>
    /// What the overlays draw into: valid after <see cref="Clear"/> of the frame.
    /// </summary>
    public GpuTexture? Texture => _texture;

    /// <summary>
    /// The finished picture (world and interface), top-down: valid after <see cref="Composite"/>. What the present shows and a screenshot reads.
    /// </summary>
    public GpuTexture? Final => _final;

    /// <summary>
    /// Makes the texture again when the size changed, and clears it to transparent (the first thing of a frame, before any overlay draws).
    /// </summary>
    public GpuTexture Clear(int width, int height)
    {
        if (_texture is null || _texture.Desc.Width != width || _texture.Desc.Height != height)
        {
            _texture?.Dispose();   // released after the frames in flight
            var desc = new TextureDesc(InternalFormat.Rgba8, width, height,
                Use: TextureUse.ColourTarget | TextureUse.Sampled | TextureUse.TransferSrc, Name: "ui layer");
            _texture = _gpu.CreateTexture(desc);
        }
        var cmd = _gpu.BeginNative("ui layer clear");
        cmd.BeginRendering(new RenderingDesc(new RenderTarget(_texture.Attachment(), LoadOp.Clear, default), default, width, height));
        cmd.EndRendering();
        _gpu.EndNative(cmd);
        return _texture;
    }

    /// <summary>
    /// Draws the layer over <paramref name="world"/> (the same size) into <see cref="Final"/>, flipped to top-down: <c>ui + world * (1 - ui.a)</c>.
    /// </summary>
    public GpuTexture? Composite(GpuTexture world)
    {
        if (_texture is null) return null;

        _final = Sized(_final, InternalFormat.Rgba8, world, "final");
        Draw(_program, _samplerUi, _texture, _samplerBack, world, _final, "ui composite");
        return _final;
    }

    /// <summary>
    /// As <see cref="Composite"/>, into a 10-bit PQ picture for an HDR swapchain. Screenshots still read <see cref="Composite"/>'s.
    /// </summary>
    public GpuTexture? CompositeHdr(GpuTexture world, float paperNits)
    {
        if (_texture is null) return null;

        var p = _hdrProgram ??= LegacyProgram.Create(_gpu, PostProcessShaders.Vertex, HdrFragment, "ui composite hdr");
        p.Set(p.Uniform("uPaperNits"), paperNits);
        _hdrFinal = Sized(_hdrFinal, InternalFormat.Rgb10A2, world, "final hdr");
        Draw(p, p.Sampler("uUi"), _texture, p.Sampler("uBack"), world, _hdrFinal, "ui composite hdr");
        return _hdrFinal;
    }

    /// <summary>
    /// Encodes the bottom-up HDR <paramref name="world"/> backbuffer alone into a top-down 10-bit BT.2020 PQ picture, for HDR10 frame generation.
    /// </summary>
    public GpuTexture EncodeHdrWorld(GpuTexture world, float paperNits)
    {
        var p = _hdrWorldProgram ??= LegacyProgram.Create(_gpu, PostProcessShaders.Vertex, HdrWorldFragment, "hdr world encode");
        p.Set(p.Uniform("uPaperNits"), paperNits);
        _hdrWorld = Sized(_hdrWorld, InternalFormat.Rgb10A2, world, "hdr world");
        DrawSingle(p, p.Sampler("uBack"), world, _hdrWorld, "hdr world encode");
        return _hdrWorld;
    }

    /// <summary>
    /// Encodes the bottom-up interface layer into a top-down premultiplied RGBA16F BT.2020 PQ picture, keeping full alpha precision for HDR10 frame
    /// generation UI composition.
    /// </summary>
    public GpuTexture? EncodeHdrUi(float paperNits)
    {
        if (_texture is null) return null;

        var p = _hdrUiProgram ??= LegacyProgram.Create(_gpu, PostProcessShaders.Vertex, HdrUiFragment, "hdr ui encode");
        p.Set(p.Uniform("uPaperNits"), paperNits);
        _hdrUi = Sized(_hdrUi, InternalFormat.Rgba16F, _texture, "hdr ui");
        DrawSingle(p, p.Sampler("uUi"), _texture, _hdrUi, "hdr ui encode");
        return _hdrUi;
    }

    /// <summary>
    /// Composites an already top-down premultiplied PQ <paramref name="hdrUi"/> over a top-down PQ <paramref name="hdrWorld"/> into a 10-bit PQ
    /// picture, matching frame generation's UI recomposition identically.
    /// </summary>
    public GpuTexture CompositeHdrPreencoded(GpuTexture hdrWorld, GpuTexture hdrUi)
    {
        var p = _topDownCompositeProgram ??= LegacyProgram.Create(_gpu, PostProcessShaders.Vertex, TopDownCompositeFragment, "ui composite pq");
        _hdrFinal = Sized(_hdrFinal, InternalFormat.Rgb10A2, hdrWorld, "final hdr");
        Draw(p, p.Sampler("uUi"), hdrUi, p.Sampler("uBack"), hdrWorld, _hdrFinal, "ui composite pq");
        return _hdrFinal;
    }

    /// <summary>
    /// Releases the HDR-only intermediate textures when HDR output is turned off.
    /// </summary>
    public void ReleaseHdr()
    {
        _hdrFinal?.Dispose();
        _hdrWorld?.Dispose();
        _hdrUi?.Dispose();
        _hdrFinal = _hdrWorld = _hdrUi = null;
    }

    /// <summary>
    /// The texture, made again when its size is not <paramref name="reference"/>'s.
    /// </summary>
    GpuTexture Sized(GpuTexture? current, InternalFormat format, GpuTexture reference, string name)
    {
        int width = reference.Desc.Width, height = reference.Desc.Height;
        if (current is not null && current.Desc.Width == width && current.Desc.Height == height) return current;

        current?.Dispose();   // released after the frames in flight
        return _gpu.CreateTexture(new TextureDesc(format, width, height,
            Use: TextureUse.ColourTarget | TextureUse.TransferSrc | TextureUse.Sampled, Name: name));
    }

    /// <summary>
    /// Draws a two-input full-screen pass (<paramref name="ui"/> and <paramref name="back"/>) into <paramref name="target"/>.
    /// </summary>
    void Draw(LegacyProgram shader, SamplerSlot uiSlot, GpuTexture ui, SamplerSlot backSlot, GpuTexture back, GpuTexture target, string passName)
    {
        int width = target.Desc.Width, height = target.Desc.Height;
        var t = PassTargets.Of(target, null).At(new PixelViewport(0, 0, width, height, 0, 1));
        var cmd = _gpu.BeginNative(passName);
        cmd.BeginRendering(t.Rendering);
        var state = DrawState.For(t.Formats, _gpu.DepthClamp);
        state.Record(cmd, t);
        var pipeline = state.Pipeline(shader.Program, shader.VertexLayout([]), PrimitiveType.Triangles, t.Formats, passName);
        cmd.BindPipeline(_gpu.Pipelines.Get(pipeline));
        shader.Bind(uiSlot, _pointSampler with { View = ui.View() });
        shader.Bind(backSlot, _pointSampler with { View = back.View() });
        shader.Flush(cmd);
        cmd.Draw(3);
        cmd.EndRendering();
        _gpu.EndNative(cmd);
    }

    /// <summary>
    /// Draws a single-input full-screen pass (<paramref name="source"/>) into <paramref name="target"/>.
    /// </summary>
    void DrawSingle(LegacyProgram shader, SamplerSlot slot, GpuTexture source, GpuTexture target, string passName)
    {
        int width = target.Desc.Width, height = target.Desc.Height;
        var t = PassTargets.Of(target, null).At(new PixelViewport(0, 0, width, height, 0, 1));
        var cmd = _gpu.BeginNative(passName);
        cmd.BeginRendering(t.Rendering);
        var state = DrawState.For(t.Formats, _gpu.DepthClamp);
        state.Record(cmd, t);
        var pipeline = state.Pipeline(shader.Program, shader.VertexLayout([]), PrimitiveType.Triangles, t.Formats, passName);
        cmd.BindPipeline(_gpu.Pipelines.Get(pipeline));
        shader.Bind(slot, _pointSampler with { View = source.View() });
        shader.Flush(cmd);
        cmd.Draw(3);
        cmd.EndRendering();
        _gpu.EndNative(cmd);
    }

    /// <summary>
    /// Releases the textures and programs (after the frames in flight).
    /// </summary>
    public void Dispose()
    {
        _texture?.Dispose();
        _final?.Dispose();
        ReleaseHdr();
        _hdrProgram?.Dispose();
        _hdrWorldProgram?.Dispose();
        _hdrUiProgram?.Dispose();
        _topDownCompositeProgram?.Dispose();
    }
}
