using System.Diagnostics;
using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// The control channel's <c>latency motion</c> measurement (docs/replication.md "Responsiveness"): a character walks and its drawn place, interpolated
/// between the shown snapshots as the renderer does, is taken every frame; the report is how evenly it moved (a picture held up by a late frame shows
/// as frames in which it stood and frames in which it jumped).
/// </summary>
sealed class MotionProbe(GameHost host, double seconds)
{
    /// <summary>
    /// How far the walker is sent (metres): far enough to keep walking for the whole measurement, at the 90 or so units a second a character runs.
    /// </summary>
    const float Distance = 800;

    /// <summary>
    /// The seconds the walker is given to start before the measurement begins.
    /// </summary>
    const double StartSeconds = 1.5;

    /// <summary>
    /// The walker.
    /// </summary>
    CharacterId _walker;

    /// <summary>
    /// When the order was given and when the sampling began (<see cref="Stopwatch.GetTimestamp"/>).
    /// </summary>
    long _orderedAt, _sampleFrom;

    /// <summary>
    /// The drawn places taken, with the clock time of each.
    /// </summary>
    readonly List<(long At, Vector3 Place)> _places = [];

    /// <summary>
    /// Why the measurement ended without figures, or null.
    /// </summary>
    public string? Failure { get; private set; }

    /// <summary>
    /// Steps the probe once a frame; true when it is over.
    /// </summary>
    public bool Frame()
    {
        if (_orderedAt == 0) return Order();

        if (Stopwatch.GetElapsedTime(_orderedAt).TotalSeconds < StartSeconds) return false;

        if (_sampleFrom == 0) _sampleFrom = Stopwatch.GetTimestamp();
        if (DrawnPlace() is { } place) _places.Add((Stopwatch.GetTimestamp(), place));

        bool done = Stopwatch.GetElapsedTime(_sampleFrom).TotalSeconds >= seconds;
        if (done) host.Session.Enqueue(new StopCommand([_walker]) { Tick = host.Session.CommandTick });
        return done;
    }

    /// <summary>
    /// Selects the first own character and sends it walking; false (not over) unless that cannot be done.
    /// </summary>
    bool Order()
    {
        var first = LatencyChecks.Own(host.Session.ServerSnapshot).FirstOrDefault();
        if (first is null)
        {
            Failure = "the seat has no character to walk";
            return true;
        }

        _walker = first.Id;
        host.Player.Select([_walker], false);
        host.Player.Move(first.Position + new Vector3(Distance, 0, 0), false);
        _orderedAt = Stopwatch.GetTimestamp();
        return false;
    }

    /// <summary>
    /// Where the walker is drawn now: between the shown snapshots by the session's alpha.
    /// </summary>
    Vector3? DrawnPlace()
    {
        var from = LatencyChecks.Find(host.Session.PreviousSnapshot, _walker);
        var to = LatencyChecks.Find(host.Session.CurrentSnapshot, _walker);
        return from is null || to is null ? null : Vector3.Lerp(from.Position, to.Position, host.Session.SimulationAlpha);
    }

    /// <summary>
    /// The figures: frames taken, the frame time, the step a frame moved the walker (median, 95th percentile, largest, in millimetres), and how many
    /// frames stood (under a fifth of the mean step) or jumped (over twice it).
    /// </summary>
    public object Report()
    {
        var steps = new List<double>();
        for (int i = 1; i < _places.Count; i++) steps.Add(Vector3.Distance(_places[i].Place, _places[i - 1].Place) * 1.0);

        if (steps.Count < 10) return new { frames = _places.Count, error = "the walker hardly moved" };

        var sorted = steps.Order().ToArray();
        double median = sorted[sorted.Length / 2], mean = steps.Average();
        double frameMs = Stopwatch.GetElapsedTime(_places[0].At, _places[^1].At).TotalMilliseconds / steps.Count;
        return new
        {
            frames = steps.Count,
            frameMs = Math.Round(frameMs, 2),
            stepMean = Math.Round(mean, 2),
            stepMedian = Math.Round(median, 2),
            stepP95 = Math.Round(sorted[(int)(sorted.Length * 0.95)], 2),
            stepMax = Math.Round(sorted[^1], 2),
            stood = steps.Count(s => s < mean * 0.2),
            jumped = steps.Count(s => s > mean * 2),
        };
    }
}
