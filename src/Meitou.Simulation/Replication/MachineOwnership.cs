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
    /// The published order (<see cref="FactionPartCache.MachineSites"/>), live registry revision, permission edits and site sources.
    /// </summary>
    (string[] Order, long Machines, long Access, long Sites) _stamp;

    /// <summary>
    /// Machines whose sites may resolve differently without a revision change, including rocks awaiting placement.
    /// </summary>
    readonly List<(Machine, BuildSite?)> _pending = [];

    /// <summary>
    /// Registered site additions, removals and edits, including direct writes to the owner or use tier.
    /// </summary>
    readonly SiteChanges _changes = new();

    /// <summary>
    /// Published places outside the building journal or out of step with the live registry, including rocks and unresolved sites.
    /// </summary>
    readonly List<int> _outside = [];

    /// <summary>
    /// Places to resolve on an incremental refresh, in publication order.
    /// </summary>
    readonly List<int> _selected = [];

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

        long machines = world.Machines.Revision;
        var stamp = (order, machines, world.Buildings.AccessRevision, production.SiteStamp(world));
        if (_stamp == stamp && production.PendingSitesUnchanged(world, _pending)) return _groups;

        bool sameOrder = _stamp.Order == order && _stamp.Machines == machines;
        _stamp = default;

        var selected = SelectPlaces(world, order, sameOrder);
        _outside.Clear();
        _pending.Clear();
        _groups = Refresh(world, order, production, selected);
        _stamp = stamp;

        return _groups;
    }

    /// <summary>
    /// A registered site takes precedence over all other sources until the journal reports its id. Recheck every other place and merge in
    /// the edits, including a site newly registered at a previously unresolved place. Null means check the entire published order.
    /// </summary>
    List<int>? SelectPlaces(World world, string[] order, bool sameOrder)
    {
        if (!_changes.ReadIds(world.Buildings) || !sameOrder) return null;

        _selected.Clear();
        _selected.AddRange(_outside);

        foreach (string id in _changes.Ids)
        {
            // The registry has not moved since the full scan. A published id missing from it is already in _outside.
            if (world.Machines.Find(id) is not { } machine) continue;

            int place = machine.ListIndex;
            if ((uint)place >= (uint)order.Length || order[place] != id) return null;

            _selected.Add(place);
        }

        if (_selected.Count > _outside.Count) SortedIndices.SortUnique(_selected);

        return _selected;
    }

    /// <summary>
    /// Compares the permissions in publish order. Each array stays shared with earlier groups until its own first difference.
    /// </summary>
    MachineOwnership Refresh(World world, string[] order, ProductionSystem production, List<int>? selected)
    {
        bool sameCount = _groups.Owners.Length == order.Length;
        var owners = sameCount ? _groups.Owners : new int[order.Length];
        var tiers = sameCount ? _groups.Tiers : new AccessTier[order.Length];
        int count = selected?.Count ?? order.Length;

        for (int n = 0; n < count; n++)
        {
            int i = selected is null ? n : selected[n];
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
        {
            _outside.Add(index);
            return (production.OwnerOfSite(world, id), world.Buildings.Find(id)?.UseAccess ?? AccessTier.Private);
        }

        var machine = machines[index];
        int pending = _pending.Count;
        var site = production.TrackedSite(world, machine, _pending);
        var registered = production.RegisteredSite(world, machine);

        if (registered is null || _pending.Count != pending) _outside.Add(index);

        return (site?.Owner ?? -1, registered?.UseAccess ?? AccessTier.Private);
    }
}
