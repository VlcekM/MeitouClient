using System.Numerics;
using Meitou.Content;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;

namespace Meitou.Modding;

/// <summary>
/// Built-in tab of the native Meitou Overview window (<see cref="MeitouUiApi.AddOverviewTabButton"/>).
/// Values match <c>Kenshi_OverviewWindow.layout</c>'s <c>TabsMain</c> indices.
/// </summary>
public enum MeitouOverviewTab
{
    /// <summary>
    /// World Map tab (index 0).
    /// </summary>
    Map = 0,

    /// <summary>
    /// Faction relations and colours tab (index 1).
    /// </summary>
    Faction = 1,

    /// <summary>
    /// Research tech tree tab (index 2).
    /// </summary>
    Research = 2,

    /// <summary>
    /// Crafting tab (index 3).
    /// </summary>
    Crafting = 3,

    /// <summary>
    /// Squads management tab (index 4).
    /// </summary>
    Squads = 4,

    /// <summary>
    /// Dialogue log tab (index 5).
    /// </summary>
    Dialogue = 5,

    /// <summary>
    /// Squad AI settings tab (index 6).
    /// </summary>
    Ai = 6,

    /// <summary>
    /// Multiplayer Clan tab (index 7, shown when available).
    /// </summary>
    Clan = 7,

    /// <summary>
    /// Multiplayer Market tab (index 8, shown when available).
    /// </summary>
    Market = 8,
}

/// <summary>
/// Inspector target for <see cref="MeitouUiApi.AddInspectorSection"/>.
/// </summary>
public enum MeitouInspectorTarget
{
    /// <summary>
    /// Character inspector mode.
    /// </summary>
    Character,

    /// <summary>
    /// Building / world-object inspector mode.
    /// </summary>
    Building,
}

/// <summary>
/// The mouse button that clicked a widget this frame (<see cref="IMeitouCanvas.ImageButton"/>).
/// </summary>
public enum MeitouClick
{
    /// <summary>
    /// No click.
    /// </summary>
    None,

    /// <summary>
    /// A left click: the release over the widget it was pressed on.
    /// </summary>
    Left,

    /// <summary>
    /// A right click: its press.
    /// </summary>
    Right,
}

/// <summary>
/// Options for a mod-registered floating HUD dock (<see cref="MeitouUiApi.AddHudDock"/>), automatically enrolled in HUD Edit Mode.
/// </summary>
/// <param name="Title">Display label shown in HUD Edit Mode and optional card header.</param>
/// <param name="Width">Logical width in 1x HUD units.</param>
/// <param name="Height">Logical height in 1x HUD units.</param>
/// <param name="Anchor">Default viewport anchor.</param>
/// <param name="OffsetX">Default logical X offset from anchor.</param>
/// <param name="OffsetY">Default logical Y offset from anchor.</param>
/// <param name="Collapsible">Whether the dock shows a collapse toggle.</param>
public sealed record MeitouDockOptions(
    string Title,
    float Width = 240f,
    float Height = 120f,
    HudAnchor Anchor = HudAnchor.TopRight,
    float OffsetX = -16f,
    float OffsetY = 64f,
    bool Collapsible = false)
{
    /// <summary>
    /// Whether the user can resize this dock in HUD Edit Mode by dragging its edges or corners.
    /// </summary>
    public bool Resizable { get; init; }

    /// <summary>
    /// Minimum logical width when <see cref="Resizable"/> is true.
    /// </summary>
    public float MinWidth { get; init; } = 120f;

    /// <summary>
    /// Maximum logical width when <see cref="Resizable"/> is true.
    /// </summary>
    public float MaxWidth { get; init; } = 1200f;

    /// <summary>
    /// Minimum logical height when <see cref="Resizable"/> is true.
    /// </summary>
    public float MinHeight { get; init; } = 72f;

    /// <summary>
    /// Maximum logical height when <see cref="Resizable"/> is true.
    /// </summary>
    public float MaxHeight { get; init; } = 520f;

    /// <summary>
    /// Asked every frame whether the dock is bare (null: never): no plate behind it, and only the interactive widgets drawn in it take the pointer,
    /// everywhere else clicks, drags and the wheel go to the world.
    /// </summary>
    public Func<bool>? Bare { get; init; }

    /// <summary>
    /// Asked every frame for the dock's size in logical 1x HUD units, in place of <see cref="Width"/>, <see cref="Height"/> and
    /// <see cref="Resizable"/>; the dock stays at its anchor and grows away from it. Null (or a size not above 0): nothing to show, so the dock draws
    /// nothing and takes no pointer. HUD Edit Mode shows a placeholder of <see cref="Placeholder"/>'s size then.
    /// </summary>
    public Func<MeitouHudContext, Vector2?>? Measure { get; init; }

    /// <summary>
    /// The size of the placeholder (see <see cref="Measure"/>) now, for a dock whose shape an option of the player's changes; null:
    /// <see cref="Width"/> x <see cref="Height"/>.
    /// </summary>
    public Func<Vector2>? Placeholder { get; init; }

    /// <summary>
    /// Optional customization controls shown near this dock while HUD Edit Mode is active.
    /// </summary>
    public IReadOnlyList<MeitouDockOption>? EditOptions { get; init; }
}

