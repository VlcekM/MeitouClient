using System.Diagnostics;
using System.Numerics;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Modding;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Orchestrates the native Meitou HUD in <see cref="UiMode.Meitou"/>: owns <see cref="MeitouUiRenderer"/>, <see cref="UiThemeCatalog"/>,
/// <see cref="KitMotion"/>, <see cref="KitInput"/>, <see cref="KitCanvas"/>, all built-in v12 docks, <see cref="HudEditOverlay"/>, and <see cref="ModHudHost"/>.
/// Runs cleanly on both Vulkan (<c>UiLayer</c>) and Metal (<c>Backbuffer</c>) with zero MyGUI XML dependency for the HUD.
/// </summary>
internal sealed class HudComposer : IDisposable
{
    #region Fields

    /// <summary>
    /// Low-level GPU batch renderer.
    /// </summary>
    readonly MeitouUiRenderer _renderer;

    /// <summary>
    /// Theme catalog (built-in + data-mod <c>ui-theme.json</c> + code-mod themes).
    /// </summary>
    public UiThemeCatalog Themes { get; } = new();

    /// <summary>
    /// Mod HUD seam host (docks, drawers, pills, portrait overlays, panels, themes).
    /// </summary>
    public ModHudHost ModHost { get; }

    /// <summary>
    /// Interactive HUD Edit Mode overlay.
    /// </summary>
    public HudEditOverlay EditOverlay { get; } = new();

    /// <summary>
    /// Animation smoother.
    /// </summary>
    readonly KitMotion _motion = new();

    /// <summary>
    /// Pointer, wheel, focus, and inline-edit state.
    /// </summary>
    readonly KitInput _input = new();

    /// <summary>
    /// High-level kit canvas.
    /// </summary>
    readonly KitCanvas _canvas;

    /// <summary>
    /// Public <see cref="IMeitouCanvas"/> adapter for code/Lua mods.
    /// </summary>
    readonly ModKitCanvasAdapter _modCanvas;

    /// <summary>
    /// The image files the mods draw on <see cref="_modCanvas"/>.
    /// </summary>
    readonly ModImages _modImages;

    /// <summary>
    /// Built-in docks.
    /// </summary>
    readonly InspectorDock _inspector = new();
    readonly SquadDock _squad = new();
    readonly CommandDock _command = new();
    readonly OutpostDock _outpost = new();
    readonly HudBanners _banners = new();

    /// <summary>
    /// Native Meitou floating Character Stats window.
    /// </summary>
    readonly MeitouStatsWindow _statsWindow = new();

    /// <summary>
    /// Native Meitou floating Overview window (Map, Faction, node-based Research Tech Tree, Crafting, Squads, Dialogue, AI).
    /// </summary>
    readonly MeitouOverviewWindow _overviewWindow = new();

    /// <summary>
    /// Native Meitou renderer for the Inventory, Bag, Limbs, Loot, Trader, and Machine/Storage windows (preserving exact Kenshi layout).
    /// </summary>
    readonly MeitouInventoryWindows _inventoryWindows = new();

    /// <summary>
    /// Native Meitou floating Prospecting Results window.
    /// </summary>
    readonly MeitouProspectWindow _prospectWindow = new();

    /// <summary>
    /// Native Meitou standalone floating Multiplayer Trade / Shop Counter window.
    /// </summary>
    readonly MeitouExchangeWindow _exchangeWindow = new();

    /// <summary>
    /// Native Meitou standalone floating window for claiming refunded ingredients from admin-dismantled buildings.
    /// </summary>
    readonly MeitouDismantleStashWindow _dismantleStashWindow = new();

    /// <summary>
    /// Native Meitou floating Faction Relations debug editor (<c>debug-relations</c>) with virtualized scrolling.
    /// </summary>
    readonly DevTools.MeitouRelationsWindow _relationsWindow = new();

    /// <summary>
    /// Native Meitou Build Mode selector, details plate, actions plate, and 3D translation gizmo.
    /// </summary>
    readonly MeitouBuildWindow _buildWindow = new();

    /// <summary>
    /// Native Meitou New Game dialog (rendered when <c>"new-game"</c> is open in <see cref="UiMode.Meitou"/>).
    /// </summary>
    readonly Title.MeitouNewGameDialog _newGameDialog = new();

    /// <summary>
    /// Native Meitou Load &amp; Import Game dialog (rendered when <c>"load"</c> or <c>"import"</c> is open in <see cref="UiMode.Meitou"/>).
    /// </summary>
    readonly Title.MeitouLoadDialog _loadDialog = new();

    /// <summary>
    /// Native Meitou Multiplayer window (rendered while the title's Multiplayer window is open in <see cref="UiMode.Meitou"/>).
    /// </summary>
    readonly Multiplayer.MeitouMultiplayerWindow _multiplayerWindow = new();

    /// <summary>
    /// Native Meitou server join queue modal (rendered while waiting for a full or busy server).
    /// </summary>
    readonly Multiplayer.MeitouJoinQueueWindow _joinQueueWindow = new();

    /// <summary>
    /// The host's menu in play, drawn natively.
    /// </summary>
    readonly Multiplayer.MeitouHostMenuWindow _hostMenuWindow = new();

    /// <summary>
    /// The players window of the host and the admins, drawn natively.
    /// </summary>
    readonly Multiplayer.MeitouPlayersWindow _playersWindow = new();

    /// <summary>
    /// The chat titles dialog (<c>/titles</c>), drawn natively.
    /// </summary>
    readonly Multiplayer.MeitouTitlesWindow _titlesWindow = new();

    /// <summary>
    /// Hub restoration and the arena opened from it.
    /// </summary>
    readonly Multiplayer.MeitouHubWindow _hubWindow = new();

    /// <summary>
    /// Arena bracket, scoreboard and referee desk.
    /// </summary>
    readonly Multiplayer.MeitouArenaWindow _arenaWindow = new();

    /// <summary>
    /// Unified Clans MOTD &amp; onboarding guide window, drawn natively.
    /// </summary>
    readonly Multiplayer.MeitouMotdWindow _motdWindow = new();

    /// <summary>
    /// A moderator's warning, drawn natively over every other window.
    /// </summary>
    readonly Multiplayer.MeitouWarningWindow _warningWindow = new();

    /// <summary>
    /// A server's join rules window, drawn natively.
    /// </summary>
    readonly Multiplayer.MeitouServerRulesWindow _rulesWindow = new();
    /// <summary>
    /// The shop sign picker's panel.
    /// </summary>
    readonly MeitouShopSignPicker _shopSignPicker = new();

    /// <summary>
    /// The text chat on a server, drawn natively in the dock pass.
    /// </summary>
    readonly Multiplayer.MeitouChatPanel _chat = new();
    readonly Multiplayer.MeitouVoiceHud _voiceHud = new();

    /// <summary>
    /// Native Meitou Escape Pause Menu (<c>"menu"</c>) and gameplay <c>PAUSED</c> top banner.
    /// </summary>
    readonly MeitouPauseMenu _pauseMenu = new();

    /// <summary>
    /// Native Meitou NPC Dialogue / Conversation panel (<c>"dialogue"</c>).
    /// </summary>
    readonly MeitouDialogueWindow _dialogueWindow = new();

    /// <summary>
    /// Native Meitou Message / Confirmation / Split / Rename dialog (<c>"message"</c>).
    /// </summary>
    readonly MeitouMessageBox _messageBox = new();

    /// <summary>
    /// Native Meitou Character Editor (<c>"editor"</c>) with vanilla-style sliders and Face/Hair grid picker.
    /// </summary>
    readonly MeitouCharacterEditor _characterEditor = new();

    /// <summary>
    /// Native Meitou Import Character file browser dialog (<c>"file"</c>).
    /// </summary>
    readonly MeitouImportCharacterDialog _importCharacterDialog = new();

    /// <summary>
    /// Native Meitou right-click Context Menu (<c>context-*</c>) with staggered pop-in animation and sounds.
    /// </summary>
    readonly MeitouContextMenu _contextMenu = new();

    /// <summary>
    /// Native Meitou renderer for remaining MyGUI screens and overlays with pop-in and slide-in animations.
    /// </summary>
    readonly MeitouMyGuiScreens _myGuiScreens;

    /// <summary>
    /// Direct <see cref="UiControl"/> painter onto <see cref="MeitouUiRenderer"/> for world overlays, tooltips, drag ghosts, title, and
    /// standalone overlays (Settings, Photo Mode).
    /// </summary>
    readonly MeitouControlPainter _controlPainter = new();

    /// <summary>
    /// Active player interface reference from the latest frame (used to route frontend dialog shortcuts).
    /// </summary>
    PlayerInterface? _lastPlayer;

    /// <summary>
    /// True while a native Meitou frontend modal dialog (<c>new-game</c>, <c>load</c>, <c>import</c>) is open and not covered by a message box.
    /// </summary>
    bool _frontendDialogActive;

    /// <summary>
    /// Reusable edit-mode dock list (zero per-frame allocation).
    /// </summary>
    readonly List<HudEditOverlay.EditableDock> _editableDocks = new(12);

