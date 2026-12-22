using System.Numerics;
using System.Runtime.CompilerServices;

namespace Meitou.Data.Characters;

/// <summary>
/// Bones' rotations and translations laid out for the vector units: blocks of <see cref="Lanes"/> bones by handle, in each the bones' rotation X, then
/// their Y, Z and W, then their translation X, Y and Z.
/// </summary>
static class BoneLanes
{
    /// <summary>
    /// The bones of a block: whole vectors of whatever width the processor has (the widest holds 16). A constant, so that a bone's place needs no
    /// division even in code compiled ahead of its first use.
    /// </summary>
    public const int Lanes = 16;

    /// <summary>
    /// The values of a block: seven per bone.
    /// </summary>
    public const int Stride = 7 * Lanes;

    /// <summary>
    /// The values that <paramref name="bones"/> bones take, in whole blocks.
    /// </summary>
    public static int SizeOf(int bones) => (bones + Lanes - 1) / Lanes * Stride;

    /// <summary>
    /// Where the bone <paramref name="handle"/>'s first value is; the others follow <see cref="Lanes"/> apart.
    /// </summary>
    static int At(int handle) => (int)((uint)handle / Lanes * Stride + (uint)handle % Lanes);

    /// <summary>
    /// Makes every bone of <paramref name="values"/> neutral: no turn, no move.
    /// </summary>
    public static void Clear(Span<float> values)
    {
        values.Clear();
        for (int at = 0; at < values.Length; at += Stride) values.Slice(at + 3 * Lanes, Lanes).Fill(1);
    }

    /// <summary>
    /// Writes the rotation of the bone <paramref name="handle"/>.
    /// </summary>
    public static void SetRotation(Span<float> values, int handle, Quaternion rotation)
    {
        int at = At(handle);
        values[at] = rotation.X;
        values[at + Lanes] = rotation.Y;
        values[at + 2 * Lanes] = rotation.Z;
        values[at + 3 * Lanes] = rotation.W;
    }

    /// <summary>
    /// Writes the translation of the bone <paramref name="handle"/>.
    /// </summary>
    public static void SetPosition(Span<float> values, int handle, Vector3 position)
    {
        int at = At(handle);
        values[at + 4 * Lanes] = position.X;
        values[at + 5 * Lanes] = position.Y;
        values[at + 6 * Lanes] = position.Z;
    }

    /// <summary>
    /// The rotation of the bone <paramref name="handle"/>.
    /// </summary>
    public static Quaternion Rotation(ReadOnlySpan<float> values, int handle)
    {
        int at = At(handle);
        return new Quaternion(values[at], values[at + Lanes], values[at + 2 * Lanes], values[at + 3 * Lanes]);
    }

    /// <summary>
    /// The translation of the bone <paramref name="handle"/>.
    /// </summary>
    public static Vector3 Position(ReadOnlySpan<float> values, int handle)
    {
        int at = At(handle);
        return new Vector3(values[at + 4 * Lanes], values[at + 5 * Lanes], values[at + 6 * Lanes]);
    }

    /// <summary>
    /// Adds the keys between the rows <paramref name="from"/> and <paramref name="to"/> to <paramref name="pose"/> for the bones that
    /// <paramref name="moved"/> sets (by handle): the translations interpolated linearly by <paramref name="share"/> and scaled by
    /// <paramref name="move"/>, the rotations by nlerp, weighted by <paramref name="weight"/> (nlerp from no turn) and applied in the bone's own space.
    /// </summary>
    public static void Add(
        Span<float> pose, ReadOnlySpan<float> from, ReadOnlySpan<float> to, ReadOnlySpan<int> moved, float share, float weight, float move)
    {
        for (int block = 0; block * Stride < pose.Length; block++)
        {
            for (int lane = 0; lane < Lanes; lane += Vector<float>.Count)
            {
                int at = block * Stride + lane;
                var mask = new Vector<int>(moved[(block * Lanes + lane)..]);
                AddMoves(pose[at..], from[at..], to[at..], mask, share, move);
                AddTurns(pose[at..], from[at..], to[at..], mask, share, weight);
            }
        }
    }

