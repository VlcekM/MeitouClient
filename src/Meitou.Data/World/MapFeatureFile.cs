using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Meitou.Content;

namespace Meitou.Data.World;

/// <summary>
/// <c>data/newland/land/features.dat</c> (magic <c>MF01</c>): the map features (rocks, cliffs and other large
/// meshes, FCS MAP_FEATURES records) placed in each zone. Layout in docs/formats/zones.md.
/// </summary>
public sealed class MapFeatureFile
{
    /// <summary>
    /// The file's path under the data folder.
    /// </summary>
    public const string RelativePath = "newland/land/features.dat";
    /// <summary>
    /// The file's first four bytes, <c>MF01</c>.
    /// </summary>
    static readonly byte[] Magic = "MF01"u8.ToArray();

    /// <summary>
    /// Placements per zone; index <c>y * 64 + x</c> (<see cref="ZoneOf"/>). Zones without features are empty.
    /// </summary>
    public List<List<MapFeature>> Zones { get; } = [];

    /// <summary>
    /// The zone of index <paramref name="index"/> in <see cref="Zones"/>.
    /// </summary>
    public static ZoneCoordinate ZoneOf(int index) => new(index % WorldLayout.ZoneCount, index / WorldLayout.ZoneCount);

    /// <summary>
    /// Every placement with its zone, zone by zone.
    /// </summary>
    public IEnumerable<(ZoneCoordinate Zone, MapFeature Feature)> All()
    {
        // By index: an edit (Set) replaces a zone's list while another thread goes through the zones.
        for (int i = 0; i < Zones.Count; i++)
            foreach (var feature in Zones[i])
                yield return (ZoneOf(i), feature);
    }

    /// <summary>
    /// The file the game reads: it opens <c>features.dat</c> by bare name from the resource group <c>Landscape</c> (docs/formats/overview.md), so
    /// an enabled mod's copy in a folder of that group replaces the install's <see cref="RelativePath"/>.
    /// </summary>
    public static string PathOf(GameInstall install) => Ogre.GameResources.Resolve(install, "features.dat", "Landscape", RelativePath);

    /// <summary>
    /// Reads the file the game reads (<see cref="PathOf"/>); no map features when there is none, since the game opens it only after Ogre's
    /// <c>resourceExists</c> finds it (<c>FUN_14039a4d0</c>). A file an enabled mod's <c>RE_Kenshi.json</c> hides reads as missing.
    /// </summary>
    public static MapFeatureFile Open(GameInstall install)
    {
        string path = PathOf(install);
        return File.Exists(path) ? Read(File.ReadAllBytes(path)) : new MapFeatureFile();
    }

    #region Edits

    /// <summary>
    /// The files <see cref="Shared"/> has opened, by path.
    /// </summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<MapFeatureFile>> SharedFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The zones the level editor changed, with the list each had before; under its own lock.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, List<MapFeature>> _before = [];

    /// <summary>
    /// The one copy of the file the running game's parts share (the renderer, the navmesh, the level editor), so an edit reaches them all.
    /// </summary>
    public static MapFeatureFile Shared(GameInstall install) =>
        SharedFiles.GetOrAdd(PathOf(install), _ => new Lazy<MapFeatureFile>(() => Open(install))).Value;

    /// <summary>
    /// The features placed in <paramref name="zone"/>; none outside the grid.
    /// </summary>
    public IReadOnlyList<MapFeature> In(ZoneCoordinate zone) => zone.IsInsideGrid && Zones.Count > 0 ? Zones[IndexOf(zone)] : [];

    /// <summary>
    /// The unedited base features of <paramref name="zone"/> before any session or save overrides (used by the level editor's REVERT).
    /// </summary>
    public IReadOnlyList<MapFeature> OriginalIn(ZoneCoordinate zone)
    {
        if (!zone.IsInsideGrid || Zones.Count == 0) return [];

        lock (_before) return _before.TryGetValue(zone, out var original) ? original : Zones[IndexOf(zone)];
    }

    /// <summary>
    /// Gives <paramref name="zone"/> another list of features (the level editor's edit). A list handed out before stays as it was, so a worker
    /// reading it is not disturbed.
    /// </summary>
    public void Set(ZoneCoordinate zone, IEnumerable<MapFeature> features)
    {
        if (!zone.IsInsideGrid) throw new ArgumentOutOfRangeException(nameof(zone));

        lock (_before)
        {
            while (Zones.Count < WorldLayout.ZoneCount * WorldLayout.ZoneCount) Zones.Add([]);

            int index = IndexOf(zone);
            _before.TryAdd(zone, Zones[index]);
            Zones[index] = [.. features];
        }
    }