    /// <summary>
    /// Cached modular per-dock edit options for built-in docks (rebuilt on <see cref="OpenEditMode"/>).
    /// </summary>
    readonly List<MeitouDockOption> _inspectorOptions = new(4);
    readonly List<MeitouDockOption> _squadOptions = new(9);
    readonly List<MeitouDockOption> _commandOptions = new(4);
    readonly List<MeitouDockOption> _outpostOptions = new(4);
    readonly List<MeitouDockOption> _bannersOptions = new(4);
    readonly List<MeitouDockOption> _pausedBannerOptions = new(4);
    readonly List<MeitouDockOption> _chatOptions = new(2);
    readonly List<MeitouDockOption> _feedbackOptions = new(2);

    /// <summary>
    /// Duration (seconds) of the slide transition between the regular HUD and the native Build Mode HUD, and vertical slide distance (logical px).
    /// </summary>
    const float BuildOpenDuration = 0.24f, BuildCloseDuration = 0.20f, BuildSlidePx = 56f;

    /// <summary>
    /// Normalized blend between the regular HUD (<c>0</c>) and the Build Mode HUD (<c>1</c>).
    /// </summary>
    float _buildTransition;

    /// <summary>
    /// Stopwatch timestamp of the previous frame for accurate <c>dt</c>.
    /// </summary>
    long _lastTimestamp;

    /// <summary>
    /// Cached live portrait atlas texture and size from <c>CharacterRenderer.PortraitAtlas</c>.
    /// </summary>
    SampledTexture? _portraitAtlas;
    int _portraitAtlasW, _portraitAtlasH;

    /// <summary>
    /// Live user configuration (optional; falls back to defaults when null).
    /// </summary>
    public UserConfig? Config { get; set; }

    /// <summary>
    /// The player's theme with their rust and plate opacity (<see cref="UiThemeCatalog.Resolve"/>, cached until any of them changes).
    /// </summary>
    public UiTokens ThemeTokens
    {
        get
        {
            Themes.PaperLuminance = _renderer.Atlas.PaperLuminance;
            return Themes.Resolve(Config?.UiTheme, Config?.HudRustOpacity ?? 0.65f, Config?.HudPlateOpacity ?? 1.00f, _renderer.Atlas.PaperInkColour);
        }
    }

    /// <summary>
    /// Active HUD layout configuration (bound to <see cref="Config"/> or default).
    /// </summary>
    public HudLayoutConfig Layout => Config?.HudLayout ?? _defaultLayout;

    /// <summary>
    /// Fallback layout when <see cref="Config"/> is not bound.
    /// </summary>
    readonly HudLayoutConfig _defaultLayout = CreateDefaultLayout();

    /// <summary>
    /// Fraction (0..1) of the viewport covered by opaque native Meitou HUD plates last frame.
    /// </summary>
    public float OpaqueCoverage => _renderer.OpaqueCoverage;

    /// <summary>
    /// Whether the pointer is currently over a native Meitou HUD dock, mod panel, or build gizmo arrow.
    /// </summary>
    public bool PointerOverHud => _input.PointerOverKit || _buildWindow.PointerOverGizmo || EditOverlay.Active;

    /// <summary>
    /// Whether the pointer is currently hovering an interactive kit control.
    /// </summary>
    public bool PointerOverButton => _input.PointerOverInteractive || _buildWindow.PointerOverGizmo;

    /// <summary>
    /// Whether a native kit widget, inline editor, or build gizmo drag is currently capturing pointer or keyboard input.
    /// </summary>
    public bool CapturesPointer => HoldsPointer || _input.CapturesPointer;

    /// <summary>
    /// <see cref="CapturesPointer"/> without a text box that only has the keyboard: a press beside it is the world's.
    /// </summary>
    internal bool HoldsPointer => _input.HoldsPointer || _buildWindow.CapturesGizmo || EditOverlay.Active;

    /// <summary>
    /// Whether an inline editable label (e.g. Outpost name) currently has keyboard focus.
    /// </summary>
    public bool CapturesKeyboard => _input.CapturesKeyboard;

    /// <summary>
    /// The native Meitou HUD's hovered tooltip as the last frame ended (consumed by <see cref="TooltipRuntime"/>); null when a surface painted later
    /// covers its widget.
    /// </summary>
    public string? HoveredTooltip => EditOverlay.Active ? null : _input.FrameTooltip;

    /// <summary>
    /// The hovered widget rectangle of <see cref="HoveredTooltip"/>, for tooltip anchoring.
    /// </summary>
    public UiRect HoveredRect => _input.FrameTooltipRect;

    /// <summary>
    /// The item whose full tooltip shows in place of <see cref="HoveredTooltip"/> (<see cref="KitInput.FrameItem"/>); null when none.
    /// </summary>
    public Meitou.Simulation.InventoryItemView? HoveredItem => EditOverlay.Active ? null : _input.FrameItem;

    /// <summary>
    /// Whether <see cref="HoveredItem"/>'s tooltip also shows the item's icon (<see cref="KitInput.FrameItemIcon"/>).
    /// </summary>
    public bool HoveredItemIcon => !EditOverlay.Active && _input.FrameItemIcon;

    /// <summary>
    /// The screen bounds of the visible native chat plate or collapsed pill last frame, for item drag-and-drop linking.
    /// </summary>
    internal UiRect ChatDropBounds => _chat.LastDropBounds;

    /// <summary>
    /// The kind of surface painted last under the pointer in the last frame (<see cref="KitInput.TopSurface"/>).
    /// </summary>
    public PointerSurface TopSurface => _input.TopSurface;

    /// <summary>
    /// Whether a press on a native widget or the build gizmo holds the mouse (MyGUI hides tooltips while the mouse is captured).
    /// </summary>
    public bool HoldsMouse => _input.LeftDown || _buildWindow.CapturesGizmo;

    /// <summary>
    /// Records faithful <paramref name="controls"/> painted now over whatever was painted before them
    /// (<see cref="KitInput.CoverWith(IReadOnlyList{UiControl})"/>).
    /// </summary>
    public void CoverWith(IReadOnlyList<UiControl> controls) => _input.CoverWith(controls);

    /// <summary>
    /// Screen rectangles of all native HUD docks and overlay panels drawn last frame (for non-overlapping tooltip placement).
    /// </summary>
    public IReadOnlyList<UiRect> DockBounds => _input.HitRects;

    /// <summary>
    /// Left screen-X edge of the native Character Editor's right panel (0 when closed), so the top-right Feedback button stays clear of it.
    /// </summary>
    public float CharacterEditorRightPanelLeft => _characterEditor.LastRightPanelLeft;

    /// <summary>
    /// Live screen-space bounds of the Outpost dock from the last frame (empty when hidden).
    /// </summary>
    public UiRect OutpostBounds => _outpost.LastBounds;

    /// <summary>
    /// Live screen-space bounds of the right-hand Command dock from the last frame (empty when hidden).
    /// </summary>
    public UiRect CommandBounds => _command.LastBounds;

    #endregion

    #region Construction

    /// <summary>
    /// The HUD's atlas, also borrowed by the player's MyGUI texture store for this composer's lifetime.
    /// </summary>
    public MeitouAtlas Atlas => _renderer.Atlas;

