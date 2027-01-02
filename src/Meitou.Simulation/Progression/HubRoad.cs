using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Population;
using static Meitou.Simulation.Progression.HubGround;

namespace Meitou.Simulation.Progression;

/// <summary>
/// A graded road between two landings. The heightmap, road surface and lights follow the same bend.
/// </summary>
sealed class HubRoad(string name, Vector2 top, Vector2 foot, float bend, params (string Instance, string Model)[] pieces)
{
    #region Layout

    /// <summary>
    /// The smithy opens in III. Both descents join it one tier later.
    /// </summary>
    internal const int FirstTier = 4;

    /// <summary>
    /// The original wall panel comes first. The last piece marks the start of the new gate, at the old stair or at the second short link.
    /// </summary>
    internal static readonly HubRoad[] Descents =
    [
        new("market", new(-966, -538), new(-1740, -651), 6,
            ("4481-Newwworld-INGAME", HubStreets.Wall), ("4856-Newwworld-INGAME", "2992-gamedata.base")),
        new("basin", new(-912, 230), new(-1910, 238), 40,
            ("4408-Newwworld-INGAME", HubStreets.Wall), ("4410-Newwworld-INGAME", "3025-walls.mod"), ("4412-Newwworld-INGAME", "3025-walls.mod")),
    ];

    /// <summary>
    /// Short cuts across the rock shelves that interrupt the residential lanes. Keep clear of the two gated valley roads.
    /// </summary>
    internal static readonly (int Tier, HubRoad Road)[] Streets =
    [
        (1, new("pass", new(370, -1330), new(492, -1780), 0)),
        (1, new("watch", new(1780, -1170), new(1770, -730), 8)),
        (3, new("ridge", new(1420, 1615), new(2030, 1970), -22)),
        (3, new("lower", new(-2040, 610), new(-2030, 1190), 4)),
        (4, new("high", new(2555, -820), new(2600, -335), 12)),
        (5, new("court", new(-625, 3185), new(-55, 3170), 0)),
        (5, new("bend", new(-1070, 2830), new(-1720, 2900), 8)),
    ];

    /// <summary>
    /// Measure along the dominant axis so both northbound streets and east-west roads use the same grading rule.
    /// </summary>
    readonly bool _alongZ = MathF.Abs(foot.Y - top.Y) > MathF.Abs(foot.X - top.X);

    /// <summary>
    /// The road's key within the district. Gated routes retain their original patch IDs.
    /// </summary>
    internal string Key { get; } = (pieces.Length > 0 ? "descent-" : "road-") + name;

    /// <summary>
    /// Terrain and map patches share the same namespace as the municipal buildings.
    /// </summary>
    internal string PatchId => HubDistrict.Prefix + Key;

    /// <summary>
    /// Keep a modded hill intact if its original wall or stair no longer matches the planned entrance.
    /// </summary>
    internal TownBuilding[] Originals(TownSite site) => Originals(site, pieces);

    /// <summary>
    /// A gate can replace only its surveyed panels, including ones already held back by another tier.
    /// </summary>
    internal static TownBuilding[] Originals(TownSite site, params (string Instance, string Model)[] panels)
    {
        var result = new TownBuilding[panels.Length];
        for (int i = 0; i < panels.Length; i++)
        {
            var (instance, model) = panels[i];
            var part = site.Buildings.Concat(site.UnderWorks).FirstOrDefault(b => b.InstanceId == instance && b.BuildingId == model);
            if (part is null) return [];

            result[i] = part;
        }

        return result;
    }

    /// <summary>
    /// Start along the gate's stair and straighten out on the approach to the street.
    /// </summary>
    internal Vector2 Point(float t)
    {
        // The offset peaks one third of the way down, where the path clears the spur.
        float offset = bend * 6.75f * t * (1 - t) * (1 - t);
        return _alongZ
            ? new(float.Lerp(top.X, foot.X, Ease(t)) + offset, float.Lerp(top.Y, foot.Y, t))
            : new(float.Lerp(top.X, foot.X, t), float.Lerp(top.Y, foot.Y, Ease(t)) + offset);
    }

    #endregion

    #region Terrain and road surface

    /// <summary>
    /// Grade at least three navigation cells across. The shoulders blend into the existing rock outside the tread.
    /// </summary>
    const float Tread = 62, Shoulder = 144;

    /// <summary>
    /// Graded strip at a local point. Gated routes start beyond the gate pad, blending behind the landing so that
    /// the full grade continues from the foot of the stairs to the lower street.
    /// </summary>
    internal float Cover(Vector2 at, out float t)
    {
        float run = _alongZ ? foot.Y - top.Y : foot.X - top.X;
        t = (_alongZ ? at.Y - top.Y : at.X - top.X) / run;
        float distanceToEnd = MathF.Min(t, 1 - t) * MathF.Abs(run);
        float amount = Ease((distanceToEnd + (pieces.Length > 0 ? Shoulder : 0)) / Shoulder);
        if (amount <= 0) return 0;

        t = Math.Clamp(t, 0, 1);
        var point = Point(t);
        float distance = MathF.Abs(_alongZ ? at.X - point.X : at.Y - point.Y);

        return amount * Ease((Shoulder - distance) / (Shoulder - Tread));
    }

    /// <summary>
    /// Restore the ground beneath a closed road.
    /// </summary>
    internal void Close(World world) => HubGround.Close(world, PatchId);

    /// <summary>
    /// Carry a steady downhill grade between two surveyed landings. Fade out at the ends to keep the gate stairs and house foundations on their ground.
    /// </summary>
    internal void Open(World world, TownSwaps swaps, Vector3 centre, float? landing = null)
    {
        var ground = new HubGround(world, swaps, PatchId);
        var origin = new Vector2(centre.X, centre.Z);
        var margin = new Vector2(Shoulder + MathF.Abs(bend));
        var min = origin + Vector2.Min(top, foot) - margin;
        var max = origin + Vector2.Max(top, foot) + margin;
        var firstPoint = origin + top;
        float start = landing ?? ground.Height(firstPoint);
        float end = ground.Height(origin + foot);
        if (landing.HasValue) ground.Repave(min, max, Grade, Paint);
        else ground.Open(min, max, Grade, Paint);

        float? Grade(Vector2 at)
        {
            float weight = Cover(at - origin, out float t);
            if (weight <= 0) return null;

            return float.Lerp(ground.Height(at), float.Lerp(start, end, t), weight);
        }

        // Use the editor's feathered road brush, clearing grass along the tread.
        void Paint(int x0, int z0, int width, int rows, byte[] alpha)
        {
            var road = new RoadDraftRoad { Id = PatchId, Width = 104, Start = new(0), End = new(1) };
            for (int i = 0; i <= 6; i++)
            {
                var p = origin + Point(i / 6f);
                road.Points.Add(new(p.X, 0, p.Y));
            }

            RoadBrush.PaintRoad(road, x0, z0, width, rows, alpha, erase: false);
        }
    }

    #endregion
}
