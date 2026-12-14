namespace Meitou.Game.Rendering.Ui;

/// <summary>
/// Emoji in UI text (chat, names, mods' texts; Meitou's, not in the original): an emoji character the text's own font lacks is drawn from the
/// system's colour emoji font, in its colours, in both modes (<see cref="UiFontFallbacks.For(bool, int)"/>). There is no text shaping: a sequence
/// joined by a zero-width joiner draws as its emoji side by side, a skin tone is dropped, and a flag draws as its two letter symbols.
/// </summary>
internal static class UiEmoji
{
    /// <summary>
    /// The colour emoji font: Windows' Segoe UI Emoji, whose colour layers (COLR) FreeType draws. Null elsewhere: macOS's and most Linux
    /// systems' emoji fonts hold only colour bitmaps, which the UI fonts do not scale.
    /// </summary>
    public static readonly string? Font = FindFont();

    /// <summary>
    /// Whether <paramref name="codePoint"/> is one of the emoji the emoji font is asked for: the pictographs, emoticons, transport and symbol
    /// blocks (U+1F000-U+1FAFF), and the BMP's miscellaneous technical (U+2300-U+23FF), miscellaneous symbols and dingbats (U+2600-U+27BF) and
    /// miscellaneous symbols and arrows (U+2B00-U+2BFF), where a text font's own glyph still comes first.
    /// </summary>
    public static bool IsEmoji(int codePoint) =>
        codePoint is >= 0x1F000 and <= 0x1FAFF or >= 0x2300 and <= 0x23FF or >= 0x2600 and <= 0x27BF or >= 0x2B00 and <= 0x2BFF;

    /// <summary>
    /// Whether <paramref name="codePoint"/> only joins or restyles the emoji of a sequence and draws nothing itself: the zero-width joiner, the
    /// text and emoji variation selectors, the skin tone modifiers and the tag characters of subdivision flags.
    /// </summary>
    public static bool IsSequencePart(int codePoint) =>
        codePoint is 0x200D or 0xFE0E or 0xFE0F or >= 0x1F3FB and <= 0x1F3FF or >= 0xE0020 and <= 0xE007F;

    /// <summary>
    /// The colour emoji font file on this system; null where there is none this draws.
    /// </summary>
    static string? FindFont()
    {
        if (!OperatingSystem.IsWindows()) return null;

        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
        return File.Exists(path) ? path : null;
    }
}
