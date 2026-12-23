using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Title;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The server join rules window in the Meitou UI (<see cref="ServerRulesPrompt"/>): a centred rust plate that reveals each rule sequentially after
/// a 5-second reading pause with a smooth fade-in, requires each rule to be individually checked and "I understand" typed before Accept activates,
/// and offers Leave server to disconnect without accepting. Opened read-only via <c>/rules</c>. Runs on both Vulkan and Metal through
/// <see cref="KitCanvas"/>.
/// </summary>
internal sealed class MeitouServerRulesWindow
{
    #region Constants & state

    /// <summary>
    /// Logical window dimensions (<see cref="MeitouDialogWidgets.ComputeScale"/>).
    /// </summary>
    const float LogicalWidth = 920f, LogicalHeight = 680f;

    /// <summary>
    /// Layout metrics in logical pixels.
    /// </summary>
    const float HeaderHeight = 46f, Pad = 24f, MandatoryFooterHeight = 110f, ReadOnlyFooterHeight = 56f, FieldHeight = 38f, ButtonWidth = 176f;

    /// <summary>
    /// Open/close animation durations (seconds) and vertical open glide (logical pixels).
    /// </summary>
    const float OpenDuration = 0.20f, CloseDuration = 0.13f, OpenSlidePx = 22f;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/> (reserved <c>0x8F6x</c> block).
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8F60u), IdAccept = KitMotion.Id(0x8F61u), IdLeave = KitMotion.Id(0x8F62u),
        IdTyped = KitMotion.Id(0x8F63u), IdRulesScroll = KitMotion.Id(0x8F64u);

    /// <summary>
    /// Widget id scope for individual checkable rule rows (<c>0x8F70</c>).
    /// </summary>
    const uint RuleRowScope = 0x8F70u;

    /// <summary>
    /// Open and close animation progress (0..1).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// Tracks how many rules were visible on the previous frame so a newly released rule auto-scrolls into view.
    /// </summary>
    int _lastReleasedCount;

    /// <summary>
    /// The rules hash for which the confirmation text box has already auto-focused once the timer finished.
    /// </summary>
    string? _focusedForHash;

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the server join rules window while <see cref="ServerRulesPrompt.IsOpen"/> (and during its close fade); returns true when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var prompt = player.RulesPrompt;
        bool isOpen = player.UiVisible && prompt.IsOpen && prompt.Shown is not null;
        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? OpenDuration : -CloseDuration);
        if (!isOpen)
        {
            if (canvas.Input.EditingId == IdTyped) canvas.Input.CancelEdit();
            _lastReleasedCount = 0;
            _focusedForHash = null;
        }

        if (_openProgress <= 0.001f || prompt.Shown is not { } payload) return false;

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth, LogicalHeight);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || player.FaithfulScreens.IsOpen("message");

        DrawPlate(canvas, prompt, payload, viewportW, viewportH, isOpen, s);

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// Handles keyboard input while the rules window is open: read-only closes on Escape or Enter; mandatory mode confirms on Enter once unlocked
    /// and never dismisses on Escape (cancelling text edit only).
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        var prompt = player.RulesPrompt;
        if (prompt.ReadOnly)
        {
            if (key is Key.Escape or Key.Enter)
            {
                prompt.CloseReadOnly();
                return true;
            }

            return false;
        }

        if (key == Key.Enter)
        {
            if (input.EditingId == IdTyped) prompt.Typed = input.EditBuffer;
            prompt.Confirm();
            return true;
        }

        if (key == Key.Escape && input.EditingId == IdTyped) input.CancelEdit();
        return key == Key.Escape;
    }

    #endregion

    #region Plate & header

    /// <summary>
    /// Draws the backdrop, sliding rust plate, header, scrollable rules list, and footer.
    /// </summary>
    void DrawPlate(KitCanvas canvas, ServerRulesPrompt prompt, ServerRulesPayload payload, float viewportW, float viewportH, bool isOpen, float s)
    {
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, (prompt.ReadOnly ? 0.60f : 0.78f) * ease);

        float winW = MathF.Round(LogicalWidth * s);
        float winH = MathF.Round(LogicalHeight * s);
        float winY = MathF.Round((viewportH - winH) * 0.5f + (1f - ease) * OpenSlidePx * s);
        var winR = new UiRect(MathF.Round((viewportW - winW) * 0.5f), winY, winW, winH);
        if (isOpen)
        {
            canvas.Input.Cover(new UiRect(0f, 0f, viewportW, viewportH), PointerSurface.Window);
            canvas.Input.RegisterOverlayHitArea(winR);
        }

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);
        DrawHeader(canvas, prompt, payload, winR, s);

        float pad = Pad * s;
        float footH = (prompt.ReadOnly ? ReadOnlyFooterHeight : MandatoryFooterHeight) * s;
        float bodyTop = winR.Y + HeaderHeight * s + 12f * s;
        if (!prompt.ReadOnly)
        {
            float introPx = 13.5f * s;
            float introH = canvas.Renderer.LineHeight(introPx);
            canvas.Renderer.DrawText(Loc.Tr("Please read and check each rule as it appears."), winR.X + pad, bodyTop, introPx,
                canvas.Tokens.GreyedBright);
            bodyTop += introH + 6f * s;
            if (prompt.ReturningPlayer)
            {
                canvas.Renderer.DrawText(ServerRulesPrompt.FrozenNotice, winR.X + pad, bodyTop, introPx, canvas.Tokens.BrassLight);
                bodyTop += introH + 6f * s;
            }

            bodyTop += 4f * s;
        }

        float bodyBottom = winR.Y + winR.Height - footH - 12f * s;
        var listR = new UiRect(winR.X + pad, bodyTop, winR.Width - pad * 2f, MathF.Max(120f, bodyBottom - bodyTop));
        DrawRulesList(canvas, prompt, payload, listR, s);

        var footR = new UiRect(winR.X, winR.Y + winR.Height - footH, winR.Width, footH);
        if (prompt.ReadOnly) DrawReadOnlyFooter(canvas, prompt, footR, s);
        else DrawMandatoryFooter(canvas, prompt, payload, footR, isOpen, s);

        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// Draws the header bar: with a close button in read-only mode, or a checked/shown counter on the right in mandatory mode.
    /// </summary>
    static void DrawHeader(KitCanvas canvas, ServerRulesPrompt prompt, ServerRulesPayload payload, UiRect winR, float s)
    {
        if (prompt.ReadOnly)
        {
            if (MeitouDialogWidgets.DrawDialogHeader(canvas, IdClose, Loc.Tr("Server rules"), winR, HeaderHeight, Pad, s))
                prompt.CloseReadOnly();
            return;
        }

        var t = canvas.Tokens;
        float headH = HeaderHeight * s;
        float pad = Pad * s;
        canvas.Renderer.Rect(new UiRect(winR.X, winR.Y, winR.Width, headH), UiTokens.Rgba(12, 9, 8, 0.55f), t.RadiusCard * s);
        canvas.Rule(winR.X + 1f, winR.Y + headH, winR.Width - 2f);

        float titlePx = 15f * s;
        float titleY = winR.Y + (headH - canvas.Renderer.LineHeight(titlePx)) * 0.5f;
        canvas.Renderer.DrawText(Loc.Tr("Server rules"), winR.X + pad, titleY, titlePx, t.PaperLight, 1.0f * s, uppercase: true);

        string counter = prompt.ReleasedCount < payload.Rules.Count
            ? Loc.Tr("{1} / {2} rules shown", prompt.ReleasedCount, payload.Rules.Count)
            : Loc.Tr("{1} / {2} rules checked", prompt.CheckedCount, payload.Rules.Count);
        float counterPx = 12.5f * s;
        float counterW = canvas.Renderer.MeasureText(counter, counterPx);
        float counterY = winR.Y + (headH - canvas.Renderer.LineHeight(counterPx)) * 0.5f;
        var counterTone = prompt.AllChecked ? t.Good : t.BrassLight;
        canvas.Renderer.DrawText(counter, winR.X + winR.Width - pad - counterW, counterY, counterPx, counterTone);
    }

    #endregion

    #region Rules list

    /// <summary>
    /// Draws the scrollable warm well of released rules with per-rule fade-in and clickable checkboxes.
    /// </summary>
    void DrawRulesList(KitCanvas canvas, ServerRulesPrompt prompt, ServerRulesPayload payload, UiRect wellR, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        int released = prompt.ReleasedCount;
        float padX = 12f * s, padY = 10f * s, rowGap = 8f * s;
        var innerR = new UiRect(wellR.X + padX, wellR.Y + padY, MathF.Max(40f, wellR.Width - padX * 2f - 10f * s),
            MathF.Max(40f, wellR.Height - padY * 2f));

        float px = 14.5f * s;
        float lineStep = canvas.Renderer.LineHeight(px) + 3f * s;
        float checkSize = prompt.ReadOnly ? 0f : 20f * s;
        float numW = 34f * s;
        float textLeftOffset = (prompt.ReadOnly ? 14f * s : 14f * s + checkSize + 12f * s) + numW;
        float textW = MathF.Max(80f, innerR.Width - textLeftOffset - 14f * s);

        var wrapped = new List<IReadOnlyList<string>>(released);
        var heights = new float[released];
        float contentH = 0f;
        float rowPadY = 11f * s;
        for (int i = 0; i < released; i++)
        {
            var lines = canvas.Renderer.WrapText(payload.Rules[i], textW, px);
            wrapped.Add(lines);
            float h = MathF.Max(44f * s, Math.Max(1, lines.Count) * lineStep + rowPadY * 2f);
            heights[i] = h;
            contentH += h + (i + 1 < released ? rowGap : 0f);
        }

        if (!prompt.ReadOnly && released > _lastReleasedCount)
        {
            if (_lastReleasedCount > 0 && contentH > innerR.Height)
                canvas.Input.SetScroll(IdRulesScroll, contentH - innerR.Height);
            _lastReleasedCount = released;
        }

        float scroll = canvas.Input.Scroll(IdRulesScroll, wellR, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 14f * s);
        canvas.Renderer.PushClip(innerR);

        float y = innerR.Y - scroll;
        for (int i = 0; i < released; i++)
        {
            var rowR = new UiRect(innerR.X, y, innerR.Width, heights[i]);
            if (rowR.Y + rowR.Height >= innerR.Y - 4f && rowR.Y <= innerR.Y + innerR.Height + 4f)
                DrawRuleRow(canvas, prompt, i, wrapped[i], rowR, checkSize, numW, textLeftOffset, px, lineStep, rowPadY, s);

            y += heights[i] + rowGap;
        }

        canvas.Renderer.PopClip();
        if (contentH > innerR.Height + 1f)
            canvas.Scrollbar(IdRulesScroll, wellR, contentH, innerR.Height, insetRight: 4f, padY: 4f);
    }

    /// <summary>
    /// Draws a single released rule row with its fade-in opacity, optional checkbox, number, and wrapped text.
    /// </summary>
    static void DrawRuleRow(KitCanvas canvas, ServerRulesPrompt prompt, int index, IReadOnlyList<string> lines, UiRect rowR,
        float checkSize, float numW, float textLeftOffset, float px, float lineStep, float rowPadY, float s)
    {
        float opacity = prompt.RuleOpacity(index);
        if (opacity <= 0.001f) return;

        bool isChecked = !prompt.ReadOnly && prompt.IsChecked(index);
        bool hovered = false;
        if (!prompt.ReadOnly)
        {
            var (hov, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(RuleRowScope, index), rowR, focusable: true);
            hovered = hov;
            if (clicked) prompt.ToggleRule(index);
        }

        canvas.Renderer.PushOpacity(opacity);

        var t = canvas.Tokens;
        var fill = isChecked
            ? UiTokens.Rgba(72, 62, 44, hovered ? 0.50f : 0.36f)
            : UiTokens.Rgba(20, 17, 14, hovered ? 0.92f : 0.78f);
        var rim = isChecked
            ? t.BrassLight with { W = hovered ? 0.72f : 0.55f }
            : hovered
                ? t.PaperLight with { W = 0.40f }
                : t.PlateRimSoft;
        canvas.Renderer.Rect(rowR, fill, 4f * s, rim, isChecked ? 1.2f * s : 1f * s);

        float x = rowR.X + 14f * s;
        if (!prompt.ReadOnly)
        {
            var checkR = new UiRect(x, rowR.Y + (rowR.Height - checkSize) * 0.5f, checkSize, checkSize);
            MeitouDialogWidgets.DrawCheckboxVisual(canvas, checkR, isChecked, hovered, s);
            x += checkSize + 12f * s;
        }

        string num = string.Create(CultureInfo.InvariantCulture, $"{index + 1}.");
        float numY = rowR.Y + rowPadY;
        canvas.Renderer.DrawText(num, x, numY, px, isChecked ? t.Good : t.BrassLight);

        var ink = prompt.ReadOnly || isChecked || hovered ? t.PaperLight : t.Main;
        float textX = rowR.X + textLeftOffset;
        for (int l = 0; l < lines.Count; l++)
            canvas.Renderer.DrawText(lines[l], textX, rowR.Y + rowPadY + l * lineStep, px, ink);

        canvas.Renderer.PopOpacity();
    }

    #endregion

    #region Footer

    /// <summary>
    /// Draws the read-only footer: <c>/rules</c> hint on the left and a Close button on the right.
    /// </summary>
    static void DrawReadOnlyFooter(KitCanvas canvas, ServerRulesPrompt prompt, UiRect footR, float s)
    {
        float pad = Pad * s;
        canvas.Rule(footR.X + 1f, footR.Y, footR.Width - 2f);

        float btnW = 148f * s, btnH = 34f * s;
        var btnR = new UiRect(footR.X + footR.Width - pad - btnW, footR.Y + (footR.Height - btnH) * 0.5f, btnW, btnH);
        if (canvas.PaperButton(IdClose, btnR, Loc.Tr("Close"), fontSize: 12.5f)) prompt.CloseReadOnly();

        float hintPx = 12f * s;
        float hintY = footR.Y + (footR.Height - canvas.Renderer.LineHeight(hintPx)) * 0.5f;
        string hint = canvas.Renderer.FitText(prompt.StatusPrompt, MathF.Max(40f, btnR.X - footR.X - pad * 2f), hintPx);
        canvas.Renderer.DrawText(hint, footR.X + pad, hintY, hintPx, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// Draws the mandatory footer: either the 5-second reading countdown and progress bar, or the "I understand" input box once all rules have
    /// been shown for 5 seconds, flanked by Leave server and Accept.
    /// </summary>
    void DrawMandatoryFooter(KitCanvas canvas, ServerRulesPrompt prompt, ServerRulesPayload payload, UiRect footR, bool isOpen, float s)
    {
        float pad = Pad * s, btnW = ButtonWidth * s, fieldH = FieldHeight * s, gap = 14f * s;
        canvas.Rule(footR.X + 1f, footR.Y, footR.Width - 2f);

        float statusPx = 13.5f * s;
        float statusH = canvas.Renderer.LineHeight(statusPx);
        var statusR = new UiRect(footR.X + pad, footR.Y + 12f * s, footR.Width - pad * 2f, statusH);
        var statusTone = !prompt.TimerComplete ? canvas.Tokens.BrassLight : (prompt.AllChecked ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
        canvas.DrawCenteredText(prompt.StatusPrompt, statusR, statusPx, statusTone);

        float rowY = footR.Y + footR.Height - pad * 0.7f - fieldH;
        var leaveR = new UiRect(footR.X + pad, rowY, btnW, fieldH);
        var acceptR = new UiRect(footR.X + footR.Width - pad - btnW, rowY, btnW, fieldH);

        if (canvas.ForgedButton(IdLeave, leaveR, Loc.Tr("Leave server"), danger: true, fontSize: 12f))
            prompt.LeaveServer();

        float midX = leaveR.X + btnW + gap;
        float midW = MathF.Max(120f * s, acceptR.X - gap - midX);
        if (!prompt.TimerComplete)
        {
            DrawWaitProgress(canvas, new UiRect(midX, rowY + (fieldH - 8f * s) * 0.5f, midW, 8f * s), prompt.StepProgress, s);
            canvas.ForgedButton(IdAccept, acceptR, Loc.Tr("Accept"), disabled: true, fontSize: 12f);
            return;
        }

        var boxR = new UiRect(midX, rowY, midW, fieldH);
        if (isOpen && _focusedForHash != payload.Hash)
        {
            _focusedForHash = payload.Hash;
            canvas.Input.BeginEdit(IdTyped, prompt.Typed, boxR);
        }

        string typed = MeitouDialogWidgets.DrawTextInput(canvas, IdTyped, boxR, prompt.Typed, WarningPrompt.Phrase, s, fontSize: 14.5f);
        if (typed != prompt.Typed) prompt.Typed = typed;

        bool clicked = prompt.CanAccept
            ? canvas.PaperButton(IdAccept, acceptR, Loc.Tr("Accept"), fontSize: 12.5f)
            : canvas.ForgedButton(IdAccept, acceptR, Loc.Tr("Accept"), disabled: true, fontSize: 12f);
        if (clicked) prompt.Confirm();
    }

    /// <summary>
    /// Draws a compact recessed progress bar showing elapsed time through the current 5-second rule reading interval.
    /// </summary>
    static void DrawWaitProgress(KitCanvas canvas, UiRect r, float progress, float s)
    {
        float rad = 3f * s;
        canvas.Renderer.Rect(r, canvas.Tokens.WellFill, rad, canvas.Tokens.PlateRimSoft, 1f * s);
        float fillW = MathF.Max(0f, (r.Width - 2f * s) * Math.Clamp(progress, 0f, 1f));
        if (fillW > 1f)
            canvas.Renderer.Rect(new UiRect(r.X + 1f * s, r.Y + 1f * s, fillW, MathF.Max(1f, r.Height - 2f * s)), canvas.Tokens.BrassLight, rad);
    }

    #endregion
}
