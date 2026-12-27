using Meitou.Data.World;
using Meitou.Simulation;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The terrain and map patches the server's world has in force, put in the layer every heightmap and map reader of this client follows
/// (<see cref="TerrainEditLayer.Shared"/>, the way the world in play publishes its own): a dug road, a painted area and a biome edit show on a
/// replica. Run for each frame taken, on the game's thread.
/// </summary>
sealed class ReplicaGround
{
    /// <summary>
    /// The session epoch and revisions of the patches last published (the revision counts restart with a new world).
    /// </summary>
    long _epoch;

    /// <summary>
    /// The terrain patches' revision last published.
    /// </summary>
    long _terrainRevision = -1;

    /// <summary>
    /// The map patches' revision last published.
    /// </summary>
    long _mapRevision = -1;

    /// <summary>
    /// Forces the next <see cref="Take"/> call to republish terrain and map patches to <see cref="TerrainEditLayer.Shared"/> (used after returning
    /// from live replay rewind).
    /// </summary>
    public void ForceRepublish() => (_terrainRevision, _mapRevision) = (-1, -1);

    /// <summary>
    /// Publishes the patches of <paramref name="snapshot"/> (a frame of <paramref name="epoch"/>) when they changed since the last call.
    /// </summary>
    public void Take(WorldSnapshot snapshot, long epoch)
    {
        if (epoch != _epoch) (_epoch, _terrainRevision, _mapRevision) = (epoch, -1, -1);

        if (snapshot.TerrainPatchesRevision != _terrainRevision)
        {
            _terrainRevision = snapshot.TerrainPatchesRevision;
            TerrainEditLayer.Shared.Publish(TerrainPatches.Of(snapshot.TerrainPatches));
        }

        if (snapshot.MapPatchesRevision != _mapRevision)
        {
            _mapRevision = snapshot.MapPatchesRevision;
            TerrainEditLayer.Shared.PublishMaps(MapsOf(snapshot.MapPatches).WithOrigin(snapshot.MapOrigin.X, snapshot.MapOrigin.Z));
        }
    }

    /// <summary>
    /// The maps made of the patches of all three kinds, each kind oldest first.
    /// </summary>
    static GroundMaps MapsOf(IReadOnlyList<MapPatch> patches)
    {
        var maps = GroundMaps.Empty;
        foreach (var patch in patches) maps = maps.With(maps[patch.Kind].With(patch));

        return maps;
    }
}
