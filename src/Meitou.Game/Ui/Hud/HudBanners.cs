using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Factions;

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
    /// Faction invitations locally dismissed with the close button (keyed by sender seat and expiry tick so a fresh invite shows again).
    /// </summary>
    readonly HashSet<(int From, long Expires)> _dismissedInvites = [];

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

        // 3. Active multiplayer trade deal banner with live status and Open/Hide button
        if (player.Exchange.ActiveDeal is { } deal) cursorY = DrawTradeOffer(canvas, player, deal, centerX, cursorY, viewportW, s);

        // 4. Incoming faction invitations (closeable without declining)
        cursorY = DrawFactionInvites(canvas, player, centerX, cursorY, viewportW, s);

        // 5. Player shops of the town the viewer's characters entered (multiplayer)
        if (player.TownShops.Current is { } shops) cursorY = DrawTownShops(canvas, player.TownShops, shops, centerX, cursorY, s);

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
    /// Draws the town's player shops plate (<see cref="TownShopsNotice"/>): hovering it lists them as its tooltip and outlines their buildings.
    /// </summary>
    static float DrawTownShops(KitCanvas canvas, TownShopsNotice notice,
        (string Town, IReadOnlyList<Simulation.Trading.PlayerShopListing> Shops, float Alpha) shops, float centerX, float cursorY, float s)
    {
        string label = TownShopsNotice.Title(shops.Town, shops.Shops.Count);
        float fontPx = 13f * s;
        float w = canvas.Renderer.MeasureText(label, fontPx) + 40f * s;
        float h = 28f * s;
        var r = new UiRect(centerX - w * 0.5f, cursorY + 4f * s, w, h);

        float plateOpacity = canvas.Tokens.PlateOpacity;
        canvas.Tokens.PlateOpacity = plateOpacity * shops.Alpha;
        canvas.Plate(r);
        canvas.Tokens.PlateOpacity = plateOpacity;
        canvas.DrawCenteredText(label, r, fontPx, canvas.Tokens.PaperLight with { W = shops.Alpha });

        if (r.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y))
        {
            notice.Hovered();
            canvas.Input.HoveredTooltip = TownShopsNotice.ListText(shops.Shops);
            canvas.Input.HoveredRect = r;
        }

        return cursorY + h + 10f * s;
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
        float viewportW, float s)
    {
        var status = ExchangeWindow.DescribeDeal(deal);
        float w = MathF.Min(viewportW * 0.72f, 380f * s);
        float h = 46f * s;
        var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
        canvas.Input.RegisterHitArea(r);

        canvas.Plate(r, 4f, tileOffset: new Vector2(-24f, 18f));

        float rimAlpha = status.Pulse ? 0.22f + 0.14f * canvas.Motion.Pulse(3f / MathF.Tau) : 0.22f;
        var innerRimR = new UiRect(r.X + 3f * s, r.Y + 3f * s, r.Width - 6f * s, r.Height - 6f * s);
        var accentCol = status.Phase is ExchangeDealPhase.Completing or ExchangeDealPhase.PartnerAccepted
            ? canvas.Tokens.Good
            : canvas.Tokens.BrassLight;
        canvas.Renderer.Rect(innerRimR, Vector4.Zero, 3f * s, accentCol with { W = rimAlpha }, 1f);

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
    /// Draws a closeable Meitou rust-plate banner for each active incoming faction invitation not dismissed by the player; returns the stack's next
    /// top.
    /// </summary>
    float DrawFactionInvites(KitCanvas canvas, PlayerInterface player, float centerX, float cursorY, float viewportW, float s)
    {
        var snap = player.Session.CurrentSnapshot;
        var viewer = snap.Viewer;
        if (_dismissedInvites.Count > 0) _dismissedInvites.RemoveWhere(k => k.Expires <= snap.Tick);

        int shown = 0;
        for (int i = 0; i < viewer.Invites.Count && shown < 3; i++)
        {
            var invite = viewer.Invites[i];
            if (invite.To != viewer.SeatId || invite.Expires <= snap.Tick) continue;
            if (_dismissedInvites.Contains((invite.From, invite.Expires))) continue;

            cursorY = DrawFactionInviteBanner(canvas, player, snap, invite, shown, centerX, cursorY, viewportW, s);
            shown++;
        }

        return cursorY;
    }

    /// <summary>
    /// Draws a single closeable faction invitation banner with Accept, Decline, and Close buttons.
    /// </summary>
    float DrawFactionInviteBanner(KitCanvas canvas, PlayerInterface player, WorldSnapshot snap, Simulation.Player.ClanInvite invite, int index,
        float centerX, float cursorY, float viewportW, float s)
    {
        float w = MathF.Min(viewportW * 0.78f, 460f * s);
        float h = 46f * s;
        var r = new UiRect(centerX - w * 0.5f, cursorY, w, h);
        canvas.Input.RegisterHitArea(r);

        canvas.Plate(r, 4f, tileOffset: new Vector2(-24f, 18f));
        var innerRimR = new UiRect(r.X + 3f * s, r.Y + 3f * s, r.Width - 6f * s, r.Height - 6f * s);
        canvas.Renderer.Rect(innerRimR, Vector4.Zero, 3f * s, canvas.Tokens.BrassLight with { W = 0.24f }, 1f);

        float padX = 12f * s;
        float gap = 6f * s;
        float closeSz = 24f * s;
        float btnW = 72f * s;
        float btnH = 28f * s;
        var closeR = new UiRect(r.X + r.Width - padX - closeSz, r.Y + (r.Height - closeSz) * 0.5f, closeSz, closeSz);
        var declineR = new UiRect(closeR.X - gap - btnW, r.Y + (r.Height - btnH) * 0.5f, btnW, btnH);
        var acceptR = new UiRect(declineR.X - gap - btnW, r.Y + (r.Height - btnH) * 0.5f, btnW, btnH);

        if (canvas.ForgedButton(KitMotion.Id(0xC4E0u, index), closeR, "x", fontSize: 11f, uppercase: false, tooltip: Loc.Tr("Close")))
            _dismissedInvites.Add((invite.From, invite.Expires));

        if (canvas.ForgedButton(KitMotion.Id(0xC4E8u, index), declineR, Loc.Tr("Decline"), danger: true, fontSize: 11f, uppercase: false))
            player.Say(new ClanDeclineCommand(invite.From) { Tick = player.Session.CommandTick });

        if (canvas.PaperButton(KitMotion.Id(0xC4F0u, index), acceptR, Loc.Tr("Accept"), fontSize: 11f, uppercase: false))
            player.Say(new ClanAcceptCommand(invite.From, ClanSection.CharactersToBring(snap)) { Tick = player.Session.CommandTick });

        float textX = r.X + padX;
        float textMaxW = MathF.Max(40f, acceptR.X - textX - 10f * s);
        float titlePx = 12.5f * s;
        float subPx = 11f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx);
        float subH = canvas.Renderer.LineHeight(subPx);
        float lineGap = 2f * s;
        float blockTop = r.Y + (r.Height - (titleH + lineGap + subH)) * 0.5f;

        string factionName = ResolveInviteFactionName(player, snap, invite.Faction);
        string senderName = ResolveInviteSenderName(snap, invite.From);

        string titleText = canvas.Renderer.FitText(Loc.Tr("Faction invite") + ": " + factionName, textMaxW, titlePx);
        canvas.Renderer.DrawText(titleText, textX, blockTop, titlePx, canvas.Tokens.PaperLight);

        string subText = canvas.Renderer.FitText(Loc.Tr("Invited by {1}", senderName), textMaxW, subPx);
        canvas.Renderer.DrawText(subText, textX, blockTop + titleH + lineGap, subPx, canvas.Tokens.BrassLight);

        return cursorY + h + 8f * s;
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
