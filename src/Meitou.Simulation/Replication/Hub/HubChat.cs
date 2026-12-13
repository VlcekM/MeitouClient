using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The server's text chat (docs/replication.md "Chat"), on the tick thread, apart from the frames (so it works while the world is paused): a chat message
/// is checked (its text, a mute, the rate, a Local message's speaker) and sent at once to the channel's audience, which the hub finds from the sender's
/// seat, never from what the client says. Nothing is kept: a player sees what was said while they were seated.
/// </summary>
sealed class HubChat(HubSettings settings, HubModeration moderation) : IDisposable
{
    #region Messages

    /// <summary>
    /// The writer the lines and refusals are built in.
    /// </summary>
    readonly WireWriter _writer = new(512);

    /// <summary>
    /// Optional dedicated operator feed of accepted messages on the tick thread.
    /// </summary>
    internal Action<ChatLine>? Published { get; set; }

    /// <summary>
    /// The sender's name on the server's own lines (<see cref="Announce"/>), for a client that does not know them by their empty tag; one that does
    /// shows its own word for the server.
    /// </summary>
    const string ServerName = "Server";

    /// <summary>
    /// A message from <paramref name="client"/> on <paramref name="channel"/>: refused (and the client told why) or delivered to its audience.
    /// </summary>
    public void Receive(World world, HubClient client, IReadOnlyList<HubClient> clients, ChatChannel channel, string text)
    {
        if (client.Seat is not { } seat || client.PlayerId is not { } identity) return;

        string line = HubModeration.OneLine(text, HubProtocol.MaxChatChars);
        if (client.IsAdmin && TryAdminAnnounce(line, out string announcement))
        {
            if (text.Length > HubProtocol.MaxChatChars || !DeliverAnnouncement(world, clients, announcement, client.LogName))
                Refuse(client, ChatRefusal.BadText);
            return;
        }

        var speaker = channel == ChatChannel.Local ? Speaker(world, seat) : null;
        if (Refusal(identity, channel, text, line, speaker) is { } refused)
        {
            Refuse(client, refused);
            return;
        }

        var audience = Audience(world, seat, clients, channel, speaker);
        var message = new ChatLine(channel, seat.Name, TagOf(identity), line) { Speaker = speaker?.Id ?? CharacterId.None, IsAdmin = client.IsAdmin };
        Send(message, audience);
        Console.WriteLine($"chat      {channel} {client.LogName} to {audience.Count}: {line}");
    }

    /// <summary>
    /// What the server's operator announces (the control channel's <c>server-say</c>, RCON <c>say</c>, <see cref="ReplicationHub.Announce"/>):
    /// <paramref name="text"/> on one line goes to every seated client as a Global line of the server's own (no tag, which no player's line has, and
    /// the admin mark) and into every human faction's messages. False, nothing sent, for no text or more than a chat message holds.
    /// </summary>
    public bool Announce(World world, IReadOnlyList<HubClient> clients, string text) =>
        DeliverAnnouncement(world, clients, text, "the server", postHud: true);

    /// <summary>
    /// Broadcasts a simulation-originated announcement (<see cref="World.Announce"/>) as a server Global chat line (the simulation already posted
    /// the on-screen HUD message to every faction).
    /// </summary>
    public void AnnounceWorld(World world, IReadOnlyList<HubClient> clients, string text) =>
        DeliverAnnouncement(world, clients, text, "world", postHud: false);

    /// <summary>
    /// Broadcasts <paramref name="text"/> as the server's own Global line and optionally as an on-screen message, logging <paramref name="source"/>.
    /// </summary>
    bool DeliverAnnouncement(World world, IReadOnlyList<HubClient> clients, string text, string source, bool postHud = true)
    {
        string line = HubModeration.OneLine(text, HubProtocol.MaxChatChars);
        if (line.Length == 0 || text.Length > HubProtocol.MaxChatChars) return false;

        List<HubClient> audience = [.. Seated(clients)];
        Send(new ChatLine(ChatChannel.Global, ServerName, "", line) { IsAdmin = true }, audience);
        if (postHud) world.PostAll(line);
        Console.WriteLine($"chat      announce ({source}) to {audience.Count}: {line}");

        return true;
    }

    /// <summary>
    /// Whether <paramref name="line"/> is an admin's <c>/announce</c> or <c>/say</c> command, with the trimmed announcement text.
    /// </summary>
    static bool TryAdminAnnounce(string line, out string announcement)
    {
        ReadOnlySpan<string> prefixes = ["/announce", "/say"];
        foreach (string prefix in prefixes)
        {
            if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Length == prefix.Length)
            {
                announcement = "";
                return true;
            }
            if (line[prefix.Length] == ' ')
            {
                announcement = line[(prefix.Length + 1)..].Trim();
                return true;
            }
        }

