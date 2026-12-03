using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The terrain ragdolls fall onto at full resolution, from blocks of the heightmap read as they are needed; the simulation's coarse ground height
/// where the heightmap cannot be opened or a block holds no sample.
/// </summary>
internal sealed class RagdollGround : IDisposable
{
    /// <summary>
    /// Heightmap samples along a block of the ground cache, and blocks kept at most (65 × 65 samples each, about 8 KB; a block is 1152 units across).
    /// </summary>
    const int BlockSamples = 64, MaxBlocks = 256;

    /// <summary>
    /// The simulation's ground height, used only where the full heightmap cannot be opened.
    /// </summary>
    readonly Func<float, float, float> _terrain;

    /// <summary>
    /// The full heightmap; null when it cannot be opened.
    /// </summary>
    readonly TerrainHeightmap? _map;

    /// <summary>
    /// The heightmap blocks read so far, by block column and row.
    /// </summary>
    readonly Dictionary<(int, int), HeightWindow> _blocks = [];

    /// <summary>
    /// The terrain patches the blocks were read under (docs/game/terrain-patches.md); null before the first look.
    /// </summary>
    TerrainPatches? _patches;

    /// <summary>
    /// The counter behind <see cref="Generation"/>.
    /// </summary>
    int _generation;

    /// <summary>
    /// Opens the heightmap of <paramref name="install"/>; <paramref name="terrainHeight"/> stands in where it cannot be opened.
    /// </summary>
    public RagdollGround(GameInstall install, Func<float, float, float> terrainHeight)
    {
        _terrain = terrainHeight;
        try
        {
            _map = TerrainHeightmap.Open(install);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // No heightmap: the coarse grid stands in.
        }
    }

    /// <summary>
    /// The terrain at full resolution, from blocks of the heightmap read as they are needed (the simulation's own height is the coarse grid, a sample
    /// in every 144 units, outside the area the game loaded at the start: a body would meet a ground metres off the one the character stands on and
    /// drawn terrain). Called from the simulation thread only.
    /// </summary>
    public float HeightAt(float x, float z)
    {
        if (_map is null) return _terrain(x, z);

        FollowPatches();
        var (column, row) = WorldLayout.ToSample(x, z);
        int bx = (int)Math.Floor(column / BlockSamples);
        int bz = (int)Math.Floor(row / BlockSamples);
        if (!_blocks.TryGetValue((bx, bz), out var block))
        {
            if (_blocks.Count >= MaxBlocks) _blocks.Clear();

            block = _map.ReadWindow(bx * BlockSamples, bz * BlockSamples, BlockSamples + 1, BlockSamples + 1);
            _blocks[(bx, bz)] = block;
        }

        return block.TryHeightAt(x, z, out float height) ? height : _terrain(x, z);
    }

    /// <summary>
    /// Changes whenever the terrain patches in force changed (docs/game/terrain-patches.md): ground built from an older one is built again. Called from
    /// the simulation thread only.
    /// </summary>
    public int Generation
    {
        get
        {
            FollowPatches();
            return _generation;
        }
    }

    /// <summary>
    /// Drops the blocks read under other terrain patches than those now in force, and counts the change.
    /// </summary>
    void FollowPatches()
    {
        var current = _map?.Edits?.Current;
        if (current is null || ReferenceEquals(current, _patches)) return;

        if (_patches is not null)
        {
            _blocks.Clear();
            _generation++;
        }

        _patches = current;
    }

    /// <summary>
    /// Closes the heightmap.
    /// </summary>
    public void Dispose() => _map?.Dispose();
}