/// <summary>
/// Modular per-dock customization option rendered as an interactive toggle or cycle button (with hover tooltip)
/// near its dock during HUD Edit Mode. Used by both built-in docks and mod-registered HUD widgets.
/// </summary>
public sealed class MeitouDockOption
{
    /// <summary>
    /// Stable option identifier within its dock.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Hover tooltip describing what this option changes.
    /// </summary>
    public string Tooltip { get; }

    /// <summary>
    /// Returns the short display caption shown on the option button.
    /// </summary>
    public Func<string> GetDisplay { get; }

    /// <summary>
    /// Optional predicate returning whether the option should render in its highlighted active state.
    /// </summary>
    public Func<bool>? IsActive { get; }

    /// <summary>
    /// Optional predicate controlling whether this option is currently shown in HUD Edit Mode.
    /// </summary>
    public Func<bool>? IsVisible { get; }

    /// <summary>
    /// Callback invoked when the user clicks the option button to toggle or cycle the setting.
    /// </summary>
    public Action OnClick { get; }

    /// <summary>
    /// Creates a custom dock option.
    /// </summary>
    public MeitouDockOption(string id, string tooltip, Func<string> getDisplay, Action onClick,
        Func<bool>? isActive = null, Func<bool>? isVisible = null)
    {
        Id = id;
        Tooltip = tooltip;
        GetDisplay = getDisplay;
        OnClick = onClick;
        IsActive = isActive;
        IsVisible = isVisible;
    }

    /// <summary>
    /// Creates a boolean toggle option shown near its dock in HUD Edit Mode.
    /// </summary>
    public static MeitouDockOption Toggle(string id, string label, string tooltip, Func<bool> get, Action<bool> set,
        string? onLabel = null, string? offLabel = null, Func<bool>? isVisible = null) =>
        new(
            id,
            tooltip,
            () => get() ? (onLabel ?? label) : (offLabel ?? label),
            () => set(!get()),
            get,
            isVisible);

    /// <summary>
    /// Creates a multi-value cycling option shown near its dock in HUD Edit Mode.
    /// </summary>
    public static MeitouDockOption Cycle(string id, string tooltip, Func<string> getDisplay, Action cycle,
        Func<bool>? isActive = null, Func<bool>? isVisible = null) =>
        new(id, tooltip, getDisplay, cycle, isActive, isVisible);
}

