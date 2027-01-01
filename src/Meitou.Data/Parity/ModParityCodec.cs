using System.Text;

namespace Meitou.Data.Parity;

/// <summary>
/// How a <see cref="ModParityManifest"/> is written and read: a version byte, then its parts with little-endian numbers and length-prefixed UTF-8
/// text. What a peer sends is read with limits and its names checked (<see cref="IsSafeName"/>), since a name ends up in a <c>mods.cfg</c> line.
/// </summary>
static class ModParityCodec
{
    /// <summary>
    /// The format's version, the first byte.
    /// </summary>
    const byte Version = 1;

    /// <summary>
    /// The most bytes a manifest read from a peer may have.
    /// </summary>
    const int MaxEncodedBytes = 4 * 1024 * 1024;

    /// <summary>
    /// The manifest as bytes; <paramref name="withWorkshopIds"/> false leaves the Workshop ids out (the bytes the hash is made of).
    /// </summary>
    public static byte[] Encode(ModParityManifest manifest, bool withWorkshopIds)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            bool offers = withWorkshopIds && manifest.Packages.Count > 0;
            w.Write(offers ? (byte)2 : Version);
            w.Write(manifest.Engine);
            WriteConfig(w, manifest.Config);
            w.Write(manifest.Mods.Count);
            foreach (var mod in manifest.Mods) WriteEntry(w, mod, withWorkshopIds);

            w.Write(manifest.CodeEdits.Count);
            foreach (var edit in manifest.CodeEdits) w.Write(edit);

