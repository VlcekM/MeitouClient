using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Standalone native Meitou floating window for claiming refunded ingredients from admin-dismantled buildings
/// (<see cref="DismantleStashWindow.ScreenId"/>), accessible anywhere from the top banner.
/// </summary>
internal sealed class MeitouDismantleStashWindow
{
    #region Constants and fields

    /// <summary>
    /// Logical window dimensions.
    /// </summary>
    const float LogicalWidth = 520f, HeadHeight = 40f, HeadGap = 6f, BodyHeight = 420f;
    const float LogicalHeight = HeadHeight + HeadGap + BodyHeight;

    /// <summary>
    /// Open/close transition durations (seconds) and vertical glide distance (logical px).
    /// </summary>
    const float OpenDuration = 0.16f, CloseDuration = 0.10f, OpenSlidePx = 12f;

    /// <summary>
    /// Unique widget id scope for controls inside this window.
    /// </summary>
    const uint Scope = 0x7E80u;

    /// <summary>
    /// Drag state for the worn-parchment header.
    /// </summary>
    Vector2 _dragOffset, _dragStartMouse, _dragStartOffset;

    /// <summary>
    /// True while dragging the header.
    /// </summary>
    bool _dragging;

    /// <summary>
    /// Normalized open/close animation progress (<c>0</c> closed .. <c>1</c> open).
    /// </summary>
    float _openProgress;

    #endregion

    #region Entry point

    /// <summary>
    /// Draws the stash window while open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale)
    {
        if (HudComposer.HardHidden(player))
        {
            _dragging = false;
            _openProgress = 0f;
            return false;
        }

        var view = player.DismantleStash.View;
        bool isOpen = player.DismantleStash.IsOpen && view is not null;
        if (!isOpen) _dragging = false;

        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? OpenDuration : -CloseDuration);
        if (_openProgress <= 0.001f) return false;

        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MathF.Min(baseScale, MathF.Min((viewportW - 24f) / LogicalWidth, (viewportH - 24f) / LogicalHeight));
        canvas.Scale = s;
        if (!isOpen) canvas.Input.BlockedByWindow = true;

