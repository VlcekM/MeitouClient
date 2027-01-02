using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Objects;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Profiling;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The grass in the traced sun's scene (docs/render-shadows.md "Traced sun"): a page's patch near the eye becomes a bottom-level structure of its
/// cards at rest, one rigid instance under a mask of its own (the probes never see it), built within a budget and dropped when unused; the patches
/// near the eye follow the drawn blades' sway (their vertices expanded again and their structures refitted each frame, <see cref="SwayReach"/>).
/// The blades live on the GPU only, so a kernel expands them (<see cref="Expand"/>); a blade in an interior mask collapses to a point. A card's
/// vertices are its corners in order, which is all a hit needs for its coordinates. Render thread only.
/// </summary>
sealed unsafe class TracedGrass : IDisposable
{
    /// <summary>
    /// How far from the eye, across the ground, pages are traced at least: the scene's reach (the grass drawn, within the traced sun's rays), no
    /// less than this (the lamps' shadows).
    /// </summary>
    public const float MinRange = 1200;

    /// <summary>
    /// The budget: structures built a frame (still bounded by <see cref="MaxBuildTriangles"/>).
    /// </summary>
    internal const int MaxBuilds = 8;

    /// <summary>
    /// The budget: weighted triangle-equivalent build cost a frame.
    /// </summary>
    internal const int MaxBuildTriangles = 65_000;

    /// <summary>
    /// Minimum frames between batch commits of newly built incremental grass patches into <see cref="_shown"/>, avoiding per-frame
    /// <c>top_reason=count</c> TLAS rebuilds during catch-up.
    /// </summary>
    const int StagedCommitInterval = 8;

    /// <summary>
    /// Stale/dropped entry accumulation threshold before <see cref="UpdateMap"/> performs a full clear-and-rebuild while its origin holds.
    /// </summary>
    const int MapFullRebuildStaleThreshold = 2048;

    /// <summary>
    /// The budget: the frames an unused structure is kept.
    /// </summary>
    internal const int KeepFrames = 600;

    /// <summary>
    /// The budget: the bytes held.
    /// </summary>
    internal const long MaxBytes = 2048L << 20;

    /// <summary>
    /// Most patches traced.
    /// </summary>
    public const int MaxInstances = 8192;

    /// <summary>
    /// Most blades of one patch (the first ones: the density's order keeps a prefix even).
    /// </summary>
    internal const int MaxBlades = 1 << 16;

    /// <summary>
    /// Most cards of one patch: the shared index buffer's size.
    /// </summary>
    internal const int MaxQuads = MaxBlades * 2;

    /// <summary>
    /// A card's corners.
    /// </summary>
    internal const int VerticesPerQuad = 4;

    /// <summary>
    /// A card's indices: two triangles.
    /// </summary>
    internal const int IndicesPerQuad = 6;

    /// <summary>
    /// Most masks a page's kernel takes.
    /// </summary>
    internal const int MaxCuts = 32;

    /// <summary>
    /// How far from the eye, across the ground, a patch's cards sway with the drawn blades. Past it the cards hold still: a few units of sway are not
    /// seen in a far shadow.
    /// </summary>
    internal const float SwayReach = 800;

    /// <summary>
    /// The triangles refitted a frame at most (nearest first); past them the cards hold still.
    /// </summary>
    internal const int MaxSwayTriangles = 350_000;

    /// <summary>
    /// World units: what a blade's own ray does not see of other cards (a card's sway from its traced copy, a twin on top of it).
    /// </summary>
    internal const float BlindRange = 4;

    /// <summary>
    /// World units: the fade to all other cards past <see cref="BlindRange"/>.
    /// </summary>
    internal const float BlindFade = 8;

    /// <summary>
    /// The sprite's alpha a hit keeps from.
    /// </summary>
    internal const float SpriteThreshold = 0.6f;

    /// <summary>
    /// How far from the eye, across the ground, pages are traced this frame.
    /// </summary>
    float _range = MinRange;

    /// <summary>
    /// The device the structures and buffers live on.
    /// </summary>
    readonly GpuContext _ctx;

    /// <summary>
    /// Shared scratch for this scene's builds.
    /// </summary>
    readonly AccelerationStructureScratch? _scratch;

    /// <summary>
    /// Compacted-size queries for static patches.
    /// </summary>
    readonly StaticBlasQueries _compaction;

    /// <summary>
    /// The expansion kernel's program.
    /// </summary>
    readonly GpuProgram _program;

    /// <summary>
    /// The expansion kernel's pipeline.
    /// </summary>
    readonly GpuComputePipeline _pipeline;

    /// <summary>
    /// The index buffer every patch shares (<see cref="CardIndices"/>).
    /// </summary>
    readonly DeviceBuffer _indices;

    /// <summary>
    /// Each patch's structure, by its key.
    /// </summary>
    readonly Dictionary<object, Entry> _entries = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// This frame's patches near the eye, nearest first.
    /// </summary>
    List<FoliageRenderer.RayGrassPatch> _patches = [];

    /// <summary>
    /// Worker output buffer swapped into <see cref="_patches"/> on completion of <see cref="_gatherJob"/>.
    /// </summary>
    List<FoliageRenderer.RayGrassPatch> _gatherInto = [];

    /// <summary>
    /// Reusable render-thread grass snapshot for background <see cref="FoliageRenderer.RunRayGrass"/> tasks.
    /// </summary>
    readonly FoliageRenderer.RayGrassSnapshot _gatherSnapshot = new();

    /// <summary>
    /// Reusable distance sorter for background <see cref="FoliageRenderer.RunRayGrass"/> tasks.
    /// </summary>
    readonly KeySort<float, FoliageRenderer.RayGrassPatch> _gatherSort = new();

    /// <summary>
    /// Background patch gather/sort job in flight (null when idle).
    /// </summary>
    Task<(int CellX, int CellZ, float Range, int Stamp, int DropVersion, string Reason, long Serial)>? _gatherJob;

    /// <summary>
    /// Monotonic generation incremented on <see cref="Release"/> to discard any in-flight gather from before reset.
    /// </summary>
    long _gatherSerial;

    /// <summary>
    /// Last <see cref="FoliageRenderer.RayGrassDropVersion"/> observed for immediate dropped-buffer reaping and re-gather.
    /// </summary>
    int _patchDropVersion = -1, _reapDropVersion = -1;

    /// <summary>
    /// Newly built incremental patches staged before batch commit into <see cref="_shown"/>.
    /// </summary>
    readonly List<(Entry Entry, int PatchIndex)> _stagedShown = [];

    /// <summary>
    /// Frame when <see cref="_shown"/> last received a batch of incremental grass patches.
    /// </summary>
    long _lastShownCommitFrame;

    /// <summary>
    /// The patches in this frame's scene, with their sprites, rise state, relief root sink, and coverage.
    /// </summary>
    readonly List<(Entry Entry, uint Sprite, float Sunk, uint Coverage, long Born, float Tallest, float BaseSink)> _shown = [];

    /// <summary>
    /// Sorts <see cref="_shown"/> (<see cref="ShownKey"/>).
    /// </summary>
    readonly KeySort<ulong, (Entry Entry, uint Sprite, float Sunk, uint Coverage, long Born, float Tallest, float BaseSink)> _shownSort = new();

    /// <summary>
    /// The keys of the entries unused for too long or orphaned by the grass store.
    /// </summary>
    readonly List<object> _stale = [];

    /// <summary>
    /// Reusable list for O(N log N) farthest-entry eviction in <see cref="MakeRoom"/>.
    /// </summary>
    readonly List<(float DistSq, object Key, Entry Entry)> _evictable = [];

    /// <summary>
    /// The entries swayed and refitted this frame.
    /// </summary>
    readonly List<Entry> _swayed = [];

    /// <summary>
    /// Newly expanded patches queued for batched BLAS building after a single compute-to-build barrier.
    /// </summary>
    readonly List<(object Key, Entry Entry, bool Updatable)> _pendingBuilds = [];

    /// <summary>
    /// The masks that may hold a card of the page being placed.
    /// </summary>
    readonly List<InteriorMaskCut> _pageCuts = [];

    /// <summary>
    /// Compact per-frame interior mask XZ spheres (Centre.X, Centre.Z, Radius^2, 0) and precomputed hashes, plus their union XZ bounds, so
    /// <see cref="CollectCuts(in FoliageRenderer.RayGrassPatch, IReadOnlyList{InteriorMaskCut})"/> avoids boxing and struct copies.
    /// </summary>
    Vector4[] _cutSpheres = [];

    /// <summary>
    /// See <see cref="_cutSpheres"/>.
    /// </summary>
    int[] _cutHashes = [];

    /// <summary>
    /// See <see cref="_cutSpheres"/>.
    /// </summary>
    int _cutCount;

    /// <summary>
    /// See <see cref="_cutSpheres"/>.
    /// </summary>
    float _cutMinX, _cutMinZ, _cutMaxX, _cutMaxZ;

    /// <summary>
    /// Bytes the entries' structures and vertices hold.
    /// </summary>
    long _bytes;

    /// <summary>
    /// The memory this scene can spend on grass structures this frame.
    /// </summary>
    long _budget = MaxBytes;

    /// <summary>
    /// The allowance's share left by the memory guard, which takes the grass structures' memory before it shortens any range (made on the first
    /// update).
    /// </summary>
    VramGuard.Yielder? _yielder;

    /// <summary>
    /// The tallest blade of this frame's patches.
    /// </summary>
    float _tallest;

    /// <summary>
    /// Outer patch-selection snap cell in XZ world units (matches <see cref="MapSnap"/>) and its half-diagonal pad so every page within range of
    /// the real eye stays included while the gathered patch set stays constant across frames inside a cell.
    /// </summary>
    internal const float GridSnap = MapSnap, GridPad = 363;

    /// <summary>
    /// Cached gather key for <see cref="_patches"/> so <see cref="FoliageRenderer.RayGrass"/> only re-scans and sorts when the snapped cell,
    /// range, grass/texture stamp or rising-page state changes.
    /// </summary>
    int _patchCellX, _patchCellZ, _patchStamp;

    /// <summary>
    /// Frame cooldown between <c>stamp</c>-only <see cref="GatherPatches"/> re-scans inside the same snapped cell and range.
    /// </summary>
    internal const int StampCooldownFrames = 12;

    /// <summary>
    /// Last frame <see cref="GatherPatches"/> checked <see cref="FoliageRenderer.RayGrassStamp"/>.
    /// </summary>
    long _patchStampFrame = long.MinValue;

    /// <summary>
    /// See <see cref="_patchCellX"/>.
    /// </summary>
    float _patchRange;

    /// <summary>
    /// See <see cref="_patchCellX"/>.
    /// </summary>
    bool _patchesValid;

    /// <summary>
    /// Fade-in duration (seconds) from <see cref="FoliageRenderer.AppearFade"/> for animating rising grass heights in <see cref="Emit"/>.
    /// </summary>
    float _appearFade;

    /// <summary>
    /// Indices into <see cref="_cachedInstances"/> whose patches were still rising when <see cref="_cachedInstances"/> was packed.
    /// </summary>
    readonly List<(int Index, long Born, float Tallest, float BaseSink)> _risingIndices = [];

