using System.Collections.Concurrent;
using System.Diagnostics;
using Meitou.Data.World;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Builds each client's frame of a send and queues it on the client's connection (docs/replication.md "Transport and fan-out"): the zones in the
/// 3 x 3 block round its seat's view (a keyframe for a zone it does not hold, a delta for one it does, a leave for one it lost), the global part, and
/// its faction's and seat's overlays. Runs on worker threads, one client on one thread at a time; it reads only the send's immutable segments, the
/// client's baselines and the seat's atomically read view.
/// </summary>
sealed class FanOut(HubSettings settings, HubStats stats) : IDisposable
{
    #region Run

    /// <summary>
    /// Reusable worker scratch instances pooled across sends so each send avoids allocating fresh frame builders and hash sets.
    /// </summary>
    readonly ConcurrentBag<Worker> _workers = [];

    /// <summary>
    /// Cached parallel options for <see cref="Run"/>.
    /// </summary>
    readonly ParallelOptions _parallelOptions = new() { MaxDegreeOfParallelism = Math.Max(1, settings.FanOutThreads) };

    /// <summary>
    /// Buffers one worker reuses across clients and the time it spent.
    /// </summary>
    sealed class Worker
    {
        /// <summary>
        /// Rented only on sends with events.
        /// </summary>
        WireWriter? _eventWriter;

        /// <summary>
        /// The frame being built.
        /// </summary>
        public FrameBuilder Frame { get; } = new();

        /// <summary>
        /// The zones the client being served leaves.
        /// </summary>
        public List<int> Leaving { get; } = [];

        /// <summary>
        /// The keys of the zones the client being served sees: round its view and round its own characters.
        /// </summary>
        public HashSet<int> Wanted { get; } = [];

        /// <summary>
        /// The wanted zones as coordinates for the current event viewer.
        /// </summary>
        public HashSet<ZoneCoordinate> EventZones { get; } = [];

        /// <summary>
        /// Indices of the events admitted to one segment.
        /// </summary>
        public List<int> Admitted { get; } = [];

        /// <summary>
        /// The event segment being assembled before the frame copies it.
        /// </summary>
        public WireWriter EventWriter => _eventWriter ??= new WireWriter();

        /// <summary>
        /// The milliseconds spent building frames.
        /// </summary>
        public double WorkMs { get; set; }

        /// <summary>
        /// Resets per-send state before returning to the pool.
        /// </summary>
        public void Reset()
        {
            WorkMs = 0;
            Leaving.Clear();
            Wanted.Clear();
            EventZones.Clear();
            Admitted.Clear();
        }

        /// <summary>
        /// Returns rented writer buffers when the hub shuts down.
        /// </summary>
        public void Dispose()
        {
            Frame.Dispose();
            _eventWriter?.Dispose();
        }
    }

    /// <summary>
    /// Returns every pooled worker's rented buffers on hub shutdown.
    /// </summary>
    public void Dispose()
    {
        while (_workers.TryTake(out var worker)) worker.Dispose();
    }

    /// <summary>
    /// Sends <paramref name="send"/> to <paramref name="clients"/> (with <paramref name="catchUp"/>, a resend of a standing world: only those that need a
    /// resync or were not sent it), on up to <see cref="HubSettings.FanOutThreads"/> threads, each with its segment of <paramref name="events"/> (null:
    /// none); returns when every client has its frame queued or is held.
    /// </summary>
    public void Run(ReplicationSend send, IReadOnlyList<HubClient> clients, bool catchUp, WorldEventSend? events = null)
    {
        long start = Stopwatch.GetTimestamp();
        var zones = send.Zones as IReadOnlySet<int> ?? send.Zones.ToHashSet();
        var targets = catchUp ? clients.Where(c => IsBehind(c, send)).ToList() : clients;
        double workMs = 0;
        var gate = new object();

        Parallel.ForEach(targets, _parallelOptions, RentWorker, (client, _, worker) => Serve(client, send, zones, events, catchUp, worker), worker =>
        {
            lock (gate) workMs += worker.WorkMs;
            worker.Reset();
            _workers.Add(worker);
        });

        stats.FanOutWork.Add(workMs);
        stats.FanOutWall.Add(HubStats.MsSince(start));
    }

    /// <summary>
    /// Rents a pooled worker or creates a new one when the pool is empty, pinning the fan-out thread to background E-cores when configured.
    /// </summary>
    Worker RentWorker()
    {
        Platform.LinuxAffinity.PinCurrentToBackground();
        return _workers.TryTake(out var worker) ? worker : new Worker();
    }

    /// <summary>
    /// Whether <paramref name="client"/> lacks <paramref name="send"/>: it needs a resync, or its last frame was of an older send.
    /// </summary>
    public static bool IsBehind(HubClient client, ReplicationSend send) => client.NeedsResync || !ReferenceEquals(client.Base, send);

    #endregion

    #region One client

    /// <summary>
    /// The most sends' events a held client keeps.
    /// </summary>
    const int MaxHeldEvents = 128;

