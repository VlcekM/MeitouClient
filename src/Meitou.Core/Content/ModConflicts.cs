using System.Buffers.Binary;
using System.Text;

namespace Meitou.Content;

/// <summary>
/// Kind of field touched by a record in a <c>.mod</c> file, matching Kenshi's separate per-kind merge tables (docs/formats/fcs-mod.md "Merging").
/// </summary>
public enum ModFieldKind : byte
{
    /// <summary>
    /// Record name change (new record or bit 1 RENAMED).
    /// </summary>
    Name = 0,

    /// <summary>
    /// Record deletion (<c>REMOVED</c> bool set true).
    /// </summary>
    Removed = 1,

    /// <summary>
    /// Bool property table.
    /// </summary>
    Bool = 2,

    /// <summary>
    /// Float32 property table.
    /// </summary>
    Float = 3,

    /// <summary>
    /// Int32 property table.
    /// </summary>
    Int = 4,

    /// <summary>
    /// Vec3 property table.
    /// </summary>
    Vec3 = 5,

    /// <summary>
    /// Vec4 quaternion property table.
    /// </summary>
    Vec4 = 6,

    /// <summary>
    /// String property table.
    /// </summary>
    String = 7,

    /// <summary>
    /// Filename property table.
    /// </summary>
    Filename = 8,

    /// <summary>
    /// Reference list entry keyed by <c>listName -> targetId</c>.
    /// </summary>
    Reference = 9,

    /// <summary>
    /// Placed instance entry keyed by instance id.
    /// </summary>
    Instance = 10,
}

/// <summary>
/// One field write inside a scanned <c>.mod</c> record: its table kind, key name, and 64-bit hash of the raw value bytes.
/// </summary>
/// <param name="Kind">Which merge table this field belongs to.</param>
/// <param name="Key">Field key (or <c>listName: target</c> for references, instance id for instances).</param>
/// <param name="ValueHash">FNV-1a 64-bit hash of the raw value bytes so identical writes are not reported as conflicts.</param>
public readonly record struct ModFieldWrite(ModFieldKind Kind, string Key, ulong ValueHash);

/// <summary>
/// Compact record summary read from a <c>.mod</c> file for conflict analysis.
/// </summary>
/// <param name="StringId">The record's unique string id (merge key).</param>
/// <param name="Name">The record's name stored in this mod.</param>
/// <param name="RecordType">Numeric <c>FcsRecordType</c> id.</param>
/// <param name="IsNew">True when flag bit 0 (MODIFIED) is clear.</param>
/// <param name="Renamed">True when flag bit 1 (RENAMED) is set.</param>
/// <param name="Removed">True when the bool <c>REMOVED</c> is set.</param>
/// <param name="Fields">All field writes recorded by this mod for this record.</param>
public sealed record ModConflictRecord(
    string StringId,
    string Name,
    int RecordType,
    bool IsNew,
    bool Renamed,
    bool Removed,
    IReadOnlyList<ModFieldWrite> Fields);

/// <summary>
/// Slim binary scan of a <c>.mod</c> file (types 15..17) and its folder's asset files for <see cref="ModConflicts"/>.
/// </summary>
public sealed class ModConflictScan
{
    #region Scanning

    /// <summary>
    /// The bool key that removes a record.
    /// </summary>
    static ReadOnlySpan<byte> RemovedKey => "REMOVED"u8;

    /// <summary>
    /// FNV-1a 64-bit offset basis.
    /// </summary>
    const ulong FnvOffset = 14695981039346656037UL;

    /// <summary>
    /// FNV-1a 64-bit prime.
    /// </summary>
    const ulong FnvPrime = 1099511628211UL;

