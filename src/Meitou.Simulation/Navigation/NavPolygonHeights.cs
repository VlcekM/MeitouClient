using System.Numerics;
using DotRecast.Recast;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The heights of each polygon's own surface (docs/game/pathfinding.md, "Heights"): sampled per tile from its compact heightfield, and kept on the
/// stitched zone mesh for the polygons whose surface leaves their plane.
/// </summary>
internal static class NavPolygonHeights
{
    /// <summary>
    /// Cells between two height samples of a polygon (engine choice: 4 units, under a stair tread).
    /// </summary>
    const int HeightSampleCells = 2;

    /// <summary>
    /// How far (units) a polygon's samples have to leave its plane for them to be kept (engine choice: most polygons are flat ground).
    /// </summary>
    const float HeightKeep = 2;

    /// <summary>
    /// How far (units) from a polygon's plane a span may be and still be its surface when the polygon has no region (engine choice: under half a
    /// storey).
    /// </summary>
    const float HeightReach = 25;

    /// <summary>
    /// How near (units) the heightmap (<see cref="HeightGrid.OnTerrain"/>), else the terrain triangles the mesh is built from
    /// (<see cref="HeightGrid.OnTerrainTriangles"/>), every sample of a polygon has to be for the polygon to read its height there and keep no samples
    /// (engine choice: the spans come from the 36-unit triangles, which the heightmap's 18-unit samples leave by a few units on curved ground; a
    /// span stands up to a cell's slope and half a height cell off them).
    /// </summary>
    const float TerrainMatch = 3;

    /// <summary>
    /// The building thread's flood (<see cref="FillFromNeighbours"/>): each drains it, so its room serves every tile the thread builds.
    /// </summary>
    [ThreadStatic]
    static Queue<int>? s_flood;

    /// <summary>
    /// The heights of each polygon's own surface (docs/game/pathfinding.md, "Heights"): every <see cref="HeightSampleCells"/> cells over its box, the
    /// walkable span of the region it was made from, else the walkable span nearest its plane within <see cref="HeightReach"/>, NaN where there is
    /// none; at the stitched vertices' level (half a cell under the span's top). DotRecast leaves the region 0 on polygons merged across regions:
    /// their regions are those of the spans at their corners (<see cref="CornerRegions"/>), each sample taking the one of theirs nearest the plane,
    /// which over a large polygon on a slope lies far off it. A polygon is planar only between its corners, so over stairs, ramps and humps it lay up
    /// to ~40 off the surface. Recast's own detail mesh gives the same heights at a hundred times the cost.
    /// </summary>
    internal static HeightGrid?[] Sample(RcPolyMesh m, RcCompactHeightfield chf, int border, bool retain, HeightGrid? spare)
    {
        if (m.npolys == 0) return [];

        var grids = new HeightGrid?[m.npolys];
        int length = 0;
        for (int p = 0; p < m.npolys; p++)
        {
            var box = Bounds(m, p, []);
            length = checked(length + box.Columns * box.Rows);
        }

        var (values, own) = Buffers(length, retain, spare);
        own.AsSpan(0, length).Clear();

        var regions = new HashSet<int>();
        var queue = s_flood ??= new Queue<int>();
        queue.Clear();
        Span<Vector3> corners = m.nvp <= 32 ? stackalloc Vector3[m.nvp] : new Vector3[m.nvp];
        int offset = 0;
        for (int p = 0; p < m.npolys; p++)
        {
            regions.Clear();
            if (m.regs[p] == 0) CornerRegions(m, chf, border, p, regions);
            else regions.Add(m.regs[p]);

            var (x, z, columns, rows, count) = Bounds(m, p, corners);
            int size = columns * rows;
            var samples = values.AsSpan(offset, size);
            SampleCells(chf, border, x, z, columns, regions, corners[..count], samples, own.AsSpan(offset, size));
            FillFromNeighbours(chf, border, x, z, columns, samples, queue);

            float x0 = chf.bmin.X + (x + border + 0.5f) * chf.cs;
            float z0 = chf.bmin.Z + (z + border + 0.5f) * chf.cs;
            grids[p] = new HeightGrid(x0, z0, HeightSampleCells * chf.cs, columns, rows, values, own, offset);
            offset += size;
        }

        return grids;
    }

