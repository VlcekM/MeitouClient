using Meitou.Game.DevTools;
using Meitou.Tests.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// The debug menu's faction lists (docs/game/ui-input.md "Debug menu": the Spawn window's FACTION column and Faction relations) name a human
/// faction by its rename.
/// </summary>
public class DebugFactionNamesTests
{
    /// <summary>
    /// The Spawn window lists the player's faction by its rename, finds it by that name, and no longer by the data's "Nameless".
    /// </summary>
    [Fact]
    public void The_spawn_window_lists_the_renamed_player_faction()
    {
        var data = ArrestTests.Town();
        var relations = data.Relations;
        int player = relations.PlayerFaction;
        string? Name(int f) => f == player ? "Phoenix Glaives" : relations.Factions[f].Name;

        var rows = DebugSpawnWindow.FactionRows(relations, "", Name).ToList();
        Assert.Contains(rows, r => r.Id == relations.Factions[player].Id && r.Caption == "Phoenix Glaives");
        Assert.DoesNotContain(rows, r => r.Caption == "Nameless");
        Assert.Equal("Phoenix Glaives", Assert.Single(DebugSpawnWindow.FactionRows(relations, "phoenix", Name)).Caption);
        Assert.Empty(DebugSpawnWindow.FactionRows(relations, "nameless", Name));
    }

    /// <summary>
    /// Faction relations orders the factions by the names it shows, so a renamed faction sorts by its rename.
    /// </summary>
    [Fact]
    public void Faction_relations_sorts_by_the_shown_name()
    {
        var data = ArrestTests.Town();
        var relations = data.Relations;
        int city = data.FactionIndex("50-a");

        var byData = DebugRelationsEditor.ListedFactions(relations, -1, f => relations.Factions[f].Name);
        var renamed = DebugRelationsEditor.ListedFactions(relations, -1, f => f == city ? "zzz" : relations.Factions[f].Name);
        Assert.Contains(city, byData);
        Assert.Equal(city, renamed[^1]);
        Assert.Equal(byData.Order(), renamed.Order());
    }
}
