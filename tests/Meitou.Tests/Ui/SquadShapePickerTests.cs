using Meitou.Data.Ui;
using Meitou.Game.Ui.Hud;

namespace Meitou.Tests.Ui;

/// <summary>
/// The Squads tab's open shape picker sits between the squad's name and its <c>FORMATION</c> button. Its chips used to start a fixed width left
/// of the button, under the name and the drag handle drawn after them, which took every press: no other shape could be picked.
/// </summary>
public class SquadShapePickerTests
{
    /// <summary>
    /// The <c>FORMATION</c> button in a header at scale 1.
    /// </summary>
    static readonly UiRect ShapeButton = new(500f, 10f, 128f, 22f);

    /// <summary>
    /// The number of shapes.
    /// </summary>
    const int Shapes = 5;

    /// <summary>
    /// With room to spare, the chips are full width, in a row ending left of the button, on its line and not overlapping.
    /// </summary>
    [Fact]
    public void ChipsEndLeftOfTheButtonWithRoomToSpare()
    {
        var chips = OverviewSquadsTab.ShapeChipRects(40f, ShapeButton, Shapes, 1f);

        Assert.Equal(Shapes, chips.Length);
        Assert.All(chips, c => Assert.Equal(58f, c.Width, 3));
        Assert.All(chips, c => Assert.Equal(ShapeButton.Y, c.Y));
        Assert.Equal(ShapeButton.X - 6f, chips[^1].X + chips[^1].Width, 3);
        AssertInRow(chips, 40f);
    }

    /// <summary>
    /// With little room, the chips narrow to fit between the left bound (the name's start) and the button, so nothing drawn there lies over them.
    /// </summary>
    [Fact]
    public void ChipsNarrowToFitAShortHeader()
    {
        const float left = 300f;
        var chips = OverviewSquadsTab.ShapeChipRects(left, ShapeButton, Shapes, 1f);

        Assert.All(chips, c => Assert.True(c.Width < 58f && c.Width > 0f));
        AssertInRow(chips, left);
    }

    /// <summary>
    /// The chips scale with the UI.
    /// </summary>
    [Fact]
    public void ChipsScaleWithTheUi()
    {
        var button = ShapeButton with { X = 1000f, Width = 256f };
        var chips = OverviewSquadsTab.ShapeChipRects(40f, button, Shapes, 2f);

        Assert.All(chips, c => Assert.Equal(116f, c.Width, 3));
        Assert.Equal(button.X - 12f, chips[^1].X + chips[^1].Width, 3);
    }

    /// <summary>
    /// Asserts <paramref name="chips"/> run left to right without overlapping, from no further left than <paramref name="left"/> to left of the
    /// button.
    /// </summary>
    static void AssertInRow(UiRect[] chips, float left)
    {
        Assert.True(chips[0].X >= left - 0.001f, $"first chip at {chips[0].X}, left of {left}");
        for (int k = 1; k < chips.Length; k++)
            Assert.True(chips[k].X >= chips[k - 1].X + chips[k - 1].Width, $"chip {k} overlaps chip {k - 1}");
        Assert.True(chips[^1].X + chips[^1].Width <= ShapeButton.X, "the last chip overlaps the FORMATION button");
    }
}
