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
    /// Base widget ID for the history panel's channel filter buttons (4 consecutive IDs).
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
    ChatChannel? _viewChannel;

    /// <summary>
    /// The list's furthest scroll as of the last frame (its newest line at the bottom).
    /// </summary>
    float _end;

    /// <summary>
    /// Draws the search box, the channel filter buttons, the match count while searching, and the lines that match in <paramref name="r"/>; a click
    /// on a shared place hands it to <paramref name="showPlace"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, ChatLog log, UiRect r, float s, Action<Vector2>? showPlace)
    {
        var searchR = new UiRect(r.X, r.Y, MathF.Min(280f * s, r.Width), SearchHeight * s);
        _query = MeitouPanelHelpers.DrawSearchBox(canvas, IdSearch, IdSearchClear, searchR, _query, Loc.Tr("Search chat..."), s);

        float tabX = searchR.X + searchR.Width + 10f * s;
        float tabW = MathF.Min(260f * s, MathF.Max(0f, r.X + r.Width - tabX));
        float tabY = searchR.Y + (searchR.Height - TabHeight * s) * 0.5f;
        var tabBar = new UiRect(tabX, tabY, tabW, TabHeight * s);

        // The unread marks are the chat panel's own view's; the history's tabs keep none.
        bool clicked = MeitouChatPanel.DrawChannelTabs(canvas, _viewChannel, tabBar, s, interactive: true, registerHitArea: false, ChannelTabIdBase,
            pings: null, out var picked);
        if (clicked) _viewChannel = picked;

        string query = _query.Trim();
        var matches = Matching(log.Lines, _viewChannel, query);
        float countX = tabBar.X + tabBar.Width + 10f * s;
        var countR = new UiRect(countX, searchR.Y, MathF.Max(0f, r.X + r.Width - countX), searchR.Height);
        if (query.Length > 0 && countR.Width > 30f * s) MeitouPanelHelpers.DrawMatchCount(canvas, countR, matches.Count, s);

        float listY = searchR.Y + searchR.Height + Gap * s;
        DrawList(canvas, matches, query.Length > 0 || _viewChannel is not null,
            new UiRect(r.X, listY, r.Width, MathF.Max(0f, r.Y + r.Height - listY)), s, showPlace);
    }

    /// <summary>
    /// The lines matching <paramref name="channel"/> whose sender or text holds <paramref name="query"/> (any case).
    /// </summary>
    static List<ChatEntry> Matching(IReadOnlyList<ChatEntry> lines, ChatChannel? channel, string query) =>
        [.. lines.Where(e => ChatLog.MatchesChannel(e, channel) && (query.Length == 0 || Holds(e.Sender, query) || Holds(e.Text, query)))];

    /// <summary>
    /// Whether <paramref name="text"/> holds <paramref name="query"/>, in any case.
    /// </summary>
    static bool Holds(string text, string query) => text.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The lines in a well filling <paramref name="r"/>, wrapped, scrolled and with a scrollbar when they overflow; a note when there are none.
    /// </summary>
    void DrawList(KitCanvas canvas, List<ChatEntry> entries, bool searching, UiRect r, float s, Action<Vector2>? showPlace)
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
        FollowNewest(canvas.Input, contentH, inner.Height);
        float scroll = canvas.Input.Scroll(IdScroll, r, contentH, viewHeight: inner.Height, barPadY: 8f * s, barHitW: 14f * s);

        var (first, count, firstY) = VisibleRange(rows, normalRowH, shoutRowH, scroll, inner.Height);
        renderer.PushClip(inner);
        var shownRows = CollectionsMarshal.AsSpan(rows).Slice(first, count);
        ChatRows.Draw(canvas, shownRows, inner.X, inner.Y - scroll + firstY, normalRowH, shoutRowH, px, inner, showPlace);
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

    /// <summary>
    /// Keeps the list on its newest line when its end moves (a line arrived, the search changed) while it was scrolled to the end, and on its first
    /// showing; scrolled back, it stays where it is.
    /// </summary>
    void FollowNewest(KitInput input, float contentH, float viewH)
    {
        float end = MathF.Max(0f, contentH - viewH);
        if (end != _end && input.ScrollOffset(IdScroll) >= _end - 1f) input.SetScroll(IdScroll, end);

        _end = end;
    }
}
