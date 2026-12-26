using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Writes the wire format (docs/replication.md "Wire format") into a buffer rented from <see cref="ArrayPool{T}"/>: nothing is allocated per call,
/// and the buffer grows (rented again, copied) as it fills. Whole-byte writes and bit writes share one stream: bits fill a byte from its low end,
/// and a whole-byte write (or reading <see cref="Length"/>) first pads the byte the bits are in. Not thread-safe; dispose it to give the buffer back.
/// </summary>
public sealed class WireWriter : IDisposable
{
    #region Buffer

    /// <summary>
    /// The size of the first buffer.
    /// </summary>
    public const int DefaultCapacity = 1024;

    /// <summary>
    /// The rented buffer.
    /// </summary>
    byte[] _buffer;

    /// <summary>
    /// The bytes written to <see cref="_buffer"/>.
    /// </summary>
    int _length;

    /// <summary>
    /// A writer with a buffer of <paramref name="capacity"/> bytes to begin with.
    /// </summary>
    public WireWriter(int capacity = DefaultCapacity) => _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(capacity, 16));

    /// <summary>
    /// The bytes written so far (a byte the bits are in is padded and counted).
    /// </summary>
    public int Length
    {
        get
        {
            FlushBits();
            return _length;
        }
    }

    /// <summary>
    /// The bytes written; valid until the next write or <see cref="Reset"/>.
    /// </summary>
    public ReadOnlySpan<byte> Written
    {
        get
        {
            FlushBits();
            return _buffer.AsSpan(0, _length);
        }
    }

    /// <summary>
    /// The bytes written, as memory; valid until the next write or <see cref="Reset"/>.
    /// </summary>
    public ReadOnlyMemory<byte> WrittenMemory
    {
        get
        {
            FlushBits();
            return _buffer.AsMemory(0, _length);
        }
    }

    /// <summary>
    /// A copy of the bytes written.
    /// </summary>
    public byte[] ToArray() => Written.ToArray();

    /// <summary>
    /// Forgets what was written (and the strings of the table), keeping the buffer.
    /// </summary>
    public void Reset()
    {
        _length = 0;
        _bitBuffer = 0;
        _bitCount = 0;
        _strings?.Clear();
    }

    /// <summary>
    /// Gives the buffer back; the writer cannot be used after.
    /// </summary>
    public void Dispose()
    {
        if (_buffer.Length == 0) return;

        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = [];
        _length = 0;
    }

    /// <summary>
    /// Appends 4 zero bytes where a length or a count goes that is not known yet, and returns where they start (for <see cref="PatchFixed32"/>).
    /// </summary>
    public int ReserveFixed32()
    {
        Reserve(4).Clear();
        return _length - 4;
    }

    /// <summary>
    /// Writes <paramref name="value"/> over the four bytes <see cref="ReserveFixed32"/> reserved at <paramref name="position"/>.
    /// </summary>
    public void PatchFixed32(int position, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(position, 4), value);

    /// <summary>
    /// Makes room for <paramref name="count"/> more bytes and returns them (counted as written); the bits are padded first.
    /// </summary>
    Span<byte> Reserve(int count)
    {
        FlushBits();
        if (_length + count > _buffer.Length) Grow(count);

        var span = _buffer.AsSpan(_length, count);
        _length += count;
        return span;
    }

    /// <summary>
    /// Rents a buffer with room for <paramref name="extra"/> more bytes, copies what is written and returns the old one.
    /// </summary>
    void Grow(int extra)
    {
        var bigger = ArrayPool<byte>.Shared.Rent(Math.Max(_buffer.Length * 2, _length + extra));
        _buffer.AsSpan(0, _length).CopyTo(bigger);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = bigger;
    }

    /// <summary>
    /// Appends one byte without padding the bits (the bits' own byte).
    /// </summary>
    void AppendByte(byte value)
    {
        if (_length == _buffer.Length) Grow(1);

        _buffer[_length++] = value;
    }

    #endregion

    #region Bits

    /// <summary>
    /// The bits written that have not filled a byte yet, low bit first.
    /// </summary>
    ulong _bitBuffer;

    /// <summary>
    /// The number of bits in <see cref="_bitBuffer"/> (under 8 between calls).
    /// </summary>
    int _bitCount;

    /// <summary>
    /// Writes one bit.
    /// </summary>
    public void WriteBit(bool value) => WriteBits(value ? 1u : 0u, 1);

    /// <summary>
    /// Writes the low <paramref name="count"/> bits (1 to 32) of <paramref name="value"/>.
    /// </summary>
    public void WriteBits(uint value, int count)
    {
        ulong mask = count >= 32 ? uint.MaxValue : (1ul << count) - 1;
        _bitBuffer |= (value & mask) << _bitCount;
        _bitCount += count;

        while (_bitCount >= 8)
        {
            AppendByte((byte)_bitBuffer);
            _bitBuffer >>= 8;
            _bitCount -= 8;
        }
    }

    /// <summary>
    /// Pads the byte the bits are in with zeros, so the next write starts on a byte.
    /// </summary>
    void FlushBits()
    {
        if (_bitCount == 0) return;

        AppendByte((byte)_bitBuffer);
        _bitBuffer = 0;
        _bitCount = 0;
    }

    #endregion

    #region Integers and floats

    /// <summary>
    /// Writes one byte.
    /// </summary>
    public void WriteByte(byte value) => Reserve(1)[0] = value;

    /// <summary>
    /// Writes <paramref name="bytes"/> as they are.
    /// </summary>
    public void WriteBytes(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Reserve(bytes.Length));

    /// <summary>
    /// Writes a GUID in canonical big-endian field order.
    /// </summary>
    public void WriteGuid(Guid value) => value.TryWriteBytes(Reserve(16), bigEndian: true, out _);

    /// <summary>
    /// Writes 2 bytes, low first.
    /// </summary>
    public void WriteFixed16(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Reserve(2), value);

    /// <summary>
    /// Writes 4 bytes, low first.
    /// </summary>
    public void WriteFixed32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Reserve(4), value);

    /// <summary>
    /// Writes 8 bytes, low first.
    /// </summary>
    public void WriteFixed64(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Reserve(8), value);

    /// <summary>
    /// How many bytes <paramref name="value"/> takes as a varint.
    /// </summary>
    internal static int VarUIntLength(ulong value) => (BitOperations.Log2(value) / 7) + 1;

    /// <summary>
    /// Writes <paramref name="value"/> in 1 to 10 bytes, 7 bits each, low first, the high bit set on all but the last: small numbers are one byte.
    /// </summary>
    public void WriteVarUInt(ulong value)
    {
        var span = Reserve(10);
        int n = 0;
        while (value >= 0x80)
        {
            span[n++] = (byte)(value | 0x80);
            value >>= 7;
        }

        span[n++] = (byte)value;
        _length -= 10 - n;
    }

    /// <summary>
    /// Writes <paramref name="value"/> zigzag (0, -1, 1, -2 as 0, 1, 2, 3) as <see cref="WriteVarUInt"/>: small numbers of either sign are one byte.
    /// </summary>
    public void WriteVarInt(long value) => WriteVarUInt((ulong)((value << 1) ^ (value >> 63)));

    /// <summary>
    /// Writes a float, 4 bytes.
    /// </summary>
    public void WriteFloat(float value) => WriteFixed32(BitConverter.SingleToUInt32Bits(value));

    /// <summary>
    /// Writes a double, 8 bytes.
    /// </summary>
    public void WriteDouble(double value) => WriteFixed64(BitConverter.DoubleToUInt64Bits(value));

    /// <summary>
    /// Writes a half, 2 bytes.
    /// </summary>
    public void WriteHalf(Half value) => WriteFixed16(BitConverter.HalfToUInt16Bits(value));

    /// <summary>
    /// Writes a vector's two floats.
    /// </summary>
    public void WriteVector2(Vector2 value)
    {
        WriteFloat(value.X);
        WriteFloat(value.Y);
    }

    /// <summary>
    /// Writes a vector's three floats.
    /// </summary>
    public void WriteVector3(Vector3 value)
    {
        WriteFloat(value.X);
        WriteFloat(value.Y);
        WriteFloat(value.Z);
    }

    /// <summary>
    /// Writes a vector's four floats.
    /// </summary>
    public void WriteVector4(Vector4 value)
    {
        WriteFloat(value.X);
        WriteFloat(value.Y);
        WriteFloat(value.Z);
        WriteFloat(value.W);
    }

    /// <summary>
    /// Writes a rotation's four floats as they are (<see cref="WriteRotation"/> is the 4-byte one).
    /// </summary>
    public void WriteQuaternion(Quaternion value)
    {
        WriteFloat(value.X);
        WriteFloat(value.Y);
        WriteFloat(value.Z);
        WriteFloat(value.W);
    }

    /// <summary>
    /// Writes a matrix's sixteen floats, row by row.
    /// </summary>
    public void WriteMatrix4x4(Matrix4x4 value)
    {
        WriteVector4(new Vector4(value.M11, value.M12, value.M13, value.M14));
        WriteVector4(new Vector4(value.M21, value.M22, value.M23, value.M24));
        WriteVector4(new Vector4(value.M31, value.M32, value.M33, value.M34));
        WriteVector4(new Vector4(value.M41, value.M42, value.M43, value.M44));
    }

    /// <summary>
    /// Writes a character's id: its slot plus one (so none, -1, is 0 and a live character is usually one or two bytes) and its generation, both
    /// as <see cref="WriteVarUInt"/> (a slot below -1 still round-trips, in 10 bytes).
    /// </summary>
    public void WriteCharacterId(CharacterId id)
    {
        WriteVarUInt((ulong)((long)id.Slot + 1));
        WriteVarInt(id.Generation);
    }

    #endregion

    #region Quantised values

    /// <summary>
    /// Writes <paramref name="value"/> in <paramref name="bits"/> bits (1 to 32) over [<paramref name="min"/>, <paramref name="max"/>]
    /// (<see cref="WireQuantisation.ToStep"/>: at most half a step off, clamped outside the range).
    /// </summary>
    public void WriteQuantised(float value, float min, float max, int bits) => WriteBits(WireQuantisation.ToStep(value, min, max, bits), bits);

    /// <summary>
    /// Writes a world position in 68 bits: X and Z over the world's width and Y over <see cref="WireQuantisation.WorldHeightMin"/> to
    /// <see cref="WireQuantisation.WorldHeightMax"/> (at most 0.0088 off on X and Z, 0.0059 on Y, before the rounding of the float they are read into).
    /// </summary>
    public void WritePosition(Vector3 position) => PositionSteps.FromPosition(position).Write(this);

    /// <summary>
    /// Writes a yaw (radians, any turn) in <paramref name="bits"/> bits over a full turn.
    /// </summary>
    public void WriteYaw(float radians, int bits = WireQuantisation.YawBits) => WriteBits(WireQuantisation.AngleToStep(radians, bits), bits);

    /// <summary>
    /// Writes a rotation smallest-three: 2 bits for the dropped component and <paramref name="bits"/> for each of the other three.
    /// </summary>
    public void WriteRotation(Quaternion rotation, int bits = WireQuantisation.RotationBits)
    {
        WireQuantisation.SplitRotation(rotation, bits, out uint dropped, out uint first, out uint second, out uint third);
        WriteBits(dropped, 2);
        WriteBits(first, bits);
        WriteBits(second, bits);
        WriteBits(third, bits);
    }

    #endregion

    #region Strings

    /// <summary>
    /// The strings written with <see cref="WriteInterned"/> since the last <see cref="Reset"/> or <see cref="ClearStrings"/>; made on first use.
    /// </summary>
    WireStringTable? _strings;

    /// <summary>
    /// Empties the string table: the reader clears its own at the same place (a chunk that is read on its own starts with an empty one).
    /// </summary>
    public void ClearStrings() => _strings?.Clear();

    /// <summary>
    /// Writes a string (null too) in UTF-8: its byte count plus one (0: null), then the bytes.
    /// </summary>
    public void WriteString(string? value)
    {
        if (value is null)
        {
            WriteVarUInt(0);
            return;
        }

        int bytes = Encoding.UTF8.GetByteCount(value);
        WriteVarUInt((ulong)bytes + 1);
        WriteUtf8(value, bytes);
    }

    /// <summary>
    /// Writes a string (null too) through the packet's string table: 0 is null; an odd code is a back-reference to the table entry (code - 1) / 2;
    /// an even code is a new string of code / 2 - 1 bytes, which enters the table when it has at least <see cref="WireStringTable.MinBytes"/>.
    /// A new string costs what <see cref="WriteString"/> does; a repeated one a byte or two.
    /// </summary>
    public void WriteInterned(string? value)
    {
        if (value is null)
        {
            WriteVarUInt(0);
            return;
        }

        if (_strings is not null && _strings.TryGet(value, out int index))
        {
            WriteVarUInt(((ulong)index << 1) | 1);
            return;
        }

        int bytes = Encoding.UTF8.GetByteCount(value);
        WriteVarUInt(((ulong)bytes + 1) << 1);
        WriteUtf8(value, bytes);
        if (bytes >= WireStringTable.MinBytes) (_strings ??= new WireStringTable()).Add(value);
    }

    /// <summary>
    /// Writes <paramref name="value"/>'s UTF-8 bytes, <paramref name="byteCount"/> of them.
    /// </summary>
    void WriteUtf8(string value, int byteCount) => Encoding.UTF8.GetBytes(value, Reserve(byteCount));

    #endregion
}
