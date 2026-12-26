using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Simulation;

namespace Meitou.Modding;

/// <summary>
/// What a pick or press is for (<see cref="UiPickContext.Purpose"/>).
/// </summary>
public enum UiPickPurpose
{
    /// <summary>
    /// A right click's target (with characters selected) and the pointer over it: the object's menu or its quick action.
    /// </summary>
    Target,
    /// <summary>
    /// A left click's selection: the object's panel.
    /// </summary>
    Select,
}

/// <summary>
/// What a mod's world-object pick or ground press gets (<see cref="ModContext.AddWorldObjects"/>, <see cref="ModContext.AddWorldPress"/>): the
/// pixel and its ray into the world, what it is for, the selected characters, Shift, the snapshot shown, whether the view hides a point along the
/// ray (a closed building's walls), the tick and the command queue. Host thread.
/// </summary>
public sealed class UiPickContext(Vector2 pixel, Vector3 origin, Vector3 direction, UiPickPurpose purpose, IReadOnlyList<CharacterId> selected,
    bool shift, WorldSnapshot snapshot, Func<float, bool> obscured, long tick, Action<SimCommand> enqueue)
{
    /// <summary>
    /// The pixel.
    /// </summary>
    public Vector2 Pixel { get; } = pixel;
    /// <summary>
    /// The ray's origin (the camera).
    /// </summary>
    public Vector3 Origin { get; } = origin;
    /// <summary>
    /// The ray's direction (unit length).
    /// </summary>
    public Vector3 Direction { get; } = direction;
    /// <summary>
    /// What the pick is for.
    /// </summary>
    public UiPickPurpose Purpose { get; } = purpose;
    /// <summary>
    /// The selected characters.
    /// </summary>
    public IReadOnlyList<CharacterId> Selected { get; } = selected;
    /// <summary>
    /// Whether Shift is held (a queued order).
    /// </summary>
    public bool Shift { get; } = shift;
    /// <summary>
    /// The snapshot shown.
    /// </summary>
    public WorldSnapshot Snapshot { get; } = snapshot;
    /// <summary>
    /// The tick now, for a command's <see cref="SimCommand.Tick"/>.
    /// </summary>
    public long Tick { get; } = tick;

    /// <summary>
    /// Whether the point <paramref name="t"/> along the ray is hidden by what the view shows of the buildings (as the game's own picks test).
    /// </summary>
    public bool Obscured(float t) => obscured(t);

    /// <summary>
    /// Queues a command (with <see cref="Tick"/>).
    /// </summary>
    public void Enqueue(SimCommand command) => enqueue(command);
}

/// <summary>
/// A mod's object in the world under the pointer (<see cref="ModContext.AddWorldObjects"/>): its id (the mod's own), its name (the menu's title,
/// the panel's), where it is and how far along the ray it was met. A right click on it opens its menu, whose rows the mods add through
/// <see cref="UiRegistration.AddMenuVerbs"/> for a <see cref="UiMenuTargetKind.ModObject"/> target; a quick click does <see cref="Quick"/>
/// instead when set.
/// </summary>
public sealed record UiWorldObject(string Id, string Name, Vector3 Position, float T)
{
    /// <summary>
    /// What a quick right click does (null: it opens the menu, as a held one does).
    /// </summary>
    public Action? Quick { get; init; }
}

/// <summary>
/// A selected mod object's panel (<see cref="ModContext.AddObjectPanels"/>), shown as a selected building's: its name, its lines, its status word
/// (red when <see cref="Bad"/>) and its Condition bar.
/// </summary>
public sealed record UiObjectPanel(string Name)
{
    /// <summary>
    /// The lines under the name (label, value).
    /// </summary>
    public IReadOnlyList<(string Label, string Value)> Lines { get; init; } = [];
    /// <summary>
    /// The status word.
    /// </summary>
    public string Status { get; init; } = "";
    /// <summary>
    /// Whether the status is bad.
    /// </summary>
    public bool Bad { get; init; }
    /// <summary>
    /// The Condition bar (null: none).
    /// </summary>
    public UiConditionRow? Condition { get; init; }
}

/// <summary>
/// A bar of an object's panel: its label, its share full (0 to 1), the number shown and its tooltip.
/// </summary>
public sealed record UiConditionRow(string Label, float Share, string Value, string Tip);

/// <summary>
/// What a mod window's binding gets each time it is drawn (<see cref="ModContext.AddWindow"/>): the bindings to fill (texts, lists, positions,
/// hidden widgets), the screen's size in pixels, the interface's scale and the player's speed unit (<see cref="SpeedText"/>).
/// </summary>
public sealed record UiWindowBind(UiBindings Bindings, Vector2 ScreenSize, float UiScale, Func<float, string> Speed)
{
    /// <summary>
    /// The item slots declared at this binding (<see cref="ItemSlot"/>).
    /// </summary>
    internal List<UiItemSlot> Slots { get; } = [];

