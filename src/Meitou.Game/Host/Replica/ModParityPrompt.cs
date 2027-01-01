using System.Diagnostics;
using Meitou.Content;
using Meitou.Data.Parity;
using Meitou.Game.Multiplayer;
using Meitou.Game.Title;
using Meitou.Localisation;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The prompt a client gets when a server refuses its mods (docs/replication.md "Mod parity"): on the title, what differs (code mods flagged) and, where
/// the differences can be fixed, a Workshop sync with a separately confirmed direct fallback (<see cref="ModSyncRun"/>). Writes the session's
/// <c>mods.cfg</c> and starts the game again to join (<see cref="Relaunch"/>). The player's own <c>mods.cfg</c> is never changed.
/// </summary>
static class ModParityPrompt
{
    /// <summary>
    /// The refusal waiting for the title to show it; null for none.
    /// </summary>
    static ModParityRefusal? s_pending;

    /// <summary>
    /// Whether the refusal came to a join from the title (<see cref="Set"/>).
    /// </summary>
    static bool s_fromTitle;

    /// <summary>
    /// The sync that runs, with the refusal it is for; null for none.
    /// </summary>
    static ModSyncRun? s_sync;

    /// <summary>
    /// Dismissing this box cancels exactly its worker.
    /// </summary>
    static FrontendScreens.Confirmation? s_progress;

    /// <summary>
    /// Keeps <paramref name="refusal"/> to show once the title is open (the run starts on the title, not in the server's world).
    /// <paramref name="fromTitle"/>: the refusal came to a join from the title, so the game that starts again to join goes back to its title when it
    /// cannot connect or its link ends (<see cref="GameRelaunch.ReturnToTitleVariable"/>); a <c>--connect</c> run's ends with its exit code.
    /// </summary>
    public static void Set(ModParityRefusal refusal, bool fromTitle) => (s_pending, s_fromTitle) = (refusal, fromTitle);

    /// <summary>
    /// Once a frame: shows a waiting refusal when the title is open and no box is, and handles a finished sync.
    /// </summary>
    public static void Poll(PlayerInterface player)
    {
        if (s_pending is { } refusal && player.TitleOpen && player.Frontend.PendingConfirmation is null)
        {
            s_pending = null;
            Show(player, refusal);
        }

        if (s_sync is not { } sync) return;
        if (!ReferenceEquals(player.Frontend.PendingConfirmation, s_progress)) sync.Stop.Cancel();
        if (sync.Worker is not { IsCompleted: true } worker) return;

        player.CloseMessageBox(s_progress);
        s_sync = null;
        s_progress = null;
        if (!sync.Stop.IsCancellationRequested) Finish(player, sync, worker.Result);
        sync.Stop.Dispose();
    }

    /// <summary>
    /// Whether a refusal still waits to be shown or a sync runs.
    /// </summary>
    internal static bool Busy => s_pending is not null || s_sync is not null;

    /// <summary>
    /// Whether this run already uses the session's list (so switching to it again changes nothing).
    /// </summary>
    internal static bool OnSessionList() => ModList.ModsCfgOverride is { } file && ModSession.IsSessionList(file);

    /// <summary>
    /// The prompt: with a button when doing the plan makes the mods equal, else only the list of what differs.
    /// </summary>
    static void Show(PlayerInterface player, ModParityRefusal refusal)
    {
        bool core = refusal.Differences.Any(d => d.IsCore);
        string title = ModParityText.Title;

        if (core) title = Loc.Tr("Kenshi game files differ").ToUpperInvariant();
        else if (refusal.Differences.All(d => d.Kind == ModDifferenceKind.Config))
            title = Loc.Tr("Settings").ToUpperInvariant();

        string body = ModParityText.Body(refusal);

        bool fetches = refusal.Plan.Downloads.Count > 0;
        bool switchOnly = !fetches && OnSessionList() && refusal.Selected.Values.Order().SequenceEqual(ModCache.Active.Values.Order());
        if (core || !refusal.Plan.CanJoinByPlan || switchOnly)
        {
            player.MessageBox(title, body, large: true);
            return;
        }

        if (!fetches)
        {
            player.Confirm(title, body, () => Join(player, refusal), ModParityText.SwitchButton, large: true);
            return;
        }

        if (refusal.Plan.Downloads.All(d => d.WorkshopId == 0))
        {
            var sync = new ModSyncRun(refusal);
            sync.Fallback.AddRange(refusal.Plan.Downloads.Select(d => refusal.Server.ModFiles.First(m => m.Name == d.Name)));
            Warn(player, sync);
            return;
        }

        player.Confirm(title, body, () => Start(player, new ModSyncRun(refusal), false), ModParityText.SyncButton, large: true);
    }

