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

    #endregion

    #region Making the lists

    /// <summary>
    /// The lists of the publish's spatial members; <paramref name="previous"/> (null: none) is the send before's.
    /// </summary>
    public static SpatialLists Encode(ReplicationParts parts, SpatialLists? previous)
    {
        var made = new SpatialLists();

        foreach (var spatial in SpatialMembers.All)
        {
            var member = spatial.Member;
            var (value, gate) = (spatial.Source(parts), member.Gate?.Get(parts.Snapshot));
            (made._values[spatial.Ordinal], made._gates[spatial.Ordinal]) = (value, gate);

            if (previous is not null && made.Unchanged(previous, spatial, member, value, gate)) made.Keep(previous, spatial.Ordinal);
            else made.Split(parts, previous, spatial, value);
        }

        return made;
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
    void Split(ReplicationParts parts, SpatialLists? previous, SpatialMember spatial, object? value)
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

        foreach (int zone in zones) Encode(previous, spatial, zone, groups.GetValueOrDefault(zone) ?? []);
    }

    /// <summary>
    /// Encodes the elements of one zone and keeps the list when it holds some or says that some left.
    /// </summary>
    void Encode(SpatialLists? previous, SpatialMember spatial, int zone, List<object> elements)
    {
        var before = previous?.ByZone.GetValueOrDefault(zone)?[spatial.Ordinal];
        var list = ElementList.Encode(spatial.Member.Shape!, elements, null, before);

        if (!list.IsEmpty || before is { IsEmpty: false }) Lists(zone)[spatial.Ordinal] = list;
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
