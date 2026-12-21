namespace Meitou.Simulation;

/// <summary>
/// The values of <see cref="CharacterCold"/> that the slot sweeps test first, one byte per slot (<see cref="ColdColumns"/>).
/// </summary>
enum ColdColumn
{
    /// <summary>
    /// <see cref="CharacterCold.IsPlayer"/>: 1 or 0.
    /// </summary>
    Player,
    /// <summary>
    /// <see cref="CharacterCold.InCombat"/>: 1 or 0.
    /// </summary>
    InCombat,
    /// <summary>
    /// <see cref="CharacterCold.Fleeing"/>: 1 or 0.
    /// </summary>
    Fleeing,
    /// <summary>
    /// Carried: <see cref="CharacterCold.CarriedBy"/> names someone, 1 or 0.
    /// </summary>
    Carried,
    /// <summary>
    /// Has a mind: <see cref="CharacterCold.Ai"/> is set, 1 or 0.
    /// </summary>
    Mind,
    /// <summary>
    /// <see cref="CharacterCold.SlaveState"/> itself.
    /// </summary>
    SlaveState,
    /// <summary>
    /// <see cref="CharacterCold.KidnapVictim"/>: 1 or 0.
    /// </summary>
    KidnapVictim,
    /// <summary>
    /// <see cref="CharacterCold.PickingLock"/> is set: 1 or 0.
    /// </summary>
    PickingLock,
    /// <summary>
    /// <see cref="CharacterCold.ForcingLock"/> is set: 1 or 0.
    /// </summary>
    ForcingLock,
    /// <summary>
    /// <see cref="CharacterCold.Bashing"/> is set: 1 or 0.
    /// </summary>
    Bashing,
    /// <summary>
    /// <see cref="CharacterCold.DoorJob"/> is set: 1 or 0.
    /// </summary>
    DoorJob,
    /// <summary>
    /// <see cref="CharacterCold.DoorWalk"/> is set: 1 or 0.
    /// </summary>
    DoorWalk,
    /// <summary>
    /// <see cref="CharacterCold.Shackles"/> is set: 1 or 0.
    /// </summary>
    Shackles,
    /// <summary>
    /// <see cref="CharacterCold.PickingUpItem"/> is set: 1 or 0.
    /// </summary>
    PickingUpItem,
    /// <summary>
    /// <see cref="CharacterCold.Mouth"/> holds an item, 1 or 0.
    /// </summary>
    Mouth,
    /// <summary>
    /// Has a turret post or gun state to check in the NPC gunner sweep. Players have a separate pass.
    /// </summary>
    Turret,
    /// <summary>
    /// Could count as a machine operator, including posted workers, haulers, town collectors/fillers, and pretend-users of training dummies.
    /// </summary>
    Operator,
    /// <summary>
    /// Carrying someone: <see cref="CharacterCold.Carrying"/> names someone, 1 or 0.
    /// </summary>
    Carrying,
    /// <summary>
    /// Pending non-lying <see cref="CharacterCold.BodyEvents"/>: 1 or 0.
    /// </summary>
    BodyEvent,
    /// <summary>
    /// Carries at least one light on <see cref="CharacterCold.Appearance"/>: 1 or 0.
    /// </summary>
    CarriedLight,
    /// <summary>
    /// Has an active <see cref="CharacterCold.BuildSite"/>: 1 or 0.
    /// </summary>
    BuildSite,
}

/// <summary>
/// The values of the <see cref="CharacterCold"/> records the slot sweeps test first, as columns beside the table (one byte array per
/// <see cref="ColdColumn"/>, by slot), so a sweep reads a byte a slot instead of fetching every record (docs/simulation.md "World model"). A record
/// is bound to its slot when the table takes it (<see cref="CharacterTable.Spawn"/>: its values are copied in) and unbound when the slot is freed
/// (<see cref="CharacterTable.Remove"/>: the slot's bytes become 0); while bound, the setters of those values write the slot's byte too, so a
/// column always equals the record of its slot, and a free slot reads 0. A setter writes only its own record's byte, so the parallel phases may
/// set their own characters' values. Derived state: not saved or hashed.
/// </summary>
sealed class ColdColumns
{
    #region Columns

    /// <summary>
    /// The number of columns.
    /// </summary>
    const int Count = (int)ColdColumn.BuildSite + 1;

    /// <summary>
    /// Each column's bytes, by <see cref="ColdColumn"/> and then by slot (made by the first <see cref="Resize"/>).
    /// </summary>
    readonly byte[][] _columns = new byte[Count][];

    /// <summary>
    /// Each slot's byte of <paramref name="column"/> (the whole array: the table hands out the used part).
    /// </summary>
    public byte[] Of(ColdColumn column) => _columns[(int)column];

    /// <summary>
    /// Makes room for <paramref name="capacity"/> slots, as the table's rows have; a new slot reads 0.
    /// </summary>
    public void Resize(int capacity)
    {
        for (int c = 0; c < Count; c++) Array.Resize(ref _columns[c], capacity);
    }

    #endregion

    #region Writes

    /// <summary>
    /// Copies every value of <paramref name="cold"/> into slot <paramref name="slot"/> (it has just been bound there).
    /// </summary>
    public void Write(int slot, CharacterCold cold)
    {
        for (int c = 0; c < Count; c++) _columns[c][slot] = ValueOf((ColdColumn)c, cold);
    }

