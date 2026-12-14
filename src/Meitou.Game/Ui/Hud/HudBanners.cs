using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Top-center native Meitou banners: <c>Paused</c> plate (with glowing pip), <c>Loading...</c> zone hold plate, the Restart button while the
/// player's characters are all down, Meitou-styled <see cref="BiomeBanner"/> fade plate, and <see cref="MessageRoller"/> event feed plate.
/// </summary>
internal sealed class HudBanners
{
    /// <summary>
    /// Live screen-space bounding rectangle of the top banner anchor area.
    /// </summary>
    public UiRect LastBounds { get; private set; }

    /// <summary>
    /// Draws all active top banners anchored at <paramref name="placement"/>, shifting below <paramref name="pausedBounds"/> when they overlap.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH, float baseScale,
        UiRect pausedBounds = default)
    {
        if (!placement.Visible) return;

        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        var anchor = placement.ResolveRect(viewportW, viewportH, 220f, 30f, baseScale);
        LastBounds = anchor;
        float centerX = anchor.X + anchor.Width * 0.5f;
        float cursorY = anchor.Y;

        // Shift notices below the Paused banner only when it is drawn and overlaps this banner stack.
        if (pausedBounds.Width > 0f && pausedBounds.Height > 0f
            && pausedBounds.X < anchor.X + anchor.Width && pausedBounds.X + pausedBounds.Width > anchor.X
            && pausedBounds.Y < cursorY + anchor.Height && pausedBounds.Y + pausedBounds.Height > cursorY)
        {
            cursorY = pausedBounds.Y + pausedBounds.Height + 12f * s;
        }

        // 1. Loading... zone hold plate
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

        // 2. Restart, while everyone of the player's clan is down
        if (RestartOffered(player)) cursorY = DrawRestart(canvas, player, centerX, cursorY, s);

        // 3. Active multiplayer trade deal notification card with colorful live status and Open/Hide button
        if (player.Exchange.ActiveDeal is { } deal) cursorY = DrawTradeOffer(canvas, player, deal, centerX, cursorY, viewportW, s);

        // 4. BiomeBanner fade plate, in the Paused banner's stamp font and size
        if (player.BiomeBanner.BiomeShown && player.BiomeBanner.BiomeAlpha > 0.01f && !string.IsNullOrEmpty(player.BiomeBanner.BiomeName))
        {
            float a = Math.Clamp(player.BiomeBanner.BiomeAlpha, 0f, 1f);
            string biome = player.BiomeBanner.BiomeName;
            float fontPx = 52f * s;
            float spacing = 2.5f * s;
            float textW = canvas.Renderer.MeasureBannerText(biome, fontPx, spacing);
            float w = MathF.Min(MathF.Max(256f * s, textW + 48f * s), viewportW * 0.9f);
            float h = 64f * s;
            var r = new UiRect(centerX - w * 0.5f, cursorY + 6f * s, w, h);

            float prevPlateOpacity = canvas.Tokens.PlateOpacity;
            canvas.Tokens.PlateOpacity = prevPlateOpacity * a;
            canvas.Plate(r, dropShadow: a > 0.4f);
            canvas.Tokens.PlateOpacity = prevPlateOpacity;
            canvas.Renderer.DrawBannerText(biome, r, fontPx, canvas.Tokens.PaperLight with { W = a }, letterSpacing: spacing);
            cursorY += h + 14f * s;
        }

        // 4. MessageRoller event feed plate
        if (player.MessageRoller.CurrentNotice is { } notice && player.MessageRoller.NoticeAlpha > 0.01f)
            DrawNotice(canvas, notice, Math.Clamp(player.MessageRoller.NoticeAlpha, 0f, 1f), centerX, cursorY, viewportW, s);

        canvas.Scale = prevScale;
    }

    /// <summary>
    /// Draws the message panel's notice on a plate centred at <paramref name="centerX"/>: a long one wraps onto more lines and the plate grows.
    /// </summary>
    static void DrawNotice(KitCanvas canvas, (string Text, bool Error) notice, float a, float centerX, float cursorY, float viewportW, float s)
    {
        float fontPx = 13f * s;
        float padX = 36f * s;
        float maxW = MathF.Min(viewportW * 0.55f, 540f * s);
        var lines = canvas.Renderer.WrapText(notice.Text, maxW - padX, fontPx);
        if (lines.Count == 0) return;

        float textW = lines.Max(line => canvas.Renderer.MeasureText(line, fontPx));
        float lineH = canvas.Renderer.LineHeight(fontPx);
        float h = 28f * s + (lines.Count - 1) * lineH;
        var r = new UiRect(centerX - (textW + padX) * 0.5f, cursorY + 4f * s, textW + padX, h);

        var atlas = canvas.Renderer.Atlas;
        Vector4 ink;
        if (atlas.HasAtlas && atlas.MessageBanner.Valid)
        {
            canvas.Renderer.NineSlice(atlas.MessageBanner, r, 24f * s, 10f * s, 4f * s, new Vector4(1f, 1f, 1f, a));
            ink = notice.Error ? canvas.Tokens.Bad with { W = a } : canvas.Tokens.Secondary with { W = a };
        }
        else
        {
            canvas.Renderer.Rect(r, canvas.Tokens.Plate with { W = 0.90f * a }, 5f * s, canvas.Tokens.PlateRim with { W = a }, 1f);
            ink = notice.Error ? canvas.Tokens.BadBright with { W = a } : canvas.Tokens.PaperLight with { W = a };
        }

        float top = r.Y + (h - lines.Count * lineH) * 0.5f;
        for (int i = 0; i < lines.Count; i++)
        {
            canvas.DrawCenteredText(lines[i], new UiRect(r.X, top + i * lineH, r.Width, lineH), fontPx, ink);
        }
    }

    /// <summary>
    /// Whether the HUD offers the pause menu's Restart: the player may start a new clan and nobody is left in its faction (the server's word,
    /// <see cref="Simulation.Player.SeatView.NobodyLeft"/>), or it has characters, every one of them down.
    /// </summary>
    static bool RestartOffered(PlayerInterface player)
    {
        if (!player.Frontend.CanRestart || player.Session.ZonesLoading) return false;
        if (player.Viewer.NobodyLeft) return true;

        bool any = false;
        foreach (var c in player.Session.CurrentSnapshot.Characters)
        {
            if (!player.IsViewers(c)) continue;
            if (!Down(c)) return false;

            any = true;
        }

        return any;
    }

    /// <summary>
    /// Out of the player's hands: dead or knocked out (playing dead is not: the player can stand it up).
    /// </summary>
    static bool Down(Simulation.CharacterSnapshot c) => c.Body is { Dead: true } or { Unconscious: true, PlayingDead: false };

    /// <summary>
    /// Draws the Restart button centred at <paramref name="centerX"/>, which asks as the pause menu's does; returns the stack's next top.
    /// </summary>
    static float DrawRestart(KitCanvas canvas, PlayerInterface player, float centerX, float cursorY, float s)
    {
        float w = 140f * s;
        float h = 30f * s;
        var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
        if (canvas.ForgedButton(KitMotion.Id(0xC4C0u), r, Loc.Tr("Restart"), danger: true, fontSize: 12f))
            player.Frontend.HandleFrontendAction(new("menu", "RestartButton", "restart"));

        return cursorY + h + 8f * s;
    }

    /// <summary>
    /// Draws the colorful multiplayer trade deal notification widget centred at <paramref name="centerX"/> with live deal state, dual readiness
    /// indicators, and a button to open or hide the standalone trade window; returns the stack's next top.
    /// </summary>
    static float DrawTradeOffer(KitCanvas canvas, PlayerInterface player, Simulation.Trading.ExchangeView deal, float centerX, float cursorY,
        float viewportW, float s)
    {
        var status = ExchangeWindow.DescribeDeal(deal);
        float w = MathF.Min(viewportW * 0.72f, 410f * s);
        float h = 54f * s;
        var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
        canvas.Input.RegisterHitArea(r);

        float pulse = status.Pulse ? 0.5f + 0.5f * MathF.Sin((float)canvas.Motion.Time * 3.8f) : 0f;
        var baseFill = Vector4.Lerp(canvas.Tokens.Plate, status.Colour, 0.10f + 0.06f * pulse) with { W = 0.94f };
        var topTint = status.Colour with { W = 0.14f + 0.08f * pulse };
        var rimCol = status.Colour with { W = 0.72f + 0.26f * pulse };

        canvas.Renderer.Shadow(r, 6f * s, 10f * s, 3f * s, new Vector4(0f, 0f, 0f, 0.48f));
        canvas.Renderer.Rect(r, baseFill, 6f * s, rimCol, 1.5f);
        canvas.Renderer.GradientRect(new UiRect(r.X + 1.5f, r.Y + 1.5f, r.Width - 3f, r.Height * 0.55f), topTint, topTint with { W = 0f }, 5f * s);

        float padX = 12f * s;
        float btnW = 86f * s;
        float btnH = 30f * s;
        var btnR = new UiRect(r.X + r.Width - padX - btnW, r.Y + (r.Height - btnH) * 0.5f, btnW, btnH);
        string btnLabel = player.Exchange.IsOpen ? Loc.Tr("Hide") : Loc.Tr("Open");
        if (canvas.ForgedButton(KitMotion.Id(0xC4D0u), btnR, btnLabel, selected: player.Exchange.IsOpen, fontSize: 12f, uppercase: false))
            player.Exchange.ToggleWindow();

        // Glowing circular status pip
        float pipSz = 10f * s;
        float pipX = r.X + padX;
        float pipY = r.Y + (r.Height - pipSz) * 0.5f;
        if (status.Pulse)
        {
            float glow = pipSz + (6f + 4f * pulse) * s;
            canvas.Renderer.Rect(new UiRect(pipX - (glow - pipSz) * 0.5f, pipY - (glow - pipSz) * 0.5f, glow, glow),
                status.Colour with { W = 0.24f + 0.18f * pulse }, glow * 0.5f);
        }

        canvas.Renderer.Rect(new UiRect(pipX, pipY, pipSz, pipSz), status.Colour, pipSz * 0.5f);

        float textX = pipX + pipSz + 10f * s;
        float textMaxW = MathF.Max(40f, btnR.X - textX - 10f * s);

        // Top line: partner faction name
        float titlePx = 12.5f * s;
        string titleText = canvas.Renderer.FitText(Loc.Tr("Trade") + " · " + deal.Title, textMaxW, titlePx);
        float titleY = r.Y + 7f * s;
        canvas.Renderer.DrawText(titleText, textX, titleY, titlePx, canvas.Tokens.PaperLight);

        // Bottom line: colorful state pill + optional incoming offer preview
        float badgePx = 10.5f * s;
        float badgeH = 19f * s;
        float badgeY = r.Y + r.Height - badgeH - 7f * s;
        float badgePadX = 8f * s;
        float badgeTextW = canvas.Renderer.MeasureText(status.Label, badgePx);
        float badgeW = MathF.Min(textMaxW, badgeTextW + badgePadX * 2f);
        var badgeR = new UiRect(textX, badgeY, badgeW, badgeH);
        var pillFill = Vector4.Lerp(canvas.Tokens.WellFill, status.Colour, 0.22f) with { W = 0.90f };
        canvas.Renderer.Rect(badgeR, pillFill, badgeH * 0.5f, status.Colour with { W = 0.78f }, 1f);

        string badgeText = canvas.Renderer.FitText(status.Label, MathF.Max(16f, badgeW - badgePadX * 2f), badgePx);
        canvas.DrawCenteredText(badgeText, badgeR, badgePx, status.Colour);

        string incoming = ExchangeWindow.IncomingSummary(deal);
        if (incoming.Length > 0)
        {
            float sumX = badgeR.X + badgeR.Width + 8f * s;
            float sumMaxW = btnR.X - 10f * s - sumX;
            if (sumMaxW > 36f * s)
            {
                float sumPx = 10.5f * s;
                float sumY = badgeY + (badgeH - canvas.Renderer.LineHeight(sumPx)) * 0.5f;
                canvas.Renderer.DrawText(canvas.Renderer.FitText(incoming, sumMaxW, sumPx), sumX, sumY, sumPx, canvas.Tokens.BrassLight);
            }
        }

        return cursorY + h + 8f * s;
    }
}
