using System.Diagnostics;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Milliseconds of one kind of work: the last, a running average (a tenth of the change each time) and the most since <see cref="TakeMax"/>.
/// </summary>
public sealed class Timing
{
    /// <summary>
    /// Guards the three values (written by the tick thread or a worker, read by the log).
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The last time added.
    /// </summary>
    double _last;

    /// <summary>
    /// The running average.
    /// </summary>
    double _mean;

    /// <summary>
    /// The largest time since the last <see cref="TakeMax"/>.
    /// </summary>
    double _max;

    /// <summary>
    /// Adds a time.
    /// </summary>
    public void Add(double ms)
    {
        lock (_gate)
        {
            _mean = _mean == 0 ? ms : _mean + (ms - _mean) * 0.1;
            _last = ms;
            _max = Math.Max(_max, ms);
        }
    }

    /// <summary>
    /// The last time.
    /// </summary>
    public double Last
    {
        get
        {
            lock (_gate) return _last;
        }
    }

    /// <summary>
    /// The running average.
    /// </summary>
    public double Mean
    {
        get
        {
            lock (_gate) return _mean;
        }
    }

    /// <summary>
    /// The largest time since the last call, and starts over.
    /// </summary>
    public double TakeMax()
    {
        lock (_gate)
        {
            double max = _max;
            _max = 0;
            return max;
        }
    }
}

/// <summary>
/// One client as the hub's log shows it.
/// </summary>
/// <param name="Seat">Its seat (-1 before it has one).</param>
/// <param name="PlayerId">Its player id.</param>
/// <param name="Remote">Where it connected from.</param>
/// <param name="BytesPerSecond">What the socket took of its frames over the last second.</param>
/// <param name="QueuedBytes">What waits to be written.</param>
/// <param name="Resyncs">How many times it was sent keyframes again after the first.</param>
public sealed record ClientStats(int Seat, string? PlayerId, string Remote, double BytesPerSecond, int QueuedBytes, int Resyncs)
{
    /// <summary>
    /// Cumulative outbound UDP loss, or -1 when unavailable.
    /// </summary>
    internal long Loss { get; init; }

    /// <summary>
    /// Latest round trip in milliseconds, or -1 before the first sample.
    /// </summary>
    internal int PingMs { get; init; }

    /// <summary>
    /// How many sends a frame of the client's stands for (1: it gets every send; docs/replication.md "Pacing").
    /// </summary>
    public int Stride { get; init; } = 1;
}

/// <summary>
/// What the hub measures (docs/replication.md "Transport and fan-out"): the work of a send, the bytes, the clients. Written by the tick thread and the
/// fan-out workers, read by anyone.
/// </summary>
public sealed class HubStats
{
    /// <summary>
    /// Aggregate remote player input and connection totals. Access only on the frame thread between ticks.
    /// </summary>
    internal HubActivity Activity { get; } = new();

    /// <summary>
    /// Open seated clients past rules acceptance, sampled alongside <see cref="Clients"/>.
    /// </summary>
    internal int Seated { get; set; }

    /// <summary>
    /// Sends encoded.
    /// </summary>
    long _sends;

    /// <summary>
    /// Sends skipped.
    /// </summary>
    long _skippedBusy;

    /// <summary>
    /// Sends abandoned.
    /// </summary>
    long _abandoned;

    /// <summary>
    /// Frames queued.
    /// </summary>
    long _framesSent;

    /// <summary>
    /// Frames dropped.
    /// </summary>
    long _framesDropped;

    /// <summary>
    /// Frames held back by the pacing.
    /// </summary>
    long _framesHeld;

    /// <summary>
    /// Commands enqueued.
    /// </summary>
    long _commandsAccepted;

    /// <summary>
    /// Commands refused.
    /// </summary>
    long _commandsRefused;

    /// <summary>
    /// Event bytes queued.
    /// </summary>
    long _eventBytes;

    /// <summary>
    /// The largest frame queued since it was last taken.
    /// </summary>
    long _largestFrame;

    /// <summary>
    /// Players' chat lines delivered.
    /// </summary>
    long _chatLines;

    /// <summary>
    /// The characters of the players' chat lines delivered.
    /// </summary>
    long _chatCharacters;

    /// <summary>
    /// The characters sent to the chat translation service.
    /// </summary>
    long _chatTranslatedCharacters;

    /// <summary>
    /// The time the capture of a send took on the tick thread (<see cref="ReplicationCapture.Take"/>).
    /// </summary>
    public Timing Capture { get; } = new();

