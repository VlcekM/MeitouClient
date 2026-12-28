using System.Buffers.Binary;
using Meitou.Content;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// A set of separate PBR maps that share one RGBA8 ORM texture. Workers read the headers first so the cache can reserve the output mip chain
/// before allocating it, then decode one source at a time into the requested level.
/// </summary>
sealed class PbrTexturePack
{
    #region Cache keys

    /// <summary>
    /// Synthetic cache-key prefix recognized by <see cref="WorldTextureCache"/>.
    /// </summary>
    const string Prefix = "meitou:pbr-pack|";

    /// <summary>
    /// Whether <paramref name="name"/> is a packed separate-map PBR texture key.
    /// </summary>
    public static bool IsPackKey(string? name) => name is not null && name.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// Builds the cache key for separate maps, returning a ready-made mask directly.
    /// </summary>
    public static string? KeyFor(PbrSidecarSet? set)
    {
        if (set is null) return null;
        if (set.PackedPath is not null) return set.PackedPath;
        if (set.AoPath is null && set.RoughPath is null && set.MetalPath is null) return null;

        return $"{Prefix}{set.AoPath ?? ""}|{set.RoughPath ?? ""}|{(set.RoughIsGloss ? "1" : "0")}|{set.MetalPath ?? ""}";
    }

    #endregion

    #region Source headers

    /// <summary>
    /// Maximum side of a generated 2D mask. The source and destination RGBA8 byte counts must also fit a managed array.
    /// </summary>
    const int MaxSide = 16384;

    /// <summary>
    /// A resolved source file and its DDS surface offsets when available.
    /// </summary>
    sealed record Source(string Path, DdsFile? Layout);

    /// <summary>
    /// AO, roughness or gloss, and metallic in output channel order.
    /// </summary>
    readonly Source?[] _maps = new Source?[3];

    /// <summary>
    /// A gloss map has to be inverted to give roughness.
    /// </summary>
    readonly bool _roughIsGloss;

    /// <summary>
    /// Largest source width before texture quality and streaming.
    /// </summary>
    public int Width { get; private set; }

    /// <summary>
    /// Largest source height before texture quality and streaming.
    /// </summary>
    public int Height { get; private set; }

    /// <summary>
    /// Reads the source dimensions without decoding pixels or reading complete files.
    /// </summary>
    public PbrTexturePack(string key)
    {
        string[] parts = key[Prefix.Length..].Split('|');
        if (parts.Length != 4) throw new InvalidDataException("Invalid PBR texture key.");

        _maps[0] = ReadSource(parts[0]);
        _maps[1] = ReadSource(parts[1]);
        _roughIsGloss = parts[2] == "1";
        _maps[2] = ReadSource(parts[3]);
        if (Width == 0) throw new InvalidDataException("Empty PBR texture set.");
    }

    /// <summary>
    /// DDS files are recognized by their magic, as in the regular world texture loader. PNG and TGA use the image decoder's header reader.
    /// </summary>
    Source? ReadSource(string name)
    {
        if (name.Length == 0) return null;

        string path = GameFiles.Resolve(name);
        using var file = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        file.ReadExactly(magic);
        DdsFile? layout = null;
        int width, height;

        if (BinaryPrimitives.ReadUInt32LittleEndian(magic) == DdsReader.Magic)
        {
            layout = DdsReader.ReadLayout(file.SafeFileHandle);
            if (layout.IsVolume || layout.IsCubemap || layout.ImageCount != 1)
                throw new InvalidDataException("Expected a single 2D PBR texture.");

            (width, height) = (layout.Width, layout.Height);
        }
        else
        {
            file.Position = 0;
            var info = StbImageSharp.ImageInfo.FromStream(file) ?? throw new InvalidDataException("Invalid PBR image header.");
            (width, height) = (info.Width, info.Height);
        }

        if (width is <= 0 or > MaxSide || height is <= 0 or > MaxSide)
            throw new InvalidDataException($"Invalid PBR map dimensions {width}x{height}.");

        Width = Math.Max(width, Width);
        Height = Math.Max(height, Height);
        return new Source(path, layout);
    }

    #endregion

    #region Packing