    /// <summary>
    /// Takes every edit back; returns the zones that had one.
    /// </summary>
    public IReadOnlyList<ZoneCoordinate> Restore()
    {
        lock (_before)
        {
            foreach (var (zone, list) in _before) Zones[IndexOf(zone)] = list;

            ZoneCoordinate[] zones = [.. _before.Keys];
            _before.Clear();
            return zones;
        }
    }

    /// <summary>
    /// The file on disk was written since it was read, as <paramref name="saved"/> (<see cref="Write()"/>): an edit taken back gives its zone what
    /// the file has now.
    /// </summary>
    public void Rebase(byte[] saved)
    {
        var read = Read(saved);
        lock (_before)
        {
            foreach (var zone in _before.Keys.ToList()) _before[zone] = [.. read.In(zone)];
        }
    }

    /// <summary>
    /// Whether a zone was edited.
    /// </summary>
    public bool Edited
    {
        get { lock (_before) return _before.Count > 0; }
    }

    /// <summary>
    /// The whole file with the edits, as the game reads and writes it (<c>FUN_14039b740</c>).
    /// </summary>
    public byte[] Write() => Write(_ => true);

    /// <summary>
    /// The edits over another file of the same form, <paramref name="earlier"/> (null: none): what a mod has beside them, in an edited zone too,
    /// stays there. The whole file with the edits (<see cref="Write()"/>) when there is no other or it cannot be read.
    /// </summary>
    public byte[] WriteOver(byte[]? earlier)
    {
        if (earlier is null || Read(earlier) is not { Zones.Count: > 0 } file) return Write();

        lock (_before)
        {
            foreach (var (zone, original) in _before) file.Set(zone, Merge(original, Zones[IndexOf(zone)], [.. file.In(zone)]));
        }

        return file.Write();
    }

    /// <summary>
    /// A zone's features of another file (<paramref name="earlier"/>) with the change from <paramref name="original"/> to <paramref name="edited"/>:
    /// without those taken away, with those that came.
    /// </summary>
    static IEnumerable<MapFeature> Merge(List<MapFeature> original, List<MapFeature> edited, List<MapFeature> earlier)
    {
        var kept = earlier.Where(f => !original.Contains(f) || edited.Contains(f));
        var came = edited.Where(f => !original.Contains(f) && !earlier.Contains(f));
        return kept.Concat(came);
    }

    /// <summary>
    /// The edited zones alone in the file's own form (the other zones have no block): what a game save holds (<see cref="Apply"/> reads it).
    /// </summary>
    public byte[] WriteEdits()
    {
        lock (_before) return Write(_before.ContainsKey);
    }

    /// <summary>
    /// Puts the zones of <paramref name="edits"/> (<see cref="WriteEdits"/>) in place of this file's; returns them.
    /// </summary>
    public IReadOnlyList<ZoneCoordinate> Apply(byte[] edits)
    {
        var read = Read(edits);
        var zones = new List<ZoneCoordinate>();
        for (int i = 0; i < read.Zones.Count; i++)
        {
            // A zone with a block was edited, an empty block included.
            if (BinaryPrimitives.ReadUInt32LittleEndian(edits.AsSpan(8 + 8 * i)) == 0) continue;

            Set(ZoneOf(i), read.Zones[i]);
            zones.Add(ZoneOf(i));
        }

        return zones;
    }

    /// <summary>
    /// Synchronizes this file's edited zones to match <paramref name="edits"/> (restoring any previously edited zone absent from
    /// <paramref name="edits"/> and applying any zone whose list differs). Returns only the zones whose contents actually changed.
    /// </summary>
    public IReadOnlyList<ZoneCoordinate> SyncEdits(IReadOnlyList<MapFeatureZoneEdit> edits)
    {
        var desired = new Dictionary<ZoneCoordinate, IReadOnlyList<MapFeature>>(edits.Count);
        foreach (var edit in edits)
            if (edit.Zone.IsInsideGrid) desired[edit.Zone] = edit.Features;

        var changed = new List<ZoneCoordinate>();
        lock (_before)
        {
            var removed = new List<ZoneCoordinate>();
            foreach (var (zone, original) in _before)
            {
                if (desired.ContainsKey(zone)) continue;

                int index = IndexOf(zone);
                if (!ListEqual(Zones[index], original)) changed.Add(zone);
                Zones[index] = original;
                removed.Add(zone);
            }

            foreach (var zone in removed) _before.Remove(zone);

            foreach (var (zone, features) in desired)
            {
                while (Zones.Count < WorldLayout.ZoneCount * WorldLayout.ZoneCount) Zones.Add([]);

                int index = IndexOf(zone);
                _before.TryAdd(zone, Zones[index]);
                if (ListEqual(Zones[index], features)) continue;

                Zones[index] = [.. features];
                changed.Add(zone);
            }
        }

        return changed;
    }