/// <summary>
/// Options for a standalone floating Meitou mod window (<see cref="MeitouUiApi.AddPanel"/>).
/// </summary>
/// <param name="Title">Window title drawn in the parchment header.</param>
/// <param name="Width">Logical width.</param>
/// <param name="Height">Logical height.</param>
/// <param name="Draggable">Whether the user can drag the window by its header.</param>
/// <param name="Closable">Whether the window shows a close button and closes on Escape.</param>
/// <param name="HoldPause">Whether the simulation is paused while this panel is open (not in a multiplayer client).</param>
public sealed record MeitouPanelOptions(
    string Title,
    float Width = 420f,
    float Height = 320f,
    bool Draggable = true,
    bool Closable = true,
    bool HoldPause = false);

/// <summary>
/// Read-only HUD frame context passed to Meitou UI mod callbacks (mutations enqueue <see cref="SimCommand"/>s via <see cref="Enqueue"/>).
/// </summary>
/// <param name="Snapshot">Current immutable world snapshot.</param>
/// <param name="Lead">Currently inspected or lead selected character (null if none).</param>
/// <param name="SelectedBuildingKey">Currently inspected building instance key (null if none).</param>
/// <param name="ViewportWidth">Framebuffer width in pixels.</param>
/// <param name="ViewportHeight">Framebuffer height in pixels.</param>
/// <param name="Scale">Current HUD scale factor.</param>
/// <param name="Enqueue">Queues a <see cref="SimCommand"/> into the simulation.</param>
public sealed record MeitouHudContext(
    WorldSnapshot Snapshot,
    CharacterSnapshot? Lead,
    string? SelectedBuildingKey,
    int ViewportWidth,
    int ViewportHeight,
    float Scale,
    Action<SimCommand> Enqueue);

/// <summary>
/// Public MyGUI-free Meitou UI kit canvas exposed to code mods for drawing native GPU plates, buttons, meters, stat rows, and tooltips.
/// </summary>
public interface IMeitouCanvas
{
    /// <summary>
    /// Pixels per logical unit here, the dock's own scale included: rectangles and positions are framebuffer pixels, text sizes, radii and border
    /// widths logical units.
    /// </summary>
    float Scale { get; }

    /// <summary>
    /// Current active theme tokens.
    /// </summary>
    UiTokens Tokens { get; }

    /// <summary>
    /// Draws a floating rust plate (<c>.m-plate</c>).
    /// </summary>
    void Plate(UiRect rect, float radius = -1f);

    /// <summary>
    /// Draws a worn parchment card (<c>.m-paper</c>).
    /// </summary>
    void PaperCard(UiRect rect, float radius = -1f);

    /// <summary>
    /// Draws a recessed well (<c>.m-well</c>).
    /// </summary>
    void Well(UiRect rect, float radius = -1f);

    /// <summary>
    /// Draws a 1px horizontal divider rule.
    /// </summary>
    void Rule(float x, float y, float width, bool soft = false);

    /// <summary>
    /// Draws single-line text.
    /// </summary>
    float Text(string text, float x, float y, float size = 12f, Vector4? colour = null, bool uppercase = false);

    /// <summary>
    /// Draws a left-label / right-value key-value row.
    /// </summary>
    void KeyValue(UiRect rect, string label, string value, Vector4? valueColour = null, float size = 12f, string? tooltip = null);

    /// <summary>
    /// Draws a two-lane stat row with optional delta column and 2px XP hairline.
    /// </summary>
    void StatRow(UiRect rect, string label, string baseValue, string? delta = null, bool deltaGood = true, float xpFraction = 0f, string? tooltip = null);

    /// <summary>
    /// Draws a forged 9-slice button; returns <see langword="true"/> when clicked.
    /// </summary>
    bool Button(string id, UiRect rect, string label, bool selected = false, bool danger = false, bool disabled = false, string? tooltip = null);

    /// <summary>
    /// Draws a primary worn-paper button; returns <see langword="true"/> when clicked.
    /// </summary>
    bool PaperButton(string id, UiRect rect, string label, bool disabled = false, string? tooltip = null);

