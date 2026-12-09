using Meitou.Data.Gameplay;

namespace Meitou.Tests.Gameplay;

/// <summary>
/// Human factions beyond the game data's (<see cref="FactionRelations.AddClan"/>) and the treaties between human factions (docs/simulation.md
/// "Players"): a clan starts as the player faction and keeps rows of its own.
/// </summary>
public class FactionClanTests
{
    /// <summary>
    /// The table's factions: the player's, raiders who hate the player, traders who coexist with the player.
    /// </summary>
    const int Player = 0, Raiders = 1, Traders = 2;

    /// <summary>
    /// The table of <see cref="Player"/>, <see cref="Raiders"/> and <see cref="Traders"/>, the player's faction set.
    /// </summary>
    static FactionRelations Table()
    {
        var table = FactionRelations.Build([
            new FactionData { Id = FactionData.PlayerId, Name = "Nameless" },
            new FactionData { Id = "raiders", Name = "raiders", Relations = new Dictionary<string, int> { [FactionData.PlayerId] = -80 } },
            new FactionData { Id = "traders", Name = "traders", DefaultRelation = 20, Coexistence = [FactionData.PlayerId] },
        ]);
        table.PlayerFaction = Player;
        return table;
    }

    /// <summary>
    /// A clan is numbered after the game data's factions, starts with the player faction's standing, and its relations and wars change apart from
    /// the player faction's.
    /// </summary>
    [Fact]
    public void A_clan_starts_as_the_player_faction_and_keeps_its_own_row()
    {
        var table = Table();

        int clan = table.AddClan("clan-1", "Iron Wolves");
        Assert.Equal(3, clan);
        Assert.Equal(clan, table.IndexOf("clan-1"));
        Assert.Equal("Iron Wolves", table.FactionOf(clan)!.Name);
        Assert.True(table.IsHuman(clan));
        Assert.Equal(-80, table.Get(Raiders, clan));
        Assert.Equal(-80, table.Get(clan, Raiders));
        Assert.True(table.Coexists(Traders, clan));

        float playerBefore = table.Get(Traders, Player);
        table.Add(clan, Traders, 30);
        table.DeclareWar(Traders, clan);
        Assert.Equal(FactionRelations.WarRelation, table.Get(Traders, clan));
        Assert.True(table.AtWar(clan, Traders));
        Assert.Equal(playerBefore, table.Get(Traders, Player));
        Assert.False(table.AtWar(Player, Traders));
    }

    /// <summary>
    /// Global trust and rank earned by a clan are the clan's: the player faction's stay as they were, and the other way round.
    /// </summary>
    [Fact]
    public void Trust_and_rank_are_kept_per_human_faction()
    {
        var table = Table();
        int clan = table.AddClan("clan-1", "Iron Wolves");

        table.AddGlobalTrustOf(clan, Traders, 5);
        table.RaiseRankOf(clan, Traders, 0);
        table.AddGlobalTrust(Traders, 2);

        Assert.Equal(5, table.GlobalTrustOf(clan, Traders));
        Assert.Equal(1, table.RankOf(clan, Traders));
        Assert.Equal(2, table.GlobalTrust(Traders));
        Assert.Equal(2, table.GlobalTrustOf(Player, Traders));
        Assert.Equal(0, table.Rank(Traders));
    }

    /// <summary>
    /// Two human factions answer each other by their treaty, the same both ways: neutral at first, allies, at war by a declaration and neutral again
    /// when it ends; relation changes and deeds between them change nothing.
    /// </summary>
    [Fact]
    public void Two_human_factions_answer_each_other_by_their_treaty()
    {
        var table = Table();
        int clan = table.AddClan("clan-1", "Iron Wolves");

        Assert.Equal(0, table.Get(Player, clan));
        table.Add(Player, clan, 60);
        table.Event(clan, Player, RelationEventKind.Killed, 1);
        Assert.Equal(0, table.Get(clan, Player));

        table.SetTreaty(clan, Player, FactionTreaty.Allied);
        Assert.True(table.IsAlly(Player, clan));
        Assert.Equal(100, table.Get(clan, Player));

        var (_, after, started) = table.DeclareWar(Player, clan);
        Assert.True(started);
        Assert.Equal(-100, after);
        Assert.True(table.AtWar(clan, Player));
        Assert.True(table.IsHostile(clan, Player));

        table.EndWar(clan, Player);
        Assert.Equal(FactionTreaty.Neutral, table.Treaty(Player, clan));
        Assert.Empty(table.Treaties);
    }

    /// <summary>
    /// Adding a clan and setting a treaty count as changes (the state hash covers the table once it has any); a new game or a load drops the
    /// previous game's clans and treaties, since the session's worlds share the table.
    /// </summary>
    [Fact]
    public void Clans_count_as_changes_and_go_with_a_new_game_or_a_load()
    {
        var table = Table();

        int clan = table.AddClan("clan-1", "Iron Wolves");
        Assert.Equal(1, table.Changes);
        table.SetTreaty(clan, Player, FactionTreaty.War);
        Assert.Equal(2, table.Changes);

        table.RestartChanges();
        Assert.Equal(0, table.ClanCount);
        Assert.Empty(table.Treaties);
        Assert.Equal(0, table.Get(Raiders, clan));

        table.AddClan("clan-2", "Sand Crows");
        table.Reset();
        Assert.Equal(table.Count, table.Total);
    }
}
