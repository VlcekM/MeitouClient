using System.Globalization;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;

namespace Meitou.Game.Settings;

/// <summary>
/// The physical keyboard preview, independently of the active printable key labels.
/// </summary>
enum KeyboardLayoutMode
{
    /// <summary>
    /// Estimate the shape from the system region and active layout labels.
    /// </summary>
    Auto,
    /// <summary>
    /// American-style keyboard with a horizontal Enter key.
    /// </summary>
    Ansi,
    /// <summary>
    /// European-style keyboard with a tall Enter and an extra key beside Left Shift.
    /// </summary>
    Iso,
    /// <summary>
    /// Japanese-style keyboard with a shorter space bar and language keys.
    /// </summary>
    Jis,
}

/// <summary>
/// A physical preview key's position and size in key units; a null key is a disabled keycap without an engine binding.
/// </summary>
readonly record struct OverviewKey(Key? Key, float Column, int Row, float Width, float Height = 1, string? Caption = null);

/// <summary>
/// Full-size physical keyboard outlines. All three expose exactly the same engine bindings; extra physical keys are only illustrative.
/// </summary>
static class KeyboardOverviewLayout
{
    /// <summary>
    /// Width of the whole keyboard in key units (15 main, three navigation, four numeric, plus gaps).
    /// </summary>
    internal const float Width = 23.5f;

    /// <summary>
    /// Number of horizontal rows, including the function keys.
    /// </summary>
    internal const int Rows = 6;

    /// <summary>
    /// The three outlines in physical reading order.
    /// </summary>
    static readonly IReadOnlyList<OverviewKey> Ansi = Create(KeyboardLayoutMode.Ansi), Iso = Create(KeyboardLayoutMode.Iso),
        Jis = Create(KeyboardLayoutMode.Jis);

    /// <summary>
    /// Regions commonly using ISO keyboards; an estimate, not hardware detection.
    /// </summary>
    static readonly HashSet<string> IsoRegions = new(StringComparer.Ordinal)
    {
        "AL", "AT", "BA", "BE", "BG", "CH", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GB", "GR", "HR", "HU", "IE", "IS", "IT",
        "LI", "LT", "LU", "LV", "ME", "MK", "MT", "NL", "NO", "PL", "PT", "RO", "RS", "SE", "SI", "SK", "TR", "UA",
    };

    /// <summary>
    /// The configured mode, or the estimated physical shape when set to Auto. GLFW supplies names, not the physical form of the keyboard.
    /// </summary>
    internal static KeyboardLayoutMode Resolve(KeyboardLayoutMode mode)
    {
        if (mode is KeyboardLayoutMode.Ansi or KeyboardLayoutMode.Iso or KeyboardLayoutMode.Jis) return mode;

        string region = RegionInfo.CurrentRegion.TwoLetterISORegionName;
        if (region == "JP") return KeyboardLayoutMode.Jis;

        bool qwertz = KeyboardLabels.Label(Key.Y) == "Z" && KeyboardLabels.Label(Key.Z) == "Y";
        bool azerty = KeyboardLabels.Label(Key.Q) == "A" && KeyboardLabels.Label(Key.A) == "Q";
        return qwertz || azerty || IsoRegions.Contains(region) ? KeyboardLayoutMode.Iso : KeyboardLayoutMode.Ansi;
    }

    /// <summary>
    /// The chosen outline's keycaps, in physical reading order.
    /// </summary>
    internal static IReadOnlyList<OverviewKey> Keys(KeyboardLayoutMode shape) => shape switch
    {
        KeyboardLayoutMode.Iso => Iso,
        KeyboardLayoutMode.Jis => Jis,
        _ => Ansi,
    };

    /// <summary>
    /// One key's width in a row, usually one unit, with optional text for a disabled physical key.
    /// </summary>
    readonly record struct KeyWidth(Key? Key, float Width = 1, string? Caption = null)
    {
        /// <summary>
        /// A regular one-unit key.
        /// </summary>
        public static implicit operator KeyWidth(Key key) => new(key);
    }

    /// <summary>
    /// A physical key that Meitou does not expose as a binding.
    /// </summary>
    static KeyWidth Disabled(string? caption, float width = 1) => new(null, width, caption);

    /// <summary>
    /// Places adjacent keys in a numbered row, beginning at the given key-width offset.
    /// </summary>
    static void AddRow(List<OverviewKey> result, int row, float column, params KeyWidth[] keys)
    {
        foreach (var key in keys)
        {
            result.Add(new(key.Key, column, row, key.Width, Caption: key.Caption));
            column += key.Width;
        }
    }

    /// <summary>
    /// Lays out the main, navigation and keypad blocks.
    /// </summary>
    static IReadOnlyList<OverviewKey> Create(KeyboardLayoutMode shape)
    {
        var keys = new List<OverviewKey>();
        AddMainBlock(keys, shape);
        AddNavigationBlock(keys);
        AddKeypadBlock(keys);
        return keys;
    }

    /// <summary>
    /// The main keyboard block, including its function row.
    /// </summary>
    static void AddMainBlock(List<OverviewKey> keys, KeyboardLayoutMode shape)
    {
        AddRow(keys, 0, 0, Key.Escape);
        AddRow(keys, 0, 2, Key.F1, Key.F2, Key.F3, Key.F4);
        AddRow(keys, 0, 6.5f, Key.F5, Key.F6, Key.F7, Key.F8);
        AddRow(keys, 0, 11, Key.F9, Key.F10, Key.F11, Key.F12);
        AddRow(keys, 1, 0, Key.Grave, Key.D1, Key.D2, Key.D3, Key.D4, Key.D5, Key.D6, Key.D7, Key.D8, Key.D9, Key.D0,
            Key.Minus, Key.Equal);
        if (shape == KeyboardLayoutMode.Jis) AddRow(keys, 1, 13, Disabled("¥"), Key.Backspace);
        else AddRow(keys, 1, 13, new KeyWidth(Key.Backspace, 2));

        AddLetterRows(keys, shape);
        AddShiftRow(keys, shape);
        AddBottomRow(keys, shape);
    }

