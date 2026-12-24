using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;

namespace Meitou.Game.Building;

/// <summary>
/// The building layouts the level editor changed (docs/game/interior-editor.md): the working layouts of this world's buildings, which a game save
/// keeps, and the layouts saved into a mod since the game started, which stay whatever world comes. The game's own records are never touched:
/// <see cref="All"/> goes over them.
/// </summary>
sealed class LevelLayoutEdits
{
    #region Records

    /// <summary>
    /// The layouts saved into a mod or deleted from it since the game started, with their objects' states; null for a deleted one.
    /// </summary>
    readonly Dictionary<string, GameRecord?> _saved = new(StringComparer.Ordinal);

    /// <summary>
    /// The working layouts of this world, with their objects' states.
    /// </summary>
    Dictionary<string, GameRecord?> _working = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether this world has a working layout.
    /// </summary>
    internal bool HasWorking => _working.Count > 0;

    /// <summary>
    /// The layouts saved or deleted since the game started, by string id.
    /// </summary>
    internal IEnumerable<string> SavedLayouts =>
        _saved.Where(r => r.Value is null || r.Value.Type == FcsRecordType.InstanceCollection).Select(r => r.Key);

    /// <summary>
    /// Every edit, for <see cref="WorldLevelData.LayoutEdits"/>.
    /// </summary>
    internal EditedLayouts All => With(_working);

    /// <summary>
    /// The saved layouts and the working ones of a game save's file (null: none): what the next world has.
    /// </summary>
    internal EditedLayouts ForSave(byte[]? file) => With(Read(file));

    /// <summary>
    /// The saved layouts with <paramref name="working"/>.
    /// </summary>
    EditedLayouts With(Dictionary<string, GameRecord?> working)
    {
        if (_saved.Count + working.Count == 0) return EditedLayouts.None;

        var all = new Dictionary<string, GameRecord?>(_saved, StringComparer.Ordinal);
        foreach (var (id, record) in working) all[id] = record;
        return new(all);
    }

    #endregion

    #region Working layouts

    /// <summary>
    /// The string id of layout <paramref name="name"/> of BUILDING <paramref name="building"/>, as the original names it.
    /// </summary>
    internal static string IdOf(string building, string name, bool exterior) => $"{(exterior ? BuildingLayouts.ExteriorPrefix : "")}{building}-{name}";

    /// <summary>
    /// Makes working layout <paramref name="name"/> of <paramref name="building"/> what <paramref name="draft"/> holds.
    /// </summary>
    internal void PutWorking(string name, string building, bool exterior, LayoutDraft draft)
    {
        string id = IdOf(building, name, exterior);
        DropWorking(id);
        foreach (var record in draft.Records(id, name, building, exterior, piece => LayoutDraft.WorkingState(id, piece.Id)))
            _working[record.StringId] = GameRecord.Local(record, LevelEdits.ModName);
    }

    /// <summary>
    /// Forgets a working layout and its objects' states.
    /// </summary>
    internal void DropWorking(string id)
    {
        string states = LayoutDraft.WorkingState(id, "");
        foreach (string key in _working.Keys.Where(k => k == id || k.StartsWith(states, StringComparison.Ordinal)).ToList()) _working.Remove(key);
    }

    /// <summary>
    /// The world's working layouts as an <c>interiors.level</c> file for its game save.
    /// </summary>
    internal byte[] Write() => Bytes(new FcsFile { FileType = FcsFileType.V15 }, _working.Values.OfType<GameRecord>());

    /// <summary>
    /// Another world came, with the working layouts of its game save (null: none).
    /// </summary>
    internal void FollowWorld(byte[]? file) => _working = Read(file);

    /// <summary>
    /// The records of a file <see cref="Write"/> made; none for one that does not read.
    /// </summary>
    static Dictionary<string, GameRecord?> Read(byte[]? file)
    {
        var records = new Dictionary<string, GameRecord?>(StringComparer.Ordinal);
        if (file is null) return records;

        try
        {
            foreach (var record in LevelFile.Read(file).Data.Records) records[record.StringId] = GameRecord.Local(record, LevelEdits.ModName);
        }
        catch (Exception e) when (e is FcsFormatException or EndOfStreamException or InvalidDataException)
        {
            records.Clear();
        }

        return records;
    }

    /// <summary>
    /// <paramref name="file"/> with <paramref name="records"/> added, as bytes.
    /// </summary>
    static byte[] Bytes(FcsFile file, IEnumerable<GameRecord> records)
    {
        foreach (var record in records) file.Records.Add(record.ToFcsRecord());
        foreach (var record in file.Records.Where(r => r.ByteSize == 0)) record.ByteSize = 1;   // the writer then puts the real size

        using var stream = new MemoryStream();
        FcsWriter.Write(file, stream);
        return stream.ToArray();
    }

