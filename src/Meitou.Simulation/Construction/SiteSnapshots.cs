using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Publishing;

namespace Meitou.Simulation.Construction;

/// <summary>
/// The published snapshots of a <see cref="BuildingRegistry"/>'s sites (<see cref="BuildingRegistry.Published"/>): looked at again only when the
/// registry's <see cref="BuildingRegistry.Version"/> moved; then a site keeps its last snapshot while all it shows (<see cref="Shown"/> and its
/// materials) is as then, and the last list is handed out again while every site kept its snapshot in the same order. A server whose registry
/// noted changes to single sites only (<see cref="BuildingRegistry.Touch(BuildSite)"/>) looks at those, and at the others in turns. A snapshot or
/// list once handed out is never changed. Serial phases (the publish).
/// </summary>
internal sealed class SiteSnapshots
{
    /// <summary>
    /// What a site's snapshot shows besides its id and materials: the snapshot is made from it alone, so equal values make an equal snapshot.
    /// </summary>
    internal readonly record struct Shown(string Record, Vector3 Position, Quaternion Rotation, int Floor, string? Parent, int Owner, float Progress,
        float Target, bool Complete, bool Paused, bool Dismantling, string? WallParent, bool Public, bool Outside, int Town, string? TownName,
        string? TownRecord, BuildingPlacement? LevelPlacement, bool Destroyed, string Name, string? CustomName, bool TownBuilt, bool PublicUse,
        Data.Gameplay.AccessTier EntryAccess, Data.Gameplay.AccessTier UseAccess, Data.Gameplay.AccessTier TradeAccess,
        Carriers.CarrierId? Carrier, Vector3 CarriedAt, Quaternion CarriedTurn, bool Stowed, bool Hibernated, long ExpiryUnixSeconds,
        double ExpiryGameHours);

    /// <summary>
    /// A site as last published: what it showed, the snapshot made of it and its place in the list.
    /// </summary>
    internal sealed class Kept(Shown shown, BuildingSnapshot snapshot)
    {
        /// <summary>
        /// What the snapshot shows.
        /// </summary>
        public Shown Shown { get; } = shown;

        /// <summary>
        /// The snapshot.
        /// </summary>
        public BuildingSnapshot Snapshot { get; } = snapshot;

        /// <summary>
        /// The site's place in the last list.
        /// </summary>
        public int Place { get; set; }
    }

    /// <summary>
    /// The list last handed out.
    /// </summary>
    BlockList<BuildingSnapshot> _list = BlockList<BuildingSnapshot>.Empty;

    /// <summary>
    /// The registry's <see cref="BuildingRegistry.Version"/> <see cref="_list"/> was made at (-1: never).
    /// </summary>
    long _version = -1;

    /// <summary>
    /// The snapshots of the sites this look, in their order, before they become a list (never handed out).
    /// </summary>
    BuildingSnapshot?[] _scratch = [];

    /// <summary>
    /// The snapshots that are not the last list's, with their places, reused.
    /// </summary>
    readonly List<(int Index, BuildingSnapshot Snapshot)> _changes = [];

    /// <summary>
    /// The sites one worker job compares (<see cref="FindKept"/>).
    /// </summary>
    const int Block = 256;

    /// <summary>
    /// The looks in which a server compares every site nobody noted a change to (engine choice: about a second and a half; such a site has not
    /// changed unless some code left the note out).
    /// </summary>
    const int Turns = 16;

    /// <summary>
    /// The turn of the last look, below <see cref="Turns"/>.
    /// </summary>
    int _turn;

    /// <summary>
    /// The building stream zone key of each published snapshot in <see cref="_list"/>.
    /// </summary>
    int[] _publishedZones = [];

    /// <summary>
    /// Per-zone revision counter incremented whenever a building in that stream zone is added, removed or changed.
    /// </summary>
    readonly Dictionary<int, long> _zoneRevisions = [];

    /// <summary>
    /// Frozen snapshot of <see cref="_zoneRevisions"/> handed to replication at <see cref="_publishedZonesAt"/>.
    /// </summary>
    Dictionary<int, long>? _publishedZoneRevisions;

    /// <summary>
    /// <see cref="_version"/> at which <see cref="_publishedZoneRevisions"/> was frozen (-1: never).
    /// </summary>
    long _publishedZonesAt = -1;

