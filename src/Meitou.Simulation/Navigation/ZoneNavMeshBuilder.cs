using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using DotRecast.Recast;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Builds a zone's navmesh from its gathered geometry with Recast (DotRecast): per tile rasterise the triangles with their areas, cut carvers, paint
/// doors, partition, contour and triangulate (<see cref="NavTileBuilder"/>); then stitch the tiles (<see cref="NavTileStitcher"/>), and keep only
/// the regions near a seed (docs/game/pathfinding.md, Generator "Seeds" and `regionPruningSettings`). Radius 0: clearance is a query-time check.
/// </summary>
internal static class ZoneNavMeshBuilder
{
    /// <summary>
    /// The triangles and the volumes of a zone that touch each tile (or its border), by tile.
    /// </summary>
    sealed class TileBuckets
    {
        /// <summary>
        /// Triangle indices per tile.
        /// </summary>
        public readonly List<int>[] Triangles;

        /// <summary>
        /// Carver indices per tile.
        /// </summary>
        public readonly List<int>[] Carvers;

        /// <summary>
        /// Door painter indices per tile.
        /// </summary>
        public readonly List<int>[] Painters;

        /// <summary>
        /// Solid indices per tile.
        /// </summary>
        public readonly List<int>[] Solids;

        /// <summary>
        /// Mesh solid indices per tile.
        /// </summary>
        public readonly List<int>[] MeshSolids;

        /// <summary>
        /// The zone's geometry.
        /// </summary>
        readonly ZoneGeometry _g;

        /// <summary>
        /// Tiles along a zone side.
        /// </summary>
        readonly int _tilesPerSide;

        /// <summary>
        /// A tile's side in world units.
        /// </summary>
        readonly float _tileWorld;

        /// <summary>
        /// The tile border's width in world units.
        /// </summary>
        readonly float _pad;

        /// <summary>
        /// Buckets the zone's triangles (<paramref name="verts"/>, first <paramref name="indexCount"/> entries of <paramref name="indices"/>) and
        /// volumes by tile.
        /// </summary>
        public TileBuckets(ZoneGeometry g, NavBuildSettings s, int tilesPerSide, float tileWorld, float[] verts, int[] indices, int indexCount)
        {
            _g = g;
            _tilesPerSide = tilesPerSide;
            _tileWorld = tileWorld;
            _pad = NavTileBuilder.TileBorderCells * s.CellSize;
            Triangles = new List<int>[tilesPerSide * tilesPerSide];
            Carvers = new List<int>[tilesPerSide * tilesPerSide];
            Painters = new List<int>[tilesPerSide * tilesPerSide];
            Solids = new List<int>[tilesPerSide * tilesPerSide];
            MeshSolids = new List<int>[tilesPerSide * tilesPerSide];
            for (int i = 0; i < Triangles.Length; i++)
            {
                Triangles[i] = [];
                Carvers[i] = [];
                Painters[i] = [];
                Solids[i] = [];
                MeshSolids[i] = [];
            }

            AddTriangles(verts, indices, indexCount);
            AddVolumes();
        }

        /// <summary>
        /// Buckets each triangle by its box.
        /// </summary>
        void AddTriangles(float[] verts, int[] indices, int indexCount)
        {
            for (int t = 0; t < indexCount; t += 3)
            {
                float x0 = float.MaxValue, x1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
                for (int k = 0; k < 3; k++)
                {
                    float x = verts[indices[t + k] * 3], z = verts[indices[t + k] * 3 + 2];
                    x0 = Math.Min(x0, x);
                    x1 = Math.Max(x1, x);
                    z0 = Math.Min(z0, z);
                    z1 = Math.Max(z1, z);
                }

                Add(x0, z0, x1, z1, Triangles, t / 3);
            }
        }

        /// <summary>
        /// Buckets the carvers, the door painters, the solids and the mesh solids by their boxes.
        /// </summary>
        void AddVolumes()
        {
            var g = _g;
            for (int c = 0; c < g.Carvers.Count; c++)
            {
                var (a, b) = Bounds(g.Carvers[c]);
                Add(a.X, a.Y, b.X, b.Y, Carvers, c);
            }

            for (int c = 0; c < g.Painters.Count; c++)
            {
                var (a, b) = Bounds(g.Painters[c]);
                Add(a.X, a.Y, b.X, b.Y, Painters, c);
            }

            for (int c = 0; c < g.Solids.Count; c++)
                Add(g.Solids[c].Min.X, g.Solids[c].Min.Y, g.Solids[c].Max.X, g.Solids[c].Max.Y, Solids, c);

            for (int c = 0; c < g.MeshSolids.Count; c++)
                Add(g.MeshSolids[c].Min.X, g.MeshSolids[c].Min.Y, g.MeshSolids[c].Max.X, g.MeshSolids[c].Max.Y, MeshSolids, c);
        }

