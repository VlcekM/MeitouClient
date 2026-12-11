using System.Numerics;
using Meitou.Game.Ui.Hud;
using Meitou.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// The Overview Squads tab's portrait drag: which portrait counts as held, before, during and after a drop.
/// </summary>
public class SquadsTabPortraitDragTests
{
    /// <summary>
    /// A character whose portrait is dragged.
    /// </summary>
    static readonly CharacterId Zimm = new(7, 1);

    /// <summary>
    /// A press that has not moved past the drag threshold holds nothing yet.
    /// </summary>
    [Fact]
    public void PressBelowThresholdHoldsNothing()
    {
        var tab = new OverviewSquadsTab();

        tab.StartPortraitDrag(Zimm, new Vector2(100f, 100f));

        Assert.Null(tab.HeldPortrait(new Vector2(102f, 101f)));
    }

    /// <summary>
    /// Past the threshold the pressed portrait is held.
    /// </summary>
    [Fact]
    public void PressPastThresholdHoldsTheCharacter()
    {
        var tab = new OverviewSquadsTab();

        tab.StartPortraitDrag(Zimm, new Vector2(100f, 100f));

        Assert.Equal(Zimm, tab.HeldPortrait(new Vector2(160f, 140f)));
    }

    /// <summary>
    /// Once the drag ends in the same frame (a drop onto another squad), the floating preview asks again and finds nothing held instead of
    /// reading the cleared drag, which threw InvalidOperationException on every drop.
    /// </summary>
    [Fact]
    public void EndedDragHoldsNothingAtTheSamePointer()
    {
        var tab = new OverviewSquadsTab();
        var pointer = new Vector2(160f, 140f);
        tab.StartPortraitDrag(Zimm, new Vector2(100f, 100f));
        Assert.NotNull(tab.HeldPortrait(pointer));

        tab.CancelPortraitDrag();

        Assert.Null(tab.HeldPortrait(pointer));
    }
}
