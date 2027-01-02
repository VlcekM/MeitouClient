using System.Globalization;
using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Editor;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Editing;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;
using EngineKey = Meitou.Game.Host.Input.Key;

namespace Meitou.Game;

/// <summary>
/// The interface's MyGUI side: loading the original's layouts and screens, binding and arranging the HUD each frame, and the keys, clicks, text and
/// wheel the screens take.
/// </summary>
sealed partial class PlayerInterface
{
    #region Interface state

    /// <summary>
    /// The information panel is extended (the <c>extendedstats</c> action).
    /// </summary>
    internal bool InfoExpanded;
    /// <summary>
    /// Told the panel's new state at each press of its ^ button, to keep it for the next start (<see cref="UserConfig.KeepInfoPanel"/>).
    /// </summary>
    internal Action<bool>? InfoExpandedChanged;
    /// <summary>
    /// The original's HUD, <c>Kenshi_MainPanel.layout</c> expanded.
    /// </summary>
    internal MyGuiLayout FaithfulHud = null!;
    /// <summary>
    /// The original's MyGUI resources (<c>kenshi_init.xml</c>, the fonts).
    /// </summary>
    internal MyGuiResources UiResources = new();
    /// <summary>
    /// The UI extensions' host (<see cref="RegisterUiExtension"/>).
    /// </summary>
    readonly UiHost _uiHost = new();
    /// <summary>
    /// The interface's own UI extension's registration, removed in <see cref="DisposeUi"/>.
    /// </summary>
    IDisposable? _uiRegistration;
    /// <summary>
    /// Paints the arranged controls in <see cref="UiMode.Faithful"/>; created lazily when Faithful mode is active and disposed when switching
    /// to <see cref="UiMode.Meitou"/>.
    /// </summary>
    internal UiPainter? UiPainter;
    /// <summary>
    /// Gives a native HUD's mod host the code mods' registrations (<see cref="Modding.ModContext.MeitouUi"/>), set by
    /// <see cref="ConnectModHud"/>; null without code mods.
    /// </summary>
    Action<Ui.Hud.ModHudHost>? _connectModHud;

    /// <summary>
    /// Shared GPU store for UI textures, async file icons, rendered icons, and mouse pointers (always alive between <see cref="CreateUiPainter"/>
    /// and <see cref="DisposeUi"/> regardless of <see cref="UiMode"/>).
    /// </summary>
    internal UiTextureStore? UiTextures { get; private set; }

    /// <summary>
    /// Overlay and asset resolver retained from <see cref="CreateUiPainter"/> so <see cref="UiPainter"/> can be created lazily on toggle to
    /// <see cref="UiMode.Faithful"/>.
    /// </summary>
    DebugOverlay? _uiOverlay;
    Func<string, string?>? _uiResolve;
    /// <summary>
    /// The settings panel is open: the world pauses (<see cref="UpdateMenuPause"/>).
    /// </summary>
    internal bool SettingsOpen;

    /// <summary>
    /// The game HUD is hidden while the Settings window is docked on the Graphics tab so the live world shows unobstructed.
    /// </summary>
    internal bool HideHudForSettings;

    /// <summary>
    /// Closes the settings panel (the original's options panel) for Esc's close-all; set by the panel when it opens.
    /// </summary>
    /// <summary>
    /// Opens the settings menu (set by <see cref="Host.SettingsLink"/>; used by Escape in Meitou mode).
    /// </summary>
    internal Action? OpenOptions;

    /// <summary>
    /// Closes the settings menu when Esc runs close-all.
    /// </summary>
    internal Action? CloseOptions;
    /// <summary>
    /// The original's screens (the windows of <see cref="FaithfulScreenFiles"/>), made in <see cref="LoadUi"/>.
    /// </summary>
    internal MyGuiScreenHost FaithfulScreens = null!;
    /// <summary>
    /// An action of the screens for the host (save, load, new game, the options and exit buttons).
    /// </summary>
    public event Action<MyGuiEvent>? ScreenAction;
    /// <summary>
    /// Built-in Lua HUD overlay binder, attached when KenshiLua mods are active.
    /// </summary>
    internal Action<UiBindings>? LuaHudBind;
    /// <summary>
    /// Built-in Lua HUD overlay event handler, attached when KenshiLua mods are active.
    /// </summary>
    internal Action<MyGuiEvent>? LuaHudEvent;
    /// <summary>
    /// Built-in Lua key-down listener, attached when KenshiLua mods are active.
    /// </summary>
    internal Action<Key>? LuaKeyDown;

    /// <summary>
    /// Code mods' character stats panel content contributors (<see cref="Modding.ModContext.AddStatsContent"/>).
    /// </summary>
    internal Modding.ModStatsExtensions? ModStats;

    /// <summary>
    /// The interface style, Faithful (the original's layouts) or Meitou.
    /// </summary>
    public UiMode UiMode { get; set; }

    /// <summary>
    /// The painter the settings panel draws with.
    /// </summary>
    internal UiPainter? SettingsPainter => UiPainter;

    /// <summary>
    /// The viewed floor of the interior view (the host's): read for the HUD's floor text, stepped by its arrows, and bounded by the active open
    /// buildings' floor range.
    /// </summary>
    public (Func<int> Get, Action<int> Step, Func<(int Min, int Max)> Bounds)? Floor { get; set; }

    /// <summary>
    /// The interface is drawn and takes input (F7 and the cinema's clean picture hide it).
    /// </summary>
    public bool UiVisible { get; set; } = true;
    /// <summary>
    /// The seasonal scene temporarily overrides the regular main menu style, independently of <see cref="UiMode"/>.
    /// </summary>
    public bool MeitouMainMenu
    {
        get => field || Title.TitleSpots.ChristmasMenu(Session.ChristmasMask?.Invoke() ?? 0);
        set;
    } = true;

    /// <summary>
    /// The share of the screen under fully opaque controls in the last drawn UI frame (<see cref="UiPainter.OpaqueCoverage"/>); 0 without a painter.
    /// </summary>
    /// <summary>
    /// The native GPU Meitou HUD composer (<see cref="UiMode.Meitou"/>); null until <see cref="CreateUiPainter"/> runs.
    /// </summary>
    internal Ui.Hud.HudComposer? HudComposer { get; private set; }

    /// <summary>
    /// Whether the native GPU Meitou HUD is active in place of the MyGUI HUD layout.
    /// </summary>
    internal bool NativeMeitouHud => UiMode == UiMode.Meitou && HudComposer is not null;

    /// <summary>
    /// The fraction of the viewport covered by opaque UI plates and widgets.
    /// </summary>
    public float OpaqueUiCoverage => Math.Clamp((UiPainter?.OpaqueCoverage ?? 0f) + (NativeMeitouHud ? HudComposer!.OpaqueCoverage : 0f), 0f, 1f);

    /// <summary>
    /// The controls this frame, arranged (<see cref="ArrangeUi"/>).
    /// </summary>
    internal IReadOnlyList<UiControl> UiFrame => ArrangeUi();

    /// <summary>
    /// Opens or closes the settings panel, ending an inventory drag, and pauses the world while it is open.
    /// </summary>
    internal void SetSettingsOpen(bool value)
    {
        SettingsOpen = value;
        if (value) InventoryWindows.CancelInventoryDrag();
        UpdateMenuPause();
    }

    /// <summary>
    /// Raises <see cref="ScreenAction"/> for a feature class (an event is raised only by its own type).
    /// </summary>
    internal void RaiseScreenAction(MyGuiEvent e) => ScreenAction?.Invoke(e);

    #endregion

    #region Loading and binding

    /// <summary>
    /// The roster's name texts' keys (<c>squad.0.name</c> to <c>squad.7.name</c>), made once.
    /// </summary>
    static readonly string[] RosterNameKeys = [.. Enumerable.Range(0, 8).Select(i => $"squad.{i}.name")];

    /// <summary>
    /// The character editor's screen id.
    /// </summary>
    internal const string EditorScreen = "editor";

    /// <summary>
    /// The share of the screen's width from which a panel of the HUD's bottom belongs to its right group: the floor, speed, time, shortcut and orders
    /// panels (Kenshi_MainPanel.layout) lie past it, the information, medical and squad panels before it.
    /// </summary>
    const float RightHudPanels = 0.66f;

    /// <summary>
    /// The original layouts the faithful mode opens as screens: id, layout file, modal.
    /// </summary>
    internal static readonly (string Id, string File, bool Modal)[] FaithfulScreenFiles =
    [
        ("inventory", "Kenshi_InventoryCharacterWindow", false), ("stats", "Kenshi_StatsWindow", false),
        ("overview", "Kenshi_OverviewWindow", false), ("menu", "Kenshi_MainMenuPopupPanel", true),
        ("title", "Kenshi_MainMenu", true), ("new-game", "Kenshi_NewGamePanel", true),
        ("save", "Kenshi_SaveGamePanel", true),
        ("load", "Kenshi_LoadGamePanel", true), ("import", "Kenshi_ImportGamePanel", true), ("message", "Kenshi_MessageBox", true),
        ("bag", "Kenshi_InventoryGenericFixedWindow", false), ("loot", "Kenshi_InventoryCharacterWindow", false),
        ("loot-bag", "Kenshi_InventoryGenericFixedWindow", false), ("limbs", "Kenshi_LimbReplacementWindow", false),
        ("trader", "Kenshi_InventoryTraderWindow", false),
        ("building", "Kenshi_GenericBuildingWindow", false), ("bench", "Kenshi_InventoryResearchWindow", false),
        ("storage", "Kenshi_InventoryGenericWindow", false), ("building-own", "Kenshi_GenericBuildingWindow", false),
        ("bench-own", "Kenshi_InventoryResearchWindow", false), ("storage-own", "Kenshi_InventoryGenericWindow", false),
        ("build", "Kenshi_BuildWindow", false), ("editor", "Kenshi_CharacterEditor", true), ("dialogue", "Kenshi_ConversationPanel", true),
        ("file", "Kenshi_OpenSaveFileDialog", true), ("prospect", "Kenshi_ProspectingWindow", false), ("tutorials", "Kenshi_TutorialsWindow", false),
        ("leveleditor", "Kenshi_LevelEditor", false),
        (TradeWindows.CharacterTradeScreen, "Kenshi_CharacterSelectionWindow", false),
    ];

    /// <summary>
    /// Loads the original's interface: the catalog's help texts, the palette, the resources, the HUD and every screen's layout, and registers the
    /// interface's actions.
    /// </summary>
    public void LoadUi(UiMode mode, Func<string, string?> resolve)
    {
        resolve = ModLayouts.Over(resolve);
        UiMode = mode;
        UiResolve = resolve;
        var template = PotTemplate.Read(resolve("locale/en_GB/LC_MESSAGES/main.pot")
            ?? (Content.GameInstall.Locate() is { } install ? Path.Combine(install.Root, "locale/en_GB/LC_MESSAGES/main.pot") : null));
        AdvancedOptions.AdvancedHelpCatalog = NewGameHelpCatalog.From(template);
        StatsWindow.StatHelp = StatHelpCatalog.From(template);
        TutorialWindow.TutorialTexts = TutorialCatalog.From(template);
        MyGuiColours.LoadPalette(resolve("kenshi_colours.xml"));
        UiResources = MyGuiResources.Load("kenshi_init.xml", resolve, "kenshi_fonts.xml");
        var mainPanelFile = resolve("Kenshi_MainPanel.layout") ?? throw new FileNotFoundException("Kenshi_MainPanel.layout not found.");
        var mainPanel = MyGuiReader.ReadLayout(mainPanelFile);
        FaithfulHud = MyGuiTemplates.Expand(mainPanel, UiResources);
        FactionWindow.RelationsLineLayout = ExpandedLayout(resolve, "Kenshi_FactionRelationsLine.layout");
        OrdersPanel.OrdersRowLayout = ExpandedLayout(resolve, "Kenshi_OrdersPanelOrder.layout");
        SquadWindows.SquadBoxLayout = ExpandedLayout(resolve, "Kenshi_SquadBox.layout");
        MessageRoller.MessageLayout = ExpandedLayout(resolve, "Kenshi_MessagePanel.layout");
        StealthView.TaskBarLayout = ExpandedLayout(resolve, "Kenshi_ProgressBarPanel.layout");
        TutorialWindow.TutorialPanelLayout = ExpandedLayout(resolve, "Kenshi_TutorialPanel.layout");
        TutorialWindow.TutorialLineLayout = ExpandedLayout(resolve, "Kenshi_TutorialTooltipPanel.layout");
        MessageRoller.MessageClient = MessageRoller.MessageLayout?.Widgets
            .FirstOrDefault(w => w.Properties.GetValueOrDefault("CaptionOwner") == "MessageTextBox")?.Name;
        FaithfulScreens = new(UiResources)
        {
            ClipboardReader = () => ClipboardRead?.Invoke(),
            ClipboardWriter = text => ClipboardWrite?.Invoke(text),
            CaretAt = p => (NativeMeitouHud ? HudComposer!.EditCaretAt(p) : null) ?? UiPainter?.EditCaretAt(p),
            CaretAtBox = (p, within, preferFocused) =>
                (NativeMeitouHud ? HudComposer!.EditCaretAt(p, within, preferFocused) : null) ?? UiPainter?.EditCaretAt(p, within, preferFocused),
        };
        var advancedLayout = MyGuiReader.ReadLayout(resolve("Kenshi_AdvancedOptionsWindow.layout")
            ?? throw new FileNotFoundException("Kenshi_AdvancedOptionsWindow.layout"));
        foreach (var (id, file, modal) in FaithfulScreenFiles)
        {
            var layout = MyGuiReader.ReadLayout(resolve(file + ".layout") ?? throw new FileNotFoundException(file));
            if (id is "new-game" or "import") layout = AdvancedOptions.WithAdvancedPanel(layout, advancedLayout);
            if (id == "load") layout = FrontendScreens.WithSaveFilter(layout);
            if (id == "title") layout = Multiplayer.MultiplayerLayouts.WithTitleButton(layout);
            if (id == "menu") layout = Multiplayer.MultiplayerLayouts.WithMenuButton(layout);
            if (id == "editor")
            {
                layout = Editor.CharacterEditorPanel.WithShapesButton(layout);
                (CharacterEditor.EditorLayout, CharacterEditor.EditorRowsShape) = (layout, "");
            }
            if (id == "inventory") TradeWindows.CharacterInventoryLayout = layout;
            if (id == "bag") InventoryWindows.BagLayout = layout;
            if (id == "leveleditor") layout = LevelEditorPanel.LevelEditorBar(layout);
            FaithfulScreens.Register(id, layout, modal, centreRoot: id is "file");
        }
        TradeWindows.AnimalInventoryLayout = resolve("Kenshi_InventoryAnimalWindow.layout") is { } animalWindow
            ? MyGuiReader.ReadLayout(animalWindow) : null;
        TradeWindows.CharacterRowLayout = ExpandedLayout(resolve, "Kenshi_CharacterSelectionBox.layout");

        // The title's start, load and import windows leave its buttons live (the original's title windows are not modal): another button replaces
        // them.
        FaithfulScreens.PassThrough = id => id is "new-game" or "load" or "import" && FaithfulScreens.IsOpen("title");
        FaithfulScreens.RegisterPanel(TownPanel.TownScreen, TownPanel.TownPanelLayout(mainPanel));
        FaithfulScreens.Register(BugReport.Screen, Multiplayer.MultiplayerLayouts.BugReport(), modal: true);
        FaithfulScreens.Register(HelpWindow.Screen, Multiplayer.MultiplayerLayouts.Help(), modal: true);
        FaithfulScreens.Register(FeedbackPanel.FeedbackScreen, Multiplayer.MultiplayerLayouts.Review(), modal: true);
        FaithfulScreens.Register(Multiplayer.MultiplayerLayouts.DialogScreen,
            AdvancedOptions.WithAdvancedPanel(Multiplayer.MultiplayerLayouts.Dialog(), advancedLayout), modal: true);
        FaithfulScreens.Register(Multiplayer.MultiplayerLayouts.HostScreen, Multiplayer.MultiplayerLayouts.HostMenu(), modal: true);
        FaithfulScreens.Register(Multiplayer.MultiplayerLayouts.PlayersScreen, Multiplayer.MultiplayerLayouts.Players(), modal: true);
        FaithfulScreens.Register(Multiplayer.ArenaWindow.Screen, Multiplayer.MultiplayerLayouts.Arena(), modal: true);
        FaithfulScreens.Register(Multiplayer.HubWindow.Screen, Multiplayer.MultiplayerLayouts.Hub(), modal: true);
        FaithfulScreens.Register(Multiplayer.TitlesWindow.Screen, Multiplayer.MultiplayerLayouts.Titles(), modal: true);
        FaithfulScreens.Register(Multiplayer.TicketWindow.Screen, Multiplayer.MultiplayerLayouts.Tickets(), modal: true);
        FaithfulScreens.Register(Multiplayer.MultiplayerLayouts.MotdScreen, Multiplayer.MultiplayerLayouts.Motd(), modal: true);
        FaithfulScreens.Register(Multiplayer.MultiplayerLayouts.WarningScreen, Multiplayer.MultiplayerLayouts.Warning(), modal: true);
        FaithfulScreens.Register(Multiplayer.MultiplayerLayouts.RulesScreen, Multiplayer.MultiplayerLayouts.ServerRules(), modal: true);
        FaithfulScreens.Register(ExchangeWindow.ScreenId, ExchangeWindow.Layout(), modal: false);
        FaithfulScreens.Register(DismantleStashWindow.ScreenId, DismantleStashWindow.Layout(), modal: false);
        FaithfulScreens.Register(Building.ShopSignPicker.ScreenId, Multiplayer.MultiplayerLayouts.ShopSignPicker(), modal: false);
        FeedbackPanel.ButtonLayout = MyGuiTemplates.Expand(FeedbackPanel.FeedbackButtonLayout(), UiResources);
        FaithfulScreens.Follow("bag", "inventory");   // the bag window is married to the inventory, opened and closed by OPEN BAG only
        FaithfulScreens.Follow("loot-bag", "loot");
        FaithfulScreens.Activated += ScreenRouter.FaithfulAction;
        _uiHost.Diagnostic += d => Console.Error.WriteLine($"ui        {d.Extension} {d.Operation}: {d.Error.Message}");
        _uiHost.Measurer = MeasureCaption;
        _uiRegistration = _uiHost.Register(new PlayerUiExtension(ExecuteUiAction));
    }

    /// <summary>
    /// <paramref name="text"/>'s size as an overlay node's caption in <paramref name="font"/> at text scale <paramref name="scale"/>; zero before the
    /// painter is made.
    /// </summary>
    Vector2 MeasureCaption(string font, string text, float scale) =>
        MeasureUiText(font, text, 0, TitleOpen ? 0 : StandardPixels, scale) is { } size
            ? new(size.Width, size.Height)
            : Vector2.Zero;

    /// <summary>
    /// The layout <paramref name="file"/> with its templates expanded; null when the install has no such file.
    /// </summary>
    MyGuiLayout? ExpandedLayout(Func<string, string?> resolve, string file) =>
        resolve(file) is { } path ? MyGuiTemplates.Expand(MyGuiReader.ReadLayout(path), UiResources) : null;