    /// <summary>
    /// Draws a stance toggle with glowing status pip; returns <see langword="true"/> when toggled.
    /// </summary>
    bool StanceToggle(string id, UiRect rect, string label, bool isOn, bool disabled = false, string? tooltip = null);

    /// <summary>
    /// Draws a Kenshi tickbox; returns <see langword="true"/> when clicked.
    /// </summary>
    bool Tick(string id, UiRect rect, bool isChecked, string? tooltip = null);

    /// <summary>
    /// Draws a horizontal forged slider; returns the updated value.
    /// </summary>
    float Slider(string id, UiRect rect, float value, float min, float max, string? tooltip = null);

    /// <summary>
    /// Draws a Kenshi progress meter (<c>0..1</c>).
    /// </summary>
    void ProgressBar(string id, UiRect rect, float fraction);

    /// <summary>
    /// Draws a multi-layer Kenshi medical bar.
    /// </summary>
    void MedicalBar(string id, UiRect trackRect, UiRect valueRect, in MedicalBarSpec spec, bool cleanStyle = true);

    /// <summary>
    /// Pushes a scissor clip for a scrollable well and returns the current vertical scroll offset.
    /// </summary>
    float BeginScrollWell(string id, UiRect rect, float contentHeight);

    /// <summary>
    /// Ends the active <see cref="BeginScrollWell"/> clip.
    /// </summary>
    void EndScrollWell();

    /// <summary>
    /// Sets a hover tooltip when the pointer is inside <paramref name="rect"/>.
    /// </summary>
    void Tooltip(UiRect rect, string text);

    // The members below have default bodies, so a mod's own implementation of the interface built before them still loads.

    /// <summary>
    /// Draws a rectangle of <paramref name="colour"/> (RGBA, <c>0..1</c>) with rounded corners and an inner border.
    /// </summary>
    void Fill(UiRect rect, Vector4 colour, float radius = 0f, Vector4? border = null, float borderWidth = 1f) { }

    /// <summary>
    /// Draws a meter filled with <paramref name="colour"/> to <paramref name="fraction"/> (<c>0..1</c>, moving smoothly) in the look of the HUD's clean
    /// bars; <paramref name="back"/> is its track (null: the clean bars').
    /// </summary>
    void Bar(string id, UiRect rect, float fraction, Vector4 colour, Vector4? back = null, float radius = -1f) { }

    /// <summary>
    /// Draws the PNG <paramref name="file"/> of the mod (a path relative to its folder, never outside it), stretched to <paramref name="rect"/>, its
    /// colours times <paramref name="tint"/>. A file that cannot be shown is logged once and draws nothing.
    /// </summary>
    void Image(string file, UiRect rect, Vector4? tint = null) { }

    /// <summary>
    /// Draws an <see cref="Image"/> as a button with no plate: a dark rounded backing shows behind it under the pointer, and a disabled one is
    /// dimmed. Answers the click of this frame; presses on it, also disabled, never reach the world.
    /// </summary>
    MeitouClick ImageButton(string id, UiRect rect, string file, bool disabled = false, Vector4? tint = null, string? tooltip = null) =>
        MeitouClick.None;

    /// <summary>
    /// The width in pixels <see cref="Text"/> draws <paramref name="text"/> with.
    /// </summary>
    float MeasureText(string text, float size = 12f, bool uppercase = false) => 0f;

    /// <summary>
    /// <paramref name="text"/> cut to <paramref name="width"/> pixels with an ellipsis, as <see cref="Text"/> draws it (upper case with
    /// <paramref name="uppercase"/>).
    /// </summary>
    string FitText(string text, float width, float size = 12f, bool uppercase = false) => text;
}

