using System.Numerics;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// The terrain material cache's switch (docs/render-terrain.md "Material cache"): the A/B <c>terrain-material-cache</c> (B: the layers'
/// relief march everywhere);
/// <c>MEITOU_DIAG_NO_MATERIAL_CACHE=1</c> starts it off.
/// </summary>
public static class TerrainMaterialCache
{
    /// <summary>
    /// The cache is used (false: the layers' march runs everywhere and the pool is freed).
    /// </summary>
    public static bool Enabled { get; set; } = !GpuContext.DiagNoMaterialCache;
}


/// <summary>
/// The material cache (docs/render-terrain.md "Material cache"): the ground's relief height baked into world-space pages, so the relief march
/// of a patch pixel reads one texture a step instead of up to five layers' heights; the layers are then shaded at the point it gives.
/// <see cref="CacheLevels"/> levels, level k's texel <see cref="CacheTexel"/> × 2^k, each cut into pages of <see cref="PageInner"/>² texels with a
/// border of <see cref="PageBorder"/> (the neighbours' texels, so a filtered read and a short march stay in the page). Only the pages the view
/// reads are baked (<see cref="CollectWanted"/>): a level's texels are as dense as the screen's pixels, so whole levels round the eye (the cache
/// before) held the fine ones over a few metres only, and at 1440p native no pixel read them. Where a page is not baked yet the layers' march
/// runs. A table per level (<see cref="TableSide"/>² pages round the eye, addressed toroidally) gives a page's slot in the pool.
/// </summary>
sealed class MaterialCache : IDisposable
{
    #region Pool and tables

    /// <summary>
    /// The levels (at most 7: <see cref="BakeOrigins"/>' last entry carries the table's index), a page's texels without and with its border, the
    /// border, a level's table side in pages, the pages a frame bakes anew and again, the frames an unread page is kept, and the side of the
    /// deviation passes' first step.
    /// </summary>
    const int CacheLevels = 7, PageInner = 224, PageBorder = 16, PageSide = PageInner + 2 * PageBorder, TableSide = 64, PageBakes = 8,
        PageRefreshes = 4, KeepFrames = 90, DevSide = 16, PageStep = 128;

    /// <summary>
    /// Milliseconds active page demand must stay below the shrink threshold before shrinking or releasing the pool.
    /// </summary>
    const long ShrinkHoldMs = 30_000;

    /// <summary>
    /// Wait a guard calm period before growing after pressure or trimming again, and a recovery step between growths near the limit.
    /// </summary>
    const long CalmMs = (long)(1000 * VramGuard.CalmSeconds), StepMs = (long)(1000 * VramGuard.StepUpSeconds);

    /// <summary>
    /// Pages a resize leaves free over the demand: the arrays are made on a worker over a few frames (<see cref="_making"/>), so the pool grows
    /// before it is full.
    /// </summary>
    const int GrowAhead = PageStep / 4;

    /// <summary>
    /// Level 0's texel (world units); level k's is this × 2^k: half a pixel of a 1440p view from 1.2 m, so a close view has its level.
    /// </summary>
    const float CacheTexel = 0.0078125f;

    /// <summary>
    /// How much coarser than the layers' sampler the cache's level is chosen (levels). Verified (the Hub at 10:24, six views from 1.8 m to 15 m and
    /// pitches 8 to 55, 2560x1440 DLAA, the layers read half a level coarser against as they are): the pictures differ by more than 3 % on 0.1 to
    /// 1.9 % of the pixels, the difference between two runs of the same; a whole level coarser differed on 9.7 % in the widest view.
    /// </summary>
    const float BiasSlack = 0.5f;

    /// <summary>
    /// A page: its level and its column and row in that level's pages.
    /// </summary>
    readonly record struct PageKey(int Level, int X, int Z);

    /// <summary>
    /// A pool slot: the page it holds, the frame that last wanted it and the material version it was baked from (-1: its ground changed).
    /// </summary>
    struct Slot
    {
        /// <summary>
        /// The page held.
        /// </summary>
        public PageKey Key;

        /// <summary>
        /// The frame that last wanted the page.
        /// </summary>
        public int Wanted;

        /// <summary>
        /// The <see cref="_version"/> it was baked from.
        /// </summary>
        public int Version;

        /// <summary>
        /// The sun's direction its shade was baked for.
        /// </summary>
        public Vector3 Sun;

        /// <summary>
        /// The slot holds a page.
        /// </summary>
        public bool Used;
    }

    /// <summary>
    /// The pool (2D arrays, a layer per page): the whole height (R8), the fine relief (R16: the height less its level at the displaced mesh's
    /// spacing), the relief's shadow on the sun (R8), the fine relief's largest deviation per page (R8, one texel) and per block (R8, the
    /// deviation passes' first step); and the tables (a layer per level, RGBA8: red and green the slot + 1, 0 none). Null until the first
    /// <see cref="Record"/> with the biomes loaded.
    /// </summary>
    GpuTexture? _cacheHeight, _cacheFine, _cacheShade, _cacheDev, _cacheDevBlocks, _cacheTable;

    /// <summary>
    /// Their bindless indices (<see cref="uint.MaxValue"/>: none).
    /// </summary>
    uint _cacheHeightIndex = uint.MaxValue, _cacheFineIndex = uint.MaxValue, _cacheShadeIndex = uint.MaxValue, _cacheDevIndex = uint.MaxValue,
        _cacheDevBlocksIndex = uint.MaxValue, _cacheTableIndex = uint.MaxValue;

    /// <summary>
    /// The bake program.
    /// </summary>
    TerrainProgram? _cacheProgram;

    /// <summary>
    /// Its pipeline (made on the first bake).
    /// </summary>
    GpuPipeline? _cachePipeline;

    /// <summary>
    /// The deviation passes' program (TerrainShaders.MaterialDeviationFragmentNative).
    /// </summary>
    TerrainProgram? _devProgram;

    /// <summary>
    /// The deviation passes' pipeline (made on the first bake).
    /// </summary>
    GpuPipeline? _devPipeline;

    /// <summary>
    /// The slots baked this frame, whose deviation is still to measure.
    /// </summary>
    readonly List<int> _baked = [];

    /// <summary>
    /// Earliest time to grow again after pressure, refusal or a small growth near the limit (0 for normal growth).
    /// </summary>
    long _growAfter;

    /// <summary>
    /// When to halve the pool if held memory stays high (0 until the first high sample).
    /// </summary>
    long _trimAfter;

    /// <summary>
    /// Maximum pool page count allowed by the device's video memory budget.
    /// </summary>
    readonly int _maxPages;

    /// <summary>
    /// Timestamp (<see cref="Environment.TickCount64"/>) when active demand first fell below the shrink threshold (0 when not shrinking).
    /// </summary>
    long _shrinkSince;

    /// <summary>
    /// Highest page count wanted since <see cref="_shrinkSince"/>: shrinking targets this so a single low-demand frame does not collapse the pool.
    /// </summary>
    int _shrinkPeak;

    /// <summary>
    /// The pool's arrays for its next size being made on a worker (with the tables when there is no pool yet).
    /// </summary>
    readonly OffThreadTextures _making;

    /// <summary>
    /// The pool's slots, grown and shrunk dynamically in steps of <see cref="PageStep"/>.
    /// </summary>
    Slot[] _slots = [];

