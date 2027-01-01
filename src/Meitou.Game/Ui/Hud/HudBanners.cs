using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Factions;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Top-center native Meitou banners: <c>Paused</c> plate (with glowing pip), <c>Loading...</c> zone hold plate, the Restart button while the
/// player's characters are all down, the multiplayer trade, faction invite, diplomacy offer and town shops banners, floating
/// <see cref="BiomeBanner"/> title with animated bottom underline, and <see cref="MessageRoller"/> event feed plate.
/// </summary>
internal sealed class HudBanners
{
    /// <summary>
    /// Live screen-space bounding rectangle of the top banner anchor area.
    /// </summary>
    public UiRect LastBounds { get; private set; }

    /// <summary>
    /// Faction invitations locally dismissed with the close button (keyed by sender seat and expiry tick so a fresh invite shows again).
    /// </summary>
    readonly HashSet<(int From, long Expires)> _dismissedInvites = [];

    /// <summary>
    /// Faction invitations whose banner has chimed (keyed as <see cref="_dismissedInvites"/>), so each chimes once.
    /// </summary>
    readonly HashSet<(int From, long Expires)> _announcedInvites = [];

    /// <summary>
    /// Diplomacy offers locally dismissed with the close button (keyed by offering faction and expiry tick, so a new offer shows again).
    /// </summary>
    readonly HashSet<(int From, long Expires)> _dismissedOffers = [];

    /// <summary>
    /// Diplomacy offers whose banner has chimed (keyed as <see cref="_dismissedOffers"/>), so each chimes once.
    /// </summary>
    readonly HashSet<(int From, long Expires)> _announcedOffers = [];

    /// <summary>
    /// Pick-up offers locally dismissed with the close button (keyed by carrier, target and expiry tick so a fresh offer shows again).
    /// </summary>
    readonly HashSet<(CharacterId Carrier, CharacterId Target, long Expires, bool Sparring)> _dismissedCarryOffers = [];

    /// <summary>
    /// Pick-up offers whose banner has chimed (keyed as <see cref="_dismissedCarryOffers"/>), so each chimes once.
    /// </summary>
    readonly HashSet<(CharacterId Carrier, CharacterId Target, long Expires, bool Sparring)> _announcedCarryOffers = [];

    /// <summary>
    /// Carried characters whose Get dropped banner has already chimed (keyed by carried character and carrier).
    /// </summary>
    readonly HashSet<(CharacterId Carried, CharacterId Carrier)> _announcedCarried = [];

    /// <summary>
    /// Reused per-frame scratch set of active carried pairs so <see cref="DrawCarriedBanners"/> avoids allocating a <see cref="HashSet{T}"/> every frame.
    /// </summary>
    readonly HashSet<(CharacterId Carried, CharacterId Carrier)> _activeCarried = [];

    /// <summary>
    /// Coalition / N-to-N war alerts locally dismissed with the close button.
    /// </summary>
    readonly HashSet<(string Key, long Expires)> _dismissedBlocAlerts = [];

    /// <summary>
    /// Coalition / N-to-N war alerts that have already chimed.
    /// </summary>
    readonly HashSet<(string Key, long Expires)> _announcedBlocAlerts = [];

    /// <summary>
    /// The button scopes of the invite, diplomacy offer, pick-up offer, bloc alert, and carried Get dropped banners
    /// (<see cref="KitMotion.Id(uint, int, int)"/>).
    /// </summary>
    const uint InviteScope = 0xC4E0u, DiplomacyScope = 0xC500u, CarryOfferScope = 0xC520u, BlocAlertScope = 0xC540u, CarriedScope = 0xC580u;

    /// <summary>
    /// An offer banner's height before the scale.
    /// </summary>
    const float OfferBannerHeight = 46f;

    /// <summary>
    /// Space for the shop card's close button and its gap from the count.
    /// </summary>
    const float ShopCloseSpace = 26f;

    /// <summary>
    /// The button of an offer banner pressed this frame.
    /// </summary>
    enum OfferPress
    {
        /// <summary>
        /// None.
        /// </summary>
        None,

        /// <summary>
        /// Accept.
        /// </summary>
        Accept,

        /// <summary>
        /// Decline.
        /// </summary>
        Decline,

        /// <summary>
        /// The close button: the banner hides, the offer stays.
        /// </summary>
        Close,
    }

    /// <summary>
    /// What an offer banner shows: its title, the line under it, its Accept button's caption (null: no Accept button), whether it has Decline,
    /// its countdown fraction, and whether it shows a close button.
    /// </summary>
    readonly record struct OfferBanner(string Title, string Detail, string? Accept, bool Decline, float Remaining, bool Closeable = true);

    /// <summary>
    /// Draws the fading top-center vignette behind the biome banner (drawn before docks, mirroring the bottom squad vignette).
    /// </summary>
    public void DrawBackdrop(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement, float viewportW, float viewportH,
        float baseScale)
    {
        if (!placement.Visible) return;

        var banner = player.BiomeBanner;
        if (!banner.BiomeShown || banner.BiomeAlpha <= 0.005f || string.IsNullOrEmpty(banner.BiomeName)) return;

        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        var anchor = placement.ResolveRect(viewportW, viewportH, 220f, 30f, baseScale);
        float centerX = anchor.X + anchor.Width * 0.5f;
        float fontPx = 76f * s;
        float textW = canvas.Renderer.MeasureBannerText(banner.BiomeName, fontPx, 5.5f * s, uppercase: false);
        float spanW = MathF.Min(MathF.Max(260f * s, textW + 48f * s), viewportW * 0.88f);
        float reachY = anchor.Y + 128f * s;
        canvas.TopVignette(viewportW, SmoothAlpha(banner.BiomeAlpha), centerX, spanW, reachY);

        canvas.Scale = prevScale;
    }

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

        // 1. Loading... zone hold plate
        if (player.Session.ZonesLoading)
        {
            string label = Loc.Tr("Loading...");
            float fontPx = 12f * s;
            float textW = canvas.Renderer.MeasureText(label, fontPx, 1.0f * s, uppercase: true);
            float w = textW + 38f * s;
            float h = 24f * s;
            cursorY = ClearOf(cursorY, w, h, centerX, pausedBounds, 8f * s);
            var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
            canvas.Plate(r);
            canvas.DrawCenteredText(label, r, fontPx, canvas.Tokens.BrassLight, 1.0f * s, uppercase: true);
            cursorY += h + 8f * s;
        }
        else if (HasDormantCharacter(player))
        {
            cursorY = DrawDormantNavmesh(canvas, player, centerX, cursorY, viewportW, s, pausedBounds);
        }

        if (player.ChristmasNotice is { } noticeCard && noticeCard.Visible(player))
            cursorY = DrawChristmas(canvas, noticeCard, centerX, cursorY, viewportW, s, pausedBounds);

        // 1c. Server PvP zone indicator (persistent while inside, brief notice on leaving)
        if (player.PvpZoneBanner.Shown)
            cursorY = DrawPvpZoneBanner(canvas, player.PvpZoneBanner, centerX, cursorY, viewportW, s, pausedBounds);

        // 2. Restart, while everyone of the player's clan is down
        if (RestartOffered(player)) cursorY = DrawRestart(canvas, player, centerX, cursorY, s, pausedBounds);

        // 3. Active multiplayer trade deal banner with live status and Open/Hide button
        if (player.Exchange.ActiveDeal is { } deal) cursorY = DrawTradeOffer(canvas, player, deal, centerX, cursorY, viewportW, s, pausedBounds);

        // 3b. Admin-dismantled buildings notice and claimable ingredients banner (click anywhere on the banner to open)
        if (player.DismantleStash.View is { } stash)
            cursorY = DrawDismantleStash(canvas, player, stash, centerX, cursorY, viewportW, s, pausedBounds);

