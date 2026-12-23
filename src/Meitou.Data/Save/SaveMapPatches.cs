using System.Buffers.Binary;
using System.Text;
using Meitou.Data.World;

namespace Meitou.Data.Save;

/// <summary>
/// The map patches of a save (Meitou-only, docs/game/map-patches.md), kept in <see cref="SaveFolder.MapPatchesName"/> beside the original's files,
/// which are not touched. Little-endian: the magic <c>MMAP</c>, the format (int32, 1), the patch count (int32), then each patch, each map's in its
/// force order, paint first, then biome, then area: its kind (one byte, <see cref="MapKind"/>), its id (<see cref="SavePatchParts.WriteText"/>), its
/// biome (the same, a biome patch only), its first column and row, columns and rows (int32 each), whether every sample applies (one byte, 1 or 0),
/// the samples (uint32 each, row-major), and when not every one applies a bit per sample marking those that do. A file that is missing reads as no
/// patches; one that is unreadable or of another format as null.
/// </summary>
public static class SaveMapPatches
{
    /// <summary>
    /// The file's first four bytes.
    /// </summary>
    static ReadOnlySpan<byte> Magic => "MMAP"u8;

    /// <summary>
    /// The file format this code writes and reads: 1 (paint, biome, area) or 2 (adds clear patches and virtual zone origin).
    /// </summary>
    const int Format = 1, Format2 = 2;

    /// <summary>
    /// The most patches a file may hold for each map.
    /// </summary>
    public const int MaxPatches = SaveTerrainPatches.MaxPatches;

    /// <summary>
    /// The maps in format 1 and format 2 file order.
    /// </summary>
    static readonly MapKind[] KindsV1 = [MapKind.Paint, MapKind.Biome, MapKind.Area];
    static readonly MapKind[] KindsV2 = [MapKind.Paint, MapKind.Biome, MapKind.Area, MapKind.Clear];

    #region Writing

    /// <summary>
    /// The file of <paramref name="maps"/>; null for none, so a save without map patches has no file.
    /// </summary>
    public static byte[]? Write(GroundMaps maps)
    {
        if (maps.IsEmpty) return null;

        bool v2 = maps.HasOrigin || !maps.Clear.IsEmpty;
        var kinds = v2 ? KindsV2 : KindsV1;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(v2 ? Format2 : Format);
        writer.Write(kinds.Sum(k => maps[k].Count));
        foreach (var kind in kinds)
        {
            foreach (var patch in maps[kind].All) WritePatch(writer, patch);
        }

        if (v2)
        {
            writer.Write(maps.OriginZoneX);
            writer.Write(maps.OriginZoneZ);
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// One patch.
    /// </summary>
    static void WritePatch(BinaryWriter writer, MapPatch patch)
    {
        writer.Write((byte)patch.Kind);
        SavePatchParts.WriteText(writer, patch.Id);
        if (patch.Biome is { } biome) SavePatchParts.WriteText(writer, biome);
        foreach (int part in (int[])[patch.Column0, patch.Row0, patch.Columns, patch.Rows]) writer.Write(part);
        writer.Write(patch.OwnsAll ? (byte)1 : (byte)0);
        foreach (uint sample in patch.Samples) writer.Write(sample);
        if (!patch.OwnsAll) writer.Write(SavePatchParts.OwnedBits(patch));
    }

    #endregion

    #region Reading

    /// <summary>
    /// The patches in <paramref name="file"/>: none when it is null, null when it cannot be read.
    /// </summary>
    public static GroundMaps? Read(byte[]? file)
    {
        if (file is null) return GroundMaps.Empty;

        try
        {
            return ReadFile(file);
        }
        catch (Exception e) when (e is EndOfStreamException or ArgumentException or InvalidDataException or DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>
    /// The patches of a file; throws where it breaks off, holds too many patches of a map or a patch out of bounds.
    /// </summary>
    static GroundMaps ReadFile(byte[] file)
    {
        if (file.Length < 12 || !file.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException("not a map patch file");
        int format = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
        if (format != Format && format != Format2) throw new InvalidDataException("another format");

        var maxKind = format == Format2 ? MapKind.Clear : MapKind.Area;
        int kindCount = format == Format2 ? KindsV2.Length : KindsV1.Length;
        using var reader = new BinaryReader(new MemoryStream(file, 8, file.Length - 8));
        int count = reader.ReadInt32();
        if (count < 0 || count > MaxPatches * kindCount) throw new InvalidDataException($"{count} patches");

        var maps = GroundMaps.Empty;
        for (int k = 0; k < count; k++)
        {
            var patch = ReadPatch(reader, maxKind);
            var set = maps[patch.Kind].With(patch);
            if (set.Count > MaxPatches) throw new InvalidDataException($"more than {MaxPatches} {patch.Kind} patches");

            maps = maps.With(set);
        }

        if (format == Format2)
        {
            const int maxOriginZones = 1_000_000;
            int ox = reader.ReadInt32(), oz = reader.ReadInt32();
            if (Math.Abs((long)ox) > maxOriginZones || Math.Abs((long)oz) > maxOriginZones)
                throw new InvalidDataException($"origin ({ox}, {oz}) out of bounds");
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException("trailing bytes in map patch file");
            maps = maps.WithOrigin(ox, oz);
        }

        return maps;
    }

    /// <summary>
    /// One patch.
    /// </summary>
    static MapPatch ReadPatch(BinaryReader reader, MapKind maxKind)
    {
        byte kindByte = reader.ReadByte();
        if (kindByte > (byte)maxKind) throw new InvalidDataException($"map kind {kindByte}");

        var kind = (MapKind)kindByte;
        string id = SavePatchParts.ReadText(reader, GridPatch.MaxIdBytes);
        string? biome = kind == MapKind.Biome ? SavePatchParts.ReadText(reader, MapPatch.MaxBiomeBytes) : null;
        int column0 = reader.ReadInt32(), row0 = reader.ReadInt32(), columns = reader.ReadInt32(), rows = reader.ReadInt32();
        int maxSide = MapPatch.MaxSide(kind);
        if (columns < 1 || columns > maxSide || rows < 1 || rows > maxSide) throw new InvalidDataException("a patch too big");

        bool ownsAll = reader.ReadByte() == 1;
        var samples = new uint[columns * rows];
        for (int k = 0; k < samples.Length; k++) samples[k] = reader.ReadUInt32();

        var owned = ownsAll ? null : SavePatchParts.ReadOwned(reader, samples.Length);
        return new MapPatch(kind, id, column0, row0, columns, rows, samples, owned, biome);
    }

    #endregion
}
