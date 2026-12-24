using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The buildings of a <c>--no-gpu</c> run (docs/launch-options.md "Without a GPU"): the zones near the camera's target and the player's characters
/// laid out on workers (<see cref="WorldObjects.BuildZone"/>, as the object renderer lays them out) and kept for their indoor volumes and gateway
/// hulls only, so the interior view, picks, floors and runtime placements answer as in a drawn run. A runtime building's change lays its zone out
/// again, once per frame however many arrive (a loaded base places many); the old layout answers until the new one is in.
/// </summary>
sealed class HeadlessObjects : IObjectSpace
{
    #region Zones

    /// <summary>
    /// How far from a point it is asked about (the camera's target, a player character) a zone is laid out: a building may stand over its zone's
    /// edge, and the interior view opens furnished buildings around the town the player is in.
    /// </summary>
    const float Reach = WorldLayout.ZoneSize;

    /// <summary>
    /// The level's buildings and map features.
    /// </summary>
    readonly WorldObjects _objects;

    /// <summary>
    /// The laid-out zones by coordinate (only their indoor volumes and gateway hulls are kept).
    /// </summary>
    readonly Dictionary<ZoneCoordinate, ObjectStreamer.Zone> _zones = [];

    /// <summary>
    /// The zone layouts running on workers, by coordinate; a newer job for a zone replaces the older one.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, Task<ZoneObjects>> _jobs = [];

    /// <summary>
    /// The laid-out or in-flight zones whose placements changed since their layout started: laid out again by the next <see cref="Update"/> with
    /// none in flight.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _changed = [];

    /// <summary>
    /// The zones inside the grid with placements in them; a runtime building adds its zone.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _populated;

    /// <summary>
    /// The questions asked of <see cref="_zones"/>' indoor volumes.
    /// </summary>
    readonly InteriorIndex _rooms;

    /// <summary>
    /// Incremented whenever a zone's <see cref="ObjectStreamer.Zone.Interiors"/> changes.
    /// </summary>
    int _interiorVersion;

    /// <summary>
    /// Keeps the buildings of <paramref name="objects"/>; nothing is laid out before the first <see cref="Update"/>.
    /// </summary>
    public HeadlessObjects(WorldObjects objects)
    {
        _objects = objects;
        _populated = objects.PopulatedZones.Where(z => z.IsInsideGrid).ToHashSet();
        _rooms = new InteriorIndex(_zones, () => _interiorVersion);
    }

    /// <summary>
    /// The zones laid out.
    /// </summary>
    public int Loaded => _zones.Count;

    /// <summary>
    /// Takes the finished layouts in, lays the changed zones out again, starts the zones within <see cref="Reach"/> of any of
    /// <paramref name="points"/> and drops those a zone's width beyond all of them.
    /// </summary>
    public void Update(IReadOnlyList<Vector3> points)
    {
        TakeFinished();
        RelayChanged();
        StartNear(points);
        DropFar(points);
    }

    /// <summary>
    /// Takes the layouts the workers have finished as their zones.
    /// </summary>
    void TakeFinished()
    {
        foreach (var (coordinate, job) in _jobs.ToArray())
        {
            if (!job.IsCompleted) continue;
            _jobs.Remove(coordinate);
            if (job.IsCompletedSuccessfully) Take(job.Result);
            else Console.WriteLine($"warning   zone {coordinate}: {job.Exception?.InnerException?.Message}");
        }
    }

    /// <summary>
    /// Keeps a layout's indoor volumes and gateway hulls as its zone (replacing any older layout).
    /// </summary>
    void Take(ZoneObjects laid)
    {
        var (x0, z0) = WorldLayout.ZoneOrigin(laid.Zone);
        bool had = _zones.TryGetValue(laid.Zone, out var old) && old.Interiors.Length > 0;
        _zones[laid.Zone] = new ObjectStreamer.Zone
        {
            Coordinate = laid.Zone, X0 = x0, Z0 = z0, Interiors = [.. laid.Interiors], GateHulls = [.. laid.GateHulls], Ruins = [.. laid.Ruins],
        };
        if (laid.Interiors.Count > 0 || had) _interiorVersion++;
    }

    /// <summary>
    /// Lays out again each changed zone that is still kept and has no layout in flight (one in flight is laid out again once it is taken).
    /// </summary>
    void RelayChanged()
    {
        foreach (var coordinate in _changed.ToArray())
        {
            if (_jobs.ContainsKey(coordinate)) continue;
            _changed.Remove(coordinate);
            if (_zones.ContainsKey(coordinate)) Lay(coordinate);
        }
    }

    /// <summary>
    /// Starts laying out the populated zones within <see cref="Reach"/> of a point that are neither laid out nor being laid out.
    /// </summary>
    void StartNear(IReadOnlyList<Vector3> points)
    {
        foreach (var p in points)
        {
            var (lo, hi) = (WorldLayout.ZoneOf(p.X - Reach, p.Z - Reach), WorldLayout.ZoneOf(p.X + Reach, p.Z + Reach));
            for (int x = lo.X; x <= hi.X; x++)
                for (int y = lo.Y; y <= hi.Y; y++)
                {
                    var coordinate = new ZoneCoordinate(x, y);
                    if (_zones.ContainsKey(coordinate) || _jobs.ContainsKey(coordinate) || !_populated.Contains(coordinate)) continue;
                    if (DistanceTo(coordinate, p) <= Reach) Lay(coordinate);
                }
        }
    }

    /// <summary>
    /// Drops the zones farther than <see cref="Reach"/> and a zone's width from every point.
    /// </summary>
    void DropFar(IReadOnlyList<Vector3> points)
    {
        foreach (var coordinate in _zones.Keys.ToArray())
            if (points.All(p => DistanceTo(coordinate, p) > Reach + WorldLayout.ZoneSize))
            {
                if (_zones.Remove(coordinate, out var gone) && gone.Interiors.Length > 0) _interiorVersion++;
                _changed.Remove(coordinate);
            }
    }

