using System.Diagnostics;
using System.Globalization;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The time left until an announced server stop (RCON <c>stop --in</c>, docs/dedicated-server.md "RCON"), in real time, and when the players are told.
/// </summary>
/// <param name="length">How long after now the server stops.</param>
/// <param name="reason">Why, as the operator typed it ("": not said).</param>
sealed class StopCountdown(TimeSpan length, string reason)
{
    /// <summary>
    /// The longest countdown, in minutes (a day).
    /// </summary>
    public const int MaxMinutes = 24 * 60;

    /// <summary>
    /// The seconds left at which the players are told again, the longest first.
    /// </summary>
    static readonly int[] Marks = [3600, 1800, 900, 600, 300, 120, 60, 30, 10];

    /// <summary>
    /// When the countdown began (a <see cref="Stopwatch"/> timestamp).
    /// </summary>
    readonly long _startedAt = Stopwatch.GetTimestamp();

    /// <summary>
    /// How many of <see cref="Marks"/> are passed; those not below the whole length are from the start, whose own announcement covers them.
    /// </summary>
    int _passed = Marks.Count(mark => mark >= length.TotalSeconds);

    /// <summary>
    /// The time left, never negative.
    /// </summary>
    TimeSpan Left => length - Stopwatch.GetElapsedTime(_startedAt) is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero;

    /// <summary>
    /// Whether the time is up.
    /// </summary>
    public bool Over => Left == TimeSpan.Zero;

    /// <summary>
    /// The time left as <c>h:mm:ss</c> or <c>m:ss</c>, rounded up to a second.
    /// </summary>
    public string LeftText
    {
        get
        {
            var left = TimeSpan.FromSeconds(Math.Ceiling(Left.TotalSeconds));
            return left.TotalHours >= 1
                ? string.Create(CultureInfo.InvariantCulture, $"{(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00}")
                : string.Create(CultureInfo.InvariantCulture, $"{left.Minutes}:{left.Seconds:00}");
        }
    }

    /// <summary>
    /// What the players are told now.
    /// </summary>
    public string Announcement => reason.Length > 0
        ? Loc.Tr("The server stops in {1}: {2}", LeftText, reason)
        : Loc.Tr("The server stops in {1}.", LeftText);

    /// <summary>
    /// Whether another of <see cref="Marks"/> was passed since the last call (several passed at once, over a long frame, count as one); none once
    /// the time is up.
    /// </summary>
    public bool TakeMark()
    {
        double left = Left.TotalSeconds;
        int passed = Marks.Count(mark => mark >= left);
        if (passed <= _passed) return false;

        _passed = passed;
        return left > 0;
    }
}
