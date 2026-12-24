using System.Diagnostics;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Records each seat's successful frame enqueues and holds, including the first send after a gap in fan-out itself.
/// </summary>
sealed class SendLag
{
    /// <summary>
    /// Per-second peaks and counters. Loss and restarts are cumulative.
    /// </summary>
    struct Sample
    {
        /// <summary>
        /// Last tick offered and transport loss total.
        /// </summary>
        public long Tick, Loss;

        /// <summary>
        /// Enqueued and withheld frames this second and the latest restart count.
        /// </summary>
        public int Sent, Held, Restarts;

        /// <summary>
        /// Peak queued bytes, send stride and round trip in milliseconds.
        /// </summary>
        public int Queue, Stride, Ping;

        /// <summary>
        /// Longest wait for a successful enqueue in milliseconds.
        /// </summary>
        public double Gap;

        /// <summary>
        /// Compact server row.
        /// </summary>
        public override readonly string ToString() => FormattableString.Invariant(
            $"tick={Tick} sent={Sent} held={Held} gapMs={Gap:F0} queueB={Queue} stride={Stride} pingMs={Ping} loss={Loss} resets={Restarts}");
    }

    /// <summary>
    /// Recent activity for this seat.
    /// </summary>
    readonly LagHistory<Sample> _history = new();

    /// <summary>
    /// Time of the previous successful enqueue and the world it belonged to.
    /// </summary>
    long _sentAt, _epoch;

    /// <summary>
    /// Samples after a send decision so a queue refusal is also visible.
    /// </summary>
    public void Observe(HubClient client, ReplicationSend send, int seat, bool sent)
    {
        if (send.Paused || _epoch != send.Epoch)
        {
            _history.Reset();
            _epoch = send.Epoch;
            _sentAt = 0;
            if (send.Paused) return;
        }

        long now = Stopwatch.GetTimestamp();
        double gap = _sentAt == 0 ? 0 : Stopwatch.GetElapsedTime(_sentAt, now).TotalMilliseconds;
        ref var row = ref _history.Sample(now);
        row.Tick = send.Tick;
        row.Loss = UdpConnection.Of(client.Connection)?.PacketLoss ?? -1;
        row.Restarts = client.Resyncs;
        row.Queue = Math.Max(row.Queue, client.Connection.QueuedBytes);
        row.Stride = Math.Max(row.Stride, client.Pacer.Stride);
        row.Ping = row.Sent + row.Held == 0 ? client.PingMs : Math.Max(row.Ping, client.PingMs);
        row.Gap = Math.Max(row.Gap, gap);

        if (sent) row.Sent++;
        else row.Held++;

        _history.Observe(now, "server", seat, send.Epoch, send.Tick, gap, sent);
        if (sent) _sentAt = now;
    }
}
