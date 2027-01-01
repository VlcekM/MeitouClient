using System.Diagnostics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// A dedicated server's limit on optional navigation work. The frame thread publishes the loop's pressure. A queued or in-flight zone is never
/// cancelled by this policy, and optional work still makes progress during sustained load.
/// </summary>
internal sealed class NavBackgroundBudget
{
    /// <summary>
    /// At 15 steps per second, limit background work from 55 ms per step and resume normal throughput below 50 ms.
    /// </summary>
    const double LimitShare = 0.825, ResumeShare = 0.75;

    /// <summary>
    /// Whether automatic builds away from players should run serially. Read on the builder threads too.
    /// </summary>
    volatile bool _limited;

    /// <summary>
    /// Whether to restrict optional jobs. Player demand and the loading screen still have priority.
    /// </summary>
    internal bool Limited => _limited;

    /// <summary>
    /// Under pressure, halve the usual automatic tile workers for a player zone that already has a usable mesh.
    /// Distant jobs already run serially and missing player meshes keep their boost.
    /// </summary>
    internal int RebuildThreads(int usual) => _limited ? Math.Max(1, usual / 2) : usual;

    /// <summary>
    /// Takes smoothed work per tick, including replication, against the current cadence at the requested speed. A pause or world reset removes
    /// the restriction. The gap between the marks keeps isolated fast ticks from reopening the queue.
    /// </summary>
    internal void Observe(double? workMs, double budgetMs)
    {
        if (workMs is not { } work || budgetMs <= 0 || work < budgetMs * ResumeShare) _limited = false;
        else if (work >= budgetMs * LimitShare) _limited = true;
    }

    /// <summary>
    /// During sustained load submit one speculative zone at a time, at most once per second.
    /// </summary>
    internal int PrebakeLimit(int usual, double sinceSubmission)
    {
        if (!_limited) return usual;

        return sinceSubmission >= 1 ? 1 : 0;
    }

    /// <summary>
    /// Rebuild older compatible files at most once every four seconds under load. The refresh worker checks once per second.
    /// </summary>
    internal bool RefreshDue(double elapsedSeconds) => !_limited || elapsedSeconds >= 4;

    /// <summary>
    /// When labels are already available, let mesh updates coalesce for up to another five seconds under load. New arrivals never move this
    /// deadline, which is measured from the start of the preceding pass.
    /// </summary>
    internal double RelabelInterval(double normalSeconds, bool haveLabels) => _limited && haveLabels ? normalSeconds + 5 : normalSeconds;
}

/// <summary>
/// Spreads a server's gate refresh over part of the idle interval between passes. Only the background worker waits, between complete searches.
/// </summary>
internal sealed class GateSearchPacer(NavBackgroundBudget budget)
{
    /// <summary>
    /// Leave about a quarter of the worker's time free under sustained pressure. A long search always finishes before the next break.
    /// </summary>
    const int WorkMs = 24, BreakMs = 8;

    /// <summary>
    /// When the current run of searches started.
    /// </summary>
    long _started = Stopwatch.GetTimestamp();

    /// <summary>
    /// Time actually spent waiting, excluded from the work used to schedule the next refresh.
    /// </summary>
    internal double WaitSeconds { get; private set; }

    /// <summary>
    /// Recheck the live budget at search boundaries. Never accumulate missed breaks or wait on a cache hit.
    /// </summary>
    internal void BeforeSearch()
    {
        if (!budget.Limited) return;

        long now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_started, now).TotalMilliseconds < WorkMs) return;

        Thread.Sleep(BreakMs);
        _started = Stopwatch.GetTimestamp();
        WaitSeconds += Stopwatch.GetElapsedTime(now, _started).TotalSeconds;
    }
}
