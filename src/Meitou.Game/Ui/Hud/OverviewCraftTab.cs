using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Tab 3 (CRAFTING): wider 3-column top (Stations, Items, draggable Queue with Repeat toggle) and a 2-pane worn-parchment
/// Description card below.
/// </summary>
internal sealed class OverviewCraftTab
{
    #region Fields

    /// <summary>
    /// The queue's drag-to-reorder. Its owner is the bench and the queue's revision, so a queue that changes under the drag (a craft done, the
    /// move landed) starts it over; its rows are keyed by index, as a recipe can be queued more than once.
    /// </summary>
    readonly QueueRowDrag<(string? Site, long Revision), int> _queueDrag = new();

    /// <summary>
    /// The queue's row indexes, the drag's row keys (reused each frame).
    /// </summary>
    readonly List<int> _queueRows = [];

    /// <summary>
    /// Index of the hovered queue entry this frame (-1 when none).
    /// </summary>
    int _hoveredQueueIndex = -1;

    /// <summary>
    /// Recipe key hovered in the Items column this frame (null when none).
    /// </summary>
    string? _hoveredItemKey;

    /// <summary>
    /// The Items column's search text (case-insensitive substring match on recipe name).
    /// </summary>
    string _craftSearch = "";

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the Crafting tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var prod = player.Production;
        var stations = prod.CraftStations();
        if (prod.CraftStation is null || stations.All(st => st.Site != prod.CraftStation))
            prod.CraftStation = stations.FirstOrDefault()?.Site;

        float topH = MathF.Round(r.Height * 0.62f);
        float gap = 10f * s;
        var topR = new UiRect(r.X, r.Y, r.Width, topH);
        var descR = new UiRect(r.X, r.Y + topH + gap, r.Width, MathF.Max(60f, r.Height - topH - gap));

        float colGap = 10f * s;
        float col1W = MathF.Round((topR.Width - colGap * 2f) * 0.25f);
        float col2W = MathF.Round((topR.Width - colGap * 2f) * 0.375f);
        float col3W = topR.Width - col1W - col2W - colGap * 2f;

        var col1R = new UiRect(topR.X, topR.Y, col1W, topR.Height);
        var col2R = new UiRect(col1R.X + col1W + colGap, topR.Y, col2W, topR.Height);
        var col3R = new UiRect(col2R.X + col2W + colGap, topR.Y, col3W, topR.Height);

        _hoveredQueueIndex = -1;
        _hoveredItemKey = null;

        DrawStationsColumn(canvas, prod, stations, col1R, s);

        var activeSite = prod.CraftStation;
        var activeMachine = activeSite is not null ? prod.Machine(activeSite) : null;
        var options = activeSite is not null
            ? player.Session.CurrentSnapshot.Crafts.GetValueOrDefault(activeSite) ?? []
            : [];

        // Search box at the top of the Items column.
        float searchH = 26f * s;
        var searchR = new UiRect(col2R.X, col2R.Y, col2R.Width, searchH);
        var itemsR = new UiRect(col2R.X, col2R.Y + searchH + 6f * s, col2R.Width, col2R.Height - searchH - 6f * s);
        _craftSearch = DrawSearchBox(canvas, searchR, _craftSearch, s);

