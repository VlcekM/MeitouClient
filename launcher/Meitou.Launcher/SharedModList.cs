namespace Meitou.Launcher;

/// <summary>
/// Clipboard format for the Mods page. Only existing local mods can be enabled by importing it.
/// </summary>
internal static class SharedModList
{
    /// <summary>
    /// Identifies the format before interpreting clipboard text as a load order.
    /// </summary>
    const string Header = "Meitou mods v1";

    /// <summary>
    /// Exports a list with one switch and folder name per line.
    /// </summary>
    internal static string Format(IEnumerable<PresetMod> mods) => Header + "\n" + Lines(mods);

    /// <summary>
    /// The switches in load order, also shown in the confirmation.
    /// </summary>
    internal static string Lines(IEnumerable<PresetMod> mods) => string.Join("\n", mods.Select(m => (m.Enabled ? "+ " : "- ") + m.Name));

    /// <summary>
    /// Rejects malformed or duplicate entries as a unit so a partial import cannot disable the rest of the list.
    /// </summary>
    internal static List<PresetMod>? Parse(string? text)
    {
        if (text is null or { Length: > 1048576 }) return null;

        using var reader = new StringReader(text);
        if (reader.ReadLine() != Header) return null;

        var names = new HashSet<string>(StringComparer.Ordinal);
        var mods = new List<PresetMod>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length < 3 || line[0] is not ('+' or '-') || line[1] != ' ') return null;

            string name = line[2..];
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) || !names.Add(name)) return null;

            mods.Add(new PresetMod { Name = name, Enabled = line[0] == '+' });
        }

        return mods.Count == 0 ? null : mods;
    }
}
