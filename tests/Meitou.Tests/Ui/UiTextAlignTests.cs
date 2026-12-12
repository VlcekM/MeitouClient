using Meitou.Data.Ui;

namespace Meitou.Tests.Ui;

public class UiTextAlignTests
{
    /// <summary>
    /// A 40-pixel line in a 200-pixel box at x 10: every painter places it by the <c>TextAlign</c> words, so a mod's "Center VCenter" label
    /// centres as "Center" does (the native HUD painter used to draw it at the left edge).
    /// </summary>
    [Theory]
    [InlineData("Center", 90)]
    [InlineData("Center VCenter", 90)]
    [InlineData("VCenter Center", 90)]
    [InlineData("HCenter VCenter", 90)]
    [InlineData("hcenter top", 90)]
    [InlineData("Right", 170)]
    [InlineData("Right Bottom", 170)]
    [InlineData("Left VCenter", 10)]
    [InlineData("VCenter", 10)]
    [InlineData("", 10)]
    public void LineLeftFollowsTheAlignWords(string align, float left) =>
        Assert.Equal(left, UiTextLayout.LineLeft(new UiRect(10, 0, 200, 30), 40, align));

    /// <summary>
    /// The words are whole, space-separated and case-insensitive: "HCenterish" holds no "HCenter".
    /// </summary>
    [Theory]
    [InlineData("Center VCenter", "Center", null, true)]
    [InlineData("Left VCenter", "Center", null, false)]
    [InlineData("Left VCenter", "Center", "VCenter", true)]
    [InlineData("HCenterish", "HCenter", null, false)]
    [InlineData("  Right  ", "Right", null, true)]
    public void HasAlignWordMatchesWholeWords(string align, string word, string? other, bool expected) =>
        Assert.Equal(expected, UiTextLayout.HasAlignWord(align, word, other));
}
