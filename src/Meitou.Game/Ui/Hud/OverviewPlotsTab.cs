using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Plots tab for the Meitou UI (<see cref="PlotsTab.Index"/>): shows all outposts, town houses, outpost plots, house leases, and inn
/// rentals owned or rented by the player's faction with summary KPI cards, live search, filter pills, a sortable master table, and a right-hand
/// inspector pane for remote management and ending leases (issue #3178).
/// </summary>
internal sealed class OverviewPlotsTab
{
    #region State

    /// <summary>
    /// Base widget id for Plots tab controls (disjoint from all other overview tabs).
    /// </summary>
    const uint BaseId = 0x8200u;

    /// <summary>
    /// Active filter mode (MP: 0 = All, 1 = Owned, 2 = Rented, 3 = Rented out, 4 = Fee ledger; SP: 0 = All, 1 = Outposts, 2 = Houses).
    /// </summary>
    int _filterMode;

    /// <summary>
    /// Live search query filtering property name, building type, town location, or landlord/tenant faction name.
    /// </summary>
    string _search = "";

    /// <summary>
    /// Selection key of the property shown in the right-hand detail pane (<see cref="PlotsTab.KeyOf"/>).
    /// </summary>
    string _selectedKey = "";

    /// <summary>
    /// Sortable columns of the properties table.
    /// </summary>
    enum PlotColumn
    {
        /// <summary>
        /// Property display name.
        /// </summary>
        Name,

        /// <summary>
        /// Property kind (Outpost, House, Plot, Inn).
        /// </summary>
        Type,

        /// <summary>
        /// Town or outpost location.
        /// </summary>
        Location,

        /// <summary>
        /// Ownership or lease status.
        /// </summary>
        Status,

        /// <summary>
        /// Daily rent (outgoing or incoming).
        /// </summary>
        Rent,
    }

    /// <summary>
    /// Column sort state for the properties table.
    /// </summary>
    readonly TableSort<PlotColumn> _sort = new();

    #endregion

    #region Drawing

    /// <summary>
    /// Fixed totals above the scrollable settlement history. A withheld fee stays alongside its gross sale.
    /// </summary>
    static void DrawLedger(KitCanvas canvas, WorldSnapshot snapshot, UiRect r, float s)
    {
        var rows = snapshot.PropertyLedger;
        float column = r.Width / 3;
        float x = r.X;
        foreach (var (label, cats) in PropertyReceipts.Totals(rows))
        {
            var colour = cats < 0 ? canvas.Tokens.BadBright : canvas.Tokens.Good;
            DrawStatCard(canvas, new UiRect(x, r.Y, column - 6f * s, 54f * s), label, PropertyReceipts.Amount(cats), colour, s);
            x += column;
        }

        float left = r.Width * 0.54f;
        float gap = 12f * s;
        var panel = new UiRect(r.X, r.Y + 64f * s, left, r.Height - 64f * s);
        DrawAssessment(canvas, new UpkeepEstimate(snapshot), panel, s);

        var history = panel with { X = r.X + left + gap, Width = r.Width - left - gap };
        DrawTransactions(canvas, snapshot, history, s);
    }

    /// <summary>
    /// Keep the rate and totals visible while scrolling the list of properties.
    /// </summary>
    static void DrawAssessment(KitCanvas canvas, UpkeepEstimate estimate, UiRect r, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, r, 4f);
        var row = new UiRect(r.X + 14 * s, r.Y + 8 * s, r.Width - 32 * s, 26 * s);
        canvas.KeyValueRow(row, Loc.Tr("Property upkeep"), estimate.DailyTotal, canvas.Tokens.BrassLight, 15f);
        row = row with { Y = row.Y + row.Height };
        string rule = estimate.Rule;
        canvas.KeyValueRow(row with { Height = 18 * s }, rule, "", fontSize: 11f, tooltip: rule);

        row = row with { Y = row.Y + 18 * s };
        string schedule = estimate.OutpostRule;
        canvas.KeyValueRow(row with { Height = 18 * s }, schedule, "", fontSize: 11f, tooltip: schedule);

        row = row with { Y = row.Y + row.Height + 10 * s };
        DrawAssessmentRow(canvas, row, Loc.Tr("Property"), Loc.Tr("Value or tier"), Loc.Tr("Est. daily upkeep"), 11f);
        canvas.Rule(row.X, row.Y + row.Height, row.Width, soft: true);

        float bottom = r.Y + r.Height - 44 * s;
        float top = row.Y + row.Height + 5 * s;
        DrawAssessments(canvas, estimate, row with { Y = top, Height = bottom - top }, s);

