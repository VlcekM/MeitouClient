using System.Security.Cryptography;
using System.Text;
using Meitou.Content;

namespace Meitou.Data.Parity;

/// <summary>
/// A data mod's complete download, including assets the simulation does not hash. The digest covers the sorted paths, lengths and file bytes.
/// </summary>
public sealed record ModPackage(string Digest, long Size)
{
    /// <summary>
    /// Bound both network input and disk use per package. The format is uncompressed.
    /// </summary>
    public const long MaxBytes = 8L << 30;

    /// <summary>
    /// Maximum entries, including the root .mod.
    /// </summary>
    const int MaxEntries = 65536;

    /// <summary>
    /// Data formats accepted from a remote host. Exclude scripts, plugins, manifests, path rebindings and shader programs.
    /// Locale overrides could replace the wording of a subsequent download warning, so those stay out too.
    /// </summary>
    static readonly HashSet<string> Assets = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xml", ".zone", ".level", ".mesh", ".skeleton", ".dds", ".tga", ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff",
        ".wav", ".ogg", ".bnk", ".wem", ".physx", ".hkx", ".height", ".raw", ".collision",
    };

    /// <summary>
    /// A valid content address is exactly one lowercase SHA-256 digest.
    /// </summary>
    public static bool ValidDigest(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitLower);

    /// <summary>
    /// Only data mods can use the remote source.
    /// </summary>
    public static bool Eligible(ModParityEntry entry) =>
        entry.Kind == ModParityKind.Mod && !entry.HasCode && entry.Scripts.Count == 0 && entry.Code.Count == 0 && SafePart(entry.Name);

    /// <summary>
    /// A path component on all supported systems, excluding Windows devices, streams, aliases and relative paths.
    /// </summary>
    static bool SafePart(string part)
    {
        if (!ModParityCodec.IsSafeName(part) || part.Length > 240 || part.EndsWith(' ') || part.EndsWith('.')) return false;

        string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$") return false;

        return !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
            && "0123456789¹²³".Contains(stem[3]));
    }

    /// <summary>
    /// The same path policy when publishing and unpacking. Only the expected .mod can be loaded as data.
    /// </summary>
    static void Check(string path, string name)
    {
        if (path.Length > 768 || !path.Split('/').All(SafePart)) throw new InvalidDataException("Unsafe package path.");
        if (path == name + ".mod" || Assets.Contains(Path.GetExtension(path))) return;

        throw new InvalidDataException("Unsupported mod file.");
    }

    /// <summary>
    /// Builds a reproducible snapshot, or only computes its address when no destination is given.
    /// </summary>
    public static ModPackage Pack(ModInfo mod, Stream? destination = null, CancellationToken cancel = default)
    {
        if (mod.HasCode || File.GetAttributes(mod.Folder).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Cannot package a plugin or link.");

        using var sha = SHA256.Create();
        using var output = new CryptoStream(destination ?? Stream.Null, sha, CryptoStreamMode.Write, leaveOpen: true);
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        long total = 0;
        int count = 0;
        bool root = false;
        byte[] buffer = new byte[128 * 1024];
        foreach (var file in ModFolderDigests.FilesOf(mod.Folder))
        {
            cancel.ThrowIfCancellationRequested();
            string path = file.Path;
            if (Path.GetExtension(path).ToLowerInvariant() is ".info" or ".txt" or ".md") continue;

            Check(path, mod.Name);
            root |= path == mod.Name + ".mod";
            using var input = File.OpenRead(file.Full);
            byte[] bytes = Encoding.UTF8.GetBytes(path);
            long length = input.Length;
            total = checked(total + bytes.Length + 12 + length);
            if (++count > MaxEntries || total > MaxBytes) throw new InvalidDataException("Mod too large.");

            writer.Write(bytes.Length);
            writer.Write(bytes);
            writer.Write(length);
            Copy(input, output, length, buffer, cancel);
        }

        if (!root) throw new InvalidDataException("Missing mod file.");

        output.FlushFinalBlock();
        return new(Convert.ToHexStringLower(sha.Hash!), total);
    }

    /// <summary>
    /// Unpacks into a fresh staging directory. No archive entry can create a link, overwrite a file or select the destination root.
    /// </summary>
    public void Extract(Stream input, string name, string staging, CancellationToken cancel)
    {
        if (Size is <= 0 or > MaxBytes || input.Length != Size) throw new InvalidDataException("Wrong package size.");

        input.Position = 0;
        using var reader = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
        var utf8 = new UTF8Encoding(false, true);
        byte[] buffer = new byte[128 * 1024];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (input.Position < Size)
        {
            int bytes = reader.ReadInt32();
            if (bytes is <= 0 or > 3072) throw new InvalidDataException("Invalid package path length.");

            string path = utf8.GetString(reader.ReadBytes(bytes));
            Check(path, name);
            long length = reader.ReadInt64();
            if (!seen.Add(path) || seen.Count > MaxEntries || length < 0 || length > Size - input.Position)
                throw new InvalidDataException("Invalid package entry.");

            string file = Path.Combine(staging, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
            Copy(input, output, length, buffer, cancel);
        }
    }

    /// <summary>
    /// Copies exactly one bounded entry, even for files larger than memory.
    /// </summary>
    static void Copy(Stream input, Stream output, long remaining, byte[] buffer, CancellationToken cancel)
    {
        while (remaining > 0)
        {
            cancel.ThrowIfCancellationRequested();
            int count = (int)Math.Min(remaining, buffer.Length);
            input.ReadExactly(buffer.AsSpan(0, count));
            output.Write(buffer, 0, count);
            remaining -= count;
        }
    }
}
