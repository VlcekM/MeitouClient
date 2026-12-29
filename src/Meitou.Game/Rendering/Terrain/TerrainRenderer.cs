using System.Numerics;
using Meitou.Data.World;

using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Impostors;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Shadows;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Switches for drawing the world (keys in <see cref="WorldApp"/>).
/// </summary>
public sealed class WorldRenderOptions
{
    /// <summary>
    /// The terrain and the objects take their textures (false: plain shading).
    /// </summary>
    public bool Textures { get; set; } = true;

    /// <summary>
    /// Normal maps are sampled (with <see cref="Textures"/>).
    /// </summary>
    public bool NormalMaps { get; set; } = true;

    /// <summary>
    /// The world's objects are drawn.
    /// </summary>
    public bool Objects { get; set; } = true;

    /// <summary>
    /// The water is drawn.
    /// </summary>
    public bool Water { get; set; } = true;

    /// <summary>
    /// Per-instance visibility test when the surface is hidden around an interior (a code mod's, <c>ModFrame.HideSurfaceOutside</c>), or null:
    /// while set, the main view draws no terrain, foliage, sky, water, reflection or weather particles, skips objects that fail this test (other
    /// than <see cref="SurfaceHiddenBuilding"/>'s own parts and furniture), and clears to black.
    /// </summary>
    public Func<Vector3, float, bool>? SurfaceHiddenOutside { get; set; }

    /// <summary>
    /// Placement id of the building <see cref="SurfaceHiddenOutside"/> is hiding the surface around, or null: its own parts and furniture stay drawn
    /// even when a wall's centre lies outside the interior footprint.
    /// </summary>
    public string? SurfaceHiddenBuilding { get; set; }

    /// <summary>
    /// The water reflects the mirrored scene (<see cref="ReflectionPass"/>) instead of just the sky colour.
    /// </summary>
    public bool Reflections { get; set; } = true;

    /// <summary>
    /// 0 solid, 1 solid + wireframe, 2 wireframe only.
    /// </summary>
    public int Wireframe { get; set; }

    /// <summary>
    /// The sandbox's floor grid drawn into the terrain (depth-tested, so characters hide it).
    /// </summary>
    public bool Grid { get; set; }

    /// <summary>
    /// 0 normal, 1 blend-map slot weights, 2 layer weights (R cliff, G slope, B grass), 3 plain shading.
    /// </summary>
    public int Debug { get; set; }

    /// <summary>
    /// Terrain LOD (<see cref="Meitou.Data.World.TerrainLod"/>): the screen-space height error allowed near the eye, in pixels of the picture
    /// rendered (<c>--terrain-error</c>, the Tab slider), the same at every distance (no far ramp: it made pond outlines blocky).
    /// </summary>
    public float TerrainPixelError { get; set; } = DefaultTerrainPixelError;

    /// <summary>
    /// The default <see cref="TerrainPixelError"/> (pixels).
    /// </summary>
    public const float DefaultTerrainPixelError = 10;

    /// <summary>
    /// Pixels per world unit at distance 1 in the picture being drawn: the frame sets it from the render height (after the upscaler's render scale)
    /// and the field of view, the reflection pass from its own (half-size) target.
    /// </summary>
    public float TerrainPixelScale { get; set; } = TerrainLod.ProjectionScale(720, KenshiCamera.FieldOfView);

    /// <summary>
    /// The LOD rule these options give.
    /// </summary>
    public TerrainLod TerrainLod => new(TerrainPixelScale, TerrainPixelError, TerrainPixelError, 0);

    /// <summary>
    /// Beyond this distance the terrain takes the biomes' ground colour (the game's material distance is 30000).
    /// </summary>
    public float MaterialDistance { get; set; } = 30000;
}

/// <summary>
/// Sun and sky light for the world shaders (from <see cref="WorldSky"/>).
/// </summary>
public readonly record struct WorldLighting(Vector3 SunDirection, Vector3 SunColour, Vector3 AmbientSky, Vector3 AmbientGround, Vector3 FogColour,
    float FogDistance,
    Vector3 GlintDirection = default, Vector3 GlintColour = default)
{
    /// <summary>
    /// What the water's specular glint is lit by: the light's own direction and colour (<see cref="SunDirection"/>, <see cref="SunColour"/>) unless a
    /// separate glint light was given (<see cref="GlintDirection"/> not zero): at night under planetshine, the sun's radiance plus the planet's own
    /// (unboosted) disc radiance, where <see cref="SunColour"/> is the strength-scaled light that lights the land.
    /// </summary>
    public (Vector3 Direction, Vector3 Colour) Glint => GlintDirection == default ? (SunDirection, SunColour) : (GlintDirection, GlintColour);

    /// <summary>
    /// A midday sun and sky for when no sky is running.
    /// </summary>
    public static readonly WorldLighting Default = new(Vector3.Normalize(new Vector3(0.45f, 0.75f, 0.3f)), new(1, 0.96f, 0.88f),
        new(0.36f, 0.40f, 0.46f), new(0.20f, 0.19f, 0.17f), new(0.62f, 0.68f, 0.74f), 60000);
}

/// <summary>
/// Draws the terrain of the whole world with continuous LOD (<see cref="TerrainQuadtree"/>): one shared grid patch placed per selected quadtree node,
/// heights read in the vertex shader from a coarse whole-world height texture and the loaded region's fine one, normals from the height field per
/// pixel. Nodes outside the view frustum are skipped.
/// </summary>
public sealed unsafe class TerrainRenderer : IDisposable
{
    #region Construction

    /// <summary>
    /// <c>MEITOU_METAL_PRIVATE_STATIC=1</c>: the patch grid's buffers are made private to the GPU.
    /// </summary>
    static readonly bool PrivateStatics = Environment.GetEnvironmentVariable("MEITOU_METAL_PRIVATE_STATIC") == "1";

    /// <summary>
    /// Cells along a patch's side.
    /// </summary>
    const int GridCells = 64;

    /// <summary>
    /// The context every buffer, texture and program is made on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The shared patch grid's vertex and index buffers.
    /// </summary>
    readonly DeviceBuffer _gridVertices, _gridIndices;

    /// <summary>
    /// The index ranges of the whole grid (0) and its four quarters (1..4): byte offsets, counts and first indices.
    /// </summary>
    readonly int[] _indexOffsets = new int[5], _indexCounts = new int[5], _firstIndices = new int[5];

    /// <summary>
    /// The grid's vertex attribute at location 0 and its index buffer, as VkGl fed them from the GL vertex array.
    /// </summary>
    readonly LegacyProgram.Attribute _gridVertex;

    /// <summary>
    /// The grid's index buffer as a binding.
    /// </summary>
    readonly GpuBufferBinding _gridElements;

    /// <summary>
    /// The frame set the terrain's programs bind as set 0.
    /// </summary>
    readonly NativeFrame _nativeFrame;

    /// <summary>
    /// The terrain constants set's layout (set 2: uniform buffer with dynamic offset at binding 0, visibility feedback storage buffer at binding 1).
    /// </summary>
    readonly GpuSetLayout _constantsLayout;

    /// <summary>
    /// GPU visibility feedback buffer and async readback ring driving dynamic near-tier promotion (<see cref="TerrainFeedback"/>).
    /// </summary>
    readonly TerrainFeedback _feedback;

    /// <summary>
    /// The native programs the patches and meshes draw with.
    /// </summary>
    readonly TerrainPrograms _programs;

    /// <summary>
    /// The alignment of a constants slice in the frame's buffer (the device's, at least 16).
    /// </summary>
    readonly ulong _uniformAlign;

    /// <summary>
    /// The bindless stand-ins for an absent texture: 2D float, 2D array float and 2D unsigned integer.
    /// </summary>
    readonly uint _standIn2D, _standInArray, _standInUInt;

    /// <param name="coarse">Whole-world raw heights, (<paramref name="coarseSize"/>)² samples (2^n + 1 per side).</param>
    /// <param name="fine">The loaded region at its own step.</param>
    public TerrainRenderer(IGpuContext gpu, ushort[] coarse, int coarseSize, HeightWindow fine)
    {
        this._gpu = gpu;
        this._fine = fine;
        this._coarse = coarse;
        this._coarseSize = coarseSize;
        _bounds = new TerrainHeightBounds(coarse, coarseSize, fine);
        _quadtree = new TerrainQuadtree(fine.Spacing, GridCells, new WorldRenderOptions().TerrainLod);
        _spare = new TerrainQuadtree(fine.Spacing, GridCells, new WorldRenderOptions().TerrainLod);
        _fineBand = BandOf(fine);
        _puddleHollow = new PuddleHollow(gpu);
        // The native programs (docs/renderer-native.md 7.1, step O), all made here so a draw never compiles.
        _nativeFrame = new NativeFrame(gpu);
        _uniformAlign = Math.Max(gpu.UniformBufferAlign, 16);
        _constantsLayout = GpuSetLayout.Fixed([
            new GpuSlot(0, GpuSlotKind.UniformBuffer, GpuStage.All, 1, OffsetAtBind: true),
            new GpuSlot(1, GpuSlotKind.StorageBuffer, GpuStage.Fragment, 1),
        ]);
        _feedback = new TerrainFeedback(gpu);
        GpuSetLayout[] sets = [_nativeFrame.SetLayout, GpuSetLayout.Bindless, _constantsLayout];
        _programs = new TerrainPrograms(gpu, sets);
        _meshGroups = new TerrainMeshGroups(gpu);
        _materialCache = new MaterialCache(this, gpu, _nativeFrame, _constantsLayout, _uniformAlign);
        _rockBake = new TerrainRockBake(this, gpu, _nativeFrame, _constantsLayout, _uniformAlign);
        // GL's stand-ins for an absent texture, in the array each sampler indexes (the bindless stand-in is the float 2D one only).
        _standIn2D = gpu.Bindless.Register(BindlessKind.Texture2D, gpu.Dummy(StandInInfo(false, ScalarKind.Float)));
        _standInArray = gpu.Bindless.Register(BindlessKind.Texture2DArray, gpu.Dummy(StandInInfo(true, ScalarKind.Float)));
        _standInUInt = gpu.Bindless.Register(BindlessKind.UintTexture2D, gpu.Dummy(StandInInfo(false, ScalarKind.UInt)));

        using (var batch = gpu.Uploads.Begin())
        {
            _coarseTexture = HeightTexture(batch, coarse, coarseSize, coarseSize);
            _fineTexture = HeightTexture(batch, fine.Raw, fine.Columns, fine.Rows);
        }
        Activate();
        var grid = PatchGridPoints();
        var gridIndexData = PatchIndexRanges();
        BufferUse staticUse = PrivateStatics ? BufferUse.GpuOnly : 0;
        _gridVertices = DeviceBuffer.Create(gpu, (ulong)grid.Length * sizeof(float), BufferUse.Vertex | staticUse, "terrain patches vertices");
        _gridIndices = DeviceBuffer.Create(gpu, (ulong)gridIndexData.Length * sizeof(uint), BufferUse.Index | staticUse, "terrain patches indices");
        UploadPatchGrid(grid, gridIndexData);
        _gridVertex = new LegacyProgram.Attribute(new GpuBufferBinding(_gridVertices.Handle, 0, _gridVertices.Size), InternalFormat.Rg32F, 8, false);
        _gridElements = new GpuBufferBinding(_gridIndices.Handle, 0, _gridIndices.Size);
    }

    /// <summary>
    /// Appends the active terrain SPIR-V stage sources to <paramref name="plain"/> and <paramref name="tess"/> for batched precompilation.
    /// </summary>
    internal void CollectPrecompileActive(WorldRenderOptions options, bool trails, bool reliefTargets,
        List<(string, string)> plain, List<(string, string, string, string)> tess, bool wetWorld = false)
    {
        bool normalMaps = options.Textures && options.NormalMaps && _textures is { HasBiomes: true };
        TerrainPrograms.CollectActive(_gpu, GroundRelief.ParallaxActive, GroundRelief.Quality, trails, TerrainSimpleShading.Enabled,
            Rendering.Frame.LeanLighting.ModeFor(usesWetWorld: false), normalMaps, reliefTargets, plain, tess, wetWorld,
            depthOnly: !GroundRelief.DisplaceActive);
    }

    /// <summary>
    /// Precompiles the SPIR-V stages for the active terrain settings in parallel so the first drawn frame does not stall on cold terrain shaders.
    /// </summary>
    internal void PrecompileActive(WorldRenderOptions options, bool trails, bool reliefTargets, bool wetWorld = false)
    {
        bool normalMaps = options.Textures && options.NormalMaps && _textures is { HasBiomes: true };
        TerrainPrograms.PrecompileActive(_gpu, GroundRelief.ParallaxActive, GroundRelief.Quality, trails, TerrainSimpleShading.Enabled,
            Rendering.Frame.LeanLighting.ModeFor(usesWetWorld: false), normalMaps, reliefTargets, wetWorld,
            depthOnly: !GroundRelief.DisplaceActive);
    }

    /// <summary>
    /// Frees the buffers, the height textures, the textures it owns, the programs and the stand-ins.
    /// </summary>
    public void Dispose()
    {
        _materialCache.Dispose();
        _gridVertices.Dispose();
        _gridIndices.Dispose();
        _coarseTexture.Dispose();
        _fineTexture.Dispose();
        foreach (var r in _retired) r.Texture.Dispose();
        _puddleHollow.Dispose();
        if (_ownsTextures) _textures?.Dispose();
        _programs.Dispose();
        _rockBake.Dispose();
        _feedback.Dispose();
        _gpu.Bindless.Free(BindlessKind.Texture2D, _standIn2D);
        _gpu.Bindless.Free(BindlessKind.Texture2DArray, _standInArray);
        _gpu.Bindless.Free(BindlessKind.UintTexture2D, _standInUInt);
        _nativeFrame.Dispose();
    }

    /// <summary>
    /// The patch grid's points (location 0: two floats each), (<see cref="GridCells"/> + 1)² of them.
    /// </summary>
    static float[] PatchGridPoints()
    {
        var grid = new float[(GridCells + 1) * (GridCells + 1) * 2];
        for (int j = 0; j <= GridCells; j++)
            for (int i = 0; i <= GridCells; i++)
                (grid[(j * (GridCells + 1) + i) * 2], grid[(j * (GridCells + 1) + i) * 2 + 1]) = (i, j);
        return grid;
    }

    /// <summary>
    /// The index ranges of the whole grid (index 0) and of its four quarters, into <see cref="_indexOffsets"/>, <see cref="_firstIndices"/> and
    /// <see cref="_indexCounts"/>; returns all the indices (the patch grid as one index buffer, GL's vertex array made native).
    /// </summary>
    uint[] PatchIndexRanges()
    {
        var indices = new List<uint>();
        for (int q = -1; q < 4; q++)
        {
            var part = TerrainQuadtree.GridIndices(GridCells, q);
            _indexOffsets[q + 1] = indices.Count * sizeof(uint);
            _firstIndices[q + 1] = indices.Count;
            _indexCounts[q + 1] = part.Length;
            indices.AddRange(part);
        }
        return indices.ToArray();
    }

    /// <summary>
    /// Writes the patch grid's points and indices into their buffers (<see cref="_gridVertices"/>, <see cref="_gridIndices"/>).
    /// </summary>
    void UploadPatchGrid(float[] grid, uint[] gridIndexData)
    {
        using var batch = _gpu.Uploads.Begin();
        batch.Write(_gridVertices, 0, System.Runtime.InteropServices.MemoryMarshal.AsBytes(grid.AsSpan()));
        batch.Write(_gridIndices, 0, System.Runtime.InteropServices.MemoryMarshal.AsBytes(gridIndexData.AsSpan()));
    }

    /// <summary>
    /// A height texture (GL's R16, one level, linear, clamped) through <paramref name="batch"/>, with <paramref name="raw"/> written when given.
    /// </summary>
    TerrainTexture HeightTexture(IGpuUploadBatch batch, ushort[]? raw, int width, int height)
    {
        var t = batch.Create(new TextureDesc(InternalFormat.R16, width, height, Name: "terrain heights"));
        if (raw is not null)
            batch.Write(t, 0, 0, Rect(0, 0, width, height), System.Runtime.InteropServices.MemoryMarshal.AsBytes(raw.AsSpan(0, width * height)));
        return new TerrainTexture(_gpu, t, TextureMinFilter.Linear, TextureMagFilter.Linear, TextureWrapMode.ClampToEdge);
    }

    /// <summary>
    /// A pixel rectangle from signed sizes.
    /// </summary>
    static PixelRect Rect(int x, int y, int width, int height) => new(x, y, (uint)width, (uint)height);

    /// <summary>
    /// The reflection a stand-in is made for: a 2D (or arrayed) sampler of <paramref name="kind"/>.
    /// </summary>
    static SamplerInfo StandInInfo(bool arrayed, ScalarKind kind) => new("", 0, 0, SamplerDimension.Dim2D, arrayed, false, false, kind, 0);

    #endregion

    #region Heights

    /// <summary>
    /// The whole-world coarse heights (R16).
    /// </summary>
    readonly TerrainTexture _coarseTexture;

    /// <summary>
    /// The drawn fine window's heights.
    /// </summary>
    TerrainTexture _fineTexture;

