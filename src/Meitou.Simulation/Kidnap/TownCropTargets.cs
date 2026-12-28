using Meitou.Simulation.Construction;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// The farms goal 232 can choose. Only the machine order and town membership survive a look. A job ending can trigger another
/// standalone look in the same tick, so these always read the live jobs and crops.
/// </summary>
internal sealed class TownCropTargets
{
    /// <summary>
    /// The town's complete farms, and the subset available to eat during one look.
    /// </summary>
    sealed class Group
    {
        /// <summary>
        /// The town's farms in registry order.
        /// </summary>
        internal readonly List<Machine> Farms = [];

        /// <summary>
        /// Farms with food that no crop-eating job has taken.
        /// </summary>
        internal readonly List<string> Available = [];
    }

    /// <summary>
    /// Farm groups by player town number.
    /// </summary>
    readonly Dictionary<int, Group> _groups = [];

    /// <summary>
    /// The layout used for the last grouping.
    /// </summary>
    TownMachineLayout _stamp;

    /// <summary>
    /// Player towns whose crops have been checked in this pass.
    /// </summary>
    readonly HashSet<int> _checked = [];

    /// <summary>
    /// Sites occupied by crop eaters. Other jobs do not reserve a farm for the finder.
    /// </summary>
    readonly HashSet<string> _occupied = new(StringComparer.Ordinal);

    /// <summary>
    /// Scans jobs once per pass and checks only towns with a request. Preserves machine order for the random draw.
    /// </summary>
    internal IReadOnlyList<string>? Find(World world, int town, IReadOnlyList<CaptiveJob> jobs, bool looking)
    {
        var stamp = TownMachineLayout.Of(world);
        if (_stamp != stamp) Index(world, stamp);
        if (!_groups.TryGetValue(town, out var group)) return null;
        if (looking && _checked.Contains(town)) return group.Available;

        if (!looking || _checked.Count == 0) GatherEaters(jobs);
        if (looking) _checked.Add(town);

        group.Available.Clear();
        foreach (var machine in group.Farms)
        {
            if (ProductionSystem.HasFood(machine.Farm!) && !_occupied.Contains(machine.Site))
                group.Available.Add(machine.Site);
        }

        return group.Available;
    }

    /// <summary>
    /// A later pass must recheck jobs and crop state, even in the same tick.
    /// </summary>
    internal void EndLook() => _checked.Clear();

    /// <summary>
    /// Collects the completed farms under the town each belongs to (<see cref="TownLookup.MemberKey"/>): its own, else its house's.
    /// </summary>
    void Index(World world, TownMachineLayout stamp)
    {
        _checked.Clear();
        foreach (var group in _groups.Values) group.Farms.Clear();

        foreach (var machine in world.Machines.Steppable)
        {
            if (machine.Farm is null || world.Buildings.Find(machine.Site) is not { Complete: true } site) continue;
            if (TownLookup.MemberKey(world.Buildings, site) is not (> 0 and var town)) continue;

            if (!_groups.TryGetValue(town, out var group)) _groups.Add(town, group = new Group());

            group.Farms.Add(machine);
        }

        TownMachineLayout.Prune(_groups, static group => group.Farms.Count == 0);
        _stamp = stamp;
    }

    /// <summary>
    /// Only the job for eating the crop excludes a farm during the look.
    /// </summary>
    void GatherEaters(IReadOnlyList<CaptiveJob> jobs)
    {
        _occupied.Clear();
        for (int i = 0; i < jobs.Count; i++)
        {
            if (jobs[i] is { Kind: CaptiveJobKind.EatCrops } job) _occupied.Add(job.Cage);
        }
    }
}
