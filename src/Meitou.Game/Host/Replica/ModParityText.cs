using Meitou.Data.Parity;
using Meitou.Game.Settings;
using Meitou.Localisation;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The player's words for a <see cref="ModParityRefusal"/> (docs/replication.md "Mod parity"): the prompt's title, the list of what differs with the code
/// mods flagged, and the buttons.
/// </summary>
static class ModParityText
{
    /// <summary>
    /// The most differences listed in the prompt (the log has them all).
    /// </summary>
    const int MaxLines = 10;

    /// <summary>
    /// The prompt's title.
    /// </summary>
    public static string Title => Loc.Tr("Mods differ from the server's").ToUpperInvariant();

    /// <summary>
    /// The label of the button that fetches the missing Workshop items and joins again.
    /// </summary>
    public static string SyncButton => Loc.Tr("Sync from Steam Workshop and join").ToUpperInvariant();

    /// <summary>
    /// The label of the button that joins again with the server's mods, when none has to be fetched.
    /// </summary>
    public static string SwitchButton => Loc.Tr("Use the server's mods and join").ToUpperInvariant();

    /// <summary>
    /// The prompt's text: what differs, at most <see cref="MaxLines"/> lines, and what cannot be fetched.
    /// </summary>
    public static string Body(ModParityRefusal refusal)
    {
        var lines = new List<string>();
        var subscriptions = refusal.Server.ModFiles
            .Where(m => !ModPackage.Eligible(m) && refusal.Plan.Downloads.Any(d => d.Name == m.Name))
            .Select(m => m.Name)
            .ToList();
        if (subscriptions.Count > 0)
            lines.Add(Loc.Tr("Steam will subscribe to these mods, which may run code: {1}", string.Join(", ", subscriptions)));

        var core = refusal.Differences
            .Where(d => d.IsCore)
            .Select(d => d.Subject)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (core.Count > 0)
        {
            lines.Add(Loc.Tr("Kenshi's base files differ from the server's. Verify game files in Steam or reinstall Kenshi."));
        }

        foreach (var setting in refusal.Differences.Where(d => d.Kind == ModDifferenceKind.Config))
            AddSetting(lines, setting);

        var mods = refusal.Differences
            .Where(d => !d.IsCore && d.Kind != ModDifferenceKind.Config)
            .ToList();

        if (mods.Count > 0)
        {
            lines.Add(Loc.Tr("{1} runs other mods than you. To join, these must match:", refusal.Address));
            lines.AddRange(mods.Take(MaxLines).Select(Line));

            if (mods.Count > MaxLines) lines.Add(Loc.Tr("And {1} more.", mods.Count - MaxLines));
        }

        string names = string.Join(", ", refusal.Plan.Unobtainable.Where(name => !core.Contains(name)));
        if (names.Length > 0)
        {
            lines.Add(Loc.Tr("Install these mods manually: {1}", names));
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Show the setting under its menu name. The ground repair takes effect only at startup.
    /// </summary>
    static void AddSetting(List<string> lines, ModParityDifference setting)
    {
        bool ground = setting.Subject == ModParityBuilder.FixGroundKey;
        string label = ground ? Loc.Tr(GamePages.GroundLabel) : setting.Subject;

        if (ground) lines.Add(Loc.Tr("Fixes"));

        lines.Add(Loc.Tr("{1}: the server has {2}, you have {3}", label, Value(setting.Server), Value(setting.Local)));

        if (ground) lines.Add(Loc.Tr("Needs restart"));
    }

    /// <summary>
    /// Match the translated toggle values while retaining unfamiliar settings verbatim.
    /// </summary>
    static string Value(string value) => value switch
    {
        "on" => Loc.Tr("On"),
        "off" => Loc.Tr("Off"),
        _ => value,
    };

    /// <summary>
    /// One difference as a line of the prompt; a code mod says so.
    /// </summary>
    static string Line(ModParityDifference difference)
    {
        string mod = difference.IsCode ? Loc.Tr("{1} (code mod: it runs programs on your computer)", difference.Subject) : difference.Subject;
        return difference.Kind switch
        {
            ModDifferenceKind.Engine => Loc.Tr("The server runs another version of the game ({1}, you run {2}).", difference.Server, difference.Local),
            ModDifferenceKind.CodeEdits => Loc.Tr("Code mods changed the game data differently."),
            ModDifferenceKind.Missing => Loc.Tr("Missing: {1}", mod),
            ModDifferenceKind.Extra => Loc.Tr("Not on the server: {1}", mod),
            ModDifferenceKind.Changed => Loc.Tr("Out of date: {1}", mod),
            _ => Loc.Tr("The load order is different."),
        };
    }
}
