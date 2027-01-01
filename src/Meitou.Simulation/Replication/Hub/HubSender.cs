using System.Diagnostics;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Session;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The hub's send side (docs/replication.md "Transport and fan-out"). Up to <see cref="ServerScaling.SendRate"/> times a second it captures
/// the last publish for the clients on the tick thread (<see cref="ReplicationCapture"/>) and hands the encode and the fan-out to a worker, so the
/// world ticks on beside them. Only one send is in flight at a time: a send that falls due while the last one is still being encoded or fanned out
/// is not made (the next encode is made against the last one that was, so the deltas stay valid for every client that got it), and neither is one
/// whose capture the snapshot ring overwrote before the encode ended (<see cref="ReplicationCapture.IsIntact"/>). A send keeps nothing of the world
/// (<see cref="ReplicationSend"/>), and its keyframes can still be asked for later (<see cref="Resend"/>).
/// </summary>
sealed class HubSender(HubStats stats, FanOut fanOut, ThreadScheduler threads, HubSettings settings) : IDisposable
{
    /// <summary>
    /// The last send encoded: the base the next one's deltas are made against.
    /// </summary>
    ReplicationSend? _previous;

    /// <summary>
    /// The tick of <see cref="_previous"/> (null: none, or the world changed).
    /// </summary>
    long? _previousTick;

    /// <summary>
    /// Adaptive limit on new captures, independent of the wall-clock send deadline.
    /// </summary>
    readonly SendCadence _cadence = new();

    /// <summary>
    /// The snapshot object of <see cref="_previous"/>: a paused world publishes a new one at the same tick when its interface changes.
    /// </summary>
    WorldSnapshot? _previousSnapshot;

    /// <summary>
    /// Deadline of the next capture, in the seconds of <see cref="SendTime"/>.
    /// </summary>
    double _due;

    /// <summary>
    /// Allow for floating-point rounding when an integral number of simulated ticks lands on a deadline.
    /// </summary>
    const double DeadlineTolerance = 1e-7;

    /// <summary>
    /// When the last send of a paused world's republish was made (the clock's ticks, <see cref="Stopwatch.GetTimestamp"/>).
    /// </summary>
    long _pausedSendAt;

    /// <summary>
    /// The least time between two sends of a paused world's delta republishes, in milliseconds.
    /// </summary>
    const int PausedSendMs = 33;

    /// <summary>
    /// The send in flight, its encode and fan-out (completed when none is).
    /// </summary>
    Task _running = Task.CompletedTask;

    /// <summary>
    /// What the last send job reports to the tick thread, which takes it at its next frame (<see cref="Collect"/>); null when taken.
    /// </summary>
    Finished? _finished;

    /// <summary>
    /// How a send job ended, for the tick thread to take over the job's send: the encoded <paramref name="Send"/>, or null when it was abandoned
    /// or failed, in which case the last send, its tick and its snapshot stand as they were (<paramref name="Tick"/> and <paramref name="Snapshot"/>
    /// are then theirs) and the events it sealed go with the next send (<paramref name="Events"/>: the collector and where its seal started).
    /// </summary>
    sealed record Finished(ReplicationSend? Send, long? Tick, WorldSnapshot? Snapshot, (WorldEventCollector Collector, long From)? Events = null);

    /// <summary>
    /// How the encode's independent parts run beside the world's ticks: on the hub's send threads, at most <see cref="HubSettings.EncodeThreads"/>.
    /// </summary>
    readonly ParallelOptions _encodeOptions = threads.Options(settings.EncodeThreads);

    /// <summary>
    /// How many captures or encodes failed (the log line is written for the first and every hundredth).
    /// </summary>
    int _failures;

    /// <summary>
    /// Scratch list of active clients reused on the tick thread during <see cref="Publish"/> so frames without a send allocate nothing.
    /// </summary>
    List<HubClient> _active = [];

    /// <summary>
    /// Targets of the one job in flight. Only <see cref="Collect"/> returns this list to the tick thread once the job completes.
    /// </summary>
    List<HubClient> _targets = [];

