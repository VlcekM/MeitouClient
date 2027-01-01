using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Progression;

/// <summary>
/// A ring north of the Stephouse bar. The stands rise on a bank with two level approaches through the ends.
/// </summary>
sealed class HubArena(World world, TownSwaps swaps, Vector3 centre, int tier, Func<string, string, Vector3, Quaternion, bool> add)
{
    #region Ground

    /// <summary>
    /// The ring, spectator terraces and covered galleries open in successive tiers.
    /// </summary>
    internal const int First = 2, Stands = 3, Colosseum = 4;

    /// <summary>
    /// Offset from the Hub marker in the north pass.
    /// </summary>
    internal const int X = -1100, Z = -2560;

    /// <summary>
    /// Fighting area and outer limit of the earthworks.
    /// </summary>
    internal const float Ring = 120, Shoulder = 370;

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
    internal static Vector3 Centre(Vector3 site) => site + new Vector3(X, 0, Z);

    /// <summary>
    /// A blocked or missing site cannot host a bout.
    /// </summary>
    internal static bool Open(World world) => world.Terrain.Patches.Find(Flat) != null || world.Terrain.Patches.Find(Bank) != null;

    /// <summary>
    /// Restore both profiles when loading without restoration.
    /// </summary>
    internal static void Close(World world)
    {
        HubGround.Close(world, Flat);
        HubGround.Close(world, Bank);
    }

    /// <summary>
    /// Use the saved heightmap for furniture even on the first frame of a loaded game.
    /// </summary>
    internal void Lay(bool blocked)
    {
        bool open = tier >= First && !blocked;
        bool stands = tier >= Stands;
        if (!open || stands) HubGround.Close(world, Flat);
        if (!open || !stands) HubGround.Close(world, Bank);
        if (!open) return;

        string key = stands ? Bank : Flat;
        var ground = new HubGround(world, swaps, key);
        var margin = new Vector2(stands ? Shoulder : 234);
        float floor = ground.Height(_origin);
        ground.Open(_origin - margin, _origin + margin, Grade, Paint);
        if (world.Terrain.Patches.Find(key) is not { } patch) return;

        var (x, z) = WorldLayout.ToSample(_origin.X, _origin.Y);
        if (!patch.TryGet((int)x, (int)z, out ushort raw)) return;

        var middle = centre with { Y = WorldLayout.RawToHeight(raw) };
        Rails(middle);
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
            float blend = HubGround.Ease((margin.X - radius) / 70);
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
        RoadBrush.PaintDisc(new(0, centre, tier >= Stands ? 313 : 185), x0, z0, width, rows, alpha, erase: false);
        var pixel = new Vector2(x0 + 0.5f, z0 + 0.5f) * RoadBrush.PixelSize - new Vector2(WorldLayout.HalfWorldSize);
        for (int i = 0; i < alpha.Length; i++)
        {
            var at = pixel + new Vector2(i % width, i / width) * RoadBrush.PixelSize;
            float wear = HubGround.Ease((Ring + RoadBrush.PixelSize / 2 - Vector2.Distance(at, _origin)) / RoadBrush.PixelSize);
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
        for (int i = 0; i < 32; i++)
        {
            int side = i % 16;
            if (side is < 2 or > 14) continue;

            float angle = i * MathF.PI / 16;
            var outward = Radial(angle);
            var facing = Turn(angle + MathF.PI);
            string rail = (i % 5) switch
            {
                1 => "18912-Newwworld.mod",
                3 => "18917-Newwworld.mod",
                _ => "18916-Newwworld.mod",
            };
            add("arena-rail-" + i, rail, middle + outward * Ring, facing);

            if (side is 2 or 14) add("arena-light-" + i, HubStreets.Torch, middle + outward * 139, facing);
            if (tier == First && side is 7 or 9) add("arena-bench-" + i, HubStreets.Bench, middle + outward * 147, facing);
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
