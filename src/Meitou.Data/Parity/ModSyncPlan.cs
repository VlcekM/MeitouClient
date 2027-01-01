namespace Meitou.Data.Parity;

/// <summary>
/// One missing mod. An id of zero means only the server offers it.
/// </summary>
/// <param name="WorkshopId">The Workshop item id, or zero.</param>
/// <param name="Name">The mod's name, to check its files against the server's after the download.</param>
/// <param name="IsCode">Whether it is a code mod: it runs C# code on the client's machine, so the player is told.</param>
public readonly record struct ModSyncDownload(ulong WorkshopId, string Name, bool IsCode);

/// <summary>
/// What can be resolved from the Workshop or explicitly offered data packages. A plan never holds a URL or a path from the server.
/// </summary>
/// <param name="Downloads">The Workshop items missing or out of date, once each, in the server's order.</param>
/// <param name="Unobtainable">The mods the server has that the client cannot fetch (no Workshop item, a core file, a copy of its own): the player must install them.</param>
/// <param name="ChangesLoadOrder">Whether joining needs another load order (a mod to add, drop or move): the session's <c>mods.cfg</c> and a restart.</param>
/// <param name="CanJoinByPlan">Whether doing the plan can make the manifests equal: nothing is unobtainable, no setting or game version differs, and code-mod data edits are not the only difference.</param>
public sealed record ModSyncPlan(
    IReadOnlyList<ModSyncDownload> Downloads, IReadOnlyList<string> Unobtainable, bool ChangesLoadOrder, bool CanJoinByPlan)
{
    /// <summary>
    /// The plan for <paramref name="differences"/> when none of the missing mods is on the client's disk.
    /// </summary>
    public static ModSyncPlan For(IReadOnlyList<ModParityDifference> differences) => For(differences, _ => false);

    /// <summary>
    /// The plan for <paramref name="differences"/>; <paramref name="installedAsServer"/> tells whether a missing mod is on the client's disk, not
    /// enabled, with the server's very files (<see cref="ModSyncVerifier.InstalledAsServer"/>): enabling it needs no download.
    /// </summary>
    public static ModSyncPlan For(IReadOnlyList<ModParityDifference> differences, Func<string, bool> installedAsServer) =>
        Build(differences, installedAsServer, _ => false, checkChanged: false);

    /// <summary>
    /// Includes a server-only source for eligible data mods. A cached exact match satisfies even a changed mod.
    /// </summary>
    public static ModSyncPlan For(IReadOnlyList<ModParityDifference> differences, Func<string, bool> installedAsServer, Func<string, bool> offered) =>
        Build(differences, installedAsServer, offered, checkChanged: true);

    /// <summary>
    /// The original installed-only callback applies to missing entries. A cache can also supply another version of an active mod.
    /// </summary>
    static ModSyncPlan Build(IReadOnlyList<ModParityDifference> differences, Func<string, bool> installedAsServer, Func<string, bool> offered,
        bool checkChanged)
    {
        var downloads = new List<ModSyncDownload>();
        var unobtainable = new List<string>();
        foreach (var difference in differences.Where(d => d.Kind is ModDifferenceKind.Missing or ModDifferenceKind.Changed))
        {
            if ((checkChanged || difference.Kind == ModDifferenceKind.Missing) && installedAsServer(difference.Subject)) continue;

            if (difference.IsCore || difference.WorkshopId == 0 && !offered(difference.Subject)) unobtainable.Add(difference.Subject);
            else if (checkChanged || downloads.All(d => d.WorkshopId != difference.WorkshopId)) downloads.Add(Download(difference));
        }

        bool loadOrder = differences.Any(d => d.Kind is ModDifferenceKind.Missing or ModDifferenceKind.Extra or ModDifferenceKind.Order);
        bool codeEditsOnly = differences.Any(d => d.Kind == ModDifferenceKind.CodeEdits) && downloads.Count == 0 && !loadOrder;
        bool fixedByMods = !codeEditsOnly && differences.All(d => d.Kind is not (ModDifferenceKind.Engine or ModDifferenceKind.Config));
        return new(downloads, unobtainable, loadOrder, unobtainable.Count == 0 && fixedByMods);
    }

    /// <summary>
    /// The download of the Workshop item that <paramref name="difference"/>'s mod is.
    /// </summary>
    static ModSyncDownload Download(ModParityDifference difference) => new(difference.WorkshopId, difference.Subject, difference.IsCode);

    /// <summary>
    /// Whether any download is a code mod.
    /// </summary>
    public bool HasCode => Downloads.Any(d => d.IsCode);
}
