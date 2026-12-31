using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;
using Silk.NET.Vulkan;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The game's point and spot lights on the world (docs/render-lights.md): the lamps of every placed building (<see cref="WorldLights"/>, loaded on a
/// worker), binned each frame into a grid of <see cref="Cells"/>² cells of <see cref="CellSize"/> around the eye (crowded fires as one,
/// <see cref="MergedFires"/>) and uploaded as three textures, which <c>kenshiLight</c> (<see cref="LampShaders"/>) and the probe trace read.
/// Interior lamps are clipped to their building's mask; the probe trace also shadows their bounce contribution. Buildings placed during play add
/// theirs with <see cref="SetRuntime"/>. Render thread only.
/// </summary>
internal sealed class WorldLamps : IDisposable
{
    #region Setup

    /// <summary>
    /// The grid's size in cells per side, the index texture's width and rows (lamp numbers, every cell's list back to back), and the most lamps one
    /// frame bins.
    /// </summary>
    public const int Cells = 64, IndexWidth = 1024, IndexRows = 16, MaxLamps = 1024;

    /// <summary>
    /// A grid cell's side (world units).
    /// </summary>
    public const float CellSize = 128;

    /// <summary>
    /// Side of a coarse spatial bucket in <see cref="_buckets"/> (world units; one quarter of the light grid's side).
    /// </summary>
    const float BucketSize = 2048;

    /// <summary>
    /// The most footprint edges an interior lamp's room may have, and the texels of a lamp's row in the data texture (six, then the edges).
    /// </summary>
    internal const int MaxRoomEdges = 32, DataWidth = 6 + MaxRoomEdges;

    /// <summary>
    /// How far a room's clip planes and height band are widened: the small offset between collision masks and the visible wall and floor surfaces;
    /// and the margin while the lamps are traced (their shadows stop the light instead).
    /// </summary>
    internal const float RoomSurfaceMargin = 0.5f, TracedRoomMargin = 100000f;

    /// <summary>
    /// How much further an untraced interior lamp reaches a surface lit as an interior (the room's own walls and furniture): a room's convex
    /// footprint can cut inside its walls, round a door most, where the walls were left out of their own lamps' light, a dark polygon round the
    /// doorway (**Observed**, save lamp, the Storm House's teal tubes, lamp shadows off; traced, the rays stop the light at the walls instead).
    /// Outside surfaces keep the tight margin, so the lamps do not light the street.
    /// </summary>
    internal const float RoomInteriorSlack = 40;

    /// <summary>
    /// How far past an interior lamp's room hull its light still reaches (set each frame): <see cref="RoomSurfaceMargin"/>, or
    /// <see cref="TracedRoomMargin"/> when the lamps are traced.
    /// </summary>
    public float RoomMargin { get; set; } = RoomSurfaceMargin;

    /// <summary>
    /// The context the textures are made and uploaded with.
    /// </summary>
    readonly IGpuContext _ctx;

    /// <summary>
    /// The world's lamps loading on a worker (those with power and reach).
    /// </summary>
    readonly Task<WorldLight[]> _loading;

    /// <summary>
    /// The background task reading the world's lamps, so loading completion can wait on it under the loading screen.
    /// </summary>
    internal Task LoadingTask => _loading;

    /// <summary>
    /// The lamps binned each frame: the world's (once loaded), and the list with the placed buildings' (rebuilt when they change).
    /// </summary>
    WorldLight[]? _world, _lamps;

    /// <summary>
    /// The lamps of buildings placed during play, by building id.
    /// </summary>
    readonly Dictionary<string, WorldLight[]> _runtime = new(StringComparer.Ordinal);

    /// <summary>
    /// The power factor of each placed building's lamps, and of its fires kept lit by day (<see cref="DayFires"/>), by building id (1 when not set).
    /// </summary>
    readonly Dictionary<string, (float Lamps, float Fires)> _runtimePower = new(StringComparer.Ordinal);

    /// <summary>
    /// <see cref="_runtime"/> changed: the lamp list is rebuilt at the next update.
    /// </summary>
    bool _runtimeChanged;

    /// <summary>
    /// How many of the world's lamps start the lamp list (those of no replaced building); the placed buildings' follow.
    /// </summary>
    int _worldCount;

    /// <summary>
    /// The cell, index and lamp-row textures, one of each per frame in flight.
    /// </summary>
    readonly GpuTexture[] _cells, _index, _data;

    /// <summary>
    /// A one-texel stand-in for the lamp tiles while there are none.
    /// </summary>
    readonly GpuTexture _noTiles;

    /// <summary>
    /// The lamps' visibility cache while the lamps are shadowed; null: none (each lamp's tile reads as none).
    /// </summary>
    internal Gi.LampTiles? Tiles { get; set; }

    /// <summary>
    /// The nearest-filtering, edge-clamped sampler the shaders read the textures with.
    /// </summary>
    readonly GpuSampler _nearest;

    /// <summary>
    /// This frame's cells: each one's first entry in the index and its lamp count.
    /// </summary>
    readonly float[] _cellValues = new float[Cells * Cells * 2];

    /// <summary>
    /// This frame's index: the lamp numbers of every cell's list back to back.
    /// </summary>
    readonly float[] _indexValues = new float[IndexWidth * IndexRows];

    /// <summary>
    /// This frame's lamp rows (<see cref="DataWidth"/> texels each).
    /// </summary>
    readonly Vector4[] _dataValues = new Vector4[MaxLamps * DataWidth];

    /// <summary>
    /// This frame's binned lamps and the rooms of the interior ones.
    /// </summary>
    readonly List<(int Lamp, InteriorVolume? Room)> _near = [];

    /// <summary>
    /// This frame's candidates before the caps (<see cref="CollectNear"/>): lamp, room, how far the eye is outside its reach, grid cells it covers.
    /// </summary>
    readonly List<(int Lamp, InteriorVolume? Room, float Distance, int CellCount)> _candidates = [];

    /// <summary>
    /// This frame's crowded fires, drawn as one lamp each.
    /// </summary>
    readonly MergedFires _fires = new();

    /// <summary>
    /// Structure-of-arrays X/Z bounds of <see cref="_lamps"/> grouped into SIMD-padded bucket slices (<see cref="float.NaN"/> in tail lanes), for
    /// culling only nearby buckets in <see cref="GatherStaticCandidates"/> without touching the rest of the world's lights.
    /// </summary>
    float[] _minX = [], _maxX = [], _minZ = [], _maxZ = [];

    /// <summary>
    /// Maps each slot in <see cref="_minX"/>..<see cref="_maxZ"/> back to its index in <see cref="_lamps"/>.
    /// </summary>
    int[] _lampIndex = [];

    /// <summary>
    /// Contiguous SIMD-padded slices in <see cref="_minX"/>..<see cref="_maxZ"/> by 2048-unit bucket (lamps with radius at most
    /// <see cref="BucketSize"/>).
    /// </summary>
    Dictionary<(int X, int Z), (int Start, int Count)> _buckets = [];

