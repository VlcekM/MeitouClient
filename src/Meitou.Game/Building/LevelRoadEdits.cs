using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;

namespace Meitou.Game.Building;

/// <summary>
/// Serialises road and foliage-removal edits of <see cref="RoadDraft"/> into <c>leveldata.level</c> records (ROAD type 0x35, <c>4-roadlist</c>,
/// <c>5-roadfoliage</c>), and keeps snapshots of the pre-edit level records so switching worlds can revert <see cref="WorldLevelData.Level"/> cleanly.
/// </summary>
sealed class LevelRoadEdits
{
    #region Undo snapshots

    /// <summary>
    /// Original ROAD records (null when created in this session) captured before the first edit in this world, keyed by road id.
    /// </summary>
    readonly Dictionary<string, FcsRecord?> _beforeRoads = new(StringComparer.Ordinal);

    /// <summary>
    /// Original <c>4-roadlist</c> entries (null when absent before this session) captured before the first edit, keyed by road id.
    /// </summary>
    readonly Dictionary<string, FcsInstance?> _beforeList = new(StringComparer.Ordinal);

    /// <summary>
    /// Original <c>5-roadfoliage</c> entries (null when absent before this session) captured before the first edit, keyed by hex slot id.
    /// </summary>
    readonly Dictionary<string, FcsInstance?> _beforeDiscs = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether any road or foliage disc has been edited in this world.
    /// </summary>
    internal bool IsEmpty => _beforeRoads.Count == 0 && _beforeList.Count == 0 && _beforeDiscs.Count == 0;

    /// <summary>
    /// Captures the pre-edit state of <paramref name="roadId"/> from <paramref name="levels"/> if not already recorded.
    /// </summary>
    internal void RememberRoad(WorldLevelData levels, string roadId)
    {
        if (!_beforeRoads.ContainsKey(roadId))
            _beforeRoads[roadId] = levels.Level.Find(roadId)?.ToFcsRecord();

        if (!_beforeList.ContainsKey(roadId))
        {
            var list = levels.Level.Find(WorldLevelData.RoadListId);
            _beforeList[roadId] = list is not null && list.Instances.TryGetValue(roadId, out var entry) && !entry.IsCleared
                ? CopyInstance(entry)
                : null;
        }
    }

    /// <summary>
    /// Captures the pre-edit state of foliage disc <paramref name="slot"/> from <paramref name="levels"/> if not already recorded.
    /// </summary>
    internal void RememberDisc(WorldLevelData levels, int slot)
    {
        string id = slot.ToString("x", CultureInfo.InvariantCulture);
        if (_beforeDiscs.ContainsKey(id)) return;

        var foliage = levels.Level.Find(WorldLevelData.RoadFoliageId);
        _beforeDiscs[id] = foliage is not null && foliage.Instances.TryGetValue(id, out var entry) && !entry.IsCleared
            ? CopyInstance(entry)
            : null;
    }

    /// <summary>
    /// Reverts every road and disc edit recorded for this world back onto <paramref name="levels"/> and clears the undo snapshots.
    /// </summary>
    internal void Revert(WorldLevelData levels)
    {
        if (IsEmpty) return;

        RevertInto(levels);
        Forget();
    }

    /// <summary>
    /// Applies the recorded pre-edit road and disc snapshots onto <paramref name="levels"/> without clearing the snapshots.
    /// </summary>
    internal void RevertInto(WorldLevelData levels)
    {
        if (IsEmpty) return;

        var file = new FcsFile { FileType = FcsFileType.V15 };
        var roadList = new FcsRecord { Type = (int)FcsRecordType.InstanceCollection, Name = "0", StringId = WorldLevelData.RoadListId };
        foreach (var (id, before) in _beforeList)
        {
            roadList.Instances.Add(before is not null
                ? CopyInstance(before)
                : new FcsInstance { Id = id, Target = "", Position = Vector3.Zero, Rotation = Quaternion.Identity });
        }

        if (roadList.Instances.Count > 0) file.Records.Add(roadList);

        foreach (var (_, before) in _beforeRoads)
        {
            if (before is not null) file.Records.Add(CopyRecord(before));
        }

        var foliage = new FcsRecord { Type = (int)FcsRecordType.InstanceCollection, Name = "0", StringId = WorldLevelData.RoadFoliageId };
        foreach (var (id, before) in _beforeDiscs)
        {
            foliage.Instances.Add(before is not null
                ? CopyInstance(before)
                : new FcsInstance { Id = id, Target = "", Position = Vector3.Zero, Rotation = Quaternion.Identity });
        }

        if (foliage.Instances.Count > 0) file.Records.Add(foliage);

        levels.ApplyLevelEdit(file, LevelEdits.ModName);
    }

