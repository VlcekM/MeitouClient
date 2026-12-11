using System.Diagnostics;
using Meitou.Content;

namespace Meitou.Steam;

/// <summary>
/// Has the running Steam client download or update the account's subscribed Kenshi Workshop items and waits until they are installed. The client
/// does the downloading into its Workshop folder; subscribing and unsubscribing stay in Steam (the client or the web).
/// A sync does nothing when Steam's library is missing and does not start Steam.
/// </summary>
public static class WorkshopSync
{
    /// <summary>
    /// The reason when Steam is not running.
    /// </summary>
    const string NotRunning = "Steam is not running. Start Steam and sign in first, then synchronise again.";

    /// <summary>
    /// Whether the launcher can sync and read the Workshop mods on this platform.
    /// </summary>
    public static bool CanSync(GameInstall? install) => LibraryFor(install) is not null;

    /// <summary>
    /// Syncs through the macOS Steam client without a local Kenshi install.
    /// </summary>
    public static WorkshopSyncResult Run(Action<int, int> report, CancellationToken stop) => Run(null, report, stop);

    /// <summary>
    /// Syncs through the Steam library for <paramref name="install"/>, calling <paramref name="report"/> with the installed and total item counts
    /// whenever either changes. Waits for the subscriptions to settle after installation, or until <paramref name="stop"/> is cancelled
    /// and Steam keeps downloading. Blocks: run it off the UI thread.
    /// </summary>
    public static WorkshopSyncResult Run(GameInstall? install, Action<int, int> report, CancellationToken stop)
    {
        if (LibraryFor(install) is not { } library)
            return Failed("Steam's library was not found, so the Workshop cannot be synchronised.");
        if (!SteamIsRunning()) return Failed(NotRunning);

        using var ugc = SteamUgc.TryOpen(library, out string? problem);
        if (ugc is null) return Failed(problem!);

        return new WorkshopSyncWatch(ugc, install).Run(report, stop);
    }

    /// <summary>
    /// The Steam API library. On Windows and Linux the launcher also needs the selected Steam install's Workshop path.
    /// </summary>
    static string? LibraryFor(GameInstall? install)
    {
        if (OperatingSystem.IsMacOS()) return SteamLibrary.Locate(install);
        if (install?.WorkshopDirectoryPath is null) return null;

        return OperatingSystem.IsLinux() ? SteamLibrary.LocateLinux(out _) : SteamLibrary.Locate(install);
    }

    /// <summary>
    /// Whether the supported platform's Steam client is running before Steamworks is initialised.
    /// </summary>
    static bool SteamIsRunning()
    {
        if (OperatingSystem.IsMacOS()) return MacSteam.IsRunning;
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return false;

        var processes = Process.GetProcessesByName("steam");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    /// <summary>
    /// A sync that could not run.
    /// </summary>
    static WorkshopSyncResult Failed(string problem) => new(problem, 0, 0, 0, false, []);

    /// <summary>
    /// True for an item that is installed and has nothing left to download.
    /// </summary>
    internal static bool IsCurrent(WorkshopItemState state) =>
        state.HasFlag(WorkshopItemState.Installed)
        && (state & (WorkshopItemState.NeedsUpdate | WorkshopItemState.Downloading | WorkshopItemState.DownloadPending)) == 0;
}
