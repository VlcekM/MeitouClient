using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Ui;

namespace Meitou.Tests.Ui;

/// <summary>
/// The button plate cut from a UI atlas (<see cref="MenuArt.ButtonSkin"/>).
/// </summary>
public sealed class ButtonSkinTests
{
    /// <summary>
    /// The empty margins round a UI mod's smaller plate are cut off; a plate that fills its cell, as the game's does, stays whole.
    /// </summary>
    [Theory]
    [InlineData(false, 612, 766, 118, 45)]
    [InlineData(true, 741, 766, 118, 45)]
    [InlineData(false, 613, 770, 116, 35)]
    [InlineData(true, 741, 770, 116, 35)]
    public void Only_the_empty_margins_of_a_button_cell_are_cut(bool pushed, int x, int y, int width, int height)
    {
        var plate = new UiRect(x, y, width, height);

        Assert.Equal(plate, MenuArt.ButtonSkin(AtlasWith(plate), pushed));
    }

    /// <summary>
    /// A cell with nothing in it is kept whole rather than cut to nothing.
    /// </summary>
    [Fact]
    public void An_empty_button_cell_is_kept_whole() =>
        Assert.Equal(new UiRect(612, 766, 118, 45), MenuArt.ButtonSkin(new RgbaImage(1920, 1080), pushed: false));

    /// <summary>
    /// A clear atlas of the game's size with one opaque plate.
    /// </summary>
    static RgbaImage AtlasWith(UiRect plate)
    {
        var atlas = new RgbaImage(1920, 1080);
        for (int y = (int)plate.Y; y < plate.Y + plate.Height; y++)
            for (int x = (int)plate.X; x < plate.X + plate.Width; x++)
                atlas.Pixels[(y * atlas.Width + x) * 4 + 3] = 255;

        return atlas;
    }
}
