using Meitou.Simulation.Player;

namespace Meitou.Simulation.Production;

/// <summary>
/// The destinations of one character slot within a grouping of crafting settlements. Only site resolution is cached. Storage rules, input
/// bindings and the records kept in stock can all change during an operator pass.
/// </summary>
sealed class CraftBillWork
{
    /// <summary>
    /// Immutable jobs in priority order, including jobs outside any counted settlement.
    /// </summary>
    readonly List<PermaJob> _jobs = [];

    /// <summary>
    /// The delivery and work sites and the current job's storage reach when these sites were resolved.
    /// </summary>
    (string? To, string? Site, HaulReach? Reach) _sites;

    /// <summary>
    /// The storage or machine this trip delivers to.
    /// </summary>
    internal (Machine Machine, CraftStock Stock)? Bound { get; private set; }

    /// <summary>
    /// The machine this character operates.
    /// </summary>
    internal (Machine Machine, CraftStock Stock)? At { get; private set; }

    /// <summary>
    /// Craft benches in delivery preference order, with the storage reach of each job.
    /// </summary>
    internal List<(Machine Bench, CraftStock Stock, HaulReach? Reach)> Benches { get; } = [];

    /// <summary>
    /// A regroup can move a site to another settlement even when no job changed.
    /// </summary>
    internal void Clear()
    {
        _jobs.Clear();
        _sites = default;
        Bound = null;
        At = null;
        Benches.Clear();
    }

    /// <summary>
    /// Whether any destination is in a settlement with a stock target. Check the target live, including an edit between counts in one tick.
    /// </summary>
    internal bool Contributes(CharacterCold cold, Dictionary<string, (Machine Machine, CraftStock Stock)> sites)
    {
        string? to = cold is { HaulSite: { } haul, HaulFetch: null } && (cold.HaulTo ?? haul) == haul ? haul : null;
        var reach = cold.OperateSite is null ? null : ProductionSystem.RunningJobReach(cold);
        var current = (to, cold.OperateSite, reach);
        if (_sites != current || !SameJobs(cold.Jobs)) Resolve(sites, current, cold.Jobs);

        if (Bound is { Stock.Stocked.Count: > 0 }) return true;

        foreach (var bench in Benches)
        {
            if (bench.Stock.Stocked.Count > 0) return true;
        }

        // An operator at a non-crafting machine can only contribute what an input takes. Bindings can change between counts.
        if (At is not { Stock.Stocked.Count: > 0 } at) return false;

        foreach (var input in at.Machine.Inputs)
        {
            if (at.Stock.Stocked.Contains(input.Item)) return true;
        }

        return false;
    }

    /// <summary>
    /// Rebuild the preference order for a changed assignment. The current bench precedes the permanent jobs.
    /// </summary>
    void Resolve(Dictionary<string, (Machine Machine, CraftStock Stock)> sites, (string? To, string? Site, HaulReach? Reach) current,
        List<PermaJob> jobs)
    {
        Clear();
        _sites = current;
        if (current.To is { } to && sites.TryGetValue(to, out var bound)) Bound = bound;
        if (current.Site is { } site && sites.TryGetValue(site, out var at))
        {
            At = at;
            if (at.Machine.Craft is not null) Benches.Add((at.Machine, at.Stock, current.Reach));
        }

        _jobs.AddRange(jobs);
        foreach (var job in jobs)
        {
            if (job.Site is { } post && sites.TryGetValue(post, out var other) && other.Machine.Craft is not null)
                Benches.Add((other.Machine, other.Stock, job.HaulReach));
        }
    }

    /// <summary>
    /// Job replacement or reordering can change which bench gets the stack, even at the same job count.
    /// </summary>
    bool SameJobs(List<PermaJob> jobs)
    {
        if (_jobs.Count != jobs.Count) return false;

        for (int i = 0; i < jobs.Count; i++)
        {
            if (!ReferenceEquals(_jobs[i], jobs[i])) return false;
        }

        return true;
    }
}
