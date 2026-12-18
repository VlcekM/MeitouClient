using System.Numerics;
using Meitou.Game.Effects;

namespace Meitou.Tests.Effects;

/// <summary>
/// The cut-off head's rigid body (docs/game/character-stats.md "Decapitation (Meitou)"): a head of a human's size dropped from a standing
/// body's neck comes to rest lying on a side, with next to no bounce, and one on a gentle slope stays where it lies.
/// </summary>
public sealed class HeadBodyTests
{
    /// <summary>
    /// A human's head height (head bone to crown) and its ellipsoid and weight in that unit, as <c>Decapitation</c> sets them.
    /// </summary>
    const float Height = 2.2f;

    /// <summary>
    /// The ellipsoid's half sizes, its middle from the head bone and the weight's offset from that middle, in head heights.
    /// </summary>
    static readonly Vector3 Half = new(0.42f, 0.55f, 0.52f), Middle = new(0, 0.35f, 0.04f), Weight = new(0.033f, -0.028f, 0.033f);

    /// <summary>
    /// How far a head's tumble axis is off level and off square (a tangent), and how high over the ground a head bone rests.
    /// </summary>
    const float Tilt = 0.45f, HeadRest = 1.3f;

    /// <summary>
    /// The longest a head is stepped (the decapitation's own limit), and the step.
    /// </summary>
    const float LongestFall = 12, Step = 1f / 120;

    /// <summary>
    /// Heads cut off a standing body (a drop of 15 units onto level ground), thrown and tumbling as <c>Decapitation</c> throws them, all rest
    /// within the time limit lying on a side (the ear-to-ear axis upright), and none bounces higher than half a unit.
    /// </summary>
    [Fact]
    public void A_dropped_head_rests_on_a_side_without_bouncing()
    {
        var random = new Random(7);
        for (int i = 0; i < 120; i++)
        {
            var body = Cut(random, drop: 15);
            float rebound = Drop(body, Vector3.UnitY, out bool landed);

            Assert.True(body.Resting, $"head {i} still moving after {LongestFall} s");
            Assert.True(landed, $"head {i} never touched the ground");
            Assert.True(rebound < 0.5f, $"head {i} bounced {rebound} high");
            Assert.True(MathF.Abs(Side(body).Y) > 0.5f, $"head {i} rests on an end or its face: side axis {Side(body)}");
        }
    }

    /// <summary>
    /// A head cut off a standing body onto a 10 degree slope rests instead of rolling or creeping down it.
    /// </summary>
    [Fact]
    public void A_head_on_a_gentle_slope_stays_where_it_lies()
    {
        var random = new Random(11);
        float angle = 10 * MathF.PI / 180;
        var normal = new Vector3(MathF.Sin(angle), MathF.Cos(angle), 0);
        for (int i = 0; i < 20; i++)
        {
            var body = Cut(random, drop: 15);
            Drop(body, normal, out _);

            Assert.True(body.Resting, $"head {i} still moving on the slope after {LongestFall} s");
        }
    }

    /// <summary>
    /// A head cut <paramref name="drop"/> over the ground with no blow's throw, as <c>Decapitation.Thrown</c> sets it going: 3 to 7 units aside
    /// over its drop, tumbling over the way it flies at 2.5 to 5.5 radians/s about an axis up to the tilt off, its weight to a random side.
    /// </summary>
    static HeadBody Cut(Random random, float drop)
    {
        float Roll() => (float)random.NextDouble();

        float angle = Roll() * MathF.Tau;
        var way = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
        float reach = (3 + Roll() * 4) * MathF.Min(drop / 15, 1);
        float flight = MathF.Max(MathF.Sqrt(2 * drop / 98.1f), 0.2f);
        var over = Vector3.Cross(Vector3.UnitY, way) + way * ((Roll() * 2 - 1) * Tilt) + Vector3.UnitY * ((Roll() * 2 - 1) * Tilt);
        float spin = 2.5f + Roll() * 3;
        var weight = Weight with { X = (Roll() * 2 - 1) * Weight.X };
        var middle = new Vector3(0, HeadRest + drop, 0) + Middle * Height;

        return new HeadBody(middle, Quaternion.Identity, Half * Height, weight * Height, way * (reach / flight), Vector3.Normalize(over) * spin);
    }

    /// <summary>
    /// Steps <paramref name="body"/> over the ground through the origin facing <paramref name="normal"/>, its height read under the head each
    /// step as the decapitation reads it each frame, until it rests or the time limit; the highest its weight rose after its first touch, and
    /// whether it touched.
    /// </summary>
    static float Drop(HeadBody body, Vector3 normal, out bool landed)
    {
        float lowest = float.MaxValue, rebound = 0;
        landed = false;
        for (float t = 0; t < LongestFall && !body.Resting; t += Step)
        {
            float before = body.Velocity.Y;
            float ground = -(normal.X * body.Centre.X + normal.Z * body.Centre.Z) / normal.Y;
            body.Step(Step, ground, normal);
            landed |= body.Velocity.Y > before;
            if (!landed) continue;

            lowest = MathF.Min(lowest, body.Centre.Y);
            rebound = MathF.Max(rebound, body.Centre.Y - lowest);
        }

        return rebound;
    }

    /// <summary>
    /// The head's ear-to-ear axis as it is turned now.
    /// </summary>
    static Vector3 Side(HeadBody body) => Vector3.Transform(Vector3.UnitX, body.Turn);
}