    /// <summary>
    /// The only path to a direct transfer. A server controls its own hashes, which do not make its files trustworthy.
    /// </summary>
    static void Warn(PlayerInterface player, ModSyncRun sync)
    {
        var refusal = sync.Refusal;
        long bytes = sync.Fallback.Sum(m => refusal.Server.Packages[m.Name].Size);
        string size = bytes < 1048576 ? $"{bytes / 1024d:N2} KiB" : $"{bytes / 1048576d:N2} MiB";
        string text = Loc.Tr("Download {1} from {2}? Server files may contain malware. Continue only if you trust this server.",
            size, refusal.Address);
        string names = string.Join("\n", sync.Fallback.Select(m => m.Name));
        if (refusal.Differences.Any(d => d.IsCode)) names = ModParityText.Body(refusal) + "\n\n" + names;

        player.Confirm(Loc.Tr("Download from server?"), text + "\n\n" + names, () => Start(player, sync, true),
            Loc.Tr("Download and join"), large: true, confirmUnlockAt: Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency);
    }

    /// <summary>
    /// One cancellable modal for the whole stage, with a live progress sample.
    /// </summary>
    static void Start(PlayerInterface player, ModSyncRun sync, bool direct)
    {
        s_sync = sync;
        sync.Start(direct);
        player.PlainMessageBox(Loc.Tr("Syncing mods"), "", sync.Stop.Cancel, large: true, button: "Cancel");
        s_progress = player.Frontend.PendingConfirmation;
        s_progress!.Download = () => sync.Progress;
    }

    /// <summary>
    /// Only a complete, verified set reaches relaunch.
    /// </summary>
    static void Finish(PlayerInterface player, ModSyncRun sync, string? problem)
    {
        if (problem is not null) player.MessageBox(ModParityText.Title, Loc.Tr("Could not sync: {1}", problem));
        else if (!sync.Direct && sync.Fallback.Count > 0)
        {
            var transfer = new ModSyncRun(sync.Refusal);
            transfer.Fallback.AddRange(sync.Fallback);
            Warn(player, transfer);
        }
        else Join(player, sync.Refusal);
    }

    /// <summary>
    /// Writes the session's <c>mods.cfg</c> with the server's mods in its order, asks for the game to start again with it and this run's other
    /// arguments (from the title, one that goes back to it, <see cref="Set"/>), and ends this run.
    /// </summary>
    static void Join(PlayerInterface player, ModParityRefusal refusal)
    {
        string modsCfg;
        try
        {
            ModSession.RememberPlayerList(ModList.ModsCfgOverride);
            modsCfg = ModSession.WriteModsCfg(refusal.Server);
            ModCache.Select(refusal.Selected);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            player.MessageBox(ModParityText.Title, Loc.Tr("Could not sync: {1}", e.Message));
            return;
        }

        if (s_fromTitle) Environment.SetEnvironmentVariable(GameRelaunch.ReturnToTitleVariable, "1");   // the relaunch passes .NET's environment

        Relaunch.LeaveJoinPassword(refusal.Password);
        Relaunch.Request(Relaunch.ArgumentsForJoin(modsCfg, refusal.Join, refusal.PlayerId));
        Console.WriteLine($"mods      session mods.cfg {modsCfg}: {refusal.Server.ModFiles.Count()} mods in the server's order");
        player.RaiseScreenAction(new("menu", "ExitGameButton", "exit"));
    }
}
