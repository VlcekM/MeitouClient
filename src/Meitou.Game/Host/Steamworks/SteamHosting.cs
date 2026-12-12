using Meitou.Join;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// What a hub that listens over Steam shows its friends: a lobby with the data a joiner needs (<see cref="SteamLobbyData"/>), shared through
/// <see cref="SteamSession.Share"/> (Join Game and the invite link). Ends with the hub.
/// </summary>
sealed class SteamHosting : IDisposable
{
    /// <summary>
    /// The most members a lobby takes (Steam's limit); joiners leave it as soon as they have read the host's id, so it is never full.
    /// </summary>
    const int MaxLobbyMembers = 250;

    /// <summary>
    /// How long Steam has to make the lobby.
    /// </summary>
    static readonly TimeSpan CreateTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The connection to Steam.
    /// </summary>
    readonly SteamRuntime _runtime;

    /// <summary>
    /// The lobby made; 0 when there is none.
    /// </summary>
    readonly ulong _lobby;

    /// <summary>
    /// Opens the lobby and publishes it.
    /// </summary>
    SteamHosting(SteamRuntime runtime, int virtualPort, int maxPlayers)
    {
        _runtime = runtime;
        _lobby = CreateLobby(runtime, virtualPort, maxPlayers);
        if (_lobby == 0) return;

        Target = JoinTarget.ForLobby(_lobby);
        if (Target is not { } target) return;

        SteamSession.Current?.Share(target);
        Console.WriteLine($"steam     hosting: lobby {_lobby}, invite {target.Link}");
    }

    /// <summary>
    /// What a friend joins: the lobby; null when it could not be made (the host can still be joined by its Steam id).
    /// </summary>
    public JoinTarget? Target { get; }

    /// <summary>
    /// Starts hosting on virtual port <paramref name="virtualPort"/> with a lobby for <paramref name="maxPlayers"/> (0: no limit of the server's);
    /// null when the session has no Steam connection.
    /// </summary>
    public static SteamHosting? Start(int virtualPort, int maxPlayers) =>
        SteamSession.Current?.Online is { } runtime ? new SteamHosting(runtime, virtualPort, maxPlayers) : null;

    /// <summary>
    /// Makes the lobby, as large as the server's player limit when it has one, and sets its data; 0, with the reason logged, when it cannot.
    /// </summary>
    static ulong CreateLobby(SteamRuntime runtime, int virtualPort, int maxPlayers)
    {
        var made = runtime.Lobbies.CreateAsync(maxPlayers > 0 ? Math.Min(maxPlayers, MaxLobbyMembers) : MaxLobbyMembers);
        ulong lobby = made.Wait(CreateTimeout) ? made.Result : 0;
        if (lobby == 0)
        {
            Console.WriteLine("steam     no lobby (Steam refused it or did not answer): friends can join by Steam id only");
            return 0;
        }

        var lobbies = runtime.Lobbies;
        lobbies.SetData(lobby, SteamLobbyData.VersionKey, SteamLobbyData.Version());
        lobbies.SetData(lobby, SteamLobbyData.ModsHashKey, SteamLobbyData.ModsHash());
        lobbies.SetData(lobby, SteamLobbyData.HostKey, runtime.LocalSteamId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        lobbies.SetData(lobby, SteamLobbyData.VirtualPortKey, virtualPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return lobby;
    }

    /// <summary>
    /// Leaves the lobby, clears the presence and removes the invite.
    /// </summary>
    public void Dispose()
    {
        if (_lobby == 0) return;

        SteamSession.Current?.Unshare();
        _runtime.Lobbies.Leave(_lobby);
    }
}
