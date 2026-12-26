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
    /// Releases keyboard focus and queue gestures when the crafting tab closes or loses visibility.
    /// </summary>
    internal void Deactivate(KitCanvas canvas, PlayerInterface player)
    {
        if (canvas.Input.EditingId == SearchId) canvas.Input.CancelEdit();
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
        DrawStationsColumn(canvas, prod, stations, col1R, s);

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
        _queue.Draw(canvas, player, activeSite, activeMachine?.Craft, col3R, s);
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
    /// Copies the selected bill and pastes a new bill at a bench that can craft its recipe.
    /// </summary>
    void DrawClipboard(KitCanvas canvas, PlayerInterface player, string? site, CraftView? craft, IReadOnlyList<CraftOptionView> options,
        UiRect area, float s)
    {
        float width = 76f * s;
        var copy = new UiRect(area.X + area.Width - 2 * width - 5f * s, area.Y, width, 25f * s);
        var paste = copy with { X = copy.X + width + 5f * s };
        int index = craft is null || _queue.SelectedBill is not Guid selected
            ? -1 : Enumerable.Range(0, craft.Bills.Count).FirstOrDefault(i => craft.BillAt(i)?.Id == selected, -1);
        var bill = craft?.BillAt(index);
        if (canvas.ForgedButton(KitMotion.Id(0x74D0u), copy, Loc.Tr("Copy"), disabled: bill is null, uppercase: false)
            && craft is not null && bill is not null)
            _clipboard = (craft.Queue[index].Key, bill.Settings);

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
    /// Draws and picks one recipe within the list's clipping rectangle, with an equipment silhouette when applicable.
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
        var icon = new UiRect(drawR.X + 7f * s, drawR.Y + 4f * s, 18f * s, 18f * s);
        bool equipment = CraftEquipmentIcon.Draw(canvas, player, opt.Product?.Record, icon, canvas.Tokens.BrassLight);
        float inset = (equipment ? 32f : 8f) * s;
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
        if (!MeitouPanelHelpers.TryDrawItemIcon(canvas, player, item.Record, item.Material, item.Colour, inner))
            CraftEquipmentIcon.Draw(canvas, player, item.Record, inner, canvas.Tokens.Secondary with { W = 0.45f });
    }

    #endregion
}
