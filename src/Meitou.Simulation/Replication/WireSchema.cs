using System.Security.Cryptography;
using System.Text;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The layout of codecs as text and as a hash: what two machines compare to know they write the same bytes.
/// </summary>
public static class WireSchema
{
    /// <summary>
    /// The layouts of <paramref name="roots"/> and every named codec they are made of (records, hand-written and polymorphic ones), one line each,
    /// sorted by type name.
    /// </summary>
    public static IReadOnlyList<string> Describe(IEnumerable<WireCodec> roots)
    {
        var seen = new HashSet<WireCodec>();
        var lines = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in roots) Collect(root, seen, lines);

        return [.. lines.Select(l => l.Key + " = " + l.Value)];
    }

    /// <summary>
    /// A hash of <see cref="Describe"/> of <paramref name="roots"/> and of the command <paramref name="entries"/> (key and type).
    /// </summary>
    public static string HashOf(IEnumerable<WireCodec> roots, IEnumerable<CommandEntry> entries)
    {
        var text = string.Join('\n', Describe(roots).Concat(entries.OrderBy(e => e.Key).Select(e => e.Key + ":" + e.Type.FullName)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    /// <summary>
    /// Adds <paramref name="codec"/> (when it is named) and what it is made of to <paramref name="lines"/>.
    /// </summary>
    static void Collect(WireCodec codec, HashSet<WireCodec> seen, SortedDictionary<string, string> lines)
    {
        if (!seen.Add(codec)) return;
        if (codec.IsNamed) lines[codec.Type.FullName ?? codec.Type.Name] = codec.Description;

        foreach (var part in codec.Parts) Collect(part, seen, lines);
    }
}