    /// <summary>
    /// The lines declared at this binding (<see cref="Line"/>).
    /// </summary>
    internal List<UiWindowLine> Lines { get; } = [];

    /// <summary>
    /// Measures a text in a font resource at a text scale, in screen pixels (null: nothing can measure yet).
    /// </summary>
    internal Func<string, string, float, Vector2>? Measure { get; init; }

    /// <summary>
    /// Reads the selected tab of a tab control of the window, by the control's name (null: the window has none).
    /// </summary>
    internal Func<string, int>? SelectedTab { get; init; }

    /// <summary>
    /// Selects a tab of a tab control of the window, by the control's name and the tab's index (null: the window has none).
    /// </summary>
    internal Action<string, int>? Select { get; init; }

    /// <summary>
    /// Forgets the row the player clicked last in a list of the window, by the list's name (null: the window has none).
    /// </summary>
    internal Action<string>? Unpick { get; init; }

    /// <summary>
    /// The font of the interface's standard text, what <see cref="TextSize"/> measures by default.
    /// </summary>
    public const string StandardFont = "Kenshi_StandardFont_Medium";

    /// <summary>
    /// Places the layout widget <paramref name="name"/> at this drawing (docs/modding.md "Mod windows"): its rectangle in layout pixels (UI
    /// scale 1) from the top-left corner of its parent widget (a window's direct child: of the window's inside), whatever the layout says. It
    /// follows the window when that is dragged and the UI scale. A widget placed before and not now goes back to the layout's place.
    /// </summary>
    public void Place(string name, float x, float y, float width, float height)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Bindings.Hidden.Remove(name);
        Bindings.LocalPositions[name] = new(x * UiScale, y * UiScale, width * UiScale, height * UiScale);
    }

    /// <summary>
    /// Leaves the layout widget <paramref name="name"/> out of this drawing, with everything under it: the spare ones of a layout that holds
    /// more rows, frames or labels than are shown now.
    /// </summary>
    public void Hide(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Bindings.Hidden.Add(name);
    }

    /// <summary>
    /// The size of <paramref name="text"/> on one line in the font resource <paramref name="font"/> at <paramref name="textScale"/> times the
    /// interface's text size, in layout pixels (UI scale 1), as a widget with that <c>FontName</c> draws it: to size a label, or to tell
    /// whether a caption fits. Zero before the interface can measure.
    /// </summary>
    public Vector2 TextSize(string text, string font = StandardFont, float textScale = 1) =>
        Measure is { } measure && UiScale > 0 ? measure(font, text ?? "", textScale) / UiScale : Vector2.Zero;

    /// <summary>
    /// The tab the player has open in the layout's TabControl <paramref name="tabControl"/> (docs/modding.md "Mod windows"): its index among
    /// the tabs shown (a hidden TabItem has none), 0 at the window's opening. What is not a widget (lines, item slots) the binding declares
    /// for the open tab only.
    /// </summary>
    public int Tab(string tabControl)
    {
        ArgumentException.ThrowIfNullOrEmpty(tabControl);

        return SelectedTab?.Invoke(tabControl) ?? 0;
    }

    /// <summary>
    /// Opens tab <paramref name="index"/> (among the tabs shown, from 0) of the layout's TabControl <paramref name="tabControl"/> from this drawing on,
    /// as a click on its button does.
    /// </summary>
    public void SelectTab(string tabControl, int index)
    {
        ArgumentException.ThrowIfNullOrEmpty(tabControl);

        Select?.Invoke(tabControl, index);
    }

    /// <summary>
    /// Shows row <paramref name="index"/> (from 0; -1: none) of the layout's list or combo box <paramref name="list"/> as the picked one at this
    /// drawing, whichever the player clicked last: for a list whose rows change, where the clicked row's number would light another row.
    /// </summary>
    public void SelectItem(string list, int index)
    {
        ArgumentException.ThrowIfNullOrEmpty(list);

        Unpick?.Invoke(list);
        Bindings.SelectedItems[list] = index;
    }

    /// <summary>
    /// Draws a straight line in the window at this drawing, over the layout's widgets and under the item slots (a leader from a place on a
    /// picture to a slot).
    /// </summary>
    public void Line(UiWindowLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        Lines.Add(line);
    }

    /// <summary>
    /// The side of the game's inventory cell in layout pixels at UI scale 1 (the loaded slot skin's, 25 in the stock game): what
    /// <see cref="UiItemSlot.Cell"/> 0 means.
    /// </summary>
    public float ItemCell { get; init; } = 25;

    /// <summary>
    /// Shows an item slot in the window at this drawing (docs/modding.md "Item slots"): a section of a mod's container, where the player puts
    /// an item in and takes it out as in the game's inventory windows. Declared again at each binding, so their number and places may change
    /// with what the window shows.
    /// </summary>
    public void ItemSlot(UiItemSlot slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        Slots.Add(slot);
    }

    /// <summary>
    /// A speed (world units a second) as the interface shows speeds, in the player's Speed unit setting.
    /// </summary>
    public string SpeedText(float unitsPerSecond) => Speed(unitsPerSecond);
}

