using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Terrain;
using Silk.NET.Vulkan;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The probe GI (docs/render-gi.md "Probes"): <see cref="Cascades"/> camera-centred grids of <see cref="Columns"/> × <see cref="Columns"/> probe
/// columns, each <see cref="Layers"/> probes high, standing on the terrain, and a room grid of the same size round the camera target while it is
/// in a viewed room. Every frame each probe traces <see cref="Rays"/> rays into the <see cref="GiScene"/> and blends them into its tiles of an
/// octahedral irradiance atlas and distance atlas. The world shaders' lighting (<c>kenshiLight</c>) takes its ambient from them instead of the
/// sky's flat irradiance while <see cref="Enabled"/>. The grids scroll in whole cells: a probe's tile is its world column modulo the grid
/// (toroidal), so nothing is copied, and a probe that moved starts over. Render thread only.
/// </summary>
internal sealed unsafe class GiProbes : IDisposable
{
    #region Constants and state

    /// <summary>
    /// The probe columns across a cascade's grid, the probes in a column, the texels across a probe's irradiance and distance tiles (borders not
    /// counted), and the cascades.
    /// </summary>
    public const int Columns = 32, Layers = 8, IrradianceTexels = 8, DistanceTexels = 16, Cascades = 2;

    /// <summary>
    /// Rays per probe by default (32 or 64: the trace's workgroup size).
    /// </summary>
    public const int DefaultRays = 32;

    /// <summary>
    /// The most rays per probe (the ray buffer's stride).
    /// </summary>
    public const int MaxRays = 64;

    /// <summary>
    /// The room grid's index among the grids (after the cascades), and the grids in all. The room grid is a grid of its own, not the near cascade
    /// moved into the room: the cascades then stay where they are while it comes and goes with the camera target. As the near cascade's other
    /// layout, every crossing of a viewed building's edge started all the near probes over, and for the frames until their first blend the street's
    /// shaded points took the far cascade's probes in the buildings: black wall feet that flickered while the camera panned along the building.
    /// </summary>
    public const int RoomGrid = Cascades, Grids = Cascades + 1;

    /// <summary>
    /// The probes of a grid, of the cascades, and of all the grids.
    /// </summary>
    public const int ProbesPerCascade = Columns * Columns * Layers, Probes = ProbesPerCascade * Cascades, GridProbes = ProbesPerCascade * Grids;

    /// <summary>
    /// Per grid (the cascades, then the room grid): the spacing across, the spacing up, the rays' length.
    /// </summary>
    static readonly (float Spacing, float SpacingY, float RayLength)[] Grid = [(128, 96, 4000), (512, 384, 16000), (32, 24, 4000)];

    /// <summary>
    /// Whether the room grid is placed this frame (round the interior's focus).
    /// </summary>
    bool _roomPlaced;

    /// <summary>
    /// The storey (96 units) of the interior's focus; the room grid's bases are raised to the storey below it.
    /// </summary>
    int _roomLevel;

    /// <summary>
    /// The device the probes are traced on.
    /// </summary>
    readonly GpuContext _ctx;

    /// <summary>
    /// The program that marks probes invalid (<see cref="GiShaders.ProbeInvalidate"/>), compiled on first <see cref="Update"/>.
    /// </summary>
    GpuProgram _invalidateProgram;

    /// <summary>
    /// The invalidate program's pipeline.
    /// </summary>
    GpuComputePipeline _invalidatePipeline;

    /// <summary>
    /// The trace and blend programs and their pipelines by the rays per probe (the workgroup size): the default, and the other one once the
    /// "GI 64 probe rays" setting asks for it; apart for a trace from relocated places and with the cloud shadows, made once those run.
    /// </summary>
    readonly Dictionary<(int Rays, bool Relocate, bool Clouds), (GpuProgram Trace, GpuProgram Blend, GpuComputePipeline TracePipeline,
        GpuComputePipeline BlendPipeline)> _variants = [];

    /// <summary>
    /// The octahedral irradiance atlas (RGBA16F) and distance atlas (RG16F): one bordered tile per probe, allocated lazily on first
    /// <see cref="Update"/>.
    /// </summary>
    GpuTexture? _irradiance, _distance;

    /// <summary>
    /// The columns' base heights per frame slot (R32F, a row of columns per cascade): the CPU writes the frame being recorded's while the one before
    /// may still read its own.
    /// </summary>
    GpuTexture[]? _bases;

    /// <summary>
    /// The rays' results (16 bytes a ray, <see cref="MaxRays"/> per probe of a frame's list) and each probe's state (16 bytes; w 0: unplaced, its
    /// first blend starts over).
    /// </summary>
    DeviceBuffer? _rays, _state;

    /// <summary>
    /// Per frame slot: the probes this frame traces and blends, written by the CPU (<see cref="GiFogHide"/>): the probe index, bit 31 a hidden
    /// probe's slow update.
    /// </summary>
    BufferAllocation[]? _lists;

    /// <summary>
    /// The layers the fog hides per probe column.
    /// </summary>
    readonly ProbeFogCache _fogCache = new();

    /// <summary>
    /// The linear and the nearest sampler the atlases and the bases are read with.
    /// </summary>
    readonly GpuSampler _linear, _nearest;

    /// <summary>
    /// Stand-in 2D texture returned by published globals while the probe atlases have not been allocated yet.
    /// </summary>
    readonly SampledTexture _standIn;

    /// <summary>
    /// Per cascade two vectors (<c>uGiGrid</c>): the grid's world origin x and z, its spacing across and up; then its toroidal offsets in columns and
    /// twice its spacing.
    /// </summary>
    readonly Vector4[] _grid = new Vector4[Cascades * 2];

    /// <summary>
    /// The room grid's two vectors (<c>uGiRoom</c>), as a cascade's in <see cref="_grid"/>; zero (spacing 0) while none is placed.
    /// </summary>
    readonly Vector4[] _room = new Vector4[2];

    /// <summary>
    /// The columns' base heights, by grid and toroidal row and column: the lowest ground under each column's cell.
    /// </summary>
    readonly float[] _baseHeights = new float[Columns * Columns * Grids];

    /// <summary>
    /// The grid origin each grid was last placed at, in columns.
    /// </summary>
    readonly (int X, int Z)[] _placed = new (int, int)[Grids];

    /// <summary>
    /// Whether each grid's bases were sampled already; the room grid's are sampled again each time it is placed.
    /// </summary>
    readonly bool[] _basesPlaced = new bool[Grids];

    /// <summary>
    /// The terrain's fine window the bases were sampled from.
    /// </summary>
    object? _placedHeights;

    /// <summary>
    /// The source of each update's random ray rotation (seeded, so runs repeat).
    /// </summary>
    readonly Random _random = new(1);

    /// <summary>
    /// The frame slot of the last update.
    /// </summary>
    int _slot;

    /// <summary>
    /// Whether the probes were updated at least once (the shaders read them only then).
    /// </summary>
    bool _updated;

    /// <summary>
    /// The last update's constants, for <see cref="HitInputs"/>.
    /// </summary>
    Constants _lastConstants;

    /// <summary>
    /// The lamps of the last update, for <see cref="HitInputs"/>.
    /// </summary>
    WorldLamps? _lastLamps;

    /// <summary>
    /// The lamps' tiles as the traced light binds them (set with the frame's hit images).
    /// </summary>
    internal DescriptorImageInfo TileImage { get; private set; }

    #endregion

    #region Settings

    /// <summary>
    /// Whether the world shaders take their ambient from the probes (the <c>gi</c> switch).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// How much of the last value a probe keeps each frame (0.97: about 30 frames to settle).
    /// </summary>
    public float Hysteresis { get; set; } = 0.97f;

    /// <summary>
    /// The objects' albedo at a bounce (their textures are not read yet).
    /// </summary>
    public Vector3 ObjectAlbedo { get; set; } = new(0.35f, 0.32f, 0.28f);

    /// <summary>
    /// The probes are updated in this many interleaved shares, one share a frame (each probe every Phases-th frame; 1, 2, 4 or 8).
    /// </summary>
    public int Phases { get; set; } = 4;

    /// <summary>
    /// Rays each probe traces per update (32 or 64; the "GI 64 probe rays" setting). The hysteresis stays that of 32, so 64 halves the noise
    /// variance (<see cref="UpdateHysteresis"/>).
    /// </summary>
    public int Rays { get; set; } = DefaultRays;

    /// <summary>
    /// The "GI bounce intensity" row at start: the sun and lamps at a hit as they are. Above it, with the colour's saturation raised as
    /// well, people and wood in shade over red ground glowed orange.
    /// </summary>
    public const float DefaultBounceIntensity = 1f;

    /// <summary>
    /// The "GI bounce saturation" row's start: the surface's own colour.
    /// </summary>
    public const float DefaultBounceSaturation = 1f;

    /// <summary>
    /// The sun and lamps at the rays' hits are scaled by it (the "GI bounce intensity" row; <c>sunLight.w</c> in the hit shaders).
    /// </summary>
    public float BounceIntensity { get; set; } = DefaultBounceIntensity;

    /// <summary>
    /// The saturation of the rays' hit colour (the "GI bounce saturation" row; <c>extra.z</c> in the hit shaders).
    /// </summary>
    public float BounceSaturation { get; set; } = DefaultBounceSaturation;

    /// <summary>
    /// The power the GI's rays are decoded by before they are summed (<c>extra.w</c>, <see cref="GiShaders"/>'s <c>giDecode</c>): the one the
    /// composite shows the scene with.
    /// </summary>
    public const float LightPower = 2.2f;

    /// <summary>
    /// The probes of the far cascade are traced and blended on one of every this many of their rounds, with the hysteresis of that many updates in
    /// one (1: every round; the bench's gi-far switch).
    /// </summary>
    public int FarPeriod { get; set; } = 2;

    /// <summary>
    /// The probe updates run so far; their count picks each frame's phase.
    /// </summary>
    public long Updates { get; private set; }

    /// <summary>
    /// How much the probes replace the sky's light (1: fully, 0: not at all; <c>--gi-strength</c>).
    /// </summary>
    public float Strength { get; set; } = 1;

