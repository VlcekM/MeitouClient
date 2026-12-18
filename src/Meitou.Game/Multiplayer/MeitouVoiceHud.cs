using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Proximity voice chat HUD pills in the Meitou UI (docs/replication.md "Proximity voice chat"): drawn on <see cref="KitCanvas"/> in the HUD dock
/// pass (both Vulkan and Metal) below the chat dock, showing when this player is transmitting (or muted in Voice activation mode) and listing nearby
/// active remote speakers with a subtle loudness meter. Clicks pass straight through.
/// </summary>
internal sealed class MeitouVoiceHud
{
    #region Layout

    /// <summary>
    /// Pill dimensions and spacing in logical pixels.
    /// </summary>
    const float FontSize = 12f, PillHeight = 24f, PillGap = 4f, PadX = 9f, DotSize = 7f, DotGap = 6f, MaxWidth = 240f, Margin = 12f;

    /// <summary>
    /// Bright green accent for active speech.
    /// </summary>
    static readonly Vector4 SpeakingAccent = new(0.45f, 0.92f, 0.55f, 1f);

    /// <summary>
    /// Draws active voice pills below <paramref name="chatBounds"/> (or top-left when <paramref name="chatBounds"/> is empty).
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect chatBounds, float viewportW, float viewportH, float baseScale)
    {
        var voice = player.Voice;
        if (!voice.Active || HudComposer.DocksHidden(player)) return;

        bool showLocalTalking = voice.Transmitting;
        bool showLocalMuted = !showLocalTalking && voice.SelfMuted && voice.VoiceActivation;
        var speakers = voice.ActiveSpeakers;
        if (!showLocalTalking && !showLocalMuted && speakers.Count == 0) return;

        float s = baseScale;
        float x = chatBounds.Width > 0f ? chatBounds.X : Margin * s;
        float y = chatBounds.Height > 0f ? chatBounds.Y + chatBounds.Height + 6f * s : Margin * s;
        float pillH = PillHeight * s, gap = PillGap * s;

        int rows = (showLocalTalking || showLocalMuted ? 1 : 0) + speakers.Count;
        float totalH = rows * pillH + Math.Max(0, rows - 1) * gap;
        if (y + totalH > viewportH - Margin * s && chatBounds.Height > 0f)
            y = MathF.Max(Margin * s, chatBounds.Y - totalH - 6f * s);

        if (showLocalTalking)
        {
            DrawPill(canvas, x, y, viewportW - x - Margin * s, s, Loc.Tr("Talking"), voice.MicLevel, SpeakingAccent);
            y += pillH + gap;
        }
        else if (showLocalMuted)
        {
            DrawPill(canvas, x, y, viewportW - x - Margin * s, s, Loc.Tr("Mic muted"), 0f, canvas.Tokens.BadBright);
            y += pillH + gap;
        }

        foreach (var speaker in speakers)
        {
            if (y + pillH > viewportH - Margin * s) break;

            DrawPill(canvas, x, y, viewportW - x - Margin * s, s, speaker.Name, speaker.Level, SpeakingAccent);
            y += pillH + gap;
        }
    }

    /// <summary>
    /// Draws one compact voice pill with a circular status dot, label and subtle bottom loudness bar.
    /// </summary>
    static void DrawPill(KitCanvas canvas, float x, float y, float maxAvailW, float s, string label, float level, Vector4 accent)
    {
        var renderer = canvas.Renderer;
        var tokens = canvas.Tokens;
        float px = FontSize * s, padX = PadX * s, dot = DotSize * s, dotGap = DotGap * s, h = PillHeight * s;
        float maxW = MathF.Min(MaxWidth * s, MathF.Max(80f * s, maxAvailW));
        float textMaxW = MathF.Max(20f * s, maxW - padX * 2f - dot - dotGap);
        string text = renderer.FitText(label, textMaxW, px);
        float textW = renderer.MeasureText(text, px);
        float w = MathF.Min(maxW, padX * 2f + dot + dotGap + textW);

        var pill = new UiRect(x, y, w, h);
        var fill = Vector4.Lerp(tokens.Plate, accent, 0.14f) with { W = 0.86f };
        var rim = Vector4.Lerp(tokens.PlateRim, accent, 0.45f) with { W = 0.80f };
        renderer.Rect(pill, fill, 5f * s, rim);

        if (level > 0.01f)
        {
            float barW = MathF.Max(2f * s, (w - 8f * s) * Math.Clamp(level, 0f, 1f));
            var bar = new UiRect(x + 4f * s, y + h - 3f * s, barW, 2f * s);
            renderer.Rect(bar, accent with { W = 0.55f }, 1f * s);
        }

        var dotR = new UiRect(x + padX, y + (h - dot) * 0.5f, dot, dot);
        renderer.Rect(dotR, accent, dot * 0.5f);

        float textY = y + (h - renderer.LineHeight(px)) * 0.5f;
        renderer.DrawText(text, x + padX + dot + dotGap, textY, px, tokens.PaperLight);
    }

    #endregion
}
