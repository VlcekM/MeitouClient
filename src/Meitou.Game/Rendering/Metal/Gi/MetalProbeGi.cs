using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Terrain;
using SharpMetal.Foundation;
using SharpMetal.Metal;

namespace Meitou.Game.Rendering.Metal.Gi;

/// <summary>
/// The probe GI on Metal (docs/render-gi.md "Metal"): Vulkan's probes (<see cref="GiProbes"/>) over the Metal traced scene
/// (<see cref="MetalGiScene"/>), with the same shaders (<see cref="GiShaders.ProbeTrace(int, bool, bool)"/>, <see cref="GiShaders.ProbeBlend"/>,
/// <see cref="GiShaders.ProbeInvalidate"/>) translated with their set 0 as plain bindings (<see cref="MetalShaders.ComputeDiscrete"/>): the further
/// bounces, the lamps, the textures and the foliage at the hits, the room grid, the sleeping and fog-hidden probes' slower updates. Render
/// thread only.
/// </summary>
internal sealed unsafe class MetalProbeGi : IProbeGi
{
    #region Constants and state

    /// <summary>
    /// The probe grid (<see cref="GiProbes"/>'): columns, layers, the octahedral tiles' texels, the cascades, the room grid's index after them,
    /// the grids in all and all their probes.
    /// </summary>
    const int Columns = GiProbes.Columns, Layers = GiProbes.Layers, IrradianceTexels = GiProbes.IrradianceTexels,
        DistanceTexels = GiProbes.DistanceTexels, Cascades = GiProbes.Cascades, RoomGrid = GiProbes.RoomGrid, Grids = GiProbes.Grids,
        Probes = GiProbes.GridProbes;

    /// <summary>
    /// Per grid (the cascades, then the room grid): the spacing across, the spacing up, the rays' length (<see cref="GiProbes"/>' grid).
    /// </summary>
    static readonly (float Spacing, float SpacingY, float RayLength)[] Grid = [(128, 96, 4000), (512, 384, 16000), (32, 24, 4000)];

    /// <summary>
    /// The per-frame hysteresis of 64 rays, the update phases, the far cascade's period, the sleepers' and the hidden probes' periods
    /// (<see cref="GiProbes"/>' defaults).
    /// </summary>
    const float Hysteresis = 0.97f;

    /// <summary>
    /// See <see cref="Hysteresis"/>.
    /// </summary>
    const int Phases = 4, FarPeriod = 2, SleepPeriod = 8, HiddenPeriod = 16;

    /// <summary>
    /// The objects' albedo where a hit has no texture.
    /// </summary>
    static readonly Vector3 ObjectAlbedo = new(0.35f, 0.32f, 0.28f);

    /// <summary>
    /// The backend.
    /// </summary>
    readonly MetalContext _ctx;

    /// <summary>
    /// The traced scene.
    /// </summary>
    readonly MetalGiScene _scene;

    /// <summary>
    /// The trace and blend programs and their pipelines by rays per probe and cloud shadows, made on first use.
    /// </summary>
    readonly Dictionary<(int Rays, bool Relocate, bool Clouds), (MetalProgram Trace, GpuComputePipeline TracePipeline, MetalProgram Blend,
        GpuComputePipeline BlendPipeline)> _variants = [];

    /// <summary>
    /// The invalidation's pipeline and program.
    /// </summary>
    readonly GpuComputePipeline _invalidate;

    /// <summary>
    /// See <see cref="_invalidate"/>.
    /// </summary>
    readonly MetalProgram _invalidateProgram;

    /// <summary>
    /// The octahedral irradiance and distance atlases (both RGBA16F), one bordered tile per probe.
    /// </summary>
    readonly GpuTexture _irradiance, _distance;

    /// <summary>
    /// The columns' base heights per frame slot (R32F, a row of columns per cascade; the rows below for relocated offsets).
    /// </summary>
    readonly GpuTexture[] _bases;

    /// <summary>
    /// The rays' results (16 bytes a ray, 64 a probe) and each probe's state (16 bytes; w 0: unplaced).
    /// </summary>
    readonly MTLBuffer _rays, _state;

    /// <summary>
    /// Per frame slot: the probes this frame traces and the constants.
    /// </summary>
    readonly MTLBuffer[] _lists, _constants;

    /// <summary>
    /// The linear and the nearest clamped samplers the atlases and the bases are read with.
    /// </summary>
    readonly GpuSampler _linear, _nearest;

    /// <summary>
    /// Per cascade two vectors (<c>uGiGrid</c>): the grid's world origin x and z, its spacing across and up; its toroidal offsets and twice its
    /// spacing.
    /// </summary>
    readonly Vector4[] _grid = new Vector4[Cascades * 2];

    /// <summary>
    /// The room grid's two vectors (<c>uGiRoom</c>), as a cascade's in <see cref="_grid"/>; zero (spacing 0) while none is placed.
    /// </summary>
    readonly Vector4[] _room = new Vector4[2];

    /// <summary>
    /// The columns' base heights by grid and toroidal row and column.
    /// </summary>
    readonly float[] _baseHeights = new float[Columns * Columns * Grids];

