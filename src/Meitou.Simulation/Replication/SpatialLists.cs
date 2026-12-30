namespace Meitou.Simulation.Replication;

/// <summary>
/// The spatial members of one send (<see cref="SpatialMembers"/>) split by zone: for each zone with elements, the <see cref="ElementList"/> of each
/// member's elements there. A member that did not change since the send before (its object or revision is the same) keeps the lists of that send, so only
/// a member that moved is split again. The send's zone chunks carry these lists (docs/replication.md "Zone chunks and overlays").
/// </summary>
internal sealed class SpatialLists
{
    #region State

    /// <summary>
    /// The lists of each zone, by member ordinal (null: the member has no element in the zone).
    /// </summary>
    public Dictionary<int, ElementList?[]> ByZone { get; } = [];

    /// <summary>
    /// The object each member had.
    /// </summary>
    readonly object?[] _values = new object?[SpatialMembers.All.Count];

    /// <summary>
    /// The value of each member's gate when its lists were made.
    /// </summary>
    readonly object?[] _gates = new object?[SpatialMembers.All.Count];

    /// <summary>
    /// Frozen per-zone ground item revisions when this send's spatial lists were built.
    /// </summary>
    IReadOnlyDictionary<int, long>? _groundZoneRevisions;

    /// <summary>
    /// Frozen per-zone machine revisions when this send's spatial lists were built.
    /// </summary>
    IReadOnlyDictionary<int, long>? _machineZoneRevisions;

    /// <summary>
    /// Frozen per-zone building revisions when this send's spatial lists were built.
    /// </summary>
    IReadOnlyDictionary<int, long>? _buildingZoneRevisions;

    /// <summary>
    /// Releases retained snapshot object references and per-zone revision maps once a newer send has encoded against this one.
    /// </summary>
    internal void DetachSources()
    {
        Array.Clear(_values);
        Array.Clear(_gates);
        _groundZoneRevisions = null;
        _machineZoneRevisions = null;
        _buildingZoneRevisions = null;
        ByZone.Clear();
    }

    #endregion

    #region Making the lists

    /// <summary>
    /// The lists of the publish's spatial members; <paramref name="previous"/> (null: none) is the send before's.
    /// </summary>
    public static SpatialLists Encode(ReplicationParts parts, SpatialLists? previous, Action<int, Action<int>>? parallelFor = null)
    {
        var made = new SpatialLists
        {
            _groundZoneRevisions = parts.GroundZoneRevisions,
            _machineZoneRevisions = parts.MachineZoneRevisions,
            _buildingZoneRevisions = parts.BuildingZoneRevisions,
        };

        if (previous is not null) made.ByZone.EnsureCapacity(previous.ByZone.Count);

        foreach (var spatial in SpatialMembers.All)
        {
            var member = spatial.Member;
            var (value, gate) = (spatial.Source(parts), member.Gate?.Get(parts.Snapshot));
            (made._values[spatial.Ordinal], made._gates[spatial.Ordinal]) = (value, gate);

            if (previous is not null && made.Unchanged(previous, spatial, member, value, gate))
                made.Keep(previous, spatial.Ordinal);
            else if (member.Name == nameof(WorldSnapshot.GroundItems) && previous is not null && MemberEncoder.TrustReferences
                && previous._groundZoneRevisions is { } prevRevs && made._groundZoneRevisions is { } curRevs
                && value is IReadOnlyList<Items.GroundItemSnapshot> groundItems)
                made.SplitGroundItems(previous, spatial, groundItems, prevRevs, curRevs, parallelFor);
            else if (member.Name == nameof(WorldSnapshot.Machines) && previous is not null && MemberEncoder.TrustReferences
                && previous._machineZoneRevisions is { } prevMachRevs && made._machineZoneRevisions is { } curMachRevs
                && value is IReadOnlyList<Production.MachineSnapshot> machines)
                made.SplitMachines(parts, previous, spatial, machines, prevMachRevs, curMachRevs, parallelFor);
            else if (member.Name == nameof(WorldSnapshot.Buildings) && previous is not null && MemberEncoder.TrustReferences
                && previous._buildingZoneRevisions is { } prevBldRevs && made._buildingZoneRevisions is { } curBldRevs
                && value is IReadOnlyList<Construction.BuildingSnapshot> buildings)
                made.SplitBuildings(parts, previous, spatial, buildings, prevBldRevs, curBldRevs, parallelFor);
            else
                made.Split(parts, previous, spatial, value, parallelFor);
        }

        return made;
    }

