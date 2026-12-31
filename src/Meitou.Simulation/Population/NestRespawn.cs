using System.Numerics;

namespace Meitou.Simulation.Population;

/// <summary>
/// The server's nest respawn (<c>--nest-respawn</c>, <see cref="World.NestRespawnHours"/>; Meitou, not in the original, where a wiped-out nest
/// never stands again and a load makes another elsewhere; docs/simulation.md "Nest respawn"): a nest wiped out for that many game hours stands
/// again as a new nest does.
/// <list type="bullet">
/// <item>Its clock is its pools' (<see cref="SitePools.WipedSince"/>, saved): it starts at the roam check that first finds the nest wiped out
/// (<c>tod</c> restarts with each load, so it cannot time the wait) and ends when the nest stands again.</item>
/// <item>Once due the nest is wiped out no more and its roaming pool is a new nest's (<see cref="PopulationSettings.NestShare"/> of its desired
/// max), so its next load, or its next turn while loaded, makes its squads again under the nest's own rules: none with a player character within
/// <see cref="PopulationSystem.NestGuardRadius"/>.</item>
/// <item>It waits while a player's outpost reaches the nest (<see cref="Ready"/>), and never comes for a nest whose new pool holds no one.</item>
/// </list>
/// Runs on the population's roam check, serial.
/// </summary>
internal sealed class NestRespawn(PopulationSystem population, PopulationData data, PopulationSettings settings)
{
    /// <summary>
    /// Each wiped-out nest's clock, in wild site order: it starts at this check and, once the option's hours old, the nest stands again
    /// (<see cref="Revive"/>) unless something holds it (<see cref="Ready"/>).
    /// </summary>
    internal void Step(World world)
    {
        double hours = world.NestRespawnHours;
        if (hours <= 0) return;

        var sites = population.WildSites;
        for (int i = 0; i < sites.Count; i++)
        {
            if (sites[i].Kind != WildKind.Nest || population.NestPoolsOf(i) is not { Ded: true } pools) continue;

            if (pools.WipedSince < 0) pools.WipedSince = world.GameHours;
            else if (world.GameHours - pools.WipedSince >= hours && Ready(world, sites[i], pools))
            {
                Revive(sites[i], pools);
            }
        }
    }

    /// <summary>
    /// Whether a due nest may stand again: it has squads to make, its new pool holds at least one member (one that holds none is found wiped out
    /// again at its first turn), and no outpost of a player's faction reaches it (the outpost's radius and the nest's <c>size radius</c> from
    /// centre to centre), so no squad is made among a player's buildings.
    /// </summary>
    bool Ready(World world, WildSite site, SitePools pools)
    {
        if (site.Nest is not { RoamingSquads.Count: > 0 } || NewPool(pools) < 1) return false;
        if (world.Settings.Server?.RelocateNests == true && population.CanRelocate(site))
            return population.TryRelocate(world, site, this);

        return population.WildCentreOf(site.Index) is not { } centre || Free(world, site, centre);
    }

    /// <summary>
    /// Whether a nest at this centre would clear every player outpost.
    /// </summary>
    internal bool Free(World world, WildSite site, Vector2 centre)
    {
        var nest = site.Nest!;

        foreach (var town in world.Buildings.Towns)
        {
            if (!data.IsPlayerFaction(world, town.Owner)) continue;

            float reach = town.Radius + nest.SizeRadius;
            if (Vector2.DistanceSquared(centre, new Vector2(town.Position.X, town.Position.Z)) <= reach * reach) return false;
        }

        return true;
    }

    /// <summary>
    /// The nest stands again: wiped out no more, its clock ended, its roaming pool a new nest's.
    /// </summary>
    void Revive(WildSite site, SitePools pools)
    {
        pools.Ded = false;
        pools.WipedSince = -1;
        pools.Roaming.Current = NewPool(pools);
        population.Log($"{site.Nest!.Name} (wild site {site.Index}) stands again");
    }

    /// <summary>
    /// The roaming pool a new nest of this size starts with.
    /// </summary>
    float NewPool(SitePools pools) => settings.NestShare * pools.Roaming.Desired;
}
