using System.Numerics;
using Meitou.Data.Ui;

namespace Meitou.Game.Ui.Kit;

/// <summary>
/// Reusable Meitou UI dropdown widget with a forged button, downward chevron arrow, and an unclipped deferred popup menu drawn during
/// <see cref="Hud.HudComposer.DrawOverlayLayer"/> so dropdowns inside clipped docks (such as <see cref="Hud.BuildingInspector"/>) never clip.
/// </summary>
internal sealed class KitDropdown
{
    #region Fields

    /// <summary>
    /// Deferred popup entry captured when an open dropdown button is drawn, rendered later on the unclipped overlay layer.
    /// </summary>
    readonly record struct PendingPopup(ulong Id, UiRect Anchor, string[] Options, int Selected, float Scale, Action<int> OnSelect);

    /// <summary>
    /// Currently open dropdown id (0: none).
    /// </summary>
    ulong _openId;

    /// <summary>
    /// Deferred popup to draw during the overlay pass of the current frame.
    /// </summary>
    PendingPopup? _pending;

    /// <summary>
    /// True when the open dropdown's trigger button was drawn during the current frame.
    /// </summary>
    bool _seenOpenThisFrame;

    /// <summary>
    /// Whether any dropdown popup is currently open.
    /// </summary>
    public bool IsOpen => _openId != 0;

    #endregion

    #region Entry Points