    /// <summary>
    /// Cached steady-state grass block: valid when every patch in <see cref="_patches"/> is already built with matching blades/cuts and no
    /// eviction occurred, allowing <see cref="Update"/> to skip rescanning/sorting all patches and only update near swaying entries.
    /// </summary>
    bool _steadyValid;

    /// <summary>
    /// Whether <see cref="_pendingPatches"/> and <see cref="_shown"/> match <see cref="_patches"/> so budget-deferred patches can be built
    /// incrementally without rescanning all <see cref="_patches"/>.
    /// </summary>
    bool _incrementalValid;

    /// <summary>
    /// Missing patches deferred by the build budget among patches that still have resident neighbours.
    /// </summary>
    readonly Queue<int> _pendingPatches = new();

    /// <summary>
    /// First index of the all-missing suffix after <see cref="_pendingPatches"/>, or the patch count when none remains.
    /// </summary>
    int _pendingTail;

    /// <summary>
    /// Hash of the interior mask cuts (<see cref="_cutSpheres"/> and <see cref="_cutHashes"/>) for which <see cref="_steadyValid"/> holds.
    /// </summary>
    int _cutsHash, _steadyCutsHash;

    /// <summary>
    /// Memory budget for which <see cref="_steadyValid"/> was established (if budget grows later, previously deferred patches can now build).
    /// </summary>
    long _steadyBudget;

    /// <summary>
    /// Last frame <see cref="Evict"/> scanned <see cref="_entries"/>.
    /// </summary>
    long _lastEvictFrame;

    /// <summary>
    /// Subset of <see cref="_patches"/> within swaying reach of the current snapped cell, paired with each patch's cached <see cref="Entry"/>.
    /// </summary>
    readonly List<(int PatchIndex, Entry Entry)> _swayCandidates = [];

    /// <summary>
    /// Pre-packed TLAS instances and geometry records for <see cref="_shown"/> (relative to <see cref="_cachedEmitOrigin"/>) so <see cref="Emit"/>
    /// bulk-copies instead of rebuilding thousands of matrices and records every frame.
    /// </summary>
    InstanceRecord[] _cachedInstances = [];

    /// <summary>
    /// See <see cref="_cachedInstances"/>.
    /// </summary>
    GeometryRecord[] _cachedRecords = [];

    /// <summary>
    /// Number of valid entries in <see cref="_cachedInstances"/> and <see cref="_cachedRecords"/>, and the world origin they were baked relative to.
    /// </summary>
    int _cachedEmitCount;

    /// <summary>
    /// See <see cref="_cachedEmitCount"/>.
    /// </summary>
    Vector3 _cachedEmitOrigin;

    /// <summary>
    /// Whether <see cref="_cachedInstances"/> and <see cref="_cachedRecords"/> match the current sorted <see cref="_shown"/> list.
    /// </summary>
    bool _cachedEmitValid;

    /// <summary>
    /// Deduplicates page corners inserted into <see cref="_pages"/> so <see cref="Within"/> checks each page once instead of once per layer.
    /// </summary>
    readonly HashSet<Vector2> _pageSet = [];

    /// <summary>
    /// This frame's eye.
    /// </summary>
    Vector3 _eye;

    /// <summary>
    /// A patch's blades into its vertices, one group per 64: <c>blades[(first + b) * 2..]</c> is 2 uints (4 ushorts: page-local UNORM16 x, y, z and
    /// packed UNORM8 scale | yaw &lt;&lt; 8, as the blade program reads them), the card as that program places it with no sinking and with the sway of
    /// <c>sway</c> (length, phase, frequency, pageSize; a length of 0: at rest), relative to the corner (<c>x0, yMin, z0, ySpan</c>). A blade whose
    /// foot or top is in a mask's box leaves no area.
    /// </summary>
    public const string Expand = """
        #version 460
        layout(local_size_x = 64) in;
        layout(set = 0, binding = 0, std430) readonly buffer Blades { uint blades[]; };
        layout(set = 0, binding = 1, std430) writeonly buffer Vertices { float vertices[]; };
        layout(set = 0, binding = 2, std140) uniform Params
        {
            vec4 size;       // min width, max width, min height, max height
            vec4 corner;     // page origin (x0, yMin, z0) the vertices are relative to, and height span (yMax - yMin) in w
            vec4 sway;       // the top edge's sway: length, phase, frequency, and page size in w
            uvec4 counts;    // blades, cards a blade, mask boxes, the first blade
            mat4 toBox[32];
            vec4 boxMin[32];
            vec4 boxMax[32];
        } p;

        bool inMask(vec3 world)
        {
            for (uint i = 0u; i < p.counts.z; i++)
            {
                vec3 b = (p.toBox[i] * vec4(world, 1.0)).xyz;
                if (all(greaterThanEqual(b, p.boxMin[i].xyz)) && all(lessThanEqual(b, p.boxMax[i].xyz))) return true;
            }
            return false;
        }

        void main()
        {
            uint b = gl_GlobalInvocationID.x;
            if (b >= p.counts.x) return;
            uint at = (p.counts.w + b) * 2u;
            uint w0 = blades[at], w1 = blades[at + 1u];
            vec3 norm = vec3(float(w0 & 0xFFFFu), float(w0 >> 16u), float(w1 & 0xFFFFu)) * (1.0 / 65535.0);
            vec3 root = p.corner.xyz + norm * vec3(p.sway.w, p.corner.w, p.sway.w);
            uint sy = w1 >> 16u;
            float scale = float(sy & 255u) * (1.0 / 255.0);
            float baseYaw = float(sy >> 8u) * (6.2831853 / 255.0);
            float width = mix(p.size.x, p.size.y, scale), height = mix(p.size.z, p.size.w, scale);
            bool cut = inMask(root) || inMask(root + vec3(0.0, height, 0.0));
            for (uint q = 0u; q < p.counts.y; q++)
            {
                float yaw = baseYaw + (q == 1u ? 1.5707963 : 0.0);
                vec3 side = vec3(cos(yaw), 0.0, sin(yaw));
                for (uint c = 0u; c < 4u; c++)
                {
                    float u = float(c & 1u), v = float(c >> 1u);
                    vec3 place = cut ? root : root + side * (u - 0.5) * width + vec3(0.0, (1.0 - v) * height, 0.0);
                    if (!cut && v == 0.0) place.x += p.sway.x * sin(p.sway.y + root.x * p.sway.z);
                    uint to = ((b * p.counts.y + q) * 4u + c) * 3u;
                    vec3 local = place - p.corner.xyz;
                    vertices[to] = local.x;
                    vertices[to + 1u] = local.y;
                    vertices[to + 2u] = local.z;
                }
            }
        }
        """;

    /// <summary>
    /// The traced blades' map (<see cref="Map"/>): the finest level's cells across, their side in world units, how far the map's centre is
    /// snapped (its corner moves by this much), the offset added to a height before it is stored (so every stored height is a positive float, whose
    /// bits order as the heights do), and its levels (each a quarter of the one before, down to one cell).
    /// </summary>
    public const int MapSide = 512, MapLevels = 10;

    /// <summary>
    /// See <see cref="MapSide"/>.
    /// </summary>
    public const float MapCell = 16, MapSnap = 512, MapOffset = 100000;

    /// <summary>
    /// The map's cells over all its levels.
    /// </summary>
    static int MapTexels
    {
        get
        {
            int n = 0;
            for (int l = 0; l < MapLevels; l++) n += (MapSide >> l) * (MapSide >> l);
            return n;
        }
    }

    /// <summary>
    /// The traced blades' map as the lamps' cell classification reads it (<see cref="Map"/>): the buffer, its corner (x, z) in the world, the finest
    /// cell, the side in cells and the height offset.
    /// </summary>
    public readonly record struct MapView(GpuBuffer Buffer, Vector2 Origin, float Cell, int Side, float Offset);

    /// <summary>
    /// The traced blades' map, world-anchored round the eye (<see cref="MapSide"/> cells of <see cref="MapCell"/>, its corner snapped to
    /// <see cref="MapSnap"/>): per cell the highest top of a traced card over it, as the card stands in its structure (a swaying patch's widened
    /// by twice its sway, the sway it may take before the next rebuild), then the coarser levels each the largest of four. A card collapsed by an
    /// interior mask leaves nothing. Made again when the frame's traced patches or their structures change (<see cref="UpdateMap"/>). The lamps'
    /// pass asks it whether a blade can stand between a lamp and what a screen cell shows (docs/render-lights.md "Lamps among grass"); null while
    /// there is none.
    /// </summary>
    public MapView? Map => _mapReady && _map is not null ? new(_map.Handle, _mapOrigin, MapCell, MapSide, MapOffset) : null;

    /// <summary>
    /// The map (device memory, <see cref="MapTexels"/> uints), and per frame slot the list of the patches it is made from (upload memory).
    /// </summary>
    DeviceBuffer? _map;

    /// <summary>
    /// See <see cref="_map"/>.
    /// </summary>
    BufferAllocation[]? _mapPatches;

    /// <summary>
    /// The map's kernels: the cards into the finest level, a coarser level from the one before.
    /// </summary>
    readonly GpuProgram _markProgram, _mipProgram;

    /// <summary>
    /// See <see cref="_markProgram"/>.
    /// </summary>
    readonly GpuComputePipeline _markPipeline, _mipPipeline;

    /// <summary>
    /// What the map was last made from (<see cref="UpdateMap"/>), whether it holds the frame's patches, and its corner.
    /// </summary>
    int _mapKey;

    /// <summary>
    /// See <see cref="_mapKey"/>.
    /// </summary>
    bool _mapReady;

    /// <summary>
    /// See <see cref="_mapKey"/>.
    /// </summary>
    Vector2 _mapOrigin;

    /// <summary>
    /// World XZ centre of the current <see cref="_mapOrigin"/> window, held until the eye leaves a safe inner hysteresis box.
    /// </summary>
    float _mapCenterX, _mapCenterZ;

    /// <summary>
    /// Widening and total entries marked into the current incremental <see cref="Map"/> since the last full rebuild.
    /// </summary>
    float _mapWiden;

    /// <summary>
    /// See <see cref="_mapWiden"/>.
    /// </summary>
    int _mapMarkedCount;

    /// <summary>
    /// The largest sway of the frame's swaying patches.
    /// </summary>
    float _maxSway;

    /// <summary>
    /// A traced patch for the map's kernel: its vertices' address, its cards and its corner (std430: 32 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct MapPatch
    {
        public ulong Vertices;
        public uint Cards, Pad;
        public Vector4 Corner;
    }

    /// <summary>
    /// The map's kernels' constants: the map's corner (x, z), cell and side; the cards' widening and the height offset; a level's offsets and side.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct MapParams
    {
        public Vector4 Grid, Extra;
        public uint FineAt, At, Side, Pad;
    }