    #endregion

    #region Saving a layout

    /// <summary>
    /// The state fields of a running world that name its objects, which a mod's file does without.
    /// </summary>
    static readonly string[] Handles = ["handle", "isInsideBuilding"];

    /// <summary>
    /// The number the next saved object's id takes; 0 before the first save.
    /// </summary>
    int _nextId;

    /// <summary>
    /// Makes <paramref name="draft"/> the layout <paramref name="target"/> names, from now on in every world. An object keeps its id when the layout
    /// had it before, else it gets a new one with <paramref name="mod"/> in it and a state of its own. <paramref name="find"/> finds the records as
    /// they were. Returns the new id of each object.
    /// </summary>
    internal Dictionary<string, string> Save(LayoutTarget target, LayoutDraft draft, Func<string, GameRecord?> find, InteriorLayers layers, string mod)
    {
        if (_nextId == 0) _nextId = layers.HighestNumber() + 1;

        var earlier = find(target.Id);
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < draft.Pieces.Count; i++)
        {
            var piece = draft.Pieces[i];
            if (earlier?.Instances.GetValueOrDefault(piece.Id) is not { IsCleared: false }) draft.Pieces[i] = Renamed(piece, find, mod);
            ids[piece.Id] = draft.Pieces[i].Id;
        }

        foreach (var record in draft.Records(target.Id, target.Name, target.Building, target.Exterior, piece => StateIdOf(piece, find)))
        {
            foreach (string key in record.Ints.Keys.Where(k => Handles.Any(h => k.StartsWith(h, StringComparison.Ordinal))).ToList())
                record.Ints.Remove(key);
            _saved[record.StringId] = GameRecord.Local(record, mod);
        }

        return ids;
    }

    /// <summary>
    /// The object under a new id, with a state of its own: a layout saved under another name shares none with the one it was made from.
    /// </summary>
    LayoutPiece Renamed(LayoutPiece piece, Func<string, GameRecord?> find, string mod)
    {
        string id = $"{(_nextId++).ToString(CultureInfo.InvariantCulture)}-{mod}-INGAME";
        var own = piece.Own ?? (ObjectState(piece, find) is { } state ? find(state)?.ToFcsRecord() : null);
        return piece with { Id = id, Own = own, States = [.. piece.States.Where(s => !IsObjectState(find(s)))] };
    }

    /// <summary>
    /// The state id of a saved object: the one it has, else its id with <c>-S</c> and the state's type in hexadecimal.
    /// </summary>
    static string StateIdOf(LayoutPiece piece, Func<string, GameRecord?> find) =>
        ObjectState(piece, find) ?? $"{piece.Id}-S{piece.Own!.Type.ToString("x", CultureInfo.InvariantCulture)}";

    /// <summary>
    /// The state the object is made from: the last of its states that is one of an object (a container lists its inventory too).
    /// </summary>
    static string? ObjectState(LayoutPiece piece, Func<string, GameRecord?> find) => piece.States.LastOrDefault(s => IsObjectState(find(s)));

    /// <summary>
    /// Whether a state is a building's or an item group's.
    /// </summary>
    static bool IsObjectState(GameRecord? state) => state?.Type is FcsRecordType.GamestateBuilding or FcsRecordType.ItemPlacementGroup;

    /// <summary>
    /// Deletes a layout, from now on in every world.
    /// </summary>
    internal void Delete(string id) => _saved[id] = null;

    #endregion

    #region The mod's file

    /// <summary>
    /// The mod's <c>interiors.level</c> with layout <paramref name="id"/> as it is now, over what the file has (<paramref name="earlier"/>, null:
    /// none): only what differs from the layers before the mod (<paramref name="below"/>), as the original writes it.
    /// </summary>
    internal byte[] FileWith(string id, FcsFile? earlier, GameDatabase below)
    {
        var file = earlier ?? new FcsFile { FileType = FcsFileType.V15 };
        var dropped = DropFrom(file, id);

        var records = _saved[id] is { } layout ? Changes(layout, below) : Removal(id, below);

        // The states an earlier session wrote, of the objects that are still as they were then.
        var named = records.SelectMany(r => r.Instances).SelectMany(i => i.States).ToHashSet(StringComparer.Ordinal);
        records.AddRange(dropped.Where(d => named.Contains(d.StringId) && records.All(r => r.StringId != d.StringId)).ToList());

        file.Records.RemoveAll(old => records.Any(r => r.StringId == old.StringId));
        file.Records.AddRange(records);

        file.NextId = Math.Max(file.NextId, _nextId);
        return Bytes(file, []);
    }

    /// <summary>
    /// Takes a layout and the states its objects name out of a file; the records taken out.
    /// </summary>
    static List<FcsRecord> DropFrom(FcsFile file, string id)
    {
        if (file.Records.FirstOrDefault(r => r.StringId == id) is not { } old) return [];

        var ids = old.Instances.SelectMany(i => i.States).Append(id).ToHashSet(StringComparer.Ordinal);
        var dropped = file.Records.Where(r => ids.Contains(r.StringId)).ToList();
        file.Records.RemoveAll(dropped.Contains);
        return dropped;
    }

    /// <summary>
    /// The record that deletes a layout of the layers before the mod; nothing for one only the mod had.
    /// </summary>
    static List<FcsRecord> Removal(string id, GameDatabase below)
    {
        if (below.Find(id) is not { } layout) return [];

        var removal = new FcsRecord { RecordType = FcsRecordType.InstanceCollection, Name = layout.Name, StringId = id };
        removal.Bools[FcsRecord.RemovedKey] = true;
        return [removal];
    }

    /// <summary>
    /// What makes <paramref name="layout"/> of the one the layers before the mod have: its fields, the objects that are new or stand elsewhere, an
    /// entry without a target for each that is gone, and the states that are not theirs.
    /// </summary>
    List<FcsRecord> Changes(GameRecord layout, GameDatabase below)
    {
        var record = layout.ToFcsRecord();
        var before = below.Find(layout.StringId);
        var states = new List<FcsRecord>();
        record.Instances.Clear();

        foreach (var now in layout.Instances.Values.Where(i => !i.IsCleared))
        {
            var own = now.States.Select(s => _saved.GetValueOrDefault(s)).OfType<GameRecord>().ToList();
            bool same = before?.Instances.GetValueOrDefault(now.Id) is { } old
                && old.Target == now.Target && old.Position == now.Position && old.Rotation == now.Rotation && own.Count == 0;
            if (same) continue;

            var entry = new FcsInstance { Id = now.Id, Target = now.Target, Position = now.Position, Rotation = now.Rotation };
            entry.States.AddRange(now.States);
            record.Instances.Add(entry);
            states.AddRange(own.Select(s => s.ToFcsRecord()));
        }

        var kept = layout.Instances;
        var gone = before?.Instances.Values.Where(i => !i.IsCleared && kept.GetValueOrDefault(i.Id) is not { IsCleared: false }) ?? [];
        foreach (var old in gone) record.Instances.Add(new FcsInstance { Id = old.Id, Target = "", Position = old.Position, Rotation = old.Rotation });

        return [record, .. states];
    }

    #endregion
}

