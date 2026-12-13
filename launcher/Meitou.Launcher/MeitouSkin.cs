using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Meitou.Content;

namespace Meitou.Launcher;

/// <summary>
/// Runtime loader for Kenshi's UI atlas (<c>data/gui/gfx/Kenshi_UI.png</c>), extracting the same rust plate tile, worn parchment, forged button
/// skins, tickboxes and katana ornament used by the game's native Meitou UI (<c>MeitouAtlas</c>). Ships no game assets and falls back cleanly to
/// token gradients when no Kenshi install is available.
/// </summary>
static class MeitouSkin
{
    #region Atlas Coordinates

    /// <summary>
    /// Uninterrupted rust sheet crop in <c>Kenshi_UI.png</c> (matching <c>MeitouAtlas.Rust</c>).
    /// </summary>
    static readonly PixelRect RustCrop = new(1620, 136, 200, 510);

    /// <summary>
    /// Cropped worn paper interior (<c>MeitouAtlas.PaperInner</c>).
    /// </summary>
    static readonly PixelRect PaperInnerCrop = new(351, 456, 166, 83);

    /// <summary>
    /// Deckled parchment rim (<c>MeitouAtlas.PaperDeckled</c>).
    /// </summary>
    static readonly PixelRect PaperDeckledCrop = new(344, 449, 180, 96);

    /// <summary>
    /// Raised forged button skin (<c>Kenshi_Button1Skin</c> normal, 1px inset to drop the outer black fringe while keeping its bevel).
    /// </summary>
    static readonly PixelRect ButtonRaisedCrop = new(613, 767, 116, 43);

    /// <summary>
    /// Sunken forged button skin (<c>Kenshi_Button1Skin</c> pushed, 1px inset to drop the outer black fringe).
    /// </summary>
    static readonly PixelRect ButtonPressedCrop = new(742, 767, 116, 43);

    /// <summary>
    /// Unchecked and checked <c>Kenshi_TickBoxSkin</c> sprites.
    /// </summary>
    static readonly PixelRect TickOffCrop = new(601, 456, 35, 33), TickOnCrop = new(639, 456, 35, 33);

    /// <summary>
    /// Katana ornament sub-region sitting above <c>Kenshi_NamePanelSkin</c> (<c>0, 580, 330, 65</c>).
    /// </summary>
    static readonly PixelRect KatanaSearchCrop = new(216, 581, 104, 17);

    #endregion

    #region State & Entry Point

    /// <summary>
    /// The install path currently loaded into application resources; avoids redundant reloads.
    /// </summary>
    static string? s_loadedPath;

    /// <summary>
    /// Bitmaps owned by the active skin, disposed when replaced.
    /// </summary>
    static readonly List<Bitmap> OwnedBitmaps = [];

    /// <summary>
    /// Loads <c>Kenshi_UI.png</c> from <paramref name="install"/> (when available) and populates dynamic skin resources on
    /// <see cref="Application.Current"/>. Safe to call again when the user picks a different Kenshi folder.
    /// </summary>
    public static void Apply(GameInstall? install)
    {
        if (Application.Current is not { } app) return;

        string? atlasPath = ResolveAtlasPath(install);
        if (string.Equals(atlasPath, s_loadedPath, StringComparison.OrdinalIgnoreCase)) return;

        s_loadedPath = atlasPath;
        ClearOwned();

        if (atlasPath is null)
        {
            ApplyFallback(app);
            return;
        }

        try
        {
            using var atlas = new Bitmap(atlasPath);
            if (atlas.PixelSize.Width < 1820 || atlas.PixelSize.Height < 820)
            {
                ApplyFallback(app);
                return;
            }

            PopulateFromAtlas(app, atlas);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            ClearOwned();
            ApplyFallback(app);
        }
    }

    /// <summary>
    /// Locates <c>data/gui/gfx/Kenshi_UI.png</c> inside <paramref name="install"/>, null when missing.
    /// </summary>
    static string? ResolveAtlasPath(GameInstall? install)
    {
        if (install is null) return null;

        string path = Path.Combine(install.DataDirectory, "gui", "gfx", "Kenshi_UI.png");
        return File.Exists(path) ? path : null;
    }

    #endregion

    #region Atlas Extraction

    /// <summary>
    /// Extracts every Meitou UI surface from <paramref name="atlas"/> and publishes it to <paramref name="app"/>'s resource dictionary.
    /// </summary>
    static void PopulateFromAtlas(Application app, Bitmap atlas)
    {
        var rustTile = BuildRustTile(atlas);
        var rustBrush = new ImageBrush(rustTile)
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.Fill,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
            SourceRect = RelativeRect.Fill,
            DestinationRect = new RelativeRect(0, 0, rustTile.PixelSize.Width, rustTile.PixelSize.Height, RelativeUnit.Absolute),
        };

