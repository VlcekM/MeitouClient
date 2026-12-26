using System.Buffers.Binary;
using System.Numerics;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Reads what <see cref="WireWriter"/> wrote. Input is untrusted (a server reads its clients'): every read checks what is left, a count or a length
/// that does not fit in it, a nesting that is too deep, or an over-long number throws <see cref="WireException"/> before anything is allocated. One
/// reader is reused for packet after packet (<see cref="Reset(byte[], int, int)"/>); not thread-safe.
/// </summary>
public sealed class WireReader
{
    #region Buffer

    /// <summary>
    /// The deepest nesting of records a read goes (a record inside a record is one deeper), so bytes cannot overflow the stack through a type that
    /// contains itself.
    /// </summary>
    public const int MaxDepth = 64;

    /// <summary>
    /// The bytes being read.
    /// </summary>
    byte[] _buffer = [];

    /// <summary>
    /// Where the next byte is read from.
    /// </summary>
    int _position;

    /// <summary>
    /// Where the readable bytes end.
    /// </summary>
    int _end;

    /// <summary>
    /// How many records deep the read is.
    /// </summary>
    int _depth;

    /// <summary>
    /// A reader with nothing to read; <paramref name="pool"/> (null: none) makes strings that were read before one object.
    /// </summary>
    public WireReader(WireStringPool? pool = null) => _pool = pool;

    /// <summary>
    /// Starts reading <paramref name="count"/> bytes of <paramref name="buffer"/> from <paramref name="offset"/> (the buffer is not copied: it must not
    /// change while it is read), with an empty string table.
    /// </summary>
    public void Reset(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + count, buffer.Length);

        _buffer = buffer;
        _position = offset;
        _end = offset + count;
        _bitBuffer = 0;
        _bitCount = 0;
        _depth = 0;
        _strings.Clear();
    }

    /// <summary>
    /// Starts reading all of <paramref name="buffer"/>.
    /// </summary>
    public void Reset(byte[] buffer) => Reset(buffer, 0, buffer.Length);

    /// <summary>
    /// Starts reading <paramref name="memory"/> (copied unless an array backs it).
    /// </summary>
    public void Reset(ReadOnlyMemory<byte> memory)
    {
        if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(memory, out var segment) && segment.Array is { } array)
            Reset(array, segment.Offset, segment.Count);
        else
            Reset(memory.ToArray());
    }

    /// <summary>
    /// The whole bytes not read yet (a byte the bits are in counts as read).
    /// </summary>
    public int Remaining => _end - _position;

    /// <summary>
    /// Copies the bytes consumed since <paramref name="remaining"/> was sampled, independently of the frame buffer.
    /// </summary>
    internal byte[] CopyConsumed(int remaining) => _buffer.AsSpan(_end - remaining, remaining - Remaining).ToArray();

    /// <summary>
    /// A reader for a reconstructed record, sharing this reader's string pool.
    /// </summary>
    WireReader RecordReader => field ??= new WireReader(_pool);

    /// <summary>
    /// Reads the next <paramref name="length"/> bytes as one bounded record, with its own string table.
    /// </summary>
    internal WireReader ReadRecord(ulong length)
    {
        int size = LengthOf(length);
        Take(size);
        return ReadRecord(_buffer, _position - size, size);
    }

    /// <summary>
    /// Reads one record from reconstructed bytes.
    /// </summary>
    internal WireReader ReadRecord(byte[] bytes) => ReadRecord(bytes, 0, bytes.Length);

    /// <summary>
    /// Starts a bounded reader for a record, sharing the parent's pool and settings.
    /// </summary>
    internal WireReader ReadRecord(byte[] bytes, int offset, int length)
    {
        var record = RecordReader;
        record.Reset(bytes, offset, length);
        record.Strict = Strict;
        record.Records = Records;
        return record;
    }

    /// <summary>
    /// The bits not read yet: the whole bytes left and the bits of the byte being read.
    /// </summary>
    public long BitsLeft => (long)Remaining * 8 + _bitCount;

    /// <summary>
    /// Where the records of the game data are found by their string id: what reading a <see cref="Meitou.Data.GameRecord"/> needs (the replica's own
    /// game data; null: a record cannot be read).
    /// </summary>
    public IWireRecords? Records { get; set; }

    /// <summary>
    /// Whether the bytes are untrusted (a server reading what its clients sent): a null where the type says there is none and an enum value the enum
    /// does not have throw <see cref="WireException"/>. Off for what a client reads from its server.
    /// </summary>
    public bool Strict { get; set; }

    /// <summary>
    /// Whether every byte was read (the bits left in the byte being read are the writer's padding).
    /// </summary>
    public bool IsAtEnd => _position >= _end;

    /// <summary>
    /// Notes that a record is being read, and throws when they nest deeper than <see cref="MaxDepth"/>.
    /// </summary>
    public void Enter()
    {
        if (++_depth > MaxDepth) throw new WireException("The bytes nest deeper than " + MaxDepth + " records.");
    }

    /// <summary>
    /// Notes that the record <see cref="Enter"/> noted was read.
    /// </summary>
    public void Exit() => _depth--;

    /// <summary>
    /// Takes the next <paramref name="count"/> whole bytes (the bits' byte is dropped first).
    /// </summary>
    ReadOnlySpan<byte> Take(int count)
    {
        AlignBits();
        if ((uint)count > (uint)(_end - _position)) throw new WireException("The bytes end before the value does.");

        var span = _buffer.AsSpan(_position, count);
        _position += count;
        return span;
    }

    /// <summary>
    /// A count of elements read as a number: throws when the bytes left (in bits) cannot hold that many elements of at least
    /// <paramref name="minBitsPerElement"/> bits, so a lying count never allocates more than the bytes are worth.
    /// </summary>
    public int ReadCount(int minBitsPerElement)
    {
        ulong count = ReadVarUInt();
        long bitsLeft = (long)(_end - _position) * 8;
        if (count > (ulong)(bitsLeft / Math.Max(1, minBitsPerElement))) throw new WireException("A count of " + count + " does not fit in the bytes left.");

        return (int)count;
    }

    #endregion

    #region Bits

    /// <summary>
    /// The bits loaded and not read yet, low bit next.
    /// </summary>
    ulong _bitBuffer;

    /// <summary>
    /// The number of bits in <see cref="_bitBuffer"/> (under 8 between calls).
    /// </summary>
    int _bitCount;

    /// <summary>
    /// Reads one bit.
    /// </summary>
    public bool ReadBit() => ReadBits(1) != 0;

    /// <summary>
    /// Reads <paramref name="count"/> bits (1 to 32), the first written in the low end.
    /// </summary>
    public uint ReadBits(int count)
    {
        while (_bitCount < count)
        {
            if (_position >= _end) throw new WireException("The bytes end before the value does.");

            _bitBuffer |= (ulong)_buffer[_position++] << _bitCount;
            _bitCount += 8;
        }

        uint value = (uint)(_bitBuffer & (count >= 32 ? uint.MaxValue : (1ul << count) - 1));
        _bitBuffer >>= count;
        _bitCount -= count;
        return value;
    }

    /// <summary>
    /// Drops the bits left in the byte being read, so the next read starts on a byte (what the writer's padding is).
    /// </summary>
    void AlignBits()
    {
        _bitBuffer = 0;
        _bitCount = 0;
    }

    /// <summary>
    /// Drops the bits left in the byte being read: the end of a value the writer ended by asking its length, which pads the byte.
    /// </summary>
    public void AlignToByte() => AlignBits();

    #endregion

    #region Integers and floats

    /// <summary>
    /// Reads one byte.
    /// </summary>
    public byte ReadByte() => Take(1)[0];

    /// <summary>
    /// Reads the next <paramref name="count"/> bytes as they are (valid until the buffer changes).
    /// </summary>
    public ReadOnlySpan<byte> ReadBytes(int count) => Take(count);

    /// <summary>
    /// Reads a GUID in canonical big-endian field order.
    /// </summary>
    public Guid ReadGuid() => new(Take(16), bigEndian: true);

    /// <summary>
    /// Reads 2 bytes, low first.
    /// </summary>
    public ushort ReadFixed16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

    /// <summary>
    /// Reads 4 bytes, low first.
    /// </summary>
    public uint ReadFixed32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

    /// <summary>
    /// Reads 8 bytes, low first.
    /// </summary>
    public ulong ReadFixed64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

    /// <summary>
    /// Reads a number <see cref="WireWriter.WriteVarUInt"/> wrote; more than 10 bytes, or a tenth that does not fit 64 bits, throws.
    /// </summary>
    public ulong ReadVarUInt()
    {
        AlignBits();
        ulong value = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            if (_position >= _end) throw new WireException("The bytes end before the value does.");

            byte b = _buffer[_position++];
            if (shift == 63 && b > 1) throw new WireException("A number is longer than 64 bits.");

            value |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) return value;
        }

        throw new WireException("A number is longer than 10 bytes.");
    }

    /// <summary>
    /// Reads a number <see cref="WireWriter.WriteVarInt"/> wrote.
    /// </summary>
    public long ReadVarInt()
    {
        ulong raw = ReadVarUInt();
        return (long)(raw >> 1) ^ -(long)(raw & 1);
    }

    /// <summary>
    /// Reads a float.
    /// </summary>
    public float ReadFloat() => BitConverter.UInt32BitsToSingle(ReadFixed32());

    /// <summary>
    /// Reads a double.
    /// </summary>
    public double ReadDouble() => BitConverter.UInt64BitsToDouble(ReadFixed64());

    /// <summary>
    /// Reads a half.
    /// </summary>
    public Half ReadHalf() => BitConverter.UInt16BitsToHalf(ReadFixed16());

    /// <summary>
    /// Reads a vector of two floats.
    /// </summary>
    public Vector2 ReadVector2() => new(ReadFloat(), ReadFloat());

    /// <summary>
    /// Reads a vector of three floats.
    /// </summary>
    public Vector3 ReadVector3() => new(ReadFloat(), ReadFloat(), ReadFloat());

    /// <summary>
    /// Reads a vector of four floats.
    /// </summary>
    public Vector4 ReadVector4() => new(ReadFloat(), ReadFloat(), ReadFloat(), ReadFloat());

    /// <summary>
    /// Reads a rotation of four floats.
    /// </summary>
    public Quaternion ReadQuaternion() => new(ReadFloat(), ReadFloat(), ReadFloat(), ReadFloat());

    /// <summary>
    /// Reads a matrix of sixteen floats.
    /// </summary>
    public Matrix4x4 ReadMatrix4x4()
    {
        var a = ReadVector4();
        var b = ReadVector4();
        var c = ReadVector4();
        var d = ReadVector4();
        return new Matrix4x4(a.X, a.Y, a.Z, a.W, b.X, b.Y, b.Z, b.W, c.X, c.Y, c.Z, c.W, d.X, d.Y, d.Z, d.W);
    }

    /// <summary>
    /// Reads a character's id (<see cref="WireWriter.WriteCharacterId"/>).
    /// </summary>
    public CharacterId ReadCharacterId()
    {
        int slot = (int)((long)ReadVarUInt() - 1);
        return new CharacterId(slot, (int)ReadVarInt());
    }

    #endregion

    #region Quantised values

    /// <summary>
    /// Reads a value <see cref="WireWriter.WriteQuantised"/> wrote with the same range and bits.
    /// </summary>
    public float ReadQuantised(float min, float max, int bits) => WireQuantisation.FromStep(ReadBits(bits), min, max, bits);

    /// <summary>
    /// Reads a world position (<see cref="WireWriter.WritePosition"/>).
    /// </summary>
    public Vector3 ReadPosition() => PositionSteps.Read(this).ToPosition();

    /// <summary>
    /// Reads a yaw in [-π, π) (<see cref="WireWriter.WriteYaw"/>).
    /// </summary>
    public float ReadYaw(int bits = WireQuantisation.YawBits) => WireQuantisation.StepToAngle(ReadBits(bits), bits);

    /// <summary>
    /// Reads a smallest-three rotation (<see cref="WireWriter.WriteRotation"/>).
    /// </summary>
    public Quaternion ReadRotation(int bits = WireQuantisation.RotationBits)
    {
        uint dropped = ReadBits(2);
        uint first = ReadBits(bits);
        uint second = ReadBits(bits);
        uint third = ReadBits(bits);
        return WireQuantisation.JoinRotation(dropped, first, second, third, bits);
    }

    #endregion

    #region Strings

    /// <summary>
    /// The strings the packet's table has so far (<see cref="WireWriter.WriteInterned"/>).
    /// </summary>
    readonly List<string> _strings = [];

    /// <summary>
    /// What makes a string read twice one object (null: every read makes its own).
    /// </summary>
    readonly WireStringPool? _pool;

    /// <summary>
    /// Empties the string table, where the writer clears its own.
    /// </summary>
    public void ClearStrings() => _strings.Clear();

    /// <summary>
    /// Reads a string <see cref="WireWriter.WriteString"/> wrote.
    /// </summary>
    public string? ReadString()
    {
        ulong code = ReadVarUInt();
        return code == 0 ? null : Text(LengthOf(code - 1));
    }

    /// <summary>
    /// Reads a string <see cref="WireWriter.WriteInterned"/> wrote where the type says it is never null: a null throws when the reader is
    /// <see cref="Strict"/>.
    /// </summary>
    public string? ReadInternedNotNull() => ReadInterned() ?? (Strict ? throw new WireException("A string that cannot be null is null.") : null);

    /// <summary>
    /// Reads a string <see cref="WireWriter.WriteInterned"/> wrote: null, a back-reference to the table, or a new string that enters it.
    /// </summary>
    public string? ReadInterned()
    {
        ulong code = ReadVarUInt();
        if (code == 0) return null;
        if ((code & 1) == 1) return Referenced(code >> 1);

        int bytes = LengthOf((code >> 1) - 1);
        string text = Text(bytes);
        if (bytes >= WireStringTable.MinBytes && _strings.Count < WireStringTable.MaxEntries) _strings.Add(text);

        return text;
    }

    /// <summary>
    /// The table entry <paramref name="index"/>; throws for one the table has not got.
    /// </summary>
    string Referenced(ulong index)
    {
        if (index >= (ulong)_strings.Count) throw new WireException("A string refers to table entry " + index + " of " + _strings.Count + ".");

        return _strings[(int)index];
    }

    /// <summary>
    /// <paramref name="length"/> as a byte count, checked against the bytes left.
    /// </summary>
    int LengthOf(ulong length)
    {
        if (length > (ulong)(_end - _position)) throw new WireException("A string of " + length + " bytes does not fit in the bytes left.");

        return (int)length;
    }

    /// <summary>
    /// The next <paramref name="byteCount"/> bytes as a string.
    /// </summary>
    string Text(int byteCount)
    {
        var bytes = Take(byteCount);
        return _pool is null ? System.Text.Encoding.UTF8.GetString(bytes) : _pool.Get(bytes);
    }

    #endregion
}
