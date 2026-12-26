using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Game.Ui.Hud;
using Meitou.Simulation.Production;

namespace Meitou.Tests.Ui;

/// <summary>
/// The prototype's visual grouping and recipe filtering preserve recipe identity and research visibility.
/// </summary>
public sealed class CraftMenuTests
{
    /// <summary>
    /// Separated runs and distinct weapon models stay distinct even when they share the same display name.
    /// </summary>
    [Fact]
    public void Queue_groups_only_consecutive_identical_recipe_keys()
    {
        var craft = new CraftView([
            ("sword|rust", "Sword", 0.5f, 1f), ("sword|rust", "Sword", 0f, 1f),
            ("sword|steel", "Sword", 0f, 1f), ("sword|rust", "Sword", 0f, 1f),
        ], false, []);

        Assert.Equal([new CraftQueueGroup(0, 2), new(2, 1), new(3, 1)], OverviewCraftQueue.Groups(craft));
        Assert.Empty(OverviewCraftQueue.Groups(null));
        Assert.Empty(OverviewCraftQueue.Groups(new CraftView([], false, [])));
    }

    /// <summary>
    /// Consecutive bills of the same recipe keep separate rows even when one is inactive.
    /// </summary>
    [Fact]
    public void Queue_never_groups_persistent_bills()
    {
        var craft = new CraftView([("axe", "Axe", 0f, 1f), ("axe", "Axe", 0f, 1f), ("axe", "Axe", 0f, 1f)], false, [])
        {
            Bills = [new(Guid.NewGuid(), new("First", 0)), new(Guid.NewGuid(), new("Second", 1)), null],
        };

        Assert.Equal([new CraftQueueGroup(0, 1), new(1, 1), new(2, 1)], OverviewCraftQueue.Groups(craft));
    }

    /// <summary>
    /// Totals follow live remaining work, draft edits, and the deficit to a stock target.
    /// </summary>
    [Theory]
    [InlineData(false, 10, 10, 7, 0, 0, 7)]
    [InlineData(false, 19, 10, 7, 0, 0, 19)]
    [InlineData(false, 0, 10, 7, 0, 0, 0)]
    [InlineData(true, 10, 10, 7, 80, 61, 19)]
    [InlineData(true, 10, 10, 7, 80, 90, 0)]
    public void Bill_totals_use_the_remaining_units(bool stockMode, int draft, int initial, int live, int target, int stock, int expected)
    {
        Assert.Equal(expected, CraftBillDetails.RemainingUnits(stockMode, draft, initial, live, target, stock));
    }

    /// <summary>
    /// Search trims whitespace, ignores casing, and never reveals a recipe excluded by research.
    /// </summary>
    [Fact]
    public void Search_filters_display_names_without_changing_recipe_visibility()
    {
        var option = new CraftOptionView("katana", "Katana", CraftKind.Weapon, 0, 1, [], true);

        Assert.True(OverviewCraftTab.Matches(option, " KAT "));
        Assert.True(OverviewCraftTab.Matches(option, "  "));
        Assert.False(OverviewCraftTab.Matches(option, "boots"));
        Assert.False(OverviewCraftTab.Matches(option with { Listed = false }, "katana"));
    }
}
