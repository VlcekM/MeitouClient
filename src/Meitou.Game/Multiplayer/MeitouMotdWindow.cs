using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Session;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Unified Clans server MOTD and onboarding guide window in the Meitou UI (<see cref="MotdPrompt"/>): a large floating rust plate showing the
/// server's Message of the Day and live Clans rules on the left, and a 16:9 screenshot slide carousel covering headline Clans features on the right.
/// Runs on both Vulkan and Metal through <see cref="KitCanvas"/> and <see cref="Rendering.Ui.UiTextureStore"/>.
/// </summary>
internal sealed class MeitouMotdWindow
{
    #region Constants & state

    /// <summary>
    /// Logical window dimensions (scaled cleanly at any viewport size via <see cref="MeitouDialogWidgets.ComputeScale"/>).
    /// </summary>
    const float LogicalWidth = 1240f, LogicalHeight = 760f;

    /// <summary>
    /// Layout dimensions in logical pixels.
    /// </summary>
    const float HeaderHeight = 44f, FooterHeight = 52f, Pad = 16f, ColumnGap = 18f, LeftWidth = 420f, RulesHeight = 236f, LinkRowHeight = 46f;

    /// <summary>
    /// Right-column section heights in logical pixels (770 wide x 433 tall matches 16:9 screenshots cleanly).
    /// </summary>
    const float SectionHeaderHeight = 20f, ImageHeight = 433f, NavHeight = 34f, SectionGap = 10f;

