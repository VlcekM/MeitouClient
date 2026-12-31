using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Whether a place can be in the world at all. A search from or to one that is not a number, or absurdly far away, may never end.
/// </summary>
static class Places
{
    /// <summary>
    /// The farthest from the middle of the world a place may lie on any axis: a good way past the edge, where nobody is by accident.
    /// </summary>
    const float Farthest = WorldLayout.WorldSize;

    /// <summary>
    /// Whether the place is a number on every axis and no farther out than <see cref="Farthest"/> (not a number is never smaller).
    /// </summary>
    public static bool Valid(Vector3 p) => MathF.Abs(p.X) <= Farthest && MathF.Abs(p.Y) <= Farthest && MathF.Abs(p.Z) <= Farthest;
}