    /// <summary>
    /// The slot of each page held.
    /// </summary>
    readonly Dictionary<PageKey, int> _held = [];

    /// <summary>
    /// The free slots.
    /// </summary>
    readonly Stack<int> _free = new();

    /// <summary>
    /// Per level: the table's bytes as uploaded, whether they changed, and the first page column and row of the window it addresses.
    /// </summary>
    readonly byte[][] _tables = [.. Enumerable.Range(0, CacheLevels).Select(_ => new byte[TableSide * TableSide * 4])];

    /// <summary>
    /// Per level: the table changed since its upload.
    /// </summary>
    readonly bool[] _tableDirty = new bool[CacheLevels];

    /// <summary>
    /// Per level: the first page column and row of the window the table addresses (null: none yet).
    /// </summary>
    readonly (int X, int Z)?[] _window = new (int, int)?[CacheLevels];

    /// <summary>
    /// The pages this frame's view reads, each with its distance from the focus, and the same as a set.
    /// </summary>
    readonly List<(PageKey Key, float Distance)> _wanted = [];

    /// <summary>
    /// The pages of <see cref="_wanted"/>.
    /// </summary>
    readonly HashSet<PageKey> _wantedSet = [];

    /// <summary>
    /// The view and reach for which <see cref="_wanted"/> is already collected and sorted; valid until the view, reach or windows change.
    /// </summary>
    CacheView _wantedView;

    /// <summary>
    /// See <see cref="_wantedView"/>.
    /// </summary>
    float _wantedReach;

    /// <summary>
    /// See <see cref="_wantedView"/>.
    /// </summary>
    bool _wantedValid;

    /// <summary>
    /// The frame's number, and the version of the material's inputs (a page of an older one is baked again while it is read).
    /// </summary>
    int _frame, _version;

    /// <summary>
    /// The <see cref="CacheKey"/> of the inputs the pages were baked from.
    /// </summary>
    int _cacheKey;

    /// <summary>
    /// The displaced mesh's spacing near the eye, in world units (PatchControl: 0.6 over the detail; -1: the ground is not displaced).
    /// </summary>
    float _meshSpacing = -1;

    /// <summary>
    /// The distance a pixel reads a page from, over the page's texel: the mesh's spacing there follows from it.
    /// </summary>
    float _texelDistance;

    /// <summary>
    /// Within this distance of the eye (0.3 × the least biome fade distance) the biomes' distance fade has not begun; the bake has none.
    /// </summary>
    float _cacheReach;

    /// <summary>
    /// Where the relief's march ends: past it the layers cost what the cache does, so no page is kept there.
    /// </summary>
    float _marchEnd = float.MaxValue;

    /// <summary>
    /// The sun's direction this frame: a page's shade is baked for it.
    /// </summary>
    Vector3 _sun = Vector3.UnitY;

    /// <summary>
    /// The cosine of the angle the sun may move from a page's bake before the page is baked again (1.5 degrees: the shade is soft and a
    /// few centimetres long).
    /// </summary>
    const float SunKept = 0.99966f;

    /// <summary>
    /// How far from the eye the cache is read.
    /// </summary>
    float Reach => MathF.Min(_cacheReach, _marchEnd);

    /// <summary>
    /// The renderer whose material is baked: its textures, options and constants.
    /// </summary>
    readonly TerrainRenderer _terrain;

    /// <summary>
    /// The context the pool and its program are made on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The terrain's frame set, which the bake binds as set 0.
    /// </summary>
    readonly NativeFrame _nativeFrame;

    /// <summary>
    /// The terrain set's layout (set 2), for the bake program.
    /// </summary>
    readonly GpuSetLayout _constantsLayout;

    /// <summary>
    /// The alignment of a constants slice.
    /// </summary>
    readonly ulong _uniformAlign;

    /// <summary>
    /// A cache for <paramref name="terrain"/>'s material; the pool is made on the first <see cref="Record"/> that needs it.
    /// </summary>
    public MaterialCache(TerrainRenderer terrain, IGpuContext gpu, NativeFrame nativeFrame, GpuSetLayout constantsLayout, ulong uniformAlign)
    {
        _terrain = terrain;
        _gpu = gpu;
        _maxPages = gpu.VideoMemoryBudget is > 0 and <= (6ul << 30) ? 512 : gpu.VideoMemoryBudget is > 0 and <= (12ul << 30) ? 1024 : 2048;
        _nativeFrame = nativeFrame;
        _constantsLayout = constantsLayout;
        _uniformAlign = uniformAlign;
        _making = new OffThreadTextures(gpu);
    }

    /// <summary>
    /// Payload of the pool arrays, including each page's two deviation maps (R8), and the page tables when first allocated (RGBA8).
    /// </summary>
    static long BytesFor(int pages, bool tables = false) =>
        pages * (4L * PageSide * PageSide + DevSide * DevSide + 1) + (tables ? 4L * CacheLevels * TableSide * TableSide : 0);

    /// <summary>
    /// A page's side in world units at level <paramref name="k"/>.
    /// </summary>
    static float PageWorld(int k) => CacheTexel * (1 << k) * PageInner;

    /// <summary>
    /// The five page-array textures of the pool and their bindless indices.
    /// </summary>
    readonly record struct PagePool(GpuTexture Height, GpuTexture Shade, GpuTexture Fine, GpuTexture Dev, GpuTexture DevBlocks,
        uint HeightIdx, uint ShadeIdx, uint FineIdx, uint DevIdx, uint DevBlocksIdx);

    /// <summary>
    /// The pool's arrays for <paramref name="pages"/> slots in the order <see cref="RegisterPool"/> takes them, and the tables'
    /// when <paramref name="tables"/>.
    /// </summary>
    static TextureDesc[] PoolDescs(int pages, bool tables)
    {
        var desc = new TextureDesc(InternalFormat.R8, PageSide, PageSide, Layers: pages, Kind: TextureKind.Texture2DArray,
            Use: TextureUse.ColourTarget | TextureUse.Sampled | TextureUse.TransferSrc | TextureUse.TransferDst,
            Name: "terrain relief cache height");
        TextureDesc[] pool =
        [
            desc,
            desc with { Name = "terrain relief cache shade" },
            desc with { Format = InternalFormat.R16, Name = "terrain relief cache fine relief" },
            desc with { Width = 1, Height = 1, Name = "terrain relief cache deviation" },
            desc with { Width = DevSide, Height = DevSide, Name = "terrain relief cache deviation blocks" },
        ];
        var table = new TextureDesc(InternalFormat.Rgba8, TableSide, TableSide, Layers: CacheLevels, Kind: TextureKind.Texture2DArray,
            Name: "terrain material cache tables");

        return tables ? [.. pool, table] : pool;
    }

