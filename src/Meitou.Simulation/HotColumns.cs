namespace Meitou.Simulation;

/// <summary>
/// The last tick's positions and activity flags as columns (one array per value, by slot) beside the <see cref="CharacterHot"/> rows, so a pass
/// that asks only where the characters are and whether they are active (the far cadence, the dormant marks, the sight map, the turn lists) reads
/// 14 bytes a slot instead of an 80-byte row. <see cref="CharacterTable.BeginTick"/> fills them from <see cref="CharacterTable.Previous"/>. Inside
/// a tick nothing writes a position there, and the two flags are written only through the table (<see cref="CharacterTable.SetDormant"/>,
/// <see cref="CharacterTable.Suspend"/>, <see cref="CharacterTable.Resume"/>), which writes the column too: from a tick's start to its end the
/// columns equal the rows. Between ticks they are stale. Derived state: not saved or hashed.
/// </summary>
sealed class HotColumns
{
    /// <summary>
    /// Each slot's <see cref="CharacterHot.Position"/> X.
    /// </summary>
    float[] _x = [];
    /// <summary>
    /// Each slot's <see cref="CharacterHot.Position"/> Y.
    /// </summary>
    float[] _y = [];
    /// <summary>
    /// Each slot's <see cref="CharacterHot.Position"/> Z.
    /// </summary>
    float[] _z = [];
    /// <summary>
    /// Each slot's <see cref="CharacterHot.Alive"/>: 1 or 0.
    /// </summary>
    byte[] _alive = [];
    /// <summary>
    /// Each slot's <see cref="CharacterHot.Dormant"/>: 1 or 0.
    /// </summary>
    byte[] _dormant = [];

    /// <summary>
    /// Each slot's X (the whole array: the table hands out the used part).
    /// </summary>
    public float[] X => _x;
    /// <summary>
    /// Each slot's Y.
    /// </summary>
    public float[] Y => _y;
    /// <summary>
    /// Each slot's Z.
    /// </summary>
    public float[] Z => _z;
    /// <summary>
    /// Each slot's alive flag.
    /// </summary>
    public byte[] Alive => _alive;
    /// <summary>
    /// Each slot's dormant flag.
    /// </summary>
    public byte[] Dormant => _dormant;

    /// <summary>
    /// Makes room for <paramref name="capacity"/> slots, as the table's rows have; a new slot is not alive.
    /// </summary>
    public void Resize(int capacity)
    {
        Array.Resize(ref _x, capacity);
        Array.Resize(ref _y, capacity);
        Array.Resize(ref _z, capacity);
        Array.Resize(ref _alive, capacity);
        Array.Resize(ref _dormant, capacity);
    }

    /// <summary>
    /// Copies the columns' values out of <paramref name="rows"/> (the slots in use).
    /// </summary>
    public void Gather(ReadOnlySpan<CharacterHot> rows)
    {
        for (int i = 0; i < rows.Length; i++)
        {
            ref readonly var row = ref rows[i];
            _x[i] = row.Position.X;
            _y[i] = row.Position.Y;
            _z[i] = row.Position.Z;
            _alive[i] = row.Alive ? (byte)1 : (byte)0;
            _dormant[i] = row.Dormant ? (byte)1 : (byte)0;
        }
    }
}
