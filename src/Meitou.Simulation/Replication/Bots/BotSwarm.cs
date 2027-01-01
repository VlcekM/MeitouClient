using System.Diagnostics;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Bots;

/// <summary>
/// Many <see cref="BotClient"/>s in one process (docs/replication.md "Transport and fan-out", "Bots"): as bots connect one by one, a few threads
/// each take a share of them through their turns at about 30 a second, until the run's time is up or it is cancelled.
/// </summary>
public sealed class BotSwarm : IDisposable
{
    #region Swarm

    /// <summary>
    /// The seconds between a thread's rounds over its bots.
    /// </summary>
    const double RoundSeconds = 1.0 / 30;

    /// <summary>
    /// The seconds between the log lines.
    /// </summary>
    const double LogEvery = 5;

    /// <summary>
    /// The bots.
    /// </summary>
    readonly List<BotClient> _bots = [];

    /// <summary>
    /// The threads that run the bots.
    /// </summary>
    readonly int _threads;

    /// <summary>
    /// A swarm whose bots are stepped on <paramref name="threads"/> threads (at least 1).
    /// </summary>
    public BotSwarm(int threads) => _threads = Math.Max(1, threads);

    /// <summary>
    /// Adds a bot on <paramref name="connection"/> for <paramref name="playerId"/>, ordering about every <paramref name="orderEvery"/> seconds.
    /// </summary>
    public BotClient Add(IConnection connection, string playerId, IWireRecords records, double orderEvery = 6)
        => Add(connection, playerId, records, orderEvery, _bots.Count, null, null);

    /// <summary>
    /// The connection index selects its role and synthetic identity even when a prior transport failed.
    /// </summary>
    internal BotClient Add(IConnection connection, string playerId, IWireRecords records, double orderEvery, int index, BotProfile? profile, PlayerKey? key)
    {
        var bot = new BotClient(connection, playerId, records, index, orderEvery, profile, key);
        lock (_bots) _bots.Add(bot);
        return bot;
    }

    /// <summary>
    /// The bots.
    /// </summary>
    public IReadOnlyList<BotClient> Bots => _bots;

    /// <summary>
    /// Disconnects every bot.
    /// </summary>
    public void Dispose()
    {
        foreach (var bot in _bots) bot.Dispose();

        _bots.Clear();
    }

    #endregion

    #region Run

    /// <summary>
    /// Runs the bots until <paramref name="duration"/> has passed (forever for null) or <paramref name="cancel"/> is cancelled, writing a line to
    /// <paramref name="log"/> every few seconds.
    /// </summary>
    public void Run(TimeSpan? duration, CancellationToken cancel, Action<string> log) => Run(() => true, duration, cancel, log);

    /// <summary>
    /// Answer challenges while the remaining bots connect. Waiting for the last transport before pumping the first can exceed the server's
    /// join timeout. Count the requested duration from the end of connection setup.
    /// </summary>
    internal bool Run(Func<bool> connect, TimeSpan? duration, CancellationToken cancel, Action<string> log)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var clock = Stopwatch.StartNew();
        var workers = Enumerable.Range(0, _threads).Select(i => Task.Run(() => RunSlice(i, clock, stop.Token))).ToArray();
        try
        {
            if (!connect()) return false;

            var connected = clock.Elapsed;
            double nextLog = connected.TotalSeconds + LogEvery;
            while (!cancel.IsCancellationRequested && (duration is null || clock.Elapsed - connected < duration))
            {
                if (Task.WaitAny(workers, 100) >= 0) break;
                if (clock.Elapsed.TotalSeconds < nextLog) continue;

                nextLog += LogEvery;
                log(Summary(clock.Elapsed.TotalSeconds));
            }
        }
        finally
        {
            stop.Cancel();
            Task.WaitAll(workers);
        }

        log(Summary(clock.Elapsed.TotalSeconds));
        return true;
    }

    /// <summary>
    /// Each worker owns every <see cref="_threads"/>th bot from <paramref name="slice"/>. The connecting thread only appends.
    /// </summary>
    void RunSlice(int slice, Stopwatch clock, CancellationToken cancel)
    {
        List<BotClient> mine = [];
        int next = slice;
        while (!cancel.IsCancellationRequested)
        {
            double start = clock.Elapsed.TotalSeconds;
            lock (_bots)
            {
                for (; next < _bots.Count; next += _threads) mine.Add(_bots[next]);
            }

            foreach (var bot in mine) bot.Step(start);

            double rest = RoundSeconds - (clock.Elapsed.TotalSeconds - start);
            if (rest > 0) Thread.Sleep(TimeSpan.FromSeconds(rest));
        }
    }

    /// <summary>
    /// A line about the bots: how many are seated, refused or gone, what they received, what their replicas cost.
    /// </summary>
    string Summary(double seconds)
    {
        var links = _bots.Select(b => b.Link).ToList();
        int seated = links.Count(l => l.State == LinkState.Seated);
        var rejected = links.Where(l => l.State == LinkState.Rejected).ToList();
        int closed = links.Count(l => l.State == LinkState.Closed);
        long frames = links.Sum(l => l.FramesApplied);
        double kb = links.Sum(l => (double)l.BytesReceived) / 1024;
        double applyMs = links.Sum(l => l.ApplyMs);
        string report = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"bots {seated} seated, {rejected.Count} refused, {closed} closed of {links.Count}; {frames} frames ({frames / Math.Max(seconds, 1):0.0}/s), "
            + $"{kb / Math.Max(seconds, 1) / Math.Max(links.Count, 1):0.0} KB/s a bot, {applyMs / Math.Max(frames, 1):0.000} ms a frame to apply, "
            + $"{links.Sum(l => l.FramesFailed)} failed, {_bots.Sum(b => b.Orders)} orders, {_bots.Sum(b => b.EventsSeen)} events, "
            + $"worst frame gap {_bots.Select(b => b.TakeWorstFrameGapMs()).DefaultIfEmpty(0).Max():0} ms, "
            + $"{_bots.Count(b => b.Orders > 0)} ordered{Rejections(rejected)}");

        if (_bots.Count == 0 || _bots[0].Behaviour is null) return report;

        int ready = _bots.Count(b => b.Behaviour?.Activity.Ready > 0);
        return $"{report}, {ready} ready{Environment.NewLine}botactivity {BotActivity.Summary(_bots)}";
    }

    /// <summary>
    /// Only known categories. Arbitrary server messages, moderation reasons and player identities stay out of the summary.
    /// </summary>
    static string Rejections(List<ReplicaLink> rejected)
    {
        if (rejected.Count == 0) return "";

        var counts = rejected.GroupBy(Reason).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}={g.Count()}");
        return ", refusals " + string.Join(" ", counts);
    }

    /// <summary>
    /// A fixed label for each admission failure a swarm can diagnose.
    /// </summary>
    static string Reason(ReplicaLink link) => link.RejectReason switch
    {
        HubProtocol.ServerFullRefusal => "full",
        HubProtocol.LoginQueueFullRefusal => "queueFull",
        HubProtocol.PasswordRequiredRefusal or HubProtocol.WrongPasswordRefusal or HubProtocol.PasswordLockedOutRefusal => "password",
        "no hello" => "helloTimeout",
        "no proof of the player key" => "proofTimeout",
        "no seat could be made" => "seatTimeout",
        "too many unreadable messages" => "badMessages",
        "the player key's proof is wrong" => "badProof",
        "the mods are not the server's" => "mods",
        "the client's commands are not the server's (another game version)" => "schema",
        _ => "other",
    };

    #endregion
}
