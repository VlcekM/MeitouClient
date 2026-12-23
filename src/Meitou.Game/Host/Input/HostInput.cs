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
    internal bool CanUseLocalSaves() => host.Replica is null && !host.GameOptions.Server;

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
        else if (e.Widget is "OptionsButton" or "ExtrasButton") return ScreenActionRest.Options;
        else if (e.Widget == "ExitGameButton" || e.Action == "exit") return ScreenActionRest.Exit;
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
    /// Whether <paramref name="physical"/> is the Select or the Command button (<see cref="PlayerButton"/>): those are the interface's and the
    /// world's clicks, never a host action's.
    /// </summary>
    internal bool ClickButton(EngineButton physical) => PlayerButton(physical) is EngineButton.Left or EngineButton.Right;

    /// <summary>
    /// After a control tick, its game actions every loop takes: quicksave and quickload, the viewed floor's keys and the code mods' key actions.
    /// </summary>
    internal void TakeGameActions(ActionState actions)
    {
        TakeSaveActions(actions);

        if (actions.Pressed(InputAction.EditHud) && host.Player?.NativeMeitouHud == true) host.Player.HudComposer?.ToggleEditMode();
        if (actions.Pressed(InputAction.ToggleVoiceMute) && host.Player is { UiEditing: false } p) p.Voice.ToggleSelfMute();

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
        if (actions.Pressed(InputAction.QuickLoad)) host.Saves.QuickLoadRequested = true;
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
    /// A building ghost takes Ctrl or Alt mouse movement before the camera; both physical keys of each modifier work.
    /// </summary>
    internal bool BuildMouseHeld() => !host.Transitions.Covered && !host.PhotoLook && host.Player.Build.MouseAdjustmentAvailable
        && (Held(Key.LeftControl, Key.RightControl) || Held(Key.LeftAlt, Key.RightAlt));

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

    /// <summary>
    /// The button the interface sees for a physical one: the Select button is its left, the Command button its right (each falls back to its own
    /// default while unbound, so the interface stays reachable). Any other of the three, such as the Orbit button, is its middle (which the map pans
    /// with and which stops no click reaching the world under the interface); the extra buttons stay as they are.
    /// </summary>
    internal EngineButton PlayerButton(EngineButton physical)
    {
        var select = host.Session.Bindings.Get(InputAction.Select);
        var command = host.Session.Bindings.Get(InputAction.Command);
        if (select.Count == 0 ? physical == EngineButton.Left : select.Contains(Binding.Of(physical))) return EngineButton.Left;
        if (command.Count == 0 ? physical == EngineButton.Right : command.Contains(Binding.Of(physical))) return EngineButton.Right;
        return physical is EngineButton.Left or EngineButton.Right ? EngineButton.Middle : physical;
    }

    /// <summary>
    /// While the camera orbits the pointer stays where it was, as in the original: each movement turns the camera and the pointer is put back.
    /// </summary>
    internal void HoldPointer(Silk.NET.Input.IMouse mouse, Vector2 anchor)
    {
        mouse.Position = anchor;
        host.Session.Input.SetMousePosition(anchor.X, anchor.Y);
    }
}
