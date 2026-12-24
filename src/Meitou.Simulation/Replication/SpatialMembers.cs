using System.Numerics;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Replication;

/// <summary>
/// A public world member whose elements stand at a place: it travels in the zone chunks (<see cref="SpatialLists"/>), each element in the chunk of the
/// zone it stands in, so a client holds what is in the zones it sees instead of the whole world's.
/// </summary>
internal sealed class SpatialMember
{
    /// <summary>
    /// The member.
    /// </summary>
    public required WorldMember Member { get; init; }

    /// <summary>
    /// Where this member is in <see cref="SpatialMembers.All"/> (the bit it has in a zone chunk's list mask).
    /// </summary>
    public int Ordinal { get; init; }

    /// <summary>
    /// The key of the zone an element stands in.
    /// </summary>
    public required Func<ReplicationParts, object, int> ZoneOf { get; init; }

    /// <summary>
    /// What the member is in a publish (a public member of its snapshot, but the machines: the neutral list).
    /// </summary>
    public required Func<ReplicationParts, object?> Source { get; init; }
}

/// <summary>
/// The spatial members of <see cref="WorldSnapshot"/> and the zone each of their elements stands in (docs/replication.md "Zone chunks and overlays").
/// </summary>
internal static class SpatialMembers
{
    #region Table

    /// <summary>
    /// The names of the spatial members and where an element of each stands.
    /// </summary>
    static readonly (string Name, Func<ReplicationParts, object, int> ZoneOf)[] Places =
    [
        (nameof(WorldSnapshot.GroundItems), static (_, e) => KeyOf(((GroundItemSnapshot)e).Position)),
        (nameof(WorldSnapshot.Containers), static (_, e) => KeyOf(((Locks.ContainerSpot)e).Position)),
        (nameof(WorldSnapshot.Seats), static (_, e) => KeyOf(((SeatSpot)e).Position)),
        (nameof(WorldSnapshot.Beds), static (_, e) => KeyOf(((BedSpot)e).Position)),
        (nameof(WorldSnapshot.Dummies), static (_, e) => KeyOf(((TrainingSpot)e).Position)),
        (nameof(WorldSnapshot.Cages), static (_, e) => KeyOf(((CageSpot)e).Position)),
        (nameof(WorldSnapshot.DoorPicks), static (_, e) => KeyOf(((DoorPick)e).Position)),
        (nameof(WorldSnapshot.Doors), static (_, e) => ZoneOfDoor((KeyValuePair<(string, int), DoorView>)e)),
        (nameof(WorldSnapshot.Ruins), static (_, e) => KeyOf(((RuinedBuilding)e).Building.Position)),
        (nameof(WorldSnapshot.EmptiedHouses), static (_, e) => KeyOf(((Meitou.Data.World.TownBuilding)e).Position)),
        (nameof(WorldSnapshot.Buildings), static (_, e) => ZoneKeys.BuildingStreamAt(((Construction.BuildingSnapshot)e).Position)),
        (nameof(WorldSnapshot.NestBuildings), static (_, e) => KeyOf(((Construction.BuildingSnapshot)e).Position)),
        (nameof(WorldSnapshot.NestMeshes), static (_, e) => KeyOf(((NestMesh)e).Position)),
        (nameof(WorldSnapshot.CarrierFloors), static (_, e) => KeyOf(((CarrierFloor)e).Position)),
        (nameof(WorldSnapshot.Projectiles), static (_, e) => KeyOf(((ProjectileSnapshot)e).Position)),
        (nameof(WorldSnapshot.LevelBuildings), static (_, e) => ZoneOfBuildingKey(((Publishing.LevelBuildingState)e).Key)),
        (nameof(WorldSnapshot.Machines), static (parts, e) => parts.MachineZone(((Production.MachineSnapshot)e).Site)),
    ];

    /// <summary>
    /// The spatial members, in wire order.
    /// </summary>
    public static readonly IReadOnlyList<SpatialMember> All = Build();

    /// <summary>
    /// The members by name.
    /// </summary>
    static readonly Dictionary<string, SpatialMember> ByName = All.ToDictionary(static m => m.Member.Name);

    /// <summary>
    /// The public members that are not spatial: what the global stream carries (the machines are the seat bucket's and in neither).
    /// </summary>
    public static readonly IReadOnlyList<WorldMember> Global = [.. WorldMembers.Public.Where(static m => !ByName.ContainsKey(m.Name))];

    /// <summary>
    /// The spatial member named <paramref name="name"/>.
    /// </summary>
    public static SpatialMember Named(string name) => ByName[name];

    /// <summary>
    /// Whether the member named <paramref name="name"/> is spatial.
    /// </summary>
    public static bool Contains(string name) => ByName.ContainsKey(name);

    /// <summary>
    /// Makes the table from <see cref="Places"/>, the members found by name.
    /// </summary>
    static List<SpatialMember> Build()
    {
        var made = new List<SpatialMember>();

        foreach (var (name, zoneOf) in Places)
        {
            var member = WorldMembers.All.Single(m => m.Name == name);
            Func<ReplicationParts, object?> source = name == nameof(WorldSnapshot.Machines) ? static p => p.PublicMachines : p => member.Get(p.Snapshot);
            made.Add(new SpatialMember { Member = member, Ordinal = made.Count, ZoneOf = zoneOf, Source = source });
        }

        return made;
    }

    #endregion

    #region Zones

    /// <summary>
    /// The key of the zone a position stands in.
    /// </summary>
    static int KeyOf(Vector3 position) => ZoneKeys.KeyAt(position.X, position.Z);

    /// <summary>
    /// The zone of a door: where it is, else (a door that has no place yet) the zone its building's key names.
    /// </summary>
    static int ZoneOfDoor(KeyValuePair<(string Building, int Door), DoorView> door) =>
        door.Value.Position != default ? KeyOf(door.Value.Position) : ZoneOfBuildingKey(door.Key.Building);

    /// <summary>
    /// The zone a building key names (<see cref="Meitou.Data.World.BuildingKey.Of"/>: <c>X.Y:instance</c>); zone 0, 0 for a key that names none (a
    /// building a player placed).
    /// </summary>
    static int ZoneOfBuildingKey(string key)
    {
        int colon = key.IndexOf(':');
        int dot = colon > 1 ? key.IndexOf('.', 1) : -1;
        if (dot < 0) return 0;

        bool named = int.TryParse(key.AsSpan(0, dot), out int x) & int.TryParse(key.AsSpan(dot + 1, colon - dot - 1), out int y);
        return named ? ZoneKeys.KeyOf(new Meitou.Data.World.ZoneCoordinate(x, y)) : 0;
    }

    #endregion
}
