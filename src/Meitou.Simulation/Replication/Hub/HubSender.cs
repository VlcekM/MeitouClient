using System.Diagnostics;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The hub's send side, on the tick thread (docs/replication.md "Transport and fan-out"): once in <see cref="ServerScaling.SendTicks"/> ticks it
/// encodes the world's last publish (<see cref="ReplicationSend.Encode"/>, serial) and hands the fan-out to a worker. Only one send's fan-out runs
/// at a time: a send that falls due while the last one is still being fanned out is not made (the next encode is made against the last one that
/// was, so the deltas stay valid for every client that got it). A send keeps nothing of the world (<see cref="ReplicationSend"/>), so its fan-out
/// may run while the world ticks on, and its keyframes can still be asked for later (<see cref="Resend"/>).
/// </summary>
sealed class HubSender(HubStats stats, FanOut fanOut)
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
    /// When the last send of a paused world's republish was made (the clock's ticks, <see cref="Stopwatch.GetTimestamp"/>).
    /// </summary>
    long _pausedSendAt;

    /// <summary>
    /// The least time between two sends of a paused world's republishes, in milliseconds (each is a whole new epoch of keyframes).
    /// </summary>
    const int PausedSendMs = 200;

    /// <summary>
    /// The fan-out in flight (completed when none is).
    /// </summary>
    Task _running = Task.CompletedTask;

    /// <summary>
    /// How many encodes failed (the log line is written for the first and every hundredth).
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
        (_previousTick, _previousSnapshot) = (null, null);
    }

    /// <summary>
    /// Sends the world's state to <paramref name="clients"/> when a send is due: an encode and a fan-out of its deltas; or, while the world's tick has
    /// not moved, a fan-out of the last send's keyframes to the clients that need one.
    /// </summary>
    public void Publish(World world, IReadOnlyList<HubClient> clients, int sendTicks)
    {
        var active = clients.Where(c => c.Phase == ClientPhase.Active).ToArray();
        CollectWanted(world, active);
        if (active.Length == 0)
        {
            // With nobody to send to, what the collector holds is not kept for the first client that joins.
            world.EventCollector?.Seal();
            return;
        }

        long tick = world.Snapshot.Tick;
        if (tick == _previousTick && IsRepublishedWhilePaused(world)) SendPaused(world, active, tick);
        else if (tick == _previousTick) Resend(active);
        else if (_previousTick is not { } last || tick < last || tick - last >= sendTicks) Send(world, active, tick);
    }

    /// <summary>
    /// Whether the world, whose tick has not moved, published again since the last send (a paused world does when the pause, the selection, the
    /// pointer or a window changes what its snapshot says) and the last such send is not just made.
    /// </summary>
    bool IsRepublishedWhilePaused(World world) =>
        !ReferenceEquals(world.Snapshot, _previousSnapshot) && Stopwatch.GetElapsedTime(_pausedSendAt).TotalMilliseconds >= PausedSendMs;

    /// <summary>
    /// Sends a paused world's republish: the same tick cannot continue the last send's deltas, so it is a new epoch and every client starts from
    /// keyframes.
    /// </summary>
    void SendPaused(World world, HubClient[] active, long tick)
    {
        if (!_running.IsCompleted) return;

        Array.ForEach(active, c => c.NeedsResync = true);
        _pausedSendAt = Stopwatch.GetTimestamp();
        Send(world, active, tick);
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
    /// The world has not moved since the last send: its keyframes go to the clients that need them (a client that just joined, or fell back).
    /// </summary>
    void Resend(HubClient[] active)
    {
        if (_previous is not { } send || !_running.IsCompleted) return;

        var waiting = active.Where(c => c.NeedsResync && Holds(send, c)).ToArray();
        if (waiting.Length > 0) _running = Task.Run(() => FanOutSafely(send, waiting, onlyResync: true, events: null));
    }

    /// <summary>
    /// Whether <paramref name="send"/> carries the overlays of the client's faction and seat (a client seated after the send was encoded is not in it).
    /// </summary>
    static bool Holds(ReplicationSend send, HubClient client) =>
        client.Seat is { } seat && send.SeatIds.Contains(seat.Id) && send.Factions.Contains(client.FactionIndex);

    /// <summary>
    /// Encodes the send of <paramref name="tick"/> and starts its fan-out; none when the last fan-out is still running.
    /// </summary>
    void Send(World world, HubClient[] active, long tick)
    {
        if (!_running.IsCompleted)
        {
            stats.CountSkippedBusy();
            return;
        }

        // Without a send to take deltas against, no client's baseline can be continued.
        if (_previous is null) Array.ForEach(active, c => c.NeedsResync = true);

        long start = Stopwatch.GetTimestamp();
        var send = Encode(world, active);
        if (send is null) return;

        stats.Encode.Add(HubStats.MsSince(start));
        stats.CountSend();
        (_previous, _previousTick, _previousSnapshot) = (send, tick, world.Snapshot);

        // The events since the last send are sealed on the tick thread, after the publish they go with.
        var events = world.EventCollector?.Seal();
        _running = Task.Run(() => FanOutSafely(send, active, onlyResync: false, events));
    }

    /// <summary>
    /// The encode of the world's last publish against the last send, with the overlays of the seats in play; null when it failed (logged; the
    /// clients get the next send as a delta against the last good one).
    /// </summary>
    ReplicationSend? Encode(World world, HubClient[] active)
    {
        try
        {
            var seats = active.Select(c => c.Seat!.Id).ToList();
            return ReplicationSend.Encode(world, _previous, seats, newEpoch: false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (_failures++ % 100 == 0) Console.Error.WriteLine($"hub       encode failed ({_failures}): {e}");

            return null;
        }
    }

    /// <summary>
    /// Runs the fan-out; a failure is logged and every client restarts from keyframes (it may have been half done).
    /// </summary>
    void FanOutSafely(ReplicationSend send, HubClient[] clients, bool onlyResync, WorldEventSend? events)
    {
        try
        {
            fanOut.Run(send, clients, onlyResync, events);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"hub       fan-out failed: {e}");
            foreach (var client in clients) client.NeedsResync = true;
        }
    }
}
