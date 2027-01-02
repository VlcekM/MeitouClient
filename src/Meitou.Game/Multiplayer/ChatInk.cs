using System.Globalization;
using System.Text;
using Meitou.Data.Ui;
using Meitou.Simulation.Progression;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat's colours in both UI styles, as MyGUI "r g b" strings: a line's time, a channel's tag, an admin's name, the sender's name, the text, the
/// mentions, a notice (a join or leave and the guide their own) and the typing hint; and the heads that open a line (<c>[G] [hh:mm:ss] Name: </c>).
/// </summary>
static class ChatInk
{
    /// <summary>
    /// The sender's name.
    /// </summary>
    public const string Name = "0.851 0.808 0.722";

    /// <summary>
    /// The typing hint shown while the draft is empty.
    /// </summary>
    public const string Hint = "0.62 0.584 0.522";

    /// <summary>
    /// The time that opens a line (the hint's muted colour, so it stands back from the line).
    /// </summary>
    public const string Time = Hint;

    /// <summary>
    /// An admin's name in a chat line (blue).
    /// </summary>
    public const string AdminTag = "0.38 0.62 1";

    /// <summary>
    /// The server's own name on announcements (orange).
    /// </summary>
    public const string ServerName = "0.96 0.55 0.22";

    /// <summary>
    /// The name of a player carrying a Meitou-grade weapon (yellow).
    /// </summary>
    public const string MeitouHolder = "0.95 0.82 0.3";

    /// <summary>
    /// The colour of the name of <paramref name="entry"/>'s sender: orange for the server (<see cref="ServerName"/>), <see cref="AdminTag"/> for an
    /// admin, yellow for a player carrying a Meitou-grade weapon (<see cref="MeitouHolder"/>), else <see cref="Name"/>.
    /// </summary>
    public static string NameOf(ChatEntry entry) => entry.IsServer ? ServerName
        : entry.IsAdmin && !entry.PlainAdminName ? AdminTag
        : entry.HasMeitou ? MeitouHolder
        : BadgeInk(entry.BadgeStyle, entry.CustomColor);

    /// <summary>
    /// Converts a <c>#RRGGBB</c> hex color into a MyGUI <c>"r g b"</c> string, or null when empty or invalid.
    /// </summary>
    internal static string? HexToMyGui(string? hex) => ChatBadge.TryParseHexColor(hex, out float r, out float g, out float b)
        ? string.Create(CultureInfo.InvariantCulture, $"{r:0.###} {g:0.###} {b:0.###}")
        : null;

    /// <summary>
    /// Approved player colors or an admin-assigned custom hex color. Zero keeps the unmodified name color.
    /// </summary>
    internal static string BadgeInk(byte style, string? customColor = null) => ChatBadge.Id(style) switch
    {
        ChatBadge.Veteran => "0.44 0.87 0.95",
        ChatBadge.Distinguished => "1 0.69 0.36",
        ChatBadge.Custom => HexToMyGui(customColor) ?? Name,
        _ => RentalInk(ChatBadge.Ink(style)),
    };

    /// <summary>
    /// Colors a rental can choose.
    /// </summary>
    static string RentalInk(int ink) => ink switch
    {
        1 => "0.95 0.62 0.56",
        2 => "0.78 0.65 0.92",
        3 => "0.56 0.81 0.71",
        4 => "0.92 0.65 0.79",
        5 => "0.91 0.89 0.78",
        _ => Name,
    };

    /// <summary>
    /// Faction banner mark or service award. A rank name never appears in the chat line.
    /// </summary>
    internal static string Insignia(int badge) => Rendering.Ui.BadgeGlyphs.Prefix(badge);

    /// <summary>
    /// The tooltip of the name of <paramref name="entry"/>'s sender, which says why it is coloured (<see cref="NameOf"/>): an admin, a player
    /// carrying a Meitou-grade weapon, both on a line each for an admin who carries one; null for a plain name.
    /// </summary>
    public static string? NameTooltip(ChatEntry entry)
    {
        string? admin = entry.IsAdmin && !entry.IsServer ? Loc.Tr("This player is an admin of this server") : null;
        string? meitou = entry.HasMeitou ? Loc.Tr("This player is carrying a Meitou weapon") : null;
        string? who = admin is not null && meitou is not null ? admin + "\n" + meitou : admin ?? meitou;
        int badge = ChatBadge.Id(entry.BadgeStyle);
        bool hasTitle = badge is > 0 and <= ChatBadge.Distinguished || (badge == ChatBadge.Custom && entry.CustomTitle.Length > 0);
        if (hasTitle && !entry.IsServer && !(entry.IsOwn && entry.Channel == ChatChannel.Whisper))
        {
            string title = BadgeTooltip(entry, badge);
            who = who is null ? title : who + "\n" + title;
        }

        if (TranslationTooltip(entry) is not { } translated) return who;

        return who is null ? translated : who + "\n" + translated;
    }

