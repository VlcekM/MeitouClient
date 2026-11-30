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
    /// A speed (world units a second) as the interface shows speeds, in the player's Speed unit setting.
    /// </summary>
    public string SpeedText(float unitsPerSecond) => Speed(unitsPerSecond);
}

/// <summary>
/// The mods' world-object picks, ground presses, object panels and windows (registered through <see cref="ModContext"/>), by owner,
/// in load order. A source that throws is logged once with its mod and dropped. Host thread.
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
    /// Whether no mod registered anything here.
    /// </summary>
    internal bool IsEmpty => _picks.Count == 0 && _presses.Count == 0 && _panels.Count == 0 && _windows.Count == 0;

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
