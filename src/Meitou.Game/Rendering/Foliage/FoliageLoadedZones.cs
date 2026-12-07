using System.Diagnostics;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Population;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// The zones the original has foliage in (docs/render-foliage.md "Faithful zones"): its zone loader builds one foliage object per loaded zone, and
/// the loaded zones are the camera's 3 x 3 block and the box round the player's characters (<see cref="ZoneActivation"/>), each staying
/// <see cref="ZoneActivation.LoadedLingerSeconds"/> once nothing asks for it.
/// </summary>
sealed class FoliageLoadedZones
{
    #region Block

    /// <summary>
    /// The block's centre zone: the zone of the camera when it was last moved.
    /// </summary>
    ZoneCoordinate? _centre;

    /// <summary>
    /// The zones asked for now.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _now = [];

    /// <summary>
    /// When each zone was last asked for, in seconds of <see cref="_clock"/>.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, double> _lastAsked = [];

    /// <summary>
    /// The clock the linger counts.
    /// </summary>
    readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>
    /// Asks for the zones of the camera's block round <paramref name="eye"/> (the original's focus; the eye stands in for it), those of the
    /// <paramref name="kept"/> points' boxes and those round <paramref name="arrival"/> (a flight's destination).
    /// </summary>
    public void Refresh(Vector3 eye, IReadOnlyList<Vector3> kept, Vector3? arrival)
    {
        double now = _clock.Elapsed.TotalSeconds;
        _now.Clear();
        AddBlock(Recentre(eye));
        if (arrival is { } at) AddBlock(WorldLayout.ZoneOf(at.X, at.Z));
        foreach (var point in kept) ZoneActivation.AddZonesAround(point, 0, _now);
        foreach (var zone in _now) _lastAsked[zone] = now;
        if (_lastAsked.Count > 4 * _now.Count + 64) Forget(now);
    }

    /// <summary>
    /// Whether the original has foliage in <paramref name="zone"/>: asked for now or within the linger.
    /// </summary>
    public bool Contains(ZoneCoordinate zone) =>
        _now.Contains(zone) || _lastAsked.TryGetValue(zone, out double t) && _clock.Elapsed.TotalSeconds - t <= ZoneActivation.LoadedLingerSeconds;

    #endregion

    #region Steps

    /// <summary>
    /// The block's centre for the camera at <paramref name="eye"/>: it moves to the camera's zone once the camera is more than
    /// <see cref="ZoneActivation.RecentreDistance"/> from the centre zone's middle on x or z (<c>FUN_140a0f820</c>).
    /// </summary>
    ZoneCoordinate Recentre(Vector3 eye)
    {
        var here = WorldLayout.ZoneOf(eye.X, eye.Z);
        if (_centre is not { } centre) return (_centre = here).Value;

        var middle = ZoneActivation.CentreOf(centre);
        bool moved = MathF.Abs(eye.X - middle.X) > ZoneActivation.RecentreDistance || MathF.Abs(eye.Z - middle.Y) > ZoneActivation.RecentreDistance;
        return moved ? (_centre = here).Value : centre;
    }

    /// <summary>
    /// The 3 x 3 zones round <paramref name="centre"/> into the asked set.
    /// </summary>
    void AddBlock(ZoneCoordinate centre)
    {
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                _now.Add(new ZoneCoordinate(centre.X + dx, centre.Y + dz));
    }

    /// <summary>
    /// Forgets the zones whose linger is over.
    /// </summary>
    void Forget(double now)
    {
        foreach (var zone in _lastAsked.Where(p => now - p.Value > ZoneActivation.LoadedLingerSeconds).Select(p => p.Key).ToList())
            _lastAsked.Remove(zone);
    }

    #endregion
}
