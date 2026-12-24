using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;

namespace Meitou.Simulation.Ground;

/// <summary>
/// Puts <see cref="Patch"/> in force over its map (docs/game/map-patches.md): in place of the map's patch of its id, else over every other. Applied
/// as <see cref="SetTerrainPatch"/> is.
/// </summary>
public sealed record SetMapPatch(MapPatch Patch) : SimCommand;

/// <summary>
/// Takes <see cref="Kind"/>'s map patch <see cref="Id"/> out of force (docs/game/map-patches.md): what lies under it shows again. Applied as
/// <see cref="SetTerrainPatch"/> is.
/// </summary>
public sealed record RemoveMapPatch(MapKind Kind, string Id) : SimCommand;

/// <summary>
/// Sets the virtual zone origin offset (whole zones, default 0, 0) carried on <see cref="GroundMaps"/> so procedural foliage seeds and world-space
/// shader noise stay continuous across toroidal wraps. Optional <see cref="CameraShiftX"/> and <see cref="CameraShiftZ"/> shift the local or remote
/// camera atomically on the same frame the wrap snapshot publishes. Applied as <see cref="SetTerrainPatch"/> is.
/// </summary>
public sealed record SetMapOrigin(int ZoneX, int ZoneZ, float CameraShiftX = 0f, float CameraShiftZ = 0f) : SimCommand;

/// <summary>
/// The world's map patches (docs/game/map-patches.md; Meitou's): ground paint, biomes and areas that stand in for the world's maps, set by
/// <see cref="SetMapPatch"/> and <see cref="RemoveMapPatch"/> in the serial inputs, hashed, and kept with the save (<see cref="SaveMapPatches"/>).
/// The world in play publishes them to the layer the maps' readers follow (<see cref="PublishTo"/>, <see cref="TerrainEditLayer.Maps"/>).
/// </summary>
public sealed class WorldMaps
{
    /// <summary>
    /// The most patches a world holds over each map; a patch past it is not set.
    /// </summary>
    public const int MaxPatches = SaveMapPatches.MaxPatches;

    /// <summary>
    /// The patches in force over every map.
    /// </summary>
    public GroundMaps Patches
    {
        get;
        private set
        {
            field = value;
            Revision++;
        }
    } = GroundMaps.Empty;

    /// <summary>
    /// How often <see cref="Patches"/> was replaced (a patch set or removed, an origin or camera shift applied, a save loaded): the snapshot's
    /// revision of the patches.
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// Monotonic counter incremented whenever <see cref="SetMapOrigin"/> includes a nonzero camera shift.
    /// </summary>
    public long OriginShiftSeq { get; private set; }

    /// <summary>
    /// Cumulative camera offset applied by <see cref="SetMapOrigin"/> commands (reset on load).
    /// </summary>
    public (double X, double Z) OriginCameraOffset { get; private set; }

    /// <summary>
    /// The layer the patches are published to, or null while the world is not the one in play.
    /// </summary>
    public TerrainEditLayer? Layer { get; private set; }

    /// <summary>
    /// The BIOME_GROUP map the area patches paint (the population's, <see cref="BiomeMap.Use"/>); null: none. Set when the world is made.
    /// </summary>
    public BiomeMap? Biomes { get; internal set; }

    /// <summary>
    /// Whether any patch is in force.
    /// </summary>
    public bool Any => !Patches.IsEmpty;

    /// <summary>
    /// Publishes the patches to <paramref name="layer"/> now and on every change (the world in play's, <see cref="TerrainEditLayer.Shared"/>); null
    /// stops publishing.
    /// </summary>
    public void PublishTo(TerrainEditLayer? layer)
    {
        Layer = layer;
        layer?.PublishMaps(Patches);
    }

    /// <summary>
    /// Applies the map commands among <paramref name="commands"/>, in order, and publishes the patches when they changed; then puts this world's area
    /// patches in force over <see cref="Biomes"/> (one reference check while they are, so a world that ticks after another has its own). Serial
    /// phases only, at the start of the tick.
    /// </summary>
    internal void Take(IReadOnlyList<SimCommand> commands)
    {
        var maps = Patches;
        bool cameraShifted = false;
        foreach (var command in commands)
        {
            if (command is SetMapPatch set) maps = Set(maps, set.Patch);
            else if (command is RemoveMapPatch remove) maps = Remove(maps, remove.Kind, remove.Id);
            else if (command is SetMapOrigin origin)
            {
                maps = maps.WithOrigin(origin.ZoneX, origin.ZoneZ);
                if (float.IsFinite(origin.CameraShiftX) && float.IsFinite(origin.CameraShiftZ)
                    && (origin.CameraShiftX != 0f || origin.CameraShiftZ != 0f))
                {
                    OriginShiftSeq++;
                    OriginCameraOffset = (OriginCameraOffset.X + origin.CameraShiftX, OriginCameraOffset.Z + origin.CameraShiftZ);
                    cameraShifted = true;
                }
            }
        }

        if (!ReferenceEquals(maps, Patches))
        {
            Patches = maps;
            Layer?.PublishMaps(maps);
        }
        else if (cameraShifted)
        {
            Revision++;
        }

        Biomes?.Use(Patches.Area);
    }

    /// <summary>
    /// <paramref name="maps"/> with <paramref name="patch"/>, unless its map is full and it replaces none.
    /// </summary>
    static GroundMaps Set(GroundMaps maps, MapPatch patch)
    {
        var set = maps[patch.Kind];
        if (set.Count >= MaxPatches && set.Find(patch.Id) is null) return maps;

        return maps.With(set.With(patch));
    }

    /// <summary>
    /// <paramref name="maps"/> without <paramref name="kind"/>'s patch <paramref name="id"/> (<paramref name="maps"/> itself when it has none).
    /// </summary>
    static GroundMaps Remove(GroundMaps maps, MapKind kind, string id)
    {
        var set = maps[kind];
        var without = set.Without(id);
        return ReferenceEquals(without, set) ? maps : maps.With(without);
    }

    /// <summary>
    /// Adds the patches to the state hash: each map's count and contents in order, plus clear patches and nonzero origin only when used so unmodded
    /// hashes stay unchanged.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        foreach (var kind in (MapKind[])[MapKind.Paint, MapKind.Biome, MapKind.Area])
        {
            hasher.Add(Patches[kind].Count);
            hasher.Add(Patches[kind].Hash);
        }

        if (!Patches.Clear.IsEmpty)
        {
            hasher.Add(Patches.Clear.Count);
            hasher.Add(Patches.Clear.Hash);
        }

        if (Patches.HasOrigin)
        {
            hasher.Add(Patches.OriginZoneX);
            hasher.Add(Patches.OriginZoneZ);
        }
    }

    /// <summary>
    /// The save's map patch file (<see cref="SaveMapPatches"/>); null when no patch is in force.
    /// </summary>
    public byte[]? Write() => SaveMapPatches.Write(Patches);

    /// <summary>
    /// Puts in force the patches of a save's <paramref name="file"/> (none when null) and publishes them; false, leaving none, when it cannot be read.
    /// </summary>
    public bool Load(byte[]? file)
    {
        var read = SaveMapPatches.Read(file);
        OriginShiftSeq = 0;
        OriginCameraOffset = (0, 0);
        Patches = read ?? GroundMaps.Empty;
        Layer?.PublishMaps(Patches);
        Biomes?.Use(Patches.Area);
        return read is not null;
    }
}
