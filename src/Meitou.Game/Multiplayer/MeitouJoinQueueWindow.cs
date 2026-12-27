using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Title;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Native Meitou UI modal for waiting in a server join queue (<see cref="IServerJoin.QueueState"/>): shows the target server, queue position
/// (or full-server retry countdown), animated progress shimmer, elapsed wait time, and a Cancel button. Runs on both Vulkan and Metal through
/// <see cref="KitCanvas"/>.
/// </summary>
internal sealed class MeitouJoinQueueWindow
{
    #region Constants and state

    /// <summary>
    /// Logical window dimensions (<see cref="MeitouDialogWidgets.ComputeScale"/>).
    /// </summary>
    const float LogicalWidth = 520f, LogicalHeight = 310f;

    /// <summary>
    /// Layout measurements in logical pixels.
    /// </summary>
    const float Pad = 28f, HeaderHeight = 46f, ShimmerHeight = 10f, ButtonWidth = 148f, ButtonHeight = 34f;

    /// <summary>
    /// Open and close fade durations (seconds) and the open glide (logical pixels).
    /// </summary>
    const float OpenDuration = 0.18f, CloseDuration = 0.12f, OpenSlidePx = 18f;

    /// <summary>
    /// Stable widget id for <see cref="KitInput"/> (reserved <c>0x8F8x</c> block).
    /// </summary>
    static readonly ulong IdCancel = KitMotion.Id(0x8F80u);

    /// <summary>
    /// Open and close animation progress (0..1).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// Last queue state drawn so the close fade keeps the final text visible.
    /// </summary>
    JoinQueueState? _lastState;

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the join queue modal while <see cref="IServerJoin.QueueState"/> is active (and during its close fade); true when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var live = player.UiVisible ? player.MultiplayerDialog.Joins?.QueueState : null;
        if (live is not null) _lastState = live;

