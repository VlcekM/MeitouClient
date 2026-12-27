using Meitou.Data.Gameplay;

namespace Meitou.Simulation.Population;

/// <summary>
/// Server admission and operator commands count the same hostile campaigns. Returning squads no longer occupy a slot.
/// </summary>
internal static class RaidOperations
{
    /// <summary>
    /// Only hostile campaigns against a player faction consume raid capacity.
    /// </summary>
    internal static bool IsRaid(World world, PopulationSystem population, CampaignData? campaign, int enemy) =>
        campaign is { IsHostile: true } && enemy >= 0 && population.Data.IsPlayerFaction(world, enemy);

    /// <summary>
    /// Count live assaults and forces still approaching, across every NPC faction.
    /// </summary>
    internal static int Count(World world, PopulationSystem population)
    {
        int count = 0;
        foreach (var war in population.Wars)
        {
            foreach (var active in war.Actives)
                if (active.Phase != 2 && IsRaid(world, population, population.CampaignOf(active.CampaignId), active.Enemy))
                    count++;
        }

        return count;
    }

    /// <summary>
    /// Both territorial rolls and queued starts check immediately before gathering any squads.
    /// </summary>
    internal static bool Full(World world, PopulationSystem population, CampaignData campaign, int enemy) =>
        world.Settings.Server is { } server && IsRaid(world, population, campaign, enemy) && Count(world, population) >= server.RaidBudget;

    /// <summary>
    /// Campaign numbers are unique within the issuing faction. Requests use a separate sequence.
    /// </summary>
    internal static string Key(PopulationSystem population, WarManager war, int number, bool queued) =>
        $"{(queued ? "q" : "a")}:{population.Data.FactionRecord(war.Faction).Id}:{number}";

    /// <summary>
    /// Withdraw a raid without firing victory, defeat or retry scripts. Ordinary visits and allied defenders remain untouched.
    /// </summary>
    internal static (int Recalled, int Removed) Cancel(World world, PopulationSystem population, string key)
    {
        int recalled = 0, removed = 0;
        foreach (var war in population.Wars)
        {
            foreach (var active in war.Actives)
            {
                if (active.Phase == 2 || key != "all" && key != Key(population, war, active.Id, false)) continue;

                var campaign = population.CampaignOf(active.CampaignId);
                if (campaign is null || !IsRaid(world, population, campaign, active.Enemy)) continue;

                PopulationSystem.EndRaid(world, campaign, active, world.GameHours, RaidOutcome.Retreated);
                recalled++;
            }

            for (int i = war.Requests.Count - 1; i >= 0; i--)
            {
                var request = war.Requests[i];
                if (key != "all" && key != Key(population, war, request.RequestId, true)) continue;
                if (!IsRaid(world, population, population.CampaignOf(request.CampaignId), request.Enemy)) continue;

                war.Requests.RemoveAt(i);
                removed++;
            }
        }

        return (recalled, removed);
    }
}
