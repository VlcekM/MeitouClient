using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The buildings the player placed (docs/simulation.md "Buildings", host seam): one thread-safe overlay on the level data's placements, shared by
/// every <see cref="ZoneGeometryGatherer"/>. <see cref="ZoneGeometryGatherer.NearBuildings"/> and so <see cref="ZoneGeometryGatherer.BuildingHash"/>
/// see it, so a zone's cache key changes with it; an empty overlay changes nothing. Readers get a snapshot, writers replace it whole.
/// </summary>
public sealed class NavRuntimeBuildings
{
    /// <summary>
    /// How far (units) a building reaches past its zone box in the gatherer (<c>BuildingReach</c>) plus the gather margin: the zones a placement
    /// can shape.
    /// </summary>
    public const float Reach = 600 + 72;

    /// <summary>
    /// Serialises the writers; readers take <see cref="_byZone"/> without it.
    /// </summary>
    readonly object _gate = new();
    /// <summary>
    /// Every placement by its instance key, under <see cref="_gate"/>.
    /// </summary>
    readonly Dictionary<string, BuildingPlacement> _all = new(StringComparer.Ordinal);
    /// <summary>
    /// The placements by the zone they were placed in: a snapshot replaced whole by each change.
    /// </summary>
    volatile Dictionary<ZoneCoordinate, BuildingPlacement[]> _byZone = [];

    /// <summary>
    /// The player's towns as the foliage placer sees them: a snapshot replaced whole (<see cref="SetFoliageTowns"/>).
    /// </summary>
    volatile PlayerFoliageTowns _foliageTowns = PlayerFoliageTowns.None;

    /// <summary>
    /// The player's towns, which keep <c>avoid towns</c> foliage away like the level's (<see cref="PlayerFoliageTowns"/>); none by default.
    /// </summary>
    public PlayerFoliageTowns FoliageTowns => _foliageTowns;

    /// <summary>
    /// The shapes that are no game buildings (a parked carrier's open floor), gathered with the placements.
    /// </summary>
    public NavRuntimeShapes Shapes { get; } = new();

    /// <summary>
    /// The terrain patches the zone builds stand on (docs/game/terrain-patches.md): the game's, taken up by <see cref="NavSystem.FollowTerrain"/>
    /// when it builds the zones under a change again; none by default.
    /// </summary>
    public TerrainEditLayer Terrain { get; } = new();

    /// <summary>
    /// Replaces the player's towns. The caller builds the zones they reach again (<see cref="NavSystem.SetPlayerTowns"/>).
    /// </summary>
    public void SetFoliageTowns(PlayerFoliageTowns towns) => _foliageTowns = towns;

    /// <summary>
    /// Whether no placement is in the overlay.
    /// </summary>
    public bool IsEmpty => _byZone.Count == 0;

    /// <summary>
    /// Raised after a placement is added, replaced or removed, with the zone it was placed in (both zones when a replacement moves it): what else
    /// keeps zone-wide results (the ragdolls' collision) drops them.
    /// </summary>
    public event Action<ZoneCoordinate>? Changed;

    /// <summary>
    /// Whether <paramref name="a"/> and <paramref name="b"/> carry the same navmesh inputs (place, record, state, layouts, ruin, interior and
    /// ownership flags, and whose swaps their furniture takes).
    /// </summary>
    public static bool SamePlacement(BuildingPlacement a, BuildingPlacement b) =>
        a.Zone == b.Zone && a.InstanceId == b.InstanceId && a.BuildingId == b.BuildingId
        && a.Position == b.Position && a.Rotation == b.Rotation
        && a.StateId == b.StateId && a.WorldY == b.WorldY && a.Key == b.Key
        && a.DestroyedOverride == b.DestroyedOverride && a.WithoutInterior == b.WithoutInterior
        && a.PlayerOwned == b.PlayerOwned && a.InteriorLayout == b.InteriorLayout
        && a.ExteriorLayout == b.ExteriorLayout && a.FurnitureOwner == b.FurnitureOwner && a.TargetsZoneRecord == b.TargetsZoneRecord
        && a.StateZone == b.StateZone;