    /// <summary>
    /// The expanded layout and the current bindings of the HUD (<c>"hud"</c>) or of a faithful screen, for the layout audit test.
    /// </summary>
    internal (MyGuiLayout Layout, UiBindings Bindings) FaithfulBindings(string id)
    {
        if (id == "hud") return (FaithfulHud, BindUi());

        // Binding can add widgets such as the faction tag box to the registered layout.
        var bindings = ScreenRouter.BindFaithfulScreen(id);

        return (FaithfulScreens.Layout(id), bindings);
    }

    /// <summary>
    /// Whether text measurement is available (via <see cref="HudComposer"/> in Meitou mode or <see cref="UiPainter"/> in Faithful mode).
    /// </summary>
    internal bool CanMeasureUiText => NativeMeitouHud || UiPainter is not null;

    /// <summary>
    /// Measures <paramref name="text"/> in <paramref name="fontName"/> using <see cref="HudComposer"/> in Meitou mode or
    /// <see cref="UiPainter"/> in Faithful mode.
    /// </summary>
    internal UiPainter.TextSize? MeasureUiText(string fontName, string text, float wrapWidth, float minimumTextPixels, float? textScale = null)
    {
        if (NativeMeitouHud)
            return HudComposer!.MeasureText(UiResources, fontName, text, Height, wrapWidth, minimumTextPixels, _interfaceScale, _fontSize, textScale);
        return UiPainter?.MeasureText(fontName, text, Height, wrapWidth, minimumTextPixels, textScale);
    }

    /// <summary>
    /// Measures <paramref name="text"/> at explicit pixel size <paramref name="pixels"/> using <see cref="HudComposer"/> in Meitou mode or
    /// <see cref="UiPainter"/> in Faithful mode.
    /// </summary>
    internal UiPainter.TextSize? MeasureUiPixelText(string text, float wrapWidth, int pixels, float resourceScale)
    {
        if (NativeMeitouHud)
            return HudComposer!.MeasurePixelText(text, wrapWidth, pixels, _fontSize);
        return UiPainter?.MeasurePixelText(text, wrapWidth, pixels, resourceScale);
    }

    /// <summary>
    /// Measures the wrapped height of <paramref name="control"/>'s caption using <see cref="HudComposer"/> in Meitou mode or
    /// <see cref="UiPainter"/> in Faithful mode.
    /// </summary>
    internal float UiTextHeight(UiControl control, float minimumTextPixels)
    {
        if (NativeMeitouHud)
            return HudComposer!.TextHeight(UiResources, control, Height, minimumTextPixels, _interfaceScale, _fontSize);
        return UiPainter?.TextHeight(control, Height, minimumTextPixels) ?? 0f;
    }

    /// <summary>
    /// Measures <paramref name="control"/>'s text region and caption widths using <see cref="HudComposer"/> in Meitou mode or
    /// <see cref="UiPainter"/> in Faithful mode.
    /// </summary>
    internal (float Region, float Text, bool Stretched)? UiTextWidths(UiControl control, float minimumTextPixels)
    {
        if (NativeMeitouHud)
            return HudComposer!.TextWidths(UiResources, control, Height, minimumTextPixels, _interfaceScale, _fontSize);
        return UiPainter?.TextWidths(control, Height, minimumTextPixels);
    }

    /// <summary>
    /// Wraps <paramref name="text"/> to <paramref name="maxWidth"/> and returns the wrapped lines and bounding size using
    /// <see cref="HudComposer"/> in Meitou mode or <see cref="UiPainter"/> in Faithful mode.
    /// </summary>
    internal (IReadOnlyList<string> Lines, UiPainter.TextSize Size)? WrapUiCaption(string fontName, string text, float scale,
        float maxWidth, float minimumTextPixels)
    {
        if (NativeMeitouHud)
            return HudComposer!.WrapCaption(UiResources, fontName, text, scale, maxWidth, minimumTextPixels, Height, _interfaceScale, _fontSize);
        return UiPainter?.WrapCaption(fontName, text, scale, maxWidth, minimumTextPixels);
    }

    /// <summary>
    /// Gives the native HUD the code mods' registrations through <paramref name="connect"/>: the current one's now, and each one
    /// <see cref="CreateUiPainter"/> makes later. The mods connect before the HUD exists on the Vulkan loop (<c>GameBoot</c> before
    /// <c>GameLoop.CreateDebugTools</c>) and after it on Metal, and a new HUD starts with an empty mod host.
    /// </summary>
    internal void ConnectModHud(Action<Ui.Hud.ModHudHost> connect)
    {
        _connectModHud = connect;
        if (HudComposer is { } composer) connect(composer.ModHost);
    }

    /// <summary>
    /// Creates the shared <see cref="UiTextureStore"/> and native <see cref="HudComposer"/> on <paramref name="overlay"/>; creates
    /// <see cref="UiPainter"/> immediately only when starting in <see cref="UiMode.Faithful"/> (otherwise lazily on toggle).
    /// </summary>
    public void CreateUiPainter(DebugOverlay overlay, Func<string, string?> resolve)
    {
        _uiOverlay = overlay;
        _uiResolve = resolve;
        UiPainter?.Dispose();
        UiPainter = null;
        UiTextures?.Dispose();
        HudComposer?.Dispose();

        var image = UiAtlas();
        HudComposer = new(overlay.Gpu, UiResources, resolve, image);
        UiTextures = new UiTextureStore(overlay, UiResources, resolve, HudComposer.Atlas, image);

        HudComposer.ModHost.PanelsChanged += UpdateMenuPause;
        _connectModHud?.Invoke(HudComposer.ModHost);
        CharacterEditor.FindAsset = resolve;

        if (UiMode == UiMode.Faithful) EnsureFaithfulPainter();
    }

    /// <summary>
    /// Creates <see cref="UiPainter"/> on demand when entering <see cref="UiMode.Faithful"/> and prefetches Faithful screen textures.
    /// </summary>
    void EnsureFaithfulPainter()
    {
        if (UiPainter is not null || _uiOverlay is null || _uiResolve is null || UiTextures is null) return;

        UiPainter = new(_uiOverlay, UiResources, _uiResolve, UiTextures)
        {
            Mode = UiMode,
            FontSizeSetting = _fontSize,
            InterfaceScale = _interfaceScale,
            MapRoads = WorldMap.DrawFaithfulLines,
        };

        // The screens' pictures are read ahead (the overview's map is 43 MB), so that opening a screen only uploads them.
        UiTextures.Prefetch(FaithfulScreenFiles.SelectMany(s => FaithfulScreens.Layout(s.Id).Widgets).Concat(FaithfulHud.Widgets)
            .Select(w => w.Properties.GetValueOrDefault("ImageTexture")).OfType<string>());
    }

    /// <summary>
    /// Disposes <see cref="UiPainter"/> and its Faithful font atlases when leaving <see cref="UiMode.Faithful"/>.
    /// </summary>
    void ReleaseFaithfulPainter()
    {
        UiPainter?.Dispose();
        UiPainter = null;
    }

    /// <summary>
    /// Frees the painter, texture store, composer, and removes the interface's UI extension and the extensions' text sources.
    /// </summary>
    public void DisposeUi()
    {
        Prospecting.CancelMap();
        ReleaseFaithfulPainter();
        UiTextures?.Dispose();
        UiTextures = null;
        HudComposer?.Dispose();
        HudComposer = null;
        _uiOverlay = null;
        _uiResolve = null;
        _uiRegistration?.Dispose();
        _uiRegistration = null;
        ShownText.Remove(_uiHost);
        DialogueTokens.Remove(_uiHost);
    }

    /// <summary>
    /// The tick buttons the interface extensions add to the squad AI tab (<see cref="UiHost.SquadAiOptions"/>), given the snapshot the tab is laid
    /// out from; none without such an extension.
    /// </summary>
    internal IReadOnlyList<UiSquadAiOption> ModSquadAiOptions(WorldSnapshot snapshot)
    {
        if (!_uiHost.HasSquadAiOptions) return [];

        return _uiHost.SquadAiOptions(new UiSquadAiContext(snapshot, () => Session.CommandTick, Say));
    }

    /// <summary>
    /// Whether any UI extension adds buttons to the building panel.
    /// </summary>
    internal bool HasModBuildingActions => _uiHost.HasBuildingActions;

    /// <summary>
    /// The buttons the interface extensions add to the panel of <paramref name="building"/> (<see cref="UiHost.BuildingActions"/>), given the snapshot
    /// the panel is laid out from.
    /// </summary>
    internal IReadOnlyList<UiBuildingAction> ModBuildingActions(UiSelectedBuilding building, WorldSnapshot snapshot) =>
        _uiHost.BuildingActions(new UiBuildingContext(building, snapshot, () => Session.CommandTick, Say));

    /// <summary>
    /// The name shown for an item of <paramref name="record"/> named <paramref name="name"/> (<see cref="UiHost.ItemName"/>): the extensions'
    /// item names, else <paramref name="name"/>.
    /// </summary>
    internal string ShownItemName(string record, string name, string modTag) => _uiHost.ItemName(record, name, modTag);

    /// <summary>
    /// The name of a <paramref name="what"/> (<c>character</c>, <c>squad</c>, <c>outpost</c>, <c>faction</c>, <c>place</c>) made from
    /// <paramref name="record"/> ("" unknown) as the mods' text sources show it (<see cref="Data.GameDatabase.ShownName"/>); display only.
    /// <paramref name="name"/> itself when no mod adds a source or no world is loaded.
    /// </summary>
    internal string ShownName(string what, string record, string name) =>
        ShownText.Any && PopulationOf?.Invoke() is { } d ? d.Db.ShownName(what, record, name) : name;

    /// <summary>
    /// As <see cref="ShownName(string, string, string)"/>, for one character's name: <paramref name="character"/> its lasting id (0: none known),
    /// <paramref name="place"/> where it is shown.
    /// </summary>
    internal string ShownName(string what, string record, string name, ulong character, ShownPlace place) =>
        ShownText.Any && PopulationOf?.Invoke() is { } d ? d.Db.ShownName(what, record, name, character, place) : name;

    /// <summary>
    /// Character <paramref name="c"/>'s name as shown at <paramref name="place"/> (<see cref="ShownName(string, string, string)"/>, with the record
    /// it was made from and its lasting id).
    /// </summary>
    internal string ShownName(CharacterSnapshot c, ShownPlace place) => ShownName("character", c.RecordId, c.Name, c.LastingId.Value, place);

    /// <summary>
    /// Squad <paramref name="squad"/>'s name as shown (<see cref="ShownName(string, string, string)"/>, with its template id).
    /// </summary>
    internal string ShownName(SquadView squad) => ShownName("squad", squad.TemplateId, squad.Name);

    /// <summary>
    /// <paramref name="lead"/>'s name as shown at <paramref name="place"/> (<see cref="ShownName(CharacterSnapshot, ShownPlace)"/>); null when
    /// there is no character.
    /// </summary>
    internal string? ShownLeadName(CharacterSnapshot? lead, ShownPlace place) => lead is null ? null : ShownName(lead, place);

    /// <summary>
    /// The name of the backpack <paramref name="lead"/> wears (the item in its <c>backpack_attach</c> section) as shown
    /// (<see cref="ShownItemName"/>); null when there is none.
    /// </summary>
    internal string? ShownBackpackName(CharacterSnapshot? lead) =>
        lead?.ItemGrid?.Items.FirstOrDefault(i => i.Section == "backpack_attach") is { } bag ? ShownItemName(bag.Record, bag.Name, bag.Tags) : null;

    /// <summary>
    /// Faction <paramref name="faction"/>'s name (<see cref="FactionName"/>: the player's as renamed, else the data's) as shown, with its record;
    /// null as <see cref="FactionName"/>.
    /// </summary>
    internal string? ShownFactionName(int faction)
    {
        var name = FactionName?.Invoke(faction);
        if (name is null || !ShownText.Any) return name;

        return PopulationOf?.Invoke() is { } d && d.Relations.Knows(faction)
            ? d.ShownFactionName(faction, name)
            : ShownName("faction", "", name);
    }

    /// <summary>
    /// Faction <paramref name="faction"/>'s 3-letter multiplayer tag: its custom tag (<see cref="HumanFactionView.Tag"/> or
    /// <see cref="SeatView.FactionTag"/>), else the first three letters of its shown name (<see cref="PlayerSystem.DefaultFactionTag"/>).
    /// </summary>
    internal string ShownFactionTag(int faction)
    {
        var snap = Session.CurrentSnapshot;
        if (faction == snap.Viewer.Faction && snap.Viewer.FactionTag is { Length: > 0 } ownTag) return ownTag;

        for (int i = 0; i < snap.HumanFactions.Count; i++)
        {
            var human = snap.HumanFactions[i];
            if (human.Index == faction && human.Tag is { Length: > 0 } tag) return tag;
        }

        return PlayerSystem.DefaultFactionTag(ShownFactionName(faction) ?? FactionName?.Invoke(faction));
    }

    /// <summary>
    /// A faction name kept as text (a bounty's, frozen when it was raised) as shown: asked with the record of the data's faction of that name, if
    /// any.
    /// </summary>
    internal string ShownFactionName(string name)
    {
        if (!ShownText.Any || PopulationOf?.Invoke() is not { } d) return name;

        string record = "";
        foreach (var f in d.Factions)
        {
            if (f.Name == name)
            {
                record = f.Id;
                break;
            }
        }

        return d.Db.ShownName("faction", record, name);
    }

    /// <summary>
    /// Whether any UI extension adds bars to the building panel.
    /// </summary>
    internal bool HasModBuildingRows => _uiHost.HasBuildingRows;

    /// <summary>
    /// The bars the interface extensions add under the Condition of <paramref name="building"/> (<see cref="UiHost.BuildingRows"/>), given the
    /// snapshot the panel is laid out from.
    /// </summary>
    internal IReadOnlyList<UiBuildingRow> ModBuildingRows(UiSelectedBuilding building, WorldSnapshot snapshot) =>
        _uiHost.BuildingRows(new UiBuildingContext(building, snapshot, () => Session.CommandTick, Say));

    /// <summary>
    /// The lines the interface extensions add to an item's tooltip (<see cref="UiHost.ItemTooltipLines"/>); none without an extension that adds any.
    /// </summary>
    internal IReadOnlyList<UiItemTooltipLine> ModItemTooltipLines(TooltipRuntime.ItemTip t, bool first)
    {
        if (!_uiHost.ItemTips.Any) return [];

        var item = new UiItemTooltipContext(t.Record, t.Name, Meitou.Content.ItemTags.Shared(t.Tags), t.Quantity, t.Level, t.Quality)
        {
            Tags = t.Tags,
            Owner = t.Owner,
            Index = t.Owner is null ? -1 : t.Index,
            First = first,
            World = (() => Session.CommandTick, Say),
        };
        return _uiHost.ItemTooltipLines(item);
    }

    /// <summary>
    /// Whether any UI extension adds lines to the town panel.
    /// </summary>
    internal bool HasModTownLines => _uiHost.HasTownLines;

    /// <summary>
    /// The lines the interface extensions add to the town panel for <paramref name="town"/> (<see cref="UiHost.TownLines"/>), given whether the
    /// player's faction owns it and the snapshot the panel is laid out from.
    /// </summary>
    internal IReadOnlyList<UiTownLine> ModTownLines(Simulation.Production.OutpostSnapshot town, bool owned, WorldSnapshot snapshot) =>
        _uiHost.TownLines(new UiTownContext(town, owned, snapshot, () => Session.CommandTick, Say));

    /// <summary>
    /// Whether any UI extension adds lines to the character panel.
    /// </summary>
    internal bool HasModCharacterLines => _uiHost.HasCharacterPanelLines;

    /// <summary>
    /// The lines the interface extensions add to the character panel for <paramref name="character"/> (<see cref="UiHost.CharacterPanelLines"/>).
    /// </summary>
    internal IReadOnlyList<UiCharacterLine> ModCharacterLines(CharacterSnapshot character) =>
        _uiHost.CharacterPanelLines(CharacterContext(character));

    /// <summary>
    /// The values the interface extensions add to the character panel's status line for <paramref name="character"/>
    /// (<see cref="UiHost.CharacterStatusValues"/>): none unless the game shows a status without a value of its own.
    /// </summary>
    internal IReadOnlyList<UiCharacterStatus> ModStatusValues(CharacterSnapshot character) =>
        _uiHost.HasCharacterStatusValues && TooltipRuntime.StatusLine(character) is { Value.Length: 0 }
            ? _uiHost.CharacterStatusValues(CharacterContext(character))
            : [];

    /// <summary>
    /// The status the interface extensions give <paramref name="character"/> when the game shows none for it (no status, slave state, kidnapping or
    /// bounty: <see cref="TooltipRuntime.ShowsBountyPanel"/>), or null (<see cref="UiHost.CharacterStatus"/>).
    /// </summary>
    internal UiCharacterStatus? ModOwnStatus(CharacterSnapshot character) =>
        _uiHost.HasCharacterStatuses && !TooltipRuntime.ShowsBountyPanel(character) ? _uiHost.CharacterStatus(CharacterContext(character)) : null;

    /// <summary>
    /// Whether the bounty panel shows for <paramref name="character"/>: what the game shows it for, or a status a code mod gives it.
    /// </summary>
    internal bool ShowsStatusPanel(CharacterSnapshot character) => TooltipRuntime.ShowsBountyPanel(character) || ModOwnStatus(character) is not null;

    /// <summary>
    /// Whether the HUD's bounty panel shows this frame: only while no building is focused (the panels then speak for the building, which has no
    /// status) and <paramref name="lead"/> has a status (<see cref="ShowsStatusPanel"/>).
    /// </summary>
    internal bool ShowsBountyPanel(CharacterSnapshot? lead) =>
        lead is not null && BuildingSelection.BuildingFocus() is null && ShowsStatusPanel(lead);

    /// <summary>
    /// Whether any UI extension adds buttons beside the jobs list.
    /// </summary>
    internal bool HasModJobButtons => _uiHost.HasJobPanelButtons;

    /// <summary>
    /// The buttons the interface extensions add beside the jobs list for <paramref name="character"/> (<see cref="UiHost.JobPanelButtons"/>).
    /// </summary>
    internal IReadOnlyList<UiJobButton> ModJobButtons(CharacterSnapshot character) => _uiHost.JobPanelButtons(CharacterContext(character));

    /// <summary>
    /// How the buttons beside the jobs list are placed (<see cref="CharacterPanelHooks.ButtonLayout"/>).
    /// </summary>
    internal UiJobButtonLayout ModJobLayout => _uiHost.CharacterPanel.ButtonLayout;

    /// <summary>
    /// What a character panel's mod source gets for <paramref name="character"/>: the snapshot on screen, the tick and the command queue.
    /// </summary>
    UiCharacterContext CharacterContext(CharacterSnapshot character) =>
        new(character, Session.CurrentSnapshot, () => Session.CommandTick, Say);

    /// <summary>
    /// Adds the UI extensions' controls for <paramref name="screen"/> (a faithful screen's id or <see cref="UiScreens.Hud"/>) to its arranged
    /// <paramref name="controls"/> (<see cref="UiHost.ArrangeScreenControls"/>); nothing without such an extension.
    /// </summary>
    internal void AddModScreenControls(string screen, List<UiControl> controls)
    {
        if (!_uiHost.HasScreenControls && !_uiHost.HasScreenOverrides) return;

        _uiHost.ArrangeScreenControls(ScreenViewOf(screen), controls, UiMode, Width, Height);
    }

