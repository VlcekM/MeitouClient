using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Profiling;

/// <summary>
/// The play benchmark's per-frame diagnostics of the GI (<c>MEITOU_GI_DIAG=1</c>, docs/bench.md "Hub spin"): the camera, the traced scene's step,
/// counts and reasons, the render thread's time and Vulkan GPU spans of the GI's parts (<see cref="GiDiag"/>, <see cref="GiDiagText"/>), a row per
/// recorded frame, written as gi-diag.csv beside frames.csv after the run. GPU spans are timestamp pairs in the frame's own query arena, read a frame
/// ring later without waiting. Without the variable (or outside a play benchmark's frame) every call is a null check and nothing is recorded or
/// written. Render thread only.
/// </summary>
static class GiDiagnostics
{
    #region Frames

    /// <summary>
    /// Whether the run records the diagnostics (<c>MEITOU_GI_DIAG=1</c>).
    /// </summary>
    public static readonly bool Enabled = Environment.GetEnvironmentVariable("MEITOU_GI_DIAG") == "1";

    /// <summary>
    /// The gi stage's index in <see cref="StageClock.Names"/>.
    /// </summary>
    const int GiStage = 14;

    /// <summary>
    /// The numeric columns' CSV names.
    /// </summary>
    static readonly string[] Columns = Enum.GetNames<GiDiag>()
        .Take((int)GiDiag.Count)
        .Select(Snake)
        .ToArray();

    /// <summary>
    /// The text columns' CSV names.
    /// </summary>
    static readonly string[] TextColumns = Enum.GetNames<GiDiagText>()
        .Take((int)GiDiagText.Count)
        .Select(Snake)
        .ToArray();

    /// <summary>
    /// The frames recorded, by the play benchmark's frame index.
    /// </summary>
    static readonly List<Frame> Recorded = [];

    /// <summary>
    /// The frame being recorded; null between frames and without the variable.
    /// </summary>
    static Frame? s_current;

    /// <summary>
    /// Whether a frame is being recorded.
    /// </summary>
    public static bool Recording => s_current is not null;

    /// <summary>
    /// The stopwatch now while recording, else 0 (a <see cref="Lap"/> from 0 records nothing).
    /// </summary>
    public static long Now() => s_current is null ? 0 : Stopwatch.GetTimestamp();

    /// <summary>
    /// Adds the ms since <paramref name="since"/> to <paramref name="column"/>, and moves <paramref name="since"/> to now.
    /// </summary>
    public static void Lap(ref long since, GiDiag column)
    {
        if (s_current is not { } frame) return;

        long now = Stopwatch.GetTimestamp();
        if (since != 0) frame.Add(column, Stopwatch.GetElapsedTime(since, now).TotalMilliseconds);
        since = now;
    }

    /// <summary>
    /// Adds <paramref name="value"/> to the frame's <paramref name="column"/>.
    /// </summary>
    public static void Add(GiDiag column, double value) => s_current?.Add(column, value);

    /// <summary>
    /// Sets the frame's <paramref name="column"/>.
    /// </summary>
    public static void Set(GiDiag column, double value)
    {
        if (s_current is { } frame) frame.Values[(int)column] = value;
    }

    /// <summary>
    /// Adds <paramref name="text"/> to the frame's <paramref name="column"/> (nothing when null).
    /// </summary>
    public static void Note(GiDiagText column, string? text)
    {
        if (s_current is not { } frame || text is null) return;

        ref var held = ref frame.Texts[(int)column];
        held = held is null ? text : held + "+" + text;
    }

    /// <summary>
    /// The per-grid column of <paramref name="fine"/> (a fine grid's column) for terrain grid <paramref name="grid"/> (0 fine, 1 middle, 2 coarse).
    /// </summary>
    public static GiDiag Grid(GiDiag fine, int grid) => fine + grid;

    /// <summary>
    /// See <see cref="Grid(GiDiag, int)"/>.
    /// </summary>
    public static GiDiagText Grid(GiDiagText fine, int grid) => fine + grid;

