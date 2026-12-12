using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI Message / Confirmation dialog (<c>"message"</c>): unified rust plate with folded parchment title header, weathered dark iron
/// content well (supporting plain text, <see cref="StackSplitDialog"/> slider, and <see cref="Building.RenameBuildingDialog"/> text input), and
/// parchment primary + forged secondary action buttons. Always renders on top of all other windows and frontend dialogs.
/// </summary>
internal sealed class MeitouMessageBox
{
    #region Constants & Fields

    /// <summary>
    /// Logical dimensions of the confirmation dialog.
    /// </summary>
    const float DefaultWidth = 440f, Pad = 12f, HeaderHeight = 36f, ButtonHeight = 34f, ButtonGap = 8f;

    /// <summary>
    /// A large box's (<see cref="FrontendScreens.Confirmation.Large"/>) width, header height and title and body text sizes; the normal box's are
    /// <see cref="DefaultWidth"/>, <see cref="HeaderHeight"/>, 14.5 and 13.
    /// </summary>
    const float LargeWidth = 720f, LargeHeaderHeight = 46f, LargeTitlePx = 20f, LargeBodyPx = 17f;

    /// <summary>
    /// Last confirmation instance seen (used to auto-focus the rename input box on open).
    /// </summary>
    FrontendScreens.Confirmation? _lastConfirmation;

    /// <summary>
    /// True while dragging the stack-split slider thumb.
    /// </summary>
    bool _draggingSlider;