    /// <summary>
    /// <see cref="SendTo"/> with the time it took added to the worker's.
    /// </summary>
    Worker Serve(HubClient client, ReplicationSend send, IReadOnlySet<int> zones, WorldEventSend? events, bool catchUp, Worker worker)
    {
        long start = Stopwatch.GetTimestamp();
        SendTo(client, send, zones, events, catchUp, worker);
        worker.WorkMs += HubStats.MsSince(start);
        return worker;
    }

    /// <summary>
    /// Builds and queues <paramref name="client"/>'s frame of <paramref name="send"/>, its deltas made from the last send the client was sent; a client
    /// the pacing holds gets none, and its events wait for its next frame.
    /// </summary>
    void SendTo(HubClient client, ReplicationSend send, IReadOnlySet<int> zones, WorldEventSend? events, bool catchUp, Worker worker)
    {
        var seat = client.Seat;
        var connection = client.Connection;
        if (seat is null || !connection.IsOpen) return;

        if (!MayServe(client, catchUp))
        {
            Hold(client, events);
            return;
        }

        bool reset = client.TakeResync() || (client.Base is { } held && held.Epoch != send.Epoch);
        if (reset) Restart(client);

        bool whole = !client.HasGlobal;
        if (events is not null) client.HeldEvents.Add(events);

        var frame = worker.Frame;
        frame.Begin(reset ? FrameFlags.Reset : FrameFlags.None, send.Epoch, send.Tick);
        WriteGlobal(client, send, frame);
        WriteFaction(client, send, frame);
        WriteSeat(client, seat.Id, send, frame);
        WriteZones(client, seat.ViewPosition ?? client.FallbackView, send, zones, worker);
        WriteEvents(client, seat.Id, worker);

        Queue(client, send, frame.Message, whole);
    }

    /// <summary>
    /// Whether the client gets a frame now. One that needs a resync waits until its queue has drained to a quarter of the limit; one held past
    /// <see cref="HubSettings.MaxHeld"/> and more sends than the slowest stride is made to resync (the last resort); the others are paced (<see cref="SendPacer"/>) and held while their
    /// queue is over the limit.
    /// </summary>
    bool MayServe(HubClient client, bool catchUp)
    {
        var connection = client.Connection;
        if (client.NeedsResync) return connection.QueuedBytes <= settings.MaxQueuedBytes / 4;

        if (client.Pacer.HeldFor > settings.MaxHeld.TotalSeconds && client.Pacer.HeldSends > SendPacer.MaxStride)
        {
            ForceResync(client);
            return false;
        }

        int whole = client.WholeFrameQueued;
        bool paced = catchUp ? client.Pacer.MayCatchUp(connection, whole, client.PingMs) : client.Pacer.TakeSend(connection, whole, client.PingMs);
        return paced && connection.QueuedBytes - whole <= settings.MaxQueuedBytes;
    }

    /// <summary>
    /// Keeps the events of a send the client is not sent for its next frame (the oldest are let go past <see cref="MaxHeldEvents"/>: they are display
    /// only).
    /// </summary>
    void Hold(HubClient client, WorldEventSend? events)
    {
        stats.CountFrameHeld();
        if (events is null) return;

        client.HeldEvents.Add(events);
        if (client.HeldEvents.Count > MaxHeldEvents) client.HeldEvents.RemoveAt(0);
    }

    /// <summary>
    /// Queues the frame built for <paramref name="client"/>: the send becomes its baseline. A frame the connection refuses leaves the client's
    /// baselines unknown, so it resyncs.
    /// </summary>
    void Queue(HubClient client, ReplicationSend send, ReadOnlySpan<byte> message, bool whole)
    {
        client.HeldEvents.Clear();

        if (!client.Connection.TrySend(message))
        {
            ForceResync(client);
            return;
        }

        stats.CountFrameSent(message.Length);
        if (whole) NoteWholeFrame(client, message.Length);

        client.Base = send;
        client.Pacer.Sent();
    }

    /// <summary>
    /// Makes the client restart every stream from its keyframe, counting a dropped frame; the old send its deltas were made from is let go.
    /// </summary>
    void ForceResync(HubClient client)
    {
        client.Base = null;
        client.NeedsResync = true;
        stats.CountFrameDropped();
    }

    /// <summary>
    /// Remembers a frame that sent the whole view, so the back-pressure leaves its bytes out until they are through.
    /// </summary>
    static void NoteWholeFrame(HubClient client, int bytes)
    {
        client.WholeFrameBytes = bytes;
        client.WholeFrameEnd = client.Connection.BytesSent + client.Connection.QueuedBytes;
    }

    /// <summary>
    /// Forgets what the client holds of each stream for a reset frame, counting it when the client had frames before. The zones it holds stay
    /// listed: each that is still wanted is sent whole again, each that is not gets a leave.
    /// </summary>
    static void Restart(HubClient client)
    {
        if (client.HasGlobal) client.Resyncs++;

        client.ForgetStreams();
    }

    #endregion

    #region Streams