/// <summary>
/// First-class MyGUI-free Meitou UI modding API exposed via <see cref="ModContext.MeitouUi"/>.
/// Every callback is fault-isolated per mod via <see cref="CodeModFaults"/> so a throwing mod disables only its own seam.
/// </summary>
public sealed class MeitouUiApi
{
    /// <summary>
    /// Owning mod ID for fault isolation and dock namespacing (<c>&lt;modId&gt;:&lt;dockId&gt;</c>).
    /// </summary>
    readonly string _modId;

    /// <summary>
    /// The interface the mods share, for <see cref="Active"/> and <see cref="IsHudDockShown"/>.
    /// </summary>
    readonly ModInterfaceHub _hub;

    /// <summary>
    /// Backing registry storing pending registrations until committed to <see cref="ModHudHost"/>.
    /// </summary>
    internal readonly List<Action<ModHudHost>> Pending = [];

    /// <summary>
    /// Creates a mod-scoped Meitou UI API surface for <paramref name="modId"/>, whose images lie in <paramref name="folder"/>.
    /// </summary>
    internal MeitouUiApi(string modId, string folder, ModInterfaceHub hub)
    {
        _modId = modId;
        _hub = hub;
        Pending.Add(h => h.SetImageFolder(modId, folder));
    }

    /// <summary>
    /// Whether the Meitou UI is the interface style in use now: false in the Faithful one, before the interface is made, without one, and off the
    /// host's thread.
    /// </summary>
    public bool Active => _hub.HostIfAny(_modId)?.MeitouUiActive ?? false;

    /// <summary>
    /// Whether this mod's HUD dock <paramref name="id"/> is part of the HUD now: the Meitou UI is <see cref="Active"/>, and the dock is registered,
    /// not hidden by the player in HUD Edit Mode and not switched off by a fault. True also while its <see cref="MeitouDockOptions.Measure"/> has
    /// nothing to show, and while a menu, a window or build mode covers or replaces the HUD.
    /// </summary>
    public bool IsHudDockShown(string id) => _hub.HostIfAny(_modId)?.IsHudDockShown(ModHudHost.DockId(_modId, id)) ?? false;

    /// <summary>
    /// Registers a custom floating HUD dock automatically enrolled in user HUD Edit Mode.
    /// </summary>
    public void AddHudDock(string id, MeitouDockOptions options, Action<MeitouHudContext, IMeitouCanvas> draw) =>
        AddHudDock(id, options, (ctx, canvas, _) => draw(ctx, canvas));

    /// <summary>
    /// Registers a custom floating HUD dock automatically enrolled in user HUD Edit Mode, whose <paramref name="draw"/> also gets the dock's
    /// rectangle, in the framebuffer pixels the canvas takes.
    /// </summary>
    public void AddHudDock(string id, MeitouDockOptions options, Action<MeitouHudContext, IMeitouCanvas, UiRect> draw) =>
        Pending.Add(h => h.RegisterDock(_modId, id, options, draw));

    /// <summary>
    /// Attaches a modular customization option (toggle or cycle control with tooltip) to a HUD dock in HUD Edit Mode.
    /// Pass your own dock ID (auto-namespaced to this mod) or a built-in dock ID such as <c>left-inspector</c> or <c>squad</c>.
    /// </summary>
    public void AddHudDockOption(string dockId, MeitouDockOption option) =>
        Pending.Add(h => h.RegisterDockOption(_modId, dockId, option));

    /// <summary>
    /// Registers a custom expandable drawer on the Left Inspector.
    /// </summary>
    public void AddInspectorDrawer(string id, string buttonCaption, Action<MeitouHudContext, IMeitouCanvas, UiRect> draw) =>
        Pending.Add(h => h.RegisterInspectorDrawer(_modId, id, buttonCaption, draw));

    /// <summary>
    /// Registers an inline section inside the Character or Building inspector.
    /// </summary>
    public void AddInspectorSection(MeitouInspectorTarget target, int order, Action<MeitouHudContext, IMeitouCanvas, UiRect> draw) =>
        Pending.Add(h => h.RegisterInspectorSection(_modId, target, order, draw));