        float slideY = (1f - ease) * OpenSlidePx * s;
        MeitouPanelHelpers.AdvanceHeaderDrag(canvas, s, ref _dragging, ref _dragOffset, _dragStartMouse, _dragStartOffset);
        var (winR, headR, bodyR) = ResolveBounds(viewportW, viewportH, s, slideY, canvas.Input.Pointer);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-32f, 28f));

        if (DrawHeader(canvas, player, headR, s))
        {
            canvas.Renderer.PopOpacity();
            canvas.Input.BlockedByWindow = prevBlocked;
            canvas.Scale = prevScale;
            return true;
        }

        if (view is not null) DrawBody(canvas, player, view, bodyR, s);

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Layout and sections

    /// <summary>
    /// Resolves window, header and body bounds taking drag offset and viewport clamping into account.
    /// </summary>
    (UiRect Win, UiRect Head, UiRect Body) ResolveBounds(float viewportW, float viewportH, float s, float slideY, Vector2 pointer)
    {
        float w = LogicalWidth * s, h = LogicalHeight * s;
        float headH = HeadHeight * s, insetX = 10f * s, insetTop = 8f * s, margin = 8f * s;
        float defaultX = (viewportW - w) * 0.5f;
        float defaultY = MathF.Max(margin, (viewportH - h - 140f * s) * 0.45f);
        float maxX = MathF.Max(margin, viewportW - w - margin);
        float maxY = MathF.Max(margin, viewportH - headH - margin);
        var (x, baseY) = MeitouPanelHelpers.ClampDraggedPosition(
            defaultX, defaultY, margin, maxX, margin, maxY, s,
            pointer, _dragging, ref _dragOffset, ref _dragStartMouse, ref _dragStartOffset);

        float y = Math.Clamp(baseY + slideY, margin, MathF.Max(margin, viewportH - h - margin));
        var winR = new UiRect(x, y, w, h);
        var headR = new UiRect(x + insetX, y + insetTop, w - insetX * 2f, headH);
        float bodyY = headR.Y + headR.Height + HeadGap * s;
        var bodyR = new UiRect(x + insetX, bodyY, w - insetX * 2f, h - (bodyY - y) - insetTop);
        return (winR, headR, bodyR);
    }

    /// <summary>
    /// Draws the draggable worn-parchment header and close button; returns true when closed this frame.
    /// </summary>
    bool DrawHeader(KitCanvas canvas, PlayerInterface player, UiRect headR, float s)
    {
        canvas.PaperCard(headR, 4f, dropShadow: false);

        float closeSz = 24f * s;
        var closeR = new UiRect(headR.X + headR.Width - closeSz - 8f * s, headR.Y + (headR.Height - closeSz) * 0.5f, closeSz, closeSz);
        if (canvas.ForgedButton(KitMotion.Id(Scope, 0), closeR, "x", fontSize: 12f, uppercase: false))
        {
            player.DismantleStash.CloseWindow();
            _dragging = false;
            return true;
        }

        var dragArea = new UiRect(headR.X, headR.Y, MathF.Max(20f, closeR.X - headR.X - 6f * s), headR.Height);
        MeitouPanelHelpers.BeginHeaderDrag(canvas, KitMotion.Id(Scope, 1), dragArea, ref _dragging, _dragOffset, ref _dragStartMouse,
            ref _dragStartOffset);

        float titlePx = 15f * s;
        float titleX = headR.X + 12f * s;
        float titleMaxW = MathF.Max(40f, closeR.X - titleX - 8f * s);
        float titleY = headR.Y + (headR.Height - canvas.Renderer.LineHeight(titlePx)) * 0.5f;
        string title = canvas.Renderer.FitText(Loc.Tr("Removed buildings"), titleMaxW, titlePx, uppercase: true);
        canvas.Renderer.DrawText(title, titleX, titleY, titlePx, canvas.Tokens.Title, 0.8f * s, uppercase: true);
        return false;
    }

    /// <summary>
    /// Draws the summary bar, bulk action buttons and scrollable item list.
    /// </summary>
    void DrawBody(KitCanvas canvas, PlayerInterface player, DismantleStashView view, UiRect bodyR, float s)
    {
        float pad = 10f * s;
        float topH = 34f * s;
        var topR = new UiRect(bodyR.X + pad, bodyR.Y + pad, bodyR.Width - pad * 2f, topH);

        float btnH = 26f * s;
        float rightX = topR.X + topR.Width;
        if (view.RemovedCount > 0)
        {
            float dismissW = 84f * s;
            var dismissR = new UiRect(rightX - dismissW, topR.Y + (topH - btnH) * 0.5f, dismissW, btnH);
            if (canvas.ForgedButton(KitMotion.Id(Scope, 2), dismissR, Loc.Tr("Dismiss"), fontSize: 11f, uppercase: false))
                player.DismantleStash.Dismiss();

            rightX = dismissR.X - 6f * s;
        }

        if (view.Items.Count > 0)
        {
            float allW = 92f * s;
            var allR = new UiRect(rightX - allW, topR.Y + (topH - btnH) * 0.5f, allW, btnH);
            if (canvas.PaperButton(KitMotion.Id(Scope, 3), allR, Loc.Tr("Take all"), fontSize: 11f, uppercase: false))
                player.DismantleStash.TakeAll();

            rightX = allR.X - 8f * s;
        }

        float sumPx = 12f * s;
        float sumMaxW = MathF.Max(40f, rightX - topR.X);
        float sumY = topR.Y + (topH - canvas.Renderer.LineHeight(sumPx)) * 0.5f;
        string summary = canvas.Renderer.FitText(DismantleStashWindow.SummaryText(view), sumMaxW, sumPx);
        canvas.Renderer.DrawText(summary, topR.X, sumY, sumPx, canvas.Tokens.PaperLight);

        float ruleY = topR.Y + topR.Height + 6f * s;
        canvas.Rule(bodyR.X + pad, ruleY, bodyR.Width - pad * 2f, soft: true);

        var listR = new UiRect(bodyR.X + pad, ruleY + 8f * s, bodyR.Width - pad * 2f, bodyR.Y + bodyR.Height - pad - (ruleY + 8f * s));
        DrawList(canvas, player, view, listR, s);
    }

    /// <summary>
    /// Draws the scrollable ingredient list with icons, quantities and per-item Take controls.
    /// </summary>
    static void DrawList(KitCanvas canvas, PlayerInterface player, DismantleStashView view, UiRect listR, float s)
    {
        if (view.Items.Count == 0)
        {
            float px = 12.5f * s;
            canvas.DrawCenteredText(Loc.Tr("No items left to claim."), listR, px, canvas.Tokens.GreyedBright);
            return;
        }

        float rowH = 38f * s;
        float gap = 5f * s;
        float contentH = view.Items.Count * (rowH + gap) - gap;
        ulong scrollId = KitMotion.Id(Scope, 10);
        float scroll = canvas.Input.Scroll(scrollId, listR, contentH, stepPx: 36f * s, viewHeight: listR.Height, barPadY: 4f * s, barHitW: 14f * s);
        float barSpace = contentH > listR.Height + 0.5f ? 12f * s : 0f;
        float rowW = listR.Width - barSpace;

        canvas.Renderer.PushClip(listR);
        for (int i = 0; i < view.Items.Count; i++)
        {
            float y = listR.Y - scroll + i * (rowH + gap);
            if (y + rowH < listR.Y || y > listR.Y + listR.Height) continue;

            DrawItemRow(canvas, player, view.Items[i], i, new UiRect(listR.X, y, rowW, rowH), s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, listR, contentH, listR.Height, insetRight: 2f, padY: 4f);
    }

    /// <summary>
    /// Draws a single stashed ingredient row with icon, name, count and Take 1 / Take buttons.
    /// </summary>
    static void DrawItemRow(KitCanvas canvas, PlayerInterface player, DismantleStashItem item, int index, UiRect rowR, float s)
    {
        bool hovered = rowR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);
        var bg = hovered ? canvas.Tokens.PlateRim with { W = 0.20f } : canvas.Tokens.WellFill with { W = 0.65f };
        var rim = hovered ? canvas.Tokens.BrassLight with { W = 0.35f } : canvas.Tokens.PlateRim with { W = 0.22f };
        canvas.Renderer.Rect(rowR, bg, 3f * s, rim, 1f);

        float x = rowR.X + 8f * s;
        float iconSz = 26f * s;
        var iconR = new UiRect(x, rowR.Y + (rowR.Height - iconSz) * 0.5f, iconSz, iconSz);
        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, item.Record, iconR, radius: 2f);
        x += iconSz + 9f * s;

        float btnH = 24f * s;
        float takeAllW = 68f * s;
        float takeOneW = 62f * s;
        var takeR = new UiRect(rowR.X + rowR.Width - 8f * s - takeAllW, rowR.Y + (rowR.Height - btnH) * 0.5f, takeAllW, btnH);
        if (canvas.PaperButton(KitMotion.Id(Scope, 100 + index * 2), takeR, Loc.Tr("Take"), fontSize: 11f, uppercase: false))
            player.DismantleStash.Take(item.Record);

        float rightLimit = takeR.X - 6f * s;
        if (item.Quantity > 1)
        {
            var oneR = new UiRect(rightLimit - takeOneW, rowR.Y + (rowR.Height - btnH) * 0.5f, takeOneW, btnH);
            if (canvas.ForgedButton(KitMotion.Id(Scope, 101 + index * 2), oneR, Loc.Tr("Take 1"), fontSize: 11f, uppercase: false))
                player.DismantleStash.Take(item.Record, 1);

            rightLimit = oneR.X - 8f * s;
        }

        string count = string.Create(CultureInfo.InvariantCulture, $"x{item.Quantity}");
        float countPx = 12f * s;
        float countW = canvas.Renderer.MeasureText(count, countPx);
        float countX = rightLimit - countW;
        float textY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(countPx)) * 0.5f;
        canvas.Renderer.DrawText(count, countX, textY, countPx, canvas.Tokens.BrassLight);

        float nameMaxW = MathF.Max(40f, countX - x - 8f * s);
        string name = canvas.Renderer.FitText(ShownText.Record(item.Record, item.Name), nameMaxW, countPx);
        canvas.Renderer.DrawText(name, x, textY, countPx, canvas.Tokens.PaperLight);
    }

    #endregion
}