        // 4. Incoming faction invitations (closeable without declining)
        cursorY = DrawFactionInvites(canvas, player, centerX, cursorY, viewportW, s, pausedBounds);

        // 4b. Peace, alliance and war offers to the viewer's faction (closeable without declining)
        cursorY = DrawDiplomacyOffers(canvas, player, centerX, cursorY, viewportW, s, pausedBounds);

        // 4b2. Coalition invitations, N-to-N war challenges, bloc peace offers, and war reinforcement requests
        cursorY = DrawBlocAlerts(canvas, player, centerX, cursorY, viewportW, s, pausedBounds);

        // 4c. Incoming player pick-up offers and sparring challenges (closeable without declining)
        cursorY = DrawCarryOffers(canvas, player, centerX, cursorY, viewportW, s, pausedBounds);

        // 4d. Carried characters the viewer may ask the carrier to drop (Get dropped)
        cursorY = DrawCarriedBanners(canvas, player, centerX, cursorY, viewportW, s, pausedBounds);

        // 5. Player shops of the town the viewer's characters entered (multiplayer)
        if (player.TownShops.Current is { } shops) cursorY = DrawTownShops(canvas, player, player.TownShops, shops, centerX, cursorY, s, pausedBounds);

        // 6. BiomeBanner floating title in the base-game stamp style with an animated expanding/contracting bottom line
        if (player.BiomeBanner.BiomeShown && player.BiomeBanner.BiomeAlpha > 0.005f && !string.IsNullOrEmpty(player.BiomeBanner.BiomeName))
            cursorY = DrawBiomeBanner(canvas, player.BiomeBanner, centerX, cursorY, viewportW, s, pausedBounds);

        // 7. MessageRoller event feed plate
        if (player.MessageRoller.CurrentNotice is { } notice && player.MessageRoller.NoticeAlpha > 0.01f)
            DrawNotice(canvas, notice, Math.Clamp(player.MessageRoller.NoticeAlpha, 0f, 1f), centerX, cursorY, viewportW, s, pausedBounds);