        announcement = "";
        return false;
    }

    /// <summary>
    /// Why a message is refused: not a channel or no text (too long before it was cleaned), a muted sender, a Local message without a speaker, the rate
    /// spent; null when it goes out (which spends the rate).
    /// </summary>
    ChatRefusal? Refusal(string identity, ChatChannel channel, string text, string line, CharacterSnapshot? speaker)
    {
        if (!Enum.IsDefined(channel) || line.Length == 0 || text.Length > HubProtocol.MaxChatChars) return ChatRefusal.BadText;
        if (moderation.IsMuted(identity)) return ChatRefusal.Muted;
        if (channel == ChatChannel.Local && speaker is null) return ChatRefusal.NoSpeaker;

        return TakeRate(identity) ? null : ChatRefusal.TooFast;
    }

    /// <summary>
    /// Tells <paramref name="client"/> its message was refused.
    /// </summary>
    void Refuse(HubClient client, ChatRefusal refusal)
    {
        _writer.Reset();
        HubProtocol.WriteChatRefused(_writer, refusal);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Sends <paramref name="line"/> to each client of <paramref name="audience"/>, built once.
    /// </summary>
    void Send(ChatLine line, List<HubClient> audience)
    {
        Published?.Invoke(line);

        _writer.Reset();
        HubProtocol.WriteChatLine(_writer, line);
        foreach (var client in audience) client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Gives the writer's buffer back.
    /// </summary>
    public void Dispose() => _writer.Dispose();

    #endregion

    #region Audience

    /// <summary>
    /// The seated clients a message of <paramref name="seat"/> on <paramref name="channel"/> reaches: every one (Global), those whose seat plays the
    /// sender's faction (Faction), or those whose faction has a living character within <see cref="HubSettings.ChatLocalRadius"/> of the speaker
    /// (Local; the camera does not count). The sender is among them on every channel.
    /// </summary>
    List<HubClient> Audience(World world, PlayerSeat seat, IReadOnlyList<HubClient> clients, ChatChannel channel, CharacterSnapshot? speaker)
    {
        var seated = Seated(clients);
        return channel switch
        {
            ChatChannel.Faction => [.. seated.Where(c => c.Seat!.Faction.Index == seat.Faction.Index)],
            ChatChannel.Local => LocalAudience(world, speaker!, seated),
            _ => [.. seated],
        };
    }

    /// <summary>
    /// The clients that are seated in the world.
    /// </summary>
    internal static IEnumerable<HubClient> Seated(IReadOnlyList<HubClient> clients) => clients.Where(c => c.Phase == ClientPhase.Active && c.Seat is not null);

    /// <summary>
    /// The clients of <paramref name="seated"/> whose seat's faction has a living character within the Local radius of <paramref name="speaker"/>.
    /// </summary>
    List<HubClient> LocalAudience(World world, CharacterSnapshot speaker, IEnumerable<HubClient> seated)
    {
        var near = FactionsNear(world, speaker.Position);
        return [.. seated.Where(c => near.Contains(c.Seat!.Faction.Index))];
    }

    /// <summary>
    /// The factions of the player characters alive within the Local radius of <paramref name="centre"/> (horizontally), from the last publish.
    /// </summary>
    HashSet<int> FactionsNear(World world, Vector3 centre)
    {
        float radiusSquared = settings.ChatLocalRadius * settings.ChatLocalRadius;
        var near = new HashSet<int>();
        foreach (var c in world.Snapshot.Characters)
        {
            if (!c.IsPlayer || near.Contains(c.Faction) || !Living(world, c.Id)) continue;

            var offset = new Vector2(c.Position.X - centre.X, c.Position.Z - centre.Z);
            if (offset.LengthSquared() <= radiusSquared) near.Add(c.Faction);
        }

        return near;
    }

    /// <summary>
    /// The character a Local message of <paramref name="seat"/> is spoken by: the first of its selection that is alive and of its faction, as of the last
    /// publish; null when none is.
    /// </summary>
    internal static CharacterSnapshot? Speaker(World world, PlayerSeat seat)
    {
        foreach (var id in seat.Selection)
        {
            if (!Living(world, id)) continue;

            var character = world.Snapshot.Characters.FirstOrDefault(c => c.Id == id);
            if (character is not null && character.Faction == seat.Faction.Index) return character;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="id"/> is a character of the world that is not dead (a corpse keeps its slot).
    /// </summary>
    static bool Living(World world, CharacterId id) => world.Characters.IsAlive(id) && world.Characters.Cold(id.Slot)?.Medical?.Dead != true;

    #endregion

    #region Rate and tags

    /// <summary>
    /// What is left of each identity's rate: the messages it may still send at once and the clock (<see cref="Stopwatch.GetTimestamp"/>) it was counted
    /// at. Kept by identity, so a reconnect does not refill it.
    /// </summary>
    readonly Dictionary<string, (double Left, long At)> _rates = [];

    /// <summary>
    /// A random key of this hub, which makes the senders' tags its own: a tag says nothing of the identity and changes with each run of the server.
    /// </summary>
    readonly byte[] _tagKey = RandomNumberGenerator.GetBytes(32);

    /// <summary>
    /// Spends one message of <paramref name="identity"/>'s rate, refilled by one each <see cref="HubSettings.ChatRefill"/> up to
    /// <see cref="HubSettings.ChatBurst"/>; false when none is left.
    /// </summary>
    bool TakeRate(string identity)
    {
        long now = Stopwatch.GetTimestamp();
        double burst = Math.Max(1, settings.ChatBurst);
        var (left, at) = _rates.GetValueOrDefault(identity, (burst, now));
        double refill = Stopwatch.GetElapsedTime(at, now) / settings.ChatRefill;
        left = Math.Min(burst, left + (double.IsFinite(refill) ? refill : burst));
        if (left < 1)
        {
            _rates[identity] = (left, now);
            return false;
        }

        _rates[identity] = (left - 1, now);
        return true;
    }

    /// <summary>
    /// The tag of <paramref name="identity"/> in this hub's lines: the first 8 bytes of its HMAC under <see cref="_tagKey"/>, in hex.
    /// </summary>
    string TagOf(string identity) => Convert.ToHexStringLower(HMACSHA256.HashData(_tagKey, Encoding.UTF8.GetBytes(identity)).AsSpan(0, 8));

    #endregion
}
