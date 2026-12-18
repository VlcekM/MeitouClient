using System.Text;

namespace Meitou.Lua;

/// <summary>
/// Works around MoonSharp 3.0.0-beta.1 issue moonsharp-devs/moonsharp#263 (unmerged fix #280), where a bare <c>local x</c> / <c>local a, b</c>
/// declaration inside a generic <c>for ... in</c> loop holds the loop's hidden iterator values instead of <c>nil</c>. Rewrites bare local
/// declarations to explicit <c>= nil</c> initializers in place without shifting any line numbers.
/// </summary>
internal static class LuaLocalInitializer
{
    /// <summary>
    /// Rewrites bare <c>local name[, name...]</c> statements in <paramref name="source"/> to <c>local name[, name...] = nil[, nil...]</c>,
    /// skipping strings and comments and preserving every newline.
    /// </summary>
    internal static string Rewrite(string source)
    {
        if (string.IsNullOrEmpty(source) || !source.Contains("local", StringComparison.Ordinal)) return source;

        StringBuilder? sb = null;
        int copied = 0;
        int i = 0;
        int len = source.Length;

        while (i < len)
        {
            char c = source[i];

            // Short strings
            if (c is '"' or '\'')
            {
                i = SkipShortString(source, i);
                continue;
            }

            // Comments (-- or --[=[...]=])
            if (c == '-' && i + 1 < len && source[i + 1] == '-')
            {
                i = SkipComment(source, i);
                continue;
            }

            // Long strings ([=[...]=])
            if (c == '[' && TryMatchLongBracket(source, i, out int eqCount))
            {
                i = SkipLongBracket(source, i, eqCount);
                continue;
            }

            // Keyword 'local'
            if (c == 'l' && MatchKeyword(source, i, "local"))
            {
                int pos = SkipTrivia(source, i + 5);
                if (pos < len && MatchKeyword(source, pos, "function"))
                {
                    i = pos + 8;
                    continue;
                }

                if (TryScanNameList(source, pos, out int nameCount, out int endOfNames))
                {
                    int after = SkipTrivia(source, endOfNames);
                    bool hasAssign = after < len && source[after] == '=' && (after + 1 >= len || source[after + 1] != '=');
                    if (!hasAssign)
                    {
                        sb ??= new StringBuilder(source.Length + 64);
                        sb.Append(source, copied, endOfNames - copied);
                        sb.Append(" = nil");
                        for (int n = 1; n < nameCount; n++) sb.Append(", nil");
                        copied = endOfNames;
                    }

                    i = endOfNames;
                    continue;
                }
            }

            i++;
        }

        if (sb is null) return source;
        sb.Append(source, copied, len - copied);
        return sb.ToString();
    }

    static bool IsIdentStart(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';

    static bool IsIdentPart(char c) => IsIdentStart(c) || (c >= '0' && c <= '9');

    static bool MatchKeyword(string s, int pos, string kw)
    {
        if (pos > 0 && IsIdentPart(s[pos - 1])) return false;
        if (pos + kw.Length > s.Length) return false;
        if (!s.AsSpan(pos, kw.Length).SequenceEqual(kw.AsSpan())) return false;
        int end = pos + kw.Length;
        return end >= s.Length || !IsIdentPart(s[end]);
    }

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
            if (next < len && s[next] == ',')
            {
                pos = SkipTrivia(s, next + 1);
                if (pos >= len || !IsIdentStart(s[pos])) return false;
                continue;
            }

            return true;
        }
    }

    static int SkipTrivia(string s, int pos)
    {
        int len = s.Length;
        while (pos < len)
        {
            char c = s[pos];
            if (char.IsWhiteSpace(c)) { pos++; continue; }
            if (c == '-' && pos + 1 < len && s[pos + 1] == '-') { pos = SkipComment(s, pos); continue; }
            break;
        }

        return pos;
    }

    static int SkipShortString(string s, int pos)
    {
        char quote = s[pos++];
        int len = s.Length;
        while (pos < len)
        {
            char c = s[pos++];
            if (c == '\\' && pos < len) { pos++; continue; }
            if (c == quote || c == '\n') break;
        }

        return pos;
    }

    static int SkipComment(string s, int pos)
    {
        int len = s.Length;
        pos += 2; // skip --
        if (pos < len && s[pos] == '[' && TryMatchLongBracket(s, pos, out int eqCount))
            return SkipLongBracket(s, pos, eqCount);

        while (pos < len && s[pos] != '\n') pos++;
        return pos;
    }

    static bool TryMatchLongBracket(string s, int pos, out int eqCount)
    {
        eqCount = 0;
        int len = s.Length;
        if (pos >= len || s[pos] != '[') return false;
        int p = pos + 1;
        while (p < len && s[p] == '=') { eqCount++; p++; }
        return p < len && s[p] == '[';
    }

    static int SkipLongBracket(string s, int pos, int eqCount)
    {
        int len = s.Length;
        pos += eqCount + 2; // skip [==[
        while (pos < len)
        {
            if (s[pos] == ']')
            {
                int p = pos + 1;
                int eq = 0;
                while (p < len && s[p] == '=') { eq++; p++; }
                if (eq == eqCount && p < len && s[p] == ']') return p + 1;
            }

            pos++;
        }

        return len;
    }
}
