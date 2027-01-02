using System.Diagnostics;
using System.Numerics;
using Meitou.Data.Save;
using Meitou.Game.Ui;
using Meitou.Simulation.Saving;
using EngineButton = Meitou.Game.Host.Input.MouseButton;
using SilkKey = Silk.NET.Input.Key;

namespace Meitou.Game.Host.Input;

/// <summary>
/// Input helpers shared by the Vulkan (<see cref="GameLoop"/>), Metal (<see cref="MetalGameLoop"/>) and <c>--no-gpu</c>
/// (<see cref="HeadlessGameLoop"/>) loops: camera input, orbit/highlight holds, remapped interface mouse buttons, pointer pinning, and the screens'
/// and the control tick's game actions.
/// </summary>
sealed class HostInput(GameHost host)
{
    /// <summary>
    /// Only the free camera takes numpad shortcuts for the cinema and the squad tour.
    /// </summary>
    internal bool CameraKeyAllowed(SilkKey key) => host.Session.Camera.IsFree || key is < SilkKey.Keypad0 or > SilkKey.KeypadEqual;

    /// <summary>
    /// The squad tour uses numpad / only when a game, mod or active build binding does not claim that press.
    /// </summary>
    internal bool SquadTourKey(SilkKey key)
    {
        if (key != SilkKey.KeypadDivide || host.Duel.IsDuel || !CameraKeyAllowed(key)) return false;

        var bindings = host.Session.Bindings;
        const Key divide = Key.KeypadDivide;
        var held = host.Player.HeldModifiers;
        if (bindings.IsNumpadBound(divide) || bindings.HasChord(divide, held, buildMap: false)) return false;

        return !host.Player.Build.OwnsBuildNumpad(divide) && !(host.Player.Build.Active && bindings.HasChord(divide, held, buildMap: true));
    }

    /// <summary>
    /// Only a single-player session can use the local save browser and local save slots.
    /// </summary>
    internal bool CanUseLocalSaves() => host.Session.HasWorld && host.Replica is null && !host.GameOptions.Server;

    /// <summary>
    /// What a game screen's action leaves to the loop (<see cref="TakeScreenAction"/>).
    /// </summary>
    internal enum ScreenActionRest
    {
        /// <summary>
        /// Nothing: the host took it, or it is not a host action.
        /// </summary>
        None,

        /// <summary>
        /// The options button: the loop's settings panel opens.
        /// </summary>
        Options,

        /// <summary>
        /// The exit button: the run ends.
        /// </summary>
        Exit,
    }

    /// <summary>
    /// An action of the game's screens, the host's part: save, load, import and new game requests, the feedback form and the main menu; the
    /// options and exit buttons are left to the loop.
    /// </summary>
    internal ScreenActionRest TakeScreenAction(MyGuiEvent e)
    {
        if (e.Action is "save" or "load" && !CanUseLocalSaves()) return ScreenActionRest.None;

        if (e.Action == "save") RequestSave(e.Text);
        else if (e.Action == "load") host.Saves.LoadRequested = (e.Text, host.Player.Frontend.LoadResetsSquads(e));
        else if (e.Action == "import") host.Saves.ImportRequested = (e.Text, host.Player.Frontend.ImportFlags);
        else if (e.Action == "new-game") host.NewGame.NewGameRequested = e.Text;
        else if (e.Action.StartsWith("feedback-", StringComparison.Ordinal)) host.FeedbackCapture.FeedbackAction(e);
        else if (e.Action == "main-menu") host.NewGame.MainMenuRequested = true;
        else if (e.Widget == "OptionsButton") return ScreenActionRest.Options;
        else if (e.Widget == "ExitGameButton" || e.Action == "exit")
        {
            host.GameOptions.TitleOnServerMods = false;   // the run ends here: no title after it
            return ScreenActionRest.Exit;
        }
        return ScreenActionRest.None;
    }

    /// <summary>
    /// Validates and queues a save request for <paramref name="relativeSlotPath"/>, notifying the player instead of throwing if any segment is
    /// invalid.
    /// </summary>
    void RequestSave(string relativeSlotPath)
    {
        try
        {
            host.Saves.SaveRequestedFolder = SaveCatalog.SlotFolder(QuickSave.DefaultRoot, relativeSlotPath);
        }
        catch (ArgumentException ex)
        {
            host.Player.Notice(ex.Message, true);
        }
    }

