namespace Meitou.Simulation.Navigation;

/// <summary>
/// Which zones a dedicated server builds or loads the navmesh of ahead of need (<see cref="ServerScaling.NavPrebake"/>; docs/simulation.md
/// "Server scaling").
/// </summary>
public enum NavPrebakeSet
{
    /// <summary>
    /// None: a zone's mesh is made when a character first needs it.
    /// </summary>
    None,

    /// <summary>
    /// The zones of each town and, with <see cref="ServerScaling.NavPrebakeTownRadius"/>, the land zones round them.
    /// </summary>
    Towns,

    /// <summary>
    /// Every zone with land: towns first, then the rest.
    /// </summary>
    All
}
