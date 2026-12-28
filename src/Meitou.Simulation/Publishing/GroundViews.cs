using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Publishing;

/// <summary>
/// The views of the ground and sky of a world as its publish shows them, each with a revision a replica's sender compares: the weather regions
/// (<see cref="WorldSnapshot.WeatherRegions"/>), the hazard zones (<see cref="WorldSnapshot.HazardZones"/>), the terrain and map patches
/// (<see cref="WorldSnapshot.TerrainPatches"/>, <see cref="WorldSnapshot.MapPatches"/>) and the mods' navmesh shapes
/// (<see cref="WorldSnapshot.NavShapes"/>). Each is the same list while its source did not change.
/// </summary>
internal sealed class GroundViews(World world)
{
    #region Weather

    /// <summary>
    /// The weather regions as last published.
    /// </summary>
    IReadOnlyList<WeatherRegionSnapshot> _regions = [];

    /// <summary>
    /// The game minute the regions were last asked at (-1: never): the schedule moves by the minute.
    /// </summary>
    long _regionsMinute = -1;

    /// <summary>
    /// How often the regions changed (<see cref="WorldSnapshot.WeatherRegionsRevision"/>).
    /// </summary>
    public long WeatherRegionsRevision { get; private set; }

    /// <summary>
    /// The hazard zones as last published.
    /// </summary>
    WeatherAffectZone[] _zones = [];

    /// <summary>
    /// How often the zones changed (<see cref="WorldSnapshot.HazardZonesRevision"/>).
    /// </summary>
    public long HazardZonesRevision { get; private set; }

    /// <summary>
    /// The weather regions of the world's weather now, asked once a game minute (a region's schedule moves by the minute); the list last published
    /// while they are the same.
    /// </summary>
    public IReadOnlyList<WeatherRegionSnapshot> WeatherRegions()
    {
        long minute = (long)Math.Floor(world.GameHours * 60);
        if (minute == _regionsMinute || world.Weather is not { } weather) return _regions;

        _regionsMinute = minute;
        var fresh = weather.Regions;
        if (_regions.SequenceEqual(fresh)) return _regions;

        WeatherRegionsRevision++;
        return _regions = [.. fresh];
    }

    /// <summary>
    /// The hazard zones of the world's weather now (a copy of the host's list, which it refills each frame); the array last published while they are
    /// the same.
    /// </summary>
    public IReadOnlyList<WeatherAffectZone> HazardZones()
    {
        var live = world.Weather?.Zones;
        int count = live?.Count ?? 0;
        if (count == 0 && _zones.Length == 0) return _zones;
        if (count == _zones.Length && SameZones(live!)) return _zones;

        HazardZonesRevision++;
        return _zones = live is null ? [] : [.. live];
    }

    /// <summary>
    /// Whether <paramref name="live"/> lists the zones <see cref="_zones"/> does (the same count).
    /// </summary>
    bool SameZones(IReadOnlyList<WeatherAffectZone> live)
    {
        for (int i = 0; i < _zones.Length; i++)
        {
            if (_zones[i] != live[i]) return false;
        }

        return true;
    }

    #endregion

    #region Terrain and maps

    /// <summary>
    /// The map patches of the revision <see cref="_mapsRevision"/>, all three kinds in one list.
    /// </summary>
    IReadOnlyList<MapPatch> _maps = [];

    /// <summary>
    /// The <see cref="Ground.WorldMaps.Revision"/> <see cref="_maps"/> was made at (-1: never).
    /// </summary>
    long _mapsRevision = -1;

    /// <summary>
    /// The terrain patches in force (<see cref="Ground.WorldTerrain.Patches"/>: the same list until a patch is set or removed).
    /// </summary>
    public IReadOnlyList<TerrainPatch> TerrainPatches => world.Terrain.Patches.All;

    /// <summary>
    /// How often the terrain patches changed (<see cref="WorldSnapshot.TerrainPatchesRevision"/>).
    /// </summary>
    public long TerrainPatchesRevision => world.Terrain.Revision;

    /// <summary>
    /// The map patches in force, paint then biome then area then clear, each in its own order; made again when the maps change.
    /// </summary>
    public IReadOnlyList<MapPatch> MapPatches()
    {
        if (_mapsRevision == world.Maps.Revision) return _maps;

        var maps = world.Maps.Patches;
        _mapsRevision = world.Maps.Revision;
        return _maps = [.. maps.Paint.All, .. maps.Biome.All, .. maps.Area.All, .. maps.Clear.All];
    }

    /// <summary>
    /// The virtual zone origin offset in force (<see cref="WorldSnapshot.MapOrigin"/>).
    /// </summary>
    public (int X, int Z) MapOrigin => (world.Maps.Patches.OriginZoneX, world.Maps.Patches.OriginZoneZ);

    /// <summary>
    /// Monotonic camera-shift counter (<see cref="WorldSnapshot.MapOriginShiftSeq"/>).
    /// </summary>
    public long MapOriginShiftSeq => world.Maps.OriginShiftSeq;

    /// <summary>
    /// Cumulative camera shift offset (<see cref="WorldSnapshot.MapOriginCameraOffset"/>).
    /// </summary>
    public (double X, double Z) MapOriginCameraOffset => world.Maps.OriginCameraOffset;

    /// <summary>
    /// How often the map patches changed (<see cref="WorldSnapshot.MapPatchesRevision"/>).
    /// </summary>
    public long MapPatchesRevision => world.Maps.Revision;

    /// <summary>
    /// The map feature zone overrides in force (<see cref="Ground.WorldMapFeatures.Edits"/>).
    /// </summary>
    public IReadOnlyList<MapFeatureZoneEdit> MapFeatureEdits => world.MapFeatures.Edits;

    /// <summary>
    /// How often the map feature zone overrides changed (<see cref="WorldSnapshot.MapFeatureEditsRevision"/>).
    /// </summary>
    public long MapFeatureEditsRevision => world.MapFeatures.Revision;

    /// <summary>
    /// The fog volume overrides in force (<see cref="Ground.WorldFogVolumes.Edits"/>); empty while unedited.
    /// </summary>
    public IReadOnlyList<FogFeature> FogVolumeEdits => world.FogVolumes.Edits ?? [];

    /// <summary>
    /// Whether <see cref="FogVolumeEdits"/> overrides the install's <c>fogfeatures.dat</c>.
    /// </summary>
    public bool FogVolumeEditsActive => world.FogVolumes.Any;

    /// <summary>
    /// How often the fog volume overrides changed (<see cref="WorldSnapshot.FogVolumeEditsRevision"/>).
    /// </summary>
    public long FogVolumeEditsRevision => world.FogVolumes.Revision;

    #endregion

    #region Navmesh shapes

    /// <summary>
    /// The mods' navmesh shapes now (none without a host's holder of them).
    /// </summary>
    public IReadOnlyList<NavRuntimeShape> NavShapes => world.NavShapes?.Shapes ?? [];

    /// <summary>
    /// How often the mods' shapes changed (<see cref="WorldSnapshot.NavShapesRevision"/>).
    /// </summary>
    public long NavShapesRevision => world.NavShapes?.Revision ?? 0;

    #endregion
}
