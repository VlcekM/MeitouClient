namespace Meitou.Game.Host.Input;

/// <summary>
/// Keyboard keys as the engine names them (the host maps its windowing library's keys to these).
/// </summary>
public enum Key
{
    /// <summary>
    /// The letter key A.
    /// </summary>
    A,
    /// <summary>
    /// The letter key B.
    /// </summary>
    B,
    /// <summary>
    /// The letter key C.
    /// </summary>
    C,
    /// <summary>
    /// The letter key D.
    /// </summary>
    D,
    /// <summary>
    /// The letter key E.
    /// </summary>
    E,
    /// <summary>
    /// The letter key F.
    /// </summary>
    F,
    /// <summary>
    /// The letter key G.
    /// </summary>
    G,
    /// <summary>
    /// The letter key H.
    /// </summary>
    H,
    /// <summary>
    /// The letter key I.
    /// </summary>
    I,
    /// <summary>
    /// The letter key J.
    /// </summary>
    J,
    /// <summary>
    /// The letter key K.
    /// </summary>
    K,
    /// <summary>
    /// The letter key L.
    /// </summary>
    L,
    /// <summary>
    /// The letter key M.
    /// </summary>
    M,
    /// <summary>
    /// The letter key N.
    /// </summary>
    N,
    /// <summary>
    /// The letter key O.
    /// </summary>
    O,
    /// <summary>
    /// The letter key P.
    /// </summary>
    P,
    /// <summary>
    /// The letter key Q.
    /// </summary>
    Q,
    /// <summary>
    /// The letter key R.
    /// </summary>
    R,
    /// <summary>
    /// The letter key S.
    /// </summary>
    S,
    /// <summary>
    /// The letter key T.
    /// </summary>
    T,
    /// <summary>
    /// The letter key U.
    /// </summary>
    U,
    /// <summary>
    /// The letter key V.
    /// </summary>
    V,
    /// <summary>
    /// The letter key W.
    /// </summary>
    W,
    /// <summary>
    /// The letter key X.
    /// </summary>
    X,
    /// <summary>
    /// The letter key Y.
    /// </summary>
    Y,
    /// <summary>
    /// The letter key Z.
    /// </summary>
    Z,
    /// <summary>
    /// The digit 0 on the main keyboard row (not the keypad).
    /// </summary>
    D0,
    /// <summary>
    /// The digit 1 on the main keyboard row (not the keypad).
    /// </summary>
    D1,
    /// <summary>
    /// The digit 2 on the main keyboard row (not the keypad).
    /// </summary>
    D2,
    /// <summary>
    /// The digit 3 on the main keyboard row (not the keypad).
    /// </summary>
    D3,
    /// <summary>
    /// The digit 4 on the main keyboard row (not the keypad).
    /// </summary>
    D4,
    /// <summary>
    /// The digit 5 on the main keyboard row (not the keypad).
    /// </summary>
    D5,
    /// <summary>
    /// The digit 6 on the main keyboard row (not the keypad).
    /// </summary>
    D6,
    /// <summary>
    /// The digit 7 on the main keyboard row (not the keypad).
    /// </summary>
    D7,
    /// <summary>
    /// The digit 8 on the main keyboard row (not the keypad).
    /// </summary>
    D8,
    /// <summary>
    /// The digit 9 on the main keyboard row (not the keypad).
    /// </summary>
    D9,
    /// <summary>
    /// The function key F1.
    /// </summary>
    F1,
    /// <summary>
    /// The function key F2.
    /// </summary>
    F2,
    /// <summary>
    /// The function key F3.
    /// </summary>
    F3,
    /// <summary>
    /// The function key F4.
    /// </summary>
    F4,
    /// <summary>
    /// The function key F5.
    /// </summary>
    F5,
    /// <summary>
    /// The function key F6.
    /// </summary>
    F6,
    /// <summary>
    /// The function key F7.
    /// </summary>
    F7,
    /// <summary>
    /// The function key F8.
    /// </summary>
    F8,
    /// <summary>
    /// The function key F9.
    /// </summary>
    F9,
    /// <summary>
    /// The function key F10.
    /// </summary>
    F10,
    /// <summary>
    /// The function key F11.
    /// </summary>
    F11,
    /// <summary>
    /// The function key F12.
    /// </summary>
    F12,
    /// <summary>
    /// The left arrow key.
    /// </summary>
    Left,
    /// <summary>
    /// The right arrow key.
    /// </summary>
    Right,
    /// <summary>
    /// The up arrow key.
    /// </summary>
    Up,
    /// <summary>
    /// The down arrow key.
    /// </summary>
    Down,
    /// <summary>
    /// The space bar.
    /// </summary>
    Space,
    /// <summary>
    /// Enter (Return).
    /// </summary>
    Enter,
    /// <summary>
    /// Escape.
    /// </summary>
    Escape,
    /// <summary>
    /// Tab.
    /// </summary>
    Tab,
    /// <summary>
    /// Backspace.
    /// </summary>
    Backspace,
    /// <summary>
    /// Page Up.
    /// </summary>
    PageUp,
    /// <summary>
    /// Page Down.
    /// </summary>
    PageDown,
    /// <summary>
    /// Home.
    /// </summary>
    Home,
    /// <summary>
    /// End.
    /// </summary>
    End,
    /// <summary>
    /// Insert.
    /// </summary>
    Insert,
    /// <summary>
    /// Delete.
    /// </summary>
    Delete,
    /// <summary>
    /// The left Shift.
    /// </summary>
    LeftShift,
    /// <summary>
    /// The right Shift.
    /// </summary>
    RightShift,
    /// <summary>
    /// The left Ctrl.
    /// </summary>
    LeftControl,
    /// <summary>
    /// The right Ctrl.
    /// </summary>
    RightControl,
    /// <summary>
    /// The left Alt.
    /// </summary>
    LeftAlt,
    /// <summary>
    /// The right Alt.
    /// </summary>
    RightAlt,
    /// <summary>
    /// The ; key (US layout).
    /// </summary>
    Semicolon,
    /// <summary>
    /// The , key.
    /// </summary>
    Comma,
    /// <summary>
    /// The . key.
    /// </summary>
    Period,
    /// <summary>
    /// The - key on the main row.
    /// </summary>
    Minus,
    /// <summary>
    /// The = key (US layout).
    /// </summary>
    Equal,
    /// <summary>
    /// The / key (US layout).
    /// </summary>
    Slash,
    /// <summary>
    /// The \ key (US layout).
    /// </summary>
    Backslash,
    /// <summary>
    /// The ` key left of 1 (US layout).
    /// </summary>
    Grave,
    /// <summary>
    /// The [ key (US layout).
    /// </summary>
    LeftBracket,
    /// <summary>
    /// The ] key (US layout).
    /// </summary>
    RightBracket,
    /// <summary>
    /// The ' key (US layout).
    /// </summary>
    Apostrophe,
    /// <summary>
    /// Print Screen (SYSRQ in Kenshi's key names).
    /// </summary>
    PrintScreen,
    /// <summary>
    /// The numeric keypad's 0 (NUM0 in Kenshi's key names: the orders hotkeys, docs/game/ui-input.md section 4).
    /// </summary>
    Keypad0,
    /// <summary>
    /// The numeric keypad's 1 (NUM1 in Kenshi's key names: the orders hotkeys, docs/game/ui-input.md section 4).
    /// </summary>
    Keypad1,
    /// <summary>
    /// The numeric keypad's 2 (NUM2 in Kenshi's key names: the orders hotkeys, docs/game/ui-input.md section 4).
    /// </summary>
    Keypad2,
    /// <summary>
    /// The numeric keypad's 3 (NUM3 in Kenshi's key names: the orders hotkeys, docs/game/ui-input.md section 4).
    /// </summary>
    Keypad3,
    /// <summary>
    /// The numeric keypad's 4 (NUM4 in Kenshi's key names: the orders hotkeys, docs/game/ui-input.md section 4).
    /// </summary>
    Keypad4,
    /// <summary>
    /// The numeric keypad's 5 (NUM5 in Kenshi's key names: the orders hotkeys, docs/game/ui-input.md section 4).
    /// </summary>
    Keypad5,
    /// <summary>
    /// The numeric keypad's 6 (NUM6 in Kenshi's key names: the orders hotkeys, docs/game/ui-input.md section 4).
    /// </summary>
    Keypad6,
    /// <summary>
    /// The numeric keypad's 7 (NUM7 in Kenshi's key names: the orders hotkeys, docs/game/ui-input.md section 4).
    /// </summary>
    Keypad7,
    /// <summary>
    /// The numeric keypad's 8 (NUM8 in Kenshi's key names: the orders hotkeys, docs/game/ui-input.md section 4).
    /// </summary>
    Keypad8,
    /// <summary>
    /// The numeric keypad's 9 (NUM9 in Kenshi's key names: the orders hotkeys, docs/game/ui-input.md section 4).
    /// </summary>
    Keypad9,
    /// <summary>
    /// The numeric keypad's + (NUM+, the build map's second key for tilt, docs/game/ui-input.md section 4).
    /// </summary>
    KeypadAdd,
    /// <summary>
    /// The numeric keypad's - (NUM-, the build map's second key for tilt, docs/game/ui-input.md section 4).
    /// </summary>
    KeypadSubtract,
    /// <summary>
    /// The numeric keypad's / (NUM/), separate from the main slash key.
    /// </summary>
    KeypadDivide,
}

