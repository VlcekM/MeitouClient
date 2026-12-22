namespace Meitou.Simulation;

/// <summary>
/// The last tick's positions and activity flags as columns (one array per value, by slot) beside the <see cref="CharacterHot"/> rows, so a pass
/// that asks only where the characters are and whether they are active (the far cadence, the dormant marks, the sight map, the turn lists) reads
/// 14 bytes a slot instead of an 80-byte row. <see cref="CharacterTable.BeginTick"/> fills them from <see cref="CharacterTable.Previous"/>. Inside
/// a tick nothing writes a position there, and the two flags are written only through the table (<see cref="CharacterTable.SetDormant"/>,
/// <see cref="CharacterTable.Suspend"/>, <see cref="CharacterTable.Resume"/>), which writes the column too: from a tick's start to its end the
/// columns equal the rows. <see cref="NextTask"/> mirrors <see cref="CharacterHot.Task"/> of <see cref="CharacterTable.Next"/> (with <see cref="DeadTask"/>
/// for free/suspended slots) so task sweeps scan one byte a slot. Between ticks they are stale. Derived state: not saved or hashed.
/// </summary>
sealed class HotColumns
{
    /// <summary>
    /// Sentinel value stored in <see cref="_nextTask"/> for dead or suspended slots so task sweeps never match them.
    /// </summary>
    public const byte DeadTask = 0xFF;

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
    /// Each slot's <see cref="CharacterHot.Task"/> in <see cref="CharacterTable.Next"/>, or <see cref="DeadTask"/> when not alive.
    /// </summary>
    byte[] _nextTask = [];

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
    /// Each slot's current <see cref="CharacterTable.Next"/> task byte (<see cref="DeadTask"/> when not alive).
    /// </summary>
    public byte[] NextTask => _nextTask;

    /// <summary>
    /// Makes room for <paramref name="capacity"/> slots, as the table's rows have; a new slot is not alive.
    /// </summary>
    public void Resize(int capacity)
    {
        int oldLength = _nextTask.Length;
        Array.Resize(ref _x, capacity);
        Array.Resize(ref _y, capacity);
        Array.Resize(ref _z, capacity);
        Array.Resize(ref _alive, capacity);
        Array.Resize(ref _dormant, capacity);
        Array.Resize(ref _nextTask, capacity);
        if (capacity > oldLength) Array.Fill(_nextTask, DeadTask, oldLength, capacity - oldLength);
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
            _nextTask[i] = row.Alive ? row.Task : DeadTask;
        }
    }
}
