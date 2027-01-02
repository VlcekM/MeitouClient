using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Cut a continuous grade through each group of hillside lots. The street, its houses and its defensive wall share the same survey.
/// </summary>
sealed class HubTerraces
{
    /// <summary>
    /// A bench descends between two points on the original hillside. Its limits include the adjacent lots.
    /// </summary>
    readonly record struct Bench(Vector2 Min, Vector2 Max, Vector2 Start, float Height, Vector2 Direction, float Drop);

    /// <summary>
    /// Taper each earthwork back to the untouched slope outside the lots.
    /// </summary>
    const float Bank = 118;

    /// <summary>
    /// Benches in the order they meet the hill. Narrow descending roads can cut through a wider shoulder.
    /// </summary>
    readonly List<Bench> _benches = [];

    /// <summary>
    /// Landings at retained front steps on an earlier street plan.
    /// </summary>
    readonly List<(Vector2 At, float Level)> _steps = [];

    /// <summary>
    /// Approaches to retained houses where the street crosses the hill high above or below the old entrance.
    /// </summary>
    internal List<(Vector2 Step, Vector2 Lane, float Floor)> Ramps { get; } = [];

    /// <summary>
    /// All street coordinates use the Hub marker as their origin.
    /// </summary>
    readonly Vector2 _origin;

    /// <summary>
    /// The ungraded terrain including other authors' patches.
    /// </summary>
    readonly Func<float, float, float> _ground;

    /// <summary>
    /// Bounds of this tier's earthworks in world coordinates, including the banks.
    /// </summary>
    internal Vector2 Min { get; private set; } = new(float.MaxValue);

    /// <summary>
    /// Far corner of this tier's earthworks in world coordinates.
    /// </summary>
    internal Vector2 Max { get; private set; } = new(float.MinValue);

    /// <summary>
    /// Keep a bench's endpoints fixed as new streets branch off it. Measure the elevations on the installed map.
    /// </summary>
    internal HubTerraces(World world, TownSwaps swaps, Vector3 centre, int tier)
    {
        var terrain = BaseMap(world.Terrain.Patches);
        _ground = (x, z) => HubGround.Height(world, swaps, x, z, terrain);
        _origin = new(centre.X, centre.Z);

        if (tier >= 1) UpperRows();
        if (tier >= 2)
        {
            Ridge();
            East();
        }

        if (tier >= 3) Valley();

        // Leave the entire bank of the second arena outside the pass earthworks.
        if (tier >= 4) Stretch(-455, -2450, 15, -2165, new(-420, -2170), new(-20, -2460), new(178, -2490));
        if (tier == 5)
        {
            Stretch(-420, 3340, -126, 3850, new(-350, 3320), new(-350, 3680), new(-185, 3590));

            // Keep the Y-House and its neighbour on the same ramp as the western gate landing.
            Stretch(-3280, -2170, -2810, -1580, new(-2630, -1860), new(-3280, -1860), new(-3255, -2020));
        }
    }

    /// <summary>
    /// Terraces above the bar and on the upper road beyond the pass.
    /// </summary>
    void UpperRows()
    {
        Stretch(-354, 1560, 205, 1970, new(-40, 1880), new(1120, 1880));
        Stretch(1320, 984, 2520, 1330, new(1250, 1090), new(2510, 1120));
        Stretch(855, 933, 1200, 1100, new(800, 948), new(1220, 960), new(1170, 1080));
        Stretch(230, -1485, 510, -1100, new(470, -1400), new(470, -1150), new(330, -1190));
        Stretch(270, -1800, 665, -1600, new(520, -1810), new(520, -1640), new(505, -1490));
        Stretch(18, -1188, 305, -900, new(310, -1190), new(310, -950), new(320, -1000));
        Stretch(248, -1390, 368, -1110, new(458, -1410), new(458, -1080), new(320, -1240));
        Stretch(1010, -2070, 1910, -1650, new(990, -1870), new(1870, -1870));
        Stretch(-930, -1200, -666, -700, new(-830, -1150), new(-830, -724));
        Stretch(2130, -951, 2460, -628, new(2400, -950), new(2400, -620));
        Stretch(2150, -1870, 3530, -700, new(2180, -1600), new(2180, -700), new(3550, -810));
        Stretch(1670, -1940, 2440, -735, new(1750, -1150), new(2310, -1520), new(2150, -1580));
        Stretch(2230, -1715, 2600, -1185, new(2040, -1280), new(2580, -1280), new(2070, -1430));
        Stretch(-625, 1400, -206, 2115, new(-530, 1710), new(-40, 1880));
        Stretch(1930, 770, 2260, 917, new(2000, 720), new(2250, 720));
        Stretch(-2390, 914, -1890, 2020, new(-2100, 780), new(-2100, 1900));
        Stretch(2520, -700, 3960, 0, new(3550, -810), new(3550, 0));

        // The first two homes by the grain yard must start on its final grade, even when the street opens in stages.
        Stretch(-1880, 1710, -615, 3120, new(-1910, 2590), new(-690, 2590), new(-700, 3175));
    }

