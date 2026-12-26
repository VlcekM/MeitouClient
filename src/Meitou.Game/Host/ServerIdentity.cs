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
    /// Whether joining this server requires a password.
    /// </summary>
    readonly bool _passwordRequired;

    /// <summary>
    /// The last reading.
    /// </summary>
    ServerInfo _info;

    /// <summary>
    /// The clock at the last reading.
    /// </summary>
    long _readAt;

    /// <summary>
    /// The mode <c>--player-mode</c> asks for; null without it.
    /// </summary>
    readonly PlayerMode? _wanted;

    /// <summary>
    /// The world read last: until it ticks, the hub's command for <see cref="_wanted"/> is still to come.
    /// </summary>
    World? _world;

    /// <summary>
    /// The tick of <see cref="_world"/> at its first reading.
    /// </summary>
    long _firstTick;

    /// <summary>
    /// The identity of the server <paramref name="options"/> start, with the mods of <paramref name="parity"/>; nobody plays yet.
    /// </summary>
    public ServerIdentity(GameOptions options, ModParityManifest parity, bool passwordRequired = false)
    {
        string name = ServerText.CleanName(options.ServerName);
        _name = name.Length > 0 ? name : DefaultName;
        _maxPlayers = options.MaxPlayers;
        _parity = parity;
        _passwordRequired = passwordRequired;
        _wanted = options.PlayerMode;
        _info = Describe(0, _wanted ?? PlayerMode.SharedCoop);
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
        Volatile.Write(ref _info, Describe(hub.Players.Count(p => p.Connected), ModeOf(world)));
    }

    /// <summary>
    /// The mode of <paramref name="world"/>; until the world ticks after its first reading, the mode <c>--player-mode</c> puts it in where the
    /// world may change to it: the hub asks for it in its first frame and the next tick carries it out, so the server never names a mode it is
    /// about to leave (the list service asks in that first second).
    /// </summary>
    PlayerMode ModeOf(World world)
    {
        if (!ReferenceEquals(world, _world)) (_world, _firstTick) = (world, world.Tick);

        var mode = world.Players.Mode;
        if (world.Tick != _firstTick || _wanted is not { } wanted) return mode;

        return mode.MayBecome(wanted) ? wanted : mode;
    }

    /// <summary>
    /// The server with <paramref name="players"/> connected, in <paramref name="mode"/>.
    /// </summary>
    ServerInfo Describe(int players, PlayerMode mode) => new(_name, SteamLobbyData.Version(), HubProtocol.Version, mode.OptionName(), players,
        _maxPlayers, _parity.Hash, _parity.ModFiles.Count())
    {
        PasswordRequired = _passwordRequired,
    };
}
