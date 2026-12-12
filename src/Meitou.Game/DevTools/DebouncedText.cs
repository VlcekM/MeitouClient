using System.Diagnostics;

namespace Meitou.Game.DevTools;

/// <summary>
/// A search box's text that counts once the box has been quiet for <paramref name="delay"/> seconds (the debug windows' searches).
/// </summary>
sealed class DebouncedText(double delay)
{
    /// <summary>
    /// The text as last typed, and the typed text <see cref="Settled"/> was last taken from.
    /// </summary>
    string _typed = "", _settledFrom = "";

    /// <summary>
    /// When the box was last typed in (a <see cref="Stopwatch"/> timestamp).
    /// </summary>
    long _typedAt;

    /// <summary>
    /// The text that counts, trimmed.
    /// </summary>
    internal string Settled { get; private set; } = "";

    /// <summary>
    /// The box was typed in: <paramref name="text"/> is its text now.
    /// </summary>
    internal void Type(string text) => (_typed, _typedAt) = (text, Stopwatch.GetTimestamp());

    /// <summary>
    /// Every frame: takes the typed text once the box has been quiet long enough. True when <see cref="Settled"/> was taken again.
    /// </summary>
    internal bool Settle()
    {
        if (_typed == _settledFrom || Stopwatch.GetElapsedTime(_typedAt).TotalSeconds < delay) return false;

        _settledFrom = _typed;
        Settled = _typed.Trim();
        return true;
    }

    /// <summary>
    /// Empties the text at once.
    /// </summary>
    internal void Clear() => (_typed, _settledFrom, Settled) = ("", "", "");
}
