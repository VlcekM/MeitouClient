using System.Collections.Concurrent;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Player;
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
    /// The friendly machines last handed to each faction, by faction index, with the number of the publish's list they are of
    /// (<see cref="NoteMachines"/>). A list is never changed once handed out.
    /// </summary>
    readonly Dictionary<int, (IReadOnlyList<MachineSnapshot> Machines, long Number)> _machines = [];

    /// <summary>
    /// The publish's machine list the factions are picked theirs from, how many lists there were with it, and for each place whether it holds another
    /// view than in the list before (<see cref="NoteMachines"/>).
    /// </summary>
    (IReadOnlyList<MachineSnapshot> List, long Number, bool[] Changed) _published = ([], 0, []);

    /// <summary>
    /// Cached machine site ids in <see cref="MachineRegistry.All"/> order, keyed by <see cref="MachineRegistry.Revision"/>.
    /// </summary>
    (long Revision, int Count, string[] Sites) _machineSites = (-1, -1, []);

    /// <summary>
    /// Cached zone key per machine site, keyed by (<see cref="MachineRegistry.Revision"/>, <see cref="Construction.BuildingRegistry.Revision"/>).
    /// </summary>
    (long Machines, long Buildings, ZoneIndex? Zones) _machineZones = (-1, -1, null);

    /// <summary>
    /// Machine zones for a full split by site and an incremental split by zone. Places follow registry order and are frozen for send workers.
    /// </summary>
    internal sealed record ZoneIndex(Dictionary<string, int> BySite, Dictionary<int, List<int>> Places);

    /// <summary>
    /// The owners of <see cref="MachineRegistry.All"/>, keyed by the machine and building revisions and production presence.
    /// </summary>
    (long Machines, long Buildings, int Count, bool HasProduction, MachineOwnership? Ownership) _machineOwners = (-1, -1, -1, false, null);

    /// <summary>
    /// The places of the machines a faction is shown, as of one <see cref="MachineOwnership"/> and one <see cref="ProductionSystem.AlliesStamp"/>,
    /// together with its friendly owner indices and whether it sees any open-access machines.
    /// </summary>
    sealed record FriendlyPlaces(MachineOwnership Of, (long, int) Allies, int[] Places, int[] FriendlyOwners, bool HasOpen);

    /// <summary>
    /// Indices of machines whose view changed in the latest <see cref="NoteMachines"/> pass.
    /// </summary>
    readonly List<int> _changedIndices = [];

    /// <summary>
    /// Changed machine indices grouped by owner faction for the latest <see cref="NoteMachines"/> pass.
    /// </summary>
    readonly Dictionary<int, List<int>> _changedByOwner = [];

    /// <summary>
    /// Changed machine indices with non-private access for the latest <see cref="NoteMachines"/> pass.
    /// </summary>
    readonly List<int> _changedOpen = [];

    /// <summary>
    /// Whether <see cref="_changedByOwner"/> and <see cref="_changedOpen"/> were indexed against the active <see cref="MachineOwnership"/>.
    /// </summary>
    MachineOwnership? _changedOwners;

    /// <summary>
    /// Reusable owner index list for <see cref="PlacesFor"/>.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_owners;

    /// <summary>
    /// The places last found for each faction, by faction index (<see cref="PlacesFor"/>).
    /// </summary>
    readonly ConcurrentDictionary<int, FriendlyPlaces> _places = [];

    /// <summary>
    /// The places picked for one faction before they are put in order, or the indices of its changed machines.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_picked;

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
    public ZoneIndex MachineZones(World world)
    {
        long mRev = world.Machines.Revision, bRev = world.Buildings.Revision;
        if (_machineZones.Machines == mRev && _machineZones.Buildings == bRev && _machineZones.Zones is { } known) return known;

        var all = world.Machines.All;
        var zones = new ZoneIndex(new(all.Count, StringComparer.Ordinal), []);
        for (int i = 0; i < all.Count; i++)
        {
            var m = all[i];
            int zone = MachineRegistry.ZoneOf(m);
            zones.BySite[m.Site] = zone;
            if (!zones.Places.TryGetValue(zone, out var places)) zones.Places[zone] = places = [];

            places.Add(i);
        }

        _machineZones = (mRev, bRev, zones);
        return zones;
    }

    /// <summary>
    /// The owners of <paramref name="publicMachines"/> and what they open to others, reused while machines and buildings have not changed; none
    /// without a production system.
    /// </summary>
    public MachineOwnership MachineOwners(World world, IReadOnlyList<MachineSnapshot> publicMachines, ProductionSystem? production)
    {
        long mRev = world.Machines.Revision, bRev = world.Buildings.AccessRevision;
        bool hasProd = production is not null;
        if (_machineOwners.Machines == mRev && _machineOwners.Buildings == bRev && _machineOwners.Count == publicMachines.Count
            && _machineOwners.HasProduction == hasProd && _machineOwners.Ownership is { } known)
        {
            return known;
        }

        int count = hasProd ? publicMachines.Count : 0;
        var owners = new int[count];
        var tiers = new AccessTier[count];
        for (int i = 0; i < count; i++)
        {
            string site = publicMachines[i].Site;
            owners[i] = production!.OwnerOfSite(world, site);
            tiers[i] = world.Buildings.Find(site)?.UseAccess ?? AccessTier.Private;
        }

        var made = MachineOwnership.Of(owners, tiers);
        _machineOwners = (mRev, bRev, publicMachines.Count, hasProd, made);
        return made;
    }

    /// <summary>
    /// The places, ascending, of the machines <paramref name="faction"/> is shown: its own, its allies' (<see cref="ProductionSystem.IsFriendlyOwner"/>)
    /// and those their owners let it use. Found again only when the owners or the faction's allies change, reusing the previous places array when the
    /// resolved indices are identical so <see cref="MachinePicks"/> keeps its delta chain across unrelated machine additions. Any thread, one at a time
    /// for a faction.
    /// </summary>
    FriendlyPlaces PlacesFor(World world, PlayerFaction faction, ProductionSystem production, MachineOwnership owners)
    {
        var relations = world.Players.Relations;
        var allies = production.AlliesStamp(world, faction);
        if (_places.TryGetValue(faction.Index, out var kept) && ReferenceEquals(kept.Of, owners) && kept.Allies == allies) return kept;

        var picked = s_picked ??= [];
        picked.Clear();
        var friendlyOwners = s_owners ??= [];
        friendlyOwners.Clear();

        bool hasExtras = false;
        if (relations is not null)
        {
            var allied = relations.AlliesOf(faction.Index);
            for (int i = 0; i < allied.Count; i++)
            {
                int owner = allied[i];
                if (!owners.ByOwner.TryGetValue(owner, out var places)) continue;

                friendlyOwners.Add(owner);
                picked.AddRange(places);
                hasExtras = true;
            }
        }
        else if (owners.ByOwner.TryGetValue(faction.Index, out var ownPlaces))
        {
            friendlyOwners.Add(faction.Index);
            picked.AddRange(ownPlaces);
            hasExtras = true;
        }

        bool hasOpen = owners.PublicPlaces.Length > 0;
        for (int i = 0; i < owners.Open.Count; i++)
        {
            var group = owners.Open[i];
            if (production.IsFriendlyOwner(world, faction, group.Owner)) continue;

            bool allowed = relations?.AllowsAccess(group.Tier, faction.Index, group.Owner) ?? group.Tier == AccessTier.Public;
            if (allowed)
            {
                picked.AddRange(group.Places);
                hasOpen = true;
                hasExtras = true;
            }
        }

        int[] finalPlaces;
        if (!hasExtras)
        {
            finalPlaces = kept is not null && kept.Places.AsSpan().SequenceEqual(owners.PublicPlaces) ? kept.Places : owners.PublicPlaces;
        }
        else
        {
            if (owners.PublicPlaces.Length > 0) picked.AddRange(owners.PublicPlaces);
            picked.Sort();
            DeduplicateSorted(picked);
            finalPlaces = kept is not null && SameIntList(kept.Places, picked) ? kept.Places : [.. picked];
        }

        var found = new FriendlyPlaces(owners, allies, finalPlaces, [.. friendlyOwners], hasOpen);
        _places[faction.Index] = found;
        return found;
    }

    /// <summary>
    /// Removes consecutive duplicate values from an ascending list in place.
    /// </summary>
    static void DeduplicateSorted(List<int> list)
    {
        if (list.Count < 2) return;

        int kept = 1;
        for (int i = 1; i < list.Count; i++)
        {
            if (list[i] != list[kept - 1]) list[kept++] = list[i];
        }

        if (kept < list.Count) list.RemoveRange(kept, list.Count - kept);
    }

    /// <summary>
    /// Whether <paramref name="array"/> and <paramref name="list"/> hold identical integers in order.
    /// </summary>
    static bool SameIntList(int[] array, List<int> list)
    {
        if (array.Length != list.Count) return false;

        for (int i = 0; i < array.Length; i++)
        {
            if (array[i] != list[i]) return false;
        }

        return true;
    }

    /// <summary>
    /// Takes <paramref name="machines"/>, the publish's list, as the one <see cref="FriendlyMachines"/> picks from, and indexes changed machine
    /// places by owner and open access when <paramref name="owners"/> matches. Serial, before the factions'.
    /// </summary>
    public void NoteMachines(IReadOnlyList<MachineSnapshot> machines, MachineOwnership? owners = null)
    {
        var (before, number, changed) = _published;
        if (ReferenceEquals(before, machines))
        {
            if (owners is not null && !ReferenceEquals(_changedOwners, owners)) IndexChanged(owners);
            return;
        }

        if (changed.Length < machines.Count) changed = new bool[machines.Count * 2];
        _changedIndices.Clear();
        for (int i = 0; i < machines.Count; i++)
        {
            bool diff = i >= before.Count || !ReferenceEquals(before[i], machines[i]);
            changed[i] = diff;
            if (diff) _changedIndices.Add(i);
        }

        _published = (machines, number + 1, changed);
        _changedOwners = null;
        if (owners is not null) IndexChanged(owners);
    }

    /// <summary>
    /// Buckets <see cref="_changedIndices"/> by owner and open-access tier so <see cref="Continued"/> checks only changed machines relevant to each
    /// faction instead of scanning every faction's full friendly machine list.
    /// </summary>
    void IndexChanged(MachineOwnership owners)
    {
        foreach (var list in _changedByOwner.Values) list.Clear();
        _changedOpen.Clear();
        _changedOwners = owners;
        if (_changedIndices.Count == 0 || owners.Owners.Length == 0) return;

        int limit = owners.Owners.Length;
        for (int k = 0; k < _changedIndices.Count; k++)
        {
            int idx = _changedIndices[k];
            if (idx >= limit) continue;

            int owner = owners.Owners[idx];
            if (!_changedByOwner.TryGetValue(owner, out var list)) _changedByOwner[owner] = list = [];
            list.Add(idx);

            if (owners.Tiers[idx] != AccessTier.Private) _changedOpen.Add(idx);
        }
    }

    /// <summary>
    /// The machines of the publish (<see cref="NoteMachines"/>) whose <paramref name="owners"/> show them to <paramref name="faction"/>: the list last
    /// handed to it while it holds the same views, else a fresh <see cref="MachinePicks"/> for <see cref="KeepMachines"/> to store serially. Any
    /// thread, one at a time for a faction.
    /// </summary>
    public IReadOnlyList<MachineSnapshot> FriendlyMachines(World world, PlayerFaction faction, ProductionSystem production, MachineOwnership owners)
    {
        var friendly = PlacesFor(world, faction, production, owners);
        int[] places = friendly.Places;
        if (places.Length == 0) return [];

        var (machines, number, _) = _published;
        if (!_machines.TryGetValue(faction.Index, out var last)) return new MachinePicks(machines, places);
        if (last.Number == number - 1 && last.Machines is MachinePicks picks && picks.IsAt(places)) return Continued(picks, friendly, owners);

        return SameViews(last.Machines, machines, places) ? last.Machines : new MachinePicks(machines, places);
    }

    /// <summary>
    /// The machines at <paramref name="friendly"/>'s places after <paramref name="last"/>, which holds them as in the publish's list before: itself
    /// while none of them changed.
    /// </summary>
    MachinePicks Continued(MachinePicks last, FriendlyPlaces friendly, MachineOwnership owners)
    {
        if (_changedIndices.Count == 0) return last;

        int[] places = friendly.Places;
        var changed = s_picked ??= [];
        changed.Clear();

        if (ReferenceEquals(_changedOwners, owners) && CandidateCount(friendly) * 8 < places.Length)
        {
            CollectChangedPlaces(places, friendly, changed);
        }
        else
        {
            for (int i = 0; i < places.Length; i++)
            {
                if (_published.Changed[places[i]]) changed.Add(i);
            }
        }

        return changed.Count == 0 ? last : new MachinePicks(_published.List, last, changed.ToArray());
    }

    /// <summary>
    /// Counts how many changed machine places could belong to <paramref name="friendly"/> (its friendly owners plus open-access changes).
    /// </summary>
    int CandidateCount(FriendlyPlaces friendly)
    {
        int total = friendly.HasOpen ? _changedOpen.Count : 0;
        int[] friendlyOwners = friendly.FriendlyOwners;
        for (int o = 0; o < friendlyOwners.Length; o++)
        {
            if (_changedByOwner.TryGetValue(friendlyOwners[o], out var list)) total += list.Count;
        }

        return total;
    }

    /// <summary>
    /// Maps changed machine places owned by <paramref name="friendly"/>'s friendly owners or open-access groups into sorted indices of
    /// <paramref name="places"/>.
    /// </summary>
    void CollectChangedPlaces(int[] places, FriendlyPlaces friendly, List<int> changed)
    {
        int[] friendlyOwners = friendly.FriendlyOwners;
        for (int o = 0; o < friendlyOwners.Length; o++)
        {
            if (!_changedByOwner.TryGetValue(friendlyOwners[o], out var list) || list.Count == 0) continue;

            AddMatchingPlaces(places, list, changed);
        }

        if (friendly.HasOpen && _changedOpen.Count > 0) AddMatchingPlaces(places, _changedOpen, changed);

        if (changed.Count <= 1) return;

        changed.Sort();
        int kept = 1;
        for (int i = 1; i < changed.Count; i++)
        {
            if (changed[i] != changed[kept - 1]) changed[kept++] = changed[i];
        }

        changed.RemoveRange(kept, changed.Count - kept);
    }

    /// <summary>
    /// Appends every index in <paramref name="places"/> matching an ascending machine place in <paramref name="candidates"/>.
    /// </summary>
    static void AddMatchingPlaces(int[] places, List<int> candidates, List<int> changed)
    {
        int first = places[0];
        int last = places[^1];
        int lo = 0;
        for (int k = 0; k < candidates.Count; k++)
        {
            int place = candidates[k];
            if (place < first) continue;
            if (place > last) break;

            int at = Array.BinarySearch(places, lo, places.Length - lo, place);
            if (at >= 0)
            {
                changed.Add(at);
                lo = at + 1;
                if (lo >= places.Length) break;
            }
            else
            {
                lo = ~at;
                if (lo >= places.Length) break;
            }
        }
    }

    /// <summary>
    /// Records <paramref name="resolved"/> as the last handed friendly machine list for <paramref name="faction"/> on the tick thread.
    /// </summary>
    public IReadOnlyList<MachineSnapshot> KeepMachines(int faction, IReadOnlyList<MachineSnapshot> resolved)
    {
        _machines[faction] = (resolved, _published.Number);
        return resolved;
    }

    /// <summary>
    /// Whether <paramref name="last"/> holds the exact <paramref name="machines"/> objects at <paramref name="places"/>, in order.
    /// </summary>
    static bool SameViews(IReadOnlyList<MachineSnapshot> last, IReadOnlyList<MachineSnapshot> machines, int[] places)
    {
        if (last.Count != places.Length) return false;

        for (int i = 0; i < places.Length; i++)
        {
            if (!ReferenceEquals(last[i], machines[places[i]])) return false;
        }

        return true;
    }
}
