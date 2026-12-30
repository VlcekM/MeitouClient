using Meitou.Game.Rendering.Overlays;

namespace Meitou.Tests.Ui;

/// <summary>
/// The Outline tint setting (docs/game/ui-input.md "Hover outline"): off draws plain outlines with no tint, and leaves build ghosts and
/// through-wall masks as they were.
/// </summary>
public sealed class OutlineTintTests
{
    /// <summary>
    /// A plain mask is outlined and tinted with the setting on and only outlined with it off; a build ghost (outline only) and a through-wall mask
    /// keep their own mode either way.
    /// </summary>
    [Fact]
    public void Turning_the_tint_off_leaves_only_the_outline_of_plain_masks()
    {
        var plain = new HoverMask(null!, null!, 1, 2, default, []);
        var ghost = plain with { OutlineOnly = true };
        var through = plain with { Through = true };

        Assert.Equal(0, HoverOutlineRenderer.Mode(plain, tints: true));
        Assert.Equal(3, HoverOutlineRenderer.Mode(plain, tints: false));
        Assert.Equal(2, HoverOutlineRenderer.Mode(ghost, tints: false));
        Assert.Equal(1, HoverOutlineRenderer.Mode(through, tints: false));
    }

    /// <summary>
    /// The setting is on by default, so the game looks as before until a player turns it off.
    /// </summary>
    [Fact]
    public void The_tint_is_on_by_default()
    {
        Assert.True(new Meitou.Game.Host.UserConfig().OutlineTint);
    }
}
