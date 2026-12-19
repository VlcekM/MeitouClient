using System.Diagnostics;
using Meitou.Data.Parity;
using Meitou.Game.Host.Steamworks;
using Meitou.Online;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Host;

/// <summary>
/// What a <c>--listen</c> server says of itself to anyone who asks on its UDP port (<see cref="ServerQuery"/>, docs/replication.md "Server list"):
/// the frame thread reads the players and the mode once a second, and the listener's threads take the last reading.
/// </summary>
sealed class ServerIdentity
{
    /// <summary>
    /// The name of a server started without <c>--server-name</c>.
    /// </summary>
    public const string DefaultName = "Meitou server";

    /// <summary>
    /// The time between two readings.
    /// </summary>
    static readonly TimeSpan ReadEvery = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The server's name, cleaned.
    /// </summary>
    readonly string _name;

    /// <summary>
    /// The most players seated at once; 0: no limit.
    /// </summary>
    readonly int _maxPlayers;

    /// <summary>
    /// The server's mods.
    /// </summary>
    readonly ModParityManifest _parity;

    /// <summary>
    /// The last reading.
    /// </summary>
    ServerInfo _info;

    /// <summary>
    /// The clock at the last reading.
    /// </summary>
    long _readAt;

    /// <summary>
    /// The identity of the server <paramref name="options"/> start, with the mods of <paramref name="parity"/>; nobody plays yet.
    /// </summary>
    public ServerIdentity(GameOptions options, ModParityManifest parity)
    {
        string name = ServerText.CleanName(options.ServerName);
        _name = name.Length > 0 ? name : DefaultName;
        _maxPlayers = options.MaxPlayers;
        _parity = parity;
        _info = Describe(0, options.PlayerMode ?? PlayerMode.SharedCoop);
    }

    /// <summary>
    /// The last reading; safe from any thread.
    /// </summary>
    public ServerInfo Info => Volatile.Read(ref _info);

    /// <summary>
    /// Once per loop frame, on the frame thread: reads the connected players and the mode when a reading is due.
    /// </summary>
    public void Update(ReplicationHub hub, World world)
    {
        if (Stopwatch.GetElapsedTime(_readAt) < ReadEvery) return;

        _readAt = Stopwatch.GetTimestamp();
        Volatile.Write(ref _info, Describe(hub.Players.Count(p => p.Connected), world.Players.Mode));
    }

    /// <summary>
    /// The server with <paramref name="players"/> connected, in <paramref name="mode"/>.
    /// </summary>
    ServerInfo Describe(int players, PlayerMode mode) => new(_name, SteamLobbyData.Version(), HubProtocol.Version, mode.OptionName(), players,
        _maxPlayers, _parity.Hash, _parity.ModFiles.Count());
}
