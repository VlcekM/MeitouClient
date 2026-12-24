using System.Globalization;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;

namespace Meitou.Game.Building;

/// <summary>
/// The towns the level editor placed, moved and deleted (docs/game/level-editor.md "Town placement"), and their form in a <c>leveldata.level</c>: an
/// entry of the town list, without a target for a deleted town, and the town's state with its handle and the zones it covers.
/// </summary>
sealed class LevelTownEdits
{
    #region Edits

    /// <summary>
    /// The record that lists the placed towns (docs/formats/zones.md "Level data").
    /// </summary>
    const string TownListId = "0-townlist";

    /// <summary>
    /// The edited towns by placement id.
    /// </summary>
    readonly Dictionary<string, LevelTownEdit> _towns = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether nothing was edited.
    /// </summary>
    internal bool IsEmpty => _towns.Count == 0;

    /// <summary>
    /// The edited towns.
    /// </summary>
    internal IReadOnlyCollection<LevelTownEdit> Towns => _towns.Values;

    /// <summary>
    /// Notes what a town is now; what it was before stays the first edit's. A town made here and deleted again leaves no trace.
    /// </summary>
    internal void Note(LevelTownEdit edit)
    {
        if (_towns.TryGetValue(edit.Id, out var known)) edit = edit with { Before = known.Before, ZonesBefore = known.ZonesBefore };

        if (edit.Before is null && edit.Now is null) _towns.Remove(edit.Id);
        else _towns[edit.Id] = edit;
    }

    /// <summary>
    /// Drops every edit.
    /// </summary>
    internal void Forget() => _towns.Clear();

    /// <summary>
    /// <paramref name="towns"/>, the level data with these edits in it, without them.
    /// </summary>
    internal IEnumerable<TownPlacement> Undone(IEnumerable<TownPlacement> towns) =>
        towns.Where(t => !_towns.ContainsKey(t.InstanceId)).Concat(_towns.Values.Select(t => t.Before).OfType<TownPlacement>());

    #endregion

    #region The level file

    /// <summary>
    /// The level file that makes one town in <paramref name="levels"/> what it is <paramref name="now"/> (null: deleted), merged with
    /// <see cref="WorldLevelData.ApplyLevelEdit"/>.
    /// </summary>
    internal static FcsFile FileOf(string id, TownPlacement? now, IReadOnlyList<ZoneCoordinate> zones, WorldLevelData levels)
    {
        var file = new FcsFile { FileType = FcsFileType.V15, NextId = NumberOf(id) + 1 };
        Put(file, id, now, zones, levels, []);
        return file;
    }

    /// <summary>
    /// The number a placement id starts with; 0 for one without.
    /// </summary>
    static int NumberOf(string id) => int.TryParse(id.AsSpan(0, Math.Max(0, id.IndexOf('-'))), CultureInfo.InvariantCulture, out int n) ? n : 0;

    /// <summary>
    /// The whole edits as a <c>leveldata.level</c> over <paramref name="earlier"/>, the file a mod has already (null: none): what Save Mod and a
    /// game save write. The container numbers in use follow the records, as in the game's files.
    /// </summary>
    internal byte[] Write(FcsFile? earlier, WorldLevelData levels) =>
        WriteLevelData(earlier, levels, (file, containers) => PutInto(file, levels, containers));

    /// <summary>
    /// Writes every edited town into <paramref name="file"/>, adding any new town's container number to <paramref name="containers"/>.
    /// </summary>
    internal void PutInto(FcsFile file, WorldLevelData levels, List<int> containers)
    {
        foreach (var t in Towns) Put(file, t.Id, t.Now, t.Zones, levels, containers);
    }

