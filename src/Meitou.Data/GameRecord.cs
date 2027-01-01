using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Localisation;

namespace Meitou.Data;

/// <summary>
/// A record after every file in the load order has been applied (see <see cref="GameDatabase"/>).
/// </summary>
public sealed class GameRecord
{
    /// <summary>
    /// Shared empty read-only bool table returned when a record has no bool fields.
    /// </summary>
    static readonly IReadOnlyDictionary<string, bool> EmptyBools = System.Collections.ObjectModel.ReadOnlyDictionary<string, bool>.Empty;

    /// <summary>
    /// Shared empty read-only float table returned when a record has no float fields.
    /// </summary>
    static readonly IReadOnlyDictionary<string, float> EmptyFloats = System.Collections.ObjectModel.ReadOnlyDictionary<string, float>.Empty;

    /// <summary>
    /// Shared empty read-only int table returned when a record has no int fields.
    /// </summary>
    static readonly IReadOnlyDictionary<string, int> EmptyInts = System.Collections.ObjectModel.ReadOnlyDictionary<string, int>.Empty;

    /// <summary>
    /// Shared empty read-only vector3 table returned when a record has no vector3 fields.
    /// </summary>
    static readonly IReadOnlyDictionary<string, Vector3> EmptyVector3S = System.Collections.ObjectModel.ReadOnlyDictionary<string, Vector3>.Empty;

    /// <summary>
    /// Shared empty read-only vector4 table returned when a record has no vector4 fields.
    /// </summary>
    static readonly IReadOnlyDictionary<string, Vector4> EmptyVector4S = System.Collections.ObjectModel.ReadOnlyDictionary<string, Vector4>.Empty;

    /// <summary>
    /// Shared empty read-only string table returned when a record has no string or filename fields.
    /// </summary>
    static readonly IReadOnlyDictionary<string, string> EmptyStrings = System.Collections.ObjectModel.ReadOnlyDictionary<string, string>.Empty;

    /// <summary>
    /// Shared empty read-only instances table returned when a record has no placed instances.
    /// </summary>
    static readonly IReadOnlyDictionary<string, GameInstance> EmptyInstances =
        System.Collections.ObjectModel.ReadOnlyDictionary<string, GameInstance>.Empty;

    /// <summary>
    /// The reference lists by name, each mapping a target string id to its values, in the order first set; null until first set.
    /// </summary>
    OrderedDictionary<string, OrderedDictionary<string, ReferenceValues>>? _references;

    /// <summary>
    /// The placed instances by id, in the order first set; null until first set.
    /// </summary>
    OrderedDictionary<string, GameInstance>? _instances;

    /// <summary>
    /// Backing field for <see cref="ModifiedBy"/>; null until first accessed.
    /// </summary>
    List<string>? _modifiedBy;

    /// <summary>
    /// Backing field for <see cref="BoolTable"/>; null until first written.
    /// </summary>
    Dictionary<string, bool>? _bools;

    /// <summary>
    /// Backing field for <see cref="FloatTable"/>; null until first written.
    /// </summary>
    Dictionary<string, float>? _floats;

    /// <summary>
    /// Backing field for <see cref="IntTable"/>; null until first written.
    /// </summary>
    Dictionary<string, int>? _ints;

    /// <summary>
    /// Backing field for <see cref="Vector3Table"/>; null until first written.
    /// </summary>
    Dictionary<string, Vector3>? _vector3S;

    /// <summary>
    /// Backing field for <see cref="Vector4Table"/>; null until first written.
    /// </summary>
    Dictionary<string, Vector4>? _vector4S;

    /// <summary>
    /// Backing field for <see cref="StringTable"/>; null until first written.
    /// </summary>
    Dictionary<string, string>? _strings;

    /// <summary>
    /// Backing field for <see cref="FilenameTable"/>; null until first written.
    /// </summary>
    Dictionary<string, string>? _filenames;

    /// <summary>
    /// The bools a mod gave another value than the record was made with, by key, with the value they had (null for a key the record had none of);
    /// null until a mod changes one (<see cref="GetMadeBool"/>).
    /// </summary>
    Dictionary<string, bool?>? _madeBools;