    /// <summary>
    /// Creates the native Meitou HUD composer on <paramref name="gpu"/>.
    /// </summary>
    public HudComposer(IGpuContext gpu, MyGuiResources resources, Func<string, string?> resolve, RgbaImage? preloadedAtlas = null)
    {
        _renderer = new MeitouUiRenderer(gpu, resources, resolve, preloadedAtlas);
        _modImages = new ModImages(_renderer);
        ModHost = new ModHudHost(Themes, _modImages);
        _canvas = new KitCanvas(_renderer, new UiTokens(), _motion, _input);
        _modCanvas = new ModKitCanvasAdapter(_canvas, _modImages);
        _myGuiScreens = new MeitouMyGuiScreens(_controlPainter);
        _lastTimestamp = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Updates the live portrait atlas texture sampled by <see cref="SquadDock"/>.
    /// </summary>
    public void SetPortraitAtlas(GpuTexture texture, SampledTexture sampled)
    {
        _portraitAtlas = sampled;
        _portraitAtlasW = (int)texture.Desc.Width;
        _portraitAtlasH = (int)texture.Desc.Height;
    }

    /// <summary>
    /// Returns the live bottom-left anchor point above the Left Inspector for selected-building MyGUI windows (<see cref="PlayerInterface.OwnWindowAnchor"/>).
    /// </summary>
    public Vector2? OwnWindowAnchor(int viewportHeight)
    {
        if (_inspector.LastBounds.Width <= 0) return null;
        return new Vector2(_inspector.LastBounds.X, _inspector.LiveTopY - 0.01f * viewportHeight);
    }

    /// <summary>
    /// Enters interactive HUD Edit Mode (typically invoked from Settings -> Interface or <c>InputAction.EditHud</c>).
    /// </summary>
    public void OpenEditMode(Action? onClose = null)
    {
        if (EditOverlay.Active) return;

        var cfg = Config;
        bool hadLayout = cfg?.HudLayout is not null;
        if (cfg is not null && cfg.HudLayout is null) cfg.HudLayout = _defaultLayout.Clone();
        string? prevBarStyle = cfg?.HudBarStyle;
        string? prevBarColours = cfg?.HudBarColours;
        bool prevKatana = cfg?.HudKatanaDecor ?? true;
        bool prevStatHairlines = cfg?.HudStatHairlines ?? true;
        bool prevEffectiveStats = cfg?.HudEffectiveStats ?? true;
        string? prevSquadBg = cfg?.HudSquadBackground;
        string? prevSquadTabs = cfg?.HudSquadTabs;
        string? prevSquadAlign = cfg?.HudSquadAlign;
        string? prevSquadVAlign = cfg?.HudSquadVAlign;
        string? prevSquadEdge = cfg?.HudSquadPortraitEdge;
        bool prevSquadStatusIcons = cfg?.HudSquadStatusIcons ?? false;
        bool prevSquadTwoRowNormal = cfg?.HudSquadTwoRowNormal ?? true;
        bool prevVignette = cfg?.HudVignette ?? true;
        RunSpeedLabelMode prevRunSpeedLabels = cfg?.RunSpeedLabels ?? RunSpeedLabelMode.IconAndText;

        bool hadFeedbackDock = Layout.Docks.ContainsKey(HudLayoutConfig.FeedbackButtonId);
        if (!hadFeedbackDock && cfg is not null)
            Layout.GetOrCreate(HudLayoutConfig.FeedbackButtonId).Visible = cfg.FeedbackButton;

        RebuildBuiltInDockOptions();

        EditOverlay.Open(Layout,
            onSave: () =>
            {
                if (cfg is not null)
                {
                    cfg.HudLayout ??= _defaultLayout.Clone();
                    if (cfg.HudLayout.Docks.TryGetValue(HudLayoutConfig.FeedbackButtonId, out var fbDock))
                    {
                        cfg.FeedbackButton = fbDock.Visible;
                        if (_lastPlayer is not null) _lastPlayer.FeedbackButtonInPlay = fbDock.Visible;
                    }
                    cfg.Save();
                }

                _renderer.InvalidateAllDocks();
                onClose?.Invoke();
            },
            onCancel: () =>
            {
                if (cfg is not null)
                {
                    if (!hadLayout) cfg.HudLayout = null;
                    if (prevBarStyle is not null) cfg.HudBarStyle = prevBarStyle;
                    if (prevBarColours is not null) cfg.HudBarColours = prevBarColours;
                    cfg.HudKatanaDecor = prevKatana;
                    cfg.HudStatHairlines = prevStatHairlines;
                    cfg.HudEffectiveStats = prevEffectiveStats;
                    if (prevSquadBg is not null) cfg.HudSquadBackground = prevSquadBg;
                    if (prevSquadTabs is not null) cfg.HudSquadTabs = prevSquadTabs;
                    if (prevSquadAlign is not null) cfg.HudSquadAlign = prevSquadAlign;
                    if (prevSquadVAlign is not null) cfg.HudSquadVAlign = prevSquadVAlign;
                    if (prevSquadEdge is not null) cfg.HudSquadPortraitEdge = prevSquadEdge;
                    cfg.HudSquadStatusIcons = prevSquadStatusIcons;
                    cfg.HudSquadTwoRowNormal = prevSquadTwoRowNormal;
                    cfg.HudVignette = prevVignette;
                    cfg.RunSpeedLabels = prevRunSpeedLabels;
                }

                _renderer.InvalidateAllDocks();
                onClose?.Invoke();
            });
    }

    /// <summary>
    /// The Edit HUD key (<c>InputAction.EditHud</c>): opens HUD Edit Mode, or saves the layout and leaves it when it is open, as its Save does.
    /// </summary>
    public void ToggleEditMode()
    {
        if (EditOverlay.Active) EditOverlay.Save();
        else OpenEditMode();
    }

    #endregion

    #region Frame Drawing

    /// <summary>
    /// Prepares <see cref="_renderer"/> and <see cref="_controlPainter"/> once at the start of a unified single-pass Meitou UI frame, and
    /// uploads any worker-decoded file icons waiting in <paramref name="textures"/>.
    /// </summary>
    public void BeginGameFrame(int width, int height, UiTextureStore? textures = null)
    {
        textures?.PumpDecodedIcons();
        _renderer.BeginFrame(width, height);
        _controlPainter.BeginFrame();
    }

    /// <summary>
    /// Queues the in-world tactical pings first in the frame, so the name tags, docks and windows drawn after them cover them.
    /// </summary>
    public void DrawWorldPings(PlayerInterface player, int width, int height)
    {
        _canvas.Tokens = ThemeTokens;
        _renderer.FontScale = ComputeFontScale(player.FontSize);
        float baseScale = ComputeBaseScale(width, height, player.InterfaceScale);
        player.TacticalPings.DrawMeitouWorld(_canvas, width, height, baseScale);
    }

    /// <summary>
    /// Submits all layers queued since <see cref="BeginGameFrame"/> onto <paramref name="target"/> in a single GPU render pass and completes
    /// the native Meitou UI input frame.
    /// </summary>
    public void FlushGameFrame(GpuTexture? target)
    {
        _renderer.Flush(target);
        _input.EndFrame();
    }

    /// <summary>
    /// Whether the HUD and chat are hard-hidden: the interface hidden, the title, the character editor, a conversation, or settings over the HUD.
    /// </summary>
    internal static bool HardHidden(PlayerInterface player) =>
        !player.UiVisible
        || player.TitleOpen
        || player.CharacterEditor.EditorOpen
        || player.DialogueWindow.ConversationShown
        || player.HideHudForSettings;

    /// <summary>
    /// Whether the HUD's docks (and what is drawn among them, the chat) are hidden: <see cref="HardHidden"/>, or build mode's bar in their place.
    /// </summary>
    internal static bool DocksHidden(PlayerInterface player) => HardHidden(player) || player.Build.Active;

    /// <summary>
    /// Draws the base native Meitou HUD layer (vignette + built-in docks + mod docks, or the Build Mode plates and gizmo) into
    /// <paramref name="target"/>. Called before <c>FaithfulScreens</c> and native floating windows so Inventory/Stats/Map windows layer cleanly on top.
    /// </summary>
    public void DrawHudLayer(PlayerInterface player, GpuTexture? target, int width, int height, bool beginFrame = true, bool flush = true)
    {
        long now = Stopwatch.GetTimestamp();
        float dt = (float)(now - _lastTimestamp) / Stopwatch.Frequency;
        _lastTimestamp = now;
        _motion.Instant = player.NoAnimations;
        _motion.Step(dt);

        bool blockedByWindow = EditOverlay.Active || player.ModalOpen || _input.ContainsOverlay(player.Mouse)
            || player.FaithfulScreens.Contains(player.Mouse) || player.PointerOverPopupOverlay;
        _input.BeginFrame(player.Mouse, _motion.Time, blockedByWindow, player.NoAnimations);
        _input.PlayClick = () => player.InterfaceSounds.Sound("General_Click");
        _input.ClipboardRead = player.ClipboardRead;
        _input.ClipboardWrite = player.ClipboardWrite;

        if (beginFrame) _renderer.BeginFrame(width, height);
        _renderer.FontScale = ComputeFontScale(player.FontSize);

        if (HardHidden(player) && !EditOverlay.Active)
        {
            _squad.ForgetTiles();
            _buildTransition = player.Build.Active ? 1f : 0f;
            _buildWindow.Draw(_canvas, player, Layout, width, height, 1f, 0f, BuildSlidePx, editPreview: false);
            return;
        }

        bool editBuildPreview = EditOverlay.Active && EditOverlay.EditBuildMode;
        if (editBuildPreview)
            _buildTransition = 1f;
        else if (EditOverlay.Active)
            _buildTransition = 0f;
        else
            _buildTransition = _motion.Advance(_buildTransition, player.Build.Active ? BuildOpenDuration : -BuildCloseDuration);

        _canvas.Tokens = ThemeTokens;
        float baseScale = ComputeBaseScale(width, height, player.InterfaceScale);
        float hudVis = editBuildPreview ? 0f : EditOverlay.Active ? 1f : EaseOutCubic(Math.Clamp(1f - _buildTransition / 0.55f, 0f, 1f));
        if (hudVis > 0.001f) DrawRegularDocks(player, width, height, baseScale, hudVis);

        float buildVis = editBuildPreview ? 1f : EditOverlay.Active ? 0f : EaseOutCubic(Math.Clamp((_buildTransition - 0.30f) / 0.70f, 0f, 1f));
        _buildWindow.Draw(_canvas, player, Layout, width, height, baseScale, buildVis, BuildSlidePx, editBuildPreview);

        if (flush) _renderer.Flush(target);
    }

    /// <summary>
    /// Draws the regular bottom HUD docks (vignette, inspector, squad, command, outpost, banners, chat, and mod docks) with slide visibility
    /// <paramref name="hudVis"/>.
    /// </summary>
    void DrawRegularDocks(PlayerInterface player, int width, int height, float baseScale, float hudVis)
    {
        var cfg = Config;
        bool vignette = cfg?.HudVignette ?? true;
        bool cleanBars = string.Equals(cfg?.HudBarStyle, "clean", StringComparison.OrdinalIgnoreCase);
        bool colourBars = string.Equals(cfg?.HudBarColours, "colour", StringComparison.OrdinalIgnoreCase);
        bool katana = cfg?.HudKatanaDecor ?? true;
        bool statHairlines = cfg?.HudStatHairlines ?? true;
        bool effectiveStats = cfg?.HudEffectiveStats ?? true;
        bool solidSquad = string.Equals(cfg?.HudSquadBackground, "solid", StringComparison.OrdinalIgnoreCase);
        string squadTabs = cfg?.HudSquadTabs ?? "bottom";
        string squadAlign = cfg?.HudSquadAlign ?? "center";
        string squadVAlign = cfg?.HudSquadVAlign ?? "center";
        string squadPortraitEdge = cfg?.HudSquadPortraitEdge ?? "fade";
        bool squadStatusIcons = cfg?.HudSquadStatusIcons ?? false;
        bool squadTwoRowNormal = cfg?.HudSquadTwoRowNormal ?? true;
        RunSpeedLabelMode runSpeedLabels = cfg?.RunSpeedLabels ?? RunSpeedLabelMode.IconAndText;

        _canvas.Scale = baseScale;

        bool prevBlocked = _input.BlockedByWindow;
        if (player.Build.Active) _input.BlockedByWindow = true;

        bool sliding = hudVis < 0.999f;
        if (sliding)
        {
            _renderer.PushOffset(new Vector2(0f, (1f - hudVis) * BuildSlidePx * baseScale));
            _renderer.PushOpacity(hudVis);
        }

        if (vignette && !solidSquad) _canvas.Vignette(width, height);

        var layout = Layout;
        _banners.DrawBackdrop(_canvas, player, layout.GetOrCreate(HudLayoutConfig.BannersId), width, height, baseScale);
        var ctx = new MeitouHudContext(
            player.Session.CurrentSnapshot,
            player.Lead(),
            player.BuildingSelection.SelectedBuildingKey,
            width, height, baseScale,
            cmd => player.Say(cmd));

        // Built-in docks
        bool cacheAllowed = !EditOverlay.Active && !sliding && !_input.CapturesPointer && !_input.CapturesKeyboard && !_input.HasAnimatingScroll();
        ulong themeHash = (uint)HashCode.Combine(
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_canvas.Tokens),
            baseScale, player.FontSize, Loc.Language.Code, _input.BlockedByWindow);

        Action<UiRect, bool>? modInspector = ModHost.HasInspectorSections ? (r, bldg) => ModHost.DrawInspectorSections(_modCanvas, ctx, r, bldg) : null;
        Action<Meitou.Simulation.CharacterSnapshot, UiRect>? modPortrait = ModHost.HasPortraitOverlays ? (m, r) => ModHost.DrawPortraitOverlays(_modCanvas, ctx, m, r) : null;
        Action<Meitou.Simulation.SquadView, UiRect>? modTabBadge = ModHost.HasSquadTabBadges ? (sq, r) => ModHost.DrawSquadTabBadges(_modCanvas, ctx, sq, r) : null;
        Action<UiRect>? modPills = ModHost.HasUtilityPills ? r => ModHost.DrawUtilityPills(_modCanvas, ctx, r) : null;

        var inspector = layout.GetOrCreate(HudLayoutConfig.LeftInspectorId);
        var command = layout.GetOrCreate(HudLayoutConfig.RightCommandId);
        _inspector.Draw(_canvas, player, inspector, width, height, baseScale,
            cleanBars, katana, statHairlines, modInspector, cacheAllowed, themeHash, colourBars, effectiveStats);

        Span<UiRect> squadNeighbours =
        [
            PlacedBox(inspector, width, height, baseScale, InspectorDock.LogicalWidth,
                InspectorDock.ResolvedHeight(inspector, height, baseScale)),
            PlacedBox(command, width, height, baseScale, CommandDock.LogicalWidth,
                CommandDock.LogicalHeight),
        ];
        _squad.Draw(_canvas, player, layout.GetOrCreate(HudLayoutConfig.SquadId), width, height, baseScale,
            solidSquad, squadTabs, squadAlign, squadVAlign, squadPortraitEdge, _portraitAtlas, _portraitAtlasW, _portraitAtlasH,
            modPortrait, modTabBadge, cacheAllowed, themeHash, squadNeighbours, squadStatusIcons, squadTwoRowNormal);

        _command.Draw(_canvas, player, command, width, height, baseScale,
            runSpeedLabels, modPills, new DockButtons(ModHost, ctx), cacheAllowed, themeHash);

        if (inspector.Visible) ChristmasLights.DrawDock(player, _canvas, _inspector.LastBounds, baseScale * inspector.Scale);
        if (command.Visible)
        {
            ChristmasLights.DrawDock(player, _canvas, _command.LastBounds, baseScale * command.Scale);
            _command.DrawSpeedTag(_canvas, player, baseScale * command.Scale);
        }

        var outpostPlacement = layout.GetOrCreate(HudLayoutConfig.OutpostId);
        bool outpostWasCollapsed = outpostPlacement.Collapsed;
        _outpost.Draw(_canvas, player, outpostPlacement, width, height, baseScale);
        if (outpostPlacement.Collapsed != outpostWasCollapsed && Config is { } outpostCfg && outpostCfg.HudLayout is null)
            outpostCfg.HudLayout = _defaultLayout.Clone();
        if (!EditOverlay.Active) player.HubWindow.DrawBanner(_canvas);
        bool pausedDrawn = _pauseMenu.DrawPausedBanner(_canvas, player, layout.GetOrCreate(HudLayoutConfig.PausedBannerId),
            width, height, baseScale, editPreview: EditOverlay.Active);
        _banners.Draw(_canvas, player, layout.GetOrCreate(HudLayoutConfig.BannersId), width, height, baseScale,
            pausedDrawn ? _pauseMenu.LastBannerBounds : default);
        _chat.Draw(_canvas, player, layout.GetOrCreate(HudLayoutConfig.ChatId), width, height, baseScale, editPreview: EditOverlay.Active);
        _voiceHud.Draw(_canvas, player, _chat.LastBounds, width, height, baseScale);

        // Mod-registered HUD docks
        ModHost.DrawDocks(_canvas, _modCanvas, ctx, layout, width, height, baseScale, editing: EditOverlay.Active);

        if (sliding)
        {
            _renderer.PopOpacity();
            _renderer.PopOffset();
        }

        _input.BlockedByWindow = prevBlocked;
    }

