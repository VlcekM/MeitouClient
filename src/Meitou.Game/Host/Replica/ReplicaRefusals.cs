using Meitou.Localisation;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// What a replica (<c>--connect</c>) refuses because the thing belongs to the server's host: saving, loading, the level editor and the debug menu work
/// on a world this client does not have (docs/replication.md "Replica session").
/// </summary>
static class ReplicaRefusals
{
    /// <summary>
    /// The notice shown when a host-only feature is asked for.
    /// </summary>
    public static string HostOnly() => Loc.Tr("Only the server's host can do this.");

    /// <summary>
    /// The notice shown when a tool is asked for that no client of a server has, its host among them: it works on level data a client does not hold.
    /// </summary>
    public static string SingleplayerOnly() => Loc.Tr("This tool works only in singleplayer.");
}
