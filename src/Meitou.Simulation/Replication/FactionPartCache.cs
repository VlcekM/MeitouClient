using Meitou.Simulation.Production;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What the faction parts of one publish keep for the next (<see cref="ReplicationParts.PrepareFactions"/>, docs/replication.md "Snapshot
/// members"): the friendly machines last handed to each faction. A publish that finds the same views in the same order hands that list out
/// again, so a send sees the object it encoded before and skips it (<see cref="ElementList"/>). Read and written on the thread that ticks the
/// world.
/// </summary>
internal sealed class FactionPartCache
{
    /// <summary>
    /// The friendly machines last handed to each faction, by faction index. A list is never changed once handed out.
    /// </summary>
    readonly Dictionary<int, IReadOnlyList<MachineSnapshot>> _machines = [];

    /// <summary>
    /// Cached machine site ids in <see cref="MachineRegistry.All"/> order, keyed by <see cref="MachineRegistry.Revision"/>.
    /// </summary>
    (long Revision, int Count, string[] Sites) _machineSites = (-1, -1, []);

    /// <summary>
    /// Cached zone key per machine site, keyed by (<see cref="MachineRegistry.Revision"/>, <see cref="Construction.BuildingRegistry.Revision"/>).
    /// </summary>
    (long Machines, long Buildings, Dictionary<string, int> Zones) _machineZones = (-1, -1, new(StringComparer.Ordinal));

    /// <summary>
    /// Cached owner faction and usage access tier per machine, keyed by machine and building revisions and production presence.
    /// </summary>
    (long Machines, long Buildings, int Count, bool HasProduction, int[] Owners, Data.Gameplay.AccessTier[] UseAccess) _machineOwners =
        (-1, -1, -1, false, [], []);

    /// <summary>
    /// The site ids of <paramref name="publicMachines"/> in order, reused while <see cref="MachineRegistry.Revision"/> is unchanged.
    /// </summary>
    public string[] MachineSites(World world, IReadOnlyList<MachineSnapshot> publicMachines)
    {
        long rev = world.Machines.Revision;
        if (_machineSites.Revision == rev && _machineSites.Count == publicMachines.Count) return _machineSites.Sites;

        var sites = new string[publicMachines.Count];
        for (int i = 0; i < publicMachines.Count; i++) sites[i] = publicMachines[i].Site;
        _machineSites = (rev, publicMachines.Count, sites);
        return sites;
    }

    /// <summary>
    /// The zone key of each machine's site, reused while machines and buildings have not changed.
    /// </summary>
    public Dictionary<string, int> MachineZones(World world)
    {
        long mRev = world.Machines.Revision, bRev = world.Buildings.Revision;
        if (_machineZones.Machines == mRev && _machineZones.Buildings == bRev) return _machineZones.Zones;

        var all = world.Machines.All;
        var zones = new Dictionary<string, int>(all.Count, StringComparer.Ordinal);
        for (int i = 0; i < all.Count; i++)
        {
            var m = all[i];
            zones[m.Site] = ZoneKeys.KeyAt(m.Position.X, m.Position.Z);
        }

        _machineZones = (mRev, bRev, zones);
        return zones;
    }

    /// <summary>
    /// The owner faction and usage access tier of each machine in <paramref name="publicMachines"/>, reused while machines and buildings have not
    /// changed.
    /// </summary>
    public (int[] Owners, Data.Gameplay.AccessTier[] UseAccess) MachineOwners(World world, IReadOnlyList<MachineSnapshot> publicMachines,
        ProductionSystem? production)
    {
        long mRev = world.Machines.Revision, bRev = world.Buildings.Revision;
        bool hasProd = production is not null;
        if (_machineOwners.Machines == mRev && _machineOwners.Buildings == bRev && _machineOwners.Count == publicMachines.Count
            && _machineOwners.HasProduction == hasProd)
        {
            return (_machineOwners.Owners, _machineOwners.UseAccess);
        }

        Dictionary<string, Data.Gameplay.AccessTier>? marked = null;
        var sites = world.Buildings.All;
        for (int i = 0; i < sites.Count; i++)
        {
            if (sites[i].UseAccess == Data.Gameplay.AccessTier.Private) continue;

            marked ??= new Dictionary<string, Data.Gameplay.AccessTier>(StringComparer.Ordinal);
            marked[sites[i].Id] = sites[i].UseAccess;
        }

        int count = hasProd ? publicMachines.Count : 0;
        var owners = new int[count];
        var useAccess = new Data.Gameplay.AccessTier[count];
        for (int i = 0; i < count; i++)
        {
            owners[i] = production!.OwnerOfSite(world, publicMachines[i].Site);
            useAccess[i] = marked is not null && marked.TryGetValue(publicMachines[i].Site, out var tier)
                ? tier
                : Data.Gameplay.AccessTier.Private;
        }

        _machineOwners = (mRev, bRev, publicMachines.Count, hasProd, owners, useAccess);
        return (owners, useAccess);
    }

    /// <summary>
    /// The friendly machines to hand to <paramref name="faction"/>: the list it was handed last when <paramref name="fresh"/> holds the same
    /// views in the same order, else <paramref name="fresh"/>, which is kept for the next publish.
    /// </summary>
    public IReadOnlyList<MachineSnapshot> Machines(int faction, List<MachineSnapshot> fresh)
    {
        if (_machines.TryGetValue(faction, out var last) && SameViews(last, fresh)) return last;

        return _machines[faction] = fresh;
    }

    /// <summary>
    /// Whether <paramref name="last"/> holds the objects of <paramref name="fresh"/>, in its order.
    /// </summary>
    static bool SameViews(IReadOnlyList<MachineSnapshot> last, List<MachineSnapshot> fresh)
    {
        if (last.Count != fresh.Count) return false;

        for (int i = 0; i < fresh.Count; i++)
        {
            if (!ReferenceEquals(last[i], fresh[i])) return false;
        }

        return true;
    }
}
