using Meitou.Content;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Packs separate unpacked standard PBR textures (<c>*_ao</c>/<c>*_occlusion</c>, <c>*_roughness</c> or <c>*_gloss</c>, and
/// <c>*_metallic</c>/<c>*_metalness</c>) into one RGBA8 ORM texture (<c>R</c> = AO, <c>G</c> = Roughness, <c>B</c> = Metallic, <c>A</c> = 255) on
/// a <see cref="WorldTextureCache"/> worker thread so separate-map exports from Blender/Substance/PolyHaven share the exact same GPU ORM slot with
/// zero extra shader binds or variants.
/// </summary>
static class PbrTexturePack
{
    /// <summary>Synthetic cache-key prefix recognized by <see cref="WorldTextureCache"/>.</summary>
    public const string Prefix = "meitou:pbr-pack|";

    /// <summary>Whether <paramref name="name"/> is a packed separate-map PBR texture key.</summary>
    public static bool IsPackKey(string? name) => name is not null && name.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// Builds the cache/load key for a set of separate PBR maps (or returns <see cref="PbrSidecarSet.PackedPath"/> directly when already packed).
    /// </summary>
    public static string? KeyFor(PbrSidecarSet? set)
    {
        if (set is null) return null;
        if (set.PackedPath is not null) return set.PackedPath;
        if (set.AoPath is null && set.RoughPath is null && set.MetalPath is null) return null;

        return $"{Prefix}{set.AoPath ?? ""}|{set.RoughPath ?? ""}|{(set.RoughIsGloss ? "1" : "0")}|{set.MetalPath ?? ""}";
    }

    /// <summary>Estimates file bytes of all constituent maps for <see cref="WorldTextureCache"/> VRAM guard accounting.</summary>
    public static long EstimateBytes(string packKey)
    {
        var (ao, rough, _, metal) = Parse(packKey);
        long total = 0;
        if (ao is not null && File.Exists(ao)) total += new FileInfo(ao).Length;
        if (rough is not null && File.Exists(rough)) total += new FileInfo(rough).Length;
        if (metal is not null && File.Exists(metal)) total += new FileInfo(metal).Length;
        return Math.Max(total, 64 * 1024);
    }

    /// <summary>Decodes each present map on a worker thread and packs them into one RGBA8 ORM <see cref="LoadedTexture"/>.</summary>
    public static LoadedTexture LoadOrm(string packKey)
    {
        var (aoPath, roughPath, roughIsGloss, metalPath) = Parse(packKey);
        var aoImg = DecodeSingle(aoPath);
        var roughImg = DecodeSingle(roughPath);
        var metalImg = DecodeSingle(metalPath);

        int w = Math.Max(1, Math.Max(aoImg?.Width ?? 0, Math.Max(roughImg?.Width ?? 0, metalImg?.Width ?? 0)));
        int h = Math.Max(1, Math.Max(aoImg?.Height ?? 0, Math.Max(roughImg?.Height ?? 0, metalImg?.Height ?? 0)));
        var dst = new byte[w * h * 4];

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                dst[o] = aoImg is null ? (byte)255 : SampleRed(aoImg, x, y, w, h);
                byte rVal = roughImg is null ? (byte)204 : SampleRed(roughImg, x, y, w, h);
                dst[o + 1] = roughIsGloss && roughImg is not null ? (byte)(255 - rVal) : rVal;
                dst[o + 2] = metalImg is null ? (byte)0 : SampleRed(metalImg, x, y, w, h);
                dst[o + 3] = 255;
            }
        }

        return new LoadedTexture([new RgbaImage(w, h, dst)], null);
    }

    /// <summary>Parses a <see cref="Prefix"/> key back into its three optional file paths and gloss flag.</summary>
    static (string? Ao, string? Rough, bool RoughIsGloss, string? Metal) Parse(string key)
    {
        string[] parts = key[Prefix.Length..].Split('|');
        string? ao = parts.Length > 0 && parts[0].Length > 0 ? parts[0] : null;
        string? rough = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null;
        bool isGloss = parts.Length > 2 && parts[2] == "1";
        string? metal = parts.Length > 3 && parts[3].Length > 0 ? parts[3] : null;
        return (ao, rough, isGloss, metal);
    }

    /// <summary>Decodes one DDS, PNG or TGA file into RGBA8 level-0 pixels (null when absent).</summary>
    static RgbaImage? DecodeSingle(string? path)
    {
        if (path is null) return null;
        string resolved = GameFiles.Resolve(path);
        using var file = File.OpenHandle(resolved, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
        Span<byte> magic = stackalloc byte[4];
        if (RandomAccess.Read(file, magic, 0) == 4
            && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(magic) == DdsReader.Magic)
        {
            var dds = DdsReader.ReadKept(file, static w => w, out _, Data.BoundedBytePool.Streaming);
            try
            {
                var loaded = TextureLoader.FromDds(dds, allMips: false);
                return loaded.Levels.Count > 0 ? loaded.Levels[0] : null;
            }
            finally
            {
                Data.BoundedBytePool.Streaming.Return(dds.Data);
            }
        }

        return TextureLoader.LoadImageFile(resolved);
    }

    /// <summary>Reads the red/greyscale channel of <paramref name="mip"/> at normalized pixel <c>(x/w, y/h)</c>.</summary>
    static byte SampleRed(RgbaImage mip, int x, int y, int dstW, int dstH)
    {
        int sx = mip.Width == dstW ? x : (int)((long)x * mip.Width / dstW);
        int sy = mip.Height == dstH ? y : (int)((long)y * mip.Height / dstH);
        return mip.Pixels[(sy * mip.Width + sx) * 4];
    }
}
