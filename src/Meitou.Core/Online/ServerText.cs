using System.Globalization;
using System.Text;
using Meitou.Localisation;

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
    /// Formats when a server was last joined relative to <paramref name="nowUtc"/> (e.g. "Just now", "12m ago", "3h ago", "5d ago");
    /// a dash when never joined.
    /// </summary>
    public static string TimeAgo(DateTime? usedUtc, DateTime nowUtc, Func<string, object?[], string> translate)
    {
        if (usedUtc is not { } used) return "-";

        var age = nowUtc - used;
        if (age.TotalSeconds < 60) return translate(Loc.Mark("Just now"), []);
        if (age.TotalMinutes < 60) return translate(Loc.Mark("{1}m ago"), [(int)age.TotalMinutes]);
        if (age.TotalHours < 24) return translate(Loc.Mark("{1}h ago"), [(int)age.TotalHours]);
        if (age.TotalDays < 30) return translate(Loc.Mark("{1}d ago"), [(int)age.TotalDays]);
        if (age.TotalDays < 365) return translate(Loc.Mark("{1}mo ago"), [(int)(age.TotalDays / 30)]);

        return translate(Loc.Mark("{1}y ago"), [(int)(age.TotalDays / 365)]);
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
