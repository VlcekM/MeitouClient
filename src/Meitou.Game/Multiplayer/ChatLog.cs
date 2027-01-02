using System.Diagnostics;
using System.Globalization;
using Meitou.Game.Host;
using Meitou.Game.Host.Replica;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// A line of the chat as this game keeps it: a player's message, or a notice of the game's own (a refusal, an ignore, a player joining or leaving, the
/// guide).
/// </summary>
/// <param name="Channel">Where it was said; null for a notice.</param>
/// <param name="Sender">The sender's name (empty for a notice).</param>
/// <param name="SenderTag">The server's tag of the sender (<see cref="ChatLine.SenderTag"/>; empty for a notice).</param>
/// <param name="Text">The text, plain.</param>
/// <param name="At">The clock (<see cref="Stopwatch.GetTimestamp"/>) it arrived at.</param>
sealed record ChatEntry(ChatChannel? Channel, string Sender, string SenderTag, string Text, long At)
{
    /// <summary>
    /// Whether the sender was an admin when they said it (<see cref="ChatLine.IsAdmin"/>).
    /// </summary>
    public bool IsAdmin { get; init; }

    /// <summary>
    /// The sender disabled the admin colour when sending this message.
    /// </summary>
    public bool PlainAdminName { get; init; }

    /// <summary>
    /// Server-selected badge in the low three bits and palette index above.
    /// </summary>
    public byte BadgeStyle { get; init; }

    /// <summary>
    /// Admin-granted custom title name when <see cref="BadgeStyle"/> identifies <see cref="Simulation.Progression.ChatBadge.Custom"/>.
    /// </summary>
    public string CustomTitle { get; init; } = "";

    /// <summary>
    /// Optional <c>#RRGGBB</c> hex color for <see cref="CustomTitle"/>, or empty for the unmodified name color.
    /// </summary>
    public string CustomColor { get; init; } = "";

    /// <summary>
    /// Whether the sender carried a Meitou-grade weapon when they said it (<see cref="ChatLine.HasMeitou"/>).
    /// </summary>
    public bool HasMeitou { get; init; }

    /// <summary>
    /// Whether the server itself said it (its operator's announcement or its own news), named "Server" and drawn orange.
    /// </summary>
    public bool IsServer { get; init; }

    /// <summary>
    /// Whether this line was sent by this player's own seat (not the server and matching the seat's name).
    /// </summary>
    public bool IsOwn { get; init; }

    /// <summary>
    /// Whether the sender shouted the line (prefixed with <c>#</c>): drawn larger, bold and all caps in the Meitou UI.
    /// </summary>
    public bool IsShout { get; init; }

    /// <summary>
    /// This computer's time of day when the line arrived (the wire carries none), shown before it (<see cref="ChatInk.TimePrefix"/>).
    /// </summary>
    public DateTime Time { get; init; } = DateTime.Now;

    /// <summary>
    /// Whether this is a notice of the game's own.
    /// </summary>
    public bool IsNotice => Channel is null;

    /// <summary>
    /// Whether this is a notice of a player joining or leaving (<see cref="SeatPresence"/>), drawn orange.
    /// </summary>
    public bool IsPresence { get; init; }

    /// <summary>
    /// Whether this is a notice of the chat's guide (<see cref="ChatHelp"/>: the tip on joining, <c>/help</c>), drawn in the names' colour.
    /// </summary>
    public bool IsGuide { get; init; }

    /// <summary>
    /// The mentions (<see cref="ChatPings.FindAll"/>) and shared places (<see cref="ChatLocation.FindAll"/>) in <see cref="Text"/>, in order; none for a
    /// notice.
    /// </summary>
    public IReadOnlyList<ChatMention> Mentions { get; init; } = [];

    /// <summary>
    /// Whether one of <see cref="Mentions"/> names this player in another's line (it pings).
    /// </summary>
    public bool NamesMe => Mentions.Any(static m => m.Own);

    /// <summary>
    /// The server-assigned id of a <see cref="ChatChannel.Custom"/> entry's channel (0 for built-in channels).
    /// </summary>
    public ushort CustomChannelId { get; init; }

    /// <summary>
    /// The server's number of the line (<see cref="ChatLine.Id"/>), which a translation names; 0 none.
    /// </summary>
    public uint LineId { get; init; }

    /// <summary>
    /// The number this game gave the line for the player's own translation service (<see cref="MachineTranslationSetup.Chat"/>); 0 none.
    /// </summary>
    public long OwnKey { get; init; }

    /// <summary>
    /// The text as its sender wrote it, when <see cref="Text"/> is the server's translation of it; null for a line not translated.
    /// </summary>
    public string? Original { get; init; }