    /// <summary>
    /// The data files' name once a translation renamed the record; null while it has not.
    /// </summary>
    string? _baseName;

    /// <summary>
    /// A record no data file holds, with no fields (each read gives its fallback): the source and owner of a mesh the engine places itself (a code
    /// mod's moving mesh, docs/modding.md "Moving meshes"). Its definer is empty.
    /// </summary>
    public static GameRecord Synthetic(string stringId, FcsRecordType type, string name)
    {
        ArgumentNullException.ThrowIfNull(stringId);
        ArgumentNullException.ThrowIfNull(name);
        return new GameRecord(stringId, type, name, "") { IsLocal = true };
    }

    /// <summary>
    /// Whether no other copy of the game data has this record under its string id: a record of a level file's own database (a placement's state,
    /// <see cref="GameDatabase.LocalRecords"/>) or a synthetic one. A replica session sends such a record whole (<see cref="ToFcsRecord"/>,
    /// <see cref="Local"/>) where it sends any other as its string id.
    /// </summary>
    public bool IsLocal { get; internal init; }

    /// <summary>
    /// A local record (<see cref="IsLocal"/>) made from the fields <see cref="ToFcsRecord"/> gave on another machine, defined by
    /// <paramref name="definedBy"/>.
    /// </summary>
    public static GameRecord Local(FcsRecord fields, string definedBy)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var record = new GameRecord(fields.StringId, fields.RecordType, fields.Name, definedBy) { IsLocal = true };
        GameDatabase.CopyFields(fields, record);
        return record;
    }

    /// <summary>
    /// The record's identity and fields as an <see cref="FcsRecord"/> (the carrier <see cref="Local"/> reads back).
    /// </summary>
    public FcsRecord ToFcsRecord()
    {
        var fields = new FcsRecord { RecordType = Type, Name = BaseName, StringId = StringId };
        if (_bools is { Count: > 0 })
            foreach (var (key, value) in _bools) fields.Bools[key] = value;
        if (_floats is { Count: > 0 })
            foreach (var (key, value) in _floats) fields.Floats[key] = value;
        if (_ints is { Count: > 0 })
            foreach (var (key, value) in _ints) fields.Ints[key] = value;
        if (_vector3S is { Count: > 0 })
            foreach (var (key, value) in _vector3S) fields.Vector3S[key] = value;
        if (_vector4S is { Count: > 0 })
            foreach (var (key, value) in _vector4S) fields.Vector4S[key] = value;
        if (_strings is { Count: > 0 })
            foreach (var (key, value) in _strings) fields.Strings[key] = value;
        if (_filenames is { Count: > 0 })
            foreach (var (key, value) in _filenames) fields.Filenames[key] = value;

        if (_references is { Count: > 0 })
        {
            foreach (var (list, targets) in _references)
                fields.References[list] = [.. targets.Select(t => new FcsReference(t.Key, t.Value.Value0, t.Value.Value1, t.Value.Value2))];
        }

        if (_instances is { Count: > 0 })
            foreach (var instance in _instances.Values) fields.Instances.Add(InstanceFields(instance));

        return fields;
    }

    /// <summary>
    /// An instance as the fields of a file's instance.
    /// </summary>
    static FcsInstance InstanceFields(GameInstance instance)
    {
        var fields = new FcsInstance { Id = instance.Id, Target = instance.Target, Position = instance.Position, Rotation = instance.Rotation };
        fields.States.AddRange(instance.States);
        return fields;
    }

    /// <summary>
    /// A record created by <see cref="GameDatabase"/> from the first file that names <paramref name="stringId"/>.
    /// </summary>
    internal GameRecord(string stringId, FcsRecordType type, string name, string definedBy)
    {
        StringId = stringId;
        Type = type;
        Name = name;
        DefinedBy = definedBy;
    }

    /// <summary>
    /// The unique key, <c>"&lt;number&gt;-&lt;creating file&gt;"</c> (<see cref="FcsRecord.StringId"/>).
    /// </summary>
    public string StringId { get; }

    /// <summary>
    /// The type of the first file's record; a later file with another type is reported and ignored.
    /// </summary>
    public FcsRecordType Type { get; }

    /// <summary>
    /// The name shown to the player: a translation file renames records (docs/formats/localisation.md), so this is in the active language.
    /// </summary>
    public string Name { get; internal set; }

    /// <summary>
    /// The name the data files gave the record, before a translation file renamed it. Code that finds a record by its English name (the player's
    /// faction, a start, the global constants) must compare this, never <see cref="Name"/>.
    /// </summary>
    public string BaseName => _baseName ?? Name;

    /// <summary>
    /// Renames the record from a translation file, keeping the first name as <see cref="BaseName"/>.
    /// </summary>
    internal void Translate(string translated)
    {
        _baseName ??= Name;
        Name = translated;
    }

    /// <summary>
    /// Renames the record from a data file: the new name is the data's, so a translation an earlier file was given no longer applies to
    /// <see cref="BaseName"/> (a mod loading after the core translation that renames a record names it in every language until its own
    /// translation renames it).
    /// </summary>
    internal void Rename(string name)
    {
        _baseName = null;
        Name = name;
    }

    /// <summary>
    /// The file that defined the record.
    /// </summary>
    public string DefinedBy { get; }

    /// <summary>
    /// Files that changed the record after <see cref="DefinedBy"/>, in load order.
    /// </summary>
    public List<string> ModifiedBy => _modifiedBy ??= [];

    // One table per value kind, as in the game: a value only replaces the same key of the same kind, so a
    // record can hold e.g. a string and a filename under one key.
    /// <summary>
    /// The bool values by key, created on first write.
    /// </summary>
    internal Dictionary<string, bool> BoolTable => _bools ??= new(StringComparer.Ordinal);

    /// <summary>
    /// The float values by key, created on first write.
    /// </summary>
    internal Dictionary<string, float> FloatTable => _floats ??= new(StringComparer.Ordinal);

    /// <summary>
    /// The int values by key, created on first write.
    /// </summary>
    internal Dictionary<string, int> IntTable => _ints ??= new(StringComparer.Ordinal);

    /// <summary>
    /// The vector values by key, created on first write.
    /// </summary>
    internal Dictionary<string, Vector3> Vector3Table => _vector3S ??= new(StringComparer.Ordinal);

    /// <summary>
    /// The quaternion values by key, stored x, y, z, w, created on first write.
    /// </summary>
    internal Dictionary<string, Vector4> Vector4Table => _vector4S ??= new(StringComparer.Ordinal);

    /// <summary>
    /// The string values by key, created on first write.
    /// </summary>
    internal Dictionary<string, string> StringTable => _strings ??= new(StringComparer.Ordinal);

    /// <summary>
    /// The file path values by key, created on first write.
    /// </summary>
    internal Dictionary<string, string> FilenameTable => _filenames ??= new(StringComparer.Ordinal);

    /// <summary>
    /// The bool values by key without allocating when absent.
    /// </summary>
    internal Dictionary<string, bool>? BoolTableOrNull => _bools;

    /// <summary>
    /// The float values by key without allocating when absent.
    /// </summary>
    internal Dictionary<string, float>? FloatTableOrNull => _floats;

    /// <summary>
    /// The int values by key without allocating when absent.
    /// </summary>
    internal Dictionary<string, int>? IntTableOrNull => _ints;

    /// <summary>
    /// The vector3 values by key without allocating when absent.
    /// </summary>
    internal Dictionary<string, Vector3>? Vector3TableOrNull => _vector3S;

    /// <summary>
    /// The vector4 values by key without allocating when absent.
    /// </summary>
    internal Dictionary<string, Vector4>? Vector4TableOrNull => _vector4S;

    /// <summary>
    /// The string values by key without allocating when absent.
    /// </summary>
    internal Dictionary<string, string>? StringTableOrNull => _strings;

    /// <summary>
    /// The filename values by key without allocating when absent.
    /// </summary>
    internal Dictionary<string, string>? FilenameTableOrNull => _filenames;

    /// <summary>
    /// The bool values by key.
    /// </summary>
    public IReadOnlyDictionary<string, bool> Bools => _bools ?? EmptyBools;

    /// <summary>
    /// The float values by key.
    /// </summary>
    public IReadOnlyDictionary<string, float> Floats => _floats ?? EmptyFloats;

    /// <summary>
    /// The int values by key.
    /// </summary>
    public IReadOnlyDictionary<string, int> Ints => _ints ?? EmptyInts;

    /// <summary>
    /// The vector values by key.
    /// </summary>
    public IReadOnlyDictionary<string, Vector3> Vector3S => _vector3S ?? EmptyVector3S;

    /// <summary>
    /// The quaternion values by key, stored x, y, z, w.
    /// </summary>
    public IReadOnlyDictionary<string, Vector4> Vector4S => _vector4S ?? EmptyVector4S;

    /// <summary>
    /// The string values by key (file paths are in <see cref="Filenames"/>).
    /// </summary>
    public IReadOnlyDictionary<string, string> Strings => _strings ?? EmptyStrings;

    /// <summary>
    /// File path fields (a separate table from <see cref="Strings"/>).
    /// </summary>
    public IReadOnlyDictionary<string, string> Filenames => _filenames ?? EmptyStrings;

    /// <summary>
    /// The names of the record's reference lists (a list stays named when a mod removes all its entries).
    /// </summary>
    public IEnumerable<string> ReferenceLists => _references is not null ? _references.Keys : [];

    /// <summary>
    /// The entries of reference list <paramref name="list"/> in the order first set; empty when there is no such list. Builds a new list each call.
    /// </summary>
    public IReadOnlyList<GameReference> GetReferences(string list) =>
        _references is not null && _references.TryGetValue(list, out var refs) ? refs.Select(kv => new GameReference(kv.Key, kv.Value)).ToList() : [];

    /// <summary>
    /// The number of entries of reference list <paramref name="list"/> (<see cref="GetReferences"/>' count, without building the list).
    /// </summary>
    public int ReferenceCount(string list) => _references is not null && _references.TryGetValue(list, out var refs) ? refs.Count : 0;

    /// <summary>
    /// First target in merge order without materializing the list, null for a missing or empty list.
    /// </summary>
    public string? FirstTarget(string list) =>
        _references is not null && _references.TryGetValue(list, out var refs) && refs.Count > 0 ? refs.GetAt(0).Key : null;

    /// <summary>
    /// First linked record of the given type in list and target order, without copying the references.
    /// </summary>
    internal GameRecord? FirstLinked(GameDatabase db, FcsRecordType type)
    {
        if (_references is null) return null;

        foreach (var list in _references.Values)
        {
            foreach (var target in list.Keys)
            {
                if (db.Find(target) is { } record && record.Type == type) return record;
            }
        }

        return null;
    }

    /// <summary>
    /// The placed instances by id, in the order first set; a cleared one has an empty target.
    /// </summary>
    public IReadOnlyDictionary<string, GameInstance> Instances => _instances ?? EmptyInstances;

    /// <summary>
    /// The bool <paramref name="key"/>, or <paramref name="fallback"/> when the record has none.
    /// </summary>
    public bool GetBool(string key, bool fallback = false) => _bools is not null ? _bools.GetValueOrDefault(key, fallback) : fallback;

    /// <summary>
    /// The bool <paramref name="key"/> as the record was made with it: by the base game's files together, or by the mod that defines the record.
    /// A value another mod gave it later does not count. <paramref name="fallback"/> when the record was made without one.
    /// </summary>
    public bool GetMadeBool(string key, bool fallback = false) =>
        _madeBools is not null && _madeBools.TryGetValue(key, out bool? made) ? made ?? fallback : GetBool(key, fallback);

    /// <summary>
    /// Keeps the value each bool of <paramref name="changes"/> has now, before a mod's change to the record is merged, where the change gives it
    /// another one and no earlier mod did (<see cref="GetMadeBool"/>).
    /// </summary>
    internal void KeepMadeBools(OrderedDictionary<string, bool> changes)
    {
        foreach (var (key, value) in changes)
        {
            bool? made = _bools is not null && _bools.TryGetValue(key, out bool had) ? had : null;
            if (made != value) (_madeBools ??= new(StringComparer.Ordinal)).TryAdd(key, made);
        }
    }

    /// <summary>
    /// The float <paramref name="key"/>, or <paramref name="fallback"/> when the record has none.
    /// </summary>
    public float GetFloat(string key, float fallback = 0) => _floats is not null ? _floats.GetValueOrDefault(key, fallback) : fallback;

    /// <summary>
    /// The int <paramref name="key"/>, or <paramref name="fallback"/> when the record has none.
    /// </summary>
    public int GetInt(string key, int fallback = 0) => _ints is not null ? _ints.GetValueOrDefault(key, fallback) : fallback;

    /// <summary>
    /// The string <paramref name="key"/>, or <paramref name="fallback"/> when the record has none.
    /// </summary>
    public string GetString(string key, string fallback = "") => _strings is not null ? _strings.GetValueOrDefault(key, fallback) : fallback;

    /// <summary>
    /// <see cref="Name"/> as the mods' text sources show it (<see cref="ShownText.Record"/>), for one item tagged
    /// <paramref name="tag"/> ("" none). Display only: anything the game decides reads <see cref="Name"/> or <see cref="BaseName"/>.
    /// </summary>
    public string ShownName(string tag = "") => ShownText.Record(StringId, Name, ShownText.RecordName, tag);

    /// <summary>
    /// String field <paramref name="key"/> (<see cref="GetString"/>) as the mods' text sources show it
    /// (<see cref="ShownText.Record"/>, the field named by <paramref name="key"/>). Display only.
    /// </summary>
    public string GetShownString(string key, string fallback = "") => ShownText.Record(StringId, GetString(key, fallback), key);

    /// <summary>
    /// The file path <paramref name="key"/>, or <paramref name="fallback"/> when the record has none.
    /// </summary>
    public string GetPath(string key, string fallback = "") => _filenames is not null ? _filenames.GetValueOrDefault(key, fallback) : fallback;

    /// <summary>
    /// The reference list <paramref name="list"/> to change, created empty when the record has none.
    /// </summary>
    internal OrderedDictionary<string, ReferenceValues> ReferenceList(string list)
    {
        var references = _references ??= new(StringComparer.Ordinal);
        if (!references.TryGetValue(list, out var refs))
            references[list] = refs = new(StringComparer.Ordinal);

        return refs;
    }

    /// <summary>
    /// The instances for <see cref="GameDatabase"/> to merge into, created on first write.
    /// </summary>
    internal OrderedDictionary<string, GameInstance> MutableInstances => _instances ??= new(StringComparer.Ordinal);

    public override string ToString() => $"{StringId} {Name} ({Type})";
}

