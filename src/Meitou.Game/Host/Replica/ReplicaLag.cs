using System.Diagnostics;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Samples the play thread and the immutable arrival stamps from the receive thread. Never holds a snapshot across frames.
/// </summary>
sealed class ReplicaLag
{
    /// <summary>
    /// Per-second maxima except for the latest clock, tick, buffer and cumulative counters.
    /// </summary>
    struct Sample
    {
        /// <summary>
        /// Newest tick, cumulative outbound loss and cumulative failed frame count.
        /// </summary>
        public long Tick, Loss, Failed;

        /// <summary>
        /// Number of decoded frames seen and those no longer in the receive ring when sampled.
        /// </summary>
        public int Frames, Missed;

        /// <summary>
        /// Largest complete message gap, receive queue wait, decode and decoded frame gap in milliseconds.
        /// </summary>
        public double Arrival, Queue, Decode, Gap;

        /// <summary>
        /// Peak age in milliseconds of the last UDP packet, or -1 on other transports.
        /// </summary>
        public double PacketAge;

        /// <summary>
        /// Longest play thread frame and total GC pause milliseconds.
        /// </summary>
        public double Display, Pause;

        /// <summary>
        /// Interpolated tick, ticks remaining, target buffer, round trip and jitter in milliseconds.
        /// </summary>
        public double Shown, Remaining, Delay, Ping, Jitter;

        /// <summary>
        /// Server tick cost and budget at normal speed in milliseconds.
        /// </summary>
        public double TickMs, Budget;

        /// <summary>
        /// Compact replica row.
        /// </summary>
        public override readonly string ToString()
        {
            var receive = FormattableString.Invariant(
                $"tick={Tick} frames={Frames} missed={Missed} arrivalMs={Arrival:F0} queueMs={Queue:F0} decodeMs={Decode:F1} gapMs={Gap:F0}");
            var playback = FormattableString.Invariant(
                $"shown={Shown:F1} leftTicks={Remaining:F1} targetMs={Delay:F0} pingMs={Ping:F0} jitterMs={Jitter:F0}");

            var transport = FormattableString.Invariant($"failed={Failed} loss={Loss} udpAgeMs={PacketAge:F0}");
            return FormattableString.Invariant(
                $"{receive} {playback} {transport} frameMs={Display:F0} gcMs={Pause:F1} serverMs={TickMs:F1}/{Budget:F1}");
        }
    }

    /// <summary>
    /// Recent samples for the current unpaused world.
    /// </summary>
    readonly LagHistory<Sample> _history = new();

    /// <summary>
    /// Previous play frame and last observed receive stamps.
    /// </summary>
    long _display, _epoch, _sequence, _queued, _decoded;

    /// <summary>
    /// Process pause counter at the previous play frame.
    /// </summary>
    TimeSpan _pause;

    /// <summary>
    /// Checks both ongoing gaps and arrivals that crossed the threshold between play frames.
    /// </summary>
    public void Observe(IReadOnlyList<ReplicaFrame> recent, ReplicaLink link, ReplicaTimeline timeline, ReplicaFrame shown, float alpha)
    {
        var latest = recent[^1];
        long now = Stopwatch.GetTimestamp();
        if (latest.Current.Clock.IsPaused && _display == 0) return;
        if (latest.Current.Clock.IsPaused || _epoch != latest.Epoch || _display == 0)
        {
            Start(latest, now);
            return;
        }

        ref var row = ref _history.Sample(now);
        double display = Milliseconds(_display, now);
        _display = now;
        row.Display = Math.Max(row.Display, display);
        ReadPlayback(ref row, latest, shown, alpha, link, timeline);

        double gap = ReadArrivals(ref row, recent);
        double age = Milliseconds(_decoded, now);
        row.Gap = Math.Max(row.Gap, age);
        double longest = Math.Max(display, Math.Max(gap, age));
        _history.Observe(now, "client", link.Welcome?.Seat ?? -1, latest.Timing.Epoch, latest.Tick, longest, age < LagHistory<Sample>.ThresholdMs);
    }

    /// <summary>
    /// Skips initial loading and intentional pauses.
    /// </summary>
    void Start(ReplicaFrame frame, long now)
    {
        _history.Reset();
        _epoch = frame.Epoch;
        _display = frame.Current.Clock.IsPaused ? 0 : now;
        _pause = GC.GetTotalPauseDuration();
        _sequence = frame.Sequence;
        _queued = 0;
        _decoded = now;
    }

    /// <summary>
    /// Uses actual snapshot interpolation rather than the separate clock for particles and lighting.
    /// </summary>
    void ReadPlayback(ref Sample row, ReplicaFrame latest, ReplicaFrame shown, float alpha, ReplicaLink link, ReplicaTimeline timeline)
    {
        var pause = GC.GetTotalPauseDuration();
        row.Pause += (pause - _pause).TotalMilliseconds;
        _pause = pause;

        row.Tick = latest.Tick;
        row.TickMs = latest.Current.Clock.Mode.TickMs;
        row.Budget = latest.Current.Clock.TickSeconds * 1000;
        row.Shown = shown.Previous.Tick + (shown.Tick - shown.Previous.Tick) * (double)alpha;
        row.Remaining = Math.Max(0, latest.Tick - row.Shown);
        row.Delay = timeline.Delay * 1000;
        row.Ping = link.Pings.Samples > 0 ? link.Pings.Rtt * 1000 : -1;
        row.Jitter = timeline.Jitter * 1000;

        var udp = UdpConnection.Of(link.Transport);
        row.Loss = udp?.PacketLoss ?? -1;
        row.PacketAge = udp is null ? -1 : Math.Max(row.PacketAge, udp.PacketAgeMs);
        row.Failed = link.FramesFailed;
    }

    /// <summary>
    /// Reads each newly published frame once, including bursts between successive play frames.
    /// </summary>
    double ReadArrivals(ref Sample row, IReadOnlyList<ReplicaFrame> recent)
    {
        double gap = 0;
        for (int i = 0; i < recent.Count; i++)
        {
            var frame = recent[i];
            if (frame.Sequence <= _sequence) continue;

            var timing = frame.Timing;
            row.Frames++;
            if (frame.Sequence == _sequence + 1)
            {
                row.Arrival = Math.Max(row.Arrival, Milliseconds(_queued, timing.Queued));
                gap = Math.Max(gap, Milliseconds(_decoded, frame.ArrivedAt));
            }
            else row.Missed += (int)(frame.Sequence - _sequence - 1);

            row.Queue = Math.Max(row.Queue, Milliseconds(timing.Queued, timing.Started));
            row.Decode = Math.Max(row.Decode, Milliseconds(timing.Started, frame.ArrivedAt));
            _sequence = frame.Sequence;
            _decoded = frame.ArrivedAt;
            _queued = timing.Queued;
        }

        row.Gap = Math.Max(row.Gap, gap);
        return gap;
    }

    /// <summary>
    /// Ignores unavailable transport stamps.
    /// </summary>
    static double Milliseconds(long from, long to) => from == 0 || from >= to ? 0 : Stopwatch.GetElapsedTime(from, to).TotalMilliseconds;
}
