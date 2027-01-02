using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Meitou.Data.Ui;
using Meitou.Game.Effects;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Terrain;
using Meitou.Game.Settings;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation.Session;

namespace Meitou.Game;

/// <summary>
/// Shared settings layout and interaction; the current UI mode selects only its presentation.
/// </summary>
sealed class SettingsMenu(PlayerInterface player, SettingsPanel values, InputBindings bindings, Action save, Slider frameLimit, UserConfig config)
{
    #region State

    /// <summary>
    /// The player's interface (its painter and the menu pause).
    /// </summary>
    internal readonly PlayerInterface Player = player;
    /// <summary>
    /// The panel's sliders and switches the rows edit.
    /// </summary>
    internal readonly SettingsPanel Values = values;
    /// <summary>
    /// The key bindings the Controls page edits.
    /// </summary>
    internal readonly InputBindings Bindings = bindings;
    /// <summary>
    /// The player's settings the pages read and write.
    /// </summary>
    internal readonly UserConfig Config = config;
    /// <summary>
    /// The pages, in their buttons' order (the indices of <see cref="Page"/>).
    /// </summary>
    internal static readonly string[] Pages =
        ["Display", "Graphics", "Interface", "Controls", "Advanced", "Audio", "Gameplay", "Fixes", "Mods", "Extras"];
    /// <summary>
    /// The Graphics page, the one with tabs (<see cref="GraphicsPages"/>).
    /// </summary>
    internal const int GraphicsPageIndex = 1;
    /// <summary>
    /// The Controls page, with the binding list and the keyboard overview.
    /// </summary>
    internal const int ControlsPageIndex = 3;
    /// <summary>
    /// The Advanced page (its Squad XP folds the skills' own multipliers).
    /// </summary>
    internal const int AdvancedPageIndex = 4;
    /// <summary>
    /// The MODS page (<see cref="Settings.ModsPage"/>): the loaded mods, each with the settings its code registered.
    /// </summary>
    internal const int ModsPageIndex = 8;

    /// <summary>
    /// The Extras page: seasonal decorations and optional character effects.
    /// </summary>
    internal const int ExtrasPageIndex = 9;
    /// <summary>
    /// The Graphics tabs: the look tabs, then the quality tabs (<see cref="GraphicsSection"/>).
    /// </summary>
    internal static readonly string[] GraphicsPages =
        ["Lighting", "Water & reflections", "Terrain", "Vegetation", "Objects", "Characters", "Sky & weather", "Colour", "Post FX", "Interface"];
    /// <summary>
    /// The name mods give each Graphics tab (<see cref="SettingAttribute.Tab"/>), in <see cref="GraphicsPages"/>' order.
    /// </summary>
    internal static readonly GraphicsTab[] GraphicsTabs =
    [
        GraphicsTab.Lighting, GraphicsTab.Water, GraphicsTab.Terrain, GraphicsTab.Vegetation, GraphicsTab.Objects, GraphicsTab.Characters,
        GraphicsTab.Sky, GraphicsTab.Colour, GraphicsTab.PostFx, GraphicsTab.Interface,
    ];
    /// <summary>
    /// The Metal-only switch between the two trees of Metal display settings: with it on the upscaler (<see cref="MetalPresetSlider"/>,
    /// <see cref="MetalRenderScaleSlider"/>), off the render resolution (<see cref="MetalRenderResolutionSlider"/>,
    /// <see cref="MetalUiResolutionSlider"/>); catalogue key <c>metalUseUpscaling</c>.
    /// </summary>
    internal const string MetalUseUpscalingSlider = "Use Metal upscaling";
    /// <summary>
    /// The Metal-only preset row (MetalFX quality, balanced, performance / TAA), edited by the Metal settings panel; shown while the upscaling is on.
    /// </summary>
    internal const string MetalPresetSlider = "Metal upscaling preset";
    /// <summary>
    /// The Metal-only free render scale under the preset's upscaler, shown with the scene's size in pixels; shown while the upscaling is on.
    /// </summary>
    internal const string MetalRenderScaleSlider = "Metal render scale";
    /// <summary>
    /// The Metal-only switch for rendering a window without the upscaler at its real pixels or its virtual Retina pixels (one per point); catalogue
    /// key <c>metalRetinaResolution</c>.
    /// </summary>
    internal const string MetalRetinaResolutionSlider = "Full Retina resolution";
    /// <summary>
    /// The Metal-only render resolution without the upscaler in full screen (the screen's size divided by 1 to 4), catalogue key
    /// <c>metalRenderDivisor</c>.
    /// </summary>
    internal const string MetalRenderResolutionSlider = "Render resolution";
    /// <summary>
    /// The Metal-only switch for drawing the interface at the screen's size over the stretched picture, catalogue key
    /// <c>metalUiAtScreenResolution</c>.
    /// </summary>
    internal const string MetalUiResolutionSlider = "Render UI in screen resolution";
    /// <summary>
    /// The sliders' values when the menu was made: what Restore defaults puts back.
    /// </summary>
    internal readonly float[] Defaults = values.Sliders.Select(s => s.Get()).ToArray();
    /// <summary>
    /// The switches' values when the menu was made: what Restore defaults puts back.
    /// </summary>
    internal readonly bool[] ToggleDefaults = values.Toggles.Select(t => t.Get()).ToArray();
    /// <summary>
    /// The clickable widgets as the last frame drew them.
    /// </summary>
    internal readonly List<Hit> Hits = [];
    /// <summary>
    /// The controls the last frame drew.
    /// </summary>
    internal readonly List<UiControl> Controls = [];
    /// <summary>
    /// The menu's pictures.
    /// </summary>
    internal readonly SettingsMenuArt Art = new();
    /// <summary>
    /// The menu is open (it may still be sliding in or out), and Restore defaults waits for its confirmation.
    /// </summary>
    internal bool MenuOpen, ResetPending;
    /// <summary>
    /// The page shown (<see cref="Pages"/>), the Graphics tab, the last non-Graphics page (for returning from docked Graphics), and the row the keys
    /// focus (-1: none).
    /// </summary>
    internal int Page, GraphicsPage, Focus = -1;
    /// <summary>
    /// The page to return to when leaving the docked Graphics view.
    /// </summary>
    int _lastNonGraphicsPage;
    /// <summary>
    /// The centered window's logical width and height (16:9; renders at 1600x900 on 1080p and the same proportion on smaller/larger screens).
    /// </summary>
    internal const float FullWidth = 1440, FullHeight = 810;
    /// <summary>
    /// The docked Graphics panel's logical width (~29% of a 16:9 screen at 1080p scale).
    /// </summary>
    internal const float DockedWidth = 560;
    /// <summary>
    /// The left navigation sidebar's logical width when centered.
    /// </summary>
    internal const float SidebarWidth = 176;
    /// <summary>
    /// Symmetric outer horizontal margin around the content column (left and right).
    /// </summary>
    internal const float OuterMargin = 16;
    /// <summary>
    /// The header and footer bars' logical heights.
    /// </summary>
    internal const float HeaderHeight = 36, FooterHeight = 38;
    /// <summary>
    /// The page title strip's logical top and height, and the first content row's top below it.
    /// </summary>
    internal const float TitleTop = HeaderHeight + 8, TitleHeight = 24, PageContentTop = TitleTop + TitleHeight + 6;
    /// <summary>
    /// The window's current logical height (810 when centered; stretches to viewport height when docked on Graphics).
    /// </summary>
    internal float WindowHeight { get; private set; } = FullHeight;
    /// <summary>
    /// Whether the Graphics settings page is currently active (not searching or minimized).
    /// </summary>
    internal bool OnGraphicsPage => Page == GraphicsPageIndex && !Search.Active && !Window.Minimized;
    /// <summary>
    /// Whether the Graphics live-preview docked layout is active (hides the HUD and nav sidebar, docks the panel on the left or right edge).
    /// </summary>
    internal bool GraphicsDocked => OnGraphicsPage && Window.DockMode != GraphicsDockMode.Normal;
    /// <summary>
    /// Eased dock progress (0: full centered window with sidebar; 1: docked narrow Graphics panel without sidebar).
    /// </summary>
    internal float Dock => MenuMotion.Ease(Motion.DockProgress);
    /// <summary>
    /// Eased dock side progress (0: docked on the left edge; 1: docked on the right edge).
    /// </summary>
    internal float DockSide => MenuMotion.Ease(Motion.DockSideProgress);
    /// <summary>
    /// Current logical window width (1440 centered, 560 when docked on Graphics).
    /// </summary>
    internal float WindowWidth => FullWidth + (DockedWidth - FullWidth) * Dock;
    /// <summary>
    /// Left logical X of the content column (SidebarWidth + OuterMargin when centered, OuterMargin when docked).
    /// </summary>
    internal float ContentLeft => OuterMargin + SidebarWidth * (1f - Dock);
    /// <summary>
    /// Logical width of the content column, leaving symmetric <see cref="OuterMargin"/> on both sides.
    /// </summary>
    internal float ContentWidth => WindowWidth - ContentLeft - OuterMargin;
    /// <summary>
    /// Top logical Y of the footer bar.
    /// </summary>
    internal float FooterTop => WindowHeight - FooterHeight;
    /// <summary>
    /// Bottom logical Y of the scrolled settings list viewport.
    /// </summary>
    internal float ViewportBottom => FooterTop - 6;
    /// <summary>
    /// Syncs <see cref="PlayerInterface.HideHudForSettings"/> so the game HUD hides cleanly whenever Graphics settings is active.
    /// </summary>
    internal void SyncHudVisibility() => Player.HideHudForSettings = MenuOpen && GraphicsDocked;
    /// <summary>
    /// The page's scroll (shown and aimed at), its limit, and the window's scale (1 at 1120 × 720).
    /// </summary>
    internal float ScrollOffset, ScrollTarget, MaxScroll, Scale = 1;
    /// <summary>
    /// The left button is down.
    /// </summary>
    internal bool PointerDown;
    /// <summary>
    /// The pointer, pixels.
    /// </summary>
    internal Vector2 Pointer;
    /// <summary>
    /// The page's scrolled area and the window, pixels.
    /// </summary>
    internal UiRect Viewport, Bounds;
    /// <summary>
    /// The slider being dragged; null when none.
    /// </summary>
    Hit? _dragging;
    /// <summary>
    /// While the scroll bar's thumb is dragged, the grab point's distance below the thumb's top, pixels; null when it is not.
    /// </summary>
    float? _thumbGrab;
    /// <summary>
    /// The widget a left press went down on (its bounds and label, as <see cref="Hits"/> is rebuilt each frame): it acts on the release over it;
    /// null when none.
    /// </summary>
    (UiRect Bounds, string Label)? _pressedHit;
    /// <summary>
    /// The action waiting for a key or button to bind; null when none.
    /// </summary>
    internal InputAction? Rebinding
    {
        get;
        set
        {
            _loneModifier = null;
            _replacingBinding = null;
            field = value;
        }
    }

    /// <summary>
    /// The individual binding being replaced from Overview; null for the existing action-wide editor.
    /// </summary>
    Binding? _replacingBinding;

    /// <summary>
    /// A press of a modifier the action being rebound takes on its own (<see cref="LoneModifierAction"/>). Releasing it alone binds it, another key
    /// makes a chord.
    /// </summary>
    Key? _loneModifier;
    /// <summary>
    /// The open drop-down; null when none.
    /// </summary>
    internal Choice? ActiveChoice
    {
        get;
        set
        {
            if (!ReferenceEquals(field, value)) _thumbGrab = null;
            field = value;
        }
    }
    /// <summary>
    /// The drop-down's highlighted option and its scroll.
    /// </summary>
    internal int ChoiceSelection, ChoiceScroll;
    /// <summary>
    /// The footer's notice; empty for none.
    /// </summary>
    internal string Notice = "";
    /// <summary>
    /// The slider whose value is being typed; null when none.
    /// </summary>
    internal Slider? EditingNumber;
    /// <summary>
    /// The typed value's text, caret and selection (at most 24 characters).
    /// </summary>
    internal readonly TextField Number = new(24);
    /// <summary>
    /// Where the typed value's box is.
    /// </summary>
    internal UiRect NumberBounds;

    /// <summary>
    /// The text field currently being drag-selected by the pointer; null when none.
    /// </summary>
    TextField? _selectingField;

    /// <summary>
    /// The bounds of the text field being drag-selected, for resolving a pointer move before the next focused draw.
    /// </summary>
    UiRect? _selectingFieldBounds;

    /// <summary>
    /// The last press in a text field and when, for the double click that selects a word.
    /// </summary>
    (TextField Field, long At)? _lastFieldPress;

    /// <summary>
    /// A text field's double-click time, seconds.
    /// </summary>
    const double FieldDoubleClickSeconds = 0.25;

    /// <summary>
    /// Groups the look switches into features.
    /// </summary>
    internal FeatureGrouping Grouping => field ??= new(this);
    /// <summary>
    /// The Faithful / Meitou sides of the settings.
    /// </summary>
    internal SettingModes Modes => field ??= new();
    /// <summary>
    /// The menu's opening, page and row motion.
    /// </summary>
    internal MenuMotion Motion => field ??= new(this);
    /// <summary>
    /// The Interface, Controls, Advanced, Audio, Gameplay and Fixes pages' rows.
    /// </summary>
    internal GamePages GamePages => field ??= new(this);
    /// <summary>
    /// The Controls page's keyboard and mouse overview.
    /// </summary>
    internal KeybindOverview KeybindOverview => field ??= new(this);
    /// <summary>
    /// The Graphics quality presets.
    /// </summary>
    internal QualityTiers Tiers => field ??= new(this);
    /// <summary>
    /// The look presets.
    /// </summary>
    internal LookPresets LookPresets => field ??= new(this);

    /// <summary>
    /// The code mods' settings that belong to the look, which the look presets hold and set.
    /// </summary>
    internal LookModSettings LookMods => field ??= new(() => ModSettings());
    /// <summary>
    /// The Graphics page's look and quality rows.
    /// </summary>
    internal LookBar LookBar => field ??= new(this);
    /// <summary>
    /// The dialog that names a look preset.
    /// </summary>
    internal PresetNamingDialog PresetNaming => field ??= new(this);
    /// <summary>
    /// The MODS page.
    /// </summary>
    internal ModsPage ModsPage => field ??= new(this);
    /// <summary>
    /// Draws the menu's controls.
    /// </summary>
    internal SettingsCanvas Canvas => field ??= new(this);
    /// <summary>
    /// The header's search box and its results.
    /// </summary>
    internal SettingsSearch Search => field ??= new(this);
    /// <summary>
    /// The free-text row being typed in.
    /// </summary>
    internal SettingsTextEdit TextEdit => field ??= new(this);
    /// <summary>
    /// The window's position, drag, minimize / restore bar and opacity.
    /// </summary>
    internal SettingsWindow Window => field ??= new(this);

    /// <summary>
    /// A drop-down: its options, the chosen one, what choosing does, and which options are shown greyed out and cannot be chosen (none when null).
    /// </summary>
    internal sealed record Choice(Func<IReadOnlyList<string>> Options, Func<int> Current, Action<int> Choose, Func<int, bool>? Disabled = null,
        TextField? Filter = null)
    {
        /// <summary>
        /// Whether option <paramref name="index"/> can be chosen.
        /// </summary>
        public bool Allows(int index) => Disabled?.Invoke(index) != true;

        /// <summary>
        /// A choice over fixed labels with a local text filter; filtered rows retain their original option indices.
        /// </summary>
        internal static Choice Searchable(IReadOnlyList<string> labels, Action<int> choose)
        {
            var filter = new TextField(64);
            string previous = "";
            int[] indices = [.. Enumerable.Range(0, labels.Count)];
            IReadOnlyList<string> shown = labels;

            IReadOnlyList<string> Options()
            {
                if (previous == filter.Text) return shown;

                previous = filter.Text;
                var query = previous.Trim();
                indices = [.. Enumerable.Range(0, labels.Count)
                    .Where(i => labels[i].Contains(query, StringComparison.CurrentCultureIgnoreCase))];
                shown = [.. indices.Select(i => labels[i])];
                return shown;
            }

            return new(Options, () => 0, i => choose(indices[i]), Filter: filter);
        }
    }

    /// <summary>
    /// The host's side of the Full screen and Resolution rows: the screen modes it offers, the window's mode now (an index into them) and the
    /// choice of one, the monitor's video mode sizes, and what follows a changed <see cref="UserConfig.Resolution"/>.
    /// </summary>
    internal sealed record ScreenModeHooks(Func<IReadOnlyList<string>> Modes, Func<int> Current, Action<int> Choose,
        Func<IReadOnlyList<(int Width, int Height)>> Resolutions, Action ResolutionChanged);

    /// <summary>
    /// A row of a page: its label and hint, and the slider, switch, drop-down, binding or action it edits (an action's button reads
    /// <paramref name="RunLabel"/>, the row's label without one), with how it is drawn; <paramref name="Help"/> a guide's web address, opened by
    /// the row's How to set it up link.
    /// </summary>
    internal sealed record Entry(string Label, string Hint = "", Slider? Slider = null, Toggle? Toggle = null, Choice? Choice = null,
        InputAction? Binding = null, Action? Run = null, string? Picture = null, bool Segmented = false, bool Changed = false,
        string? Impact = null, bool Warn = false, string? Raw = null, int Depth = 0, bool? Open = null, string? GroupId = null, Action? Reset = null,
        bool Locked = false, string? Tag = null, bool TagHot = false, string? RunLabel = null, TextEntry? Text = null, string? Help = null,
        bool Danger = false);

    /// <summary>
    /// A clickable widget as the last frame drew it: its bounds, what a click does, and a slider's track.
    /// </summary>
    internal sealed record Hit(UiRect Bounds, Action Activate, Slider? Slider = null, UiRect? Track = null, string Label = "");

