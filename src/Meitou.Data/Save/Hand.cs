using Meitou.Data.Fcs;

namespace Meitou.Data.Save;

/// <summary>
/// An object handle of the save (docs/formats/save.md "Object handles and slot lists"): the class of the object, the container it lives in with the
/// container's serial, its slot in that container and its own random serial. Stored as five ints under one key prefix (<c>handleTYPE</c>,
/// <c>handleC</c>, <c>handleCS</c>, <c>handleI</c>, <c>handleS</c>). Type 11 is the null handle; the other parts of a null handle are stale values
/// nobody reads, so <see cref="IsNull"/> tests the type only.
/// </summary>
public readonly record struct Hand(int Type, int C, int Cs, int I, int S)
{
    /// <summary>
    /// The <c>TYPE</c> of the null handle (<see cref="FcsRecordType.NullItem"/>).
    /// </summary>
    public const int NullType = 11;

    /// <summary>
    /// The null handle (<see cref="NullType"/>, every other part 0).
    /// </summary>
    public static readonly Hand Null = new(NullType, 0, 0, 0, 0);

    /// <summary>
    /// The canonical town outside every town radius: type 13, container 511, fixed serial, slot and slot serial 0 (<b>Verified</b>, GOG
    /// <c>0x140934720</c>, <c>TownNull</c> constructor). This live handle is distinct from an unresolved <see cref="Null"/> handle.
    /// </summary>
    public static readonly Hand NoTown = new((int)FcsRecordType.Town, 511, -1064864767, 0, 0);

    /// <summary>
    /// The five key names of a handle's prefix (<c>handleTYPE</c> ...), by prefix: a capture writes a handle's keys millions of times and the same few
    /// prefixes each time, so the names are made once.
    /// </summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PartKeys> PartKeysByPrefix = new(StringComparer.Ordinal);

    /// <summary>
    /// The most prefixes <see cref="PartKeysByPrefix"/> remembers; a prefix made from data (not a literal) beyond it is built each time.
    /// </summary>
    const int RememberedPrefixes = 512;

    /// <summary>
    /// The key names of one prefix: the five parts in the order the game writes them.
    /// </summary>
    sealed record PartKeys(string Type, string C, string Cs, string I, string S);

    /// <summary>
    /// The key names of <paramref name="prefix"/>.
    /// </summary>
    static PartKeys KeysOf(string prefix)
    {
        if (PartKeysByPrefix.TryGetValue(prefix, out var keys)) return keys;

        keys = new PartKeys(prefix + "TYPE", prefix + "C", prefix + "CS", prefix + "I", prefix + "S");
        if (PartKeysByPrefix.Count < RememberedPrefixes) PartKeysByPrefix[prefix] = keys;

        return keys;
    }

    /// <summary>
    /// Whether this is the null handle (see <see cref="NullType"/>).
    /// </summary>
    public bool IsNull => Type == NullType;

    /// <summary>
    /// The class of the object when the type is a known <see cref="FcsRecordType"/>.
    /// </summary>
    public FcsRecordType RecordType => (FcsRecordType)Type;

    /// <summary>
    /// Reads the handle stored under <paramref name="prefix"/>. A record without <c>&lt;prefix&gt;I</c> holds none, which reads as <see cref="Null"/>
    /// (the game's reader does the same); a missing other part reads as 0.
    /// </summary>
    public static Hand Read(FcsRecord record, string prefix)
    {
        var keys = KeysOf(prefix);
        if (!record.Ints.TryGetValue(keys.I, out int i)) return Null;

        return new Hand(Get(record, keys.Type), Get(record, keys.C), Get(record, keys.Cs), i, Get(record, keys.S));
    }

    /// <summary>
    /// The slot (<c>I</c>) of the handle under <paramref name="prefix"/>: what <see cref="Read"/> gives, without reading the other four parts.
    /// </summary>
    public static int SlotOf(FcsRecord record, string prefix) => record.Ints.GetValueOrDefault(KeysOf(prefix).I);

    /// <summary>
    /// True when the record has all five parts under the prefix.
    /// </summary>
    public static bool IsComplete(FcsRecord record, string prefix)
    {
        var (type, c, cs, i, s) = KeysOf(prefix);
        var ints = record.Ints;
        return ints.ContainsKey(type) && ints.ContainsKey(c) && ints.ContainsKey(cs) && ints.ContainsKey(i) && ints.ContainsKey(s);
    }

    /// <summary>
    /// Writes the five parts under <paramref name="prefix"/> in the order the game does (TYPE, C, CS, I, S).
    /// </summary>
    public void Write(FcsRecord record, string prefix)
    {
        var keys = KeysOf(prefix);
        record.Ints[keys.Type] = Type;
        record.Ints[keys.C] = C;
        record.Ints[keys.Cs] = Cs;
        record.Ints[keys.I] = I;
        record.Ints[keys.S] = S;
    }

    /// <summary>
    /// The prefixes of the handles in a record: every int key ending in <c>TYPE</c> whose prefix also has an <c>I</c>.
    /// </summary>
    public static IEnumerable<string> Prefixes(FcsRecord record)
    {
        foreach (var key in record.Ints.Keys)
            if (key.EndsWith("TYPE", StringComparison.Ordinal) && record.Ints.ContainsKey(key[..^4] + "I"))
                yield return key[..^4];
    }

    /// <summary>
    /// The int under <paramref name="key"/>, 0 when missing.
    /// </summary>
    static int Get(FcsRecord record, string key) => record.Ints.GetValueOrDefault(key);

    public override string ToString() => IsNull ? "null" : $"{RecordType}[C{C}/{Cs} I{I} S{S}]";
}
