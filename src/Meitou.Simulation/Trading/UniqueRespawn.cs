using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Economy;
using Meitou.Data.World;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Trading;

/// <summary>
/// The server's unique respawn (<c>--unique-respawn</c>, <see cref="World.UniqueRespawnHours"/>; Meitou, not in the original, where a town's
/// artifacts and a home's special items are given out once; docs/simulation.md "Unique respawn"): the unique items a town's containers should
/// hold and do not are put back that many game hours after one was first found missing.
/// <list type="bullet">
/// <item>What a town should hold: the artifacts a new game gives it (<see cref="PopulationSystem.GivenArtifacts"/>), and the special items of
/// the template each of its buildings carries (<see cref="ShopFiller.Specials"/>). What it holds: the unique items in the stock containers of
/// its buildings that no human faction owns. Units are counted by kind (<see cref="ItemKind"/>) over the whole town, so one moved to another of
/// its containers is not missing.</item>
/// <item>The clock is the town's (<see cref="SitePools.UniquesSince"/>, saved): it starts at the look that first finds a unit missing and ends
/// when none is. Once the option's hours old the missing units are made and put back, an artifact as the distribution places one
/// (<see cref="PopulationSystem.PutBackArtifact"/>), a special item into its home's containers; nothing is cleared.</item>
/// <item>A town is looked at only while it is loaded with every stock container registered and no trade open on one of its shops, and nothing
/// is put back while a player character is in or on one of its buildings or has one of its containers open.</item>
/// </list>
/// One town a trade check, in turn. Serial.
/// </summary>
internal sealed class UniqueRespawn(TradeSystem trade, PopulationData data)
{
    /// <summary>
    /// A town building with stock containers no human faction owns, and the special items its template gives it.
    /// </summary>
    sealed record Home(TownBuilding Building, List<StockBox> Boxes, List<ItemInstance> Specials);

    /// <summary>
    /// A unit that is missing: an artifact entry's, or (<paramref name="Home"/> set) a home's special item of <paramref name="Units"/> units.
    /// </summary>
    readonly record struct Lost(ArtifactStack Artifact, Home? Home, string Record, int Units);

    /// <summary>
    /// The trade checks made, which picks the town looked at.
    /// </summary>
    int _turn;

    /// <summary>
    /// Looks at one town: its clock runs while unique items are missing and, once the option's hours old, they are put back.
    /// </summary>
    internal void Step(World world)
    {
        double hours = world.UniqueRespawnHours;
        if (hours <= 0 || data.Sites.Count == 0 || world.SystemOf<PopulationSystem>() is not { } population) return;

        var site = data.Sites[_turn++ % data.Sites.Count];
        if (population.StatusOf(site.Index) != SiteStatus.Loaded || population.PoolsOf(site.Index) is not { } pools) return;
        if (HomesOf(world, site) is not { } homes) return;

        var missing = Missing(world, population, site, homes);
        if (missing.Count == 0) pools.UniquesSince = -1;
        else if (pools.UniquesSince < 0) pools.UniquesSince = world.GameHours;
        else if (world.GameHours - pools.UniquesSince >= hours && PutBack(world, population, site, homes, missing)) pools.UniquesSince = -1;
    }

    /// <summary>
    /// Restores missing town artifacts and <paramref name="home"/>'s missing special items immediately after a boss respawns and its home's
    /// chests were cleared (skips any building a player is inside or has open).
    /// </summary>
    internal void RestoreForBoss(World world, int siteIndex, TownBuilding home)
    {
        if (siteIndex < 0 || siteIndex >= data.Sites.Count || world.SystemOf<PopulationSystem>() is not { } population) return;

        var site = data.Sites[siteIndex];
        if (population.StatusOf(site.Index) != SiteStatus.Loaded || HomesOf(world, site) is not { } homes) return;

        var missing = Missing(world, population, site, homes);
        if (missing.Count == 0) return;

        ulong key = Rng.Mix(Rng.StableHash(site.InstanceId) ^ (ulong)(long)world.GameHours ^ (ulong)world.Tick);
        var rng = new RandomStream(world.Seed, key, RngPurpose.Trade);
        for (int i = 0; i < missing.Count; i++)
        {
            var lost = missing[i];
            if (lost.Home is null)
                population.PutBackArtifact(world, site.Index, lost.Artifact, Rng.Mix(key ^ (ulong)i), b => trade.PlayerAt(world, b));
            else if (lost.Home.Building.Key == home.Key)
                PutBackSpecial(world, lost, ref rng);
        }
    }

