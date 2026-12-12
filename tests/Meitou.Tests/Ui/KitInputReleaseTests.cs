using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;

namespace Meitou.Tests.Ui;

/// <summary>
/// The native UI's pointer capture ends with the left release, whether or not the pressed widget is drawn in the release frame.
/// </summary>
public class KitInputReleaseTests
{
    /// <summary>
    /// The pressed widget's rectangle.
    /// </summary>
    static readonly UiRect Tile = new(100f, 100f, 40f, 40f);

    /// <summary>
    /// A point inside <see cref="Tile"/>.
    /// </summary>
    static readonly Vector2 Inside = new(120f, 120f);

    /// <summary>
    /// The pressed widget's id.
    /// </summary>
    const ulong TileId = 0x7580;

    /// <summary>
    /// A widget that stops being drawn while held (a Squads-tab portrait being dragged to another squad) no longer keeps the pointer after the
    /// release; it kept it until the next press on a widget, and the camera did not turn meanwhile.
    /// </summary>
    [Fact]
    public void ReleaseEndsCaptureOfAWidgetNotDrawn()
    {
        var input = PressedOnTile();

        input.OnMouseUp(MouseButton.Left, new Vector2(400f, 300f), false);
        Frame(input, 0.3f, drawTile: false);

        Assert.False(input.CapturesPointer);
    }

    /// <summary>
    /// A widget drawn in the release frame still gets its click.
    /// </summary>
    [Fact]
    public void DrawnWidgetStillGetsItsClick()
    {
        var input = PressedOnTile();

        input.OnMouseUp(MouseButton.Left, Inside, false);
        input.BeginFrame(Inside, 0.3f, false);
        input.RegisterHitArea(Tile);
        bool clicked = input.Interact(TileId, Tile).Clicked;
        input.EndFrame();

        Assert.True(clicked);
        Assert.False(input.CapturesPointer);
    }

    /// <summary>
    /// The pointer stays captured while the button is held, drawn or not.
    /// </summary>
    [Fact]
    public void HeldPressKeepsCapture()
    {
        var input = PressedOnTile();

        Frame(input, 0.3f, drawTile: false);

        Assert.True(input.CapturesPointer);
    }

    /// <summary>
    /// A kit input whose left button was pressed on <see cref="Tile"/> and is still held.
    /// </summary>
    static KitInput PressedOnTile()
    {
        var input = new KitInput();
        Frame(input, 0.1f, drawTile: true);
        input.OnMouseDown(MouseButton.Left, Inside, false, false);
        Frame(input, 0.2f, drawTile: true);
        Assert.True(input.CapturesPointer);

        return input;
    }

    /// <summary>
    /// One UI frame at <paramref name="time"/>, drawing the tile when <paramref name="drawTile"/> is set.
    /// </summary>
    static void Frame(KitInput input, float time, bool drawTile)
    {
        input.BeginFrame(input.Pointer, time, false);
        input.RegisterHitArea(Tile);
        if (drawTile) input.Interact(TileId, Tile);
        input.EndFrame();
    }
}