    /// <summary>
    /// toggle_bar (F7, rebindable to a key or a mouse button): <paramref name="binding"/> pressed with <paramref name="held"/> hides or shows the
    /// game's interface. True when taken. The caller keeps it from a field being edited.
    /// </summary>
    internal bool ToggleInterface(Binding binding, KeyModifiers held)
    {
        if (!host.Session.Bindings.Matches(InputAction.ToggleInterface, binding, held)) return false;

        host.AgentChannel.InterfaceHidden = !host.AgentChannel.InterfaceHidden;
        Console.WriteLine(host.AgentChannel.InterfaceHidden ? "interface hidden (F7 shows it)" : "interface shown");
        return true;
    }

    /// <summary>
    /// Whether <paramref name="physical"/> is the Select or the Command button (<see cref="WorldButton"/>): those are the interface's and the
    /// world's clicks, never a host action's.
    /// </summary>
    internal bool ClickButton(EngineButton physical) => WorldButton(physical) is EngineButton.Left or EngineButton.Right;

    /// <summary>
    /// After a control tick, its game actions every loop takes: quicksave and quickload, the viewed floor's keys and the code mods' key actions.
    /// </summary>
    internal void TakeGameActions(ActionState actions)
    {
        TakeSaveActions(actions);

        if (actions.Pressed(InputAction.EditHud) && host.Player?.NativeMeitouHud == true) host.Player.HudComposer?.ToggleEditMode();
        if (actions.Pressed(InputAction.ToggleVoiceMute) && host.Player is { UiEditing: false } p) p.Voice.ToggleSelfMute();
        if (actions.Pressed(InputAction.ToggleChat) && host.Player is { UiEditing: false } cp && cp.Chat.OnServer) cp.Chat.ToggleCollapsed();

        // PageUp / PageDown step the viewed floor in the strategy camera: in the free camera and on a held one the cinema takes them for the lens.
        if (actions.Pressed(InputAction.FloorUp)) host.Interiors.StepFloor(1);
        if (actions.Pressed(InputAction.FloorDown)) host.Interiors.StepFloor(-1);

        host.Modding.PressKeyActions(actions);
    }

    /// <summary>
    /// The host's quicksave binding uses the server menu's slot. Quickload stays local to single player.
    /// </summary>
    void TakeSaveActions(ActionState actions)
    {
        bool save = actions.Pressed(InputAction.QuickSave);
        if (!CanUseLocalSaves())
        {
            host.Player?.HostMenu.StepQuickSave(save);
            return;
        }

        if (save) host.Saves.QuickSaveRequested = true;
        if (actions.Pressed(InputAction.QuickLoad)) host.Player?.Frontend.QuickLoad(() => host.Saves.QuickLoadRequested = true);
    }

    /// <summary>
    /// The player moved, turned, zoomed or switched the camera this tick (what hands a camera the cinema left back to the rig).
    /// </summary>
    internal static bool CameraInput(ActionState a) =>
        a.Held(InputAction.MoveForward) || a.Held(InputAction.MoveBack) || a.Held(InputAction.MoveLeft) || a.Held(InputAction.MoveRight) ||
        a.Held(InputAction.MoveUp) || a.Held(InputAction.MoveDown) || a.Held(InputAction.RotateLeft) || a.Held(InputAction.RotateRight) ||
        a.Held(InputAction.PitchUp) || a.Held(InputAction.PitchDown) || a.Held(InputAction.ZoomIn) || a.Held(InputAction.ZoomOut) ||
        a.Held(InputAction.Orbit) && a.MouseDelta != Vector2.Zero || a.Wheel != 0 || a.Pressed(InputAction.ToggleFreeCamera);

    /// <summary>
    /// A key or button bound to Orbit (middle button or Ctrl by default) is down.
    /// </summary>
    internal bool OrbitHeld() => host.PhotoLook
        // Photo mode's own: Orbit's key is its slow modifier.
        ? host.Session.Input.IsHeld(Binding.Of(EngineButton.Right)) || host.Session.Input.IsHeld(Binding.Of(EngineButton.Middle))
        : host.Session.Bindings.IsHeld(InputAction.Orbit, host.Session.Input);