    /// <summary>
    /// Root-level metadata file names excluded from asset override detection.
    /// </summary>
    static readonly HashSet<string> IgnoredRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "meitou.json",
        "re_kenshi.json",
        "readme.txt",
        "readme.md",
        "license.txt",
        "license.md",
        "changelog.txt",
        "changelog.md",
    };

    /// <summary>
    /// Creates a scan result from parsed records and relative asset paths.
    /// </summary>
    public ModConflictScan(IReadOnlyList<ModConflictRecord> records, IReadOnlyList<string> assets)
    {
        Records = records;
        Assets = assets;
    }

    /// <summary>
    /// Records present in the <c>.mod</c> file, in file order.
    /// </summary>
    public IReadOnlyList<ModConflictRecord> Records { get; }

    /// <summary>
    /// Normalized relative paths (<c>/</c> separators) of non-metadata files inside the mod folder.
    /// </summary>
    public IReadOnlyList<string> Assets { get; }

    /// <summary>
    /// Scans the <c>.mod</c> file at <paramref name="modPath"/> and the asset files under <paramref name="modFolder"/>; null when the file
    /// cannot be read or is not a supported type 15..17 file.
    /// </summary>
    public static ModConflictScan? TryRead(string modPath, string modFolder)
    {
        try
        {
            var records = ReadRecords(File.ReadAllBytes(modPath));
            var assets = ReadAssets(modFolder);
            return new ModConflictScan(records, assets);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads all records from a <c>.mod</c> file's raw bytes.
    /// </summary>
    public static List<ModConflictRecord> ReadRecords(ReadOnlySpan<byte> data)
    {
        var cursor = new Cursor(data);
        SkipHeader(ref cursor);
        cursor.Skip(4); // next id

        int count = cursor.Count();
        var records = new List<ModConflictRecord>(Math.Min(count, 4096));
        var pool = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++) records.Add(ReadRecord(ref cursor, pool));

        return records;
    }

    /// <summary>
    /// Enumerates non-metadata asset files under <paramref name="folder"/>, returning slash-normalized relative paths.
    /// </summary>
    static List<string> ReadAssets(string folder)
    {
        var assets = new List<string>();
        if (!Directory.Exists(folder)) return assets;

        try
        {
            foreach (string fullPath in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(folder, fullPath).Replace('\\', '/');
                if (IsAssetFile(rel)) assets.Add(rel);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return assets;
    }

    /// <summary>
    /// Whether <paramref name="relativePath"/> is a game asset (mesh, texture, sound, gui, leveldata, etc.) rather than mod metadata.
    /// </summary>
    static bool IsAssetFile(string relativePath)
    {
        if (relativePath.StartsWith(".", StringComparison.Ordinal)) return false;

        int slash = relativePath.IndexOf('/');
        if (slash < 0)
        {
            string ext = Path.GetExtension(relativePath);
            if (ext.Equals(".mod", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".info", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".img", StringComparison.OrdinalIgnoreCase))
                return false;

            if (relativePath.StartsWith("preview.", StringComparison.OrdinalIgnoreCase)) return false;
            if (IgnoredRootFiles.Contains(relativePath)) return false;
        }

        return true;
    }

    /// <summary>
    /// Skips the file type and header (type 15, 16 or 17).
    /// </summary>
    static void SkipHeader(ref Cursor cursor)
    {
        int type = cursor.Int32();
        if (type == 15) return;
        if (type == 17)
        {
            cursor.Skip(cursor.Count());
            return;
        }
        if (type != 16) throw new InvalidDataException($"Unknown file type {type}.");

        cursor.Skip(4); // version
        for (int n = 0; n < 4; n++) cursor.SkipString();
    }

    /// <summary>
    /// Reads one record's identity and field value hashes.
    /// </summary>
    static ModConflictRecord ReadRecord(ref Cursor cursor, HashSet<string> pool)
    {
        cursor.Skip(4); // byte size
        int recordType = cursor.Int32();
        cursor.Skip(4); // numeric id
        var nameBytes = cursor.Bytes();
        string name = Encoding.UTF8.GetString(nameBytes);
        string stringId = cursor.String();
        uint flags = (uint)cursor.Int32();
        bool isNew = (flags & 1) == 0;
        bool renamed = (flags & 2) != 0;

        var fields = new List<ModFieldWrite>();
        if (renamed) fields.Add(new ModFieldWrite(ModFieldKind.Name, "Name", HashBytes(nameBytes)));

        bool removed = ReadBools(ref cursor, pool, fields);
        ReadFixedValues(ref cursor, ModFieldKind.Float, 4, pool, fields);
        ReadFixedValues(ref cursor, ModFieldKind.Int, 4, pool, fields);
        ReadFixedValues(ref cursor, ModFieldKind.Vec3, 12, pool, fields);
        ReadFixedValues(ref cursor, ModFieldKind.Vec4, 16, pool, fields);
        ReadStringValues(ref cursor, ModFieldKind.String, pool, fields);
        ReadStringValues(ref cursor, ModFieldKind.Filename, pool, fields);
        ReadReferences(ref cursor, pool, fields);
        ReadInstances(ref cursor, pool, fields);

        if (removed) fields.Add(new ModFieldWrite(ModFieldKind.Removed, "REMOVED", 1UL));

        return new ModConflictRecord(stringId, name, recordType, isNew, renamed, removed, fields);
    }

    /// <summary>
    /// Reads the bool property list, returning whether <c>REMOVED</c> is set true.
    /// </summary>
    static bool ReadBools(ref Cursor cursor, HashSet<string> pool, List<ModFieldWrite> fields)
    {
        bool removed = false;
        for (int n = cursor.Count(); n > 0; n--)
        {
            var keyBytes = cursor.Bytes();
            byte val = cursor.Byte();
            bool isTrue = val != 0;
            if (isTrue && keyBytes.SequenceEqual(RemovedKey))
            {
                removed = true;
                continue;
            }

            string key = Pooled(keyBytes, pool);
            fields.Add(new ModFieldWrite(ModFieldKind.Bool, key, isTrue ? 1UL : 0UL));
        }

        return removed;
    }

    /// <summary>
    /// Reads a fixed-size property table (float, int, vec3 or vec4).
    /// </summary>
    static void ReadFixedValues(ref Cursor cursor, ModFieldKind kind, int size, HashSet<string> pool, List<ModFieldWrite> fields)
    {
        for (int n = cursor.Count(); n > 0; n--)
        {
            string key = Pooled(cursor.Bytes(), pool);
            var raw = cursor.TakeSlice(size);
            fields.Add(new ModFieldWrite(kind, key, HashBytes(raw)));
        }
    }

    /// <summary>
    /// Reads a string or filename property table.
    /// </summary>
    static void ReadStringValues(ref Cursor cursor, ModFieldKind kind, HashSet<string> pool, List<ModFieldWrite> fields)
    {
        for (int n = cursor.Count(); n > 0; n--)
        {
            string key = Pooled(cursor.Bytes(), pool);
            var raw = cursor.Bytes();
            fields.Add(new ModFieldWrite(kind, key, HashBytes(raw)));
        }
    }

    /// <summary>
    /// Reads reference lists: each <c>(listName, targetId)</c> merges independently in Kenshi.
    /// </summary>
    static void ReadReferences(ref Cursor cursor, HashSet<string> pool, List<ModFieldWrite> fields)
    {
        for (int lists = cursor.Count(); lists > 0; lists--)
        {
            string listName = Pooled(cursor.Bytes(), pool);
            for (int n = cursor.Count(); n > 0; n--)
            {
                string target = cursor.String();
                var triple = cursor.TakeSlice(12);
                fields.Add(new ModFieldWrite(ModFieldKind.Reference, listName + " -> " + target, HashBytes(triple)));
            }
        }
    }

    /// <summary>
    /// Reads placed instances: each instance id merges independently in Kenshi.
    /// </summary>
    static void ReadInstances(ref Cursor cursor, HashSet<string> pool, List<ModFieldWrite> fields)
    {
        for (int n = cursor.Count(); n > 0; n--)
        {
            string id = cursor.String();
            var target = cursor.Bytes();
            var transform = cursor.TakeSlice(12 + 16);
            ulong hash = HashStep(HashBytes(target), transform);
            for (int states = cursor.Count(); states > 0; states--) hash = HashStep(hash, cursor.Bytes());

            fields.Add(new ModFieldWrite(ModFieldKind.Instance, id, hash));
        }
    }

    /// <summary>
    /// FNV-1a 64-bit hash of <paramref name="bytes"/>.
    /// </summary>
    static ulong HashBytes(ReadOnlySpan<byte> bytes) => HashStep(FnvOffset, bytes);

    /// <summary>
    /// Continues an FNV-1a 64-bit hash across <paramref name="bytes"/>.
    /// </summary>
    static ulong HashStep(ulong hash, ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            hash ^= b;
            hash *= FnvPrime;
        }

        return hash;
    }

    /// <summary>
    /// Pools short ASCII/UTF-8 property keys per file to avoid repeated allocations.
    /// </summary>
    static string Pooled(ReadOnlySpan<byte> utf8, HashSet<string> pool)
    {
        Span<char> buffer = stackalloc char[128];
        if (utf8.Length > buffer.Length) return Encoding.UTF8.GetString(utf8);

        var chars = buffer[..Encoding.UTF8.GetChars(utf8, buffer)];
        var lookup = pool.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(chars, out var known)) return known;

        string key = new(chars);
        pool.Add(key);
        return key;
    }

    /// <summary>
    /// Bounds-checked binary cursor over a <c>.mod</c> file.
    /// </summary>
    ref struct Cursor(ReadOnlySpan<byte> data)
    {
        /// <summary>
        /// Remaining unread bytes.
        /// </summary>
        ReadOnlySpan<byte> _rest = data;

        /// <summary>
        /// Reads a little-endian int32.
        /// </summary>
        public int Int32() => BinaryPrimitives.ReadInt32LittleEndian(TakeSlice(4));

        /// <summary>
        /// Reads one byte.
        /// </summary>
        public byte Byte() => TakeSlice(1)[0];

        /// <summary>
        /// Reads a non-negative int32 count or byte length.
        /// </summary>
        public int Count()
        {
            int count = Int32();
            if (count < 0) throw new InvalidDataException("Negative count.");
            return count;
        }

        /// <summary>
        /// Reads a length-prefixed UTF-8 byte span.
        /// </summary>
        public ReadOnlySpan<byte> Bytes() => TakeSlice(Count());

        /// <summary>
        /// Reads a length-prefixed string.
        /// </summary>
        public string String() => Encoding.UTF8.GetString(Bytes());

        /// <summary>
        /// Skips a length-prefixed string.
        /// </summary>
        public void SkipString() => TakeSlice(Count());

        /// <summary>
        /// Skips <paramref name="bytes"/> bytes.
        /// </summary>
        public void Skip(int bytes) => TakeSlice(bytes);

        /// <summary>
        /// Advances by <paramref name="bytes"/> and returns that slice.
        /// </summary>
        public ReadOnlySpan<byte> TakeSlice(int bytes)
        {
            if (bytes > _rest.Length) throw new InvalidDataException("Unexpected end of file.");

            var taken = _rest[..bytes];
            _rest = _rest[bytes..];
            return taken;
        }
    }

    #endregion
}