    /// <summary>
    /// The long residential streets descend along the grain of the ridge.
    /// </summary>
    void Ridge()
    {
        Stretch(727, 1850, 1350, 3530, new(1120, 1880), new(1130, 3460));

        // Leave the Bughouse stairs on the upper street, above the cut for the neighbouring watchtower.
        Stretch(1420, 1760, 1920, 2130, new(1700, 1890), new(1850, 2100));
        Stretch(1960, 1650, 2630, 3260, new(2130, 1810), new(2130, 2790), new(2200, 3170));
        Stretch(-380, 2050, 215, 3480, new(-50, 2254), new(-50, 3280));
        Stretch(222, 1940, 680, 3940, new(780, 1930), new(780, 3770), new(460, 3480));
        Stretch(1380, 2140, 1932, 3560, new(1780, 2020), new(1780, 3460), new(1610, 3260));

        Stretch(1415, 1550, 1760, 1890, new(1480, 1580), new(1480, 1840), new(1700, 1890));
        Stretch(1640, 2040, 1932, 2550, new(1800, 2100), new(1800, 2700), new(1740, 2400));
        Stretch(-1190, 2320, -918, 2700, new(-1140, 2340), new(-775, 2340), new(-942, 2630));
        Stretch(-2235, 2470, -1660, 2940, new(-1810, 2640), new(-1810, 2850), new(-1700, 3200));
        Stretch(-1852, 1270, -1465, 1960, new(-1530, 1410), new(-1530, 1690));
    }

    /// <summary>
    /// The eastern shoulder carries the road round the watchtower. Two lanes descend into the gully below the last houses.
    /// </summary>
    void East()
    {
        Stretch(2520, 0, 3960, 805, new(3550, 0), new(3550, 840));
        Stretch(2635, 455, 3450, 2180, new(2950, 380), new(2950, 1880));
        Stretch(3260, 615, 3730, 1065, new(3530, 740), new(3530, 935), new(3440, 820));
        Stretch(2650, 944, 3300, 1480, new(2480, 1100), new(2480, 1470), new(2820, 1010));
        Stretch(2590, 380, 2740, 1160, new(2950, 380), new(2950, 1100), new(2480, 1100));
        Stretch(3050, 430, 3170, 1140, new(2950, 380), new(2950, 1100), new(2480, 1100));
        Stretch(2720, 1560, 3450, 2170, new(2795, 1825), new(2795, 2170), new(2870, 2050));
        Stretch(2592, 1360, 2760, 2110, new(2570, 1450), new(2570, 1780), new(2795, 1825));
    }

    /// <summary>
    /// Landings at the foot of the pass and down the western slope.
    /// </summary>
    void Valley()
    {
        Stretch(-2790, 1430, -2390, 2050, new(-2620, 1420), new(-2580, 1980));
        Stretch(-1470, -376, -1260, 148, new(-1360, -290), new(-1360, 116));
        Stretch(-2450, 422, -1810, 982, new(-2080, 480), new(-2080, 1000), new(-2100, 780));
        Stretch(-2850, 675, -2010, 1240, new(-2810, 970), new(-2060, 970), new(-2250, 970));
        Stretch(-2800, 660, -2360, 1260, new(-2640, 960), new(-2250, 960), new(-2385, 960));
        Stretch(-2870, -2110, -1980, -1500, new(-2745, -1860), new(-2040, -1860), new(-2395, -2070));
        Stretch(-2640, -1960, -2470, -1790, new(-2525, -1860), new(-2460, -1860), new(-2560, -1900));
        Stretch(-2850, -1460, -2560, -336, new(-2650, -1460), new(-2650, -500));
    }