    /// <summary>
    /// Active seat ids on the tick thread. Membership must stay constant time as the number of seats grows.
    /// </summary>
    readonly HashSet<int> _wantedSeats = [];

    /// <summary>
    /// Reports dedicated loop work before the frame limiter, in seconds.
    /// </summary>
    internal void ObserveLoopWork(double seconds) => _cadence.ObserveLoopWork(seconds);

    /// <summary>
    /// The epoch of the last send (0 before the first).
    /// </summary>
    public int Epoch => _previous?.Epoch ?? 0;

    /// <summary>
    /// Waits for the fan-out in flight (a world was loaded, or the hub closes). The last send stays: the encode of another world's publish starts a new
    /// epoch against it, which is how the clients know to start over.
    /// </summary>
    public void Settle()
    {
        _running.Wait();
        Collect();
        (_previousTick, _previousSnapshot, _due) = (null, null, 0);
        _cadence.Reset();
    }

    /// <summary>
    /// Releases pooled fan-out buffers and scratch client references once settled.
    /// </summary>
    public void Dispose()
    {
        Settle();
        _active.Clear();
        fanOut.Dispose();
    }

    /// <summary>
    /// Takes over the last job's send on the tick thread. A job may finish after the frame starts, so each path starting another job checks
    /// again before taking its baseline. Returns false while the last job is still running.
    /// </summary>
    public bool Collect()
    {
        if (!_running.IsCompleted) return false;

        _targets.Clear();
        if (Interlocked.Exchange(ref _finished, null) is not { } done) return true;

        if (done.Send is { } send) _previous = send;
        else (_previousTick, _previousSnapshot) = (done.Tick, done.Snapshot);

        if (done.Events is { } events) events.Collector.Reopen(events.From);
        return true;
    }

    /// <summary>
    /// Sends the world's state to <paramref name="clients"/> when a send is due: an encode and a fan-out of its deltas; or, while the world's tick has
    /// not moved, a fan-out of the last send's keyframes to the clients that need one.
    /// </summary>
    public void Publish(World world, IReadOnlyList<HubClient> clients, int sendRate)
    {
        Collect();
        _active.Clear();
        for (int i = 0; i < clients.Count; i++)
            if (clients[i].Phase == ClientPhase.Active) _active.Add(clients[i]);

        CollectWanted(world, _active);
        if (_active.Count == 0)
        {
            _cadence.Reset();

            // Keep world.Snapshot fresh while an empty server ticks unpaused (navmesh runtime overlay, building sync, first-join fallback).
            if (world.Tick != world.Snapshot.Tick) world.EnsurePublished();

            // With nobody to send to, what the collector holds is not kept for the first client that joins.
            world.EventCollector?.Seal();
            return;
        }

        PublishActive(world, sendRate);
    }

    /// <summary>
    /// Keep a stopped world's last state and keyframes available even on a tick the running cadence would skip.
    /// </summary>
    void PublishActive(World world, int sendRate)
    {
        long tick = world.Tick;
        double now = SendTime(world, tick);
        bool stopped = Stopped(world);
        if (stopped) _cadence.Reset();
        else if (world.Settings.Server is { AdaptiveSendRate: true } && !_cadence.Allows(tick, _previousTick, now, sendRate)) return;

        double interval = 1.0 / Math.Max(1, sendRate);
        if (tick == _previousTick && IsRepublishedWhilePaused(world)) SendPaused(world, _active, tick, now, interval);
        else if (tick == _previousTick) Resend(_active, stopped);
        else if (_previousTick is not { } last || tick < last || stopped || now + DeadlineTolerance >= _due)
            Send(world, _active, tick, now, interval);
    }

    /// <summary>
    /// A running host sends against real time, independent of how fast it actually ticks. A manually stepped world without a host clock
    /// advances by the simulated seconds instead.
    /// </summary>
    static double SendTime(World world, long tick) => world.ClockMode is null
        ? tick / SimulationClock.TickRate
        : Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>
    /// Keep a steady phase. At startup or after a stall put the host deadline between adjacent ticks, so scheduler noise at 30 Hz
    /// does not turn a pair of two-tick gaps into a three and a one. A manually stepped world has exact tick times.
    /// </summary>
    double NextDue(World world, double now, double interval)
    {
        double next = _due + interval;
        if (_previousTick is not null && next > now + DeadlineTolerance && next <= now + interval + DeadlineTolerance) return next;

        double lead = world.ClockMode is null ? 0 : Math.Min(0.5 / SimulationClock.TickRate, interval / 4);

        return now + interval - lead;
    }