    /// <summary>
    /// Builds a <c>leveldata.level</c> over <paramref name="earlier"/> (null: none) by invoking <paramref name="populate"/> and appending the
    /// container-slot trailer. Shared by towns and roads so both write into one level file without overwriting each other.
    /// </summary>
    internal static byte[] WriteLevelData(FcsFile? earlier, WorldLevelData levels, Action<FcsFile, List<int>> populate)
    {
        var file = earlier ?? new FcsFile { FileType = FcsFileType.V15 };
        var containers = levels.LevelInfo.Slots.ToList();
        populate(file, containers);

        foreach (var record in file.Records.Where(r => r.ByteSize == 0)) record.ByteSize = 1;   // the writer then puts the real size
        file.NextId = Math.Max(file.NextId, levels.LevelInfo.NextId);

        using var stream = new MemoryStream();
        FcsWriter.Write(file, stream);
        using var w = new BinaryWriter(stream, FcsReader.Encoding, leaveOpen: true);
        w.Write(containers.Count);
        foreach (int container in containers.Order()) w.Write(container);
        w.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// The towns a file of <see cref="Write"/> places or moves with their zones, and those it deletes (no town); a file that does not read gives
    /// nothing.
    /// </summary>
    internal static List<(string Id, TownPlacement? Now, IReadOnlyList<ZoneCoordinate> Zones)> Read(byte[] bytes)
    {
        var level = new WorldLevelData();
        FcsFile file;
        try
        {
            file = LevelFile.Read(bytes).Data;
        }
        catch (Exception e) when (e is FcsFormatException or EndOfStreamException or InvalidDataException)
        {
            return [];
        }

        level.ApplyLevelEdit(file, "");
        var zones = level.TownZones();
        var placed = level.Towns().Select(t => (t.InstanceId, (TownPlacement?)t, (IReadOnlyList<ZoneCoordinate>)(zones.GetValueOrDefault(t.InstanceId) ?? [])));
        var deleted = file.Records
            .Where(r => r.StringId == TownListId)
            .SelectMany(list => list.Instances)
            .Where(i => i.Target.Length == 0)
            .Select(i => (i.Id, (TownPlacement?)null, (IReadOnlyList<ZoneCoordinate>)[]));
        return [.. placed, .. deleted];
    }

    /// <summary>
    /// Puts one town into <paramref name="file"/>: its list entry, and its state when it is there. A new town's container number joins
    /// <paramref name="containers"/>.
    /// </summary>
    static void Put(FcsFile file, string id, TownPlacement? now, IReadOnlyList<ZoneCoordinate> zones, WorldLevelData levels, List<int> containers)
    {
        var list = file.Records.FirstOrDefault(r => r.StringId == TownListId);
        if (list is null)
        {
            list = new FcsRecord { Type = (int)FcsRecordType.GamestateTownInstanceList, Name = "0", StringId = TownListId };
            file.Records.Add(list);
        }

        var entry = new FcsInstance { Id = id, Target = now?.TownId ?? "", Position = now?.Position ?? default, Rotation = default };
        list.Instances.RemoveAll(i => i.Id == id);
        list.Instances.Add(entry);
        if (now is null) return;

        string stateId = now.StateId ?? StateIdOf(id);
        entry.States.Add(stateId);
        var state = file.Records.FirstOrDefault(r => r.StringId == stateId);
        if (state is null) file.Records.Add(state = new FcsRecord { Type = (int)FcsRecordType.GamestateTown, Name = "0", StringId = stateId });

        var hand = levels.TownHandle(stateId) ?? NewHand(id, levels);
        hand.Write(state, "hand");
        if (!containers.Contains(hand.C)) containers.Add(hand.C);
        WriteZones(state, id, zones);
    }

    /// <summary>
    /// The state a town's list entry names: its id with <c>-S</c> and the state's type in hexadecimal, as the original names it.
    /// </summary>
    internal static string StateIdOf(string id) => id + "-S" + ((int)FcsRecordType.GamestateTown).ToString("x", CultureInfo.InvariantCulture);

    /// <summary>
    /// A new town's handle: a container number no town or list uses, and a serial of its own.
    /// </summary>
    static Hand NewHand(string id, WorldLevelData levels)
    {
        var used = levels.Level.OfType(FcsRecordType.GamestateTown).Select(s => s.GetInt("handC")).Concat(levels.LevelInfo.Slots).ToHashSet();
        int container = Enumerable.Range(1, used.Count + 1).First(n => !used.Contains(n));
        return new Hand((int)FcsRecordType.Town, container, (int)WorldObjectLayout.Seed(id), 0, 0);
    }

    /// <summary>
    /// The town's own keys of its state: which placement it is and the zones it covers.
    /// </summary>
    static void WriteZones(FcsRecord state, string id, IReadOnlyList<ZoneCoordinate> zones)
    {
        state.Strings["instance"] = id;
        state.Ints["zones_count"] = zones.Count;
        for (int i = 0; i < zones.Count; i++)
        {
            state.Ints[$"zone_x_{i}"] = zones[i].X;
            state.Ints[$"zone_y_{i}"] = zones[i].Y;
        }
    }

    #endregion
}

/// <summary>
/// One town the level editor edited: as the level files have it (null: the editor made it) and as it is now (null: deleted), each with the zones it
/// covers.
/// </summary>
sealed record LevelTownEdit(string Id, TownPlacement? Before, IReadOnlyList<ZoneCoordinate> ZonesBefore, TownPlacement? Now,
    IReadOnlyList<ZoneCoordinate> Zones);