    /// <summary>
    /// Moves whenever a building enters, leaves or moves between building stream zones.
    /// </summary>
    long _zonePlacesVersion;

    /// <summary>
    /// <see cref="_zonePlacesVersion"/> at which <see cref="_publishedZonePlaces"/> was built (-1: never).
    /// </summary>
    long _zonePlacesAt = -1;

    /// <summary>
    /// Frozen list indices grouped by building stream zone key for incremental spatial replication.
    /// </summary>
    Dictionary<int, List<int>>? _publishedZonePlaces;

    /// <summary>
    /// Per-owner revision incremented whenever a building owned by that faction changes any field shown in <see cref="FactionProperties"/>.
    /// </summary>
    readonly Dictionary<int, long> _ownerPropertyRevisions = [];

    /// <summary>
    /// The <see cref="BuildingRegistry.Version"/> last observed by <see cref="Of"/>.
    /// </summary>
    internal long PublishedVersion => _version;

    /// <summary>
    /// Returns the property revision for <paramref name="owner"/> (0 when none has been bumped yet).
    /// </summary>
    internal long OwnerPropertyRevision(int owner) => _ownerPropertyRevisions.GetValueOrDefault(owner);

    /// <summary>
    /// Frozen per-zone building revisions for incremental spatial replication; rebuilt only when <see cref="_version"/> moved.
    /// </summary>
    internal IReadOnlyDictionary<int, long> PublishedZoneRevisions()
    {
        if (_publishedZonesAt != _version || _publishedZoneRevisions is null)
        {
            _publishedZoneRevisions = new Dictionary<int, long>(_zoneRevisions);
            _publishedZonesAt = _version;
        }

        return _publishedZoneRevisions;
    }

    /// <summary>
    /// Frozen building indices grouped by building stream zone key; rebuilt only when a building joins, leaves or moves zones.
    /// </summary>
    internal IReadOnlyDictionary<int, List<int>> PublishedZonePlaces()
    {
        if (_zonePlacesAt == _zonePlacesVersion && _publishedZonePlaces is not null) return _publishedZonePlaces;

        var places = new Dictionary<int, List<int>>();
        int count = _list.Count;
        for (int i = 0; i < count; i++)
        {
            int zone = _publishedZones[i];
            if (!places.TryGetValue(zone, out var list)) places[zone] = list = [];
            list.Add(i);
        }

        _publishedZonePlaces = places;
        _zonePlacesAt = _zonePlacesVersion;
        return places;
    }

    /// <summary>
    /// The snapshots of every site of <paramref name="registry"/>: the last list while its version did not move or no site shows anything else.
    /// </summary>
    internal IReadOnlyList<BuildingSnapshot> Of(World world, BuildingRegistry registry)
    {
        if (_version == registry.Version) return _list;

        bool sitesOnly = world.Settings.Server is not null && !world.RepeatedPublish && registry.OnlyTouchedSince(_version);
        int oldCount = _list.Count;
        _version = registry.Version;
        _changes.Clear();
        if (_scratch.Length < registry.Count) _scratch = new BuildingSnapshot?[registry.Count + registry.Count / 4];

        if (sitesOnly) LookAtTouched(world, registry);
        else LookAt(world, registry, 0, registry.Count);

        registry.ForgetTouched();
        UpdateZoneRevisions(world.Players.Leases, oldCount, registry.Count);
        if (_list.Count == registry.Count) return _list = _list.With(_changes);

        return _list = BlockList<BuildingSnapshot>.Of(_scratch.AsSpan(0, registry.Count)!, _list);
    }