    /// <summary>
    /// The grid origin each grid was last placed at, in columns, and whether its bases were sampled (the room grid's again each time it is placed).
    /// </summary>
    readonly (int X, int Z)[] _placed = new (int, int)[Grids];

    /// <summary>
    /// See <see cref="_placed"/>.
    /// </summary>
    readonly bool[] _basesPlaced = new bool[Grids];

    /// <summary>
    /// The layers the fog hides per probe column.
    /// </summary>
    readonly ProbeFogCache _fogCache = new();

    /// <summary>
    /// The source of each update's random ray rotation (seeded, so runs repeat).
    /// </summary>
    readonly Random _random = new(1);

    /// <summary>
    /// The terrain's fine window the bases were sampled from.
    /// </summary>
    object? _placedHeights;

    /// <summary>
    /// Whether the room grid is placed this frame (round the interior's focus), and the focus's storey.
    /// </summary>
    bool _roomPlaced;

    /// <summary>
    /// See <see cref="_roomPlaced"/>.
    /// </summary>
    int _roomLevel;

    /// <summary>
    /// The lamps of the last update, for a later pass that shades ray hits as the trace does (<see cref="Cache"/>).
    /// </summary>
    WorldLamps? _lastLamps;

    /// <summary>
    /// The frame of the last update.
    /// </summary>
    long _updatedFrame = -1;

    /// <summary>
    /// See <see cref="Cache"/>.
    /// </summary>
    MetalGiCache? _cache;

    /// <summary>
    /// The frame slot of the last update, and whether the probes were updated (the shaders read them only then).
    /// </summary>
    int _slot;

    /// <summary>
    /// See <see cref="_slot"/>.
    /// </summary>
    bool _updated;

    /// <summary>
    /// See <see cref="Sun"/>.
    /// </summary>
    MetalTracedSun? _sun;

    /// <summary>
    /// Tracks sun/sky jumps and fast time acceleration (<see cref="GiProbes.LightingTracker"/>).
    /// </summary>
    GiProbes.LightingTracker _lighting;

    /// <summary>
    /// Whether the sun or sky lighting is changing rapidly (hour jump or time acceleration).
    /// </summary>
    internal bool LightingFast { get; private set; }

    /// <summary>
    /// Whether <see cref="MetalGiCache"/> should reset cached cell light this frame.
    /// </summary>
    internal bool ResetCache { get; private set; }

    /// <summary>
    /// The traced scene (the radiance cache traces it too).
    /// </summary>
    internal MetalGiScene Scene => _scene;

    /// <summary>
    /// The last update's constants (the radiance cache's trace takes them).
    /// </summary>
    internal GiProbes.Constants LastConstants { get; private set; }

    /// <summary>
    /// Whether the probes were updated this frame (the radiance cache shades its hits with this update's inputs).
    /// </summary>
    internal bool UpdatedThisFrame => _updated && _updatedFrame == _ctx.Frame.Number;

    /// <summary>
    /// The hybrid GI's radiance cache over these probes (made on first use).
    /// </summary>
    internal MetalGiCache? Cache => _cache;

    /// <summary>
    /// Retires the cache on disable and sizes a fresh one to the device's memory tier without rebuilding a live cache on pressure toggles.
    /// </summary>
    public void ConfigureCache(bool enabled, bool pressure)
    {
        if (!enabled)
        {
            if (_cache is { } previous) _ctx.DeferDelete(previous.Dispose);
            _cache = null;
            return;
        }

        if (_cache is not null) return;

        int capacity = GiCache.CapacityFor(_ctx.VideoMemoryBudget, pressure);
        _cache = new MetalGiCache(_ctx, this, capacity);
    }

    /// <summary>
    /// Binds what a ray hit is shaded with (the probes, the sky, the ground, the lamps and the clouds) for <paramref name="program"/>.
    /// </summary>
    internal void BindHitInputs(MTLComputeCommandEncoder e, MetalProgram program) => BindHitImages(e, program, _lastLamps);