    /// <summary>
    /// Draws a Meitou dropdown button at <paramref name="rect"/> with a little downward arrow on the right, queuing its popup menu when open.
    /// </summary>
    public void Draw(KitCanvas canvas, ulong id, UiRect rect, string[] options, int selected, Action<int> onSelect, Vector4? valueColour = null,
        float fontSize = 11f, bool disabled = false, string? tooltip = null)
    {
        float s = canvas.Scale;
        bool open = !disabled && _openId == id;
        if (open) _seenOpenThisFrame = true;

        var (clicked, _, _, drawR, ink) = canvas.ForgedButtonFrame(id, rect, selected: open, disabled: disabled, tooltip: tooltip);
        float px = fontSize * s;
        float arrowW = 14f * s;
        float padL = 6f * s;
        float textW = MathF.Max(8f, drawR.Width - padL - arrowW - 3f * s);
        string current = selected >= 0 && selected < options.Length ? options[selected] : "";
        string fitted = canvas.Renderer.FitText(current, textW, px);
        float ty = drawR.Y + (drawR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var textCol = disabled ? canvas.Tokens.GreyedBright : valueColour ?? ink;

        canvas.Renderer.DrawText(fitted, drawR.X + padL, ty, px, textCol);
        DrawChevron(canvas, drawR.X + drawR.Width - arrowW * 0.55f - 2f * s, drawR.Y + drawR.Height * 0.5f, 3.2f * s, open,
            disabled ? canvas.Tokens.GreyedBright : canvas.Tokens.BrassLight);

        if (clicked && !disabled) _openId = open ? 0 : id;
        if (_openId == id && !disabled) _pending = new(id, rect, options, selected, s, onSelect);
    }

    /// <summary>
    /// Draws the active dropdown popup unclipped above all HUD panels and windows, closing it on selection or an outside click.
    /// Returns true if a popup was drawn this frame.
    /// </summary>
    public bool FlushPopup(KitCanvas canvas, float viewportW, float viewportH)
    {
        if (_pending is not { } pop)
        {
            if (!_seenOpenThisFrame) _openId = 0;
            _seenOpenThisFrame = false;
            return false;
        }

        _pending = null;
        _seenOpenThisFrame = false;

        float s = pop.Scale;
        float pad = 4f * s;
        float rowH = 22f * s;
        float maxText = 0f;
        for (int i = 0; i < pop.Options.Length; i++)
            maxText = MathF.Max(maxText, canvas.Renderer.MeasureText(pop.Options[i], 11.5f * s));

        float menuW = MathF.Max(pop.Anchor.Width, maxText + 22f * s);
        float room = MathF.Max(pop.Anchor.Y, viewportH - pop.Anchor.Y - pop.Anchor.Height) - 9f * s;
        float menuH = MathF.Min(pop.Options.Length * rowH + pad * 2f, MathF.Max(rowH + pad * 2f, room));
        if (menuH < pop.Options.Length * rowH + pad * 2f) menuW += 12f * s;
        float x = Math.Clamp(pop.Anchor.X, 6f * s, MathF.Max(6f * s, viewportW - menuW - 6f * s));
        float belowY = pop.Anchor.Y + pop.Anchor.Height + 3f * s;
        float aboveY = pop.Anchor.Y - menuH - 3f * s;
        float y = belowY + menuH <= viewportH - 6f * s ? belowY : MathF.Max(6f * s, aboveY);
        var menuR = new UiRect(MathF.Round(x), MathF.Round(y), MathF.Round(menuW), MathF.Round(menuH));

        canvas.Input.RegisterOverlayHitArea(menuR);
        canvas.Plate(menuR, 4f, dropShadow: true);
        canvas.Renderer.Rect(menuR, Vector4.Zero, 4f * s, canvas.Tokens.BrassLight with { W = 0.55f }, 1f);

        var list = new UiRect(menuR.X + pad, menuR.Y + pad, menuR.Width - pad * 2f, menuR.Height - pad * 2f);
        bool picked = DrawRows(canvas, pop, list, rowH);

        if (!picked && (canvas.Input.LeftJustPressed || canvas.Input.RightJustPressed))
        {
            var ptr = canvas.Input.Pointer;
            if (!menuR.Contains(ptr.X, ptr.Y) && !pop.Anchor.Contains(ptr.X, ptr.Y)) _openId = 0;
        }

        return true;
    }

    #endregion

    #region Private Steps

    /// <summary>
    /// Keeps long menus inside the viewport and scrolls the rows under the pointer.
    /// </summary>
    bool DrawRows(KitCanvas canvas, PendingPopup pop, UiRect list, float rowH)
    {
        float s = pop.Scale;
        float px = 11.5f * s;
        float content = pop.Options.Length * rowH;
        bool scroll = content > list.Height + 1f;
        float width = scroll ? list.Width - 12f * s : list.Width;
        float offset = scroll ? canvas.Input.Scroll(pop.Id, list, content, stepPx: rowH, barPadY: 2f * s, barHitW: 12f * s) : 0f;

        canvas.Renderer.PushClip(list);
        bool picked = false;
        for (int i = 0; i < pop.Options.Length; i++)
        {
            float y = list.Y + i * rowH - offset;
            if (y + rowH <= list.Y || y >= list.Y + list.Height) continue;

            var rowR = new UiRect(list.X, y, width, rowH);
            bool isSel = i == pop.Selected;
            var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x9D00u, i), rowR);

            if (isSel || hovered)
            {
                var fill = isSel ? UiTokens.Rgba(52, 42, 32, 0.96f) : UiTokens.Rgba(44, 37, 30, 0.90f);
                var rim = isSel ? canvas.Tokens.BrassLight with { W = 0.78f } : canvas.Tokens.BrassLight with { W = 0.45f };
                canvas.Renderer.Rect(rowR, fill, 3f * s, rim, 1f);
            }

            float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
            var col = isSel || hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
            canvas.Renderer.DrawText(pop.Options[i], rowR.X + 7f * s, ty, px, col);

            if (clicked)
            {
                _openId = 0;
                picked = true;
                pop.OnSelect(i);
            }
        }
        canvas.Renderer.PopClip();
        if (scroll) canvas.Scrollbar(pop.Id, list, content, list.Height, insetRight: 1f, padY: 2f);

        return picked;
    }

    /// <summary>
    /// Draws a small downward (or upward when open) chevron arrow centred at (<paramref name="cx"/>, <paramref name="cy"/>).
    /// </summary>
    static void DrawChevron(KitCanvas canvas, float cx, float cy, float half, bool up, Vector4 colour)
    {
        float dy = up ? -half * 0.55f : half * 0.55f;
        var left = new Vector2(cx - half, cy - dy);
        var tip = new Vector2(cx, cy + dy);
        var right = new Vector2(cx + half, cy - dy);
        float thick = MathF.Max(1.25f, half * 0.42f);

        canvas.Renderer.Line(left, tip, thick, colour);
        canvas.Renderer.Line(tip, right, thick, colour);
    }

    #endregion
}
