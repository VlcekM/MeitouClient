using System.Numerics;

namespace Meitou.Data.Fcs;

/// <summary>
/// One game-data record (an item, character, dialogue line, ...).
/// </summary>
public sealed class FcsRecord
{
    /// <summary>
    /// Name of the bool property that marks a record as deleted.
    /// </summary>
    public const string RemovedKey = "REMOVED";

    // The tables are made when first asked for: most records use few of them, and a save makes a record for every item and character state.

    /// <summary>
    /// Incremented when a record whose string id was already cached (<see cref="NumberMemoFor"/>) has its <see cref="Id"/> or <see cref="StringId"/>
    /// mutated, invalidating <see cref="Save.SaveFile"/> highest-number caches.
    /// </summary>
    static long s_idMutationVersion;

    /// <summary>
    /// Current mutation version for cached record ids (<see cref="s_idMutationVersion"/>).
    /// </summary>
    internal static long IdMutationVersion => Volatile.Read(ref s_idMutationVersion);

    /// <summary>
    /// Backing field for <see cref="Id"/>.
    /// </summary>
    int _id;

    /// <summary>
    /// Backing field for <see cref="StringId"/>.
    /// </summary>
    string _stringId = "";

    /// <summary>
    /// The table behind <see cref="Bools"/>; null until it is first asked for.
    /// </summary>
    OrderedDictionary<string, bool>? _bools;

    /// <summary>
    /// The table behind <see cref="Floats"/>; null until it is first asked for.
    /// </summary>
    OrderedDictionary<string, float>? _floats;

    /// <summary>
    /// The table behind <see cref="Ints"/>; null until it is first asked for.
    /// </summary>
    OrderedDictionary<string, int>? _ints;

    /// <summary>
    /// The table behind <see cref="Vector3S"/>; null until it is first asked for.
    /// </summary>
    OrderedDictionary<string, Vector3>? _vector3S;

    /// <summary>
    /// The table behind <see cref="Vector4S"/>; null until it is first asked for.
    /// </summary>
    OrderedDictionary<string, Vector4>? _vector4S;

    /// <summary>
    /// The table behind <see cref="Strings"/>; null until it is first asked for.
    /// </summary>
    OrderedDictionary<string, string>? _strings;

    /// <summary>
    /// The table behind <see cref="Filenames"/>; null until it is first asked for.
    /// </summary>
    OrderedDictionary<string, string>? _filenames;

    /// <summary>
    /// The table behind <see cref="References"/>; null until it is first asked for.
    /// </summary>
    OrderedDictionary<string, List<FcsReference>>? _references;

    /// <summary>
    /// The table behind <see cref="Instances"/>; null until it is first asked for.
    /// </summary>
    List<FcsInstance>? _instances;

    /// <summary>
    /// Size of the serialized record in bytes, including this field. Older editor versions wrote 0, and
    /// readers ignore it. <see cref="FcsWriter"/> writes the real size unless this is 0.
    /// </summary>
    public uint ByteSize { get; set; }

    /// <summary>
    /// Record type number; see <see cref="FcsRecordType"/>.
    /// </summary>
    public int Type { get; set; }

    /// <summary>
    /// <see cref="Type"/> as a <see cref="FcsRecordType"/> (a number outside the enum stays as it is).
    /// </summary>
    public FcsRecordType RecordType
    {
        get => (FcsRecordType)Type;
        set => Type = (int)value;
    }

    /// <summary>
    /// Numeric id; only meaningful in files older than format 7, where string ids didn't exist.
    /// </summary>
    public int Id
    {
        get => _id;
        set
        {
            if (value == _id) return;

            _id = value;
            if (Volatile.Read(ref NumberMemoFor) is not null) Interlocked.Increment(ref s_idMutationVersion);
        }
    }

    /// <summary>
    /// The record's display name; a record with <see cref="IsRenamed"/> set renames the earlier one to it.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Unique key, <c>"&lt;number&gt;-&lt;creating file&gt;"</c>, e.g. <c>1292-gamedata.base</c>.
    /// </summary>
    public string StringId
    {
        get => _stringId;
        set
        {
            if (ReferenceEquals(value, _stringId)) return;

            _stringId = value;
            if (Volatile.Read(ref NumberMemoFor) is not null) Interlocked.Increment(ref s_idMutationVersion);
        }
    }

    /// <summary>
    /// The string id <see cref="NumberMemo"/> was worked out from (compared by reference: a string never changes).
    /// </summary>
    internal string? NumberMemoFor;

    /// <summary>
    /// The number in the front of <see cref="NumberMemoFor"/> (<c>Save.SaveGame.NumberOf</c>), kept so a scan of many records parses each id once.
    /// </summary>
    internal int NumberMemo;

    /// <summary>
    /// Raw flags: <see cref="IsModified"/>, <see cref="IsRenamed"/> and <see cref="SaveCounter"/>.
    /// </summary>
    public uint Flags { get; set; }