    /// <summary>
    /// Writes the value of <paramref name="column"/> of <paramref name="cold"/>, bound in <paramref name="slot"/>, after its setter changed it.
    /// </summary>
    public void Write(ColdColumn column, int slot, CharacterCold cold) => _columns[(int)column][slot] = ValueOf(column, cold);

    /// <summary>
    /// Clears slot <paramref name="slot"/> in every column (it has been freed).
    /// </summary>
    public void Clear(int slot)
    {
        for (int c = 0; c < Count; c++) _columns[c][slot] = 0;
    }

    /// <summary>
    /// The byte <paramref name="column"/> holds for <paramref name="cold"/>: the one place each column's value is derived.
    /// </summary>
    static byte ValueOf(ColdColumn column, CharacterCold cold) => column switch
    {
        ColdColumn.Player => Bit(cold.IsPlayer),
        ColdColumn.InCombat => Bit(cold.InCombat),
        ColdColumn.Fleeing => Bit(cold.Fleeing),
        ColdColumn.Carried => Bit(!cold.CarriedBy.IsNone),
        ColdColumn.Mind => Bit(cold.Ai is not null),
        ColdColumn.SlaveState => cold.SlaveState,
        ColdColumn.KidnapVictim => Bit(cold.KidnapVictim),
        ColdColumn.PickingLock => Bit(cold.PickingLock is not null),
        ColdColumn.ForcingLock => Bit(cold.ForcingLock is not null),
        ColdColumn.Bashing => Bit(cold.Bashing is not null),
        ColdColumn.DoorJob => Bit(cold.DoorJob is not null),
        ColdColumn.DoorWalk => Bit(cold.DoorWalk is not null),
        ColdColumn.Shackles => Bit(cold.Shackles is not null),
        ColdColumn.PickingUpItem => Bit(cold.PickingUpItem is not null),
        ColdColumn.Mouth => Bit(cold.Mouth is not null),
        ColdColumn.Turret => Bit(cold.Gunning is not null || cold.TurretHand is not null || cold.ModGun is not null
            || cold.CarriedTurret is not null || cold.Ai is { Guard: not null } or { Behaviour: Ai.AiBehaviour.Turret }),
        ColdColumn.Operator => Bit(cold.OperateSite is not null || cold.HaulSite is not null
            || cold.Ai is { WorkPost: not null } or { WorkOperate: not null } or { CollectFrom: not null } or { FillTo: not null }
                or { PretendAt: not null }),
        ColdColumn.Carrying => Bit(!cold.Carrying.IsNone),
        ColdColumn.BodyEvent => Bit((cold.BodyEvents & ~Combat.BodyEvents.Lying) != 0),
        ColdColumn.CarriedLight => Bit(cold.Appearance is { Lights.Count: > 0 }),
        ColdColumn.BuildSite => Bit(cold.BuildSite is not null),
        _ => throw new ArgumentOutOfRangeException(nameof(column)),
    };

    /// <summary>
    /// 1 for true, 0 for false.
    /// </summary>
    static byte Bit(bool value) => value ? (byte)1 : (byte)0;

    #endregion
}

/// <summary>
/// The slots below the table's high-water mark whose byte in one <see cref="ColdColumn"/> is a value, ascending, for <c>foreach</c>
/// (<see cref="CharacterTable.Slots"/>). Each step reads the column as it is then, from the slot after the last one given, and the high-water mark
/// too: a sweep's body that sets the value of a later slot, frees one or adds a character sees the same slots a scan of every slot that tests the
/// value when it gets there would.
/// </summary>
struct ColdSlots
{
    /// <summary>
    /// The table walked.
    /// </summary>
    readonly CharacterTable _table;

    /// <summary>
    /// The column walked.
    /// </summary>
    readonly ColdColumn _column;

    /// <summary>
    /// The value looked for.
    /// </summary>
    readonly byte _value;

    /// <summary>
    /// The first slot not yet looked at.
    /// </summary>
    int _from;

    /// <summary>
    /// The walk of <paramref name="table"/>'s <paramref name="column"/> for <paramref name="value"/>.
    /// </summary>
    internal ColdSlots(CharacterTable table, ColdColumn column, byte value)
    {
        _table = table;
        _column = column;
        _value = value;
        Current = -1;
    }

    /// <summary>
    /// The slot given last.
    /// </summary>
    public int Current { get; private set; }

    /// <summary>
    /// The walk itself (<c>foreach</c>).
    /// </summary>
    public readonly ColdSlots GetEnumerator() => this;

    /// <summary>
    /// Moves to the next slot that holds the value; false at the high-water mark.
    /// </summary>
    public bool MoveNext()
    {
        var column = _table.ColumnOf(_column);
        int slot = _from;
        if (slot >= column.Length) return false;

        // Where most slots hold the value (the minds) the next one does: one byte's test. The search by words starts past one that does not.
        if (column[slot] != _value)
        {
            slot = ColumnBits.Next(column, slot + 1, _value);
            if (slot >= column.Length) return false;
        }

        Current = slot;
        _from = slot + 1;
        return true;
    }
}