/// <summary>
/// Mouse buttons.
/// </summary>
public enum MouseButton
{
    /// <summary>
    /// The left button.
    /// </summary>
    Left,
    /// <summary>
    /// The right button.
    /// </summary>
    Right,
    /// <summary>
    /// The middle button (the wheel).
    /// </summary>
    Middle,
    /// <summary>
    /// The fourth button.
    /// </summary>
    Button4,
    /// <summary>
    /// The fifth button.
    /// </summary>
    Button5,
}

/// <summary>
/// The modifier keys a chord holds (<see cref="Binding.With"/>; docs/modding.md "Key actions"): either key of each.
/// </summary>
[Flags]
public enum KeyModifiers : byte
{
    /// <summary>
    /// No modifier: a plain binding, which fires whatever modifier is held.
    /// </summary>
    None = 0,
    /// <summary>
    /// Either Ctrl key.
    /// </summary>
    Ctrl = 1,
    /// <summary>
    /// Either Shift key.
    /// </summary>
    Shift = 2,
    /// <summary>
    /// Either Alt key.
    /// </summary>
    Alt = 4,
}

/// <summary>
/// One key or one mouse button an action can be bound to.
/// </summary>
public readonly record struct Binding
{
    /// <summary>
    /// The key or mouse button: below 0 a mouse button (-1 - button), 0 and up a key.
    /// </summary>
    readonly int _code;

    /// <summary>
    /// The modifiers a chord holds; none for a plain binding.
    /// </summary>
    readonly KeyModifiers _modifiers;

    /// <summary>
    /// The binding of an encoded key or button with <paramref name="modifiers"/>.
    /// </summary>
    Binding(int code, KeyModifiers modifiers = KeyModifiers.None)
    {
        _code = code;
        _modifiers = modifiers;
    }

    /// <summary>
    /// The binding of a key.
    /// </summary>
    public static Binding Of(Key key) => new((int)key);
    /// <summary>
    /// The binding of a mouse button.
    /// </summary>
    public static Binding Of(MouseButton button) => new(-1 - (int)button);
    /// <summary>
    /// A key as a binding.
    /// </summary>
    public static implicit operator Binding(Key key) => Of(key);
    /// <summary>
    /// A mouse button as a binding.
    /// </summary>
    public static implicit operator Binding(MouseButton button) => Of(button);

    /// <summary>
    /// This key as a chord with exactly <paramref name="modifiers"/> held (<see cref="KeyModifiers.None"/>: the plain key). Only a code mod's key
    /// action takes a chord; it is checked before the game's bindings (docs/modding.md "Key actions"). Throws for a mouse button or an undefined flag.
    /// </summary>
    public Binding With(KeyModifiers modifiers)
    {
        if (IsMouse) throw new InvalidOperationException("A chord is a key with modifiers, not a mouse button.");
        if ((modifiers & ~(KeyModifiers.Ctrl | KeyModifiers.Shift | KeyModifiers.Alt)) != 0) throw new ArgumentOutOfRangeException(nameof(modifiers));

        return new(_code, modifiers);
    }

    /// <summary>
    /// Whether the binding is a mouse button.
    /// </summary>
    public bool IsMouse => _code < 0;
    /// <summary>
    /// The key; throws for a mouse binding.
    /// </summary>
    public Key Key => IsMouse ? throw new InvalidOperationException("A mouse binding") : (Key)_code;
    /// <summary>
    /// The mouse button; throws for a key binding.
    /// </summary>
    public MouseButton Button => IsMouse ? (MouseButton)(-1 - _code) : throw new InvalidOperationException("A key binding");
    /// <summary>
    /// The modifiers a chord holds; <see cref="KeyModifiers.None"/> for a plain key or button.
    /// </summary>
    public KeyModifiers Modifiers => _modifiers;
    /// <summary>
    /// Whether the binding is a chord (a key with modifiers).
    /// </summary>
    public bool IsChord => _modifiers != KeyModifiers.None;
    /// <summary>
    /// The plain key or button without its modifiers.
    /// </summary>
    public Binding Plain => new(_code);

    /// <summary>
    /// "W", "Ctrl+Shift+P" for a chord, or "Mouse:Right" for a button (the form <see cref="InputBindings"/> reads from a config).
    /// </summary>
    public override string ToString() => IsMouse ? "Mouse:" + Button : Prefix(_modifiers) + Key;

    /// <summary>
    /// A short readable key label for player-facing UI (for example "T", "1", "Num 7", "Page Up", "Ctrl+T", or "Mouse Right").
    /// Separate from <see cref="ToString"/> (Meitou's config format) and <see cref="GameControls"/> (Kenshi's <c>controls.cfg</c> token names).
    /// </summary>
    public string DisplayName() =>
        IsMouse ? MouseLabel(Button) : DisplayPrefix(_modifiers) + (MacLabel(Key) ?? KeyboardLabels.Label(Key) ?? KeyLabel(Key));

    /// <summary>
    /// A chord's modifiers as the player reads them before its key. On macOS the keyboard's own symbols in Apple's order, nothing between
    /// them (⌃ Control, ⌥ Option, ⇧ Shift: "⌃⇧P"), drawn from a system font (<see cref="Rendering.Ui.UiFontFallbacks"/>); elsewhere as
    /// <see cref="Prefix"/> writes them.
    /// </summary>
    static string DisplayPrefix(KeyModifiers modifiers)
    {
        if (!OperatingSystem.IsMacOS()) return Prefix(modifiers);

        return ((modifiers & KeyModifiers.Ctrl) != 0 ? "\u2303" : "") + ((modifiers & KeyModifiers.Alt) != 0 ? "\u2325" : "")
            + ((modifiers & KeyModifiers.Shift) != 0 ? "\u21E7" : "");
    }

    /// <summary>
    /// The host takes Command as the editing modifier, in text fields and for undo and redo (the Metal host,
    /// <c>MetalGameLoop.TextHasKeys</c>): editing shortcuts are then shown with ⌘ (<see cref="EditChord"/>).
    /// </summary>
    public static bool CommandEdits { get; set; }

    /// <summary>
    /// A fixed shortcut as the player reads it, for a hint that is not a binding: <paramref name="modifiers"/> before <paramref name="key"/>
    /// ("Ctrl+Z"; on macOS "⌃Z").
    /// </summary>
    public static string DisplayChord(KeyModifiers modifiers, string key) => DisplayPrefix(modifiers) + key;

    /// <summary>
    /// An editing shortcut (a text field's, undo, redo) as the player reads it ("Ctrl+F"; "⌘F" where <see cref="CommandEdits"/>).
    /// </summary>
    public static string EditChord(string key) => CommandEdits ? "\u2318" + key : DisplayChord(KeyModifiers.Ctrl, key);

    /// <summary>
    /// A modifier key's own label on macOS, where Ctrl is Control and Alt is Option; null for any other key and on other systems.
    /// </summary>
    static string? MacLabel(Key key)
    {
        if (!OperatingSystem.IsMacOS()) return null;

        return key switch
        {
            Key.LeftControl => "Left Control",
            Key.RightControl => "Right Control",
            Key.LeftAlt => "Left Option",
            Key.RightAlt => "Right Option",
            _ => null,
        };
    }

    /// <summary>
    /// A mouse button's player-facing label ("Mouse Right", "Mouse 4").
    /// </summary>
    static string MouseLabel(MouseButton button) =>
        button switch
        {
            MouseButton.Left => "Mouse Left",
            MouseButton.Right => "Mouse Right",
            MouseButton.Middle => "Mouse Middle",
            MouseButton.Button4 => "Mouse 4",
            MouseButton.Button5 => "Mouse 5",
            _ => "Mouse " + button,
        };

    /// <summary>
    /// A key's player-facing label: digits and punctuation as their symbol, keypad keys as "Num 7", others spelt out ("Page Up").
    /// </summary>
    static string KeyLabel(Key key) =>
        key switch
        {
            Key.D0 => "0",
            Key.D1 => "1",
            Key.D2 => "2",
            Key.D3 => "3",
            Key.D4 => "4",
            Key.D5 => "5",
            Key.D6 => "6",
            Key.D7 => "7",
            Key.D8 => "8",
            Key.D9 => "9",
            Key.Keypad0 => "Num 0",
            Key.Keypad1 => "Num 1",
            Key.Keypad2 => "Num 2",
            Key.Keypad3 => "Num 3",
            Key.Keypad4 => "Num 4",
            Key.Keypad5 => "Num 5",
            Key.Keypad6 => "Num 6",
            Key.Keypad7 => "Num 7",
            Key.Keypad8 => "Num 8",
            Key.Keypad9 => "Num 9",
            Key.KeypadAdd => "Num +",
            Key.KeypadSubtract => "Num -",
            Key.KeypadDivide => "Num /",
            Key.PageUp => "Page Up",
            Key.PageDown => "Page Down",
            Key.PrintScreen => "Print Screen",
            Key.LeftShift => "Left Shift",
            Key.RightShift => "Right Shift",
            Key.LeftControl => "Left Ctrl",
            Key.RightControl => "Right Ctrl",
            Key.LeftAlt => "Left Alt",
            Key.RightAlt => "Right Alt",
            Key.Semicolon => ";",
            Key.Comma => ",",
            Key.Period => ".",
            Key.Minus => "-",
            Key.Equal => "=",
            Key.Slash => "/",
            Key.Backslash => "\\",
            Key.Grave => "`",
            Key.LeftBracket => "[",
            Key.RightBracket => "]",
            Key.Apostrophe => "'",
            _ => key.ToString(),
        };

    /// <summary>
    /// A chord's modifiers as written before its key, in the order Ctrl, Shift, Alt.
    /// </summary>
    static string Prefix(KeyModifiers modifiers) =>
        ((modifiers & KeyModifiers.Ctrl) != 0 ? "Ctrl+" : "") + ((modifiers & KeyModifiers.Shift) != 0 ? "Shift+" : "")
        + ((modifiers & KeyModifiers.Alt) != 0 ? "Alt+" : "");

    /// <summary>
    /// Reads a binding in the form <see cref="ToString"/> writes ("W", "Ctrl+Shift+P" with the modifiers in any order, "Mouse:Right"; case
    /// ignored); false for an unknown key, button or modifier.
    /// </summary>
    public static bool TryParse(string text, out Binding binding)
    {
        binding = default;
        var parts = text.Trim().Split('+', StringSplitOptions.TrimEntries);
        var modifiers = KeyModifiers.None;
        foreach (string part in parts[..^1])
        {
            if (ModifierOf(part) is not { } modifier) return false;
            modifiers |= modifier;
        }

        if (!TryParsePlain(parts[^1], out var plain) || (modifiers != KeyModifiers.None && plain.IsMouse)) return false;

        binding = modifiers == KeyModifiers.None ? plain : plain.With(modifiers);
        return true;
    }

    /// <summary>
    /// A modifier's name ("Ctrl" or "Control", "Shift", "Alt"; case ignored); null for another word.
    /// </summary>
    static KeyModifiers? ModifierOf(string name) => name.ToUpperInvariant() switch
    {
        "CTRL" or "CONTROL" => KeyModifiers.Ctrl,
        "SHIFT" => KeyModifiers.Shift,
        "ALT" => KeyModifiers.Alt,
        _ => null,
    };

    /// <summary>
    /// Reads one key or button ("W", "Mouse:Right").
    /// </summary>
    static bool TryParsePlain(string text, out Binding binding)
    {
        const string prefix = "Mouse:";
        if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<MouseButton>(text[prefix.Length..], true, out var b) && Enum.IsDefined(b))
            {
                binding = Of(b);
                return true;
            }
        }
        else if (Enum.TryParse<Key>(text, true, out var k) && Enum.IsDefined(k))
        {
            binding = Of(k);
            return true;
        }
        binding = default;
        return false;
    }
}