/// <summary>
/// Input for one enabled mod in load order passed to <see cref="ModConflicts.Analyze"/>.
/// </summary>
/// <param name="Name">Mod name (folder / file stem).</param>
/// <param name="Scan">Scanned records and assets, or null when unreadable.</param>
/// <param name="Dependencies">Declared <c>.mod</c> header dependencies (raw strings).</param>
/// <param name="References">Declared <c>.mod</c> header references (raw strings).</param>
public sealed record ModConflictInput(
    string Name,
    ModConflictScan? Scan,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<string> References);

/// <summary>
/// Three-way conflict status for a mod in load order.
/// </summary>
public enum ModConflictStatus
{
    /// <summary>
    /// No data or asset conflicts with other enabled mods.
    /// </summary>
    None,

    /// <summary>
    /// Overrides earlier mods and is not overridden by later mods.
    /// </summary>
    Winning,

    /// <summary>
    /// Overridden by later mods and does not override earlier mods.
    /// </summary>
    Overridden,

    /// <summary>
    /// Both overrides earlier mods and is overridden by later mods.
    /// </summary>
    Mixed,
}

/// <summary>
/// A data record where a later mod overwrites one or more fields modified by an earlier mod.
/// </summary>
/// <param name="StringId">The conflicting FCS record's string id.</param>
/// <param name="RecordName">Display name of the record.</param>
/// <param name="RecordType">Numeric <c>FcsRecordType</c>.</param>
/// <param name="EarlierMod">Name of the earlier (overridden) mod.</param>
/// <param name="LaterMod">Name of the later (winning) mod.</param>
/// <param name="Fields">The conflicting field labels.</param>
/// <param name="IsExpectedPatch">True when the later mod declares the earlier mod in its header dependencies or references.</param>
public sealed record RecordConflict(
    string StringId,
    string RecordName,
    int RecordType,
    string EarlierMod,
    string LaterMod,
    IReadOnlyList<string> Fields,
    bool IsExpectedPatch);

