using System.Buffers.Binary;
using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The three step numbers of a 68-bit wire position in X, Y, Z order.
/// </summary>
internal readonly record struct PositionSteps(int X, int Y, int Z)
{
    /// <summary>
    /// The horizontal limit in either direction.
    /// </summary>
    const float HalfWorld = WorldLayout.HalfWorldSize;

    /// <summary>
    /// The bit width of X and Z.
    /// </summary>
    const int HorizontalBits = WireQuantisation.WorldHorizontalBits;

    /// <summary>
    /// The bit width of Y.
    /// </summary>
    const int HeightBits = WireQuantisation.WorldHeightBits;

    /// <summary>
    /// Quantises a world position. Each interval exceeds the float spacing throughout its range, so a decoded position recovers its exact steps here.
    /// </summary>
    public static PositionSteps FromPosition(Vector3 position) => new(
        (int)WireQuantisation.ToStep(position.X, -HalfWorld, HalfWorld, HorizontalBits),
        (int)WireQuantisation.ToStep(position.Y, WireQuantisation.WorldHeightMin, WireQuantisation.WorldHeightMax, HeightBits),
        (int)WireQuantisation.ToStep(position.Z, -HalfWorld, HalfWorld, HorizontalBits));

    /// <summary>
    /// Reads the steps from a character unit's byte-aligned absolute position.
    /// </summary>
    public static PositionSteps FromBytes(ReadOnlySpan<byte> bytes) => new(
        ReadStep(bytes, 0, HorizontalBits),
        ReadStep(bytes, HorizontalBits, HeightBits),
        ReadStep(bytes, HorizontalBits + HeightBits, HorizontalBits));

    /// <summary>
    /// Reads the steps from the current bit offset in a wire stream.
    /// </summary>
    public static PositionSteps Read(WireReader r) => new(
        (int)r.ReadBits(HorizontalBits),
        (int)r.ReadBits(HeightBits),
        (int)r.ReadBits(HorizontalBits));

    /// <summary>
    /// Writes the steps at the current bit offset in a wire stream.
    /// </summary>
    public void Write(WireWriter w)
    {
        w.WriteBits((uint)X, HorizontalBits);
        w.WriteBits((uint)Y, HeightBits);
        w.WriteBits((uint)Z, HorizontalBits);
    }

    /// <summary>
    /// Whether all three steps are within their absolute ranges.
    /// </summary>
    public bool IsInRange =>
        (uint)X <= WireQuantisation.MaxStep(HorizontalBits) &&
        (uint)Y <= WireQuantisation.MaxStep(HeightBits) &&
        (uint)Z <= WireQuantisation.MaxStep(HorizontalBits);

    /// <summary>
    /// Decodes the steps into a world position.
    /// </summary>
    public Vector3 ToPosition() => new(
        WireQuantisation.FromStep((uint)X, -HalfWorld, HalfWorld, HorizontalBits),
        WireQuantisation.FromStep((uint)Y, WireQuantisation.WorldHeightMin, WireQuantisation.WorldHeightMax, HeightBits),
        WireQuantisation.FromStep((uint)Z, -HalfWorld, HalfWorld, HorizontalBits));

    /// <summary>
    /// Extracts one step from a four-byte window in an absolute position's nine bytes.
    /// </summary>
    static int ReadStep(ReadOnlySpan<byte> bytes, int offset, int bits)
    {
        uint word = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset / 8)..]);
        return (int)((word >> (offset % 8)) & WireQuantisation.MaxStep(bits));
    }
}
