namespace Meitou.Simulation.Bodies;

/// <summary>
/// Bounded reuse of the short numbers and stat rows repeated across HUD publishes. No character or world is retained.
/// </summary>
internal static class HudReadouts
{
    /// <summary>
    /// Last number at each hash slot on this worker. The translated pattern and language distinguish formats after a language change.
    /// </summary>
    [ThreadStatic]
    static (string Pattern, GameLanguage Language, long Value, string Text)[]? s_numbers;

    /// <summary>
    /// Last immutable list by label on this worker. Labels here are fixed stat names.
    /// </summary>
    [ThreadStatic]
    static Dictionary<string, IReadOnlyList<StatReadout>>? s_rows;

    /// <summary>
    /// Integer keys occupy the signed 32-bit range.
    /// </summary>
    internal static string Number(string pattern, int value) => Format(pattern, value, value);

    /// <summary>
    /// Keep every floating-point bit including the sign of zero, with keys above the integer range.
    /// </summary>
    internal static string Number(string pattern, float value) => Format(pattern, (1L << 32) + BitConverter.SingleToUInt32Bits(value), value);

    /// <summary>
    /// Format only on a miss. Mods that replace message patterns keep their normal formatting path.
    /// </summary>
    static string Format<T>(string pattern, long key, T value) where T : struct
    {
        if (ShownText.Any) return Loc.Format(pattern, value);

        var numbers = s_numbers ??= new (string, GameLanguage, long, string)[256];
        ref var entry = ref numbers[HashCode.Combine(pattern, key) & (numbers.Length - 1)];
        var language = Loc.Language;
        if (entry.Value == key && ReferenceEquals(entry.Language, language) && entry.Pattern == pattern) return entry.Text;

        string text = Loc.Format(pattern, value);
        entry = (pattern, language, key, text);
        return text;
    }

    /// <summary>
    /// Compares the fully computed labels, values and emphasis before sharing a row. Published lists are never modified.
    /// </summary>
    internal static IReadOnlyList<StatReadout> Row(params ReadOnlySpan<StatReadout> values)
    {
        if (values.IsEmpty) return [];

        var rows = s_rows ??= new(StringComparer.Ordinal);
        string label = values[0].Label;
        if (rows.TryGetValue(label, out var held) && Matches(held, values)) return held;

        return rows[label] = Array.AsReadOnly(values.ToArray());
    }

    /// <summary>
    /// Compares the complete row since the same label can describe different skills.
    /// </summary>
    static bool Matches(IReadOnlyList<StatReadout> held, ReadOnlySpan<StatReadout> values)
    {
        if (held.Count != values.Length) return false;

        for (int i = 0; i < values.Length; i++)
        {
            if (held[i] != values[i]) return false;
        }

        return true;
    }
}
