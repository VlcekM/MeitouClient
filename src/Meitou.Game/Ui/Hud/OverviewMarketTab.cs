using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Overview Market tab for the Meitou UI (<see cref="MarketTab.Index"/>): a left-hand categorized item browser (with a special Houses category at
/// the top, search bar, small icon previews, per-item sell/buy counts, and a "Show only listed" toggle) paired with a right-hand sortable orders
/// or housing pane with live text filtering, camera distance, quality, quantity, price, and shop/map actions.
/// </summary>
internal sealed class OverviewMarketTab
{
    #region State

    /// <summary>
    /// Base widget id for Market tab controls (disjoint from <see cref="MarketShopDialog"/> at <c>0x7680</c>).
    /// </summary>
    const uint BaseId = 0x7900u;

    /// <summary>
    /// How many rows one notch of the mouse wheel scrolls the browser and order lists.
    /// </summary>
    const float ScrollRows = 3f;

    /// <summary>
    /// Modal dialog inspecting the full For sale and Buy order lists of a selected shop or town.
    /// </summary>
    readonly MarketShopDialog _dialog = new();

    /// <summary>
    /// Cached tradeable item catalog and live order indexer.
    /// </summary>
    readonly MarketBrowserCatalog _catalog = new();

    /// <summary>
    /// Categories explicitly expanded by the user (all categories start collapsed by default and auto-expand while searching).
    /// </summary>
    readonly HashSet<MarketCategory> _expandedCategories = [];

    /// <summary>
    /// Left-hand item browser search query.
    /// </summary>
    string _itemSearch = "";

    /// <summary>
    /// Right-hand order or house filter query.
    /// </summary>
    string _orderFilter = "";

    /// <summary>
    /// Whether the left browser hides items with no active buy or sell orders; starts enabled.
    /// </summary>
    bool _onlyListed = true;

    /// <summary>
    /// Left-pane item browser order-side filter (All by default, Selling, or Buying).
    /// </summary>
    MarketListingFilter _listingFilter = MarketListingFilter.All;

    /// <summary>
    /// Selected item record id in the left browser, or empty when none is selected.
    /// </summary>
    string _selectedItem = "";

    /// <summary>
    /// Whether the special Houses category is selected in the left browser.
    /// </summary>
    bool _housesSelected;

    /// <summary>
    /// Right-pane order kind filter: 0 = All, 1 = For sale, 2 = Buy orders.
    /// </summary>
    int _orderFilterMode;

    /// <summary>
    /// Sortable columns of the item orders table.
    /// </summary>
    enum OrderColumn
    {
        /// <summary>
        /// Shop or town title.
        /// </summary>
        Shop,

        /// <summary>
        /// Item quality grade.
        /// </summary>
        Quality,

        /// <summary>
        /// Order quantity.
        /// </summary>
        Quantity,

        /// <summary>
        /// Unit price in cats.
        /// </summary>
        Price,

        /// <summary>
        /// Horizontal distance from the camera.
        /// </summary>
        Distance,
    }

    /// <summary>
    /// Sortable columns of the houses table.
    /// </summary>
    enum HouseColumn
    {
        /// <summary>
        /// House display name.
        /// </summary>
        Name,

        /// <summary>
        /// For sale or for rent.
        /// </summary>
        Type,

        /// <summary>
        /// Asking price or daily rent.
        /// </summary>
        Price,

        /// <summary>
        /// Town the house stands in.
        /// </summary>
        Location,

        /// <summary>
        /// Selling faction name.
        /// </summary>
        Owner,

        /// <summary>
        /// Horizontal distance from the camera.
        /// </summary>
        Distance,
    }

    /// <summary>
    /// Active sort for the selected item's orders table.
    /// </summary>
    readonly TableSort<OrderColumn> _orderSort = new();

    /// <summary>
    /// Active sort for the houses table.
    /// </summary>
    readonly TableSort<HouseColumn> _houseSort = new();

    /// <summary>
    /// One flattened row rendered in the left-hand item browser (category header or item entry).
    /// </summary>
    readonly record struct BrowserRow(bool IsCategory, MarketCategory Category, int ItemCount, bool Expanded, MarketBrowserItem Item);

    /// <summary>
    /// Column bounds for the item orders table.
    /// </summary>
    readonly record struct OrderColumns(float ShopX, float ShopW, float QualityX, float QualityW, float QtyX, float QtyW, float PriceX, float PriceW,
        float DistX, float DistW, float ActionX, float ActionW);

    /// <summary>
    /// Column bounds for the houses table.
    /// </summary>
    readonly record struct HouseColumns(float IconX, float IconSize, float ItemX, float TypeX, float PriceX, float OutpostX, float OwnerX,
        float DistX, float PinX, float PinBtnW, float ShowBtnX, float ShowBtnW, float MapBtnX, float MapBtnW);

    #endregion

    #region Entry Points

    /// <summary>
    /// Whether the shop stock detail dialog is currently open.
    /// </summary>
    public bool HasOpenDialog => _dialog.IsOpen;

    /// <summary>
    /// Closes the shop stock detail dialog when switching tabs or closing the Overview window.
    /// </summary>
    public void CloseDialog() => _dialog.Close();

    /// <summary>
    /// Draws the Market tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (!MarketTab.Available(snapshot)) return;

        var camTarget = player.Session.Camera.Current.Target;
        var (groups, ordersByItem, itemsById) = _catalog.Build(player.GameDb?.Invoke(), snapshot, camTarget, _itemSearch, _onlyListed,
            _listingFilter);
        ResolveSelection(groups, itemsById, snapshot.HouseListings);

        float gap = 12f * s;
        float leftW = MathF.Round(Math.Clamp(r.Width * 0.30f, 276f * s, 350f * s));
        var leftR = new UiRect(r.X, r.Y, leftW, r.Height);
        var rightR = new UiRect(r.X + leftW + gap, r.Y, MathF.Max(200f, r.Width - leftW - gap), r.Height);

        DrawBrowserPane(canvas, player, snapshot.HouseListings, groups, leftR, s);
        DrawDetailPane(canvas, player, snapshot, camTarget, ordersByItem, itemsById, rightR, s);
    }

    /// <summary>
    /// Draws the modal shop stock detail dialog over <paramref name="bounds"/> when open.
    /// </summary>
    public void DrawDialog(KitCanvas canvas, PlayerInterface player, UiRect bounds, float s) =>
        _dialog.Draw(canvas, player, bounds, s);

    #endregion

    #region Left Pane: Item Browser

    /// <summary>
    /// Draws the left-hand item browser: search bar, special Houses category at the top, collapsible item categories with icon previews and
    /// sell/buy counts, and the footer with the order-side toggle and "Show only listed" checkbox.
    /// </summary>
    void DrawBrowserPane(KitCanvas canvas, PlayerInterface player, IReadOnlyList<HouseMarketListing> houses, List<MarketCategoryGroup> groups,
        UiRect paneR, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, paneR, 4f);

        float pad = 10f * s;
        float searchH = 28f * s;
        var searchR = new UiRect(paneR.X + pad, paneR.Y + pad, paneR.Width - pad * 2f, searchH);
        _itemSearch = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(BaseId + 1u), KitMotion.Id(BaseId + 2u), searchR, _itemSearch,
            Loc.Tr("Search items..."), s);

        float footerH = 62f * s;
        float footerY = paneR.Y + paneR.Height - footerH;
        canvas.Rule(paneR.X + pad, footerY, paneR.Width - pad * 2f, soft: true);
        DrawBrowserFooter(canvas, new UiRect(paneR.X + pad, footerY + 2f * s, paneR.Width - pad * 2f, footerH - 4f * s), s);

        float listTop = searchR.Y + searchH + 8f * s;
        var listArea = new UiRect(paneR.X, listTop, paneR.Width, MathF.Max(20f, footerY - listTop - 2f * s));
        DrawBrowserList(canvas, player, houses, groups, listArea, s);
    }

    /// <summary>
    /// Draws the scrollable Houses entry and categorized item rows inside <paramref name="area"/>.
    /// </summary>
    void DrawBrowserList(KitCanvas canvas, PlayerInterface player, IReadOnlyList<HouseMarketListing> houses, List<MarketCategoryGroup> groups,
        UiRect area, float s)
    {
        float pad = 10f * s;
        var innerR = new UiRect(area.X + pad, area.Y, area.Width - pad * 2f - 10f * s, MathF.Max(10f, area.Height - 4f * s));

        string needle = _itemSearch.Trim();
        bool showHouses = ShouldShowHousesEntry(houses, needle);
        var rows = FlattenBrowserRows(groups, needle.Length > 0);

        float houseRowH = 32f * s;
        float houseGap = 8f * s;
        float catRowH = 26f * s;
        float itemRowH = 26f * s;
        float rowGap = 1f * s;
        float itemIndent = 12f * s;

        float contentH = showHouses ? houseRowH + houseGap : 0f;
        for (int i = 0; i < rows.Count; i++)
            contentH += (rows[i].IsCategory ? catRowH : itemRowH) + rowGap;

        ulong scrollId = KitMotion.Id(BaseId + 0x10u);
        float scroll = canvas.Input.Scroll(scrollId, area, contentH, stepPx: ScrollRows * itemRowH, viewHeight: innerR.Height, barPadY: 4f * s,
            barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;

        if (showHouses)
        {
            var houseR = new UiRect(innerR.X, y, innerR.Width, houseRowH);
            if (houseR.Y + houseR.Height >= innerR.Y && houseR.Y <= innerR.Y + innerR.Height)
                DrawHousesBrowserRow(canvas, player, houses, houseR, s);

            y += houseRowH + 4f * s;
            if (y >= innerR.Y && y <= innerR.Y + innerR.Height)
                canvas.Rule(innerR.X + 2f * s, y, innerR.Width - 4f * s, soft: true);

            y += houseGap - 4f * s;
        }

        if (rows.Count == 0 && !showHouses)
        {
            float px = 12f * s;
            canvas.Renderer.DrawText(canvas.Renderer.FitText(Loc.Tr("No matching items."), innerR.Width, px), innerR.X + 4f * s,
                innerR.Y + 8f * s, px, canvas.Tokens.GreyedBright);
        }
        else if (rows.Count == 0)
        {
            float px = 11.5f * s;
            string empty = needle.Length > 0 || _listingFilter == MarketListingFilter.Buying
                ? Loc.Tr("No matching items.")
                : Loc.Tr("Nothing for sale.");
            canvas.Renderer.DrawText(canvas.Renderer.FitText(empty, innerR.Width, px), innerR.X + 4f * s, y + 6f * s, px,
                canvas.Tokens.GreyedBright);
        }

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            float h = row.IsCategory ? catRowH : itemRowH;
            var rowR = row.IsCategory
                ? new UiRect(innerR.X, y, innerR.Width, h)
                : new UiRect(innerR.X + itemIndent, y, MathF.Max(40f, innerR.Width - itemIndent), h);
            y += h + rowGap;
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if (row.IsCategory) DrawCategoryHeaderRow(canvas, row, rowR, s);
            else DrawItemBrowserRow(canvas, player, row.Item, rowR, i, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, area, contentH, innerR.Height, insetRight: 4f, padY: 4f);
    }

    /// <summary>
    /// Draws the special Houses category entry pinned at the top of the left-hand browser.
    /// </summary>
    void DrawHousesBrowserRow(KitCanvas canvas, PlayerInterface player, IReadOnlyList<HouseMarketListing> houses, UiRect rowR, float s)
    {
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(BaseId + 0x20u), rowR, focusable: true);
        if (clicked)
        {
            _housesSelected = true;
            _selectedItem = "";
        }

        var fill = _housesSelected
            ? UiTokens.Rgba(56, 45, 33, 0.96f)
            : hovered
                ? UiTokens.Rgba(44, 36, 28, 0.85f)
                : UiTokens.Rgba(30, 25, 20, 0.65f);
        var rim = _housesSelected ? canvas.Tokens.BrassLight with { W = 0.78f } : Vector4.Zero;
        canvas.Renderer.Rect(rowR, fill, 2f * s, rim, _housesSelected ? 1f : 0f);

        float iconSz = 22f * s;
        var iconR = new UiRect(rowR.X + 5f * s, rowR.Y + (rowR.Height - iconSz) * 0.5f, iconSz, iconSz);
        string sampleBuilding = "";
        for (int i = 0; i < houses.Count; i++)
        {
            if (houses[i].BuildingRecord.Length > 0)
            {
                sampleBuilding = houses[i].BuildingRecord;
                break;
            }
        }

        if (sampleBuilding.Length == 0 || !MeitouPanelHelpers.TryDrawBuildingIcon(canvas, player, sampleBuilding, iconR, radius: 2f * s))
        {
            canvas.Renderer.Rect(iconR, UiTokens.Rgba(22, 18, 15, 0.92f), 2f * s, canvas.Tokens.BrassLight with { W = 0.35f }, 1f);
            canvas.DrawCenteredText("H", iconR, 11f * s, canvas.Tokens.BrassLight);
        }

        float titlePx = 11.5f * s;
        float subPx = 10.5f * s;
        string sub = houses.Count > 0 ? Loc.Tr("{1} listed", houses.Count) : Loc.Tr("No orders");
        float subW = canvas.Renderer.MeasureText(sub, subPx);
        float subX = rowR.X + rowR.Width - subW - 6f * s;
        float textX = iconR.X + iconSz + 7f * s;
        float textW = MathF.Max(20f, subX - textX - 6f * s);
        float titleY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(titlePx)) * 0.5f;
        float subY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(subPx)) * 0.5f;

        var titleCol = _housesSelected ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(Loc.Tr("Houses"), textW, titlePx, 0.4f * s, uppercase: true), textX, titleY, titlePx,
            titleCol, 0.4f * s, uppercase: true);

        var subCol = houses.Count > 0 ? canvas.Tokens.Good : canvas.Tokens.GreyedBright with { W = 0.65f };
        canvas.Renderer.DrawText(sub, subX, subY, subPx, subCol);
    }

    /// <summary>
    /// Draws a collapsible category header row in the left-hand item browser.
    /// </summary>
    void DrawCategoryHeaderRow(KitCanvas canvas, BrowserRow row, UiRect rowR, float s)
    {
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(BaseId + 0x30u, (int)row.Category), rowR, focusable: true);
        if (clicked) ToggleCategory(row.Category);

        var fill = hovered ? UiTokens.Rgba(44, 37, 30, 0.80f) : UiTokens.Rgba(28, 23, 19, 0.55f);
        canvas.Renderer.Rect(rowR, fill, 2f * s);

        float px = 10.5f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        string arrow = row.Expanded ? "v " : "> ";
        string label = arrow + MarketBrowserCatalog.CategoryLabel(row.Category);
        string count = row.ItemCount.ToString(CultureInfo.InvariantCulture);
        float countW = canvas.Renderer.MeasureText(count, px);
        float maxLblW = MathF.Max(20f, rowR.Width - countW - 14f * s);

        canvas.Renderer.DrawText(canvas.Renderer.FitText(label, maxLblW, px, 0.5f * s, uppercase: true), rowR.X + 5f * s, ty, px,
            canvas.Tokens.BrassLight, 0.5f * s, uppercase: true);
        canvas.Renderer.DrawText(count, rowR.X + rowR.Width - countW - 6f * s, ty, px, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// Draws a single compact selectable item row indented under its category, with a small icon preview and right-aligned sell/buy order counts.
    /// </summary>
    void DrawItemBrowserRow(KitCanvas canvas, PlayerInterface player, MarketBrowserItem item, UiRect rowR, int index, float s)
    {
        bool selected = !_housesSelected && string.Equals(_selectedItem, item.Record, StringComparison.Ordinal);
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(BaseId + 0x100u, index), rowR, focusable: true);
        if (clicked)
        {
            _housesSelected = false;
            _selectedItem = item.Record;
        }

        if (selected)
            canvas.Renderer.Rect(rowR, UiTokens.Rgba(54, 44, 33, 0.94f), 2f * s, canvas.Tokens.BrassLight with { W = 0.72f }, 1f);
        else if (hovered)
            canvas.Renderer.Rect(rowR, UiTokens.Rgba(42, 35, 28, 0.75f), 2f * s);

        float iconSz = 18f * s;
        var iconR = new UiRect(rowR.X + 4f * s, rowR.Y + (rowR.Height - iconSz) * 0.5f, iconSz, iconSz);
        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, item.Record, iconR, radius: 2f);

        float namePx = 11f * s;
        float infoPx = 10f * s;
        float rightX = rowR.X + rowR.Width - 5f * s;
        float countsW = DrawItemOrderCountsRight(canvas, item, rightX, rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(infoPx)) * 0.5f, infoPx);

        float textX = iconR.X + iconSz + 6f * s;
        float textW = MathF.Max(20f, rightX - countsW - textX - 6f * s);
        float nameY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(namePx)) * 0.5f;
        var nameCol = selected
            ? canvas.Tokens.PaperLight
            : item.HasOrders ? canvas.Tokens.Main : canvas.Tokens.GreyedBright;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(item.Name, textW, namePx), textX, nameY, namePx, nameCol);
    }

    /// <summary>
    /// Draws the compact sell/buy order count right-aligned to <paramref name="rightX"/> and returns the total width consumed.
    /// </summary>
    static float DrawItemOrderCountsRight(KitCanvas canvas, MarketBrowserItem item, float rightX, float y, float px)
    {
        if (!item.HasOrders) return 0f;

        string sellText = item.SellOrders > 0 ? Loc.Tr("{1} sell", item.SellOrders) : "";
        string sep = item.SellOrders > 0 && item.BuyOrders > 0 ? " · " : "";
        string buyText = item.BuyOrders > 0 ? Loc.Tr("{1} buy", item.BuyOrders) : "";

        float sellW = sellText.Length > 0 ? canvas.Renderer.MeasureText(sellText, px) : 0f;
        float sepW = sep.Length > 0 ? canvas.Renderer.MeasureText(sep, px) : 0f;
        float buyW = buyText.Length > 0 ? canvas.Renderer.MeasureText(buyText, px) : 0f;
        float totalW = sellW + sepW + buyW;
        float curX = rightX - totalW;

        if (sellW > 0f) curX += canvas.Renderer.DrawText(sellText, curX, y, px, canvas.Tokens.Good);
        if (sepW > 0f) curX += canvas.Renderer.DrawText(sep, curX, y, px, canvas.Tokens.GreyedBright with { W = 0.7f });
        if (buyW > 0f) canvas.Renderer.DrawText(buyText, curX, y, px, canvas.Tokens.BrassLight);
        return totalW;
    }

    /// <summary>
    /// Draws the bottom footer with the three-state order-side toggle (All / For sale / Buy orders) and the "Show only listed" checkbox.
    /// </summary>
    void DrawBrowserFooter(KitCanvas canvas, UiRect r, float s)
    {
        float toggleH = 24f * s;
        float rowGap = 5f * s;
        var toggleR = new UiRect(r.X, r.Y + 4f * s, r.Width, toggleH);
        DrawListingFilterToggle(canvas, toggleR, s);

        float checkY = toggleR.Y + toggleH + rowGap;
        float checkH = MathF.Max(18f * s, r.Y + r.Height - checkY);
        float boxSz = 16f * s;
        var boxR = new UiRect(r.X + 2f * s, checkY + (checkH - boxSz) * 0.5f, boxSz, boxSz);
        bool toggled = canvas.TickBox(KitMotion.Id(BaseId + 0x05u), boxR, _onlyListed);

        string label = Loc.Tr("Show only listed");
        float px = 11.5f * s;
        float lblX = boxR.X + boxSz + 8f * s;
        float lblW = MathF.Max(20f, r.X + r.Width - lblX);
        var lblR = new UiRect(lblX, checkY, lblW, checkH);
        var (hov, _, lblClicked, _, _) = canvas.Input.Interact(KitMotion.Id(BaseId + 0x06u), lblR, focusable: false);

        float ty = checkY + (checkH - canvas.Renderer.LineHeight(px)) * 0.5f;
        var ink = hov ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(label, lblW, px), lblX, ty, px, ink);

        if (toggled || lblClicked) _onlyListed = !_onlyListed;
    }

    /// <summary>
    /// Draws the three-state All / For sale / Buy orders toggle inside <paramref name="r"/>, sizing segments proportionally to fit longer
    /// translations.
    /// </summary>
    void DrawListingFilterToggle(KitCanvas canvas, UiRect r, float s)
    {
        float gap = 4f * s;
        float fontPx = 10.5f * s;
        float padX = 12f * s;

        ReadOnlySpan<(MarketListingFilter Filter, string Label)> options =
        [
            (MarketListingFilter.All, Loc.Tr("All")),
            (MarketListingFilter.Selling, Loc.Tr("For sale")),
            (MarketListingFilter.Buying, Loc.Tr("Buy orders")),
        ];

        Span<float> widths = stackalloc float[options.Length];
        float naturalSum = 0f;
        for (int i = 0; i < options.Length; i++)
        {
            widths[i] = canvas.Renderer.MeasureText(options[i].Label, fontPx) + padX;
            naturalSum += widths[i];
        }

        float availW = MathF.Max(30f, r.Width - gap * (options.Length - 1));
        float extra = availW - naturalSum;
        float x = r.X;
        for (int i = 0; i < options.Length; i++)
        {
            float w = extra >= 0f
                ? widths[i] + extra / options.Length
                : widths[i] * (availW / naturalSum);
            var btnR = new UiRect(x, r.Y, w, r.Height);
            bool selected = _listingFilter == options[i].Filter;
            var (clicked, _, _, drawR, textCol) = canvas.ForgedButtonFrame(KitMotion.Id(BaseId + 0x08u, i), btnR, selected: selected);
            string fitted = canvas.Renderer.FitText(options[i].Label, MathF.Max(8f, drawR.Width - 6f * s), fontPx);
            canvas.DrawCenteredText(fitted, drawR, fontPx, textCol);

            if (clicked) _listingFilter = options[i].Filter;

            x += w + gap;
        }
    }

    #endregion

    #region Right Pane: Orders & Housing

    /// <summary>
    /// Draws the right-hand pane: either the Houses table or the selected item's sortable sell and buy orders.
    /// </summary>
    void DrawDetailPane(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, Vector3 camTarget,
        Dictionary<string, List<MarketOrderRow>> ordersByItem, Dictionary<string, MarketBrowserItem> itemsById, UiRect paneR, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, paneR, 4f);

        if (_housesSelected)
        {
            DrawHousesPane(canvas, player, snapshot.Viewer.Faction, snapshot.HouseListings, camTarget, paneR, s);
            return;
        }

        if (_selectedItem.Length == 0 || !itemsById.TryGetValue(_selectedItem, out var selected))
        {
            canvas.DrawCenteredText(Loc.Tr("Select an item or Houses on the left to inspect market orders."), paneR, 12.5f * s,
                canvas.Tokens.GreyedBright);
            return;
        }

        ordersByItem.TryGetValue(selected.Record, out var allOrders);
        DrawItemOrdersPane(canvas, player, selected, allOrders ?? [], paneR, s);
    }

    /// <summary>
    /// Draws the selected item's header, buy/sell filter pills, filter textbox, sortable headers, and matching order rows.
    /// </summary>
    void DrawItemOrdersPane(KitCanvas canvas, PlayerInterface player, MarketBrowserItem item, List<MarketOrderRow> allOrders, UiRect paneR, float s)
    {
        float pad = 10f * s;
        float innerW = paneR.Width - pad * 2f;

        var filtered = _orderSort.Sorted(FilterOrders(allOrders), CompareOrders);

        // Item header (large icon + title + category + order counts + average price on right).
        float headH = 64f * s;
        var headR = new UiRect(paneR.X + pad, paneR.Y + pad, innerW, headH);
        DrawSelectedItemHeader(canvas, player, item, filtered, headR, s);

        // Order type filter pills (All / For sale / Buy orders) + filter textbox.
        float barY = headR.Y + headH + 8f * s;
        float barH = 28f * s;
        DrawOrderToolbar(canvas, new UiRect(paneR.X + pad, barY, innerW, barH), s);

        float headerY = barY + barH + 8f * s;
        float headerH = 24f * s;
        var headerR = new UiRect(paneR.X + pad, headerY, innerW - 10f * s, headerH);
        var cols = ComputeOrderColumns(headerR, s);
        DrawOrderHeaders(canvas, headerR, cols, s);

        float ruleY = headerR.Y + headerH + 4f * s;
        canvas.Rule(paneR.X + pad, ruleY, innerW, soft: true);

        var listArea = new UiRect(paneR.X, ruleY + 4f * s, paneR.Width, MathF.Max(20f, paneR.Y + paneR.Height - (ruleY + 4f * s)));
        DrawOrderList(canvas, player, allOrders.Count, filtered, cols, listArea, s);
    }

    /// <summary>
    /// Draws the selected item's large icon, name, category, sell/buy summary, and right-aligned average price at the top of the right pane.
    /// </summary>
    static void DrawSelectedItemHeader(KitCanvas canvas, PlayerInterface player, MarketBrowserItem item, List<MarketOrderRow> orders, UiRect r,
        float s)
    {
        float iconSz = 56f * s;
        var iconR = new UiRect(r.X, r.Y + (r.Height - iconSz) * 0.5f, iconSz, iconSz);
        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, item.Record, iconR, radius: 3f);
        canvas.Renderer.Rect(iconR, Vector4.Zero, 3f * s, canvas.Tokens.PlateRimSoft, 1f);

        float avgW = DrawAveragePrice(canvas, orders, r, s);
        float textX = iconR.X + iconSz + 12f * s;
        float textW = MathF.Max(40f, r.X + r.Width - textX - avgW - 12f * s);
        float titlePx = 16.5f * s;
        float subPx = 11.5f * s;
        float blockH = canvas.Renderer.LineHeight(titlePx) + 5f * s + canvas.Renderer.LineHeight(subPx);
        float titleY = r.Y + (r.Height - blockH) * 0.5f;
        float subY = titleY + canvas.Renderer.LineHeight(titlePx) + 5f * s;

        canvas.Renderer.DrawText(canvas.Renderer.FitText(item.Name, textW, titlePx), textX, titleY, titlePx, canvas.Tokens.PaperLight);

        float curX = textX;
        string cat = MarketBrowserCatalog.CategoryLabel(item.Category);
        curX += canvas.Renderer.DrawText(cat, curX, subY, subPx, canvas.Tokens.GreyedBright);

        if (item.SellOrders > 0)
        {
            curX += canvas.Renderer.DrawText("  ·  ", curX, subY, subPx, canvas.Tokens.GreyedBright with { W = 0.65f });
            curX += canvas.Renderer.DrawText(Loc.Tr("{1} sell", item.SellOrders), curX, subY, subPx, canvas.Tokens.Good);
        }

        if (item.BuyOrders > 0)
        {
            curX += canvas.Renderer.DrawText("  ·  ", curX, subY, subPx, canvas.Tokens.GreyedBright with { W = 0.65f });
            canvas.Renderer.DrawText(Loc.Tr("{1} buy", item.BuyOrders), curX, subY, subPx, canvas.Tokens.BrassLight);
        }
    }

    /// <summary>
    /// Draws the unit-weighted average price of <paramref name="orders"/> right-aligned in the top-right of <paramref name="r"/> and returns the
    /// horizontal width reserved.
    /// </summary>
    static float DrawAveragePrice(KitCanvas canvas, List<MarketOrderRow> orders, UiRect r, float s)
    {
        long sellSum = 0, sellQty = 0, buySum = 0, buyQty = 0;
        for (int i = 0; i < orders.Count; i++)
        {
            var o = orders[i].Order;
            int qty = o.Permanent ? 1 : Math.Max(1, o.Count);
            if (o.IsBuyOrder)
            {
                buySum += (long)o.Price * qty;
                buyQty += qty;
            }
            else
            {
                sellSum += (long)o.Price * qty;
                sellQty += qty;
            }
        }

        int avgSell = sellQty > 0 ? (int)Math.Round((double)sellSum / sellQty) : 0;
        int avgBuy = buyQty > 0 ? (int)Math.Round((double)buySum / buyQty) : 0;
        bool hasSell = sellQty > 0;
        bool hasBuy = buyQty > 0;

        string label = Loc.Tr("Average price");
        string value = hasSell
            ? "c." + avgSell.ToString("N0", CultureInfo.InvariantCulture)
            : hasBuy
                ? "c." + avgBuy.ToString("N0", CultureInfo.InvariantCulture)
                : "-";
        var valueCol = hasSell
            ? canvas.Tokens.Good
            : hasBuy
                ? canvas.Tokens.BrassLight
                : canvas.Tokens.GreyedBright with { W = 0.65f };

        float lblPx = 10f * s;
        float valPx = 15.5f * s;
        float lblW = canvas.Renderer.MeasureText(label, lblPx, 0.5f * s, uppercase: true);
        float valW = canvas.Renderer.MeasureText(value, valPx);
        float blockW = MathF.Max(lblW, valW);
        float blockH = canvas.Renderer.LineHeight(lblPx) + 4f * s + canvas.Renderer.LineHeight(valPx);
        float rightX = r.X + r.Width - 2f * s;
        float topY = r.Y + (r.Height - blockH) * 0.5f;

        canvas.Renderer.DrawText(label, rightX - lblW, topY, lblPx, canvas.Tokens.GreyedBright, 0.5f * s, uppercase: true);
        canvas.Renderer.DrawText(value, rightX - valW, topY + canvas.Renderer.LineHeight(lblPx) + 4f * s, valPx, valueCol);

        if (hasSell && hasBuy)
        {
            var hitR = new UiRect(rightX - blockW, topY, blockW, blockH);
            if (canvas.Input.PointerIn(hitR))
            {
                canvas.Input.HoveredTooltip = Loc.Tr("For sale") + ": c." + avgSell.ToString("N0", CultureInfo.InvariantCulture)
                    + "\n" + Loc.Tr("Buy orders") + ": c." + avgBuy.ToString("N0", CultureInfo.InvariantCulture);
                canvas.Input.HoveredRect = hitR;
            }
        }

        return blockW;
    }

    /// <summary>
    /// Draws the All / For sale / Buy orders filter pills and the right-pane filter textbox.
    /// </summary>
    void DrawOrderToolbar(KitCanvas canvas, UiRect r, float s)
    {
        float gap = 6f * s;
        float x = r.X;
        ReadOnlySpan<(int Mode, string Label, float W)> pills =
        [
            (0, Loc.Tr("All"), 52f * s),
            (1, Loc.Tr("For sale"), 80f * s),
            (2, Loc.Tr("Buy orders"), 96f * s),
        ];

        for (int i = 0; i < pills.Length; i++)
        {
            var (mode, label, w) = pills[i];
            var btnR = new UiRect(x, r.Y, w, r.Height);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x40u, i), btnR, label, selected: _orderFilterMode == mode, fontSize: 11f,
                uppercase: false))
                _orderFilterMode = mode;

            x += w + gap;
        }

        float searchX = x + 6f * s;
        float searchW = MathF.Max(120f * s, r.X + r.Width - searchX);
        var searchR = new UiRect(searchX, r.Y, searchW, r.Height);
        _orderFilter = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(BaseId + 0x45u), KitMotion.Id(BaseId + 0x46u), searchR, _orderFilter,
            Loc.Tr("Filter shop, town, owner, or quality..."), s);
    }

    /// <summary>
    /// Draws clickable sortable headers for the item orders table.
    /// </summary>
    void DrawOrderHeaders(KitCanvas canvas, UiRect r, OrderColumns cols, float s)
    {
        _orderSort.Header(canvas, KitMotion.Id(BaseId + 0x50u, (int)OrderColumn.Shop),
            new UiRect(cols.ShopX - 4f * s, r.Y, cols.ShopW, r.Height), Loc.Tr("Shop / Town"), OrderColumn.Shop, s);
        _orderSort.Header(canvas, KitMotion.Id(BaseId + 0x50u, (int)OrderColumn.Quality),
            new UiRect(cols.QualityX - 4f * s, r.Y, cols.QualityW, r.Height), Loc.Tr("Quality"), OrderColumn.Quality, s);
        _orderSort.Header(canvas, KitMotion.Id(BaseId + 0x50u, (int)OrderColumn.Quantity),
            new UiRect(cols.QtyX - 4f * s, r.Y, cols.QtyW, r.Height), Loc.Tr("Qty"), OrderColumn.Quantity, s);
        _orderSort.Header(canvas, KitMotion.Id(BaseId + 0x50u, (int)OrderColumn.Price),
            new UiRect(cols.PriceX - 4f * s, r.Y, cols.PriceW, r.Height), Loc.Tr("Price"), OrderColumn.Price, s);
        _orderSort.Header(canvas, KitMotion.Id(BaseId + 0x50u, (int)OrderColumn.Distance),
            new UiRect(cols.DistX - 4f * s, r.Y, cols.DistW, r.Height), Loc.Tr("Distance"), OrderColumn.Distance, s);

        float px = 11f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(Loc.Tr("Actions"), cols.ActionX, ty, px, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);
    }

    /// <summary>
    /// Draws the scrollable list of filtered and sorted orders for the selected item.
    /// </summary>
    void DrawOrderList(KitCanvas canvas, PlayerInterface player, int totalOrderCount, List<MarketOrderRow> rows, OrderColumns cols, UiRect area,
        float s)
    {
        float pad = 10f * s;
        var innerR = new UiRect(area.X + pad, area.Y + 2f * s, area.Width - pad * 2f - 10f * s, MathF.Max(10f, area.Height - pad - 2f * s));
        if (rows.Count == 0)
        {
            float px = 12f * s;
            string empty = totalOrderCount == 0
                ? Loc.Tr("No active orders for this item.")
                : Loc.Tr("No orders match your filter.");
            canvas.Renderer.DrawText(canvas.Renderer.FitText(empty, innerR.Width, px), innerR.X + 2f * s, innerR.Y + 10f * s, px,
                canvas.Tokens.GreyedBright);
            return;
        }

        float rowH = 32f * s;
        float rowGap = 1f * s;
        float contentH = rows.Count * (rowH + rowGap);
        ulong scrollId = KitMotion.Id(BaseId + 0x60u);
        float scroll = canvas.Input.Scroll(scrollId, area, contentH, stepPx: ScrollRows * rowH, viewHeight: innerR.Height, barPadY: 5f * s,
            barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        for (int i = 0; i < rows.Count; i++)
        {
            var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);
            y += rowH + rowGap;
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if ((i & 1) == 1) canvas.Renderer.Rect(rowR, new Vector4(1f, 1f, 1f, 0.025f), 2f);
            DrawOrderRow(canvas, player, rows[i], cols, rowR, i, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, area, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws a single compact one-line sell or buy order row with kind badge, shop/location/owner, quality, quantity, price, camera distance, and
    /// inline action buttons.
    /// </summary>
    void DrawOrderRow(KitCanvas canvas, PlayerInterface player, MarketOrderRow row, OrderColumns cols, UiRect rowR, int index, float s)
    {
        var outpost = row.Outpost;
        var order = row.Order;

        // Compact kind pill + shop / owner on one line.
        float tagPx = 9.5f * s;
        string kindLabel = order.IsBuyOrder ? Loc.Tr("Buy order") : Loc.Tr("For sale");
        float tagW = canvas.Renderer.MeasureText(kindLabel, tagPx) + 8f * s;
        float tagH = 17f * s;
        var tagR = new UiRect(cols.ShopX, rowR.Y + (rowR.Height - tagH) * 0.5f, tagW, tagH);
        var tagCol = order.IsBuyOrder ? canvas.Tokens.BrassLight : canvas.Tokens.Good;
        canvas.Renderer.Rect(tagR, tagCol with { W = 0.14f }, 2f * s, tagCol with { W = 0.48f }, 1f);
        canvas.DrawCenteredText(kindLabel, tagR, tagPx, tagCol);

        string visBadge = outpost.Visibility switch
        {
            OutpostTradeVisibility.AlliesOnly => " [" + Loc.Tr("Allies") + "]",
            OutpostTradeVisibility.Coalition => " [" + Loc.Tr("Coalition") + "]",
            OutpostTradeVisibility.Private => " [" + Loc.Tr("Private") + "]",
            _ => "",
        };
        float px = 11.5f * s;
        float midY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float shopX = tagR.X + tagW + 6f * s;
        float shopW = MathF.Max(20f, cols.ShopX + cols.ShopW - shopX - 6f * s);
        string shopLabel = row.ShopTitle + visBadge + " · " + outpost.OwnerName;
        var titleCol = outpost.Visibility != OutpostTradeVisibility.Everyone ? canvas.Tokens.BrassLight : canvas.Tokens.Main;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(shopLabel, shopW, px), shopX, midY, px, titleCol);

        string qualText = order.QualityTag.Length > 0 ? order.QualityTag : Loc.Tr("Any");
        var qualCol = order.QualityGrade >= 0
            ? MeitouInventoryWindows.ItemQualityColour(order.QualityGrade)
            : canvas.Tokens.GreyedBright with { W = 0.65f };
        canvas.Renderer.DrawText(canvas.Renderer.FitText(qualText, cols.QualityW - 6f * s, px), cols.QualityX, midY, px, qualCol);

        string qtyText = order.Permanent
            ? order.Count < int.MaxValue ? Loc.Tr("Permanent") + " (" + Loc.Tr("x{1}", order.Count) + ")" : Loc.Tr("Permanent")
            : Loc.Tr("x{1}", order.Count);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(qtyText, cols.QtyW - 4f * s, px), cols.QtyX, midY, px, canvas.Tokens.Main);

        string priceText = "c." + order.Price.ToString("N0", CultureInfo.InvariantCulture);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(priceText, cols.PriceW - 6f * s, px), cols.PriceX, midY, px,
            order.IsBuyOrder ? canvas.Tokens.BrassLight : canvas.Tokens.Good);

        string distText = MarketBrowserCatalog.FormatDistance(row.Distance);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(distText, cols.DistW - 6f * s, px), cols.DistX, midY, px, canvas.Tokens.GreyedBright);

        // Inline action buttons: View stock, Pin, Map.
        float btnGap = 4f * s;
        float btnH = 22f * s;
        float btnY = rowR.Y + (rowR.Height - btnH) * 0.5f;
        float mapW = 40f * s;
        float pinW = 48f * s;
        float viewW = MathF.Max(54f * s, cols.ActionW - pinW - mapW - btnGap * 2f);

        var viewR = new UiRect(cols.ActionX, btnY, viewW, btnH);
        string viewTip = Loc.Tr("Open {1} to view all items for sale and buy orders.", row.ShopTitle);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x200u, index), viewR, Loc.Tr("View stock"), fontSize: 9.5f, uppercase: false,
            tooltip: viewTip))
            _dialog.Open(outpost);

        string pinnedItem = order.QualityTag.Length > 0 ? order.ItemName + " [" + order.QualityTag + "]" : order.ItemName;
        bool pinned = player.WorldMap.IsMarketOutpostPinned(outpost);
        string coordsTip = Loc.Tr("Location: X {1}, Z {2}. Toggle map pin for {3}.",
            (int)MathF.Round(outpost.Position.X), (int)MathF.Round(outpost.Position.Z), outpost.OutpostName);
        var pinR = new UiRect(viewR.X + viewW + btnGap, btnY, pinW, btnH);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x300u, index), pinR, pinned ? Loc.Tr("Pinned") : Loc.Tr("Pin"), selected: pinned,
            fontSize: 9.5f, uppercase: false, tooltip: coordsTip))
            player.WorldMap.ToggleMarketOutpostPin(outpost, pinnedItem);

        var mapR = new UiRect(pinR.X + pinW + btnGap, btnY, mapW, btnH);
        string mapTip = Loc.Tr("Pin and center the Map on {1}.", outpost.OutpostName);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x400u, index), mapR, Loc.Tr("Map"), fontSize: 9.5f, uppercase: false, tooltip: mapTip))
            player.WorldMap.FocusMarketOutpost(outpost, pinnedItem);

        if (canvas.Input.HoveredTooltip is null && canvas.Input.PointerIn(rowR))
        {
            canvas.Input.HoveredTooltip = row.ShopTitle + " (" + row.ShopSubtitle + ")\n" + OrderTooltip(order);
            canvas.Input.HoveredRect = rowR;
        }
    }

    /// <summary>
    /// Draws the Houses right-hand pane with header, filter textbox, sortable headers (including camera distance), and house rows.
    /// </summary>
    void DrawHousesPane(KitCanvas canvas, PlayerInterface player, int viewerFaction, IReadOnlyList<HouseMarketListing> listings, Vector3 camTarget,
        UiRect paneR, float s)
    {
        float pad = 10f * s;
        float innerW = paneR.Width - pad * 2f;

        float barH = 30f * s;
        var barR = new UiRect(paneR.X + pad, paneR.Y + pad, innerW, barH);
        DrawHousesToolbar(canvas, listings.Count, barR, s);

        float headerY = barR.Y + barH + 8f * s;
        float headerH = 24f * s;
        var headerR = new UiRect(paneR.X + pad, headerY, innerW - 10f * s, headerH);
        var cols = ComputeHouseColumns(headerR, s);
        DrawHouseHeaders(canvas, headerR, cols, s);

        float ruleY = headerR.Y + headerH + 4f * s;
        canvas.Rule(paneR.X + pad, ruleY, innerW, soft: true);

        var rows = _houseSort.Sorted(MarketBrowserCatalog.BuildHouses(listings, camTarget, _orderFilter), CompareHouses);
        var listArea = new UiRect(paneR.X, ruleY + 4f * s, paneR.Width, MathF.Max(20f, paneR.Y + paneR.Height - (ruleY + 4f * s)));
        var innerR = new UiRect(listArea.X + pad, listArea.Y + 2f * s, listArea.Width - pad * 2f - 10f * s,
            MathF.Max(10f, listArea.Height - pad - 2f * s));

        if (rows.Count == 0)
        {
            float px = 12f * s;
            string empty = listings.Count == 0
                ? Loc.Tr("No houses are currently listed for sale.")
                : Loc.Tr("No houses match your filter.");
            canvas.Renderer.DrawText(canvas.Renderer.FitText(empty, innerR.Width, px), innerR.X + 2f * s, innerR.Y + 10f * s, px,
                canvas.Tokens.GreyedBright);
            return;
        }

        float rowH = 34f * s;
        float contentH = rows.Count * rowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x70u);
        float scroll = canvas.Input.Scroll(scrollId, listArea, contentH, stepPx: ScrollRows * rowH, viewHeight: innerR.Height, barPadY: 5f * s,
            barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        for (int i = 0; i < rows.Count; i++)
        {
            var rowR = new UiRect(innerR.X, y, innerR.Width, rowH);
            y += rowH;
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if ((i & 1) == 1) canvas.Renderer.Rect(rowR, new Vector4(1f, 1f, 1f, 0.025f), 2f);
            DrawHouseRow(canvas, player, viewerFaction, rows[i], cols, rowR, i, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, listArea, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws the Houses pane title, count, and filter textbox.
    /// </summary>
    void DrawHousesToolbar(KitCanvas canvas, int count, UiRect r, float s)
    {
        float searchW = MathF.Min(280f * s, r.Width * 0.44f);
        float titlePx = 14.5f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(titlePx)) * 0.5f;
        float titleEnd = canvas.Renderer.DrawText(Loc.Tr("Houses"), r.X, ty, titlePx, canvas.Tokens.PaperLight);

        float subPx = 11.5f * s;
        float subY = r.Y + (r.Height - canvas.Renderer.LineHeight(subPx)) * 0.5f;
        string summary = "  ·  " + Loc.Tr("{1} listed", count);
        canvas.Renderer.DrawText(summary, r.X + titleEnd, subY, subPx, count > 0 ? canvas.Tokens.Good : canvas.Tokens.GreyedBright);

        var searchR = new UiRect(r.X + r.Width - searchW, r.Y + 1f * s, searchW, r.Height - 2f * s);
        _orderFilter = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(BaseId + 0x45u), KitMotion.Id(BaseId + 0x46u), searchR, _orderFilter,
            Loc.Tr("Filter house, town, or owner..."), s);
    }

    /// <summary>
    /// Draws clickable sortable headers for the houses table.
    /// </summary>
    void DrawHouseHeaders(KitCanvas canvas, UiRect r, HouseColumns cols, float s)
    {
        float px = 11f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;

        HouseHeader(canvas, HouseColumn.Name, Loc.Tr("House"), cols.ItemX, cols.TypeX, r, s);
        HouseHeader(canvas, HouseColumn.Type, Loc.Tr("Type"), cols.TypeX, cols.PriceX, r, s);
        HouseHeader(canvas, HouseColumn.Price, Loc.Tr("Price"), cols.PriceX, cols.OutpostX, r, s);
        HouseHeader(canvas, HouseColumn.Location, Loc.Tr("Location"), cols.OutpostX, cols.OwnerX, r, s);
        HouseHeader(canvas, HouseColumn.Owner, Loc.Tr("Owner"), cols.OwnerX, cols.DistX, r, s);
        HouseHeader(canvas, HouseColumn.Distance, Loc.Tr("Distance"), cols.DistX, cols.PinX, r, s);
        canvas.Renderer.DrawText(Loc.Tr("Actions"), cols.PinX, ty, px, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);
    }

    /// <summary>
    /// Draws one clickable house sort header from <paramref name="x"/> to <paramref name="end"/>.
    /// </summary>
    void HouseHeader(KitCanvas canvas, HouseColumn column, string label, float x, float end, UiRect r, float s)
    {
        var headerR = new UiRect(x - 4f * s, r.Y, MathF.Max(10f, end - x), r.Height);
        _houseSort.Header(canvas, KitMotion.Id(BaseId + 0x80u, (int)column), headerR, label, column, s);
    }

    /// <summary>
    /// Draws a single listed house row with building icon, type, price, town, owner, camera distance, and Buy/Unlist, Show, and Map buttons.
    /// </summary>
    static void DrawHouseRow(KitCanvas canvas, PlayerInterface player, int viewerFaction, MarketHouseRow row, HouseColumns cols, UiRect rowR,
        int index, float s)
    {
        var house = row.House;
        if (!string.IsNullOrEmpty(house.BuildingRecord))
        {
            var iconR = new UiRect(cols.IconX, rowR.Y + (rowR.Height - cols.IconSize) * 0.5f, cols.IconSize, cols.IconSize);
            MeitouPanelHelpers.TryDrawBuildingIcon(canvas, player, house.BuildingRecord, iconR, radius: 2f * s);
        }

        float px = 11.5f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;

        float nameW = MathF.Max(20f, cols.TypeX - cols.ItemX - 6f * s);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(house.Name, nameW, px), cols.ItemX, ty, px, canvas.Tokens.Main);

        string kind = house.Rent ? Loc.Tr("For rent") : Loc.Tr("House");
        canvas.Renderer.DrawText(canvas.Renderer.FitText(kind, cols.PriceX - cols.TypeX - 6f * s, px), cols.TypeX, ty, px, canvas.Tokens.Good);

        string priceText = PropertyGifts.PriceText(house);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(priceText, cols.OutpostX - cols.PriceX - 6f * s, px), cols.PriceX, ty, px,
            canvas.Tokens.Main);

        canvas.Renderer.DrawText(canvas.Renderer.FitText(house.TownName, cols.OwnerX - cols.OutpostX - 6f * s, px), cols.OutpostX, ty, px,
            canvas.Tokens.Main);

        canvas.Renderer.DrawText(canvas.Renderer.FitText(house.SellerName, cols.DistX - cols.OwnerX - 6f * s, px), cols.OwnerX, ty, px,
            canvas.Tokens.GreyedBright);

        string distText = MarketBrowserCatalog.FormatDistance(row.Distance);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(distText, cols.PinX - cols.DistX - 6f * s, px), cols.DistX, ty, px,
            canvas.Tokens.GreyedBright);

        var actR = new UiRect(cols.PinX, rowR.Y + 7f * s, cols.PinBtnW, rowR.Height - 14f * s);
        if (house.SellerFaction == viewerFaction)
        {
            string tip = PropertyGifts.UnlistTip(house);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x500u, index), actR, Loc.Tr("Unlist"), fontSize: 10f, uppercase: false, tooltip: tip))
                PropertyGifts.UnlistHouse(player, house.Building);
        }
        else
        {
            string tip = PropertyGifts.TakeTip(house) + "\n\n" + PropertyGifts.PreviewText(house.Preview);
            string take = house.Rent ? Loc.Tr("Rent") : Loc.Tr("Buy");
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x500u, index), actR, take, fontSize: 10f, uppercase: false, tooltip: tip))
                PropertyGifts.ConfirmBuyListed(player, house);
        }

        bool inRange = player.Session.Camera.InRange(house.Position);
        var showR = new UiRect(cols.ShowBtnX, rowR.Y + 7f * s, cols.ShowBtnW, rowR.Height - 14f * s);
        string showTip = inRange
            ? Loc.Tr("Fly the camera to {1} and select it.", house.Name)
            : Loc.Tr("Out of camera range.");
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x600u, index), showR, Loc.Tr("Show"), disabled: !inRange, fontSize: 10f, uppercase: false,
            tooltip: showTip))
            PropertyGifts.FocusListedHouse(player, house);
        if (!inRange && canvas.Input.PointerIn(showR))
        {
            canvas.Input.HoveredTooltip = showTip;
            canvas.Input.HoveredRect = showR;
        }

        var mapR = new UiRect(cols.MapBtnX, rowR.Y + 7f * s, cols.MapBtnW, rowR.Height - 14f * s);
        string focusName = house.TownName.Length > 0 ? house.TownName : house.Name;
        string mapTip = Loc.Tr("Center the Map on {1}.", focusName);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x700u, index), mapR, Loc.Tr("Map"), fontSize: 10f, uppercase: false, tooltip: mapTip))
            player.WorldMap.FocusWorldPosition(house.Position);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Resolves the display title, subtitle, and town flag for <paramref name="outpost"/>, enriching town shops with custom building names from
    /// <paramref name="playerShops"/> when available.
    /// </summary>
    internal static (string Title, string Subtitle, bool IsTown) DescribeListing(MarketOutpostListing outpost,
        IReadOnlyList<PlayerShopListing> playerShops)
    {
        if (outpost.OutpostNumber > 0)
            return (outpost.OutpostName, Loc.Tr("Town") + " · " + outpost.OwnerName, true);

        if (outpost.OutpostNumber < 0)
        {
            string? singleShopName = null;
            int shopMatches = 0;
            for (int i = 0; i < playerShops.Count; i++)
            {
                var shop = playerShops[i];
                if (shop.OwnerFaction != outpost.OwnerFaction || shop.Town != outpost.OutpostNumber) continue;

                shopMatches++;
                singleShopName = shop.Name;
            }

            if (shopMatches == 1 && !string.IsNullOrEmpty(singleShopName)
                && !string.Equals(singleShopName, outpost.OutpostName, StringComparison.OrdinalIgnoreCase))
                return (singleShopName, Loc.Tr("Player shop") + " · " + outpost.OutpostName + " · " + outpost.OwnerName, false);
        }

        return (outpost.OutpostName, Loc.Tr("Player shop") + " · " + outpost.OwnerName, false);
    }

    /// <summary>
    /// Formats a compact quantity label for <paramref name="order"/> (handling permanent buy orders without showing sentinel counts).
    /// </summary>
    internal static string FormatOrderQuantity(MarketOrderEntry order)
    {
        if (order.Permanent)
        {
            return order.Count < int.MaxValue
                ? Loc.Tr("Permanent") + " (" + Loc.Tr("x{1}", order.Count) + ")"
                : Loc.Tr("Permanent");
        }

        return order.IsBuyOrder
            ? "x " + order.Count.ToString(CultureInfo.InvariantCulture)
            : "(" + Loc.Tr("x{1}", order.Count) + ")";
    }

    /// <summary>
    /// Formats a tooltip describing one market order's item name, quality, shop building, kind, price, and quantity.
    /// </summary>
    internal static string OrderTooltip(MarketOrderEntry order)
    {
        string name = order.QualityTag.Length > 0 ? order.ItemName + " [" + order.QualityTag + "]" : order.ItemName;
        if (order.ShopName.Length > 0) name += " · " + order.ShopName;

        string kind = order.IsBuyOrder ? Loc.Tr("Buy order") : Loc.Tr("For sale");
        string qty = FormatOrderQuantity(order);
        return name + "\n" + kind + ": c." + order.Price.ToString("N0", CultureInfo.InvariantCulture) + " " + qty;
    }

    /// <summary>
    /// Keeps selection valid, auto-selects when the left-pane search narrows to a single result, and picks an initial item or Houses when nothing
    /// is selected yet.
    /// </summary>
    void ResolveSelection(List<MarketCategoryGroup> groups, Dictionary<string, MarketBrowserItem> itemsById,
        IReadOnlyList<HouseMarketListing> houses)
    {
        string needle = _itemSearch.Trim();
        if (needle.Length > 0 && TryAutoSelectSingleResult(groups, houses, needle)) return;

        if (_housesSelected) return;

        if (_selectedItem.Length > 0 && itemsById.ContainsKey(_selectedItem)) return;

        _selectedItem = "";
        if (groups.Count > 0 && groups[0].Items.Count > 0)
            _selectedItem = groups[0].Items[0].Record;
        else if (houses.Count > 0)
            _housesSelected = true;
    }

    /// <summary>
    /// Selects the sole matching result (either Houses or one item) when <paramref name="needle"/> yields exactly one entry in the left browser.
    /// </summary>
    bool TryAutoSelectSingleResult(List<MarketCategoryGroup> groups, IReadOnlyList<HouseMarketListing> houses, string needle)
    {
        bool showHouses = ShouldShowHousesEntry(houses, needle);
        int itemCount = 0;
        string singleItem = "";

        for (int i = 0; i < groups.Count; i++)
        {
            var items = groups[i].Items;
            itemCount += items.Count;
            if (itemCount > 1) return false;
            if (items.Count == 1) singleItem = items[0].Record;
        }

        int total = itemCount + (showHouses ? 1 : 0);
        if (total != 1) return false;

        if (showHouses)
        {
            _housesSelected = true;
            _selectedItem = "";
        }
        else
        {
            _housesSelected = false;
            _selectedItem = singleItem;
        }

        return true;
    }

    /// <summary>
    /// Whether the special Houses category row is visible for the current search text.
    /// </summary>
    static bool ShouldShowHousesEntry(IReadOnlyList<HouseMarketListing> houses, string needle)
    {
        if (needle.Length == 0) return true;
        if (Loc.Tr("Houses").Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;

        for (int i = 0; i < houses.Count; i++)
        {
            if (MarketBrowserCatalog.MatchesHouse(houses[i], needle)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="category"/> is currently expanded in the left-hand item browser.
    /// </summary>
    bool IsCategoryExpanded(MarketCategory category, bool searching) =>
        searching || _expandedCategories.Contains(category);

    /// <summary>
    /// Toggles the expanded state of <paramref name="category"/>.
    /// </summary>
    void ToggleCategory(MarketCategory category)
    {
        if (!_expandedCategories.Add(category)) _expandedCategories.Remove(category);
    }

    /// <summary>
    /// Flattens visible categories and expanded items into a single list for virtualized scrolling.
    /// </summary>
    List<BrowserRow> FlattenBrowserRows(List<MarketCategoryGroup> groups, bool searching)
    {
        var rows = new List<BrowserRow>();
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            bool expanded = IsCategoryExpanded(g.Category, searching);
            rows.Add(new(true, g.Category, g.Items.Count, expanded, default));
            if (!expanded) continue;

            for (int j = 0; j < g.Items.Count; j++)
                rows.Add(new(false, g.Category, 0, false, g.Items[j]));
        }

        return rows;
    }

    /// <summary>
    /// Filters <paramref name="orders"/> by <see cref="_orderFilterMode"/> and <see cref="_orderFilter"/>.
    /// </summary>
    List<MarketOrderRow> FilterOrders(List<MarketOrderRow> orders)
    {
        if (orders.Count == 0) return [];

        string needle = _orderFilter.Trim();
        var result = new List<MarketOrderRow>(orders.Count);
        for (int i = 0; i < orders.Count; i++)
        {
            var row = orders[i];
            if (_orderFilterMode == 1 && row.Order.IsBuyOrder) continue;
            if (_orderFilterMode == 2 && !row.Order.IsBuyOrder) continue;

            if (needle.Length > 0 && !MatchesOrderFilter(row, needle)) continue;

            result.Add(row);
        }

        return result;
    }

    /// <summary>
    /// Returns whether <paramref name="row"/> matches <paramref name="needle"/> on shop, location, owner, or quality.
    /// </summary>
    static bool MatchesOrderFilter(MarketOrderRow row, string needle) =>
        row.ShopTitle.Contains(needle, StringComparison.OrdinalIgnoreCase)
        || row.ShopSubtitle.Contains(needle, StringComparison.OrdinalIgnoreCase)
        || row.Outpost.OutpostName.Contains(needle, StringComparison.OrdinalIgnoreCase)
        || row.Outpost.OwnerName.Contains(needle, StringComparison.OrdinalIgnoreCase)
        || row.Order.QualityTag.Contains(needle, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Computes proportional column bounds for the item orders table inside <paramref name="r"/>.
    /// </summary>
    static OrderColumns ComputeOrderColumns(UiRect r, float s)
    {
        float actionW = MathF.Min(164f * s, r.Width * 0.24f);
        float actionX = r.X + r.Width - actionW;
        float leftW = MathF.Max(220f * s, actionX - r.X - 8f * s);

        float qualityW = MathF.Max(92f * s, leftW * 0.19f);
        float qtyW = MathF.Max(42f * s, leftW * 0.085f);
        float priceW = MathF.Max(70f * s, leftW * 0.14f);
        float distW = MathF.Max(60f * s, leftW * 0.12f);
        float shopW = MathF.Max(110f * s, leftW - qualityW - qtyW - priceW - distW);

        float shopX = r.X;
        float qualityX = shopX + shopW;
        float qtyX = qualityX + qualityW;
        float priceX = qtyX + qtyW;
        float distX = priceX + priceW;
        return new(shopX, shopW, qualityX, qualityW, qtyX, qtyW, priceX, priceW, distX, distW, actionX, actionW);
    }

    /// <summary>
    /// Computes proportional column bounds for the houses table inside <paramref name="r"/>.
    /// </summary>
    static HouseColumns ComputeHouseColumns(UiRect r, float s)
    {
        float mapBtnW = 44f * s;
        float showBtnW = 48f * s;
        float pinBtnW = 54f * s;
        float gap = 4f * s;
        float mapBtnX = r.X + r.Width - mapBtnW;
        float showBtnX = mapBtnX - gap - showBtnW;
        float pinX = showBtnX - gap - pinBtnW;
        float leftW = MathF.Max(200f * s, pinX - r.X - 8f * s);

        float iconX = r.X;
        float iconSize = 26f * s;
        float itemX = iconX + iconSize + 6f * s;
        float typeX = MathF.Max(itemX + 44f * s, r.X + leftW * 0.25f);
        float priceX = r.X + leftW * 0.37f;
        float outpostX = r.X + leftW * 0.52f;
        float ownerX = r.X + leftW * 0.70f;
        float distX = r.X + leftW * 0.86f;
        return new(iconX, iconSize, itemX, typeX, priceX, outpostX, ownerX, distX, pinX, pinBtnW, showBtnX, showBtnW, mapBtnX, mapBtnW);
    }

    /// <summary>
    /// Comparison of two item order rows by <paramref name="column"/>, smallest first.
    /// </summary>
    static Comparison<MarketOrderRow> CompareOrders(OrderColumn column) => column switch
    {
        OrderColumn.Quality => (a, b) => a.Order.QualityGrade.CompareTo(b.Order.QualityGrade) is var c && c != 0
            ? c
            : StringComparer.OrdinalIgnoreCase.Compare(a.Order.QualityTag, b.Order.QualityTag),
        OrderColumn.Quantity => (a, b) => a.Order.Count.CompareTo(b.Order.Count),
        OrderColumn.Price => (a, b) => a.Order.Price.CompareTo(b.Order.Price),
        OrderColumn.Distance => (a, b) => a.Distance.CompareTo(b.Distance),
        _ => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.ShopTitle, b.ShopTitle),
    };

    /// <summary>
    /// Comparison of two house listings by <paramref name="column"/>, smallest first.
    /// </summary>
    static Comparison<MarketHouseRow> CompareHouses(HouseColumn column) => column switch
    {
        HouseColumn.Type => (a, b) => a.House.Rent.CompareTo(b.House.Rent),
        HouseColumn.Price => (a, b) => a.House.Price.CompareTo(b.House.Price),
        HouseColumn.Location => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.House.TownName, b.House.TownName),
        HouseColumn.Owner => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.House.SellerName, b.House.SellerName),
        HouseColumn.Distance => (a, b) => a.Distance.CompareTo(b.Distance),
        _ => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.House.Name, b.House.Name),
    };

    #endregion
}
