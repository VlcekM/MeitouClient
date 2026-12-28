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
    /// A coalesced draw run sharing one bound texture, one scissor rectangle, and one pipeline (SDF shapes vs lightweight R8 glyphs).
    /// </summary>
    readonly record struct DrawRun(SampledTexture Texture, PixelRect Scissor, int FirstVertex, int VertexCount, bool IsGlyph);

    /// <summary>
    /// Pooled deferred bucket accumulating 32-byte glyph quads sharing one font texture and scissor so glyphs coalesce across sibling shapes.
    /// </summary>
    sealed class DeferredGlyphBucket
    {
        /// <summary>
        /// Bound font atlas texture.
        /// </summary>
        public SampledTexture Texture;

        /// <summary>
        /// Active scissor rectangle.
        /// </summary>
        public PixelRect Scissor;

        /// <summary>
        /// Pooled 8-float-per-vertex glyph vertex buffer.
        /// </summary>
        public float[] Vertices = new float[MeitouUiShader.GlyphVertexFloats * 6 * 64];

        /// <summary>
        /// Valid float count in <see cref="Vertices"/>.
        /// </summary>
        public int FloatCount;

        /// <summary>
        /// Screen-space bounding box of the bucket's glyphs.
        /// </summary>
        public UiRect Bounds;
    }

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
        /// Cached SDF shape vertex floats.
        /// </summary>
        public float[] Vertices = [];

        /// <summary>
        /// Valid float count in <see cref="Vertices"/>.
        /// </summary>
        public int FloatCount;

        /// <summary>
        /// Cached lightweight glyph vertex floats.
        /// </summary>
        public float[] GlyphVertices = [];

        /// <summary>
        /// Valid float count in <see cref="GlyphVertices"/>.
        /// </summary>
        public int GlyphFloatCount;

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
    /// Resolved path to the active language's display banner font (<see cref="BannerFontFile"/>); null if unavailable.
    /// </summary>
    readonly string? _bannerFontPath;

    /// <summary>
    /// Resolved path to a monospace system font (<see cref="Overlays.DebugOverlay.SystemMonoFont"/>, a <c>.ttf</c>) for <see cref="DrawMonoText"/>;
    /// null when none is installed (the primary font draws it then).
    /// </summary>
    readonly string? _monoFontPath;

    /// <summary>
    /// Cached <see cref="UiFont"/> instances by integer pixel height.
    /// </summary>
    readonly Dictionary<int, UiFont> _fonts = [];

    /// <summary>
    /// Cached display banner <see cref="UiFont"/> instances (the language's banner font) by integer pixel height.
    /// </summary>
    readonly Dictionary<int, UiFont> _bannerFonts = [];

    /// <summary>
    /// Cached monospace <see cref="UiFont"/> instances (<see cref="_monoFontPath"/>) by integer pixel height.
    /// </summary>
    readonly Dictionary<int, UiFont> _monoFonts = [];

    /// <summary>
    /// Pooled frame SDF shape vertex buffer (grows on demand, never reallocated on steady-state frames).
    /// </summary>
    float[] _vertices = new float[MeitouUiShader.VertexFloats * 6 * 256];

    /// <summary>
    /// Number of floats currently written into <see cref="_vertices"/>.
    /// </summary>
    int _floatCount;

    /// <summary>
    /// Pooled frame lightweight glyph vertex buffer (8 floats = 32 bytes per vertex).
    /// </summary>
    float[] _glyphVertices = new float[MeitouUiShader.GlyphVertexFloats * 6 * 512];

    /// <summary>
    /// Number of floats currently written into <see cref="_glyphVertices"/>.
    /// </summary>
    int _glyphFloatCount;

    /// <summary>
    /// Pooled deferred glyph buckets accumulating non-overlapped glyphs by <c>(Texture, Scissor)</c>.
    /// </summary>
    readonly List<DeferredGlyphBucket> _deferredGlyphs = new(8);

    /// <summary>
    /// Number of active buckets currently populated in <see cref="_deferredGlyphs"/>.
    /// </summary>
    int _deferredGlyphCount;

    /// <summary>
    /// Screen-space bounding box of all glyphs currently queued in <see cref="_deferredGlyphs"/>.
    /// </summary>
    UiRect _deferredGlyphBounds;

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
    int _recordStartFloat, _recordStartGlyphFloat, _recordStartRun, _recordStartOpaque;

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
        _bannerFontPath = BannerFontFile(resources, resolve);
        _monoFontPath = Overlays.DebugOverlay.SystemMonoFont(".ttf");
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
        _glyphFloatCount = 0;
        _deferredGlyphCount = 0;
        _deferredGlyphBounds = default;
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

        FlushDeferredGlyphs();
        if (!_dockSlices.TryGetValue(dockId, out var slice))
            _dockSlices[dockId] = slice = new DockSlice();

        int fontGen = UiFont.Changes;
        if (slice.StateHash == stateHash
            && slice.Width == _width
            && slice.Height == _height
            && slice.FontGeneration == fontGen
            && (slice.FloatCount > 0 || slice.GlyphFloatCount > 0))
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
        _recordStartGlyphFloat = _glyphFloatCount;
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
        FlushDeferredGlyphs();
        _recordingDock = null;

        // If a font atlas resized mid-dock, skip caching this frame so next frame records cleanly against the new atlas.
        if (UiFont.Changes != slice.FontGeneration)
        {
            slice.FloatCount = 0;
            slice.GlyphFloatCount = 0;
            return;
        }

        int count = _floatCount - _recordStartFloat;
        slice.FloatCount = count;
        if (count > 0)
        {
            if (slice.Vertices.Length < count) slice.Vertices = new float[count];
            Array.Copy(_vertices, _recordStartFloat, slice.Vertices, 0, count);
        }

        int glyphCount = _glyphFloatCount - _recordStartGlyphFloat;
        slice.GlyphFloatCount = glyphCount;
        if (glyphCount > 0)
        {
            if (slice.GlyphVertices.Length < glyphCount) slice.GlyphVertices = new float[glyphCount];
            Array.Copy(_glyphVertices, _recordStartGlyphFloat, slice.GlyphVertices, 0, glyphCount);
        }

        slice.Runs.Clear();
        int baseShapeVertex = _recordStartFloat / MeitouUiShader.VertexFloats;
        int baseGlyphVertex = _recordStartGlyphFloat / MeitouUiShader.GlyphVertexFloats;
        for (int i = _recordStartRun; i < _runs.Count; i++)
        {
            var r = _runs[i];
            int baseVertex = r.IsGlyph ? baseGlyphVertex : baseShapeVertex;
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
        foreach (var slice in _dockSlices.Values)
        {
            slice.FloatCount = 0;
            slice.GlyphFloatCount = 0;
        }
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
    /// The current scissor clip (all pushed clips intersected) in the space widgets are laid out in, the current offset taken back off as hit
    /// rects never carry it; null when none is pushed. The kit's hit test keeps widgets drawn under it from taking the pointer outside it
    /// (<see cref="Meitou.Game.Ui.Kit.KitInput.PointerIn"/>).
    /// </summary>
    public UiRect? CurrentClip => _clips.Count == 0 ? null : ClipWithoutOffset(_clips.Peek());

    /// <summary>
    /// <paramref name="clip"/> moved back by the current offset.
    /// </summary>
    UiRect ClipWithoutOffset(UiRect clip) =>
        _offset == Vector2.Zero ? clip : new UiRect(clip.X - _offset.X, clip.Y - _offset.Y, clip.Width, clip.Height);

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
        FlushDeferredGlyphs();
        if ((_floatCount == 0 && _glyphFloatCount == 0) || _runs.Count == 0 || target is null)
        {
            _floatCount = 0;
            _glyphFloatCount = 0;
            _deferredGlyphCount = 0;
            _deferredGlyphBounds = default;
            _runs.Clear();
            return;
        }

        var t = PassTargets.Of(target, null).At(new PixelViewport(0, 0, _width, _height, 0, 1)) with { Scissor = _fullScissor };
        var cmd = _gpu.BeginNative("meitou ui");
        cmd.BeginRendering(t.Rendering);

        var state = DrawState.For(t.Formats, _gpu.DepthClamp,
            blend: new BlendState(true, BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha,
                AlphaSrc: BlendingFactor.One, AlphaDst: BlendingFactor.OneMinusSrcAlpha));
        state.Record(cmd, t);

        GpuPipeline? shapePipeline = null;
        Span<GpuBufferBinding> shapeBuffers = stackalloc GpuBufferBinding[8];
        if (_floatCount > 0)
        {
            _shader.Program.Set(_shader.ScreenUniform, (float)_width, _height);
            int byteCount = _floatCount * 4;
            var upload = _gpu.Frame.AllocateConstants((ulong)byteCount, 16);
            MemoryMarshal.AsBytes(_vertices.AsSpan(0, _floatCount)).CopyTo(new Span<byte>(upload.Pointer, byteCount));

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
            shapePipeline = _gpu.Pipelines.Get(state.Pipeline(_shader.Program.Program, _shader.Program.VertexLayout(attributes),
                PrimitiveType.Triangles, t.Formats, "meitou ui"));
            for (int k = 0; k < 8; k++) shapeBuffers[k] = attributes[k]!.Value.Buffer;
        }

        GpuPipeline? glyphPipeline = null;
        Span<GpuBufferBinding> glyphBuffers = stackalloc GpuBufferBinding[3];
        if (_glyphFloatCount > 0)
        {
            _shader.GlyphProgram.Set(_shader.GlyphScreenUniform, (float)_width, _height);
            int byteCount = _glyphFloatCount * 4;
            var upload = _gpu.Frame.AllocateConstants((ulong)byteCount, 16);
            MemoryMarshal.AsBytes(_glyphVertices.AsSpan(0, _glyphFloatCount)).CopyTo(new Span<byte>(upload.Pointer, byteCount));

            const int stride = MeitouUiShader.GlyphVertexBytes;
            Span<LegacyProgram.Attribute?> attributes =
            [
                new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 0), InternalFormat.Rg32F, stride, false),
                new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 8), InternalFormat.Rg32F, stride, false),
                new LegacyProgram.Attribute(new GpuBufferBinding(upload.Handle, upload.Offset + 16), InternalFormat.Rgba32F, stride, false),
            ];
            glyphPipeline = _gpu.Pipelines.Get(state.Pipeline(_shader.GlyphProgram.Program, _shader.GlyphProgram.VertexLayout(attributes),
                PrimitiveType.Triangles, t.Formats, "meitou ui glyph"));
            for (int k = 0; k < 3; k++) glyphBuffers[k] = attributes[k]!.Value.Buffer;
        }

        PixelRect lastScissor = _fullScissor;
        int lastMode = -1;
        SampledTexture lastTexture = default;
        bool hasTexture = false;

        for (int i = 0; i < _runs.Count; i++)
        {
            var run = _runs[i];
            int mode = run.IsGlyph ? 1 : 0;
            bool switchedPipeline = mode != lastMode;
            if (switchedPipeline)
            {
                if (run.IsGlyph)
                {
                    cmd.BindPipeline(glyphPipeline!.Value);
                    cmd.BindVertexBuffers(0, glyphBuffers);
                }
                else
                {
                    cmd.BindPipeline(shapePipeline!.Value);
                    cmd.BindVertexBuffers(0, shapeBuffers);
                }

                lastMode = mode;
                hasTexture = false;
            }

            if (run.Scissor != lastScissor)
            {
                cmd.SetScissor(run.Scissor);
                lastScissor = run.Scissor;
            }

            if (switchedPipeline || !hasTexture || !run.Texture.Equals(lastTexture))
            {
                if (run.IsGlyph)
                {
                    _shader.GlyphProgram.Bind(_shader.GlyphAtlasSampler, run.Texture);
                    _shader.GlyphProgram.Flush(cmd);
                }
                else
                {
                    _shader.Program.Bind(_shader.AtlasSampler, run.Texture);
                    _shader.Program.Flush(cmd);
                }

                lastTexture = run.Texture;
                hasTexture = true;
            }

            cmd.Draw((uint)run.VertexCount, 1, (uint)run.FirstVertex, 0);
        }

        cmd.EndRendering();
        _gpu.EndNative(cmd);

        _floatCount = 0;
        _glyphFloatCount = 0;
        _deferredGlyphCount = 0;
        _deferredGlyphBounds = default;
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
    /// Draws a radio ring and its selected dot from the same pixel-aligned square.
    /// </summary>
    public void RadioIndicator(UiRect r, Vector4 colour, bool selected)
    {
        float diameter = MathF.Max(1f, MathF.Round(MathF.Min(r.Width, r.Height)));
        float x = MathF.Round(r.X + (r.Width - diameter) * 0.5f + _offset.X) - _offset.X;
        float y = MathF.Round(r.Y + (r.Height - diameter) * 0.5f + _offset.Y) - _offset.Y;
        Rect(new UiRect(x, y, diameter, diameter), Vector4.Zero, diameter * 0.5f, colour);
        if (!selected || diameter < 3f) return;

        float inset = Math.Clamp(MathF.Round(diameter * (3f / 14f)), 1f, (diameter - 1f) * 0.5f);
        float dot = diameter - 2f * inset;
        Rect(new UiRect(x + inset, y + inset, dot, dot), colour, dot * 0.5f);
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
    /// Draws a custom GPU texture (live portrait atlas, rib-cage overlay, mod icon) with optional vertical flip (<paramref name="flipV"/>) and
    /// desaturation (<paramref name="grayscale"/> in <c>0..1</c>).
    /// </summary>
    public void Texture(SampledTexture texture, UiRect r, Vector4 uvBounds, Vector4 tint, float radius = 0f,
        bool flipV = false, Vector4? border = null, float borderWidth = 0f, float bottomFade = 0f, float sideFade = 0f, float topFade = 0f,
        float grayscale = 0f)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        float v0 = flipV ? uvBounds.W : uvBounds.Y;
        float v1 = flipV ? uvBounds.Y : uvBounds.W;
        EmitSpriteQuad(texture, r, uvBounds.X, v0, uvBounds.Z, v1, tint, radius, border, borderWidth, bottomFade, sideFade, topFade, grayscale);
    }

    /// <summary>
    /// Draws a custom GPU texture rotated clockwise by <paramref name="angleRadians"/> around the centre of <paramref name="r"/> (used for
    /// rotated inventory item icons and the map camera arrow), with optional desaturation (<paramref name="grayscale"/> in <c>0..1</c>).
    /// </summary>
    public void RotatedTexture(SampledTexture texture, UiRect r, Vector4 uvBounds, float angleRadians, Vector4 tint, bool flipV = false,
        float grayscale = 0f)
    {
        if (_opacity <= 0.001f || r.Width <= 0f || r.Height <= 0f || tint.W <= 0.001f) return;

        if (MathF.Abs(angleRadians) < 1e-5f)
        {
            Texture(texture, r, uvBounds, tint, flipV: flipV, grayscale: grayscale);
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
        var box = new UiRect(minX, minY, maxX - minX, maxY - minY);
        var scissor = ActiveScissor(box);
        if (scissor.Width == 0 || scissor.Height == 0) return;
        FlushDeferredGlyphsIfOverlaps(box);

        if (_opacity < 0.999f) tint.W *= _opacity;

        float u0 = uvBounds.X, u1 = uvBounds.Z;
        float v0 = flipV ? uvBounds.W : uvBounds.Y;
        float v1 = flipV ? uvBounds.Y : uvBounds.W;
        var parms = new Vector4(0f, 0f, MeitouUiShader.ModeSprite, 0f);
        var rectUv = new Vector4(grayscale, 0f, 0f, 0f);

        EnsureCapacity(MeitouUiShader.VertexFloats * 6);
        int firstVertex = _floatCount / MeitouUiShader.VertexFloats;

        WriteVertex(p0.X, p0.Y, -hw, -hh, hw, hh, new(u0, v0, 0f, 0f), tint, Vector4.Zero, parms, rectUv);
        WriteVertex(p1.X, p1.Y, hw, -hh, hw, hh, new(u1, v0, 0f, 0f), tint, Vector4.Zero, parms, rectUv);
        WriteVertex(p2.X, p2.Y, hw, hh, hw, hh, new(u1, v1, 0f, 0f), tint, Vector4.Zero, parms, rectUv);
        WriteVertex(p0.X, p0.Y, -hw, -hh, hw, hh, new(u0, v0, 0f, 0f), tint, Vector4.Zero, parms, rectUv);
        WriteVertex(p2.X, p2.Y, hw, hh, hw, hh, new(u1, v1, 0f, 0f), tint, Vector4.Zero, parms, rectUv);
        WriteVertex(p3.X, p3.Y, -hw, hh, hw, hh, new(u0, v1, 0f, 0f), tint, Vector4.Zero, parms, rectUv);

        AppendRun(texture, scissor, firstVertex, 6, isGlyph: false);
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
    /// Draws a GPU-rendered 2D HSV Saturation-Value colour plane for <paramref name="hue"/> (<c>0..1</c>) with optional rounded corners and rim.
    /// </summary>
    public void HsvPlane(UiRect r, float hue, float radius = 0f, Vector4? border = null, float borderWidth = 0f)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        EmitQuad(Atlas.Atlas, r, r, Vector4.Zero, new Vector4(hue, 0f, 0f, 1f), border ?? Vector4.Zero,
            new Vector4(radius, border.HasValue ? borderWidth : 0f, MeitouUiShader.ModeHsvPlane, 0f), Vector4.Zero);
    }

    /// <summary>
    /// Draws a GPU-rendered horizontal HSV hue spectrum bar (<c>0..360</c> degrees) with optional rounded corners and rim.
    /// </summary>
    public void HueBar(UiRect r, float radius = 0f, Vector4? border = null, float borderWidth = 0f)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        EmitQuad(Atlas.Atlas, r, r, Vector4.Zero, Vector4.One, border ?? Vector4.Zero,
            new Vector4(radius, border.HasValue ? borderWidth : 0f, MeitouUiShader.ModeHueBar, 0f), Vector4.Zero);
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
        var box = new UiRect(minX, minY, maxX - minX, maxY - minY);
        var scissor = ActiveScissor(box);
        if (scissor.Width == 0 || scissor.Height == 0) return;
        FlushDeferredGlyphsIfOverlaps(box);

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

        AppendRun(Atlas.Atlas, scissor, firstVertex, 6, isGlyph: false);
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
        var box = new UiRect(minX, minY, maxX - minX, maxY - minY);
        var scissor = ActiveScissor(box);
        if (scissor.Width == 0 || scissor.Height == 0) return;
        FlushDeferredGlyphsIfOverlaps(box);

        if (_opacity < 0.999f) colour.W *= _opacity;

        EnsureCapacity(MeitouUiShader.VertexFloats * 3);
        int firstVertex = _floatCount / MeitouUiShader.VertexFloats;
        var parms = new Vector4(0f, 0f, MeitouUiShader.ModeSolid, 0f);

        WriteVertex(a.X, a.Y, 0f, 0f, 1000f, 1000f, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(b.X, b.Y, 0f, 0f, 1000f, 1000f, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);
        WriteVertex(c.X, c.Y, 0f, 0f, 1000f, 1000f, Vector4.Zero, colour, Vector4.Zero, parms, Vector4.Zero);

        AppendRun(Atlas.Atlas, scissor, firstVertex, 3, isGlyph: false);
    }

    /// <summary>
    /// Draws single-line text using <see cref="UiFont"/> at <paramref name="pixelSize"/> with optional <paramref name="letterSpacing"/>.
    /// Pass <paramref name="shadow"/> for a drop-shadow pass so colour glyphs (emoji) draw as a silhouette in <paramref name="colour"/>.
    /// </summary>
    public float DrawText(string text, float x, float y, float pixelSize, Vector4 colour, float letterSpacing = 0f, bool uppercase = false,
        bool shadow = false)
    {
        if (string.IsNullOrEmpty(text) || colour.W <= 0.001f || _opacity <= 0.001f) return 0f;
        var (font, scale) = ResolveFont(pixelSize);
        if (font is null) return 0f;

        return DrawGlyphs(font, scale, text, x, y + font.Baseline * scale, colour, letterSpacing, uppercase, shadow);
    }

    /// <summary>
    /// Draws single-line <paramref name="text"/> in the monospace system font, on the baseline <see cref="DrawText"/> gives text at
    /// <paramref name="y"/>; in the primary font when no monospace font is installed.
    /// </summary>
    public float DrawMonoText(string text, float x, float y, float pixelSize, Vector4 colour)
    {
        if (string.IsNullOrEmpty(text) || colour.W <= 0.001f || _opacity <= 0.001f) return 0f;
        var (font, scale) = ResolveMonoFont(pixelSize);
        if (font is null) return DrawText(text, x, y, pixelSize, colour);

        var (primary, primaryScale) = ResolveFont(pixelSize);
        float baseline = y + (primary is null ? font.Baseline * scale : primary.Baseline * primaryScale);
        return DrawGlyphs(font, scale, text, x, baseline, colour, 0f, false);
    }

    /// <summary>
    /// The width <see cref="DrawMonoText"/> gives <paramref name="text"/> at <paramref name="pixelSize"/>.
    /// </summary>
    public float MeasureMonoText(string text, float pixelSize)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        var (font, scale) = ResolveMonoFont(pixelSize);
        if (font is null) return MeasureText(text, pixelSize);

        font.CheckFallbacks();
        return RunWidth(font, scale, text, 0f, false);
    }

    /// <summary>
    /// Draws <paramref name="text"/> in <paramref name="font"/> drawn at <paramref name="scale"/> from <paramref name="x"/> on
    /// <paramref name="baseline"/>; returns its advance.
    /// </summary>
    float DrawGlyphs(UiFont font, float scale, string text, float x, float baseline, Vector4 colour, float letterSpacing, bool uppercase,
        bool shadow = false)
    {
        font.CheckFallbacks();
        font.Prepare();
        int side = font.Side;
        var sampled = font.Sampled;
        bool snapped = font.Snapped && (font.Phases == 1 || MathF.Abs(scale - 1f) < 0.01f);

        float startX = x;
        float gy = font.Snapped ? MathF.Round(baseline) : baseline;
        int prev = -1;

        foreach (var rune in MyGuiText.Runes(text))
        {
            int cp = uppercase ? UpperCodePoint(rune.Value) : rune.Value;
            if (prev >= 0) x += font.Kern(prev, cp) * scale + letterSpacing;
            prev = cp;

            var (gx, phase) = snapped ? font.Place(x) : (x, 0);
            var g = font.Lookup(cp, phase);
            if (font.Side != side)
            {
                font.Prepare();
                side = font.Side;
                sampled = font.Sampled;
            }

            if (g.PixelWidth > 0 && g.Colour)
            {
                EmitColourGlyph(font, g, gx, gy, scale, colour, shadow);
            }
            else if (g.PixelWidth > 0)
            {
                var uv = g.Uv(side);
                EmitGlyphQuad(sampled, gx + g.OffsetX * scale, gy + g.OffsetY * scale, g.Width * scale, g.Height * scale, uv.X, uv.Y, uv.Z, uv.W, colour);
            }

            x += g.Advance * scale;
        }

        // Glyphs the line rasterised (a script or pen phase new to the font) are uploaded now, in this frame: a retained dock slice replays
        // these quads without drawing the text again, so left for the font's next draw they stay blank while nothing else uses it (#2633).
        font.Prepare();
        return x - startX;
    }

    /// <summary>
    /// Draws centered display text using Kenshi's banner font (<see cref="BannerFontFile"/>, falling back to the standard UI font if absent) at
    /// <paramref name="pixelSize"/> with optional stamped drop shadow. Pass <paramref name="uppercase"/> as false to keep the font's built-in
    /// small caps for mixed-case titles (such as biome names).
    /// </summary>
    public void DrawBannerText(string text, UiRect bounds, float pixelSize, Vector4 colour, float letterSpacing = 0f, bool shadow = true,
        bool uppercase = true)
    {
        if (string.IsNullOrEmpty(text) || colour.W <= 0.001f) return;

        var (font, scale) = ResolveBannerFont(pixelSize);
        if (font is null) return;

        string shown = uppercase ? text.ToUpperInvariant() : text;
        font.CheckFallbacks();
        font.Ensure(shown);
        float width = BannerRunWidth(font, shown, scale, letterSpacing);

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
            DrawBannerRun(font, shown, startX + 2f, baseline + 2.5f, scale, letterSpacing, new Vector4(0f, 0f, 0f, colour.W * 0.65f), shadow: true);
        DrawBannerRun(font, shown, startX, baseline, scale, letterSpacing, colour, shadow: false);
    }

    /// <summary>
    /// The width <see cref="DrawBannerText"/> gives <paramref name="text"/> at <paramref name="pixelSize"/> before any shrink to fit its bounds.
    /// </summary>
    public float MeasureBannerText(string text, float pixelSize, float letterSpacing = 0f, bool uppercase = true)
    {
        if (string.IsNullOrEmpty(text)) return 0f;

        var (font, scale) = ResolveBannerFont(pixelSize);
        if (font is null) return 0f;

        string shown = uppercase ? text.ToUpperInvariant() : text;
        font.CheckFallbacks();
        font.Ensure(shown);
        return BannerRunWidth(font, shown, scale, letterSpacing);
    }

    /// <summary>
    /// The advance of the already-uppercased <paramref name="shown"/> in the banner font, kerned and letter-spaced.
    /// </summary>
    static float BannerRunWidth(UiFont font, string shown, float scale, float letterSpacing)
    {
        float width = 0f;
        int prev = -1;
        foreach (var rune in MyGuiText.Runes(shown))
        {
            int cp = rune.Value;
            if (prev >= 0) width += font.Kern(prev, cp) * scale + letterSpacing;
            prev = cp;
            width += font.Lookup(cp, 0).Advance * scale;
        }

        return width;
    }

    /// <summary>
    /// Measures single-line text width at <paramref name="pixelSize"/> with optional <paramref name="letterSpacing"/>.
    /// </summary>
    public float MeasureText(string text, float pixelSize, float letterSpacing = 0f, bool uppercase = false)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        var (font, scale) = ResolveFont(pixelSize);
        if (font is null) return text.Length * pixelSize * _fontScale * 0.55f;

        font.CheckFallbacks();
        return RunWidth(font, scale, text, letterSpacing, uppercase);
    }

    /// <summary>
    /// The advance of <paramref name="text"/> in <paramref name="font"/> drawn at <paramref name="scale"/>, kerned and letter-spaced.
    /// </summary>
    static float RunWidth(UiFont font, float scale, string text, float letterSpacing, bool uppercase)
    {
        float w = 0f;
        int prev = -1;
        foreach (var rune in MyGuiText.Runes(text))
        {
            int cp = uppercase ? UpperCodePoint(rune.Value) : rune.Value;
            if (prev >= 0) w += font.Kern(prev, cp) * scale + letterSpacing;
            prev = cp;
            w += font.Lookup(cp, 0).Advance * scale;
        }

        return w;
    }

    /// <summary>
    /// Uppercases a single Unicode code point without allocating a new string.
    /// </summary>
    static int UpperCodePoint(int cp)
    {
        if ((uint)(cp - 'a') <= ('z' - 'a')) return cp - 32;
        if (cp < 128) return cp;
        return System.Text.Rune.TryCreate(cp, out var r) ? System.Text.Rune.ToUpperInvariant(r).Value : cp;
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
    /// An edit box's text in lines of <paramref name="maxWidth"/>, its spaces kept (<see cref="Overlays.DebugOverlay.WrapEditLines"/>).
    /// </summary>
    public IReadOnlyList<string> WrapEditText(string text, float maxWidth, float pixelSize) =>
        text.Length == 0 ? [] : Overlays.DebugOverlay.WrapEditLines(text, maxWidth, s => MeasureText(s, pixelSize));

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
        FlushDeferredGlyphs();
        int baseShapeVertex = _floatCount / MeitouUiShader.VertexFloats;
        if (slice.FloatCount > 0)
        {
            EnsureCapacity(slice.FloatCount);
            Array.Copy(slice.Vertices, 0, _vertices, _floatCount, slice.FloatCount);
            _floatCount += slice.FloatCount;
        }

        int baseGlyphVertex = _glyphFloatCount / MeitouUiShader.GlyphVertexFloats;
        if (slice.GlyphFloatCount > 0)
        {
            EnsureGlyphCapacity(slice.GlyphFloatCount);
            Array.Copy(slice.GlyphVertices, 0, _glyphVertices, _glyphFloatCount, slice.GlyphFloatCount);
            _glyphFloatCount += slice.GlyphFloatCount;
        }

        for (int i = 0; i < slice.Runs.Count; i++)
        {
            var r = slice.Runs[i];
            int baseVertex = r.IsGlyph ? baseGlyphVertex : baseShapeVertex;
            AppendRun(r.Texture, r.Scissor, baseVertex + r.FirstVertex, r.VertexCount, r.IsGlyph);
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
    (UiFont? Font, float Scale) ResolveFont(float pixelSize) => ResolveFont(pixelSize, _fontPath, _fonts);

    /// <summary>
    /// <see cref="ResolveFont(float)"/> for the monospace system font; no font when none is installed.
    /// </summary>
    (UiFont? Font, float Scale) ResolveMonoFont(float pixelSize) => ResolveFont(pixelSize, _monoFontPath, _monoFonts);

    /// <summary>
    /// <see cref="ResolveFont(float)"/> for the font file at <paramref name="path"/>, cached in <paramref name="fonts"/>.
    /// </summary>
    (UiFont? Font, float Scale) ResolveFont(float pixelSize, string? path, Dictionary<int, UiFont> fonts)
    {
        if (path is null) return (null, 1f);
        float scaledPx = pixelSize * _fontScale;
        int key = FontKey(scaledPx);
        float exactScale = scaledPx is >= 9f and <= 48f ? 1f : scaledPx / Math.Max(key, 1);
        if (fonts.TryGetValue(key, out var existing)) return (existing, exactScale);

        if (fonts.Count >= MaxFonts)
        {
            UiFont? nearest = null;
            int bestKey = key;
            int bestDiff = int.MaxValue;
            foreach (var (k, v) in fonts)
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

        var font = new UiFont(_gpu, new UiFontOptions(path, key * 64L, 72, Faithful: false, Snapped: true, Resource: null));
        fonts[key] = font;
        return (font, exactScale);
    }

    /// <summary>
    /// The file of the game's banner font resource, which a language's own <c>kenshi_fonts.xml</c> names (the western stamp face
    /// <c>MailartRubberstamp-Regular.ttf</c> has no Cyrillic, so Russian brings <c>Mount.ttf</c>), else the stamp face; null when neither is there.
    /// </summary>
    static string? BannerFontFile(MyGuiResources resources, Func<string, string?> resolve)
    {
        var spec = resources.Resources.TryGetValue("Kenshi_BannerTextFont", out var resource) ? MyGuiTrueTypeFont.Read(resource) : null;
        return (spec is null ? null : resolve(spec.Source)) ?? resolve("MailartRubberstamp-Regular.ttf");
    }

    /// <summary>
    /// Gets or creates a cached display banner <see cref="UiFont"/> (<see cref="BannerFontFile"/>), falling back to the primary font.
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
    void DrawBannerRun(UiFont font, string text, float x, float baseline, float scale, float letterSpacing, Vector4 colour, bool shadow)
    {
        int prev = -1;
        foreach (var rune in MyGuiText.Runes(text))
        {
            int cp = rune.Value;
            if (prev >= 0) x += font.Kern(prev, cp) * scale + letterSpacing;
            prev = cp;

            var g = font.Lookup(cp, 0);
            if (g.PixelWidth > 0 && g.Colour)
            {
                EmitColourGlyph(font, g, x, baseline, scale, colour, shadow);
            }
            else if (g.PixelWidth > 0)
            {
                var uv = g.Uv(font.Side);
                EmitGlyphQuad(font.Sampled, x + g.OffsetX * scale, baseline + g.OffsetY * scale, g.Width * scale, g.Height * scale,
                    uv.X, uv.Y, uv.Z, uv.W, colour);
            }

            x += g.Advance * scale;
        }
    }

    /// <summary>
    /// Draws colour glyph <paramref name="g"/> (an emoji) of <paramref name="font"/> with its pen at <paramref name="x"/> on
    /// <paramref name="baseline"/>, from the font's colour atlas as a sprite, so it keeps its colours in text of <paramref name="colour"/>
    /// unless <paramref name="shadow"/> asks for a silhouette.
    /// </summary>
    void EmitColourGlyph(UiFont font, in UiFont.Glyph g, float x, float baseline, float scale, Vector4 colour, bool shadow)
    {
        var (texture, side) = font.AtlasOf(g);
        var uv = g.Uv(side);
        var rect = new UiRect(x + g.OffsetX * scale, baseline + g.OffsetY * scale, g.Width * scale, g.Height * scale);
        EmitSpriteQuad(texture, rect, uv.X, uv.Y, uv.Z, uv.W, UiFont.ColourGlyphTint(colour, shadow), 0f, null, 0f);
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
    /// <paramref name="r"/> with each edge, once offset, rounded to the nearest whole framebuffer pixel. The shader's coverage reaches zero only half
    /// a pixel outside a shape, but a quad draws no pixel whose centre lies outside it, so an unsnapped fractional edge (any HUD scale but 1)
    /// draws part-transparent, and two pieces meeting there leave a see-through line. Rounding the edges, not the size, keeps shared edges shared; a side
    /// that was not empty stays at least one pixel.
    /// </summary>
    UiRect SnapToPixels(UiRect r)
    {
        float left = MathF.Round(r.X + _offset.X);
        float top = MathF.Round(r.Y + _offset.Y);
        float right = MathF.Max(MathF.Round(r.X + r.Width + _offset.X), left + 1f);
        float bottom = MathF.Max(MathF.Round(r.Y + r.Height + _offset.Y), top + 1f);
        return new UiRect(left - _offset.X, top - _offset.Y, right - left, bottom - top);
    }

    /// <summary>
    /// Emits a general SDF quad (6 vertices) into the pooled vertex buffer and coalesces its run.
    /// </summary>
    void EmitQuad(SampledTexture texture, UiRect quad, UiRect sdfBox, Vector4 uv, Vector4 color, Vector4 color2, Vector4 parms, Vector4 rectUv)
    {
        if (_opacity <= 0.001f) return;

        // A shape drawn in its own box is snapped; a shadow's soft fringe reaches past its box and needs no whole pixels.
        if (quad == sdfBox)
        {
            quad = SnapToPixels(quad);
            sdfBox = quad;
        }

        var scissor = ActiveScissor(quad);
        if (scissor.Width == 0 || scissor.Height == 0) return;
        FlushDeferredGlyphsIfOverlaps(quad);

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

        AppendRun(texture, scissor, firstVertex, 6, isGlyph: false);
    }

    /// <summary>
    /// Emits a textured sprite quad with per-corner UV interpolation, SDF rounded clipping, and optional desaturation.
    /// </summary>
    void EmitSpriteQuad(SampledTexture texture, UiRect r, float u0, float v0, float u1, float v1, Vector4 tint,
        float radius, Vector4? border, float borderWidth, float bottomFade = 0f, float sideFade = 0f, float topFade = 0f, float grayscale = 0f)
    {
        if (_opacity <= 0.001f) return;

        r = SnapToPixels(r);
        var scissor = ActiveScissor(r);
        if (scissor.Width == 0 || scissor.Height == 0) return;
        FlushDeferredGlyphsIfOverlaps(r);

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
        var rectUv = new Vector4(grayscale, 0f, 0f, 0f);

        WriteVertex(x0, y0, -hw, -hh, hw, hh, new(u0, v0, sideFade, topFade), tint, bCol, parms, rectUv);
        WriteVertex(x1, y0, hw, -hh, hw, hh, new(u1, v0, sideFade, topFade), tint, bCol, parms, rectUv);
        WriteVertex(x1, y1, hw, hh, hw, hh, new(u1, v1, sideFade, topFade), tint, bCol, parms, rectUv);
        WriteVertex(x0, y0, -hw, -hh, hw, hh, new(u0, v0, sideFade, topFade), tint, bCol, parms, rectUv);
        WriteVertex(x1, y1, hw, hh, hw, hh, new(u1, v1, sideFade, topFade), tint, bCol, parms, rectUv);
        WriteVertex(x0, y1, -hw, hh, hw, hh, new(u0, v1, sideFade, topFade), tint, bCol, parms, rectUv);

        AppendRun(texture, scissor, firstVertex, 6, isGlyph: false);
    }

    /// <summary>
    /// Queues a lightweight 32-byte R8 glyph quad into the deferred <c>(Texture, Scissor)</c> bucket so glyphs coalesce across sibling shapes
    /// without breaking Z-order: the queued glyphs are flushed first when one of a bucket drawn after the glyph's own lies under it (a text's shadow
    /// reaching past the clip its text fits in).
    /// </summary>
    void EmitGlyphQuad(SampledTexture texture, float x, float y, float w, float h, float u0, float v0, float u1, float v1, Vector4 colour)
    {
        if (_opacity <= 0.001f) return;
        var rect = new UiRect(x, y, w, h);
        var scissor = ActiveScissor(rect);
        if (scissor.Width == 0 || scissor.Height == 0) return;

        if (_opacity < 0.999f) colour.W *= _opacity;

        float sx0 = x + _offset.X;
        float sy0 = y + _offset.Y;
        float sx1 = sx0 + w;
        float sy1 = sy0 + h;
        var bucket = GetDeferredGlyphBucket(texture, scissor, new UiRect(sx0, sy0, w, h));
        int needed = bucket.FloatCount + MeitouUiShader.GlyphVertexFloats * 6;
        if (needed > bucket.Vertices.Length)
        {
            int next = bucket.Vertices.Length;
            while (next < needed) next *= 2;
            Array.Resize(ref bucket.Vertices, next);
        }

        var v = bucket.Vertices;
        int i = bucket.FloatCount;

        v[i + 0] = sx0; v[i + 1] = sy0; v[i + 2] = u0; v[i + 3] = v0; v[i + 4] = colour.X; v[i + 5] = colour.Y; v[i + 6] = colour.Z; v[i + 7] = colour.W;
        v[i + 8] = sx1; v[i + 9] = sy0; v[i + 10] = u1; v[i + 11] = v0; v[i + 12] = colour.X; v[i + 13] = colour.Y; v[i + 14] = colour.Z; v[i + 15] = colour.W;
        v[i + 16] = sx1; v[i + 17] = sy1; v[i + 18] = u1; v[i + 19] = v1; v[i + 20] = colour.X; v[i + 21] = colour.Y; v[i + 22] = colour.Z; v[i + 23] = colour.W;
        v[i + 24] = sx0; v[i + 25] = sy0; v[i + 26] = u0; v[i + 27] = v0; v[i + 28] = colour.X; v[i + 29] = colour.Y; v[i + 30] = colour.Z; v[i + 31] = colour.W;
        v[i + 32] = sx1; v[i + 33] = sy1; v[i + 34] = u1; v[i + 35] = v1; v[i + 36] = colour.X; v[i + 37] = colour.Y; v[i + 38] = colour.Z; v[i + 39] = colour.W;
        v[i + 40] = sx0; v[i + 41] = sy1; v[i + 42] = u0; v[i + 43] = v1; v[i + 44] = colour.X; v[i + 45] = colour.Y; v[i + 46] = colour.Z; v[i + 47] = colour.W;
        bucket.FloatCount = i + 48;

        var glyph = new UiRect(sx0, sy0, w, h);
        bucket.Bounds = Around(bucket.Bounds, glyph);
        _deferredGlyphBounds = Around(_deferredGlyphBounds, glyph);
    }

    /// <summary>
    /// The box around <paramref name="bounds"/> (none when its width is 0) and <paramref name="rect"/>.
    /// </summary>
    static UiRect Around(UiRect bounds, UiRect rect)
    {
        if (bounds.Width <= 0f) return rect;

        float minX = MathF.Min(bounds.X, rect.X);
        float minY = MathF.Min(bounds.Y, rect.Y);
        float maxX = MathF.Max(bounds.X + bounds.Width, rect.X + rect.Width);
        float maxY = MathF.Max(bounds.Y + bounds.Height, rect.Y + rect.Height);
        return new UiRect(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>
    /// Whether the screen rectangles <paramref name="a"/> and <paramref name="b"/> share an area.
    /// </summary>
    static bool Overlap(UiRect a, UiRect b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    /// <summary>
    /// Returns the pooled deferred glyph bucket matching <paramref name="texture"/> and <paramref name="scissor"/> for a glyph at
    /// <paramref name="glyph"/> (screen space). The buckets are drawn in the order they were begun, so when a later one than the match has glyphs
    /// under it, all are flushed and a new one is begun.
    /// </summary>
    DeferredGlyphBucket GetDeferredGlyphBucket(SampledTexture texture, PixelRect scissor, UiRect glyph)
    {
        bool under = false;
        for (int i = _deferredGlyphCount - 1; i >= 0; i--)
        {
            var b = _deferredGlyphs[i];
            if (b.Texture.Equals(texture) && b.Scissor == scissor)
            {
                if (!under) return b;

                FlushDeferredGlyphs();
                break;
            }

            under |= Overlap(b.Bounds, glyph);
        }

        if (_deferredGlyphCount == _deferredGlyphs.Count) _deferredGlyphs.Add(new DeferredGlyphBucket());
        var bucket = _deferredGlyphs[_deferredGlyphCount++];
        bucket.Texture = texture;
        bucket.Scissor = scissor;
        bucket.FloatCount = 0;
        bucket.Bounds = default;
        return bucket;
    }

    /// <summary>
    /// Flushes deferred glyphs if a newly emitted shape at <paramref name="quad"/> overlaps any queued glyph's screen bounds.
    /// </summary>
    void FlushDeferredGlyphsIfOverlaps(UiRect quad)
    {
        if (_deferredGlyphCount == 0) return;

        float qx0 = quad.X + _offset.X;
        float qy0 = quad.Y + _offset.Y;
        float qx1 = qx0 + quad.Width;
        float qy1 = qy0 + quad.Height;
        if (qx1 <= _deferredGlyphBounds.X || qx0 >= _deferredGlyphBounds.X + _deferredGlyphBounds.Width
            || qy1 <= _deferredGlyphBounds.Y || qy0 >= _deferredGlyphBounds.Y + _deferredGlyphBounds.Height)
        {
            return;
        }

        FlushDeferredGlyphs();
    }

    /// <summary>
    /// Copies all queued deferred glyph buckets into <see cref="_glyphVertices"/> as coalesced glyph draw runs.
    /// </summary>
    void FlushDeferredGlyphs()
    {
        if (_deferredGlyphCount == 0) return;

        for (int i = 0; i < _deferredGlyphCount; i++)
        {
            var b = _deferredGlyphs[i];
            if (b.FloatCount == 0) continue;

            EnsureGlyphCapacity(b.FloatCount);
            int firstVertex = _glyphFloatCount / MeitouUiShader.GlyphVertexFloats;
            Array.Copy(b.Vertices, 0, _glyphVertices, _glyphFloatCount, b.FloatCount);
            _glyphFloatCount += b.FloatCount;
            AppendRun(b.Texture, b.Scissor, firstVertex, b.FloatCount / MeitouUiShader.GlyphVertexFloats, isGlyph: true);
            b.FloatCount = 0;
        }

        _deferredGlyphCount = 0;
        _deferredGlyphBounds = default;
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
    /// Coalesces a draw run with the previous run when pipeline, texture, scissor, and contiguous vertex range match.
    /// </summary>
    void AppendRun(SampledTexture texture, PixelRect scissor, int firstVertex, int vertexCount, bool isGlyph)
    {
        int minCoalesce = _recordingDock is not null ? _recordStartRun : 0;
        if (_runs.Count > minCoalesce)
        {
            var prev = _runs[^1];
            if (prev.IsGlyph == isGlyph && prev.Texture.Equals(texture) && prev.Scissor == scissor
                && prev.FirstVertex + prev.VertexCount == firstVertex)
            {
                _runs[^1] = prev with { VertexCount = prev.VertexCount + vertexCount };
                return;
            }
        }

        _runs.Add(new DrawRun(texture, scissor, firstVertex, vertexCount, isGlyph));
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

    /// <summary>
    /// Ensures <see cref="_glyphVertices"/> has room for <paramref name="additionalFloats"/>.
    /// </summary>
    void EnsureGlyphCapacity(int additionalFloats)
    {
        int needed = _glyphFloatCount + additionalFloats;
        if (needed <= _glyphVertices.Length) return;
        int next = _glyphVertices.Length;
        while (next < needed) next *= 2;
        Array.Resize(ref _glyphVertices, next);
    }

    #endregion

    /// <summary>
    /// Uploads an <see cref="RgbaImage"/> as a clamped linear <see cref="GpuTexture"/> and <see cref="SampledTexture"/> owned by the caller; with
    /// <paramref name="mipmaps"/> it can be drawn much smaller than it is (without the upscaler's LOD bias, which is the world's).
    /// </summary>
    public (GpuTexture Texture, SampledTexture Sampled) CreateRgbaTexture(RgbaImage image, string name, bool mipmaps = false)
    {
        int levels = mipmaps ? 1 + BitOperations.Log2((uint)Math.Max(image.Width, image.Height)) : 1;
        var use = TextureUse.Sampled | TextureUse.TransferDst | (mipmaps ? TextureUse.TransferSrc : 0);
        using var upload = _gpu.Uploads.Begin();
        var texture = upload.Create(new TextureDesc(InternalFormat.Rgba8, image.Width, image.Height, levels, Use: use, Name: name));
        upload.Write(texture, 0, 0, new PixelRect(0, 0, (uint)image.Width, (uint)image.Height), image.Pixels);
        if (mipmaps) upload.Commands.GenerateMips(texture);

        var min = mipmaps ? TextureMinFilter.LinearMipmapLinear : TextureMinFilter.Linear;
        var sampled = new SampledTexture(_gpu.Samplers.Get(SamplerDesc.Clamped(min, TextureMagFilter.Linear)), texture.View());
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
        foreach (var font in _monoFonts.Values) font.Dispose();
        _monoFonts.Clear();
        Atlas.Dispose();
        _shader.Dispose();
    }
}
