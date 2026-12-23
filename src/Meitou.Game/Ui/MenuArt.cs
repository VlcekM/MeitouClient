using System.Numerics;
using Meitou.Data.Textures;
using Meitou.Data.Ui;

namespace Meitou.Game.Ui;

/// <summary>
/// The Meitou menu's surfaces, baked on the CPU as sRGB images with straight alpha (docs/meitou-ui.md, "Surfaces").
/// </summary>
static class MenuArt
{
    /// <summary>
    /// The paper the cards are baked from: GenericTextBoxSkin inside its soft alpha rim and worn corners (kit "paper-inner", cropped further).
    /// </summary>
    public static readonly UiRect PaperCrop = new(352, 457, 164, 81);

    /// <summary>
    /// The atlas cells of Kenshi_Button1Skin: raised and pushed.
    /// </summary>
    static readonly UiRect ButtonCell = new(612, 766, 118, 45), ButtonPushedCell = new(741, 766, 118, 45);

    /// <summary>
    /// The mean alpha (0..255) from which an edge row or column of a skin belongs to its plate. The game's button edges are above 160; the empty
    /// margins of a repainted one are below 5.
    /// </summary>
    const float PlateEdgeAlpha = 64;

    /// <summary>
    /// The button plate in <paramref name="atlas"/>, raised or <paramref name="pushed"/>, without the empty margins a UI mod's smaller plate leaves in
    /// its cell: the 9-slice would keep them at full size and squash the plate to a bar behind the text on a short button.
    /// </summary>
    public static UiRect ButtonSkin(RgbaImage atlas, bool pushed) => TrimMargins(atlas, pushed ? ButtonPushedCell : ButtonCell);

    /// <summary>
    /// <paramref name="cell"/> without its nearly clear edge rows and columns; the whole cell when nothing in it is opaque enough.
    /// </summary>
    static UiRect TrimMargins(RgbaImage atlas, UiRect cell)
    {
        int left = Math.Max(0, (int)cell.X), top = Math.Max(0, (int)cell.Y);
        int right = Math.Min(atlas.Width, (int)(cell.X + cell.Width)), bottom = Math.Min(atlas.Height, (int)(cell.Y + cell.Height));

        while (top < bottom && MeanAlpha(atlas, left, top, right, top + 1) < PlateEdgeAlpha) top++;
        while (bottom > top && MeanAlpha(atlas, left, bottom - 1, right, bottom) < PlateEdgeAlpha) bottom--;
        while (left < right && MeanAlpha(atlas, left, top, left + 1, bottom) < PlateEdgeAlpha) left++;
        while (right > left && MeanAlpha(atlas, right - 1, top, right, bottom) < PlateEdgeAlpha) right--;

        return right > left && bottom > top ? new(left, top, right - left, bottom - top) : cell;
    }

    /// <summary>
    /// The mean alpha (0..255) of the atlas pixels from (<paramref name="x0"/>, <paramref name="y0"/>) up to, not including,
    /// (<paramref name="x1"/>, <paramref name="y1"/>); 0 when there are none.
    /// </summary>
    static float MeanAlpha(RgbaImage atlas, int x0, int y0, int x1, int y1)
    {
        int count = (x1 - x0) * (y1 - y0);
        if (count <= 0) return 0;

        long sum = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
                sum += atlas.Pixels[(y * atlas.Width + x) * 4 + 3];

        return sum / (float)count;
    }

