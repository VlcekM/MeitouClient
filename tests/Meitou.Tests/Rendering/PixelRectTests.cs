using System.Numerics;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Tests.Rendering;

/// <summary>
/// The pixels a rectangle of the clip space covers (<see cref="PixelRect.OfClip"/>).
/// </summary>
public class PixelRectTests
{
    /// <summary>
    /// The whole clip space is the whole image, whichever way its rows run.
    /// </summary>
    [Fact]
    public void The_whole_clip_space_is_the_whole_image()
    {
        Assert.Equal(new PixelRect(0, 0, 1720, 720), PixelRect.OfClip(new Vector4(-1, -1, 1, 1), 1720, 720, bottomUp: true));
        Assert.Equal(new PixelRect(0, 0, 1720, 720), PixelRect.OfClip(new Vector4(-1, -1, 1, 1), 1720, 720, bottomUp: false));
    }

    /// <summary>
    /// A strip at the top lies in the image's last rows when they run bottom up (Vulkan), in its first when they do not (Metal).
    /// </summary>
    [Fact]
    public void A_strip_at_the_top_follows_the_row_order()
    {
        var strip = new Vector4(-0.5f, 0.5f, 0.5f, 1);
        Assert.Equal(new PixelRect(25, 75, 50, 25), PixelRect.OfClip(strip, 100, 100, bottomUp: true));
        Assert.Equal(new PixelRect(25, 0, 50, 25), PixelRect.OfClip(strip, 100, 100, bottomUp: false));
    }

    /// <summary>
    /// A pixel the rectangle covers in part counts whole.
    /// </summary>
    [Fact]
    public void A_pixel_covered_in_part_counts_whole()
    {
        Assert.Equal(new PixelRect(3, 3, 5, 5), PixelRect.OfClip(new Vector4(-0.35f, -0.35f, 0.45f, 0.45f), 10, 10, bottomUp: true));
    }
}
