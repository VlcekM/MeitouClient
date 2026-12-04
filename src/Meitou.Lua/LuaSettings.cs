namespace Meitou.Lua;

/// <summary>
/// One setting a Lua mod declares with <c>settings.register</c>: shown on Settings &gt; Mods (docs/modding.md "Lua settings").
/// </summary>
/// <param name="Key">The value's key, as <c>settings.get</c> and <c>settings.set</c> name it.</param>
/// <param name="Label">The row's name.</param>
/// <param name="Hint">The line under the label; empty for none.</param>
/// <param name="Default">The value before the player changes it: a bool, a double or a string.</param>
/// <param name="Min">A number's lowest value; NaN for the other kinds.</param>
/// <param name="Max">A number's highest value; NaN for the other kinds.</param>
/// <param name="Step">A number's step; 0 for a hundredth of the range.</param>
/// <param name="Options">A choice's options; empty for free text and the other kinds.</param>
public sealed record LuaSettingSpec(
    string Key,
    string Label,
    string Hint,
    object Default,
    double Min,
    double Max,
    double Step,
    IReadOnlyList<string> Options);

/// <summary>
/// The caps on a Lua mod's <c>settings</c>, checked before a value reaches the store.
/// </summary>
public static class LuaSettingLimits
{
    /// <summary>
    /// The most values (declared or not) one mod keeps, and the most settings it declares.
    /// </summary>
    public const int MaxValues = 64;

    /// <summary>
    /// The longest key: letters, digits, <c>_</c>, <c>-</c> and <c>.</c>.
    /// </summary>
    public const int MaxKeyLength = 64;

    /// <summary>
    /// The longest string value, label, hint or option.
    /// </summary>
    public const int MaxTextLength = 256;

    /// <summary>
    /// The most options one choice has.
    /// </summary>
    public const int MaxOptions = 32;

    /// <summary>
    /// Whether <paramref name="key"/> is a key a mod may use: 1 to <see cref="MaxKeyLength"/> letters, digits, <c>_</c>, <c>-</c> or <c>.</c>.
    /// </summary>
    public static bool IsKey(string key) =>
        key.Length is > 0 and <= MaxKeyLength && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    /// <summary>
    /// The refusal of a new value when the mod keeps <see cref="MaxValues"/> already.
    /// </summary>
    public const string TooManyValues = "too many values";

    /// <summary>
    /// The refusal of a value that is not of a declared setting's kind, or not one of its options.
    /// </summary>
    public static string NotAValue(string key) => "not a value of setting '" + key + "'";
}

/// <summary>
/// Where a Lua mod's <c>settings</c> values live: the game keeps them with the code mods' settings, scoped to the mod.
/// </summary>
public interface ILuaSettingsStore
{
    /// <summary>
    /// The mod's value under <paramref name="key"/> (a bool, a double or a string); null when it has none.
    /// </summary>
    object? Get(string modId, string key);

    /// <summary>
    /// Sets the mod's value under <paramref name="key"/> (a declared setting's clamped as its row does); null when set, otherwise why not.
    /// </summary>
    string? Set(string modId, string key, object value);

    /// <summary>
    /// Shows the mod's declared settings as its group on Settings &gt; Mods, in place of any it declared before; null when shown, otherwise why not.
    /// </summary>
    string? Register(string modId, IReadOnlyList<LuaSettingSpec> specs);
}
