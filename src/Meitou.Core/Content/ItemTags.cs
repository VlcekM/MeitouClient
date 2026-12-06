using System.Text;

namespace Meitou.Content;

/// <summary>
/// The code mods' marks on an item, as one stored string (docs/modding.md "Item use"): the shared mark every mod reads and writes as
/// <c>ModTag</c>, then each mod's own under its mod id. A shared mark holding none of the control characters 29 to 31, with no mod's own mark,
/// is stored as itself, so a mark stored before mods had their own reads, saves, hashes and stacks the same. Any mark or mod id may be stored:
/// those three characters are escaped. Items stack only when the whole string matches.
/// </summary>
public static class ItemTags
{
    /// <summary>
    /// Makes the next character a plain one (group separator).
    /// </summary>
    const char Escape = '\u001D';

    /// <summary>
    /// Starts a mod's own mark (record separator).
    /// </summary>
    const char EntryStart = '\u001E';

    /// <summary>
    /// Ends a mod's id in its mark (unit separator).
    /// </summary>
    const char IdEnd = '\u001F';

    /// <summary>
    /// The shared mark of <paramref name="tags"/> (empty: none).
    /// </summary>
    public static string Shared(string tags) => Read(tags, 0, EntryStart, out _);

    /// <summary>
    /// The mark the mod <paramref name="mod"/> put in <paramref name="tags"/> (empty: none).
    /// </summary>
    public static string Of(string tags, string mod)
    {
        foreach (var (id, value) in Entries(tags))
            if (id == mod) return value;

        return "";
    }

    /// <summary>
    /// <paramref name="tags"/> with the shared mark <paramref name="value"/> (empty or null: none), the mods' own marks kept.
    /// </summary>
    public static string WithShared(string tags, string? value)
    {
        Read(tags, 0, EntryStart, out int end);

        return Escaped(value ?? "") + tags[end..];
    }

    /// <summary>
    /// <paramref name="tags"/> with the mod <paramref name="mod"/>'s own mark <paramref name="value"/> (empty or null: none), the other marks kept
    /// and the mods' marks in mod id order (ordinal), so the same marks always make the same string.
    /// </summary>
    public static string With(string tags, string mod, string? value)
    {
        if (string.IsNullOrEmpty(mod)) throw new ArgumentException("A mod's mark needs the mod's id.", nameof(mod));

        var entries = new List<(string Id, string Value)>();
        foreach (var e in Entries(tags))
            if (e.Id != mod) entries.Add(e);
        if (!string.IsNullOrEmpty(value)) entries.Add((mod, value));

        entries.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));

        Read(tags, 0, EntryStart, out int end);
        var text = new StringBuilder(tags, 0, end, tags.Length + 16);
        foreach (var (id, mark) in entries)
            text.Append(EntryStart).Append(Escaped(id)).Append(IdEnd).Append(Escaped(mark));

        return text.ToString();
    }

    /// <summary>
    /// The mods' own marks in <paramref name="tags"/> (mod id, mark), in stored order.
    /// </summary>
    public static IEnumerable<(string Id, string Value)> Entries(string tags)
    {
        Read(tags, 0, EntryStart, out int at);
        while (at < tags.Length)
        {
            string id = Read(tags, at + 1, IdEnd, out int idEnd);
            if (idEnd >= tags.Length) yield break;

            string value = Read(tags, idEnd + 1, EntryStart, out at);
            yield return (id, value);
        }
    }

    /// <summary>
    /// The text of <paramref name="tags"/> from <paramref name="at"/> up to the first <paramref name="stop"/> that is not escaped, unescaped;
    /// <paramref name="end"/> is that stop's index, or the string's length when there is none.
    /// </summary>
    static string Read(string tags, int at, char stop, out int end)
    {
        int found = tags.AsSpan(at).IndexOfAny(Escape, stop);
        if (found < 0)
        {
            end = tags.Length;
            return at == 0 ? tags : tags[at..];
        }

        if (tags[at + found] == stop)
        {
            end = at + found;
            return tags.Substring(at, found);
        }

        return ReadEscaped(tags, at, stop, out end);
    }

    /// <summary>
    /// <see cref="Read"/> for text that holds an escape.
    /// </summary>
    static string ReadEscaped(string tags, int at, char stop, out int end)
    {
        var text = new StringBuilder();
        int i = at;
        for (; i < tags.Length && tags[i] != stop; i++)
        {
            if (tags[i] == Escape && i + 1 < tags.Length) i++;
            text.Append(tags[i]);
        }

        end = i;
        return text.ToString();
    }

    /// <summary>
    /// <paramref name="text"/> with each control character 29, 30 and 31 escaped.
    /// </summary>
    static string Escaped(string text)
    {
        if (text.AsSpan().IndexOfAny(Escape, EntryStart, IdEnd) < 0) return text;

        var escaped = new StringBuilder(text.Length + 4);
        foreach (char c in text)
        {
            if (c is Escape or EntryStart or IdEnd) escaped.Append(Escape);
            escaped.Append(c);
        }

        return escaped.ToString();
    }
}
