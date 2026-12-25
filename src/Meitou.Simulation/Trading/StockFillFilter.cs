namespace Meitou.Simulation.Trading;

/// <summary>
/// A stock fill about to be placed (<see cref="IStockFillFilter"/>): the world's tick, the squad whose own fill it is (-1: a home stocked by its
/// town, at its build or by the server's loot respawn, and a home no squad lives in), the town site (-1: none) and faction of its terms, the
/// SQUAD_TEMPLATE whose vendor lists rolled it, and whether it fills a home's storage containers (a barracks', a house's) rather than a shop's stock.
/// </summary>
public readonly record struct StockFill(long Tick, int Squad, int Town, int Faction, string Template, bool Home);

/// <summary>
/// A system that changes what a shop or a home is stocked with (docs/modding.md "Stock fills"): asked for every fill the vendor lists roll (a
/// trader's stock or worn bags, a building shop's containers, a home's containers: a housed squad's, a squadless one's, its town's stocking at
/// its build and the server's loot respawn), serially on the tick thread, in system order, before the item-created observers hear of the units and before they are placed. It may remove units, change their quantities
/// or add units of its own to <c>units</c>; the special items are not offered. One that throws is undone for that fill and disabled for that
/// world, and the fault enters the state hash. Engine API, not in the original.
/// </summary>
public interface IStockFillFilter : ITickSystem
{
    /// <summary>
    /// Changes <paramref name="units"/>, the fill's units as the vendor lists and the earlier filters left them.
    /// </summary>
    void Filter(World world, in StockFill fill, List<Items.ItemInstance> units);
}

/// <summary>
/// The world's systems that change stock fills (<see cref="IStockFillFilter"/>).
/// </summary>
sealed class StockFillFilters : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<IStockFillFilter> _hooks = new(0x5354464C, "stock fill filter");

    /// <summary>
    /// Registers <paramref name="system"/> when it is a filter.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled filters to the world's state hash.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Passes <paramref name="units"/> through every enabled filter in system order.
    /// </summary>
    internal void Pass(World world, in StockFill fill, List<Items.ItemInstance> units)
    {
        if (!_hooks.Active) return;

        for (int i = 0; i < _hooks.Count; i++)
        {
            if (_hooks.Enabled(i)) Ask(world, i, fill, units);
        }
    }

    /// <summary>
    /// One filter's change, undone when it throws (which disables it).
    /// </summary>
    void Ask(World world, int i, in StockFill fill, List<Items.ItemInstance> units)
    {
        var before = units.ToList();
        try
        {
            _hooks[i].Filter(world, fill, units);
        }
        catch (Exception e)
        {
            units.Clear();
            units.AddRange(before);
            _hooks.Threw(i, e);
        }
    }
}
