using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The questions asked of the loaded buildings' indoor volumes (<see cref="ObjectStreamer.Zone.Interiors"/>) by zone: which room holds a point, which
/// stands over it, which a pick ray meets. One answer for the object renderer's streamed zones and a <c>--no-gpu</c> run's
/// (<see cref="HeadlessObjects"/>), over the zone table it is given.
/// </summary>
sealed class InteriorIndex(Dictionary<ZoneCoordinate, ObjectStreamer.Zone> zones, Func<int> version)
{
    /// <summary>
    /// How far beyond a zone's edge a building may reach (it may stand over the edge), and how far a remembered interior answer stays good.
    /// </summary>
    internal const float Over = 200, Keep = 50;

    /// <summary>
    /// How much nearer than a pick's hit a shown interior wall or floor has to be met to hide it, world units: a floor under a target or a wall it
    /// stands flush against does not hide it (engine choice).
    /// </summary>
    const float ShownMargin = 0.05f;

    /// <summary>
    /// Loaded rooms by full placement key, rebuilt whenever <paramref name="version"/> advances.
    /// </summary>
    readonly Dictionary<string, InteriorVolume> _byPlacement = new(StringComparer.Ordinal);

    /// <summary>
    /// Loaded rooms by placement key and every suffix after a <c>:</c> (bare instance id), rebuilt with <see cref="_byPlacement"/>.
    /// </summary>
    readonly Dictionary<string, List<InteriorVolume>> _byId = new(StringComparer.Ordinal);

    /// <summary>
    /// The <paramref name="version"/> currently held in <see cref="_byPlacement"/> and <see cref="_byId"/> (-1 before the first build).
    /// </summary>
    int _indexedVersion = -1;

    /// <summary>
    /// The loaded zone at <paramref name="coordinate"/>, or null.
    /// </summary>
    internal ObjectStreamer.Zone? ZoneAt(ZoneCoordinate coordinate) => zones.GetValueOrDefault(coordinate);

    /// <summary>
    /// The indoor volume of a loaded building that contains <paramref name="p"/> (widened by <paramref name="margin"/>): the building
    /// <paramref name="prefer"/> names (a site's id or a level building's instance id) when its volume is one of them, else the innermost
    /// (<see cref="InteriorVolume.Within"/>); null for none.
    /// </summary>
    internal InteriorVolume? At(Vector3 p, float margin, string? prefer)
    {
        InteriorVolume? inner = null;

        // The zones within 200 units of the point (a building may stand over its zone's edge): the one it is in and at most three beside it.
        var (lo, hi) = (WorldLayout.ZoneOf(p.X - Over, p.Z - Over), WorldLayout.ZoneOf(p.X + Over, p.Z + Over));
        for (int x = lo.X; x <= hi.X; x++)
            for (int y = lo.Y; y <= hi.Y; y++)
            {
                if (ZoneAt(new ZoneCoordinate(x, y)) is not { Interiors.Length: > 0 } zone || ObjectStreamer.ZoneDistance(zone.X0, zone.Z0, p) > Over)
                    continue;

                foreach (var v in zone.Interiors)
                    if (v.Contains(p, margin))
                    {
                        if (prefer is not null && IsKeyOf(v.PlacementId, prefer)) return v;
                        if (v.Within(inner)) inner = v;
                    }
            }
        return inner;
    }

    /// <summary>
    /// Every loaded building's indoor volume.
    /// </summary>
    internal IEnumerable<InteriorVolume> All()
    {
        foreach (var zone in zones.Values)
            foreach (var room in zone.Interiors)
                yield return room;
    }

    /// <summary>
    /// The loaded volume of <paramref name="volume"/>'s building (the same, or its zone's re-laid one), or null once its zone is unloaded or the
    /// building removed or destroyed.
    /// </summary>
    internal InteriorVolume? Loaded(InteriorVolume volume)
    {
        if (volume.Footprint.Length == 0) return null;

        var at = volume.Footprint[0];
        var (lo, hi) = (WorldLayout.ZoneOf(at.X - Over, at.Y - Over), WorldLayout.ZoneOf(at.X + Over, at.Y + Over));
        for (int x = lo.X; x <= hi.X; x++)
            for (int y = lo.Y; y <= hi.Y; y++)
                if (ZoneAt(new ZoneCoordinate(x, y)) is { Interiors.Length: > 0 } zone)
                    foreach (var v in zone.Interiors)
                        if (ReferenceEquals(v, volume) || v.PlacementId == volume.PlacementId) return v;
        return null;
    }

