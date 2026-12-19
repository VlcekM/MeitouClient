using System.Globalization;
using System.Text;

namespace Meitou.Online;

/// <summary>
/// Makes the texts a stranger's server sends safe to store and draw: a server's name is shown to every player who opens the browser.
/// </summary>
public static class ServerText
{
    /// <summary>
    /// The longest server name, in characters.
    /// </summary>
    public const int MaxNameLength = 48;

    /// <summary>
    /// <paramref name="text"/> as a server name: control, format (bidirectional overrides, zero width), private use, unassigned and surrogate
    /// characters dropped, each run of white space one space, trimmed and cut to <see cref="MaxNameLength"/>. Markup a UI interprets is left for
    /// that UI to escape where it draws.
    /// </summary>
    public static string CleanName(string? text)
    {
        var name = new StringBuilder(MaxNameLength);
        bool space = false;
        foreach (char c in text ?? "")
        {
            if (name.Length >= MaxNameLength) break;

            if (char.IsWhiteSpace(c))
            {
                space = name.Length > 0;
                continue;
            }

            if (!IsShown(c)) continue;

            if (space) name.Append(' ');
            space = false;
            if (name.Length < MaxNameLength) name.Append(c);
        }

        return name.ToString();
    }

    /// <summary>
    /// <paramref name="text"/> as a version, mode or hash: its printable ASCII characters but the space, at most <paramref name="max"/>.
    /// </summary>
    public static string CleanToken(string? text, int max)
    {
        var token = new StringBuilder(max);
        foreach (char c in text ?? "")
        {
            if (token.Length >= max) break;
            if (c is > ' ' and < (char)127) token.Append(c);
        }

        return token.ToString();
    }

    /// <summary>
    /// Whether <paramref name="c"/> is a character a name keeps.
    /// </summary>
    static bool IsShown(char c) => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control
        or UnicodeCategory.Format
        or UnicodeCategory.Surrogate
        or UnicodeCategory.PrivateUse
        or UnicodeCategory.OtherNotAssigned
        or UnicodeCategory.LineSeparator
        or UnicodeCategory.ParagraphSeparator);
}