    /// <summary>
    /// True if this record changes a record defined by an earlier file (fields not listed keep their values);
    /// false if it defines the record. (A second definition of an existing id is an error in the editor; both the
    /// editor and the game merge its fields into the existing record.)
    /// </summary>
    public bool IsModified => (Flags & 1) != 0;

    /// <summary>
    /// True if the record renames an existing record to <see cref="Name"/> (the game checks only this bit).
    /// </summary>
    public bool IsRenamed => (Flags & 2) != 0;

    /// <summary>
    /// The file's save counter when this record was last changed (bits 4 and up of <see cref="Flags"/>).
    /// </summary>
    public uint SaveCounter => Flags >> 4;

    /// <summary>
    /// True if the record deletes the record with this string id (bool property <c>REMOVED</c>).
    /// </summary>
    public bool IsRemoved => _bools is { } bools && bools.TryGetValue(RemovedKey, out var removed) && removed;

    /// <summary>
    /// Direct backing table for <see cref="Bools"/> without allocating when empty.
    /// </summary>
    internal OrderedDictionary<string, bool>? BoolsOrNull => _bools;

    /// <summary>
    /// Direct backing table for <see cref="Floats"/> without allocating when empty.
    /// </summary>
    internal OrderedDictionary<string, float>? FloatsOrNull => _floats;

    /// <summary>
    /// Direct backing table for <see cref="Ints"/> without allocating when empty.
    /// </summary>
    internal OrderedDictionary<string, int>? IntsOrNull => _ints;

    /// <summary>
    /// Direct backing table for <see cref="Vector3S"/> without allocating when empty.
    /// </summary>
    internal OrderedDictionary<string, Vector3>? Vector3SOrNull => _vector3S;

    /// <summary>
    /// Direct backing table for <see cref="Vector4S"/> without allocating when empty.
    /// </summary>
    internal OrderedDictionary<string, Vector4>? Vector4SOrNull => _vector4S;

    /// <summary>
    /// Direct backing table for <see cref="Strings"/> without allocating when empty.
    /// </summary>
    internal OrderedDictionary<string, string>? StringsOrNull => _strings;

    /// <summary>
    /// Direct backing table for <see cref="Filenames"/> without allocating when empty.
    /// </summary>
    internal OrderedDictionary<string, string>? FilenamesOrNull => _filenames;

    /// <summary>
    /// Direct backing table for <see cref="References"/> without allocating when empty.
    /// </summary>
    internal OrderedDictionary<string, List<FcsReference>>? ReferencesOrNull => _references;

    /// <summary>
    /// Direct backing list for <see cref="Instances"/> without allocating when empty.
    /// </summary>
    internal List<FcsInstance>? InstancesOrNull => _instances;

    /// <summary>
    /// Bool fields by key, in file order (stored as a byte, 0 or 1).
    /// </summary>
    public OrderedDictionary<string, bool> Bools => _bools ?? Make(ref _bools);

    /// <summary>
    /// Float fields by key, in file order.
    /// </summary>
    public OrderedDictionary<string, float> Floats => _floats ?? Make(ref _floats);

    /// <summary>
    /// Int fields by key, in file order.
    /// </summary>
    public OrderedDictionary<string, int> Ints => _ints ?? Make(ref _ints);

    /// <summary>
    /// Vector fields (three floats) by key, in file order.
    /// </summary>
    public OrderedDictionary<string, Vector3> Vector3S => _vector3S ?? Make(ref _vector3S);

    /// <summary>
    /// Quaternion-valued fields, stored x, y, z, w.
    /// </summary>
    public OrderedDictionary<string, Vector4> Vector4S => _vector4S ?? Make(ref _vector4S);

    /// <summary>
    /// String fields by key, in file order.
    /// </summary>
    public OrderedDictionary<string, string> Strings => _strings ?? Make(ref _strings);

    /// <summary>
    /// Filename fields (paths to meshes, textures, ...) by key, in file order; stored as strings.
    /// </summary>
    public OrderedDictionary<string, string> Filenames => _filenames ?? Make(ref _filenames);

    /// <summary>
    /// Links to other records, grouped by category (e.g. <c>conditions</c>).
    /// </summary>
    public OrderedDictionary<string, List<FcsReference>> References => _references ?? Make(ref _references);

    /// <summary>
    /// Makes room for that many keys of each kind up front, so a record about to be filled (a save's) does not grow its tables one resize after
    /// another. The order of the keys is untouched.
    /// </summary>
    public void Reserve(int ints = 0, int floats = 0, int bools = 0, int strings = 0)
    {
        if (ints > 0) Ints.EnsureCapacity(ints);
        if (floats > 0) Floats.EnsureCapacity(floats);
        if (bools > 0) Bools.EnsureCapacity(bools);
        if (strings > 0) Strings.EnsureCapacity(strings);
    }

