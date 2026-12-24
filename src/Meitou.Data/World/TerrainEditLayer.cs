namespace Meitou.Data.World;

/// <summary>
/// The terrain patches the heightmap's readers apply (docs/game/terrain-patches.md): the world in play publishes its patches here, and every
/// <see cref="TerrainHeightmap"/> following the layer and <see cref="GroundHeights"/> reads them on each read, so a patch set in play reaches every
/// reader opened before it. A reader that keeps a copy of the ground compares <see cref="Current"/> by reference to see a change
/// (<see cref="TerrainPatches.ChangedSince"/>). It carries the map patches the same way (<see cref="Maps"/>, docs/game/map-patches.md).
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

    #region Map patches

    /// <summary>
    /// The map patches in force (docs/game/map-patches.md).
    /// </summary>
    volatile GroundMaps _maps = GroundMaps.Empty;

    /// <summary>
    /// The map patches in force (docs/game/map-patches.md); a reader takes it once per read and compares each map's set by reference to see a change
    /// (<see cref="MapPatches.ChangedSince"/>).
    /// </summary>
    public GroundMaps Maps => _maps;

    /// <summary>
    /// Puts <paramref name="maps"/> in force, keeping each map's set in force where the same patches already are (<see cref="MapPatches.Hash"/>), so
    /// a save loaded again does not make that map's readers think it changed. Called between the simulation's ticks or under the loading screen.
    /// </summary>
    public void PublishMaps(GroundMaps maps)
    {
        ArgumentNullException.ThrowIfNull(maps);
        var current = _maps;
        var next = current;
        foreach (var kind in (MapKind[])[MapKind.Paint, MapKind.Biome, MapKind.Area, MapKind.Clear])
        {
            if (!Same(current[kind], maps[kind])) next = next.With(maps[kind]);
        }

        if (current.OriginZoneX != maps.OriginZoneX || current.OriginZoneZ != maps.OriginZoneZ)
            next = next.WithOrigin(maps.OriginZoneX, maps.OriginZoneZ);

        if (!ReferenceEquals(next, current)) _maps = next;
    }

    /// <summary>
    /// Whether two sets hold the same patches (by reference, else by count and hash).
    /// </summary>
    static bool Same(MapPatches a, MapPatches b) => ReferenceEquals(a, b) || (a.Count == b.Count && a.Hash == b.Hash);

    #endregion
}
