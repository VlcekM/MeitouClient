using System.Globalization;
using System.Text;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The <see cref="ActionLog"/>'s count of a character's repeating lines (<b>engine</b>): a line equal to the character's last one, or to the one
/// before it (two lines by turns), within <see cref="Window"/> ticks of its last line is counted instead of written, and the count is written as one
/// line when another line breaks the run or <see cref="Window"/> ticks after the run began. A character that starts the same task again every few
/// ticks would otherwise fill the file and push the other characters' lines out of it.
/// </summary>
sealed class ActionLogRepeats
{
    /// <summary>
    /// Ticks: a line counts as a repeat only this soon after the character's last one, and a count is written this long after its first line (10 s
    /// at 30 ticks a second), so a slow routine is written line by line and a count is never older than this.
    /// </summary>
    public const int Window = 300;

    /// <summary>
    /// A character's last two lines and the count of the repeats since they were written.
    /// </summary>
    struct Run
    {
        /// <summary>
        /// The character's last line and the one before it, without their stamps (null: none yet).
        /// </summary>
        public string? Last, Before;
        /// <summary>
        /// The lines counted instead of written since the last one written.
        /// </summary>
        public int Count;
        /// <summary>
        /// A counted line was the one before the last: the two lines repeat by turns.
        /// </summary>
        public bool ByTurns;
        /// <summary>
        /// The ticks of the first and the last counted line, and of the character's last line, written or counted.
        /// </summary>
        public long From, Until, Tick;
    }

    /// <summary>
    /// The run of each slot.
    /// </summary>
    Run[] _runs = [];

    /// <summary>
    /// Makes room for <paramref name="size"/> slots.
    /// </summary>
    public void Resize(int size)
    {
        if (_runs.Length < size) Array.Resize(ref _runs, size);
    }

    /// <summary>
    /// Forgets every slot's lines (another world).
    /// </summary>
    public void Clear() => Array.Clear(_runs);

    /// <summary>
    /// Forgets the slot's lines: its next line is written whatever it says.
    /// </summary>
    public void Forget(int slot) => _runs[slot] = default;

    /// <summary>
    /// Whether the slot has a count that waited <see cref="Window"/> ticks.
    /// </summary>
    public bool Due(int slot, long tick) => _runs[slot].Count > 0 && tick - _runs[slot].From >= Window;

    /// <summary>
    /// Counts <paramref name="line"/> when it repeats the slot's last line or the one before it within <see cref="Window"/> ticks of the last; false
    /// when it is news, to be written and kept (<see cref="Keep"/>).
    /// </summary>
    public bool Counts(int slot, StringBuilder line, long tick)
    {
        ref var run = ref _runs[slot];
        if (tick - run.Tick > Window) return false;

        bool same = run.Last is { } last && line.Equals(last.AsSpan());
        bool turn = !same && run.Before is { } before && line.Equals(before.AsSpan());
        if (!same && !turn) return false;

        if (turn)
        {
            (run.Last, run.Before) = (run.Before, run.Last);
            run.ByTurns = true;
        }

        if (run.Count++ == 0) run.From = tick;
        run.Until = tick;
        run.Tick = tick;
        return true;
    }

    /// <summary>
    /// Keeps a line just written as the slot's last.
    /// </summary>
    public void Keep(int slot, string line, long tick)
    {
        ref var run = ref _runs[slot];
        (run.Before, run.Last, run.Tick) = (run.Last, line, tick);
    }

    /// <summary>
    /// Appends the slot's count to <paramref name="line"/> and clears it: "its last line 12 more times, last at tick 4810", or for two lines by
    /// turns "its last two lines by turns, 12 more lines, last at tick 4810". False, nothing appended, when nothing was counted.
    /// </summary>
    public bool Take(int slot, StringBuilder line)
    {
        ref var run = ref _runs[slot];
        if (run.Count == 0) return false;

        string count = run.Count.ToString(CultureInfo.InvariantCulture);
        string unit = run.ByTurns ? " more line" : " more time";
        line.Append(run.ByTurns ? "its last two lines by turns, " : "its last line ").Append(count).Append(unit);
        if (run.Count > 1) line.Append('s');

        line.Append(", last at tick ").Append(run.Until.ToString(CultureInfo.InvariantCulture));
        run.Count = 0;
        run.ByTurns = false;
        return true;
    }
}
