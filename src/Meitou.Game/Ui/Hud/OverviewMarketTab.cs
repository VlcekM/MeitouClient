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
/// Overview Market tab for the Meitou UI (<see cref="MarketTab.Index"/>): lists every visible player shop and town across the world with
/// up-to-10 item icon previews for both For sale and Buy orders, a button opening <see cref="MarketShopDialog"/> to inspect full stock, map
/// pin/focus buttons, live search, kind filters, and player-listed town houses.
/// </summary>
internal sealed class OverviewMarketTab
{
    #region State

    /// <summary>
    /// Base widget id for Market tab controls.
    /// </summary>
    const uint BaseId = 0x7600u;

    /// <summary>
    /// Maximum number of item icons previewed per category (For sale and Buy orders) on each shop or town row.
    /// </summary>
    const int MaxPreviewIcons = 10;

    /// <summary>
    /// How many house rows one notch of the mouse wheel scrolls the list.
    /// </summary>
    const float ScrollRows = 3f;

    /// <summary>
    /// Modal dialog inspecting the full For sale and Buy order lists of a selected shop or town.
    /// </summary>
    readonly MarketShopDialog _dialog = new();

    /// <summary>
    /// Current filter mode: 0 = All, 1 = Player shops only, 2 = Towns only, 3 = Houses only.
    /// </summary>
    int _filterMode;

    /// <summary>
    /// Live search query filtering shop/town name, owner faction name, item name, or house name.
    /// </summary>
    string _search = "";

    /// <summary>
    /// One matched player shop or town entry with its partitioned For sale and Buy orders.
    /// </summary>
    readonly record struct ShopRow(MarketOutpostListing Outpost, string Title, string Subtitle, bool IsTown,
        List<MarketOrderEntry> SaleOrders, List<MarketOrderEntry> BuyOrders);

    /// <summary>
    /// The sortable columns of the shops and towns table.
    /// </summary>
    enum ShopColumn
    {
        /// <summary>
        /// The shop's or town's title.
        /// </summary>
        Name,

        /// <summary>
        /// How many items are for sale.
        /// </summary>
        ForSale,

        /// <summary>
        /// How many buy orders are posted.
        /// </summary>
        BuyOrders,
    }

    /// <summary>
    /// The sortable columns of the houses table.
    /// </summary>
    enum HouseColumn
    {
        /// <summary>
        /// The house's name.
        /// </summary>
        Name,

        /// <summary>
        /// For sale or for rent.
        /// </summary>
        Type,

        /// <summary>
        /// The asking price (a day's rent for a house for rent).
        /// </summary>
        Price,

        /// <summary>
        /// The town the house stands in.
        /// </summary>
        Location,

        /// <summary>
        /// The selling faction's name.
        /// </summary>
        Owner,
    }

    /// <summary>
    /// The shops and towns table's sort, by its clickable headers.
    /// </summary>
    readonly TableSort<ShopColumn> _shopSort = new();

    /// <summary>
    /// The houses table's sort, by its clickable headers.
    /// </summary>
    readonly TableSort<HouseColumn> _houseSort = new();

    #endregion

    #region Drawing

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

        var shops = _shopSort.Sorted(CollectMatchingShops(snapshot.MarketListings, snapshot.PlayerShops), CompareShops);
        var houses = _houseSort.Sorted(CollectMatchingHouses(snapshot.HouseListings), CompareHouses);

        float barH = 30f * s;
        DrawTopBar(canvas, new UiRect(r.X, r.Y, r.Width, barH), shops.Count, houses.Count, s);

        var wellR = new UiRect(r.X, r.Y + barH + 10f * s, r.Width, MathF.Max(40f, r.Height - barH - 10f * s));
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        float headerH = 24f * s;
        var headerR = new UiRect(wellR.X + pad, wellR.Y + 6f * s, wellR.Width - pad * 2f - 10f * s, headerH);
        if (_filterMode == 3 || (shops.Count == 0 && houses.Count > 0)) DrawHouseHeaders(canvas, headerR, s);
        else DrawShopHeaders(canvas, headerR, s);

        float ruleY = headerR.Y + headerH + 4f * s;
        canvas.Rule(wellR.X + pad, ruleY, wellR.Width - pad * 2f, soft: true);

