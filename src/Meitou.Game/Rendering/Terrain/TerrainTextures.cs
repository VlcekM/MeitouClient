using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;
using Meitou.Data.World;

using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// GPU resources for texturing the terrain (docs/formats/terrain.md, "How the terrain is textured"), streamed to
/// follow the camera: the biome layer textures of every biome that <c>blendinfo.dat</c> lists in a cell within the
/// material distance of the eye (far arrays holding every such texture pair at a quarter size, and near arrays whose few slots go to the pairs used
/// near the eye at full size, least recently needed evicted first), a parameter texture with one row per biome, the cell table (what each biome slot
/// of a cell is right now: a row, "still loading" or unused), the world blend map, and windows of the overlay and
/// colour maps that move with the eye. Decoding runs on worker threads; every upload is made on the thread that calls
/// <see cref="Update"/>, in steps through an <see cref="UploadQueue"/>. Native textures (phase 8), sampled as their GL versions were
/// (<see cref="TerrainTexture"/>).
/// </summary>
public sealed unsafe class TerrainTextures : IDisposable
{
    #region Construction

    /// <summary>
    /// <c>MEITOU_METAL_PRIVATE_STATIC=1</c>: the static textures are made private to the GPU.
    /// </summary>
    static readonly bool PrivateStatics = Environment.GetEnvironmentVariable("MEITOU_METAL_PRIVATE_STATIC") == "1";

    /// <summary>
    /// The native GPU API every texture is made with (phase 8: no GL texture of its own).
    /// </summary>
    public IGpuContext Gpu { get; }

    /// <summary>
    /// The install the layers and maps are read from.
    /// </summary>
    readonly GameInstall _install;

    /// <summary>
    /// Each BIOMES record's index colour by its string id, for live biome patch derivation (<see cref="FollowBiomes"/>).
    /// </summary>
    readonly IReadOnlyDictionary<string, uint> _biomeColours;

    /// <summary>
    /// Finds the layer images by name.
    /// </summary>
    readonly AssetLocator _assets;

    /// <summary>
    /// The base and maximum near layer sides, the far layers' side and mip levels, and the active per-size near array tiers (at most
    /// <see cref="MaxNearTiers"/>, dynamically promoted by screen-space distance).
    /// </summary>
    readonly int _baseLayerSize, _layerSize, _farSize, _farLevels;

    /// <summary>
    /// Per-size near array tiers, ordered from smallest to largest (<see cref="_layerSize"/>).
    /// </summary>
    readonly NearTier[] _tiers;

    /// <summary>
    /// The blend information: the cells and their biome slots.
    /// </summary>
    readonly BlendInfoFile _info;

    /// <summary>
    /// The textures: the far layer arrays, the heights, the relief, the parameters, the cell table, the blend map, the overlay and colour
    /// windows, the ground colour and the world colour (null until made, or when they could not be). Near layer arrays live on <see cref="_tiers"/>.
    /// </summary>
    TerrainTexture? _diffuseFar, _normalFar, _heightArray, _reliefTexture, _paramTexture, _cellTexture, _blendTexture,
        _overlayTexture, _colourTexture, _groundTexture, _giGroundTexture, _worldColourTexture;

    /// <summary>
    /// How soft each ground texture is, for the marks feet and bodies leave (the ground trails).
    /// </summary>
    readonly GroundSoftness _softness;

    /// <summary>
    /// Problems for the log (missing files, failed allocations).
    /// </summary>
    public List<string> Messages { get; } = [];

    /// <summary>
    /// Pairs the biomes' layers and sizes the arrays; the textures are made by <see cref="Create"/>.
    /// </summary>
    TerrainTextures(IGpuContext gpu, GameInstall install, IReadOnlyDictionary<string, uint> biomeColours, AssetLocator assets, BlendInfoFile info,
        BiomeTerrain[] all, int layerSize, int baseLayerSize, MapWindows? maps)
    {
        Gpu = gpu;
        this._install = install;
        _biomeColours = biomeColours;
        _softness = new GroundSoftness(install, Meitou.Data.LoadOrder.FromInstall(install).Entries.Select(e => e.Name));
        this._assets = assets;
        this._info = info;
        this._layerSize = Math.Max(layerSize, 16);
        this._baseLayerSize = Math.Clamp(baseLayerSize, 16, _layerSize);
        _mapWindows = maps;
        _farSize = Math.Min(Math.Max(_baseLayerSize >> FarShift, 4), MaxFarSize);
        _farLevels = (int)Math.Log2(_farSize) + 1;
        _tiers = BuildNearTiers(_farSize, _layerSize);
        CellsX = info.CellsX;
        CellsZ = info.CellsZ;
        AddBiomes(all);
        _state = new BiomeState[_biomes.Count];
        PairBiomeLayers();
        FarSlots = Math.Min(_pairs.Count, MaxFarLayers);
        _farCapacity = Math.Min(InitialFarSlots, FarSlots);
        foreach (var tier in _tiers)
        {
            tier.InitialSlots = InitialNearFor(tier.Size, tier.Index == 0 && _tiers.Length > 1);
            tier.Step = StepFor(tier.Size, _tiers.Length > 1);
            bool eager = tier.PairCount > 0 && tier.Index == 0;
            tier.Capacity = eager ? Math.Min(tier.PairCount, Math.Min(tier.InitialSlots, NearSlotLimit(tier))) : 0;
            tier.Owner = new Pair?[tier.Capacity];
        }
    }

    /// <summary>
    /// Builds up to <see cref="MaxNearTiers"/> doubling near tiers ending at <paramref name="maxSize"/>, starting strictly above
    /// <paramref name="farSize"/> so every near tier provides finer detail than the far fallback (e.g. 1024/2048 for vanilla 2K, 1024/2048/4096
    /// for 4K packs, 2048/4096/8192 for 8K packs).
    /// </summary>
    static NearTier[] BuildNearTiers(int farSize, int maxSize)
    {
        int minSize = Math.Min(maxSize, Math.Max(farSize * 2, maxSize >> (MaxNearTiers - 1)));
        var list = new List<NearTier>(MaxNearTiers);
        for (int size = minSize; size <= maxSize && list.Count < MaxNearTiers; size <<= 1)
            list.Add(new NearTier(list.Count, size));
        return [.. list];
    }

    /// <summary>
    /// Gives each biome of <paramref name="all"/> its parameter row, up to <see cref="Pending"/> of them.
    /// </summary>
    void AddBiomes(BiomeTerrain[] all)
    {
        foreach (var b in all)
        {
            if (_biomes.Count >= Pending) break;
            _rowOf[b.Index] = _biomes.Count;
            _biomes.Add(b);
        }
    }

