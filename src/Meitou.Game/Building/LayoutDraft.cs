using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Building;

/// <summary>
/// One object of a layout being edited (docs/game/interior-editor.md).
/// </summary>
/// <param name="Id">Its instance id in the layout.</param>
/// <param name="Target">What it is: a BUILDING (furniture, a sign, a node) or an ITEM_PLACEMENT_GROUP.</param>
/// <param name="Position">Its position in the building's frame.</param>
/// <param name="Rotation">Its rotation in the building's frame.</param>
/// <param name="States">The state records its instance lists.</param>
/// <param name="Own">The state the editor gave it, in place of the last of <paramref name="States"/>; null while that one holds.</param>
sealed record LayoutPiece(string Id, string Target, Vector3 Position, Quaternion Rotation, IReadOnlyList<string> States, FcsRecord? Own = null)
{
    /// <summary>
    /// The piece on another floor, inside or outside; <paramref name="state"/> is the one it has now (null: none, as a node's).
    /// </summary>
    internal LayoutPiece OnFloor(int floor, bool outside, GameRecord? state)
    {
        if (state is null) return this;

        var own = state.ToFcsRecord();
        own.Ints["floornum"] = floor;
        int flags = own.Ints.GetValueOrDefault("flags");
        if (state.Type == FcsRecordType.GamestateBuilding) own.Ints["flags"] = outside ? flags | 1 : flags & ~1;
        return this with { Own = own };
    }
}

/// <summary>
/// A layout being edited: its record's fields and its objects, read from a layout and written as another.
/// </summary>
sealed class LayoutDraft
{
    #region Content

    /// <summary>
    /// The fields of the layout's record (<c>is shop</c>, <c>is bar</c>), without its objects.
    /// </summary>
    readonly FcsRecord _fields;

    /// <summary>
    /// The objects, in no order: a layout's are taken in the order of their ids.
    /// </summary>
    internal readonly List<LayoutPiece> Pieces;

    /// <summary>
    /// A draft of <paramref name="layout"/>, an empty one for null; <paramref name="record"/> finds the objects' states.
    /// </summary>
    internal LayoutDraft(GameRecord? layout, Func<string, GameRecord?> record)
    {
        _fields = layout?.ToFcsRecord() ?? new FcsRecord { RecordType = FcsRecordType.InstanceCollection };
        _fields.Instances.Clear();
        Pieces = layout is null ? [] : [.. layout.Instances.Values.Where(i => !i.IsCleared).Select(i => PieceOf(i, record))];
    }

    /// <summary>
    /// The piece an instance of a layout is: a state only a working layout has is the piece's own.
    /// </summary>
    static LayoutPiece PieceOf(GameInstance i, Func<string, GameRecord?> record)
    {
        string? working = i.States.LastOrDefault(IsWorkingState);
        var states = i.States.Where(s => !IsWorkingState(s));
        return new(i.Id, i.Target, i.Position, i.Rotation, [.. states], working is null ? null : record(working)?.ToFcsRecord());
    }

    /// <summary>
    /// The state id of an object of the working layout with string id <paramref name="layout"/>.
    /// </summary>
    internal static string WorkingState(string layout, string piece) => $"{layout}/{piece}";

    /// <summary>
    /// Whether a state is a working layout's (<see cref="WorkingState"/>): no id of the files has the slash.
    /// </summary>
    static bool IsWorkingState(string id) => id.Contains('/');

    /// <summary>
    /// Puts <paramref name="piece"/> in the place of the one with its id.
    /// </summary>
    internal void Replace(LayoutPiece piece)
    {
        int index = Pieces.FindIndex(p => p.Id == piece.Id);
        if (index >= 0) Pieces[index] = piece;
    }