    /// <summary>
    /// Whether the world's clock stands (paused, or held while zones load): its tick will not move on, so a tick the send interval skipped is sent
    /// now, else the clients would keep the snapshot from before the pause (the pause, its votes and the last moves unseen).
    /// </summary>
    static bool Stopped(World world) => world.ClockMode is { } mode && (mode.Speed == 0 || mode.LoadingHold);

    /// <summary>
    /// Whether the world, whose tick has not moved, published again since the last send (a paused world does when the pause, the selection, the
    /// pointer or a window changes what its snapshot says) and the last such send is not just made.
    /// </summary>
    bool IsRepublishedWhilePaused(World world) =>
        !ReferenceEquals(world.Snapshot, _previousSnapshot) && Stopwatch.GetElapsedTime(_pausedSendAt).TotalMilliseconds >= PausedSendMs;

    /// <summary>
    /// Sends a paused world's new publish against the last send. Each client keeps its own baseline and pacing.
    /// </summary>
    void SendPaused(World world, List<HubClient> active, long tick, double now, double interval)
    {
        if (!_running.IsCompleted) return;

        _pausedSendAt = Stopwatch.GetTimestamp();
        Send(world, active, tick, now, interval);
    }

    /// <summary>
    /// Tells the world's event collector which streams the clients want together (none while no client is active): a stream nobody wants is not
    /// collected.
    /// </summary>
    static void CollectWanted(World world, List<HubClient> active)
    {
        if (world.EventCollector is not { } collector) return;

        var wanted = EventStreams.None;
        for (int i = 0; i < active.Count; i++) wanted |= active[i].WantedStreams.Collected();
        if (collector.Wanted != wanted) collector.Wanted = wanted;
    }

    /// <summary>
    /// The world has not moved since the last send: its keyframes go to the clients that need them (a client that just joined, or fell back), and
    /// while it stands (<paramref name="standing"/>; no new send comes to bring them up to date) its deltas to those the pacing held.
    /// </summary>
    void Resend(List<HubClient> active, bool standing)
    {
        if (!Collect() || _previous is not { } send) return;

        for (int i = 0; i < active.Count; i++)
        {
            var c = active[i];
            if ((c.NeedsResync || (standing && FanOut.IsBehind(c, send))) && Holds(send, c)) _targets.Add(c);
        }

        if (_targets.Count == 0) return;

        _running = threads.Run(() => FanOutSafely(send, _targets, catchUp: true, events: null));
    }

    /// <summary>
    /// Whether <paramref name="send"/> carries the overlays of the client's faction and seat (a client seated after the send was encoded is not in it).
    /// </summary>
    static bool Holds(ReplicationSend send, HubClient client) =>
        client.Seat is { } seat && send.Holds(seat.Id, client.FactionIndex);

    /// <summary>
    /// Takes the capture of the send of <paramref name="tick"/> and starts its encode and fan-out on a worker; none when the last send is still in
    /// flight. The next send is due <paramref name="interval"/> seconds on (<see cref="NextDue"/>).
    /// </summary>
    void Send(World world, List<HubClient> active, long tick, double now, double interval)
    {
        if (!Collect())
        {
            stats.CountSkippedBusy();
            return;
        }

        long publishStart = Stopwatch.GetTimestamp();

        // Without a send to take deltas against, no client's baseline can be continued.
        if (_previous is null)
        {
            foreach (var client in active) client.NeedsResync = true;
        }

        world.EnsurePublished();
        long start = Stopwatch.GetTimestamp();
        if (Capture(world, active) is not { } capture) return;

        stats.Capture.Add(HubStats.MsSince(start));

        // The events since the last send are sealed on the tick thread, after the publish they go with.
        var collector = world.EventCollector;
        var events = collector?.Seal();
        (WorldEventCollector, long)? sealedEvents = collector is null ? null : (collector, collector.SealedFrom);
        var before = (_previous, _previousTick, _previousSnapshot);
        (_previousTick, _previousSnapshot, _due) = (tick, world.Snapshot, NextDue(world, now, interval));

        // The worker takes the full list and the tick thread continues with the empty one, even if it runs ahead of the send.
        (_active, _targets) = (_targets, active);
        _running = threads.Run(() => Finish(capture, before, active, events, sealedEvents));
        _cadence.ObserveCapture(Stopwatch.GetElapsedTime(publishStart).TotalSeconds);
    }