    /// <summary>
    /// Drops every recorded snapshot.
    /// </summary>
    internal void Forget()
    {
        _beforeRoads.Clear();
        _beforeList.Clear();
        _beforeDiscs.Clear();
    }

    #endregion

    #region Writing and reading

    /// <summary>
    /// Writes changed/created roads, deleted roads and changed foliage discs of <paramref name="draft"/> into <paramref name="file"/>, matching the
    /// original's <c>FUN_14045f2d0</c> layout: ROAD records with <c>length</c>, <c>width</c>, <c>weight</c>, <c>start</c>, <c>end</c>, <c>hidden</c>
    /// and hex-indexed point instances, <c>4-roadlist</c> entries (empty target for deleted), and <c>5-roadfoliage</c> entries (radius in
    /// <see cref="Quaternion.W"/>).
    /// </summary>
    internal static void PutInto(FcsFile file, RoadDraft draft)
    {
        var changedRoads = draft.Roads.Where(r => r.Changed || r.Created).ToList();
        var changedDiscs = draft.Discs.Where(d => d.Changed).ToList();
        if (changedRoads.Count == 0 && draft.DeletedRoadIds.Count == 0 && changedDiscs.Count == 0) return;

        // Assign stable roadlist record and write changed + deleted entries.
        if (changedRoads.Count > 0 || draft.DeletedRoadIds.Count > 0)
        {
            var list = FindOrAddCollection(file, WorldLevelData.RoadListId);
            foreach (var road in changedRoads)
            {
                list.Instances.RemoveAll(i => i.Id == road.Id);
                list.Instances.Add(new FcsInstance { Id = road.Id, Target = road.Id, Position = Vector3.Zero, Rotation = Quaternion.Identity });
                PutRoadRecord(file, road);
            }

            foreach (string deleted in draft.DeletedRoadIds)
            {
                list.Instances.RemoveAll(i => i.Id == deleted);
                list.Instances.Add(new FcsInstance { Id = deleted, Target = "", Position = Vector3.Zero, Rotation = Quaternion.Identity });
                file.Records.RemoveAll(r => r.StringId == deleted && r.Type == (int)FcsRecordType.Road);
            }
        }

        if (changedDiscs.Count > 0)
        {
            var foliage = FindOrAddCollection(file, WorldLevelData.RoadFoliageId);
            foreach (var disc in changedDiscs)
            {
                string id = disc.Slot.ToString("x", CultureInfo.InvariantCulture);
                foliage.Instances.RemoveAll(i => i.Id == id);
                foliage.Instances.Add(new FcsInstance
                {
                    Id = id,
                    Target = "-",
                    Position = disc.Position,
                    Rotation = new Quaternion(0, 0, 0, disc.Radius),
                });
            }
        }
    }

    /// <summary>
    /// Builds an <see cref="FcsFile"/> containing only the changed/deleted roads and changed discs of <paramref name="draft"/>, ready to apply via
    /// <see cref="WorldLevelData.ApplyLevelEdit"/>.
    /// </summary>
    internal static FcsFile FileOf(RoadDraft draft)
    {
        var file = new FcsFile { FileType = FcsFileType.V15 };
        PutInto(file, draft);
        return file;
    }

