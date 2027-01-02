using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The server's text chat (docs/replication.md "Chat"), on the tick thread, apart from the frames (so it works while the world is paused): a chat message
/// is checked (its text, a mute, the rate, a Local message's speaker) and sent at once to the channel's audience, which the hub finds from the sender's
/// seat, never from what the client says. Nothing is kept: a player sees what was said while they were seated.
/// </summary>
sealed class HubChat(HubSettings settings, HubModeration moderation, HubStats stats) : IDisposable
{
    #region Messages

    /// <summary>
    /// The writer the lines and refusals are built in.
    /// </summary>
    readonly WireWriter _writer = new(512);

    /// <summary>
    /// The machine translation of players' lines (off unless the server has a translator).
    /// </summary>
    internal HubChatTranslation Translation { get; } = new(settings, stats);

    /// <summary>
    /// Optional dedicated operator feed of accepted messages on the tick thread.
    /// </summary>
    internal Action<ChatLine>? Published { get; set; }

    /// <summary>
    /// Custom chat channels and Global opt-out state (attached by <see cref="ReplicationHub"/>).
    /// </summary>
    internal HubChatChannels? Channels { get; set; }

    /// <summary>
    /// The sender's name on the server's own lines (<see cref="Announce"/>), for a client that does not know them by their empty tag; one that does
    /// shows its own word for the server.
    /// </summary>
    const string ServerName = "Server";

    /// <summary>
    /// A message from <paramref name="client"/> on <paramref name="channel"/>: refused (and the client told why) or delivered to its audience.
    /// </summary>
    public void Receive(World world, HubClient client, IReadOnlyList<HubClient> clients, ChatChannel channel, string text,
        ushort customChannelId = 0, IReadOnlyList<ChatItemLink>? items = null, string recipient = "")
    {
        if (client.Seat is not { } seat || client.PlayerId is not { } identity) return;

        string line = HubModeration.OneLine(text, HubProtocol.MaxChatChars);
        if (client.IsAdmin && channel != ChatChannel.Whisper && TryAdminAnnounce(line, out string announcement))
        {
            if (text.Length > HubProtocol.MaxChatChars || !DeliverAnnouncement(clients, announcement, client.LogName))
                Refuse(client, ChatRefusal.BadText);
            return;
        }

        var speaker = channel == ChatChannel.Whisper ? null : Speaker(world, seat);
        ChatChannelState? custom = channel == ChatChannel.Custom ? Channels?.FindById(customChannelId) : null;
        HubClient? whisperTarget = channel == ChatChannel.Whisper ? FindSeatedByName(clients, recipient) : null;
        if (Refusal(world, client, seat, identity, channel, text, line, speaker, custom, recipient, whisperTarget) is { } refused)
        {
            Refuse(client, refused);
            return;
        }

        var audience = channel == ChatChannel.Whisper
            ? new List<HubClient> { client, whisperTarget! }
            : Audience(world, seat, clients, channel, speaker, custom);
        bool hasMeitou = settings.MeitouChatHighlight && CarriesMeitou(world, seat);
        var (badgeStyle, customTitle, customColor) = world.Projects.ChatStyle(world, seat);
        var message = new ChatLine(channel, seat.Name, TagOf(identity), line)
        {
            Speaker = speaker?.Id ?? CharacterId.None,
            IsAdmin = client.IsAdmin,
            BadgeStyle = badgeStyle,
            CustomTitle = customTitle,
            CustomColor = customColor,
            PlainAdminName = client.IsAdmin && !client.BlueAdminName,
            HasMeitou = hasMeitou,
            CustomChannelId = custom?.Id ?? 0,
            CustomChannelName = custom?.Name ?? "",
            Recipient = whisperTarget?.Seat?.Name ?? "",
            Items = SanitizeItemLinks(items, line.Length),
            Id = Translation.NextId(),
            MayTranslate = client.ChatTranslation.HasFlag(ChatTranslationChoice.TranslateMine),
        };
        if (channel == ChatChannel.Whisper) Write(message, audience);
        else Send(message, audience);
        stats.CountChat(line);
        Translation.Offer(message, client, audience, DateTime.UtcNow);
        string chLabel = custom is not null ? $"Custom({custom.Name})" : channel.ToString();
        string targetInfo = whisperTarget is not null ? $"-> {whisperTarget.LogName}" : $"to {audience.Count}";
        Console.WriteLine($"chat      {chLabel} {client.LogName} {targetInfo}: {line}");
    }