    /// <summary>
    /// The cards of the map's patches into its finest level (<see cref="Map"/>), a thread a card, a row of groups a patch.
    /// </summary>
    internal const string MarkSource = """
        #version 460
        #extension GL_EXT_buffer_reference : require
        #extension GL_EXT_buffer_reference_uvec2 : require
        #extension GL_EXT_scalar_block_layout : require
        layout(local_size_x = 64) in;
        layout(buffer_reference, scalar, buffer_reference_align = 4) readonly buffer Corners { vec3 v[]; };
        struct MapPatch { uvec2 vertices; uint cards; uint pad; vec4 corner; };
        layout(set = 0, binding = 0, std430) readonly buffer Patches { MapPatch patches[]; };
        layout(set = 0, binding = 1, std430) buffer Map { uint map[]; };
        layout(set = 0, binding = 2, std140) uniform Params
        {
            vec4 grid;    // the map's corner x, z, its cell, its side
            vec4 extra;   // x: the cards' widening, y: the height offset
            uvec4 level;
        } p;

        void main()
        {
            MapPatch page = patches[gl_WorkGroupID.y];
            uint card = gl_GlobalInvocationID.x;
            if (card >= page.cards) return;
            Corners corners = Corners(page.vertices);
            vec3 lo = corners.v[card * 4u], hi = lo;
            for (uint k = 1u; k < 4u; k++)
            {
                vec3 q = corners.v[card * 4u + k];
                lo = min(lo, q);
                hi = max(hi, q);
            }
            // A card in an interior mask is collapsed to its blade's foot (TracedGrass.Expand): it blocks nothing.
            if (all(lessThan(hi - lo, vec3(1e-4)))) return;
            lo += page.corner.xyz;
            hi += page.corner.xyz;
            int side = int(p.grid.w);
            ivec2 a = max(ivec2(floor((lo.xz - p.extra.x - p.grid.xy) / p.grid.z)), ivec2(0));
            ivec2 b = min(ivec2(floor((hi.xz + p.extra.x - p.grid.xy) / p.grid.z)), ivec2(side - 1));
            uint top = floatBitsToUint(max(hi.y + p.extra.y, 1e-30));
            for (int z = a.y; z <= b.y; z++)
                for (int x = a.x; x <= b.x; x++)
                    atomicMax(map[uint(z * side + x)], top);
        }
        """;

    /// <summary>
    /// A coarser level of the map: each cell the largest of the four under it.
    /// </summary>
    internal const string MipSource = """
        #version 460
        layout(local_size_x = 8, local_size_y = 8) in;
        layout(set = 0, binding = 0, std430) buffer Map { uint map[]; };
        layout(set = 0, binding = 1, std140) uniform Params
        {
            vec4 grid;
            vec4 extra;
            uvec4 level;   // x: the finer level's first cell, y: this level's, z: this level's side
        } p;

        void main()
        {
            uvec2 q = gl_GlobalInvocationID.xy;
            uint side = p.level.z;
            if (q.x >= side || q.y >= side) return;
            uint fine = side * 2u, at = p.level.x + q.y * 2u * fine + q.x * 2u;
            map[p.level.y + q.y * side + q.x] = max(max(map[at], map[at + 1u]), max(map[at + fine], map[at + fine + 1u]));
        }
        """;

    /// <summary>
    /// Makes the map (<see cref="Map"/>) again when what it holds changed: the frame's traced patches, a structure built again, the snapped corner
    /// or a larger widening; nothing to do on most frames. Both <see cref="TracedSunPass"/> and <see cref="LampShadowPass"/> read it while
    /// <see cref="GiScene"/> traces casters, so it is kept conservatively valid (never underestimating heights across dropped or exiting patches).
    /// Recorded after the frame's expansions, before the lamps' pass reads it.
    /// </summary>
    void UpdateMap(Func<IGpuCommandList> open)
    {
        if (_shown.Count == 0)
        {
            _mapReady = false;
            return;
        }

        float half = MapSide * MapCell / 2;
        float mapSlack = Math.Clamp(half - (_range + GridPad + 256f), MapSnap, 2048f);
        bool recenter = !_mapReady || _map is null
            || MathF.Abs(_eye.X - _mapCenterX) > mapSlack || MathF.Abs(_eye.Z - _mapCenterZ) > mapSlack;
        float centerX = recenter ? MathF.Floor(_eye.X / MapSnap) * MapSnap + MapSnap / 2 : _mapCenterX;
        float centerZ = recenter ? MathF.Floor(_eye.Z / MapSnap) * MapSnap + MapSnap / 2 : _mapCenterZ;
        var origin = new Vector2(centerX - half, centerZ - half);
        float rawWiden = 2 * _maxSway + 1;
        int setHash = 0, inMapCount = 0, newCount = 0;
        var shownSpan = CollectionsMarshal.AsSpan(_shown);
        for (int i = 0; i < shownSpan.Length; i++)
        {
            var entry = shownSpan[i].Entry;
            setHash ^= HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(entry), entry.Built);
            if (entry.InMap) inMapCount++;
            else newCount++;
        }

        int staleEntries = Math.Max(0, _mapMarkedCount - inMapCount);
        bool incremental = !recenter && rawWiden <= _mapWiden && staleEntries < MapFullRebuildStaleThreshold;
        float useWiden = incremental ? _mapWiden : MathF.Max(12f, MathF.Ceiling(rawWiden + 2f));
        int made = HashCode.Combine(origin, useWiden, _shown.Count, setHash);
        if (_mapReady && made == _mapKey) return;

        if (incremental && newCount == 0)
        {
            _mapKey = made;
            return;
        }

        _map ??= DeviceBuffer.Create(_ctx, (ulong)MapTexels * 4, BufferUse.Storage | BufferUse.TransferDst, "traced grass map");
        if (_mapPatches is null)
        {
            _mapPatches = new BufferAllocation[_ctx.Device.Frames.Count];
            for (int i = 0; i < _mapPatches.Length; i++)
            {
                _mapPatches[i] = _ctx.Device.Allocator.CreateBuffer((ulong)(MaxInstances * sizeof(MapPatch)), BufferUsageFlags.StorageBufferBit,
                    MemoryKind.Upload, "traced grass map patches");
            }
        }

        if (!incremental)
        {
            foreach (var e in _entries.Values) e.InMap = false;
            _mapMarkedCount = 0;
        }

        var upload = _mapPatches[_ctx.Frame.Slot];
        var patches = new Span<MapPatch>(upload.Mapped, MaxInstances);
        int count = 0, most = 0;
        for (int i = 0; i < shownSpan.Length; i++)
        {
            var entry = shownSpan[i].Entry;
            if (incremental && entry.InMap) continue;

            entry.InMap = true;
            _mapMarkedCount++;
            int cards = (int)(entry.Vertices.Size / (VerticesPerQuad * 12));
            if (cards == 0 || count >= MaxInstances) continue;
            patches[count++] = new MapPatch
            {
                Vertices = _ctx.Device.Address(entry.Vertices.Handle),
                Cards = (uint)cards,
                Corner = new Vector4(entry.Corner, 0),
            };
            most = Math.Max(most, cards);
        }

        if (incremental && count == 0)
        {
            (_mapKey, _mapReady, _mapOrigin, _mapCenterX, _mapCenterZ, _mapWiden) = (made, true, origin, centerX, centerZ, useWiden);
            return;
        }

