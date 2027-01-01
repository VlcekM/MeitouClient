using System.Text;

namespace Meitou.Online;

/// <summary>
/// Shared checks for private requests and public bug descriptions, including scripts without word boundaries.
/// </summary>
public static class ReportText
{
    /// <summary>
    /// Ignore formatting and whitespace. Reject repeated characters, pasted keyboard filler and repeated short tokens.
    /// </summary>
    public static bool Meaningful(string value)
    {
        var letters = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune)) letters.Append(Rune.ToLowerInvariant(rune));
        }

        string clean = letters.ToString();
        if (clean.Length < 2 || clean is "asdf" or "qwerty" or "test" or "testing" or "idk" or "na" or "help" or "bug") return false;

        for (int length = 1; length <= Math.Min(6, clean.Length / 2); length++)
        {
            if (clean.Length % length != 0) continue;
            if (clean.AsSpan(length).SequenceEqual(clean.AsSpan(0, clean.Length - length))) return false;
        }

        return true;
    }
}