    /// <summary>
    /// Each biome's six layers as texture pairs, a pair shared by every layer with the same two textures (its far index in order of first use, its
    /// maximum native tier from the larger of its diffuse and normal headers), exact per-(biome, layer) world tiles, and which biomes use each pair.
    /// </summary>
    void PairBiomeLayers()
    {
        int drop = _baseLayerSize < BaseLayerSize ? (int)Math.Log2(BaseLayerSize / _baseLayerSize) : 0;
        bool inspectHeaders = _layerSize > _baseLayerSize;
        var sideCache = inspectHeaders ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) : null;
        for (int b = 0; b < _biomes.Count; b++)
        {
            var layers = new Pair[6];
            var tiles = new float[6];
            for (int l = 0; l < 6; l++)
            {
                var key = (_biomes[b].Diffuse[l]?.ToLowerInvariant(), _biomes[b].Normal[l]?.ToLowerInvariant());
                if (!_pairs.TryGetValue(key, out var pair))
                {
                    var maxTier = ResolvePairTier(_biomes[b].Diffuse[l], _biomes[b].Normal[l], drop, sideCache);
                    for (int t = 0; t <= maxTier.Index; t++) _tiers[t].PairCount++;
                    _pairs[key] = pair = new Pair { Diffuse = _biomes[b].Diffuse[l], Normal = _biomes[b].Normal[l], Far = -1, MaxTier = maxTier };
                }
                float tile = 5000 / Math.Max((_biomes[b].Tiling[l].X + _biomes[b].Tiling[l].Y) / 2, 1e-3f);
                tiles[l] = tile;
                pair.Tile = Math.Max(pair.Tile, tile);
                layers[l] = pair;
                if (!_usedBy.TryGetValue(pair, out var list)) _usedBy[pair] = list = [];
                if (!list.Contains(b)) list.Add(b);
            }
            _state[b] = new BiomeState { Pairs = layers, Tiles = tiles };
        }
    }

    /// <summary>
    /// Chooses the highest near array tier a texture pair can promote to from the larger square power-of-two header of its diffuse and normal files,
    /// after applying <paramref name="drop"/>.
    /// </summary>
    NearTier ResolvePairTier(string? diffuse, string? normal, int drop, Dictionary<string, int>? sideCache)
    {
        if (sideCache is null) return _tiers[^1];

        int nativeSide = Math.Max(CachedLayerSide(diffuse, sideCache), CachedLayerSide(normal, sideCache));
        int target = Math.Clamp(Math.Max(nativeSide >> drop, 16), _tiers[0].Size, _layerSize);
        for (int i = _tiers.Length - 1; i > 0; i--)
            if (target >= _tiers[i].Size) return _tiers[i];
        return _tiers[0];
    }

    /// <summary>
    /// Cached square power-of-two side length for <paramref name="name"/>, defaulting to <see cref="BaseLayerSize"/> when smaller or unreadable.
    /// </summary>
    int CachedLayerSide(string? name, Dictionary<string, int> cache)
    {
        if (string.IsNullOrEmpty(name)) return BaseLayerSize;
        if (cache.TryGetValue(name, out int cached)) return cached;

        string? path = FindLayerFile(_assets, name);
        int side = path is null ? BaseLayerSize : Math.Max(ReadLayerSide(path), BaseLayerSize);
        cache[name] = side;
        return side;
    }

    /// <summary>
    /// Makes the terrain's textures from <paramref name="source"/> (made here when null): the biome layer arrays, the map windows and the
    /// whole-world maps.
    /// </summary>
    /// <param name="layerSize">
    /// Largest near-array edge length (when above <see cref="BaseLayerSize"/>, each pair uses its own native tier up to this).
    /// </param>
    public static TerrainTextures Create(IGpuContext gpu, GameInstall install, GameDatabase db, AssetLocator assets, int layerSize = 512,
        int worldColourSize = 2048, Source? source = null) =>
        Create(gpu, install, db, assets, layerSize, Math.Min(layerSize, BaseLayerSize), worldColourSize, source);

    /// <summary>
    /// Makes the terrain's textures with explicit <paramref name="baseLayerSize"/> and <paramref name="layerSize"/> bounds for multi-tier near arrays.
    /// </summary>
    internal static TerrainTextures Create(IGpuContext gpu, GameInstall install, GameDatabase db, AssetLocator assets, int layerSize, int baseLayerSize,
        int worldColourSize = 2048, Source? source = null)
    {
        source ??= Prepare(install, db, worldColourSize);
        var colours = BiomeLand.ColoursOf(db);
        var t = new TerrainTextures(gpu, install, colours, assets, source.Info, [.. source.All.Values], layerSize, baseLayerSize, source.Maps);
        t.Messages.AddRange(source.Messages);
        if (source.Maps is null) t.MapState = 0;
        else
        {
            t.MapState = 1;
            t.AllocateMaps();
        }
        if (source.Blend is { } blend) t.BuildBiomes(blend);
        t.BuildWorld(source);
        t._biomeMap = source.BiomeMap;
        source.ReleaseUploaded();
        return t;
    }

    /// <summary>
    /// The CPU part of <see cref="Create"/>, on any thread (it makes no GPU resource).
    /// </summary>
    public static Source Prepare(GameInstall install, GameDatabase db, int worldColourSize = 2048)
    {
        var s = new Source { Info = BlendInfoFile.Open(install), All = BiomeTerrain.ByIndex(db) };
        try
        {
            s.Maps = MapWindows.Open(install, s.Messages);
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            s.Messages.Add($"overlay maps: {e.Message}");
        }
        try
        {
            s.Blend = TextureLoader.LoadImage(File.ReadAllBytes(TerrainMaps.BlendMapPath(install)));
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            s.Messages.Add($"biome textures: {e.Message}");
        }
        try
        {
            PrepareWorld(install, s, worldColourSize);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
        {
            s.Messages.Add($"world maps: {e.Message}");
        }
        try
        {
            s.BiomeMap = FoliageBiomeMap.Open(install);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
        {
            s.Messages.Add($"biome map: {e.Message}");
        }
        return s;
    }

    /// <summary>
    /// What <see cref="Create"/> reads and works out on the CPU (about 2.5 s at a cold start): the blend information, the biomes, the overlay map
    /// windows, the decoded blend map, the ground colour baked from it and the world colour map box-filtered from the 64 colour tiles, the foliage
    /// biome map. Made by <see cref="Prepare"/> on any thread, so a game can make it on a worker while its window keeps drawing.
    /// </summary>
    public sealed class Source
    {
        /// <summary>
        /// The blend information.
        /// </summary>
        internal BlendInfoFile Info = null!;

        /// <summary>
        /// Every biome by its blend map colour.
        /// </summary>
        internal Dictionary<uint, BiomeTerrain> All = null!;

        /// <summary>
        /// The overlay and colour windows' sources (null when they could not be opened).
        /// </summary>
        internal MapWindows? Maps;

        /// <summary>
        /// The decoded blend map.
        /// </summary>
        internal RgbaImage? Blend;

        /// <summary>
        /// The ground colour baked from the blend map, its colour-map-tinted copy for GI bounces, and the world colour map box-filtered from the
        /// colour tiles.
        /// </summary>
        internal byte[]? Ground, GiGround, WorldColour;

        /// <summary>
        /// The world colour map's side.
        /// </summary>
        internal int WorldColourSize;

        /// <summary>
        /// The foliage biome map.
        /// </summary>
        internal FoliageBiomeMap? BiomeMap;

        /// <summary>
        /// Problems for the log.
        /// </summary>
        internal readonly List<string> Messages = [];

        /// <summary>
        /// Drops the CPU images after <see cref="Create"/> has uploaded them. They are the largest LOH objects
        /// of a cold start (the blend, ground and world-colour buffers); keeping the source alive kept them rooted.
        /// </summary>
        internal void ReleaseUploaded()
        {
            Blend = null;
            Ground = null;
            GiGround = null;
            WorldColour = null;
            BiomeMap = null;
            All = null!;
            Info = null!;
            // Maps stays: the TerrainTextures owns the live map windows.
        }
    }

    /// <summary>
    /// Frees every texture and the map standbys.
    /// </summary>
    public void Dispose()
    {
        foreach (var tier in _tiers)
        {
            tier.Making?.Dispose();
            tier.Diffuse?.Dispose();
            tier.Normal?.Dispose();
        }
        foreach (var t in new[] { _diffuseFar, _normalFar, _heightArray, _reliefTexture, _paramTexture, _cellTexture,
            _blendTexture, _overlayTexture, _colourTexture, _groundTexture, _giGroundTexture, _worldColourTexture, _fieldTexture })
            t?.Dispose();
        foreach (var m in _mapStandbys)
        {
            m.Overlay.Dispose();
            m.Colour.Dispose();
        }
    }

    /// <summary>
    /// Makes the cell table, the layer arrays, the heights and the relief, and the parameter rows of <paramref name="blend"/>'s biomes.
    /// </summary>
    void BuildBiomes(RgbaImage blend)
    {
        if (_biomes.Count == 0) return;
        // The cell table (GL RGBA8UI, nearest, clamped), written whole by UploadCells.
        _cellTexture = Make(InternalFormat.Rgba8Ui, CellsX * 2, CellsZ, 1, 1, TextureMinFilter.Nearest, TextureMagFilter.Nearest,
            TextureWrapMode.ClampToEdge, "terrain cells");
        UploadCells();

        // Layers are written as texture pairs arrive; eager tiers allocate upfront, while larger tiers in multi-tier mode allocate lazily on first
        // near demand so biomes without 4K/8K textures spend zero VRAM on them.
        foreach (var tier in _tiers)
        {
            if (tier.Capacity <= 0) continue;
            tier.Diffuse = AllocateArray(true, tier.Capacity, tier.Size, tier.LevelCount, $"terrain textures diffuse {tier.Size}");
            tier.Normal = AllocateArray(false, tier.Capacity, tier.Size, tier.LevelCount, $"terrain textures normal {tier.Size}");
            if (tier.Diffuse is null || tier.Normal is null)
            {
                tier.Diffuse?.Dispose();
                tier.Normal?.Dispose();
                tier.Diffuse = tier.Normal = null;
                tier.Capacity = 0;
                tier.Owner = [];
            }
        }
        _diffuseFar = AllocateArray(true, _farCapacity, _farSize, _farLevels, "terrain textures diffuse far");
        _normalFar = AllocateArray(false, _farCapacity, _farSize, _farLevels, "terrain textures normal far");
        if (HeightWanted)
        {
            try
            {
                _heightArray = MakeArray(InternalFormat.R8, HeightSize, (int)Math.Log2(HeightSize) + 1, _farCapacity, 1, "terrain textures height");
            }
            catch (Exception e)
            {
                _heightAllocFailed = true;
                Messages.Add($"terrain height array allocation: {e.Message}; the ground has no relief");
            }
        }

        // Each pair's steepness factor (1 / (side × its height's steepness); 0: flat), read by its far index: its depth (GroundRelief.LayerDepthCm).
        if (GroundRelief.Enabled)
        {
            _reliefTexture = Make(InternalFormat.R32F, Math.Max(FarSlots, 1), 1, 1, 1, TextureMinFilter.Nearest, TextureMagFilter.Nearest,
                TextureWrapMode.ClampToEdge, "terrain relief depths");
            using var batch = Gpu.Uploads.Begin();
            batch.Write(_reliefTexture.Texture, 0, 0, Rect(0, 0, Math.Max(FarSlots, 1), 1), new byte[Math.Max(FarSlots, 1) * 4]);
        }

        // One parameter row per biome; its layer indices are written when the biome becomes resident.
        _paramTexture = Make(InternalFormat.Rgba32F, TerrainShaders.ParamTexels, _biomes.Count, 1, 1, TextureMinFilter.Nearest,
            TextureMagFilter.Nearest,
            TextureWrapMode.ClampToEdge, "terrain biome parameters");
        using (var batch = Gpu.Uploads.Begin())
            batch.Write(_paramTexture.Texture, 0, 0, Rect(0, 0, TerrainShaders.ParamTexels, _biomes.Count),
                new byte[_biomes.Count * TerrainShaders.ParamTexels * 16]);

        _blendTexture = Rgba8(blend.Width, blend.Height, blend.Pixels, mipmaps: false, "terrain blend map");
        HasBiomes = true;
    }

    /// <summary>
    /// A pixel rectangle from signed sizes.
    /// </summary>
    static PixelRect Rect(int x, int y, int width, int height) => new(x, y, (uint)width, (uint)height);

    /// <summary>
    /// A native texture with the GL sampler state the GL one had (nothing written yet; its transition goes with the next uploads).
    /// </summary>
    TerrainTexture Make(InternalFormat format, int width, int height, int levels, int layers, TextureMinFilter min, TextureMagFilter mag,
        TextureWrapMode wrap, string name, float anisotropy = 1, TextureKind kind = TextureKind.Texture2D)
    {
        using var batch = Gpu.Uploads.Begin();
        var t = batch.Create(new TextureDesc(format, width, height, levels, layers, Kind: kind, Name: name, Private: PrivateStatics));
        return new TerrainTexture(Gpu, t, min, mag, wrap, anisotropy);
    }

    /// <summary>
    /// A 2D RGBA8 texture from top-first rows, as <c>WorldGl.Texture2D</c> made it: with <paramref name="mipmaps"/> the whole chain made on the
    /// GPU as GL's GenerateMipmap made it in VkGl (<see cref="IGpuCommandList.GenerateMips"/>) and trilinear filtering, else one level, linear;
    /// clamped to the edge.
    /// </summary>
    TerrainTexture Rgba8(int width, int height, byte[] rgba, bool mipmaps, string name)
    {
        int levels = mipmaps ? 1 + (int)Math.Floor(Math.Log2(Math.Max(Math.Max(width, height), 1))) : 1;
        using var batch = Gpu.Uploads.Begin();
        var t = batch.Create(new TextureDesc(InternalFormat.Rgba8, width, height, levels,
            Use: TextureUse.Sampled | TextureUse.TransferDst | TextureUse.TransferSrc, Name: name, Private: PrivateStatics));
        batch.Write(t, 0, 0, Rect(0, 0, width, height), rgba.AsSpan(0, width * height * 4));
        if (mipmaps) batch.Commands.GenerateMips(t);
        return new TerrainTexture(Gpu, t, mipmaps ? TextureMinFilter.LinearMipmapLinear : TextureMinFilter.Linear, TextureMagFilter.Linear,
            TextureWrapMode.ClampToEdge);
    }

    /// <summary>
    /// Diffuse layers are stored as BC3 (colour + gloss in alpha), normal layers as BC5 (x and y, z rebuilt in the shader; <see
    /// cref="LoadNearNormal"/>, <see cref="LoadFarNormal"/>): see docs/render-terrain.md.
    /// </summary>
    static InternalFormat FormatOf(bool diffuse) => diffuse ? InternalFormat.CompressedRgbaS3TcDxt5Ext : InternalFormat.CompressedRgRgtc2;

    /// <summary>
    /// One layer array of <paramref name="slots"/> slots of <paramref name="size"/>² with every mip level, trilinear and 16x anisotropic (capped by
    /// the texture filtering setting), repeating (the slices are written as pairs arrive).
    /// </summary>
    TerrainTexture? AllocateArray(bool diffuse, int slots, int size, int levels, string name)
    {
        try
        {
            return MakeArray(FormatOf(diffuse), size, levels, slots, 16, name);
        }
        catch (Exception e)
        {
            ArrayRefused(e);
            return null;
        }
    }

    /// <summary>
    /// Tells the player a layer array could not be made.
    /// </summary>
    void ArrayRefused(Exception e) => Messages.Add($"terrain layer array allocation: {e.Message}; try a lower texture quality");

    /// <summary>
    /// A layer array of <paramref name="slots"/> layers with mips, trilinear and repeating.
    /// </summary>
    TerrainTexture MakeArray(InternalFormat format, int size, int levels, int slots, float anisotropy, string name)
    {
        using var batch = Gpu.Uploads.Begin();
        return WrapArray(batch.Create(ArrayDesc(format, size, levels, slots, name)), anisotropy);
    }

    /// <summary>
    /// The description of a layer array of <paramref name="slots"/> layers of <paramref name="size"/>² with <paramref name="levels"/> levels.
    /// </summary>
    static TextureDesc ArrayDesc(InternalFormat format, int size, int levels, int slots, string name) =>
        new(format, size, size, levels, Math.Max(slots, 1), Kind: TextureKind.Texture2DArray,
            Use: TextureUse.Sampled | TextureUse.TransferSrc | TextureUse.TransferDst, Name: name, Private: PrivateStatics);

    /// <summary>
    /// Layer array <paramref name="t"/> trilinear and repeating, with <paramref name="anisotropy"/>.
    /// </summary>
    TerrainTexture WrapArray(GpuTexture t, float anisotropy) =>
        new(Gpu, t, TextureMinFilter.LinearMipmapLinear, TextureMagFilter.Linear, TextureWrapMode.Repeat, anisotropy);

    #endregion

    #region Layer streaming

    /// <summary>
    /// The base game's layer texture side (2048²).
    /// </summary>
    internal const int BaseLayerSize = 2048;

    /// <summary>
    /// The largest supported layer texture side (8192²).
    /// </summary>
    internal const int MaxLayerSize = 8192;

    /// <summary>
    /// Largest far-array layer side (512²): keeps every world pair's far fallback under ~100 MB even when near arrays hold 4K or 8K layers.
    /// </summary>
    const int MaxFarSize = 512;

    /// <summary>
    /// Largest single upload step for a layer mip level (4 MB): 2048² mip 0 uploads whole, while 4096² and 8192² mip 0 upload in block-row bands to
    /// avoid large staging allocations and frame-time spikes.
    /// </summary>
    const int MaxLayerUploadBytes = 4 << 20;

    /// <summary>
    /// Baseline near-array slot count at <see cref="BaseLayerSize"/> (each a BC3 and a BC5 layer of <c>layerSize</c>² with mips, 11.2 MB at 2048),
    /// least recently needed evicted first. Larger layer sizes start with fewer slots (<see cref="InitialNearFor"/>); a pair without one is drawn
    /// from the far arrays.
    /// </summary>
    public const int NearLayers = 32;

    /// <summary>
    /// Minimum mip shift between the near and far arrays (2 at 2048² and below, where far is a quarter size; 3 at 4096² and 4 at 8192² because far
    /// caps at <see cref="MaxFarSize"/>): the far levels match the near chain from <see cref="_farShift"/> down (<see cref="LoadFarNormal"/>), so a
    /// sample at or past that level reads the same texels from either (docs/render-terrain.md, "Layer arrays").
    /// </summary>
    public const int FarShift = 2;

    /// <summary>
    /// Most texture pairs the far arrays hold, the array layers every Vulkan device has (a pair past it stays in its ground colour; the base game has
    /// 133).
    /// </summary>
    /// <summary>
    /// Maximum layers in the far arrays.
    /// </summary>
    const int MaxFarLayers = 256;

    /// <summary>
    /// Initial layer capacity of the far diffuse, normal and height arrays (grows in steps of <see cref="FarGrowStep"/> via GPU-to-GPU copy when
    /// more unique biome texture pairs load).
    /// </summary>
    const int InitialFarSlots = 32, FarGrowStep = 16;

    /// <summary>
    /// Current allocated layer capacity of <see cref="_diffuseFar"/>, <see cref="_normalFar"/> and <see cref="_heightArray"/>, and next unassigned
    /// far layer index.
    /// </summary>
    int _farCapacity, _farAllocated;

    /// <summary>
    /// Cell table value of a biome slot that is used but not resident yet / of an unused slot.
    /// </summary>
    const byte Pending = 254, Unused = 255;

    /// <summary>
    /// Maximum number of per-size near array tiers (base, 2× base, 4× base: e.g. 2048², 4096², 8192²).
    /// </summary>
    const int MaxNearTiers = 3;

    /// <summary>
    /// Stride encoding a near tier index alongside its slot in biome parameter texels 13 and 14 (<c>tier * 256 + slot</c>).
    /// </summary>
    internal const int NearTierStride = 256;

    /// <summary>
    /// The near slot ceiling at <see cref="BaseLayerSize"/> on devices with more than 8 GB available.
    /// </summary>
    const int MaxNearSlots = 96;

    /// <summary>
    /// The biomes, by parameter row.
    /// </summary>
    readonly List<BiomeTerrain> _biomes = [];

    /// <summary>
    /// Each biome's parameter row by its blend map colour.
    /// </summary>
    readonly Dictionary<uint, int> _rowOf = [];

    /// <summary>
    /// Per biome row: its pairs and whether it is resident.
    /// </summary>
    readonly BiomeState[] _state;

    /// <summary>
    /// The texture pairs by their diffuse and normal names (several layers may share one).
    /// </summary>
    readonly Dictionary<(string?, string?), Pair> _pairs = [];

    /// <summary>
    /// The biome rows that use each pair.
    /// </summary>
    readonly Dictionary<Pair, List<int>> _usedBy = [];

    /// <summary>
    /// Decodes the workers finished, for <see cref="Update"/> to upload.
    /// </summary>
    readonly ConcurrentQueue<Decoded> _decoded = new();

    /// <summary>
    /// Deferred height decodes completed after <see cref="_heightArray"/> was enabled at runtime.
    /// </summary>
    readonly ConcurrentQueue<(Pair Pair, byte[][]? Height, float Steep)> _decodedHeights = new();

    /// <summary>
    /// True once allocating <see cref="_heightArray"/> failed so <see cref="EnsureHeightArray"/> does not retry every frame.
    /// </summary>
    bool _heightAllocFailed;

    /// <summary>
    /// Problems the workers met, for the log.
    /// </summary>
    readonly ConcurrentQueue<string> _problems = new();

    /// <summary>
    /// The most decodes in flight at once.
    /// </summary>
    readonly int _maxInFlight = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);

    /// <summary>
    /// The biomes wanted round the eye, nearest first.
    /// </summary>
    readonly List<int> _needed = [];

    /// <summary>
    /// Decodes/uploads in flight, near pairs waiting for a slot or a decode, warnings printed (at most 20) and the stamp of the last
    /// <see cref="UpdateBiomes"/>.
    /// </summary>
    int _inFlight, _nearPending, _printed, _stamp;

    /// <summary>
    /// Frames counted by <see cref="Update"/>.
    /// </summary>
    long _frame;

    /// <summary>
    /// The cell table needs uploading.
    /// </summary>
    bool _cellsDirty = true;

    /// <summary>
    /// Milliseconds near demand must stay below the shrink threshold before shrinking a near tier without memory pressure.
    /// </summary>
    const long ShrinkHoldMs = 30_000;

    /// <summary>
    /// Half-window duration (ms) of the two-bucket sliding peak holding GPU visibility feedback per pair (1–2 s total retention).
    /// </summary>
    const long FeedbackWindowMs = 1_000;

    /// <summary>
    /// Distance behind the camera eye plane within which biomes still promote to higher near tiers (35 m 360° bubble for instant spins).
    /// </summary>
    const double BehindCameraBubble = 350.0;

    /// <summary>
    /// Mip safety margin above the exact coarser-tier crossover (<c>lod &lt; -log2(prevSize / farSize) + margin</c>) for GPU feedback promotion.
    /// </summary>
    const double FeedbackLodMargin = 0.45;

    /// <summary>
    /// Two-bucket sliding peak of GPU visibility feedback per far pair (<c>floor((8 - minLod) * 16)</c>, 0 when unseen).
    /// </summary>
    readonly FeedbackPeak _gpuPeak = new(MaxFarLayers, FeedbackWindowMs);

    /// <summary>
    /// Triggers one immediate trim of lazy higher tiers after initial GPU feedback completes 4×4 screen coverage following pre-frame-1 settle.
    /// </summary>
    bool _initialTrimPending;

    /// <summary>
    /// Reusable per-frame biome distance maps for <see cref="GatherBiomes"/> so <see cref="UpdateBiomes"/> allocates nothing on the hot path.
    /// </summary>
    readonly Dictionary<int, double> _gatherNearest = [], _gatherFrontNearest = [], _gatherKeptNear = [];

    /// <summary>
    /// Reusable cell-table upload buffer for <see cref="UploadCells"/>.
    /// </summary>
    byte[]? _cellsBuf;

    /// <summary>
    /// One size tier of the near layer arrays (e.g. 2048², 4096² or 8192²) with its own slot pool, GPU arrays, growth/shrink state and in-flight count.
    /// </summary>
    sealed class NearTier
    {
        /// <summary>
        /// Zero-based tier index (0 base, 1 mid, 2 high).
        /// </summary>
        public readonly int Index;

        /// <summary>
        /// Layer edge length in texels and mip level count.
        /// </summary>
        public readonly int Size, LevelCount;

        /// <summary>
        /// World pairs assigned to this tier, initial slot target, resize step, current allocated capacity, next never-used slot, near
        /// decodes/uploads in flight for this tier, slots reserved for uploads currently queued, and last refused growth slot count.
        /// </summary>
        public int PairCount, InitialSlots, Step, Capacity, NextFree, InFlight, Uploading, Refused = int.MaxValue;

        /// <summary>
        /// Timestamp (<see cref="Environment.TickCount64"/>) when near demand first fell below the shrink threshold, or 0 when not shrinking.
        /// </summary>
        public long ShrinkSince;

        /// <summary>
        /// The most slots wanted since <see cref="ShrinkSince"/>: a held shrink goes down to it, not to the last frame's want.
        /// </summary>
        public int ShrinkPeak;

        /// <summary>
        /// The arrays for the tier's next size being made on a worker (null: none made yet).
        /// </summary>
        public OffThreadTextures? Making;

        /// <summary>
        /// The pair occupying each allocated slot of this tier (null: free).
        /// </summary>
        public Pair?[] Owner = [];

        /// <summary>
        /// Allocated BC3 diffuse and BC5 normal arrays for this tier (null when <see cref="Capacity"/> is 0).
        /// </summary>
        public TerrainTexture? Diffuse, Normal;

        /// <summary>
        /// Creates a tier descriptor for <paramref name="index"/> and <paramref name="size"/>².
        /// </summary>
        public NearTier(int index, int size)
        {
            Index = index;
            Size = size;
            LevelCount = (int)Math.Log2(size) + 1;
        }
    }

    /// <summary>
    /// One diffuse and normal map pair of a layer, with where it lives in the arrays.
    /// </summary>
    sealed class Pair
    {
        /// <summary>
        /// The diffuse and normal maps' names.
        /// </summary>
        public string? Diffuse, Normal;

        /// <summary>
        /// Highest native near array tier this pair can promote to.
        /// </summary>
        public required NearTier MaxTier;

        /// <summary>
        /// Near tier currently holding <see cref="Slot"/> (null when far-only).
        /// </summary>
        public NearTier? ActiveTier;

        /// <summary>
        /// Its index in the far arrays, the height array and the relief texture (every pair has one).
        /// </summary>
        public int Far;

        /// <summary>
        /// Its slot in <see cref="ActiveTier"/>, -1 when far-only.
        /// </summary>
        public int Slot = -1;

        /// <summary>
        /// Highest near tier index wanted for this pair this frame (-1 when far-only).
        /// </summary>
        public int WantedTier = -1;

        /// <summary>
        /// The largest tile (world units per repeat) of its uses (kept for diagnostics; near range uses each biome layer's exact tile).
        /// </summary>
        public float Tile;

        /// <summary>
        /// Its height's steepness factor once decoded (the relief texture's value: 1 / (side × steepness), 0 flat), for the field's labels.
        /// </summary>
        public float Steep;

        /// <summary>
        /// Its normal map is authored the other way round from the game's frame (<see cref="NormalFrame"/>), known once its far layers are decoded.
        /// </summary>
        public bool MirrorRed;

        /// <summary>
        /// The last frame and <see cref="UpdateBiomes"/> stamp it was within its near range.
        /// </summary>
        public long Used;

        /// <summary>
        /// The <see cref="UpdateBiomes"/> stamp it was last wanted in any near tier.
        /// </summary>
        public int Needed;

        /// <summary>
        /// Its far layers are uploaded; a decode is under way; its far decode failed (or it is past <see cref="MaxFarLayers"/>); its height map
        /// has been decoded or queued.
        /// </summary>
        public bool FarReady, Loading, Failed, HeightQueued;
    }

    /// <summary>
    /// A biome's pairs, per-layer world tiles, and residency.
    /// </summary>
    sealed class BiomeState
    {
        /// <summary>
        /// Its layers' pairs, in slot order.
        /// </summary>
        public required Pair[] Pairs;

        /// <summary>
        /// Exact world tile size (<c>5000 / avgTiling</c>) of each of its six layers, in slot order.
        /// </summary>
        public required float[] Tiles;

        /// <summary>
        /// Every pair's far layers are uploaded and its parameter row is written.
        /// </summary>
        public bool Resident;
    }

    /// <summary>
    /// A pair's layers decoded for a specific <paramref name="NearTier"/> (null: far arrays, with its height).
    /// </summary>
    sealed record Decoded(Pair Pair, NearTier? NearTier, byte[][]? Diffuse, byte[][]? Normal, byte[][]? Height, float Steep = 0, bool MirrorRed = false);

    /// <summary>
    /// There are biomes to draw (set once the arrays are made).
    /// </summary>
    public bool HasBiomes { get; private set; }

    /// <summary>
    /// The blend cells along X.
    /// </summary>
    public int CellsX { get; }

    /// <summary>
    /// The blend cells along Z.
    /// </summary>
    public int CellsZ { get; }

    /// <summary>
    /// Total allocated slots across all near array tiers.
    /// </summary>
    public int Capacity
    {
        get
        {
            int total = 0;
            foreach (var tier in _tiers) total += tier.Capacity;
            return total;
        }
    }

    /// <summary>
    /// Human-readable summary of near array allocations for startup and diagnostic logs.
    /// </summary>
    internal string DescribeNear()
    {
        if (_tiers.Length == 1)
            return $"{_tiers[0].Capacity} near slots of {_tiers[0].Size}²";

        var parts = new List<string>(_tiers.Length);
        foreach (var tier in _tiers)
        {
            if (tier.PairCount <= 0) continue;
            parts.Add(tier.Capacity > 0 ? $"{tier.Capacity}×{tier.Size}²" : $"0×{tier.Size}² on demand");
        }
        return $"near slots {string.Join(" + ", parts)}";
    }

    /// <summary>
    /// Slots of the far arrays: one per pair, at most <see cref="MaxFarLayers"/>.
    /// </summary>
    public int FarSlots { get; }

    /// <summary>
    /// Side of the far arrays' layers.
    /// </summary>
    public int FarSize => _farSize;

    /// <summary>
    /// Pixels per radian of the picture (<see cref="WorldRenderOptions.TerrainPixelScale"/>, at the render size): the pairs' near ranges scale with
    /// it.
    /// </summary>
    public float PixelScale { get; set; } = 2400;

    /// <summary>
    /// The biomes with a parameter row.
    /// </summary>
    public int TotalBiomes => _biomes.Count;

    /// <summary>
    /// The texture pairs.
    /// </summary>
    public int TotalPairs => _pairs.Count;

    /// <summary>
    /// Texture pairs being decoded plus map windows and biome patches being derived or uploaded.
    /// </summary>
    public int Outstanding => _inFlight + (_mapJob is null && !_mapUploading ? 0 : 1) + (_biomeJob is null ? 0 : 1);

    /// <summary>
    /// The biomes resident.
    /// </summary>
    public int ResidentBiomes => _state.Count(s => s.Resident);

    /// <summary>
    /// The resident biomes.
    /// </summary>
    public IEnumerable<BiomeTerrain> Resident => _biomes.Where((_, i) => _state[i].Resident);

    /// <summary>
    /// No decoding or uploading is outstanding for what the last <see cref="Update"/> needed.
    /// </summary>
    public bool Idle => _inFlight == 0 && _nearPending == 0 && _biomeJob is null && (_mapJob is null && !_mapUploading || _mapTarget is not null)
        && _needed.All(b => _state[b].Pairs.All(p => p.FarReady || p.Failed)) && !_pairs.Values.Any(p => p.Loading)
        && (MapState != 1 || _mapWindows is null);

    /// <summary>
    /// The ground's height under the eye (set each frame; unknown: none): the eye's cells count its height over it beyond the game's cameras
    /// (<see cref="EyeLift"/>), so a camera high above the land loads neither all the biomes under it nor their full sizes.
    /// </summary>
    public float GroundUnderEye { get; set; } = float.NegativeInfinity;

    /// <summary>
    /// Unit horizontal camera look direction on XZ (<see cref="Vector2.Zero"/> when unknown): biomes entirely behind the camera beyond a close 360°
    /// bubble stay at tier 0 instead of promoting to higher near tiers.
    /// </summary>
    public Vector2 EyeForward { get; set; }

    /// <summary>
    /// Counts the writes to the biomes' parameter rows (a biome made resident, a pair's near slot): the terrain material cache bakes again on a
    /// change.
    /// </summary>
    public int MaterialVersion { get; private set; }

    /// <summary>
    /// Whether any ground relief feature (parallax or displacement) currently requires <see cref="_heightArray"/>.
    /// </summary>
    static bool HeightWanted => GroundRelief.Enabled && (GroundRelief.ParallaxActive || GroundRelief.DisplaceActive);

    /// <summary>
    /// Side of the height array's layers (<see cref="GroundRelief"/>): the layer size, at most 512.
    /// </summary>
    int HeightSize => Math.Min(_layerSize, 512);

    /// <summary>
    /// Call once per frame from the GL thread: finds the biomes the cells within <paramref name="materialDistance"/> of
    /// the eye use, starts decoding the ones not resident (nearest first), queues the uploads of what finished, and
    /// moves the overlay/colour window when the eye has left the middle of it.
    /// </summary>
    public void Update(Vector3 eye, float materialDistance, UploadQueue uploads, Vector3? ahead = null, IReadOnlyList<Vector3>? kept = null)
    {
        _frame++;
        while (_problems.TryDequeue(out var m))
            if (_printed++ < 20) Console.WriteLine($"warning   {m}");
        if (HasBiomes)
        {
            FollowBiomes();
            EnsureHeightArray(uploads);
            if (GroundRelief.FieldCentre is { } fieldCentre && _tiles.Length == 0)
                SetField(fieldCentre, GroundRelief.FieldCliffs ? GroundRelief.FieldTile / 2 : GroundRelief.FieldTile);
            while (_decoded.TryDequeue(out var d)) Install(d, uploads);
            UpdateBiomes(eye, materialDistance, ahead, kept);
        }
        UpdateMaps(eye, uploads, kept);
        if (_cellsDirty)
        {
            UploadCells();
            _fieldDirty = true;
        }
        if (_fieldDirty) UploadField();
    }

    /// <summary>
    /// Merges one completed frame of GPU visibility feedback (<c>uint[256]</c>, quantized <c>(8 - minLod) * 16</c>) into the two-bucket sliding peak.
    /// </summary>
    internal void ApplyGpuFeedback(ReadOnlySpan<uint> frameNeed)
    {
        if (_gpuPeak.Merge(frameNeed)) _initialTrimPending = true;
    }

    /// <summary>
    /// Ranks the biomes wanted round <paramref name="eye"/> (<see cref="_needed"/>, nearest first), marks each pair's dynamically promoted near tier,
    /// resizes each near tier to match demand, and starts the loads they need.
    /// </summary>
    void UpdateBiomes(Vector3 eye, float materialDistance, Vector3? ahead, IReadOnlyList<Vector3>? kept)
    {
        _stamp++;
        _needed.Clear();
        var (nearest, frontNearest, keptNear) = GatherBiomes(eye, materialDistance, ahead, kept);
        foreach (int b in nearest.Keys) _needed.Add(b);
        _needed.Sort((a, b) => nearest[a] == nearest[b] ? a.CompareTo(b) : nearest[a].CompareTo(nearest[b]));

        Span<int> limits = stackalloc int[_tiers.Length];
        Span<int> demand = stackalloc int[_tiers.Length];
        for (int i = 0; i < _tiers.Length; i++) limits[i] = NearSlotLimit(_tiers[i]);
        WantNearPairs(nearest, frontNearest, keptNear, limits, demand);

        bool clamped = false;
        bool trimWait = false;
        for (int i = 0; i < _tiers.Length; i++)
        {
            bool forceTrim = _initialTrimPending && i > 0;
            if (forceTrim && _tiers[i].InFlight > 0) trimWait = true;
            ResizeNear(_tiers[i], demand[i], limits[i], forceTrim);
            if (_tiers[i].Capacity < demand[i]) clamped = true;
        }
        if (_initialTrimPending && !trimWait) _initialTrimPending = false;
        if (clamped)
        {
            _stamp++;
            for (int i = 0; i < _tiers.Length; i++) limits[i] = _tiers[i].Capacity;
            demand.Clear();
            WantNearPairs(nearest, frontNearest, keptNear, limits, demand);
        }

        StartPairs();
    }

    /// <summary>
    /// The biome rows within <paramref name="materialDistance"/> of the arrival, the eye and the kept points: <c>Nearest</c> (all directions, for far
    /// arrays and tier 0), <c>FrontNearest</c> (excluding cells entirely behind the camera beyond <see cref="BehindCameraBubble"/>, for higher tiers),
    /// and <c>KeptNear</c> (the kept points' own distances).
    /// </summary>
    (Dictionary<int, double> Nearest, Dictionary<int, double> FrontNearest, Dictionary<int, double> KeptNear) GatherBiomes(Vector3 eye,
        float materialDistance, Vector3? ahead, IReadOnlyList<Vector3>? kept)
    {
        double cs = _info.CellSize, half = WorldLayout.HalfWorldSize;
        double radius = materialDistance + cs / 2;
        var nearest = _gatherNearest;
        var frontNearest = _gatherFrontNearest;
        var keptNear = _gatherKeptNear;
        nearest.Clear();
        frontNearest.Clear();
        keptNear.Clear();
        foreach (int b in _pinned)
        {
            nearest[b] = -1;   // the texture field's biomes first, wherever the eye is
            frontNearest[b] = -1;
        }
        // During a flight the arrival's cells come first: the eye's (the flight path) count as farther than any of them.
        Vector2 fwd = EyeForward;
        bool hasFwd = fwd.LengthSquared() > 0.25f;
        if (hasFwd) fwd = Vector2.Normalize(fwd);
        void Gather(Vector3 at, double lead, float lift = 0, bool isKept = false, bool checkFront = false)
        {
            int cx0 = (int)Math.Clamp(Math.Floor((at.X - radius + half) / cs), 0, CellsX - 1);
            int cx1 = (int)Math.Clamp(Math.Floor((at.X + radius + half) / cs), 0, CellsX - 1);
            int cz0 = (int)Math.Clamp(Math.Floor((at.Z - radius + half) / cs), 0, CellsZ - 1);
            int cz1 = (int)Math.Clamp(Math.Floor((at.Z + radius + half) / cs), 0, CellsZ - 1);
            for (int cz = cz0; cz <= cz1; cz++)
                for (int cx = cx0; cx <= cx1; cx++)
                {
                    double x0 = cx * cs - half, z0 = cz * cs - half;
                    double dx = Math.Max(Math.Max(x0 - at.X, at.X - (x0 + cs)), 0), dz = Math.Max(Math.Max(z0 - at.Z, at.Z - (z0 + cs)), 0);
                    double d = Math.Sqrt(dx * dx + dz * dz + (double)lift * lift);
                    if (d > radius) continue;
                    bool inFront = !checkFront || !hasFwd
                        || Math.Max((x0 - at.X) * fwd.X, (x0 + cs - at.X) * fwd.X)
                        + Math.Max((z0 - at.Z) * fwd.Y, (z0 + cs - at.Z) * fwd.Y) >= -BehindCameraBubble;
                    for (int k = 0; k < BlendInfoFile.SlotsPerCell; k++)
                    {
                        uint colour = SlotOf(cx, cz, k);
                        if (colour == 0 || !_rowOf.TryGetValue(colour, out int row)) continue;
                        if (!nearest.TryGetValue(row, out double best) || d + lead < best) nearest[row] = d + lead;
                        if (!isKept && inFront && (!frontNearest.TryGetValue(row, out double fbest) || d + lead < fbest)) frontNearest[row] = d + lead;
                        if (isKept && (!keptNear.TryGetValue(row, out double own) || d < own)) keptNear[row] = d;
                    }
                }
        }
        if (ahead is { } arrival) Gather(arrival, 0);
        Gather(eye, ahead is null ? 0 : radius, EyeLift.Of(eye, GroundUnderEye), checkFront: true);
        // Kept points (the player's characters) come after the eye's own cells.
        if (kept is not null)
        {
            for (int i = 0; i < kept.Count; i++) Gather(kept[i], radius * 2, isKept: true);
        }
        return (nearest, frontNearest, keptNear);
    }

    /// <summary>
    /// Marks each pair's dynamically promoted near tier (<see cref="Pair.WantedTier"/>) within <paramref name="limits"/>: once GPU visibility
    /// feedback has settled (<see cref="FeedbackPeak.Settled"/>), higher tiers promote solely from exact on-screen mip demand while tier 0 stays
    /// 360° CPU-driven for instant camera spins; before frame 1 draws, falls back to per-layer world-tile frustum estimation. Writes each tier's
    /// demand into <paramref name="demand"/>.
    /// </summary>
    void WantNearPairs(Dictionary<int, double> nearest, Dictionary<int, double> frontNearest, Dictionary<int, double> keptNear,
        ReadOnlySpan<int> limits, Span<int> demand)
    {
        double pixelScale = PixelScale * Math.Pow(2, -Gpu.LodBias);
        Span<double> reach = stackalloc double[_tiers.Length];
        Span<uint> gpuThresholds = stackalloc uint[_tiers.Length];
        for (int i = 0; i < _tiers.Length; i++)
        {
            int prevSize = i == 0 ? _farSize : _tiers[i - 1].Size;
            reach[i] = pixelScale / prevSize * TierMarginFor(_tiers[i].Size);
            double shift = Math.Log2(Math.Max(prevSize / (double)_farSize, 1.0));
            gpuThresholds[i] = (uint)Math.Clamp(Math.Ceiling((8.0 + shift - FeedbackLodMargin + Gpu.LodBias) * 16.0), 1.0, 255.0);
        }

        bool useGpuFeedback = _gpuPeak.Settled;
        foreach (int b in _needed)
        {
            double dAll = nearest[b];
            double dFront = frontNearest.TryGetValue(b, out double df) ? df : double.PositiveInfinity;
            var state = _state[b];
            for (int l = 0; l < state.Pairs.Length; l++)
            {
                var p = state.Pairs[l];
                int want = useGpuFeedback
                    ? WantedTierFromFeedback(p, dAll, state.Tiles[l], reach, gpuThresholds)
                    : WantedTierFor(p.MaxTier.Index, dAll, dFront, state.Tiles[l], reach);
                if (want < 0) continue;
                AssignWantedTier(p, want, limits, demand);
            }
        }

        // Kept points (distant squads): cap at tier 0 when GPU feedback is active (else <= 2048²), never hoarding 4K/8K slots off-camera.
        if (keptNear.Count > 0)
        {
            int keptMaxTier = 0;
            if (!useGpuFeedback)
                for (int i = 0; i < _tiers.Length; i++)
                    if (_tiers[i].Size <= BaseLayerSize) keptMaxTier = i;
            foreach (int b in _needed)
            {
                if (!keptNear.TryGetValue(b, out double own)) continue;
                var state = _state[b];
                for (int l = 0; l < state.Pairs.Length; l++)
                {
                    var p = state.Pairs[l];
                    int cap = Math.Min(p.MaxTier.Index, keptMaxTier);
                    int want = WantedTierFor(cap, own, own, state.Tiles[l], reach);
                    if (want < 0) continue;
                    AssignWantedTier(p, want, limits, demand);
                }
            }
        }
    }

    /// <summary>
    /// Highest tier index up to <paramref name="p"/>'s <see cref="Pair.MaxTier"/> demanded by GPU visibility feedback (<see cref="_gpuPeak"/>) for
    /// tiers &gt;= 1, keeping biomes within <see cref="BehindCameraBubble"/> 360° around the eye promoted too so an instant 180° camera turn on a
    /// biome border never shows a coarser ground frame, and falling back to 360° CPU coverage for tier 0.
    /// </summary>
    int WantedTierFromFeedback(Pair p, double dAll, float tile, ReadOnlySpan<double> reach, ReadOnlySpan<uint> gpuThresholds)
    {
        uint raw = _gpuPeak[p.Far];
        int want = -1;
        for (int t = p.MaxTier.Index; t >= 1; t--)
        {
            if (raw >= gpuThresholds[t] || (dAll <= BehindCameraBubble && dAll < reach[t] * tile))
            {
                want = t;
                break;
            }
        }
        if (want >= 0) return want;
        return dAll < reach[0] * tile || raw >= gpuThresholds[0] ? 0 : -1;
    }

    /// <summary>
    /// Highest tier index up to <paramref name="maxTier"/> whose screen-space crossover covers this biome layer: tier 0 checks 360° distance
    /// <paramref name="dAll"/> while higher tiers check frustum-filtered <paramref name="dFront"/>. Returns -1 when far-only.
    /// </summary>
    static int WantedTierFor(int maxTier, double dAll, double dFront, float tile, ReadOnlySpan<double> reach)
    {
        for (int t = maxTier; t >= 1; t--)
            if (dFront < reach[t] * tile) return t;
        return dAll < reach[0] * tile ? 0 : -1;
    }

    /// <summary>
    /// Records <paramref name="want"/> (or the highest lower tier with room under <paramref name="limits"/>) on <paramref name="p"/>, upgrading any
    /// lower tier requested earlier this frame by a farther biome.
    /// </summary>
    void AssignWantedTier(Pair p, int want, ReadOnlySpan<int> limits, Span<int> demand)
    {
        int current = p.Needed == _stamp ? p.WantedTier : -1;
        if (want <= current) return;

        int chosen = -1;
        for (int t = want; t > current; t--)
        {
            if (demand[t] < limits[t])
            {
                chosen = t;
                break;
            }
        }
        if (chosen < 0) return;

        if (current >= 0) demand[current]--;
        (p.Needed, p.WantedTier, p.Used) = (_stamp, chosen, _frame);
        demand[chosen]++;
    }

    /// <summary>
    /// Safety margin beyond the exact screen-space mip crossover (<c>1 pixel = 1 coarser texel</c>) for promoting into a tier of
    /// <paramref name="size"/>²: generous on cheap 1K/2K tiers, tighter on 4K/8K tiers so distant biomes stay in smaller tiers until actually needed.
    /// </summary>
    static double TierMarginFor(int size) => size switch
    {
        <= 1024 => 2.2,
        <= BaseLayerSize => 1.8,
        <= 4096 => 1.5,
        _ => 1.35,
    };

    /// <summary>
    /// Starts the loads the needed pairs lack, nearest biome first: a far decode, or a near decode/promotion into <see cref="Pair.WantedTier"/>
    /// while that tier has free/evictable slots and total decodes in flight are below the limit.
    /// </summary>
    void StartPairs()
    {
        Span<int> room = stackalloc int[_tiers.Length];
        for (int i = 0; i < _tiers.Length; i++)
        {
            var tier = _tiers[i];
            int decoding = tier.InFlight - tier.Uploading;
            int r = tier.Capacity - tier.NextFree - decoding;
            for (int s = 0; s < tier.NextFree; s++)
            {
                var p = tier.Owner[s];
                if (p is null || (!p.Loading && p.ActiveTier == tier && p.Slot == s && (p.Needed != _stamp || p.WantedTier < tier.Index))) r++;
            }
            room[i] = r;
        }
        _nearPending = 0;
        foreach (int b in _needed)
            foreach (var p in _state[b].Pairs)
            {
                if (p.Loading || p.Failed) continue;
                bool near = p.FarReady;
                if (near)
                {
                    if (p.Needed != _stamp || p.WantedTier < 0) continue;
                    // Already resident at or above the wanted tier: keep it without re-decoding (eviction/shrink handles demotion).
                    if (p.ActiveTier is { } active && active.Index >= p.WantedTier) continue;
                    int t = p.WantedTier;
                    if (room[t] <= 0) continue;
                    _nearPending++;
                    if (_inFlight >= _maxInFlight) continue;
                    room[t]--;
                    Start(p, _tiers[t]);
                }
                else
                {
                    if (_inFlight >= _maxInFlight) continue;
                    Start(p, null);
                }
            }
    }

    /// <summary>
    /// Decodes <paramref name="pair"/> on a worker: its near layers at <paramref name="nearTier"/>'s size (non-null), or its far layers with its
    /// height (null).
    /// </summary>
    void Start(Pair pair, NearTier? nearTier)
    {
        pair.Loading = true;
        _inFlight++;
        if (nearTier is not null) nearTier.InFlight++;
        int size = nearTier is not null ? nearTier.Size : _farSize;
        int farSourceSize = pair.MaxTier.Size;
        BackgroundWork.Run(() =>
        {
            Decoded result;
            try
            {
                var local = new List<string>();
                var d = LoadLayer(_assets, pair.Diffuse, size, true, [128, 128, 128, 60], local);
                var n = nearTier is not null
                    ? LoadNearNormal(_assets, pair.Normal, size, local)
                    : LoadFarNormal(_assets, pair.Normal, farSourceSize, size, local);
                bool mirror = nearTier is null && LoadNormalFrame(_assets, pair.Normal);
                float steep = 0;
                var h = nearTier is null && HeightWanted
                    ? LoadHeight(_assets, pair.Normal, HeightSize, _softness.Relief(pair.Diffuse), out steep)
                    : null;
                foreach (var m in local) _problems.Enqueue(m);
                result = new Decoded(pair, nearTier, d, n, h, steep, mirror);
            }
            catch (Exception e)
            {
                _problems.Enqueue($"terrain texture {pair.Diffuse}: {e.Message}");
                result = new Decoded(pair, nearTier, null, null, null);
            }
            _decoded.Enqueue(result);
        });
    }

    /// <summary>
    /// Upload steps of a decoded pair: each large mip level of each array is one step, and the last makes it resident there. A far one is written at
    /// the pair's index (and its height, and its biomes' rows once all their pairs are in); a near one takes a free (or evictable) slot in its decoded
    /// tier and atomically swaps over any lower-tier slot the pair previously held.
    /// </summary>
    void Install(Decoded d, UploadQueue uploads)
    {
        var pair = d.Pair;
        var tier = d.NearTier;
        if (d.Diffuse is null || d.Normal is null)
        {
            pair.Loading = false;
            _inFlight--;
            if (tier is not null) tier.InFlight--;
            pair.Failed = tier is null;
            return;
        }

        int slot = tier is not null ? AllocateSlot(tier, pair) : EnsureFarSlot(pair);
        if (slot < 0)
        {
            pair.Loading = false;
            _inFlight--;
            if (tier is not null) tier.InFlight--;
            if (tier is null) pair.Failed = true;
            return;
        }

        if (tier is null) (pair.Steep, pair.MirrorRed) = (d.Height is null ? 0 : d.Steep, d.MirrorRed);
        QueueLayers(tier, slot, d.Diffuse, d.Normal, uploads);
        if (tier is null && _heightArray is not null && d.Height is not null)
        {
            pair.HeightQueued = true;
            QueueHeight(d.Height, d.Steep, slot, uploads);
        }
        else if (tier is null && _heightArray is not null)
        {
            QueueHeight(null, 0, slot, uploads);
        }
        QueueResident(pair, tier, slot, uploads);
    }

    /// <summary>
    /// Assigns a permanent far layer slot to <paramref name="pair"/> on its first far upload, growing <see cref="_diffuseFar"/>,
    /// <see cref="_normalFar"/> and <see cref="_heightArray"/> GPU-to-GPU in steps of <see cref="FarGrowStep"/> when needed.
    /// </summary>
    int EnsureFarSlot(Pair pair)
    {
        if (pair.Far < 0)
        {
            if (_farAllocated >= FarSlots) return -1;
            pair.Far = _farAllocated++;
        }
        if (pair.Far >= _farCapacity)
        {
            int nextCap = Math.Min(Math.Max(_farCapacity + FarGrowStep, pair.Far + 1), FarSlots);
            if (!GrowFarArrays(nextCap)) return -1;
        }
        return pair.Far;
    }

    /// <summary>
    /// Grows <see cref="_diffuseFar"/>, <see cref="_normalFar"/> and (when allocated) <see cref="_heightArray"/> to <paramref name="newCapacity"/>
    /// layers, copying existing layers GPU-to-GPU with <see cref="IGpuCommandList.CopyTextureLayer"/>.
    /// </summary>
    bool GrowFarArrays(int newCapacity)
    {
        var newDiffuse = AllocateArray(true, newCapacity, _farSize, _farLevels, "terrain textures diffuse far");
        var newNormal = newDiffuse is null ? null : AllocateArray(false, newCapacity, _farSize, _farLevels, "terrain textures normal far");
        TerrainTexture? newHeight = null;
        if (newDiffuse is not null && newNormal is not null && _heightArray is not null)
        {
            try
            {
                newHeight = MakeArray(InternalFormat.R8, HeightSize, (int)Math.Log2(HeightSize) + 1, newCapacity, 1, "terrain textures height");
            }
            catch (Exception e)
            {
                Messages.Add($"terrain height array resize: {e.Message}");
                newDiffuse.Dispose();
                newNormal.Dispose();
                return false;
            }
        }
        if (newDiffuse is null || newNormal is null)
        {
            newDiffuse?.Dispose();
            newNormal?.Dispose();
            return false;
        }

        var (oldDiffuse, oldNormal, oldHeight) = (_diffuseFar, _normalFar, _heightArray);
        int copyCount = Math.Min(_farAllocated, _farCapacity);
        if (copyCount > 0 && oldDiffuse is not null && oldNormal is not null)
        {
            using var batch = Gpu.Uploads.Begin();
            batch.Commands.CopyTextureLayers(oldDiffuse.Texture, 0, newDiffuse.Texture, 0, copyCount);
            batch.Commands.CopyTextureLayers(oldNormal.Texture, 0, newNormal.Texture, 0, copyCount);
            if (oldHeight is not null && newHeight is not null)
                batch.Commands.CopyTextureLayers(oldHeight.Texture, 0, newHeight.Texture, 0, copyCount);
        }

        (_diffuseFar, _normalFar, _heightArray, _farCapacity) = (newDiffuse, newNormal, newHeight ?? _heightArray, newCapacity);
        if (oldDiffuse is not null || oldNormal is not null || oldHeight is not null)
        {
            Gpu.DeferDelete(() =>
            {
                oldDiffuse?.Dispose();
                oldNormal?.Dispose();
                oldHeight?.Dispose();
            });
        }
        Console.WriteLine($"terrain   far layer arrays grown to {newCapacity} slots");
        return true;
    }

    /// <summary>
    /// The upload steps of a pair's <paramref name="diffuseLevels"/> and <paramref name="normalLevels"/> into its <paramref name="slot"/> of the
    /// far arrays (<paramref name="tier"/> null) or <paramref name="tier"/>'s near arrays.
    /// </summary>
    void QueueLayers(NearTier? tier, int slot, byte[][] diffuseLevels, byte[][] normalLevels, UploadQueue uploads)
    {
        int size = tier is null ? _farSize : tier.Size;
        foreach (var (diffuse, levels) in new[] { (true, diffuseLevels), (false, normalLevels) })
        {
            int from = 0;
            for (int level = 0; level < levels.Length; level++)
            {
                if (levels[level].Length > MaxLayerUploadBytes)
                {
                    if (from < level)
                    {
                        int a = from, b = level - 1;
                        uploads.Add(() => UploadLevels(tier, diffuse, levels, slot, a, b), "layer upload");
                    }
                    QueueLevelBands(tier, diffuse, levels[level], slot, level, Math.Max(size >> level, 1), uploads);
                    from = level + 1;
                    continue;
                }

                // Small levels go together with the next large one; each step is at most about one level of 2 to 4 MB.
                bool last = level == levels.Length - 1;
                if (levels[level].Length < 256 << 10 && !last) continue;
                int first = from, end = level;
                from = level + 1;
                uploads.Add(() => UploadLevels(tier, diffuse, levels, slot, first, end), "layer upload");
            }
        }
    }

    /// <summary>
    /// Splits a large compressed mip level (above <see cref="MaxLayerUploadBytes"/>, e.g. 4K or 8K mip 0) into horizontal 4-texel block-row bands so
    /// each upload step stays around <see cref="MaxLayerUploadBytes"/>.
    /// </summary>
    void QueueLevelBands(NearTier? tier, bool diffuse, byte[] data, int slot, int level, int side, UploadQueue uploads)
    {
        int blockRows = (side + 3) / 4;
        int rowBytes = blockRows * 16;
        int bandBlockRows = Math.Max(1, MaxLayerUploadBytes / rowBytes);
        for (int br = 0; br < blockRows; br += bandBlockRows)
        {
            int y = br * 4;
            int rows = Math.Min(bandBlockRows, blockRows - br);
            int height = Math.Min(rows * 4, side - y);
            int offset = br * rowBytes;
            int length = rows * rowBytes;
            uploads.Add(() => UploadBand(tier, diffuse, data, offset, length, slot, level, side, y, height), "layer upload");
        }
    }

    /// <summary>
    /// Lazily allocates <see cref="_heightArray"/> if ground relief is enabled at runtime after starting with both parallax and displacement off,
    /// and uploads deferred height maps decoded for already-resident far pairs.
    /// </summary>
    void EnsureHeightArray(UploadQueue uploads)
    {
        if (HeightWanted && _heightArray is null && !_heightAllocFailed)
        {
            try
            {
                _heightArray = MakeArray(InternalFormat.R8, HeightSize, (int)Math.Log2(HeightSize) + 1, _farCapacity, 1, "terrain textures height");
            }
            catch (Exception e)
            {
                _heightAllocFailed = true;
                Messages.Add($"terrain height array allocation: {e.Message}; the ground has no relief");
                return;
            }

            foreach (var p in _pairs.Values)
            {
                if (p.Far < 0 || p.HeightQueued) continue;
                p.HeightQueued = true;
                int size = HeightSize;
                float relief = _softness.Relief(p.Diffuse);
                BackgroundWork.Run(() =>
                {
                    var h = LoadHeight(_assets, p.Normal, size, relief, out float steep);
                    _decodedHeights.Enqueue((p, h, steep));
                });
            }
        }

        while (_decodedHeights.TryDequeue(out var item))
        {
            if (_heightArray is null || item.Pair.Far < 0) continue;
            item.Pair.Steep = item.Height is null ? 0 : item.Steep;
            QueueHeight(item.Height, item.Steep, item.Pair.Far, uploads);
        }
    }

    /// <summary>
    /// The upload step of a far pair's height levels (flat without one) and its relief factor at its <paramref name="slot"/>.
    /// </summary>
    void QueueHeight(byte[][]? heightLevels, float steep, int slot, UploadQueue uploads)
    {
        var height = heightLevels ?? FlatHeight(HeightSize);
        uploads.Add(() =>
        {
            if (_heightArray is null) return;
            using var batch = Gpu.Uploads.Begin();
            for (int level = 0; level < height.Length; level++)
            {
                int s = Math.Max(HeightSize >> level, 1);
                batch.Write(_heightArray.Texture, level, slot, Rect(0, 0, s, s), height[level]);
            }
            if (_reliefTexture is not null)
                batch.Write(_reliefTexture.Texture, 0, 0, Rect(slot, 0, 1, 1), BitConverter.GetBytes(heightLevels is null ? 0f : steep));
        }, "height upload");
    }

    /// <summary>
    /// The last upload step of a pair: resident in the far arrays (<paramref name="tier"/> null) or in <paramref name="tier"/>'s near
    /// <paramref name="slot"/> (atomically freeing any lower-tier slot the pair previously held).
    /// </summary>
    void QueueResident(Pair pair, NearTier? tier, int slot, UploadQueue uploads)
    {
        uploads.Add(() =>
        {
            _inFlight--;
            pair.Loading = false;
            if (tier is null)
            {
                pair.FarReady = true;
                foreach (int b in _usedBy[pair]) Refresh(b);
                return;
            }
            tier.InFlight--;
            tier.Uploading--;
            if (pair.ActiveTier is { } prev && pair.Slot >= 0 && (prev != tier || pair.Slot != slot) && prev.Owner[pair.Slot] == pair)
                prev.Owner[pair.Slot] = null;
            pair.ActiveTier = tier;
            pair.Slot = slot;
            tier.Owner[slot] = pair;
            foreach (int b in _usedBy[pair]) WriteNear(b);
        }, "pair resident");
    }

    /// <summary>
    /// Writes mip levels <paramref name="from"/> to <paramref name="to"/> of a pair's diffuse or normal into slot <paramref name="slot"/> of
    /// <paramref name="tier"/>'s near array or the far array (<paramref name="tier"/> null).
    /// </summary>
    void UploadLevels(NearTier? tier, bool diffuse, byte[][] levels, int slot, int from, int to)
    {
        if ((tier is null ? diffuse ? _diffuseFar : _normalFar : diffuse ? tier.Diffuse : tier.Normal) is not { } array) return;
        int size = tier is null ? _farSize : tier.Size;
        using var batch = Gpu.Uploads.Begin();
        for (int level = from; level <= to; level++)
        {
            int s = Math.Max(size >> level, 1);
            batch.Write(array.Texture, level, slot, Rect(0, 0, s, s), levels[level]);
        }
    }

    /// <summary>
    /// Writes one horizontal band of a large compressed mip level into slot <paramref name="slot"/> of <paramref name="tier"/>'s near array or the
    /// far array (<paramref name="tier"/> null).
    /// </summary>
    void UploadBand(NearTier? tier, bool diffuse, byte[] data, int offset, int length, int slot, int level, int width, int y, int height)
    {
        if ((tier is null ? diffuse ? _diffuseFar : _normalFar : diffuse ? tier.Diffuse : tier.Normal) is not { } array) return;
        using var batch = Gpu.Uploads.Begin();
        batch.Write(array.Texture, level, slot, Rect(0, y, width, height), data.AsSpan(offset, length));
    }

    /// <summary>
    /// Initial near-array slot count for <paramref name="size"/>: keeps tier 0 compact (16 slots = 45 MB at 1024², 179 MB at 2048²) when higher
    /// tiers allocate lazily on demand.
    /// </summary>
    static int InitialNearFor(int size, bool hasHigherTiers) => hasHigherTiers
        ? size switch { <= BaseLayerSize => 16, <= 4096 => 2, _ => 2 }
        : size switch { <= BaseLayerSize => NearLayers, <= 4096 => 16, _ => 8 };

    /// <summary>
    /// Resize step for <paramref name="size"/>: finer steps (4 at 2K, 2 at 4K/8K) keep lazy tier allocations tight around actual demand.
    /// </summary>
    static int StepFor(int size, bool tiered) => tiered
        ? size switch { <= 1024 => 8, <= BaseLayerSize => 4, <= 4096 => 2, _ => 2 }
        : Math.Min(8, InitialNearFor(size, false));

    /// <summary>
    /// Caps near slots for <paramref name="tier"/> by its layer size, role (base tier vs lazy higher tier), and device video memory budget.
    /// </summary>
    int NearSlotLimit(NearTier tier)
    {
        if (tier.PairCount <= 0) return 0;

        ulong budget = Gpu.VideoMemoryBudget;
        bool lazy = tier.Index > 0;
        (int cap, int pressure) = tier.Size switch
        {
            <= 1024 => (budget switch
            {
                > 0 and <= (6ul << 30) => 32,
                > (6ul << 30) and <= (8ul << 30) => 48,
                _ => 64,
            }, 16),
            <= BaseLayerSize when lazy => (budget switch
            {
                > 0 and <= (6ul << 30) => 16,
                > (6ul << 30) and <= (8ul << 30) => 24,
                _ => 32,
            }, 8),
            <= BaseLayerSize => (budget switch
            {
                > 0 and <= (6ul << 30) => 24,
                > (6ul << 30) and <= (8ul << 30) => 32,
                _ => _tiers.Length > 1 ? 64 : MaxNearSlots,
            }, 12),
            <= 4096 => (budget switch
            {
                > 0 and <= (6ul << 30) => 6,
                > (6ul << 30) and <= (8ul << 30) => 8,
                > (8ul << 30) and <= (12ul << 30) => 12,
                _ => 16,
            }, 4),
            _ => (budget switch
            {
                > 0 and <= (12ul << 30) => 4,
                > (12ul << 30) and <= (16ul << 30) => 4,
                _ => 6,
            }, 2),
        };

        return Math.Min(tier.PairCount, Guard?.Pressure == true ? Math.Min(cap, pressure) : cap);
    }

    /// <summary>
    /// Resizes <paramref name="tier"/>'s near arrays in steps of <see cref="NearTier.Step"/>: the new arrays are made on a worker and swapped in
    /// once made, when no near decodes or uploads are in flight for it; until then a pair the tier has no slot for is given a lower tier, as with
    /// the tier at its limit. Higher tiers (<c>Index &gt; 0</c>) allocate lazily on first demand and release back to 0 slots after
    /// <see cref="ShrinkHoldMs"/> without demand (or immediately when <paramref name="forceTrim"/> trims initial pre-feedback over-allocation).
    /// </summary>
    void ResizeNear(NearTier tier, int demand, int limit, bool forceTrim = false)
    {
        if (tier.PairCount <= 0) return;

        int want = NearSlotsWanted(tier, demand, limit);
        if (tier.Making is { Making: true })
        {
            SettleNear(tier, want);
            return;
        }
        if (tier.InFlight > 0) return;

        int target = NearResizeTarget(tier, want, limit, forceTrim);
        if (target < 0) return;
        if (target == 0) ReleaseNearTier(tier);
        else StartNear(tier, target);
    }

    /// <summary>
    /// Swaps in <paramref name="tier"/>'s arrays being made once they are and nothing is in flight for it; a shrink below <paramref name="want"/>
    /// is dropped.
    /// </summary>
    void SettleNear(NearTier tier, int want)
    {
        var making = tier.Making!;
        if (making.Size < tier.Capacity && want > making.Size)
        {
            making.Drop();
            return;
        }
        if (making.Made && tier.InFlight == 0) SwapNearArrays(tier);
    }

    /// <summary>
    /// The slots <paramref name="tier"/> should have for <paramref name="demand"/>: rounded up to its step, at least its initial slots for tier 0
    /// (higher tiers may go to 0), at most <paramref name="limit"/>.
    /// </summary>
    static int NearSlotsWanted(NearTier tier, int demand, int limit)
    {
        int step = tier.Step;
        int floor = tier.Index > 0 ? 0 : Math.Min(tier.InitialSlots, limit);
        int rounded = demand > 0 ? (demand + step - 1) / step * step : 0;
        return Math.Min(limit, Math.Max(floor, rounded));
    }

    /// <summary>
    /// The slots <paramref name="tier"/> should be resized to now (-1: none): <paramref name="want"/> for a growth unless refused or under the
    /// guard, and at once under pressure or when <paramref name="forceTrim"/>; a shrink by more than a step (or past <paramref name="limit"/>)
    /// once it has been due for <see cref="ShrinkHoldMs"/>, down to the most wanted over that time (<see cref="NearTier.ShrinkPeak"/>): one
    /// frame's low, followed by the usual want the next frame, made a shrink and a growth in two frames.
    /// </summary>
    int NearResizeTarget(NearTier tier, int want, int limit, bool forceTrim)
    {
        bool grow = want > tier.Capacity;
        if (want == tier.Capacity || !grow && !forceTrim && want >= tier.Capacity - tier.Step && tier.Capacity <= limit && want > 0)
        {
            tier.ShrinkSince = 0;
            return -1;
        }

        if (grow)
        {
            tier.ShrinkSince = 0;
            return GpuContext.DiagNoGrow || want >= tier.Refused || Guard is { Active: true } ? -1 : want;
        }

        if (forceTrim || Guard?.Pressure == true) return want;

        long now = Environment.TickCount64;
        if (tier.ShrinkSince == 0) (tier.ShrinkSince, tier.ShrinkPeak) = (now, want);
        tier.ShrinkPeak = Math.Max(tier.ShrinkPeak, want);
        if (now - tier.ShrinkSince < ShrinkHoldMs) return -1;

        int target = Math.Min(limit, tier.ShrinkPeak);
        return target < tier.Capacity ? target : -1;
    }

    /// <summary>
    /// Starts making <paramref name="tier"/>'s arrays for <paramref name="want"/> slots; a growth the memory budget refuses is remembered in
    /// <see cref="NearTier.Refused"/>.
    /// </summary>
    void StartNear(NearTier tier, int want)
    {
        ulong bytes = (ulong)Bytes(tier.Size, tier.LevelCount, want, 32);
        if (want > tier.Capacity && Guard is { } guard && !guard.AllowsGrowth(bytes))
        {
            tier.Refused = want;
            return;
        }

        TextureDesc[] descs =
        [
            ArrayDesc(FormatOf(true), tier.Size, tier.LevelCount, want, $"terrain textures diffuse {tier.Size}"),
            ArrayDesc(FormatOf(false), tier.Size, tier.LevelCount, want, $"terrain textures normal {tier.Size}"),
        ];
        (tier.Making ??= new OffThreadTextures(Gpu)).Start(want, descs);
    }

    /// <summary>
    /// The arrays made for <paramref name="tier"/> (diffuse, normal), or null where the device refused them (remembered in
    /// <see cref="NearTier.Refused"/>).
    /// </summary>
    (TerrainTexture Diffuse, TerrainTexture Normal)? TakeNearArrays(NearTier tier)
    {
        int want = tier.Making!.Size;
        try
        {
            using var batch = Gpu.Uploads.Begin();
            var made = tier.Making.Take(batch.Commands);
            return (WrapArray(made[0], 16), WrapArray(made[1], 16));
        }
        catch (Exception e)
        {
            ArrayRefused(e);
            tier.Refused = want;
            return null;
        }
    }

    /// <summary>
    /// Replaces <paramref name="tier"/>'s arrays with the ones made for it, keeping the resident slots that fit (GPU-to-GPU, after every upload
    /// of the frames before).
    /// </summary>
    void SwapNearArrays(NearTier tier)
    {
        int want = tier.Making!.Size;
        if (TakeNearArrays(tier) is not { } arrays) return;

        var (diffuse, normal) = arrays;

        var (oldDiffuse, oldNormal) = (tier.Diffuse, tier.Normal);
        var newOwner = new Pair?[want];
        int kept = PreserveNearSlots(tier, oldDiffuse, oldNormal, diffuse, normal, newOwner);
        (tier.Diffuse, tier.Normal) = (diffuse, normal);
        if (oldDiffuse is not null || oldNormal is not null)
        {
            Gpu.DeferDelete(() =>
            {
                oldDiffuse?.Dispose();
                oldNormal?.Dispose();
            });
        }
        tier.Owner = newOwner;
        tier.NextFree = kept;
        tier.ShrinkSince = 0;
        tier.Capacity = want;
        for (int b = 0; b < _state.Length; b++) WriteNear(b);
        long megabytes = Bytes(tier.Size, tier.LevelCount, want, 32) >> 20;
        BackgroundWork.Log($"terrain   near layer {tier.Size}² slots resized to {want} for {Areas} kept places ({megabytes} MB)");
    }

    /// <summary>
    /// Copies still-wanted (and most recently used) resident slots of <paramref name="tier"/> GPU-to-GPU into <paramref name="newDiffuse"/> and
    /// <paramref name="newNormal"/> so growing or shrinking a near array never drops resident layers back to 512² or re-decodes from disk. Returns
    /// the number of preserved slots written into <paramref name="newOwner"/>[0..kept].
    /// </summary>
    int PreserveNearSlots(NearTier tier, TerrainTexture? oldDiffuse, TerrainTexture? oldNormal, TerrainTexture newDiffuse, TerrainTexture newNormal,
        Pair?[] newOwner)
    {
        int capacity = newOwner.Length;
        if (oldDiffuse is null || oldNormal is null || tier.Owner.Length == 0 || capacity == 0)
        {
            foreach (var p in tier.Owner)
                if (p is not null && p.ActiveTier == tier) (p.ActiveTier, p.Slot) = (null, -1);
            return 0;
        }

        // Keep actively wanted pairs first, then fill any remaining slots by most recent use so resizing never evicts a visible layer.
        var candidates = new List<(Pair Pair, int OldSlot, bool Wanted)>(tier.Owner.Length);
        for (int s = 0; s < tier.Owner.Length; s++)
        {
            var p = tier.Owner[s];
            if (p is null || p.ActiveTier != tier) continue;
            candidates.Add((p, s, p.Needed == _stamp && p.WantedTier == tier.Index));
        }
        if (candidates.Count == 0) return 0;

        candidates.Sort(static (a, b) =>
        {
            int w = b.Wanted.CompareTo(a.Wanted);
            return w != 0 ? w : b.Pair.Used.CompareTo(a.Pair.Used);
        });

        int keep = Math.Min(candidates.Count, capacity);
        using (var batch = Gpu.Uploads.Begin())
        {
            for (int i = 0; i < keep; i++)
            {
                var (p, oldSlot, _) = candidates[i];
                batch.Commands.CopyTextureLayer(oldDiffuse.Texture, oldSlot, newDiffuse.Texture, i);
                batch.Commands.CopyTextureLayer(oldNormal.Texture, oldSlot, newNormal.Texture, i);
                p.Slot = i;
                newOwner[i] = p;
            }
        }
        for (int i = keep; i < candidates.Count; i++)
            (candidates[i].Pair.ActiveTier, candidates[i].Pair.Slot) = (null, -1);
        return keep;
    }

    /// <summary>
    /// Releases all GPU arrays of an idle lazy <paramref name="tier"/> back to 0 slots; pairs fall back to the far arrays (or reload into a lower
    /// tier on the next frame).
    /// </summary>
    void ReleaseNearTier(NearTier tier)
    {
        var (oldDiffuse, oldNormal) = (tier.Diffuse, tier.Normal);
        tier.Diffuse = tier.Normal = null;
        if (oldDiffuse is not null || oldNormal is not null)
        {
            Gpu.DeferDelete(() =>
            {
                oldDiffuse?.Dispose();
                oldNormal?.Dispose();
            });
        }
        foreach (var p in tier.Owner)
            if (p is not null && p.ActiveTier == tier) (p.ActiveTier, p.Slot) = (null, -1);
        tier.Owner = [];
        tier.NextFree = 0;
        tier.ShrinkSince = 0;
        tier.Capacity = 0;
        for (int b = 0; b < _state.Length; b++) WriteNear(b);
        BackgroundWork.Log($"terrain   near layer {tier.Size}² slots released (0 MB)");
    }

    /// <summary>
    /// Reserves a free near slot in <paramref name="tier"/> for <paramref name="pair"/> (reusing slots vacated by promotions before evicting),
    /// else evicts the least recently needed resident pair not wanting this tier and not currently uploading (its biomes' rows drop it at once
    /// before the new pair's levels are written), else -1. Marking <see cref="NearTier.Owner"/> immediately prevents concurrent in-flight uploads
    /// from claiming the same slot.
    /// </summary>
    int AllocateSlot(NearTier tier, Pair pair)
    {
        if (tier.NextFree < tier.Capacity)
        {
            int s = tier.NextFree++;
            tier.Owner[s] = pair;
            tier.Uploading++;
            return s;
        }
        for (int s = 0; s < tier.Owner.Length; s++)
        {
            if (tier.Owner[s] is not null) continue;
            tier.Owner[s] = pair;
            tier.Uploading++;
            return s;
        }
        Pair? victim = null;
        int victimSlot = -1;
        for (int s = 0; s < tier.Owner.Length; s++)
        {
            var p = tier.Owner[s];
            if (p is null || p.Loading || p.ActiveTier != tier || p.Slot != s) continue;
            if ((p.Needed != _stamp || p.WantedTier < tier.Index) && (victim is null || p.Used < victim.Used))
                (victim, victimSlot) = (p, s);
        }
        if (victim is null) return -1;
        (victim.ActiveTier, victim.Slot) = (null, -1);
        tier.Owner[victimSlot] = pair;
        tier.Uploading++;
        foreach (int b in _usedBy[victim]) WriteNear(b);
        return victimSlot;
    }

    /// <summary>
    /// Encodes a pair's active near tier and slot into one biome-parameter float (-1 when absent, else <c>tier * NearTierStride + slot</c>).
    /// </summary>
    static float EncodeNearSlot(Pair pair) =>
        pair.Slot < 0 || pair.ActiveTier is null ? -1f : pair.ActiveTier.Index * NearTierStride + pair.Slot;

    /// <summary>
    /// A biome becomes resident once all its texture pairs are in the far arrays: its parameter row is written then (texels 0 and 1 the far
    /// indices, 1's W the relief factor GroundRelief.BiomeFactor, 12's Z the mask of its pairs whose normal map is mirrored (<see cref="MirrorMask"/>), 13 and 14 the encoded near tier/slots, -1 for none).
    /// </summary>
    void Refresh(int b)
    {
        var s = _state[b];
        if (s.Resident || s.Pairs.Any(p => !p.FarReady)) return;
        var bt = _biomes[b];
        var tl = bt.Tiling;
        var l = s.Pairs.Select(p => (float)Math.Max(p.Far, 0)).ToArray();
        var n = s.Pairs.Select(EncodeNearSlot).ToArray();
        float k = bt.DistortWavelength > 0 ? 1 / bt.DistortWavelength : 0;
        Vector4[] row =
        [
            new(l[0], l[1], l[2], l[3]),
            new(l[4], l[5], bt.BrightnessFix, GroundRelief.BiomeFactor(bt.StringId)),
            new(tl[1].X, tl[1].Y, tl[2].X, tl[2].Y),   // slope, cliff
            new(tl[0].X, tl[0].Y, tl[3].X, tl[3].Y),   // base, grass
            new(tl[4].X, tl[4].Y, tl[5].X, tl[5].Y),   // dirt, road
            bt.SlopeMin, bt.SlopeMax, bt.SlopeBlend, bt.OverlayMult,
            new(bt.GroundColour, bt.FadeDistance > 0 ? 1 / bt.FadeDistance : 0),
            new(k, bt.DistortAmplitude * 0.01f, 0, 0),
            new(bt.Absorbance[0], bt.Absorbance[1], bt.Absorbance[2], bt.Absorbance[3]),   // base, slope, cliff, grass
            new(bt.Absorbance[4], bt.Absorbance[5], MirrorMask(s.Pairs), 0),              // dirt, road, the mirrored normal maps
            new(n[0], n[1], n[2], n[3]),
            new(n[4], n[5], 0, 0),
        ];
        WriteRow(b, 0, row);
        s.Resident = true;
        _cellsDirty = true;
    }

    /// <summary>
    /// Bit k set when the pair k (the row's order: base, slope, cliff, grass, dirt, road) has a mirrored normal map (<see cref="NormalFrame"/>).
    /// </summary>
    static float MirrorMask(IReadOnlyList<Pair> pairs)
    {
        int mask = 0;
        for (int k = 0; k < pairs.Count; k++)
            if (pairs[k].MirrorRed) mask |= 1 << k;
        return mask;
    }

    /// <summary>
    /// A resident biome's near slots (texels 13 and 14 of its row) after one of its pairs got or lost one.
    /// </summary>
    void WriteNear(int b)
    {
        var s = _state[b];
        if (!s.Resident) return;

        Span<Vector4> rows = stackalloc Vector4[2];
        rows[0] = new(EncodeNearSlot(s.Pairs[0]), EncodeNearSlot(s.Pairs[1]), EncodeNearSlot(s.Pairs[2]), EncodeNearSlot(s.Pairs[3]));
        rows[1] = new(EncodeNearSlot(s.Pairs[4]), EncodeNearSlot(s.Pairs[5]), 0, 0);
        WriteRow(b, 13, rows);
    }

    /// <summary>
    /// Writes <paramref name="values"/> into biome <paramref name="b"/>'s parameter row from texel <paramref name="texel"/>.
    /// </summary>
    void WriteRow(int b, int texel, ReadOnlySpan<Vector4> values)
    {
        MaterialVersion++;
        using var batch = Gpu.Uploads.Begin();
        batch.Write(_paramTexture!.Texture, 0, 0, Rect(texel, b, values.Length, 1), MemoryMarshal.AsBytes(values));
    }

    /// <summary>
    /// Cell table, two texels per cell: slots 0..3, then slot 4 in R; a resident biome's row, <see cref="Pending"/> or <see cref="Unused"/>.
    /// </summary>
    void UploadCells()
    {
        _cellsDirty = false;
        int len = CellsX * 2 * CellsZ * 4;
        var cells = _cellsBuf is { Length: int n } && n == len ? _cellsBuf : _cellsBuf = new byte[len];
        Array.Fill(cells, Unused);
        for (int cz = 0; cz < CellsZ; cz++)
            for (int cx = 0; cx < CellsX; cx++)
                for (int k = 0; k < BlendInfoFile.SlotsPerCell; k++)
                {
                    uint colour = SlotOf(cx, cz, k);
                    byte v = colour == 0 ? Unused : _rowOf.TryGetValue(colour, out int row) ? (_state[row].Resident ? (byte)row : Pending) : Unused;
                    cells[(cz * CellsX * 2 + cx * 2) * 4 + k] = v;
                }
        if (_cellTexture is null) return;
        using var batch = Gpu.Uploads.Begin();
        batch.Write(_cellTexture.Texture, 0, 0, Rect(0, 0, CellsX * 2, CellsZ), cells);
    }

    /// <summary>
    /// GPU memory of all allocated near tiers and the far layer arrays (all slots, all mip levels; a BC3 and a BC5 block are 32 bytes).
    /// </summary>
    public long ArrayBytes
    {
        get
        {
            long total = Bytes(_farSize, _farLevels, _farCapacity, 32);
            foreach (var tier in _tiers)
                if (tier.Capacity > 0) total += Bytes(tier.Size, tier.LevelCount, tier.Capacity, 32);
            return total;
        }
    }

    /// <summary>
    /// The bytes of a pair of block-compressed arrays (<paramref name="blockPair"/> bytes for a block of each) of <paramref name="slots"/> layers
    /// of <paramref name="size"/>² with <paramref name="levels"/> levels.
    /// </summary>
    static long Bytes(int size, int levels, int slots, int blockPair)
    {
        long sum = 0;
        for (int l = 0; l < levels; l++)
        {
            long s = Math.Max(size >> l, 1);
            sum += (s + 3) / 4 * ((s + 3) / 4) * blockPair;
        }
        return sum * Math.Max(slots, 1);
    }

    #endregion

    #region Biome lookups

    /// <summary>
    /// <c>biomemap.png</c> (null: none).
    /// </summary>
    FoliageBiomeMap? _biomeMap;

    /// <summary>
    /// The biome land currently uploaded to the blend, ground and cell textures (null: the files' own).
    /// </summary>
    volatile BiomeLand? _land;

    /// <summary>
    /// The biome patches last seen by <see cref="FollowBiomes"/>.
    /// </summary>
    MapPatches _biomesSeen = MapPatches.Empty(MapKind.Biome);

    /// <summary>
    /// Background biome derivation in flight, or null.
    /// </summary>
    Task<BiomeUpdate>? _biomeJob;

    /// <summary>
    /// Unknown BIOMES ids already reported to the log.
    /// </summary>
    readonly HashSet<string> _unknownBiomesLogged = new(StringComparer.Ordinal);

    /// <summary>
    /// Last trimmed-cell count logged (0: none).
    /// </summary>
    int _trimmedCellsLogged;

    /// <summary>
    /// Changed biome cells ready for upload on the render thread.
    /// </summary>
    sealed record BiomeUpdate(BiomeLand? Land, int Side, List<(int X, int Z, byte[] Blend, byte[] Ground)> Cells);

    /// <summary>
    /// Identity object for <see cref="TerrainRenderer.FeatureBiomes"/>: changes whenever a biome patch update lands so cached rock biome rows
    /// recompute.
    /// </summary>
    public object FeatureBiomeSource => (object?)_land ?? this;

    /// <summary>
    /// Slot <paramref name="k"/>'s biome colour of cell (<paramref name="cx"/>, <paramref name="cz"/>), following live biome patches.
    /// </summary>
    uint SlotOf(int cx, int cz, int k) => _land is { } land ? land.Slot(cx, cz, k) : _info.Slot(cx, cz, k);

    /// <summary>
    /// Biome colour at world (<paramref name="x"/>, <paramref name="z"/>), following live biome patches.
    /// </summary>
    uint? BiomeAt(float x, float z) => _land is { } land ? land.BiomeAt(x, z) : _biomeMap?.At(x, z);

    /// <summary>
    /// Parameter row of the biome a TERRAIN-mode map feature at (x, z) is textured with: the one of <c>biomemap.png</c>
    /// at that point (docs/formats/foliage.md, "TERRAIN-mode meshes"), or -1 when it is not resident.
    /// </summary>
    public int FeatureBiomeRow(float x, float z) =>
        BiomeAt(x, z) is { } colour && _rowOf.TryGetValue(colour, out int row) && _state[row].Resident ? row : -1;

    /// <summary>
    /// <see cref="FeatureBiomeRow"/> before the residency test: the row of the biome at (x, z), or -1 when it has none. Fixed per
    /// position while <see cref="FeatureBiomeSource"/> stays the same; <see cref="FeatureBiomeRow"/> is this when <see cref="ResidentBiomeBits"/>
    /// has the row's bit, else -1.
    /// </summary>
    public int FeatureBiomeRowAny(float x, float z) =>
        BiomeAt(x, z) is { } colour && _rowOf.TryGetValue(colour, out int row) ? row : -1;

    /// <summary>
    /// Follows live biome patches (docs/game/map-patches.md): derives changed cells on a worker, uploads their blend and ground colour rectangles,
    /// marks the cell table dirty, and queues the material cache rectangles to rebake. Inert with no biome patch in force.
    /// </summary>
    void FollowBiomes()
    {
        if (_biomeJob is { IsCompleted: true } job)
        {
            _biomeJob = null;
            ApplyBiomeUpdate(job);
        }
        if (_biomeJob is not null) return;

        var maps = TerrainEditLayer.Shared.Maps;
        bool originShifted = (maps.OriginZoneX, maps.OriginZoneZ) != _biomeOriginSeen;
        if (originShifted) _biomeOriginSeen = (maps.OriginZoneX, maps.OriginZoneZ);

        var patches = maps.Biome;
        if (ReferenceEquals(patches, _biomesSeen)) return;

        var before = _land;
        _biomesSeen = patches;
        if (originShifted) ApplyBiomeResult(PrepareBiomeUpdate(patches, before));
        else _biomeJob = BackgroundWork.Run(() => PrepareBiomeUpdate(patches, before));
    }

    /// <summary>
    /// Last virtual zone origin seen by biome and paint updates (0, 0 in normal play).
    /// </summary>
    (int X, int Z) _biomeOriginSeen, _paintOriginSeen;

    /// <summary>
    /// Uploads the finished <paramref name="job"/>'s changed blend and ground cells on the render thread and invalidates the cell table and
    /// material cache.
    /// </summary>
    void ApplyBiomeUpdate(Task<BiomeUpdate> job)
    {
        BiomeUpdate result;
        try
        {
            result = job.Result;
        }
        catch (AggregateException e)
        {
            Console.WriteLine($"warning   biome patches: {e.InnerException?.Message ?? e.Message}");
            return;
        }
        ApplyBiomeResult(result);
    }

    /// <summary>
    /// Applies a prepared <see cref="BiomeUpdate"/> immediately on the render thread.
    /// </summary>
    void ApplyBiomeResult(BiomeUpdate result)
    {

        LogBiomeWarnings(result.Land);
        if (result.Cells.Count > 0 && _blendTexture is not null && _blendTexture.Texture.Desc.Width == BiomeFiles.Grid
            && _blendTexture.Texture.Desc.Height == BiomeFiles.Grid)
        {
            bool hasGround = _groundTexture is not null && _groundTexture.Texture.Desc.Width == BiomeFiles.Grid
                && _groundTexture.Texture.Desc.Height == BiomeFiles.Grid;
            double cs = _info.CellSize, half = WorldLayout.HalfWorldSize;
            float margin = MapPatch.SampleSize(MapKind.Biome);
            using var batch = Gpu.Uploads.Begin();
            foreach (var (cx, cz, blend, ground) in result.Cells)
            {
                var rect = Rect(cx * result.Side, cz * result.Side, result.Side, result.Side);
                batch.Write(_blendTexture.Texture, 0, 0, rect, blend);
                if (hasGround) batch.Write(_groundTexture!.Texture, 0, 0, rect, ground);
                _painted.Add(new Vector4((float)(cx * cs - half) - margin, (float)(cz * cs - half) - margin,
                    (float)((cx + 1) * cs - half) + margin, (float)((cz + 1) * cs - half) + margin));
            }
            if (hasGround) batch.Commands.GenerateMips(_groundTexture!.Texture);
            _cellsDirty = true;
        }

        _land = result.Land;
    }

    /// <summary>
    /// Logs unknown BIOMES ids once each and warns when cells drop light biomes beyond five slots.
    /// </summary>
    void LogBiomeWarnings(BiomeLand? land)
    {
        if (land is null)
        {
            _trimmedCellsLogged = 0;
            return;
        }

        foreach (string id in land.UnknownBiomes)
        {
            if (_unknownBiomesLogged.Add(id)) Console.WriteLine($"warning   biome patch: unknown BIOMES id '{id}'");
        }
        if (land.TrimmedCells > 0 && land.TrimmedCells != _trimmedCellsLogged)
        {
            _trimmedCellsLogged = land.TrimmedCells;
            Console.WriteLine($"warning   biome patches: {land.TrimmedCells} cell(s) exceeded {BlendInfoFile.SlotsPerCell} biomes; lightest dropped");
        }
        else if (land.TrimmedCells == 0) _trimmedCellsLogged = 0;
    }

    /// <summary>
    /// Derives the biome land for <paramref name="patches"/> on a worker and bakes each changed cell's blend and ground colour bytes.
    /// </summary>
    BiomeUpdate PrepareBiomeUpdate(MapPatches patches, BiomeLand? before)
    {
        var land = BiomeLand.Of(_install, _biomeColours, patches);
        var changed = BiomeLand.Changed(land, before);
        if (changed.Count == 0) return new BiomeUpdate(land, 0, []);

        var files = (land ?? before)!.Files;
        int side = files.PixelsPerCell;
        var cells = new List<(int, int, byte[], byte[])>(changed.Count);
        Span<uint> slots = stackalloc uint[BlendInfoFile.SlotsPerCell];
        Vector4 fallback = new(0.6f, 0.55f, 0.45f, 1);
        foreach (var (cx, cz) in changed)
        {
            var blend = new byte[side * side * 4];
            if (land is not null)
            {
                land.CellBlend(cx, cz, blend);
                land.CellSlots(cx, cz, slots);
            }
            else
            {
                files.CellBlend(cx, cz, blend);
                files.CellSlots(cx, cz, slots);
            }

            var field = BiomeField.BakeCell(blend, slots, side, GroundColourOf, fallback);
            cells.Add((cx, cz, blend, PackGround(field)));
        }

        return new BiomeUpdate(land, side, cells);
    }

    /// <summary>
    /// Ground colour × brightness fix for biome index colour <paramref name="colour"/>, or null when unknown.
    /// </summary>
    Vector4? GroundColourOf(uint colour) =>
        _rowOf.TryGetValue(colour, out int row) ? new Vector4(_biomes[row].GroundColour * _biomes[row].BrightnessFix, 1) : null;

    /// <summary>
    /// The biome of parameter row <paramref name="row"/> has all its layer textures resident (its parameter row is written).
    /// </summary>
    public bool IsResident(int row) => (uint)row < (uint)_state.Length && _state[row].Resident;

    /// <summary>
    /// What makes the biome's material what it is, as text for a cache key (docs/impostors.md section 13): its record's id, the six layers' texture
    /// names with the length and write time of the files they resolve to, tiling, slope ranges, overlay strengths, brightness, distortion and the
    /// layer size the textures are brought to. Null for a row outside the table.
    /// </summary>
    public string? BiomeKey(int row)
    {
        if ((uint)row >= (uint)_biomes.Count) return null;
        var b = _biomes[row];
        var sb = new System.Text.StringBuilder();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        sb.Append(inv, $"{b.StringId}|{_layerSize}|{b.BrightnessFix:R}|{b.DistortWavelength:R}|{b.DistortAmplitude:R}|{b.SlopeMin}|" +
            $"{b.SlopeMax}|{b.SlopeBlend}|{b.OverlayMult}|{b.GroundColour}|{b.FadeDistance:R}\n");
        for (int l = 0; l < 6; l++)
        {
            sb.Append(inv, $"{b.Tiling[l]}");
            foreach (var name in (ReadOnlySpan<string?>)[b.Diffuse[l], b.Normal[l]])
            {
                string? path = name is null ? null : FindLayerFile(_assets, name);
                var info = path is null ? null : new FileInfo(path);
                sb.Append(inv, $"|{name}|{(info is { Exists: true } ? info.Length : -1)}|" +
                    $"{(info is { Exists: true } ? info.LastWriteTimeUtc.Ticks : 0)}");
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// A bit per resident biome row (row r: word r / 32, bit r % 32); rows beyond the span are left out (there are fewer than 254).
    /// </summary>
    public void ResidentBiomeBits(Span<uint> bits)
    {
        bits.Clear();
        for (int r = 0; r < _state.Length && r < bits.Length * 32; r++)
            if (_state[r].Resident) bits[r >> 5] |= 1u << (r & 31);
    }

    #endregion

    #region Layer decoding

    /// <summary>
    /// Bumped when the decoding or the BC5 encoding changes; part of the cache's file name.
    /// </summary>
    const string NormalCacheVersion = "n4";

    /// <summary>
    /// Scans the distinct diffuse and normal layer headers referenced by <paramref name="biomes"/> and returns the largest square power-of-two side
    /// found, clamped to [<see cref="BaseLayerSize"/>, <paramref name="maxCap"/>].
    /// </summary>
    internal static int DetectLayerSize(AssetLocator assets, IEnumerable<BiomeTerrain> biomes, int maxCap)
    {
        int cap = Math.Clamp(maxCap, BaseLayerSize, MaxLayerSize);
        if (cap <= BaseLayerSize) return BaseLayerSize;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int largest = BaseLayerSize;
        foreach (var biome in biomes)
        {
            for (int l = 0; l < 6; l++)
            {
                if (!InspectLayerSide(assets, biome.Diffuse[l], seen, cap, ref largest)) return cap;
                if (!InspectLayerSide(assets, biome.Normal[l], seen, cap, ref largest)) return cap;
            }
        }
        return largest;
    }

    /// <summary>
    /// Updates <paramref name="largest"/> from the header of <paramref name="name"/> if unseen; returns false once <paramref name="cap"/> is reached.
    /// </summary>
    static bool InspectLayerSide(AssetLocator assets, string? name, HashSet<string> seen, int cap, ref int largest)
    {
        if (string.IsNullOrEmpty(name) || !seen.Add(name)) return true;

        string? path = FindLayerFile(assets, name);
        if (path is null) return true;

        int side = ReadLayerSide(path);
        if (side > largest) largest = Math.Min(side, cap);
        return largest < cap;
    }

    /// <summary>
    /// Square power-of-two edge length from a DDS or PNG header at <paramref name="path"/> (24 bytes read), or 0 when unreadable or non-square/non-PoT.
    /// </summary>
    static int ReadLayerSide(string path)
    {
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> head = stackalloc byte[24];
            if (RandomAccess.Read(file, head, 0) < 24) return 0;

            uint magic = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(head);
            int width = 0, height = 0;
            if (magic == DdsReader.Magic && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(head[4..]) == 124)
            {
                height = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(head[12..]);
                width = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(head[16..]);
            }
            else if (head[0] == 0x89 && head[1] == (byte)'P' && head[2] == (byte)'N' && head[3] == (byte)'G'
                && head[12] == (byte)'I' && head[13] == (byte)'H' && head[14] == (byte)'D' && head[15] == (byte)'R')
            {
                width = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head[16..]);
                height = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head[20..]);
            }
            return width > 0 && width == height && int.IsPow2(width) ? width : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// One layer texture as the blocks of its array slice: every mip level down to 1 × 1, BC3 (<paramref name="diffuse"/>) or BC1.
    /// A square power-of-two DDS in BC1 or BC3 that is at least <paramref name="size"/> wide and has the mips is taken as stored
    /// (levels from <paramref name="size"/> down; the other of BC1/BC3 by a block conversion); anything else is decoded, scaled to
    /// size × size, given a mip chain and encoded again (<see cref="BlockCompression"/>). A missing texture is a constant colour.
    /// </summary>
    static byte[][] LoadLayer(AssetLocator assets, string? name, int size, bool diffuse, byte[] fallback, List<string> problems)
    {
        int levelCount = (int)Math.Log2(size) + 1;
        RgbaImage? image = null;
        if (name is not null)
        {
            var path = FindLayerFile(assets, name);
            if (path is null) problems.Add($"terrain texture not found: {name}");
            else
            {
                try
                {
                    if (ReadLayerFile(path, size, levelCount, diffuse, out image) is { } stored) return stored;
                }
                catch (Exception e) when (e is DdsFormatException or InvalidOperationException or IOException or ArgumentException)
                {
                    problems.Add($"terrain texture {name}: {e.Message}");
                }
            }
        }
        if (image is null) return ConstantLayer(fallback, size, levelCount, diffuse);
        return EncodeLayer(image, size, diffuse);
    }

    /// <summary>
    /// The layer file at <paramref name="path"/>: its levels when <see cref="AsStored"/> or <see cref="UpscaleStored"/> takes it as stored
    /// (<paramref name="image"/> null), else null and the image decoded at its first level no smaller than <paramref name="size"/>.
    /// </summary>
    static byte[][]? ReadLayerFile(string path, int size, int levelCount, bool diffuse, out RgbaImage? image)
    {
        image = null;
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
        Span<byte> magic = stackalloc byte[4];
        if (RandomAccess.Read(file, magic, 0) == 4
            && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(magic) == DdsReader.Magic)
        {
            // A DDS that is taken as stored is read from the level the layer starts at (the levels above are three quarters or more
            // of the file).
            var dds = DdsReader.ReadKept(file, w => DropMips(w, StoredShift(w, size, levelCount)), out _, Data.BoundedBytePool.Streaming);
            try
            {
                if (AsStored(dds, size, levelCount, diffuse) is { } stored) return stored;
                if (UpscaleStored(dds, size, levelCount, diffuse) is { } upscaled) return upscaled;
                int level = 0;
                while (level + 1 < dds.MipCount && Math.Max(dds.Width >> (level + 1), 1) >= size) level++;
                image = DdsDecoder.Decode(dds, 0, level);
            }
            finally
            {
                Data.BoundedBytePool.Streaming.Return(dds.Data);
            }
        }
        else image = TextureLoader.LoadImageFile(path);
        return null;
    }

    /// <summary>
    /// A missing layer texture: every level of <paramref name="size"/>² a constant <paramref name="fallback"/> colour, BC3
    /// (<paramref name="diffuse"/>) or BC1.
    /// </summary>
    static byte[][] ConstantLayer(byte[] fallback, int size, int levelCount, bool diffuse)
    {
        var colour = new byte[64];
        for (int i = 0; i < colour.Length; i += 4) fallback.CopyTo(colour, i);
        var block = diffuse ? BlockCompression.EncodeBc3(colour, 4, 4) : BlockCompression.EncodeBc1(colour, 4, 4);
        var constant = new byte[levelCount][];
        for (int l = 0; l < levelCount; l++)
        {
            int s = Math.Max(size >> l, 1), blocks = (s + 3) / 4 * ((s + 3) / 4);
            constant[l] = new byte[blocks * block.Length];
            for (int b = 0; b < blocks; b++) block.CopyTo(constant[l], b * block.Length);
        }
        return constant;
    }

    /// <summary>
    /// A decoded layer <paramref name="image"/> scaled to <paramref name="size"/>², given a mip chain and encoded as BC3 (<paramref
    /// name="diffuse"/>) or BC1.
    /// </summary>
    static byte[][] EncodeLayer(RgbaImage image, int size, bool diffuse)
    {
        var mips = Mips(Resize(image, size), size, size);
        var encoded = new byte[mips.Length][];
        for (int l = 0; l < mips.Length; l++)
        {
            int s = Math.Max(size >> l, 1);
            encoded[l] = diffuse ? BlockCompression.EncodeBc3(mips[l], s, s) : BlockCompression.EncodeBc1(mips[l], s, s);
        }
        return encoded;
    }

    /// <summary>
    /// A near normal layer as BC5 blocks (x and y; z is rebuilt in the shader), every mip level down to 1 x 1: native BC5 DDS files at least
    /// <paramref name="size"/>² are read directly without re-encoding; other files are decoded, made unit length (<see cref="DecodeNearNormal"/>;
    /// docs/render-terrain.md, "Normal layers") and cached on disk.
    /// </summary>
    static byte[][] LoadNearNormal(AssetLocator assets, string? name, int size, List<string> problems)
    {
        int levelCount = (int)Math.Log2(size) + 1;
        if (ReadStoredBc5(assets, name, size, levelCount) is { } native) return native;

        string? cacheFile = NormalCachePath(assets, name, size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (cacheFile is not null && ReadNormalCache(cacheFile, size, levelCount) is { } cached) return cached;

        var levels = DecodeNearNormal(assets, name, size, 0, problems);
        if (cacheFile is not null) WriteNormalCache(cacheFile, levels);
        return levels;
    }

    /// <summary>
    /// A far normal layer: the near layer's levels (<see cref="LoadNearNormal"/> at <paramref name="nearSize"/>) from <paramref name="farSize"/>
    /// down, so the two tiers hold the same texels where a sample may read either (docs/render-terrain.md, "Stored normal mips"). Kept in a
    /// cache file of its own, so a start reads no full-size layer for it.
    /// </summary>
    static byte[][] LoadFarNormal(AssetLocator assets, string? name, int nearSize, int farSize, List<string> problems)
    {
        int levelCount = (int)Math.Log2(farSize) + 1;
        if (ReadStoredBc5(assets, name, farSize, levelCount) is { } native) return native;

        int shift = (int)Math.Log2(Math.Max(nearSize / farSize, 1));
        string? cacheFile = NormalCachePath(assets, name, FormattableString.Invariant($"{nearSize}>{farSize}"));
        if (cacheFile is not null && ReadNormalCache(cacheFile, farSize, levelCount) is { } cached) return cached;

        // From the near layer's file where a start has made it, else decoded (only the far levels are encoded).
        int nearLevels = (int)Math.Log2(nearSize) + 1;
        string? nearFile = NormalCachePath(assets, name, nearSize.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var levels = nearFile is not null && ReadNormalCache(nearFile, nearSize, nearLevels) is { } near
            ? near[shift..]
            : DecodeNearNormal(assets, name, nearSize, shift, problems);
        if (cacheFile is not null) WriteNormalCache(cacheFile, levels);
        return levels;
    }

    /// <summary>
    /// True when the normal map <paramref name="name"/> is authored the other way round from the game's frame (<see cref="NormalFrame.IsMirrored"/>,
    /// read from its levels of <see cref="NormalFrame.WholeSize"/>² and <see cref="NormalFrame.LocalSize"/>²). The verdict is kept in a one-byte
    /// cache file of its own, so a map is read for it once; false for a layer without a file.
    /// </summary>
    static bool LoadNormalFrame(AssetLocator assets, string? name)
    {
        string? cacheFile = NormalCachePath(assets, name, "frame1");
        try
        {
            if (cacheFile is not null && File.Exists(cacheFile) && File.ReadAllBytes(cacheFile) is { Length: 1 } cached)
            {
                TerrainCacheUpkeep.Touch(cacheFile);
                return cached[0] == 1;
            }

            if (ReadImage(assets, name, NormalFrame.WholeSize) is not { } whole || ReadImage(assets, name, NormalFrame.LocalSize) is not { } local)
                return false;

            bool mirrored = NormalFrame.IsMirrored(Resize(whole, NormalFrame.WholeSize), Resize(local, NormalFrame.LocalSize));
            if (cacheFile is not null) File.WriteAllBytes(cacheFile, [mirrored ? (byte)1 : (byte)0]);
            return mirrored;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The disk cache of a decoded normal layer (<c>%LOCALAPPDATA%\Meitou\terrain\normals\&lt;hash&gt;.bc5</c>): the hash covers the version
    /// tag, <paramref name="size"/> (a near layer's size, or a far layer's with the near size it is cut from) and the source file's path, length
    /// and write time, so a mod's replacement gets its own file. Null for a layer without a file. Unused files go (<see cref="TerrainCacheUpkeep"/>).
    /// </summary>
    static string? NormalCachePath(AssetLocator assets, string? name, string size)
    {
        if (name is null) return null;

        var path = FindLayerFile(assets, name);
        if (path is null) return null;

        try
        {
            var info = new FileInfo(path);
            var key = $"{NormalCacheVersion}|{size}|{path.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
            var hash = Convert.ToHexString(digest)[..24].ToLowerInvariant();
            return LoadCaches.Folder("terrain", "normals", hash + ".bc5");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The levels of a cache file (magic MNB5, level count, then each level's length and blocks), or null when it is missing or does not fit.
    /// </summary>
    static byte[][]? ReadNormalCache(string file, int size, int levelCount)
    {
        try
        {
            if (!File.Exists(file)) return null;

            using var stream = new BufferedStream(File.OpenRead(file), 1 << 20);
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt32() != 0x3542424D || reader.ReadInt32() != levelCount) return null;

            var levels = new byte[levelCount][];
            for (int l = 0; l < levelCount; l++)
            {
                int side = Math.Max(size >> l, 1), expected = (side + 3) / 4 * ((side + 3) / 4) * 16;
                if (reader.ReadInt32() != expected) return null;

                levels[l] = reader.ReadBytes(expected);
                if (levels[l].Length != expected) return null;
            }

            TerrainCacheUpkeep.Touch(file);
            return levels;
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes a layer's levels to its cache file (<see cref="ReadNormalCache"/>'s layout) through a temporary file moved into place; a failure
    /// leaves no cache.
    /// </summary>
    static void WriteNormalCache(string file, byte[][] levels)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + "." + Environment.ProcessId + "." + Environment.CurrentManagedThreadId + ".tmp";
            using (var stream = File.Create(temporary))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(0x3542424D);
                writer.Write(levels.Length);
                foreach (var level in levels)
                {
                    writer.Write(level.Length);
                    writer.Write(level);
                }
            }

            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Decodes a near normal layer, unit-length, and encodes its mip levels from <paramref name="first"/> down as BC5: a smaller BC5 DDS keeps its
    /// stored blocks from its native size down, other DDS files keep their stored normal mips (<see cref="StoredNormalLevels"/>), and everything else
    /// uses 2 x 2 means of level 0.
    /// </summary>
    static byte[][] DecodeNearNormal(AssetLocator assets, string? name, int size, int first, List<string> problems)
    {
        if (UpscaleStoredBc5(assets, name, size, first) is { } upscaledBc5) return upscaledBc5;

        if (StoredNormalLevels(assets, name, size, first) is { } stored)
        {
            var encodedStored = new byte[stored.Length][];
            for (int i = 0; i < stored.Length; i++) encodedStored[i] = EncodeBc5(stored[i], Math.Max(size >> (first + i), 1));
            return encodedStored;
        }

        var mips = Mips(NearNormalLevel0(assets, name, size, problems), size, size);
        var encoded = new byte[mips.Length - first][];
        for (int l = first; l < mips.Length; l++) encoded[l - first] = EncodeBc5(mips[l], Math.Max(size >> l, 1));
        return encoded;
    }

    /// <summary>
    /// Stored BC5 blocks of a native BC5 normal DDS from <paramref name="size"/>² down to 1 x 1, read directly without decoding; null when the file is
    /// not a square power-of-two BC5 DDS at least <paramref name="size"/>² with a full mip chain.
    /// </summary>
    static byte[][]? ReadStoredBc5(AssetLocator assets, string? name, int size, int levelCount)
    {
        if (name is null || FindLayerFile(assets, name) is not { } path) return null;
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
            Span<byte> magic = stackalloc byte[4];
            if (RandomAccess.Read(file, magic, 0) < 4
                || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(magic) != DdsReader.Magic)
                return null;

            var dds = DdsReader.ReadKept(file, w => DropMips(w, StoredBc5Shift(w, size, levelCount)), out _, Data.BoundedBytePool.Streaming);
            try
            {
                if (dds.Format != DdsFormat.Bc5 || dds.IsCubemap || dds.IsVolume || dds.ImageCount != 1) return null;
                if (dds.Width != dds.Height || dds.Width < size || !int.IsPow2(dds.Width)) return null;

                int shift = (int)Math.Log2(dds.Width / size);
                if (shift + levelCount > dds.MipCount || dds.Surfaces.Count < dds.MipCount) return null;

                var levels = new byte[levelCount][];
                for (int l = 0; l < levelCount; l++)
                {
                    var surface = dds.Surface(0, shift + l);
                    int expected = 16 * ((surface.Width + 3) / 4) * ((surface.Height + 3) / 4);
                    if (surface.Length < expected) return null;

                    levels[l] = dds.Data.AsSpan(surface.Offset, expected).ToArray();
                }
                return levels;
            }
            finally
            {
                Data.BoundedBytePool.Streaming.Return(dds.Data);
            }
        }
        catch (Exception e) when (e is DdsFormatException or InvalidOperationException or IOException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Top levels <see cref="ReadStoredBc5"/> drops when reading a native BC5 normal DDS, or 0 when not eligible.
    /// </summary>
    static int StoredBc5Shift(DdsFile dds, int size, int levelCount)
    {
        if (dds.Format != DdsFormat.Bc5 || dds.IsCubemap || dds.IsVolume || dds.ImageCount != 1) return 0;
        if (dds.Width != dds.Height || dds.Width < size || !int.IsPow2(dds.Width)) return 0;

        int shift = (int)Math.Log2(dds.Width / size);
        return shift + levelCount > dds.MipCount || dds.Surfaces.Count < dds.MipCount ? 0 : shift;
    }

    /// <summary>
    /// BC5 blocks from <paramref name="first"/> down for a native BC5 DDS smaller than <paramref name="size"/>²: bilinear-upscales only the levels
    /// above the file's width and reuses its stored BC5 blocks from its width down; null otherwise.
    /// </summary>
    static byte[][]? UpscaleStoredBc5(AssetLocator assets, string? name, int size, int first)
    {
        if (name is null || FindLayerFile(assets, name) is not { } path) return null;
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
            Span<byte> magic = stackalloc byte[4];
            if (RandomAccess.Read(file, magic, 0) < 4
                || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(magic) != DdsReader.Magic)
                return null;

            var dds = DdsReader.ReadKept(file, w => DropUnusedNormalMips(w, size, first), out var whole, Data.BoundedBytePool.Streaming);
            try
            {
                if (whole.Format != DdsFormat.Bc5 || whole.IsCubemap || whole.IsVolume || whole.ImageCount != 1) return null;
                if (whole.Width != whole.Height || whole.Width >= size || !int.IsPow2(whole.Width)) return null;

                int gap = (int)Math.Log2(size / whole.Width), fileLevels = (int)Math.Log2(whole.Width) + 1;
                if (whole.MipCount < fileLevels || whole.Surfaces.Count < whole.MipCount) return null;

                int levelCount = (int)Math.Log2(size) + 1;
                int dropped = whole.MipCount - dds.MipCount;
                var levels = new byte[levelCount - first][];
                RgbaImage? baseImage = null;
                for (int l = first; l < levelCount; l++)
                {
                    if (l < gap)
                    {
                        baseImage ??= DecodeDdsSurface(dds, 0);
                        int side = Math.Max(size >> l, 1);
                        var resized = Resize(baseImage, side);
                        Normalise(resized);
                        levels[l - first] = EncodeBc5(resized, side);
                        continue;
                    }

                    var surface = dds.Surface(0, l - gap - dropped);
                    int expected = 16 * ((surface.Width + 3) / 4) * ((surface.Height + 3) / 4);
                    if (surface.Length < expected) return null;

                    levels[l - first] = dds.Data.AsSpan(surface.Offset, expected).ToArray();
                }
                return levels;
            }
            finally
            {
                Data.BoundedBytePool.Streaming.Return(dds.Data);
            }
        }
        catch (Exception e) when (e is DdsFormatException or InvalidOperationException or IOException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The levels of a DDS normal map from <paramref name="first"/> down to 1 x 1 at target <paramref name="size"/>², decoded as stored and made
    /// unit-length (upscaling only levels above a smaller DDS's width while keeping its stored mips from its width down); null when the file is not a
    /// square power-of-two DDS with a full mip chain. The game samples a terrain normal map's own mips, and the stored levels of some maps are far
    /// flatter than means of level 0 (docs/render-terrain.md, "Stored normal mips").
    /// </summary>
    static byte[][]? StoredNormalLevels(AssetLocator assets, string? name, int size, int first)
    {
        if (name is null || FindLayerFile(assets, name) is not { } path) return null;
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
            Span<byte> magic = stackalloc byte[4];
            if (RandomAccess.Read(file, magic, 0) < 4
                || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(magic) != DdsReader.Magic)
                return null;

            var dds = DdsReader.ReadKept(file, w => DropUnusedNormalMips(w, size, first), out var whole, Data.BoundedBytePool.Streaming);
            try
            {
                if (whole.Width != whole.Height || !int.IsPow2(whole.Width) || whole.IsCubemap || whole.IsVolume) return null;

                int levelCount = (int)Math.Log2(size) + 1;
                int gap = whole.Width < size ? (int)Math.Log2(size / whole.Width) : 0;
                int baseShift = whole.Width >= size ? (int)Math.Log2(whole.Width / size) : 0;
                int neededFileMips = whole.Width >= size ? baseShift + levelCount : (int)Math.Log2(whole.Width) + 1;
                if (neededFileMips > whole.MipCount) return null;

                int dropped = whole.MipCount - dds.MipCount;
                var levels = new byte[levelCount - first][];
                RgbaImage? baseImage = null;
                for (int l = first; l < levelCount; l++)
                {
                    if (l < gap)
                    {
                        baseImage ??= DecodeDdsSurface(dds, 0);
                        levels[l - first] = Resize(baseImage, Math.Max(size >> l, 1));
                    }
                    else
                    {
                        int srcLevel = baseShift + l - gap - dropped;
                        levels[l - first] = DecodeDdsSurface(dds, srcLevel).Pixels;
                    }
                    Normalise(levels[l - first]);
                }
                return levels;
            }
            finally
            {
                Data.BoundedBytePool.Streaming.Return(dds.Data);
            }
        }
        catch (Exception e) when (e is DdsFormatException or InvalidOperationException or IOException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Drops DDS top mip levels above the first level needed for a normal map at target <paramref name="size"/> starting at <paramref name="first"/>.
    /// </summary>
    static DdsFile DropUnusedNormalMips(DdsFile whole, int size, int first)
    {
        if (whole.Width != whole.Height || !int.IsPow2(whole.Width) || whole.IsCubemap || whole.IsVolume) return whole;

        int levelCount = (int)Math.Log2(size) + 1;
        int gap = whole.Width < size ? (int)Math.Log2(size / whole.Width) : 0;
        int baseShift = whole.Width >= size ? (int)Math.Log2(whole.Width / size) : 0;
        int neededFileMips = whole.Width >= size ? baseShift + levelCount : (int)Math.Log2(whole.Width) + 1;
        if (neededFileMips > whole.MipCount) return whole;

        int drop = Math.Max(baseShift + first - gap, 0);
        return DropMips(whole, drop);
    }

    /// <summary>
    /// Drops <paramref name="levels"/> top mip levels from a single-image 2D DDS of any format (including BC5 and DX10 headers) so
    /// <see cref="DdsReader.ReadKept"/> skips unread top levels on disk.
    /// </summary>
    static DdsFile DropMips(DdsFile dds, int levels)
    {
        if (levels <= 0 || dds.IsCubemap || dds.IsVolume || dds.ImageCount != 1 || dds.Surfaces.Count < dds.MipCount) return dds;

        int drop = 0, w = dds.Width, h = dds.Height, mips = dds.MipCount;
        while (drop < levels && mips >= 2 && w >= 2 && h >= 2)
        {
            drop++;
            mips--;
            w = Math.Max(w / 2, 1);
            h = Math.Max(h / 2, 1);
        }
        if (drop == 0) return dds;

        var surfaces = new List<DdsSurface>(mips);
        for (int i = drop; i < dds.MipCount; i++) surfaces.Add(dds.Surfaces[i] with { Level = i - drop });
        return new DdsFile
        {
            Data = dds.Data,
            Width = w,
            Height = h,
            Depth = 1,
            MipCount = mips,
            ImageCount = 1,
            IsCubemap = false,
            IsVolume = false,
            Format = dds.Format,
            FourCc = dds.FourCc,
            DxgiFormat = dds.DxgiFormat,
            Masks = dds.Masks,
            HeaderFlags = dds.HeaderFlags,
            HeaderSize = dds.HeaderSize,
            Surfaces = surfaces,
        };
    }

    /// <summary>
    /// Decodes one DDS surface to RGBA8, reconstructing unit Z into blue for <see cref="DdsFormat.Bc5"/> (whose decoder leaves blue zero).
    /// </summary>
    static RgbaImage DecodeDdsSurface(DdsFile dds, int level)
    {
        var image = DdsDecoder.Decode(dds, 0, level);
        if (dds.Format == DdsFormat.Bc5) ReconstructBc5Z(image.Pixels);
        return image;
    }

    /// <summary>
    /// Rebuilds the blue channel (Z = sqrt(max(1 - x² - y², 0))) of an RGBA8 image decoded from <see cref="DdsFormat.Bc5"/> using SIMD.
    /// </summary>
    static void ReconstructBc5Z(byte[] rgba)
    {
        int pixels = rgba.Length / 4;
        int lanes = Vector<float>.Count;
        int p = 0;
        if (Vector.IsHardwareAccelerated && pixels >= lanes)
        {
            Span<float> rBuf = stackalloc float[lanes];
            Span<float> gBuf = stackalloc float[lanes];
            Span<int> bBuf = stackalloc int[lanes];
            var scaleIn = new Vector<float>(2f / 255f);
            var one = Vector<float>.One;
            var zero = Vector<float>.Zero;
            var half = new Vector<float>(0.5f);
            var scaleOut = new Vector<float>(255f);
            var maxOut = new Vector<float>(255f);
            for (; p <= pixels - lanes; p += lanes)
            {
                for (int k = 0; k < lanes; k++)
                {
                    int o = (p + k) * 4;
                    rBuf[k] = rgba[o];
                    gBuf[k] = rgba[o + 1];
                }
                var x = new Vector<float>(rBuf) * scaleIn - one;
                var y = new Vector<float>(gBuf) * scaleIn - one;
                var z = Vector.SquareRoot(Vector.Max(one - x * x - y * y, zero));
                var b = Vector.ConvertToInt32(Vector.Min(Vector.Max((z * half + half) * scaleOut + half, zero), maxOut));
                b.CopyTo(bBuf);
                for (int k = 0; k < lanes; k++) rgba[(p + k) * 4 + 2] = (byte)bBuf[k];
            }
        }
        for (; p < pixels; p++)
        {
            int i = p * 4;
            float x = rgba[i] / 255f * 2 - 1, y = rgba[i + 1] / 255f * 2 - 1;
            float z = MathF.Sqrt(MathF.Max(1 - x * x - y * y, 0));
            rgba[i + 2] = (byte)Math.Clamp((int)((z * 0.5f + 0.5f) * 255 + 0.5f), 0, 255);
        }
    }

    /// <summary>
    /// A layer file: <paramref name="name"/> as given, else its file name alone; null when neither is found.
    /// </summary>
    static string? FindLayerFile(AssetLocator assets, string name) =>
        assets.Find(name) ?? assets.Find(Path.GetFileName(name.Replace('\\', '/')));

    /// <summary>
    /// A near normal layer's level 0 as RGBA8 at <paramref name="size"/>², unit-length; flat (straight up) when the file is missing or unreadable.
    /// </summary>
    static byte[] NearNormalLevel0(AssetLocator assets, string? name, int size, List<string> problems)
    {
        if (ReadImage(assets, name, size) is { } image)
        {
            var resized = Resize(image, size);
            Normalise(resized);
            return resized;
        }

        if (name is not null) problems.Add($"terrain texture not found or unreadable: {name}");
        var level0 = new byte[size * size * 4];
        for (int i = 0; i < level0.Length; i += 4) (level0[i], level0[i + 1], level0[i + 2], level0[i + 3]) = (128, 128, 255, 255);
        return level0;
    }

    /// <summary>
    /// Makes every texel of an RGBA8 normal map a unit vector. The game lights with <c>normalize(rgb * 2 - 1)</c> (terrainfp4.hlsl, deferred.hlsl),
    /// and most of its terrain maps store a blue of 1 over any x and y (lengths up to 1.34): x and y kept as stored, with z rebuilt from them, tilt
    /// such a normal far more than the game does.
    /// </summary>
    internal static void Normalise(byte[] rgba)
    {
        int pixels = rgba.Length / 4;
        if (pixels < 512 * 512)
        {
            NormaliseRange(rgba, 0, pixels);
            return;
        }

        const int chunk = 65536;
        Parallel.For(0, (pixels + chunk - 1) / chunk, b => NormaliseRange(rgba, b * chunk, Math.Min((b + 1) * chunk, pixels)));
    }

    /// <summary>
    /// Normalises pixels [<paramref name="from"/>, <paramref name="to"/>) of an RGBA8 normal map in place using SIMD.
    /// </summary>
    static void NormaliseRange(byte[] rgba, int from, int to)
    {
        int p = Vector.IsHardwareAccelerated ? NormaliseVectors(rgba, from, to) : from;
        for (; p < to; p++)
        {
            int i = p * 4;
            float x = rgba[i] / 255f * 2 - 1;
            float y = rgba[i + 1] / 255f * 2 - 1;
            float z = rgba[i + 2] / 255f * 2 - 1;
            float length = MathF.Sqrt(x * x + y * y + z * z);
            if (length < 1e-4f) (x, y, z) = (0, 0, 1);
            else (x, y, z) = (x / length, y / length, z / length);

            rgba[i] = (byte)Math.Clamp((int)((x * 0.5f + 0.5f) * 255 + 0.5f), 0, 255);
            rgba[i + 1] = (byte)Math.Clamp((int)((y * 0.5f + 0.5f) * 255 + 0.5f), 0, 255);
            rgba[i + 2] = (byte)Math.Clamp((int)((z * 0.5f + 0.5f) * 255 + 0.5f), 0, 255);
        }
    }

    /// <summary>
    /// The SIMD part of <see cref="NormaliseRange"/>: normalises whole <see cref="Vector{T}"/> widths of pixels from <paramref name="from"/> and
    /// returns the first pixel left for the scalar loop.
    /// </summary>
    static int NormaliseVectors(byte[] rgba, int from, int to)
    {
        int lanes = Vector<float>.Count;
        int p = from;
        if (to - from < lanes) return p;

        Span<float> rBuf = stackalloc float[lanes];
        Span<float> gBuf = stackalloc float[lanes];
        Span<float> bBuf = stackalloc float[lanes];
        Span<int> rOut = stackalloc int[lanes];
        Span<int> gOut = stackalloc int[lanes];
        Span<int> bOut = stackalloc int[lanes];
        var scaleIn = new Vector<float>(2f / 255f);
        for (; p <= to - lanes; p += lanes)
        {
            for (int k = 0; k < lanes; k++)
            {
                int o = (p + k) * 4;
                rBuf[k] = rgba[o];
                gBuf[k] = rgba[o + 1];
                bBuf[k] = rgba[o + 2];
            }

            var x = new Vector<float>(rBuf) * scaleIn - Vector<float>.One;
            var y = new Vector<float>(gBuf) * scaleIn - Vector<float>.One;
            var z = new Vector<float>(bBuf) * scaleIn - Vector<float>.One;
            UnitVectors(ref x, ref y, ref z);
            ToUnorm8(x, rOut);
            ToUnorm8(y, gOut);
            ToUnorm8(z, bOut);

            for (int k = 0; k < lanes; k++)
            {
                int o = (p + k) * 4;
                rgba[o] = (byte)rOut[k];
                rgba[o + 1] = (byte)gOut[k];
                rgba[o + 2] = (byte)bOut[k];
            }
        }

        return p;
    }

    /// <summary>
    /// Makes each lane's (<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>) unit length; one shorter than 1e-4 becomes (0, 0, 1).
    /// </summary>
    static void UnitVectors(ref Vector<float> x, ref Vector<float> y, ref Vector<float> z)
    {
        var one = Vector<float>.One;
        var len = Vector.SquareRoot(x * x + y * y + z * z);
        var small = Vector.LessThan(len, new Vector<float>(1e-4f));
        var inv = one / Vector.ConditionalSelect(small, one, len);
        x = Vector.ConditionalSelect(small, Vector<float>.Zero, x * inv);
        y = Vector.ConditionalSelect(small, Vector<float>.Zero, y * inv);
        z = Vector.ConditionalSelect(small, one, z * inv);
    }

    /// <summary>
    /// A component in -1..1 as an 8-bit unorm value per lane (<c>v * 127.5 + 128</c>, clamped to 0..255, truncated) into <paramref name="into"/>.
    /// </summary>
    static void ToUnorm8(Vector<float> v, Span<int> into)
    {
        var scaled = v * new Vector<float>(127.5f) + new Vector<float>(128f);
        Vector.ConvertToInt32(Vector.Min(Vector.Max(scaled, Vector<float>.Zero), new Vector<float>(255f))).CopyTo(into);
    }

    /// <summary>
    /// The red and green channels of a square RGBA8 level as BC5 blocks; a level under 4 x 4 is padded by repeating its edge texels.
    /// </summary>
    static byte[] EncodeBc5(byte[] rgba, int side)
    {
        if (side >= 4) return Meitou.Game.Rendering.Impostors.ImpostorEncoder.EncodeBc5(rgba, side);

        var padded = new byte[4 * 4 * 4];
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
                Array.Copy(rgba, (Math.Min(y, side - 1) * side + Math.Min(x, side - 1)) * 4, padded, (y * 4 + x) * 4, 4);
        return Meitou.Game.Rendering.Impostors.ImpostorEncoder.EncodeBc5(padded, 4);
    }

    /// <summary>
    /// The height levels of a layer for <see cref="GroundRelief"/>, R8 with mips: its normal map decoded at <paramref name="size"/>² and integrated
    /// (<see cref="NormalHeight.FromNormals"/>, in the frame the game lights it in), and <paramref name="steep"/> 1 / (side × the height's
    /// steepness): the depth, as a fraction of the tile, that gives a root-mean-square slope of 1. Null for a normal map that is missing or cannot be
    /// read (the layer stays flat). <paramref name="relief"/>: the share of its depth the layer keeps (<see cref="GroundSoftness.Relief"/>). A map found
    /// mirrored (<see cref="LoadNormalFrame"/>) is integrated with its red turned round, the surface it is authored as, which is how
    /// <see cref="NormalFrame.Fix"/> (the default) lights it.
    /// </summary>
    static byte[][]? LoadHeight(AssetLocator assets, string? normalName, int size, float relief, out float steep)
    {
        steep = 0;
        if (ReadImage(assets, normalName, size) is not { } normals) return null;

        bool mirrored = LoadNormalFrame(assets, normalName);
        var height = NormalHeight.FromNormals(Resize(normals, size), size, out float steepness, GroundRelief.Tilt, mirrored);
        // The table's share of the depth (GroundSoftness.Relief: 1 unless a line gives the texture another), through the depth rule's power.
        steep = steepness > 0 && relief > 0 ? MathF.Pow(relief, 1 / MathF.Max(GroundRelief.ScaleFollow, 0.05f)) / (size * steepness) : 0;
        var levels = new byte[(int)Math.Log2(size) + 1][];
        levels[0] = height;
        for (int l = 1; l < levels.Length; l++)
        {
            int s = Math.Max(size >> l, 1), p = s * 2;
            var src = levels[l - 1];
            levels[l] = new byte[s * s];
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    levels[l][y * s + x] = (byte)((src[2 * y * p + 2 * x] + src[2 * y * p + 2 * x + 1] + src[(2 * y + 1) * p + 2 * x]
                        + src[(2 * y + 1) * p + 2 * x + 1] + 2) / 4);
                }
        }
        return levels;
    }

    /// <summary>
    /// A layer texture decoded at its first level no smaller than <paramref name="size"/>; null when it is missing or cannot be read.
    /// </summary>
    static RgbaImage? ReadImage(AssetLocator assets, string? name, int size)
    {
        if (name is null) return null;
        var path = FindLayerFile(assets, name);
        if (path is null) return null;
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
            Span<byte> magic = stackalloc byte[4];
            if (RandomAccess.Read(file, magic, 0) == 4
                && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(magic) == DdsReader.Magic)
            {
                var dds = DdsReader.ReadKept(file, w =>
                {
                    int drop = 0;
                    while (drop + 1 < w.MipCount && Math.Max(w.Width >> (drop + 1), 1) >= size) drop++;
                    return DropMips(w, drop);
                }, out _, Data.BoundedBytePool.Streaming);
                try
                {
                    int level = 0;
                    while (level + 1 < dds.MipCount && Math.Max(dds.Width >> (level + 1), 1) >= size) level++;
                    return DecodeDdsSurface(dds, level);
                }
                finally
                {
                    Data.BoundedBytePool.Streaming.Return(dds.Data);
                }
            }
            return TextureLoader.LoadImageFile(path);
        }
        catch (Exception e) when (e is DdsFormatException or InvalidOperationException or IOException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The height of a layer without one: 255 (the top) everywhere (its steepness factor 0 keeps it out of the relief).
    /// </summary>
    static byte[][] FlatHeight(int size)
    {
        var levels = new byte[(int)Math.Log2(size) + 1][];
        for (int l = 0; l < levels.Length; l++)
        {
            int s = Math.Max(size >> l, 1);
            levels[l] = new byte[s * s];
            Array.Fill(levels[l], (byte)255);
        }
        return levels;
    }

    /// <summary>
    /// An RGBA8 image at <paramref name="size"/>²: box filter when shrinking, periodic bilinear when growing (tiling terrain layers).
    /// </summary>
    static byte[] Resize(RgbaImage image, int size)
    {
        if (image.Width == size && image.Height == size) return (byte[])image.Pixels.Clone();

        if (image.Width < size || image.Height < size) return ResizeBilinear(image, size);

        var result = new byte[size * size * 4];
        int sw = image.Width, sh = image.Height;
        var src = image.Pixels;
        void Row(int y)
        {
            int sy0 = y * sh / size, sy1 = Math.Max(sy0 + 1, (y + 1) * sh / size);
            for (int x = 0; x < size; x++)
            {
                int sx0 = x * sw / size, sx1 = Math.Max(sx0 + 1, (x + 1) * sw / size);
                int r = 0, g = 0, b = 0, a = 0, n = 0;
                for (int sy = sy0; sy < sy1; sy++)
                    for (int sx = sx0; sx < sx1; sx++)
                    {
                        int o = (sy * sw + sx) * 4;
                        r += src[o];
                        g += src[o + 1];
                        b += src[o + 2];
                        a += src[o + 3];
                        n++;
                    }
                int d = (y * size + x) * 4;
                (result[d], result[d + 1], result[d + 2], result[d + 3]) = ((byte)(r / n), (byte)(g / n), (byte)(b / n), (byte)(a / n));
            }
        }
        if (size >= 512) Parallel.For(0, size, Row);
        else for (int y = 0; y < size; y++) Row(y);
        return result;
    }

    /// <summary>
    /// Periodic bilinear upscale of <paramref name="image"/> to <paramref name="size"/>² (half-texel aligned, wrapping across tile edges) using SIMD
    /// across all four RGBA channels per pixel.
    /// </summary>
    static byte[] ResizeBilinear(RgbaImage image, int size)
    {
        var result = new byte[size * size * 4];
        int sw = image.Width, sh = image.Height;
        var src = image.Pixels;
        float scaleX = (float)sw / size, scaleY = (float)sh / size;
        var zero = Vector128<float>.Zero;
        var half = Vector128.Create(0.5f);
        var max = Vector128.Create(255f);
        Parallel.For(0, size, y =>
        {
            float fy = (y + 0.5f) * scaleY - 0.5f;
            int y0 = (int)MathF.Floor(fy);
            float ty = fy - y0;
            int iy0 = (y0 % sh + sh) % sh, iy1 = (iy0 + 1) % sh;
            float wy0 = 1 - ty, wy1 = ty;
            int row0 = iy0 * sw, row1 = iy1 * sw, dstRow = y * size;
            for (int x = 0; x < size; x++)
            {
                float fx = (x + 0.5f) * scaleX - 0.5f;
                int x0 = (int)MathF.Floor(fx);
                float tx = fx - x0;
                int ix0 = (x0 % sw + sw) % sw, ix1 = (ix0 + 1) % sw;
                float w00 = (1 - tx) * wy0, w10 = tx * wy0, w01 = (1 - tx) * wy1, w11 = tx * wy1;
                int o00 = (row0 + ix0) * 4, o10 = (row0 + ix1) * 4, o01 = (row1 + ix0) * 4, o11 = (row1 + ix1) * 4;
                var v = LoadRgba(src, o00) * w00 + LoadRgba(src, o10) * w10 + LoadRgba(src, o01) * w01 + LoadRgba(src, o11) * w11;
                var q = Vector128.ConvertToInt32(Vector128.Min(Vector128.Max(v + half, zero), max));
                int d = (dstRow + x) * 4;
                result[d] = (byte)q.GetElement(0);
                result[d + 1] = (byte)q.GetElement(1);
                result[d + 2] = (byte)q.GetElement(2);
                result[d + 3] = (byte)q.GetElement(3);
            }
        });
        return result;
    }

    /// <summary>
    /// Loads four RGBA bytes at <paramref name="offset"/> into a 4-lane float vector.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<float> LoadRgba(byte[] src, int offset) =>
        Vector128.Create((float)src[offset], src[offset + 1], src[offset + 2], src[offset + 3]);

    /// <summary>
    /// Converts a stored BC1/BC3 DDS level smaller than <paramref name="size"/>² into a full chain of <paramref name="levelCount"/> levels:
    /// bilinear-upscales and encodes only the levels above the file's width and reuses its stored blocks from its width down; null otherwise.
    /// </summary>
    static byte[][]? UpscaleStored(DdsFile dds, int size, int levelCount, bool diffuse)
    {
        if (dds.Format is not (DdsFormat.Bc1 or DdsFormat.Bc3) || dds.IsCubemap || dds.IsVolume || dds.ImageCount != 1) return null;
        if (dds.Width != dds.Height || dds.Width >= size || !int.IsPow2(dds.Width)) return null;

        int fileLevels = (int)Math.Log2(dds.Width) + 1;
        if (dds.MipCount < fileLevels || dds.Surfaces.Count < dds.MipCount) return null;

        int gap = (int)Math.Log2(size / dds.Width);
        if (gap + fileLevels != levelCount) return null;

        var levels = new byte[levelCount][];
        for (int l = 0; l < fileLevels; l++)
        {
            var surface = dds.Surface(0, l);
            int expected = (dds.Format == DdsFormat.Bc1 ? 8 : 16) * ((surface.Width + 3) / 4) * ((surface.Height + 3) / 4);
            if (surface.Length < expected) return null;

            var data = dds.Data.AsSpan(surface.Offset, expected);
            levels[gap + l] = ConvertStoredBlocks(data, dds.Format, diffuse);
        }

        var baseImage = DdsDecoder.Decode(dds, 0, 0);
        for (int l = 0; l < gap; l++)
        {
            int side = Math.Max(size >> l, 1);
            var upscaled = ResizeBilinear(baseImage, side);
            levels[l] = diffuse ? BlockCompression.EncodeBc3(upscaled, side, side) : BlockCompression.EncodeBc1(upscaled, side, side);
        }
        return levels;
    }

    /// <summary>
    /// Copies or block-converts one stored BC1/BC3 surface to BC3 (<paramref name="diffuse"/>) or BC1.
    /// </summary>
    static byte[] ConvertStoredBlocks(ReadOnlySpan<byte> data, DdsFormat format, bool diffuse) => (format, diffuse) switch
    {
        (DdsFormat.Bc3, true) or (DdsFormat.Bc1, false) => data.ToArray(),
        (DdsFormat.Bc1, true) => BlockCompression.Bc1ToBc3(data),
        _ => BlockCompression.Bc3ToBc1(data),
    };

    /// <summary>
    /// The top levels <see cref="AsStored"/> would not use of a DDS (the same conditions): how many to drop on reading, 0 when it is not taken as
    /// stored.
    /// </summary>
    static int StoredShift(DdsFile dds, int size, int levelCount)
    {
        if (dds.Format is not (DdsFormat.Bc1 or DdsFormat.Bc3) || dds.IsCubemap || dds.IsVolume || dds.ImageCount != 1) return 0;
        if (dds.Width != dds.Height || dds.Width < size || !int.IsPow2(dds.Width)) return 0;
        int shift = (int)Math.Log2(dds.Width / size);
        return shift + levelCount > dds.MipCount || dds.Surfaces.Count < dds.MipCount ? 0 : shift;
    }

    /// <summary>
    /// The levels of a DDS that can go into the array as stored (see <see cref="LoadLayer"/>), or null.
    /// </summary>
    static byte[][]? AsStored(DdsFile dds, int size, int levelCount, bool diffuse)
    {
        if (dds.Format is not (DdsFormat.Bc1 or DdsFormat.Bc3) || dds.IsCubemap || dds.IsVolume || dds.ImageCount != 1) return null;
        if (dds.Width != dds.Height || dds.Width < size || !int.IsPow2(dds.Width)) return null;
        int shift = (int)Math.Log2(dds.Width / size);
        if (shift + levelCount > dds.MipCount || dds.Surfaces.Count < dds.MipCount) return null;
        var levels = new byte[levelCount][];
        for (int l = 0; l < levelCount; l++)
        {
            var surface = dds.Surface(0, shift + l);
            int expected = (dds.Format == DdsFormat.Bc1 ? 8 : 16) * ((surface.Width + 3) / 4) * ((surface.Height + 3) / 4);
            if (surface.Length < expected) return null;
            var data = dds.Data.AsSpan(surface.Offset, expected);
            levels[l] = ConvertStoredBlocks(data, dds.Format, diffuse);
        }
        return levels;
    }

    /// <summary>
    /// The full mip chain of an RGBA8 image (power-of-two sides) by 2 Ã— 2 box filtering; level 0 is the image itself.
    /// </summary>
    internal static byte[][] Mips(byte[] baseLevel, int width, int height, int maxLevels = int.MaxValue, bool pooled = false)
    {
        int count = Math.Min((int)Math.Log2(Math.Max(width, height)) + 1, maxLevels);
        var levels = new byte[count][];
        levels[0] = baseLevel;
        for (int l = 1; l < count; l++)
        {
            int w = Math.Max(width >> l, 1), h = Math.Max(height >> l, 1), pw = Math.Max(width >> (l - 1), 1), ph = Math.Max(height >> (l - 1), 1);
            var src = levels[l - 1];
            var dst = pooled ? BoundedBytePool.Streaming.Rent(w * h * 4) : new byte[w * h * 4];
            bool fast = pw == w * 2 && ph == h * 2 && w >= 2 && Vector128.IsHardwareAccelerated;
            Parallel.For(0, h, y =>
            {
                if (fast)
                {
                    BoxDownRowRgba(src, dst, y, w, pw);
                    return;
                }
                int y1 = Math.Min(2 * y + 1, ph - 1);
                for (int x = 0; x < w; x++)
                {
                    int x1 = Math.Min(2 * x + 1, pw - 1);
                    for (int c = 0; c < 4; c++)
                    {
                        dst[(y * w + x) * 4 + c] = (byte)((src[(2 * y * pw + 2 * x) * 4 + c] + src[(2 * y * pw + x1) * 4 + c] +
                            src[(y1 * pw + 2 * x) * 4 + c] + src[(y1 * pw + x1) * 4 + c] + 2) / 4);
                    }
                }
            });
            levels[l] = dst;
        }
        return levels;
    }

    /// <summary>
    /// 2 × 2 box-filters one RGBA8 row using portable 128-bit SIMD (two output pixels / four source pixels per iteration).
    /// </summary>
    static void BoxDownRowRgba(byte[] src, byte[] dst, int y, int w, int pw)
    {
        int r0 = 2 * y * pw * 4, r1 = (2 * y + 1) * pw * 4, d = y * w * 4;
        var two = Vector64.Create((ushort)2);
        ref byte srcRef = ref MemoryMarshal.GetArrayDataReference(src);
        ref byte dstRef = ref MemoryMarshal.GetArrayDataReference(dst);
        int x = 0;
        for (; x <= w - 2; x += 2)
        {
            int so = x * 8;
            var a = Vector128.LoadUnsafe(ref srcRef, (nuint)(r0 + so));
            var b = Vector128.LoadUnsafe(ref srcRef, (nuint)(r1 + so));
            var (aLo, aHi) = Vector128.Widen(a);
            var (bLo, bHi) = Vector128.Widen(b);
            var s0 = aLo + bLo;
            var s1 = aHi + bHi;
            var p0 = (s0.GetLower() + s0.GetUpper() + two) >>> 2;
            var p1 = (s1.GetLower() + s1.GetUpper() + two) >>> 2;
            var packed = Vector128.Narrow(Vector128.Create(p0, p1), Vector128<ushort>.Zero);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, d + x * 4), packed.AsUInt64().GetElement(0));
        }
        for (; x < w; x++)
        {
            int so = x * 8, doff = d + x * 4;
            for (int c = 0; c < 4; c++)
                dst[doff + c] = (byte)((src[r0 + so + c] + src[r0 + so + 4 + c] + src[r1 + so + c] + src[r1 + so + 4 + c] + 2) >> 2);
        }
    }

    /// <summary>
    /// Every mip level of a square RGBA8 image (see <see cref="Mips(byte[], int, int, int, bool)"/>).
    /// </summary>
    internal static byte[][] Mips(byte[] baseLevel, int size) => Mips(baseLevel, size, size);

    #endregion

    #region Overlay and colour windows

    // Two textures addressed toroidally: texel (X mod W) holds pixel X of the window, so moving the window rewrites
    // only the strips that came into view, in place. (A fresh texture per window stalled the driver for ~50 ms at
    // its first use.) Mips stop at level 6, where a texel is 64 map pixels: the window origin is aligned to that.

    /// <summary>
    /// Mip levels of the window textures (0..6).
    /// </summary>
    const int MapLevels = 7;

    /// <summary>
    /// The overlay and colour maps' tiles and window cutting (null: the maps are missing).
    /// </summary>
    readonly MapWindows? _mapWindows;

    /// <summary>
    /// The window compose running on a worker (null: none).
    /// </summary>
    Task<MapWindows.Update>? _mapJob;

    /// <summary>
    /// A compose's upload is under way.
    /// </summary>
    bool _mapUploading;

    /// <summary>
    /// The drawn windows' origin in overlay pixels (<see cref="int.MinValue"/>: none yet).
    /// </summary>
    int _validPx = int.MinValue, _validPz = int.MinValue;

    /// <summary>
    /// The standby window pairs.
    /// </summary>
    readonly List<MapStandby> _mapStandbys = [];

    /// <summary>
    /// The ground paint patches the windows are composed with (docs/game/map-patches.md): the layer's, taken up by <see cref="FollowPaint"/>.
    /// </summary>
    MapPatches _paintSeen = MapPatches.Empty(MapKind.Paint);

    /// <summary>
    /// World rectangles (x0, z0, x1, z1) whose drawn ground paint changed since <see cref="TakePainted"/> last emptied it: the material baked from
    /// the overlay there is stale.
    /// </summary>
    readonly List<Vector4> _painted = [];

    /// <summary>
    /// The standby the running compose and its upload write, or null: the drawn pair.
    /// </summary>
    MapStandby? _mapTarget;

    /// <summary>
    /// 0 no overlay/colour maps (missing), 1 still loading, 2 ready (<see cref="Region"/> is valid).
    /// </summary>
    public int MapState { get; private set; }

    /// <summary>
    /// x0, z0, 1/width, 1/depth of the overlay and colour windows in world units (the two cover the same square).
    /// </summary>
    public Vector4 Region { get; private set; }

    /// <summary>
    /// Places kept loaded (<see cref="WorldTextureCache.Areas"/>, set by <see cref="TerrainStreamer"/>).
    /// </summary>
    internal int Areas { get; set; } = 1;

    /// <summary>
    /// Video memory pressure: while it is on no standby pair is made or written.
    /// </summary>
    internal VramGuard? Guard { get; set; }

    /// <summary>
    /// A window pair uploaded but not drawn, round a kept point outside the drawn window ("Keep textures at characters"): when the eye arrives there
    /// it is swapped with the drawn pair (the shaders read whichever is current), and the pair it replaces stays as the standby for where the eye
    /// was.
    /// </summary>
    sealed class MapStandby
    {
        /// <summary>
        /// The pair's overlay and colour textures.
        /// </summary>
        public TerrainTexture Overlay = null!, Colour = null!;

        /// <summary>
        /// Its windows' origin in overlay pixels (<see cref="int.MinValue"/>: none yet).
        /// </summary>
        public int Px = int.MinValue, Pz = int.MinValue;

        /// <summary>
        /// Its windows are whole (false while a compose writes them).
        /// </summary>
        public bool Valid;
    }

    /// <summary>
    /// At most this many standby pairs (about 45 MB of video memory each: the 2048² RGBA8 overlay and the 4096² BC3 colour with their levels):
    /// one per kept place (<see cref="Areas"/> less the eye's), at least 2, at most 6.
    /// </summary>
    int MaxMapStandbys => Guard?.Pressure == true ? 0 : Math.Clamp(Areas - 1, 0, MapStandbyTier);

    /// <summary>
    /// The device's allowance for standby map pairs.
    /// </summary>
    int MapStandbyTier => Gpu.VideoMemoryBudget switch
    {
        > 0 and <= (4ul << 30) => 0,
        > (4ul << 30) and <= (6ul << 30) => 1,
        > (6ul << 30) and <= (8ul << 30) => 2,
        _ => 6,
    };

    /// <summary>
    /// Makes the drawn overlay and colour window textures (the colour BC3 when the colour tiles allow blocks).
    /// </summary>
    void AllocateMaps()
    {
        _overlayTexture = EmptyMap(InternalFormat.Rgba8, _mapWindows!.OverlayPixels, MapLevels, "terrain overlay map");
        _colourTexture = EmptyMap(_mapWindows.CompressedColour ? FormatOf(diffuse: true) : InternalFormat.Rgba8, _mapWindows.ColourPixels, MapLevels,
            "terrain colour map");
    }

    /// <summary>
    /// Takes a finished compose into its upload; then, with no compose or upload under way, swaps in a standby round the eye, or composes the drawn
    /// window again when the eye is past the recentre distance, else a standby for a kept point.
    /// </summary>
    void UpdateMaps(Vector3 eye, UploadQueue uploads, IReadOnlyList<Vector3>? kept)
    {
        if (_mapWindows is null || MapState == 0) return;

        TrimMapStandbys();
        if (_mapJob is { IsCompleted: true } job)
        {
            _mapJob = null;
            MapWindows.Update? result = null;
            try
            {
                result = job.Result;
            }
            catch (AggregateException e)
            {
                Console.WriteLine($"warning   overlay maps: {e.InnerException?.Message ?? e.Message}");
            }
            if (result is null) { if (MapState == 1 && _mapTarget is null) MapState = 0; }
            else if (_mapTarget is not null && MaxMapStandbys == 0) result.Release();
            else BeginMapUpload(result, uploads, _mapTarget);
        }
        if (_mapJob is not null || _mapUploading) return;

        var (px, pz) = _mapWindows.DesiredOrigin(eye.X, eye.Z);
        // In 64 bits: the unset origin is int.MinValue, and 0 - int.MinValue wraps back to it in 32 (Math.Abs then throws).
        static bool Near(int ax, int az, int bx, int bz, int reach) => Math.Abs((long)ax - bx) <= reach && Math.Abs((long)az - bz) <= reach;
        int recentre = _mapWindows.RecentreOverlayPixels;
        bool far = !Near(px, pz, _validPx, _validPz, recentre);

        var mapsNow = TerrainEditLayer.Shared.Maps;
        if (MapState == 2 && far && (mapsNow.OriginZoneX, mapsNow.OriginZoneZ) != _paintOriginSeen)
        {
            _paintOriginSeen = (mapsNow.OriginZoneX, mapsNow.OriginZoneZ);
            _paintSeen = mapsNow.Paint;
            foreach (var standby in _mapStandbys) standby.Valid = false;
            _mapTarget = null;
            var result = _mapWindows.Compose(px, pz, null, _paintSeen);
            BeginMapUpload(result, uploads, null);
            return;
        }

        if (MapState == 2 && FollowPaint(uploads)) return;
        if (MapState == 2 && far && _mapStandbys.Find(s => s.Valid && Near(px, pz, s.Px, s.Pz, recentre)) is { } ready)
        {
            // The eye jumped to a kept character: its standby is drawn at once (a move within the recentre distance follows as usual).
            (_overlayTexture, ready.Overlay) = (ready.Overlay, _overlayTexture!);
            (_colourTexture, ready.Colour) = (ready.Colour, _colourTexture!);
            (_validPx, ready.Px) = (ready.Px, _validPx);
            (_validPz, ready.Pz) = (ready.Pz, _validPz);
            Region = _mapWindows.RegionOf(_validPx, _validPz);
            return;
        }
        if (MapState == 2 && !far)
        {
            PrepareMapStandby(kept);
            return;
        }
        (int, int)? old = MapState == 2 ? (_validPx, _validPz) : null;
        _mapTarget = null;
        var paint = _paintSeen;
        _mapJob = BackgroundWork.Run(() => _mapWindows.Compose(px, pz, old, paint));
    }

    /// <summary>
    /// Takes up the ground paint patches when they changed (docs/game/map-patches.md): the standbys are composed again when next wanted, the drawn
    /// window's pixels a change reaches are cut again on a worker and uploaded, and the changed world rectangles go to <see cref="TakePainted"/>
    /// once they are drawn. Whether a repaint started.
    /// </summary>
    bool FollowPaint(UploadQueue uploads)
    {
        var maps = TerrainEditLayer.Shared.Maps;
        bool originShifted = (maps.OriginZoneX, maps.OriginZoneZ) != _paintOriginSeen;
        if (originShifted) _paintOriginSeen = (maps.OriginZoneX, maps.OriginZoneZ);

        var paint = maps.Paint;
        if (ReferenceEquals(paint, _paintSeen) || _mapWindows is not { } windows) return false;

        var changed = paint.ChangedSince(_paintSeen);
        _paintSeen = paint;
        foreach (var standby in _mapStandbys) standby.Valid = false;

        var world = changed.Select(PaintWorldRect).ToList();
        if (windows.WindowRects(_validPx, _validPz, changed).Count == 0)
        {
            _painted.AddRange(world);
            return false;
        }

        int px = _validPx, pz = _validPz;
        _mapTarget = null;
        if (originShifted)
        {
            var result = windows.Repaint(px, pz, changed, paint) with { Painted = world };
            BeginMapUpload(result, uploads, null);
            return true;
        }
        _mapJob = BackgroundWork.Run(() => windows.Repaint(px, pz, changed, paint) with { Painted = world });
        return true;
    }

    /// <summary>
    /// A ground paint grid rectangle (ends excluded) in world units (x0, z0, x1, z1).
    /// </summary>
    static Vector4 PaintWorldRect((int Column0, int Row0, int Column1, int Row1) r)
    {
        float unit = MapPatch.SampleSize(MapKind.Paint), half = WorldLayout.HalfWorldSize;
        return new Vector4(r.Column0 * unit - half, r.Row0 * unit - half, r.Column1 * unit - half, r.Row1 * unit - half);
    }

    /// <summary>
    /// Moves the world rectangles whose drawn ground paint changed since the last call into <paramref name="into"/>; whether there were any.
    /// </summary>
    internal bool TakePainted(List<Vector4> into)
    {
        if (_painted.Count == 0) return false;

        into.AddRange(_painted);
        _painted.Clear();
        return true;
    }

    /// <summary>
    /// Drops surplus maps while preserving the destination of any in-progress compose or upload.
    /// </summary>
    void TrimMapStandbys()
    {
        int limit = MaxMapStandbys;
        for (int i = _mapStandbys.Count - 1; i >= 0 && _mapStandbys.Count > limit; i--)
        {
            var standby = _mapStandbys[i];
            if ((_mapJob is not null || _mapUploading) && standby == _mapTarget) continue;

            standby.Overlay.Dispose();
            standby.Colour.Dispose();
            _mapStandbys.RemoveAt(i);
        }
    }

    /// <summary>
    /// Starts composing a standby pair for the first kept point that is neither well inside the drawn window (a quarter of its width from its middle)
    /// nor near a standby's origin, in place of a standby no kept point is near (or a new one, up to <see cref="MaxMapStandbys"/>).
    /// </summary>
    void PrepareMapStandby(IReadOnlyList<Vector3>? kept)
    {
        if (kept is null || kept.Count == 0 || _mapWindows is not { } windows || Guard is { Pressure: true }) return;
        int recentre = windows.RecentreOverlayPixels, cover = windows.OverlayPixels / 4;
        static bool Near(int ax, int az, int bx, int bz, int reach) => Math.Abs((long)ax - bx) <= reach && Math.Abs((long)az - bz) <= reach;
        for (int i = 0; i < kept.Count; i++)
        {
            var point = kept[i];
            var (kx, kz) = windows.DesiredOrigin(point.X, point.Z);
            if (Near(kx, kz, _validPx, _validPz, cover) || _mapStandbys.Any(s => s.Valid && Near(kx, kz, s.Px, s.Pz, recentre))) continue;
            var slot = _mapStandbys.Find(s => !kept.Any(k =>
            {
                var (x, z) = windows.DesiredOrigin(k.X, k.Z);
                return s.Valid && Near(x, z, s.Px, s.Pz, recentre);
            }));
            if (slot is null)
            {
                if (_mapStandbys.Count >= MaxMapStandbys) return;
                slot = new MapStandby
                {
                    Overlay = EmptyMap(InternalFormat.Rgba8, windows.OverlayPixels, MapLevels, "terrain overlay map standby"),
                    Colour = EmptyMap(windows.CompressedColour ? FormatOf(diffuse: true) : InternalFormat.Rgba8, windows.ColourPixels, MapLevels,
                        "terrain colour map standby"),
                };
                _mapStandbys.Add(slot);
            }
            (int, int)? old = slot.Valid ? (slot.Px, slot.Pz) : null;
            slot.Valid = false;   // written from now on
            _mapTarget = slot;
            var paint = _paintSeen;
            _mapJob = BackgroundWork.Run(() => windows.Compose(kx, kz, old, paint));
            return;
        }
    }

    /// <summary>
    /// Queues the upload of a compose's pieces, in slabs of about 2 MB, into the drawn pair or <paramref name="target"/>; the last step moves the
    /// drawn region (or marks the standby whole).
    /// </summary>
    void BeginMapUpload(MapWindows.Update update, UploadQueue uploads, MapStandby? target)
    {
        var (overlayTarget, colourTarget) = target is null ? (_overlayTexture, _colourTexture) : (target.Overlay, target.Colour);
        _mapUploading = true;
        // Every piece comes with its mip levels from the worker and goes up in slabs of about 2 MB: whole rows of pixels, of 4 × 4 blocks for BC3
        // colour.
        foreach (var piece in update.Pieces)
            for (int level = 0; level < piece.Levels.Length; level++)
            {
                var (p, lv) = (piece, level);
                int w = Math.Max(p.Width >> lv, 1), h = Math.Max(p.Height >> lv, 1), x = p.X >> lv, z = p.Z >> lv;
                bool blocks = p.Colour && _mapWindows!.CompressedColour;
                int unit = blocks ? 4 : 1, rowBytes = blocks ? w / 4 * 16 : w * 4, rowCount = h / unit;
                int rows = Math.Max(1, (2 << 20) / rowBytes);
                for (int row = 0; row < rowCount; row += rows)
                {
                    int r0 = row, n = Math.Min(rows, rowCount - row);
                    uploads.Add(() =>
                    {
                        using var batch = Gpu.Uploads.Begin();
                        batch.Write((p.Colour ? colourTarget : overlayTarget)!.Texture, lv, 0, Rect(x, z + r0 * unit, w, n * unit),
                            p.Levels[lv].AsSpan(r0 * rowBytes, n * rowBytes));
                    }, "map slab");
                }
            }
        uploads.Add(() =>
        {
            if (update.Painted is { } painted) _painted.AddRange(painted);
            if (target is not null) (target.Px, target.Pz, target.Valid) = (update.Px0, update.Pz0, true);
            else
            {
                Region = _mapWindows!.RegionOf(update.Px0, update.Pz0);
                (_validPx, _validPz) = (update.Px0, update.Pz0);
                MapState = 2;
            }
            _mapUploading = false;
            update.Release();
        }, "map swap");
    }

    /// <summary>
    /// A window texture: <paramref name="levels"/> levels (the GL one had more allocated but sampled only these), trilinear, repeating.
    /// </summary>
    TerrainTexture EmptyMap(InternalFormat format, int size, int levels, string name) =>
        Make(format, size, size, levels, 1, TextureMinFilter.LinearMipmapLinear, TextureMagFilter.Linear, TextureWrapMode.Repeat, name);

    #endregion

    #region Whole-world maps

    /// <summary>
    /// The whole-world ground colour texture is made.
    /// </summary>
    public bool HasGround { get; private set; }

    /// <summary>
    /// The whole-world colour map texture is made.
    /// </summary>
    public bool HasWorldColour { get; private set; }

    /// <summary>
    /// The ground colour and world colour textures from what <see cref="PrepareWorld"/> made.
    /// </summary>
    void BuildWorld(Source s)
    {
        if (s.Ground is { } ground && s.Blend is { } blend)
        {
            _groundTexture = Rgba8(blend.Width, blend.Height, ground, mipmaps: true, "terrain ground colour");
            if (s.GiGround is { } giGround)
                _giGroundTexture = Rgba8(blend.Width, blend.Height, giGround, mipmaps: true, "terrain gi ground colour");
            HasGround = true;
        }
        if (s.WorldColour is { } colour)
        {
            _worldColourTexture = Rgba8(s.WorldColourSize, s.WorldColourSize, colour, mipmaps: true, "terrain world colour");
            HasWorldColour = true;
        }
    }

    /// <summary>
    /// Whole-world maps for the far terrain (CPU, any thread): the biomes' ground colour × brightness fix blended by the blend map (what the
    /// textured layers fade to, and finer than the game's 128² <c>distant.png</c>), and the colour map box-filtered from the colour tiles to
    /// <paramref name="colourSize"/>² (0: none).
    /// </summary>
    static void PrepareWorld(GameInstall install, Source s, int colourSize)
    {
        if (s.Blend is not { } blend) return;
        s.Ground = BakeGround(s, blend);
        if (colourSize <= 0) return;

        // 8 x 8 colour tiles, each box-filtered down to colourSize / 8.
        var tiles = Enumerable.Range(0, TerrainMaps.OverlayTiles * TerrainMaps.OverlayTiles)
            .Select(t => TerrainMaps.OverlayTile(install, "colour", t % TerrainMaps.OverlayTiles, t / TerrainMaps.OverlayTiles)).ToArray();
        string? cache = LoadCaches.Disabled ? null : WorldColourCache(tiles, colourSize);
        if (cache is not null && ReadWorldColour(cache, colourSize * colourSize * 4) is { } cached)
        {
            (s.WorldColour, s.WorldColourSize) = (cached, colourSize);
            s.GiGround = TintGround(s.Ground, blend.Width, blend.Height, cached, colourSize);
            return;
        }

        var colour = ShrinkColourTiles(tiles, colourSize);
        (s.WorldColour, s.WorldColourSize) = (colour, colourSize);
        s.GiGround = TintGround(s.Ground, blend.Width, blend.Height, colour, colourSize);
        if (cache is not null) WriteWorldColour(cache, colour);
    }

    /// <summary>
    /// Tints the whole-world ground map by <paramref name="worldColour"/> × 1.2 (matching <c>TerrainShaders</c>'s far terrain albedo) so GI terrain
    /// bounces carry the real sand, clay and foliage tints rather than the untinted biome base.
    /// </summary>
    static byte[] TintGround(byte[] ground, int width, int height, byte[] worldColour, int colourSize)
    {
        var tinted = new byte[ground.Length];
        for (int y = 0; y < height; y++)
        {
            int cy = Math.Clamp((int)((y + 0.5f) * colourSize / height), 0, colourSize - 1);
            for (int x = 0; x < width; x++)
            {
                int cx = Math.Clamp((int)((x + 0.5f) * colourSize / width), 0, colourSize - 1);
                int gi = (y * width + x) * 4, ci = (cy * colourSize + cx) * 4;
                for (int k = 0; k < 3; k++)
                    tinted[gi + k] = (byte)Math.Clamp((int)(ground[gi + k] * (worldColour[ci + k] * (1.2f / 255f)) + 0.5f), 0, 255);
                tinted[gi + 3] = 255;
            }
        }
        return tinted;
    }

    /// <summary>
    /// The ground colour (RGBA8 at the blend map's size): the biomes' ground colour × brightness fix blended by <paramref name="blend"/>.
    /// </summary>
    static byte[] BakeGround(Source s, RgbaImage blend)
    {
        var all = s.All;
        var field = BiomeField.Bake(s.Info, blend.Width, blend.Height, blend.Pixels,
            c => all.TryGetValue(c, out var b) ? new Vector4(b.GroundColour * b.BrightnessFix, 1) : null, new Vector4(0.6f, 0.55f, 0.45f, 1));
        return PackGround(field);
    }

    /// <summary>
    /// Packs baked ground colours (0..1 RGB) into RGBA8 bytes with alpha 255.
    /// </summary>
    static byte[] PackGround(Vector4[] field)
    {
        var rgba = new byte[field.Length * 4];
        for (int i = 0; i < field.Length; i++)
        {
            var v = Vector4.Clamp(field[i], Vector4.Zero, Vector4.One) * 255;
            (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = ((byte)v.X, (byte)v.Y, (byte)v.Z, 255);
        }
        return rgba;
    }

    /// <summary>
    /// The colour tiles (<paramref name="tiles"/>, 8 × 8, a missing one left black) box-filtered into one RGBA8 map of
    /// <paramref name="colourSize"/>².
    /// </summary>
    static byte[] ShrinkColourTiles(string[] tiles, int colourSize)
    {
        int part = colourSize / TerrainMaps.OverlayTiles;
        var colour = new byte[colourSize * colourSize * 4];
        Parallel.For(0, tiles.Length, t =>
        {
            int tx = t % TerrainMaps.OverlayTiles, tz = t / TerrainMaps.OverlayTiles;
            var path = tiles[t];
            if (!File.Exists(path)) return;
            var img = TextureLoader.LoadImage(File.ReadAllBytes(path));
            int f = Math.Max(1, img.Width / part);
            for (int y = 0; y < part; y++)
                for (int x = 0; x < part; x++)
                {
                    int r = 0, g = 0, b = 0, n = 0;
                    for (int sy = y * f; sy < Math.Min((y + 1) * f, img.Height); sy++)
                        for (int sx = x * f; sx < Math.Min((x + 1) * f, img.Width); sx++)
                        {
                            int o = (sy * img.Width + sx) * 4;
                            r += img.Pixels[o];
                            g += img.Pixels[o + 1];
                            b += img.Pixels[o + 2];
                            n++;
                        }
                    if (n == 0) continue;
                    int d = ((tz * part + y) * colourSize + tx * part + x) * 4;
                    (colour[d], colour[d + 1], colour[d + 2], colour[d + 3]) = ((byte)(r / n), (byte)(g / n), (byte)(b / n), 255);
                }
        });
        return colour;
    }

    /// <summary>
    /// The world colour map's disk cache, <see cref="LoadCaches.Root"/>'s <c>terrain</c> (neither read nor written with <c>--no-load-cache</c>): decoding the
    /// 64 colour tiles (2048² PNGs) to shrink them took over a second of every start. Named by a hash of the tiles' paths, sizes and times and the
    /// map's size, so a mod's tile counts.
    /// </summary>
    static string WorldColourCache(string[] tiles, int size)
    {
        var key = new System.Text.StringBuilder(FormattableString.Invariant($"world colour v1 {size}"));
        foreach (var path in tiles)
        {
            var file = new FileInfo(path);
            key.Append('|').Append(path).Append(file.Exists ? FormattableString.Invariant($" {file.Length} {file.LastWriteTimeUtc.Ticks}") : " none");
        }
        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key.ToString()));
        var hash = Convert.ToHexString(digest)[..24].ToLowerInvariant();
        return LoadCaches.Folder("terrain", $"worldcolour_{hash}.bin");
    }

    /// <summary>
    /// The cached world colour map at <paramref name="path"/>, or null when it is missing, unreadable or not <paramref name="length"/> bytes.
    /// </summary>
    static byte[]? ReadWorldColour(string path, int length)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length != length) return null;

            TerrainCacheUpkeep.Touch(path);
            return bytes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes the world colour map cache through a temporary file and a move (an I/O failure leaves no file).
    /// </summary>
    static void WriteWorldColour(string path, byte[] colour)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".tmp";
            File.WriteAllBytes(temporary, colour);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    #endregion

    #region Texture set

    /// <summary>
    /// The terrain material's textures (null where one does not exist yet), for the native draws that read them by bindless index; <c>FarLod</c> is
    /// the far-array level threshold (<c>-LodBias</c>, tier-independent because every near tier shares <see cref="FarSize"/>).
    /// </summary>
    internal readonly record struct TextureSet(TerrainTexture? Diffuse, TerrainTexture? Normal, TerrainTexture? DiffuseMid, TerrainTexture? NormalMid,
        TerrainTexture? DiffuseHigh, TerrainTexture? NormalHigh, TerrainTexture? Params, TerrainTexture? Cells, TerrainTexture? BlendMap,
        TerrainTexture? Overlay, TerrainTexture? Colour, TerrainTexture? Ground, TerrainTexture? WorldColour, TerrainTexture? Height,
        TerrainTexture? Relief, TerrainTexture? Field, TerrainTexture? DiffuseFar, TerrainTexture? NormalFar, float FarLod);

    /// <summary>
    /// The whole-world ground colour tinted by the world colour map for GI bounces (falls back to <see cref="_groundTexture"/>).
    /// </summary>
    internal TerrainTexture? GiGround => _giGroundTexture ?? _groundTexture;

    /// <summary>
    /// The current textures, with the tier-independent far-array level threshold.
    /// </summary>
    internal TextureSet Textures => new(_tiers[0].Diffuse, _tiers[0].Normal,
        _tiers.Length > 1 ? _tiers[1].Diffuse : null, _tiers.Length > 1 ? _tiers[1].Normal : null,
        _tiers.Length > 2 ? _tiers[2].Diffuse : null, _tiers.Length > 2 ? _tiers[2].Normal : null,
        _paramTexture, _cellTexture, _blendTexture, _overlayTexture, _colourTexture, _groundTexture, _worldColourTexture, _heightArray,
        _reliefTexture, _fieldTexture, _diffuseFar, _normalFar, -Gpu.LodBias);

    #endregion

    #region Texture field

    /// <summary>
    /// The field's tiles, one texel each: biome row, layer, resident (null until <see cref="SetField"/>).
    /// </summary>
    TerrainTexture? _fieldTexture;

    /// <summary>
    /// The field's tiles, in layout order.
    /// </summary>
    FieldEntry[] _tiles = [];

    /// <summary>
    /// The biome rows the field uses, kept resident wherever the eye is.
    /// </summary>
    int[] _pinned = [];

    /// <summary>
    /// The field texture needs uploading.
    /// </summary>
    bool _fieldDirty;

    /// <summary>
    /// The texture field's lower left corner (world X, Z), tile side, tiles a row and tile count (0: no field).
    /// </summary>
    public Vector2 FieldOrigin { get; private set; }

    /// <summary>
    /// See <see cref="FieldOrigin"/>.
    /// </summary>
    public float FieldTile { get; private set; }

    /// <summary>
    /// See <see cref="FieldOrigin"/>.
    /// </summary>
    public int FieldColumns { get; private set; }

    /// <summary>
    /// See <see cref="FieldOrigin"/>.
    /// </summary>
    public int FieldCount => _tiles.Length;

    /// <summary>
    /// One tile of the texture field: the biome row it is drawn with, the layer it shows, and what to call it.
    /// </summary>
    internal readonly record struct FieldEntry(int Row, TerrainLayer Layer, string Label);

    /// <summary>
    /// Lays the texture field out round <paramref name="centre"/>: one square tile of side <paramref name="tile"/> for each distinct ground texture
    /// pair (the base, slope, grass, dirt and road layers of every biome; with <see cref="GroundRelief.FieldCliffs"/> the cliff layers instead, whose
    /// vertical projections need a steep face), ordered by layer then name, from the first biome that uses it; those biomes are kept resident
    /// wherever the eye is.
    /// </summary>
    public void SetField(Vector2 centre, float tile)
    {
        var seen = new HashSet<(string?, string?)>();
        var entries = new List<FieldEntry>();
        foreach (var layer in GroundRelief.FieldCliffs ? [TerrainLayer.Cliff] : new[] { TerrainLayer.Base, TerrainLayer.Slope, TerrainLayer.Grass,
            TerrainLayer.Dirt, TerrainLayer.Road })
            for (int b = 0; b < _biomes.Count; b++)
            {
                var pair = _state[b].Pairs[(int)layer];
                if (pair.Normal is null || !seen.Add((pair.Diffuse?.ToLowerInvariant(), pair.Normal.ToLowerInvariant()))) continue;
                entries.Add(new FieldEntry(b, layer,
                    $"{Path.GetFileNameWithoutExtension(pair.Normal.Replace('\\', '/'))} ({_biomes[b].Name}: {layer})"));
            }
        _tiles = [.. entries.OrderBy(e => e.Layer).ThenBy(e => e.Label, StringComparer.OrdinalIgnoreCase)];
        FieldColumns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(_tiles.Length)));
        int rows = (_tiles.Length + FieldColumns - 1) / FieldColumns;
        FieldTile = tile;
        FieldOrigin = centre - new Vector2(FieldColumns, rows) * tile / 2;
        _pinned = [.. _tiles.Select(e => e.Row).Distinct()];
        _fieldTexture ??= Make(InternalFormat.Rgba8Ui, Math.Max(_tiles.Length, 1), 1, 1, 1, TextureMinFilter.Nearest, TextureMagFilter.Nearest,
            TextureWrapMode.ClampToEdge, "terrain texture field");
        _fieldDirty = true;
        int needed = _pinned.SelectMany(b => _state[b].Pairs).Distinct().Count();
        Console.WriteLine($"field     {_tiles.Length} ground textures from {_pinned.Length} biomes ({needed} texture pairs kept resident, " +
            $"{Capacity} near slots), {FieldColumns} a row, tiles {tile:0} units, from {FieldOrigin.X:0}, {FieldOrigin.Y:0}");
    }

    /// <summary>
    /// The texture field's tile at world (<paramref name="x"/>, <paramref name="z"/>): its label, or null outside the field.
    /// </summary>
    public string? FieldLabel(float x, float z)
    {
        if (_tiles.Length == 0) return null;
        int cx = (int)MathF.Floor((x - FieldOrigin.X) / FieldTile), cz = (int)MathF.Floor((z - FieldOrigin.Y) / FieldTile);
        int i = cz * FieldColumns + cx;
        if (cx < 0 || cz < 0 || cx >= FieldColumns || i >= _tiles.Length) return null;
        var e = _tiles[i];
        var pair = _state[e.Row].Pairs[(int)e.Layer];
        float tile = 5000 / Math.Max((_biomes[e.Row].Tiling[(int)e.Layer].X + _biomes[e.Row].Tiling[(int)e.Layer].Y) / 2, 1e-3f);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{i + 1}/{_tiles.Length}  {e.Label}  tile {tile / 10:0.#} m, depth {GroundRelief.LayerDepthCm(pair.Steep, tile)
                * GroundRelief.BiomeFactor(_biomes[e.Row].StringId) * (e.Layer == TerrainLayer.Cliff ? GroundRelief.CliffScale : 1):0.#} cm");
    }

    /// <summary>
    /// The field's tiles, one texel each: R biome row, G layer, B 1 once the biome is resident (until then the tile shows the world).
    /// </summary>
    void UploadField()
    {
        _fieldDirty = false;
        if (_fieldTexture is null || _tiles.Length == 0) return;
        var texels = new byte[_tiles.Length * 4];
        for (int i = 0; i < _tiles.Length; i++)
        {
            (texels[i * 4], texels[i * 4 + 1], texels[i * 4 + 2]) = ((byte)_tiles[i].Row, (byte)_tiles[i].Layer,
                (byte)(_state[_tiles[i].Row].Resident ? 1 : 0));
        }
        using var batch = Gpu.Uploads.Begin();
        batch.Write(_fieldTexture.Texture, 0, 0, Rect(0, 0, _tiles.Length, 1), texels);
    }

    #endregion
}

/// <summary>
/// A native texture of the terrain's (phase 8, docs/renderer-native.md 8) sampled as it was as a GL texture through VkGl: the GL sampler
/// state it was given (<see cref="SamplerDesc.FromGl"/>, the upscaler's LOD bias on mipmapped filters, as VkGl's <c>SamplerFor</c>) and the
/// view of all its levels (it is made with exactly the levels VkGl's view covered). <see cref="Bindless"/> keeps the former GL layer's rule:
/// the same index while the sampler is unchanged, a new one (the old freed after the frames in flight) when the LOD bias moved. Render thread only.
/// </summary>
internal sealed class TerrainTexture : IDisposable
{
    /// <summary>
    /// The context the texture, its samplers and its bindless entry belong to.
    /// </summary>
    readonly IGpuContext _ctx;

    /// <summary>
    /// The GL minification filter it was given.
    /// </summary>
    readonly TextureMinFilter _min;

    /// <summary>
    /// The GL magnification filter.
    /// </summary>
    readonly TextureMagFilter _mag;

    /// <summary>
    /// The GL wrap of S and T.
    /// </summary>
    readonly TextureWrapMode _wrap;

    /// <summary>
    /// The anisotropy (1: none).
    /// </summary>
    readonly float _anisotropy;

    /// <summary>
    /// An integer format (sampled without filtering).
    /// </summary>
    readonly bool _integer;

    /// <summary>
    /// The LOD bias <see cref="_cached"/> was made with (NaN: none yet).
    /// </summary>
    float _cachedBias = float.NaN;

    /// <summary>
    /// The sampler cache generation <see cref="_cached"/> was made in.
    /// </summary>
    int _cachedGeneration;

    /// <summary>
    /// The sampler and view at <see cref="_cachedBias"/>.
    /// </summary>
    SampledTexture _cached;

    /// <summary>
    /// The bindless entry.
    /// </summary>
    BindlessHandle _handle;

    /// <summary>
    /// What the entry holds.
    /// </summary>
    SampledTexture _registered;

    /// <summary>
    /// <see cref="_handle"/> is registered.
    /// </summary>
    bool _hasEntry;

    /// <summary>
    /// A texture with the GL sampler state it stands for; <paramref name="anisotropy"/> 1 is none.
    /// </summary>
    public TerrainTexture(IGpuContext ctx, GpuTexture texture, TextureMinFilter min, TextureMagFilter mag, TextureWrapMode wrap, float anisotropy = 1)
    {
        this._ctx = ctx;
        Texture = texture;
        (this._min, this._mag, this._wrap, this._anisotropy) = (min, mag, wrap, anisotropy);
        _integer = GlConventions.IsIntegerFormat(texture.Desc.Format);
    }

    /// <summary>
    /// The native texture.
    /// </summary>
    public GpuTexture Texture { get; }

    /// <summary>
    /// The sampler and view a draw samples it with now (what VkGl's <c>Sampled</c> gave for the GL texture).
    /// </summary>
    public SampledTexture Sampled()
    {
        float bias = _ctx.LodBias;
        if (!(bias == _cachedBias) || _cachedGeneration != _ctx.Samplers.Generation)
        {
            var sampler = _ctx.Samplers.Get(SamplerDesc.FromGl(_min, _mag, _wrap, _wrap, TextureWrapMode.Repeat, false, DepthFunction.Lequal, false,
                _anisotropy, _integer, bias));
            (_cached, _cachedBias, _cachedGeneration) = (new SampledTexture(sampler, Texture.View()), bias, _ctx.Samplers.Generation);
        }
        return _cached;
    }

    /// <summary>
    /// Its bindless entry for <see cref="Sampled"/> now (usable in the current frame). In Prepare, on the render thread.
    /// </summary>
    public BindlessHandle Bindless()
    {
        var s = Sampled();
        if (_hasEntry && _registered == s) return _handle;
        if (_hasEntry) _ctx.Bindless.Free(_handle);
        var kind = BindlessTable.KindFor(Texture.Desc.Format, Texture.Desc.Kind);
        (_handle, _registered, _hasEntry) = (new BindlessHandle(kind, _ctx.Bindless.Register(kind, s)), s, true);
        return _handle;
    }

    /// <summary>
    /// Frees the bindless entry and the texture.
    /// </summary>
    public void Dispose()
    {
        if (_hasEntry) _ctx.Bindless.Free(_handle);
        _hasEntry = false;
        Texture.Dispose();
    }
}

/// <summary>
/// The overlay (36 units per pixel) and colour (18) maps of <c>overlaymaps/</c>, 8 × 8 tiles each, cut into windows
/// of the same world square on a worker thread, with a small cache of decoded tiles so a moving window re-reads little.
/// The colour window is BC3 cut from <see cref="TerrainColourCache"/>'s encoded tiles; RGBA8 from the PNGs when a tile's side does not allow blocks.
/// </summary>
sealed class MapWindows
{
    /// <summary>
    /// Window edge in overlay pixels (36 units each).
    /// </summary>
    const int WindowPixels = 2048;

    /// <summary>
    /// The decoded overlay tiles.
    /// </summary>
    readonly TileCache _overlay;

    /// <summary>
    /// The decoded colour tiles (null: the colour window is BC3 from <see cref="_colourBlocks"/>).
    /// </summary>
    readonly TileCache? _colour;

    /// <summary>
    /// The colour tiles' BC3 blocks (null: the colour window is RGBA8).
    /// </summary>
    readonly BlockTiles? _colourBlocks;

    /// <summary>
    /// The overlay tiles' side and the colour tiles' (pixels), and colour pixels per overlay pixel.
    /// </summary>
    readonly int _overlayTile, _colourTile, _ratio;

    /// <summary>
    /// The alignment of the window's origin in overlay pixels: the mip level 6 texel (64), and for BC3 colour whole blocks at every colour level.
    /// </summary>
    readonly int _align;

    /// <summary>
    /// World units per overlay pixel.
    /// </summary>
    readonly double _overlayUnit;

    /// <summary>
    /// Windows over the given tiles; the colour tiles must be a whole multiple of the overlay tiles, and BC3 needs a window aligned to whole blocks.
    /// </summary>
    MapWindows(TileCache overlay, TileCache? colour, BlockTiles? colourBlocks, int overlayTile, int colourTile)
    {
        this._overlay = overlay;
        this._colour = colour;
        this._colourBlocks = colourBlocks;
        this._overlayTile = overlayTile;
        this._colourTile = colourTile;
        _overlayUnit = (double)WorldLayout.WorldSize / (overlayTile * TerrainMaps.OverlayTiles);
        _ratio = Math.Max((int)Math.Round((double)colourTile / overlayTile), 1);
        if (_ratio * overlayTile != colourTile)
            throw new InvalidDataException($"colour tiles ({colourTile}) are not a whole multiple of overlay tiles ({overlayTile})");
        _align = 64;
        if (colourBlocks is null) return;
        while (_align * _ratio % TerrainColourCache.Granule != 0) _align += 64;
        if (OverlayPixels % _align != 0 || overlayTile * TerrainMaps.OverlayTiles % _align != 0)
        {
            throw new InvalidDataException($"the window ({OverlayPixels}) or the overlay map ({overlayTile * TerrainMaps.OverlayTiles}) " +
                $"is not a multiple of {_align}");
        }
    }

    /// <summary>
    /// Opens the overlay and colour tiles (the colour as BC3 when its tiles allow it, else RGBA8, noted in <paramref name="messages"/>).
    /// </summary>
    public static MapWindows Open(GameInstall install, List<string> messages)
    {
        TileCache Cache(string kind, int max, out int size)
        {
            var first = TerrainMaps.OverlayTile(install, kind, 0, 0);
            if (!File.Exists(first)) throw new FileNotFoundException($"missing {first}");
            var cache = new TileCache(install, kind, max);
            size = cache.Get(0, 0)?.Width ?? throw new InvalidDataException($"cannot read {first}");
            return cache;
        }
        // The game's overlay tiles are 1024² (4 MB decoded) and the 2048-pixel window spans 3 x 3 of them: those nine stay between composes
        // (Compose), the rest are dropped, instead of pinning every decoded map for the session.
        var o = Cache("new_overlay", 9, out int ot);
        var firstColour = TerrainMaps.OverlayTile(install, "colour", 0, 0);
        try
        {
            int size = TerrainColourCache.Locate(firstColour)?.Size
                ?? TerrainColourCache.Get(firstColour)?.Size
                ?? throw new FileNotFoundException($"missing {firstColour}");
            return new MapWindows(o, null, new BlockTiles(install), ot, size);
        }
        catch (InvalidDataException e)
        {
            messages.Add($"colour map kept uncompressed: {e.Message}");
        }
        var c = Cache("colour", 2, out int ct);
        return new MapWindows(o, c, null, ot, ct);
    }

    /// <summary>
    /// Whether the colour window is BC3 (its pieces hold blocks).
    /// </summary>
    public bool CompressedColour => _colourBlocks is not null;

    /// <summary>
    /// The window's side in overlay pixels (at most the whole map's).
    /// </summary>
    public int OverlayPixels => Math.Min(WindowPixels, _overlayTile * TerrainMaps.OverlayTiles);

    /// <summary>
    /// The window's side in colour pixels.
    /// </summary>
    public int ColourPixels => OverlayPixels * _ratio;

    /// <summary>
    /// When the window's origin (overlay pixels) differs by more than this from the desired one, it moves (4608 units).
    /// </summary>
    public int RecentreOverlayPixels => Math.Max((int)(4608 / _overlayUnit), _align);

    /// <summary>
    /// Origin (overlay pixels) of a window centred on a point, aligned and kept inside the maps.
    /// </summary>
    public (int X, int Z) DesiredOrigin(double x, double z)
    {
        int full = _overlayTile * TerrainMaps.OverlayTiles, size = OverlayPixels;
        int Axis(double v) => Math.Clamp((int)Math.Round(((v + WorldLayout.HalfWorldSize) / _overlayUnit - size / 2.0) / _align) * _align, 0,
            full - size);
        return (Axis(x), Axis(z));
    }

    /// <summary>
    /// x0, z0, 1/width, 1/depth in world units of the window at an origin.
    /// </summary>
    public Vector4 RegionOf(int px, int pz) =>
        new((float)(px * _overlayUnit - WorldLayout.HalfWorldSize), (float)(pz * _overlayUnit - WorldLayout.HalfWorldSize),
            (float)(1 / (OverlayPixels * _overlayUnit)), (float)(1 / (OverlayPixels * _overlayUnit)));

    /// <summary>
    /// A rectangle of one texture: its first texel (already wrapped) and the mip levels of its pixels.
    /// </summary>
    public sealed record Piece(bool Colour, int X, int Z, int Width, int Height, byte[][] Levels);

    /// <summary>
    /// What to write to the textures to show the window at (<see cref="Px0"/>, <see cref="Pz0"/>).
    /// </summary>
    public sealed record Update(int Px0, int Pz0, List<Piece> Pieces)
    {
        /// <summary>
        /// Returns the levels (rented from <see cref="BoundedBytePool.Streaming"/>, sized at least as needed) once they are uploaded.
        /// </summary>
        public void Release() { foreach (var p in Pieces) foreach (var l in p.Levels) BoundedBytePool.Streaming.Return(l); }

        /// <summary>
        /// The world rectangles (x0, z0, x1, z1) of a repaint (<see cref="Repaint"/>), handed to the material cache once uploaded; null otherwise.
        /// </summary>
        public IReadOnlyList<Vector4>? Painted { get; init; }
    }

    /// <summary>
    /// The pixels of the window at (<paramref name="px0"/>, <paramref name="pz0"/>) that the window at
    /// <paramref name="old"/> (if any) does not hold, cut from the tiles with their mips (worker thread).
    /// </summary>
    public Update Compose(int px0, int pz0, (int X, int Z)? old, MapPatches paint)
    {
        int size = OverlayPixels;
        var rects = new List<(int X, int Z, int W, int H)>();
        if (old is not { } o || Math.Abs(px0 - o.X) >= size || Math.Abs(pz0 - o.Z) >= size) rects.Add((px0, pz0, size, size));
        else
        {
            int dx = px0 - o.X, dz = pz0 - o.Z;
            if (dx > 0) rects.Add((o.X + size, pz0, dx, size));
            else if (dx < 0) rects.Add((px0, pz0, -dx, size));
            int cx0 = Math.Max(px0, o.X), cx1 = Math.Min(px0, o.X) + size;   // columns both windows share
            if (dz > 0) rects.Add((cx0, o.Z + size, cx1 - cx0, dz));
            else if (dz < 0) rects.Add((cx0, pz0, cx1 - cx0, -dz));
        }
        var pieces = new List<Piece>();
        int cs = size * _ratio;
        foreach (var (rx, rz, rw, rh) in rects)
            foreach (var (sx, sw) in Wrap(rx, rw, size))
                foreach (var (sz, sh) in Wrap(rz, rh, size))
                {
                    var data = Cut(_overlay, _overlayTile, sx, sz, sw, sh);
                    PaintOver(data, sx, sz, sw, sh, paint);
                    pieces.Add(new Piece(false, sx % size, sz % size, sw, sh, TerrainTextures.Mips(data, sw, sh, 7, pooled: true)));
                    var clevels = _colourBlocks is not null
                        ? CutBlocks(_colourBlocks, _colourTile, sx * _ratio, sz * _ratio, sw * _ratio, sh * _ratio)
                        : TerrainTextures.Mips(Cut(_colour!, _colourTile, sx * _ratio, sz * _ratio, sw * _ratio, sh * _ratio), sw * _ratio,
                            sh * _ratio, 7, pooled: true);
                    pieces.Add(new Piece(true, sx * _ratio % cs, sz * _ratio % cs, sw * _ratio, sh * _ratio, clevels));
                }
        var update = new Update(px0, pz0, pieces);
        // The pieces own pooled copies of what they need. The overlay tiles stay (the window's 3 x 3, Open): the window moves every 4,608 units, a
        // tile spans ~37,000, so the next compose cuts the same ones, and decoding their PNGs again was 6-29 MB of fresh arrays a move. The
        // uncompressed colour tiles are larger and go.
        _colour?.Clear();
        _colourBlocks?.Clear();
        return update;
    }

    /// <summary>
    /// The overlay pieces of the window at (<paramref name="px0"/>, <paramref name="pz0"/>) over the ground paint <paramref name="changed"/> (paint
    /// grid rectangles, ends excluded) cut again with <paramref name="paint"/> (worker thread); the colour window is left as it is. Empty when none
    /// lies in the window.
    /// </summary>
    public Update Repaint(int px0, int pz0, IReadOnlyList<(int Column0, int Row0, int Column1, int Row1)> changed, MapPatches paint)
    {
        int size = OverlayPixels;
        var pieces = new List<Piece>();
        foreach (var (rx, rz, rw, rh) in WindowRects(px0, pz0, changed))
            foreach (var (sx, sw) in Wrap(rx, rw, size))
                foreach (var (sz, sh) in Wrap(rz, rh, size))
                {
                    var data = Cut(_overlay, _overlayTile, sx, sz, sw, sh);
                    PaintOver(data, sx, sz, sw, sh, paint);
                    pieces.Add(new Piece(false, sx % size, sz % size, sw, sh, TerrainTextures.Mips(data, sw, sh, 7, pooled: true)));
                }

        return new Update(px0, pz0, pieces);
    }

    /// <summary>
    /// The overlay pixel rectangles (x, z, width, height) of the window at (<paramref name="px0"/>, <paramref name="pz0"/>) that paint grid
    /// <paramref name="changed"/> reaches, widened to the window's alignment so every mip level stays whole.
    /// </summary>
    public List<(int X, int Z, int W, int H)> WindowRects(int px0, int pz0, IReadOnlyList<(int Column0, int Row0, int Column1, int Row1)> changed)
    {
        int size = OverlayPixels, grid = OverlayGrid;
        var rects = new List<(int, int, int, int)>();
        foreach (var (column0, row0, column1, row1) in changed)
        {
            int x0 = Math.Max(px0, AlignDown(Scale(column0, grid, floor: true))), z0 = Math.Max(pz0, AlignDown(Scale(row0, grid, floor: true)));
            int x1 = Math.Min(px0 + size, AlignUp(Scale(column1, grid, floor: false)));
            int z1 = Math.Min(pz0 + size, AlignUp(Scale(row1, grid, floor: false)));
            if (x1 > x0 && z1 > z0) rects.Add((x0, z0, x1 - x0, z1 - z0));
        }

        return rects;
    }

    /// <summary>
    /// Overlay pixels a side of the whole map (the tiles' size times <see cref="TerrainMaps.OverlayTiles"/>).
    /// </summary>
    public int OverlayGrid => _overlayTile * TerrainMaps.OverlayTiles;

    /// <summary>
    /// Ground paint grid point <paramref name="point"/> in overlay pixels of a <paramref name="grid"/>-pixel map (the same when the tiles are the
    /// base game's size), rounded down or up.
    /// </summary>
    static int Scale(int point, int grid, bool floor)
    {
        int paintGrid = MapPatch.GridSize(MapKind.Paint);
        if (grid == paintGrid) return point;

        double scaled = (double)point * grid / paintGrid;
        return floor ? (int)Math.Floor(scaled) : (int)Math.Ceiling(scaled);
    }

    /// <summary>
    /// <paramref name="pixel"/> rounded down to the window's alignment.
    /// </summary>
    int AlignDown(int pixel) => pixel / _align * _align;

    /// <summary>
    /// <paramref name="pixel"/> rounded up to the window's alignment.
    /// </summary>
    int AlignUp(int pixel) => (pixel + _align - 1) / _align * _align;

    /// <summary>
    /// Writes <paramref name="paint"/>'s owned pixels over a cut <paramref name="w"/> × <paramref name="h"/> RGBA8 rectangle at overlay pixel
    /// (<paramref name="x0"/>, <paramref name="z0"/>) (docs/game/map-patches.md): each overlay pixel takes the paint grid point it lies in.
    /// </summary>
    void PaintOver(byte[] data, int x0, int z0, int w, int h, MapPatches paint)
    {
        if (paint.IsEmpty) return;

        int grid = OverlayGrid, paintGrid = MapPatch.GridSize(MapKind.Paint);
        int c0 = (int)((long)x0 * paintGrid / grid), r0 = (int)((long)z0 * paintGrid / grid);
        int c1 = (int)(((long)(x0 + w) * paintGrid + grid - 1) / grid), r1 = (int)(((long)(z0 + h) * paintGrid + grid - 1) / grid);
        if (!paint.Touches(c0, r0, c1, r1)) return;

        for (int z = 0; z < h; z++)
        {
            int row = (int)((long)(z0 + z) * paintGrid / grid);
            for (int x = 0; x < w; x++)
            {
                int column = (int)((long)(x0 + x) * paintGrid / grid);
                if (paint.TryGet(column, row, out uint rgba))
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((z * w + x) * 4), rgba);
            }
        }
    }

    /// <summary>
    /// Splits [start, start + length) at multiples of <paramref name="period"/> (the texture wraps there).
    /// </summary>
    static IEnumerable<(int Start, int Length)> Wrap(int start, int length, int period)
    {
        while (length > 0)
        {
            int n = Math.Min(length, period - start % period);
            yield return (start, n);
            start += n;
            length -= n;
        }
    }

    /// <summary>
    /// Cuts a w × h RGBA8 rectangle at (<paramref name="x0"/>, <paramref name="z0"/>) out of the map of <paramref name="cache"/>'s tiles (missing
    /// tiles stay zero); the array is rented from <see cref="BoundedBytePool.Streaming"/>.
    /// </summary>
    static byte[] Cut(TileCache cache, int tile, int x0, int z0, int w, int h)
    {
        var result = BoundedBytePool.Streaming.Rent(w * h * 4);   // returned with the update's other levels once uploaded
        Array.Clear(result, 0, w * h * 4);
        int tx0 = x0 / tile, tx1 = (x0 + w - 1) / tile, tz0 = z0 / tile, tz1 = (z0 + h - 1) / tile;
        var keys = new List<(int, int)>();
        for (int tz = tz0; tz <= tz1; tz++)
            for (int tx = tx0; tx <= tx1; tx++) keys.Add((tx, tz));
        var images = new Dictionary<(int, int), RgbaImage?>();
        Parallel.ForEach(keys, key =>
        {
            var img = cache.Get(key.Item1, key.Item2);
            lock (images) images[key] = img;
        });
        foreach (var (tx, tz) in keys)
        {
            var img = images[(tx, tz)];
            if (img is null) continue;
            int ax0 = Math.Max(x0, tx * tile), ax1 = Math.Min(x0 + w, (tx + 1) * tile);
            int az0 = Math.Max(z0, tz * tile), az1 = Math.Min(z0 + h, (tz + 1) * tile);
            for (int z = az0; z < az1; z++)
                Array.Copy(img.Pixels, ((z - tz * tile) * tile + (ax0 - tx * tile)) * 4, result, ((z - z0) * w + (ax0 - x0)) * 4, (ax1 - ax0) * 4);
        }
        cache.Trim(keys);
        return result;
    }

    /// <summary>
    /// A piece's BC3 levels cut from the encoded colour tiles: rows of whole blocks (the alignment keeps every edge on a block at every level),
    /// pooled like <see cref="Cut"/>'s; a missing tile leaves zero blocks.
    /// </summary>
    static byte[][] CutBlocks(BlockTiles cache, int tile, int x0, int z0, int w, int h)
    {
        int tx0 = x0 / tile, tx1 = (x0 + w - 1) / tile, tz0 = z0 / tile, tz1 = (z0 + h - 1) / tile;
        var keys = new List<(int, int)>();
        for (int tz = tz0; tz <= tz1; tz++)
            for (int tx = tx0; tx <= tx1; tx++) keys.Add((tx, tz));
        var levels = new byte[TerrainColourCache.Levels][];
        for (int l = 0; l < levels.Length; l++)
        {
            int bw = (w >> l) / 4, bh = (h >> l) / 4;
            levels[l] = BoundedBytePool.Streaming.Rent(bw * bh * 16);
            Array.Clear(levels[l], 0, bw * bh * 16);
        }
        foreach (var (tx, tz) in keys)
        {
            var (stored, memory) = cache.Get(tx, tz);
            if ((stored?.Size ?? memory?.Size) != tile) continue;   // missing, or of another size than the first: zero blocks
            using var file = stored is not null ? File.OpenHandle(stored.Path) : null;
            for (int l = 0; l < levels.Length; l++)
            {
                // In blocks at this level.
                int bx0 = (x0 >> l) / 4, bz0 = (z0 >> l) / 4, bw = (w >> l) / 4, bh = (h >> l) / 4, tb = (tile >> l) / 4;
                int ax0 = Math.Max(bx0, tx * tb), ax1 = Math.Min(bx0 + bw, (tx + 1) * tb);
                int az0 = Math.Max(bz0, tz * tb), az1 = Math.Min(bz0 + bh, (tz + 1) * tb);
                for (int z = az0; z < az1; z++)
                {
                    int from = ((z - tz * tb) * tb + (ax0 - tx * tb)) * 16, length = (ax1 - ax0) * 16;
                    var into = levels[l].AsSpan(((z - bz0) * bw + (ax0 - bx0)) * 16, length);
                    if (file is not null) TerrainColourCache.ReadBlocks(file, stored!, l, from, into);
                    else memory!.Levels[l].AsSpan(from, length).CopyTo(into);
                }
            }
        }
        return levels;
    }

    /// <summary>
    /// The colour tiles' cache files (<see cref="TerrainColourCache.Locate"/>), kept for the session: a compose reads the block rows it needs from
    /// them. Without a cache file (the caches off, a failed write) a tile's levels are read whole and dropped after the compose like the decoded
    /// tiles.
    /// </summary>
    sealed class BlockTiles(GameInstall install)
    {
        /// <summary>
        /// The tiles' cache files (null: none could be made).
        /// </summary>
        readonly Dictionary<(int, int), TerrainColourCache.Stored?> _stored = [];

        /// <summary>
        /// Tiles read whole without a cache file (null: unfit for blocks).
        /// </summary>
        readonly Dictionary<(int, int), TerrainColourCache.Tile?> _memory = [];

        /// <summary>
        /// A tile's cache file, or its levels when it has none (both null: missing or unfit for blocks).
        /// </summary>
        public (TerrainColourCache.Stored? Stored, TerrainColourCache.Tile? Memory) Get(int tx, int tz)
        {
            lock (_stored)
            {
                if (_stored.TryGetValue((tx, tz), out var file) && file is not null) return (file, null);
                if (_memory.TryGetValue((tx, tz), out var hit)) return (null, hit);
            }
            var path = TerrainMaps.OverlayTile(install, "colour", tx, tz);
            try
            {
                if (TerrainColourCache.Locate(path) is { } found)
                {
                    lock (_stored) _stored[(tx, tz)] = found;
                    return (found, null);
                }
                var tile = TerrainColourCache.Get(path);
                lock (_stored) _memory[(tx, tz)] = tile;
                return (null, tile);
            }
            catch (InvalidDataException)
            {
                // A tile unfit for blocks: left out, as a missing one.
                lock (_stored) _memory[(tx, tz)] = null;
                return (null, null);
            }
        }

        /// <summary>
        /// Drops the tiles read whole.
        /// </summary>
        public void Clear()
        {
            lock (_stored) _memory.Clear();
        }
    }

    /// <summary>
    /// The decoded tiles of one map (<paramref name="kind"/>), at most <paramref name="max"/> kept, least recently used dropped first.
    /// </summary>
    sealed class TileCache(GameInstall install, string kind, int max)
    {
        /// <summary>
        /// The decoded tiles (null: missing) and the clock they were last used at.
        /// </summary>
        readonly Dictionary<(int, int), (RgbaImage? Image, long Used)> _tiles = [];

        /// <summary>
        /// Counts the uses.
        /// </summary>
        long _clock;

        /// <summary>
        /// A decoded tile (null when its file is missing).
        /// </summary>
        public RgbaImage? Get(int tx, int tz)
        {
            lock (_tiles)
                if (_tiles.TryGetValue((tx, tz), out var hit))
                {
                    _tiles[(tx, tz)] = (hit.Image, ++_clock);
                    return hit.Image;
                }
            var path = TerrainMaps.OverlayTile(install, kind, tx, tz);
            var img = File.Exists(path) ? TextureLoader.LoadImageFile(path) : null;
            lock (_tiles) _tiles[(tx, tz)] = (img, ++_clock);
            return img;
        }

        /// <summary>
        /// Drops every decoded tile after a compose has copied what it needs.
        /// </summary>
        public void Clear()
        {
            lock (_tiles) _tiles.Clear();
        }

        /// <summary>
        /// Drops the least recently used tiles beyond the cache size, keeping the ones just used.
        /// </summary>
        public void Trim(List<(int, int)> keep)
        {
            lock (_tiles)
                while (_tiles.Count > Math.Max(max, keep.Count))
                {
                    var victim = _tiles.Where(p => !keep.Contains(p.Key)).OrderBy(p => p.Value.Used).Select(p => ((int, int)?)p.Key).FirstOrDefault();
                    if (victim is null) break;
                    _tiles.Remove(victim.Value);
                }
        }
    }
}