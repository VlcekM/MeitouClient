using System.Text;
using DiscordRPC;
using Meitou.Game.Multiplayer;

namespace Meitou.Game.Host;

/// <summary>
/// Publishes desktop activity through Discord's local pipe. The RPC client handles connection retries and resends its last presence on reconnect.
/// </summary>
sealed class DiscordPresence : IDisposable
{
    /// <summary>
    /// Public application ID for the Discord desktop client.
    /// </summary>
    readonly string _applicationId = Environment.GetEnvironmentVariable("MEITOU_DISCORD_APP_ID") ?? "1584090754047934666";

    /// <summary>
    /// Session time continues across loads, menu visits and reconnects.
    /// </summary>
    readonly Timestamps _started = Timestamps.Now;

    /// <summary>
    /// Owns the pipe worker only while sharing is enabled.
    /// </summary>
    DiscordRpcClient? _client;

    /// <summary>
    /// Next snapshot sample in monotonic milliseconds.
    /// </summary>
    long _nextUpdate;

    /// <summary>
    /// Stop trying after a local setup error. Discord being closed is handled by the worker.
    /// </summary>
    bool _failed;

    /// <summary>
    /// Both interactive render loops call this on the main thread. Turning sharing off clears the activity immediately.
    /// </summary>
    internal void Frame(GameHost host)
    {
        if (_failed || string.IsNullOrWhiteSpace(_applicationId) || host.WorldOptions.Headless || host.GameOptions.Server) return;

        try
        {
            if (!host.Config.DiscordPresence)
            {
                if (_client is not null) Dispose();
                return;
            }

            long now = Environment.TickCount64;
            if (now < _nextUpdate) return;

            _nextUpdate = now + 15000;
            if (_client is null)
            {
                _client = new DiscordRpcClient(_applicationId) { ShutdownOnly = true };
                _client.Initialize();
            }

            var (details, state) = Activity(host);
            _client.SetPresence(new RichPresence { Details = details, State = state, Timestamps = _started });
        }
        catch (Exception error)
        {
            _failed = true;
            Console.WriteLine($"discord   {error.Message}");
            Dispose();
        }
    }

    /// <summary>
    /// Avoid reading a world being replaced or publishing the background scene of the main menu.
    /// </summary>
    static (string Details, string? State) Activity(GameHost host)
    {
        if (host.Transitions.ActiveSceneLoad is not null) return (Loc.Tr("Loading"), null);
        if (host.TitleScreen.TitleVisible) return (Loc.Tr("Main menu"), null);
        if (host.Replays.InStandaloneReplay) return (Loc.Tr("Watching a replay"), host.Replays.ActiveSession?.Metadata.Name);
        if (host.Player.CharacterEditor.EditorOpen) return (Loc.Tr("Character creation"), null);

        string day = Loc.Tr("Day {1}", host.Session.Clock.Day);
        if (host.Replica is not null || host.ServerHub is not null) return Multiplayer(host, day);

        var members = host.Player.ActiveSquadMembers();
        bool fighting = host.Session.CurrentSnapshot.Characters.Any(c => c.InCombat && members.Contains(c.Id));
        string details = fighting ? Loc.Tr("In combat") : Exploration(host.Player);
        string state = members.Count == 1
            ? Loc.Tr("{1} - 1 squad member", day)
            : Loc.Tr("{1} - {2} squad members", day, members.Count);

        return (details, state);
    }

    /// <summary>
    /// Modded region names can exceed the RPC field's UTF-8 limit.
    /// </summary>
    static string Exploration(PlayerInterface player)
    {
        string area = player.BiomeBanner.CurrentArea();
        if (area.Length == 0) return Loc.Tr("Singleplayer");

        string details = Loc.Tr("Exploring {1}", area);
        return Encoding.UTF8.GetByteCount(details) <= 128 ? details : Loc.Tr("Singleplayer");
    }

    /// <summary>
    /// Only the host knows the configured cap. Seat zero on a dedicated server and absent players do not count.
    /// </summary>
    static (string Details, string State) Multiplayer(GameHost host, string day)
    {
        bool hosting = host.Servers.HostsServer || host.ServerHub is not null;
        int online = host.ServerHub is null
            ? ChatPings.HeldSeats(host.Replica).Count()
            : host.Session.CurrentSnapshot.Players.Count(p => !p.Away);
        int limit = host.Servers.HostsServer ? host.Player.MultiplayerDialog.Settings.MaxPlayers : host.GameOptions.MaxPlayers;
        string details = hosting ? Loc.Tr("Hosting a multiplayer game") : Loc.Tr("Multiplayer");
        string state = online == 1 && limit == 0
            ? Loc.Tr("1 player - {1}", day)
            : Loc.Tr("{1} players - {2}", limit > 0 ? $"{online}/{limit}" : online, day);

        return (details, state);
    }

    /// <summary>
    /// Clear the activity on exit or opt-out and release the pipe.
    /// </summary>
    public void Dispose()
    {
        var client = _client;
        _client = null;
        client?.Dispose();
        _nextUpdate = 0;
    }
}
