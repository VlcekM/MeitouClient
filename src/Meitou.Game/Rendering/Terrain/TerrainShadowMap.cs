using System.Diagnostics;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Shadows;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// The terrain's shadow over the whole world for the Meitou shadows (beyond the cascades' range): for the sun's direction, per sample of the world
/// height grid (2049², 144 units apart) the height of the top of the shadow the land towards the sun casts there, and the distance to the land that
/// casts it. A point below that top is in shadow; the distance widens the penumbra. Built on the GPU by a doubling sweep (each pass looks twice as
/// far towards the sun: 12 passes cover the world) into an RG32F target and a scratch one they ping-pong with, again only when the sun has moved
/// (about once a second while it turns). The receiver reads it with one fetch (<see cref="MeitouShadowShaders.Functions"/>, <c>msTerrain</c>).
/// <para>
/// Phase 8 (docs/renderer-native.md 8): the heights and the targets are native textures and the sweep renders into them in one native segment of its
/// own; the consumer (<c>ShadowPass.Meitou</c>) takes the finished map as <see cref="Sampled"/> (linear, clamped, as the GL texture was).
/// </para>
/// </summary>
sealed unsafe class TerrainShadowMap : IDisposable
{
    /// <summary>
    /// Scale applied to occluder distances stored in the RG16F terrain shadow map so world-span distances (up to ~300,000 units) stay well within
    /// half-float range without overflowing.
    /// </summary>
    public const float DistanceScale = 0.01f;

    /// <summary>
    /// Doubling passes run per frame during an incremental sun-turn rebuild once the initial map exists.
    /// </summary>
    const int PassesPerFrame = 2;

    /// <summary>
    /// Frames after publishing a completed map before reusing the previously published slot as a sweep target (covers frames in flight).
    /// </summary>
    const int ReuseCooldownFrames = 3;

    /// <summary>
    /// Maximum side length of the terrain shadow sweep targets (keeps VRAM and sweep pass count bounded when the coarse height grid is finer).
    /// </summary>
    const int MaxSize = 2049;

    /// <summary>
    /// Samples along the map's side (capped at <see cref="MaxSize"/>), source coarse grid size, and downsampling stride from source to map.
    /// </summary>
    readonly int _size, _sourceSize, _stride;

    /// <summary>
    /// World units between samples.
    /// </summary>
    readonly float _spacing;

    /// <summary>
    /// World height span of the coarse heightmap (max minus min): once a pass's sun drop exceeds this, farther samples cannot cast a shadow.
    /// </summary>
    float _maxHeightSpan;

    /// <summary>
    /// The coarse heights (R16).
    /// </summary>
    readonly GpuTexture _heights;

    /// <summary>
    /// The heights with the linear, clamped sampler (the first pass's source).
    /// </summary>
    readonly SampledTexture _heightsSampled;

    /// <summary>
    /// The doubling sweep program.
    /// </summary>
    readonly LegacyProgram _sweep;

    /// <summary>
    /// The sweep's source texture slot.
    /// </summary>
    readonly SamplerSlot _sourceSlot;

    /// <summary>
    /// The sweep's uniforms: the map's side, the first pass, the step towards the sun (samples), the shadow top's drop over it and its
    /// distance (scaled units).
    /// </summary>
    readonly UniformHandle _uSize, _uFirst, _uStep, _uDrop, _uDistance;

    /// <summary>
    /// The linear, clamped sampler shared by the heights and the sweep targets.
    /// </summary>
    readonly GpuSampler _linear;

    /// <summary>
    /// Three persistent RG16F targets: <see cref="_publishedSlot"/> holds the completed map sampled by the scene while the other two ping-pong
    /// incremental sweep passes without mutating the live map or aliasing transient memory.
    /// </summary>
    readonly GpuTexture[] _targets;

    /// <summary>
    /// Each slot of <see cref="_targets"/> paired with <see cref="_linear"/>.
    /// </summary>
    readonly SampledTexture[] _sampled;

    /// <summary>
    /// The targets' attachment formats (colour only).
    /// </summary>
    readonly AttachmentFormats _format;

    /// <summary>
    /// The sweep's draw state: no culling, depth or blending, all channels.
    /// </summary>
    readonly DrawState _state;

    /// <summary>
    /// The sweep's pipeline (made on the first build).
    /// </summary>
    GpuPipeline? _pipeline;

    /// <summary>
    /// The slot of <see cref="_targets"/> currently published to the scene.
    /// </summary>
    int _publishedSlot;

