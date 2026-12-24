using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Production;

/// <summary>
/// The outposts each faction holds a plot in that another faction founded (<see cref="TownLookup.CollectPlotOutposts"/>), for the town panels
/// (<see cref="HeldOutpostViews"/>). Found again in one walk over the buildings when a panel looks; a server walks a slice of them each publish, as
/// the whole walk is long there, and the panels read the last finished one.
/// </summary>
sealed class PlotOutposts
{
    /// <summary>
    /// The publishes a server's walk over every building takes (about a second of them).
    /// </summary>
    const int ServerSlices = 15;

    /// <summary>
    /// The outposts by faction of the last finished walk.
    /// </summary>
    Dictionary<int, HashSet<int>> _found = [];

    /// <summary>
    /// The outposts by faction of a server's walk under way.
    /// </summary>
    Dictionary<int, HashSet<int>> _walk = [];

    /// <summary>
    /// The index of the next building of a server's walk; -1 before its first whole walk.
    /// </summary>
    int _next = -1;

    /// <summary>
    /// The <see cref="Publishing.FactionViewBatch"/> number of the last whole walk (0 outside a batch).
    /// </summary>
    long _batch;

    /// <summary>
    /// The outposts <paramref name="faction"/> held at the last finished walk; null for none.
    /// </summary>
    public HashSet<int>? Of(int faction) => _found.GetValueOrDefault(faction);

    /// <summary>
    /// Walks every building for a panel that looks now, once a batch; on a server only the first time (<see cref="Step"/> does the rest).
    /// </summary>
    public void Refresh(World world)
    {
        if (world.ViewBatch.Holds(_batch) || world.Settings.Server is not null && _next >= 0) return;

        _batch = world.ViewBatch.Current;
        _next = 0;
        _found.Clear();
        TownLookup.CollectPlotOutposts(world, _found, 0, world.Buildings.All.Count);
    }

    /// <summary>
    /// Walks a server's next slice of the buildings, once a publish; the last slice's end makes the walk the one the panels read.
    /// </summary>
    public void Step(World world)
    {
        if (world.Settings.Server is null || _next < 0) return;

        int count = world.Buildings.All.Count;
        int to = Math.Min(count, _next + count / ServerSlices + 1);
        TownLookup.CollectPlotOutposts(world, _walk, _next, to);
        _next = to;
        if (to < count) return;

        (_found, _walk) = (_walk, _found);
        _walk.Clear();
        _next = 0;
    }
}
