using System.Globalization;
using System.Text;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Settings;

namespace Meitou.Game.DevTools;

/// <summary>
/// A sweep's results (docs/bench.md "Sweep"): sweep.csv with a row per measurement, attribution.csv with a row per attributed switch, and the
/// summary's tables of both, from the frames <see cref="PlayBench"/> recorded in each measurement's segments.
/// </summary>
sealed class SweepReport(PlaySweep sweep, Func<int, List<PlayBench.BenchFrame>> framesOf)
{
    #region Numbers

    /// <summary>
    /// One measurement's numbers: its frames' count, mean, median and p95 ms, the mean GPU total and render-thread total, the render thread's stages,
    /// and from the stage pass (Metal; the frames themselves on Vulkan) its frames, their mean ms, the GPU stages' sum and the stages.
    /// </summary>
    sealed record Stats(int Frames, double Mean, double P50, double P95, double GpuTotal, double Render, double[] Cpu, int StageFrames,
        double StageFrameMs, double StagesSum, double[] Gpu);

    /// <summary>
    /// The stats of each measurement, made once.
    /// </summary>
    readonly Dictionary<SweepMeasurement, Stats> _stats = [];

    /// <summary>
    /// <paramref name="m"/>'s stats.
    /// </summary>
    Stats Of(SweepMeasurement m)
    {
        if (_stats.TryGetValue(m, out var known)) return known;

        var frames = framesOf(m.FramesSegment);
        var ms = frames.Select(f => f.FrameMs).ToList();
        List<PlayBench.BenchFrame> stagePass = m.StagesSegment < 0 ? [] : framesOf(m.StagesSegment);
        var staged = (m.StagesSegment < 0 ? frames : stagePass).Where(f => f.Gpu is not null).Select(f => f.Gpu!).ToList();
        var stats = new Stats(frames.Count, Mean(ms), PlayBench.P(ms, 0.5), PlayBench.P(ms, 0.95),
            Mean(frames.Where(f => f.GpuKnown).Select(f => f.GpuTotal)), Mean(frames.Select(f => f.Cpu.Sum())), Means(frames.Select(f => f.Cpu)),
            staged.Count, Mean(stagePass.Select(f => f.FrameMs)), Mean(staged.Select(g => g.Sum())), Means(staged));
        _stats[m] = stats;
        return stats;
    }

    /// <summary>
    /// The mean of <paramref name="values"/>; NaN when there are none.
    /// </summary>
    static double Mean(IEnumerable<double> values)
    {
        var list = values.Where(double.IsFinite).ToList();
        return list.Count == 0 ? double.NaN : list.Average();
    }

    /// <summary>
    /// The mean of each stage over <paramref name="rows"/> (<see cref="StageClock.Names"/>); NaN where no row has it.
    /// </summary>
    static double[] Means(IEnumerable<double[]> rows)
    {
        var list = rows.ToList();
        return [.. Enumerable.Range(0, StageClock.Names.Length).Select(s => Mean(list.Where(r => s < r.Length).Select(r => r[s])))];
    }

    /// <summary>
    /// An attributed switch's cost, on minus off, of <paramref name="pick"/>: the mean of the two measurements at the tier's value against the
    /// flipped one; and the error, the two measurements' difference.
    /// </summary>
    (double Cost, double Error) Cost((SweepMeasurement Before, SweepMeasurement Flipped, SweepMeasurement After) a, Func<Stats, double> pick)
    {
        double before = pick(Of(a.Before)), flipped = pick(Of(a.Flipped)), after = pick(Of(a.After));
        double tierValue = (before + after) / 2;
        return (a.Flipped.On == true ? flipped - tierValue : tierValue - flipped, Math.Abs(after - before));
    }

    #endregion

    #region Files

    /// <summary>
    /// Writes sweep.csv and attribution.csv into <paramref name="dir"/>; the summary's sweep section, the script's <paramref name="seconds"/> named.
    /// </summary>
    internal string Write(string dir, double seconds)
    {
        File.WriteAllText(Path.Combine(dir, "sweep.csv"), MeasurementsCsv());
        File.WriteAllText(Path.Combine(dir, "attribution.csv"), AttributionCsv());
        return Summary(seconds);
    }

