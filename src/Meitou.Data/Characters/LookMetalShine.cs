using Meitou.Data.Fcs;

namespace Meitou.Data.Characters;

/// <summary>
/// How much of a robot body (RACE <c>is robot</c>: skeletons, a mod's mechanical race) is bare shining metal (Meitou; docs/characters.md "Character
/// editor", docs/character-renderer.md "Metal"): a BODY tab slider of the character editor, kept on the look record (CHARACTER_APPEARANCE) under
/// <see cref="Key"/>, which the original ignores. A look without it (an older save, a generated character) shines as every robot body did before.
/// </summary>
public static class LookMetalShine
{
    /// <summary>
    /// The look record's float key: the slider's value, <see cref="Min"/> to <see cref="Max"/>.
    /// </summary>
    public const string Key = "meitou metal shine";

    /// <summary>
    /// The slider's caption (translated where it is drawn).
    /// </summary>
    public const string Caption = "Metal shine";

    /// <summary>
    /// The slider's lowest value: no metal, the game's own gloss.
    /// </summary>
    public const int Min = 0;

    /// <summary>
    /// The slider's highest value: everything bare and grey is metal.
    /// </summary>
    public const int Max = 100;

    /// <summary>
    /// The value of a look without the key: the share of metal every robot body had before the slider.
    /// </summary>
    public const int Default = 65;

    /// <summary>
    /// Whether the editor shows the slider for a character of <paramref name="race"/>: a robot race.
    /// </summary>
    public static bool Shown(GameRecord race) => race.GetBool("is robot");

    /// <summary>
    /// The slider's value on <paramref name="look"/>, clamped; <see cref="Default"/> when the look has none or it is not finite.
    /// </summary>
    public static float Value(FcsRecord? look)
    {
        if (look is null || !look.Floats.TryGetValue(Key, out var v) || !float.IsFinite(v)) return Default;

        return Math.Clamp(v, Min, Max);
    }

    /// <summary>
    /// The share of a robot body's bare parts that is metal (0..1), as the character shader takes it.
    /// </summary>
    public static float Share(FcsRecord? look) => Value(look) / Max;

    /// <summary>
    /// The look's value clamped to the slider's range (one that is not finite: the default); a look without it is left without it.
    /// </summary>
    public static void Clamp(FcsRecord look)
    {
        if (look.Floats.ContainsKey(Key)) look.Floats[Key] = Value(look);
    }
}
