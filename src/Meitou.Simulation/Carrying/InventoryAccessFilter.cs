namespace Meitou.Simulation.Carrying;

/// <summary>
/// How the player's characters may handle another character's inventory (<see cref="IInventoryAccessFilter"/>): <see cref="Open"/>, whether an
/// open-inventory order may open it at all (the right-click menu's Inventory and Loot rows, the window staying open); <see cref="Own"/>, whether
/// its belongings count as the player's own there: no crime, no stolen mark and no steal roll for what is taken or given, and a standing one is
/// reached as one of the player's own is. Opened but not own, a standing character is handled as a pickpocket target (each take rolls the steal
/// check) and a down one as a body.
/// </summary>
public readonly record struct InventoryAccess(bool Open, bool Own);

/// <summary>
/// An inventory the player's characters may handle (<see cref="IInventoryAccessFilter"/>): the tick, the character that would open or take
/// (<see cref="CharacterId.None"/> when the game asks for the menu or an open order's first check, before it picks which of the player's characters
/// goes), the character whose inventory
/// it is, the game's own verdict and the answer so far (the game's, then each earlier filter's).
/// </summary>
public readonly record struct InventoryAccessAsk(long Tick, CharacterId Opener, CharacterId Target, InventoryAccess Game, InventoryAccess Access);

/// <summary>
/// A system asked how the player's characters may handle another character's inventory (docs/modding.md "Inventory access"), wherever the game
/// decides it: the right-click menu (every character, each published frame), an open-inventory order and the window staying open, the reach to
/// it, and the crime, stolen mark and steal roll of each take (take-all, right click, drag) and give; only for the player's characters (an
/// NPC's loot is the game's alone). So a mod lets the player manage the gear of
/// characters it keeps in another faction (slaves, residents, hired companions) as the player's own, makes a standing stranger a pickpocket
/// target, or keeps some bodies shut. Filters run in system order, each seeing the one before's answer, on any thread and concurrently (the
/// menu's test runs in the parallel publish): quick, thread-safe, a pure read of the ask and of world state the tick has settled. A throw keeps
/// the answer as it came; the filter is still asked for the rest of that tick, not from the next, and the fault enters the state hash. Without a
/// filter nothing is asked. Engine API, not in the original.
/// </summary>
public interface IInventoryAccessFilter : ITickSystem
{
    /// <summary>
    /// How the opener may handle the inventory <paramref name="ask"/> names.
    /// </summary>
    InventoryAccess Access(World world, in InventoryAccessAsk ask);
}

/// <summary>
/// The world's inventory access filters (<see cref="IInventoryAccessFilter"/>); any thread.
/// </summary>
sealed class InventoryAccessFilters
{
    /// <summary>
    /// The registered filters.
    /// </summary>
    readonly ParallelHooks<IInventoryAccessFilter> _hooks = new(0x494E5641, "inventory access filter");

    /// <summary>
    /// Whether any filter is registered; the game's verdict stands without one.
    /// </summary>
    internal bool Active => _hooks.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is a filter.
    /// </summary>
    internal void Register(ITickSystem system, int systemIndex)
    {
        if (system is IInventoryAccessFilter filter) _hooks.Add(filter, system, systemIndex);
    }

    /// <summary>
    /// Adds the faulted filters to the world's state hash.
    /// </summary>
    internal void HashFaults(ref StateHasher hash) => _hooks.HashFaults(ref hash);

    /// <summary>
    /// How <paramref name="opener"/> may handle <paramref name="target"/>'s inventory: <paramref name="game"/> after every filter not faulted
    /// before this tick. Any thread.
    /// </summary>
    internal InventoryAccess Pass(World world, CharacterId opener, CharacterId target, InventoryAccess game)
    {
        if (!_hooks.Active) return game;

        long tick = world.Tick;
        var access = game;
        for (int i = 0; i < _hooks.Count; i++)
        {
            if (_hooks.Asked(i, tick)) access = Ask(world, i, new InventoryAccessAsk(tick, opener, target, game, access));
        }

        return access;
    }

    /// <summary>
    /// One filter's answer; the answer as it came (and faulted) when the filter throws.
    /// </summary>
    InventoryAccess Ask(World world, int i, in InventoryAccessAsk ask)
    {
        try
        {
            return _hooks[i].Access(world, ask);
        }
        catch (Exception e)
        {
            _hooks.Threw(i, ask.Tick, e);
        }

        return ask.Access;
    }
}