    /// <summary>
    /// The translations of <see cref="Add"/> for one vector of bones, whose first values the spans start with.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void AddMoves(Span<float> pose, ReadOnlySpan<float> from, ReadOnlySpan<float> to, Vector<int> mask, float share, float move)
    {
        for (int at = 4 * Lanes; at < Stride; at += Lanes)
        {
            var (a, b, sum) = (new Vector<float>(from[at..]), new Vector<float>(to[at..]), new Vector<float>(pose[at..]));
            Vector.ConditionalSelect(mask, sum + (a + (b - a) * share) * move, sum).CopyTo(pose[at..]);
        }
    }

    /// <summary>
    /// The rotations of <see cref="Add"/> for one vector of bones, whose first values the spans start with.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void AddTurns(Span<float> pose, ReadOnlySpan<float> from, ReadOnlySpan<float> to, Vector<int> mask, float share, float weight)
    {
        var turn = Turns.Lerp(Turns.Load(from), Turns.Load(to), share);

        // The weighted turn is normalised only with the product below: its length drops out there.
        if (weight != 1) turn = Turns.Lerp(Turns.None, turn.Normalized(), weight);
        var before = Turns.Load(pose);
        Turns.Select(mask, (before * turn).Normalized(), before).Store(pose);
    }

    /// <summary>
    /// The rotations of a vector's worth of bones.
    /// </summary>
    readonly record struct Turns(Vector<float> X, Vector<float> Y, Vector<float> Z, Vector<float> W)
    {
        /// <summary>
        /// No turn in any lane.
        /// </summary>
        public static Turns None => new(Vector<float>.Zero, Vector<float>.Zero, Vector<float>.Zero, Vector<float>.One);

        /// <summary>
        /// The rotations at the start of <paramref name="bones"/> (<see cref="BoneLanes"/>).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Turns Load(ReadOnlySpan<float> bones) =>
            new(new Vector<float>(bones), new Vector<float>(bones[Lanes..]), new Vector<float>(bones[(2 * Lanes)..]),
                new Vector<float>(bones[(3 * Lanes)..]));

        /// <summary>
        /// Writes the rotations where <see cref="Load"/> reads them.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Store(Span<float> bones)
        {
            X.CopyTo(bones);
            Y.CopyTo(bones[Lanes..]);
            Z.CopyTo(bones[(2 * Lanes)..]);
            W.CopyTo(bones[(3 * Lanes)..]);
        }

        /// <summary>
        /// The linear interpolation on the shorter arc, not normalised.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Turns Lerp(in Turns a, in Turns b, float share)
        {
            // The sign bit of the dot product flips the second rotation onto the first one's side.
            var flip = Vector.AsVectorInt32(a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W) & new Vector<int>(int.MinValue);
            return new(Between(a.X, b.X, flip, share), Between(a.Y, b.Y, flip, share), Between(a.Z, b.Z, flip, share), Between(a.W, b.W, flip, share));
        }

        /// <summary>
        /// One component of <see cref="Lerp"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector<float> Between(Vector<float> a, Vector<float> b, Vector<int> flip, float share) =>
            a + (Vector.AsVectorSingle(Vector.AsVectorInt32(b) ^ flip) - a) * share;

        /// <summary>
        /// The rotations at length 1.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Turns Normalized()
        {
            var scale = Vector<float>.One / Vector.SquareRoot(X * X + Y * Y + Z * Z + W * W);
            return new(X * scale, Y * scale, Z * scale, W * scale);
        }

        /// <summary>
        /// The product as <see cref="Quaternion"/>'s: <paramref name="b"/> first, then <paramref name="a"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Turns operator *(in Turns a, in Turns b) => new(
            a.X * b.W + b.X * a.W + (a.Y * b.Z - a.Z * b.Y),
            a.Y * b.W + b.Y * a.W + (a.Z * b.X - a.X * b.Z),
            a.Z * b.W + b.Z * a.W + (a.X * b.Y - a.Y * b.X),
            a.W * b.W - (a.X * b.X + a.Y * b.Y + a.Z * b.Z));

        /// <summary>
        /// The lanes of <paramref name="a"/> where <paramref name="mask"/> is set, else those of <paramref name="b"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Turns Select(Vector<int> mask, in Turns a, in Turns b) => new(
            Vector.ConditionalSelect(mask, a.X, b.X),
            Vector.ConditionalSelect(mask, a.Y, b.Y),
            Vector.ConditionalSelect(mask, a.Z, b.Z),
            Vector.ConditionalSelect(mask, a.W, b.W));
    }
}