        var paperInner = ReadCrop(atlas, PaperInnerCrop);
        double paperLuma = MeanLuminance(paperInner);
        var paperInk = paperLuma < 0.25 ? Color.Parse("#d9ceb8") : Color.Parse("#140806");

        var paperRest = BuildPaperBitmap(atlas, 1.06f, 1.05f, 1.03f);
        var paperHover = BuildPaperBitmap(atlas, 1.15f, 1.14f, 1.11f);
        var paperPressed = BuildPaperBitmap(atlas, 0.94f, 0.93f, 0.91f);

        var forgedRest = BuildTintedCrop(atlas, ButtonRaisedCrop, 0.88f, 0.88f, 0.88f);
        var forgedHover = BuildTintedCrop(atlas, ButtonRaisedCrop, 1.06f, 1.05f, 1.03f);
        var forgedPressed = BuildTintedCrop(atlas, ButtonPressedCrop, 0.96f, 0.95f, 0.93f);
        var forgedSelected = BuildTintedCrop(atlas, ButtonPressedCrop, 1.04f, 0.99f, 0.91f);
        var forgedDanger = BuildTintedCrop(atlas, ButtonRaisedCrop, 1.08f, 0.82f, 0.79f);

        var tickOff = BuildTintedCrop(atlas, TickOffCrop, 0.96f, 0.96f, 0.96f);
        var tickOn = BuildTintedCrop(atlas, TickOnCrop, 1.04f, 1.02f, 0.98f);
        var katana = BuildKatanaBitmap(atlas);