    /// <summary>
    /// The pointer is pinned while adjusting a building, orbiting, or flying the free camera outside photo mode (mouse look alone, engine choice)
    /// with no modal window open.
    /// </summary>
    internal bool MouseLook() => BuildMouseHeld() || OrbitHeld() || host.Session.Camera.IsFree && !host.PhotoLook && !host.Player.ModalOpen;

    /// <summary>
    /// A building ghost takes Ctrl or Alt mouse movement before the camera, the gizmo's selected piece Ctrl; both physical keys of each modifier work.
    /// </summary>
    internal bool BuildMouseHeld() => !host.Transitions.Covered && !host.PhotoLook
        && host.Player.Build.MouseAdjusts(Held(Key.LeftControl, Key.RightControl), Held(Key.LeftAlt, Key.RightAlt));

    /// <summary>
    /// The build gizmo is dragging in precision mode: the pointer slows down with what it drags (<see cref="BuildGizmo.PrecisionScale"/>).
    /// </summary>
    internal bool SlowGizmoDrag() => !host.Transitions.Covered && host.Player.Build.Gizmo is { Dragging: true } gizmo
        && gizmo.IsPrecision(Held(Key.LeftShift, Key.RightShift));

    /// <summary>
    /// Whether either physical key of a modifier is held.
    /// </summary>
    bool Held(Key left, Key right) => host.Session.Input.IsHeld(Binding.Of(left)) || host.Session.Input.IsHeld(Binding.Of(right));

    /// <summary>
    /// Routes mouse movement to a held building's adjustment or to the camera, shared by both window hosts and the locked pointer. Movement while
    /// nothing looks around (<see cref="MouseLook"/>) is dropped: summed up to the next control tick, it turned the camera once Orbit went down
    /// within that tick (#3463).
    /// </summary>
    internal void AddMouseDelta(float dx, float dy)
    {
        if (BuildMouseHeld()) host.Player.Build.MoveWithMouse(dy, Held(Key.LeftAlt, Key.RightAlt), Held(Key.LeftShift, Key.RightShift));
        else if (MouseLook()) host.Session.Input.AddMouseDelta(dx, dy);
    }

    /// <summary>
    /// A key or button bound to Highlight (either Alt by default) is down: the original's steal, pick-lock and loot modifier is that action's held
    /// flag (docs/game/ui-input.md "Building picking and selection"). A held building takes the modifier for mouse adjustment first.
    /// </summary>
    internal bool HighlightHeld() => !BuildMouseHeld() && host.Session.Bindings.IsHeld(InputAction.Highlight, host.Session.Input);

    /// <summary>
    /// A key or button bound to Push to talk (default V) is held while not editing text or blocked by a modal window.
    /// </summary>
    internal bool PushToTalkHeld() => host.Player is { UiEditing: false, ModalOpen: false }
        && host.Session.Bindings.IsHeld(InputAction.PushToTalk, host.Session.Input);

    #region Pointer buttons

    /// <summary>
    /// What each held button's press arrived as (<see cref="PressedButton"/>), for its release.
    /// </summary>
    readonly Dictionary<EngineButton, EngineButton> _pressedAs = [];

    /// <summary>
    /// The button <see cref="PlayerInterface"/> sees for a press of <paramref name="physical"/> at <paramref name="at"/>: over the interface
    /// <see cref="InterfaceButton"/>, over the world <see cref="WorldButton"/>. Kept for the release (<see cref="ReleasedButton"/>).
    /// </summary>
    internal EngineButton PressedButton(EngineButton physical, Vector2 at) =>
        _pressedAs[physical] = host.Player.InterfaceTakesPress(at) ? InterfaceButton(physical) : WorldButton(physical);

    /// <summary>
    /// The button <see cref="PlayerInterface"/> sees for the release of <paramref name="physical"/>: what its press was, wherever the pointer went
    /// since, so a drag begun over the interface or the world ends there; <see cref="WorldButton"/> for a press it never saw.
    /// </summary>
    internal EngineButton ReleasedButton(EngineButton physical) =>
        _pressedAs.Remove(physical, out var pressed) ? pressed : WorldButton(physical);

