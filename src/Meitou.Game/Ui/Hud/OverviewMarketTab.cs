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
/// Overview Market tab for the Meitou UI (<see cref="MarketTab.Index"/>): lists every visible player outpost's buy orders, items for sale, and
/// player-listed town houses across the world with item icons, location, owner faction, visibility tag, live search, kind filters, map focus, and
/// direct house purchases.
/// </summary>
internal sealed class OverviewMarketTab
{
    #region State

    /// <summary>
    /// Base widget id for Market tab controls.
    /// </summary>
    const uint BaseId = 0x7600u;

    /// <summary>
    /// Current filter mode: 0 = All, 1 = Buy orders only, 2 = For sale only, 3 = Houses only.
    /// </summary>
    int _filterMode;

    /// <summary>
    /// Live search query filtering item/house name, outpost/town name, or owner faction name.
    /// </summary>
    string _search = "";

    /// <summary>
    /// One flattened market order row bound to its outpost listing.
    /// </summary>
    readonly record struct FlatRow(MarketOutpostListing Outpost, MarketOrderEntry Order);

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the Market tab inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (!MarketTab.Available(snapshot)) return;

        var houses = CollectMatchingHouses(snapshot.HouseListings);
        var rows = CollectMatchingRows(snapshot.MarketListings, out int outpostCount);

        float barH = 30f * s;
        DrawTopBar(canvas, new UiRect(r.X, r.Y, r.Width, barH), rows.Count, outpostCount, houses.Count, s);

        var wellR = new UiRect(r.X, r.Y + barH + 10f * s, r.Width, MathF.Max(40f, r.Height - barH - 10f * s));
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        float headerH = 24f * s;
        var headerR = new UiRect(wellR.X + pad, wellR.Y + 6f * s, wellR.Width - pad * 2f - 10f * s, headerH);
        DrawColumnHeaders(canvas, headerR, s);

        float ruleY = headerR.Y + headerH + 4f * s;
        canvas.Rule(wellR.X + pad, ruleY, wellR.Width - pad * 2f, soft: true);

