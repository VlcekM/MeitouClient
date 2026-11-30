using Meitou.Content;
using Meitou.Localisation;

namespace Meitou.Launcher;

/// <summary>
/// An RE_Kenshi mod and its endorsed port run together, both enabled (docs/launcher.md "Mods"): the warning for a row whose partner in the list
/// is not.
/// </summary>
static class PortPairs
{
    /// <summary>
    /// The warning for <paramref name="row"/> in <paramref name="rows"/>: an enabled original whose listed ports are all disabled, or an enabled
    /// port whose listed originals are all disabled; null when it is disabled itself, has no partner listed, or one is enabled.
    /// </summary>
    public static string? Warning(ModRow row, IReadOnlyList<ModRow> rows)
    {
        if (!row.Enabled) return null;

        return OriginalWarning(row, rows) ?? PortWarning(row, rows);
    }

    /// <summary>
    /// The warning for an original mod whose ports in the list are all disabled; null otherwise.
    /// </summary>
    static string? OriginalWarning(ModRow original, IReadOnlyList<ModRow> rows)
    {
        var ports = CoveredMods.PortsOf(original.Mod).ToList();
        var listed = rows
            .Where(r => ports.Any(p => CoveredMods.IsPort(p, r.Mod)))
            .ToList();
        if (listed.Count == 0 || listed.Any(r => r.Enabled)) return null;

        return Loc.Format(LauncherText.Translate("Its Meitou port {1} is disabled: enable both"), listed[0].Name);
    }

    /// <summary>
    /// The warning for a port whose originals in the list are all disabled; null otherwise.
    /// </summary>
    static string? PortWarning(ModRow port, IReadOnlyList<ModRow> rows)
    {
        var listed = rows
            .Where(r => r != port && CoveredMods.PortsOf(r.Mod).Any(p => CoveredMods.IsPort(p, port.Mod)))
            .ToList();
        if (listed.Count == 0 || listed.Any(r => r.Enabled)) return null;

        return Loc.Format(LauncherText.Translate("Meitou port of {1}, which is disabled: enable both"), listed[0].Name);
    }
}