        bool isOpen = live is not null;
        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? OpenDuration : -CloseDuration);
        if (_openProgress <= 0.001f || _lastState is not { } state)
        {
            if (!isOpen) _lastState = null;
            return false;
        }

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth, LogicalHeight);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || player.FaithfulScreens.IsOpen("message");

        DrawPlate(canvas, player, state, viewportW, viewportH, isOpen, s);

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// Handles Escape while the join queue modal is open by cancelling the queued join; true when consumed.
    /// </summary>
    public bool HandleKey(PlayerInterface player, Key key)
    {
        if (key != Key.Escape) return true;

        CancelQueue(player);
        return true;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the darkened backdrop and centered rust plate with header, queue status, shimmer bar, elapsed time and Cancel button.
    /// </summary>
    void DrawPlate(KitCanvas canvas, PlayerInterface player, JoinQueueState state, float viewportW, float viewportH, bool isOpen, float s)
    {
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.72f * ease);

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

        DrawHeader(canvas, winR, s);
        DrawBody(canvas, winR, state, s);
        DrawFooter(canvas, player, winR, s);

        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// Draws the modal title and divider rule.
    /// </summary>
    static void DrawHeader(KitCanvas canvas, UiRect winR, float s)
    {
        float hdrH = HeaderHeight * s;
        float titlePx = 15f * s;
        string title = Loc.Tr("Server queue");
        float lineH = canvas.Renderer.LineHeight(titlePx);
        canvas.Renderer.DrawText(title, winR.X + Pad * s, winR.Y + (hdrH - lineH) * 0.5f, titlePx, canvas.Tokens.PaperLight, 1.2f * s,
            uppercase: true);
        canvas.Rule(winR.X + 1f, winR.Y + hdrH, winR.Width - 2f);
    }

    /// <summary>
    /// Draws the server display name, queue position or full-server status, reason subtitle, animated shimmer and elapsed time.
    /// </summary>
    static void DrawBody(KitCanvas canvas, UiRect winR, JoinQueueState state, float s)
    {
        float pad = Pad * s;
        float innerW = winR.Width - pad * 2f;
        float y = winR.Y + HeaderHeight * s + 16f * s;

        DrawCentred(canvas, state.ServerDisplay, winR.X + pad, y, innerW, 13f * s, canvas.Tokens.BrassLight);
        y += canvas.Renderer.LineHeight(13f * s) + 14f * s;

        var wellR = new UiRect(winR.X + pad, y, innerW, 92f * s);
        canvas.Well(wellR, 6f);

        string headline = state.ServerQueue is { } queue
            ? Loc.Tr("Position {1} of {2}", queue.Position, queue.Total)
            : Loc.Tr("Server is full");
        string detail = FormatDetail(state);

        float headPx = 24f * s;
        float detailPx = 12.5f * s;
        float headH = canvas.Renderer.LineHeight(headPx);
        float detailH = canvas.Renderer.LineHeight(detailPx);
        float blockH = headH + 8f * s + detailH;
        float textY = wellR.Y + (wellR.Height - blockH) * 0.5f;

        DrawCentred(canvas, headline, wellR.X + 12f * s, textY, wellR.Width - 24f * s, headPx, canvas.Tokens.PaperLight);
        DrawCentred(canvas, detail, wellR.X + 12f * s, textY + headH + 8f * s, wellR.Width - 24f * s, detailPx, canvas.Tokens.BrassLight);

        y = wellR.Y + wellR.Height + 16f * s;
        DrawShimmer(canvas, new UiRect(winR.X + pad, y, innerW, ShimmerHeight * s), s);

        y += ShimmerHeight * s + 12f * s;
        string elapsed = Loc.Tr("Time in queue: {1}", ServerSessions.FormatElapsed(state.ElapsedSeconds));
        DrawCentred(canvas, elapsed, winR.X + pad, y, innerW, 12f * s, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// Draws the footer Cancel button.
    /// </summary>
    static void DrawFooter(KitCanvas canvas, PlayerInterface player, UiRect winR, float s)
    {
        float btnW = ButtonWidth * s;
        float btnH = ButtonHeight * s;
        var btnR = new UiRect(winR.X + (winR.Width - btnW) * 0.5f, winR.Y + winR.Height - Pad * s - btnH + 6f * s, btnW, btnH);
        if (canvas.ForgedButton(IdCancel, btnR, Loc.Tr("Cancel"), fontSize: 13f)) CancelQueue(player);
    }

    /// <summary>
    /// Cancels the queued join and clears the Multiplayer window's connecting status line.
    /// </summary>
    static void CancelQueue(PlayerInterface player)
    {
        player.MultiplayerDialog.Joins?.Cancel();
        player.MultiplayerDialog.ClearStatus();
    }

    /// <summary>
    /// Localised detail line for the current queue state.
    /// </summary>
    static string FormatDetail(JoinQueueState state)
    {
        if (state.ServerQueue is { } queue)
        {
            return queue.Reason switch
            {
                QueueReason.Full => Loc.Tr("The server is full. Waiting for a slot to open..."),
                QueueReason.Busy => Loc.Tr("The server is busy. Waiting to join..."),
                _ => Loc.Tr("Waiting in the login queue..."),
            };
        }

        return state.RetryInSeconds > 0
            ? Loc.Tr("Waiting for a slot (retrying in {1}s)...", state.RetryInSeconds)
            : Loc.Tr("Checking for an open slot...");
    }

    /// <summary>
    /// Draws a single line of text horizontally centred inside <paramref name="width"/>.
    /// </summary>
    static void DrawCentred(KitCanvas canvas, string text, float x, float y, float width, float px, Vector4 colour)
    {
        float textW = canvas.Renderer.MeasureText(text, px);
        float drawX = x + MathF.Max(0f, (width - textW) * 0.5f);
        canvas.Renderer.DrawText(text, drawX, y, px, colour);
    }

    /// <summary>
    /// Sunken strip with a sweeping brass band indicating active queue waiting.
    /// </summary>
    static void DrawShimmer(KitCanvas canvas, UiRect r, float s)
    {
        canvas.Well(r, 4f);

        float band = r.Width * 0.28f;
        float phase = canvas.Motion.Time * 0.7f % 1f;
        float x = r.X - band + phase * (r.Width + band);
        canvas.Renderer.PushClip(r);
        canvas.Renderer.Rect(new UiRect(x, r.Y + 1f, band, r.Height - 2f), canvas.Tokens.Brass with { W = 0.34f }, 4f * s);
        canvas.Renderer.PopClip();
    }

    #endregion
}