/// <summary>
/// An item slot of a mod's window (<see cref="UiWindowBind.ItemSlot"/>): it shows the section <see cref="Section"/> of the mod container
/// <see cref="Site"/> (<see cref="Simulation.Items.IContainerSource.Sections"/>, which gives its size in cells), with its top-left corner
/// <see cref="X"/>, <see cref="Y"/> layout pixels (UI scale 1) from the top-left corner of the window, or of the layout widget
/// <see cref="Anchor"/> names. Its size is the section's in cells of <see cref="Cell"/>.
/// </summary>
public sealed record UiItemSlot(string Site, string Section, float X, float Y)
{
    /// <summary>
    /// The layout widget the slot is placed from ("" or one the layout lacks: the window).
    /// </summary>
    public string Anchor { get; init; } = "";

    /// <summary>
    /// The side of one cell in layout pixels at UI scale 1; 0: the game's inventory cell (<see cref="UiWindowBind.ItemCell"/>). The slot's
    /// item is drawn centred at this size; an item on the mouse at the game's.
    /// </summary>
    public float Cell { get; init; }

    /// <summary>
    /// A colour (RGBA, each 0 to 1) laid over the slot's cells while it is empty (a slot that must be filled); null none.
    /// </summary>
    public Vector4? Tint { get; init; }

    /// <summary>
    /// The colour (RGBA) of a frame drawn round the slot, <see cref="FrameWidth"/> wide, outside its cells, empty or not; null none.
    /// </summary>
    public Vector4? Frame { get; init; }

    /// <summary>
    /// The width of <see cref="Frame"/> in layout pixels at UI scale 1.
    /// </summary>
    public float FrameWidth { get; init; } = 2;
}

/// <summary>
/// A straight line of a mod's window (<see cref="UiWindowBind.Line"/>): from <see cref="From"/> to <see cref="To"/>, in layout pixels (UI scale
/// 1) from the top-left corner of the window, or of the layout widget <see cref="Anchor"/> names, in <see cref="Colour"/> (RGBA, each 0 to 1).
/// </summary>
public sealed record UiWindowLine(Vector2 From, Vector2 To, Vector4 Colour)
{
    /// <summary>
    /// The line's width in layout pixels at UI scale 1.
    /// </summary>
    public float Width { get; init; } = 1;

    /// <summary>
    /// The layout widget the points are measured from ("" or one the layout lacks: the window).
    /// </summary>
    public string Anchor { get; init; } = "";
}

/// <summary>
/// The mods' world-object picks, ground presses, object panels, windows and item picker categories (registered through
/// <see cref="ModContext"/>), by owner, in load order. A source that throws is logged once with its mod and dropped. Host thread.
/// </summary>
public sealed class ModObjects
{
    /// <summary>
    /// A mod's window: its layout, binding and widget actions.
    /// </summary>
    internal sealed record Window(string Owner, MyGuiLayout Layout, Action<UiWindowBind> Bind, Action<MyGuiEvent>? Action);

    /// <summary>
    /// The picks.
    /// </summary>
    readonly List<(string Owner, Func<UiPickContext, UiWorldObject?> Pick)> _picks = [];
    /// <summary>
    /// The ground presses.
    /// </summary>
    readonly List<(string Owner, Func<UiPickContext, bool> Press)> _presses = [];
    /// <summary>
    /// The object panels.
    /// </summary>
    readonly List<(string Owner, Func<string, UiObjectPanel?> Panel)> _panels = [];
    /// <summary>
    /// The windows by their screen id (<see cref="WindowScreen"/>).
    /// </summary>
    readonly Dictionary<string, Window> _windows = new(StringComparer.Ordinal);

    /// <summary>
    /// The item records the mods gave a category of the debug menu's item picker (<see cref="ModContext.AddItemPickerCategory"/>), in the order
    /// given; a record named again takes the later answer.
    /// </summary>
    readonly List<(string Record, string Category, string Sub)> _itemCategories = [];

