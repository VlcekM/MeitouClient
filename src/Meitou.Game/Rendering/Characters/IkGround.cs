using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Rendering.Characters;

/// <summary>
/// Per-frame thread-safe ground sampler for procedural character IK (<see cref="CharacterIk"/>): captures an immutable terrain height snapshot and
/// indexes nearby building floors, stairs and map-feature surfaces into a reusable 2D spatial grid once per frame on the render thread so parallel
/// pose workers query surfaces lock-free in O(1) time.
/// </summary>
internal sealed class IkGround
{
    /// <summary>
    /// Cells per side of the reusable 2D surface grid (32x32 = 1024 cells covering the capture diameter).
    /// </summary>
    const int GridSide = 32;

    /// <summary>
    /// Total cells in the 2D spatial grid.
    /// </summary>
    const int GridCells = GridSide * GridSide;

    /// <summary>
    /// Surface count above which queries use the 2D spatial grid instead of a direct linear scan.
    /// </summary>
    const int GridThreshold = 4;

    /// <summary>
    /// Ready building and feature floor surfaces (with optional visual floor refinements for buildings) overlapping the IK radius around the camera,
    /// refreshed on the render thread each frame.
    /// </summary>
    readonly List<(Vector2 Position, float ReachSq, FloorSurfaces Surfaces, FloorSurfaces? Visual)> _surfaces = [];

    /// <summary>
    /// CSR cell start offsets (<see cref="GridCells"/> + 1 entries) into <see cref="_gridIndices"/>.
    /// </summary>
    readonly int[] _cellStart = new int[GridCells + 1];

    /// <summary>
    /// Scratch per-cell counts / write cursors used during <see cref="BuildGrid"/>.
    /// </summary>
    readonly int[] _cellScratch = new int[GridCells];

    /// <summary>
    /// Flat list of indices into <see cref="_surfaces"/> grouped by grid cell (grown as needed, zero per-frame allocation).
    /// </summary>
    int[] _gridIndices = new int[256];

    /// <summary>
    /// World-space minimum corner and reciprocal cell size of the current spatial grid.
    /// </summary>
    float _gridMinX, _gridMinZ, _gridInvCell;

    /// <summary>
    /// Whether the 2D spatial grid was populated for the current frame.
    /// </summary>
    bool _useGrid;

    /// <summary>
    /// Immutable terrain height snapshot captured at the start of the frame.
    /// </summary>
    HeightSnapshot _terrain;

    /// <summary>
    /// Whether <see cref="Capture"/> has populated a terrain snapshot for this frame.
    /// </summary>
    public bool Ready { get; private set; }

    /// <summary>
    /// Captures the current terrain snapshot and nearby building/feature surfaces on the render thread before parallel character posing begins.
    /// </summary>
    public void Capture(TerrainRenderer? terrain, WorldObjects? objects, Vector3 centre, float radius)
    {
        if (terrain is null)
        {
            _surfaces.Clear();
            _useGrid = false;
            Ready = false;
            return;
        }

        Capture(terrain.Snapshot());
        if (objects is null || radius <= 0) return;

        objects.Floors.CollectNear(centre, radius, _surfaces);
        objects.FeatureFloors.CollectNear(centre, radius, _surfaces);

        if (_surfaces.Count > GridThreshold) BuildGrid(centre, radius);
    }

    /// <summary>
    /// Ends this frame's capture: a later update that captured nothing (a preview or the editor's stage posed by the same renderer) samples no
    /// ground instead of the last world frame's.
    /// </summary>
    public void Expire() => Ready = false;

    /// <summary>
    /// Takes <paramref name="terrain"/> as the whole ground, without buildings or features.
    /// </summary>
    public void Capture(in HeightSnapshot terrain)
    {
        _surfaces.Clear();
        _useGrid = false;
        _terrain = terrain;
        Ready = true;
    }

