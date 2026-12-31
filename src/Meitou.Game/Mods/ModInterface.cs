using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Meitou.Modding;

/// <summary>
/// A game screen a mod opens or reads (<see cref="ModInterface.OpenScreen"/>, docs/modding.md "Interface actions"). New kinds are added at the end.
/// </summary>
public enum ModScreen
{
    /// <summary>
    /// The character editor for <see cref="ScreenTarget.Characters"/>, opened as a recruit's edit (free, race and gender kept).
    /// </summary>
    CharacterEditor,

    /// <summary>
    /// The overview window on tab <see cref="ScreenTarget.Tab"/>: 0 map, 1 faction, 2 research, 3 crafting, 4 squads, as the game's keys number them.
    /// </summary>
    Overview,

    /// <summary>
    /// The build window (build mode on, as the B key).
    /// </summary>
    Build,

    /// <summary>
    /// The Tutorials window (F1) on row <see cref="ScreenTarget.Tab"/>, at its first page: the game's tutorials in their order, then the mods'
    /// (<see cref="ModTutorial.Row"/>).
    /// </summary>
    Tutorials,
}

/// <summary>
/// What a screen opens on: the characters an editor edits, the tab an overview shows, the Tutorials window's row. A kind reads only its own fields.
/// </summary>
public readonly record struct ScreenTarget(IReadOnlyList<CharacterId>? Characters = null, int Tab = 0)
{
    /// <summary>
    /// A target of the characters given.
    /// </summary>
    public static ScreenTarget Of(params CharacterId[] characters) => new(characters);
}

/// <summary>
/// One building the build window lists, in the window's own order: its BUILDING string id and name, its category, its group's name and the group's
/// index in that category's list.
/// </summary>
public sealed record UiBuildEntry(string Building, string Name, string Category, string Group, int GroupIndex);

/// <summary>
/// The interface's side of <see cref="ModInterface"/>: the player interface, attached when it is made. Host thread only.
/// </summary>
interface IModInterfaceHost
{
    /// <summary>
    /// Opens a screen; false when it cannot open now.
    /// </summary>
    bool Open(ModScreen kind, ScreenTarget target);

    /// <summary>
    /// Whether a screen shows now.
    /// </summary>
    bool IsOpen(ModScreen kind);

    /// <summary>
    /// Where a window shows on screen as last placed, in pixels; null when it does not show or has no window.
    /// </summary>
    UiRect? Bounds(ModScreen kind);

    /// <summary>
    /// The build window's buildings while it shows (else none).
    /// </summary>
    IReadOnlyList<UiBuildEntry> BuildEntries();

    /// <summary>
    /// The building the build window holds chosen; null without one or while it does not show.
    /// </summary>
    string? BuildChoice { get; }

    /// <summary>
    /// Chooses a listed building in the build window as clicks on its category, group and variant would; false when it does not show or lists none
    /// of that id.
    /// </summary>
    bool ChooseBuild(string building);

    /// <summary>
    /// Opens a mod's window (<see cref="ModContext.AddWindow"/>) by its screen id, its combo boxes' choices cleared; false when no mod has it.
    /// </summary>
    bool OpenWindow(string screen);

    /// <summary>
    /// Sends the selection to open container <paramref name="id"/> as its Inventory row does.
    /// </summary>
    void OpenContainer(string id);

    /// <summary>
    /// Moves the selection to <paramref name="at"/> as a right click on the ground does, its marker placed.
    /// </summary>
    void MoveSelection(System.Numerics.Vector3 at, bool queued);

    /// <summary>
    /// Closes a mod's window by its screen id.
    /// </summary>
    void CloseWindow(string screen);

    /// <summary>
    /// Whether a mod's window shows, by its screen id.
    /// </summary>
    bool IsWindowOpen(string screen);

    /// <summary>
    /// The game clock the speed buttons and keys set (the session's).
    /// </summary>
    Simulation.Session.SimulationClock Clock { get; }

    /// <summary>
    /// The world shown, by its epoch: another one after a load or a new game.
    /// </summary>
    long World { get; }

