using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Rich hover tooltip card for player towns and pinned market outposts on the native world map: shows town header, owner, coordinates,
/// and <c>Sells:</c> / <c>Buys:</c> grids of item icons with quantity badges and prices (capped at 10 items in 5-column rows).
/// </summary>
internal static class MapMarketTooltipCard
{
    #region Layout constants

    /// <summary>
    /// Number of item icon columns per row.
    /// </summary>
    const int Cols = WorldMap.MarketTooltipCols;

    /// <summary>
    /// Maximum outer card width when expanding to fit long town/owner metadata lines.
    /// </summary>
    const float MaxCardLogicalWidth = 420f;

    /// <summary>
    /// Gap between the hovered map marker and the tooltip card.
    /// </summary>
    const float AnchorGap = 12f;

    /// <summary>
    /// Margin kept between the card and the edges of its container bounds.
    /// </summary>
    const float EdgeMargin = 8f;

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the market tooltip card for <paramref name="listing"/> beside <paramref name="anchor"/>, clamped inside <paramref name="bounds"/>.
    /// </summary>
    public static void Draw(KitCanvas canvas, PlayerInterface player, MarketOutpostListing listing, UiRect anchor, UiRect bounds, float s)
    {
        var (sells, buys, remaining) = WorldMap.SelectMarketPreviewOrders(listing);

        float padX = 12f * s;
        float padY = 10f * s;
        float cellW = 56f * s;
        float iconSz = 48f * s;
        float gapX = 6f * s;
        float gapY = 8f * s;
        float priceH = 14f * s;
        float cellH = iconSz + 2f * s + priceH;
        float gridW = Cols * cellW + (Cols - 1) * gapX;

        string ownerText = Loc.Tr("Owner:") + " " + listing.OwnerName;
        string coordsText = WorldMap.FormatCoords(listing.Position.X, listing.Position.Z);
        float titlePx = 14f * s;
        float metaPx = 10.5f * s;
        float minMetaW = canvas.Renderer.MeasureText(ownerText, metaPx) + 18f * s + canvas.Renderer.MeasureText(coordsText, metaPx);
        float titleW = canvas.Renderer.MeasureText(listing.OutpostName, titlePx);
        float maxInnerW = MathF.Max(gridW, MathF.Min(MaxCardLogicalWidth * s, bounds.Width - EdgeMargin * 2f * s) - padX * 2f);
        float innerW = MathF.Min(maxInnerW, MathF.Max(gridW, MathF.Max(minMetaW, titleW)));
        float cardW = innerW + padX * 2f;

        float cardH = MeasureHeight(canvas, sells.Count, buys.Count, remaining > 0, padY, cellH, gapY, s);
        var cardR = PlaceCard(anchor, bounds, cardW, cardH, s);

        canvas.Plate(cardR, 6f, dropShadow: true);
        canvas.Renderer.Rect(cardR, Vector4.Zero, 6f * s, canvas.Tokens.PlateRim with { W = 0.72f }, 1f);

        float x = cardR.X + padX;
        float y = cardR.Y + padY;
        y = DrawHeader(canvas, listing.OutpostName, ownerText, coordsText, x, y, innerW, s);

        if (sells.Count > 0)
        {
            y = DrawOrderSection(canvas, player, Loc.Tr("Sells:"), canvas.Tokens.Good, sells, isBuyOrder: false,
                x, y, innerW, cellW, iconSz, cellH, gapX, gapY, s);
        }

        if (buys.Count > 0)
        {
            if (sells.Count > 0) y += 8f * s;
            y = DrawOrderSection(canvas, player, Loc.Tr("Buys:"), canvas.Tokens.BrassLight, buys, isBuyOrder: true,
                x, y, innerW, cellW, iconSz, cellH, gapX, gapY, s);
        }

        if (remaining > 0)
        {
            y += 6f * s;
            canvas.Renderer.DrawText(Loc.Tr("and {1} more", remaining), x, y, 10.5f * s, canvas.Tokens.GreyedBright);
        }
    }

