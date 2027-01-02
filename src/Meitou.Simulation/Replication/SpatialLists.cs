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

        if (previous is not null) made.KeepZones(previous);

        foreach (var spatial in SpatialMembers.All)
        {
            var member = spatial.Member;
            var (value, gate) = (spatial.Source(parts), member.Gate?.Get(parts.Snapshot));
            (made._values[spatial.Ordinal], made._gates[spatial.Ordinal]) = (value, gate);

            if (previous is not null && Unchanged(previous, spatial, member, value, gate)) continue;

            if (member.Name == nameof(WorldSnapshot.GroundItems) && previous is not null && MemberEncoder.TrustReferences
                && previous._groundZoneRevisions is { } prevRevs && made._groundZoneRevisions is { } curRevs
                && value is IReadOnlyList<Items.GroundItemSnapshot> groundItems)
                made.SplitGroundItems(previous, spatial, groundItems, prevRevs, curRevs, parallelFor);
            else if (member.Name == nameof(WorldSnapshot.Machines) && previous is not null && MemberEncoder.TrustReferences
                && previous._machineZoneRevisions is { } prevMachRevs && made._machineZoneRevisions is { } curMachRevs
                && value is IReadOnlyList<Production.MachineSnapshot> machines)
                made.SplitIndexed(previous, spatial, machines, parts.MachineZones().Places, prevMachRevs, curMachRevs, parallelFor);
            else if (member.Name == nameof(WorldSnapshot.Buildings) && previous is not null && MemberEncoder.TrustReferences
                && previous._buildingZoneRevisions is { } prevBldRevs && made._buildingZoneRevisions is { } curBldRevs
                && value is IReadOnlyList<Construction.BuildingSnapshot> buildings)
                made.SplitIndexed(previous, spatial, buildings, parts.BuildingZonePlaces, prevBldRevs, curBldRevs, parallelFor);
            else
                made.Split(parts, previous, spatial, value, parallelFor);
        }

        return made;
    }

    /// <summary>
    /// Carries all nonempty zones by reference. A zone emptied in the last send has already sent its removals.
    /// </summary>
    void KeepZones(SpatialLists previous)
    {
        ByZone.EnsureCapacity(previous.ByZone.Count);
        foreach (var (zone, lists) in previous.ByZone)
            if (HasElements(lists)) ByZone.Add(zone, lists);
    }

    /// <summary>
    /// Whether a zone still holds any spatial element.
    /// </summary>
    internal static bool HasElements(ElementList?[] lists)
    {
        foreach (var list in lists)
            if (list is { IsEmpty: false }) return true;

        return false;
    }

    /// <summary>
    /// Zones whose revision moved, including zones emptied since the previous publish.
    /// </summary>
    static HashSet<int> DirtyZones(IReadOnlyDictionary<int, long> prevRevs, IReadOnlyDictionary<int, long> curRevs)
    {
        var dirty = new HashSet<int>();
        foreach (var (zone, rev) in curRevs)
            if (!prevRevs.TryGetValue(zone, out long was) || was != rev) dirty.Add(zone);

        return dirty;
    }

    /// <summary>
    /// Machines and buildings already have per-zone indices in registry order. Read the captured lists through those indices directly.
    /// </summary>
    void SplitIndexed(SpatialLists previous, SpatialMember spatial, IReadOnlyList<object> elements, IReadOnlyDictionary<int, List<int>> places,
        IReadOnlyDictionary<int, long> prevRevs, IReadOnlyDictionary<int, long> curRevs, Action<int, Action<int>>? parallelFor)
    {
        var dirty = DirtyZones(prevRevs, curRevs);
        if (dirty.Count == 0) return;

        EncodeZones(previous, spatial.Ordinal, [.. dirty], Encode, parallelFor);

        ElementList Encode(int zone, ElementList? before)
        {
            if (elements.Count == 0 || !places.TryGetValue(zone, out var indices)) return ElementList.None;

            return ElementList.EncodePlaces(spatial.Member.Shape!, elements, null, before, null, indices);
        }
    }

    /// <summary>
    /// Incremental spatial split for <see cref="WorldSnapshot.GroundItems"/>: carries unchanged zones by reference without boxing or serializing
    /// all 15k+ items, boxing and encoding only the zones whose ground-item revision changed.
    /// </summary>
    void SplitGroundItems(SpatialLists previous, SpatialMember spatial, IReadOnlyList<Items.GroundItemSnapshot> items,
        IReadOnlyDictionary<int, long> prevRevs, IReadOnlyDictionary<int, long> curRevs, Action<int, Action<int>>? parallelFor)
    {
        var dirty = DirtyZones(prevRevs, curRevs);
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
    static bool Unchanged(SpatialLists previous, SpatialMember spatial, WorldMember member, object? value, object? gate)
    {
        if (!MemberEncoder.TrustReferences) return false;

        int k = spatial.Ordinal;
        if (member.Gate is not null && Equals(gate, previous._gates[k])) return true;

        return value is not null && !value.GetType().IsValueType && ReferenceEquals(value, previous._values[k]);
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
    /// Encodes a member split into per-zone lists. Zones absent from the groups have lost their elements.
    /// </summary>
    void EncodeZones(SpatialLists? previous, SpatialMember spatial, int[] zoneKeys, Dictionary<int, List<object>> groups,
        Action<int, Action<int>>? parallelFor)
    {
        EncodeZones(previous, spatial.Ordinal, zoneKeys, Encode, parallelFor);

        ElementList Encode(int zone, ElementList? before) => groups.TryGetValue(zone, out var group)
            ? ElementList.Encode(spatial.Member.Shape!, group, null, before)
            : ElementList.None;
    }

    /// <summary>
    /// Encodes the affected zones in parallel when enough changed. Only the calling thread updates the zone dictionary.
    /// </summary>
    void EncodeZones(SpatialLists? previous, int ordinal, int[] zoneKeys, Func<int, ElementList?, ElementList> encode,
        Action<int, Action<int>>? parallelFor)
    {
        if (zoneKeys.Length == 0) return;

        if (parallelFor is null || zoneKeys.Length < 8)
        {
            foreach (int zone in zoneKeys) Store(previous, zone, ordinal, Encode(zone));

            return;
        }

        var encoded = new ElementList[zoneKeys.Length];
        parallelFor(zoneKeys.Length, i => encoded[i] = Encode(zoneKeys[i]));

        for (int i = 0; i < zoneKeys.Length; i++) Store(previous, zoneKeys[i], ordinal, encoded[i]);

        ElementList Encode(int zone) => encode(zone, previous?.ByZone.GetValueOrDefault(zone)?[ordinal]);
    }

    /// <summary>
    /// Copies the shared zone array only on its first change. Older sends can still be building keyframes from the original array.
    /// </summary>
    void Store(SpatialLists? previous, int zone, int ordinal, ElementList list)
    {
        ByZone.TryGetValue(zone, out var lists);
        var held = lists?[ordinal];
        if (ReferenceEquals(held, list) || (list.IsEmpty && held is not { IsEmpty: false })) return;

        if (lists is null)
            ByZone[zone] = lists = new ElementList?[SpatialMembers.All.Count];
        else if (ReferenceEquals(lists, previous?.ByZone.GetValueOrDefault(zone)))
            ByZone[zone] = lists = (ElementList?[])lists.Clone();

        lists[ordinal] = list;
    }

    #endregion
}