    /// <summary>
    /// Whether a placement of <paramref name="key"/> is in the overlay.
    /// </summary>
    public bool Contains(string key)
    {
        lock (_gate)
            return _all.ContainsKey(key);
    }

    /// <summary>
    /// Adds or replaces a placement (by global placement key).
    /// </summary>
    public void Add(BuildingPlacement placement) => TryAdd(placement, out _);

    /// <summary>
    /// Adds or replaces <paramref name="placement"/> (by global placement key); returns false when the overlay already holds an identical placement
    /// (<see cref="SamePlacement"/>).
    /// </summary>
    internal bool TryAdd(BuildingPlacement placement, out BuildingPlacement? replaced)
    {
        lock (_gate)
        {
            if (_all.TryGetValue(placement.Key, out replaced) && SamePlacement(replaced, placement)) return false;

            _all[placement.Key] = placement;
            RebuildIndex();
        }

        if (replaced is not null && replaced.Zone != placement.Zone) Changed?.Invoke(replaced.Zone);

        Changed?.Invoke(placement.Zone);
        return true;
    }

    /// <summary>
    /// Removes a placement; returns it, or null when there was none.
    /// </summary>
    public BuildingPlacement? Remove(string instanceId)
    {
        BuildingPlacement? removed;
        lock (_gate)
        {
            if (!_all.Remove(instanceId, out removed)) return null;

            RebuildIndex();
        }

        Changed?.Invoke(removed.Zone);
        return removed;
    }

    /// <summary>
    /// Applies a batch of removals and additions in one snapshot swap, skipping unchanged placements (<see cref="SamePlacement"/>); returns the zones
    /// reached by every changed placement.
    /// </summary>
    internal HashSet<ZoneCoordinate> Update(IEnumerable<string> remove, IEnumerable<BuildingPlacement> add, out bool changed)
    {
        var homeZones = new HashSet<ZoneCoordinate>();
        var reached = new HashSet<ZoneCoordinate>();
        changed = false;

        lock (_gate)
        {
            foreach (string key in remove)
            {
                if (!_all.Remove(key, out var removed)) continue;

                changed = true;
                homeZones.Add(removed.Zone);
                reached.UnionWith(ZonesReached(removed.Position));
            }

            foreach (var placement in add)
            {
                if (_all.TryGetValue(placement.Key, out var old) && SamePlacement(old, placement)) continue;

                _all[placement.Key] = placement;
                changed = true;
                if (old is not null)
                {
                    homeZones.Add(old.Zone);
                    reached.UnionWith(ZonesReached(old.Position));
                }

                homeZones.Add(placement.Zone);
                reached.UnionWith(ZonesReached(placement.Position));
            }

            if (changed) RebuildIndex();
        }

        foreach (var zone in homeZones) Changed?.Invoke(zone);
        return reached;
    }

    /// <summary>
    /// Replaces the entire overlay with <paramref name="placements"/> in one snapshot swap; returns the zones reached by every added, removed or
    /// changed placement.
    /// </summary>
    internal HashSet<ZoneCoordinate> ReplaceAll(IEnumerable<BuildingPlacement> placements, out bool changed)
    {
        var next = ToMap(placements);
        var homeZones = new HashSet<ZoneCoordinate>();
        var reached = new HashSet<ZoneCoordinate>();
        changed = false;

        lock (_gate)
        {
            foreach (var (key, old) in _all)
            {
                if (next.TryGetValue(key, out var updated) && SamePlacement(old, updated)) continue;

                changed = true;
                homeZones.Add(old.Zone);
                reached.UnionWith(ZonesReached(old.Position));
            }

            foreach (var (key, placement) in next)
            {
                if (_all.TryGetValue(key, out var old) && SamePlacement(old, placement)) continue;

                changed = true;
                homeZones.Add(placement.Zone);
                reached.UnionWith(ZonesReached(placement.Position));
            }

            if (changed)
            {
                _all.Clear();
                foreach (var (key, placement) in next) _all[key] = placement;
                RebuildIndex();
            }
        }

        foreach (var zone in homeZones) Changed?.Invoke(zone);
        return reached;
    }

