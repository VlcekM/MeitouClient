using System.Globalization;
using Meitou.Content;
using Meitou.Steam;

namespace Meitou.Launcher;

/// <summary>
/// Removes mods from disk for the Mods page (docs/launcher.md "Removing mods"): a workshop mod is unsubscribed through Steam
/// (<see cref="WorkshopSubscribeProcess"/>), which then deletes its folder, and a local mod's folder is deleted. Dropping the mods from the load
/// order is the page's.
/// </summary>
static class ModRemoval
{
    /// <summary>
    /// Whether <paramref name="mod"/> can be removed: a workshop item only where Steam can be asked (<paramref name="library"/>, from
    /// <see cref="Meitou.Steam.SteamLibrary.Locate"/>), since Steam downloads again an item whose folder alone is deleted; a local mod only from
    /// the install's <c>mods</c> folder.
    /// </summary>
    public static bool CanRemove(ModInfo mod, GameInstall install, string? library) => mod.Source == ModSource.Workshop
        ? library is not null && CoveredMods.WorkshopId(mod) is not null
        : IsInModsFolder(mod, install);

    /// <summary>
    /// Removes <paramref name="mods"/>, which <see cref="CanRemove"/> allowed: unsubscribes the workshop ones, then deletes the local ones' folders.
    /// Answers the mods removed and, one line each, why the others were not.
    /// </summary>
    public static async Task<ModRemovalResult> RemoveAsync(IReadOnlyList<ModInfo> mods, string? library)
    {
        var workshop = mods
            .Where(m => m.Source == ModSource.Workshop)
            .ToList();
        var local = mods
            .Where(m => m.Source != ModSource.Workshop)
            .ToList();
        List<string> problems = [];

        var unsubscribed = await Unsubscribe(workshop, library, problems);
        var deleted = await Task.Run(() => DeleteFolders(local, problems));

        return new([.. unsubscribed, .. deleted], problems);
    }

    /// <summary>
    /// Forgets the items of <paramref name="unsubscribed"/> (<see cref="LauncherConfig.WorkshopUnsubscribed"/>) whose folders Steam has deleted,
    /// so one subscribed to again shows; true when any was forgotten. Without a workshop folder nothing is.
    /// </summary>
    public static bool ForgetDeleted(List<ulong> unsubscribed, GameInstall install)
    {
        if (install.WorkshopDirectory is not { } workshop) return false;

        return unsubscribed.RemoveAll(id => !Directory.Exists(Path.Combine(workshop, id.ToString(CultureInfo.InvariantCulture)))) > 0;
    }

    /// <summary>
    /// Whether the mod's folder sits right in the install's <c>mods</c> folder.
    /// </summary>
    static bool IsInModsFolder(ModInfo mod, GameInstall install)
    {
        string? parent = Path.GetDirectoryName(Path.GetFullPath(mod.Folder));
        return parent is not null && Path.GetFullPath(install.ModsDirectory) == parent;
    }

    /// <summary>
    /// Has Steam unsubscribe the account from the workshop <paramref name="mods"/>: answers those it did, and adds a line to
    /// <paramref name="problems"/> for each it did not. Nothing without a library, which <see cref="CanRemove"/> rules out.
    /// </summary>
    static async Task<List<ModInfo>> Unsubscribe(List<ModInfo> mods, string? library, List<string> problems)
    {
        List<(ModInfo Mod, ulong Id)> items = [];
        foreach (var mod in mods)
            if (CoveredMods.WorkshopId(mod) is { } id) items.Add((mod, id));
        if (items.Count == 0 || library is null) return [];

        var result = await WorkshopSubscribeProcess.UnsubscribeAsync(library, [.. items.Select(entry => entry.Id)]);
        List<ModInfo> unsubscribed = [];
        foreach (var (mod, id) in items)
        {
            var item = result.Items.FirstOrDefault(i => i.Id == id);
            if (result.Problem is null && item is { Problem: null }) unsubscribed.Add(mod);
            else problems.Add(mod.Name + ": " + LauncherText.Translate(result.Problem ?? item?.Problem ?? "Steam gave no answer."));
        }

        return unsubscribed;
    }

    /// <summary>
    /// Deletes the folders of the local <paramref name="mods"/>: answers those deleted, and adds a line to <paramref name="problems"/> for each
    /// that could not be.
    /// </summary>
    static List<ModInfo> DeleteFolders(List<ModInfo> mods, List<string> problems)
    {
        List<ModInfo> deleted = [];
        foreach (var mod in mods)
        {
            try
            {
                Directory.Delete(mod.Folder, recursive: true);
                deleted.Add(mod);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problems.Add(mod.Name + ": " + e.Message);
            }
        }

        return deleted;
    }
}

/// <summary>
/// What <see cref="ModRemoval.RemoveAsync"/> did: the mods <paramref name="Removed"/>, and one line per mod that was not with the reason, in
/// <paramref name="Problems"/>.
/// </summary>
sealed record ModRemovalResult(IReadOnlyList<ModInfo> Removed, IReadOnlyList<string> Problems);
