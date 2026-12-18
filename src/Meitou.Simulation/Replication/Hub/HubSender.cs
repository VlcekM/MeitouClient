using System.Diagnostics;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Session;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The hub's send side (docs/replication.md "Transport and fan-out"): <see cref="ServerScaling.SendRate"/> times a second it takes what the world's
/// last publish holds for the clients on the tick thread (<see cref="ReplicationCapture"/>) and hands the encode and the fan-out to a worker, so the
/// world ticks on beside them. Only one send is in flight at a time: a send that falls due while the last one is still being encoded or fanned out
/// is not made (the next encode is made against the last one that was, so the deltas stay valid for every client that got it), and neither is one
/// whose capture the snapshot ring overwrote before the encode ended (<see cref="ReplicationCapture.IsIntact"/>). A send keeps nothing of the world
/// (<see cref="ReplicationSend"/>), and its keyframes can still be asked for later (<see cref="Resend"/>).
/// </summary>
sealed class HubSender(HubStats stats, FanOut fanOut, HubSettings settings)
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
    /// The snapshot object of <see cref="_previous"/>: a paused world publishes a new one at the same tick when its interface changes.
    /// </summary>
    WorldSnapshot? _previousSnapshot;

    /// <summary>
    /// The tick the next send is due at (<see cref="NextDue"/>); a fraction, as the ticks between two sends need not be whole.
    /// </summary>
    double _dueTick;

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
    /// How the encode's independent parts run beside the world's ticks: on the thread pool, on at most <see cref="HubSettings.EncodeThreads"/>
    /// threads.
    /// </summary>
    readonly ParallelOptions _encodeOptions = new() { MaxDegreeOfParallelism = Math.Max(1, settings.EncodeThreads) };

    /// <summary>
    /// How many captures or encodes failed (the log line is written for the first and every hundredth).
    /// </summary>
    int _failures;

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
        (_previousTick, _previousSnapshot) = (null, null);
    }

    /// <summary>
    /// Takes over the send the last job made (tick thread, once per frame, before anything reads <see cref="Epoch"/> or the last send).
    /// </summary>
    public void Collect()
    {
        if (!_running.IsCompleted || Interlocked.Exchange(ref _finished, null) is not { } done) return;

        if (done.Send is { } send) _previous = send;
        else (_previousTick, _previousSnapshot) = (done.Tick, done.Snapshot);

        if (done.Events is { } events) events.Collector.Reopen(events.From);
    }

    /// <summary>
    /// Sends the world's state to <paramref name="clients"/> when a send is due: an encode and a fan-out of its deltas; or, while the world's tick has
    /// not moved, a fan-out of the last send's keyframes to the clients that need one.
    /// </summary>
    public void Publish(World world, IReadOnlyList<HubClient> clients, int sendRate)
    {
        Collect();
        var active = clients.Where(c => c.Phase == ClientPhase.Active).ToArray();
        CollectWanted(world, active);
        if (active.Length == 0)
        {
            // With nobody to send to, what the collector holds is not kept for the first client that joins.
            world.EventCollector?.Seal();
            return;
        }

        long tick = world.Snapshot.Tick;
        double interval = TicksPerSend(world, sendRate);
        if (tick == _previousTick && IsRepublishedWhilePaused(world)) SendPaused(world, active, tick, interval);
        else if (tick == _previousTick) Resend(active, Stopped(world));
        else if (IsDue(world, tick, interval)) Send(world, active, tick, interval);
    }

    /// <summary>
    /// Whether a send of <paramref name="tick"/>, which is not the last send's, is due: the first one, one of a world that went back, one at or
    /// past <see cref="_dueTick"/>, one <paramref name="interval"/> ticks past the last (the speed fell since the due tick was set), or any
    /// while the world stands (<see cref="Stopped"/>).
    /// </summary>
    bool IsDue(World world, long tick, double interval) =>
        _previousTick is not { } last || tick < last || tick >= _dueTick || tick - last >= interval || Stopped(world);

    /// <summary>
    /// The ticks between two sends at the world's speed, so the clients get <paramref name="sendRate"/> sends a real second at every speed: the
    /// ticks a real second runs over the sends it holds, at least 1 (15 sends: 2 ticks at 1x, 4 at 2x, 10 at 5x). The speed is the one asked
    /// for, so a server that cannot keep it sends less often. A world without a clock runs at 1x.
    /// </summary>
    static double TicksPerSend(World world, int sendRate)
    {
        double speed = world.ClockMode?.Speed ?? 1;

        return Math.Max(1, SimulationClock.TickRate * speed / Math.Max(1, sendRate));
    }

    /// <summary>
    /// The tick the send after the one made at <paramref name="tick"/> is due: <paramref name="interval"/> past the tick this one was due, so a
    /// send that came a tick late (a loop frame runs a whole number of ticks) or an interval that is no whole number of ticks does not lower
    /// the rate; past <paramref name="tick"/> itself when that is not ahead of it (a stall) or further than an interval off (the speed changed).
    /// </summary>
    double NextDue(long tick, double interval)
    {
        double next = _dueTick + interval;

        return next > tick && next <= tick + interval ? next : tick + interval;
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
    void SendPaused(World world, HubClient[] active, long tick, double interval)
    {
        if (!_running.IsCompleted) return;

        _pausedSendAt = Stopwatch.GetTimestamp();
        Send(world, active, tick, interval);
    }

    /// <summary>
    /// Tells the world's event collector which streams the clients want together (none while no client is active): a stream nobody wants is not
    /// collected.
    /// </summary>
    static void CollectWanted(World world, HubClient[] active)
    {
        if (world.EventCollector is not { } collector) return;

        var wanted = active.Aggregate(EventStreams.None, static (all, client) => all | client.WantedStreams.Collected());
        if (collector.Wanted != wanted) collector.Wanted = wanted;
    }

    /// <summary>
    /// The world has not moved since the last send: its keyframes go to the clients that need them (a client that just joined, or fell back), and
    /// while it stands (<paramref name="standing"/>; no new send comes to bring them up to date) its deltas to those the pacing held.
    /// </summary>
    void Resend(HubClient[] active, bool standing)
    {
        if (_previous is not { } send || !_running.IsCompleted) return;

        var waiting = active.Where(c => (c.NeedsResync || (standing && FanOut.IsBehind(c, send))) && Holds(send, c)).ToArray();
        if (waiting.Length > 0) _running = Task.Run(() => FanOutSafely(send, waiting, catchUp: true, events: null));
    }

    /// <summary>
    /// Whether <paramref name="send"/> carries the overlays of the client's faction and seat (a client seated after the send was encoded is not in it).
    /// </summary>
    static bool Holds(ReplicationSend send, HubClient client) =>
        client.Seat is { } seat && send.SeatIds.Contains(seat.Id) && send.Factions.Contains(client.FactionIndex);

    /// <summary>
    /// Takes the capture of the send of <paramref name="tick"/> and starts its encode and fan-out on a worker; none when the last send is still in
    /// flight. The next send is due <paramref name="interval"/> ticks on (<see cref="NextDue"/>).
    /// </summary>
    void Send(World world, HubClient[] active, long tick, double interval)
    {
        if (!_running.IsCompleted)
        {
            stats.CountSkippedBusy();
            return;
        }

        // Without a send to take deltas against, no client's baseline can be continued.
        if (_previous is null) Array.ForEach(active, c => c.NeedsResync = true);

        long start = Stopwatch.GetTimestamp();
        if (Capture(world, active) is not { } capture) return;

        stats.Capture.Add(HubStats.MsSince(start));

        // The events since the last send are sealed on the tick thread, after the publish they go with.
        var collector = world.EventCollector;
        var events = collector?.Seal();
        (WorldEventCollector, long)? sealedEvents = collector is null ? null : (collector, collector.SealedFrom);
        var before = (_previous, _previousTick, _previousSnapshot);
        (_previousTick, _previousSnapshot, _dueTick) = (tick, world.Snapshot, NextDue(tick, interval));
        _running = Task.Run(() => Finish(capture, before, active, events, sealedEvents));
    }

    /// <summary>
    /// The capture of the world's last publish with the parts of the seats in play; null when it failed (logged; the clients get the next send as a
    /// delta against the last good one).
    /// </summary>
    ReplicationCapture? Capture(World world, HubClient[] active)
    {
        try
        {
            return ReplicationCapture.Take(world, active.Select(c => c.Seat!.Id).ToList());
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
    void Finish(ReplicationCapture capture, (ReplicationSend?, long?, WorldSnapshot?) before, HubClient[] active, WorldEventSend? events,
        (WorldEventCollector, long)? sealedEvents)
    {
        var send = EncodeIntact(capture, before.Item1);
        _finished = send is null ? new Finished(null, before.Item2, before.Item3, sealedEvents) : new Finished(send, null, null);
        if (send is null) return;

        stats.CountSend();
        FanOutSafely(send, active, catchUp: false, events);
    }

    /// <summary>
    /// The encode of <paramref name="capture"/> against <paramref name="previous"/>, on this thread and the pool; null when it failed (logged) or the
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
    /// Runs <paramref name="body"/> for 0..<paramref name="count"/>-1 on the thread pool.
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
    void FanOutSafely(ReplicationSend send, HubClient[] clients, bool catchUp, WorldEventSend? events)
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