    /// <summary>
    /// sweep.csv: a row per measurement.
    /// </summary>
    string MeasurementsCsv()
    {
        var ci = CultureInfo.InvariantCulture;
        var stages = StageClock.Names;
        var csv = new StringBuilder("n,tier,view,switch,state,flipped,tier_read,frames,frame_ms_mean,frame_ms_p50,frame_ms_p95,gpu_total_ms,render_ms,"
            + "settle_s,timed_out,busy,stage_frames,stage_frame_ms,gpu_stages_ms");
        foreach (var s in stages) csv.Append(",cpu_").Append(s);
        foreach (var s in stages) csv.Append(",gpu_").Append(s);
        csv.AppendLine();
        for (int i = 0; i < sweep.Measurements.Count; i++)
        {
            var m = sweep.Measurements[i];
            var st = Of(m);
            string state = m.On is { } on ? (on ? "on" : "off") : "";
            csv.Append(ci, $"{i},{QualityTiers.PresetNames[m.Tier]},{Quote(m.View.Name)},{Quote(m.Switch ?? "")},{state},{(m.Flipped ? 1 : 0)},")
                .Append(ci, $"{m.TierRead},{st.Frames},{N(st.Mean)},{N(st.P50)},{N(st.P95)},{N(st.GpuTotal)},{N(st.Render)},{m.SettleSeconds:0.0},")
                .Append(ci, $"{(m.TimedOut ? 1 : 0)},{Quote(m.Busy)},{st.StageFrames},{N(st.StageFrameMs)},{N(st.StagesSum)}");
            foreach (var v in st.Cpu) csv.Append(',').Append(N(v));
            foreach (var v in st.Gpu) csv.Append(',').Append(N(v));
            csv.AppendLine();
        }

        return csv.ToString();
    }

    /// <summary>
    /// attribution.csv: a row per attributed switch, its cost and error in frame ms, GPU ms and each GPU stage.
    /// </summary>
    string AttributionCsv()
    {
        var csv = new StringBuilder("switch,tier,view,tier_value,measurements,frame_ms,frame_ms_err,gpu_total_ms,gpu_total_ms_err,gpu_stages_ms,"
            + "gpu_stages_ms_err");
        foreach (var s in StageClock.Names) csv.Append(",gpu_").Append(s).Append(",gpu_").Append(s).Append("_err");
        csv.AppendLine();
        foreach (var a in sweep.Attributions)
        {
            string tierValue = a.Flipped.On == true ? "off" : "on";
            csv.Append(CultureInfo.InvariantCulture, $"{Quote(a.Flipped.Switch!)},{QualityTiers.PresetNames[a.Flipped.Tier]},{Quote(a.Flipped.View.Name)},")
                .Append(CultureInfo.InvariantCulture, $"{tierValue},{Index(a.Before)} {Index(a.Flipped)} {Index(a.After)}");
            AppendCost(csv, a, s => s.Mean);
            AppendCost(csv, a, s => s.GpuTotal);
            AppendCost(csv, a, s => s.StagesSum);
            for (int k = 0; k < StageClock.Names.Length; k++)
            {
                int stage = k;
                AppendCost(csv, a, s => s.Gpu[stage]);
            }

            csv.AppendLine();
        }

        return csv.ToString();
    }

    /// <summary>
    /// Appends the cost and error of <paramref name="pick"/> as two cells.
    /// </summary>
    void AppendCost(StringBuilder csv, (SweepMeasurement Before, SweepMeasurement Flipped, SweepMeasurement After) a, Func<Stats, double> pick)
    {
        var (cost, error) = Cost(a, pick);
        csv.Append(',').Append(N(cost)).Append(',').Append(N(error));
    }

    /// <summary>
    /// <paramref name="m"/>'s row number in sweep.csv.
    /// </summary>
    int Index(SweepMeasurement m) => sweep.Measurements.ToList().IndexOf(m);

    /// <summary>
    /// A cell of milliseconds (empty when unknown).
    /// </summary>
    static string N(double v) => double.IsFinite(v) ? v.ToString("0.000", CultureInfo.InvariantCulture) : "";

