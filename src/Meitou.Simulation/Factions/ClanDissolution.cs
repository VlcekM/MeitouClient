using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Factions;

/// <summary>
/// Dissolves the clans nobody is left in (docs/simulation.md "Dissolved clans", <b>Engine</b>): a clan with no living character, no seat and no
/// player bound to it. It keeps its place in the relation table and the roster, so its corpses, buildings and saves still name it, marked
/// <see cref="PlayerFaction.Dissolved"/>: it leaves the human faction lists, its names are free again, its treaties, invitations and offers end and
/// the buildings it built are ruined. What it owned is abandoned for any other human faction to claim (<see cref="Construction.PropertyTransfers"/>).
/// Inputs phase.
/// </summary>
static class ClanDissolution
{
    #region Sweep

    /// <summary>
    /// How often the clans are looked at, in ticks (a game second at the default 30 ticks a second).
    /// </summary>
    const int CheckTicks = 30;

    /// <summary>
    /// Once every <see cref="CheckTicks"/>, in a game of several human factions: notes the factions nobody is left in
    /// (<see cref="PlayerFaction.NobodyLeft"/>) and dissolves those of them no player plays.
    /// </summary>
    internal static void Step(World world, PopulationData data)
    {
        var players = world.Players;
        if (world.Tick % CheckTicks != 0 || players.Factions.Count < 2) return;

        var peopled = Peopled(world.Characters);
        foreach (var faction in players.Factions) faction.NobodyLeft = faction.Exists && !peopled.Contains(faction.Index);

        foreach (var clan in Unplayed(world, data.Relations))
        {
            if (clan.NobodyLeft) Dissolve(world, data, clan);
        }
    }

    /// <summary>
    /// The clans not dissolved yet that no seat plays (present or away) and no player id is bound to; never the first human faction.
    /// </summary>
    static List<PlayerFaction> Unplayed(World world, FactionRelations relations)
    {
        var players = world.Players;
        var clans = new List<PlayerFaction>();
        foreach (var faction in players.Factions)
        {
            if (faction == players.Factions[0] || faction.Dissolved || !relations.IsClan(faction.Index)) continue;
            if (players.Seats.Any(seat => !seat.Retired && seat.Faction == faction) || players.Bindings.Any(b => b.Faction == faction)) continue;

            clans.Add(faction);
        }

        return clans;
    }

    /// <summary>
    /// The indexes of the factions a living player character of is in the table: in the world, out cold, captured, or suspended for the tick (a
    /// frozen or held clan's, <see cref="OfflineProtection"/>).
    /// </summary>
    static HashSet<int> Peopled(CharacterTable table)
    {
        var factions = new HashSet<int>();
        foreach (int i in table.Slots(ColdColumn.Player))
        {
            if (table.IsKept(i) && table.Cold(i) is { IsPlayer: true, DiedTick: < 0 } cold) factions.Add(cold.Faction);
        }

        return factions;
    }

    #endregion

    #region Dissolving

    /// <summary>
    /// Dissolves <paramref name="clan"/>: marks it, ends its dealings, drops its squads without members, ruins what it built and tells the
    /// players. Also a restart's end of the clan its player left alone (<see cref="SessionCommands"/>).
    /// </summary>
    internal static void Dissolve(World world, PopulationData data, PlayerFaction clan)
    {
        string name = ClanMembership.FactionLabel(data, clan);
        int ruined = DissolveCore(world, data, clan);

        world.PostAll(Loc.Tr("The faction {1} is no more. What it owned lies abandoned for anyone to claim.", name));
        world.Events.Line(world, "relations", $"{name} ({clan.Index}) dissolved: nobody is left in it; {ruined} building(s) ruined");
    }

    /// <summary>
    /// Dissolves <paramref name="clan"/> without posting a world announcement (used when a player abandons character creation before entering the
    /// world).
    /// </summary>
    internal static void DissolveSilently(World world, PopulationData data, PlayerFaction clan) => DissolveCore(world, data, clan);

    /// <summary>
    /// Shared dissolution steps: marks <paramref name="clan"/>, clears its dealings, known-faction references, empty squads, leases, inn rentals,
    /// market deeds and squad memory entries, and ruins what it built.
    /// </summary>
    static int DissolveCore(World world, PopulationData data, PlayerFaction clan)
    {
        if (world.Economy is { } economy)
        {
            long left = Math.Max(0, clan.Money);
            foreach (var squad in world.Squads.All)
                if (squad.Faction == clan.Index && squad.OwnPurse && squad.Money > 0) left += squad.Money;

            if (left > 0)
                economy.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.DissolvedExit,
                    Trading.EconomySource.DissolvedExit, left, clan.Index, -1));
        }

        clan.Dissolved = true;
        EndDealings(world, data.Relations, clan.Index);
        PruneKnown(world, clan.Index);
        RemoveEmptySquads(world, clan);
        world.Players.Leases.Dissolving(world, data, clan.Index);
        world.Players.InnRentals.Dissolving(world, clan.Index);
        world.Players.Reclaims.Dissolving(data, clan.Index);
        world.SystemOf<Dialogue.DialogueSystem>()?.Memory.DropFaction(clan.Ordinal);
        world.Projects.ClanDissolved(data, clan);
        return RuinBuildings(world, clan.Index);
    }

    /// <summary>
    /// Removes <paramref name="faction"/> from every surviving human faction's met-factions set so dissolved clans do not linger in saves.
    /// </summary>
    static void PruneKnown(World world, int faction)
    {
        foreach (var other in world.Players.Factions)
        {
            if (!other.KnownFactions.Contains(faction)) continue;

            var known = new HashSet<int>(other.KnownFactions);
            known.Remove(faction);
            other.KnownFactions = known;
        }
    }

    /// <summary>
    /// Ends the treaties, peace and war offers, property offers and invitations that name faction <paramref name="faction"/>.
    /// </summary>
    static void EndDealings(World world, FactionRelations relations, int faction)
    {
        foreach (var (a, b) in relations.Treaties.Keys.Where(pair => pair.Item1 == faction || pair.Item2 == faction).ToList())
            relations.SetTreaty(a, b, FactionTreaty.Neutral);

        var players = world.Players;
        foreach (var offer in players.Peace.Involving(faction)) players.Peace.RemoveBetween(offer.From, offer.To);
        foreach (var offer in players.Offers.Involving(faction)) players.Offers.Remove(offer.Id);
        players.Invites.RemoveFor(faction);
        players.CarryOffers.RemoveForFaction(faction);
    }

    /// <summary>
    /// Drops the squads of <paramref name="clan"/> that have no member; one holding its dead stays with them.
    /// </summary>
    static void RemoveEmptySquads(World world, PlayerFaction clan)
    {
        foreach (var squad in SquadManagement.PlayerSquads(world, clan).Where(s => s.Members.Count == 0).ToList()) world.Squads.Remove(squad.Id);
    }

    /// <summary>
    /// Ruins every building faction <paramref name="faction"/> built (its destroyed flag, as a wall line beaten down: a ruin that needs Repair, without
    /// doors), the town houses it bought staying as they are. Returns how many it ruined.
    /// </summary>
    static int RuinBuildings(World world, int faction)
    {
        int ruined = 0;
        foreach (var site in world.Buildings.All)
        {
            if (site.Owner != faction || site.LevelPlacement is not null || site.Destroyed) continue;

            site.Destroyed = true;
            world.Players.Exchange.ForgetSite(site);
            ruined++;
        }

        if (ruined > 0) world.Buildings.Changed();
        return ruined;
    }

    #endregion
}