    /// <summary>
    /// One-shot builds borrow temporary buffers. Rebuilds retain theirs beyond packing. Every height is written by <see cref="SampleCells"/>.
    /// </summary>
    static (float[] Values, bool[] Own) Buffers(int length, bool retain, HeightGrid? spare)
    {
        if (!retain) return (NavTilePool.Floats.Rent(length), NavTilePool.Bools.Rent(length));

        return spare?.ReuseBuffers(length) ?? (GC.AllocateUninitializedArray<float>(length), GC.AllocateUninitializedArray<bool>(length));
    }

    /// <summary>
    /// Cell centres from the box's first cell through one beyond its last, so the far edge lies between samples.
    /// The sizing pass needs only the box. The sampling pass also takes the corners for the plane.
    /// </summary>
    static (int X, int Z, int Columns, int Rows, int Count) Bounds(RcPolyMesh m, int p, Span<Vector3> corners)
    {
        int x0 = int.MaxValue, x1 = int.MinValue, z0 = int.MaxValue, z1 = int.MinValue;
        int count = 0;
        int start = p * m.nvp * 2;
        for (; count < m.nvp && m.polys[start + count] != RcRecast.RC_MESH_NULL_IDX; count++)
        {
            int v = m.polys[start + count] * 3;
            x0 = Math.Min(x0, m.verts[v]);
            x1 = Math.Max(x1, m.verts[v]);
            z0 = Math.Min(z0, m.verts[v + 2]);
            z1 = Math.Max(z1, m.verts[v + 2]);
            if (!corners.IsEmpty) corners[count] = new Vector3(m.verts[v], m.verts[v + 1] - 0.5f, m.verts[v + 2]);
        }

        return (x0, z0, (x1 - 1 - x0) / HeightSampleCells + 2, (z1 - 1 - z0) / HeightSampleCells + 2, count);
    }

    /// <summary>
    /// The plane's height in cells at the point, extending the nearest fan triangle when outside the polygon.
    /// </summary>
    static float Plane(ReadOnlySpan<Vector3> corner, float cx, float cz)
    {
        float best = float.MinValue, y = corner[0].Y;
        for (int k = 1; k + 1 < corner.Length; k++)
        {
            if (!NavGeometry.Barycentric(cx, cz, corner[0], corner[k], corner[k + 1], out float u, out float v, out float w)) continue;

            float inside = MathF.Min(u, MathF.Min(v, w));
            if (inside <= best) continue;

            best = inside;
            y = u * corner[0].Y + v * corner[k].Y + w * corner[k + 1].Y;
        }

        return y;
    }

    /// <summary>
    /// Gives the polygons whose surface leaves their plane by more than <see cref="HeightKeep"/> their height samples
    /// (<see cref="ZoneNavMesh.Heights"/>), as floats until <see cref="Settle"/>. The zone's polygons are the tiles' in tile order
    /// (<see cref="NavTileStitcher"/>).
    /// </summary>
    internal static void AddDetail(ZoneNavMesh mesh, RcPolyMesh?[] meshes, HeightGrid?[]?[] details, HeightWindow? ground)
    {
        var heights = new HeightGrid?[mesh.PolygonCount];
        bool any = false;
        int polygon = 0;
        for (int tile = 0; tile < meshes.Length; tile++)
        {
            if (meshes[tile] is not { } m) continue;

            for (int p = 0; p < m.npolys; p++, polygon++)
            {
                if (details[tile]?[p] is not { } grid) continue;

                if (KeptHeights(mesh, polygon, grid, ground) is not { } kept) continue;

                heights[polygon] = kept;
                any = true;
            }
        }

        if (any) mesh.Heights = heights;
    }

    /// <summary>
    /// Settles the heights a built zone keeps once its pruning has read them: a grid whose samples inside its polygon all lie within
    /// <see cref="TerrainMatch"/> of the terrain triangles over <paramref name="ground"/> becomes <see cref="HeightGrid.OnTerrainTriangles"/>, and
    /// the grids left are packed into one buffer (<see cref="HeightGrid.Pack"/>). The pruning runs before the mesh has its terrain, so it reads
    /// these polygons' samples, not their plane.
    /// </summary>
    internal static void Settle(ZoneNavMesh mesh, HeightWindow? ground)
    {
        if (mesh.Heights is not { } heights) return;

        for (int p = 0; p < heights.Length; p++)
        {
            if (ground is not null && heights[p] is { IsMarker: false } grid && OnTriangles(mesh, p, grid, ground))
                heights[p] = HeightGrid.OnTerrainTriangles;
        }

        HeightGrid.Pack(heights);
    }

