using System.Diagnostics;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// What only the host's connection may do (docs/replication.md "Host and join"), on the tick thread: proving itself with the host token (which also
/// makes it an admin's, <see cref="HubAdmins"/>), saving, loading, switching the players' mode and kicking a player. The host flag is on the connection (<see cref="HubClient.IsHost"/>), not the seat: a load numbers the
/// seats again.
/// </summary>
sealed class HubHost(HubSettings settings, HubReplies replies, HubAllowlist allowlist)
{
    #region Authority

    /// <summary>
    /// Players the host kicked, by identity, and the clock until which each is refused.
    /// </summary>
    readonly Dictionary<string, long> _kickedUntil = [];

    /// <summary>
    /// How long a kicked identity is refused.
    /// </summary>
    static readonly TimeSpan KickFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// What the host's saves and loads go through (set by the game).
    /// </summary>
    public IHubHostActions? Actions { get; set; }

    /// <summary>
    /// Whether the host's connection last ended with its <see cref="ClientMessage.Bye"/>, until a host proves the token again.
    /// </summary>
    public bool Left { get; private set; }

    /// <summary>
    /// The host proof: the connection is the host's when <paramref name="answer"/> proves the server's token for its challenge
    /// <paramref name="nonce"/>. A server without a token (none or empty) has no host.
    /// </summary>
    public void Authenticate(HubClient client, byte[] nonce, byte[] answer)
    {
        bool granted = settings.HostToken is { Length: > 0 } expected && JoinProof.Proves(expected, host: true, nonce, answer);
        client.IsHost = granted;
        if (granted) (client.IsAdmin, Left) = (true, false);   // the host owns the server: its connection may cheat as an admin's

        replies.HostGrant(client, granted);
    }

    /// <summary>
    /// <paramref name="client"/> said <see cref="ClientMessage.Bye"/>: when it is the host's, the host left in order (<see cref="Left"/>).
    /// </summary>
    public void SaidBye(HubClient client)
    {
        if (client.IsHost) Left = true;
    }

    /// <summary>
    /// Whether the identity <paramref name="playerId"/> was kicked and is still refused.
    /// </summary>
    public bool IsKicked(string playerId)
    {
        if (!_kickedUntil.TryGetValue(playerId, out long until)) return false;
        if (Stopwatch.GetTimestamp() < until) return true;

        _kickedUntil.Remove(playerId);
        return false;
    }

    #endregion

    #region Requests

    /// <summary>
    /// A host request: refused for a connection that is not the host's, else carried out; the client is told how it ended.
    /// </summary>
    public void Request(World world, HubClient client, IReadOnlyList<HubClient> clients, HostRequestKind kind, string text)
    {
        var result = !client.IsHost ? HostResult.NotHost : Carry(world, clients, kind, text);
        replies.HostAnswered(client, kind, result);
    }

    /// <summary>
    /// Carries out a request of the host.
    /// </summary>
    HostResult Carry(World world, IReadOnlyList<HubClient> clients, HostRequestKind kind, string text) => kind switch
    {
        HostRequestKind.Save => Actions?.Save(text.Trim()) ?? HostResult.Busy,
        HostRequestKind.Load => Actions?.Load(text.Trim()) ?? HostResult.Busy,
        HostRequestKind.SetMode => SetMode(world, text),
        HostRequestKind.Kick => Kick(clients, text),
        HostRequestKind.Allow => Allow(world, text),
        HostRequestKind.GiveFaction => GiveFaction(world, text),
        _ => HostResult.BadText,
    };

    /// <summary>
    /// Enqueues the host's own mode command (as the host's seat 0, as the host's menu does in a single game).
    /// </summary>
    static HostResult SetMode(World world, string text)
    {
        PlayerMode? mode = text switch { "coop" => PlayerMode.SharedCoop, "clans" => PlayerMode.FreeClans, _ => null };
        if (mode is null) return HostResult.BadText;

        world.Commands.Enqueue(new PlayerModeCommand(mode.Value) { Tick = world.Tick });
        return HostResult.Ok;
    }

