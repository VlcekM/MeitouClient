namespace Meitou.Simulation.Trading;

/// <summary>
/// The world's systems that hear of completed deals (<see cref="ITradeObserver"/>).
/// </summary>
sealed class TradeObservers : IHookHolder
{
    /// <summary>
    /// The registered hooks, each disabled for this world once it fails.
    /// </summary>
    readonly SerialHooks<ITradeObserver> _hooks = new(0x53414C45, "trade observer");

    /// <summary>
    /// Whether any observer receives deals; a deal can skip building the payload without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is an observer.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex) => _hooks.Register(system, systemIndex);

    /// <summary>
    /// Adds the disabled observers to the world's state hash: a failed observer no longer receives deals. Successful observers add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// Reports a completed deal at the world's tick (<see cref="TradeSale"/>); nothing, not even the payload, without an observer or with no units.
    /// Serial phases, or between ticks on the host's thread (the paused interface's trades).
    /// </summary>
    internal static void Report(World world, TradeSaleKind kind, string record, int units, long price, TradeParty buyer, TradeParty seller,
        string site = "", bool delivered = true, bool buyback = false)
    {
        if (!world.TradeObservers.Active || units <= 0) return;

        var sale = new TradeSale(world.Tick, kind, record, units, price, buyer, seller, site, delivered, buyback);
        world.TradeObservers.Observe(world, sale);
    }

    /// <summary>
    /// The trade side of a character: it, its squad and its faction; none for an empty slot.
    /// </summary>
    internal static TradeParty Party(World world, int slot)
    {
        if (world.Characters.Cold(slot) is not { } cold) return new TradeParty(CharacterId.None, -1, -1);

        return new TradeParty(world.Characters.IdOf(slot), cold.SquadId, cold.Faction);
    }

    /// <summary>
    /// Passes a deal to every enabled observer, disabling one that throws; nothing without one. Serial phases, or between ticks on the host's thread.
    /// </summary>
    internal void Observe(World world, in TradeSale sale)
    {
        if (!_hooks.Active) return;

        for (int i = 0; i < _hooks.Count; i++)
        {
            if (!_hooks.Enabled(i)) continue;

            try
            {
                _hooks[i].Traded(world, sale);
            }
            catch (Exception e)
            {
                _hooks.Threw(i, e);
            }
        }
    }
}