    /// <summary>
    /// The zones reached by every placement that differs between the current overlay and <paramref name="placements"/>, without changing the overlay.
    /// </summary>
    internal HashSet<ZoneCoordinate> DiffZones(IEnumerable<BuildingPlacement> placements)
    {
        var next = ToMap(placements);
        var reached = new HashSet<ZoneCoordinate>();
        lock (_gate)
        {
            foreach (var (key, old) in _all)
            {
                if (!next.TryGetValue(key, out var updated) || !SamePlacement(old, updated))
                    reached.UnionWith(ZonesReached(old.Position));
            }

            foreach (var (key, placement) in next)
            {
                if (!_all.TryGetValue(key, out var old) || !SamePlacement(old, placement))
                    reached.UnionWith(ZonesReached(placement.Position));
            }
        }

        return reached;
    }

    /// <summary>
    /// Indexes <paramref name="placements"/> by key (last wins).
    /// </summary>
    static Dictionary<string, BuildingPlacement> ToMap(IEnumerable<BuildingPlacement> placements)
    {
        var map = new Dictionary<string, BuildingPlacement>(StringComparer.Ordinal);
        foreach (var placement in placements) map[placement.Key] = placement;
        return map;
    }

    /// <summary>
    /// Replaces <see cref="_byZone"/> with each zone's placements sorted by key so the zone building hash does not depend on insertion order.
    /// </summary>
    void RebuildIndex() =>
        _byZone = _all.Values
            .GroupBy(p => p.Zone)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray());

    /// <summary>
    /// Removes everything; returns the removed placements.
    /// </summary>
    public List<BuildingPlacement> Clear()
    {
        List<BuildingPlacement> removed;
        lock (_gate)
        {
            removed = _all.Values.ToList();
            _all.Clear();
            _byZone = [];
        }

        foreach (var zone in removed.Select(r => r.Zone).Distinct())
            Changed?.Invoke(zone);

        return removed;
    }

    /// <summary>
    /// Every placement now.
    /// </summary>
    public List<BuildingPlacement> All()
    {
        lock (_gate)
            return [.. _all.Values];
    }

    /// <summary>
    /// The placements in <paramref name="zone"/> (by where they were placed) in the snapshot of now; empty for none.
    /// </summary>
    public IReadOnlyList<BuildingPlacement> In(ZoneCoordinate zone) => _byZone.TryGetValue(zone, out var list) ? list : [];

    /// <summary>
    /// The zones whose mesh a building at <paramref name="position"/> can change: its own and the neighbours within <see cref="Reach"/> of it.
    /// </summary>
    public static IEnumerable<ZoneCoordinate> ZonesReached(Vector3 position)
    {
        var home = WorldLayout.ZoneOf(position.X, position.Z);
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                var zone = new ZoneCoordinate(home.X + dx, home.Y + dz);
                if (!zone.IsInsideGrid) continue;

                var (ox, oz) = WorldLayout.ZoneOrigin(zone);
                bool outside = position.X < ox - Reach || position.X > ox + WorldLayout.ZoneSize + Reach
                    || position.Z < oz - Reach || position.Z > oz + WorldLayout.ZoneSize + Reach;
                if (outside) continue;

                yield return zone;
            }
        }
    }
}

/// <summary>
/// A point-in-time snapshot of <see cref="NavSystem.Runtime"/> (buildings, player foliage towns and mod shapes) taken before replacing it for an
/// incoming load, so a failed load can restore the running world's navmesh state.
/// </summary>
public sealed record NavRuntimeSnapshot(
    IReadOnlyList<BuildingPlacement> Buildings,
    IReadOnlyList<FoliageTown> FoliageTowns,
    IReadOnlyList<NavRuntimeShape> Shapes);
