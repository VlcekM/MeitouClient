using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The quantisation steps of the wire format and the one place that works them out: a value is clamped to its range and rounded to the nearest of
/// 2^bits - 1 evenly spaced steps, so an in-range value is off by at most half a step. <b>Engine</b>.
/// </summary>
public static class WireQuantisation
{
    #region Constants

    /// <summary>
    /// Bits of a world position's X and Z: the world's <see cref="WorldLayout.WorldSize"/> (294912) over 2^24 - 1 steps is 0.0176 per step, at most
    /// 0.0088 off, plus the rounding of the float it is read into (half the float's spacing: 0.0078 at the world's far edge, nothing near the origin).
    /// </summary>
    public const int WorldHorizontalBits = 24;

    /// <summary>
    /// Bits of a world position's Y: <see cref="WorldHeightMin"/> to <see cref="WorldHeightMax"/> (12288) over 2^20 - 1 steps is 0.0117 per step, at
    /// most 0.0059 off.
    /// </summary>
    public const int WorldHeightBits = 20;

    /// <summary>
    /// The lowest Y a position keeps (the ground ends at 0, <see cref="WorldLayout.MaxHeight"/> is its top; a lower or higher one clamps).
    /// </summary>
    public const float WorldHeightMin = -1024f;

    /// <summary>
    /// The highest Y a position keeps (see <see cref="WorldHeightMin"/>).
    /// </summary>
    public const float WorldHeightMax = 11264f;

    /// <summary>
    /// Bits of a yaw by default: 2π over 2^12 is 0.088 degrees per step, at most 0.044 degrees off.
    /// </summary>
    public const int YawBits = 12;

    /// <summary>
    /// Bits of each kept component of a smallest-three rotation by default: a component spans ±1/√2 over 2^10 - 1 steps; with the 2 bits of the dropped
    /// component's index a rotation is 32 bits. The angle between the rotation and its decoded one is at most 0.25 degrees (0.244 measured over
    /// 2 million random rotations).
    /// </summary>
    public const int RotationBits = 10;

    /// <summary>
    /// The least and most bits a smallest-three component can have.
    /// </summary>
    public const int MinRotationBits = 8, MaxRotationBits = 16;

    /// <summary>
    /// The largest component of a unit rotation's other three: they all lie within ±1/√2.
    /// </summary>
    static readonly float RotationLimit = 1f / MathF.Sqrt(2f);

    #endregion

    #region Ranges

    /// <summary>
    /// The number of steps (the largest step number) of <paramref name="bits"/> bits.
    /// </summary>
    public static uint MaxStep(int bits) => bits >= 32 ? uint.MaxValue : (1u << bits) - 1;

    /// <summary>
    /// The distance between two steps of <paramref name="bits"/> bits over [<paramref name="min"/>, <paramref name="max"/>]; half of it is the most
    /// an in-range value is off by.
    /// </summary>
    public static double StepSize(float min, float max, int bits) => ((double)max - min) / MaxStep(bits);

    /// <summary>
    /// The step number nearest <paramref name="value"/> over [<paramref name="min"/>, <paramref name="max"/>] in <paramref name="bits"/> bits; a
    /// value outside the range clamps to its end, NaN is the minimum.
    /// </summary>
    public static uint ToStep(float value, float min, float max, int bits)
    {
        if (float.IsNaN(value)) return 0;

        double fraction = (Math.Clamp((double)value, min, max) - min) / ((double)max - min);
        return (uint)Math.Round(fraction * MaxStep(bits));
    }

    /// <summary>
    /// The value of step number <paramref name="step"/> (<see cref="ToStep"/> the other way).
    /// </summary>
    public static float FromStep(uint step, float min, float max, int bits) => (float)(min + (double)step / MaxStep(bits) * ((double)max - min));

    #endregion

    #region Angles