    /// <summary>
    /// The names <c>ui-open settings:&lt;name&gt;</c> takes: a page, or <c>graphics:&lt;sub-page&gt;</c>; compared ignoring case (spaces and "&amp;"
    /// count).
    /// </summary>
    internal static IEnumerable<string> PageNames =>
        Pages.Select(p => p.ToLowerInvariant()).Concat(GraphicsPages.Select(p => "graphics:" + p.ToLowerInvariant()))
            .Concat(["controls:overview", "controls:bindings"]);

    /// <summary>
    /// The page shown now, as <see cref="PageNames"/> spells it.
    /// </summary>
    internal string PageName => Page == GraphicsPageIndex ? "graphics:" + GraphicsPages[GraphicsPage].ToLowerInvariant()
        : Page == ControlsPageIndex ? (KeybindOverview.Open ? "controls:overview" : "controls:bindings") : Pages[Page].ToLowerInvariant();

    /// <summary>
    /// Switches to a page by name (see <see cref="PageNames"/>); false when there is none.
    /// </summary>
    internal bool TryOpenPage(string name)
    {
        string[] parts = name.Split(':', 2);
        int index = Array.FindIndex(Pages, p => p.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;

        if (index == ControlsPageIndex)
        {
            bool overview = parts.Length == 1 || parts[1].Equals("overview", StringComparison.OrdinalIgnoreCase);
            if (!overview && !parts[1].Equals("bindings", StringComparison.OrdinalIgnoreCase)) return false;

            Navigate(index);
            KeybindOverview.Show(overview);
            return true;
        }

        int sub = parts.Length == 2 ? Array.FindIndex(GraphicsPages, p => p.Equals(parts[1], StringComparison.OrdinalIgnoreCase)) : GraphicsPage;
        if (parts.Length == 2 && (index != 1 || sub < 0)) return false;

        Navigate(index);
        GraphicsPage = sub;
        return true;
    }

    /// <summary>
    /// The labelled clickable widgets as the last frame drew them (agent control channel: ui-tree, ui-click); sliders are left out.
    /// </summary>
    internal IReadOnlyList<(string Label, UiRect Bounds, Action Activate)> Clickables =>
        [.. Hits.Where(h => h.Label.Length > 0 && h.Slider is null).Select(h => (h.Label, h.Bounds, h.Activate))];

    /// <summary>
    /// Whether <paramref name="p"/> is over a widget a click acts on in the last frame (the enhanced Hardware mouse's hand).
    /// </summary>
    public bool OverClickable(Vector2 p) => Visible && Hits.Any(h => h.Bounds.Contains(p.X, p.Y));

    /// <summary>
    /// The sliders as the last frame drew them, with the track they sit on (agent control channel: ui-tree, ui-set).
    /// </summary>
    internal IReadOnlyList<(Slider Slider, UiRect Bounds)> SliderHits => [.. Hits.Where(h => h.Slider is not null).Select(h => (h.Slider!, h.Bounds))];

    /// <summary>
    /// The panel's sliders.
    /// </summary>
    public IReadOnlyList<Slider> Sliders => Values.Sliders;

    /// <summary>
    /// The panel's switches.
    /// </summary>
    public IReadOnlyList<Toggle> Toggles => Values.Toggles;

    /// <summary>
    /// Whether the menu shows (open, or still sliding out); setting it opens or closes it, dropping what was under way, and closing saves.
    /// </summary>
    public bool Visible
    {
        get => MenuOpen || Motion.MenuProgress > 0;
        set
        {
            if (MenuOpen == value)
            {
                if (value && Window.Minimized) Window.SetMinimized(false);
                return;
            }

            MenuOpen = value;
            _dragging = null;
            _thumbGrab = null;
            Window.EndDrag();
            Rebinding = null;
            ActiveChoice = null;
            ResetPending = false;
            PresetNaming.Open = false;
            Search.Clear();
            ModsPage.FilterFocused = false;
            if (Page == ControlsPageIndex) KeybindOverview.Filter.Clear();
            Focus = -1;
            Notice = "";
            EditingNumber = null;
            TextEdit.Cancel();

            if (value)
            {
                Window.SetMinimized(false);
                Motion.LastFrameAt = 0;
                Motion.DockProgress = GraphicsDocked ? 1f : 0f;
                Motion.DockSideProgress = Window.DockRight ? 1f : 0f;
                Player.SetSettingsOpen(true);
                Player.CloseOptions = () => Visible = false;
                SyncHudVisibility();
            }
            else
            {
                Window.SetMinimized(false);
                SyncHudVisibility();
                save();
            }
        }
    }

    /// <summary>
    /// Whether the settings window is open and blocking the world (false while closed or minimized to its floating bar).
    /// </summary>
    public bool Modal => Visible && !Window.Minimized;

    /// <summary>
    /// Opens the settings window, restores it if minimized, or closes it if already expanded.
    /// </summary>
    public void Toggle()
    {
        if (Visible && Window.Minimized) Window.SetMinimized(false);
        else Visible = !Visible;
    }

    /// <summary>
    /// Set by the showcase: presets are neither read from nor written to disk.
    /// </summary>
    internal bool NoDiskWrites { get; set; }

    /// <summary>
    /// Opens the menu on the Graphics page's tab <paramref name="tab"/>.
    /// </summary>
    internal void ShowGraphicsTab(int tab)
    {
        Visible = true;
        Page = GraphicsPageIndex;
        GraphicsPage = tab;
        ActiveChoice = null;
        PresetNaming.Open = false;
        Search.Clear();
        ScrollOffset = ScrollTarget = 0;
        Motion.DockProgress = GraphicsDocked ? 1f : 0f;
        Motion.DockSideProgress = Window.DockRight ? 1f : 0f;
        SyncHudVisibility();
    }

    /// <summary>
    /// Opens a drop-down at <paramref name="at"/>, its chosen option highlighted.
    /// </summary>
    internal void OpenChoice(Choice choice, UiRect at)
    {
        ActiveChoice = choice;
        ChoiceSelection = Math.Clamp(choice.Current(), 0, Math.Max(0, choice.Options().Count - 1));
        ChoiceScroll = Math.Max(0, ChoiceSelection - 3);
        Canvas.ChoiceAnchor = at;
        Focus = -1;
    }

    /// <summary>
    /// The option the arrow keys move to from <paramref name="from"/> in <paramref name="step"/>'s direction: the nearest one that can be chosen
    /// (<see cref="Choice.Allows"/>), else <paramref name="from"/>.
    /// </summary>
    static int NextAllowed(Choice choice, int from, int step)
    {
        int count = choice.Options().Count;
        for (int i = from + step; i >= 0 && i < count; i += step)
        {
            if (choice.Allows(i)) return i;
        }

        return Math.Clamp(from, 0, Math.Max(0, count - 1));
    }

    /// <summary>
    /// Shows page <paramref name="next"/> from its top.
    /// </summary>
    internal void Navigate(int next)
    {
        if (Page != GraphicsPageIndex && next == GraphicsPageIndex) _lastNonGraphicsPage = Page;
        else if (next != GraphicsPageIndex) _lastNonGraphicsPage = next;

        if (Page == ControlsPageIndex) KeybindOverview.Filter.Clear();
        Page = next;
        ScrollOffset = ScrollTarget = 0;
        Motion.ContentProgress = 0;
        Focus = -1;
        ActiveChoice = null;
        Rebinding = null;
        Notice = "";
        Search.Clear();
        if (next == ControlsPageIndex) KeybindOverview.Show(true);
        SyncHudVisibility();
    }

    /// <summary>
    /// Sets the look switch <paramref name="label"/> (the showcase).
    /// </summary>
    internal void ShowcaseSwitch(string label, bool on)
    {
        if (Values.Toggles.FirstOrDefault(t => t.Label == label) is { } t) t.Set(on);
    }

    /// <summary>
    /// Sets the slider <paramref name="label"/> (the showcase).
    /// </summary>
    internal void ShowcaseSet(string label, float value)
    {
        if (Values.Sliders.FirstOrDefault(s => s.Label == label) is { } s) s.Set(value);
    }

    #endregion

    #region Host hooks

    /// <summary>
    /// What the upscaler rows report as their state; null on a host without them.
    /// </summary>
    public Func<string>? UpscalerStatus { get; init; }

    /// <summary>
    /// Whether a Display row, by its row's key (a Tab panel label or the catalogue key), is shown now; null on a host without conditional rows
    /// (the Metal host hides the render scale or the render resolution by the upscaler and full screen).
    /// </summary>
    public Func<string, bool>? DisplayRowShown { get; init; }

    /// <summary>
    /// The Render resolution row's choices with their pixel sizes on the screen as it is now; null: the catalogue's names.
    /// </summary>
    public Func<string[]>? RenderResolutionLabels { get; init; }

    /// <summary>
    /// What the Frame generation row reports as its state ("active", "off", ...); null on a host without that setting.
    /// </summary>
    public Func<string>? FrameGenerationStatus { get; init; }

    /// <summary>
    /// Whether the current display supports HDR output; null on a host that does not query display capability before enabling it.
    /// </summary>
    public Func<bool>? HdrSupported { get; init; }

    /// <summary>
    /// The Monitor row's monitor names, in the order its numbers count (<see cref="Rendering.Display.GlfwMonitors.Names"/>); null on a host without that
    /// setting.
    /// </summary>
    public Func<IReadOnlyList<string>>? MonitorNames { get; init; }

    /// <summary>
    /// Moves a full-screen window to the newly chosen monitor.
    /// </summary>
    public Action? MonitorChanged { get; init; }

    /// <summary>
    /// The Full screen and Resolution rows on a host that switches screen modes itself (the Vulkan game); null: full screen is the panel's switch.
    /// </summary>
    internal ScreenModeHooks? ScreenModeRows { get; init; }

    /// <summary>
    /// The Graphics card row's cards: every Vulkan device (<see cref="Rendering.Gpu.Core.VulkanDevice.Candidates"/>) with why the game cannot draw on
    /// it (null when it can); null on a host without that setting.
    /// </summary>
    public Func<IReadOnlyList<(string Name, string? Unusable)>>? GpuCards { get; init; }

    /// <summary>
    /// The attackers per target of the loaded game data (CONSTANTS <c>max num attack slots</c>, 1 to 5), the Faithful value.
    /// </summary>
    public int LoadedAttackSlots { get; set; } = 1;

    /// <summary>
    /// Hands changed world settings (their <see cref="UserConfig"/> properties; the config holds the new values) to the running world.
    /// </summary>
    public Action<IEnumerable<string>>? WorldSettingsChanged { get; set; }

    /// <summary>
    /// Sets a switch of the world on the running world (<see cref="WorldSwitch"/>) when its toggle or Restore defaults changes it.
    /// </summary>
    public Action<WorldSwitch, bool>? WorldSwitchChanged { get; set; }

    /// <summary>
    /// The Tutorials option changed (the config holds it).
    /// </summary>
    public Action<bool>? TutorialsChanged { get; set; }

    /// <summary>
    /// The Reset Tutorials button.
    /// </summary>
    public Action? ResetTutorials { get; set; }

    /// <summary>
    /// The Debug menu option changed (Advanced settings; off closes the menu if open).
    /// </summary>
    internal Action<bool>? DebugMenuChanged { get; set; }

    /// <summary>
    /// The fast speeds changed (<see cref="UserConfig.FastSpeed"/>, <see cref="UserConfig.FastestSpeed"/>).
    /// </summary>
    public Action? TimeSpeedsChanged { get; set; }

    /// <summary>
    /// Applies a new camera rotation speed (<see cref="UserConfig.CameraRotateSpeed"/>) to the camera.
    /// </summary>
    public Action<float>? CameraRotateSpeedChanged { get; set; }

    /// <summary>
    /// A camera option other than the rotation speed changed (invert X / Y, smoothing, move speed, zoom speed; <see cref="UserConfig.ApplyCamera"/>).
    /// </summary>
    public Action? CameraChanged { get; set; }

    /// <summary>
    /// The person races of the loaded data with their skin default (<c>CharacterRenderer.PersonRaces</c>), listed on Graphics > Skin.
    /// </summary>
    public IReadOnlyList<(string Id, string Name, bool Default)> SkinRaceList { get; set; } = [];

    /// <summary>
    /// A race's skin was turned on or off (the config's <see cref="UserConfig.SkinRaces"/> holds it); the game hands it to the character renderer.
    /// </summary>
    public Action? SkinRacesChanged { get; set; }

    /// <summary>
    /// Called when a Gameplay setting changes (the config holds the new values); the game hands them to the running world.
    /// </summary>
    public Action? GameplayChanged { get; set; }

    /// <summary>
    /// Called when an audio slider changes (the config holds the new values); the game applies them to the running sound.
    /// </summary>
    public Action? AudioChanged { get; set; }

    /// <summary>
    /// The Output device row's choices: the outputs the sound can play on (<see cref="Audio.AudioSystem.OutputDevices"/>); null or empty hides
    /// the row (a host without sound).
    /// </summary>
    public Func<IReadOnlyList<string>>? AudioDevices { get; set; }

    /// <summary>
    /// Moves the sound to the newly chosen output (<see cref="UserConfig.AudioDevice"/>).
    /// </summary>
    public Action? AudioDeviceChanged { get; set; }

    /// <summary>
    /// The Input device row's choices: microphones available for proximity voice chat (<see cref="Audio.AudioSystem.InputDevices"/>); null or empty
    /// hides the row (a host without sound or capture devices).
    /// </summary>
    public Func<IReadOnlyList<string>>? AudioInputDevices { get; set; }

    /// <summary>
    /// Reopens proximity voice capture on the newly chosen microphone (<see cref="UserConfig.VoiceInputDevice"/>).
    /// </summary>
    public Action? AudioInputDeviceChanged { get; set; }

    /// <summary>
    /// Routes proximity voice playback to the newly chosen output (<see cref="UserConfig.VoiceOutputDevice"/>; null: same as the game output).
    /// </summary>
    public Action? VoiceOutputDeviceChanged { get; set; }

    /// <summary>
    /// The registered settings; read each time the page is drawn, since mods load after the menu may be made.
    /// </summary>
    public Func<IReadOnlyList<ModSettingsGroup>> ModSettings { get; set; } = () => [];

    /// <summary>
    /// The enabled mods' names and folders, in load order: where the look bar finds the look presets mods ship.
    /// </summary>
    public Func<IReadOnlyList<(string Name, string Folder)>> ModFolders { get; set; } = () => [];

    #endregion

    #region Rows

    /// <summary>
    /// The prefix of a switch's key in <c>meitou.user.json</c>'s <c>graphics</c> (the Faithful / Meitou ones and the plain on/off ones alike).
    /// </summary>
    internal const string SwitchKeyPrefix = "Meitou: ";
    /// <summary>
    /// The Tick ahead row's hint.
    /// </summary>
    internal const string TickAheadHint =
        "Runs the next world tick while the frame draws. Higher frame rates in big fights and crowds, up to 33 ms more input delay.";
    /// <summary>
    /// The Simulation downshift row's label.
    /// </summary>
    internal const string DownshiftName = "Simulation downshift";
    /// <summary>
    /// The Simulation downshift row's hint.
    /// </summary>
    internal const string DownshiftHint =
        "Drops the simulation to 15 or 10 ticks per game second under heavy load. Smoother frame rates at high speeds in crowds, "
            + "but coarser physics, combat and AI steps while active.";
    /// <summary>
    /// The Frame generation row's hint, its state in place of {1}.
    /// </summary>
    const string FrameGenerationTemplate =
        "Adds a generated frame between rendered ones. Nearly twice the frame rate, a little more input delay. Now: {1}";
    /// <summary>
    /// The Frame generation row's choices.
    /// </summary>
    internal static readonly string[] FrameGenerationChoices = ["Off", "FSR 3", "DLSS", "FSR 4"];
    /// <summary>
    /// The Tick ahead row's choices.
    /// </summary>
    internal static readonly string[] TickAheadChoices = ["Faithful (in series)", "Meitou (when busy)", "Always on"];
    /// <summary>
    /// The Full screen row's hint on a host with screen modes (<see cref="ScreenModeRows"/>).
    /// </summary>
    internal const string ScreenModeHint =
        "Borderless fills the monitor at its own resolution and switches away instantly. Exclusive changes the monitor to the Resolution below - "
            + "use it if borderless does not work for you.";
    /// <summary>
    /// The Resolution row's hint (<see cref="UserConfig.Resolution"/>).
    /// </summary>
    internal const string ResolutionHint =
        "The window's size, and the monitor's mode in exclusive full screen. Automatic: a maximized window.";
    /// <summary>
    /// The Monitor row's name.
    /// </summary>
    internal const string MonitorName = "Monitor";
    /// <summary>
    /// The Monitor row's hint (<see cref="UserConfig.Monitor"/>).
    /// </summary>
    internal const string MonitorHint =
        "Which monitor the game starts and goes full screen on. Automatic uses the monitor the window is on, or the first monitor on Wayland.";
    /// <summary>
    /// The Graphics card row's name.
    /// </summary>
    internal const string GpuName = "Graphics card";
    /// <summary>
    /// The Graphics card row's hint (<see cref="UserConfig.Gpu"/>).
    /// </summary>
    internal const string GpuHint =
        "The graphics card the game draws on. Automatic: the fastest one there is, a dedicated card before one built into the processor, never the "
            + "CPU's integrated one.";
    /// <summary>
    /// The highest monitor number the launcher offers: it cannot list the computer's monitors, the game's own row does.
    /// </summary>
    internal const int LauncherMonitors = 4;
    /// <summary>
    /// The names of the HDR output rows of the Display page and of the launcher (docs/render-post.md "HDR output").
    /// </summary>
    internal const string HdrName = "HDR output", HdrPaperName = "White brightness", HdrPeakName = "Peak brightness";
    /// <summary>
    /// The HDR output row's hint on Windows/Vulkan.
    /// </summary>
    internal const string HdrHint = "Outputs an HDR10 signal for HDR displays. Turn HDR on in Windows first.";
    /// <summary>
    /// The HDR output row's hint on macOS/Metal.
    /// </summary>
    internal const string MacHdrHint = "Extended Dynamic Range output for an HDR or XDR display.";
    /// <summary>
    /// The HDR output row's hint when the current display cannot show HDR.
    /// </summary>
    internal const string HdrUnavailableHint = "The current display does not support HDR output.";
    /// <summary>
    /// The White brightness row's hint on Windows/Vulkan.
    /// </summary>
    internal const string HdrPaperHint = "Brightness of white in nits. Automatic matches your Windows desktop.";
    /// <summary>
    /// The White brightness row's hint on macOS/Metal.
    /// </summary>
    internal const string MacHdrPaperHint = "Brightness of white, in nits. Automatic matches macOS white.";
    /// <summary>
    /// The Peak brightness row's hint.
    /// </summary>
    internal const string HdrPeakHint = "Maximum brightness of your display in nits.";
    /// <summary>
    /// The platform-appropriate hint for the HDR output row (<see cref="MacHdrHint"/> on macOS, <see cref="HdrHint"/> elsewhere).
    /// </summary>
    internal static string PlatformHdrHint => OperatingSystem.IsMacOS() ? MacHdrHint : HdrHint;
    /// <summary>
    /// The platform-appropriate hint for the White brightness row (<see cref="MacHdrPaperHint"/> on macOS, <see cref="HdrPaperHint"/> elsewhere).
    /// </summary>
    internal static string PlatformHdrPaperHint => OperatingSystem.IsMacOS() ? MacHdrPaperHint : HdrPaperHint;
    /// <summary>
    /// The settings read once, when the game starts (by their row's key): their row says so, and says it louder once the value is no longer the one
    /// the game started with.
    /// </summary>
    static readonly HashSet<string> RestartKeys =
        ["gpu", WorldFrame.TerrainTextureQualitySlider, WorldFrame.WaterGridSlider, WorldFrame.WaterOceanSlider];
    /// <summary>
    /// The value each restart setting had when its row was first built (the menu is made with the game).
    /// </summary>
    readonly Dictionary<string, float> _atStart = [];
    /// <summary>
    /// The techniques of the effects with several: the choice that holds them (<see cref="WorldFrame.ChoiceSliders"/>), its first technique's
    /// position (below it the effect is off or the game's), the row's name, the techniques, the hint and the tab.
    /// </summary>
    static readonly (string Choice, int First, string Label, string[] Options, string Hint, string Section)[] Techniques =
    [
        (WorldFrame.SunShadowsChoice, 2, "Sun shadow technique", ["Soft cascades", "Ray traced"],
            "Choose between soft shadow cascades and per-pixel ray-traced sun shadows.",
            "Lighting"),
        (WorldFrame.OcclusionChoice, 1, "Ambient occlusion technique", ["SSAO", "GTAO"],
            "Choose between fast screen-space SSAO and more accurate horizon-based GTAO.",
            "Lighting"),
        (WorldFrame.GiChoice, 1, "Indirect light technique", ["Probes", "Probes and cache"],
            "Choose between ray-traced light probes alone, or probes paired with a near-camera cache.", "Lighting"),
    ];
    /// <summary>
    /// The technique each effect had when it was last on (this session), by its choice: turning the effect back on returns to it.
    /// </summary>
    readonly Dictionary<string, int> _lastTechnique = [];

    /// <summary>
    /// A row's label without its range or its numbering; Anti-aliasing reads Anti-aliasing/upscaling.
    /// </summary>
    internal static string Label(string label) =>
        label == "Anti-aliasing" ? "Anti-aliasing/upscaling" : Regex.Replace(label.Split('(')[0].Trim(), @"\s+0-\d+.*$", "")
        .Replace(" x", " multiplier", StringComparison.Ordinal).Replace(": error px", "", StringComparison.Ordinal);

    /// <summary>
    /// The page a Tab panel slider is on: Display, Advanced, or a Graphics sub-page (<see cref="GraphicsPages"/>).
    /// </summary>
    internal static string Section(string label)
    {
        if (label is "Time of day" or "Time speed") return "Advanced";
        if (label is "VSync" or "Full screen" or MetalUseUpscalingSlider or MetalPresetSlider or MetalRenderScaleSlider or MetalRenderResolutionSlider
                or MetalRetinaResolutionSlider or MetalUiResolutionSlider
            || WorldFrame.UpscalerSliders.Contains(label)
            || label is WorldFrame.DlssPresetSlider or WorldFrame.FsrVersionSlider or WorldFrame.Fsr4VariantSlider or WorldFrame.SmaaQualitySlider
            || label == WorldFrame.FilteringSlider
            || label is WorldFrame.TextureQualitySlider or WorldFrame.CharacterTextureQualitySlider
                or WorldFrame.TerrainTextureQualitySlider or WorldFrame.ObjectTextureQualitySlider) return "Display";

        return GraphicsSection(label, false);
    }

    /// <summary>
    /// The page a Tab panel switch is on: a Graphics sub-page (<see cref="GraphicsPages"/>), or Advanced (Interior lamps).
    /// </summary>
    internal static string ToggleSection(string label) => GraphicsSection(label, true);

    /// <summary>
    /// The Graphics tab a setting sits on, by subject (Display and Advanced settings are sorted out before this): a feature's switch, look
    /// settings, quality settings and its own distances on one tab, in its group (<see cref="FeatureGrouping.FeatureGroups"/>). Interior lamps is
    /// on Advanced; the anti-aliasing and weather particles switches are hidden.
    /// </summary>
    internal static string GraphicsSection(string label, bool toggle) => toggle ? SwitchSection(label) : SliderSection(label);

    /// <summary>
    /// The Graphics tab of a switch (<see cref="GraphicsSection"/>).
    /// </summary>
    static string SwitchSection(string label)
    {
        return label switch
        {
            "Interior lamps" or "Lamp warmth" or "People in closed buildings" => "Advanced",
            "Anti-aliasing" or "Weather particles" or "Haze" => "Hidden",
            "Shadows" or "Traced sun shadows" or "Contact shadows" or "Moving shadows" or "Lamp shadows" or "Soft grazing sun"
                or WorldFrame.SimpleShadowsSwitch or WorldFrame.TracedGrassSwitch or "Light through grass" or "PBR highlights"
                or "Linear lighting" or "Fires by day" => "Lighting",
            "Indirect light" or "Indoor GI" or "Hybrid GI" or "Ambient occlusion" or "Ground-truth occlusion" or "Light shafts" or "Planetshine"
                or WorldFrame.GiRelocateSwitch or WorldFrame.GiCloudShadowsSwitch or WorldFrame.GiCacheSwitch
                or WorldFrame.GiRaysSwitch or WorldFrame.GiCharactersSwitch or WorldFrame.GiBounceIntensitySlider
                or WorldFrame.GiBounceSaturationSlider => "Lighting",
            "Water" or "Water contact foam, wakes and ripples" or "Water surface shadows" or "Physical water shading"
                or "Clouds in water reflections" or "Optical wave caustics" or "Water algae and scum" or "Underwater view"
                or "Reflections" => "Water & reflections",
            "Ground parallax" or "Ground displacement (tessellation)" or "Ground trails" or "Ground normal maps" or "Ground blend" or WorldFrame.RockSmoothingSwitch
                or WorldFrame.SimpleTerrainSwitch => "Terrain",
            "Foliage ranges" or "Foliage levels" or "Far impostors" or WorldFrame.GrassCoverSwitch or WorldFrame.NearTreeFadeSwitch
                or "Interactive grass" or WorldFrame.ImpostorVegetationSwitch or WorldFrame.ImpostorRocksSwitch
                or WorldFrame.ImpostorRuinsSwitch or WorldFrame.ImpostorDebrisSwitch
                or WorldFrame.ImpostorResourcesSwitch => "Vegetation",
            WorldFrame.VolumetricHazeSwitch or "Night air" or "Night sky" or "Clouds" or "Cloud shadows" or "Cloud shadows in fog" or "High Altitude Clouds"
                or "Fog" or "Lit dust" or WorldFrame.WetWorldSwitch => "Sky & weather",
            "Tone map and grade" or "Adaptive exposure" or "Night grading" or "Dithering" => "Colour",
            "Heat haze" or WorldFrame.BloomSwitch or WorldFrame.DepthOfFieldSwitch or WorldFrame.CameraEffectsSwitch or WorldFrame.VignetteSwitch
                or WorldFrame.FilmGrainSwitch or WorldFrame.LetterboxSwitch => "Post FX",
            "Skin" or "Character levels" or "Advanced materials" or "Blood on weapons and gear" or "Blood cells" or "Blood on surfaces"
                or "Bolt tracers" or "Full-body IK" or WorldFrame.HairFittingSwitch or WorldFrame.MaterialHairSwitch
                or WorldFrame.MaterialClothSwitch or WorldFrame.MaterialSkinSwitch or WorldFrame.MaterialEyesSwitch
                or WorldFrame.MaterialMetalSwitch or WorldFrame.MaterialPolishSwitch or WorldFrame.MaterialBeadsSwitch => "Characters",
            "Item icons" or "Portrait and editor sun" or "Character editor bar" => "Interface",
            _ => "Objects",   // Draw distances, Mesh welding, Metal on buildings, Glass bottles
        };
    }

    /// <summary>
    /// The Graphics tab of a slider or choice (<see cref="GraphicsSection"/>), mostly by its label's start.
    /// </summary>
    static string SliderSection(string label)
    {
        bool S(string prefix) => label.StartsWith(prefix, StringComparison.Ordinal);

        if (label == WorldFrame.SunShadowsChoice || label == WorldFrame.SunSizeSlider || label == WorldFrame.SunStrengthSlider || S("Shadow"))
            return "Lighting";
        if (WorldFrame.ChoiceSliders.Contains(label) || S("Ambient") || S("Night ambient") || S("Light shafts") || S("Planetshine"))
            return "Lighting";
        if (S("Water") || S("Far water") || label == WorldFrame.ReflectionRangeSlider || label == WorldFrame.ReflectionSamplesSlider)
            return "Water & reflections";
        if (S("Terrain") || S("Ground")) return "Terrain";
        if (S("Foliage") || S("Large foliage") || S("Medium foliage") || S("Small foliage") || S("Grass") || S("Impostor") || S("Large impostor")
            || label == WorldFrame.NearTreeFadeDistanceSlider)
            return "Vegetation";
        if (S("Haze") || S("Volumetric haze") || label == WorldFrame.HazeDistanceSlider || label == WorldFrame.CloudHeightSlider
            || WorldFrame.HighCloudSliders.Contains(label) || WorldFrame.ParticleSliders.Contains(label))
            return "Sky & weather";
        if (label == WorldFrame.ExposureSlider || S("Tone map") || S("Hybrid") || S("Custom curve") || S("Grading") || S("Night grading")
            || S("Adaptive exposure"))
            return "Colour";
        if (S("Bloom") || S("Depth of field") || S("Heat haze") || S("Vignette") || S("Film grain") || S("Letterbox")) return "Post FX";
        if (label == WorldFrame.CharacterDistanceSlider) return "Characters";

        return "Objects";   // object, landmark and town distances, object LOD
    }

    /// <summary>
    /// The config key of a look switch's label.
    /// </summary>
    internal static string SwitchKey(string label) => SwitchKeyPrefix + label;

    /// <summary>
    /// False for a ground relief slider whose effect is off: quality and depth need the parallax or the displacement, each distance its own. The
    /// displacement counts only where its switch is offered (tessellation; not on Metal).
    /// </summary>
    bool ReliefSliderShown(string label)
    {
        bool displace = GroundRelief.DisplaceActive && Values.Toggles.Any(t => t.Label == "Ground displacement (tessellation)");
        return label switch
        {
            WorldFrame.GroundReliefQualitySlider or WorldFrame.GroundReliefDepthSlider => GroundRelief.ParallaxActive || displace,
            WorldFrame.GroundParallaxDistanceSlider or WorldFrame.GroundParallaxDepthSlider => GroundRelief.ParallaxActive,
            WorldFrame.GroundDisplaceDistanceSlider => displace,
            _ => true,
        };
    }

    /// <summary>
    /// <paramref name="row"/> with its restart tag when its setting is read at start-up only (<see cref="RestartKeys"/>).
    /// </summary>
    Entry Restarting(Entry row)
    {
        if (row.Raw is not { } key || !RestartKeys.Contains(key) || row.Label == "Custom value") return row;

        float now = row.Toggle is { } toggle
            ? (toggle.Get() ? 1 : 0)
            : row.Choice is { } choice
                ? choice.Current()
                : row.Slider?.Get() ?? 0;
        if (!_atStart.TryGetValue(key, out float start)) _atStart[key] = start = now;

        bool pending = MathF.Abs(now - start) > 1e-4f;

        return row with { Tag = pending ? "Restart to apply" : "Needs restart", TagHot = pending };
    }

    /// <summary>
    /// The Frame generation row's hint with its state now.
    /// </summary>
    string FrameGenerationHint() => Loc.Tr(FrameGenerationTemplate, FrameGenerationStatus?.Invoke() ?? Loc.Tr("off"));

    /// <summary>
    /// A Tab panel slider's key in the catalogue (<see cref="LauncherSchema.Find"/>): its label, or the top-level key of the display switches.
    /// </summary>
    static string CatalogueKey(string label) => label switch
    {
        "Full screen" => "fullScreen",
        "VSync" => "vSync",
        MetalUseUpscalingSlider => "metalUseUpscaling",
        MetalPresetSlider => "metalUpscaler",
        MetalRenderResolutionSlider => "metalRenderDivisor",
        MetalRetinaResolutionSlider => "metalRetinaResolution",
        MetalUiResolutionSlider => "metalUiAtScreenResolution",
        _ => label,
    };

    /// <summary>
    /// Where a Display row comes on its page: its place in the catalogue. The Metal render scale row is the game's own (its choices are the
    /// preset row's), ordered as the launcher's <c>metalRenderScale</c>.
    /// </summary>
    static int RowOrder(string key) => LauncherSchema.Order(key switch
    {
        MetalRenderScaleSlider => "metalRenderScale",
        // Under Full screen (the sort keeps the order rows were added in): the launcher has no Resolution, it cannot list the monitor's modes.
        "resolution" => "fullScreen",
        _ => key,
    });

    /// <summary>
    /// A Tab panel slider's row, as the launcher shows it: name, range, scale direction, value text and choices come from the catalogue
    /// (<see cref="LauncherSchema.Find"/>); the panel's slider only reads and writes the value (and marks the Faithful / Meitou values).
    /// </summary>
    Entry SliderEntry(Slider slider)
    {
        string key = slider.Label;
        var d = LauncherSchema.Find(CatalogueKey(key));

        if (d is { Kind: global::Meitou.Settings.SettingKind.Slider, Labels: null })
        {
            slider = slider with { Min = d.Min, Max = d.Max, Logarithmic = d.Logarithmic
                && d.Min > 0, Reversed = d.Reversed, Text = v => d.Text(v, Loc.TrCatalog), Scale = d.Scale };
        }

        // An on / off setting in the catalogue (full screen, VSync; colour grading's Off / On) is a switch, whatever the panel's slider; two
        // other named values (the wave resolution's 128 and 256) are a choice like any named values.
        if (d is { Kind: global::Meitou.Settings.SettingKind.Toggle } or { Labels: ["Off", "On"] })
        {
            return new(d?.Name ?? Label(key), SettingHints.SliderHint(slider),
                Toggle: new(key, () => slider.Get() >= 0.5f, v => slider.Set(v ? 1 : 0)), Raw: CatalogueKey(key));
        }

        string[]? options = key == MetalPresetSlider
            ? ["MetalFX Super Quality 0.77", "MetalFX Quality 0.67", "MetalFX Balanced 0.59", "MetalFX Performance 0.50",
                "MetalFX Temporal 0.40", "MetalFX Spatial 0.50 (alternative)", "MetalFX Spatial 0.40 (alternative)", "TAA 0.50 (experimental)",
                "Custom"]
            : key == MetalRenderResolutionSlider && RenderResolutionLabels?.Invoke() is { } sizes ? sizes
            : d?.Labels;
        string label = d?.Name ?? Label(key);
        string hint = key == MetalPresetSlider
            ? "MetalFX temporal is the default at every tier, while spatial options are alternatives. The preset sets the render scale, and the "
                + "slider lets you fine-tune it."
            : key == WorldFrame.UpscalerSliders[0]
                ? Loc.Tr("Smooths jagged edges and upscales the image. Active: {1}", Loc.Tr(UpscalerStatus?.Invoke() ?? "unavailable"))
            : SettingHints.SliderHint(slider);

        // The options are the slider's whole values from its left end (the preset row's are its own, from the panel's slider: the catalogue's
        // upscaler choice has no Disabled).
        float first = key == MetalPresetSlider ? slider.Min : d?.Min ?? slider.Min;
        string raw = CatalogueKey(key);
        return options is { } items
            ? new(label, hint, Choice: new(() => items, () => (int)MathF.Round(slider.Get() - first), i => slider.Set(i + first)), Raw: raw)
            : new(label, hint, Slider: slider, Raw: raw);
    }

    /// <summary>
    /// Whether a Graphics switch has a row: not the techniques a choice stands for (<see cref="WorldFrame.ChoiceDrivenSwitches"/> but the two master
    /// switches, when the choices exist), nor one whose effect is off (<see cref="RowShown"/>).
    /// </summary>
    bool ShownSwitch(string label) =>
        !(WorldFrame.ChoiceDrivenSwitches.Contains(label) && label is not ("Ambient occlusion" or "Indirect light")
            && Values.Sliders.Any(s => WorldFrame.ChoiceSliders.Contains(s.Label)))
        && RowShown(label);

    /// <summary>
    /// A technique choice's position (<see cref="WorldFrame.ChoiceSliders"/>); -1 when the panel has none.
    /// </summary>
    int ChoiceAt(string label) => Values.Sliders.FirstOrDefault(s => s.Label == label) is { } s ? (int)MathF.Round(s.Get()) : -1;

    /// <summary>
    /// Whether switch <paramref name="label"/> is on (true when the panel has none, so its rows show).
    /// </summary>
    bool SwitchOn(string label) => Values.Toggles.FirstOrDefault(t => t.Label == label)?.Get() ?? true;

    /// <summary>
    /// Whether a Graphics row acts now: a setting of an effect shows only while that effect is on, and one of a technique only with that technique
    /// (the cascades' map size, filter and count without the traced shadows, which draw no cascade, the size and filter also with their far
    /// cascades; the grass shadows with them; the screen-space contact shadows with the cascades; the cache's parts
    /// with the hybrid indirect light).
    /// </summary>
    bool RowShown(string label)
    {
        int sun = ChoiceAt(WorldFrame.SunShadowsChoice), occlusion = ChoiceAt(WorldFrame.OcclusionChoice), gi = ChoiceAt(WorldFrame.GiChoice);

        return label switch
        {
            WorldFrame.ShadowDistanceSlider => sun != 0,
            WorldFrame.ShadowMapSlider => sun is not (0 or 3),
            WorldFrame.ShadowFilterSlider => sun is -1 or 2 or 4,
            WorldFrame.ShadowCascadesSlider => sun is -1 or 2,
            WorldFrame.SimpleShadowsSwitch => sun is -1 or 1,
            "Contact shadows" => sun is not (3 or 4),
            "Moving shadows" => sun is -1 or 2,
            WorldFrame.TracedGrassSwitch or "Light through grass" or WorldFrame.SunSizeSlider => sun is -1 or 3 or 4,
            "Indoor GI" or WorldFrame.GiRelocateSwitch or WorldFrame.GiRaysSwitch or WorldFrame.GiCharactersSwitch
                or WorldFrame.GiBounceIntensitySlider or WorldFrame.GiBounceSaturationSlider => gi != 0,
            WorldFrame.GiCloudShadowsSwitch or WorldFrame.GiCacheSwitch => gi is -1 or 2,
            WorldFrame.GtaoQualitySlider => occlusion != 0 && SwitchOn("Ambient occlusion"),
            WorldFrame.ShaftStrengthSlider or WorldFrame.ShaftAirSlider or WorldFrame.ShaftAirDawnSlider
                or WorldFrame.ShaftQualitySlider => SwitchOn("Light shafts"),
            WorldFrame.VolumetricHazeDayStrengthSlider or WorldFrame.VolumetricHazeNightStrengthSlider => SwitchOn(WorldFrame.VolumetricHazeSwitch),
            WorldFrame.PlanetshineStrengthSlider => SwitchOn("Planetshine"),
            _ when WorldFrame.HighCloudSliders.Contains(label) => SwitchOn("High Altitude Clouds"),
            WorldFrame.WaterClaritySlider or WorldFrame.FarWaterClaritySlider or WorldFrame.WaterClearDistanceSlider or WorldFrame.WaveScaleSlider
                or WorldFrame.WaterGridSlider or WorldFrame.WaterOceanSlider => SwitchOn("Water"),
            WorldFrame.LandmarkDistanceSlider or WorldFrame.SkylinkSlider => SwitchOn("Draw distances"),
            WorldFrame.FoliageLodSlider => SwitchOn("Foliage levels"),
            WorldFrame.LargeFoliageRangeSlider or WorldFrame.MediumFoliageRangeSlider
                or WorldFrame.SmallFoliageRangeSlider => SwitchOn("Foliage ranges"),
            WorldFrame.ImpostorDistanceSlider or WorldFrame.LargeImpostorDistanceSlider
                or WorldFrame.ImpostorBudgetSlider or WorldFrame.ImpostorVegetationSwitch or WorldFrame.ImpostorRocksSwitch
                or WorldFrame.ImpostorRuinsSwitch or WorldFrame.ImpostorDebrisSwitch
                or WorldFrame.ImpostorResourcesSwitch => SwitchOn("Far impostors"),
            WorldFrame.NearTreeFadeDistanceSlider => SwitchOn(WorldFrame.NearTreeFadeSwitch),
            WorldFrame.MaterialHairSwitch or WorldFrame.MaterialClothSwitch or WorldFrame.MaterialSkinSwitch or WorldFrame.MaterialEyesSwitch
                or WorldFrame.MaterialMetalSwitch or WorldFrame.MaterialBeadsSwitch => SwitchOn("Advanced materials"),
            WorldFrame.MaterialPolishSwitch => SwitchOn("Advanced materials") && SwitchOn(WorldFrame.MaterialMetalSwitch),
            WorldFrame.ToneMapSlider or WorldFrame.GradingSlider => SwitchOn("Tone map and grade"),
            WorldFrame.ToneMixSlider => SwitchOn("Tone map and grade")
                && ChoiceAt(WorldFrame.ToneMapSlider) is -1 or (int)ToneMapOperator.Hybrid,
            WorldFrame.ToneToeSlider or WorldFrame.ToneSlopeSlider or WorldFrame.ToneShoulderSlider => SwitchOn("Tone map and grade")
                && ChoiceAt(WorldFrame.ToneMapSlider) is -1 or (int)ToneMapOperator.Custom,
            WorldFrame.GradeSaturationSlider or WorldFrame.GradeContrastSlider or WorldFrame.GradeShadowsSlider
                or WorldFrame.GradeHighlightsSlider => SwitchOn("Tone map and grade") && ChoiceAt(WorldFrame.GradingSlider) != 0,
            WorldFrame.NightGradeStrengthSlider => SwitchOn("Night grading"),
            WorldFrame.AdaptiveExposureSlider => SwitchOn("Adaptive exposure"),
            WorldFrame.BloomStrengthSlider => SwitchOn(WorldFrame.BloomSwitch),
            WorldFrame.DofApertureSlider or WorldFrame.CameraEffectsSwitch => SwitchOn(WorldFrame.DepthOfFieldSwitch),
            WorldFrame.VignetteStrengthSlider => SwitchOn(WorldFrame.VignetteSwitch),
            WorldFrame.GrainStrengthSlider => SwitchOn(WorldFrame.FilmGrainSwitch),
            WorldFrame.LetterboxAspectSlider => SwitchOn(WorldFrame.LetterboxSwitch),
            _ => true,
        };
    }

    /// <summary>
    /// A technique row's key (its place in <see cref="FeatureGrouping.FeatureGroups"/>): not a saved setting, the choice is.
    /// </summary>
    internal static string TechniqueKey(string choice) => choice + ": technique";

    /// <summary>
    /// Moves a technique choice: off or the game's (below <paramref name="first"/>) remembers the technique it leaves, on returns to it.
    /// </summary>
    void SetEffect(Slider choice, int first, int position)
    {
        int now = (int)MathF.Round(choice.Get());
        if (now >= first) _lastTechnique[choice.Label] = now;

        choice.Set(position < first ? position : _lastTechnique.GetValueOrDefault(choice.Label, first));
    }

    /// <summary>
    /// Original Kenshi graphics sliders kept visible when the Faithful look is selected (uncapped, with Faithful default range markers).
    /// </summary>
    static readonly HashSet<string> FaithfulGraphicsSliders =
    [
        WorldFrame.SunShadowsChoice, WorldFrame.ShadowDistanceSlider, WorldFrame.ShadowMapSlider,
        WorldFrame.WaterReflectionSlider, WorldFrame.ReflectionRangeSlider,
        WorldFrame.TerrainErrorSlider, WorldFrame.MaterialDistanceSlider,
        WorldFrame.FoliageDistanceSlider, WorldFrame.FoliageLodSlider, WorldFrame.GrassDistanceSlider, WorldFrame.GrassDensitySlider,
        WorldFrame.ObjectDistanceSlider, WorldFrame.DistantTownsSlider, WorldFrame.ObjectLodSlider,
        WorldFrame.CharacterDistanceSlider,
        WorldFrame.ParticleSliders[0], WorldFrame.ParticleSliders[1], WorldFrame.HazeDistanceSlider,
    ];

    /// <summary>
    /// Indices into <see cref="GraphicsPages"/> that hold Faithful (base Kenshi) graphics settings (omitting Meitou-only Colour, Post FX, Interface).
    /// </summary>
    static readonly int[] FaithfulGraphicsTabs = [0, 1, 2, 3, 4, 5, 6];

    /// <summary>
    /// Indices into <see cref="GraphicsPages"/> shown when the Meitou look is active.
    /// </summary>
    static readonly int[] AllGraphicsTabs = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];