    /// <summary>
    /// The town's buildings that hold its unique items; null when the town cannot be judged now: a stock container of it is not registered, or a
    /// trade is open on one of its building shops (its window holds the goods meanwhile).
    /// </summary>
    List<Home>? HomesOf(World world, TownSite site)
    {
        var homes = new List<Home>();
        foreach (var b in site.Buildings)
        {
            var boxes = trade.StockBoxes(world, b, out bool all);
            if (!all) return null;
            if (boxes.Count == 0 || boxes[0].Fixture is not { } first || trade.PlayersFaction(world, first.Owner)) continue;
            if (world.Fixtures.IsEmptied(b.Key) || world.Fixtures.IsDestroyed(b)) continue;

            var specials = ShopFiller.Specials(world.Fixtures.HomeTemplate(data, site.Index, b), data.Db, trade.Market(world));
            homes.Add(new Home(b, boxes, specials));
        }

        bool trading = world.Squads.All.Any(s => s.Shop is { Building: { } key, View.Live: true } && homes.Exists(h => h.Building.Key == key));
        return trading ? null : homes;
    }

    /// <summary>
    /// The units the town should hold and does not: each kind's units in its containers are set against the homes' special items first, then
    /// against its artifacts, the lowest level first (so a kind short of units gets its lesser ones back).
    /// </summary>
    List<Lost> Missing(World world, PopulationSystem population, TownSite site, List<Home> homes)
    {
        var held = Held(homes);
        var missing = new List<Lost>();

        foreach (var home in homes)
        {
            foreach (var special in home.Specials)
            {
                int gone = special.Quantity - Take(held, ItemKind.Of(special), special.Quantity);
                if (gone > 0) missing.Add(new Lost(default, home, special.Record, gone));
            }
        }

        foreach (var s in population.GivenArtifacts(world, site.Index).OrderBy(static s => s.Level))
        {
            int gone = s.Units - Take(held, KindOf(s), s.Units);
            for (int u = 0; u < gone; u++) missing.Add(new Lost(s, null, s.Item, 1));
        }

        return missing;
    }

    /// <summary>
    /// The unique units in the homes' containers, by kind.
    /// </summary>
    static Dictionary<ItemKind, int> Held(List<Home> homes)
    {
        var held = new Dictionary<ItemKind, int>();
        foreach (var item in homes.SelectMany(static h => h.Boxes).SelectMany(static b => b.Grid.Items))
        {
            if (!item.Unique) continue;

            var kind = ItemKind.Of(item);
            held[kind] = held.GetValueOrDefault(kind) + item.Quantity;
        }

        return held;
    }

    /// <summary>
    /// The kind of an artifact entry's units.
    /// </summary>
    ItemKind KindOf(ArtifactStack s) => ItemKind.Of(s.Item, data.Db.Find(s.Item)?.Type == FcsRecordType.Weapon, s.Part1, s.Part2);

    /// <summary>
    /// Takes up to <paramref name="units"/> of a kind out of the tally; returns how many it had.
    /// </summary>
    static int Take(Dictionary<ItemKind, int> held, ItemKind kind, int units)
    {
        int had = Math.Min(held.GetValueOrDefault(kind), units);
        if (had > 0) held[kind] -= had;

        return had;
    }

    /// <summary>
    /// Puts the missing units back; false, nothing done, while a player is at one of the town's buildings. An artifact goes where the
    /// distribution would put one; a special item into its home's containers, a shuffled one first, which are then locked as a fill locks them.
    /// A unit that fits nowhere is not made, and is found missing again at the town's next look.
    /// </summary>
    bool PutBack(World world, PopulationSystem population, TownSite site, List<Home> homes, List<Lost> missing)
    {
        if (homes.Exists(h => trade.PlayerAt(world, h.Building.Key))) return false;

        ulong key = Rng.Mix(Rng.StableHash(site.InstanceId) ^ (ulong)(long)world.GameHours);
        var rng = new RandomStream(world.Seed, key, RngPurpose.Trade);

        for (int i = 0; i < missing.Count; i++)
        {
            var lost = missing[i];
            if (lost.Home is null) population.PutBackArtifact(world, site.Index, lost.Artifact, Rng.Mix(key ^ (ulong)i));
            else PutBackSpecial(world, lost, ref rng);
        }

        return true;
    }

    /// <summary>
    /// Makes a home's missing special item, unique as a fill makes it, and places it in the home's containers.
    /// </summary>
    void PutBackSpecial(World world, Lost lost, ref RandomStream rng)
    {
        if (trade.Market(world).Items.Create(lost.Record, lost.Units) is not { } item) return;

        item.Unique = true;
        HomeStock.PlaceShuffled(lost.Home!.Boxes, item, ref rng);
        TradeSystem.LockFilled(lost.Home.Boxes);
    }
}