    /// <summary>
    /// The service that translated the line (<see cref="Original"/>).
    /// </summary>
    public Meitou.Translation.TranslatorKind TranslatedBy { get; init; }

    /// <summary>
    /// The display name of a <see cref="ChatChannel.Custom"/> entry's channel (empty for built-in channels).
    /// </summary>
    public string CustomChannelName { get; init; } = "";

    /// <summary>
    /// The recipient's seat name on a <see cref="ChatChannel.Whisper"/> entry (empty for other channels).
    /// </summary>
    public string Recipient { get; init; } = "";

    /// <summary>
    /// Identifies the built-in or custom channel of this entry (null for notices).
    /// </summary>
    public ChatTopic? Topic => Channel is { } ch ? new ChatTopic(ch, CustomChannelId) : null;
}

/// <summary>
/// The chat's lines in this game (docs/replication.md "Chat"): what the server's connection delivered, at most <see cref="MaxLines"/>, the lines of the
/// players this player ignores left out, and the notices. It starts over when the game leaves its server or plays another (a reconnect to the same
/// server keeps it). Game's thread only.
/// </summary>
sealed class ChatLog(Action<string> announce)
{
    #region Lines

    /// <summary>
    /// The most lines kept (the scrollback).
    /// </summary>
    const int MaxLines = 200;

    /// <summary>
    /// What a quick command refused in Clans says: the mode keeps one player's rewind from every clan, so the pair is an admin's there
    /// (<see cref="HubHost.QuickGate"/>).
    /// </summary>
    const string QuickAdminText = "Only the server's admins can quicksave or quickload on a Clans server.";

    /// <summary>
    /// What a quick command told to be busy says: busy is the minute the pair keeps as much as another save or load being written, and the
    /// server answers with the one <see cref="HostResult"/> both are (<see cref="HubHost"/>).
    /// </summary>
    const string QuickBusyText = "The server allows each quick command once a minute and one save or load at a time; try again in a moment.";

    /// <summary>
    /// The lines, the oldest first.
    /// </summary>
    readonly List<ChatEntry> _lines = [];

    /// <summary>
    /// The most recent line per speaker, fading out after <see cref="HoldSeconds"/> (<see cref="SpeechAlphaOf"/>).
    /// </summary>
    readonly List<(SpeechBubble Bubble, ChatEntry Entry)> _speech = [];

    /// <summary>
    /// Character IDs belong to one world. A reload clears bubbles while preserving the conversation.
    /// </summary>
    long _speechEpoch;

    /// <summary>
    /// The messages still visible above their speakers.
    /// </summary>
    internal IReadOnlyList<(SpeechBubble Bubble, ChatEntry Entry)> Speech => _speech;

    /// <summary>
    /// The server the lines are of (its address as given); null when none.
    /// </summary>
    string? _remote;

    /// <summary>
    /// The players joining and leaving, told as notices.
    /// </summary>
    readonly SeatPresence _presence = new();

    /// <summary>
    /// Whether the guide's tip was told on this server (a reconnect to it does not tell it again).
    /// </summary>
    bool _guided;

    /// <summary>
    /// Admin title syntax in help and rejected requests.
    /// </summary>
    internal static string TitleUsage => Loc.Tr("/granttitle or /revoketitle <title> <player> [#RRGGBB]");

    /// <summary>
    /// The serial of the last server answer looked at by <see cref="TakeQuickAnswer"/>.
    /// </summary>
    int _shownAnswer;

    /// <summary>
    /// The quick commands this player's chat box sent (<see cref="AskedQuick"/>) whose answer is not looked at yet, one count per kind: the
    /// server answers save and load kinds for the host window's own requests too, and only the commands typed are ones to speak about.
    /// </summary>
    int _askedSave, _askedLoad;

    /// <summary>
    /// The lines, the oldest first.
    /// </summary>
    public IReadOnlyList<ChatEntry> Lines => _lines;

    /// <summary>
    /// Entries appended, including those that displaced an older line at capacity.
    /// </summary>
    internal int Received { get; private set; }

    /// <summary>
    /// The sender of the most recent incoming whisper on this server (used by <c>/r</c>); null before any.
    /// </summary>
    public string? LastWhisperFrom { get; private set; }

    /// <summary>
    /// Records that the chat box is sending this player's <c>/quicksave</c> or <c>/quickload</c>, so the server's next answer of that kind is
    /// this command's to be told about (<see cref="TakeQuickAnswer"/>).
    /// </summary>
    internal void AskedQuick(HostRequestKind kind)
    {
        if (kind == HostRequestKind.Save) _askedSave++;
        else _askedLoad++;
    }

