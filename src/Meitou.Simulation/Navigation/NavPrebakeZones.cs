using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The zones a server's navmesh pre-bake covers (<see cref="NavPrebakeSet"/>): the land of the world and the towns' surroundings. <b>Engine</b>
/// choice: a zone is walkable when any heightmap sample of it is at or above the water surface.
/// </summary>
public static class NavPrebakeZones
{
    /// <summary>
    /// The zones in which any heightmap sample of <paramref name="map"/> is at or above the water surface (<see cref="WorldWater.Height"/>).
    /// </summary>
    public static HashSet<ZoneCoordinate> LandZones(TerrainHeightmap map)
    {
        var land = new HashSet<ZoneCoordinate>();
        var landFromRaw = LandFromRaw();
        map.ForEachRow((row, samples) =>
        {
            int zoneRow = ZoneOfSample(row);
            for (int column = 0; column < samples.Length; column++)
            {
                if (samples[column] >= landFromRaw) land.Add(new ZoneCoordinate(ZoneOfSample(column), zoneRow));
            }
        });

        return land;
    }

    /// <summary>
    /// The zones of <paramref name="set"/>: the land zones within <paramref name="townRadius"/> zones of a town's zone (the town's own zones kept
    /// whatever their ground), then, for <see cref="NavPrebakeSet.All"/>, every other land zone; each group in grid order.
    /// </summary>
    public static List<ZoneCoordinate> Select(
        NavPrebakeSet set, IReadOnlySet<ZoneCoordinate> land, IEnumerable<ZoneCoordinate> townZones, int townRadius)
    {
        if (set == NavPrebakeSet.None) return [];

        var near = NearTowns(land, townZones, Math.Max(0, townRadius));
        var zones = InGridOrder(near);
        if (set == NavPrebakeSet.All) zones.AddRange(InGridOrder(land.Where(z => !near.Contains(z))));

        return zones;
    }

    /// <summary>
    /// The town zones with the land zones within <paramref name="radius"/> of any of them.
    /// </summary>
    static HashSet<ZoneCoordinate> NearTowns(IReadOnlySet<ZoneCoordinate> land, IEnumerable<ZoneCoordinate> townZones, int radius)
    {
        var near = new HashSet<ZoneCoordinate>();
        foreach (var town in townZones)
        {
            if (!town.IsInsideGrid) continue;

            near.Add(town);
            for (int dz = -radius; dz <= radius; dz++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    var zone = new ZoneCoordinate(town.X + dx, town.Y + dz);
                    if (land.Contains(zone)) near.Add(zone);
                }
            }
        }

        return near;
    }

    /// <summary>
    /// <paramref name="zones"/> by row, then column.
    /// </summary>
    static List<ZoneCoordinate> InGridOrder(IEnumerable<ZoneCoordinate> zones) => [.. zones.OrderBy(z => z.Y).ThenBy(z => z.X)];

    /// <summary>
    /// The raw heightmap value of the water surface: a sample at or above it is land.
    /// </summary>
    static ushort LandFromRaw() => WorldLayout.HeightToRaw(WorldWater.Height);

    /// <summary>
    /// The zone column or row of a heightmap column or row (the last sample, on the world's far edge, belongs to the last zone).
    /// </summary>
    static int ZoneOfSample(int sample) => Math.Min(sample / WorldLayout.SamplesPerZone, WorldLayout.ZoneCount - 1);
}