        /// <summary>
        /// Adds <paramref name="id"/> to the buckets of the tiles its box touches.
        /// </summary>
        void Add(float x0, float z0, float x1, float z1, List<int>[] buckets, int id)
        {
            var g = _g;
            int tilesPerSide = _tilesPerSide;
            float tileWorld = _tileWorld;

            // A tile also takes what lies in its border (BuildTile).
            x0 -= _pad;
            z0 -= _pad;
            x1 += _pad;
            z1 += _pad;
            int tx0 = Math.Clamp((int)MathF.Floor((x0 - g.ZoneMin.X) / tileWorld), 0, tilesPerSide - 1);
            int tx1 = Math.Clamp((int)MathF.Floor((x1 - g.ZoneMin.X) / tileWorld), 0, tilesPerSide - 1);
            int tz0 = Math.Clamp((int)MathF.Floor((z0 - g.ZoneMin.Y) / tileWorld), 0, tilesPerSide - 1);
            int tz1 = Math.Clamp((int)MathF.Floor((z1 - g.ZoneMin.Y) / tileWorld), 0, tilesPerSide - 1);
            if (x1 < g.ZoneMin.X || x0 > g.ZoneMax.X || z1 < g.ZoneMin.Y || z0 > g.ZoneMax.Y) return;

            for (int tz = tz0; tz <= tz1; tz++)
            {
                for (int tx = tx0; tx <= tx1; tx++)
                    buckets[tz * tilesPerSide + tx].Add(id);
            }
        }
    }

    /// <summary>
    /// Builds the zone's mesh: its tiles, stitched, with their heights and doors, then pruned to the regions near a seed.
    /// </summary>
    public static ZoneNavMesh Build(ZoneGeometry g, NavBuildSettings s, out NavBuildTimes times) => Build(g, s, out times, null);

    /// <summary>
    /// <see cref="Build(ZoneGeometry, NavBuildSettings, out NavBuildTimes)"/> that takes the tiles whose inputs did not change from
    /// <paramref name="reuse"/> (<see cref="NavTileReuse"/>) and leaves it the tiles of this build; null: every tile is built.
    /// </summary>
    public static ZoneNavMesh Build(ZoneGeometry g, NavBuildSettings s, out NavBuildTimes times, NavTileReuse? reuse)
    {
        var total = Stopwatch.StartNew();
        times = new NavBuildTimes();
        int tilesPerSide = TilesPerSide(g, s);
        float tileWorld = s.TileCells * s.CellSize;
        var workers = s.Threads > 0 ? s.Threads : Math.Max(1, Environment.ProcessorCount - 1);
        using var scratch = NavTilePool.Building(Math.Min(workers, tilesPerSide * tilesPerSide));
        var verts = g.Vertices.Count == 0 ? [] : NavTilePool.Floats.Rent(g.Vertices.Count);
        var indices = g.Indices.Count == 0 ? [] : NavTilePool.Ints.Rent(g.Indices.Count);
        var areas = g.Areas.Count == 0 ? [] : NavTilePool.Ints.Rent(g.Areas.Count);
        RcPolyMesh?[] meshes;
        HeightGrid?[]?[] details;
        try
        {
            CollectionsMarshal.AsSpan(g.Vertices).CopyTo(verts);
            CollectionsMarshal.AsSpan(g.Indices).CopyTo(indices);
            var areaSrc = CollectionsMarshal.AsSpan(g.Areas);
            for (int i = 0; i < areaSrc.Length; i++) areas[i] = areaSrc[i];

            // Bucket the triangles and the volumes by tile.
            var buckets = new TileBuckets(g, s, tilesPerSide, tileWorld, verts, indices, g.Indices.Count);
            (meshes, details) = BuildTiles(g, s, verts, indices, areas, buckets, tilesPerSide, tileWorld, times, reuse, workers);
        }
        finally
        {
            NavTilePool.Floats.Return(verts);
            NavTilePool.Ints.Return(indices);
            NavTilePool.Ints.Return(areas);
        }

        var watch = Stopwatch.StartNew();
        var mesh = NavTileStitcher.Stitch(g, s, meshes, tilesPerSide, tileWorld, details);
        NavPolygonHeights.AddDetail(mesh, meshes, details, g.Ground);
        NavDoorAssignment.Assign(mesh, g, s);
        if (g.GateSides.Count > 0) mesh.GateSides = [.. g.GateSides];
        if (g.CodePoints.Count > 0) mesh.CodePoints = [.. g.CodePoints];
        times.Stitch = watch.Elapsed.TotalMilliseconds;

        watch.Restart();
        mesh = Prune(mesh, g, s);
        NavPolygonHeights.Settle(mesh, g.Ground);

        // Only packed heights remain on the zone. Incremental builds keep their float samples with the tiles.
        if (reuse is null)
        {
            foreach (var tile in details)
                if (tile is { Length: > 0 }) tile[0]!.ReturnTileBuffers();
        }

        mesh.Terrain ??= g.Ground;
        times.Prune = watch.Elapsed.TotalMilliseconds;

        times.Total = total.Elapsed.TotalMilliseconds;
        times.Polygons = mesh.PolygonCount;
        times.KeptPolygons = mesh.KeptCount;
        times.Vertices = mesh.Vertices.Length;
        return mesh;
    }