    /// <summary>
    /// Once a frame: starts over when <paramref name="connection"/> is to another server (or none), then takes what it delivered.
    /// </summary>
    public void Poll(ReplicaConnection? connection)
    {
        Follow(connection?.Remote);
        long epoch = connection?.Latest?.Epoch ?? 0;
        if (_speechEpoch != epoch)
        {
            _speech.Clear();
            _speechEpoch = epoch;
        }

        _speech.RemoveAll(static item => SpeechAlphaOf(item.Entry) <= 0);
        while (connection is not null && connection.TryTakeChat(out var arrival)) Arrive(arrival, connection);
        if (connection is not null) TakeOwnTranslations(connection);

        _presence.Compare(connection, Presence);
        SendChoices(connection);
        TakeQuickAnswer(connection);
        GuideOnJoin();
    }

    /// <summary>
    /// Tells the player how the server answered their quick command (docs/replication.md "Chat"): a chat command has no window to show the answer
    /// in, so a save says what it ended as (written, failed, or busy) and a load says when it was busy or there was nothing to load, rather than
    /// silence being taken for a lost message; a load that ran needs nothing, the world visibly rewinds. Save and load answers come for the host
    /// window's own requests too, so only the commands this player sent are told about (the counts <see cref="AskedQuick"/> keeps); the save's
    /// first answer (<see cref="HostResult.Soon"/>) needs nothing, its end will be the one spoken of. Each answer is looked at once.
    /// </summary>
    void TakeQuickAnswer(ReplicaConnection? connection)
    {
        if (connection?.LastHostReply is not { } reply || reply.Serial == _shownAnswer) return;

        _shownAnswer = reply.Serial;
        if (reply.Result == HostResult.Soon) return;

        if (reply.Kind is HostRequestKind.GrantTitle or HostRequestKind.RevokeTitle)
        {
            Notice(reply.Result switch
            {
                HostResult.Ok => Loc.Tr("Title updated."),
                HostResult.NoSuchPlayer => Loc.Tr("That player is not connected."),
                HostResult.NotAdmin => Loc.Tr("Only the server's host and its admins can do this."),
                _ => TitleUsage,
            });
        }
        else if (reply.Kind == HostRequestKind.Save)
        {
            if (_askedSave == 0) return;

            _askedSave--;
            if (QuickSaveNotice(reply.Result) is { } text) Notice(text);
        }
        else if (reply.Kind == HostRequestKind.Load)
        {
            if (_askedLoad == 0) return;

            _askedLoad--;
            if (QuickLoadNotice(reply.Result) is { } text) Notice(text);
        }
    }

    /// <summary>
    /// The notice text for a player's <c>/quicksave</c> answer, or null when nothing should be posted.
    /// </summary>
    static string? QuickSaveNotice(HostResult result) => result switch
    {
        HostResult.Ok => Loc.Tr("Quicksave successful."),
        HostResult.Failed => Loc.Tr("The server could not write its quicksave; the log says why."),
        HostResult.Busy => Loc.Tr(QuickBusyText),
        HostResult.NotAdmin => Loc.Tr(QuickAdminText),
        _ => null,
    };

    /// <summary>
    /// The notice text for a player's <c>/quickload</c> answer, or null when nothing should be posted.
    /// </summary>
    static string? QuickLoadNotice(HostResult result) => result switch
    {
        HostResult.Busy => Loc.Tr(QuickBusyText),
        HostResult.NotAdmin => Loc.Tr(QuickAdminText),
        HostResult.NoSuchSave => Loc.Tr("The server has no player quicksave yet; type /quicksave first."),
        _ => null,
    };

    /// <summary>
    /// Forgets that this player asked a quick command (of one <see cref="HostRequestKind"/>, or of both when none is named), because the server will
    /// not answer it: the line was refused as chat or came back as chat text, which is what the server does with a quick command while its rule is
    /// off (<see cref="HubHost.Commands"/> is never reached). A count left standing would hand the next answer of that kind, the host window's own
    /// maybe, to the chat to speak about (<see cref="TakeQuickAnswer"/>).
    /// </summary>
    void Unask(HostRequestKind? kind)
    {
        if (kind is null or HostRequestKind.Save) _askedSave = 0;
        if (kind is null or HostRequestKind.Load) _askedLoad = 0;
    }

    /// <summary>
    /// Adds a notice of the game's own.
    /// </summary>
    public void Notice(string text) => Add(new ChatEntry(null, "", "", text, Stopwatch.GetTimestamp()));

    /// <summary>
    /// Adds a notice of a player joining or leaving.
    /// </summary>
    void Presence(string text) => Add(new ChatEntry(null, "", "", text, Stopwatch.GetTimestamp()) { IsPresence = true });

    /// <summary>
    /// Adds a notice of the chat's guide.
    /// </summary>
    public void Guide(string text) => Add(new ChatEntry(null, "", "", text, Stopwatch.GetTimestamp()) { IsGuide = true });