    /// <summary>
    /// 1 + the share of the game's ambient that indoor surfaces and characters get at least (<c>giSurfaceIrradiance</c>): 1 none (the probes'
    /// light as it is), 2 and above the whole of it (a room lit evenly as the game lights it). 1.25: a quarter of it, a fill light. The game's
    /// lamps reach 7 to 12 m and were set for rooms the ambient lights: with 5 % a room's corners past its lamps were black (the user: "dans les
    /// batiments il fait super sombre"); with half or more the room is flat again. Applied at display, never fed back into the probes.
    /// </summary>
    public float InteriorGain { get; set; } = 1.25f;

    /// <summary>
    /// False: indoor surfaces keep the original ambient while outdoor surfaces still use GI.
    /// </summary>
    public bool InteriorEnabled { get; set; } = true;

    /// <summary>
    /// True: probes move out of geometry (the <c>gihybrid</c> switch's relocation, set per frame while the resolve runs: the programs that read
    /// relocated probes are the resolve and the fragments that read the probes themselves; docs/render-gi.md "Probe relocation").
    /// </summary>
    public bool Relocate { get; set; }

    /// <summary>
    /// True: the cloud transmission map dims the sun at the probes' hits (the <c>gihybrid</c> switch's <c>clouds</c> part, docs/render-clouds.md).
    /// </summary>
    public bool CloudShadows { get; set; }

    /// <summary>
    /// Render globals: x on/filled, y strength, z bits: 1 resolve, 2 reflections, 4 the traced sun, 8 the sun written apart with its cascades, 16
    /// the traced lamps (all three with the resolve), 32 the normals stored for a mod's post pass, 64 the probes not lighting while the lamps are
    /// traced (<see cref="SurfaceOnlyBit"/>); w indoor gain (0 bypasses indoor GI). The compute block carries hysteresis.
    /// </summary>
    Vector4 Params => new(Enabled && Active && Shade && !InReflection && _updated ? 1 : 0, Strength, ParamsBits,
        InteriorEnabled ? MathF.Max(1, InteriorGain) : 0);

    /// <summary>
    /// <see cref="Params"/>' z: its bits.
    /// </summary>
    int ParamsBits => (Resolve ? 1 : 0)
        + (Reflections && !InReflection ? 2 : 0)
        + (Resolve && Traced ? 4 : 0)
        + (Resolve && SunApart ? 8 : 0)
        + (Resolve && LampReceivers ? 16 : 0)
        + (SurfaceNormals && !InReflection ? SurfaceNormalsBit : 0)
        + (Resolve && LampReceivers && !(Enabled && Active && Shade) ? SurfaceOnlyBit : 0);

    /// <summary>
    /// <c>uGiParams.z</c>'s bit for <see cref="SurfaceNormals"/>, also set without probes (<c>WorldGpuBuilder</c>).
    /// </summary>
    internal const int SurfaceNormalsBit = 32;

    /// <summary>
    /// <c>uGiParams.z</c>'s bit for the traced lamps with the probes not lighting the world: no resolve runs, so the lit fragments store their
    /// surface marked as the resolve's (bit 8 of the surface target), the lamps' receivers.
    /// </summary>
    internal const int SurfaceOnlyBit = 64;

    /// <summary>
    /// True while a code mod's post pass reads the surfaces' normals (<c>uGiParams.z</c> bit 32, docs/modding.md "Post passes"): every lit
    /// fragment of the main view stores its normal in the surface target, whatever else it writes there.
    /// </summary>
    public bool SurfaceNormals { get; set; }

    /// <summary>
    /// True while the main view's opaque scene draws with the traced sun (<c>kenshiLight</c> reads it from <c>uGiParams.z</c> bit 4;
    /// docs/render-shadows.md "Traced sun").
    /// </summary>
    public bool Traced { get; set; }

    /// <summary>
    /// True while the main view's opaque scene draws with the lamps traced: the characters write themselves as the lamp shadows' receivers
    /// (<c>uGiParams.z</c> bit 16; docs/render-lights.md "Traced lamp shadows").
    /// </summary>
    public bool LampReceivers { get; set; }

    /// <summary>
    /// True while the main view's opaque scene draws with the sun written apart for the contact shadows (<c>uGiParams.z</c> bit 8;
    /// docs/render-post.md "Contact shadows").
    /// </summary>
    public bool SunApart { get; set; }

    /// <summary>
    /// True: the lit fragments write their albedo and the post pass adds the probes' light (<c>--gi-resolve</c>, docs/render-gi.md "Resolve").
    /// </summary>
    public bool Resolve { get; set; }

    /// <summary>
    /// True: every lit fragment writes the surface target with its gloss, for the post chain's reflections (docs/render-gi.md "Reflections").
    /// </summary>
    public bool Reflections { get; set; }

    /// <summary>
    /// True while the water reflection draws: the mirrored scene keeps the flat ambient (the frame block is re-read per segment).
    /// </summary>
    public bool InReflection { get; set; }

    /// <summary>
    /// True: the water reflection reads the probes too (off by default; the bench's gi-reflection switch).
    /// </summary>
    public bool Reflected { get; set; }

    /// <summary>
    /// A probe with no surface within reach of its cell (no pixel and no bounce weights it) sleeps: it is traced and blended only every
    /// <c>SleepPeriod</c>-th of its updates, to find out whether something came near (0: never sleeps; the bench's gi-sleep switch).
    /// </summary>
    public int SleepPeriod { get; set; } = 8;

    /// <summary>
    /// A probe that no surface the fog leaves visible can read (<see cref="GiFogHide"/>) is traced and blended only every <c>HiddenPeriod</c>-th of
    /// its updates, with the hysteresis of that many updates in one (0: every probe at its normal rate; the bench's gi-fog switch).
    /// </summary>
    public int HiddenPeriod { get; set; } = 16;

    /// <summary>
    /// Probes this frame's list holds.
    /// </summary>
    public int Listed { get; private set; }

    /// <summary>
    /// The probes the fog hides per cascade (all of them, not only the share of this frame) at the last list.
    /// </summary>
    public int[] Hidden => _fogCache.Hidden;

    /// <summary>
    /// How many times the hidden layers were worked out (statistics).
    /// </summary>
    public int Solves => _fogCache.Solves;

    /// <summary>
    /// The ms spent working the hidden layers out, in total.
    /// </summary>
    public double SolveMs => _fogCache.SolveMs;

    /// <summary>
    /// False: the probes are updated but the world's shading does not read them (the bench's gi-shade switch, the reads' cost).
    /// </summary>
    public bool Shade { get; set; } = true;

    /// <summary>
    /// False while the frame does not update the probes (the bench's gi-scene switch): the shaders then do not read them.
    /// </summary>
    public bool Active { get; set; } = true;

    #endregion

    #region Construction