    /// <summary>
    /// Validates and clamps <paramref name="items"/> against <paramref name="lineLength"/>: keeps up to <see cref="HubProtocol.MaxChatItemLinks"/>
    /// in-bounds, non-overlapping links with a non-empty record id, sorted by start index.
    /// </summary>
    static IReadOnlyList<ChatItemLink> SanitizeItemLinks(IReadOnlyList<ChatItemLink>? items, int lineLength)
    {
        if (items is not { Count: > 0 } || lineLength <= 0) return [];

        var valid = new List<ChatItemLink>(Math.Min(items.Count, HubProtocol.MaxChatItemLinks));
        for (int i = 0; i < items.Count && valid.Count < HubProtocol.MaxChatItemLinks; i++)
        {
            var item = items[i];
            if (item is null || item.Record.Length == 0 || item.Start < 0 || item.Length <= 0 || item.Start + item.Length > lineLength) continue;

            valid.Add(item with
            {
                Quantity = Math.Max(1, item.Quantity),
                Weight = float.IsFinite(item.Weight) ? MathF.Max(0f, item.Weight) : 0f,
                Quality = float.IsFinite(item.Quality) ? item.Quality : 0f,
                Charges = float.IsFinite(item.Charges) ? MathF.Max(0f, item.Charges) : 0f,
                MaxCharges = float.IsFinite(item.MaxCharges) ? MathF.Max(0f, item.MaxCharges) : 0f,
            });
        }

        if (valid.Count <= 1) return valid;

        valid.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        var kept = new List<ChatItemLink>(valid.Count);
        int end = 0;
        for (int i = 0; i < valid.Count; i++)
        {
            if (valid[i].Start < end) continue;

            kept.Add(valid[i]);
            end = valid[i].Start + valid[i].Length;
        }

        return kept;
    }

    /// <summary>
    /// What the server's operator announces (the control channel's <c>server-say</c>, RCON <c>say</c>, <see cref="ReplicationHub.Announce"/>):
    /// <paramref name="text"/> on one line goes to every seated client as a Global line of the server's own (no tag, which no player's line has, and
    /// the admin mark) and a HUD announcement flag. False, nothing sent, for no text or more than a chat message holds.
    /// </summary>
    public bool Announce(IReadOnlyList<HubClient> clients, string text) =>
        DeliverAnnouncement(clients, text, "the server", postHud: true);

    /// <summary>
    /// Broadcasts a simulation-originated announcement (<see cref="World.Announce"/>) as a server Global chat line (the simulation already posted
    /// the on-screen HUD message to every faction).
    /// </summary>
    public void AnnounceWorld(IReadOnlyList<HubClient> clients, string text) =>
        DeliverAnnouncement(clients, text, "world", postHud: false);

    /// <summary>
    /// Broadcasts <paramref name="text"/> as the server's own Global line and optionally as an on-screen message, logging <paramref name="source"/>.
    /// </summary>
    bool DeliverAnnouncement(IReadOnlyList<HubClient> clients, string text, string source, bool postHud = true)
    {
        string line = HubModeration.OneLine(text, HubProtocol.MaxChatChars);
        if (line.Length == 0 || text.Length > HubProtocol.MaxChatChars) return false;

        List<HubClient> audience = [.. Seated(clients)];
        Send(new ChatLine(ChatChannel.Global, ServerName, "", line) { IsAdmin = true, IsAnnouncement = postHud }, audience);
        Console.WriteLine($"chat      announce ({source}) to {audience.Count}: {line}");

        return true;
    }

    /// <summary>
    /// What the server's operator tells one player privately (RCON <c>tell</c>/<c>whisper</c>, <see cref="ReplicationHub.Tell"/>):
    /// <paramref name="text"/> on one line goes only to the seated client(s) matching <paramref name="identity"/> as a server line with the admin and
    /// announcement flags, and is not published to the dashboard chat transcript.
    /// </summary>
    public HostResult Tell(IReadOnlyList<HubClient> clients, string identity, string text)
    {
        string line = HubModeration.OneLine(text, HubProtocol.MaxChatChars);
        if (line.Length == 0 || text.Length > HubProtocol.MaxChatChars) return HostResult.BadText;

        List<HubClient> audience = [.. Seated(clients).Where(c => string.Equals(c.PlayerId, identity, StringComparison.OrdinalIgnoreCase))];
        if (audience.Count == 0) return HostResult.NoSuchPlayer;

        Write(new ChatLine(ChatChannel.Global, ServerName, "", line) { IsAdmin = true, IsAnnouncement = true }, audience);
        Console.WriteLine($"chat      tell to {string.Join(", ", audience.Select(c => c.LogName))}: {line}");
        return HostResult.Ok;
    }

