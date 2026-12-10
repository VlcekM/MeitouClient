using System.Numerics;

namespace Meitou.Simulation.Carriers;

/// <summary>
/// A rectangle of a carrier's floor in the carrier's x and z.
/// </summary>
/// <param name="Min">Its least x and z (units).</param>
/// <param name="Max">Its greatest x and z (units).</param>
public readonly record struct FloorArea(Vector2 Min, Vector2 Max);

/// <summary>
/// A mount node of a carrier's floor: the snap node type it takes (as a building's <c>node type</c>), its place and its facing in the carrier's
/// space.
/// </summary>
public readonly record struct FloorNode(int NodeType, Vector3 Position, float Yaw);

/// <summary>
/// A floor of a carrier where it is this tick (docs/modding.md "Carriers"; Meitou's): rectangles at one height in the carrier's space. Its mod
/// publishes it (<see cref="CarrierSpaces.SetFloors"/>); the engine reads it wherever a floor changes its rules.
/// </summary>
/// <param name="Carrier">The carrier.</param>
/// <param name="Position">The carrier's origin in the world.</param>
/// <param name="Rotation">The carrier's turn.</param>
/// <param name="Height">The floor's height in the carrier's space.</param>
/// <param name="Areas">Its rectangles.</param>
public sealed record CarrierFloor(CarrierId Carrier, Vector3 Position, Quaternion Rotation, float Height, IReadOnlyList<FloorArea> Areas)
{
    /// <summary>
    /// Whether nothing outside reaches the floor (a raised ramp): a walk to a point over it fails as one without a path. An open floor is walked
    /// onto and built on, as the player's own ground.
    /// </summary>
    public bool Closed { get; init; }

    /// <summary>
    /// The nodes a building of their type snaps to (a turret's).
    /// </summary>
    public IReadOnlyList<FloorNode> Nodes { get; init; } = [];

    /// <summary>
    /// How far from the carrier's origin the floor reaches (units, on its plane).
    /// </summary>
    [Replication.WireIgnore]
    public float Radius => field > 0 ? field : field = Areas.Count == 0 ? 0 : Areas.Max(a => MathF.Max(a.Min.Length(), a.Max.Length()));

    /// <summary>
    /// Whether the world point <paramref name="point"/> stands on the floor: over one of its rectangles, within <paramref name="reach"/> of its
    /// height.
    /// </summary>
    public bool Holds(Vector3 point, float reach)
    {
        var local = Vector3.Transform(point - Position, Quaternion.Conjugate(Rotation));
        return MathF.Abs(local.Y - Height) <= reach && Over(new Vector2(local.X, local.Z));
    }

    /// <summary>
    /// Whether the flat world point <paramref name="point"/> lies over the floor, whatever its height.
    /// </summary>
    public bool HoldsFlat(Vector2 point)
    {
        var at = Position + Vector3.Transform(new Vector3(0, Height, 0), Rotation);
        var local = Vector3.Transform(new Vector3(point.X, at.Y, point.Y) - Position, Quaternion.Conjugate(Rotation));
        return Over(new Vector2(local.X, local.Z));
    }

    /// <summary>
    /// Whether a point of the carrier's plane lies in one of the rectangles (by index: the host asks it per character and per item each frame).
    /// </summary>
    bool Over(Vector2 flat)
    {
        for (int i = 0; i < Areas.Count; i++)
        {
            var a = Areas[i];
            if (flat.X >= a.Min.X && flat.X <= a.Max.X && flat.Y >= a.Min.Y && flat.Y <= a.Max.Y) return true;
        }

        return false;
    }
}

/// <summary>
/// The lane a moving carrier sweeps this tick (docs/modding.md "Carriers"; Meitou's): a character standing or walking in it, ahead of the body,
/// steps out of it sideways at its top speed, to the side it is already on, whatever it does (engine choice). Its mod publishes it
/// (<see cref="CarrierSpaces.SetLanes"/>).
/// </summary>
/// <param name="Position">The body's origin.</param>
/// <param name="Rotation">The body's turn.</param>
/// <param name="Half">The body's half size.</param>
/// <param name="Way">The way it goes along its length: +1 ahead, -1 backing.</param>
/// <param name="Reach">How far ahead of the body the lane reaches (units).</param>
public readonly record struct CarrierLane(Vector3 Position, Quaternion Rotation, Vector3 Half, float Way, float Reach)
{
    /// <summary>
    /// How far past the body's sides, beyond the character's radius, the lane is wide (units).
    /// </summary>
    public float SideMargin { get; init; } = 6;

    /// <summary>
    /// How far above or below the body a character still counts as in the lane (units: a roof or a cellar is not).
    /// </summary>
    public float HeightReach { get; init; } = 20;

    /// <summary>
    /// How far ahead of the body a character of <paramref name="radius"/> at <paramref name="at"/> stands and the way out sideways (the body's
    /// side it is on, its right on the middle line), when it stands in the lane; null otherwise.
    /// </summary>
    internal (float Distance, Vector2 Away)? Ahead(Vector3 at, float radius)
    {
        var local = Vector3.Transform(at - Position, Quaternion.Conjugate(Rotation));
        if (MathF.Abs(local.Y) > Half.Y + HeightReach) return null;
        if (MathF.Abs(local.X) > Half.X + radius + SideMargin) return null;

        float ahead = local.Z * Way - Half.Z;
        if (ahead < -radius || ahead > Reach + radius) return null;

        var side = Vector3.Transform(new Vector3(local.X < 0 ? -1 : 1, 0, 0), Rotation);
        var flat = new Vector2(side.X, side.Z);
        return flat.LengthSquared() < 1e-6f ? null : (ahead, Vector2.Normalize(flat));
    }
}