    /// <summary>
    /// Stitches the tiles' meshes into the zone's mesh (<see cref="NavTileStitcher.Stitch"/>).
    /// </summary>
    internal static ZoneNavMesh Stitch(
        ZoneGeometry g, NavBuildSettings s, RcPolyMesh?[] meshes, int tilesPerSide, float tileWorld, HeightGrid?[]?[]? details = null) =>
        NavTileStitcher.Stitch(g, s, meshes, tilesPerSide, tileWorld, details);

    /// <summary>
    /// Tiles along a zone side; the zone's side has to be a whole number of tiles.
    /// </summary>
    static int TilesPerSide(ZoneGeometry g, NavBuildSettings s)
    {
        float zoneSize = g.ZoneMax.X - g.ZoneMin.X;
        int cellsPerSide = (int)MathF.Round(zoneSize / s.CellSize);
        if (cellsPerSide % s.TileCells != 0)
            throw new ArgumentException($"{cellsPerSide} cells per zone side is not a multiple of {s.TileCells}");

        return cellsPerSide / s.TileCells;
    }

    /// <summary>
    /// Builds every tile with triangles, in parallel on the build threads (<see cref="NavBuildScheduler"/>), and records the tiles' times.
    /// </summary>
    static (RcPolyMesh?[] Meshes, HeightGrid?[]?[] Details) BuildTiles(ZoneGeometry g, NavBuildSettings s, float[] verts, int[] indices,
        int[] areas, TileBuckets buckets, int tilesPerSide, float tileWorld, NavBuildTimes times, NavTileReuse? reuse, int workers)
    {
        var ticks = new NavTileBuilder.TileTicks();
        var meshes = new RcPolyMesh?[tilesPerSide * tilesPerSide];
        var details = new HeightGrid?[]?[meshes.Length];
        var watch = Stopwatch.StartNew();
        var keys = reuse is null ? null : new ulong[meshes.Length];
        ulong common = reuse is null ? 0 : NavTileKey.Common(g.Ground, s);
        Parallel.For(0, meshes.Length, NavBuildScheduler.Options(workers), tile =>
        {
            if (buckets.Triangles[tile].Count == 0) return;

            if (keys is not null)
            {
                keys[tile] = NavTileKey.Of(g, verts, indices, areas, buckets.Triangles[tile], buckets.Carvers[tile], buckets.Painters[tile],
                    buckets.Solids[tile], buckets.MeshSolids[tile], common);
                if (reuse!.TryTake(tile, keys[tile], out meshes[tile], out details[tile])) return;
            }

            int tx = tile % tilesPerSide, tz = tile / tilesPerSide;
            meshes[tile] = NavTileBuilder.BuildTile(g, s, verts, indices, areas, buckets.Triangles[tile], buckets.Carvers[tile],
                buckets.Painters[tile], buckets.Solids[tile], buckets.MeshSolids[tile], ticks, g.ZoneMin.X + tx * tileWorld,
                g.ZoneMin.Y + tz * tileWorld, tileWorld, reuse is not null, reuse?.Spare(tile), out details[tile]);
        });

        reuse?.Keep(keys!, meshes, details);
        times.Tiles = watch.Elapsed.TotalMilliseconds;
        times.TileCount = meshes.Count(m => m is not null);
        double ms = 1000.0 / Stopwatch.Frequency;
        times.CpuRaster = ticks.Raster * ms;
        times.CpuCompact = ticks.Compact * ms;
        times.CpuRegions = ticks.Regions * ms;
        times.CpuContours = ticks.Contours * ms;
        times.CpuMesh = ticks.Mesh * ms;
        times.CpuDetail = ticks.Detail * ms;
        return (meshes, details);
    }

    /// <summary>
    /// Keeps the regions near a seed (<see cref="SeedPruner"/>), and drops a ruin's floor outside its destroyed boundary.
    /// </summary>
    static ZoneNavMesh Prune(ZoneNavMesh mesh, ZoneGeometry g, NavBuildSettings s)
    {
        SeedPruner.Prune(mesh, g, s);

        // A ruin's floor outside its destroyed boundary lies under walls without collision: dropped, so no border closure or hull join keeps it
        // again. Judged by area, as a thin strip along a zone border can have its centre in a wall and still join the two zones' floors (#3634).
        if (g.DestroyedOutline is { } outline)
        {
            for (int p = 0; p < mesh.PolygonCount; p++)
            {
                if (!mesh.Kept[p]) continue;
                var corners = mesh.Polygons[p].Select(v => new Vector2(mesh.Vertices[v].X, mesh.Vertices[v].Z)).ToArray();
                mesh.Kept[p] = NavGeometry.InsideShare(outline, corners) >= 0.5f;
            }

            mesh = mesh.WithoutPruned();
        }

        return mesh;
    }

    /// <summary>
    /// The box of a volume's outline.
    /// </summary>
    static (Vector2 Min, Vector2 Max) Bounds(NavVolume v)
    {
        var lo = new Vector2(float.MaxValue);
        var hi = new Vector2(float.MinValue);
        foreach (var p in v.Polygon)
        {
            lo = Vector2.Min(lo, p);
            hi = Vector2.Max(hi, p);
        }

        return (lo, hi);
    }
}