/// <summary>
/// The three ints of a reference entry, whose meaning depends on the list (<see cref="FcsReference"/>).
/// </summary>
public readonly record struct ReferenceValues(int Value0, int Value1, int Value2);

/// <summary>
/// One entry of a merged reference list: the target's string id and its values.
/// </summary>
public readonly record struct GameReference(string TargetStringId, ReferenceValues Values);

/// <summary>
/// A placed instance of a merged record (<see cref="FcsInstance"/> after every file has been applied).
/// </summary>
public sealed class GameInstance
{
    /// <summary>
    /// An empty instance of <paramref name="id"/>, filled in by <see cref="GameDatabase"/>.
    /// </summary>
    internal GameInstance(string id) => Id = id;

    /// <summary>
    /// The instance's id within its record (<see cref="FcsInstance.Id"/>).
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// The placed record; empty if a later file cleared the instance (the game keeps the entry).
    /// </summary>
    public string Target { get; internal set; } = "";

    /// <summary>
    /// True when a later file cleared the instance (<see cref="Target"/> is empty).
    /// </summary>
    public bool IsCleared => Target.Length == 0;

    /// <summary>
    /// Where the target is placed, as the last file that set the instance gave it.
    /// </summary>
    public Vector3 Position { get; internal set; }

    /// <summary>
    /// The placement's rotation, as the last file that set the instance gave it.
    /// </summary>
    public Quaternion Rotation { get; internal set; } = Quaternion.Identity;

    /// <summary>
    /// String ids of state records, appended by every file that sets the instance; cleared with it.
    /// </summary>
    public List<string> States { get; } = [];
}