    /// <summary>
    /// Whether the native Meitou UI is the interface style in use.
    /// </summary>
    bool MeitouUiActive { get; }

    /// <summary>
    /// Whether a mod's dock is part of the native HUD now, by its namespaced id (<see cref="MeitouUiApi.IsHudDockShown"/>).
    /// </summary>
    bool IsHudDockShown(string dock);
}

/// <summary>
/// The interface the mods' <see cref="ModInterface"/>s share: the attached host, its thread and the log lines already written.
/// </summary>
sealed class ModInterfaceHub
{
    /// <summary>
    /// The player interface; null until one is made (a headless run has none).
    /// </summary>
    IModInterfaceHost? _host;
    /// <summary>
    /// The thread the interface was attached on (the host's).
    /// </summary>
    volatile int _hostThread;
    /// <summary>
    /// The (mod, problem) pairs logged already, so a mod calling every frame logs once.
    /// </summary>
    readonly HashSet<(string Mod, bool OffThread)> _logged = [];
    /// <summary>
    /// The world <see cref="Holds"/> and <see cref="Hidden"/> were taken in.
    /// </summary>
    long _heldWorld;

    /// <summary>
    /// The world shown (<see cref="IModInterfaceHost.World"/>); 0 without an interface.
    /// </summary>
    internal long World => _host?.World ?? 0;

    /// <summary>
    /// The mods' holds on the pause (<see cref="ModInterface.HoldPause"/>).
    /// </summary>
    internal ModPauseHolds Holds { get; } = new();

    /// <summary>
    /// The mods' holds on the hidden interface (<see cref="ModInterface.HoldHidden"/>).
    /// </summary>
    internal ModHiddenHolds Hidden { get; } = new();

    /// <summary>
    /// Attaches the interface made on this thread; a new interface replaces the old.
    /// </summary>
    internal void Attach(IModInterfaceHost host)
    {
        Holds.Drop();
        Hidden.Drop();
        _host = host;
        _hostThread = Environment.CurrentManagedThreadId;
        _heldWorld = host.World;
    }

    /// <summary>
    /// Ends the holds taken in a world no longer shown (a load, a new game, another server). Every call of a mod does it first; the host does it as
    /// a new world settles, before a load's own pause, which ending a hold would lift.
    /// </summary>
    internal void DropOldHolds()
    {
        if (_heldWorld == World) return;

        _heldWorld = World;
        Holds.Drop();
        Hidden.Drop();
    }

    /// <summary>
    /// The interface when called on its thread, once the holds of a world before are dropped; else null, logged once per mod and problem.
    /// </summary>
    internal IModInterfaceHost? Host(string mod)
    {
        if (_host is null) return Refuse(mod, offThread: false);
        if (Environment.CurrentManagedThreadId != _hostThread) return Refuse(mod, offThread: true);

        DropOldHolds();
        return _host;
    }

    /// <summary>
    /// <see cref="Host"/> for a question a run without an interface may ask too: null there, with nothing logged.
    /// </summary>
    internal IModInterfaceHost? HostIfAny(string mod) => _host is null ? null : Host(mod);

    /// <summary>
    /// Logs a refused call once per mod and problem (no interface, or a call off the host's thread); null.
    /// </summary>
    IModInterfaceHost? Refuse(string mod, bool offThread)
    {
        bool first;
        lock (_logged) first = _logged.Add((mod, offThread));
        if (!first) return null;

        Console.Error.WriteLine($"mod       {mod}: interface call refused: {(offThread ? "off the host's thread (a tick system?)" : "no interface yet")}");
        return null;
    }
}

/// <summary>
/// The game's screens for one mod (docs/modding.md "Interface actions"): open the character editor, the overview or the build window, see what
/// shows, and read and choose the build window's buildings. Host thread only (a UI action, a key action, a hit feed, a menu row's choice): a call
/// off it, or without an interface, does nothing and answers false, empty or null, logged once per mod and problem. Display state only: the
/// simulation never reads it, so nothing here enters the state hash or a save.
/// </summary>
public sealed class ModInterface
{
    /// <summary>
    /// The interface the mods share.
    /// </summary>
    readonly ModInterfaceHub _hub;
    /// <summary>
    /// The mod's id, for log lines.
    /// </summary>
    readonly string _mod;