    /// <summary>
    /// Draws the top native Meitou layer (open floating Meitou mod panels + <see cref="HudEditOverlay"/>) above MyGUI floating windows,
    /// and completes the input frame. Issues zero GPU passes when no mod panels or edit overlay are active.
    /// </summary>
    public void DrawOverlayLayer(PlayerInterface player, GpuTexture? target, int width, int height, IReadOnlyList<UiControl> controls,
        bool flush = true)
    {
        _lastPlayer = player;
        _renderer.FontScale = ComputeFontScale(player.FontSize);
        float baseScale = ComputeBaseScale(width, height, player.InterfaceScale);
        var ctx = new MeitouHudContext(
            player.Session.CurrentSnapshot,
            player.Lead(),
            player.BuildingSelection.SelectedBuildingKey,
            width, height, baseScale,
            cmd => player.Say(cmd));

        _canvas.Tokens = ThemeTokens;
        _input.BlockedByWindow = EditOverlay.Active || player.ModalOpen;

        bool drewSleigh = !EditOverlay.Active && SleighPanel.DrawNative(player, _canvas, baseScale);
        bool drewInventory = _inventoryWindows.Draw(_canvas, player, baseScale,
            Config?.HudDarkInventorySlots == true, Config?.HudItemQualityBorders == true);
        bool drewStats = _statsWindow.Draw(_canvas, player, width, height, baseScale);
        bool drewOverview = _overviewWindow.Draw(_canvas, player, width, height, baseScale, _portraitAtlas, _portraitAtlasW, _portraitAtlasH,
            ModHost, ctx);
        bool drewProspect = _prospectWindow.Draw(_canvas, player, width, height, baseScale);
        bool drewExchange = _exchangeWindow.Draw(_canvas, player, width, height, baseScale);
        drewExchange |= _dismantleStashWindow.Draw(_canvas, player, width, height, baseScale);
        drewExchange |= _shopSignPicker.Draw(_canvas, player, width, height);
        bool drewRelations = _relationsWindow.Draw(_canvas, player, width, height, baseScale);
        bool drewMyGuiScreens = _myGuiScreens.DrawScreens(_canvas, player, modalPass: false, baseScale);
        bool drewMyGuiOverlays = _myGuiScreens.DrawOverlays(_canvas, player, controls, baseScale);
        bool drewPanels = ModHost.DrawOpenPanels(_canvas, _modCanvas, ctx, width, height, baseScale);
        bool drewEdit = false;

        if (EditOverlay.Active)
        {
            _input.BlockedByWindow = false;
            _input.HoveredTooltip = null;
            var layout = Layout;
            _editableDocks.Clear();
            if (EditOverlay.EditBuildMode)
            {
                _editableDocks.Add(new(HudLayoutConfig.BuildSelectorId, Loc.Tr("Build"), _buildWindow.LastSelectorBounds,
                    layout.GetOrCreate(HudLayoutConfig.BuildSelectorId)));
                _editableDocks.Add(new(HudLayoutConfig.BuildDetailsId, Loc.Tr("Details"), _buildWindow.LastDetailsBounds,
                    layout.GetOrCreate(HudLayoutConfig.BuildDetailsId)));
                _editableDocks.Add(new(HudLayoutConfig.BuildActionsId, Loc.Tr("Command"), _buildWindow.LastActionsBounds,
                    layout.GetOrCreate(HudLayoutConfig.BuildActionsId)));
            }
            else
            {
                var inspectorPlacement = layout.GetOrCreate(HudLayoutConfig.LeftInspectorId);
                var inspectorBounds = InspectorEditBounds(inspectorPlacement, width, height, baseScale);
                _editableDocks.Add(new(HudLayoutConfig.LeftInspectorId, Loc.Tr("Inspector"), inspectorBounds, inspectorPlacement, _inspectorOptions,
                    Resizable: true, MinHeight: InspectorDock.LogicalHeight, MaxHeight: InspectorDock.MaxLogicalHeight, ResizeWidth: false));
                _editableDocks.Add(new(HudLayoutConfig.SquadId, Loc.Tr("Squad"), _squad.LastBounds,
                    layout.GetOrCreate(HudLayoutConfig.SquadId), _squadOptions,
                    Resizable: true, MinWidth: SquadDock.MinLogicalWidth, MaxWidth: SquadDock.MaxLogicalWidth,
                    MinHeight: SquadDock.MinLogicalHeight, MaxHeight: SquadDock.MaxLogicalHeight));
                _editableDocks.Add(new(HudLayoutConfig.RightCommandId, Loc.Tr("Command"), _command.LastBounds,
                    layout.GetOrCreate(HudLayoutConfig.RightCommandId), _commandOptions));
                _editableDocks.Add(new(HudLayoutConfig.OutpostId, Loc.Tr("Outpost"), _outpost.LastBounds,
                    layout.GetOrCreate(HudLayoutConfig.OutpostId), _outpostOptions));
                _editableDocks.Add(new(HudLayoutConfig.BannersId, Loc.Tr("Banners"), _banners.LastBounds,
                    layout.GetOrCreate(HudLayoutConfig.BannersId), _bannersOptions));
                _editableDocks.Add(new(HudLayoutConfig.PausedBannerId, Loc.Tr("Paused"), _pauseMenu.LastBannerBounds,
                    layout.GetOrCreate(HudLayoutConfig.PausedBannerId), _pausedBannerOptions));
                if (player.Chat.OnServer)
                {
                    _editableDocks.Add(new(HudLayoutConfig.ChatId, Loc.Tr("Chat"), _chat.LastBounds,
                        layout.GetOrCreate(HudLayoutConfig.ChatId), _chatOptions,
                        Resizable: true,
                        MinWidth: Multiplayer.MeitouChatPanel.MinLogicalWidth, MaxWidth: Multiplayer.MeitouChatPanel.MaxLogicalWidth,
                        MinHeight: Multiplayer.MeitouChatPanel.MinLogicalHeight, MaxHeight: Multiplayer.MeitouChatPanel.MaxLogicalHeight,
                        HasOpacity: true));
                }

                _myGuiScreens.DrawShortcuts(_canvas, player, controls, baseScale);
                if (player.FeedbackPanel.ButtonBounds.Width > 0f)
                {
                    _editableDocks.Add(new(HudLayoutConfig.FeedbackButtonId, Loc.Tr("Help & Reports"), player.FeedbackPanel.ButtonBounds,
                        layout.GetOrCreate(HudLayoutConfig.FeedbackButtonId), _feedbackOptions));
                }

                for (int i = 0; i < ModHost.Docks.Count; i++)
                {
                    var md = ModHost.Docks[i];
                    if (!md.Faulted)
                    {
                        _editableDocks.Add(new(md.FullId, md.Options.Title, md.LastBounds, layout.GetOrCreate(md.FullId),
                            md.EditOptions, md.Resizable, md.Options.MinWidth, md.Options.MaxWidth,
                            md.Options.MinHeight, md.Options.MaxHeight));
                    }
                }
            }

            EditOverlay.Draw(_canvas, layout, _editableDocks, width, height, baseScale);
            drewEdit = true;
        }

        bool drewDropdown = _canvas.Dropdowns.FlushPopup(_canvas, width, height);
        bool drewChatPopup = !EditOverlay.Active && _chat.DrawPopupOverlay(_canvas, player, width, height, baseScale);
        bool drewPings = player.TacticalPings.DrawMeitouMenu(_canvas, baseScale);

        if (flush && (drewSleigh || drewInventory || drewStats || drewOverview || drewProspect || drewExchange || drewRelations || drewMyGuiScreens
            || drewMyGuiOverlays || drewPanels || drewEdit || drewDropdown || drewChatPopup || drewPings))
            _renderer.Flush(target);
    }