    /// <summary>
    /// Reads the road and foliage records from a saved <c>leveldata.level</c> byte array (null when unreadable or holding no road/foliage records).
    /// </summary>
    internal static FcsFile? ReadRoadFile(byte[] bytes)
    {
        FcsFile raw;
        try
        {
            raw = LevelFile.Read(bytes).Data;
        }
        catch (Exception e) when (e is FcsFormatException or EndOfStreamException or InvalidDataException)
        {
            return null;
        }

        var subset = new FcsFile { FileType = raw.FileType, NextId = raw.NextId };
        foreach (var r in raw.Records)
        {
            if (r.Type == (int)FcsRecordType.Road || r.StringId is WorldLevelData.RoadListId or WorldLevelData.RoadFoliageId)
                subset.Records.Add(r);
        }

        return subset.Records.Count > 0 ? subset : null;
    }

    /// <summary>
    /// Finds or adds an INSTANCE_COLLECTION record with <paramref name="stringId"/> in <paramref name="file"/>.
    /// </summary>
    static FcsRecord FindOrAddCollection(FcsFile file, string stringId)
    {
        var record = file.Records.FirstOrDefault(r => r.StringId == stringId);
        if (record is not null) return record;

        record = new FcsRecord { Type = (int)FcsRecordType.InstanceCollection, Name = "0", StringId = stringId };
        file.Records.Add(record);
        return record;
    }

    /// <summary>
    /// Writes or replaces the ROAD record of <paramref name="road"/> in <paramref name="file"/>.
    /// </summary>
    static void PutRoadRecord(FcsFile file, RoadDraftRoad road)
    {
        file.Records.RemoveAll(r => r.StringId == road.Id && r.Type == (int)FcsRecordType.Road);
        var record = new FcsRecord { Type = (int)FcsRecordType.Road, Name = "0", StringId = road.Id };
        float length = RoadDraft.Measure(road);
        record.Bools["hidden"] = road.Hidden;
        record.Floats["length"] = length;
        record.Floats["width"] = road.Width;
        record.Floats["weight"] = road.Weight;
        record.Ints["start"] = road.Start.Number;
        record.Ints["end"] = road.End.Number;

        float walked = 0;
        for (int i = 0; i < road.Points.Count; i++)
        {
            if (i > 0) walked += Vector3.Distance(road.Points[i - 1], road.Points[i]);
            float fraction = i == road.Points.Count - 1 ? 1f : length > 0 ? walked / length : 0f;
            record.Instances.Add(new FcsInstance
            {
                Id = i.ToString("x", CultureInfo.InvariantCulture),
                Target = "-",
                Position = road.Points[i],
                Rotation = new Quaternion(fraction, 0, 0, 1),
            });
        }

        file.Records.Add(record);
    }

    /// <summary>
    /// Copies a <see cref="GameInstance"/> to an <see cref="FcsInstance"/>.
    /// </summary>
    static FcsInstance CopyInstance(GameInstance inst)
    {
        var copy = new FcsInstance { Id = inst.Id, Target = inst.Target, Position = inst.Position, Rotation = inst.Rotation };
        copy.States.AddRange(inst.States);
        return copy;
    }

    /// <summary>
    /// Copies an <see cref="FcsInstance"/>.
    /// </summary>
    static FcsInstance CopyInstance(FcsInstance inst)
    {
        var copy = new FcsInstance { Id = inst.Id, Target = inst.Target, Position = inst.Position, Rotation = inst.Rotation };
        copy.States.AddRange(inst.States);
        return copy;
    }

    /// <summary>
    /// Shallow-clones an <see cref="FcsRecord"/>'s fields and instances so re-applying does not alias lists.
    /// </summary>
    static FcsRecord CopyRecord(FcsRecord source)
    {
        var copy = new FcsRecord { Type = source.Type, Name = source.Name, StringId = source.StringId, ByteSize = source.ByteSize };
        foreach (var (k, v) in source.Bools) copy.Bools[k] = v;
        foreach (var (k, v) in source.Floats) copy.Floats[k] = v;
        foreach (var (k, v) in source.Ints) copy.Ints[k] = v;
        foreach (var (k, v) in source.Strings) copy.Strings[k] = v;
        foreach (var (k, v) in source.Filenames) copy.Filenames[k] = v;
        foreach (var (k, v) in source.Vector3S) copy.Vector3S[k] = v;
        foreach (var (k, v) in source.Vector4S) copy.Vector4S[k] = v;
        foreach (var inst in source.Instances) copy.Instances.Add(CopyInstance(inst));
        return copy;
    }

    #endregion
}
