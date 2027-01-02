using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Meitou.Game.DevTools.Agents;
using Meitou.Game.Host;
using Meitou.Game.Host.Steamworks;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Operator commands executed over Source RCON (<see cref="RconServer"/>, docs/dedicated-server.md "RCON") and the web console: server
/// administration (status, players, bans, warnings, moderation with name or identity lookup, announcements, saves, loads and graceful stop), the cheats
/// (<see cref="RconCheats"/>) and the world edits (<see cref="RconWorldEdits"/>), separate from the debug control channel. Always called on the frame
/// thread.
/// </summary>
/// <param name="host">The game.</param>
/// <param name="hostActions">The server's save, load and moderation actions.</param>
/// <param name="clockPolicy">The server's clock policy, for <c>speed</c> (null: none).</param>
sealed class RconCommands(GameHost host, ServerHostActions hostActions, ServerClockPolicy? clockPolicy = null)
{
    #region Dispatch

    /// <summary>
    /// Help lines for every RCON command, in display order.
    /// </summary>
    static readonly (string Name, string Usage, string Summary)[] HelpEntries =
    [
        ("help", "help [command]", "list commands or show one command's usage"),
        ("status", "status [--json]", "server version, connected players, game day/clock and pause state"),
        ("players", "players [--json [--total]]", "list all seats, optionally with the server's total distinct logins"),
        ("economy", "economy [gdp [--faction <name-or-id>]] [--days <1-30>] [--json]",
            "show economy stats, inflows/outflows, reconciliation, wealth, trading volume, item cashflows and alerts"),
        ("bans", "bans [search] [--json]", "list active bans, optionally filtered by text"),
        ("warnings", "warnings [player|identity] [--json]", "list every warning, newest first, or one player's"),
        ("arena", "arena [create|rules|schedule|draw|swap|remove|npc|start|pause|resume|replay|win|dq|cancel]", "view or run a Hub tournament"),
        ("say", "say <text...>", "announce text to every player in chat and on screen"),
        ("tell", "tell <player|identity> <text...>", "send a private server message to one online player (alias: whisper)"),
        ("channels", "channels [--json | add | set | delete | allow-players | global-opt-out | reload]",
            "manage persistent custom chat channels and Global chat opt-out"),
        ("kick", "kick <player|identity>", "disconnect a player and refuse joins for 10 minutes"),
        ("ban", "ban <player|identity> <minutes|0> [reason...] [--no-ip | --ip <address>]",
            "ban a player by identity and IP for N minutes (0: permanent)"),
        ("unban", "unban <player|identity|ip>", "lift an active ban"),
        ("warn", "warn <player|identity> <reason...>", "warn a player: shown now or at their next join until they type 'I understand'"),
        ("granttitle", "granttitle <badge|\"custom title\"> <player|identity> [#RRGGBB]", "award a permanent built-in or custom chat title"),
        ("revoketitle", "revoketitle <badge|\"custom title\"> <player|identity>", "remove a permanent built-in or custom chat title"),
        ("mute", "mute <player|identity> [duration|0]",
            "mute a player in text and voice chat (minutes, or Nm/Nh/Nd; 0 or omitted: permanent)"),
        ("unmute", "unmute <player|identity>", "unmute a player in chat"),
        ("grantadmin", "grantadmin <player|identity>", "make a player an admin without the password"),
        ("revokeadmin", "revokeadmin <player|identity>", "remove a player's admin access"),
        ("unstuck", "unstuck <player|identity> [character|--all] [--release]",
            "relocate a player's selected, named or all living characters to a safe spot (--release also frees imprisoned characters)"),
        ("saves", "saves [--json]", "list available saves on the server"),
        ("save", "save [name]", "save the world (default: quicksave) and wait until written"),
        ("load", "load [name]", "load a save (default: quicksave)"),
        ("import", "import [name] [--reset-positions] [--no-buildings] [--no-research] [--no-dead-npcs] [--no-relations]",
            "import a save into a fresh world (default: quicksave, keeping buildings, research, dead NPCs and relations)"),
        ("stop", "stop [--in <minutes> [reason...]] | stop cancel",
            "save the world and shut the server down cleanly, now or after a countdown announced to the players"),
    ];

    /// <summary>
    /// The cheats on characters and player factions.
    /// </summary>
    readonly RconCheats _cheats = new(() => Scope(host));

    /// <summary>
    /// The edits of the world as a whole.
    /// </summary>
    readonly RconWorldEdits _edits = new(() => Scope(host), () => host.Session.Clock, clockPolicy, host.ActiveGround,
        word => host.DevConsoleHost.ForceSimWeather(word));

    /// <summary>
    /// The clans' members and coalitions.
    /// </summary>
    readonly RconMembers _members = new(() => host.ServerHub?.Hub, () => Scope(host));

    /// <summary>
    /// Characters' names, ages and looks.
    /// </summary>
    readonly RconLooks _looks = new(() => Scope(host));

    /// <summary>
    /// The read-only commands of those groups, which <see cref="Audit"/> does not record.
    /// </summary>
    static readonly string[] Queries = ["characters", "npcs", "towns", "buildings", "clans", "coalitions", "looks", "raids", "raidcatalog"];

    /// <summary>
    /// Records a cheat or world edit that was carried out (the web console's history, docs/dedicated-server.md "History"); null: none.
    /// </summary>
    internal Action<World, string>? Audit { get; set; }

    /// <summary>
    /// Whether an operator <c>stop</c> command has finished saving and the server loop should exit.
    /// </summary>
    public bool StopRequested { get; private set; }

    /// <summary>
    /// Executes one RCON command line and delivers its reply via <paramref name="reply"/> (immediately or once a deferred save completes).
    /// </summary>
    public void Execute(string line, Action<string> reply) => Execute(line, reply, log: true);