    /// <summary>
    /// Registers a compact status/button pill in the Command Dock utility strip.
    /// </summary>
    public void AddUtilityPill(string id, int order, Action<MeitouHudContext, IMeitouCanvas, UiRect> draw) =>
        Pending.Add(h => h.RegisterUtilityPill(_modId, id, order, draw));

    /// <summary>
    /// Registers an extra navigation button in Command Dock Column 1.
    /// </summary>
    public void AddNavButton(string id, string label, Func<MeitouHudContext, bool> isActive, Action<MeitouHudContext> onClick, string? tooltip = null) =>
        Pending.Add(h => h.RegisterNavButton(_modId, id, label, isActive, onClick, tooltip));

    /// <summary>
    /// Registers an extra stance toggle in Command Dock Column 2.
    /// </summary>
    public void AddStanceToggle(string id, string label, Func<MeitouHudContext, bool> isOn, Action<MeitouHudContext> onToggle, string? tooltip = null) =>
        Pending.Add(h => h.RegisterStanceToggle(_modId, id, label, isOn, onToggle, tooltip));

    /// <summary>
    /// Registers an extra field action button in Command Dock Column 3.
    /// </summary>
    public void AddFieldAction(string id, string label, Func<MeitouHudContext, bool> isActive, Action<MeitouHudContext> onClick, string? tooltip = null) =>
        Pending.Add(h => h.RegisterFieldAction(_modId, id, label, isActive, onClick, tooltip));

    /// <summary>
    /// Registers a toolbar button shown at the top of the named Overview tab (<see cref="MeitouOverviewTab"/>) in Meitou UI.
    /// Multiple mods' buttons stack left to right sorted by <paramref name="order"/>; the toolbar strip is omitted when no visible
    /// button is registered for the active tab.
    /// </summary>
    public void AddOverviewTabButton(MeitouOverviewTab tab, string id, string label,
        Func<MeitouHudContext, bool>? isActive, Action<MeitouHudContext> onClick,
        string? tooltip = null, int order = 0, Func<MeitouHudContext, bool>? isVisible = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(onClick);
        Pending.Add(h => h.RegisterOverviewTabButton(_modId, tab, id, label, isActive, onClick, tooltip, order, isVisible));
    }

    /// <summary>
    /// Registers a custom overlay drawn over each squad portrait tile.
    /// </summary>
    public void AddPortraitOverlay(Action<MeitouHudContext, CharacterSnapshot, IMeitouCanvas, UiRect> draw) =>
        Pending.Add(h => h.RegisterPortraitOverlay(_modId, draw));

    /// <summary>
    /// Registers a custom badge drawn over each squad tab.
    /// </summary>
    public void AddSquadTabBadge(Action<MeitouHudContext, SquadView, IMeitouCanvas, UiRect> draw) =>
        Pending.Add(h => h.RegisterSquadTabBadge(_modId, draw));

    /// <summary>
    /// Registers a standalone draggable, Esc-closable floating Meitou window operable via <see cref="ModInterface.OpenWindow"/>.
    /// </summary>
    public void AddPanel(string id, MeitouPanelOptions options, Action<MeitouHudContext, IMeitouCanvas, UiRect> draw) =>
        Pending.Add(h => h.RegisterPanel(_modId, id, options, draw));

    /// <summary>
    /// Registers a custom Meitou UI theme entry selectable in Settings -> Interface.
    /// </summary>
    public void AddTheme(UiThemeEntry theme) => Pending.Add(h => h.RegisterTheme(theme));

    /// <summary>
    /// Registers a custom Meitou UI theme from a <c>ui-theme.json</c> string.
    /// </summary>
    public void AddThemeJson(string json)
    {
        if (UiThemeCatalog.ParseJson(json, _modId) is { } entry)
            Pending.Add(h => h.RegisterTheme(entry));
    }
}

