using Meitou.Data.Parity;
using Meitou.Localisation;
using Meitou.Steam;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// How a <see cref="ModSyncRun"/> ended: <paramref name="Problem"/> is why it could not finish (null when it did) and <paramref name="Mismatched"/> the
/// mods whose files on disk are still not the server's after the download, each with what differs.
/// </summary>
/// <param name="Problem">Why Steam could not deliver the items, else null.</param>
/// <param name="Mismatched">The mods downloaded that do not match the server's digests.</param>
sealed record ModSyncOutcome(string? Problem, IReadOnlyList<(string Name, string Problem)> Mismatched)
{
    /// <summary>
    /// Whether every item arrived and matches the server's files.
    /// </summary>
    public bool Succeeded => Problem is null && Mismatched.Count == 0;
}

/// <summary>
/// The 1-click Workshop sync (docs/replication.md "Mod parity"): asks Steam, in a process of its own (<see cref="WorkshopSubscribeProcess"/>), to
/// subscribe to and download the Workshop items of a <see cref="ModSyncPlan"/> by id, waits for them, and checks the files on disk against the server's
/// SHA-256 digests (<see cref="ModSyncVerifier"/>). It fetches nothing but Workshop items through Steam: no address, file or program of the server's is
/// ever downloaded or run.
/// </summary>
static class ModSyncRun
{
    /// <summary>
    /// Starts the sync of <paramref name="refusal"/>'s plan on a worker; the task ends when Steam has delivered the items and they were checked.
    /// </summary>
    public static Task<ModSyncOutcome> Start(ModParityRefusal refusal) => Task.Run(() => Run(refusal));

    /// <summary>
    /// The sync.
    /// </summary>
    static async Task<ModSyncOutcome> Run(ModParityRefusal refusal)
    {
        try
        {
            return await Sync(refusal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Failed(e.Message);
        }
    }

    /// <summary>
    /// Subscribes, waits for Steam and checks the files.
    /// </summary>
    static async Task<ModSyncOutcome> Sync(ModParityRefusal refusal)
    {
        string? library = SteamApiLibrary.Find(refusal.Install, out string? skipped);
        if (library is null) return Failed(Loc.Tr("Steam's library was not found: {1}", skipped ?? ""));

        var ids = refusal.Plan.Downloads.Select(d => d.WorkshopId).ToList();
        var result = await WorkshopSubscribeProcess.RunAsync(library, ids);
        if (Problem(result) is { } problem) return Failed(problem);

        var mismatched = ModSyncVerifier.Verify(refusal.Install, refusal.Server, refusal.Plan);
        return new ModSyncOutcome(null, mismatched);
    }

    /// <summary>
    /// Why Steam did not deliver every item (the first item's reason; "still downloading" for one not installed yet), or null when it did.
    /// </summary>
    static string? Problem(WorkshopSubscribeResult result)
    {
        if (result.Problem is not null) return result.Problem;
        if (result.Items.FirstOrDefault(i => i.Problem is not null) is { } refused) return $"{refused.Id}: {refused.Problem}";

        return result.Items.Any(i => !i.Installed) ? Loc.Tr("Steam is still downloading the items. Try again in a moment.") : null;
    }

    /// <summary>
    /// An outcome for a sync that did not finish.
    /// </summary>
    static ModSyncOutcome Failed(string problem) => new(problem, []);
}
