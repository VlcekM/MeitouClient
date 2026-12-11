using System.Diagnostics;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Bots;

/// <summary>
/// Many <see cref="BotClient"/>s in one process (docs/replication.md "Transport and fan-out", "Bots"): the bots connect one by one, then a few threads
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
    {
        var bot = new BotClient(connection, playerId, records, _bots.Count, orderEvery);
        _bots.Add(bot);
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
    public void Run(TimeSpan? duration, CancellationToken cancel, Action<string> log)
    {
        var clock = Stopwatch.StartNew();
        var workers = Enumerable.Range(0, _threads).Select(i => Task.Run(() => RunSlice(i, clock, duration, cancel))).ToArray();
        double nextLog = LogEvery;
        while (!cancel.IsCancellationRequested && (duration is null || clock.Elapsed < duration) && !Task.WaitAll(workers, 100))
        {
            if (clock.Elapsed.TotalSeconds < nextLog) continue;

            nextLog += LogEvery;
            log(Summary(clock.Elapsed.TotalSeconds));
        }

        Task.WaitAll(workers, TimeSpan.FromSeconds(5));
        log(Summary(clock.Elapsed.TotalSeconds));
    }

    /// <summary>
    /// One thread's rounds over its bots (every <see cref="_threads"/>th one from <paramref name="slice"/>).
    /// </summary>
    void RunSlice(int slice, Stopwatch clock, TimeSpan? duration, CancellationToken cancel)
    {
        var mine = _bots.Where((_, i) => i % _threads == slice).ToList();
        while (!cancel.IsCancellationRequested && (duration is null || clock.Elapsed < duration))
        {
            double start = clock.Elapsed.TotalSeconds;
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
        int rejected = links.Count(l => l.State == LinkState.Rejected);
        int closed = links.Count(l => l.State == LinkState.Closed);
        long frames = links.Sum(l => l.FramesApplied);
        double kb = links.Sum(l => (double)l.BytesReceived) / 1024;
        double applyMs = links.Sum(l => l.ApplyMs);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"bots {seated} seated, {rejected} refused, {closed} closed of {links.Count}; {frames} frames ({frames / Math.Max(seconds, 1):0.0}/s), "
            + $"{kb / Math.Max(seconds, 1) / Math.Max(links.Count, 1):0.0} KB/s a bot, {applyMs / Math.Max(frames, 1):0.000} ms a frame to apply, "
            + $"{links.Sum(l => l.FramesFailed)} failed, {_bots.Sum(b => b.Orders)} orders, {_bots.Sum(b => b.EventsSeen)} events, "
            + $"worst frame gap {_bots.Select(b => b.TakeWorstFrameGapMs()).DefaultIfEmpty(0).Max():0} ms");
    }

    #endregion
}
