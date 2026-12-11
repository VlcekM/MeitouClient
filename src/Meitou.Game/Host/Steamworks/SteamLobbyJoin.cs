using System.Globalization;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// Turns a lobby into the host to connect to: enters the lobby, reads the host's Steam id and virtual port and the version it runs, and leaves again.
/// </summary>
static class SteamLobbyJoin
{
    /// <summary>
    /// How long Steam has to let the player into the lobby.
    /// </summary>
    static readonly TimeSpan EnterTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The <c>--connect</c> address (<c>&lt;steamid64&gt;:&lt;port&gt;</c>) of the host of <paramref name="lobby"/>. Null, with <paramref name="problem"/>, when
    /// there is no Steam connection, the lobby is gone or closed to the player, it is not a Meitou lobby, or its host runs another version.
    /// </summary>
    public static string? Resolve(ulong lobby, out string? problem)
    {
        problem = null;
        if (SteamSession.Current?.Online is not { Lobbies.IsAvailable: true } runtime)
        {
            problem = SteamSession.Current?.OnlineProblem ?? "Steam lobbies are not available";
            return null;
        }

        var entered = runtime.Lobbies.JoinAsync(lobby);
        if (!entered.Wait(EnterTimeout) || !entered.Result)
        {
            problem = "Steam would not let you into the lobby (is it still open, and are you the host's friend?)";
            return null;
        }

        string? address = ReadHost(runtime.Lobbies, lobby, out problem);
        runtime.Lobbies.Leave(lobby);
        return address;
    }

    /// <summary>
    /// The address in the lobby's data after its version is checked; null, with <paramref name="problem"/>, for a lobby that is not a matching host's.
    /// </summary>
    static string? ReadHost(SteamLobbies lobbies, ulong lobby, out string? problem)
    {
        problem = null;
        string host = lobbies.GetData(lobby, SteamLobbyData.HostKey);
        string port = lobbies.GetData(lobby, SteamLobbyData.VirtualPortKey);
        string version = lobbies.GetData(lobby, SteamLobbyData.VersionKey);
        bool hostKnown = ulong.TryParse(host, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        bool portKnown = int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        if (!hostKnown || !portKnown)
        {
            problem = "that lobby is not a Meitou game";
            return null;
        }

        if (version.Length > 0 && version != SteamLobbyData.Version())
        {
            problem = $"the host runs Meitou {version}, this is {SteamLobbyData.Version()}";
            return null;
        }

        Console.WriteLine($"steam     lobby {lobby}: host {host}, mods hash '{lobbies.GetData(lobby, SteamLobbyData.ModsHashKey)}'");
        return $"{host}:{port}";
    }
}
