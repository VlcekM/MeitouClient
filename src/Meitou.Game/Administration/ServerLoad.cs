using Meitou.Game.Host;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Session;
using Microsoft.AspNetCore.Http;

namespace Meitou.Game.Administration;

/// <summary>
/// History of the hub's completed profile windows. The frame thread samples, a request copies under the lock.
/// </summary>
sealed class ServerLoad(GameHost host, HubStats stats, int sendRate, ServerWorkload workload)
{
    /// <summary>
    /// A window ending at Unix time At. No tick cost is reported when the world stood still. ChatLines and ChatCharacters are the players' chat
    /// delivered in the window (<see cref="HubStats.ChatLines"/>).
    /// </summary>
    readonly record struct Sample(long At, double? TickMs, double SendsPerSecond, int Clients, double BudgetMs, double EffectiveSpeed,
        double? WorkMs, double? ThresholdMs, long ChatLines, long ChatCharacters);

    /// <summary>
    /// A day of log windows.
    /// </summary>
    static readonly int MaxSamples = (int)(TimeSpan.FromDays(1) / ServerHubHost.LogEvery);

    /// <summary>
    /// When this server started (Unix seconds): a page that has an earlier server's samples sees it change and starts over.
    /// </summary>
    readonly long _started = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>
    /// The samples, oldest first; under its own lock.
    /// </summary>
    readonly Queue<Sample> _samples = new();

    /// <summary>
    /// The last window stored. The hub publishes a new object even when no ticks ran.
    /// </summary>
    ServerHubHost.Report? _last;

    /// <summary>
    /// The hub's chat totals at the end of the last window stored, which the next window's counts are taken from.
    /// </summary>
    (long Lines, long Characters) _chatBefore;

    /// <summary>
    /// Records each completed interval once, on the frame thread.
    /// </summary>
    internal void Measure()
    {
        var report = host.ServerHub?.LastReport;
        if (report is null || ReferenceEquals(report, _last)) return;

        _last = report;

        double budget = report.BudgetMs ?? host.Session.Simulation.TickSeconds * 1000;
        var reading = report.Profile is null ? null : workload.Read(host.LocalWorld, host.Session.Simulation);
        var chat = TakeChat();
        var sample = new Sample(report.At, report.Profile?.TickMs, report.SendsPerSecond, stats.Clients, budget, report.EffectiveSpeed,
            reading?.WorkMs, reading?.ThresholdMs, chat.Lines, chat.Characters);

        lock (_samples)
        {
            if (_samples.Count == MaxSamples) _samples.Dequeue();

            _samples.Enqueue(sample);
        }
    }

    /// <summary>
    /// The players' chat lines and characters delivered since the last window stored.
    /// </summary>
    (long Lines, long Characters) TakeChat()
    {
        (long Lines, long Characters) now = (stats.ChatLines, stats.ChatCharacters);
        var window = (now.Lines - _chatBefore.Lines, now.Characters - _chatBefore.Characters);
        _chatBefore = now;

        return window;
    }

    /// <summary>
    /// The samples after <paramref name="since"/> (Unix seconds; all of them without it) as rows of time, tick ms, sends a second, clients,
    /// mean tick budget at 1x, effective speed, loop work and the active threshold at the window's end, and the players' chat lines and
    /// characters in the window. The reference budget is the unshifted one.
    /// </summary>
    internal IResult Samples(long? since)
    {
        Sample[] kept;
        lock (_samples) kept = [.. _samples];

        long after = since ?? long.MinValue;
        return Results.Json(new
        {
            started = _started,
            every = ServerHubHost.LogEvery.TotalSeconds,
            most = MaxSamples,
            tickBudget = Math.Round(1000 / SimulationClock.TickRate, 2),
            sendTarget = Math.Max(1, sendRate),
            samples = kept.Where(s => s.At > after).Select(Row),
        });
    }

    /// <summary>
    /// A sample as the page reads it, its figures rounded to what a chart shows.
    /// </summary>
    static double?[] Row(Sample s) =>
    [
        s.At,
        s.TickMs is { } ms ? Math.Round(ms, 2) : null,
        Math.Round(s.SendsPerSecond, 2),
        s.Clients,
        Math.Round(s.BudgetMs, 2),
        Math.Round(s.EffectiveSpeed, 3),
        s.WorkMs is { } work ? Math.Round(work, 2) : null,
        s.ThresholdMs is { } threshold ? Math.Round(threshold, 2) : null,
        s.ChatLines,
        s.ChatCharacters,
    ];
}