    /// <summary>
    /// Largest radius among the lamps in <see cref="_buckets"/>, used to widen the bucket query around the light grid.
    /// </summary>
    float _maxBucketRadius;

    /// <summary>
    /// Slice in <see cref="_minX"/>..<see cref="_maxZ"/> holding any static lamps with radius above <see cref="BucketSize"/>.
    /// </summary>
    int _largeStart, _largeCount;

    /// <summary>
    /// Per static lamp in <see cref="_lamps"/>: 0 while unknown, 1 when covered under its room's roof/floors, -1 when uncovered.
    /// </summary>
    sbyte[] _lampCovered = [];

    /// <summary>
    /// This frame's emitter ids by placement (1 on, one per interior lamp or standalone outdoor light fixture with a binned lamp).
    /// </summary>
    readonly Dictionary<string, uint> _emitters = new(StringComparer.Ordinal);

    /// <summary>
    /// The lamps per cell while binning (the first pass counts them).
    /// </summary>
    readonly int[] _counts = new int[Cells * Cells];

    /// <summary>
    /// The frame-in-flight slot of this frame's textures.
    /// </summary>
    int _slot;

    /// <summary>
    /// This frame's grid (x0, z0, cell size, cells per side; 0: no lamps) as <c>uLightGrid</c>.
    /// </summary>
    Vector4 _grid;

    /// <summary>
    /// The clock pulsing and shimmering lamps take their time from (60 steps a second) when <see cref="EffectSeconds"/> is not supplied.
    /// </summary>
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>
    /// Optional visual game-time clock (seconds, still while paused and scaled with game speed) for pulsing and shimmering lamps; null falls back to
    /// <see cref="_clock"/> (the standalone viewer).
    /// </summary>
    public double? EffectSeconds { get; set; }

    /// <summary>
    /// Whether the lamps light the world (the bench's <c>lights</c> switch).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The <c>interiorlamps</c> switch's Meitou side: night-only lamps of interior layouts shine day and night (the game: night only).
    /// </summary>
    public bool InteriorAllDay { get; set; } = true;

    /// <summary>
    /// The lamps of the world, once loaded; and those in this frame's grid.
    /// </summary>
    public int Count => _lamps?.Length ?? 0;

    /// <summary>
    /// The lamps binned in this frame's grid.
    /// </summary>
    public int InGrid { get; private set; }

    /// <summary>
    /// True on a frame where nearby binned lamps were switched on/off or shifted sharply in total colour/power, so GI probes and the radiance cache
    /// drop hysteresis and re-warm immediately instead of ghosting stale indoor light.
    /// </summary>
    public bool LightingChanged { get; private set; }

    /// <summary>
    /// Last frame's binned lamp summary for <see cref="LightingChanged"/>.
    /// </summary>
    bool _hadLampSample;

    /// <summary>
    /// Last frame's binned lamp count for <see cref="LightingChanged"/>.
    /// </summary>
    int _lastLampCount;

    /// <summary>
    /// Last frame's summed binned lamp radiance at rest for <see cref="LightingChanged"/>.
    /// </summary>
    Vector3 _lastLampRadiance;

    /// <summary>
    /// Whether any lamp binned in this frame's grid intersects <paramref name="frustum"/>.
    /// </summary>
    public bool AnyInFrustum(Vector4[] frustum)
    {
        for (int k = 0; k < _near.Count; k++)
        {
            var l = Lamp(_near[k].Lamp);
            var r = new Vector3(l.Radius);
            if (Frame.WorldCamera.Intersects(frustum, l.Position - r, l.Position + r)) return true;
        }
        return false;
    }

    /// <summary>
    /// Appends the world position and radius of every lit lamp in the current grid whose light sphere intersects <paramref name="frustum"/>,
    /// reading the uploaded row bounds so it stays safe to call before the next <see cref="Update"/>.
    /// </summary>
    public void CollectInFrustum(Vector4[] frustum, List<(Vector3 Position, float Radius)> into)
    {
        for (int k = 0; k < InGrid; k++)
        {
            var v = _dataValues[k * DataWidth];
            var p = new Vector3(v.X, v.Y, v.Z);
            var r = new Vector3(v.W);
            if (Frame.WorldCamera.Intersects(frustum, p - r, p + r)) into.Add((p, v.W));
        }
    }

    /// <summary>
    /// Debug (the console's <c>lamps tiles</c>): the cached tiles, or the per-pixel rays when off.
    /// </summary>
    public bool TilesEnabled { get => Gi.LampTiles.Enabled; set => Gi.LampTiles.Enabled = value; }

    /// <summary>
    /// Debug: the cache's state.
    /// </summary>
    public string TilesDescription => Tiles?.Describe() ?? "none";

    /// <summary>
    /// Debug (the console's <c>lamps carry</c>): a lamp treated as a carried one, wherever the console last put it.
    /// </summary>
    public WorldLight? DebugCarried { get; set; }

    /// <summary>
    /// Debug (the console's <c>lamps refview</c>): the lamp whose visibility is shown over the scene, as its tile gives it or as the truth of many
    /// rays.
    /// </summary>
    public (int Lamp, int Truth)? DebugReference { get; set; }

    /// <summary>
    /// How far from the eye the lamps can hold a tile: the traced scene's range.
    /// </summary>
    public float TileReach { get; set; } = float.MaxValue;

    /// <summary>
    /// Debug (the console's <c>lamps</c>): the lamps left out of the grid, by index.
    /// </summary>
    public HashSet<int> DebugOff { get; } = [];

    /// <summary>
    /// The row of this frame's data that holds lamp <paramref name="lamp"/>, if any.
    /// </summary>
    internal int? RowOf(int lamp)
    {
        for (int k = 0; k < InGrid; k++)
            if (_near[k].Lamp == lamp) return k;
        return null;
    }

    /// <summary>
    /// Debug: the lamps whose reach touches <paramref name="at"/>, within <paramref name="radius"/> more, with their indices.
    /// </summary>
    public IEnumerable<(int Index, WorldLight Light)> Around(Vector3 at, float radius)
    {
        int count = (_lamps?.Length ?? 0) + Moving.Count;
        for (int i = 0; i < count; i++)
        {
            var l = Lamp(i);
            if (new Vector2(l.Position.X - at.X, l.Position.Z - at.Z).Length() <= l.Radius + radius) yield return (i, l);
        }
    }