    /// <summary>
    /// The facade of mod <paramref name="mod"/> over <paramref name="hub"/>.
    /// </summary>
    internal ModInterface(ModInterfaceHub hub, string mod)
    {
        _hub = hub;
        _mod = mod;
    }

    /// <summary>
    /// Opens <paramref name="kind"/> on <paramref name="target"/>; false when it cannot open now: the editor for no character in the snapshot (one
    /// made this tick reaches it a frame or more later: try again next frame), with the editor already open, a tab out of 0 to 4, or over a modal
    /// screen; and for any kind off the host's thread.
    /// </summary>
    public bool OpenScreen(ModScreen kind, ScreenTarget target = default) => _hub.Host(_mod)?.Open(kind, target) ?? false;

    /// <summary>
    /// Whether <paramref name="kind"/> shows now.
    /// </summary>
    public bool IsOpen(ModScreen kind) => _hub.Host(_mod)?.IsOpen(kind) ?? false;

    /// <summary>
    /// Opens the mod's window <paramref name="id"/> (<see cref="ModContext.AddWindow"/>), centred, its combo boxes' choices cleared; false when
    /// the mod registered none of that id.
    /// </summary>
    public bool OpenWindow(string id) => _hub.Host(_mod)?.OpenWindow(ModObjects.WindowScreen(_mod, id)) ?? false;

    /// <summary>
    /// Sends the selected characters to open container <paramref name="id"/> (a fixture's id, or a mod container's key, docs/modding.md "Mod
    /// containers"), as a container's Inventory row does: the window opens once one stands in reach. A player building's site id opens its machine's
    /// inventory the same way; a machine with no building to select (a rock, a town's machine) closes again at once.
    /// </summary>
    public void OpenContainer(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        _hub.Host(_mod)?.OpenContainer(id);
    }

    /// <summary>
    /// Moves the selected characters to <paramref name="at"/> as a right click on the ground there does (queued after their orders with
    /// <paramref name="queued"/>), its marker placed: a mod's ground press (<see cref="ModContext.AddWorldPress"/>) that walks them somewhere.
    /// </summary>
    public void MoveSelection(System.Numerics.Vector3 at, bool queued = false) => _hub.Host(_mod)?.MoveSelection(at, queued);

    /// <summary>
    /// Closes the mod's window <paramref name="id"/>.
    /// </summary>
    public void CloseWindow(string id) => _hub.Host(_mod)?.CloseWindow(ModObjects.WindowScreen(_mod, id));

    /// <summary>
    /// Whether the mod's window <paramref name="id"/> shows.
    /// </summary>
    public bool IsWindowOpen(string id) => _hub.Host(_mod)?.IsWindowOpen(ModObjects.WindowScreen(_mod, id)) ?? false;

    /// <summary>
    /// Where <paramref name="kind"/>'s window shows, in screen pixels as last placed (a mod's window placed beside it); null while it does not show.
    /// </summary>
    public UiRect? ScreenBounds(ModScreen kind) => _hub.Host(_mod)?.Bounds(kind);

    /// <summary>
    /// The build window's buildings in its own order (each listed category, its groups, each group's members) while it shows; none otherwise.
    /// </summary>
    public IReadOnlyList<UiBuildEntry> BuildEntries() => _hub.Host(_mod)?.BuildEntries() ?? [];

    /// <summary>
    /// The BUILDING the build window holds chosen; null without one or while it does not show.
    /// </summary>
    public string? BuildChoice => _hub.Host(_mod)?.BuildChoice;

    /// <summary>
    /// Chooses <paramref name="building"/> (a BUILDING string id the window lists) in the build window, as clicks on its category, its group and
    /// then its variant; false when the window does not show or does not list it.
    /// </summary>
    public bool ChooseBuild(string building)
    {
        ArgumentNullException.ThrowIfNull(building);
        return _hub.Host(_mod)?.ChooseBuild(building) ?? false;
    }

