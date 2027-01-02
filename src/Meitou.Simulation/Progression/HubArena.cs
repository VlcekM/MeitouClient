using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Progression;

/// <summary>
/// A ring in The Hub's north pass. The stands rise on a bank with two level approaches through the ends.
/// </summary>
sealed class HubArena(World world, TownSwaps swaps, Vector3 centre, int tier, int number,
    Func<string, string, Vector3, Quaternion, bool> add)
{
    #region Ground

    /// <summary>
    /// The ring, spectator terraces and covered galleries open in successive tiers.
    /// </summary>
    internal const int First = 1, Stands = 3, Colosseum = 4;

    /// <summary>
    /// The main gate faces the Hub. Smaller courts follow the north pass around the ridge.
    /// </summary>
    static readonly Vector2[] Offsets =
    [
        new(-1100, -2560), new(-550, -2740), new(-710, -3090), new(-355, -3070),
        new(-1080, -3280), new(-735, -3450), new(-335, -3450), new(-145, -3780),
    ];

    /// <summary>
    /// Number of lots, including inactive ones that need clearing on downgrade.
    /// </summary>
    internal static int MaxPits => Offsets.Length;

    /// <summary>
    /// The last restoration opens the four outer courts.
    /// </summary>
    internal static int Count(int level) => level >= 5 ? Offsets.Length : Math.Max(0, level);

    /// <summary>
    /// Fighting radius shared by fences, sparring, the server and the two HUDs.
    /// </summary>
    internal static float Radius(int pit) => pit == 1 ? 120 : 92;

    /// <summary>
    /// Maximum reach of the grading and fixtures of a court.
    /// </summary>
    internal static float Shoulder(int pit) => pit == 1 ? 370 : 164;

    /// <summary>
    /// Private layers. A change of profile must expose the underlying land before sampling it again.
    /// </summary>
    const string Flat = HubDistrict.Prefix + "arena", Bank = Flat + "-stands";

    /// <summary>
    /// Centre of the arena on the horizontal plane.
    /// </summary>
    readonly Vector2 _origin = new(centre.X, centre.Z);

    /// <summary>
    /// The public fighting circle follows the town marker, including one moved by a mod.
    /// </summary>
    internal static Vector3 Centre(Vector3 site, int pit) => site + new Vector3(Offsets[pit - 1].X, 0, Offsets[pit - 1].Y);

    /// <summary>
    /// One patch per satellite. Keep the two original names for existing settlements.
    /// </summary>
    static string Patch(int pit) => pit == 1 ? Flat : Flat + "-pit-" + pit;

    /// <summary>
    /// A blocked lot is absent from both matchmaking and the pit selector.
    /// </summary>
    internal static bool Placed(World world, int pit) => pit == 1 ? Open(world) : world.Terrain.Patches.Find(Patch(pit)) != null;

    /// <summary>
    /// A blocked or missing site cannot host a bout.
    /// </summary>
    internal static bool Open(World world) => world.Terrain.Patches.Find(Flat) != null || world.Terrain.Patches.Find(Bank) != null;

    /// <summary>
    /// Restore both profiles when loading without restoration.
    /// </summary>
    internal static void Close(World world)
    {
        for (int pit = 1; pit <= Offsets.Length; pit++) HubGround.Close(world, Patch(pit));
        HubGround.Close(world, Bank);
    }

    /// <summary>
    /// Use the saved heightmap for furniture even on the first frame of a loaded game.
    /// </summary>
    internal void Lay(bool blocked)
    {
        bool open = number <= Count(tier) && !blocked;
        bool stands = open && number == 1 && tier >= Stands;
        if (!open || stands) HubGround.Close(world, Patch(number));
        if (number == 1 && !stands) HubGround.Close(world, Bank);
        if (!open) return;

        string key = stands ? Bank : Patch(number);
        var ground = new HubGround(world, swaps, key);
        var margin = new Vector2(number == 1 && !stands ? 234 : Shoulder(number));
        float floor = ground.Height(_origin);
        ground.Open(_origin - margin, _origin + margin, Grade, Paint);
        if (world.Terrain.Patches.Find(key) is not { } patch) return;

        var (x, z) = WorldLayout.ToSample(_origin.X, _origin.Y);
        if (!patch.TryGet((int)x, (int)z, out ushort raw)) return;

        var middle = centre with { Y = WorldLayout.RawToHeight(raw) };
        Rails(middle);
        if (number != 1) return;

        if (!stands)
        {
            Camp(middle);
            return;
        }

        Seats(middle, 150, 8);
        Seats(middle, 184, 11);
        if (tier >= Colosseum) Seats(middle, 219, 13);
        Enclose(middle);

        float? Grade(Vector2 at)
        {
            var offset = at - _origin;
            float radius = offset.Length();
            if (radius >= margin.X) return null;

            float target = floor + (stands ? Rise(radius, offset.X) : 0);
            float blend = HubGround.Ease((margin.X - radius) / (number == 1 ? 70 : 55));
            return float.Lerp(ground.Height(at), target, blend);
        }
    }

    /// <summary>
    /// Keep a level aisle at each entrance and a level rim under the perimeter.
    /// </summary>
    static float Rise(float radius, float x) =>
        Math.Clamp((radius - 141) * 0.36f, 0, 36) * HubGround.Ease((MathF.Abs(x) - 30) / 61);

    /// <summary>
    /// Clear brush around the spectators and wear the fighting circle down to bare dirt.
    /// </summary>
    void Paint(int x0, int z0, int width, int rows, byte[] alpha)
    {
        RoadBrush.PaintDisc(new(0, centre, number != 1 ? 128 : tier >= Stands ? 313 : 185), x0, z0, width, rows, alpha, erase: false);
        var pixel = new Vector2(x0 + 0.5f, z0 + 0.5f) * RoadBrush.PixelSize - new Vector2(WorldLayout.HalfWorldSize);
        for (int i = 0; i < alpha.Length; i++)
        {
            var at = pixel + new Vector2(i % width, i / width) * RoadBrush.PixelSize;
            float wear = HubGround.Ease((Radius(number) + RoadBrush.PixelSize / 2 - Vector2.Distance(at, _origin)) / RoadBrush.PixelSize);
            alpha[i] = Math.Max(alpha[i], (byte)(255 * wear));
        }
    }

    #endregion

    #region Construction

    /// <summary>
    /// One twelve-sided course of the installed makeshift or plated wall sections, linked along local +Z.
    /// </summary>
    const float Span = 156;

    /// <summary>
    /// Each run of five galleries ends either side of the open entrance.
    /// </summary>
    internal const string Gallery = "arena-gallery-";

    /// <summary>
    /// A pair of fighters' shelters behind the benches of the first ring.
    /// </summary>
    void Camp(Vector3 middle)
    {
        add("arena-camp-west", "12855-nodes_otto.mod", middle - Vector3.UnitX * 150, Turn(0.06f));
        add("arena-camp-east", "12856-nodes_otto.mod", middle + Vector3.UnitX * 148, Turn(-0.15f));
        add("arena-camp-rack", "660-gamedata.base", middle + new Vector3(137, 0, 40), Turn(-1.9f));
        add("arena-camp-casks", "5352-furniture_otto.mod", middle + new Vector3(-143, 0, 56), Turn(-1.22f));
    }

    /// <summary>
    /// Split rails span about 24 units along local X. Leave three panels out at each end for torch-lit entrances.
    /// </summary>
    void Rails(Vector3 middle)
    {
        int half = number == 1 ? 16 : 12;
        float radius = Radius(number);
        for (int i = 0; i < half * 2; i++)
        {
            int side = i % half;
            if (side < 2 || side > half - 2) continue;

            float angle = i * MathF.PI / half;
            var outward = Radial(angle);
            var facing = Turn(angle + MathF.PI);
            string rail = (i % 5) switch
            {
                1 => "18912-Newwworld.mod",
                3 => "18917-Newwworld.mod",
                _ => "18916-Newwworld.mod",
            };
            add("arena-rail-" + i, rail, middle + outward * radius, facing);

            if (side == 2 || side == half - 2)
                add("arena-light-" + i, HubStreets.Torch, middle + outward * (radius + 19), facing);
            if ((number != 1 || tier < Stands) && Math.Abs(side - half / 2) == 1)
                add("arena-bench-" + i, HubStreets.Bench, middle + outward * (radius + (number == 1 ? 27 : 16)), facing);
        }
    }

    /// <summary>
    /// Leave aisles at the ends. Each row spans both sides of the ring.
    /// </summary>
    void Seats(Vector3 middle, int radius, int count)
    {
        float gap = MathF.Asin(78f / radius);
        for (int i = 0; i < count * 2; i++)
        {
            float angle = gap + (i % count) * (MathF.PI - 2 * gap) / (count - 1);
            if (i >= count) angle += MathF.PI;

            var offset = radius * Radial(angle);
            offset.Y = Rise(radius, offset.X);
            add("arena-seat-" + radius + "-" + i, HubStreets.Bench, middle + offset, Turn(angle + MathF.PI));
        }
    }

    /// <summary>
    /// The walls flank the two approaches. Tier IV upgrades the timber palisade to a plated wall with galleries on both sides.
    /// </summary>
    void Enclose(Vector3 middle)
    {
        const float step = MathF.PI / 6;
        float radius = Span / (2 * StrictMathF.Sin(step / 2));
        bool covered = tier >= Colosseum;
        string wall = covered ? "3004-Walls.mod" : "3005-Walls.mod";
        string key = covered ? Gallery : "arena-wall-";
        if (covered) GateLights(middle, radius);
        for (int i = 1; i < 12; i++)
        {
            if (i == 6) continue;

            float angle = step * i;
            var at = middle + radius * Radial(angle + step / 2) + Vector3.UnitY * 36;
            var rotation = Turn(angle - MathF.PI / 2);
            add(key + i, wall, at, rotation);

            if (i % 6 is 1 or 5 or 2 or 4)
                add("arena-lamp-" + i, HubStreets.Torch, middle + Radial(angle) * 239 + Vector3.UnitY * 35, rotation);
            if (!covered && i % 6 == 3)
                add("arena-shade-" + i, "5205-TwoStorey.mod", middle + Radial(angle) * 186 + Vector3.UnitY * 13, rotation);
        }
    }

    /// <summary>
    /// Two pairs of lamp posts frame the open routes. Leave the bar-side approach clear of gate doors and ramps.
    /// </summary>
    void GateLights(Vector3 middle, float radius)
    {
        foreach (int side in (ReadOnlySpan<int>)[-1, 1])
        {
            foreach (int end in (ReadOnlySpan<int>)[-1, 1])
            {
                float x = side * 67;
                var point = middle + new Vector3(x, Rise(radius, x), end * (radius - 41));
                add("arena-gate-light-" + side + "-" + end, "5348-lights_otto.mod", point, Turn(side * MathF.PI / 2));
            }
        }
    }

    /// <summary>
    /// Outward radius at a heading measured from +Z.
    /// </summary>
    static Vector3 Radial(float angle) => new(StrictMathF.Sin(angle), 0, StrictMathF.Cos(angle));

    /// <summary>
    /// Upright rotation for a world heading.
    /// </summary>
    static Quaternion Turn(float angle) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle);

    #endregion
}