    /// <summary>
    /// Starts loading the world's lamps on a worker, makes the per-frame textures and publishes them and the grid as the shaders' globals.
    /// </summary>
    public WorldLamps(IGpuContext ctx, Func<IReadOnlyList<WorldLight>> load)
    {
        this._ctx = ctx;
        _loading = Task.Run(() => load().Where(l => l.Intensity > 0 && l.Radius > 0).ToArray());
        int frames = ctx.FramesInFlight;
        _cells = new GpuTexture[frames];
        _index = new GpuTexture[frames];
        _data = new GpuTexture[frames];
        const TextureUse use = TextureUse.Sampled | TextureUse.TransferDst;
        for (int i = 0; i < frames; i++)
        {
            _cells[i] = ctx.CreateTexture(new TextureDesc(InternalFormat.Rg32F, Cells, Cells, Use: use, Name: "lamp cells"));
            _index[i] = ctx.CreateTexture(new TextureDesc(InternalFormat.R32F, IndexWidth, IndexRows, Use: use, Name: "lamp index"));
            _data[i] = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba32F, DataWidth, MaxLamps, Use: use, Name: "lamp data"));
        }
        _nearest = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Nearest, TextureMagFilter.Nearest));
        var g = ctx.Globals;
        g.PublishUniform("uLightGrid", () => _grid);
        g.Publish("uLightCells", () => Sampled(_cells[_slot]));
        g.Publish("uLightIndex", () => Sampled(_index[_slot]));
        g.Publish("uLightData", () => Sampled(_data[_slot]));

        _noTiles = _ctx.CreateTexture(new TextureDesc(InternalFormat.R16, 1, 1, Use: use, Name: "lamp tiles none"));
        using (var batch = _ctx.Uploads.Begin())
        {
            batch.Write(_noTiles, 0, 0, new PixelRect(0, 0, 1, 1), stackalloc byte[2]);
        }
        g.Publish("uLampTiles", () => Sampled(Tiles?.Atlas ?? _noTiles));
    }

    /// <summary>
    /// A texture with the nearest sampler.
    /// </summary>
    SampledTexture Sampled(GpuTexture t) => new(_nearest, t.View());

    /// <summary>
    /// The textures of this frame's slot, for a compute pass that binds them itself (the probe trace).
    /// </summary>
    internal (GpuTexture Cells, GpuTexture Index, GpuTexture Data) Current => (_cells[_slot], _index[_slot], _data[_slot]);

    /// <summary>
    /// The sampler for <see cref="Current"/>'s textures.
    /// </summary>
    internal GpuSampler NearestSampler => _nearest;

    /// <summary>
    /// The lamp in row <paramref name="k"/> of this frame's data (<see cref="InGrid"/> rows).
    /// </summary>
    internal WorldLight RowLamp(int k) => Lamp(_near[k].Lamp);

    /// <summary>
    /// The lamps' tiles, for a compute pass that binds them itself.
    /// </summary>
    internal GpuTexture TilesTexture => Tiles?.Atlas ?? _noTiles;

    /// <summary>
    /// This frame's <c>uLightGrid</c> (w 0: no lamps).
    /// </summary>
    internal Vector4 Grid => _grid;

    /// <summary>
    /// The emitter id of a lamp fixture's placement this frame (0: none binned).
    /// </summary>
    internal uint Emitter(string placementId) => _emitters.GetValueOrDefault(placementId);

    #endregion

    #region Runtime buildings

    /// <summary>
    /// Shows the lamps of a building placed during play, replacing any it had (the host calls it when the building is complete).
    /// </summary>
    public void SetRuntime(string building, IEnumerable<WorldLight> lights)
    {
        WorldLight[] shown = [.. lights.Where(l => l.Intensity > 0 && l.Radius > 0)];
        if (_runtime.TryGetValue(building, out var old) && old.AsSpan().SequenceEqual(shown)) return;   // unchanged: no rebuild of the lamp list
        _runtime[building] = shown;
        _runtimeChanged = true;
    }

    /// <summary>
    /// The factor on a placed building's lamps (docs/formats/lights.md "When a light is on": the game's per-update power scale, the building's power
    /// share); at 0 or below they are hidden. 1 until set. <paramref name="fires"/> is the factor of its fires while <see cref="DayFires"/> keeps
    /// them lit: the same without the hour's share in it.
    /// </summary>
    public void SetRuntimePower(string building, float factor, float fires) => _runtimePower[building] = (factor, fires);

    /// <summary>
    /// Hides the lamps of a building placed during play (it was removed).
    /// </summary>
    public void RemoveRuntime(string building)
    {
        _runtimeChanged |= _runtime.Remove(building);
        _runtimePower.Remove(building);
    }

    /// <summary>
    /// Hides every placed building's lamps (a loaded save replaces the world).
    /// </summary>
    public void ClearRuntime()
    {
        _runtimeChanged |= _runtime.Count > 0;
        _runtime.Clear();
        _runtimePower.Clear();
    }

    /// <summary>
    /// The power factor of lamp <paramref name="i"/>: 1 for the world's, the building's factor for a placed building's (its placement id is the
    /// building id).
    /// </summary>
    float PowerFactor(int i)
    {
        if (i < 0) return _fires[~i].Factor;
        if (i < _worldCount || i >= _lamps!.Length) return 1;

        var (lamps, fires) = _runtimePower.GetValueOrDefault(_lamps[i].PlacementId, (1, 1));
        return DayFires.Keeps(_lamps[i]) ? fires : lamps;
    }

    /// <summary>
    /// The daylight <paramref name="l"/> is switched by: none for one the switches keep lit by day (<see cref="InteriorAllDay"/>,
    /// <see cref="DayFires"/>), else <paramref name="daylight"/>.
    /// </summary>
    float DaylightFor(WorldLight l, float daylight) => l.Interior && InteriorAllDay || DayFires.Keeps(l) ? 0 : daylight;

    /// <summary>
    /// Whether a world lamp belongs to a building whose lamps <see cref="SetRuntime"/> replaced (a repaired town house): its key, or a prefix before
    /// a "/".
    /// </summary>
    bool Replaced(WorldLight l)
    {
        var id = l.PlacementId.AsSpan();
        var lookup = _runtime.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.ContainsKey(id)) return true;
        for (int i = 0; i < id.Length; i++)
            if (id[i] == '/' && lookup.ContainsKey(id[..i])) return true;
        return false;
    }

    #endregion

    #region Emissive parts

    /// <summary>
    /// The lamps' indices by placement, rebuilt with the lamp list, for <see cref="EmissiveDark"/>.
    /// </summary>
    Dictionary<string, List<int>> _byPlacement = [];

    /// <summary>
    /// The daylight factor of the last update, for <see cref="EmissiveDark"/>.
    /// </summary>
    float _switchDaylight;

    /// <summary>
    /// Whether the EMISSIVE parts of placement <paramref name="placement"/> are dark now: it has lamps and none is switched on. The game's lights
    /// switch (Building slot 140,
    /// <c>FUN_14029aa10</c>) sets every emissive part's <c>brightness</c> to 1 while on and 0 while off, and a building with no lights keeps 1
    /// (docs/formats/lights.md, "Emissive parts"). Night lamps are switched on when it is not daytime (daylight factor 0, slot 164), not at the light
    /// pass's 0.1.
    /// </summary>
    public bool EmissiveDark(string placement)
    {
        if (_lamps is null || !_byPlacement.TryGetValue(placement, out var list)) return false;
        foreach (int i in list)
        {
            var l = _lamps[i];
            if (WorldLights.IsLit(l, DaylightFor(l, _switchDaylight > 0 ? 1 : 0)) && PowerFactor(i) > 0) return false;
        }
        return true;
    }

    #endregion

    #region Lamp list

    /// <summary>
    /// Lamp <paramref name="i"/> of this frame: the world's and placed buildings', then <see cref="Moving"/>; below 0, the merged fires
    /// (<see cref="MergedFires"/>, by the complement).
    /// </summary>
    WorldLight Lamp(int i) => i < 0 ? _fires[~i].Light : i < _lamps!.Length ? _lamps[i] : Moving[i - _lamps.Length];

    /// <summary>
    /// This frame's moving lamps (lanterns carried by characters), filled by the frame before <see cref="Update"/>.
    /// </summary>
    public List<WorldLight> Moving { get; } = [];

    /// <summary>
    /// Takes the world's lamps off the worker once it has finished (null until then; a faulted load leaves none).
    /// </summary>
    WorldLight[]? LoadWorld()
    {
        if (!_loading.IsCompleted) return null;
        if (_loading.IsFaulted) Console.Error.WriteLine($"lamps     not loaded: {_loading.Exception?.InnerException?.Message}");
        _world = _loading.IsFaulted ? [] : _loading.Result;
        Console.WriteLine($"lamps     {_world.Length} lights ({_world.Count(l => l.Interior)} interior)");
        _runtimeChanged = true;
        return _world;
    }

    /// <summary>
    /// Rebuilds the lamp list (the world's lamps that no placed building replaced, then the placed buildings') and its placement index.
    /// </summary>
    WorldLight[] RebuildLamps(WorldLight[] world)
    {
        WorldLight[] kept = _runtime.Count == 0 ? world : [.. world.Where(l => !Replaced(l))];
        _worldCount = kept.Length;
        _lamps = _runtime.Count == 0 ? world : [.. kept, .. _runtime.Values.SelectMany(r => r)];
        _runtimeChanged = false;
        var index = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 0; i < _lamps.Length; i++)
        {
            if (!index.TryGetValue(_lamps[i].PlacementId, out var list)) index[_lamps[i].PlacementId] = list = [];
            list.Add(i);
        }

        _byPlacement = index;
        _lampCovered = new sbyte[_lamps.Length];
        _turning.Clear();
        for (int i = 0; i < _lamps.Length; i++)
            if (_lamps[i].Joints is not null) _turning.Add(i, new TurningLamp(_lamps[i]));
        if (_turning.Count > 0 && ReferenceEquals(_lamps, world)) _lamps = [.. world];   // TurnLamps replaces them in the list
        BuildBounds(_lamps);
        return _lamps;
    }

    /// <summary>
    /// The lamps of the list that hang from turning parts (<see cref="WorldLight.Joints"/>: a turret's on its gun), by index.
    /// </summary>
    readonly Dictionary<int, TurningLamp> _turning = [];

    /// <summary>
    /// A lamp on a turning part.
    /// </summary>
    sealed class TurningLamp(WorldLight placed)
    {
        /// <summary>
        /// The lamp as its building was placed.
        /// </summary>
        public readonly WorldLight Placed = placed;

        /// <summary>
        /// The turn the lamp in the list has.
        /// </summary>
        public Matrix4x4 Turn = Matrix4x4.Identity;

        /// <summary>
        /// Whether it turned this frame.
        /// </summary>
        public bool Moved;
    }

    /// <summary>
    /// Turns the lamps on turning parts as the parts are drawn (<see cref="JointPoses.TurnOf"/>); one that did not turn stays the same lamp, so its
    /// shadow tile is kept.
    /// </summary>
    void TurnLamps(WorldObjectRenderer? objects)
    {
        if (_turning.Count == 0 || objects is null) return;

        foreach (var (i, lamp) in _turning)
        {
            var turn = objects.Joints.TurnOf(lamp.Placed.PlacementId, lamp.Placed.Joints!);
            lamp.Moved = turn != lamp.Turn;
            if (!lamp.Moved) continue;

            lamp.Turn = turn;
            _lamps![i] = lamp.Placed.Turned(turn);
        }
    }

    /// <summary>
    /// Groups <paramref name="lamps"/> by <see cref="BucketSize"/> and packs each bucket's X/Z bounds into contiguous, SIMD-padded slices of
    /// <see cref="_minX"/>..<see cref="_maxZ"/> (<see cref="float.NaN"/> in tail lanes so they never match).
    /// </summary>
    void BuildBounds(WorldLight[] lamps)
    {
        var grouped = new Dictionary<(int X, int Z), List<int>>();
        var large = new List<int>();
        float maxRadius = 0;
        for (int i = 0; i < lamps.Length; i++)
        {
            var l = lamps[i];
            float reach = l.Reach;
            if (reach > BucketSize || !float.IsFinite(l.Position.X) || !float.IsFinite(l.Position.Z))
            {
                large.Add(i);
                continue;
            }

            if (reach > maxRadius) maxRadius = reach;
            var key = ((int)MathF.Floor(l.Position.X / BucketSize), (int)MathF.Floor(l.Position.Z / BucketSize));
            if (!grouped.TryGetValue(key, out var list)) grouped[key] = list = [];
            list.Add(i);
        }

        int width = Vector<float>.Count;
        int total = PaddedLength(large.Count, width);
        foreach (var list in grouped.Values) total += PaddedLength(list.Count, width);

        var minX = new float[total];
        var maxX = new float[total];
        var minZ = new float[total];
        var maxZ = new float[total];
        var lampIndex = new int[total];
        var buckets = new Dictionary<(int X, int Z), (int Start, int Count)>(grouped.Count);
        int cursor = 0;
        foreach (var (key, list) in grouped)
            buckets[key] = PackSlice(list, lamps, width, minX, maxX, minZ, maxZ, lampIndex, ref cursor);

        (_largeStart, _largeCount) = PackSlice(large, lamps, width, minX, maxX, minZ, maxZ, lampIndex, ref cursor);
        _buckets = buckets;
        _maxBucketRadius = maxRadius;
        _minX = minX;
        _maxX = maxX;
        _minZ = minZ;
        _maxZ = maxZ;
        _lampIndex = lampIndex;
    }

    /// <summary>
    /// Rounds <paramref name="count"/> up to a multiple of <paramref name="width"/> (0 stays 0).
    /// </summary>
    static int PaddedLength(int count, int width) => count == 0 ? 0 : (count + width - 1) / width * width;

    /// <summary>
    /// Copies one bucket's lamp bounds and indices into the SoA arrays starting at <paramref name="cursor"/>, padding tail lanes with
    /// <see cref="float.NaN"/>.
    /// </summary>
    static (int Start, int Count) PackSlice(List<int> list, WorldLight[] lamps, int width, float[] minX, float[] maxX, float[] minZ, float[] maxZ,
        int[] lampIndex, ref int cursor)
    {
        int start = cursor, padded = PaddedLength(list.Count, width);
        for (int k = 0; k < list.Count; k++)
        {
            int idx = list[k];
            var l = lamps[idx];
            float reach = l.Reach;
            int at = start + k;
            minX[at] = l.Position.X - reach;
            maxX[at] = l.Position.X + reach;
            minZ[at] = l.Position.Z - reach;
            maxZ[at] = l.Position.Z + reach;
            lampIndex[at] = idx;
        }

        for (int k = list.Count; k < padded; k++)
        {
            int at = start + k;
            minX[at] = maxX[at] = minZ[at] = maxZ[at] = float.NaN;
        }

        cursor += padded;
        return (start, padded);
    }

    #endregion

    #region Binning

    /// <summary>
    /// Cached enclosing convex footprints simplified to at most <see cref="MaxRoomEdges"/> edges for rooms whose trigger hull exceeds the
    /// shader's edge limit, keyed by <see cref="InteriorVolume"/> so unloaded rooms are collected automatically and steady-state frames allocate
    /// nothing.
    /// </summary>
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<InteriorVolume, Vector2[]> _simplifiedRooms = new();

    /// <summary>
    /// Bins the lamps around <paramref name="eye"/> for this frame (the pulsing and shimmering ones at their power now). <paramref name="daylight"/>
    /// is the game's daylight factor (<see cref="WorldLights.DaylightFactor"/>): night-only lamps are left out above
    /// <see cref="WorldLights.NightDaylightLimit"/> (but for those <see cref="DaylightFor"/> keeps).
    /// </summary>
    public void Update(Vector3 eye, WorldObjectRenderer? objects = null, float daylight = 0)
    {
        _slot = _ctx.Frame.Slot;
        _switchDaylight = daylight;
        if (objects is not null) objects.EmissiveDark ??= EmissiveDark;
        _grid = default;
        InGrid = 0;
        LightingChanged = false;
        _emitters.Clear();
        if (!Enabled)
        {
            TrackLampChange(0, Vector3.Zero);
            return;
        }

        WorldLight[]? world = _world ?? LoadWorld();
        if (world is null) return;

        WorldLight[] lamps = _runtimeChanged || _lamps is null ? RebuildLamps(world) : _lamps;
        TurnLamps(objects);
        int count = lamps.Length + Moving.Count;
        if (count == 0)
        {
            TrackLampChange(0, Vector3.Zero);
            return;
        }

        float x0 = MathF.Floor(eye.X / CellSize) * CellSize - Cells / 2 * CellSize;
        float z0 = MathF.Floor(eye.Z / CellSize) * CellSize - Cells / 2 * CellSize;
        CollectNear(eye, x0, z0, objects, daylight);
        if (_near.Count == 0)
        {
            TrackLampChange(0, Vector3.Zero);
            return;
        }

        TrackLampChange(_near.Count, FillLampRows(objects));
        if (!BinIntoCells(x0, z0))
        {
            _grid = default;
            return;
        }

        UploadGrid();
        _grid = new Vector4(x0, z0, CellSize, Cells);
        InGrid = _near.Count;
    }

    /// <summary>
    /// Updates <see cref="LightingChanged"/> from this frame's binned lamp count and summed radiance at rest.
    /// </summary>
    void TrackLampChange(int count, Vector3 sumRadiance)
    {
        float scale = MathF.Max(sumRadiance.Length(), _lastLampRadiance.Length());
        LightingChanged = _hadLampSample && ((count == 0) != (_lastLampCount == 0)
            || Vector3.Distance(sumRadiance, _lastLampRadiance) > 0.08f * scale + 0.05f);
        (_hadLampSample, _lastLampCount, _lastLampRadiance) = (true, count, sumRadiance);
    }

    /// <summary>
    /// The lamps that reach the grid around <paramref name="eye"/> (from <paramref name="x0"/>, <paramref name="z0"/>) and are lit now, crowded
    /// fires as one, the nearest first, as many as <see cref="MaxLamps"/> and the index allow; each kept lamp with a room or standalone fixture gets
    /// an emitter id.
    /// </summary>
    void CollectNear(Vector3 eye, float x0, float z0, WorldObjectRenderer? objects, float daylight)
    {
        GatherCandidates(eye, x0, z0, objects, daylight);
        MergeCrowdedFires(eye, x0, z0);
        KeepNearest();
    }

    /// <summary>
    /// Replaces the candidates that are crowded fires with their merged lamps (<see cref="MergedFires"/>).
    /// </summary>
    void MergeCrowdedFires(Vector3 eye, float x0, float z0)
    {
        _fires.Clear();
        foreach (var (lamp, room, _, _) in _candidates) _fires.Note(Lamp(lamp), room is null, PowerFactor(lamp));
        if (!_fires.Merge()) return;

        int kept = 0;
        for (int c = 0; c < _candidates.Count; c++)
            if (!_fires.Absorbed(c)) _candidates[kept++] = _candidates[c];

        _candidates.RemoveRange(kept, _candidates.Count - kept);
        for (int m = 0; m < _fires.Count; m++) AddCandidate(~m, _fires[m].Light, null, eye, x0, z0);
    }

    /// <summary>
    /// Every lamp that reaches the grid and is lit now into <see cref="_candidates"/>, with how far the eye is outside its reach (X/Z) and its
    /// cells; an interior lamp or an indoor fixture (<see cref="WorldLight.ContainerId"/>) only with its room.
    /// </summary>
    void GatherCandidates(Vector3 eye, float x0, float z0, WorldObjectRenderer? objects, float daylight)
    {
        float x1 = x0 + Cells * CellSize, z1 = z0 + Cells * CellSize;
        _candidates.Clear();
        GatherStaticCandidates(eye, x0, x1, z0, z1, objects, daylight);

        int movingBase = _lamps!.Length;
        for (int m = 0; m < Moving.Count; m++)
        {
            var l = Moving[m];
            if (l.Position.X + l.Radius < x0 || l.Position.X - l.Radius > x1
                || l.Position.Z + l.Radius < z0 || l.Position.Z - l.Radius > z1) continue;
            ConsiderCandidate(movingBase + m, l, eye, x0, z0, objects, daylight);
        }
    }

    /// <summary>
    /// SIMD AABB test over only the spatial buckets overlapping the light grid (plus any oversized lamps in <see cref="_largeCount"/>), forwarding
    /// hits to <see cref="ConsiderCandidate"/>.
    /// </summary>
    void GatherStaticCandidates(Vector3 eye, float x0, float x1, float z0, float z1, WorldObjectRenderer? objects, float daylight)
    {
        if (_minX.Length == 0) return;

        var vx0 = new Vector<float>(x0);
        var vx1 = new Vector<float>(x1);
        var vz0 = new Vector<float>(z0);
        var vz1 = new Vector<float>(z1);
        ref float minX = ref MemoryMarshal.GetArrayDataReference(_minX);
        ref float maxX = ref MemoryMarshal.GetArrayDataReference(_maxX);
        ref float minZ = ref MemoryMarshal.GetArrayDataReference(_minZ);
        ref float maxZ = ref MemoryMarshal.GetArrayDataReference(_maxZ);
        ref int lampIndex = ref MemoryMarshal.GetArrayDataReference(_lampIndex);

        if (_buckets.Count > 0)
        {
            float pad = _maxBucketRadius + 1;
            int bx0 = (int)MathF.Floor((x0 - pad) / BucketSize), bx1 = (int)MathF.Floor((x1 + pad) / BucketSize);
            int bz0 = (int)MathF.Floor((z0 - pad) / BucketSize), bz1 = (int)MathF.Floor((z1 + pad) / BucketSize);
            for (int bz = bz0; bz <= bz1; bz++)
                for (int bx = bx0; bx <= bx1; bx++)
                    if (_buckets.TryGetValue((bx, bz), out var slice))
                        ScanSlice(slice.Start, slice.Count, vx0, vx1, vz0, vz1, ref minX, ref maxX, ref minZ, ref maxZ, ref lampIndex, eye, x0, z0,
                            objects, daylight);
        }

        if (_largeCount > 0)
            ScanSlice(_largeStart, _largeCount, vx0, vx1, vz0, vz1, ref minX, ref maxX, ref minZ, ref maxZ, ref lampIndex, eye, x0, z0, objects,
                daylight);
    }

    /// <summary>
    /// Tests one SIMD-padded slice [<paramref name="start"/>, <paramref name="start"/> + <paramref name="count"/>) against the grid bounds and
    /// forwards every hit to <see cref="ConsiderCandidate"/>.
    /// </summary>
    void ScanSlice(int start, int count, Vector<float> vx0, Vector<float> vx1, Vector<float> vz0, Vector<float> vz1, ref float minX, ref float maxX,
        ref float minZ, ref float maxZ, ref int lampIndex, Vector3 eye, float x0, float z0, WorldObjectRenderer? objects, float daylight)
    {
        int end = start + count, step = Vector<float>.Count;
        for (int i = start; i < end; i += step)
        {
            nuint o = (nuint)i;
            var hit = Vector.GreaterThanOrEqual(Vector.LoadUnsafe(ref maxX, o), vx0)
                & Vector.LessThanOrEqual(Vector.LoadUnsafe(ref minX, o), vx1)
                & Vector.GreaterThanOrEqual(Vector.LoadUnsafe(ref maxZ, o), vz0)
                & Vector.LessThanOrEqual(Vector.LoadUnsafe(ref minZ, o), vz1);
            if (hit == Vector<int>.Zero) continue;

            ulong mask = HitMask(hit);
            while (mask != 0)
            {
                int lane = BitOperations.TrailingZeroCount(mask);
                int index = System.Runtime.CompilerServices.Unsafe.Add(ref lampIndex, i + lane);
                ConsiderCandidate(index, _lamps![index], eye, x0, z0, objects, daylight);
                mask &= mask - 1;
            }
        }
    }

    /// <summary>
    /// Bitmask of lanes whose sign bit is set in <paramref name="hit"/> (constant-folded to a single SIMD movemask per ISA).
    /// </summary>
    static ulong HitMask(Vector<int> hit)
    {
        if (Vector512.IsHardwareAccelerated && Vector<int>.Count == 16) return hit.AsVector512().ExtractMostSignificantBits();
        if (Vector256.IsHardwareAccelerated && Vector<int>.Count == 8) return hit.AsVector256().ExtractMostSignificantBits();
        if (Vector128.IsHardwareAccelerated && Vector<int>.Count == 4) return hit.AsVector128().ExtractMostSignificantBits();
        ulong mask = 0;
        for (int lane = 0; lane < Vector<int>.Count; lane++)
            if (hit[lane] != 0) mask |= 1UL << lane;
        return mask;
    }

    /// <summary>
    /// The footprint uploaded for <paramref name="room"/>: its own when it has at most <see cref="MaxRoomEdges"/> edges, else a cached enclosing
    /// convex polygon simplified to <see cref="MaxRoomEdges"/> edges.
    /// </summary>
    internal Vector2[] RoomFootprint(InteriorVolume room) => room.Footprint.Length <= MaxRoomEdges
        ? room.Footprint
        : _simplifiedRooms.GetValue(room, static r => SimplifyEnclosingHull(r.Footprint, MaxRoomEdges));

    /// <summary>
    /// Reduces a counter-clockwise convex polygon <paramref name="hull"/> to an enclosing convex polygon with at most <paramref name="maxEdges"/>
    /// edges by repeatedly dropping the edge whose removal adds the smallest exterior triangle (extending its two neighbours to meet). Every point
    /// inside <paramref name="hull"/> remains inside the result.
    /// </summary>
    internal static Vector2[] SimplifyEnclosingHull(Vector2[] hull, int maxEdges)
    {
        if (hull.Length <= maxEdges || maxEdges < 3) return hull;

        var verts = new List<Vector2>(hull);
        while (verts.Count > maxEdges)
        {
            int n = verts.Count, best = -1;
            float bestArea = float.MaxValue;
            Vector2 bestPoint = default;
            for (int e = 0; e < n; e++)
            {
                var vPrev = verts[(e - 1 + n) % n];
                var v0 = verts[e];
                var v1 = verts[(e + 1) % n];
                var vNext = verts[(e + 2) % n];
                var d0 = v0 - vPrev;
                var d1 = vNext - v1;
                float cross = d0.X * d1.Y - d0.Y * d1.X;
                float scale = d0.Length() * d1.Length();
                if (scale <= 0 || cross <= 1e-4f * scale) continue;

                var w = v1 - v0;
                float t = (w.X * d1.Y - w.Y * d1.X) / cross;
                if (t < 0) continue;

                var p = v0 + t * d0;
                float area = 0.5f * MathF.Abs((p.X - v0.X) * w.Y - (p.Y - v0.Y) * w.X);
                if (area < bestArea)
                {
                    bestArea = area;
                    best = e;
                    bestPoint = p;
                }
            }

            if (best < 0) break;
            int next = (best + 1) % n;
            verts[best] = bestPoint;
            verts.RemoveAt(next);
        }

        return [.. verts];
    }

    /// <summary>
    /// Adds lamp <paramref name="i"/> (<paramref name="l"/>, already inside the grid) to <see cref="_candidates"/> if it is lit and passes its room
    /// check.
    /// </summary>
    void ConsiderCandidate(int i, WorldLight l, Vector3 eye, float x0, float z0, WorldObjectRenderer? objects, float daylight)
    {
        if (DebugOff.Count > 0 && DebugOff.Contains(i)) return;
        if (!WorldLights.IsLit(l, DaylightFor(l, daylight)) || PowerFactor(i) <= 0) return;

        string? owner = l.Interior ? l.PlacementId : l.ContainerId;
        var room = owner is null ? null : RoomOf(l, objects);

        // An unloaded or degenerate room must not turn its lights into unbounded outdoor lamps.
        if (owner is not null && (room is null || room.Footprint.Length < 3 || RoomFootprint(room).Length > MaxRoomEdges)) return;

        // A closed building's indoor lamps stay off (matches original FUN_14054b130); uncovered rooftop lights stay lit.
        if (room is not null && objects is not null && objects.IsClosedBuilding(room.PlacementId) && (l.Interior || LampCovered(i, l.Position, room)))
            return;

        // A light goes with its building's meshes and flame: no pool of light from a torch the view does not show.
        if (objects is not null && objects.LightHidden(l)) return;

        AddCandidate(i, l, room, eye, x0, z0);
    }

    /// <summary>
    /// Adds lamp <paramref name="i"/> to <see cref="_candidates"/> with how far the eye is outside its reach (X/Z) and the grid cells it covers.
    /// </summary>
    void AddCandidate(int i, WorldLight l, InteriorVolume? room, Vector3 eye, float x0, float z0)
    {
        float dx = l.Position.X - eye.X, dz = l.Position.Z - eye.Z;
        float outside = MathF.Max(MathF.Sqrt(dx * dx + dz * dz) - l.Radius, 0);
        _candidates.Add((i, room, outside, CellCount(l, x0, z0)));
    }

    /// <summary>
    /// Whether lamp <paramref name="index"/> lies under <paramref name="room"/>'s ceiling/roof collision, cached per static lamp.
    /// </summary>
    bool LampCovered(int index, Vector3 position, InteriorVolume room)
    {
        if ((uint)index >= (uint)_lampCovered.Length) return room.Covered(position);
        sbyte cached = _lampCovered[index];
        if (cached != 0) return cached > 0;

        bool covered = room.Covered(position);
        _lampCovered[index] = covered ? (sbyte)1 : (sbyte)-1;
        return covered;
    }

    /// <summary>
    /// The loaded room of lamp <paramref name="l"/>: an interior lamp's is the building prefix of its placement id, an indoor fixture's its parent
    /// (<see cref="WorldLight.ContainerId"/>), which in a town building is the level building's bare instance id.
    /// </summary>
    static InteriorVolume? RoomOf(WorldLight l, WorldObjectRenderer? objects) =>
        l.Interior ? objects?.InteriorFor(l.PlacementId) : objects?.ContainerFor(l.ContainerId!, l.Position);

    /// <summary>
    /// <see cref="_candidates"/> nearest first into <see cref="_near"/>, while fewer than <see cref="MaxLamps"/> and while their cells fit the index
    /// (<see cref="BinIntoCells"/>): a crowded grid leaves out its farthest lamps instead of all of them.
    /// </summary>
    void KeepNearest()
    {
        _candidates.Sort(CompareCandidates);
        _near.Clear();
        int entries = 0;
        foreach (var (lamp, room, _, cells) in _candidates)
        {
            if (_near.Count >= MaxLamps) break;
            if (entries + cells > IndexWidth * IndexRows) continue;

            entries += cells;
            _near.Add((lamp, room));
            var placed = Lamp(lamp);
            string placement = placed.PlacementId;
            if (placement.Length > 0 && (room is not null || placed.OwnFixture) && !_emitters.ContainsKey(placement))
                _emitters.Add(placement, (uint)_emitters.Count + 1);
        }
    }

    /// <summary>
    /// Nearest first (how far the eye is outside the reach), then by lamp number, so equal distances keep a stable order.
    /// </summary>
    static int CompareCandidates((int Lamp, InteriorVolume? Room, float Distance, int CellCount) a,
        (int Lamp, InteriorVolume? Room, float Distance, int CellCount) b)
    {
        int byDistance = a.Distance.CompareTo(b.Distance);
        return byDistance != 0 ? byDistance : a.Lamp.CompareTo(b.Lamp);
    }

    /// <summary>
    /// The grid cells (from <paramref name="x0"/>, <paramref name="z0"/>) a lamp's reach overlaps: its entries in the index (<see cref="BinIntoCells"/>).
    /// </summary>
    static int CellCount(WorldLight l, float x0, float z0)
    {
        int cx0 = Math.Max((int)MathF.Floor((l.Position.X - l.Radius - x0) / CellSize), 0);
        int cx1 = Math.Min((int)MathF.Floor((l.Position.X + l.Radius - x0) / CellSize), Cells - 1);
        int cz0 = Math.Max((int)MathF.Floor((l.Position.Z - l.Radius - z0) / CellSize), 0);
        int cz1 = Math.Min((int)MathF.Floor((l.Position.Z + l.Radius - z0) / CellSize), Cells - 1);
        return cx1 < cx0 || cz1 < cz0 ? 0 : (cx1 - cx0 + 1) * (cz1 - cz0 + 1);
    }

    /// <summary>
    /// Writes the rows of the lamps in <see cref="_near"/>: position and radius; radiance and type; spot direction and cones; an interior lamp's room.
    /// Returns their summed radiance at rest, without the pulse or shimmer of the moment (<see cref="WorldLights.EffectFactor"/>): that flicker is
    /// no lamp switched (<see cref="LightingChanged"/>).
    /// </summary>
    Vector3 FillLampRows(WorldObjectRenderer? objects)
    {
        // The lamps' rows: position and radius; radiance (the game's power, its effect now) and type; spot direction, cos of the half cones, falloff.
        float t = (float)((EffectSeconds ?? _clock.Elapsed.TotalSeconds) * 60);
        int roomRun = 0;
        var steady = Vector3.Zero;
        for (int k = 0; k < _near.Count; k++)
        {
            var (lamp, room) = _near[k];
            var l = Lamp(lamp);
            var colour = LampWarmth.Of(l.Colour);
            float rest = l.Intensity * PowerFactor(lamp), power = rest * WorldLights.EffectFactor(l.Effect, t);
            steady += colour * rest;
            int fires = lamp < 0 ? _fires[~lamp].Fires : 1;
            float inner = MathF.Min(l.InnerAngle, l.OuterAngle), outer = MathF.Max(l.InnerAngle, l.OuterAngle);
            int row = k * DataWidth;
            _dataValues[row] = new Vector4(l.Position, l.Radius);
            // w: 1 a spot; else 1 - the number of identical fires the lamp stands for (0 for a lamp of its own), by which the shader takes its light.
            _dataValues[row + 1] = new Vector4(colour * power, l.Type == WorldLightType.Spot ? 1 : 1 - fires);
            _dataValues[row + 2] = new Vector4(l.Direction, MathF.Cos(outer * 0.5f));
            float falloff = l.Falloff > 0 ? l.Falloff : 1;
            var footprint = room is null ? null : RoomFootprint(room);
            _dataValues[row + 3] = new Vector4(MathF.Cos(inner * 0.5f), falloff, footprint?.Length ?? 0, Emitter(l.PlacementId));

            var tile = Tiles is { } shadows ? TileFor(shadows, lamp, l, room, objects) : default;
            _dataValues[row + 4] = new Vector4(room is null ? 0 : room.YMin - RoomMargin, room is null ? 0 : room.YMax + RoomMargin, tile.X, tile.Y);

            // A run of lamps sharing the exact same room can reuse one footprint check per surface point.
            if (k == 0 || !ReferenceEquals(room, _near[k - 1].Room)) roomRun = k + 1;
            _dataValues[row + 5] = new Vector4(Gi.LampTiles.SourceRadius(l), roomRun, 0, 0);
            if (footprint is not null) FillRoomEdges(row, footprint);
        }

        return steady;
    }

    /// <summary>
    /// The lamp's place in the visibility cache: a carried lamp's, and one's that turned this frame, is traced whole this frame. A lamp that came to
    /// rest keeps such a place until its own is filled (<see cref="RefreshTiles"/>), so it does not go dark for a moment.
    /// </summary>
    Vector2 TileFor(Gi.LampTiles shadows, int lamp, WorldLight l, InteriorVolume? room, WorldObjectRenderer? objects)
    {
        if (lamp >= _lamps!.Length) return shadows.PlaceMoving(l, objects);
        if (Turned(lamp)) return shadows.PlaceMoving(l, objects, turning: true);

        var tile = shadows.Place(l, TileReach, room, objects);
        return Gi.LampTiles.Waits(tile) && _turning.ContainsKey(lamp) && shadows.PlaceMoving(l, objects, turning: true) is { Y: not 0 } now ? now : tile;
    }

    /// <summary>
    /// Whether lamp <paramref name="lamp"/> is on a turning part that turned this frame.
    /// </summary>
    bool Turned(int lamp) => _turning.Count > 0 && _turning.TryGetValue(lamp, out var turning) && turning.Moved;

    /// <summary>
    /// The height band of an interior lamp's room and the inward normal and offset of each footprint edge, from row <paramref name="row"/> on.
    /// </summary>
    void FillRoomEdges(int row, Vector2[] footprint)
    {
        for (int e = 0; e < footprint.Length; e++)
        {
            var edge = RoomEdge(footprint, e, Vector2.Zero);
            _dataValues[row + 6 + e] = new Vector4(edge.X, edge.Y, RoomMargin - edge.Z, 0);
        }
    }

    /// <summary>
    /// Edge <paramref name="e"/> of a room's footprint (counter-clockwise, so inside is on its left): its inward normal, and that normal's product
    /// with a point on it measured from <paramref name="origin"/>. Zero for an edge without length.
    /// </summary>
    internal static Vector3 RoomEdge(Vector2[] footprint, int e, Vector2 origin)
    {
        var along = footprint[(e + 1) % footprint.Length] - footprint[e];
        var inward = along.LengthSquared() > 1e-8f ? Vector2.Normalize(new Vector2(-along.Y, along.X)) : Vector2.Zero;
        return new Vector3(inward, Vector2.Dot(inward, footprint[e] - origin));
    }

    /// <summary>
    /// Lists each grid cell's lamps into the index: counted, then placed. False when they do not fit the index.
    /// </summary>
    bool BinIntoCells(float x0, float z0)
    {
        // Each cell lists the lamps whose reach overlaps it (counted, then placed).
        Array.Clear(_counts);
        for (int pass = 0; pass < 2; pass++)
        {
            int total = 0;
            if (pass == 1)
            {
                for (int c = 0; c < _counts.Length; c++)
                {
                    _cellValues[c * 2] = total;
                    _cellValues[c * 2 + 1] = 0;
                    total += _counts[c];
                }

                if (total > IndexWidth * IndexRows) return false;
            }

            for (int k = 0; k < _near.Count; k++)
            {
                var l = Lamp(_near[k].Lamp);
                int cx0 = Math.Max((int)MathF.Floor((l.Position.X - l.Radius - x0) / CellSize), 0);
                int cx1 = Math.Min((int)MathF.Floor((l.Position.X + l.Radius - x0) / CellSize), Cells - 1);
                int cz0 = Math.Max((int)MathF.Floor((l.Position.Z - l.Radius - z0) / CellSize), 0);
                int cz1 = Math.Min((int)MathF.Floor((l.Position.Z + l.Radius - z0) / CellSize), Cells - 1);
                for (int cz = cz0; cz <= cz1; cz++)
                    for (int cx = cx0; cx <= cx1; cx++)
                    {
                        int c = cz * Cells + cx;
                        if (pass == 0)
                        {
                            _counts[c]++;
                            continue;
                        }

                        int at = (int)_cellValues[c * 2] + (int)_cellValues[c * 2 + 1];
                        _indexValues[at] = k;
                        _cellValues[c * 2 + 1]++;
                    }
            }
        }

        return true;
    }

    /// <summary>
    /// Patches newly filled or resized lamp-tile placements from <see cref="Gi.LampTiles.Fill"/> into this frame's lamp-row texture before probes
    /// and the scene read it, so a newly lit lamp uses its shadow tile on its first frame without flashing unshadowed.
    /// </summary>
    public void RefreshTiles()
    {
        if (Tiles is not { FilledLast: > 0 } shadows || InGrid == 0 || _lamps is null) return;

        bool changed = false;
        for (int k = 0; k < _near.Count; k++)
        {
            int lamp = _near[k].Lamp;
            if (lamp >= _lamps.Length || Turned(lamp)) continue;

            var tile = shadows.TileOf(Lamp(lamp));
            if (Gi.LampTiles.Waits(tile) && _turning.ContainsKey(lamp)) continue;

            int slot = k * DataWidth + 4;
            var cur = _dataValues[slot];
            if (cur.Z == tile.X && cur.W == tile.Y) continue;

            _dataValues[slot] = new Vector4(cur.X, cur.Y, tile.X, tile.Y);
            changed = true;
        }
        if (!changed) return;

        using var batch = _ctx.Uploads.Begin();
        var rows = new PixelRect(0, 0, DataWidth, (uint)_near.Count);
        batch.Write(_data[_slot], 0, 0, rows, MemoryMarshal.AsBytes(_dataValues.AsSpan(0, _near.Count * DataWidth)));
    }

    /// <summary>
    /// Uploads this frame's cell, index and lamp-row textures.
    /// </summary>
    void UploadGrid()
    {
        var full = new PixelRect(0, 0, Cells, Cells);
        using (var batch = _ctx.Uploads.Begin())
        {
            batch.Write(_cells[_slot], 0, 0, full, MemoryMarshal.AsBytes(_cellValues.AsSpan()));
            batch.Write(_index[_slot], 0, 0, new PixelRect(0, 0, IndexWidth, IndexRows), MemoryMarshal.AsBytes(_indexValues.AsSpan()));
            var rows = new PixelRect(0, 0, DataWidth, (uint)_near.Count);
            batch.Write(_data[_slot], 0, 0, rows, MemoryMarshal.AsBytes(_dataValues.AsSpan(0, _near.Count * DataWidth)));

        }
    }

    #endregion

    /// <summary>
    /// A line for the log: the lamps and those around the eye.
    /// </summary>
    public string Describe()
    {
        if (_lamps is null) return "loading";

        string merged = _fires.Count > 0 ? $", {_fires.Fires} fires merged into {_fires.Count}" : "";
        return $"{_lamps.Length} lamps, {InGrid} around the eye{merged}" + (Enabled ? "" : ", off");
    }

    /// <summary>
    /// Frees the per-frame textures.
    /// </summary>
    public void Dispose()
    {
        foreach (var t in _cells.Concat(_index).Concat(_data)) t.Dispose();
        _noTiles.Dispose();
    }
}