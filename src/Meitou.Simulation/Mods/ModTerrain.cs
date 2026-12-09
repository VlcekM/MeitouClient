using Meitou.Content;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ground;

namespace Meitou.Modding;

/// <summary>
/// A code mod's terrain patches (docs/modding.md "Terrain patches", docs/game/terrain-patches.md; Meitou's): <c>ModContext.Terrain</c>. A
/// <see cref="TerrainPatch"/> stands in for the ground's heightmap samples under its rectangle: the simulation's ground, the navmesh, the drawn terrain
/// and the placed foliage follow it, and the save keeps it. <see cref="Set"/> and <see cref="Remove"/> queue commands for the running world, which
/// apply them at its next tick (or while it is paused, before the next frame); the reads see what is in force now. Host thread (the mod's frame).
/// </summary>
public sealed class ModTerrain
{
    /// <summary>
    /// The most samples a patch spans on a side.
    /// </summary>
    public const int MaxSide = TerrainPatch.MaxSide;

    /// <summary>
    /// The most patches a world holds (of every mod together); a patch past it is not set.
    /// </summary>
    public const int MaxPatches = WorldTerrain.MaxPatches;

    /// <summary>
    /// The host's heightmap handles of every mod.
    /// </summary>
    readonly ModTerrainHost _host;

    /// <summary>
    /// The running world, or null before the first.
    /// </summary>
    readonly Func<World?> _world;

    /// <summary>
    /// The mod's id and a slash, which prefix its patches' ids.
    /// </summary>
    readonly string _prefix;

    /// <summary>
    /// The facade of mod <paramref name="owner"/> over <paramref name="host"/> and the running world <paramref name="world"/>.
    /// </summary>
    internal ModTerrain(ModTerrainHost host, Func<World?> world, string owner) => (_host, _world, _prefix) = (host, world, owner + "/");

    #region Patches

    /// <summary>
    /// Queues <paramref name="patch"/> for the running world under its id (prefixed with the mod's id): in place of the mod's patch of that id, else
    /// over every patch in force. False before the first world.
    /// </summary>
    public bool Set(TerrainPatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (_world() is not { } world) return false;

        world.Commands.Enqueue(new SetTerrainPatch(patch.WithId(_prefix + patch.Id)) { Tick = world.Tick });
        return true;
    }

    /// <summary>
    /// Queues the removal of the mod's patch <paramref name="id"/> from the running world: the ground under it shows again, where a later patch does
    /// not cover it. False before the first world.
    /// </summary>
    public bool Remove(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (_world() is not { } world) return false;

        world.Commands.Enqueue(new RemoveTerrainPatch(_prefix + id) { Tick = world.Tick });
        return true;
    }

    /// <summary>
    /// The ids of the mod's patches in force in the running world (without the mod's prefix), oldest first; none before the first world. A loaded
    /// save brings its patches back, so a mod reads these rather than keeping its own list.
    /// </summary>
    public IReadOnlyList<string> Ids =>
        [.. (_world()?.Terrain.Patches.All ?? []).Where(p => p.Id.StartsWith(_prefix, StringComparison.Ordinal)).Select(p => p.Id[_prefix.Length..])];

    /// <summary>
    /// The mod's patch <paramref name="id"/> in force in the running world (under that id, without the prefix), or null.
    /// </summary>
    public TerrainPatch? Find(string id) => _world()?.Terrain.Patches.Find(_prefix + id)?.WithId(id);

    #endregion

    #region Reading the ground

    /// <summary>
    /// The raw samples of <paramref name="columns"/> × <paramref name="rows"/> heightmap points from (<paramref name="column0"/>,
    /// <paramref name="row0"/>), row-major, with every patch in force: the ground a new patch is shaped from. Points past the edge take the edge's.
    /// </summary>
    public ushort[] ReadSamples(int column0, int row0, int columns, int rows) => Read(_host.Patched, column0, row0, columns, rows);

    /// <summary>
    /// <see cref="ReadSamples"/> as the world was made, without any patch.
    /// </summary>
    public ushort[] ReadBaseSamples(int column0, int row0, int columns, int rows) => Read(_host.Base, column0, row0, columns, rows);

    /// <summary>
    /// The ground's height at world (<paramref name="x"/>, <paramref name="z"/>) with every patch in force (bilinear between the samples).
    /// </summary>
    public float HeightAt(float x, float z) => _host.Patched.HeightAt(x, z);

    /// <summary>
    /// <see cref="HeightAt"/> as the world was made, without any patch.
    /// </summary>
    public float BaseHeightAt(float x, float z) => _host.Base.HeightAt(x, z);

    /// <summary>
    /// The window's samples, checked for size.
    /// </summary>
    static ushort[] Read(TerrainHeightmap map, int column0, int row0, int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(columns, MaxSide);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, MaxSide);
        return map.ReadWindow(column0, row0, columns, rows).Raw;
    }

    #endregion
}

/// <summary>
/// The host's side of <see cref="ModTerrain"/>: the heightmap handles the mods read the ground through, opened on the first read and kept for the
/// process. Thread-safe.
/// </summary>
sealed class ModTerrainHost
{
    /// <summary>
    /// Serialises opening the heightmap handles on first read.
    /// </summary>
    readonly object _gate = new();

    /// <summary>
    /// The install the heightmap is read from (set by the game host when a world starts).
    /// </summary>
    internal GameInstall? Install { get; set; }

    /// <summary>
    /// The heightmap with the game's patches, once opened.
    /// </summary>
    volatile TerrainHeightmap? _patched;

    /// <summary>
    /// The heightmap as the world was made, once opened.
    /// </summary>
    volatile TerrainHeightmap? _base;

    /// <summary>
    /// The heightmap with the game's patches (<see cref="TerrainEditLayer.Shared"/>).
    /// </summary>
    internal TerrainHeightmap Patched
    {
        get
        {
            if (_patched is { } map) return map;

            lock (_gate) return _patched ??= TerrainHeightmap.Open(PathOf(), TerrainEditLayer.Shared);
        }
    }

    /// <summary>
    /// The heightmap as the world was made.
    /// </summary>
    internal TerrainHeightmap Base
    {
        get
        {
            if (_base is { } map) return map;

            lock (_gate) return _base ??= TerrainHeightmap.OpenBase(PathOf());
        }
    }

    /// <summary>
    /// The heightmap file the game reads; throws before the host is known.
    /// </summary>
    string PathOf() => TerrainHeightmap.PathOf(Install ?? throw new InvalidOperationException("The terrain is read once the game runs."));
}
