using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The chat history in the Meitou UI's Overview (docs/replication.md "Chat"): the DIALOGUE tab's Chat view, every line the chat keeps
/// (<see cref="ChatLog"/>) laid out as in the chat panel, in a scrolling well under a search box that keeps the lines whose sender or text holds the
/// query (any case). It follows the newest line while scrolled to the end.
/// </summary>
internal sealed class MeitouChatHistory
{
    /// <summary>
    /// The search box's, its clear button's and the list's widget IDs.
    /// </summary>
    static readonly ulong IdSearch = KitMotion.Id(0xC4B0u), IdSearchClear = KitMotion.Id(0xC4B1u), IdScroll = KitMotion.Id(0xC4B2u);

    /// <summary>
    /// Base widget ID for the history panel's channel filter buttons (All, built-in channels, and joined custom channels).
    /// </summary>
    const uint ChannelTabIdBase = 0xC4B4u;

    /// <summary>
    /// Layout in logical pixels: the text size, the gap between lines, the search box's height and the gap under it.
    /// </summary>
    const float FontSize = 13f, LineGap = 2f, SearchHeight = 30f, Gap = 8f, TabHeight = 24f;

    /// <summary>
    /// The search as typed.
    /// </summary>
    string _query = "";

    /// <summary>
    /// Active channel filter (null: All).
    /// </summary>
    ChatTopic? _viewTopic;

    /// <summary>
    /// Keeps the list on its newest line while it is scrolled to the end (a line arrived, the search changed), and on its first showing.
    /// </summary>
    readonly LogScrollFollow _follow = new();

    /// <summary>
    /// Whether the pointer hovered an item link last frame, pausing auto-scroll so the tooltip stays put.
    /// </summary>
    bool _hoveringItem;

    /// <summary>
    /// Draws the search box, the visible channel filter buttons, the match count while searching, and the lines that match in <paramref name="r"/>;
    /// a click on a shared place hands it to <see cref="ChatBox.ShowPlace"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, ChatBox chat, UiRect r, float s)
    {
        if (_viewTopic is { } view && !chat.IsTopicAvailable(view)) _viewTopic = null;

        var searchR = new UiRect(r.X, r.Y, MathF.Min(280f * s, r.Width), SearchHeight * s);
        _query = MeitouPanelHelpers.DrawSearchBox(canvas, IdSearch, IdSearchClear, searchR, _query, Loc.Tr("Search chat..."), s);

        string query = _query.Trim();
        float tabX = searchR.X + searchR.Width + 10f * s;
        float countReserve = query.Length > 0 ? 110f * s : 0f;
        float tabW = MathF.Max(0f, r.X + r.Width - tabX - countReserve);
        float tabY = searchR.Y + (searchR.Height - TabHeight * s) * 0.5f;
        var tabBar = new UiRect(tabX, tabY, tabW, TabHeight * s);

        // The unread marks are the chat panel's own view's; the history's tabs keep none.
        bool clicked = MeitouChatPanel.DrawChannelTabs(canvas, chat, _viewTopic, tabBar, s, interactive: true, registerHitArea: false,
            ChannelTabIdBase, pings: null, out var picked, out _, out _, out _);
        if (clicked) _viewTopic = picked;

        var matches = Matching(chat.Log.Lines, _viewTopic, chat.AllFilter(), query);
        float countX = tabBar.X + tabBar.Width + 10f * s;
        var countR = new UiRect(countX, searchR.Y, MathF.Max(0f, r.X + r.Width - countX), searchR.Height);
        if (query.Length > 0 && countR.Width > 30f * s) MeitouPanelHelpers.DrawMatchCount(canvas, countR, matches.Count, s);

        float listY = searchR.Y + searchR.Height + Gap * s;
        DrawList(canvas, matches, query.Length > 0 || _viewTopic is not null,
            new UiRect(r.X, listY, r.Width, MathF.Max(0f, r.Y + r.Height - listY)), s, chat.ShowPlace, chat.WhisperReply);
    }

