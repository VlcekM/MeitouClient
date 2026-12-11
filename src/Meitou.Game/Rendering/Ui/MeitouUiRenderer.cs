using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Ui;

/// <summary>
/// Zero-allocation, uber-batched 2D GPU UI renderer for the native Meitou HUD and mod panels.
/// Records analytical SDF primitives, GPU-tiled rust plates, GPU 9-slice surfaces, sprites/live portraits, and <see cref="UiFont"/> glyphs
/// into pooled vertex buffers with per-dock retained command slices and single-pass draw coalescing over <see cref="IGpuContext"/> (Vulkan &amp; Metal).
/// </summary>
internal sealed unsafe class MeitouUiRenderer : IDisposable
{
    #region Types

    /// <summary>
    /// A coalesced draw run sharing one bound texture and one scissor rectangle.
    /// </summary>
    readonly record struct DrawRun(SampledTexture Texture, PixelRect Scissor, int FirstVertex, int VertexCount);

    /// <summary>
    /// Retained vertex and run slice for one dock, replayed without rebuilding layout or text when its state hash is unchanged.
    /// </summary>
    sealed class DockSlice
    {
        /// <summary>
        /// State hash this slice was recorded for.
        /// </summary>
        public ulong StateHash;

        /// <summary>
        /// Viewport width and height this slice was recorded for.
        /// </summary>
        public int Width, Height;

        /// <summary>
        /// <see cref="UiFont.Changes"/> generation this slice was recorded under.
        /// </summary>
        public int FontGeneration;

        /// <summary>
        /// Cached vertex floats.
        /// </summary>
        public float[] Vertices = [];

        /// <summary>
        /// Valid float count in <see cref="Vertices"/>.
        /// </summary>
        public int FloatCount;

        /// <summary>
        /// Cached runs with vertex offsets relative to the start of this slice.
        /// </summary>
        public readonly List<DrawRun> Runs = [];

        /// <summary>
        /// Cached opaque rectangles contributed by this dock.
        /// </summary>
        public readonly List<UiRect> OpaqueRects = [];
    }

    #endregion

    #region Fields

    /// <summary>
    /// Maximum cached font sizes kept simultaneously.
    /// </summary>
    const int MaxFonts = 16;

    /// <summary>
    /// The GPU context (Vulkan or Metal).
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// Compiled uber-shader.
    /// </summary>
    readonly MeitouUiShader _shader;

    /// <summary>
    /// Resolved path to the primary UI font (<c>Exo2-SemiBold.ttf</c>); null if unavailable.
    /// </summary>
    readonly string? _fontPath;

    /// <summary>
    /// Resolved path to Kenshi's display stamp/cowboy banner font (<c>MailartRubberstamp-Regular.ttf</c>); null if unavailable.
    /// </summary>
    readonly string? _bannerFontPath;

    /// <summary>
    /// Cached <see cref="UiFont"/> instances by integer pixel height.
    /// </summary>
    readonly Dictionary<int, UiFont> _fonts = [];

    /// <summary>
    /// Cached display banner <see cref="UiFont"/> instances (<c>MailartRubberstamp-Regular.ttf</c>) by integer pixel height.
    /// </summary>
    readonly Dictionary<int, UiFont> _bannerFonts = [];

    /// <summary>
    /// Pooled frame vertex buffer (grows on demand, never reallocated on steady-state frames).
    /// </summary>
    float[] _vertices = new float[MeitouUiShader.VertexFloats * 6 * 256];

    /// <summary>
    /// Number of floats currently written into <see cref="_vertices"/>.
    /// </summary>
    int _floatCount;

    /// <summary>
    /// Coalesced draw runs queued for the next <see cref="Flush"/>.
    /// </summary>
    readonly List<DrawRun> _runs = new(32);

    /// <summary>
    /// Active clip stack in top-left framebuffer pixels.
    /// </summary>
    readonly Stack<UiRect> _clips = new(8);

    /// <summary>
    /// Active opacity multiplier stack (<c>0..1</c>) applied to emitted quads.
    /// </summary>
    readonly Stack<float> _opacities = new(4);

    /// <summary>
    /// Current effective opacity multiplier (<c>0..1</c>).
    /// </summary>
    float _opacity = 1f;

    /// <summary>
    /// Active 2D translation offset stack in framebuffer pixels (used for HUD slide transitions).
    /// </summary>
    readonly Stack<Vector2> _offsets = new(4);

    /// <summary>
    /// Current effective 2D translation offset in framebuffer pixels.
    /// </summary>
    Vector2 _offset;

    /// <summary>
    /// Opaque plate rectangles accumulated during the current frame.
    /// </summary>
    readonly List<UiRect> _opaqueRects = new(16);

    /// <summary>
    /// Opaque rectangles retained from the last completed frame for <see cref="OpaqueCoverage"/>.
    /// </summary>
    readonly List<UiRect> _previousOpaqueRects = new(16);

    /// <summary>
    /// Per-dock retained slices keyed by stable dock ID.
    /// </summary>
    readonly Dictionary<ulong, DockSlice> _dockSlices = [];

    /// <summary>
    /// Current viewport width and height.
    /// </summary>
    int _width = 1, _height = 1;

    /// <summary>
    /// Full-viewport scissor for the current frame.
    /// </summary>
    PixelRect _fullScissor;

    /// <summary>
    /// Cached opaque coverage from the last frame; negative while dirty.
    /// </summary>
    float _opaqueCoverage = -1f;

    /// <summary>
    /// Active dock slice being recorded (null when recording directly to the frame).
    /// </summary>
    DockSlice? _recordingDock;

    /// <summary>
    /// Frame buffer start indices when recording <see cref="_recordingDock"/>.
    /// </summary>
    int _recordStartFloat, _recordStartRun, _recordStartOpaque;

    /// <summary>
    /// Text size multiplier applied from the player's <c>Font size</c> setting.
    /// </summary>
    float _fontScale = 1f;

    /// <summary>
    /// Runtime <c>Kenshi_UI.png</c> atlas and indexed regions.
    /// </summary>
    public MeitouAtlas Atlas { get; }

    /// <summary>
    /// Text size multiplier applied to all font rasterisation and measurements (<c>1</c> at the default font size setting).
    /// </summary>
    public float FontScale
    {
        get => _fontScale;
        set
        {
            float clamped = Math.Clamp(value, 0.70f, 1.60f);
            if (MathF.Abs(clamped - _fontScale) <= 0.0005f) return;
            _fontScale = clamped;
            InvalidateAllDocks();
        }
    }

