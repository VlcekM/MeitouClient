using System.Diagnostics;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// How often one client is sent a frame (docs/replication.md "Transport and fan-out", "Pacing"): every send, or every 2nd, 3rd, ... up to
/// <see cref="MaxStride"/> when its link does not take the stream. The signal is the queue's delay: the bytes the connection holds over the rate it
/// acknowledges them, less the delay a healthy link shows (a round trip of bytes in flight over UDP, next to none over TCP). A client is held while
/// that excess is over <see cref="HoldDelay"/>, sent frames less often at once, and more often again only after a calm spell. Fan-out thread only.
/// </summary>
sealed class SendPacer
{
    /// <summary>
    /// The most sends a frame stands for (at the default 15 sends a second, about 2.5 frames a second).
    /// </summary>
    public const int MaxStride = 6;

    /// <summary>
    /// The queue delay beyond the link's own (seconds) at which a client is held and sent frames less often.
    /// </summary>
    const double HoldDelay = 0.2;

    /// <summary>
    /// The queue delay beyond the link's own (seconds) under which the link counts as calm.
    /// </summary>
    const double CalmDelay = 0.08;

    /// <summary>
    /// A queue of at most this many bytes is calm and never holds a client, whatever its delay (a link carrying little has a rate too low to judge by).
    /// </summary>
    const int SmallQueue = 32 * 1024;

    /// <summary>
    /// The seconds a link must stay calm before the first step to more frames; it doubles each time a step had to be taken back soon, up to
    /// <see cref="LongestCalm"/>, and comes back after that long without a step back.
    /// </summary>
    const double FirstCalm = 2, LongestCalm = 32;

    /// <summary>
    /// The seconds beyond the link's own delay between two steps to fewer frames: a step shows in the queue only once what was queued before it is
    /// through.
    /// </summary>
    const double StepGap = 0.25;

    /// <summary>
    /// What the client's queue says.
    /// </summary>
    readonly QueueDelay _queue = new();

    /// <summary>
    /// The sends since the client's last frame.
    /// </summary>
    int _sinceFrame;

    /// <summary>
    /// The clock (<see cref="Stopwatch.GetTimestamp"/>) of the first send the client was not sent since its last frame (0: none).
    /// </summary>
    long _heldSince;

    /// <summary>
    /// The clock since which the link has been calm.
    /// </summary>
    long _calmSince = Stopwatch.GetTimestamp();

    /// <summary>
    /// The clock of the last step to fewer frames and to more.
    /// </summary>
    long _slowedAt, _spedUpAt;

    /// <summary>
    /// The seconds of calm the next step to more frames waits for.
    /// </summary>
    double _calmNeeded = FirstCalm;

    /// <summary>
    /// How many sends a frame stands for: 1 sends every one, 2 every second, and so on. Kept across a restart of the client's streams.
    /// </summary>
    public int Stride { get; private set; } = 1;

    /// <summary>
    /// The seconds the client has been behind: since the first send it was not sent after its last frame (0 when it was sent the last).
    /// </summary>
    public double HeldFor => _heldSince == 0 ? 0 : Stopwatch.GetElapsedTime(_heldSince).TotalSeconds;

    /// <summary>
    /// The sends the client was not sent since its last frame.
    /// </summary>
    public int HeldSends => _sinceFrame;

    /// <summary>
    /// Whether the client gets a frame of this send (a new one, not a resend): only every <see cref="Stride"/>th, and not while its queue is backed
    /// up. <paramref name="pingMs"/> is the round trip the client measured (-1: not known).
    /// </summary>
    public bool TakeSend(IConnection connection, int pingMs)
    {
        long now = Stopwatch.GetTimestamp();
        var queue = _queue.Read(connection, pingMs, now);
        if (++_sinceFrame < Stride) return Hold(now);

        if (IsBackedUp(queue))
        {
            SlowDown(queue.LinkDelay, now);
            return Hold(now);
        }

        FollowCalm(IsCalm(queue), now);
        return true;
    }

    /// <summary>
    /// <see cref="TakeSend"/> (<see cref="MayCatchUp"/> with <paramref name="catchUp"/>) while the last large frame is still on its way, with
    /// <paramref name="queuedBehind"/> other bytes queued: a frame at the client's stride as long as those stay a small queue. A message counts as
    /// taken only once all of it is, so until then the queue says nothing about the link: the stride stays, and the wait does not count as held
    /// (<see cref="HeldFor"/>), which would send the whole view again.
    /// </summary>
    public bool TakeSendBehindLarge(IConnection connection, int queuedBehind, bool catchUp)
    {
        _queue.Start(connection, Stopwatch.GetTimestamp());
        _heldSince = 0;
        if (!catchUp) _sinceFrame++;

        return queuedBehind <= SmallQueue && (catchUp || _sinceFrame >= Stride);
    }

    /// <summary>
    /// Whether a client behind the last send may be sent it while the world stands (no new send comes to pace by): when its queue is not backed up.
    /// </summary>
    public bool MayCatchUp(IConnection connection, int pingMs)
    {
        long now = Stopwatch.GetTimestamp();
        return !IsBackedUp(_queue.Read(connection, pingMs, now)) || Hold(now);
    }

    /// <summary>
    /// Whether the queue holds more than a small one and drains <see cref="HoldDelay"/> slower than the link's own delay.
    /// </summary>
    static bool IsBackedUp(QueueReading queue) => queue.Bytes > SmallQueue && queue.Excess > HoldDelay;

    /// <summary>
    /// Whether the queue is small or drains within <see cref="CalmDelay"/> of the link's own delay.
    /// </summary>
    static bool IsCalm(QueueReading queue) => queue.Bytes <= SmallQueue || queue.Excess < CalmDelay;

    /// <summary>
    /// The client was sent a frame.
    /// </summary>
    public void Sent()
    {
        _sinceFrame = 0;
        _heldSince = 0;
    }

    /// <summary>
    /// Notes that the client is not sent this send; false.
    /// </summary>
    bool Hold(long now)
    {
        if (_heldSince == 0) _heldSince = now;

        return false;
    }

    /// <summary>
    /// One step to fewer frames, unless the last one was too recent to show yet; a step to more frames taken back soon makes the next wait longer.
    /// </summary>
    void SlowDown(double linkDelay, long now)
    {
        _calmSince = now;
        if (Stride == MaxStride || Seconds(_slowedAt, now) < linkDelay + StepGap) return;

        if (Seconds(_spedUpAt, now) < 2 * _calmNeeded) _calmNeeded = Math.Min(2 * _calmNeeded, LongestCalm);

        Stride++;
        _slowedAt = now;
    }

    /// <summary>
    /// One step to more frames once the link has been calm for <see cref="_calmNeeded"/>.
    /// </summary>
    void FollowCalm(bool calm, long now)
    {
        if (!calm) _calmSince = now;
        if (Seconds(_slowedAt, now) > LongestCalm) _calmNeeded = FirstCalm;
        if (Stride == 1 || Seconds(_calmSince, now) < _calmNeeded) return;

        Stride--;
        (_spedUpAt, _calmSince) = (now, now);
    }

    /// <summary>
    /// The seconds from clock <paramref name="from"/> to <paramref name="now"/> (a long time for 0, never).
    /// </summary>
    static double Seconds(long from, long now) => from == 0 ? double.MaxValue : Stopwatch.GetElapsedTime(from, now).TotalSeconds;
}
