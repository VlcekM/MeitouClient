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
    /// Samples along the map's side (the coarse grid's).
    /// </summary>
    readonly int _size;

    /// <summary>
    /// World units between samples.
    /// </summary>
    readonly float _spacing;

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
    /// distance (units).
    /// </summary>
    readonly UniformHandle _uSize, _uFirst, _uStep, _uDrop, _uDistance;

    /// <summary>
    /// The linear, clamped sampler shared by the heights and the sweep targets.
    /// </summary>
    readonly GpuSampler _linear;

    /// <summary>
    /// The persistent RG32F target holding the finished shadow map.
    /// </summary>
    readonly GpuTexture _target;

    /// <summary>
    /// The persistent target with the linear, clamped sampler.
    /// </summary>
    readonly SampledTexture _targetSampled;

    /// <summary>
    /// The sweep's other RG32F target, made at the first build and aliased in <see cref="TransientPhase.Shadows"/> (reuses the transient
    /// render-target pool on Vulkan instead of holding a permanent 34 MB allocation or stalling on <c>vkAllocateMemory</c> at every sun rebuild).
    /// </summary>
    GpuTexture? _scratch;

    /// <summary>
    /// <see cref="_scratch"/> with the linear, clamped sampler.
    /// </summary>
    SampledTexture _scratchSampled;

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
    /// The sun direction the map was built for.
    /// </summary>
    Vector3 _builtFor;

    /// <summary>
    /// Whether <see cref="_target"/> holds a finished map for <see cref="_builtFor"/>.
    /// </summary>
    bool _built;

    /// <summary>
    /// Rebuilt when the sun's direction has turned by more than this (radians; about 0.1°).
    /// </summary>
    public const float RebuildAngle = 0.0017f;

    /// <param name="coarse">The whole-world raw heights, <paramref name="size"/>² samples (WorldScene.Coarse).</param>
    public TerrainShadowMap(IGpuContext gpu, ushort[] coarse, int size)
    {
        Gpu = gpu;
        this._size = size;
        _spacing = WorldLayout.WorldSize / (float)(size - 1);

        // GL's R16 and RG32F, one level each (VkGl sampled only level 0 of them: linear without mips), linear and clamped.
        _linear = gpu.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.Linear, TextureMagFilter.Linear, TextureWrapMode.ClampToEdge,
            TextureWrapMode.ClampToEdge, TextureWrapMode.Repeat, false, DepthFunction.Lequal, false, 1, false, 0));
        using (var batch = gpu.Uploads.Begin())
        {
            _heights = batch.Create(new TextureDesc(InternalFormat.R16, size, size, Name: "terrain shadow map heights"));
            batch.Write(_heights, 0, 0, new PixelRect(0, 0, (uint)size, (uint)size),
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(coarse.AsSpan(0, size * size)));
            _target = batch.Create(new TextureDesc(InternalFormat.Rg32F, size, size,
                Use: TextureUse.Sampled | TextureUse.ColourTarget, Name: "terrain shadow map"));
        }

        _heightsSampled = new SampledTexture(_linear, _heights.View());
        _targetSampled = new SampledTexture(_linear, _target.View());

        // Native (docs/renderer-native.md 7.1, wave 3 agent B, step P): VkGl's SPIR-V and layout, made once, never inside a draw.
        _sweep = LegacyProgram.Create(gpu, ShadowShaders.FullscreenVertex, MeitouShadowShaders.SweepFragment, "terrain shadow sweep");
        (_sourceSlot, _uSize, _uFirst, _uStep, _uDrop, _uDistance) = (_sweep.Sampler("uSource"), _sweep.Uniform("uSize"), _sweep.Uniform("uFirst"),
            _sweep.Uniform("uStep"), _sweep.Uniform("uDrop"), _sweep.Uniform("uDistance"));
        _format = new AttachmentFormats(_target.Desc.Format, InternalFormat.None);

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
    public SampledTexture? Sampled => _built ? _targetSampled : null;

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
        using (var batch = Gpu.Uploads.Begin())
        {
            batch.Write(_heights, 0, 0, new PixelRect(0, 0, (uint)_size, (uint)_size),
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(coarse.AsSpan(0, _size * _size)));
        }

        _built = false;
    }

    /// <summary>
    /// Whether the sun is low enough to leave the land's shadows anywhere (a sun straight up casts none).
    /// </summary>
    public static bool Applies(Vector3 toSun) => toSun.X * toSun.X + toSun.Z * toSun.Z > 1e-6f;

    /// <summary>
    /// Rebuilds the map when the sun has moved since the last build: one native segment of its own (outside any pass), each doubling pass its own
    /// rendering into one target reading the other, a full barrier between passes. Leaves GL's state as it was.
    /// </summary>
    public bool Update(Vector3 toSun)
    {
        toSun = Vector3.Normalize(toSun);
        if (!Applies(toSun))
        {
            _built = false;
            return false;
        }

        if (_built && Vector3.Dot(toSun, _builtFor) > MathF.Cos(RebuildAngle)) return false;

        var watch = Stopwatch.StartNew();
        float horizontal = MathF.Sqrt(toSun.X * toSun.X + toSun.Z * toSun.Z);
        var direction = new Vector2(toSun.X, toSun.Z) / horizontal;   // samples (x, z) towards the sun
        float tangent = toSun.Y / horizontal;

        int passes = 1;
        while ((1 << (passes - 1)) < _size) passes++;

        var scratch = Scratch();
        Gpu.BeginTransientPhase(TransientPhase.Shadows);

        // Start on _target (0) for an odd pass count or scratch (1) for an even one so the final pass always lands in _target.
        int write = (passes - 1) & 1;
        _pipeline ??= Gpu.Pipelines.Get(_state.Pipeline(_sweep.Program, _sweep.VertexLayout([]), PrimitiveType.Triangles, _format,
            "terrain shadow sweep"));
        var viewport = new PixelViewport(0, 0, _size, _size, 0, 1);
        var scissor = new PixelRect(0, 0, (uint)_size, (uint)_size);
        _sweep.Set(_uSize, (float)_size);
        var cmd = Gpu.BeginNative("terrain shadow sweep");
        for (int pass = 0; pass < passes; pass++)
        {
            float step = pass == 0 ? 1 : 1 << (pass - 1);   // the first pass reaches one sample, the k-th 2^(k-1) more
            _sweep.Set(_uFirst, pass == 0 ? 1 : 0);
            _sweep.Set(_uStep, direction.X * step, direction.Y * step);
            _sweep.Set(_uDrop, step * _spacing * tangent);
            _sweep.Set(_uDistance, step * _spacing);
            _sweep.Bind(_sourceSlot, pass == 0 ? _heightsSampled : write == 0 ? _scratchSampled : _targetSampled);
            var target = write == 0 ? _target : scratch;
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
            cmd.Order();   // the next pass reads what this one wrote (VkGl: a full barrier before each pass)
            write = 1 - write;
        }

        Gpu.EndNative(cmd);
        _built = true;
        _builtFor = toSun;
        Builds++;
        LastBuildCpuMs = watch.Elapsed.TotalMilliseconds;
        return true;
    }

    /// <summary>
    /// The sweep's scratch target, made on first use.
    /// </summary>
    GpuTexture Scratch()
    {
        if (_scratch is not null) return _scratch;

        _scratch = Gpu.CreateTexture(new TextureDesc(InternalFormat.Rg32F, _size, _size,
            Use: TextureUse.Sampled | TextureUse.ColourTarget, Name: "terrain shadow map scratch")
        {
            Transient = TransientLifetime.Single(TransientPhase.Shadows),
        });
        _scratchSampled = new SampledTexture(_linear, _scratch.View());
        return _scratch;
    }

    /// <summary>
    /// Frees the targets, the heights and the program.
    /// </summary>
    public void Dispose()
    {
        _target.Dispose();
        _scratch?.Dispose();
        _heights.Dispose();
        _sweep.Dispose();
    }
}
