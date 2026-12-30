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
        ToolTip.SetTip(ContinueButton, string.Join(Environment.NewLine, slot.Name, slot.ModifiedUtc.ToLocalTime().ToString("g")));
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
    /// The newest save, or null when cancelled or unavailable (with the reason in the status).
    /// </summary>
    async Task<SaveModSlot?> ContinueTarget(GameInstall gameInstall)
    {
        if (!ModsReady()) return null;
        if (SplitArguments(_config.LaunchArguments).FirstOrDefault(StartOptions.Contains) is { } option)
        {
            Status(Tr("Launch arguments have {1}, which picks the start itself: remove it to continue a save.", option));
            return null;
        }

        var slot = await Task.Run(() => NewestSave(gameInstall));
        if (slot is null)
        {
            Status(Tr("No save to continue."));
            return null;
        }

        return await ConfirmSaveMods(slot) ? slot : null;
    }

    /// <summary>
    /// Asks before continuing when <paramref name="slot"/> was saved under different mods than the active list.
    /// </summary>
    async Task<bool> ConfirmSaveMods(SaveModSlot slot)
    {
        List<string>? saved;
        try
        {
            saved = await Task.Run(() => SaveModList.Read(slot.Folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return true;
        }

        if (saved is null) return true;

        var active = _mods.Where(m => m.Enabled).Select(m => m.Name).ToArray();
        var savedSet = new HashSet<string>(saved, StringComparer.OrdinalIgnoreCase);
        var activeSet = new HashSet<string>(active, StringComparer.OrdinalIgnoreCase);

        var added = active.Where(name => !savedSet.Contains(name)).ToArray();
        var missing = saved.Where(name => !activeSet.Contains(name)).ToArray();
        bool orderChanged = added.Length == 0 && missing.Length == 0
            && !saved.SequenceEqual(active, StringComparer.OrdinalIgnoreCase);

        if (added.Length == 0 && missing.Length == 0 && !orderChanged) return true;

        var lines = new List<string> { Tr("'{1}' was saved with different mods than your current mod list.", slot.Name) };
        if (missing.Length > 0) lines.Add(Tr("Not enabled now: {1}", string.Join(", ", Shortened(missing, 8))));
        if (added.Length > 0) lines.Add(Tr("Enabled since: {1}", string.Join(", ", Shortened(added, 8))));
        if (orderChanged) lines.Add(Tr("The load order has changed."));

        return await AskAsync(Tr("Different mods"), string.Join(Environment.NewLine + Environment.NewLine, lines),
            Tr("Continue"), Tr("Cancel"));
    }

    /// <summary>
    /// A remote server must not silently enable a disabled executable mod.
    /// </summary>
    async Task<bool> ConfirmCodeMods(string[] names)
    {
        if (!ModsReady()) return false;

        var code = _mods.Where(m => !m.Enabled && m.Mod.HasCode && names.Contains(m.Name, StringComparer.OrdinalIgnoreCase))
            .Select(m => m.Name)
            .ToArray();
        if (code.Length == 0) return true;

        return await AskAsync(Tr("Code mod: runs C# code of its own"), string.Join(Environment.NewLine, code),
            Tr("Join"), Tr("Cancel"));
    }

    /// <summary>
    /// Keep a server's order separate from the player's list. The game recognises the multiplayer path when switching back.
    /// </summary>
    bool TryWriteLaunchMods(string[]? names, out string? path)
    {
        path = null;
        if (names is null) return true;

        try
        {
            ModSession.RememberPlayerList(null);

            path = ModSession.ModsCfgPath;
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