    /// <summary>
    /// The alpha-weighted mean Rec. 709 luminance (sRGB-encoded, 0..1) of <paramref name="crop"/> in <paramref name="atlas"/>; 0 when it is clear.
    /// </summary>
    public static float MeanLuminance(RgbaImage atlas, UiRect crop)
    {
        double sum = 0, weight = 0;
        int x0 = Math.Max(0, (int)crop.X), y0 = Math.Max(0, (int)crop.Y);
        int x1 = Math.Min(atlas.Width, (int)(crop.X + crop.Width)), y1 = Math.Min(atlas.Height, (int)(crop.Y + crop.Height));
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * atlas.Width + x) * 4;
                float alpha = atlas.Pixels[i + 3];
                sum += alpha * (0.2126f * atlas.Pixels[i] + 0.7152f * atlas.Pixels[i + 1] + 0.0722f * atlas.Pixels[i + 2]) / 255;
                weight += alpha;
            }

        return weight > 0 ? (float)(sum / weight) : 0;
    }

    /// <summary>
    /// The paper card (kit .mt-save): the paper crop stretched whole, brightened by <paramref name="bright"/>, with its edge drawn inside (2px dark
    /// line, 1px faint line, 10px wear), corners rounded to 10, over a drop shadow (6 down, ~14 soft, 55% black) in a margin of
    /// <paramref name="margin"/> pixels.
    /// </summary>
    public static RgbaImage Card(RgbaImage atlas, UiRect paper, int width, int height, float s, float margin, float bright,
        float cornerRadius = 10, float shadowSpread = 14, float wearWidth = 10)
    {
        int m = (int)MathF.Ceiling(margin), w = width + 2 * m, h = height + 2 * m;
        var image = new RgbaImage(w, h);
        float radius = cornerRadius * s;
        float shadowY = shadowSpread * (6f / 14f) * s;
        float shadowAlpha = shadowSpread < 10 ? 0.40f : 0.55f;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float px = x + 0.5f - m, py = y + 0.5f - m;
                float d = RoundedDistance(px, py, width, height, radius);

                float shadow = margin > 0
                    ? shadowAlpha * Smooth(1 - Math.Clamp((RoundedDistance(px, py - shadowY, width, height, radius) + shadowSpread * 0.2f * s) / (shadowSpread * s), 0, 1))
                    : 0;
                var colour = Vector4.Zero;
                float cover = Math.Clamp(0.5f - d, 0, 1);
                if (cover > 0)
                {
                    var c = Sample(atlas, paper, px / width, py / height) * bright;
                    float inside = -d;
                    if (wearWidth > 0) c = Mix(c, new(60, 35, 20), 0.30f * Math.Clamp(1 - inside / (wearWidth * s), 0, 1));
                    if (inside < 3 * s) c = Mix(c, new(20, 8, 6), 0.25f);
                    if (inside < 2 * s) c = Mix(c, new(20, 8, 6), 0.9f);
                    colour = new(c, cover);
                }

                Put(image, x, y, Over(colour, new(0, 0, 0, shadow)));
            }

        return image;
    }

    /// <summary>
    /// A plate button (kit .mt-btn): the 9-slice skin (6-pixel slices) stretched to size at <paramref name="bright"/> brightness, corners rounded to
    /// 7.
    /// </summary>
    public static RgbaImage Plate(RgbaImage atlas, UiRect skin, int width, int height, float s, float bright, float cornerRadius = 7)
    {
        var image = new RgbaImage(width, height);
        float slice = 6 * s, radius = cornerRadius * s;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float cover = Math.Clamp(0.5f - RoundedDistance(px, py, width, height, radius), 0, 1);
                float sx = skin.X + NineSliceMap(px, width, slice, skin.Width);
                float sy = skin.Y + NineSliceMap(py, height, slice, skin.Height);
                var sample = SampleAlpha(atlas, sx, sy);
                Put(image, x, y, new(new Vector3(sample.X, sample.Y, sample.Z) * bright, sample.W * cover));
            }

        return image;
    }

    /// <summary>
    /// One axis of the 9-slice: the 6-pixel edges kept, the middle stretched.
    /// </summary>
    static float NineSliceMap(float p, float size, float slice, float source)
    {
        if (p < slice) return p / slice * 6;
        if (p > size - slice) return source - 6 + (p - (size - slice)) / slice * 6;
        return 6 + (p - slice) / Math.Max(1, size - 2 * slice) * (source - 12);
    }

    /// <summary>
    /// A flat chip with rounded corners (the save card's key badge), with an optional 1px rim.
    /// </summary>
    public static RgbaImage Chip(int width, int height, float radius, Vector4 fill, Vector4? rim)
    {
        var image = new RgbaImage(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float d = RoundedDistance(x + 0.5f, y + 0.5f, width, height, radius);
                var c = rim is { } r && d > -1 ? Over(r, fill) : fill;
                Put(image, x, y, c with { W = c.W * Math.Clamp(0.5f - d, 0, 1) });
            }

        return image;
    }

    /// <summary>
    /// The vignette behind the stack (kit: radial-gradient(ellipse 620px 470px at 4% 100%, .93 at 25%, .6 at 55%, clear at 80%) in #080605), baked
    /// for the area it covers: the ellipse's 80% extent from its centre at the image's bottom left, scaled to the frame by the caller.
    /// </summary>
    public static RgbaImage Vignette(int width, int height)
    {
        var image = new RgbaImage(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                // The image spans 0..0.8 of the ellipse's radii (its left 4% of the frame is folded into the first column).
                float t = MathF.Sqrt(MathF.Pow((x + 0.5f) / width * 0.8f, 2) + MathF.Pow((height - y - 0.5f) / height * 0.8f, 2));
                float a = t < 0.25f ? 0.93f
                    : t < 0.55f ? 0.93f + (0.6f - 0.93f) * (t - 0.25f) / 0.3f
                    : t < 0.8f ? 0.6f * (1 - (t - 0.55f) / 0.25f)
                    : 0;
                Put(image, x, y, new(8 / 255f, 6 / 255f, 5 / 255f, a));
            }

        return image;
    }

    /// <summary>
    /// Signed distance from the edge of a <paramref name="w"/>×<paramref name="h"/> rectangle at the origin with corners rounded to
    /// <paramref name="r"/> (negative inside).
    /// </summary>
    static float RoundedDistance(float x, float y, float w, float h, float r)
    {
        float qx = MathF.Abs(x - w / 2) - (w / 2 - r), qy = MathF.Abs(y - h / 2) - (h / 2 - r);
        return MathF.Sqrt(MathF.Max(qx, 0) * MathF.Max(qx, 0) + MathF.Max(qy, 0) * MathF.Max(qy, 0)) + MathF.Min(MathF.Max(qx, qy), 0) - r;
    }

    /// <summary>
    /// Smoothstep of <paramref name="t"/>.
    /// </summary>
    static float Smooth(float t) => t * t * (3 - 2 * t);

    /// <summary>
    /// <paramref name="a"/> moved <paramref name="t"/> of the way to the 0-255 colour <paramref name="b"/>.
    /// </summary>
    static Vector3 Mix(Vector3 a, Vector3 b, float t) => a + (b / 255f - a) * t;

    /// <summary>
    /// Paper colour (0..1 sRGB) at <paramref name="u"/>, <paramref name="v"/> across a crop, bilinear.
    /// </summary>
    static Vector3 Sample(RgbaImage atlas, UiRect crop, float u, float v)
    {
        var c = SampleAlpha(atlas, crop.X + Math.Clamp(u, 0, 1) * crop.Width, crop.Y + Math.Clamp(v, 0, 1) * crop.Height);
        return new(c.X, c.Y, c.Z);
    }

    /// <summary>
    /// The atlas at pixel position <paramref name="x"/>, <paramref name="y"/> (0..1 sRGB with alpha), bilinear.
    /// </summary>
    static Vector4 SampleAlpha(RgbaImage atlas, float x, float y)
    {
        x -= 0.5f;
        y -= 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        Vector4 At(int px, int py)
        {
            px = Math.Clamp(px, 0, atlas.Width - 1);
            py = Math.Clamp(py, 0, atlas.Height - 1);
            int i = (py * atlas.Width + px) * 4;
            return new Vector4(atlas.Pixels[i], atlas.Pixels[i + 1], atlas.Pixels[i + 2], atlas.Pixels[i + 3]) / 255f;
        }

        return Vector4.Lerp(Vector4.Lerp(At(x0, y0), At(x0 + 1, y0), fx), Vector4.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), fx), fy);
    }

    /// <summary>
    /// <paramref name="top"/> over <paramref name="under"/>, straight alpha.
    /// </summary>
    static Vector4 Over(Vector4 top, Vector4 under)
    {
        float a = top.W + under.W * (1 - top.W);
        if (a <= 0) return Vector4.Zero;

        var rgb = (new Vector3(top.X, top.Y, top.Z) * top.W + new Vector3(under.X, under.Y, under.Z) * under.W * (1 - top.W)) / a;
        return new(rgb, a);
    }

    /// <summary>
    /// Writes colour <paramref name="c"/> (0..1) to pixel (<paramref name="x"/>, <paramref name="y"/>).
    /// </summary>
    static void Put(RgbaImage image, int x, int y, Vector4 c)
    {
        int i = (y * image.Width + x) * 4;
        image.Pixels[i] = (byte)Math.Clamp(c.X * 255 + 0.5f, 0, 255);
        image.Pixels[i + 1] = (byte)Math.Clamp(c.Y * 255 + 0.5f, 0, 255);
        image.Pixels[i + 2] = (byte)Math.Clamp(c.Z * 255 + 0.5f, 0, 255);
        image.Pixels[i + 3] = (byte)Math.Clamp(c.W * 255 + 0.5f, 0, 255);
    }

    /// <summary>
    /// Rust under the kit's dark tint, with a rounded inner rim and a soft drop shadow.
    /// </summary>
    public static RgbaImage Window(RgbaImage atlas) => WindowSurface(atlas, 128, 128, 1);

    /// <summary>
    /// A window plate of <paramref name="width"/> by <paramref name="height"/> at scale <paramref name="s"/>: the rust sheet under the dark tint, a
    /// rounded rim and a soft drop shadow in a 16-unit margin.
    /// </summary>
    public static RgbaImage WindowSurface(RgbaImage atlas, int width, int height, float s) =>
        Surface(atlas, width, height, s, margin: (int)(16 * s), shadowAlpha: 0.55f, shadowOffsetY: 6 * s, shadowSpread: 14 * s, shadowInset: 3 * s);

    /// <summary>
    /// A tooltip plate of <paramref name="width"/> by <paramref name="height"/> at scale <paramref name="s"/>: the same dark rust surface as
    /// <see cref="WindowSurface"/> with a lighter, tighter drop shadow in an 8-unit margin.
    /// </summary>
    public static RgbaImage TooltipSurface(RgbaImage atlas, int width, int height, float s) =>
        Surface(atlas, width, height, s, margin: (int)(8 * s), shadowAlpha: 0.26f, shadowOffsetY: 2 * s, shadowSpread: 6 * s, shadowInset: 1 * s);

    /// <summary>
    /// Renders a rounded dark-rust plate with a configurable drop shadow inside <paramref name="margin"/> pixels around
    /// <paramref name="width"/> by <paramref name="height"/>.
    /// </summary>
    static RgbaImage Surface(RgbaImage atlas, int width, int height, float s, int margin, float shadowAlpha, float shadowOffsetY,
        float shadowSpread, float shadowInset)
    {
        var image = new RgbaImage(width + margin * 2, height + margin * 2);
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
            {
                float px = x + 0.5f - margin, py = y + 0.5f - margin;
                float distance = RoundedDistance(px, py, width, height, 6 * s);
                float shadowDist = RoundedDistance(px, py - shadowOffsetY, width, height, 6 * s);
                float shadow = shadowAlpha * Smooth(1 - Math.Clamp((shadowDist + shadowInset) / shadowSpread, 0, 1));

                // Seamless mirrored tiling of the 200x510 rust sheet at its native aspect ratio (zero horizontal stretch)
                float u = MirrorTile(px, 80f * s);
                float v = MirrorTile(py, 204f * s);
                var texture = Sample(atlas, new(1620, 136, 200, 510), u, v);
                float luma = 0.299f * texture.X + 0.587f * texture.Y + 0.114f * texture.Z;
                var mutedRust = Vector3.Lerp(new Vector3(luma), texture, 0.45f) * 0.78f;
                var colour = Vector3.Lerp(mutedRust, new Vector3(29, 25, 23) / 255f, 0.66f);
                if (distance > -s) colour = Vector3.Lerp(colour, new Vector3(196, 174, 140) / 255f, 0.22f);
                Put(image, x, y, Over(new(colour, Math.Clamp(0.5f - distance, 0, 1)), new(0, 0, 0, shadow)));
            }

        return image;
    }

    /// <summary>
    /// Seamless mirrored 0..1 tile coordinate for <paramref name="pos"/> with period <paramref name="tileSize"/>.
    /// </summary>
    static float MirrorTile(float pos, float tileSize)
    {
        float p = pos / MathF.Max(tileSize, 1f) * 0.5f;
        p = (p - MathF.Floor(p)) * 2f;
        return 1f - MathF.Abs(p - 1f);
    }
}