    /// <summary>
    /// The capture of the world's last publish with the parts of the seats in play; null when it failed (logged; the clients get the next send as a
    /// delta against the last good one).
    /// </summary>
    ReplicationCapture? Capture(World world, List<HubClient> active)
    {
        try
        {
            _wantedSeats.Clear();
            foreach (var client in active) _wantedSeats.Add(client.Seat!.Id);

            return ReplicationCapture.Take(world, _wantedSeats);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogFailure("capture failed", e);
            return null;
        }
    }

    /// <summary>
    /// The worker's part of a send: encodes <paramref name="capture"/> against the last send and fans it out, then reports to the tick thread. A
    /// send whose capture the ring overwrote meanwhile, or whose encode failed, is not fanned out and leaves the last send as it was.
    /// </summary>
    void Finish(ReplicationCapture capture, (ReplicationSend?, long?, WorldSnapshot?) before, List<HubClient> active, WorldEventSend? events,
        (WorldEventCollector, long)? sealedEvents)
    {
        var send = EncodeIntact(capture, before.Item1);
        _finished = send is null ? new Finished(null, before.Item2, before.Item3, sealedEvents) : new Finished(send, null, null);
        if (send is null) return;

        stats.CountSend();
        FanOutSafely(send, active, catchUp: false, events);

        // A successful send replaces the previous baseline. Release its source references before the tick thread collects the result.
        before.Item1?.DetachSources(send);
    }

    /// <summary>
    /// The encode of <paramref name="capture"/> against <paramref name="previous"/>, on the send threads; null when it failed (logged) or the
    /// ring refilled the captured characters before it ended (counted).
    /// </summary>
    ReplicationSend? EncodeIntact(ReplicationCapture capture, ReplicationSend? previous)
    {
        long start = Stopwatch.GetTimestamp();

        try
        {
            if (!capture.IsIntact) return Abandon();

            var send = ReplicationSend.Encode(capture, previous, newEpoch: false, ParallelFor);
            if (!capture.IsIntact) return Abandon();

            stats.Encode.Add(HubStats.MsSince(start));
            return send;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogFailure("encode failed", e);
            return null;
        }
    }

    /// <summary>
    /// Counts a send abandoned because the ring overwrote its capture.
    /// </summary>
    ReplicationSend? Abandon()
    {
        stats.CountAbandoned();
        return null;
    }

    /// <summary>
    /// Runs <paramref name="body"/> for 0..<paramref name="count"/>-1 on the send threads.
    /// </summary>
    void ParallelFor(int count, Action<int> body) => Parallel.For(0, count, _encodeOptions, body);

    /// <summary>
    /// Logs a failure of the send for the first time and every hundredth.
    /// </summary>
    void LogFailure(string what, Exception e)
    {
        if (Interlocked.Increment(ref _failures) % 100 == 1) Console.Error.WriteLine($"hub       {what} ({_failures}): {e}");
    }

    /// <summary>
    /// Runs the fan-out; a failure is logged and every client restarts from keyframes (it may have been half done).
    /// </summary>
    void FanOutSafely(ReplicationSend send, List<HubClient> clients, bool catchUp, WorldEventSend? events)
    {
        try
        {
            fanOut.Run(send, clients, catchUp, events);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"hub       fan-out failed: {e}");
            foreach (var client in clients) client.NeedsResync = true;
        }
    }
}