    /// <summary>
    /// Makes the scene, the programs, the atlases, the bases, the buffers, clears every probe to invalid and unplaced and publishes the probes' globals.
    /// </summary>
    public MetalProbeGi(MetalContext ctx)
    {
        _ctx = ctx;
        _scene = new MetalGiScene(ctx);

        var shaders = (MetalShaders)ctx.Shaders;
        var invalidate = shaders.ComputeDiscrete(GiShaders.ProbeInvalidate, "metal gi probe invalidate");
        _invalidate = ctx.Pipelines.Get(new ComputePipelineDesc(invalidate, "metal gi probe invalidate"));
        _invalidateProgram = shaders.Backend(invalidate);

        int rows = Grids * Columns * Layers;
        var use = TextureUse.Storage | TextureUse.Sampled | TextureUse.TransferDst;
        _irradiance = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, Columns * (IrradianceTexels + 2), rows * (IrradianceTexels + 2),
            Use: use, Name: "metal gi irradiance"));

        // RGBA16F, not Vulkan's RG16F: the blend reads and writes the atlas, and Metal has no read-write access to two-channel formats.
        _distance = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, Columns * (DistanceTexels + 2), rows * (DistanceTexels + 2), Use: use,
            Name: "metal gi distance"));

        _bases = new GpuTexture[MetalContext.FrameRingDepth];
        for (int i = 0; i < _bases.Length; i++)
        {
            var desc = new TextureDesc(InternalFormat.R32F, Columns, Columns * Grids * (1 + Layers), Use: use, Name: "metal gi bases");
            _bases[i] = ctx.CreateTexture(desc);
        }

        _rays = ctx.Device.NewBuffer((ulong)Probes * GiProbes.MaxRays * 16, MTLResourceOptions.ResourceStorageModePrivate);
        _state = ctx.Device.NewBuffer((ulong)Probes * 16, MTLResourceOptions.ResourceStorageModeShared);
        new Span<byte>((void*)_state.Contents, Probes * 16).Clear();
        _lists = NewBuffers((ulong)Probes * 4, "metal gi probe list");
        _constants = NewBuffers((ulong)sizeof(GiProbes.Constants), "metal gi constants");
        ClearAtlases(rows);

        _linear = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear));
        _nearest = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest));

        var g = ctx.Globals;
        g.PublishUniform("uGiParams", () => Params);
        g.PublishUniformArray("uGiGrid", _grid, () => _grid.Length);
        g.PublishUniformArray("uGiRoom", _room, () => _room.Length);
        g.Publish("uGiIrradiance", () => new SampledTexture(_linear, _irradiance.View()));
        g.Publish("uGiDistance", () => new SampledTexture(_linear, _distance.View()));
        g.Publish("uGiBase", () => new SampledTexture(_nearest, _bases[_slot].View()));
    }

    /// <summary>
    /// One shared buffer per frame slot.
    /// </summary>
    MTLBuffer[] NewBuffers(ulong size, string label)
    {
        var buffers = new MTLBuffer[MetalContext.FrameRingDepth];
        for (int i = 0; i < buffers.Length; i++)
        {
            buffers[i] = _ctx.Device.NewBuffer(size, MTLResourceOptions.ResourceStorageModeShared);
            buffers[i].Label = (NSString)label;
        }

        return buffers;
    }

    /// <summary>
    /// Every probe starts invalid (alpha 0: no surface reads it, no bounce sees it).
    /// </summary>
    void ClearAtlases(int rows)
    {
        using var batch = _ctx.Uploads.Begin();
        uint irrWidth = (uint)(Columns * (IrradianceTexels + 2)), irrHeight = (uint)(rows * (IrradianceTexels + 2));
        uint distWidth = (uint)(Columns * (DistanceTexels + 2)), distHeight = (uint)(rows * (DistanceTexels + 2));
        batch.Write(_irradiance, 0, 0, new PixelRect(0, 0, irrWidth, irrHeight), new byte[irrWidth * irrHeight * 8]);
        batch.Write(_distance, 0, 0, new PixelRect(0, 0, distWidth, distHeight), new byte[distWidth * distHeight * 8]);
    }

    #endregion

    #region Settings

    /// <summary>
    /// Whether the world shaders take their ambient from the probes (the <c>gi</c> switch).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// False: indoor surfaces keep the original ambient (<c>uGiParams.w</c> 0).
    /// </summary>
    public bool InteriorEnabled { get; set; } = true;

    /// <summary>
    /// False while the frame does not update the probes: the shaders then do not read them.
    /// </summary>
    public bool Active { get; set; } = true;

    /// <summary>
    /// False: the probes are updated but the world's shading does not read them.
    /// </summary>
    public bool Shade { get; set; } = true;

    /// <summary>
    /// How much the probes replace the sky's light (<see cref="GiProbes.Strength"/>).
    /// </summary>
    public float Strength { get; set; } = 1;

    /// <summary>
    /// 1 + the share of the game's ambient indoor surfaces get at least (<see cref="GiProbes.InteriorGain"/>).
    /// </summary>
    public float InteriorGain { get; set; } = 1.25f;

    /// <summary>
    /// True: the lit fragments write their surface and the post chain adds the probes' light (<c>uGiParams.z</c> bit 1).
    /// </summary>
    public bool Resolve { get; set; }

    /// <summary>
    /// True: the probes move out of geometry (docs/render-gi.md "Probe relocation"); with <see cref="Resolve"/>.
    /// </summary>
    public bool Relocate { get; set; }

    /// <summary>
    /// True while the main view's opaque scene draws with the traced sun (<c>uGiParams.z</c> bit 4, with <see cref="Resolve"/>).
    /// </summary>
    public bool Traced { get; set; }

    /// <summary>
    /// True while the characters draw as the traced lamps' receivers (<c>uGiParams.z</c> bit 16, with <see cref="Resolve"/>).
    /// </summary>
    public bool LampReceivers { get; set; }

    /// <summary>
    /// True while the lit fragments store their gloss for the reflections (<c>uGiParams.z</c> bit 2).
    /// </summary>
    public bool Reflections { get; set; }

    /// <summary>
    /// True while the water reflection draws: the mirrored scene keeps the flat ambient.
    /// </summary>
    public bool InReflection { get; set; }

    /// <summary>
    /// The lamps' traced shadows over <paramref name="post"/>'s scene (<see cref="MetalPostChain.RunLampShadows"/>), then the characters' gathered
    /// light (<see cref="MetalPostChain.RunCharacterOcclusion"/>).
    /// </summary>
    public void FinishScene(Post.IWorldPostChain post, WorldLamps? lamps, uint skinTable)
    {
        if (post is not MetalPostChain chain || _scene.Top is null) return;

        if (lamps is not null) chain.RunLampShadows(_scene, lamps, SceneToEye, skinTable);
        if (_updated) chain.RunCharacterOcclusion(this);
    }

    /// <summary>
    /// The traced sun's grass in the scene (<see cref="MetalGiScene.GrassShadows"/>): on, its reach and the interior masks' boxes.
    /// </summary>
    public void SetGrass(bool shadows, float reach, IReadOnlyList<Objects.InteriorMaskCut> cuts)
    {
        _scene.GrassShadows = shadows;
        _scene.GrassReach = reach;
        _scene.InteriorCuts = cuts;
    }

    /// <summary>
    /// The scene's casters for the traced sun (<see cref="MetalGiScene.Casters"/>) and the characters for their gathered light.
    /// </summary>
    public void SetCasters(bool casters, bool characters, float range, float pixelsPerRadian)
    {
        _scene.Casters = casters;
        _scene.Characters = characters;
        _scene.Range = range;
        _scene.PixelsPerRadian = pixelsPerRadian;
    }

    /// <summary>
    /// Whether the traced scene has a top level this frame.
    /// </summary>
    public bool TracedReady => _scene.Top is not null;

    /// <summary>
    /// NDC, as the frame's projection jittered it, to the position relative to the eye.
    /// </summary>
    public Matrix4x4 SceneToEye { get; set; }

    /// <summary>
    /// The traced sun over <paramref name="post"/>'s opaque scene (<see cref="MetalPostChain.RunTracedSun"/>).
    /// </summary>
    public void TraceSun(Post.IWorldPostChain post, Vector3 toSun)
    {
        if (post is MetalPostChain chain) chain.RunTracedSun(_scene, SceneToEye, toSun);
    }

    /// <summary>
    /// The shadow pass's sun map from the traced scene (<see cref="MetalTracedSun.RunVolume"/>).
    /// </summary>
    public void TraceSunVolume(Shadows.ShadowPass shadow) => Sun.RunVolume(_scene, shadow);

    /// <summary>
    /// The traced sun's kernels and targets (made on first use).
    /// </summary>
    internal MetalTracedSun Sun => _sun ??= new MetalTracedSun(_ctx);

    /// <summary>
    /// Rays each probe traces per update (32 or 64, the "GI 64 probe rays" row).
    /// </summary>
    public int Rays { get; set; } = GiProbes.DefaultRays;

    /// <summary>
    /// The sun and lamps at the rays' hits are scaled by it (the "GI bounce intensity" row).
    /// </summary>
    public float BounceIntensity { get; set; } = GiProbes.DefaultBounceIntensity;

    /// <summary>
    /// The saturation of the rays' hit colour (the "GI bounce saturation" row).
    /// </summary>
    public float BounceSaturation { get; set; } = GiProbes.DefaultBounceSaturation;

    /// <summary>
    /// The cloud transmission dims the sun at the probes' hits (the "GI cloud shadows" row).
    /// </summary>
    public bool CloudShadows { get; set; }

    /// <summary>
    /// The probe updates run so far; their count picks each frame's phase.
    /// </summary>
    public long Updates { get; private set; }

    /// <summary>
    /// Probes this frame's list holds.
    /// </summary>
    public int Listed { get; private set; }

    /// <summary>
    /// <c>uGiParams</c>: x on and filled, y the strength, z bits 1 the resolve, 2 the reflections, 4 the traced sun, 16 the lamps' receivers and 64
    /// the probes not lighting while they are traced (<see cref="GiProbes.SurfaceOnlyBit"/>), w the indoor gain (0 bypasses indoor GI).
    /// </summary>
    Vector4 Params
    {
        get
        {
            float on = Enabled && Active && Shade && !InReflection && _updated ? 1 : 0;
            int bits = (Resolve ? 1 : 0) + (Reflections && !InReflection ? 2 : 0) + (Resolve && Traced ? 4 : 0) + (Resolve && LampReceivers ? 16 : 0)
                + (Resolve && LampReceivers && !(Enabled && Active && Shade) ? GiProbes.SurfaceOnlyBit : 0);
            float indoor = InteriorEnabled ? MathF.Max(1, InteriorGain) : 0;

            return new Vector4(on, Strength, bits, indoor);
        }
    }

    /// <summary>
    /// A line for the log: the probes and the scene.
    /// </summary>
    public string Describe() => $"metal probes {Probes} ({Rays} rays, {Listed} listed), scene {_scene.Describe()}";

    #endregion

    #region Update

    /// <summary>
    /// This frame's scene, the cascades placed round the eye and the room grid round <paramref name="interiorFocus"/> when set, the list, the
    /// constants and the probe passes.
    /// </summary>
    public void Update(Vector3 eye, HeightSnapshot heights, WorldObjectRenderer? objects, FoliageRenderer? foliage, WorldLamps? lamps,
        FogVolumes? fog, Vector3? interiorFocus, Characters.CharacterRenderer? characters)
    {
        _scene.Update(eye, heights, objects, foliage, lamps, characters, interiorFocus);
        if (_scene.Top is null || !(Enabled && Active && Shade)) return;

        _slot = _ctx.Frame.Slot;
        int phase = (int)(Updates % Phases);
        var g = _ctx.Globals;
        var sunLight = Read<Vector3>(g, "uAtmoSunLight");
        var lightDir = Read<Vector4>(g, "uAtmoLight");
        float updateHysteresis = _lighting.Step(Hysteresis, Phases, sunLight, lightDir, out bool fast, out bool resetCache,
            lamps?.LightingChanged ?? false);
        (LightingFast, ResetCache) = (fast, resetCache);

        bool moved = PlaceGrids(eye, heights, interiorFocus);
        BuildList(phase, fog, eye, moved);
        using (var batch = _ctx.Uploads.Begin())
            batch.Write(_bases[_slot], 0, 0, new PixelRect(0, 0, Columns, Columns * Grids), MemoryMarshal.AsBytes(_baseHeights.AsSpan()));
        WriteConstants(phase, sunLight, lightDir, updateHysteresis, lamps);

        Dispatch(moved, lamps);
        _updated = true;
        _updatedFrame = _ctx.Frame.Number;
        Updates++;
        if (Updates % 200 == 1 && Environment.GetEnvironmentVariable("MEITOU_METAL_GI_LOG") == "1")
            Console.WriteLine($"gi        {Describe()}");
    }

    /// <summary>
    /// Places each cascade's grid round <paramref name="eye"/> and the room grid round <paramref name="interiorFocus"/> when set, and samples the
    /// bases of the columns that scrolled in (<see cref="GiProbes"/>' placement); true when any grid moved or took new bases.
    /// </summary>
    bool PlaceGrids(Vector3 eye, HeightSnapshot heights, Vector3? interiorFocus)
    {
        bool sameHeights = ReferenceEquals(_placedHeights, heights.Fine);
        bool moved = false;
        for (int c = 0; c < Cascades; c++) moved |= PlaceGrid(c, eye, heights, sameHeights, _grid.AsSpan(c * 2, 2));

        moved |= PlaceRoomGrid(interiorFocus, heights, sameHeights);
        _placedHeights = heights.Fine;
        return moved;
    }

    /// <summary>
    /// The room grid round <paramref name="focus"/>, its bases raised to the storey below the focus; none placed without a focus: the shaders then
    /// read no room grid (spacing 0) and its tiles keep their light, so placed again where it was its probes go on from it. True when it moved or
    /// took new bases.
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
    /// Grid <paramref name="c"/> round <paramref name="centre"/>: its two vectors into <paramref name="vectors"/>, and the bases of the columns
    /// that scrolled in. True when it moved or took new bases.
    /// </summary>
    bool PlaceGrid(int c, Vector3 centre, HeightSnapshot heights, bool sameHeights, Span<Vector4> vectors)
    {
        var (s, sy, _) = Grid[c];
        int ox = (int)MathF.Floor(centre.X / s) - Columns / 2, oz = (int)MathF.Floor(centre.Z / s) - Columns / 2;
        vectors[0] = new Vector4(ox * s, oz * s, s, sy);
        vectors[1] = new Vector4(Mod(ox, Columns), Mod(oz, Columns), 2 * s, Relocate ? 1 : 0);
        if (_basesPlaced[c] && _placed[c] == (ox, oz) && sameHeights) return false;

        var (oldX, oldZ) = _placed[c];
        bool keep = sameHeights && _basesPlaced[c];
        _placed[c] = (ox, oz);
        _basesPlaced[c] = true;
        SampleBases(heights, c, s, ox, oz, keep, oldX, oldZ);
        return true;
    }

    /// <summary>
    /// The bases of grid <paramref name="c"/>'s columns: the lowest ground under each column's cell (the room grid's raised to the storey below
    /// the interior's focus); with <paramref name="keep"/> the columns also in the old window keep theirs.
    /// </summary>
    void SampleBases(HeightSnapshot heights, int c, float s, int ox, int oz, bool keep, int oldX, int oldZ)
    {
        for (int k = 0; k < Columns; k++)
        {
            for (int i = 0; i < Columns; i++)
            {
                if (keep && (uint)(ox + i - oldX) < Columns && (uint)(oz + k - oldZ) < Columns) continue;

                float x = (ox + i) * s, z = (oz + k) * s;
                float h = heights.HeightAt(x, z);
                h = MathF.Min(h, MathF.Min(heights.HeightAt(x + s * 0.4f, z), heights.HeightAt(x - s * 0.4f, z)));
                h = MathF.Min(h, MathF.Min(heights.HeightAt(x, z + s * 0.4f), heights.HeightAt(x, z - s * 0.4f)));
                if (c == RoomGrid) h = MathF.Max(h, (_roomLevel - 1) * 96);

                _baseHeights[(c * Columns + Mod(oz + k, Columns)) * Columns + Mod(ox + i, Columns)] = h;
            }
        }
    }

    /// <summary>
    /// <paramref name="a"/> modulo <paramref name="n"/>, never negative.
    /// </summary>
    static int Mod(int a, int n) => (a % n + n) % n;

    /// <summary>
    /// This frame's share of the probes into the slot's list: the cascades', and the room grid's while it is placed; a cascade's probe the fog
    /// hides is listed only on every <see cref="HiddenPeriod"/>-th round.
    /// </summary>
    void BuildList(int phase, FogVolumes? fog, Vector3 eye, bool scrolled)
    {
        bool hide = fog is { CullActive: true };
        if (hide) _fogCache.Update(fog!, eye, scrolled, _grid, _baseHeights, c => (Grid[c].Spacing, Grid[c].SpacingY));
        else _fogCache.Invalidate();

        int hiddenPeriod = hide && !LightingFast ? HiddenPeriod : 0;
        int farPeriod = LightingFast ? 1 : FarPeriod;
        var list = new Span<uint>((void*)_lists[_slot].Contents, Probes);
        ReadOnlySpan<float> offsets = [_grid[1].X, _grid[1].Y, _grid[3].X, _grid[3].Y, _room[1].X, _room[1].Y];
        Listed = GiFogHide.List(list, Phases, phase, (uint)(Updates / Phases), hiddenPeriod, farPeriod, _fogCache.HiddenLayers,
            _roomPlaced ? offsets : offsets[..(Cascades * 2)]);
    }

    /// <summary>
    /// This update's constants into the slot's buffer (<see cref="GiProbes.Constants"/>, the shaders' <c>Params</c>).
    /// </summary>
    void WriteConstants(int phase, Vector3 sunLight, Vector4 lightDir, float updateHysteresis, WorldLamps? lamps)
    {
        var g = _ctx.Globals;
        bool ground = !GiProbes.GroundTexture(g).IsNull;
        var constants = new GiProbes.Constants
        {
            Params = new Vector4(1, phase, Phases, updateHysteresis),
            Grid0 = _grid[0],
            Grid1 = _grid[1],
            Grid2 = _grid[2],
            Grid3 = _grid[3],
            Room0 = _room[0],
            Room1 = _room[1],
            Rotation = RandomRotation(),
            Origin = new Vector4(_scene.Origin, Updates),
            SunLight = new Vector4(sunLight, BounceIntensity),
            LightDir = lightDir,
            Maps = Read<Vector4>(g, "uAtmoMaps"),
            SkyShape = Read<Vector4>(g, "uAtmoAmbientShape"),
            Albedo = new Vector4(ObjectAlbedo, ground ? 1 : 0),
            RayLength = new Vector4(Grid[0].RayLength, Grid[1].RayLength, LightingFast ? 0 : SleepPeriod, LightingFast ? 0 : HiddenPeriod),
            LightGrid = lamps?.Grid ?? default,
            Extra = new Vector4(0, LightingFast ? 1 : FarPeriod, BounceSaturation, GiProbes.LightPower),
            Cloud = Read<Vector4>(g, "uAtmoCloud"),
            CloudWind = Read<Vector4>(g, "uAtmoCloudWind"),
            Sun = Read<Vector4>(g, "uAtmoSun"),
        };
        *(GiProbes.Constants*)_constants[_slot].Contents = constants;
        (LastConstants, _lastLamps) = (constants, lamps);
    }

    /// <summary>
    /// A uniformly random rotation, so successive updates sample new directions.
    /// </summary>
    Matrix4x4 RandomRotation()
    {
        var axis = Vector3.Normalize(new Vector3(_random.NextSingle() * 2 - 1, _random.NextSingle() * 2 - 1, _random.NextSingle() * 2 - 1)
            + new Vector3(1e-4f));
        return Matrix4x4.CreateFromAxisAngle(axis, _random.NextSingle() * MathF.Tau);
    }

    /// <summary>
    /// A published uniform's value as <typeparamref name="T"/>; default when it is missing.
    /// </summary>
    static T Read<T>(FrameGlobals g, string name) where T : unmanaged
    {
        var u = g.UniformValue(name);
        if (u is null) return default;

        Span<byte> bytes = stackalloc byte[sizeof(T)];
        return u.TryRead(bytes) ? MemoryMarshal.Read<T>(bytes) : default;
    }

    #endregion

    #region Passes

    /// <summary>
    /// The invalidation (after a move), the trace and the blend, in one compute encoder (its dispatches run in order).
    /// </summary>
    void Dispatch(bool moved, WorldLamps? lamps)
    {
        var variant = Variant(Rays, Relocate, CloudShadows);
        var cmd = (MetalCommandList)_ctx.BeginNative("gi metal");
        if (moved) Invalidate(cmd);
        if (Relocate) PublishOffsets(cmd);
        if (Listed > 0)
        {
            Trace(cmd, variant.Trace, variant.TracePipeline, lamps);
            if (Relocate) RelocateListed(cmd);
            Blend(cmd, variant.Blend, variant.BlendPipeline);
        }

        cmd.EndCompute();
        _ctx.EndNative(cmd);
    }

    /// <summary>
    /// The trace and blend for <paramref name="rays"/> rays a probe, with the cloud shadows, made on first use.
    /// </summary>
    (MetalProgram Trace, GpuComputePipeline TracePipeline, MetalProgram Blend, GpuComputePipeline BlendPipeline) Variant(int rays, bool relocate,
        bool clouds)
    {
        if (_variants.TryGetValue((rays, relocate, clouds), out var made)) return made;

        var shaders = (MetalShaders)_ctx.Shaders;
        string name = $"metal gi probe trace {rays}{(relocate ? " relocated" : "")}{(clouds ? " clouds" : "")}";
        var trace = shaders.ComputeDiscrete(GiShaders.ProbeTrace(rays, relocate, clouds), name);
        var blend = shaders.ComputeDiscrete(GiShaders.ProbeBlend(rays), "metal gi probe blend " + rays);
        return _variants[(rays, relocate, clouds)] = (shaders.Backend(trace), _ctx.Pipelines.Get(new ComputePipelineDesc(trace, name)),
            shaders.Backend(blend), _ctx.Pipelines.Get(new ComputePipelineDesc(blend, "metal gi probe blend " + rays)));
    }

    /// <summary>
    /// Hides the tiles whose probe moved until their update (<see cref="GiShaders.ProbeInvalidate"/>).
    /// </summary>
    void Invalidate(MetalCommandList cmd)
    {
        cmd.BindPipeline(_invalidate);
        var e = cmd.ComputeEncoder();
        e.SetBuffer(_state, 0, 0);
        e.SetBuffer(_constants[_slot], 0, 1);
        e.SetTexture(_ctx.TextureAt(_irradiance), 2);
        BindSampled(e, _invalidateProgram, 3, new SampledTexture(_nearest, _bases[_slot].View()));
        cmd.Dispatch(Probes / 64);
    }

    /// <summary>
    /// The listed probes' rays against the scene: the probes, the sky's maps, the ground, the lamps (and the clouds), the objects' maps through the
    /// bindless table; the scene's structures and buffers made resident.
    /// </summary>
    void Trace(MetalCommandList cmd, MetalProgram program, GpuComputePipeline pipeline, WorldLamps? lamps)
    {
        cmd.BindPipeline(pipeline);
        var e = cmd.ComputeEncoder();
        e.SetAccelerationStructure(_scene.Top!.Value, 0);
        e.SetBuffer(_scene.Records, 0, 1);
        e.SetBuffer(_rays, 0, 2);
        e.SetBuffer(_constants[_slot], 0, 3);
        e.SetBuffer(_state, 0, 13);
        e.SetBuffer(_lists[_slot], 0, 14);
        BindHitImages(e, program, lamps);
        cmd.BindBindlessTable(new GpuProgram(program.Info.Index, program.Info), Frame.NativeShaders.BindlessSet, GpuBindPoint.Compute);
        cmd.UseResources(_scene.Resident, _scene.Resident.Length);
        cmd.Dispatch((uint)Listed);
    }

    /// <summary>
    /// The samplers a hit reads (bindings 4 to 12, 15 and 16, 18): the probes, the sky, the ground, the lamps and their tiles, the clouds.
    /// </summary>
    internal void BindHitImages(MTLComputeCommandEncoder e, MetalProgram program, WorldLamps? lamps)
    {
        var bases = new SampledTexture(_nearest, _bases[_slot].View());
        BindSampled(e, program, 4, new SampledTexture(_linear, _irradiance.View()));
        BindSampled(e, program, 5, new SampledTexture(_linear, _distance.View()));
        BindSampled(e, program, 6, bases);
        BindSampled(e, program, 7, Global("uAtmoIrradiance", cube: true));
        BindSampled(e, program, 8, Global("uAtmoAmbientMap", cube: false));
        var ground = GiProbes.GroundTexture(_ctx.Globals);
        BindSampled(e, program, 9, ground.IsNull ? bases : ground);
        BindSampled(e, program, 15, Global("uAtmoClouds", cube: false));
        BindSampled(e, program, 16, Global("uAtmoCloudsTile", cube: false));

        if (lamps is null)
        {
            foreach (int b in (ReadOnlySpan<int>)[10, 11, 12, 18]) BindSampled(e, program, b, bases);
            return;
        }

        var (cells, index, data) = lamps.Current;
        BindSampled(e, program, 10, new SampledTexture(lamps.NearestSampler, cells.View()));
        BindSampled(e, program, 11, new SampledTexture(lamps.NearestSampler, index.View()));
        BindSampled(e, program, 12, new SampledTexture(lamps.NearestSampler, data.View()));
        BindSampled(e, program, 18, new SampledTexture(lamps.NearestSampler, lamps.TilesTexture.View()));
    }

    /// <summary>
    /// The blend of the listed probes' rays into their tiles (<see cref="GiShaders.ProbeBlend"/>).
    /// </summary>
    void Blend(MetalCommandList cmd, MetalProgram program, GpuComputePipeline pipeline)
    {
        cmd.BindPipeline(pipeline);
        var e = cmd.ComputeEncoder();
        e.SetBuffer(_rays, 0, 0);
        e.SetBuffer(_state, 0, 1);
        e.SetBuffer(_constants[_slot], 0, 2);
        e.SetTexture(_ctx.TextureAt(_irradiance), 3);
        e.SetTexture(_ctx.TextureAt(_distance), 4);
        BindSampled(e, program, 5, new SampledTexture(_nearest, _bases[_slot].View()));
        e.SetBuffer(_lists[_slot], 0, 6);
        cmd.Dispatch((uint)Listed);
    }

    /// <summary>
    /// A sampled texture at texture and sampler index <paramref name="binding"/> (a combined sampler's two halves in the discrete set).
    /// </summary>
    void BindSampled(MTLComputeCommandEncoder e, MetalProgram program, int binding, SampledTexture sampled)
    {
        program.BindSampled(e, binding, _ctx.Sampled(sampled));
    }

    /// <summary>
    /// A published global texture, a stand-in when none is published.
    /// </summary>
    SampledTexture Global(string name, bool cube)
    {
        var texture = _ctx.Globals.Texture(name)?.Invoke() ?? default;
        return texture.IsNull ? _ctx.Dummy(FrameGlobals.Sampler2D(name, cube)) : texture;
    }

    #endregion

    #region Relocation

    /// <summary>
    /// The probes' offsets from their grid places by tile (docs/render-gi.md "Probe relocation"), made on first use with the passes that publish
    /// and move them.
    /// </summary>
    MTLBuffer _offsets;

    /// <summary>
    /// The offsets' publish (<see cref="GiShaders.ProbeOffsetPublish"/>) and the relocation (<see cref="GiShaders.ProbeRelocate"/>) by rays.
    /// </summary>
    (MetalProgram Program, GpuComputePipeline Pipeline) _publish;

    /// <summary>
    /// See <see cref="_publish"/>.
    /// </summary>
    readonly Dictionary<int, (MetalProgram Program, GpuComputePipeline Pipeline)> _relocators = [];

    /// <summary>
    /// The offsets (zero: every probe at its grid place) and the publish pass, on the first frame relocation runs.
    /// </summary>
    void EnsureRelocation()
    {
        if (_offsets.NativePtr != IntPtr.Zero) return;

        _offsets = _ctx.Device.NewBuffer((ulong)Probes * 16, MTLResourceOptions.ResourceStorageModeShared);
        _offsets.Label = (NSString)"metal gi probe offsets";
        new Span<byte>((void*)_offsets.Contents, Probes * 16).Clear();
        _publish = Compute(GiShaders.ProbeOffsetPublish, "metal gi probe offset publish");
    }

    /// <summary>
    /// A discrete-set compute program and its pipeline.
    /// </summary>
    (MetalProgram Program, GpuComputePipeline Pipeline) Compute(string glsl, string name)
    {
        var shaders = (MetalShaders)_ctx.Shaders;
        var program = shaders.ComputeDiscrete(glsl, name);
        return (shaders.Backend(program), _ctx.Pipelines.Get(new ComputePipelineDesc(program, name)));
    }

    /// <summary>
    /// This frame's offsets into the slot's <c>uGiBase</c> rows below the column bases, before anything reads them.
    /// </summary>
    void PublishOffsets(MetalCommandList cmd)
    {
        EnsureRelocation();
        cmd.BindPipeline(_publish.Pipeline);
        var e = cmd.ComputeEncoder();
        e.SetBuffer(_state, 0, 0);
        e.SetBuffer(_constants[_slot], 0, 1);
        e.SetTexture(_ctx.TextureAt(_bases[_slot]), 2);
        e.SetBuffer(_offsets, 0, 3);
        cmd.Dispatch(Probes / 64);
    }

    /// <summary>
    /// This frame's rays move this frame's probes for the next frame's places; before the blend (it reads the states the trace read).
    /// </summary>
    void RelocateListed(MetalCommandList cmd)
    {
        if (!_relocators.TryGetValue(Rays, out var relocator))
            _relocators[Rays] = relocator = Compute(GiShaders.ProbeRelocate(Rays), "metal gi probe relocate " + Rays);

        cmd.BindPipeline(relocator.Pipeline);
        var e = cmd.ComputeEncoder();
        e.SetBuffer(_rays, 0, 0);
        e.SetBuffer(_state, 0, 1);
        e.SetBuffer(_constants[_slot], 0, 2);
        BindSampled(e, relocator.Program, 3, new SampledTexture(_nearest, _bases[_slot].View()));
        e.SetBuffer(_lists[_slot], 0, 4);
        e.SetBuffer(_offsets, 0, 5);
        cmd.Dispatch((uint)Listed);
    }

    #endregion

    #region Disposal

    /// <summary>
    /// Releases the scene, the atlases, the bases and the buffers.
    /// </summary>
    public void Dispose()
    {
        _cache?.Dispose();
        _sun?.Dispose();
        _scene.Dispose();
        _ctx.ReleaseTexture(_irradiance);
        _ctx.ReleaseTexture(_distance);
        foreach (var b in _bases) _ctx.ReleaseTexture(b);
        _rays.Dispose();
        _state.Dispose();
        foreach (var b in _lists) b.Dispose();
        foreach (var b in _constants) b.Dispose();
        if (_offsets.NativePtr != IntPtr.Zero) _offsets.Dispose();
    }

    #endregion
}