    /// <summary>
    /// Updates <see cref="_publishedZones"/>, <see cref="_zoneRevisions"/> and <see cref="_ownerPropertyRevisions"/> for every building added,
    /// removed or changed in this publish.
    /// </summary>
    void UpdateZoneRevisions(HouseLeases leases, int oldCount, int newCount)
    {
        if (newCount != oldCount) _zonePlacesVersion++;
        for (int i = newCount; i < oldCount; i++)
        {
            TouchZone(_publishedZones[i]);
            TouchOwnerProperty(_list[i].Owner);
            TouchLeasePartner(leases, _list[i].Id);
        }

        if (_publishedZones.Length < newCount) Array.Resize(ref _publishedZones, Math.Max(newCount, _publishedZones.Length * 2));

        for (int i = 0; i < _changes.Count; i++)
        {
            var (place, snapshot) = _changes[i];
            int newZone = Replication.ZoneKeys.BuildingStreamAt(snapshot.Position);
            if (place < oldCount)
            {
                int oldZone = _publishedZones[place];
                if (oldZone != newZone)
                {
                    TouchZone(oldZone);
                    _zonePlacesVersion++;
                }

                var before = _list[place];
                if (PropertyChanged(before, snapshot))
                {
                    TouchOwnerProperty(before.Owner);
                    if (snapshot.Owner != before.Owner) TouchOwnerProperty(snapshot.Owner);
                    TouchLeasePartner(leases, snapshot.Id);
                    if (before.Id != snapshot.Id) TouchLeasePartner(leases, before.Id);
                }
            }
            else
            {
                TouchOwnerProperty(snapshot.Owner);
                TouchLeasePartner(leases, snapshot.Id);
            }

            _publishedZones[place] = newZone;
            TouchZone(newZone);
        }
    }

    /// <summary>
    /// Bumps the property revision of <paramref name="buildingId"/>'s landlord when it is currently leased out.
    /// </summary>
    void TouchLeasePartner(HouseLeases leases, string buildingId)
    {
        int landlord = leases.LandlordOf(buildingId);
        if (landlord >= 0) TouchOwnerProperty(landlord);
    }

    /// <summary>
    /// Whether any field read by <see cref="FactionProperties"/> changed between <paramref name="before"/> and <paramref name="after"/>.
    /// </summary>
    static bool PropertyChanged(BuildingSnapshot before, BuildingSnapshot after) =>
        before.Id != after.Id || before.Owner != after.Owner || before.Complete != after.Complete || before.Destroyed != after.Destroyed
        || before.Record != after.Record || before.TownBuilt != after.TownBuilt || before.WallParent != after.WallParent
        || (before.LevelPlacement is null) != (after.LevelPlacement is null)
        || before.Public != after.Public || before.EntryAccess != after.EntryAccess || before.Parent != after.Parent
        || before.Town != after.Town || before.Hibernated != after.Hibernated || before.Position != after.Position
        || !string.Equals(before.Name, after.Name, StringComparison.Ordinal)
        || !string.Equals(before.CustomName, after.CustomName, StringComparison.Ordinal)
        || !string.Equals(before.TownName, after.TownName, StringComparison.Ordinal);

    /// <summary>
    /// Bumps the property revision of <paramref name="owner"/> when it is a valid faction index.
    /// </summary>
    internal void TouchOwnerProperty(int owner)
    {
        if (owner >= 0) _ownerPropertyRevisions[owner] = _ownerPropertyRevisions.GetValueOrDefault(owner) + 1;
    }

    /// <summary>
    /// Marks <paramref name="zone"/> dirty in <see cref="_zoneRevisions"/>.
    /// </summary>
    void TouchZone(int zone) => _zoneRevisions[zone] = _zoneRevisions.GetValueOrDefault(zone) + 1;

    /// <summary>
    /// Looks at the sites the registry noted a change to since the last look, and at those whose turn it is.
    /// </summary>
    void LookAtTouched(World world, BuildingRegistry registry)
    {
        foreach (var site in registry.Touched) Take(site.Published!.Place, site, KeptOf(registry, site) ?? Remade(registry, site));

        _turn = (_turn + 1) % Turns;
        int count = registry.Count;
        LookAt(world, registry, count * _turn / Turns, count * (_turn + 1) / Turns);
    }

    /// <summary>
    /// Looks at the sites in the places <paramref name="from"/> up to <paramref name="to"/>.
    /// </summary>
    void LookAt(World world, BuildingRegistry registry, int from, int to)
    {
        var sites = registry.All;
        FindKept(world, registry, from, to);
        for (int i = from; i < to; i++) Take(i, sites[i], _scratch[i] ??= Remade(registry, sites[i]));
    }

    /// <summary>
    /// Notes that <paramref name="site"/> shows <paramref name="snapshot"/> in place <paramref name="place"/>.
    /// </summary>
    void Take(int place, BuildSite site, BuildingSnapshot snapshot)
    {
        site.Published!.Place = place;
        if (place >= _list.Count || !ReferenceEquals(_list[place], snapshot)) _changes.Add((place, snapshot));
    }

