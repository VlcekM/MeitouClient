using System.Numerics;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Construction;

/// <summary>
/// An outpost's last refit snap, used again while its centre and the zone meshes within reach are the same objects (<b>Engine</b>: a loaded mesh never
/// changes, so the snap would come out the same). Each placement refits every outpost, and nearly all of them have not changed.
/// </summary>
sealed class TownSnapMemo
{
    /// <summary>
    /// The point that was snapped.
    /// </summary>
    Vector3 _centre;

    /// <summary>
    /// The meshes within <see cref="TownRefit.SnapReach"/> of it at the snap; null before the first.
    /// </summary>
    List<ZoneNavMesh>? _meshes;

    /// <summary>
    /// Where it landed (null: nowhere).
    /// </summary>
    Vector2? _spot;

    /// <summary>
    /// <see cref="TownRefit.Snap"/> of <paramref name="centre"/>, or its answer from last time when nothing it reads has changed.
    /// </summary>
    public Vector2? Snap(IWalkability walk, Vector3 centre)
    {
        // Read before the snap: a mesh published meanwhile then differs from these at the next refit, which snaps again.
        var meshes = NavSurfaceFaces.MeshesNear(walk, centre, TownRefit.SnapReach);
        if (meshes is null) return TownRefit.Snap(walk, centre);
        if (_meshes is not null && centre == _centre && meshes.SequenceEqual(_meshes)) return _spot;

        _spot = TownRefit.Snap(walk, centre);
        (_centre, _meshes) = (centre, meshes);
        return _spot;
    }
}