    /// <summary>
    /// Tells the guide's tip (<see cref="ChatHelp.Tip"/>) when this game's own seat first joins the server, just after its join notice.
    /// </summary>
    void GuideOnJoin()
    {
        if (_guided || !_presence.OwnJoined) return;

        _guided = true;
        Guide(ChatHelp.Tip);
    }

    /// <summary>
    /// Removes active overhead speech bubbles belonging to <paramref name="topic"/> (server announcements are kept).
    /// </summary>
    public void PruneTopic(ChatTopic topic) => _speech.RemoveAll(item => !item.Entry.IsServer && item.Entry.Topic == topic);

    /// <summary>
    /// Removes active overhead speech bubbles whose topic is no longer visible according to <paramref name="isVisible"/> (server announcements stay).
    /// </summary>
    public void PruneUnjoined(Func<ChatTopic, bool> isVisible) =>
        _speech.RemoveAll(item => !item.Entry.IsServer && item.Entry.Topic is { } topic && !isVisible(topic));

    /// <summary>
    /// The name a channel is shown by.
    /// </summary>
    public static string ChannelName(ChatChannel channel) => channel switch
    {
        ChatChannel.Local => Loc.Tr("Local"),
        ChatChannel.Faction => Loc.Tr("Faction"),
        ChatChannel.Coalition => Loc.Tr("Coalition"),
        ChatChannel.Custom => Loc.Tr("Custom"),
        ChatChannel.Whisper => Loc.Tr("Whisper"),
        _ => Loc.Tr("Global"),
    };

    /// <summary>
    /// The label of a chat view tab: the channel's name, or "All" when <paramref name="channel"/> is null.
    /// </summary>
    public static string ViewName(ChatChannel? channel) => channel is { } ch ? ChannelName(ch) : Loc.Tr("All");

    /// <summary>
    /// Whether <paramref name="entry"/> belongs in the <paramref name="channel"/> view: everything in All (null), else that channel's lines plus
    /// non-presence system notices (refusals and local command responses).
    /// </summary>
    public static bool MatchesChannel(ChatEntry entry, ChatChannel? channel) =>
        MatchesTopic(entry, channel is { } ch ? new ChatTopic(ch) : null, null);

    /// <summary>
    /// Whether <paramref name="entry"/> belongs in <paramref name="view"/> (null: All, filtering out opted-out topics when <paramref name="inAll"/>
    /// is supplied; server announcements and notices always show in All).
    /// </summary>
    public static bool MatchesTopic(ChatEntry entry, ChatTopic? view, Func<ChatTopic, bool>? inAll)
    {
        if (entry.Channel == ChatChannel.Whisper) return true;
        if (view is null)
            return entry.IsNotice || entry.IsServer || entry.Topic is not { } topic || inAll is null || inAll(topic);

        return entry.Topic == view || (entry.IsNotice && !entry.IsPresence);
    }

    /// <summary>
    /// The lines shown by the <paramref name="channel"/> view, oldest first (all lines for null).
    /// </summary>
    public IReadOnlyList<ChatEntry> LinesFor(ChatChannel? channel) =>
        LinesFor(channel is { } ch ? new ChatTopic(ch) : null, null);

    /// <summary>
    /// The lines shown by <paramref name="view"/>, oldest first, filtering opted-out channels out of All using <paramref name="inAll"/>.
    /// </summary>
    public IReadOnlyList<ChatEntry> LinesFor(ChatTopic? view, Func<ChatTopic, bool>? inAll = null) =>
        view is null && inAll is null ? _lines : [.. _lines.Where(e => MatchesTopic(e, view, inAll))];

    /// <summary>
    /// Forgets the lines, the ignores, the players seen and the tip told when the server is another than <paramref name="remote"/>'s, and loads the
    /// persisted ignore list for <paramref name="remote"/>.
    /// </summary>
    void Follow(string? remote)
    {
        if (remote == _remote) return;

        _remote = remote;
        _lines.Clear();
        _ignored.Clear();
        _ignoredNames.Clear();
        _presence.Forget();
        _guided = false;
        _toldTranslation = false;
        _sentChoices = null;
        _shownAnswer = 0;
        _askedSave = _askedLoad = 0;
        LastWhisperFrom = null;

        if (remote is { Length: > 0 } && RememberedIgnores is { } read)
        {
            foreach (string name in read(remote))
            {
                if (name.Trim() is { Length: > 0 } trimmed) _ignoredNames.Add(trimmed);
            }
        }
    }