    /// <summary>
    /// Graphics tab indices visible for the active visual style (<paramref name="faithful"/> omits Meitou-only tabs).
    /// </summary>
    internal static int[] VisibleGraphicsTabs(bool faithful) => faithful ? FaithfulGraphicsTabs : AllGraphicsTabs;

    /// <summary>
    /// Whether graphics switch <paramref name="label"/> is shown in Faithful mode (base-game settings only).
    /// </summary>
    internal static bool IsFaithfulToggle(string label) => QualityTiers.InBothLooks(label);

    /// <summary>
    /// Whether graphics slider <paramref name="label"/> is shown in Faithful mode (base-game settings only).
    /// </summary>
    internal static bool IsFaithfulSlider(string label) => FaithfulGraphicsSliders.Contains(label);

    /// <summary>
    /// The sun shadows' master switch, the head of the Shadows feature: Off | On in Faithful look, or Off | Faithful | Meitou in Meitou look.
    /// </summary>
    Entry SunShadowsRow(Slider choice)
    {
        const string hint = "Sun and lamp shadows across terrain, buildings and characters.";
        if (LookPresets.FaithfulLook)
        {
            var faithfulShadows = new Choice(() => ["Off", "On"], () => choice.Get() >= 0.5f ? 1 : 0, i => choice.Set(i == 0 ? 0 : 1));
            return new("Shadows", hint, Segmented: true, Choice: faithfulShadows, Raw: choice.Label);
        }

        // Off keeps no range to measure a tier by: from and to it, the choice alone sets the distance.
        var shadows = new Choice(() => ["Off", "Faithful", "Meitou"], () => Math.Min((int)MathF.Round(choice.Get()), 2), i =>
        {
            if (i == 0 || choice.Get() < 0.5f) SetEffect(choice, 2, i);
            else Tiers.KeepTier("Shadows", () => SetEffect(choice, 2, i));
        });

        return new("Shadows", hint, Segmented: true, Choice: shadows, Raw: choice.Label);
    }

