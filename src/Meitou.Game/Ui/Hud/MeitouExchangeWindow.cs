using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Standalone native Meitou UI floating window for multiplayer faction barter deals and player shop counters (<see cref="ExchangeWindow.ScreenId"/>),
/// openable from the HUD trade banner, right-click Trade, or a Shop Counter. Displays a draggable worn-parchment header with a live parchment-ink
/// deal status for barter deals, and delegates its two-column interior to <see cref="OverviewExchangePanel"/>.
/// </summary>
internal sealed class MeitouExchangeWindow
{
    #region Constants and fields

    /// <summary>
    /// Logical window dimensions.
    /// </summary>
    const float LogicalWidth = 940f, HeadHeight = 40f, HeadGap = 6f, BodyHeight = 560f;
    const float LogicalHeight = HeadHeight + HeadGap + BodyHeight;

    /// <summary>
    /// Open/close transition durations (seconds) and vertical glide distance (logical px).
    /// </summary>
    const float OpenDuration = 0.16f, CloseDuration = 0.10f, OpenSlidePx = 12f;

    /// <summary>
    /// Two-column exchange body renderer.
    /// </summary>
    readonly OverviewExchangePanel _panel = new();

    /// <summary>
    /// User drag offset in logical units and active header drag state.
    /// </summary>
    Vector2 _dragOffset, _dragStartMouse, _dragStartOffset;

    /// <summary>
    /// True while dragging the parchment header.
    /// </summary>
    bool _dragging;

    /// <summary>
    /// Normalized open/close animation progress (<c>0</c> closed .. <c>1</c> open).
    /// </summary>
    float _openProgress;

    #endregion

    #region Entry point

