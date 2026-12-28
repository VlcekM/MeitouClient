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

    /// <summary>
    /// A recipe icon is cropped to the drawn part of its picture: a weapon drawn small in a wide empty texture still shows, and a blank picture
    /// is taken whole.
    /// </summary>
    [Fact]
    public void Icon_content_bounds_cover_only_texels_with_opacity()
    {
        var image = new RgbaImage(40, 10);
        image.Pixels[(4 * 40 + 12) * 4 + 3] = 255;
        image.Pixels[(6 * 40 + 29) * 4 + 3] = 30;

        Assert.Equal(new Vector4(12f / 40, 0.4f, 30f / 40, 0.7f), UiTextureStore.ContentBounds(image));
        Assert.Equal(new Vector4(0f, 0f, 1f, 1f), UiTextureStore.ContentBounds(new RgbaImage(8, 8)));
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
