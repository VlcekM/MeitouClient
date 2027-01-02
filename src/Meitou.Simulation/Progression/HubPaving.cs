using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// The Hub's streets and public squares. Survey points are local to the town marker, like the house plots.
/// </summary>
sealed class HubPaving(World world, TownSwaps swaps, TownSite site, HubTerraces terraces)
{
    #region Town plan

    /// <summary>
    /// The graded streets and their dirt surface share one replaceable layer above the mountain paths and below the house foundations.
    /// </summary>
    internal const string PatchId = HubDistrict.Prefix + "paving";

    /// <summary>
    /// Clear the closed districts even on a direct jump to a lower tier.
    /// </summary>
    internal void Lay(int tier, int front)
    {
        if (tier == 0)
        {
            HubGround.Close(world, PatchId);
            return;
        }

        if (HubDistrict.HomeAt(world, site, HubDistrict.Hollow) is { } hollow)
            Approach(new(2662, 230), new(2500, 642), 84, hollow.Position.Y);

        foreach (var (step, lane, floor) in terraces.Ramps) Approach(step, lane, 128, floor);

        Market(tier, front);
        Ridge(tier);
        HighRoad(tier);
        if (tier >= 3) Valley(tier);
        if (tier >= 4)
        {
            Basin(tier);
            Summit();
        }

        _ground.Repave(Vector2.Min(_min, terraces.Min), Vector2.Max(_max, terraces.Max), Grade, Paint);
    }

    /// <summary>
    /// Leave the gate axis open. The double row of stalls occupies the common between the shop fronts and the workshop.
    /// </summary>
    void Market(int tier, int front)
    {
        Lane(148, new(410, -175), new(565, -85), new(970, -82), new(front, -82));
        Lane(94, new(510, -86), new(447, 100), new(445, 416), new(492, 500), new(660, 610), new(660, 870));
        Lane(86, new(938, -82), new(1030, 60), new(1040, 411), new(1006, 528), new(916, 530), new(660, 610));
        Court(558, 417, 74, 62);
        Court(895, 477, 112, 67);
        Court(1054, -10, 78, 35);
        Track(97, _origin + new Vector2(940, -153), _origin + new Vector2(front - 80, -153));
        if (tier < 4) Lane(98, new(front, -82), new(2200, -82), new(2650, -82));
        if (tier < 2) return;

        Court(1257, -8, 84, 37);
        Lane(94, new(310, -280), new(311, -610), new(307, -940), new(312, -1164), new(489, -1220), new(490, -1300), new(373, -1334));
        Lane(82, new(1025, 347), new(1220, 330), new(1360, 305), new(1356, 175), new(1365, -80));
        if (tier < 3) return;

        Court(1570, 137, 210, 144);
        Lane(96, new(1360, 305), new(1713, 310), new(1825, 275), new(1834, 135), new(1834, -80));
        if (tier < 4) return;

        Court(1400, 424, 57, 48);
        Court(1900, 21, 86, 43);
        Lane(146, new(front, -82), new(2650, -82), new(2600, -335));
        Lane(82, new(1825, 275), new(1910, 375), new(2135, 373), new(2165, 61), new(2090, -82));
    }

    /// <summary>
    /// Connect the outer row through the east gate. Keep a second way out by the pass above the gully.
    /// </summary>
    void HighRoad(int tier)
    {
        Lane(86, new(660, 995), new(915, 936), new(1060, 963), new(1200, 963), new(1580, 978), new(1580, 1135));
        if (tier >= 2)
        {
            Lane(78, new(1580, 1135), new(1610, 1250), new(1780, 1300), new(1950, 1318), new(2225, 1322));
            Lane(78, new(2225, 1322), new(2280, 1230), new(2285, 1080), new(2640, 1120));
        }

        Lane(90, new(2490, -815), new(2510, -572), new(2575, -352), new(2650, -82));
        Lane(76, new(2490, -815), new(2412, -990), new(2418, -1185), new(2414, -1350), new(2160, -1330));
        if (tier < 2) return;

        Lane(94, new(2650, -82), new(2810, -66), new(3110, -46), new(3154, 114), new(3155, 335));
        Lane(72, new(2812, -60), new(2810, 258), new(2706, 316), new(2505, 341));
        if (tier < 3) return;

        Lane(70, new(2490, -815), new(2670, -836), new(2772, -856));
        Lane(84, new(2418, -1185), new(2698, -1183), new(2954, -1061), new(3260, -1080), new(3270, -850), new(3267, -514));
        Lane(86, new(3155, 335), new(3310, 310), new(3542, 315));
        Lane(90, new(2700, 316), new(2660, 570), new(2670, 820), new(2640, 1120), new(2653, 1442), new(2670, 1730));

        // Continue the eastern descent through the junction. The level end of a side street would cut a lip across the slope.
        Approach(new(2660, 570), new(2660, 1442), 116);

        Lane(86, new(3155, 335), new(3140, 600), new(3102, 830), new(3120, 1110), new(3280, 1200));
        if (tier < 4) return;

        Lane(78, new(2640, 1190), new(2770, 1180), new(3030, 1180), new(3220, 1170));
        Lane(82, new(2670, 1730), new(2745, 2017), new(2940, 1995), new(3072, 1840), new(3220, 1770), new(3385, 1770));
        Court(1587, 1820, 101, 82);
        if (tier < 5) return;

        Court(3452, -863, 104, 93);
        Lane(82, new(3270, -850), new(3452, -855));
        Lane(52, new(3542, 315), new(3550, 382), new(3742, 383), new(3900, 348), new(3928, 190), new(3901, -198), new(3881, -615));
        Lane(72, new(2414, -1350), new(2450, -1442), new(2570, -1490), new(2820, -1540), new(3140, -1540));
        Lane(72, new(3140, -1540), new(3200, -1370), new(3222, -1150), new(3260, -1080));
    }

