using StbImageSharp;

namespace Meitou.Data.Textures;

/// <summary>
/// A decoded texture: one or more mip levels (largest first) of the first image, as RGBA8.
/// </summary>
/// <param name="Source">The DDS file when the texture came from one (for its format and other images).</param>
public sealed record LoadedTexture(IReadOnlyList<RgbaImage> Levels, DdsFile? Source)
{
    /// <summary>
    /// Width of the full-size level in pixels.
    /// </summary>
    public int Width => Levels[0].Width;
    /// <summary>
    /// Height of the full-size level in pixels.
    /// </summary>
    public int Height => Levels[0].Height;
}

/// <summary>
/// Loads the texture files the base game uses: <c>.dds</c> with <see cref="DdsReader"/> / <see cref="DdsDecoder"/>,
/// and <c>.png</c>, <c>.tga</c>, <c>.jpg</c>, <c>.bmp</c> with StbImageSharp (Unlicense OR MIT).
/// </summary>
public static class TextureLoader
{
    /// <summary>
    /// Loads the texture at <paramref name="path"/> (case resolved as on disk): a DDS by its magic, else any image StbImageSharp reads. Only a DDS
    /// has more than one level, and only with <paramref name="allMips"/>.
    /// </summary>
    public static LoadedTexture LoadFile(string path, bool allMips = true)
    {
        var bytes = File.ReadAllBytes(Content.GameFiles.Resolve(path));
        if (bytes.Length >= 4 && BitConverter.ToUInt32(bytes, 0) == DdsReader.Magic)
            return FromDds(DdsReader.Read(bytes), allMips);
        return new LoadedTexture([LoadImage(bytes)], null);
    }

    /// <summary>
    /// Decodes image 0 of <paramref name="dds"/>: every mip level with <paramref name="allMips"/>, else only the full-size one.
    /// </summary>
    public static LoadedTexture FromDds(DdsFile dds, bool allMips = true)
    {
        var levels = new List<RgbaImage>();
        for (int level = 0; level < (allMips ? dds.MipCount : 1); level++)
            levels.Add(DdsDecoder.Decode(dds, 0, level));
        return new LoadedTexture(levels, dds);
    }

    /// <summary>
    /// Decodes a PNG / TGA / JPEG / BMP file at <paramref name="resolvedPath"/> using a pooled file buffer instead of <c>File.ReadAllBytes</c>.
    /// </summary>
    public static RgbaImage LoadImageFile(string resolvedPath)
    {
        using var handle = File.OpenHandle(resolvedPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
        int length = checked((int)RandomAccess.GetLength(handle));
        byte[] buffer = BoundedBytePool.Streaming.Rent(length);
        try
        {
            int read = 0;
            while (read < length)
            {
                int n = RandomAccess.Read(handle, buffer.AsSpan(read, length - read), read);
                if (n == 0) break;
                read += n;
            }
            StbImage.stbi_set_flip_vertically_on_load(0);
            try
            {
                using var stream = new MemoryStream(buffer, 0, read, writable: false);
                var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                return new RgbaImage(image.Width, image.Height, image.Data);
            }
            catch (InvalidOperationException e)
            {
                throw new InvalidDataException(e.Message, e);
            }
        }
        finally
        {
            BoundedBytePool.Streaming.Return(buffer);
        }
    }

    /// <summary>
    /// Decodes a PNG / TGA / JPEG / BMP image to RGBA8, rows top to bottom.
    /// </summary>
    public static RgbaImage LoadImage(byte[] bytes)
    {
        StbImage.stbi_set_flip_vertically_on_load(0);

        try
        {
            var image = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
            return new RgbaImage(image.Width, image.Height, image.Data);
        }
        catch (InvalidOperationException e)
        {
            throw new InvalidDataException(e.Message, e);
        }
    }
}