    /// <summary>
    /// Makes the programs, the atlases, the bases, the ray and state buffers and the lists, clears every probe to invalid and unplaced, and publishes
    /// the probes' globals.
    /// </summary>
    public GiProbes(GpuContext ctx)
    {
        _ctx = ctx;
        _linear = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear));
        _nearest = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest));
        _standIn = ctx.Dummy(FrameGlobals.Sampler2D("uGiIrradiance"));

        var g = ctx.Globals;
        g.PublishUniform("uGiParams", () => Params);
        g.PublishUniformArray("uGiGrid", _grid, () => _grid.Length);
        g.PublishUniformArray("uGiRoom", _room, () => _room.Length);
        g.Publish("uGiIrradiance", () => _irradiance is { } tex ? new SampledTexture(_linear, tex.View()) : _standIn);
        g.Publish("uGiDistance", () => _distance is { } tex ? new SampledTexture(_linear, tex.View()) : _standIn);
        g.Publish("uGiBase", () => _bases is { } bases ? new SampledTexture(_nearest, bases[_slot].View()) : _standIn);
    }

    /// <summary>
    /// Allocates the probe atlases, buffers and invalidate program on first <see cref="Update"/> so presets with GI off pay no VRAM or compile time
    /// at startup.
    /// </summary>
    void EnsureResources()
    {
        if (_irradiance is not null) return;

        var ctx = _ctx;
        _invalidateProgram = ctx.Shaders.Compute(GiShaders.ProbeInvalidate, "gi probe invalidate",
        [
            (0, DescriptorType.StorageBuffer), (1, DescriptorType.UniformBuffer), (2, DescriptorType.StorageImage), (3,
                DescriptorType.CombinedImageSampler),
        ]);
        _invalidatePipeline = _ctx.Pipelines.Get(new ComputePipelineDesc(_invalidateProgram, "gi probe invalidate"));
        Variant(Rays, false, false);

        _irradiance = CreateAtlas(InternalFormat.Rgba16F, IrradianceTexels, "gi probe irradiance", TextureUse.TransferSrc);
        _distance = CreateAtlas(InternalFormat.Rg16F, DistanceTexels, "gi probe distance");

        // One per frame slot: the CPU writes the base heights of the frame being recorded while the one before may still read its own.
        _bases = new GpuTexture[_ctx.Device.Frames.Count];
        for (int i = 0; i < _bases.Length; i++)
        {
            _bases[i] = _ctx.CreateTexture(new TextureDesc(InternalFormat.R32F, Columns, Columns * Grids * (1 + Layers),
                Use: TextureUse.Storage | TextureUse.Sampled | TextureUse.TransferDst, Name: "gi probe bases"));
        }

        _rays = DeviceBuffer.Create(_ctx, (ulong)GridProbes * MaxRays * 16, BufferUse.Storage, "gi probe rays");
        _state = CreateClearedProbeBuffer("gi probe state");

        _lists = new BufferAllocation[_ctx.Device.Frames.Count];
        const BufferUsageFlags listUse = BufferUsageFlags.StorageBufferBit;
        for (int i = 0; i < _lists.Length; i++)
            _lists[i] = _ctx.Device.Allocator.CreateBuffer((ulong)GridProbes * 4, listUse, MemoryKind.Upload, "gi probe list");
    }

    /// <summary>
    /// Clears a new atlas before the first trace. Zero irradiance alpha keeps surfaces and bounces from reading an unplaced probe.
    /// </summary>
    GpuTexture CreateAtlas(InternalFormat format, int texels, string name, TextureUse extra = default)
    {
        int side = texels + 2;
        int rows = Grids * Columns * Layers;
        var use = TextureUse.Storage | TextureUse.Sampled | TextureUse.TransferDst | extra;

        // Keep the transition to GENERAL and the clear on the same list. An immediate clear would run before the frame submits the transition.
        var cmd = _ctx.Frame.PreFrame;
        var atlas = cmd.CreateTexture(new TextureDesc(format, Columns * side, rows * side, Use: use, Name: name));
        var clear = new ClearColorValue(0f, 0f, 0f, 0f);
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        _ctx.Device.Vk.CmdClearColorImage(cmd.Handle, _ctx.Device.NativeImage(atlas), ImageLayout.General, &clear, 1, &range);

        return atlas;
    }

    /// <summary>
    /// One zeroed vec4 per probe. State starts unplaced (w = 0 resets the first blend) and relocation starts at the grid position.
    /// </summary>
    DeviceBuffer CreateClearedProbeBuffer(string name)
    {
        var buffer = DeviceBuffer.Create(_ctx, (ulong)GridProbes * 16, BufferUse.Storage | BufferUse.TransferDst, name);
        _ctx.Frame.PreFrame.FillBuffer(buffer.Handle, 0, buffer.Size, 0);

        return buffer;
    }

    #endregion

    #region Probe lists

    /// <summary>
    /// This frame's share of the probes (every <paramref name="phases"/>-th from <paramref name="phase"/>) into the slot's list: the cascades',
    /// and the room grid's while it is placed. A cascade's probe the fog hides (<see cref="GiFogHide"/>) is listed only on every
    /// <see cref="HiddenPeriod"/>-th of its rounds, with <see cref="GiFogHide.SlowBit"/> set (the blend then uses the hysteresis of that many
    /// updates).
    /// </summary>
    void BuildList(int phases, int phase, FogVolumes? fog, Vector3 eye, bool scrolled)
    {
        bool hide = HiddenPeriod > 0 && fog is { CullActive: true };
        if (hide) _fogCache.Update(fog!, eye, scrolled, _grid, _baseHeights, c => (Grid[c].Spacing, Grid[c].SpacingY));
        else _fogCache.Invalidate();

        int hiddenPeriod = hide && !LightingFast ? HiddenPeriod : 0;
        int farPeriod = LightingFast ? 1 : FarPeriod;
        var list = new Span<uint>((void*)_lists![_slot].Mapped, GridProbes);
        Span<float> offsets = [_grid[1].X, _grid[1].Y, _grid[3].X, _grid[3].Y, _room[1].X, _room[1].Y];
        Listed = GiFogHide.List(list, phases, phase, (uint)(Updates / phases), hiddenPeriod, farPeriod, _fogCache.HiddenLayers,
            _roomPlaced ? offsets : offsets[..(Cascades * 2)]);
    }

    /// <summary>
    /// Logical specialization key for <see cref="Variant"/> trace shaders so executable metrics and diffs keep relocation and cloud variants apart.
    /// </summary>
    internal static string ProbeTraceSpecialization(bool relocate, bool clouds) =>
        $"relocate={(relocate ? 1 : 0)},clouds={(clouds ? 1 : 0)}";

    /// <summary>
    /// The trace and blend for <paramref name="rays"/> rays a probe (the workgroup size), from the relocated places (<paramref name="relocate"/>)
    /// and with the cloud shadows (<paramref name="clouds"/>), made on first use.
    /// </summary>
    (GpuProgram Trace, GpuProgram Blend, GpuComputePipeline TracePipeline, GpuComputePipeline BlendPipeline) Variant(int rays, bool relocate,
        bool clouds)
    {
        if (_variants.TryGetValue((rays, relocate, clouds), out var made)) return made;

        (uint, DescriptorType)[] set0 =
        [
            (0, DescriptorType.AccelerationStructureKhr), (1, DescriptorType.StorageBuffer), (2, DescriptorType.StorageBuffer), (3,
                DescriptorType.UniformBuffer),
            (4, DescriptorType.CombinedImageSampler), (5, DescriptorType.CombinedImageSampler), (6, DescriptorType.CombinedImageSampler),
            (7, DescriptorType.CombinedImageSampler), (8, DescriptorType.CombinedImageSampler), (9, DescriptorType.CombinedImageSampler),
            (10, DescriptorType.CombinedImageSampler), (11, DescriptorType.CombinedImageSampler), (12, DescriptorType.CombinedImageSampler),
            (13, DescriptorType.StorageBuffer), (14, DescriptorType.StorageBuffer), (18, DescriptorType.CombinedImageSampler),
            .. clouds ? new (uint, DescriptorType)[] { (15, DescriptorType.CombinedImageSampler), (16, DescriptorType.CombinedImageSampler) } : [],
        ];
        var trace = _ctx.Shaders.Compute(GiShaders.ProbeTrace(rays, relocate, clouds), "gi probe trace " + rays, set0, 0u,
            ProbeTraceSpecialization(relocate, clouds), GpuSetLayout.Bindless);
        var blend = _ctx.Shaders.Compute(GiShaders.ProbeBlend(rays), "gi probe blend " + rays,
        [
            (0, DescriptorType.StorageBuffer), (1, DescriptorType.StorageBuffer), (2, DescriptorType.UniformBuffer),
            (3, DescriptorType.StorageImage), (4, DescriptorType.StorageImage), (5, DescriptorType.CombinedImageSampler), (6,
                    DescriptorType.StorageBuffer),
        ]);
        return _variants[(rays, relocate, clouds)] = (trace, blend, _ctx.Pipelines.Get(new ComputePipelineDesc(trace, "gi probe trace " + rays)),
            _ctx.Pipelines.Get(new ComputePipelineDesc(blend, "gi probe blend " + rays)));
    }

    /// <summary>
    /// Tracks sudden sun/sky/lamp jumps and fast time acceleration across frames for <see cref="GiProbes"/> and <c>MetalProbeGi</c>: adapts probe
    /// per-update hysteresis, wakes sleeping/far probes during fast transitions, and signals when the radiance cache should drop stale history.
    /// </summary>
    internal struct LightingTracker
    {
        /// <summary>
        /// Last frame's sun light, light direction and environment ambient factor.
        /// </summary>
        Vector3 _lastSun, _lastDir;

        /// <summary>
        /// See <see cref="_lastSun"/>.
        /// </summary>
        float _lastEnv;

        /// <summary>
        /// Remaining fast-converge frames after a jump, and remaining frames of the initial fresh probe round.
        /// </summary>
        int _fastFrames, _probeResetFrames;

        /// <summary>
        /// Advances tracking for this frame's <paramref name="sunLight"/>, <paramref name="lightDir"/> (w = ambient environment factor) and optional
        /// <paramref name="lampsChanged"/> signal, returning the per-update probe hysteresis and setting <paramref name="fast"/> (probes wake at full
        /// cadence and radiance cache traces every frame) and <paramref name="resetCache"/> (radiance cache drops stale cells on the jump frame and
        /// again once a full probe round completes).
        /// </summary>
        public float Step(float baseHysteresis, int phases, Vector3 sunLight, Vector4 lightDir, out bool fast, out bool resetCache,
            bool lampsChanged = false)
        {
            var dir = new Vector3(lightDir.X, lightDir.Y, lightDir.Z);
            float env = lightDir.W;
            bool had = _lastDir.LengthSquared() > 0.5f;
            float sunScale = MathF.Max(MathF.Max(sunLight.Length(), _lastSun.Length()), 0.02f);
            float sunStep = had ? Vector3.Distance(sunLight, _lastSun) / sunScale : 0f;
            float dirStep = had ? 1f - MathF.Max(Vector3.Dot(dir, _lastDir), 0f) : 0f;
            float envScale = MathF.Max(MathF.Max(env, _lastEnv), 0.05f);
            float envStep = had ? MathF.Abs(env - _lastEnv) / envScale : 0f;
            (_lastSun, _lastDir, _lastEnv) = (sunLight, dir, env);

            bool jump = sunStep > 0.05f || dirStep > 0.002f || envStep > 0.05f || lampsChanged;
            int totalFast = Math.Max(phases * 4, GiCache.Ring + phases);
            if (jump)
            {
                _fastFrames = Math.Max(_fastFrames, totalFast);
                _probeResetFrames = phases;
            }

            resetCache = jump;
            if (_probeResetFrames > 0)
            {
                _probeResetFrames--;
                // Clear the cache again as the fresh probe round finishes so cells traced while other probe phases still held old light drop stale
                // bounce before settling.
                if (_probeResetFrames == 0) resetCache = true;
                _fastFrames = Math.Max(_fastFrames - 1, 0);
                fast = true;
                return 0f;
            }

            if (_fastFrames > 0)
            {
                int rounds = Math.Max(1, (totalFast - phases - _fastFrames) / phases + 1);
                _fastFrames--;
                fast = true;
                // Exact running average across the rounds following a fresh probe round (1/2, 2/3, 3/4, ...), retaining zero pre-jump irradiance.
                return MathF.Min(UpdateHysteresis(baseHysteresis, phases), (float)rounds / (rounds + 1));
            }

            fast = sunStep > 0.003f || dirStep > 0.00004f || envStep > 0.003f;
            float perFrame = fast ? MathF.Min(baseHysteresis, 0.88f) : baseHysteresis;
            return UpdateHysteresis(perFrame, phases);
        }
    }

    /// <summary>
    /// The hysteresis of one update, the same for every ray count. <see cref="Hysteresis"/> is the per-frame figure for 64 rays; the memory is
    /// that of <see cref="DefaultRays"/>, which needs a longer one for the same noise: an exponential average of independent samples has a variance
    /// of (1 - h) / (1 + h) of one sample's, and a sample of n rays has the variance of 64 / n times that of 64 rays, so (1 - h) / (1 + h) is
    /// scaled by n / 64. More rays thus lower the noise (64: half the variance) and keep the response.
    /// </summary>
    internal static float UpdateHysteresis(float perFrame, int phases)
    {
        float h = MathF.Pow(perFrame, phases);
        float k = (1 - h) / (1 + h) * DefaultRays / MaxRays;
        return (1 - k) / (1 + k);
    }

    /// <summary>
    /// Tracks sun/sky jumps and fast time acceleration for probe hysteresis and radiance-cache resets.
    /// </summary>
    LightingTracker _lighting;

    /// <summary>
    /// Whether the sun or sky lighting is changing rapidly (hour jump or time acceleration), so probes and <see cref="GiCache"/> converge cleanly.
    /// </summary>
    internal bool LightingFast { get; private set; }

    /// <summary>
    /// Whether <see cref="GiCache"/> should reset cached cell light this frame (on a lighting jump and once the fresh probe round finishes).
    /// </summary>
    internal bool ResetCache { get; private set; }

    /// <summary>
    /// The probe passes' uniform block, as the shaders' <c>Params</c> lays it out.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Constants
    {
        /// <summary>
        /// x 1, y this frame's phase, z the phases, w the hysteresis per update.
        /// </summary>
        public Vector4 Params;

        /// <summary>
        /// <see cref="_grid"/>: the cascades' grids.
        /// </summary>
        public Vector4 Grid0, Grid1, Grid2, Grid3;

        /// <summary>
        /// <see cref="_room"/>: the room grid.
        /// </summary>
        public Vector4 Room0, Room1;

        /// <summary>
        /// The frame's random rotation of the ray directions.
        /// </summary>
        public Matrix4x4 Rotation;

        /// <summary>
        /// The traced scene's origin (w: the updates so far), the sun's light, the lighting direction, the atmosphere's maps, the night ambient's
        /// shape, the objects' albedo (w: a ground colour map present), the rays' lengths (x the near cascade's and the room grid's, y the far
        /// cascade's) with the sleep and hidden periods, the lamps' grid and the far cascade's period (y).
        /// </summary>
        public Vector4 Origin, SunLight, LightDir, Maps, SkyShape, Albedo, RayLength, LightGrid, Extra;

        /// <summary>
        /// The clouds, their wind and the sun as the atmosphere publishes them, for a trace with the cloud shadows.
        /// </summary>
        public Vector4 Cloud, CloudWind, Sun;
    }

    #endregion

    #region Update

    /// <summary>
    /// Places the grids around <paramref name="eye"/> (bases from <paramref name="heights"/>) and records this frame's probe trace and blend against
    /// <paramref name="scene"/>'s structure, after its <see cref="GiScene.Update"/>.
    /// </summary>
    public void Update(GiScene scene, Vector3 eye, HeightSnapshot heights, WorldLamps? lamps = null, FogVolumes? fog = null,
        Vector3? interiorFocus = null)
    {
        if (scene.Top is null) return;

        EnsureResources();
        _slot = _ctx.Frame.Slot;
        if (Relocate) EnsureRelocation();

        var variant = Variant(Rays, Relocate, CloudShadows);
        int phases = Phases is 1 or 2 or 4 or 8 ? Phases : 4, phase = (int)(Updates % phases);
        var g = _ctx.Globals;
        var sunLight = Read<Vector3>(g, "uAtmoSunLight");
        var lightDir = Read<Vector4>(g, "uAtmoLight");
        float updateHysteresis = _lighting.Step(Hysteresis, phases, sunLight, lightDir, out bool fast, out bool resetCache,
            lamps?.LightingChanged ?? false);
        (LightingFast, ResetCache) = (fast, resetCache);

        bool moved = PlaceGrids(eye, heights, interiorFocus);
        BuildList(phases, phase, fog, eye, moved);
        int listed = Listed;
        var bases = _bases![_slot];
        _ctx.Uploads.Write(bases, 0, 0, new PixelRect(0, 0, Columns, Columns * Grids), MemoryMarshal.AsBytes(_baseHeights.AsSpan()));

        var block = WriteConstants(scene, g, phases, phase, sunLight, lightDir, updateHysteresis, lamps, out var ground);

        var cmd = BeginProbePasses();
        var trace = GiDiagnostics.Begin(_ctx, cmd);
        if (moved) Invalidate(cmd, block, bases);
        if (Relocate) PublishOffsets(cmd, bases, block);
        Trace(cmd, scene, variant.Trace, variant.TracePipeline, block, ground, lamps, listed);
        cmd.Barrier(ComputeAfterCompute);
        GiDiagnostics.End(_ctx, trace, GiDiag.GpuProbesTrace, cmd);

        // Two segments, so that the pass meter (StageClock.Sub) times the trace and the blend apart.
        cmd.EndLabel();
        _ctx.EndNative(cmd);
        StageClock.Sub("gi trace");
        cmd = (CommandList)_ctx.BeginNative("gi blend");
        cmd.BeginLabel("gi blend");
        var blend = GiDiagnostics.Begin(_ctx, cmd);
        if (Relocate) RelocateListed(cmd, bases, block, listed);
        Blend(cmd, variant.Blend, variant.BlendPipeline, block, bases, listed);
        cmd.Barrier(ComputeAfterCompute);
        GiDiagnostics.End(_ctx, blend, GiDiag.GpuProbesBlend, cmd);
        cmd.EndLabel();
        _ctx.EndNative(cmd);
        _updated = true;
        Updates++;
    }

    /// <summary>
    /// This frame's update, for a later pass of the frame that shades ray hits the way the trace does (<see cref="GiCache"/>); false before the
    /// first update.
    /// </summary>
    internal bool HitInputs(DescriptorImageInfo* images, out Constants constants)
    {
        constants = _lastConstants;
        if (!_updated) return false;

        HitImages(images, GroundTexture(_ctx.Globals), _lastLamps);
        return true;
    }

    /// <summary>
    /// The ground colour map GI hits read: the colour-map-tinted ground (<c>uGiGround</c>) when published, else <c>uWeatherGround</c>.
    /// </summary>
    internal static SampledTexture GroundTexture(FrameGlobals g) =>
        g.Texture("uGiGround")?.Invoke() is { IsNull: false } tinted ? tinted : g.Texture("uWeatherGround")?.Invoke() ?? default;

    /// <summary>
    /// Places each cascade's grid around <paramref name="eye"/> and the room grid around <paramref name="interiorFocus"/> when set, and samples the
    /// bases of the columns that scrolled in. True when any grid moved or took new bases.
    /// </summary>
    bool PlaceGrids(Vector3 eye, HeightSnapshot heights, Vector3? interiorFocus)
    {
        // The bases only change when a grid scrolls or the terrain's fine window is swapped.
        bool sameHeights = ReferenceEquals(_placedHeights, heights.Fine);
        bool moved = false;
        for (int c = 0; c < Cascades; c++) moved |= PlaceGrid(c, eye, heights, sameHeights, _grid.AsSpan(c * 2, 2));

        moved |= PlaceRoomGrid(interiorFocus, heights, sameHeights);
        _placedHeights = heights.Fine;
        return moved;
    }

    /// <summary>
    /// The room grid around <paramref name="focus"/>, its bases raised to the storey below the focus; none placed without a focus: the shaders
    /// then read no room grid (spacing 0) and its tiles keep their light, so placed again where it was its probes go on from it. True when it moved
    /// or took new bases.
    /// </summary>
    bool PlaceRoomGrid(Vector3? focus, HeightSnapshot heights, bool sameHeights)
    {
        _roomPlaced = focus.HasValue;
        if (focus is not { } at)
        {
            _room[0] = _room[1] = default;
            _basesPlaced[RoomGrid] = false;
            return false;
        }

        // The bases follow the storey: sampled again when it changes, and when the grid is placed again (the heights may have changed meanwhile).
        int level = (int)MathF.Floor(at.Y / 96);
        if (level != _roomLevel) _basesPlaced[RoomGrid] = false;

        _roomLevel = level;
        return PlaceGrid(RoomGrid, at, heights, sameHeights, _room);
    }

    /// <summary>
    /// Grid <paramref name="c"/> around <paramref name="centre"/>: its two vectors into <paramref name="vectors"/>, and the bases of the columns
    /// that scrolled in. True when it moved or took new bases.
    /// </summary>
    bool PlaceGrid(int c, Vector3 centre, HeightSnapshot heights, bool sameHeights, Span<Vector4> vectors)
    {
        var (s, sy, _) = Grid[c];
        int ox = (int)MathF.Floor(centre.X / s) - Columns / 2, oz = (int)MathF.Floor(centre.Z / s) - Columns / 2;
        vectors[0] = new Vector4(ox * s, oz * s, s, sy);
        vectors[1] = new Vector4(Mod(ox, Columns), Mod(oz, Columns), 2 * s, Relocate ? 1 : 0);
        if (_basesPlaced[c] && _placed[c] == (ox, oz) && sameHeights) return false;

        // A column that stays in the window keeps its tile (toroidal) and its height (the snapshot is immutable): only the columns that scrolled
        // in are sampled.
        var (oldX, oldZ) = _placed[c];
        bool keep = sameHeights && _basesPlaced[c];
        _placed[c] = (ox, oz);
        _basesPlaced[c] = true;
        SampleBases(heights, c, s, ox, oz, keep, oldX, oldZ);
        return true;
    }

    /// <summary>
    /// The bases of grid <paramref name="c"/>'s columns at grid origin (<paramref name="ox"/>, <paramref name="oz"/>); with
    /// <paramref name="keep"/> the columns also in the old window (<paramref name="oldX"/>, <paramref name="oldZ"/>) are left as they are.
    /// </summary>
    void SampleBases(HeightSnapshot heights, int c, float s, int ox, int oz, bool keep, int oldX, int oldZ)
    {
        for (int k = 0; k < Columns; k++)
        {
            for (int i = 0; i < Columns; i++)
            {
                if (keep && (uint)(ox + i - oldX) < Columns && (uint)(oz + k - oldZ) < Columns) continue;
                float x = (ox + i) * s, z = (oz + k) * s;

                // The lowest ground under the column's cell, so that the bottom probe stands above it all.
                float h = heights.HeightAt(x, z);
                h = MathF.Min(h, MathF.Min(heights.HeightAt(x + s * 0.4f, z), heights.HeightAt(x - s * 0.4f, z)));
                h = MathF.Min(h, MathF.Min(heights.HeightAt(x, z + s * 0.4f), heights.HeightAt(x, z - s * 0.4f)));
                if (c == RoomGrid) h = MathF.Max(h, (_roomLevel - 1) * 96);
                _baseHeights[(c * Columns + Mod(oz + k, Columns)) * Columns + Mod(ox + i, Columns)] = h;
            }
        }
    }

    /// <summary>
    /// This update's constants (grids, rotation, the sky's light and maps, the lamps' grid, the clouds) in the frame's constant ring, kept for
    /// <see cref="HitInputs"/>; <paramref name="ground"/> is the weather's ground map (null when there is none).
    /// </summary>
    Transient WriteConstants(GiScene scene, FrameGlobals g, int phases, int phase, Vector3 sunLight, Vector4 lightDir, float updateHysteresis,
        WorldLamps? lamps, out SampledTexture ground)
    {
        var constants = new Constants
        {
            // The hysteresis per update, so that a probe settles in as many frames whatever the phases.
            Params = new Vector4(1, phase, phases, updateHysteresis),
            Grid0 = _grid[0],
            Grid1 = _grid[1],
            Grid2 = _grid[2],
            Grid3 = _grid[3],
            Room0 = _room[0],
            Room1 = _room[1],
            Rotation = RandomRotation(),
            Origin = new Vector4(scene.Origin, Updates),
            SunLight = new Vector4(sunLight, BounceIntensity),
            LightDir = lightDir,
            Maps = Read<Vector4>(g, "uAtmoMaps"),
            SkyShape = Read<Vector4>(g, "uAtmoAmbientShape"),
            RayLength = new Vector4(Grid[0].RayLength, Grid[1].RayLength, LightingFast ? 0 : SleepPeriod, LightingFast ? 0 : HiddenPeriod),
            LightGrid = lamps?.Grid ?? default,
            Extra = new Vector4(0, LightingFast ? 1 : (FarPeriod > 1 ? FarPeriod : 1), BounceSaturation, LightPower),
            Cloud = Read<Vector4>(g, "uAtmoCloud"),
            CloudWind = Read<Vector4>(g, "uAtmoCloudWind"),
            Sun = Read<Vector4>(g, "uAtmoSun"),
        };
        ground = GroundTexture(g);
        constants.Albedo = new Vector4(ObjectAlbedo, ground.IsNull ? 0 : 1);
        (_lastConstants, _lastLamps) = (constants, lamps);
        return _ctx.Frame.Constants.Write<Constants>(new ReadOnlySpan<Constants>(&constants, 1), 256);
    }

    /// <summary>
    /// Opens the probe passes' segment after a full barrier. With the pass meter the full barrier that starts the probe passes is timed apart
    /// (it waits for the top level's build).
    /// </summary>
    CommandList BeginProbePasses()
    {
        var cmd = (CommandList)_ctx.BeginNative("gi probes");
        cmd.BeginLabel("gi probes");
        var barrier = GiDiagnostics.Begin(_ctx, cmd);
        cmd.Barrier(BarrierBatch.Full);
        GiDiagnostics.End(_ctx, barrier, GiDiag.GpuProbesBarrier, cmd);
        if (StageClock.OnClose is not null)
        {
            cmd.EndLabel();
            _ctx.EndNative(cmd);
            StageClock.Sub("gi probes barrier");
            cmd = (CommandList)_ctx.BeginNative("gi probes");
            cmd.BeginLabel("gi probes");
        }

        return cmd;
    }

    /// <summary>
    /// The tiles whose probe moved hold another place's light until their update: hide them (GiShaders.ProbeInvalidate).
    /// </summary>
    void Invalidate(CommandList cmd, Transient block, GpuTexture bases)
    {
        var stateInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_state!.Handle.Index), 0, _state.Size);
        var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(block.Handle.Index), block.Offset, (ulong)sizeof(Constants));
        var images = stackalloc DescriptorImageInfo[2];
        images[0] = new DescriptorImageInfo(default, _ctx.Device.ViewAt(_irradiance!.View().Index), ImageLayout.General);
        images[1] = new DescriptorImageInfo(_ctx.Device.SamplerAt(_nearest.Index), _ctx.Device.ViewAt(bases.View().Index), ImageLayout.General);
        var writes = stackalloc WriteDescriptorSet[4];
        writes[0] = Buffer(0, DescriptorType.StorageBuffer, &stateInfo);
        writes[1] = Buffer(1, DescriptorType.UniformBuffer, &uniform);
        writes[2] = Storage(2, &images[0]);
        writes[3] = Sampled(3, &images[1]);
        cmd.BindPipeline(_invalidatePipeline);
        cmd.PushDescriptors(_invalidateProgram, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 4), GpuBindPoint.Compute);
        cmd.Dispatch((uint)(GridProbes / 64));
        cmd.Barrier(ComputeAfterCompute);
    }

    /// <summary>
    /// The trace of the listed probes' rays against the scene's structure: the probes' textures, the sky's maps, the ground and the lamps (and the
    /// cloud maps with <see cref="CloudShadows"/>), the objects' diffuse maps through the bindless table. Keeps what it bound for
    /// <see cref="TraceReflections"/>.
    /// </summary>
    void Trace(CommandList cmd, GiScene scene, GpuProgram program, GpuComputePipeline pipeline, Transient block, SampledTexture ground,
        WorldLamps? lamps, int listed)
    {
        var top = scene.Top!.Handle;
        var asWrite = AccelerationWrite(&top);
        var records = new DescriptorBufferInfo(_ctx.Device.BufferAt(scene.Records.Buffer.Index), scene.Records.Offset, scene.Records.Size);
        var rayInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_rays!.Handle.Index), 0, _rays.Size);
        var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(block.Handle.Index), block.Offset, (ulong)sizeof(Constants));
        var images = stackalloc DescriptorImageInfo[11];
        HitImages(images, ground, lamps);
        for (int i = 0; i < _traceImages.Length; i++) _traceImages[i] = images[i];
        (_traceConstants, _traceFrame) = (uniform, _ctx.Frame.Number);
        var stateInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_state!.Handle.Index), 0, _state.Size);
        var listInfo = new DescriptorBufferInfo(_lists![_slot].Buffer, 0, (ulong)Math.Max(listed, 1) * 4);

        var writes = stackalloc WriteDescriptorSet[18];
        writes[0] = Acceleration(0, &asWrite);
        writes[1] = Buffer(1, DescriptorType.StorageBuffer, &records);
        writes[2] = Buffer(2, DescriptorType.StorageBuffer, &rayInfo);
        writes[3] = Buffer(3, DescriptorType.UniformBuffer, &uniform);
        for (int i = 0; i < 9; i++) writes[4 + i] = Sampled((uint)(4 + i), &images[i]);
        writes[13] = Buffer(13, DescriptorType.StorageBuffer, &stateInfo);
        writes[14] = Buffer(14, DescriptorType.StorageBuffer, &listInfo);
        var tiles = TileImage;
        writes[15] = Sampled(18, &tiles);
        int count = 16;
        if (CloudShadows)
        {
            for (int i = 0; i < 2; i++) writes[count++] = Sampled((uint)(15 + i), &images[9 + i]);
        }

        cmd.BindPipeline(pipeline);
        cmd.PushDescriptors(program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, count), GpuBindPoint.Compute);

        // Set 1: the bindless table, for the objects' diffuse maps at the hits.
        cmd.BindBindlessTable(program, 1, GpuBindPoint.Compute);
        if (listed > 0) cmd.Dispatch((uint)listed);
    }

    /// <summary>
    /// The samplers a hit shader reads, its bindings 4 to 12, then the cloud maps for bindings 15 and 16 (a trace's or <see cref="GiCache"/>'s);
    /// sets <see cref="TileImage"/>.
    /// </summary>
    void HitImages(DescriptorImageInfo* images, SampledTexture ground, WorldLamps? lamps)
    {
        var g = _ctx.Globals;
        images[0] = SampledImage(_linear, _irradiance!);
        images[1] = SampledImage(_linear, _distance!);
        images[2] = SampledImage(_nearest, _bases![_slot]);
        images[3] = Image(g, "uAtmoIrradiance", cube: true);
        images[4] = Image(g, "uAtmoAmbientMap", cube: false);
        images[5] = ground.IsNull ? images[2] : new DescriptorImageInfo(_ctx.Device.SamplerAt(ground.Sampler.Index),
            _ctx.Device.ViewAt(ground.View.Index), ImageLayout.General);

        // The lamps' textures (a stand-in while there are none: the shader reads them only when LightGrid.w is set).
        if (lamps is not null)
        {
            var (lampCells, lampIndex, lampData) = lamps.Current;
            images[6] = SampledImage(lamps.NearestSampler, lampCells);
            images[7] = SampledImage(lamps.NearestSampler, lampIndex);
            images[8] = SampledImage(lamps.NearestSampler, lampData);
        }
        else images[6] = images[7] = images[8] = images[2];

        TileImage = lamps is null ? images[2] : SampledImage(lamps.NearestSampler, lamps.TilesTexture);
        if (!CloudShadows) return;

        images[9] = Image(g, "uAtmoClouds", cube: false);
        images[10] = Image(g, "uAtmoCloudsTile", cube: false);
    }

    /// <summary>
    /// The blend of the listed probes' rays into their irradiance and distance tiles.
    /// </summary>
    void Blend(CommandList cmd, GpuProgram program, GpuComputePipeline pipeline, Transient block, GpuTexture bases, int listed)
    {
        var rayInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_rays!.Handle.Index), 0, _rays.Size);
        var stateInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_state!.Handle.Index), 0, _state.Size);
        var listInfo = new DescriptorBufferInfo(_lists![_slot].Buffer, 0, (ulong)Math.Max(listed, 1) * 4);
        var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(block.Handle.Index), block.Offset, (ulong)sizeof(Constants));
        var images = stackalloc DescriptorImageInfo[3];
        images[0] = new DescriptorImageInfo(default, _ctx.Device.ViewAt(_irradiance!.View().Index), ImageLayout.General);
        images[1] = new DescriptorImageInfo(default, _ctx.Device.ViewAt(_distance!.View().Index), ImageLayout.General);
        images[2] = new DescriptorImageInfo(_ctx.Device.SamplerAt(_nearest.Index), _ctx.Device.ViewAt(bases.View().Index), ImageLayout.General);
        var writes = stackalloc WriteDescriptorSet[7];
        writes[0] = Buffer(0, DescriptorType.StorageBuffer, &rayInfo);
        writes[1] = Buffer(1, DescriptorType.StorageBuffer, &stateInfo);
        writes[2] = Buffer(2, DescriptorType.UniformBuffer, &uniform);
        writes[3] = Storage(3, &images[0]);
        writes[4] = Storage(4, &images[1]);
        writes[5] = Sampled(5, &images[2]);
        writes[6] = Buffer(6, DescriptorType.StorageBuffer, &listInfo);
        cmd.BindPipeline(pipeline);
        cmd.PushDescriptors(program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 7), GpuBindPoint.Compute);
        if (listed > 0) cmd.Dispatch((uint)listed);
    }

    #endregion

    #region Relocation

    /// <summary>
    /// The probes' offsets from their grid places by tile (docs/render-gi.md "Probe relocation"), made on first use.
    /// </summary>
    DeviceBuffer? _offsets;

    /// <summary>
    /// The pass that lists the offsets for the shaders (<see cref="GiShaders.ProbeOffsetPublish"/>), made with <see cref="_offsets"/>.
    /// </summary>
    GpuProgram _publishProgram;

    /// <summary>
    /// The pipeline of <see cref="_publishProgram"/>.
    /// </summary>
    GpuComputePipeline _publishPipeline;

    /// <summary>
    /// The relocation passes (<see cref="GiShaders.ProbeRelocate"/>) by rays per probe, made on first use.
    /// </summary>
    readonly Dictionary<int, (GpuProgram Program, GpuComputePipeline Pipeline)> _relocators = [];

    /// <summary>
    /// The offsets buffer (zero: every probe at its grid place) and the publish pass, on the first frame relocation runs.
    /// </summary>
    void EnsureRelocation()
    {
        if (_offsets is not null) return;

        _offsets = CreateClearedProbeBuffer("gi probe offsets");

        _publishProgram = _ctx.Shaders.Compute(GiShaders.ProbeOffsetPublish, "gi probe offset publish",
        [
            (0, DescriptorType.StorageBuffer), (1, DescriptorType.UniformBuffer), (2, DescriptorType.StorageImage), (3, DescriptorType.StorageBuffer),
        ]);
        _publishPipeline = _ctx.Pipelines.Get(new ComputePipelineDesc(_publishProgram, "gi probe offset publish"));
    }

    /// <summary>
    /// This frame's offsets into the frame slot's <c>uGiBase</c> rows, before anything reads them (<see cref="GiShaders.ProbeOffsetPublish"/>).
    /// </summary>
    void PublishOffsets(CommandList cmd, GpuTexture slotBases, Transient block)
    {
        var stateInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_state!.Handle.Index), 0, _state.Size);
        var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(block.Handle.Index), block.Offset, (ulong)sizeof(Constants));
        var image = new DescriptorImageInfo(default, _ctx.Device.ViewAt(slotBases.View().Index), ImageLayout.General);
        var offsetInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_offsets!.Handle.Index), 0, _offsets.Size);
        var writes = stackalloc WriteDescriptorSet[4];
        writes[0] = Buffer(0, DescriptorType.StorageBuffer, &stateInfo);
        writes[1] = Buffer(1, DescriptorType.UniformBuffer, &uniform);
        writes[2] = Storage(2, &image);
        writes[3] = Buffer(3, DescriptorType.StorageBuffer, &offsetInfo);
        cmd.BindPipeline(_publishPipeline);
        cmd.PushDescriptors(_publishProgram, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 4), GpuBindPoint.Compute);
        cmd.Dispatch((uint)(GridProbes / 64));
        cmd.Barrier(ComputeAfterCompute);
    }

    /// <summary>
    /// This frame's rays move this frame's probes (<see cref="GiShaders.ProbeRelocate"/>), for the next frame's places. Before the blend: it reads
    /// the states the trace read.
    /// </summary>
    void RelocateListed(CommandList cmd, GpuTexture slotBases, Transient block, int listed)
    {
        if (listed <= 0) return;

        var (program, pipeline) = Relocator(Rays);
        var rayInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_rays!.Handle.Index), 0, _rays.Size);
        var stateInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_state!.Handle.Index), 0, _state.Size);
        var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(block.Handle.Index), block.Offset, (ulong)sizeof(Constants));
        var image = new DescriptorImageInfo(_ctx.Device.SamplerAt(_nearest.Index), _ctx.Device.ViewAt(slotBases.View().Index), ImageLayout.General);
        var listInfo = new DescriptorBufferInfo(_lists![_slot].Buffer, 0, (ulong)listed * 4);
        var offsetInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_offsets!.Handle.Index), 0, _offsets.Size);
        var writes = stackalloc WriteDescriptorSet[6];
        writes[0] = Buffer(0, DescriptorType.StorageBuffer, &rayInfo);
        writes[1] = Buffer(1, DescriptorType.StorageBuffer, &stateInfo);
        writes[2] = Buffer(2, DescriptorType.UniformBuffer, &uniform);
        writes[3] = Sampled(3, &image);
        writes[4] = Buffer(4, DescriptorType.StorageBuffer, &listInfo);
        writes[5] = Buffer(5, DescriptorType.StorageBuffer, &offsetInfo);
        cmd.BindPipeline(pipeline);
        cmd.PushDescriptors(program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 6), GpuBindPoint.Compute);
        cmd.Dispatch((uint)listed);
    }

    /// <summary>
    /// The relocation pass for <paramref name="rays"/> rays a probe, made on first use.
    /// </summary>
    (GpuProgram Program, GpuComputePipeline Pipeline) Relocator(int rays)
    {
        if (_relocators.TryGetValue(rays, out var made)) return made;

        var program = _ctx.Shaders.Compute(GiShaders.ProbeRelocate(rays), "gi probe relocate " + rays,
        [
            (0, DescriptorType.StorageBuffer), (1, DescriptorType.StorageBuffer), (2, DescriptorType.UniformBuffer),
            (3, DescriptorType.CombinedImageSampler), (4, DescriptorType.StorageBuffer), (5, DescriptorType.StorageBuffer),
        ]);
        return _relocators[rays] = (program, _ctx.Pipelines.Get(new ComputePipelineDesc(program, "gi probe relocate " + rays)));
    }

    #endregion

    #region Reflections

    /// <summary>
    /// What this frame's probe trace bound (samplers 4..12) for the reflections' rays.
    /// </summary>
    readonly DescriptorImageInfo[] _traceImages = new DescriptorImageInfo[9];

    /// <summary>
    /// The constants this frame's probe trace bound, for the reflections' rays.
    /// </summary>
    DescriptorBufferInfo _traceConstants;

    /// <summary>
    /// The frame of the last probe trace: the probes may not update every frame.
    /// </summary>
    long _traceFrame = -1;

    /// <summary>
    /// The reflections' program (<see cref="GiShaders.Reflect"/>), made on first use.
    /// </summary>
    GpuProgram? _reflectProgram;

    /// <summary>
    /// The pipeline of <see cref="_reflectProgram"/>.
    /// </summary>
    GpuComputePipeline _reflectPipeline;

    /// <summary>
    /// What <see cref="TraceReflections"/> reads of the post chain's frame: the march's texels, the surfaces, the depth and their camera.
    /// </summary>
    public readonly record struct ReflectionFrame(GpuTexture Hit, GpuTexture Surface, GpuTexture Depth, Vector3 Eye, Vector3 Right, Vector3 Up,
        Vector3 Back, Vector2 Tan, Vector2 Planes, int Width, int Height, int Divisor);

    /// <summary>
    /// The reflections' camera block (binding 15), as <see cref="GiShaders.Reflect"/> lays it out.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct ReflectionCamera
    {
        /// <summary>
        /// The eye and the camera's axes; the tangents and the depth's planes; the hit target's size and the divisor.
        /// </summary>
        public Vector4 Eye, Right, Up, Back, View, Sizes;
    }

    /// <summary>
    /// The reflections' rays (<see cref="GiShaders.Reflect"/>) into <paramref name="frame"/>'s hit texels, recorded into the post chain's open
    /// segment. Nothing when no probe trace ran this frame: the march's result stands.
    /// </summary>
    public void TraceReflections(CommandList cmd, GiScene scene, in ReflectionFrame frame)
    {
        if (scene.Top is null || _traceFrame != _ctx.Frame.Number) return;

        if (_reflectProgram is null)
        {
            _reflectProgram = _ctx.Shaders.Compute(GiShaders.Reflect, "gi reflect", ReflectBindings(), GpuSetLayout.Bindless);
            _reflectPipeline = _ctx.Pipelines.Get(new ComputePipelineDesc(_reflectProgram.Value, "gi reflect"));
        }

        var cameraInfo = WriteReflectionCamera(frame);
        var top = scene.Top.Handle;
        var asWrite = AccelerationWrite(&top);
        var records = new DescriptorBufferInfo(_ctx.Device.BufferAt(scene.Records.Buffer.Index), scene.Records.Offset, scene.Records.Size);
        var constants = _traceConstants;
        var hit = new DescriptorImageInfo(default, _ctx.Device.ViewAt(frame.Hit.View().Index), ImageLayout.General);
        var images = stackalloc DescriptorImageInfo[11];
        for (int i = 0; i < _traceImages.Length; i++) images[i] = _traceImages[i];
        images[9] = SampledImage(_nearest, frame.Surface);
        images[10] = SampledImage(_nearest, frame.Depth);
        var tiles = TileImage;

        var writes = stackalloc WriteDescriptorSet[17];
        writes[16] = Sampled(18, &tiles);
        writes[0] = Acceleration(0, &asWrite);
        writes[1] = Buffer(1, DescriptorType.StorageBuffer, &records);
        writes[2] = Storage(2, &hit);
        writes[3] = Buffer(3, DescriptorType.UniformBuffer, &constants);
        for (int i = 0; i < 11; i++) writes[4 + i] = Sampled((uint)(4 + i), &images[i]);
        writes[15] = Buffer(15, DescriptorType.UniformBuffer, &cameraInfo);

        cmd.BeginLabel("gi reflect");
        cmd.Barrier(BarrierBatch.Full);
        cmd.BindPipeline(_reflectPipeline);
        cmd.PushDescriptors(_reflectProgram.Value, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 17), GpuBindPoint.Compute);
        cmd.BindBindlessTable(_reflectProgram.Value, 1, GpuBindPoint.Compute);
        cmd.Dispatch((uint)((frame.Hit.Desc.Width + 7) / 8), (uint)((frame.Hit.Desc.Height + 7) / 8));
        cmd.Barrier(BarrierBatch.Full);
        cmd.EndLabel();
    }

    #endregion

    #region Characters' light

    /// <summary>
    /// The characters' light's programs (made on first use): the surfels' gather, the spread over the vertices, the pixels' lookup.
    /// </summary>
    GpuProgram? _surfelGather;

    /// <summary>
    /// The spread's and the lookup's programs, made with <see cref="_surfelGather"/>.
    /// </summary>
    GpuProgram _lightExpand, _lightPixels;

    /// <summary>
    /// The three programs' pipelines.
    /// </summary>
    GpuComputePipeline _surfelGatherPipeline, _lightExpandPipeline, _lightPixelsPipeline;

    /// <summary>
    /// The characters' gathered light (docs/render-gi.md "Characters"): this frame's due surfels gathered (<see cref="CharacterLightShaders.Gather"/>)
    /// and spread over their parts' traced vertices (<see cref="CharacterLightShaders.Expand"/>), then each character pixel's light read at the
    /// traced triangle under it into <paramref name="frame"/>'s hit target (<see cref="CharacterLightShaders.Pixels"/>). False when no probe trace
    /// ran this frame (its constants and images are this frame's): nothing is written. <paramref name="screenContact"/>: GTAO draws the contact
    /// between a character's pieces (<see cref="CharacterLightShaders.ContactStart"/>).
    /// </summary>
    public bool TraceCharacterLight(CommandList cmd, GiScene scene, in ReflectionFrame frame, bool screenContact)
    {
        if (scene.Top is null || _traceFrame != _ctx.Frame.Number) return false;

        MakeLightPrograms();
        cmd.BeginLabel("gi character light");
        cmd.Barrier(BarrierBatch.Full);
        if (scene.People is { } people && people.LightCounts.Slots > 0)
        {
            GatherSurfels(cmd, scene, people, screenContact);
            cmd.Barrier(BarrierBatch.Full);
            ExpandLight(cmd, people);
            cmd.Barrier(BarrierBatch.Full);
        }
        LightPixels(cmd, scene, frame);
        cmd.Barrier(BarrierBatch.Full);
        cmd.EndLabel();
        return true;
    }

    /// <summary>
    /// The three programs and their pipelines (first use).
    /// </summary>
    void MakeLightPrograms()
    {
        if (_surfelGather is not null) return;

        (uint, DescriptorType)[] gatherBindings =
        [
            (0, DescriptorType.AccelerationStructureKhr), (1, DescriptorType.StorageBuffer), (3, DescriptorType.UniformBuffer),
            (4, DescriptorType.CombinedImageSampler), (5, DescriptorType.CombinedImageSampler), (6, DescriptorType.CombinedImageSampler),
            (7, DescriptorType.CombinedImageSampler), (8, DescriptorType.CombinedImageSampler), (9, DescriptorType.CombinedImageSampler),
            (10, DescriptorType.CombinedImageSampler), (11, DescriptorType.CombinedImageSampler), (12, DescriptorType.CombinedImageSampler),
            (18, DescriptorType.CombinedImageSampler),
            (19, DescriptorType.StorageBuffer), (20, DescriptorType.StorageBuffer), (21, DescriptorType.StorageBuffer),
            (22, DescriptorType.StorageBuffer),
        ];
        bool subgroup32 = _ctx.Device.HasWave32Subgroups;
        _surfelGather = _ctx.Shaders.Compute(CharacterLightShaders.GatherFor(subgroup32), "gi character surfels", gatherBindings,
            subgroup32 ? 32u : 0u, GpuSetLayout.Bindless);
        _surfelGatherPipeline = _ctx.Pipelines.Get(new ComputePipelineDesc(_surfelGather.Value, "gi character surfels"));
        _lightExpand = _ctx.Shaders.Compute(CharacterLightShaders.Expand, "gi character light spread", [(0, DescriptorType.StorageBuffer)]);
        _lightExpandPipeline = _ctx.Pipelines.Get(new ComputePipelineDesc(_lightExpand, "gi character light spread"));
        _lightPixels = _ctx.Shaders.Compute(CharacterLightShaders.Pixels, "gi character light pixels", ReflectBindings(), GpuSetLayout.Bindless);
        _lightPixelsPipeline = _ctx.Pipelines.Get(new ComputePipelineDesc(_lightPixels, "gi character light pixels"));
    }

    /// <summary>
    /// The due surfels' gather: the scene, the trace's constants and images, the lamps' tiles, this frame's palettes and morphs and the jobs.
    /// </summary>
    void GatherSurfels(CommandList cmd, GiScene scene, TracedCharacters people, bool screenContact)
    {
        var program = _surfelGather!.Value;
        var jobs = _ctx.Frame.Constants.Write<CharacterLightShaders.GatherJob>(people.GatherJobs, 256);
        var (bones, morphs, bulgeDeltas) = people.Palettes;
        var top = scene.Top!.Handle;
        var asWrite = AccelerationWrite(&top);
        var records = new DescriptorBufferInfo(_ctx.Device.BufferAt(scene.Records.Buffer.Index), scene.Records.Offset, scene.Records.Size);
        var constants = _traceConstants;
        var images = stackalloc DescriptorImageInfo[9];
        for (int i = 0; i < _traceImages.Length; i++) images[i] = _traceImages[i];
        var tiles = TileImage;
        var buffers = stackalloc DescriptorBufferInfo[4];
        buffers[0] = new DescriptorBufferInfo(_ctx.Device.BufferAt(bones.Buffer.Index), bones.Offset, bones.Size);
        buffers[1] = new DescriptorBufferInfo(_ctx.Device.BufferAt(morphs.Buffer.Index), morphs.Offset, morphs.Size);
        buffers[2] = new DescriptorBufferInfo(_ctx.Device.BufferAt(jobs.Handle.Index), jobs.Offset,
            (ulong)(people.GatherJobs.Length * sizeof(CharacterLightShaders.GatherJob)));
        buffers[3] = new DescriptorBufferInfo(_ctx.Device.BufferAt(bulgeDeltas.Buffer.Index), bulgeDeltas.Offset, bulgeDeltas.Size);

        var writes = stackalloc WriteDescriptorSet[17];
        writes[0] = Acceleration(0, &asWrite);
        writes[1] = Buffer(1, DescriptorType.StorageBuffer, &records);
        writes[2] = Buffer(3, DescriptorType.UniformBuffer, &constants);
        for (int i = 0; i < 9; i++) writes[3 + i] = Sampled((uint)(4 + i), &images[i]);
        writes[12] = Sampled(18, &tiles);
        for (int i = 0; i < 4; i++) writes[13 + i] = Buffer((uint)(19 + i), DescriptorType.StorageBuffer, &buffers[i]);

        float fill = CharacterLightShaders.FillFor(InteriorEnabled, InteriorGain);
        var push = new CharacterLightShaders.GatherPush
        {
            Jobs = (uint)people.GatherJobs.Length, Total = (uint)people.LightCounts.Slots, Fill = fill, Contact = screenContact ? 1u : 0u,
        };
        var (x, y) = CharacterLightShaders.GatherGroups(people.LightCounts.Slots);
        cmd.BindPipeline(_surfelGatherPipeline);
        cmd.PushDescriptors(program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 17), GpuBindPoint.Compute);
        cmd.BindBindlessTable(program, 1, GpuBindPoint.Compute);
        cmd.PushConstants(program, GpuStage.Compute, in push);
        cmd.Dispatch(x, y);
    }

    /// <summary>
    /// The gathered light spread over the parts' traced vertices.
    /// </summary>
    void ExpandLight(CommandList cmd, TracedCharacters people)
    {
        var jobs = _ctx.Frame.Constants.Write<CharacterLightShaders.ExpandJob>(people.ExpandJobs, 256);
        var info = new DescriptorBufferInfo(_ctx.Device.BufferAt(jobs.Handle.Index), jobs.Offset,
            (ulong)(people.ExpandJobs.Length * sizeof(CharacterLightShaders.ExpandJob)));
        var write = Buffer(0, DescriptorType.StorageBuffer, &info);
        int total = people.LightCounts.Vertices;
        var push = new CharacterLightShaders.ExpandPush { Jobs = (uint)people.ExpandJobs.Length, Total = (uint)total };
        cmd.BindPipeline(_lightExpandPipeline);
        cmd.PushDescriptors(_lightExpand, 0, new ReadOnlySpan<WriteDescriptorSet>(&write, 1), GpuBindPoint.Compute);
        cmd.PushConstants(_lightExpand, GpuStage.Compute, in push);
        cmd.Dispatch((uint)((total + 63) / 64));
    }

    /// <summary>
    /// Each character pixel's light, with the reflections' bindings.
    /// </summary>
    void LightPixels(CommandList cmd, GiScene scene, in ReflectionFrame frame)
    {
        var cameraInfo = WriteReflectionCamera(frame);
        var top = scene.Top!.Handle;
        var asWrite = AccelerationWrite(&top);
        var records = new DescriptorBufferInfo(_ctx.Device.BufferAt(scene.Records.Buffer.Index), scene.Records.Offset, scene.Records.Size);
        var constants = _traceConstants;
        var hit = new DescriptorImageInfo(default, _ctx.Device.ViewAt(frame.Hit.View().Index), ImageLayout.General);
        var images = stackalloc DescriptorImageInfo[11];
        for (int i = 0; i < _traceImages.Length; i++) images[i] = _traceImages[i];
        images[9] = SampledImage(_nearest, frame.Surface);
        images[10] = SampledImage(_nearest, frame.Depth);
        var tiles = TileImage;

        var writes = stackalloc WriteDescriptorSet[17];
        writes[16] = Sampled(18, &tiles);
        writes[0] = Acceleration(0, &asWrite);
        writes[1] = Buffer(1, DescriptorType.StorageBuffer, &records);
        writes[2] = Storage(2, &hit);
        writes[3] = Buffer(3, DescriptorType.UniformBuffer, &constants);
        for (int i = 0; i < 11; i++) writes[4 + i] = Sampled((uint)(4 + i), &images[i]);
        writes[15] = Buffer(15, DescriptorType.UniformBuffer, &cameraInfo);

        cmd.BindPipeline(_lightPixelsPipeline);
        cmd.PushDescriptors(_lightPixels, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 17), GpuBindPoint.Compute);
        cmd.BindBindlessTable(_lightPixels, 1, GpuBindPoint.Compute);
        cmd.Dispatch((uint)((frame.Hit.Desc.Width + 7) / 8), (uint)((frame.Hit.Desc.Height + 7) / 8));
    }

    #endregion

    #region Screen rays' bindings

    /// <summary>
    /// <paramref name="frame"/>'s camera in the frame's constant ring, as the reflections' binding 15.
    /// </summary>
    DescriptorBufferInfo WriteReflectionCamera(in ReflectionFrame frame)
    {
        var camera = new ReflectionCamera
        {
            Eye = new Vector4(frame.Eye, 0),
            Right = new Vector4(frame.Right, 0),
            Up = new Vector4(frame.Up, 0),
            Back = new Vector4(frame.Back, 0),
            View = new Vector4(frame.Tan, frame.Planes.X, frame.Planes.Y),
            Sizes = new Vector4(frame.Width, frame.Height, frame.Divisor, 0),
        };
        var block = _ctx.Frame.Constants.Write<ReflectionCamera>(new ReadOnlySpan<ReflectionCamera>(&camera, 1), 256);
        return new DescriptorBufferInfo(_ctx.Device.BufferAt(block.Handle.Index), block.Offset, (ulong)sizeof(ReflectionCamera));
    }

    /// <summary>
    /// The reflections' set 0: the scene, the records, the hit texels, the trace's constants, its samplers and the surfaces and depth, the camera,
    /// the lamps' tiles.
    /// </summary>
    static (uint, DescriptorType)[] ReflectBindings() =>
    [
        (0, DescriptorType.AccelerationStructureKhr), (1, DescriptorType.StorageBuffer), (2, DescriptorType.StorageImage),
        (3, DescriptorType.UniformBuffer),
        (4, DescriptorType.CombinedImageSampler), (5, DescriptorType.CombinedImageSampler), (6, DescriptorType.CombinedImageSampler),
        (7, DescriptorType.CombinedImageSampler), (8, DescriptorType.CombinedImageSampler), (9, DescriptorType.CombinedImageSampler),
        (10, DescriptorType.CombinedImageSampler), (11, DescriptorType.CombinedImageSampler), (12, DescriptorType.CombinedImageSampler),
        (13, DescriptorType.CombinedImageSampler), (14, DescriptorType.CombinedImageSampler), (15, DescriptorType.UniformBuffer),
        (18, DescriptorType.CombinedImageSampler),
    ];

    #endregion

    #region Shader helpers

    /// <summary>
    /// The probe passes' writes (storage buffers and images) before the next pass's reads, in compute and in the world's shading: unlike a full
    /// barrier, the work of other passes before it need not drain.
    /// </summary>
    static BarrierBatch ComputeAfterCompute => new()
    {
        SrcStages = PipelineStageFlags2.ComputeShaderBit,
        SrcAccess = AccessFlags2.ShaderStorageWriteBit,
        DstStages = PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.VertexShaderBit | PipelineStageFlags2.FragmentShaderBit,
        DstAccess = AccessFlags2.ShaderStorageReadBit | AccessFlags2.ShaderStorageWriteBit | AccessFlags2.ShaderSampledReadBit,
    };

    /// <summary>
    /// A descriptor write of buffer <paramref name="info"/> at <paramref name="binding"/>.
    /// </summary>
    static WriteDescriptorSet Buffer(uint binding, DescriptorType type, DescriptorBufferInfo* info) =>
        new() { SType = StructureType.WriteDescriptorSet, DstBinding = binding, DescriptorCount = 1, DescriptorType = type, PBufferInfo = info };

    /// <summary>
    /// A descriptor write of combined image sampler <paramref name="image"/> at <paramref name="binding"/>.
    /// </summary>
    static WriteDescriptorSet Sampled(uint binding, DescriptorImageInfo* image) => new()
    {
        SType = StructureType.WriteDescriptorSet, DstBinding = binding, DescriptorCount = 1,
        DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = image,
    };

    /// <summary>
    /// A descriptor write of storage image <paramref name="image"/> at <paramref name="binding"/>.
    /// </summary>
    static WriteDescriptorSet Storage(uint binding, DescriptorImageInfo* image) => new()
    {
        SType = StructureType.WriteDescriptorSet, DstBinding = binding, DescriptorCount = 1,
        DescriptorType = DescriptorType.StorageImage, PImageInfo = image,
    };

    /// <summary>
    /// A descriptor write of the acceleration structure in <paramref name="write"/> at <paramref name="binding"/>.
    /// </summary>
    static WriteDescriptorSet Acceleration(uint binding, WriteDescriptorSetAccelerationStructureKHR* write) => new()
    {
        SType = StructureType.WriteDescriptorSet, PNext = write, DstBinding = binding, DescriptorCount = 1,
        DescriptorType = DescriptorType.AccelerationStructureKhr,
    };

    /// <summary>
    /// The acceleration structure part of a descriptor write, for the top level at <paramref name="top"/>.
    /// </summary>
    static WriteDescriptorSetAccelerationStructureKHR AccelerationWrite(AccelerationStructureKHR* top) => new()
    {
        SType = StructureType.WriteDescriptorSetAccelerationStructureKhr, AccelerationStructureCount = 1, PAccelerationStructures = top,
    };

    /// <summary>
    /// <paramref name="texture"/> read through <paramref name="sampler"/>, in the general layout.
    /// </summary>
    DescriptorImageInfo SampledImage(GpuSampler sampler, GpuTexture texture) =>
        new(_ctx.Device.SamplerAt(sampler.Index), _ctx.Device.ViewAt(texture.View().Index), ImageLayout.General);

    /// <summary>
    /// The image global <paramref name="name"/> with its sampler; a stand-in when it is not published yet.
    /// </summary>
    DescriptorImageInfo Image(FrameGlobals g, string name, bool cube)
    {
        var t = g.Texture(name)?.Invoke() ?? default;
        if (!t.IsNull)
            return new DescriptorImageInfo(_ctx.Device.SamplerAt(t.Sampler.Index), _ctx.Device.ViewAt(t.View.Index), ImageLayout.General);
        // Not published yet (the game sky off): a stand-in the shader never reads (uAtmoMaps says the map is absent).
        var standIn = _ctx.Dummy(FrameGlobals.Sampler2D(name, cube));
        return new DescriptorImageInfo(_ctx.Device.SamplerAt(standIn.Sampler.Index), _ctx.Device.ViewAt(standIn.View.Index), ImageLayout.General);
    }

    /// <summary>
    /// The uniform global <paramref name="name"/>'s value (default when it is not published).
    /// </summary>
    static T Read<T>(FrameGlobals g, string name) where T : unmanaged
    {
        T value = default;
        g.UniformValue(name)?.TryRead(MemoryMarshal.AsBytes(new Span<T>(ref value)));
        return value;
    }

    /// <summary>
    /// A random rotation: a random axis and angle.
    /// </summary>
    Matrix4x4 RandomRotation()
    {
        var axis = Vector3.Normalize(new Vector3(_random.NextSingle() * 2 - 1, _random.NextSingle() * 2 - 1,
            _random.NextSingle() * 2 - 1) + new Vector3(1e-4f));
        return Matrix4x4.CreateFromAxisAngle(axis, _random.NextSingle() * MathF.Tau);
    }

    /// <summary>
    /// <paramref name="a"/> modulo <paramref name="n"/>, never negative.
    /// </summary>
    static int Mod(int a, int n) => ((a % n) + n) % n;

    #endregion

    #region Diagnostics and disposal

    /// <summary>
    /// A line describing the cascades, rays, phases and fog hiding, for the log.
    /// </summary>
    public string Describe()
    {
        string state = $"{Cascades} cascades of {Columns}×{Layers}×{Columns} probes ({Grid[0].Spacing:0} and {Grid[1].Spacing:0} apart) "
            + $"and a room grid ({Grid[RoomGrid].Spacing:0} apart), {Rays} rays each, 1/{Phases} a frame, {(Enabled ? "lighting" : "not lighting")}";
        string hidden = _fogCache.Valid
            ? $"; fog hides {Hidden[0]} + {Hidden[1]} probes (each updated every {HiddenPeriod}th round; "
                + $"solved {Solves} times, {SolveMs / Math.Max(Solves, 1):0.00} ms each), {Listed} listed this frame"
            : "";
        return state + hidden;
    }

    /// <summary>
    /// Frees the atlases, the bases, the buffers and the programs.
    /// </summary>
    public void Dispose()
    {
        _irradiance?.Dispose();
        _distance?.Dispose();
        if (_bases is not null)
            foreach (var b in _bases) b.Dispose();
        if (_lists is not null)
            foreach (var l in _lists) _ctx.Device.DeferFree(l);
        _rays?.Dispose();
        _state?.Dispose();
        foreach (var v in _variants.Values)
        {
            _ctx.Shaders.Dispose(v.Trace);
            _ctx.Shaders.Dispose(v.Blend);
        }

        _offsets?.Dispose();
        if (_offsets is not null) _ctx.Shaders.Dispose(_publishProgram);
        foreach (var r in _relocators.Values) _ctx.Shaders.Dispose(r.Program);
        if (_irradiance is not null) _ctx.Shaders.Dispose(_invalidateProgram);
        if (_reflectProgram is { } reflect) _ctx.Shaders.Dispose(reflect);
        if (_surfelGather is { } surfels)
        {
            _ctx.Shaders.Dispose(surfels);
            _ctx.Shaders.Dispose(_lightExpand);
            _ctx.Shaders.Dispose(_lightPixels);
        }
    }

    #endregion
}