    /// <summary>
    /// <see cref="InputBindings.InterfaceButton"/>: the button the interface sees for a physical one.
    /// </summary>
    internal EngineButton InterfaceButton(EngineButton physical) => host.Session.Bindings.InterfaceButton(physical);

    /// <summary>
    /// <see cref="InputBindings.WorldButton"/>: the button the world sees for a physical one.
    /// </summary>
    EngineButton WorldButton(EngineButton physical) => host.Session.Bindings.WorldButton(physical);

    #endregion

    /// <summary>
    /// The settings panel, over everything else also while it is minimized; null before it is made.
    /// </summary>
    internal SettingsMenu? Settings { private get; set; }

    /// <summary>
    /// The loop's own panels (the free camera's editor): takes a Select click at a point; null when the loop has none.
    /// </summary>
    internal Func<Vector2, bool>? LoopPanelClick { private get; set; }

    /// <summary>
    /// A Select click at <paramref name="at"/> by a key (<c>GameHotkeys.ClickKey</c>) on what the host draws over the interface: the settings
    /// panel, then <see cref="PanelClick"/> and the loop's own panels. True when taken; the click is over at once (no drag).
    /// </summary>
    internal bool KeyClick(Vector2 at)
    {
        bool shown = !host.AgentChannel.InterfaceHidden;
        if (shown && Settings is { } settings && settings.Contains(at))
        {
            settings.MouseDown(at, EngineButton.Left);
            settings.MouseUp(at, EngineButton.Left);
            return true;
        }

        if (PanelClick(at, shown)) return true;
        if (!shown || host.Config.SandboxPanelCollapsed || host.Sandbox.SandboxPicker?.MouseDown(at) != true)
            return shown && host.Sandbox.SandboxToggleClick(at) || LoopPanelClick?.Invoke(at) == true;

        host.Sandbox.SandboxPicker.MouseUp(at);
        return true;
    }

    /// <summary>
    /// A Select click on the debug panels: the open debug menu (<paramref name="menuDrawn"/>: it is on the picture), whose open dropdown a click
    /// elsewhere closes, F12's legend rows and F11's character boxes and paths. True when one took it.
    /// </summary>
    internal bool PanelClick(Vector2 at, bool menuDrawn)
    {
        if (menuDrawn && host.DebugMenu.DebugMenuOpen)
        {
            if (host.DebugMenu.DebugMenuContains(at))
            {
                host.DebugMenu.DebugMenuClick(at);
                return true;
            }

            if (host.DebugMenu.ClosePopup()) return true;
        }

        return host.DebugMenu.Profiler?.Click(at) == true || host.DebugOverlays.StatsToggleClick(at);
    }

    /// <summary>
    /// While the camera orbits the pointer stays where it was, as in the original: each movement turns the camera and the pointer is put back.
    /// </summary>
    internal void HoldPointer(Silk.NET.Input.IMouse mouse, Vector2 anchor)
    {
        mouse.Position = anchor;
        host.Session.Input.SetMousePosition(anchor.X, anchor.Y);
    }

    #region Shared command and orbit

    /// <summary>
    /// State of a press on a mouse button shared by <see cref="InputAction.Command"/> and <see cref="InputAction.Orbit"/>.
    /// </summary>
    enum SharedPressState
    {
        /// <summary>
        /// No shared button press is active.
        /// </summary>
        Idle,
        /// <summary>
        /// Pressed in the world and still inside <see cref="PlayerInterface.DragThreshold"/>; neither command nor orbit has fired yet.
        /// </summary>
        Pending,
        /// <summary>
        /// Dragged past <see cref="PlayerInterface.DragThreshold"/>; orbiting is active and releasing suppresses the command.
        /// </summary>
        Orbiting,
        /// <summary>
        /// Consumed by the interface or a hold-opened context menu; mouse movement must not start orbiting for this press.
        /// </summary>
        Suppressed,
    }

    /// <summary>
    /// Captured details of a press on a button shared by <see cref="InputAction.Command"/> and <see cref="InputAction.Orbit"/>.
    /// </summary>
    sealed record SharedPress(EngineButton Button, Vector2 Start, bool Shift, bool Ctrl, bool Alt, long Since);

