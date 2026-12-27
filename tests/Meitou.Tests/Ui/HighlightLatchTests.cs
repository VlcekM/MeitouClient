using Meitou.Game.Ui;

namespace Meitou.Tests.Ui;

/// <summary>
/// The Highlight key's view (docs/game/ui-input.md, Highlight toggles): shown while the key is held, or from one press to the next in toggle mode.
/// </summary>
public class HighlightLatchTests
{
    /// <summary>
    /// Without toggle mode the view shows exactly while the key is held.
    /// </summary>
    [Fact]
    public void Held_mode_shows_while_held()
    {
        var latch = new HighlightLatch();

        Assert.False(latch.Update(false, false));
        Assert.True(latch.Update(true, false));
        Assert.True(latch.Shown);
        Assert.True(latch.Update(true, false));
        Assert.False(latch.Update(false, false));
        Assert.False(latch.Shown);
    }

    /// <summary>
    /// In toggle mode a press shows the view, it stays after the key is let go and while it is held again, and the next press hides it.
    /// </summary>
    [Fact]
    public void Toggle_mode_flips_on_each_press()
    {
        var latch = new HighlightLatch();

        Assert.True(latch.Update(true, true));
        Assert.True(latch.Update(false, true));
        Assert.True(latch.Update(false, true));
        Assert.False(latch.Update(true, true));
        Assert.False(latch.Update(true, true));
        Assert.False(latch.Update(false, true));
        Assert.True(latch.Update(true, true));
    }

    /// <summary>
    /// Turning the setting off hides a view left on, and turning it on again starts hidden.
    /// </summary>
    [Fact]
    public void Leaving_toggle_mode_hides_the_view()
    {
        var latch = new HighlightLatch();
        latch.Update(true, true);
        latch.Update(false, true);

        Assert.False(latch.Update(false, false));
        Assert.False(latch.Update(false, true));
    }
}
