using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Server-side custom chat channels and Global chat opt-out (docs/replication.md "Chat"), on the tick thread beside <see cref="HubChat"/>.
/// Channel membership checks use in-memory sets loaded once from <see cref="ChatChannelsFile"/>; disk writes happen only on mutations.
/// </summary>
sealed class HubChatChannels(HubSettings settings, HubModeration moderation) : IDisposable
{
    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "all", "global", "local", "faction", "coalition", "whisper", "server",
    };

    const int ActionBurst = 20;
    static readonly TimeSpan ActionRefill = TimeSpan.FromSeconds(1);

    readonly ChatChannelsFile _file = new(settings.ChannelsFile, settings.Store);
    readonly Dictionary<string, (double Left, long At)> _actionRates = [];
    readonly WireWriter _writer = new(512);

    public bool AllowPlayerChannels => _file.AllowPlayerChannels ?? settings.PlayerChatChannels;
    public bool AllowGlobalOptOut => _file.AllowGlobalOptOut ?? settings.GlobalChatOptOut;

    /// <summary>
    /// Whether <paramref name="identity"/> receives regular Global chat lines (server announcements always reach everyone).
    /// </summary>
    public bool IsGlobalMember(string identity) => !AllowGlobalOptOut || !_file.GlobalOptedOut.Contains(identity);

    /// <summary>
    /// Looks up a custom channel by its server-assigned <paramref name="id"/>.
    /// </summary>
    public ChatChannelState? FindById(ushort id) => _file.ById.GetValueOrDefault(id);

    /// <summary>
    /// Looks up a custom channel by name (case-insensitive).
    /// </summary>
    public ChatChannelState? FindByName(string name) => _file.ByName.GetValueOrDefault(name.Trim());

    /// <summary>
    /// Handles a client's <see cref="ClientMessage.ChatChannelAction"/> on the tick thread.
    /// </summary>
    public void HandleAction(HubClient client, IReadOnlyList<HubClient> clients, ChatChannelActionKind kind, string rawName, string arg, byte flags)
    {
        if (client.Phase != ClientPhase.Active || client.Seat is not { AwaitingRules: false } seat || client.PlayerId is not { } identity) return;

        if (!client.IsAdmin && !TakeActionRate(identity))
        {
            SendNotice(client, ChatChannelNoticeKind.TooFast, rawName);
            return;
        }

        switch (kind)
        {
            case ChatChannelActionKind.Join:
                Join(client, seat, identity, clients, rawName, arg, flags);
                break;
            case ChatChannelActionKind.Create:
                Create(client, seat, identity, clients, rawName, arg, flags);
                break;
            case ChatChannelActionKind.Leave:
                Leave(client, identity, clients, rawName);
                break;
            case ChatChannelActionKind.Delete:
                Delete(client, identity, clients, rawName);
                break;
            case ChatChannelActionKind.Invite:
                Invite(client, seat, identity, clients, rawName, arg);
                break;
            case ChatChannelActionKind.Kick:
                Kick(client, identity, clients, rawName, arg);
                break;
            case ChatChannelActionKind.SetPassword:
                SetPassword(client, identity, clients, rawName, arg);
                break;
            case ChatChannelActionKind.SetInviteOnly:
                SetFlag(client, identity, clients, rawName, ChFlagTarget.InviteOnly, flags != 0);
                break;
            case ChatChannelActionKind.SetDefaultJoined:
                SetFlag(client, identity, clients, rawName, ChFlagTarget.DefaultJoined, flags != 0);
                break;
            case ChatChannelActionKind.SetAllowOptOut:
                SetFlag(client, identity, clients, rawName, ChFlagTarget.AllowOptOut, flags != 0);
                break;
            default:
                client.BadMessages++;
                break;
        }
    }

    enum ChFlagTarget { InviteOnly, DefaultJoined, AllowOptOut }

    void Join(HubClient client, Player.PlayerSeat seat, string identity, IReadOnlyList<HubClient> clients, string rawName, string arg, byte flags)
    {
        string trimmed = rawName.Trim();
        if (trimmed.Equals("global", StringComparison.OrdinalIgnoreCase))
        {
            if (IsGlobalMember(identity))
            {
                SendNotice(client, ChatChannelNoticeKind.AlreadyMember, "Global");
                SendRoster(client, clients);
                return;
            }

            if (!_file.GlobalOptedOut.Remove(identity))
            {
                SendNotice(client, ChatChannelNoticeKind.AlreadyMember, "Global");
                SendRoster(client, clients);
                return;
            }

            if (!_file.Save())
            {
                _file.GlobalOptedOut.Add(identity);
                SendNotice(client, ChatChannelNoticeKind.StorageError, "Global");
                return;
            }

            SendRoster(client, clients);
            SendNotice(client, ChatChannelNoticeKind.Joined, "Global");
            return;
        }

        if (!TryNormalizeName(rawName, out string name))
        {
            SendNotice(client, ChatChannelNoticeKind.BadName, rawName);
            return;
        }

        if (!_file.ByName.TryGetValue(name, out var ch))
        {
            if (!client.IsAdmin && AllowPlayerChannels)
            {
                Create(client, seat, identity, clients, name, arg, flags);
                return;
            }

            var reason = client.IsAdmin || AllowPlayerChannels
                ? ChatChannelNoticeKind.NotFound
                : ChatChannelNoticeKind.PlayerChannelsOff;
            SendNotice(client, reason, name);
            return;
        }

        if (ch.IsMember(identity))
        {
            SendNotice(client, ChatChannelNoticeKind.AlreadyMember, ch.Name);
            SendRoster(client, clients);
            return;
        }

        bool invited = ch.Invited.Contains(identity);
        if (!client.IsAdmin)
        {
            if (ch.Kicked.Contains(identity))
            {
                SendNotice(client, ChatChannelNoticeKind.BannedFromChannel, ch.Name);
                return;
            }

            if (ch.InviteOnly && !invited)
            {
                SendNotice(client, ChatChannelNoticeKind.InviteRequired, ch.Name);
                return;
            }

            if (ch.HasPassword && !invited && !ch.CheckPassword(arg))
            {
                SendNotice(client, ChatChannelNoticeKind.WrongPassword, ch.Name);
                return;
            }
        }

        bool hadOptOut = ch.OptedOut.Remove(identity);
        bool hadKicked = ch.Kicked.Remove(identity);
        bool hadInvite = ch.Invited.Remove(identity);
        bool addedMember = ch.Members.Add(identity);
        if (!_file.Save())
        {
            if (hadOptOut) ch.OptedOut.Add(identity);
            if (hadKicked) ch.Kicked.Add(identity);
            if (hadInvite) ch.Invited.Add(identity);
            if (addedMember) ch.Members.Remove(identity);
            SendNotice(client, ChatChannelNoticeKind.StorageError, ch.Name);
            return;
        }

        BroadcastRosters(clients);
        SendNotice(client, ChatChannelNoticeKind.Joined, ch.Name);
        Console.WriteLine($"chat      join [{ch.Name}] by {client.LogName}");
    }

    void Create(HubClient client, Player.PlayerSeat seat, string identity, IReadOnlyList<HubClient> clients, string rawName, string password,
        byte flags)
    {
        if (!client.IsAdmin)
        {
            if (!AllowPlayerChannels)
            {
                SendNotice(client, ChatChannelNoticeKind.PlayerChannelsOff, rawName);
                return;
            }

            if (moderation.IsMuted(identity))
            {
                SendNotice(client, ChatChannelNoticeKind.Muted, rawName);
                return;
            }

            int owned = _file.Channels.Count(c => !c.AdminChannel && c.OwnerId == identity);
            if (owned >= HubProtocol.MaxChannelsPerPlayer)
            {
                SendNotice(client, ChatChannelNoticeKind.TooManyChannels, rawName);
                return;
            }
        }

        if (_file.Channels.Count >= HubProtocol.MaxCustomChannels)
        {
            SendNotice(client, ChatChannelNoticeKind.TooManyChannels, rawName);
            return;
        }

        if (!TryNormalizeName(rawName, out string name))
        {
            SendNotice(client, ChatChannelNoticeKind.BadName, rawName);
            return;
        }

        if (_file.ByName.ContainsKey(name))
        {
            SendNotice(client, ChatChannelNoticeKind.Exists, name);
            return;
        }

        if (password.Length > HubProtocol.MaxChannelPasswordChars)
        {
            SendNotice(client, ChatChannelNoticeKind.PasswordTooLong, name);
            return;
        }

        ushort id = _file.AllocateId();
        if (id == 0)
        {
            SendNotice(client, ChatChannelNoticeKind.TooManyChannels, name);
            return;
        }

        var channelFlags = (ChatChannelFlags)flags;
        bool adminCh = client.IsAdmin;
        var ch = new ChatChannelState(id, name, adminCh, adminCh ? "" : identity, adminCh ? "Server" : seat.Name)
        {
            DefaultJoined = adminCh && channelFlags.HasFlag(ChatChannelFlags.DefaultJoined),
            AllowOptOut = !adminCh || channelFlags.HasFlag(ChatChannelFlags.AllowOptOut),
            InviteOnly = channelFlags.HasFlag(ChatChannelFlags.InviteOnly),
        };
        if (password.Length > 0) ch.SetPassword(password);
        if (!ch.DefaultJoined) ch.Members.Add(identity);

        _file.AddInMemory(ch);
        if (!_file.Save())
        {
            _file.RemoveInMemory(ch);
            SendNotice(client, ChatChannelNoticeKind.StorageError, name);
            return;
        }

        BroadcastRosters(clients);
        SendNotice(client, ChatChannelNoticeKind.Created, ch.Name);
        Console.WriteLine($"chat      create [{ch.Name}] ({(adminCh ? "admin" : "player")}) by {client.LogName}");
    }

    void Leave(HubClient client, string identity, IReadOnlyList<HubClient> clients, string rawName)
    {
        string trimmed = rawName.Trim();
        if (trimmed.Equals("global", StringComparison.OrdinalIgnoreCase))
        {
            if (!AllowGlobalOptOut)
            {
                SendNotice(client, ChatChannelNoticeKind.GlobalOptOutOff, "Global");
                return;
            }

            if (!_file.GlobalOptedOut.Add(identity))
            {
                SendNotice(client, ChatChannelNoticeKind.NotMember, "Global");
                SendRoster(client, clients);
                return;
            }

            if (!_file.Save())
            {
                _file.GlobalOptedOut.Remove(identity);
                SendNotice(client, ChatChannelNoticeKind.StorageError, "Global");
                return;
            }

            SendRoster(client, clients);
            SendNotice(client, ChatChannelNoticeKind.Left, "Global");
            return;
        }

        if (!TryFindChannel(rawName, out var ch))
        {
            SendNotice(client, ChatChannelNoticeKind.NotFound, rawName.Trim());
            return;
        }

        if (!ch.IsMember(identity))
        {
            SendNotice(client, ChatChannelNoticeKind.NotMember, ch.Name);
            return;
        }

        if (!ch.AllowOptOut && !CanManage(client, identity, ch))
        {
            SendNotice(client, ChatChannelNoticeKind.OptOutForbidden, ch.Name);
            return;
        }

        bool removedMember = ch.Members.Remove(identity);
        bool addedOptOut = ch.DefaultJoined && ch.OptedOut.Add(identity);
        if (!_file.Save())
        {
            if (removedMember) ch.Members.Add(identity);
            if (addedOptOut) ch.OptedOut.Remove(identity);
            SendNotice(client, ChatChannelNoticeKind.StorageError, ch.Name);
            return;
        }

        BroadcastRosters(clients);
        SendNotice(client, ChatChannelNoticeKind.Left, ch.Name);
        Console.WriteLine($"chat      leave [{ch.Name}] by {client.LogName}");
    }

    void Delete(HubClient client, string identity, IReadOnlyList<HubClient> clients, string rawName)
    {
        if (!TryFindChannel(rawName, out var ch))
        {
            SendNotice(client, ChatChannelNoticeKind.NotFound, rawName.Trim());
            return;
        }

        if (!CanManage(client, identity, ch))
        {
            SendNotice(client, ChatChannelNoticeKind.NotAllowed, ch.Name);
            return;
        }

        var notified = HubChat.Seated(clients).Where(c => c != client && c.PlayerId is { } pid && ch.IsMember(pid)).ToList();
        _file.RemoveInMemory(ch);
        if (!_file.Save())
        {
            _file.AddInMemory(ch);
            SendNotice(client, ChatChannelNoticeKind.StorageError, ch.Name);
            return;
        }

        BroadcastRosters(clients);
        SendNotice(client, ChatChannelNoticeKind.Deleted, ch.Name);
        foreach (var member in notified) SendNotice(member, ChatChannelNoticeKind.Deleted, ch.Name);
        Console.WriteLine($"chat      delete [{ch.Name}] by {client.LogName}");
    }

    void Invite(HubClient client, Player.PlayerSeat seat, string identity, IReadOnlyList<HubClient> clients, string rawName, string targetName)
    {
        if (!TryFindChannel(rawName, out var ch))
        {
            SendNotice(client, ChatChannelNoticeKind.NotFound, rawName.Trim());
            return;
        }

        if (!CanManage(client, identity, ch))
        {
            SendNotice(client, ChatChannelNoticeKind.NotAllowed, ch.Name);
            return;
        }

        if (!client.IsAdmin && moderation.IsMuted(identity))
        {
            SendNotice(client, ChatChannelNoticeKind.Muted, ch.Name);
            return;
        }

        var target = HubChat.FindSeatedByName(clients, targetName);
        if (target?.PlayerId is not { } targetId || target.Seat is not { } targetSeat)
        {
            SendNotice(client, ChatChannelNoticeKind.PlayerNotFound, ch.Name, targetName.Trim());
            return;
        }

        if (ch.IsMember(targetId))
        {
            SendNotice(client, ChatChannelNoticeKind.AlreadyMember, ch.Name, targetSeat.Name);
            return;
        }

        if (!ch.Kicked.Contains(targetId) && ch.Invited.Contains(targetId))
        {
            SendNotice(client, ChatChannelNoticeKind.InviteSent, ch.Name, targetSeat.Name);
            return;
        }

        bool hadKicked = ch.Kicked.Remove(targetId);
        bool addedInvite = ch.Invited.Add(targetId);
        if (!_file.Save())
        {
            if (hadKicked) ch.Kicked.Add(targetId);
            if (addedInvite) ch.Invited.Remove(targetId);
            SendNotice(client, ChatChannelNoticeKind.StorageError, ch.Name);
            return;
        }

        BroadcastRosters(clients);
        SendNotice(client, ChatChannelNoticeKind.InviteSent, ch.Name, targetSeat.Name);
        SendNotice(target, ChatChannelNoticeKind.Invited, ch.Name, seat.Name);
    }

    void Kick(HubClient client, string identity, IReadOnlyList<HubClient> clients, string rawName, string targetName)
    {
        if (!TryFindChannel(rawName, out var ch))
        {
            SendNotice(client, ChatChannelNoticeKind.NotFound, rawName.Trim());
            return;
        }

        if (!CanManage(client, identity, ch))
        {
            SendNotice(client, ChatChannelNoticeKind.NotAllowed, ch.Name);
            return;
        }

        var target = HubChat.FindSeatedByName(clients, targetName);
        if (target?.PlayerId is not { } targetId || target.Seat is not { } targetSeat)
        {
            SendNotice(client, ChatChannelNoticeKind.PlayerNotFound, ch.Name, targetName.Trim());
            return;
        }

        if (target == client || target.IsHost || (target.IsAdmin && !client.IsAdmin))
        {
            SendNotice(client, ChatChannelNoticeKind.Protected, ch.Name, targetSeat.Name);
            return;
        }

        if (!ch.Members.Contains(targetId) && !ch.Invited.Contains(targetId) && ch.Kicked.Contains(targetId)
            && (!ch.DefaultJoined || ch.OptedOut.Contains(targetId)))
        {
            SendNotice(client, ChatChannelNoticeKind.KickSent, ch.Name, targetSeat.Name);
            return;
        }

        bool hadMember = ch.Members.Remove(targetId);
        bool hadInvite = ch.Invited.Remove(targetId);
        bool addedKick = ch.Kicked.Add(targetId);
        bool addedOptOut = ch.DefaultJoined && ch.OptedOut.Add(targetId);
        if (!_file.Save())
        {
            if (hadMember) ch.Members.Add(targetId);
            if (hadInvite) ch.Invited.Add(targetId);
            if (addedKick) ch.Kicked.Remove(targetId);
            if (addedOptOut) ch.OptedOut.Remove(targetId);
            SendNotice(client, ChatChannelNoticeKind.StorageError, ch.Name);
            return;
        }

        BroadcastRosters(clients);
        SendNotice(client, ChatChannelNoticeKind.KickSent, ch.Name, targetSeat.Name);
        SendNotice(target, ChatChannelNoticeKind.Kicked, ch.Name, client.Seat?.Name ?? "Server");
        Console.WriteLine($"chat      kick [{ch.Name}] {target.LogName} by {client.LogName}");
    }

    void SetPassword(HubClient client, string identity, IReadOnlyList<HubClient> clients, string rawName, string password)
    {
        if (!TryFindChannel(rawName, out var ch))
        {
            SendNotice(client, ChatChannelNoticeKind.NotFound, rawName.Trim());
            return;
        }

        if (!CanManage(client, identity, ch))
        {
            SendNotice(client, ChatChannelNoticeKind.NotAllowed, ch.Name);
            return;
        }

        if (password.Length > HubProtocol.MaxChannelPasswordChars)
        {
            SendNotice(client, ChatChannelNoticeKind.PasswordTooLong, ch.Name);
            return;
        }

        if (password.Length == 0 && !ch.HasPassword)
        {
            SendNotice(client, ChatChannelNoticeKind.Updated, ch.Name);
            return;
        }

        string oldSalt = ch.PasswordSalt, oldHash = ch.PasswordHash;
        ch.SetPassword(password);
        if (!_file.Save())
        {
            ch.RestorePassword(oldSalt, oldHash);
            SendNotice(client, ChatChannelNoticeKind.StorageError, ch.Name);
            return;
        }

        BroadcastRosters(clients);
        SendNotice(client, ChatChannelNoticeKind.Updated, ch.Name);
    }

    void SetFlag(HubClient client, string identity, IReadOnlyList<HubClient> clients, string rawName, ChFlagTarget target, bool value)
    {
        if (!TryFindChannel(rawName, out var ch))
        {
            SendNotice(client, ChatChannelNoticeKind.NotFound, rawName.Trim());
            return;
        }

        bool allowed = target is ChFlagTarget.DefaultJoined or ChFlagTarget.AllowOptOut
            ? client.IsAdmin
            : CanManage(client, identity, ch);
        if (!allowed)
        {
            SendNotice(client, ChatChannelNoticeKind.NotAllowed, ch.Name);
            return;
        }

        bool oldVal = target switch
        {
            ChFlagTarget.InviteOnly => ch.InviteOnly,
            ChFlagTarget.DefaultJoined => ch.DefaultJoined,
            _ => ch.AllowOptOut,
        };
        if (oldVal == value)
        {
            SendNotice(client, ChatChannelNoticeKind.Updated, ch.Name);
            return;
        }
        List<string>? clearedOptOuts = target == ChFlagTarget.AllowOptOut && !value && ch.OptedOut.Count > 0 ? [.. ch.OptedOut] : null;
        ApplyFlag(ch, target, value);
        if (clearedOptOuts is not null) ch.OptedOut.Clear();
        if (!_file.Save())
        {
            ApplyFlag(ch, target, oldVal);
            if (clearedOptOuts is not null) foreach (string id in clearedOptOuts) ch.OptedOut.Add(id);
            SendNotice(client, ChatChannelNoticeKind.StorageError, ch.Name);
            return;
        }

        BroadcastRosters(clients);
        SendNotice(client, ChatChannelNoticeKind.Updated, ch.Name);
    }

    static void ApplyFlag(ChatChannelState ch, ChFlagTarget target, bool value)
    {
        switch (target)
        {
            case ChFlagTarget.InviteOnly: ch.InviteOnly = value; break;
            case ChFlagTarget.DefaultJoined: ch.DefaultJoined = value; break;
            case ChFlagTarget.AllowOptOut: ch.AllowOptOut = value; break;
        }
    }

    bool TryFindChannel(string rawName, out ChatChannelState ch)
    {
        string key = TryNormalizeName(rawName, out string normalized) ? normalized : rawName.Trim();
        return _file.ByName.TryGetValue(key, out ch!);
    }

    bool TakeActionRate(string identity)
    {
        long now = Stopwatch.GetTimestamp();
        var (left, at) = _actionRates.GetValueOrDefault(identity, (ActionBurst, now));
        double refill = Stopwatch.GetElapsedTime(at, now) / ActionRefill;
        left = Math.Min(ActionBurst, left + (double.IsFinite(refill) ? refill : ActionBurst));
        if (left < 1)
        {
            _actionRates[identity] = (left, now);
            return false;
        }

        _actionRates[identity] = (left - 1, now);
        return true;
    }

    static bool CanManage(HubClient client, string identity, ChatChannelState ch) =>
        client.IsAdmin || (!ch.AdminChannel && ch.OwnerId == identity && !ch.Kicked.Contains(identity));

    /// <summary>
    /// Validates and normalizes a custom chat channel name: collapsed single spaces, 1 to <see cref="HubProtocol.MaxChannelNameChars"/> chars,
    /// contains a letter or digit, no quotes, backslashes, or leading command/mention/shout markers, and not a reserved built-in channel name.
    /// </summary>
    internal static bool TryNormalizeName(string raw, out string normalized)
    {
        normalized = "";
        string flat = HubProtocol.Flatten(raw).Trim();
        if (flat.Length == 0) return false;

        var sb = new StringBuilder(flat.Length);
        bool prevSpace = false;
        bool hasAlnum = false;
        foreach (char c in flat)
        {
            if (c is '"' or '\\') return false;
            if (char.IsWhiteSpace(c))
            {
                if (!prevSpace) sb.Append(' ');
                prevSpace = true;
                continue;
            }

            prevSpace = false;
            if (char.IsLetterOrDigit(c)) hasAlnum = true;
            sb.Append(c);
        }

        string clean = sb.ToString();
        if (clean.Length == 0 || clean.Length > HubProtocol.MaxChannelNameChars || !hasAlnum) return false;
        if (clean[0] is '/' or '@' or '#') return false;
        if (ReservedNames.Contains(clean)) return false;

        normalized = clean;
        return true;
    }

    /// <summary>
    /// Builds the channel roster visible to <paramref name="client"/>.
    /// </summary>
    public ChatChannelRoster RosterFor(HubClient client, IReadOnlyList<HubClient> clients)
    {
        Span<int> online = stackalloc int[_file.Channels.Count];
        CountMembers(clients, online);
        return BuildRoster(client, online);
    }

    /// <summary>
    /// Online members in channel order for one tick-thread broadcast. There are at most <see cref="HubProtocol.MaxCustomChannels"/> channels.
    /// </summary>
    void CountMembers(IReadOnlyList<HubClient> clients, Span<int> online)
    {
        if (online.IsEmpty) return;

        online.Clear();
        foreach (var other in HubChat.Seated(clients))
        {
            if (other.PlayerId is not { } identity) continue;

            for (int i = 0; i < online.Length; i++)
            {
                if (_file.Channels[i].IsMember(identity)) online[i]++;
            }
        }
    }

    /// <summary>
    /// Only the counts are common to every recipient. Visibility, permissions and membership flags are personal.
    /// </summary>
    ChatChannelRoster BuildRoster(HubClient client, ReadOnlySpan<int> online)
    {
        string identity = client.PlayerId ?? "";
        var serverFlags = HubChatTranslation.FlagsOf(settings);
        if (AllowPlayerChannels) serverFlags |= ChatServerFlags.AllowPlayerChannels;
        if (AllowGlobalOptOut) serverFlags |= ChatServerFlags.AllowGlobalOptOut;
        if (IsGlobalMember(identity)) serverFlags |= ChatServerFlags.GlobalJoined;

        if (online.IsEmpty) return new ChatChannelRoster(serverFlags, []);

        var list = new List<ChatChannelView>();
        for (int i = 0; i < online.Length; i++)
        {
            var ch = _file.Channels[i];
            bool member = ch.IsMember(identity);
            bool invited = ch.Invited.Contains(identity);
            bool kicked = ch.Kicked.Contains(identity);
            bool isPublic = !ch.InviteOnly && !ch.HasPassword;
            bool manage = CanManage(client, identity, ch);
            bool visible = client.IsAdmin || manage || member || invited || (isPublic && !kicked);
            if (!visible) continue;

            var flags = ChatChannelFlags.None;
            if (ch.AdminChannel) flags |= ChatChannelFlags.AdminChannel;
            if (ch.DefaultJoined) flags |= ChatChannelFlags.DefaultJoined;
            if (ch.AllowOptOut) flags |= ChatChannelFlags.AllowOptOut;
            if (ch.InviteOnly) flags |= ChatChannelFlags.InviteOnly;
            if (ch.HasPassword) flags |= ChatChannelFlags.HasPassword;
            if (member) flags |= ChatChannelFlags.Joined;
            if (invited) flags |= ChatChannelFlags.Invited;
            if (manage) flags |= ChatChannelFlags.CanManage;

            list.Add(new ChatChannelView(ch.Id, ch.Name, flags, ch.OwnerName, online[i]));
        }

        return new ChatChannelRoster(serverFlags, list);
    }

    /// <summary>
    /// Sends <paramref name="client"/> its current channel roster.
    /// </summary>
    public void SendRoster(HubClient client, IReadOnlyList<HubClient> clients)
    {
        Span<int> online = stackalloc int[_file.Channels.Count];
        CountMembers(clients, online);
        SendCountedRoster(client, online);
    }

    /// <summary>
    /// Writes a personal roster with the channel totals counted for this send.
    /// </summary>
    void SendCountedRoster(HubClient client, ReadOnlySpan<int> online)
    {
        if (client.Phase != ClientPhase.Active || !client.Connection.IsOpen) return;

        _writer.Reset();
        HubProtocol.WriteChatChannels(_writer, BuildRoster(client, online));
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Sends every seated client its current channel roster.
    /// </summary>
    public void BroadcastRosters(IReadOnlyList<HubClient> clients)
    {
        Span<int> online = stackalloc int[_file.Channels.Count];
        CountMembers(clients, online);
        foreach (var client in HubChat.Seated(clients)) SendCountedRoster(client, online);
    }

    void SendNotice(HubClient client, ChatChannelNoticeKind kind, string channel, string detail = "")
    {
        if (!client.Connection.IsOpen) return;

        _writer.Reset();
        HubProtocol.WriteChatChannelNotice(_writer, new ChatChannelNotice(kind, channel, detail));
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Executes an operator RCON <c>channels ...</c> command on the tick thread.
    /// </summary>
    public string ExecuteRcon(IReadOnlyList<HubClient> clients, string args)
    {
        var tokens = HubProtocol.SplitArgs(args);
        if (tokens.Count == 0 || tokens[0] == "--json") return ListRcon(clients, json: tokens.Count > 0);

        string sub = tokens[0].ToLowerInvariant();
        switch (sub)
        {
            case "add":
                return RconAdd(clients, tokens);
            case "set":
                return RconSet(clients, tokens);
            case "delete":
                return RconDelete(clients, tokens);
            case "allow-players":
                return RconSwitch(clients, tokens, allowPlayers: true);
            case "global-opt-out":
                return RconSwitch(clients, tokens, allowPlayers: false);
            case "reload":
                if (!_file.Reload()) return "error: Failed to reload chat channels.";
                BroadcastRosters(clients);
                return $"Reloaded {_file.Channels.Count} channel(s).";
            default:
                return "Usage: channels [--json] | add <name> [--default] [--no-opt-out] [--invite-only] [--password <pw>] | "
                    + "set <name> [--default on|off] [--opt-out on|off] [--invite-only on|off] [--password <pw>|off] | "
                    + "delete <name> | allow-players <on|off> | global-opt-out <on|off> | reload";
        }
    }

    /// <summary>
    /// Operator listing with the same online counts used in player rosters.
    /// </summary>
    string ListRcon(IReadOnlyList<HubClient> clients, bool json)
    {
        var online = new int[_file.Channels.Count];
        CountMembers(clients, online);
        var items = _file.Channels.Select((ch, index) => new
        {
            id = ch.Id,
            name = ch.Name,
            admin = ch.AdminChannel,
            owner = ch.OwnerName,
            defaultJoined = ch.DefaultJoined,
            allowOptOut = ch.AllowOptOut,
            inviteOnly = ch.InviteOnly,
            hasPassword = ch.HasPassword,
            onlineMembers = online[index],
        }).ToList();

        if (json)
        {
            return JsonSerializer.Serialize(new
            {
                allowPlayerChannels = AllowPlayerChannels,
                allowGlobalOptOut = AllowGlobalOptOut,
                channels = items,
            });
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Player channels: {(AllowPlayerChannels ? "on" : "off")}, Global opt-out: {(AllowGlobalOptOut ? "on" : "off")}");
        if (items.Count == 0)
        {
            sb.Append("No custom channels.");
            return sb.ToString();
        }

        foreach (var ch in items)
        {
            var tags = new List<string> { ch.admin ? "admin" : $"player:{ch.owner}" };
            if (ch.defaultJoined) tags.Add("default");
            if (!ch.allowOptOut) tags.Add("no-opt-out");
            if (ch.inviteOnly) tags.Add("invite-only");
            if (ch.hasPassword) tags.Add("password");
            sb.AppendLine($"[{ch.id}] {ch.name} ({string.Join(", ", tags)}) - {ch.onlineMembers} online");
        }

        return sb.ToString().TrimEnd();
    }

    string RconAdd(IReadOnlyList<HubClient> clients, List<string> tokens)
    {
        if (tokens.Count < 2) return "usage: channels add <name> [--default] [--no-opt-out] [--invite-only] [--password <pw>]";
        if (!TryNormalizeName(tokens[1], out string name)) return $"error: Invalid channel name: {tokens[1]}";
        if (_file.ByName.ContainsKey(name)) return $"error: Channel already exists: {name}";
        if (_file.Channels.Count >= HubProtocol.MaxCustomChannels) return "error: Maximum custom channel count reached.";

        bool defaultJoined = false, allowOptOut = true, inviteOnly = false;
        string password = "";
        for (int i = 2; i < tokens.Count; i++)
        {
            switch (tokens[i].ToLowerInvariant())
            {
                case "--default": defaultJoined = true; break;
                case "--no-opt-out": allowOptOut = false; break;
                case "--invite-only": inviteOnly = true; break;
                case "--password":
                    if (i + 1 >= tokens.Count) return "error: Missing value for --password";
                    password = tokens[++i];
                    break;
                default: return $"error: Unknown option: {tokens[i]}";
            }
        }

        if (password.Length > HubProtocol.MaxChannelPasswordChars) return "error: Channel password is too long.";
        ushort id = _file.AllocateId();
        if (id == 0) return "error: No channel IDs remain.";

        var ch = new ChatChannelState(id, name, adminChannel: true, "", "Server")
        {
            DefaultJoined = defaultJoined,
            AllowOptOut = allowOptOut,
            InviteOnly = inviteOnly,
        };
        if (password.Length > 0) ch.SetPassword(password);

        _file.AddInMemory(ch);
        if (!_file.Save())
        {
            _file.RemoveInMemory(ch);
            return "error: Failed to save chat channels.";
        }

        BroadcastRosters(clients);
        return $"Created channel [{ch.Name}] (#{ch.Id}).";
    }

    string RconSet(IReadOnlyList<HubClient> clients, List<string> tokens)
    {
        if (tokens.Count < 4)
            return "usage: channels set <name> [--default on|off] [--opt-out on|off] [--invite-only on|off] [--password <pw>|off]";
        if (!TryFindChannel(tokens[1], out var ch)) return $"error: No such channel: {tokens[1]}";

        bool oldDefault = ch.DefaultJoined, oldOptOut = ch.AllowOptOut, oldInvite = ch.InviteOnly;
        bool newDefault = oldDefault, newOptOut = oldOptOut, newInvite = oldInvite;
        string? newPassword = null;
        for (int i = 2; i < tokens.Count; i += 2)
        {
            if (i + 1 >= tokens.Count) return $"error: Missing value for {tokens[i]}";
            string opt = tokens[i].ToLowerInvariant(), val = tokens[i + 1];
            switch (opt)
            {
                case "--default":
                    if (!TryParseSwitch(val, out newDefault)) return $"error: Expected on or off for --default: {val}";
                    break;
                case "--opt-out":
                    if (!TryParseSwitch(val, out newOptOut)) return $"error: Expected on or off for --opt-out: {val}";
                    break;
                case "--invite-only":
                    if (!TryParseSwitch(val, out newInvite)) return $"error: Expected on or off for --invite-only: {val}";
                    break;
                case "--password":
                    if (val.Equals("off", StringComparison.OrdinalIgnoreCase)) newPassword = "";
                    else if (val.Length > HubProtocol.MaxChannelPasswordChars) return "error: Channel password is too long.";
                    else newPassword = val;
                    break;
                default:
                    return $"error: Unknown option: {tokens[i]}";
            }
        }

        string oldSalt = ch.PasswordSalt, oldHash = ch.PasswordHash;
        List<string>? clearedOptOuts = oldOptOut && !newOptOut && ch.OptedOut.Count > 0 ? [.. ch.OptedOut] : null;
        ch.DefaultJoined = newDefault;
        ch.AllowOptOut = newOptOut;
        ch.InviteOnly = newInvite;
        if (clearedOptOuts is not null) ch.OptedOut.Clear();
        if (newPassword is not null) ch.SetPassword(newPassword);

        if (!_file.Save())
        {
            ch.DefaultJoined = oldDefault;
            ch.AllowOptOut = oldOptOut;
            ch.InviteOnly = oldInvite;
            if (clearedOptOuts is not null) foreach (string id in clearedOptOuts) ch.OptedOut.Add(id);
            ch.RestorePassword(oldSalt, oldHash);
            return "error: Failed to save chat channels.";
        }

        BroadcastRosters(clients);
        return $"Updated channel [{ch.Name}].";
    }

    string RconDelete(IReadOnlyList<HubClient> clients, List<string> tokens)
    {
        if (tokens.Count < 2) return "usage: channels delete <name>";
        if (!TryFindChannel(tokens[1], out var ch)) return $"error: No such channel: {tokens[1]}";

        var notified = HubChat.Seated(clients).Where(c => c.PlayerId is { } pid && ch.IsMember(pid)).ToList();
        _file.RemoveInMemory(ch);
        if (!_file.Save())
        {
            _file.AddInMemory(ch);
            return "error: Failed to save chat channels.";
        }

        BroadcastRosters(clients);
        foreach (var member in notified) SendNotice(member, ChatChannelNoticeKind.Deleted, ch.Name);
        return $"Deleted channel [{ch.Name}].";
    }

    string RconSwitch(IReadOnlyList<HubClient> clients, List<string> tokens, bool allowPlayers)
    {
        if (tokens.Count < 2 || !TryParseSwitch(tokens[1], out bool value))
            return $"usage: channels {(allowPlayers ? "allow-players" : "global-opt-out")} <on|off>";

        bool? old = allowPlayers ? _file.AllowPlayerChannels : _file.AllowGlobalOptOut;
        if (allowPlayers) _file.AllowPlayerChannels = value;
        else _file.AllowGlobalOptOut = value;

        if (!_file.Save())
        {
            if (allowPlayers) _file.AllowPlayerChannels = old;
            else _file.AllowGlobalOptOut = old;
            return "error: Failed to save chat channels.";
        }

        BroadcastRosters(clients);
        return allowPlayers
            ? $"Player-created chat channels: {(value ? "on" : "off")}."
            : $"Global chat opt-out: {(value ? "on" : "off")}.";
    }

    static bool TryParseSwitch(string text, out bool value)
    {
        if (text.Equals("on", StringComparison.OrdinalIgnoreCase) || text.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (text.Equals("off", StringComparison.OrdinalIgnoreCase) || text.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        value = false;
        return false;
    }

    public void Dispose() => _writer.Dispose();
}