        canvas.Rule(row.X, bottom, row.Width, soft: true);
        string total = Loc.Tr("c.{1,num}", estimate.Total);
        DrawAssessmentRow(canvas, row with { Y = bottom + 6 * s }, Loc.Tr("Total"), total, estimate.DailyTotal, 13f);
    }

    /// <summary>
    /// Aligned columns shared by the headings, individual assessments and totals.
    /// </summary>
    static void DrawAssessmentRow(KitCanvas canvas, UiRect row, string label, string value, string cost, float size)
    {
        float split = row.Width * 0.66f;
        canvas.KeyValueRow(row with { Width = split }, label, value, fontSize: size);
        canvas.KeyValueRow(row with { X = row.X + split, Width = row.Width - split }, "", cost, canvas.Tokens.BrassLight, size);
    }

    /// <summary>
    /// Property names and locations alongside the assessment and daily share.
    /// </summary>
    static void DrawAssessments(KitCanvas canvas, UpkeepEstimate estimate, UiRect body, float s)
    {
        float height = 50 * s;
        float content = estimate.Properties.Length * height;
        var area = body with { Width = body.Width + 14 * s };
        ulong id = KitMotion.Id(BaseId + 0x401u);
        float offset = canvas.Input.Scroll(id, area, content, stepPx: height, viewHeight: body.Height, barPadY: 4f * s, barHitW: 14f * s);
        canvas.Renderer.PushClip(body);
        if (estimate.Properties.Length == 0) canvas.KeyValueRow(body with { Height = height }, Loc.Tr("No properties subject to upkeep"), "");

        for (int i = Math.Max(0, (int)(offset / height)); i < estimate.Properties.Length; i++)
        {
            float y = body.Y + i * height - offset;
            if (y >= body.Y + body.Height) break;

            var house = estimate.Properties[i];
            var line = body with { Y = y, Height = 23 * s };
            DrawAssessmentRow(canvas, line, house.Name, UpkeepEstimate.Basis(house), estimate.Daily(house), 12f);
            canvas.KeyValueRow(line with { Y = y + line.Height }, UpkeepEstimate.Location(house), "", fontSize: 11f);
            canvas.Rule(body.X, y + height - 2 * s, body.Width, soft: true);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(id, area, content, body.Height, insetRight: 4f, padY: 4f);
    }

    /// <summary>
    /// Actual payments and income scroll independently of current assessments.
    /// </summary>
    static void DrawTransactions(KitCanvas canvas, WorldSnapshot snapshot, UiRect r, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, r, 4f);
        var rows = snapshot.PropertyLedger;
        var title = new UiRect(r.X + 14 * s, r.Y + 8 * s, r.Width - 28 * s, 26 * s);
        canvas.KeyValueRow(title, Loc.Tr("Transactions"), "", fontSize: 15f);
        canvas.Rule(title.X, title.Y + title.Height + 5 * s, title.Width, soft: true);

        var body = new UiRect(title.X, r.Y + 48f * s, title.Width, MathF.Max(1, r.Height - 56f * s));
        if (rows.Count == 0) canvas.KeyValueRow(body with { Height = 32 * s }, Loc.Tr("No transactions yet"), "");

        float height = 50f * s;
        float content = rows.Count * height;
        ulong id = KitMotion.Id(BaseId + 0x400u);
        float offset = canvas.Input.Scroll(id, body, content, stepPx: height, viewHeight: body.Height, barPadY: 4f * s, barHitW: 14f * s);
        canvas.Renderer.PushClip(body);
        for (int i = Math.Max(0, (int)(offset / height)); i < rows.Count; i++)
        {
            float y = body.Y + i * height - offset;
            if (y >= body.Y + body.Height) break;

            DrawReceipt(canvas, new UiRect(body.X, y, body.Width - 16f * s, height), rows[i], s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(id, body, content, body.Height, insetRight: 4f, padY: 4f);
    }

    /// <summary>
    /// Time and property at left, gross amount and deductions at right.
    /// </summary>
    static void DrawReceipt(KitCanvas canvas, UiRect r, Data.Save.PropertyTransaction row, float s)
    {
        float mid = r.Width * 0.52f;
        float line = 22f * s;
        var colour = row.Amount < 0 ? canvas.Tokens.BadBright : canvas.Tokens.Good;
        canvas.KeyValueRow(new UiRect(r.X, r.Y, mid - 12f * s, line), PropertyReceipts.Time(row), "");
        canvas.KeyValueRow(new UiRect(r.X, r.Y + line, mid - 12f * s, line), row.Name, "", fontSize: 11f);
        canvas.KeyValueRow(new UiRect(r.X + mid, r.Y, r.Width - mid, line), PropertyReceipts.Label(row), PropertyReceipts.Amount(row.Amount), colour);
        if (row.Withheld <= 0) return;

        var fee = new UiRect(r.X + mid, r.Y + line, r.Width - mid, line);
        canvas.KeyValueRow(fee, PropertyReceipts.Charge(row), PropertyReceipts.Amount(-row.Withheld), canvas.Tokens.BadBright);
    }

    /// <summary>
    /// Draws the Plots tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var snapshot = player.Session.CurrentSnapshot;
        bool onServer = PlotsTab.ClansMode(player, snapshot);
        var all = snapshot.FactionProperties;
        var summary = PlotsTab.Summarize(snapshot);

        // Top summary KPI strip + search box.
        float stripH = 54f * s;
        if (!onServer && _filterMode > 2) _filterMode = 0;
        DrawSummaryStrip(canvas, new UiRect(r.X, r.Y, r.Width, stripH), summary, s, onServer);

        // Filter pills row + lease alerts.
        float filterY = r.Y + stripH + 10f * s;
        float filterH = 28f * s;
        DrawFilterBar(canvas, new UiRect(r.X, filterY, r.Width, filterH), summary, s, onServer);

        if (onServer && _filterMode == 4)
        {
            float top = filterY + filterH + 10f * s;
            DrawLedger(canvas, snapshot, new UiRect(r.X, top, r.Width, r.Y + r.Height - top), s);
            return;
        }

        var filtered = _sort.Sorted(CollectMatching(player, all, onServer), Compare);
        var selected = ResolveSelection(all, filtered);

        // Main two-column master-detail workspace.
        float bodyY = filterY + filterH + 10f * s;
        float bodyH = MathF.Max(80f, r.Y + r.Height - bodyY);
        float gap = 12f * s;
        float leftW = MathF.Round((r.Width - gap) * 0.59f);
        var leftR = new UiRect(r.X, bodyY, leftW, bodyH);
        var rightR = new UiRect(r.X + leftW + gap, bodyY, r.Width - leftW - gap, bodyH);

        DrawListPane(canvas, player, all.Count, filtered, selected, leftR, s, onServer);
        DrawDetailPane(canvas, player, snapshot, selected, summary.Raids, rightR, s, onServer);
    }

    /// <summary>
    /// Draws the property totals, Clans raid figures and the live search input.
    /// </summary>
    void DrawSummaryStrip(KitCanvas canvas, UiRect r, PlotsTab.Summary summary, float s, bool onServer)
    {
        float gap = 8f * s;
        float searchW = onServer && _filterMode == 4 ? 0 : MathF.Min(290f * s, r.Width * 0.27f);
        int count = onServer ? (summary.Raids.HasValue ? 6 : 4) : 3;
        float cardsW = r.Width - (searchW > 0 ? searchW + 2 * gap : 0);
        float cardW = MathF.Floor((cardsW - gap * (count - 1)) / count);
        int index = 0;
        UiRect NextCard() => new(r.X + (cardW + gap) * index++, r.Y, cardW, r.Height);

        DrawStatCard(canvas, NextCard(), Loc.Tr("Owned"), summary.OwnedCount.ToString(CultureInfo.InvariantCulture),
            summary.OwnedCount > 0 ? canvas.Tokens.PaperLight : canvas.Tokens.GreyedBright, s);

        if (onServer)
        {
            if (summary.Raids is { } raids)
            {
                DrawStatCard(canvas, NextCard(), Loc.Tr("Outposts"), raids.Count.ToString(CultureInfo.InvariantCulture),
                    raids.Count > 0 ? canvas.Tokens.PaperLight : canvas.Tokens.GreyedBright, s);

                var strength = NextCard();
                var ink = raids.Count > 0 ? canvas.Tokens.BrassLight : canvas.Tokens.GreyedBright;
                DrawStatCard(canvas, strength, PlotRaids.Label, raids.Range, ink, s);
                if (canvas.Input.Hovers(strength)) canvas.Input.SetTooltip(strength, raids.Hint);
            }

            DrawStatCard(canvas, NextCard(), Loc.Tr("Rented"), summary.RentedCount.ToString(CultureInfo.InvariantCulture),
                summary.RentedCount > 0 ? canvas.Tokens.BrassLight : canvas.Tokens.GreyedBright, s);

            DrawRentTotals(canvas, summary, NextCard(), NextCard(), s);
            if (_filterMode == 4) return;
        }
        else
        {
            DrawStatCard(canvas, NextCard(), Loc.Tr("Outposts"), summary.OutpostCount.ToString(CultureInfo.InvariantCulture),
                summary.OutpostCount > 0 ? canvas.Tokens.PaperLight : canvas.Tokens.GreyedBright, s);
            DrawStatCard(canvas, NextCard(), Loc.Tr("Houses"), summary.HouseCount.ToString(CultureInfo.InvariantCulture),
                summary.HouseCount > 0 ? canvas.Tokens.PaperLight : canvas.Tokens.GreyedBright, s);
        }

        var searchR = new UiRect(r.X + r.Width - searchW, r.Y + (r.Height - 30f * s) * 0.5f, searchW, 30f * s);
        string placeholder = onServer
            ? Loc.Tr("Search property, town, or faction...")
            : Loc.Tr("Search property or town...");
        _search = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(BaseId + 1u), KitMotion.Id(BaseId + 2u), searchR, _search,
            placeholder, s);
    }

    /// <summary>
    /// The daily rent and income cards, highlighting overdue payments.
    /// </summary>
    static void DrawRentTotals(KitCanvas canvas, PlotsTab.Summary summary, UiRect rent, UiRect income, float s)
    {
        string rentVal = summary.DailyRentOut > 0 ? Loc.Tr("c.{1,num}/d", summary.DailyRentOut) : "-";
        var rentCol = summary.OverdueCount > 0
            ? canvas.Tokens.BadBright
            : summary.DailyRentOut > 0 ? canvas.Tokens.PaperLight : canvas.Tokens.GreyedBright;
        DrawStatCard(canvas, rent, Loc.Tr("Rent / day"), rentVal, rentCol, s);

        string incVal = summary.DailyIncome > 0 ? Loc.Tr("+c.{1,num}/d", summary.DailyIncome) : "-";
        var incCol = summary.DailyIncome > 0 ? canvas.Tokens.Good : canvas.Tokens.GreyedBright;
        DrawStatCard(canvas, income, Loc.Tr("Income / day"), incVal, incCol, s);
    }

    /// <summary>
    /// Draws a single recessed summary stat card with uppercase brass caption and prominent value.
    /// </summary>
    static void DrawStatCard(KitCanvas canvas, UiRect r, string label, string value, Vector4 valueColour, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, r, 4f);
        float padX = 12f * s;
        float lblPx = 10f * s;
        float valPx = 17f * s;
        float lblY = r.Y + 8f * s;
        float valY = r.Y + r.Height - canvas.Renderer.LineHeight(valPx) - 8f * s;

        canvas.Renderer.DrawText(canvas.Renderer.FitText(label, r.Width - padX * 2f, lblPx, 0.7f * s, uppercase: true),
            r.X + padX, lblY, lblPx, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(value, r.Width - padX * 2f, valPx),
            r.X + padX, valY, valPx, valueColour);
    }

    /// <summary>
    /// Draws the filter pills and right-aligned lease alerts or helper note.
    /// </summary>
    void DrawFilterBar(KitCanvas canvas, UiRect r, PlotsTab.Summary summary, float s, bool onServer)
    {
        float gap = 6f * s;
        float x = r.X;
        int total = summary.OwnedCount + summary.RentedCount + summary.RentedOutCount;

        ReadOnlySpan<(int Mode, string Label, int Count, float MinW)> filters = onServer
            ?
            [
                (0, Loc.Tr("All"), total, 72f * s),
                (1, Loc.Tr("Owned"), summary.OwnedCount, 94f * s),
                (2, Loc.Tr("Rented"), summary.RentedCount, 96f * s),
                (3, Loc.Tr("Rented out"), summary.RentedOutCount, 114f * s),
                (4, Loc.Tr("Fee ledger"), 0, 94f * s),
            ]
            :
            [
                (0, Loc.Tr("All"), summary.OwnedCount, 72f * s),
                (1, Loc.Tr("Outposts"), summary.OutpostCount, 94f * s),
                (2, Loc.Tr("Houses"), summary.HouseCount, 94f * s),
            ];

        for (int i = 0; i < filters.Length; i++)
        {
            var (mode, label, count, minW) = filters[i];
            string text = count > 0
                ? label + " (" + count.ToString(CultureInfo.InvariantCulture) + ")"
                : label;
            float w = MathF.Max(minW, canvas.Renderer.MeasureText(text, 11f * s) + 20f * s);
            var btnR = new UiRect(x, r.Y, w, r.Height);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 10u, i), btnR, text, selected: _filterMode == mode, fontSize: 11f, uppercase: false))
                _filterMode = mode;

            x += w + gap;
        }

        if (onServer && _filterMode == 4) return;

        string statusText;
        Vector4 statusCol;
        if (!onServer)
        {
            statusText = Loc.Tr("Manage your owned properties from anywhere.");
            statusCol = canvas.Tokens.GreyedBright;
        }
        else if (summary.OverdueCount > 0)
        {
            statusText = Loc.Tr("{1,num} overdue", summary.OverdueCount);
            statusCol = canvas.Tokens.BadBright;
        }
        else if (summary.EndingCount > 0)
        {
            statusText = Loc.Tr("{1,num} ending", summary.EndingCount);
            statusCol = canvas.Tokens.BadBright;
        }
        else
        {
            statusText = summary.Raids?.Hint ?? Loc.Tr("Manage your owned and rented properties from anywhere.");
            statusCol = canvas.Tokens.GreyedBright;
        }

        float px = 11f * s;
        float textW = canvas.Renderer.MeasureText(statusText, px);
        float textX = r.X + r.Width - textW;
        if (textX > x + 10f * s)
        {
            float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
            canvas.Renderer.DrawText(statusText, textX, ty, px, statusCol);
        }
    }

    #endregion

    #region Master List Pane

    /// <summary>
    /// Column bounds for the sortable properties table.
    /// </summary>
    readonly record struct PlotColumns(float IconX, float IconSize, float NameX, float TypeX, float LocationX, float StatusX, float RentX,
        float RentW);

    /// <summary>
    /// Draws the left property list pane with sortable column headers, rich rows, and an informative empty state.
    /// </summary>
    void DrawListPane(KitCanvas canvas, PlayerInterface player, int totalCount, List<FactionPropertyEntry> rows, FactionPropertyEntry? selected,
        UiRect wellR, float s, bool onServer)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        float headerH = 26f * s;
        var headerR = new UiRect(wellR.X + pad, wellR.Y + 6f * s, wellR.Width - pad * 2f - 10f * s, headerH);
        var cols = ComputeColumns(headerR, s, onServer);
        DrawHeaders(canvas, headerR, cols, s, onServer);

        float ruleY = headerR.Y + headerH + 4f * s;
        canvas.Rule(wellR.X + pad, ruleY, wellR.Width - pad * 2f, soft: true);

        var area = new UiRect(wellR.X, ruleY + 4f * s, wellR.Width, MathF.Max(20f, wellR.Y + wellR.Height - (ruleY + 4f * s)));
        var innerR = new UiRect(area.X + pad, area.Y + 2f * s, area.Width - pad * 2f - 10f * s, MathF.Max(10f, area.Height - pad - 2f * s));

        if (rows.Count == 0)
        {
            DrawEmptyState(canvas, innerR, totalCount == 0, s, onServer);
            return;
        }

        float rowH = 52f * s;
        float rowGap = 4f * s;
        float contentH = rows.Count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(BaseId + 0x20u);
        float scroll = canvas.Input.Scroll(scrollId, area, contentH, stepPx: rowH * 2f, viewHeight: innerR.Height, barPadY: 5f * s,
            barHitW: 14f * s);
        string selectedKey = selected is not null ? PlotsTab.KeyOf(selected) : "";

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        for (int i = 0; i < rows.Count; i++)
        {
            var entry = rows[i];
            var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);
            y += rowH + rowGap;
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            string key = PlotsTab.KeyOf(entry);
            bool isSelected = key == selectedKey;
            if (DrawPropertyRow(canvas, player, entry, cols, rowR, i, (i & 1) == 1, isSelected, s, onServer))
                _selectedKey = key;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, area, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws clickable sortable column headers for the properties table.
    /// </summary>
    void DrawHeaders(KitCanvas canvas, UiRect r, PlotColumns cols, float s, bool onServer)
    {
        _sort.Header(canvas, KitMotion.Id(BaseId + 0x30u, 0), new UiRect(cols.NameX - 4f * s, r.Y, cols.TypeX - cols.NameX, r.Height),
            Loc.Tr("Property"), PlotColumn.Name, s);
        _sort.Header(canvas, KitMotion.Id(BaseId + 0x30u, 1), new UiRect(cols.TypeX - 4f * s, r.Y, cols.LocationX - cols.TypeX, r.Height),
            Loc.Tr("Type"), PlotColumn.Type, s);
        _sort.Header(canvas, KitMotion.Id(BaseId + 0x30u, 2), new UiRect(cols.LocationX - 4f * s, r.Y, cols.StatusX - cols.LocationX, r.Height),
            Loc.Tr("Location"), PlotColumn.Location, s);

        if (!onServer) return;

        _sort.Header(canvas, KitMotion.Id(BaseId + 0x30u, 3), new UiRect(cols.StatusX - 4f * s, r.Y, cols.RentX - cols.StatusX, r.Height),
            Loc.Tr("Status"), PlotColumn.Status, s);
        _sort.Header(canvas, KitMotion.Id(BaseId + 0x30u, 4), new UiRect(cols.RentX, r.Y, cols.RentW, r.Height),
            Loc.Tr("Rent"), PlotColumn.Rent, s);
    }

    /// <summary>
    /// Draws one selectable property row. Selection uses row fill, full border rim, and text brightness (never a left vertical accent bar).
    /// </summary>
    static bool DrawPropertyRow(KitCanvas canvas, PlayerInterface player, FactionPropertyEntry entry, PlotColumns cols, UiRect rowR, int index,
        bool alt, bool selected, float s, bool onServer)
    {
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(BaseId + 0x100u, index), rowR, focusable: true);

        var fill = selected
            ? UiTokens.Rgba(52, 42, 32, 0.94f)
            : hovered
                ? UiTokens.Rgba(44, 37, 30, 0.90f)
                : alt
                    ? UiTokens.Rgba(34, 29, 24, 0.78f)
                    : UiTokens.Rgba(26, 22, 19, 0.74f);
        var rim = selected
            ? canvas.Tokens.BrassLight with { W = 0.78f }
            : hovered
                ? canvas.Tokens.BrassLight with { W = 0.45f }
                : canvas.Tokens.PlateRimSoft;
        canvas.Renderer.Rect(rowR, fill, 3f * s, rim, 1f);

        // Icon slot on left.
        var iconR = new UiRect(cols.IconX, rowR.Y + (rowR.Height - cols.IconSize) * 0.5f, cols.IconSize, cols.IconSize);
        DrawPropertyIcon(canvas, player, entry, iconR, s);

        // Property name + subtitle.
        float nameW = MathF.Max(30f, cols.TypeX - cols.NameX - 8f * s);
        float titlePx = 12.5f * s;
        float subPx = 10.5f * s;
        float titleY = rowR.Y + 9f * s;
        float subY = titleY + canvas.Renderer.LineHeight(titlePx) + 2f * s;
        var titleCol = selected || hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(entry.Name, nameW, titlePx), cols.NameX, titleY, titlePx, titleCol);

        string subtitle = BuildRowSubtitle(player, entry, onServer);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(subtitle, nameW, subPx), cols.NameX, subY, subPx, canvas.Tokens.GreyedBright);

        // Type pill badge.
        float pillH = 20f * s;
        float pillY = rowR.Y + (rowR.Height - pillH) * 0.5f;
        var typeR = new UiRect(cols.TypeX, pillY, MathF.Max(42f * s, cols.LocationX - cols.TypeX - 8f * s), pillH);
        DrawPill(canvas, typeR, PlotsTab.ShortTypeLabel(entry.Kind), canvas.Tokens.BrassLight with { W = 0.85f },
            UiTokens.Rgba(24, 20, 17, 0.85f), canvas.Tokens.PlateRim, s);

        // Location text.
        float locPx = 11.5f * s;
        float locY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(locPx)) * 0.5f;
        string loc = entry.LocationName.Length > 0 ? entry.LocationName : "-";
        canvas.Renderer.DrawText(canvas.Renderer.FitText(loc, MathF.Max(20f, cols.StatusX - cols.LocationX - 8f * s), locPx),
            cols.LocationX, locY, locPx, canvas.Tokens.Main);

        if (!onServer) return clicked;

        // Status pill badge.
        var (statusLabel, tone) = PlotsTab.StatusBadge(entry);
        var (statusInk, statusFill, statusRim) = StatusPalette(canvas.Tokens, tone);
        var statusR = new UiRect(cols.StatusX, pillY, MathF.Max(56f * s, cols.RentX - cols.StatusX - 8f * s), pillH);
        DrawPill(canvas, statusR, statusLabel, statusInk, statusFill, statusRim, s);

        // Right-aligned daily rent.
        string rentText;
        Vector4 rentCol;
        if (entry.Role == FactionPropertyRole.Rented)
        {
            rentText = Loc.Tr("c.{1,num}/d", entry.RentPerDay);
            rentCol = entry.HoursToDue <= 0 ? canvas.Tokens.BadBright : canvas.Tokens.PaperLight;
        }
        else if (entry.Role == FactionPropertyRole.RentedOut)
        {
            rentText = Loc.Tr("+c.{1,num}/d", entry.RentPerDay);
            rentCol = canvas.Tokens.Good;
        }
        else if (entry.Kind == FactionPropertyKind.InnUnit && entry.IsListed)
        {
            rentText = Loc.Tr("c.{1,num}/d", entry.ListedPrice);
            rentCol = canvas.Tokens.BrassLight;
        }
        else
        {
            rentText = "-";
            rentCol = canvas.Tokens.GreyedBright with { W = 0.65f };
        }

        canvas.DrawRightText(rentText, new UiRect(cols.RentX, rowR.Y, cols.RentW, rowR.Height), 11.5f * s, rentCol);
        return clicked;
    }

    /// <summary>
    /// Draws a centered calm empty state when the player has no properties or when filters match none.
    /// </summary>
    static void DrawEmptyState(KitCanvas canvas, UiRect r, bool noPropertiesAtAll, float s, bool onServer)
    {
        float cardW = MathF.Min(420f * s, r.Width - 24f * s);
        float cardH = 124f * s;
        var cardR = new UiRect(r.X + (r.Width - cardW) * 0.5f, r.Y + MathF.Max(20f * s, (r.Height - cardH) * 0.42f), cardW, cardH);
        canvas.Renderer.Rect(cardR, UiTokens.Rgba(26, 22, 19, 0.72f), 5f * s, canvas.Tokens.PlateRimSoft, 1f);

        string title = noPropertiesAtAll ? Loc.Tr("No properties yet") : Loc.Tr("No matching properties");
        string hint = noPropertiesAtAll
            ? onServer
                ? Loc.Tr("Buy a town house, build an outpost, or rent a property from the Market tab or an inn to manage it here.")
                : Loc.Tr("Buy a town house or build an outpost to manage it here.")
            : Loc.Tr("No properties match your filter.");

        float titlePx = 14.5f * s;
        float hintPx = 11.5f * s;
        float titleY = cardR.Y + 26f * s;
        canvas.DrawCenteredText(title, new UiRect(cardR.X + 16f * s, titleY, cardR.Width - 32f * s, canvas.Renderer.LineHeight(titlePx)),
            titlePx, canvas.Tokens.BrassLight, 0.4f * s, uppercase: true);

        DrawWrappedCentered(canvas, hint, new UiRect(cardR.X + 24f * s, titleY + 28f * s, cardR.Width - 48f * s, 54f * s),
            hintPx, canvas.Tokens.GreyedBright, s);
    }

    #endregion

    #region Detail & Remote Actions Pane

    /// <summary>
    /// Draws the right-hand inspector and remote management pane for <paramref name="entry"/>.
    /// </summary>
    static void DrawDetailPane(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, FactionPropertyEntry? entry,
        PlotRaids? raids, UiRect wellR, float s, bool onServer)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);
        float pad = 12f * s;

        if (entry is null)
        {
            canvas.DrawCenteredText(Loc.Tr("Select a property to view details and manage it remotely."),
                new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f, wellR.Height - pad * 2f),
                12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        // Parchment header card with icon, name, subtitle, and status badge.
        float headH = 62f * s;
        var headR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f, headH);
        DrawDetailHeader(canvas, player, entry, headR, s, onServer);

        // Scrollable body holding Details, Lease, and Remote Actions.
        var bodyArea = new UiRect(wellR.X, headR.Y + headH + 10f * s, wellR.Width,
            MathF.Max(40f, wellR.Y + wellR.Height - (headR.Y + headH + 10f * s) - pad));
        var innerR = new UiRect(wellR.X + pad, bodyArea.Y, wellR.Width - pad * 2f - 6f * s, bodyArea.Height);

        float contentH = EstimateDetailHeight(player, snapshot, entry, s);
        ulong scrollId = KitMotion.Id(BaseId + 0x200u);
        float scroll = canvas.Input.Scroll(scrollId, bodyArea, contentH, stepPx: 32f * s, viewHeight: innerR.Height, barPadY: 4f * s,
            barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;

        y = DrawDetailsSection(canvas, entry, raids, snapshot, innerR.X, y, innerR.Width, s);

        if (entry.Role is FactionPropertyRole.Rented or FactionPropertyRole.RentedOut)
            y = DrawLeaseSection(canvas, player, entry, innerR.X, y + 8f * s, innerR.Width, s);

        DrawActionsSection(canvas, player, snapshot, entry, innerR.X, y + 10f * s, innerR.Width, s);

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, bodyArea, contentH, innerR.Height, insetRight: 4f, padY: 4f);
    }

    /// <summary>
    /// Draws the worn-parchment header card for the selected property.
    /// </summary>
    static void DrawDetailHeader(KitCanvas canvas, PlayerInterface player, FactionPropertyEntry entry, UiRect headR, float s, bool onServer)
    {
        canvas.PaperCard(headR, 4f, dropShadow: false);

        float pad = 10f * s;
        float iconSz = 42f * s;
        var iconR = new UiRect(headR.X + pad, headR.Y + (headR.Height - iconSz) * 0.5f, iconSz, iconSz);
        DrawPropertyIcon(canvas, player, entry, iconR, s, onPaper: true);

        float textRight = headR.X + headR.Width - pad;
        if (onServer)
        {
            var (statusLabel, tone) = PlotsTab.StatusBadge(entry);
            var (badgeInk, badgeFill, badgeRim) = StatusPaletteOnPaper(canvas.Tokens, tone);
            float badgeW = MathF.Max(68f * s, canvas.Renderer.MeasureText(statusLabel, 10f * s, 0.5f * s, uppercase: true) + 18f * s);
            float badgeH = 22f * s;
            var badgeR = new UiRect(headR.X + headR.Width - pad - badgeW, headR.Y + (headR.Height - badgeH) * 0.5f, badgeW, badgeH);
            DrawPill(canvas, badgeR, statusLabel, badgeInk, badgeFill, badgeRim, s, uppercase: true);
            textRight = badgeR.X - 8f * s;
        }

        float textX = iconR.X + iconSz + 10f * s;
        float textW = MathF.Max(40f, textRight - textX);
        float titlePx = 15.5f * s;
        float subPx = 11f * s;
        float titleY = headR.Y + 11f * s;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(entry.Name, textW, titlePx), textX, titleY, titlePx, canvas.Tokens.Secondary);

        string sub = entry.LocationName.Length > 0 && entry.Kind != FactionPropertyKind.Outpost
            ? PlotsTab.TypeLabel(entry.Kind) + " · " + entry.LocationName
            : PlotsTab.TypeLabel(entry.Kind);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(sub, textW, subPx), textX, titleY + canvas.Renderer.LineHeight(titlePx) + 3f * s,
            subPx, canvas.Tokens.Title);
    }

    /// <summary>
    /// Draws the DETAILS key-value section and returns the Y below it.
    /// </summary>
    static float DrawDetailsSection(KitCanvas canvas, FactionPropertyEntry entry, PlotRaids? raids, WorldSnapshot snapshot,
        float x, float y, float w, float s)
    {
        float headH = 18f * s;
        float rowH = 21f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Details"), new UiRect(x, y, w, headH), s);
        y += headH + 4f * s;

        canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Type"), PlotsTab.TypeLabel(entry.Kind), fontSize: 12f);
        y += rowH;

        if (!string.Equals(entry.TypeName, entry.Name, StringComparison.OrdinalIgnoreCase) && entry.Kind != FactionPropertyKind.Outpost)
        {
            canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Building type"), entry.TypeName, fontSize: 12f);
            y += rowH;
        }

        if (entry.LocationName.Length > 0)
        {
            canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Location"), entry.LocationName, fontSize: 12f);
            y += rowH;
        }

        if (PlotsTab.HasPosition(entry))
        {
            canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Coordinates"), PlotsTab.FormatCoords(entry.Position),
                canvas.Tokens.GreyedBright, fontSize: 11.5f);
            y += rowH;
        }

        var condCol = entry.Destroyed ? canvas.Tokens.BadBright : entry.Complete ? canvas.Tokens.Good : canvas.Tokens.BrassLight;
        canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Condition"), PlotsTab.ConditionLabel(entry), condCol, fontSize: 12f);
        y += rowH;

        if (entry.Kind == FactionPropertyKind.Outpost)
            y = DrawOutpostDetails(canvas, entry, raids, snapshot, new UiRect(x, y, w, rowH));

        return DrawPropertyTerms(canvas, entry, x, y, w, rowH);
    }

    /// <summary>
    /// Shows the selected outpost's own raid strength even when the summary spans several tiers.
    /// </summary>
    static float DrawOutpostDetails(KitCanvas canvas, FactionPropertyEntry entry, PlotRaids? raids, WorldSnapshot snapshot, UiRect row)
    {
        canvas.KeyValueRow(row, Loc.Tr("Status"), Loc.Tr("Tier {1}", entry.TownLevel), canvas.Tokens.BrassLight, fontSize: 12f);
        row = row with { Y = row.Y + row.Height };

        if (raids is { } clan)
        {
            canvas.KeyValueRow(row, PlotRaids.Label, clan.AtTier(entry.TownLevel), canvas.Tokens.BrassLight, fontSize: 12f);
            if (canvas.Input.Hovers(row)) canvas.Input.SetTooltip(row, clan.Hint);

            row = row with { Y = row.Y + row.Height };
        }

        if (snapshot.Rules.OutpostUpkeep is not null)
        {
            canvas.KeyValueRow(row, Loc.Tr("Est. daily upkeep"), Loc.Tr("c.{1,num}", UpkeepEstimate.OutpostDaily(snapshot, entry)), fontSize: 12f);
            row = row with { Y = row.Y + row.Height };
        }

        string power = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", (int)entry.PowerGenerated, (int)entry.PowerDemand);
        var powCol = entry.PowerDemand > entry.PowerGenerated ? canvas.Tokens.BadBright : canvas.Tokens.Good;
        canvas.KeyValueRow(row, Loc.Tr("Power"), power, powCol, fontSize: 12f);

        return row.Y + row.Height;
    }

    /// <summary>
    /// Property contents, listing, daily finances and reclaim notice.
    /// </summary>
    static float DrawPropertyTerms(KitCanvas canvas, FactionPropertyEntry entry, float x, float y, float w, float rowH)
    {
        if (entry.SubCount > 0)
        {
            string subLabel = entry.Kind switch
            {
                FactionPropertyKind.Outpost => Loc.Tr("Sub-buildings"),
                FactionPropertyKind.InnUnit => Loc.Tr("Linked chests"),
                _ => Loc.Tr("Furniture"),
            };
            canvas.KeyValueRow(new UiRect(x, y, w, rowH), subLabel, entry.SubCount.ToString(CultureInfo.InvariantCulture), fontSize: 12f);
            y += rowH;
        }

        if (entry.Role == FactionPropertyRole.Owned && entry.IsListed)
        {
            string listKind = entry.ListedForRent ? Loc.Tr("For rent") : Loc.Tr("For sale");
            string listPrice = entry.ListedForRent ? Loc.Tr("c.{1,num} a day", entry.ListedPrice) : Loc.Tr("c.{1,num}", entry.ListedPrice);
            canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Market listing"), listKind + " · " + listPrice,
                canvas.Tokens.BrassLight, fontSize: 12f);
            y += rowH;
        }

        foreach (var (label, value) in PlotsTab.FinanceRows(entry))
        {
            canvas.KeyValueRow(new UiRect(x, y, w, rowH), label, value, fontSize: 12f);
            y += rowH;
        }

        if (entry.ReclaimHoursLeft >= 0)
        {
            int left = (int)Math.Ceiling(entry.ReclaimHoursLeft);
            canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Reclaim notice"), Loc.Tr("Reclaimed in {1,num} h", left),
                canvas.Tokens.BadBright, fontSize: 12f);
            y += rowH;
        }

        return y;
    }

    /// <summary>
    /// Draws the LEASE key-value section for rented or rented-out properties and returns the Y below it.
    /// </summary>
    static float DrawLeaseSection(KitCanvas canvas, PlayerInterface player, FactionPropertyEntry entry, float x, float y, float w, float s)
    {
        float headH = 18f * s;
        float rowH = 21f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Lease"), new UiRect(x, y, w, headH), s);
        y += headH + 4f * s;

        bool isTenant = entry.Role == FactionPropertyRole.Rented;
        string partyLabel = isTenant ? Loc.Tr("Rented from") : Loc.Tr("Rented to");
        string partyName = player.ShownFactionName(entry.OtherFaction) ?? "";
        canvas.KeyValueRow(new UiRect(x, y, w, rowH), partyLabel, partyName, canvas.Tokens.PaperLight, fontSize: 12f);
        y += rowH;

        var rentCol = isTenant ? canvas.Tokens.PaperLight : canvas.Tokens.Good;
        canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Rent per day"), Loc.Tr("c.{1,num} a day", entry.RentPerDay), rentCol, fontSize: 12f);
        y += rowH;

        canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Billing"), Loc.Tr("Auto-renews daily"), canvas.Tokens.GreyedBright, fontSize: 11.5f);
        y += rowH;

        if (entry.EndsIn >= 0)
        {
            int left = (int)Math.Ceiling(entry.EndsIn);
            canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Ending in"), Loc.Tr("{1,num} h", left), canvas.Tokens.BadBright, fontSize: 12f);
            y += rowH;
        }
        else if (entry.HoursToDue <= 0)
        {
            canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Next rent due"), Loc.Tr("Overdue (grace period)"),
                canvas.Tokens.BadBright, fontSize: 12f);
            y += rowH;
        }
        else
        {
            int hours = (int)Math.Ceiling(entry.HoursToDue);
            canvas.KeyValueRow(new UiRect(x, y, w, rowH), Loc.Tr("Due in"), Loc.Tr("{1,num} h", hours), canvas.Tokens.Main, fontSize: 12f);
            y += rowH;
        }

        return y;
    }

    /// <summary>
    /// Draws the remote management CONTROLS and action buttons (access, visibility, rename, show, map, market listing, and End renting / End lease).
    /// </summary>
    static void DrawActionsSection(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, FactionPropertyEntry entry,
        float x, float y, float w, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Actions"), new UiRect(x, y, w, headH), s);
        y += headH + 8f * s;

        // Remote privacy / access control.
        if (entry.CanManageAccess)
        {
            if (entry.Kind == FactionPropertyKind.Outpost)
            {
                float tickRowH = 24f * s;
                float tickW = 22f * s, tickH = 21f * s;
                canvas.Renderer.DrawText(Loc.Tr("Open to public"), x, y + (tickRowH - canvas.Renderer.LineHeight(12f * s)) * 0.5f,
                    12f * s, canvas.Tokens.Main);
                if (canvas.TickBox(KitMotion.Id(BaseId + 0x300u), new UiRect(x + w - tickW, y + 1f * s, tickW, tickH), entry.Public))
                    PlotsTab.ToggleOutpostPublic(player, entry);
                y += tickRowH + 8f * s;
            }
            else if (PlotsTab.ClansMode(player, snapshot))
            {
                float ddRowH = 26f * s;
                float ddW = 132f * s;
                canvas.Renderer.DrawText(Loc.Tr("Access"), x, y + (ddRowH - canvas.Renderer.LineHeight(12f * s)) * 0.5f,
                    12f * s, canvas.Tokens.Main);
                canvas.Dropdown(KitMotion.Id(BaseId + 0x301u), new UiRect(x + w - ddW, y, ddW, ddRowH),
                    BuildingSelection.AccessTierOptions(), (int)entry.EntryAccess,
                    picked => PlotsTab.SetAccess(player, entry, (AccessTier)picked), fontSize: 11f);
                y += ddRowH + 8f * s;
            }
            else
            {
                float tickRowH = 24f * s;
                float tickW = 22f * s, tickH = 21f * s;
                bool isPublic = entry.EntryAccess == AccessTier.Public;
                canvas.Renderer.DrawText(Loc.Tr("Open to public"), x, y + (tickRowH - canvas.Renderer.LineHeight(12f * s)) * 0.5f,
                    12f * s, canvas.Tokens.Main);
                if (canvas.TickBox(KitMotion.Id(BaseId + 0x301u), new UiRect(x + w - tickW, y + 1f * s, tickW, tickH), isPublic))
                    PlotsTab.SetAccess(player, entry, isPublic ? AccessTier.Private : AccessTier.Public);
                y += tickRowH + 8f * s;
            }
        }

        // Multiplayer outpost settings.

        if (PlotsTab.ShowOutpostTradeVis(player, snapshot, entry))
        {
            float ddRowH = 26f * s;
            float ddW = 132f * s;
            int selected = entry.TradeVisibility switch
            {
                OutpostTradeVisibility.Private => 0,
                OutpostTradeVisibility.AlliesOnly => 1,
                OutpostTradeVisibility.Coalition => 2,
                _ => 3,
            };
            canvas.Renderer.DrawText(Loc.Tr("Market visibility"), x, y + (ddRowH - canvas.Renderer.LineHeight(12f * s)) * 0.5f,
                12f * s, canvas.Tokens.Main);
            canvas.Dropdown(KitMotion.Id(BaseId + 0x302u), new UiRect(x + w - ddW, y, ddW, ddRowH),
                BuildingSelection.AccessTierOptions(), selected, picked =>
                {
                    var next = picked switch
                    {
                        0 => OutpostTradeVisibility.Private,
                        1 => OutpostTradeVisibility.AlliesOnly,
                        2 => OutpostTradeVisibility.Coalition,
                        _ => OutpostTradeVisibility.Everyone,
                    };
                    PlotsTab.SetTradeVisibility(player, entry, next);
                }, fontSize: 11f);
            y += ddRowH + 8f * s;
        }

        if (PlotsTab.ShowOutpostAllyBuild(player, snapshot, entry))
        {
            float ddRowH = 26f * s;
            float ddW = 132f * s;
            int selected = entry.AllyBuildAccess switch
            {
                OutpostBuildAccess.Ally => 1,
                OutpostBuildAccess.Coalition => 2,
                _ => 0,
            };
            string[] options = [Loc.Tr("Off"), Loc.Tr("Ally"), Loc.Tr("Coalition")];
            canvas.Renderer.DrawText(Loc.Tr("Ally building"), x, y + (ddRowH - canvas.Renderer.LineHeight(12f * s)) * 0.5f,
                12f * s, canvas.Tokens.Main);
            canvas.Dropdown(KitMotion.Id(BaseId + 0x303u), new UiRect(x + w - ddW, y, ddW, ddRowH), options, selected, picked =>
            {
                var next = picked switch
                {
                    1 => OutpostBuildAccess.Ally,
                    2 => OutpostBuildAccess.Coalition,
                    _ => OutpostBuildAccess.Off,
                };
                PlotsTab.SetAllyBuildAccess(player, entry, next);
            }, fontSize: 11f, tooltip: OutpostDock.AllyBuildTip);
            y += ddRowH + 8f * s;
        }

        // Primary navigation & rename button row.
        float btnH = 28f * s;
        float btnGap = 6f * s;
        bool hasPos = PlotsTab.HasPosition(entry);
        bool inRange = hasPos && player.Session.Camera.InRange(entry.Position);
        int navCount = (entry.CanRename ? 1 : 0) + (hasPos ? 2 : 0);
        if (navCount > 0)
        {
            float bw = MathF.Floor((w - btnGap * (navCount - 1)) / navCount);
            float bx = x;
            if (entry.CanRename)
            {
                if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x310u), new UiRect(bx, y, bw, btnH), Loc.Tr("Rename"),
                    fontSize: 11f, uppercase: false))
                    PlotsTab.AskRename(player, entry);
                bx += bw + btnGap;
            }

            if (hasPos)
            {
                var showR = new UiRect(bx, y, bw, btnH);
                string showTip = inRange
                    ? Loc.Tr("Fly the camera to {1} and select it.", entry.Name)
                    : Loc.Tr("Out of camera range.");
                if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x311u), showR, Loc.Tr("Show"), disabled: !inRange,
                    fontSize: 11f, uppercase: false, tooltip: showTip))
                    PlotsTab.FocusCamera(player, entry);
                if (!inRange && canvas.Input.PointerIn(showR))
                {
                    canvas.Input.HoveredTooltip = showTip;
                    canvas.Input.HoveredRect = showR;
                }

                bx += bw + btnGap;

                string focusName = entry.LocationName.Length > 0 ? entry.LocationName : entry.Name;
                if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x312u), new UiRect(bx, y, w - (bx - x), btnH), Loc.Tr("Map"),
                    fontSize: 11f, uppercase: false, tooltip: Loc.Tr("Center the Map on {1}.", focusName)))
                    PlotsTab.FocusMap(player, entry);
            }

            y += btnH + 8f * s;
        }

        // Market listing buttons (MP only, own unleased houses/plots).
        if (PlotsTab.CanShowMarketActions(snapshot, entry))
        {
            if (entry.IsListed)
            {
                if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x320u), new UiRect(x, y, w, btnH), Loc.Tr("Unlist"),
                    danger: true, fontSize: 11f, uppercase: false))
                    PlotsTab.Unlist(player, entry);
                y += btnH + 8f * s;
            }
            else
            {
                bool canSell = ClanSection.LeadsFaction(snapshot);
                bool canRent = snapshot.Rules.Landlords;
                int marketCount = (canSell ? 1 : 0) + (canRent ? 1 : 0);
                if (marketCount > 0)
                {
                    float bw = MathF.Floor((w - btnGap * (marketCount - 1)) / marketCount);
                    float bx = x;
                    if (canSell)
                    {
                        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x321u), new UiRect(bx, y, bw, btnH), Loc.Tr("Sell"),
                            fontSize: 11f, uppercase: false))
                            PlotsTab.AskSell(player, entry);
                        bx += bw + btnGap;
                    }

                    if (canRent)
                    {
                        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x322u), new UiRect(bx, y, w - (bx - x), btnH), Loc.Tr("Rent out"),
                            fontSize: 11f, uppercase: false))
                            PlotsTab.AskRentOut(player, entry);
                    }

                    y += btnH + 8f * s;
                }
            }
        }

        if (PlotsTab.CanReturn(snapshot, entry))
        {
            var returnBox = new UiRect(x, y, w, btnH);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x323u), returnBox, PlotsTab.ReturnLabel(entry),
                danger: true, fontSize: 11f, uppercase: false))
                PlotsTab.ConfirmReturn(player, entry);

            y += btnH + 8f * s;
        }

        // End renting / End lease action (clearly separated danger zone).
        if (PlotsTab.CanEndLease(entry))
        {
            canvas.Rule(x, y + 2f * s, w, soft: true);
            y += 12f * s;

            bool isTenant = entry.Role == FactionPropertyRole.Rented;
            string endLabel = isTenant ? Loc.Tr("End renting") : Loc.Tr("End lease");
            string endTip = isTenant
                ? Loc.Tr("Hand the house back to its landlord now, with what is in it. Rent already paid is not refunded.")
                : Loc.Tr("Give the tenant notice: the house comes back after {1,num} hours and the unused part of the day's rent is refunded.",
                    entry.NoticeHours);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x330u), new UiRect(x, y, w, 32f * s), endLabel,
                danger: true, fontSize: 12f, uppercase: true, tooltip: endTip))
                PlotsTab.ConfirmEndRent(player, entry);
        }
        else if (entry.Role == FactionPropertyRole.RentedOut && entry.EndsIn >= 0)
        {
            canvas.Rule(x, y + 2f * s, w, soft: true);
            y += 12f * s;

            var noteR = new UiRect(x, y, w, 32f * s);
            canvas.Renderer.Rect(noteR, canvas.Tokens.BadBright with { W = 0.14f }, 3f * s, canvas.Tokens.BadBright with { W = 0.45f }, 1f);
            int left = (int)Math.Ceiling(entry.EndsIn);
            canvas.DrawCenteredText(Loc.Tr("Ending in {1,num} h on your notice.", left), noteR, 11f * s, canvas.Tokens.BadBright);
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Computes proportional column bounds inside <paramref name="r"/>.
    /// </summary>
    static PlotColumns ComputeColumns(UiRect r, float s, bool onServer)
    {
        float iconX = r.X + 8f * s;
        float iconSize = 34f * s;
        float nameX = iconX + iconSize + 10f * s;

        if (!onServer)
        {
            float rightEdge = r.X + r.Width;
            float spLocW = MathF.Max(110f * s, (rightEdge - nameX) * 0.34f);
            float spLocX = rightEdge - spLocW - 8f * s;
            float spTypeW = 76f * s;
            float spTypeX = spLocX - spTypeW - 10f * s;
            return new PlotColumns(iconX, iconSize, nameX, spTypeX, spLocX, rightEdge, rightEdge, 0f);
        }

        float rentW = 86f * s;
        float rentX = r.X + r.Width - rentW - 8f * s;
        float statusW = 92f * s;
        float statusX = rentX - statusW - 8f * s;
        float locW = MathF.Max(82f * s, (statusX - nameX) * 0.30f);
        float locX = statusX - locW - 8f * s;
        float typeW = 70f * s;
        float typeX = locX - typeW - 8f * s;
        return new PlotColumns(iconX, iconSize, nameX, typeX, locX, statusX, rentX, rentW);
    }

    /// <summary>
    /// Filters properties by the active pill mode and live search text.
    /// </summary>
    List<FactionPropertyEntry> CollectMatching(PlayerInterface player, IReadOnlyList<FactionPropertyEntry> all, bool onServer)
    {
        string needle = _search.Trim();
        var result = new List<FactionPropertyEntry>(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            var entry = all[i];
            string other = onServer && entry.OtherFaction >= 0 ? player.ShownFactionName(entry.OtherFaction) ?? "" : "";
            if (PlotsTab.MatchesFilter(entry, _filterMode, needle, other, onServer)) result.Add(entry);
        }

        return result;
    }

    /// <summary>
    /// Keeps the selected property synchronized with the filtered list (falling back to the first visible row).
    /// </summary>
    FactionPropertyEntry? ResolveSelection(IReadOnlyList<FactionPropertyEntry> all, List<FactionPropertyEntry> filtered)
    {
        if (PlotsTab.FindByKey(filtered, _selectedKey) is { } match) return match;
        if (filtered.Count > 0)
        {
            _selectedKey = PlotsTab.KeyOf(filtered[0]);
            return filtered[0];
        }

        if (all.Count == 0) _selectedKey = "";
        return null;
    }

    /// <summary>
    /// Builds a concise secondary line for a property row.
    /// </summary>
    static string BuildRowSubtitle(PlayerInterface player, FactionPropertyEntry entry, bool clans)
    {
        if (entry.Role == FactionPropertyRole.Rented && entry.OtherFaction >= 0)
            return Loc.Tr("Rented from {1}:", player.ShownFactionName(entry.OtherFaction) ?? "").TrimEnd(':');

        if (entry.Role == FactionPropertyRole.RentedOut && entry.OtherFaction >= 0)
            return Loc.Tr("Rented to {1}:", player.ShownFactionName(entry.OtherFaction) ?? "").TrimEnd(':');

        if (entry.Kind == FactionPropertyKind.Outpost)
            return Loc.Tr("Tier {1}", entry.TownLevel) + " · " + (entry.Public ? Loc.Tr("Public") : Loc.Tr("Private"));

        if (entry.IsListed)
            return entry.ListedForRent
                ? Loc.Tr("For rent") + " · " + Loc.Tr("c.{1,num} a day", entry.ListedPrice)
                : Loc.Tr("For sale") + " · " + Loc.Tr("c.{1,num}", entry.ListedPrice);

        if (entry.CanManageAccess)
        {
            string access = clans
                ? BuildingSelection.AccessTierLabel(entry.EntryAccess)
                : entry.EntryAccess == AccessTier.Public ? Loc.Tr("Public") : Loc.Tr("Private");
            return entry.TypeName + " · " + access;
        }

        return entry.TypeName;
    }

    /// <summary>
    /// Draws a building icon or a crisp framed monogram fallback for outposts and unknown records.
    /// </summary>
    static void DrawPropertyIcon(KitCanvas canvas, PlayerInterface player, FactionPropertyEntry entry, UiRect box, float s, bool onPaper = false)
    {
        var wellFill = onPaper ? canvas.Tokens.Secondary with { W = 0.16f } : canvas.Tokens.WellFill;
        var wellRim = onPaper ? canvas.Tokens.Secondary with { W = 0.35f } : canvas.Tokens.PlateRim;
        canvas.Renderer.Rect(box, wellFill, 3f * s, wellRim, 1f);

        var inner = new UiRect(box.X + 2f * s, box.Y + 2f * s, MathF.Max(1f, box.Width - 4f * s), MathF.Max(1f, box.Height - 4f * s));
        if (!string.IsNullOrEmpty(entry.BuildingRecord) && MeitouPanelHelpers.TryDrawBuildingIcon(canvas, player, entry.BuildingRecord, inner,
            radius: 2f * s))
            return;

        string glyph = entry.Kind switch
        {
            FactionPropertyKind.Outpost => "O",
            FactionPropertyKind.OutpostPlot => "P",
            FactionPropertyKind.InnUnit => "I",
            _ => "H",
        };
        var ink = onPaper ? canvas.Tokens.Secondary : canvas.Tokens.BrassLight;
        canvas.DrawCenteredText(glyph, box, MathF.Max(12f * s, box.Height * 0.42f), ink, uppercase: true);
    }

    /// <summary>
    /// Draws a compact rounded pill badge with fitted centered text.
    /// </summary>
    static void DrawPill(KitCanvas canvas, UiRect r, string text, Vector4 ink, Vector4 fill, Vector4 rim, float s, bool uppercase = false)
    {
        canvas.Renderer.Rect(r, fill, 3f * s, rim, 1f);
        float px = 10f * s;
        float track = uppercase ? 0.45f * s : 0f;
        string fitted = canvas.Renderer.FitText(text, MathF.Max(10f, r.Width - 8f * s), px, track, uppercase);
        canvas.DrawCenteredText(fitted, r, px, ink, track, uppercase);
    }

    /// <summary>
    /// Resolves badge colours on dark plates.
    /// </summary>
    static (Vector4 Ink, Vector4 Fill, Vector4 Rim) StatusPalette(UiTokens tokens, PlotsTab.StatusTone tone) => tone switch
    {
        PlotsTab.StatusTone.Bad => (tokens.BadBright, tokens.BadBright with { W = 0.14f }, tokens.BadBright with { W = 0.50f }),
        PlotsTab.StatusTone.Good => (tokens.Good, tokens.Good with { W = 0.14f }, tokens.Good with { W = 0.50f }),
        PlotsTab.StatusTone.Brass => (tokens.BrassLight, tokens.Brass with { W = 0.28f }, tokens.BrassLight with { W = 0.55f }),
        _ => (tokens.Main, UiTokens.Rgba(28, 24, 21, 0.85f), tokens.PlateRim),
    };

    /// <summary>
    /// Resolves badge colours on worn parchment headers.
    /// </summary>
    static (Vector4 Ink, Vector4 Fill, Vector4 Rim) StatusPaletteOnPaper(UiTokens tokens, PlotsTab.StatusTone tone) => tone switch
    {
        PlotsTab.StatusTone.Bad => (tokens.Bad, tokens.Bad with { W = 0.14f }, tokens.Bad with { W = 0.45f }),
        PlotsTab.StatusTone.Good => (tokens.GoodOnPaper, tokens.GoodOnPaper with { W = 0.14f }, tokens.GoodOnPaper with { W = 0.45f }),
        PlotsTab.StatusTone.Brass => (tokens.Title, tokens.Secondary with { W = 0.12f }, tokens.Title with { W = 0.40f }),
        _ => (tokens.Secondary, tokens.Secondary with { W = 0.10f }, tokens.Secondary with { W = 0.35f }),
    };

    /// <summary>
    /// Draws a short message wrapped across up to 3 centered lines.
    /// </summary>
    static void DrawWrappedCentered(KitCanvas canvas, string text, UiRect r, float px, Vector4 colour, float s)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return;

        var lines = new List<string>(3);
        string current = words[0];
        for (int i = 1; i < words.Length; i++)
        {
            string candidate = current + " " + words[i];
            if (canvas.Renderer.MeasureText(candidate, px) <= r.Width)
            {
                current = candidate;
            }
            else
            {
                lines.Add(current);
                current = words[i];
            }
        }

        lines.Add(current);
        float lh = canvas.Renderer.LineHeight(px) + 2f * s;
        float y = r.Y;
        for (int i = 0; i < lines.Count && y + lh <= r.Y + r.Height + lh; i++)
        {
            canvas.DrawCenteredText(lines[i], new UiRect(r.X, y, r.Width, lh), px, colour);
            y += lh;
        }
    }

    /// <summary>
    /// Estimates the height of the right-hand scrollable detail pane.
    /// </summary>
    static float EstimateDetailHeight(PlayerInterface player, WorldSnapshot snapshot, FactionPropertyEntry entry, float s)
    {
        float h = 210f * s;
        if (entry.Kind == FactionPropertyKind.Outpost && snapshot.Rules.RaidScaling.HasValue) h += 21f * s;
        if (entry.Kind == FactionPropertyKind.Outpost && snapshot.Rules.OutpostUpkeep is not null) h += 21f * s;
        if (entry.Finances is not null) h += PlotsTab.FinanceRows(entry).Count() * 21f * s;
        if (entry.Role is FactionPropertyRole.Rented or FactionPropertyRole.RentedOut) h += 115f * s;
        if (entry.CanManageAccess) h += 36f * s;
        if (PlotsTab.ShowOutpostTradeVis(player, snapshot, entry)) h += 36f * s;
        if (PlotsTab.ShowOutpostAllyBuild(player, snapshot, entry)) h += 36f * s;
        if (PlotsTab.CanShowMarketActions(snapshot, entry)) h += 40f * s;
        if (PlotsTab.CanReturn(snapshot, entry)) h += 40f * s;
        if (PlotsTab.CanEndLease(entry) || (entry.Role == FactionPropertyRole.RentedOut && entry.EndsIn >= 0)) h += 52f * s;
        return h + 56f * s;
    }

    /// <summary>
    /// Column sort comparison (ascending).
    /// </summary>
    static Comparison<FactionPropertyEntry> Compare(PlotColumn column) => column switch
    {
        PlotColumn.Type => (a, b) => a.Kind.CompareTo(b.Kind),
        PlotColumn.Location => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.LocationName, b.LocationName),
        PlotColumn.Status => (a, b) => a.Role.CompareTo(b.Role),
        PlotColumn.Rent => (a, b) => EffectiveRent(a).CompareTo(EffectiveRent(b)),
        _ => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name),
    };

    /// <summary>
    /// Signed daily rent for sorting: outgoing rents negative, incoming positive, unrented 0.
    /// </summary>
    static long EffectiveRent(FactionPropertyEntry entry) => entry.Role switch
    {
        FactionPropertyRole.Rented => -entry.RentPerDay,
        FactionPropertyRole.RentedOut => entry.RentPerDay,
        _ => 0,
    };

    #endregion
}
