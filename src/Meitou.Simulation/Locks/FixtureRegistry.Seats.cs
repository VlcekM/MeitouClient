using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.World;

namespace Meitou.Simulation.Locks;

/// <summary>
/// A chair or throne of a town or a camp, in world space, for picking and the player's Use order.
/// </summary>
public sealed record SeatSpot(string Id, string Building, string Record, Vector3 Position, int Owner, float Yaw)
{
    /// <summary>
    /// The furniture's physical facing; <see cref="Yaw"/> is the sitter's facing.
    /// </summary>
    public float PlacementYaw { get; init; } = Yaw;
    /// <summary>
    /// The sitter's facing as the game has it (<see cref="HomeSpot.FaithfulYaw"/>).
    /// </summary>
    public float FaithfulYaw { get; init; } = Yaw;
    /// <summary>
    /// Its building's town site (-1: none), for the owner its name bar shows.
    /// </summary>
    public int Site { get; init; } = -1;
}

/// <summary>
/// The registry's town seats: the chairs and thrones of the town buildings and of the camps.
/// </summary>
public sealed partial class FixtureRegistry
{
    /// <summary>
    /// The suffix that marks a town seat id (<c>&lt;building&gt;@seat&lt;index&gt;</c>).
    /// </summary>
    const string SeatMark = "@seat";

    /// <summary>
    /// Whether an id names a town seat (<c>&lt;building&gt;@seat&lt;index&gt;</c>), registered or not yet.
    /// </summary>
    public static bool IsSeat(string id) => id.LastIndexOf(SeatMark, StringComparison.Ordinal) is var at and > 0
        && at + SeatMark.Length < id.Length
        && id.AsSpan(at + SeatMark.Length).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>
    /// The town seats by id.
    /// </summary>
    readonly Dictionary<string, SeatSpot> _seatSpots = new(StringComparer.Ordinal);
    /// <summary>
    /// The keys of the buildings that have seats in <see cref="_seatSpots"/>.
    /// </summary>
    readonly HashSet<string> _seatedBuildings = new(StringComparer.Ordinal);
    /// <summary>
    /// The cache of <see cref="SeatSpots"/> (null: made again).
    /// </summary>
    IReadOnlyList<SeatSpot>? _publishedSeats;
    /// <summary>
    /// The town seats.
    /// </summary>
    public IReadOnlyList<SeatSpot> SeatSpots => _publishedSeats ??= [.. _seatSpots.Values];
    /// <summary>
    /// The town seat with id <paramref name="id"/>; null when none has it.
    /// </summary>
    public SeatSpot? FindSeat(string id) => _seatSpots.GetValueOrDefault(id);

    /// <summary>
    /// The original furniture a player-built seat in this town house can face: none once bought (<see cref="IsEmptied"/>).
    /// </summary>
    public IReadOnlyList<Vector3> TablesOfBuilding(string building) => _properties.TryGetValue(building, out var p) && !p.Purchased
            ? p.Building.Tables : [];

    /// <summary>
    /// Cached seat ids per <see cref="TownBuilding"/> indexed by <see cref="TownBuilding.SeatAt"/> index (null entries for non-seat spots), so
    /// hot-path callers (<see cref="SeatKeyOf(TownBuilding, HomeSpot)"/>, <see cref="SeatIdOf"/>) allocate zero bytes in steady state.
    /// </summary>
    static readonly ConditionalWeakTable<TownBuilding, string?[]> SeatKeysByBuilding = new();

    /// <summary>
    /// The canonical seat id for a chair or throne spot in a town building or player-built outpost stand-in (matches <c>ProductionSystem.SitOn</c>,
    /// <c>World.Furniture</c>, and <c>IdleSeatAsk.Seat</c>). The one way to map a <see cref="TownBuilding"/> and <see cref="HomeSpot"/> to a seat
    /// key; never hand-roll <c>building.RuntimeKey ?? SeatIdOf(...)</c>.
    /// </summary>
    internal static string? SeatKeyOf(TownBuilding building, HomeSpot spot) =>
        IsRegisterableSeat(spot) ? building.RuntimeKey ?? SeatIdOf(building, spot) : null;