    /// <summary>
    /// Open/close animation durations (seconds) and vertical open glide distance (logical pixels).
    /// </summary>
    const float OpenDuration = 0.20f, CloseDuration = 0.13f, OpenSlidePx = 22f;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/> (reserved <c>0x8F</c> block).
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8F00u), IdContinue = KitMotion.Id(0x8F01u), IdMotdScroll = KitMotion.Id(0x8F02u),
        IdDescScroll = KitMotion.Id(0x8F03u), IdPrev = KitMotion.Id(0x8F04u), IdNext = KitMotion.Id(0x8F05u),
        IdDiscord = KitMotion.Id(0x8F06u), IdKofi = KitMotion.Id(0x8F07u);

    /// <summary>
    /// Widget id scope for clickable slide indicator pills.
    /// </summary>
    const uint SlideDotScope = 0x8F10u;

    /// <summary>
    /// Open/close animation progress (0..1).
    /// </summary>
    float _openProgress;

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the unified Clans MOTD &amp; guide window while <see cref="MotdPrompt.IsOpen"/> (and during its close fade); returns true when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        bool isOpen = player.UiVisible && player.Motd.IsOpen;
        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? OpenDuration : -CloseDuration);
        if (_openProgress <= 0.001f) return false;

        if (isOpen) ClansGuideSlides.EnsureImages(player.UiTextures);

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth, LogicalHeight);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || player.FaithfulScreens.IsOpen("message");

        DrawPlate(canvas, player, viewportW, viewportH, isOpen, s);

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// Handles keyboard input while the window is open: Left/Right (or A/D) browse slides, Escape or Enter closes the window.
    /// </summary>
    public bool HandleKey(PlayerInterface player, Key key)
    {
        switch (key)
        {
            case Key.Left or Key.A:
                player.Motd.StepSlide(-1);
                return true;
            case Key.Right or Key.D:
                player.Motd.StepSlide(1);
                return true;
            case Key.Escape or Key.Enter:
                player.Motd.Close();
                return true;
            default:
                return false;
        }
    }

    #endregion

    #region Plate & footer

    /// <summary>
    /// Draws the backdrop, sliding rust plate, header, two-column body, and footer.
    /// </summary>
    void DrawPlate(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, bool isOpen, float s)
    {
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.55f * ease);

        float winW = MathF.Round(LogicalWidth * s);
        float winH = MathF.Round(LogicalHeight * s);
        float winY = MathF.Round((viewportH - winH) * 0.5f + (1f - ease) * OpenSlidePx * s);
        var winR = new UiRect(MathF.Round((viewportW - winW) * 0.5f), winY, winW, winH);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);
        if (MeitouDialogWidgets.DrawDialogHeader(canvas, IdClose, Loc.Tr("Message of the day"), winR, HeaderHeight, Pad, s))
            player.Motd.Close();

        var bodyR = BodyRect(winR, s);
        float leftW = MathF.Round(LeftWidth * s);
        float gap = MathF.Round(ColumnGap * s);
        DrawMotdColumn(canvas, player, new UiRect(bodyR.X, bodyR.Y, leftW, bodyR.Height), s);
        DrawGuideColumn(canvas, player, new UiRect(bodyR.X + leftW + gap, bodyR.Y, bodyR.Width - leftW - gap, bodyR.Height), s);

        DrawFooter(canvas, player, winR, s);
        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// Computes the body area between the header and footer inside the window padding.
    /// </summary>
    static UiRect BodyRect(UiRect winR, float s)
    {
        float top = winR.Y + (HeaderHeight + 12f) * s;
        float bottom = winR.Y + winR.Height - (FooterHeight + 12f) * s;
        return new UiRect(winR.X + Pad * s, top, winR.Width - Pad * 2f * s, MathF.Max(100f, bottom - top));
    }

    /// <summary>
    /// Draws the footer rule, keyboard navigation hint on the left, and the parchment Continue button on the right.
    /// </summary>
    static void DrawFooter(KitCanvas canvas, PlayerInterface player, UiRect winR, float s)
    {
        float footH = FooterHeight * s;
        float footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 34f * s;
        float btnW = 152f * s;
        var btnR = new UiRect(winR.X + winR.Width - Pad * s - btnW, footY + (footH - btnH) * 0.5f, btnW, btnH);
        if (DrawContinueButton(canvas, btnR, s)) player.Motd.Close();

        string hint = Loc.Tr("Use Left / Right arrow keys to browse slides. Type /motd in chat to reopen.");
        float hintPx = 11.5f * s;
        float hintY = footY + (footH - canvas.Renderer.LineHeight(hintPx)) * 0.5f;
        float maxHintW = btnR.X - winR.X - Pad * 2f * s;
        string fitted = canvas.Renderer.FitText(hint, MathF.Max(40f, maxHintW), hintPx);
        canvas.Renderer.DrawText(fitted, winR.X + Pad * s, hintY, hintPx, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// Draws the primary parchment Continue button; returns true on click.
    /// </summary>
    static bool DrawContinueButton(KitCanvas canvas, UiRect btnR, float s)
    {
        var (hov, pressed, clicked, _, _) = canvas.Input.Interact(IdContinue, btnR, focusable: true);
        var drawR = pressed ? btnR with { Y = btnR.Y + 1f } : btnR;
        canvas.PaperCard(drawR, 4f, brightness: pressed ? 0.94f : hov ? 1.08f : 1.00f, dropShadow: false);
        canvas.DrawCenteredText(Loc.Tr("Continue"), drawR, 13f * s, canvas.Tokens.Secondary, 0.7f * s, uppercase: true);
        return clicked;
    }

    #endregion

    #region Left column (MOTD & rules)

    /// <summary>
    /// Draws the left column: scrollable server MOTD, optional Discord/Ko-fi community buttons, and a compact summary of the server's active Clans rules.
    /// </summary>
    static void DrawMotdColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        string discordUrl = player.Motd.DiscordUrl;
        string kofiUrl = player.Motd.KofiUrl;
        bool hasLinks = discordUrl.Length > 0 || kofiUrl.Length > 0;

        float rulesH = RulesHeight * s;
        float gap = SectionGap * s;
        float linksH = hasLinks ? LinkRowHeight * s : 0f;
        float linksReserve = hasLinks ? linksH + gap : 0f;
        float motdH = MathF.Max(100f, r.Height - rulesH - gap - linksReserve);

        DrawMotdBox(canvas, player.Motd.MotdText, new UiRect(r.X, r.Y, r.Width, motdH), s);

        float nextY = r.Y + motdH + gap;
        if (hasLinks)
        {
            DrawCommunityLinks(canvas, discordUrl, kofiUrl, new UiRect(r.X, nextY, r.Width, linksH), s);
            nextY += linksH + gap;
        }

        DrawServerRules(canvas, player, new UiRect(r.X, nextY, r.Width, rulesH), s);
    }

    /// <summary>
    /// Draws optional Discord and Ko-fi forged link buttons side by side (or full width when only one is configured).
    /// </summary>
    static void DrawCommunityLinks(KitCanvas canvas, string discordUrl, string kofiUrl, UiRect r, float s)
    {
        bool hasDiscord = discordUrl.Length > 0;
        bool hasKofi = kofiUrl.Length > 0;
        if (hasDiscord && hasKofi)
        {
            float gap = 8f * s;
            float halfW = MathF.Floor((r.Width - gap) * 0.5f);
            DrawLinkButton(canvas, IdDiscord, new UiRect(r.X, r.Y, halfW, r.Height), MotdPrompt.DiscordLabel, discordUrl, isKofi: false, s);
            DrawLinkButton(canvas, IdKofi, new UiRect(r.X + halfW + gap, r.Y, r.Width - halfW - gap, r.Height), MotdPrompt.KofiLabel, kofiUrl, isKofi: true, s);
            return;
        }

        if (hasDiscord) DrawLinkButton(canvas, IdDiscord, r, MotdPrompt.DiscordLabel, discordUrl, isKofi: false, s);
        else if (hasKofi) DrawLinkButton(canvas, IdKofi, r, MotdPrompt.KofiLabel, kofiUrl, isKofi: true, s);
    }

    /// <summary>
    /// Draws one forged community link button with a vector emblem badge, brand title, shortened URL subtitle, and full-URL tooltip.
    /// </summary>
    static void DrawLinkButton(KitCanvas canvas, ulong id, UiRect r, string title, string url, bool isKofi, float s)
    {
        var (clicked, hovered, _, drawR, _) = canvas.ForgedButtonFrame(id, r, tooltip: url);

        float padX = 9f * s;
        float badgeSize = 26f * s;
        var badgeR = new UiRect(drawR.X + padX, drawR.Y + (drawR.Height - badgeSize) * 0.5f, badgeSize, badgeSize);
        if (isKofi) DrawKofiBadge(canvas, badgeR, hovered, s);
        else DrawDiscordBadge(canvas, badgeR, hovered, s);

        float textX = badgeR.X + badgeR.Width + 9f * s;
        float textW = MathF.Max(20f, drawR.X + drawR.Width - textX - padX);
        float titlePx = 12.5f * s;
        float urlPx = 10.5f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx);
        float urlH = canvas.Renderer.LineHeight(urlPx);
        float totalH = titleH + urlH + 1f * s;
        float textY = drawR.Y + (drawR.Height - totalH) * 0.5f;

        var titleCol = hovered ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        var urlCol = hovered ? canvas.Tokens.BrassLight : canvas.Tokens.GreyedBright;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(title, textW, titlePx), textX, textY, titlePx, titleCol);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(MotdLinks.DisplayLabel(url), textW, urlPx), textX, textY + titleH + 1f * s, urlPx, urlCol);

        if (clicked) BrowserLink.Open(url);
    }

    /// <summary>
    /// Draws a rounded indigo badge with a crisp vector Discord silhouette.
    /// </summary>
    static void DrawDiscordBadge(KitCanvas canvas, UiRect r, bool hovered, float s)
    {
        var fill = UiTokens.Rgba(88, 101, 242, hovered ? 0.36f : 0.24f);
        var rim = UiTokens.Rgba(124, 138, 255, hovered ? 0.72f : 0.44f);
        var ink = hovered ? UiTokens.Rgba(242, 244, 255, 1f) : UiTokens.Rgba(220, 224, 252, 0.96f);
        var eye = UiTokens.Rgba(28, 30, 56, 0.95f);
        canvas.Renderer.Rect(r, fill, 4f * s, rim, 1f * s);

        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        float bodyW = r.Width * 0.62f;
        float bodyH = r.Height * 0.42f;
        var bodyR = new UiRect(cx - bodyW * 0.5f, cy - bodyH * 0.54f, bodyW, bodyH);
        canvas.Renderer.Rect(bodyR, ink, 4.5f * s);

        // Lower rounded ears/legs of the Discord mark.
        float legW = bodyW * 0.28f;
        float legH = r.Height * 0.14f;
        canvas.Renderer.Rect(new UiRect(bodyR.X + 0.5f * s, bodyR.Y + bodyR.Height - legH * 0.4f, legW, legH), ink, 2f * s);
        canvas.Renderer.Rect(new UiRect(bodyR.X + bodyR.Width - legW - 0.5f * s, bodyR.Y + bodyR.Height - legH * 0.4f, legW, legH), ink, 2f * s);

        // Two circular eyes.
        float eyeSize = MathF.Max(2.2f * s, r.Width * 0.13f);
        float eyeY = bodyR.Y + (bodyR.Height - eyeSize) * 0.52f;
        float eyeDx = bodyW * 0.21f;
        canvas.Renderer.Rect(new UiRect(cx - eyeDx - eyeSize * 0.5f, eyeY, eyeSize, eyeSize), eye, eyeSize * 0.5f);
        canvas.Renderer.Rect(new UiRect(cx + eyeDx - eyeSize * 0.5f, eyeY, eyeSize, eyeSize), eye, eyeSize * 0.5f);
    }

    /// <summary>
    /// Draws a rounded coral badge with a crisp vector Ko-fi coffee mug and heart emblem.
    /// </summary>
    static void DrawKofiBadge(KitCanvas canvas, UiRect r, bool hovered, float s)
    {
        var fill = UiTokens.Rgba(235, 88, 84, hovered ? 0.36f : 0.24f);
        var rim = UiTokens.Rgba(255, 122, 116, hovered ? 0.72f : 0.44f);
        var cup = hovered ? UiTokens.Rgba(252, 248, 240, 1f) : UiTokens.Rgba(238, 232, 220, 0.96f);
        var heart = UiTokens.Rgba(255, 94, 91, 1f);
        canvas.Renderer.Rect(r, fill, 4f * s, rim, 1f * s);

        float cupW = r.Width * 0.48f;
        float cupH = r.Height * 0.44f;
        float cupX = r.X + r.Width * 0.20f;
        float cupY = r.Y + r.Height * 0.30f;
        var cupR = new UiRect(cupX, cupY, cupW, cupH);
        canvas.Renderer.Rect(cupR, cup, 2.8f * s);

        // Mug handle on the right.
        float handleW = r.Width * 0.17f;
        float handleH = cupH * 0.58f;
        var handleR = new UiRect(cupR.X + cupR.Width - 1.5f * s, cupR.Y + cupH * 0.16f, handleW, handleH);
        canvas.Renderer.Rect(handleR, Vector4.Zero, handleH * 0.42f, cup, MathF.Max(1.3f, 1.6f * s));

        // Red heart centered on the cup.
        float hx = cupR.X + cupR.Width * 0.5f;
        float hy = cupR.Y + cupR.Height * 0.52f;
        float lobe = MathF.Max(2f * s, cupW * 0.22f);
        canvas.Renderer.Rect(new UiRect(hx - lobe * 0.95f, hy - lobe * 0.65f, lobe, lobe), heart, lobe * 0.5f);
        canvas.Renderer.Rect(new UiRect(hx - lobe * 0.05f, hy - lobe * 0.65f, lobe, lobe), heart, lobe * 0.5f);
        canvas.Renderer.Triangle(
            new Vector2(hx - lobe * 0.9f, hy - lobe * 0.05f),
            new Vector2(hx + lobe * 0.9f, hy - lobe * 0.05f),
            new Vector2(hx, hy + lobe * 0.85f),
            heart);
    }

    /// <summary>
    /// Draws the scrollable MOTD well (or default Clans welcome note when the server has no custom MOTD).
    /// </summary>
    static void DrawMotdBox(KitCanvas canvas, string motdText, UiRect r, float s)
    {
        var wellR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Server message"), r, s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        bool hasMotd = motdText.Length > 0;
        string body = hasMotd ? motdText : MotdPrompt.DefaultClansWelcome();
        var colour = hasMotd ? canvas.Tokens.Main : canvas.Tokens.GreyedBright;
        DrawScrollableText(canvas, IdMotdScroll, body, wellR, 14f * s, colour, s);
    }

    /// <summary>
    /// Draws the active server rules card at the bottom of the left column.
    /// </summary>
    static void DrawServerRules(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var wellR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Server rules"), r, s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        var snap = player.HostMenu.Connection?.Latest?.Current ?? player.Session.CurrentSnapshot;
        var rules = snap.Rules;
        int cap = rules.CharactersPerPlayer > 0 ? rules.CharactersPerPlayer : ServerScaling.DefaultCharactersPerPlayer;

        var rows = new List<(string Label, string Value, Vector4 Tone)>(10)
        {
            (Loc.Tr("Character limit"), Loc.Tr("{1} per player", cap), canvas.Tokens.PaperLight),
            (Loc.Tr("War rules"), rules.MutualWar ? Loc.Tr("Mutual war") : Loc.Tr("Open war"),
                rules.MutualWar ? canvas.Tokens.Good : canvas.Tokens.BrassLight),
            (Loc.Tr("PvP zone"), rules.PvpZone.Length > 0 ? rules.PvpZone : Loc.Tr("Disabled"),
                rules.PvpZone.Length > 0 ? canvas.Tokens.BadBright : canvas.Tokens.GreyedBright),
            (Loc.Tr("Renting"), rules.Landlords ? Loc.Tr("Enabled") : Loc.Tr("Disabled"),
                rules.Landlords ? canvas.Tokens.Good : canvas.Tokens.GreyedBright),
            (Loc.Tr("Player shops"), !snap.Viewer.NoPlayerShops ? Loc.Tr("Enabled") : Loc.Tr("Disabled"),
                !snap.Viewer.NoPlayerShops ? canvas.Tokens.Good : canvas.Tokens.GreyedBright),
            (Loc.Tr("Voice"), rules.VoiceChat ? Loc.Tr("Enabled") : Loc.Tr("Disabled"),
                rules.VoiceChat ? canvas.Tokens.Good : canvas.Tokens.GreyedBright),
            (Loc.Tr("Camera leash"), rules.ForceCameraLeash ? Loc.Tr("Enabled") : Loc.Tr("Disabled"),
                rules.ForceCameraLeash ? canvas.Tokens.BrassLight : canvas.Tokens.Good),
        };
        if (rules.TownPropertyUpkeepPercent > 0)
            rows.Add((Loc.Tr("Property upkeep"), Loc.Tr("{1,num}% / day", rules.TownPropertyUpkeepPercent), canvas.Tokens.BrassLight));
        if (rules.OutpostUpkeep is { } outpostPrices)
            rows.Add((Loc.Tr("Outpost upkeep"),
                Loc.Tr("{1,num}/{2,num}/{3,num}/{4,num}", outpostPrices.Tier0, outpostPrices.Tier1, outpostPrices.Tier2, outpostPrices.Tier3),
                canvas.Tokens.BrassLight));
        if (rules.LearnInPlace)
            rows.Add((Loc.Tr("Learn in place"), Loc.Tr("Enabled"), canvas.Tokens.Good));
        if (rules.NoRoadBuilding)
            rows.Add((Loc.Tr("Road building"), Loc.Tr("Disabled"), canvas.Tokens.BadBright));

        DrawRuleRows(canvas, wellR, rows, s);
    }

    /// <summary>
    /// Lays out key/value server rule rows inside <paramref name="wellR"/>.
    /// </summary>
    static void DrawRuleRows(KitCanvas canvas, UiRect wellR, List<(string Label, string Value, Vector4 Tone)> rows, float s)
    {
        float padX = 12f * s, padY = 8f * s;
        float innerW = MathF.Max(40f, wellR.Width - padX * 2f);
        float rowH = MathF.Min(24f * s, (wellR.Height - padY * 2f) / Math.Max(1, rows.Count));
        float px = 12.5f * s;
        float textOffsetY = (rowH - canvas.Renderer.LineHeight(px)) * 0.5f;

        for (int i = 0; i < rows.Count; i++)
        {
            float y = wellR.Y + padY + i * rowH;
            var (label, value, tone) = rows[i];
            canvas.Renderer.DrawText(label, wellR.X + padX, y + textOffsetY, px, canvas.Tokens.GreyedBright);

            string fittedVal = canvas.Renderer.FitText(value, innerW * 0.56f, px);
            float valW = canvas.Renderer.MeasureText(fittedVal, px);
            canvas.Renderer.DrawText(fittedVal, wellR.X + wellR.Width - padX - valW, y + textOffsetY, px, tone);
        }
    }

    #endregion

    #region Right column (Clans guide carousel)

    /// <summary>
    /// Draws the right column: guide header with step counter, 16:9 screenshot frame, title/description well, and Previous/Dots/Next controls.
    /// </summary>
    static void DrawGuideColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var motd = player.Motd;
        var slides = motd.Slides;
        if (slides.Count == 0) return;

        int index = Math.Clamp(motd.SlideIndex, 0, slides.Count - 1);
        var slide = slides[index];

        float headH = SectionHeaderHeight * s;
        DrawGuideHeader(canvas, new UiRect(r.X, r.Y, r.Width, headH), index, slides.Count, s);

        float y = r.Y + headH + 4f * s;
        float gap = SectionGap * s;
        float navH = NavHeight * s;
        float maxImgH = MathF.Min(ImageHeight * s, r.Width * (9f / 16f));
        float imgH = MathF.Max(140f * s, MathF.Min(maxImgH, r.Height - headH - navH - gap * 2f - 110f * s));

        DrawScreenshotFrame(canvas, player, slide, new UiRect(r.X, y, r.Width, imgH), s);
        y += imgH + gap;

        float descH = MathF.Max(70f * s, r.Y + r.Height - y - navH - gap);
        DrawSlideDescription(canvas, slide, new UiRect(r.X, y, r.Width, descH), s);

        var navR = new UiRect(r.X, r.Y + r.Height - navH, r.Width, navH);
        DrawSlideNav(canvas, motd, slides, index, navR, s);
    }

    /// <summary>
    /// Draws the right-column heading (<c>CLANS GUIDE</c>) and step counter (<c>1 / 5</c>).
    /// </summary>
    static void DrawGuideHeader(KitCanvas canvas, UiRect r, int index, int total, float s)
    {
        float px = 11f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(Loc.Tr("Clans guide"), r.X + 1f * s, ty, px, canvas.Tokens.BrassLight, 0.8f * s, uppercase: true);

        string counter = Loc.Tr("{1} / {2}", index + 1, total);
        float cw = canvas.Renderer.MeasureText(counter, px);
        canvas.Renderer.DrawText(counter, r.X + r.Width - cw - 2f * s, ty, px, canvas.Tokens.PaperLight);
    }

    /// <summary>
    /// Draws the active slide's embedded screenshot aspect-fitted inside a dark rimmed frame.
    /// </summary>
    static void DrawScreenshotFrame(KitCanvas canvas, PlayerInterface player, ClansGuideSlides.Slide slide, UiRect r, float s)
    {
        canvas.Renderer.Rect(r, UiTokens.Rgba(10, 8, 7, 0.94f), 5f * s, canvas.Tokens.PlateRim, 1.2f * s);

        if (ClansGuideSlides.TextureOf(player.UiTextures, slide.TextureKey) is { Width: > 0, Height: > 0 } tex)
        {
            var inner = new UiRect(r.X + 2f * s, r.Y + 2f * s, r.Width - 4f * s, r.Height - 4f * s);
            float scale = MathF.Min(inner.Width / tex.Width, inner.Height / tex.Height);
            float dw = tex.Width * scale;
            float dh = tex.Height * scale;
            var dst = new UiRect(inner.X + (inner.Width - dw) * 0.5f, inner.Y + (inner.Height - dh) * 0.5f, dw, dh);
            canvas.Renderer.Texture(tex.Sampled, dst, new Vector4(0f, 0f, 1f, 1f), Vector4.One, radius: 3f * s);
            return;
        }

        canvas.DrawCenteredText(slide.Title, r, 14f * s, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// Draws the slide title and wrapped scrollable description below the screenshot.
    /// </summary>
    static void DrawSlideDescription(KitCanvas canvas, ClansGuideSlides.Slide slide, UiRect r, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, r, 4f);

        float padX = 14f * s, padY = 10f * s;
        float titlePx = 15.5f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx);
        string title = canvas.Renderer.FitText(slide.Title, MathF.Max(40f, r.Width - padX * 2f), titlePx);
        canvas.Renderer.DrawText(title, r.X + padX, r.Y + padY, titlePx, canvas.Tokens.PaperLight);

        float descTop = r.Y + padY + titleH + 6f * s;
        var descR = new UiRect(r.X, descTop, r.Width, MathF.Max(24f, r.Y + r.Height - descTop));
        DrawScrollableText(canvas, IdDescScroll, slide.Description, descR, 13.5f * s, canvas.Tokens.Main, s, padY: 2f);
    }

    /// <summary>
    /// Draws Previous, centered slide indicator pills, and Next navigation controls.
    /// </summary>
    static void DrawSlideNav(KitCanvas canvas, MotdPrompt motd, IReadOnlyList<ClansGuideSlides.Slide> slides, int index, UiRect r, float s)
    {
        float btnW = 132f * s;
        var prevR = new UiRect(r.X, r.Y, btnW, r.Height);
        var nextR = new UiRect(r.X + r.Width - btnW, r.Y, btnW, r.Height);

        if (canvas.ForgedButton(IdPrev, prevR, Loc.Tr("Previous"), disabled: index <= 0, fontSize: 12f))
            motd.StepSlide(-1);
        if (canvas.ForgedButton(IdNext, nextR, Loc.Tr("Next"), disabled: index + 1 >= slides.Count, fontSize: 12f))
            motd.StepSlide(1);

        DrawSlideDots(canvas, motd, slides, index, prevR.X + prevR.Width + 12f * s, nextR.X - 12f * s, r.Y, r.Height, s);
    }

    /// <summary>
    /// Draws clickable slide pills centred between Previous and Next, highlighting the active slide with fill, rim, and bright text.
    /// </summary>
    static void DrawSlideDots(KitCanvas canvas, MotdPrompt motd, IReadOnlyList<ClansGuideSlides.Slide> slides, int index,
        float left, float right, float y, float height, float s)
    {
        int count = slides.Count;
        float avail = MathF.Max(40f * s, right - left);
        float gap = MathF.Min(8f * s, MathF.Max(3f * s, avail * 0.012f));
        float dotW = MathF.Min(30f * s, MathF.Max(18f * s, (avail - Math.Max(0, count - 1) * gap) / Math.Max(1, count)));
        float dotH = 24f * s;
        float totalW = count * dotW + Math.Max(0, count - 1) * gap;
        float startX = left + MathF.Max(0f, (right - left - totalW) * 0.5f);
        float dotY = y + (height - dotH) * 0.5f;

        for (int i = 0; i < count; i++)
        {
            var dotR = new UiRect(startX + i * (dotW + gap), dotY, dotW, dotH);
            bool active = i == index;
            var (hov, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(SlideDotScope, i), dotR, slides[i].Title, focusable: true);

            var fill = active ? UiTokens.Rgba(112, 92, 66, 0.55f) : hov ? UiTokens.Rgba(52, 44, 36, 0.85f) : UiTokens.Rgba(20, 17, 14, 0.85f);
            var rim = active ? canvas.Tokens.BrassLight : hov ? canvas.Tokens.PlateRim : canvas.Tokens.PlateRimSoft;
            var ink = active ? canvas.Tokens.PaperLight : hov ? canvas.Tokens.Main : canvas.Tokens.GreyedBright;
            canvas.Renderer.Rect(dotR, fill, 4f * s, rim, active ? 1.4f * s : 1f * s);
            canvas.DrawCenteredText((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), dotR, 11.5f * s, ink);

            if (clicked) motd.SelectSlide(i);
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Draws wrapped, scrollable body text inside <paramref name="wellR"/> with a scrollbar when it overflows.
    /// </summary>
    static void DrawScrollableText(KitCanvas canvas, ulong scrollId, string text, UiRect wellR, float px, Vector4 colour, float s,
        float padY = 10f)
    {
        float padX = 14f * s;
        float py = padY * s;
        var innerR = new UiRect(wellR.X + padX, wellR.Y + py, MathF.Max(20f, wellR.Width - padX * 2f - 8f * s),
            MathF.Max(20f, wellR.Height - py * 2f));
        var lines = canvas.Renderer.WrapText(text, innerR.Width, px);
        float lineStep = canvas.Renderer.LineHeight(px) + 3f * s;
        float contentH = lines.Count * lineStep;
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = innerR.Y - scroll + i * lineStep;
            if (ly + lineStep >= innerR.Y && ly <= innerR.Y + innerR.Height && lines[i].Length > 0)
                canvas.Renderer.DrawText(lines[i], innerR.X, ly, px, colour);
        }

        canvas.Renderer.PopClip();
        if (contentH > innerR.Height + 1f)
            canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 4f);
    }

    #endregion
}
