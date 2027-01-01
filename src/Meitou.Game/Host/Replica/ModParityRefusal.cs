using Meitou.Content;
using Meitou.Data.Parity;
using Meitou.Simulation.Replication.Transport;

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
    /// The original join transport, null for a Steam connection.
    /// </summary>
    public TransportKind? Socket { get; init; }

    /// <summary>
    /// Mounted and newly resolved copies to keep across the session restart.
    /// </summary>
    public Dictionary<string, string> Selected { get; init; } = [];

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

        var selected = new Dictionary<string, string>();
        var differences = DifferencesForJoin(server!, local, selected);
        var plan = PlanFor(server!, differences, install, selected);
        return new(server!, local, differences, plan, address, join, playerId, install) { Selected = selected };
    }

    /// <summary>
    /// Keep mounted matches on relaunch and include changes affecting assets alone.
    /// </summary>
    static List<ModParityDifference> DifferencesForJoin(ModParityManifest server, ModParityManifest local, Dictionary<string, string> selected)
    {
        var differences = ModParityDiff.Compare(server, local).ToList();
        var active = ModCache.Active;
        foreach (var entry in server.ModFiles)
        {
            if (!active.TryGetValue(entry.Name, out string? digest)) continue;
            if (differences.Any(d => d.Subject == entry.Name)) continue;

            if (server.Packages.TryGetValue(entry.Name, out var package) && package.Digest != digest)
                differences.Add(new(ModDifferenceKind.Changed, entry.Name, "", "", ["assets"], entry.WorkshopId, false, false));
            else selected[entry.Name] = digest;
        }

        return differences;
    }

    /// <summary>
    /// Resolve on-disk and cached versions before requesting permission for any network transfer.
    /// </summary>
    static ModSyncPlan PlanFor(ModParityManifest server, List<ModParityDifference> differences, GameInstall install,
        Dictionary<string, string> selected)
    {
        var active = ModCache.Active;
        var installed = ModSyncVerifier.InstalledAsServer(install, server);
        bool Available(string name)
        {
            var entry = server.ModFiles.FirstOrDefault(e => e.Name == name);
            if (entry is null) return false;
            if (!active.ContainsKey(name) && installed(name)) return true;

            try
            {
                if (ModCache.Find(entry, server.Packages.GetValueOrDefault(name), default) is not { } digest) return false;

                selected[name] = digest;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(e.Message);
                return false;
            }
        }

        return ModSyncPlan.For(differences, Available, server.Packages.ContainsKey);
    }

    /// <summary>
    /// Writes what differs to the log, one line each, and what the client could do.
    /// </summary>
    public void Log()
    {
        Console.Error.WriteLine($"mods      {Address} runs other mods ({Differences.Count} differences; its hash {Server.Hash}, yours {Local.Hash}):");
        foreach (var difference in Differences) Console.Error.WriteLine("mods        " + Describe(difference));

        string items = Plan.Downloads.Count == 0 ? "none" : string.Join(", ", Plan.Downloads.Where(d => d.WorkshopId != 0).Select(d => d.WorkshopId));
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
