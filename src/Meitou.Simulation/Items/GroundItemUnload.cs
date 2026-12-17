using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Items;

/// <summary>
/// Loose items going with their zone, as the original's zone unload destroys them (docs/game/carry-loot.md "Ground items and zone unload"): an item
/// placed while its zone was loaded is weighed once (<see cref="Keeps"/>), and one not kept is taken off the ground once its zone is no longer
/// requested. An item whose zone was never loaded since the load (a save's far zones) stays until then.
/// </summary>
sealed class GroundItemUnload
{
    /// <summary>
    /// The items weighed while their zone was loaded, by id: whether each is kept when its zone unloads.
    /// </summary>
    readonly Dictionary<int, bool> _placed = [];
    /// <summary>
    /// The ids lying now, for <see cref="Forget"/> (reused).
    /// </summary>
    readonly HashSet<int> _lying = [];
    /// <summary>
    /// The weighed ids no longer lying, for <see cref="Forget"/> (reused).
    /// </summary>
    readonly List<int> _gone = [];
    /// <summary>
    /// The ground items' <see cref="GroundItems.ContentsRevision"/> the last step saw.
    /// </summary>
    long _seenContents = -1;
    /// <summary>
    /// The loaded zones seen by the last <see cref="Weigh"/> pass.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _seenLoaded = [];
    /// <summary>
    /// The requested zones seen by the last unload pass.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _seenRequested = [];

    /// <summary>
    /// Weighs the items lying in loaded zones not weighed yet, then takes off the ground each weighed item not kept whose zone is not in
    /// <paramref name="requested"/> (the zones asked for, loaded or loading). Nothing before the population's first look.
    /// </summary>
    public void Step(World world, PopulationData data, IReadOnlyCollection<ZoneCoordinate> requested)
    {
        if (world.ActiveZones is not { } loaded) return;

        var items = world.GroundItems;
        bool contentsChanged = _seenContents != items.ContentsRevision;
        bool loadedChanged = !SameZones(_seenLoaded, loaded);
        bool requestedChanged = !SameZones(_seenRequested, requested);
        if (!contentsChanged && !loadedChanged && !requestedChanged) return;

        if (contentsChanged) Forget(items);
        if (contentsChanged || loadedChanged)
        {
            Weigh(world, data, loaded);
            CopyZones(_seenLoaded, loaded);
        }

        if (contentsChanged || loadedChanged || requestedChanged)
        {
            var reqSet = requested as IReadOnlySet<ZoneCoordinate>;
            items.RemoveAll(g => Goes(g, reqSet, requested));
            CopyZones(_seenRequested, requested);
        }

        _seenContents = items.ContentsRevision;
    }

    /// <summary>
    /// Whether <paramref name="seen"/> holds the same zones as <paramref name="current"/>.
    /// </summary>
    static bool SameZones(HashSet<ZoneCoordinate> seen, IReadOnlyCollection<ZoneCoordinate> current)
    {
        if (seen.Count != current.Count) return false;

        foreach (var z in current)
            if (!seen.Contains(z)) return false;

        return true;
    }

    /// <summary>
    /// Replaces <paramref name="into"/> with <paramref name="from"/>.
    /// </summary>
    static void CopyZones(HashSet<ZoneCoordinate> into, IReadOnlyCollection<ZoneCoordinate> from)
    {
        into.Clear();
        foreach (var z in from) into.Add(z);
    }

    /// <summary>
    /// Drops the weighings of items no longer on the ground.
    /// </summary>
    void Forget(GroundItems items)
    {
        _lying.Clear();
        var all = items.All;
        for (int i = 0; i < all.Count; i++) _lying.Add(all[i].Id);
        _gone.Clear();
        foreach (int id in _placed.Keys)
        {
            if (!_lying.Contains(id)) _gone.Add(id);
        }

        for (int i = 0; i < _gone.Count; i++) _placed.Remove(_gone[i]);
    }

    /// <summary>
    /// Weighs every item lying in a loaded zone that has no weighing yet.
    /// </summary>
    void Weigh(World world, PopulationData data, IReadOnlyCollection<ZoneCoordinate> loaded)
    {
        var loadedSet = loaded as IReadOnlySet<ZoneCoordinate>;
        foreach (var g in world.GroundItems.All)
        {
            if (_placed.ContainsKey(g.Id) || ZoneOf(g) is not { } zone) continue;
            if (loadedSet is not null ? loadedSet.Contains(zone) : loaded.Contains(zone)) _placed[g.Id] = Keeps(world, data, g);
        }
    }

    /// <summary>
    /// Whether a weighed item not kept lies outside the requested zones.
    /// </summary>
    bool Goes(GroundItem g, IReadOnlySet<ZoneCoordinate>? reqSet, IReadOnlyCollection<ZoneCoordinate> requested) =>
        _placed.TryGetValue(g.Id, out bool kept) && !kept && ZoneOf(g) is { } zone
        && !(reqSet is not null ? reqSet.Contains(zone) : requested.Contains(zone));

    /// <summary>
    /// The zone an item lies in; null off the zone grid (never unloaded).
    /// </summary>
    static ZoneCoordinate? ZoneOf(GroundItem g) =>
        WorldLayout.ZoneOf(g.Position.X, g.Position.Z) is { X: >= 0 and < WorldLayout.ZoneCount, Y: >= 0 and < WorldLayout.ZoneCount } zone
            ? zone
            : null;

    /// <summary>
    /// Whether the zone unload keeps the item (<c>FUN_14075e5d0</c> at placement, <c>FUN_14036b850</c> at unload, <b>Verified</b>): a slot's (the
    /// original's slot holds its own item) or a camp's (the nest's or town's <c>persist</c> handle), one read with another object's <c>persist</c>
    /// handle; else by its record's <c>persistent</c>: 3 always, 1 inside a building, 2 in a town, any other value as read (<c>persistant</c>).
    /// </summary>
    static bool Keeps(World world, PopulationData data, GroundItem g)
    {
        if (g.Slot is not null || g.Camp is not null) return true;

        var saved = g.Item.Saved;
        if (saved is not null && !Hand.Read(saved, "persist").IsNull) return true;

        int persistent = data.Db.Find(g.Item.Record)?.Ints.GetValueOrDefault("persistent") ?? 0;
        return persistent switch
        {
            3 => true,
            1 => DestinationAccess.BuildingAt(world, g.Position) is not null,
            2 => InTown(world, data, g.Position),
            _ => saved?.Bools.GetValueOrDefault("persistant") == true,
        };
    }

    /// <summary>
    /// Whether a town (not a nest or nest marker; a player's too) holds the point within its radius (the position lookup <c>FUN_140928890</c>
    /// answering a <c>Town</c>).
    /// </summary>
    static bool InTown(World world, PopulationData data, Vector3 p)
    {
        var at = new Vector2(p.X, p.Z);
        foreach (var site in data.Sites)
        {
            if (site.Town.Type is TownType.Nest or TownType.NestMarker or TownType.Null) continue;
            if (Vector2.Distance(at, new Vector2(site.Position.X, site.Position.Z)) <= site.Town.Radius) return true;
        }

        return world.Buildings.Towns.Any(t => Vector2.Distance(at, new Vector2(t.Position.X, t.Position.Z)) <= t.Radius);
    }
}