        canvas.Scale = prevScale;
    }

    /// <summary>
    /// Whether the viewer's active character is dormant in an unloaded zone (waiting for its navmesh): any selected character of the viewer, or
    /// all of the viewer's characters when none is selected.
    /// </summary>
    internal static bool HasDormantCharacter(PlayerInterface player)
    {
        bool anySelected = false, anyOwn = false, allOwnDormant = true;
        foreach (var c in player.Session.CurrentSnapshot.Characters)
        {
            if (!player.IsViewers(c)) continue;

            anyOwn = true;
            if (!c.Dormant) allOwnDormant = false;
            if (!c.Selected) continue;

            anySelected = true;
            if (c.Dormant) return true;
        }

        return !anySelected && anyOwn && allOwnDormant;
    }

    /// <summary>
    /// The detail line explaining why a character is dormant while waiting for its zone's navmesh.
    /// </summary>
    internal static string DormantDetail(Host.ClientSession session) => session.HasWorld
        ? Loc.Tr("Your character is dormant while the navmesh is being built. Please wait.")
        : Loc.Tr("Your character is dormant while the server rebuilds the navmesh. Please wait.");

    /// <summary>
    /// Draws the click-through plate explaining that the player's character is dormant while the navmesh rebuilds.
    /// </summary>
    static float DrawDormantNavmesh(KitCanvas canvas, PlayerInterface player, float centerX, float cursorY, float viewportW, float s, UiRect avoid)
    {
        string title = Loc.Tr("Character dormant");
        string detail = DormantDetail(player.Session);
        float padX = 18f * s, padY = 9f * s, lineGap = 3f * s;
        float titlePx = 11.5f * s, detailPx = 12f * s;
        float maxW = MathF.Min(viewportW * 0.72f, 540f * s);
        var lines = canvas.Renderer.WrapText(detail, MathF.Max(120f * s, maxW - padX * 2f), detailPx);
        float titleW = canvas.Renderer.MeasureText(title, titlePx, 0.9f * s, uppercase: true);
        float detailW = lines.Count > 0 ? lines.Max(line => canvas.Renderer.MeasureText(line, detailPx)) : 0f;
        float w = MathF.Min(maxW, MathF.Max(titleW, detailW) + padX * 2f);
        float titleH = canvas.Renderer.LineHeight(titlePx);
        float detailH = canvas.Renderer.LineHeight(detailPx);
        float h = padY * 2f + titleH + (lines.Count > 0 ? lineGap + lines.Count * detailH : 0f);

        cursorY = ClearOf(cursorY, w, h, centerX, avoid, 8f * s);
        var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
        canvas.Plate(r, 4f, tileOffset: new Vector2(-18f, 10f));

        float rimAlpha = 0.28f + 0.14f * canvas.Motion.Pulse(0.45f);
        var innerRimR = new UiRect(r.X + 2.5f * s, r.Y + 2.5f * s, r.Width - 5f * s, r.Height - 5f * s);
        canvas.Renderer.Rect(innerRimR, Vector4.Zero, 3f * s, canvas.Tokens.BrassLight with { W = rimAlpha }, 1f);

        float y = r.Y + padY;
        canvas.DrawCenteredText(title, new UiRect(r.X, y, r.Width, titleH), titlePx, canvas.Tokens.BrassLight, 0.9f * s, uppercase: true);
        y += titleH + lineGap;
        for (int i = 0; i < lines.Count; i++)
            canvas.DrawCenteredText(lines[i], new UiRect(r.X, y + i * detailH, r.Width, detailH), detailPx, canvas.Tokens.PaperLight);

        return cursorY + h + 8f * s;
    }

    /// <summary>
    /// Pushes <paramref name="cursorY"/> below <paramref name="avoid"/> when a banner of size <paramref name="width"/> by
    /// <paramref name="height"/> centred at <paramref name="centerX"/> would overlap it.
    /// </summary>
    static float ClearOf(float cursorY, float width, float height, float centerX, UiRect avoid, float gap)
    {
        if (avoid.Width <= 0f || avoid.Height <= 0f) return cursorY;

        float left = centerX - width * 0.5f;
        if (left >= avoid.X + avoid.Width || left + width <= avoid.X) return cursorY;
        if (cursorY >= avoid.Y + avoid.Height + gap || cursorY + height <= avoid.Y - gap) return cursorY;

        return avoid.Y + avoid.Height + gap;
    }

    /// <summary>
    /// Smoothstep easing for the biome banner's opacity fade-in and fade-out.
    /// </summary>
    static float SmoothAlpha(float rawAlpha)
    {
        float a = Math.Clamp(rawAlpha, 0f, 1f);
        return a * a * (3f - 2f * a);
    }

    /// <summary>
    /// Draws the compact click-through PvP zone pill: danger-rimmed with crossed swords and the region name while inside, or a brief muted green
    /// notice on leaving.
    /// </summary>
    static float DrawPvpZoneBanner(KitCanvas canvas, PvpZoneBanner banner, float centerX, float cursorY, float viewportW, float s, UiRect avoid)
    {
        float a = SmoothAlpha(banner.Alpha);
        bool inside = banner.Inside;
        float padX = 12f * s;
        float iconSz = 12f * s;
        float iconGap = 8f * s;
        float h = 28f * s;

        float labelPx = 11.5f * s;
        float zonePx = 12f * s;
        string label = inside ? Loc.Tr("PvP zone") : Loc.Tr("Left PvP zone: {1}", banner.ZoneName);
        float labelW = canvas.Renderer.MeasureText(label, labelPx, inside ? 0.9f * s : 0f, uppercase: inside);
        string sep = "  |  ";
        float sepW = inside ? canvas.Renderer.MeasureText(sep, labelPx) : 0f;
        float zoneW = inside ? canvas.Renderer.MeasureText(banner.ZoneName, zonePx) : 0f;
        float maxW = viewportW * 0.72f;
        float w = MathF.Min(maxW, padX * 2f + iconSz + iconGap + labelW + sepW + zoneW);

        cursorY = ClearOf(cursorY, w, h, centerX, avoid, 8f * s);
        var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);

        canvas.Renderer.PushOpacity(a);
        DrawPvpZonePlate(canvas, r, inside, s);

        var accent = inside ? canvas.Tokens.BadBright : canvas.Tokens.Good;
        float x = r.X + padX;
        float iconCx = x + iconSz * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        if (inside) DrawCrossedSwords(canvas, iconCx, cy, iconSz * 0.5f, accent, s);
        else DrawSafeDiamond(canvas, iconCx, cy, iconSz * 0.46f, accent, s);

        x += iconSz + iconGap;
        float maxTextW = MathF.Max(24f * s, r.X + r.Width - padX - x);
        if (inside)
        {
            float labelY = r.Y + (r.Height - canvas.Renderer.LineHeight(labelPx)) * 0.5f;
            float drawnLabel = canvas.Renderer.DrawText(label, x, labelY, labelPx, accent, 0.9f * s, uppercase: true);
            x += drawnLabel;

            float drawnSep = canvas.Renderer.DrawText(sep, x, labelY, labelPx, canvas.Tokens.GreyedBright);
            x += drawnSep;

            float zoneMaxW = MathF.Max(20f * s, r.X + r.Width - padX - x);
            float zoneY = r.Y + (r.Height - canvas.Renderer.LineHeight(zonePx)) * 0.5f;
            string fitted = canvas.Renderer.FitText(banner.ZoneName, zoneMaxW, zonePx);
            canvas.Renderer.DrawText(fitted, x, zoneY, zonePx, canvas.Tokens.PaperLight);
        }
        else
        {
            float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(labelPx)) * 0.5f;
            string fitted = canvas.Renderer.FitText(label, maxTextW, labelPx);
            canvas.Renderer.DrawText(fitted, x, textY, labelPx, canvas.Tokens.PaperLight);
        }

        canvas.Renderer.PopOpacity();
        return cursorY + h + 8f * s;
    }

    /// <summary>
    /// Draws the PvP zone pill's rust plate and coloured inner rim (subtle breathing glow while inside).
    /// </summary>
    static void DrawPvpZonePlate(KitCanvas canvas, UiRect r, bool inside, float s)
    {
        canvas.Plate(r, 4f, tileOffset: new Vector2(-18f, 10f));
        float rimAlpha = inside ? 0.34f + 0.14f * canvas.Motion.Pulse(0.45f) : 0.30f;
        var rimColour = (inside ? canvas.Tokens.BadBright : canvas.Tokens.Good) with { W = rimAlpha };
        var innerRimR = new UiRect(r.X + 2.5f * s, r.Y + 2.5f * s, r.Width - 5f * s, r.Height - 5f * s);
        canvas.Renderer.Rect(innerRimR, Vector4.Zero, 3f * s, rimColour, 1f);
    }

    /// <summary>
    /// Draws a small crossed-swords glyph centred at (<paramref name="cx"/>, <paramref name="cy"/>).
    /// </summary>
    static void DrawCrossedSwords(KitCanvas canvas, float cx, float cy, float radius, Vector4 colour, float s)
    {
        float t = MathF.Max(1.2f, 1.4f * s);
        float d = radius * 0.92f;
        canvas.Renderer.Line(new Vector2(cx - d, cy + d), new Vector2(cx + d, cy - d), t, colour);
        canvas.Renderer.Line(new Vector2(cx - d, cy - d), new Vector2(cx + d, cy + d), t, colour);

        float g0 = radius * 0.25f;
        float g1 = radius * 0.68f;
        canvas.Renderer.Line(new Vector2(cx - g1, cy + g0), new Vector2(cx - g0, cy + g1), t, colour);
        canvas.Renderer.Line(new Vector2(cx + g0, cy + g1), new Vector2(cx + g1, cy + g0), t, colour);
    }

    /// <summary>
    /// Draws a small hollow diamond glyph centred at (<paramref name="cx"/>, <paramref name="cy"/>).
    /// </summary>
    static void DrawSafeDiamond(KitCanvas canvas, float cx, float cy, float radius, Vector4 colour, float s)
    {
        float t = MathF.Max(1.2f, 1.3f * s);
        var top = new Vector2(cx, cy - radius);
        var right = new Vector2(cx + radius, cy);
        var bottom = new Vector2(cx, cy + radius);
        var left = new Vector2(cx - radius, cy);
        canvas.Renderer.Line(top, right, t, colour);
        canvas.Renderer.Line(right, bottom, t, colour);
        canvas.Renderer.Line(bottom, left, t, colour);
        canvas.Renderer.Line(left, top, t, colour);
    }

    /// <summary>
    /// Draws the floating biome title (no plate, small-caps stamp font with drop shadow and subtle letter-spacing expansion over time) and the
    /// single bottom underline that unveils from centre on enter and conceals back on exit.
    /// </summary>
    static float DrawBiomeBanner(KitCanvas canvas, BiomeBanner banner, float centerX, float cursorY, float viewportW, float s, UiRect avoid)
    {
        float a = SmoothAlpha(banner.BiomeAlpha);
        string biome = banner.BiomeName;
        float fontPx = 76f * s;
        float spacing = (2f + 3.5f * banner.BiomeElapsedFraction) * s;
        float maxW = viewportW * 0.88f;
        float maxTextW = canvas.Renderer.MeasureBannerText(biome, fontPx, 5.5f * s, uppercase: false);
        float boxW = MathF.Min(maxW, maxTextW + 24f * s);
        float textH = 74f * s;
        float lineH = 7f * s;
        cursorY = ClearOf(cursorY, boxW, 12f * s + textH + lineH, centerX, avoid, 8f * s);
        var textR = new UiRect(centerX - boxW * 0.5f, cursorY + 12f * s, boxW, textH);

        canvas.Renderer.DrawBannerText(biome, textR, fontPx, canvas.Tokens.PaperLight with { W = a }, letterSpacing: spacing, shadow: true,
            uppercase: false);

        float shownW = MathF.Min(maxTextW, maxW - 16f * s);
        float fullLineW = MathF.Min(MathF.Max(260f * s, shownW + 48f * s), maxW);
        float expand = banner.BiomeLineExpand;
        float revealW = fullLineW * expand;
        if (revealW > 1f)
        {
            float lineY = textR.Y + textR.Height - 4f * s;
            var revealR = new UiRect(centerX - revealW * 0.5f, lineY, revealW, lineH);
            var shadowR = new UiRect(revealR.X + 1.2f * s, revealR.Y + 1.8f * s, revealR.Width, revealR.Height);
            var atlas = canvas.Renderer.Atlas;
            if (atlas.HasAtlas && atlas.BiomeLine.Valid)
            {
                var b = atlas.BiomeLine.BoundsUv;
                float du = b.Z - b.X;
                float half = 0.5f * expand;
                var cropUv = new Vector4(b.X + du * (0.5f - half), b.Y, b.X + du * (0.5f + half), b.W);
                float edgeFade = MathF.Min(0.18f, (1f - expand) * 0.25f);
                canvas.Renderer.Texture(atlas.Atlas, shadowR, cropUv, new Vector4(0f, 0f, 0f, 0.55f * a), sideFade: edgeFade);
                canvas.Renderer.Texture(atlas.Atlas, revealR, cropUv, canvas.Tokens.PaperLight with { W = a }, sideFade: edgeFade);
            }
            else
            {
                canvas.Renderer.Rect(shadowR, new Vector4(0f, 0f, 0f, 0.45f * a));
                canvas.Renderer.Rect(revealR, canvas.Tokens.PaperLight with { W = a * 0.88f });
            }
        }

        return textR.Y + textH + lineH + 14f * s;
    }

    /// <summary>
    /// Draws the town's player shops card (<see cref="TownShopsNotice"/>): a brass-rimmed plate with the PLAYER SHOPS caption and count over the
    /// town's name and its owner; hovering it opens a single row of up to 5 market items (or None), then the list of the shops and their owners,
    /// outlining their buildings and showing overhead name tags.
    /// </summary>
    static float DrawTownShops(KitCanvas canvas, PlayerInterface player, TownShopsNotice notice, TownShopsView shops, float centerX,
        float cursorY, float s, UiRect avoid)
    {
        float pad = 12f * s;
        float headPx = 10.5f * s, townPx = 14.5f * s, rowPx = 12f * s;
        float headH = canvas.Renderer.LineHeight(headPx), townH = canvas.Renderer.LineHeight(townPx), rowH = canvas.Renderer.LineHeight(rowPx) + 4f * s;
        float cellW = 48f * s, iconSz = 40f * s, itemGap = 6f * s;
        float itemsRowW = TownShopsNotice.MaxPreviewItems * cellW + (TownShopsNotice.MaxPreviewItems - 1) * itemGap;
        float w = MathF.Max(240f * s, MathF.Max(itemsRowW, ShopsWidth(canvas, shops, headPx, townPx, rowPx, s)) + pad * 2f);
        float ownerH = shops.Owner is null ? 0f : rowH;
        float closedH = pad * 2f + headH + 2f * s + townH + ownerH;
        cursorY = ClearOf(cursorY, w, closedH + 4f * s, centerX, avoid, 8f * s);
        var closedR = new UiRect(centerX - w * 0.5f, cursorY + 4f * s, w, closedH);

        bool open = closedR.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y) || notice.ListOpen;
        float previewH = shops.Items.Count > 0 ? iconSz + 16f * s + 10f * s : canvas.Renderer.LineHeight(rowPx) + 8f * s;
        float listH = open ? 8f * s + previewH + 8f * s + shops.Shops.Count * rowH : 0f;
        var r = closedR with { Height = closedH + listH };
        bool hovered = r.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);
        notice.ListOpen = hovered;
        if (hovered)
        {
            notice.Hovered();
            canvas.Input.RegisterHitArea(r);
        }

        DrawShopsPlate(canvas, r, s);
        DrawShopsHeading(canvas, shops, r, pad, headPx, townPx, s);

        var closeR = new UiRect(r.X + w - pad - 20f * s, r.Y + pad + (headH - 20f * s) * 0.5f, 20f * s, 20f * s);
        if (ClosePressed(canvas, KitMotion.Id(0xC560u), closeR)) notice.Dismiss();

        if (shops.Owner is { } owner) DrawShopsOwner(canvas, owner, r, pad, closedR.Y + closedH - pad - ownerH, rowPx, s);
        if (open)
        {
            var bodyR = new UiRect(r.X + pad, closedR.Y + closedH, r.Width - pad * 2f, listH);
            DrawShopsBody(canvas, player, shops, bodyR, rowPx, rowH, cellW, iconSz, itemGap, previewH, s);
        }

        return cursorY + r.Height + 14f * s;
    }

    /// <summary>
    /// The width the card's widest line needs: the heading, the town's name, its owner, or a shop's name and owner.
    /// </summary>
    static float ShopsWidth(KitCanvas canvas, TownShopsView shops, float headPx, float townPx, float rowPx, float s)
    {
        float widest = MathF.Max(canvas.Renderer.MeasureText(Loc.Tr("Player shops"), headPx, 1f * s, uppercase: true) + (40f + ShopCloseSpace) * s,
            canvas.Renderer.MeasureText(shops.Town, townPx));
        if (shops.Owner is { } owner) widest = MathF.Max(widest, RowWidth(canvas, Loc.Tr("Owner"), owner, rowPx, s));
        foreach (var shop in shops.Shops)
            widest = MathF.Max(widest, RowWidth(canvas, shop.Name, shop.OwnerName, rowPx, s));

        return MathF.Min(widest, 460f * s);
    }

    /// <summary>
    /// The width a row of <paramref name="left"/> and <paramref name="right"/> needs, with the gap between them.
    /// </summary>
    static float RowWidth(KitCanvas canvas, string left, string right, float rowPx, float s) =>
        canvas.Renderer.MeasureText(left, rowPx) + canvas.Renderer.MeasureText(right, rowPx) + 28f * s;

    /// <summary>
    /// The card's plate, with the brass inner rim the trade banner has.
    /// </summary>
    static void DrawShopsPlate(KitCanvas canvas, UiRect r, float s)
    {
        canvas.Plate(r, 4f, tileOffset: new Vector2(-24f, 18f), dropShadow: true);

        var innerR = new UiRect(r.X + 3f * s, r.Y + 3f * s, r.Width - 6f * s, r.Height - 6f * s);
        canvas.Renderer.Rect(innerR, Vector4.Zero, 3f * s, canvas.Tokens.BrassLight with { W = 0.22f }, 1f);
    }

    /// <summary>
    /// The PLAYER SHOPS caption with the shop count at its right, over the town's name.
    /// </summary>
    static void DrawShopsHeading(KitCanvas canvas, TownShopsView shops, UiRect r, float pad, float headPx, float townPx, float s)
    {
        float x = r.X + pad;
        float y = r.Y + pad;
        canvas.Renderer.DrawText(Loc.Tr("Player shops"), x, y, headPx, canvas.Tokens.BrassLight, 1f * s, uppercase: true);

        string count = shops.Shops.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        float countW = canvas.Renderer.MeasureText(count, headPx) + 12f * s;
        var chipR = new UiRect(r.X + r.Width - pad - countW - ShopCloseSpace * s, y - 1f * s, countW, canvas.Renderer.LineHeight(headPx) + 2f * s);
        canvas.Renderer.Rect(chipR, UiTokens.Rgba(12, 10, 9, 0.75f), 3f * s, canvas.Tokens.PlateRimSoft, 1f);
        canvas.DrawCenteredText(count, chipR, headPx, canvas.Tokens.PaperLight);

        float townY = y + canvas.Renderer.LineHeight(headPx) + 2f * s;
        string town = canvas.Renderer.FitText(shops.Town, r.Width - pad * 2f, townPx);
        canvas.Renderer.DrawText(town, x, townY, townPx, canvas.Tokens.PaperLight);
    }

    /// <summary>
    /// The town's owner under its name at <paramref name="y"/>: the Owner label, the faction right-aligned.
    /// </summary>
    static void DrawShopsOwner(KitCanvas canvas, string owner, UiRect r, float pad, float y, float rowPx, float s) =>
        DrawShopsRow(canvas, Loc.Tr("Owner"), owner, r.X + pad, y, r.Width - pad * 2f, rowPx, canvas.Tokens.GreyedBright, canvas.Tokens.Main, s);

    /// <summary>
    /// The opened list under a soft rule: up to five market items in a single row (or None), followed by each shop's name and owner.
    /// </summary>
    static void DrawShopsBody(KitCanvas canvas, PlayerInterface player, TownShopsView shops, UiRect listR, float rowPx, float rowH,
        float cellW, float iconSz, float itemGap, float previewH, float s)
    {
        canvas.Rule(listR.X, listR.Y + 2f * s, listR.Width, soft: true);
        float y = listR.Y + 6f * s;

        if (shops.Items.Count == 0)
        {
            canvas.Renderer.DrawText(Loc.Tr("None"), listR.X, y + 2f * s, rowPx, canvas.Tokens.GreyedBright);
        }
        else
        {
            for (int i = 0; i < shops.Items.Count; i++)
            {
                var order = shops.Items[i];
                float cx = listR.X + i * (cellW + itemGap);
                MapMarketTooltipCard.DrawOrderCell(canvas, player, order, order.IsBuyOrder, cx, y + 2f * s, cellW, iconSz, s);
            }
        }

        y += previewH;
        canvas.Rule(listR.X, y + 2f * s, listR.Width, soft: true);
        y += 8f * s;

        foreach (var shop in shops.Shops)
        {
            DrawShopsRow(canvas, shop.Name, shop.OwnerName, listR.X, y, listR.Width, rowPx, canvas.Tokens.Main, canvas.Tokens.GreyedBright, s);
            y += rowH;
        }
    }

    /// <summary>
    /// One row of the card <paramref name="width"/> wide at (<paramref name="x"/>, <paramref name="y"/>): <paramref name="left"/> cut to fit,
    /// <paramref name="right"/> right-aligned.
    /// </summary>
    static void DrawShopsRow(KitCanvas canvas, string left, string right, float x, float y, float width, float rowPx, Vector4 leftInk,
        Vector4 rightInk, float s)
    {
        float rightW = canvas.Renderer.MeasureText(right, rowPx);
        string fitted = canvas.Renderer.FitText(left, MathF.Max(20f * s, width - rightW - 12f * s), rowPx);
        canvas.Renderer.DrawText(fitted, x, y + 2f * s, rowPx, leftInk);
        canvas.Renderer.DrawText(right, x + width - rightW, y + 2f * s, rowPx, rightInk);
    }

    /// <summary>
    /// Draws the message panel's notice on a plate centred at <paramref name="centerX"/>: a long one wraps onto more lines and the plate grows.
    /// Server announcements (<c>say</c> / <c>tell</c>) use larger text and a wider plate.
    /// </summary>
    static void DrawNotice(KitCanvas canvas, (string Text, bool Error, bool Announcement) notice, float a, float centerX, float cursorY,
        float viewportW, float s, UiRect avoid)
    {
        float fontPx = (notice.Announcement ? 17f : 13f) * s;
        float padX = (notice.Announcement ? 44f : 36f) * s;
        float maxW = notice.Announcement ? MathF.Min(viewportW * 0.70f, 760f * s) : MathF.Min(viewportW * 0.55f, 540f * s);
        var lines = canvas.Renderer.WrapText(notice.Text, maxW - padX, fontPx);
        if (lines.Count == 0) return;

        float textW = lines.Max(line => canvas.Renderer.MeasureText(line, fontPx));
        float lineH = canvas.Renderer.LineHeight(fontPx);
        float h = notice.Announcement ? MathF.Max(34f * s, lines.Count * lineH + 18f * s) : 28f * s + (lines.Count - 1) * lineH;
        cursorY = ClearOf(cursorY, textW + padX, h + 4f * s, centerX, avoid, 8f * s);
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
    /// Fit the three Christmas actions and their explanation on one plate above the usual notifications.
    /// </summary>
    static float DrawChristmas(KitCanvas canvas, ChristmasNotice notice, float centerX, float y, float viewportW, float s, UiRect avoid)
    {
        float scale = Math.Min(s, viewportW / 740f);
        float w = 716 * scale;
        float h = 84 * scale;
        centerX = Math.Clamp(centerX, w / 2, viewportW - w / 2);
        y = ClearOf(y, w, h, centerX, avoid, 8 * scale);
        var panel = new UiRect(centerX - w / 2, y, w, h);
        canvas.Input.RegisterHitArea(panel);
        canvas.Scale = scale;
        canvas.Plate(panel, 4f, dropShadow: true);

        var text = new UiRect(panel.X, y + 5 * scale, w, 34 * scale);
        canvas.DrawCenteredText(ChristmasNotice.Message, text, 15 * scale, canvas.Tokens.BrassLight);

        bool Button(int index, float offset, float width, string label)
        {
            var rect = new UiRect(panel.X + offset * scale, y + 41 * scale, width * scale, 31 * scale);

            return canvas.ForgedButton(KitMotion.Id(0xC4F9u, index), rect, label, fontSize: 13, uppercase: false);
        }

        if (Button(0, 14, 100, Loc.Tr("OK"))) notice.Accept();
        if (Button(1, 122, 386, ChristmasNotice.Weather)) notice.EnableWeather();
        if (Button(2, 516, 186, ChristmasNotice.All)) notice.DisableAll();
        canvas.Scale = s;

        return y + h + 8 * scale;
    }

    /// <summary>
    /// Draws the Restart button centred at <paramref name="centerX"/>, which asks as the pause menu's does; returns the stack's next top.
    /// </summary>
    static float DrawRestart(KitCanvas canvas, PlayerInterface player, float centerX, float cursorY, float s, UiRect avoid)
    {
        float w = 140f * s;
        float h = 30f * s;
        cursorY = ClearOf(cursorY, w, h, centerX, avoid, 8f * s);
        var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
        canvas.Input.RegisterHitArea(r);

        // Its own scope: 0xC4C0 is the chat's first channel tab (MeitouChatPanel), drawn after it, which took its clicks.
        if (canvas.ForgedButton(KitMotion.Id(0xC4F8u), r, Loc.Tr("Restart"), danger: true, fontSize: 12f))
            player.Frontend.HandleFrontendAction(new("menu", "RestartButton", "restart"));

        return cursorY + h + 8f * s;
    }

    /// <summary>
    /// Draws the Meitou rust-plate multiplayer trade banner centred at <paramref name="centerX"/> with live deal status and a button to open or
    /// hide the standalone trade window; returns the stack's next top.
    /// </summary>
    static float DrawTradeOffer(KitCanvas canvas, PlayerInterface player, Simulation.Trading.ExchangeView deal, float centerX, float cursorY,
        float viewportW, float s, UiRect avoid)
    {
        var status = ExchangeWindow.DescribeDeal(deal);
        float w = MathF.Min(viewportW * 0.72f, 380f * s);
        float h = 46f * s;
        cursorY = ClearOf(cursorY, w, h, centerX, avoid, 8f * s);
        var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
        canvas.Input.RegisterHitArea(r);

        canvas.Plate(r, 4f, tileOffset: new Vector2(-24f, 18f));

        float rimAlpha = status.Pulse ? 0.22f + 0.14f * canvas.Motion.Pulse(3f / MathF.Tau) : 0.22f;
        var innerRimR = new UiRect(r.X + 3f * s, r.Y + 3f * s, r.Width - 6f * s, r.Height - 6f * s);
        var accentCol = status.Phase is ExchangeDealPhase.Completing or ExchangeDealPhase.PartnerAccepted
            ? canvas.Tokens.Good
            : canvas.Tokens.BrassLight;
        canvas.Renderer.Rect(innerRimR, Vector4.Zero, 3f * s, accentCol with { W = rimAlpha }, 1f);

        if (player.Exchange.FlashIntensity() is float flash and > 0.01f)
        {
            var flashCol = ExchangeWindow.FlashColour;
            canvas.Renderer.Rect(r, flashCol with { W = 0.14f * flash }, 4f * s, flashCol with { W = 0.92f * flash }, 2f * s);
        }

        float padX = 12f * s;
        float btnW = 78f * s;
        float btnH = 28f * s;
        var btnR = new UiRect(r.X + r.Width - padX - btnW, r.Y + (r.Height - btnH) * 0.5f, btnW, btnH);
        bool clicked = player.Exchange.IsOpen
            ? canvas.ForgedButton(KitMotion.Id(0xC4D0u), btnR, Loc.Tr("Hide"), fontSize: 11.5f, uppercase: false)
            : canvas.PaperButton(KitMotion.Id(0xC4D0u), btnR, Loc.Tr("Open"), fontSize: 11.5f, uppercase: false);
        if (clicked) player.Exchange.ToggleWindow();

        float textX = r.X + padX;
        float textMaxW = MathF.Max(40f, btnR.X - textX - 10f * s);

        float titlePx = 12.5f * s;
        float statusPx = 11f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx);
        float statusH = canvas.Renderer.LineHeight(statusPx);
        float lineGap = 2f * s;
        float blockTop = r.Y + (r.Height - (titleH + lineGap + statusH)) * 0.5f;

        string titleText = canvas.Renderer.FitText(Loc.Tr("Trade") + ": " + deal.Title, textMaxW, titlePx);
        canvas.Renderer.DrawText(titleText, textX, blockTop, titlePx, canvas.Tokens.PaperLight);

        float statusY = blockTop + titleH + lineGap;
        string incoming = ExchangeWindow.IncomingSummary(deal);
        string statusText = canvas.Renderer.FitText(status.Label, textMaxW, statusPx);
        float statusW = canvas.Renderer.DrawText(statusText, textX, statusY, statusPx, status.Colour);

        if (incoming.Length > 0)
        {
            float sumX = textX + statusW;
            float sumMaxW = textX + textMaxW - sumX;
            if (sumMaxW > 36f * s)
            {
                string detail = canvas.Renderer.FitText("  -  " + incoming, sumMaxW, statusPx);
                canvas.Renderer.DrawText(detail, sumX, statusY, statusPx, canvas.Tokens.GreyedBright);
            }
        }

        return cursorY + h + 8f * s;
    }

    /// <summary>
    /// Draws the clickable Meitou rust-plate banner for admin-dismantled buildings and their claimable ingredients; returns the stack's next top.
    /// </summary>
    static float DrawDismantleStash(KitCanvas canvas, PlayerInterface player, Simulation.Construction.DismantleStashView stash, float centerX,
        float cursorY, float viewportW, float s, UiRect avoid)
    {
        float w = MathF.Min(viewportW * 0.72f, 390f * s);
        float h = 46f * s;
        cursorY = ClearOf(cursorY, w, h, centerX, avoid, 8f * s);
        var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
        canvas.Input.RegisterHitArea(r);

        bool hovered = r.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);
        canvas.Plate(r, 4f, tileOffset: new Vector2(-18f, 12f));
        var rimR = new UiRect(r.X + 3f * s, r.Y + 3f * s, r.Width - 6f * s, r.Height - 6f * s);
        canvas.Renderer.Rect(rimR, Vector4.Zero, 3f * s, canvas.Tokens.BrassLight with { W = hovered ? 0.52f : 0.28f }, 1f);

        float padX = 12f * s;
        float btnW = 82f * s;
        float btnH = 28f * s;
        var btnR = new UiRect(r.X + r.Width - padX - btnW, r.Y + (r.Height - btnH) * 0.5f, btnW, btnH);
        bool empty = stash.Items.Count == 0;
        string btnText = empty ? Loc.Tr("Dismiss") : player.DismantleStash.IsOpen ? Loc.Tr("Hide") : Loc.Tr("Open");
        bool btnClicked = player.DismantleStash.IsOpen || empty
            ? canvas.ForgedButton(KitMotion.Id(0xC5A0u), btnR, btnText, fontSize: 11.5f, uppercase: false)
            : canvas.PaperButton(KitMotion.Id(0xC5A0u), btnR, btnText, fontSize: 11.5f, uppercase: false);
        bool bodyClicked = !btnClicked && canvas.Input.Interact(KitMotion.Id(0xC5A1u), r).Clicked;
        if (btnClicked || bodyClicked) player.DismantleStash.ToggleWindow();

        float textX = r.X + padX;
        float textMaxW = MathF.Max(40f, btnR.X - textX - 10f * s);
        float titlePx = 12.5f * s;
        float detailPx = 11f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx);
        float detailH = canvas.Renderer.LineHeight(detailPx);
        float lineGap = 2f * s;
        float blockTop = r.Y + (r.Height - (titleH + lineGap + detailH)) * 0.5f;

        string titleText = canvas.Renderer.FitText(Loc.Tr("Removed buildings"), textMaxW, titlePx);
        canvas.Renderer.DrawText(titleText, textX, blockTop, titlePx, canvas.Tokens.PaperLight);

        string detailText = canvas.Renderer.FitText(DismantleStashWindow.SummaryText(stash), textMaxW, detailPx);
        canvas.Renderer.DrawText(detailText, textX, blockTop + titleH + lineGap, detailPx, canvas.Tokens.BrassLight);

        return cursorY + h + 8f * s;
    }

    /// <summary>
    /// Draws a closeable Meitou rust-plate banner for each active incoming faction invitation not dismissed by the player; returns the stack's next
    /// top.
    /// </summary>
    float DrawFactionInvites(KitCanvas canvas, PlayerInterface player, float centerX, float cursorY, float viewportW, float s, UiRect avoid)
    {
        var snap = player.Session.CurrentSnapshot;
        var viewer = snap.Viewer;
        if (_dismissedInvites.Count > 0) _dismissedInvites.RemoveWhere(k => k.Expires <= snap.Tick);
        if (_announcedInvites.Count > 0) _announcedInvites.RemoveWhere(k => k.Expires <= snap.Tick);

        int shown = 0;
        for (int i = 0; i < viewer.Invites.Count && shown < 3; i++)
        {
            var invite = viewer.Invites[i];
            if (invite.To != viewer.SeatId || invite.Expires <= snap.Tick) continue;
            var key = (invite.From, invite.Expires);
            if (_dismissedInvites.Contains(key)) continue;

            if (_announcedInvites.Add(key)) player.InterfaceSounds.Chime();
            cursorY = DrawFactionInviteBanner(canvas, player, snap, invite, shown, centerX, cursorY, viewportW, s, avoid);
            shown++;
        }

        return cursorY;
    }

    /// <summary>
    /// Draws the common banner close button and reports a click.
    /// </summary>
    static bool ClosePressed(KitCanvas canvas, ulong id, UiRect rect) =>
        canvas.ForgedButton(id, rect, "x", fontSize: 11f, uppercase: false, tooltip: Loc.Tr("Close"));

    /// <summary>
    /// Draws a single closeable faction invitation banner with Accept, Decline, and Close buttons.
    /// </summary>
    float DrawFactionInviteBanner(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, Simulation.Player.ClanInvite invite, int index,
        float centerX, float cursorY, float viewportW, float s, UiRect avoid)
    {
        string factionName = ResolveInviteFactionName(player, snap, invite.Faction);
        string senderName = ResolveInviteSenderName(snap, invite.From);
        var banner = new OfferBanner(Loc.Tr("Faction invite") + ": " + factionName, Loc.Tr("Invited by {1}", senderName), Loc.Tr("Accept"),
            true, OfferCountdown.Remaining(player, invite.Expires, Simulation.Player.ClanInvites.LifeSeconds));
        var (press, nextY) = DrawOfferBanner(canvas, banner, InviteScope, index, centerX, cursorY, viewportW, s, avoid);

        if (press == OfferPress.Close) _dismissedInvites.Add((invite.From, invite.Expires));
        else if (press == OfferPress.Decline) player.Say(new ClanDeclineCommand(invite.From) { Tick = player.Session.CommandTick });
        else if (press == OfferPress.Accept) player.FactionWindow.Clans.AcceptInvite(snap, invite);

        return nextY;
    }

    /// <summary>
    /// Draws a closeable banner for each open peace, alliance or war offer to the viewer's faction (<see cref="DiplomacySection.Alerts"/>) not
    /// dismissed by the player, at most three, chiming as a new tutorial does when a new one shows; returns the stack's next top.
    /// </summary>
    float DrawDiplomacyOffers(KitCanvas canvas, PlayerInterface player, float centerX, float cursorY, float viewportW, float s, UiRect avoid)
    {
        var snap = player.Session.CurrentSnapshot;
        var diplomacy = player.FactionWindow.Diplomacy;
        if (_dismissedOffers.Count > 0) _dismissedOffers.RemoveWhere(k => k.Expires <= snap.Tick);
        if (_announcedOffers.Count > 0) _announcedOffers.RemoveWhere(k => k.Expires <= snap.Tick);

        int shown = 0;
        foreach (var alert in diplomacy.Alerts(snap))
        {
            var key = (alert.Offer.From, alert.Offer.Expires);
            if (_dismissedOffers.Contains(key)) continue;
            if (shown == 3) break;

            if (_announcedOffers.Add(key)) player.InterfaceSounds.Chime();
            cursorY = DrawDiplomacyOffer(canvas, player, alert, shown, centerX, cursorY, viewportW, s, avoid);
            shown++;
        }

        return cursorY;
    }

    /// <summary>
    /// Draws one offer's banner: Accept and Decline press the faction row's buttons (<see cref="DiplomacySection.Press(string)"/>), the close
    /// button hides it until a new offer replaces it.
    /// </summary>
    float DrawDiplomacyOffer(KitCanvas canvas, PlayerInterface player, DiplomacySection.OfferAlert alert, int index, float centerX, float cursorY,
        float viewportW, float s, UiRect avoid)
    {
        var banner = new OfferBanner(alert.Title, alert.Detail, alert.Accept, alert.DeclineAction is not null,
            OfferCountdown.Remaining(player, alert.Offer.Expires, PeaceOffers.LifeSeconds));
        var (press, nextY) = DrawOfferBanner(canvas, banner, DiplomacyScope, index, centerX, cursorY, viewportW, s, avoid);

        if (press == OfferPress.Close) _dismissedOffers.Add((alert.Offer.From, alert.Offer.Expires));
        else if (press == OfferPress.Decline && alert.DeclineAction is { } decline) player.FactionWindow.Diplomacy.Press(decline);
        else if (press == OfferPress.Accept) player.FactionWindow.Diplomacy.Press(alert.AcceptAction);

        return nextY;
    }

    /// <summary>
    /// Draws closeable banners for incoming coalition invitations, N-to-N war challenges, bloc/separate peace offers, and reinforcement requests.
    /// </summary>
    float DrawBlocAlerts(KitCanvas canvas, PlayerInterface player, float centerX, float cursorY, float viewportW, float s, UiRect avoid)
    {
        var snap = player.Session.CurrentSnapshot;
        var diplomacy = player.FactionWindow.Diplomacy;
        if (_dismissedBlocAlerts.Count > 0) _dismissedBlocAlerts.RemoveWhere(k => k.Expires <= snap.Tick);
        if (_announcedBlocAlerts.Count > 0) _announcedBlocAlerts.RemoveWhere(k => k.Expires <= snap.Tick);

        int shown = 0;
        foreach (var alert in diplomacy.BlocAlerts(snap))
        {
            var key = (alert.Key, alert.Expires);
            if (_dismissedBlocAlerts.Contains(key)) continue;
            if (shown == 3) break;

            if (_announcedBlocAlerts.Add(key)) player.InterfaceSounds.Chime();
            var banner = new OfferBanner(alert.Title, alert.Detail, alert.Accept, alert.DeclineAction is not null,
                OfferCountdown.Remaining(player, alert.Expires, alert.LifeSeconds));
            var (press, nextY) = DrawOfferBanner(canvas, banner, BlocAlertScope, shown, centerX, cursorY, viewportW, s, avoid);
            if (press == OfferPress.Close) _dismissedBlocAlerts.Add(key);
            else if (press == OfferPress.Decline && alert.DeclineAction is { } decline) diplomacy.Press(decline);
            else if (press == OfferPress.Accept) diplomacy.Press(alert.AcceptAction);

            cursorY = nextY;
            shown++;
        }

        return cursorY;
    }

    /// <summary>
    /// Draws a closeable banner for each pick-up or sparring offer not dismissed locally, at most three, chiming once per
    /// new offer; returns the stack's next top.
    /// </summary>
    float DrawCarryOffers(KitCanvas canvas, PlayerInterface player, float centerX, float cursorY, float viewportW, float s, UiRect avoid)
    {
        var snap = player.Session.CurrentSnapshot;
        if (_dismissedCarryOffers.Count > 0) _dismissedCarryOffers.RemoveWhere(k => k.Expires <= snap.Tick);
        CarryOfferBanner.PruneAnnounced(snap, _announcedCarryOffers);

        int shown = 0;
        foreach (var offer in player.CarryOffers.Visible(snap))
        {
            var key = (offer.Carrier, offer.Target, offer.Expires, offer.Sparring);
            if (_dismissedCarryOffers.Contains(key)) continue;
            if (shown == 3) break;

            if (offer.Expires >= 0 && _announcedCarryOffers.Add(key)) player.InterfaceSounds.Chime();
            cursorY = DrawCarryOffer(canvas, player, snap, offer, shown, centerX, cursorY, viewportW, s, avoid);
            shown++;
        }

        return cursorY;
    }

    /// <summary>
    /// Draws an invitation with Accept and Decline or a pending challenge with Withdraw.
    /// </summary>
    float DrawCarryOffer(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, CarryOffer offer, int index,
        float centerX, float cursorY, float viewportW, float s, UiRect avoid)
    {
        var (title, detail) = player.CarryOffers.Describe(snap, offer);
        var (action, canDecline) = CarryOfferBanner.Actions(snap, offer);
        var banner = new OfferBanner(title, detail, action, canDecline, player.CarryOffers.Remaining(snap, offer), Closeable: offer.Expires > 0);

        // Bind a press to the displayed terms, even when a different challenge takes the same slot before release.
        int key = offer.Sparring ? HashCode.Combine(offer.Carrier, offer.Target, offer.Expires, offer.ToTheDeath) : index;
        var (press, nextY) = DrawOfferBanner(canvas, banner, CarryOfferScope, key, centerX, cursorY, viewportW, s, avoid,
            offer.Sparring ? player.CarryOffers : null, offer);

        if (press == OfferPress.Close) _dismissedCarryOffers.Add((offer.Carrier, offer.Target, offer.Expires, offer.Sparring));
        else if (press == OfferPress.Decline) player.CarryOffers.Decline(offer);
        else if (press == OfferPress.Accept) player.CarryOffers.Primary(offer);

        return nextY;
    }

    /// <summary>
    /// Draws a Get dropped banner for each carried character of the viewer's faction that may ask its carrier to drop it, at most three, chiming
    /// once per carry; returns the stack's next top.
    /// </summary>
    float DrawCarriedBanners(KitCanvas canvas, PlayerInterface player, float centerX, float cursorY, float viewportW, float s, UiRect avoid)
    {
        var snap = player.Session.CurrentSnapshot;
        _activeCarried.Clear();
        int own = snap.Viewer.Faction;
        int shown = 0;

        foreach (var carried in snap.Characters)
        {
            if (carried.Faction != own || carried.CarriedBy.IsNone) continue;
            if (!DiplomacySection.CanGetDropped(snap, carried, out var carrier, out int carrierFaction)) continue;

            var key = (carried.Id, carried.CarriedBy);
            _activeCarried.Add(key);
            if (shown == 3) continue;

            if (_announcedCarried.Add(key)) player.InterfaceSounds.Chime();

            var (title, detail) = player.CarryOffers.DescribeCarried(carried, carrier, carrierFaction);
            var banner = new OfferBanner(title, detail, Loc.Tr("Get dropped"), Decline: false, Remaining: 0f, Closeable: false);
            var (press, nextY) = DrawOfferBanner(canvas, banner, CarriedScope, shown, centerX, cursorY, viewportW, s, avoid);
            if (press == OfferPress.Accept) player.CarryOffers.ReleaseCarried(carried.Id);

            cursorY = nextY;
            shown++;
        }

        if (_announcedCarried.Count > 0) _announcedCarried.RemoveWhere(k => !_activeCarried.Contains(k));
        return cursorY;
    }

    /// <summary>
    /// Draws an offer banner at <paramref name="cursorY"/> (shifted clear of <paramref name="avoid"/>) centred at <paramref name="centerX"/>:
    /// its title over its line, then Accept (when it has a caption), Decline (when it has one) and the close button (when closeable); returns the
    /// button pressed this frame and the next stack top.
    /// </summary>
    static (OfferPress Press, float NextY) DrawOfferBanner(KitCanvas canvas, OfferBanner banner, uint scope, int index, float centerX, float cursorY,
        float viewportW, float s, UiRect avoid, CarryOfferBanner? sparring = null, CarryOffer offer = default)
    {
        float w = MathF.Min(viewportW * 0.78f, 460f * s);
        float h = (OfferBannerHeight + (sparring is null ? 0f : 34f)) * s;
        cursorY = ClearOf(cursorY, w, h, centerX, avoid, 8f * s);
        var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
        canvas.Input.RegisterHitArea(r);

        canvas.Plate(r, 4f, tileOffset: new Vector2(-24f, 18f));
        var innerRimR = new UiRect(r.X + 3f * s, r.Y + 3f * s, r.Width - 6f * s, r.Height - 6f * s);
        canvas.Renderer.Rect(innerRimR, Vector4.Zero, 3f * s, canvas.Tokens.BrassLight with { W = 0.24f }, 1f);

        OfferCountdown.Draw(canvas, r, banner.Remaining);
        if (sparring is not null) DrawSparRow(canvas, sparring, offer, banner.Detail, r, index, s);

        var press = DrawOfferActions(canvas, banner, scope, index, r, s, offer);
        return (press, cursorY + h + 8f * s);
    }

    /// <summary>
    /// The entire card identifies both fighters. Only the comparison control opens their stats.
    /// </summary>
    static void DrawSparRow(KitCanvas canvas, CarryOfferBanner banners, CarryOffer offer, string names, UiRect r, int index, float s)
    {
        if (canvas.Input.Hovers(r)) banners.Hover(offer, r);

        float x = r.X + 12f * s;
        float y = r.Y + OfferBannerHeight * s;
        ulong id = KitMotion.Id(CarryOfferScope, index, 3);
        if (offer.Comparison is { } stats)
        {
            string label = Loc.Tr("Stats");
            float width = MathF.Max(76f * s, canvas.Renderer.MeasureText(label, 11f * s) + 22f * s);
            var button = new UiRect(x, y, width, 25f * s);
            string? tip = canvas.Input.Hovers(button) ? CarryOfferBanner.Comparison(names, stats) : null;
            canvas.ForgedButton(id, button, label, fontSize: 11f, uppercase: false, tooltip: tip, silent: true);
            return;
        }

        if (offer.Expires >= 0) return;

        string text = Loc.Tr("To the death?");
        float size = 21f * s;
        var box = new UiRect(x, y + 1f * s, size, size);
        bool tick = canvas.TickBox(id, box, offer.ToTheDeath);
        float px = 12f * s;
        var caption = new UiRect(x + size, y, canvas.Renderer.MeasureText(text, px) + 12f * s, 24f * s);
        var (_, _, click, _, _) = canvas.Input.Interact(KitMotion.Id(CarryOfferScope, index, 4), caption);
        canvas.DrawCenteredText(text, caption, px, canvas.Tokens.PaperLight, 0, uppercase: false);
        if (tick || click) banners.ToggleDeath(offer);
    }

    /// <summary>
    /// Sparring uses a full-width heading above the actions. Other offers fit on one row.
    /// </summary>
    static OfferPress DrawOfferActions(KitCanvas canvas, OfferBanner banner, uint scope, int index, UiRect r, float s, CarryOffer offer)
    {
        float padX = 12f * s;
        float gap = 6f * s;
        float closeSz = 24f * s;
        float btnW = 72f * s;
        float btnH = 28f * s;
        float acceptW = banner.Accept is null ? 0f : MathF.Max(btnW, canvas.Renderer.MeasureText(banner.Accept, 11f * s) + 20f * s);
        float rightEdge = r.X + r.Width - padX;
        float center = r.Y + (offer.Sparring ? OfferBannerHeight * s : r.Height) * 0.5f;
        float actionY = (offer.Sparring ? r.Y + 58f * s : center) - btnH * 0.5f;
        var press = OfferPress.None;

        if (banner.Closeable)
        {
            var closeR = new UiRect(rightEdge - closeSz, center - closeSz * 0.5f, closeSz, closeSz);
            if (ClosePressed(canvas, KitMotion.Id(scope, index, 0), closeR)) press = OfferPress.Close;
            rightEdge = closeR.X - gap;
        }

        float textX = r.X + padX;
        if (offer.Sparring)
        {
            DrawOfferText(canvas, banner, textX, rightEdge - textX, r with { Height = OfferBannerHeight * s }, s);
            rightEdge = r.X + r.Width - padX;
        }

        if (banner.Decline)
        {
            var declineR = new UiRect(rightEdge - btnW, actionY, btnW, btnH);
            string decline = offer.Expires < 0 ? Loc.Tr("Cancel") : Loc.Tr("Decline");
            if (canvas.ForgedButton(KitMotion.Id(scope, index, 1), declineR, decline, danger: true, fontSize: 11f, uppercase: false))
                press = OfferPress.Decline;
            rightEdge = declineR.X - gap;
        }

        if (banner.Accept is { } accept)
        {
            var acceptR = new UiRect(rightEdge - acceptW, actionY, acceptW, btnH);
            if (canvas.PaperButton(KitMotion.Id(scope, index, 2), acceptR, accept, fontSize: 11f, uppercase: false))
                press = OfferPress.Accept;
            rightEdge = acceptR.X;
        }

        if (!offer.Sparring) DrawOfferText(canvas, banner, textX, MathF.Max(40f, rightEdge - textX - 10f * s), r, s);

        return press;
    }

    /// <summary>
    /// The offer banner's title over its line, cut to <paramref name="textMaxW"/> and centred in <paramref name="r"/>'s height.
    /// </summary>
    static void DrawOfferText(KitCanvas canvas, OfferBanner banner, float textX, float textMaxW, UiRect r, float s)
    {
        float titlePx = 12.5f * s;
        float subPx = 11f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx);
        float subH = canvas.Renderer.LineHeight(subPx);
        float lineGap = 2f * s;
        float blockTop = r.Y + (r.Height - (titleH + lineGap + subH)) * 0.5f;

        string titleText = canvas.Renderer.FitText(banner.Title, textMaxW, titlePx);
        canvas.Renderer.DrawText(titleText, textX, blockTop, titlePx, canvas.Tokens.PaperLight);

        string subText = canvas.Renderer.FitText(banner.Detail, textMaxW, subPx);
        canvas.Renderer.DrawText(subText, textX, blockTop + titleH + lineGap, subPx, canvas.Tokens.BrassLight);
    }

    /// <summary>
    /// Resolves the display name of the inviting faction.
    /// </summary>
    static string ResolveInviteFactionName(PlayerInterface player, WorldSnapshot snap, int factionIndex)
    {
        foreach (var hf in snap.HumanFactions)
        {
            if (hf.Index == factionIndex && !string.IsNullOrEmpty(hf.Name)) return hf.Name;
        }

        string? fallback = player.FactionName?.Invoke(factionIndex);
        return !string.IsNullOrEmpty(fallback) ? fallback : Loc.Tr("Faction");
    }

    /// <summary>
    /// Resolves the display name of the player who sent the faction invitation.
    /// </summary>
    static string ResolveInviteSenderName(WorldSnapshot snap, int fromSeat)
    {
        foreach (var seat in snap.Players)
        {
            if (seat.Seat == fromSeat) return seat.Name;
        }

        return Simulation.Player.PlayerSeat.NameOf(null, fromSeat);
    }
}
