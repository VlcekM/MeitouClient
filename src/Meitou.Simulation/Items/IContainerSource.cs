namespace Meitou.Simulation.Items;

/// <summary>
/// A registered system with containers of its own (docs/modding.md "Mod containers"; Meitou's): an inventory the engine does not place, named by
/// a key of the mod's (a carrier's storage). An order or window naming the key reaches it as any container's (open, loot, take, put) through the
/// fixture the mod returns. Serial phases; pure reads.
/// </summary>
public interface IContainerSource : ITickSystem
{
    /// <summary>
    /// The container <paramref name="site"/> names, as a fixture with contents, or null when the key is not the mod's (or it is gone).
    /// </summary>
    Locks.Fixture? Container(World world, string site);

    /// <summary>
    /// Whether the character in <paramref name="slot"/> reaches container <paramref name="site"/> from where it is now without walking (one sitting
    /// in the carrier the storage is in), to open it and to move items in and out; by default only by standing beside it.
    /// </summary>
    bool Reaches(World world, int slot, string site) => false;

    /// <summary>
    /// The named sections container <paramref name="site"/> (one of this source's) has beside its main grid (docs/modding.md "Container
    /// sections"): the slots a mod window shows, which the player fills and empties by hand. None by default. A pure read, the same for a site
    /// until its items are out of a section that goes.
    /// </summary>
    IReadOnlyList<ContainerSection> Sections(World world, string site) => [];

    /// <summary>
    /// Why the move <paramref name="ask"/> names, into or out of a section of a mod's container or its main grid (the ask's section then named
    /// <c>main</c>), may not be made: null allows it, a text refuses it and is posted as the game's own refusals are, "" refuses it silently.
    /// Every source is asked, in system order, about every mod container (its own and other mods'), each handed the answer so far
    /// (<see cref="ContainerSectionAsk.Refusal"/>), which it returns to leave it as it is. Asked wherever the player moves an item by hand: a
    /// lift, a placement (also for the item a swap takes out), and, for a section, each published frame for the preview of the item on the
    /// mouse (<see cref="ContainerSectionAsk.Preview"/>). A pure read of the ask and the world.
    /// </summary>
    string? Refuses(World world, in ContainerSectionAsk ask) => ask.Refusal;
}

/// <summary>
/// Asks every <see cref="IContainerSource"/> a world runs.
/// </summary>
static class ContainerSources
{
    /// <summary>
    /// The first mod container <paramref name="site"/> names, or null.
    /// </summary>
    public static Locks.Fixture? Find(World world, string site)
    {
        foreach (var source in world.SystemsOf<IContainerSource>())
            if (source.Container(world, site) is { } fixture) return fixture;

        return null;
    }

    /// <summary>
    /// Whether a mod lets the character in <paramref name="slot"/> reach container <paramref name="site"/> from where it is.
    /// </summary>
    public static bool Reaches(World world, int slot, string site)
    {
        foreach (var source in world.SystemsOf<IContainerSource>())
            if (source.Reaches(world, slot, site)) return true;

        return false;
    }
}
