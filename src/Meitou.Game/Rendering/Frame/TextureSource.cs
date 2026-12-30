using System.Buffers.Binary;
using Meitou.Content;
using Meitou.Data.Textures;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// A resolved texture and the dimensions and DDS offsets needed to reserve an image before reading its pixels.
/// </summary>
sealed record TextureSource(string Path, int Width, int Height, DdsFile? Layout)
{
    /// <summary>
    /// Reads only the header on a streaming worker. Some DDS files have other extensions.
    /// </summary>
    public static TextureSource Read(string name)
    {
        string path = GameFiles.Resolve(name);
        using var file = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        file.ReadExactly(magic);

        if (BinaryPrimitives.ReadUInt32LittleEndian(magic) == DdsReader.Magic)
        {
            var layout = DdsReader.ReadLayout(file.SafeFileHandle);
            return new TextureSource(path, layout.Width, layout.Height, layout);
        }

        file.Position = 0;
        var info = StbImageSharp.ImageInfo.FromStream(file) ?? throw new InvalidDataException("Invalid image header.");
        return new TextureSource(path, info.Width, info.Height, null);
    }
}