    /// <summary>
    /// Computes the total card height for the header, optional <c>Sells:</c> / <c>Buys:</c> grids, and optional overflow footer.
    /// </summary>
    static float MeasureHeight(KitCanvas canvas, int sellCount, int buyCount, bool hasRemaining, float padY, float cellH, float gapY, float s)
    {
        float h = padY;
        h += canvas.Renderer.LineHeight(14f * s) + 3f * s;
        h += canvas.Renderer.LineHeight(10.5f * s) + 8f * s;
        h += 1f + 7f * s;

        float sectionHdrH = canvas.Renderer.LineHeight(11f * s) + 5f * s;
        if (sellCount > 0)
        {
            int rows = (sellCount + Cols - 1) / Cols;
            h += sectionHdrH + rows * cellH + (rows - 1) * gapY;
        }

        if (buyCount > 0)
        {
            if (sellCount > 0) h += 8f * s;
            int rows = (buyCount + Cols - 1) / Cols;
            h += sectionHdrH + rows * cellH + (rows - 1) * gapY;
        }

        if (hasRemaining) h += 6f * s + canvas.Renderer.LineHeight(10.5f * s);

        return h + padY;
    }

    /// <summary>
    /// Places the card beside <paramref name="anchor"/> (right preferred, flipping left if clipped) and clamps vertically inside
    /// <paramref name="bounds"/>.
    /// </summary>
    static UiRect PlaceCard(UiRect anchor, UiRect bounds, float cardW, float cardH, float s)
    {
        float gap = AnchorGap * s;
        float margin = EdgeMargin * s;

        float x = anchor.X + anchor.Width + gap;
        if (x + cardW > bounds.X + bounds.Width - margin)
            x = anchor.X - cardW - gap;
        x = Math.Clamp(x, bounds.X + margin, MathF.Max(bounds.X + margin, bounds.X + bounds.Width - cardW - margin));

        float y = anchor.Y + (anchor.Height - cardH) * 0.5f;
        y = Math.Clamp(y, bounds.Y + margin, MathF.Max(bounds.Y + margin, bounds.Y + bounds.Height - cardH - margin));

        return new UiRect(MathF.Round(x), MathF.Round(y), MathF.Round(cardW), MathF.Round(cardH));
    }

    /// <summary>
    /// Draws the town title, owner/coords metadata row, and separating hairline rule; returns the Y position for the first section.
    /// </summary>
    static float DrawHeader(KitCanvas canvas, string title, string ownerText, string coordsText, float x, float y, float innerW, float s)
    {
        float titlePx = 14f * s;
        float metaPx = 10.5f * s;

        canvas.Renderer.DrawText(canvas.Renderer.FitText(title, innerW, titlePx), x, y, titlePx, canvas.Tokens.BrassLight);
        y += canvas.Renderer.LineHeight(titlePx) + 3f * s;

        float coordsW = canvas.Renderer.MeasureText(coordsText, metaPx);
        float ownerW = MathF.Max(20f, innerW - coordsW - 12f * s);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(ownerText, ownerW, metaPx), x, y, metaPx, canvas.Tokens.Main);
        canvas.Renderer.DrawText(coordsText, x + innerW - coordsW, y, metaPx, canvas.Tokens.GreyedBright);
        y += canvas.Renderer.LineHeight(metaPx) + 8f * s;

