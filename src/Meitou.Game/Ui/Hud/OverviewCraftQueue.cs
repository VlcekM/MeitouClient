using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// A visual run of identical recipes; indices still address the individual simulation jobs.
/// </summary>
internal readonly record struct CraftQueueGroup(int Start, int Count)
{
    /// <summary>
    /// The last job in the run, cancelled first to preserve work at its front.
    /// </summary>
    public int Last => Start + Count - 1;
}

/// <summary>
/// Consecutive crafting orders shown as counted rows, with revision-checked group dragging and single-copy cancellation.
/// </summary>
internal sealed class OverviewCraftQueue
{
    #region State

    /// <summary>
    /// The queue's drag-to-reorder of counted rows. Its owner is the bench and the queue's revision, so a queue that changes under the drag (a craft
    /// done, the move landed) starts it over; its rows are keyed by the index of their run.
    /// </summary>
    readonly QueueRowDrag<(string? Site, long Revision), int> _drag = new();

    /// <summary>
    /// The runs' row indexes, the drag's row keys (reused each frame).
    /// </summary>
    readonly List<int> _rows = [];

    /// <summary>
    /// The underlying job whose description the pointer requests this frame.
    /// </summary>
    public int HoveredIndex { get; private set; } = -1;

    /// <summary>
    /// The bill selected for copying.
    /// </summary>
    public Guid? SelectedBill { get; set; }

    /// <summary>
    /// The bill whose Details button was clicked this frame.
    /// </summary>
    public Guid? DetailsRequested { get; private set; }