    /// <summary>
    /// Incremental spatial split for <see cref="WorldSnapshot.Buildings"/>: carries unchanged building zones by reference and re-encodes only zones
    /// whose published building revision moved.
    /// </summary>
    void SplitBuildings(ReplicationParts parts, SpatialLists previous, SpatialMember spatial, IReadOnlyList<Construction.BuildingSnapshot> buildings,
        IReadOnlyDictionary<int, long> prevRevs, IReadOnlyDictionary<int, long> curRevs, Action<int, Action<int>>? parallelFor)
    {
        int ordinal = spatial.Ordinal;
        var dirty = new HashSet<int>();
        foreach (var (zone, rev) in curRevs)
            if (!prevRevs.TryGetValue(zone, out long was) || was != rev) dirty.Add(zone);
        foreach (var (zone, lists) in previous.ByZone)
            if (lists[ordinal] is { IsEmpty: false } list && !dirty.Contains(zone)) Lists(zone)[ordinal] = list;

        if (dirty.Count == 0) return;

        var groups = new Dictionary<int, List<object>>(dirty.Count);
        var places = parts.BuildingZonePlaces;
        foreach (int zone in dirty)
        {
            if (buildings.Count == 0 || !places.TryGetValue(zone, out var indices)) continue;

            var group = groups[zone] = new List<object>(indices.Count);
            foreach (int i in indices) group.Add(buildings[i]);
        }

        EncodeZones(previous, spatial, [.. dirty], groups, parallelFor);
    }

    /// <summary>
    /// Incremental spatial split for <see cref="WorldSnapshot.Machines"/>: carries unchanged machine zones by reference and re-encodes only zones
    /// whose published machine revision moved.
    /// </summary>
    void SplitMachines(ReplicationParts parts, SpatialLists previous, SpatialMember spatial, IReadOnlyList<Production.MachineSnapshot> machines,
        IReadOnlyDictionary<int, long> prevRevs, IReadOnlyDictionary<int, long> curRevs, Action<int, Action<int>>? parallelFor)
    {
        int ordinal = spatial.Ordinal;
        var dirty = new HashSet<int>();
        foreach (var (zone, rev) in curRevs)
            if (!prevRevs.TryGetValue(zone, out long was) || was != rev) dirty.Add(zone);
        foreach (var (zone, lists) in previous.ByZone)
            if (lists[ordinal] is { IsEmpty: false } list && !dirty.Contains(zone)) Lists(zone)[ordinal] = list;

        if (dirty.Count == 0) return;

        var groups = new Dictionary<int, List<object>>(dirty.Count);
        var places = parts.MachineZones().Places;
        foreach (int zone in dirty)
        {
            if (machines.Count == 0 || !places.TryGetValue(zone, out var indices)) continue;

            var group = groups[zone] = new List<object>(indices.Count);
            foreach (int i in indices) group.Add(machines[i]);
        }

        EncodeZones(previous, spatial, [.. dirty], groups, parallelFor);
    }

    /// <summary>
    /// Incremental spatial split for <see cref="WorldSnapshot.GroundItems"/>: carries unchanged zones by reference without boxing or serializing
    /// all 15k+ items, boxing and encoding only the zones whose ground-item revision changed.
    /// </summary>
    void SplitGroundItems(SpatialLists previous, SpatialMember spatial, IReadOnlyList<Items.GroundItemSnapshot> items,
        IReadOnlyDictionary<int, long> prevRevs, IReadOnlyDictionary<int, long> curRevs, Action<int, Action<int>>? parallelFor)
    {
        int ordinal = spatial.Ordinal;
        var dirty = new HashSet<int>();
        foreach (var (zone, rev) in curRevs)
            if (!prevRevs.TryGetValue(zone, out long was) || was != rev) dirty.Add(zone);
        foreach (var (zone, lists) in previous.ByZone)
            if (lists[ordinal] is { IsEmpty: false } list && !dirty.Contains(zone)) Lists(zone)[ordinal] = list;

        if (dirty.Count == 0) return;

        var groups = new Dictionary<int, List<object>>(dirty.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            int zone = ZoneKeys.KeyAt(item.Position.X, item.Position.Z);
            if (!dirty.Contains(zone)) continue;

            if (!groups.TryGetValue(zone, out var group)) groups[zone] = group = [];
            group.Add(item);
        }

        EncodeZones(previous, spatial, [.. dirty], groups, parallelFor);
    }