    /// <summary>
    /// The patches' height bounds for culling, widened by each window drawn.
    /// </summary>
    readonly TerrainHeightBounds _bounds;

    /// <summary>
    /// The terrain's conservative height bounds pyramid (for culling decal cells against the camera frustum).
    /// </summary>
    internal TerrainHeightBounds Bounds => _bounds;

    /// <summary>
    /// The drawn fine window.
    /// </summary>
    HeightWindow _fine;

    /// <summary>
    /// The whole-world raw heights; a terrain patch makes a new array (<see cref="PatchCoarse"/>), so a snapshot keeps the one it took.
    /// </summary>
    ushort[] _coarse;

    /// <summary>
    /// Counts the changes of the drawn heights in place (<see cref="GroundChanged"/>): what was made from a snapshot of an older count is made again
    /// (<see cref="HeightSnapshot.Version"/>).
    /// </summary>
    int _heightsVersion;

    /// <summary>
    /// The coarse grid's side in samples.
    /// </summary>
    readonly int _coarseSize;

    /// <summary>
    /// The fine window's fade band (<see cref="BandOf"/>).
    /// </summary>
    float _fineBand;

    /// <summary>
    /// Frames counted by <see cref="BeginFrame"/>.
    /// </summary>
    int _frameNumber;

    /// <summary>
    /// Height textures replaced, with the frame they were replaced in; freed four frames later.
    /// </summary>
    readonly List<(TerrainTexture Texture, int Frame)> _retired = [];

    /// <summary>
    /// The wet world's puddle hollow baked round the eye (<see cref="UpdatePuddleHollow"/>).
    /// </summary>
    readonly PuddleHollow _puddleHollow;

    /// <summary>
    /// Starts counting drawn nodes and triangles for a new frame (several views add up).
    /// </summary>
    public void BeginFrame()
    {
        (DrawnChunks, DrawnTriangles) = (0, 0);
        _frameNumber++;
        _feedback.Poll(_textures);
        // A replaced window is let go a few frames after the swap (its image and bindless entry are freed after the frames in flight).
        for (int i = _retired.Count - 1; i >= 0; i--)
            if (_frameNumber - _retired[i].Frame >= 4)
            {
                _retired[i].Texture.Dispose();
                _retired.RemoveAt(i);
            }
    }

    /// <summary>
    /// Once a frame, before the frame's passes: keeps the puddle hollow table round <paramref name="eye"/> while <paramref name="wanted"/> (the wet
    /// world's puddles can show).
    /// </summary>
    /// <summary>
    /// Whether the wet-world switch is enabled (<see cref="UpdatePuddleHollow"/>): when true, both dry and wet resolve pipelines are pre-built under
    /// the loading screen so rain starting never stalls gameplay.
    /// </summary>
    bool _wetWorldEnabled;

    /// <summary>
    /// Whether rain puddles are active this frame (<see cref="UpdatePuddleHollow"/>): dry weather or puddles off compiles them out of the resolve.
    /// </summary>
    bool _puddlesWanted;

    internal void UpdatePuddleHollow(Vector3 eye, bool wanted, bool wetWorld = false)
    {
        _wetWorldEnabled = wetWorld || wanted;
        _puddlesWanted = wanted;
        if (wetWorld && !wanted) _puddleHollow.Warm();
        var cells = new Vector4(_coarseSize - 1f, _coarseSize - 1f, _fine.Columns - 1f, _fine.Rows - 1f);
        var heights = new PuddleHollow.Heights(_coarseTexture, _fineTexture, CoarseRect, FineRect, cells, _fineBand, _fine, _heightsVersion);
        _puddleHollow.Update(eye, wanted, heights);
    }

    /// <summary>
    /// The window the fine height texture currently holds.
    /// </summary>
    public HeightWindow Fine => _fine;

    /// <summary>
    /// Bounds of a window against the quadtree's cell grid; safe on another thread.
    /// </summary>
    public TerrainHeightBounds.Patch MeasureBounds(HeightWindow w) => _bounds.Measure(w);

    /// <summary>
    /// Replaces the fine window: a new texture is filled in slabs through <paramref name="uploads"/> while the old one stays in use, then swapped in
    /// (so no frame waits for the whole upload).
    /// </summary>
    public void BeginFineUpload(HeightWindow window, TerrainHeightBounds.Patch patch, UploadQueue uploads, Action? done = null) =>
        UploadFine(window, patch, uploads,
            texture =>
            {
                _retired.Add((_fineTexture, _frameNumber));
                Swap(new FineStandby(texture, window, patch));
            },
            done);

    /// <summary>
    /// A fine window uploaded but not drawn ("Keep textures at characters": one round a character far from the eye), ready for <see
    /// cref="SwapFine"/>.
    /// </summary>
    public sealed class FineStandby
    {
        /// <summary>
        /// A standby of <paramref name="window"/> in <paramref name="texture"/>, with the bounds still to apply.
        /// </summary>
        internal FineStandby(TerrainTexture texture, HeightWindow window, TerrainHeightBounds.Patch? patch) => (Texture, Window,
            Patch) = (texture, window, patch);

        /// <summary>
        /// The window's heights.
        /// </summary>
        internal TerrainTexture Texture { get; }

        /// <summary>
        /// The window.
        /// </summary>
        public HeightWindow Window { get; }

        /// <summary>
        /// Applied to the bounds at the first swap (null once applied: the bounds only widen, so a window once drawn stays covered).
        /// </summary>
        internal TerrainHeightBounds.Patch? Patch { get; set; }
    }

    /// <summary>
    /// Uploads a fine window as <see cref="BeginFineUpload"/> does, but hands it to <paramref name="ready"/> instead of drawing it.
    /// </summary>
    public void BeginFineStandby(HeightWindow window, TerrainHeightBounds.Patch patch, UploadQueue uploads, Action<FineStandby> ready) =>
        UploadFine(window, patch, uploads, texture => ready(new FineStandby(texture, window, patch)), null);

    /// <summary>
    /// Draws <paramref name="next"/> from now on (no upload: it is resident) and returns the window it replaces as a standby.
    /// </summary>
    public FineStandby SwapFine(FineStandby next)
    {
        var old = new FineStandby(_fineTexture, _fine, null);
        Swap(next);
        return old;
    }

    /// <summary>
    /// Lets a standby go (its texture is freed after the frames in flight).
    /// </summary>
    public void DropFine(FineStandby standby) => _retired.Add((standby.Texture, _frameNumber));

    /// <summary>
    /// Height at a world point from the same grids the shaders read (bilinear, blended at the region's edge).
    /// </summary>
    public float HeightAt(float x, float z) => Snapshot().HeightAt(x, z);

    /// <summary>
    /// The last answer of <see cref="Snapshot"/>.
    /// </summary>
    HeightSnapshot _snapshot;

    /// <summary>
    /// The height sources as they are now, for a worker thread (render thread only: the fine window is swapped there). Kept until they change:
    /// the ground is asked for tens of thousands of times a frame in a crowd.
    /// </summary>
    internal ref readonly HeightSnapshot Snapshot()
    {
        if (!_snapshot.Reads(_coarse, _fine, _heightsVersion)) _snapshot = new HeightSnapshot(_coarse, _coarseSize, _fine, _fineBand, _heightsVersion);

        return ref _snapshot;
    }

    /// <summary>
    /// The whole-world raw heights as they are drawn now (<see cref="PatchCoarse"/> replaces them).
    /// </summary>
    public ushort[] Coarse => _coarse;

    /// <summary>
    /// The side of <see cref="Coarse"/> in samples.
    /// </summary>
    public int CoarseSize => _coarseSize;

    /// <summary>
    /// Puts terrain patches' heights (docs/game/terrain-patches.md) into the whole-world grid: each of <paramref name="areas"/> (full-resolution
    /// windows of the changed rectangles) gives the coarse samples it holds, written into a new array and the coarse texture, and widens the bounds by
    /// its <paramref name="bounds"/>.
    /// </summary>
    internal void PatchCoarse(IReadOnlyList<HeightWindow> areas, IReadOnlyList<TerrainHeightBounds.Patch> bounds)
    {
        int step = (WorldLayout.HeightmapSize - 1) / (_coarseSize - 1);
        var coarse = (ushort[])_coarse.Clone();
        using (var batch = _gpu.Uploads.Begin())
        {
            for (int k = 0; k < areas.Count; k++)
            {
                _bounds.Apply(bounds[k]);
                if (CoarseSamples(areas[k], step, coarse) is not { } part) continue;

                batch.Write(_coarseTexture.Texture, 0, 0, Rect(part.Column, part.Row, part.Columns, part.Raw.Length / part.Columns),
                    System.Runtime.InteropServices.MemoryMarshal.AsBytes(part.Raw.AsSpan()));
            }
        }

        _coarse = coarse;
    }

    /// <summary>
    /// Copies the coarse grid's samples that <paramref name="area"/> (a full-resolution window) holds into <paramref name="coarse"/>: their first
    /// column and row in the grid, the columns, and the samples row-major; null when it holds none.
    /// </summary>
    (int Column, int Row, int Columns, ushort[] Raw)? CoarseSamples(HeightWindow area, int step, ushort[] coarse)
    {
        int i0 = (area.Column0 + step - 1) / step, i1 = (area.Column0 + area.Columns - 1) / step;
        int j0 = (area.Row0 + step - 1) / step, j1 = (area.Row0 + area.Rows - 1) / step;
        if (i1 < i0 || j1 < j0) return null;

        int columns = i1 - i0 + 1;
        var raw = new ushort[columns * (j1 - j0 + 1)];
        for (int j = j0; j <= j1; j++)
        {
            for (int i = i0; i <= i1; i++)
            {
                ushort sample = area.Raw[(j * step - area.Row0) * area.Columns + i * step - area.Column0];
                raw[(j - j0) * columns + i - i0] = sample;
                coarse[j * _coarseSize + i] = sample;
            }
        }

        return (i0, j0, columns, raw);
    }

    /// <summary>
    /// The drawn heights over heightmap <paramref name="rectangles"/> (ends excluded) changed (a terrain patch, docs/game/terrain-patches.md): the
    /// material baked from them there is baked again, and what was made from an older snapshot is made again (<see cref="HeightSnapshot.Version"/>).
    /// </summary>
    internal void GroundChanged(IReadOnlyList<(int Column0, int Row0, int Column1, int Row1)> rectangles)
    {
        _heightsVersion++;
        foreach (var (column0, row0, column1, row1) in rectangles)
        {
            var (x0, z0) = WorldLayout.FromSample(column0 - 1, row0 - 1);
            var (x1, z1) = WorldLayout.FromSample(column1, row1);
            _materialCache.GroundChanged(new Vector4((float)x0, (float)z0, (float)x1, (float)z1));
        }
    }

    /// <summary>
    /// Draws <paramref name="next"/>'s window from now on and widens the bounds by its patch (once).
    /// </summary>
    void Swap(FineStandby next)
    {
        _fineTexture = next.Texture;
        _fine = next.Window;
        _fineBand = BandOf(next.Window);
        if (next.Patch is { } patch) _bounds.Apply(patch);
        next.Patch = null;
    }

    /// <summary>
    /// Queues a window's upload: its texture, then slabs of 192 rows, then <paramref name="finish"/> and <paramref name="done"/>.
    /// </summary>
    void UploadFine(HeightWindow window, TerrainHeightBounds.Patch patch, UploadQueue uploads, Action<TerrainTexture> finish, Action? done)
    {
        const int slabRows = 192;
        TerrainTexture? texture = null;
        uploads.Add(() =>
        {
            using var batch = _gpu.Uploads.Begin();
            texture = HeightTexture(batch, null, window.Columns, window.Rows);
        }, "height texture");
        for (int row = 0; row < window.Rows; row += slabRows)
        {
            int r0 = row, n = Math.Min(slabRows, window.Rows - row);
            uploads.Add(() =>
            {
                using var batch = _gpu.Uploads.Begin();
                batch.Write(texture!.Texture, 0, 0, Rect(0, r0, window.Columns, n),
                    System.Runtime.InteropServices.MemoryMarshal.AsBytes(window.Raw.AsSpan(r0 * window.Columns, n * window.Columns)));
            }, "height slab");
        }
        uploads.Add(() =>
        {
            finish(texture!);
            done?.Invoke();
        }, "height swap");
    }

    /// <summary>
    /// Width of the band at the fine window's border where it fades into the coarse grid.
    /// </summary>
    static float BandOf(HeightWindow w) => Math.Clamp((w.Columns - 1) * w.Spacing * 0.1f, w.Spacing * 4, 3000);

    /// <summary>
    /// The coarse grid's world rectangle (the whole world).
    /// </summary>
    static Vector4 CoarseRect => new(-WorldLayout.HalfWorldSize, -WorldLayout.HalfWorldSize, WorldLayout.HalfWorldSize, WorldLayout.HalfWorldSize);

    /// <summary>
    /// The fine window's world rectangle (first to last sample).
    /// </summary>
    Vector4 FineRect
    {
        get
        {
            var (x0, z0) = _fine.WorldOf(0, 0);
            return new((float)x0, (float)z0, (float)x0 + (_fine.Columns - 1) * _fine.Spacing, (float)z0 + (_fine.Rows - 1) * _fine.Spacing);
        }
    }

    #endregion

    #region Frame globals

    /// <summary>
    /// The terrain whose heights each context's frame globals publish.
    /// </summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IGpuContext, ActiveTerrain> ActiveTerrains = new();

    /// <summary>
    /// The heights as frame globals (docs/renderer-native.md 4.3): the two textures (native, with the linear, clamped sampler their GL versions had)
    /// and the <see cref="TerrainShaders.HeightFunctions"/> uniforms, read when a consumer draws or applies its globals.
    /// </summary>
    sealed class ActiveTerrain
    {
        /// <summary>
        /// The terrain whose heights are published (null: none yet).
        /// </summary>
        public TerrainRenderer? Owner;
    }

    /// <summary>
    /// Publishes this terrain's heights as the context's frame globals, unless it already does.
    /// </summary>
    internal void Activate()
    {
        var binding = ActiveTerrains.GetValue(_gpu, static _ => new());
        if (ReferenceEquals(binding.Owner, this)) return;
        binding.Owner = this;
        PublishGlobals();
    }