    /// <summary>
    /// The step number of <paramref name="radians"/> over a full turn in <paramref name="bits"/> bits (the turn wraps: 2π and 0 are one step); NaN
    /// and infinities are 0.
    /// </summary>
    public static uint AngleToStep(float radians, int bits)
    {
        if (!float.IsFinite(radians)) return 0;

        double turns = Math.IEEERemainder(radians, 2 * Math.PI) / (2 * Math.PI);
        double steps = Math.Round(turns * (1L << bits));
        return (uint)((long)steps & ((1L << bits) - 1));
    }

    /// <summary>
    /// The angle of step number <paramref name="step"/> in [-π, π), the range <c>atan2</c> gives.
    /// </summary>
    public static float StepToAngle(uint step, int bits)
    {
        long half = 1L << (bits - 1);
        long signed = step >= half ? step - (1L << bits) : step;
        return (float)(signed * (2 * Math.PI / (1L << bits)));
    }

    #endregion

    #region Rotations

    /// <summary>
    /// Splits <paramref name="rotation"/> (normalised, the identity when it has no length) for smallest-three: the index (0 X, 1 Y, 2 Z, 3 W) of its
    /// largest component, which is dropped (the rotation is negated first, which is the same rotation, so it is not negative), and the steps of the
    /// other three in order, each over ±1/√2 in <paramref name="bits"/> bits.
    /// </summary>
    public static void SplitRotation(Quaternion rotation, int bits, out uint dropped, out uint first, out uint second, out uint third)
    {
        Span<float> c = stackalloc float[4];
        Normalised(rotation, c);

        int index = LargestOf(c);
        if (c[index] < 0)
        {
            for (int k = 0; k < 4; k++) c[k] = -c[k];
        }

        dropped = (uint)index;
        first = ToStep(c[index == 0 ? 1 : 0], -RotationLimit, RotationLimit, bits);
        second = ToStep(c[index <= 1 ? 2 : 1], -RotationLimit, RotationLimit, bits);
        third = ToStep(c[index == 3 ? 2 : 3], -RotationLimit, RotationLimit, bits);
    }

    /// <summary>
    /// The rotation <see cref="SplitRotation"/> made these of: the dropped component is worked out from the other three.
    /// </summary>
    public static Quaternion JoinRotation(uint dropped, uint first, uint second, uint third, int bits)
    {
        Span<float> c = stackalloc float[4];
        int index = (int)(dropped & 3);
        c[index == 0 ? 1 : 0] = FromStep(first, -RotationLimit, RotationLimit, bits);
        c[index <= 1 ? 2 : 1] = FromStep(second, -RotationLimit, RotationLimit, bits);
        c[index == 3 ? 2 : 3] = FromStep(third, -RotationLimit, RotationLimit, bits);

        float others = c[0] * c[0] + c[1] * c[1] + c[2] * c[2] + c[3] * c[3];
        c[index] = MathF.Sqrt(MathF.Max(0f, 1f - others));
        return new Quaternion(c[0], c[1], c[2], c[3]);
    }

    /// <summary>
    /// <paramref name="rotation"/>'s components divided by its length into <paramref name="into"/>; the identity for a length of zero or NaN.
    /// </summary>
    static void Normalised(Quaternion rotation, Span<float> into)
    {
        float length = rotation.Length();
        var unit = float.IsFinite(length) && length > 0f
            ? new Quaternion(rotation.X / length, rotation.Y / length, rotation.Z / length, rotation.W / length)
            : Quaternion.Identity;
        into[0] = unit.X;
        into[1] = unit.Y;
        into[2] = unit.Z;
        into[3] = unit.W;
    }

    /// <summary>
    /// The index of the component with the largest magnitude (the lowest on a tie).
    /// </summary>
    static int LargestOf(ReadOnlySpan<float> c)
    {
        int best = 0;
        for (int k = 1; k < 4; k++)
            if (MathF.Abs(c[k]) > MathF.Abs(c[best])) best = k;

        return best;
    }

    #endregion
}