    /// <summary>
    /// The dashboard polls read-only lists frequently. Keep those refreshes out of the server log.
    /// </summary>
    internal void Execute(string line, Action<string> reply, bool log)
    {
        string trimmed = line.Trim();
        if (trimmed.Length == 0)
        {
            reply("");
            return;
        }

        string cmd = FirstWord(trimmed).ToLowerInvariant();
        string rest = trimmed.Length > cmd.Length ? trimmed[cmd.Length..].TrimStart() : "";
        if (log) Console.WriteLine($"rcon      cmd: {RedactForLog(cmd, trimmed)}");

        switch (cmd)
        {
            case "help":
                reply(Help(rest));
                return;
            case "arena":
                reply(Arena(rest));
                return;
            case "say":
                reply(Say(rest));
                return;
            case "tell":
            case "whisper":
                reply(Tell(rest));
                return;
            case "channels":
                reply(Channels(rest));
                return;
            case "granttitle":
                reply(Award(rest, HostRequestKind.GrantTitle));
                return;
            case "revoketitle":
                reply(Award(rest, HostRequestKind.RevokeTitle));
                return;
            case "save":
                BeginSave(Unquote(rest), reply, stopAfter: false);
                return;
            case "load":
                reply(Load(Unquote(rest)));
                return;
            case "stop":
                Stop(Tokenize(rest), reply);
                return;
        }

        var args = Tokenize(rest);
        if (TryCheat(cmd, args, out string cheated))
        {
            bool failed = cheated.StartsWith("error", StringComparison.Ordinal) || cheated.StartsWith("usage", StringComparison.Ordinal);
            bool preview = cmd == "raidcleanup" && args.Contains("--dry-run");
            if (!failed && !preview && !Queries.Contains(cmd) && host.LocalWorld is { } world) Audit?.Invoke(world, trimmed);
            reply(cheated);
            return;
        }

        reply(cmd switch
        {
            "status" => Status(args),
            "players" => Players(args),
            "economy" => Economy(args),
            "bans" => Bans(args),
            "warnings" => Warnings(args),
            "saves" => Saves(args),
            "import" => Import(args),
            "kick" => ModerateTarget(args, HostRequestKind.Kick, "kick <player|identity>"),
            "mute" => Mute(args),
            "unmute" => ModerateTarget(args, HostRequestKind.Unmute, "unmute <player|identity>"),
            "grantadmin" => ModerateTarget(args, HostRequestKind.GrantAdmin, "grantadmin <player|identity>"),
            "revokeadmin" => ModerateTarget(args, HostRequestKind.RevokeAdmin, "revokeadmin <player|identity>"),
            "ban" => Ban(args),
            "warn" => Warn(args),
            "unban" => Unban(args),
            "unstuck" => Unstuck(args),
            _ => $"unknown command '{cmd}' (try 'help')",
        });
    }

    /// <summary>
    /// Runs <paramref name="cmd"/> when it is a cheat, a world edit or a members' command: false for any other. A cheat that throws replies with the error and leaves the
    /// server running (its operator step has put the table back between ticks).
    /// </summary>
    bool TryCheat(string cmd, List<string> args, out string reply)
    {
        try
        {
            return _cheats.TryRun(cmd, args, out reply) || _edits.TryRun(cmd, args, out reply) || _members.TryRun(cmd, args, out reply)
                || _looks.TryRun(cmd, args, out reply);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or KeyNotFoundException or NullReferenceException
            or IndexOutOfRangeException)
        {
            Console.WriteLine($"rcon      {cmd} failed: {e}");
            reply = $"error: {cmd} failed: {e.Message}";
            return true;
        }
    }

    #endregion

    #region Queries and announcements

    /// <summary>
    /// Marshal tournament commands onto the same authoritative queue as in-game administration.
    /// </summary>
    string Arena(string action)
    {
        if (host.LocalWorld is not { } world || world.Projects.Arena is not { } arena) return "error: arena unavailable";
        if (action.Length == 0) return JsonSerializer.Serialize(arena.Board);
        if (action.Length > 128 || action.Any(char.IsControl)) return "error: invalid arena command";
        if (action != "cancel" && arena.Board == null) return "error: arena closed";

        host.Session.Enqueue(new Simulation.Progression.ArenaAdmin(action) { Tick = host.Session.CommandTick });
        Audit?.Invoke(world, "arena " + action);
        return "queued";
    }

