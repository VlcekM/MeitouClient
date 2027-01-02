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
    /// opens the panel); negative: none, so no running campaign is listed. In a world of several human factions (clans) a queued campaign aimed at
    /// another of them is left out, and a faction with nothing listed has no heading (engine rule: the original has one player, so all of its
    /// campaigns against a human aim at that player).
    /// </summary>
    public List<FactionInfoLine> UpcomingEvents(World world, Func<int, string?> factionName, int player)
    {
        var lines = new List<FactionInfoLine>();
        bool clans = world.Players.Factions.Count > 1;
        foreach (var war in Wars)
        {
            if (war.Actives.Count == 0 && war.Requests.Count == 0) continue;

            int heading = lines.Count;
            string? name = factionName(war.Faction);
            AddRunningEvents(world, factionName, player, war, lines);
            AddQueuedEvents(world, player, clans, war, lines);

            // Keep the name callbacks in order, but format a heading only for a war this seat sees.
            if (!clans || lines.Count > heading) lines.Insert(heading, new(FactionInfoKind.Heading, "-" + name + "-"));
        }

        return lines;
    }

    /// <summary>
    /// The running campaigns of <paramref name="war"/> against <paramref name="player"/> that are not ending: name, target and a spacer each.
    /// </summary>
    void AddRunningEvents(World world, Func<int, string?> factionName, int player, WarManager war, List<FactionInfoLine> lines)
    {
        foreach (var inst in war.Actives)
        {
            // Phase 2 is Meitou's ending phase (the original's RETREATING and VICTORY are left out).
            if (inst.Phase == 2 || player < 0 || inst.Enemy != player) continue;

            lines.Add(new(FactionInfoKind.Name, CampaignOf(inst.CampaignId) is { } running ? Shown(running) : inst.CampaignId));
            string where = Exists(world, inst.Target) ? ShownNameOf(world, inst.Target) : "???";
            lines.Add(new(FactionInfoKind.Detail, "Target:", (factionName(inst.Enemy) ?? "") + "- " + where));
            lines.Add(new(FactionInfoKind.Spacer, ""));
        }
    }

    /// <summary>
    /// The queued campaigns of <paramref name="war"/> with the time until each starts; with <paramref name="clans"/> not those aimed at a human
    /// faction other than <paramref name="player"/>. The value names the target town for the interface's own outpost panel (#4916); the Faction
    /// tab prints the time alone, as the original does. A local raid's label names its target already.
    /// </summary>
    void AddQueuedEvents(World world, int player, bool clans, WarManager war, List<FactionInfoLine> lines)
    {
        foreach (var request in war.Requests)
        {
            if (clans && request.Enemy != player && _data.IsPlayerFaction(world, request.Enemy)) continue;

            var queued = CampaignOf(request.CampaignId);
            string name = queued is null ? request.CampaignId : Shown(queued);
            string target = Exists(world, request.Target) ? ShownNameOf(world, request.Target) : "";
            if (queued is not null && LocalRaid(world, queued, request.Target))
            {
                name = Loc.Tr("{1} ({2})", target, name);
                target = "";
            }

            lines.Add(new(FactionInfoKind.Queued, name, target, request.Due - world.GameHours));
        }
    }
}