        var listArea = new UiRect(wellR.X, ruleY + 4f * s, wellR.Width, MathF.Max(20f, wellR.Y + wellR.Height - (ruleY + 4f * s)));
        DrawCombinedList(canvas, player, snapshot.Viewer.Faction, listArea, houses, rows, s);
    }

    /// <summary>
    /// Draws the top toolbar: live search box, All / Buy orders / For sale / Houses filter pills, and listing count summary.
    /// </summary>
    void DrawTopBar(KitCanvas canvas, UiRect r, int orderCount, int outpostCount, int houseCount, float s)
    {
        float searchW = MathF.Min(300f * s, r.Width * 0.30f);
        var searchR = new UiRect(r.X, r.Y + 2f * s, searchW, r.Height - 4f * s);
        _search = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(BaseId + 1u), KitMotion.Id(BaseId + 2u), searchR, _search,
            Loc.Tr("Search item, outpost, or owner..."), s);

        float gap = 6f * s;
        float x = searchR.X + searchR.Width + 12f * s;
        ReadOnlySpan<(int Mode, string Label, float W)> filters =
        [
            (0, Loc.Tr("All"), 60f * s),
            (1, Loc.Tr("Buy orders"), 98f * s),
            (2, Loc.Tr("For sale"), 84f * s),
            (3, Loc.Tr("Houses"), 78f * s),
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
                ? Loc.Tr("{1} orders, {2} houses", orderCount, houseCount)
                : Loc.Tr("{1} orders across {2} outposts", orderCount, outpostCount);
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
    /// Draws aligned column headers for the market table.
    /// </summary>
    void DrawColumnHeaders(KitCanvas canvas, UiRect r, float s)
    {
        var cols = ComputeColumns(r, s);
        float px = 11f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var col = canvas.Tokens.BrassLight;

        canvas.Renderer.DrawText(_filterMode == 3 ? Loc.Tr("House") : Loc.Tr("Item"), cols.ItemX, ty, px, col, 0.7f * s, uppercase: true);
        canvas.Renderer.DrawText(Loc.Tr("Type"), cols.TypeX, ty, px, col, 0.7f * s, uppercase: true);
        canvas.Renderer.DrawText(Loc.Tr("Price / Qty"), cols.PriceX, ty, px, col, 0.7f * s, uppercase: true);
        canvas.Renderer.DrawText(_filterMode == 3 ? Loc.Tr("Location") : Loc.Tr("Outpost"), cols.OutpostX, ty, px, col, 0.7f * s, uppercase: true);
        canvas.Renderer.DrawText(Loc.Tr("Owner"), cols.OwnerX, ty, px, col, 0.7f * s, uppercase: true);
        canvas.Renderer.DrawText(Loc.Tr("Map"), cols.PinX, ty, px, col, 0.7f * s, uppercase: true);
    }

    /// <summary>
    /// Draws the scrollable list of matching house listings and shop orders.
    /// </summary>
    void DrawCombinedList(KitCanvas canvas, PlayerInterface player, int viewerFaction, UiRect area, List<HouseMarketListing> houses,
        List<FlatRow> rows, float s)
    {
        float pad = 10f * s;
        var innerR = new UiRect(area.X + pad, area.Y + 2f * s, area.Width - pad * 2f - 10f * s, MathF.Max(10f, area.Height - pad - 2f * s));
        int total = houses.Count + rows.Count;
        if (total == 0)
        {
            float px = 12.5f * s;
            float ty = innerR.Y + 12f * s;
            string empty = _filterMode == 3
                ? Loc.Tr("No houses are currently listed for sale.")
                : Loc.Tr("No visible shop orders or listings right now. Open a Shop Counter at an outpost to list items or post buy orders.");
            canvas.Renderer.DrawText(canvas.Renderer.FitText(empty, innerR.Width, px), innerR.X, ty, px, canvas.Tokens.GreyedBright);
            return;
        }

        float rowH = 38f * s;
        float contentH = total * rowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x10u);
        float scroll = canvas.Input.Scroll(scrollId, area, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);
        var cols = ComputeColumns(innerR, s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < total; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if ((i & 1) == 1) canvas.Renderer.Rect(rowR, new Vector4(1f, 1f, 1f, 0.025f), 2f);
            if (i < houses.Count) DrawHouseRow(canvas, player, viewerFaction, houses[i], cols, rowR, i, s);
            else DrawOrderRow(canvas, player, rows[i - houses.Count], cols, rowR, i - houses.Count, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, area, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws a single listed town house row with Buy/Unlist and Map focus buttons.
    /// </summary>
    static void DrawHouseRow(KitCanvas canvas, PlayerInterface player, int viewerFaction, HouseMarketListing house, Columns cols, UiRect rowR,
        int index, float s)
    {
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

        var mapR = new UiRect(cols.MapBtnX, rowR.Y + 5f * s, cols.MapBtnW, rowR.Height - 10f * s);
        string focusName = house.TownName.Length > 0 ? house.TownName : house.Name;
        string mapTip = Loc.Tr("Center the Map on {1}.", focusName);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x700u, index), mapR, Loc.Tr("Map"), fontSize: 10.5f, uppercase: false, tooltip: mapTip))
            player.WorldMap.FocusWorldPosition(house.Position);
    }

    /// <summary>
    /// Draws a single market order row with item icon, kind tag, price/quantity, outpost name, owner, and Pin / Map buttons.
    /// </summary>
    static void DrawOrderRow(KitCanvas canvas, PlayerInterface player, FlatRow row, Columns cols, UiRect rowR, int index, float s)
    {
        var order = row.Order;
        var outpost = row.Outpost;
        float px = 12f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;

        // Item icon + name
        float iconSz = 28f * s;
        var iconR = new UiRect(cols.ItemX, rowR.Y + (rowR.Height - iconSz) * 0.5f, iconSz, iconSz);
        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, order.ItemRecord, iconR, radius: 2f);

        float nameX = cols.ItemX + iconSz + 8f * s;
        float nameW = MathF.Max(20f, cols.TypeX - nameX - 8f * s);
        string itemText = order.QualityTag.Length > 0 ? order.ItemName + " [" + order.QualityTag + "]" : order.ItemName;
        var itemCol = order.QualityGrade >= 0 ? MeitouInventoryWindows.ItemQualityColour(order.QualityGrade) : canvas.Tokens.Main;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(itemText, nameW, px), nameX, ty, px, itemCol);

        // Type (Buy order vs For sale)
        string typeText = order.IsBuyOrder ? Loc.Tr("Buy order") : Loc.Tr("For sale");
        var typeCol = order.IsBuyOrder ? canvas.Tokens.BrassLight : canvas.Tokens.Good;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(typeText, cols.PriceX - cols.TypeX - 6f * s, px), cols.TypeX, ty, px, typeCol);

        // Price and quantity
        string priceText = order.IsBuyOrder
            ? "c." + order.Price.ToString("N0", CultureInfo.InvariantCulture) + " x " + order.Count.ToString(CultureInfo.InvariantCulture)
            : "c." + order.Price.ToString("N0", CultureInfo.InvariantCulture) + " (" + Loc.Tr("x{1}", order.Count) + ")";
        canvas.Renderer.DrawText(canvas.Renderer.FitText(priceText, cols.OutpostX - cols.PriceX - 6f * s, px), cols.PriceX, ty, px,
            canvas.Tokens.Main);

        // Outpost name + Allies-only tag
        string outpostText = outpost.Visibility == OutpostTradeVisibility.AlliesOnly
            ? outpost.OutpostName + " [" + Loc.Tr("Allies") + "]"
            : outpost.OutpostName;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(outpostText, cols.OwnerX - cols.OutpostX - 8f * s, px), cols.OutpostX, ty, px,
            outpost.Visibility == OutpostTradeVisibility.AlliesOnly ? canvas.Tokens.BrassLight : canvas.Tokens.Main);

        // Owner faction name
        canvas.Renderer.DrawText(canvas.Renderer.FitText(outpost.OwnerName, cols.PinX - cols.OwnerX - 8f * s, px), cols.OwnerX, ty, px,
            canvas.Tokens.GreyedBright);

        // Pin toggle + View on map buttons
        bool pinned = player.WorldMap.IsMarketOutpostPinned(outpost);
        string coordsTip = Loc.Tr("Location: X {1}, Z {2}. Toggle map pin for {3}.",
            (int)MathF.Round(outpost.Position.X), (int)MathF.Round(outpost.Position.Z), outpost.OutpostName);
        var pinR = new UiRect(cols.PinX, rowR.Y + 5f * s, cols.PinBtnW, rowR.Height - 10f * s);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x100u, index), pinR, pinned ? Loc.Tr("Pinned") : Loc.Tr("Pin"), selected: pinned,
            fontSize: 10.5f, uppercase: false, tooltip: coordsTip))
            player.WorldMap.ToggleMarketOutpostPin(outpost);

        var mapR = new UiRect(cols.MapBtnX, rowR.Y + 5f * s, cols.MapBtnW, rowR.Height - 10f * s);
        string mapTip = Loc.Tr("Pin and center the Map on {1}.", outpost.OutpostName);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x300u, index), mapR, Loc.Tr("Map"), fontSize: 10.5f, uppercase: false, tooltip: mapTip))
            player.WorldMap.FocusMarketOutpost(outpost);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Column X offsets and button widths for the Market orders table.
    /// </summary>
    readonly record struct Columns(float ItemX, float TypeX, float PriceX, float OutpostX, float OwnerX, float PinX, float PinBtnW, float MapBtnX,
        float MapBtnW);

    /// <summary>
    /// Computes proportional table column bounds inside <paramref name="r"/>.
    /// </summary>
    static Columns ComputeColumns(UiRect r, float s)
    {
        float mapBtnW = 50f * s;
        float pinBtnW = 68f * s;
        float gap = 5f * s;
        float mapBtnX = r.X + r.Width - mapBtnW;
        float pinX = mapBtnX - gap - pinBtnW;
        float leftW = MathF.Max(200f * s, pinX - r.X - 10f * s);

        float itemX = r.X;
        float typeX = itemX + leftW * 0.30f;
        float priceX = itemX + leftW * 0.43f;
        float outpostX = itemX + leftW * 0.60f;
        float ownerX = itemX + leftW * 0.82f;
        return new(itemX, typeX, priceX, outpostX, ownerX, pinX, pinBtnW, mapBtnX, mapBtnW);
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

    /// <summary>
    /// Flattens and filters visible outpost listings by the active kind filter and search text.
    /// </summary>
    List<FlatRow> CollectMatchingRows(IReadOnlyList<MarketOutpostListing> listings, out int outpostCount)
    {
        outpostCount = 0;
        if (_filterMode == 3) return [];

        var result = new List<FlatRow>();
        var matchedOutposts = new HashSet<(int, int, string)>();
        string needle = _search.Trim();

        for (int i = 0; i < listings.Count; i++)
        {
            var outpost = listings[i];
            bool outpostMatches = needle.Length == 0
                || outpost.OutpostName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || outpost.OwnerName.Contains(needle, StringComparison.OrdinalIgnoreCase);

            foreach (var order in outpost.Orders)
            {
                if (_filterMode == 1 && !order.IsBuyOrder) continue;
                if (_filterMode == 2 && order.IsBuyOrder) continue;
                if (!outpostMatches && !order.ItemName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    && !order.QualityTag.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    continue;

                result.Add(new(outpost, order));
                matchedOutposts.Add((outpost.OwnerFaction, outpost.OutpostNumber, outpost.OutpostName));
            }
        }

        outpostCount = matchedOutposts.Count;
        return result;
    }

    #endregion
}
