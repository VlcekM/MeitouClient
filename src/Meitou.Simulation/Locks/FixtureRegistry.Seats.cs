using System.Globalization;
using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Locks;

/// <summary>
/// A town chair or throne, in world space, for picking and the player's Use order.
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
/// The registry's town seats: the chairs and thrones of the town buildings.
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
    /// The id of a chair or throne in a town building's layout, using the same numbering as registration. Null for an unregistered kind or spot.
    /// </summary>
    internal static string? SeatIdOf(TownBuilding building, HomeSpot spot)
    {
        int index = 0;
        for (int i = 0; i < building.SeatCount; i++)
        {
            var candidate = building.SeatAt(i);
            if (!IsRegisterableSeat(candidate)) continue;
            if (candidate == spot) return SeatId(building, index);
            index++;
        }

        return null;
    }

    /// <summary>
    /// The chairs and thrones that get a town seat id.
    /// </summary>
    static bool IsRegisterableSeat(HomeSpot spot) => spot.Kind is HomeSpotKind.Chair or HomeSpotKind.ThroneSeat && spot.Record is not null;

    /// <summary>
    /// The stable id of the numbered town seat.
    /// </summary>
    static string SeatId(TownBuilding building, int index) => $"{building.Key}@seat{index.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Registers a town building's chairs and thrones as seats, numbered in the building's order.
    /// </summary>
    void RegisterSeats(TownBuilding building, int site, int owner)
    {
        int index = 0;
        foreach (var spot in building.Spots.Concat(building.Furniture))
        {
            if (!IsRegisterableSeat(spot)) continue;
            string id = SeatId(building, index++);
            _seatSpots[id] = new(id, building.Key, spot.Record!, spot.Position, owner, spot.Yaw) { PlacementYaw = spot.PlacementYaw,
                    FaithfulYaw = spot.FaithfulYaw, Site = site };
        }

        _publishedSeats = null;
        IdsRevision++;
    }

    /// <summary>
    /// Removes a town building's seats.
    /// </summary>
    void RemoveSeats(string building)
    {
        foreach (var id in _seatSpots.Values.Where(s => s.Building == building).Select(s => s.Id).ToArray())
            _seatSpots.Remove(id);

        _publishedSeats = null;
        IdsRevision++;
    }
}