    /// <summary>
    /// The heights a polygon keeps: none when its samples stay within <see cref="HeightKeep"/> of its plane, <see cref="HeightGrid.OnTerrain"/>
    /// when every sample inside it is within <see cref="TerrainMatch"/> of the heightmap, else its samples.
    /// </summary>
    static HeightGrid? KeptHeights(ZoneNavMesh mesh, int polygon, HeightGrid grid, HeightWindow? ground)
    {
        float off = 0;
        bool onTerrain = ground is not null;
        foreach (var (x, y, z) in InsideSamples(mesh, polygon, grid))
        {
            off = MathF.Max(off, MathF.Abs(y - mesh.HeightAt(polygon, x, z)));
            if (onTerrain && !NearHeightmap(ground!, x, y, z)) onTerrain = false;
        }

        if (off <= HeightKeep) return null;

        return onTerrain ? HeightGrid.OnTerrain : grid;
    }

    /// <summary>
    /// Whether every sample of <paramref name="grid"/> inside its polygon lies within <see cref="TerrainMatch"/> of the terrain triangles.
    /// </summary>
    static bool OnTriangles(ZoneNavMesh mesh, int polygon, HeightGrid grid, HeightWindow ground)
    {
        foreach (var (x, y, z) in InsideSamples(mesh, polygon, grid))
        {
            if (!NearTriangles(ground, x, y, z)) return false;
        }

        return true;
    }

    /// <summary>
    /// The samples of a polygon's float grid (world X, height, Z) that have a height and lie inside the polygon seen from above: the ones the keep
    /// tests weigh.
    /// </summary>
    static IEnumerable<(float X, float Y, float Z)> InsideSamples(ZoneNavMesh mesh, int polygon, HeightGrid grid)
    {
        for (int j = 0; j < grid.Rows; j++)
        {
            for (int i = 0; i < grid.Columns; i++)
            {
                float y = grid.Sample(j * grid.Columns + i);
                float x = grid.X0 + i * grid.Step, z = grid.Z0 + j * grid.Step;
                if (!float.IsNaN(y) && mesh.Contains(polygon, x, z)) yield return (x, y, z);
            }
        }
    }

    /// <summary>
    /// Whether height <paramref name="y"/> at (<paramref name="x"/>, <paramref name="z"/>) is within <see cref="TerrainMatch"/> of the heightmap
    /// (the water's height over the sea), as <see cref="ZoneNavMesh.HeightAt"/> reads <see cref="HeightGrid.OnTerrain"/>.
    /// </summary>
    static bool NearHeightmap(HeightWindow ground, float x, float y, float z) =>
        ground.TryHeightAt(x, z, out float t) && MathF.Abs(MathF.Max(t, WorldWater.Height) - y) <= TerrainMatch;

    /// <summary>
    /// Whether height <paramref name="y"/> at (<paramref name="x"/>, <paramref name="z"/>) is within <see cref="TerrainMatch"/> of the terrain
    /// triangles, as <see cref="ZoneNavMesh.HeightAt"/> reads <see cref="HeightGrid.OnTerrainTriangles"/>.
    /// </summary>
    static bool NearTriangles(HeightWindow ground, float x, float y, float z) =>
        NavTerrainTriangles.TryHeightAt(ground, x, z, out float t) && MathF.Abs(t - y) <= TerrainMatch;

    /// <summary>
    /// Each sample of a polygon's box (<see cref="Sample"/>): the walkable span of its regions nearest its plane (in cells),
    /// else the one nearest the plane within <see cref="HeightReach"/>; NaN where there is none.
    /// </summary>
    static void SampleCells(RcCompactHeightfield chf, int border, int x0, int z0, int columns, HashSet<int> regions,
        ReadOnlySpan<Vector3> corners, Span<float> values, Span<bool> own)
    {
        for (int j = 0, rows = values.Length / columns; j < rows; j++)
        {
            for (int i = 0; i < columns; i++)
            {
                int cx = x0 + i * HeightSampleCells + border, cz = z0 + j * HeightSampleCells + border;
                float y = float.NaN;
                if (cx < chf.width && cz < chf.height)
                {
                    var cell = chf.cells[cx + cz * chf.width];
                    float plane = Plane(corners, cx - border + 0.5f, cz - border + 0.5f), nearest = HeightReach / chf.ch, nearestOwn = float.MaxValue;
                    for (int s = cell.index, end = cell.index + cell.count; s < end; s++)
                    {
                        if (chf.areas[s] == NavArea.Null) continue;

                        float top = chf.spans[s].y - 0.5f;
                        float off = MathF.Abs(top - plane);
                        if (regions.Contains(chf.spans[s].reg))
                        {
                            if (off >= nearestOwn) continue;

                            (nearestOwn, y) = (off, top);
                            own[j * columns + i] = true;
                        }
                        else if (!own[j * columns + i] && off < nearest)
                        {
                            (nearest, y) = (off, top);
                        }
                    }

                    if (!float.IsNaN(y)) y = chf.bmin.Y + y * chf.ch;
                }

                values[j * columns + i] = y;
            }
        }
    }

