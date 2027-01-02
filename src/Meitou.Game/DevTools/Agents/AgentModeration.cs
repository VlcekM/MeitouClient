using System.Text;
using System.Text.Json;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// The server operator's moderation (docs/replication.md "Moderation"): on a <c>--server --listen</c> run, the control channel reports the server's
/// status, lists the players and the bans, kicks, bans, mutes and lifts them as the server itself, through the hub's own checks (the host and
/// malformed identities are refused), and announces a text to every player.
/// </summary>
sealed class AgentModeration(GameHost host)
{
    #region Commands

    /// <summary>
    /// Registers the commands with the control channel's command table.
    /// </summary>
    internal void Register(Action<string, string, string, Action<IReadOnlyList<string>, DevConsole>> add)
    {
        add("server-status", "server-status", "JSON of what a status page shows: the build's version, the connected players' names, the most players, "
            + "the game's day, clock and daytime, and whether the world is paused", ControlStatus);
        add("server-players", "server-players", "JSON of the server's players as its host and admins see them: seat, identity, name, faction, ping, "
            + "host, admin, connected, muted", ControlPlayers);
        add("server-bans", "server-bans [search]", "JSON of the server's bans in force, the newest first; a search keeps those whose name, identity, "
            + "reason or banner holds it", ControlBans);
        add("server-kick", "server-kick <identity>", "disconnects the player and refuses them for 10 minutes", Request(HostRequestKind.Kick));
        add("server-ban", "server-ban <identity> <minutes|0> [reason...] [--no-ip | --ip <address>]",
            "bans the identity (and its IP by default) for the minutes given (0: for good), written to the server's moderation file before the player "
            + "is disconnected", ControlBan);
        add("server-unban", "server-unban <identity>", "lifts the identity's ban", Request(HostRequestKind.Unban));
        add("server-granttitle", "server-granttitle <badge|\"custom title\"> <player|identity> [#RRGGBB]",
            "award a permanent built-in or custom chat title",
            (args, con) => Carry(con, HostRequestKind.GrantTitle, QuoteArgs(args)));
        add("server-revoketitle", "server-revoketitle <badge|\"custom title\"> <player|identity>",
            "remove a permanent built-in or custom chat title",
            (args, con) => Carry(con, HostRequestKind.RevokeTitle, QuoteArgs(args)));
        add("server-mute", "server-mute <identity> [duration|0]",
            "mutes the identity in text and voice chat (minutes, or Nm/Nh/Nd; 0 or omitted: permanent)", ControlMute);
        add("server-unmute", "server-unmute <identity>", "lifts the identity's mute", Request(HostRequestKind.Unmute));
        add("server-grantadmin", "server-grantadmin <identity>", "grants admin access to the identity without the password",
            Request(HostRequestKind.GrantAdmin));
        add("server-revokeadmin", "server-revokeadmin <identity>", "removes admin access from the identity",
            Request(HostRequestKind.RevokeAdmin));
        add("server-say", "server-say <text...>", "announces the text to every player as the server: a line in the chat no player can ignore and "
            + "a message on screen (a restart warning before an update)", ControlSay);
    }

    /// <summary>
    /// The <c>server-players</c> command (usage and help at its registration in <see cref="Register"/>).
    /// </summary>
    void ControlPlayers(IReadOnlyList<string> args, DevConsole con)
    {
        if (Hub(con) is not { } hub) return;

        PrintJson(con, w =>
        {
            w.WriteStartArray();
            foreach (var p in hub.Players) WritePlayer(w, p);
            w.WriteEndArray();
        });
    }

    /// <summary>
    /// The <c>server-status</c> command (usage and help at its registration in <see cref="Register"/>).
    /// </summary>
    void ControlStatus(IReadOnlyList<string> args, DevConsole con)
    {
        if (Hub(con) is not { } hub) return;

        PrintJson(con, w => WriteStatus(w, hub));
    }

    /// <summary>
    /// The <c>server-bans</c> command (usage and help at its registration in <see cref="Register"/>).
    /// </summary>
    void ControlBans(IReadOnlyList<string> args, DevConsole con)
    {
        if (Hub(con) is not { } hub) return;

        string search = string.Join(' ', args);
        PrintJson(con, w =>
        {
            w.WriteStartArray();
            foreach (var ban in hub.Bans.Where(b => b.Matches(search))) WriteBan(w, ban);
            w.WriteEndArray();
        });
    }

    /// <summary>
    /// The <c>server-ban</c> command (usage and help at its registration in <see cref="Register"/>).
    /// </summary>
    void ControlBan(IReadOnlyList<string> args, DevConsole con)
    {
        const string usage = "usage: server-ban <identity> <minutes|0> [reason...] [--no-ip | --ip <address>]";
        if (!Multiplayer.RconCommands.TryParseBanArgs(args, out string identity, out string minutes, out string reason, out string? option,
            out string error, usage))
        {
            con.Error(error);
            return;
        }

        Carry(con, HostRequestKind.Ban, Multiplayer.RconCommands.BanPayload(identity, minutes, reason, option));
    }

