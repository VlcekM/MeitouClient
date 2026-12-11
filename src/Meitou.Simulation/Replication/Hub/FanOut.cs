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
sealed class FanOut(HubSettings settings, HubStats stats)
{
    #region Run

    /// <summary>
    /// What one worker thread holds: a frame writer, a list for the zones a client leaves, and the time it spent.
    /// </summary>
    sealed class Worker : IDisposable
    {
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
        /// The milliseconds spent building frames.
        /// </summary>
        public double WorkMs { get; set; }

        /// <summary>
        /// Gives the writer's buffer back.
        /// </summary>
        public void Dispose() => Frame.Dispose();
    }

    /// <summary>
    /// Sends <paramref name="send"/> to <paramref name="clients"/> (those that need a resync only, when <paramref name="onlyResync"/>), on up to
    /// <see cref="HubSettings.FanOutThreads"/> threads, each with its segment of <paramref name="events"/> (null: none); returns when every client has
    /// its frame queued or has been marked for a resync.
    /// </summary>
    public void Run(ReplicationSend send, IReadOnlyList<HubClient> clients, bool onlyResync, WorldEventSend? events = null)
    {
        long start = Stopwatch.GetTimestamp();
        var zones = send.Zones as IReadOnlySet<int> ?? send.Zones.ToHashSet();
        var targets = onlyResync ? clients.Where(c => c.NeedsResync).ToList() : clients;
        double workMs = 0;
        var gate = new object();
        var options = new ParallelOptions { MaxDegreeOfParallelism = settings.FanOutThreads };

        Parallel.ForEach(targets, options, () => new Worker(), (client, _, worker) => Serve(client, send, zones, events, worker), worker =>
        {
            lock (gate) workMs += worker.WorkMs;
            worker.Dispose();
        });

        stats.FanOutWork.Add(workMs);
        stats.FanOutWall.Add(HubStats.MsSince(start));
    }

    #endregion

    #region One client

    /// <summary>
    /// <see cref="SendTo"/> with the time it took added to the worker's.
    /// </summary>
    Worker Serve(HubClient client, ReplicationSend send, IReadOnlySet<int> zones, WorldEventSend? events, Worker worker)
    {
        long start = Stopwatch.GetTimestamp();
        SendTo(client, send, zones, events, worker);
        worker.WorkMs += HubStats.MsSince(start);
        return worker;
    }

    /// <summary>
    /// Builds and queues <paramref name="client"/>'s frame of <paramref name="send"/>; a client whose connection is backed up gets none and a resync
    /// instead.
    /// </summary>
    void SendTo(HubClient client, ReplicationSend send, IReadOnlySet<int> zones, WorldEventSend? events, Worker worker)
    {
        var seat = client.Seat;
        var connection = client.Connection;
        if (seat is null || !connection.IsOpen) return;

        if (IsBackedUp(client))
        {
            client.NeedsResync = true;
            stats.CountFrameDropped();
            return;
        }

        bool reset = client.TakeResync();
        if (reset) Restart(client);

        bool whole = !client.HasGlobal;

        var frame = worker.Frame;
        frame.Begin(reset ? FrameFlags.Reset : FrameFlags.None, send.Epoch, send.Tick);
        WriteGlobal(client, send, frame);
        WriteFaction(client, send, frame);
        WriteSeat(client, seat.Id, send, frame);
        WriteZones(client, seat.ViewPosition ?? client.FallbackView, send, zones, worker);
        WriteEvents(client, seat.Id, worker.Wanted, events, frame);

        if (!connection.TrySend(frame.Message))
        {
            client.NeedsResync = true;
            stats.CountFrameDropped();
            return;
        }

        stats.CountFrameSent(frame.Message.Length);
        if (whole) NoteWholeFrame(client, frame.Message.Length);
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
    /// Whether the client's connection holds too much to be given more: a frame skipped would break the chain of deltas, so it is followed by a
    /// reset once the queue has drained to a quarter of the limit. The last whole frame's bytes still queued do not count towards the limit.
    /// </summary>
    bool IsBackedUp(HubClient client)
    {
        int queued = client.Connection.QueuedBytes;
        if (client.NeedsResync) return queued > settings.MaxQueuedBytes / 4;

        return queued - client.WholeFrameQueued > settings.MaxQueuedBytes;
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
    /// The public part that belongs to no zone: its keyframe the first time, its delta (when not empty) after.
    /// </summary>
    static void WriteGlobal(HubClient client, ReplicationSend send, FrameBuilder frame)
    {
        if (!client.HasGlobal)
        {
            frame.Segment(SegmentKind.Global, 0, true, send.GlobalKeyframePacked());
            client.HasGlobal = true;
            return;
        }

        if (!send.Global().IsEmpty) frame.Segment(SegmentKind.Global, 0, false, send.GlobalPacked());
    }

    /// <summary>
    /// The faction overlay: a keyframe when the client holds none of this faction, else its delta when not empty.
    /// </summary>
    static void WriteFaction(HubClient client, ReplicationSend send, FrameBuilder frame)
    {
        int faction = client.FactionIndex;
        if (faction < 0) return;

        bool keyframe = client.BaselineFaction != faction;
        client.BaselineFaction = faction;
        var bytes = keyframe ? send.FactionKeyframePacked(faction) : send.FactionPacked(faction);
        if (keyframe || !bytes.Bytes.IsEmpty) frame.Segment(SegmentKind.Faction, faction, keyframe, bytes);
    }

    /// <summary>
    /// The seat overlay, as <see cref="WriteFaction"/>.
    /// </summary>
    static void WriteSeat(HubClient client, int seat, ReplicationSend send, FrameBuilder frame)
    {
        bool keyframe = client.BaselineSeat != seat;
        client.BaselineSeat = seat;
        var bytes = keyframe ? send.SeatKeyframePacked(seat) : send.SeatPacked(seat);
        if (keyframe || !bytes.Bytes.IsEmpty) frame.Segment(SegmentKind.Seat, seat, keyframe, bytes);
    }

    /// <summary>
    /// The events the client wants that happened since the send before, in the zones it sees (<paramref name="seen"/>) or addressed to it (none when
    /// it wants no stream).
    /// </summary>
    void WriteEvents(HubClient client, int seat, IReadOnlySet<int> seen, WorldEventSend? events, FrameBuilder frame)
    {
        if (events is null || client.WantedStreams == EventStreams.None) return;

        var viewer = new EventViewer(client.FactionIndex, seat, client.WantedStreams, seen.Select(ZoneKeys.ZoneOf).ToHashSet());
        var segment = events.Segment(viewer);
        if (segment.IsEmpty) return;

        frame.Segment(SegmentKind.Events, 0, false, segment);
        stats.CountEventBytes(segment.Length);
    }

    /// <summary>
    /// The zones round <paramref name="view"/> and round the client's own characters that have content: a leave for each the client held and no longer
    /// takes in, then a keyframe for each it does not hold (or holds no baseline of, after a restart) and a delta (when not empty) for each it does.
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
            if (!zones.Contains(key)) continue;

            if (client.Zones.Add(key) || restarted) worker.Frame.Segment(SegmentKind.Zone, key, true, send.ZoneKeyframePacked(key));
            else if (!send.ZoneDelta(key).IsEmpty) worker.Frame.Segment(SegmentKind.Zone, key, false, send.ZoneDeltaPacked(key));
        }

        client.ZonesStale = false;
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