    /// <summary>
    /// Follow the breaks in the long rows along the ridge and out through the moving western gate.
    /// </summary>
    void Ridge(int tier)
    {
        if (tier == 1) Lane(82, new(-1140, 1960), new(-963, 1970), new(-884, 2170), new(-788, 2240));
        Lane(80, new(660, 870), new(668, 1082), new(643, 1310), new(610, 1510), new(596, 1546));
        if (tier < 2) return;

        Lane(88, new(557, -1624), new(381, -1670), new(492, -1780), new(442, -2018), new(379, -2160), new(186, -2207), new(-390, -2170));
        Lane(88, new(-390, -2170), new(-750, -2240), new(-1100, -2190));
        Lane(80, new(442, -2018), new(580, -2062), new(830, -2050), new(1290, -2010), new(1550, -1970));
        Lane(78, new(596, 1546), new(686, 1690), new(716, 1730));
        Lane(80, new(665, 1690), new(537, 1835), new(486, 2040), new(418, 2145), new(217, 2170), new(221, 2470));
        if (tier < 3) return;

        Lane(68, new(716, 1730), new(852, 1675), new(1040, 1638), new(1180, 1651), new(1420, 1615));
        Lane(74, new(418, 2145), new(560, 2190), new(618, 2405), new(640, 2530), new(650, 2910), new(674, 3190));
        Lane(83, new(221, 2470), new(219, 2720), new(234, 2960), new(244, 3170));
        Lane(78, new(1689, 1950), new(1713, 2228), new(1810, 2440), new(1810, 2740), new(1814, 2980));
        Lane(100, new(-2028, 1180), new(-2030, 777), new(-2010, 520), new(-2000, 408), new(-1960, 270));
        Lane(92, new(-2030, 777), new(-2225, 950), new(-2375, 988), new(-2570, 995), new(-2712, 976), new(-2890, 947));
        if (tier < 5) return;

        Granary();
        Lane(72, new(2030, 1970), new(1979, 2100));
        Lane(82, new(244, 3170), new(214, 3460), new(220, 3720), new(360, 3830), new(660, 3830));
        Lane(80, new(1490, 2760), new(1400, 2925), new(1390, 3280), new(1435, 3510), new(1680, 3550));
        Lane(64, new(2030, 1970), new(2250, 1968), new(2357, 1980));
        Lane(54, new(2357, 1980), new(2358, 2190), new(2336, 2314), new(2160, 2340));
        Lane(66, new(2336, 2314), new(2560, 2305));
    }

    /// <summary>
    /// Follow the old gate road to the grain yard as the wall moves outwards. Two branches reach the street behind the longhouses.
    /// </summary>
    void Granary()
    {
        Court(-1635, 2125, 116, 117);
        Court(-1655, 3090, 140, 108);
        Ramp(144, new(-2210, 2650), new(-2185, 2975), new(-2240, 3175), new(-2385, 3175),
            new(-2600, 3030), new(-2850, 2765));
        Lane(84, new(-1720, 2900), new(-1640, 2990), new(-1640, 3140));
        Lane(86, new(-1380, 1988), new(-1430, 2130), new(-1440, 2316), new(-1600, 2340), new(-1718, 2420), new(-1730, 2690));
        Lane(76, new(-1610, 2200), new(-1600, 2340), new(-1330, 2330), new(-1020, 2340), new(-1014, 2590), new(-946, 2800));
        Lane(96, new(-2210, 2650), new(-2010, 2650), new(-1730, 2690), new(-1720, 2900));
        Lane(82, new(-1070, 2830), new(-946, 2800), new(-884, 3150), new(-625, 3185));
    }