        DrawItemsColumn(canvas, player, activeSite, options, itemsR, s, _craftSearch);
        DrawQueueColumn(canvas, player, activeSite, activeMachine?.Craft, col3R, s);
        DrawDescriptionCard(canvas, player, activeSite, activeMachine?.Craft, options, descR, s);
    }

    /// <summary>
    /// Draws Column 1 (STATIONS): scrollable list of the player's and allies' crafting benches.
    /// </summary>
    static void DrawStationsColumn(KitCanvas canvas, ProductionWindows prod, List<MachineSnapshot> stations, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Stations"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 6f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 8f * s, wellR.Height - pad * 2f);
        float rowH = 28f * s, rowGap = 4f * s;
        float contentH = stations.Count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(0x7400u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        if (stations.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No crafting stations"), innerR, 12f * s, canvas.Tokens.GreyedBright);
        }
        else
        {
            float y = innerR.Y - scroll;
            for (int i = 0; i < stations.Count; i++)
            {
                var st = stations[i];
                var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);
                if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
                {
                    bool selected = st.Site == prod.CraftStation;
                    if (canvas.ForgedButton(KitMotion.Id(0x7410u, i), rowR, prod.StationName(st), selected: selected, fontSize: 12f, uppercase: false))
                        prod.CraftStation = st.Site;
                }

                y += rowH + rowGap;
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 5f);
    }

    /// <summary>
    /// An inline search box above the Items column: click to type, Enter commits, Esc cancels. Returns the current search text.
    /// </summary>
    static string DrawSearchBox(KitCanvas canvas, UiRect r, string current, float s)
    {
        ulong id = KitMotion.Id(0x7425u);
        bool editing = canvas.Input.EditingId == id;
        string shown = editing ? canvas.Input.EditBuffer : current;

        if (editing)
        {
            canvas.Input.SetEditRect(r);
            canvas.Renderer.Rect(r, canvas.Tokens.Main with { W = 0.10f }, 3f * s);
        }
        else
        {
            var (hovered, _, clicked, _, _) = canvas.Input.Interact(id, r, null, focusable: true);
            if (hovered) canvas.Renderer.Rect(r, canvas.Tokens.Main with { W = 0.06f }, 3f * s);
            if (clicked) canvas.Input.BeginEdit(id, current, r);
        }

        float px = 12f * s;
        float lh = canvas.Renderer.LineHeight(px);
        float tx = r.X + 6f * s;
        float ty = r.Y + (r.Height - lh) * 0.5f;

        if (editing)
        {
            if (canvas.Input.EditSelectionLength > 0)
            {
                float s0 = canvas.Renderer.MeasureText(shown[..canvas.Input.EditSelectionStart], px);
                float s1 = canvas.Renderer.MeasureText(shown[..(canvas.Input.EditSelectionStart + canvas.Input.EditSelectionLength)], px);
                canvas.Renderer.Rect(new UiRect(tx + s0, ty, MathF.Max(1f, s1 - s0), lh), canvas.Tokens.Brass with { W = 0.55f }, 2f * s);
            }

            canvas.Renderer.DrawText(shown, tx, ty, px, canvas.Tokens.PaperLight);
            if (((int)(canvas.Motion.Time * 2f) & 1) == 0)
            {
                float caretX = tx + canvas.Renderer.MeasureText(shown[..canvas.Input.EditCaret], px);
                canvas.Renderer.Rect(new UiRect(caretX, ty, 1.5f * s, lh), canvas.Tokens.PaperLight);
            }
        }
        else
        {
            string placeholder = current.Length == 0 ? Loc.Tr("Search") : "";
            string drawText = current.Length > 0 ? current : placeholder;
            var colour = current.Length > 0 ? canvas.Tokens.Main : canvas.Tokens.GreyedBright;
            canvas.Renderer.DrawText(drawText, tx, ty, px, colour);
        }

        if (canvas.Input.CommittedEditId == id)
            return canvas.Input.CommittedEditText;

        return current;
    }

    /// <summary>
    /// Draws Column 2 (ITEMS): scrollable list of researched craft recipes for the selected bench; clicking an unlocked recipe queues it.
    /// </summary>
    void DrawItemsColumn(KitCanvas canvas, PlayerInterface player, string? site, IReadOnlyList<CraftOptionView> options, UiRect r, float s, string search)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Items"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        var rows = options.Where(o => o.Listed).ToList();
        if (search.Length > 0)
            rows = rows.Where(o => o.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        float pad = 6f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 8f * s, wellR.Height - pad * 2f);
        float rowH = 26f * s, rowGap = 4f * s;
        float contentH = rows.Count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(0x7420u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        if (site is null || rows.Count == 0)
        {
            string msg = site is null
                ? Loc.Tr("Select a crafting station")
                : Loc.Tr("No items available to craft. You need to buy blueprints or research new items to craft them here");
            canvas.Renderer.DrawWrappedText(msg, innerR.X + 6f * s, innerR.Y + 8f * s, innerR.Width - 12f * s, 12f * s, canvas.Tokens.GreyedBright);
        }
        else
        {
            float y = innerR.Y - scroll;
            for (int i = 0; i < rows.Count; i++)
            {
                var opt = rows[i];
                var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);
                if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
                {
                    var hitR = rowR.Intersect(innerR);
                    var (clicked, hovered, _, drawR, _) = hitR.Width > 0f && hitR.Height > 0f
                        ? canvas.ForgedButtonFrame(KitMotion.Id(0x7430u, i), rowR, selected: opt.Key == player.Production.CraftFocus,
                            danger: !opt.Unlocked)
                        : (false, false, false, rowR, canvas.Tokens.Main);

                    if (hovered) _hoveredItemKey = opt.Key;
                    if (clicked)
                    {
                        player.Production.CraftFocus = opt.Key;
                        if (opt.Unlocked)
                            player.Say(new QueueCraft(site, opt.Key) { Tick = player.Session.CommandTick });
                    }

                    var col = !opt.Unlocked ? canvas.Tokens.BadBright : hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
                    float px = 12f * s;
                    float ty = drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
                    string fitted = canvas.Renderer.FitText(opt.Name, drawR.Width - 14f * s, px);
                    canvas.Renderer.DrawText(fitted, drawR.X + 8f * s, ty, px, col);
                }

                y += rowH + rowGap;
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 5f);
    }

    /// <summary>
    /// Draws Column 3 (QUEUE): draggable craft queue rows with progress bars, raise-priority, cancel, and the Repeat Queue tickbox.
    /// </summary>
    void DrawQueueColumn(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft, UiRect r, float s)
    {
        float headH = 18f * s;
        float repeatH = 26f * s;
        float repeatGap = 6f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Queue"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, MathF.Max(40f, r.Height - headH - 5f * s - repeatH - repeatGap));
        var repeatR = new UiRect(r.X, wellR.Y + wellR.Height + repeatGap, r.Width, repeatH);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        var rows = QueueRows(craft);
        float pad = 6f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 8f * s, wellR.Height - pad * 2f);
        float rowH = 26f * s, rowGap = 4f * s;
        float contentH = rows.Count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(0x7450u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);
        float top = innerR.Y - scroll;
        BeginQueueDrag(canvas, player, site, craft, rows, top, rowH + rowGap);

        canvas.Renderer.PushClip(innerR);
        if (craft is null || rows.Count == 0) canvas.DrawCenteredText(Loc.Tr("Queue empty"), innerR, 12f * s, canvas.Tokens.GreyedBright);
        else DrawQueueRows(canvas, player, site, craft, rows, innerR, top, rowH, rowGap, s);

        canvas.Renderer.PopClip();
        if (craft is not null) DrawLiftedQueueRow(canvas, player, site, craft, innerR, top, rowH, s);
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 5f);

        DrawRepeatRow(canvas, player, site, craft, repeatR, s);
    }

    /// <summary>
    /// The drag's row keys for <paramref name="craft"/>'s queue: its indexes.
    /// </summary>
    List<int> QueueRows(CraftView? craft)
    {
        int count = craft?.Queue.Count ?? 0;
        if (_queueRows.Count > count) _queueRows.RemoveRange(count, _queueRows.Count - count);
        while (_queueRows.Count < count) _queueRows.Add(_queueRows.Count);

        return _queueRows;
    }

    /// <summary>
    /// Starts the queue's drag frame (<see cref="QueueRowDrag{TOwner, TRow}.Begin"/>) and sends the move of a row let go somewhere new, with the
    /// queue it was dragged on, so a queue changed meanwhile refuses it.
    /// </summary>
    void BeginQueueDrag(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft, List<int> rows, float top, float pitch)
    {
        var owner = (site, craft?.QueueRevision ?? 0);
        if (_queueDrag.Begin(canvas, owner, rows, top, pitch) is not { } move || site is null || craft is null) return;

        player.Say(new MoveCraft(site, move.From, move.To, craft.Queue.Select(q => q.Key).ToArray())
        {
            Tick = player.Session.CommandTick,
            ExpectedRevision = craft.QueueRevision,
        });
    }

    /// <summary>
    /// Draws the queue's rows from <paramref name="top"/>, each gliding to its slot, the lifted one left for <see cref="DrawLiftedQueueRow"/> and
    /// its landing slot marked.
    /// </summary>
    void DrawQueueRows(KitCanvas canvas, PlayerInterface player, string? site, CraftView craft, List<int> rows, UiRect innerR, float top, float rowH,
        float rowGap, float s)
    {
        float pitch = rowH + rowGap;
        _queueDrag.DrawTargetSlot(canvas, innerR, top, pitch, rowH, s);

        for (int i = 0; i < rows.Count; i++)
        {
            if (i == _queueDrag.Lifted) continue;

            var rowR = new UiRect(innerR.X, _queueDrag.RowY(canvas.Motion, i, rows[i], top, pitch), innerR.Width, rowH);
            if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
                DrawQueueRow(canvas, player, site, craft, i, rowR, s, lifted: false);
        }

        _queueDrag.End(rows);
    }

    /// <summary>
    /// Draws the lifted queue row under the pointer, over the well's clip.
    /// </summary>
    void DrawLiftedQueueRow(KitCanvas canvas, PlayerInterface player, string? site, CraftView craft, UiRect innerR, float top, float rowH, float s)
    {
        int i = _queueDrag.Lifted;
        if (i < 0 || i >= craft.Queue.Count) return;

        var rowR = _queueDrag.LiftedBox(canvas, i, innerR, top, rowH, s);
        DrawQueueRow(canvas, player, site, craft, i, rowR, s, lifted: true);
    }

    /// <summary>
    /// Draws queue row <paramref name="i"/> in <paramref name="rowR"/>: its number in the shown order, name and progress, its drag handle, and its
    /// raise-priority and cancel buttons. A <paramref name="lifted"/> row is lighter with a brass rim.
    /// </summary>
    void DrawQueueRow(KitCanvas canvas, PlayerInterface player, string? site, CraftView craft, int i, UiRect rowR, float s, bool lifted)
    {
        var (_, name, progress, _) = craft.Queue[i];
        bool active = i == 0;
        var bg = lifted ? MeitouPanelHelpers.LiftedRowFill
            : active ? UiTokens.Rgba(40, 34, 28, 0.85f)
            : UiTokens.Rgba(24, 20, 18, 0.72f);
        var border = lifted ? MeitouPanelHelpers.LiftedRowRim(canvas.Tokens) : canvas.Tokens.PlateRimSoft;
        canvas.Renderer.Rect(rowR, bg, 3f * s, border, 1f);

        if (progress > 0.005f)
        {
            var fillR = new UiRect(rowR.X + 2f, rowR.Y + rowR.Height - 4f * s, (rowR.Width - 4f) * Math.Clamp(progress, 0f, 1f), 2.5f * s);
            canvas.Renderer.Rect(fillR, canvas.Tokens.Good, 1f * s);
        }

        var bodyHitR = new UiRect(rowR.X, rowR.Y, rowR.Width - 42f * s, rowR.Height);
        var (hov, pressed, _, _, _) = canvas.Input.Interact(KitMotion.Id(0x7460u, i), bodyHitR, silent: true);
        if (hov) _hoveredQueueIndex = i;
        _queueDrag.Hold(i, pressed && site is not null, canvas.Input.Pointer.Y, rowR.Y);

        float px = 12f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        string label = string.Format(CultureInfo.InvariantCulture, "{0}. {1}", _queueDrag.Slot(i) + 1, name);
        string fitted = canvas.Renderer.FitText(label, rowR.Width - 50f * s, px);
        canvas.Renderer.DrawText(fitted, rowR.X + 7f * s, ty, px, active ? canvas.Tokens.PaperLight : canvas.Tokens.Main);

        if (site is not null) DrawQueueRowButtons(canvas, player, site, craft, i, rowR, s);
    }

    /// <summary>
    /// Draws queue row <paramref name="i"/>'s raise-priority (not on the first row) and cancel buttons.
    /// </summary>
    static void DrawQueueRowButtons(KitCanvas canvas, PlayerInterface player, string site, CraftView craft, int i, UiRect rowR, float s)
    {
        float miniW = 18f * s, miniH = 19f * s;
        float my = rowR.Y + (rowR.Height - miniH) * 0.5f;
        if (i > 0)
        {
            var upR = new UiRect(rowR.X + rowR.Width - miniW * 2f - 5f * s, my, miniW, miniH);
            if (canvas.ForgedButton(KitMotion.Id(0x7470u, i), upR, "^", fontSize: 10f, uppercase: false))
            {
                player.Say(new MoveCraft(site, i, i - 1, craft.Queue.Select(q => q.Key).ToArray())
                {
                    Tick = player.Session.CommandTick,
                    ExpectedRevision = craft.QueueRevision,
                });
            }
        }

        var delR = new UiRect(rowR.X + rowR.Width - miniW - 3f * s, my, miniW, miniH);
        if (canvas.ForgedButton(KitMotion.Id(0x7480u, i), delR, "x", danger: true, fontSize: 10f, uppercase: false))
            player.Say(new CancelCraft(site, i) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Draws the Repeat Queue tickbox row.
    /// </summary>
    static void DrawRepeatRow(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft, UiRect repeatR, float s)
    {
        bool repeat = craft?.Repeat == true;
        float tickSz = 18f * s;
        var tickR = new UiRect(repeatR.X + 4f * s, repeatR.Y + (repeatR.Height - tickSz) * 0.5f, tickSz, tickSz);
        bool rowClick = site is not null && canvas.Input.Interact(KitMotion.Id(0x7490u), repeatR, focusable: true).Clicked;
        bool tickClick = site is not null && canvas.TickBox(KitMotion.Id(0x7491u), tickR, repeat);
        if ((rowClick || tickClick) && site is not null)
            player.Say(new RepeatCrafts(site, !repeat) { Tick = player.Session.CommandTick });

        float rpx = 12.5f * s;
        float rty = repeatR.Y + (repeatR.Height - canvas.Renderer.LineHeight(rpx)) * 0.5f;
        canvas.Renderer.DrawText(Loc.Tr("Repeat Queue"), tickR.X + tickSz + 8f * s, rty, rpx,
            site is null ? canvas.Tokens.Greyed : repeat ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
    }

    /// <summary>
    /// Draws the bottom two-pane worn-parchment Description card (Ingredients/Item info left, Costs/Smith/Stats right).
    /// </summary>
    void DrawDescriptionCard(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft,
        IReadOnlyList<CraftOptionView> options, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Description"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var cardR = new UiRect(r.X, r.Y + headH + 4f * s, r.Width, MathF.Max(40f, r.Height - headH - 4f * s));
        canvas.PaperCard(cardR, 5f, dropShadow: false);

        if (site is null)
        {
            canvas.DrawCenteredText(Loc.Tr("Select a crafting station to inspect recipes"), cardR, 12.5f * s, canvas.Tokens.Secondary with { W = 0.65f });
            return;
        }

        List<PlayerInterface.HudLine>? left = null;
        List<PlayerInterface.HudLine>? right = null;

        if (_hoveredQueueIndex >= 0 && craft is not null && _hoveredQueueIndex < craft.Queue.Count)
        {
            (left, right) = player.Production.BuildCraftQueueLines(site, craft, _hoveredQueueIndex, options);
        }
        else
        {
            string? key = _hoveredItemKey ?? player.Production.CraftFocus;
            if (key is not null && options.FirstOrDefault(o => o.Key == key && o.Listed) is { } opt)
                (left, right) = player.Production.BuildCraftOptionLines(site, opt);
        }

        if (left is null || right is null)
        {
            canvas.DrawCenteredText(Loc.Tr("Hover an item or queued craft to inspect its details"), cardR, 12.5f * s,
                canvas.Tokens.Secondary with { W = 0.65f });
            return;
        }

        float midX = cardR.X + cardR.Width * 0.48f;
        var leftR = new UiRect(cardR.X, cardR.Y, midX - cardR.X - 2f * s, cardR.Height);
        var rightR = new UiRect(midX + 2f * s, cardR.Y, cardR.X + cardR.Width - midX - 2f * s, cardR.Height);
        canvas.Renderer.Rect(new UiRect(midX, cardR.Y + 10f * s, 1f, cardR.Height - 20f * s), canvas.Tokens.Secondary with { W = 0.22f });

        MeitouPanelHelpers.DrawPaperHudLines(canvas, KitMotion.Id(0x74A0u), leftR, left, fontSize: 12f, rowHeight: 19.5f, s);
        MeitouPanelHelpers.DrawPaperHudLines(canvas, KitMotion.Id(0x74A1u), rightR, right, fontSize: 12f, rowHeight: 19.5f, s);
    }

    #endregion
}