    /// <summary>
    /// Puts into <see cref="_scratch"/> the last snapshot of each site that still shows the same (null: it has to be made again), on the workers:
    /// each job reads the sites and writes its own places alone.
    /// </summary>
    void FindKept(World world, BuildingRegistry registry, int from, int to)
    {
        var sites = registry.All;
        world.ParallelFor((to - from + Block - 1) / Block, parallelFrom: 2, job =>
        {
            int first = from + job * Block, end = Math.Min(first + Block, to);
            for (int i = first; i < end; i++) _scratch[i] = KeptOf(registry, sites[i]);
        });
    }

    /// <summary>
    /// The last snapshot of <paramref name="site"/> while it shows the same; else null.
    /// </summary>
    static BuildingSnapshot? KeptOf(BuildingRegistry registry, BuildSite site)
    {
        if (site.Published is not { } last || last.Shown != ShownOf(registry, site)) return null;

        return SameMaterials(last.Snapshot.Materials, site.Materials) ? last.Snapshot : null;
    }

    /// <summary>
    /// A new snapshot of <paramref name="site"/>, kept for the next look.
    /// </summary>
    static BuildingSnapshot Remade(BuildingRegistry registry, BuildSite site)
    {
        var shown = ShownOf(registry, site);
        var snapshot = Make(site.Id, shown, [.. site.Materials.Select(ViewOf)]);
        site.Published = new Kept(shown, snapshot);

        return snapshot;
    }

    /// <summary>
    /// What <paramref name="s"/> shows now; its town is its <see cref="BuildingRegistry.TownRoot"/>'s.
    /// </summary>
    static Shown ShownOf(BuildingRegistry registry, BuildSite s)
    {
        var root = registry.TownRoot(s);
        var carried = s.Carried;

        return new Shown(s.Record, s.Position, s.Rotation, s.Floor, s.Parent, s.Owner, s.Progress, s.Target, s.Complete, s.Paused, s.Dismantling,
            s.WallParent, s.Public, s.Outside, root.Town, registry.TownNameOf(root), root.LevelTown?.Id, s.LevelPlacement, s.Destroyed, s.Name,
            s.CustomName, s.TownBuilt, s.PublicUse, s.EntryAccess, s.UseAccess, s.TradeAccess, carried?.Carrier, carried?.Local ?? default,
            carried?.Turn ?? Quaternion.Identity, s.Stowed, s.Hibernated, s.ExpiryUnixSeconds, s.ExpiryGameHours);
    }

    /// <summary>
    /// The snapshot of the site <paramref name="id"/> showing <paramref name="s"/> and <paramref name="materials"/>.
    /// </summary>
    static BuildingSnapshot Make(string id, in Shown s, MaterialView[] materials) =>
        new(id, s.Record, s.Position, s.Rotation, s.Floor, s.Parent, s.Owner, s.Progress, s.Target, materials, s.Complete, s.Paused)
        {
            Dismantling = s.Dismantling,
            WallParent = s.WallParent,
            Public = s.Public,
            Outside = s.Outside,
            Town = s.Town,
            TownName = s.TownName,
            TownRecord = s.TownRecord,
            LevelPlacement = s.LevelPlacement,
            Destroyed = s.Destroyed,
            Name = s.Name,
            CustomName = s.CustomName,
            TownBuilt = s.TownBuilt,
            PublicUse = s.PublicUse,
            EntryAccess = s.EntryAccess,
            UseAccess = s.UseAccess,
            TradeAccess = s.TradeAccess,
            Carrier = s.Carrier,
            CarriedAt = s.CarriedAt,
            CarriedTurn = s.CarriedTurn,
            Stowed = s.Stowed,
            Hibernated = s.Hibernated,
            ExpiryUnixSeconds = s.ExpiryUnixSeconds,
            ExpiryGameHours = s.ExpiryGameHours,
        };

    /// <summary>
    /// A material entry as a snapshot shows it.
    /// </summary>
    static MaterialView ViewOf(MaterialSlot m) => new(m.Item, m.Required, m.Delivered);

    /// <summary>
    /// Whether <paramref name="shown"/> shows <paramref name="slots"/> as they are now.
    /// </summary>
    static bool SameMaterials(IReadOnlyList<MaterialView> shown, MaterialSlot[] slots)
    {
        if (shown.Count != slots.Length) return false;

        for (int i = 0; i < slots.Length; i++)
        {
            if (shown[i] != ViewOf(slots[i])) return false;
        }

        return true;
    }
}