/// <summary>
/// Adapter implementing <see cref="IMeitouCanvas"/> over <see cref="KitCanvas"/> with mod-scoped widget IDs and the mods' <paramref name="images"/>.
/// </summary>
internal sealed class ModKitCanvasAdapter(KitCanvas canvas, ModImages images) : IMeitouCanvas
{
    /// <summary>
    /// The mod whose callback draws now, whose folder its images come from.
    /// </summary>
    string _modId = "";

    /// <summary>
    /// Scope hash for the currently executing mod callback.
    /// </summary>
    uint _scope;

    /// <summary>
    /// Whether each interactive widget drawn registers its rectangle as a HUD hit area, so the pointer's presses reach it: set while a seam
    /// draws outside every dock's own hit area (the utility pills, above the Command Dock, and a <see cref="MeitouDockOptions.Bare"/> dock), where
    /// a press would otherwise go to the world.
    /// </summary>
    public bool RegistersHitAreas { get; set; }

    /// <summary>
    /// Starts a callback of mod <paramref name="modId"/> whose widget ids are kept apart by <paramref name="scope"/>.
    /// </summary>
    public void Enter(string modId, uint scope) => (_modId, _scope) = (modId, scope);

    /// <inheritdoc />
    public float Scale => canvas.Scale;

    /// <inheritdoc />
    public UiTokens Tokens => canvas.Tokens;

    /// <inheritdoc />
    public void Plate(UiRect rect, float radius = -1f) => canvas.Plate(rect, radius);

    /// <inheritdoc />
    public void PaperCard(UiRect rect, float radius = -1f) => canvas.PaperCard(rect, radius);

    /// <inheritdoc />
    public void Well(UiRect rect, float radius = -1f) => canvas.Well(rect, radius);

    /// <inheritdoc />
    public void Rule(float x, float y, float width, bool soft = false) => canvas.Rule(x, y, width, soft);

    /// <inheritdoc />
    public float Text(string text, float x, float y, float size = 12f, Vector4? colour = null, bool uppercase = false) =>
        canvas.Renderer.DrawText(text, x, y, size * canvas.Scale, colour ?? canvas.Tokens.Main, LetterSpacing(uppercase), uppercase);

    /// <inheritdoc />
    public float MeasureText(string text, float size = 12f, bool uppercase = false) =>
        canvas.Renderer.MeasureText(text, size * canvas.Scale, LetterSpacing(uppercase), uppercase);

    /// <inheritdoc />
    public string FitText(string text, float width, float size = 12f, bool uppercase = false) =>
        canvas.Renderer.FitText(text, width, size * canvas.Scale, LetterSpacing(uppercase), uppercase);

    /// <summary>
    /// The pixels between the letters of <see cref="Text"/>.
    /// </summary>
    float LetterSpacing(bool uppercase) => uppercase ? 0.5f * canvas.Scale : 0f;

    /// <inheritdoc />
    public void Fill(UiRect rect, Vector4 colour, float radius = 0f, Vector4? border = null, float borderWidth = 1f) =>
        canvas.Renderer.Rect(rect, colour, radius * canvas.Scale, border, MathF.Max(1f, borderWidth * canvas.Scale));

    /// <inheritdoc />
    public void Image(string file, UiRect rect, Vector4? tint = null)
    {
        if (images.Find(_modId, file) is { } image) canvas.Image(image, rect, tint ?? Vector4.One);
    }

    /// <inheritdoc />
    public MeitouClick ImageButton(string id, UiRect rect, string file, bool disabled = false, Vector4? tint = null, string? tooltip = null)
    {
        TakePresses(rect);
        return canvas.ImageButton(KitMotion.Id(_scope, id), rect, images.Find(_modId, file), disabled, tint ?? Vector4.One, tooltip) switch
        {
            (true, _) => MeitouClick.Left,
            (_, true) => MeitouClick.Right,
            _ => MeitouClick.None,
        };
    }

