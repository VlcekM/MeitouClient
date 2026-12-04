using System.Diagnostics;
using System.Globalization;

namespace Meitou.Benchmarks;

/// <summary>
/// Live console progress reporter for benchmark loading, warm-up and tick execution so long setup steps never sit silent.
/// </summary>
static class BenchProgress
{
    /// <summary>
    /// Runs <paramref name="work"/> while printing a live <c>[tag] label... done (X.X s)</c> line.
    /// </summary>
    public static T Step<T>(string tag, string label, Func<T> work)
    {
        WriteStart(tag, label);
        long start = Stopwatch.GetTimestamp();
        T result = work();
        WriteDone(Stopwatch.GetElapsedTime(start).TotalSeconds);
        return result;
    }

    /// <summary>
    /// Runs <paramref name="work"/> while printing a live <c>[tag] label... done (X.X s)</c> line.
    /// </summary>
    public static void Step(string tag, string label, Action work)
    {
        WriteStart(tag, label);
        long start = Stopwatch.GetTimestamp();
        work();
        WriteDone(Stopwatch.GetElapsedTime(start).TotalSeconds);
    }

    /// <summary>
    /// Updates an in-place progress line on interactive terminals (or prints a milestone line when output is redirected).
    /// </summary>
    public static void Update(string tag, string text)
    {
        string line = $"  [{tag,-5}] {text}";
        if (Console.IsOutputRedirected)
        {
            Console.WriteLine(line);
            return;
        }

        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.Write($"\r{line,-78}");
        Console.ResetColor();
        Console.Out.Flush();
    }

    /// <summary>
    /// Clears the in-place progress line on interactive terminals before printing the final report.
    /// </summary>
    public static void ClearLine()
    {
        if (Console.IsOutputRedirected) return;

        Console.Write($"\r{new string(' ', 78)}\r");
        Console.Out.Flush();
    }

    /// <summary>
    /// Writes the start of a timed step and flushes immediately.
    /// </summary>
    static void WriteStart(string tag, string label)
    {
        string prefix = $"  [{tag,-5}] {label,-44}";
        if (Console.IsOutputRedirected)
        {
            Console.Write(prefix);
            Console.Out.Flush();
            return;
        }

        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.Write(prefix);
        Console.ResetColor();
        Console.Out.Flush();
    }

    /// <summary>
    /// Finishes the current step line with its elapsed seconds.
    /// </summary>
    static void WriteDone(double seconds)
    {
        string suffix = string.Create(CultureInfo.InvariantCulture, $"done ({seconds:F1} s)");
        if (Console.IsOutputRedirected)
        {
            Console.WriteLine(suffix);
            return;
        }

        Console.ForegroundColor = ConsoleColor.DarkGreen;
        Console.WriteLine(suffix);
        Console.ResetColor();
        Console.Out.Flush();
    }
}