    /// <summary>
    /// A switch as its row has it: the ambient occlusion and indirect light switches go through their technique choice, which keeps what depends
    /// on them right (the traced shadows need the indirect light) and returns to the technique last used.
    /// </summary>
    Toggle MasterSwitch(Toggle toggle)
    {
        string? label = toggle.Label switch
        {
            "Ambient occlusion" => WorldFrame.OcclusionChoice,
            "Indirect light" => WorldFrame.GiChoice,
            _ => null,
        };

        return label is not null && Values.Sliders.FirstOrDefault(s => s.Label == label) is { } choice
            ? toggle with { Set = v => SetEffect(choice, 1, v ? 1 : 0) }
            : toggle with { Set = v => Tiers.KeepTier(toggle.Label, () => toggle.Set(v)) };
    }

    /// <summary>
    /// The technique rows of a tab: one per effect that is on, under its master switch.
    /// </summary>
    IEnumerable<Entry> TechniqueRows(string section)
    {
        foreach (var (label, first, name, options, hint, tab) in Techniques)
        {
            if (tab != section || Values.Sliders.FirstOrDefault(s => s.Label == label) is not { } choice || choice.Get() < first - 0.5f)
                continue;

            var techniques = new Choice(() => options, () => (int)MathF.Round(choice.Get()) - first, i =>
            {
                _lastTechnique[label] = i + first;
                choice.Set(i + first);
            });
            yield return new(name, hint, Segmented: true, Choice: techniques, Raw: TechniqueKey(label));
        }
    }

    /// <summary>
    /// The rows shown: the search's results while it has a query, else the page's, the Display, Graphics and Advanced ones folded into features
    /// (on Display, the upscaler's and the HDR output's settings under their rows).
    /// </summary>
    internal List<Entry> Entries() => Search.Active ? Search.Results() : FoldedRows();

    /// <summary>
    /// The page's rows as it lists them: the Display, Graphics and Advanced ones folded into features, and after a Graphics tab's own the rows
    /// mods put on it (<see cref="ModSettingsRows.TabRows"/>).
    /// </summary>
    List<Entry> FoldedRows()
    {
        var rows = PageRows(Page, GraphicsPage);
        if (Page is not (0 or GraphicsPageIndex or AdvancedPageIndex)) return rows;

        rows = Grouping.Grouped(rows);
        if (Page == GraphicsPageIndex) rows.AddRange(ModsPage.Settings.TabRows(GraphicsTabs[GraphicsPage]));

        return rows;
    }

    /// <summary>
    /// The rows of page <paramref name="page"/> (of its tab <paramref name="tab"/> on Graphics) in their order, unfolded.
    /// </summary>
    internal List<Entry> PageRows(int page, int tab)
    {
        if (page == GraphicsPageIndex) return GraphicsRows(GraphicsPages[tab]);

        // In the catalogue's order, the launcher's (LauncherSchema.Order).
        var result = Values.Sliders
            .Where(s => s.Label is not ("Time of day" or "Time speed") && Section(s.Label) == Pages[page] && ReliefSliderShown(s.Label))
            .OrderBy(s => RowOrder(CatalogueKey(s.Label)))
            .Select(SliderEntry)
            .ToList();

        switch (page)
        {
            case 0:
                return DisplayRows(result);
            case 2:
                GamePages.InterfaceRows(result);
                break;
            case ControlsPageIndex:
                GamePages.ControlsRows(result);
                break;
            case 4:
                GamePages.AdvancedRows(result);
                break;
            case 5:
                GamePages.AudioRows(result);
                break;
            case 6:
                GamePages.GameplayRows(result);
                break;
            case ExtrasPageIndex:
                GamePages.ExtrasRows(result);
                break;
            case 7:
                GamePages.FixesRows(result);
                break;
        }

        return result;
    }

    /// <summary>
    /// A Graphics tab's rows: its switches, then its sliders (look rows marked against the look), in their features' order.
    /// </summary>
    List<Entry> GraphicsRows(string section)
    {
        var changes = LookPresets.LookChanges();
        bool faithfulLook = LookPresets.FaithfulLook;
        var switches = Values.Toggles
            .Where(toggle => ToggleSection(toggle.Label) == section && ShownSwitch(toggle.Label)
                && (!faithfulLook || IsFaithfulToggle(toggle.Label)))
            .OrderBy(toggle => LauncherSchema.Order(SwitchKey(toggle.Label)))
            .Select(toggle => LookSwitchRow(toggle, changes));
        var sliders = Values.Sliders
            .Where(s => GraphicsSliderShown(s, section) && (!faithfulLook || IsFaithfulSlider(s.Label)))
            .OrderBy(s => LauncherSchema.Order(s.Label))
            .Select(s => LookSliderRow(s, changes));
        var result = switches
            .Concat(sliders)
            .Concat(faithfulLook ? [] : TechniqueRows(section))
            .ToList();

        // Graphics > Characters, in the Skin feature (Meitou look only): one row per person race of the loaded data (mods too).
        if (section == "Characters" && !faithfulLook)
        {
            foreach (var (id, name, byDefault) in SkinRaceList)
            {
                string hint = byDefault ? "Uses warm skin light scattering on this race (on by default)." : "Robot race - no skin light scattering unless turned "
                    + "on.";
                result.Add(new(name, hint,
                    Toggle: new(name, () => Config.SkinRaces.TryGetValue(id, out bool on) ? on : byDefault, v =>
                    {
                        if (v == byDefault)
                            Config.SkinRaces.Remove(id);
                        else
                            Config.SkinRaces[id] = v;

                        SkinRacesChanged?.Invoke();
                    }, OnOff: true), Raw: "race:" + id));
            }
        }

        var grouped = result
            .OrderBy(e => e.Raw is { } raw ? FeatureGrouping.GroupRank(raw) : FeatureGrouping.FeatureGroups.Length)
            .Select(Restarting);

        return [.. grouped];
    }

    /// <summary>
    /// A Graphics switch's row, marked against the look (<see cref="LookPresets.LookRow"/>).
    /// </summary>
    Entry LookSwitchRow(Toggle toggle, HashSet<string> changes)
    {
        var row = new Entry(Label(toggle.Label), SettingHints.ToggleHint(toggle.Label), Toggle: MasterSwitch(toggle));

        return LookPresets.LookRow(row, SwitchKey(toggle.Label), toggle.Label, true, changes);
    }

    /// <summary>
    /// Whether a slider has a row on Graphics tab <paramref name="section"/>. The sun shadows' choice is its master switch; the occlusion's and the
    /// indirect light's are their switches' and technique rows'.
    /// </summary>
    bool GraphicsSliderShown(Slider s, string section) =>
        s.Label is not ("Time of day" or "Time speed" or WorldFrame.OcclusionChoice or WorldFrame.GiChoice)
        && Section(s.Label) == section && ReliefSliderShown(s.Label) && RowShown(s.Label);

    /// <summary>
    /// A Graphics slider's row (the sun shadows' choice as their master switch), marked against the look (<see cref="LookPresets.LookRow"/>).
    /// </summary>
    Entry LookSliderRow(Slider s, HashSet<string> changes)
    {
        var row = s.Label == WorldFrame.SunShadowsChoice ? SunShadowsRow(s) : SliderEntry(s);

        return LookPresets.LookRow(row, s.Label, s.Label, false, changes);
    }

