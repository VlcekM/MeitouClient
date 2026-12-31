namespace Meitou.Modding;

/// <summary>
/// A mod's tutorial in the Tutorials window (F1, <see cref="ModContext.AddTutorial"/>, docs/modding.md "Tutorials"): a title and its pages,
/// written in English and shown through the mod's translations.
/// </summary>
public sealed class ModTutorial
{
    /// <summary>
    /// Shows a text of the mod's in the game's language (<see cref="ModContext.Tr(string)"/>).
    /// </summary>
    readonly Func<string, string> _translate;

    /// <summary>
    /// A tutorial of mod <paramref name="mod"/>, its texts shown through <paramref name="translate"/>.
    /// </summary>
    internal ModTutorial(string mod, string title, string[] pages, Func<string, string> translate)
    {
        Mod = mod;
        Title = title;
        Pages = pages;
        _translate = translate;
    }

    /// <summary>
    /// The id of the mod that added it.
    /// </summary>
    public string Mod { get; }

    /// <summary>
    /// The title as written, the window's row caption.
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// The pages as written, in order.
    /// </summary>
    public IReadOnlyList<string> Pages { get; }

    /// <summary>
    /// Its row in the Tutorials window, after the game's own tutorials and the earlier mods' (the <see cref="ScreenTarget.Tab"/> that opens
    /// <see cref="ModScreen.Tutorials"/> on it); -1 until the mod's registrations are taken.
    /// </summary>
    public int Row { get; internal set; } = -1;

    /// <summary>
    /// <paramref name="english"/>, one of its texts, in the game's language.
    /// </summary>
    internal string Translate(string english) => _translate(english);
}
