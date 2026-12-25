namespace Meitou.Simulation.Replication;

/// <summary>
/// A character's absolute position on entry and its relative position, when it fits, in changes.
/// </summary>
internal static class PositionUnit
{
    /// <summary>
    /// The bits in one signed coordinate offset.
    /// </summary>
    const int OffsetBits = 12;

    /// <summary>
    /// The magnitude of the most negative offset, one past the largest positive offset.
    /// </summary>
    const int OffsetLimit = 1 << (OffsetBits - 1);

    /// <summary>
    /// The position unit in the public character table.
    /// </summary>
    public static readonly CharacterUnit Definition = new()
    {
        Name = "Position",
        Members = ["Position"],
        Write = static (w, c, _) => w.WritePosition(c.Position),
        Read = static (r, c, _) => c.Position = r.ReadPosition(),
        Copy = static (from, to) => to.Position = from.Position,
        Delta = new(WriteChange, static (r, c, _) => ReadChange(r, c)),
    };

    /// <summary>
    /// Writes a mode bit, then three signed offsets in quantisation steps or the absolute position if any offset is out of range.
    /// </summary>
    static void WriteChange(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current, WireWriter w)
    {
        var before = PositionSteps.FromBytes(previous);
        var after = PositionSteps.FromBytes(current);
        int x = after.X - before.X;
        int y = after.Y - before.Y;
        int z = after.Z - before.Z;

        bool absolute = !Fits(x) || !Fits(y) || !Fits(z);
        w.WriteBit(absolute);

        if (absolute) after.Write(w);
        else
        {
            w.WriteBits(unchecked((uint)x), OffsetBits);
            w.WriteBits(unchecked((uint)y), OffsetBits);
            w.WriteBits(unchecked((uint)z), OffsetBits);
        }

        // The next unit starts at a byte boundary.
        _ = w.Length;
    }

    /// <summary>
    /// Whether a signed offset fits the small form.
    /// </summary>
    static bool Fits(int offset) => offset is >= -OffsetLimit and < OffsetLimit;

    /// <summary>
    /// Reads a position change using the held position as the baseline for offsets.
    /// </summary>
    static void ReadChange(WireReader r, CharacterSnapshot c)
    {
        if (r.ReadBit())
        {
            c.Position = r.ReadPosition();
            return;
        }

        // A position omitted on entry is still zero, which quantises to the unit's default bytes.
        var before = PositionSteps.FromPosition(c.Position);
        var after = new PositionSteps(before.X + ReadOffset(r), before.Y + ReadOffset(r), before.Z + ReadOffset(r));
        if (!after.IsInRange) throw new WireException("A position change is outside the quantised world range.");

        c.Position = after.ToPosition();
    }

    /// <summary>
    /// Reads a two's-complement offset.
    /// </summary>
    static int ReadOffset(WireReader r)
    {
        int bits = (int)r.ReadBits(OffsetBits);
        return (bits ^ OffsetLimit) - OffsetLimit;
    }
}
