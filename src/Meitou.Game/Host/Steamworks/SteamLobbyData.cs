namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// The keys of the data a host's lobby carries, and the values this build puts in them (docs/replication.md "## Steam").
/// </summary>
static class SteamLobbyData
{
    /// <summary>
    /// The build's version (<see cref="Version"/>): a joiner whose build differs is refused before it connects.
    /// </summary>
    public const string VersionKey = "meitou_version";

    /// <summary>
    /// The hash of the host's mod set (<see cref="ModsHash"/>).
    /// </summary>
    public const string ModsHashKey = "meitou_mods_hash";

    /// <summary>
    /// The host's Steam id, which a joiner connects to.
    /// </summary>
    public const string HostKey = "meitou_host";

    /// <summary>
    /// The virtual port the host listens on.
    /// </summary>
    public const string VirtualPortKey = "meitou_vport";

    /// <summary>
    /// This build's version: its Git tag, or its commit for a build without one.
    /// </summary>
    public static string Version() => BuildVersion.Tag == "untagged" ? BuildVersion.Commit : BuildVersion.Tag;

    /// <summary>
    /// The hash of the mod set this game loaded, for <see cref="ModsHashKey"/>.
    /// </summary>
    /// <remarks>
    /// A placeholder: empty until the mod parity manifest (wave 5's parity handshake) supplies its hash here.
    /// </remarks>
    public static string ModsHash() => "";
}
