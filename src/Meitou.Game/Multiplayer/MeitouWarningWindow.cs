using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Title;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// A moderator's warning in the Meitou UI (<see cref="WarningPrompt"/>): a rust plate in the middle of a darkened screen with "You have been warned"
/// large in Kenshi's western stamp face (<see cref="Rendering.Ui.MeitouUiRenderer.DrawBannerText"/>), the reason under it, who warned and when, and a
/// box the player types "I understand" in before Close lets them go; Esc does not. Runs on both Vulkan and Metal through <see cref="KitCanvas"/>.
/// </summary>
internal sealed class MeitouWarningWindow
{
    #region Constants and state

    /// <summary>
    /// Logical window dimensions (<see cref="MeitouDialogWidgets.ComputeScale"/>).
    /// </summary>
    const float LogicalWidth = 1000f, LogicalHeight = 560f;

    /// <summary>
    /// Layout in logical pixels: the padding, the title's band and type size, the reason's type size, the box's and the button's sizes.
    /// </summary>
    const float Pad = 36f, TitleHeight = 120f, TitlePx = 76f, ReasonPx = 19f, FieldWidth = 380f, FieldHeight = 38f, ButtonWidth = 170f;

    /// <summary>
    /// Open and close fade durations (seconds) and the open glide (logical pixels).
    /// </summary>
    const float OpenDuration = 0.20f, CloseDuration = 0.13f, OpenSlidePx = 22f;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/> (reserved <c>0x8F4x</c> block).
    /// </summary>
    static readonly ulong IdTyped = KitMotion.Id(0x8F40u), IdClose = KitMotion.Id(0x8F41u), IdReasonScroll = KitMotion.Id(0x8F42u);

    /// <summary>
    /// Open and close progress (0..1).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// The warning the box was last focused for: a new one takes the keyboard at once.
    /// </summary>
    long _focusedFor = -1;

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the warning while <see cref="WarningPrompt.IsOpen"/> (and during its close fade); true when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var prompt = player.Warning;
        bool isOpen = player.UiVisible && prompt.IsOpen && prompt.Shown is not null;
        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? OpenDuration : -CloseDuration);
        if (!isOpen && canvas.Input.EditingId == IdTyped) canvas.Input.CancelEdit();
        if (_openProgress <= 0.001f || prompt.Shown is not { } warning) return false;

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth, LogicalHeight);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || player.FaithfulScreens.IsOpen("message");

        DrawPlate(canvas, prompt, warning, viewportW, viewportH, isOpen, s);

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// A key while the warning is open: Enter closes it once the phrase is typed; the box takes Esc (ends the editing); every other key is the box's
    /// or nobody's. True when taken.
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (key == Key.Enter)
        {
            if (input.EditingId == IdTyped) player.Warning.Typed = input.EditBuffer;
            player.Warning.Confirm();
            return true;
        }

        if (key == Key.Escape && input.EditingId == IdTyped) input.CancelEdit();
        return key == Key.Escape;
    }

    #endregion

    #region Plate

    /// <summary>
    /// Draws the darkened screen and the plate: the stamped title, the reason, the byline, the box and Close.
    /// </summary>
    void DrawPlate(KitCanvas canvas, WarningPrompt prompt, HostWarning warning, float viewportW, float viewportH, bool isOpen, float s)
    {
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.78f * ease);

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

        float pad = Pad * s;
        var titleR = new UiRect(winR.X + pad, winR.Y + pad * 0.6f, winR.Width - pad * 2f, TitleHeight * s);
        canvas.Renderer.DrawBannerText(WarningPrompt.Title, titleR, TitlePx * s, canvas.Tokens.BadBright, letterSpacing: 3f * s);

        var footR = DrawFooter(canvas, prompt, winR, isOpen, warning.Id, s);
        float reasonTop = titleR.Y + titleR.Height + 10f * s;
        var reasonR = new UiRect(winR.X + pad, reasonTop, winR.Width - pad * 2f, footR.Y - reasonTop - 12f * s);
        DrawReason(canvas, warning, reasonR, s);
        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// Draws the reason, wrapped and centred (scrolling when long), over who warned and when.
    /// </summary>
    static void DrawReason(KitCanvas canvas, HostWarning warning, UiRect r, float s)
    {
        float bylinePx = 13f * s;
        float bylineH = canvas.Renderer.LineHeight(bylinePx);
        var wellR = r with { Height = r.Height - bylineH - 10f * s };
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float px = ReasonPx * s;
        float padX = 18f * s, padY = 12f * s;
        var innerR = new UiRect(wellR.X + padX, wellR.Y + padY, wellR.Width - padX * 2f, wellR.Height - padY * 2f);
        var lines = canvas.Renderer.WrapText(warning.Reason, innerR.Width, px);
        float step = canvas.Renderer.LineHeight(px) + 4f * s;
        float contentH = lines.Count * step;
        float scroll = canvas.Input.Scroll(IdReasonScroll, wellR, contentH, viewHeight: innerR.Height);
        float top = innerR.Y + MathF.Max(0f, (innerR.Height - contentH) * 0.5f) - scroll;

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < lines.Count; i++)
        {
            var lineR = new UiRect(innerR.X, top + i * step, innerR.Width, step);
            canvas.DrawCenteredText(lines[i], lineR, px, canvas.Tokens.PaperLight);
        }

        canvas.Renderer.PopClip();
        var bylineR = new UiRect(r.X, r.Y + r.Height - bylineH, r.Width, bylineH);
        canvas.DrawCenteredText(WarningPrompt.Byline(warning), bylineR, bylinePx, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// Draws what the box asks for, the box (focused once for each new warning) and Close, live once the phrase is typed; returns the footer's
    /// bounds.
    /// </summary>
    UiRect DrawFooter(KitCanvas canvas, WarningPrompt prompt, UiRect winR, bool isOpen, long warningId, float s)
    {
        float pad = Pad * s, fieldH = FieldHeight * s, gap = 12f * s;
        float hintPx = 13.5f * s;
        float hintH = canvas.Renderer.LineHeight(hintPx);
        float footH = hintH + 8f * s + fieldH;
        var footR = new UiRect(winR.X + pad, winR.Y + winR.Height - pad - footH, winR.Width - pad * 2f, footH);
        canvas.DrawCenteredText(WarningPrompt.Instruction, footR with { Height = hintH }, hintPx, canvas.Tokens.Main);

        float fieldW = FieldWidth * s, buttonW = ButtonWidth * s;
        float rowX = footR.X + (footR.Width - fieldW - gap - buttonW) * 0.5f;
        var boxR = new UiRect(rowX, footR.Y + footR.Height - fieldH, fieldW, fieldH);
        if (isOpen && _focusedFor != warningId)
        {
            _focusedFor = warningId;
            canvas.Input.BeginEdit(IdTyped, prompt.Typed, boxR);
        }

        string typed = MeitouDialogWidgets.DrawTextInput(canvas, IdTyped, boxR, prompt.Typed, WarningPrompt.Phrase, s, fontSize: 15f);
        if (typed != prompt.Typed) prompt.Typed = typed;

        var closeR = new UiRect(boxR.X + fieldW + gap, boxR.Y, buttonW, fieldH);
        if (canvas.ForgedButton(IdClose, closeR, Loc.Tr("Close"), disabled: !prompt.Understood, fontSize: 12f)) prompt.Confirm();
        return footR;
    }

    #endregion
}