    /// <summary>
    /// Pop-in animation progress (<c>0..1</c>).
    /// </summary>
    float _openProgress;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the native Meitou message box when <c>"message"</c> is open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale)
    {
        var confirm = player.Frontend.PendingConfirmation;
        bool isOpen = player.UiVisible && player.FaithfulScreens.IsOpen("message") && confirm is not null;
        if (!isOpen || confirm is null)
        {
            _lastConfirmation = null;
            _draggingSlider = false;
            _openProgress = 0f;
            return false;
        }

        bool firstFrame = !ReferenceEquals(_lastConfirmation, confirm);
        if (firstFrame)
        {
            _lastConfirmation = confirm;
            _draggingSlider = false;
            _openProgress = 0f;
        }

        _openProgress = Math.Clamp(_openProgress + canvas.Motion.DeltaTime / 0.14f, 0f, 1f);
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float boxWidth = confirm.Large ? LargeWidth : DefaultWidth;
        float s = Math.Clamp(MathF.Min(baseScale, (viewportW - 32f) / boxWidth), 0.70f, 1.40f);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = false;

        // Subtle scrim dimming everything beneath the confirmation box.
        canvas.Renderer.Rect(new UiRect(0f, 0f, viewportW, viewportH), UiTokens.Rgba(8, 6, 5, 0.52f * ease));

        // Measure buttons & wrapped body height so long messages never clip.
        var buttons = CollectButtons(confirm);
        float pad = Pad * s;
        float headH = (confirm.Large ? LargeHeaderHeight : HeaderHeight) * s;
        float btnH = ButtonHeight * s;
        float btnGap = ButtonGap * s;
        float minBtnRowW = buttons.Count * 110f * s + (buttons.Count - 1) * btnGap + pad * 2f;
        float w = MathF.Min(viewportW - 32f, MathF.Max(boxWidth * s, minBtnRowW));
        float innerW = w - pad * 2f;

        float bodyPx = (confirm.Large ? LargeBodyPx : 13f) * s;
        float lineStep = canvas.Renderer.LineHeight(bodyPx) + 2f * s;
        var wrapped = !confirm.SplitAmount && !confirm.NameEntry
            ? canvas.Renderer.WrapText(confirm.Text, MathF.Max(80f, innerW - 24f * s), bodyPx)
            : [];
        float bodyH = confirm.SplitAmount || confirm.NameEntry
            ? 96f * s
            : Math.Clamp(wrapped.Count * lineStep + 28f * s, 72f * s, MathF.Min(320f * s, viewportH * 0.50f));

        float totalH = pad + headH + 10f * s + bodyH + 12f * s + btnH + pad;
        float slideY = (1f - ease) * 18f * s;
        var winR = new UiRect(MathF.Round((viewportW - w) * 0.5f), MathF.Round((viewportH - totalH) * 0.46f + slideY), w, totalH);
        canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-70f, -35f));

        // Folded parchment header strip inside the unified rust plate.
        var headR = new UiRect(winR.X + pad, winR.Y + pad, innerW, headH);
        canvas.PaperCard(headR, 4f, dropShadow: false);
        float titlePx = (confirm.Large ? LargeTitlePx : 14.5f) * s;
        string title = canvas.Renderer.FitText(confirm.Title, innerW - 20f * s, titlePx, 0.6f * s, uppercase: true);
        canvas.DrawCenteredText(title, headR, titlePx, canvas.Tokens.Secondary, 0.6f * s);

        // Middle content well.
        var wellR = new UiRect(winR.X + pad, headR.Y + headH + 10f * s, innerW, bodyH);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        if (confirm.SplitAmount)
            DrawSplitAmountBody(canvas, player, wellR, s);
        else if (confirm.NameEntry)
            DrawRenameBody(canvas, player, wellR, firstFrame, s);
        else
            DrawMessageTextBody(canvas, wrapped, bodyPx, lineStep, wellR, s);

        // Bottom buttons row.
        var btnRowR = new UiRect(winR.X + pad, wellR.Y + bodyH + 12f * s, innerW, btnH);
        DrawButtonsRow(canvas, player, buttons, btnRowR, btnGap, s);

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Content Modes

    /// <summary>
    /// Draws scrollable centered/wrapped plain message text inside <paramref name="wellR"/>.
    /// </summary>
    static void DrawMessageTextBody(KitCanvas canvas, IReadOnlyList<string> lines, float px, float lineStep, UiRect wellR, float s)
    {
        float padX = 12f * s, padY = 10f * s;
        var innerR = new UiRect(wellR.X + padX, wellR.Y + padY, MathF.Max(20f, wellR.Width - padX * 2f), MathF.Max(20f, wellR.Height - padY * 2f));
        float contentH = lines.Count * lineStep;
        ulong scrollId = KitMotion.Id(0x7D00u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        float startY = contentH < innerR.Height ? innerR.Y + (innerR.Height - contentH) * 0.5f : innerR.Y - scroll;
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = startY + i * lineStep;
            if (ly + lineStep >= innerR.Y && ly <= innerR.Y + innerR.Height && lines[i].Length > 0)
            {
                float lw = canvas.Renderer.MeasureText(lines[i], px);
                float lx = innerR.X + MathF.Max(0f, (innerR.Width - lw) * 0.5f);
                canvas.Renderer.DrawText(lines[i], lx, ly, px, canvas.Tokens.Main);
            }
        }

        canvas.Renderer.PopClip();
        if (contentH > innerR.Height + 1f)
            canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws the interactive stack-split slider (<c>"Take N of M"</c>, <c>-</c>/<c>+</c> stepper buttons, and draggable brass slider track).
    /// </summary>
    void DrawSplitAmountBody(KitCanvas canvas, PlayerInterface player, UiRect wellR, float s)
    {
        var split = player.StackSplitDialog;
        int max = Math.Max(1, split.Max);
        var labelR = new UiRect(wellR.X + 10f * s, wellR.Y + 10f * s, wellR.Width - 20f * s, 28f * s);
        canvas.DrawCenteredText(Loc.Tr("Take {1} of {2}", split.Amount, max), labelR, 14.5f * s, canvas.Tokens.PaperLight);

        float rowY = wellR.Y + 48f * s;
        float btnSz = 28f * s;
        var lessR = new UiRect(wellR.X + 14f * s, rowY, btnSz, btnSz);
        var moreR = new UiRect(wellR.X + wellR.Width - btnSz - 14f * s, rowY, btnSz, btnSz);
        if (canvas.ForgedButton(KitMotion.Id(0x7D10u), lessR, "-", fontSize: 14f, uppercase: false))
            split.Amount = Math.Clamp(split.Amount - 1, 1, max);
        if (canvas.ForgedButton(KitMotion.Id(0x7D11u), moreR, "+", fontSize: 14f, uppercase: false))
            split.Amount = Math.Clamp(split.Amount + 1, 1, max);

        float trackX = lessR.X + btnSz + 10f * s;
        float trackW = MathF.Max(40f, moreR.X - 10f * s - trackX);
        var hitR = new UiRect(trackX, rowY, trackW, btnSz);
        var (_, pressed, _, _, _) = canvas.Input.Interact(KitMotion.Id(0x7D12u), hitR, focusable: true, silent: true);
        if (pressed) _draggingSlider = true;
        if (_draggingSlider)
        {
            if (canvas.Input.LeftDown)
            {
                float frac = Math.Clamp((canvas.Input.Pointer.X - trackX) / MathF.Max(1f, trackW), 0f, 1f);
                split.Amount = Math.Clamp(1 + (int)MathF.Round(frac * (max - 1)), 1, max);
            }
            else
            {
                _draggingSlider = false;
            }
        }

        float barH = 8f * s;
        var trackR = new UiRect(trackX, rowY + (btnSz - barH) * 0.5f, trackW, barH);
        canvas.Renderer.Rect(trackR, UiTokens.Rgba(10, 8, 7, 0.92f), barH * 0.5f, canvas.Tokens.MetalEdge, 1f);
        float t = max > 1 ? (split.Amount - 1f) / (max - 1f) : 1f;
        canvas.Renderer.Rect(trackR with { Width = trackR.Width * t }, canvas.Tokens.BrassLight, barH * 0.5f);

        float thumbW = 14f * s, thumbH = 24f * s;
        var thumbR = new UiRect(trackX + t * trackW - thumbW * 0.5f, rowY + (btnSz - thumbH) * 0.5f, thumbW, thumbH);
        canvas.Renderer.Rect(thumbR, canvas.Tokens.PaperLight, 3f * s, canvas.Tokens.Secondary, 1.2f);
    }

    /// <summary>
    /// Draws the building rename prompt hint and live text input box.
    /// </summary>
    static void DrawRenameBody(KitCanvas canvas, PlayerInterface player, UiRect wellR, bool firstFrame, float s)
    {
        var hintR = new UiRect(wellR.X + 10f * s, wellR.Y + 10f * s, wellR.Width - 20f * s, 26f * s);
        canvas.DrawCenteredText(Loc.Tr("Leave it empty for the building's own name."), hintR, 12f * s, canvas.Tokens.GreyedBright);

        var boxR = new UiRect(wellR.X + 16f * s, wellR.Y + 46f * s, wellR.Width - 32f * s, 32f * s);
        ulong editId = KitMotion.Id(0x7D20u);
        if (firstFrame)
            canvas.Input.BeginEdit(editId, player.RenameBuildingDialog.NameText, boxR);

        string updated = MeitouPanelHelpers.DrawSearchBox(canvas, editId, KitMotion.Id(0x7D21u),
            boxR, player.RenameBuildingDialog.NameText, Loc.Tr("Rename"), s, showSearchIcon: false);
        player.RenameBuildingDialog.NameText = updated;
    }

    #endregion

    #region Buttons

    /// <summary>
    /// Collects the visible button definitions (<c>ButtonA</c>, optional <c>ButtonB</c> / <c>ButtonC</c>) matching <see cref="FrontendScreens"/>.
    /// </summary>
    static List<(string Widget, string Label, bool Primary)> CollectButtons(FrontendScreens.Confirmation confirm)
    {
        var list = new List<(string, string, bool)>(3)
        {
            ("ButtonA", confirm.OkOnly ? TitleMenu.UpperTr("OK") : confirm.Yes, true),
        };
        if (confirm.OkOnly) return list;

        if (confirm.Middle is { } mid)
        {
            list.Add(("ButtonB", mid.Caption, false));
            list.Add(("ButtonC", confirm.Cancel ?? TitleMenu.UpperTr("CANCEL"), false));
        }
        else
        {
            list.Add(("ButtonB", confirm.Cancel ?? TitleMenu.UpperTr("NO"), false));
        }

        return list;
    }

    /// <summary>
    /// Draws the bottom button row (<c>ButtonA</c> as worn parchment primary action; secondary choices as forged buttons).
    /// </summary>
    static void DrawButtonsRow(KitCanvas canvas, PlayerInterface player, List<(string Widget, string Label, bool Primary)> buttons,
        UiRect rowR, float gap, float s)
    {
        float btnW = (rowR.Width - gap * Math.Max(0, buttons.Count - 1)) / Math.Max(1, buttons.Count);
        for (int i = 0; i < buttons.Count; i++)
        {
            var (widget, label, primary) = buttons[i];
            var btnR = new UiRect(rowR.X + i * (btnW + gap), rowR.Y, btnW, rowR.Height);
            bool clicked;
            if (primary)
            {
                var (hov, pressed, c, _, _) = canvas.Input.Interact(KitMotion.Id(0x7D30u, i), btnR, focusable: true);
                var drawR = pressed ? btnR with { Y = btnR.Y + 1f } : btnR;
                canvas.PaperCard(drawR, 4f, brightness: pressed ? 0.94f : hov ? 1.08f : 1.00f, dropShadow: false);
                canvas.DrawCenteredText(label, drawR, 13f * s, canvas.Tokens.Secondary, 0.7f * s, uppercase: true);
                clicked = c;
            }
            else
            {
                clicked = canvas.ForgedButton(KitMotion.Id(0x7D30u, i), btnR, label, fontSize: 13f);
            }

            if (clicked)
            {
                var e = new MyGuiEvent("message", widget, widget);
                player.InterfaceSounds.SoundForScreen(e);
                player.Frontend.HandleFrontendAction(e);
                return;
            }
        }
    }

    #endregion
}