    /// <summary>
    /// The Display page: its sliders, the frame limit, the monitor, world tick, frame generation and HDR output, in the catalogue's order; modes
    /// replace their sliders.
    /// </summary>
    List<Entry> DisplayRows(List<Entry> result)
    {
        // The Display page in the catalogue's order, as the launcher's: full screen, monitor, VSync, frame limit, frame generation, world tick,
        // then the display sliders.
        var fps = LauncherSchema.Find("fpsLimit");
        result.Add(new(fps?.Name ?? "Frame limit", fps?.Description ?? "", Slider: fps is null ? frameLimit
            : frameLimit with { Min = fps.Min, Max = fps.Max, Text = fps.Text }, Raw: "fpsLimit"));
        if (ScreenModeRows is { } screen) AddScreenModeRows(result, screen);
        if (MonitorNames is not null) result.Add(MonitorRow());
        if (GpuCards is not null) result.Add(GpuRow(GpuCards()));
        result.Add(new("World tick alongside drawing", TickAheadHint, Choice: new(() => TickAheadChoices, () => (int)Config.TickAhead,
            i => Config.TickAhead = (TickAheadMode)i),
            Raw: "tickAhead"));
        result.Add(new(DownshiftName, DownshiftHint,
            Toggle: new(DownshiftName, () => Config.Downshift, v => Config.Downshift = v, OnOff: true),
            Raw: "downshift"));

        if (!OperatingSystem.IsMacOS())
        {
            result.Add(new("Frame generation", FrameGenerationHint(), Choice: new(() => FrameGenerationChoices, () => (int)Config.FrameGenerationMethod,
                i => Config.FrameGenerationMethod = (FrameGenerationMethod)i), Raw: "frameGeneration"));
        }

        AddHdrRows(result);

        result.RemoveAll(e => !ShownNow(e));
        result = [.. result.OrderBy(e => RowOrder(e.Raw ?? ""))];

        return [.. result.SelectMany(row => Modes.ModeEntries(row, SliderValue)).Select(Restarting)];
    }

    /// <summary>
    /// The Full screen row (Window, Borderless, Exclusive) and the Resolution row under it, locked in borderless full screen, which keeps the
    /// monitor's own mode.
    /// </summary>
    void AddScreenModeRows(List<Entry> result, ScreenModeHooks screen)
    {
        result.Add(new("Full screen", ScreenModeHint, Choice: new(screen.Modes, screen.Current, screen.Choose), Raw: "fullScreen"));

        var sizes = screen.Resolutions();
        var options = new List<string> { "Automatic" };
        foreach (var (width, height) in sizes) options.Add(Loc.Tr("{1} x {2}", width, height));

        bool borderless = screen.Current() == (int)Rendering.Display.ScreenMode.Borderless;
        var choice = new Choice(() => options, () => ResolutionIndex(sizes, Config.Resolution), i => ChooseResolution(screen, sizes, i));
        result.Add(new("Resolution", ResolutionHint, Choice: choice, Raw: "resolution", Locked: borderless));
    }

    /// <summary>
    /// The Resolution row's position for the saved size: its place among <paramref name="sizes"/> after Automatic; 0 (Automatic) when none is
    /// saved or the monitor has no mode of that size.
    /// </summary>
    static int ResolutionIndex(IReadOnlyList<(int Width, int Height)> sizes, string? saved)
    {
        if (Rendering.Display.ScreenModes.Parse(saved) is not { } size) return 0;

        for (int i = 0; i < sizes.Count; i++)
        {
            if (sizes[i] == (size.X, size.Y)) return i + 1;
        }

        return 0;
    }

    /// <summary>
    /// Saves the chosen resolution (0 Automatic) and has the host apply it.
    /// </summary>
    void ChooseResolution(ScreenModeHooks screen, IReadOnlyList<(int Width, int Height)> sizes, int index)
    {
        Config.Resolution = index <= 0 || index > sizes.Count
            ? null
            : Rendering.Display.ScreenModes.Format(sizes[index - 1].Width, sizes[index - 1].Height);
        screen.ResolutionChanged();
    }

    Entry MonitorRow()
    {
        var options = new List<string> { "Automatic" };
        var names = MonitorNames?.Invoke() ?? [];
        for (int i = 0; i < names.Count; i++) options.Add(Loc.Tr("Monitor {1}: {2}", i + 1, names[i]));

        var choice = new Choice(() => options, () => Config.Monitor < options.Count ? Math.Max(Config.Monitor, 0) : 0, ChooseMonitor);
        return new(MonitorName, MonitorHint, Choice: choice, Raw: "monitor");
    }

    /// <summary>
    /// The Graphics card row: Automatic, then the cards the game can draw on, by name, then the ones it cannot, greyed out, with why in the hint;
    /// read at start-up.
    /// </summary>
    Entry GpuRow(IReadOnlyList<(string Name, string? Unusable)> cards)
    {
        List<string> names = [.. cards
            .Where(c => c.Unusable is null)
            .Select(c => c.Name)
            .Distinct()];
        List<(string Name, string? Unusable)> skipped = [.. cards
            .Where(c => c.Unusable is not null && !names.Contains(c.Name))
            .DistinctBy(c => c.Name)];

        var options = new List<string> { "Automatic" };
        options.AddRange(names);
        options.AddRange(skipped.Select(c => Loc.Tr("{1} (cannot be used)", c.Name)));

        var choice = new Choice(() => options, () => GpuChoiceIndex(names, Config.Gpu), i => Config.Gpu = i <= 0 ? null : names[i - 1],
            Disabled: i => i > names.Count);
        return new(GpuName, GpuRowHint(skipped), Choice: choice, Raw: "gpu");
    }

    /// <summary>
    /// The Graphics card row's hint: <see cref="GpuHint"/>, then why each card the game cannot draw on is left out (as log.txt says it).
    /// </summary>
    static string GpuRowHint(IReadOnlyList<(string Name, string? Unusable)> skipped)
    {
        if (skipped.Count == 0) return GpuHint;

        var reasons = skipped.Select(c => Loc.Tr("{1} cannot be used: {2}.", c.Name, c.Unusable));
        return string.Join(" ", reasons.Prepend(Loc.Tr(GpuHint)));
    }

    /// <summary>
    /// The Graphics card row's position for the saved card: its place among <paramref name="names"/> after Automatic; 0 (Automatic) when none is saved
    /// or it is no longer there.
    /// </summary>
    internal static int GpuChoiceIndex(IReadOnlyList<string> names, string? saved)
    {
        if (string.IsNullOrEmpty(saved)) return 0;

        for (int i = 0; i < names.Count; i++)
        {
            if (names[i] == saved) return i + 1;
        }

        return 0;
    }

    /// <summary>
    /// Chooses the monitor (0 automatic) and moves a full-screen window there.
    /// </summary>
    void ChooseMonitor(int index)
    {
        Config.Monitor = index;
        MonitorChanged?.Invoke();
    }

    /// <summary>
    /// The HDR output rows: the switch (locked when the current display does not support HDR), the white brightness (its lowest position automatic)
    /// and the peak brightness, both locked while HDR output is off or unsupported.
    /// </summary>
    void AddHdrRows(List<Entry> result)
    {
        bool supported = HdrSupported?.Invoke() ?? true;
        bool active = supported && Config.Hdr;
        string hint = supported ? PlatformHdrHint : HdrUnavailableHint;
        result.Add(new(HdrName, hint, Toggle: new(HdrName, () => active, v => Config.Hdr = v, OnOff: true), Raw: "hdr", Locked: !supported));

        // The lowest position is automatic: the white the desktop shows SDR content at.
        result.Add(new(HdrPaperName, PlatformHdrPaperHint, Slider: new Slider(HdrPaperName, UserConfig.HdrPaperAuto - 10, 500,
            () => Config.HdrPaperNits >= UserConfig.HdrPaperAuto ? Config.HdrPaperNits : UserConfig.HdrPaperAuto - 10,
            v => Config.HdrPaperNits = v < UserConfig.HdrPaperAuto ? 0 : MathF.Round(v / 10) * 10, "0",
            Text: HdrPaperText),
            Raw: "hdrPaperNits", Locked: !active));
        result.Add(new(HdrPeakName, HdrPeakHint, Slider: new Slider(HdrPeakName, 200, 4000, () => Config.HdrPeakNits,
            v => Config.HdrPeakNits = MathF.Round(v / 50) * 50, "0"), Raw: "hdrPeakNits", Locked: !active));
    }

    /// <summary>
    /// The White brightness slider's text: its nits, or Automatic with the desktop's below <see cref="UserConfig.HdrPaperAuto"/>.
    /// </summary>
    string HdrPaperText(float v) =>
        v < UserConfig.HdrPaperAuto
            ? Loc.Tr("Automatic ({1})", Config.HdrPaperNitsNow.ToString("0", CultureInfo.InvariantCulture))
            : v.ToString("0", CultureInfo.InvariantCulture);

    /// <summary>
    /// False for a row the catalogue shows only while another setting is at a value (<c>ShownWhen</c>: the DLSS preset, the FSR version, SMAA's
    /// quality, the upscalers' render scale and sharpness) and that one is not.
    /// </summary>
    bool ShownNow(Entry entry) => entry.Raw is not { } key || (DisplayRowShown?.Invoke(key) ?? true)
        && (LauncherSchema.Find(key)?.ShownWhen is not { } when || when.Holds(SliderValue));

    /// <summary>
    /// A slider's value by label; null when the panel has none.
    /// </summary>
    float? SliderValue(string label) => Values.Sliders.FirstOrDefault(s => s.Label == label)?.Get();

    /// <summary>
    /// An action's name for its row: its words spaced.
    /// </summary>
    internal static string ActionLabel(InputAction action) => action switch
    {
        InputAction.ToggleReplayMode => Loc.Mark("Toggle Replay Mode"),
        _ => Regex.Replace(action.ToString(), "(?<=[a-z0-9])(?=[A-Z])|(?<=[a-z])(?=[0-9])", " "),
    };

    /// <summary>
    /// An action's name in the notices: a code mod's action's caption (docs/modding.md "Key actions"), else <see cref="ActionLabel"/>.
    /// </summary>
    internal string Label(InputAction action) => Bindings.ModAction(action)?.Caption ?? ActionLabel(action);

    /// <summary>
    /// Whether an action appears in the Controls editor (host-only Quit and ToggleFps stay out).
    /// </summary>
    internal static bool CanEditBinding(InputAction action) => action is not (InputAction.Quit or InputAction.ToggleFps);

    /// <summary>
    /// A page's all-Faithful / all-Meitou switch over its Faithful / Meitou <paramref name="toggles"/> and the <paramref name="sliders"/> with both
    /// marks; it reads 1 when all are Meitou, 0 when all are Faithful, -1 when they are mixed.
    /// </summary>
    Entry SidesEntry(string label, string hint, string what, IReadOnlyList<Toggle> toggles, IReadOnlyList<Slider> sliders) =>
        new(label, hint, Segmented: true,
        Choice: new(() => ["All Faithful", "All Meitou"], () =>
        {
            var live = toggles.Where(t => !LookPresets.StuckSwitches.Contains(t.Label)).ToList();

            static bool AtMark(Slider s, float? mark) => mark is { } m && MathF.Abs(s.Get() - m) <= 0.002f * (s.Max - s.Min);

            return live.All(t => t.Get()) && sliders.All(s => AtMark(s, s.Meitou)) ? 1
                : live.All(t => !t.Get()) && sliders.All(s => AtMark(s, s.Faithful)) ? 0
                : -1;
        }, side =>
        {
            bool meitou = side == 1;

            foreach (var toggle in toggles.Where(t => t.Get() != meitou))
            {
                toggle.Set(meitou);
                if (toggle.Get() != meitou) LookPresets.StuckSwitches.Add(toggle.Label);
            }

            foreach (var slider in sliders) slider.Set((meitou ? slider.Meitou : slider.Faithful)!.Value);

            Notice = meitou ? $"Every {what} is Meitou." : $"Every {what} is as the game ships it.";
        }));

    /// <summary>
    /// The Advanced or Fixes page's all switch, over that page's Faithful / Meitou switches (not the plain on/off ones such as luckyren Mode, nor
    /// greyed ones) and sliders with both marks.
    /// </summary>
    internal Entry PageSidesEntry(List<Entry> entries, string label, string hint, string what) => SidesEntry(label, hint, what,
        entries.Where(e => !e.Locked).Select(e => e.Toggle).OfType<Toggle>().Where(t => t.Remaster).ToList(),
        entries.Where(e => !e.Locked).Select(e => e.Slider).OfType<Slider>().Where(s => s.Faithful is not null && s.Meitou is not null).ToList());

    #endregion

    #region Input

    /// <summary>
    /// The menu takes every point while expanded, and only its floating bar while minimized.
    /// </summary>
    public bool Contains(Vector2 at) => Visible && (!Window.Minimized || Window.MinimizedBounds.Contains(at.X, at.Y));

    /// <summary>
    /// A button press: a binding being set takes it, a typed value is committed first, then a slider starts its drag and any other widget acts on
    /// the release over it (<see cref="MouseUp(Vector2, MouseButton?)"/>); true while the menu takes the point.
    /// </summary>
    public bool MouseDown(Vector2 at, MouseButton button = MouseButton.Left)
    {
        if (!Visible) return false;

        _pressedHit = null;

        if (Window.Minimized)
        {
            if (!Window.MinimizedBounds.Contains(at.X, at.Y)) return false;

            Pointer = at;
            PointerDown = button == MouseButton.Left;
            if (button != MouseButton.Left) return true;

            var barHit = Hits.LastOrDefault(h => h.Bounds.Contains(at.X, at.Y));
            if (barHit is not null) _pressedHit = (barHit.Bounds, barHit.Label);
            else Window.BeginDrag(at);
            return true;
        }

        Pointer = at;
        PointerDown = button == MouseButton.Left;
        ScrollTarget = ScrollOffset;

        if (Rebinding is { } action)
        {
            if (button == MouseButton.Left && Hits.LastOrDefault(h => h.Bounds.Contains(at.X, at.Y)) is { } cancel)
            {
                _pressedHit = (cancel.Bounds, cancel.Label);
                return true;
            }

            SetBinding(action, button);
            return true;
        }

        if (button != MouseButton.Left) return true;

        if (PresetNaming.Open && PresetNaming.BoxBounds.Contains(at.X, at.Y))
        {
            PressTextField(PresetNaming.Field, PresetNaming.BoxBounds, at);
            return true;
        }

        // A press anywhere leaves the search and filter boxes; one on them focuses them again.
        Search.Focused = false;
        ModsPage.FilterFocused = false;
        if (Page == ControlsPageIndex) KeybindOverview.Filter.Focused = false;

        if (EditingNumber is not null)
        {
            if (NumberBounds.Contains(at.X, at.Y))
            {
                PressTextField(Number, NumberBounds, at);
                return true;
            }
            if (!CommitNumber()) return true;
        }
        if (TextEdit.Editing is not null)
        {
            if (TextEdit.Bounds.Contains(at.X, at.Y))
            {
                PressTextField(TextEdit.Field, TextEdit.Bounds, at);
                return true;
            }
            TextEdit.Commit();
        }

        if (!PresetNaming.Open && !ResetPending && PendingAction is null && ActiveChoice is null)
        {
            if (Search.PressIfHit(at) || ModsPage.PressFilterIfHit(at)) return true;
            if (Page == ControlsPageIndex && KeybindOverview.Open && !Search.Active && KeybindOverview.Filter.PressIfHit(at)) return true;
        }

        if (ActiveChoice is { Filter: { } filter } choice)
        {
            var box = Canvas.ChoiceFilterBounds(choice.Options().Count);
            if (box.Contains(at.X, at.Y))
            {
                PressTextField(filter, box, at);
                return true;
            }
        }

        if (GrabScrollBar(at)) return true;

        var hit = Hits.LastOrDefault(h => h.Bounds.Contains(at.X, at.Y));

        if (hit is null)
        {
            if (ActiveChoice is null && !ResetPending && PendingAction is null && !PresetNaming.Open && Window.BeginDrag(at))
                return true;

            ActiveChoice = null;
            return true;
        }

        Focus = Hits.IndexOf(hit);

        if (hit.Slider is not null)
        {
            Player.InterfaceSounds.Sound("Slider");
            _dragging = hit;
            MouseMove(at);
        }
        else _pressedHit = (hit.Bounds, hit.Label);

        return true;
    }

    /// <summary>
    /// A pointer move: a dragged slider, scroll bar or window follows it.
    /// </summary>
    public bool MouseMove(Vector2 at)
    {
        Pointer = at;
        if (!Visible) return false;

        if (Window.Dragging)
        {
            Window.DragMove(at);
            return true;
        }

        if (Window.Minimized) return Window.MinimizedBounds.Contains(at.X, at.Y);
        if (_selectingField is not null)
        {
            int? caret = (Player.NativeMeitouHud ? Player.HudComposer!.EditCaretAt(at, _selectingFieldBounds, preferFocused: true) : null)
                ?? Player.SettingsPainter?.EditCaretAt(at, _selectingFieldBounds, preferFocused: true);
            if (caret is { } c)
                _selectingField.Place(c, extend: true);
            return true;
        }
        if (_dragging is { Slider: { } slider, Track: { } track }) slider.SetFraction((at.X - track.X) / track.Width);
        else if (_thumbGrab is not null) DragScrollBar(at);

        return true;
    }

    /// <summary>
    /// A press inside a settings <see cref="TextField"/>: places the caret for a drag selection, or on a second press soon after selects the word
    /// there.
    /// </summary>
    internal void PressTextField(TextField field, UiRect bounds, Vector2 at)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        bool twice = _lastFieldPress is { } last && ReferenceEquals(last.Field, field)
            && System.Diagnostics.Stopwatch.GetElapsedTime(last.At, now).TotalSeconds < FieldDoubleClickSeconds;
        _lastFieldPress = twice ? null : (field, now);
        int? index = (Player.NativeMeitouHud ? Player.HudComposer!.EditCaretAt(at, bounds, preferFocused: false) : null)
            ?? Player.SettingsPainter?.EditCaretAt(at, bounds, preferFocused: false);
        if (index is not { } i) return;

        if (twice)
        {
            field.SelectWord(i);
            return;
        }

