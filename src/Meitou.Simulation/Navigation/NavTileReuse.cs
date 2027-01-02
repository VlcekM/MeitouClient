using DotRecast.Recast;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// What a zone's build kept of its tiles (<see cref="NavTileReuse"/>): per tile the key of its inputs (<see cref="NavTileKey"/>; 0: the tile had no
/// triangles), its mesh and its polygons' height samples, and the samples' own-region marks the stitch reads. Never changed once made.
/// </summary>
internal sealed record NavTileState(ulong[] Keys, RcPolyMesh?[] Meshes, HeightGrid?[]?[] Details);

/// <summary>
/// A zone build's reuse of the tiles of the build before it (docs/simulation.md "Server scaling", incremental rebuild): a tile whose inputs
/// (<see cref="NavTileKey"/>) are the ones of its previous mesh takes that mesh and height samples instead of being built again, so a change
/// to a few buildings builds the few tiles it reaches. The zone's stitch, heights, doors and pruning run on the tiles as for any build, so the
/// mesh is the one a build from scratch gives.
/// </summary>
internal sealed class NavTileReuse
{
    /// <summary>
    /// What the build before kept; null: none (every tile is built, and kept).
    /// </summary>
    public NavTileState? Previous { get; init; }

    /// <summary>
    /// Sample buffers removed from the cache by <see cref="NavTileStates.Begin"/>. Each worker owns only its tile index.
    /// A matching tile keeps its samples intact. A changed tile can overwrite them.
    /// </summary>
    internal HeightGrid?[]?[]? Retired { get; init; }

    /// <summary>
    /// After a cache miss the first grid of this tile owns the shared buffers of all its polygons.
    /// </summary>
    internal HeightGrid? Spare(int tile) =>
        Retired is { } retired && tile < retired.Length && retired[tile] is { Length: > 0 } grids ? grids[0] : null;

    /// <summary>
    /// What this build kept, set when its tiles are built.
    /// </summary>
    public NavTileState? Result { get; private set; }

    /// <summary>
    /// How many tiles were taken from <see cref="Previous"/>.
    /// </summary>
    public int ReusedTiles => _reused;

    /// <summary>
    /// <see cref="ReusedTiles"/>, counted from the tile threads.
    /// </summary>
    int _reused;

    /// <summary>
    /// Takes tile <paramref name="tile"/> from <see cref="Previous"/> when its key there is <paramref name="key"/>.
    /// </summary>
    public bool TryTake(int tile, ulong key, out RcPolyMesh? mesh, out HeightGrid?[]? details)
    {
        (mesh, details) = (null, null);
        if (Previous is not { } previous || tile >= previous.Keys.Length || previous.Keys[tile] != key) return false;

        mesh = previous.Meshes[tile];
        details = previous.Details[tile];

        Interlocked.Increment(ref _reused);
        return true;
    }

    /// <summary>
    /// Keeps the tiles of this build including their shared sample buffers, to be taken from by the next.
    /// </summary>
    public void Keep(ulong[] keys, RcPolyMesh?[] meshes, HeightGrid?[]?[] details) => Result = new NavTileState(keys, meshes, details);
}
