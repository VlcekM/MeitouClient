using System.Numerics;
using Meitou.Game.Host.Input;
using Meitou.Simulation;

namespace Meitou.Modding;

/// <summary>
/// What the host shows this frame, for a code mod's host-side code (docs/modding.md "Frame"): the snapshot on screen, the selection, the
/// character under the pointer, the modifiers held, the game speed, the screen, the camera, the projection of world points, the open screens, the
/// player's bindings, the interface's notice line, and per-mod interior view and strategy camera controls. Given to
/// <see cref="ModContext.AddFrame"/> callbacks once a frame and to key presses (<see cref="ModKeyContext.Frame"/>). Host thread only, valid during
/// the call that got it: a tick may be in flight, so a mod must not touch the world, and keeps copies, not the frame.
/// </summary>
public sealed partial class ModFrame
{
    /// <summary>
    /// The host the reads come from.
    /// </summary>
    readonly Game.GameHost _host;
    /// <summary>
    /// The clock of the last frame (<see cref="Seconds"/>).
    /// </summary>
    long _lastStamp;


    /// <summary>
    /// A frame of <paramref name="host"/>'s interface.
    /// </summary>
    internal ModFrame(Game.GameHost host) => _host = host;

    /// <summary>
    /// The interface.
    /// </summary>
    Game.PlayerInterface Ui => _host.Player;

    /// <summary>
    /// The world snapshot on screen.
    /// </summary>
    public WorldSnapshot Snapshot => _host.Session.CurrentSnapshot;

    /// <summary>
    /// The snapshot before <see cref="Snapshot"/>, for drawing between the two by <see cref="Alpha"/> (the same while paused).
    /// </summary>
    public WorldSnapshot PreviousSnapshot => _host.Session.PreviousSnapshot;

    /// <summary>
    /// How far the frame is from <see cref="PreviousSnapshot"/> to <see cref="Snapshot"/> (0 to 1), as the characters are drawn.
    /// </summary>
    public float Alpha => _host.Session.SimulationAlpha;

    /// <summary>
    /// The real seconds since the last frame the mods got (0 at the first).
    /// </summary>
    public double Seconds { get; private set; }

    /// <summary>
    /// The number of the world on screen: another once a save is loaded or a new game starts (a mod forgets what it drew of the old one).
    /// </summary>
    public int WorldNumber => (int)_host.Session.Epoch;