    /// <summary>
    /// Climb past the rest stop on the arena ridge and out through the upper pass.
    /// </summary>
    void Summit()
    {
        // The tall rock outcrop east of the rest stop blocks a straight climb from the pass.
        Lane(98, new(-395, -2185), new(-208, -2285), new(-84, -2410), new(10, -2490), new(24, -2635));
        Lane(94, new(24, -2635), new(277, -2660), new(455, -2680), new(495, -2800), new(495, -3040), new(460, -3320));
        Lane(86, new(23, -2410), new(205, -2380), new(343, -2410), new(350, -2575), new(277, -2660));
        Court(178, -2490, 159, 121);
    }

    /// <summary>
    /// The upper gate reaches a long, terraced forecourt below the switchback. The central spine stays clear of the stalls.
    /// </summary>
    void Valley(int tier)
    {
        Court(-1825, -410, 159, 144);
        Court(-1730, -80, 145, 128);
        Lane(96, new(-1752, -1740), new(-1752, -1350), new(-1754, -1000), new(-1744, -750), new(-1780, -460));
        Lane(112, new(-1780, -460), new(-1748, -200), new(-1780, 86), new(-1930, 228), new(-2080, 205), new(-2370, 179));
        if (tier == 3)
        {
            Lane(96, new(-2370, 179), new(-2600, 149), new(-2750, 152));
            return;
        }

        Lane(74, new(-2420, 169), new(-2562, -18), new(-2595, -338), new(-2520, -732));
    }

    /// <summary>
    /// Caravan access from the moving west gate, the tank yard and the road to the ranger shop.
    /// </summary>
    void Basin(int tier)
    {
        Lane(116, new(-2370, 179), new(-2630, 156), new(-2850, 204), new(-3050, 245), new(-3220, 344));
        Court(-3245, 644, 118, 195);
        if (tier == 4)
        {
            Lane(104, new(-3220, 344), new(-3500, 402), new(-3650, 420));
            return;
        }

        Lane(126, new(-3220, 344), new(-3460, 473), new(-3790, 547), new(-3950, 547));
        Lane(100, new(-3480, 480), new(-3420, 715), new(-3210, 932), new(-2980, 946), new(-2730, 992));
        Lane(96, new(-3480, 480), new(-3520, 140), new(-3520, -305), new(-3410, -638), new(-3300, -785));
        Court(-3540, 87, 107, 181);
        Court(-3564, 789, 106, 91);
        Court(-2997, 1458, 59, 72);
        Lane(77, new(-3300, -785), new(-3463, -925), new(-3456, -1230), new(-3360, -1442), new(-3210, -1483), new(-2891, -1450));
        Lane(94, new(-2242, -1860), new(-2580, -1860), new(-2775, -1860), new(-2888, -1810), new(-2891, -1450));
        Lane(65, new(-2888, -1810), new(-2952, -1880), new(-3050, -1976), new(-3160, -2030));
        Lane(70, new(-2712, 976), new(-2698, 1200));
        Lane(62, new(-3100, 941), new(-3083, 1220), new(-3074, 1390), new(-2998, 1511), new(-2997, 1658));
        Lane(66, new(-3074, 1390), new(-2989, 1445), new(-2844, 1442));
        Lane(84, new(-2030, 1190), new(-2002, 1480), new(-2016, 1720), new(-2088, 1856));
    }

    #endregion

    #region Grading

    /// <summary>
    /// Coordinate origin for the town plan.
    /// </summary>
    readonly Vector2 _origin = new(site.Position.X, site.Position.Z);

    /// <summary>
    /// The underlying terrain without last tier's streets or house pads.
    /// </summary>
    readonly HubGround _ground = new(world, swaps, PatchId);

    /// <summary>
    /// The two slopes hold a steady grade through their junctions. Keep each one only while its gate exists.
    /// </summary>
    readonly HubRoad[] _descents = HubRoad.Descents.Where(p => world.Terrain.Patches.Find(p.PatchId) is not null).ToArray();

