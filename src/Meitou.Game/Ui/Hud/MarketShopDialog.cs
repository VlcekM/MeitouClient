using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Modal dialog opened from <see cref="OverviewMarketTab"/> showing everything a player shop or town sells and buys, with item icons,
/// quality badges, prices, quantities, live item search, and map pin/focus actions.
/// </summary>
internal sealed class MarketShopDialog
{
    #region State

    /// <summary>
    /// Base widget id for shop detail dialog controls.
    /// </summary>
    const uint BaseId = 0x7680u;

    /// <summary>
    /// Stable identity key for the currently inspected listing, or <see langword="null"/> when closed.
    /// </summary>
    (int OwnerFaction, int OutpostNumber, string OutpostName)? _selected;

    /// <summary>
    /// Live item search query inside the dialog.
    /// </summary>
    string _search = "";

    /// <summary>
    /// Pop-in animation progress (<c>0..1</c>).
    /// </summary>
    float _openProgress;

    #endregion

    #region Lifecycle

    /// <summary>
    /// Whether the shop stock dialog is currently open.
    /// </summary>
    public bool IsOpen => _selected is not null;

    /// <summary>
    /// Opens the dialog for <paramref name="listing"/>.
    /// </summary>
    public void Open(MarketOutpostListing listing)
    {
        _selected = (listing.OwnerFaction, listing.OutpostNumber, listing.OutpostName);
        _search = "";
        _openProgress = 0f;
    }

    /// <summary>
    /// Closes the dialog.
    /// </summary>
    public void Close()
    {
        _selected = null;
        _search = "";
        _openProgress = 0f;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the modal shop stock dialog centered inside <paramref name="bounds"/> when open.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect bounds, float s)
    {
        if (_selected is not { } key) return;

        var snapshot = player.Session.CurrentSnapshot;
        var listing = FindListing(snapshot.MarketListings, key);
        if (listing is null)
        {
            Close();
            return;
        }

        _openProgress = canvas.Motion.Advance(_openProgress, 0.14f);
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);

        // Dim the overview window behind the dialog; clicking the scrim dismisses it.
        canvas.Renderer.Rect(bounds, UiTokens.Rgba(8, 6, 5, 0.56f * ease), canvas.Tokens.RadiusWindow * s);

        float w = MathF.Min(bounds.Width - 44f * s, 960f * s);
        float h = MathF.Min(bounds.Height - 40f * s, 570f * s);
        float slideY = (1f - ease) * 14f * s;
        var winR = new UiRect(
            MathF.Round(bounds.X + (bounds.Width - w) * 0.5f),
            MathF.Round(bounds.Y + (bounds.Height - h) * 0.5f + slideY),
            MathF.Round(w),
            MathF.Round(h));

