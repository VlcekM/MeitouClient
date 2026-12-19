using System.Text;

namespace Meitou.Lua;

/// <summary>
/// Works around MoonSharp 3.0.0-beta.1 issue moonsharp-devs/moonsharp#263 (unmerged fix #280), where a bare <c>local x</c> / <c>local a, b</c>
/// declaration inside a generic <c>for ... in</c> loop holds the loop's hidden iterator values instead of <c>nil</c>. Only those loops show the
/// bug, but every bare local declaration in the chunk is rewritten to an explicit <c>= nil</c> initializer, in place: line numbers are kept,
/// while MoonSharp's error columns on a rewritten line shift by the inserted text.
/// </summary>
internal static class LuaLocalInitializer
{
    /// <summary>
    /// The keyword that opens a local declaration.
    /// </summary>
    const string LocalKeyword = "local";

    /// <summary>
    /// The keyword after <see cref="LocalKeyword"/> that makes a local function, which is never rewritten.
    /// </summary>
    const string FunctionKeyword = "function";

    /// <summary>
    /// Rewrites bare <c>local name[, name...]</c> statements in <paramref name="source"/> to <c>local name[, name...] = nil[, nil...]</c>,
    /// skipping strings and comments and preserving every newline.
    /// </summary>
    internal static string Rewrite(string source)
    {
        if (string.IsNullOrEmpty(source) || !source.Contains(LocalKeyword, StringComparison.Ordinal)) return source;

        List<(int At, int Names)> inserts = FindBareLocals(source);

        return inserts.Count == 0 ? source : InsertNils(source, inserts);
    }

    /// <summary>
    /// Where each bare local declaration of <paramref name="s"/> ends and how many names it declares, in source order.
    /// </summary>
    static List<(int At, int Names)> FindBareLocals(string s)
    {
        var inserts = new List<(int At, int Names)>();
        int i = 0;
        while (i < s.Length)
        {
            int skipped = SkipNonCode(s, i);
            if (skipped != i)
            {
                i = skipped;
                continue;
            }

            i = MatchKeyword(s, i, LocalKeyword) ? ScanLocal(s, i, inserts) : i + 1;
        }

        return inserts;
    }

    /// <summary>
    /// The position past the string, comment or long string starting at <paramref name="pos"/>; <paramref name="pos"/> itself when code starts there.
    /// </summary>
    static int SkipNonCode(string s, int pos)
    {
        char c = s[pos];
        if (c is '"' or '\'') return SkipShortString(s, pos);
        if (IsCommentStart(s, pos)) return SkipComment(s, pos);
        if (TryMatchLongBracket(s, pos, out int eqCount)) return SkipLongBracket(s, pos, eqCount);

        return pos;
    }

    /// <summary>
    /// Reads the local declaration whose keyword starts at <paramref name="start"/>, noting it in <paramref name="inserts"/> when it has no
    /// initializer; the position to scan on from.
    /// </summary>
    static int ScanLocal(string s, int start, List<(int At, int Names)> inserts)
    {
        int pos = SkipTrivia(s, start + LocalKeyword.Length);
        if (MatchKeyword(s, pos, FunctionKeyword)) return pos + FunctionKeyword.Length;
        if (!TryScanNameList(s, pos, out int nameCount, out int endOfNames)) return start + LocalKeyword.Length;

        if (!HasAssignment(s, endOfNames)) inserts.Add((endOfNames, nameCount));

        return endOfNames;
    }

    /// <summary>
    /// Whether an <c>=</c> (not <c>==</c>) follows the name list ending at <paramref name="endOfNames"/>, past whitespace and comments.
    /// </summary>
    static bool HasAssignment(string s, int endOfNames)
    {
        int after = SkipTrivia(s, endOfNames);
        if (after >= s.Length || s[after] != '=') return false;

        return after + 1 >= s.Length || s[after + 1] != '=';
    }

    /// <summary>
    /// <paramref name="s"/> with <c> = nil</c> and one <c>, nil</c> per further name inserted at each of <paramref name="inserts"/>.
    /// </summary>
    static string InsertNils(string s, List<(int At, int Names)> inserts)
    {
        var sb = new StringBuilder(s.Length + inserts.Count * 8);
        int copied = 0;
        foreach ((int at, int names) in inserts)
        {
            sb.Append(s, copied, at - copied);
            sb.Append(" = nil");
            for (int n = 1; n < names; n++) sb.Append(", nil");
            copied = at;
        }

        sb.Append(s, copied, s.Length - copied);

        return sb.ToString();
    }