    /// <summary>
    /// A new frame: <see cref="Seconds"/> since the last one.
    /// </summary>
    internal void Advance()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        Seconds = _lastStamp == 0 ? 0 : (now - _lastStamp) / (double)System.Diagnostics.Stopwatch.Frequency;
        _lastStamp = now;
    }

    /// <summary>
    /// The ray from the camera through <paramref name="pixel"/> (null when there is no camera to cast from).
    /// </summary>
    public (Vector3 Origin, Vector3 Direction)? Ray(Vector2 pixel) => Ui.Ray(pixel);

    /// <summary>
    /// A speed (world units a second) as the interface shows speeds, in the player's Speed unit setting.
    /// </summary>
    public string SpeedText(float unitsPerSecond) => Game.Ui.HudPanels.SpeedText(unitsPerSecond, Ui.SpeedUnit);

    /// <summary>
    /// The tick the next command is due at.
    /// </summary>
    public long Tick => _host.Session.CommandTick;

    /// <summary>
    /// The selected characters, the first the lead.
    /// </summary>
    public IReadOnlyList<CharacterId> Selected => Ui.SelectedIds();

    /// <summary>
    /// The character the HUD shows: an inspected one, else the first selected; null without either.
    /// </summary>
    public CharacterId? Shown => Ui.Lead()?.Id;

    /// <summary>
    /// The character under the pointer as the last pick found it; null for none.
    /// </summary>
    public CharacterId? Hovered => _host.Session.Pointed is { IsNone: false } id ? id : null;

    /// <summary>
    /// The pointer in screen pixels.
    /// </summary>
    public Vector2 Pointer => Ui.Mouse;

    /// <summary>
    /// Either Ctrl key is held now.
    /// </summary>
    public bool Ctrl => Held(Key.LeftControl, Key.RightControl);

    /// <summary>
    /// Either Shift key is held now.
    /// </summary>
    public bool Shift => Held(Key.LeftShift, Key.RightShift);

    /// <summary>
    /// Either Alt key is held now.
    /// </summary>
    public bool Alt => Held(Key.LeftAlt, Key.RightAlt);

    /// <summary>
    /// The Highlight key (Alt by default) as the interface last saw it: what lets an order steal or pick a lock and turns the pointer over a downed
    /// character into the loot one.
    /// </summary>
    public bool Highlight => Ui.AltHeld;

    /// <summary>
    /// Whether the Highlight key's view shows (signs lit, characters outlined): while the key is held, or with the player's Highlight toggles
    /// setting from one press to the next. A mod drawing its own Highlight outlines follows this, as the game's do.
    /// </summary>
    public bool Highlighting => Ui.Highlight.Shown;

    /// <summary>
    /// Whether the game is paused.
    /// </summary>
    public bool Paused => _host.Session.Simulation.IsPaused;

    /// <summary>
    /// The game speed (0 while paused).
    /// </summary>
    public double Speed => _host.Session.Simulation.Speed;

    /// <summary>
    /// The screen's size in pixels.
    /// </summary>
    public Vector2 ScreenSize => new(Ui.Width, Ui.Height);

    /// <summary>
    /// The interface's scale: the screen's height over the 1080 lines the layouts are made for, times the player's interface scale.
    /// </summary>
    public float UiScale => Ui.UiScale;

    /// <summary>
    /// Whether the interface shows (not hidden by its key, a photo mode or the title).
    /// </summary>
    public bool UiVisible => Ui.UiVisible && !Ui.TitleOpen;

    /// <summary>
    /// Whether the title screen is currently open.
    /// </summary>
    public bool TitleOpen => Ui.TitleOpen;

    /// <summary>
    /// Whether build mode (building placement or editing) is currently active.
    /// </summary>
    public bool BuildModeActive => Ui.Build.Active;

    /// <summary>
    /// Whether a right-click context menu is currently open.
    /// </summary>
    public bool ContextMenuOpen => Ui.ContextMenuWindow.OpenMenu is not null;

    /// <summary>
    /// Whether an NPC dialogue conversation window is currently shown.
    /// </summary>
    public bool DialogueOpen => Ui.DialogueWindow.ConversationShown;

    /// <summary>
    /// Whether the player is currently right-click steering the selected squad.
    /// </summary>
    public bool Steering => Ui.Steering;

    /// <summary>
    /// Whether Photo Mode is currently active.
    /// </summary>
    public bool PhotoModeActive => _host.Photo?.Active == true;

    /// <summary>
    /// Whether a modal screen or the developer console is currently open.
    /// </summary>
    public bool ModalOpen => Ui.ModalOpen || _host.DevConsoleHost.ConsoleOpen;

    /// <summary>
    /// Whether a text input box (UI field, chat, developer console, or Photo Mode preset name) currently holds keyboard focus.
    /// </summary>
    public bool TextInputFocused => Ui.UiEditing || _host.DevConsoleHost.ConsoleOpen || _host.Photo?.Typing is not null;

    /// <summary>
    /// The camera's eye in the world.
    /// </summary>
    public Vector3 CameraEye => _host.Session.Camera.Current.Eye;

    /// <summary>
    /// The point the camera looks at.
    /// </summary>
    public Vector3 CameraTarget => _host.Session.Camera.Current.Target;

    /// <summary>
    /// The active weather state at the camera (rain, wind, dust, strength); <see cref="Data.World.WeatherState.Clear"/> before weather starts.
    /// </summary>
    public Data.World.WeatherState Weather => _host.ActiveWeather?.State ?? Data.World.WeatherState.Clear;

    /// <summary>
    /// Current terrain/surface rain wetness in [0, 1] (0 when dry or headless).
    /// </summary>
    public float SurfaceWetness => _host.Gpu?.Surfaces?.Wetness ?? 0f;

    /// <summary>
    /// The weather/biome region name at world point <paramref name="position"/> (X/Z); null when outside known regions or before weather loads.
    /// </summary>
    public string? RegionNameAt(Vector3 position) => _host.ActiveWeather?.World.RegionAt(position.X, position.Z)?.Def.Name;

    /// <summary>
    /// Whether world point <paramref name="position"/> sits inside a loaded building interior: <see cref="InteriorAt"/> is not null.
    /// </summary>
    public bool IsInteriorAt(Vector3 position) => _host.Interiors.InteriorAt(position) is not null;

    /// <summary>
    /// The screen pixel of world point <paramref name="point"/> as the last frame was drawn; null behind the camera.
    /// </summary>
    public Vector2? Project(Vector3 point) => Ui.Project(point);

    /// <summary>
    /// The game screens open now by their layout ids (<c>inventory</c>, <c>overview</c>, <c>build</c>, <c>editor</c>, <c>trader</c>...), the
    /// front one last.
    /// </summary>
    public IReadOnlyList<string> OpenScreens => [.. Ui.FaithfulScreens.OpenIds];

    /// <summary>
    /// Whether game screen <paramref name="id"/> is open.
    /// </summary>
    public bool IsOpen(string id) => Ui.FaithfulScreens.IsOpen(id);

    /// <summary>
    /// The active NPC conversation shown in the dialogue window, or null when no conversation is open.
    /// </summary>
    public Simulation.Dialogue.ConversationView? ActiveDialogue =>
        Ui.DialogueWindow.ConversationShown ? _host.Session.CurrentSnapshot.Conversation : null;

    /// <summary>
    /// The player's keys and buttons for a game action (or a mod's key action), as the Controls page binds them.
    /// </summary>
    public IReadOnlyList<Binding> Bindings(InputAction action) => _host.Session.Bindings.Get(action);

    /// <summary>
    /// Shows <paramref name="text"/> on the interface's notice line, as the game's own notices (a message of the game's catalog translated;
    /// <paramref name="error"/>: the error tone).
    /// </summary>
    public void Notify(string text, bool error = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        Ui.Notice(text, error);
    }

    /// <summary>
    /// Whether the mouse button <paramref name="button"/> is physically held now, also the right button of a drag a mod's ground press took
    /// (which the interface took, so the game's own handlers and the camera never see it held).
    /// </summary>
    public bool Held(MouseButton button) => _host.Session.Input.IsPointerHeld(button);

    /// <summary>
    /// The floor or terrain point a right click at <paramref name="pixel"/> sends the selection to (as the game's move order picks it); null where the
    /// ray meets neither, or without a camera.
    /// </summary>
    public Vector3? MovePoint(Vector2 pixel) =>
        Ui.Ray(pixel) is { } ray ? Ui.Picking.MoveHit(ray.Origin, ray.Direction) : null;

    /// <summary>
    /// Outlines the building, furniture piece or container <paramref name="objectId"/> in <paramref name="colour"/> for this frame, as the
    /// selected building is outlined (docs/modding.md "Object outlines"): rgb 0 to 1, alpha the outline's strength 0 to 1. The id is its
    /// placement id, as <see cref="Simulation.Locks.ContainerSpot.Id"/>, <see cref="Simulation.Construction.BuildingSnapshot.Id"/> and a
    /// level building's key name it. Call it every frame the outline should show; a frame callback only. False when rejected (logged once per
    /// mod and problem).
    /// </summary>
    public bool Outline(string objectId, Vector4 colour) => _host.Modding.Mods?.Outlines.Add(CurrentMod, objectId, colour) == true;

    /// <summary>
    /// Whether either of two keys is held.
    /// </summary>
    bool Held(Key left, Key right) => _host.Session.Input.IsHeld(left) || _host.Session.Input.IsHeld(right);
}