    /// <summary>
    /// ANSI places Backslash above Enter; ISO and JIS place it beside a tall Enter key instead.
    /// </summary>
    static void AddLetterRows(List<OverviewKey> keys, KeyboardLayoutMode shape)
    {
        AddRow(keys, 2, 0, new KeyWidth(Key.Tab, 1.5f), Key.Q, Key.W, Key.E, Key.R, Key.T, Key.Y, Key.U, Key.I, Key.O, Key.P,
            Key.LeftBracket, Key.RightBracket);
        AddRow(keys, 3, 0, Disabled("Caps Lock", 1.75f), Key.A, Key.S, Key.D, Key.F, Key.G, Key.H, Key.J, Key.K, Key.L,
            Key.Semicolon, Key.Apostrophe);

        if (shape == KeyboardLayoutMode.Ansi)
        {
            AddRow(keys, 2, 13.5f, new KeyWidth(Key.Backslash, 1.5f));
            AddRow(keys, 3, 12.75f, new KeyWidth(Key.Enter, 2.25f));
        }
        else
        {
            AddRow(keys, 3, 12.75f, Key.Backslash);
            keys.Add(new(Key.Enter, 13.75f, 2, 1.25f, 2));
        }
    }

    /// <summary>
    /// ISO has an additional key after the short left Shift; JIS has an additional key before the right Shift.
    /// </summary>
    static void AddShiftRow(List<OverviewKey> keys, KeyboardLayoutMode shape)
    {
        if (shape == KeyboardLayoutMode.Iso) AddRow(keys, 4, 0, new KeyWidth(Key.LeftShift, 1.25f), Disabled(null));
        else AddRow(keys, 4, 0, new KeyWidth(Key.LeftShift, 2.25f));

        AddRow(keys, 4, 2.25f, Key.Z, Key.X, Key.C, Key.V, Key.B, Key.N, Key.M, Key.Comma, Key.Period, Key.Slash);
        if (shape == KeyboardLayoutMode.Jis) AddRow(keys, 4, 12.25f, Disabled("ろ"), new KeyWidth(Key.RightShift, 1.75f));
        else AddRow(keys, 4, 12.25f, new KeyWidth(Key.RightShift, 2.75f));
    }

    /// <summary>
    /// The space bar and modifiers; JIS uses some of the space for conversion keys.
    /// </summary>
    static void AddBottomRow(List<OverviewKey> keys, KeyboardLayoutMode shape)
    {
        string system = OperatingSystem.IsMacOS() ? "Cmd" : OperatingSystem.IsWindows() ? "Win" : "Super";
        AddRow(keys, 5, 0, new KeyWidth(Key.LeftControl, 1.25f), Disabled(system, 1.25f), new KeyWidth(Key.LeftAlt, 1.25f));
        if (shape == KeyboardLayoutMode.Jis)
        {
            AddRow(keys, 5, 3.75f, Disabled("無変換", 1.25f), new KeyWidth(Key.Space, 3), Disabled("変換", 1.25f), Disabled("かな", 1.25f),
                new KeyWidth(Key.RightAlt, 1.25f), Disabled(system, 1.25f), Disabled("Menu"), Key.RightControl);
        }
        else
        {
            AddRow(keys, 5, 3.75f, new KeyWidth(Key.Space, 6.25f), new KeyWidth(Key.RightAlt, 1.25f), Disabled(system, 1.25f),
                Disabled("Menu", 1.25f), new KeyWidth(Key.RightControl, 1.25f));
        }
    }

    /// <summary>
    /// The navigation cluster and inverted-T arrow keys.
    /// </summary>
    static void AddNavigationBlock(List<OverviewKey> keys)
    {
        AddRow(keys, 0, 15.5f, Key.PrintScreen, Disabled("Scroll Lock"), Disabled("Pause"));
        AddRow(keys, 1, 15.5f, Key.Insert, Key.Home, Key.PageUp);
        AddRow(keys, 2, 15.5f, Key.Delete, Key.End, Key.PageDown);
        AddRow(keys, 4, 16.5f, Key.Up);
        AddRow(keys, 5, 15.5f, Key.Left, Key.Down, Key.Right);
    }

    /// <summary>
    /// The full numeric keypad, with non-bindable operators and a second Enter shown disabled.
    /// </summary>
    static void AddKeypadBlock(List<OverviewKey> keys)
    {
        AddRow(keys, 1, 19.5f, Disabled("Num Lock"), Key.KeypadDivide, Disabled("*"), Key.KeypadSubtract);
        AddRow(keys, 2, 19.5f, Key.Keypad7, Key.Keypad8, Key.Keypad9);
        AddRow(keys, 3, 19.5f, Key.Keypad4, Key.Keypad5, Key.Keypad6);
        keys.Add(new(Key.KeypadAdd, 22.5f, 2, 1, 2));
        AddRow(keys, 4, 19.5f, Key.Keypad1, Key.Keypad2, Key.Keypad3);
        AddRow(keys, 5, 19.5f, new KeyWidth(Key.Keypad0, 2), Disabled("."));
        keys.Add(new(null, 22.5f, 4, 1, 2, "Enter"));
    }
}