    /// <summary>
    /// Set a grade along the survey line. At a cliff, measure the lower elevation at the foot and reach it at the end of the run.
    /// </summary>
    void Stretch(int left, int top, int right, int bottom, Vector2 from, Vector2 to, Vector2? foot = null)
    {
        var a = _origin + new Vector2(left, top);
        var b = _origin + new Vector2(right, bottom);
        var start = _origin + from;
        var end = _origin + (foot ?? to);
        float high = _ground(start.X, start.Y);
        float low = _ground(end.X, end.Y);
        var run = to - from;

        _benches.Add(new(a, b, start, high, run / run.LengthSquared(), high - low));
        Min = Vector2.Min(Min, a - new Vector2(Bank));
        Max = Vector2.Max(Max, b + new Vector2(Bank));
    }

    /// <summary>
    /// Read the same base map on a direct load and a staged upgrade, even if a future road runs past a plot.
    /// </summary>
    static TerrainPatches BaseMap(TerrainPatches terrain)
    {
        terrain = terrain.Without(HubFoundations.PatchId).Without(HubPaving.PatchId);
        foreach (var (_, road) in HubRoad.Streets) terrain = terrain.Without(road.PatchId);
        foreach (var road in HubRoad.Descents) terrain = terrain.Without(road.PatchId);

        return terrain;
    }

    /// <summary>
    /// Keep a gradual approach to the entrance even when the new road passes far above or below the old steps.
    /// </summary>
    internal void KeepSteps(Vector2 at, float level)
    {
        _steps.Add((at, level));
    }

    /// <summary>
    /// Bound the road's grade around each retained entrance, blending between the two closest limits in a narrow alley.
    /// </summary>
    internal float? Approaches(Vector2 at, float? grade)
    {
        const float radius = 360, tread = 24, slope = 0.72f;
        float low = float.MinValue, high = float.MaxValue, up = 0, down = 0;
        foreach (var (step, level) in _steps)
        {
            float squared = Vector2.DistanceSquared(at, step);
            if (squared >= radius * radius) continue;

            float gap = Math.Max(1, MathF.Sqrt(squared) - tread);
            float rise = slope * gap;
            if (level - rise > low)
            {
                low = level - rise;
                up = gap;
            }

            if (level + rise < high)
            {
                high = level + rise;
                down = gap;
            }
        }

        if (up == 0) return grade;

        float before = grade ?? _ground(at.X, at.Y);
        float after = low <= high ? Math.Clamp(before, low, high) : float.Lerp(low, high, HubGround.Ease(up / (up + down)));
        if (after == before) return grade;

        // A deep cut below the neighbouring street must stop short of the steps on its upper bank.
        float cliff = HubGround.Ease((Math.Abs(before - after) - Bank) / Bank);
        float reach = float.Lerp(radius, Bank + tread * 2, cliff);
        float distance = reach - (after > before ? up : down);
        return float.Lerp(before, after, HubGround.Ease((distance - tread) / Bank));
    }

    /// <summary>
    /// Foundation and wall datum, independent of last tier's terrain layers.
    /// </summary>
    internal float Original(float x, float z) => _ground(x, z);

    /// <summary>
    /// Walls and gates follow the finished streets.
    /// </summary>
    internal float Ground(float x, float z) => Grade(new(x, z)) ?? _ground(x, z);

    /// <summary>
    /// A house shares the bench its centre stands on. Banks taper around the neighbouring lots without moving those houses.
    /// </summary>
    internal float? Level(Vector3 at)
    {
        var point = new Vector2(at.X, at.Z);
        for (int i = _benches.Count - 1; i >= 0; i--)
        {
            var bench = _benches[i];
            if (point == Vector2.Clamp(point, bench.Min, bench.Max)) return Elevation(bench, point);
        }

        return null;
    }

    /// <summary>
    /// Linear grade on the axis between the survey points.
    /// </summary>
    static float Elevation(Bench bench, Vector2 at)
    {
        float t = Math.Clamp(Vector2.Dot(at - bench.Start, bench.Direction), 0, 1);
        return bench.Height - bench.Drop * t;
    }

    /// <summary>
    /// Height within an earthwork, including the smooth transition to either side. Leave the other terrain untouched.
    /// </summary>
    internal float? Grade(Vector2 at)
    {
        float? result = null;
        foreach (var bench in _benches)
        {
            float gap = Vector2.Distance(Vector2.Clamp(at, bench.Min, bench.Max), at);
            if (gap >= Bank) continue;

            float level = Elevation(bench, at);
            result = gap == 0 ? level : float.Lerp(level, result ?? _ground(at.X, at.Y), HubGround.Ease(gap / Bank));
        }

        return result;
    }
}