    /// <summary>
    /// Disconnects the player whose identity is <paramref name="playerId"/> and refuses the identity for <see cref="KickFor"/>; the host cannot kick
    /// itself.
    /// </summary>
    HostResult Kick(IReadOnlyList<HubClient> clients, string playerId)
    {
        var target = clients.FirstOrDefault(c => c.PlayerId == playerId && !c.IsHost);
        if (target is null) return HostResult.NoSuchPlayer;

        _kickedUntil[playerId] = Stopwatch.GetTimestamp() + (long)(KickFor.TotalSeconds * Stopwatch.Frequency);
        replies.Reject(target, "kicked by the host");
        return HostResult.Ok;
    }

    /// <summary>
    /// Adds the player of a seat whose identity is <paramref name="playerId"/> to the allowlist, named after the seat's player.
    /// </summary>
    HostResult Allow(World world, string playerId)
    {
        if (world.Players.Seats.FirstOrDefault(s => s.Id >= 1 && s.PlayerId == playerId) is not { } seat) return HostResult.NoSuchPlayer;

        return allowlist.Add(playerId, seat.Name) ? HostResult.Ok : HostResult.NoAllowlist;
    }

    /// <summary>
    /// Enqueues the host's <see cref="SeatFactionCommand"/> for <paramref name="text"/> (an identity of a seat, a line break, the id of a human faction no
    /// present seat plays).
    /// </summary>
    static HostResult GiveFaction(World world, string text)
    {
        if (text.Split('\n') is not [var playerId, var factionId]) return HostResult.BadText;
        if (!world.Players.Seats.Any(s => s.Id >= 1 && s.PlayerId == playerId)) return HostResult.NoSuchPlayer;

        var faction = world.Snapshot.HumanFactions.FirstOrDefault(f => f.Id == factionId);
        if (faction.Id is null || world.Players.Seats.Any(s => s.Faction.Index == faction.Index && !s.Away)) return HostResult.BadText;

        world.Commands.Enqueue(new SeatFactionCommand(playerId, factionId) { Tick = world.Tick });
        return HostResult.Ok;
    }

    #endregion

    #region Answers

    /// <summary>
    /// Answers a host query to <paramref name="client"/>: the players or the saves; nothing for a connection that is not the host's.
    /// </summary>
    public bool Answer(World world, HubClient client, IReadOnlyList<HubClient> clients, QueryKind kind, WireWriter writer)
    {
        if (!client.IsHost) return false;

        switch (kind)
        {
            case QueryKind.HostPlayers:
                HostAnswers.WritePlayers(writer, PlayersOf(world, clients));
                return true;
            case QueryKind.HostSaves:
                HostAnswers.WriteSaves(writer, Actions?.Saves() ?? []);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// The remote seats of the world with the connection that holds each.
    /// </summary>
    static List<HostPlayer> PlayersOf(World world, IReadOnlyList<HubClient> clients)
    {
        var players = new List<HostPlayer>();
        foreach (var seat in world.Players.Seats.Where(s => s.Id >= 1))
        {
            var holder = clients.FirstOrDefault(c => c.Seat == seat);
            players.Add(new HostPlayer(seat.Id, seat.PlayerId ?? "", FactionName(world, seat.Faction), holder?.PingMs ?? -1,
                holder?.IsHost == true, holder is not null) { Name = seat.Name });
        }

        return players;
    }

    /// <summary>
    /// The name of <paramref name="faction"/> the host's list shows: its players' name for it, else its record's from the last publish.
    /// </summary>
    static string FactionName(World world, PlayerFaction faction)
    {
        var directory = world.Snapshot.FactionDirectory;
        return faction.FactionName ?? (faction.Index >= 0 && faction.Index < directory.Count ? directory[faction.Index].Name : "");
    }

    #endregion
}
