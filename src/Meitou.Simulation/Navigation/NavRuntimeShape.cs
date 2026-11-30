using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// One box of a <see cref="NavRuntimeShape"/>, world space: walkable (its faces up to the building slope are ground, like a WALKABLE building's) or an
/// obstacle (it cuts the mesh); either way the floor inside it is removed.
/// </summary>
public readonly record struct NavBox(Vector3 Centre, Quaternion Rotation, Vector3 Half, bool Walkable)
{
    /// <summary>
    /// The triangles of a box by its corners' numbers (<see cref="Corners"/>), wound outward.
    /// </summary>
    internal static readonly int[] Indices =
    [
        0, 1, 2, 1, 3, 2,   // -x
        4, 6, 5, 5, 6, 7,   // +x
        0, 4, 1, 1, 4, 5,   // -y
        2, 3, 6, 3, 7, 6,   // +y
        0, 2, 4, 2, 6, 4,   // -z
        1, 5, 3, 3, 5, 7,   // +z
    ];

    /// <summary>
    /// The eight corners in world space, corner i at the -/+ side of x by bit 2, y by bit 1 and z by bit 0.
    /// </summary>
    internal Vector3[] Corners()
    {
        var corners = new Vector3[8];
        for (int i = 0; i < 8; i++)
        {
            var local = new Vector3((i & 4) != 0 ? Half.X : -Half.X, (i & 2) != 0 ? Half.Y : -Half.Y, (i & 1) != 0 ? Half.Z : -Half.Z);
            corners[i] = Centre + Vector3.Transform(local, Rotation);
        }

        return corners;
    }
}

/// <summary>
/// A shape that is no game building but takes part in the navmesh like one (docs/modding.md "Navmesh shapes"): boxes placed at run time, keyed by
/// <see cref="Key"/>, gathered with the buildings of the zones within <see cref="NavRuntimeBuildings.Reach"/> of <see cref="Position"/>.
/// </summary>
public sealed record NavRuntimeShape(string Key, Vector3 Position, IReadOnlyList<NavBox> Boxes)
{
    /// <summary>
    /// The zone it is placed in.
    /// </summary>
    public ZoneCoordinate Zone => WorldLayout.ZoneOf(Position.X, Position.Z);
}
