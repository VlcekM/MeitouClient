using System.Text;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The strings one writer has written so far, for <see cref="WireWriter.WriteInterned"/>: the first time a string is written it enters the table,
/// after that it is a back-reference. A table belongs to one packet (or one chunk): <see cref="Clear"/> it where the reader clears its own.
/// </summary>
internal sealed class WireStringTable
{
    /// <summary>
    /// The most strings a table keeps (both ends stop adding at it, so their tables stay the same).
    /// </summary>
    public const int MaxEntries = 1 << 16;

    /// <summary>
    /// The fewest UTF-8 bytes a string needs to enter the table: a back-reference is at least a byte, a shorter string is not worth one.
    /// </summary>
    public const int MinBytes = 2;

    /// <summary>
    /// The index of each string in the table.
    /// </summary>
    readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);

    /// <summary>
    /// The index of <paramref name="value"/> when it is in the table.
    /// </summary>
    public bool TryGet(string value, out int index) => _index.TryGetValue(value, out index);

    /// <summary>
    /// Puts <paramref name="value"/> in the table (the next index) unless it is full.
    /// </summary>
    public void Add(string value)
    {
        if (_index.Count < MaxEntries) _index.Add(value, _index.Count);
    }

    /// <summary>
    /// Empties the table.
    /// </summary>
    public void Clear() => _index.Clear();
}

/// <summary>
/// The strings of one reader across packets: a string read twice is one object, so a snapshot's record ids and mesh names cost an allocation once,
/// not on every packet. Bounded; not thread-safe, so one pool for each reader.
/// </summary>
public sealed class WireStringPool
{
    /// <summary>
    /// The most strings the pool keeps (a full pool hands out new strings).
    /// </summary>
    public const int MaxEntries = 1 << 16;

    /// <summary>
    /// The most UTF-8 bytes of a string it keeps.
    /// </summary>
    public const int MaxBytes = 256;

    /// <summary>
    /// The pooled strings.
    /// </summary>
    readonly HashSet<string> _strings = new(StringComparer.Ordinal);

    /// <summary>
    /// A lookup of the pooled strings by their characters.
    /// </summary>
    readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    /// <summary>
    /// A pool with nothing in it.
    /// </summary>
    public WireStringPool() => _lookup = _strings.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>
    /// The string <paramref name="utf8"/> is, the pooled one when it has been seen.
    /// </summary>
    public string Get(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxBytes) return Encoding.UTF8.GetString(utf8);

        Span<char> chars = stackalloc char[MaxBytes];
        int length = Encoding.UTF8.GetChars(utf8, chars);
        var text = chars[..length];
        if (_lookup.TryGetValue(text, out var pooled)) return pooled;

        var made = new string(text);
        if (_strings.Count < MaxEntries) _strings.Add(made);

        return made;
    }
}