    /// <summary>
    /// The wall time of a send's encode on a worker, beside the world's ticks
    /// (<see cref="ReplicationSend.Encode(ReplicationCapture, ReplicationSend?, bool, Action{int, Action{int}})"/>).
    /// </summary>
    public Timing Encode { get; } = new();

    /// <summary>
    /// The bytes of events segments queued to clients (all clients, since the hub started).
    /// </summary>
    public long EventBytes => Interlocked.Read(ref _eventBytes);

    /// <summary>
    /// The bytes of the largest frame queued since the last log line (a client's first frame is the largest).
    /// </summary>
    public long TakeLargestFrame() => Interlocked.Exchange(ref _largestFrame, 0);

    /// <summary>
    /// The wall time of a send's fan-out, from its start to its last client.
    /// </summary>
    public Timing FanOutWall { get; } = new();

    /// <summary>
    /// The time spent building clients' frames in a send, added up over the clients and threads (the fan-out's CPU time).
    /// </summary>
    public Timing FanOutWork { get; } = new();

    /// <summary>
    /// The time the hub's pump (accepting, messages in, joins) took on the tick thread.
    /// </summary>
    public Timing Pump { get; } = new();

    /// <summary>
    /// Sends encoded.
    /// </summary>
    public long Sends => Interlocked.Read(ref _sends);

    /// <summary>
    /// Sends not made because the last send was still being encoded or fanned out.
    /// </summary>
    public long SkippedBusy => Interlocked.Read(ref _skippedBusy);

    /// <summary>
    /// Sends dropped after their capture because the snapshot ring overwrote the captured characters before the encode ended.
    /// </summary>
    public long Abandoned => Interlocked.Read(ref _abandoned);

    /// <summary>
    /// Frames queued to clients.
    /// </summary>
    public long FramesSent => Interlocked.Read(ref _framesSent);

    /// <summary>
    /// Frames not queued that made the client resync: the connection refused one, or the client was held past <see cref="HubSettings.MaxHeld"/>.
    /// </summary>
    public long FramesDropped => Interlocked.Read(ref _framesDropped);

    /// <summary>
    /// Frames not built for a client the pacing held (its stride, or a backed-up queue); its next frame is a delta from the last it was sent.
    /// </summary>
    public long FramesHeld => Interlocked.Read(ref _framesHeld);

    /// <summary>
    /// Commands that passed the gate and were enqueued.
    /// </summary>
    public long CommandsAccepted => Interlocked.Read(ref _commandsAccepted);

    /// <summary>
    /// Commands the gate refused or that could not be read.
    /// </summary>
    public long CommandsRefused => Interlocked.Read(ref _commandsRefused);

    /// <summary>
    /// Players' chat lines delivered since the hub started (docs/replication.md "Chat"); the server's own lines are not counted.
    /// </summary>
    public long ChatLines => Interlocked.Read(ref _chatLines);

    /// <summary>
    /// The characters of <see cref="ChatLines"/>, each Unicode code point one (as translation services bill them), spaces included.
    /// </summary>
    public long ChatCharacters => Interlocked.Read(ref _chatCharacters);

    /// <summary>
    /// The characters sent to the chat translation service, each target language counting a line again.
    /// </summary>
    public long ChatTranslatedCharacters => Interlocked.Read(ref _chatTranslatedCharacters);

    /// <summary>
    /// Clients connected (in any phase).
    /// </summary>
    public int Clients { get; internal set; }

    /// <summary>
    /// Bytes per second the sockets took over the last second, all clients.
    /// </summary>
    public double BytesPerSecond { get; internal set; }

    /// <summary>
    /// The clients as of the last second.
    /// </summary>
    public IReadOnlyList<ClientStats> PerClient { get; internal set; } = [];

    /// <summary>
    /// Counts an encoded send.
    /// </summary>
    internal void CountSend() => Interlocked.Increment(ref _sends);

    /// <summary>
    /// Counts a send skipped for a busy fan-out.
    /// </summary>
    internal void CountSkippedBusy() => Interlocked.Increment(ref _skippedBusy);

    /// <summary>
    /// Counts a send abandoned for an overwritten capture.
    /// </summary>
    internal void CountAbandoned() => Interlocked.Increment(ref _abandoned);

    /// <summary>
    /// Counts a frame of <paramref name="bytes"/> queued.
    /// </summary>
    internal void CountFrameSent(int bytes)
    {
        Interlocked.Increment(ref _framesSent);
        long seen;
        while (bytes > (seen = Interlocked.Read(ref _largestFrame)) && Interlocked.CompareExchange(ref _largestFrame, bytes, seen) != seen)
        {
        }
    }

