using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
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
    const float FontSize = 12f, PillHeight = 24f, PillGap = 4f, PadX = 9f, IconSize = 14f, IconGap = 6f, MaxWidth = 240f, Margin = 12f;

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
            DrawPill(canvas, x, y, viewportW - x - Margin * s, s, Loc.Tr("Talking"), voice.MicLevel, SpeakingAccent, muted: false);
            y += pillH + gap;
        }
        else if (showLocalMuted)
        {
            DrawPill(canvas, x, y, viewportW - x - Margin * s, s, Loc.Tr("Mic muted"), 0f, canvas.Tokens.BadBright, muted: true);
            y += pillH + gap;
        }

        foreach (var speaker in speakers)
        {
            if (y + pillH > viewportH - Margin * s) break;

            DrawPill(canvas, x, y, viewportW - x - Margin * s, s, speaker.Name, speaker.Level, SpeakingAccent, muted: false);
            y += pillH + gap;
        }
    }

    /// <summary>
    /// Draws one compact voice pill with a speaker icon, label and subtle bottom loudness bar.
    /// </summary>
    static void DrawPill(KitCanvas canvas, float x, float y, float maxAvailW, float s, string label, float level, Vector4 accent, bool muted)
    {
        var renderer = canvas.Renderer;
        var tokens = canvas.Tokens;
        float px = FontSize * s, padX = PadX * s, icon = IconSize * s, iconGap = IconGap * s, h = PillHeight * s;
        float maxW = MathF.Min(MaxWidth * s, Math.Max(80f * s, maxAvailW));
        float textMaxW = MathF.Max(20f * s, maxW - padX * 2f - icon - iconGap);
        string text = renderer.FitText(label, textMaxW, px);
        float textW = renderer.MeasureText(text, px);
        float w = MathF.Min(maxW, padX * 2f + icon + iconGap + textW);

        var pill = new UiRect(x, y, w, h);
        var fill = muted
            ? Vector4.Lerp(tokens.Plate, accent, 0.14f) with { W = 0.86f }
            : tokens.Plate with { W = 0.86f };
        var rim = muted
            ? Vector4.Lerp(tokens.PlateRim, accent, 0.45f) with { W = 0.80f }
            : tokens.PlateRim with { W = 0.80f };
        renderer.Rect(pill, fill, 5f * s, rim);

        if (level > 0.01f)
        {
            float barW = MathF.Max(2f * s, (w - 8f * s) * Math.Clamp(level, 0f, 1f));
            var bar = new UiRect(x + 4f * s, y + h - 3f * s, barW, 2f * s);
            renderer.Rect(bar, accent with { W = 0.55f }, 1f * s);
        }

        var iconR = new UiRect(x + padX, y + (h - icon) * 0.5f, icon, icon);
        DrawSpeakerIcon(renderer, iconR, accent, level, muted);

        float textY = y + (h - renderer.LineHeight(px)) * 0.5f;
        renderer.DrawText(text, x + padX + icon + iconGap, textY, px, tokens.PaperLight);
    }

    /// <summary>
    /// Draws a vector speaker icon inside <paramref name="box"/> on <paramref name="renderer"/> with loudness-reactive sound waves when speaking or a
    /// cross when muted.
    /// </summary>
    internal static void DrawSpeakerIcon(MeitouUiRenderer renderer, UiRect box, Vector4 colour, float level, bool muted)
    {
        var g = SpeakerGeometry.Build(box, level);
        renderer.Rect(g.Body, colour, g.BodyRadius);
        renderer.Triangle(g.ConeTopLeft, g.ConeTopRight, g.ConeBottomRight, colour);
        renderer.Triangle(g.ConeTopLeft, g.ConeBottomRight, g.ConeBottomLeft, colour);

        if (muted)
        {
            renderer.Line(g.CrossA1, g.CrossA2, g.Stroke, colour);
            renderer.Line(g.CrossB1, g.CrossB2, g.Stroke, colour);
            return;
        }

        var innerColour = colour with { W = colour.W * g.Wave1Alpha };
        renderer.Line(g.Wave1Start, g.Wave1Mid, g.Stroke, innerColour);
        renderer.Line(g.Wave1Mid, g.Wave1End, g.Stroke, innerColour);

        var outerColour = colour with { W = colour.W * g.Wave2Alpha };
        renderer.Line(g.Wave2Start, g.Wave2Mid, g.Stroke, outerColour);
        renderer.Line(g.Wave2Mid, g.Wave2End, g.Stroke, outerColour);
    }

    /// <summary>
    /// Draws the same vector speaker icon onto <paramref name="overlay"/> for the Faithful UI painter.
    /// </summary>
    internal static void DrawSpeakerIcon(DebugOverlay overlay, UiRect box, Vector4 colour, float level, bool muted)
    {
        var g = SpeakerGeometry.Build(box, level);
        overlay.Rect(g.Body.X, g.Body.Y, g.Body.X + g.Body.Width, g.Body.Y + g.Body.Height, colour);
        overlay.Triangle(g.ConeTopLeft, g.ConeTopRight, g.ConeBottomRight, colour);
        overlay.Triangle(g.ConeTopLeft, g.ConeBottomRight, g.ConeBottomLeft, colour);

        if (muted)
        {
            overlay.Line(g.CrossA1.X, g.CrossA1.Y, g.CrossA2.X, g.CrossA2.Y, g.Stroke, colour);
            overlay.Line(g.CrossB1.X, g.CrossB1.Y, g.CrossB2.X, g.CrossB2.Y, g.Stroke, colour);
            return;
        }

        var innerColour = colour with { W = colour.W * g.Wave1Alpha };
        overlay.Line(g.Wave1Start.X, g.Wave1Start.Y, g.Wave1Mid.X, g.Wave1Mid.Y, g.Stroke, innerColour);
        overlay.Line(g.Wave1Mid.X, g.Wave1Mid.Y, g.Wave1End.X, g.Wave1End.Y, g.Stroke, innerColour);

        var outerColour = colour with { W = colour.W * g.Wave2Alpha };
        overlay.Line(g.Wave2Start.X, g.Wave2Start.Y, g.Wave2Mid.X, g.Wave2Mid.Y, g.Stroke, outerColour);
        overlay.Line(g.Wave2Mid.X, g.Wave2Mid.Y, g.Wave2End.X, g.Wave2End.Y, g.Stroke, outerColour);
    }

    /// <summary>
    /// Shared vector geometry for a speaker icon inside a bounding box: body, flared cone, and either two sound waves or a mute cross.
    /// </summary>
    readonly record struct SpeakerGeometry(
        UiRect Body, float BodyRadius,
        Vector2 ConeTopLeft, Vector2 ConeTopRight, Vector2 ConeBottomRight, Vector2 ConeBottomLeft,
        float Stroke,
        Vector2 Wave1Start, Vector2 Wave1Mid, Vector2 Wave1End, float Wave1Alpha,
        Vector2 Wave2Start, Vector2 Wave2Mid, Vector2 Wave2End, float Wave2Alpha,
        Vector2 CrossA1, Vector2 CrossA2, Vector2 CrossB1, Vector2 CrossB2)
    {
        /// <summary>
        /// Computes all speaker primitives inside <paramref name="box"/> with wave alphas scaled by <paramref name="level"/>.
        /// </summary>
        public static SpeakerGeometry Build(UiRect box, float level)
        {
            float x = box.X, y = box.Y, w = box.Width, h = box.Height;
            float cy = y + h * 0.5f;
            float stroke = MathF.Max(1.1f, w * 0.10f);
            float innerAlpha = 0.65f + 0.35f * Math.Clamp(level * 2.5f, 0f, 1f);
            float outerAlpha = 0.25f + 0.75f * Math.Clamp(level * 2.2f, 0f, 1f);

            return new SpeakerGeometry(
                new UiRect(x + w * 0.06f, cy - h * 0.16f, w * 0.22f, h * 0.32f),
                MathF.Max(0.5f, w * 0.05f),
                new Vector2(x + w * 0.26f, cy - h * 0.16f),
                new Vector2(x + w * 0.54f, y + h * 0.15f),
                new Vector2(x + w * 0.54f, y + h * 0.85f),
                new Vector2(x + w * 0.26f, cy + h * 0.16f),
                stroke,
                new Vector2(x + w * 0.67f, y + h * 0.32f),
                new Vector2(x + w * 0.75f, cy),
                new Vector2(x + w * 0.67f, y + h * 0.68f),
                innerAlpha,
                new Vector2(x + w * 0.82f, y + h * 0.20f),
                new Vector2(x + w * 0.93f, cy),
                new Vector2(x + w * 0.82f, y + h * 0.80f),
                outerAlpha,
                new Vector2(x + w * 0.66f, y + h * 0.33f),
                new Vector2(x + w * 0.94f, y + h * 0.67f),
                new Vector2(x + w * 0.94f, y + h * 0.33f),
                new Vector2(x + w * 0.66f, y + h * 0.67f));
        }
    }

    #endregion
}