/// <summary>
/// The spaces the mods' carriers make (<see cref="World.CarrierSpaces"/>, docs/modding.md "Carriers"; Meitou's): each mod publishes its carriers'
/// floors and lanes as they are after its step, and the engine's systems read them where a carrier changes their rules, the next tick's parallel
/// movement step included (the lists are replaced whole, never changed). Empty, and asked nothing, while no mod publishes.
/// </summary>
public sealed class CarrierSpaces
{
    /// <summary>
    /// How far over a floor a body getting up still stands where it lies (units).
    /// </summary>
    const float StandReach = 20;
    /// <summary>
    /// How far from an open floor's height a point still counts as on it for building (units).
    /// </summary>
    const float GroundReach = 10;

    /// <summary>
    /// Each owner's floors and lanes as last published.
    /// </summary>
    readonly Dictionary<uint, (CarrierFloor[] Floors, CarrierLane[] Lanes)> _byOwner = [];

    /// <summary>
    /// Every floor published, the owners in the order they first published.
    /// </summary>
    public IReadOnlyList<CarrierFloor> Floors { get; private set; } = [];

    /// <summary>
    /// Every lane published.
    /// </summary>
    CarrierLane[] _lanes = [];

    /// <summary>
    /// Publishes the floors of the mod <paramref name="owner"/> (<see cref="CarrierId.OwnerOf"/>), in place of its last ones. Serial phases.
    /// </summary>
    public void SetFloors(uint owner, IReadOnlyList<CarrierFloor> floors)
    {
        ArgumentNullException.ThrowIfNull(floors);
        _byOwner[owner] = ([.. floors], _byOwner.GetValueOrDefault(owner).Lanes ?? []);
        Floors = [.. _byOwner.Values.SelectMany(o => o.Floors)];
    }

    /// <summary>
    /// Publishes the lanes of the mod <paramref name="owner"/>, in place of its last ones. Serial phases.
    /// </summary>
    public void SetLanes(uint owner, IReadOnlyList<CarrierLane> lanes)
    {
        ArgumentNullException.ThrowIfNull(lanes);
        _byOwner[owner] = (_byOwner.GetValueOrDefault(owner).Floors ?? [], [.. lanes]);
        _lanes = [.. _byOwner.Values.SelectMany(o => o.Lanes)];
    }

    /// <summary>
    /// Whether the ground point <paramref name="goal"/> lies under or on a closed floor, which nothing outside reaches.
    /// </summary>
    public bool ClosedAt(Vector2 goal)
    {
        foreach (var floor in Floors)
            if (floor.Closed && floor.HoldsFlat(goal)) return true;

        return false;
    }

    /// <summary>
    /// Whether <paramref name="point"/> lies over a floor, open or closed: a body getting up there stands where it lies, not on the ground under
    /// it.
    /// </summary>
    public bool Over(Vector3 point)
    {
        foreach (var floor in Floors)
            if (floor.Holds(point, StandReach)) return true;

        return false;
    }

    /// <summary>
    /// The open floor <paramref name="point"/> stands on within <paramref name="reach"/> of its height (building there: 10), or null: the player's
    /// own ground wherever it stands, no town's.
    /// </summary>
    public CarrierFloor? OpenAt(Vector3 point, float reach = GroundReach)
    {
        foreach (var floor in Floors)
            if (!floor.Closed && floor.Holds(point, reach)) return floor;

        return null;
    }

    /// <summary>
    /// The way (on the ground plane, unit length) a character of <paramref name="radius"/> at <paramref name="at"/> steps out of the nearest lane
    /// it stands in; null when it stands in none. Safe from the movement's parallel step.
    /// </summary>
    public Vector2? Away(Vector3 at, float radius)
    {
        var lanes = _lanes;
        Vector2? away = null;
        float nearest = float.MaxValue;
        foreach (var lane in lanes)
        {
            if (lane.Ahead(at, radius) is not { } found || found.Distance >= nearest) continue;

            (away, nearest) = (found.Away, found.Distance);
        }

        return away;
    }
}
