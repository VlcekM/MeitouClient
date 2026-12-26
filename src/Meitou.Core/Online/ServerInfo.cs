namespace Meitou.Online;

/// <summary>
/// What a server says of itself to anyone who asks (<see cref="ServerQuery"/>): a row of the server browser (docs/replication.md "Server list").
/// </summary>
/// <param name="Name">The server's name, cleaned (<see cref="ServerText.CleanName"/>).</param>
/// <param name="Version">The build: its tag, else its commit.</param>
/// <param name="Protocol">The hub protocol's version; a client of another is refused.</param>
/// <param name="Mode">How the players share the world: <c>coop</c> or <c>clans</c>.</param>
/// <param name="Players">The players connected now.</param>
/// <param name="MaxPlayers">The most players seated at once; 0: no limit.</param>
/// <param name="ModsHash">The hash of the server's mod parity manifest (docs/replication.md "Mod parity").</param>
/// <param name="ModCount">How many mods the server loads, the game's own files not counted.</param>
public sealed record ServerInfo(string Name, string Version, int Protocol, string Mode, int Players, int MaxPlayers, string ModsHash, int ModCount)
{
    /// <summary>
    /// Whether joining the server requires a password.
    /// </summary>
    public bool PasswordRequired { get; init; }
}

/// <summary>
/// A server of the public list: where it is and what it said of itself last.
/// </summary>
/// <param name="Host">The server's IPv4 address.</param>
/// <param name="Port">Its UDP port.</param>
/// <param name="Info">What it said of itself.</param>
public sealed record ServerEntry(string Host, int Port, ServerInfo Info)
{
    /// <summary>
    /// The address as a join takes it: <c>host:port</c>.
    /// </summary>
    public string Address => $"{Host}:{Port}";
}
