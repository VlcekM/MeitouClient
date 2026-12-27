using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI Escape Pause Menu (<c>"menu"</c>) and gameplay <c>PAUSED</c> top banner: weathered dark rust plates matching the Meitou HUD
/// and title theme while preserving Kenshi's iconic big western stamp font, or the game's own for the language, for <c>PAUSED</c>.
/// </summary>
internal sealed class MeitouPauseMenu
{
    #region Constants & Fields

    /// <summary>
    /// Logical dimensions of the Escape pause menu plate.
    /// </summary>
    const float MenuWidth = 316f, BannerHeight = 76f, ResumeHeight = 42f, ButtonHeight = 35f, ButtonGap = 6f, Pad = 14f;

    /// <summary>
    /// Logical dimensions of the top-center gameplay <c>PAUSED</c> banner.
    /// </summary>
    const float TopBannerWidth = 256f, TopBannerHeight = 64f;

    /// <summary>
    /// Menu buttons below the primary parchment <c>RESUME</c> card (matching <c>TitleMenu.MenuCaptions</c>).
    /// </summary>
    static readonly (string Widget, string Label, bool Danger, bool DividerBefore)[] Items =
    [
        ("SaveGameButton", "Save game", false, false),
        ("LoadGameButton", "Load game", false, false),
        ("ReplaysButton", "Replays", false, false),
        ("NewGameButton", "New game", false, false),
        ("OptionsButton", "Options", false, false),
        ("ExitGameButton", "Exit", true, true),
    ];

    /// <summary>
    /// The server menu buttons open the host menu or players window and trigger character unstuck.
    /// </summary>
    static readonly (string Widget, string Label, bool Danger, bool DividerBefore)[] ServerItems =
    [
        .. Items[..3],
        (Multiplayer.MultiplayerLayouts.MenuButton, "", false, false),
        (Multiplayer.MultiplayerLayouts.UnstuckButton, "Unstuck", false, false),
        (Multiplayer.TicketWindow.Button, "", false, false),
        .. Items[3..],
    ];

    /// <summary>
    /// Clan players can restart even with no living characters.
    /// </summary>
    static readonly (string Widget, string Label, bool Danger, bool DividerBefore)[] RestartItems =
        [.. ServerItems[..7], ("RestartButton", "Restart", true, false), .. ServerItems[7..]];

    /// <summary>
    /// Current open/close animation progress (<c>0..1</c>) for the Escape menu.
    /// </summary>
    float _openProgress;

    /// <summary>
    /// Live screen-space bounding rectangle of the gameplay <c>PAUSED</c> banner.
    /// </summary>
    public UiRect LastBannerBounds { get; private set; }

    #endregion

    #region Top Gameplay Paused Banner