/// <summary>
/// An asset file present in two enabled mods where the later mod overrides the earlier one.
/// </summary>
/// <param name="RelativePath">Normalized relative file path inside the mod folders.</param>
/// <param name="EarlierMod">Name of the earlier (overridden) mod.</param>
/// <param name="LaterMod">Name of the later (winning) mod.</param>
/// <param name="IsExpectedPatch">True when the later mod declares the earlier mod in its header dependencies or references.</param>
public sealed record AssetConflict(string RelativePath, string EarlierMod, string LaterMod, bool IsExpectedPatch);

/// <summary>
/// A header dependency issue found in the enabled load order.
/// </summary>
/// <param name="Mod">The mod declaring the dependency.</param>
/// <param name="Dependency">The required mod name.</param>
/// <param name="LoadedAfter">True when the dependency is enabled but loads after <paramref name="Mod"/>; false when missing or disabled.</param>
public sealed record DependencyConflict(string Mod, string Dependency, bool LoadedAfter);

/// <summary>
/// Aggregated conflicts between one pair of enabled mods (earlier overridden by later).
/// </summary>
/// <param name="EarlierMod">The earlier (overridden) mod.</param>
/// <param name="LaterMod">The later (winning) mod.</param>
/// <param name="IsExpectedPatch">True when <paramref name="LaterMod"/> declares <paramref name="EarlierMod"/> as a dependency or reference.</param>
/// <param name="Records">Conflicting FCS records between the two mods.</param>
/// <param name="Assets">Conflicting asset files between the two mods.</param>
public sealed record ModPairConflict(
    string EarlierMod,
    string LaterMod,
    bool IsExpectedPatch,
    IReadOnlyList<RecordConflict> Records,
    IReadOnlyList<AssetConflict> Assets)
{
    /// <summary>
    /// Total number of conflicting items (records plus assets).
    /// </summary>
    public int TotalCount => Records.Count + Assets.Count;
}

