using Meitou.Content;
using Meitou.Data.Parity;
using Meitou.Game.Multiplayer;
using Meitou.Localisation;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// The prompt a client gets when a server refuses its mods (docs/replication.md "Mod parity"): on the title, what differs (code mods flagged) and, where
/// the differences can be fixed, one button that fetches the missing Workshop items through Steam (<see cref="ModSyncRun"/>), writes the session's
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
    static (ModParityRefusal Refusal, Task<ModSyncOutcome> Task)? s_sync;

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

        if (s_sync is { Task.IsCompleted: true } sync)
        {
            s_sync = null;
            Finish(player, sync.Refusal, sync.Task.Result);
        }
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
        string button = fetches ? ModParityText.SyncButton : ModParityText.SwitchButton;
        if (core || !refusal.Plan.CanJoinByPlan || (!fetches && OnSessionList()))
            player.MessageBox(title, body, large: true);
        else
            player.Confirm(title, body, () => Apply(player, refusal), button, large: true);
    }

    /// <summary>
    /// The player's yes: fetches what is missing, or goes straight to joining with the server's list when nothing is.
    /// </summary>
    static void Apply(PlayerInterface player, ModParityRefusal refusal)
    {
        if (refusal.Plan.Downloads.Count == 0)
        {
            Join(player, refusal);
            return;
        }

        s_sync = (refusal, ModSyncRun.Start(refusal));
        string text = Loc.Tr("Asking Steam to download {1} Workshop item(s). The game restarts to join once they are installed.",
            refusal.Plan.Downloads.Count);
        player.MessageBox(Loc.Tr("Syncing mods").ToUpperInvariant(), text);
    }

    /// <summary>
    /// A finished sync: joins when every item arrived as the server has it, else says what went wrong.
    /// </summary>
    static void Finish(PlayerInterface player, ModParityRefusal refusal, ModSyncOutcome outcome)
    {
        if (outcome.Succeeded)
        {
            Join(player, refusal);
            return;
        }

        string mismatched = string.Join("; ", outcome.Mismatched.Select(m => $"{m.Name} ({m.Problem})"));
        string text = outcome.Problem is { } problem
            ? Loc.Tr("Could not sync: {1}", problem)
            : Loc.Tr("These are not the server's copies after the download: {1}", mismatched);
        Console.Error.WriteLine($"mods      sync did not finish: {text}");
        player.MessageBox(ModParityText.Title, text);
    }

    /// <summary>
    /// Writes the session's <c>mods.cfg</c> with the server's mods in its order, asks for the game to start again with it and this run's other
    /// arguments (from the title, one that goes back to it, <see cref="Set"/>), and ends this run.
    /// </summary>
    static void Join(PlayerInterface player, ModParityRefusal refusal)
    {
        ModSession.RememberPlayerList(ModList.ModsCfgOverride);
        string modsCfg = ModSession.WriteModsCfg(refusal.Server);
        if (s_fromTitle) Environment.SetEnvironmentVariable(GameRelaunch.ReturnToTitleVariable, "1");   // the relaunch passes .NET's environment

        Relaunch.LeaveJoinPassword(refusal.Password);
        Relaunch.Request(Relaunch.ArgumentsForJoin(modsCfg, refusal.Join, refusal.PlayerId));
        Console.WriteLine($"mods      session mods.cfg {modsCfg}: {refusal.Server.ModFiles.Count()} mods in the server's order");
        player.RaiseScreenAction(new("menu", "ExitGameButton", "exit"));
    }
}
