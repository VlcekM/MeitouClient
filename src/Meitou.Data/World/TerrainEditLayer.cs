namespace Meitou.Data.World;

/// <summary>
/// The terrain patches the heightmap's readers apply (docs/game/terrain-patches.md): the world in play publishes its patches here, and every
/// <see cref="TerrainHeightmap"/> following the layer and <see cref="GroundHeights"/> reads them on each read, so a patch set in play reaches every
/// reader opened before it. A reader that keeps a copy of the ground compares <see cref="Current"/> by reference to see a change
/// (<see cref="TerrainPatches.ChangedSince"/>).
/// </summary>
public sealed class TerrainEditLayer
{
    /// <summary>
    /// The layer of the game in play, which <see cref="TerrainHeightmap.Open(string)"/> follows.
    /// </summary>
    public static TerrainEditLayer Shared { get; } = new();

    /// <summary>
    /// The patches in force.
    /// </summary>
    volatile TerrainPatches _current = TerrainPatches.Empty;

    /// <summary>
    /// The patches in force; a reader takes it once per read.
    /// </summary>
    public TerrainPatches Current => _current;

    /// <summary>
    /// Puts <paramref name="patches"/> in force, unless the same patches already are (<see cref="TerrainPatches.Hash"/>), so a save loaded again
    /// does not make its readers think the ground changed. Called between the simulation's ticks or under the loading screen.
    /// </summary>
    public void Publish(TerrainPatches patches)
    {
        ArgumentNullException.ThrowIfNull(patches);
        var current = _current;
        if (ReferenceEquals(current, patches) || (current.Count == patches.Count && current.Hash == patches.Hash)) return;

        _current = patches;
    }
}
