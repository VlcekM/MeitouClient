using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// The navmesh shapes the code mods placed (<see cref="Mods.ModNavigation"/>), as the world publishes them (<see cref="WorldSnapshot.NavShapes"/>):
/// the host's holder of them, which the world reads at each publish (<see cref="World.NavShapes"/>).
/// </summary>
public interface INavShapeSource
{
    /// <summary>
    /// The shapes placed now, in key order.
    /// </summary>
    IReadOnlyList<NavRuntimeShape> Shapes { get; }

    /// <summary>
    /// How often the shapes changed: the same list while it is the same.
    /// </summary>
    long Revision { get; }
}
