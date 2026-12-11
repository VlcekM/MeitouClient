using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// What only the host's connection may do (docs/replication.md "Host and join"), on the tick thread: proving itself with the host token, saving, loading,
/// switching the players' mode and kicking a player; and what the hub sends every client to measure its ping. The host flag is on the connection
/// (<see cref="HubClient.IsHost"/>), not the seat: a load numbers the seats again.
/// </summary>
sealed class HubHost(HubSettings settings, HubReplies replies)
{
    #region Probes

    /// <summary>
    /// The time between the probes sent to every seated client.
    /// </summary>
    static readonly TimeSpan ProbeEvery = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The clock when the probes were last sent.
    /// </summary>
    long _pingedAt = Stopwatch.GetTimestamp();

    /// <summary>
    /// The nonce of the last round of probes, which an echo must carry to count.
    /// </summary>
    uint _nonce;

    /// <summary>
    /// Once in <see cref="ProbeEvery"/>: sends each seated client a probe (a client that does not echo it keeps an unknown ping).
    /// </summary>
    public void SendProbes(IReadOnlyList<HubClient> clients)
    {
        if (Stopwatch.GetElapsedTime(_pingedAt) < ProbeEvery) return;

        (_pingedAt, _nonce) = (Stopwatch.GetTimestamp(), _nonce + 1);
        foreach (var client in clients.Where(c => c.Phase == ClientPhase.Active)) replies.Probe(client, _nonce);
    }

    /// <summary>
    /// An echo: the ping of the client is the time since the round it answers was sent (smoothed over the last two readings).
    /// </summary>
    public void ProbeEcho(HubClient client, uint nonce)
    {
        if (nonce != _nonce) return;

        int ms = (int)Math.Min(Stopwatch.GetElapsedTime(_pingedAt).TotalMilliseconds, 60_000);
        client.PingMs = client.PingMs < 0 ? ms : (client.PingMs + ms) / 2;
    }

    #endregion

    #region Authority

    /// <summary>
    /// Players the host kicked, by id, and the clock until which each is refused.
    /// </summary>
    readonly Dictionary<string, long> _kickedUntil = [];

    /// <summary>
    /// How long a kicked player id is refused.
    /// </summary>
    static readonly TimeSpan KickFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// What the host's saves and loads go through (set by the game).
    /// </summary>
    public IHubHostActions? Actions { get; set; }

    /// <summary>
    /// The host proof: the connection is the host's when the token equals the server's. A server without a token (none or empty) has no host.
    /// </summary>
    public void Authenticate(HubClient client, string? token)
    {
        bool granted = settings.HostToken is { Length: > 0 } expected && token is { Length: > 0 } && Same(expected, token);
        client.IsHost = granted;
        replies.HostGrant(client, granted);
    }

    /// <summary>
    /// Whether the two tokens are the same text, compared in constant time.
    /// </summary>
    static bool Same(string expected, string given) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(given));

    /// <summary>
    /// Whether <paramref name="playerId"/> was kicked and is still refused.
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
    /// Disconnects the player and refuses its id for <see cref="KickFor"/>; the host cannot kick itself.
    /// </summary>
    HostResult Kick(IReadOnlyList<HubClient> clients, string playerId)
    {
        var target = clients.FirstOrDefault(c => c.PlayerId == playerId && !c.IsHost);
        if (target is null) return HostResult.NoSuchPlayer;

        _kickedUntil[playerId] = Stopwatch.GetTimestamp() + (long)(KickFor.TotalSeconds * Stopwatch.Frequency);
        replies.Reject(target, "kicked by the host");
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
            players.Add(new HostPlayer(seat.Id, seat.PlayerId ?? "", seat.Faction.FactionName ?? "", holder?.PingMs ?? -1,
                holder?.IsHost == true, holder is not null));
        }

        return players;
    }

    #endregion
}
