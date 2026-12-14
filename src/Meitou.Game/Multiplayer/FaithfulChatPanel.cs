using System.Text;
using Meitou.Data.Ui;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat in the Faithful UI (docs/replication.md "Chat"): <see cref="MultiplayerLayouts.Chat"/> in the game's own panel and text skins, added to the
/// frame's controls each frame while <see cref="ChatBox.Shown"/>. It shows channel filter buttons along the top (<c>All</c> by default, plus each
/// channel) and the newest lines, which never fade; while typing it shows the scrollback over the message being typed with its channel. Only the
/// channel buttons take the mouse; the text is plain (a <c>#</c> never starts a colour). A ping (<see cref="ChatPings"/>) tints the panel and each mention is
/// drawn in its colour (<see cref="ChatInk.Of"/>; MyGUI text has no bold or underline). Under the panel a second one lists the <c>@</c> name drop-down
/// (<see cref="ChatBox.Suggestions"/>), the selected name in the mention colour.
/// </summary>
sealed class FaithfulChatPanel(PlayerInterface player)
{
    /// <summary>
    /// The panel's, the lines', the typing line's and the channel tab buttons' widget names.
    /// </summary>
    internal const string RootName = "ChatPanel", LinesBox = "ChatLines", InputBox = "ChatInput",
        TabAll = "ChatTabAll", TabGlobal = "ChatTabGlobal", TabLocal = "ChatTabLocal", TabFaction = "ChatTabFaction",
        SuggestionsRoot = "ChatSuggestions", SuggestionsBox = "ChatSuggestionsText";

    /// <summary>
    /// The drop-down panel's place on screen as fractions of it (its left, top and width), the height of its frame and of a name in it (the skin's
    /// standard text, 17 pixels at 1080) and its text's inset from the frame's sides as a fraction of its width.
    /// </summary>
    const float DropX = 0.015f, DropY = 0.292f, DropWidth = 0.14f, DropFrame = 0.02f, DropLine = 0.016f, DropInset = 0.06f;

    /// <summary>
    /// The channel tab buttons in display order.
    /// </summary>
    static readonly (string Name, ChatChannel? Channel)[] Tabs =
    [
        (TabAll, null),
        (TabGlobal, ChatChannel.Global),
        (TabLocal, ChatChannel.Local),
        (TabFaction, ChatChannel.Faction),
    ];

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
        if (chat.Log.Lines.Count == 0 && chat.ViewChannel is null && !chat.Typing) return;