        if (canvas.Input.LeftJustPressed && bounds.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y)
            && !winR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
        {
            Close();
            return;
        }

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-45f, -25f));

        float pad = 12f * s;
        float innerW = winR.Width - pad * 2f;
        var (title, subtitle, _) = OverviewMarketTab.DescribeListing(listing, snapshot.PlayerShops);
        if (listing.Visibility == OutpostTradeVisibility.AlliesOnly) title += " [" + Loc.Tr("Allies") + "]";
        else if (listing.Visibility == OutpostTradeVisibility.Coalition) title += " [" + Loc.Tr("Coalition") + "]";
        else if (listing.Visibility == OutpostTradeVisibility.Private) title += " [" + Loc.Tr("Private") + "]";

        float headH = 38f * s;
        var headR = new UiRect(winR.X + pad, winR.Y + pad, innerW, headH);
        if (DrawHeader(canvas, title, headR, s))
        {
            canvas.Renderer.PopOpacity();
            Close();
            return;
        }

        float barY = headR.Y + headH + 10f * s;
        float barH = 30f * s;
        var barR = new UiRect(winR.X + pad, barY, innerW, barH);
        if (DrawToolbar(canvas, player, listing, subtitle, barR, s))
        {
            canvas.Renderer.PopOpacity();
            Close();
            return;
        }

        float colsY = barR.Y + barH + 10f * s;
        float colsH = MathF.Max(80f * s, winR.Y + winR.Height - pad - colsY);
        float colGap = 12f * s;
        float colW = (innerW - colGap) * 0.5f;

        var (saleOrders, buyOrders) = PartitionOrders(listing.Orders, _search.Trim());
        DrawOrderColumn(canvas, player, Loc.Tr("For sale"), canvas.Tokens.Good, saleOrders, isBuyOrder: false, title,
            new UiRect(winR.X + pad, colsY, colW, colsH), BaseId + 0x100u, s);
        DrawOrderColumn(canvas, player, Loc.Tr("Buy orders"), canvas.Tokens.BrassLight, buyOrders, isBuyOrder: true, title,
            new UiRect(winR.X + pad + colW + colGap, colsY, colW, colsH), BaseId + 0x200u, s);

        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// Draws the folded parchment header with title and close button; returns <see langword="true"/> when closed.
    /// </summary>
    static bool DrawHeader(KitCanvas canvas, string title, UiRect headR, float s)
    {
        canvas.PaperCard(headR, 4f, dropShadow: false);

        float closeSz = 24f * s;
        var closeR = new UiRect(headR.X + headR.Width - closeSz - 7f * s, headR.Y + (headR.Height - closeSz) * 0.5f, closeSz, closeSz);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 1u), closeR, "x", fontSize: 12f, uppercase: false))
            return true;

        float padX = 14f * s;
        float availW = closeR.X - headR.X - padX - 10f * s;
        float titlePx = 15.5f * s;
        string fitted = canvas.Renderer.FitText(title, availW, titlePx, 0.7f * s, uppercase: true);
        float ty = headR.Y + (headR.Height - canvas.Renderer.LineHeight(titlePx)) * 0.5f;
        canvas.Renderer.DrawText(fitted, headR.X + padX, ty, titlePx, canvas.Tokens.Secondary, 0.7f * s);
        return false;
    }

    /// <summary>
    /// Draws the shop metadata strip, item search box, and Pin/Map buttons; returns <see langword="true"/> if Map focus closed the dialog.
    /// </summary>
    bool DrawToolbar(KitCanvas canvas, PlayerInterface player, MarketOutpostListing listing, string subtitle, UiRect r, float s)
    {
        float mapW = 54f * s;
        float pinW = 72f * s;
        float gap = 6f * s;
        float mapX = r.X + r.Width - mapW;
        float pinX = mapX - gap - pinW;
        float searchW = MathF.Min(230f * s, r.Width * 0.28f);
        float searchX = pinX - 10f * s - searchW;

        float infoW = MathF.Max(60f * s, searchX - r.X - 10f * s);
        string coords = "X " + ((int)MathF.Round(listing.Position.X)).ToString(CultureInfo.InvariantCulture)
            + ", Z " + ((int)MathF.Round(listing.Position.Z)).ToString(CultureInfo.InvariantCulture);
        string meta = subtitle + "  ·  " + coords;
        float px = 12f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(meta, infoW, px), r.X + 2f * s, ty, px, canvas.Tokens.GreyedBright);

        var searchR = new UiRect(searchX, r.Y + 2f * s, searchW, r.Height - 4f * s);
        _search = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(BaseId + 2u), KitMotion.Id(BaseId + 3u), searchR, _search,
            Loc.Tr("Search items..."), s);

        bool pinned = player.WorldMap.IsMarketOutpostPinned(listing);
        string coordsTip = Loc.Tr("Location: X {1}, Z {2}. Toggle map pin for {3}.",
            (int)MathF.Round(listing.Position.X), (int)MathF.Round(listing.Position.Z), listing.OutpostName);
        var pinR = new UiRect(pinX, r.Y + 2f * s, pinW, r.Height - 4f * s);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 4u), pinR, pinned ? Loc.Tr("Pinned") : Loc.Tr("Pin"), selected: pinned,
            fontSize: 10.5f, uppercase: false, tooltip: coordsTip))
            player.WorldMap.ToggleMarketOutpostPin(listing);

        var mapR = new UiRect(mapX, r.Y + 2f * s, mapW, r.Height - 4f * s);
        string mapTip = Loc.Tr("Pin and center the Map on {1}.", listing.OutpostName);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 5u), mapR, Loc.Tr("Map"), fontSize: 10.5f, uppercase: false, tooltip: mapTip))
        {
            player.WorldMap.FocusMarketOutpost(listing);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Draws one scrollable category panel (either For sale or Buy orders) inside <paramref name="r"/>.
    /// </summary>
    void DrawOrderColumn(KitCanvas canvas, PlayerInterface player, string heading, Vector4 headingCol, List<MarketOrderEntry> orders,
        bool isBuyOrder, string listingTitle, UiRect r, uint scrollBaseId, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, r, 4f);

        float pad = 10f * s;
        float headerH = 24f * s;
        var headerR = new UiRect(r.X + pad, r.Y + 6f * s, r.Width - pad * 2f, headerH);
        float hPx = 11.5f * s;
        float hTy = headerR.Y + (headerH - canvas.Renderer.LineHeight(hPx)) * 0.5f;
        string headerText = heading + " (" + orders.Count.ToString(CultureInfo.InvariantCulture) + ")";
        canvas.Renderer.DrawText(headerText, headerR.X, hTy, hPx, headingCol, 0.7f * s, uppercase: true);

        float ruleY = headerR.Y + headerH + 4f * s;
        canvas.Rule(r.X + pad, ruleY, r.Width - pad * 2f, soft: true);

        var listArea = new UiRect(r.X, ruleY + 4f * s, r.Width, MathF.Max(20f, r.Y + r.Height - (ruleY + 4f * s)));
        var innerR = new UiRect(listArea.X + pad, listArea.Y + 2f * s, listArea.Width - pad * 2f - 10f * s,
            MathF.Max(10f, listArea.Height - pad - 2f * s));

        if (orders.Count == 0)
        {
            float ePx = 12f * s;
            string empty = _search.Trim().Length > 0
                ? Loc.Tr("No matching items.")
                : isBuyOrder ? Loc.Tr("No buy orders.") : Loc.Tr("Nothing for sale.");
            canvas.Renderer.DrawText(canvas.Renderer.FitText(empty, innerR.Width, ePx), innerR.X, innerR.Y + 10f * s, ePx,
                canvas.Tokens.GreyedBright);
            return;
        }

        float rowH = 38f * s;
        float contentH = orders.Count * rowH;
        ulong scrollId = KitMotion.Id(scrollBaseId);
        float scroll = canvas.Input.Scroll(scrollId, listArea, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < orders.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if ((i & 1) == 1) canvas.Renderer.Rect(rowR, new Vector4(1f, 1f, 1f, 0.025f), 2f);
            DrawOrderRow(canvas, player, orders[i], isBuyOrder, listingTitle, rowR, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, listArea, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws a single item row inside the For sale or Buy orders column.
    /// </summary>
    static void DrawOrderRow(KitCanvas canvas, PlayerInterface player, MarketOrderEntry order, bool isBuyOrder, string listingTitle, UiRect rowR,
        float s)
    {
        float iconSz = 28f * s;
        var iconR = new UiRect(rowR.X + 2f * s, rowR.Y + (rowR.Height - iconSz) * 0.5f, iconSz, iconSz);
        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, order.ItemRecord, iconR, radius: 2f);
        if (order.QualityGrade >= 0)
            canvas.Renderer.Rect(iconR, Vector4.Zero, 2f * s, MeitouInventoryWindows.ItemQualityColour(order.QualityGrade) with { W = 0.72f }, 1f);

        float px = 12f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        string priceText = "c." + order.Price.ToString("N0", CultureInfo.InvariantCulture);
        string qtyText = OverviewMarketTab.FormatOrderQuantity(order);

        float qtyW = canvas.Renderer.MeasureText(qtyText, px);
        float priceW = canvas.Renderer.MeasureText(priceText, px);
        float rightX = rowR.X + rowR.Width - 4f * s;
        float qtyX = rightX - qtyW;
        float priceX = qtyX - 8f * s - priceW;

        float nameX = iconR.X + iconSz + 8f * s;
        float nameW = MathF.Max(20f, priceX - nameX - 10f * s);
        string itemText = order.QualityTag.Length > 0 ? order.ItemName + " [" + order.QualityTag + "]" : order.ItemName;
        if (order.ShopName.Length > 0 && !string.Equals(order.ShopName, listingTitle, StringComparison.OrdinalIgnoreCase))
            itemText += " · " + order.ShopName;

        var itemCol = order.QualityGrade >= 0 ? MeitouInventoryWindows.ItemQualityColour(order.QualityGrade) : canvas.Tokens.Main;

        canvas.Renderer.DrawText(canvas.Renderer.FitText(itemText, nameW, px), nameX, ty, px, itemCol);
        canvas.Renderer.DrawText(priceText, priceX, ty, px, isBuyOrder ? canvas.Tokens.BrassLight : canvas.Tokens.Good);
        canvas.Renderer.DrawText(qtyText, qtyX, ty, px, canvas.Tokens.GreyedBright);

        if (canvas.Input.PointerIn(rowR))
        {
            canvas.Input.HoveredTooltip = OverviewMarketTab.OrderTooltip(order);
            canvas.Input.HoveredRect = rowR;
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Finds the live listing matching <paramref name="key"/> in <paramref name="listings"/>.
    /// </summary>
    static MarketOutpostListing? FindListing(IReadOnlyList<MarketOutpostListing> listings,
        (int OwnerFaction, int OutpostNumber, string OutpostName) key)
    {
        for (int i = 0; i < listings.Count; i++)
        {
            var l = listings[i];
            if (l.OwnerFaction == key.OwnerFaction && l.OutpostNumber == key.OutpostNumber
                && string.Equals(l.OutpostName, key.OutpostName, StringComparison.Ordinal))
                return l;
        }

        return null;
    }

    /// <summary>
    /// Splits <paramref name="orders"/> into For sale and Buy order lists filtered by <paramref name="needle"/>.
    /// </summary>
    static (List<MarketOrderEntry> Sale, List<MarketOrderEntry> Buy) PartitionOrders(IReadOnlyList<MarketOrderEntry> orders, string needle)
    {
        var sale = new List<MarketOrderEntry>();
        var buy = new List<MarketOrderEntry>();

        for (int i = 0; i < orders.Count; i++)
        {
            var o = orders[i];
            if (needle.Length > 0
                && !o.ItemName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !o.QualityTag.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !o.ShopName.Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;

            if (o.IsBuyOrder) buy.Add(o);
            else sale.Add(o);
        }

        return (sale, buy);
    }

    #endregion
}