    /// <summary>
    /// Whether <paramref name="c"/> may start a Lua name.
    /// </summary>
    static bool IsIdentStart(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';

    /// <summary>
    /// Whether <paramref name="c"/> may continue a Lua name.
    /// </summary>
    static bool IsIdentPart(char c) => IsIdentStart(c) || (c >= '0' && c <= '9');

    /// <summary>
    /// Whether the whole word <paramref name="kw"/> stands at <paramref name="pos"/> (not part of a longer name).
    /// </summary>
    static bool MatchKeyword(string s, int pos, string kw)
    {
        if (pos > 0 && IsIdentPart(s[pos - 1])) return false;
        if (pos + kw.Length > s.Length) return false;
        if (!s.AsSpan(pos, kw.Length).SequenceEqual(kw.AsSpan())) return false;

        int end = pos + kw.Length;

        return end >= s.Length || !IsIdentPart(s[end]);
    }

    /// <summary>
    /// Reads a comma-separated name list at <paramref name="pos"/>: how many names and where the last one ends; false when no well-formed list
    /// starts there.
    /// </summary>
    static bool TryScanNameList(string s, int pos, out int count, out int endOfNames)
    {
        count = 0;
        endOfNames = pos;
        int len = s.Length;
        if (pos >= len || !IsIdentStart(s[pos])) return false;

        while (true)
        {
            while (pos < len && IsIdentPart(s[pos])) pos++;
            count++;
            endOfNames = pos;

            int next = SkipTrivia(s, pos);
            if (next >= len || s[next] != ',') return true;

            pos = SkipTrivia(s, next + 1);
            if (pos >= len || !IsIdentStart(s[pos])) return false;
        }
    }

    /// <summary>
    /// The position past the whitespace and comments at <paramref name="pos"/>.
    /// </summary>
    static int SkipTrivia(string s, int pos)
    {
        while (pos < s.Length)
        {
            if (char.IsWhiteSpace(s[pos])) pos++;
            else if (IsCommentStart(s, pos)) pos = SkipComment(s, pos);
            else return pos;
        }

        return pos;
    }

    /// <summary>
    /// Whether a <c>--</c> comment starts at <paramref name="pos"/>.
    /// </summary>
    static bool IsCommentStart(string s, int pos) => s[pos] == '-' && pos + 1 < s.Length && s[pos + 1] == '-';

    /// <summary>
    /// The position past the quoted string starting at <paramref name="pos"/> (or the newline that cuts an unfinished one short).
    /// </summary>
    static int SkipShortString(string s, int pos)
    {
        char quote = s[pos++];
        while (pos < s.Length)
        {
            char c = s[pos++];
            if (c == '\\') pos = SkipEscape(s, pos);
            else if (c == quote || c == '\n') break;
        }

        return pos;
    }

    /// <summary>
    /// The position past the escape whose backslash ends before <paramref name="pos"/>: a line break (<c>\r\n</c> and <c>\n\r</c> count as one,
    /// as in Lua's lexer), <c>\z</c> with the whitespace after it, or one character.
    /// </summary>
    static int SkipEscape(string s, int pos)
    {
        if (pos >= s.Length) return pos;

        char c = s[pos];
        if (c is '\r' or '\n') return SkipLineBreak(s, pos);
        if (c == 'z') return SkipWhitespace(s, pos + 1);

        return pos + 1;
    }

    /// <summary>
    /// The position past the line break at <paramref name="pos"/>, taking a following <c>\r</c> / <c>\n</c> of the other kind with it.
    /// </summary>
    static int SkipLineBreak(string s, int pos)
    {
        char first = s[pos++];
        if (pos < s.Length && s[pos] is ('\r' or '\n') && s[pos] != first) pos++;

        return pos;
    }

    /// <summary>
    /// The position past the whitespace (line breaks included) at <paramref name="pos"/>.
    /// </summary>
    static int SkipWhitespace(string s, int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;

        return pos;
    }

    /// <summary>
    /// The position past the comment starting at <paramref name="pos"/>: a long comment's closing bracket, else the end of the line.
    /// </summary>
    static int SkipComment(string s, int pos)
    {
        pos += 2;
        if (TryMatchLongBracket(s, pos, out int eqCount)) return SkipLongBracket(s, pos, eqCount);

        int end = s.IndexOf('\n', pos);

        return end < 0 ? s.Length : end;
    }

    /// <summary>
    /// Whether an opening long bracket (<c>[[</c>, <c>[=[</c>, ...) starts at <paramref name="pos"/>, and its level.
    /// </summary>
    static bool TryMatchLongBracket(string s, int pos, out int eqCount)
    {
        eqCount = 0;
        if (pos >= s.Length || s[pos] != '[') return false;

        eqCount = CountEquals(s, pos + 1);
        int close = pos + 1 + eqCount;

        return close < s.Length && s[close] == '[';
    }

    /// <summary>
    /// The position past the closing long bracket of level <paramref name="eqCount"/> for the one opening at <paramref name="pos"/>; the end of
    /// the source when it is unclosed.
    /// </summary>
    static int SkipLongBracket(string s, int pos, int eqCount)
    {
        for (int p = pos + eqCount + 2; p < s.Length; p++)
        {
            if (s[p] != ']') continue;

            int eq = CountEquals(s, p + 1);
            int close = p + 1 + eq;
            if (eq == eqCount && close < s.Length && s[close] == ']') return close + 1;
        }

        return s.Length;
    }

    /// <summary>
    /// How many <c>=</c> follow one another from <paramref name="pos"/>.
    /// </summary>
    static int CountEquals(string s, int pos)
    {
        int p = pos;
        while (p < s.Length && s[p] == '=') p++;

        return p - pos;
    }
}