/// <summary>
/// Per-mod conflict rollup for row badges, Kanban cards and the Details pane.
/// </summary>
/// <param name="Mod">Mod name.</param>
/// <param name="WinningRecords">Number of earlier-mod records this mod overrides.</param>
/// <param name="OverriddenRecords">Number of this mod's records overridden by later mods.</param>
/// <param name="WinningAssets">Number of earlier-mod asset files this mod overrides.</param>
/// <param name="OverriddenAssets">Number of this mod's asset files overridden by later mods.</param>
/// <param name="OverridesMods">Names of earlier mods this mod overrides.</param>
/// <param name="OverriddenByMods">Names of later mods that override this mod.</param>
/// <param name="DependencyIssues">Header dependency issues on this mod.</param>
public sealed record ModConflictSummary(
    string Mod,
    int WinningRecords,
    int OverriddenRecords,
    int WinningAssets,
    int OverriddenAssets,
    IReadOnlyList<string> OverridesMods,
    IReadOnlyList<string> OverriddenByMods,
    IReadOnlyList<DependencyConflict> DependencyIssues)
{
    /// <summary>
    /// Total overrides won by this mod (records plus assets).
    /// </summary>
    public int WinningTotal => WinningRecords + WinningAssets;

    /// <summary>
    /// Total overrides lost by this mod (records plus assets).
    /// </summary>
    public int OverriddenTotal => OverriddenRecords + OverriddenAssets;

    /// <summary>
    /// Three-way conflict status.
    /// </summary>
    public ModConflictStatus Status => (WinningTotal > 0, OverriddenTotal > 0) switch
    {
        (true, true) => ModConflictStatus.Mixed,
        (true, false) => ModConflictStatus.Winning,
        (false, true) => ModConflictStatus.Overridden,
        _ => ModConflictStatus.None,
    };
}