    /// <summary>
    /// A press on an extension's control in a faithful screen (<see cref="UiHost.DispatchScreen(string, string, Vector2)"/>, with the pointer);
    /// false for the screen's own controls.
    /// </summary>
    internal bool ModScreenAction(MyGuiEvent e) => _uiHost.HasScreenControls && _uiHost.DispatchScreen(e.Screen, e.Widget, Mouse);

    /// <summary>
    /// What <paramref name="screen"/> shows, for the extensions' controls: its kind, character, machine and item cells.
    /// </summary>
    ScreenView ScreenViewOf(string screen)
    {
        string kind = screen == UiScreens.Hud ? screen : InventoryWindows.ScreenKind(screen);
        var snapshot = Session.CurrentSnapshot;
        var character = ScreenCharacter(screen, kind, snapshot);
        string? building = ProductionWindows.IsMachineScreen(screen) ? Production.SiteOf(screen) : null;
        Func<UiControl, UiScreenItem?>? itemOf = IsItemWindow(kind) && character is { ItemGrid: not null } ? c => CellItem(character, c) : null;
        return new(screen, kind, character, building, itemOf, snapshot, () => Session.CommandTick, Say)
        {
            PortraitOf = kind == UiScreens.Hud ? PortraitBar.MemberOfCell : null,
            Map = kind == "overview" ? WorldMap.ModView : null,
            State = kind == "stats" ? StatsWindow.ScreenState() : UiScreenContext.NoState,
            SquadOf = kind == "overview" ? SquadPanel.SquadOfCell : null,
        };
    }

    /// <summary>
    /// The character the editor shows, as <paramref name="snapshot"/> has it; null with the editor closed or for one not in the world (a new
    /// game's recruits before they start).
    /// </summary>
    internal static CharacterSnapshot? EditedCharacter(WorldSnapshot snapshot, CharacterId? editing) =>
        editing is { } id ? snapshot.Characters.FirstOrDefault(c => c.Id == id) : null;

    /// <summary>
    /// Whether a screen of <paramref name="kind"/> shows a character's item cells.
    /// </summary>
    static bool IsItemWindow(string kind) => kind is "inventory" or "bag" or "limbs" or "loot" or "loot-bag";

    /// <summary>
    /// The character <paramref name="screen"/> shows: a character window's own, the NPC talked to, the character editor's current one, else the
    /// selected (the HUD's lead without one).
    /// </summary>
    CharacterSnapshot? ScreenCharacter(string screen, string kind, WorldSnapshot snapshot)
    {
        if (IsItemWindow(kind)) return InventoryWindows.WindowCharacter(screen);
        if (kind == "dialogue") return snapshot.Conversation is { } talk ? snapshot.Characters.FirstOrDefault(c => c.Id == talk.Npc) : null;
        if (kind == EditorScreen) return EditedCharacter(snapshot, CharacterEditor.EditorFocus?.Character);

        var selected = Selected().FirstOrDefault();
        return kind == UiScreens.Hud ? selected ?? Lead() : selected;
    }

    /// <summary>
    /// The item of <paramref name="character"/>'s cell <paramref name="c"/> (the cell's text box, named by the character and the item's index);
    /// null for any other control.
    /// </summary>
    static UiScreenItem? CellItem(CharacterSnapshot character, UiControl c)
    {
        string prefix = $"inventory-item-{character.Id}-";
        if (!c.Name.StartsWith(prefix, StringComparison.Ordinal)) return null;
        if (!int.TryParse(c.Name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int index)) return null;

        return character.ItemGrid?.Items.FirstOrDefault(i => i.Index == index) is { } item
            ? new(Simulation.Items.ItemOwner.Of(character.Id), item)
            : null;
    }

    /// <summary>
    /// Whether any UI extension adds dialogue replies.
    /// </summary>
    internal bool HasModDialogueReplies => _uiHost.HasDialogueReplies;

    /// <summary>
    /// The replies the UI extensions add to <paramref name="talk"/> (<see cref="UiHost.DialogueReplies"/>).
    /// </summary>
    internal IReadOnlyList<UiDialogueReply> ModDialogueReplies(Simulation.Dialogue.ConversationView talk) =>
        _uiHost.DialogueReplies(new UiDialogueContext(talk, Session.CurrentSnapshot, () => Session.CommandTick, Say));

    /// <summary>
    /// Future code-mod loader entry point; disposal removes the extension's owned registrations.
    /// </summary>
    public IDisposable RegisterUiExtension(IUiExtension extension) => _uiHost.Register(extension);

    /// <summary>
    /// Registers a code mod's extension with its mod's folder, under which its map marker images lie (docs/modding.md "Map markers").
    /// </summary>
    public IDisposable RegisterUiExtension(IUiExtension extension, string? folder) => _uiHost.Register(extension, folder);

    /// <summary>
    /// Registers a code mod's extension with its mod's folder and translations (docs/modding.md "Translations").
    /// </summary>
    public IDisposable RegisterUiExtension(IUiExtension extension, string? folder, Localisation.ModTranslations? texts) =>
        _uiHost.Register(extension, folder, texts);

    /// <summary>
    /// Whether any UI extension adds markers to the world map.
    /// </summary>
    internal bool HasModMapMarkers => _uiHost.HasMapMarkers;

    /// <summary>
    /// Whether a UI extension filters the game's own map markers (<see cref="UiHost.HasMapMarkerFilters"/>).
    /// </summary>
    internal bool HasMapMarkerFilters => _uiHost.HasMapMarkerFilters;

    /// <summary>
    /// The tint a game map marker is drawn in after the extensions' filters, null to hide it (<see cref="UiHost.FilterMapMarker"/>).
    /// </summary>
    internal System.Numerics.Vector4? FilterMapMarker(UiMapMarkerAsk ask) => _uiHost.FilterMapMarker(ask);

    /// <summary>
    /// The markers the UI extensions add to the world map (<see cref="UiHost.MapMarkers(UiMapContext, Func{string, bool}, Func{string, string})"/>),
    /// each group checked by <paramref name="knownGroup"/> and each image file judged by <paramref name="imageProblem"/>.
    /// </summary>
    internal IReadOnlyList<(string Owner, UiMapMarker Marker)> ModMapMarkers(UiMapContext context, Func<string, bool> knownGroup,
        Func<string, string?> imageProblem) =>
        _uiHost.MapMarkers(context, knownGroup, imageProblem);

    /// <summary>
    /// Whether any UI extension adds lines to the world map.
    /// </summary>
    internal bool HasModMapLines => _uiHost.HasMapLines;

    /// <summary>
    /// The lines the UI extensions add to the world map (<see cref="UiHost.MapLines"/>).
    /// </summary>
    internal IReadOnlyList<UiMapLine> ModMapLines(UiMapContext context) => _uiHost.MapLines(context);

    /// <summary>
    /// The rows the interface extensions add to <paramref name="target"/>'s right-click menu (<see cref="ModTargetVerbs"/> with the character as
    /// the target); none without such an extension or a selection.
    /// </summary>
    internal IEnumerable<(string Caption, Action Give)> ModMenuVerbs(CharacterSnapshot target) => ModTargetVerbs(UiMenuTarget.Of(target));

    /// <summary>
    /// The rows the interface extensions add to the right-click menu of <paramref name="target"/> (<see cref="UiHost.MenuVerbs"/>); none without
    /// such an extension or a selection.
    /// </summary>
    internal IReadOnlyList<(string Caption, Action Give)> ModTargetVerbs(UiMenuTarget target)
    {
        ContextMenuWindow.RowsTarget = target;
        if (!_uiHost.HasTargetMenuVerbs || SelectedIds() is not { Count: > 0 } selected) return [];

        var context = new UiMenuTargetContext(target, selected, Mouse, () => SlowModifier, () => Session.CommandTick, Say);
        return [.. _uiHost.MenuVerbs(context).Select(ModRow)];
    }

    /// <summary>
    /// A mod's menu row as the menu shows it: greyed while <see cref="UiMenuVerb.Unavailable"/> (as the Interface setting says), in its colour.
    /// </summary>
    (string Caption, Action Give) ModRow(UiMenuVerb v) =>
        ContextMenuWindow.Inked(ContextMenuWindow.Available(v.Caption, v.Choose, !v.Unavailable), v.Colour);

    /// <summary>
    /// The interface extensions' changes to one row of a right-click menu as it is built (<see cref="UiHost.MenuRowOverride"/>); null without
    /// such an extension or a change.
    /// </summary>
    internal UiMenuRowOverride? ModMenuRow(UiMenuRowContext row) => _uiHost.HasMenuRowOverrides ? _uiHost.MenuRowOverride(row) : null;

    /// <summary>
    /// Whether any interface extension changes right-click menu rows.
    /// </summary>
    internal bool HasModMenuRows => _uiHost.HasMenuRowOverrides;

    /// <summary>
    /// The interface extensions' changes to one character's overhead name tag (<see cref="UiHost.NameTagOverride"/>); null without such an
    /// extension or a change.
    /// </summary>
    internal UiNameTagOverride? ModNameTag(in UiNameTagContext context) => _uiHost.HasNameTagOverrides ? _uiHost.NameTagOverride(in context) : null;

    /// <summary>
    /// Whether any interface extension changes overhead character name tags.
    /// </summary>
    internal bool HasModNameTags => _uiHost.HasNameTagOverrides;

    /// <summary>
    /// Whether any interface extension filters which characters open interiors.
    /// </summary>
    internal bool HasModInteriorOpeners => _uiHost.HasInteriorOpenerFilters;

    /// <summary>
    /// Whether a character opens the building it stands in after the interface extensions' filters (<see cref="UiHost.OpensInterior"/>).
    /// </summary>
    internal bool ModOpensInterior(in UiInteriorOpenerContext context) => _uiHost.OpensInterior(in context);

    /// <summary>
    /// Hands a world map input to the interface extensions (<see cref="UiHost.MapInput"/>); false without such an extension.
    /// </summary>
    internal bool ModMapInput(UiMapInput input) => _uiHost.HasMapInput && _uiHost.MapInput(input);

    /// <summary>
    /// Whether any interface extension handles world map input.
    /// </summary>
    internal bool HasModMapInput => _uiHost.HasMapInput;

    /// <summary>
    /// A key going down to the interface, first to the extensions' key handlers (<see cref="UiHost.KeyInputTaken"/>, docs/modding.md "Interface
    /// keys"); true when one took it. Not while a text box has the keys or over the title.
    /// </summary>
    bool ModKeyInput(Key key, bool ctrl, bool shift)
    {
        if (!_uiHost.HasKeyInput || FaithfulScreens.HasKeyboardFocus || TitleOpen) return false;

        bool alt = Session.Input.IsHeld(Key.LeftAlt) || Session.Input.IsHeld(Key.RightAlt);
        var input = new UiKeyInput(UiKeyInputKind.Down, key, [.. FaithfulScreens.OpenIds], Session.CurrentSnapshot, () => Session.CommandTick, Say)
        {
            Ctrl = ctrl,
            Shift = shift,
            Alt = alt,
        };
        return _uiHost.KeyInputTaken(input);
    }

    /// <summary>
    /// Switches the interface style; a drag or a held order under way ends.
    /// </summary>
    public void SetUiMode(UiMode mode)
    {
        UiMode = mode;
        if (mode == UiMode.Faithful) EnsureFaithfulPainter();
        else ReleaseFaithfulPainter();
        if (UiPainter is not null) UiPainter.Mode = mode;
        _dragFrom = null;
        Dragging = false;
        Steering = false;
        Formations.Cancel();
        WorldMap.MapDrag = null;
        InventoryWindows.CancelInventoryDrag();
        UpdateMenuPause();
    }

    /// <summary>
    /// The HUD's bindings this frame: the status texts, shortcut buttons, orders, panels, jobs, squad tabs, disabled buttons and tooltips.
    /// </summary>
    UiBindings BindUi()
    {
        // The original sizes the HUD's template parts by height / 1080 (Observed: the squad tabs' 37 px HeaderPlace at 1440 lines,
        // docs/game/ui-screens.md).
        var b = new UiBindings { TemplateScale = HudUiScale };
        PresizeBindings(b);
        PlaceHudPanels(b);
        var lead = Lead();
        BindStatusTexts(b, lead);
        BindShortcutButtons(b);
        BindSpeedVoteTips(b);
        // The orders, jobs and squad tab stay the player's while another faction's character is inspected.
        var own = Selected().FirstOrDefault() ?? lead;
        OrdersPanel.BindOrders(b, own);
        foreach (string name in new[] { "TownPanel", "TooltipPanel", "MessagePanel" }) b.Hidden.Add(name);
        BindLoadingPanel(b);
        BiomeBanner.BindBiome(b);
        BindFloorAndPanels(b, lead);
        bool buildingFocus = BindBuildingFocus(b, lead);
        OrdersPanel.BindJobs(b, own);
        SquadWindows.BindSquadTabs(b);
        if (lead is null && !buildingFocus) b.Hidden.Add("InformationPanel");
        if (lead is null && !buildingFocus) b.Hidden.Add("MedicalPanel");
        BindDisabledButtons(b);
        TooltipRuntime.BindTooltips(b);
        return b;
    }

    /// <summary>
    /// The HUD's panels at an interface scale under 100% (engine choice; the original sizes them by the screen alone): each its share smaller,
    /// towards the corner its group lies in (<see cref="HudPanelRect"/>).
    /// </summary>
    void PlaceHudPanels(UiBindings b)
    {
        if (HudScale == 1) return;

        foreach (var root in FaithfulHud.Roots)
            foreach (var panel in root.Children)
            {
                var at = HudPanelRect(panel);
                if (panel.Name.Length > 0) b.Positions[panel.Name] = at;
                else b.RelativePositions[panel] = new(at.X / Width, at.Y / Height, at.Width / Width, at.Height / Height);
            }
    }

    /// <summary>
    /// Where a panel of the classic HUD's layout lies, at <see cref="HudScale"/> (engine choice): those of the screen's upper half shrink towards the
    /// middle of its top, those from <see cref="RightHudPanels"/> of its width on towards its bottom right corner, the others towards its bottom left
    /// corner. In whole pixels.
    /// </summary>
    internal UiRect HudPanelRect(MyGuiWidget panel)
    {
        var at = panel.Position.RelativeTo(new(0, 0, Width, Height), panel.RealPosition);
        float s = HudScale;
        if (UiMode != UiMode.Faithful || s == 1) return at;

        bool top = at.Y + at.Height < Height / 2f;
        float x = top ? Width / 2f : at.X >= Width * RightHudPanels ? Width : 0, y = top ? 0 : Height;
        return WholePixels(new(x + (at.X - x) * s, y + (at.Y - y) * s, at.Width * s, at.Height * s));
    }

    /// <summary>
    /// <paramref name="r"/> with each edge on the nearest whole pixel, so panels that touch still do.
    /// </summary>
    internal static UiRect WholePixels(UiRect r)
    {
        float left = MathF.Round(r.X), top = MathF.Round(r.Y);
        return new(left, top, MathF.Round(r.X + r.Width) - left, MathF.Round(r.Y + r.Height) - top);
    }

    /// <summary>
    /// The HUD's texts: the clock, the money, the lead's name and condition, the squad roster.
    /// </summary>
    void BindStatusTexts(UiBindings b, CharacterSnapshot? lead)
    {
        b.Text["clock"] = $"{Session.Clock.DayText}  {Session.Clock.TimeText}";
        b.Text["DayText"] = Session.Clock.DayText;
        b.Text["TimeText"] = Session.Clock.TimeText;

        // The exe's money format string is c.{1,num} (docs/game/ui-screens.md section 1): no space after the point.
        b.Text["MoneyAmountText"] = "c." + Viewer.Money.ToString("N0", CultureInfo.InvariantCulture);

        // The name bar draws its own lines over the widget (HudPanels).
        b.Text["NameText"] = lead is null ? "No character selected" : ShownName(lead, ShownPlace.Panel);
        b.Properties["NameText"] = new Dictionary<string, string> { ["SkipCaption"] = "true" };
        b.Text["hunger"] = lead?.Body is { } hungry ? $"Hunger {hungry.Hunger:0.00} / 3" : "";
        b.Text["condition"] = lead?.Body is { } status
            ? status.Dead ? "Dead" : status.Unconscious ? "Unconscious" : status.NeedsAid ? "Needs first aid" : "Conscious"
            : "No character selected";
        b.Text["blood"] = lead?.Body is { } blood ? $"Blood   {blood.Blood * 100:0}%" : "Blood --";
        b.Text["body"] = lead?.Body is { } worst ? $"Worst body part   {worst.WorstPart * 100:0}%" : "Body --";
        BindRoster(b);
        b.Text["members"] = $"{PlayerCharacters().Count} members | {Selected().Count} selected";
        b.Text["ExtendedStatsText"] = "";

        // The exe sets the money label without the layout's colon (docs/game/ui-screens.md section 4).
        b.Text["MoneyLabelText"] = "Money";
    }

    /// <summary>
    /// Sizes the HUD bindings' main maps and sets as the last bindings filled them, so that binding does not grow them from empty.
    /// </summary>
    void PresizeBindings(UiBindings b)
    {
        if (_hudBindings is not { } last) return;

        b.Text.EnsureCapacity(last.Text.Count);
        b.Actions.EnsureCapacity(last.Actions.Count);
        b.Properties.EnsureCapacity(last.Properties.Count);
        b.Hidden.EnsureCapacity(last.Hidden.Count);
        b.Disabled.EnsureCapacity(last.Disabled.Count);
        b.Positions.EnsureCapacity(last.Positions.Count);
        b.Progress.EnsureCapacity(last.Progress.Count);
    }