    /// <summary>
    /// Draws the Meitou-themed gameplay <c>PAUSED</c> rust plate with Kenshi's big western stamp font at <paramref name="placement"/>
    /// when the simulation is paused and no full-screen menu/dialog covers it (or always as a preview when <paramref name="editPreview"/> is true);
    /// returns <see langword="true"/> when drawn.
    /// </summary>
    public bool DrawPausedBanner(KitCanvas canvas, PlayerInterface player, HudDockPlacement placement,
        float viewportW, float viewportH, float baseScale, bool editPreview = false)
    {
        var bannerR = placement.ResolveRect(viewportW, viewportH, TopBannerWidth, TopBannerHeight, baseScale);
        if (!placement.Visible)
        {
            LastBannerBounds = editPreview ? bannerR : default;
            return false;
        }

        if (!editPreview)
        {
            bool paused = player.Session.Simulation.Speed == 0 || player.Session.Simulation.LoadingHold;
            bool hidden = !paused
                || !player.UiVisible
                || player.TitleOpen
                || player.CharacterEditor.EditorOpen
                || player.DialogueWindow.ConversationShown
                || player.HideHudForSettings
                || player.FaithfulScreens.IsOpen("menu")
                || player.FaithfulScreens.IsOpen("overview")
                || player.FaithfulScreens.IsOpen("stats")
                || player.FaithfulScreens.IsOpen("prospect")
                || player.FaithfulScreens.IsOpen(ExchangeWindow.ScreenId)
                || player.FaithfulScreens.IsOpen(DismantleStashWindow.ScreenId)
                || player.NativeFrontendDialogActive;
            if (hidden)
            {
                LastBannerBounds = default;
                return false;
            }
        }

        float prevScale = canvas.Scale;
        float s = baseScale * placement.Scale;
        canvas.Scale = s;

        canvas.Plate(bannerR, 6f, tileOffset: new Vector2(-60f, -20f));
        var innerRimR = new UiRect(bannerR.X + 3f * s, bannerR.Y + 3f * s,
            bannerR.Width - 6f * s, bannerR.Height - 6f * s);
        canvas.Renderer.Rect(innerRimR, Vector4.Zero, 4f * s, canvas.Tokens.BrassLight with { W = 0.24f }, 1f);

        canvas.Renderer.DrawBannerText(Loc.Tr("PAUSED"), bannerR, 52f * s, canvas.Tokens.PaperLight, letterSpacing: 2.5f * s);
        var bounds = bannerR;
        if (!editPreview && ClockVotes.PausedBy(player.Session.CurrentSnapshot.Clock) is { } pausedBy)
        {
            var lineR = DrawPausedBy(canvas, bannerR, pausedBy, s);
            float x0 = MathF.Min(bounds.X, lineR.X);
            float y0 = MathF.Min(bounds.Y, lineR.Y);
            float x1 = MathF.Max(bounds.X + bounds.Width, lineR.X + lineR.Width);
            float y1 = MathF.Max(bounds.Y + bounds.Height, lineR.Y + lineR.Height);
            bounds = new UiRect(x0, y0, x1 - x0, y1 - y0);
        }

        LastBannerBounds = bounds;
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// The small plate under the banner <paramref name="bannerR"/> naming the players of a shared game who hold the pause
    /// (<see cref="ClockVotes.PausedBy"/>), as wide as its line needs and centred on the banner.
    /// </summary>
    static UiRect DrawPausedBy(KitCanvas canvas, UiRect bannerR, string line, float s)
    {
        float textSize = 13f * s;
        float width = MathF.Max(bannerR.Width * 0.6f, canvas.Renderer.MeasureText(line, textSize) + 24f * s);
        float height = 22f * s;
        var lineR = new UiRect(bannerR.X + (bannerR.Width - width) * 0.5f, bannerR.Y + bannerR.Height + 3f * s, width, height);

        canvas.Plate(lineR, 4f);
        canvas.DrawCenteredText(line, lineR, textSize, canvas.Tokens.PaperLight);
        return lineR;
    }

    #endregion

    #region Escape Pause Menu

    /// <summary>
    /// Draws the centered Meitou Escape Pause Menu when <c>"menu"</c> is open (and not covered by a child Save/Load/New Game dialog);
    /// returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale)
    {
        bool childDialogOpen = player.FaithfulScreens.IsOpen("new-game")
            || player.FaithfulScreens.IsOpen("load")
            || player.FaithfulScreens.IsOpen("import")
            || player.FaithfulScreens.IsOpen("save");
        bool isOpen = player.UiVisible && !player.TitleOpen && !player.HideHudForSettings
            && player.FaithfulScreens.IsOpen("menu") && !childDialogOpen;

        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? 0.14f : -0.10f);
        if (_openProgress <= 0.001f) return false;

        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float height = player.Frontend.CanRestart ? 495f : player.HostMenu.Offered ? 450f : 410f;
        float s = HudComposer.WindowScale(baseScale, MathF.Min((viewportW - 32f) / MenuWidth, (viewportH - 32f) / height), 0.65f);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || player.FaithfulScreens.IsOpen("message");

        canvas.Renderer.PushOpacity(ease);

        // Subtle vignette scrim dimming the paused world behind the menu.
        canvas.Renderer.Rect(new UiRect(0f, 0f, viewportW, viewportH), UiTokens.Rgba(8, 6, 5, 0.56f));

        float w = MenuWidth * s;
        float pad = Pad * s;
        float bannerH = BannerHeight * s;
        float resumeH = ResumeHeight * s;
        float btnH = ButtonHeight * s;
        float gap = ButtonGap * s;
        float dividerSpace = 12f * s;
        var items = ShownItems(player);
        int count = items.Length;
        float totalH = pad + bannerH + 10f * s + resumeH + 10f * s
            + count * btnH + (count - 1) * gap + dividerSpace + pad;

        float slideY = (1f - ease) * 12f * s;
        var winR = new UiRect(MathF.Round((viewportW - w) * 0.5f), MathF.Round((viewportH - totalH) * 0.48f + slideY), w, totalH);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-90f, -45f));

        // Top recessed western-stamp PAUSED banner inside the unified plate.
        float innerW = w - pad * 2f;
        var stampR = new UiRect(winR.X + pad, winR.Y + pad, innerW, bannerH);
        MeitouPanelHelpers.DrawWarmWell(canvas, stampR, 4f);
        canvas.Renderer.DrawBannerText(Loc.Tr("PAUSED"), stampR, 58f * s, canvas.Tokens.PaperLight, letterSpacing: 3f * s);

        float y = stampR.Y + stampR.Height + 10f * s;

        // Primary worn-parchment RESUME button with subtle [ESC] key chip.
        var resumeR = new UiRect(winR.X + pad, y, innerW, resumeH);
        if (DrawResumeCard(canvas, resumeR, s))
            Trigger(player, "ResumeButton");
        y += resumeH + 10f * s;

        // Forged menu buttons below.
        for (int i = 0; i < items.Length; i++)
        {
            var (widget, label, danger, dividerBefore) = items[i];
            if (widget == Multiplayer.MultiplayerLayouts.MenuButton) label = player.HostMenu.MenuCaption;
            if (widget == Multiplayer.TicketWindow.Button) label = player.Tickets.Caption;

            if (dividerBefore)
            {
                canvas.Rule(winR.X + pad, y + 3f * s, innerW, soft: false);
                y += dividerSpace;
            }

            var btnR = new UiRect(winR.X + pad, y, innerW, btnH);
            if (canvas.ForgedButton(KitMotion.Id(0x7B10u, i), btnR, Loc.Tr(label), danger: danger, fontSize: 13f))
                Trigger(player, widget);

            y += btnH + gap;
        }

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// The menu's buttons for <paramref name="player"/>: Save, Load and New game only where the game is the player's own, not a multiplayer one.
    /// </summary>
    static (string Widget, string Label, bool Danger, bool DividerBefore)[] ShownItems(PlayerInterface player)
    {
        var items = player.Frontend.CanRestart ? RestartItems
            : player.HostMenu.Offered ? ServerItems
            : Items;
        if (player.HostMenu.Offered && !player.Tickets.Offered)
            items = [.. items.Where(item => item.Widget != Multiplayer.TicketWindow.Button)];
        if (player.Frontend.CanUseLocalSaves()) return items;

        return [.. items.Where(item => item.Widget is not ("SaveGameButton" or "LoadGameButton" or "NewGameButton"))];
    }

    /// <summary>
    /// Draws the primary worn-parchment <c>RESUME</c> action button with an <c>ESC</c> hint chip on the right.
    /// </summary>
    static bool DrawResumeCard(KitCanvas canvas, UiRect r, float s)
    {
        var (hov, pressed, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(0x7B00u), r, focusable: true);
        var drawR = pressed ? r with { Y = r.Y + 1f } : r;
        float bright = pressed ? 0.94f : hov ? 1.09f : 1.00f;
        canvas.PaperCard(drawR, 4f, brightness: bright, dropShadow: false);

        float chipW = 36f * s, chipH = 19f * s;
        var chipR = new UiRect(drawR.X + drawR.Width - chipW - 9f * s, drawR.Y + (drawR.Height - chipH) * 0.5f, chipW, chipH);
        canvas.Renderer.Rect(chipR, canvas.Tokens.Secondary with { W = 0.14f }, 3f * s, canvas.Tokens.Secondary with { W = 0.42f }, 1f);
        canvas.DrawCenteredText("ESC", chipR, 9.5f * s, canvas.Tokens.Secondary, 0.5f * s);

        canvas.DrawCenteredText(Loc.Tr("Resume"), drawR, 14.5f * s, canvas.Tokens.Secondary, 1.0f * s, uppercase: true);
        return clicked;
    }

    /// <summary>
    /// Dispatches a pause menu button click through the existing frontend action pipeline (preserving sounds, dialogs, and exit confirmation).
    /// </summary>
    static void Trigger(PlayerInterface player, string widget)
    {
        var e = new MyGuiEvent("menu", widget, widget);
        player.InterfaceSounds.SoundForScreen(e);
        player.Frontend.HandleFrontendAction(e);
    }

    #endregion
}
