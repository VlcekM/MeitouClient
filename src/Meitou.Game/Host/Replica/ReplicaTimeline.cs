using System.Diagnostics;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Where in the server's ticks a replica's picture is (docs/replication.md "Responsiveness"). The frames arrive at the times the network gives them; the
/// picture is made smooth by showing a tick a little behind the newest one: a send interval (the frame it interpolates towards must have come) and a
/// margin that follows how late frames come (their jitter), so a late frame does not leave the picture standing. The timeline keeps an anchor, a server
/// tick and the clock time the link's fastest frames put it at, and reads the tick to show off it.
/// </summary>
sealed class ReplicaTimeline
{
    /// <summary>
    /// How many ticks the world runs in a second at speed 1.
    /// </summary>
    public const double TicksPerSecond = Simulation.Session.SimulationClock.TickRate;

    /// <summary>
    /// The seconds a frame may come before or after its place on the anchor without the anchor being set again (a pause or a stall moves it more).
    /// </summary>
    const double Rebase = 0.5;

    /// <summary>
    /// How much of a frame's lateness the anchor takes: it follows the fastest frames at once and drifts towards slower ones slowly, so it stays on
    /// what the link can do rather than on its average.
    /// </summary>
    const double LateDrift = 0.05;

    /// <summary>
    /// Arrival measurements survive corrections of the picture's anchor while the world keeps running.
    /// </summary>
    readonly ReplicaRate _rate = new();

    /// <summary>
    /// The longest margin (seconds) the jitter may ask for.
    /// </summary>
    const double MaxMargin = 0.3;

    /// <summary>
    /// The longest frame gap (seconds) folded into <see cref="Interval"/> so a single stall does not pin the send interval.
    /// </summary>
    const double MaxInterval = 0.25;

    /// <summary>
    /// The lateness the margin ignores (seconds): a frame this late is a frame of the picture's time at most, and the server's own loop and the
    /// scheduler make that much of it on any link.
    /// </summary>
    const double Deadband = 0.02;

    /// <summary>
    /// The share of the jitter above the deadband the margin asks for, and what is left of the peak after each frame (it decays about by a fifth a
    /// second).
    /// </summary>
    const double MarginOverPeak = 1.1, PeakKept = 0.985;

    /// <summary>
    /// How fast the margin moves towards what it wants: up at once, down slowly.
    /// </summary>
    const double MarginRises = 0.3, MarginFalls = 0.02;

    /// <summary>
    /// How fast <see cref="Interval"/> falls towards a shorter gap between frames, a share a frame (it rises to a longer one at once): a server that
    /// sends this client every 2nd or 3rd send by turns (docs/replication.md "Pacing") leaves gaps of either length, and the picture must wait for the
    /// longer.
    /// </summary>
    const double IntervalFalls = 0.1;

    /// <summary>
    /// Proportional pull (per real second) slewing <see cref="_shownTick"/> towards the target timeline position, and the largest fractional slow-down
    /// and speed-up allowed so buffer adjustments glide instead of freezing or jumping.
    /// </summary>
    const double SlewRate = 3, MaxSlowShare = 0.2, MaxFastShare = 0.25;

    /// <summary>
    /// Longest wall-clock step (seconds) taken by one <see cref="TickAt"/> call.
    /// </summary>
    const double MaxStepSeconds = 0.1;

    /// <summary>
    /// The server tick the anchor is at.
    /// </summary>
    long _tickRef;

    /// <summary>
    /// The clock time (<see cref="Stopwatch.GetTimestamp"/> in seconds) the frame of <see cref="_tickRef"/> would have come at over the link's fastest
    /// course.
    /// </summary>
    double _wallRef;

    /// <summary>
    /// Whether a frame has set the anchor since the last <see cref="Reset"/>.
    /// </summary>
    bool _anchored;

    /// <summary>
    /// The world speed the frames last said.
    /// </summary>
    double _speed;

    /// <summary>
    /// The seconds a server tick takes to come at that speed.
    /// </summary>
    double _secondsPerTick = 1.0 / TicksPerSecond;

    /// <summary>
    /// Time of the previous arrival, so a long interruption can be distinguished from sustained drift.
    /// </summary>
    double _lastArrival;

    /// <summary>
    /// How late the newest frame was against the anchor (seconds).
    /// </summary>
    double _late;

    /// <summary>
    /// The tick last shown (a fraction), which the picture never goes back from within one world.
    /// </summary>
    double _shownTick = double.NegativeInfinity;

    /// <summary>
    /// Clock time (seconds) of the previous <see cref="TickAt"/> call (<see cref="double.NaN"/> before the first or after <see cref="Reset"/>).
    /// </summary>
    double _lastTickAt = double.NaN;

    /// <summary>
    /// How late frames come (seconds): the worst lateness lately, fading by <see cref="PeakKept"/> a frame.
    /// </summary>
    public double Jitter { get; private set; }

    /// <summary>
    /// The seconds the picture is held back beyond the send interval to ride out the jitter.
    /// </summary>
    public double Margin { get; private set; }

    /// <summary>
    /// The seconds between the server's sends, the same at every game speed (<see cref="Simulation.Replication.Protocol.Welcome.SendRate"/>): what
    /// <see cref="Interval"/> starts from at a new anchor, before two frames have measured it.
    /// </summary>
    public double SendSeconds { get; set; } = 1.0 / Simulation.ServerScaling.DefaultSendRate;

    /// <summary>
    /// The seconds between frames: the gap between the newest two, or more while a longer gap lately is fading (<see cref="IntervalFalls"/>).
    /// </summary>
    public double Interval { get; private set; } = 1.0 / Simulation.ServerScaling.DefaultSendRate;