    /// <summary>
    /// Samples the walkable ground surface (terrain, building floor, stairs or map feature) at (<paramref name="x"/>, <paramref name="z"/>) within
    /// [<paramref name="refY"/> - <paramref name="maxDown"/>, <paramref name="refY"/> + <paramref name="maxUp"/>]. When
    /// <paramref name="needNormal"/> is false, skips normal math and returns <see cref="Vector3.UnitY"/>. Safe to call from parallel pose threads.
    /// </summary>
    public bool Sample(
        float x, float z, float refY, float maxUp, float maxDown, bool needNormal, out float height, out Vector3 normal)
    {
        if (!Ready)
        {
            height = refY;
            normal = Vector3.UnitY;
            return false;
        }

        float top = refY + maxUp;
        float bottom = refY - maxDown;

        float terrainY;
        Vector3 terrainNormal;
        if (needNormal)
        {
            _terrain.HeightAndNormalAt(x, z, out terrainY, out terrainNormal);
        }
        else
        {
            terrainY = _terrain.HeightAt(x, z);
            terrainNormal = Vector3.UnitY;
        }

        bool terrainInWindow = terrainY >= bottom && terrainY <= top;
        if (_surfaces.Count > 0 && TrySampleFloors(x, z, top, bottom, needNormal, out float floorY, out var floorNormal)
            && (!terrainInWindow || floorY >= terrainY - 0.15f))
        {
            height = floorY;
            normal = floorNormal;
            return true;
        }

        if (terrainInWindow)
        {
            height = terrainY;
            normal = terrainNormal;
            return true;
        }

        height = refY;
        normal = Vector3.UnitY;
        return false;
    }

    /// <summary>
    /// Samples the walkable ground surface with its upward unit normal.
    /// </summary>
    public bool Sample(float x, float z, float refY, float maxUp, float maxDown, out float height, out Vector3 normal) =>
        Sample(x, z, refY, maxUp, maxDown, needNormal: true, out height, out normal);

    /// <summary>
    /// Indexes <see cref="_surfaces"/> into the reusable 2D CSR spatial grid covering [<paramref name="centre"/> ± <paramref name="radius"/>].
    /// </summary>
    void BuildGrid(Vector3 centre, float radius)
    {
        _gridMinX = centre.X - radius;
        _gridMinZ = centre.Z - radius;
        _gridInvCell = GridSide / (2f * radius);
        Array.Clear(_cellScratch);

        int count = _surfaces.Count;
        for (int i = 0; i < count; i++)
        {
            var (pos, reachSq, _, _) = _surfaces[i];
            float reach = MathF.Sqrt(reachSq);
            if (!CellRange(pos.X, pos.Y, reach, out int x0, out int x1, out int z0, out int z1)) continue;

            for (int z = z0; z <= z1; z++)
            {
                int row = z * GridSide;
                for (int x = x0; x <= x1; x++) _cellScratch[row + x]++;
            }
        }

        int total = 0;
        for (int c = 0; c < GridCells; c++)
        {
            _cellStart[c] = total;
            total += _cellScratch[c];
            _cellScratch[c] = _cellStart[c];
        }
        _cellStart[GridCells] = total;

        if (_gridIndices.Length < total) _gridIndices = new int[Math.Max(total, _gridIndices.Length * 2)];

        for (int i = 0; i < count; i++)
        {
            var (pos, reachSq, _, _) = _surfaces[i];
            float reach = MathF.Sqrt(reachSq);
            if (!CellRange(pos.X, pos.Y, reach, out int x0, out int x1, out int z0, out int z1)) continue;

            for (int z = z0; z <= z1; z++)
            {
                int row = z * GridSide;
                for (int x = x0; x <= x1; x++) _gridIndices[_cellScratch[row + x]++] = i;
            }
        }

        _useGrid = true;
    }