        canvas.Rule(x, y, innerW, soft: true);
        return y + 1f + 7f * s;
    }

    /// <summary>
    /// Draws a <c>Sells:</c> or <c>Buys:</c> heading followed by a 5-column grid of item icons; returns the Y position after the last row.
    /// </summary>
    static float DrawOrderSection(KitCanvas canvas, PlayerInterface player, string heading, Vector4 accent, List<MarketOrderEntry> orders,
        bool isBuyOrder, float x, float y, float innerW, float cellW, float iconSz, float cellH, float gapX, float gapY, float s)
    {
        float hdrPx = 11f * s;
        float hdrW = canvas.Renderer.DrawText(heading, x, y, hdrPx, accent);
        float ruleX = x + hdrW + 8f * s;
        float ruleW = innerW - hdrW - 8f * s;
        if (ruleW > 10f * s)
            canvas.Rule(ruleX, y + canvas.Renderer.LineHeight(hdrPx) * 0.5f, ruleW, soft: true);
        y += canvas.Renderer.LineHeight(hdrPx) + 5f * s;

        int rows = (orders.Count + Cols - 1) / Cols;
        for (int i = 0; i < orders.Count; i++)
        {
            int col = i % Cols;
            int row = i / Cols;
            float cx = x + col * (cellW + gapX);
            float cy = y + row * (cellH + gapY);
            DrawOrderCell(canvas, player, orders[i], isBuyOrder, cx, cy, cellW, iconSz, s);
        }

        return y + rows * cellH + (rows - 1) * gapY;
    }

    /// <summary>
    /// Draws one item icon slot with optional quality rim, bottom-right quantity badge, and centered unit price below the icon.
    /// </summary>
    internal static void DrawOrderCell(KitCanvas canvas, PlayerInterface player, MarketOrderEntry order, bool isBuyOrder,
        float cellX, float cellY, float cellW, float iconSz, float s)
    {
        float iconX = cellX + (cellW - iconSz) * 0.5f;
        var iconR = new UiRect(MathF.Round(iconX), MathF.Round(cellY), MathF.Round(iconSz), MathF.Round(iconSz));

        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, order.ItemRecord, iconR, radius: 3f);
        if (order.QualityGrade >= 0)
            canvas.Renderer.Rect(iconR, Vector4.Zero, 3f * s, MeitouInventoryWindows.ItemQualityColour(order.QualityGrade) with { W = 0.78f }, 1.2f);

        // Quantity pill pinned to the bottom-right corner of the icon slot.
        string qtyText = order.Permanent
            ? order.Count < int.MaxValue ? "x" + order.Count.ToString(CultureInfo.InvariantCulture) : Loc.Tr("Perm")
            : "x" + order.Count.ToString(CultureInfo.InvariantCulture);
        float qtyPx = 9.5f * s;
        float qtyPadX = 3.5f * s;
        float qtyPadY = 1.5f * s;
        float qtyW = canvas.Renderer.MeasureText(qtyText, qtyPx) + qtyPadX * 2f;
        float qtyH = canvas.Renderer.LineHeight(qtyPx) + qtyPadY * 2f;
        var qtyR = new UiRect(iconR.X + iconR.Width - qtyW - 1.5f * s, iconR.Y + iconR.Height - qtyH - 1.5f * s, qtyW, qtyH);
        canvas.Renderer.Rect(qtyR, UiTokens.Rgba(12, 10, 8, 0.86f), 2.5f * s, canvas.Tokens.PlateRim with { W = 0.35f }, 1f);
        canvas.Renderer.DrawText(qtyText, qtyR.X + qtyPadX, qtyR.Y + qtyPadY, qtyPx, canvas.Tokens.PaperLight);

        // Unit price centered under the icon.
        string priceText = "c." + order.Price.ToString("N0", CultureInfo.InvariantCulture);
        float pricePx = 9.5f * s;
        string fitted = canvas.Renderer.FitText(priceText, cellW, pricePx);
        float priceW = canvas.Renderer.MeasureText(fitted, pricePx);
        float priceX = cellX + (cellW - priceW) * 0.5f;
        float priceY = iconR.Y + iconR.Height + 2f * s;
        canvas.Renderer.DrawText(fitted, priceX, priceY, pricePx, isBuyOrder ? canvas.Tokens.BrassLight : canvas.Tokens.Good);
    }

    #endregion
}