    /// <summary>
    /// The indoor volume or gateway hull of a loaded building straight above or below the ground point (<paramref name="x"/>, <paramref name="z"/>),
    /// whatever the height: the highest when several overlap; null when none.
    /// </summary>
    internal InteriorVolume? Under(float x, float z)
    {
        InteriorVolume? best = null;
        foreach (var zone in zones.Values)
        {
            if (zone.Interiors.Length + zone.GateHulls.Length == 0 || ObjectStreamer.ZoneDistance(zone.X0, zone.Z0, new Vector3(x, 0, z)) > Over)
                continue;

            foreach (var v in zone.Interiors)
                if ((best is null || v.YMax > best.YMax) && v.ContainsGround(x, z)) best = v;
            foreach (var v in zone.GateHulls)
                if ((best is null || v.YMax > best.YMax) && v.ContainsGround(x, z)) best = v;
        }
        return best;
    }

    /// <summary>
    /// The loaded volume of a building or one of its layout objects (building id / item id), or null; includes ruins
    /// (<see cref="ObjectStreamer.Zone.Ruins"/>) when <paramref name="ruins"/> is set.
    /// </summary>
    internal InteriorVolume? For(string placementId, bool ruins = false)
    {
        EnsureIndex();
        int slash = placementId.IndexOf('/');
        var owner = slash < 0 ? placementId.AsSpan() : placementId.AsSpan(0, slash);
        if (_byPlacement.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(owner, out var room)) return room;

        if (ruins)
            foreach (var zone in zones.Values)
                foreach (var ruin in zone.Ruins)
                    if (owner.SequenceEqual(ruin.PlacementId)) return ruin;
        return null;
    }

    /// <summary>
    /// The loaded volume of the building a placed fixture names as its parent (a site's id or a level building's bare instance id), nearest to
    /// <paramref name="near"/> when instance ids repeat between zones; null when none is loaded.
    /// </summary>
    internal InteriorVolume? ContainerFor(string parent, Vector3 near)
    {
        EnsureIndex();
        if (!_byId.TryGetValue(parent, out var list)) return null;

        InteriorVolume? best = null;
        float bestDistance = float.MaxValue;
        foreach (var room in list)
        {
            float distance = room.Distance(near);
            if (distance < bestDistance) (best, bestDistance) = (room, distance);
        }

        return best;
    }

    /// <summary>
    /// Rebuilds <see cref="_byPlacement"/> and <see cref="_byId"/> when the loaded interiors changed.
    /// </summary>
    void EnsureIndex()
    {
        int current = version();
        if (_indexedVersion == current) return;

        _indexedVersion = current;
        _byPlacement.Clear();
        _byId.Clear();
        foreach (var zone in zones.Values)
            foreach (var room in zone.Interiors)
            {
                string key = room.PlacementId;
                _byPlacement.TryAdd(key, room);
                AddById(key, room);
                for (int i = 0; i < key.Length; i++)
                    if (key[i] == ':')
                        AddById(key[(i + 1)..], room);
            }
    }

    /// <summary>
    /// Records <paramref name="room"/> under <paramref name="id"/> in <see cref="_byId"/>.
    /// </summary>
    void AddById(string id, InteriorVolume room)
    {
        if (!_byId.TryGetValue(id, out var list)) _byId[id] = list = [];
        list.Add(room);
    }

