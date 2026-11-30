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
    /// in the carrier the storage is in); by default only by standing beside it.
    /// </summary>
    bool Reaches(World world, int slot, string site) => false;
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
