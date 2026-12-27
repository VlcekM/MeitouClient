using Meitou.Data.Gameplay;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Whose the machines of a publish are and whom their owners let use them, as places in its shared list
/// (<see cref="ReplicationParts.PublicMachines"/>) by group: a faction asks each owner's rule once, not once a machine. Never changed once made.
/// </summary>
/// <param name="ByOwner">The places of each owner faction's machines, ascending.</param>
/// <param name="PublicPlaces">The places, ascending, of every machine with <see cref="AccessTier.Public"/>.</param>
/// <param name="Open">The machines whose <see cref="Construction.BuildSite.UseAccess"/> is <see cref="AccessTier.Ally"/> or
/// <see cref="AccessTier.Coalition"/>.</param>
/// <param name="Owners">Owner faction index by machine place.</param>
/// <param name="Tiers">Access tier by machine place.</param>
internal sealed record MachineOwnership(IReadOnlyDictionary<int, int[]> ByOwner, int[] PublicPlaces, IReadOnlyList<MachineOwnership.OpenGroup> Open,
    int[] Owners, AccessTier[] Tiers)
{
    /// <summary>
    /// The places, ascending, of the machines <paramref name="Owner"/> opened to <paramref name="Tier"/>.
    /// </summary>
    internal readonly record struct OpenGroup(int Owner, AccessTier Tier, int[] Places);

    /// <summary>
    /// Groups the machines whose owners are <paramref name="owners"/> and whose tiers are <paramref name="tiers"/>, both by place.
    /// The result keeps both arrays, which must stay unchanged.
    /// </summary>
    public static MachineOwnership Of(int[] owners, AccessTier[] tiers)
    {
        var byOwner = new Dictionary<int, List<int>>();
        var publicPlaces = new List<int>();
        var open = new Dictionary<(int Owner, AccessTier Tier), List<int>>();
        for (int i = 0; i < owners.Length; i++)
        {
            Add(byOwner, owners[i], i);
            if (tiers[i] == AccessTier.Public) publicPlaces.Add(i);
            else if (tiers[i] != AccessTier.Private) Add(open, (owners[i], tiers[i]), i);
        }

        return new MachineOwnership(byOwner.ToDictionary(static g => g.Key, static g => g.Value.ToArray()), [.. publicPlaces],
            [.. open.Select(static g => new OpenGroup(g.Key.Owner, g.Key.Tier, [.. g.Value]))], owners, tiers);
    }

    /// <summary>
    /// Puts place <paramref name="i"/> into the group of <paramref name="key"/>.
    /// </summary>
    static void Add<TKey>(Dictionary<TKey, List<int>> groups, TKey key, int i) where TKey : notnull
    {
        if (!groups.TryGetValue(key, out var places)) groups[key] = places = [];

        places.Add(i);
    }
}

/// <summary>
/// Keeps the published groups and each faction's cached picks when a site revision leaves the same permissions at every place.
/// </summary>
sealed class MachineOwnershipCache
{
    /// <summary>
    /// A world without a production system has no friendly machines.
    /// </summary>
    static readonly MachineOwnership Empty = MachineOwnership.Of([], []);

    /// <summary>
    /// The published order (<see cref="FactionPartCache.MachineSites"/>), changes of owner or use tier and sources of the resolved sites.
    /// </summary>
    (string[] Order, long Access, long Sites) _stamp;

    /// <summary>
    /// Machines whose sites may resolve differently without a revision change, including rocks awaiting placement.
    /// </summary>
    readonly List<(Machine, BuildSite?)> _pending = [];

    /// <summary>
    /// Last completed grouping, shared with the factions' picks and the index of changed machines.
    /// </summary>
    MachineOwnership _groups = Empty;

    /// <summary>
    /// Reads the permissions again only on a change of sources. Invalidates the stamp before replacing the pending list so an interrupted
    /// refresh always retries.
    /// </summary>
    internal MachineOwnership Of(World world, string[] order, ProductionSystem? production)
    {
        if (production is null) return Empty;

        var stamp = (order, world.Buildings.AccessRevision, production.SiteStamp(world));
        if (_stamp == stamp && production.PendingSitesUnchanged(world, _pending)) return _groups;

        _stamp = default;
        _pending.Clear();
        _groups = Refresh(world, order, production);
        _stamp = stamp;

        return _groups;
    }

    /// <summary>
    /// Compares the permissions in publish order. Each array stays shared with earlier groups until its own first difference.
    /// </summary>
    MachineOwnership Refresh(World world, string[] order, ProductionSystem production)
    {
        bool sameCount = _groups.Owners.Length == order.Length;
        var owners = sameCount ? _groups.Owners : new int[order.Length];
        var tiers = sameCount ? _groups.Tiers : new AccessTier[order.Length];
        for (int i = 0; i < order.Length; i++)
        {
            var (owner, tier) = AccessAt(world, production, i, order[i]);
            if (owners[i] != owner)
            {
                if (ReferenceEquals(owners, _groups.Owners)) owners = (int[])owners.Clone();

                owners[i] = owner;
            }

            if (tiers[i] != tier)
            {
                if (ReferenceEquals(tiers, _groups.Tiers)) tiers = (AccessTier[])tiers.Clone();

                tiers[i] = tier;
            }
        }

        if (ReferenceEquals(owners, _groups.Owners) && ReferenceEquals(tiers, _groups.Tiers)) return _groups;

        return MachineOwnership.Of(owners, tiers);
    }

    /// <summary>
    /// Both lookups use the machine's resolved site. Only a registered building can grant access. If the registry moved since publication,
    /// the published site id still determines what the faction may see.
    /// </summary>
    (int Owner, AccessTier Tier) AccessAt(World world, ProductionSystem production, int index, string id)
    {
        var machines = world.Machines.All;
        if (index >= machines.Count || machines[index].Site != id)
            return (production.OwnerOfSite(world, id), world.Buildings.Find(id)?.UseAccess ?? AccessTier.Private);

        var machine = machines[index];
        var site = production.TrackedSite(world, machine, _pending);
        var registered = production.RegisteredSite(world, machine);

        return (site?.Owner ?? -1, registered?.UseAccess ?? AccessTier.Private);
    }
}