    /// <inheritdoc />
    public void KeyValue(UiRect rect, string label, string value, Vector4? valueColour = null, float size = 12f, string? tooltip = null) =>
        canvas.KeyValueRow(rect, label, value, valueColour, size, tooltip);

    /// <inheritdoc />
    public void StatRow(UiRect rect, string label, string baseValue, string? delta = null, bool deltaGood = true, float xpFraction = 0f, string? tooltip = null) =>
        canvas.TwoLaneStatRow(rect, label, baseValue, delta, deltaGood, canvas.DeltaLane(delta, canvas.Scale), xpFraction, tooltip);

    /// <inheritdoc />
    public bool Button(string id, UiRect rect, string label, bool selected = false, bool danger = false, bool disabled = false, string? tooltip = null)
    {
        TakePresses(rect);
        return canvas.ForgedButton(KitMotion.Id(_scope, id), rect, label, selected, danger, disabled, tooltip: tooltip);
    }

    /// <inheritdoc />
    public bool PaperButton(string id, UiRect rect, string label, bool disabled = false, string? tooltip = null)
    {
        TakePresses(rect);
        return canvas.PaperButton(KitMotion.Id(_scope, id), rect, label, disabled, tooltip: tooltip);
    }

    /// <inheritdoc />
    public bool StanceToggle(string id, UiRect rect, string label, bool isOn, bool disabled = false, string? tooltip = null)
    {
        TakePresses(rect);
        return canvas.StanceToggle(KitMotion.Id(_scope, id), rect, label, isOn, disabled, tooltip);
    }

    /// <inheritdoc />
    public bool Tick(string id, UiRect rect, bool isChecked, string? tooltip = null)
    {
        TakePresses(rect);
        return canvas.TickBox(KitMotion.Id(_scope, id), rect, isChecked, tooltip);
    }

    /// <inheritdoc />
    public float Slider(string id, UiRect rect, float value, float min, float max, string? tooltip = null)
    {
        TakePresses(rect);
        return canvas.ForgedSlider(KitMotion.Id(_scope, id), rect, value, min, max, tooltip);
    }

    /// <inheritdoc />
    public void ProgressBar(string id, UiRect rect, float fraction) =>
        canvas.ProgressBar(KitMotion.Id(_scope, id), rect, fraction);

    /// <inheritdoc />
    public void Bar(string id, UiRect rect, float fraction, Vector4 colour, Vector4? back = null, float radius = -1f) =>
        canvas.ColourBar(KitMotion.Id(_scope, id), rect, fraction, colour, back, radius);

    /// <inheritdoc />
    public void MedicalBar(string id, UiRect trackRect, UiRect valueRect, in MedicalBarSpec spec, bool cleanStyle = true) =>
        canvas.MedicalBar(KitMotion.Id(_scope, id), trackRect, valueRect, spec, cleanStyle);

    /// <inheritdoc />
    public float BeginScrollWell(string id, UiRect rect, float contentHeight)
    {
        TakePresses(rect);
        canvas.Well(rect);
        float offset = canvas.Input.Scroll(KitMotion.Id(_scope, id), rect, contentHeight);
        canvas.Renderer.PushClip(rect);
        return offset;
    }

    /// <inheritdoc />
    public void EndScrollWell() => canvas.Renderer.PopClip();

    /// <inheritdoc />
    public void Tooltip(UiRect rect, string text)
    {
        if (canvas.Input.PointerIn(rect))
        {
            canvas.Input.HoveredTooltip = text;
            canvas.Input.HoveredRect = rect;
        }
    }

    /// <summary>
    /// Registers <paramref name="rect"/>, where it is visible, as a HUD hit area when <see cref="RegistersHitAreas"/> is set, before the widget in it
    /// is drawn.
    /// </summary>
    void TakePresses(UiRect rect)
    {
        if (!RegistersHitAreas) return;

        canvas.Input.RegisterHitArea(canvas.Renderer.CurrentClip is { } clip ? rect.Intersect(clip) : rect);
    }
}
