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
    /// The directory's optional DNS name, verified against the announcing IPv4 address.
    /// </summary>
    public string? PublicHost { get; init; }

    /// <summary>
    /// The stable address shown and stored by the browsers.
    /// </summary>
    public string Address => $"{PublicHost ?? Host}:{Port}";

    /// <summary>
    /// The endpoint the directory probed.
    /// </summary>
    public string Endpoint => $"{Host}:{Port}";

    /// <summary>
    /// The other IPv4 address <see cref="PublicHost"/> resolves to for this player (a gateway nearer to them), set only once this server answered
    /// there (<see cref="ServerGateways"/>); null: <see cref="Host"/> is the way in.
    /// </summary>
    public string? Gateway { get; init; }

    /// <summary>
    /// The one address to connect to when joining this server from a browser; never join <see cref="Host"/> directly.
    /// </summary>
    public string JoinHost => Gateway ?? Host;

    /// <summary>
    /// <see cref="JoinHost"/> with the port.
    /// </summary>
    public string JoinEndpoint => $"{JoinHost}:{Port}";

    /// <summary>
    /// Only the directory verifies this DNS name against the announcing IPv4. A server's own UDP answer cannot grant the shield.
    /// </summary>
    public bool IsOfficial => PublicHost == "play.cmp.martinvlcek.sk" && Port == 27015;

    /// <summary>
    /// Match a favorite saved either before or after a server began advertising a name.
    /// </summary>
    public bool IsFavorite(Func<string, bool> contains) => contains(Address) || (PublicHost is not null && contains(Endpoint));

    /// <summary>
    /// Store new favorites by name. When removing one, also clear any earlier IP favorite for the same endpoint.
    /// </summary>
    public void ToggleFavorite(Func<string, bool> contains, Action<string> toggle)
    {
        bool legacy = PublicHost is not null && contains(Endpoint);
        if (legacy) toggle(Endpoint);
        if (!legacy || contains(Address)) toggle(Address);
    }

    /// <summary>
    /// The more recent of a direct IP join and a join by name.
    /// </summary>
    public DateTime? LastJoined(Func<string, DateTime?> lookup)
    {
        var named = lookup(Address);
        if (PublicHost is null) return named;

        var direct = lookup(Endpoint);
        return named is null || direct > named ? direct : named;
    }
}
