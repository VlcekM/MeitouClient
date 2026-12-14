namespace Meitou.Simulation.Production;

/// <summary>
/// What one human faction's research view was last built from (<see cref="ProductionSystem.ResearchView(World, Player.PlayerFaction)"/>): the view
/// itself and the inputs that tell whether it is still good.
/// </summary>
sealed class ResearchViewState
{
    /// <summary>
    /// The research view last published (null: build it again).
    /// </summary>
    public ResearchSnapshot? Published { get; set; }

    /// <summary>
    /// The research state's version <see cref="Published"/> was built at.
    /// </summary>
    public long Version { get; set; } = -1;

    /// <summary>
    /// The shown text revision (<see cref="ShownText.Revision"/>) the view was built at: its names are rebuilt when a mod's text changes.
    /// </summary>
    public int ShownRevision { get; set; }

    /// <summary>
    /// The machines' version and work count <see cref="Published"/> was built at.
    /// </summary>
    public (long Version, long Worked) Machines { get; set; } = (-1, -1);

    /// <summary>
    /// Hash of the focus zone(s) <see cref="Published"/> was built for (0: none).
    /// </summary>
    public int FocusKey { get; set; }

    /// <summary>
    /// Hash of the research benches' stock <see cref="Published"/> was built for (<see cref="ProductionSystem.BenchStockKey"/>).
    /// </summary>
    public int Stock { get; set; }

    /// <summary>
    /// The research lists' sizes and queue reorders <see cref="Published"/> was built with.
    /// </summary>
    public (int, int, int, int, long) Lists { get; set; }

    /// <summary>
    /// The tick <see cref="Published"/> was built at.
    /// </summary>
    public long Built { get; set; }
}