    /// <summary>
    /// What the server says of itself to the hosted game's player alone (<see cref="ReplicationHub.TellHost"/>): <paramref name="text"/> on one
    /// line as a Global line of the server's own, to the seated host and nobody else, and not published. False, nothing sent, while no host is
    /// seated or for no text.
    /// </summary>
    public bool TellHost(IReadOnlyList<HubClient> clients, string text)
    {
        string line = HubModeration.OneLine(text, HubProtocol.MaxChatChars);
        List<HubClient> hosts = [.. Seated(clients).Where(c => c.IsHost)];
        if (hosts.Count == 0 || line.Length == 0) return false;

        Write(new ChatLine(ChatChannel.Global, ServerName, "", line) { IsAdmin = true }, hosts);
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
    /// Whether the quick command <paramref name="client"/> just sent may run: refused (and the client told why, as for its chat messages) when
    /// not seated, muted, or out of the chat rate a message of theirs spends, true when it runs; a command spends the rate whether it runs or
    /// not, so typed in place of chat it cannot be made free.
    /// </summary>
    internal bool QuickCommandChecked(HubClient client)
    {
        if (client.Seat is null || client.PlayerId is not { } identity) return false;
        if (moderation.IsMuted(identity))
        {
            Refuse(client, ChatRefusal.Muted);
            return false;
        }

        if (!TakeRate(identity))
        {
            Refuse(client, ChatRefusal.TooFast);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="line"/> is a player's quicksave or quickload command: <c>/quickload</c> or <c>/quicksave</c> on its own, on any
    /// channel; the hub carries it as that kind's quick command (<see cref="HubHost.Commands"/>, docs/replication.md "Chat") when the server
    /// allows it (<see cref="ServerScaling.PlayerQuicksaves"/>), and while the server refuses it the line stays chat text, like a <c>/say</c>
    /// from one who may not announce. The game's chat box knows the same two lines through this one check
    /// (<c>ChatLog.AskedQuick</c>: the assembly is privy to this one, <c>InternalsVisibleTo</c>).
    /// </summary>
    internal static bool IsQuickCommand(string line, out HostRequestKind kind)
    {
        string command = line.Trim();
        if (command.Equals("/quickload", StringComparison.OrdinalIgnoreCase))
        {
            kind = HostRequestKind.Load;
            return true;
        }

        if (command.Equals("/quicksave", StringComparison.OrdinalIgnoreCase))
        {
            kind = HostRequestKind.Save;
            return true;
        }

        kind = default;
        return false;
    }

    /// <summary>
    /// Why a message is refused: not a channel or no text (too long before it was cleaned), a muted sender, a Local message without a speaker,
    /// missing coalition/channel membership, an offline or self whisper target, or the rate spent; null when it goes out (which spends the rate).
    /// </summary>
    ChatRefusal? Refusal(World world, HubClient client, PlayerSeat seat, string identity, ChatChannel channel, string text, string line,
        CharacterSnapshot? speaker, ChatChannelState? custom, string recipient, HubClient? whisperTarget)
    {
        if (!Enum.IsDefined(channel) || line.Length == 0 || text.Length > HubProtocol.MaxChatChars) return ChatRefusal.BadText;
        if (moderation.IsMuted(identity)) return ChatRefusal.Muted;
        if (channel == ChatChannel.Local && speaker is null) return ChatRefusal.NoSpeaker;
        if (channel == ChatChannel.Coalition && world.Players.Coalitions.OfFaction(seat.Faction.Index) is null) return ChatRefusal.NoCoalition;
        if (channel == ChatChannel.Global && Channels is { } chs && !chs.IsGlobalMember(identity)) return ChatRefusal.NotInChannel;
        if (channel == ChatChannel.Custom && (custom is null || !custom.IsMember(identity))) return ChatRefusal.NotInChannel;
        if (channel == ChatChannel.Whisper)
        {
            if (recipient.Trim().Length == 0) return ChatRefusal.BadText;
            if (whisperTarget is null) return ChatRefusal.PlayerNotFound;
            if (whisperTarget == client || string.Equals(whisperTarget.PlayerId, identity, StringComparison.OrdinalIgnoreCase))
                return ChatRefusal.CannotWhisperSelf;
        }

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
        Write(line, audience);
    }

    /// <summary>
    /// Writes <paramref name="line"/> to each client of <paramref name="audience"/>, built once.
    /// </summary>
    void Write(ChatLine line, List<HubClient> audience)
    {
        _writer.Reset();
        HubProtocol.WriteChatLine(_writer, line);
        foreach (var client in audience) client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Gives the writer's buffer back.
    /// </summary>
    public void Dispose()
    {
        _writer.Dispose();
        Translation.Dispose();
    }

    #endregion

    #region Audience

    /// <summary>
    /// The seated clients a message of <paramref name="seat"/> on <paramref name="channel"/> reaches: every one (Global), those whose seat
    /// plays the sender's faction (Faction), or those whose faction has a living character within <see cref="HubSettings.ChatLocalRadius"/> of the
    /// speaker (Local; the camera does not count). The sender is among them on every channel.
    /// </summary>
    List<HubClient> Audience(World world, PlayerSeat seat, IReadOnlyList<HubClient> clients, ChatChannel channel, CharacterSnapshot? speaker,
        ChatChannelState? custom)
    {
        var seated = Seated(clients);
        return channel switch
        {
            ChatChannel.Faction => [.. seated.Where(c => c.Seat!.Faction.Index == seat.Faction.Index)],
            ChatChannel.Coalition => CoalitionAudience(world, seat, seated),
            ChatChannel.Local => LocalAudience(world, speaker!, seated),
            ChatChannel.Custom => [.. seated.Where(c => c.PlayerId is { } pid && custom!.IsMember(pid))],
            _ => Channels is { } chs ? [.. seated.Where(c => c.PlayerId is { } pid && chs.IsGlobalMember(pid))] : [.. seated],
        };
    }

    /// <summary>
    /// The clients of <paramref name="seated"/> whose faction belongs to the same coalition as <paramref name="seat"/>.
    /// </summary>
    static List<HubClient> CoalitionAudience(World world, PlayerSeat seat, IEnumerable<HubClient> seated)
    {
        var coalition = world.Players.Coalitions.OfFaction(seat.Faction.Index);
        if (coalition is null) return [];

        return [.. seated.Where(c => coalition.Contains(c.Seat!.Faction.Index))];
    }

    /// <summary>
    /// The clients that are seated in the world.
    /// </summary>
    internal static IEnumerable<HubClient> Seated(IReadOnlyList<HubClient> clients) => clients.Where(c => c.Phase == ClientPhase.Active && c.Seat is not null);

    /// <summary>
    /// Finds the unique seated client whose seat name matches <paramref name="targetName"/> (case-insensitive), or null when none or more than one.
    /// </summary>
    internal static HubClient? FindSeatedByName(IReadOnlyList<HubClient> clients, string targetName)
    {
        string trimmed = targetName.Trim();
        if (trimmed.Length == 0) return null;

        var matches = Seated(clients).Where(c => c.Seat!.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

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

            var character = world.PublishedParts.Character(id.Slot);
            if (character is not null && character.Id == id && character.Faction == seat.Faction.Index) return character;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="id"/> is a character of the world that is not dead (a corpse keeps its slot).
    /// </summary>
    internal static bool Living(World world, CharacterId id) => world.Characters.IsAlive(id) && world.Characters.Cold(id.Slot)?.Medical?.Dead != true;

    /// <summary>
    /// Whether any living character of <paramref name="seat"/>'s faction that the seat may control carries a Meitou-grade weapon in its inventory
    /// (equipped, in the grid or in a bag), or the seat holds one on the mouse.
    /// </summary>
    static bool CarriesMeitou(World world, PlayerSeat seat)
    {
        if (seat.Held is { } held && HoldsMeitou(held.Item)) return true;
        if (!seat.Faction.Exists) return false;

        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            var id = table.IdOf(slot);
            if (!Living(world, id) || table.Cold(slot) is not { IsPlayer: true } cold) continue;
            if (!seat.Faction.Includes(cold) || world.Squads.IsIndependent(cold.SquadId) || !seat.MayControl(cold.SquadId)) continue;
            if (cold.Inventory is { } inventory && inventory.All().Any(IsMeitou)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="item"/> or any item inside its bag is a Meitou-grade weapon.
    /// </summary>
    static bool HoldsMeitou(ItemInstance item) => IsMeitou(item) || (item.Contents is { } bag && bag.All().Any(IsMeitou));

    /// <summary>
    /// Whether <paramref name="item"/> is a weapon of Meitou grade.
    /// </summary>
    static bool IsMeitou(ItemInstance item) => WeaponGrades.IsMeitou(item);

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
    /// The tag of <paramref name="identity"/> in this hub's lines and voice frames: the first 8 bytes of its HMAC under <see cref="_tagKey"/>, in hex.
    /// </summary>
    internal string TagOf(string identity) => Convert.ToHexStringLower(HMACSHA256.HashData(_tagKey, Encoding.UTF8.GetBytes(identity)).AsSpan(0, 8));

    #endregion
}
