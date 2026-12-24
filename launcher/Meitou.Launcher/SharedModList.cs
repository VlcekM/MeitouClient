using System.Text;

namespace Meitou.Launcher;

/// <summary>
/// Clipboard formats for the Mods page: shareable <c>Meitou mods v1</c> (for Paste import) and readable enabled-mod lists for bug reports and
/// feedback. Only existing local mods can be enabled by importing.
/// </summary>
internal static class SharedModList
{
    /// <summary>
    /// Identifies the importable format before interpreting clipboard text as a load order.
    /// </summary>
    const string Header = "Meitou mods v1";

    /// <summary>
    /// Exports a full list with one switch and folder name per line (importable via Paste).
    /// </summary>
    internal static string Format(IEnumerable<PresetMod> mods) => Header + "\n" + Lines(mods);

    /// <summary>
    /// Exports a clean, numbered list of enabled mods in load order for bug reports and feedback, optionally headed by a preset name.
    /// </summary>
    internal static string FormatEnabledForFeedback(IEnumerable<PresetMod> mods, string? presetName = null)
    {
        var enabled = mods.Where(m => m.Enabled).Select(m => m.Name).ToList();
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(presetName)) sb.Append("# ").Append(presetName).Append(" (").Append(enabled.Count).Append(")\n");
        for (int i = 0; i < enabled.Count; i++) sb.Append(i + 1).Append(". ").Append(enabled[i]).Append('\n');

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// The switches in load order, also shown in the import confirmation.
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