    /// <summary>
    /// The game speed (0 while paused by the player; a menu's or the loading pause does not change it); 0 when refused.
    /// </summary>
    public double Speed => _hub.Host(_mod)?.Clock.Speed ?? 0;

    /// <summary>
    /// Whether no ticks run: paused by the player, a menu or the loading pause; false when refused.
    /// </summary>
    public bool Paused => _hub.Host(_mod)?.Clock.IsPaused ?? false;

    /// <summary>
    /// The speeds the game's speed buttons set (1, then the player's two fast ones); none when refused.
    /// </summary>
    public IReadOnlyList<double> Speeds => _hub.Host(_mod)?.Clock.Speeds ?? [];

    /// <summary>
    /// The highest speed <see cref="SetSpeed"/> takes (the top of the third speed's range).
    /// </summary>
    public const double MaxSpeed = Simulation.Session.SimulationClock.MaxFastestSpeed;

    /// <summary>
    /// Sets the game speed as a speed button does: 0 pauses (as the pause button, which the pause key does not resume at a stored speed); any other
    /// in (0, <see cref="MaxSpeed"/>] runs at it. False for a speed out of range or a refused call.
    /// </summary>
    public bool SetSpeed(double speed)
    {
        if (!(speed >= 0 && speed <= MaxSpeed) || _hub.Host(_mod) is not { } host) return false;

        host.Clock.SetSpeed(speed);
        return true;
    }

    /// <summary>
    /// The pause key's pause (<paramref name="paused"/>: the speed is stored, then 0) or resume (the stored speed; only while the speed is 0). No
    /// change when already so. False when refused.
    /// </summary>
    public bool Pause(bool paused)
    {
        if (_hub.Host(_mod) is not { } host) return false;

        var clock = host.Clock;
        if (paused && clock.Speed != 0) clock.Pause();
        else if (!paused && clock.Speed == 0) clock.PauseKey();

        return true;
    }

    /// <summary>
    /// Holds the game paused while a mod's window shows: the first hold of all the mods keeps the player's speeds, each hold pauses the game when it
    /// runs, and releasing the last one puts the kept speeds back if the game is still paused (a speed the player chose meanwhile stays). A new
    /// world (a load, a new game) ends every hold the same way. Null when refused.
    /// </summary>
    public ModPauseHold? HoldPause()
    {
        if (_hub.Host(_mod) is not { } host) return null;

        _hub.Holds.Hold(host.Clock);
        return new ModPauseHold(this, host.World);
    }

    /// <summary>
    /// Whether pause holds taken in <paramref name="world"/> still count.
    /// </summary>
    internal bool Holds(long world) => _hub.Host(_mod) is { } host && host.World == world;

    /// <summary>
    /// Releases one pause hold taken in <paramref name="world"/>; false when that world is gone or the call is refused.
    /// </summary>
    internal bool Release(long world)
    {
        if (_hub.Host(_mod) is not { } host || host.World != world) return false;

        _hub.Holds.Release();
        return true;
    }

    /// <summary>
    /// Hides the game's interface as F7 does, for a view of the mod's own that takes the screen; overlay nodes that ask for it
    /// (<see cref="Game.Ui.UiNode.ShowWithHudHidden"/>) are still drawn. It is back once no mod holds it and the player has not hidden it. The player
    /// can always bring it back (F7, Esc), which drops every mod's hold, as a new world does; a fault in the mod's frame or key callback drops the
    /// mod's own. Null when refused.
    /// </summary>
    public ModHiddenHold? HoldHidden()
    {
        if (_hub.Host(_mod) is null) return null;

        var hold = new ModHiddenHold(this, _mod);
        _hub.Hidden.Add(hold);
        return hold;
    }

    /// <summary>
    /// Whether <paramref name="hold"/> still hides the interface; false when the call is refused.
    /// </summary>
    internal bool Holds(ModHiddenHold hold) => _hub.Host(_mod) is not null && _hub.Hidden.Has(hold);

    /// <summary>
    /// Releases <paramref name="hold"/>; false when it was not held any more or the call is refused.
    /// </summary>
    internal bool Release(ModHiddenHold hold) => _hub.Host(_mod) is not null && _hub.Hidden.Release(hold);
}