        field.Place(i);
        _selectingField = field;
        _selectingFieldBounds = bounds;
    }

    /// <summary>
    /// The button's release ends a slider's, text selection's, the scroll bar's or the window's drag; true when one was dragged. Without a position
    /// a pressed button does not act.
    /// </summary>
    public bool MouseUp() => MouseUp(Pointer, null);

    /// <summary>
    /// The release of <paramref name="button"/> at <paramref name="at"/>: as <see cref="MouseUp()"/>, and a left release over the widget the press
    /// went down on makes it act (a click, as the game's buttons).
    /// </summary>
    public bool MouseUp(Vector2 at, MouseButton? button)
    {
        bool had = _selectingField is not null || _dragging is not null || _thumbGrab is not null || Window.EndDrag();
        _selectingField = null;
        _selectingFieldBounds = null;
        _dragging = null;
        _thumbGrab = null;
        PointerDown = false;
        if (button == MouseButton.Left) ClickPressedHit(at);
        return had;
    }

    /// <summary>
    /// Makes the pressed widget act when <paramref name="at"/> is on it, and forgets it.
    /// </summary>
    void ClickPressedHit(Vector2 at)
    {
        if (_pressedHit is not { } pressed) return;

        _pressedHit = null;
        if (!Visible || Hits.LastOrDefault(h => h.Bounds.Contains(at.X, at.Y)) is not { } hit) return;
        if (hit.Bounds != pressed.Bounds || hit.Label != pressed.Label) return;

        Player.InterfaceSounds.Sound("General_Click");
        hit.Activate();
    }

    /// <summary>
    /// A press on the page's or open drop-down's scroll bar starts dragging its thumb; a press on the track centres it on the pointer.
    /// </summary>
    bool GrabScrollBar(Vector2 at)
    {
        if (!ScrollGeometry(out var track, out float max, out float offset) || !ScrollbarZone(track).Contains(at.X, at.Y)) return false;

        var thumb = ScrollThumb(track, max, offset);
        _thumbGrab = at.Y >= thumb.Y && at.Y < thumb.Y + thumb.Height ? at.Y - thumb.Y : thumb.Height / 2;
        DragScrollBar(at);
        return true;
    }

    /// <summary>
    /// Scrolls the page or drop-down so the dragged thumb's grab point is under the pointer.
    /// </summary>
    void DragScrollBar(Vector2 at)
    {
        if (_thumbGrab is not { } grab || !ScrollGeometry(out var track, out float max, out float offset)) return;
        float room = track.Height - ScrollThumb(track, max, offset).Height;
        if (room <= 0) return;

        float scroll = Math.Clamp((at.Y - grab - track.Y) / room * max, 0, max);
        if (ActiveChoice is not null) ChoiceScroll = (int)MathF.Round(scroll / (SettingsCanvas.ChoiceRowHeight * Scale));
        else ScrollOffset = ScrollTarget = scroll;
    }

    /// <summary>
    /// The scrollable surface under the active modal state, with offsets in pixels for both kinds of scrollbar.
    /// </summary>
    bool ScrollGeometry(out UiRect track, out float max, out float offset)
    {
        if (ActiveChoice is { } choice)
        {
            int count = choice.Options().Count;
            track = Canvas.ChoiceScrollTrack(count, choice.Filter is not null);
            float row = SettingsCanvas.ChoiceRowHeight * Scale;
            max = Math.Max(0, count - SettingsCanvas.ChoiceVisibleRows) * row;
            offset = ChoiceScroll * row;
        }
        else
        {
            track = ScrollTrack();
            max = MaxScroll;
            offset = ScrollOffset;
        }

        return max > 0 && !ResetPending && PendingAction is null && !PresetNaming.Open && Rebinding is null;
    }

    /// <summary>
    /// A wheel step: the drop-down, the mod details or the page scroll; true while the menu shows and is expanded.
    /// </summary>
    public bool Scroll(float steps)
    {
        if (!Modal) return false;
        if (EditingNumber is not null || TextEdit.Editing is not null || Rebinding is not null || ResetPending || PendingAction is not null)
            return true;
        if (ActiveChoice is { } choice)
            ChoiceScroll = Math.Clamp(ChoiceScroll - (int)steps, 0, Math.Max(0, choice.Options().Count - SettingsCanvas.ChoiceVisibleRows));
        else if (Page == ModsPageIndex && !Search.Active && ModsPage.ModsDetail.Contains(Pointer.X, Pointer.Y))
            ModsPage.ModsDetailScroll -= steps * 40;
        else ScrollTarget = Math.Clamp(ScrollTarget - steps * 60 * Scale, 0, MaxScroll);

        return true;
    }

    /// <summary>
    /// A key with no typed value: a binding being set takes it, Esc closes the dialog, the drop-down or the menu, a drop-down takes its keys, then
    /// Page Up / Down scroll and the focus keys move and act; true while the menu shows.
    /// </summary>
    public bool KeyDown(Key key, bool shift)
    {
        if (!Modal) return false;

        if (Rebinding is { } action)
        {
            RebindKey(action, key);
            return true;
        }

        if (key == Key.Escape)
        {
            if (PendingAction is not null || ResetPending)
            {
                PendingAction = null;
                ResetPending = false;
            }
            else if (ActiveChoice is not null) ActiveChoice = null;
            else if (Search.Active) Search.Clear();
            else if (Page == ControlsPageIndex && KeybindOverview.Open && KeybindOverview.Filter.Active) KeybindOverview.Filter.Clear();

            // Closing it is the original's Esc close-all (FUN_140917120): the other windows it closes go with it.
            else Player.EscapeCloseAll();

            return true;
        }

        if (ActiveChoice is { } choice)
        {
            if (key is Key.Up or Key.Down)
            {
                ChoiceSelection = NextAllowed(choice, ChoiceSelection, key == Key.Up ? -1 : 1);
                ChoiceScroll = Math.Clamp(ChoiceSelection - 3, 0, Math.Max(0, choice.Options().Count - SettingsCanvas.ChoiceVisibleRows));
            }

            if (key == Key.Enter && ChoiceSelection < choice.Options().Count && choice.Allows(ChoiceSelection))
            {
                choice.Choose(ChoiceSelection);
                ActiveChoice = null;
            }

            return true;
        }

        if (Page == ControlsPageIndex && KeybindOverview.Open && !Search.Active && !ResetPending && PendingAction is null)
        {
            KeybindOverview.PressKey(key, _heldModifiers);
            return true;
        }

        if (key is Key.PageDown or Key.PageUp) Scroll(key == Key.PageUp ? 5 : -5);
        if (Hits.Count == 0) return true;

        if (key is Key.Tab or Key.Up or Key.Down)
            Focus = (Focus + (key == Key.Up || key == Key.Tab && shift ? -1 : 1) + Hits.Count) % Hits.Count;
        else if (Focus >= 0 && Focus < Hits.Count)
        {
            var hit = Hits[Focus];
            if (hit.Slider is { } slider && key is Key.Left or Key.Right)
                slider.SetFraction(slider.Fraction + (key == Key.Left ? -1 : 1) * slider.KeyStep);
            else if (key is Key.Enter or Key.Space)
            {
                Player.InterfaceSounds.Sound("General_Click");
                hit.Activate();
            }
        }

        return true;
    }

    /// <summary>
    /// A key: the preset name dialog, else the search box (Ctrl+F focuses it), else the typed value's keys (Esc, Enter, Tab, then the
    /// editing keys of <see cref="TextField"/>), else as without Ctrl.
    /// </summary>
    public bool KeyDown(Key key, bool shift, bool ctrl, bool alt = false)
    {
        if (!Modal) return false;
        _heldModifiers = InputBindings.Modifiers(ctrl, shift, alt);
        if (PresetNaming.Open) return PresetNaming.OnKey(key, shift, ctrl);
        if (ActiveChoice?.Filter is { } filter) return ChoiceFilterKey(filter, key, shift, ctrl);
        if (Search.Focused) return Search.OnKey(key, shift, ctrl);
        if (ModsPage.FilterFocused) return ModsPage.OnFilterKey(key, shift, ctrl);
        if (Page == ControlsPageIndex && KeybindOverview.Filter.Focused)
        {
            if (key != Key.F || !ctrl) return KeybindOverview.Filter.OnKey(key, shift, ctrl);
            KeybindOverview.Filter.Focused = false;
        }
        if (TextEdit.Editing is not null) return TextEdit.OnKey(key, shift, ctrl);
        if (key == Key.F && ctrl && EditingNumber is null && Rebinding is null) return Search.Begin();
        if (EditingNumber is null) return KeyDown(key, shift);

        switch (key)
        {
            case Key.Escape:
                EditingNumber = null;
                Notice = "";
                break;
            case Key.Enter:
                CommitNumber();
                break;
            case Key.Tab:
                if (CommitNumber()) KeyDown(key, shift);
                break;
            default:
                string before = Number.Text;
                Number.OnKey(key, shift, ctrl, ClipboardNumber, Player.ClipboardWrite);
                if (Number.Text != before) Notice = "";
                break;
        }

        return true;
    }

    /// <summary>
    /// The open choice's filter edits text; its navigation keys still act on the list.
    /// </summary>
    bool ChoiceFilterKey(TextField filter, Key key, bool shift, bool ctrl)
    {
        if (key is Key.Escape or Key.Enter or Key.Up or Key.Down) return KeyDown(key, shift);
        if (key is Key.PageUp or Key.PageDown) return Scroll(key == Key.PageUp ? 5 : -5);

        string before = filter.Text;
        filter.OnKey(key, shift, ctrl, Player.ClipboardRead, Player.ClipboardWrite);
        if (filter.Text != before) ChoiceSelection = ChoiceScroll = 0;
        return true;
    }

    /// <summary>
    /// Whether the expanded settings panel has a field accepting characters through <see cref="TextInput"/>.
    /// </summary>
    internal bool TakesText => Modal && (PresetNaming.Open || ActiveChoice?.Filter is not null || Search.Focused || ModsPage.FilterFocused
        || Page == ControlsPageIndex && KeybindOverview.Filter.Focused || TextEdit.Editing is not null || EditingNumber is not null);

    /// <summary>
    /// A typed character: to the preset name dialog, drop-down filter, search box or a typed value (digits and the number's signs).
    /// </summary>
    public void TextInput(char value)
    {
        if (!Modal) return;

        if (PresetNaming.Open)
        {
            PresetNaming.OnText(value);
            return;
        }

        if (ActiveChoice?.Filter is { } filter)
        {
            if (!char.IsControl(value) && filter.Insert(value.ToString())) ChoiceSelection = ChoiceScroll = 0;
            return;
        }

        if (Search.Focused)
        {
            Search.OnText(value);
            return;
        }

        if (ModsPage.FilterFocused)
        {
            ModsPage.OnFilterText(value);
            return;
        }

        if (Page == ControlsPageIndex && KeybindOverview.Filter.Focused)
        {
            KeybindOverview.Filter.OnText(value);
            return;
        }

        if (TextEdit.Editing is not null)
        {
            TextEdit.OnText(value);
            return;
        }

        if (EditingNumber is null) return;
        if (NumberChars(value.ToString()) is { Length: > 0 } typed && Number.Insert(typed)) Notice = "";
    }

    /// <summary>
    /// The clipboard's text as a typed value takes it (<see cref="NumberChars"/>); null when there is none.
    /// </summary>
    string? ClipboardNumber() => Player.ClipboardRead?.Invoke() is { } text ? NumberChars(text) : null;

    /// <summary>
    /// The characters of <paramref name="text"/> a typed value takes: digits and the number's signs, a comma read as the decimal point.
    /// </summary>
    static string NumberChars(string text) =>
        new([.. text.Where(c => c is >= '0' and <= '9' or '.' or ',' or '-' or '+' or 'e' or 'E').Select(c => c == ',' ? '.' : c)]);

    /// <summary>
    /// Starts typing a slider's value in the box at <paramref name="at"/>, all of it selected.
    /// </summary>
    internal void BeginNumber(Slider slider, UiRect at)
    {
        EditingNumber = slider;
        Number.Set(MathF.Round(slider.Get() * slider.Scale, 4).ToString("G", CultureInfo.InvariantCulture));
        Number.SelectAll();
        NumberBounds = at;
        ScrollTarget = ScrollOffset;
        _dragging = null;
        _thumbGrab = null;
        Notice = "";
    }

    /// <summary>
    /// Sets the slider to the typed value; false, with a notice, when it is not a number.
    /// </summary>
    bool CommitNumber()
    {
        if (EditingNumber is not { } slider) return true;

        if (!float.TryParse(Number.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !float.IsFinite(value))
        {
            Notice = "Enter a valid number, or press Esc to cancel.";
            return false;
        }

        slider.Set(Math.Clamp(value / slider.Scale, slider.Min, slider.Max));
        EditingNumber = null;
        Notice = "";
        return true;
    }

    /// <summary>
    /// The modifiers held as the key being handled went down (<see cref="KeyDown(Key, bool, bool, bool)"/>), for chord rebinding.
    /// </summary>
    KeyModifiers _heldModifiers;

    /// <summary>
    /// Opens the shared binding capture, for an entire action or just the binding selected in Overview.
    /// </summary>
    internal void BeginBinding(InputAction action, Binding? replacing = null)
    {
        Rebinding = action;
        _replacingBinding = replacing;
        Notice = "";
    }

    /// <summary>
    /// A key while <paramref name="action"/> waits for its binding: Esc cancels, Delete or Backspace unbinds (only the selected alias in Overview),
    /// any other key binds (with held Ctrl/Shift/Alt modifiers as a chord, waiting while only a modifier goes down).
    /// </summary>
    void RebindKey(InputAction action, Key key)
    {
        var own = key is Key.LeftAlt or Key.RightAlt ? KeyModifiers.Alt : KeyModifiers.Ctrl;
        _loneModifier = LoneModifierAction(key) == action && (_heldModifiers & ~own) == 0 ? key : null;

        if (key == Key.Escape) Rebinding = null;
        else if (key == Key.Delete || key == Key.Backspace)
        {
            Bindings.Set(action, _replacingBinding is { } previous ? [.. Bindings.Get(action).Where(b => b != previous)] : []);
            Rebinding = null;
            Notice = "Binding cleared.";
        }
        else if (IsModifier(key)) return;
        else SetBinding(action, _heldModifiers != KeyModifiers.None ? Binding.Of(key).With(_heldModifiers) : key);
    }

    /// <summary>
    /// The action that can take a modifier key on its own, the one it has by default: Highlight either Alt, Orbit the left Ctrl. Null for every
    /// other key.
    /// </summary>
    internal static InputAction? LoneModifierAction(Key key) => key switch
    {
        Key.LeftAlt or Key.RightAlt => InputAction.Highlight,
        Key.LeftControl => InputAction.Orbit,
        _ => null,
    };

    /// <summary>
    /// Complete a standalone modifier's binding only if no chord key followed its press in this capture.
    /// </summary>
    internal void KeyUp(Key key)
    {
        if (Modal && Rebinding is { } action && _loneModifier == key) SetBinding(action, key);
    }

    /// <summary>
    /// Whether <paramref name="key"/> is a Ctrl, Shift or Alt key.
    /// </summary>
    internal static bool IsModifier(Key key) =>
        key is Key.LeftControl or Key.RightControl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt;

    /// <summary>
    /// Binds <paramref name="action"/> to <paramref name="binding"/>, taking it from other actions of its key map unless explicitly shared; a reserved key is
    /// refused with a notice.
    /// </summary>
    internal void SetBinding(InputAction action, Binding binding, bool add = false, bool share = false)
    {
        if (RefusedBinding(action, binding, Bindings.ModAction(action) is not null) is { } refusal)
        {
            Notice = refusal;
            return;
        }

        // Rotate item acts only over an inventory item, so it shares its control with whatever acts elsewhere (the camera's orbit by default).
        // The build map is a key map of its own (docs/game/ui-input.md section 4): its keys are taken only from its actions, and the reverse.
        var replacing = _replacingBinding;
        var conflicts = Bindings.Holders(action, binding);

        // A mouse button taken from another action is swapped: that action gets this one's old button, so the three buttons can be shuffled (the
        // buttons form a cycle otherwise).
        var previousMouse = replacing ?? (!add ? Bindings.Get(action).Where(b => b.IsMouse).Cast<Binding?>().FirstOrDefault() : null);
        if (!share && binding.IsMouse && conflicts.Length == 1 && previousMouse is { IsMouse: true } previous && previous != binding)
        {
            var other = conflicts[0];
            Bindings.Set(other, [.. Bindings.Get(other).Where(b => b != binding).Append(previous).Distinct()]);
            FinishBinding(action, binding, replacing, add);
            Notice = $"{Label(action)} bound to {binding.DisplayName()}; {Label(other)} moved to {previous.DisplayName()}.";
            return;
        }

        // A key taken from other actions leaves them: the original's binding map holds one action per key (docs/game/ui-input.md, Action table).
        if (!share)
            foreach (var other in conflicts) Bindings.Set(other, [.. Bindings.Get(other).Where(b => b != binding)]);

        FinishBinding(action, binding, replacing, add);
        if (share) Bindings.MarkShared(action, binding);

        Notice = share || conflicts.Length == 0
            ? $"{Label(action)} bound to {binding.DisplayName()}."
            : $"{Label(action)} bound to {binding.DisplayName()}, taken from {string.Join(", ", conflicts.Select(Label))}.";
    }

    /// <summary>
    /// Writes the new binding; Overview preserves the other aliases, while the list still replaces the whole action.
    /// </summary>
    void FinishBinding(InputAction action, Binding binding, Binding? replacing, bool add)
    {
        if (replacing is { } previous)
            Bindings.Set(action, [.. Bindings.Get(action).Select(b => b == previous ? binding : b).Distinct()]);
        else if (add)
            Bindings.Set(action, [.. Bindings.Get(action).Append(binding).Distinct()]);
        else Bindings.Set(action, binding);

        Rebinding = null;
        if (replacing is not null || add) KeybindOverview.FollowBinding(binding);
    }

    /// <summary>
    /// Why <paramref name="binding"/> cannot go to <paramref name="action"/>, or null: the reserved keys, for a code mod's action
    /// (<paramref name="modAction"/>) also the keys the game keeps (Insert reaches this page on the Metal host, which has no console key), and a
    /// mouse button for a build map action (build mode takes only keys there; its buttons place and clear).
    /// </summary>
    internal static string? RefusedBinding(InputAction action, Binding binding, bool modAction)
    {
        if (binding.IsMouse && InputBindings.IsBuildMap(action)) return "Build keys take a key, not a mouse button. Choose a key, or Esc to cancel.";
        if (binding.IsMouse) return null;

        if (!binding.IsChord && LoneModifierAction(binding.Key) == action) return null;

        bool reserved = InputBindings.Reserved(binding)
            || (binding.IsChord && InputBindings.HostChord(binding))
            || (modAction && InputBindings.HostKey(binding));
        return reserved ? "That key is reserved. Choose another key, or Esc to cancel." : null;
    }

    /// <summary>
    /// The settings the world plays by, which the world's rows show and change: the server's while the game plays on one (once it sent them), else
    /// the player's own.
    /// </summary>
    internal UserConfig WorldConfig => Player.ServerSettings?.View ?? Config;

    /// <summary>
    /// Stores <paramref name="on"/> as <paramref name="worldSwitch"/>'s setting and sets it on the running world (<see cref="WorldSwitchChanged"/>);
    /// on a server the host's change goes to it.
    /// </summary>
    internal void SetWorldSwitch(WorldSwitch worldSwitch, bool on)
    {
        worldSwitch.Store(WorldConfig, on);
        if (Player.ServerSettings is { View: not null } server) server.Edited();
        else WorldSwitchChanged?.Invoke(worldSwitch, on);
    }

    /// <summary>
    /// Stores a world setting other than a <see cref="WorldSwitch"/> with <paramref name="store"/> and hands it to the running world by its name
    /// <paramref name="setting"/>, its <see cref="UserConfig"/> property (<see cref="WorldSettingsChanged"/>); on a server the host's change goes to it.
    /// </summary>
    internal void SetWorldSetting(string setting, Action<UserConfig> store)
    {
        store(WorldConfig);
        if (Player.ServerSettings is { View: not null } server) server.Edited();
        else WorldSettingsChanged?.Invoke([setting]);
    }

    /// <summary>
    /// Every world setting to its default, in the player's own config and, for a server's host, on the server.
    /// </summary>
    void ResetWorldSettings()
    {
        var defaults = new UserConfig { Gameplay = new() }.WorldSettings();
        Config.TakeWorldSettings(defaults);
        WorldSettingsChanged?.Invoke(defaults.Select(setting => setting.Key));
        foreach (var worldSwitch in WorldSwitch.All) WorldSwitchChanged?.Invoke(worldSwitch, worldSwitch.Setting(Config));
        if (Player.ServerSettings is not { RestoresDefaults: true, View: { } server }) return;

        server.TakeWorldSettings(defaults);
        Player.ServerSettings.Edited();
    }

    /// <summary>
    /// Every camera setting, mouse option and key binding back to its default, returning the footer notice.
    /// </summary>
    string ResetControls()
    {
        GamePages.CameraRotateSpeed.Set(Data.World.KenshiCamera.DefaultRotateSpeed);
        Config.EdgeScroll = true;
        Config.CameraSmoothing = true;
        Config.ShiftPanBoost = true;
        Config.ShiftPanMultiplier = UserConfig.DefaultShiftPanMultiplier;
        Config.InvertX = false;
        Config.InvertY = true;
        Config.SwapMouseButtons = false;
        KeyMap.SwapButtons = false;
        Config.CameraMoveSpeed = Data.World.KenshiCamera.DefaultMoveSpeed;
        Config.CameraZoomSpeed = Data.World.KenshiCamera.DefaultZoomSpeed;
        CameraChanged?.Invoke();
        Bindings.ResetToDefaults();
        Config.KeyboardLayout = KeyboardLayoutMode.Auto;
        Rebinding = null;
        return "Controls restored to defaults.";
    }

    /// <summary>
    /// Restore defaults: every slider (but the time of day and speed) and switch to its value at start, the frame limit 240, the mods' settings and
    /// the other settings to their defaults.
    /// </summary>
    void Reset()
    {
        for (int i = 0; i < Values.Sliders.Count; i++)
            if (Values.Sliders[i].Label is not ("Time of day" or "Time speed")) Values.Sliders[i].Set(Defaults[i]);
        for (int i = 0; i < Values.Toggles.Count; i++)
            if (Values.Toggles[i].Get() != ToggleDefaults[i]) Values.Toggles[i].Set(ToggleDefaults[i]);

        frameLimit.Set(240);
        ModsPage.Settings.ResetModSettings();
        Config.SplashScreens = false;
        Config.ModLoadingScreens = true;
        Config.HiddenLoadingScreenMods.Clear();
        Config.MainMenuTransitions = true;
        Config.InGameTransitions = true;
        Config.MainMenuTransitionSpeed = 1.5f;
        Config.InGameTransitionSpeed = 1.5f;
        Config.CharacterFlights = false;
        Config.KeepTexturesAtCharacters = true;
        Config.KeepTexturesAtAllSquads = false;
        Config.CharacterFlightSeconds = UserConfig.DefaultFlightSeconds;
        Config.AdvancedRagdolls = true;
        Player.FormationDrag = Config.FormationDrag = false;
        Player.SquadFormations = Config.SquadFormations = false;
        Player.LimitBuildMoveDistance = Config.LimitBuildMoveDistance = true;
        Config.PauseOnLoad = true;
        Config.LoadingPause = false;
        Player.InventoryWindows.AutoOpenBags = Config.AutoOpenBags = true;
        Player.InventoryWindows.SplitStacks = Config.SplitStacks = true;
        Config.FixDoorBreak = Config.FixAmbienceSuffix = Config.FixWindStop = true;
        Player.Frontend.FixLoadButton = Config.FixLoadButton = true;
        Config.FixHeadTurnBack = true;
        Config.FixImeOutsideTextFields = true;
        Config.FixArmourClipping = Rendering.Characters.ArmourClipFix.Enabled = true;
        Config.KeepInfoPanel = true;
        Player.FixLockpickLabel = Config.FixLockpickLabel = true;
        Player.FixDyingLabel = Config.FixDyingLabel = true;
        Player.FixBuildingWindowClear = Config.FixBuildingWindowClear = true;
        Player.FixFloaterRange = Config.FixFloaterRange = true;
        Player.FixReplaceTargetWindow = Config.FixReplaceTargetWindow = true;
        Config.FixGround = true;
        Config.Audio = new();
        AudioChanged?.Invoke();
        Config.MuteCorpseFlies = false;
        Config.QuietCorpseFlies = false;
        Config.CorpseFlyRange = UserConfig.DefaultCorpseFlyRange;
        Config.MaxFactionSize = Config.MaxSquadSize = Config.MaxSquads = null;
        ResetWorldSettings();
        GameplayChanged?.Invoke();
        Config.HardwareMouse = false;
        Config.EnhancedHardwareMouse = true;
        Config.Tutorials = true;
        Player.MovementMarker = Player.RotationMarker = true;
        Config.MovementMarker = Config.RotationMarker = true;
        TutorialsChanged?.Invoke(true);
        Config.HoverOutline = true;
        Config.HighlightReach = Simulation.Player.PlayerSeat.DefaultHighlightReach;
        Config.HighlightToggles = false;
        Config.OutlineTint = true;
        Config.BuildingOutline = true;
        Player.BuildingSelection.DeselectBuildings = Config.DeselectBuildings = true;
        Player.BoxSelectInspects = Config.BoxSelectInspects = true;
        Player.AttackMove = Config.AttackMove = true;
        Config.DisableChristmas = false;
        Config.DisabledChristmasEffects = UserConfig.DefaultDisabledChristmasEffects;
        Rendering.Characters.BigHeadMode.Enabled = Config.BigHeadMode = false;
        Rendering.Characters.BigHeadMode.Wobble = Config.BobbleheadWobble = false;
        Rendering.Characters.GearBlood.KeptStains = Config.KeptStains = true;
        Config.CameraLeash = true;
        GamePages.ResetOptional();
        (Config.FastSpeed, Config.FastestSpeed) = (SimulationClock.DefaultSpeeds[1], SimulationClock.DefaultSpeeds[2]);
        TimeSpeedsChanged?.Invoke();
        Player.SetUiMode(UiMode.Meitou);
        Player.MeitouMainMenu = Config.MeitouMainMenu = true;
        Config.MainMenuSceneFromSave = true;
        Player.SpeedUnit = Config.SpeedUnit = SpeedUnit.Mph;
        Config.RunSpeedLabels = RunSpeedLabelMode.IconAndText;
        Config.HudEffectiveStats = true;
        Player.Floaters = Config.Floaters = FloaterMode.Simple;
        Player.GreyUnavailableVerbs = Config.GreyUnavailableVerbs = true;
        Player.InterfaceScale = Config.InterfaceScale = 1;
        Player.NoAnimations = Config.NoAnimations = false;
        Config.SettingsOpacity = 1;
        Config.GraphicsWindowDock = GraphicsDockMode.Normal;
        Window.ResetPosition();
        Player.ShowNames = Config.ShowNames = true;
        Player.ShowModInformation = Config.ShowModInformation = true;
        Player.ItemComparison = Config.ItemComparison = false;
        Player.ItemComparisonDeltas = Config.ItemComparisonDeltas = true;
        Player.ShowWorldRoads = Config.ShowWorldRoads = false;
        Player.ShowTownLimits = Config.ShowTownLimits = true;
        Player.WorldMap.SingleplayerMapPins = Config.SingleplayerMapPins = false;
        Player.PlayerTagRange = Config.PlayerTagRange = UserConfig.DefaultPlayerTagRange;
        Player.HideObscuredPlayerTags = Config.HideObscuredPlayerTags = true;
        Player.PlayerTagDots = Config.PlayerTagDots = UserConfig.DefaultPlayerTagDots;
        Player.PortraitBar.HighlightIdlePortraits = Config.HighlightIdlePortraits = false;
        Player.FeedbackButtonInPlay = Config.FeedbackButton = true;
        if (Config.HudLayout?.Docks.TryGetValue(Ui.Hud.HudLayoutConfig.FeedbackButtonId, out var fbDock) == true)
            fbDock.Visible = true;
        if (Player.HudComposer?.Layout.Docks.TryGetValue(Ui.Hud.HudLayoutConfig.FeedbackButtonId, out var liveFbDock) == true)
            liveFbDock.Visible = true;
        Config.Blood = true;
        Player.FeedbackCheckActivity = Config.FeedbackCheckActivity = true;
        Player.MemoryWarning.Enabled = Config.MemoryWarning = true;
        Player.Chat.Pings.Enabled = Config.ChatPings = true;
        Config.TickAhead = TickAheadMode.Always;
        Config.Downshift = false;
        ResetControls();
        Config.LookPreset = null;
        Config.FaithfulLook = false;
        Config.KeepAtLow.Clear();
        LookPresets.ChosenLook = null;
        Modes.CustomModes.Clear();
        ResetPending = false;
        Notice = "Default settings restored.";
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the menu: its motion, the window, the page, the footer and the dialogs.
    /// </summary>
    public void Draw(int width, int height, DebugOverlay.OverlayPass? pass = null)
    {
        if (!Visible || Player.UiTextures is not { } textures) return;

        KeyboardLabels.Refresh();
        SyncHudVisibility();
        Motion.AdvanceMotion();
        Art.Ensure(textures, Canvas.Meitou, Player.UiAtlas);
        PlaceWindow(width, height);
        Controls.Clear();
        Hits.Clear();
        Motion.AnimationScope = "chrome";
        float open = MenuMotion.Ease(Motion.MenuProgress);

        if (Window.Minimized)
        {
            Window.DrawMinimized();
            Motion.Opacity(0, open * Window.Opacity);
            PaintMenuControls(textures, width, height, pass);
            return;
        }

        float backdrop = Window.BackdropAlpha;
        if (backdrop > 0.001f) Canvas.Rect(new(0, 0, width, height), new(8 / 255f, 6 / 255f, 5 / 255f, backdrop));

        int windowStart = Controls.Count;
        DrawFrame();
        int contentStart = Controls.Count;
        DrawPage();
        Motion.Opacity(contentStart, MenuMotion.Ease(Motion.ContentProgress));
        DrawFooter();
        DrawDialogs();

        Motion.Opacity(0, open);
        Motion.Opacity(windowStart, Window.Opacity);
        PaintMenuControls(textures, width, height, pass);
    }

    /// <summary>
    /// Submits <see cref="Controls"/> through <see cref="Ui.Hud.HudComposer"/> (<see cref="Rendering.Ui.MeitouUiRenderer"/>) in Meitou UI mode, or
    /// <see cref="Rendering.Ui.UiPainter"/> in Faithful mode.
    /// </summary>
    void PaintMenuControls(Rendering.Ui.UiTextureStore textures, int width, int height, DebugOverlay.OverlayPass? pass)
    {
        if (Player.NativeMeitouHud)
        {
            pass?.Flush();
            Player.HudComposer!.DrawControlSlice(Player, textures.Target, width, height, Controls, Pointer, null, 0f,
                beginFrame: true, resetEditBoxes: true);
        }
        else
        {
            Player.SettingsPainter?.Draw(Controls, width, height, Pointer, null, pass: pass);
        }
    }

    /// <summary>
    /// The window's scale and bounds for a <paramref name="width"/> x <paramref name="height"/> screen (dense centered window; smoothly transitions
    /// to a 1/4-to-1/3-width full-height panel docked on the left or right edge on the Graphics tab so the live world shows unobstructed).
    /// </summary>
    void PlaceWindow(int width, int height)
    {
        float fullScale = Math.Max(0.35f, Math.Min(width / (FullWidth * 1.2f), height / (FullHeight * 1.2f)));
        float dockScale = Math.Max(0.35f, Math.Min(fullScale, (width * 0.34f) / DockedWidth));
        float dock = Dock;
        Scale = fullScale + (dockScale - fullScale) * dock;
        float targetDockHeight = Math.Clamp((height - 24f) / Math.Max(0.35f, dockScale), FullHeight, 1140f);
        WindowHeight = FullHeight + (targetDockHeight - FullHeight) * dock;
        Canvas.TextViewportHeight = height;
        float slide = (1 - MenuMotion.Ease(Motion.MenuProgress)) * 8 * Scale;
        Bounds = Window.Place(width, height, Scale, slide);
    }

    /// <summary>
    /// The window's chrome: the surface, the header with its back button (when docked), opacity slider, search box, dock-side toggle, minimize and
    /// close buttons, and the fading left navigation sidebar.
    /// </summary>
    void DrawFrame()
    {
        float w = WindowWidth, footerY = FooterTop, dock = Dock;
        Canvas.Surface(Bounds, "window");

        if (Canvas.Meitou)
        {
            var rim = new Vector4(196 / 255f, 174 / 255f, 140 / 255f, 0.22f);
            Canvas.Rect(Canvas.R(0, 0, w, HeaderHeight), new(10 / 255f, 8 / 255f, 7 / 255f, 0.46f));
            if (dock < 0.99f)
            {
                float sideAlpha = 1f - dock;
                Canvas.Rect(Canvas.R(0, HeaderHeight, SidebarWidth, footerY - HeaderHeight), new(12 / 255f, 10 / 255f, 9 / 255f, 0.44f * sideAlpha));
                Canvas.Rect(Canvas.R(SidebarWidth, HeaderHeight, 1, footerY - HeaderHeight), rim with { W = rim.W * sideAlpha });
            }

            Canvas.Rect(Canvas.R(0, footerY, w, FooterHeight), new(10 / 255f, 8 / 255f, 7 / 255f, 0.46f));
            Canvas.Rect(Canvas.R(0, HeaderHeight, w, 1), rim);
            Canvas.Rect(Canvas.R(0, footerY, w, 1), rim);
        }
        else
        {
            Controls.Add(new("settings-header", "Panel", Canvas.R(6, 3, w - 12, HeaderHeight - 6), "", "", "Kenshi_GenericWindowHeaderSkin", true,
                new Dictionary<string, string>(), Vector4.Zero, Pickable: false));
            Canvas.Rect(Canvas.R(OuterMargin, HeaderHeight - 1, w - OuterMargin * 2, 1), SettingsCanvas.MainInk with { W = 0.12f });
            if (dock < 0.99f)
                Canvas.Rect(Canvas.R(SidebarWidth, HeaderHeight + 8, 1, footerY - HeaderHeight - 14), SettingsCanvas.MainInk with { W = 0.12f * (1f - dock) });
        }

        if (dock > 0.01f)
        {
            int backStart = Controls.Count;
            var backR = Canvas.R(12, 7, 82, 22);
            Canvas.Button("Settings", backR, () => Navigate(_lastNonGraphicsPage), prefix: "< ");
            Canvas.Text("Graphics", Canvas.R(100, 4, 100, 28), 18, SettingsCanvas.LightInk);
            Motion.Opacity(backStart, dock);
        }

        if (dock < 0.99f)
        {
            int titleStart = Controls.Count;
            Canvas.Text("Settings", Canvas.R(OuterMargin, 4, 240, 28), 18, SettingsCanvas.LightInk);
            Motion.Opacity(titleStart, 1f - dock);
        }

        Window.DrawHeaderControls();
        var close = Canvas.R(w - 36, 6, 24, 24);
        Controls.Add(new("settings-close", "Button", close, "", "settings:close", "Kenshi_CloseButtonSkin", true,
            new Dictionary<string, string>(), Vector4.Zero));
        Hits.Add(new(close, () => Visible = false, Label: "Close"));
        Search.DrawBox();

        if (dock < 0.99f)
        {
            int sidebarStart = Controls.Count;
            bool interactive = dock < 0.5f;
            for (int i = 0; i < Pages.Length; i++)
            {
                int index = i;
                string? badge = i == ModsPageIndex && Player.TitleMenu.Mods is { } mods && mods.Rows.Count > 0
                    ? mods.Rows.Count(r => !r.Separator).ToString(CultureInfo.InvariantCulture)
                    : null;
                Canvas.SidebarNavItem(Pages[i], Canvas.R(10, TitleTop + i * 26, SidebarWidth - 20, 24), () => Navigate(index),
                    selected: Page == i && !Search.Active, badge: badge, interactive: interactive);
            }

            if (!Player.TitleOpen) DrawGameMenuActions(interactive);
            Motion.Opacity(sidebarStart, 1f - dock);
        }
    }

    /// <summary>
    /// Draws the integrated Esc-menu gameplay actions as larger, prominent rows at the bottom of the left sidebar.
    /// </summary>
    void DrawGameMenuActions(bool interactive)
    {
        bool host = Player.HostMenu.Offered;
        bool local = Player.Frontend.CanUseLocalSaves();
        bool restart = Player.Frontend.CanRestart;
        bool tickets = Player.Tickets.Offered;
        int rows = (local ? 6 : 3) + (host ? 2 : 0) + (tickets ? 1 : 0) + (restart ? 1 : 0);
        float step = Math.Min(38, (FooterTop - TitleTop - Pages.Length * 26 - 24) / rows);
        float rowH = step - 4;
        float baseY = FooterTop - step * rows - 12;
        float Row(int index) => baseY + step * index;
        Canvas.Rect(Canvas.R(12, baseY - 10, SidebarWidth - 24, 1), SettingsCanvas.MainInk with { W = 0.16f });

        int next = 0;
        if (local)
        {
            Canvas.SidebarAction("Save game", Canvas.R(10, Row(next++), SidebarWidth - 20, rowH), () =>
            {
                Visible = false;
                Player.Frontend.HandleFrontendAction(new("menu", "SaveGameButton", "save-menu"));
            }, interactive: interactive);
            Canvas.SidebarAction("Load game", Canvas.R(10, Row(next++), SidebarWidth - 20, rowH), () =>
            {
                Visible = false;
                Player.Frontend.HandleFrontendAction(new("menu", "LoadGameButton", "load-menu"));
            }, interactive: interactive);
        }

        Canvas.SidebarAction("Replays", Canvas.R(10, Row(next++), SidebarWidth - 20, rowH), () =>
        {
            Visible = false;
            Player.OpenReplays?.Invoke();
        }, interactive: interactive);

        if (host) next = DrawServerActions(next, Row, rowH, interactive);

        // A multiplayer game's world is the server's: no new game from it.
        if (local)
        {
            Canvas.SidebarAction("New game", Canvas.R(10, Row(next++), SidebarWidth - 20, rowH), () =>
            {
                Visible = false;
                Player.Frontend.HandleFrontendAction(new("menu", "NewGameButton", "new-game"));
            }, interactive: interactive);
        }

        if (restart)
        {
            Canvas.SidebarAction("Restart", Canvas.R(10, Row(next++), SidebarWidth - 20, rowH), () =>
            {
                Visible = false;
                Player.Frontend.HandleFrontendAction(new("menu", "RestartButton", "restart"));
            }, danger: true, interactive: interactive);
        }

        DrawExitActions(Row(next), step, rowH, interactive);
    }

    /// <summary>
    /// Server controls offered from the in-game settings sidebar.
    /// </summary>
    int DrawServerActions(int next, Func<int, float> row, float rowH, bool interactive)
    {
        UiRect At(int index) => Canvas.R(10, row(index), SidebarWidth - 20, rowH);

        Canvas.SidebarAction(Player.HostMenu.MenuCaption, At(next++), () =>
        {
            Visible = false;
            Player.HostMenu.OpenForRole();
        }, interactive: interactive);

        Canvas.SidebarAction("Unstuck", At(next++), () =>
        {
            Visible = false;
            Player.Frontend.HandleFrontendAction(new("menu", Multiplayer.MultiplayerLayouts.UnstuckButton, "unstuck"));
        }, interactive: interactive);

        if (!Player.Tickets.Offered) return next;

        Canvas.SidebarAction(Player.Help.Caption, At(next++), () =>
        {
            Visible = false;
            Player.Help.Open();
        }, interactive: interactive);

        return next;
    }

    /// <summary>
    /// The two ways to leave the current game, each with a confirmation.
    /// </summary>
    void DrawExitActions(float y, float step, float rowH, bool interactive)
    {
        Canvas.SidebarAction("Main menu", Canvas.R(10, y, SidebarWidth - 20, rowH), () =>
        {
            ConfirmTitle = "Return to main menu?";
            Confirmation = Player.HostsServer
                ? "The server saves the game and stops, and the other players are disconnected."
                : Player.CharactersStayOnLeave
                ? "Your characters are in combat, near enemies or held captive and will stay in the world if you leave now. Leave anyway?"
                : Player.Viewer.Exists && Player.Viewer.SeatId == 0 ? "Unsaved progress will be lost." : "";
            PendingAction = () =>
            {
                Visible = false;
                Player.RaiseScreenAction(new("menu", "MainMenuButton", "main-menu"));
                return "";
            };
            ActiveChoice = null;
            Focus = -1;
        }, interactive: interactive);
        Canvas.SidebarAction("Exit game", Canvas.R(10, y + step, SidebarWidth - 20, rowH), () =>
        {
            ConfirmTitle = "Exit game";
            Confirmation = Player.HostsServer
                ? "Are you sure you want to exit? The server saves the game and stops, and the other players are disconnected."
                : Player.CharactersStayOnLeave
                ? "Your characters are in combat, near enemies or held captive and will stay in the world if you exit now. Exit anyway?"
                : Player.Viewer.Exists && Player.Viewer.SeatId == 0
                ? "Are you sure you want to exit? Unsaved progress will be lost."
                : "Are you sure you want to exit?";
            PendingAction = () =>
            {
                Visible = false;
                Player.RaiseScreenAction(new("menu", "ExitGameButton", "exit"));
                return "";
            };
            ActiveChoice = null;
            Focus = -1;
        }, danger: true, interactive: interactive);
    }

    /// <summary>
    /// Graphics section names that currently have at least one modified look setting (for the brass tab indicator dot).
    /// </summary>
    HashSet<string> ChangedGraphicsSections()
    {
        var sections = new HashSet<string>();
        foreach (string key in LookPresets.LookChanges())
        {
            string section = key.StartsWith(SwitchKeyPrefix, StringComparison.Ordinal)
                ? ToggleSection(key[SwitchKeyPrefix.Length..])
                : Section(key);
            if (GraphicsPages.Contains(section)) sections.Add(section);
        }

        return sections;
    }

    /// <summary>
    /// Short display labels for the Graphics underline tab strip (matching <see cref="GraphicsPages"/>).
    /// </summary>
    static readonly string[] GraphicsTabLabels =
        ["Lighting", "Water", "Terrain", "Vegetation", "Objects", "Characters", "Sky", "Colour", "Post FX", "Interface"];

    /// <summary>
    /// The page's title, the Graphics page's look bar and underline tabs, its entries (or the mods, or the search's results) and the scroll bar.
    /// </summary>
    void DrawPage()
    {
        float cw = ContentWidth;
        var titleR = Canvas.C(0, TitleTop, cw, TitleHeight);
        Canvas.Surface(titleR, "paper");

        Canvas.Text(Search.Active ? "Search results" : Pages[Page], Canvas.C(SettingsCanvas.CardPadX, TitleTop, cw - 200, TitleHeight), 15.5f,
            PaperInk.On(Player));
        DrawFoldButtons();
        DrawControlsResetButton();
        float top = PageContentTop;

        if (Page == GraphicsPageIndex && !Search.Active)
        {
            bool faithfulLook = LookPresets.FaithfulLook;
            int[] visibleTabs = VisibleGraphicsTabs(faithfulLook);
            if (!visibleTabs.Contains(GraphicsPage)) GraphicsPage = visibleTabs[0];

            var changedSections = ChangedGraphicsSections();
            float afterLook = LookBar.DrawLookBar();
            float tabY = afterLook + 5;
            const float tabHeight = 22;
            bool twoRows = cw < 680 && visibleTabs.Length > 5;
            int rows = twoRows ? 2 : 1;
            int firstRowCount = twoRows ? (visibleTabs.Length + 1) / 2 : visibleTabs.Length;

            for (int r = 0; r < rows; r++)
            {
                int start = r == 0 ? 0 : firstRowCount;
                int count = r == 0 ? firstRowCount : visibleTabs.Length - firstRowCount;
                float rowY = tabY + r * tabHeight;
                float tabWidth = cw / count;
                Canvas.Rect(Canvas.C(0, rowY + tabHeight - 1, cw, 1), SettingsCanvas.MainInk with { W = 0.14f });
                for (int i = 0; i < count; i++)
                {
                    int tabIndex = visibleTabs[start + i];
                    var bounds = Canvas.C(i * tabWidth, rowY, tabWidth, tabHeight);
                    Canvas.UnderlineTab(Loc.TrIn("people", GraphicsTabLabels[tabIndex]), bounds, () =>
                    {
                        GraphicsPage = tabIndex;
                        ScrollOffset = ScrollTarget = 0;
                        Motion.ContentProgress = 0;
                        Focus = -1;
                    }, GraphicsPage == tabIndex, changedSections.Contains(GraphicsPages[tabIndex]));
                }
            }

            top = tabY + rows * tabHeight + 6;
        }

        if (Page == ControlsPageIndex && !Search.Active) top = KeybindOverview.DrawTabs(top);

        Viewport = Canvas.C(0, top, cw, ViewportBottom - top);
        if (Page == ModsPageIndex && !Search.Active) ModsPage.DrawMods();
        else if (Page == ControlsPageIndex && KeybindOverview.Open && !Search.Active) KeybindOverview.Draw(top);
        else Canvas.DrawEntries(top);

        Motion.AnimationScope = "chrome";

        if (MaxScroll > 0) DrawScrollbar(ScrollTrack(), MaxScroll, ScrollOffset);
    }

    /// <summary>
    /// Draws the unified expanding vertical scrollbar for the page or a drop-down (widens and brightens on hover/drag to match
    /// <see cref="Ui.Kit.KitCanvas.Scrollbar"/>).
    /// </summary>
    internal void DrawScrollbar(UiRect baseTrack, float max, float offset, bool choice = false)
    {
        bool active = choice == (ActiveChoice is not null) && !ResetPending && PendingAction is null && !PresetNaming.Open && Rebinding is null;
        bool dragging = active && _thumbGrab is not null;
        bool hovered = dragging || (active && ScrollbarZone(baseTrack).Contains(Pointer.X, Pointer.Y));

        float hover = Motion.Hover(choice ? "choice-scrollbar-hover" : "scrollbar-hover", hovered);
        float drag = Motion.Hover(choice ? "choice-scrollbar-drag" : "scrollbar-drag", dragging);
        float expand = MathF.Max(hover * 0.55f, drag);
        float width = (3.5f + 4.5f * expand) * Scale;
        float rightEdge = baseTrack.X + baseTrack.Width + 2f * Scale;
        var track = new UiRect(rightEdge - width, baseTrack.Y, width, baseTrack.Height);

        var thumb = ScrollThumb(track, max, offset);

        var trackCol = SettingsCanvas.MainInk with { W = 0.08f + 0.12f * expand };
        var restThumb = SettingsCanvas.LightInk with { W = 0.54f };
        var hoverThumb = SettingsCanvas.LightInk with { W = 0.86f };
        var dragThumb = SettingsCanvas.Brass with { W = 0.96f };
        var thumbCol = Vector4.Lerp(Vector4.Lerp(restThumb, hoverThumb, expand), dragThumb, drag);

        Canvas.Rect(track, trackCol);
        Canvas.Rect(thumb, thumbCol);
    }

    /// <summary>
    /// Collapse all and Expand all over the search's results, and on the Display page and a Graphics tab while it has features to fold (the Mods
    /// page draws its own).
    /// </summary>
    void DrawFoldButtons()
    {
        if (Search.Active)
        {
            if (Search.Results().Any(r => r.Open is not null)) Canvas.FoldButtons(() => Search.FoldAll(false), () => Search.FoldAll(true));
            return;
        }

        if (Page is not (0 or GraphicsPageIndex)) return;

        var rows = FoldedRows();
        if (!rows.Any(r => r.Open is not null)) return;

        Canvas.FoldButtons(() =>
        {
            Grouping.FoldAll(rows, false);
            ScrollOffset = ScrollTarget = 0;
        }, () => Grouping.FoldAll(rows, true));
    }

    /// <summary>
    /// Reset controls button on the right end of the Controls page title strip while not searching.
    /// </summary>
    void DrawControlsResetButton()
    {
        if (Search.Active || Page != ControlsPageIndex) return;

        Canvas.TitleButton("Reset controls", () =>
        {
            ResetPending = false;
            ActiveChoice = null;
            Rebinding = null;
            Focus = -1;
            ConfirmTitle = "Reset controls?";
            Confirmation = "Restore all camera settings, mouse options and key bindings to their defaults?";
            PendingAction = ResetControls;
        });
    }

    /// <summary>
    /// The page's scroll bar, seated cleanly inside the right outer margin, pixels.
    /// </summary>
    UiRect ScrollTrack() => new(Viewport.X + Viewport.Width + 5 * Scale, Viewport.Y, 4 * Scale, Viewport.Height);

    /// <summary>
    /// The wider mouse-hit area around a scrollbar's thin resting track.
    /// </summary>
    UiRect ScrollbarZone(UiRect track) => new(track.X - 8 * Scale, track.Y, track.Width + 16 * Scale, track.Height);

    /// <summary>
    /// The scroll bar's thumb: as tall as the visible share of the content (24 at least), placed by the scroll.
    /// </summary>
    UiRect ScrollThumb(UiRect track, float max, float offset)
    {
        float thumb = Math.Min(track.Height, Math.Max(24 * Scale, track.Height * track.Height / (track.Height + max)));
        float y = max > 0 ? track.Y + (track.Height - thumb) * Math.Clamp(offset / max, 0, 1) : track.Y;
        return track with { Y = y, Height = thumb };
    }

    /// <summary>
    /// The footer: Restore defaults, the centered notice or single-row version + mods summary, and Resume / Save.
    /// </summary>
    void DrawFooter()
    {
        float w = WindowWidth, fy = FooterTop;
        bool narrow = w < 700;
        float pad = narrow ? 12 : OuterMargin;
        float resetW = Math.Max(narrow ? 148 : 168, MathF.Ceiling(Canvas.TextWidth(Loc.Tr("Restore defaults").ToUpperInvariant(), 13)) + 26);
        string saveLabel = Player.TitleOpen ? "Save" : "Resume";
        float saveW = Math.Max(narrow ? 96 : 116, MathF.Ceiling(Canvas.TextWidth(Loc.Tr(saveLabel).ToUpperInvariant(), 14)) + 26);

        if (!Canvas.Meitou) Canvas.Rect(Canvas.R(pad, fy + 3, w - pad * 2, 1), SettingsCanvas.MainInk with { W = 0.12f });
        Canvas.Button("Restore defaults", Canvas.R(pad, fy + 7, resetW, 24), () =>
        {
            ResetPending = true;
            ActiveChoice = null;
            Focus = -1;
        }, uppercase: true);

        float midX = pad + resetW + 8;
        float midW = Math.Max(60, w - pad * 2 - resetW - saveW - 16);
        var mid = Canvas.R(midX, fy + 7, midW, 24);
        if (Notice.Length > 0)
        {
            Canvas.Text(Notice, mid, 12.5f, SettingsCanvas.Brass, "Center");
        }
        else
        {
            string version = $"{BuildVersion.Tag} {BuildVersion.Commit}";
            if (ModsPage.FooterSummary is { } mods)
            {
                bool over = mid.Contains(Pointer.X, Pointer.Y);
                var ink = over ? SettingsCanvas.LightInk : ModsPage.HasProblems ? SettingsCanvas.Brass : SettingsCanvas.MutedInk;
                Canvas.Text($"{version}  |  {mods}", mid, 12.5f, ink, "Center", translate: false);
                Hits.Add(new(mid, () => Navigate(ModsPageIndex), Label: "Mods"));
            }
            else
            {
                Canvas.Text(version, mid, 12.5f, SettingsCanvas.MutedInk, "Center", translate: false);
            }
        }

        Canvas.Button(saveLabel, Canvas.R(w - pad - saveW, fy + 6, saveW, 26), () => Visible = false, primary: true,
            uppercase: true);
    }

    #endregion

    #region Dialogs

    /// <summary>
    /// The confirmed action waiting for its dialog; it returns the notice. Null when none.
    /// </summary>
    internal Func<string>? PendingAction;
    /// <summary>
    /// The confirmation dialog's question and title.
    /// </summary>
    internal string Confirmation = "", ConfirmTitle = "";

    /// <summary>
    /// What opens over the page: the open choice's list, the preset naming box, the rebinding prompt and the confirmations.
    /// </summary>
    void DrawDialogs()
    {
        if (ActiveChoice is { } choice) Canvas.DrawChoice(choice);
        else Canvas.AnimatedChoice = null;
        if (PresetNaming.Open) PresetNaming.Draw();
        if (Rebinding is { } binding)
        {
            string prompt = Notice.Length > 0
                ? Notice
                : $"{Label(binding)}: press a key or mouse button.\nDelete clears the binding. Esc cancels.";
            Canvas.DrawMessage("Assign a control", prompt, () => Rebinding = null);
        }

        if (ResetPending || PendingAction is not null)
        {
            string title = ResetPending ? "Restore defaults?" : ConfirmTitle;
            string question = ResetPending ? "Restore all preferences, controls and the look to their defaults?" : Confirmation;
            Canvas.DrawMessage(title, question, CancelConfirmation, Confirm);
        }
    }

    /// <summary>
    /// The confirmation's cancel: drops the pending reset or action.
    /// </summary>
    void CancelConfirmation()
    {
        ResetPending = false;
        PendingAction = null;
    }

    /// <summary>
    /// The confirmation's OK: restores the defaults, or runs the pending action and shows its notice.
    /// </summary>
    void Confirm()
    {
        if (ResetPending) Reset();
        else if (PendingAction is { } action)
        {
            Notice = action();
            PendingAction = null;
        }
    }

    #endregion
}