    /// <summary>
    /// Counts the bytes of an events segment queued.
    /// </summary>
    internal void CountEventBytes(int bytes) => Interlocked.Add(ref _eventBytes, bytes);

    /// <summary>
    /// Counts characters sent to the chat translation service.
    /// </summary>
    internal void CountTranslated(long characters) => Interlocked.Add(ref _chatTranslatedCharacters, characters);

    /// <summary>
    /// Counts a player's chat line delivered: one line and its code points.
    /// </summary>
    internal void CountChat(string line)
    {
        Interlocked.Increment(ref _chatLines);
        Interlocked.Add(ref _chatCharacters, CodePoints(line));
    }

    /// <summary>
    /// The Unicode code points of <paramref name="text"/>: a character outside the Basic Multilingual Plane (an emoji) is one, not two.
    /// </summary>
    internal static int CodePoints(string text)
    {
        int count = 0;
        var runes = text.EnumerateRunes();
        while (runes.MoveNext()) count++;

        return count;
    }

    /// <summary>
    /// Counts a frame dropped.
    /// </summary>
    internal void CountFrameDropped() => Interlocked.Increment(ref _framesDropped);

    /// <summary>
    /// Counts a frame the pacing held.
    /// </summary>
    internal void CountFrameHeld() => Interlocked.Increment(ref _framesHeld);

    /// <summary>
    /// Counts a command by whether the gate took it.
    /// </summary>
    internal void CountCommand(bool accepted)
    {
        if (accepted) Interlocked.Increment(ref _commandsAccepted);
        else Interlocked.Increment(ref _commandsRefused);
    }

    /// <summary>
    /// One line for the log: clients, rates, times (the maxima since the last line), counts.
    /// </summary>
    public string Summary()
    {
        var (perClient, worst) = ClientRates();
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"hub  {Clients} clients, {BytesPerSecond / 1024:0.0} KB/s total, {perClient / 1024:0.0} KB/s a client (worst {worst / 1024:0.0}); "
            + $"capture {Capture.Mean:0.00} ms (max {Capture.TakeMax():0.0}), encode {Encode.Mean:0.00} ms (max {Encode.TakeMax():0.0}), "
            + $"fan-out wall {FanOutWall.Mean:0.00} (max {FanOutWall.TakeMax():0.0}) "
            + $"work {FanOutWork.Mean:0.00} ms, pump {Pump.Mean:0.00} (max {Pump.TakeMax():0.0}); "
            + $"{Sends} sends, {SkippedBusy} skipped, {Abandoned} abandoned, "
            + $"{FramesSent} frames, {FramesHeld} held, {FramesDropped} dropped, strides {Strides()}, commands {CommandsAccepted} taken {CommandsRefused} refused, "
            + $"events {EventBytes / 1024.0:0.0} KB, largest frame {TakeLargestFrame() / 1024.0:0.0} KB, "
            + $"chat {ChatLines} lines {ChatCharacters} characters, {ChatTranslatedCharacters} translated{SeatSummary()}");
    }

    /// <summary>
    /// The clients' bytes per second over the last second: their average and the busiest client's (zeros with no client).
    /// </summary>
    internal (double Mean, double Worst) ClientRates()
    {
        var clients = PerClient;
        if (clients.Count == 0) return (0, 0);

        return (clients.Average(static c => c.BytesPerSecond), clients.Max(static c => c.BytesPerSecond));
    }

    /// <summary>
    /// Per-seat baseline for client stalls that did not interrupt server sends. Omit identities and network addresses.
    /// </summary>
    string SeatSummary()
    {
        if (PerClient.Count == 0) return "";

        var rows = PerClient
            .Where(client => client.Seat >= 0)
            .Select(client => $"{client.Seat}/{client.PingMs}/{client.QueuedBytes}/{client.Stride}/{client.Resyncs}/{client.Loss}");

        return "; seat/pingMs/queueB/stride/resets/loss " + string.Join(' ', rows);
    }

    /// <summary>
    /// Each client's stride, slowest first (1 for a client sent every send).
    /// </summary>
    string Strides() => PerClient.Count == 0 ? "-" : string.Join('/', PerClient.Select(static c => c.Stride).OrderDescending());

    /// <summary>
    /// The milliseconds since <paramref name="start"/> (a <see cref="Stopwatch.GetTimestamp"/>).
    /// </summary>
    internal static double MsSince(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;
}
