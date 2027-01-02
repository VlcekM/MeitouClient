using Meitou.Data.Gameplay;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Population;

/// <summary>
/// The outpost standing for a placed town of the player's faction, its twin: Meitou keeps a player town's own state (its name, the town panel's Open
/// to public tick, its power and research, the buildings that join it) on a <see cref="PlayerTown"/>, where the original keeps it on the Town itself,
/// so the two are one town (docs/game/factions-squads-towns.md "Player-faction towns"). A load gives back the twins its save holds
/// (<c>Saving.BuildingSave</c>); <see cref="Make"/> makes the others, so a town given to the player has one at once, not from its first save.
/// </summary>
internal static class TownTwins
{
    /// <summary>
    /// The placed town <paramref name="town"/> stands for: its list entry names the placement's TOWN (<see cref="PlayerTown.SaveTemplate"/>) under
    /// the placement's instance id (docs/formats/save.md "Player outposts"); -1 for an outpost the player built.
    /// </summary>
    public static int SiteOf(PopulationData data, PlayerTown town)
    {
        if (town.SaveTemplate is null || town.SaveInstance is not { Length: > 0 } instance) return -1;

        for (int i = 0; i < data.Sites.Count; i++)
            if (data.Sites[i].InstanceId == instance) return i;

        return -1;
    }

    /// <summary>
    /// The twin of <paramref name="site"/> among <paramref name="towns"/>; null when it has none.
    /// </summary>
    public static PlayerTown? Of(IEnumerable<PlayerTown> towns, TownSite site)
    {
        if (site.InstanceId.Length == 0) return null;

        foreach (var t in towns)
            if (t.SaveTemplate is not null && t.SaveInstance == site.InstanceId) return t;

        return null;
    }

    /// <summary>
    /// Whether <paramref name="town"/> is open to the public (Town +0x380, <c>Town::isPublic</c>): an outpost's tick, a placed town's twin's, else
    /// the placed town's <c>is public</c> (the original's town setup and its replacement both set +0x380 from it, <b>Verified</b>); null for no town
    /// or an outpost that is gone.
    /// </summary>
    public static bool? IsPublic(World world, PopulationData data, CampaignTown town)
    {
        if (town.Site >= 0)
        {
            if (town.Site >= data.Sites.Count) return null;

            var site = data.Sites[town.Site];
            return PublicOf(world, data, site);
        }

        return world.Buildings.FindTown(town.PlayerTown)?.Public;
    }

    /// <summary>
    /// Whether placed town <paramref name="site"/> is open to the public: its twin's tick among <paramref name="towns"/> when it is the player's, else
    /// its <c>is public</c>.
    /// </summary>
    public static bool PublicOf(IEnumerable<PlayerTown> towns, PopulationData data, TownSite site)
    {
        bool players = data.PlayerFaction >= 0 && data.FactionOfSite(site.Index) == data.PlayerFaction;
        return PublicOf(towns, site, players);
    }

    /// <summary>
    /// <see cref="PublicOf(IEnumerable{PlayerTown}, PopulationData, TownSite)"/> where the town is also the player's when a human plays its faction.
    /// </summary>
    public static bool PublicOf(World world, PopulationData data, TownSite site)
    {
        int owner = data.FactionOfSite(site.Index);
        bool players = data.PlayerFaction >= 0 && owner == data.PlayerFaction || world.Players.Of(owner) is not null;
        return PublicOf(world.Buildings.Towns, site, players);
    }

    /// <summary>
    /// The public flag of a placed town: its twin's tick when <paramref name="players"/> and it has one, else its <c>is public</c>.
    /// </summary>
    static bool PublicOf(IEnumerable<PlayerTown> towns, TownSite site, bool players) =>
        players && Of(towns, site) is { } twin ? twin.Public : site.Town.IsPublic;