    /// <summary>
    /// The public part that belongs to no zone: its keyframe the first time, its delta from the client's last send (when not empty) after.
    /// </summary>
    static void WriteGlobal(HubClient client, ReplicationSend send, FrameBuilder frame)
    {
        if (!client.HasGlobal)
        {
            frame.Segment(SegmentKind.Global, 0, true, send.GlobalKeyframePacked());
            client.HasGlobal = true;
            return;
        }

        var delta = send.GlobalPacked(client.Base);
        if (!delta.Bytes.IsEmpty) frame.Segment(SegmentKind.Global, 0, false, delta);
    }

    /// <summary>
    /// The faction overlay: a keyframe when the client holds none of this faction, else its delta from the client's last send when not empty.
    /// </summary>
    static void WriteFaction(HubClient client, ReplicationSend send, FrameBuilder frame)
    {
        int faction = client.FactionIndex;
        if (faction < 0) return;

        bool keyframe = client.BaselineFaction != faction;
        client.BaselineFaction = faction;
        var bytes = keyframe ? send.FactionKeyframePacked(faction) : send.FactionPacked(faction, client.Base);
        if (keyframe || !bytes.Bytes.IsEmpty) frame.Segment(SegmentKind.Faction, faction, keyframe, bytes);
    }

    /// <summary>
    /// The seat overlay, as <see cref="WriteFaction"/>.
    /// </summary>
    static void WriteSeat(HubClient client, int seat, ReplicationSend send, FrameBuilder frame)
    {
        bool keyframe = client.BaselineSeat != seat;
        client.BaselineSeat = seat;
        var bytes = keyframe ? send.SeatKeyframePacked(seat) : send.SeatPacked(seat, client.Base);
        if (keyframe || !bytes.Bytes.IsEmpty) frame.Segment(SegmentKind.Seat, seat, keyframe, bytes);
    }

    /// <summary>
    /// The events the client wants of the sends since its last frame (<see cref="HubClient.HeldEvents"/>, this one's last), in the zones it sees
    /// or addressed to it: a segment for each send, in order (none when it wants no stream).
    /// </summary>
    void WriteEvents(HubClient client, int seat, Worker worker)
    {
        if (client.WantedStreams == EventStreams.None) return;
        if (!client.HeldEvents.Exists(static send => send.Events.Count > 0)) return;

        worker.EventZones.Clear();
        foreach (int key in worker.Wanted) worker.EventZones.Add(ZoneKeys.ZoneOf(key));

        var viewer = new EventViewer(client.FactionIndex, seat, client.WantedStreams, worker.EventZones);

        foreach (var events in client.HeldEvents)
        {
            var segment = events.WriteSegment(viewer, worker.EventWriter, worker.Admitted);
            if (segment.IsEmpty) continue;

            worker.Frame.Segment(SegmentKind.Events, 0, false, segment);
            stats.CountEventBytes(segment.Length);
        }
    }

    /// <summary>
    /// The zones round <paramref name="view"/> and round the client's own characters that have content: a leave for each the client held and no longer
    /// takes in, then a keyframe for each it does not hold (or holds no baseline of, after a restart, or one its last send lacks) and a delta from its
    /// last send (when not empty) for each it does.
    /// </summary>
    static void WriteZones(HubClient client, System.Numerics.Vector3? view, ReplicationSend send, IReadOnlySet<int> zones, Worker worker)
    {
        worker.Wanted.Clear();
        if (view is { } at) worker.Wanted.UnionWith(ZoneKeys.Around(ZoneKeys.KeyAt(at.X, at.Z)));

        worker.Wanted.UnionWith(send.OwnZones(client.FactionIndex));

        WriteLeaves(client, zones, worker);
        bool restarted = client.ZonesStale;
        foreach (int key in worker.Wanted)
        {
            if (zones.Contains(key)) WriteZone(client, key, send, restarted, worker.Frame);
        }

        client.ZonesStale = false;
    }

    /// <summary>
    /// One wanted zone: its keyframe when the client does not hold it, has restarted or its last send lacks the zone, else its delta when not empty.
    /// </summary>
    static void WriteZone(HubClient client, int key, ReplicationSend send, bool restarted, FrameBuilder frame)
    {
        var delta = client.Zones.Add(key) || restarted ? null : send.ZoneDeltaPacked(key, client.Base);

        if (delta is null) frame.Segment(SegmentKind.Zone, key, true, send.ZoneKeyframePacked(key));
        else if (!delta.Bytes.IsEmpty) frame.Segment(SegmentKind.Zone, key, false, delta);
    }

    /// <summary>
    /// A leave for each zone the client holds that is no longer in the wanted ones or has no content any more.
    /// </summary>
    static void WriteLeaves(HubClient client, IReadOnlySet<int> zones, Worker worker)
    {
        worker.Leaving.Clear();
        foreach (int held in client.Zones)
        {
            if (!worker.Wanted.Contains(held) || !zones.Contains(held)) worker.Leaving.Add(held);
        }

        foreach (int key in worker.Leaving)
        {
            client.Zones.Remove(key);
            worker.Frame.ZoneLeave(key);
        }
    }

    #endregion
}
