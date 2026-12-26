using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The scrollback of <see cref="MeitouChatPanel"/> while typing (docs/replication.md "Chat"): how far its rows are drawn scrolled back, gliding toward
/// <see cref="ChatBox.Scroll"/>'s line at the bottom of the view (up to the oldest row at its top), and its scrollbar. It takes no mouse.
/// </summary>
sealed class ChatScrollback
{
    /// <summary>
    /// The scrollbar's widget ID.
    /// </summary>
    static readonly ulong ScrollId = KitMotion.Id(0xC4A7u);

    /// <summary>
    /// The scrollbar's width in the Kit canvas's units (<see cref="KitCanvas.Scrollbar"/>'s resting track).
    /// </summary>
    const float BarWidth = 3.5f;

    /// <summary>
    /// How far the rows are drawn scrolled back from the newest, in pixels; 0 while not typing, so typing opens on the newest line.
    /// </summary>
    float _back;

    /// <summary>
    /// <see cref="ChatBox.VisibleReceived"/> as of the last frame.
    /// </summary>
    int _received;

    /// <summary>
    /// The lines that arrived in the current view since the last frame.
    /// </summary>
    int _arrived;

    /// <summary>
    /// <see cref="ChatBox.ViewTopic"/> as of the last frame (switching resets smooth scrollback).
    /// </summary>
    ChatTopic? _viewTopic;

    /// <summary>
    /// Once a frame, whether or not the panel draws: counts the lines that arrived; the scroll back drops while not typing or on a view switch.
    /// When <paramref name="paused"/> is true (hovering an item link), arrival tracking is frozen so the shown rows stay put.
    /// </summary>
    public void Track(ChatBox chat, bool paused = false)
    {
        if (chat.ViewTopic != _viewTopic)
        {
            _viewTopic = chat.ViewTopic;
            _received = chat.VisibleReceived;
            _arrived = 0;
            _back = 0f;
            return;
        }

        if (paused)
        {
            _arrived = 0;
            if (!chat.Typing) _back = 0f;
            return;
        }

        _arrived = chat.VisibleReceived - _received;
        _received = chat.VisibleReceived;
        if (!chat.Typing) _back = 0f;
    }

    /// <summary>
    /// The scroll back this frame of <paramref name="rows"/> (of <paramref name="entries"/> entries), each <paramref name="normalRowH"/> or
    /// <paramref name="shoutRowH"/> tall in a view <paramref name="viewH"/> tall; reports how far back the chat can go. Lines that arrived push the
    /// shown rows up by their own height, so a page scrolled back stays in place as they come.
    /// </summary>
    public float Back(KitCanvas canvas, ChatBox chat, IReadOnlyList<ChatRow> rows, int entries, float normalRowH, float shoutRowH, float viewH)
    {
        float most = MathF.Max(0f, ChatRows.TotalHeight(rows, normalRowH, shoutRowH) - viewH);
        chat.LimitScroll(Limit(rows, normalRowH, shoutRowH, most));
        if (chat.Scroll > 0) _back += HeightFrom(rows, Math.Max(0, entries - _arrived), normalRowH, shoutRowH);

        float target = MathF.Min(HeightFrom(rows, entries - chat.Scroll, normalRowH, shoutRowH), most);
        _back = Math.Clamp(KitInput.EaseScroll(_back, target, canvas.Motion.DeltaTime, canvas.Motion.Instant), 0f, most);
        return _back;
    }

    /// <summary>
    /// The scrollbar along <paramref name="view"/>'s right edge, centred in the panel's right padding (<paramref name="pad"/> pixels), where the
    /// rows <paramref name="contentH"/> tall are scrolled to; none while they fit.
    /// </summary>
    public void DrawBar(KitCanvas canvas, UiRect view, float contentH, float pad)
    {
        float inset = MathF.Max(0f, (pad / canvas.Scale - BarWidth) * 0.5f);
        canvas.Input.SetScroll(ScrollId, MathF.Max(0f, contentH - view.Height) - _back);
        canvas.Scrollbar(ScrollId, view, contentH, insetRight: inset);
    }

    /// <summary>
    /// The fewest newest lines whose rows are at least <paramref name="most"/> tall: how far back the scrollback goes.
    /// </summary>
    static int Limit(IReadOnlyList<ChatRow> rows, float normalRowH, float shoutRowH, float most)
    {
        int lines = 0;
        int i = rows.Count;
        float height = 0f;
        while (i > 0 && height < most)
        {
            int first = FirstRowOf(rows, i - 1);
            for (int j = first; j < i; j++) height += ChatRows.HeightOf(rows[j], normalRowH, shoutRowH);

            i = first;
            lines++;
        }

        return lines;
    }

    /// <summary>
    /// The first row of the entry <paramref name="row"/> is in.
    /// </summary>
    static int FirstRowOf(IReadOnlyList<ChatRow> rows, int row)
    {
        while (row > 0 && rows[row - 1].Entry == rows[row].Entry) row--;
        return row;
    }

    /// <summary>
    /// The total height of the rows belonging to entries from <paramref name="entry"/> on.
    /// </summary>
    static float HeightFrom(IReadOnlyList<ChatRow> rows, int entry, float normalRowH, float shoutRowH)
    {
        float height = 0f;
        for (int i = rows.Count - 1; i >= 0 && rows[i].Entry >= entry; i--) height += ChatRows.HeightOf(rows[i], normalRowH, shoutRowH);

        return height;
    }
}