    /// <summary>
    /// Current state of the active shared Command+Orbit button press.
    /// </summary>
    SharedPressState _sharedState;

    /// <summary>
    /// Details of the active shared Command+Orbit button press; null when idle.
    /// </summary>
    SharedPress? _sharedPress;

    /// <summary>
    /// Handles a pointer press on a button shared by <see cref="InputAction.Command"/> and <see cref="InputAction.Orbit"/>, which arrived as
    /// <paramref name="seen"/> (<see cref="PressedButton"/>). Returns false when <paramref name="button"/> is not shared or is another button of the
    /// interface's there, leaving normal handling unchanged.
    /// </summary>
    internal bool SharedPointerDown(EngineButton button, EngineButton seen, Vector2 at, bool shift, bool ctrl, bool alt)
    {
        if (seen != EngineButton.Right || !host.Session.Bindings.SharedCommandOrbit(button))
        {
            if (_sharedPress?.Button == button) (_sharedState, _sharedPress) = (SharedPressState.Idle, null);   // its release never came
            return false;
        }

        // Interface presses, drag cancels, menu closes and build cancels act immediately and never start orbiting.
        if (host.Player.TryConsumeSharedRightDown(at, shift, ctrl, alt))
        {
            _sharedState = SharedPressState.Suppressed;
            _sharedPress = new SharedPress(button, at, shift, ctrl, alt, Stopwatch.GetTimestamp());
            return true;
        }

        // World press: defer until the pointer drags past the deadzone (orbit), holds still on a menu target (menu), or releases (command).
        _sharedState = SharedPressState.Pending;
        _sharedPress = new SharedPress(button, at, shift, ctrl, alt, Stopwatch.GetTimestamp());
        return true;
    }

    /// <summary>
    /// Transitions a pending shared world press into camera orbit once the pointer moves at least <see cref="PlayerInterface.DragThreshold"/>
    /// pixels from the press point.
    /// </summary>
    internal void SharedPointerMove(Vector2 at)
    {
        if (_sharedState != SharedPressState.Pending || _sharedPress is not { } press) return;
        if (host.Transitions.Covered || host.Player.ModalOpen || host.Player.UiCapturesPointer) return;
        if (Vector2.Distance(press.Start, at) < PlayerInterface.DragThreshold) return;

        _sharedState = SharedPressState.Orbiting;
        host.Session.Input.SetMouseButton(press.Button, true);
    }

    /// <summary>
    /// Finishes a shared Command+Orbit press on release. Returns true when this method handled the release (either suppressing it after an orbit
    /// drag or executing the deferred quick command click).
    /// </summary>
    internal bool SharedPointerUp(EngineButton button, bool allowClick = true)
    {
        if (_sharedPress is not { } press || press.Button != button) return false;

        var state = _sharedState;
        _sharedState = SharedPressState.Idle;
        _sharedPress = null;

        if (state == SharedPressState.Orbiting) return true;
        if (state == SharedPressState.Pending)
        {
            if (allowClick) host.Player.ExecuteSharedRightClick(press.Start, press.Shift, press.Ctrl, press.Alt);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Once a frame: a shared world press held still past <see cref="ContextMenuWindow.ContextHoldSeconds"/> opens the target's context menu if
    /// it has one, leaving empty ground pending so holding still before dragging still orbits.
    /// </summary>
    internal void UpdateSharedPress()
    {
        if (_sharedState != SharedPressState.Pending || _sharedPress is not { } press) return;
        if (Stopwatch.GetElapsedTime(press.Since).TotalSeconds < ContextMenuWindow.ContextHoldSeconds) return;
        if (!host.Player.TryOpenSharedContextMenu(press.Start, press.Ctrl, press.Alt)) return;

        _sharedState = SharedPressState.Suppressed;
    }

    /// <summary>
    /// Drops any active shared Command+Orbit press (focus loss, modal panel, loading cover).
    /// </summary>
    internal void CancelSharedPress()
    {
        if (_sharedState == SharedPressState.Orbiting && _sharedPress is { } press)
            host.Session.Input.SetMouseButton(press.Button, false);

        _sharedState = SharedPressState.Idle;
        _sharedPress = null;
    }

    #endregion
}