    /// <summary>
    /// Other records placed inside this one (building interiors, towns, ...).
    /// </summary>
    public List<FcsInstance> Instances => _instances ?? Make(ref _instances);

    /// <summary>
    /// Deep-copies this record in memory, sharing immutable strings and allocating only the tables that hold entries.
    /// </summary>
    internal FcsRecord Clone()
    {
        var copy = new FcsRecord
        {
            ByteSize = ByteSize,
            Type = Type,
            Id = Id,
            Name = Name,
            StringId = StringId,
            NumberMemoFor = NumberMemoFor,
            NumberMemo = NumberMemo,
            Flags = Flags,
        };
        if (_bools is { Count: > 0 } bools) copy._bools = CloneMap(bools);
        if (_floats is { Count: > 0 } floats) copy._floats = CloneMap(floats);
        if (_ints is { Count: > 0 } ints) copy._ints = CloneMap(ints);
        if (_vector3S is { Count: > 0 } v3s) copy._vector3S = CloneMap(v3s);
        if (_vector4S is { Count: > 0 } v4s) copy._vector4S = CloneMap(v4s);
        if (_strings is { Count: > 0 } strings) copy._strings = CloneMap(strings);
        if (_filenames is { Count: > 0 } filenames) copy._filenames = CloneMap(filenames);
        if (_references is { Count: > 0 } references)
        {
            var refs = new OrderedDictionary<string, List<FcsReference>>(references.Count);
            foreach (var (category, list) in references)
            {
                var cloned = new List<FcsReference>(list.Count);
                cloned.AddRange(list);
                refs.Add(category, cloned);
            }

            copy._references = refs;
        }

        if (_instances is { Count: > 0 } instances)
        {
            var list = new List<FcsInstance>(instances.Count);
            foreach (var inst in instances)
            {
                var cloned = new FcsInstance
                {
                    Id = inst.Id,
                    Target = inst.Target,
                    Position = inst.Position,
                    Rotation = inst.Rotation,
                };
                if (inst.States.Count > 0)
                {
                    cloned.States.EnsureCapacity(inst.States.Count);
                    cloned.States.AddRange(inst.States);
                }

                list.Add(cloned);
            }

            copy._instances = list;
        }

        return copy;
    }

    /// <summary>
    /// Copies <paramref name="source"/> into a new dictionary sized to its exact count, preserving key order.
    /// </summary>
    static OrderedDictionary<string, T> CloneMap<T>(OrderedDictionary<string, T> source)
    {
        var copy = new OrderedDictionary<string, T>(source.Count);
        foreach (var (key, value) in source) copy.Add(key, value);
        return copy;
    }

    /// <summary>
    /// Makes the table <paramref name="table"/> holds when it is still null (one thread's table wins when several ask at once) and returns it.
    /// </summary>
    static T Make<T>(ref T? table) where T : class, new()
    {
        Interlocked.CompareExchange(ref table, new T(), null);
        return table!;
    }

    public override string ToString() => $"{StringId} {Name} ({RecordType})";
}

/// <summary>
/// A link to another record, with three values whose meaning depends on the category.
/// </summary>
public readonly record struct FcsReference(string TargetStringId, int Value0, int Value1, int Value2)
{
    /// <summary>
    /// Values written for a reference a mod removes.
    /// </summary>
    public const int RemovedValue = int.MaxValue;

    /// <summary>
    /// True if this entry removes the reference from the record it modifies (the game requires all three values).
    /// </summary>
    public bool IsRemoved => Value0 == RemovedValue && Value1 == RemovedValue && Value2 == RemovedValue;

    /// <summary>
    /// A reference entry that removes the link to <paramref name="targetStringId"/> (all three values <see cref="RemovedValue"/>).
    /// </summary>
    public static FcsReference Removed(string targetStringId) => new(targetStringId, RemovedValue, RemovedValue, RemovedValue);
}

/// <summary>
/// A placement of a record at a position.
/// </summary>
public sealed class FcsInstance
{
    /// <summary>
    /// The instance's id within the record (a list entry id such as <c>"1"</c>); a later file's instance of the same id merges over
    /// it (<see cref="GameDatabase"/>).
    /// </summary>
    public string Id { get; set; } = "";

    /// <summary>
    /// StringId of the placed record. Empty means a mod removes this instance.
    /// </summary>
    public string Target { get; set; } = "";

    /// <summary>
    /// True when the instance removes the one of its id (an empty <see cref="Target"/>).
    /// </summary>
    public bool IsRemoved => Target.Length == 0;

    /// <summary>
    /// Where the target record is placed (three floats).
    /// </summary>
    public Vector3 Position { get; set; }

    /// <summary>
    /// Rotation. Stored in the file as w, x, y, z.
    /// </summary>
    public Quaternion Rotation { get; set; } = Quaternion.Identity;

    /// <summary>
    /// String ids of state records (list <c>states</c> in the editor).
    /// </summary>
    public List<string> States { get; } = [];
}