    /// <summary>
    /// The <c>help</c> command: all commands or one matching <paramref name="topic"/>.
    /// </summary>
    static string Help(string topic)
    {
        var entries = HelpEntries
            .Concat(RconMembers.HelpEntries)
            .Concat(RconLooks.HelpEntries)
            .Concat(RconCheats.HelpEntries)
            .Concat(RconWorldEdits.HelpEntries)
            .ToArray();
        if (topic.Length > 0)
        {
            string wanted = FirstWord(topic).ToLowerInvariant();
            var match = Array.Find(entries, e => e.Name == wanted);
            return match.Name is not null ? $"{match.Usage}\n  {match.Summary}" : $"unknown command '{wanted}'";
        }

        var sb = new StringBuilder();
        foreach (var (_, usage, summary) in entries) sb.AppendLine($"{usage} - {summary}");
        sb.AppendLine("<who> = <player> [--char <name> | --all] (their selection without either) or --id <c:slot.gen> (see 'characters' or 'npcs')");
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The <c>status</c> command: human-readable summary or JSON with <c>--json</c>.
    /// </summary>
    string Status(List<string> args)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";

        var clock = host.Session.Clock;
        string version = SteamLobbyData.Version();
        string[] online = [.. hub.Players.Where(p => p.Connected).Select(p => p.Name)];
        int maxPlayers = host.GameOptions.MaxPlayers;
        bool paused = host.Session.Simulation.IsPaused;

        if (args.Contains("--json")) return StatusJson(version, online, maxPlayers, clock.Day, clock.TimeText, clock.IsDaytime, paused);

        string cap = maxPlayers > 0 ? $"/{maxPlayers}" : "";
        string names = online.Length > 0 ? $" ({string.Join(", ", online)})" : "";
        string pauseText = paused ? " [PAUSED]" : "";
        string stopText = _countdown is { } countdown ? $"\nstopping in {countdown.LeftText}" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"version: {version}\nplayers: {online.Length}{cap}{names}\ntime: day {clock.Day} {clock.TimeText}{(clock.IsDaytime ? " day" : " night")}{pauseText}{stopText}");
    }

    /// <summary>
    /// JSON representation of <see cref="Status"/>, matching the control channel's <c>server-status</c> schema.
    /// </summary>
    static string StatusJson(string version, string[] online, int maxPlayers, long day, string clock, bool daytime, bool paused) =>
        WriteJson(w =>
        {
            w.WriteStartObject();
            w.WriteString("version", version);
            w.WriteStartArray("players");
            foreach (string name in online) w.WriteStringValue(name);
            w.WriteEndArray();
            w.WriteNumber("maxPlayers", maxPlayers);
            w.WriteNumber("day", day);
            w.WriteString("clock", clock);
            w.WriteBoolean("daytime", daytime);
            w.WriteBoolean("paused", paused);
            w.WriteEndObject();
        });

    /// <summary>
    /// The <c>players</c> command: all seats with identity, faction, connection/ping and mute state.
    /// </summary>
    string Players(List<string> args)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";

        var players = hub.Players;
        if (args.Contains("--json"))
        {
            try
            {
                return PlayersJson(players, args.Contains("--total") ? host.ServerHub?.TotalPlayers ?? players.Count : null);
            }
            catch (IOException)
            {
                return "error: could not read player history";
            }
        }

        if (players.Count == 0) return "no players";

        var sb = new StringBuilder();
        foreach (var p in players)
        {
            string state = p.Connected ? $"{p.PingMs}ms" : "away";
            string flags = (p.IsHost ? " [host]" : p.IsAdmin ? " [admin]" : "") + (p.Muted ? " [muted]" : "");
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"#{p.Seat} {p.Name} ({p.PlayerId}) faction={p.Faction} {state}{flags}"));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The <c>economy</c> command: read-only server economy report in plain text or JSON (<c>--json</c>), over 1 to 30 real days (default 7).
    /// </summary>
    string Economy(List<string> args)
    {
        if (host.ServerHub?.Economy is not { } economy) return "error: economy monitoring is not running";

        const string usage = "usage: economy [gdp [--faction <name-or-id>]] [--days <1-30>] [--json]";
        bool gdp = args.Count > 0 && args[0].Equals("gdp", StringComparison.OrdinalIgnoreCase);
        if (gdp) args.RemoveAt(0);

        bool json = RconTargets.TakeFlag(args, "--json");
        int days = 7;
        if (!RconTargets.TakeOption(args, "--days", out string? daysText, out string error)) return $"error: {error}";
        if (daysText is not null && (!int.TryParse(daysText, NumberStyles.Integer, CultureInfo.InvariantCulture, out days)
            || days is < 1 or > Administration.EconomyStore.RetentionDays))
            return usage;

        string? faction = null;
        if (gdp && !RconTargets.TakeOption(args, "--faction", out faction, out error)) return $"error: {error}";
        if (args.Count > 0) return usage;
        if (gdp) return economy.ReportGdp(days, faction, json);

        return json ? economy.ReportJson(days) : economy.ReportText(days);
    }

    /// <summary>
    /// Keep the control channel's array schema unless the caller requests the server-wide total alongside it.
    /// </summary>
    static string PlayersJson(IReadOnlyList<HostPlayer> players, long? total) =>
        WriteJson(w =>
        {
            if (total.HasValue)
            {
                w.WriteStartObject();
                w.WriteNumber("total", total.Value);
                w.WritePropertyName("players");
            }

            w.WriteStartArray();
            foreach (var p in players) AgentModeration.WritePlayer(w, p);
            w.WriteEndArray();

            if (total.HasValue) w.WriteEndObject();
        });

    /// <summary>
    /// The <c>bans</c> command: active bans matching an optional search string.
    /// </summary>
    string Bans(List<string> args)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";

        bool json = args.Remove("--json");
        string search = string.Join(' ', args);
        HostBan[] bans = [.. hub.Bans.Where(b => b.Matches(search))];
        if (json) return BansJson(bans);
        if (bans.Length == 0) return "no bans";

        var sb = new StringBuilder();
        foreach (var ban in bans)
        {
            string until = ban.UntilUtcTicks > 0
                ? string.Create(CultureInfo.InvariantCulture, $"until {new DateTime(ban.UntilUtcTicks, DateTimeKind.Utc):yyyy-MM-dd HH:mm} UTC")
                : "permanent";
            string who = ban.Ip is { Length: > 0 } ? $"{ban.PlayerId}, ip {ban.Ip}" : ban.PlayerId;
            string reason = ban.Reason.Length > 0 ? $": {ban.Reason}" : "";
            sb.AppendLine($"{ban.Name} ({who}) {until} by {ban.ByName}{reason}");
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// JSON representation of <see cref="Bans"/>, matching the control channel's <c>server-bans</c> schema.
    /// </summary>
    static string BansJson(HostBan[] bans) =>
        WriteJson(w =>
        {
            w.WriteStartArray();
            foreach (var ban in bans) AgentModeration.WriteBan(w, ban);
            w.WriteEndArray();
        });

    /// <summary>
    /// The <c>warnings</c> command: every warning, the newest first, or those of one player (an identity, or a name of a seat or of a warning).
    /// </summary>
    string Warnings(List<string> args)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";

        bool json = args.Remove("--json");
        if (args.Count > 1) return "usage: warnings [player|identity] [--json]";

        IEnumerable<HostWarning> warnings = hub.Warnings;
        if (args.Count == 1)
        {
            if (!ResolveWarned(hub, args[0], out string identity, out string error)) return $"error: {error}";
            warnings = warnings.Where(w => w.PlayerId == identity);
        }

        HostWarning[] shown = [.. warnings];
        if (json) return WarningsJson(shown);

        return shown.Length == 0 ? "no warnings" : string.Join('\n', shown.Select(WarningLine));
    }

    /// <summary>
    /// One warning as the <c>warnings</c> command lists it.
    /// </summary>
    static string WarningLine(HostWarning w)
    {
        string seen = w.SeenUtcTicks > 0 ? "confirmed " + UtcText(w.SeenUtcTicks) : "not confirmed";
        string at = UtcText(w.AtUtcTicks);
        return string.Create(CultureInfo.InvariantCulture, $"#{w.Id} {w.Name} ({w.PlayerId}) {at} by {w.ByName}, {seen}: {w.Reason}");
    }

    /// <summary>
    /// A UTC time in ticks as the moderation lists print it.
    /// </summary>
    static string UtcText(long utcTicks) =>
        string.Create(CultureInfo.InvariantCulture, $"{new DateTime(utcTicks, DateTimeKind.Utc):yyyy-MM-dd HH:mm} UTC");

    /// <summary>
    /// JSON representation of <see cref="Warnings"/>.
    /// </summary>
    static string WarningsJson(HostWarning[] warnings) =>
        WriteJson(w =>
        {
            w.WriteStartArray();
            foreach (var warning in warnings)
            {
                w.WriteStartObject();
                w.WriteNumber("id", warning.Id);
                w.WriteString("identity", warning.PlayerId);
                w.WriteString("name", warning.Name);
                w.WriteString("reason", warning.Reason);
                w.WriteString("by", warning.ByName);
                w.WriteString("at", new DateTime(warning.AtUtcTicks, DateTimeKind.Utc));
                if (warning.SeenUtcTicks > 0) w.WriteString("seen", new DateTime(warning.SeenUtcTicks, DateTimeKind.Utc));
                w.WriteEndObject();
            }

            w.WriteEndArray();
        });

    /// <summary>
    /// The <c>say</c> command: broadcasts <paramref name="text"/> to every player as the server.
    /// </summary>
    string Say(string text)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";
        if (text.Length == 0) return "usage: say <text...>";

        var result = hub.Announce(text);
        return result == HostResult.Ok ? "announced" : $"error: {result}";
    }

    /// <summary>
    /// The <c>tell</c> / <c>whisper</c> command: sends <paramref name="rest"/>'s message privately to one online player as the server.
    /// </summary>
    string Tell(string rest)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";
        if (!SplitFirstArg(rest, out string target, out string text)) return "usage: tell <player|identity> <text...>";
        if (!ResolvePlayer(hub, target, out string identity, out string error)) return $"error: {error}";

        var result = hub.Tell(identity, text);
        if (result == HostResult.NoSuchPlayer) return $"error: player '{target}' is not online";
        return result == HostResult.Ok ? $"sent ({identity})" : $"error: {result}";
    }

    /// <summary>
    /// The <c>channels</c> command: lists or edits persistent custom chat channels and Global opt-out.
    /// </summary>
    string Channels(string args)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";

        return hub.ChatChannelsRcon(args);
    }

    /// <summary>
    /// The <c>saves</c> command: lists available saves on the server.
    /// </summary>
    string Saves(List<string> args)
    {
        var saves = hostActions.Saves();
        if (args.Contains("--json")) return SavesJson(saves);
        if (saves.Count == 0) return "no saves";

        var sb = new StringBuilder();
        foreach (var save in saves)
        {
            var modified = new DateTime(save.SavedUtcTicks, DateTimeKind.Utc);
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{save.Name}  ({modified:yyyy-MM-dd HH:mm} UTC)"));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// JSON representation of <see cref="Saves"/>.
    /// </summary>
    static string SavesJson(IReadOnlyList<HostSave> saves) =>
        WriteJson(w =>
        {
            w.WriteStartArray();
            foreach (var save in saves)
            {
                w.WriteStartObject();
                w.WriteString("name", save.Name);
                w.WriteString("modifiedUtc", new DateTime(save.SavedUtcTicks, DateTimeKind.Utc));
                w.WriteEndObject();
            }

            w.WriteEndArray();
        });

    #endregion

    #region Moderation

    /// <summary>
    /// The hub checks the title and resolves a player name or identity for every administration path.
    /// </summary>
    string Award(string rest, HostRequestKind kind)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";

        var result = hub.Moderate(kind, rest);
        return result == HostResult.Ok ? "done" : $"error: {result}";
    }

    /// <summary>
    /// Runs a single-target moderation command (<c>kick</c>, <c>mute</c>, <c>unmute</c>) resolving player name or identity.
    /// </summary>
    string ModerateTarget(List<string> args, HostRequestKind kind, string usage)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";
        if (args.Count != 1) return $"usage: {usage}";
        if (!ResolvePlayer(hub, args[0], out string identity, out string error)) return $"error: {error}";

        var result = hub.Moderate(kind, identity);
        return result == HostResult.Ok ? $"{kind.ToString().ToLowerInvariant()}: done ({identity})" : $"error: {result}";
    }

    /// <summary>
    /// The <c>mute</c> command: mutes a player in text and voice chat, permanently or for the given duration (minutes, or Nm/Nh/Nd; 0: permanent).
    /// </summary>
    string Mute(List<string> args)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";
        if (args.Count is < 1 or > 2) return "usage: mute <player|identity> [duration|0]";
        if (!ResolvePlayer(hub, args[0], out string identity, out string error)) return $"error: {error}";

        int minutes = 0;
        if (args.Count == 2 && !TryParseMuteDuration(args[1], out minutes))
            return "usage: mute <player|identity> [duration|0] (minutes, or Nm/Nh/Nd)";

        string payload = MutePayload(identity, minutes);
        var result = hub.Moderate(HostRequestKind.Mute, payload);
        if (result != HostResult.Ok) return $"error: {result}";

        return minutes > 0
            ? string.Create(CultureInfo.InvariantCulture, $"mute: done ({identity}, {minutes} min)")
            : $"mute: done ({identity})";
    }

    /// <summary>
    /// Parses a mute duration as non-negative integer minutes, optionally suffixed with <c>m</c>, <c>h</c>, or <c>d</c>.
    /// </summary>
    internal static bool TryParseMuteDuration(string text, out int minutes)
    {
        minutes = 0;
        string s = text.Trim();
        if (s.Length == 0) return false;

        int scale = 1;
        char last = char.ToLowerInvariant(s[^1]);
        if (last is 'm' or 'h' or 'd')
        {
            scale = last switch { 'h' => 60, 'd' => 24 * 60, _ => 1 };
            s = s[..^1];
        }

        if (!long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out long value)) return false;

        long total = value * scale;
        if (total < 0 || total > int.MaxValue) return false;

        minutes = (int)total;
        return true;
    }

    /// <summary>
    /// Formats a <see cref="HostRequestKind.Mute"/> request payload.
    /// </summary>
    internal static string MutePayload(string identity, int minutes) =>
        minutes == 0 ? identity : string.Create(CultureInfo.InvariantCulture, $"{identity}\n{minutes}");

    /// <summary>
    /// The <c>ban</c> command: resolves player name or identity, then bans by identity and IP by default for the given minutes (0: permanent).
    /// </summary>
    string Ban(List<string> args)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";
        if (!TryParseBanArgs(args, out string target, out string minutes, out string reason, out string? option, out string parseError))
            return parseError;
        if (!ResolvePlayer(hub, target, out string identity, out string error)) return $"error: {error}";

        string payload = BanPayload(identity, minutes, reason, option);
        var result = hub.Moderate(HostRequestKind.Ban, payload);
        return result == HostResult.Ok ? $"ban: done ({identity})" : $"error: {result}";
    }

    /// <summary>
    /// Parses <c>&lt;target&gt; &lt;minutes|0&gt; [reason...] [--no-ip | --ip &lt;address&gt;]</c> for RCON <c>ban</c> and control <c>server-ban</c>.
    /// </summary>
    internal static bool TryParseBanArgs(IReadOnlyList<string> args, out string target, out string minutes, out string reason, out string? option,
        out string error, string usage = "usage: ban <player|identity> <minutes|0> [reason...] [--no-ip | --ip <address>]")
    {
        (target, minutes, reason, option, error) = ("", "", "", null, "");
        bool noIp = false;
        string? ip = null;
        var positional = new List<string>(args.Count);
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (arg == "--no-ip") noIp = true;
            else if (arg == "--ip")
            {
                if (i + 1 >= args.Count || ip is not null)
                {
                    error = usage;
                    return false;
                }

                ip = args[++i];
            }
            else positional.Add(arg);
        }

        if (positional.Count < 2 || (noIp && ip is not null))
        {
            error = usage;
            return false;
        }

        target = positional[0];
        minutes = positional[1];
        reason = string.Join(' ', positional.Skip(2));
        option = noIp ? "noip" : ip is not null ? "ip:" + ip : null;
        return true;
    }

    /// <summary>
    /// Formats a <see cref="HostRequestKind.Ban"/> request payload.
    /// </summary>
    internal static string BanPayload(string identity, string minutes, string reason, string? option) =>
        option is null ? identity + "\n" + minutes + "\n" + reason : identity + "\n" + minutes + "\n" + reason + "\n" + option;

    /// <summary>
    /// The <c>warn</c> command: resolves player name or identity, then warns them with the reason (required).
    /// </summary>
    string Warn(List<string> args)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";
        if (args.Count < 2) return "usage: warn <player|identity> <reason...>";
        if (!ResolvePlayer(hub, args[0], out string identity, out string error)) return $"error: {error}";

        var result = hub.Moderate(HostRequestKind.Warn, identity + "\n" + string.Join(' ', args.Skip(1)));
        return result == HostResult.Ok ? $"warn: done ({identity})" : $"error: {result}";
    }

    /// <summary>
    /// The <c>unban</c> command: lifts a ban by identity, unambiguous banned player name, or banned IP address.
    /// </summary>
    string Unban(List<string> args)
    {
        if (Hub() is not { } hub) return "error: server hub is not running";
        if (args.Count != 1) return "usage: unban <player|identity|ip>";
        if (!ResolveBan(hub, args[0], out string identity, out string error)) return $"error: {error}";

        var result = hub.Moderate(HostRequestKind.Unban, identity);
        return result == HostResult.Ok ? $"unban: done ({identity})" : $"error: {result}";
    }

    /// <summary>
    /// The <c>unstuck</c> command: immediately relocates a player's selected, named or all living characters to a safe walkable spot. With
    /// <c>--release</c>, also releases imprisoned characters (including orphaned holds whose cage is gone).
    /// </summary>
    string Unstuck(List<string> args)
    {
        bool release = RconTargets.TakeFlag(args, "--release");
        if (args.Count is < 1 or > 2) return "usage: unstuck <player|identity> [character|--all] [--release]";

        var world = host.LocalSession.World;
        if (world.SystemOf<PlayerSystem>() is not { } players) return "error: player system is not available";
        if (!RconTargets.Seat(world, args[0], out var seat, out string error)) return $"error: {error}";

        string? filter = args.Count > 1 ? args[1] : null;
        bool all = string.Equals(filter, "--all", StringComparison.OrdinalIgnoreCase);
        if (!RconTargets.Members(world, seat, all ? null : filter, all, living: filter is null ? null : true, out var targets, out error))
            return $"error: {error}";

        var results = players.UnstuckNow(world, targets, release);
        var sb = new StringBuilder();
        foreach (var r in results)
        {
            if (r.Moved)
            {
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{r.Name}: ({r.From.X:0.#}, {r.From.Y:0.#}, {r.From.Z:0.#}) -> ({r.To.X:0.#}, {r.To.Y:0.#}, {r.To.Z:0.#})"));
            }
            else
            {
                sb.AppendLine($"{r.Name}: skipped ({r.Error})");
            }
        }

        return sb.Length > 0 ? sb.ToString().TrimEnd() : "no characters unstuck";
    }

    /// <summary>
    /// Resolves <paramref name="query"/> as an explicit identity (<c>key_...</c> / <c>steam_...</c>) or an unambiguous player name in
    /// <see cref="ReplicationHub.Players"/>.
    /// </summary>
    internal static bool ResolvePlayer(ReplicationHub hub, string query, out string identity, out string error)
    {
        if (IsIdentity(query))
        {
            (identity, error) = (query, "");
            return true;
        }

        HostPlayer[] matches = [.. hub.Players.Where(p => string.Equals(p.Name, query, StringComparison.OrdinalIgnoreCase))];
        return PickSingle(query, "player", [.. matches.Select(m => m.PlayerId)], out identity, out error);
    }

    /// <summary>
    /// Resolves <paramref name="query"/> as an explicit identity, an unambiguous player name, or a banned IP address in <see cref="ReplicationHub.Bans"/>.
    /// </summary>
    static bool ResolveBan(ReplicationHub hub, string query, out string identity, out string error)
    {
        if (IsIdentity(query))
        {
            (identity, error) = (query, "");
            return true;
        }

        string? parsedIp = HubModeration.ParseBanIp(query);
        HostBan[] matches = [.. hub.Bans.Where(b =>
            string.Equals(b.Name, query, StringComparison.OrdinalIgnoreCase)
            || (parsedIp is not null && HubModeration.ParseBanIp(b.Ip) == parsedIp))];
        return PickSingle(query, "ban", [.. matches.Select(m => m.PlayerId)], out identity, out error);
    }

    /// <summary>
    /// Resolves <paramref name="query"/> as an explicit identity or an unambiguous name of a seat (<see cref="ReplicationHub.Players"/>) or of a warned
    /// player (<see cref="ReplicationHub.Warnings"/>, for one not seated since the load).
    /// </summary>
    static bool ResolveWarned(ReplicationHub hub, string query, out string identity, out string error)
    {
        if (IsIdentity(query))
        {
            (identity, error) = (query, "");
            return true;
        }

        var seated = hub.Players.Where(p => string.Equals(p.Name, query, StringComparison.OrdinalIgnoreCase)).Select(p => p.PlayerId);
        var warned = hub.Warnings.Where(w => string.Equals(w.Name, query, StringComparison.OrdinalIgnoreCase)).Select(w => w.PlayerId);
        return PickSingle(query, "player", [.. seated.Concat(warned)], out identity, out error);
    }

    /// <summary>
    /// Accepts a single matching identity or returns a clear not-found / ambiguous error listing the candidates.
    /// </summary>
    internal static bool PickSingle(string query, string noun, string[] ids, out string identity, out string error)
    {
        string[] unique = [.. ids.Distinct(StringComparer.Ordinal)];
        if (unique.Length == 1)
        {
            (identity, error) = (unique[0], "");
            return true;
        }

        identity = "";
        error = unique.Length == 0
            ? $"no {noun} matching '{query}'"
            : $"ambiguous {noun} '{query}'; use identity: {string.Join(", ", unique)}";
        return false;
    }

    /// <summary>
    /// Whether <paramref name="value"/> looks like a player identity (<c>key_...</c> or <c>steam_...</c>).
    /// </summary>
    static bool IsIdentity(string value) =>
        value.StartsWith("key_", StringComparison.Ordinal) || value.StartsWith("steam_", StringComparison.Ordinal);

    #endregion

    #region Save, load and stop

    /// <summary>
    /// Maximum time an RCON <c>save</c> or <c>stop</c> waits for the save worker to finish.
    /// </summary>
    static readonly TimeSpan SaveTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Brief delay after sending the <c>stopping</c> reply so the TCP write flushes before the process exits.
    /// </summary>
    static readonly TimeSpan StopFlushDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Active deferred save or stop command waiting for <see cref="GameSaves"/> to finish writing.
    /// </summary>
    PendingSave? _pendingSave;

    /// <summary>
    /// The announced stop that is running down; null: none.
    /// </summary>
    StopCountdown? _countdown;

    /// <summary>
    /// Clock timestamp when the <c>stopping</c> reply was sent and the shutdown flush timer began (0: not stopping).
    /// </summary>
    long _stoppingSince;

    /// <summary>
    /// Tracks an in-flight RCON <c>save</c> or <c>stop</c> until the write finishes on disk.
    /// </summary>
    sealed class PendingSave(string label, Action<string> reply, bool stopAfter, long startedAt)
    {
        /// <summary>
        /// Save slot label shown in the reply.
        /// </summary>
        public string Label { get; } = label;

        /// <summary>
        /// Callback delivering the RCON reply once the save finishes.
        /// </summary>
        public Action<string> Reply { get; } = reply;

        /// <summary>
        /// Whether the server should shut down once the save completes.
        /// </summary>
        public bool StopAfter { get; } = stopAfter;

        /// <summary>
        /// Clock timestamp when the save was queued.
        /// </summary>
        public long StartedAt { get; } = startedAt;

        /// <summary>
        /// Frames observed after <see cref="GameSaves.Busy"/> cleared so <c>TakeSaveNotices</c> has recorded the save for Continue.
        /// </summary>
        public int SettledFrames { get; set; }
    }

    /// <summary>
    /// Advances any pending <c>save</c> or <c>stop</c> command once per frame on the main thread.
    /// </summary>
    public void Tick()
    {
        if (_stoppingSince != 0 && Stopwatch.GetElapsedTime(_stoppingSince) >= StopFlushDelay)
        {
            StopRequested = true;
            return;
        }

        StepCountdown();
        if (_pendingSave is not { } pending) return;

        bool queued = host.Saves.QuickSaveRequested || host.Saves.SaveRequestedFolder is not null || host.Saves.HostSaveRequested is not null;
        if (!queued && !host.Saves.Busy())
        {
            if (++pending.SettledFrames < 2) return;

            FinishSave(pending, timedOut: false);
            return;
        }

        if (Stopwatch.GetElapsedTime(pending.StartedAt) > SaveTimeout) FinishSave(pending, timedOut: true);
    }

    /// <summary>
    /// Starts a save via <see cref="ServerHostActions.Save(string)"/> and defers the reply until the write completes.
    /// </summary>
    void BeginSave(string name, Action<string> reply, bool stopAfter)
    {
        if (_pendingSave is not null || _stoppingSince != 0)
        {
            reply("error: save or stop already in progress");
            return;
        }

        var result = hostActions.Save(name);
        if (result != HostResult.Ok)
        {
            reply($"error: {result}");
            return;
        }

        string label = name.Length > 0 ? name : "quicksave";
        _pendingSave = new PendingSave(label, reply, stopAfter, Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// The <c>stop</c> command: at once, with <c>--in</c> after a countdown (a new one replaces the one running), or <c>cancel</c> to call the
    /// countdown off.
    /// </summary>
    void Stop(List<string> args, Action<string> reply)
    {
        const string usage = "usage: stop [--in <minutes> [reason...]] | stop cancel";
        if (!RconTargets.TakeOption(args, "--in", out string? wait, out string error))
        {
            reply($"error: {error}");
            return;
        }

        if (wait is not null)
        {
            bool fits = RconTargets.Number(wait, out float minutes) && minutes > 0 && minutes <= StopCountdown.MaxMinutes;
            reply(fits ? StartCountdown(minutes, string.Join(' ', args)) : $"{usage} (up to {StopCountdown.MaxMinutes} minutes)");
            return;
        }

        if (args is [var word] && word.Equals("cancel", StringComparison.OrdinalIgnoreCase))
        {
            reply(CancelCountdown());
            return;
        }

        if (args.Count > 0)
        {
            reply(usage);
            return;
        }

        BeginStop(reply);
    }

    /// <summary>
    /// Starts the countdown of an announced stop; its first announcement goes out now.
    /// </summary>
    string StartCountdown(float minutes, string reason)
    {
        if (_stoppingSince != 0 || _pendingSave is { StopAfter: true }) return "error: already stopping";
        if (Hub() is not { } hub) return "error: server hub is not running";

        var countdown = new StopCountdown(TimeSpan.FromMinutes(minutes), reason);
        var announced = hub.Announce(countdown.Announcement);
        if (announced != HostResult.Ok) return $"error: {announced} (is the reason too long for a chat message?)";

        _countdown = countdown;
        return $"stopping in {countdown.LeftText} ('stop cancel' calls it off)";
    }

    /// <summary>
    /// Calls the countdown off and tells the players.
    /// </summary>
    string CancelCountdown()
    {
        if (_countdown is null) return "error: no stop is counting down";

        _countdown = null;
        Hub()?.Announce(Loc.Tr("The server is not stopping after all."));
        return "stop cancelled";
    }

    /// <summary>
    /// Announces the countdown's marks and stops the server at its end, once a save already being written has finished.
    /// </summary>
    void StepCountdown()
    {
        if (_countdown is not { } countdown) return;
        if (countdown.TakeMark()) Hub()?.Announce(countdown.Announcement);
        if (!countdown.Over || _pendingSave is not null || host.Saves.RequestPending || host.Saves.Busy()) return;

        BeginStop(reply => Console.WriteLine($"rcon      stop countdown: {reply}"));
    }

    /// <summary>
    /// Starts a graceful shutdown: saves the world first when available, then replies and signals <see cref="StopRequested"/>.
    /// </summary>
    void BeginStop(Action<string> reply)
    {
        if (_pendingSave is not null || _stoppingSince != 0)
        {
            reply("error: save or stop already in progress");
            return;
        }

        _countdown = null;
        if (!host.Saves.SavesAvailable(out _) || !host.LocalSession.World.Player.Exists)
        {
            reply("stopping (no save)");
            _stoppingSince = Stopwatch.GetTimestamp();
            return;
        }

        BeginSave("shutdown", reply, stopAfter: true);
    }

    /// <summary>
    /// Completes <paramref name="pending"/>, sending its reply and starting the shutdown flush delay when <see cref="PendingSave.StopAfter"/> is set.
    /// </summary>
    void FinishSave(PendingSave pending, bool timedOut)
    {
        _pendingSave = null;
        if (timedOut)
        {
            pending.Reply("error: save timed out");
            return;
        }

        if (pending.StopAfter)
        {
            pending.Reply($"saved ({pending.Label}); stopping");
            _stoppingSince = Stopwatch.GetTimestamp();
            return;
        }

        pending.Reply($"saved ({pending.Label})");
    }

    /// <summary>
    /// The <c>load</c> command: validates and queues a save load via <see cref="ServerHostActions.Load"/>.
    /// </summary>
    string Load(string name)
    {
        if (_pendingSave is not null || _stoppingSince != 0) return "error: save or stop in progress";

        var result = hostActions.Load(name);
        if (result != HostResult.Ok) return $"error: {result}";

        return $"loading {(name.Length > 0 ? name : "quicksave")}";
    }

    /// <summary>
    /// The <c>import</c> command: parses the optional save name and carry-over switches, then queues a save import via
    /// <see cref="ServerHostActions.Import"/>.
    /// </summary>
    string Import(List<string> args)
    {
        if (_pendingSave is not null || _stoppingSince != 0) return "error: save or stop in progress";

        var options = ImportOptions.Default;
        var nameParts = new List<string>();
        foreach (string arg in args)
        {
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (!ApplyImportFlag(arg, ref options))
                    return $"error: unknown option '{arg}' (use --reset-positions, --no-buildings, --no-research, --no-dead-npcs, --no-relations)";

                continue;
            }

            nameParts.Add(arg);
        }

        string name = string.Join(' ', nameParts);
        var result = hostActions.Import(name, options);
        if (result != HostResult.Ok) return $"error: {result}";

        return $"importing {(name.Length > 0 ? name : "quicksave")} ({DescribeImportOptions(options)})";
    }

    /// <summary>
    /// Applies one RCON <c>import</c> option switch to <paramref name="options"/>; false for an unknown switch.
    /// </summary>
    static bool ApplyImportFlag(string flag, ref ImportOptions options)
    {
        switch (flag.ToLowerInvariant())
        {
            case "--reset-positions": options |= ImportOptions.ResetPositions; return true;
            case "--no-buildings": options &= ~ImportOptions.Buildings; return true;
            case "--no-research": options &= ~ImportOptions.Research; return true;
            case "--no-dead-npcs": options &= ~ImportOptions.DeadNpcs; return true;
            case "--no-relations": options &= ~ImportOptions.Relations; return true;
            default: return false;
        }
    }

    /// <summary>
    /// Human-readable summary of the active <see cref="ImportOptions"/> bits for the RCON <c>import</c> reply.
    /// </summary>
    static string DescribeImportOptions(ImportOptions options)
    {
        var parts = new List<string>(5);
        if ((options & ImportOptions.ResetPositions) != 0) parts.Add("reset positions");
        if ((options & ImportOptions.Buildings) != 0) parts.Add("buildings");
        if ((options & ImportOptions.Research) != 0) parts.Add("research");
        if ((options & ImportOptions.DeadNpcs) != 0) parts.Add("dead npcs");
        if ((options & ImportOptions.Relations) != 0) parts.Add("relations");
        return parts.Count > 0 ? string.Join(", ", parts) : "none";
    }

    #endregion

    #region Helpers

    /// <summary>
    /// The active server hub, or null if not running.
    /// </summary>
    ReplicationHub? Hub() => host.ServerHub?.Hub;

    /// <summary>
    /// The loaded world and its data, for the cheats and world edits; null while none is (or a load covers it).
    /// </summary>
    internal static (World World, Simulation.Population.PopulationData Data)? Scope(GameHost host) =>
        !host.Transitions.Covered && host.LocalWorld is { } world && host.PopData is { } data ? (world, data) : null;

    /// <summary>
    /// Serializes a JSON payload using <paramref name="write"/>.
    /// </summary>
    internal static string WriteJson(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream)) write(w);

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// The first whitespace-delimited token of <paramref name="text"/>.
    /// </summary>
    static string FirstWord(string text)
    {
        int space = text.IndexOf(' ');
        return space < 0 ? text : text[..space];
    }

    /// <summary>
    /// Redacts plaintext channel passwords from logged <c>channels</c> RCON commands while keeping <c>--password off</c> readable.
    /// </summary>
    internal static string RedactForLog(string cmd, string trimmed)
    {
        if (cmd != "channels") return trimmed;

        var tokens = Tokenize(trimmed);
        bool redacted = false;
        for (int i = 0; i < tokens.Count - 1; i++)
        {
            if (!tokens[i].Equals("--password", StringComparison.OrdinalIgnoreCase)) continue;
            if (tokens[i + 1].Equals("off", StringComparison.OrdinalIgnoreCase)) continue;

            tokens[i + 1] = "***";
            redacted = true;
            i++;
        }

        if (!redacted) return trimmed;
        return string.Join(' ', tokens.Select(t => t.Contains(' ') ? $"\"{t}\"" : t));
    }

    /// <summary>
    /// Removes one pair of surrounding double quotes when the whole argument is quoted.
    /// </summary>
    static string Unquote(string text) =>
        text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1].Trim() : text.Trim();

    /// <summary>
    /// Splits off the first argument (supporting double quotes with <c>\"</c> / <c>\\</c> escapes) and leaves the rest of the line verbatim.
    /// </summary>
    static bool SplitFirstArg(string text, out string first, out string remainder)
    {
        (first, remainder) = ("", "");
        if (text.Length == 0) return false;

        int i = 0;
        if (text[0] == '"')
        {
            var sb = new StringBuilder();
            bool closed = false;
            for (i = 1; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\') sb.Append(text[++i]);
                else if (c == '"')
                {
                    closed = true;
                    i++;
                    break;
                }
                else sb.Append(c);
            }

            if (!closed || sb.Length == 0) return false;
            first = sb.ToString();
        }
        else
        {
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            first = text[..i];
        }

        remainder = text[i..].Trim();
        return first.Length > 0 && remainder.Length > 0;
    }

    /// <summary>
    /// Splits <paramref name="text"/> on whitespace while keeping double-quoted strings (with <c>\"</c> escapes) as single tokens.
    /// </summary>
    static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQuotes)
            {
                if (c == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\') current.Append(text[++i]);
                else if (c == '"') inQuotes = false;
                else current.Append(c);
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (current.Length == 0) continue;
                tokens.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }

    #endregion
}
