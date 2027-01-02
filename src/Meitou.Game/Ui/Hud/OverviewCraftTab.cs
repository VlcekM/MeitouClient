using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Crafting overview with station and recipe lists, the bill queue, and item descriptions.
/// </summary>
internal sealed class OverviewCraftTab
{
    #region Fields

    /// <summary>
    /// The grouped queue renderer owns its drag gesture and per-frame hover state.
    /// </summary>
    readonly OverviewCraftQueue _queue = new();

    readonly CraftBillDetails _details = new();
    (string Recipe, CraftBillSettings Settings)? _clipboard;

    /// <summary>
    /// The live recipe search text.
    /// </summary>
    string _search = "";

    /// <summary>
    /// The station last laid out; station changes reset the item and queue scroll positions.
    /// </summary>
    string? _shownStation;

    /// <summary>
    /// The persistent search field's input identity.
    /// </summary>
    static readonly ulong SearchId = KitMotion.Id(0x74B0u);

    /// <summary>
    /// The station search field's input identity.
    /// </summary>
    static readonly ulong StationSearchId = KitMotion.Id(0x7404u);

    /// <summary>
    /// The station list's scroll identity.
    /// </summary>
    static readonly ulong StationScrollId = KitMotion.Id(0x7400u);

    /// <summary>
    /// The live station search text.
    /// </summary>
    string _stationSearch = "";

    /// <summary>
    /// The outposts whose groups the player collapsed this session, by <see cref="CraftStationGroup.Town"/>.
    /// </summary>
    readonly HashSet<int> _collapsedTowns = [];

    /// <summary>
    /// Releases keyboard focus and queue gestures when the crafting tab closes or loses visibility.
    /// </summary>
    internal void Deactivate(KitCanvas canvas, PlayerInterface player)
    {
        if (canvas.Input.EditingId == SearchId || canvas.Input.EditingId == StationSearchId) canvas.Input.CancelEdit();
        _queue.CancelDrag();
        _details.Close(canvas);
        player.ItemCells.CraftPreview?.Invoke(null);
    }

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

        var full = r;
        float toolbarHeight = 30f * s;
        r = new UiRect(r.X, r.Y + toolbarHeight, r.Width, r.Height - toolbarHeight);
        float topH = MathF.Round(r.Height * 0.62f);
        float gap = 10f * s;
        var topR = new UiRect(r.X, r.Y, r.Width, topH);
        var descR = new UiRect(r.X, r.Y + topH + gap, r.Width, MathF.Max(60f, r.Height - topH - gap));

        float colGap = 10f * s;
        float col1W = MathF.Round((topR.Width - colGap * 2f) * 0.23f);
        float col2W = MathF.Round((topR.Width - colGap * 2f) * 0.47f);
        float col3W = topR.Width - col1W - col2W - colGap * 2f;

        var col1R = new UiRect(topR.X, topR.Y, col1W, topR.Height);
        var col2R = new UiRect(col1R.X + col1W + colGap, topR.Y, col2W, topR.Height);
        var col3R = new UiRect(col2R.X + col2W + colGap, topR.Y, col3W, topR.Height);

        bool blocked = canvas.Input.BlockedByWindow;
        canvas.Input.BlockedByWindow |= _details.BillId.HasValue;
        DrawStationsColumn(canvas, player, stations, col1R, s);

        var activeSite = prod.CraftStation;
        var activeMachine = activeSite is not null ? prod.Machine(activeSite) : null;
        var options = activeSite is not null
            ? player.Session.CurrentSnapshot.Crafts.GetValueOrDefault(activeSite) ?? []
            : [];

        if (_shownStation != activeSite)
        {
            canvas.Input.SetScroll(KitMotion.Id(0x7420u), 0);
            canvas.Input.SetScroll(KitMotion.Id(0x7450u), 0);
            _queue.CancelDrag();
            _queue.SelectedBill = null;
            _shownStation = activeSite;
        }

        DrawItemsColumn(canvas, player, activeSite, options, col2R, s);
        _queue.Draw(canvas, player, activeSite, activeMachine?.Craft, col3R, s, activeMachine is null ? null : StationPlace(player, activeMachine));
        DrawDescriptionCard(canvas, player, activeSite, activeMachine?.Craft, options, descR, s);
        DrawClipboard(canvas, player, activeSite, activeMachine?.Craft, options, full, s);
        canvas.Input.BlockedByWindow = blocked;

        if (_queue.DetailsRequested is { } requested && activeMachine?.Craft?.Bills.FirstOrDefault(b => b?.Id == requested) is { } bill)
        {
            if (canvas.Input.EditingId == SearchId) canvas.Input.CancelEdit();
            _details.Open(canvas, bill);
        }

