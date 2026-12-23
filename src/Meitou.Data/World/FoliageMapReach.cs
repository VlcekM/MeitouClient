namespace Meitou.Data.World;

/// <summary>
/// Which zones' foliage the map patches reach (docs/game/map-patches.md "Followers"): a zone's placement reads the ground paint over its overlay
/// window (the zone, one pixel past it and <see cref="FoliageOverlay.Margin"/> round it) and the biomes of its blend cells and of the cells of the
/// biome pixels round it (<see cref="BiomeCells"/>). Every cache of placed
/// foliage (the renderer's zones, the navmesh's obstacles, the resource rocks, the layout cache) asks here, so all of them drop and key the same zones.
/// </summary>
public static class FoliageMapReach
{
    /// <summary>
    /// Ground paint pixels a zone side spans.
    /// </summary>
    const int PaintPerZone = FoliageOverlay.ZonePixels;

    /// <summary>
    /// Ground paint pixels a zone's overlay window reaches past the zone on its low sides.
    /// </summary>
    const int PaintLow = FoliageOverlay.Margin;

    /// <summary>
    /// Ground paint pixels a zone's overlay window reaches past the zone on its high sides.
    /// </summary>
    const int PaintHigh = FoliageOverlay.Margin + 1;

    /// <summary>
    /// Biome pixels a zone side spans.
    /// </summary>
    const int BiomePerZone = 1024 / WorldLayout.ZoneCount;

    /// <summary>
    /// Biome pixels a blend cell side spans (2 × 2 zones in the base game's <c>blendinfo.dat</c>): a biome patch can change a whole cell's slots.
    /// </summary>
    const int BiomePerCell = 2 * BiomePerZone;

    /// <summary>
    /// Whether a paint or biome patch of <paramref name="maps"/> reaches <paramref name="zone"/>'s placement (then its layout is neither read from nor
    /// saved to the layout cache, whose key knows only the map files).
    /// </summary>
    public static bool Reaches(GroundMaps maps, ZoneCoordinate zone)
    {
        if (maps.HasOrigin) return true;
        if (maps.Paint.IsEmpty && maps.Biome.IsEmpty) return false;

        var (p0, q0, p1, q1) = PaintWindow(zone);
        var (b0, c0, b1, c1) = BiomeCells(zone);
        return maps.Paint.Touches(p0, q0, p1, q1) || maps.Biome.Touches(b0, c0, b1, c1);
    }

    /// <summary>
    /// A hash of the paint and biome patches that reach <paramref name="zone"/>, for a cache key of what is placed there; 0 when none does, so the key
    /// stays as without patches.
    /// </summary>
    public static ulong Stamp(GroundMaps maps, ZoneCoordinate zone)
    {
        if (maps.Paint.IsEmpty && maps.Biome.IsEmpty && !maps.HasOrigin) return 0;

        var (p0, q0, p1, q1) = PaintWindow(zone);
        var (b0, c0, b1, c1) = BiomeCells(zone);
        ulong paint = maps.Paint.Stamp(p0, q0, p1, q1), biome = maps.Biome.Stamp(b0, c0, b1, c1);
        if (paint == 0 && biome == 0 && !maps.HasOrigin) return 0;

        ulong h = ((14695981039346656037 ^ paint) * 1099511628211 ^ biome) * 1099511628211;
        if (maps.HasOrigin)
            h = ((h ^ (ulong)(uint)maps.OriginZoneX) * 1099511628211 ^ (ulong)(uint)maps.OriginZoneZ) * 1099511628211;
        return h;
    }