    /// <summary>
    /// What <paramref name="connection"/>'s server delivered: a line (unless its sender is ignored), marked where it mentions a held seat, a mention of
    /// this player's seat as its own unless the line is this player's; or a refusal as a notice.
    /// </summary>
    void Arrive(ChatArrival arrival, ReplicaConnection connection)
    {
        if (arrival.Translated is { } translated)
        {
            if (!ChatTranslationChoices.OwnService) Translate(translated, connection);
            return;
        }

        if (arrival.Line is not { } line)
        {
            // the line was refused as chat, so the quick command it may have been never reached the server's quick pair: the counts cannot say which
            // line this was, so both kinds are dropped, and the worst of it is a notice a carried-out command would have spoken
            Unask(null);
            Notice(RefusalText(arrival.Refusal));
            return;
        }

        string? ownName = ChatPings.OwnName(connection);
        bool own = line.SenderTag.Length > 0 && line.Sender == ownName;

        // This player's quick command back as chat means the server keeps its quick pair off.
        if (own && HubChat.IsQuickCommand(line.Text, out var command)) Unask(command);
        if (line.SenderTag.Length > 0 && (_ignored.ContainsKey(line.SenderTag) || _ignoredNames.Contains(line.Sender)))
        {
            _ignored[line.SenderTag] = line.Sender;
            return;
        }

        string[] names = [.. ChatPings.HeldSeats(connection).Select(static s => s.Name)];
        var entry = OfferOwn(Delivered(line, names, ownName, own), line);
        if (entry.Channel == ChatChannel.Whisper && !entry.IsOwn && entry.Sender.Length > 0) LastWhisperFrom = entry.Sender;

        Add(entry);
        if (arrival.Epoch == _speechEpoch && entry.IsServer && line.IsAnnouncement) announce(entry.Text);

        if (line.Speaker.IsNone || arrival.Epoch != _speechEpoch) return;

        _speech.RemoveAll(item => item.Bubble.Speaker == line.Speaker);
        _speech.Add((new SpeechBubble(line.Speaker, entry.Text, Large: entry.IsShout), entry));
    }

    /// <summary>
    /// Interpret a delivered line for a player or the server dashboard, which has no seat of its own.
    /// </summary>
    internal static ChatEntry Delivered(ChatLine line, IReadOnlyCollection<string> names, string? ownName = null, bool own = false)
    {
        // Only the server's own announcements have no sender tag.
        bool server = line.SenderTag.Length == 0;
        string sender = server ? Loc.Tr("Server") : line.Sender;
        bool shout = TryShout(line.Text, out string shouted, out int shoutStrip) && !server && line.Channel != ChatChannel.Whisper;
        string text = shout ? shouted : line.Text;
        var mentions = MentionsOf(text, ownName, own, names, line.Items, shout ? shoutStrip : 0);
        return new ChatEntry(line.Channel, sender, line.SenderTag, text, Stopwatch.GetTimestamp())
        {
            IsAdmin = line.IsAdmin,
            BadgeStyle = line.BadgeStyle,
            CustomTitle = line.CustomTitle,
            CustomColor = line.CustomColor,
            PlainAdminName = line.PlainAdminName,
            HasMeitou = line.HasMeitou,
            IsServer = server,
            IsOwn = own,
            IsShout = shout,
            Mentions = mentions,
            CustomChannelId = line.CustomChannelId,
            CustomChannelName = line.CustomChannelName,
            Recipient = line.Recipient,
            LineId = line.Id,
        };
    }

    /// <summary>
    /// Whether <paramref name="text"/> is a shout (starts with <c>#</c> followed by non-whitespace text), returning the stripped, uppercased body in
    /// <paramref name="shouted"/>.
    /// </summary>
    internal static bool TryShout(string text, out string shouted) => TryShout(text, out shouted, out _);

    /// <summary>
    /// Whether <paramref name="text"/> is a shout, also reporting how many leading characters were stripped before <paramref name="shouted"/>.
    /// </summary>
    internal static bool TryShout(string text, out string shouted, out int stripped)
    {
        if (text.StartsWith('#'))
        {
            string body = text[1..].TrimStart();
            if (body.Length > 0)
            {
                stripped = text.Length - body.Length;
                shouted = body.ToUpper(CultureInfo.CurrentCulture);
                return true;
            }
        }

        stripped = 0;
        shouted = "";
        return false;
    }

    /// <summary>
    /// Mentions of held seats, shared places, and linked items in display order (non-overlapping, item links taking precedence).
    /// </summary>
    static IReadOnlyList<ChatMention> MentionsOf(string text, string? ownName, bool ownLine, IReadOnlyCollection<string> names,
        IReadOnlyList<ChatItemLink> items, int shoutStrip)
    {
        var itemSpans = new List<ChatMention>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            int start = item.Start - shoutStrip;
            if (start < 0 || item.Length <= 0 || start + item.Length > text.Length) continue;

            itemSpans.Add(new ChatMention(start, item.Length, false, Item: item with { Start = start }));
        }

