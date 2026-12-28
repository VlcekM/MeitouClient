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
