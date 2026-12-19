using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// What the Meitou UI's server windows share (the host menu, <see cref="MeitouHostMenuWindow"/>; the players window,
/// <see cref="MeitouPlayersWindow"/>): a floating rust plate that fades and glides in over a backdrop, with a header, a footer with the server's last
/// answer fading in and Close, section captions and wrapped text.
/// </summary>
internal sealed class MeitouServerPlate(float logicalWidth, float logicalHeight, ulong closeId, ulong closeButtonId)
{
    #region Plate

    /// <summary>
    /// Layout proportions in logical pixels.
    /// </summary>
    public const float HeaderHeight = 42f, FooterHeight = 48f, Pad = 14f, LabelHeight = 18f;

    /// <summary>
    /// Open/close timings (seconds) and the open's glide (logical pixels), as the title dialogs'; how long a new status takes to fade in.
    /// </summary>
    const float OpenDuration = 0.22f, CloseDuration = 0.13f, OpenSlidePx = 28f, StatusFade = 0.25f;

    /// <summary>
    /// Open/close progress (0..1).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// The status shown, to start its fade when it changes.
    /// </summary>
    string _shownStatus = "";

    /// <summary>
    /// How far <see cref="_shownStatus"/> has faded in (0..1).
    /// </summary>
    float _statusProgress;

    /// <summary>
    /// Draws the plate while <paramref name="isOpen"/> (and its close fade after): the backdrop, the plate gliding in with its header titled
    /// <paramref name="title"/>, <paramref name="drawBody"/> between the header and the footer (given the body's area and the scale), and the footer
    /// with <paramref name="status"/>. <paramref name="close"/> runs on the header's X or Close; <paramref name="blocked"/> disables input while a
    /// sub-modal sits over the plate. True when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, bool isOpen, string title, (string Text, bool Error) status,
        Action close, Action<UiRect, float> drawBody, bool blocked = false)
    {
        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? OpenDuration : -CloseDuration);
        if (_openProgress <= 0.001f) return false;

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, logicalWidth, logicalHeight);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || blocked || player.FaithfulScreens.IsOpen("message");

        DrawPlate(canvas, viewportW, viewportH, isOpen, title, status, close, drawBody, s);

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// The backdrop, the plate gliding in, its header, the body and the footer.
    /// </summary>
    void DrawPlate(KitCanvas canvas, float viewportW, float viewportH, bool isOpen, string title, (string Text, bool Error) status, Action close,
        Action<UiRect, float> drawBody, float s)
    {
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.5f * ease);

        float winW = MathF.Round(logicalWidth * s), winH = MathF.Round(logicalHeight * s);
        float winY = MathF.Round((viewportH - winH) * 0.5f + (1f - ease) * OpenSlidePx * s);
        var winR = new UiRect(MathF.Round((viewportW - winW) * 0.5f), winY, winW, winH);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);
        if (MeitouDialogWidgets.DrawDialogHeader(canvas, closeId, title, winR, HeaderHeight, Pad, s)) close();

        drawBody(BodyRect(winR, s), s);
        DrawFooter(canvas, winR, status, close, s);
        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// The body's area: between the header and the footer, inside the padding.
    /// </summary>
    static UiRect BodyRect(UiRect winR, float s)
    {
        float top = winR.Y + (HeaderHeight + 12f) * s;
        float bottom = winR.Y + winR.Height - (FooterHeight + 12f) * s;
        return new UiRect(winR.X + Pad * s, top, winR.Width - Pad * 2f * s, bottom - top);
    }

    /// <summary>
    /// The footer: the server's last answer fading in on the left (an error in the bad colour), Close on the right.
    /// </summary>
    void DrawFooter(KitCanvas canvas, UiRect winR, (string Text, bool Error) status, Action close, float s)
    {
        float footH = FooterHeight * s, footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 30f * s, closeW = 110f * s;
        var closeR = new UiRect(winR.X + winR.Width - Pad * s - closeW, footY + (footH - btnH) * 0.5f, closeW, btnH);
        if (canvas.ForgedButton(closeButtonId, closeR, Loc.Tr("Close"), fontSize: 12f)) close();

        var statusR = new UiRect(winR.X + Pad * s, footY + 6f * s, closeR.X - winR.X - Pad * 2f * s, footH - 12f * s);
        DrawStatus(canvas, status, statusR, s);
    }

    /// <summary>
    /// The server's last answer, fading in when it changes.
    /// </summary>
    void DrawStatus(KitCanvas canvas, (string Text, bool Error) status, UiRect r, float s)
    {
        var (text, error) = status;
        if (text != _shownStatus) (_shownStatus, _statusProgress) = (text, 0f);
        _statusProgress = canvas.Motion.Advance(_statusProgress, StatusFade);
        if (text.Length == 0) return;

        canvas.Renderer.PushOpacity(_statusProgress);
        DrawWrapped(canvas, text, r, 11.5f * s, error ? canvas.Tokens.BadBright : canvas.Tokens.BrassLight, centred: true);
        canvas.Renderer.PopOpacity();
    }

    #endregion

    #region Shared pieces

    /// <summary>
    /// A section's caption over <paramref name="r"/>; returns the rest of <paramref name="r"/> under it.
    /// </summary>
    public static UiRect DrawLabel(KitCanvas canvas, string caption, UiRect r, float s)
    {
        float px = 11f * s, labelH = LabelHeight * s;
        canvas.Renderer.DrawText(caption, r.X + 1f * s, r.Y + (labelH - canvas.Renderer.LineHeight(px)) * 0.5f, px, canvas.Tokens.BrassLight,
            0.8f * s, uppercase: true);

        return new UiRect(r.X, r.Y + labelH, r.Width, MathF.Max(10f, r.Height - labelH));
    }

    /// <summary>
    /// <paramref name="text"/> wrapped in <paramref name="r"/>, as many lines as fit (<paramref name="centred"/>: the lines centred vertically).
    /// </summary>
    public static void DrawWrapped(KitCanvas canvas, string text, UiRect r, float px, System.Numerics.Vector4 colour, bool centred = false)
    {
        var lines = canvas.Renderer.WrapText(text, r.Width, px);
        float lineH = canvas.Renderer.LineHeight(px) + 1f;
        int count = Math.Max(1, Math.Min(lines.Count, (int)(r.Height / lineH)));
        float y = centred ? r.Y + (r.Height - count * lineH) * 0.5f : r.Y;
        for (int i = 0; i < count && i < lines.Count; i++) canvas.Renderer.DrawText(lines[i], r.X, y + i * lineH, px, colour);
    }

    #endregion
}