    /// <summary>
    /// Draws native Meitou frontend modal dialogs, NPC dialogue, context menu, and message box above the title menu and in-game HUD.
    /// </summary>
    public void DrawFrontendLayer(PlayerInterface player, GpuTexture? target, int width, int height, IReadOnlyList<UiControl> controls,
        bool flush = true)
    {
        _lastPlayer = player;
        bool messageOpen = player.FaithfulScreens.IsOpen("message");
        bool queueOpen = player.MultiplayerDialog.Joins?.QueueState is not null;
        bool hasDialog = player.UiVisible && player.NativeFrontendDialogActive;
        _frontendDialogActive = hasDialog;

        _canvas.Tokens = ThemeTokens;

        _renderer.FontScale = ComputeFontScale(player.FontSize);
        float baseScale = ComputeBaseScale(width, height, player.InterfaceScale);
        bool prevBlocked = _input.BlockedByWindow;
        _input.BlockedByWindow = messageOpen || queueOpen;

        // A dialog takes the whole screen: nothing painted before it shows a tooltip, only the dialog's own and what is painted over it.
        if (hasDialog) _input.Cover(new UiRect(0, 0, width, height), PointerSurface.Window);

        bool drewEditor = _characterEditor.Draw(_canvas, player, width, height, baseScale, _portraitAtlas, _portraitAtlasW, _portraitAtlasH);
        bool drewImportChar = _importCharacterDialog.Draw(_canvas, player, width, height, baseScale);
        bool drewMyGuiModal = _myGuiScreens.DrawScreens(_canvas, player, modalPass: true, baseScale);
        bool drewDialogue = _dialogueWindow.Draw(_canvas, player, width, height, baseScale, _portraitAtlas, _portraitAtlasW, _portraitAtlasH);
        // The feedback screenshot's frame leaves the game menu and what it opens out (FeedbackPanel.HiddenInShot), as the classic screens do.
        var feedback = player.FeedbackPanel;
        bool drewPause = !feedback.HiddenInShot("menu") && _pauseMenu.Draw(_canvas, player, width, height, baseScale);
        bool drewNewGame = !feedback.HiddenInShot("new-game") && _newGameDialog.Draw(_canvas, player, width, height);
        bool drewLoad = !feedback.HiddenInShot("load") && _loadDialog.Draw(_canvas, player, width, height);
        bool drewMultiplayer = _multiplayerWindow.Draw(_canvas, player, width, height);
        bool drewJoinQueue = _joinQueueWindow.Draw(_canvas, player, width, height);
        bool drewHostMenu = _hostMenuWindow.Draw(_canvas, player, width, height);
        bool drewPlayers = _playersWindow.Draw(_canvas, player, width, height);
        bool drewTitles = _titlesWindow.Draw(_canvas, player, width, height);
        bool drewHub = !feedback.HiddenInShot(Multiplayer.HubWindow.Screen) && _hubWindow.Draw(_canvas, player, width, height);
        bool drewArena = !feedback.HiddenInShot(Multiplayer.ArenaWindow.Screen) && _arenaWindow.Draw(_canvas, player, width, height);
        bool drewMotd = !feedback.HiddenInShot(Multiplayer.MultiplayerLayouts.MotdScreen) && _motdWindow.Draw(_canvas, player, width, height);
        bool drewRules = !feedback.HiddenInShot(Multiplayer.MultiplayerLayouts.RulesScreen) && _rulesWindow.Draw(_canvas, player, width, height);
        bool drewWarning = _warningWindow.Draw(_canvas, player, width, height);
        bool drewContext = _contextMenu.Draw(_canvas, player, controls, baseScale);
        bool drewMessage = !feedback.HiddenInShot("message") && _messageBox.Draw(_canvas, player, width, height, baseScale);
        bool drewShortcuts = !EditOverlay.Active && _myGuiScreens.DrawShortcuts(_canvas, player, controls, baseScale);

        _input.BlockedByWindow = prevBlocked;

        bool drewAny = drewEditor || drewImportChar || drewMyGuiModal || drewDialogue || drewPause || drewNewGame || drewLoad || drewMultiplayer
            || drewJoinQueue || drewHostMenu || drewPlayers || drewTitles || drewHub || drewArena
            || drewMotd || drewRules || drewWarning || drewContext || drewMessage || drewShortcuts;
        if (flush && drewAny)
            _renderer.Flush(target);
    }

    /// <summary>
    /// Draws an in-game <see cref="UiControl"/> slice onto <paramref name="target"/> via <see cref="MeitouUiRenderer"/>.
    /// When <paramref name="beginFrame"/> is true (F7 speech-only or standalone overlays), prepares the renderer viewport before drawing; when
    /// <paramref name="flush"/> is false, leaves vertices queued for <see cref="FlushGameFrame"/>.
    /// </summary>
    public void DrawControlSlice(PlayerInterface player, GpuTexture? target, int width, int height, IReadOnlyList<UiControl> controls,
        Vector2 mouse, string? activeAction, float minimumTextPixels, bool beginFrame = false, bool resetEditBoxes = false, bool flush = true)
    {
        if (controls.Count == 0 || (flush && target is null)) return;

        if (beginFrame)
        {
            player.UiTextures?.PumpDecodedIcons();
            _renderer.BeginFrame(width, height);
        }
        _canvas.Tokens = ThemeTokens;
        _renderer.FontScale = ComputeFontScale(player.FontSize);
        _canvas.Scale = ComputeBaseScale(width, height, player.InterfaceScale);

        _controlPainter.Draw(_canvas, player.UiResources, player.UiTextures, controls, width, height, mouse, activeAction,
            player.InterfaceScale, minimumTextPixels, resetEditBoxes);
        if (flush) _renderer.Flush(target);
    }

