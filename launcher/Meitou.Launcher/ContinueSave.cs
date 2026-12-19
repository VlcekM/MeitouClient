using Avalonia.Controls;
using Avalonia.Interactivity;
using Meitou.Content;
using Meitou.Data.Parity;

namespace Meitou.Launcher;

/// <summary>
/// The Continue part of the Play button (docs/launcher.md "Continue"): starts the game in the newest save with its recorded mods.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// Options that pick the game's start themselves; the game refuses --load beside the others.
    /// </summary>
    static readonly string[] StartOptions = ["--load", "--continue", "--new-game", "--no-population", "--duel", "--sandbox", "--battle",
            "--terrain-sandbox", "--connect", "+connect", "+connect_lobby", "--server"];

    /// <summary>
    /// Continue: starts the game in the newest save (<see cref="StartGame"/>).
    /// </summary>
    async void Continue_Click(object? sender, RoutedEventArgs e) => await StartGame(continueSave: true);

    /// <summary>
    /// Shows Continue with the newest save's name while there is a save (rescanned when the window is activated).
    /// </summary>
    async Task RefreshContinueAsync()
    {
        var slot = _install is { } gameInstall ? await Task.Run(() => NewestSave(gameInstall)) : null;
        ContinueButton.IsVisible = slot is not null;

        // Its fixed least width (the footer not moving between Play texts) would crowd the footer beside Continue.
        PlayButton.MinWidth = slot is null ? 312 : 0;
        if (_download is null) ShowPlayText();
        if (slot is null) return;

        ContinueSaveText.Text = slot.Name;
        ToolTip.SetTip(ContinueButton, slot.Name + Environment.NewLine + slot.ModifiedUtc.ToLocalTime().ToString("g"));
    }

    /// <summary>
    /// The newest save of the install's save folders, null when there is none or they cannot be read.
    /// </summary>
    static SaveModSlot? NewestSave(GameInstall gameInstall)
    {
        try
        {
            return SaveModList.Scan(SaveModList.Roots(gameInstall)).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The newest save and its load order, or null with the reason in the status.
    /// </summary>
    async Task<(SaveModSlot Slot, string[] Names)?> ContinueTarget(GameInstall gameInstall)
    {
        if (!ModsReady()) return null;
        if (SplitArguments(_config.LaunchArguments).FirstOrDefault(StartOptions.Contains) is { } option)
        {
            Status(Tr("Launch arguments have {1}, which picks the start itself: remove it to continue a save.", option));
            return null;
        }

        try
        {
            var slot = await Task.Run(() => NewestSave(gameInstall));
            if (slot is null)
            {
                Status(Tr("No save to continue."));
                return null;
            }

            var saved = await Task.Run(() => SaveModList.Read(slot.Folder));
            if (saved is null)
            {
                Status(Tr("The save '{1}' has no mod list.", slot.Name));
                return null;
            }

            var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in _mods) installed.TryAdd(mod.Name, mod.Name);

            var missing = saved.Where(name => !installed.ContainsKey(name)).ToList();
            if (missing.Count > 0)
            {
                Status(slot.Name + NotOnDisk(missing));
                return null;
            }

            var exact = _mods.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);

            return (slot, saved.Select(name => exact.Contains(name) ? name : installed[name]).ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status(Tr("Could not read the last save: {1}", ex.Message));
            return null;
        }
    }

    /// <summary>
    /// A remote server or imported save must not silently enable a disabled executable mod.
    /// </summary>
    async Task<bool> ConfirmCodeMods(string[] names, bool continueSave)
    {
        if (!ModsReady()) return false;

        var code = _mods.Where(m => !m.Enabled && m.Mod.HasCode && names.Contains(m.Name, StringComparer.OrdinalIgnoreCase))
            .Select(m => m.Name)
            .ToArray();
        if (code.Length == 0) return true;

        return await AskAsync(Tr("Code mod: runs C# code of its own"), string.Join(Environment.NewLine, code),
            continueSave ? Tr("Continue") : Tr("Join"), Tr("Cancel"));
    }

    /// <summary>
    /// Keep a launch-specific order separate from the player's list. The game recognises the multiplayer path when switching back.
    /// </summary>
    bool TryWriteLaunchMods(string[]? names, bool continueSave, out string? path)
    {
        path = null;
        if (names is null) return true;

        try
        {
            if (!continueSave) ModSession.RememberPlayerList(null);

            path = continueSave ? Path.Combine(LauncherConfig.DataDirectory, "continue-mods.cfg") : ModSession.ModsCfgPath;
            ModList.WriteModsCfg(path, names);

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status(Tr("Could not save the mod list: {1}", ex.Message));
            return false;
        }
    }
}
