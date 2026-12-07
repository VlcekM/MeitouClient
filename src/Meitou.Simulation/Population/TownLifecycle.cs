namespace Meitou.Simulation.Population;

/// <summary>
/// The simulation tick and index in the current world's population site list. TownSite.InstanceId identifies a placement in compatible level data.
/// </summary>
public readonly record struct TownSiteNotice(long Tick, int Site);

/// <summary>
/// A registered system observing placed-town residency on the serial simulation thread. Read the supplied world during the call and queue commands
/// for changes. Dispatch starts after world readiness. A throwing registration is disabled for that world.
/// </summary>
public interface ITownLifecycleObserver : ITickSystem
{
    /// <summary>
    /// Population placement has committed. Individual shops, machines and inventories can still initialize later.
    /// </summary>
    void TownLoaded(World world, in TownSiteNotice notice);

    /// <summary>
    /// The loaded placement is about to stream out, before resident teardown. Some residents can remain in the world.
    /// </summary>
    void TownUnloading(World world, in TownSiteNotice notice);
}

/// <summary>
/// A world's ordered town residency subscriptions. Only a world with subscribers owns one.
/// </summary>
sealed class TownLifecycleObservers
{
    /// <summary>
    /// The listeners in system order, sharing one failure state for both callbacks.
    /// </summary>
    internal SerialHooks<ITownLifecycleObserver> Hooks { get; } = new(0x544C4946, "town lifecycle observer");

    /// <summary>
    /// Announces any already resident sites once, in site order, after all systems have seen the accepted world.
    /// </summary>
    internal void TellResidentSites(World world)
    {
        if (world.SystemOf<PopulationSystem>() is not { } population) return;
        foreach (var site in population.Data.Sites)
            if (population.StatusOf(site.Index) == SiteStatus.Loaded) Loaded(world, site.Index);
    }

    /// <summary>
    /// Delivers one committed placement.
    /// </summary>
    internal void Loaded(World world, int site)
    {
        if (!world.ReadyForLifecycleNotices || !Hooks.Active) return;

        var notice = new TownSiteNotice(world.Tick, site);
        Hooks.Notify(world, notice, static (hook, w, in value) => hook.TownLoaded(w, value));
    }

    /// <summary>
    /// Delivers the departure while the site and its residents are still accessible.
    /// </summary>
    internal void Unloading(World world, int site)
    {
        if (!world.ReadyForLifecycleNotices || !Hooks.Active) return;

        var notice = new TownSiteNotice(world.Tick, site);
        Hooks.Notify(world, notice, static (hook, w, in value) => hook.TownUnloading(w, value));
    }
}