        var entries = chat.ShownEntries;
        _layout ??= MyGuiTemplates.Expand(MultiplayerLayouts.Chat(), player.UiResources);
        var arranged = MyGuiPresentation.Arrange(_layout, player.Width, player.Height, Bind(chat, entries), player.UiResources.Layers);
        controls.AddRange(arranged.Select(c => c with { Pickable = IsTab(c.Name) }));
    }

    /// <summary>
    /// Handles a click on one of the Faithful chat panel's channel filter buttons; returns true when consumed.
    /// </summary>
    public bool TryClick(UiControl c)
    {
        foreach (var (name, channel) in Tabs)
        {
            if (c.Name != name) continue;

            player.Chat.SetViewChannel(channel);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="name"/> is one of the clickable channel tab buttons.
    /// </summary>
    static bool IsTab(string name) => name is TabAll or TabGlobal or TabLocal or TabFaction;

    /// <summary>
    /// The panel's texts, channel button states and the typing line (hidden while not typing).
    /// </summary>
    UiBindings Bind(ChatBox chat, IReadOnlyList<ChatEntry> entries)
    {
        var b = new UiBindings();
        b.Text[LinesBox] = string.Join('\n', entries.Select(Caption));
        if (chat.Typing) b.Text[InputBox] = TypingCaption(chat);
        else b.Hidden.Add(InputBox);

        BindSuggestions(b, chat.Suggestions, player.Width, player.Height);

        foreach (var (name, channel) in Tabs)
        {
            b.Text[name] = ChatLog.ViewName(channel);
            b.Properties[name] = new Dictionary<string, string> { ["StateSelected"] = chat.ViewChannel == channel ? "true" : "false" };
        }

        foreach (string name in new[] { LinesBox, InputBox, SuggestionsBox })
            b.Properties[name] = new Dictionary<string, string> { ["NeedMouse"] = "false" };

        if (chat.Pings.Flash() is > 0f and float flash) b.Properties[RootName] = new Dictionary<string, string> { ["Colour"] = FlashTint(flash) };

        return b;
    }

    /// <summary>
    /// The drop-down on a <paramref name="width"/> by <paramref name="height"/> screen: hidden while closed, else a name a line, the selected one in
    /// <see cref="ChatInk.Mention"/>, its panel as tall as its lines.
    /// </summary>
    static void BindSuggestions(UiBindings b, ChatSuggestions suggestions, float width, float height)
    {
        if (suggestions.Names.Count == 0)
        {
            b.Hidden.Add(SuggestionsRoot);
            return;
        }

        var lines = suggestions.Names.Select((name, i) => SuggestionLine(name, i == suggestions.Selected));
        b.Text[SuggestionsBox] = string.Join('\n', lines);

        var panel = new UiRect(DropX * width, DropY * height, DropWidth * width, (DropFrame + DropLine * suggestions.Names.Count) * height);
        float inset = DropInset * panel.Width, frame = DropFrame * height / 2;
        b.Positions[SuggestionsRoot] = panel;
        b.Positions[SuggestionsBox] = new UiRect(panel.X + inset, panel.Y + frame, panel.Width - inset * 2, panel.Height - frame * 2);
    }

    /// <summary>
    /// A line of the drop-down: <c>@</c> and <paramref name="name"/>, literal, in <see cref="ChatInk.Mention"/> when <paramref name="selected"/>.
    /// </summary>
    static string SuggestionLine(string name, bool selected) =>
        PlayerInterface.Tag(selected ? ChatInk.Mention : ChatInk.Name) + MyGuiColours.Literal("@" + name);

    /// <summary>
    /// The panel's tint at a ping's <paramref name="flash"/>: from white toward a warm gold, as MyGUI "r g b".
    /// </summary>
    static string FlashTint(float flash) =>
        FormattableString.Invariant($"1 {1f - 0.2f * flash:0.###} {1f - 0.55f * flash:0.###}");

    /// <summary>
    /// A line as a caption: a message's channel letter, the time, then a notice in its colour, else the sender's name (blue for an admin) and the
    /// text.
    /// </summary>
    static string Caption(ChatEntry entry)
    {
        string time = PlayerInterface.Tag(ChatInk.Time) + ChatInk.TimePrefix(entry);
        string ink = PlayerInterface.Tag(entry.IsNotice ? ChatInk.Notice(entry) : ChatInk.Text);
        string text = ink + MentionedText(entry, ink);
        if (entry.Channel is not { } channel) return time + text;

        string tag = PlayerInterface.Tag(ChatInk.Tag(channel)) + MyGuiColours.Literal(ChatInk.Letter(channel));
        return tag + time + PlayerInterface.Tag(ChatInk.NameOf(entry)) + MyGuiColours.Literal(entry.Sender) + ": " + text;
    }

    /// <summary>
    /// <paramref name="entry"/>'s text, literal, each mention in its colour (<see cref="ChatInk.Of"/>) and the rest in <paramref name="ink"/>.
    /// </summary>
    static string MentionedText(ChatEntry entry, string ink)
    {
        var text = new StringBuilder();
        int from = 0;
        foreach (var mention in entry.Mentions)
        {
            text.Append(MyGuiColours.Literal(entry.Text[from..mention.Start]));
            text.Append(PlayerInterface.Tag(ChatInk.Of(mention)));
            text.Append(MyGuiColours.Literal(entry.Text.Substring(mention.Start, mention.Length)));
            text.Append(ink);
            from = mention.Start + mention.Length;
        }

        return text.Append(MyGuiColours.Literal(entry.Text[from..])).ToString();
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