    /// <summary>
    /// Computes the clamped grid cell range overlapping a circle centred at (<paramref name="x"/>, <paramref name="z"/>) with
    /// <paramref name="reach"/>, or false if the circle lies completely outside the grid.
    /// </summary>
    bool CellRange(float x, float z, float reach, out int x0, out int x1, out int z0, out int z1)
    {
        x0 = (int)MathF.Floor((x - reach - _gridMinX) * _gridInvCell);
        x1 = (int)MathF.Floor((x + reach - _gridMinX) * _gridInvCell);
        z0 = (int)MathF.Floor((z - reach - _gridMinZ) * _gridInvCell);
        z1 = (int)MathF.Floor((z + reach - _gridMinZ) * _gridInvCell);
        if (x1 < 0 || x0 >= GridSide || z1 < 0 || z0 >= GridSide) return false;

        x0 = Math.Max(x0, 0);
        x1 = Math.Min(x1, GridSide - 1);
        z0 = Math.Max(z0, 0);
        z1 = Math.Min(z1, GridSide - 1);
        return true;
    }

    /// <summary>
    /// Finds the highest walkable building or feature surface at (<paramref name="x"/>, <paramref name="z"/>) in [<paramref name="bottom"/>,
    /// <paramref name="top"/>].
    /// </summary>
    bool TrySampleFloors(float x, float z, float top, float bottom, bool needNormal, out float height, out Vector3 normal)
    {
        float bestY = float.NegativeInfinity;
        var bestNormal = Vector3.UnitY;
        var q = new Vector2(x, z);

        if (_useGrid)
        {
            int cx = (int)MathF.Floor((x - _gridMinX) * _gridInvCell);
            int cz = (int)MathF.Floor((z - _gridMinZ) * _gridInvCell);
            if ((uint)cx >= GridSide || (uint)cz >= GridSide)
            {
                height = 0;
                normal = Vector3.UnitY;
                return false;
            }

            int cell = cz * GridSide + cx;
            int end = _cellStart[cell + 1];
            for (int idx = _cellStart[cell]; idx < end; idx++)
                TestSurface(_surfaces[_gridIndices[idx]], q, x, z, top, bottom, needNormal, ref bestY, ref bestNormal);
        }
        else
        {
            for (int i = 0; i < _surfaces.Count; i++)
                TestSurface(_surfaces[i], q, x, z, top, bottom, needNormal, ref bestY, ref bestNormal);
        }

        if (float.IsNegativeInfinity(bestY))
        {
            height = 0;
            normal = Vector3.UnitY;
            return false;
        }

        height = bestY;
        normal = bestNormal;
        return true;
    }

    /// <summary>
    /// Tests one candidate floor surface against (<paramref name="x"/>, <paramref name="z"/>) and updates the running highest hit. When a building's
    /// visual floor surface lies within 1.5 units below or 0.5 units above its collision floor, refines the hit to the drawn floor so characters do
    /// not float above visual planks.
    /// </summary>
    static void TestSurface(
        in (Vector2 Position, float ReachSq, FloorSurfaces Surfaces, FloorSurfaces? Visual) entry, Vector2 q, float x, float z, float top,
        float bottom, bool needNormal, ref float bestY, ref Vector3 bestNormal)
    {
        if (Vector2.DistanceSquared(entry.Position, q) > entry.ReachSq) return;

        // The same walkable surfaces with or without the normal: a character's detail changes with its size on screen, its footing must not.
        if (entry.Surfaces.SurfaceBelow(x, z, top) is not { } hit || hit.Height < bottom) return;

        float y = hit.Height;
        var n = hit.Normal;
        if (entry.Visual is { } visual && visual.SurfaceBelow(x, z, y + 0.5f) is { } vis && vis.Height >= y - 1.5f)
        {
            y = vis.Height;
            n = vis.Normal;
        }

        if (y < bottom || y <= bestY) return;

        bestY = y;
        if (needNormal) bestNormal = n;
    }
}