    /// <summary>
    /// Whether no mod registered anything here.
    /// </summary>
    internal bool IsEmpty => _picks.Count == 0 && _presses.Count == 0 && _panels.Count == 0 && _windows.Count == 0 && _itemCategories.Count == 0;

    /// <summary>
    /// Adds an item record's picker category.
    /// </summary>
    internal void AddItemCategory(string record, string category, string sub) => _itemCategories.Add((record, category, sub));

    /// <summary>
    /// The picker category and sub-category each item record was given, by record: the last one given.
    /// </summary>
    internal Dictionary<string, (string Category, string Sub)> ItemCategories()
    {
        var byRecord = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        foreach (var (record, category, sub) in _itemCategories) byRecord[record] = (category, sub);

        return byRecord;
    }

    /// <summary>
    /// The picker categories the mods named, each once, in the order first given.
    /// </summary>
    internal IEnumerable<string> ItemCategoryNames() => _itemCategories.Select(c => c.Category).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// The screen id of mod <paramref name="owner"/>'s window <paramref name="id"/>.
    /// </summary>
    internal static string WindowScreen(string owner, string id) => "mod:" + owner + ":" + id;

    /// <summary>
    /// Adds a pick.
    /// </summary>
    internal void AddPick(string owner, Func<UiPickContext, UiWorldObject?> pick) => _picks.Add((owner, pick));

    /// <summary>
    /// Adds a ground press.
    /// </summary>
    internal void AddPress(string owner, Func<UiPickContext, bool> press) => _presses.Add((owner, press));

    /// <summary>
    /// Adds an object panel source.
    /// </summary>
    internal void AddPanel(string owner, Func<string, UiObjectPanel?> panel) => _panels.Add((owner, panel));

    /// <summary>
    /// Adds a window; false when the mod has one of that id already.
    /// </summary>
    internal bool AddWindow(string owner, string id, Window window) => _windows.TryAdd(WindowScreen(owner, id), window);

    /// <summary>
    /// Takes over what a mod registered once it loaded.
    /// </summary>
    internal void Take(ModObjects pending)
    {
        _picks.AddRange(pending._picks);
        _presses.AddRange(pending._presses);
        _panels.AddRange(pending._panels);
        _itemCategories.AddRange(pending._itemCategories);
        foreach (var (id, window) in pending._windows) _windows[id] = window;
    }

    /// <summary>
    /// The nearest object along the ray of every mod's picks, with its owner; null for none.
    /// </summary>
    internal (string Owner, UiWorldObject Object)? Pick(UiPickContext context)
    {
        (string, UiWorldObject)? best = null;
        foreach (var (owner, pick) in _picks.ToArray())
        {
            if (Guarded(owner, "WorldObjects", () => pick(context), () => _picks.RemoveAll(p => p.Owner == owner)) is not { } found) continue;
            if (best is null || found.T < best.Value.Item2.T) best = (owner, found);
        }

        return best;
    }

    /// <summary>
    /// Whether a mod took a right press on the ground.
    /// </summary>
    internal bool Press(UiPickContext context)
    {
        foreach (var (owner, press) in _presses.ToArray())
            if (Guarded(owner, "WorldPress", () => press(context), () => _presses.RemoveAll(p => p.Owner == owner))) return true;

        return false;
    }

    /// <summary>
    /// The panel of mod <paramref name="owner"/>'s object <paramref name="id"/>; null when it is gone.
    /// </summary>
    internal UiObjectPanel? Panel(string owner, string id)
    {
        foreach (var (o, panel) in _panels.ToArray())
        {
            if (o != owner) continue;
            if (Guarded(owner, "ObjectPanels", () => panel(id), () => _panels.RemoveAll(p => p.Owner == owner)) is { } shown) return shown;
        }

        return null;
    }

    /// <summary>
    /// The window of screen id <paramref name="screen"/>, or null.
    /// </summary>
    internal Window? WindowOf(string screen) => _windows.GetValueOrDefault(screen);

    /// <summary>
    /// <paramref name="body"/>'s answer; a throw is logged with the mod, <paramref name="drop"/> runs and the default is returned.
    /// </summary>
    static T? Guarded<T>(string owner, string what, Func<T> body, Action drop)
    {
        try
        {
            return body();
        }
        catch (Exception e)
        {
            drop();
            Console.Error.WriteLine($"mod       {owner}: its {what} source threw and was dropped: {e}");
            Content.CodeModFaults.Tell(owner, e);
            return default;
        }
    }
}