    /// <summary>
    /// Pairs of alternate lamp sites along the graded lanes, relative to the town centre.
    /// </summary>
    internal List<(Vector2 First, Vector2 Second)> Verges { get; } = [];

    /// <summary>
    /// Dirt tracks in map order, with wider strokes for the busy areas around the stalls.
    /// </summary>
    readonly List<RoadDraftRoad> _roads = [];

    /// <summary>
    /// A straight grade between two survey points. A level square uses its centre as both endpoints.
    /// </summary>
    readonly record struct Cut(Vector2 Start, Vector2 Run, float StartHeight, float Rise, Vector2 Extent, bool Forecourt, bool ExtendSlope = false);

    /// <summary>
    /// Nearby segments grouped by heightmap row to avoid surveying the whole town for each sample.
    /// </summary>
    readonly Dictionary<int, List<Cut>> _rows = [];

    /// <summary>
    /// Outside bounds of the graded ground, including the shoulders.
    /// </summary>
    Vector2 _min = new(float.MaxValue), _max = new(float.MinValue);

    /// <summary>
    /// Falloff beyond the edge of a road or square.
    /// </summary>
    const float Shoulder = 96;

    /// <summary>
    /// Level a trading or working area and wear away the brush over its full width.
    /// </summary>
    void Court(int x, int z, float halfWidth, float halfDepth)
    {
        Vector2 centrePoint = _origin + new Vector2(x, z);
        var extent = new Vector2(halfWidth, halfDepth);
        Include(new(centrePoint, Vector2.Zero, Height(centrePoint), 0, extent, Forecourt: true));

        float radius = Math.Min(halfWidth, halfDepth);
        var stroke = Vector2.Max(extent - new Vector2(radius * 0.7f), Vector2.Zero);
        var axis = halfWidth > halfDepth ? Vector2.UnitX : Vector2.UnitY;
        Track(radius * 2.5f, centrePoint - stroke * axis, centrePoint + stroke * axis);
    }

    /// <summary>
    /// Roads join the graded shelves, or the underlying terrain on the original tracks.
    /// </summary>
    float Height(Vector2 at) => terraces.Grade(at) ?? _ground.Height(at);

    /// <summary>
    /// Keep a steady grade across a junction, or paint a driveway from a retained home's landing down to the road.
    /// </summary>
    void Approach(Vector2 from, Vector2 to, float width, float? floor = null)
    {
        var start = _origin + from;
        var end = _origin + to;
        float height = floor is { } y ? HubFoundations.Landing(y) : Height(start);
        if (floor.HasValue) Track(width, start, end);

        Include(new(start, end - start, height, Height(end) - height, new Vector2(width / 2), Forecourt: true, ExtendSlope: !floor.HasValue));
    }

    /// <summary>
    /// Join landings by steady grades, keeping the dirt brush and the roadbed on the same centre line.
    /// </summary>
    void Lane(int width, params ReadOnlySpan<Vector2> points) => Road(width, points, null);

    /// <summary>
    /// Continue a single gradient around the bends of a mountain road, from the gate landing to the bottom of the hill.
    /// </summary>
    void Ramp(int width, params ReadOnlySpan<Vector2> points)
    {
        float length = 0;
        for (int i = 1; i < points.Length; i++)
            length += Vector2.Distance(points[i - 1], points[i]);

        float rise = Height(_origin + points[^1]) - Height(_origin + points[0]);
        Road(width, points, rise / length);
    }

    /// <summary>
    /// Carry one paint stroke and its lamps along the successive cuts.
    /// </summary>
    void Road(int width, ReadOnlySpan<Vector2> points, float? gradient)
    {
        MarkVerges(width, points);
        var road = Track(width, _origin + points[0], _origin + points[1]);
        var start = _origin + points[0];
        float height = Height(start);
        for (int i = 1; i < points.Length; i++)
        {
            var end = _origin + points[i];
            float next = gradient is { } slope ? height + slope * Vector2.Distance(start, end) : Height(end);
            var extent = new Vector2(width * 0.45f);
            Include(new(start, end - start, height, next - height, extent, Forecourt: false, ExtendSlope: gradient.HasValue));
            if (i > 1) road.Points.Add(new(end.X, 0, end.Y));

            start = end;
            height = next;
        }
    }