        var res = app.Resources;
        res["PlateSurface"] = rustBrush;
        res["PaperInk"] = new SolidColorBrush(paperInk);
        res["PaperRestBitmap"] = paperRest;
        res["PaperHoverBitmap"] = paperHover;
        res["PaperPressedBitmap"] = paperPressed;
        res["ForgedRestBitmap"] = forgedRest;
        res["ForgedHoverBitmap"] = forgedHover;
        res["ForgedPressedBitmap"] = forgedPressed;
        res["ForgedSelectedBitmap"] = forgedSelected;
        res["ForgedDangerBitmap"] = forgedDanger;
        res["TickOffBitmap"] = tickOff;
        res["TickOnBitmap"] = tickOn;
        res["KatanaBitmap"] = katana;
        res["HasKatana"] = katana is not null;
        res["HasTickBitmaps"] = true;
        res["UseFallbackTick"] = false;
    }

    /// <summary>
    /// Restores the asset-free fallback brushes and clears atlas bitmaps when no Kenshi install is available.
    /// </summary>
    static void ApplyFallback(Application app)
    {
        var res = app.Resources;
        if (res.TryGetResource("PlateGlowFallback", null, out var fallback) && fallback is IBrush brush)
            res["PlateSurface"] = brush;

        res["PaperInk"] = new SolidColorBrush(Color.Parse("#140806"));
        res["PaperRestBitmap"] = null;
        res["PaperHoverBitmap"] = null;
        res["PaperPressedBitmap"] = null;
        res["ForgedRestBitmap"] = null;
        res["ForgedHoverBitmap"] = null;
        res["ForgedPressedBitmap"] = null;
        res["ForgedSelectedBitmap"] = null;
        res["ForgedDangerBitmap"] = null;
        res["TickOffBitmap"] = null;
        res["TickOnBitmap"] = null;
        res["KatanaBitmap"] = null;
        res["HasKatana"] = false;
        res["HasTickBitmaps"] = false;
        res["UseFallbackTick"] = true;
    }

    /// <summary>
    /// Builds a 2x2 mirrored seamless rust tile shaded with the exact <c>MeitouUiShader</c> mode-3 desaturation and umber-plate blend.
    /// </summary>
    static WriteableBitmap BuildRustTile(Bitmap atlas)
    {
        var src = ReadCrop(atlas, RustCrop);
        int sw = src.Width, sh = src.Height;
        int tw = sw * 2, th = sh * 2;
        byte[] dst = new byte[tw * th * 4];

        const float rustMix = 0.65f * 0.62f;
        const float tintAlpha = 0.16f;

        for (int y = 0; y < th; y++)
        {
            int sy = y < sh ? y : (th - 1 - y);
            for (int x = 0; x < tw; x++)
            {
                int sx = x < sw ? x : (tw - 1 - x);
                int si = (sy * sw + sx) * 4;
                float b = src.Pixels[si] / 255f;
                float g = src.Pixels[si + 1] / 255f;
                float r = src.Pixels[si + 2] / 255f;

                float luma = r * 0.299f + g * 0.587f + b * 0.114f;
                float tr = (luma + (r - luma) * 0.38f) * 0.72f;
                float tg = (luma + (g - luma) * 0.38f) * 0.72f;
                float tb = (luma + (b - luma) * 0.38f) * 0.72f;

                float br = 0.114f + (tr - 0.114f) * rustMix;
                float bg = 0.098f + (tg - 0.098f) * rustMix;
                float bb = 0.090f + (tb - 0.090f) * rustMix;

                float fr = br * (1f - tintAlpha) + (15f / 255f) * tintAlpha;
                float fg = bg * (1f - tintAlpha) + (13f / 255f) * tintAlpha;
                float fb = bb * (1f - tintAlpha) + (11f / 255f) * tintAlpha;

                int di = (y * tw + x) * 4;
                dst[di] = ToByte(fb);
                dst[di + 1] = ToByte(fg);
                dst[di + 2] = ToByte(fr);
                dst[di + 3] = 255;
            }
        }

        return Track(CreateBitmap(tw, th, dst));
    }

    /// <summary>
    /// Composites <see cref="PaperInnerCrop"/> under <see cref="PaperDeckledCrop"/> with subtle inner edge wear and brightness tinting.
    /// </summary>
    static WriteableBitmap BuildPaperBitmap(Bitmap atlas, float mulR, float mulG, float mulB)
    {
        var deckled = ReadCrop(atlas, PaperDeckledCrop);
        var inner = ReadCrop(atlas, PaperInnerCrop);
        int w = deckled.Width, h = deckled.Height;
        byte[] dst = new byte[w * h * 4];

        for (int y = 0; y < h; y++)
        {
            int iy = Math.Clamp((int)((y / (float)Math.Max(1, h - 1)) * (inner.Height - 1)), 0, inner.Height - 1);
            for (int x = 0; x < w; x++)
            {
                int ix = Math.Clamp((int)((x / (float)Math.Max(1, w - 1)) * (inner.Width - 1)), 0, inner.Width - 1);
                int di = (y * w + x) * 4;
                int ii = (iy * inner.Width + ix) * 4;

                // Blend deckled parchment over opaque inner paper so edges never leak transparent halos.
                float da = deckled.Pixels[di + 3] / 255f;
                float db = Unpremul(deckled.Pixels[di], da);
                float dg = Unpremul(deckled.Pixels[di + 1], da);
                float dr = Unpremul(deckled.Pixels[di + 2], da);

                float ib = inner.Pixels[ii] / 255f;
                float ig = inner.Pixels[ii + 1] / 255f;
                float ir = inner.Pixels[ii + 2] / 255f;

                float r = (ir * (1f - da) + dr * da) * mulR;
                float g = (ig * (1f - da) + dg * da) * mulG;
                float b = (ib * (1f - da) + db * da) * mulB;

                // Subtle warm wear darkening within 8px of the border (matching paper-wear).
                int edgeDist = Math.Min(Math.Min(x, w - 1 - x), Math.Min(y, h - 1 - y));
                if (edgeDist < 8)
                {
                    float wear = (1f - edgeDist / 8f) * 0.24f;
                    r = r * (1f - wear) + (60f / 255f) * wear;
                    g = g * (1f - wear) + (35f / 255f) * wear;
                    b = b * (1f - wear) + (20f / 255f) * wear;
                }

                dst[di] = ToByte(b);
                dst[di + 1] = ToByte(g);
                dst[di + 2] = ToByte(r);
                dst[di + 3] = 255;
            }
        }

        return Track(CreateBitmap(w, h, dst));
    }

    /// <summary>
    /// Extracts <paramref name="crop"/> from <paramref name="atlas"/> and multiplies its RGB channels while preserving premultiplied alpha.
    /// </summary>
    static WriteableBitmap BuildTintedCrop(Bitmap atlas, PixelRect crop, float mulR, float mulG, float mulB)
    {
        var raw = ReadCrop(atlas, crop);
        byte[] pixels = raw.Pixels;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte a = pixels[i + 3];
            if (a == 0) continue;

            float af = a / 255f;
            pixels[i] = ToByte(Math.Min(af, (pixels[i] / 255f) * mulB));
            pixels[i + 1] = ToByte(Math.Min(af, (pixels[i + 1] / 255f) * mulG));
            pixels[i + 2] = ToByte(Math.Min(af, (pixels[i + 2] / 255f) * mulR));
        }

        return Track(CreateBitmap(raw.Width, raw.Height, pixels));
    }

    /// <summary>
    /// Extracts and alpha-trims the katana silhouette sitting atop <c>Kenshi_NamePanelSkin</c> (matching <c>MeitouAtlas.BuildKatanaTexture</c>).
    /// </summary>
    static WriteableBitmap? BuildKatanaBitmap(Bitmap atlas)
    {
        var raw = ReadCrop(atlas, KatanaSearchCrop);
        int minX = raw.Width, maxX = -1, minY = raw.Height, maxY = -1;
        for (int y = 0; y < raw.Height; y++)
        {
            for (int x = 0; x < raw.Width; x++)
            {
                if (raw.Pixels[(y * raw.Width + x) * 4 + 3] <= 28) continue;

                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX <= minX || maxY <= minY) return null;

        int cw = maxX - minX + 1;
        int ch = maxY - minY + 1;
        byte[] trimmed = new byte[cw * ch * 4];
        for (int y = 0; y < ch; y++)
        {
            for (int x = 0; x < cw; x++)
            {
                int si = ((minY + y) * raw.Width + (minX + x)) * 4;
                int di = (y * cw + x) * 4;
                byte a = raw.Pixels[si + 3];
                if (a == 0) continue;

                // Subtle warm steel highlight so the katana silhouette reads crisply against the dark footer band.
                float af = a / 255f;
                float b = Unpremul(raw.Pixels[si], af);
                float g = Unpremul(raw.Pixels[si + 1], af);
                float r = Unpremul(raw.Pixels[si + 2], af);
                r = MathF.Min(1f, r * 1.45f + 0.16f);
                g = MathF.Min(1f, g * 1.40f + 0.14f);
                b = MathF.Min(1f, b * 1.30f + 0.10f);
                trimmed[di] = ToByte(b * af);
                trimmed[di + 1] = ToByte(g * af);
                trimmed[di + 2] = ToByte(r * af);
                trimmed[di + 3] = a;
            }
        }

        return Track(CreateBitmap(cw, ch, trimmed));
    }

    #endregion

    #region Pixel Helpers

    /// <summary>
    /// Raw BGRA8888 premultiplied pixel buffer cropped from the atlas.
    /// </summary>
    readonly record struct RawCrop(int Width, int Height, byte[] Pixels);

    /// <summary>
    /// Copies <paramref name="rect"/> out of <paramref name="bitmap"/> into a managed BGRA8888 premultiplied byte array.
    /// </summary>
    static RawCrop ReadCrop(Bitmap bitmap, PixelRect rect)
    {
        int stride = rect.Width * 4;
        byte[] pixels = new byte[stride * rect.Height];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(rect, handle.AddrOfPinnedObject(), pixels.Length, stride);
        }
        finally
        {
            handle.Free();
        }

        return new RawCrop(rect.Width, rect.Height, pixels);
    }

    /// <summary>
    /// Creates a BGRA8888 premultiplied <see cref="WriteableBitmap"/> from <paramref name="pixels"/>.
    /// </summary>
    static WriteableBitmap CreateBitmap(int width, int height, byte[] pixels)
    {
        var wb = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = wb.Lock();
        int rowBytes = width * 4;
        if (fb.RowBytes == rowBytes)
        {
            Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
        }
        else
        {
            for (int y = 0; y < height; y++)
                Marshal.Copy(pixels, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
        }

        return wb;
    }

    /// <summary>
    /// Alpha-weighted mean sRGB luminance of <paramref name="crop"/> (for automatic dark-UI paper ink selection).
    /// </summary>
    static double MeanLuminance(RawCrop crop)
    {
        double sum = 0, weight = 0;
        for (int i = 0; i < crop.Pixels.Length; i += 4)
        {
            float a = crop.Pixels[i + 3] / 255f;
            if (a <= 0.01f) continue;

            float b = Unpremul(crop.Pixels[i], a);
            float g = Unpremul(crop.Pixels[i + 1], a);
            float r = Unpremul(crop.Pixels[i + 2], a);
            sum += (0.299 * r + 0.587 * g + 0.114 * b) * a;
            weight += a;
        }

        return weight > 0 ? sum / weight : 0.44;
    }

    /// <summary>
    /// Unpremultiplies one 8-bit colour channel by <paramref name="alpha"/> into <c>0..1</c>.
    /// </summary>
    static float Unpremul(byte channel, float alpha) => alpha > 0.001f ? Math.Clamp((channel / 255f) / alpha, 0f, 1f) : 0f;

    /// <summary>
    /// Clamps <paramref name="v"/> (<c>0..1</c>) to an 8-bit unsigned channel value.
    /// </summary>
    static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    /// <summary>
    /// Records <paramref name="bitmap"/> for disposal on the next skin reload and returns it.
    /// </summary>
    static WriteableBitmap Track(WriteableBitmap bitmap)
    {
        OwnedBitmaps.Add(bitmap);
        return bitmap;
    }

    /// <summary>
    /// Disposes all previously owned bitmaps.
    /// </summary>
    static void ClearOwned()
    {
        foreach (var bmp in OwnedBitmaps) bmp.Dispose();
        OwnedBitmaps.Clear();
    }

    #endregion
}