        _details.Draw(canvas, player, activeSite, activeMachine?.Craft, options, full, s);
        if (!_details.BillId.HasValue) player.ItemCells.CraftPreview?.Invoke(null);
    }

    /// <summary>
    /// Copies the selected bill and pastes a new bill at a bench that can craft its recipe. From a bench that repeats its queue it is copied at the
    /// full count of a round.
    /// </summary>
    void DrawClipboard(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft, IReadOnlyList<CraftOptionView> options,
        UiRect area, float s)
    {
        float width = 76f * s;
        var copy = new UiRect(area.X + area.Width - 2 * width - 5f * s, area.Y, width, 25f * s);
        var paste = copy with { X = copy.X + width + 5f * s };
        int index = craft is not null && _queue.SelectedBill is Guid selected ? craft.BillIndex(selected) : -1;
        var bill = craft?.BillAt(index);
        if (canvas.ForgedButton(KitMotion.Id(0x74D0u), copy, Loc.Tr("Copy"), disabled: bill is null, uppercase: false)
            && craft is not null && bill is not null)
            _clipboard = (craft.Queue[index].Key, craft.Repeat ? bill.Settings with { Remaining = bill.Amount } : bill.Settings);

        bool canPaste = site is not null && craft is not null && craft.Queue.Count < ProductionSystem.MaxCraftQueue
            && _clipboard is { } copied && options.Any(option => option.Key == copied.Recipe && option.Unlocked);
        if (canvas.ForgedButton(KitMotion.Id(0x74D1u), paste, Loc.Tr("Paste"), disabled: !canPaste, uppercase: false)
            && site is not null && _clipboard is { } entry)
        {
            var id = Guid.NewGuid();
            _queue.SelectedBill = id;
            player.Production.CraftFocus = entry.Recipe;
            player.Say(new QueueCraft(site, entry.Recipe) { BillId = id, BillSettings = entry.Settings, Tick = player.Session.CommandTick });
        }
    }

    /// <summary>
    /// Draws Column 1 (STATIONS): the player's and allies' crafting benches under the station search, one collapsible group per outpost, the
    /// group scrolled under pinned at the top.
    /// </summary>
    void DrawStationsColumn(KitCanvas canvas, PlayerInterface player, List<MachineSnapshot> stations, UiRect r, float s)
    {
        var prod = player.Production;
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Stations"), new UiRect(r.X, r.Y, r.Width, headH), s);

        float searchHeight = 29f * s;
        var search = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, searchHeight);
        string query = MeitouPanelHelpers.DrawSearchBox(canvas, StationSearchId, KitMotion.Id(0x7405u), search, _stationSearch,
            Loc.Tr("Search..."), s);
        if (query != _stationSearch) canvas.Input.SetScroll(StationScrollId, 0);
        _stationSearch = query;

        var wellR = new UiRect(r.X, search.Y + searchHeight + 6f * s, r.Width, MathF.Max(0f, r.Y + r.Height - search.Y - searchHeight - 6f * s));
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);
        float pad = 6f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 8f * s, wellR.Height - pad * 2f);

        var groups = StationGroups(player, stations);
        var layout = StationLayout(groups, s);
        float contentH = layout.Count == 0 ? 0f : layout[^1].Y + layout[^1].Height;
        float scroll = canvas.Input.Scroll(StationScrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        var pinned = PinnedHeader(layout, innerR, scroll, s);
        float rowsTop = pinned is { } pin ? MathF.Max(innerR.Y, pin.Rect.Y + pin.Rect.Height) : innerR.Y;
        canvas.Renderer.PushClip(innerR);
        canvas.Renderer.PushClip(new UiRect(innerR.X, rowsTop, innerR.Width, MathF.Max(0f, innerR.Y + innerR.Height - rowsTop)));
        if (groups.Count == 0)
        {
            string empty = stations.Count == 0 ? Loc.Tr("No crafting stations") : Loc.Tr("No matches");
            canvas.DrawCenteredText(empty, innerR, 12f * s, canvas.Tokens.GreyedBright);
        }

        foreach (var item in layout)
        {
            var rowR = new UiRect(innerR.X, innerR.Y + item.Y - scroll, innerR.Width, item.Height);
            if (rowR.Y + rowR.Height <= rowsTop || rowR.Y > innerR.Y + innerR.Height) continue;

            // Rows clipped by the pinned header must not take hover or clicks beneath it.
            bool blocked = canvas.Input.BlockedByWindow;
            canvas.Input.BlockedByWindow |= canvas.Input.Pointer.Y < rowsTop;
            if (item.Station is not { } st)
            {
                DrawGroupHeader(canvas, KitMotion.Id(0x7408u, item.Group), rowR, groups[item.Group], s);
                canvas.Input.BlockedByWindow = blocked;
                continue;
            }

            bool selected = st.Site == prod.CraftStation;
            if (canvas.ForgedButton(KitMotion.Id(0x7410u, item.Index), rowR, prod.StationName(st), selected: selected, fontSize: 12f, uppercase: false))
                prod.CraftStation = st.Site;
            canvas.Input.BlockedByWindow = blocked;
        }

        canvas.Renderer.PopClip();
        if (pinned is { } top) DrawGroupHeader(canvas, KitMotion.Id(0x7409u, top.Group), top.Rect, groups[top.Group], s);
        canvas.Renderer.PopClip();
        canvas.Scrollbar(StationScrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 5f);
    }

    /// <summary>
    /// The benches grouped by outpost and filtered by the station search, the outpost the player is at (else the selected bench's) first.
    /// </summary>
    List<CraftStationGroup> StationGroups(PlayerInterface player, List<MachineSnapshot> stations)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var towns = snapshot.CraftStations.ToDictionary(v => v.Site, v => v.Town, StringComparer.Ordinal);
        int TownOf(string site) => towns.GetValueOrDefault(site);
        string? TownName(int number) => OutpostName(snapshot, number);

        int first = player.TownPanel.ActiveTown()?.Number is > 0 and var at ? at
            : player.Production.CraftStation is { } selected ? TownOf(selected) : 0;
        return CraftStationGroups.Of(stations, player.Production.StationName, TownOf, TownName, first, _stationSearch);
    }

    /// <summary>
    /// A bench's name and, when it stands in a known outpost, the outpost's, so the queue and its bills always say where they are.
    /// </summary>
    static string StationPlace(PlayerInterface player, MachineSnapshot station)
    {
        var snapshot = player.Session.CurrentSnapshot;
        string name = player.Production.StationName(station);
        int town = snapshot.CraftStations.FirstOrDefault(v => v.Site == station.Site).Town;
        return OutpostName(snapshot, town) is { } outpost ? Loc.Format("{1}, {2}", name, outpost) : name;
    }

    /// <summary>
    /// The name of the viewer's known outpost or owned town <paramref name="number"/>; null for 0 or one it does not know.
    /// </summary>
    static string? OutpostName(WorldSnapshot snapshot, int number) => number == 0 ? null
        : snapshot.Outposts.FirstOrDefault(t => t.Number == number)?.Name ?? snapshot.OwnedTowns.FirstOrDefault(t => t.Number == number)?.Name;

    /// <summary>
    /// One line of the station list: a group's header (no station) or a bench, at <see cref="Y"/> from the list's top.
    /// </summary>
    readonly record struct StationLine(int Group, int Index, MachineSnapshot? Station, float Y, float Height);

    /// <summary>
    /// Lays out each group's header and, unless it is collapsed (never while searching), its benches.
    /// </summary>
    List<StationLine> StationLayout(List<CraftStationGroup> groups, float s)
    {
        float headerH = 24f * s, rowH = 28f * s, gap = 4f * s;
        bool searching = _stationSearch.Trim().Length > 0;
        var lines = new List<StationLine>();
        float y = 0f;
        int index = 0;
        for (int g = 0; g < groups.Count; g++)
        {
            lines.Add(new(g, -1, null, y, headerH));
            y += headerH + gap;
            if (!searching && _collapsedTowns.Contains(groups[g].Town)) continue;

            foreach (var station in groups[g].Stations)
            {
                lines.Add(new(g, index++, station, y, rowH));
                y += rowH + gap;
            }
        }

        return lines;
    }

    /// <summary>
    /// Where the header of the group scrolled under is kept, at the top of the list and pushed up by the next group's header as it arrives;
    /// null while no group is scrolled under. The benches are clipped below it so none shows round it.
    /// </summary>
    static (int Group, UiRect Rect)? PinnedHeader(List<StationLine> layout, UiRect innerR, float scroll, float s)
    {
        if (scroll <= 0f) return null;

        var headers = layout.Where(l => l.Station is null).ToList();
        int current = headers.FindLastIndex(h => h.Y < scroll);
        if (current < 0) return null;

        var header = headers[current];
        float y = innerR.Y;
        if (current + 1 < headers.Count) y = MathF.Min(y, innerR.Y + headers[current + 1].Y - scroll - header.Height - 4f * s);
        return (header.Group, new UiRect(innerR.X, y, innerR.Width, header.Height));
    }

    /// <summary>
    /// Draws an outpost's header: a chevron, its name and bench count, and its benches' queued crafts; a click collapses or opens it.
    /// </summary>
    void DrawGroupHeader(KitCanvas canvas, ulong id, UiRect r, CraftStationGroup group, float s)
    {
        bool searching = _stationSearch.Trim().Length > 0;
        bool collapsed = !searching && _collapsedTowns.Contains(group.Town);
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(id, r, focusable: true);
        if (clicked && !searching && !_collapsedTowns.Remove(group.Town)) _collapsedTowns.Add(group.Town);

        canvas.Renderer.Rect(r, UiTokens.Rgba(20, 16, 13, 1f), 3f * s, hovered ? canvas.Tokens.BrassLight : canvas.Tokens.PlateRimSoft, 1f);
        var ink = hovered ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight;
        float cx = r.X + 11f * s, cy = r.Y + r.Height * 0.5f, k = 3.5f * s;
        if (collapsed)
        {
            canvas.Renderer.Line(new(cx - k * 0.5f, cy - k), new(cx + k * 0.5f, cy), 1.5f * s, ink);
            canvas.Renderer.Line(new(cx + k * 0.5f, cy), new(cx - k * 0.5f, cy + k), 1.5f * s, ink);
        }
        else
        {
            canvas.Renderer.Line(new(cx - k, cy - k * 0.5f), new(cx, cy + k * 0.5f), 1.5f * s, ink);
            canvas.Renderer.Line(new(cx, cy + k * 0.5f), new(cx + k, cy - k * 0.5f), 1.5f * s, ink);
        }

        float px = 11.5f * s;
        float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        int queued = group.Stations.Sum(st => st.Craft?.Queue.Count ?? 0);
        string summary = Loc.Tr("Queue: {1,num}", queued);
        float summaryW = canvas.Renderer.MeasureText(summary, px);
        float right = r.X + r.Width - 8f * s;
        canvas.Renderer.DrawText(summary, right - summaryW, textY, px, canvas.Tokens.GreyedBright);

        string name = Loc.Format("{1} ({2,num})", group.Name ?? Loc.Tr("Other stations"), group.Stations.Count);
        float nameX = r.X + 21f * s;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(name, MathF.Max(0f, right - summaryW - 8f * s - nameX), px), nameX, textY, px, ink);
    }

    /// <summary>
    /// Draws Column 2 (ITEMS): scrollable list of researched craft recipes for the selected bench; clicking an unlocked recipe queues it.
    /// </summary>
    void DrawItemsColumn(KitCanvas canvas, PlayerInterface player, string? site, IReadOnlyList<CraftOptionView> options, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Items"), new UiRect(r.X, r.Y, r.Width, headH), s);

        float searchHeight = 29f * s;
        var search = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, searchHeight);
        string query = MeitouPanelHelpers.DrawSearchBox(canvas, SearchId, KitMotion.Id(0x74B1u), search, _search, Loc.Tr("Search..."), s);
        if (query != _search) canvas.Input.SetScroll(KitMotion.Id(0x7420u), 0);
        _search = query;

        var wellR = new UiRect(r.X, search.Y + searchHeight + 6f * s, r.Width,
            MathF.Max(0f, r.Y + r.Height - search.Y - searchHeight - 6f * s));
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        var rows = options.Where(o => Matches(o, _search)).ToList();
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
                : _search.Trim().Length > 0 ? Loc.Tr("No matches")
                : Loc.Tr("No items available to craft. You need to buy blueprints or research new items to craft them here");
            canvas.Renderer.DrawWrappedText(msg, innerR.X + 6f * s, innerR.Y + 8f * s, innerR.Width - 12f * s, 12f * s, canvas.Tokens.GreyedBright);
        }
        else
        {
            float y = innerR.Y - scroll;
            for (int i = 0; i < rows.Count; i++)
            {
                var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);
                if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height)
                {
                    DrawRecipeRow(canvas, player, site, rows[i], i, rowR, innerR, s);
                }

                y += rowH + rowGap;
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 5f);
    }

    /// <summary>
    /// Draws and picks one recipe within the list's clipping rectangle, with the output's inventory icon.
    /// </summary>
    void DrawRecipeRow(KitCanvas canvas, PlayerInterface player, string site, CraftOptionView opt, int i, UiRect rowR, UiRect innerR, float s)
    {
        var hitR = rowR.Intersect(innerR);
        bool blocked = canvas.Input.BlockedByWindow;
        canvas.Input.BlockedByWindow |= !hitR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);
        var (clicked, hovered, _, drawR, _) = hitR.Width > 0f && hitR.Height > 0f
            ? canvas.ForgedButtonFrame(KitMotion.Id(0x7430u, i), rowR, selected: opt.Key == player.Production.CraftFocus,
                danger: !opt.Unlocked)
            : (false, false, false, rowR, canvas.Tokens.Main);
        canvas.Input.BlockedByWindow = blocked;

        if (hovered) player.Production.HoverCraftRow(opt.Key);
        if (clicked)
        {
            player.Production.CraftFocus = opt.Key;
            if (opt.Unlocked)
            {
                var id = Guid.NewGuid();
                _queue.SelectedBill = id;
                player.Say(new QueueCraft(site, opt.Key) { BillId = id, Tick = player.Session.CommandTick });
            }
        }

        var col = !opt.Unlocked ? canvas.Tokens.BadBright : hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        float px = 12f * s;
        float ty = drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var icon = new UiRect(drawR.X + 7f * s, drawR.Y + 3f * s, 40f * s, 20f * s);
        if (opt.Product is { } product) MeitouPanelHelpers.TryDrawItemIconHead(canvas, player, product.Record, product.Material, product.Colour, icon);
        float inset = (opt.Product is null ? 8f : 53f) * s;
        string fitted = canvas.Renderer.FitText(opt.Name, MathF.Max(0f, drawR.Width - inset - 6f * s), px);
        canvas.Renderer.DrawText(fitted, drawR.X + inset, ty, px, col);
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

        CraftOptionView? selected = null;
        int hoveredQueue = _queue.HoveredIndex;
        if (hoveredQueue >= 0 && craft is not null && hoveredQueue < craft.Queue.Count)
        {
            selected = options.FirstOrDefault(o => o.Key == craft.Queue[hoveredQueue].Key);
            (left, right) = player.Production.BuildCraftQueueLines(site, craft, hoveredQueue, options);
        }
        else
        {
            string? key = player.Production.CraftFocus;
            if (key is not null && options.FirstOrDefault(o => o.Key == key && o.Listed) is { } opt)
            {
                selected = opt;
                (left, right) = player.Production.BuildCraftOptionLines(site, opt);
            }
        }

        if (left is null || right is null)
        {
            canvas.DrawCenteredText(Loc.Tr("Hover an item or queued craft to inspect its details"), cardR, 12.5f * s,
                canvas.Tokens.Secondary with { W = 0.65f });
            return;
        }

        float midX = cardR.X + cardR.Width * 0.53f;
        float previewWidth = MathF.Min(132f * s, cardR.Width * 0.17f);
        var preview = new UiRect(cardR.X + 10f * s, cardR.Y + 12f * s, previewWidth,
            MathF.Min(previewWidth, cardR.Height - 24f * s));
        DrawProduct(canvas, player, selected, preview, s);
        float textX = preview.X + preview.Width + 6f * s;
        var leftR = new UiRect(textX, cardR.Y, MathF.Max(0f, midX - textX - 2f * s), cardR.Height);
        var rightR = new UiRect(midX + 2f * s, cardR.Y, cardR.X + cardR.Width - midX - 2f * s, cardR.Height);
        canvas.Renderer.Rect(new UiRect(midX, cardR.Y + 10f * s, 1f, cardR.Height - 20f * s), canvas.Tokens.Secondary with { W = 0.22f });

        MeitouPanelHelpers.DrawPaperHudLines(canvas, KitMotion.Id(0x74A0u), leftR, left, fontSize: 12f, rowHeight: 19.5f, s);
        MeitouPanelHelpers.DrawPaperHudLines(canvas, KitMotion.Id(0x74A1u), rightR, right, fontSize: 12f, rowHeight: 19.5f, s);
    }

    /// <summary>
    /// Searches only the recipes already eligible for the list; comparison follows the current display language.
    /// </summary>
    internal static bool Matches(CraftOptionView option, string query) =>
        option.Listed && option.Name.Contains(query.Trim(), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>
    /// Shows the same record/material/colour icon as inventory, fitted without distorting long weapons or tall clothing.
    /// </summary>
    static void DrawProduct(KitCanvas canvas, PlayerInterface player, CraftOptionView? option, UiRect r, float s)
    {
        canvas.Renderer.Rect(r, canvas.Tokens.Secondary with { W = 0.1f }, 4f * s,
            canvas.Tokens.Secondary with { W = 0.25f }, 1f);
        if (option?.Product is not { } item) return;

        var inner = new UiRect(r.X + 8f * s, r.Y + 8f * s, r.Width - 16f * s, r.Height - 16f * s);
        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, item.Record, item.Material, item.Colour, inner);
    }

    #endregion
}