        var listArea = new UiRect(wellR.X, ruleY + 4f * s, wellR.Width, MathF.Max(20f, wellR.Y + wellR.Height - (ruleY + 4f * s)));
        DrawCombinedList(canvas, player, snapshot.Viewer.Faction, listArea, shops, houses, s);
    }

    /// <summary>
    /// Draws the modal shop stock detail dialog over <paramref name="bounds"/> when open.
    /// </summary>
    public void DrawDialog(KitCanvas canvas, PlayerInterface player, UiRect bounds, float s) =>
        _dialog.Draw(canvas, player, bounds, s);

    /// <summary>
    /// Draws the top toolbar: live search box, All / Player shops / Towns / Houses filter pills, and listing count summary.
    /// </summary>
    void DrawTopBar(KitCanvas canvas, UiRect r, int shopCount, int houseCount, float s)
    {
        float searchW = MathF.Min(300f * s, r.Width * 0.30f);
        var searchR = new UiRect(r.X, r.Y + 2f * s, searchW, r.Height - 4f * s);
        _search = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(BaseId + 1u), KitMotion.Id(BaseId + 2u), searchR, _search,
            Loc.Tr("Search shop, town, item, or owner..."), s);

        float gap = 6f * s;
        float x = searchR.X + searchR.Width + 12f * s;
        ReadOnlySpan<(int Mode, string Label, float W)> filters =
        [
            (0, Loc.Tr("All"), 56f * s),
            (1, Loc.Tr("Player shops"), 106f * s),
            (2, Loc.Tr("Towns"), 72f * s),
            (3, Loc.Tr("Houses"), 74f * s),
        ];

        for (int i = 0; i < filters.Length; i++)
        {
            var (mode, label, w) = filters[i];
            var btnR = new UiRect(x, r.Y + 2f * s, w, r.Height - 4f * s);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 10u, i), btnR, label, selected: _filterMode == mode, fontSize: 11f, uppercase: false))
                _filterMode = mode;

            x += w + gap;
        }

        string summary = _filterMode == 3
            ? Loc.Tr("{1} houses for sale", houseCount)
            : houseCount > 0
                ? Loc.Tr("{1} shops & towns, {2} houses", shopCount, houseCount)
                : Loc.Tr("{1} shops & towns", shopCount);
        float px = 11.5f * s;
        float sumW = canvas.Renderer.MeasureText(summary, px);
        float sumX = r.X + r.Width - sumW;
        if (sumX > x + 10f * s)
        {
            float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
            canvas.Renderer.DrawText(summary, sumX, ty, px, canvas.Tokens.GreyedBright);
        }
    }

    /// <summary>
    /// Draws aligned column headers for the player shops and towns table, all but Actions sorting it when clicked.
    /// </summary>
    void DrawShopHeaders(KitCanvas canvas, UiRect r, float s)
    {
        var cols = ComputeShopColumns(r, s);
        float px = 11f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float gap = cols.SaleX - cols.InfoX - cols.InfoW;

        ShopHeader(canvas, ShopColumn.Name, Loc.Tr("Shop / Town"), new UiRect(cols.InfoX, r.Y, cols.InfoW, r.Height), s);
        ShopHeader(canvas, ShopColumn.ForSale, Loc.Tr("For sale"), new UiRect(cols.SaleX - 4f * s, r.Y, cols.PreviewW + gap, r.Height), s,
            canvas.Tokens.Good);
        ShopHeader(canvas, ShopColumn.BuyOrders, Loc.Tr("Buy orders"), new UiRect(cols.BuyX - 4f * s, r.Y, cols.PreviewW + gap, r.Height), s);
        canvas.Renderer.DrawText(Loc.Tr("Actions"), cols.ActionX, ty, px, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);
    }

    /// <summary>
    /// Draws the clickable header of the shops table's <paramref name="column"/>.
    /// </summary>
    void ShopHeader(KitCanvas canvas, ShopColumn column, string label, UiRect r, float s, Vector4? restInk = null) =>
        _shopSort.Header(canvas, KitMotion.Id(BaseId + 0x900u, (int)column), r, label, column, s, restInk);

    /// <summary>
    /// Draws aligned column headers for the houses table, all but Actions sorting it when clicked. Each header's text starts at its column's
    /// (<see cref="KitCanvas.SortHeader"/> indents it by 4 px).
    /// </summary>
    void DrawHouseHeaders(KitCanvas canvas, UiRect r, float s)
    {
        var cols = ComputeHouseColumns(r, s);
        float px = 11f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;

        HouseHeader(canvas, HouseColumn.Name, Loc.Tr("House"), cols.ItemX, cols.TypeX, r, s);
        HouseHeader(canvas, HouseColumn.Type, Loc.Tr("Type"), cols.TypeX, cols.PriceX, r, s);
        HouseHeader(canvas, HouseColumn.Price, Loc.Tr("Price / Qty"), cols.PriceX, cols.OutpostX, r, s);
        HouseHeader(canvas, HouseColumn.Location, Loc.Tr("Location"), cols.OutpostX, cols.OwnerX, r, s);
        HouseHeader(canvas, HouseColumn.Owner, Loc.Tr("Owner"), cols.OwnerX, cols.PinX, r, s);
        canvas.Renderer.DrawText(Loc.Tr("Actions"), cols.PinX, ty, px, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);
    }

    /// <summary>
    /// Draws the clickable header of the houses table's <paramref name="column"/>, from <paramref name="x"/> to <paramref name="end"/>.
    /// </summary>
    void HouseHeader(KitCanvas canvas, HouseColumn column, string label, float x, float end, UiRect r, float s)
    {
        var headerR = new UiRect(x - 4f * s, r.Y, MathF.Max(10f, end - x), r.Height);
        _houseSort.Header(canvas, KitMotion.Id(BaseId + 0x980u, (int)column), headerR, label, column, s);
    }

    /// <summary>
    /// Draws the scrollable list of matching player shops, towns, and listed houses.
    /// </summary>
    void DrawCombinedList(KitCanvas canvas, PlayerInterface player, int viewerFaction, UiRect area, List<ShopRow> shops,
        List<HouseMarketListing> houses, float s)
    {
        float pad = 10f * s;
        var innerR = new UiRect(area.X + pad, area.Y + 2f * s, area.Width - pad * 2f - 10f * s, MathF.Max(10f, area.Height - pad - 2f * s));
        if (shops.Count == 0 && houses.Count == 0)
        {
            float px = 12.5f * s;
            float ty = innerR.Y + 12f * s;
            string empty = _filterMode == 3
                ? Loc.Tr("No houses are currently listed for sale.")
                : Loc.Tr("No visible player shops or towns right now. Open a Shop Counter to list items or post buy orders.");
            canvas.Renderer.DrawText(canvas.Renderer.FitText(empty, innerR.Width, px), innerR.X, ty, px, canvas.Tokens.GreyedBright);
            return;
        }

        float shopRowH = 74f * s;
        float houseHeaderH = shops.Count > 0 && houses.Count > 0 ? 30f * s : 0f;
        float houseRowH = 38f * s;
        float contentH = shops.Count * shopRowH + houseHeaderH + houses.Count * houseRowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x10u);
        float scroll = canvas.Input.Scroll(scrollId, area, contentH, stepPx: ScrollRows * houseRowH, viewHeight: innerR.Height, barPadY: 5f * s,
            barHitW: 14f * s);
        var shopCols = ComputeShopColumns(innerR, s);
        var houseCols = ComputeHouseColumns(innerR, s);

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;

        for (int i = 0; i < shops.Count; i++)
        {
            var rowR = new UiRect(innerR.X, y, innerR.Width, shopRowH);
            y += shopRowH;
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if ((i & 1) == 1) canvas.Renderer.Rect(rowR, new Vector4(1f, 1f, 1f, 0.025f), 2f);
            DrawShopRow(canvas, player, shops[i], shopCols, rowR, i, s);
        }

        if (houseHeaderH > 0f)
        {
            var secR = new UiRect(innerR.X, y + 4f * s, innerR.Width, houseHeaderH - 4f * s);
            if (secR.Y + secR.Height >= innerR.Y && secR.Y <= innerR.Y + innerR.Height) DrawHouseHeaders(canvas, secR, s);
            y += houseHeaderH;
        }

        for (int i = 0; i < houses.Count; i++)
        {
            var rowR = new UiRect(innerR.X, y, innerR.Width, houseRowH);
            y += houseRowH;
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if ((i & 1) == 1) canvas.Renderer.Rect(rowR, new Vector4(1f, 1f, 1f, 0.025f), 2f);
            DrawHouseRow(canvas, player, viewerFaction, houses[i], houseCols, rowR, i, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, area, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws a single player shop or town row with title, type/owner subtitle, up-to-10 item icon previews for For sale and Buy orders, and
    /// View stock / Pin / Map buttons.
    /// </summary>
    void DrawShopRow(KitCanvas canvas, PlayerInterface player, ShopRow row, ShopColumns cols, UiRect rowR, int index, float s)
    {
        var outpost = row.Outpost;
        float topPad = 8f * s;

        // Shop or town name + visibility tag and subtitle.
        string visBadge = outpost.Visibility switch
        {
            OutpostTradeVisibility.AlliesOnly => " [" + Loc.Tr("Allies") + "]",
            OutpostTradeVisibility.Coalition => " [" + Loc.Tr("Coalition") + "]",
            OutpostTradeVisibility.Private => " [" + Loc.Tr("Private") + "]",
            _ => "",
        };
        string title = row.Title + visBadge;
        float titlePx = 13f * s;
        var titleCol = outpost.Visibility != OutpostTradeVisibility.Everyone ? canvas.Tokens.BrassLight : canvas.Tokens.Main;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(title, cols.InfoW, titlePx), cols.InfoX + 4f * s, rowR.Y + topPad + 2f * s, titlePx,
            titleCol);

        float subPx = 11f * s;
        float subY = rowR.Y + topPad + canvas.Renderer.LineHeight(titlePx) + 6f * s;
        var subCol = row.IsTown ? canvas.Tokens.BrassLight with { W = 0.85f } : canvas.Tokens.GreyedBright;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(row.Subtitle, cols.InfoW, subPx), cols.InfoX + 4f * s, subY, subPx, subCol);

        // Icon preview strips (up to 10 items each) for For sale and Buy orders.
        DrawPreviewStrip(canvas, player, row.SaleOrders, isBuyOrder: false,
            new UiRect(cols.SaleX, rowR.Y + topPad, cols.PreviewW, rowR.Height - topPad * 2f), s);
        DrawPreviewStrip(canvas, player, row.BuyOrders, isBuyOrder: true,
            new UiRect(cols.BuyX, rowR.Y + topPad, cols.PreviewW, rowR.Height - topPad * 2f), s);

        // Action buttons: View stock (opens dialog), Pin, and Map.
        float btnGap = 5f * s;
        float viewH = 26f * s;
        var viewR = new UiRect(cols.ActionX, rowR.Y + topPad, cols.ActionW, viewH);
        string viewTip = Loc.Tr("Open {1} to view all items for sale and buy orders.", row.Title);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x050u, index), viewR, Loc.Tr("View stock"), fontSize: 10.5f, uppercase: false,
            tooltip: viewTip))
            _dialog.Open(outpost);

        float subBtnY = viewR.Y + viewH + 5f * s;
        float subBtnH = 24f * s;
        float halfW = (cols.ActionW - btnGap) * 0.5f;

        bool pinned = player.WorldMap.IsMarketOutpostPinned(outpost);
        string coordsTip = Loc.Tr("Location: X {1}, Z {2}. Toggle map pin for {3}.",
            (int)MathF.Round(outpost.Position.X), (int)MathF.Round(outpost.Position.Z), outpost.OutpostName);
        var pinR = new UiRect(cols.ActionX, subBtnY, halfW, subBtnH);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x100u, index), pinR, pinned ? Loc.Tr("Pinned") : Loc.Tr("Pin"), selected: pinned,
            fontSize: 10f, uppercase: false, tooltip: coordsTip))
            player.WorldMap.ToggleMarketOutpostPin(outpost);

        var mapR = new UiRect(cols.ActionX + halfW + btnGap, subBtnY, halfW, subBtnH);
        string mapTip = Loc.Tr("Pin and center the Map on {1}.", outpost.OutpostName);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x300u, index), mapR, Loc.Tr("Map"), fontSize: 10f, uppercase: false, tooltip: mapTip))
            player.WorldMap.FocusMarketOutpost(outpost);
    }

    /// <summary>
    /// Draws a category count caption and up to <see cref="MaxPreviewIcons"/> item icon slots inside <paramref name="r"/>.
    /// </summary>
    static void DrawPreviewStrip(KitCanvas canvas, PlayerInterface player, List<MarketOrderEntry> orders, bool isBuyOrder, UiRect r, float s)
    {
        float lblPx = 10.5f * s;
        float lblH = canvas.Renderer.LineHeight(lblPx);
        int shown = Math.Min(orders.Count, MaxPreviewIcons);
        int extra = orders.Count - shown;
        string countText = orders.Count == 0
            ? isBuyOrder ? Loc.Tr("No buy orders.") : Loc.Tr("Nothing for sale.")
            : extra > 0
                ? orders.Count.ToString(CultureInfo.InvariantCulture) + " (+" + extra.ToString(CultureInfo.InvariantCulture) + ")"
                : orders.Count.ToString(CultureInfo.InvariantCulture);
        var countCol = orders.Count == 0
            ? canvas.Tokens.GreyedBright with { W = 0.65f }
            : isBuyOrder ? canvas.Tokens.BrassLight : canvas.Tokens.Good;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(countText, r.Width, lblPx), r.X, r.Y, lblPx, countCol);

        if (shown == 0) return;

        float iconGap = 3f * s;
        float availH = MathF.Max(16f * s, r.Height - lblH - 5f * s);
        float maxIconW = (r.Width - (MaxPreviewIcons - 1) * iconGap) / MaxPreviewIcons;
        float iconSz = MathF.Floor(MathF.Min(28f * s, MathF.Min(availH, maxIconW)));
        float iconY = r.Y + lblH + 5f * s + (availH - iconSz) * 0.5f;

        for (int i = 0; i < shown; i++)
        {
            var order = orders[i];
            var slotR = new UiRect(r.X + i * (iconSz + iconGap), iconY, iconSz, iconSz);
            MeitouPanelHelpers.TryDrawItemIcon(canvas, player, order.ItemRecord, slotR, radius: 2f);
            if (order.QualityGrade >= 0)
            {
                var rim = MeitouInventoryWindows.ItemQualityColour(order.QualityGrade) with { W = 0.72f };
                canvas.Renderer.Rect(slotR, Vector4.Zero, 2f * s, rim, 1f);
            }

            if (canvas.Input.PointerIn(slotR))
            {
                canvas.Input.HoveredTooltip = OrderTooltip(order);
                canvas.Input.HoveredRect = slotR;
            }
        }
    }

    /// <summary>
    /// Draws a single listed town house row with its building icon, details, Buy/Unlist, Show (camera focus when in range), and Map focus buttons.
    /// </summary>
    static void DrawHouseRow(KitCanvas canvas, PlayerInterface player, int viewerFaction, HouseMarketListing house, HouseColumns cols,
        UiRect rowR, int index, float s)
    {
        if (!string.IsNullOrEmpty(house.BuildingRecord))
        {
            var iconR = new UiRect(cols.IconX, rowR.Y + (rowR.Height - cols.IconSize) * 0.5f, cols.IconSize, cols.IconSize);
            MeitouPanelHelpers.TryDrawBuildingIcon(canvas, player, house.BuildingRecord, iconR, radius: 2f * s);
        }

        float px = 12f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;

        float nameW = MathF.Max(20f, cols.TypeX - cols.ItemX - 8f * s);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(house.Name, nameW, px), cols.ItemX, ty, px, canvas.Tokens.Main);

        string kind = house.Rent ? Loc.Tr("For rent") : Loc.Tr("House");
        canvas.Renderer.DrawText(canvas.Renderer.FitText(kind, cols.PriceX - cols.TypeX - 6f * s, px), cols.TypeX, ty, px, canvas.Tokens.Good);

        string priceText = PropertyGifts.PriceText(house);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(priceText, cols.OutpostX - cols.PriceX - 6f * s, px), cols.PriceX, ty, px,
            canvas.Tokens.Main);

        canvas.Renderer.DrawText(canvas.Renderer.FitText(house.TownName, cols.OwnerX - cols.OutpostX - 8f * s, px), cols.OutpostX, ty, px,
            canvas.Tokens.Main);

        canvas.Renderer.DrawText(canvas.Renderer.FitText(house.SellerName, cols.PinX - cols.OwnerX - 8f * s, px), cols.OwnerX, ty, px,
            canvas.Tokens.GreyedBright);

        var actR = new UiRect(cols.PinX, rowR.Y + 5f * s, cols.PinBtnW, rowR.Height - 10f * s);
        if (house.SellerFaction == viewerFaction)
        {
            string tip = PropertyGifts.UnlistTip(house);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x500u, index), actR, Loc.Tr("Unlist"), fontSize: 10.5f, uppercase: false, tooltip: tip))
                PropertyGifts.UnlistHouse(player, house.Building);
        }
        else
        {
            string tip = PropertyGifts.TakeTip(house) + "\n\n" + PropertyGifts.PreviewText(house.Preview);
            string take = house.Rent ? Loc.Tr("Rent") : Loc.Tr("Buy");
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x500u, index), actR, take, fontSize: 10.5f, uppercase: false, tooltip: tip))
                PropertyGifts.ConfirmBuyListed(player, house);
        }

        bool inRange = player.Session.Camera.InRange(house.Position);
        var showR = new UiRect(cols.ShowBtnX, rowR.Y + 5f * s, cols.ShowBtnW, rowR.Height - 10f * s);
        string showTip = inRange
            ? Loc.Tr("Fly the camera to {1} and select it.", house.Name)
            : Loc.Tr("Out of camera range.");
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x600u, index), showR, Loc.Tr("Show"), disabled: !inRange, fontSize: 10.5f, uppercase: false,
            tooltip: showTip))
            PropertyGifts.FocusListedHouse(player, house);
        if (!inRange && canvas.Input.PointerIn(showR))
        {
            canvas.Input.HoveredTooltip = showTip;
            canvas.Input.HoveredRect = showR;
        }

        var mapR = new UiRect(cols.MapBtnX, rowR.Y + 5f * s, cols.MapBtnW, rowR.Height - 10f * s);
        string focusName = house.TownName.Length > 0 ? house.TownName : house.Name;
        string mapTip = Loc.Tr("Center the Map on {1}.", focusName);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x700u, index), mapR, Loc.Tr("Map"), fontSize: 10.5f, uppercase: false, tooltip: mapTip))
            player.WorldMap.FocusWorldPosition(house.Position);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Column X offsets and widths for the player shops and towns table.
    /// </summary>
    readonly record struct ShopColumns(float InfoX, float InfoW, float SaleX, float BuyX, float PreviewW, float ActionX, float ActionW);

    /// <summary>
    /// Column X offsets, icon slot geometry, and button widths for the Houses table.
    /// </summary>
    readonly record struct HouseColumns(float IconX, float IconSize, float ItemX, float TypeX, float PriceX, float OutpostX, float OwnerX,
        float PinX, float PinBtnW, float ShowBtnX, float ShowBtnW, float MapBtnX, float MapBtnW);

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
    /// Formats a tooltip describing one market order's item name, quality, kind, price, and quantity.
    /// </summary>
    internal static string OrderTooltip(MarketOrderEntry order)
    {
        string name = order.QualityTag.Length > 0 ? order.ItemName + " [" + order.QualityTag + "]" : order.ItemName;
        string kind = order.IsBuyOrder ? Loc.Tr("Buy order") : Loc.Tr("For sale");
        string qty = order.IsBuyOrder
            ? "x " + order.Count.ToString(CultureInfo.InvariantCulture)
            : "(" + Loc.Tr("x{1}", order.Count) + ")";
        return name + "\n" + kind + ": c." + order.Price.ToString("N0", CultureInfo.InvariantCulture) + " " + qty;
    }

    /// <summary>
    /// Computes proportional column bounds for the player shops and towns table inside <paramref name="r"/>.
    /// </summary>
    static ShopColumns ComputeShopColumns(UiRect r, float s)
    {
        float gap = 12f * s;
        float actionW = MathF.Min(156f * s, r.Width * 0.16f);
        float actionX = r.X + r.Width - actionW;
        float availW = MathF.Max(200f * s, actionX - r.X - gap);

        float infoW = MathF.Max(130f * s, availW * 0.27f);
        float previewW = MathF.Max(80f * s, (availW - infoW - gap * 2f) * 0.5f);
        float saleX = r.X + infoW + gap;
        float buyX = saleX + previewW + gap;
        return new(r.X, infoW, saleX, buyX, previewW, actionX, actionW);
    }

    /// <summary>
    /// Computes proportional table column bounds for house listings inside <paramref name="r"/>.
    /// </summary>
    static HouseColumns ComputeHouseColumns(UiRect r, float s)
    {
        float mapBtnW = 50f * s;
        float showBtnW = 54f * s;
        float pinBtnW = 68f * s;
        float gap = 5f * s;
        float mapBtnX = r.X + r.Width - mapBtnW;
        float showBtnX = mapBtnX - gap - showBtnW;
        float pinX = showBtnX - gap - pinBtnW;
        float leftW = MathF.Max(200f * s, pinX - r.X - 10f * s);

        float iconX = r.X;
        float iconSize = 28f * s;
        float itemX = iconX + iconSize + 8f * s;
        float typeX = MathF.Max(itemX + 48f * s, r.X + leftW * 0.30f);
        float priceX = r.X + leftW * 0.43f;
        float outpostX = r.X + leftW * 0.60f;
        float ownerX = r.X + leftW * 0.82f;
        return new(iconX, iconSize, itemX, typeX, priceX, outpostX, ownerX, pinX, pinBtnW, showBtnX, showBtnW, mapBtnX, mapBtnW);
    }

    /// <summary>
    /// Filters visible player shops and towns by the active kind filter and search text.
    /// </summary>
    List<ShopRow> CollectMatchingShops(IReadOnlyList<MarketOutpostListing> listings, IReadOnlyList<PlayerShopListing> playerShops)
    {
        if (_filterMode == 3 || listings.Count == 0) return [];

        string needle = _search.Trim();
        var result = new List<ShopRow>(listings.Count);

        for (int i = 0; i < listings.Count; i++)
        {
            var outpost = listings[i];
            var (title, subtitle, isTown) = DescribeListing(outpost, playerShops);
            if (_filterMode == 1 && isTown) continue;
            if (_filterMode == 2 && !isTown) continue;

            if (needle.Length > 0 && !MatchesQuery(outpost, title, subtitle, needle)) continue;

            var sale = new List<MarketOrderEntry>();
            var buy = new List<MarketOrderEntry>();
            for (int j = 0; j < outpost.Orders.Count; j++)
            {
                var order = outpost.Orders[j];
                if (order.IsBuyOrder) buy.Add(order);
                else sale.Add(order);
            }

            result.Add(new(outpost, title, subtitle, isTown, sale, buy));
        }

        return result;
    }

    /// <summary>
    /// The comparison of two shop rows by <paramref name="column"/>, smallest first.
    /// </summary>
    static Comparison<ShopRow> CompareShops(ShopColumn column) => column switch
    {
        ShopColumn.ForSale => (a, b) => a.SaleOrders.Count.CompareTo(b.SaleOrders.Count),
        ShopColumn.BuyOrders => (a, b) => a.BuyOrders.Count.CompareTo(b.BuyOrders.Count),
        _ => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title),
    };

    /// <summary>
    /// The comparison of two house listings by <paramref name="column"/>, smallest first (Type: for sale before for rent).
    /// </summary>
    static Comparison<HouseMarketListing> CompareHouses(HouseColumn column) => column switch
    {
        HouseColumn.Type => (a, b) => a.Rent.CompareTo(b.Rent),
        HouseColumn.Price => (a, b) => a.Price.CompareTo(b.Price),
        HouseColumn.Location => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.TownName, b.TownName),
        HouseColumn.Owner => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.SellerName, b.SellerName),
        _ => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name),
    };

    /// <summary>
    /// Returns whether <paramref name="outpost"/> or any of its orders matches <paramref name="needle"/>.
    /// </summary>
    static bool MatchesQuery(MarketOutpostListing outpost, string title, string subtitle, string needle)
    {
        if (title.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || subtitle.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || outpost.OutpostName.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || outpost.OwnerName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            return true;

        for (int i = 0; i < outpost.Orders.Count; i++)
        {
            var o = outpost.Orders[i];
            if (o.ItemName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || o.QualityTag.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Filters open house listings by the active kind filter and search text.
    /// </summary>
    List<HouseMarketListing> CollectMatchingHouses(IReadOnlyList<HouseMarketListing> listings)
    {
        if (_filterMode is 1 or 2 || listings.Count == 0) return [];

        string needle = _search.Trim();
        var result = new List<HouseMarketListing>(listings.Count);
        for (int i = 0; i < listings.Count; i++)
        {
            var house = listings[i];
            if (needle.Length > 0
                && !house.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !house.TownName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !house.SellerName.Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;

            result.Add(house);
        }

        return result;
    }

    #endregion
}