    /// <summary>
    /// Explain the badge and its color without crediting it for a higher-priority admin or Meitou highlight.
    /// </summary>
    static string BadgeTooltip(ChatEntry entry, int badge)
    {
        string title = badge == ChatBadge.Custom ? entry.CustomTitle : TitlesWindow.Name(badge);
        bool award = ChatBadge.IsAward(badge);
        string reason = award ? Loc.Tr("Awarded by a server admin.") : Loc.Tr("Rented faction title.");
        if (entry.IsAdmin && !entry.PlainAdminName || entry.HasMeitou || NameOf(entry) == Name) return title + "\n" + reason;

        string color = award ? Loc.Tr("This title sets the name color.") : Loc.Tr("The player chose this name color.");
        return title + "\n" + reason + "\n" + color;
    }

    /// <summary>
    /// The sender's name as a line starts with it: "name: ", "name (translated): " for a translated line, or "To/From name: " for whispers.
    /// </summary>
    public static string NameLabel(ChatEntry entry)
    {
        string sender = Insignia(entry.BadgeStyle) + entry.Sender;
        if (entry.Channel == ChatChannel.Whisper)
        {
            if (entry.IsOwn) return Loc.Tr("To {1}: ", entry.Recipient);

            return entry.Original is null ? Loc.Tr("From {1}: ", sender) : Loc.Tr("From {1} (translated): ", sender);
        }

        return entry.Original is null ? sender + ": " : Loc.Tr("{1} (translated): ", sender);
    }

    /// <summary>
    /// For a line the server translated (<see cref="ChatEntry.Original"/>), who translated it and the line as its sender wrote it; null otherwise.
    /// </summary>
    public static string? TranslationTooltip(ChatEntry entry)
    {
        if (entry.Original is not { } original) return null;

        string by = entry.TranslatedBy == Meitou.Translation.TranslatorKind.Google ? Loc.Tr("Translated by Google Translate. Original: {1}", original)
            : Loc.Tr("Machine translated. Original: {1}", original);
        return by;
    }

    /// <summary>
    /// A mention of this player in another's line (warm gold; the Meitou UI also draws it bold and underlined).
    /// </summary>
    public const string Mention = "1 0.84 0.45";

    /// <summary>
    /// A mention of another player, or of this player in its own line (soft teal), as every player sees it.
    /// </summary>
    public const string OtherMention = "0.55 0.82 0.86";

    /// <summary>
    /// The colour of <paramref name="mention"/>: <see cref="Mention"/> when it names this player, else <see cref="OtherMention"/>.
    /// </summary>
    public static string Of(ChatMention mention) => mention.Own ? Mention : OtherMention;

    /// <summary>
    /// <paramref name="text"/> as a MyGUI caption: literal, each of its <paramref name="spans"/> (mentions and shared places, in order) in its colour
    /// (<see cref="Of"/>) and the rest in <paramref name="ink"/> (a colour tag, <see cref="PlayerInterface.Tag"/>), which it starts in.
    /// </summary>
    public static string Marked(string text, IEnumerable<ChatMention> spans, string ink)
    {
        var marked = new StringBuilder();
        int from = 0;
        foreach (var span in spans)
        {
            marked.Append(MyGuiColours.Literal(text[from..span.Start]));
            marked.Append(PlayerInterface.Tag(Of(span)));
            marked.Append(MyGuiColours.Literal(text.Substring(span.Start, span.Length)));
            marked.Append(ink);
            from = span.Start + span.Length;
        }

        return marked.Append(MyGuiColours.Literal(text[from..])).ToString();
    }

    /// <summary>
    /// The Local channel's tag (saturated green, distinct from Global's beige).
    /// </summary>
    const string LocalTag = "0.36 0.84 0.42";

    /// <summary>
    /// The Faction channel's tag (the dialogue log's system colour).
    /// </summary>
    const string FactionTag = "0.776 0.675 0.416";

