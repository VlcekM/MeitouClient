using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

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
    /// <see cref="ChatLog.Received"/> as of the last frame.
    /// </summary>
    int _received;

    /// <summary>
    /// The lines that arrived since the last frame.
    /// </summary>
    int _arrived;

    /// <summary>
    /// Once a frame, whether or not the panel draws: counts the lines that arrived; the scroll back drops while not typing.
    /// </summary>
    public void Track(ChatBox chat)
    {
        _arrived = chat.Log.Received - _received;
        _received = chat.Log.Received;
        if (!chat.Typing) _back = 0f;
    }

    /// <summary>
    /// The scroll back this frame of rows whose entries are <paramref name="rowEntries"/> (each row's entry index, of <paramref name="entries"/>),
    /// <paramref name="rowH"/> tall in a view <paramref name="viewH"/> tall; reports how far back the chat can go. Lines that arrived push the shown
    /// rows up by their own height, so a page scrolled back stays in place as they come.
    /// </summary>
    public float Back(KitCanvas canvas, ChatBox chat, IReadOnlyList<int> rowEntries, int entries, float rowH, float viewH)
    {
        float most = MathF.Max(0f, rowEntries.Count * rowH - viewH);
        chat.LimitScroll(Limit(rowEntries, rowH, most));
        if (chat.Scroll > 0) _back += RowsFrom(rowEntries, Math.Max(0, entries - _arrived)) * rowH;

        float target = MathF.Min(RowsFrom(rowEntries, entries - chat.Scroll) * rowH, most);
        _back = Math.Clamp(KitInput.EaseScroll(_back, target, canvas.Motion.DeltaTime), 0f, most);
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
    static int Limit(IReadOnlyList<int> rowEntries, float rowH, float most)
    {
        int lines = 0;
        int i = rowEntries.Count;
        while (i > 0 && (rowEntries.Count - i) * rowH < most)
        {
            i = FirstRowOf(rowEntries, i - 1);
            lines++;
        }

        return lines;
    }

    /// <summary>
    /// The first row of the entry <paramref name="row"/> is in.
    /// </summary>
    static int FirstRowOf(IReadOnlyList<int> rowEntries, int row)
    {
        while (row > 0 && rowEntries[row - 1] == rowEntries[row]) row--;
        return row;
    }

    /// <summary>
    /// How many rows the entries from <paramref name="entry"/> on take.
    /// </summary>
    static int RowsFrom(IReadOnlyList<int> rowEntries, int entry)
    {
        int i = rowEntries.Count;
        while (i > 0 && rowEntries[i - 1] >= entry) i--;
        return rowEntries.Count - i;
    }
}