    /// <summary>
    /// Measures <paramref name="text"/> in <see cref="UiMode.Meitou"/> using <see cref="MeitouUiRenderer"/>'s font cache (matching
    /// <see cref="MeitouControlPainter"/> without requiring <see cref="UiPainter"/>). <paramref name="typed"/>: an edit box's text, wrapped with its
    /// spaces kept (<see cref="UiPainter.IsTypedCaption"/>).
    /// </summary>
    public UiPainter.TextSize MeasureText(MyGuiResources resources, string fontName, string text, int viewportHeight, float wrapWidth,
        float minimumTextPixels, float interfaceScale, float fontSizeSetting, float? textScale = null, bool typed = false)
    {
        _renderer.FontScale = ComputeFontScale(fontSizeSetting);
        float px = ComputeMeitouFontPixels(resources, fontName, viewportHeight, interfaceScale, minimumTextPixels, textScale);
        return MeasureAtPixels(text, wrapWidth, px, typed);
    }

    /// <summary>
    /// Measures <paramref name="text"/> at explicit pixel size <paramref name="pixels"/> using <see cref="MeitouUiRenderer"/>.
    /// </summary>
    public UiPainter.TextSize MeasurePixelText(string text, float wrapWidth, int pixels, float fontSizeSetting)
    {
        _renderer.FontScale = ComputeFontScale(fontSizeSetting);
        return MeasureAtPixels(text, wrapWidth, MathF.Max(6f, pixels));
    }

    /// <summary>
    /// Computes the wrapped height of <paramref name="control"/>'s caption using <see cref="MeitouUiRenderer"/>.
    /// </summary>
    public float TextHeight(MyGuiResources resources, UiControl control, int viewportHeight, float minimumTextPixels,
        float interfaceScale, float fontSizeSetting)
    {
        string fontName = control.Properties.GetValueOrDefault("FontName")
            ?? UiPainter.TemplateFont(resources, control.Skin)
            ?? "Kenshi_StandardFont_Medium";
        float uiScale = MathF.Max(0.5f, viewportHeight / 1080f * interfaceScale);
        float wrap = control.Properties.GetValueOrDefault("WordWrap") == "true"
            ? UiTextLayout.ContentRect(resources, control, uiScale).Width
            : 0f;
        return MeasureText(resources, fontName, control.Caption, viewportHeight, wrap, minimumTextPixels, interfaceScale, fontSizeSetting,
            control.TextScale, UiPainter.IsTypedCaption(control)).Height;
    }

    /// <summary>
    /// Computes the text region width, measured caption width, and stretch flag for <paramref name="control"/> using
    /// <see cref="MeitouUiRenderer"/>.
    /// </summary>
    public (float Region, float Text, bool Stretched)? TextWidths(MyGuiResources resources, UiControl control, int viewportHeight,
        float minimumTextPixels, float interfaceScale, float fontSizeSetting)
    {
        float uiScale = MathF.Max(0.5f, viewportHeight / 1080f * interfaceScale);
        if (UiTextLayout.TextRegion(resources, control, uiScale) is not { } region) return null;

        string fontName = control.Properties.GetValueOrDefault("FontName")
            ?? UiPainter.TemplateFont(resources, control.Skin)
            ?? "Kenshi_StandardFont_Medium";
        float wrap = control.Properties.GetValueOrDefault("WordWrap") == "true" ? region.Width : 0f;
        float textW = MathF.Ceiling(MeasureText(resources, fontName, control.Caption, viewportHeight, wrap, minimumTextPixels,
            interfaceScale, fontSizeSetting, control.TextScale).Width);
        var part = UiTextLayout.TextPart(resources, control);
        bool editText = part?.Type == "EditText";
        bool shadow = control.Properties.GetValueOrDefault("TextShadow") == "true";
        return (region.Width, textW + (editText ? 2f : shadow ? 1f : 0f), part is not null && UiRect.StretchesWidth(part.Align));
    }

    /// <summary>
    /// Computes the target font pixel size for <paramref name="fontName"/> in Meitou mode.
    /// </summary>
    static float ComputeMeitouFontPixels(MyGuiResources resources, string fontName, int viewportHeight, float interfaceScale,
        float minimumTextPixels, float? textScale)
    {
        float basePx = 15f;
        if (resources.Resources.TryGetValue(fontName, out var res) && MyGuiTrueTypeFont.Read(res) is { Size: > 0f } spec)
        {
            float dpi = spec.Resolution > 0f ? spec.Resolution : 50f;
            basePx = spec.Size * dpi / 72f;
        }

        float scale = textScale is { } ts and > 0.01f ? ts : Math.Clamp(viewportHeight / 1080f, 0.5f, 1.5f) * interfaceScale;
        return Math.Clamp(basePx * scale, MathF.Max(8f, minimumTextPixels), 96f);
    }

    /// <summary>
    /// Wraps <paramref name="text"/> to <paramref name="maxWidth"/> and returns the wrapped lines and measured bounding size using
    /// <see cref="MeitouUiRenderer"/>.
    /// </summary>
    public (IReadOnlyList<string> Lines, UiPainter.TextSize Size) WrapCaption(MyGuiResources resources, string fontName, string text,
        float scale, float maxWidth, float minimumTextPixels, int viewportHeight, float interfaceScale, float fontSizeSetting)
    {
        _renderer.FontScale = ComputeFontScale(fontSizeSetting);
        float px = ComputeMeitouFontPixels(resources, fontName, viewportHeight, interfaceScale, minimumTextPixels, scale);
        float lineH = _renderer.LineHeight(px);
        if (string.IsNullOrEmpty(text)) return ([""], new(0f, lineH));

        string plain = MeitouControlPainter.StripTags(text);
        IReadOnlyList<string> lines = maxWidth > 1f
            ? _renderer.WrapText(plain, maxWidth, px)
            : plain.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        float maxW = 0f;
        for (int i = 0; i < lines.Count; i++)
            maxW = MathF.Max(maxW, _renderer.MeasureText(lines[i], px));

        return (lines, new(maxW, MathF.Max(lineH, lines.Count * lineH)));
    }

    /// <summary>
    /// Measures <paramref name="text"/> (stripping inline <c>#RRGGBB</c> tags) wrapped to <paramref name="wrapWidth"/> at pixel size
    /// <paramref name="px"/>, an edit box's <paramref name="typed"/> text with its spaces kept.
    /// </summary>
    UiPainter.TextSize MeasureAtPixels(string text, float wrapWidth, float px, bool typed = false)
    {
        float lineH = _renderer.LineHeight(px);
        if (string.IsNullOrEmpty(text)) return new(0f, lineH);

        string plain = MeitouControlPainter.StripTags(text);
        IReadOnlyList<string> lines = wrapWidth > 1f
            ? typed ? _renderer.WrapEditText(plain, wrapWidth, px) : _renderer.WrapText(plain, wrapWidth, px)
            : plain.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        float maxW = 0f;
        for (int i = 0; i < lines.Count; i++)
            maxW = MathF.Max(maxW, _renderer.MeasureText(lines[i], px));

        return new(maxW, MathF.Max(lineH, lines.Count * lineH));
    }

    /// <summary>
    /// Returns the character index under <paramref name="p"/> for an edit box painted by <see cref="MeitouControlPainter"/>, or null if none.
    /// </summary>
    public int? EditCaretAt(Vector2 p, UiRect? within = null, bool preferFocused = false) =>
        _controlPainter.EditCaretAt(p, within, preferFocused);

    /// <summary>
    /// Completes the native Meitou UI input frame after all layers have drawn.
    /// </summary>
    public void EndFrame() => _input.EndFrame();

    #endregion

    #region Input Routing

    /// <summary>Returns whether <paramref name="p"/> lies inside any native Meitou HUD dock, panel, frontend dialog, or active build gizmo.</summary>
    public bool Contains(Vector2 p) => EditOverlay.Active || _frontendDialogActive || _input.Contains(p) || _buildWindow.PointerOverGizmo;

    /// <summary>
    /// Returns whether <paramref name="p"/> lies inside the overlay layer (open floating windows, mod panels, frontend dialogs, or HUD Edit Mode).
    /// </summary>
    public bool ContainsOverlay(Vector2 p) => EditOverlay.Active || _frontendDialogActive || _input.ContainsOverlay(p);

    /// <summary>
    /// Commits any active inline label edit so an outside click on another window releases keyboard focus.
    /// </summary>
    public void CommitEdit() => _input.CommitEdit();

    /// <summary>
    /// The squad dock member whose portrait was drawn under screen point <paramref name="p"/> last frame; null over none, or where the overlay
    /// layer (floating mod panels, Edit Mode) covers it.
    /// </summary>
    public Simulation.CharacterId? SquadMemberAt(Vector2 p) => ContainsOverlay(p) ? null : _squad.MemberAt(p);