        var cmd = (CommandList)open();
        var span = GiDiagnostics.Begin(_ctx, cmd);
        GiDiagnostics.Note(GiDiagText.GrassMap, incremental ? "incremental" : "full");
        cmd.Barrier(BarrierBatch.Full);   // the cards expanded this frame
        _ctx.MarkStep(cmd, "gi scene, grass map");
        if (!incremental)
        {
            cmd.FillBuffer(_map.Handle, 0, _map.Size, 0);
            cmd.Barrier(BarrierBatch.Full);
        }
        var parameters = new MapParams { Grid = new Vector4(origin, MapCell, MapSide), Extra = new Vector4(useWiden, MapOffset, 0, 0) };
        var mapInfo = new DescriptorBufferInfo(_ctx.Device.BufferAt(_map.Handle.Index), 0, _map.Size);
        var writes = stackalloc WriteDescriptorSet[3];
        if (count > 0)
        {
            var constants = _ctx.Frame.Constants.Write<MapParams>(new ReadOnlySpan<MapParams>(&parameters, 1), 256);
            var list = new DescriptorBufferInfo(_ctx.Device.BufferAt(upload.Index), 0, (ulong)(count * sizeof(MapPatch)));
            var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(constants.Handle.Index), constants.Offset, (ulong)sizeof(MapParams));
            writes[0] = Buffer(0, DescriptorType.StorageBuffer, &list);
            writes[1] = Buffer(1, DescriptorType.StorageBuffer, &mapInfo);
            writes[2] = Buffer(2, DescriptorType.UniformBuffer, &uniform);
            cmd.BindPipeline(_markPipeline);
            cmd.PushDescriptors(_markProgram, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 3), GpuBindPoint.Compute);
            cmd.Dispatch((uint)((most + 63) / 64), (uint)count);
        }

        uint fineAt = 0;
        for (int l = 1; l < MapLevels; l++)
        {
            int fineSide = MapSide >> (l - 1), side = MapSide >> l;
            uint at = fineAt + (uint)(fineSide * fineSide);
            cmd.Barrier(BarrierBatch.Full);
            parameters.FineAt = fineAt;
            parameters.At = at;
            parameters.Side = (uint)side;
            var constants = _ctx.Frame.Constants.Write<MapParams>(new ReadOnlySpan<MapParams>(&parameters, 1), 256);
            var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(constants.Handle.Index), constants.Offset, (ulong)sizeof(MapParams));
            writes[0] = Buffer(0, DescriptorType.StorageBuffer, &mapInfo);
            writes[1] = Buffer(1, DescriptorType.UniformBuffer, &uniform);
            cmd.BindPipeline(_mipPipeline);
            cmd.PushDescriptors(_mipProgram, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 2), GpuBindPoint.Compute);
            cmd.Dispatch((uint)((side + 7) / 8), (uint)((side + 7) / 8));
            fineAt = at;
        }
        cmd.Barrier(BarrierBatch.Full);
        GiDiagnostics.End(_ctx, span, GiDiag.GpuGrassMap, cmd);

        (_mapKey, _mapReady, _mapOrigin, _mapCenterX, _mapCenterZ, _mapWiden) = (made, true, origin, centerX, centerZ, useWiden);
    }

    /// <summary>
    /// A patch's structure and the vertices it is built over.
    /// </summary>
    sealed class Entry
    {
        /// <summary>
        /// The bottom level over the patch's cards.
        /// </summary>
        public required AccelerationStructure Blas;

        /// <summary>
        /// The cards' corners, relative to <see cref="Corner"/>.
        /// </summary>
        public required DeviceBuffer Vertices;

        /// <summary>
        /// The patch's record for the hit shaders (its sprite set each frame).
        /// </summary>
        public required GeometryRecord Record;

        /// <summary>
        /// The page's corner the vertices are relative to.
        /// </summary>
        public required Vector3 Corner;

        /// <summary>
        /// The patch's first blade in the arena (with <see cref="Corner"/>, a world-space total order stable across BLAS rebuilds).
        /// </summary>
        public required uint FirstBlade;

        /// <summary>
        /// Blades the structure was built over.
        /// </summary>
        public required int Blades;

        /// <summary>
        /// The hash of the masks the structure was built with.
        /// </summary>
        public required int CutHash;

        /// <summary>
        /// The cards' geometry over <see cref="Vertices"/>.
        /// </summary>
        public required TriangleGeometry Geometry;

        /// <summary>
        /// Whether the structure can be refitted (the patch sways).
        /// </summary>
        public required bool Updatable;

        /// <summary>
        /// The frame the structure was built.
        /// </summary>
        public long Built;

        /// <summary>
        /// The frame the patch was last shown.
        /// </summary>
        public long LastUsed;

        /// <summary>
        /// Whether this entry's cards are already recorded in the current <see cref="Map"/>.
        /// </summary>
        public bool InMap;

        /// <summary>
        /// Index in <see cref="_shown"/> and <see cref="_cachedInstances"/> when currently displayed (-1 when not shown).
        /// </summary>
        public int ShownIndex = -1;
    }

    /// <summary>
    /// The kernel's constants, as <see cref="Expand"/>'s <c>Params</c> reads them.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Params
    {
        /// <summary>
        /// Min width, max width, min height, max height.
        /// </summary>
        public Vector4 Size;

        /// <summary>
        /// What the vertices are relative to.
        /// </summary>
        public Vector4 Corner;

        /// <summary>
        /// The top edge's sway: length, phase, frequency.
        /// </summary>
        public Vector4 Sway;

        /// <summary>
        /// Blades to expand.
        /// </summary>
        public uint Blades;

        /// <summary>
        /// Cards a blade.
        /// </summary>
        public uint Cards;

        /// <summary>
        /// Mask boxes.
        /// </summary>
        public uint Cuts;

        /// <summary>
        /// The patch's first blade in the arena.
        /// </summary>
        public uint First;

        /// <summary>
        /// Each mask's world-to-box matrix.
        /// </summary>
        public fixed float ToBox[MaxCuts * 16];

        /// <summary>
        /// Each mask box's minimum corner.
        /// </summary>
        public fixed float BoxMin[MaxCuts * 4];

        /// <summary>
        /// Each mask box's maximum corner.
        /// </summary>
        public fixed float BoxMax[MaxCuts * 4];
    }

    /// <summary>
    /// The expansion kernel and the shared index buffer.
    /// </summary>
    /// <summary>
    /// The widest card of the frame's patches (world units).
    /// </summary>
    float _widest;

    /// <summary>
    /// The corners (x, z) of the frame's traced pages that hold blades.
    /// </summary>
    readonly List<Vector2> _pages = [];

    /// <summary>
    /// Whether a traced page with blades comes within <paramref name="radius"/> of <paramref name="centre"/> across the ground, a blade's reach
    /// from its foot more: false says no traced blade stands in that sphere.
    /// </summary>
    public bool Within(Vector3 centre, float radius)
    {
        float reach = radius + _widest + 2 * BlindRange, size = FoliageRenderer.RayGrassPageSize;
        foreach (var corner in _pages)
        {
            float dx = MathF.Max(MathF.Max(corner.X - centre.X, centre.X - corner.X - size), 0);
            float dz = MathF.Max(MathF.Max(corner.Y - centre.Z, centre.Z - corner.Y - size), 0);
            if (dx * dx + dz * dz <= reach * reach) return true;
        }
        return false;
    }

    public TracedGrass(GpuContext ctx) : this(ctx, null)
    {
    }

    /// <summary>
    /// Creates the renderer with the scene's shared build scratch.
    /// </summary>
    internal TracedGrass(GpuContext ctx, AccelerationStructureScratch? scratch)
    {
        this._ctx = ctx;
        _scratch = scratch;
        _compaction = new(ctx, MaxBuilds);
        _program = ctx.Shaders.Compute(Expand, "traced grass",
            [(0, DescriptorType.StorageBuffer), (1, DescriptorType.StorageBuffer), (2, DescriptorType.UniformBuffer)]);
        _pipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_program, "traced grass"));
        _indices = DeviceBuffer.Create(ctx, MaxQuads * IndicesPerQuad * 4ul, BufferUse.Index | BufferUse.RayInput, "traced grass indices");
        ctx.Uploads.Write(_indices, 0, MemoryMarshal.AsBytes(CardIndices()));
        _markProgram = ctx.Shaders.Compute(MarkSource, "traced grass map",
            [(0, DescriptorType.StorageBuffer), (1, DescriptorType.StorageBuffer), (2, DescriptorType.UniformBuffer)]);
        _markPipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_markProgram, "traced grass map"));
        _mipProgram = ctx.Shaders.Compute(MipSource, "traced grass map level", [(0, DescriptorType.StorageBuffer), (1, DescriptorType.UniformBuffer)]);
        _mipPipeline = ctx.Pipelines.Get(new ComputePipelineDesc(_mipProgram, "traced grass map level"));
    }

    /// <summary>
    /// The mask pass's constants (<see cref="GiScene.GrassRayParams"/>).
    /// </summary>
    public Vector4 RayParams => _shown.Count == 0 ? default : RayParamsFor(_reach, _tallest);

    /// <summary>
    /// The distance of the nearest patch of the frame without a structure (<see cref="float.MaxValue"/>: every one has its own).
    /// </summary>
    float _untraced = float.MaxValue;

    /// <summary>
    /// How far grass is traced in fact (<see cref="ReachTowards"/>).
    /// </summary>
    float _reach = MinRange;

    /// <summary>
    /// The reach the rays and the far grass's own shading (<c>uGrassRayReach</c>) go by, a step on from <paramref name="reach"/> towards the range,
    /// or towards the nearest patch without a structure. At the memory's limit the patches past some distance have none: told the whole range, the
    /// grass there had neither the rays' shade nor its own and read flat and bright. A step a frame, so that it does not jump as patches come and
    /// go. The patches' distances are the snapped eye's, off by up to <see cref="GridPad"/>.
    /// </summary>
    internal static float ReachTowards(float reach, float range, float untraced)
    {
        float target = MathF.Min(range, MathF.Max(untraced - GridPad, MinRange * 0.25f));
        return reach + (target - reach) * 0.1f;
    }

    /// <summary>
    /// How far from the eye, across the ground, pages are traced this frame: the scene's reach within <see cref="MinRange"/> and
    /// <see cref="MaxRange"/>.
    /// </summary>
    public float Range => _range;

    /// <summary>
    /// The mask pass's grass constants for a reach and the tallest blade traced.
    /// </summary>
    internal static Vector4 RayParamsFor(float range, float tallest) => new(range, tallest, BlindRange, BlindFade);

    /// <summary>
    /// The triangles refitted this frame (0: every structure is as it was, the scene's top level need not follow).
    /// </summary>
    public int SwayedTriangles { get; private set; }

    /// <summary>
    /// Weighted GPU BLAS build cost for a patch of <paramref name="triangles"/>: updatable structures cost more than static fast builds.
    /// </summary>
    internal static int BuildCostFor(int triangles, bool updatable) => updatable ? triangles * 3 + 5_000 : triangles * 2 + 4_000;

    /// <summary>
    /// Whether even a single static blade would exceed the frame's remaining build budget. A rejected larger patch alone cannot end the scan.
    /// </summary>
    internal static bool BuildsExhausted(int builds, int maxBuilds, int buildCost, int maxBuildCost, bool allowUrgentOne) =>
        builds >= maxBuilds || (!(allowUrgentOne && builds == 0) && maxBuildCost - buildCost < BuildCostFor(2, false));

    /// <summary>
    /// Origin used for both the worker's distance ordering and the render thread's bound on that order.
    /// </summary>
    internal static Vector3 GatherEye(int cellX, int cellZ, float height) => new((cellX + 0.5f) * GridSnap, height, (cellZ + 0.5f) * GridSnap);

    /// <summary>
    /// Upper bound on the distance of any resident patch in the worker's nearest-first order. Use the same page bounds and snapped cell as
    /// <see cref="FoliageRenderer.RunRayGrass"/>. Entries outside the new gather can only extend the scan.
    /// </summary>
    internal static float FarthestResident<T>(Dictionary<object, T> entries, Func<T, Vector3> cornerOf, int cellX, int cellZ, float range)
    {
        var eye = GatherEye(cellX, cellZ, 0);
        float farthest = -1;
        foreach (var entry in entries.Values)
        {
            var corner = cornerOf(entry);
            float distance = FoliageRenderer.BoxDistance(corner.X, corner.Z, FoliageRenderer.RayGrassPageSize, eye);
            if (distance < range + GridPad) farthest = MathF.Max(farthest, distance);
        }

        return farthest;
    }

    /// <summary>
    /// The patches near the eye that are not built yet, nearest first, within the frame's cost and count budgets; a built one whose blades or masks
    /// changed is built again. Returns the weighted BLAS build cost spent this frame.
    /// </summary>
    public int Update(Func<IGpuCommandList> open, FoliageRenderer foliage, Vector3 eye, long frame, IReadOnlyList<InteriorMaskCut> cuts,
        float reach, int maxBuilds = MaxBuilds, int maxBuildCost = MaxBuildTriangles, bool allowUrgentOne = true)
    {
        maxBuilds = Math.Clamp(maxBuilds, 0, MaxBuilds);
        maxBuildCost = Math.Max(maxBuildCost, 0);
        CompactPatches(open);
        _range = Math.Max(reach, MinRange);
        _eye = eye;
        _appearFade = foliage.AppearFade;
        _yielder ??= new(() => _bytes);
        _yielder.Follow(foliage.Guard);
        _budget = BudgetFor(_ctx.VideoMemoryBudget, _yielder.Share);
        if (_bytes >= _budget)
        {
            RefreshShownLastUsed(frame);
            MakeRoom(frame, -1);
        }

        _reach = ReachTowards(_reach, _range, _untraced);

        int dropVersion = foliage.RayGrassDropVersion;
        if (dropVersion != _reapDropVersion)
        {
            _reapDropVersion = dropVersion;
            ReapDroppedEntries();
        }

        string? gathered = GatherPatches(foliage, eye, frame);
        GiDiagnostics.Note(GiDiagText.GrassGather, gathered);
        PrepareCuts(cuts);
        if (gathered is not null || _cutsHash != _steadyCutsHash || _budget > _steadyBudget)
        {
            _steadyValid = false;
            _incrementalValid = false;
        }

        _swayed.Clear();
        _pendingBuilds.Clear();
        CommandList? list = null;
        if ((_steadyValid || _incrementalValid)
            && TryIncrementalOrSway(open, foliage, frame, cuts, maxBuilds, maxBuildCost, allowUrgentOne, ref list, out int fastSway,
                out int incBuilds, out int incTris, out int incCost, out bool committed))
        {
            RecordBuildsAndRefits(list);
            if (incBuilds > 0)
            {
                GiDiagnostics.Add(GiDiag.GrassBuilds, incBuilds);
                GiDiagnostics.Add(GiDiag.GrassBuildTriangles, incTris);
                _compaction.Flush(open);
            }
            if (committed)
            {
                UpdateMap(open);
                SortAndStampShown();
                _cachedEmitValid = false;
            }
            SwayedTriangles = fastSway;
            MaybeEvict(frame);
            NoteGrass(fast: !committed && incBuilds == 0);
            return incCost;
        }

        ClearShown();
        _stagedShown.Clear();
        _pages.Clear();
        _pageSet.Clear();
        _swayCandidates.Clear();
        _pendingPatches.Clear();
        _pendingTail = _patches.Count;
        _tallest = 0;
        _widest = 0;
        _maxSway = 0;
        _lastShownCommitFrame = frame;

        int swayTriangles = ShowPatches(open, foliage, frame, cuts, maxBuilds, maxBuildCost, allowUrgentOne, ref list, out int buildCost,
            out bool complete, out bool canIncrement);
        RecordBuildsAndRefits(list);

        _compaction.Flush(open);
        UpdateMap(open);
        // Emit grass instances in stable world-space order so neither orbiting nor rebuilding one swaying BLAS reshuffles the tail and defeats TLAS reuse/refit.
        SortAndStampShown();
        _cachedEmitValid = false;
        _steadyValid = complete;
        _incrementalValid = !complete && canIncrement;
        _steadyCutsHash = _cutsHash;
        _steadyBudget = _budget;
        SwayedTriangles = swayTriangles;
        MaybeEvict(frame);
        NoteGrass(fast: false);
        return buildCost;
    }

    /// <summary>
    /// Clears <see cref="_shown"/> and resets <see cref="Entry.ShownIndex"/> on each entry.
    /// </summary>
    void ClearShown()
    {
        var shown = CollectionsMarshal.AsSpan(_shown);
        for (int i = 0; i < shown.Length; i++) shown[i].Entry.ShownIndex = -1;
        _shown.Clear();
    }

    /// <summary>
    /// Sorts <see cref="_shown"/> into stable world-space order and stamps each entry's <see cref="Entry.ShownIndex"/>.
    /// </summary>
    void SortAndStampShown()
    {
        _shownSort.Sort(_shown, ShownKey);
        var shown = CollectionsMarshal.AsSpan(_shown);
        for (int i = 0; i < shown.Length; i++) shown[i].Entry.ShownIndex = i;
    }

    /// <summary>
    /// Emits one barrier after all <see cref="Expand"/> dispatches in <paramref name="list"/>, then records all new BLAS builds and sway refits,
    /// patching cached instance addresses in place when a sway replacement stays at the same <see cref="Entry.ShownIndex"/>.
    /// </summary>
    void RecordBuildsAndRefits(CommandList? list)
    {
        if (list is null || (_pendingBuilds.Count == 0 && _swayed.Count == 0)) return;

        list.Barrier(BarrierBatch.Full);

        if (_pendingBuilds.Count > 0)
        {
            _ctx.MarkStep(list, "gi scene, grass build");
            for (int i = 0; i < _pendingBuilds.Count; i++)
            {
                var (key, entry, updatable) = _pendingBuilds[i];
                var blas = AccelerationStructure.BuildBottom(_ctx.Device, list, new ReadOnlySpan<TriangleGeometry>(in entry.Geometry),
                    "traced grass", _scratch, updatable, fastBuild: !updatable && _ctx.Device.IsRadv, compactable: !updatable);
                if (!updatable)
                {
                    blas.ReleaseScratch();
                    _compaction.Enqueue(key, blas, "traced grass");
                }
                entry.Blas = blas;
                _bytes += (long)blas.Bytes;
                if (_cachedEmitValid && entry.ShownIndex >= 0 && entry.ShownIndex < _cachedEmitCount)
                {
                    _cachedInstances[entry.ShownIndex].Reference = blas.Address;
                    var rec = entry.Record;
                    var shownItem = _shown[entry.ShownIndex];
                    rec.AlphaTexture = shownItem.Sprite;
                    rec.Texture = shownItem.Coverage;
                    _cachedRecords[entry.ShownIndex] = rec;
                }
            }
            _pendingBuilds.Clear();
        }

        if (_swayed.Count > 0)
        {
            var span = GiDiagnostics.Begin(_ctx, list);
            _ctx.MarkStep(list, "gi scene, grass refit");
            foreach (var entry in _swayed) entry.Blas.RefitBottom(list, new ReadOnlySpan<TriangleGeometry>(in entry.Geometry));
            GiDiagnostics.End(_ctx, span, GiDiag.GpuGrassRefit, list);
        }
    }

    /// <summary>
    /// The GI diagnostics of the update: the gathering cell, the patches gathered and traced, whether it took the sway-only path, and the sway.
    /// </summary>
    void NoteGrass(bool fast)
    {
        if (!GiDiagnostics.Recording) return;

        GiDiagnostics.Set(GiDiag.GrassCellX, _patchCellX);
        GiDiagnostics.Set(GiDiag.GrassCellZ, _patchCellZ);
        GiDiagnostics.Set(GiDiag.GrassPatches, _patches.Count);
        GiDiagnostics.Set(GiDiag.GrassShown, _shown.Count);
        GiDiagnostics.Set(GiDiag.GrassFast, fast ? 1 : 0);
        GiDiagnostics.Set(GiDiag.GrassSwayed, _swayed.Count);
        GiDiagnostics.Set(GiDiag.GrassSwayTriangles, SwayedTriangles);
    }

    /// <summary>
    /// Next deferred patch, or the end of the gather when both the sparse queue and the contiguous suffix are exhausted.
    /// </summary>
    int NextPending => _pendingPatches.TryPeek(out int index) ? index : _pendingTail;

    /// <summary>
    /// Advances to the next deferred patch without moving the remaining indices.
    /// </summary>
    void ConsumePending()
    {
        if (!_pendingPatches.TryDequeue(out _)) _pendingTail++;
    }

    /// <summary>
    /// Builds deferred patches in gather order. Resolve cuts and check buffer lifetimes at the point of use, including for the unvisited suffix.
    /// </summary>
    void StagePending(Func<IGpuCommandList> open, FoliageRenderer foliage, long frame, IReadOnlyList<InteriorMaskCut> cuts,
        int maxBuilds, int maxBuildCost, bool allowUrgentOne, ref CommandList? list, ref int builds, ref int triangles, ref int buildCost)
    {
        if (_bytes >= _budget) return;

        var patches = CollectionsMarshal.AsSpan(_patches);
        while (_shown.Count + _stagedShown.Count < MaxInstances)
        {
            int patchIdx = NextPending;
            if (patchIdx >= patches.Length) break;

            ref readonly var patch = ref patches[patchIdx];
            if (patch.Key is FoliageGrassBuffer { Dropped: true })
            {
                ConsumePending();
                continue;
            }

            if (builds >= maxBuilds || _bytes >= _budget) break;

            int blades = Math.Min(patch.Blades, MaxBlades);
            int newTriangles = blades * (patch.Cross ? 2 : 1) * 2;
            int cost = BuildCostFor(newTriangles, Sways(in patch, _eye));
            if (buildCost + cost > maxBuildCost && !(allowUrgentOne && builds == 0)) break;

            int hash = CollectCuts(patch, cuts);
            builds++;
            triangles += newTriangles;
            buildCost += cost;
            if (_entries.TryGetValue(patch.Key, out var existing)) Drop(patch.Key, existing);

            var entry = Build(open, foliage, patch, blades, hash, frame, ref list);
            _stagedShown.Add((entry, patchIdx));
            ConsumePending();
        }
    }

    /// <summary>
    /// Fast per-frame update when the gathered patch set and interior cuts are unchanged: updates swaying patches in <see cref="_swayCandidates"/>
    /// and builds up to <paramref name="maxBuilds"/> / <paramref name="maxBuildCost"/> deferred entries from <see cref="NextPending"/> into
    /// <see cref="_stagedShown"/>, committing batches into <see cref="_shown"/> every <see cref="StagedCommitInterval"/> frames or on completion to
    /// avoid per-frame TLAS count rebuilds. Falls back to <see cref="ShowPatches"/> if any swaying candidate needs a rebuild or buffer is dropped.
    /// </summary>
    bool TryIncrementalOrSway(Func<IGpuCommandList> open, FoliageRenderer foliage, long frame, IReadOnlyList<InteriorMaskCut> cuts,
        int maxBuilds, int maxBuildCost, bool allowUrgentOne, ref CommandList? list, out int swayTriangles, out int builds, out int triangles,
        out int buildCost, out bool committed)
    {
        swayTriangles = 0;
        builds = 0;
        triangles = 0;
        buildCost = 0;
        committed = false;
        var patches = CollectionsMarshal.AsSpan(_patches);

        // Bail only if a sway candidate's underlying grass page buffer was dropped from the store.
        for (int i = 0; i < _swayCandidates.Count; i++)
        {
            var (patchIdx, _) = _swayCandidates[i];
            if (patches[patchIdx].Key is FoliageGrassBuffer { Dropped: true }) return false;
        }

        for (int i = _stagedShown.Count - 1; i >= 0; i--)
        {
            int idx = _stagedShown[i].PatchIndex;
            if (patches[idx].Key is FoliageGrassBuffer { Dropped: true }) _stagedShown.RemoveAt(i);
        }

        // Rebuild any swaying candidate in place when it enters SwayReach or changes blade count, without falling back to a full ShowPatches scan.
        for (int i = 0; i < _swayCandidates.Count; i++)
        {
            var (patchIdx, entry) = _swayCandidates[i];
            ref readonly var patch = ref patches[patchIdx];
            if (!Sways(in patch, _eye)) continue;

            int blades = Math.Min(patch.Blades, MaxBlades);
            if (entry.Updatable && entry.Blades == blades) continue;
            if (builds >= maxBuilds) continue;

            int newTriangles = blades * (patch.Cross ? 2 : 1) * 2;
            int cost = BuildCostFor(newTriangles, true);
            if (buildCost + cost > maxBuildCost && !(allowUrgentOne && builds == 0)) continue;
            if (_bytes >= _budget) continue;

            int hash = CollectCuts(patch, cuts);
            int shownIdx = entry.ShownIndex;
            bool keepInMap = entry.InMap && entry.Blades == blades && entry.CutHash == hash;
            builds++;
            triangles += newTriangles;
            buildCost += cost;
            entry.ShownIndex = -1;
            Drop(patch.Key, entry);
            var rebuilt = Build(open, foliage, patch, blades, hash, frame, ref list);
            rebuilt.InMap = keepInMap;
            rebuilt.ShownIndex = shownIdx;
            _swayCandidates[i] = (patchIdx, rebuilt);
            if (shownIdx >= 0 && shownIdx < _shown.Count)
            {
                var prev = _shown[shownIdx];
                _shown[shownIdx] = (rebuilt, prev.Sprite, prev.Sunk, prev.Coverage, prev.Born, prev.Tallest, prev.BaseSink);
            }
        }

        StagePending(open, foliage, frame, cuts, maxBuilds, maxBuildCost, allowUrgentOne, ref list, ref builds, ref triangles, ref buildCost);

        bool pending = NextPending < patches.Length;
        bool commitReady = _stagedShown.Count > 0
            && (_shown.Count == 0 || !pending || frame - _lastShownCommitFrame >= StagedCommitInterval);
        if (commitReady)
        {
            foreach (var (entry, patchIdx) in _stagedShown) ShowPatch(entry, patchIdx, in patches[patchIdx]);

            _stagedShown.Clear();
            _lastShownCommitFrame = frame;
            committed = true;
        }

        if (!pending && _stagedShown.Count == 0 && _shown.Count < MaxInstances)
        {
            _untraced = float.MaxValue;
            _steadyValid = true;
            _incrementalValid = false;
        }
        else if (pending)
        {
            _untraced = patches[NextPending].Distance;
        }

        int swayLimit = Math.Max(150_000, MaxSwayTriangles - buildCost * 3);
        float phase = foliage.RayGrassPhase;
        var candidates = CollectionsMarshal.AsSpan(_swayCandidates);
        for (int i = 0; i < candidates.Length; i++)
        {
            var (patchIdx, entry) = candidates[i];
            ref readonly var patch = ref patches[patchIdx];
            if (!Sways(in patch, _eye)) continue;

            int cards = patch.Cross ? 2 : 1, swayCost = entry.Blades * cards * 2;
            if (!entry.Updatable || entry.Built == frame || entry.Blades != Math.Min(patch.Blades, MaxBlades)
                || swayTriangles + swayCost > swayLimit)
                continue;

            CollectCuts(in patch, cuts);
            swayTriangles += swayCost;
            list ??= (CommandList)open();
            RecordExpand(list, foliage.RayGrassBlades, entry.Vertices, in patch, entry.Blades, cards,
                new Vector4(patch.Sway, phase, FoliageRenderer.RayGrassFrequency, 0));
            _swayed.Add(entry);
        }
        return true;
    }

    /// <summary>
    /// Stamps <see cref="Entry.LastUsed"/> on every shown and staged entry before eviction or budget trimming runs.
    /// </summary>
    void RefreshShownLastUsed(long frame)
    {
        var shown = CollectionsMarshal.AsSpan(_shown);
        for (int i = 0; i < shown.Length; i++) shown[i].Entry.LastUsed = frame;
        var staged = CollectionsMarshal.AsSpan(_stagedShown);
        for (int i = 0; i < staged.Length; i++) staged[i].Entry.LastUsed = frame;
    }

    /// <summary>
    /// Runs <see cref="Evict"/> periodically instead of scanning thousands of dictionary entries every frame.
    /// </summary>
    void MaybeEvict(long frame)
    {
        if (frame - _lastEvictFrame < 30 && _entries.Count <= _shown.Count + _stagedShown.Count + 128) return;

        RefreshShownLastUsed(frame);
        Evict(frame);
        _lastEvictFrame = frame;
    }

    /// <summary>
    /// Refreshes <see cref="_patches"/> on a <see cref="GridSnap"/> XZ grid (padded by <see cref="GridPad"/>) via a background snapshot/sort task
    /// whenever the cell, range, or grass stamp changes (throttled on <c>stamp</c>-only changes inside the same cell). Only the initial gather blocks;
    /// subsequent gathers run asynchronously without blocking the render thread.
    /// </summary>
    string? GatherPatches(FoliageRenderer foliage, Vector3 eye, long frame)
    {
        if (_gatherJob is { IsCompleted: true })
        {
            var done = _gatherJob.Result;
            _gatherJob = null;
            if (done.Serial == _gatherSerial)
            {
                (_patches, _gatherInto) = (_gatherInto, _patches);
                (_patchCellX, _patchCellZ, _patchRange, _patchStamp, _patchDropVersion, _patchesValid) =
                    (done.CellX, done.CellZ, done.Range, done.Stamp, done.DropVersion, true);
                _patchStampFrame = frame;
                return done.Reason;
            }
        }
        if (_gatherJob is not null) return null;

        int cellX = (int)MathF.Floor(eye.X / GridSnap), cellZ = (int)MathF.Floor(eye.Z / GridSnap);
        int dropVersion = foliage.RayGrassDropVersion;
        bool sameCellAndRange = _patchesValid && cellX == _patchCellX && cellZ == _patchCellZ && _range == _patchRange
            && dropVersion == _patchDropVersion;
        if (sameCellAndRange && frame - _patchStampFrame < StampCooldownFrames)
            return null;

        var snappedEye = GatherEye(cellX, cellZ, eye.Y);
        int stamp = foliage.RayGrassStamp(snappedEye, _range + GridPad);
        _patchStampFrame = frame;
        if (sameCellAndRange && stamp == _patchStamp)
            return null;

        string reason = !_patchesValid ? "first"
            : cellX != _patchCellX || cellZ != _patchCellZ ? "cell"
            : _range != _patchRange ? "range"
            : "stamp";
        foliage.PrepareRayGrass(snappedEye, _range, GridPad, _gatherSnapshot);
        var snapshot = _gatherSnapshot;
        var into = _gatherInto;
        var sort = _gatherSort;
        float range = _range;
        long serial = _gatherSerial;
        _gatherJob = Task.Run(() =>
        {
            FoliageRenderer.RunRayGrass(snapshot, into, sort);
            return (cellX, cellZ, range, stamp, dropVersion, reason, serial);
        });
        if (_patchesValid) return null;

        var first = _gatherJob.Result;
        _gatherJob = null;
        (_patches, _gatherInto) = (_gatherInto, _patches);
        (_patchCellX, _patchCellZ, _patchRange, _patchStamp, _patchDropVersion, _patchesValid) =
            (first.CellX, first.CellZ, first.Range, first.Stamp, first.DropVersion, true);
        return first.Reason;
    }

    /// <summary>
    /// Drops entries whose backing <see cref="FoliageGrassBuffer"/> was freed by the grass store so they never remain emitted in the TLAS.
    /// </summary>
    void ReapDroppedEntries()
    {
        _stale.Clear();
        foreach (var key in _entries.Keys)
            if (key is FoliageGrassBuffer { Dropped: true }) _stale.Add(key);
        foreach (var key in _stale) Drop(key, _entries[key]);
    }

    /// <summary>
    /// Deterministic world-space order for <see cref="_shown"/> (<see cref="Entry.Corner"/> XZ, then <see cref="Entry.FirstBlade"/>), invariant
    /// across camera turns and single-patch BLAS rebuilds.
    /// </summary>
    static ulong ShownKey((Entry Entry, uint Sprite, float Sunk, uint Coverage, long Born, float Tallest, float BaseSink) shown)
    {
        ulong column = (ulong)MathF.Round((shown.Entry.Corner.X + WorldLayout.HalfWorldSize) / FoliageRenderer.RayGrassPageSize);
        ulong row = (ulong)MathF.Round((shown.Entry.Corner.Z + WorldLayout.HalfWorldSize) / FoliageRenderer.RayGrassPageSize);
        return column << 48 | row << 32 | shown.Entry.FirstBlade;
    }

    /// <summary>
    /// The per-scene allowance for traced grass structures and vertices: <paramref name="share"/> of 8 % of the memory budget, at most
    /// <see cref="MaxBytes"/> (the share the memory guard leaves, <see cref="VramGuard.YieldShare"/>).
    /// </summary>
    internal static long BudgetFor(ulong budget, float share)
    {
        long cap = budget == 0 ? MaxBytes : Math.Min(MaxBytes, (long)(budget * 8 / 100));
        return (long)(cap * share);
    }

    /// <summary>
    /// Computes how far a patch's blades still sit below the ground while rising in (0 once fully risen).
    /// </summary>
    float SunkAt(long born, float tallest, long now)
    {
        if (_appearFade <= 0f) return 0f;
        float x = (now - born) / (_appearFade * 1000f);
        if (x >= 1f) return 0f;
        x = Math.Max(x, 0f);
        float gain = x * x * (3f - 2f * x);
        return (1f - gain) * tallest;
    }

    /// <summary>
    /// The frame's patches as rigid instances, bulk-copied from a cached sorted pack (rebuilt only when <see cref="_shown"/> changes, with only
    /// still-rising patches updated per frame).
    /// </summary>
    public void Emit(List<InstanceRecord> instances, List<GeometryRecord> records, Vector3 origin, int maxInstances, int maxRecords)
    {
        int avail = Math.Min(_shown.Count, Math.Min(maxInstances - instances.Count, maxRecords - records.Count));
        if (avail <= 0) return;

        long now = _appearFade > 0f ? Environment.TickCount64 : 0;
        if (!_cachedEmitValid)
        {
            int n = _shown.Count;
            if (_cachedInstances.Length < n)
            {
                int cap = Math.Max(n, Math.Max(_cachedInstances.Length * 2, 256));
                _cachedInstances = new InstanceRecord[cap];
                _cachedRecords = new GeometryRecord[cap];
            }
            _risingIndices.Clear();
            var shown = CollectionsMarshal.AsSpan(_shown);
            for (int i = 0; i < n; i++)
            {
                var (entry, sprite, sunk, coverage, born, tallest, baseSink) = shown[i];
                if (_appearFade > 0f && born > 0)
                {
                    float rise = SunkAt(born, tallest, now);
                    sunk = rise + baseSink;
                    if (rise > 0f) _risingIndices.Add((i, born, tallest, baseSink));
                }
                var world = Matrix4x4.CreateTranslation(entry.Corner - origin - new Vector3(0, sunk, 0));
                _cachedInstances[i] = InstanceRecord.Of(world, (uint)i, TracedSunShaders.Grass, entry.Blas.Address);
                var record = entry.Record;
                record.AlphaTexture = sprite;
                record.Texture = coverage;
                _cachedRecords[i] = record;
            }
            _cachedEmitCount = n;
            _cachedEmitOrigin = origin;
            _cachedEmitValid = true;
        }
        else if (_risingIndices.Count > 0)
        {
            var shown = CollectionsMarshal.AsSpan(_shown);
            for (int k = _risingIndices.Count - 1; k >= 0; k--)
            {
                var (idx, born, tallest, baseSink) = _risingIndices[k];
                float rise = SunkAt(born, tallest, now);
                _cachedInstances[idx].Transform[7] = shown[idx].Entry.Corner.Y - _cachedEmitOrigin.Y - (rise + baseSink);
                if (rise <= 0f) _risingIndices.RemoveAt(k);
            }
        }

        int count = Math.Min(avail, _cachedEmitCount);
        int instStart = instances.Count, recStart = records.Count;
        CollectionsMarshal.SetCount(instances, instStart + count);
        CollectionsMarshal.SetCount(records, recStart + count);
        var dstInst = CollectionsMarshal.AsSpan(instances).Slice(instStart, count);
        var dstRec = CollectionsMarshal.AsSpan(records).Slice(recStart, count);
        _cachedRecords.AsSpan(0, count).CopyTo(dstRec);

        var shift = _cachedEmitOrigin - origin;
        uint firstRecU = (uint)recStart;
        if (shift == Vector3.Zero)
        {
            for (int i = 0; i < count; i++)
            {
                var r = _cachedInstances[i];
                r.CustomIndexAndMask += firstRecU;
                dstInst[i] = r;
            }
        }
        else
        {
            float sx = shift.X, sy = shift.Y, sz = shift.Z;
            for (int i = 0; i < count; i++)
            {
                var r = _cachedInstances[i];
                r.Transform[3] += sx;
                r.Transform[7] += sy;
                r.Transform[11] += sz;
                r.CustomIndexAndMask += firstRecU;
                dstInst[i] = r;
            }
        }
    }

    /// <summary>
    /// The traced sun went off: its structures go (the kernel and the indices stay for the next time).
    /// </summary>
    public void Release()
    {
        _gatherSerial++;
        if (_gatherJob is not null)
        {
            _gatherJob.Wait();
            _gatherJob = null;
        }
        _mapReady = false;
        _patchesValid = false;
        _steadyValid = false;
        _incrementalValid = false;
        _pendingPatches.Clear();
        _pendingTail = 0;
        _stagedShown.Clear();
        _cachedEmitValid = false;
        _cachedEmitCount = 0;
        _patches.Clear();
        _swayCandidates.Clear();
        _pages.Clear();
        _pageSet.Clear();
        ClearShown();
        foreach (var key in _entries.Keys.ToArray()) Drop(key, _entries[key]);
    }

    /// <summary>
    /// The structures held, traced and swaying this frame, for the console.
    /// </summary>
    public string Describe()
    {
        string held = $"{_entries.Count} grass structures ({_bytes / (1024 * 1024)} MB), {_shown.Count} traced";
        string swaying = $"{_swayed.Count} swaying ({SwayedTriangles / 1000}k triangles)";

        return held + ", " + swaying;
    }

    /// <summary>
    /// The structures, the shared index buffer and the kernel go.
    /// </summary>
    public void Dispose()
    {
        _gatherJob?.Wait();
        _gatherJob = null;
        foreach (var e in _entries.Values)
        {
            e.Blas.Dispose();
            e.Vertices.Dispose();
        }

        _entries.Clear();
        _compaction.Dispose();
        _yielder?.Dispose();
        _indices.Dispose();
        _map?.Dispose();
        foreach (var upload in _mapPatches ?? []) _ctx.Device.DeferFree(upload);
        _ctx.Shaders.Dispose(_program);
        _ctx.Shaders.Dispose(_markProgram);
        _ctx.Shaders.Dispose(_mipProgram);
    }

    /// <summary>
    /// Two triangles a card, over its corners in order (u the first bit, v the second).
    /// </summary>
    internal static uint[] CardIndices()
    {
        var list = new uint[MaxQuads * IndicesPerQuad];
        for (int q = 0; q < MaxQuads; q++)
        {
            uint b = (uint)(q * VerticesPerQuad);
            list[q * 6] = b;
            list[q * 6 + 1] = b + 1;
            list[q * 6 + 2] = b + 3;
            list[q * 6 + 3] = b;
            list[q * 6 + 4] = b + 3;
            list[q * 6 + 5] = b + 2;
        }

        return list;
    }

    /// <summary>
    /// Commits a resident or staged entry from the same gather. Its sorted distance is already the distance from the cell centre to its page.
    /// </summary>
    void ShowPatch(Entry entry, int index, in FoliageRenderer.RayGrassPatch patch)
    {
        _shown.Add((entry, patch.Sprite, patch.Sunk, patch.Coverage, patch.Born, patch.Size.W, patch.BaseSink));
        if (patch.Sway != 0f && patch.Distance <= SwayReach + GridPad) _swayCandidates.Add((index, entry));

        var corner = new Vector2(patch.Corner.X, patch.Corner.Z);
        if (patch.Blades > 0 && _pageSet.Add(corner)) _pages.Add(corner);
        _tallest = MathF.Max(_tallest, patch.Size.W);
        _widest = MathF.Max(_widest, patch.Size.Y);
        _maxSway = MathF.Max(_maxSway, MathF.Abs(patch.Sway));
    }

    /// <summary>
    /// Each patch of the frame shown, built when due and in budget, its cards expanded again with the sway when it sways and its structure can
    /// follow; <paramref name="list"/> is opened for the first sway. Sets <paramref name="complete"/> when every eligible patch is built and up to
    /// date so subsequent frames inside the same snapped cell can take the fast sway-only path. Returns the triangles to refit.
    /// </summary>
    int ShowPatches(Func<IGpuCommandList> open, FoliageRenderer foliage, long frame, IReadOnlyList<InteriorMaskCut> cuts, int maxBuilds,
        int maxBuildCost, bool allowUrgentOne, ref CommandList? list, out int buildCost, out bool complete, out bool canIncrement)
    {
        int builds = 0, triangles = 0, swayTriangles = 0;
        buildCost = 0;
        bool budgetFull = false;
        complete = true;
        canIncrement = true;
        _untraced = float.MaxValue;
        float phase = foliage.RayGrassPhase;
        float farthest = _entries.Count < _patches.Count
            ? FarthestResident(_entries, static e => e.Corner, _patchCellX, _patchCellZ, _patchRange)
            : float.MaxValue;

        var patches = CollectionsMarshal.AsSpan(_patches);
        for (int i = 0; i < patches.Length; i++)
        {
            ref readonly var patch = ref patches[i];
            if (patch.Key is FoliageGrassBuffer { Dropped: true }) continue;
            if (_shown.Count >= MaxInstances)
            {
                _untraced = MathF.Min(_untraced, patch.Distance);
                break;
            }

            // Only unseen, missing patches remain. They would all defer, so keep their range without walking it or materialising the indices.
            bool exhausted = BuildsExhausted(builds, maxBuilds, buildCost, maxBuildCost, allowUrgentOne);
            if (patch.Distance > farthest && exhausted)
            {
                complete = false;
                if (budgetFull) canIncrement = false;
                else _pendingTail = i;
                _untraced = MathF.Min(_untraced, patch.Distance);
                break;
            }

            bool pending = exhausted && patch.Key is FoliageGrassBuffer { EverTraced: false };
            var entry = pending ? null : Current(open, foliage, in patch, cuts, frame, maxBuilds, maxBuildCost, allowUrgentOne,
                ref list, ref builds, ref triangles, ref buildCost, ref budgetFull, out pending);
            if (pending)
            {
                complete = false;

                // The incremental queue only adds missing patches. Retry replacements of shown entries in the full scan.
                if (entry is null && !budgetFull) _pendingPatches.Enqueue(i);
                else canIncrement = false;
            }
            if (entry is null)
            {
                _untraced = MathF.Min(_untraced, patch.Distance);
                continue;
            }

            ShowPatch(entry, i, in patch);

            // Current left this patch's masks in pageCuts. A structure built this frame stands as built; a held one of another blade count does not
            // match the arena any more.
            int cards = patch.Cross ? 2 : 1, swayCost = entry.Blades * cards * 2;
            int swayLimit = Math.Max(150_000, MaxSwayTriangles - buildCost * 3);
            if (!Sways(in patch, _eye) || !entry.Updatable || entry.Built == frame || entry.Blades != Math.Min(patch.Blades, MaxBlades)
                || swayTriangles + swayCost > swayLimit)
                continue;

            swayTriangles += swayCost;
            list ??= (CommandList)open();
            RecordExpand(list, foliage.RayGrassBlades, entry.Vertices, in patch, entry.Blades, cards,
                new Vector4(patch.Sway, phase, FoliageRenderer.RayGrassFrequency, 0));
            _swayed.Add(entry);
        }

        GiDiagnostics.Add(GiDiag.GrassBuilds, builds);
        GiDiagnostics.Add(GiDiag.GrassBuildTriangles, triangles);
        return swayTriangles;
    }

    /// <summary>
    /// Whether the patch's cards follow the drawn blades' sway (within <see cref="SwayReach"/> in 3D from <paramref name="eye"/>, so a high zoomed-out
    /// camera stops refitting sub-pixel sway).
    /// </summary>
    internal static bool Sways(in FoliageRenderer.RayGrassPatch patch, Vector3 eye)
    {
        if (patch.Sway == 0) return false;

        float size = FoliageRenderer.RayGrassPageSize;
        float dx = MathF.Max(MathF.Max(patch.Corner.X - eye.X, eye.X - (patch.Corner.X + size)), 0);
        float dz = MathF.Max(MathF.Max(patch.Corner.Z - eye.Z, eye.Z - (patch.Corner.Z + size)), 0);
        float d2 = dx * dx + dz * dz;
        if (d2 >= SwayReach * SwayReach) return false;

        float dy = MathF.Max(MathF.Max(patch.Corner.Y - eye.Y, eye.Y - (patch.Corner.Y + patch.YSpan)), 0);
        return d2 + dy * dy < SwayReach * SwayReach;
    }

    /// <summary>
    /// The patch's entry: its own when its blades and masks are those it was built over, else built again when the frame's budget allows (the old
    /// one, or none, until then).
    /// </summary>
    Entry? Current(Func<IGpuCommandList> open, FoliageRenderer foliage, in FoliageRenderer.RayGrassPatch patch, IReadOnlyList<InteriorMaskCut> cuts,
        long frame, int maxBuilds, int maxBuildCost, bool allowUrgentOne, ref CommandList? list, ref int builds, ref int triangles,
        ref int buildCost, ref bool budgetFull, out bool pending)
    {
        pending = false;
        int blades = Math.Min(patch.Blades, MaxBlades);
        int hash = CollectCuts(patch, cuts);
        bool have = _entries.TryGetValue(patch.Key, out var entry);

        // MakeRoom must leave this patch alive until we either return it or replace it. Its corner can be farther than its page bounds.
        if (have) entry!.LastUsed = frame;

        // A patch come within the sway's reach is built again to be refittable.
        if (have && entry!.Blades == blades && entry.CutHash == hash && (entry.Updatable || !Sways(patch, _eye))) return entry;

        int newTriangles = blades * (patch.Cross ? 2 : 1) * 2;
        int cost = BuildCostFor(newTriangles, Sways(in patch, _eye));
        if (builds >= maxBuilds || (buildCost + cost > maxBuildCost && !(allowUrgentOne && builds == 0)))
        {
            pending = true;
            return entry;   // the old one holds until there is budget
        }

        // At the memory's limit the nearest patches keep theirs: the patches come nearest first, so once MakeRoom cannot evict anything for one
        // patch, no further patch can evict anything either (avoid O(N^2) MakeRoom scans and keep steady state valid until eye/budget changes).
        if (_bytes >= _budget)
        {
            if (budgetFull || !MakeRoom(frame, patch.Distance))
            {
                budgetFull = true;
                return entry;
            }
        }

        builds++;
        triangles += newTriangles;
        buildCost += cost;
        if (have) Drop(patch.Key, entry!);

        return Build(open, foliage, patch, blades, hash, frame, ref list);
    }

    /// <summary>
    /// Reaps any entries orphaned by the grass store, then drops the farthest structures that no patch nearer than <paramref name="distance"/>
    /// has asked for this frame in a single O(N log N) pass until memory is under <see cref="_budget"/>.
    /// </summary>
    bool MakeRoom(long frame, float distance)
    {
        _stale.Clear();
        foreach (var (key, e) in _entries)
            if (key is FoliageGrassBuffer b && b.Dropped) _stale.Add(key);
        foreach (var key in _stale) Drop(key, _entries[key]);
        if (_bytes < _budget) return true;

        _evictable.Clear();
        float farSq = distance >= 0f ? distance * distance : -1f;
        foreach (var (key, e) in _entries)
        {
            if (e.LastUsed == frame) continue;

            float dx = e.Corner.X - _eye.X, dz = e.Corner.Z - _eye.Z;
            float dSq = dx * dx + dz * dz;
            if (dSq > farSq) _evictable.Add((dSq, key, e));
        }

        _evictable.Sort(static (a, b) => b.DistSq.CompareTo(a.DistSq));
        for (int i = 0; i < _evictable.Count && _bytes >= _budget; i++)
            Drop(_evictable[i].Key, _evictable[i].Entry);

        return _bytes < _budget;
    }

    /// <summary>
    /// Extracts this frame's interior masks once into compact XZ spheres, hashes and union bounds so patch tests run in O(1) for non-overlapping
    /// pages and without enumerator boxing.
    /// </summary>
    void PrepareCuts(IReadOnlyList<InteriorMaskCut> cuts)
    {
        int count = cuts.Count;
        _cutCount = count;
        if (count == 0)
        {
            _cutsHash = 0;
            return;
        }

        if (_cutSpheres.Length < count)
        {
            _cutSpheres = new Vector4[count];
            _cutHashes = new int[count];
        }

        var hash = new HashCode();
        hash.Add(count);
        float minX = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            var cut = cuts[i];
            float r = cut.Radius;
            _cutSpheres[i] = new Vector4(cut.Centre.X, cut.Centre.Z, r * r, 0);
            int ch = cut.GetHashCode();
            _cutHashes[i] = ch;
            hash.Add(ch);
            minX = MathF.Min(minX, cut.Centre.X - r);
            minZ = MathF.Min(minZ, cut.Centre.Z - r);
            maxX = MathF.Max(maxX, cut.Centre.X + r);
            maxZ = MathF.Max(maxZ, cut.Centre.Z + r);
        }

        _cutMinX = minX;
        _cutMinZ = minZ;
        _cutMaxX = maxX;
        _cutMaxZ = maxZ;
        _cutsHash = hash.ToHashCode();
    }

    /// <summary>
    /// The masks that may hold a card of this page, into <see cref="_pageCuts"/>, and their hash.
    /// </summary>
    int CollectCuts(in FoliageRenderer.RayGrassPatch patch, IReadOnlyList<InteriorMaskCut> cuts)
    {
        _pageCuts.Clear();
        int count = _cutCount;
        if (count == 0) return 0;

        float x0 = patch.Corner.X, z0 = patch.Corner.Z, size = FoliageRenderer.RayGrassPageSize;
        if (x0 + size < _cutMinX || x0 > _cutMaxX || z0 + size < _cutMinZ || z0 > _cutMaxZ) return 0;

        float x1 = x0 + size, z1 = z0 + size;
        var hash = new HashCode();
        for (int i = 0; i < count; i++)
        {
            var s = _cutSpheres[i];
            float dx = MathF.Max(MathF.Max(x0 - s.X, s.X - x1), 0);
            float dz = MathF.Max(MathF.Max(z0 - s.Y, s.Y - z1), 0);
            if (dx * dx + dz * dz > s.Z) continue;

            _pageCuts.Add(cuts[i]);
            hash.Add(_cutHashes[i]);
            if (_pageCuts.Count >= MaxCuts) break;
        }

        return _pageCuts.Count == 0 ? 0 : hash.ToHashCode();
    }

    /// <summary>
    /// The masks that may hold a card of this page, into <paramref name="into"/> (at most <see cref="MaxCuts"/>), and their hash.
    /// </summary>
    internal static int CollectCuts(in FoliageRenderer.RayGrassPatch patch, IReadOnlyList<InteriorMaskCut> cuts, List<InteriorMaskCut> into)
    {
        into.Clear();
        int count = cuts.Count;
        if (count == 0) return 0;

        var hash = new HashCode();
        for (int i = 0; i < count; i++)
        {
            var cut = cuts[i];
            if (!Reaches(in cut, patch.Corner, FoliageRenderer.RayGrassPageSize)) continue;

            into.Add(cut);
            hash.Add(cut);
            if (into.Count >= MaxCuts) break;
        }

        return hash.ToHashCode();
    }

    /// <summary>
    /// Whether the page's square reaches the mask's sphere.
    /// </summary>
    static bool Reaches(in InteriorMaskCut cut, Vector3 corner, float size)
    {
        float dx = MathF.Max(MathF.Max(corner.X - cut.Centre.X, cut.Centre.X - corner.X - size), 0);
        float dz = MathF.Max(MathF.Max(corner.Z - cut.Centre.Z, cut.Centre.Z - corner.Z - size), 0);

        return dx * dx + dz * dz <= cut.Radius * cut.Radius;
    }

    /// <summary>
    /// Expands the patch's cards into <paramref name="list"/> and queues its BLAS build for batched execution in <see cref="RecordBuildsAndRefits"/>.
    /// </summary>
    Entry Build(Func<IGpuCommandList> open, FoliageRenderer foliage, in FoliageRenderer.RayGrassPatch patch, int blades, int hash, long frame,
        ref CommandList? list)
    {
        int cards = patch.Cross ? 2 : 1, quads = blades * cards;
        var vertices = DeviceBuffer.Create(_ctx, (ulong)quads * VerticesPerQuad * 12, BufferUse.Storage | BufferUse.RayInput, "traced grass vertices");
        var cmd = list ??= (CommandList)open();
        bool updatable = Sways(patch, _eye);
        var sway = updatable ? new Vector4(patch.Sway, foliage.RayGrassPhase, FoliageRenderer.RayGrassFrequency, 0) : default;
        RecordExpand(cmd, foliage.RayGrassBlades, vertices, patch, blades, cards, sway);

        ulong vertexAddress = _ctx.Device.Address(vertices.Handle), indexAddress = _ctx.Device.Address(_indices.Handle);
        var geometry = new TriangleGeometry(vertexAddress, 12, (uint)(quads * VerticesPerQuad), indexAddress, (uint)(quads * 2), false);

        _bytes += (long)vertices.Size;
        var entry = new Entry
        {
            Blas = null!,
            Vertices = vertices,
            Corner = patch.Corner,
            FirstBlade = patch.FirstBlade,
            Blades = blades,
            CutHash = hash,
            LastUsed = frame,
            Built = frame,
            Geometry = geometry,
            Updatable = updatable,
            Record = new GeometryRecord
            {
                Vertices = vertexAddress,
                Indices = indexAddress,
                Stride = 12,
                Kind = GeometryRecord.Grass,
                AlphaThreshold = SpriteThreshold,
            },
        };
        _entries[patch.Key] = entry;
        if (patch.Key is FoliageGrassBuffer buffer) buffer.EverTraced = true;
        _pendingBuilds.Add((patch.Key, entry, updatable));

        return entry;
    }

    /// <summary>
    /// Replaces static patches whose queries completed and invalidates cached instance addresses.
    /// </summary>
    void CompactPatches(Func<IGpuCommandList> open)
    {
        GiDiagnostics.GpuSpan copies = default;
        foreach (var (key, blas, name, size) in _compaction.Read())
        {
            if (!_entries.TryGetValue(key, out var entry) || entry.Blas != blas) continue;

            bool shrinks = size != 0 && size < entry.Blas.Bytes;   // StaticBlasQueries.Compact copies only then
            if (shrinks && GiDiagnostics.Recording && !copies.IsValid) copies = GiDiagnostics.Begin(_ctx, open());
            long saved = StaticBlasQueries.Compact(ref entry.Blas, open, size, name);
            if (saved == 0) continue;

            GiDiagnostics.Add(GiDiag.GrassCompacted, 1);
            _bytes -= saved;
            if (_cachedEmitValid && entry.ShownIndex >= 0 && entry.ShownIndex < _cachedEmitCount)
                _cachedInstances[entry.ShownIndex].Reference = entry.Blas.Address;
            else
                _cachedEmitValid = false;
        }

        if (copies.IsValid) GiDiagnostics.End(_ctx, copies, GiDiag.GpuGrassCopy, open());
    }

    /// <summary>
    /// The kernel over the patch's blades into <paramref name="vertices"/>, with the page's masks and <paramref name="sway"/>.
    /// </summary>
    void RecordExpand(CommandList cmd, (GpuBuffer Buffer, ulong Bytes) blades, DeviceBuffer vertices, in FoliageRenderer.RayGrassPatch patch,
        int count, int cards, Vector4 sway)
    {
        var parameters = ExpandParams(patch, count, cards, sway, _pageCuts);
        var constants = _ctx.Frame.Constants.Write<Params>(new ReadOnlySpan<Params>(&parameters, 1), 256);
        var arena = new DescriptorBufferInfo(_ctx.Device.BufferAt(blades.Buffer.Index), 0, blades.Bytes);
        var target = new DescriptorBufferInfo(_ctx.Device.BufferAt(vertices.Handle.Index), 0, vertices.Size);
        var uniform = new DescriptorBufferInfo(_ctx.Device.BufferAt(constants.Handle.Index), constants.Offset, (ulong)sizeof(Params));
        var writes = stackalloc WriteDescriptorSet[3];
        writes[0] = Buffer(0, DescriptorType.StorageBuffer, &arena);
        writes[1] = Buffer(1, DescriptorType.StorageBuffer, &target);
        writes[2] = Buffer(2, DescriptorType.UniformBuffer, &uniform);

        cmd.BindPipeline(_pipeline);
        cmd.PushDescriptors(_program, 0, new ReadOnlySpan<WriteDescriptorSet>(writes, 3), GpuBindPoint.Compute);
        cmd.Dispatch((uint)((count + 63) / 64));
    }

    /// <summary>
    /// <see cref="Expand"/>'s constants for <paramref name="count"/> of the patch's blades, <paramref name="cards"/> a blade, the page's masks
    /// <paramref name="cuts"/> and <paramref name="sway"/>.
    /// </summary>
    internal static Params ExpandParams(in FoliageRenderer.RayGrassPatch patch, int count, int cards, Vector4 sway, List<InteriorMaskCut> cuts)
    {
        var parameters = new Params
        {
            Size = patch.Size,
            Corner = new Vector4(patch.Corner, patch.YSpan),
            Sway = new Vector4(sway.X, sway.Y, sway.Z, FoliageRenderer.RayGrassPageSize),
            Blades = (uint)count,
            Cards = (uint)cards,
            Cuts = (uint)cuts.Count,
            First = patch.FirstBlade,
        };
        for (int i = 0; i < cuts.Count; i++)
        {
            var cut = cuts[i];
            new Span<Matrix4x4>(parameters.ToBox, MaxCuts)[i] = cut.ToBox;
            new Span<Vector4>(parameters.BoxMin, MaxCuts)[i] = new Vector4(cut.Min, 0);
            new Span<Vector4>(parameters.BoxMax, MaxCuts)[i] = new Vector4(cut.Max, 0);
        }

        return parameters;
    }

    /// <summary>
    /// A storage or uniform buffer's descriptor write at <paramref name="binding"/>.
    /// </summary>
    static WriteDescriptorSet Buffer(uint binding, DescriptorType type, DescriptorBufferInfo* info) => new()
    {
        SType = StructureType.WriteDescriptorSet,
        DstBinding = binding,
        DescriptorCount = 1,
        DescriptorType = type,
        PBufferInfo = info,
    };

    /// <summary>
    /// Drops entries orphaned by the grass store or unused for more than <see cref="KeepFrames"/>.
    /// </summary>
    void Evict(long frame)
    {
        _stale.Clear();
        foreach (var (key, entry) in _entries)
            if ((key is FoliageGrassBuffer b && b.Dropped) || frame - entry.LastUsed > KeepFrames) _stale.Add(key);

        foreach (var key in _stale) Drop(key, _entries[key]);
    }

    /// <summary>
    /// An entry's structure and vertices go.
    /// </summary>
    void Drop(object key, Entry entry)
    {
        GiDiagnostics.Add(GiDiag.GrassDropped, 1);
        bool affectsShown = entry.ShownIndex >= 0;
        for (int i = _stagedShown.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_stagedShown[i].Entry, entry))
            {
                _stagedShown.RemoveAt(i);
                affectsShown = true;
            }
        }
        if (affectsShown)
        {
            _steadyValid = false;
            _incrementalValid = false;
            _cachedEmitValid = false;
        }
        entry.ShownIndex = -1;
        _bytes -= (long)((entry.Blas?.Bytes ?? 0) + entry.Vertices.Size);
        entry.Blas?.Dispose();
        entry.Vertices.Dispose();
        _entries.Remove(key);
    }
}
