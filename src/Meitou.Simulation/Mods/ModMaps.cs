using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ground;

namespace Meitou.Modding;

/// <summary>
/// A code mod's map patches (docs/modding.md "Map patches", docs/game/map-patches.md; Meitou's): <c>ModContext.Maps</c>. A
/// <see cref="MapPatch"/> stands in for a world map's samples under its rectangle: the ground paint, the biomes or the areas. <see cref="Set"/> and
/// <see cref="Remove"/> queue commands for the running world, which apply them at its next tick (or while it is paused, before the next frame); the
/// reads see what is in force now. Host thread (the mod's frame).
/// </summary>
public sealed class ModMaps
{
    /// <summary>
    /// The most patches a world holds over each map (of every mod together); a patch past it is not set.
    /// </summary>
    public const int MaxPatches = WorldMaps.MaxPatches;

    /// <summary>
    /// The running world, or null before the first.
    /// </summary>
    readonly Func<World?> _world;

    /// <summary>
    /// The mod's id and a slash, which prefix its patches' ids.
    /// </summary>
    readonly string _prefix;

    /// <summary>
    /// The facade of mod <paramref name="owner"/> over the running world <paramref name="world"/>.
    /// </summary>
    internal ModMaps(Func<World?> world, string owner) => (_world, _prefix) = (world, owner + "/");

    /// <summary>
    /// Queues <paramref name="patch"/> for the running world under its id (prefixed with the mod's id): in place of the mod's patch of that id over the
    /// same map, else over every patch in force there. False before the first world.
    /// </summary>
    public bool Set(MapPatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (_world() is not { } world) return false;

        world.Commands.Enqueue(new SetMapPatch(patch.WithId(_prefix + patch.Id)) { Tick = world.Tick });
        return true;
    }

    /// <summary>
    /// Queues the removal of the mod's patch <paramref name="id"/> over <paramref name="kind"/>'s map from the running world: what lies under it shows
    /// again, where a later patch does not cover it. False before the first world.
    /// </summary>
    public bool Remove(MapKind kind, string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (_world() is not { } world) return false;

        world.Commands.Enqueue(new RemoveMapPatch(kind, _prefix + id) { Tick = world.Tick });
        return true;
    }

    /// <summary>
    /// The ids of the mod's patches over <paramref name="kind"/>'s map in force in the running world (without the mod's prefix), oldest first; none
    /// before the first world. A loaded save brings its patches back, so a mod reads these rather than keeping its own list.
    /// </summary>
    public IReadOnlyList<string> Ids(MapKind kind) =>
        [.. Patches(kind).Where(p => p.Id.StartsWith(_prefix, StringComparison.Ordinal)).Select(p => p.Id[_prefix.Length..])];

    /// <summary>
    /// The mod's patch <paramref name="id"/> over <paramref name="kind"/>'s map in force in the running world (under that id, without the prefix), or
    /// null.
    /// </summary>
    public MapPatch? Find(MapKind kind, string id) => _world()?.Maps.Patches[kind].Find(_prefix + id)?.WithId(id);

    /// <summary>
    /// Queues the virtual zone origin offset (<paramref name="zoneX"/>, <paramref name="zoneZ"/>) for the running world, applied at its next tick
    /// (or while paused, before the next frame). False before the first world.
    /// </summary>
    public bool SetOrigin(int zoneX, int zoneZ) => SetOrigin(zoneX, zoneZ, 0f, 0f);

    /// <summary>
    /// Queues the virtual zone origin offset (<paramref name="zoneX"/>, <paramref name="zoneZ"/>) and an optional same-frame camera shift
    /// (<paramref name="cameraShiftX"/>, <paramref name="cameraShiftZ"/>) in world units. False before the first world.
    /// </summary>
    public bool SetOrigin(int zoneX, int zoneZ, float cameraShiftX, float cameraShiftZ)
    {
        if (!float.IsFinite(cameraShiftX) || !float.IsFinite(cameraShiftZ))
            throw new ArgumentOutOfRangeException(nameof(cameraShiftX), "Camera shift must be finite.");
        if (_world() is not { } world) return false;

        world.Commands.Enqueue(new SetMapOrigin(zoneX, zoneZ, cameraShiftX, cameraShiftZ) { Tick = world.Tick });
        return true;
    }

    /// <summary>
    /// The virtual zone origin offset in force in the running world; (0, 0) before the first world.
    /// </summary>
    public (int ZoneX, int ZoneZ) Origin => _world()?.Maps.Patches is { } m ? (m.OriginZoneX, m.OriginZoneZ) : (0, 0);

    /// <summary>
    /// The patches over <paramref name="kind"/>'s map in force in the running world; none before the first.
    /// </summary>
    IReadOnlyList<MapPatch> Patches(MapKind kind) => _world()?.Maps.Patches[kind].All ?? [];
}