    /// <summary>
    /// The drawn camera's yaw (radians) and eye.
    /// </summary>
    public static void Camera(float yaw, Vector3 eye)
    {
        if (s_current is null) return;

        float degrees = yaw * 180 / MathF.PI % 360;
        Set(GiDiag.YawDeg, degrees < 0 ? degrees + 360 : degrees);
        Set(GiDiag.EyeX, eye.X);
        Set(GiDiag.EyeY, eye.Y);
        Set(GiDiag.EyeZ, eye.Z);
    }

    /// <summary>
    /// Starts recording the play benchmark's frame <paramref name="index"/> of script segment <paramref name="segment"/> at bench time
    /// <paramref name="t"/>, after taking in the GPU spans that have come back.
    /// </summary>
    internal static void BeginFrame(int index, int segment, double t)
    {
        if (!Enabled) return;

        Collect();
        s_current = new Frame(index, segment, t);
        Recorded.Add(s_current);
    }

    /// <summary>
    /// Ends the frame being recorded, with the profiler's render-thread stage times <paramref name="cpuStages"/>.
    /// </summary>
    internal static void EndFrame(double[] cpuStages)
    {
        if (s_current is not { } frame) return;

        frame.Values[(int)GiDiag.CpuGi] = cpuStages[GiStage];
        frame.Values[(int)GiDiag.CpuLampShadows] = cpuStages[StageClock.LampShadows];
        s_current = null;
    }

    /// <summary>
    /// The profiler's GPU stage times of recorded frame <paramref name="tag"/>, frames later.
    /// </summary>
    internal static void GpuStages(long tag, double[] stages)
    {
        if (!Enabled || tag < 0 || tag >= Recorded.Count || Recorded[(int)tag].Index != tag) return;

        var frame = Recorded[(int)tag];
        frame.Values[(int)GiDiag.GpuGi] = stages[GiStage];
        frame.Values[(int)GiDiag.GpuLampShadows] = stages[StageClock.LampShadows];
    }

    /// <summary>
    /// Writes gi-diag.csv into <paramref name="dir"/>, segments named from <paramref name="segments"/>.
    /// </summary>
    internal static void Write(string dir, IReadOnlyList<string> segments)
    {
        if (!Enabled) return;

        Collect();
        var csv = new StringBuilder("frame,segment,t");
        foreach (var name in Columns) csv.Append(',').Append(name);
        foreach (var name in TextColumns) csv.Append(',').Append(name);
        csv.AppendLine();
        foreach (var frame in Recorded) AppendRow(csv, frame, segments);

        string path = Path.Combine(dir, "gi-diag.csv");
        File.WriteAllText(path, csv.ToString());
        Console.WriteLine($"bench     {Recorded.Count} GI diagnostic rows: {Path.GetFullPath(path)}");
    }

    /// <summary>
    /// One frame's row.
    /// </summary>
    static void AppendRow(StringBuilder csv, Frame frame, IReadOnlyList<string> segments)
    {
        var ci = CultureInfo.InvariantCulture;
        string segment = frame.Segment >= 0 && frame.Segment < segments.Count ? segments[frame.Segment] : "";
        csv.Append(ci, $"{frame.Index},{segment},{frame.T:0.000}");
        foreach (double value in frame.Values)
        {
            csv.Append(',');
            if (!double.IsNaN(value)) csv.Append(value.ToString("0.###", ci));
        }

        foreach (string? text in frame.Texts) csv.Append(',').Append(text);
        csv.AppendLine();
    }