/// <summary>
/// A layout's place: the BUILDING it belongs to, its name and its side.
/// </summary>
sealed record LayoutTarget(string Building, string Name, bool Exterior)
{
    /// <summary>
    /// The layout's string id.
    /// </summary>
    internal string Id => LevelLayoutEdits.IdOf(Building, Name, Exterior);
}

/// <summary>
/// What a layout is saved without: objects that stand where another does (the original's "Save Layout" message).
/// </summary>
static class LayoutDuplicates
{
    /// <summary>
    /// The square of how near a building and a node stand to an earlier one of their kind to be its duplicate (the original's).
    /// </summary>
    const float BuildingReach = 0.01f, NodeReach = 10;

    /// <summary>
    /// Takes the duplicates out of <paramref name="draft"/>; how many buildings and nodes went. An item group is neither.
    /// </summary>
    internal static (int Buildings, int Nodes) Drop(LayoutDraft draft, GameDatabase db)
    {
        int buildings = DropNear(draft, p => IsBuilding(p, db, node: false), BuildingReach);
        int nodes = DropNear(draft, p => IsBuilding(p, db, node: true), NodeReach);
        return (buildings, nodes);
    }

    /// <summary>
    /// Whether a piece is a node, or a building that is none.
    /// </summary>
    static bool IsBuilding(LayoutPiece piece, GameDatabase db, bool node) =>
        db.Find(piece.Target) is { Type: FcsRecordType.Building } record && record.GetBool("is node") == node;

    /// <summary>
    /// Takes out each piece of a kind within the square root of <paramref name="reach"/> of an earlier one.
    /// </summary>
    static int DropNear(LayoutDraft draft, Func<LayoutPiece, bool> kind, float reach)
    {
        var kept = new List<Vector3>();
        return draft.Pieces.RemoveAll(piece =>
        {
            if (!kind(piece)) return false;
            if (kept.Any(at => Vector3.DistanceSquared(at, piece.Position) < reach)) return true;

            kept.Add(piece.Position);
            return false;
        });
    }
}
