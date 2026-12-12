using System.Globalization;
using Meitou.Simulation.Player;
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
/// The moderation of the server (docs/replication.md "Moderation"), on the tick thread: kicks (for <see cref="KickFor"/>, in memory), bans and mutes (in
/// the <see cref="ModerationFile"/>), the refusal of a joining identity, and the players and bans lists the host and the admins are shown. The host and
/// the one asking are never a target; the host is never refused.
/// </summary>
sealed class HubModeration(HubSettings settings, HubReplies replies)
{
    #region Refusals

    /// <summary>
    /// How long a kicked identity is refused.
    /// </summary>
    public static readonly TimeSpan KickFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The bans and mutes.
    /// </summary>
    readonly ModerationFile _file = new(settings.ModerationFile);

    /// <summary>
    /// Identities that were kicked, and the time (UTC) until which each is refused.
    /// </summary>
    readonly Dictionary<string, DateTime> _kickedUntil = [];

    /// <summary>
    /// The identities that proved the host token this run.
    /// </summary>
    readonly HashSet<string> _hosts = [];

    /// <summary>
    /// Why <paramref name="client"/>, proven as <paramref name="identity"/>, may not join: kicked, banned, or the moderation file cannot be read; null
    /// when it may. The host's connection is never refused (its identity is kept, so it is never a target).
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

        return _file.BanOf(identity, now) is { } ban ? BanRefusal(ban) : null;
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
    /// Whether <paramref name="kind"/> is a moderation request, which an admin may make as well as the host.
    /// </summary>
    public static bool Moderates(HostRequestKind kind) =>
        kind is HostRequestKind.Kick or HostRequestKind.Ban or HostRequestKind.Unban or HostRequestKind.Mute or HostRequestKind.Unmute;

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
        _ => HostResult.BadText,
    };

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
        Console.WriteLine($"hub       {actor.Name} kicked {NameOf(null, clients, playerId)} ({JoinProof.Short(playerId)})");
        return HostResult.Ok;
    }

    /// <summary>
    /// Bans the identity <paramref name="text"/> names (identity, minutes with 0 for good, reason; a line break between): the ban is written first, then
    /// its connections are closed with the reason and the expiry.
    /// </summary>
    HostResult Ban(World world, IReadOnlyList<HubClient> clients, ModerationActor actor, string text)
    {
        if (text.Split('\n', 3) is not [var playerId, var minutesText, var reason]) return HostResult.BadText;
        if (!int.TryParse(minutesText, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)) return HostResult.BadText;
        if (Protects(clients, actor, playerId) is { } refused) return refused;

        var now = DateTime.UtcNow;
        DateTime? until = minutes > 0 ? now.AddMinutes(minutes) : null;
        var ban = new BanRecord(playerId, NameOf(world, clients, playerId), OneLine(reason, MaxReason), actor.Identity, actor.Name, now, until);
        if (!_file.Ban(ban)) return HostResult.NoModerationFile;

        Disconnect(clients, playerId, BanRefusal(ban));
        string length = until is null ? "for good" : string.Create(CultureInfo.InvariantCulture, $"for {minutes} minutes");
        Console.WriteLine($"hub       {actor.Name} banned {ban.Name} ({JoinProof.Short(playerId)}) {length}: {ban.Reason}");
        return HostResult.Ok;
    }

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
    /// Mutes the identity <paramref name="playerId"/> in the chat.
    /// </summary>
    HostResult Mute(World world, IReadOnlyList<HubClient> clients, ModerationActor actor, string playerId)
    {
        if (Protects(clients, actor, playerId) is { } refused) return refused;

        var mute = new MuteRecord(playerId, NameOf(world, clients, playerId), actor.Identity, actor.Name, DateTime.UtcNow);
        if (!_file.Mute(mute)) return HostResult.NoModerationFile;

        Console.WriteLine($"hub       {actor.Name} muted {mute.Name} ({JoinProof.Short(playerId)})");
        return HostResult.Ok;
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
    /// The name <paramref name="playerId"/> is known by: a connection's, else a seat's of <paramref name="world"/>; empty when neither has it.
    /// </summary>
    static string NameOf(World? world, IReadOnlyList<HubClient> clients, string playerId)
    {
        if (clients.FirstOrDefault(c => c.PlayerId == playerId)?.PlayerName is { } connected) return connected;

        return world?.Players.Seats.FirstOrDefault(s => s.PlayerId == playerId)?.PlayerName ?? "";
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

    #region Lists

    /// <summary>
    /// The players' list the host and the admins are shown: the remote seats of the world with the connection that holds each, and whether each is muted.
    /// </summary>
    public List<HostPlayer> Players(World world, IReadOnlyList<HubClient> clients)
    {
        var players = new List<HostPlayer>();
        foreach (var seat in world.Players.Seats.Where(s => s.Id >= 1))
        {
            var holder = clients.FirstOrDefault(c => c.Seat == seat);
            var player = new HostPlayer(seat.Id, seat.PlayerId ?? "", FactionName(world, seat.Faction), holder?.PingMs ?? -1, holder?.IsHost == true,
                holder is not null)
            {
                Name = seat.Name,
                Muted = seat.PlayerId is { } id && _file.IsMuted(id),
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
        return [.. bans.Select(b => new HostBan(b.PlayerId, b.Name, b.Reason, b.ByName, b.At.Ticks, b.Until?.Ticks ?? 0))];
    }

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
