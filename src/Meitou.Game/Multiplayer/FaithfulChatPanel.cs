using Meitou.Data.Ui;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat in the Faithful UI (docs/replication.md "Chat"): <see cref="MultiplayerLayouts.Chat"/> in the game's own panel and text skins, added to the
/// frame's controls each frame while <see cref="ChatBox.Shown"/>. It shows the newest lines, which never fade; while typing it shows the
/// scrollback over the message being typed with its channel. It never takes the mouse; the text is plain (a <c>#</c> never starts a colour). A ping
/// (<see cref="ChatPings"/>) tints the panel and a mention of this player is drawn in <see cref="ChatInk.Mention"/> (MyGUI text has no bold or underline).
/// </summary>
sealed class FaithfulChatPanel(PlayerInterface player)
{
    /// <summary>
    /// The panel's, the lines' and the typing line's widget names.
    /// </summary>
    internal const string RootName = "ChatPanel", LinesBox = "ChatLines", InputBox = "ChatInput";

    /// <summary>
    /// The layout with its templates expanded (made on the first frame that shows it).
    /// </summary>
    MyGuiLayout? _layout;

    /// <summary>
    /// Adds the panel's controls when there is something to show.
    /// </summary>
    public void Add(List<UiControl> controls)
    {
        var chat = player.Chat;
        if (!chat.Shown) return;

        var entries = chat.ShownEntries;
        if (entries.Count == 0 && !chat.Typing) return;

        _layout ??= MyGuiTemplates.Expand(MultiplayerLayouts.Chat(), player.UiResources);
        var arranged = MyGuiPresentation.Arrange(_layout, player.Width, player.Height, Bind(chat, entries), player.UiResources.Layers);
        controls.AddRange(arranged.Select(c => c with { Pickable = false }));
    }

    /// <summary>
    /// The panel's texts and the typing line (hidden while not typing).
    /// </summary>
    UiBindings Bind(ChatBox chat, IReadOnlyList<ChatEntry> entries)
    {
        var b = new UiBindings();
        b.Text[LinesBox] = string.Join('\n', entries.Select(Caption));
        if (chat.Typing) b.Text[InputBox] = TypingCaption(chat);
        else b.Hidden.Add(InputBox);

        foreach (string name in new[] { LinesBox, InputBox })
            b.Properties[name] = new Dictionary<string, string> { ["NeedMouse"] = "false" };

        if (chat.Pings.Flash() is > 0f and float flash) b.Properties[RootName] = new Dictionary<string, string> { ["Colour"] = FlashTint(flash) };

        return b;
    }

    /// <summary>
    /// The panel's tint at a ping's <paramref name="flash"/>: from white toward a warm gold, as MyGUI "r g b".
    /// </summary>
    static string FlashTint(float flash) =>
        FormattableString.Invariant($"1 {1f - 0.2f * flash:0.###} {1f - 0.55f * flash:0.###}");

    /// <summary>
    /// A line as a caption: a notice in its colour, else the channel's tag, an admin's tag, the sender's name and the text.
    /// </summary>
    static string Caption(ChatEntry entry)
    {
        string ink = PlayerInterface.Tag(entry.IsNotice ? ChatInk.Notice(entry) : ChatInk.Text);
        string text = ink + MentionedText(entry, ink);
        if (entry.Channel is not { } channel) return text;

        string tag = PlayerInterface.Tag(ChatInk.Tag(channel)) + MyGuiColours.Literal(ChatInk.Prefix(channel));
        string admin = entry.IsAdmin ? PlayerInterface.Tag(ChatInk.AdminTag) + MyGuiColours.Literal(ChatInk.AdminPrefix(entry)) : "";
        return tag + admin + PlayerInterface.Tag(ChatInk.Name) + MyGuiColours.Literal(entry.Sender) + ": " + text;
    }

    /// <summary>
    /// <paramref name="entry"/>'s text, literal, its mention of this player in <see cref="ChatInk.Mention"/> and the rest in <paramref name="ink"/>.
    /// </summary>
    static string MentionedText(ChatEntry entry, string ink)
    {
        var (start, length) = entry.Mention;
        if (length == 0) return MyGuiColours.Literal(entry.Text);

        string mention = PlayerInterface.Tag(ChatInk.Mention) + MyGuiColours.Literal(entry.Text.Substring(start, length)) + ink;
        return MyGuiColours.Literal(entry.Text[..start]) + mention + MyGuiColours.Literal(entry.Text[(start + length)..]);
    }

    /// <summary>
    /// The typing line: the channel's tag, then the draft with a bar at the caret, or the hint while it is empty.
    /// </summary>
    static string TypingCaption(ChatBox chat)
    {
        string tag = PlayerInterface.Tag(ChatInk.Tag(chat.Channel)) + MyGuiColours.Literal(ChatInk.Prefix(chat.Channel));
        string draft = chat.Draft;
        if (draft.Length == 0) return tag + PlayerInterface.Tag(ChatInk.Hint) + "|" + MyGuiColours.Literal(ChatBox.Hint);

        string beforeCaret = MyGuiColours.Literal(draft[..chat.Caret]);
        return tag + PlayerInterface.Tag(ChatInk.Name) + beforeCaret + "|" + MyGuiColours.Literal(draft[chat.Caret..]);
    }
}
