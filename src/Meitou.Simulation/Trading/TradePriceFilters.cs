namespace Meitou.Simulation.Trading;

/// <summary>
/// The world's systems that adjust trade prices (<see cref="ITradePriceFilter"/>).
/// </summary>
sealed class TradePriceFilters : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<ITradePriceFilter> _hooks = new(0x50524346, "price filter");

    /// <summary>
    /// Whether any filter is asked; a price site can skip building the deal without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is a filter.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled filters to the world's state hash: a failed filter no longer changes prices. Working filters add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// <paramref name="price"/> after every enabled filter, in system order; the price itself without one.
    /// </summary>
    internal long Pass(World world, in TradeDeal deal, long price)
    {
        if (!_hooks.Active) return price;

        for (int i = 0; i < _hooks.Count; i++)
        {
            if (_hooks.Enabled(i)) price = Ask(world, i, deal, price);
        }

        return price;
    }

    /// <summary>
    /// One filter's price; the price as it came when the filter throws or answers a negative one, which disables it.
    /// </summary>
    long Ask(World world, int i, in TradeDeal deal, long before)
    {
        string fault;
        try
        {
            long price = _hooks[i].Price(world, deal, before);
            if (price >= 0) return price;

            fault = $"price {price} is negative";
        }
        catch (Exception e)
        {
            _hooks.Threw(i, e);
            return before;
        }

        _hooks.Disable(i, fault);
        return before;
    }
}
