namespace Meitou.Game.Host.Replica;

/// <summary>
/// Estimates real seconds per server tick independently of the picture's jitter anchor. Fits arrival time to tick number over a second,
/// so a short or long gap at either end of a window has less influence than timing just its endpoints.
/// </summary>
sealed class ReplicaRate
{
    /// <summary>
    /// Minimum duration of one fit. Sparse links wait for at least four intervals.
    /// </summary>
    const double WindowSeconds = 1;

    /// <summary>
    /// Origin of the current window. Relative coordinates keep the sums small even late in a long-lived world.
    /// </summary>
    (long Tick, double At) _origin;

    /// <summary>
    /// Number of samples, including the origin.
    /// </summary>
    int _count;

    /// <summary>
    /// Sums of ticks, seconds, squared ticks and their cross product relative to the origin.
    /// </summary>
    double _ticks, _seconds, _squares, _product;

    /// <summary>
    /// A large rate change requires a fresh picture anchor. Smaller changes blend into the existing estimate.
    /// </summary>
    public static bool NeedsAnchor(double current, double measured) => Math.Abs(measured - current) > current * 0.12;

    /// <summary>
    /// Starts a window at one arrival.
    /// </summary>
    public void Start(long tick, double at)
    {
        _origin = (tick, at);
        _count = 1;
        (_ticks, _seconds, _squares, _product) = (0, 0, 0, 0);
    }

    /// <summary>
    /// Adds an arrival. Tracks sustained overload quickly, filters small changes and keeps normal-speed links at the requested rate through jitter.
    /// </summary>
    public double Add(long tick, double at, double current, double nominal)
    {
        double x = tick - _origin.Tick;
        double y = at - _origin.At;
        _count++;
        _ticks += x;
        _seconds += y;
        _squares += x * x;
        _product += x * y;
        if (y < WindowSeconds || _count < 5) return current;

        double slope = (_count * _product - _ticks * _seconds) / (_count * _squares - _ticks * _ticks);
        Start(tick, at);

        double longest = Math.Max(nominal, 1 / (ReplicaTimeline.TicksPerSecond * 0.1));
        double measured = Math.Clamp(slope, nominal, longest);
        if (measured < nominal * 1.03) measured = nominal;
        if (NeedsAnchor(current, measured)) return measured;

        return current + (measured - current) * 0.3;
    }
}