    /// <summary>
    /// Gives the samples <see cref="SampleCells"/> left without a span the walkable span within a climb a cell of a sampled neighbour's height,
    /// spreading from sample to sample until none is added (engine choice). A polygon is one connected surface, so where the ground leaves its plane
    /// by more than <see cref="HeightReach"/> in a region none of its corners touches, its height carries on from its neighbours (Observed zone 20.32
    /// at -50695,805, docs/game/pathfinding.md "Polygon heights"). Without it the plane, ~40 over the ground, was taken there and walkers could not
    /// step onto it.
    /// </summary>
    static void FillFromNeighbours(RcCompactHeightfield chf, int border, int x0, int z0, int columns, Span<float> values, Queue<int> queue)
    {
        if (!values.Contains(float.NaN)) return;

        int rows = values.Length / columns;
        float reach = chf.walkableClimb * HeightSampleCells * chf.ch;
        for (int k = 0; k < values.Length; k++)
        {
            if (!float.IsNaN(values[k])) queue.Enqueue(k);
        }

        while (queue.TryDequeue(out int k))
        {
            int i = k % columns, j = k / columns;
            Spread(values, i - 1, j, values[k]);
            Spread(values, i + 1, j, values[k]);
            Spread(values, i, j - 1, values[k]);
            Spread(values, i, j + 1, values[k]);
        }

        void Spread(Span<float> values, int i, int j, float from)
        {
            if (i < 0 || j < 0 || i >= columns || j >= rows || !float.IsNaN(values[j * columns + i])) return;

            int cx = x0 + i * HeightSampleCells + border, cz = z0 + j * HeightSampleCells + border;
            if (cx >= chf.width || cz >= chf.height) return;

            var cell = chf.cells[cx + cz * chf.width];
            float y = float.NaN, nearest = reach;
            for (int s = cell.index, end = cell.index + cell.count; s < end; s++)
            {
                if (chf.areas[s] == NavArea.Null) continue;

                float top = chf.bmin.Y + (chf.spans[s].y - 0.5f) * chf.ch;
                if (MathF.Abs(top - from) > nearest) continue;

                (nearest, y) = (MathF.Abs(top - from), top);
            }

            if (float.IsNaN(y)) return;

            values[j * columns + i] = y;
            queue.Enqueue(j * columns + i);
        }
    }

    /// <summary>
    /// The regions (not the tile border's) of the walkable spans within the climb of a polygon's corners, in the four cells round each.
    /// </summary>
    static void CornerRegions(RcPolyMesh m, RcCompactHeightfield chf, int border, int p, HashSet<int> regions)
    {
        int nvp = m.nvp;
        for (int k = 0; k < nvp && m.polys[p * nvp * 2 + k] != RcRecast.RC_MESH_NULL_IDX; k++)
        {
            int v = m.polys[p * nvp * 2 + k] * 3;
            int vx = m.verts[v] + border, vy = m.verts[v + 1], vz = m.verts[v + 2] + border;
            for (int cz = vz - 1; cz <= vz; cz++)
            {
                for (int cx = vx - 1; cx <= vx; cx++)
                {
                    if (cx < 0 || cz < 0 || cx >= chf.width || cz >= chf.height) continue;

                    var cell = chf.cells[cx + cz * chf.width];
                    for (int s = cell.index, end = cell.index + cell.count; s < end; s++)
                    {
                        int r = chf.spans[s].reg;
                        bool own = r != 0 && (r & RcRecast.RC_BORDER_REG) == 0 && chf.areas[s] != NavArea.Null;
                        if (own && Math.Abs(chf.spans[s].y - vy) <= chf.walkableClimb) regions.Add(r);
                    }
                }
            }
        }
    }
}