    /// <summary>
    /// Fraction (0..1) of the viewport covered by opaque native Meitou HUD plates in the last completed frame.
    /// </summary>
    public float OpaqueCoverage
    {
        get
        {
            if (_opaqueCoverage >= 0f) return _opaqueCoverage;
            if (_previousOpaqueRects.Count == 0 || _width <= 0 || _height <= 0) return _opaqueCoverage = 0f;
            var copy = new List<UiRect>(_previousOpaqueRects);
            return _opaqueCoverage = (float)Math.Clamp(UiPainter.UnionArea(copy) / ((double)_width * _height), 0, 1);
        }
    }

    #endregion

    #region Construction & Frame Lifecycle

    /// <summary>
    /// Creates the native Meitou UI renderer and loads its runtime atlas on <paramref name="gpu"/>.
    /// </summary>
    public MeitouUiRenderer(IGpuContext gpu, MyGuiResources resources, Func<string, string?> resolve, RgbaImage? preloadedAtlas = null)
    {
        _gpu = gpu;
        _shader = new MeitouUiShader(gpu);
        Atlas = new MeitouAtlas(gpu, resources, resolve, preloadedAtlas);
        _fontPath = resolve(UiPainter.StandardFontFile);
        _bannerFontPath = resolve("MailartRubberstamp-Regular.ttf");
    }

    /// <summary>
    /// Prepares the renderer for a new frame at viewport size <paramref name="width"/> × <paramref name="height"/>.
    /// </summary>
    public void BeginFrame(int width, int height)
    {
        _width = Math.Max(width, 1);
        _height = Math.Max(height, 1);
        _fullScissor = new PixelRect(0, 0, (uint)_width, (uint)_height);
        _floatCount = 0;
        _runs.Clear();
        _clips.Clear();
        _opacities.Clear();
        _opacity = 1f;
        _offsets.Clear();
        _offset = Vector2.Zero;
        _previousOpaqueRects.Clear();
        _previousOpaqueRects.AddRange(_opaqueRects);
        _opaqueRects.Clear();
        _opaqueCoverage = -1f;
        _recordingDock = null;
    }

    /// <summary>
    /// Attempts to replay a retained vertex slice for <paramref name="dockId"/> if <paramref name="stateHash"/> matches.
    /// When returning <see langword="false"/>, the caller should draw the dock and finish with <see cref="EndDock"/>.
    /// </summary>
    public bool TryReplayOrBeginDock(ulong dockId, ulong stateHash)
    {
        if (_opacity < 0.999f || _offset != Vector2.Zero) return false;

        if (!_dockSlices.TryGetValue(dockId, out var slice))
            _dockSlices[dockId] = slice = new DockSlice();

        int fontGen = UiFont.Changes;
        if (slice.StateHash == stateHash
            && slice.Width == _width
            && slice.Height == _height
            && slice.FontGeneration == fontGen
            && slice.FloatCount > 0)
        {
            ReplaySlice(slice);
            return true;
        }

        slice.StateHash = stateHash;
        slice.Width = _width;
        slice.Height = _height;
        slice.FontGeneration = fontGen;
        _recordingDock = slice;
        _recordStartFloat = _floatCount;
        _recordStartRun = _runs.Count;
        _recordStartOpaque = _opaqueRects.Count;
        return false;
    }

    /// <summary>
    /// Captures the vertices and runs emitted since <see cref="TryReplayOrBeginDock"/> into the dock's retained slice.
    /// </summary>
    public void EndDock()
    {
        if (_recordingDock is not { } slice) return;
        _recordingDock = null;

        // If a font atlas resized mid-dock, skip caching this frame so next frame records cleanly against the new atlas.
        if (UiFont.Changes != slice.FontGeneration)
        {
            slice.FloatCount = 0;
            return;
        }

        int count = _floatCount - _recordStartFloat;
        slice.FloatCount = count;
        if (count > 0)
        {
            if (slice.Vertices.Length < count) slice.Vertices = new float[count];
            Array.Copy(_vertices, _recordStartFloat, slice.Vertices, 0, count);
        }

        slice.Runs.Clear();
        int baseVertex = _recordStartFloat / MeitouUiShader.VertexFloats;
        for (int i = _recordStartRun; i < _runs.Count; i++)
        {
            var r = _runs[i];
            slice.Runs.Add(r with { FirstVertex = r.FirstVertex - baseVertex });
        }

        slice.OpaqueRects.Clear();
        for (int i = _recordStartOpaque; i < _opaqueRects.Count; i++) slice.OpaqueRects.Add(_opaqueRects[i]);
    }

    /// <summary>
    /// Invalidates all retained dock slices (e.g. after a theme or setting change).
    /// </summary>
    public void InvalidateAllDocks()
    {
        foreach (var slice in _dockSlices.Values) slice.FloatCount = 0;
    }

    /// <summary>
    /// Pushes a scissor clip rectangle intersected with the current clip.
    /// </summary>
    public void PushClip(UiRect rect)
    {
        var shifted = _offset == Vector2.Zero ? rect : new UiRect(rect.X + _offset.X, rect.Y + _offset.Y, rect.Width, rect.Height);
        var next = _clips.Count > 0 ? _clips.Peek().Intersect(shifted) : shifted.Intersect(new(0, 0, _width, _height));
        _clips.Push(next);
    }

    /// <summary>
    /// Pops the top scissor clip rectangle.
    /// </summary>
    public void PopClip()
    {
        if (_clips.Count > 0) _clips.Pop();
    }

    /// <summary>
    /// Pushes an opacity multiplier (<c>0..1</c>) combined with the current opacity for subsequent draws.
    /// </summary>
    public void PushOpacity(float opacity)
    {
        _opacities.Push(_opacity);
        _opacity = Math.Clamp(_opacity * opacity, 0f, 1f);
    }

    /// <summary>
    /// Pops the top opacity multiplier.
    /// </summary>
    public void PopOpacity()
    {
        _opacity = _opacities.Count > 0 ? _opacities.Pop() : 1f;
    }

    /// <summary>
    /// Pushes a 2D pixel translation offset combined with the current offset for subsequent draws (e.g. HUD slide transitions).
    /// </summary>
    public void PushOffset(Vector2 delta)
    {
        _offsets.Push(_offset);
        _offset += delta;
    }

    /// <summary>
    /// Pops the top 2D pixel translation offset.
    /// </summary>
    public void PopOffset()
    {
        _offset = _offsets.Count > 0 ? _offsets.Pop() : Vector2.Zero;
    }

