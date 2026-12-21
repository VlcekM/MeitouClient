using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meitou.Simulation;

/// <summary>
/// Tests over a byte column (one byte per slot) answered as bit masks, <see cref="Word"/> slots at a time: bit i of the answer is slot i of the
/// word. A compare takes 32 slots a step where the CPU has 256-bit vectors, 16 with 128-bit ones (ARM64), and one at a time elsewhere; the
/// answer is the same on each. A mask's set bits are walked with <see cref="BitOperations.TrailingZeroCount(ulong)"/> and counted with
/// <see cref="BitOperations.PopCount(ulong)"/>, so a sweep costs by the slots that pass, not by the slots there are.
/// </summary>
static class ColumnBits
{
    /// <summary>
    /// The slots one mask covers.
    /// </summary>
    public const int Word = 64;

    /// <summary>
    /// The mask of the slots of <paramref name="word"/> (at most <see cref="Word"/> of them) whose byte is <paramref name="value"/>.
    /// </summary>
    public static ulong Equal(ReadOnlySpan<byte> word, byte value)
    {
        ulong bits = 0;
        int at = 0;
        ref byte first = ref MemoryMarshal.GetReference(word);

        if (Vector256.IsHardwareAccelerated)
        {
            var wanted = Vector256.Create(value);
            for (; at + Vector256<byte>.Count <= word.Length; at += Vector256<byte>.Count)
                bits |= (ulong)Vector256.Equals(Vector256.LoadUnsafe(ref first, (nuint)at), wanted).ExtractMostSignificantBits() << at;
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            var wanted = Vector128.Create(value);
            for (; at + Vector128<byte>.Count <= word.Length; at += Vector128<byte>.Count)
                bits |= (ulong)Vector128.Equals(Vector128.LoadUnsafe(ref first, (nuint)at), wanted).ExtractMostSignificantBits() << at;
        }

        for (; at < word.Length; at++)
            if (word[at] == value) bits |= 1UL << at;

        return bits;
    }

    /// <summary>
    /// The mask of the slots of <paramref name="word"/> whose byte is not zero.
    /// </summary>
    public static ulong NonZero(ReadOnlySpan<byte> word) => ~Equal(word, 0) & Low(word.Length);

    /// <summary>
    /// The mask of the slots of <paramref name="word"/> (at most <see cref="Word"/> of them) where <c>(byte &amp; mask) == expected</c>.
    /// </summary>
    public static ulong MaskEqual(ReadOnlySpan<byte> word, byte mask, byte expected)
    {
        ulong bits = 0;
        int at = 0;
        ref byte first = ref MemoryMarshal.GetReference(word);

        if (Vector256.IsHardwareAccelerated)
        {
            var maskVec = Vector256.Create(mask);
            var expectedVec = Vector256.Create(expected);
            for (; at + Vector256<byte>.Count <= word.Length; at += Vector256<byte>.Count)
            {
                var loaded = Vector256.LoadUnsafe(ref first, (nuint)at);
                bits |= (ulong)Vector256.Equals(Vector256.BitwiseAnd(loaded, maskVec), expectedVec).ExtractMostSignificantBits() << at;
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            var maskVec = Vector128.Create(mask);
            var expectedVec = Vector128.Create(expected);
            for (; at + Vector128<byte>.Count <= word.Length; at += Vector128<byte>.Count)
            {
                var loaded = Vector128.LoadUnsafe(ref first, (nuint)at);
                bits |= (ulong)Vector128.Equals(Vector128.BitwiseAnd(loaded, maskVec), expectedVec).ExtractMostSignificantBits() << at;
            }
        }

        for (; at < word.Length; at++)
            if ((word[at] & mask) == expected) bits |= 1UL << at;

        return bits;
    }

    /// <summary>
    /// The mask of the slots of <paramref name="word"/> where any bit of <paramref name="mask"/> is set.
    /// </summary>
    public static ulong AnyBit(ReadOnlySpan<byte> word, byte mask) => ~MaskEqual(word, mask, 0) & Low(word.Length);

    /// <summary>
    /// The mask with the lowest <paramref name="count"/> bits set (0 to <see cref="Word"/>).
    /// </summary>
    public static ulong Low(int count) => count >= Word ? ulong.MaxValue : (1UL << count) - 1;

    /// <summary>
    /// The first slot from <paramref name="from"/> on whose byte in <paramref name="column"/> is <paramref name="value"/>, tested a
    /// <see cref="Word"/> of slots at a time; the column's length when there is none.
    /// </summary>
    public static int Next(ReadOnlySpan<byte> column, int from, byte value)
    {
        for (int at = from; at < column.Length; at += Word)
        {
            ulong bits = Equal(column.Slice(at, Math.Min(Word, column.Length - at)), value);
            if (bits != 0) return at + BitOperations.TrailingZeroCount(bits);
        }

        return column.Length;
    }

    /// <summary>
    /// The first slot from <paramref name="from"/> on whose byte in <paramref name="column"/> is non-zero; the column's length when there is none.
    /// </summary>
    public static int NextNonZero(ReadOnlySpan<byte> column, int from)
    {
        for (int at = from; at < column.Length; at += Word)
        {
            ulong bits = NonZero(column.Slice(at, Math.Min(Word, column.Length - at)));
            if (bits != 0) return at + BitOperations.TrailingZeroCount(bits);
        }

        return column.Length;
    }

    /// <summary>
    /// The first slot from <paramref name="from"/> on whose byte in <paramref name="column"/> has any bit of <paramref name="mask"/> set; the
    /// column's length when there is none.
    /// </summary>
    public static int NextAnyBit(ReadOnlySpan<byte> column, int from, byte mask)
    {
        for (int at = from; at < column.Length; at += Word)
        {
            ulong bits = AnyBit(column.Slice(at, Math.Min(Word, column.Length - at)), mask);
            if (bits != 0) return at + BitOperations.TrailingZeroCount(bits);
        }

        return column.Length;
    }

    /// <summary>
    /// The first slot from <paramref name="from"/> on whose byte in <paramref name="column"/> satisfies <c>(byte &amp; mask) == expected</c>; the
    /// column's length when there is none.
    /// </summary>
    public static int NextMaskEqual(ReadOnlySpan<byte> column, int from, byte mask, byte expected)
    {
        for (int at = from; at < column.Length; at += Word)
        {
            ulong bits = MaskEqual(column.Slice(at, Math.Min(Word, column.Length - at)), mask, expected);
            if (bits != 0) return at + BitOperations.TrailingZeroCount(bits);
        }

        return column.Length;
    }
}