    /// <summary>
    /// Publishes the height textures and uniforms, and the ground colour as the weather's dust colour.
    /// </summary>
    void PublishGlobals()
    {
        var g = _gpu.Globals;
        g.Publish("uHeightCoarse", () => _coarseTexture.Sampled());
        g.Publish("uHeightFine", () => _fineTexture.Sampled());
        g.PublishUniform("uCoarseRect", () => CoarseRect);
        g.PublishUniform("uCoarseCells", () => new Vector2(_coarseSize - 1f, _coarseSize - 1f));
        g.PublishUniform("uFineRect", () => FineRect);
        g.PublishUniform("uFineCells", () => new Vector2(_fine.Columns - 1f, _fine.Rows - 1f));
        g.PublishUniform("uFineBand", () => _fineBand);
        g.PublishUniform("uHasFine", () => 1);
        // The whole-world ground colour: the weather's dust takes its colour from it (docs/formats/weather.md "Dust"); GI reads the tinted copy.
        g.Publish("uWeatherGround", () => _textures?.Textures.Ground is { } ground ? ground.Sampled() : default);
        g.Publish("uGiGround", () => _textures?.GiGround is { } ground ? ground.Sampled() : default);
        // The terrain's resident layer textures for world-space terrain-object blending (Shaders.MeshFragment).
        g.PublishUniform("uGroundBlend", () => GroundBandShaders.Enabled ? 1f : 0f);
        g.PublishUniform("uGroundRegion", () => _textures is { MapState: 2 } t ? t.Region : Vector4.Zero);
        g.PublishUniform("uGroundCellGrid", () => _textures is { } t ? new Vector2(t.CellsX, t.CellsZ) : Vector2.Zero);
        g.PublishUniform("uGroundFarLod", () => _textures?.Textures.FarLod ?? 0f);
        g.Publish("uGroundDiffuse", () => _textures?.Textures.Diffuse is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundDiffuseFar", () => _textures?.Textures.DiffuseFar is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundNormal", () => _textures?.Textures.Normal is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundNormalFar", () => _textures?.Textures.NormalFar is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundDiffuseMid", () => _textures?.Textures.DiffuseMid is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundNormalMid", () => _textures?.Textures.NormalMid is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundDiffuseHigh", () => _textures?.Textures.DiffuseHigh is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundNormalHigh", () => _textures?.Textures.NormalHigh is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundParams", () => _textures?.Textures.Params is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundCells", () => _textures?.Textures.Cells is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundBlendMap", () => _textures?.Textures.BlendMap is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundOverlay", () => _textures?.Textures.Overlay is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundColourMap", () => _textures?.Textures.Colour is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundHeightArray", () => _textures?.Textures.Height is { } tex ? tex.Sampled() : default);
        g.Publish("uGroundRelief", () => _textures?.Textures.Relief is { } tex ? tex.Sampled() : default);
        g.PublishUniform("uGroundDisplace", () => new Vector4(
            _textures is { HasBiomes: true, Textures.Height: not null } && (_frame.Options?.Textures ?? true)
                && GroundRelief.DisplaceActive && _programs.PatchColourTess is not null
                ? GroundRelief.Depth : 0f,
            GroundRelief.DisplaceDistance, GroundRelief.OverlayRelief, GroundRelief.BroadCut));
        g.PublishUniform("uGroundReliefTune", () => new Vector4(
            GroundRelief.TargetSlope, GroundRelief.ScaleFollow, GroundRelief.MaxDepth / GroundRelief.ReferenceDepth,
            NormalFrame.Fix ? GroundRelief.TessDetail : -GroundRelief.TessDetail));
        g.PublishUniform("uGroundCliff", () => new Vector4(
            GroundRelief.CliffDisplaceDepth, GroundRelief.CliffDisplaceDistance, GroundRelief.CliffSlopeStart, GroundRelief.CliffScale));
    }

    #endregion

    #region Biome textures

    /// <summary>
    /// The biome layers, maps and whole-world colours (null: untextured).
    /// </summary>
    TerrainTextures? _textures;

    /// <summary>
    /// <see cref="Dispose"/> frees <see cref="_textures"/>.
    /// </summary>
    bool _ownsTextures = true;

    /// <summary>
    /// <see cref="_textures"/>.
    /// </summary>
    internal TerrainTextures? TextureSet => _textures;

    /// <summary>
    /// The texture field's tile at world (<paramref name="x"/>, <paramref name="z"/>) (<see cref="GroundRelief.FieldCentre"/>): its label, or null.
    /// </summary>
    public string? FieldLabelAt(float x, float z) => _textures?.FieldLabel(x, z);

    /// <summary>
    /// Uses biome textures and land maps from now on (null: untextured).
    /// </summary>
    public void SetTextures(TerrainTextures? t, bool owns = true) { _textures = t; _ownsTextures = owns; }

    /// <summary>
    /// The textures the TERRAIN-mode meshes' biome rows come from (null: none, every row -1): a caller keeping
    /// <see cref="FeatureBiomeRowAny"/> per placement computes it again when this object changes.
    /// </summary>
    public object? FeatureBiomes => _textures?.FeatureBiomeSource;

    /// <summary>
    /// The biome row <see cref="DrawMeshes"/> gives a placement at (x, z) in colour: the biome map's row there when resident, else -1.
    /// </summary>
    public int FeatureBiomeRow(float x, float z) => _textures?.FeatureBiomeRow(x, z) ?? -1;

    /// <summary>
    /// The biome map's row at (x, z) whatever its residency (-1: none); <see cref="FeatureBiomeRow"/> once <see cref="FeatureResidentBiomes"/> has
    /// its bit.
    /// </summary>
    public int FeatureBiomeRowAny(float x, float z) => _textures?.FeatureBiomeRowAny(x, z) ?? -1;

    /// <summary>
    /// A bit per resident biome row (row r: word r / 32, bit r % 32), as <see cref="FeatureBiomeRow"/> tests them now.
    /// </summary>
    public void FeatureResidentBiomes(Span<uint> bits)
    {
        if (_textures is null) bits.Clear();
        else _textures.ResidentBiomeBits(bits);
    }

    #endregion

    #region Patches

    /// <summary>
    /// The nodes the last selection chose, nearest first once sorted.
    /// </summary>
    readonly List<TerrainNode> _nodes = [];

    /// <summary>
    /// The main view's (and the shadow casters') quadtree.
    /// </summary>
    readonly TerrainQuadtree _quadtree;

    /// <summary>
    /// The reflection's own tree (its own, smaller picture), so the two passes do not reset each other's ranges every frame.
    /// </summary>
    readonly TerrainQuadtree _spare;

    /// <summary>
    /// The tree the running <see cref="Draw"/> selects with.
    /// </summary>
    TerrainQuadtree _current = null!;

    /// <summary>
    /// The view being drawn.
    /// </summary>
    Frame _frame;

    /// <summary>
    /// A deferred <see cref="Draw"/> waits for its colour (<see cref="DrawDeferred"/>).
    /// </summary>
    bool _latePending;

    /// <summary>
    /// That draw's view.
    /// </summary>
    Frame _lateFrame;

    /// <summary>
    /// That draw wrote the resolve's inputs: <see cref="Resolve"/> shades it, not <see cref="DrawDeferred"/>.
    /// </summary>
    bool _lateResolve;

    /// <summary>
    /// The resolve's pipelines by program and target formats.
    /// </summary>
    readonly Dictionary<(GpuProgram Program, AttachmentFormats Formats), GpuPipeline> _resolvePipelines = [];

    /// <summary>
    /// Set by the world frame around the main view's <see cref="Draw"/> with <c>defer</c> (null otherwise): the prepass then also writes the
    /// resolve's inputs into its colour target (bindless <c>G</c>), and <see cref="Resolve"/> shades the patches over the picture from it and the
    /// scene's depth (bindless <c>Depth</c>), in place of <see cref="DrawDeferred"/>'s second pass over the patches' triangles.
    /// </summary>
    internal TerrainResolveIndices? ResolveInputs { get; set; }

    /// <summary>
    /// Set with <see cref="ResolveInputs"/> when <see cref="ReliefPassWanted"/>: the relief pass's targets, which <see cref="Resolve"/> marches into
    /// before shading (docs/render-terrain.md "Relief pass"); null: the resolve marches in its own program.
    /// </summary>
    internal PassTargets? ReliefTargets { get; set; }

    /// <summary>
    /// The resolve would march (the colour set in use has the ground parallax) and the relief pass is on (<see cref="TerrainReliefPass"/>; by default
    /// on Metal only): the frame then makes its targets.
    /// </summary>
    internal bool ReliefPassWanted => (TerrainReliefPass.Enabled ?? _gpu is not GpuContext) && _programs.ColourKey.March;

    /// <summary>
    /// The last deferred <see cref="Draw"/> waits for <see cref="Resolve"/>.
    /// </summary>
    public bool ResolvePending => _latePending && _lateResolve;

    /// <summary>
    /// The patches that overlap a building of the interior cut, nearest first.
    /// </summary>
    PatchDraw[] _cutDraws = new PatchDraw[64];

    /// <summary>
    /// The patches drawn without the cut (the first of <see cref="_patchDraws"/>), and those with it.
    /// </summary>
    int _plainCount, _cutCount;

    /// <summary>
    /// The interior mask's bindless index for the cut patches.
    /// </summary>
    uint _cutMask;

    /// <summary>
    /// The relief patches (tessellated, near the eye), without and with the cut.
    /// </summary>
    PatchDraw[] _reliefDraws = new PatchDraw[16], _cutReliefDraws = new PatchDraw[16];

    /// <summary>
    /// Their counts.
    /// </summary>
    int _reliefCount, _cutReliefCount;

    /// <summary>
    /// Where the relief patches meet plain ones (<see cref="MarkSeams"/>).
    /// </summary>
    readonly PatchSeams _seams = new();

    /// <summary>
    /// The nodes' sort keys (squared distance to the eye).
    /// </summary>
    double[] _nodeKeys = [];

    /// <summary>
    /// The pass state the patch states were made from, and the patch states made from it: filled, outline, prepass, late colour, late colour at
    /// equal depth.
    /// </summary>
    DrawState? _lastGlState, _lastPatchState, _lastWireState, _lastPrepassState, _lastLateState, _lastLateEqualState;

    /// <summary>
    /// The selected nodes' draws.
    /// </summary>
    PatchDraw[] _patchDraws = new PatchDraw[512];

    /// <summary>
    /// The patch pipelines by program and pass state.
    /// </summary>
    readonly List<PatchPipeline> _patchPipelines = [];

    /// <summary>
    /// Triangles of the selected nodes.
    /// </summary>
    long _patchTriangles;

    /// <summary>
    /// Pooled patch record jobs.
    /// </summary>
    readonly JobPool<PatchJob> _patchJobs = new();

    /// <summary>
    /// <see cref="DrawDepth"/> has set the frame's matrix for the meshes' depth.
    /// </summary>
    bool _depthReady;

    /// <summary>
    /// A view's matrix, eye, options and lighting, and the precise eye-relative view-projection when the caller has it (RenderOrigin).
    /// </summary>
    record struct Frame(Matrix4x4 ViewProjection, Vector3 Eye, WorldRenderOptions Options, WorldLighting Light, Matrix4x4? Relative = null);

    /// <summary>
    /// Levels of the quadtree.
    /// </summary>
    public int LevelCount => _quadtree.LevelCount;

    /// <summary>
    /// The finest level's grid spacing (world units).
    /// </summary>
    public double FinestSpacing => _quadtree.Spacing(0);

    /// <summary>
    /// Nodes drawn since <see cref="BeginFrame"/>.
    /// </summary>
    public int DrawnChunks { get; private set; }

    /// <summary>
    /// Triangles drawn since <see cref="BeginFrame"/>.
    /// </summary>
    public long DrawnTriangles { get; private set; }

    /// <summary>
    /// Terrain triangles the depth draws have drawn since the counter was last reset (by the caller).
    /// </summary>
    public long DepthTriangles { get; set; }

    /// <summary>
    /// The fog cull (set by the world frame around the main camera's draw only): nodes wholly hidden by the fog the eye is in are skipped.
    /// </summary>
    internal FogVolumes? FogCull { get; set; }

    /// <summary>
    /// The interior cut of the main view (docs/render-interior-cut.md; set by the world frame around its scene's terrain draws, null otherwise): the
    /// mask's depth range, read by the cut programs, which only the patches overlapping a drawn building take (a <c>discard</c> costs the early depth
    /// test).
    /// </summary>
    internal InteriorMaskRenderer? InteriorCut { get; set; }

    /// <summary>
    /// The blood on the ground the patches lay over their albedo (docs/game/blood-decals.md; null: none). The host records it before the scene.
    /// </summary>
    public TerrainDecalRenderer? Decals { get; set; }

    /// <summary>
    /// Updates the frame matrices used by <see cref="DrawMeshes"/> when terrain patches are skipped (for example while the surface is hidden around
    /// an underground view).
    /// </summary>
    internal void PrepareFrame(Matrix4x4 viewProjection, Vector3 eye, WorldRenderOptions options, WorldLighting light, Matrix4x4? relative = null) =>
        _frame = new Frame(viewProjection, eye, options, light, relative);

    /// <summary>
    /// Draws the terrain; nodes whose highest point is under <paramref name="cullBelow"/> are skipped (the reflection pass clips everything below the
    /// water). <paramref name="secondary"/>: the reflection's call, with its own quadtree for its own LOD distance.
    /// </summary>
    public void Draw(Matrix4x4 viewProjection, Vector3 eye, Vector4[] frustum, WorldRenderOptions options, WorldLighting light,
        float cullBelow = float.NegativeInfinity, bool secondary = false, bool defer = false, Matrix4x4? relative = null)
    {
        _programs.UseColour(GroundRelief.ParallaxActive, GroundRelief.Quality, Trails is not null, TerrainSimpleShading.Enabled,
            Rendering.Frame.LeanLighting.ModeFor(usesWetWorld: false));
        _current = secondary ? _spare : _quadtree;
        _current.SetRanges(options.TerrainLod);
        _frame = new Frame(viewProjection, eye, options, light, relative);
        var fog = FogCull;
        _current.Select(eye, _bounds,
            (min, max) => max.Y >= cullBelow && WorldCamera.Intersects(frustum, min, max) &&
            (fog is null || !fog.Hidden(min, max, FogVolumes.CullKind.Terrain)), _nodes);

        if (defer && !secondary)
        {
            _lateNear = NearRect(eye, viewProjection);
        }
        SortNearestFirst(eye);
        PreparePatches(_current);
        SplitInteriorCut(secondary ? null : InteriorCut);
        SplitRelief(secondary, options);
        if (_nodes.Count == 0) return;

        if (options.Wireframe != 2) RecordFilled(deferred: defer && !secondary && options.Wireframe == 0);
        if (options.Wireframe != 0) RecordWireframe();
    }

    /// <summary>
    /// The terrain colour of a <see cref="Draw"/> that was called with <c>defer</c> (its depth is in the buffer): the same patches and material with
    /// the depth test on and no depth write, so only the fragments the objects and foliage left uncovered are shaded (docs/render-terrain.md,
    /// "Terrain colour after the occluders"). Nothing between the two calls may select other patches (the shadows and the reflection draw before the
    /// scene).
    /// </summary>
    public void DrawDeferred()
    {
        if (!_latePending) return;

        _latePending = false;
        _lateResolve = false;
        _frame = _lateFrame;
        PrepareConstants(material: true, patches: true);
        RecordPatches(PatchColour, "terrain", PatchMode.Late, _plainCount);
        if (_reliefCount > 0)
            RecordPatches(_programs.PatchColourTess!, "terrain relief", PatchMode.Late, _reliefCount, _reliefDraws);
        // The cut patches' colour without the cut: their prepass discarded the cut fragments, so an equal depth test leaves them out early. The cut's
        // discard here turned the early depth test off, and the GPU drained between these draws (1.4 ms for 19 of them; docs/render-terrain.md
        // "Registers"). Both passes run the same vertex and tessellation stages (invariant positions): a kept fragment meets its own depth.
        if (_cutCount > 0)
            RecordPatches(PatchColour, "terrain interior cut", PatchMode.LateEqual, _cutCount, _cutDraws);
        if (_cutReliefCount > 0)
            RecordPatches(_programs.PatchColourTess!, "terrain relief interior cut", PatchMode.LateEqual, _cutReliefCount, _cutReliefDraws);
    }

    /// <summary>
    /// How much wider than the march's distance the near side's boxes are taken (units), and each box on every side: the displaced ground, the
    /// heights' rounding, the near side's extra unit.
    /// </summary>
    const float NearMargin = 8;

    /// <summary>
    /// The rectangle of the picture (NDC: x0, y0, x1, y1) that holds every patch pixel the ground march can reach, for the resolve's near side
    /// (<see cref="TerrainShaders.ResolvePart"/>); null when it reaches none. From the selected nodes' boxes (their square, their heights'
    /// range, <see cref="NearMargin"/> wider) that come within the march's distance of the eye: the whole picture when one of them crosses
    /// the eye's plane. Then only the rows whose rays go down steeply enough (<see cref="NearRows"/>): the box under a high eye crosses its
    /// plane, yet only the bottom of the picture looks at ground that near.
    /// </summary>
    Vector4? NearRect(Vector3 eye, in Matrix4x4 viewProjection)
    {
        float reach = GroundRelief.ParallaxDistance + NearMargin;

        // The eye's height over the highest ground within reach: a ray going down by angle a meets no ground nearer than that height / sin a.
        float over = eye.Y - (_bounds.Range(eye.X - reach, eye.Z - reach, 2 * reach).Max + NearMargin);
        if (over >= reach) return null;

        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        bool any = false, whole = false;
        foreach (var node in _nodes)
        {
            if (whole) break;
            var (low, high) = _bounds.Range(node.X0, node.Z0, node.Size);
            var min = new Vector3((float)node.X0 - NearMargin, low - NearMargin, (float)node.Z0 - NearMargin);
            var max = new Vector3((float)(node.X0 + node.Size) + NearMargin, high + NearMargin, (float)(node.Z0 + node.Size) + NearMargin);
            if (Vector3.DistanceSquared(Vector3.Clamp(eye, min, max), eye) >= reach * reach) continue;

            any = true;
            for (int k = 0; k < 8; k++)
            {
                var corner = new Vector3((k & 1) == 0 ? min.X : max.X, (k & 2) == 0 ? min.Y : max.Y, (k & 4) == 0 ? min.Z : max.Z);
                var clip = Vector4.Transform(new Vector4(corner, 1), viewProjection);
                if (!(clip.W > 1e-3f))
                {
                    // Across the eye's plane: no rectangle of its own, the rows below still bound it.
                    whole = true;
                    break;
                }
                float x = clip.X / clip.W, y = clip.Y / clip.W;
                (x0, y0, x1, y1) = (MathF.Min(x0, x), MathF.Min(y0, y), MathF.Max(x1, x), MathF.Max(y1, y));
            }
        }
        if (!any) return null;
        (x0, y0, x1, y1) = whole ? (-1, -1, 1, 1) : (MathF.Max(x0, -1), MathF.Max(y0, -1), MathF.Min(x1, 1), MathF.Min(y1, 1));
        if (over > 0 && NearRows(eye, viewProjection, over / reach) is var (bottom, top))
        {
            if (top < bottom) return null;
            (y0, y1) = (MathF.Max(y0, bottom), MathF.Min(y1, top));
        }
        return x1 > x0 && y1 > y0 ? new Vector4(x0, y0, x1, y1) : null;
    }

    /// <summary>
    /// The rows of the picture (NDC y, low to high; high under low: none) with a ray going down by at least the angle of sine
    /// <paramref name="sine"/>, a row and 2 % of the sine wider; null when the rows cannot be told (the matrix does not invert, or the camera
    /// rolls: then a row's steepest ray is not its middle one). Each row's ray from two points of its line, so what the matrix holds of the eye's
    /// place cancels.
    /// </summary>
    static (float Low, float High)? NearRows(Vector3 eye, in Matrix4x4 viewProjection, float sine)
    {
        if (!Matrix4x4.Invert(Matrix4x4.CreateTranslation(eye) * viewProjection, out var inverse)) return null;

        bool Ray(float x, float y, out Vector3 ray)
        {
            ray = default;
            var a = Vector4.Transform(new Vector4(x, y, 0.25f, 1), inverse);
            var b = Vector4.Transform(new Vector4(x, y, 0.75f, 1), inverse);
            if (!(MathF.Abs(a.W) > 1e-20f) || !(MathF.Abs(b.W) > 1e-20f)) return false;
            Vector3 pa = new Vector3(a.X, a.Y, a.Z) / a.W, pb = new Vector3(b.X, b.Y, b.Z) / b.W, along = pb - pa;
            float length = along.Length();
            if (!(length > 1e-9f) || !float.IsFinite(length)) return false;
            ray = Vector3.Dot(along, pa + pb) < 0 ? -along / length : along / length;
            return true;
        }

        // No roll: the rays at a row's two ends go down alike, so its middle one, the shortest, goes down the most.
        if (!Ray(-1, 0, out var left) || !Ray(1, 0, out var right) || MathF.Abs(left.Y - right.Y) > 1e-3f) return null;

        const int rows = 256;
        float low = float.MaxValue, high = float.MinValue, step = 2f / rows;
        for (int i = 0; i <= rows; i++)
        {
            float y = -1 + i * step;
            if (!Ray(0, y, out var ray)) return null;
            if (-ray.Y < sine * 0.98f) continue;
            (low, high) = (MathF.Min(low, y - step), MathF.Max(high, y + step));
        }
        return (low, high);
    }

    /// <summary>
    /// <see cref="NearRect"/> of the deferred <see cref="Draw"/> the resolve finishes.
    /// </summary>
    Vector4? _lateNear;

    /// <summary>
    /// The terrain colour of a deferred <see cref="Draw"/> that wrote the resolve's inputs (<see cref="ResolveInputs"/>), over the picture: one
    /// triangle into <paramref name="targets"/> (the scene's colour targets, no depth), outside any pass. Each pixel that still shows a patch (its
    /// depth is the prepass's) is shaded once: the patches' triangles are not drawn again, and no pixel is shaded for a neighbour's derivatives
    /// (docs/render-terrain.md "Resolved colour").
    /// </summary>
    public void Resolve(PassTargets targets)
    {
        if (!ResolvePending) return;

        (_latePending, _lateResolve) = (false, false);
        _frame = _lateFrame;
        PrepareConstants(material: true, patches: true);
        _constants.CliffExtra.W = _feedback.NextSeed();

        // With the march in the program, the pixels it cannot reach are shaded by a program without it (ResolvePart), first; then the others by
        // the full one, within the picture's rectangle that holds them (none: not drawn).
        // Not where the near side's rectangle is most of the picture: the far side's pass would mostly find pixels to leave (measured: 0.06 to
        // 0.08 ms more than the one program in close views).
        bool split = TerrainResolveSplit.Enabled && _programs.ColourKey.March
            && !(_lateNear is { } most && (most.Z - most.X) * (most.W - most.Y) > 0.6f * 4);
        ReadOnlySpan<TerrainShaders.ResolvePart> parts = !split ? [TerrainShaders.ResolvePart.Whole]
            : _lateNear is null ? [TerrainShaders.ResolvePart.Far]
            : [TerrainShaders.ResolvePart.Far, TerrainShaders.ResolvePart.Near];
        var whole = new PixelRect(0, 0, (uint)targets.Width, (uint)targets.Height);
        PixelRect? marched = !_programs.ColourKey.March ? null : split ? NearScissor(targets) : whole;

        var cmd = _gpu.BeginNative("terrain resolve");
        cmd.Order();   // the scene's passes wrote the depth and the targets
        _feedback.RecordClear(cmd);
        var view = View();
        var binding = _nativeFrame.Prepare(in view);
        var constants = PrepareConstantsBinding();

        // The relief pass marches the pixels the marching part shades, into its own targets, before that part reads them.
        bool depthOnly = ResolveInputs is { DepthOnly: true };
        bool relief = ReliefTargets is { } reliefTargets && marched is { } reliefRect
            && RecordReliefPass(cmd, reliefTargets, reliefRect, in binding, constants, depthOnly);

        _gpu.MarkStep(cmd, "terrain resolve, shading");
        cmd.BeginRendering(targets.Rendering);
        var state = DrawState.SceneDepth(targets.Formats, DrawState.Rgb) with { DepthTest = false, DepthWrite = false, Cull = CullMode.None };
        state.Record(cmd, targets);
        PrepareResolveParts(state, targets.Formats, depthOnly);
        cmd.SetViewport(new PixelViewport(0, 0, targets.Width, targets.Height));
        foreach (var part in parts)
        {
            var scissor = part == TerrainShaders.ResolvePart.Near ? marched : whole;
            if (scissor is not { } rect) continue;

            cmd.SetScissor(rect);
            var p = _programs.ResolveProgram(NormalMapsOn, part, reliefRead: relief && part != TerrainShaders.ResolvePart.Far,
                puddles: _puddlesWanted, depthOnly: depthOnly);
            DrawOverPicture(cmd, p, state, targets.Formats, in binding, constants, "terrain resolve");
        }
        cmd.EndRendering();
        cmd.Order();
        _feedback.RecordCopy(cmd);
        _gpu.EndNative(cmd);
    }

    /// <summary>
    /// The near side's rectangle of the split (<see cref="NearRect"/>) in <paramref name="targets"/>' pixels, four pixels wider, as the picture's passes
    /// take NDC (LampShadowPass.PlanAreas); null when the march reaches no pixel. Its rows counted from the top on targets whose row 0 is the top
    /// (Metal: <see cref="IGpuContext.RenderTargetsBottomUp"/> false), where the rectangle from the bottom left the near ground undrawn in a zoomed-out view.
    /// </summary>
    PixelRect? NearScissor(PassTargets targets)
    {
        if (_lateNear is not { } near) return null;

        var rect = PixelRect.OfClip(near, targets.Width, targets.Height, _gpu.RenderTargetsBottomUp, pad: 4);
        return rect.Width == 0 || rect.Height == 0 ? null : rect;
    }

    /// <summary>
    /// The relief pass (docs/render-terrain.md "Relief pass"): the ground march of the pixels in <paramref name="rect"/> into
    /// <paramref name="reliefTargets"/>, in a rendering of its own on <paramref name="cmd"/>; the resolve's programs built to read it then leave
    /// the march out. Returns true (it ran).
    /// </summary>
    bool RecordReliefPass(IGpuCommandList cmd, PassTargets reliefTargets, PixelRect rect, in FrameBinding binding,
        (GpuSet Set, uint Offset) constants, bool depthOnly)
    {
        var state = DrawState.For(reliefTargets.Formats, false);
        _gpu.MarkStep(cmd, "terrain relief pass");
        cmd.BeginLabel("terrain relief pass");   // its own encoder's name in a GPU trace
        cmd.BeginRendering(reliefTargets.Rendering);
        state.Record(cmd, reliefTargets);
        cmd.SetScissor(rect);
        DrawOverPicture(cmd, _programs.ReliefProgram(depthOnly), state, reliefTargets.Formats, in binding, constants, "terrain relief pass");
        cmd.EndRendering();
        cmd.EndLabel();
        cmd.Order();   // the resolve reads what the pass wrote

        return true;
    }

    /// <summary>
    /// Makes the programs and pipelines of every part the resolve can shade with the colour set in use, not only this view's: which parts a frame
    /// draws follows the camera's pitch and zoom (<see cref="Resolve"/>), and each one made the first time a turn needed it held that frame for
    /// seconds with a cold driver cache (#1857). The first resolve, under the loading screen, makes them all (both dry and wet-puddle variants while
    /// <see cref="_wetWorldEnabled"/> is on so rain starting never creates pipelines mid-gameplay).
    /// </summary>
    void PrepareResolveParts(DrawState state, AttachmentFormats formats, bool depthOnly)
    {
        bool march = _programs.ColourKey.March;
        bool reliefRead = march && ReliefTargets is not null;
        _programs.PrecompileResolve(NormalMapsOn, ReliefTargets is not null, _wetWorldEnabled, depthOnly);

        // The relief pass runs before any part that marches.
        if (march && ReliefTargets is { } relief)
            ResolvePipeline(_programs.ReliefProgram(depthOnly), DrawState.For(relief.Formats, false), relief.Formats, "terrain relief pass");

        PrepareResolveForPuddles(state, formats, march, reliefRead, puddles: false, depthOnly);
        if (_wetWorldEnabled) PrepareResolveForPuddles(state, formats, march, reliefRead, puddles: true, depthOnly);
    }

    /// <summary>
    /// Builds the fullscreen resolve pipelines (Whole, and Far/Near when split) for one <paramref name="puddles"/> specialization.
    /// </summary>
    void PrepareResolveForPuddles(DrawState state, AttachmentFormats formats, bool march, bool reliefRead, bool puddles, bool depthOnly)
    {
        ResolvePipeline(_programs.ResolveProgram(NormalMapsOn, TerrainShaders.ResolvePart.Whole, reliefRead, puddles, depthOnly), state, formats,
            "terrain resolve");
        if (!march || !TerrainResolveSplit.Enabled) return;

        ResolvePipeline(_programs.ResolveProgram(NormalMapsOn, TerrainShaders.ResolvePart.Far, puddles: puddles, depthOnly: depthOnly), state, formats,
            "terrain resolve");
        ResolvePipeline(_programs.ResolveProgram(NormalMapsOn, TerrainShaders.ResolvePart.Near, reliefRead, puddles, depthOnly), state, formats,
            "terrain resolve");
    }

    /// <summary>
    /// One triangle over the picture with <paramref name="p"/>, bound to the frame and the terrain's constants.
    /// </summary>
    void DrawOverPicture(IGpuCommandList cmd, TerrainProgram p, DrawState state, AttachmentFormats formats, in FrameBinding binding,
        (GpuSet Set, uint Offset) constants, string name)
    {
        cmd.BindPipeline(ResolvePipeline(p, state, formats, name));
        NativeFrame.Record(cmd, p.P, in binding);
        cmd.BindSets(p.P, TerrainShaders.ConstantsSet, new ReadOnlySpan<GpuSet>(in constants.Set), new ReadOnlySpan<uint>(in constants.Offset));
        cmd.Draw(3, 1);
    }

    /// <summary>
    /// The pipeline of a program drawn over the picture (<see cref="DrawOverPicture"/>) for <paramref name="formats"/>, made the first time.
    /// </summary>
    GpuPipeline ResolvePipeline(TerrainProgram p, DrawState state, AttachmentFormats formats, string name)
    {
        if (_resolvePipelines.TryGetValue((p.P, formats), out var pipeline)) return pipeline;

        var desc = state.Pipeline(p.P, new VertexLayout(), PrimitiveType.Triangles, formats, name);
        return _resolvePipelines[(p.P, formats)] = _gpu.Pipelines.Get(desc);
    }

    /// <summary>
    /// Draws the terrain's depth for a shadow cascade (<see cref="ShadowShaders.DepthFragment"/>, the caster bias): the main tree's patches chosen by
    /// the camera's <paramref name="eye"/> (so the casters' detail matches what the picture shows), culled by
    /// <paramref name="frustum"/>. Sets the frame's matrix for <see cref="DrawMeshes"/> with <c>depth</c>. <paramref name="coarseTexel"/>: the texel
    /// of a far cascade (world units; 0: not coarsened), which keeps the nodes from being split finer than <see cref="ShadowLod.TerrainFloorLevel"/>.
    /// </summary>
    public void DrawDepth(Matrix4x4 viewProjection, Vector3 eye, Vector4[] frustum, WorldRenderOptions options, float coarseTexel = 0)
    {
        _depthReady = true;
        _quadtree.SetRanges(options.TerrainLod);
        _frame = new Frame(viewProjection, eye, options, _frame.Light);
        _quadtree.FloorLevel = ShadowLod.TerrainFloorLevel(coarseTexel, _quadtree.Spacing(0), TerrainLod.Roughness, _quadtree.LevelCount);
        try
        {
            _quadtree.Select(eye, _bounds, (min, max) => WorldCamera.Intersects(frustum, min, max), _nodes);
        }
        finally
        {
            _quadtree.FloorLevel = 0;
        }
        PreparePatches(_quadtree);
        if (_nodes.Count > 0)
        {
            PrepareConstants(material: false, patches: true);
            RecordPatches(_programs.PatchDepth, "terrain depth");
            DepthTriangles += _patchTriangles;
        }
    }

    /// <summary>
    /// The filled patches of a <see cref="Draw"/>: their depth only when <paramref name="deferred"/> (the colour follows in
    /// <see cref="DrawDeferred"/>), else their colour; counted in <see cref="DrawnChunks"/> and <see cref="DrawnTriangles"/>.
    /// </summary>
    void RecordFilled(bool deferred)
    {
        PrepareConstants(material: true, patches: true);
        if (deferred) RecordPrepass();
        else RecordSolid();

        DrawnChunks += _nodes.Count;
        DrawnTriangles += _patchTriangles;
    }

    /// <summary>
    /// Depth only now, the colour after the objects and foliage (DrawDeferred): the colour program then runs only where the terrain is what is seen.
    /// </summary>
    void RecordPrepass()
    {
        // With the resolve's inputs (ResolveInputs) the pass also writes them, into the colour target the frame opened for it.
        bool resolve = ResolveInputs is not null;
        bool depthOnly = ResolveInputs is { DepthOnly: true };
        var p = _programs;
        var mode = resolve ? PatchMode.PrepassResolve : PatchMode.Prepass;
        var plainResolve = depthOnly ? p.PatchPrepassResolveDepth : p.PatchPrepassResolve;
        var cutResolve = depthOnly ? p.PatchPrepassResolveDepthCut : p.PatchPrepassResolveCut;

        RecordPatches(resolve ? plainResolve : p.PatchPrepass, "terrain prepass", mode, _plainCount);
        if (_reliefCount > 0)
            RecordPatches((resolve ? p.PatchPrepassResolveTess : p.PatchPrepassTess)!, "terrain relief prepass", mode, _reliefCount, _reliefDraws);
        RecordPatches(resolve ? cutResolve : p.PatchPrepassCut, "terrain prepass interior cut", mode, _cutCount, _cutDraws);
        if (_cutReliefCount > 0)
        {
            var cutRelief = (resolve ? p.PatchPrepassResolveCutTess : p.PatchPrepassCutTess)!;
            RecordPatches(cutRelief, "terrain relief prepass interior cut", mode, _cutReliefCount, _cutReliefDraws);
        }

        (_latePending, _lateFrame, _lateResolve) = (true, _frame, resolve);
    }

    /// <summary>
    /// The patches' colour, depth written.
    /// </summary>
    void RecordSolid()
    {
        RecordPatches(PatchColour, "terrain", PatchMode.Solid, _plainCount);
        if (_reliefCount > 0)
            RecordPatches(_programs.PatchColourTess!, "terrain relief", PatchMode.Solid, _reliefCount, _reliefDraws);
        if (_cutCount > 0)
            RecordPatches(PatchColourCut, "terrain interior cut", PatchMode.Solid, _cutCount, _cutDraws);
        if (_cutReliefCount > 0)
            RecordPatches(_programs.PatchColourCutTess!, "terrain relief interior cut", PatchMode.Solid, _cutReliefCount, _cutReliefDraws);
    }

    /// <summary>
    /// The debug outline (Wireframe 1 and 2): the same patches as lines in a dark grey, pulled towards the eye as GL's polygon offset (-1, -1) did.
    /// </summary>
    void RecordWireframe()
    {
        PrepareConstants(material: true, patches: true);
        _constants.Wireframe = 1;
        RecordPatches(PatchColour, "terrain wireframe", PatchMode.Wireframe, _plainCount);
        RecordPatches(PatchColour, "terrain wireframe", PatchMode.Wireframe, _cutCount, _cutDraws);
    }

    /// <summary>
    /// The ground trails the patches read (docs/render-terrain.md "Ground trails"; null: none, and the colour programs carry none of their code).
    /// Set before the scene.
    /// </summary>
    public TerrainTrailRenderer? Trails { get; set; }

    /// <summary>
    /// Moves the patches whose square overlaps a building of <paramref name="cut"/>'s (when it drew any) out of <see cref="_patchDraws"/> into
    /// <see cref="_cutDraws"/>, both kept nearest first: <see cref="_plainCount"/> and <see cref="_cutCount"/>.
    /// </summary>
    void SplitInteriorCut(InteriorMaskRenderer? cut)
    {
        int n = _nodes.Count;
        (_plainCount, _cutCount) = (n, 0);
        if (cut is not { Active: true }) return;
        _cutMask = cut.Index;
        var boxes = cut.Boxes;
        int kept = 0;
        for (int i = 0; i < n; i++)
        {
            var d = _patchDraws[i];
            float x0 = d.Push.Node.X, z0 = d.Push.Node.Y, s = d.Push.Node.Z;
            bool overlaps = false;
            for (int b = 0; b < boxes.Count; b++)
            {
                var (min, max) = boxes[b];
                if (x0 <= max.X && x0 + s >= min.X && z0 <= max.Y && z0 + s >= min.Y)
                {
                    overlaps = true;
                    break;
                }
            }
            if (!overlaps)
            {
                _patchDraws[kept++] = d;
                continue;
            }
            if (_cutCount == _cutDraws.Length) Array.Resize(ref _cutDraws, _cutDraws.Length * 2);
            _cutDraws[_cutCount++] = d;
        }
        _plainCount = kept;
    }

    /// <summary>
    /// Moves the plain and the cut patches whose square comes within <see cref="GroundRelief.TessellatedRadius"/> of the eye (horizontally) into
    /// <see cref="_reliefDraws"/> and <see cref="_cutReliefDraws"/>, drawn by the tessellated programs: the main view only, with the displacement on.
    /// When steep cliffside relief is active, steeper patches beyond <see cref="GroundRelief.TessellatedRadius"/> and within
    /// <see cref="GroundRelief.CliffDisplaceDistance"/> are promoted too; flat valley patches stay plain.
    /// </summary>
    void SplitRelief(bool secondary, WorldRenderOptions options)
    {
        (_reliefCount, _cutReliefCount) = (0, 0);
        if (secondary || _programs.PatchColourTess is null || !GroundRelief.DisplaceActive || options.Wireframe != 0
            || !options.Textures || _textures is not { HasBiomes: true })
            return;
        float r2 = GroundRelief.TessellatedRadius * GroundRelief.TessellatedRadius;
        _plainCount = SplitNear(_patchDraws, _plainCount, ref _reliefDraws, ref _reliefCount, _frame.Eye, r2);
        _cutCount = SplitNear(_cutDraws, _cutCount, ref _cutReliefDraws, ref _cutReliefCount, _frame.Eye, r2);

        bool cliffActive = GroundRelief.DisplaceActive && (GroundRelief.CliffDisplaceDepth > 0 || GroundRelief.CliffRidgeRefinePixels > 0)
            && GroundRelief.CliffDisplaceDistance > 0;
        if (!cliffActive) return;

        PromoteSteep(r2);
        MarkSeams();
    }

    /// <summary>
    /// Moves the steep plain and cut patches within <see cref="GroundRelief.CliffDisplaceDistance"/> (beyond the near ones' squared radius
    /// <paramref name="r2"/>) onto the tessellated path (<see cref="SplitSteep"/>).
    /// </summary>
    void PromoteSteep(float r2)
    {
        float cliffRadius = GroundRelief.CliffDisplaceDistance + 10;
        float cliffR2 = cliffRadius * cliffRadius;
        if (cliffR2 <= r2) return;

        float minRatio = MathF.Max(GroundRelief.CliffPatchRatio, 0);
        _plainCount = SplitSteep(_patchDraws, _plainCount, ref _reliefDraws, ref _reliefCount, _frame.Eye, cliffR2, minRatio);
        _cutCount = SplitSteep(_cutDraws, _cutCount, ref _cutReliefDraws, ref _cutReliefCount, _frame.Eye, cliffR2, minRatio);
    }

    /// <summary>
    /// Gives each tessellated patch the sides where it meets a plain one (<see cref="PatchSeams"/>), where the steep cliffside relief fades out so
    /// the two meet without a crack.
    /// </summary>
    void MarkSeams()
    {
        _seams.Clear();
        for (int i = 0; i < _plainCount; i++) _seams.AddPlain(_patchDraws[i].Push.Node, _patchDraws[i].Part);
        for (int i = 0; i < _cutCount; i++) _seams.AddPlain(_cutDraws[i].Push.Node, _cutDraws[i].Part);

        for (int i = 0; i < _reliefCount; i++) _reliefDraws[i].Push.Edges = _seams.Encode(_reliefDraws[i].Push.Node, _reliefDraws[i].Part);
        for (int i = 0; i < _cutReliefCount; i++)
            _cutReliefDraws[i].Push.Edges = _seams.Encode(_cutReliefDraws[i].Push.Node, _cutReliefDraws[i].Part);
    }

    /// <summary>
    /// Moves the draws of <paramref name="draws"/>[..<paramref name="count"/>] whose square lies within sqrt(<paramref name="r2"/>) of the eye
    /// (horizontally) and whose precomputed vertical span is at least <paramref name="minRatio"/> of its side into <paramref name="near"/>; returns
    /// how many stay.
    /// </summary>
    int SplitSteep(PatchDraw[] draws, int count, ref PatchDraw[] near, ref int nearCount, Vector3 eye, float r2, float minRatio)
    {
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            var d = draws[i];
            if (!IsNearSteep(d.Push.Node, eye, r2, minRatio))
            {
                draws[kept++] = d;
                continue;
            }

            if (nearCount == near.Length) Array.Resize(ref near, near.Length * 2);
            near[nearCount++] = d;
        }

        return kept;
    }