    /// <summary>
    /// The lines matching <paramref name="view"/> whose sender, whisper recipient, or text holds <paramref name="query"/> (any case).
    /// </summary>
    static List<ChatEntry> Matching(IReadOnlyList<ChatEntry> lines, ChatTopic? view, Func<ChatTopic, bool>? inAll, string query) =>
        [.. lines.Where(e => ChatLog.MatchesTopic(e, view, inAll)
            && (query.Length == 0 || Holds(e.Sender, query) || Holds(e.Recipient, query) || Holds(e.Text, query)))];

    /// <summary>
    /// Whether <paramref name="text"/> holds <paramref name="query"/>, in any case.
    /// </summary>
    static bool Holds(string text, string query) => text.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The lines in a well filling <paramref name="r"/>, wrapped, scrolled and with a scrollbar when they overflow; a note when there are none.
    /// </summary>
    void DrawList(KitCanvas canvas, List<ChatEntry> entries, bool searching, UiRect r, float s, Action<Vector2>? showPlace,
        Action<string>? replyWhisper)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, r, 4f);
        float padX = 16f * s, padY = 12f * s;
        var inner = new UiRect(r.X + padX, r.Y + padY, MathF.Max(20f, r.Width - padX * 2f - 10f * s), MathF.Max(20f, r.Height - padY * 2f));
        if (entries.Count == 0)
        {
            string note = searching ? Loc.Tr("No matches") : Loc.Tr("No chat messages yet");
            canvas.DrawCenteredText(note, inner, FontSize * s, canvas.Tokens.GreyedBright);
            return;
        }

        var renderer = canvas.Renderer;
        float px = FontSize * s, lineGap = LineGap * s;
        float normalRowH = ChatRows.RowHeight(renderer, px, lineGap, shout: false);
        float shoutRowH = ChatRows.RowHeight(renderer, px, lineGap, shout: true);
        var rows = ChatRows.Wrap(renderer, entries, inner.Width, px);
        float contentH = ChatRows.TotalHeight(rows, normalRowH, shoutRowH);
        if (!_hoveringItem) _follow.Update(canvas.Input, IdScroll, contentH, inner.Height);
        float scroll = canvas.Input.Scroll(IdScroll, r, contentH, viewHeight: inner.Height, barPadY: 8f * s, barHitW: 14f * s);

        var (first, count, firstY) = VisibleRange(rows, normalRowH, shoutRowH, scroll, inner.Height);
        renderer.PushClip(inner);
        var shownRows = CollectionsMarshal.AsSpan(rows).Slice(first, count);
        _hoveringItem = ChatRows.Draw(canvas, shownRows, inner.X, inner.Y - scroll + firstY, normalRowH, shoutRowH, px, inner, showPlace,
            replyWhisper);
        renderer.PopClip();

        canvas.Scrollbar(IdScroll, r, contentH, inner.Height, insetRight: 4f, padY: 8f);
    }

    /// <summary>
    /// The first row intersecting [<paramref name="scroll"/>, <paramref name="scroll"/> + <paramref name="viewH"/>], how many rows to draw, and
    /// the first row's cumulative Y offset from the top of the list.
    /// </summary>
    static (int First, int Count, float FirstY) VisibleRange(List<ChatRow> rows, float normalRowH, float shoutRowH, float scroll, float viewH)
    {
        float y = 0f;
        int first = 0;
        while (first < rows.Count)
        {
            float h = ChatRows.HeightOf(rows[first], normalRowH, shoutRowH);
            if (y + h > scroll) break;

            y += h;
            first++;
        }

        float firstY = y;
        int end = first;
        float limit = scroll + viewH;
        while (end < rows.Count && y < limit)
        {
            y += ChatRows.HeightOf(rows[end], normalRowH, shoutRowH);
            end++;
        }

        return (first, end - first, firstY);
    }
}