    /// <summary>
    /// Distance on the ground plane from <paramref name="p"/> to a zone's square.
    /// </summary>
    static float DistanceTo(ZoneCoordinate coordinate, Vector3 p)
    {
        var (x0, z0) = WorldLayout.ZoneOrigin(coordinate);
        return ObjectStreamer.ZoneDistance(x0, z0, p);
    }

    /// <summary>
    /// Lays a zone out on a worker (again, when it already is: its current layout answers until the new one is taken).
    /// </summary>
    void Lay(ZoneCoordinate coordinate) => _jobs[coordinate] = BackgroundWork.Run(() => _objects.BuildZone(coordinate));

    /// <summary>
    /// A zone whose placements changed (<paramref name="key"/>'s): marked to be laid out again when it is laid out or being laid out, else kept among
    /// the zones to lay out. A ground item's coming and going changes no indoor volume (a loose item lays none) and is left out.
    /// </summary>
    void Relay(ZoneCoordinate coordinate, string key)
    {
        if (key.StartsWith(WorldObjects.GroundKeyPrefix, StringComparison.Ordinal)) return;

        if (coordinate.IsInsideGrid) _populated.Add(coordinate);
        if (_zones.ContainsKey(coordinate) || _jobs.ContainsKey(coordinate)) _changed.Add(coordinate);
    }

    #endregion

    #region Runtime placements

    /// <summary>
    /// Apply the ground diff without relaying zones. Loose items contribute no rooms.
    /// </summary>
    internal void UpdateGround(IReadOnlyList<(string Key, BuildingPlacement? Placement)> changes) => _objects.UpdateGround(changes);

    /// <inheritdoc/>
    public void AddRuntime(BuildingPlacement placement)
    {
        var previous = _objects.PutRuntime(placement);
        if (previous is not null && previous.Zone != placement.Zone) Relay(previous.Zone, previous.Key);
        Relay(placement.Zone, placement.Key);
    }

    /// <inheritdoc/>
    public void RemoveRuntime(string instanceId)
    {
        if (_objects.RemoveRuntime(instanceId) is { } removed) Relay(removed.Zone, removed.Key);
    }

    /// <inheritdoc/>
    public void SetCleared(BuildingPlacement placement, bool on)
    {
        if (_objects.SetCleared(placement.Key, on)) Relay(placement.Zone, placement.Key);
    }

    /// <inheritdoc/>
    public void FeaturesChanged(ZoneCoordinate zone) => _objects.InvalidateFeatures(zone);

    /// <inheritdoc/>
    public void ClearRuntime()
    {
        foreach (var zone in _objects.ClearRuntime()) Relay(zone, "");
    }

    #endregion

    #region Questions

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, int> InteriorView { get; set; } = new Dictionary<string, int>();

    /// <inheritdoc/>
    public IReadOnlySet<string> HiddenCarrierSites { get; set; } = new HashSet<string>();

    /// <inheritdoc/>
    public string? HiddenSurfaceBuilding { get; set; }

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, float>? Construction { get; set; }

    /// <inheritdoc/>
    public InteriorVolume? InteriorAt(Vector3 p, float margin = 0) => _rooms.At(p, margin, null);

    /// <inheritdoc/>
    public IEnumerable<InteriorVolume> LoadedInteriors() => _rooms.All();

    /// <inheritdoc/>
    public InteriorVolume? LoadedInterior(InteriorVolume volume) => _rooms.Loaded(volume);

    /// <inheritdoc/>
    public InteriorVolume? InteriorUnder(float x, float z) => _rooms.Under(x, z);

    /// <inheritdoc/>
    public InteriorVolume? InteriorFor(string placementId, bool ruins = false) => _rooms.For(placementId, ruins);

    /// <inheritdoc/>
    public InteriorVolume? ContainerFor(string parent, Vector3 near) => _rooms.ContainerFor(parent, near);

    /// <inheritdoc/>
    public int FloorMaterialUnder(Vector3 feet, bool inside) => _objects.Floors.MaterialUnder(feet, inside);

    /// <inheritdoc/>
    public float? FloorHeightAt(float x, float z, Func<string, int> floorOf) => _objects.Floors.HighestFloorAt(x, z, floorOf);

    /// <inheritdoc/>
    public float? FeatureHeightBelow(float x, float z, float top) => _objects.FeatureFloors.HighestBelow(x, z, top);

    /// <inheritdoc/>
    public (Vector3 Position, InteriorVolume Room, int Floor)? FloorHit(Vector3 origin, Vector3 direction, int floor, float maxDistance) =>
        _rooms.FloorHit(origin, direction, floor, maxDistance, HiddenSurfaceBuilding, HiddenCarrierSites, ruins: true);

    /// <inheritdoc/>
    public Vector3? MoveHit(Vector3 origin, Vector3 direction, int floor, float maxDistance) =>
        _rooms.FloorHit(origin, direction, floor, maxDistance, HiddenSurfaceBuilding, HiddenCarrierSites)?.Position;

    /// <inheritdoc/>
    public float? FaceHit(Vector3 origin, Vector3 direction, int floor, float maxDistance) =>
        _rooms.FaceHit(origin, direction, floor, maxDistance, HiddenSurfaceBuilding, HiddenCarrierSites);

    /// <inheritdoc/>
    public float? ShownInteriorHit(Vector3 origin, Vector3 direction, float maxDistance) =>
        _rooms.ShownHit(origin, direction, maxDistance, InteriorView);

    #endregion
}
