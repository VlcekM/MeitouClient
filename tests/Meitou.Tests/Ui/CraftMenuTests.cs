using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Textures;
using Meitou.Game.Rendering.Ui;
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
    /// Both arrows use the same step, and Ctrl alone keeps the single-unit click.
    /// </summary>
    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 10)]
    [InlineData(true, true, 100)]
    public void Bill_arrows_use_the_click_modifiers(bool shift, bool ctrl, int step)
    {
        Assert.Equal(step, CraftBillQuantity.Delta(true, shift, ctrl));
        Assert.Equal(-step, CraftBillQuantity.Delta(false, shift, ctrl));
    }

    /// <summary>
    /// Large steps in Details stop at the unpause threshold's ceiling or zero.
    /// </summary>
    [Fact]
    public void Bill_threshold_steps_stay_below_the_target()
    {
        Assert.Equal(4, AdjustCraftBill.AdjustQuantity(2, 100, max: 4));
        Assert.Equal(0, AdjustCraftBill.AdjustQuantity(2, -10, max: 4));
    }

    /// <summary>
    /// Totals follow live remaining work, draft edits, and the deficit to a stock target.
    /// </summary>
    [Theory]
    [InlineData(true, 10, 10, 7, 80, 61, 19)]
    public void Bill_totals_use_the_remaining_units(bool stockMode, int draft, int initial, int live, int target, int stock, int expected)
    {
        Assert.Equal(expected, CraftBillDetails.RemainingUnits(stockMode, draft, initial, live, target, stock));
    }

    /// <summary>
    /// Benches group by outpost: the player's outpost first, the others by name, benches in no known outpost last; a search matches a bench's
    /// name or its outpost's and leaves out groups with no match.
    /// </summary>
    [Fact]
    public void Stations_group_by_outpost_and_filter_by_bench_or_outpost_name()
    {
        static MachineSnapshot Bench(string site) => new(site, "bench", [], null, null, null, 0, 0, 1);
        MachineSnapshot[] benches = [Bench("smithy-a"), Bench("stove-b"), Bench("loom-c"), Bench("forge-d"), Bench("ally-e")];
        var towns = new Dictionary<string, int> { ["smithy-a"] = 2, ["stove-b"] = 1, ["loom-c"] = 2, ["ally-e"] = 9 };
        var names = new Dictionary<int, string> { [1] = "Jetsom", [2] = "Bastion" };

        List<CraftStationGroup> Groups(int first, string query) => CraftStationGroups.Of(benches, b => b.Site, site => towns.GetValueOrDefault(site),
            town => names.GetValueOrDefault(town), first, query);

        var all = Groups(1, "");
        Assert.Equal(["Jetsom", "Bastion", null], all.Select(g => g.Name));
        Assert.Equal(["smithy-a", "loom-c"], all[1].Stations.Select(b => b.Site));
        Assert.Equal(["forge-d", "ally-e"], all[2].Stations.Select(b => b.Site));
        Assert.Equal(["Bastion", "Jetsom", null], Groups(0, "").Select(g => g.Name));

        Assert.Equal(["smithy-a", "loom-c"], Assert.Single(Groups(1, " bastion ")).Stations.Select(b => b.Site));
        Assert.Equal("Jetsom", Assert.Single(Groups(1, "STOVE")).Name);
        Assert.Empty(Groups(1, "nothing"));
    }
}