    /// <summary>
    /// The nearest loaded building's floor a ray meets on floors up to <paramref name="floor"/>, with the building and the floor of the part met
    /// (<see cref="InteriorVolume.FloorMoveHit"/>); only <paramref name="only"/>'s when set, and none of <paramref name="cutAway"/> (on a carrier
    /// cut away from view); the ruins' too when <paramref name="ruins"/> (<see cref="ObjectStreamer.Zone.Ruins"/>). Null for none.
    /// </summary>
    internal (Vector3 Position, InteriorVolume Room, int Floor)? FloorHit(Vector3 origin, Vector3 direction, int floor, float maxDistance,
        string? only, IReadOnlySet<string> cutAway, bool ruins = false)
    {
        (Vector3, InteriorVolume, int)? best = null;
        foreach (var zone in zones.Values)
        {
            NearestFloor(zone.Interiors, origin, direction, floor, only, cutAway, ref maxDistance, ref best);
            if (ruins) NearestFloor(zone.Ruins, origin, direction, floor, only, cutAway, ref maxDistance, ref best);
        }
        return best;
    }

    /// <summary>
    /// <see cref="FloorHit"/>'s step over one list of volumes: a hit nearer than <paramref name="maxDistance"/> becomes <paramref name="best"/>
    /// and the new limit.
    /// </summary>
    static void NearestFloor(InteriorVolume[] rooms, Vector3 origin, Vector3 direction, int floor, string? only, IReadOnlySet<string> cutAway,
        ref float maxDistance, ref (Vector3, InteriorVolume, int)? best)
    {
        foreach (var room in rooms)
        {
            if (Skipped(room, only, cutAway)) continue;
            if (room.FloorMoveHit(origin, direction, floor, maxDistance) is not { } hit) continue;

            maxDistance = hit.Distance;
            best = (hit.Position, room, hit.Floor);
        }
    }

    /// <summary>
    /// The nearest distance within <paramref name="maxDistance"/> at which the ray first meets a loaded building's collision on a face nobody
    /// stands on (floors up to <paramref name="floor"/>), with <see cref="FloorHit"/>'s filters; null for none.
    /// </summary>
    internal float? FaceHit(Vector3 origin, Vector3 direction, int floor, float maxDistance, string? only, IReadOnlySet<string> cutAway)
    {
        float? best = null;
        foreach (var zone in zones.Values)
            foreach (var room in zone.Interiors)
            {
                if (Skipped(room, only, cutAway)) continue;
                if (room.FaceHit(origin, direction, floor, best ?? maxDistance) is { } t) best = t;
            }
        return best;
    }

    /// <summary>
    /// The nearest distance along the ray at which it meets any shown collision part (wall, floor, roof or underside) of a building in
    /// <paramref name="view"/> on floors up to the viewed one (all floors when <paramref name="allFloors"/>), within <paramref name="maxDistance"/>
    /// minus <see cref="ShownMargin"/>: what lies beyond is not pointed at (game: the pick's walk ends at such a building's hit,
    /// <c>FUN_140800250</c>). Null when none is in the way.
    /// </summary>
    internal float? ShownHit(Vector3 origin, Vector3 direction, float maxDistance, IReadOnlyDictionary<string, int> view, bool allFloors = false)
    {
        float limit = maxDistance - ShownMargin;
        if (view.Count == 0 || limit <= 0) return null;

        float? best = null;
        foreach (var zone in zones.Values)
            foreach (var room in zone.Interiors)
                if (view.TryGetValue(room.PlacementId, out int floor)
                    && room.ShownHit(origin, direction, allFloors ? int.MaxValue : floor, best ?? limit) is { } hit)
                    best = hit;
        return best;
    }

    /// <summary>
    /// Whether placement key <paramref name="key"/> is building <paramref name="id"/>'s: a site's key is its id, a level building's ends in ":" and
    /// its instance id.
    /// </summary>
    internal static bool IsKeyOf(string key, string id) =>
        key == id || key.Length > id.Length && key[key.Length - id.Length - 1] == ':' && key.EndsWith(id, StringComparison.Ordinal);

    /// <summary>
    /// Whether a pick leaves <paramref name="room"/> out: another building than the one whose surroundings are hidden, or one on a carrier cut away.
    /// </summary>
    static bool Skipped(InteriorVolume room, string? only, IReadOnlySet<string> cutAway) =>
        only is not null && room.PlacementId != only || cutAway.Count > 0 && cutAway.Contains(room.PlacementId);
}