    /// <summary>
    /// The <c>server-mute</c> command (usage and help at its registration in <see cref="Register"/>).
    /// </summary>
    void ControlMute(IReadOnlyList<string> args, DevConsole con)
    {
        const string usage = "usage: server-mute <identity> [duration|0] (minutes, or Nm/Nh/Nd)";
        int minutes = 0;
        if (args.Count is < 1 or > 2 || (args.Count == 2 && !Multiplayer.RconCommands.TryParseMuteDuration(args[1], out minutes)))
        {
            con.Error(usage);
            return;
        }

        Carry(con, HostRequestKind.Mute, Multiplayer.RconCommands.MutePayload(args[0], minutes));
    }

    /// <summary>
    /// The <c>server-say</c> command (usage and help at its registration in <see cref="Register"/>).
    /// </summary>
    void ControlSay(IReadOnlyList<string> args, DevConsole con)
    {
        if (Hub(con) is not { } hub) return;

        var result = hub.Announce(string.Join(' ', args));
        if (result == HostResult.Ok) con.Print("announced");
        else con.Error($"server-say: {result}");
    }

    /// <summary>
    /// A command that carries out <paramref name="kind"/> for the one identity it is given.
    /// </summary>
    Action<IReadOnlyList<string>, DevConsole> Request(HostRequestKind kind) => (args, con) =>
    {
        if (args is [var identity]) Carry(con, kind, identity);
        else con.Error("usage: one identity (key_... or steam_...)");
    };

    #endregion

    #region Steps

    /// <summary>
    /// Carries out <paramref name="kind"/> with <paramref name="text"/> as the server and prints how it ended.
    /// </summary>
    void Carry(DevConsole con, HostRequestKind kind, string text)
    {
        if (Hub(con) is not { } hub) return;

        var result = hub.Moderate(kind, text);
        if (result == HostResult.Ok) con.Print($"{kind}: done");
        else con.Error($"{kind}: {result}");
    }

    /// <summary>
    /// The server's hub; null, with the error printed, in a run that is no server.
    /// </summary>
    ReplicationHub? Hub(DevConsole con)
    {
        if (host.ServerHub?.Hub is { } hub) return hub;

        con.Error("this run is no server (--server --listen)");
        return null;
    }

    /// <summary>
    /// Prints the JSON <paramref name="write"/> writes as the command's data.
    /// </summary>
    void PrintJson(DevConsole con, Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream)) write(w);

        host.AgentChannel.PrintData(con, Encoding.UTF8.GetString(stream.ToArray()));
    }

    /// <summary>
    /// The status object: a player who left keeps a seat but is not counted; <c>maxPlayers</c> 0 is no limit.
    /// </summary>
    void WriteStatus(Utf8JsonWriter w, ReplicationHub hub)
    {
        var clock = host.Session.Clock;

        w.WriteStartObject();
        w.WriteString("version", Host.Steamworks.SteamLobbyData.Version());
        w.WriteStartArray("players");
        foreach (var p in hub.Players.Where(p => p.Connected)) w.WriteStringValue(p.Name);
        w.WriteEndArray();
        w.WriteNumber("maxPlayers", host.GameOptions.MaxPlayers);
        w.WriteNumber("day", clock.Day);
        w.WriteString("clock", clock.TimeText);
        w.WriteBoolean("daytime", clock.IsDaytime);
        w.WriteBoolean("paused", host.Session.Simulation.IsPaused);
        w.WriteEndObject();
    }

    /// <summary>
    /// One player of the list, the one writer of it (the remote console's <c>players --json</c> too).
    /// </summary>
    internal static void WritePlayer(Utf8JsonWriter w, HostPlayer p)
    {
        w.WriteStartObject();
        w.WriteNumber("seat", p.Seat);
        w.WriteString("identity", p.PlayerId);
        w.WriteString("name", p.Name);
        w.WriteString("faction", p.Faction);
        w.WriteNumber("ping", p.PingMs);
        w.WriteBoolean("host", p.IsHost);
        w.WriteBoolean("admin", p.IsAdmin);
        w.WriteBoolean("connected", p.Connected);
        w.WriteBoolean("muted", p.Muted);
        w.WriteEndObject();
    }

    /// <summary>
    /// One ban of the list, its times in UTC (no end for a ban for good), the one writer of it (the remote console's <c>bans --json</c> too).
    /// </summary>
    internal static void WriteBan(Utf8JsonWriter w, HostBan ban)
    {
        w.WriteStartObject();
        w.WriteString("identity", ban.PlayerId);
        w.WriteString("name", ban.Name);
        if (ban.Ip is { Length: > 0 }) w.WriteString("ip", ban.Ip);
        w.WriteString("reason", ban.Reason);
        w.WriteString("by", ban.ByName);
        w.WriteString("at", new DateTime(ban.AtUtcTicks, DateTimeKind.Utc));
        if (ban.UntilUtcTicks > 0) w.WriteString("until", new DateTime(ban.UntilUtcTicks, DateTimeKind.Utc));
        w.WriteEndObject();
    }

    /// <summary>
    /// Joins console arguments, quoting any token that contains whitespace so multi-word titles and names stay intact.
    /// </summary>
    static string QuoteArgs(IReadOnlyList<string> args) =>
        string.Join(' ', args.Select(a => a.Any(char.IsWhiteSpace) ? "\"" + a + "\"" : a));

    #endregion
}