    /// <summary>
    /// Whether the patch square <paramref name="node"/> (x, z, side) lies within sqrt(<paramref name="r2"/>) of <paramref name="eye"/> horizontally
    /// and its precomputed vertical span is at least <paramref name="minRatio"/> of its side.
    /// </summary>
    bool IsNearSteep(Vector4 node, Vector3 eye, float r2, float minRatio)
    {
        float x0 = node.X;
        float z0 = node.Y;
        float s = node.Z;
        float dx = MathF.Max(MathF.Max(x0 - eye.X, eye.X - (x0 + s)), 0);
        float dz = MathF.Max(MathF.Max(z0 - eye.Z, eye.Z - (z0 + s)), 0);
        if (dx * dx + dz * dz > r2) return false;

        var (low, high) = _bounds.Range(x0, z0, s);
        return high - low >= s * minRatio;
    }

    /// <summary>
    /// Moves the draws of <paramref name="draws"/>[..<paramref name="count"/>] whose square lies within sqrt(<paramref name="r2"/>) of the eye
    /// (horizontally) to <paramref name="near"/>, both kept in order; returns how many stay.
    /// </summary>
    static int SplitNear(PatchDraw[] draws, int count, ref PatchDraw[] near, ref int nearCount, Vector3 eye, float r2)
    {
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            var d = draws[i];
            float x0 = d.Push.Node.X, z0 = d.Push.Node.Y, s = d.Push.Node.Z;
            float dx = MathF.Max(MathF.Max(x0 - eye.X, eye.X - (x0 + s)), 0), dz = MathF.Max(MathF.Max(z0 - eye.Z, eye.Z - (z0 + s)), 0);
            if (dx * dx + dz * dz > r2)
            {
                draws[kept++] = d;
                continue;
            }
            if (nearCount == near.Length) Array.Resize(ref near, near.Length * 2);
            near[nearCount++] = d;
        }
        return kept;
    }

    /// <summary>
    /// Orders <see cref="_nodes"/> nearest first (by the horizontal distance from the eye to the patch's square), so nearer hills fill the depth
    /// buffer before the land behind them is shaded: the material's pixels behind a hill fail the early depth test. Patches do not overlap, so the
    /// picture does not depend on the order (docs/formats/terrain.md, "In the viewer").
    /// </summary>
    void SortNearestFirst(Vector3 eye)
    {
        int n = _nodes.Count;
        if (_nodeKeys.Length < n) _nodeKeys = new double[Math.Max(n, _nodeKeys.Length * 2)];
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_nodes);
        for (int i = 0; i < n; i++)
        {
            var node = span[i];
            // A quadrant node draws one quarter of its square (TerrainQuadtree.Select).
            double s = node.Quadrant < 0 ? node.Size : node.Size / 2;
            double x0 = node.X0 + (node.Quadrant < 0 ? 0 : (node.Quadrant & 1) * s), z0 = node.Z0 +
                (node.Quadrant < 0 ? 0 : (node.Quadrant >> 1) * s);
            double dx = Math.Max(Math.Max(x0 - eye.X, eye.X - (x0 + s)), 0), dz = Math.Max(Math.Max(z0 - eye.Z, eye.Z - (z0 + s)), 0);
            _nodeKeys[i] = dx * dx + dz * dz;
        }
        _nodeKeys.AsSpan(0, n).Sort(span);
    }

    /// <summary>
    /// How <see cref="RecordPatches"/> draws: filled (colour or depth), or the debug outline.
    /// </summary>
    enum PatchMode
    {
        /// <summary>
        /// Filled, with colour (or depth for the casters).
        /// </summary>
        Solid,

        /// <summary>
        /// The debug outline: lines, biased toward the viewer.
        /// </summary>
        Wireframe,

        /// <summary>
        /// Depth only, before the occluders (the deferred colour's prepass).
        /// </summary>
        Prepass,

        /// <summary>
        /// The prepass that also writes the resolve's inputs (<see cref="ResolveInputs"/>) into its colour target.
        /// </summary>
        PrepassResolve,

        /// <summary>
        /// The colour after the occluders: depth tested, not written.
        /// </summary>
        Late,

        /// <summary>
        /// The late colour where the prepass's own depth stayed (equal depth): the cut patches without the cut.
        /// </summary>
        LateEqual
    }

    /// <summary>
    /// The state the patches draw with: the pass's (its targets' depth test, write and compare, blending, colour mask, depth clamp, bias, as GL has
    /// them for the host) with the terrain's own culling: back faces, counter-clockwise front (what the GL version set before every draw). The
    /// outline draws lines with a depth bias of (-1, -1). Kept per input state (records compare by value: no allocation in the steady state).
    /// </summary>
    DrawState PatchState(DrawState pass, PatchMode mode)
    {
        if (_lastGlState is null || pass != _lastGlState)
        {
            _lastGlState = pass;
            _lastPatchState = pass with { Cull = CullMode.Back, Front = FrontFaceDirection.Ccw };
            var (biasConstant, biasSlope) = DepthConvention.TowardViewer(1);   // GL's PolygonOffset(-1, -1), in the scene's convention
            _lastWireState = _lastPatchState with
            {
                Polygon = PolygonKind.Line, BiasEnable = true, BiasConstant = biasConstant, BiasSlope = biasSlope,
            };
            _lastPrepassState = _lastPatchState with { ColourMask = 0 };   // depth only
            _lastLateState = _lastPatchState with { DepthWrite = false };   // the prepass wrote it; equal depths pass (less-or-equal)
            _lastLateEqualState = _lastLateState with { Compare = DepthFunction.Equal };   // only where the prepass's own depth stayed
        }
        return mode switch
        {
            PatchMode.Wireframe => _lastWireState!,
            PatchMode.Prepass => _lastPrepassState!,
            PatchMode.PrepassResolve => _lastPatchState! with { ColourMask = DrawState.Rgba },   // the resolve's inputs: every channel
            PatchMode.Late => _lastLateState!,
            PatchMode.LateEqual => _lastLateEqualState!,
            _ => _lastPatchState!,
        };
    }

    /// <summary>
    /// One selected node as its draw needs it (Prepare fills the list, Record walks it): the push constants (<c>uNode</c>,
    /// <c>uMorph</c>) and the index range (<c>Quadrant + 1</c>).
    /// </summary>
    struct PatchDraw
    {
        /// <summary>
        /// The node's push constants.
        /// </summary>
        public TerrainPush Push;

        /// <summary>
        /// The index range: 0 the whole grid, 1..4 a quarter.
        /// </summary>
        public int Part;
    }

    /// <summary>
    /// A patch program resolved for one pass state: the pipeline, the grid's vertex buffer and its index buffer.
    /// </summary>
    sealed class PatchPipeline
    {
        /// <summary>
        /// The segment state the pipeline was made for.
        /// </summary>
        public SegmentPipeline Segment;

        /// <summary>
        /// The pipeline.
        /// </summary>
        public GpuPipeline Pipeline = default;

        /// <summary>
        /// The grid's vertex buffer.
        /// </summary>
        public GpuBufferBinding Vertex;

        /// <summary>
        /// The grid's index buffer.
        /// </summary>
        public GpuBufferBinding Elements;
    }

    /// <summary>
    /// Fills <see cref="_patchDraws"/> from <see cref="_nodes"/> (the tree's morph ranges, the index range per node) and counts them.
    /// </summary>
    void PreparePatches(TerrainQuadtree tree)
    {
        int n = _nodes.Count;
        if (_patchDraws.Length < n) _patchDraws = new PatchDraw[Math.Max(n, _patchDraws.Length * 2)];
        long triangles = 0;
        for (int i = 0; i < n; i++)
        {
            var node = _nodes[i];
            float start = tree.MorphStart[node.Level], end = tree.MorphEnd[node.Level];
            int part = node.Quadrant + 1;
            _patchDraws[i] = new PatchDraw
            {
                Push = new TerrainPush
                {
                    Node = new Vector4((float)node.X0, (float)node.Z0, (float)node.Size, GridCells),
                    Morph = new Vector2(start == float.MaxValue ? 1e31f : start, end == float.MaxValue ? 2e31f : end),
                },
                Part = part,
            };
            triangles += _indexCounts[part] / 3;
        }
        _patchTriangles = triangles;
    }

    /// <summary>
    /// Records <see cref="_patchDraws"/> into one native segment of the pass being drawn into (<see cref="PatchState"/>: back faces culled): the
    /// dynamic state, the sets, the pipeline, the grid's vertex and index buffers once; per node its push constants and the draw of its index range.
    /// </summary>
    void RecordPatches(TerrainProgram p, string label, PatchMode mode = PatchMode.Solid, int count = -1, PatchDraw[]? draws = null)
    {
        if (count < 0) count = _nodes.Count;

        // A close view can start entirely on relief patches. Warm both plain and interior-cut prepasses before a zoom first needs them.
        if (count == 0 && mode is not (PatchMode.Prepass or PatchMode.PrepassResolve)) return;

        // Prepare (wave 4, docs/renderer-native.md 6.2): the pass's targets and state now, the pipeline, the sets, the draws, into a job.
        var targets = _gpu.CurrentTargets();
        var state = PatchState(_gpu.CurrentState(), mode);
        if (p.P.Tessellated) state = state with { Cull = CullMode.None };   // the raised triangles' winding is not checked: draw both sides
        var r = ResolvePatches(p, state, targets, label);
        if (count == 0) return;

        draws ??= _patchDraws;
        var job = _patchJobs.Rent();
        job.Owner = this;
        (job.Targets, job.State, job.Program, job.Pipeline, job.Vertex, job.Elements) = (targets, state, p.P, r.Pipeline, r.Vertex, r.Elements);
        job.Stages = GpuStage.Graphics;
        var view = View();
        job.Frame = _nativeFrame.Prepare(in view);
        (job.ConstantSet, job.ConstantOffset) = PrepareConstantsBinding();
        if (job.Draws.Length < count) job.Draws = new PatchDraw[Math.Max(count, job.Draws.Length * 2)];
        draws.AsSpan(0, count).CopyTo(job.Draws);
        job.Count = count;
        _gpu.Record(label, job);
    }

    /// <summary>
    /// The patches of one view as prepared (<see cref="RecordPatches"/>): recorded on any thread, the same commands as before wave 4.
    /// </summary>
    sealed class PatchJob : RecordJob
    {
        /// <summary>
        /// The renderer whose index ranges the draws use.
        /// </summary>
        public TerrainRenderer Owner = null!;

        /// <summary>
        /// The pass's targets.
        /// </summary>
        public PassTargets Targets = null!;

        /// <summary>
        /// The patch state.
        /// </summary>
        public DrawState State = null!;

        /// <summary>
        /// The program.
        /// </summary>
        public GpuProgram Program = default;

        /// <summary>
        /// Its pipeline.
        /// </summary>
        public GpuPipeline Pipeline = default;

        /// <summary>
        /// The grid's vertex and index buffers.
        /// </summary>
        public GpuBufferBinding Vertex, Elements;

        /// <summary>
        /// The view's frame binding.
        /// </summary>
        public FrameBinding Frame;

        /// <summary>
        /// The terrain constants set.
        /// </summary>
        public GpuSet ConstantSet;

        /// <summary>
        /// Its offset in the frame's buffer.
        /// </summary>
        public uint ConstantOffset;

        /// <summary>
        /// The program's push range: a push names every stage of it.
        /// </summary>
        public GpuStage Stages;

        /// <summary>
        /// The draws (grown as needed).
        /// </summary>
        public PatchDraw[] Draws = new PatchDraw[256];

        /// <summary>
        /// The draws in <see cref="Draws"/>.
        /// </summary>
        public int Count;
        /// <inheritdoc/>
        public override int Size => Count;

        public override void Record(IGpuCommandList cmd)
        {
            State.Record(cmd, Targets);
            NativeFrame.Record(cmd, Program, in Frame);
            uint offset = ConstantOffset;
            cmd.BindSets(Program, TerrainShaders.ConstantsSet, new ReadOnlySpan<GpuSet>(in ConstantSet), new ReadOnlySpan<uint>(in offset));
            cmd.BindPipeline(Pipeline);
            cmd.BindVertexBuffers(0, new ReadOnlySpan<GpuBufferBinding>(in Vertex));
            cmd.BindIndexBuffer(Elements, IndexKind.U32);
            var (counts, firsts) = (Owner._indexCounts, Owner._firstIndices);
            for (int i = 0; i < Count; i++)
            {
                ref readonly var d = ref Draws[i];
                cmd.PushConstants(Program, Stages, in d.Push);
                cmd.DrawIndexed((uint)counts[d.Part], 1, (uint)firsts[d.Part]);
            }
        }

        public override void Release() => Owner._patchJobs.Return(this);
    }

    /// <summary>
    /// The pipeline and bindings for <paramref name="p"/> in this pass state, kept while the state stays the same (the reflection's multisampled
    /// target alternates with the scene's: a few entries). The grid is the terrain's own vertex and index buffer.
    /// </summary>
    PatchPipeline ResolvePatches(TerrainProgram p, DrawState state, PassTargets targets, string label)
    {
        var segment = new SegmentPipeline(p.P, targets.Formats, state.Blend, state.ColourMask, state.Polygon, state.AlphaToCoverage,
            state.DepthClamp);
        foreach (var e in _patchPipelines)
            if (e.Segment == segment) return e;
        if (_patchPipelines.Count >= 16) _patchPipelines.Clear();
        Span<LegacyProgram.Attribute?> attributes = stackalloc LegacyProgram.Attribute?[16];
        attributes[0] = _gridVertex;
        Span<GpuBufferBinding> vertex = stackalloc GpuBufferBinding[1];
        p.Buffers(attributes, vertex);
        var entry = new PatchPipeline
        {
            Segment = segment,
            Pipeline = _gpu.Pipelines.Get(state.Pipeline(p.P, p.VertexLayout(attributes),
                p.P.Tessellated ? PrimitiveType.PatchList : PrimitiveType.Triangles, targets.Formats, label)),
            Vertex = vertex[0],
            Elements = _gridElements,
        };
        _patchPipelines.Add(entry);
        return entry;
    }

    #endregion

    #region Material and constants

    /// <summary>
    /// The terrain set (set 2): this segment's <see cref="TerrainConstants"/> in the frame's constants, bound with a dynamic offset into a set made
    /// once per constants chunk (<see cref="LegacyProgram"/>'s pattern for its default blocks). The constants being prepared, and the last
    /// ones written.
    /// </summary>
    TerrainConstants _constants, _written;

    /// <summary>
    /// The frame the last constants were written in (-1: none); equal constants within a frame reuse their slice.
    /// </summary>
    long _writtenFrame = -1;

    /// <summary>
    /// The slice the last constants went into.
    /// </summary>
    Transient _constantsSlice;

    /// <summary>
    /// The terrain set per constants chunk, by the chunk's buffer index.
    /// </summary>
    readonly Dictionary<ulong, GpuSet> _constantSets = [];

    /// <summary>
    /// The chunk of <see cref="_lastSet"/>.
    /// </summary>
    ulong _lastSetKey;

    /// <summary>
    /// The set of the last chunk bound.
    /// </summary>
    GpuSet _lastSet;

    /// <summary>
    /// The last <c>uRegion</c> the textures gave: without textures it keeps this value, as a GL program's uniform did.
    /// </summary>
    Vector4 _lastRegion;

    /// <summary>
    /// The last <c>uCellGrid</c>, kept the same way.
    /// </summary>
    Vector2 _lastCellGrid;

    /// <summary>
    /// The layered material baked round the eye (docs/render-terrain.md "Material cache").
    /// </summary>
    readonly MaterialCache _materialCache;
    (int X, int Z) _originSeen;

    /// <summary>
    /// The world rectangles whose drawn ground paint or biomes changed, taken from the textures for the material cache (reused).
    /// </summary>
    readonly List<Vector4> _painted = [];

    /// <summary>
    /// The sun's direction of the frame being drawn (the relief cache bakes its shade for it).
    /// </summary>
    internal Vector3 SunDirection => _frame.Light.SunDirection;

    /// <summary>
    /// Bakes the material cache's pages that the view from <paramref name="eye"/> towards <paramref name="focus"/> reads (before the scene, outside a
    /// pass; <see cref="MaterialCache.Record"/>): its vertical field of view, its aspect and its height in rendered pixels. Pages over ground paint
    /// that changed (docs/game/map-patches.md, <see cref="TerrainTextures.TakePainted"/>) are baked again.
    /// </summary>
    public void RecordMaterialCache(Vector3 eye, Vector3 focus, float fieldOfView, float aspect, int height)
    {
        var maps = TerrainEditLayer.Shared.Maps;
        if (_originSeen != (maps.OriginZoneX, maps.OriginZoneZ))
        {
            _originSeen = (maps.OriginZoneX, maps.OriginZoneZ);
            _materialCache.OriginChanged();
        }

        if (_textures?.TakePainted(_painted) == true)
        {
            foreach (var rect in _painted) _materialCache.GroundChanged(rect);
            _painted.Clear();
        }

        _materialCache.Record(eye, focus, fieldOfView, aspect, height);
    }

    /// <summary>
    /// <see cref="RecordMaterialCache(Vector3, Vector3, float, float, int)"/> for a 50 degree view of 1920 by 1080.
    /// </summary>
    public void RecordMaterialCache(Vector3 eye, Vector3 focus) => RecordMaterialCache(eye, focus, KenshiCamera.FieldOfView, 16f / 9, 1080);

    /// <summary>
    /// The terrain set of the constants chunk <paramref name="buffer"/>, made the first time (the bakes' own constants).
    /// </summary>
    internal GpuSet ConstantSetOf(GpuBuffer buffer)
    {
        ulong key = (ulong)buffer.Index;
        if (!_constantSets.TryGetValue(key, out var set)) _constantSets[key] = set = ConstantSet(buffer);
        return set;
    }

    /// <summary>
    /// <see cref="_constants"/> prepared for the patches' material (<see cref="PrepareConstants"/>), for the material cache's bake.
    /// </summary>
    internal TerrainConstants MaterialConstants()
    {
        PrepareConstants(material: true, patches: true);
        return _constants;
    }

    /// <summary>
    /// The options of the frame being drawn.
    /// </summary>
    internal WorldRenderOptions FrameOptions => _frame.Options;

    // The native model (docs/renderer-native.md 7.1, step O). Native programs (TerrainShaders' native variants: the same maths; the camera in
    // ViewConstants, the terrain's values and the bindless indices of its textures in TerrainConstants at set 2, a patch's node in push
    // constants), recorded into the pass VkGl has open. Per
    // segment: the frame set (NativeFrame), the terrain set, the dynamic state; per draw only commands (a patch: a push and a draw; a mesh
    // group: its pipeline, buffers and draw, kept per mesh while the vertex-array stamp holds).

    /// <summary>
    /// Whether the terrain colour programs may sample their normal-map arrays this frame: the option is on and the biome layers are resident. The
    /// no-normal programs are compile-time variants, so this must select the matching program.
    /// </summary>
    bool NormalMapsOn => _frame.Options.Textures && _frame.Options.NormalMaps && _textures is { HasBiomes: true };

    /// <summary>
    /// The patches' colour program: with normal maps when <see cref="NormalMapsOn"/>.
    /// </summary>
    TerrainProgram PatchColour => NormalMapsOn ? _programs.PatchColour : _programs.PatchColourNoNormal;

    /// <summary>
    /// The cut patches' colour program.
    /// </summary>
    TerrainProgram PatchColourCut => NormalMapsOn ? _programs.PatchColourCut : _programs.PatchColourCutNoNormal;

    /// <summary>
    /// The TERRAIN-mode meshes' colour program (with the cross-fade's discard and the interior cut).
    /// </summary>
    TerrainProgram MeshColour => NormalMapsOn ? _programs.MeshColour : _programs.MeshColourNoNormal;

    /// <summary>
    /// The TERRAIN-mode meshes' colour program for placements not mid-fade.
    /// </summary>
    TerrainProgram MeshSolid => NormalMapsOn ? _programs.MeshSolid : _programs.MeshSolidNoNormal;

    /// <summary>
    /// A mesh program, or its tessellated twin while the rocks are smoothed (<see cref="RockSmoothing.TessellateActive"/>).
    /// </summary>
    TerrainProgram Smoothed(TerrainProgram p, TerrainProgram? tessellated) => RockSmoothing.TessellateActive && tessellated is not null
        ? tessellated : p;

    /// <summary>
    /// The shadow-cascade mesh depth program, or its tessellated twin when <see cref="RockSmoothing.ShadowTessellation"/> is also opted in.
    /// </summary>
    TerrainProgram SmoothedDepth(TerrainProgram p, TerrainProgram? tessellated) =>
        RockSmoothing.TessellateActive && RockSmoothing.ShadowTessellation && tessellated is not null ? tessellated : p;

    /// <summary>
    /// The bindless index of a native texture of the terrain's (<see cref="TerrainTexture.Bindless"/>: a new index when its sampler changed), or the
    /// stand-in of <paramref name="kind"/>'s array when there is none.
    /// </summary>
    static uint Index(TerrainTexture? texture, BindlessKind kind, uint standIn)
    {
        if (texture is null) return standIn;
        var h = texture.Bindless();
        return h.Kind == kind ? h.Index : standIn;
    }

    /// <summary>
    /// <see cref="_constants"/> for the next segment: the height functions' values and the height textures; with <paramref name="material"/>
    /// also the material's (<paramref name="patches"/>: the height field's normals, no feature; else <c>uFeature</c> 1) and the material textures. A
    /// value the GL version set only with textures (<c>uRegion</c>, <c>uCellGrid</c>) keeps its last one without, as a GL program's uniform did. In
    /// Prepare, on the render thread (bindless registrations).
    /// </summary>
    void PrepareConstants(bool material, bool patches)
    {
        var c = HeightConstants();
        if (material) ApplyMaterial(ref c, patches);
        if (material && patches) Trails?.Apply(ref c);
        if (patches && ResolveInputs is { } inputs
            && Matrix4x4.Invert(RenderOrigin.ViewProjection(_frame.ViewProjection, _frame.Eye, _frame.Relative), out var fromClip))
        {
            (c.ResolveG, c.ResolveDepth, c.ResolveInverse) = (inputs.G, inputs.Depth, fromClip);
            (c.ReliefA, c.ReliefB) = (inputs.ReliefA, inputs.ReliefB);
            c.GroundSide = inputs.GroundSide;
        }
        _constants = c;
    }

    /// <summary>
    /// The height functions' values and the height textures, every other texture the stand-in of its array (<see cref="PrepareConstants"/>).
    /// </summary>
    TerrainConstants HeightConstants()
    {
        return new TerrainConstants
        {
            CoarseRect = CoarseRect,
            CoarseCells = new Vector2(_coarseSize - 1f, _coarseSize - 1f),
            FineRect = FineRect,
            FineCells = new Vector2(_fine.Columns - 1f, _fine.Rows - 1f),
            FineBand = _fineBand,
            HasFine = 1,
            HeightCoarse = Index(_coarseTexture, BindlessKind.Texture2D, _standIn2D),
            HeightFine = Index(_fineTexture, BindlessKind.Texture2D, _standIn2D),
            PuddleHollowRect = _puddleHollow.Texture is null ? PuddleHollow.None : _puddleHollow.Rect,
            PuddleHollow = Index(_puddleHollow.Texture, BindlessKind.Texture2D, _standIn2D),
            Diffuse = _standInArray,
            Normal = _standInArray,
            DiffuseMid = _standInArray,
            NormalMid = _standInArray,
            DiffuseHigh = _standInArray,
            NormalHigh = _standInArray,
            DiffuseFar = _standInArray,
            NormalFar = _standInArray,
            Height = _standInArray,
            Relief = _standIn2D,
            Blood = _standInArray,
            Params = _standIn2D,
            Cells = _standInUInt,
            BlendMap = _standIn2D,
            Overlay = _standIn2D,
            Colour = _standIn2D,
            Ground = _standIn2D,
            WorldColour = _standIn2D,
            Region = _lastRegion,
            CellGrid = _lastCellGrid,
            TessDetail = GroundRelief.TessDetail,
            RockRound = RockSmoothing.Roundness,   // the tessellation stages, the casters' too
            RockDisplace = RockSmoothing.TessellateActive && _programs.MeshColourTess is not null && RockSmoothing.ReliefDepth > 0
                ? new Vector4(RockSmoothing.ReliefDepth, RockSmoothing.ReliefDistance, RockSmoothing.ReliefDetail, RockSmoothing.ReliefMaxLevel)
                : Vector4.Zero,
            ReliefQuality = GroundRelief.Quality,
            FieldTiles = _standInUInt,
            Trails = _standIn2D,
            TrailFine = _standIn2D,
            TrailCells = _standIn2D,
        };
    }

    /// <summary>
    /// The material's values into <paramref name="c"/> (<paramref name="patches"/>: the height field's normals, no feature; else <c>uFeature</c> 1),
    /// and with textures the material textures (<see cref="ApplyTextureSet"/>).
    /// </summary>
    void ApplyMaterial(ref TerrainConstants c, bool patches)
    {
        var (options, light) = (_frame.Options, _frame.Light);
        c.HeightNormals = patches ? 1u : 0u;
        c.Feature = patches ? 0u : 1u;
        c.FeatureBiome = -1;
        c.SunColour = light.SunColour;
        c.AmbientSky = light.AmbientSky;
        c.AmbientGround = light.AmbientGround;
        c.WaterHeight = options.Water ? WorldWater.Height : -1e6f;
        c.HalfWorld = (float)WorldLayout.HalfWorldSize;
        c.Debug = options.Debug;
        c.Grid = options.Grid ? 1u : 0u;
        if (patches && TerrainLayerSkip.Enabled) c.CliffEps = TerrainLayerSkip.CliffEps;
        // The interior cut: the patches' cut variants, or a mesh draw given one (DrawMeshes, DrawMeshesIndirect).
        bool cut = patches ? _cutCount + _cutReliefCount > 0 : _meshCut is { Active: true };
        c.InteriorMask = !cut ? _standIn2D : patches ? _cutMask : _meshCut!.Index;
        c.InteriorCut = cut ? 1u : 0u;
        if (patches) Decals?.Apply(ref c);
        if (patches) _materialCache.Apply(ref c);
        c.FarStart = options.MaterialDistance * 0.8f;
        c.FarEnd = options.MaterialDistance;
        var t = _textures;
        bool textured = options.Textures && t is { HasBiomes: true };
        c.Textured = textured ? 1u : 0u;
        c.NormalMaps = textured && options.NormalMaps ? 1u : 0u;
        c.HasMaps = options.Textures && t is { MapState: 2 } ? 1u : 0u;
        c.MapState = t?.MapState ?? 0;
        c.HasGround = t is { HasGround: true } ? 1u : 0u;
        c.HasWorldColour = t is { HasWorldColour: true } ? 1u : 0u;
        if (t is not null) ApplyTextureSet(ref c, t, textured, patches, options);
    }

    /// <summary>
    /// The material textures of <paramref name="t"/> and the relief's values into <paramref name="c"/> (<see cref="ApplyMaterial"/>).
    /// </summary>
    void ApplyTextureSet(ref TerrainConstants c, TerrainTextures t, bool textured, bool patches, WorldRenderOptions options)
    {
        c.Region = _lastRegion = t.Region;
        c.CellGrid = _lastCellGrid = new Vector2(t.CellsX, t.CellsZ);
        var set = t.Textures;
        c.Diffuse = Index(set.Diffuse, BindlessKind.Texture2DArray, _standInArray);
        c.Normal = Index(set.Normal, BindlessKind.Texture2DArray, _standInArray);
        c.DiffuseMid = Index(set.DiffuseMid, BindlessKind.Texture2DArray, _standInArray);
        c.NormalMid = Index(set.NormalMid, BindlessKind.Texture2DArray, _standInArray);
        c.DiffuseHigh = Index(set.DiffuseHigh, BindlessKind.Texture2DArray, _standInArray);
        c.NormalHigh = Index(set.NormalHigh, BindlessKind.Texture2DArray, _standInArray);
        c.DiffuseFar = Index(set.DiffuseFar, BindlessKind.Texture2DArray, _standInArray);
        c.NormalFar = Index(set.NormalFar, BindlessKind.Texture2DArray, _standInArray);
        c.FarLod = set.FarLod;
        c.Height = Index(set.Height, BindlessKind.Texture2DArray, _standInArray);
        c.Relief = Index(set.Relief, BindlessKind.Texture2D, _standIn2D);
        c.Parallax = textured && GroundRelief.ParallaxActive && set.Height is not null ? GroundRelief.Depth * GroundRelief.ParallaxScale : 0;
        c.Displace = patches && textured && GroundRelief.DisplaceActive && _programs.PatchColourTess is not null && set.Height is not null
            ? GroundRelief.Depth : 0;
        (c.DisplaceEnd, c.ParallaxEnd) = (GroundRelief.DisplaceDistance, GroundRelief.ParallaxDistance);
        (c.OverlayRelief, c.SelfShadow, c.TargetSlope) = (GroundRelief.OverlayRelief, GroundRelief.SelfShadow, GroundRelief.TargetSlope);
        (c.MaxDepth, c.ScaleFollow) = (GroundRelief.MaxDepth / GroundRelief.ReferenceDepth, GroundRelief.ScaleFollow);
        (c.PixelScale, c.BroadCut) = (options.TerrainPixelScale, GroundRelief.BroadCut);
        bool cliffTess = patches && textured && GroundRelief.DisplaceActive && _programs.PatchColourTess is not null && set.Height is not null;
        c.CliffDisplace = cliffTess && GroundRelief.CliffDisplaceDepth > 0
            ? new Vector4(GroundRelief.CliffDisplaceDepth, GroundRelief.CliffDisplaceDistance, GroundRelief.CliffSlopeStart, GroundRelief.CliffDetail)
            : Vector4.Zero;
        bool rockTess = !patches && textured && RockSmoothing.TessellateActive && _programs.MeshColourTess is not null
            && RockSmoothing.ReliefDepth > 0;
        c.RockDisplace = rockTess
            ? new Vector4(RockSmoothing.ReliefDepth, RockSmoothing.ReliefDistance, RockSmoothing.ReliefDetail, RockSmoothing.ReliefMaxLevel)
            : Vector4.Zero;

        // The patches' cliff layer keeps its whole depth only where their displaced mesh carries it: marched alone it tears
        // (GroundRelief.CliffMarchAlone). The meshes' is left as it was.
        bool cliffCarried = !patches || c.CliffDisplace.X > 0;
        c.CliffScale = GroundRelief.CliffScale * (cliffCarried ? 1 : GroundRelief.CliffMarchAlone);
        c.CliffExtra = new Vector4(cliffTess ? GroundRelief.CliffRidgeRefinePixels : 0,
            (cliffTess && GroundRelief.CliffDisplaceDepth > 0) || rockTess ? 1 : 0, NormalFrame.Fix ? 1 : 0, 0);
        c.FieldTiles = Index(set.Field, BindlessKind.UintTexture2D, _standInUInt);
        if (patches && textured && t.FieldCount > 0)
            (c.FieldOrigin, c.FieldTile, c.FieldColumns, c.FieldCount) = (t.FieldOrigin, t.FieldTile, t.FieldColumns, t.FieldCount);
        c.Params = Index(set.Params, BindlessKind.Texture2D, _standIn2D);
        c.Cells = Index(set.Cells, BindlessKind.UintTexture2D, _standInUInt);
        c.BlendMap = Index(set.BlendMap, BindlessKind.Texture2D, _standIn2D);
        c.Overlay = Index(set.Overlay, BindlessKind.Texture2D, _standIn2D);
        c.Colour = Index(set.Colour, BindlessKind.Texture2D, _standIn2D);
        c.Ground = Index(set.Ground, BindlessKind.Texture2D, _standIn2D);
        c.WorldColour = Index(set.WorldColour, BindlessKind.Texture2D, _standIn2D);
    }

    /// <summary>
    /// The camera of the frame (<see cref="Draw"/>'s or <see cref="DrawDepth"/>'s) as <see cref="ViewConstants"/>.
    /// </summary>
    ViewConstants View()
    {
        var light = _frame.Light;
        var view = new ViewConstants
        {
            // The vertex stages project relative to the eye (RenderOrigin): the main view's precise matrix, else translation(eye) × the pass's.
            ViewProjection = RenderOrigin.ViewProjection(_frame.ViewProjection, _frame.Eye, _frame.Relative),
            Eye = _frame.Eye,
            LightDir = light.SunDirection,
            FogColour = light.FogColour,
            FogDistance = light.FogDistance,
        };
        if (InteriorCut is { } cut) cut.ApplyHeldGround(ref view);
        return view;
    }

    /// <summary>
    /// Once per segment, in Prepare (wave 4): <see cref="_constants"/> into the frame's constants (again only when it changed within the frame), and
    /// the set and dynamic offset the segment's job binds as set 2.
    /// </summary>
    (GpuSet Set, uint Offset) PrepareConstantsBinding()
    {
        var f = _gpu.Frame;
        if (_writtenFrame != f.Number || !System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<TerrainConstants>(in _constants))
                .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<TerrainConstants>(in _written))))
        {
            var constants = System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<TerrainConstants>(in _constants));
            _constantsSlice = f.WriteConstants(constants, _uniformAlign);
            (_written, _writtenFrame) = (_constants, f.Number);
            f.Stats.ConstantBytes += sizeof(TerrainConstants);
        }
        ulong key = (ulong)_constantsSlice.Handle.Index;
        if (key != _lastSetKey || _lastSet.IsNull)
        {
            if (!_constantSets.TryGetValue(key, out var made))
                _constantSets[key] = made = ConstantSet(_constantsSlice.Handle);
            (_lastSetKey, _lastSet) = (key, made);
        }
        return (_lastSet, (uint)_constantsSlice.Offset);
    }

    /// <summary>
    /// A terrain set over <paramref name="buffer"/> (dynamic <see cref="TerrainConstants"/> at binding 0 and visibility feedback buffer at binding 1).
    /// </summary>
    GpuSet ConstantSet(GpuBuffer buffer) => _gpu.CreateSet(_constantsLayout, [
        new GpuBinding(0, GpuBindingKind.UniformBuffer, Buffer: new GpuBufferBinding(buffer, 0, (ulong)sizeof(TerrainConstants))),
        new GpuBinding(1, GpuBindingKind.StorageBuffer, Buffer: new GpuBufferBinding(_feedback.Buffer, 0, TerrainFeedback.Bytes)),
    ]);

    #endregion

    #region Meshes

    /// <summary>
    /// The mesh program kinds: colour, depth (the casters) and solid (colour without the cross-fade's discard).
    /// </summary>
    internal const int Colour = 0, Depth = 1, Solid = 2;

    /// <summary>
    /// The interior cut of the mesh draw being prepared (<see cref="DrawMeshes"/>, <see cref="DrawMeshesIndirect"/>; docs/render-interior-cut.md),
    /// null otherwise.
    /// </summary>
    InteriorMaskRenderer? _meshCut;

    /// <summary>
    /// Per program kind: the last segment state and its number; numbers are stable per state (a mesh compares one int per draw). The numbers by kind
    /// and state.
    /// </summary>
    readonly Dictionary<(int Kind, SegmentPipeline State), int> _segmentByState = [];

    /// <summary>
    /// The last segment state per kind.
    /// </summary>
    readonly SegmentPipeline[] _lastSegment = new SegmentPipeline[3];

    /// <summary>
    /// Its number per kind (0: none yet).
    /// </summary>
    readonly int[] _segmentIds = new int[3];

    /// <summary>
    /// Segment numbers handed out.
    /// </summary>
    int _segmentCount;

    /// <summary>
    /// The TERRAIN-mode meshes' instanced groups and this call's placements.
    /// </summary>
    readonly TerrainMeshGroups _meshGroups;

    /// <summary>
    /// Pooled mesh record jobs.
    /// </summary>
    readonly JobPool<MeshJob> _meshJobs = new();

    /// <summary>
    /// A TERRAIN-mode mesh drawn indirect (<see cref="DrawMeshesIndirect"/>): the vertex array (position at 0, normal at 1), its index count, and
    /// whether its placements mirror (the winding turns round), as <see cref="DrawMeshes"/> groups them.
    /// </summary>
    public readonly record struct IndirectMesh(MeshBindings Mesh, int IndexCount, bool Mirrored);

    /// <summary>
    /// Draws other meshes with the terrain material (TERRAIN-mode map features), after <see cref="Draw"/> set the frame. Each item: a mesh with
    /// position at location 0 and normal at 1, its index count, its transform. As the game's <c>Feature_Terrain_DX11</c> (docs/formats/foliage.md,
    /// "TERRAIN-mode meshes"): one biome per mesh, the one of <c>biomemap.png</c> at the mesh's origin, back faces culled. Drawn instanced (<see
    /// cref="TerrainMeshGroups.Group"/>); returns the number of draw calls.
    /// </summary>
    public int DrawMeshes(List<(MeshBindings Mesh, int IndexCount, Matrix4x4 Model)> meshes, bool depth = false, InteriorMaskRenderer? cut = null)
    {
        if (depth) return DrawMeshesDepth(meshes);
        if (!_meshGroups.Group(meshes, biomes: true, _textures)) return 0;
        if (cut is { Active: true })
        {
            // Placements over an interior mask (the caller splits them out): the program with the cut, on for this draw.
            _meshCut = cut;
            try
            {
                PrepareConstants(material: true, patches: false);
            }
            finally
            {
                _meshCut = null;
            }
            return DrawGroups(Smoothed(MeshColour, _programs.MeshColourTess), Colour, "terrain meshes interior cut");
        }
        PrepareConstants(material: true, patches: false);
        // No placement of this path fades (row 1's w is 0): the program without the discard, so the depth test runs first (EarlyDepth).
        return EarlyDepth.Enabled ? DrawGroups(Smoothed(MeshSolid, _programs.MeshSolidTess), Solid, "terrain meshes solid")
            : DrawGroups(Smoothed(MeshColour, _programs.MeshColourTess), Colour, "terrain meshes");
    }

    /// <summary>
    /// <see cref="DrawMeshes"/> with placements and draw arguments made on the GPU (the foliage's GPU cull, docs/renderer-native.md 5.6.1): mesh
    /// <c>i</c> is drawn by the <c>VkDrawIndexedIndirectCommand</c> at <paramref name="argsOffset"/> + 20 i, its instances read from
    /// <paramref name="rows"/> (64 bytes each, the four rows of the matrix, row 0's w the biome row in colour, as <see cref="DrawMeshes"/>
    /// writes them) from <paramref name="rowsOffset"/>, with the argument's firstInstance. Same programs, state, and GL state left behind as
    /// <see cref="DrawMeshes"/>; the caller orders the meshes. Returns the number of draw calls.
    /// </summary>
    public int DrawMeshesIndirect(ReadOnlySpan<IndirectMesh> meshes, GpuBuffer rows, ulong rowsOffset, GpuBuffer args, ulong argsOffset,
        bool depth = false, bool solid = false,
        InteriorMaskRenderer? cut = null)
    {
        if (meshes.Length == 0) return 0;
        if (depth)
        {
            if (!_depthReady) return 0;   // the frame's matrix is the cascade's once DrawDepth has run
            PrepareConstants(material: false, patches: false);
            var program = SmoothedDepth(_programs.MeshDepth, _programs.MeshDepthTess);
            return DrawIndirect(meshes, rows, rowsOffset, args, argsOffset, program, Depth, "terrain mesh depth");
        }
        bool solidDraw = solid && EarlyDepth.Enabled;
        // cut: the interior cut on in the program with the discard (the caller's cull lays the placements over a mask out with the fading ones).
        _meshCut = solidDraw ? null : cut;
        try
        {
            PrepareConstants(material: true, patches: false);
        }
        finally
        {
            _meshCut = null;
        }
        // solid: none of these placements is mid cross-fade (the caller splits them), so the program without the discard draws them (EarlyDepth).
        return solidDraw
            ? DrawIndirect(meshes, rows, rowsOffset, args, argsOffset, Smoothed(MeshSolid, _programs.MeshSolidTess), Solid, "terrain meshes solid")
            : DrawIndirect(meshes, rows, rowsOffset, args, argsOffset, Smoothed(MeshColour, _programs.MeshColourTess), Colour, "terrain meshes");
    }

    /// <summary>
    /// Draws the TERRAIN-mode meshes' depth for the cascade <see cref="DrawDepth"/> set up, grouped by mesh; returns the draws (0 before it ran).
    /// </summary>
    int DrawMeshesDepth(List<(MeshBindings Mesh, int IndexCount, Matrix4x4 Model)> meshes)
    {
        // The frame's matrix is the cascade's once DrawDepth has run.
        if (!_depthReady || !_meshGroups.Group(meshes, biomes: false, _textures)) return 0;
        PrepareConstants(material: false, patches: false);
        return DrawGroups(SmoothedDepth(_programs.MeshDepth, _programs.MeshDepthTess), Depth, "terrain mesh depth");
    }

    // One instanced draw per (vertex array, index count, winding) instead of one draw per placement (a draw costs ~4 µs of CPU
    // through VkGl, and a forest has hundreds of TERRAIN-mode rocks on screen and thousands in a shadow cascade). The placements keep
    // their order within a group; the groups follow the first placement of each. The pictures are the same as with one draw each
    // (docs/render-shadows.md, "Shadow pass cost"): the shaders do the uniform form's arithmetic, a depth-only pass keeps the nearest fragment
    // whatever the order, and in colour only exactly equal depths of two different placements could tell the order apart.

    /// <summary>
    /// The pipeline state a segment's draws share (everything of <see cref="GraphicsPipelineDesc"/> but the vertex layout).
    /// </summary>
    readonly record struct SegmentPipeline(GpuProgram Program, AttachmentFormats Formats, BlendState Blend, ColorMask Mask,
        PolygonKind Polygon, bool AlphaToCoverage, bool DepthClamp);

    /// <summary>
    /// A mesh's own vertex buffers (locations 0 to 3: position, normal, and for the smoothed programs the tangent slot), bound with one call.
    /// </summary>
    [System.Runtime.CompilerServices.InlineArray(4)]
    internal struct OwnVertices
    {
        /// <summary>
        /// The first binding (location 0).
        /// </summary>
        GpuBufferBinding _first;
    }

    /// <summary>
    /// A mesh resolved for one program: the mesh it came from, its vertex layout and own vertex buffers (locations 0 up to the placements), its
    /// indices, and its pipelines for the last two segment states (the reflection's multisampled target alternates with the scene's).
    /// </summary>
    internal struct NativeMesh
    {
        /// <summary>
        /// The mesh the state was made for.
        /// </summary>
        public MeshBindings? Source;

        /// <summary>
        /// The program the layout and buffers are for (the smoothed and the flat ones read different locations).
        /// </summary>
        public TerrainProgram? Program;

        /// <summary>
        /// The vertex layout for <see cref="Program"/>.
        /// </summary>
        public VertexLayout? Layout;

        /// <summary>
        /// The own vertex buffers bound (the program's <see cref="TerrainProgram.Own"/>).
        /// </summary>
        public int VertexCount;

        /// <summary>
        /// The own vertex buffers.
        /// </summary>
        public OwnVertices Vertices;

        /// <summary>
        /// The index buffer.
        /// </summary>
        public GpuBufferBinding Elements;

        /// <summary>
        /// The segment numbers <see cref="PipeA"/> and <see cref="PipeB"/> were made for (A the newest; 0: none).
        /// </summary>
        public int SegA, SegB;

        /// <summary>
        /// The pipelines for the last two segment states.
        /// </summary>
        public GpuPipeline? PipeA, PipeB;
    }

    /// <summary>
    /// The number of segment state of <paramref name="p"/> in <paramref name="t"/> and <paramref name="s"/> for program kind <paramref name="kind"/>
    /// (the last one's again at once).
    /// </summary>
    int SegmentId(int kind, GpuProgram p, PassTargets t, DrawState s)
    {
        var segment = new SegmentPipeline(p, t.Formats, s.Blend, s.ColourMask, s.Polygon, s.AlphaToCoverage, s.DepthClamp);
        if (_segmentIds[kind] != 0 && segment == _lastSegment[kind]) return _segmentIds[kind];
        if (!_segmentByState.TryGetValue((kind, segment), out int id))
            _segmentByState[(kind, segment)] = id = ++_segmentCount;
        _lastSegment[kind] = segment;
        return _segmentIds[kind] = id;
    }

    /// <summary>
    /// Draws <see cref="TerrainMeshGroups.Groups"/> natively with <paramref name="p"/> inside the pass VkGl is drawing (its targets and GL's state at
    /// this point), back faces culled, a mirroring placement turning the winding round; the placements from this frame's constants. Leaves GL's state
    /// as the GL version did (culling off with back faces selected, counter-clockwise, no vertex array).
    /// <para>
    /// The step-O hot path (docs/renderer-native.md 7.5): one segment inside VkGl's pass; what all draws share once (dynamic state, the frame and
    /// terrain sets, the placements at locations 7 to 10); per draw only commands, from what each mesh keeps (<see cref="NativeMesh"/>): the
    /// pipeline, the mesh's own vertex buffers, the front face when it flips, the indices, and the draw, whose firstInstance reaches the group's
    /// placements. The vertex array is exported again only when the stamp moved.
    /// </para>
    /// </summary>
    int DrawGroups(TerrainProgram p, int kind, string label)
    {
        var placements = _meshGroups.Placements;
        var job = OpenMeshSegment(p, kind, label, placements.Handle, placements.Offset, out var s);
        foreach (var g in _meshGroups.Groups)
        {
            ref var n = ref g.Native(kind);
            if (n.Source != g.Mesh || n.Program != p) Current(ref n, g.Mesh, p);
            var pipeline = n.SegA == s.Segment ? n.PipeA!.Value : PipelineFor(ref n, p, s.Segment, s.State, s.Targets.Formats, label);
            job.Add(new MeshJob.Draw
            {
                Pipeline = pipeline,
                Front = g.Mirrored ? s.Cw : s.Ccw,
                Vertices = n.Vertices,
                VertexCount = n.VertexCount,
                Elements = n.Elements,
                IndexCount = (uint)g.IndexCount,
                Instances = (uint)g.Count,
                FirstInstance = (uint)g.Offset,
            });
        }
        _gpu.Record(label, job);
        return _meshGroups.Groups.Count;
    }

    /// <summary>
    /// What the draws of a mesh segment share (<see cref="OpenMeshSegment"/>).
    /// </summary>
    struct MeshSegment
    {
        /// <summary>
        /// The pass's targets.
        /// </summary>
        public PassTargets Targets;

        /// <summary>
        /// The pass state.
        /// </summary>
        public DrawState State;

        /// <summary>
        /// The segment state's number.
        /// </summary>
        public int Segment;

        /// <summary>
        /// The front faces of a placement as it is and mirrored.
        /// </summary>
        public FrontFaceDirection Ccw, Cw;
    }

    /// <summary>
    /// Opens a native segment for TERRAIN-mode meshes inside the host's pass: dynamic state (back faces culled, counter-clockwise), the frame and
    /// terrain sets, and the placements' rows from <paramref name="rows"/> at locations 7 to 10.
    /// </summary>
    MeshJob OpenMeshSegment(TerrainProgram p, int kind, string label, GpuBuffer rows, ulong rowsOffset, out MeshSegment s)
    {
        // Prepare (wave 4, docs/renderer-native.md 6.2): what the segment's commands need, into a job recorded by the caller.
        var targets = _gpu.CurrentTargets();
        var state = _gpu.CurrentState();
        s = new MeshSegment
        {
            Targets = targets,
            State = state,
            Segment = SegmentId(kind, p.P, targets, state),
            Ccw = FrontFaceDirection.Ccw,
            Cw = FrontFaceDirection.Cw,
        };
        var job = _meshJobs.Rent();
        (job.Owner, job.Targets, job.State, job.Program, job.Ccw, job.Count) = (this, targets, state, p.P, s.Ccw, 0);
        var view = View();
        job.Frame = _nativeFrame.Prepare(in view);
        (job.ConstantSet, job.ConstantOffset) = PrepareConstantsBinding();
        (job.Rows, job.RowsOffset) = (rows, rowsOffset);
        return job;
    }

    /// <summary>
    /// A TERRAIN-mode mesh segment as prepared (<see cref="DrawGroups"/>, <see cref="DrawIndirect"/>): recorded on any thread, the same commands as
    /// before wave 4.
    /// </summary>
    sealed class MeshJob : RecordJob
    {
        /// <summary>
        /// One mesh draw of the segment.
        /// </summary>
        public struct Draw
        {
            /// <summary>
            /// The mesh's pipeline.
            /// </summary>
            public GpuPipeline Pipeline;

            /// <summary>
            /// The front face (clockwise for a mirroring placement).
            /// </summary>
            public FrontFaceDirection Front;

            /// <summary>
            /// The mesh's own vertex buffers.
            /// </summary>
            public OwnVertices Vertices;

            /// <summary>
            /// The own vertex buffers bound.
            /// </summary>
            public int VertexCount;

            /// <summary>
            /// The index buffer.
            /// </summary>
            public GpuBufferBinding Elements;

            /// <summary>
            /// Indices, instances and the first instance (the group's placements) of a plain draw.
            /// </summary>
            public uint IndexCount, Instances, FirstInstance;

            /// <summary>
            /// Indirect: the arguments' buffer (else a plain indexed draw).
            /// </summary>
            public GpuBuffer Args;

            /// <summary>
            /// The arguments' offset in <see cref="Args"/> (20 bytes a draw).
            /// </summary>
            public ulong ArgsOffset;
        }

        /// <summary>
        /// The renderer whose job pool the job goes back to.
        /// </summary>
        public TerrainRenderer Owner = null!;

        /// <summary>
        /// The pass's targets.
        /// </summary>
        public PassTargets Targets = null!;

        /// <summary>
        /// The pass state.
        /// </summary>
        public DrawState State = null!;

        /// <summary>
        /// The program.
        /// </summary>
        public GpuProgram Program = default;

        /// <summary>
        /// The front face the segment starts with.
        /// </summary>
        public FrontFaceDirection Ccw;

        /// <summary>
        /// The view's frame binding.
        /// </summary>
        public FrameBinding Frame;

        /// <summary>
        /// The terrain constants set.
        /// </summary>
        public GpuSet ConstantSet;

        /// <summary>
        /// Its offset in the frame's buffer.
        /// </summary>
        public uint ConstantOffset;

        /// <summary>
        /// The buffer of the placements' rows.
        /// </summary>
        public GpuBuffer Rows;

        /// <summary>
        /// Their offset in it.
        /// </summary>
        public ulong RowsOffset;

        /// <summary>
        /// The draws (grown as needed).
        /// </summary>
        public Draw[] Draws = new Draw[64];

        /// <summary>
        /// The draws in <see cref="Draws"/>.
        /// </summary>
        public int Count;
        /// <inheritdoc/>
        public override int Size => Count;

        /// <summary>
        /// Adds a draw.
        /// </summary>
        public void Add(in Draw d)
        {
            if (Count == Draws.Length) Array.Resize(ref Draws, Draws.Length * 2);
            Draws[Count++] = d;
        }

        public override void Record(IGpuCommandList cmd)
        {
            var (targets, state) = (Targets, State);
            cmd.SetViewport(targets.Viewport);
            cmd.SetScissor(targets.Scissor);
            cmd.SetRaster(CullMode.Back, Ccw);
            cmd.SetDepth(state.DepthTest, state.DepthWrite, state.Compare);
            cmd.SetDepthBias(state.BiasEnable, state.BiasConstant, state.BiasSlope);
            NativeFrame.Record(cmd, Program, in Frame);
            uint offset = ConstantOffset;
            cmd.BindSets(Program, TerrainShaders.ConstantsSet, new ReadOnlySpan<GpuSet>(in ConstantSet), new ReadOnlySpan<uint>(in offset));
            // The placement's rows at locations the meshes' vertex arrays leave free (their other programs do not read them).
            Span<GpuBufferBinding> bindings = stackalloc GpuBufferBinding[4];
            for (int a = 0; a < 4; a++) bindings[a] = new GpuBufferBinding(Rows, RowsOffset + (ulong)(16 * a));
            cmd.BindVertexBuffers(TerrainShaders.MeshInstanceLocation, bindings);
            var front = Ccw;
            for (int i = 0; i < Count; i++)
            {
                ref readonly var d = ref Draws[i];
                cmd.BindPipeline(d.Pipeline);
                if (d.Front != front)
                {
                    cmd.SetFrontFace(d.Front);
                    front = d.Front;
                }
                cmd.BindVertexBuffers(0, ((ReadOnlySpan<GpuBufferBinding>)d.Vertices)[..d.VertexCount]);
                cmd.BindIndexBuffer(d.Elements, IndexKind.U32);
                if (!d.Args.IsNull) cmd.DrawIndexedIndirect(d.Args, d.ArgsOffset, 1);
                else cmd.DrawIndexed(d.IndexCount, d.Instances, 0, 0, d.FirstInstance);
            }
        }

        public override void Release()
        {
            Array.Clear(Draws, 0, Count);   // no pipelines kept alive by a pooled job
            Count = 0;
            Owner._meshJobs.Return(this);
        }
    }

    /// <summary>
    /// Draws each mesh of <paramref name="meshes"/> with its indirect arguments (20 bytes each from <paramref name="argsOffset"/>) and the placements
    /// of <paramref name="rows"/>; returns the draws.
    /// </summary>
    int DrawIndirect(ReadOnlySpan<IndirectMesh> meshes, GpuBuffer rows, ulong rowsOffset, GpuBuffer args, ulong argsOffset, TerrainProgram p,
        int kind, string label)
    {
        var job = OpenMeshSegment(p, kind, label, rows, rowsOffset, out var s);
        _meshGroups.Trim();
        for (int i = 0; i < meshes.Length; i++)
        {
            var m = meshes[i];
            // The mesh's native state lives with its group (shared with DrawMeshes' draws of the same mesh).
            var g = _meshGroups.For(m.Mesh, m.IndexCount, m.Mirrored);
            ref var n = ref g.Native(kind);
            if (n.Source != g.Mesh || n.Program != p) Current(ref n, g.Mesh, p);
            var pipeline = n.SegA == s.Segment ? n.PipeA!.Value : PipelineFor(ref n, p, s.Segment, s.State, s.Targets.Formats, label);
            job.Add(new MeshJob.Draw
            {
                Pipeline = pipeline,
                Front = m.Mirrored ? s.Cw : s.Ccw,
                Vertices = n.Vertices,
                VertexCount = n.VertexCount,
                Elements = n.Elements,
                Args = args,
                ArgsOffset = argsOffset + (ulong)i * 20,
            });
        }
        _gpu.Record(label, job);
        return meshes.Length;
    }

    /// <summary>
    /// A mesh's state for <paramref name="p"/>, made when the group meets another mesh: the layout and own vertex buffers, the placements as
    /// per-instance rows of 64 bytes at locations 7 to 10.
    /// </summary>
    static void Current(ref NativeMesh n, MeshBindings va, TerrainProgram p)
    {
        Span<LegacyProgram.Attribute?> attributes = stackalloc LegacyProgram.Attribute?[16];
        va.Attributes.AsSpan().CopyTo(attributes);
        for (int a = 0; a < 4; a++)
            attributes[TerrainShaders.MeshInstanceLocation + a] = new LegacyProgram.Attribute(default, InternalFormat.Rgba32F, 64, true);
        n.Layout = p.VertexLayout(attributes);
        n.VertexCount = p.Own;
        p.Buffers(attributes, n.Vertices);
        n.Elements = va.Elements;
        n.Source = va;
        n.Program = p;
        n.SegA = n.SegB = 0;
        n.PipeA = n.PipeB = null;
    }

    /// <summary>
    /// The pipeline for <paramref name="n"/> in segment state <paramref name="segment"/>: one of the last two, else made and kept as the newest.
    /// </summary>
    GpuPipeline PipelineFor(ref NativeMesh n, TerrainProgram p, int segment, DrawState state, AttachmentFormats formats, string label)
    {
        if (n.SegA == segment) return n.PipeA!.Value;
        if (n.SegB == segment)
        {
            (n.SegA, n.PipeA, n.SegB, n.PipeB) = (n.SegB, n.PipeB, n.SegA, n.PipeA);
            return n.PipeA!.Value;
        }
        var topology = p.P.Tessellated ? PrimitiveType.PatchList : PrimitiveType.Triangles;
        var pipeline = _gpu.Pipelines.Get(state.Pipeline(p.P, n.Layout!, topology, formats, label));
        (n.SegB, n.PipeB) = (n.SegA, n.PipeA);
        (n.SegA, n.PipeA) = (segment, pipeline);
        return pipeline;
    }

    #endregion

    #region Rock bake

    /// <summary>
    /// The impostor bake of TERRAIN-mode rocks.
    /// </summary>
    readonly TerrainRockBake _rockBake;

    /// <summary>
    /// Compiles the TERRAIN-mode rock impostor bake pipeline for <paramref name="formats"/> ahead of the first bake (<see cref="TerrainRockBake.Warm"/>).
    /// </summary>
    internal void WarmRockBake(AttachmentFormats formats) => _rockBake.Warm(formats);

    /// <summary>
    /// The vertex layout and buffers of a rock's mesh part for the bake program (<see cref="TerrainRockBake.Vertices"/>).
    /// </summary>
    internal (VertexLayout Layout, GpuBufferBinding[] Bindings) RockBakeVertices(DeviceBuffer vertices) => _rockBake.Vertices(vertices);

    /// <summary>
    /// Records one frame of a rock bake into <paramref name="cmd"/> (<see cref="TerrainRockBake.Record"/>).
    /// </summary>
    internal void RecordRockBake(IGpuCommandList cmd, AttachmentFormats formats, DrawState state, int row, float scale, float distance,
        in Matrix4x4 viewProjection, Vector3 eye, Vector3 dir, Vector3 right, Vector3 up, int pass, ImpostorBaker.Part[] parts) =>
        _rockBake.Record(cmd, formats, state, row, scale, distance, in viewProjection, eye, dir, right, up, pass, parts);

    /// <summary>
    /// True when the biome of parameter row <paramref name="row"/> has its layer textures resident now (the bake waits for it).
    /// </summary>
    internal bool CanBakeRock(int row) => _textures is { HasBiomes: true } t && t.IsResident(row);

    /// <summary>
    /// The identity of the biome's material for the atlas cache key (null: none). See <see cref="TerrainTextures.BiomeKey"/>.
    /// </summary>
    internal string? RockBiomeKey(int row) => _textures?.BiomeKey(row);

    /// <summary>
    /// The terrain's constants for a bake: the mesh material of the feature's biome <paramref name="row"/>, textured with normal maps, without the
    /// overlay and colour maps, the window or the far fade, nothing underwater.
    /// </summary>
    internal TerrainConstants BakeConstants(int row)
    {
        var c = BakeDefaults(row);
        if (_textures is { } t)
        {
            c.CellGrid = new Vector2(t.CellsX, t.CellsZ);
            var set = t.Textures;
            c.Diffuse = Index(set.Diffuse, BindlessKind.Texture2DArray, _standInArray);
            c.Normal = Index(set.Normal, BindlessKind.Texture2DArray, _standInArray);
            c.DiffuseMid = Index(set.DiffuseMid, BindlessKind.Texture2DArray, _standInArray);
            c.NormalMid = Index(set.NormalMid, BindlessKind.Texture2DArray, _standInArray);
            c.DiffuseHigh = Index(set.DiffuseHigh, BindlessKind.Texture2DArray, _standInArray);
            c.NormalHigh = Index(set.NormalHigh, BindlessKind.Texture2DArray, _standInArray);
            c.DiffuseFar = Index(set.DiffuseFar, BindlessKind.Texture2DArray, _standInArray);
            c.NormalFar = Index(set.NormalFar, BindlessKind.Texture2DArray, _standInArray);
            c.FarLod = set.FarLod;
            c.Params = Index(set.Params, BindlessKind.Texture2D, _standIn2D);
            c.Cells = Index(set.Cells, BindlessKind.UintTexture2D, _standInUInt);
            c.BlendMap = Index(set.BlendMap, BindlessKind.Texture2D, _standIn2D);
        }
        return c;
    }

    /// <summary>
    /// The bake's constants before the terrain's textures are bound: the stand-ins, the rock's biome row and the bake's switches.
    /// </summary>
    TerrainConstants BakeDefaults(int row)
    {
        return new TerrainConstants
        {
            CoarseRect = CoarseRect,
            CoarseCells = new Vector2(_coarseSize - 1f, _coarseSize - 1f),
            FineRect = FineRect,
            FineCells = new Vector2(_fine.Columns - 1f, _fine.Rows - 1f),
            FineBand = _fineBand,
            HasFine = 1,
            HeightCoarse = Index(_coarseTexture, BindlessKind.Texture2D, _standIn2D),
            HeightFine = Index(_fineTexture, BindlessKind.Texture2D, _standIn2D),
            PuddleHollowRect = PuddleHollow.None,
            PuddleHollow = _standIn2D,
            Diffuse = _standInArray,
            Normal = _standInArray,
            DiffuseMid = _standInArray,
            NormalMid = _standInArray,
            DiffuseHigh = _standInArray,
            NormalHigh = _standInArray,
            DiffuseFar = _standInArray,
            NormalFar = _standInArray,
            Height = _standInArray,
            Relief = _standIn2D,
            Params = _standIn2D,
            Cells = _standInUInt,
            BlendMap = _standIn2D,
            Overlay = _standIn2D,
            Colour = _standIn2D,
            Ground = _standIn2D,
            WorldColour = _standIn2D,
            Region = _lastRegion,
            CellGrid = _lastCellGrid,
            HeightNormals = 0,
            Feature = 1,
            FeatureBiome = row,
            SunColour = Vector3.One,
            AmbientSky = Vector3.One,
            AmbientGround = Vector3.One,
            WaterHeight = -1e6f,
            HalfWorld = (float)WorldLayout.HalfWorldSize,
            FarStart = 1e9f,
            FarEnd = 2e9f,
            Textured = 1,
            NormalMaps = 1,
            HasMaps = 0,
            MapState = 0,
            ReliefQuality = GroundRelief.Quality,
            FieldTiles = _standInUInt,
        };
    }

    /// <summary>
    /// What a rock's impostor needs of the terrain to fade as the terrain's mesh shader fades (<see cref="ImpostorRockPush"/>): the maps'
    /// bindless indices, the colour window, the world's half size and the two distances (80% and 100% of <paramref name="materialDistance"/>).
    /// <c>Flags</c> bit 0 ground map, 1 whole-world colour, 2 colour map.
    /// </summary>
    internal (Vector4 Region, uint Ground, uint WorldColour, uint Colour, float HalfWorld, float FarStart, float FarEnd,
        uint Flags) RockFarView(float materialDistance)
    {
        uint flags = 0, ground = _standIn2D, worldColour = _standIn2D, colour = _standIn2D;
        var region = Vector4.Zero;
        if (_textures is { HasBiomes: true } t)
        {
            var set = t.Textures;
            if (t.HasGround)
            {
                flags |= 1;
                ground = Index(set.Ground, BindlessKind.Texture2D, _standIn2D);
            }
            if (t.HasWorldColour)
            {
                flags |= 2;
                worldColour = Index(set.WorldColour, BindlessKind.Texture2D, _standIn2D);
            }
            if (t.MapState == 2)
            {
                flags |= 4;
                colour = Index(set.Colour, BindlessKind.Texture2D, _standIn2D);
                region = t.Region;
            }
        }
        return (region, ground, worldColour, colour, (float)WorldLayout.HalfWorldSize, materialDistance * 0.8f, materialDistance, flags);
    }

    #endregion
}