    /// <summary>
    /// Adds a new object with <paramref name="own"/> as its state. Its id comes after every id of the files, so the other objects keep their places.
    /// </summary>
    internal LayoutPiece Add(string target, Vector3 position, Quaternion rotation, FcsRecord own)
    {
        int n = 1;
        while (Pieces.Any(p => p.Id == NewId(n))) n++;

        var piece = new LayoutPiece(NewId(n), target, position, rotation, [], own);
        Pieces.Add(piece);
        return piece;
    }

    /// <summary>
    /// The id of a new object until its layout is saved.
    /// </summary>
    static string NewId(int n) => $"~{n.ToString("D5", CultureInfo.InvariantCulture)}";

    #endregion

    #region Records

    /// <summary>
    /// The records of the draft as layout <paramref name="name"/> with string id <paramref name="id"/> of <paramref name="building"/>: the layout's,
    /// then the states its objects have of their own, named by <paramref name="stateOf"/>.
    /// </summary>
    internal List<FcsRecord> Records(string id, string name, string building, bool exterior, Func<LayoutPiece, string> stateOf)
    {
        var layout = Fields(id, name);
        layout.Strings["associated building"] = building;
        layout.Bools["is exterior"] = exterior;

        var records = new List<FcsRecord> { layout };
        foreach (var piece in Pieces)
        {
            var instance = new FcsInstance { Id = piece.Id, Target = piece.Target, Position = piece.Position, Rotation = piece.Rotation };
            instance.States.AddRange(piece.States);
            layout.Instances.Add(instance);
            if (piece.Own is not { } own) continue;

            string stateId = stateOf(piece);
            instance.States.Remove(stateId);
            instance.States.Add(stateId);
            records.Add(Named(own, stateId));
        }

        return records;
    }

    /// <summary>
    /// A new record with the draft's fields.
    /// </summary>
    FcsRecord Fields(string id, string name)
    {
        var record = GameRecord.Local(_fields, "").ToFcsRecord();
        (record.StringId, record.Name) = (id, name);
        return record;
    }

    /// <summary>
    /// A state record's fields under string id <paramref name="id"/>.
    /// </summary>
    static FcsRecord Named(FcsRecord state, string id)
    {
        var record = GameRecord.Local(state, "").ToFcsRecord();
        record.StringId = id;
        return record;
    }

    #endregion

    #region New objects' states

    /// <summary>
    /// The state of a new object of <paramref name="record"/>, as the original's editor writes it (docs/game/interior-editor.md "Saving"): a node's
    /// has its floor alone, an item group's names its group, a building's is that of a finished one switched on.
    /// </summary>
    internal static FcsRecord NewState(GameDatabase db, GameRecord record, int floor, bool outside, Vector3 local, float worldY, string owner)
    {
        if (record.Type == FcsRecordType.ItemPlacementGroup) return GroupState(record, floor);

        var state = new FcsRecord { RecordType = FcsRecordType.GamestateBuilding, Name = "0" };
        state.Strings["owner faction ID"] = owner;
        if (record.GetBool("is node"))
        {
            state.Ints["floor"] = floor;
            return state;
        }

        state.Bools["is complete"] = true;
        state.Bools["is inside building"] = true;
        state.Bools["destroyed"] = false;
        state.Floats["world Y pos"] = worldY;
        state.Floats["player furniture Y offset"] = local.Y;
        state.Ints["version"] = 270;
        state.Ints["floornum"] = floor;
        state.Ints["flags"] = outside ? 1 : 0;
        state.Strings["name"] = record.Name;
        InteriorSave.WriteFinished(state, db, record);
        return state;
    }

    /// <summary>
    /// The state of a new item group.
    /// </summary>
    static FcsRecord GroupState(GameRecord group, int floor)
    {
        var state = new FcsRecord { RecordType = FcsRecordType.ItemPlacementGroup, Name = "0" };
        state.Bools["is inside building"] = true;
        state.Floats["respawn time"] = 0;
        state.Ints["floornum"] = floor;
        state.Strings["base data sid"] = group.StringId;
        return state;
    }

    #endregion
}
