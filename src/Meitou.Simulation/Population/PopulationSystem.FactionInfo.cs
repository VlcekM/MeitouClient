namespace Meitou.Simulation.Population;

/// <summary>
/// The population's faction information for the UI: the upcoming events of the factions' campaigns.
/// </summary>
public sealed partial class PopulationSystem
{
    /// <summary>
    /// Upcoming Events (<c>FUN_1407f2ef0</c> per faction's <c>FactionWarMgr</c>, <c>FUN_1407ac9c0</c>): for a faction with running or queued
    /// campaigns a "-{name}-" heading; per running campaign against the player's faction that is not ending, its name, "Target:" with the target's
    /// faction and name (??? when gone) and a spacer; per queued one (no player filter) its display name and the time until it starts. Both name a
    /// campaign by its <c>display name</c> (the running one by CampaignInstance slot 8, <c>FUN_1409d4af0</c>), not its record name.
    /// </summary>
    public List<FactionInfoLine> UpcomingEvents(World world, Func<int, string?> factionName) =>
        UpcomingEvents(world, factionName, _data.PlayerFactionOf(world));

    /// <summary>
    /// <see cref="UpcomingEvents(World, Func{int, string?})"/> for the human faction <paramref name="player"/> (the player's faction of the seat that
    /// opens the panel); negative: none, so no running campaign is listed.
    /// </summary>
    public List<FactionInfoLine> UpcomingEvents(World world, Func<int, string?> factionName, int player)
    {
        var lines = new List<FactionInfoLine>();
        foreach (var war in Wars)
        {
            if (war.Actives.Count == 0 && war.Requests.Count == 0) continue;

            lines.Add(new(FactionInfoKind.Heading, "-" + (factionName(war.Faction) ?? "") + "-"));
            foreach (var inst in war.Actives)
            {
                // Phase 2 is Meitou's ending phase (the original's RETREATING and VICTORY are left out).
                if (inst.Phase == 2 || player < 0 || inst.Enemy != player) continue;

                lines.Add(new(FactionInfoKind.Name, CampaignOf(inst.CampaignId) is { } running ? Shown(running) : inst.CampaignId));
                string where = Exists(world, inst.Target) ? ShownNameOf(world, inst.Target) : "???";
                lines.Add(new(FactionInfoKind.Detail, "Target:", (factionName(inst.Enemy) ?? "") + "- " + where));
                lines.Add(new(FactionInfoKind.Spacer, ""));
            }

            foreach (var request in war.Requests)
            {
                lines.Add(new(FactionInfoKind.Queued, CampaignOf(request.CampaignId) is { } queued ? Shown(queued) : request.CampaignId, "",
                    request.Due - world.GameHours));
            }
        }

        return lines;
    }
}