    /// <summary>
    /// Frames elapsed since <see cref="_publishedSlot"/> last changed (delays starting the next incremental sweep until frames in flight finish).
    /// </summary>
    int _framesSincePublish = ReuseCooldownFrames;

    /// <summary>
    /// The sun direction the published map was built for.
    /// </summary>
    Vector3 _builtFor;

    /// <summary>
    /// Whether <see cref="_targets"/>[<see cref="_publishedSlot"/>] holds a finished map for <see cref="_builtFor"/>.
    /// </summary>
    bool _built;

    /// <summary>
    /// In-progress incremental sweep state: whether active, its target sun direction, horizontal direction, tangent, pass cursor, total passes,
    /// and the two working slot indices.
    /// </summary>
    bool _sweeping;

    /// <summary>
    /// Target sun direction of the active incremental sweep.
    /// </summary>
    Vector3 _sweepSun;

    /// <summary>
    /// Normalized horizontal direction towards the sun for the active incremental sweep.
    /// </summary>
    Vector2 _sweepDirection;

    /// <summary>
    /// Elevation tangent (<c>toSun.Y / horizontal</c>) of the active incremental sweep.
    /// </summary>
    float _sweepTangent;

    /// <summary>
    /// Next doubling pass index to execute in the active incremental sweep, total passes, and the two ping-pong working slots.
    /// </summary>
    int _sweepPass, _sweepTotal, _sweepSlotA, _sweepSlotB;

    /// <summary>
    /// Rebuilt when the sun's direction has turned by more than this (radians; about 0.1°).
    /// </summary>
    public const float RebuildAngle = 0.0017f;