    /// <summary>
    /// Ends a gesture when its window or station is no longer current.
    /// </summary>
    public void CancelDrag()
    {
        _drag.Cancel();
        HoveredIndex = -1;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Partitions the queue by complete recipe key, retaining separated runs and weapon models as distinct rows.
    /// </summary>
    internal static List<CraftQueueGroup> Groups(CraftView? craft)
    {
        var groups = new List<CraftQueueGroup>();
        if (craft is null) return groups;

        for (int i = 0; i < craft.Queue.Count;)
        {
            int start = i++;
            while (i < craft.Queue.Count && craft.BillAt(start) is null && craft.BillAt(i) is null
                && craft.Queue[i].Key == craft.Queue[start].Key) i++;
            groups.Add(new(start, i - start));
        }

        return groups;
    }

    /// <summary>
    /// Draws bills and grouped legacy crafts.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft, UiRect r, float s, string? place = null)
    {
        HoveredIndex = -1;
        DetailsRequested = null;
        if (canvas.Input.RightJustPressed) CancelDrag();

        string caption = place is null ? Loc.Tr("Queue") : Loc.Format("{1}: {2}", Loc.Tr("Queue"), place);
        MeitouPanelHelpers.DrawSectionHeader(canvas, caption, new(r.X, r.Y, r.Width, 18f * s), s);
        float repeatH = 26f * s;
        var well = new UiRect(r.X, r.Y + 23f * s, r.Width, MathF.Max(40f, r.Height - 23f * s - repeatH));
        MeitouPanelHelpers.DrawWarmWell(canvas, well, 4f);
        var inner = new UiRect(well.X + 6f * s, well.Y + 6f * s, well.Width - 20f * s, well.Height - 12f * s);
        var groups = Groups(craft);
        var rows = RowKeys(groups.Count);
        float pitch = 34f * s;
        float rowH = pitch - 4f * s;
        float contentHeight = groups.Count * pitch;
        ulong scrollId = KitMotion.Id(0x7450u);
        float scroll = canvas.Input.Scroll(scrollId, well, contentHeight, viewHeight: inner.Height, barPadY: 5f * s, barHitW: 14f * s);
        float top = inner.Y - scroll;
        BeginDrag(canvas, player, site, craft, groups, rows, top, pitch);

        canvas.Renderer.PushClip(inner);
        if (groups.Count == 0) canvas.DrawCenteredText(Loc.Tr("Queue empty"), inner, 12f * s, canvas.Tokens.GreyedBright);
        else if (site is not null && craft is not null) DrawRows(canvas, player, site, craft, groups, rows, inner, top, pitch, rowH, s);

        canvas.Renderer.PopClip();
        if (site is not null && craft is not null) DrawLiftedRow(canvas, player, site, craft, groups, inner, top, rowH, s);
        canvas.Scrollbar(scrollId, well, contentHeight, inner.Height, insetRight: 3f, padY: 5f);
        DrawRepeatRow(canvas, player, site, craft, new(r.X, well.Y + well.Height, r.Width, repeatH), s);
    }

    /// <summary>
    /// Draws the bench's Repeat Queue tick box under its queue, clickable over the whole row.
    /// </summary>
    static void DrawRepeatRow(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft, UiRect row, float s)
    {
        bool repeat = craft?.Repeat == true;
        float size = 18f * s;
        var tick = new UiRect(row.X + 4f * s, row.Y + (row.Height - size) * 0.5f, size, size);
        if (site is not null && craft is not null)
        {
            bool rowClicked = canvas.Input.Interact(KitMotion.Id(0x7493u), row, focusable: true).Clicked;
            bool ticked = canvas.TickBox(KitMotion.Id(0x7494u), tick, repeat);
            if (rowClicked || ticked) player.Say(new RepeatCrafts(site, !repeat) { Tick = player.Session.CommandTick });
        }

        float px = 12.5f * s;
        canvas.Renderer.DrawText(Loc.Tr("Repeat Queue"), tick.X + size + 8f * s, row.Y + (row.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            craft is null ? canvas.Tokens.Greyed : repeat ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
    }

    /// <summary>
    /// The drag's row keys for <paramref name="count"/> runs: their indexes.
    /// </summary>
    List<int> RowKeys(int count)
    {
        if (_rows.Count > count) _rows.RemoveRange(count, _rows.Count - count);
        while (_rows.Count < count) _rows.Add(_rows.Count);

        return _rows;
    }

    /// <summary>
    /// Starts the drag's frame (<see cref="QueueRowDrag{TOwner, TRow}.Begin"/>) and sends the move of a run let go somewhere new: onto the first
    /// job of the run it lands on when moving up, after its last when moving down, with the queue it was dragged on, so a queue changed meanwhile
    /// refuses it.
    /// </summary>
    void BeginDrag(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft, List<CraftQueueGroup> groups, List<int> rows,
        float top, float pitch)
    {
        var owner = (site, craft?.QueueRevision ?? 0);
        if (_drag.Begin(canvas, owner, rows, top, pitch) is not { } move || site is null || craft is null) return;

        var target = groups[move.To];
        Move(player, site, groups[move.From], move.To < move.From ? target.Start : target.Last, craft.Queue.Select(q => q.Key).ToArray(),
            craft.QueueRevision);
    }

    /// <summary>
    /// Draws the runs' rows from <paramref name="top"/>, each gliding to its slot, the lifted one left for <see cref="DrawLiftedRow"/> and its
    /// landing slot marked.
    /// </summary>
    void DrawRows(KitCanvas canvas, PlayerInterface player, string site, CraftView craft, List<CraftQueueGroup> groups, List<int> rows,
        UiRect inner, float top, float pitch, float rowH, float s)
    {
        _drag.DrawTargetSlot(canvas, inner, top, pitch, rowH, s);
        for (int row = 0; row < groups.Count; row++)
        {
            if (row == _drag.Lifted) continue;

            var at = new UiRect(inner.X, _drag.RowY(canvas.Motion, row, rows[row], top, pitch), inner.Width, rowH);
            if (at.Y + at.Height < inner.Y || at.Y > inner.Y + inner.Height) continue;

            DrawRow(canvas, player, site, craft, groups[row], row, row > 0 ? groups[row - 1].Start : -1, at, inner, s, lifted: false);
        }

        _drag.End(rows);
    }

    /// <summary>
    /// Draws the lifted run's row under the pointer, over the well's clip.
    /// </summary>
    void DrawLiftedRow(KitCanvas canvas, PlayerInterface player, string site, CraftView craft, List<CraftQueueGroup> groups, UiRect inner,
        float top, float rowH, float s)
    {
        int row = _drag.Lifted;
        if (row < 0 || row >= groups.Count) return;

        var at = _drag.LiftedBox(canvas, row, inner, top, rowH, s);
        DrawRow(canvas, player, site, craft, groups[row], row, -1, at, at, s, lifted: true);
    }

    /// <summary>
    /// Draws one counted row: the first job's progress, a full-group move-up button, and cancellation of its last copy. A <paramref name="lifted"/>
    /// row is lighter with a brass rim and has no buttons.
    /// </summary>
    void DrawRow(KitCanvas canvas, PlayerInterface player, string site, CraftView craft, CraftQueueGroup group, int row,
        int previousStart, UiRect at, UiRect clip, float s, bool lifted)
    {
        var bill = craft.BillAt(group.Start);
        bool active = group.Start == craft.ActiveIndex();
        float controlsWidth = bill is not null ? 109f * s : 46f * s;
        DrawRowContent(canvas, craft, group, bill, at, s, controlsWidth, active, lifted);
        if (lifted) return;

        var body = new UiRect(at.X, at.Y, MathF.Max(0f, at.Width - controlsWidth), at.Height);
        var (hovered, pressed, _, _, _) = canvas.Input.Interact(KitMotion.Id(0x7460u, group.Start), body, silent: true);
        if (hovered)
        {
            HoveredIndex = group.Start;
            player.Production.HoverCraftQueue();
        }

        if (pressed && canvas.Input.LeftJustPressed)
        {
            SelectedBill = bill?.Id;
            player.Production.CraftFocus = craft.Queue[group.Start].Key;
        }

        _drag.Hold(row, pressed, canvas.Input.Pointer.Y, at.Y);

        // Partly clipped rows can be inspected and dragged, but their action buttons must be fully inside the viewport.
        if (at.Y < clip.Y || at.Y + at.Height > clip.Y + clip.Height) return;

        DrawRowButtons(canvas, player, site, craft, group, bill, previousStart, at, s);
    }

    /// <summary>
    /// Draws progress and quantity on each row, highlighting the same craft as the bench's output.
    /// </summary>
    void DrawRowContent(KitCanvas canvas, CraftView craft, CraftQueueGroup group, CraftBill? bill, UiRect at, float s,
        float controlsWidth, bool active, bool lifted)
    {
        var bg = lifted ? MeitouPanelHelpers.LiftedRowFill
            : active ? UiTokens.Rgba(40, 34, 28, 0.85f)
            : UiTokens.Rgba(24, 20, 18, 0.72f);
        var border = lifted ? MeitouPanelHelpers.LiftedRowRim(canvas.Tokens)
            : bill is not null && SelectedBill == bill.Id ? canvas.Tokens.BrassLight
            : canvas.Tokens.PlateRimSoft;
        canvas.Renderer.Rect(at, bg, 3f * s, border, 1f);

        var (_, name, progress, _) = craft.Queue[group.Start];
        if (progress > 0.005f)
        {
            canvas.ProgressBar(KitMotion.Id(0x74C0u, group.Start), new(at.X + 3f * s, at.Y + at.Height - 5f * s,
                at.Width - 6f * s, 3f * s), progress);
        }

        if (bill?.Settings.Name is { Length: > 0 } customName) name = customName;

        DrawLabel(canvas, at, name, bill?.Settings.StockTarget ?? bill?.Settings.Remaining ?? group.Count,
            active, bill?.Active == false, bill?.Settings.StockTarget.HasValue == true, controlsWidth, s);
    }

    /// <summary>
    /// Offers a move for a legacy group, quantity and details for a bill, and cancellation for either.
    /// </summary>
    void DrawRowButtons(KitCanvas canvas, PlayerInterface player, string site, CraftView craft, CraftQueueGroup group, CraftBill? bill,
        int previousStart, UiRect at, float s)
    {
        var up = new UiRect(at.X + at.Width - 43f * s, at.Y + 5f * s, 18f * s, 19f * s);
        if (bill is null && previousStart >= 0 && canvas.ForgedChevronButton(KitMotion.Id(0x7470u, group.Start), up, up: true,
            tooltip: Loc.Tr("Move up 1 position")))
        {
            CancelDrag();
            Move(player, site, group, previousStart, craft.Queue.Select(q => q.Key).ToArray(), craft.QueueRevision);
        }

        if (bill is not null)
        {
            DrawQuantityButtons(canvas, player, site, bill.Id, group.Start, at, s);
            var details = new UiRect(at.X + at.Width - 81f * s, at.Y + 4f * s, 56f * s, 22f * s);
            if (canvas.ForgedButton(KitMotion.Id(0x7492u, group.Start), details, Loc.Tr("Details"), fontSize: 10f, uppercase: false))
            {
                CancelDrag();
                SelectedBill = bill.Id;
                player.Production.CraftFocus = craft.Queue[group.Start].Key;
                DetailsRequested = bill.Id;
            }
        }

        var cancel = new UiRect(at.X + at.Width - 22f * s, at.Y + 5f * s, 18f * s, 19f * s);
        if (canvas.ForgedButton(KitMotion.Id(0x7480u, group.Start), cancel, "x", danger: true, fontSize: 10f,
            uppercase: false, tooltip: Loc.Tr("Remove")))
        {
            CancelDrag();
            player.Say(new CancelCraft(site, group.Last)
            {
                BillId = bill?.Id ?? Guid.Empty,
                Tick = player.Session.CommandTick,
                ExpectedRevision = craft.QueueRevision,
            });
        }
    }

    /// <summary>
    /// Keeps the quantity visible in its own lane even when a long recipe name must be shortened.
    /// </summary>
    static void DrawLabel(KitCanvas canvas, UiRect at, string name, int count, bool active, bool inactive, bool stockTarget, float controlsWidth, float s)
    {
        float px = 12f * s;
        string quantity = stockTarget ? Loc.Tr("Target {1,num}", count) : count.ToString(CultureInfo.InvariantCulture);
        float quantityWidth = canvas.Renderer.MeasureText(quantity, px) + 20f * s;
        float end = at.X + at.Width - controlsWidth - 3f * s;
        float y = at.Y + (at.Height - canvas.Renderer.LineHeight(px)) * 0.5f - 1f * s;
        string fitted = canvas.Renderer.FitText(name, MathF.Max(0, end - at.X - 7f * s - quantityWidth), px);
        canvas.Renderer.DrawText(fitted, at.X + 7f * s, y, px, inactive ? canvas.Tokens.GreyedBright : active ? canvas.Tokens.PaperLight : canvas.Tokens.Main);

        // Draw the multiplication mark geometrically so quantity badges do not depend on the font's symbol coverage.
        float x = end - quantityWidth + 7f * s;
        float cy = y + canvas.Renderer.LineHeight(px) * 0.5f;
        float arm = 2.5f * s;
        var quantityColor = inactive ? canvas.Tokens.GreyedBright : canvas.Tokens.BrassLight;
        if (!stockTarget)
        {
            canvas.Renderer.Line(new(x - arm, cy - arm), new(x + arm, cy + arm), 1.2f * s, quantityColor);
            canvas.Renderer.Line(new(x - arm, cy + arm), new(x + arm, cy - arm), 1.2f * s, quantityColor);
        }

        canvas.Renderer.DrawText(quantity, x + 6f * s, y, px, quantityColor);
    }

    /// <summary>
    /// Moves existing jobs as a block without combining their work, recipes or critical rolls.
    /// </summary>
    static void Move(PlayerInterface player, string site, CraftQueueGroup group, int to, string[] recipes, long revision) =>
        player.Say(new MoveCraft(site, group.Start, to, recipes)
        {
            Tick = player.Session.CommandTick,
            Count = group.Count,
            ExpectedRevision = revision,
        });

    /// <summary>
    /// Draws the remaining-quantity controls beside the cancel button.
    /// </summary>
    static void DrawQuantityButtons(KitCanvas canvas, PlayerInterface player, string site, Guid billId, int index, UiRect at, float s)
    {
        float x = at.X + at.Width - 103f * s;
        var up = new UiRect(x, at.Y + 2f * s, 18f * s, 12f * s);
        var down = new UiRect(x, at.Y + 15f * s, 18f * s, 12f * s);
        int delta = CraftBillQuantity.DrawButtons(canvas, KitMotion.Id(0x7490u, index), up, KitMotion.Id(0x7491u, index), down);
        if (delta != 0)
            player.Say(new AdjustCraftBill(site, billId, delta) { Tick = player.Session.CommandTick });
    }

    #endregion
}