    /// <summary>
    /// Submits all queued runs onto <paramref name="target"/> in a single native render pass, then clears the queue for any later layer.
    /// </summary>
    public void Flush(GpuTexture? target)
    {
        if (_floatCount == 0 || _runs.Count == 0 || target is null)
        {
            _floatCount = 0;
            _runs.Clear();
            return;
        }

        var t = PassTargets.Of(target, null).At(new PixelViewport(0, 0, _width, _height, 0, 1)) with { Scissor = _fullScissor };
        var cmd = _gpu.BeginNative("meitou ui");
        cmd.BeginRendering(t.Rendering);

        _shader.Program.Set(_shader.ScreenUniform, (float)_width, _height);

        int byteCount = _floatCount * 4;
        var upload = _gpu.Frame.AllocateConstants((ulong)byteCount, 16);
        MemoryMarshal.AsBytes(_vertices.AsSpan(0, _floatCount)).CopyTo(new Span<byte>(upload.Pointer, byteCount));

        var state = DrawState.For(t.Formats, _gpu.DepthClamp,
            blend: new BlendState(true, BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha,
                AlphaSrc: BlendingFactor.One, AlphaDst: BlendingFactor.OneMinusSrcAlpha));
        state.Record(cmd, t);

        const int stride = MeitouUiShader.VertexBytes;
        Span<LegacyProgram.Attribute?> attributes =
        [
            new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 0), InternalFormat.Rg32F, stride, false),
            new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 8), InternalFormat.Rg32F, stride, false),
            new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 16), InternalFormat.Rg32F, stride, false),
            new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 24), InternalFormat.Rgba32F, stride, false),
            new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 40), InternalFormat.Rgba32F, stride, false),
            new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 56), InternalFormat.Rgba32F, stride, false),
            new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 72), InternalFormat.Rgba32F, stride, false),
            new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 88), InternalFormat.Rgba32F, stride, false),
        ];

        var pipeline = _gpu.Pipelines.Get(state.Pipeline(_shader.Program.Program, _shader.Program.VertexLayout(attributes),
            PrimitiveType.Triangles, t.Formats, "meitou ui"));
        cmd.BindPipeline(pipeline);

        Span<GpuBufferBinding> buffers =
        [
            attributes[0]!.Value.Buffer, attributes[1]!.Value.Buffer, attributes[2]!.Value.Buffer, attributes[3]!.Value.Buffer,
            attributes[4]!.Value.Buffer, attributes[5]!.Value.Buffer, attributes[6]!.Value.Buffer, attributes[7]!.Value.Buffer,
        ];
        cmd.BindVertexBuffers(0, buffers);

        PixelRect lastScissor = _fullScissor;
        for (int i = 0; i < _runs.Count; i++)
        {
            var run = _runs[i];
            if (run.Scissor != lastScissor)
            {
                cmd.SetScissor(run.Scissor);
                lastScissor = run.Scissor;
            }

            _shader.Program.Bind(_shader.AtlasSampler, run.Texture);
            _shader.Program.Flush(cmd);
            cmd.Draw((uint)run.VertexCount, 1, (uint)run.FirstVertex, 0);
        }

        cmd.EndRendering();
        _gpu.EndNative(cmd);

        _floatCount = 0;
        _runs.Clear();
    }

    #endregion

    #region Drawing Primitives

    /// <summary>
    /// Draws a solid rounded rectangle with optional 1px inner border and top highlight hairline.
    /// </summary>
    public void Rect(UiRect r, Vector4 fill, float radius = 0f, Vector4? border = null, float borderWidth = 1f, float topHighlight = 0f)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        float bw = border is not null ? borderWidth : 0f;
        EmitQuad(Atlas.Atlas, r, r, Vector4.Zero, fill, border ?? Vector4.Zero,
            new Vector4(radius, bw, MeitouUiShader.ModeSolid, topHighlight), Vector4.Zero);
        if (fill.W >= 0.98f && radius <= 12f) RecordOpaque(r);
    }

    /// <summary>
    /// Draws a vertical linear gradient rounded rectangle from <paramref name="top"/> to <paramref name="bottom"/>.
    /// </summary>
    public void GradientRect(UiRect r, Vector4 top, Vector4 bottom, float radius = 0f)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        EmitQuad(Atlas.Atlas, r, r, Vector4.Zero, top, bottom,
            new Vector4(radius, -1f, MeitouUiShader.ModeSolid, 0f), Vector4.Zero);
    }

    /// <summary>
    /// Draws an analytical soft drop shadow behind <paramref name="r"/>.
    /// </summary>
    public void Shadow(UiRect r, float radius, float blur, float offsetY, Vector4 colour)
    {
        if (r.Width <= 0 || r.Height <= 0 || colour.W <= 0.001f) return;
        var box = new UiRect(r.X, r.Y + offsetY, r.Width, r.Height);
        var expanded = new UiRect(box.X - blur, box.Y - blur, box.Width + blur * 2f, box.Height + blur * 2f);
        EmitQuad(Atlas.Atlas, expanded, box, Vector4.Zero, colour, Vector4.Zero,
            new Vector4(radius, blur, MeitouUiShader.ModeShadow, 0f), Vector4.Zero);
    }

    /// <summary>
    /// Draws a recessed well (<c>.m-well</c>) with inner top/edge shadow and 1px rim.
    /// </summary>
    public void Well(UiRect r, Vector4 fill, Vector4 border, float radius = 5f)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        EmitQuad(Atlas.Atlas, r, r, Vector4.Zero, fill, border,
            new Vector4(radius, 1f, MeitouUiShader.ModeWell, 0f), Vector4.Zero);
    }

    /// <summary>
    /// Draws a GPU UV-tiled rust plate (<c>.m-plate</c>) with vertical gradient tint, 1px inner rim, and top highlight hairline.
    /// </summary>
    public void RustPlate(UiRect r, Vector4 tintTop, Vector4 tintBottom, float radius, float rustOpacity, float plateOpacity,
        float rimAlpha = 0.19f, Vector2 tileOffset = default)
    {
        if (r.Width <= 0 || r.Height <= 0 || plateOpacity <= 0.001f) return;
        var rust = Atlas.Rust;
        if (!Atlas.HasAtlas || !rust.Valid)
        {
            GradientRect(r, tintTop with { W = plateOpacity }, tintBottom with { W = plateOpacity }, radius);
            return;
        }

        EmitQuad(Atlas.Atlas, r, r, new Vector4(plateOpacity, 0f, tileOffset.X, tileOffset.Y),
            tintTop, tintBottom, new Vector4(radius, rimAlpha, MeitouUiShader.ModeRustPlate, rustOpacity), rust.RectUv);
        if (plateOpacity >= 0.98f) RecordOpaque(r);
    }

    /// <summary>
    /// Draws a GPU 9-sliced atlas region clipped to <paramref name="radius"/>.
    /// </summary>
    public void NineSlice(MeitouAtlas.AtlasRegion region, UiRect r, float slicePxX, float slicePxY, float radius,
        Vector4 tint, Vector4? border = null, float borderWidth = 0f, float topHighlight = 0f)
    {
        if (r.Width <= 0 || r.Height <= 0 || !region.Valid) return;
        float srcX = Math.Clamp(slicePxX / Math.Max(region.PixelWidth, 1f), 0.01f, 0.48f);
        float srcY = Math.Clamp(slicePxY / Math.Max(region.PixelHeight, 1f), 0.01f, 0.48f);
        EmitQuad(Atlas.Atlas, r, r, new Vector4(srcX, srcY, slicePxX, slicePxY), tint, border ?? Vector4.Zero,
            new Vector4(radius, border is not null ? borderWidth : 0f, MeitouUiShader.ModeNineSlice, topHighlight), region.RectUv);
    }

    /// <summary>
    /// Draws a textured sprite from <see cref="Atlas"/> clipped to <paramref name="radius"/>.
    /// </summary>
    public void Sprite(MeitouAtlas.AtlasRegion region, UiRect r, Vector4 tint, float radius = 0f, Vector4? border = null, float borderWidth = 0f)
    {
        if (r.Width <= 0 || r.Height <= 0 || !region.Valid) return;
        var b = region.BoundsUv;
        EmitSpriteQuad(Atlas.Atlas, r, b.X, b.Y, b.Z, b.W, tint, radius, border, borderWidth);
    }

    /// <summary>
    /// Draws a custom GPU texture (live portrait atlas, rib-cage overlay, mod icon) with optional vertical flip (<paramref name="flipV"/>).
    /// </summary>
    public void Texture(SampledTexture texture, UiRect r, Vector4 uvBounds, Vector4 tint, float radius = 0f,
        bool flipV = false, Vector4? border = null, float borderWidth = 0f, float bottomFade = 0f, float sideFade = 0f, float topFade = 0f)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        float v0 = flipV ? uvBounds.W : uvBounds.Y;
        float v1 = flipV ? uvBounds.Y : uvBounds.W;
        EmitSpriteQuad(texture, r, uvBounds.X, v0, uvBounds.Z, v1, tint, radius, border, borderWidth, bottomFade, sideFade, topFade);
    }

    /// <summary>
    /// Draws a custom GPU texture rotated clockwise by <paramref name="angleRadians"/> around the centre of <paramref name="r"/> (used for
    /// rotated inventory item icons and the map camera arrow).
    /// </summary>
    public void RotatedTexture(SampledTexture texture, UiRect r, Vector4 uvBounds, float angleRadians, Vector4 tint, bool flipV = false)
    {
        if (_opacity <= 0.001f || r.Width <= 0f || r.Height <= 0f || tint.W <= 0.001f) return;

        if (MathF.Abs(angleRadians) < 1e-5f)
        {
            Texture(texture, r, uvBounds, tint, flipV: flipV);
            return;
        }

        float hw = r.Width * 0.5f;
        float hh = r.Height * 0.5f;
        float cx = r.X + hw + _offset.X;
        float cy = r.Y + hh + _offset.Y;
        float cos = MathF.Cos(angleRadians);
        float sin = MathF.Sin(angleRadians);

        Vector2 Rot(float lx, float ly) => new(cx + lx * cos - ly * sin, cy + lx * sin + ly * cos);
        var p0 = Rot(-hw, -hh);
        var p1 = Rot(hw, -hh);
        var p2 = Rot(hw, hh);
        var p3 = Rot(-hw, hh);

        float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
        float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
        float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
        float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
        var scissor = ActiveScissor(new UiRect(minX, minY, maxX - minX, maxY - minY));
        if (scissor.Width == 0 || scissor.Height == 0) return;

        if (_opacity < 0.999f) tint.W *= _opacity;

        float u0 = uvBounds.X, u1 = uvBounds.Z;
        float v0 = flipV ? uvBounds.W : uvBounds.Y;
        float v1 = flipV ? uvBounds.Y : uvBounds.W;
        var parms = new Vector4(0f, 0f, MeitouUiShader.ModeSprite, 0f);

        EnsureCapacity(MeitouUiShader.VertexFloats * 6);
        int firstVertex = _floatCount / MeitouUiShader.VertexFloats;

        WriteVertex(p0.X, p0.Y, -hw, -hh, hw, hh, new(u0, v0, 0f, 0f), tint, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(p1.X, p1.Y, hw, -hh, hw, hh, new(u1, v0, 0f, 0f), tint, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(p2.X, p2.Y, hw, hh, hw, hh, new(u1, v1, 0f, 0f), tint, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(p0.X, p0.Y, -hw, -hh, hw, hh, new(u0, v0, 0f, 0f), tint, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(p2.X, p2.Y, hw, hh, hw, hh, new(u1, v1, 0f, 0f), tint, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(p3.X, p3.Y, -hw, hh, hw, hh, new(u0, v1, 0f, 0f), tint, Vector4.Zero, parms, Vector4.Zero);

        AppendRun(texture, scissor, firstVertex, 6);
    }

    /// <summary>
    /// Draws an analytical radial gradient (used for the HUD corner vignette and portrait backdrops).
    /// </summary>
    public void RadialGradient(UiRect r, Vector4 centerColor, Vector4 edgeColor, float radius = 0f, Vector2 centerOffset = default)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        EmitQuad(Atlas.Atlas, r, r, new Vector4(0f, 0f, centerOffset.X, centerOffset.Y), centerColor, edgeColor,
            new Vector4(radius, 0f, MeitouUiShader.ModeRadial, 0f), Vector4.Zero);
    }

    /// <summary>
    /// Draws an analytical SDF anti-aliased rounded-cap line segment between <paramref name="a"/> and <paramref name="b"/>.
    /// </summary>
    public void Line(Vector2 a, Vector2 b, float thickness, Vector4 colour)
    {
        if (_opacity <= 0.001f || thickness <= 0f || colour.W <= 0.001f) return;

        var d = b - a;
        float len = d.Length();
        if (len < 0.001f) return;

        var u = d / len;
        var n = new Vector2(-u.Y, u.X);
        float halfLen = len * 0.5f + thickness * 0.5f;
        float halfThick = thickness * 0.5f;
        float padLen = halfLen + 1f;
        float padThick = halfThick + 1f;

        var mid = (a + b) * 0.5f;
        var p0 = mid - u * padLen - n * padThick;
        var p1 = mid + u * padLen - n * padThick;
        var p2 = mid + u * padLen + n * padThick;
        var p3 = mid - u * padLen + n * padThick;

        float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
        float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
        float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
        float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
        var scissor = ActiveScissor(new UiRect(minX, minY, maxX - minX, maxY - minY));
        if (scissor.Width == 0 || scissor.Height == 0) return;

        if (_opacity < 0.999f) colour.W *= _opacity;

        EnsureCapacity(MeitouUiShader.VertexFloats * 6);
        int firstVertex = _floatCount / MeitouUiShader.VertexFloats;
        var parms = new Vector4(halfThick, 0f, MeitouUiShader.ModeSolid, 0f);

        WriteVertex(p0.X, p0.Y, -padLen, -padThick, halfLen, halfThick, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(p1.X, p1.Y, padLen, -padThick, halfLen, halfThick, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(p2.X, p2.Y, padLen, padThick, halfLen, halfThick, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(p0.X, p0.Y, -padLen, -padThick, halfLen, halfThick, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(p2.X, p2.Y, padLen, padThick, halfLen, halfThick, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(p3.X, p3.Y, -padLen, padThick, halfLen, halfThick, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);

        AppendRun(Atlas.Atlas, scissor, firstVertex, 6);
    }

    /// <summary>
    /// Draws a solid filled 2D triangle (used for gizmo arrowheads).
    /// </summary>
    public void Triangle(Vector2 a, Vector2 b, Vector2 c, Vector4 colour)
    {
        if (_opacity <= 0.001f || colour.W <= 0.001f) return;

        float minX = MathF.Min(a.X, MathF.Min(b.X, c.X));
        float minY = MathF.Min(a.Y, MathF.Min(b.Y, c.Y));
        float maxX = MathF.Max(a.X, MathF.Max(b.X, c.X));
        float maxY = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));
        var scissor = ActiveScissor(new UiRect(minX, minY, maxX - minX, maxY - minY));
        if (scissor.Width == 0 || scissor.Height == 0) return;

        if (_opacity < 0.999f) colour.W *= _opacity;

        EnsureCapacity(MeitouUiShader.VertexFloats * 3);
        int firstVertex = _floatCount / MeitouUiShader.VertexFloats;
        var parms = new Vector4(0f, 0f, MeitouUiShader.ModeSolid, 0f);

        WriteVertex(a.X, a.Y, 0f, 0f, 1000f, 1000f, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(b.X, b.Y, 0f, 0f, 1000f, 1000f, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(c.X, c.Y, 0f, 0f, 1000f, 1000f, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);

        AppendRun(Atlas.Atlas, scissor, firstVertex, 3);
    }

    /// <summary>
    /// Draws single-line text using <see cref="UiFont"/> at <paramref name="pixelSize"/> with optional <paramref name="letterSpacing"/>.
    /// </summary>
    public float DrawText(string text, float x, float y, float pixelSize, Vector4 colour, float letterSpacing = 0f, bool uppercase = false)
    {
        if (string.IsNullOrEmpty(text) || colour.W <= 0.001f) return 0f;
        var (font, scale) = ResolveFont(pixelSize);
        if (font is null) return 0f;

        if (uppercase) text = text.ToUpperInvariant();
        font.CheckFallbacks();
        font.Ensure(text);

        float startX = x;
        float baseline = y + font.Baseline * scale;
        float gy = font.Snapped ? MathF.Round(baseline) : baseline;
        int prev = -1;

        foreach (var rune in MyGuiText.Runes(text))
        {
            int cp = rune.Value;
            if (prev >= 0) x += font.Kern(prev, cp) * scale + letterSpacing;
            prev = cp;

            var (gx, phase) = font.Snapped && (font.Phases == 1 || MathF.Abs(scale - 1f) < 0.01f) ? font.Place(x) : (x, 0);
            var g = font.Lookup(cp, phase);
            if (g.PixelWidth > 0)
            {
                float side = font.Side;
                float x0 = gx + g.OffsetX * scale;
                float y0 = gy + g.OffsetY * scale;
                float w = g.Width * scale;
                float h = g.Height * scale;
                EmitGlyphQuad(font.Sampled, x0, y0, w, h,
                    g.X / side, g.Y / side, (g.X + g.PixelWidth) / side, (g.Y + g.PixelHeight) / side, colour);
            }

            x += g.Advance * scale;
        }

        return x - startX;
    }

    /// <summary>
    /// Draws centered display text using Kenshi's western stamp banner font (<c>MailartRubberstamp-Regular.ttf</c>, falling back to the standard
    /// UI font if absent) at <paramref name="pixelSize"/> with optional stamped drop shadow.
    /// </summary>
    public void DrawBannerText(string text, UiRect bounds, float pixelSize, Vector4 colour, float letterSpacing = 0f, bool shadow = true)
    {
        if (string.IsNullOrEmpty(text) || colour.W <= 0.001f) return;

        var (font, scale) = ResolveBannerFont(pixelSize);
        if (font is null) return;

        string shown = text.ToUpperInvariant();
        font.CheckFallbacks();
        font.Ensure(shown);

        float width = 0f;
        int prev = -1;
        foreach (var rune in MyGuiText.Runes(shown))
        {
            int cp = rune.Value;
            if (prev >= 0) width += font.Kern(prev, cp) * scale + letterSpacing;
            prev = cp;
            width += font.Lookup(cp, 0).Advance * scale;
        }

        // Fit inside bounds horizontally if localized text is wider than the banner plate.
        float maxW = MathF.Max(10f, bounds.Width - 16f);
        if (width > maxW && width > 0.01f)
        {
            float shrink = maxW / width;
            scale *= shrink;
            letterSpacing *= shrink;
            width = maxW;
        }

        float startX = bounds.X + (bounds.Width - width) * 0.5f;
        float glyphH = font.LineHeight * scale;
        float baseline = bounds.Y + (bounds.Height - glyphH) * 0.5f + font.Baseline * scale;

        if (shadow)
            DrawBannerRun(font, shown, startX + 2f, baseline + 2.5f, scale, letterSpacing, new Vector4(0f, 0f, 0f, colour.W * 0.65f));
        DrawBannerRun(font, shown, startX, baseline, scale, letterSpacing, colour);
    }

    /// <summary>
    /// Measures single-line text width at <paramref name="pixelSize"/> with optional <paramref name="letterSpacing"/>.
    /// </summary>
    public float MeasureText(string text, float pixelSize, float letterSpacing = 0f, bool uppercase = false)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        var (font, scale) = ResolveFont(pixelSize);
        if (font is null) return text.Length * pixelSize * _fontScale * 0.55f;

        if (uppercase) text = text.ToUpperInvariant();
        font.CheckFallbacks();
        float w = 0f;
        int prev = -1;
        foreach (var rune in MyGuiText.Runes(text))
        {
            int cp = rune.Value;
            if (prev >= 0) w += font.Kern(prev, cp) * scale + letterSpacing;
            prev = cp;
            w += font.Lookup(cp, 0).Advance * scale;
        }

        return w;
    }

    /// <summary>
    /// Returns the character index (<c>0..text.Length</c>) closest to horizontal offset <paramref name="localX"/> pixels from the start of
    /// <paramref name="text"/> rendered at <paramref name="pixelSize"/> (for caret placement and mouse drag text selection).
    /// </summary>
    public int HitCharIndex(string text, float pixelSize, float localX)
    {
        if (string.IsNullOrEmpty(text) || localX <= 0f) return 0;

        float prevW = 0f;
        for (int i = 1; i <= text.Length; i++)
        {
            float w = MeasureText(text[..i], pixelSize);
            if (localX < (prevW + w) * 0.5f) return i - 1;
            prevW = w;
        }

        return text.Length;
    }

    /// <summary>
    /// Returns the line height for <paramref name="pixelSize"/>.
    /// </summary>
    public float LineHeight(float pixelSize)
    {
        var (font, scale) = ResolveFont(pixelSize);
        if (font is null) return pixelSize * _fontScale * 1.25f;
        return font.LineHeight * scale;
    }

    /// <summary>
    /// Fits <paramref name="text"/> into <paramref name="maxWidth"/> pixels, appending <c>...</c> if truncated.
    /// </summary>
    public string FitText(string text, float maxWidth, float pixelSize, float letterSpacing = 0f, bool uppercase = false)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0f) return "";
        if (uppercase) text = text.ToUpperInvariant();
        if (MeasureText(text, pixelSize, letterSpacing) <= maxWidth) return text;

        const string ellipsis = "...";
        float ellW = MeasureText(ellipsis, pixelSize, letterSpacing);
        if (ellW >= maxWidth) return ellipsis;

        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (MeasureText(text[..mid], pixelSize, letterSpacing) + ellW <= maxWidth) lo = mid;
            else hi = mid - 1;
        }

        return lo > 0 ? text[..lo] + ellipsis : ellipsis;
    }

    /// <summary>
    /// Wraps <paramref name="text"/> into lines fitting within <paramref name="maxWidth"/> pixels at <paramref name="pixelSize"/>, preserving
    /// explicit newlines.
    /// </summary>
    public IReadOnlyList<string> WrapText(string text, float maxWidth, float pixelSize)
    {
        if (string.IsNullOrEmpty(text)) return [];
        if (maxWidth <= 0f) return text.Split('\n');
        return Overlays.DebugOverlay.WrapLines(text, maxWidth, s => MeasureText(s, pixelSize), (s, w) => FitText(s, w, pixelSize));
    }

    /// <summary>
    /// Draws word-wrapped <paramref name="text"/> starting at (<paramref name="x"/>, <paramref name="y"/>) within <paramref name="maxWidth"/>;
    /// returns the total vertical height consumed.
    /// </summary>
    public float DrawWrappedText(string text, float x, float y, float maxWidth, float pixelSize, Vector4 colour, float lineGap = 1f)
    {
        var lines = WrapText(text, maxWidth, pixelSize);
        if (lines.Count == 0) return 0f;

        float step = LineHeight(pixelSize) + lineGap;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Length > 0) DrawText(lines[i], x, y + i * step, pixelSize, colour);
        }

        return lines.Count * step;
    }

    #endregion

    #region Private Helpers

    /// <summary>
    /// Replays a cached <see cref="DockSlice"/> directly into the frame vertex buffer.
    /// </summary>
    void ReplaySlice(DockSlice slice)
    {
        EnsureCapacity(slice.FloatCount);
        int baseVertex = _floatCount / MeitouUiShader.VertexFloats;
        Array.Copy(slice.Vertices, 0, _vertices, _floatCount, slice.FloatCount);
        _floatCount += slice.FloatCount;

        for (int i = 0; i < slice.Runs.Count; i++)
        {
            var r = slice.Runs[i];
            AppendRun(r.Texture, r.Scissor, baseVertex + r.FirstVertex, r.VertexCount);
        }

        for (int i = 0; i < slice.OpaqueRects.Count; i++) _opaqueRects.Add(slice.OpaqueRects[i]);
    }

    /// <summary>
    /// Quantizes requested pixel size into a crisp integer font key.
    /// </summary>
    static int FontKey(float pixelSize) => Math.Clamp((int)MathF.Round(pixelSize), 9, 48);

    /// <summary>
    /// Gets or creates the cached <see cref="UiFont"/> for <paramref name="pixelSize"/> and its draw scale: <c>1</c> when the font is
    /// rasterised at the requested integer size (keeping 1:1 texel-to-pixel snapping and subpixel phases crisp), scaling only outside the
    /// clamped range or on cache fallback.
    /// </summary>
    (UiFont? Font, float Scale) ResolveFont(float pixelSize)
    {
        if (_fontPath is null) return (null, 1f);
        float scaledPx = pixelSize * _fontScale;
        int key = FontKey(scaledPx);
        float exactScale = scaledPx is >= 9f and <= 48f ? 1f : scaledPx / Math.Max(key, 1);
        if (_fonts.TryGetValue(key, out var existing)) return (existing, exactScale);

        if (_fonts.Count >= MaxFonts)
        {
            UiFont? nearest = null;
            int bestKey = key;
            int bestDiff = int.MaxValue;
            foreach (var (k, v) in _fonts)
            {
                int diff = Math.Abs(k - key);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestKey = k;
                    nearest = v;
                }
            }

            if (nearest is not null) return (nearest, scaledPx / Math.Max(bestKey, 1));
        }

        var font = new UiFont(_gpu, new UiFontOptions(_fontPath, key * 64L, 72, Faithful: false, Snapped: true, Resource: null));
        _fonts[key] = font;
        return (font, exactScale);
    }

    /// <summary>
    /// Gets or creates a cached display banner <see cref="UiFont"/> (<c>MailartRubberstamp-Regular.ttf</c>), falling back to the primary font.
    /// </summary>
    (UiFont? Font, float Scale) ResolveBannerFont(float pixelSize)
    {
        if (_bannerFontPath is null) return ResolveFont(pixelSize);

        float scaledPx = pixelSize * _fontScale;
        int key = Math.Clamp((int)MathF.Round(scaledPx), 20, 110);
        float scale = scaledPx / Math.Max(key, 1);
        if (_bannerFonts.TryGetValue(key, out var existing)) return (existing, scale);

        if (_bannerFonts.Count >= 6)
        {
            UiFont? nearest = null;
            int bestKey = key, bestDiff = int.MaxValue;
            foreach (var (k, v) in _bannerFonts)
            {
                int diff = Math.Abs(k - key);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestKey = k;
                    nearest = v;
                }
            }

            if (nearest is not null) return (nearest, scaledPx / Math.Max(bestKey, 1));
        }

        var font = new UiFont(_gpu, new UiFontOptions(_bannerFontPath, key * 64L, 72, Faithful: false, Snapped: false, Resource: null));
        _bannerFonts[key] = font;
        return (font, scale);
    }

    /// <summary>
    /// Emits glyphs for a single <see cref="DrawBannerText"/> pass at (<paramref name="x"/>, <paramref name="baseline"/>).
    /// </summary>
    void DrawBannerRun(UiFont font, string text, float x, float baseline, float scale, float letterSpacing, Vector4 colour)
    {
        int prev = -1;
        foreach (var rune in MyGuiText.Runes(text))
        {
            int cp = rune.Value;
            if (prev >= 0) x += font.Kern(prev, cp) * scale + letterSpacing;
            prev = cp;

            var g = font.Lookup(cp, 0);
            if (g.PixelWidth > 0)
            {
                float side = font.Side;
                EmitGlyphQuad(font.Sampled, x + g.OffsetX * scale, baseline + g.OffsetY * scale,
                    g.Width * scale, g.Height * scale,
                    g.X / side, g.Y / side, (g.X + g.PixelWidth) / side, (g.Y + g.PixelHeight) / side, colour);
            }

            x += g.Advance * scale;
        }
    }

    /// <summary>
    /// Computes the active scissor for a quad, relaxing to full viewport when the quad lies completely inside the clip.
    /// </summary>
    PixelRect ActiveScissor(UiRect quad)
    {
        if (_clips.Count == 0) return _fullScissor;
        var clip = _clips.Peek();
        float qx = quad.X + _offset.X;
        float qy = quad.Y + _offset.Y;
        if (qx >= clip.X && qy >= clip.Y
            && qx + quad.Width <= clip.X + clip.Width
            && qy + quad.Height <= clip.Y + clip.Height)
        {
            return _fullScissor;
        }

        int left = Math.Clamp((int)MathF.Floor(clip.X), 0, _width);
        int right = Math.Clamp((int)MathF.Ceiling(clip.X + clip.Width), left, _width);
        int top = Math.Clamp((int)MathF.Floor(clip.Y), 0, _height);
        int bottom = Math.Clamp((int)MathF.Ceiling(clip.Y + clip.Height), top, _height);
        int scissorTop = _gpu.RenderTargetsBottomUp ? _height - bottom : top;
        return new PixelRect(left, scissorTop, (uint)Math.Max(0, right - left), (uint)Math.Max(0, bottom - top));
    }

    /// <summary>
    /// Records an opaque rectangle clipped to the active scissor.
    /// </summary>
    void RecordOpaque(UiRect r)
    {
        if (_opacity < 0.98f) return;
        var shifted = _offset == Vector2.Zero ? r : new UiRect(r.X + _offset.X, r.Y + _offset.Y, r.Width, r.Height);
        var clipped = _clips.Count > 0 ? shifted.Intersect(_clips.Peek()) : shifted.Intersect(new(0, 0, _width, _height));
        if (clipped.Width > 0 && clipped.Height > 0) _opaqueRects.Add(clipped);
    }

    /// <summary>
    /// Emits a general SDF quad (6 vertices) into the pooled vertex buffer and coalesces its run.
    /// </summary>
    void EmitQuad(SampledTexture texture, UiRect quad, UiRect sdfBox, Vector4 uv, Vector4 color, Vector4 color2, Vector4 parms, Vector4 rectUv)
    {
        if (_opacity <= 0.001f) return;
        var scissor = ActiveScissor(quad);
        if (scissor.Width == 0 || scissor.Height == 0) return;

        if (_opacity < 0.999f)
        {
            if (parms.Z == MeitouUiShader.ModeRustPlate)
            {
                uv.X *= _opacity;
            }
            else if (parms.Z is MeitouUiShader.ModeWell or MeitouUiShader.ModeNineSlice)
            {
                color.W *= _opacity;
            }
            else
            {
                color.W *= _opacity;
                color2.W *= _opacity;
            }
        }

        EnsureCapacity(MeitouUiShader.VertexFloats * 6);
        int firstVertex = _floatCount / MeitouUiShader.VertexFloats;

        float cx = sdfBox.X + sdfBox.Width * 0.5f;
        float cy = sdfBox.Y + sdfBox.Height * 0.5f;
        float hw = sdfBox.Width * 0.5f;
        float hh = sdfBox.Height * 0.5f;

        float x0 = quad.X, y0 = quad.Y, x1 = quad.X + quad.Width, y1 = quad.Y + quad.Height;
        WriteVertex(x0, y0, x0 - cx, y0 - cy, hw, hh, uv, color, color2, parms, rectUv);
        WriteVertex(x1, y0, x1 - cx, y0 - cy, hw, hh, uv, color, color2, parms, rectUv);
        WriteVertex(x1, y1, x1 - cx, y1 - cy, hw, hh, uv, color, color2, parms, rectUv);
        WriteVertex(x0, y0, x0 - cx, y0 - cy, hw, hh, uv, color, color2, parms, rectUv);
        WriteVertex(x1, y1, x1 - cx, y1 - cy, hw, hh, uv, color, color2, parms, rectUv);
        WriteVertex(x0, y1, x0 - cx, y1 - cy, hw, hh, uv, color, color2, parms, rectUv);

        AppendRun(texture, scissor, firstVertex, 6);
    }

    /// <summary>
    /// Emits a textured sprite quad with per-corner UV interpolation and SDF rounded clipping.
    /// </summary>
    void EmitSpriteQuad(SampledTexture texture, UiRect r, float u0, float v0, float u1, float v1, Vector4 tint,
        float radius, Vector4? border, float borderWidth, float bottomFade = 0f, float sideFade = 0f, float topFade = 0f)
    {
        if (_opacity <= 0.001f) return;
        var scissor = ActiveScissor(r);
        if (scissor.Width == 0 || scissor.Height == 0) return;

        var bCol = border ?? Vector4.Zero;
        if (_opacity < 0.999f)
        {
            tint.W *= _opacity;
            bCol.W *= _opacity;
        }

        EnsureCapacity(MeitouUiShader.VertexFloats * 6);
        int firstVertex = _floatCount / MeitouUiShader.VertexFloats;

        float hw = r.Width * 0.5f, hh = r.Height * 0.5f;
        float x0 = r.X, y0 = r.Y, x1 = r.X + r.Width, y1 = r.Y + r.Height;
        var parms = new Vector4(radius, border is not null ? borderWidth : 0f, MeitouUiShader.ModeSprite, bottomFade);

        WriteVertex(x0, y0, -hw, -hh, hw, hh, new(u0, v0, sideFade, topFade), tint, bCol, parms, Vector4.Zero);
        WriteVertex(x1, y0, hw, -hh, hw, hh, new(u1, v0, sideFade, topFade), tint, bCol, parms, Vector4.Zero);
        WriteVertex(x1, y1, hw, hh, hw, hh, new(u1, v1, sideFade, topFade), tint, bCol, parms, Vector4.Zero);
        WriteVertex(x0, y0, -hw, -hh, hw, hh, new(u0, v0, sideFade, topFade), tint, bCol, parms, Vector4.Zero);
        WriteVertex(x1, y1, hw, hh, hw, hh, new(u1, v1, sideFade, topFade), tint, bCol, parms, Vector4.Zero);
        WriteVertex(x0, y1, -hw, hh, hw, hh, new(u0, v1, sideFade, topFade), tint, bCol, parms, Vector4.Zero);

        AppendRun(texture, scissor, firstVertex, 6);
    }

    /// <summary>
    /// Emits an R8 glyph quad.
    /// </summary>
    void EmitGlyphQuad(SampledTexture texture, float x, float y, float w, float h, float u0, float v0, float u1, float v1, Vector4 colour)
    {
        if (_opacity <= 0.001f) return;
        var scissor = ActiveScissor(new UiRect(x, y, w, h));
        if (scissor.Width == 0 || scissor.Height == 0) return;

        if (_opacity < 0.999f) colour.W *= _opacity;

        EnsureCapacity(MeitouUiShader.VertexFloats * 6);
        int firstVertex = _floatCount / MeitouUiShader.VertexFloats;

        float x1 = x + w, y1 = y + h;
        var parms = new Vector4(0f, 0f, MeitouUiShader.ModeGlyph, 0f);

        WriteVertex(x, y, 0f, 0f, 0f, 0f, new(u0, v0, 0f, 0f), colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(x1, y, 0f, 0f, 0f, 0f, new(u1, v0, 0f, 0f), colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(x1, y1, 0f, 0f, 0f, 0f, new(u1, v1, 0f, 0f), colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(x, y, 0f, 0f, 0f, 0f, new(u0, v0, 0f, 0f), colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(x1, y1, 0f, 0f, 0f, 0f, new(u1, v1, 0f, 0f), colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(x, y1, 0f, 0f, 0f, 0f, new(u0, v1, 0f, 0f), colour, Vector4.Zero, parms, Vector4.Zero);

        AppendRun(texture, scissor, firstVertex, 6);
    }

    /// <summary>
    /// Writes one 26-float vertex into <see cref="_vertices"/>.
    /// </summary>
    void WriteVertex(float px, float py, float lx, float ly, float hw, float hh,
        Vector4 uv, Vector4 color, Vector4 color2, Vector4 parms, Vector4 rectUv)
    {
        int i = _floatCount;
        var v = _vertices;
        v[i] = px + _offset.X; v[i + 1] = py + _offset.Y;
        v[i + 2] = lx; v[i + 3] = ly;
        v[i + 4] = hw; v[i + 5] = hh;
        v[i + 6] = uv.X; v[i + 7] = uv.Y; v[i + 8] = uv.Z; v[i + 9] = uv.W;
        v[i + 10] = color.X; v[i + 11] = color.Y; v[i + 12] = color.Z; v[i + 13] = color.W;
        v[i + 14] = color2.X; v[i + 15] = color2.Y; v[i + 16] = color2.Z; v[i + 17] = color2.W;
        v[i + 18] = parms.X; v[i + 19] = parms.Y; v[i + 20] = parms.Z; v[i + 21] = parms.W;
        v[i + 22] = rectUv.X; v[i + 23] = rectUv.Y; v[i + 24] = rectUv.Z; v[i + 25] = rectUv.W;
        _floatCount = i + MeitouUiShader.VertexFloats;
    }

    /// <summary>
    /// Coalesces a draw run with the previous run when texture, scissor, and contiguous vertex range match.
    /// </summary>
    void AppendRun(SampledTexture texture, PixelRect scissor, int firstVertex, int vertexCount)
    {
        if (_runs.Count > 0)
        {
            var prev = _runs[^1];
            if (prev.Texture.Equals(texture) && prev.Scissor == scissor && prev.FirstVertex + prev.VertexCount == firstVertex)
            {
                _runs[^1] = prev with { VertexCount = prev.VertexCount + vertexCount };
                return;
            }
        }

        _runs.Add(new DrawRun(texture, scissor, firstVertex, vertexCount));
    }

    /// <summary>
    /// Ensures <see cref="_vertices"/> has room for <paramref name="additionalFloats"/>.
    /// </summary>
    void EnsureCapacity(int additionalFloats)
    {
        int needed = _floatCount + additionalFloats;
        if (needed <= _vertices.Length) return;
        int next = _vertices.Length;
        while (next < needed) next *= 2;
        Array.Resize(ref _vertices, next);
    }

    #endregion

    /// <summary>
    /// Uploads an <see cref="RgbaImage"/> as a clamped linear <see cref="GpuTexture"/> and <see cref="SampledTexture"/> owned by the caller.
    /// </summary>
    public (GpuTexture Texture, SampledTexture Sampled) CreateRgbaTexture(RgbaImage image, string name)
    {
        using var upload = _gpu.Uploads.Begin();
        var texture = upload.Create(new TextureDesc(InternalFormat.Rgba8, image.Width, image.Height, Name: name));
        upload.Write(texture, 0, 0, new PixelRect(0, 0, (uint)image.Width, (uint)image.Height), image.Pixels);
        var sampled = new SampledTexture(_gpu.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear)), texture.View());
        return (texture, sampled);
    }

    /// <summary>
    /// Releases shader, atlas, and font GPU resources.
    /// </summary>
    public void Dispose()
    {
        foreach (var font in _fonts.Values) font.Dispose();
        _fonts.Clear();
        foreach (var font in _bannerFonts.Values) font.Dispose();
        _bannerFonts.Clear();
        Atlas.Dispose();
        _shader.Dispose();
    }
}
