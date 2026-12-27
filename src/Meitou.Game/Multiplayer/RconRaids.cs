using Meitou.Simulation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Raid administration shared by the server consoles.
/// </summary>
internal static class RconRaids
{
    /// <summary>
    /// Read between ticks and use an operator step for commands needing live character state.
    /// </summary>
    internal static string Run(World world, string cmd, List<string> args)
    {
        if (world.SystemOf<PopulationSystem>() is not { } population) return "error: no population system";

        population.EnsureWars(world);
        if (cmd == "raids" && args.Count == 0) return ListRaids(world, population);
        if (cmd == "raidcatalog") return Catalog(world, population, string.Join(' ', args));

        string result = "";
        world.RunOperatorStep(() =>
        {
            result = cmd switch
            {
                "raidcancel" when args.Count == 1 => Cancel(world, population, args[0]),
                "raidcleanup" when args is [] or ["--dry-run"] => Cleanup(world, population, args.Count != 0),
                "raidqueue" when args.Count is 3 or 4 => Queue(world, population, args),
                _ => Usage(cmd),
            };
        });

        return result;
    }

    /// <summary>
    /// Use the same syntax as help.
    /// </summary>
    static string Usage(string cmd) => $"usage: {Array.Find(RconWorldEdits.HelpEntries, entry => entry.Name == cmd).Usage}";

    /// <summary>
    /// Show ids from the actual war managers, including campaigns learned in play.
    /// </summary>
    static string Catalog(World world, PopulationSystem population, string filter)
    {
        var lines = new List<string>();
        foreach (var war in population.Wars)
        {
            if (population.Data.IsPlayerFaction(world, war.Faction)) continue;

            var faction = population.Data.FactionRecord(war.Faction);
            foreach (var known in war.Known)
            {
                if (population.CampaignOf(known.Id) is not { IsHostile: true } campaign) continue;

                string row = $"{faction.Id} {campaign.Id}  {faction.Name} / {campaign.Name}";
                if (row.Contains(filter, StringComparison.OrdinalIgnoreCase)) lines.Add(row);
            }
        }

        return lines.Count == 0 ? "no matching raids" : string.Join('\n', lines);
    }

    /// <summary>
    /// Show the same town numbers as towns, even for requests still waiting for a slot.
    /// </summary>
    static string ListRaids(World world, PopulationSystem population)
    {
        var towns = TownReport.Entries(world, population.Data)
            .Where(t => t.Outpost is not null)
            .ToDictionary(t => t.Outpost!.Number);
        var lines = new List<string>();
        int queued = 0, returning = 0;
        foreach (var war in population.Wars)
        {
            foreach (var active in war.Actives)
            {
                if (!RaidOperations.IsRaid(world, population, population.CampaignOf(active.CampaignId), active.Enemy)) continue;

                string phase = active.Phase switch { 0 => "marching", 1 => "assault", _ => "returning" };
                if (active.Phase == 2) returning++;

                string key = RaidOperations.Key(population, war, active.Id, false);
                lines.Add($"{key} {phase} {active.CampaignId} {Target(active.Target, active.Enemy)} squads={active.Platoons.Count}");
            }

            foreach (var request in war.Requests)
            {
                if (!RaidOperations.IsRaid(world, population, population.CampaignOf(request.CampaignId), request.Enemy)) continue;

                queued++;
                string key = RaidOperations.Key(population, war, request.RequestId, true);
                double hours = Math.Max(0, request.Due - world.GameHours);
                lines.Add($"{key} queued {request.CampaignId} {Target(request.Target, request.Enemy)} due={hours:F1}h");
            }
        }

        int activeCount = RaidOperations.Count(world, population);
        lines.Insert(0, $"active={activeCount}/{world.Settings.Server?.RaidBudget} returning={returning} queued={queued}");
        return string.Join('\n', lines);

        string Target(CampaignTown target, int enemy)
        {
            string owner = RconWorldEdits.FactionName(world, population.Data, enemy);
            return towns.TryGetValue(target.PlayerTown, out var town) ? $"{owner} #{town.Number} {town.Name}" : $"{owner} site={target.Site}";
        }
    }

    /// <summary>
    /// Require exact ids and a numbered player outpost so a partial match cannot attack the wrong clan.
    /// </summary>
    static string Queue(World world, PopulationSystem population, List<string> args)
    {
        float hours = 0;
        if (!int.TryParse(args[2], out _) || args.Count == 4 && (!RconTargets.Number(args[3], out hours) || hours < 0))
            return Usage("raidqueue");

        int faction = population.Data.FactionIndex(args[0]);
        if (population.WarOf(faction) is not { } war || population.Data.IsPlayerFaction(world, faction)
            || !war.Known.Any(k => k.Id == args[1]) || population.CampaignOf(args[1]) is not { IsHostile: true } campaign)
            return "error: use a faction and campaign pair from raidcatalog";

        if (TownReport.Find(world, population.Data, args[2], out _)?.Outpost is not { Twin: false } town)
            return "error: select an outpost number from towns";

        var request = population.QueueRaid(world, war, campaign, CampaignTown.OfPlayer(town.Number), hours);
        if (request is null) return "error: duplicate raid, no home, protected target or unmet campaign conditions";

        return $"queued {RaidOperations.Key(population, war, request.RequestId, true)} due in {request.Due - world.GameHours:F1}h";
    }

    /// <summary>
    /// Cancel only the selected raid unless all was explicit.
    /// </summary>
    static string Cancel(World world, PopulationSystem population, string key)
    {
        var (recalled, removed) = RaidOperations.Cancel(world, population, key);
        if (recalled + removed == 0 && key != "all") return "error: no matching active or queued raid";

        return $"recalled={recalled} dequeued={removed}";
    }

    /// <summary>
    /// Count squads so operators can see how much cleanup was deferred.
    /// </summary>
    static string Cleanup(World world, PopulationSystem population, bool preview)
    {
        var (eligible, deferred) = population.CleanupRaids(world, preview);
        return $"{(preview ? "eligible" : "removed")}={eligible} deferred={deferred}";
    }
}
