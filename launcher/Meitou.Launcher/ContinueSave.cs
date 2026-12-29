using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Threading;
using Meitou.Join;
using Meitou.Online;
using Avalonia.Interactivity;
using Meitou.Content;
using Meitou.Data.Parity;

namespace Meitou.Launcher;

/// <summary>
/// The Continue part of the Play button (docs/launcher.md "Continue"): resumes the latest save or server.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// Options that pick the game's start themselves; the game refuses --load beside the others.
    /// </summary>
    static readonly string[] StartOptions = ["--load", "--continue", "--new-game", "--no-population", "--duel", "--sandbox", "--battle",
            "--terrain-sandbox", "--connect", "+connect", "+connect_lobby", "--server"];

    /// <summary>
    /// The last direct server when its join is newer than the latest local save.
    /// </summary>
    JoinTarget? _continueServer;

    /// <summary>
    /// Ignore stale scans after a change of install, window activation or game exit.
    /// </summary>
    int _continueRevision;

    /// <summary>
    /// Keep the count fresh and detect a server returning while the launcher is open.
    /// </summary>
    readonly DispatcherTimer _serverRefresh = new() { Interval = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// Check availability again before starting a multiplayer session.
    /// </summary>
    async void Continue_Click(object? sender, RoutedEventArgs e)
    {
        if (_continueServer is not { } target)
        {
            await StartGame(continueSave: true);
            return;
        }

        ContinueButton.IsEnabled = false;
        try
        {
            var server = await RefreshServerAsync(target);
            if (_continueServer != target) return;
            if (server is null)
            {
                Status(target.HostAndPort + " - " + Tr("Unavailable"));
                return;
            }

            var names = await new ServerMods(server).ReadAsync();
            if (_continueServer == target) await StartGame(false, target, names);
        }
        finally
        {
            ContinueButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// Compare the shared join history with the newest save, including installs with no local saves.
    /// </summary>
    async Task RefreshContinueAsync()
    {
        int revision = ++_continueRevision;
        var slot = _install is { } gameInstall ? await Task.Run(() => NewestSave(gameInstall)) : null;
        if (revision != _continueRevision) return;

        _continueServer = _install is null ? null : LatestServer(slot);
        ContinueButton.IsVisible = slot is not null || _continueServer is not null;

        // Its fixed least width would crowd the footer beside Continue.
        PlayButton.MinWidth = ContinueButton.IsVisible ? 0 : 312;
        if (_download is null) ShowPlayText();

        if (_continueServer is { } target)
        {
            ContinueSaveText.Text = target.HostAndPort;
            ContinuePlayers.Text = "\u2026";
            ToolTip.SetTip(ContinueButton, target.HostAndPort);
            await RefreshServerAsync(target);
            return;
        }

        ContinuePlayers.Text = "";
        if (slot is null) return;

        ContinueSaveText.Text = slot.Name;
        ToolTip.SetTip(ContinueButton, string.Join(Environment.NewLine, slot.Name, slot.ModifiedUtc.ToLocalTime().ToString("g"),
            Tr("Starts with the mods and the load order stored in the save.")));
    }

    /// <summary>
    /// The newest direct join. Steam lobbies have no UDP server address to query.
    /// </summary>
    JoinTarget? LatestServer(SaveModSlot? slot)
    {
        var recent = GameSettings.Load().GetMultiplayerRecent()
            .OrderByDescending(item => item.Value)
            .FirstOrDefault();

        if (recent.Key is null || recent.Value <= _config.LastContinueUtc) return null;
        if (slot is not null && recent.Value <= slot.ModifiedUtc) return null;

        string address = recent.Key;
        if (address.StartsWith("udp://", StringComparison.OrdinalIgnoreCase)) address = address[6..];

        return JoinParser.TryParseConnectValue(JoinTarget.AddressPrefix + address, out var target) ? target : null;
    }

    /// <summary>
    /// Refresh the active window only. An unanswered ping keeps the server available for another try.
    /// </summary>
    async void RefreshServerCount(object? sender, EventArgs e)
    {
        if (IsActive && ContinueButton.IsEnabled && _continueServer is { } target) await RefreshServerAsync(target);
    }

    /// <summary>
    /// Keep the count in its own column so long names truncate first.
    /// </summary>
    async Task<ScannedServer?> RefreshServerAsync(JoinTarget target)
    {
        var server = await QueryServerAsync(target);
        if (_continueServer != target) return null;

        string name = server?.Info.Name ?? target.HostAndPort;
        string count = server is null ? Tr("Unavailable") : Tr("Players: {1}", server.PlayersText);
        ContinueSaveText.Text = name;
        ContinuePlayers.Text = count;
        ToolTip.SetTip(ContinueButton, string.Join(Environment.NewLine, name, target.HostAndPort, count));

        return server;
    }

    /// <summary>
    /// Ask the remembered address directly, even if the server is absent from the public directory.
    /// </summary>
    static async Task<ScannedServer?> QueryServerAsync(JoinTarget target)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        try
        {
            var hosts = await Dns.GetHostAddressesAsync(target.Host, timeout.Token);
            var host = hosts.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork) ?? hosts.FirstOrDefault();
            if (host is null) return null;

            var answer = await ServerPing.AskAsync(new IPEndPoint(host, target.Port), TimeSpan.FromSeconds(1.5), 2, timeout.Token);
            if (answer is null) return null;

            var entry = new ServerEntry(target.Host, target.Port, answer.Info);

            return new ScannedServer(entry, answer.Info, answer.PingMs);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            return null;
        }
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
