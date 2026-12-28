using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Cadence;

namespace Meitou.Simulation.Population;

/// <summary>
/// Immutable player and camera positions for a batch of sector builds. Population workers may still be reading it on later ticks.
/// </summary>
sealed class PatrolClearance
{
    /// <summary>
    /// Minimum separation of a new patrol centre from living characters on a crowded server, in world units.
    /// </summary>
    const float Minimum = 500;

    /// <summary>
    /// Living player positions indexed up to the normal exclusion distance.
    /// </summary>
    readonly ProximityGrid _players = new(planar: true);

    /// <summary>
    /// Focus points keep their full clearance even across a sector boundary.
    /// </summary>
    readonly ProximityGrid _focus = new(planar: true);

    /// <summary>
    /// Sectors containing a counting camera at the time of the snapshot.
    /// </summary>
    readonly HashSet<ZoneCoordinate>? _viewZones;

    /// <summary>
    /// The smallest acceptable squared clearance. A smaller configured distance already takes precedence.
    /// </summary>
    readonly float _minimumSquared;

    /// <summary>
    /// The normal clearance at which the first valid spot wins.
    /// </summary>
    internal float PreferredSquared { get; }

    /// <summary>
    /// Only servers with adaptive placement supply cameras. All other worlds require the original player distance.
    /// </summary>
    internal PatrolClearance(Vector2[] players, float distance, SeatCameras? cameras)
    {
        PreferredSquared = distance * distance;
        _minimumSquared = cameras is null ? PreferredSquared : Math.Min(PreferredSquared, Minimum * Minimum);

        foreach (var p in players) _players.Add(new Vector3(p.X, 0, p.Y), distance);
        _players.Build();

        if (cameras is null) return;

        _viewZones = cameras.CopyViewZones();
        foreach (var focus in cameras.Counting) _focus.Add(focus, distance);
        _focus.Build();
    }

    /// <summary>
    /// Rank usable points by their distance from the closest player. A negative result excludes the point altogether.
    /// </summary>
    internal float Score(Vector2 point)
    {
        var at = new Vector3(point.X, 0, point.Y);
        if (_viewZones is not null && (_viewZones.Contains(WorldLayout.ZoneOf(point.X, point.Y)) || _focus.Covers(at))) return -1;

        float distance = _players.NearestSquared(at);
        return distance < _minimumSquared ? -1 : distance;
    }
}