    /// <summary>
    /// Whether two feature lists hold the same placements in the same order.
    /// </summary>
    static bool ListEqual(IReadOnlyList<MapFeature> a, IReadOnlyList<MapFeature> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;

        return true;
    }

    /// <summary>
    /// Writes only <paramref name="zones"/> in the file's own <c>MF01</c> binary form (all other zones have no block): what a game save holds
    /// (<see cref="ReadZones"/> reads it back).
    /// </summary>
    public static byte[] WriteZones(IReadOnlyList<MapFeatureZoneEdit> zones)
    {
        int count = WorldLayout.ZoneCount * WorldLayout.ZoneCount;
        var table = new byte[8 + 8 * count];
        Magic.CopyTo(table, 0);
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(4), count);

        using var blocks = new MemoryStream();
        using var writer = new BinaryWriter(blocks);
        foreach (var edit in zones)
        {
            if (!edit.Zone.IsInsideGrid) continue;

            int index = IndexOf(edit.Zone);
            int start = (int)blocks.Position;
            WriteBlock(writer, edit.Features);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(8 + 8 * index), table.Length + start);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(12 + 8 * index), (int)blocks.Position - start);
        }

        return [.. table, .. blocks.ToArray()];
    }

    /// <summary>
    /// Reads the edited zones of an <c>MF01</c> edits file (<see cref="WriteZones"/> or <see cref="WriteEdits"/>); null when the header is invalid.
    /// </summary>
    public static IReadOnlyList<MapFeatureZoneEdit>? ReadZones(byte[] data)
    {
        int count = WorldLayout.ZoneCount * WorldLayout.ZoneCount;
        if (data.Length < 8 || !data.AsSpan(0, 4).SequenceEqual(Magic)) return null;
        if (BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)) != count || 8 + 8L * count > data.Length) return null;

        var edits = new List<MapFeatureZoneEdit>();
        for (int i = 0; i < count; i++)
        {
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8 + 8 * i));
            if (offset == 0 || offset >= data.Length) continue;

            var zone = ZoneOf(i);
            var list = new List<MapFeature>();
            ReadBlock(data.AsSpan((int)offset), zone, list);
            edits.Add(new MapFeatureZoneEdit(zone, list));
        }

        return edits;
    }

    /// <summary>
    /// The place of <paramref name="zone"/> in <see cref="Zones"/>.
    /// </summary>
    static int IndexOf(ZoneCoordinate zone) => zone.Y * WorldLayout.ZoneCount + zone.X;

    /// <summary>
    /// The file with a block for each zone <paramref name="wanted"/> names that has features (or was edited down to none).
    /// </summary>
    byte[] Write(Func<ZoneCoordinate, bool> wanted)
    {
        int count = WorldLayout.ZoneCount * WorldLayout.ZoneCount;
        var table = new byte[8 + 8 * count];
        Magic.CopyTo(table, 0);
        BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(4), count);

        using var blocks = new MemoryStream();
        using var writer = new BinaryWriter(blocks);
        for (int i = 0; i < Zones.Count; i++)
        {
            bool edited = _before.ContainsKey(ZoneOf(i));
            if (!wanted(ZoneOf(i)) || Zones[i].Count == 0 && !edited) continue;

            int start = (int)blocks.Position;
            WriteBlock(writer, Zones[i]);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(8 + 8 * i), table.Length + start);
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(12 + 8 * i), (int)blocks.Position - start);
        }

        return [.. table, .. blocks.ToArray()];
    }

    /// <summary>
    /// One zone's block, as <see cref="ReadBlock"/> reads it.
    /// </summary>
    static void WriteBlock(BinaryWriter writer, IReadOnlyList<MapFeature> features)
    {
        writer.Write(features.Count);
        foreach (var f in features)
        {
            var id = Encoding.UTF8.GetBytes(f.StringId);
            writer.Write((byte)id.Length);
            writer.Write(id);
            foreach (float v in (ReadOnlySpan<float>)[f.Position.X, f.Position.Y, f.Position.Z, f.Scale.X, f.Scale.Y, f.Scale.Z,
                f.Rotation.W, f.Rotation.X, f.Rotation.Y, f.Rotation.Z])
                writer.Write(v);
        }
    }

    #endregion

    /// <summary>
    /// Parses a map feature file as the original reads it (<c>FUN_14039a4d0</c>, <c>FUN_14039a820</c>): the magic, the zone count, a table of
    /// (offset, size) per zone, and each zone's block read at its offset alone (0: no features). The sizes, the blocks' order and any bytes after a
    /// block are never looked at, so a mod's file may hold its blocks anywhere. A file with another magic or zone count has no features.
    /// </summary>
    public static MapFeatureFile Read(byte[] data)
    {
        var file = new MapFeatureFile();
        if (data.Length < 8 || !data.AsSpan(0, 4).SequenceEqual(Magic)) return file;
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        if (count != WorldLayout.ZoneCount * WorldLayout.ZoneCount || 8 + 8L * count > data.Length) return file;

        for (int i = 0; i < count; i++)
        {
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8 + 8 * i));
            var list = new List<MapFeature>();
            file.Zones.Add(list);
            if (offset != 0 && offset < data.Length) ReadBlock(data.AsSpan((int)offset), ZoneOf(i), list);
        }

        return file;
    }

    /// <summary>
    /// Reads one zone's block into <paramref name="list"/>: a count, then per placement its id (a length byte and UTF-8), position, scale and
    /// rotation (w, x, y, z). A placement standing exactly where the last one kept in the zone stands is skipped (<see cref="Repeats"/>), and one
    /// whose pose is not finite is left out (<see cref="Posed"/>). A block cut short by the end of the file ends there (Meitou's choice for a broken
    /// file).
    /// </summary>
    static void ReadBlock(ReadOnlySpan<byte> block, ZoneCoordinate zone, List<MapFeature> list)
    {
        const int floats = 40;
        if (block.Length < 4) return;
        int n = BinaryPrimitives.ReadInt32LittleEndian(block), p = 4;
        static float F(ReadOnlySpan<byte> b, ref int at) { float v = BinaryPrimitives.ReadSingleLittleEndian(b[at..]); at += 4; return v; }
        MapFeature? last = null;
        for (int k = 0; k < n && p < block.Length; k++)
        {
            int len = block[p++];
            if (p + len + floats > block.Length) return;

            var id = Encoding.UTF8.GetString(block.Slice(p, len));
            p += len;
            var position = new Vector3(F(block, ref p), F(block, ref p), F(block, ref p));
            var scale = new Vector3(F(block, ref p), F(block, ref p), F(block, ref p));
            float w = F(block, ref p), x = F(block, ref p), y = F(block, ref p), z = F(block, ref p);
            if (Repeats(last, position)) continue;

            var feature = new MapFeature(id, position, scale, new Quaternion(x, y, z, w));
            if (Posed(feature)) list.Add(feature);
            if (WorldLayout.ZoneOf(position.X, position.Z) == zone) last = feature;
        }
    }

    /// <summary>
    /// Whether a placement's position, scale and rotation are all finite numbers. One that is not is left out of the zone's list, so it is neither
    /// drawn nor collides (engine choice, docs/formats/zones.md: a NaN pose places nothing, and its collision's NaN bounds would empty a navmesh tile
    /// in every zone round it), while it still counts as the last placement read for <see cref="Repeats"/>.
    /// </summary>
    static bool Posed(MapFeature f) =>
        Ogre.OgreMeshBulge.Finite(f.Position) && Ogre.OgreMeshBulge.Finite(f.Scale) && Ogre.OgreMeshBulge.Finite(f.Rotation);

    /// <summary>
    /// Whether a placement repeats the last one the game kept in the zone: it skips one whose position equals exactly (<c>Vector3 ==</c>) that of
    /// the last entry of the zone's feature list, before it looks the record up (<c>FUN_14039a820</c>, <b>Verified</b> by decompile). The game's
    /// list holds only the placements lying in their zone (one in another zone is logged as in the wrong zone and left out; Meitou keeps it, an
    /// engine choice, docs/formats/zones.md), so the last placement read in the zone that lies in it stands in for it here; the reader cannot tell a
    /// record the data lacks, which the game also leaves out.
    /// </summary>
    static bool Repeats(MapFeature? last, Vector3 position) => last is not null && last.Position == position;
}

/// <param name="StringId">The placed FCS record (MAP_FEATURES).</param>
/// <param name="Position">World position; Y is absolute.</param>
/// <param name="Rotation">Stored w, x, y, z (assumed, like FCS instances; the w-first order is Observed from unit-length values).</param>
public sealed record MapFeature(string StringId, Vector3 Position, Vector3 Scale, Quaternion Rotation);

/// <summary>
/// One zone's complete list of map features replacing the base <c>features.dat</c> block (replicated across multiplayer and saved in
/// <c>meitou-level-edits/features.dat</c>).
/// </summary>
public sealed record MapFeatureZoneEdit(ZoneCoordinate Zone, IReadOnlyList<MapFeature> Features);