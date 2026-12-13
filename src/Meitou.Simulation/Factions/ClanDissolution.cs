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
    /// Dissolves every clan nobody is left in, once every <see cref="CheckTicks"/>.
    /// </summary>
    internal static void Step(World world, PopulationData data)
    {
        if (world.Tick % CheckTicks != 0) return;

        var clans = Unplayed(world, data.Relations);
        if (clans.Count == 0) return;

        RemovePeopled(world.Characters, clans);
        foreach (var clan in clans) Dissolve(world, data, clan);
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
            if (players.Seats.Any(seat => seat.Faction == faction) || players.Bindings.Any(b => b.Faction == faction)) continue;

            clans.Add(faction);
        }

        return clans;
    }

    /// <summary>
    /// Takes out of <paramref name="clans"/> each one a living player character of is in the table: in the world, out cold, captured, or suspended
    /// for the tick (a frozen or held clan's, <see cref="OfflineProtection"/>).
    /// </summary>
    static void RemovePeopled(CharacterTable table, List<PlayerFaction> clans)
    {
        for (int i = 0; i < table.HighWater && clans.Count > 0; i++)
        {
            if (!table.IsKept(i) || table.Cold(i) is not { IsPlayer: true, DiedTick: < 0 } cold) continue;

            clans.RemoveAll(clan => clan.Index == cold.Faction);
        }
    }

    #endregion

    #region Dissolving

    /// <summary>
    /// Dissolves <paramref name="clan"/>: marks it, ends its dealings, ruins what it built and tells the players.
    /// </summary>
    static void Dissolve(World world, PopulationData data, PlayerFaction clan)
    {
        string name = ClanMembership.FactionLabel(data, clan);
        clan.Dissolved = true;
        EndDealings(world, data.Relations, clan.Index);
        int ruined = RuinBuildings(world, clan.Index);

        world.PostAll(Loc.Tr("The clan {1} is no more. What it owned lies abandoned for anyone to claim.", name));
        world.Events.Line(world, "relations", $"{name} ({clan.Index}) dissolved: nobody is left in it; {ruined} building(s) ruined");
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
            ruined++;
        }

        if (ruined > 0) world.Buildings.Changed();
        return ruined;
    }

    #endregion
}
