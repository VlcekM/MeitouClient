using Meitou.Content;
using Meitou.Data.Parity;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// A server's refusal for the client's mods (docs/replication.md "Mod parity"): its manifest, the client's own, what differs, and what the client could
/// do about it. Made from the manifest the server sent with its refusal; <see cref="ModParityPrompt"/> shows it.
/// </summary>
/// <param name="Server">The server's manifest.</param>
/// <param name="Local">The client's own.</param>
/// <param name="Differences">What differs (<see cref="ModParityDiff.Compare"/>).</param>
/// <param name="Plan">What the client can fetch or switch.</param>
/// <param name="Address">The server's address as given to <c>--connect</c>.</param>
/// <param name="Join">The options that join the server as this attempt did (<see cref="Relaunch.JoinOptions"/>).</param>
/// <param name="PlayerId">The player id the client joined as.</param>
/// <param name="Install">The Kenshi install.</param>
sealed record ModParityRefusal(
    ModParityManifest Server, ModParityManifest Local, IReadOnlyList<ModParityDifference> Differences, ModSyncPlan Plan, string Address,
    IReadOnlyList<string> Join, string PlayerId, GameInstall Install)
{
    /// <summary>
    /// The server password typed for this attempt, which the game started again to join gives too; null for none.
    /// </summary>
    public string? Password { get; init; }

    /// <summary>
    /// The refusal for the manifest bytes <paramref name="serverManifest"/> a server sent to the join <paramref name="join"/>
    /// (<see cref="Relaunch.JoinOptions"/>); null, with the reason logged, when they are not a manifest or equal the client's (nothing differs).
    /// </summary>
    public static ModParityRefusal? TryCreate(
        byte[] serverManifest, ModParityManifest local, string address, IReadOnlyList<string> join, string playerId, GameInstall install)
    {
        if (!ModParityManifest.TryDecode(serverManifest, out var server, out string? problem))
        {
            Console.Error.WriteLine($"mods      the server's mod manifest is not readable: {problem}");
            return null;
        }

        var differences = ModParityDiff.Compare(server!, local);
        var plan = ModSyncPlan.For(differences, ModSyncVerifier.InstalledAsServer(install, server!));
        return new ModParityRefusal(server!, local, differences, plan, address, join, playerId, install);
    }

    /// <summary>
    /// Writes what differs to the log, one line each, and what the client could do.
    /// </summary>
    public void Log()
    {
        Console.Error.WriteLine($"mods      {Address} runs other mods ({Differences.Count} differences; its hash {Server.Hash}, yours {Local.Hash}):");
        foreach (var difference in Differences) Console.Error.WriteLine("mods        " + Describe(difference));

        string items = Plan.Downloads.Count == 0 ? "none" : string.Join(", ", Plan.Downloads.Select(d => d.WorkshopId));
        string code = Plan.HasCode ? " (code mods among them)" : "";
        string manual = Plan.Unobtainable.Count > 0 ? $"; to install yourself: {string.Join(", ", Plan.Unobtainable)}" : "";
        Console.Error.WriteLine($"mods      Workshop items to fetch: {items}{code}{manual}");
    }

    /// <summary>
    /// A difference as one log line (English).
    /// </summary>
    public static string Describe(ModParityDifference difference)
    {
        string code = difference.IsCode ? " [CODE MOD]" : "";
        return difference.Kind switch
        {
            ModDifferenceKind.Engine => $"game version: server {difference.Server}, yours {difference.Local}",
            ModDifferenceKind.Config => $"setting {difference.Subject}: server {difference.Server}, yours {difference.Local}",
            ModDifferenceKind.CodeEdits => difference.Subject.Length > 0
                ? $"the game data edits of code mods differ ({difference.Subject})"
                : "the game data edits of code mods differ",
            ModDifferenceKind.Missing => $"missing: {difference.Subject}{code}{Item(difference)}",
            ModDifferenceKind.Extra => $"not on the server: {difference.Subject}{code}",
            ModDifferenceKind.Changed => $"out of date: {difference.Subject}{code} ({string.Join(", ", difference.Parts)}){Item(difference)}",
            _ => "the load order differs",
        };
    }

    /// <summary>
    /// The Workshop item of a mod, for the log.
    /// </summary>
    static string Item(ModParityDifference difference) => difference.WorkshopId == 0 ? "" : $" (Workshop {difference.WorkshopId})";
}
