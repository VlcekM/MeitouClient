using System.Globalization;
using System.Net;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Progression;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Who moderates: a connection's player, or the server's operator (the control channel).
/// </summary>
/// <param name="Identity">The actor's identity (<see cref="ServerId"/> for the operator).</param>
/// <param name="Name">The actor's name as the records and the refusals give it.</param>
public sealed record ModerationActor(string Identity, string Name)
{
    /// <summary>
    /// The identity the records give the server's operator.
    /// </summary>
    public const string ServerId = "server";

    /// <summary>
    /// The server's operator.
    /// </summary>
    public static ModerationActor Server { get; } = new(ServerId, "the server");
}

/// <summary>
/// The moderation of the server (docs/replication.md "Moderation"), on the tick thread: kicks (for <see cref="KickFor"/>, in memory), bans, mutes and
/// warnings (in the <see cref="ModerationFile"/>), the refusal of a joining identity, the warnings shown to their players, and the players, bans and
/// warnings lists the host and the admins are shown. The host and the one asking are never a target; the host is never refused.
/// </summary>
sealed class HubModeration(HubSettings settings, HubReplies replies)
{
    #region Refusals

    /// <summary>
    /// How long a kicked identity is refused.
    /// </summary>
    public static readonly TimeSpan KickFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The bans, mutes and warnings.
    /// </summary>
    readonly ModerationFile _file = new(settings.ModerationFile, settings.Store);

    /// <summary>
    /// Identities that were kicked, and the time (UTC) until which each is refused.
    /// </summary>
    readonly Dictionary<string, DateTime> _kickedUntil = [];

    /// <summary>
    /// The identities that proved the host token this run.
    /// </summary>
    readonly HashSet<string> _hosts = [];

    /// <summary>
    /// The last-seen routable IP address of each identity that proved itself this run, so banning a disconnected player still records their IP.
    /// </summary>
    readonly Dictionary<string, string> _lastIp = [];

    /// <summary>
    /// Why <paramref name="client"/>, proven as <paramref name="identity"/>, may not join: kicked, banned (by identity or IP), or the moderation file
    /// cannot be read; null when it may. The host's connection is never refused (its identity is kept, so it is never a target).
    /// </summary>
    public string? Refusal(HubClient client, string identity)
    {
        if (client.IsHost)
        {
            _hosts.Add(identity);
            return null;
        }

        var now = DateTime.UtcNow;
        if (KickedFor(identity, now) is { } left) return string.Create(CultureInfo.InvariantCulture, $"kicked: you can rejoin in {Minutes(left)} minutes");
        if (!_file.Readable) return "the server's moderation file cannot be read: ask its host";

        return _file.BanOf(identity, IpOf(client.Connection.Remote), now) is { } ban ? BanRefusal(ban) : null;
    }

