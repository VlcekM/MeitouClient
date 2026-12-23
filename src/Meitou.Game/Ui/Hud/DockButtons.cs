using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Modding;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// The columns of <see cref="CommandDock"/> a mod can add buttons to.
/// </summary>
internal enum DockColumn
{
    /// <summary>
    /// The window buttons (<c>AddNavButton</c>).
    /// </summary>
    Nav,

    /// <summary>
    /// The stance toggles (<c>AddStanceToggle</c>).
    /// </summary>
    Stances,

    /// <summary>
    /// The field actions under the job queue (<c>AddFieldAction</c>).
    /// </summary>
    Actions,
}

/// <summary>
/// The mods' buttons for <see cref="CommandDock"/>'s columns; the default has none.
/// </summary>
internal readonly record struct DockButtons(ModHudHost? Host, MeitouHudContext? Context)
{
    /// <summary>
    /// The rows the mods' buttons take at most in the window and stance columns, so the dock's own keep a height to click; more of them scroll
    /// there with the wheel (Meitou's look).
    /// </summary>
    const int MaxRows = 2;

    /// <summary>
    /// The field actions side by side at most, as the dock's own three; more of them scroll in their row.
    /// </summary>
    const int MaxAcross = 3;

    /// <summary>
    /// Whether any mod adds a button to the dock (it is then drawn afresh each frame, as a button's state is the mod's).
    /// </summary>
    public bool Any => Count(DockColumn.Nav) + Count(DockColumn.Stances) + Count(DockColumn.Actions) > 0;

    /// <summary>
    /// How many buttons the mods add to <paramref name="column"/>.
    /// </summary>
    public int Count(DockColumn column) => Host?.CountOf(column) ?? 0;

    /// <summary>
    /// The rows the mods' buttons take in <paramref name="column"/>.
    /// </summary>
    public int Rows(DockColumn column) => Math.Min(Count(column), column == DockColumn.Actions ? 1 : MaxRows);

    /// <summary>
    /// Draws the mods' buttons of <paramref name="column"/> in its <see cref="Rows"/> from <paramref name="top"/> on, each row
    /// <paramref name="rowH"/> high and <paramref name="gap"/> under the last; those that do not fit scroll with the wheel.
    /// </summary>
    public void Draw(KitCanvas canvas, DockColumn column, float x, float top, float width, float rowH, float gap)
    {
        int count = Count(column);
        if (count == 0 || Host is not { } host || Context is not { } ctx) return;

        int across = column == DockColumn.Actions ? Math.Min(count, MaxAcross) : 1;
        int lines = (count + across - 1) / across;
        int rows = Rows(column);
        float pitch = rowH + gap;
        var area = new UiRect(x, top, width, rows * pitch - gap);
        var first = new UiRect(x, top, (width - gap * (across - 1)) / across, rowH);
        if (lines <= rows)
        {
            host.DrawButtons(canvas, ctx, column, first, across, gap);
            return;
        }

        ulong scrollId = KitMotion.Id(0x7701u, (int)column);
        float contentH = lines * pitch - gap;
        float scroll = canvas.Input.Scroll(scrollId, area, contentH, stepPx: pitch, barPadY: 0f, barHitW: 6f * canvas.Scale);
        canvas.Renderer.PushClip(area);
        host.DrawButtons(canvas, ctx, column, first with { Y = top - scroll }, across, gap);
        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, area, contentH, area.Height, insetRight: 0f, padY: 0f);
    }
}
