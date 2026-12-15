using System.Diagnostics;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Session;
using Microsoft.AspNetCore.Http;

namespace Meitou.Game.Administration;

/// <summary>
/// The server's load since it started, for the dashboard's two charts: the world tick's cost and the sends to the players, the figures the
/// hub's log line prints (<see cref="Host.ServerHubHost.Frame"/>) kept at the same pace. The frame thread samples, a request copies under the lock.
/// </summary>
sealed class ServerLoad(HubStats stats, int sendTicks)
{
    /// <summary>
    /// One sample: when (Unix seconds), the world's average tick cost in ms, the sends a second since the sample before, and the clients connected.
    /// </summary>
    readonly record struct Sample(long At, double TickMs, double SendsPerSecond, int Clients);

    /// <summary>
    /// The seconds between samples: the pace of the hub's log line, so the charts and the log tell the same.
    /// </summary>
    const int EverySeconds = 10;

    /// <summary>
    /// The most samples kept, a day of them: a server up for longer shows its last day.
    /// </summary>
    const int MaxSamples = 24 * 3600 / EverySeconds;

    /// <summary>
    /// When this server started (Unix seconds): a page that has an earlier server's samples sees it change and starts over.
    /// </summary>
    readonly long _started = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>
    /// The samples, oldest first; under its own lock.
    /// </summary>
    readonly Queue<Sample> _samples = new();

    /// <summary>
    /// When the last sample was taken (<see cref="Stopwatch.GetTimestamp"/>).
    /// </summary>
    long _sampledAt = Stopwatch.GetTimestamp();

    /// <summary>
    /// The hub's count of sends at the last sample.
    /// </summary>
    long _sendsThen = stats.Sends;

    /// <summary>
    /// Takes a sample when one is due; <paramref name="tickMs"/> is the world's average tick time, as the log line has it. On the frame thread.
    /// </summary>
    internal void Measure(double tickMs)
    {
        var elapsed = Stopwatch.GetElapsedTime(_sampledAt);
        if (elapsed.TotalSeconds < EverySeconds) return;

        long sends = stats.Sends;
        double rate = (sends - _sendsThen) / elapsed.TotalSeconds;
        var sample = new Sample(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), tickMs, rate, stats.Clients);
        _sampledAt = Stopwatch.GetTimestamp();
        _sendsThen = sends;

        lock (_samples)
        {
            if (_samples.Count == MaxSamples) _samples.Dequeue();

            _samples.Enqueue(sample);
        }
    }

    /// <summary>
    /// The samples after <paramref name="since"/> (Unix seconds; all of them without it) as rows of time, tick ms, sends a second and clients,
    /// with what the page draws them against: the tick's budget at 1x and the sends a second the server aims for.
    /// </summary>
    internal IResult Samples(long? since)
    {
        Sample[] kept;
        lock (_samples) kept = [.. _samples];

        long after = since ?? long.MinValue;
        return Results.Json(new
        {
            started = _started,
            every = EverySeconds,
            most = MaxSamples,
            tickBudget = 1000 / SimulationClock.TickRate,
            sendTarget = SimulationClock.TickRate / Math.Max(1, sendTicks),
            samples = kept.Where(s => s.At > after).Select(Row),
        });
    }

    /// <summary>
    /// A sample as the page reads it, its figures rounded to what a chart shows.
    /// </summary>
    static double[] Row(Sample s) => [s.At, Math.Round(s.TickMs, 2), Math.Round(s.SendsPerSecond, 2), s.Clients];
}
