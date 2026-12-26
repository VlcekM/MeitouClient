using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Meitou.Translation;

/// <summary>
/// A text made ready for a machine translator (<see cref="IMachineTranslator"/>): an HTML fragment whose pieces that must come back unchanged
/// (placeholders, tokens, colour codes, mentions) are empty marker tags the services keep and never translate, with line breaks as
/// <c>&lt;br&gt;</c>; and the way back. The text's leading and trailing white space is kept aside, since services trim it.
/// </summary>
public sealed partial class TranslationShield
{
    /// <summary>
    /// The pieces of game text kept as they are: the game's and Meitou's placeholders (<c>{1}</c>), dialogue tokens (<c>/YOURNAME/</c>), colour
    /// codes (<c>#ff8800</c>), the interface's written line break (<c>\n</c>) and printf holes (<c>%s</c>, <c>%d</c>).
    /// </summary>
    [GeneratedRegex(@"\{\d+\}|/[A-Z][A-Z0-9_]*/|#[0-9A-Fa-f]{6}\b|\\n|%[sd]")]
    public static partial Regex GameTokens();

    /// <summary>
    /// The pieces of chat text kept as they are: a shout's leading <c>#</c>, a mention (<c>@name</c>) or an <c>http</c>/<c>https</c> link.
    /// </summary>
    [GeneratedRegex(@"^#|@\S+|https?://\S+")]
    public static partial Regex ChatTokens();

    /// <summary>
    /// A marker tag in a service's answer, however it wrote it back (<c>&lt;x i="3"/&gt;</c>, <c>&lt;x i="3"&gt;&lt;/x&gt;</c>, other spacing or
    /// quotes).
    /// </summary>
    [GeneratedRegex("""<x\s+i\s*=\s*["']?(\d+)["']?\s*(?:/>|>\s*</x\s*>)""", RegexOptions.IgnoreCase)]
    private static partial Regex Marker();

    /// <summary>
    /// A line break tag in a service's answer.
    /// </summary>
    [GeneratedRegex(@"\s*<br\s*/?>\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Break();

    /// <summary>
    /// The text to send, as an HTML fragment.
    /// </summary>
    public string Html { get; }

    /// <summary>
    /// The kept pieces, by their markers' numbers.
    /// </summary>
    readonly string[] _kept;

    /// <summary>
    /// The white space before and after the text.
    /// </summary>
    readonly string _before, _after;

    /// <summary>
    /// Whether the text has words to translate: not only kept pieces, digits, signs and white space.
    /// </summary>
    public bool HasWords { get; }

    /// <summary>
    /// <paramref name="text"/> with every match of <paramref name="keep"/> kept as it is (<see cref="GameTokens"/> for game text).
    /// </summary>
    public TranslationShield(string text, Regex keep)
    {
        string trimmed = text.Trim();
        int start = text.IndexOf(trimmed, StringComparison.Ordinal);
        _before = text[..start];
        _after = text[(start + trimmed.Length)..];

        var kept = new List<string>();
        var html = new StringBuilder(trimmed.Length + 16);
        int at = 0;
        foreach (Match match in keep.Matches(trimmed))
        {
            AppendText(html, trimmed[at..match.Index]);
            html.Append("<x i=\"").Append(kept.Count).Append("\"/>");
            kept.Add(match.Value);
            at = match.Index + match.Length;
        }

        AppendText(html, trimmed[at..]);
        Html = html.ToString();
        _kept = [.. kept];
        HasWords = keep.Replace(trimmed, " ").Any(char.IsLetter);
    }

    /// <summary>
    /// Appends <paramref name="text"/> to <paramref name="html"/> encoded, its line breaks as <c>&lt;br&gt;</c>.
    /// </summary>
    static void AppendText(StringBuilder html, string text)
    {
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) html.Append("<br>");
            html.Append(WebUtility.HtmlEncode(lines[i]));
        }
    }

    /// <summary>
    /// The service's answer <paramref name="html"/> made text again: markers back to their pieces, breaks to line breaks, entities decoded, the
    /// white space put back. Null when a marker went missing or came back twice, or a tag the shield did not write remains (the answer is not
    /// safe to show).
    /// </summary>
    public string? Restore(string html)
    {
        var seen = new bool[_kept.Length + 1];
        string text = Marker().Replace(html, m => Piece(m, seen));
        if (Array.IndexOf(seen, false, 0, _kept.Length) >= 0 || seen[_kept.Length]) return null;

        text = Break().Replace(text, "\n");
        if (text.Contains('<', StringComparison.Ordinal) && text.Contains('>', StringComparison.Ordinal)) return null;

        return _before + WebUtility.HtmlDecode(text).Trim() + _after;
    }

    /// <summary>
    /// The kept piece a marker stands for, encoded as the text around it is (decoding gives it back as it was); marks it in
    /// <paramref name="seen"/>, whose last slot is set for an unknown or repeated marker.
    /// </summary>
    string Piece(Match marker, bool[] seen)
    {
        if (!int.TryParse(marker.Groups[1].ValueSpan, out int index) || index >= _kept.Length || seen[index])
        {
            seen[^1] = true;
            return "";
        }

        seen[index] = true;
        return WebUtility.HtmlEncode(_kept[index]);
    }
}