    /// <summary>
    /// Whether the member cannot have changed since the send before.
    /// </summary>
    bool Unchanged(SpatialLists previous, SpatialMember spatial, WorldMember member, object? value, object? gate)
    {
        if (!MemberEncoder.TrustReferences) return false;

        int k = spatial.Ordinal;
        if (member.Gate is not null && Equals(gate, previous._gates[k])) return true;

        return value is not null && !value.GetType().IsValueType && ReferenceEquals(value, previous._values[k]);
    }

    /// <summary>
    /// Takes the send before's lists of member <paramref name="ordinal"/> as they are.
    /// </summary>
    void Keep(SpatialLists previous, int ordinal)
    {
        foreach (var (zone, lists) in previous.ByZone)
        {
            if (lists[ordinal] is { IsEmpty: false } list) Lists(zone)[ordinal] = list;
        }
    }

    /// <summary>
    /// Splits a member's elements by zone and encodes each zone's, against the send before's list of that zone; a zone that had elements and has none
    /// now gets an empty list, which says they left.
    /// </summary>
    void Split(ReplicationParts parts, SpatialLists? previous, SpatialMember spatial, object? value, Action<int, Action<int>>? parallelFor)
    {
        var shape = spatial.Member.Shape!;
        var groups = new Dictionary<int, List<object>>();

        foreach (var element in shape.Split(value))
        {
            int zone = spatial.ZoneOf(parts, element);
            if (!groups.TryGetValue(zone, out var group)) groups[zone] = group = [];

            group.Add(element);
        }

        var zones = new HashSet<int>(groups.Keys);
        if (previous is not null) zones.UnionWith(previous.ByZone.Where(z => z.Value[spatial.Ordinal] is { IsEmpty: false }).Select(static z => z.Key));

        EncodeZones(previous, spatial, [.. zones], groups, parallelFor);
    }

    /// <summary>
    /// Encodes the elements of <paramref name="zoneKeys"/> (in parallel when enough zones changed) and stores non-empty or cleared lists.
    /// </summary>
    void EncodeZones(SpatialLists? previous, SpatialMember spatial, int[] zoneKeys, Dictionary<int, List<object>> groups,
        Action<int, Action<int>>? parallelFor)
    {
        if (zoneKeys.Length == 0) return;

        int ordinal = spatial.Ordinal;
        var shape = spatial.Member.Shape!;
        if (parallelFor is null || zoneKeys.Length < 8)
        {
            for (int i = 0; i < zoneKeys.Length; i++)
            {
                int zone = zoneKeys[i];
                var before = previous?.ByZone.GetValueOrDefault(zone)?[ordinal];
                var list = ElementList.Encode(shape, groups.GetValueOrDefault(zone) ?? [], null, before);
                if (!list.IsEmpty || before is { IsEmpty: false }) Lists(zone)[ordinal] = list;
            }

            return;
        }

        var encoded = new ElementList?[zoneKeys.Length];
        parallelFor(zoneKeys.Length, i =>
        {
            int zone = zoneKeys[i];
            var before = previous?.ByZone.GetValueOrDefault(zone)?[ordinal];
            var list = ElementList.Encode(shape, groups.GetValueOrDefault(zone) ?? [], null, before);
            if (!list.IsEmpty || before is { IsEmpty: false }) encoded[i] = list;
        });

        for (int i = 0; i < zoneKeys.Length; i++)
            if (encoded[i] is { } list) Lists(zoneKeys[i])[ordinal] = list;
    }

    /// <summary>
    /// The lists of a zone, made when the zone has none yet.
    /// </summary>
    ElementList?[] Lists(int zone)
    {
        if (!ByZone.TryGetValue(zone, out var lists)) ByZone[zone] = lists = new ElementList?[SpatialMembers.All.Count];

        return lists;
    }

    #endregion
}
