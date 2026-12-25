using System.Globalization;
using System.Text;
using Meitou.Game.Rendering.Profiling;

namespace Meitou.Game.DevTools.Benchmark;

/// <summary>
/// The F12 GI row's tails for the stationary and turning views, including peaks below the general stutter threshold.
/// </summary>
static class HubSpinReport
{
    /// <summary>
    /// Use the same stages as the collapsed profiler row.
    /// </summary>
    static readonly int[] Stages = FrameProfiler.Groups.Single(g => g.Name == "gi").Stages;

    /// <summary>
    /// Show the peak of each series with its frames.csv index. Metal has no per-stage GPU samples in a play benchmark.
    /// </summary>
    internal static void Append(StringBuilder text, IReadOnlyList<PlayBench.BenchFrame> frames)
    {
        text.Append("\n## The Hub — GI timings\n\nF12 GI is the sum of the stages below. Times in ms. "
            + "Peak frame is the row in frames.csv. Intervals end at the start of the peak frame and the next frame.\n\n"
            + "| segment | side | stage | p50 | p99 | max | peak frame | t (s) | interval | next interval | GPU total |\n"
            + "|---|---|---|---|---|---|---|---|---|---|---|\n");

        for (int s = 0; s < HubSpin.Timeline.Length; s++)
        {
            string segment = HubSpin.Timeline[s].Name;
            if (segment == BenchmarkSpec.SettleSegment) continue;

            var indices = Enumerable.Range(0, frames.Count)
                .Where(i => frames[i].Segment == s)
                .ToArray();

            AppendSide(text, frames, indices, segment, "CPU", f => f.Cpu);
            AppendSide(text, frames, indices, segment, "GPU", f => f.Gpu);
        }
    }

    /// <summary>
    /// Sum the group per frame before taking percentiles. Missing timestamps contribute no samples.
    /// </summary>
    static void AppendSide(StringBuilder text, IReadOnlyList<PlayBench.BenchFrame> frames, int[] indices, string segment, string side,
        Func<PlayBench.BenchFrame, double[]?> times)
    {
        AppendSeries("F12 GI", ms => Stages.Sum(k => ms[k]));
        foreach (int stage in Stages) AppendSeries(StageClock.Names[stage], ms => ms[stage]);

        void AppendSeries(string name, Func<double[], double> sample)
        {
            var values = new List<double>(indices.Length);
            int peak = -1;
            double max = double.NegativeInfinity;
            foreach (int i in indices)
            {
                if (times(frames[i]) is not { } ms) continue;

                double value = sample(ms);
                if (!double.IsFinite(value)) continue;

                values.Add(value);
                if (value <= max) continue;

                peak = i;
                max = value;
            }

            if (peak < 0) return;

            var ci = CultureInfo.InvariantCulture;
            var frame = frames[peak];
            string total = frame.GpuKnown ? frame.GpuTotal.ToString("0.00", ci) : "—";
            string next = peak + 1 < frames.Count ? frames[peak + 1].FrameMs.ToString("0.00", ci) : "—";
            text.Append(ci, $"| {segment} | {side} | {name} | {PlayBench.P(values, 0.5):0.000} | {PlayBench.P(values, 0.99):0.000} | "
                + $"{max:0.000} | {peak} | {frame.T:0.000} | {frame.FrameMs:0.00} | {next} | {total} |\n");
        }
    }
}