/// <summary>
/// Complete conflict analysis report across the enabled load order.
/// </summary>
/// <param name="EnabledCount">Number of enabled mods analyzed.</param>
/// <param name="Pairs">Conflicting mod pairs, ordered by total conflict count descending.</param>
/// <param name="Dependencies">Missing, disabled or out-of-order header dependencies.</param>
/// <param name="ByMod">Per-mod conflict summaries keyed by mod name (case-sensitive).</param>
public sealed record ModConflictReport(
    int EnabledCount,
    IReadOnlyList<ModPairConflict> Pairs,
    IReadOnlyList<DependencyConflict> Dependencies,
    IReadOnlyDictionary<string, ModConflictSummary> ByMod)
{
    /// <summary>
    /// Total record conflicts across all pairs.
    /// </summary>
    public int RecordConflictCount => Pairs.Sum(p => p.Records.Count);

    /// <summary>
    /// Total asset conflicts across all pairs.
    /// </summary>
    public int AssetConflictCount => Pairs.Sum(p => p.Assets.Count);

    /// <summary>
    /// Builds a filtered view of this report excluding expected patch overrides (when <paramref name="hideExpectedPatches"/> is true).
    /// </summary>
    public ModConflictReport Filtered(bool hideExpectedPatches)
    {
        if (!hideExpectedPatches) return this;

        var pairs = Pairs.Where(p => !p.IsExpectedPatch).ToList();
        var byMod = ModConflicts.BuildSummaries(pairs, Dependencies);
        return new ModConflictReport(EnabledCount, pairs, Dependencies, byMod);
    }
}

/// <summary>
/// Analyzes enabled mods in load order for FCS record/field conflicts, asset file overrides and header dependency order issues.
/// </summary>
public static class ModConflicts
{
    #region Analysis

    /// <summary>
    /// Analyzes <paramref name="enabledMods"/> in load order and returns the full conflict report.
    /// </summary>
    public static ModConflictReport Analyze(IReadOnlyList<ModConflictInput> enabledMods)
    {
        var patchSets = BuildPatchSets(enabledMods);
        var recordPairs = FindRecordConflicts(enabledMods, patchSets);
        var assetPairs = FindAssetConflicts(enabledMods, patchSets);
        var dependencies = FindDependencyConflicts(enabledMods);

        var pairs = MergePairs(enabledMods, patchSets, recordPairs, assetPairs);
        var byMod = BuildSummaries(pairs, dependencies);
        return new ModConflictReport(enabledMods.Count, pairs, dependencies, byMod);
    }

