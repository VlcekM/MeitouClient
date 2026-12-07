using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Top-center native Meitou banners: <c>Paused</c> plate (with glowing pip), <c>Loading...</c> zone hold plate,
/// Meitou-styled <see cref="BiomeBanner"/> fade plate, and <see cref="MessageRoller"/> event feed plate.
/// </summary>
internal sealed class HudBanners
{
    /// <summary>
    /// Live screen-space bounding rectangle of the top banner anchor area.
    /// </summary>
    public UiRect LastBounds { get; private set; }

    /// <summary>
    /// Draws all active top banners anchored at <paramref name="placement"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH, float baseScale)
    {
        if (!placement.Visible) return;

        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        var anchor = placement.ResolveRect(viewportW, viewportH, 220f, 30f, baseScale);
        LastBounds = anchor;
        float centerX = anchor.X + anchor.Width * 0.5f;
        float cursorY = anchor.Y;

        // 1. Paused plate (at speed 0 or loading hold)
        bool paused = player.Session.Simulation.IsPaused;
        if (paused)
        {
            string label = Loc.Tr("PAUSED");
            float fontPx = 13f * s;
            float textW = canvas.Renderer.MeasureText(label, fontPx, 2.2f * s, uppercase: true);
            float pipSz = 7f * s;
            float w = textW + pipSz + 54f * s;
            float h = 28f * s;
            var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);

            canvas.Plate(r, rimAlpha: 0.28f);
            float pulse = 0.65f + 0.35f * canvas.Motion.Pulse(1.4f);
            float px = r.X + 20f * s;
            float py = r.Y + (h - pipSz) * 0.5f;
            canvas.Renderer.RadialGradient(new UiRect(px - 4f * s, py - 4f * s, pipSz + 8f * s, pipSz + 8f * s),
                canvas.Tokens.PaperLight with { W = 0.55f * pulse }, canvas.Tokens.PaperLight with { W = 0f }, pipSz);
            canvas.Renderer.Rect(new UiRect(px, py, pipSz, pipSz), canvas.Tokens.PaperLight with { W = pulse }, pipSz * 0.5f);

            canvas.Renderer.DrawText(label, px + pipSz + 10f * s, r.Y + (h - canvas.Renderer.LineHeight(fontPx)) * 0.5f,
                fontPx, canvas.Tokens.PaperLight, 2.2f * s, uppercase: true);
            cursorY += h + 8f * s;
        }

        // 2. Loading... zone hold plate
        if (player.Session.ZonesLoading)
        {
            string label = Loc.Tr("Loading...");
            float fontPx = 12f * s;
            float textW = canvas.Renderer.MeasureText(label, fontPx, 1.0f * s, uppercase: true);
            float w = textW + 38f * s;
            float h = 24f * s;
            var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
            canvas.Plate(r);
            canvas.DrawCenteredText(label, r, fontPx, canvas.Tokens.BrassLight, 1.0f * s, uppercase: true);
            cursorY += h + 8f * s;
        }

        // 3. BiomeBanner fade plate
        if (player.BiomeBanner.BiomeShown && player.BiomeBanner.BiomeAlpha > 0.01f && !string.IsNullOrEmpty(player.BiomeBanner.BiomeName))
        {
            float a = Math.Clamp(player.BiomeBanner.BiomeAlpha, 0f, 1f);
            string biome = player.BiomeBanner.BiomeName;
            float fontPx = 16f * s;
            float textW = canvas.Renderer.MeasureText(biome, fontPx, 1.8f * s, uppercase: true);
            float w = MathF.Max(180f * s, textW + 48f * s);
            float h = 32f * s;
            var r = new UiRect(centerX - w * 0.5f, cursorY + 6f * s, w, h);

            float prevPlateOpacity = canvas.Tokens.PlateOpacity;
            canvas.Tokens.PlateOpacity = prevPlateOpacity * a;
            canvas.Plate(r, dropShadow: a > 0.4f);
            canvas.Tokens.PlateOpacity = prevPlateOpacity;
            canvas.DrawCenteredText(biome, r, fontPx, canvas.Tokens.PaperLight with { W = a }, 1.8f * s, uppercase: true);
            cursorY += h + 14f * s;
        }

        // 4. MessageRoller event feed plate
        if (player.MessageRoller.CurrentNotice is { } notice && player.MessageRoller.NoticeAlpha > 0.01f)
        {
            float a = Math.Clamp(player.MessageRoller.NoticeAlpha, 0f, 1f);
            float fontPx = 13f * s;
            float maxW = MathF.Min(viewportW * 0.55f, 540f * s);
            string fitted = canvas.Renderer.FitText(notice.Text, maxW - 36f * s, fontPx);
            float textW = canvas.Renderer.MeasureText(fitted, fontPx);
            float w = textW + 36f * s;
            float h = 28f * s;
            var r = new UiRect(centerX - w * 0.5f, cursorY + 4f * s, w, h);

            var atlas = canvas.Renderer.Atlas;
            if (atlas.HasAtlas && atlas.MessageBanner.Valid)
            {
                canvas.Renderer.NineSlice(atlas.MessageBanner, r, 24f * s, 10f * s, 4f * s, new Vector4(1f, 1f, 1f, a));
                var ink = notice.Error ? canvas.Tokens.Bad with { W = a } : canvas.Tokens.Secondary with { W = a };
                canvas.DrawCenteredText(fitted, r, fontPx, ink);
            }
            else
            {
                canvas.Renderer.Rect(r, canvas.Tokens.Plate with { W = 0.90f * a }, 5f * s, canvas.Tokens.PlateRim with { W = a }, 1f);
                var ink = notice.Error ? canvas.Tokens.BadBright with { W = a } : canvas.Tokens.PaperLight with { W = a };
                canvas.DrawCenteredText(fitted, r, fontPx, ink);
            }
        }

        canvas.Scale = prevScale;
    }
}
