using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// A traced terrain grid of <paramref name="cells"/> quads a side, <paramref name="spacing"/> apart, held as world-anchored tiles of
/// <see cref="TileCells"/> quads: a static, compacted structure per tile, all of them over one index buffer. The window of tiles follows the eye a tile
/// at a time; a tile is built when it enters, or again when its sampled heights changed (the streamed fine heights moved, or the finer grid
/// <paramref name="holeOf"/> it leaves its ground to moved), never otherwise.
/// </summary>
internal sealed class TerrainTiles(GpuContext ctx, AccelerationStructureScratch scratch, string name, int cells, float spacing,
    TerrainTiles? sharedWith = null, TerrainTiles? holeOf = null, float slack = 0.5f, int maxCache = 32) : IDisposable
{
    #region Window

    /// <summary>
    /// A tile's quads a side: its 129² vertices and the shared indices of <see cref="Indices"/>.
    /// </summary>
    public const int TileCells = 128;

    /// <summary>
    /// Weighted BLAS build cost per tile (triangles plus compaction/barrier overhead) for the scene's shared per-frame budget.
    /// </summary>
    public const int TileBuildCost = TileCells * TileCells * 2 + 4_000;

    /// <summary>
    /// A finished sampling waits for the scene's commit at most this many updates (a camera that stopped).
    /// </summary>
    const int MaxWait = 8;

    /// <summary>
    /// The tiles held, by their world index (a tile starts at index × <see cref="TileSide"/>).
    /// </summary>
    readonly Dictionary<(int X, int Z), Tile> _tiles = [];

    /// <summary>
    /// Recently dropped tiles kept for reuse when the camera orbits back, keyed by world index.
    /// </summary>
    readonly Dictionary<(int X, int Z), Tile> _cache = [];

    /// <summary>
    /// The tiles outside a newly installed window (reused list).
    /// </summary>
    readonly List<(int X, int Z)> _leaving = [];

    /// <summary>
    /// The sampling running in the background, if any.
    /// </summary>
    Task<Sampling>? _job;

    /// <summary>
    /// A sampling currently being built across frames under the shared tile budget, awaiting atomic commit into <see cref="_tiles"/>.
    /// </summary>
    StagedInstall? _staged;

    /// <summary>
    /// Monotonic update counter for LRU eviction of <see cref="_cache"/>.
    /// </summary>
    long _update;

    /// <summary>
    /// The window centre (a tile corner's index) of the last sampling started.
    /// </summary>
    (int X, int Z) _requested;

    /// <summary>
    /// The fine heights the installed tiles were sampled with (the same window means the same heights).
    /// </summary>
    HeightWindow? _sampledWith;

    /// <summary>
    /// The finer grid's square the installed tiles were sampled with (<see cref="Hole"/>).
    /// </summary>
    Vector4 _sampledHole;

    /// <summary>
    /// The <see cref="HeightSnapshot.Version"/> the installed tiles were sampled at: a terrain patch changes the heights in place.
    /// </summary>
    int _sampledVersion;

    /// <summary>
    /// Whether a sampling was started yet.
    /// </summary>
    bool _hasRequested;

    /// <summary>
    /// The updates a finished sampling has waited for a commit.
    /// </summary>
    int _waited;

    /// <summary>
    /// The traced sun's mask of the grid: the fine one's, or the coarse one's for the middle and the coarse grids.
    /// </summary>
    public byte Mask => spacing < TracedSunShaders.MidTerrainSpacing ? TracedSunShaders.TerrainFine : TracedSunShaders.TerrainCoarse;

    /// <summary>
    /// The grid follows the drawn ground's curved outline (<see cref="HeightSnapshot.SmoothHeightAt"/>): the fine one; the others take the heights
    /// between the samples straight, as the far ground is drawn.
    /// </summary>
    bool Smooth => spacing < TracedSunShaders.MidTerrainSpacing;

    /// <summary>
    /// The square, in world units, of the window last asked for (x and z of its least corner, then of its greatest); zero before the first.
    /// </summary>
    public Vector4 Requested => _hasRequested ? WindowSquare(_requested) : default;

    /// <summary>
    /// The finer grid's requested square this grid leaves its ground to, less one of this grid's quads (so the two overlap by up to two quads and
    /// leave no gap); zero without one.
    /// </summary>
    Vector4 Hole => holeOf?.Requested is { } s && s != default ? s + new Vector4(spacing, spacing, -spacing, -spacing) : default;

    /// <summary>
    /// The tiles held, each with its structure and record.
    /// </summary>
    public Dictionary<(int X, int Z), Tile>.ValueCollection Tiles => _tiles.Values;

    /// <summary>
    /// A tile's side in world units.
    /// </summary>
    float TileSide => TileCells * spacing;

    /// <summary>
    /// The window's tiles a side.
    /// </summary>
    int Across => cells / TileCells;

    /// <summary>
    /// The grid's index among the scene's (0 fine, 1 middle, 2 coarse: the fine one shares no indices, the coarse one is sunk under the middle one),
    /// for the GI diagnostics' per-grid columns.
    /// </summary>
    int Grid => sharedWith is null ? 0 : holeOf is null ? 1 : 2;

    /// <summary>
    /// Compacts the finished tiles, advances any staged install within <paramref name="buildBudget"/>, installs a finished sampling (on
    /// <paramref name="install"/>, the first one, or one that waited <see cref="MaxWait"/> updates) and starts sampling when the window moved or the
    /// fine heights changed; the first window is made at once.
    /// </summary>
    public void Update(Func<CommandList> open, Vector3 eye, HeightSnapshot heights, bool install, ref int buildBudget)
    {
        _update++;
        CompactTiles(open);

        if (_staged is not null) AdvanceStaged(open, ref buildBudget);

        bool waited = _job is { IsCompleted: true } && ++_waited >= MaxWait;
        if (_staged is null && _job is { IsCompleted: true } && (install || waited || _tiles.Count == 0))
            BeginInstall(open, TakeJob(), install ? "commit" : waited ? "wait" : "empty", ref buildBudget);

        var centre = Centre(eye);
        if (_staged is null && _job is null && RequestReason(centre, heights) is { } reason)
        {
            long cpu = GiDiagnostics.Now();
            Request(open, centre, heights, reason, ref buildBudget);
            GiDiagnostics.Lap(ref cpu, GiDiag.CpuTerrainRequest);
        }

        QueueCompaction();
        _compaction.Flush(open);
    }

    /// <summary>
    /// Why the window around <paramref name="centre"/> is to be sampled: the first, the window moved, or the installed tiles' heights are stale (the
    /// fine heights, the finer grid's square or a terrain patch changed them); null when none of these.
    /// </summary>
    string? RequestReason((int X, int Z) centre, HeightSnapshot heights) =>
        !_hasRequested ? "first"
        : centre != _requested ? "moved"
        : !ReferenceEquals(heights.Fine, _sampledWith) ? "fine"
        : Hole != _sampledHole ? "hole"
        : heights.Version != _sampledVersion ? "version"
        : null;

    /// <summary>
    /// The window centre for <paramref name="eye"/>: the last requested one while the eye stays within <paramref name="slack"/> tiles of it, else
    /// the tile corner nearest the eye.
    /// </summary>
    (int X, int Z) Centre(Vector3 eye)
    {
        float x = eye.X / TileSide, z = eye.Z / TileSide;
        if (_hasRequested && MathF.Abs(x - _requested.X) <= slack && MathF.Abs(z - _requested.Z) <= slack) return _requested;

        return ((int)MathF.Round(x), (int)MathF.Round(z));
    }

    /// <summary>
    /// Starts sampling the window around <paramref name="centre"/>: only missing tiles and tiles whose heights or hole overlap changed (skipping
    /// tiles already valid in <see cref="_cache"/>). The first window is sampled and installed at once (the first frames see the terrain).
    /// </summary>
    void Request(Func<CommandList> open, (int X, int Z) centre, HeightSnapshot heights, string reason, ref int buildBudget)
    {
        var hole = Hole;
        bool fineOrVersion = !ReferenceEquals(heights.Fine, _sampledWith) || heights.Version != _sampledVersion;
        bool holeChanged = hole != _sampledHole;
        var keys = new List<(int X, int Z)>();
        foreach (var key in Window(centre))
        {
            bool heldValid = _tiles.ContainsKey(key) && !fineOrVersion
                && (!holeChanged || (!OverlapsHole(key, _sampledHole) && !OverlapsHole(key, hole)));
            if (heldValid) continue;

            if (_cache.TryGetValue(key, out var cached) && IsCacheValid(cached, key, heights, hole)) continue;

            keys.Add(key);
        }

        GiDiagnostics.Note(GiDiagnostics.Grid(GiDiagText.TerrainRequestFine, Grid), reason);
        GiDiagnostics.Add(GiDiagnostics.Grid(GiDiag.TerrainRequestedFine, Grid), keys.Count);
        _hasRequested = true;
        _requested = centre;
        _job = keys.Count == 0
            ? Task.FromResult(new Sampling(centre, heights.Fine, hole, heights.Version, [], 0))
            : Task.Run(() => Sample(centre, heights, hole, keys));
        if (_tiles.Count > 0) return;

        _job.Wait();
        BeginInstall(open, TakeJob(), "first", ref buildBudget);
    }

    /// <summary>
    /// Whether tile <paramref name="key"/> overlaps <paramref name="hole"/> in world XZ.
    /// </summary>
    bool OverlapsHole((int X, int Z) key, Vector4 hole) =>
        hole.Z > hole.X && (key.X + 1) * TileSide > hole.X && key.X * TileSide < hole.Z
        && (key.Z + 1) * TileSide > hole.Y && key.Z * TileSide < hole.W;

    /// <summary>
    /// Whether a cached tile's sampled heights and hole overlap match the current snapshot.
    /// </summary>
    bool IsCacheValid(Tile cached, (int X, int Z) key, HeightSnapshot heights, Vector4 hole) =>
        ReferenceEquals(cached.With, heights.Fine) && cached.Version == heights.Version
        && (cached.Hole == hole || (!OverlapsHole(key, cached.Hole) && !OverlapsHole(key, hole)));

    /// <summary>
    /// The window's tiles around <paramref name="centre"/>.
    /// </summary>
    IEnumerable<(int X, int Z)> Window((int X, int Z) centre)
    {
        int half = Across / 2;
        for (int z = centre.Z - half; z < centre.Z + half; z++)
            for (int x = centre.X - half; x < centre.X + half; x++) yield return (x, z);
    }

    /// <summary>
    /// The window's square in world units around <paramref name="centre"/>.
    /// </summary>
    Vector4 WindowSquare((int X, int Z) centre)
    {
        int half = Across / 2;
        return new Vector4((centre.X - half) * TileSide, (centre.Z - half) * TileSide, (centre.X + half) * TileSide, (centre.Z + half) * TileSide);
    }

    /// <summary>
    /// The finished sampling, forgotten.
    /// </summary>
    Sampling TakeJob()
    {
        var done = _job!.Result;
        _job = null;
        _waited = 0;
        return done;
    }

    #endregion

    #region Sampling

    /// <summary>
    /// A sampling's result: its window, the fine heights, the hole and the heights' version it used, per tile its positions (pooled,
    /// <see cref="Vertices"/> of them, relative to the tile's corner) and their hash, and its time on the worker in ms.
    /// </summary>
    sealed record Sampling(
        (int X, int Z) Centre, HeightWindow? With, Vector4 Hole, int Version, List<((int X, int Z) Key, Vector3[] Positions, ulong Hash)> Tiles,
        double Ms);

    /// <summary>
    /// A tile's vertices.
    /// </summary>
    static int Vertices => (TileCells + 1) * (TileCells + 1);

    /// <summary>
    /// Samples the heights of <paramref name="keys"/> (a background task).
    /// </summary>
    Sampling Sample((int X, int Z) centre, HeightSnapshot heights, Vector4 hole, List<(int X, int Z)> keys)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        var tiles = new List<((int, int), Vector3[], ulong)>(keys.Count);
        foreach (var key in keys)
        {
            var positions = ArrayPool<Vector3>.Shared.Rent(Vertices);
            SampleTile(key, heights, hole, positions);
            tiles.Add((key, positions, Hash(positions.AsSpan(0, Vertices))));
        }

        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return new Sampling(centre, heights.Fine, hole, heights.Version, tiles, ms);
    }

    /// <summary>
    /// One tile's positions relative to its corner. A vertex's world position is worked out from integers, so two tiles' shared edge has the same
    /// heights and, the corners and the origin being whole numbers, the same place (no crack between tiles). A vertex in <paramref name="hole"/> is
    /// sunk (<see cref="TracedSunShaders.SunkTerrainHeight"/>): the finer grid holds that ground.
    /// </summary>
    void SampleTile((int X, int Z) key, HeightSnapshot heights, Vector4 hole, Vector3[] into)
    {
        int n = TileCells + 1;
        for (int j = 0; j < n; j++)
        {
            for (int i = 0; i < n; i++)
            {
                float x = (key.X * TileCells + i) * spacing, z = (key.Z * TileCells + j) * spacing;
                bool sunk = hole.Z > hole.X && x > hole.X && x < hole.Z && z > hole.Y && z < hole.W;
                float y = sunk ? TracedSunShaders.SunkTerrainHeight : Smooth ? heights.SmoothHeightAt(x, z) : heights.HeightAt(x, z);
                into[j * n + i] = new Vector3(i * spacing, y, j * spacing);
            }
        }
    }

    /// <summary>
    /// A 64-bit FNV-1a hash of the positions' bits: an unchanged tile is not built again.
    /// </summary>
    static ulong Hash(ReadOnlySpan<Vector3> positions)
    {
        ulong h = 14695981039346656037;
        foreach (uint v in MemoryMarshal.Cast<Vector3, uint>(positions))
        {
            h ^= v;
            h *= 1099511628211;
        }

        return h;
    }

    #endregion

    #region Building

    /// <summary>
    /// The shared index buffer (<see cref="TileCells"/>² quads, counter-clockwise seen from above): this grid's, or the one it shares.
    /// </summary>
    DeviceBuffer? _indices;

    /// <summary>
    /// The tiles' indices, made on first use; a grid made with <c>sharedWith</c> uses that grid's.
    /// </summary>
    DeviceBuffer Indices => sharedWith?.Indices ?? (_indices ??= MakeIndices());

    /// <summary>
    /// In-progress atomic install of a completed <see cref="Sampling"/>, built up to the shared per-frame budget before committing all tiles
    /// into <see cref="_tiles"/> together so <see cref="Square"/> stays rectangular.
    /// </summary>
    sealed class StagedInstall(Sampling done, string trigger, List<((int X, int Z) Key, Tile Tile)> built)
    {
        public readonly Sampling Done = done;
        public readonly string Trigger = trigger;
        public readonly List<((int X, int Z) Key, Tile Tile)> Built = built;
        public int Next;
    }

    /// <summary>
    /// Begins installing <paramref name="done"/>: uploads changed tiles, builds up to <paramref name="buildBudget"/> of them (unlimited when
    /// <see cref="_tiles"/> is empty), and commits once all are built.
    /// </summary>
    void BeginInstall(Func<CommandList> open, Sampling done, string trigger, ref int buildBudget)
    {
        long cpu = GiDiagnostics.Now();
        var pending = new List<((int X, int Z) Key, Tile Tile)>();
        foreach (var (key, positions, hash) in done.Tiles)
        {
            if (!_tiles.TryGetValue(key, out var held) || held.Hash != hash)
                pending.Add((key, CreateTile(key, positions, hash, done.With, done.Hole, done.Version)));
            ArrayPool<Vector3>.Shared.Return(positions);
        }

        _staged = new StagedInstall(done, trigger, pending);
        AdvanceStaged(open, ref buildBudget, cpu);
    }

    /// <summary>
    /// Builds the next batch of staged tiles within <paramref name="buildBudget"/> and commits the window once every tile is built.
    /// </summary>
    void AdvanceStaged(Func<CommandList> open, ref int buildBudget, long cpuStart = 0)
    {
        long cpu = cpuStart != 0 ? cpuStart : GiDiagnostics.Now();
        var staged = _staged!;
        bool unlimited = _tiles.Count == 0;
        int limit = unlimited ? staged.Built.Count - staged.Next : Math.Max(buildBudget, 0);
        int count = Math.Min(limit, staged.Built.Count - staged.Next);
        if (count > 0)
        {
            var cmd = open();
            var barrier = GiDiagnostics.Begin(ctx, cmd);
            cmd.Barrier(BarrierBatch.Full);
            GiDiagnostics.End(ctx, barrier, GiDiag.GpuTerrainBarrier, cmd);

            var builds = GiDiagnostics.Begin(ctx, cmd);
            for (int i = 0; i < count; i++) Build(cmd, staged.Built[staged.Next + i].Tile);
            GiDiagnostics.End(ctx, builds, GiDiag.GpuTerrainBuild, cmd);

            staged.Next += count;
            if (!unlimited) buildBudget -= count;
        }

        if (staged.Next < staged.Built.Count)
        {
            GiDiagnostics.Lap(ref cpu, GiDiag.CpuTerrainInstall);
            return;
        }

        CommitStaged(staged);
        _staged = null;
        GiDiagnostics.Lap(ref cpu, GiDiag.CpuTerrainInstall);
    }

    /// <summary>
    /// Atomically swaps <paramref name="staged"/>'s built tiles and any valid <see cref="_cache"/> hits into <see cref="_tiles"/>, then moves
    /// leaving tiles into <see cref="_cache"/>.
    /// </summary>
    void CommitStaged(StagedInstall staged)
    {
        var done = staged.Done;
        foreach (var (key, tile) in staged.Built)
        {
            if (_tiles.Remove(key, out var old)) old.Dispose();
            if (_cache.Remove(key, out var oldCached)) oldCached.Dispose();
            tile.LastUsed = _update;
            _tiles[key] = tile;
        }

        foreach (var key in Window(done.Centre))
        {
            if (_tiles.ContainsKey(key)) continue;
            if (_cache.Remove(key, out var cached))
            {
                cached.Hole = done.Hole;
                cached.LastUsed = _update;
                _tiles[key] = cached;
            }
        }

        int dropped = DropOutside(done.Centre);
        _sampledWith = done.With;
        _sampledHole = done.Hole;
        _sampledVersion = done.Version;
        NoteInstall(done, staged.Trigger, staged.Built.Count, dropped);
    }

    /// <summary>
    /// The GI diagnostics of an installed sampling: why, its tiles, those built and dropped, the uploads and its time on the worker.
    /// </summary>
    void NoteInstall(Sampling done, string trigger, int built, int dropped)
    {
        if (!GiDiagnostics.Recording) return;

        GiDiagnostics.Note(GiDiagnostics.Grid(GiDiagText.TerrainInstallFine, Grid), trigger);
        GiDiagnostics.Add(GiDiagnostics.Grid(GiDiag.TerrainSampledFine, Grid), done.Tiles.Count);
        GiDiagnostics.Add(GiDiagnostics.Grid(GiDiag.TerrainBuiltFine, Grid), built);
        GiDiagnostics.Add(GiDiagnostics.Grid(GiDiag.TerrainDroppedFine, Grid), dropped);
        GiDiagnostics.Add(GiDiag.TerrainUploadKb, built * Vertices * 12 / 1024.0);
        GiDiagnostics.Add(GiDiag.TerrainSampleMs, done.Ms);
    }

    /// <summary>
    /// Allocates and uploads a tile's vertex buffer without touching <see cref="_tiles"/> until commit.
    /// </summary>
    Tile CreateTile((int X, int Z) key, Vector3[] positions, ulong hash, HeightWindow? with, Vector4 hole, int version)
    {
        var vertices = DeviceBuffer.Create(ctx, (ulong)Vertices * 12, BufferUse.Vertex | BufferUse.RayInput, name);
        ctx.Uploads.Write(vertices, 0, MemoryMarshal.AsBytes(positions.AsSpan(0, Vertices)));

        return new Tile
        {
            Corner = new Vector3(key.X * TileSide, 0, key.Z * TileSide),
            Vertices = vertices,
            Hash = hash,
            With = with,
            Hole = hole,
            Version = version,
            LastUsed = _update,
            Record = new GeometryRecord
            {
                Vertices = ctx.Device.Address(vertices.Handle), Indices = ctx.Device.Address(Indices.Handle), Stride = 12, Kind = GeometryRecord.Terrain,
            },
        };
    }

    /// <summary>
    /// Builds a tile's static structure, to be compacted (<see cref="QueueCompaction"/>).
    /// </summary>
    void Build(CommandList cmd, Tile tile)
    {
        var geometry = new TriangleGeometry(tile.Record.Vertices, 12, (uint)Vertices, tile.Record.Indices, TileCells * TileCells * 2);
        var blas = AccelerationStructure.BuildBottom(ctx.Device, cmd, [geometry], name, scratch, fastBuild: ctx.Device.IsRadv, compactable: true);
        tile.Entry = new GiScene.MeshEntry { Blas = blas, CasterIdentity = blas.Address, Records = [], Parts = [], Sources = [] };
    }

    /// <summary>
    /// Moves tiles outside the window around <paramref name="centre"/> into <see cref="_cache"/> (evicting oldest entries past
    /// <paramref name="maxCache"/>); returns how many left the active window.
    /// </summary>
    int DropOutside((int X, int Z) centre)
    {
        int half = Across / 2;
        _leaving.Clear();
        foreach (var key in _tiles.Keys)
        {
            bool inside = key.X >= centre.X - half && key.X < centre.X + half && key.Z >= centre.Z - half && key.Z < centre.Z + half;
            if (!inside) _leaving.Add(key);
        }

        foreach (var key in _leaving)
        {
            if (!_tiles.Remove(key, out var tile)) continue;
            if (maxCache <= 0)
            {
                tile.Dispose();
                continue;
            }
            if (_cache.Remove(key, out var prev)) prev.Dispose();
            tile.LastUsed = _update;
            _cache[key] = tile;
        }

        TrimCache();
        return _leaving.Count;
    }

    /// <summary>
    /// Evicts the least recently used tiles from <see cref="_cache"/> until at most <paramref name="maxCache"/> remain.
    /// </summary>
    void TrimCache()
    {
        while (_cache.Count > maxCache)
        {
            (int X, int Z) oldestKey = default;
            Tile? oldestTile = null;
            long oldestUse = long.MaxValue;
            foreach (var (key, tile) in _cache)
            {
                if (tile.LastUsed < oldestUse) (oldestKey, oldestTile, oldestUse) = (key, tile, tile.LastUsed);
            }
            if (oldestTile is null) break;
            _cache.Remove(oldestKey);
            oldestTile.Dispose();
        }
    }

    /// <summary>
    /// The tile's indices, written.
    /// </summary>
    DeviceBuffer MakeIndices()
    {
        int n = TileCells + 1;
        var idx = new uint[TileCells * TileCells * 6];
        int k = 0;
        for (int j = 0; j < TileCells; j++)
        {
            for (int i = 0; i < TileCells; i++)
            {
                uint a = (uint)(j * n + i), b = a + 1, c = a + (uint)n, d = c + 1;
                idx[k++] = a;
                idx[k++] = c;
                idx[k++] = b;
                idx[k++] = b;
                idx[k++] = c;
                idx[k++] = d;
            }
        }

        var buffer = DeviceBuffer.Create(ctx, (ulong)idx.Length * 4, BufferUse.Index | BufferUse.RayInput, "gi terrain indices");
        ctx.Uploads.Write(buffer, 0, MemoryMarshal.AsBytes(idx.AsSpan()));
        return buffer;
    }

    #endregion

    #region Compaction

    /// <summary>
    /// The compacted-size queries of the tiles' builds.
    /// </summary>
    readonly StaticBlasQueries _compaction = new(ctx);

    /// <summary>
    /// Replaces each tile whose compacted size came back with its compacted copy (a tile freed meanwhile is skipped).
    /// </summary>
    void CompactTiles(Func<CommandList> open)
    {
        GiDiagnostics.GpuSpan copies = default;
        foreach (var (key, blas, label, size) in _compaction.Read())
        {
            var tile = (Tile)key;
            if (tile.Disposed || tile.Entry is not { } entry || entry.Blas != blas) continue;

            tile.Queued = false;
            tile.Compacted = true;
            bool shrinks = size != 0 && size < entry.Blas.Bytes;   // StaticBlasQueries.Compact copies only then
            if (shrinks && GiDiagnostics.Recording && !copies.IsValid) copies = GiDiagnostics.Begin(ctx, open());
            StaticBlasQueries.Compact(ref entry.Blas, open, size, label);
            if (shrinks) GiDiagnostics.Add(GiDiagnostics.Grid(GiDiag.TerrainCompactedFine, Grid), 1);
        }

        if (copies.IsValid) GiDiagnostics.End(ctx, copies, GiDiag.GpuTerrainCopy, open());
    }

    /// <summary>
    /// Queues the tiles not compacted yet, as many as the queries have room for this frame.
    /// </summary>
    void QueueCompaction()
    {
        foreach (var tile in _tiles.Values)
        {
            if (!_compaction.HasRoom) return;
            if (tile.Compacted || tile.Queued || tile.Entry is null) continue;

            _compaction.Enqueue(tile, tile.Entry.Blas, name);
            tile.Queued = true;
        }
    }

    #endregion

    /// <summary>
    /// The square the grid covers, relative to <paramref name="origin"/>: x and z of its least corner, then of its greatest (zero without a grid).
    /// </summary>
    public Vector4 Square(Vector3 origin)
    {
        if (_tiles.Count == 0) return default;

        int x0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, z1 = int.MinValue;
        foreach (var (x, z) in _tiles.Keys)
        {
            x0 = Math.Min(x0, x);
            z0 = Math.Min(z0, z);
            x1 = Math.Max(x1, x + 1);
            z1 = Math.Max(z1, z + 1);
        }

        return new Vector4(x0 * TileSide - origin.X, z0 * TileSide - origin.Z, x1 * TileSide - origin.X, z1 * TileSide - origin.Z);
    }

    /// <summary>
    /// A line for the log: the tiles held and their size.
    /// </summary>
    public string Describe() => _tiles.Count == 0 ? "none" : $"{_tiles.Count} tiles of {TileCells}² × {spacing:0}";

    /// <summary>
    /// Waits for a sampling and frees the tiles, the queries and the indices this grid made.
    /// </summary>
    public void Dispose()
    {
        if (_job is not null)
        {
            _job.Wait();
            foreach (var (_, positions, _) in _job.Result.Tiles) ArrayPool<Vector3>.Shared.Return(positions);
        }

        foreach (var tile in _tiles.Values) tile.Dispose();
        _tiles.Clear();
        foreach (var tile in _cache.Values) tile.Dispose();
        _cache.Clear();
        if (_staged is not null)
        {
            for (int i = 0; i < _staged.Built.Count; i++) _staged.Built[i].Tile.Dispose();
            _staged = null;
        }
        _compaction.Dispose();
        _indices?.Dispose();
    }

    /// <summary>
    /// One tile: its vertices, its structure, its record, and where it stands.
    /// </summary>
    internal sealed class Tile : IDisposable
    {
        /// <summary>
        /// The tile's corner in the world (its vertices are relative to it).
        /// </summary>
        public required Vector3 Corner;

        /// <summary>
        /// The tile's vertices.
        /// </summary>
        public required DeviceBuffer Vertices;

        /// <summary>
        /// The hash of the positions it was built from.
        /// </summary>
        public required ulong Hash;

        /// <summary>
        /// The fine heights window, finer grid hole, and snapshot version this tile was sampled with.
        /// </summary>
        public HeightWindow? With;

        /// <summary>
        /// See <see cref="With"/>.
        /// </summary>
        public Vector4 Hole;

        /// <summary>
        /// See <see cref="With"/>.
        /// </summary>
        public int Version;

        /// <summary>
        /// Last update counter when this tile was active or cached.
        /// </summary>
        public long LastUsed;

        /// <summary>
        /// Its record (its vertices and the shared indices).
        /// </summary>
        public required GeometryRecord Record;

        /// <summary>
        /// Its structure (replaced by the compacted copy); null until built.
        /// </summary>
        public GiScene.MeshEntry? Entry;

        /// <summary>
        /// Whether its compacted size was asked for and not read yet.
        /// </summary>
        public bool Queued;

        /// <summary>
        /// Whether it was compacted (or found not to shrink).
        /// </summary>
        public bool Compacted;

        /// <summary>
        /// Whether it was freed.
        /// </summary>
        public bool Disposed;

        /// <summary>
        /// Frees the structure and the vertices after the frames in flight.
        /// </summary>
        public void Dispose()
        {
            Disposed = true;
            Entry?.Blas.Dispose();
            Vertices.Dispose();
        }
    }
}