    /// <summary>
    /// The squad roster's texts: the count of the player's characters and the first eight names.
    /// </summary>
    void BindRoster(UiBindings b)
    {
        int count = 0;
        foreach (var c in Session.CurrentSnapshot.Characters)
        {
            if (!c.IsPlayer) continue;

            if (count < 8) b.Text[RosterNameKeys[count]] = ShownName(c, ShownPlace.Squad);
            count++;
        }

        b.Text["squad.count"] = count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The bounty panel's caption and the actions of the HUD's speed, shortcut and order buttons.
    /// </summary>
    static void BindShortcutButtons(UiBindings b)
    {
        // The bounty panel draws its own Bounty: line over the widget (HudPanels).
        b.Properties["BountyText"] = new Dictionary<string, string> { ["SkipCaption"] = "true" };
        for (int i = 0; i < SpeedButtons; i++) b.Actions[$"TimeSpeedButton{i + 1}"] = $"meitou:speed.{i}";
        b.Actions["ShortcutInventoryButton"] = "meitou:inventory";
        b.Actions["ShortcutStatsButton"] = "meitou:stats";
        b.Actions["ShortcutHelpButton"] = "meitou:help";
        b.Text["ShortcutTechButton"] = "TEC";
        foreach (string name in new[] { "ShortcutMapButton", "ShortcutTechButton", "ShortcutSquadButton" }) b.Actions[name] = "faithful:" + name;
        b.Actions["OrdersMedicButton"] = "meitou:medic";
        b.Actions["OrdersRescueButton"] = "meitou:rescue";
        b.Actions["OrdersProspectButton"] = "meitou:prospect";
    }

    /// <summary>
    /// The floor arrows, the build button, which of the bounty, information and paused panels show and how far the information panel is out.
    /// </summary>
    void BindFloorAndPanels(UiBindings b, CharacterSnapshot? lead)
    {
        // The viewed floor (the exe's "Floor {1,num}", docs/game/ui-screens.md section 4; docs/formats/zones.md "Interior view"); the arrows step
        // it as PageUp / PageDown do.
        b.Text["FloorText"] = Loc.Tr("Floor {1,num}", Floor?.Get() ?? 0);
        b.Actions["FloorArrowUp"] = "meitou:floor-up";
        b.Actions["FloorArrowDown"] = "meitou:floor-down";
        b.Actions["BuildButton"] = "meitou:build";
        if (Build.Active) foreach (string name in BuildMode.BuildHiddenHud) b.Hidden.Add(name);

        // A bounty, a status line (Slave, Leader, Committing Crime!...), the kidnap victim flag or a code mod's status shows the bounty panel;
        // a focused building hides it (MainBarGUI's check needs a character as the focus, docs/game/ui-screens.md "Information panel").
        if (!ShowsBountyPanel(lead)) b.Hidden.Add("BountyPanel");

        // The information panel starts collapsed (as the original's, docs/game/ui-screens.md section 4): the extending part (name, state lines,
        // extended stats) slid down
        // until its bottom is the panel's, behind the stats panel, so only the name and the state lines show; the ^ button between them toggles it.
        if (!InfoExpanded && CollapsedExtendingPanel() is { } collapsed) b.Positions["ExtendingPanel"] = collapsed;

        b.Actions["ExtendedStatsButton"] = "meitou:extendedstats";
        if (Session.Simulation.Speed != 0 && !Session.Simulation.LoadingHold) b.Hidden.Add("PausedPanel");
    }

    /// <summary>
    /// The HUD's <c>LoadingPanel</c>: shown, with the catalog's "Loading..." over the layout's caption as the exe sets it, while the loading pause is
    /// on and the camera's load is under way (<see cref="WorldSession.ZonesLoading"/>, docs/game/game-loop.md "Loading pause"); else, in a shared
    /// game paused by its players, naming them under <c>PausedPanel</c> (<see cref="Ui.Hud.ClockVotes.PausedBy"/>); hidden otherwise.
    /// </summary>
    void BindLoadingPanel(UiBindings b)
    {
        if (Session.ZonesLoading)
        {
            b.Text["LoadingPanel"] = Loc.Tr("Loading...");
            return;
        }

        if (Session.Simulation.Speed == 0 && Ui.Hud.ClockVotes.PausedBy(Session.CurrentSnapshot.Clock) is { } pausedBy)
        {
            b.Text["LoadingPanel"] = pausedBy;
            return;
        }

        if (Ui.Hud.HudBanners.HasDormantCharacter(this))
        {
            b.Text["LoadingPanel"] = Ui.Hud.HudBanners.DormantDetail(Session);
            return;
        }

        b.Hidden.Add("LoadingPanel");
    }

    /// <summary>
    /// The information panel's ^ button: extends or collapses it and reports the new state.
    /// </summary>
    internal void ToggleInfoPanel()
    {
        var anchor = OwnWindowAnchor();
        InfoExpanded = !InfoExpanded;
        InfoExpandedChanged?.Invoke(InfoExpanded);

        // Meitou fix: a building's window still on the anchor follows the panel's top (FixBuildingWindowClear).
        if (FixBuildingWindowClear && anchor is { } from) InventoryLayout.FollowOwnWindowAnchor(from);
    }

    /// <summary>
    /// The information panel's <c>ExtendingPanel</c> collapsed: its bottom on the panel's bottom; null before the HUD is read.
    /// </summary>
    UiRect? CollapsedExtendingPanel() => ExtendingPanel(collapsed: true);

    /// <summary>
    /// The information panel's <c>ExtendingPanel</c>: at its layout place, or <paramref name="collapsed"/> with its bottom on the panel's bottom;
    /// null before the HUD is read.
    /// </summary>
    UiRect? ExtendingPanel(bool collapsed)
    {
        if (FaithfulHud?.Find("InformationPanel") is not { } info || FaithfulHud.Find("ExtendingPanel") is not { } extending) return null;

        var infoRect = HudPanelRect(info);
        var rect = extending.Position.RelativeTo(infoRect, true);
        return collapsed ? rect with { Y = infoRect.Y + infoRect.Height - rect.Height } : rect;
    }

    /// <summary>
    /// Where a selected building's own window puts its bottom-left corner (<c>FUN_1406e6640</c>, <b>Verified</b>): the point the HUD keeps from
    /// its build (<c>FUN_14072d3b0</c>, <b>Verified</b>): the collapsed <c>ExtendingPanel</c>'s left edge, and its top less 1 % of the screen
    /// height (<c>DAT_141682ad8</c> = 0.01); null before the HUD is read. With <see cref="FixBuildingWindowClear"/>, the extended panel's top
    /// while it is extended.
    /// </summary>
    internal Vector2? OwnWindowAnchor()
    {
        if (NativeMeitouHud && HudComposer!.OwnWindowAnchor(Height) is { } nativeAnchor) return nativeAnchor;
        bool collapsed = !(FixBuildingWindowClear && InfoExpanded);
        return ExtendingPanel(collapsed) is { } panel ? new(panel.X, panel.Y - 0.01f * Height) : null;
    }

    /// <summary>
    /// The medical bars of the lead or the selected building, with the building's status word in the medical header; whether a building is
    /// the focus.
    /// </summary>
    bool BindBuildingFocus(UiBindings b, CharacterSnapshot? lead)
    {
        var buildingNow = BuildingSelection.BuildingFocus();
        bool buildingFocus = buildingNow is not null;
        HudPanels.BindMedicalBars(b, lead, buildingNow is { } shownBuilding ? BuildingSelection.BuildingRows(shownBuilding) : null);

        // A selected building shows its status word in the medical header and its condition rows below it.
        if (buildingNow is not null)
        {
            var (_, _, _, buildingStatus, bad, _) = BuildingSelection.BuildingLines(buildingNow);
            b.Text["HealthText"] = buildingStatus;
            b.Properties["HealthText"] = new Dictionary<string, string> { ["TextAlign"] = "Center",
                ["TextColour"] = bad ? BadColour : MyGuiColours.TemplateInk(UiResources, "Kenshi_TextboxStandardText") };
        }
        return buildingFocus;
    }

    /// <summary>
    /// Greys out the HUD buttons without a backend and the orders that need a selection.
    /// </summary>
    void BindDisabledButtons(UiBindings b)
    {
        // Buttons without a backend are disabled, except those the original never greys out (the build and floor buttons look live there in the
        // open).
        foreach (var w in FaithfulHud.Widgets.Where(w => w.Type == "Button" && !b.Actions.ContainsKey(w.Name) && !AlwaysLiveButton(w.Name)))
            b.Disabled.Add(w.Name);
        if (Selected().Count == 0 && !FaithfulScreens.IsOpen("prospect")) b.Disabled.Add("OrdersProspectButton");
        if (Selected().Count == 0)
            foreach (string name in new[] { "OrdersMedicButton", "OrdersRescueButton", "medic", "rescue", "stop" }) b.Disabled.Add(name);
    }

    /// <summary>
    /// The HUD buttons the original never greys out: the build and floor buttons.
    /// </summary>
    static bool AlwaysLiveButton(string name) => name is "BuildButton" or "FloorArrowUp" or "FloorArrowDown";

    #endregion

    #region Arranging

    // The arranged base (the HUD, the squad bar, the HUD text and the open screens) is kept across frames while nothing it is made from changed:
    // the shown snapshot, the mouse, the window, the mode, the open screens, the speed, the modifiers and any input since. What moves with the camera
    // or real time (name tags, floaters, speech, the notice, the hover label) is added every frame on top (ArrangeUi).
    /// <summary>
    /// The HUD's last arrangement and what it was made from (<see cref="MyGuiPresentation.Arrange"/> depends on nothing else): reused while the
    /// bindings stay the same, so most frames skip the layout; remade at least every <see cref="HudRearrangeCalls"/> calls in case a binding is
    /// missed by <see cref="UiBindings.ContentEquals"/>.
    /// </summary>
    UiBindings? _hudBindings;
    /// <summary>
    /// The HUD's last arranged controls.
    /// </summary>
    IReadOnlyList<UiControl> _hudControls = [];
    /// <summary>
    /// What <see cref="_hudControls"/> was arranged for: the HUD, the window's size, the layers and the language.
    /// </summary>
    (MyGuiLayout Layout, int Width, int Height, IReadOnlyList<string> Layers, GameLanguage Language) _hudKey;
    /// <summary>
    /// The arrangements reused since the last one.
    /// </summary>
    int _hudReuses;
    /// <summary>
    /// The HUD is arranged again at least every this many calls.
    /// </summary>
    const int HudRearrangeCalls = 30;
    /// <summary>
    /// The most a base is reused (real seconds), in case something it reads changed without any of the key's parts.
    /// </summary>
    const double UiReuseSeconds = 0.05;
    /// <summary>
    /// The key <see cref="_uiBase"/> was arranged for; null before the first.
    /// </summary>
    UiBaseKey? _uiBaseKey;
    /// <summary>
    /// The open screens <see cref="_uiBase"/> was arranged with.
    /// </summary>
    string[] _uiBaseScreens = [];
    /// <summary>
    /// The last arranged base.
    /// </summary>
    List<UiControl> _uiBase = [];
    /// <summary>
    /// When <see cref="_uiBase"/> was arranged (a <see cref="System.Diagnostics.Stopwatch"/> timestamp).
    /// </summary>
    long _uiBaseAt;
    /// <summary>
    /// The frame's name tags, ground item labels and task bars while they are gathered (<see cref="AddUnderLayers"/>); empty between frames.
    /// </summary>
    readonly List<UiControl> _nameTagLayer = [];
    /// <summary>
    /// The frame's floaters and speech bubbles while they are gathered (<see cref="AddUnderLayers"/>); empty between frames.
    /// </summary>
    readonly List<UiControl> _dialogLayer = [];
    /// <summary>
    /// The last arranged name tags, labels, task bars, floaters and speech bubbles while the native Meitou HUD is on: it draws in a pass of its own, so
    /// they are painted before it (<see cref="DrawGameUi"/>) instead of leading the controls; empty otherwise.
    /// </summary>
    readonly List<UiControl> _underHudLayer = [];
    /// <summary>
    /// Index in <see cref="_uiBase"/> where modal <see cref="FaithfulScreens"/> start (-1 when none are shown), so <see cref="DrawGameUi"/> paints
    /// them above <see cref="HudComposer.DrawOverlayLayer"/>.
    /// </summary>
    int _modalControlsStart = -1;

    /// <summary>
    /// Index in <see cref="_uiBase"/> where the <c>"message"</c> confirmation box starts (-1 when none is shown), so <see cref="DrawGameUi"/>
    /// paints it above <see cref="HudComposer.DrawFrontendLayer"/>.
    /// </summary>
    int _messageControlsStart = -1;

    /// <summary>
    /// Index in <see cref="_uiBase"/> where the <see cref="UiOverlayLayer.Popup"/> mod overlays start with the native Meitou HUD (-1 without any), so
    /// <see cref="DrawGameUi"/> paints them above <see cref="HudComposer.DrawOverlayLayer"/>, over the windows the HUD skins.
    /// </summary>
    int _popupControlsStart = -1;

    /// <summary>
    /// Index in the arranged controls list where per-frame top overlays (held item drag, context menu, hover tooltips, inspector) begin,
    /// so <see cref="DrawGameUi"/> paints them above <see cref="HudComposer.DrawOverlayLayer"/>.
    /// </summary>
    int _topControlsStart;

    /// <summary>
    /// With the classic HUD, where the open chat and the notices and banners at the top, which are drawn over the open windows, begin in the
    /// arranged controls list (<see cref="NoticeAt"/>; unused while a modal dialog is open).
    /// </summary>
    int _noticesStart;

    /// <summary>
    /// The end of the controls that begin at <see cref="_noticesStart"/>; the same index with the native Meitou HUD, which paints its own notices
    /// under the windows.
    /// </summary>
    int _noticesEnd;

    /// <summary>
    /// With the native Meitou HUD, the end index in <see cref="_uiBase"/> of the Back and Hud mod overlay controls, which lead it, under the
    /// screens, and are drawn over the HUD's docks and under its windows (<see cref="DrawGameUi"/>); 0 otherwise.
    /// </summary>
    int _modOverlayOverHudEnd;

    /// <summary>
    /// Pooled frame control list filled by <see cref="ArrangeUi"/> so steady-state frames avoid allocating a fresh list each frame.
    /// </summary>
    readonly List<UiControl> _frameControls = [];

    /// <summary>
    /// Pooled filtered control list reused by <see cref="DrawMeitouControlSlice"/>.
    /// </summary>
    readonly List<UiControl> _filteredSlice = [];

    /// <summary>
    /// Control index ranges in <see cref="_uiBase"/> belonging to screens painted natively by
    /// <see cref="Ui.Hud.MeitouInventoryWindows"/> or <see cref="Ui.Hud.MeitouMyGuiScreens"/> (kept in the control list for hit-testing and
    /// tooltips, omitted from <see cref="UiPainter"/>).
    /// </summary>
    readonly List<(int Start, int End)> _nativeSkinnedRanges = [];

    /// <summary>
    /// True while a native Meitou frontend modal dialog (<c>menu</c>, <c>new-game</c>, <c>load</c>, <c>import</c>, <c>save</c>, <c>dialogue</c>,
    /// <c>file</c>, <c>message</c>, the Multiplayer window, join queue, the host menu, the players list, titles, Hub contributions, MOTD, rules,
    /// or a warning prompt) is open.
    /// </summary>
    internal bool NativeFrontendDialogActive => NativeMeitouHud
        && (FaithfulScreens.IsOpen("menu") || FaithfulScreens.IsOpen("new-game") || FaithfulScreens.IsOpen("load")
            || FaithfulScreens.IsOpen("import") || FaithfulScreens.IsOpen("save") || FaithfulScreens.IsOpen("dialogue")
            || FaithfulScreens.IsOpen("file") || FaithfulScreens.IsOpen("message") || MultiplayerDialog.IsOpen
            || MultiplayerDialog.Joins?.QueueState is not null || HostMenu.IsOpen || Players.IsOpen || TitlesWindow.IsOpen
            || HubWindow.IsOpen || ArenaWindow.IsOpen || Motd.IsOpen || Warning.IsOpen || RulesPrompt.IsOpen);

    /// <summary>
    /// What a base was arranged from: when it changes, the base is arranged again.
    /// </summary>
    readonly record struct UiBaseKey(WorldSnapshot Snapshot, Vector2 Mouse, int Width, int Height, UiMode Mode, GameLanguage Language,
        int Input, int Town, int? Tutorial, double Speed, bool Paused, bool Hud, bool Ctrl, bool Alt, bool ShotWithoutMenus);

    /// <summary>
    /// Whether the pointer lay over a <see cref="UiOverlayLayer.Popup"/> mod overlay control in the last <see cref="ArrangeUi"/> frame.
    /// </summary>
    internal bool PointerOverPopupOverlay { get; private set; }

    /// <summary>
    /// Arranges this frame's controls: the base (reused while nothing it is made from changed), then what moves every frame on top.
    /// </summary>
    internal IReadOnlyList<UiControl> ArrangeUi()
    {
        bool hud = SyncUi();
        var controls = ArrangedBase(hud);
        _topControlsStart = controls.Count;
        AddFrameControls(controls, hud);
        var top = MyGuiPresentation.HitTest(controls, Mouse.X, Mouse.Y);
        PointerOverPopupOverlay = _uiHost.HasOverlayNodes && top is not null && UiHost.LayerOf(top) == UiOverlayLayer.Popup;
        PointerPanel.PointerOverMyGui = FaithfulScreens.Contains(Mouse) || top is not null;
        PointerPanel.PointerOverButton = top is { Enabled: true } && (top.Type == "Button" || top.Action.Length > 0);
        _uiHost.Hover(top, Mouse);
        TooltipRuntime.AddHoverLabel(controls);
        Inspector.AddInspectorPanel(controls);
        return controls;
    }

    /// <summary>
    /// What the interface follows of the world without arranging its controls (the first step of <see cref="ArrangeUi"/>, and the whole of a
    /// frame nothing reads the arrangement of): the screens that follow the world, the town panel and the title's logo; returns whether the HUD
    /// shows.
    /// </summary>
    internal bool SyncUi()
    {
        SyncScreens();

        // The conversation panel covers the HUD bar (engine reading of its layout); Graphics settings also hides the HUD for live preview.
        bool hud = !TitleOpen && !CharacterEditor.EditorOpen && !DialogueWindow.ConversationShown && !HideHudForSettings;
        TownPanel.SyncTownPanel(hud);
        if (!TitleOpen) TitleMenu.ReleaseTitleLogo();
        return hud;
    }

    /// <summary>
    /// Once an arrangement: the screens that follow the world opened, closed or filled.
    /// </summary>
    void SyncScreens()
    {
        InventoryWindows.SyncClosedInventories();
        TradeWindows.SyncTradeScreens();
        Production.SyncMachineScreens();
        Production.ShareShownMachines();
        TradeWindows.SyncLootScreen();
        InventoryWindows.SyncPinnedInventories();
        ModWindowSlots.Sync();
        TradeWindows.SyncInventoryLayouts();
        InventoryWindows.SyncLimbsScreen();
        DialogueWindow.SyncDialogueScreen();
        TradeWindows.SyncCharacterTradeScreen();
        Exchange.Sync();
        DismantleStash.Sync();
        InventoryWindows.ValidateInventoryDrag();
        CharactersWindow.Sync();
        ItemsWindow.Sync();
        SpawnWindow.Sync();
        ResearchWindow.Sync();
        RelationsEditor.Sync();
        FaithfulScreens.FocusRing = UiMode == UiMode.Meitou;
    }

    /// <summary>
    /// The interface's base (<see cref="ArrangedBase"/>): the HUD and its slots, the squad bar, the HUD text, the tutorial panel and the open
    /// screens.
    /// </summary>
    List<UiControl> ArrangeBase(bool hud)
    {
        bool faithfulHud = hud && !NativeMeitouHud;
        var (b, controls) = faithfulHud ? ArrangeHudPanels() : (new UiBindings(), []);
        ILookup<UiOverlayLayer, UiControl>? layers = null;
        _modOverlayOverHudEnd = 0;

        // Arranged on every HUD frame, mods or not: the arrangement makes the frame the HUD's actions run with (UiHost.Run does nothing
        // before one), the built-in ones such as a squad bar portrait's click included.
        if (hud)
        {
            UiRect FaithfulSlot(string name) => FindControl(controls, name)?.Bounds ?? default;
            var slots = new Dictionary<string, UiRect>
            {
                [UiSlots.Overlay] = new(0, 0, Width, Height),
                [UiSlots.Toolbar] = FaithfulSlot("TimeMoneyPanel"),
                [UiSlots.Selection] = FaithfulSlot("InformationPanel"),
                [UiSlots.Squad] = FaithfulSlot("SquadPanel"),
            };
            layers = _uiHost.Arrange(UiMode, Width, Height, b, slots).ToList().ToLookup(UiHost.LayerOf);
            controls.InsertRange(0, layers[UiOverlayLayer.Back]);
            controls.AddRange(layers[UiOverlayLayer.Hud]);
            if (NativeMeitouHud) _modOverlayOverHudEnd = controls.Count;
        }

        PortraitBar.SquadBarRow = 0;
        if (faithfulHud)
        {
            AddHudContents(controls);
            if (HudScale != InterfaceScale) MarkHudScale(controls, layers);
        }

        int hudEnd = controls.Count;
        AddScreens(controls, hud);
        if (faithfulHud) InsertControls(controls, hudEnd, HubWindow.BannerControls(controls));
        if (layers is not null) AddPopupOverlays(controls, [.. layers[UiOverlayLayer.Popup]]);

        if (controls.Count == 0) return controls;

        // After the screens: a mod's text box may lie in one (screen controls) as well as on the overlay.
        FaithfulScreens.ArrangeOverlayEdits(controls);

        // Last: the portraits the overlay, the screens' extension controls and the screen overrides ask for share the atlas cells.
        return [.. RecordPortraits.Resolve(controls)];
    }

    /// <summary>
    /// The classic HUD's layout, bound and arranged at <see cref="HudScale"/>.
    /// </summary>
    (UiBindings Bindings, List<UiControl> Controls) ArrangeHudPanels()
    {
        ArrangingHud = true;
        try
        {
            var b = BindUi();
            return (b, ArrangeHud(b));
        }
        finally
        {
            ArrangingHud = false;
        }
    }

    /// <summary>
    /// What the classic interface's HUD panels hold beside their layout, at <see cref="HudScale"/>: the squad's portraits and tabs, the lead's texts,
    /// the job list, the mods' controls.
    /// </summary>
    void AddHudContents(List<UiControl> controls)
    {
        ArrangingHud = true;
        try
        {
            if (FindControl(controls, "SquadPanel") is { } squadPanel)
            {
                PortraitBar.AddSquadPortraits(controls, squadPanel.Bounds);
                PortraitBar.AddOtherSelectorsNote(controls, squadPanel.Bounds);
            }

            SquadTabAlerts.AddTabImages(controls);
            HudPanels.AddHudText(controls);
            AddSpeedVoteCounts(controls);
            OrdersPanel.AddJobScrollBar(controls);
            OrdersPanel.AddJobRowParts(controls);
            OrdersPanel.ModButtons.AddContent(controls);
            AddModScreenControls(UiScreens.Hud, controls);
        }
        finally
        {
            ArrangingHud = false;
        }
    }

    /// <summary>
    /// Has every control of the classic HUD painted at <see cref="HudScale"/>; the mods' own contributions (<paramref name="layers"/>) are laid out,
    /// and painted, at the setting's scale. Runs only over 100%, once an arrangement (about 21 microseconds for 400 controls).
    /// </summary>
    void MarkHudScale(List<UiControl> controls, ILookup<UiOverlayLayer, UiControl>? layers)
    {
        var mods = new HashSet<UiControl>(layers?.SelectMany(l => l) ?? [], ReferenceEqualityComparer.Instance);
        for (int i = 0; i < controls.Count; i++)
            if (!mods.Contains(controls[i])) controls[i] = controls[i] with { InterfaceScale = HudScale };
    }

    /// <summary>
    /// The open screens over <paramref name="controls"/>, with the tutorial strip and popup (<see cref="Tutorials.TutorialPanel.AddTutorialPanel"/>)
    /// layered above non-modal screens and below modal dialogs so open inventory or other panels cannot block dismissing tips.
    /// </summary>
    void AddScreens(List<UiControl> controls, bool addTutorials)
    {
        FaithfulScreens.WindowScale = InterfaceScale;
        FaithfulScreens.SkipScreen = NativeMeitouHud
            ? static id => id is "stats" or "build" or "overview" or "prospect" or ExchangeWindow.ScreenId or DismantleStashWindow.ScreenId
                or "menu" or "new-game" or "load" or "import" or "save"
                or "dialogue" or "message" or "editor" or "file" or Multiplayer.MultiplayerLayouts.DialogScreen
                or Multiplayer.MultiplayerLayouts.HostScreen or Multiplayer.MultiplayerLayouts.PlayersScreen
                or Multiplayer.TitlesWindow.Screen or Multiplayer.HubWindow.Screen or Multiplayer.ArenaWindow.Screen
                or Multiplayer.MultiplayerLayouts.MotdScreen or Multiplayer.MultiplayerLayouts.WarningScreen
                or Multiplayer.MultiplayerLayouts.RulesScreen or Building.ShopSignPicker.ScreenId
                or DevTools.DebugRelationsLayout.Screen
            : null;
        _modalControlsStart = -1;
        _messageControlsStart = -1;
        _popupControlsStart = -1;
        _nativeSkinnedRanges.Clear();
        bool tutorialsAdded = false;
        if (NativeMeitouHud && CharacterEditor.EditorOpen)
            controls.AddRange(CharacterEditor.EditorBackdrop());
        foreach (var screen in FaithfulScreens.Arrange(Width, Height, ScreenRouter.BindFaithfulScreen, ScreenRouter.AddFaithfulContent))
        {
            if (FeedbackPanel.HiddenInShot(screen.Id)) continue;
            if (addTutorials && !tutorialsAdded && FaithfulScreens.IsModal(screen.Id))
            {
                TutorialWindow.AddTutorialPanel(controls);
                tutorialsAdded = true;
            }
            if (_modalControlsStart < 0 && FaithfulScreens.IsModal(screen.Id)) _modalControlsStart = controls.Count;
            if (_messageControlsStart < 0 && screen.Id == "message") _messageControlsStart = controls.Count;
            if (screen.Id == "editor") controls.AddRange(CharacterEditor.EditorBackdrop());
            int rangeStart = controls.Count;
            controls.AddRange(screen.Controls.Where(c => !MeitouMainMenu ||
                !c.Properties.TryGetValue("ImageResource", out var resource) || resource != "Kenshi_TitleScreen"));
            if (screen.Id == "title" && MeitouMainMenu && !Frontend.ShowCredits) AddTitleMark(controls);
            if (NativeMeitouHud
                && (Ui.Hud.MeitouInventoryWindows.HandlesScreen(screen.Id) || Ui.Hud.MeitouMyGuiScreens.HandlesScreen(screen.Id))
                && controls.Count > rangeStart)
                _nativeSkinnedRanges.Add((rangeStart, controls.Count));
        }

        if (addTutorials && !tutorialsAdded) TutorialWindow.AddTutorialPanel(controls);
    }

    /// <summary>
    /// Adds the popup mod overlays over the screens just added (<see cref="PopupIndex"/>). With the native Meitou HUD they are painted after the
    /// windows the HUD skins (<see cref="_popupControlsStart"/>), so a popup is on top of the game's windows both to the eye and to the pointer.
    /// </summary>
    void AddPopupOverlays(List<UiControl> controls, IReadOnlyList<UiControl> popups)
    {
        int at = PopupIndex(NativeMeitouHud, _modalControlsStart, controls.Count);
        InsertControls(controls, at, popups);
        if (NativeMeitouHud && popups.Count > 0) _popupControlsStart = at;
    }

    /// <summary>
    /// Where the popup mod overlays go among <paramref name="count"/> arranged controls: over every screen, and with the native Meitou HUD
    /// (<paramref name="nativeHud"/>) under the first modal one (<paramref name="modalStart"/>, -1 when none is open), which that HUD paints over
    /// them. In the Faithful style they stay over the modal screens too.
    /// </summary>
    internal static int PopupIndex(bool nativeHud, int modalStart, int count) => nativeHud && modalStart >= 0 ? Math.Min(modalStart, count) : count;

    /// <summary>
    /// Puts <paramref name="added"/> at <paramref name="at"/> among the arranged controls: the screens' starts recorded at or after that place move
    /// along.
    /// </summary>
    void InsertControls(List<UiControl> controls, int at, IReadOnlyList<UiControl> added)
    {
        controls.InsertRange(at, added);
        if (_modalControlsStart >= at) _modalControlsStart += added.Count;
        if (_messageControlsStart >= at) _messageControlsStart += added.Count;
        for (int i = 0; i < _nativeSkinnedRanges.Count; i++)
        {
            var (start, end) = _nativeSkinnedRanges[i];
            if (start >= at) _nativeSkinnedRanges[i] = (start + added.Count, end + added.Count);
        }
    }

    /// <summary>
    /// The Meitou title's mark, top right: the logo once it is loaded, the word until then.
    /// </summary>
    void AddTitleMark(List<UiControl> controls)
    {
        if (TitleMenu.TitleLogoReady())
        {
            float logoWidth = Math.Min(Width * 0.3f, Height * 0.6f);
            controls.Add(new("MeitouTitle", "ImageBox", new(Width * 0.975f - logoWidth, Height * 0.04f, logoWidth, logoWidth * 0.469f), "", "", "",
                true, new Dictionary<string, string> { ["ImageTexture"] = TitleMenu.TitleLogoTexture }, Vector4.Zero, Pickable: false));
        }
        else
            controls.Add(new("MeitouTitle", "TextBox", new(Width * 0.6f, Height * 0.04f, Width * 0.37f, Height * 0.14f), "KENSHI", "", "", true,
                new Dictionary<string, string> { ["FontName"] = "Meitou_TitleFont", ["TextAlign"] = "Right VCenter" },
                Vector4.Zero, new Vector4(0.89f, 0.84f, 0.71f, 1), TextScale: Height / 720f));
    }

    /// <summary>
    /// Every frame over the base: what moves with the camera or real time. The name tags, ground item labels and task bars go under everything (the
    /// original's Back layer); the floaters and speech bubbles just over them, under the HUD and every screen, the map included (its Dialog layer,
    /// below Middle where the HUD is, <c>core_layer.xml</c>).
    /// </summary>
    void AddFrameControls(List<UiControl> controls, bool hud)
    {
        if (hud) TutorialWindow.AddTutorialHighlight(controls);
        _noticesStart = controls.Count;
        if (!NativeMeitouHud && Chat.Typing) ChatPanel.Add(controls);
        if (!NativeMeitouHud)
        {
            float nextY = FaithfulBannerStartY(controls);
            int banners = controls.Count;
            if (hud)
            {
                ChristmasNotice?.AddBanner(this, controls, ref nextY);
                PvpZoneBanner.AddBanner(controls, ref nextY);
                Exchange.AddBanner(controls, ref nextY);
                DismantleStash.AddBanner(controls, ref nextY);
                TownShops.AddBanner(controls, ref nextY);
                CarryOffers.AddBanner(controls, ref nextY);
            }

            MoveUnderModals(controls, banners);
            MessageRoller.AddNotice(controls, nextY);
        }
        _noticesEnd = controls.Count;
        InventoryWindows.AddInventoryDrag(controls);
        ItemsWindow.AddDrag(controls);
        OrdersPanel.AddJobDrag(controls);
        Production.AddQueueDrag(controls);

        AddUnderLayers(controls);

        Build.AddBuildReadout(controls);
        PointerPanel.AddPointerChance(controls);
        PointerPanel.AddPointerRefill(controls);
        ContextMenuWindow.AddContextMenu(controls);
        if (!NativeMeitouHud) ChatPanel.AddPopup(controls);
        FeedbackPanel.AddShortcuts(controls);
        MemoryWarning.AddMemoryWarning(controls);
    }

    /// <summary>
    /// Moves the banners, <paramref name="controls"/> from <paramref name="start"/> on, under the first modal dialog while one is open: the dialog
    /// takes every press then, so nothing of theirs may show over it.
    /// </summary>
    void MoveUnderModals(List<UiControl> controls, int start)
    {
        int modal = _modalControlsStart;
        if (!ModalOpen || modal < 0 || modal >= start || start == controls.Count) return;

        var banners = controls.GetRange(start, controls.Count - start);
        controls.RemoveRange(start, banners.Count);
        controls.InsertRange(modal, banners);
    }

    /// <summary>
    /// Top relative Y where Faithful HUD notification banners start, pushed below <c>PausedPanel</c> or <c>LoadingPanel</c> whenever visible in the
    /// top-center band so banners never overlap them.
    /// </summary>
    float FaithfulBannerStartY(List<UiControl> controls)
    {
        float startY = 0.012f;
        if (Width <= 0f || Height <= 0f) return startY;

        foreach (var c in controls)
        {
            if (c.Name is not ("PausedPanel" or "LoadingPanel")) continue;
            if (c.Bounds.Width <= 0f || c.Bounds.Height <= 0f) continue;

            float x0 = c.Bounds.X / Width;
            float x1 = (c.Bounds.X + c.Bounds.Width) / Width;
            float y0 = c.Bounds.Y / Height;
            float y1 = (c.Bounds.Y + c.Bounds.Height) / Height;
            if (y0 < 0.35f && x0 < 0.72f && x1 > 0.28f)
                startY = MathF.Max(startY, y1 + CarryOfferBanner.FaithfulBannerGap);
        }

        return startY;
    }

    /// <summary>
    /// Puts the name tags, ground item labels and task bars, then the floaters and speech bubbles, under <paramref name="controls"/> (gathered in
    /// lists kept across frames, inserted with one move). With the native Meitou HUD, whose docks are painted before the controls, they are kept
    /// in <see cref="_underHudLayer"/> for <see cref="DrawGameUi"/> to paint before the docks.
    /// </summary>
    void AddUnderLayers(List<UiControl> controls)
    {
        _nameTagLayer.Clear();
        GroundItemPicks.AddItemLabels(_nameTagLayer);
        StealthView.AddNameTags(_nameTagLayer);
        StealthView.AddTaskBars(_nameTagLayer);
        TownShops.AddNameTags(_nameTagLayer);
        _dialogLayer.Clear();
        DamageFloaters.AddFloaters(_dialogLayer);
        SpeechBubbles.AddSpeech(_dialogLayer);
        if (!NativeMeitouHud && !Chat.Typing) ChatPanel.Add(_dialogLayer);
        if (!NativeMeitouHud) VoicePanel.Add(_dialogLayer);

        _nameTagLayer.AddRange(_dialogLayer);
        _underHudLayer.Clear();
        if (NativeMeitouHud) _underHudLayer.AddRange(_nameTagLayer);
        else
        {
            controls.InsertRange(0, _nameTagLayer);
            _noticesStart += _nameTagLayer.Count;
            _noticesEnd += _nameTagLayer.Count;
        }
        _nameTagLayer.Clear();
        _dialogLayer.Clear();
    }

    /// <summary>
    /// The HUD arranged from <paramref name="b"/>, reused while the bindings and <see cref="_hudKey"/> stay the same.
    /// </summary>
    internal List<UiControl> ArrangeHud(UiBindings b)
    {
        (MyGuiLayout, int, int, IReadOnlyList<string>, GameLanguage) key = (FaithfulHud, Width, Height, UiResources.Layers, Loc.Language);
        if (_hudBindings is null || !key.Equals(_hudKey) || ++_hudReuses >= HudRearrangeCalls || !b.ContentEquals(_hudBindings))
        {
            _hudControls = MyGuiPresentation.Arrange(FaithfulHud, Width, Height, b, UiResources.Layers);
            (_hudBindings, _hudKey, _hudReuses) = (b, key, 0);
        }
        return [.. _hudControls];
    }

    /// <summary>
    /// A copy of the base for this frame (the caller adds to it), made again when its key changed,
    /// something in it animates, or it is <see cref="UiReuseSeconds"/> old.
    /// </summary>
    List<UiControl> ArrangedBase(bool hud)
    {
        var key = BaseKey(hud);
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        bool fresh = _uiBaseKey is { } kept && kept == key && FaithfulScreens.OpenScreensAre(_uiBaseScreens) && !UiAnimating
            && System.Diagnostics.Stopwatch.GetElapsedTime(_uiBaseAt, now).TotalSeconds < UiReuseSeconds;
        if (!fresh)
        {
            _uiBase = ArrangeBase(hud);
            (_uiBaseKey, _uiBaseScreens, _uiBaseAt) = (key, FaithfulScreens.OpenScreens.ToArray(), now);
        }

        _frameControls.Clear();
        _frameControls.AddRange(_uiBase);
        return _frameControls;
    }

    /// <summary>
    /// This frame's base key.
    /// </summary>
    UiBaseKey BaseKey(bool hud) => new(Session.CurrentSnapshot, Mouse, Width, Height, UiMode, Loc.Language, UiInput, TownPanel.ShownTown,
        TutorialWindow.TutorialShown, Session.Simulation.Speed, Session.Simulation.IsPaused, hud, CtrlHeld, AltHeld, FeedbackPanel.ShotWithoutMenus);

    /// <summary>
    /// The base shows something that moves on real time or with the camera: it is arranged every frame.
    /// </summary>
    bool UiAnimating => TitleOpen || CharacterEditor.EditorOpen || Frontend.ShowCredits || BiomeBanner.BiomeShown || PvpZoneBanner.Animating
        || WorldMap.MapShown
        || CharactersWindow.Shown || ItemsWindow.Shown || SpawnWindow.Shown || ResearchWindow.Shown || (!NativeMeitouHud && RelationsEditor.Shown)
        || (!NativeMeitouHud && RulesPrompt.IsOpen && !RulesPrompt.TimerComplete)
        || PortraitBar.PortraitFlashes.Count > 0 || Exchange.IsFlashing
        || TutorialWindow.TutorialFlashes.Count > 0 || SquadTabAlerts.Animating || FaithfulScreens.CapturesPointer || _uiHost.Animating;

    #endregion

    #region Clicks and actions

    /// <summary>
    /// The squad bar member last clicked, for the double click (-1 for none).
    /// </summary>
    int _lastMemberClick = -1;
    /// <summary>
    /// When <see cref="_lastMemberClick"/> was clicked (a <see cref="System.Diagnostics.Stopwatch"/> timestamp).
    /// </summary>
    long _lastMemberClickAt;

    /// <summary>
    /// The interface control a left press went down on that acts on the release over it (a click, as the original's buttons:
    /// docs/formats/mygui.md "Clicks"): its name, action and argument, and where the press was; null: none.
    /// </summary>
    (string Name, string Action, string Argument, Vector2 Start)? _hudPress;

    /// <summary>
    /// Whether a point is over the interface: an open screen or an arranged control.
    /// </summary>
    public bool ContainsUi(Vector2 p)
    {
        if (!UiVisible) return false;
        if (NativeMeitouHud && HudComposer!.Contains(p)) return true;
        var controls = ArrangeUi();
        return FaithfulScreens.Contains(p) || MyGuiPresentation.HitTest(controls, p.X, p.Y) is not null;
    }

    /// <summary>
    /// The topmost <see cref="UiOverlayLayer.Popup"/> mod overlay control at <paramref name="p"/> in <paramref name="controls"/>, or null.
    /// Popup overlays draw over the native Meitou HUD's docks and over <see cref="FaithfulScreens"/>, so their input is tested before either; the
    /// windows the native HUD skins draw over them and lie after them in <paramref name="controls"/>, so they win there.
    /// </summary>
    UiControl? PopupOverlayAt(IReadOnlyList<UiControl> controls, Vector2 p) =>
        _uiHost.HasOverlayNodes && MyGuiPresentation.HitTest(controls, p.X, p.Y) is { } c && UiHost.LayerOf(c) == UiOverlayLayer.Popup ? c : null;

    /// <summary>
    /// Whether <paramref name="p"/> lies over a <see cref="UiOverlayLayer.Popup"/> mod overlay control.
    /// </summary>
    internal bool OverPopupOverlay(Vector2 p) => UiVisible && PopupOverlayAt(ArrangeUi(), p) is not null;

    /// <summary>
    /// Whether a mod overlay control the native Meitou HUD draws over its docks is the topmost control at <paramref name="p"/>: the press is that
    /// control's then, not the HUD's under it.
    /// </summary>
    internal bool ModOverlayOverHud(Vector2 p)
    {
        if (!UiVisible || !NativeMeitouHud) return false;

        var controls = ArrangeUi();
        return TopIsModOverlay(controls, _modOverlayOverHudEnd, p);
    }

    /// <summary>
    /// Whether the topmost control at <paramref name="p"/> in <paramref name="controls"/> lies before <paramref name="overlayEnd"/>, where the mod
    /// overlay controls drawn over the native Meitou HUD end: a control after them (a screen, a popup overlay) covering <paramref name="p"/> wins.
    /// </summary>
    internal static bool TopIsModOverlay(IReadOnlyList<UiControl> controls, int overlayEnd, Vector2 p)
    {
        int top = MyGuiPresentation.HitIndex(controls, p.X, p.Y);
        return top >= 0 && top < overlayEnd;
    }

    /// <summary>
    /// The tutorial tip or tutorial popup control under <paramref name="p"/> when no modal dialog is open; null otherwise.
    /// </summary>
    internal UiControl? TutorialOverlayAt(IReadOnlyList<UiControl> controls, Vector2 p) =>
        !ModalOpen && MyGuiPresentation.HitTest(controls, p.X, p.Y) is { } c && c.Name.StartsWith("tutorial-", StringComparison.Ordinal)
            ? c : null;

    /// <summary>
    /// The control of the classic HUD's open chat, notices and banners under <paramref name="p"/> when it is the topmost there and no modal dialog
    /// is open; null otherwise. They are drawn over the open windows, so a press on them is theirs, not the window's under them.
    /// </summary>
    UiControl? NoticeAt(IReadOnlyList<UiControl> controls, Vector2 p)
    {
        if (ModalOpen || _noticesStart == _noticesEnd) return null;

        int top = MyGuiPresentation.HitIndex(controls, p.X, p.Y);
        return top >= _noticesStart && top < _noticesEnd ? controls[top] : null;
    }

    /// <summary>
    /// Whether <paramref name="p"/> lies over the open chat, a notice or a banner of the classic HUD (<see cref="NoticeAt"/>).
    /// </summary>
    internal bool OverNotice(Vector2 p) => UiVisible && !NativeMeitouHud && NoticeAt(ArrangeUi(), p) is not null;

    /// <summary>
    /// Whether the native Meitou HUD composer may take pointer or wheel input at <paramref name="p"/>: always over an active native frontend modal
    /// dialog, over its floating overlay layer unless a popup mod overlay (<paramref name="overPopup"/>), painted over that layer, covers
    /// <paramref name="p"/> outside HUD Edit Mode, otherwise only when no faithful screen, popup mod overlay or mod overlay drawn over the HUD
    /// (<see cref="ModOverlayOverHud"/>) covers <paramref name="p"/>: input follows what is drawn on top.
    /// </summary>
    internal bool HudComposerTakesPointer(Vector2 p, bool overPopup) =>
        NativeFrontendDialogActive
        || (CharacterEditor.EditorOpen && HudComposer!.ContainsOverlay(p))
        || !ModalOpen && (HudComposer!.ContainsOverlay(p) && (!overPopup || HudComposer.EditOverlay.Active)
            || !FaithfulScreens.Contains(p) && !overPopup && !ModOverlayOverHud(p));

    /// <summary>
    /// A left press on interface control <paramref name="c"/>: an overlay edit box takes it, else any focused edit box is blurred. A squad portrait
    /// (selected on the press, docs/game/ui-input.md "Squad bar portraits") and a mod node held for the release or drags get the press at once;
    /// any other control waits for the release over it (<see cref="ClickHudControl"/>).
    /// </summary>
    void PressHudControl(UiControl c, Vector2 p)
    {
        if (FaithfulScreens.PressOverlayEdit(c, p)) return;
        if (!NativeMeitouHud && ChatPanel.TryPointerDown(c, p)) return;

        FaithfulScreens.Blur();
        if (c.Action == "member" || _uiHost.ActsOnPress(c))
            _uiHost.Press(c, p);
        else
            _hudPress = (c.Name, c.Action, c.Argument, p);
    }

    /// <summary>
    /// The left button's release at <paramref name="p"/>: the control pressed acts when the release is over it (moved off, nothing happens).
    /// </summary>
    void ClickHudControl(Vector2 p)
    {
        if (_hudPress is not { } pressed) return;

        _hudPress = null;
        if (!UiVisible || MyGuiPresentation.HitTest(ArrangeUi(), p.X, p.Y) is not { } c) return;
        if (c.Name != pressed.Name || c.Action != pressed.Action || c.Argument != pressed.Argument) return;

        if (SquadWindows.SquadTabClick(c)) return;
        if (!NativeMeitouHud && ChatPanel.TryClick(c)) return;
        if (!NativeMeitouHud && ChristmasNotice?.TryClick(this, c) == true) return;
        if (!NativeMeitouHud && (Exchange.TryClickBanner(c) || DismantleStash.TryClickBanner(c) || TownShops.TryClickBanner(c))) return;
        if (!NativeMeitouHud && CarryOffers.TryClickBanner(c)) return;
        if (c.Action.StartsWith("faithful:", StringComparison.Ordinal))
        {
            ToggleOverviewTab(c);
            return;
        }

        _uiHost.Click(c, pressed.Start, p);
    }

    /// <summary>
    /// An overview shortcut button (research, squads, or the overview's first tab): opens the overview on its tab; a click on the open tab's button
    /// closes it.
    /// </summary>
    void ToggleOverviewTab(UiControl c)
    {
        int tab = c.Name == "ShortcutTechButton" ? 2 : c.Name == "ShortcutSquadButton" ? 4 : 0;
        if (FaithfulScreens.IsOpen("overview") && FaithfulScreens.GetTab("overview", "TabsMain") == tab)
        {
            FaithfulScreens.Close("overview");
        }
        else
        {
            FaithfulScreens.Open("overview");
            FaithfulScreens.SetTab("overview", "TabsMain", tab);
        }

        UpdateMenuPause();
    }

    /// <summary>
    /// A button press on the interface: to the first that takes it (popup mod overlays, then the inventory, the map, the squad windows, the screens,
    /// and the HUD's controls); false when none did.
    /// </summary>
    bool UiMouseDown(Vector2 p)
    {
        if (!UiVisible) return false;
        if (!NativeMeitouHud && Chat.ChannelsPopupOpen && !ChatPanel.ContainsPopup(p)) Chat.ChannelsPopupOpen = false;
        var controls = ArrangeUi();
        if (!NativeMeitouHud && Chat.ChannelsPopupOpen && MyGuiPresentation.HitTest(controls, p.X, p.Y) is { } chatPopup
            && Multiplayer.FaithfulChatPanel.IsPopupInteractive(chatPopup.Name))
        {
            PressHudControl(chatPopup, p);
            return true;
        }
        if (PopupOverlayAt(controls, p) is { } popup)
        {
            PressHudControl(popup, p);
            return true;
        }
        if (InventoryWindows.Held is null && TutorialOverlayAt(controls, p) is { } tutorial)
        {
            PressHudControl(tutorial, p);
            return true;
        }
        if (InventoryWindows.Held is null && NoticeAt(controls, p) is { } notice)
        {
            PressHudControl(notice, p);
            return true;
        }
        if (ModScreenPointerDown(p, MouseButton.Left)) return true;
        if (InventoryWindows.InventoryPointerDown(p)) return true;
        if (ScreenThumbDown(p)) return true;
        if (ItemsWindow.PointerDown(p)) return true;
        if (WorldMap.MapPointerDown(p, MouseButton.Left)) return true;
        if (SquadWindows.SquadPointerDown(p)) return true;
        if (FaithfulScreens.PointerDown(p, Production.QueuePointerDown))
        {
            UpdateMenuPause();
            return true;
        }
        if (OrdersPanel.JobDragStart(controls, p)) return true;
        if (MyGuiPresentation.HitTest(controls, p.X, p.Y) is not { } c) return false;

        // By name: the thumb has no action.
        if (ScrollBars.HudScrollKey(c.Name) is { } key)
        {
            if (c.Name.EndsWith("-thumb", StringComparison.Ordinal)) ScrollBars.ScrollThumbDown(key, c, p);
            else ScrollBars.HudScrollAction(key, c.Action);
            return true;
        }
        PressHudControl(c, p);
        return true;
    }

    /// <summary>
    /// A press on an extension's control in a faithful screen that its node takes itself (<see cref="UiHost.PressScreen"/>: a left press held for
    /// drags or the release, another button asked for); false for anything else.
    /// </summary>
    bool ModScreenPointerDown(Vector2 p, MouseButton button) =>
        _uiHost.HasScreenControls && FaithfulScreens.HitTest(p) is { } hit && _uiHost.PressScreen(hit.Screen, hit.Control.Name, p, button);

    /// <summary>
    /// A press on a scrollbar thumb of a faithful screen, modal ones too (the message box's text, #2684), which the inventory's press leaves
    /// while a modal is open (<see cref="Ui.ScrollBars.ScrollThumbDown"/>).
    /// </summary>
    bool ScreenThumbDown(Vector2 p) => FaithfulScreens.HitTest(p) is { } hit && ScrollBars.ScrollThumbDown(hit.Screen, hit.Control, p);

    /// <summary>
    /// A press of another button than the left on an extension's node asking for it (<see cref="UiPointerEvents.Buttons"/>): on a popup overlay,
    /// then in a faithful screen, else on the HUD overlay. False when none takes it, so the game handles the press.
    /// </summary>
    bool ModButtonDown(MouseButton button, Vector2 p)
    {
        if (!UiVisible) return false;
        if (_uiHost.HasOverlayNodes && PopupOverlayAt(ArrangeUi(), p) is { } popup) return _uiHost.ButtonPress(popup, p, button);
        if (FaithfulScreens.HitTest(p) is not null) return ModScreenPointerDown(p, button);

        return _uiHost.HasOverlayNodes && MyGuiPresentation.HitTest(ArrangeUi(), p.X, p.Y) is { } c && _uiHost.ButtonPress(c, p, button);
    }

    /// <summary>
    /// A mod overlay text box's event (<see cref="UiHost.DispatchText"/>); false for a screen's.
    /// </summary>
    internal bool OverlayText(MyGuiEvent e) => _uiHost.DispatchText(e);

    /// <summary>
    /// The F1 key and the HLP button share one handler: toggle the Tutorials window (FUN_1406e1f20; ui-screens.md).
    /// </summary>
    void ToggleHelpWindow()
    {
        if (FaithfulScreens.IsOpen("tutorials"))
            FaithfulScreens.Close("tutorials");
        else
            FaithfulScreens.Open("tutorials");
    }

    /// <summary>
    /// The inventory or stats button: opens the window, or closes it when it is open. The inventory button acts on the lead's window, whichever
    /// shows it: the lead's pinned window closes too (the original's toggle finds the window in its per-character table and closes it,
    /// <c>FUN_1406e6f10</c>, Verified by decompile), and a closed one opens as one window, never a second beside the pinned one.
    /// </summary>
    internal void ToggleWindow(string action)
    {
        // toggle_inventory does nothing, opening or closing, without a living lead of the player's (FUN_140724980); the selection holds only
        // player characters.
        var lead = InventoryWindows.InventoryOwner();
        bool inventory = action == "inventory";
        if (inventory && (lead is null || lead.Body is { Dead: true })) return;

        if (inventory && InventoryWindows.PinnedWindowOf(lead!.Id) is { } slot) FaithfulScreens.Close(slot);
        else if (inventory && FaithfulScreens.IsOpen(action)) InventoryWindows.CloseCharacterWindow();
        else if (FaithfulScreens.IsOpen(action)) FaithfulScreens.Close(action);
        else OpenWindow(action);
    }

    /// <summary>
    /// Opens the closed window of the inventory or stats button.
    /// </summary>
    void OpenWindow(string action)
    {
        FaithfulScreens.Open(action);
        if (action == "inventory") InventoryLayout.PlaceCharacterWindow();
    }

    /// <summary>
    /// Runs an interface action: the speed buttons, the windows, the orders and the rest of the HUD's buttons.
    /// </summary>
    internal void ExecuteUiAction(string action, string argument)
    {
        InterfaceSounds.SoundForAction(action, argument);
        if (action.StartsWith("speed:", StringComparison.Ordinal))
            PressButton(int.Parse(action[6..], CultureInfo.InvariantCulture));
        else if (action is "inventory" or "stats") ToggleWindow(action);
        else if (action == "help") ToggleHelpWindow();
        else if (action == "extendedstats") ToggleInfoPanel();
        else if (action is "floor-up" or "floor-down") Floor?.Step(action == "floor-up" ? 1 : -1);
        else if (action == "build") Build.ToggleBuildMode();
        else if (action == "context") ContextMenuWindow.ContextAction(argument);
        else if (action == "squad") Select(ActiveSquadMembers(), false);
        else if (action == "member")
        {
            // A portrait click selects (Shift: adds), a double click centres and follows (docs/game/ui-input.md section 7).
            int index = int.Parse(argument, CultureInfo.InvariantCulture);
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            bool doubleClick = index == _lastMemberClick
                && System.Diagnostics.Stopwatch.GetElapsedTime(_lastMemberClickAt, now).TotalSeconds <= DoubleTapSeconds;
            (_lastMemberClick, _lastMemberClickAt) = (doubleClick ? -1 : index, now);
            SelectMember(index, InventoryWindows.PressShift, doubleClick);
        }
        else if (action == "stop") Say(new StopCommand(SelectedIds()) { Tick = Session.CommandTick });
        else if (action == "medic") Say(new Simulation.FirstAid.MedicJobCommand(SelectedIds(), SlowModifier) { Tick = Session.CommandTick });
        else if (action == "rescue") Say(new Simulation.Carrying.RescueJobCommand(SelectedIds(), SlowModifier) { Tick = Session.CommandTick });
        else if (action == "prospect") Prospecting.ProspectAction();
        else if (action == BuildingModButtons.Action) BuildingSelection.ModButtons.Press(argument);
        else if (action == BuildingModButtons.BarAction) BuildingSelection.ModButtons.PressBar(argument);
        else if (action == CharacterModLines.Action) HudPanels.ModLines.Press(argument);
        else if (action == JobModButtons.Action) OrdersPanel.ModButtons.Press(argument);
        else if (action.StartsWith("building-", StringComparison.Ordinal) || action.StartsWith("machine-", StringComparison.Ordinal))
            BuildingSelection.BuildingAction(action, argument);
        else if (action == Multiplayer.HubWindow.OpenAction) HubWindow.Open();
        else if (action == "tutorial") TutorialWindow.TutorialAction(argument);
        else if (action == "job-remove") OrdersPanel.RemoveJob(argument);
        else if (action == "job-reach") OrdersPanel.CycleJobReach(argument);
        else if (action.StartsWith("order.", StringComparison.Ordinal) && Enum.TryParse(action[6..], out CharacterOrders order))
            Say(new OrdersCommand(SelectedIds(), order) { Tick = Session.CommandTick });
        else if (action.StartsWith("runspeed.", StringComparison.Ordinal))
        {
            int step = int.Parse(action[9..], CultureInfo.InvariantCulture);
            Say(new RunSpeedCommand(SelectedIds(), step) { Tick = Session.CommandTick });
        }
    }

    /// <summary>
    /// Whether the interface takes the pointer: a screen or drag that captures it, or an item lifted.
    /// </summary>
    public bool UiCapturesPointer => UiHoldsPointer || (UiVisible && NativeMeitouHud && HudComposer!.CapturesPointer);

    /// <summary>
    /// <see cref="UiCapturesPointer"/> without a text box of the Meitou HUD that only has the keyboard: a press beside it is the world's.
    /// </summary>
    internal bool UiHoldsPointer => UiVisible && (FaithfulScreens.CapturesPointer || WorldMap.MapDrag is not null
        || InventoryWindows.LiftPress is not null || ScrollBars.ScrollDrag is not null || Production.QueueCapturesPointer
        || _uiHost.CapturesPointer || (NativeMeitouHud && HudComposer!.HoldsPointer));

    /// <summary>
    /// A modal screen (the Esc menu, a message box) is up: the pointer is the interface's, even in the free camera.
    /// </summary>
    public bool ModalOpen => UiVisible && FaithfulScreens.HasModal;

    /// <summary>
    /// The one test for whether a server's prompt (its rules, a warning, the message of the day) can open now: seated in a world that shows, out of the
    /// title, with the interface up and no other modal window or confirmation open.
    /// </summary>
    internal bool CanPrompt(Host.Replica.ReplicaConnection connection) =>
        connection is { State: LinkState.Seated, Latest: not null } && UiVisible && !TitleOpen && !ModalOpen && Frontend.PendingConfirmation is null;

    /// <summary>
    /// The faithful screens open, bottom first (the play benchmark says which modal one stopped the game).
    /// </summary>
    public IReadOnlyList<string> OpenScreens => FaithfulScreens.OpenScreens;

    /// <summary>
    /// The widgets a click can reach in the last arranged frame (the topmost control at its own centre): the HUD and its panels in either UI mode and
    /// the open screens, for the agent control channel (ui-tree, ui-click). Screen is the faithful screen's id, "hud" for the rest.
    /// </summary>
    internal IEnumerable<(string Screen, UiControl Control)> UiClickables()
    {
        if (!UiVisible) yield break;
        var controls = ArrangeUi();
        var owner = new Dictionary<UiControl, string>(ReferenceEqualityComparer.Instance);
        foreach (var screen in FaithfulScreens.LastFrame)
            foreach (var c in screen.Controls) owner[c] = screen.Id;
        foreach (var c in controls)
        {
            float cx = c.Bounds.X + c.Bounds.Width / 2, cy = c.Bounds.Y + c.Bounds.Height / 2;
            if (!c.Enabled || c.Bounds.Width < 2 || c.Bounds.Height < 2 || cx < 0 || cy < 0 || cx > Width || cy > Height)
                continue;
            if (c.Type != "Button" && c.Action.Length == 0) continue;
            if (MyGuiPresentation.HitTest(controls, cx, cy) is { } top && ReferenceEquals(top, c))
                yield return (owner.GetValueOrDefault(c, "hud"), c);
        }
    }

    /// <summary>
    /// A left click at <paramref name="p"/> through the game's own pointer path (press and release).
    /// </summary>
    internal void UiClickAt(Vector2 p)
    {
        MouseDown(MouseButton.Left, p, false);
        MouseUp(MouseButton.Left, p, false);
    }

    /// <summary>
    /// Opens a registered faithful screen by id (the agent control channel); false when there is none.
    /// </summary>
    internal bool OpenFaithfulScreen(string id)
    {
        if (!FaithfulScreens.IsRegistered(id)) return false;
        FaithfulScreens.Open(id);
        UpdateMenuPause();
        return true;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// The rule-of-thirds camera grid (Shift+;, toggle_camera_grid, event 0x29: the widget "CameraGrid", <c>FUN_1406e5fc0</c>), under the interface.
    /// </summary>
    bool _cameraGrid;
    /// <summary>
    /// Frames left before the screenshot with the camera grid hidden is taken.
    /// </summary>
    int _gridHold;
    /// <summary>
    /// The camera grid was hidden for a screenshot and is shown again after it.
    /// </summary>
    bool _gridRestore;

    /// <summary>
    /// The original's background-loading bar, drawn over the interface in the Faithful mode (the host steps it).
    /// </summary>
    internal ResourceLoadBar? LoadBar { get; set; }

    /// <summary>
    /// Draws the interface: the camera grid, with the native Meitou HUD the name tags and the like under its docks, the arranged controls and the
    /// Faithful background-loading bar.
    /// </summary>
    void DrawGameUi(DebugOverlay overlay, int width, int height, DebugOverlay.OverlayPass? pass = null)
    {
        IReadOnlyList<UiControl> controls = ArrangeUi();
        TacticalPings.UpdateAudio(Session.CurrentSnapshot);
        if (_cameraGrid) DrawCameraGrid(overlay, width, height);

        // The same text size as the main call below: the painter's recordings are kept only while it stays the same.
        float minimumTextPixels = TitleOpen ? 0 : StandardPixels;
        if (NativeMeitouHud)
        {
            // Flush anything queued in the overlay (camera grid, drag box) when the caller shares an OverlayPass (MetalGameLoop),
            // then render all 7 UI layers through MeitouUiRenderer in a single GPU render pass.
            overlay.Flush(width, height, null, pass);
            pass?.Flush();

            HudComposer!.BeginGameFrame(width, height, UiTextures);
            HudComposer.DrawWorldPings(this, width, height);
            if (_underHudLayer.Count > 0)
            {
                HudComposer.DrawControlSlice(this, null, width, height, _underHudLayer, Mouse, SpeedButtonAction,
                    minimumTextPixels, beginFrame: false, resetEditBoxes: false, flush: false);
            }

            HudComposer.DrawHudLayer(this, null, width, height, beginFrame: false, flush: false);

            int topStart = Math.Clamp(_topControlsStart, 0, controls.Count);
            int modalStart = _modalControlsStart >= 0 ? Math.Min(_modalControlsStart, topStart) : topStart;
            int messageStart = _messageControlsStart >= 0 ? Math.Min(_messageControlsStart, topStart) : topStart;

            int overStart = _popupControlsStart >= 0 ? Math.Min(_popupControlsStart, modalStart) : modalStart;

            // The popup mod overlays, then the modal screens, over the windows the composer paints (AddPopupOverlays).
            if (overStart > 0)
                DrawMeitouControlSlice(controls, 0, overStart, width, height, minimumTextPixels);
            HudComposer.DrawOverlayLayer(this, null, width, height, controls, flush: false);
            if (messageStart > overStart)
                DrawMeitouControlSlice(controls, overStart, messageStart, width, height, minimumTextPixels);
            HudComposer.DrawFrontendLayer(this, null, width, height, controls, flush: false);
            if (messageStart < controls.Count)
                DrawMeitouControlSlice(controls, messageStart, controls.Count, width, height, minimumTextPixels);
            HudComposer.FlushGameFrame(overlay.Target);
        }
        else
        {
            // Queued before the painter, which draws what the overlay holds first: the pings go under the interface.
            TacticalPings.DrawFaithfulWorld(overlay, width, height);
            if (_underHudLayer.Count > 0)
                UiPainter?.Draw(_underHudLayer, width, height, Mouse, SpeedButtonAction, minimumTextPixels, pass);
            if (UiMode == UiMode.Faithful && LoadBar is { Visible: true } bar)
                controls = [.. controls, .. bar.Controls(UiResources, width, height)];
            UiPainter?.Draw(controls, width, height, Mouse, SpeedButtonAction, minimumTextPixels, pass);
            TacticalPings.DrawFaithfulMenu(overlay);
            overlay.Flush(width, height, null, pass);
        }
    }

    /// <summary>
    /// Queues the slice <c>[start..end)</c> of <paramref name="controls"/> onto <see cref="HudComposer"/> (<see cref="MeitouUiRenderer"/>),
    /// omitting ranges and overlay controls already rendered natively by <see cref="HudComposer"/>.
    /// </summary>
    void DrawMeitouControlSlice(IReadOnlyList<UiControl> controls, int start, int end, int width, int height, float minimumTextPixels)
    {
        if (end <= start) return;

        _filteredSlice.Clear();
        for (int i = start; i < end; i++)
        {
            if (InNativeSkinnedRange(i)) continue;
            var c = controls[i];
            if (Ui.Hud.MeitouContextMenu.HandlesControl(c) || Ui.Hud.MeitouMyGuiScreens.HandlesOverlayControl(c)) continue;
            _filteredSlice.Add(c);
        }

        if (_filteredSlice.Count > 0)
        {
            HudComposer!.CoverWith(_filteredSlice);
            HudComposer.DrawControlSlice(this, null, width, height, _filteredSlice, Mouse, SpeedButtonAction, minimumTextPixels,
                beginFrame: false, resetEditBoxes: false, flush: false);
        }
    }

    /// <summary>
    /// Whether control index <paramref name="index"/> lies inside a screen painted natively by <see cref="Ui.Hud.HudComposer"/>.
    /// </summary>
    bool InNativeSkinnedRange(int index)
    {
        for (int i = 0; i < _nativeSkinnedRanges.Count; i++)
        {
            var (s, e) = _nativeSkinnedRanges[i];
            if (index >= s && index < e) return true;
        }

        return false;
    }

    /// <summary>
    /// Draws what stays visible with the interface hidden (F7, <c>hud hide</c>): mod overlay nodes that ask for it
    /// (<see cref="UiNode.ShowWithHudHidden"/>), and speech bubbles when <paramref name="speech"/> is set (photo mode's Dialogue row).
    /// </summary>
    public void DrawSpeechOnly(DebugOverlay overlay, int width, int height, DebugOverlay.OverlayPass? pass = null, bool speech = false)
    {
        Width = width;
        Height = height;
        var controls = new List<UiControl>();
        if (speech) SpeechBubbles.AddSpeech(controls);
        controls.AddRange(_uiHost.ArrangeHudHidden(UiMode, width, height));
        if (controls.Count == 0) return;

        if (NativeMeitouHud)
        {
            overlay.Flush(width, height, null, pass);
            pass?.Flush();
            HudComposer!.DrawControlSlice(this, overlay.Target, width, height, controls, Mouse, SpeedButtonAction,
                minimumTextPixels: StandardPixels, beginFrame: true, resetEditBoxes: true);
        }
        else
        {
            UiPainter?.Draw(controls, width, height, Mouse, SpeedButtonAction, minimumTextPixels: StandardPixels, pass: pass);
            overlay.Flush(width, height, null, pass);
        }
    }

    /// <summary>
    /// The screenshot event with the camera grid shown (the frame-end callback <c>FUN_14082b6e0</c>, <b>Verified</b>): the "CameraGrid" widget is
    /// hidden and the picture is taken two frames later, when the widget is shown again (<see cref="EndScreenshot"/>); with the grid hidden or
    /// missing the picture is taken at once. Returns whether the picture is taken this frame.
    /// </summary>
    public bool GateScreenshot(bool requested)
    {
        if (_gridHold > 0) return --_gridHold == 0;
        if (!requested) return false;
        if (!_cameraGrid) return true;
        (_cameraGrid, _gridRestore, _gridHold) = (false, true, 2);
        return false;
    }

    /// <summary>
    /// The picture is taken: the camera grid hidden for it is shown again.
    /// </summary>
    public void EndScreenshot()
    {
        if (!_gridRestore) return;
        (_cameraGrid, _gridRestore) = (true, false);
    }

    /// <summary>
    /// The rule-of-thirds lines.
    /// </summary>
    static void DrawCameraGrid(DebugOverlay overlay, int width, int height)
    {
        var white = Vector4.One;
        for (int i = 1; i <= 2; i++)
        {
            float x = MathF.Round(width * i / 3f), y = MathF.Round(height * i / 3f);
            overlay.Line(x, 0, x, height, 1, white);
            overlay.Line(0, y, width, y, 1, white);
        }
    }

    /// <summary>
    /// For screenshot reviews: open the same panel through its registered button action.
    /// </summary>
    public void ShowUiPanel(string? panel, bool? expandInformation = null)
    {
        if (expandInformation is { } expanded) InfoExpanded = expanded;
        if (panel?.StartsWith("editor", StringComparison.Ordinal) == true)
        {
            var tab = panel == "editor-face" ? EditorTab.Face : panel == "editor-hair" ? EditorTab.Hair : EditorTab.Body;
            if (!CharacterEditor.EditorOpen)
            {
                FaithfulScreens.CloseAll();
                if (Build.Active) Build.SetBuildMode(false);
                if (!CharacterEditor.OpenEditor(EditKind.Creation, PlayerCharacters())) return;
            }
            CharacterEditor.Editor!.Tab = tab;
            return;
        }
        FaithfulScreens.CloseAll();
        UpdateMenuPause();
        if (panel is null) return;

        // The title with one of its buttons pressed (its window or the credits, placed as from the title).
        if (panel.StartsWith("title-", StringComparison.Ordinal))
        {
            Frontend.ShowTitle();
            string button = panel[6..] switch { "load" => "LoadGameButton", "import" => "ImportGameButton", "new-game" => "NewGameButton",
                "exit" => "ExitButton", _ => "CreditsButton" };
            Frontend.HandleFrontendAction(new("title", button, button));
            UpdateMenuPause();
            return;
        }
        if (panel is "overview" or "overview-faction" or "menu" or "new-game" or "save" or "load" or "title")
        {
            if (panel == "title") Frontend.ShowTitle();
            else if (panel is "save" or "load") Frontend.OpenSlots(panel);
            else if (panel == "overview-faction")
            {
                FaithfulScreens.Open("overview");
                FaithfulScreens.SetTab("overview", "TabsMain", FactionWindow.FactionTab);
            }
            else
            {
                FaithfulScreens.Open(panel);
                if (panel == "overview") FaithfulScreens.SetTab(panel, "TabsMain", 0);
            }
            UpdateMenuPause();
            return;
        }

        // The first building found on a grid of picks over the view (its HUD panels); any other panel drops it.
        if (panel != "building" && BuildingSelection.Selected is not null) BuildingSelection.SetBuilding(null);
        if (panel == "building")
        {
            for (int y = Height / 8; BuildingSelection.Selected is null && y < Height * 2 / 3; y += 24)
                for (int x = Width / 8; BuildingSelection.Selected is null && x < Width * 7 / 8; x += 24)
                    if (BuildingSelection.PickBuilding(new(x, y)) is { Record: not null } found)
                        BuildingSelection.SetBuilding(found);
            return;
        }
        if (panel == "build")
        {
            if (Build.Active) FaithfulScreens.Open("build");
            else Build.SetBuildMode(true);
            return;
        }
        if (panel is not ("inventory" or "stats" or "limbs"))
            throw new ArgumentException("Unknown UI panel.", nameof(panel));
        string target = panel == "limbs" ? "inventory" : panel;
        if (ArrangeUi().FirstOrDefault(c => c.Action == $"meitou:{target}") is { } control)
            _uiHost.Dispatch(control);
        else
            ExecuteUiAction(target, "");
        if (panel == "limbs")
        {
            InventoryWindows.LimbsOwner = InventoryWindows.InventoryOwner()?.Id ?? CharacterId.None;
            FaithfulScreens.Open("limbs");
            InventoryLayout.PlaceLimbsWindow();
        }
    }

    #endregion

    #region Keys and text

    /// <summary>
    /// Keys the host keeps for itself (the sandbox's letters), so the faithful window shortcuts leave them alone.
    /// </summary>
    public HashSet<Key> ReservedKeys { get; } = [];

    /// <summary>
    /// Pauses the world while the settings panel, a modal screen or a code mod's pausing panel is open.
    /// </summary>
    internal void UpdateMenuPause() => Session.MenuPauseRequested = SettingsOpen || FaithfulScreens.HasModal
        || NativeMeitouHud && HudComposer!.ModHost.HoldsPause;

    /// <summary>
    /// A key to the interface: the chat while typing (every key), the camera grid, Esc, an edit box, the open screens, the chat's open key, then the
    /// window hotkeys; false when it did not take it.
    /// </summary>
    public bool UiKey(Key key, bool ctrl = false, bool shift = false)
    {
        UiInput++;
        GameHotkeys.KeyDown();
        if (!UiVisible) return false;
        if (Chat.KeyDown(key, ctrl, shift)) return true;
        // A window that holds the keys leaves a key bound to a click to the pointer, before Enter or Delete does anything there of its own.
        if ((ModalOpen || NativeFrontendDialogActive) && !UiEditing && key != Key.Escape && GameHotkeys.ClickKey(key, HeldModifiers)) return true;
        if (NativeMeitouHud && (!ModalOpen || NativeFrontendDialogActive || (CharacterEditor.EditorOpen && HudComposer!.CapturesKeyboard))
            && HudComposer!.KeyDown(key, ctrl, shift))
            return true;

        if (Motd.IsOpen && key is Key.Left or Key.Right)
        {
            Motd.StepSlide(key == Key.Right ? 1 : -1);
            return true;
        }
        if (!ModalOpen && !UiEditing && Build.BuildShortcutKey(key, ctrl, shift)) return true;
        if (!ModalOpen && !UiEditing && !FaithfulScreens.HasKeyboardFocus && LevelEditorPanel.ShortcutKey(key, ctrl, shift)) return true;
        if (!ModalOpen && !UiEditing && !FaithfulScreens.HasKeyboardFocus && RelationsEditor.ShortcutKey(key, ctrl, shift)) return true;
        if (!EscapeForWindowsOnTop(key) && ModKeyInput(key, ctrl, shift)) return true;
        if (key == Key.Escape && (InventoryWindows.CancelInventoryDrag() || ItemsWindow.CancelDrag())) return true;

        // toggle_camera_grid (Shift+; fixed: a binding carries no modifier, and ; alone is the free camera's).
        if (shift && key == Key.Semicolon && !FaithfulScreens.HasKeyboardFocus)
        {
            _cameraGrid = !_cameraGrid;
            return true;
        }
        if (key == Key.Escape && Build.CancelPlaceDrag()) return true;
        if (key == Key.Escape && ContextMenuWindow.CloseContextMenu()) return true;
        if (key == Key.Escape && Chat.ClosePopup()) return true;
        if (key == Key.Escape && Build.Search.Escape()) return true;
        if (key == Key.Escape && (LevelEditorPanel.Records.Drop() || LevelEditorPanel.LevelEscape())) return true;
        if (key == Key.Delete && !FaithfulScreens.HasKeyboardFocus && LevelEditorPanel.DeleteSelected()) return true;
        // A mod's map mode takes Esc before it closes the map, but not from a text box or a window that holds the keys.
        if (key == Key.Escape && !FaithfulScreens.HasKeyboardFocus && EscapeClosesAll() && WorldMap.ModMapKey(key, ctrl, shift)) return true;
        if (key == Key.Escape) return EscapeKey();
        if (FaithfulScreens.HasKeyboardFocus && EditFocusKey(key, ctrl, shift)) return true;
        if (!FaithfulScreens.HasKeyboardFocus) LuaKeyDown?.Invoke(key);
        if (WorldMap.ModMapKey(key, ctrl, shift)) return true;
        if (GameHotkeys.Bound(InputAction.RotateItem, key) && InventoryWindows.RotateAt(Mouse)) return true;
        if (PlayersKey(key)) return true;
        if (ScreenKey(key, shift) is { } screenTook) return screenTook;
        if (Chat.Open(key)) return true;
        return WindowHotkey(key);
    }

    /// <summary>
    /// The players key (<see cref="InputAction.TogglePlayers"/>, a key or a mouse button) on a server: closes the players window when it is the top
    /// one, else opens it; false when not taken (no server, a text box has the keys, the title or another modal window is open).
    /// </summary>
    bool PlayersKey(Binding binding)
    {
        if (!GameHotkeys.Bound(InputAction.TogglePlayers, binding) || UiEditing || HostMenu.Connection is null) return false;

        if (FaithfulScreens.OpenScreens is [.., Multiplayer.MultiplayerLayouts.PlayersScreen])
        {
            Players.Close();
            return true;
        }

        if (TitleOpen || FaithfulScreens.HasModal) return false;

        Players.Open();
        return true;
    }

    /// <summary>
    /// Esc in the interface: closes every inventory window and the prospecting window at once, else the top window (or the title), else opens the game menu; always taken.
    /// </summary>
    bool EscapeKey()
    {
        // With an inventory, prospecting, overview or stats window shown, one Esc closes them all and opens no game menu (EscapeCloseAll). The
        // game menu and the New Game panel it opens do not hold Esc back; another modal window does.
        if (EscapeClosesAll())
        {
            EscapeCloseAll();
            UpdateMenuPause();
            return true;
        }

        if (AdvancedOptions.AdvancedOpen && FaithfulScreens.OpenScreens.LastOrDefault() is "new-game" or Multiplayer.MultiplayerLayouts.DialogScreen)
        {
            AdvancedOptions.AdvancedOpen = false;
            return true;
        }

        // The bare title: Esc hides the credits and quits at once, no confirmation (FUN_14082b010 sets the quit flag unless FUN_140914a90 closed
        // a title window; hiding the credits does not count as closing one). With a title window open the generic Esc below closes it.
        if (FaithfulScreens.IsOpen("title") && FaithfulScreens.OpenScreens.Count == 1)
        {
            Frontend.ShowCredits = false;
            ScreenAction?.Invoke(new("menu", "ExitGameButton", "exit"));
            return true;
        }

        // The editor stays under the game menu (the original's Esc in the editor; it has no cancel: CONFIRM closes it).
        if (CharacterEditor.EditorOpen && FaithfulScreens.OpenScreens[^1] == "editor")
        {
            if (UiMode == UiMode.Meitou && OpenOptions is not null) OpenOptions();
            else FaithfulScreens.Open("menu");
            UpdateMenuPause();
            return true;
        }

        if (RulesPrompt.IsOpen)
        {
            if (RulesPrompt.ReadOnly) RulesPrompt.CloseReadOnly();
            UpdateMenuPause();
            return true;
        }

        if (Motd.IsOpen)
        {
            Motd.Close();
            UpdateMenuPause();
            return true;
        }

        // Esc presses the last button of the top message box (Return the first, docs/game/ui-input.md section 5).
        if (FaithfulScreens.IsOpen("message"))
        {
            Frontend.HandleFrontendAction(new("message", Frontend.CancelButton, Frontend.CancelButton));
        }
        else if (!FaithfulScreens.Escape())
        {
            if (UiMode == UiMode.Meitou && OpenOptions is not null) OpenOptions();
            else FaithfulScreens.Open("menu");
        }
        UpdateMenuPause();
        return true;
    }

    /// <summary>
    /// Whether <paramref name="key"/> is an Esc for the game's windows rather than the mods': Esc would close windows (<see cref="EscapeClosesAll"/>)
    /// and they are drawn over every mod overlay control, so they are the windows on top.
    /// </summary>
    bool EscapeForWindowsOnTop(Key key) =>
        key == Key.Escape && !FaithfulScreens.HasKeyboardFocus && EscapeClosesAll() && WindowsOverModOverlays(_uiBase);

    /// <summary>
    /// Whether the game's windows are drawn over every mod overlay control in <paramref name="controls"/>: while no
    /// <see cref="UiOverlayLayer.Popup"/> overlay, which both styles draw over the game's windows (<see cref="AddPopupOverlays"/>), is arranged.
    /// </summary>
    internal static bool WindowsOverModOverlays(IReadOnlyList<UiControl> controls) => !controls.Any(c => UiHost.LayerOf(c) == UiOverlayLayer.Popup);

    /// <summary>
    /// Whether Esc runs the original's close-all (<see cref="EscapeCloseAll"/>): an inventory, prospecting, overview or stats window is shown and no
    /// modal window other than the game menu and its New Game panel is open.
    /// </summary>
    bool EscapeClosesAll()
    {
        bool shown = InventoryWindows.AnyInventoryWindowOpen()
            || new[] { "prospect", "overview", "stats", ExchangeWindow.ScreenId, DismantleStashWindow.ScreenId }.Any(FaithfulScreens.IsOpen);
        bool held = FaithfulScreens.OpenScreens.Any(id => FaithfulScreens.IsModal(id) && id is not ("menu" or "new-game"));
        return shown && !held;
    }

    /// <summary>
    /// The original's Esc close-all (<c>FUN_140917120</c>, <b>Verified</b> by decompile: the inventory windows' close-all <c>FUN_1406e5740</c>, the
    /// options, prospecting and in-game New Game panels with its advanced options; <b>Observed</b> with the harness, 1.0.65: the overview and the
    /// stats window close in the same press and no game menu opens): every inventory window (the trader's, the loot, the container and the
    /// trade close with theirs), the prospecting, overview and stats windows, the New Game panel and the settings panel.
    /// </summary>
    internal void EscapeCloseAll()
    {
        FaithfulScreens.Close("trader");
        InventoryWindows.CloseInventoryWindows();
        if (Exchange.IsOpen) Exchange.CloseWindow();
        foreach (string screen in new[] { "prospect", "overview", "stats" }) FaithfulScreens.Close(screen);

        if (!FaithfulScreens.IsOpen("title"))
        {
            AdvancedOptions.AdvancedOpen = false;
            FaithfulScreens.Close("new-game");
        }

        CloseOptions?.Invoke();
    }

    /// <summary>
    /// The keys of the open windows: deleting a save, the focus traversal, Enter and Space, the list keys, the conversation, a modal screen's
    /// hold on the keys; null when none of them takes <paramref name="key"/>.
    /// </summary>
    bool? ScreenKey(Key key, bool shift)
    {
        // Delete or Backspace deletes the save selected in the load, save or import window (LoadSaveWindow::keyPressed, docs/game/ui-screens.md
        // "Deleting a save").
        if (key is Key.Delete or Key.Backspace && FaithfulScreens.OpenScreens is [.., "load" or "save" or "import"]
                && Frontend.SelectedSlot is { } doomed)
        {
            Frontend.AskDeleteSave(doomed);
            return true;
        }

        // Tab bound to a window key (Inventory, Character...) opens it on a window with a box; the traversal keeps modal windows (#383).
        if (key == Key.Tab && (FaithfulScreens.HasModal || !GameHotkeys.WindowKey(key)) && FaithfulScreens.FocusNext(shift))
            return true;
        if (key == Key.Enter && FaithfulScreens.Submit()) return true;
        if (key == Key.Enter && FaithfulScreens.IsOpen("message") && !FaithfulScreens.HasKeyboardFocus)
        {
            Frontend.HandleFrontendAction(new("message", "ButtonA", "ButtonA"));
            return true;
        }
        if (key == Key.Space && FaithfulScreens.ActivateFocused()) return true;

        // The list or combo box last clicked takes the MyGUI ListBox keys (docs/formats/mygui.md "Widget runtime").
        if (key switch
        {
            Key.Up => UiListKey.Up,
            Key.Down => UiListKey.Down,
            Key.PageUp => UiListKey.PageUp,
            Key.PageDown => UiListKey.PageDown,
            Key.Home => UiListKey.Home,
            Key.End => UiListKey.End,
            Key.Enter => UiListKey.Accept,
            _ => (UiListKey?)null,
        } is { } listKey && FaithfulScreens.ListKey(listKey)) return true;
        if (DialogueWindow.DialogueKey(key)) return true;

        // A modal screen (the menu, a message box, the character editor) takes the keys, except the host's own: quicksave / quickload, the screenshot
        // and the debug overlays.
        if (FaithfulScreens.HasModal)
            return !(GameHotkeys.Bound(InputAction.QuickSave, key) || GameHotkeys.Bound(InputAction.QuickLoad, key)
                || GameHotkeys.Bound(InputAction.Screenshot, key) || GameHotkeys.Bound(InputAction.ToggleStats, key)
                || GameHotkeys.Bound(InputAction.ToggleFps, key) || GameHotkeys.Bound(InputAction.CycleProfiler, key));
        return null;
    }

    /// <summary>
    /// The window hotkeys over the world: the next squad, the inventory and stats, the help, the overview tabs; false when none is bound to
    /// <paramref name="key"/> (or the host keeps it).
    /// </summary>
    bool WindowHotkey(Key key) => WindowHotkey(Binding.Of(key), HeldModifiers);

    /// <summary>
    /// Window and squad hotkeys for a keyboard or mouse-button binding (<paramref name="binding"/>) with <paramref name="held"/> modifiers.
    /// </summary>
    bool WindowHotkey(Binding binding, KeyModifiers held)
    {
        // change_squad (Tab by default): the squad bar shows the next squad with members (docs/game/ui-input.md section 6).
        if (GameHotkeys.Bound(InputAction.ChangeSquad, binding, held) && !TitleOpen && !CharacterEditor.EditorOpen)
        {
            Say(new ActiveSquadCommand(-1) { Tick = Session.CommandTick });
            return true;
        }
        if (!binding.IsMouse && ReservedKeys.Contains(binding.Key)) return false;
        if (GameHotkeys.Bound(InputAction.ToggleInventory, binding, held) || GameHotkeys.Bound(InputAction.ToggleCharacterStats, binding, held))
        {
            ExecuteUiAction(GameHotkeys.Bound(InputAction.ToggleInventory, binding, held) ? "inventory" : "stats", "");
            return true;
        }

        // toggle_help (F1, event 7): the Tutorials window (docs/game/ui-input.md section 6).
        if (GameHotkeys.Bound(InputAction.ToggleHelp, binding, held) && !TitleOpen && !CharacterEditor.EditorOpen)
        {
            ToggleHelpWindow();
            return true;
        }

        // toggle_map / toggle_faction / toggle_research / toggle_crafting (M / unbound / T / Y) ask for overview tabs 0 / 1 / 2 / 3
        // (docs/game/ui-input.md section 6). Pressing the key of the tab already showing closes the window (engine choice: the original's toggle rule
        // is not traced).
        int? tab = GameHotkeys.Bound(InputAction.ToggleMap, binding, held) ? 0 : GameHotkeys.Bound(InputAction.ToggleFaction, binding, held) ? 1
            : GameHotkeys.Bound(InputAction.ToggleResearch, binding, held) ? 2 : GameHotkeys.Bound(InputAction.ToggleCrafting, binding, held) ? 3 : null;
        if (tab is { } t)
        {
            if (FaithfulScreens.IsOpen("overview") && FaithfulScreens.GetTab("overview", "TabsMain") == t)
            {
                FaithfulScreens.Close("overview");
            }
            else
            {
                FaithfulScreens.Open("overview");
                FaithfulScreens.SetTab("overview", "TabsMain", t);
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// A typed character to the chat's message while typing, else the screens' edit box.
    /// </summary>
    public void UiText(char value)
    {
        UiInput++;
        if (!UiVisible || GameHotkeys.DropsCharacter()) return;
        if (Chat.Text(value)) return;
        if (NativeMeitouHud && (!ModalOpen || NativeFrontendDialogActive || (CharacterEditor.EditorOpen && HudComposer!.CapturesKeyboard))
            && HudComposer!.TextInput(value))
            return;
        FaithfulScreens.TextInput(value);
    }

    /// <summary>
    /// A wheel step to the first list or view under the pointer that takes it; false when none did.
    /// </summary>
    public bool UiScroll(Vector2 p, float steps)
    {
        if (!UiVisible) return false;
        if (Help.Wheel(steps)) return true;
        if (Chat.Wheel(steps)) return true;
        var controls = ArrangeUi();
        UiInput++;
        bool overPopup = PopupOverlayAt(controls, p) is not null;
        if (NativeMeitouHud && HudComposerTakesPointer(p, overPopup) && HudComposer!.Wheel(p, steps)) return true;
        if (_uiHost.HasOverlayNodes && _uiHost.Wheel(MyGuiPresentation.HitTest(controls, p.X, p.Y), p, steps)) return true;
        if (overPopup) return true;
        if (ScrollBars.InventoryWheel(p, steps)) return true;
        if (Frontend.StartWheel(p, steps)) return true;
        if (WorldMap.MapWheel(p, steps)) return true;
        if (!FaithfulScreens.Contains(p) && PortraitBar.SquadBarWheel(p, steps)) return true;
        if (OrdersPanel.JobsWheel(p, steps)) return true;
        if (SquadWindows.SquadsWheel(p, steps)) return true;
        if (FactionWindow.FactionWheel(p, steps)) return true;
        if (Production.ResearchWheel(p, steps)) return true;
        if (Production.CraftWheel(p, steps)) return true;
        if (!FaithfulScreens.Contains(p) && HudPanels.MedicalWheel(p, steps)) return true;
        if (!FaithfulScreens.Contains(p) && HudPanels.StatsScroll.Wheel(p, steps)) return true;
        if (StatsWindow.StatsWheel(p, steps)) return true;
        return CharacterEditor.EditorWheel(p, steps) || FaithfulScreens.Wheel(p, steps);
    }


    #endregion

    #region Edit boxes and the clipboard

    // The keys in the faithful windows' edit boxes (MyGUI 3.2.2 EditBox, docs/game/ui-input.md "Edit boxes") and the clipboard.
    /// <summary>
    /// The system clipboard's text and where copied text goes (the window's keyboard); null: the boxes keep a clipboard of their own.
    /// </summary>
    public Func<string?>? ClipboardRead { get; set; }
    /// <summary>
    /// Where copied text goes (the window's keyboard); null: the boxes keep a clipboard of their own.
    /// </summary>
    public Action<string>? ClipboardWrite { get; set; }

    /// <summary>
    /// An edit box or the chat has the keyboard: the game's shortcuts wait, and Ctrl+C and Ctrl+V are its, not the free camera's.
    /// </summary>
    public bool UiEditing => UiVisible && (FaithfulScreens.HasKeyboardFocus || Chat.Typing || (NativeMeitouHud && HudComposer!.CapturesKeyboard));

    /// <summary>
    /// The edit command of a key (MyGUI's key table for Windows and Linux; Meitou uses Ctrl on every system): Ctrl+C / X / V / A / Z / Y, Ctrl+Insert
    /// copy, Shift+Insert paste, Shift+Delete cut, Ctrl+Home / End to the ends of the text. Shift is not looked at for Z, so Ctrl+Shift+Z undoes as
    /// in MyGUI.
    /// </summary>
    static UiEditKey? EditKeyFor(EngineKey key, bool ctrl, bool shift) => key switch
    {
        EngineKey.Left => UiEditKey.Left,
        EngineKey.Right => UiEditKey.Right,
        EngineKey.Up => UiEditKey.Up,
        EngineKey.Down => UiEditKey.Down,
        EngineKey.PageUp => UiEditKey.PageUp,
        EngineKey.PageDown => UiEditKey.PageDown,
        EngineKey.Home => ctrl ? UiEditKey.DocumentStart : UiEditKey.Home,
        EngineKey.End => ctrl ? UiEditKey.DocumentEnd : UiEditKey.End,
        EngineKey.Backspace => UiEditKey.Backspace,
        EngineKey.Delete => shift ? UiEditKey.Cut : UiEditKey.Delete,
        EngineKey.Insert => shift ? UiEditKey.Paste : ctrl ? UiEditKey.Copy : null,
        EngineKey.A when ctrl => UiEditKey.SelectAll,
        EngineKey.C when ctrl => UiEditKey.Copy,
        EngineKey.X when ctrl => UiEditKey.Cut,
        EngineKey.V when ctrl => UiEditKey.Paste,
        EngineKey.Z when ctrl => UiEditKey.Undo,
        EngineKey.Y when ctrl => UiEditKey.Redo,
        _ => null,
    };

    /// <summary>
    /// A key with an edit box focused: it takes every key, except that a read-only box takes only the edit keys, so Tab, Enter and the hotkeys go on
    /// as without a focus.
    /// </summary>
    bool EditFocusKey(EngineKey key, bool ctrl, bool shift)
    {
        var editing = EditKeyFor(key, ctrl, shift);
        if (editing is { } editKey) FaithfulScreens.EditKey(editKey, shift);
        if (FaithfulScreens.FocusReadOnly) return editing is not null;
        if (key == EngineKey.Tab) FaithfulScreens.FocusNext(shift);
        if (key == EngineKey.Enter)
        {
            FaithfulScreens.EditEnter(ctrl);
            // Enter accepts the faction name or tag
            if (FaithfulScreens.Focus is { Screen: "overview", Widget: FactionWindow.FactionNameBox or FactionWindow.FactionTagBox })
                FaithfulScreens.Blur();
            // and the outpost name (FUN_140722d60)
            if (FaithfulScreens.Focus is { Screen: TownPanel.TownScreen, Widget: TownPanel.TownNameBox }) FaithfulScreens.Blur();
        }
        return true;
    }


    #endregion

    #region Speed buttons

    /// <summary>
    /// The speed buttons: pause, then the clock's three speeds.
    /// </summary>
    internal const int SpeedButtons = 4;

    /// <summary>
    /// The ink of a speed button's vote count: the layout's own caption colour of <c>lbPaused</c>, light on the count's dark chip.
    /// </summary>
    const string SpeedVoteInk = "0.871345 0.845139 0.810198";

    /// <summary>
    /// The dark chip under a speed button's vote count.
    /// </summary>
    static readonly Vector4 SpeedVoteChip = new(0.08f, 0.06f, 0.05f, 0.9f);

    /// <summary>
    /// The chip of the speed button an admin forces (<see cref="Ui.Hud.ClockVotes.ForcedButton"/>): a dark red.
    /// </summary>
    static readonly Vector4 SpeedForcedChip = new(0.45f, 0.08f, 0.06f, 0.95f);

    /// <summary>
    /// In a shared game, the speed buttons' tooltips name the admin who forces the clock, the players who ask for each, and tell an admin how to
    /// force it (<see cref="Ui.Hud.ClockVotes.Tip"/>).
    /// </summary>
    void BindSpeedVoteTips(UiBindings b)
    {
        var snapshot = Session.CurrentSnapshot;
        for (int i = 0; i < SpeedButtons; i++)
        {
            string? tip = Ui.Hud.ClockVotes.Tip(snapshot, i, MayForceSpeed);
            if (tip is not null) b.Properties[$"TimeSpeedButton{i + 1}"] = UiTooltips.TextProperties(tip, "fixed");
        }
    }

    /// <summary>
    /// In a shared game, how many players ask for each speed button (<see cref="Ui.Hud.ClockVotes"/>), on a small chip in the button's top right
    /// corner, as the Meitou HUD's speed plate counts them; the chip of the button an admin forces is red.
    /// </summary>
    void AddSpeedVoteCounts(List<UiControl> controls)
    {
        var clock = Session.CurrentSnapshot.Clock;
        if (clock.Votes.Count == 0) return;

        int forced = Ui.Hud.ClockVotes.ForcedButton(clock);
        for (int i = 0; i < SpeedButtons; i++)
        {
            int count = Ui.Hud.ClockVotes.CountAt(clock, i);
            if (count > 0 && FindControl(controls, $"TimeSpeedButton{i + 1}") is { } button) AddSpeedVoteCount(controls, button, count, i == forced);
        }
    }

    /// <summary>
    /// The chip with <paramref name="count"/> over <paramref name="button"/>'s top right corner, red when an admin <paramref name="forced"/> the
    /// button; it takes no clicks.
    /// </summary>
    static void AddSpeedVoteCount(List<UiControl> controls, UiControl button, int count, bool forced)
    {
        var at = button.Bounds;
        float size = MathF.Round(at.Height * 0.45f);
        var chip = new UiRect(at.X + at.Width - size, at.Y, size, size);
        string pixels = Math.Max(8, (int)MathF.Round(size * 0.8f)).ToString(CultureInfo.InvariantCulture);
        var text = new Dictionary<string, string> { ["FontPixels"] = pixels, ["TextAlign"] = "Center", ["TextColour"] = SpeedVoteInk };

        controls.Add(new(button.Name + "-votes-chip", "Widget", chip, "", "", "", true, new Dictionary<string, string>(),
            forced ? SpeedForcedChip : SpeedVoteChip, Pickable: false, Clip: button.Clip));
        controls.Add(new(button.Name + "-votes", "TextBox", chip, count.ToString(CultureInfo.InvariantCulture), "", "", true, text, Vector4.Zero,
            Pickable: false, Clip: button.Clip));
    }

    /// <summary>
    /// A speed button: the clock's speed at that step (the pause button sets 0).
    /// </summary>
    void PressButton(int index)
    {
        if (ForceSpeedButton(index, InventoryWindows.PressShift)) return;

        Session.RequestSpeed(ButtonSpeed(index));   // the pause button (0) never resumes; only the pause key does
    }

    /// <summary>
    /// The speed of speed button <paramref name="index"/>: 0 for the pause, else the clock's speed at that step.
    /// </summary>
    internal double ButtonSpeed(int index) => index == 0 ? 0 : Session.Simulation.Speeds[index - 1];

    /// <summary>
    /// Whether this player is an admin (or host) on a multiplayer server.
    /// </summary>
    internal bool IsServerAdmin => Session is Host.Replica.ReplicaSession { MayCheat: true };

    /// <summary>
    /// Whether this player is an admin of a shared game, who forces the clock with Shift+click on a speed button.
    /// </summary>
    internal bool MayForceSpeed => IsServerAdmin;

    /// <summary>
    /// A <paramref name="shift"/> click on speed button <paramref name="index"/> by an admin of a shared game forces the clock to it, or takes the
    /// force back when it is the forced one (<see cref="Host.Replica.ReplicaSession.RequestForcedSpeed"/>); true when it did.
    /// </summary>
    internal bool ForceSpeedButton(int index, bool shift)
    {
        if (!shift || Session is not Host.Replica.ReplicaSession { MayCheat: true } replica) return false;

        replica.RequestForcedSpeed(ButtonSpeed(index));
        return true;
    }

    /// <summary>
    /// The lit speed button's action: the button whose speed is the clock's (none for a console speed off the steps); the pause button while the
    /// loading pause holds the game, as the original lights the button of 0 while its paused flag is set (<c>FUN_140724880</c>).
    /// </summary>
    string SpeedButtonAction
    {
        get
        {
            double speed = Session.Simulation.LoadingHold ? 0 : Session.Simulation.Speed;
            int index = speed == 0 ? 0 : Session.Simulation.StepOf(speed) is var i and >= 0 ? i + 1 : -1;
            return $"meitou:speed.{index}";
        }
    }


    #endregion
}
