using Meitou.Data.Ui;
using Meitou.Game.Ui;

namespace Meitou.Tests.Ui;

/// <summary>
/// Placement of the low video memory warning (<see cref="MemoryWarning.PlaceBox"/>): it keeps its top-left corner when clear of the chat panel,
/// moves right when they overlap (narrowing if room is tight), and drops below the chat when the right side is too narrow (#4070).
/// </summary>
public class MemoryWarningTests
{
    /// <summary>
    /// The default margin and warning box used by the placement cases at scale 1.
    /// </summary>
    const float Margin = 8f;

    /// <summary>
    /// The default top-left warning box at scale 1.
    /// </summary>
    static readonly UiRect DefaultBox = new(Margin, Margin, 520f, 48f);

    /// <summary>
    /// A hidden or non-overlapping chat panel leaves the warning at its top-left corner.
    /// </summary>
    [Fact]
    public void HiddenOrClearChatKeepsTopLeftCorner()
    {
        Assert.Equal(DefaultBox, MemoryWarning.PlaceBox(DefaultBox, default, Margin, 1920f, 1080f, 1f));

        var bottomLeftChat = new UiRect(8f, 700f, 360f, 180f);
        Assert.Equal(DefaultBox, MemoryWarning.PlaceBox(DefaultBox, bottomLeftChat, Margin, 1920f, 1080f, 1f));
    }

    /// <summary>
    /// A top-left chat panel shifts the warning to its right with a margin gap, keeping the full width when there is room.
    /// </summary>
    [Fact]
    public void OverlappingChatShiftsWarningRight()
    {
        var chat = new UiRect(8f, 8f, 360f, 180f);
        var placed = MemoryWarning.PlaceBox(DefaultBox, chat, Margin, 1920f, 1080f, 1f);

        Assert.Equal(new UiRect(376f, 8f, 520f, 48f), placed);
    }

    /// <summary>
    /// When the room to the right is narrower than the warning but at least the minimum readable width, the warning narrows to fit beside chat.
    /// </summary>
    [Fact]
    public void TightHorizontalRoomNarrowsWarningRightOfChat()
    {
        var chat = new UiRect(8f, 8f, 360f, 180f);
        var placed = MemoryWarning.PlaceBox(DefaultBox, chat, Margin, 760f, 1080f, 1f);

        Assert.Equal(new UiRect(376f, 8f, 376f, 48f), placed);
    }

    /// <summary>
    /// When the right side is too narrow, the warning drops below the chat panel; if neither side fits, it keeps its original box.
    /// </summary>
    [Fact]
    public void NarrowScreenFallsBackBelowChatWhenItFits()
    {
        var chat = new UiRect(8f, 8f, 360f, 180f);
        var below = MemoryWarning.PlaceBox(DefaultBox, chat, Margin, 600f, 1080f, 1f);
        var fallback = MemoryWarning.PlaceBox(DefaultBox, chat, Margin, 600f, 220f, 1f);

        Assert.Equal(new UiRect(8f, 196f, 520f, 48f), below);
        Assert.Equal(DefaultBox, fallback);
    }
}