    /// <summary>
    /// The zones whose placement <paramref name="maps"/> may read differently from <paramref name="previous"/>.
    /// </summary>
    public static IReadOnlyCollection<ZoneCoordinate> ChangedSince(GroundMaps maps, GroundMaps previous)
    {
        bool originChanged = maps.OriginZoneX != previous.OriginZoneX || maps.OriginZoneZ != previous.OriginZoneZ;
        if (!originChanged && ReferenceEquals(maps.Paint, previous.Paint) && ReferenceEquals(maps.Biome, previous.Biome)) return [];

        var zones = new HashSet<ZoneCoordinate>();
        if (originChanged)
        {
            for (int x = 0; x < WorldLayout.ZoneCount; x++)
                for (int z = 0; z < WorldLayout.ZoneCount; z++) zones.Add(new ZoneCoordinate(x, z));
            return zones;
        }
        foreach (var r in maps.Paint.ChangedSince(previous.Paint))
            AddZones(zones, r.Column0 - PaintHigh, r.Row0 - PaintHigh, r.Column1 + PaintLow, r.Row1 + PaintLow, PaintPerZone);

        foreach (var r in maps.Biome.ChangedSince(previous.Biome))
            AddZones(zones, Down(r.Column0) - 1, Down(r.Row0) - 1, Up(r.Column1) + 1, Up(r.Row1) + 1, BiomePerZone);

        return zones;
    }

    /// <summary>
    /// The ground paint pixels (ends excluded) <paramref name="zone"/>'s overlay window reads.
    /// </summary>
    static (int Column0, int Row0, int Column1, int Row1) PaintWindow(ZoneCoordinate zone)
    {
        int x0 = zone.X * PaintPerZone, z0 = zone.Y * PaintPerZone;
        return (x0 - PaintLow, z0 - PaintLow, x0 + PaintPerZone + PaintHigh, z0 + PaintPerZone + PaintHigh);
    }

    /// <summary>
    /// The biome pixels (ends excluded) of the blend cells <paramref name="zone"/>'s biomes read: those it lies in (their slots) and those of the
    /// pixels round it (its slot-mask leaves read their 3 × 3 pixels across cell borders, and a pixel's weights depend on its cell's slots).
    /// </summary>
    static (int Column0, int Row0, int Column1, int Row1) BiomeCells(ZoneCoordinate zone) =>
        (Down(zone.X * BiomePerZone - 1), Down(zone.Y * BiomePerZone - 1), Up((zone.X + 1) * BiomePerZone + 1), Up((zone.Y + 1) * BiomePerZone + 1));

    /// <summary>
    /// Whether a biome patch of <paramref name="maps"/> reaches <paramref name="zone"/>'s biomes (then they are read from the patched land,
    /// <see cref="BiomeLand"/>).
    /// </summary>
    public static bool ReachesBiomes(GroundMaps maps, ZoneCoordinate zone)
    {
        if (maps.Biome.IsEmpty) return false;

        var (b0, c0, b1, c1) = BiomeCells(zone);
        return maps.Biome.Touches(b0, c0, b1, c1);
    }

    /// <summary>
    /// <paramref name="pixel"/> rounded down to a blend cell's first.
    /// </summary>
    static int Down(int pixel) => pixel / BiomePerCell * BiomePerCell;

    /// <summary>
    /// <paramref name="pixel"/> (an end, excluded) rounded up to a blend cell's end.
    /// </summary>
    static int Up(int pixel) => (pixel + BiomePerCell - 1) / BiomePerCell * BiomePerCell;

    /// <summary>
    /// Adds the grid zones whose pixels (<paramref name="perZone"/> a side) overlap columns <paramref name="column0"/>..<paramref name="column1"/> and
    /// rows <paramref name="row0"/>..<paramref name="row1"/> (ends excluded).
    /// </summary>
    static void AddZones(HashSet<ZoneCoordinate> zones, int column0, int row0, int column1, int row1, int perZone)
    {
        int x0 = Math.Max(0, Floor(column0, perZone)), z0 = Math.Max(0, Floor(row0, perZone));
        int x1 = Math.Min(WorldLayout.ZoneCount - 1, Floor(column1 - 1, perZone));
        int z1 = Math.Min(WorldLayout.ZoneCount - 1, Floor(row1 - 1, perZone));
        for (int x = x0; x <= x1; x++)
        {
            for (int z = z0; z <= z1; z++) zones.Add(new ZoneCoordinate(x, z));
        }
    }

    /// <summary>
    /// <paramref name="value"/> / <paramref name="divisor"/> rounded down (towards −∞).
    /// </summary>
    static int Floor(int value, int divisor) => (int)Math.Floor((double)value / divisor);
}