            if (offers)
            {
                foreach (var mod in manifest.Mods)
                {
                    var package = manifest.Packages.GetValueOrDefault(mod.Name);
                    w.Write(package?.Size ?? 0);
                    if (package is not null) w.Write(package.Digest);
                }
            }
        }

        return stream.ToArray();
    }

    /// <summary>
    /// The settings, by key in ordinal order.
    /// </summary>
    static void WriteConfig(BinaryWriter w, IReadOnlyDictionary<string, string> config)
    {
        w.Write(config.Count);
        foreach (var (key, value) in config.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            w.Write(key);
            w.Write(value);
        }
    }

    /// <summary>
    /// One entry.
    /// </summary>
    static void WriteEntry(BinaryWriter w, ModParityEntry entry, bool withWorkshopIds)
    {
        w.Write(entry.Name);
        w.Write((byte)entry.Kind);
        w.Write(withWorkshopIds ? entry.WorkshopId : 0UL);
        w.Write(entry.HasCode);
        w.Write(entry.DataDigest);
        WriteGroup(w, entry.Level);
        WriteGroup(w, entry.Collision);
        WriteFiles(w, entry.Scripts);
        WriteFiles(w, entry.Code);
    }

    /// <summary>
    /// A file group.
    /// </summary>
    static void WriteGroup(BinaryWriter w, ModFileGroup group)
    {
        w.Write(group.Count);
        w.Write(group.Digest);
    }

    /// <summary>
    /// A list of files.
    /// </summary>
    static void WriteFiles(BinaryWriter w, IReadOnlyList<ModFileDigest> files)
    {
        w.Write(files.Count);
        foreach (var file in files)
        {
            w.Write(file.Path);
            w.Write(file.Digest);
        }
    }

    /// <summary>
    /// Reads a manifest; false with the problem when it is not one.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> bytes, out ModParityManifest? manifest, out string? problem)
    {
        manifest = null;
        problem = null;
        if (bytes.Length > MaxEncodedBytes)
        {
            problem = "the manifest is too large";
            return false;
        }

        try
        {
            using var stream = new MemoryStream(bytes.ToArray());
            using var r = new BinaryReader(stream, Encoding.UTF8);
            manifest = Read(r);
            return true;
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or FormatException or ArgumentException or OverflowException)
        {
            problem = e.Message;
            return false;
        }
    }

    /// <summary>
    /// The manifest of the reader's bytes.
    /// </summary>
    static ModParityManifest Read(BinaryReader r)
    {
        byte version = r.ReadByte();
        if (version is not (Version or 2)) throw new InvalidDataException("another manifest version");

        string engine = Text(r);
        var config = ReadConfig(r);
        int count = Count(r, ModParityManifest.MaxMods);
        var mods = new List<ModParityEntry>(count);
        for (int i = 0; i < count; i++) mods.Add(ReadEntry(r));

        int edits = Count(r, ModParityManifest.MaxSmallLists);
        var codeEdits = new List<string>(edits);
        for (int i = 0; i < edits; i++) codeEdits.Add(Text(r));

        var packages = new Dictionary<string, ModPackage>(StringComparer.Ordinal);
        if (version == 2)
        {
            foreach (var mod in mods)
            {
                long size = r.ReadInt64();
                if (size == 0) continue;

                string digest = Text(r);
                if (size is < 0 or > ModPackage.MaxBytes || !ModPackage.ValidDigest(digest) || !ModPackage.Eligible(mod))
                    throw new InvalidDataException("invalid mod package");

                packages.Add(mod.Name, new(digest, size));
            }
        }

        if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("bytes after the manifest");
        if (mods.Select(m => m.Name).Distinct(StringComparer.Ordinal).Count() != mods.Count) throw new InvalidDataException("a mod is listed twice");

        return new ModParityManifest(engine, config, mods, codeEdits) { Packages = packages };
    }

    /// <summary>
    /// The settings.
    /// </summary>
    static SortedDictionary<string, string> ReadConfig(BinaryReader r)
    {
        int count = Count(r, ModParityManifest.MaxSmallLists);
        var config = new SortedDictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            if (!config.TryAdd(Text(r), Text(r))) throw new InvalidDataException("a setting is listed twice");
        }

        return config;
    }

    /// <summary>
    /// One entry; its name is checked.
    /// </summary>
    static ModParityEntry ReadEntry(BinaryReader r)
    {
        string name = Text(r);
        var kind = (ModParityKind)r.ReadByte();
        if (kind > ModParityKind.Mod || !IsSafeName(name)) throw new InvalidDataException("an unsafe mod name");

        ulong workshopId = r.ReadUInt64();
        bool hasCode = r.ReadBoolean();
        string data = Text(r);
        var level = ReadGroup(r);
        var collision = ReadGroup(r);
        return new ModParityEntry(name, kind, workshopId, hasCode, data, level, collision, ReadFiles(r), ReadFiles(r));
    }

    /// <summary>
    /// A file group.
    /// </summary>
    static ModFileGroup ReadGroup(BinaryReader r) => new(Count(r, int.MaxValue), Text(r));

    /// <summary>
    /// A list of files: paths in ordinal order, none twice.
    /// </summary>
    static List<ModFileDigest> ReadFiles(BinaryReader r)
    {
        int count = Count(r, ModParityManifest.MaxFiles);
        var files = new List<ModFileDigest>(count);
        for (int i = 0; i < count; i++)
        {
            var file = new ModFileDigest(Text(r), Text(r));
            if (files.Count > 0 && string.CompareOrdinal(files[^1].Path, file.Path) >= 0) throw new InvalidDataException("files out of order");

            files.Add(file);
        }

        return files;
    }

    /// <summary>
    /// A count, at most <paramref name="max"/>.
    /// </summary>
    static int Count(BinaryReader r, int max)
    {
        int count = r.ReadInt32();
        if (count < 0 || count > max) throw new InvalidDataException("a list is too long");

        return count;
    }

    /// <summary>
    /// A string, at most <see cref="ModParityManifest.MaxTextBytes"/> bytes.
    /// </summary>
    static string Text(BinaryReader r)
    {
        string text = r.ReadString();
        if (Encoding.UTF8.GetByteCount(text) > ModParityManifest.MaxTextBytes) throw new InvalidDataException("a text is too long");

        return text;
    }

    /// <summary>
    /// Whether <paramref name="name"/> can be a mod's name in a <c>mods.cfg</c> line and a folder name: not empty, no control character, no path
    /// separator or character a file name cannot hold, and not one that makes the line a comment (<c>#</c>, <c>/</c>, <c>;</c>) or a relative path.
    /// </summary>
    public static bool IsSafeName(string name) =>
        name.Length > 0 && name[0] is not ('#' or '/' or ';' or '.') && !name.Any(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c));
}