    /// <summary>
    /// Draws the standalone native Meitou trade window when <see cref="ExchangeWindow.ScreenId"/> is open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale)
    {
        if (HudComposer.HardHidden(player))
        {
            _dragging = false;
            _openProgress = 0f;
            player.Exchange.LastDropBounds = default;
            return false;
        }

        bool isOpen = player.Exchange.IsOpen && (player.Exchange.ActiveExchange is not null || player.Exchange.IsAwaiting);
        if (!isOpen)
        {
            _dragging = false;
            player.Exchange.LastDropBounds = default;
        }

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
        var view = player.Exchange.ActiveExchange;
        player.Exchange.LastDropBounds = isOpen && view is { Shop: false } ? winR : default;
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-40f, 50f));

        if (isOpen && view is { Shop: false } && player.InventoryWindows.Held is not null && winR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
            canvas.Renderer.Rect(winR, Vector4.Zero, canvas.Tokens.RadiusWindow * s, canvas.Tokens.BrassLight with { W = 0.85f }, 2f * s);

        if (DrawHeader(canvas, player, view, headR, s))
        {
            canvas.Renderer.PopOpacity();
            canvas.Input.BlockedByWindow = prevBlocked;
            canvas.Scale = prevScale;
            return true;
        }

        DrawBody(canvas, player, view, bodyR, s);

        if (isOpen && view is { Shop: false } && player.Exchange.FlashIntensity() is float flash and > 0.01f)
        {
            var flashCol = ExchangeWindow.FlashColour;
            canvas.Renderer.Rect(winR, flashCol with { W = 0.12f * flash }, canvas.Tokens.RadiusWindow * s, flashCol with { W = 0.92f * flash },
                2.5f * s);
        }

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Layout and drawing

    /// <summary>
    /// Computes clamped window, draggable header, and inner body rectangles centered above the bottom HUD by default.
    /// </summary>
    (UiRect Win, UiRect Head, UiRect Body) ResolveBounds(float viewportW, float viewportH, float s, float slideY, Vector2 pointer)
    {
        float w = LogicalWidth * s, h = LogicalHeight * s;
        float headH = HeadHeight * s, insetX = 10f * s, insetTop = 8f * s, margin = 8f * s;
        float defaultX = (viewportW - w) * 0.5f;
        float defaultY = MathF.Max(margin, (viewportH - h - 180f * s) * 0.45f);
        float maxX = MathF.Max(margin, viewportW - w - margin);
        float maxY = MathF.Max(margin, viewportH - headH - margin);
        var (x, baseY) = MeitouPanelHelpers.ClampDraggedPosition(
            defaultX, defaultY, margin, maxX, margin, maxY, s,
            pointer, _dragging, ref _dragOffset, ref _dragStartMouse, ref _dragStartOffset);
        float y = MathF.Round(baseY + slideY);
        var winR = new UiRect(x, y, w, h);
        var headR = new UiRect(x + insetX, y + insetTop, w - insetX * 2f, headH);
        float bodyY = headR.Y + headR.Height;
        return (winR, headR, new(x, bodyY, w, y + h - bodyY));
    }

    /// <summary>
    /// Draws the draggable worn-parchment header with title, parchment-ink deal status (for barter), and close button; returns true if closed.
    /// </summary>
    bool DrawHeader(KitCanvas canvas, PlayerInterface player, ExchangeView? view, UiRect headR, float s)
    {
        canvas.PaperCard(headR, 4f, dropShadow: false);

        float closeSz = 24f * s;
        var closeR = new UiRect(headR.X + headR.Width - closeSz - 8f * s, headR.Y + (headR.Height - closeSz) * 0.5f, closeSz, closeSz);
        if (canvas.ForgedButton(KitMotion.Id(0x74F0u), closeR, "x", fontSize: 12f, uppercase: false))
        {
            player.Exchange.CloseWindow();
            _dragging = false;
            return true;
        }

        float titleRight = closeR.X - 12f * s;
        if (view is { Shop: false })
        {
            var status = ExchangeWindow.DescribeDeal(view);
            titleRight = DrawHeaderStatus(canvas, status, titleRight, headR, s) - 12f * s;
        }

        var dragArea = new UiRect(headR.X, headR.Y, MathF.Max(20f, closeR.X - headR.X - 6f * s), headR.Height);
        MeitouPanelHelpers.BeginHeaderDrag(canvas, KitMotion.Id(0x74F1u), dragArea, ref _dragging, _dragOffset, ref _dragStartMouse,
            ref _dragStartOffset);

        string title = view switch
        {
            { Shop: false } => Loc.Tr("Trade") + ": " + view.Title,
            { Shop: true } => view.Title,
            _ => Loc.Tr("Trade"),
        };

        float px = 15.5f * s;
        float tx = headR.X + 14f * s;
        string fitted = canvas.Renderer.FitText(title, MathF.Max(40f, titleRight - tx), px, 0.4f * s, uppercase: true);
        canvas.Renderer.DrawText(fitted, tx, headR.Y + (headR.Height - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            canvas.Tokens.Secondary, 0.4f * s, uppercase: true);
        return false;
    }

    /// <summary>
    /// Draws the barter deal status in parchment ink right-aligned before <paramref name="rightX"/> in the header; returns the label's left X.
    /// </summary>
    static float DrawHeaderStatus(KitCanvas canvas, ExchangeDealStatus status, float rightX, UiRect headR, float s)
    {
        float px = 11.5f * s;
        float spacing = 0.6f * s;
        float textW = canvas.Renderer.MeasureText(status.Label, px, spacing, uppercase: true);
        float textX = rightX - textW;
        float textY = headR.Y + (headR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var ink = status.Phase is ExchangeDealPhase.Completing or ExchangeDealPhase.PartnerAccepted
            ? canvas.Tokens.GoodOnPaper
            : canvas.Tokens.Title;
        canvas.Renderer.DrawText(status.Label, textX, textY, px, ink, spacing, uppercase: true);
        return textX;
    }

    /// <summary>
    /// Draws the padded body area containing <see cref="OverviewExchangePanel"/> or a brief waiting hint while the server responds.
    /// </summary>
    void DrawBody(KitCanvas canvas, PlayerInterface player, ExchangeView? view, UiRect bodyR, float s)
    {
        float pad = 12f * s;
        var innerR = new UiRect(bodyR.X + pad, bodyR.Y + pad, bodyR.Width - pad * 2f, MathF.Max(20f, bodyR.Height - pad * 2f));
        if (view is null)
        {
            canvas.DrawCenteredText(Loc.Tr("Opening trade..."), innerR, 13f * s, canvas.Tokens.GreyedBright);
            return;
        }

        _panel.Draw(canvas, player, player.Session.CurrentSnapshot, view, innerR, s);
    }

    #endregion
}
