namespace Meitou.Simulation.Construction;

/// <summary>
/// Puts back into their outposts the player buildings that Meitou's own saves left in NO_TOWN (#1589). From 5a0c33d57 to the #1522 fix
/// (b75c60b5f) a building placed beyond its outpost's current radius got the NO_TOWN handle instead of the outpost the placement proposed, so its
/// walls and gates were in no town's gate set or radius and raids aimed inside them. On loading a save Meitou wrote, each player building in
/// NO_TOWN joins the outpost today's placement would give it (<see cref="ConstructionSystem.ExistingTown"/>; a wall also the nearest town within
/// <see cref="ConstructionSystem.WallTownRange"/> when that is an own outpost), and each outpost it joins is refitted once its navmesh is live
/// (the original refits only on a placement or a dismantle). Saves of the original are not touched. Not saved: the joined handles are, and a
/// refit still waiting is done at the next placement or dismantle. A carried building (docs/modding.md "Carriers") is in no town and joins
/// none here.
/// </summary>
sealed class NoTownRepair
{
    /// <summary>
    /// The outposts that took in a building and wait for their refit.
    /// </summary>
    readonly List<PlayerTown> _pending = [];

    /// <summary>
    /// Joins each player building of <paramref name="faction"/> left in NO_TOWN to the outpost its placement proposes, a building in another one to
    /// that one's town, and queues the outposts that took any in for <see cref="RefitWhenMeshed"/>.
    /// </summary>
    public void Rejoin(World world, ConstructionSystem construction, int faction)
    {
        foreach (var site in world.Buildings.All)
        {
            if (!site.InNoTown || site.Parent is not null || site.Carried is not null) continue;

            int town = Proposed(world, construction, site, faction);
            if (town > 0) Join(world, site, town);
        }

        foreach (var site in world.Buildings.All)
        {
            if (site.InNoTown && site.Parent is { } parent && world.Buildings.Find(parent) is { Town: > 0 } home) Join(world, site, home.Town);
        }
    }

    /// <summary>
    /// Refits each queued outpost whose centre's navmesh is live (<see cref="IWalkability.AwaitsMesh"/>), once, as a placement does
    /// (<see cref="TownRefit.Reassess"/>).
    /// </summary>
    public void RefitWhenMeshed(World world, ConstructionSystem construction)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var town = _pending[i];
            if (world.Walkability.AwaitsMesh(town.Position.X, town.Position.Z)) continue;

            _pending.RemoveAt(i);
            if (world.Buildings.FindTown(town.Number) == town) TownRefit.Reassess(world, town, town.Owner, construction);
        }
    }

    /// <summary>
    /// The outpost a NO_TOWN building's placement proposes today: an existing outpost's, else, for a wall, the nearest town within
    /// <see cref="ConstructionSystem.WallTownRange"/> when it is an outpost of <paramref name="faction"/>; 0 for none.
    /// </summary>
    static int Proposed(World world, ConstructionSystem construction, BuildSite site, int faction)
    {
        int town = ConstructionSystem.ExistingTown(world.Buildings, site, faction);
        if (town > 0 || construction.Data(site.Record) is not { LinksTogether: true }) return town;

        int nearest = construction.NearestTown(world.Buildings, site.Position, ConstructionSystem.WallTownRange);
        return world.Buildings.FindTown(nearest) is { } outpost && outpost.Owner == faction ? nearest : 0;
    }

    /// <summary>
    /// Puts <paramref name="site"/> in outpost <paramref name="town"/>, clearing its NO_TOWN handle, and queues the outpost's refit.
    /// </summary>
    void Join(World world, BuildSite site, int town)
    {
        site.Town = town;
        site.ForeignTown = null;
        site.InNoTown = false;
        world.Buildings.TouchTown();

        if (world.Buildings.FindTown(town) is { } outpost && !_pending.Contains(outpost)) _pending.Add(outpost);
    }
}