    /// <summary>
    /// The id of a chair or throne in a town building's layout, using the same numbering as registration, or of the nest round it
    /// (<see cref="HomeSpot.SeatId"/>). Null for an unregistered kind or spot.
    /// Zero allocations in steady state via <see cref="SeatKeysByBuilding"/>.
    /// </summary>
    internal static string? SeatIdOf(TownBuilding building, HomeSpot spot)
    {
        if (!IsRegisterableSeat(spot)) return null;
        if (spot.SeatId is { } own) return own;

        var keys = SeatKeysByBuilding.GetValue(building, static b => BuildSeatKeys(b));
        for (int i = 0; i < building.SeatCount; i++)
            if (keys[i] is not null && building.SeatAt(i) == spot) return keys[i];

        return null;
    }

    /// <summary>
    /// The seat ids of <paramref name="building"/>'s seats in <see cref="TownBuilding.SeatAt"/> order, numbered as registration numbers them
    /// (null for a spot that is no registerable seat): the cache entry of <see cref="SeatKeysByBuilding"/>.
    /// </summary>
    static string?[] BuildSeatKeys(TownBuilding building)
    {
        var keys = new string?[building.SeatCount];
        int index = 0;
        for (int i = 0; i < building.SeatCount; i++)
        {
            if (IsRegisterableSeat(building.SeatAt(i))) keys[i] = SeatId(building.Key, index++);
        }

        return keys;
    }

    /// <summary>
    /// The chairs and thrones that get a town seat id.
    /// </summary>
    static bool IsRegisterableSeat(HomeSpot spot) => spot.Kind is HomeSpotKind.Chair or HomeSpotKind.ThroneSeat && spot.Record is not null;

    /// <summary>
    /// The id of the seat camp piece <paramref name="piece"/> is.
    /// </summary>
    internal static string CampSeatId(string piece) => SeatId(piece, 0);

    /// <summary>
    /// The stable id of the numbered town seat.
    /// </summary>
    static string SeatId(string building, int index) => $"{building}@seat{index.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Registers a town building's chairs and thrones as seats, numbered in the building's order.
    /// </summary>
    void RegisterSeats(TownBuilding building, int site, int owner)
    {
        int index = 0;
        foreach (var spot in building.Spots.Concat(building.Furniture))
        {
            if (IsRegisterableSeat(spot)) RegisterSeat(building.Key, index++, spot, site, owner);
        }

        _publishedSeats = null;
        IdsRevision++;
    }

    /// <summary>
    /// Registers the numbered seat <paramref name="spot"/> of <paramref name="building"/>, a town building or a camp's piece.
    /// </summary>
    void RegisterSeat(string building, int index, HomeSpot spot, int site, int owner)
    {
        string id = SeatId(building, index);
        _seatSpots[id] = new(id, building, spot.Record!, spot.Position, owner, spot.Yaw) { PlacementYaw = spot.PlacementYaw,
                FaithfulYaw = spot.FaithfulYaw, Site = site };
        _seatedBuildings.Add(building);
        _publishedSeats = null;
        IdsRevision++;
    }

    /// <summary>
    /// A code mod's claim gave town <paramref name="site"/> another owner: each seat there is its house's owner's, a camp's the town's.
    /// </summary>
    internal void GiveSeats(Population.PopulationData data, int site)
    {
        int townFaction = data.FactionOfSite(site);
        var owners = data.Sites[site].Buildings.ToDictionary(b => b.Key, b => OwnerNow(data, b, townFaction), StringComparer.Ordinal);
        foreach (var seat in _seatSpots.Values.Where(s => s.Site == site).ToArray())
            _seatSpots[seat.Id] = seat with { Owner = owners.GetValueOrDefault(seat.Building, townFaction) };

        _publishedSeats = null;
    }

    /// <summary>
    /// Removes a town building's seats and drops any <see cref="World.Furniture"/> reservations or clip clocks held for them.
    /// </summary>
    void RemoveSeats(World? world, string building)
    {
        if (_seatedBuildings.Remove(building))
        {
            foreach (var id in _seatSpots.Values.Where(s => s.Building == building).Select(s => s.Id).ToArray())
            {
                _seatSpots.Remove(id);
                world?.Furniture.Forget(id);
            }
        }

        _publishedSeats = null;
        IdsRevision++;
    }
}