    /// <summary>
    /// Feeds a mouse press; returns true if consumed by the native HUD, frontend dialog, or build gizmo.
    /// </summary>
    public bool MouseDown(MouseButton button, Vector2 p, bool shift, bool ctrl)
    {
        if (button == MouseButton.Left && _lastPlayer is { } lp && lp.Chat.ChannelsPopupOpen && !_chat.ContainsPopup(p))
        {
            lp.Chat.ChannelsPopupOpen = false;
            _chat.ClosePopupIfOutside(p);
        }

        if (button == MouseButton.Left && !EditOverlay.Active && !_frontendDialogActive && !_input.Contains(p)
            && _buildWindow.TryStartGizmoDrag(p))
            return true;

        return _input.OnMouseDown(button, p, shift, ctrl, forceConsume: EditOverlay.Active || _frontendDialogActive);
    }

    /// <summary>Feeds a mouse move.</summary>
    public void MouseMove(Vector2 p) => _input.OnMouseMove(p);

    /// <summary>Feeds a mouse release; returns true if consumed by the native HUD or build gizmo.</summary>
    public bool MouseUp(MouseButton button, Vector2 p, bool shift)
    {
        if (button == MouseButton.Left && _buildWindow.TryEndGizmoDrag()) return true;
        return _input.OnMouseUp(button, p, shift);
    }

    /// <summary>Feeds a mouse wheel scroll; returns true if consumed by a native HUD scroll well or active modal frontend dialog.</summary>
    public bool Wheel(Vector2 p, float steps)
    {
        bool consumed = _input.OnWheel(p, steps);
        return consumed || _frontendDialogActive;
    }

    /// <summary>Feeds a key press; handles frontend modal dialogs, Edit Mode, gizmo drag cancel, Esc-closable mod panels, inline editing, and Tab focus.</summary>
    public bool KeyDown(Key key, bool ctrl, bool shift)
    {
        if (_frontendDialogActive && _lastPlayer is { } player)
        {
            if (player.FaithfulScreens.IsOpen("message"))
            {
                if (key == Key.Escape)
                {
                    _input.CancelEdit();
                    player.Frontend.HandleFrontendAction(new("message", player.Frontend.CancelButton, player.Frontend.CancelButton));
                    return true;
                }

                if (key == Key.Enter)
                {
                    _input.CommitEdit();
                    player.Frontend.HandleFrontendAction(new("message", "ButtonA", "ButtonA"));
                    return true;
                }

                return _input.OnKey(key, ctrl, shift);
            }

            if (player.FaithfulScreens.IsOpen("file")
                && _importCharacterDialog.HandleKey(player, _input, key))
                return true;

            if (player.FaithfulScreens.IsOpen("dialogue"))
                return _input.OnKey(key, ctrl, shift);

            if ((player.FaithfulScreens.IsOpen("load") || player.FaithfulScreens.IsOpen("import") || player.FaithfulScreens.IsOpen("save"))
                && _loadDialog.HandleKey(player, _input, key))
                return true;

            if (player.FaithfulScreens.IsOpen("new-game")
                && _newGameDialog.HandleKey(player, _input, key))
                return true;

            if (player.MultiplayerDialog.Joins?.QueueState is not null && _joinQueueWindow.HandleKey(player, key)) return true;
            if (player.MultiplayerDialog.IsOpen && _multiplayerWindow.HandleKey(player, _input, key)) return true;
            if (player.HostMenu.IsOpen && _hostMenuWindow.HandleKey(player, _input, key)) return true;
            if (player.Players.IsOpen && _playersWindow.HandleKey(player, _input, key)) return true;
            if (player.TitlesWindow.IsOpen && _titlesWindow.HandleKey(player, key)) return true;
            if (player.HubWindow.IsOpen && _hubWindow.HandleKey(player, key)) return true;
            if (player.ArenaWindow.IsOpen && _arenaWindow.HandleKey(player, _input, key)) return true;
            if (player.Motd.IsOpen && _motdWindow.HandleKey(player, key)) return true;
            if (player.RulesPrompt.IsOpen && _rulesWindow.HandleKey(player, _input, key)) return true;
            if (player.Warning.IsOpen && _warningWindow.HandleKey(player, _input, key)) return true;

            if (key == Key.Escape && player.FaithfulScreens.IsOpen("menu")) return false;
            if (_input.OnKey(key, ctrl, shift)) return true;
            return true;
        }

        if (EditOverlay.Active && key == Key.Escape)
        {
            EditOverlay.Cancel(Layout);
            return true;
        }

        if (key == Key.Escape && _buildWindow.TryCancelGizmoDrag()) return true;
        if (key == Key.Escape && ModHost.CloseTopPanelOnEscape()) return true;
        if (key == Key.Escape && !_input.CapturesKeyboard && _lastPlayer is { } escChat && escChat.Chat.ChannelsPopupOpen)
        {
            escChat.Chat.ChannelsPopupOpen = false;
            return true;
        }
        if (key == Key.Escape && !_input.CapturesKeyboard && _lastPlayer is { } escPlayer
            && escPlayer.FaithfulScreens.OpenIds is [.., DevTools.DebugRelationsLayout.Screen])
        {
            escPlayer.RelationsEditor.Close();
            return true;
        }
        return _input.OnKey(key, ctrl, shift);
    }

    /// <summary>Feeds typed characters into inline editable labels.</summary>
    public bool TextInput(char ch) => _input.OnText(ch);

    #endregion

    #region Helpers

    /// <summary>
    /// The screen box a fixed-size dock takes at <paramref name="placement"/>, empty while it is hidden. The inspector's counts whether or not it
    /// has a subject, so the squad dock beside it does not shift when it shows (<see cref="SquadDock.Draw"/>).
    /// </summary>
    static UiRect PlacedBox(HudDockPlacement placement, int width, int height, float baseScale, float logicalW, float logicalH) =>
        placement.Visible ? placement.ResolveRect(width, height, logicalW, logicalH, baseScale) : default;

    /// <summary>
    /// The inspector's box in HUD Edit Mode: where it is drawn, else, with nothing selected to show, where it would be at its placement and resolved
    /// height, so it can still be moved and resized to its real size.
    /// </summary>
    UiRect InspectorEditBounds(HudDockPlacement placement, int width, int height, float baseScale) =>
        _inspector.LastBounds.Width > 0
            ? _inspector.LastBounds
            : PlacedBox(placement, width, height, baseScale, InspectorDock.LogicalWidth, InspectorDock.ResolvedHeight(placement, height, baseScale));

    /// <summary>
    /// Cubic ease-out curve for smooth HUD slide transitions.
    /// </summary>
    static float EaseOutCubic(float t)
    {
        float inv = 1f - Math.Clamp(t, 0f, 1f);
        return 1f - inv * inv * inv;
    }

    /// <summary>
    /// The scale of a floating window that follows the HUD: <paramref name="baseScale"/> (<see cref="ComputeBaseScale"/>), less where the
    /// viewport is too small for the window (<paramref name="fit"/>: the room over the window's logical size), never below
    /// <paramref name="floor"/>. No fixed upper limit: the base scale grows with the framebuffer's pixels (a 4K or Retina screen, a larger
    /// Interface scale), and a window capped at a number comes out smaller than the HUD round it.
    /// </summary>
    internal static float WindowScale(float baseScale, float fit, float floor) => MathF.Max(floor, MathF.Min(baseScale, fit));

    /// <summary>
    /// Computes the responsive base HUD scale from framebuffer resolution and user <c>UiScale</c>.
    /// At 1920x1080 with <c>uiScale = 1</c> this evaluates to <c>1.11</c>, scaling smoothly at 1440p/4K and smaller viewports.
    /// </summary>
    internal static float ComputeBaseScale(int width, int height, float userScale)
    {
        float auto = MathF.Min(width / 1920f, height / 1080f) * 1.11f;
        return Math.Clamp(auto * Math.Clamp(userScale, 0.7f, 1.6f), 0.65f, 2.25f);
    }

    /// <summary>
    /// Computes the text size multiplier from the user's <c>Font size</c> setting (<c>1</c> at <see cref="KenshiFontSize.DefaultSetting"/>).
    /// </summary>
    static float ComputeFontScale(float fontSize) =>
        Math.Clamp(1f + (fontSize - KenshiFontSize.DefaultSetting) * 0.035f, 0.70f, 1.60f);

    /// <summary>Creates a default v12 <see cref="HudLayoutConfig"/>.</summary>
    static HudLayoutConfig CreateDefaultLayout()
    {
        var cfg = new HudLayoutConfig();
        cfg.ApplyBuiltInPreset("Default");
        return cfg;
    }

