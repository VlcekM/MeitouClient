namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// A test aid (<c>--net-delay</c>, <c>--net-jitter</c>, <c>--net-loss</c>; docs/replication.md "Responsiveness"): the network conditions a
/// <see cref="DelayedConnection"/> imposes on a link so a server and a client on one machine behave as over the internet.
/// </summary>
/// <param name="RoundTripMs">The milliseconds added to a round trip: half of it to each direction.</param>
/// <param name="JitterMs">The most milliseconds a message's delay is moved by, each way, in each direction.</param>
/// <param name="LossPercent">The share of messages (percent) a reliable link had to send again: each is held back one retransmission timeout.</param>
public sealed record NetImpairment(double RoundTripMs, double JitterMs = 0, double LossPercent = 0)
{
    /// <summary>
    /// The least milliseconds a message that was sent again is held back (a TCP retransmission timeout).
    /// </summary>
    public const double MinRetransmitMs = 200;

    /// <summary>
    /// Whether any condition is set.
    /// </summary>
    public bool Active => RoundTripMs > 0 || JitterMs > 0 || LossPercent > 0;

    /// <summary>
    /// The milliseconds one message is delayed by in one direction: half the round trip, moved by the jitter, plus a retransmission timeout when
    /// <paramref name="random"/> says it was lost.
    /// </summary>
    public double OneWayDelayMs(Random random)
    {
        double delay = RoundTripMs / 2 + (JitterMs > 0 ? (random.NextDouble() * 2 - 1) * JitterMs : 0);
        if (LossPercent > 0 && random.NextDouble() * 100 < LossPercent) delay += Math.Max(MinRetransmitMs, RoundTripMs * 1.5);

        return Math.Max(0, delay);
    }
}