    /// <summary>
    /// A PascalCase name in snake case.
    /// </summary>
    static string Snake(string name)
    {
        var text = new StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i])) text.Append('_');
            text.Append(char.ToLowerInvariant(name[i]));
        }

        return text.ToString();
    }

    /// <summary>
    /// One recorded frame.
    /// </summary>
    sealed class Frame(int index, int segment, double t)
    {
        /// <summary>
        /// The play benchmark's frame index (frames.csv's row) and its script segment.
        /// </summary>
        public readonly int Index = index, Segment = segment;

        /// <summary>
        /// The bench clock at the frame, seconds.
        /// </summary>
        public readonly double T = t;

        /// <summary>
        /// The numeric columns (NaN: empty).
        /// </summary>
        public readonly double[] Values = Enumerable.Repeat(double.NaN, (int)GiDiag.Count).ToArray();

        /// <summary>
        /// The text columns (null: empty).
        /// </summary>
        public readonly string?[] Texts = new string?[(int)GiDiagText.Count];

        /// <summary>
        /// Adds <paramref name="value"/> to <paramref name="column"/> (an empty one counts as 0).
        /// </summary>
        public void Add(GiDiag column, double value)
        {
            ref double held = ref Values[(int)column];
            held = double.IsNaN(held) ? value : held + value;
        }
    }

    #endregion

    #region GPU spans

    /// <summary>
    /// Frames after which a span whose timestamps never came back is dropped.
    /// </summary>
    const int MaxAge = 16;

    /// <summary>
    /// A GPU span's first timestamp (invalid: not recording, or no free query).
    /// </summary>
    public readonly record struct GpuSpan(QuerySlot Start)
    {
        /// <summary>
        /// Whether the span was started.
        /// </summary>
        public bool IsValid => Start.IsValid;
    }

    /// <summary>
    /// The spans whose timestamps have not come back yet: their frame, column, timestamps and context.
    /// </summary>
    static readonly List<(Frame Frame, GiDiag Column, QuerySlot Start, QuerySlot End, GpuContext Context)> Pending = [];

    /// <summary>
    /// Starts a GPU span: a timestamp into <paramref name="cmd"/>, or interleaved into the frame's commands without one.
    /// </summary>
    public static GpuSpan Begin(GpuContext? ctx, IGpuCommandList? cmd = null)
    {
        if (s_current is null || ctx is null) return default;

        return new GpuSpan(Stamp(ctx, cmd));
    }

    /// <summary>
    /// Ends <paramref name="span"/> with a timestamp as <see cref="Begin"/> takes it; its time goes to <paramref name="column"/> once read.
    /// </summary>
    public static void End(GpuContext? ctx, GpuSpan span, GiDiag column, IGpuCommandList? cmd = null)
    {
        if (s_current is not { } frame || ctx is null || !span.IsValid) return;

        var end = Stamp(ctx, cmd);
        if (end.IsValid) Pending.Add((frame, column, span.Start, end, ctx));
    }

    /// <summary>
    /// A timestamp from the frame's arena into <paramref name="cmd"/>, or interleaved without one; invalid when the arena is full.
    /// </summary>
    static QuerySlot Stamp(GpuContext ctx, IGpuCommandList? cmd)
    {
        var arena = ctx.Frame.Timestamps;
        var slot = arena.Allocate();
        if (!slot.IsValid) return slot;

        if (cmd is not null) cmd.Timestamp(arena, slot);
        else ctx.Interleave(list => list.Timestamp(arena, slot));
        return slot;
    }

    /// <summary>
    /// Takes in the spans whose timestamps have come back; drops those too old to.
    /// </summary>
    static void Collect()
    {
        int kept = 0;
        for (int i = 0; i < Pending.Count; i++)
        {
            var span = Pending[i];
            var arena = span.Context.Frame.Timestamps;
            if (arena.TryRead(span.Start, out ulong start) && arena.TryRead(span.End, out ulong end))
            {
                span.Frame.Add(span.Column, end >= start ? (end - start) / 1e6 : 0);
                continue;
            }

            if (span.Context.Frame.Number - span.Start.Frame < MaxAge) Pending[kept++] = span;
        }

        Pending.RemoveRange(kept, Pending.Count - kept);
    }

    #endregion
}
