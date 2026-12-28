using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Meitou.Game.Rendering.Gi;

/// <summary>
/// The radiance cache's per-frame view block (<see cref="GiCacheShaders"/>' <c>View</c>), the same on both backends.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct GiCacheView
{
    /// <summary>
    /// The moving objects the cells know of, the nearest to the eye.
    /// </summary>
    public const int MaxMovers = 16;

    /// <summary>
    /// The eye (w the low target's divisor), the camera's axes, the depth's planes and the tangents, the low target's and the render size, and the
    /// cells' sizes and range.
    /// </summary>
    public Vector4 Eye, Right, Up, Back, Planes, Size, Cells;

    /// <summary>
    /// The frame (from 1), the age a cell is evicted at, the most frames between a settled cell's traces, the frames between any other's.
    /// </summary>
    public uint Frame, EvictAge, Longest, Stride;

    /// <summary>
    /// How many of <see cref="Movers"/> are set, lighting transition flags (bit 0: reset cached light, bit 1: fast lighting change), padded to a
    /// vector.
    /// </summary>
    public uint MoverCount, LightingFlags, Pad1, Pad2;

    /// <summary>
    /// The moving objects' spheres (xyz the centre, w the radius).
    /// </summary>
    public fixed float Movers[MaxMovers * 4];

    /// <summary>
    /// The frame's block for <paramref name="v"/> at <paramref name="pace"/>, with the nearest of the moving objects <paramref name="movers"/> and
    /// the probe update's lighting transition flags (<paramref name="lightingFast"/>, <paramref name="resetCache"/>).
    /// </summary>
    public static GiCacheView For(in GiCache.View v, GiCachePace pace, ReadOnlySpan<(Vector3 Centre, float Radius)> movers,
        bool lightingFast = false, bool resetCache = false)
    {
        var jitterNdc = new Vector2(2f * v.JitterPixels.X / Math.Max(v.FullWidth, 1), 2f * v.JitterPixels.Y / Math.Max(v.FullHeight, 1));
        var view = new GiCacheView
        {
            Eye = new Vector4(v.Eye, v.Divisor),
            Right = new Vector4(v.Right, jitterNdc.X), Up = new Vector4(v.Up, jitterNdc.Y), Back = new Vector4(v.Back, 0),
            Planes = new Vector4(v.Planes, v.Tan.X, v.Tan.Y),
            Size = new Vector4(v.Width, v.Height, v.FullWidth, v.FullHeight),
            Cells = new Vector4(GiCache.FinestCell, 2 * v.TanY / GiCache.CellsPerHeight, GiCache.Range, GiCache.LevelBlend),
            Frame = pace.Frame, EvictAge = GiCache.EvictAge, Longest = pace.Longest, Stride = pace.Stride,
            LightingFlags = (resetCache ? 1u : 0u) | (lightingFast ? 2u : 0u),
        };
        view.SetMovers(movers, v.Eye);
        return view;
    }

    /// <summary>
    /// Keeps the <see cref="MaxMovers"/> spheres nearest <paramref name="eye"/>, in order of distance.
    /// </summary>
    void SetMovers(ReadOnlySpan<(Vector3 Centre, float Radius)> movers, Vector3 eye)
    {
        Span<Vector4> kept = stackalloc Vector4[MaxMovers];
        Span<float> distances = stackalloc float[MaxMovers];
        int count = 0;

        foreach (var (centre, radius) in movers)
        {
            float distance = Vector3.Distance(centre, eye) - radius;
            int at = count;
            while (at > 0 && distances[at - 1] > distance) at--;
            if (at >= MaxMovers) continue;

            count = Math.Min(count + 1, MaxMovers);
            for (int i = count - 1; i > at; i--) (kept[i], distances[i]) = (kept[i - 1], distances[i - 1]);
            (kept[at], distances[at]) = (new Vector4(centre, radius), distance);
        }

        MoverCount = (uint)count;
        fixed (float* into = Movers) kept.CopyTo(new Span<Vector4>(into, MaxMovers));
    }
}

/// <summary>
/// How often the radiance cache's cells are traced, from the smoothed time between frames: <paramref name="ringSeconds"/> is how long a cell takes to
/// trace its whole ring. A subset a frame makes the ring 0.53 s long at 30 frames a second and 0.1 s at 165; the rays of a still scene give the same
/// light again, so past that length the cells take turns. Render thread only.
/// </summary>
sealed class GiCachePace(double ringSeconds)
{
    /// <summary>
    /// A settled cell's longest wait, in turns of <see cref="Stride"/>.
    /// </summary>
    const uint LongestTurns = 8;

    /// <summary>
    /// When the last frame started (Stopwatch ticks).
    /// </summary>
    long _last;

    /// <summary>
    /// The smoothed seconds between frames.
    /// </summary>
    double _frameSeconds = 1.0 / 30;

    /// <summary>
    /// The frames run so far (the first is 1).
    /// </summary>
    public uint Frame { get; private set; }

    /// <summary>
    /// The frames between a cell's traces (1 to 4).
    /// </summary>
    public uint Stride { get; private set; } = 1;

    /// <summary>
    /// The most frames between the traces of a cell whose light has settled.
    /// </summary>
    public uint Longest { get; private set; } = 1;

    /// <summary>
    /// Counts a frame and picks its pace; with <paramref name="lightingFast"/> (<see cref="GiProbes.LightingFast"/>) every cell is traced every frame.
    /// </summary>
    public void Next(bool lightingFast)
    {
        Frame++;
        long now = Stopwatch.GetTimestamp();
        if (_last != 0) _frameSeconds += (Math.Min((now - _last) / (double)Stopwatch.Frequency, 0.1) - _frameSeconds) * 0.05;
        _last = now;

        // With some play, so a frame rate at a boundary does not switch back and forth.
        double wanted = ringSeconds / (GiCache.Ring * _frameSeconds);
        if (lightingFast) Stride = 1;
        else if (wanted < Stride - 0.25 || wanted > Stride + 1.25) Stride = (uint)Math.Clamp((int)wanted, 1, 4);
        Longest = lightingFast ? 1u : Stride * LongestTurns;
    }
}