    /// <summary>
    /// Builds modular HUD Edit Mode option lists for each built-in dock and appends any mod-registered options targeting them.
    /// </summary>
    void RebuildBuiltInDockOptions()
    {
        _inspectorOptions.Clear();
        _squadOptions.Clear();
        _commandOptions.Clear();
        _outpostOptions.Clear();
        _bannersOptions.Clear();
        _pausedBannerOptions.Clear();
        _chatOptions.Clear();
        _feedbackOptions.Clear();

        if (Config is { } cfg)
        {
            _inspectorOptions.Add(MeitouDockOption.Toggle(
                "bar-style",
                Loc.Tr("Rib cage"),
                Loc.Tr("Choose the classic rib-cage overlay or crisp clean health bars in the Left Inspector."),
                () => !string.Equals(cfg.HudBarStyle, "clean", StringComparison.OrdinalIgnoreCase),
                rib => cfg.HudBarStyle = rib ? "cage" : "clean",
                onLabel: Loc.Tr("Rib cage"),
                offLabel: Loc.Tr("Clean bars")));

            _inspectorOptions.Add(MeitouDockOption.Toggle(
                "bar-colours",
                Loc.Tr("Bar colours: Paper"),
                Loc.Tr("The Left Inspector's health bars: the game's paper bars, or flat colours (green flesh, blue robotic limbs, amber hunger)."),
                () => string.Equals(cfg.HudBarColours, "colour", StringComparison.OrdinalIgnoreCase),
                colour => cfg.HudBarColours = colour ? "colour" : "paper",
                onLabel: Loc.Tr("Bar colours: Colour"),
                offLabel: Loc.Tr("Bar colours: Paper")));

            _inspectorOptions.Add(MeitouDockOption.Toggle(
                "katana-decor",
                Loc.Tr("Katana"),
                Loc.Tr("Decorative katana motif seated on the Left Inspector parchment header."),
                () => cfg.HudKatanaDecor,
                on => cfg.HudKatanaDecor = on));

            _inspectorOptions.Add(MeitouDockOption.Toggle(
                "stat-hairlines",
                Loc.Tr("XP hairlines"),
                Loc.Tr("Show thin XP progress hairlines beneath character combat stats."),
                () => cfg.HudStatHairlines,
                on => cfg.HudStatHairlines = on));

            _inspectorOptions.Add(MeitouDockOption.Toggle(
                "effective-stats",
                Loc.Tr("Effective stats"),
                Loc.Tr("Shows final modified stat totals in the character inspector (matching original Kenshi) instead of base trained levels."),
                () => cfg.HudEffectiveStats,
                on => cfg.HudEffectiveStats = on));

            _squadOptions.Add(MeitouDockOption.Toggle(
                "squad-bg",
                Loc.Tr("Frameless"),
                Loc.Tr("Solid rust plate behind portraits or frameless floating portraits."),
                () => !string.Equals(cfg.HudSquadBackground, "solid", StringComparison.OrdinalIgnoreCase),
                frameless => cfg.HudSquadBackground = frameless ? "frameless" : "solid",
                onLabel: Loc.Tr("Frameless"),
                offLabel: Loc.Tr("Solid plate")));

            _squadOptions.Add(MeitouDockOption.Cycle(
                "squad-tabs",
                Loc.Tr("Place squad tabs above or below portraits, or use a compact stepper pill."),
                () => cfg.HudSquadTabs switch
                {
                    "top" => Loc.Tr("Tabs top"),
                    "stepper" => Loc.Tr("Stepper"),
                    _ => Loc.Tr("Tabs bottom"),
                },
                () => cfg.HudSquadTabs = cfg.HudSquadTabs switch
                {
                    "bottom" => "top",
                    "top" => "stepper",
                    _ => "bottom",
                }));

            _squadOptions.Add(MeitouDockOption.Cycle(
                "squad-align",
                Loc.Tr("Align squad portraits to the left, center, or right inside the squad bar."),
                () => cfg.HudSquadAlign switch
                {
                    "left" => Loc.Tr("Align left"),
                    "right" => Loc.Tr("Align right"),
                    _ => Loc.Tr("Align center"),
                },
                () => cfg.HudSquadAlign = cfg.HudSquadAlign switch
                {
                    "left" => "center",
                    "center" => "right",
                    _ => "left",
                }));

            _squadOptions.Add(MeitouDockOption.Cycle(
                "squad-valign",
                Loc.Tr("Align squad portraits to the top, middle, or bottom inside the squad bar."),
                () => cfg.HudSquadVAlign switch
                {
                    "top" => Loc.Tr("Align top"),
                    "bottom" => Loc.Tr("Align bottom"),
                    _ => Loc.Tr("Align middle"),
                },
                () => cfg.HudSquadVAlign = cfg.HudSquadVAlign switch
                {
                    "top" => "center",
                    "center" => "bottom",
                    _ => "top",
                }));

            _squadOptions.Add(MeitouDockOption.Cycle(
                "squad-edges",
                Loc.Tr("Control portrait edges: smooth fade, hard cut-off, or overflow beyond the tile."),
                () => cfg.HudSquadPortraitEdge switch
                {
                    "clip" => Loc.Tr("Edges: Hard"),
                    "overflow" => Loc.Tr("Edges: Overflow"),
                    _ => Loc.Tr("Edges: Fade"),
                },
                () => cfg.HudSquadPortraitEdge = cfg.HudSquadPortraitEdge switch
                {
                    "fade" => "clip",
                    "clip" => "overflow",
                    _ => "fade",
                }));

            _squadOptions.Add(MeitouDockOption.Toggle(
                "squad-status-icons",
                Loc.Tr("Status icons"),
                Loc.Tr("Show injury cross and sleep icons on squad portraits."),
                () => cfg.HudSquadStatusIcons,
                on => cfg.HudSquadStatusIcons = on));

            _squadOptions.Add(MeitouDockOption.Toggle(
                "squad-two-row-normal",
                Loc.Tr("Two-row portraits"),
                Loc.Tr("Keep normal portrait sizes across two rows for larger squads when enough space fits."),
                () => cfg.HudSquadTwoRowNormal,
                on => cfg.HudSquadTwoRowNormal = on));

            _squadOptions.Add(MeitouDockOption.Toggle(
                "squad-vignette",
                Loc.Tr("Vignette"),
                Loc.Tr("Subtle dark gradient behind the bottom HUD docks for contrast over bright sand."),
                () => cfg.HudVignette,
                on => cfg.HudVignette = on,
                isVisible: () => !string.Equals(cfg.HudSquadBackground, "solid", StringComparison.OrdinalIgnoreCase)));

            _commandOptions.Add(MeitouDockOption.Cycle(
                "run-speed-labels",
                Loc.Tr("How the HUD's run speed control shows Walk, Jog, Run and Group: the icon and the name, the icon only, or the name only."),
                () => Loc.Tr("Run speed: {1}", cfg.RunSpeedLabels switch
                {
                    RunSpeedLabelMode.IconOnly => Loc.Tr("Icon only"),
                    RunSpeedLabelMode.TextOnly => Loc.Tr("Text only"),
                    _ => Loc.Tr("Icon and text"),
                }),
                () => cfg.RunSpeedLabels = cfg.RunSpeedLabels switch
                {
                    RunSpeedLabelMode.IconAndText => RunSpeedLabelMode.IconOnly,
                    RunSpeedLabelMode.IconOnly => RunSpeedLabelMode.TextOnly,
                    _ => RunSpeedLabelMode.IconAndText,
                }));
        }

        _inspectorOptions.Add(MeitouDockOption.Cycle(
            "inspector-default-height",
            Loc.Tr("Reset the inspector to its default height."),
            () => Loc.Tr("Default height"),
            () => Layout.GetOrCreate(HudLayoutConfig.LeftInspectorId).Height = null,
            isVisible: () => Layout.GetOrCreate(HudLayoutConfig.LeftInspectorId).Height is not null));

        _squadOptions.Add(MeitouDockOption.Cycle(
            "squad-auto-size",
            Loc.Tr("Reset the squad bar size to fit the current squad automatically."),
            () => Loc.Tr("Auto size"),
            () =>
            {
                var p = Layout.GetOrCreate(HudLayoutConfig.SquadId);
                p.Width = null;
                p.Height = null;
            },
            isVisible: () =>
            {
                var p = Layout.GetOrCreate(HudLayoutConfig.SquadId);
                return p.Width is not null || p.Height is not null;
            }));

        _outpostOptions.Add(MeitouDockOption.Toggle(
            "outpost-collapsed",
            Loc.Tr("Expanded"),
            Loc.Tr("Start the outpost panel expanded or collapsed."),
            () => !Layout.GetOrCreate(HudLayoutConfig.OutpostId).Collapsed,
            expanded => Layout.GetOrCreate(HudLayoutConfig.OutpostId).Collapsed = !expanded,
            onLabel: Loc.Tr("Expanded"),
            offLabel: Loc.Tr("Collapsed")));

        ModHost.AppendExtraDockOptions(HudLayoutConfig.LeftInspectorId, _inspectorOptions);
        ModHost.AppendExtraDockOptions(HudLayoutConfig.SquadId, _squadOptions);
        ModHost.AppendExtraDockOptions(HudLayoutConfig.RightCommandId, _commandOptions);
        ModHost.AppendExtraDockOptions(HudLayoutConfig.OutpostId, _outpostOptions);
        ModHost.AppendExtraDockOptions(HudLayoutConfig.BannersId, _bannersOptions);
        ModHost.AppendExtraDockOptions(HudLayoutConfig.PausedBannerId, _pausedBannerOptions);
        ModHost.AppendExtraDockOptions(HudLayoutConfig.ChatId, _chatOptions);
        ModHost.AppendExtraDockOptions(HudLayoutConfig.FeedbackButtonId, _feedbackOptions);
    }

    #endregion

    /// <summary>Releases GPU resources.</summary>
    public void Dispose()
    {
        _loadDialog.Dispose();
        _modImages.Dispose();
        _renderer.Dispose();
    }
}