    /// <summary>
    /// How far behind the newest frame the picture is (seconds): a send interval and the margin.
    /// </summary>
    public double Delay => Interval + Margin;

    /// <summary>
    /// Forgets the anchor (the server's world is another one).
    /// </summary>
    public void Reset()
    {
        (_anchored, _shownTick, _speed, _lastTickAt) = (false, double.NegativeInfinity, 0, double.NaN);
        (Jitter, Margin, _late) = (0, 0, 0);
        _secondsPerTick = 1.0 / TicksPerSecond;
        Interval = SendSeconds;
    }

    /// <summary>
    /// A frame of server tick <paramref name="tick"/> came at <paramref name="arrivedAt"/> (<see cref="Stopwatch.GetTimestamp"/>); <paramref name="speed"/>
    /// is the world's speed it says (0 paused).
    /// </summary>
    public void Arrived(long tick, long arrivedAt, double speed)
    {
        double at = arrivedAt / (double)Stopwatch.Frequency;
        double gap = at - _lastArrival;
        _lastArrival = at;

        if (!_anchored || speed <= 0 || tick <= _tickRef)
        {
            _speed = speed;
            _secondsPerTick = 1 / (TicksPerSecond * (speed > 0 ? speed : 1));
            Jitter = Margin = 0;
            _rate.Start(tick, at);
            Anchor(tick, at, resetInterval: true);
            return;
        }

        if (Math.Abs(speed - _speed) > 1e-6)
        {
            _speed = speed;
            _secondsPerTick = 1 / (TicksPerSecond * speed);
            _rate.Start(tick, at);
            Anchor(tick, at, resetInterval: false);
            return;
        }

        long ticks = tick - _tickRef;
        double expected = ticks * _secondsPerTick;
        if (gap > Math.Max(expected, SendSeconds) + Rebase)
        {
            _rate.Start(tick, at);
            Anchor(tick, at, resetInterval: false);
            return;
        }

        double late = at - (_wallRef + expected);
        double rate = _rate.Add(tick, at, _secondsPerTick, 1 / (TicksPerSecond * speed));
        bool changed = ReplicaRate.NeedsAnchor(_secondsPerTick, rate);
        _secondsPerTick = rate;

        if (changed || Math.Abs(late) > Rebase) Anchor(tick, at, resetInterval: false);
        else Follow(tick, late, expected);

        TakeInterval(Math.Min(Math.Max(gap, ticks * _secondsPerTick), MaxInterval));
        TakeMargin();
    }

    /// <summary>
    /// The server tick (a fraction) to show at clock time <paramref name="now"/> (<see cref="Stopwatch.GetTimestamp"/>); infinite before the first
    /// frame, so the newest is shown. Slews playback rate gently towards the target buffer depth so jitter adjustments glide instead of freezing or
    /// jumping.
    /// </summary>
    public double TickAt(long now)
    {
        if (!_anchored) return double.PositiveInfinity;

        double at = now / (double)Stopwatch.Frequency;
        double target = _tickRef + (at - _wallRef - Delay) / _secondsPerTick;
        if (double.IsNaN(_lastTickAt) || double.IsNegativeInfinity(_shownTick))
        {
            _lastTickAt = at;
            return _shownTick = Math.Clamp(target, _shownTick, _tickRef);
        }

        double dt = Math.Clamp(at - _lastTickAt, 0, MaxStepSeconds);
        _lastTickAt = at;

        double baseTicks = dt / _secondsPerTick;
        double predicted = _shownTick + baseTicks;
        double errorTicks = target - predicted;
        if (Math.Abs(errorTicks * _secondsPerTick) > Rebase)
            return _shownTick = Math.Clamp(target, _shownTick, _tickRef);

        double correction = Math.Clamp(errorTicks * SlewRate * dt, -baseTicks * MaxSlowShare, baseTicks * MaxFastShare);
        return _shownTick = Math.Clamp(predicted + correction, _shownTick, _tickRef);
    }

    /// <summary>
    /// Puts the anchor at the frame itself; resets <see cref="Interval"/> only on a fresh start or pause.
    /// </summary>
    void Anchor(long tick, double at, bool resetInterval)
    {
        (_tickRef, _wallRef, _anchored, _late) = (tick, at, true, 0);
        if (resetInterval) Interval = SendSeconds;
        _shownTick = Math.Min(_shownTick, tick);
    }

    /// <summary>
    /// Moves to earlier arrivals at once and towards later ones by <see cref="LateDrift"/> of the lateness.
    /// </summary>
    void Follow(long tick, double late, double expected)
    {
        _late = Math.Max(0, late);
        _wallRef += expected + (late < 0 ? late : late * LateDrift);
        _tickRef = tick;
    }

    /// <summary>
    /// Moves <see cref="Interval"/> to the newest gap between frames: up at once, down by <see cref="IntervalFalls"/>.
    /// </summary>
    void TakeInterval(double gap) => Interval = gap >= Interval ? gap : Interval + (gap - Interval) * IntervalFalls;

    /// <summary>
    /// Folds the newest frame's lateness into <see cref="Jitter"/> and moves <see cref="Margin"/> towards what it asks (the jitter above the
    /// <see cref="Deadband"/>), capped at <see cref="MaxMargin"/> so low-ping clients still ride out server-side jitter.
    /// </summary>
    void TakeMargin()
    {
        Jitter = Math.Max(_late, Jitter * PeakKept);
        double wanted = Math.Min(Math.Max(0, Jitter - Deadband) * MarginOverPeak, MaxMargin);
        Margin += (wanted - Margin) * (wanted > Margin ? MarginRises : MarginFalls);
    }
}