    /// <summary>
    /// A text cell, quoted when it holds a comma or a quote.
    /// </summary>
    static string Quote(string text) => text.Contains(',') || text.Contains('"') ? $"\"{text.Replace("\"", "\"\"")}\"" : text;

    #endregion

    #region Summary

    /// <summary>
    /// The summary's sweep section: the run's conditions, the measurements' table and the switches' costs.
    /// </summary>
    string Summary(double seconds)
    {
        var f = sweep.File;
        var ci = CultureInfo.InvariantCulture;
        var s = f.Settle;
        int timedOut = sweep.Measurements.Count(m => m.TimedOut);
        string sun = f.Hour is { } hour ? string.Create(ci, $"the sun held at {hour:0.##} h") : "the sun on the game clock";
        var sb = new StringBuilder("# Sweep\n\n");
        sb.Append(ci, $"{sweep.Measurements.Count} measurements in {seconds:0} s of script, {f.Frames} frames each, {sun}; settled: at least ")
            .Append(ci, $"{s.MinSeconds:0.#} s, {Math.Max(s.QuietFrames, 2 * s.WindowFrames)} quiet frames, two {s.WindowFrames}-frame means within ")
            .Append(ci, $"{s.Tolerance:P1}, at most {s.TimeoutSeconds:0} s ({timedOut} timed out).\n\n");
        MeasurementTable(sb);
        AttributionTable(sb);
        return sb.Append('\n').ToString();
    }

    /// <summary>
    /// The measurements' table: frame times, GPU and render-thread totals, the largest GPU stages, the settle.
    /// </summary>
    void MeasurementTable(StringBuilder sb)
    {
        var ci = CultureInfo.InvariantCulture;
        sb.Append("| # | tier | view | switch | frame ms mean | p50 | p95 | GPU ms | render ms | GPU stages (sum: largest) | settle s |\n")
            .Append("|---|---|---|---|---|---|---|---|---|---|---|\n");
        for (int i = 0; i < sweep.Measurements.Count; i++)
        {
            var m = sweep.Measurements[i];
            var st = Of(m);
            string sw = m.Switch is null ? "" : $"{m.Switch} {(m.On == true ? "on" : "off")}";
            string tier = m.TierRead == QualityTiers.PresetNames[m.Tier] ? m.TierRead : $"{QualityTiers.PresetNames[m.Tier]} (reads {m.TierRead})";
            string settle = m.TimedOut ? $"**timed out** ({m.Busy})" : string.Create(ci, $"{m.SettleSeconds:0.0}");
            sb.Append(ci, $"| {i} | {tier} | {m.View.Name} | {sw} | {st.Mean:0.00} | {st.P50:0.00} | {st.P95:0.00} | {st.GpuTotal:0.00} | ")
                .Append(ci, $"{st.Render:0.00} | {st.StagesSum:0.00}: {LargestStages(st.Gpu, 4)} | {settle} |\n");
        }
    }

    /// <summary>
    /// The switches' table: cost (on minus off) ± error in frame ms, GPU ms and the stages, and the stages that changed most.
    /// </summary>
    void AttributionTable(StringBuilder sb)
    {
        if (sweep.Attributions.Count == 0) return;

        sb.Append("\n## Switch attribution\n\nCost = on minus off: the mean of the two measurements at the tier's value against the flipped one, ")
            .Append("± the difference of those two.\n\n")
            .Append("| switch | tier | view | tier value | frame ms | GPU ms | GPU stages ms | largest stage changes |\n")
            .Append("|---|---|---|---|---|---|---|---|\n");
        foreach (var a in sweep.Attributions)
        {
            string tierValue = a.Flipped.On == true ? "off" : "on";
            var stages = Enumerable.Range(0, StageClock.Names.Length)
                .Select(k => (Name: StageClock.Names[k], Cost: Cost(a, s => s.Gpu[k])))
                .Where(x => double.IsFinite(x.Cost.Cost))
                .OrderByDescending(x => Math.Abs(x.Cost.Cost))
                .Take(3)
                .Select(x => $"{x.Name} {Signed(x.Cost)}");
            sb.Append(CultureInfo.InvariantCulture, $"| {a.Flipped.Switch} | {QualityTiers.PresetNames[a.Flipped.Tier]} | {a.Flipped.View.Name} | ")
                .Append(CultureInfo.InvariantCulture, $"{tierValue} | {Signed(Cost(a, s => s.Mean))} | {Signed(Cost(a, s => s.GpuTotal))} | ")
                .Append(CultureInfo.InvariantCulture, $"{Signed(Cost(a, s => s.StagesSum))} | {string.Join(", ", stages)} |\n");
        }
    }

    /// <summary>
    /// The <paramref name="n"/> largest GPU stages of <paramref name="gpu"/>.
    /// </summary>
    static string LargestStages(double[] gpu, int n) => string.Join(", ", Enumerable.Range(0, gpu.Length)
        .Where(k => double.IsFinite(gpu[k]))
        .OrderByDescending(k => gpu[k])
        .Take(n)
        .Select(k => string.Create(CultureInfo.InvariantCulture, $"{StageClock.Names[k]} {gpu[k]:0.00}")));

    /// <summary>
    /// A cost with its sign and error.
    /// </summary>
    static string Signed((double Cost, double Error) c) => string.Create(CultureInfo.InvariantCulture, $"{c.Cost:+0.00;-0.00} ± {c.Error:0.00}");

    #endregion
}