    /// <summary>
    /// A 4K RGBA8 source alone takes 64 MiB. Keep large decodes to two workers, including PNG and TGA sources needed at lean quality.
    /// The VRAM reservation bounds the destination, which can be much smaller than the source.
    /// </summary>
    static readonly SemaphoreSlim LargeDecodes = new(2, 2);

    /// <summary>
    /// The output size at the top level selected by the cache.
    /// </summary>
    public (int Width, int Height) SizeAt(int drop) => (Math.Max(1, Width >> drop), Math.Max(1, Height >> drop));

    /// <summary>
    /// Packs the requested level on a worker. Missing channels default to full AO, roughness 0.8 and no metal. Alpha is opaque.
    /// </summary>
    public TextureData LoadOrm(int drop)
    {
        if (Width * Height < 4096 * 4096) return Pack(drop);

        LargeDecodes.Wait();
        try
        {
            return Pack(drop);
        }
        finally
        {
            LargeDecodes.Release();
        }
    }

    /// <summary>
    /// Fills one channel at a time so each source can be collected before the next decode.
    /// </summary>
    TextureData Pack(int drop)
    {
        var (w, h) = SizeAt(drop);
        byte[] pixels = new byte[checked(w * h * 4)];
        var destination = new RgbaImage(w, h, pixels);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
            pixels[i + 1] = 204;
            pixels[i + 3] = 255;
        }

        for (int c = 0; c < _maps.Length; c++)
        {
            if (_maps[c] is { } source) CopyChannel(source, destination, c, c == 1 && _roughIsGloss);
        }

        var image = new LoadedTexture([destination], null);
        return new TextureData(image, null, drop, Width, Height, Droppable: Width > 1 || Height > 1);
    }

    /// <summary>
    /// Only one decoded source is live alongside the destination. A source may be smaller than the other two maps.
    /// </summary>
    static void CopyChannel(Source source, RgbaImage dst, int channel, bool invert)
    {
        var src = source.Layout is { } layout
            ? ReadMip(source.Path, layout, dst.Width, dst.Height)
            : TextureLoader.LoadImageFile(source.Path);

        int offset = channel;
        for (int y = 0; y < dst.Height; y++)
        {
            for (int x = 0; x < dst.Width; x++)
            {
                byte red = SampleRed(src, x, y, dst.Width, dst.Height);
                dst.Pixels[offset] = invert ? (byte)(255 - red) : red;
                offset += 4;
            }
        }
    }

    /// <summary>
    /// Reads only the smallest stored DDS level that covers the destination, or the top level when already smaller.
    /// </summary>
    static RgbaImage ReadMip(string path, DdsFile layout, int width, int height)
    {
        var surface = layout.Surface(0, 0);
        foreach (var level in layout.Surfaces)
        {
            if (level.Width < width || level.Height < height) break;
            surface = level;
        }

        using var file = File.OpenRead(path);
        file.Position = surface.Offset;
        byte[] bytes = Data.BoundedBytePool.Streaming.Rent(surface.Length);
        try
        {
            var data = bytes.AsSpan(0, surface.Length);
            file.ReadExactly(data);
            var image = new RgbaImage(surface.Width, surface.Height);
            DdsDecoder.Decode(layout.Format, layout.Masks, data, surface.Width, surface.Height, image.Pixels);
            return image;
        }
        finally
        {
            Data.BoundedBytePool.Streaming.Return(bytes);
        }
    }

    /// <summary>
    /// Takes the red or greyscale channel, averaging the covered texels when a source has no suitable stored mip.
    /// </summary>
    static byte SampleRed(RgbaImage src, int x, int y, int width, int height)
    {
        if (src.Width == width && src.Height == height) return src.Pixels[(y * width + x) * 4];

        int x0 = x * src.Width / width, x1 = Math.Max(x0 + 1, (x + 1) * src.Width / width);
        int y0 = y * src.Height / height, y1 = Math.Max(y0 + 1, (y + 1) * src.Height / height);
        long sum = 0;
        for (int row = y0; row < y1; row++)
        {
            for (int col = x0; col < x1; col++) sum += src.Pixels[(row * src.Width + col) * 4];
        }

        return (byte)(sum / ((y1 - y0) * (x1 - x0)));
    }

    #endregion
}
