using System.Diagnostics;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A reading of a client's queue: its bytes, the seconds it takes to drain beyond the link's own delay, and
/// that delay.
/// </summary>
readonly record struct QueueReading(int Bytes, double Excess, double LinkDelay);

/// <summary>
/// The delay of a client's queue: its bytes over the rate the other end acknowledges them, and the least such delay lately, which is the link's own.
/// </summary>
sealed class QueueDelay
{
    /// <summary>
    /// The seconds the acknowledged rate is averaged over.
    /// </summary>
    const double RateSeconds = 1.0;

    /// <summary>
    /// The seconds the delay is averaged over: a reading swings with the size of the frames just queued.
    /// </summary>
    const double DelaySeconds = 0.5;

    /// <summary>
    /// The least rate the delay is measured by (bytes a second).
    /// </summary>
    const double MinRate = 4 * 1024;

    /// <summary>
    /// The seconds of a window of the least delay: the link's own is the least of this window and the one before.
    /// </summary>
    const double WindowSeconds = 5;

    /// <summary>
    /// The acknowledged bytes and the clock at the last reading (0: none yet).
    /// </summary>
    (long Bytes, long At) _last;

    /// <summary>
    /// The acknowledged rate, bytes a second.
    /// </summary>
    double _rate;

    /// <summary>
    /// The queue's delay (seconds), averaged.
    /// </summary>
    double _delay;

    /// <summary>
    /// The least delay of this window and of the one before.
    /// </summary>
    double _leastNow = double.PositiveInfinity, _leastBefore = double.PositiveInfinity;

    /// <summary>
    /// The clock the window of <see cref="_leastNow"/> began at.
    /// </summary>
    long _windowAt;

    /// <summary>
    /// Starts the rate's clock at <paramref name="now"/> if no reading has: the first reading then knows how long the link took for the bytes before it.
    /// </summary>
    public void Start(IConnection connection, long now)
    {
        if (_last.At == 0) _last = (connection.BytesSent, now);
    }

    /// <summary>
    /// Reads the queue at clock <paramref name="now"/>.
    /// </summary>
    public QueueReading Read(IConnection connection, int pingMs, long now)
    {
        bool first = _last.At == 0;
        double seconds = first ? 0 : Stopwatch.GetElapsedTime(_last.At, now).TotalSeconds;
        ReadRate(connection.BytesSent, seconds, now);

        int queued = connection.QueuedBytes;
        double delay = queued / Math.Max(_rate, MinRate);
        _delay = first ? delay : _delay + (delay - _delay) * Math.Min(1, seconds / DelaySeconds);
        double linkDelay = LinkDelay(_delay, pingMs, now);

        return new QueueReading(queued, _delay - linkDelay, linkDelay);
    }

    /// <summary>
    /// Folds the bytes acknowledged over the <paramref name="seconds"/> since the last reading into the rate.
    /// </summary>
    void ReadRate(long acknowledged, double seconds, long now)
    {
        if (seconds > 0) _rate += ((acknowledged - _last.Bytes) / seconds - _rate) * Math.Min(1, seconds / RateSeconds);

        _last = (acknowledged, now);
    }

    /// <summary>
    /// The delay a healthy link shows: the least lately, no more than the round trip when the client measured one (a queue that never drained
    /// lately does not raise it past that).
    /// </summary>
    double LinkDelay(double delay, int pingMs, long now)
    {
        if (_windowAt == 0 || Stopwatch.GetElapsedTime(_windowAt, now).TotalSeconds >= WindowSeconds)
        {
            (_leastBefore, _leastNow, _windowAt) = (_leastNow, delay, now);
        }
        else
        {
            _leastNow = Math.Min(_leastNow, delay);
        }

        double least = Math.Min(_leastNow, _leastBefore);
        return pingMs > 0 ? Math.Min(least, pingMs / 1000.0) : least;
    }
}
