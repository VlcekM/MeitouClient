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

    /// <summary>
    /// Resources do not inherit a weapon icon from an absent slot; armour and prosthetics use the record's actual slot.
    /// </summary>
    [Theory]
    [InlineData(FcsRecordType.Item, -1, null)]
    [InlineData(FcsRecordType.Item, 14, "belt")]
    [InlineData(FcsRecordType.Armour, 3, "head")]
    [InlineData(FcsRecordType.Armour, 8, "shirt")]
    [InlineData(FcsRecordType.Armour, 91, null)]
    [InlineData(FcsRecordType.Weapon, -1, "weapon")]
    [InlineData(FcsRecordType.Crossbow, -1, "crossbow")]
    [InlineData(FcsRecordType.Container, -1, "backpack")]
    [InlineData(FcsRecordType.LimbReplacement, 50, "arm")]
    [InlineData(FcsRecordType.LimbReplacement, 53, "leg")]
    public void Equipment_icons_follow_the_output_record(FcsRecordType type, int slot, string? expected)
    {
        var record = new FcsRecord { StringId = "test", RecordType = type, Flags = 0x10, Name = "Test" };
        if (slot >= 0) record.Ints["slot"] = slot;

        var file = new FcsFile();
        file.Records.Add(record);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        Assert.Equal(expected, CraftEquipmentIcon.Kind(db.Find("test")));
    }
}