    /// <summary>
    /// The Coalition channel's tag (warm amber gold).
    /// </summary>
    const string CoalitionTag = "0.831 0.651 0.353";

    /// <summary>
    /// The Whisper channel's tag and soft-tinted body colour (magenta-lavender, distinct from all public channels).
    /// </summary>
    const string WhisperTag = "0.92 0.56 0.88", WhisperText = "0.94 0.78 0.92";

    /// <summary>
    /// Rotating accent colours for custom chat channels, picked deterministically from the channel id.
    /// </summary>
    static readonly string[] CustomTags =
    [
        "0.46 0.80 0.88",
        "0.78 0.56 0.92",
        "0.92 0.64 0.52",
        "0.58 0.86 0.68",
        "0.90 0.78 0.44",
        "0.84 0.58 0.74",
    ];

    /// <summary>
    /// A player joining or leaving (orange, matching <see cref="ServerName"/>).
    /// </summary>
    const string Presence = ServerName;

    /// <summary>
    /// The colour of a notice: orange for a player joining or leaving, the names' for the guide, else the palette's BadBright (<see cref="Tag"/>).
    /// </summary>
    public static string Notice(ChatEntry entry) => entry.IsPresence ? Presence
        : entry.IsGuide ? Name
        : Tag((ChatChannel?)null);

    /// <summary>
    /// The colour of a line of <paramref name="channel"/>'s tag: the palette's Main for Global, saturated green (<see cref="LocalTag"/>) for Local,
    /// gold for Faction; a notice's (<paramref name="channel"/> null) is the palette's BadBright.
    /// </summary>
    public static string Tag(ChatChannel? channel) => channel switch
    {
        null => PlayerInterface.BadBrightColour,
        ChatChannel.Local => LocalTag,
        ChatChannel.Faction => FactionTag,
        ChatChannel.Coalition => CoalitionTag,
        ChatChannel.Custom => CustomTags[0],
        ChatChannel.Whisper => WhisperTag,
        _ => PlayerInterface.MainColour,
    };

    /// <summary>
    /// The colour of a line or tab belonging to <paramref name="topic"/>.
    /// </summary>
    public static string Tag(ChatTopic? topic) => topic is not { } t ? Tag((ChatChannel?)null)
        : t.IsCustom ? CustomTags[t.CustomId % CustomTags.Length]
        : Tag((ChatChannel?)t.Channel);

    /// <summary>
    /// The text of a message.
    /// </summary>
    public static string Text => PlayerInterface.MainColour;

    /// <summary>
    /// The body text colour of <paramref name="entry"/>: soft lavender-pink for whispers, else <see cref="Text"/>.
    /// </summary>
    public static string TextOf(ChatEntry entry) => entry.Channel == ChatChannel.Whisper ? WhisperText : Text;

    /// <summary>
    /// The time after a line's channel letter (<see cref="Letter"/>): its arrival as "[hh:mm:ss] " on the 24-hour clock; empty for the guide's lines
    /// (the tip and <c>/help</c>'s list, which are no event).
    /// </summary>
    public static string TimePrefix(ChatEntry entry) => entry.IsGuide ? "" : entry.Time.ToString("[HH:mm:ss] ", CultureInfo.InvariantCulture);

    /// <summary>
    /// The tag that opens a message of <paramref name="channel"/>: the first letter of its name in brackets ("[G] ", "[L] ", "[F] " in English);
    /// hovering it names the channel in the Meitou UI.
    /// </summary>
    public static string Letter(ChatChannel channel) =>
        "[" + StringInfo.GetNextTextElement(ChatLog.ChannelName(channel)).ToUpper(CultureInfo.CurrentCulture) + "] ";

    /// <summary>
    /// The tag that opens a message of <paramref name="topic"/>, showing the full name for custom channels.
    /// </summary>
    public static string Letter(ChatTopic topic, string customName = "") =>
        topic.IsCustom && customName.Length > 0 ? "[" + customName + "] " : Letter(topic.Channel);

    /// <summary>
    /// The tag that opens the typing line on <paramref name="channel"/>: its name in brackets.
    /// </summary>
    public static string Prefix(ChatChannel channel) => "[" + ChatLog.ChannelName(channel) + "] ";

    /// <summary>
    /// The tag that opens the typing line on <paramref name="topic"/>.
    /// </summary>
    public static string Prefix(ChatTopic topic, string customName = "") =>
        topic.IsCustom && customName.Length > 0 ? "[" + customName + "] " : Prefix(topic.Channel);
}