        var mentions = ChatPings.FindAll(text, names, ownName, ownLine);
        var places = ChatLocation.FindAll(text);
        if (itemSpans.Count == 0) return [.. mentions.Concat(places).OrderBy(static m => m.Start)];

        return [.. itemSpans
            .Concat(mentions.Where(m => !OverlapsAny(itemSpans, m)))
            .Concat(places.Where(p => !OverlapsAny(itemSpans, p)))
            .OrderBy(static m => m.Start)];
    }

    /// <summary>
    /// Whether <paramref name="span"/> overlaps any span in <paramref name="spans"/>.
    /// </summary>
    static bool OverlapsAny(List<ChatMention> spans, ChatMention span)
    {
        int end = span.Start + span.Length;
        for (int i = 0; i < spans.Count; i++)
        {
            if (spans[i].Start < end && spans[i].Start + spans[i].Length > span.Start) return true;
        }

        return false;
    }

    /// <summary>
    /// What the player is told of a refusal.
    /// </summary>
    static string RefusalText(ChatRefusal refusal) => refusal switch
    {
        ChatRefusal.Muted => Loc.Tr("You are muted on this server."),
        ChatRefusal.NoSpeaker => Loc.Tr("Select one of your characters to speak in Local chat."),
        ChatRefusal.TooFast => Loc.Tr("You are sending messages too fast."),
        ChatRefusal.NoCoalition => Loc.Tr("Join a coalition to speak in Coalition chat."),
        ChatRefusal.NotInChannel => Loc.Tr("You are not in that channel."),
        ChatRefusal.PlayerNotFound => Loc.Tr("That player is not online."),
        ChatRefusal.CannotWhisperSelf => Loc.Tr("You cannot whisper yourself."),
        _ => Loc.Tr("The message could not be sent."),
    };

    /// <summary>
    /// Adds <paramref name="entry"/>, dropping the oldest beyond <see cref="MaxLines"/>.
    /// </summary>
    void Add(ChatEntry entry)
    {
        Received++;
        _lines.Add(entry);
        if (_lines.Count > MaxLines) _lines.RemoveAt(0);
    }

    #endregion

    #region Translation

    /// <summary>
    /// Whether this server was said to translate chat (once a server, as <see cref="_guided"/>).
    /// </summary>
    bool _toldTranslation;

    /// <summary>
    /// The chat translation choices this server was told (<see cref="ChatTranslationChoices"/>); null: none yet.
    /// </summary>
    (string Language, ChatTranslationChoice Choice)? _sentChoices;

    /// <summary>
    /// The last number given a line for the player's own translation service.
    /// </summary>
    long _ownKeys;

    /// <summary>
    /// Tells the player's chat translation choices to <paramref name="connection"/>'s server once this game's seat has joined, and again when they
    /// change.
    /// </summary>
    void SendChoices(ReplicaConnection? connection)
    {
        if (connection is null || !_presence.OwnJoined) return;

        var choices = (ChatTranslationChoices.Language, ChatTranslationChoices.Sent);
        if (_sentChoices == choices) return;
        if (connection.SendChatTranslation(choices.Language, choices.Sent)) _sentChoices = choices;
    }

    /// <summary>
    /// Says once a server, when its chat roster first tells it (<paramref name="flags"/>), that the server translates chat and how to keep one's
    /// lines from its service.
    /// </summary>
    public void ServerTranslates(ChatServerFlags flags)
    {
        if (_toldTranslation || !flags.HasFlag(ChatServerFlags.Translation)) return;

        _toldTranslation = true;
        string text = Loc.Tr("This server machine-translates chat between languages. To keep your messages from being sent to its translation "
            + "service, turn off Translate my chat messages in the Interface settings.");
        if (flags.HasFlag(ChatServerFlags.TranslationByGoogle)) text += " " + Loc.Tr("Translations by Google Translate.");
        Guide(text);
    }

    /// <summary>
    /// <paramref name="entry"/>, numbered and offered to the player's own translation service (<see cref="MachineTranslationSetup.Chat"/>) when
    /// there is one, the player shows translations, and the line is another player's whose sender allows it (<see cref="ChatLine.MayTranslate"/>).
    /// </summary>
    ChatEntry OfferOwn(ChatEntry entry, ChatLine line)
    {
        if (MachineTranslationSetup.Chat is not { Working: true } own || !OwnTranslates(entry, line)) return entry;

        var keyed = entry with { OwnKey = ++_ownKeys };
        own.Offer(keyed.OwnKey, entry.IsShout ? line.Text[1..].TrimStart() : line.Text);
        return keyed;
    }

    /// <summary>
    /// Whether the player's own service translates <paramref name="line"/>: shown translations, another player's line, the sender allowing it.
    /// </summary>
    internal static bool OwnTranslates(ChatEntry entry, ChatLine line) =>
        ChatTranslationChoices.Choice.HasFlag(ChatTranslationChoice.ShowTranslations) && !entry.IsOwn && !entry.IsServer && line.MayTranslate;

    /// <summary>
    /// Shows the translations the player's own service made, in place of their lines' text.
    /// </summary>
    void TakeOwnTranslations(ReplicaConnection connection)
    {
        if (MachineTranslationSetup.Chat is not { } own) return;

        while (own.TryTake(out long key, out string text))
        {
            int index = _lines.FindLastIndex(e => e.OwnKey == key && e.Original is null);
            if (index >= 0) Show(index, new ChatTranslatedLine(0, text, own.Kind), connection);
        }
    }

    /// <summary>
    /// Shows the server's translation <paramref name="translated"/> in place of its line's text (and its speech bubble's), keeping the original;
    /// nothing when the player turned translations off or the line is gone.
    /// </summary>
    void Translate(ChatTranslatedLine translated, ReplicaConnection connection)
    {
        if (!ChatTranslationChoices.Choice.HasFlag(ChatTranslationChoice.ShowTranslations)) return;

        int index = _lines.FindLastIndex(e => e.LineId == translated.Id && e.Original is null);
        if (index >= 0) Show(index, translated, connection);
    }

    /// <summary>
    /// Shows <paramref name="translated"/> in place of the text of the line at <paramref name="index"/> and of its speech bubble.
    /// </summary>
    void Show(int index, ChatTranslatedLine translated, ReplicaConnection connection)
    {
        var entry = _lines[index];
        var shown = Translated(entry, translated, ChatPings.OwnName(connection), [.. ChatPings.HeldSeats(connection).Select(static s => s.Name)]);
        _lines[index] = shown;
        int bubble = _speech.FindIndex(item => ReferenceEquals(item.Entry, entry));
        if (bubble >= 0) _speech[bubble] = (_speech[bubble].Bubble with { Text = shown.Text }, shown);
    }

    /// <summary>
    /// <paramref name="entry"/> showing <paramref name="translated"/>'s text, a shout still a shout, its mentions found again.
    /// </summary>
    internal static ChatEntry Translated(ChatEntry entry, ChatTranslatedLine translated, string? ownName, IReadOnlyCollection<string> names)
    {
        string text = entry.IsShout && TryShout(translated.Text, out string shouted) ? shouted
            : entry.IsShout ? translated.Text.ToUpper(CultureInfo.CurrentCulture) : translated.Text;
        return entry with
        {
            Text = text,
            Original = entry.Text,
            TranslatedBy = translated.By,
            Mentions = entry.IsNotice ? [] : MentionsOf(text, ownName, entry.IsOwn, names, [], 0),
        };
    }

    #endregion

    #region Showing

    /// <summary>
    /// The lines shown at once.
    /// </summary>
    public const int ShownLines = 8;

    /// <summary>
    /// The newest <see cref="ShownLines"/> lines matching <paramref name="channel"/> (null: all), the oldest first.
    /// </summary>
    public IReadOnlyList<ChatEntry> Recent(ChatChannel? channel = null) => [.. LinesFor(channel).TakeLast(ShownLines)];

    /// <summary>
    /// The newest <see cref="ShownLines"/> lines matching <paramref name="view"/> (null: all active), the oldest first.
    /// </summary>
    public IReadOnlyList<ChatEntry> Recent(ChatTopic? view, Func<ChatTopic, bool>? inAll) =>
        [.. LinesFor(view, inAll).TakeLast(ShownLines)];

    /// <summary>
    /// <see cref="ShownLines"/> lines matching <paramref name="channel"/> (null: all) ending <paramref name="scroll"/> lines before the newest,
    /// the oldest first (the scrollback while typing).
    /// </summary>
    public IReadOnlyList<ChatEntry> Page(int scroll, ChatChannel? channel = null) =>
        Page(scroll, channel is { } ch ? new ChatTopic(ch) : null, null);

    /// <summary>
    /// <see cref="ShownLines"/> lines matching <paramref name="view"/> ending <paramref name="scroll"/> lines before the newest.
    /// </summary>
    public IReadOnlyList<ChatEntry> Page(int scroll, ChatTopic? view, Func<ChatTopic, bool>? inAll)
    {
        var source = LinesFor(view, inAll);
        int end = Math.Max(0, source.Count - scroll);
        int start = Math.Max(0, end - ShownLines);
        return [.. source.Skip(start).Take(end - start)];
    }

    #endregion

    #region Speech fade

    /// <summary>
    /// The seconds a chat line's speech bubble stays at full strength, then the seconds it fades over.
    /// </summary>
    const double HoldSeconds = 12, FadeSeconds = 3;

    /// <summary>
    /// How strongly <paramref name="entry"/>'s speech bubble shows: 1, then fading to 0.
    /// </summary>
    public static float SpeechAlphaOf(ChatEntry entry) => FadeOf(entry, HoldSeconds, FadeSeconds);

    /// <summary>
    /// How strongly something of <paramref name="entry"/>'s shows: 1 for <paramref name="holdSeconds"/> after it arrived, then fading to 0 over
    /// <paramref name="fadeSeconds"/>.
    /// </summary>
    public static float FadeOf(ChatEntry entry, double holdSeconds, double fadeSeconds)
    {
        double age = Stopwatch.GetElapsedTime(entry.At).TotalSeconds;
        return (float)Math.Clamp(1 - (age - holdSeconds) / fadeSeconds, 0, 1);
    }

    #endregion

    #region Ignores

    /// <summary>
    /// The senders this player ignores on this server: their tag and the name they had.
    /// </summary>
    readonly Dictionary<string, string> _ignored = [];

    /// <summary>
    /// Player names this player ignores on this server (persisted per server so ignores survive reconnects and restarts, and work before the player
    /// speaks in chat).
    /// </summary>
    readonly HashSet<string> _ignoredNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the persisted ignored player names for a server address.
    /// </summary>
    public Func<string, IReadOnlyList<string>>? RememberedIgnores { get; set; }

    /// <summary>
    /// Persists an add or remove of an ignored player name for a server address.
    /// </summary>
    public Action<string, string, bool>? SetRememberedIgnore { get; set; }

    /// <summary>
    /// Ignores <paramref name="name"/> (any case) on this server, binding any tags already seen in chat, dropping their lines and speech bubbles, and
    /// persisting the ignore across reconnects and server restarts; tells the player what was done.
    /// </summary>
    public void Ignore(string name)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0) return;

        _ignoredNames.Add(trimmed);
        if (_remote is { Length: > 0 }) SetRememberedIgnore?.Invoke(_remote, trimmed, true);

        var tags = _lines.Where(e => !e.IsNotice && e.SenderTag.Length > 0 && Named(e.Sender, trimmed)).Select(e => e.SenderTag).ToHashSet();
        foreach (string tag in tags) _ignored[tag] = trimmed;

        _lines.RemoveAll(e => !e.IsNotice && e.SenderTag.Length > 0 && (tags.Contains(e.SenderTag) || Named(e.Sender, trimmed)));
        _speech.RemoveAll(item => item.Entry.SenderTag.Length > 0
            && (tags.Contains(item.Entry.SenderTag) || Named(item.Entry.Sender, trimmed)));
        Notice(Loc.Tr("You ignore {1}.", trimmed));
    }

    /// <summary>
    /// Stops ignoring <paramref name="name"/> (both by bound tag and remembered name) and removes them from the persisted list; tells the player
    /// what was done.
    /// </summary>
    public void Unignore(string name)
    {
        string trimmed = name.Trim();
        var tags = _ignored.Where(p => Named(p.Value, trimmed)).Select(p => p.Key).ToList();
        foreach (string tag in tags) _ignored.Remove(tag);

        bool removedName = _ignoredNames.Remove(trimmed);
        if (tags.Count > 0 || removedName)
        {
            if (_remote is { Length: > 0 }) SetRememberedIgnore?.Invoke(_remote, trimmed, false);

            Notice(Loc.Tr("You no longer ignore {1}.", trimmed));
            return;
        }

        Notice(Loc.Tr("You do not ignore {1}.", trimmed));
    }

    /// <summary>
    /// Tells the player whom they ignore.
    /// </summary>
    public void ListIgnored()
    {
        var names = _ignored.Values.Concat(_ignoredNames).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Notice(names.Count > 0 ? Loc.Tr("Ignored: {1}", string.Join(", ", names)) : Loc.Tr("You ignore no one."));
    }

    /// <summary>
    /// Whether <paramref name="senderTag"/> is currently ignored by this player.
    /// </summary>
    public bool IsIgnored(string senderTag) => senderTag.Length > 0 && _ignored.ContainsKey(senderTag);

    /// <summary>
    /// Whether <paramref name="name"/> (any case) is currently ignored by this player.
    /// </summary>
    public bool IsIgnoredName(string name) =>
        name.Length > 0 && (_ignoredNames.Contains(name) || _ignored.Values.Any(v => Named(v, name)));

    /// <summary>
    /// Whether <paramref name="sender"/> is the name <paramref name="name"/> (any case).
    /// </summary>
    static bool Named(string sender, string name) => string.Equals(sender, name, StringComparison.OrdinalIgnoreCase);

    #endregion
}