    /// <summary>
    /// Checks the requested name before queuing. At admission, pass the other connections too so a numbered name for chat skips offline owners.
    /// A proven alternate login of the same member can reclaim its name.
    /// </summary>
    public bool CheckName(PlayerRoster players, HubClient client, IReadOnlyList<HubClient>? admitting = null)
    {
        string member = client.MemberId ?? players.Logins.Resolve(players, client.PlayerId!, client.KeyId);

        bool OtherPlayer(string login) => login != client.PlayerId && players.Logins.MemberOf(login) != member;
        bool Taken(string name) =>
            players.Seats.Any(s => s.Id >= 1 && !s.Retired && s.PlayerId != member && s.PlayerName == name)
            || settings.Store?.PlayersNamed(name).Any(OtherPlayer) == true;

        try
        {
            if (Taken(client.PlayerName!))
            {
                replies.Reject(client, HubProtocol.NameTakenRefusal);
                return false;
            }

            if (admitting is null) return true;

            client.PlayerName = SeatJoiner.FreeName(client, admitting, Taken);
            return NoteConnection(client);
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"hub       could not check player names: {e.Message}");
            replies.Reject(client, HubProtocol.NameUnavailableRefusal);
            return false;
        }
    }

    /// <summary>
    /// Records the admitted player's name and routable IP. Dedicated servers must persist the reservation before granting a seat.
    /// </summary>
    public bool NoteConnection(HubClient client)
    {
        string identity = client.PlayerId!;
        string? ip = IpOf(client.Connection.Remote);

        try
        {
            settings.Store?.RememberPlayer(identity, client.PlayerName!, ip, DateTime.UtcNow);
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"hub       could not save player history for {JoinProof.Short(identity)}: {e.Message}");
            if (settings.Dedicated)
            {
                replies.Reject(client, HubProtocol.NameUnavailableRefusal);
                return false;
            }
        }

        if (ip is not null) _lastIp[identity] = ip;

        return true;
    }

    /// <summary>
    /// The normalized non-loopback IP address of <paramref name="remote"/> (IPv4-mapped IPv6 mapped to IPv4), or null when <paramref name="remote"/>
    /// is not a routable IP endpoint (a Steam peer, loopback, or in-memory link).
    /// </summary>
    internal static string? IpOf(string remote) => ParseBanIp(HubAdmins.AddressOf(remote));

    /// <summary>
    /// Parses <paramref name="address"/> as a normalized non-loopback IP string, or null when it is not a valid non-loopback IP address.
    /// </summary>
    internal static string? ParseBanIp(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        if (!IPAddress.TryParse(address.Trim(), out var parsed)) return null;
        if (parsed.IsIPv4MappedToIPv6) parsed = parsed.MapToIPv4();
        if (IPAddress.IsLoopback(parsed) || parsed.Equals(IPAddress.Any) || parsed.Equals(IPAddress.IPv6Any)) return null;

        return parsed.ToString();
    }

    /// <summary>
    /// Whether <paramref name="identity"/> is muted in the chat.
    /// </summary>
    public bool IsMuted(string identity) => _file.IsMuted(identity);

    /// <summary>
    /// How long <paramref name="identity"/> is still refused for a kick at <paramref name="now"/>; null when it is not (a kick that ran out is forgotten).
    /// </summary>
    TimeSpan? KickedFor(string identity, DateTime now)
    {
        if (!_kickedUntil.TryGetValue(identity, out var until)) return null;
        if (now < until) return until - now;

        _kickedUntil.Remove(identity);
        return null;
    }

    /// <summary>
    /// The whole minutes of <paramref name="span"/>, rounded up.
    /// </summary>
    static int Minutes(TimeSpan span) => (int)Math.Ceiling(span.TotalMinutes);

    /// <summary>
    /// What a banned player is told: who banned them, why and until when.
    /// </summary>
    static string BanRefusal(BanRecord ban)
    {
        string reason = ban.Reason.Length > 0 ? ban.Reason : "no reason given";
        string until = ban.Until is { } end ? string.Create(CultureInfo.InvariantCulture, $"until {end:yyyy-MM-dd HH:mm} UTC") : "for good";
        return $"banned by {ban.ByName} {until}: {reason}";
    }

    #endregion

    #region Requests

    /// <summary>
    /// The longest reason a ban keeps (characters).
    /// </summary>
    public const int MaxReason = 200;

    /// <summary>
    /// Manages admin access for <see cref="HostRequestKind.GrantAdmin"/>, <see cref="HostRequestKind.RevokeAdmin"/> and the players list.
    /// </summary>
    public HubAdmins? Admins { get; set; }

    /// <summary>
    /// Whether <paramref name="kind"/> is a moderation request, which an admin may make as well as the host.
    /// </summary>
    public static bool Moderates(HostRequestKind kind) =>
        kind is HostRequestKind.Kick or HostRequestKind.Ban or HostRequestKind.Unban or HostRequestKind.Mute or HostRequestKind.Unmute
            or HostRequestKind.Warn or HostRequestKind.GrantTitle or HostRequestKind.RevokeTitle
            or HostRequestKind.GrantAdmin or HostRequestKind.RevokeAdmin;

    /// <summary>
    /// Carries out the moderation request <paramref name="kind"/> of <paramref name="actor"/> (authorized by the caller) with <paramref name="text"/>.
    /// </summary>
    public HostResult Carry(World world, IReadOnlyList<HubClient> clients, ModerationActor actor, HostRequestKind kind, string text) => kind switch
    {
        HostRequestKind.Kick => Kick(clients, actor, text),
        HostRequestKind.Ban => Ban(world, clients, actor, text),
        HostRequestKind.Unban => Unban(actor, text),
        HostRequestKind.Mute => Mute(world, clients, actor, text),
        HostRequestKind.Unmute => Unmute(actor, text),
        HostRequestKind.Warn => Warn(world, clients, actor, text),
        HostRequestKind.GrantTitle => Award(world, clients, actor, text, true),
        HostRequestKind.RevokeTitle => Award(world, clients, actor, text, false),
        HostRequestKind.GrantAdmin => Admins?.Grant(world, clients, actor, text) ?? HostResult.Failed,
        HostRequestKind.RevokeAdmin => RevokeAdmin(world, clients, actor, text),
        _ => HostResult.BadText,
    };

    /// <summary>
    /// Removes admin access from <paramref name="playerId"/> after protecting the host and the asking actor.
    /// </summary>
    HostResult RevokeAdmin(World world, IReadOnlyList<HubClient> clients, ModerationActor actor, string playerId)
    {
        if (Protects(clients, actor, playerId) is { } refused) return refused;

        return Admins?.Revoke(world, clients, actor, playerId) ?? HostResult.Failed;
    }

    /// <summary>
    /// Only resolve unambiguous connected names or an explicit player identity. Never persist an award under a display name.
    /// Supports both built-in badges and custom admin titles (<c>[custom] "&lt;title&gt;" &lt;player|identity&gt; [#RRGGBB]</c>).
    /// </summary>
    static HostResult Award(World world, IReadOnlyList<HubClient> clients, ModerationActor actor, string text, bool grant)
    {
        if (!world.Projects.TitlesEnabled(world)) return HostResult.BadText;
        if (TokenizeQuoted(text) is not { Count: >= 2 } tokens) return HostResult.BadText;

        bool explicitCustom = !tokens[0].Quoted && tokens[0].Value.Equals("custom", StringComparison.OrdinalIgnoreCase);
        if (explicitCustom)
        {
            tokens.RemoveAt(0);
            if (tokens.Count < 2) return HostResult.BadText;
        }

        string color = "";
        if (grant && tokens.Count >= 3 && !tokens[^1].Quoted && tokens[^1].Value.StartsWith('#'))
        {
            if (!ChatBadge.TryNormalizeHexColor(tokens[^1].Value, out color)) return HostResult.BadText;
            tokens.RemoveAt(tokens.Count - 1);
        }

        if (!explicitCustom && !tokens[0].Quoted && color.Length == 0 && ChatBadge.ParseKey(tokens[0].Value) is > 0 and var badge)
        {
            string target = JoinTokens(tokens, 1);
            string? id = ResolveAwardIdentity(clients, target);
            if (id is null) return HostResult.NoSuchPlayer;

            world.Projects.SetAward(id, badge, grant);
            string verb = grant ? "granted" : "revoked";
            Console.WriteLine($"hub       {actor.Name} {verb} {tokens[0].Value} for {JoinProof.Short(id)}");
            return HostResult.Ok;
        }

        string titleName = ChatBadge.SanitizeCustomName(tokens[0].Value);
        if (titleName.Length == 0) return HostResult.BadText;

        string customTarget = JoinTokens(tokens, 1);
        string? identity = ResolveAwardIdentity(clients, customTarget);
        if (identity is null) return HostResult.NoSuchPlayer;
        if (!world.Projects.SetCustomTitle(identity, titleName, color, grant)) return HostResult.BadText;

        string action = grant ? "granted" : "revoked";
        string suffix = color.Length > 0 ? $" ({color})" : "";
        Console.WriteLine($"hub       {actor.Name} {action} custom title \"{titleName}\"{suffix} for {JoinProof.Short(identity)}");
        return HostResult.Ok;
    }

    /// <summary>
    /// Resolves an explicit player identity or an unambiguous connected player name.
    /// </summary>
    static string? ResolveAwardIdentity(IReadOnlyList<HubClient> clients, string target)
    {
        string? identity = JoinProof.IsIdentity(target) ? target : HubChat.FindSeatedByName(clients, target)?.PlayerId;
        return identity is not null && JoinProof.IsIdentity(identity) ? identity : null;
    }

    /// <summary>
    /// Joins parsed tokens starting at <paramref name="start"/> with single spaces.
    /// </summary>
    static string JoinTokens(List<(string Value, bool Quoted)> tokens, int start) =>
        string.Join(' ', tokens.Skip(start).Select(t => t.Value));

    /// <summary>
    /// Splits <paramref name="text"/> on whitespace while keeping double-quoted segments together; returns null on an unclosed quote.
    /// </summary>
    static List<(string Value, bool Quoted)>? TokenizeQuoted(string text)
    {
        var result = new List<(string Value, bool Quoted)>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;

            if (text[i] == '"')
            {
                int start = ++i;
                while (i < text.Length && text[i] != '"') i++;
                if (i >= text.Length) return null;

                result.Add((text[start..i], true));
                i++;
            }
            else
            {
                int start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                result.Add((text[start..i], false));
            }
        }

        return result;
    }

    /// <summary>
    /// Disconnects every connection of the identity <paramref name="playerId"/> and refuses it for <see cref="KickFor"/>.
    /// </summary>
    HostResult Kick(IReadOnlyList<HubClient> clients, ModerationActor actor, string playerId)
    {
        if (Protects(clients, actor, playerId) is { } refused) return refused;
        if (!clients.Any(c => c.PlayerId == playerId)) return HostResult.NoSuchPlayer;

        _kickedUntil[playerId] = DateTime.UtcNow + KickFor;
        string reason = string.Create(CultureInfo.InvariantCulture, $"kicked by {actor.Name} for {KickFor.TotalMinutes:0} minutes");
        Disconnect(clients, playerId, reason);
        Console.WriteLine($"hub       {actor.Name} kicked {KnownName(null, clients, playerId)} ({JoinProof.Short(playerId)})");
        return HostResult.Ok;
    }

    /// <summary>
    /// Bans the identity <paramref name="text"/> names (identity, minutes with 0 for good, reason, and an optional 4th line <c>noip</c> or
    /// <c>ip:&lt;address&gt;</c>; line breaks between): bans by identity and IP by default, written before the banned connections are closed.
    /// </summary>
    HostResult Ban(World world, IReadOnlyList<HubClient> clients, ModerationActor actor, string text)
    {
        if (!TryParseBan(text, out string playerId, out int minutes, out string reason, out bool byIp, out string? explicitIp))
            return HostResult.BadText;
        if (Protects(clients, actor, playerId) is { } refused) return refused;

        string? ip = ResolveBanIp(clients, actor, playerId, explicitIp, byIp, out var ipError);
        if (ipError is { } failed) return failed;

        var now = DateTime.UtcNow;
        DateTime? until = minutes > 0 ? now.AddMinutes(minutes) : null;
        var ban = new BanRecord(playerId, KnownName(world, clients, playerId), OneLine(reason, MaxReason), actor.Identity, actor.Name, now, until, ip);
        if (!_file.Ban(ban)) return HostResult.NoModerationFile;

        settings.Notify?.Invoke(new(now, 0, ban.Name, actor.Name, ban.Reason, minutes));
        DisconnectBan(clients, actor, playerId, ip, BanRefusal(ban));
        string length = until is null ? "for good" : string.Create(CultureInfo.InvariantCulture, $"for {minutes} minutes");
        string who = ip is not null ? $"{JoinProof.Short(playerId)}, ip {ip}" : JoinProof.Short(playerId);
        Console.WriteLine($"hub       {actor.Name} banned {ban.Name} ({who}) {length}: {ban.Reason}");
        if (until is null) CleanUpPermabannedFaction(world, playerId, now);
        return HostResult.Ok;
    }

    /// <summary>
    /// Immediately reclaims town houses by eminent domain and removes player-built buildings for a Free Clans faction when every member of that
    /// faction is permanently banned (leaving shared clans with unbanned members untouched).
    /// </summary>
    void CleanUpPermabannedFaction(World world, string playerId, DateTime now)
    {
        if (world.Players.Mode != PlayerMode.FreeClans) return;

        var faction = world.Players.FactionOfPlayer(playerId)
            ?? world.Players.Seats.FirstOrDefault(s => s.Id > 0 && !s.Retired && s.PlayerId == playerId)?.Faction;
        if (faction is null || !faction.Exists || faction.Dissolved) return;

        bool hostPlays = ClanMembership.IsPlayed(world, world.Players.Seats[0]);
        var members = world.Players.MembersOf(faction, hostPlays);
        if (members.Count == 0 || !members.All(id => _file.BanOf(id, now) is { Until: null })) return;

        int houses = world.SystemOf<PopulationSystem>()?.Data is { } data
            ? world.Players.Reclaims.ReclaimBannedFactionNow(world, data, faction)
            : 0;
        int buildings = world.SystemOf<ConstructionSystem>()?.OperatorDismantleBulk(world, faction, centre: null, radius: null).Buildings ?? 0;
        if (houses == 0 && buildings == 0) return;

        string name = FactionName(world, faction);
        Console.WriteLine($"hub       cleaned up permanently banned faction {name}: reclaimed {houses} town houses, removed {buildings} player buildings");
    }

    /// <summary>
    /// Parses a <see cref="HostRequestKind.Ban"/> payload (<c>identity\nminutes\nreason[\nnoip|\nip:&lt;address&gt;]</c>).
    /// </summary>
    static bool TryParseBan(string text, out string playerId, out int minutes, out string reason, out bool byIp, out string? explicitIp)
    {
        (playerId, minutes, reason, byIp, explicitIp) = ("", 0, "", true, null);
        string[] parts = text.Split('\n', 4);
        if (parts.Length < 3) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minutes)) return false;

        (playerId, reason) = (parts[0], parts[2]);
        if (parts.Length < 4) return true;

        string option = parts[3].Trim();
        if (option.Length == 0) return true;
        if (option == "noip")
        {
            byIp = false;
            return true;
        }

        if (option.StartsWith("ip:", StringComparison.Ordinal))
        {
            explicitIp = option[3..].Trim();
            return explicitIp.Length > 0;
        }

        return false;
    }

    /// <summary>
    /// Resolves the IP address to record with a ban of <paramref name="playerId"/>: null when <paramref name="byIp"/> is false, the validated
    /// <paramref name="explicitIp"/> when given, or the player's current or last-seen IP (skipped when shared with the host or banning actor).
    /// </summary>
    string? ResolveBanIp(IReadOnlyList<HubClient> clients, ModerationActor actor, string playerId, string? explicitIp, bool byIp,
        out HostResult? error)
    {
        error = null;
        if (!byIp) return null;

        if (explicitIp is not null)
        {
            string? parsed = ParseBanIp(explicitIp);
            if (parsed is null)
            {
                error = HostResult.BadText;
                return null;
            }

            if (IsProtectedIp(clients, actor, parsed))
            {
                error = HostResult.Protected;
                return null;
            }

            return parsed;
        }

        string? ip = clients.Where(c => c.PlayerId == playerId).Select(c => IpOf(c.Connection.Remote)).FirstOrDefault(a => a is not null)
            ?? (_lastIp.TryGetValue(playerId, out string? seen) ? seen : null)
            ?? ParseBanIp(StoredPlayer(playerId).Ip ?? _file.LastKnownIp(playerId));
        if (ip is null || IsProtectedIp(clients, actor, ip)) return null;

        return ip;
    }

    /// <summary>
    /// Whether <paramref name="ip"/> belongs to the host or to <paramref name="actor"/>, so it must not be IP-banned.
    /// </summary>
    bool IsProtectedIp(IReadOnlyList<HubClient> clients, ModerationActor actor, string ip)
    {
        if (clients.Any(c => IpOf(c.Connection.Remote) == ip && IsProtectedClient(c, actor))) return true;
        if (_lastIp.TryGetValue(actor.Identity, out string? actorIp) && actorIp == ip) return true;

        return _hosts.Any(hostId => _lastIp.TryGetValue(hostId, out string? hostIp) && hostIp == ip);
    }

    /// <summary>
    /// Whether <paramref name="client"/> is the host or <paramref name="actor"/>.
    /// </summary>
    bool IsProtectedClient(HubClient client, ModerationActor actor) =>
        client.IsHost || client.PlayerId == actor.Identity || client.PlayerId is not null && _hosts.Contains(client.PlayerId);

    /// <summary>
    /// Lifts the ban of the identity <paramref name="playerId"/>.
    /// </summary>
    HostResult Unban(ModerationActor actor, string playerId)
    {
        if (!_file.Readable) return HostResult.NoModerationFile;
        if (_file.BanOf(playerId, DateTime.UtcNow) is null) return HostResult.NoSuchPlayer;
        if (!_file.Unban(playerId)) return HostResult.NoModerationFile;

        Console.WriteLine($"hub       {actor.Name} lifted the ban of {JoinProof.Short(playerId)}");
        return HostResult.Ok;
    }

    /// <summary>
    /// Mutes the identity <paramref name="text"/> names (identity, or identity and minutes separated by a line break; 0 for good) in text and
    /// proximity voice chat.
    /// </summary>
    HostResult Mute(World world, IReadOnlyList<HubClient> clients, ModerationActor actor, string text)
    {
        if (!TryParseMute(text, out string playerId, out int minutes)) return HostResult.BadText;
        if (Protects(clients, actor, playerId) is { } refused) return refused;

        var now = DateTime.UtcNow;
        if (minutes > 0 && (DateTime.MaxValue - now).TotalMinutes <= minutes) return HostResult.BadText;

        DateTime? until = minutes > 0 ? now.AddMinutes(minutes) : null;
        var mute = new MuteRecord(playerId, KnownName(world, clients, playerId), actor.Identity, actor.Name, now, until);
        if (!_file.Mute(mute)) return HostResult.NoModerationFile;

        string length = until is null ? "for good" : string.Create(CultureInfo.InvariantCulture, $"for {minutes} minutes");
        Console.WriteLine($"hub       {actor.Name} muted {mute.Name} ({JoinProof.Short(playerId)}) {length}");
        return HostResult.Ok;
    }

    /// <summary>
    /// Parses a <see cref="HostRequestKind.Mute"/> payload (<c>identity</c> or <c>identity\nminutes</c>; 0 for good).
    /// </summary>
    static bool TryParseMute(string text, out string playerId, out int minutes)
    {
        (playerId, minutes) = ("", 0);
        string[] parts = text.Split('\n');
        if (parts.Length == 1)
        {
            playerId = parts[0];
            return true;
        }

        if (parts.Length == 2 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minutes))
        {
            playerId = parts[0];
            return true;
        }

        return false;
    }

    /// <summary>
    /// Lifts the mute of the identity <paramref name="playerId"/>.
    /// </summary>
    HostResult Unmute(ModerationActor actor, string playerId)
    {
        if (!_file.Readable) return HostResult.NoModerationFile;
        if (!_file.IsMuted(playerId)) return HostResult.NoSuchPlayer;
        if (!_file.Unmute(playerId)) return HostResult.NoModerationFile;

        Console.WriteLine($"hub       {actor.Name} lifted the mute of {JoinProof.Short(playerId)}");
        return HostResult.Ok;
    }

    /// <summary>
    /// Warns the identity <paramref name="text"/> names (identity, reason; a line break between): the warning is written, then shown to every
    /// connection of the identity that plays.
    /// </summary>
    HostResult Warn(World world, IReadOnlyList<HubClient> clients, ModerationActor actor, string text)
    {
        if (text.Split('\n', 2) is not [var playerId, var reasonText]) return HostResult.BadText;
        if (Protects(clients, actor, playerId) is { } refused) return refused;

        string reason = OneLine(reasonText, MaxReason);
        if (reason.Length == 0) return HostResult.BadText;

        var draft = new WarningRecord(0, playerId, KnownName(world, clients, playerId), reason, actor.Identity, actor.Name, DateTime.UtcNow, null);
        if (_file.Warn(draft) is not { } warning) return HostResult.NoModerationFile;

        settings.Notify?.Invoke(new(warning.At, 0, warning.Name, actor.Name, warning.Reason));
        foreach (var client in Playing(clients, playerId)) replies.Warn(client, Shown(warning));
        Console.WriteLine($"hub       {actor.Name} warned {warning.Name} ({JoinProof.Short(playerId)}): {warning.Reason}");
        return HostResult.Ok;
    }

    /// <summary>
    /// Why <paramref name="playerId"/> may not be a target of <paramref name="actor"/>: not an identity, the actor's own, or the host's (its connection's,
    /// or one that proved the host token this run); null when it may.
    /// </summary>
    HostResult? Protects(IReadOnlyList<HubClient> clients, ModerationActor actor, string playerId)
    {
        if (!JoinProof.IsIdentity(playerId)) return HostResult.BadText;
        if (playerId == actor.Identity || _hosts.Contains(playerId)) return HostResult.Protected;

        return clients.Any(c => c.PlayerId == playerId && c.IsHost) ? HostResult.Protected : null;
    }

    /// <summary>
    /// Closes every connection of <paramref name="playerId"/>, whatever its phase, telling it <paramref name="reason"/>.
    /// </summary>
    void Disconnect(IReadOnlyList<HubClient> clients, string playerId, string reason)
    {
        foreach (var client in clients.Where(c => c.PlayerId == playerId && c.Connection.IsOpen)) replies.Reject(client, reason);
    }

    /// <summary>
    /// Closes every open connection of <paramref name="playerId"/> and, when <paramref name="ip"/> is banned, every non-protected connection from
    /// <paramref name="ip"/>.
    /// </summary>
    void DisconnectBan(IReadOnlyList<HubClient> clients, ModerationActor actor, string playerId, string? ip, string reason)
    {
        foreach (var client in clients)
        {
            if (!client.Connection.IsOpen) continue;

            bool byId = client.PlayerId == playerId;
            bool byIp = ip is not null && !IsProtectedClient(client, actor) && IpOf(client.Connection.Remote) == ip;
            if (byId || byIp) replies.Reject(client, reason);
        }
    }

    /// <summary>
    /// The name <paramref name="playerId"/> is known by: a connection's, else a seat's of <paramref name="world"/>; empty when neither has it.
    /// </summary>
    internal static string NameOf(World? world, IReadOnlyList<HubClient> clients, string playerId)
    {
        if (clients.FirstOrDefault(c => c.PlayerId == playerId)?.PlayerName is { Length: > 0 } connected) return connected;

        return world?.Players.Seats.FirstOrDefault(s => s.PlayerId == playerId)?.PlayerName ?? "";
    }

    /// <summary>
    /// The best known name of <paramref name="playerId"/>, falling back to stored player history and moderation records when offline.
    /// </summary>
    string KnownName(World? world, IReadOnlyList<HubClient> clients, string playerId)
    {
        string live = NameOf(world, clients, playerId);
        if (live.Length > 0) return live;

        return StoredPlayer(playerId).Name is { Length: > 0 } stored ? stored : _file.LastKnownName(playerId) ?? "";
    }

    /// <summary>
    /// Reads the player's last-seen name and IP from <see cref="HubSettings.Store"/> without letting a read failure block moderation.
    /// </summary>
    (string? Name, string? Ip) StoredPlayer(string playerId)
    {
        if (settings.Store is null) return (null, null);

        try
        {
            return settings.Store.LastSeenPlayer(playerId);
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"hub       could not read player history for {JoinProof.Short(playerId)}: {e.Message}");
            return (null, null);
        }
    }

    /// <summary>
    /// <paramref name="text"/> on one line (control characters made spaces), trimmed and cut to <paramref name="max"/> characters: a ban's reason, a
    /// chat message.
    /// </summary>
    internal static string OneLine(string text, int max)
    {
        string line = HubProtocol.Flatten(text).Trim();
        return line.Length > max ? line[..max] : line;
    }

    #endregion

    #region Warnings shown

    /// <summary>
    /// Shows <paramref name="client"/>, just seated, each warning of its identity it has not confirmed, the oldest first.
    /// </summary>
    public void Remind(HubClient client)
    {
        if (client.PlayerId is not { } playerId) return;

        foreach (var warning in _file.Unseen(playerId)) replies.Warn(client, Shown(warning));
    }

    /// <summary>
    /// <paramref name="client"/>'s player confirmed the warning <paramref name="id"/>: it is marked seen when it is theirs and was not before.
    /// </summary>
    public void Seen(HubClient client, long id)
    {
        if (client.PlayerId is not { } playerId || !_file.MarkSeen(playerId, id, DateTime.UtcNow)) return;

        Console.WriteLine($"hub       {client.PlayerName} ({JoinProof.Short(playerId)}) confirmed warning {id}");
    }

    /// <summary>
    /// Whether <paramref name="playerId"/> has already accepted the server's join rules matching <paramref name="hash"/>.
    /// </summary>
    public bool HasAcceptedRules(string playerId, string hash) => _file.HasAcceptedRules(playerId, hash);

    /// <summary>
    /// Records that <paramref name="client"/> accepted the server's join rules matching <paramref name="hash"/>.
    /// </summary>
    public void AcceptRules(HubClient client, string hash)
    {
        if (client.PlayerId is not { } playerId) return;
        if (_file.HasAcceptedRules(playerId, hash)) return;
        if (!_file.AcceptRules(playerId, client.PlayerName ?? "", hash, DateTime.UtcNow)) return;

        Console.WriteLine($"hub       {client.PlayerName} ({JoinProof.Short(playerId)}) accepted the server rules");
    }

    /// <summary>
    /// The connections of <paramref name="playerId"/> that play (seated): those a warning is shown to.
    /// </summary>
    static IEnumerable<HubClient> Playing(IReadOnlyList<HubClient> clients, string playerId) =>
        clients.Where(c => c.PlayerId == playerId && c.Phase == ClientPhase.Active && c.Connection.IsOpen);

    /// <summary>
    /// <paramref name="warning"/> as the lists and the warned player are shown it.
    /// </summary>
    static HostWarning Shown(WarningRecord warning) =>
        new(warning.Id, warning.PlayerId, warning.Name, warning.Reason, warning.ByName, warning.At.Ticks, warning.SeenAt?.Ticks ?? 0);

    #endregion

    #region Lists

    /// <summary>
    /// The players' list the host and the admins are shown: the remote seats of the world with the connection that holds each, and whether each is muted.
    /// </summary>
    public List<HostPlayer> Players(World world, IReadOnlyList<HubClient> clients)
    {
        var players = new List<HostPlayer>();
        foreach (var seat in world.Players.Seats.Where(s => s.Id >= 1 && !s.Retired))
        {
            var holder = clients.FirstOrDefault(c => c.Seat == seat);
            string login = holder?.PlayerId ?? seat.PlayerId ?? "";
            var player = new HostPlayer(seat.Id, login, FactionName(world, seat.Faction), holder?.PingMs ?? -1, holder?.IsHost == true,
                holder is not null)
            {
                Name = seat.Name,
                Muted = _file.IsMuted(login),
                IsAdmin = holder?.IsAdmin == true || (holder is null && Admins?.IsRemembered(login) == true),
            };
            players.Add(player);
        }

        return players;
    }

    /// <summary>
    /// The bans in force, the newest first, as the host and the admins are shown them.
    /// </summary>
    public List<HostBan> Bans()
    {
        var bans = _file.Bans(DateTime.UtcNow);
        return [.. bans.Select(b => new HostBan(b.PlayerId, b.Name, b.Reason, b.ByName, b.At.Ticks, b.Until?.Ticks ?? 0) { Ip = b.Ip })];
    }

    /// <summary>
    /// Every warning, the newest first, as the host and the admins are shown them.
    /// </summary>
    public List<HostWarning> Warnings() => [.. _file.Warnings().Select(Shown)];

    /// <summary>
    /// The name of <paramref name="faction"/> the players' list and the host's map show: its players' name for it, else its record's from the last publish.
    /// </summary>
    internal static string FactionName(World world, PlayerFaction faction)
    {
        var directory = world.Snapshot.FactionDirectory;
        return faction.FactionName ?? (faction.Index >= 0 && faction.Index < directory.Count ? directory[faction.Index].Name : "");
    }

    #endregion
}