    /// <summary>
    /// For each mod index, the set of earlier mod names it declares in its header dependencies or references.
    /// </summary>
    static HashSet<string>[] BuildPatchSets(IReadOnlyList<ModConflictInput> mods)
    {
        var sets = new HashSet<string>[mods.Count];
        for (int i = 0; i < mods.Count; i++)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string dep in mods[i].Dependencies) set.Add(ModList.DependencyName(dep));
            foreach (string reference in mods[i].References) set.Add(ModList.DependencyName(reference));
            sets[i] = set;
        }

        return sets;
    }

    /// <summary>
    /// Finds all field-level record conflicts across <paramref name="mods"/> in load order.
    /// </summary>
    static Dictionary<(int Earlier, int Later), List<RecordConflict>> FindRecordConflicts(
        IReadOnlyList<ModConflictInput> mods, HashSet<string>[] patchSets)
    {
        // (stringId, kind, key) -> last mod index and value hash that wrote it.
        var lastWriter = new Dictionary<(string Id, ModFieldKind Kind, string Key), (int Mod, ulong Hash)>();
        // stringId -> all mods that currently have live fields in this record, plus its name/type.
        var recordMeta = new Dictionary<string, (string Name, int Type)>(StringComparer.Ordinal);
        var recordWriters = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        // (earlier, later, stringId) -> distinct conflicting field labels.
        var pairFields = new Dictionary<(int Earlier, int Later, string Id), HashSet<string>>();

        for (int modIdx = 0; modIdx < mods.Count; modIdx++)
        {
            if (mods[modIdx].Scan is not { } scan) continue;

            foreach (var rec in scan.Records)
            {
                if (!recordMeta.TryGetValue(rec.StringId, out var meta) || (!string.IsNullOrEmpty(rec.Name) && (rec.IsNew || rec.Renamed)))
                    recordMeta[rec.StringId] = (rec.Name, meta.Type != 0 ? meta.Type : rec.RecordType);

                if (rec.Removed)
                {
                    if (recordWriters.TryGetValue(rec.StringId, out var prevMods))
                    {
                        foreach (int prev in prevMods)
                        {
                            if (prev == modIdx) continue;
                            AddField(pairFields, prev, modIdx, rec.StringId, "REMOVED");
                        }

                        prevMods.Clear();
                    }
                    continue;
                }

                if (!recordWriters.TryGetValue(rec.StringId, out var writers))
                    recordWriters[rec.StringId] = writers = [];

                foreach (var field in rec.Fields)
                {
                    var slot = (rec.StringId, field.Kind, field.Key);
                    if (lastWriter.TryGetValue(slot, out var prev) && prev.Mod != modIdx && prev.Hash != field.ValueHash)
                        AddField(pairFields, prev.Mod, modIdx, rec.StringId, FormatField(field));

                    lastWriter[slot] = (modIdx, field.ValueHash);
                }

                writers.Add(modIdx);
            }
        }

        var result = new Dictionary<(int Earlier, int Later), List<RecordConflict>>();
        foreach (var ((earlier, later, id), fieldSet) in pairFields)
        {
            var meta = recordMeta[id];
            bool expected = patchSets[later].Contains(mods[earlier].Name);
            var conflict = new RecordConflict(
                id,
                string.IsNullOrEmpty(meta.Name) ? id : meta.Name,
                meta.Type,
                mods[earlier].Name,
                mods[later].Name,
                [.. fieldSet.Order(StringComparer.Ordinal)],
                expected);

            var pairKey = (earlier, later);
            if (!result.TryGetValue(pairKey, out var list)) result[pairKey] = list = [];
            list.Add(conflict);
        }

        return result;
    }

    /// <summary>
    /// Records one conflicting field label between <paramref name="earlier"/> and <paramref name="later"/> on <paramref name="stringId"/>.
    /// </summary>
    static void AddField(Dictionary<(int Earlier, int Later, string Id), HashSet<string>> table, int earlier, int later, string stringId, string label)
    {
        var key = (earlier, later, stringId);
        if (!table.TryGetValue(key, out var fields)) table[key] = fields = new HashSet<string>(StringComparer.Ordinal);
        fields.Add(label);
    }

    /// <summary>
    /// Formats a field write into a concise label for the conflict report.
    /// </summary>
    static string FormatField(ModFieldWrite field) => field.Kind switch
    {
        ModFieldKind.Reference => "[ref] " + field.Key,
        ModFieldKind.Instance => "[inst] " + field.Key,
        _ => field.Key,
    };

    /// <summary>
    /// Finds all asset file overrides across <paramref name="mods"/> in load order.
    /// </summary>
    static Dictionary<(int Earlier, int Later), List<AssetConflict>> FindAssetConflicts(
        IReadOnlyList<ModConflictInput> mods, HashSet<string>[] patchSets)
    {
        var lastOwner = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<(int Earlier, int Later), List<AssetConflict>>();

        for (int modIdx = 0; modIdx < mods.Count; modIdx++)
        {
            if (mods[modIdx].Scan is not { } scan) continue;

            foreach (string asset in scan.Assets)
            {
                if (lastOwner.TryGetValue(asset, out int prev) && prev != modIdx)
                {
                    bool expected = patchSets[modIdx].Contains(mods[prev].Name);
                    var key = (prev, modIdx);
                    if (!result.TryGetValue(key, out var list)) result[key] = list = [];
                    list.Add(new AssetConflict(asset, mods[prev].Name, mods[modIdx].Name, expected));
                }

                lastOwner[asset] = modIdx;
            }
        }

        return result;
    }

    /// <summary>
    /// Finds missing, disabled or misordered <c>.mod</c> header dependencies across <paramref name="mods"/>.
    /// </summary>
    static List<DependencyConflict> FindDependencyConflicts(IReadOnlyList<ModConflictInput> mods)
    {
        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < mods.Count; i++) indexByName.TryAdd(mods[i].Name, i);

        var issues = new List<DependencyConflict>();
        for (int i = 0; i < mods.Count; i++)
        {
            foreach (string raw in mods[i].Dependencies)
            {
                string dep = ModList.DependencyName(raw);
                if (raw.Equals("gamedata.base", StringComparison.OrdinalIgnoreCase) || ModList.CoreModNames.Contains(dep)) continue;

                if (!indexByName.TryGetValue(dep, out int depIdx))
                    issues.Add(new DependencyConflict(mods[i].Name, dep, LoadedAfter: false));
                else if (depIdx > i)
                    issues.Add(new DependencyConflict(mods[i].Name, dep, LoadedAfter: true));
            }
        }

        return issues;
    }

    /// <summary>
    /// Merges record and asset conflicts into sorted <see cref="ModPairConflict"/> entries.
    /// </summary>
    static List<ModPairConflict> MergePairs(
        IReadOnlyList<ModConflictInput> mods,
        HashSet<string>[] patchSets,
        Dictionary<(int Earlier, int Later), List<RecordConflict>> recordPairs,
        Dictionary<(int Earlier, int Later), List<AssetConflict>> assetPairs)
    {
        var keys = new HashSet<(int Earlier, int Later)>(recordPairs.Keys);
        keys.UnionWith(assetPairs.Keys);

        var pairs = new List<ModPairConflict>(keys.Count);
        foreach (var key in keys)
        {
            var records = recordPairs.TryGetValue(key, out var r)
                ? [.. r.OrderBy(c => c.RecordName, StringComparer.OrdinalIgnoreCase)]
                : Array.Empty<RecordConflict>();
            var assets = assetPairs.TryGetValue(key, out var a)
                ? [.. a.OrderBy(c => c.RelativePath, StringComparer.OrdinalIgnoreCase)]
                : Array.Empty<AssetConflict>();
            bool expected = patchSets[key.Later].Contains(mods[key.Earlier].Name);
            pairs.Add(new ModPairConflict(mods[key.Earlier].Name, mods[key.Later].Name, expected, records, assets));
        }

        return [.. pairs
            .OrderByDescending(p => p.TotalCount)
            .ThenBy(p => p.EarlierMod, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.LaterMod, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Builds per-mod conflict rollups from <paramref name="pairs"/> and <paramref name="dependencies"/>.
    /// </summary>
    internal static Dictionary<string, ModConflictSummary> BuildSummaries(
        IReadOnlyList<ModPairConflict> pairs, IReadOnlyList<DependencyConflict> dependencies)
    {
        var winRec = new Dictionary<string, int>(StringComparer.Ordinal);
        var loseRec = new Dictionary<string, int>(StringComparer.Ordinal);
        var winAsset = new Dictionary<string, int>(StringComparer.Ordinal);
        var loseAsset = new Dictionary<string, int>(StringComparer.Ordinal);
        var overrides = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var overriddenBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var depsByMod = new Dictionary<string, List<DependencyConflict>>(StringComparer.Ordinal);
        var allMods = new HashSet<string>(StringComparer.Ordinal);

        foreach (var pair in pairs)
        {
            allMods.Add(pair.EarlierMod);
            allMods.Add(pair.LaterMod);
            loseRec[pair.EarlierMod] = loseRec.GetValueOrDefault(pair.EarlierMod) + pair.Records.Count;
            winRec[pair.LaterMod] = winRec.GetValueOrDefault(pair.LaterMod) + pair.Records.Count;
            loseAsset[pair.EarlierMod] = loseAsset.GetValueOrDefault(pair.EarlierMod) + pair.Assets.Count;
            winAsset[pair.LaterMod] = winAsset.GetValueOrDefault(pair.LaterMod) + pair.Assets.Count;

            AddUnique(overrides, pair.LaterMod, pair.EarlierMod);
            AddUnique(overriddenBy, pair.EarlierMod, pair.LaterMod);
        }

        foreach (var dep in dependencies)
        {
            allMods.Add(dep.Mod);
            if (!depsByMod.TryGetValue(dep.Mod, out var list)) depsByMod[dep.Mod] = list = [];
            list.Add(dep);
        }

        var result = new Dictionary<string, ModConflictSummary>(StringComparer.Ordinal);
        foreach (string mod in allMods)
        {
            result[mod] = new ModConflictSummary(
                mod,
                winRec.GetValueOrDefault(mod),
                loseRec.GetValueOrDefault(mod),
                winAsset.GetValueOrDefault(mod),
                loseAsset.GetValueOrDefault(mod),
                overrides.TryGetValue(mod, out var o) ? o : [],
                overriddenBy.TryGetValue(mod, out var ob) ? ob : [],
                depsByMod.TryGetValue(mod, out var d) ? d : []);
        }

        return result;
    }

    /// <summary>
    /// Appends <paramref name="value"/> to the list for <paramref name="key"/> if not already present.
    /// </summary>
    static void AddUnique(Dictionary<string, List<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        if (!list.Contains(value, StringComparer.Ordinal)) list.Add(value);
    }

    #endregion
}