    /// <summary>
    /// The pool of the five page arrays <paramref name="made"/> (<see cref="PoolDescs"/>' order), their bindless indices registered.
    /// </summary>
    PagePool RegisterPool(GpuTexture[] made)
    {
        var (height, shade, fine, dev, devBlocks) = (made[0], made[1], made[2], made[3], made[4]);
        var clamp = TextureWrapMode.ClampToEdge;
        var sampler = _gpu.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.Linear, TextureMagFilter.Linear, clamp, clamp, clamp, false,
            DepthFunction.Lequal, false, 8, false, 0));
        var nearest = _gpu.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.Nearest, TextureMagFilter.Nearest, clamp, clamp, clamp, false,
            DepthFunction.Lequal, false, 1, false, 0));
        uint heightIdx = _gpu.Bindless.Register(BindlessKind.Texture2DArray, new SampledTexture(sampler, height.View()));
        uint shadeIdx = _gpu.Bindless.Register(BindlessKind.Texture2DArray, new SampledTexture(sampler, shade.View()));
        uint fineIdx = _gpu.Bindless.Register(BindlessKind.Texture2DArray, new SampledTexture(sampler, fine.View()));
        uint devIdx = _gpu.Bindless.Register(BindlessKind.Texture2DArray, new SampledTexture(nearest, dev.View()));
        uint devBlocksIdx = _gpu.Bindless.Register(BindlessKind.Texture2DArray, new SampledTexture(nearest, devBlocks.View()));
        return new PagePool(height, shade, fine, dev, devBlocks, heightIdx, shadeIdx, fineIdx, devIdx, devBlocksIdx);
    }

    /// <summary>
    /// With room, grow geometrically above 256 pages to avoid repeated reallocations during flights. Near the limit or on recovery try one
    /// 32 MiB step. The new arrays must fit alongside the old ones until the GPU copies and their frames retire.
    /// </summary>
    void Grow(int want, VramGuard? guard, long now)
    {
        if (now < _growAfter || guard is { Active: true }) return;

        int step = _slots.Length + PageStep;
        bool tables = _cacheHeight is null;
        bool tight = guard is { Fraction: >= VramGuard.Recover } || tables && _growAfter != 0;
        int pages = _slots.Length >= 2 * PageStep ? Math.Min(_maxPages, Math.Max(want, _slots.Length * 2)) : want;
        if (tight) pages = step;

        if (guard is not null && !guard.AllowsGrowth((ulong)BytesFor(pages, tables)))
        {
            if (pages == step || !guard.AllowsGrowth((ulong)BytesFor(step, tables)))
            {
                if (tables && _growAfter == 0)
                    Console.WriteLine($"terrain   material cache not made: memory budget (VramGuard, {BytesFor(step, tables) >> 20} MB)");

                _growAfter = now + CalmMs;
                return;
            }

            pages = step;
            tight = true;
        }

        _growAfter = tight ? now + StepMs : 0;
        _making.Start(pages, PoolDescs(pages, tables), guard, BytesFor(pages, tables));
    }

    /// <summary>
    /// Makes the pool and the tables <see cref="_making"/> made the pool in use, with their bindless entries and the bake program.
    /// </summary>
    void InstallCache()
    {
        int pages = _making.Size;
        using (var batch = _gpu.Uploads.Begin())
        {
            var made = _making.Take(batch.Commands);
            InstallPool(RegisterPool(made));
            _cacheTable = made[^1];
        }
        var nearest = _gpu.Samplers.Get(SamplerDesc.FromGl(TextureMinFilter.Nearest, TextureMagFilter.Nearest, TextureWrapMode.ClampToEdge,
            TextureWrapMode.ClampToEdge, TextureWrapMode.ClampToEdge, false, DepthFunction.Lequal, false, 1, false, 0));
        _cacheTableIndex = _gpu.Bindless.Register(BindlessKind.Texture2DArray, new SampledTexture(nearest, _cacheTable.View()));
        GpuSetLayout[] sets = [_nativeFrame.SetLayout, GpuSetLayout.Bindless, _constantsLayout];
        _cacheProgram ??= new TerrainProgram(_gpu, sets, TerrainShaders.MaterialBakeVertexNative(), TerrainShaders.MaterialBakeFragmentNative(),
            "terrain material bake");
        _devProgram ??= new TerrainProgram(_gpu, sets, TerrainShaders.MaterialBakeVertexNative(), TerrainShaders.MaterialDeviationFragmentNative(),
            "terrain relief cache deviation");
        _slots = new Slot[pages];
        (_shrinkSince, _shrinkPeak) = (0, 0);
        _held.Clear();
        _free.Clear();
        for (int i = pages - 1; i >= 0; i--) _free.Push(i);
        ClearTables();
        BackgroundWork.Log($"terrain   material cache made: {pages} pages ({BytesFor(pages, tables: true) >> 20} MB)");
    }

    /// <summary>
    /// A smaller pool still needs temporary room for all its arrays. Use the same ceiling as a texture replacement so a shrink cannot start
    /// pressure or spend the reserve beyond it.
    /// </summary>
    bool TryShrink(int pages, VramGuard? guard)
    {
        if (guard is not null && !guard.AllowsSharper((ulong)BytesFor(pages), 0)) return false;

        _making.Start(pages, PoolDescs(pages, tables: false), guard, BytesFor(pages));
        return true;
    }

    /// <summary>
    /// Swaps in the arrays <see cref="_making"/> made, copying live pages GPU-to-GPU so already-baked relief pages stay valid without rebaking. The
    /// copies go on the frame's upload commands, after every bake of the frames before.
    /// </summary>
    void SwapPool()
    {
        int pages = _making.Size;
        var old = CurrentPool();
        var nextSlots = new Slot[pages];
        using (var batch = _gpu.Uploads.Begin())
        {
            var pool = RegisterPool(_making.Take(batch.Commands));
            if (pages > _slots.Length) GrowInto(old, pool, nextSlots, batch.Commands);
            else ShrinkInto(old, pool, nextSlots, batch.Commands);
            InstallPool(pool);
        }

        _slots = nextSlots;
        (_shrinkSince, _shrinkPeak) = (0, 0);
        RetirePool(old);
        BackgroundWork.Log($"terrain   material cache resized to {pages} pages ({BytesFor(pages) >> 20} MB)");
    }

    /// <summary>
    /// Growing keeps every slot where it is: one multi-layer GPU copy per array instead of a copy per layer, and the page tables stay valid
    /// without rebuilding or re-uploading. The new slots go to the free list.
    /// </summary>
    void GrowInto(PagePool old, PagePool pool, Slot[] nextSlots, IGpuCommandList cmd)
    {
        int oldCount = _slots.Length;
        if (oldCount > 0)
        {
            Array.Copy(_slots, nextSlots, oldCount);
            cmd.CopyTextureLayers(old.Height, 0, pool.Height, 0, oldCount);
            cmd.CopyTextureLayers(old.Shade, 0, pool.Shade, 0, oldCount);
            cmd.CopyTextureLayers(old.Fine, 0, pool.Fine, 0, oldCount);
            cmd.CopyTextureLayers(old.Dev, 0, pool.Dev, 0, oldCount);
            cmd.CopyTextureLayers(old.DevBlocks, 0, pool.DevBlocks, 0, oldCount);
        }

        for (int i = nextSlots.Length - 1; i >= oldCount; i--) _free.Push(i);
    }

    /// <summary>
    /// Keep the nearest pages first if the new pool cannot hold this view. Fill any spare room with the most recently used other pages.
    /// </summary>
    List<int> LiveByPriority(int capacity)
    {
        var live = new List<int>(_held.Count);
        foreach (var (key, _) in _wanted)
        {
            if (_held.TryGetValue(key, out int slot)) live.Add(slot);
            if (live.Count == capacity) return live;
        }

        int current = live.Count;
        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i].Used && _slots[i].Wanted != _frame) live.Add(i);
        }

        live.Sort(current, live.Count - current, Comparer<int>.Create((a, b) => _slots[b].Wanted.CompareTo(_slots[a].Wanted)));
        return live;
    }

    /// <summary>
    /// Pack the pages kept into the smaller pool from slot 0, copying each array layer GPU-to-GPU and rebuilding the tables.
    /// </summary>
    void ShrinkInto(PagePool old, PagePool pool, Slot[] nextSlots, IGpuCommandList cmd)
    {
        var live = LiveByPriority(nextSlots.Length);
        int keep = Math.Min(live.Count, nextSlots.Length);
        _held.Clear();
        _free.Clear();
        ClearTables();

        for (int dst = 0; dst < keep; dst++)
        {
            int src = live[dst];
            cmd.CopyTextureLayer(old.Height, src, pool.Height, dst);
            cmd.CopyTextureLayer(old.Shade, src, pool.Shade, dst);
            cmd.CopyTextureLayer(old.Fine, src, pool.Fine, dst);
            cmd.CopyTextureLayer(old.Dev, src, pool.Dev, dst);
            cmd.CopyTextureLayer(old.DevBlocks, src, pool.DevBlocks, dst);

            nextSlots[dst] = _slots[src];
            _held[nextSlots[dst].Key] = dst;
            SetEntry(nextSlots[dst].Key, dst + 1);
        }

        for (int i = nextSlots.Length - 1; i >= keep; i--) _free.Push(i);
    }

    /// <summary>
    /// The pool in use (only while one is made).
    /// </summary>
    PagePool CurrentPool() => new(_cacheHeight!, _cacheShade!, _cacheFine!, _cacheDev!, _cacheDevBlocks!,
        _cacheHeightIndex, _cacheShadeIndex, _cacheFineIndex, _cacheDevIndex, _cacheDevBlocksIndex);

    /// <summary>
    /// Makes <paramref name="pool"/> the pool in use.
    /// </summary>
    void InstallPool(PagePool pool)
    {
        (_cacheHeight, _cacheShade, _cacheFine, _cacheDev, _cacheDevBlocks) = (pool.Height, pool.Shade, pool.Fine, pool.Dev, pool.DevBlocks);
        (_cacheHeightIndex, _cacheShadeIndex, _cacheFineIndex, _cacheDevIndex, _cacheDevBlocksIndex) =
            (pool.HeightIdx, pool.ShadeIdx, pool.FineIdx, pool.DevIdx, pool.DevBlocksIdx);
    }

    /// <summary>
    /// Frees <paramref name="old"/>'s bindless indices now and its textures once the frames in flight are done with them.
    /// </summary>
    void RetirePool(PagePool old)
    {
        _gpu.Bindless.Free(BindlessKind.Texture2DArray, old.HeightIdx);
        _gpu.Bindless.Free(BindlessKind.Texture2DArray, old.ShadeIdx);
        _gpu.Bindless.Free(BindlessKind.Texture2DArray, old.FineIdx);
        _gpu.Bindless.Free(BindlessKind.Texture2DArray, old.DevIdx);
        _gpu.Bindless.Free(BindlessKind.Texture2DArray, old.DevBlocksIdx);
        _gpu.DeferDelete(() =>
        {
            old.Height.Dispose();
            old.Shade.Dispose();
            old.Fine.Dispose();
            old.Dev.Dispose();
            old.DevBlocks.Dispose();
        });
    }

    /// <summary>
    /// Empties every level's table and marks it for upload.
    /// </summary>
    void ClearTables()
    {
        for (int k = 0; k < CacheLevels; k++)
        {
            Array.Clear(_tables[k]);
            _tableDirty[k] = true;
        }
    }

    /// <summary>
    /// Release immediately under pressure. During recovery keep collecting abandoned worker allocations but skip page selection if the pool
    /// is absent and cannot grow yet.
    /// </summary>
    bool CanUsePool(VramGuard? guard, long now)
    {
        if (guard is { Active: true }) _growAfter = now + CalmMs;

        if (!TerrainMaterialCache.Enabled || TerrainSimpleShading.Enabled || guard is { Pressure: true })
        {
            ReleaseCache();
            return false;
        }

        _making.Collect();
        return _cacheHeight is not null || _making.Making || now >= _growAfter;
    }

    /// <summary>
    /// Sizes the pool to the demand (live pages active within <see cref="KeepFrames"/> plus newly wanted pages not yet in the pool): a new size is
    /// made on a worker and swapped in once made; until then a page with no slot is not baked, as with the pool at its cap. Whether a pool is in use.
    /// </summary>
    bool EnsurePool(VramGuard? guard, long now)
    {
        int want = PagesFor(Demand());
        if (_cacheHeight is null)
        {
            if (_making.Made) InstallCache();
            else if (!_making.Making && want > 0) Grow(want, guard, now);

            return _cacheHeight is not null;
        }

        bool tight = want > 0 && guard is { HeldFraction: >= VramGuard.GrowthCeiling };
        if (!tight) _trimAfter = 0;

        if (_making.Making) SettleResize(want, tight);
        else if (tight) TrimBudget(guard!, now);
        else if (want > _slots.Length)
        {
            (_shrinkSince, _shrinkPeak) = (0, 0);
            Grow(want, guard, now);
        }
        else TrimIdle(want, guard, now);

        return _cacheHeight is not null;
    }

    /// <summary>
    /// The pages wanted: live pages read within <see cref="KeepFrames"/> and wanted pages the pool has not.
    /// </summary>
    int Demand()
    {
        int active = 0;
        for (int i = 0; i < _slots.Length; i++)
            if (_slots[i].Used && _slots[i].Wanted > _frame - KeepFrames) active++;
        int missing = 0;
        foreach (var (key, _) in _wanted)
            if (!_held.ContainsKey(key)) missing++;

        return active + missing;
    }

    /// <summary>
    /// The pool's size for <paramref name="demand"/> pages: <see cref="GrowAhead"/> more, in steps of <see cref="PageStep"/>, at most
    /// <see cref="_maxPages"/> (0: none).
    /// </summary>
    int PagesFor(int demand) =>
        demand == 0 ? 0 : Math.Clamp((demand + GrowAhead + PageStep - 1) / PageStep * PageStep, PageStep, _maxPages);

    /// <summary>
    /// Swaps in the arrays being made once they are. Discard a shrink the demand outgrew unless memory is still tight.
    /// </summary>
    void SettleResize(int want, bool tight)
    {
        if (!tight && _making.Size < _slots.Length && want > _making.Size)
        {
            _making.Drop();
            return;
        }

        if (_making.Made) SwapPool();
    }

    /// <summary>
    /// Above the optional-growth ceiling, halve the pool in whole steps after each sustained high interval. Fall back to the smallest pool
    /// when a half won't fit alongside the old one. At the sharpening ceiling even the last step yields to visible textures.
    /// </summary>
    void TrimBudget(VramGuard guard, long now)
    {
        (_shrinkSince, _shrinkPeak) = (0, 0);
        _growAfter = now + CalmMs;
        if (_trimAfter == 0) _trimAfter = now + CalmMs;
        if (now < _trimAfter) return;

        _trimAfter = now + CalmMs;
        if (_slots.Length > PageStep)
        {
            int half = (_slots.Length + PageStep) / (2 * PageStep) * PageStep;
            if (TryShrink(half, guard)) return;
            if (half > PageStep && TryShrink(PageStep, guard)) return;
        }

        if (guard.Fraction >= VramGuard.SettledHigh) ReleaseCache();
    }

    /// <summary>
    /// Shrink to peak demand over <see cref="ShrinkHoldMs"/> when a whole step went unused. Release the pool at zero.
    /// </summary>
    void TrimIdle(int want, VramGuard? guard, long now)
    {
        if (want != 0 && want > _slots.Length - PageStep)
        {
            (_shrinkSince, _shrinkPeak) = (0, 0);
            return;
        }

        if (_shrinkSince == 0) (_shrinkSince, _shrinkPeak) = (now, want);

        _shrinkPeak = Math.Max(_shrinkPeak, want);
        if (now - _shrinkSince < ShrinkHoldMs) return;

        int target = _shrinkPeak;
        (_shrinkSince, _shrinkPeak) = (0, 0);

        if (target == 0) ReleaseCache();
        else if (target < _slots.Length) TryShrink(target, guard);
    }

    /// <summary>
    /// Frees the pool, the tables and their bindless entries without touching the bake program; made again if re-enabled.
    /// </summary>
    void ReleaseCache()
    {
        _making.Drop();
        _trimAfter = 0;
        _wantedValid = false;
        if (_cacheHeight is null) return;

        if (_cacheHeightIndex != uint.MaxValue) _gpu.Bindless.Free(BindlessKind.Texture2DArray, _cacheHeightIndex);
        if (_cacheShadeIndex != uint.MaxValue) _gpu.Bindless.Free(BindlessKind.Texture2DArray, _cacheShadeIndex);
        if (_cacheFineIndex != uint.MaxValue) _gpu.Bindless.Free(BindlessKind.Texture2DArray, _cacheFineIndex);
        if (_cacheDevIndex != uint.MaxValue) _gpu.Bindless.Free(BindlessKind.Texture2DArray, _cacheDevIndex);
        if (_cacheDevBlocksIndex != uint.MaxValue) _gpu.Bindless.Free(BindlessKind.Texture2DArray, _cacheDevBlocksIndex);
        if (_cacheTableIndex != uint.MaxValue) _gpu.Bindless.Free(BindlessKind.Texture2DArray, _cacheTableIndex);
        _cacheHeightIndex = _cacheFineIndex = _cacheShadeIndex = _cacheDevIndex = _cacheDevBlocksIndex = _cacheTableIndex = uint.MaxValue;
        _cacheHeight?.Dispose();
        _cacheFine?.Dispose();
        _cacheShade?.Dispose();
        _cacheDev?.Dispose();
        _cacheDevBlocks?.Dispose();
        _cacheTable?.Dispose();
        _cacheHeight = _cacheFine = _cacheShade = _cacheDev = _cacheDevBlocks = _cacheTable = null;
        _slots = [];
        (_shrinkSince, _shrinkPeak) = (0, 0);
        ForgetPages();
    }

    /// <summary>
    /// Empties the pool and the tables.
    /// </summary>
    void ForgetPages()
    {
        _wantedValid = false;
        _held.Clear();
        _free.Clear();
        for (int i = _slots.Length - 1; i >= 0; i--)
        {
            _slots[i] = default;
            _free.Push(i);
        }
        for (int k = 0; k < CacheLevels; k++)
        {
            Array.Clear(_tables[k]);
            _tableDirty[k] = true;
            _window[k] = null;
        }
    }

    /// <summary>
    /// Writes <paramref name="value"/> (a slot + 1, 0 none) at <paramref name="key"/>'s place in its level's table.
    /// </summary>
    void SetEntry(PageKey key, int value)
    {
        int at = (((key.Z % TableSide) + TableSide) % TableSide * TableSide + ((key.X % TableSide) + TableSide) % TableSide) * 4;
        _tables[key.Level][at] = (byte)(value & 255);
        _tables[key.Level][at + 1] = (byte)(value >> 8);
        _tableDirty[key.Level] = true;
    }

    /// <summary>
    /// Takes the page out of <paramref name="slot"/>: its table entry and the slot are free again.
    /// </summary>
    void Release(int slot)
    {
        var key = _slots[slot].Key;
        _held.Remove(key);
        SetEntry(key, 0);
        _slots[slot] = default;
        _free.Push(slot);
    }

    /// <summary>
    /// Whether <paramref name="key"/> lies in its level's window.
    /// </summary>
    bool InWindow(PageKey key) =>
        _window[key.Level] is { } w && key.X >= w.X && key.X < w.X + TableSide && key.Z >= w.Z && key.Z < w.Z + TableSide;

    /// <summary>
    /// Moves each level's window round <paramref name="eye"/> (in steps of 8 pages, so it moves seldom) and frees the pages it left: a table
    /// entry is a page's column and row modulo the side, so a page outside the window would answer for another.
    /// </summary>
    void MoveWindows(Vector3 eye)
    {
        const int step = 8;
        for (int k = 0; k < CacheLevels; k++)
        {
            float page = PageWorld(k);
            var want = ((int)MathF.Floor(eye.X / page / step) * step - TableSide / 2 + step / 2,
                (int)MathF.Floor(eye.Z / page / step) * step - TableSide / 2 + step / 2);
            if (_window[k] == want) continue;

            _window[k] = want;
            _wantedValid = false;
            for (int i = 0; i < _slots.Length; i++)
                if (_slots[i].Used && _slots[i].Key.Level == k && !InWindow(_slots[i].Key)) Release(i);
        }
    }

    /// <summary>
    /// Uploads the tables that changed.
    /// </summary>
    void UploadTables()
    {
        if (!_tableDirty.Contains(true)) return;

        using var batch = _gpu.Uploads.Begin();
        for (int k = 0; k < CacheLevels; k++)
        {
            if (!_tableDirty[k]) continue;

            batch.Write(_cacheTable!, 0, k, new PixelRect(0, 0, TableSide, TableSide), _tables[k]);
            _tableDirty[k] = false;
        }
    }

    #endregion

    #region The pages a view reads

    /// <summary>
    /// The view a frame's pages are chosen for: the eye, what it looks at, its axes, the tangents and secants of half its field of view and a pixel's angle.
    /// </summary>
    readonly record struct CacheView(Vector3 Eye, Vector3 Focus, Vector3 Forward, Vector3 Right, Vector3 Up, float TanX, float TanY,
        float SecX, float SecY, float PixelAngle, float Bias);

    /// <summary>
    /// The level a pixel <paramref name="distance"/> from the eye reads (not clamped), its ground seen at <paramref name="sine"/> of elevation: the
    /// resolve's choice (the footprint's short axis, the long one at most 8 times it, with the bias).
    /// </summary>
    static float LevelAt(in CacheView v, float distance, float sine) =>
        MathF.Log2(MathF.Max(distance * v.PixelAngle * MathF.Max(1, 1 / (8 * MathF.Max(sine, 1e-3f))), 1e-6f) / CacheTexel) + v.Bias;

    /// <summary>
    /// Whether a sphere is at least partly in the view.
    /// </summary>
    static bool InView(in CacheView v, Vector3 centre, float radius)
    {
        var p = centre - v.Eye;
        float z = Vector3.Dot(p, v.Forward), x = MathF.Abs(Vector3.Dot(p, v.Right)), y = MathF.Abs(Vector3.Dot(p, v.Up));

        return z > -radius && x - z * v.TanX <= radius * v.SecX && y - z * v.TanY <= radius * v.SecY;
    }

    /// <summary>
    /// Adds <paramref name="key"/> to the frame's pages, once, where its level's window holds it.
    /// </summary>
    void Want(PageKey key, float distance)
    {
        if (!InWindow(key) || !_wantedSet.Add(key)) return;

        _wanted.Add((key, distance));
        if (_held.TryGetValue(key, out int slot)) _slots[slot].Wanted = _frame;
    }

    /// <summary>
    /// The pages <paramref name="v"/> reads, into <see cref="_wanted"/>: of each level, those in the view whose pixels read it or the level under it
    /// (a pixel blends its level with the next coarser), with the coarser pages the sun's march reads there (two levels up). Reuses the sorted list
    /// when the view, reach and level windows have not changed since the last frame.
    /// </summary>
    void CollectWanted(in CacheView v)
    {
        float reachCap = Reach;
        if (_wantedValid && _wantedView == v && _wantedReach == reachCap)
        {
            for (int i = 0; i < _wanted.Count; i++)
                if (_held.TryGetValue(_wanted[i].Key, out int slot)) _slots[slot].Wanted = _frame;
            return;
        }

        _wanted.Clear();
        _wantedSet.Clear();
        float absRightX = MathF.Abs(v.Right.X), absRightZ = MathF.Abs(v.Right.Z);
        float absUpX = MathF.Abs(v.Up.X), absUpZ = MathF.Abs(v.Up.Z);
        for (int k = 0; k < CacheLevels; k++)
        {
            // Beyond the distance where a pixel looking straight down reads the level over this one, no pixel reads this one.
            float page = PageWorld(k), reach = MathF.Min(CacheTexel * MathF.Pow(2, k + 1 - v.Bias) / v.PixelAngle, reachCap) + page;
            float pad = 0.71f * page + PageBorder * CacheTexel * (1 << k) + 300f;
            float ex = reach * v.TanX + pad * v.SecX, ey = reach * v.TanY + pad * v.SecY;
            float spanX = ex * absRightX + ey * absUpX, spanZ = ex * absRightZ + ey * absUpZ;
            float minX = MathF.Max(v.Eye.X - reach, v.Eye.X + MathF.Min(-pad * v.Forward.X, reach * v.Forward.X) - spanX);
            float maxX = MathF.Min(v.Eye.X + reach, v.Eye.X + MathF.Max(-pad * v.Forward.X, reach * v.Forward.X) + spanX);
            float minZ = MathF.Max(v.Eye.Z - reach, v.Eye.Z + MathF.Min(-pad * v.Forward.Z, reach * v.Forward.Z) - spanZ);
            float maxZ = MathF.Min(v.Eye.Z + reach, v.Eye.Z + MathF.Max(-pad * v.Forward.Z, reach * v.Forward.Z) + spanZ);
            int x0 = (int)MathF.Floor(minX / page), x1 = (int)MathF.Floor(maxX / page);
            int z0 = (int)MathF.Floor(minZ / page), z1 = (int)MathF.Floor(maxZ / page);
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                    WantPage(in v, new PageKey(k, x, z), page);
        }
        _wanted.Sort(static (a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : b.Key.Level.CompareTo(a.Key.Level));
        _wantedView = v;
        _wantedReach = reachCap;
        _wantedValid = true;
    }

    /// <summary>
    /// Adds page <paramref name="key"/> (its side <paramref name="page"/>) to the frame's pages when the view reads it.
    /// </summary>
    void WantPage(in CacheView v, PageKey key, float page)
    {
        int k = key.Level;
        var xz = new Vector2((key.X + 0.5f) * page, (key.Z + 0.5f) * page);
        float radius = 0.71f * page + PageBorder * CacheTexel * (1 << k);

        // First against the focus's height with room for the relief, then at the ground's own height.
        if (!InView(in v, new Vector3(xz.X, v.Focus.Y, xz.Y), radius + 300)) return;

        var centre = new Vector3(xz.X, _terrain.HeightAt(xz.X, xz.Y), xz.Y);
        if (!InView(in v, centre, radius + MathF.Min(0.5f * page, 20))) return;

        float d = Vector3.Distance(centre, v.Eye), near = MathF.Max(d - radius, 1e-3f), far = d + radius;
        float sine = MathF.Abs(v.Eye.Y - centre.Y) / MathF.Max(d, 1e-3f);
        float low = MathF.Max(MathF.Min(LevelAt(in v, near, sine), LevelAt(in v, near, 1)), 0);
        float high = MathF.Min(MathF.Max(LevelAt(in v, far, sine), 0), CacheLevels - 1);
        if (high < k || low >= k + 1 || near > Reach) return;

        float priority = Vector3.Distance(centre, v.Focus);
        Want(key, priority);
    }

    #endregion

    #region Baking

    /// <summary>
    /// When set by <see cref="OriginChanged"/>, the next <see cref="BakeWanted"/> refreshes every wanted page in view in one frame.
    /// </summary>
    bool _flushAll;

    /// <summary>
    /// Marks every cached page dirty after a virtual zone origin shift and lifts the per-frame refresh cap for the next frame.
    /// </summary>
    public void OriginChanged()
    {
        GroundChanged(new Vector4(-Data.World.WorldLayout.HalfWorldSize, -Data.World.WorldLayout.HalfWorldSize,
            Data.World.WorldLayout.HalfWorldSize, Data.World.WorldLayout.HalfWorldSize));
        _flushAll = true;
    }

    /// <summary>
    /// World rectangles (x0, z0, x1, z1) whose ground changed (<see cref="GroundChanged"/>) since the last <see cref="Record"/>.
    /// </summary>
    readonly List<Vector4> _groundChanged = [];

    /// <summary>
    /// Bakes the pages the view reads that the pool has not, the nearest to <paramref name="focus"/> first, a few a frame (before the scene, outside
    /// a pass). <paramref name="fieldOfView"/> is the vertical one, <paramref name="height"/> the picture's in rendered pixels.
    /// </summary>
    public void Record(Vector3 eye, Vector3 focus, float fieldOfView, float aspect, int height)
    {
        long now = Environment.TickCount64;
        var guard = _terrain.TextureSet?.Guard;
        if (!CanUsePool(guard, now)) return;

        if (_terrain.TextureSet is not { HasBiomes: true, MapState: 2 } t || _terrain.FrameOptions is not { Textures: true })
        {
            if (_held.Count > 0) ForgetPages();

            return;
        }

        var c = _terrain.MaterialConstants();
        if (c.Parallax <= 0)
        {
            ReleaseCache();
            return;
        }

        var view = View(eye, focus, fieldOfView, aspect, height, in c);

        // The bake has no march (its program is built without it); uParallax gives the relief height's depth.
        (c.Displace, c.FarStart, c.FarEnd, c.Debug, c.Grid) = (0, 1e9f, 2e9f, 0, 0);
        (c.InteriorCut, c.BloodCount, c.FieldCount, c.BakeLevels) = (0, 0, 0, 0);

        int key = HashCode.Combine(CacheKey(in c, t.MaterialVersion), _meshSpacing, MathF.Round(_texelDistance / 64));
        if (key != _cacheKey) ResetCacheInputs(key, t);

        _frame++;
        _sun = Vector3.Normalize(_terrain.SunDirection);
        MarkGroundChanged();
        MoveWindows(eye);
        CollectWanted(in view);
        if (!EnsurePool(guard, now)) return;

        BakeWanted(ref c);
        UploadTables();
    }

    /// <summary>
    /// The view the pages are chosen for.
    /// </summary>
    CacheView View(Vector3 eye, Vector3 focus, float fieldOfView, float aspect, int height, in TerrainConstants c)
    {
        var forward = focus - eye;
        forward = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : -Vector3.UnitY;
        var side = Vector3.Cross(forward, Vector3.UnitY);
        var right = side.LengthSquared() > 1e-6f ? Vector3.Normalize(side) : Vector3.UnitX;
        float tanY = MathF.Tan(fieldOfView / 2);
        _meshSpacing = c.Displace > 0 && c.TessDetail > 0 ? 0.6f / c.TessDetail : -1;
        _texelDistance = Math.Max(height, 1) / (2 * tanY * MathF.Pow(2, Bias));
        _marchEnd = c.ParallaxEnd > 0 ? c.ParallaxEnd : float.MaxValue;

        float tanX = tanY * aspect;
        return new CacheView(eye, focus, forward, right, Vector3.Cross(right, forward), tanX, tanY,
            MathF.Sqrt(1 + tanX * tanX), MathF.Sqrt(1 + tanY * tanY), 2 * tanY / Math.Max(height, 1), Bias);
    }

    /// <summary>
    /// The bias of the cache's level: the upscaler's texture bias (negative), which the layers' sampler takes, less <see cref="BiasSlack"/>.
    /// </summary>
    float Bias => MathF.Min(_gpu.LodBias + BiasSlack, 0);

    /// <summary>
    /// The ground over world rectangle <paramref name="rect"/> (x0, z0, x1, z1) changed (a terrain patch, docs/game/terrain-patches.md): the
    /// pages over it are baked again over the next frames.
    /// </summary>
    public void GroundChanged(Vector4 rect)
    {
        if (_cacheHeight is not null) _groundChanged.Add(rect);
    }

    /// <summary>
    /// Marks the pages over <see cref="_groundChanged"/> as baked from an older ground.
    /// </summary>
    void MarkGroundChanged()
    {
        if (_groundChanged.Count == 0) return;

        for (int i = 0; i < _slots.Length; i++)
        {
            if (!_slots[i].Used) continue;

            var key = _slots[i].Key;
            float texel = CacheTexel * (1 << key.Level), page = texel * PageInner, border = texel * PageBorder;
            float x0 = key.X * page - border, z0 = key.Z * page - border, x1 = (key.X + 1) * page + border, z1 = (key.Z + 1) * page + border;
            foreach (var r in _groundChanged)
                if (r.X < x1 && r.Z > x0 && r.Y < z1 && r.W > z0) _slots[i].Version = -1;
        }
        _groundChanged.Clear();
    }

    /// <summary>
    /// The inputs changed: every page is baked again while it is read.
    /// </summary>
    void ResetCacheInputs(int key, TerrainTextures t)
    {
        _cacheKey = key;
        _version++;
        _wantedValid = false;
        // Within this the biomes' distance fade (far = distance / fade distance − 0.3) has not begun: the bake has none.
        _cacheReach = 0.3f * t.Resident.Select(b => b.FadeDistance).Where(f => f > 0).DefaultIfEmpty(float.MaxValue).Min();
    }

    /// <summary>
    /// Bakes this frame's share of <see cref="_wanted"/>: pages the pool has not (<see cref="PageBakes"/>, the nearest to the focus first, the
    /// coarser level first among equals so a page's next coarser one is there with it), then pages of older inputs (<see cref="PageRefreshes"/>).
    /// </summary>
    void BakeWanted(ref TerrainConstants c)
    {
        IGpuCommandList? cmd = null;
        bool flush = _flushAll;
        _flushAll = false;
        int bakes = flush ? _wanted.Count : PageBakes, refreshes = flush ? _wanted.Count : PageRefreshes;

        foreach (var (key, _) in _wanted)
        {
            if (bakes <= 0 && refreshes <= 0) break;

            if (_held.TryGetValue(key, out int held))
            {
                bool current = _slots[held].Version == _version && Vector3.Dot(_slots[held].Sun, _sun) >= SunKept;
                if (current || refreshes <= 0) continue;

                refreshes--;
                Bake(ref cmd, held, ref c);
                continue;
            }

            if (bakes <= 0) continue;

            // A capped pool can lack thousands of wanted pages. Once no slot is free, only refreshes can run this frame.
            if (Take() is not { } slot)
            {
                bakes = 0;
                continue;
            }

            bakes--;
            _slots[slot] = new Slot { Key = key, Wanted = _frame, Used = true };
            _held[key] = slot;
            Bake(ref cmd, slot, ref c);
            SetEntry(key, slot + 1);
        }

        if (cmd is null) return;

        cmd.Order();
        _gpu.EndNative(cmd);

        // The fine relief's deviation over the pages just baked, each step in a list of its own: it reads what the one before drew.
        BakeDeviation(ref c, _cacheDevBlocks!, DevSide, 0);
        BakeDeviation(ref c, _cacheDev!, 1, 1);
        _baked.Clear();
    }

    /// <summary>
    /// One step of the deviation passes over <see cref="_baked"/>, into <paramref name="target"/> (<paramref name="side"/> texels a page):
    /// <paramref name="step"/> 0 the blocks from the fine relief, 1 the page from the blocks.
    /// </summary>
    void BakeDeviation(ref TerrainConstants c, GpuTexture target, int side, int step)
    {
        var cmd = _gpu.BeginNative("terrain relief cache deviation");
        var p = _devProgram!;
        foreach (int slot in _baked)
        {
            c.BakeOrigin[1] = new Vector4(0, slot, step, 0);
            c.BakeOrigin[7] = new Vector4(_cacheTableIndex, _cacheFineIndex, _cacheDevIndex, _cacheDevBlocksIndex);
            var t = PassTargets.Of(target, null);
            t = t with { Colour = new RenderTarget(target.Attachment(0, slot), LoadOp.DontCare, default) };
            cmd.BeginRendering(t.Rendering);
            var state = DrawState.For(t.Formats, _gpu.DepthClamp);
            state.Record(cmd, t);
            cmd.BindPipeline(_devPipeline ??=
                _gpu.Pipelines.Get(state.Pipeline(p.P, new VertexLayout(), PrimitiveType.Triangles, t.Formats, "terrain relief cache deviation")));
            var view = new ViewConstants { ViewProjection = Matrix4x4.Identity, Eye = Vector3.Zero, LightDir = Vector3.UnitY, FogDistance = 0 };
            var binding = _nativeFrame.Prepare(in view);
            NativeFrame.Record(cmd, p.P, in binding);
            var slice = _gpu.Frame.WriteConstants(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<TerrainConstants>(in c)),
                _uniformAlign);
            var set = _terrain.ConstantSetOf(slice.Handle);
            uint offset = (uint)slice.Offset;
            cmd.BindSets(p.P, TerrainShaders.ConstantsSet, new ReadOnlySpan<GpuSet>(in set), new ReadOnlySpan<uint>(in offset));
            var push = new TerrainBakePush { Pass = 0 };
            cmd.PushConstants(p.P, GpuStage.Vertex | GpuStage.Fragment, in push);
            cmd.SetViewport(new PixelViewport(0, 0, side, side));
            cmd.SetScissor(new PixelRect(0, 0, (uint)side, (uint)side));
            cmd.Draw(3, 1);
            cmd.EndRendering();
        }
        cmd.Order();
        _gpu.EndNative(cmd);
    }

    /// <summary>
    /// A slot for a new page: a free one, else that of the page longest unread, when no frame of the last <see cref="KeepFrames"/> read it.
    /// </summary>
    int? Take()
    {
        if (_free.TryPop(out int free)) return free;

        int oldest = -1;
        for (int i = 0; i < _slots.Length; i++)
            if (oldest < 0 || _slots[i].Wanted < _slots[oldest].Wanted) oldest = i;
        if (oldest < 0 || _slots[oldest].Wanted > _frame - KeepFrames) return null;

        Release(oldest);
        return _free.Pop();
    }

    /// <summary>
    /// Bakes the page of <paramref name="slot"/>, its border with it: the height, the fine relief and the shadow in one pass.
    /// </summary>
    void Bake(ref IGpuCommandList? cmd, int slot, ref TerrainConstants c)
    {
        cmd ??= _gpu.BeginNative("terrain material cache");
        _baked.Add(slot);
        var key = _slots[slot].Key;
        float texel = CacheTexel * (1 << key.Level), page = texel * PageInner;
        _slots[slot].Version = _version;
        _slots[slot].Sun = _sun;
        c.BakeOrigin[2] = new Vector4(_sun, 0);
        // The bake reads its page here (MaterialBakeFragmentNative): x, z of the first inner texel's corner and the texel.
        c.BakeOrigin[0] = new Vector4(key.X * page, key.Z * page, texel, PageBorder);
        // The fine relief is the height less its level at the mesh's spacing where a pixel reads this page (the layers' march: a segment
        // max(0.6, 0.004 x distance) over the detail; 0: the ground is not displaced), the distance being the middle of those the level is read from:
        float segment = _meshSpacing * MathF.Max(1, 1.41f * texel * _texelDistance * 0.004f / 0.6f);
        c.BakeOrigin[1] = new Vector4(_meshSpacing < 0 ? 0 : segment, 0, 0, 0);
        var p = _cacheProgram!;
        var t = PassTargets.Of(_cacheHeight, null, _cacheFine, _cacheShade);
        t = t with
        {
            Colour = new RenderTarget(_cacheHeight!.Attachment(0, slot), LoadOp.DontCare, default),
            Extra = new RenderTarget(_cacheFine!.Attachment(0, slot), LoadOp.DontCare, default),
            Extra2 = new RenderTarget(_cacheShade!.Attachment(0, slot), LoadOp.DontCare, default),
        };
        cmd.BeginRendering(t.Rendering);
        var state = DrawState.For(t.Formats, _gpu.DepthClamp);
        state.Record(cmd, t);
        cmd.BindPipeline(_cachePipeline ??=
            _gpu.Pipelines.Get(state.Pipeline(p.P, new VertexLayout(), PrimitiveType.Triangles, t.Formats, "terrain material bake")));
        var view = new ViewConstants { ViewProjection = Matrix4x4.Identity, Eye = Vector3.Zero, LightDir = Vector3.UnitY, FogDistance = 0 };
        var binding = _nativeFrame.Prepare(in view);
        NativeFrame.Record(cmd, p.P, in binding);
        var slice = _gpu.Frame.WriteConstants(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<TerrainConstants>(in c)),
            _uniformAlign);
        var set = _terrain.ConstantSetOf(slice.Handle);
        uint offset = (uint)slice.Offset;
        cmd.BindSets(p.P, TerrainShaders.ConstantsSet, new ReadOnlySpan<GpuSet>(in set), new ReadOnlySpan<uint>(in offset));
        var push = new TerrainBakePush { Pass = 0 };
        cmd.PushConstants(p.P, GpuStage.Vertex | GpuStage.Fragment, in push);
        cmd.SetViewport(new PixelViewport(0, 0, PageSide, PageSide));
        cmd.SetScissor(new PixelRect(0, 0, PageSide, PageSide));
        cmd.Draw(3, 1);
        cmd.EndRendering();
    }

    #endregion

    /// <summary>
    /// The cache's tables for the patches' colour programs (<see cref="TerrainRenderer.MaterialConstants"/>); none in the texture field (its tiles
    /// are not blended) or a debug view. Per level: x, z of its window's first page corner, the texel, the window's side in pages; the last entry's
    /// x and y are the tables' and the fine relief's bindless indices.
    /// </summary>
    public void Apply(ref TerrainConstants c)
    {
        if (!TerrainMaterialCache.Enabled || TerrainSimpleShading.Enabled || _cacheHeight is null || c.FieldCount > 0 || c.Debug != 0) return;
        if (_held.Count == 0) return;

        for (int k = 0; k < CacheLevels; k++)
        {
            float page = PageWorld(k);
            c.BakeOrigin[k] = _window[k] is { } w ? new Vector4(w.X * page, w.Z * page, CacheTexel * (1 << k), TableSide) : default;
        }
        c.BakeOrigin[7] = new Vector4(_cacheTableIndex, _cacheFineIndex, _cacheDevIndex, _cacheDevBlocksIndex);
        (c.BakeAlbedo, c.BakeNormal, c.BakeLevels, c.BakeReach, c.BakeBias) = (_cacheShadeIndex, _cacheHeightIndex, CacheLevels, Reach, Bias);
    }

    /// <summary>
    /// Frees the pool, its bindless entries and the program.
    /// </summary>
    public void Dispose()
    {
        ReleaseCache();
        _making.Dispose();
        _cacheProgram?.Dispose();
        _devProgram?.Dispose();
    }

    /// <summary>
    /// What the baked material depends on besides the place: the textures and maps by their bindless indices, the overlay window, the biomes'
    /// parameter rows (<see cref="TerrainTextures.MaterialVersion"/>: residency and near slots), the switches.
    /// </summary>
    static int CacheKey(in TerrainConstants c, int version)
    {
        var h = new HashCode();
        h.Add(c.Region);
        h.Add(c.Diffuse);
        h.Add(c.Normal);
        h.Add(c.DiffuseMid);
        h.Add(c.NormalMid);
        h.Add(c.DiffuseHigh);
        h.Add(c.NormalHigh);
        h.Add(c.DiffuseFar);
        h.Add(c.NormalFar);
        h.Add(c.FarLod);
        h.Add(c.Params);
        h.Add(c.Cells);
        h.Add(c.BlendMap);
        h.Add(c.Overlay);
        h.Add(c.Colour);
        h.Add(c.Ground);
        h.Add(c.WorldColour);
        h.Add(c.MapState);
        h.Add(c.NormalMaps);
        h.Add(c.Textured);
        h.Add(c.CliffEps);
        h.Add(c.HasGround);
        h.Add(c.HasWorldColour);
        h.Add(version);
        // The baked relief height.
        h.Add(c.Height);
        h.Add(c.Relief);
        h.Add(c.OverlayRelief);
        h.Add(c.MaxDepth);
        h.Add(c.TargetSlope);
        h.Add(c.ScaleFollow);
        h.Add(c.Parallax);
        h.Add(c.CliffScale);
        h.Add(c.CliffExtra.Z);
        return h.ToHashCode();
    }
}
