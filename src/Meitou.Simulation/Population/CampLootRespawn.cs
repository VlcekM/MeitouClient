using System.Numerics;
using Meitou.Data.Save;
using Meitou.Simulation.Items;

namespace Meitou.Simulation.Population;

/// <summary>
/// The server's loot respawn for camps (<c>--loot-respawn</c>, <see cref="World.LootRespawnHours"/>; Meitou, not in the original, where a nest
/// lays its <c>debris</c> items and <c>loot spawn</c> rolls once; docs/simulation.md "Loot respawn"): the items a standing camp laid that are
/// gone are laid again that many game hours after one was first found missing.
/// <list type="bullet">
/// <item>A camp's items are the ground items it laid (<see cref="GroundItem.Camp"/>); a loaded save's, read with a <c>persist</c> handle and lying
/// where the camp lays one, are its again (<see cref="Adopt"/>).</item>
/// <item>The clock is the site's (<see cref="SitePools.LootSince"/>, saved): it starts at the check that first finds fewer items than the camp
/// lays and ends when they are all there again. It waits while the camp does not stand (an unloaded nest).</item>
/// <item>Due: each place with none of the camp's items at it gets a new one, as many as are missing, rolled apart from the first lay.</item>
/// </list>
/// One camp a roam check, in turn. Serial.
/// </summary>
internal sealed class CampLootRespawn(PopulationSystem population)
{
    /// <summary>
    /// How near (X/Z) one of the camp's items lies to a place for it to be that place's (as a loose-item slot takes a saved item within 2).
    /// </summary>
    const float Near = 2;

    /// <summary>
    /// The roam checks made, which picks the camp looked at.
    /// </summary>
    int _turn;

    /// <summary>
    /// Looks at one standing camp that lays items: its clock runs while items are missing and, once the option's hours old, they are laid again.
    /// </summary>
    internal void Step(World world)
    {
        double hours = world.LootRespawnHours;
        if (hours <= 0) return;

        var camps = world.NestBuildings.Laying();
        if (camps.Count == 0) return;

        int camp = camps[_turn++ % camps.Count];
        if (population.CampPools(camp) is not { } pools || world.NestBuildings.LootOf(camp) is not { } loot) return;

        Adopt(world, camp, loot.Drops);
        var missing = Missing(world, camp, loot.Drops);
        if (missing.Count == 0) pools.LootSince = -1;
        else if (pools.LootSince < 0) pools.LootSince = world.GameHours;
        else if (world.GameHours - pools.LootSince >= hours) Lay(world, camp, missing, loot.Owner, loot.Centre, pools);
    }

    /// <summary>
    /// Lays the missing items and ends the clock; the hour salts the rolls, so a later lay does not repeat an earlier one's.
    /// </summary>
    void Lay(World world, int camp, List<NestDrop> missing, int owner, Vector2 centre, SitePools pools)
    {
        int site = camp >= 0 ? -1 : -1 - camp;
        population.LayItems(world, camp, missing, owner, centre, site, Rng.Mix((ulong)(long)world.GameHours));
        pools.LootSince = -1;
    }

    /// <summary>
    /// A loaded save's items the camp laid in an earlier session take its mark again: one read with a <c>persist</c> handle, of no camp yet, lying
    /// at one of the camp's places (<see cref="At"/>).
    /// </summary>
    static void Adopt(World world, int camp, IReadOnlyList<NestDrop> drops)
    {
        List<int>? mine = null;
        foreach (var g in world.GroundItems.All)
        {
            if (g.Camp is not null || g.Item.Saved is not { } saved || Hand.Read(saved, "persist").IsNull) continue;
            if (drops.Any(d => At(d, g))) (mine ??= []).Add(g.Id);
        }

        foreach (int id in mine ?? []) world.GroundItems.ClaimCamp(id, camp);
    }

    /// <summary>
    /// The camp round <paramref name="home"/> (<see cref="TownCamps.Centre"/>: at the town's centre) is about to be cleared: the items lying where
    /// it laid them are camp <paramref name="camp"/>'s no more, so that they do not stand in for what its other homes miss.
    /// </summary>
    internal static void Release(World world, int camp, string home)
    {
        if (world.NestBuildings.LootOf(camp) is not { } loot) return;

        var drops = loot.Drops.Where(d => (d.Home ?? TownCamps.Centre) == home).ToList();
        if (drops.Count == 0) return;

        var lying = world.GroundItems.All.Where(g => g.Camp == camp && drops.Exists(d => At(d, g))).Select(g => g.Id).ToList();
        foreach (int id in lying) world.GroundItems.ReleaseCamp(id);
    }

    /// <summary>
    /// The places to lay at again: as many as the camp has fewer items than it lays, taken in layout order from the places with none of its items
    /// at them (an item moved off its place still counts for the camp, so nothing is laid twice).
    /// </summary>
    static List<NestDrop> Missing(World world, int camp, IReadOnlyList<NestDrop> drops)
    {
        var own = world.GroundItems.All.Where(g => g.Camp == camp).ToList();
        int gone = drops.Count - own.Count;
        if (gone <= 0) return [];

        return [.. drops.Where(d => !own.Exists(g => At(d, g))).Take(gone)];
    }

    /// <summary>
    /// Whether an item lies at a camp's place: within <see cref="Near"/> of it in X/Z, and for a <c>debris</c> item of its record (a
    /// <c>loot spawn</c> roll's can be any of its list's).
    /// </summary>
    static bool At(NestDrop drop, GroundItem g)
    {
        if (!drop.List && g.Item.Record != drop.Record) return false;

        float dx = g.Position.X - drop.Position.X;
        float dz = g.Position.Z - drop.Position.Z;
        return dx * dx + dz * dz <= Near * Near;
    }
}