    /// <param name="coarse">The whole-world raw heights, <paramref name="size"/>² samples (WorldScene.Coarse).</param>
    public TerrainShadowMap(IGpuContext gpu, ushort[] coarse, int size)
    {
        Gpu = gpu;
        _sourceSize = size;
        _stride = size > MaxSize ? Math.Max(1, (size - 1) / (MaxSize - 1)) : 1;
        _size = _stride > 1 ? (size - 1) / _stride + 1 : size;
        var sampled = _stride > 1 ? Downsample(coarse, _sourceSize, _stride, _size) : coarse;
        _spacing = WorldLayout.WorldSize / (float)(_size - 1);
        _maxHeightSpan = HeightSpan(sampled, _size);

        // GL's R16 and RG16F, one level each (linear without mips), linear and clamped.
        _linear = gpu.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.Linear, TextureMagFilter.Linear, TextureWrapMode.ClampToEdge,
            TextureWrapMode.ClampToEdge, TextureWrapMode.Repeat, false, DepthFunction.Lequal, false, 1, false, 0));
        _targets = new GpuTexture[3];
        _sampled = new SampledTexture[3];
        using (var batch = gpu.Uploads.Begin())
        {
            _heights = batch.Create(new TextureDesc(InternalFormat.R16, _size, _size, Name: "terrain shadow map heights"));
            batch.Write(_heights, 0, 0, new PixelRect(0, 0, (uint)_size, (uint)_size),
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(sampled.AsSpan(0, _size * _size)));
            for (int i = 0; i < _targets.Length; i++)
            {
                _targets[i] = batch.Create(new TextureDesc(InternalFormat.Rg16F, _size, _size,
                    Use: TextureUse.Sampled | TextureUse.ColourTarget, Name: $"terrain shadow map {i}"));
                _sampled[i] = new SampledTexture(_linear, _targets[i].View());
            }
        }

        _heightsSampled = new SampledTexture(_linear, _heights.View());

        // Native (docs/renderer-native.md 7.1, wave 3 agent B, step P): VkGl's SPIR-V and layout, made once, never inside a draw.
        _sweep = LegacyProgram.Create(gpu, ShadowShaders.FullscreenVertex, MeitouShadowShaders.SweepFragment, "terrain shadow sweep");
        (_sourceSlot, _uSize, _uFirst, _uStep, _uDrop, _uDistance) = (_sweep.Sampler("uSource"), _sweep.Uniform("uSize"), _sweep.Uniform("uFirst"),
            _sweep.Uniform("uStep"), _sweep.Uniform("uDrop"), _sweep.Uniform("uDistance"));
        _format = new AttachmentFormats(_targets[0].Desc.Format, InternalFormat.None);

        // What VkGl made of the GL state the sweep set (no culling, depth or blending; all channels; filled).
        _state = new DrawState(CullMode.None, FrontFaceDirection.Ccw, false, false, DepthFunction.Lequal, false, 0, 0, BlendState.Off,
            ColorMask.R | ColorMask.G | ColorMask.B | ColorMask.A, PolygonKind.Fill, false, false);
    }

    /// <summary>
    /// The native GPU API the map is made and drawn with.
    /// </summary>
    public IGpuContext Gpu { get; }

    /// <summary>
    /// The finished map with its sampler (linear, clamped); null before the first build or when the sun is too high for any terrain shadow.
    /// </summary>
    public SampledTexture? Sampled => _built ? _sampled[_publishedSlot] : null;

    /// <summary>
    /// Samples along the map's side.
    /// </summary>
    public int Size => _size;

    /// <summary>
    /// World units between samples.
    /// </summary>
    public float Spacing => _spacing;

    /// <summary>
    /// GPU work of the last rebuild is not timed separately; this counts rebuilds (for the log).
    /// </summary>
    public int Builds { get; private set; }

    /// <summary>
    /// Render-thread milliseconds the last rebuild took to record.
    /// </summary>
    public double LastBuildCpuMs { get; private set; }

    /// <summary>
    /// Takes the whole-world heights again (a terrain patch changed them, docs/game/terrain-patches.md; the same size as before) and builds the map
    /// again at the next <see cref="Update"/>.
    /// </summary>
    public void HeightsChanged(ushort[] coarse)
    {
        var sampled = _stride > 1 ? Downsample(coarse, _sourceSize, _stride, _size) : coarse;
        using (var batch = Gpu.Uploads.Begin())
        {
            batch.Write(_heights, 0, 0, new PixelRect(0, 0, (uint)_size, (uint)_size),
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(sampled.AsSpan(0, _size * _size)));
        }

        _maxHeightSpan = HeightSpan(sampled, _size);
        _built = false;
        _sweeping = false;
    }

    /// <summary>
    /// Point-samples <paramref name="source"/> (<paramref name="sourceSize"/>²) by <paramref name="stride"/> into a <paramref name="size"/>² grid.
    /// </summary>
    static ushort[] Downsample(ushort[] source, int sourceSize, int stride, int size)
    {
        var result = new ushort[size * size];
        for (int y = 0; y < size; y++)
        {
            int sy = Math.Min(y * stride, sourceSize - 1) * sourceSize;
            int dy = y * size;
            for (int x = 0; x < size; x++)
                result[dy + x] = source[sy + Math.Min(x * stride, sourceSize - 1)];
        }
        return result;
    }

    /// <summary>
    /// Computes the maximum height difference across <paramref name="coarse"/> in world units (R16 normalized × 9800).
    /// </summary>
    static float HeightSpan(ushort[] coarse, int size)
    {
        int count = Math.Min(coarse.Length, size * size);
        if (count == 0) return 9800f;

        ushort min = ushort.MaxValue, max = 0;
        for (int i = 0; i < count; i++)
        {
            ushort v = coarse[i];
            if (v < min) min = v;
            if (v > max) max = v;
        }

        return (max - min) * (9800f / 65535f);
    }

    /// <summary>
    /// Counts doubling passes required for <paramref name="tangent"/>: stops once a step's sun drop exceeds <see cref="_maxHeightSpan"/>, beyond
    /// which no terrain sample can occlude any point in the world.
    /// </summary>
    int RequiredPasses(float tangent)
    {
        int passes = 1;
        while ((1 << (passes - 1)) < _size)
        {
            float nextStep = 1 << (passes - 1);
            if (tangent > 0f && nextStep * _spacing * tangent > _maxHeightSpan) break;
            passes++;
        }

        return passes;
    }

    /// <summary>
    /// Whether the sun is low enough to leave the land's shadows anywhere (a sun straight up casts none).
    /// </summary>
    public static bool Applies(Vector3 toSun) => toSun.X * toSun.X + toSun.Z * toSun.Z > 1e-6f;

    /// <summary>
    /// Advances or starts the doubling sweep when the sun has moved since the last build. The first build completes in one frame; subsequent sun
    /// turns run <see cref="PassesPerFrame"/> passes per frame into the two idle slots and publish atomically on the final pass.
    /// </summary>
    public bool Update(Vector3 toSun)
    {
        if (_framesSincePublish < ReuseCooldownFrames) _framesSincePublish++;

        toSun = Vector3.Normalize(toSun);
        if (!Applies(toSun))
        {
            _built = false;
            _sweeping = false;
            return false;
        }

        bool jumped = false;
        if (!_sweeping)
        {
            if (_built && Vector3.Dot(toSun, _builtFor) > MathF.Cos(RebuildAngle)) return false;
            if (_built && _framesSincePublish < ReuseCooldownFrames) return false;
            jumped = _built && Vector3.Dot(toSun, _builtFor) < 0.99f;
            BeginSweep(toSun);
        }
        else if (Vector3.Dot(toSun, _sweepSun) < 0.99f)
        {
            // A large sun jump (time skip, save load, editor hour slider) discards the stale incremental sweep and finishes synchronously.
            jumped = true;
            BeginSweep(toSun);
        }

        var watch = Stopwatch.StartNew();
        int batch = !_built || jumped ? _sweepTotal : PassesPerFrame;
        int end = Math.Min(_sweepPass + batch, _sweepTotal);
        RunPasses(_sweepPass, end);
        _sweepPass = end;

        if (_sweepPass >= _sweepTotal)
        {
            _publishedSlot = WriteSlot(_sweepTotal - 1);
            _framesSincePublish = 0;
            _built = true;
            _builtFor = _sweepSun;
            _sweeping = false;
            Builds++;
        }

        LastBuildCpuMs = watch.Elapsed.TotalMilliseconds;
        return true;
    }

    /// <summary>
    /// Initializes a new doubling sweep for <paramref name="toSun"/> into the two slots not currently published.
    /// </summary>
    void BeginSweep(Vector3 toSun)
    {
        float horizontal = MathF.Sqrt(toSun.X * toSun.X + toSun.Z * toSun.Z);
        _sweepSun = toSun;
        _sweepDirection = new Vector2(toSun.X, toSun.Z) / horizontal;
        _sweepTangent = toSun.Y / horizontal;
        _sweepTotal = RequiredPasses(_sweepTangent);
        _sweepPass = 0;
        _sweepSlotA = (_publishedSlot + 1) % _targets.Length;
        _sweepSlotB = (_publishedSlot + 2) % _targets.Length;
        _sweeping = true;
    }

    /// <summary>
    /// The slot index written by pass <paramref name="pass"/> of the active sweep.
    /// </summary>
    int WriteSlot(int pass) => (pass & 1) == 0 ? _sweepSlotA : _sweepSlotB;

    /// <summary>
    /// Records passes [<paramref name="from"/>, <paramref name="to"/>) of the active doubling sweep.
    /// </summary>
    void RunPasses(int from, int to)
    {
        _pipeline ??= Gpu.Pipelines.Get(_state.Pipeline(_sweep.Program, _sweep.VertexLayout([]), PrimitiveType.Triangles, _format,
            "terrain shadow sweep"));
        var viewport = new PixelViewport(0, 0, _size, _size, 0, 1);
        var scissor = new PixelRect(0, 0, (uint)_size, (uint)_size);
        _sweep.Set(_uSize, (float)_size);
        var cmd = Gpu.BeginNative("terrain shadow sweep");
        for (int pass = from; pass < to; pass++)
        {
            float step = pass == 0 ? 1 : 1 << (pass - 1);
            int writeSlot = WriteSlot(pass);
            var source = pass == 0 ? _heightsSampled : _sampled[WriteSlot(pass - 1)];
            _sweep.Set(_uFirst, pass == 0 ? 1 : 0);
            _sweep.Set(_uStep, _sweepDirection.X * step, _sweepDirection.Y * step);
            _sweep.Set(_uDrop, step * _spacing * _sweepTangent);
            _sweep.Set(_uDistance, step * _spacing * DistanceScale);
            _sweep.Bind(_sourceSlot, source);
            var target = _targets[writeSlot];
            cmd.BeginRendering(new RenderingDesc(new RenderTarget(target.Attachment(), LoadOp.DontCare, default), default, _size, _size));
            cmd.SetViewport(viewport);
            cmd.SetScissor(scissor);
            cmd.SetRaster(_state.Cull, _state.Front);
            cmd.SetDepth(_state.DepthTest, _state.DepthWrite, _state.Compare);
            cmd.SetDepthBias(_state.BiasEnable, _state.BiasConstant, _state.BiasSlope);
            cmd.BindPipeline(_pipeline!.Value);
            _sweep.Flush(cmd);
            cmd.Draw(3);
            cmd.EndRendering();
            cmd.Order();
        }

        Gpu.EndNative(cmd);
    }

    /// <summary>
    /// Frees the targets, the heights and the program.
    /// </summary>
    public void Dispose()
    {
        foreach (var t in _targets) t.Dispose();
        _heights.Dispose();
        _sweep.Dispose();
    }
}