    /// <summary>
    /// Gives every placed town of the player's faction (nest markers and nulls left out) a twin, fitted to it: the town's position, radius and shown
    /// name, its TOWN and instance for the save, and its <c>is public</c> as the tick (the original's town setup sets +0x380 from it); a twin a load
    /// gave back is fitted with the radius and the centre.
    /// </summary>
    public static void Make(World world, PopulationData data)
    {
        if (!world.Player.Exists) return;

        foreach (var site in data.Sites) Fit(world, data, site);
    }

    /// <summary>
    /// The twin of a town that changed hands while the world runs: the last human owner's goes (<see cref="Retire"/>) and a new human owner gets one
    /// (<see cref="Fit"/>).
    /// </summary>
    public static void Follow(World world, PopulationData data, TownSite site)
    {
        if (Of(world.Buildings.Towns, site) is { } twin && twin.Owner != data.FactionOfSite(site.Index)) Retire(world, twin);
        if (!world.Player.Exists) return;

        Fit(world, data, site);
        if (Of(world.Buildings.Towns, site) is { } now) TakeIn(world, data, now);
    }

    /// <summary>
    /// The twin of one town, made when it is a human faction's and has none, with the town's centre and radius. A town of any other faction has its
    /// TOWN's radius again.
    /// </summary>
    static void Fit(World world, PopulationData data, TownSite site)
    {
        if (world.Players.Of(data.FactionOfSite(site.Index)) is not { } owner)
        {
            site.RefitRadius = 0;
            return;
        }

        if (site.Town.Type is TownType.NestMarker or TownType.Null || site.InstanceId.Length == 0) return;

        var twin = Of(world.Buildings.Towns, site);
        if (twin is null)
        {
            twin = world.Buildings.AddTown(site.Position, owner.Index, site.Town.ShownName());
            twin.SaveTemplate = site.Record.Id;
            twin.SaveInstance = site.InstanceId;
            twin.Public = site.Town.IsPublic;
        }

        twin.PlacedRadius = site.Town.Radius;
        twin.Position = site.Position;
        Measure(site, twin);
    }

    /// <summary>
    /// Gives a placed town the radius its twin was refitted to (<see cref="TownRefit"/>), the two being one town (<see cref="TownSite.Radius"/>).
    /// </summary>
    internal static void Measure(TownSite site, PlayerTown twin) => site.RefitRadius = twin.Override > 1 ? twin.Override : 0;

    /// <summary>
    /// The owner's outposts at the town of <paramref name="twin"/>, one a twin left behind (<see cref="Retire"/>) say, become part of it as it
    /// changes hands: those with their centre in the town, or the town's in them. The town is then sized to hold their buildings.
    /// </summary>
    static void TakeIn(World world, PopulationData data, PlayerTown twin)
    {
        bool took = false;
        foreach (var outpost in world.Buildings.Towns.Where(t => !t.Twin && t.Owner == twin.Owner).ToList())
        {
            float reach = MathF.Max(outpost.Radius, twin.Radius);
            if (ConstructionSystem.DistanceXzSquared(outpost.Position, twin.Position) >= reach * reach) continue;

            world.Buildings.MoveTownBuildings(outpost, twin);
            world.Buildings.RemoveTown(outpost);
            took = true;
        }

        if (took) TownRefit.SizeTwin(world, data, twin);
    }

    /// <summary>
    /// A twin stands for its town no more, the town being another's: it goes, or with buildings its owner put up there stays as an ordinary outpost
    /// round them.
    /// </summary>
    static void Retire(World world, PlayerTown twin)
    {
        if (!world.Buildings.All.Any(b => b.Town == twin.Number))
        {
            world.Buildings.RemoveTown(twin);
            return;
        }

        twin.SaveTemplate = null;
        twin.SaveInstance = null;
        twin.SaveHandle = null;
        twin.PlacedRadius = 0;
        twin.Override = 0;
        ConstructionSystem.ReassessTown(world, twin);
    }
}