    /// <summary>
    /// Stagger lamps on opposite shoulders every 170 units along the road, carrying the spacing round bends.
    /// </summary>
    void MarkVerges(float width, ReadOnlySpan<Vector2> points)
    {
        const float spacing = 170;
        float offset = spacing / 2, side = 1;
        for (int i = 1; i < points.Length; i++)
        {
            var delta = points[i] - points[i - 1];
            float length = delta.Length();
            if (length == 0) continue;

            var along = delta / length;
            var verge = new Vector2(-along.Y, along.X) * (width * 0.48f);
            while (offset < length)
            {
                var at = points[i - 1] + along * offset;
                Verges.Add((at + side * verge, at - side * verge));
                side = -side;
                offset += spacing;
            }

            offset -= length;
        }
    }

    /// <summary>
    /// Add a stroke to the common surface.
    /// </summary>
    RoadDraftRoad Track(float width, Vector2 a, Vector2 b)
    {
        var road = new RoadDraftRoad { Width = width, Start = new(0), End = new(1) };
        road.Points.Add(new(a.X, 0, a.Y));
        road.Points.Add(new(b.X, 0, b.Y));
        _roads.Add(road);
        return road;
    }

    /// <summary>
    /// Bin each segment over its projected reach.
    /// </summary>
    void Include(Cut cut)
    {
        var margin = cut.Extent + new Vector2(Shoulder);
        var low = cut.Start + Vector2.Min(cut.Run, Vector2.Zero) - margin;
        var high = cut.Start + Vector2.Max(cut.Run, Vector2.Zero) + margin;
        _min = Vector2.Min(_min, low);
        _max = Vector2.Max(_max, high);
        for (int i = Row(low.Y); i <= Row(high.Y); i++)
        {
            if (!_rows.TryGetValue(i, out var cuts)) _rows[i] = cuts = [];
            cuts.Add(cut);
        }
    }

    /// <summary>
    /// Index in the local grading table.
    /// </summary>
    static int Row(float z) => (int)MathF.Floor(z / Shoulder);

    /// <summary>
    /// Leave each mountain descent intact down to its foot. A level yard cutting across the last few metres creates an impassable lip.
    /// </summary>
    float? Grade(Vector2 at)
    {
        if (terraces.Approaches(at, Roadbed(at)) is not { } height) return null;

        foreach (var descent in _descents)
        {
            float weight = descent.Cover(at - _origin, out _);
            if (weight >= 1) return null;
            if (weight > 0) return float.Lerp(height, _ground.Height(at), weight);
        }

        return height;
    }

    /// <summary>
    /// A court covers a rectangle and a lane covers a strip with round ends. Return the height and strength at this sample.
    /// </summary>
    static (float Height, float Weight) Sample(Cut cut, Vector2 at)
    {
        var delta = at - cut.Start;
        if (cut.Run == Vector2.Zero)
        {
            float gap = Vector2.Max(Vector2.Abs(delta) - cut.Extent, Vector2.Zero).Length();
            return (cut.StartHeight, HubGround.Ease(1 - gap / Shoulder));
        }

        float along = Vector2.Dot(delta, cut.Run) / cut.Run.LengthSquared();
        float t = Math.Clamp(along, 0, 1);
        float distance = (delta - t * cut.Run).Length() - cut.Extent.X;

        // The two cuts at a bend overlap. Continue the ramp's slope through the joint to avoid a flat ledge at every turn.
        float height = cut.StartHeight + (cut.ExtendSlope ? along : t) * cut.Rise;
        return (height, HubGround.Ease(1 - distance / Shoulder));
    }

    /// <summary>
    /// Blend intersecting roadbeds. The forecourt takes precedence where it meets the lanes.
    /// </summary>
    float? Roadbed(Vector2 at)
    {
        var terrace = terraces.Grade(at);
        if (!_rows.TryGetValue(Row(at.Y), out var cuts)) return terrace;

        float sum = 0, weight = 0, amount = 0, court = 0, level = 0;
        foreach (var cut in cuts)
        {
            var (elevation, blend) = Sample(cut, at);
            if (blend <= 0) continue;

            if (cut.Forecourt)
            {
                if (blend <= court) continue;

                court = blend;
                level = elevation;
                continue;
            }

            amount = Math.Max(amount, blend);
            weight += blend;
            sum += blend * elevation;
        }

        if (weight == 0 && court == 0) return terrace;
        float height = terrace ?? _ground.Height(at);
        if (weight > 0) height = float.Lerp(height, sum / weight, amount);

        return float.Lerp(height, level, court);
    }

    /// <summary>
    /// Keep the strongest paint where streets cross.
    /// </summary>
    void Paint(int x, int z, int width, int rows, byte[] alpha)
    {
        foreach (var road in _roads) RoadBrush.PaintRoad(road, x, z, width, rows, alpha, erase: false);
    }

    #endregion
}
