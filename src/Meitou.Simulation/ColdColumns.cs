namespace Meitou.Simulation;

/// <summary>
/// Bitmask stored in <see cref="ColdColumn.Posture"/> for fast SIMD sweeps over downed, dead, prone, unreported-death and limb-collapsed slots.
/// </summary>
[Flags]
enum PostureBits : byte
{
    /// <summary>
    /// No medical state (or free slot).
    /// </summary>
    None = 0,
    /// <summary>
    /// <see cref="CharacterCold.Medical"/> is non-null.
    /// </summary>
    HasMedical = 1 << 0,
    /// <summary>
    /// <see cref="Bodies.MedicalState.Dead"/> is true.
    /// </summary>
    Dead = 1 << 1,
    /// <summary>
    /// <see cref="Bodies.MedicalState.Unconscious"/> is true.
    /// </summary>
    Unconscious = 1 << 2,
    /// <summary>
    /// <see cref="Bodies.MedicalState.StayingLow"/> is true.
    /// </summary>
    StayingLow = 1 << 3,
    /// <summary>
    /// <see cref="Bodies.MedicalState.DeathUnreported"/> is true.
    /// </summary>
    DeathUnreported = 1 << 4,
    /// <summary>
    /// At least one collapsible limb part is currently down (<c>IsDown</c> or leg-down/stump/crushed) for ragdoll/crawl sweeps.
    /// </summary>
    LimbDown = 1 << 5,
    /// <summary>
    /// Knocked out or dead (<see cref="Dead"/> | <see cref="Unconscious"/>).
    /// </summary>
    Incapacitated = Dead | Unconscious,
    /// <summary>
    /// Down, prone or has a collapsed limb (<see cref="Dead"/> | <see cref="Unconscious"/> | <see cref="StayingLow"/> | <see cref="LimbDown"/>).
    /// </summary>
    AnyDown = Dead | Unconscious | StayingLow | LimbDown,
}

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
    /// A mind waiting for a town ditch or fetch errand.
    /// </summary>
    TownRequest,
    /// <summary>
    /// Rescue or forage candidate before checking the medical posture and the live task claims.
    /// </summary>
    FreeBody,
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
    /// Has someone to lift, loot or knock out: <see cref="CharacterCold.CarryTarget"/> names someone, 1 or 0 (it may be left from an old task).
    /// </summary>
    CarryTarget,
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
    /// <summary>
    /// Medical posture bitmask (<see cref="PostureBits"/>): down, dead, staying low, unreported death, collapsed limb.
    /// </summary>
    Posture,
    /// <summary>
    /// Has died: <see cref="CharacterCold.DiedTick"/> is set, 1 or 0.
    /// </summary>
    Died,
    /// <summary>
    /// <see cref="CharacterCold.InSomething"/> cast to byte (0 = None).
    /// </summary>
    Held,
    /// <summary>
    /// Active cage interaction: <see cref="CharacterCold.Freeing"/> or <see cref="CharacterCold.EnteringCage"/> is set, 1 or 0.
    /// </summary>
    CageWork,
    /// <summary>
    /// Has a seat pose clip (<see cref="Ai.AiMind.SitClip"/> is non-null): 1 or 0.
    /// </summary>
    Sitting,
    /// <summary>
    /// Replica remote ragdoll shadow (<see cref="CharacterCold.Remote"/> is non-null): 1 or 0.
    /// </summary>
    RemoteRagdoll,
    /// <summary>
    /// Health changed (or slot bound) since <see cref="Bodies.HealthObservers.Tell"/> last inspected this slot: 1 or 0.
    /// </summary>
    HealthDirty,
    /// <summary>
    /// Observed state changed (or slot bound) since <see cref="CharacterStateObservers.Tell"/> last inspected this slot: 1 or 0.
    /// </summary>
    StateDirty,
    /// <summary>
    /// <see cref="Ai.FollowMe"/> inputs (goal, running task, or task byte) changed since the last <see cref="Ai.FollowMe.Stamp"/>: 1 or 0.
    /// </summary>
    FollowMeDirty,
    /// <summary>
    /// <see cref="CharacterCold.Orders"/> has <see cref="Player.CharacterOrders.Sneak"/> set: 1 or 0.
    /// </summary>
    Sneaking,
    /// <summary>
    /// Has a patrol goal or a patrol order at the front of the queue (<see cref="CharacterCold.Patrols"/>).
    /// </summary>
    Patrol,
    /// <summary>
    /// A queued or held order, or an NPC routine that may have to resume even without a new chooser row.
    /// </summary>
    Order,
    /// <summary>
    /// A possible off-turn decision independent of the order queue. The chooser also checks scheduled turns and <see cref="Order"/>.
    /// </summary>
    OffTurn,
    /// <summary>
    /// Character has a pending impulse, slide, remote or saved ragdoll, or active parts in <see cref="CharacterCold.RagdollView"/>. A proxy server
    /// has no limb bodies, so the last published parts keep the slot in the sweep until it can publish the recovery.
    /// </summary>
    RagdollInput,
}

/// <summary>
/// The values of the <see cref="CharacterCold"/> records the slot sweeps test first, as columns beside the table (one byte array per
/// <see cref="ColdColumn"/>, plus integer columns for faction and squad, by slot), so a sweep reads a byte a slot instead of fetching every record
/// (docs/simulation.md "World model"). A record is bound to its slot when the table takes it (<see cref="CharacterTable.Spawn"/>: its values are
/// copied in) and unbound when the slot is freed (<see cref="CharacterTable.Remove"/>: the slot's bytes become 0); while bound, the setters of those
/// values write the slot's byte too, so a column always equals the record of its slot, and a free slot reads 0. A setter writes only its own record's
/// byte, so the parallel phases may set their own characters' values. Derived state: not saved or hashed.
/// </summary>
sealed class ColdColumns
{
    #region Columns

    /// <summary>
    /// The number of byte columns.
    /// </summary>
    const int Count = (int)ColdColumn.RagdollInput + 1;

    /// <summary>
    /// Each column's bytes, by <see cref="ColdColumn"/> and then by slot (made by the first <see cref="Resize"/>).
    /// </summary>
    readonly byte[][] _columns = new byte[Count][];

    /// <summary>
    /// Each slot's <see cref="CharacterCold.Faction"/> (-1 for free slots).
    /// </summary>
    int[] _faction = [];

    /// <summary>
    /// Each slot's <see cref="CharacterCold.SquadId"/> (-1 for free slots or squadless characters).
    /// </summary>
    int[] _squad = [];

    /// <summary>
    /// Monotonic counter incremented whenever a bound character transitions to dead (thread-safe for parallel phases).
    /// </summary>
    long _deaths;

    /// <summary>
    /// Monotonic counter incremented whenever a bound character transitions to dead.
    /// </summary>
    public long Deaths => Volatile.Read(ref _deaths);

    /// <summary>
    /// Records a character death transition.
    /// </summary>
    public void NoteDeath() => Interlocked.Increment(ref _deaths);

    /// <summary>
    /// Each slot's byte of <paramref name="column"/> (the whole array: the table hands out the used part).
    /// </summary>
    public byte[] Of(ColdColumn column) => _columns[(int)column];

    /// <summary>
    /// Each slot's faction id (the whole array: the table hands out the used part).
    /// </summary>
    public int[] Faction => _faction;

    /// <summary>
    /// Each slot's squad id (the whole array: the table hands out the used part).
    /// </summary>
    public int[] Squad => _squad;

    /// <summary>
    /// Makes room for <paramref name="capacity"/> slots, as the table's rows have; a new slot reads 0 (and -1 for faction/squad).
    /// </summary>
    public void Resize(int capacity)
    {
        int oldLength = _faction.Length;
        for (int c = 0; c < Count; c++) Array.Resize(ref _columns[c], capacity);
        Array.Resize(ref _faction, capacity);
        Array.Resize(ref _squad, capacity);
        if (capacity > oldLength)
        {
            Array.Fill(_faction, -1, oldLength, capacity - oldLength);
            Array.Fill(_squad, -1, oldLength, capacity - oldLength);
        }
    }

    #endregion

    #region Writes

    /// <summary>
    /// Copies every value of <paramref name="cold"/> into slot <paramref name="slot"/> (it has just been bound there).
    /// </summary>
    public void Write(int slot, CharacterCold cold)
    {
        for (int c = 0; c < Count; c++) _columns[c][slot] = ValueOf((ColdColumn)c, cold);
        _faction[slot] = cold.Faction;
        _squad[slot] = cold.SquadId;
    }

    /// <summary>
    /// Writes the value of <paramref name="column"/> of <paramref name="cold"/>, bound in <paramref name="slot"/>, after its setter changed it.
    /// </summary>
    public void Write(ColdColumn column, int slot, CharacterCold cold) => _columns[(int)column][slot] = ValueOf(column, cold);

    /// <summary>
    /// Writes a direct byte value into <paramref name="column"/> for <paramref name="slot"/>.
    /// </summary>
    public void SetByte(ColdColumn column, int slot, byte value) => _columns[(int)column][slot] = value;

    /// <summary>
    /// Writes <paramref name="faction"/> into the faction column for <paramref name="slot"/>.
    /// </summary>
    public void WriteFaction(int slot, int faction) => _faction[slot] = faction;

    /// <summary>
    /// Writes <paramref name="squad"/> into the squad column for <paramref name="slot"/>.
    /// </summary>
    public void WriteSquad(int slot, int squad) => _squad[slot] = squad;

    /// <summary>
    /// Clears slot <paramref name="slot"/> in every column (it has been freed).
    /// </summary>
    public void Clear(int slot)
    {
        for (int c = 0; c < Count; c++) _columns[c][slot] = 0;
        _faction[slot] = -1;
        _squad[slot] = -1;
    }

    /// <summary>
    /// Computes the <see cref="PostureBits"/> byte for <paramref name="medical"/>.
    /// </summary>
    internal static byte PostureOf(Bodies.MedicalState? medical)
    {
        if (medical is null) return 0;

        byte bits = (byte)PostureBits.HasMedical;
        if (medical.Dead) bits |= (byte)PostureBits.Dead;
        if (medical.Unconscious) bits |= (byte)PostureBits.Unconscious;
        if (medical.StayingLow) bits |= (byte)PostureBits.StayingLow;
        if (medical.DeathUnreported) bits |= (byte)PostureBits.DeathUnreported;
        if (medical.HasAnyLimbDown) bits |= (byte)PostureBits.LimbDown;
        return bits;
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
        ColdColumn.TownRequest => Bit(cold.Ai is { DitchRequest: true } or { FetchRequest: true }),
        ColdColumn.FreeBody => (byte)Carrying.CarrySystem.FreeBodyOf(cold),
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
        ColdColumn.CarryTarget => Bit(!cold.CarryTarget.IsNone),
        ColdColumn.BodyEvent => Bit((cold.BodyEvents & ~Combat.BodyEvents.Lying) != 0),
        ColdColumn.CarriedLight => Bit(cold.Appearance is { Lights.Count: > 0 }),
        ColdColumn.BuildSite => Bit(cold.BuildSite is not null),
        ColdColumn.Posture => PostureOf(cold.Medical),
        ColdColumn.Died => cold.DiedTick >= 0 ? (byte)1 : (byte)0,
        ColdColumn.Held => (byte)cold.InSomething,
        ColdColumn.CageWork => Bit(!cold.Freeing.IsNone || cold.EnteringCage is not null),
        ColdColumn.Sitting => Bit(cold.Ai is { SitClip: not null }),
        ColdColumn.RemoteRagdoll => Bit(cold.Remote is not null),
        ColdColumn.HealthDirty => 1,
        ColdColumn.StateDirty => 1,
        ColdColumn.FollowMeDirty => 1,
        ColdColumn.Sneaking => Bit((cold.Orders & Player.CharacterOrders.Sneak) != 0),
        ColdColumn.Patrol => Bit(cold.Patrols),
        ColdColumn.Order => Bit(Ai.OrderStep.HoldDue(cold)),
        ColdColumn.OffTurn => Bit(Ai.DecisionSystem.MayAskOffTurn(cold)),
        ColdColumn.RagdollInput => Bit(cold.Blow is not null || cold.Strike is not null || cold.Launch is not null
            || cold.Slide != System.Numerics.Vector3.Zero || cold.Remote is not null || cold.Save?.Ragdoll is not null
            || cold.RagdollView is { Parts: not Ragdolls.RagdollPart.None }),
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

/// <summary>
/// The slots below the table's high-water mark whose byte in one <see cref="ColdColumn"/> has any bit of a mask set (or matches a masked value),
/// ascending, for <c>foreach</c>.
/// </summary>
struct ColdBitSlots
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
    /// The bitmask applied to each slot's byte.
    /// </summary>
    readonly byte _mask;

    /// <summary>
    /// The expected masked value when <see cref="_anyBit"/> is false.
    /// </summary>
    readonly byte _expected;

    /// <summary>
    /// True to test <c>(b &amp; mask) != 0</c>, false to test <c>(b &amp; mask) == expected</c>.
    /// </summary>
    readonly bool _anyBit;

    /// <summary>
    /// The first slot not yet looked at.
    /// </summary>
    int _from;

    /// <summary>
    /// Walks slots where <c>(column[slot] &amp; mask) != 0</c> (when <paramref name="anyBit"/> is true) or <c>== expected</c>.
    /// </summary>
    internal ColdBitSlots(CharacterTable table, ColdColumn column, byte mask, byte expected, bool anyBit)
    {
        _table = table;
        _column = column;
        _mask = mask;
        _expected = expected;
        _anyBit = anyBit;
        Current = -1;
    }

    /// <summary>
    /// The slot given last.
    /// </summary>
    public int Current { get; private set; }

    /// <summary>
    /// The walk itself (<c>foreach</c>).
    /// </summary>
    public readonly ColdBitSlots GetEnumerator() => this;

    /// <summary>
    /// Moves to the next matching slot; false at the high-water mark.
    /// </summary>
    public bool MoveNext()
    {
        var column = _table.ColumnOf(_column);
        int slot = _from;
        if (slot >= column.Length) return false;

        if (_anyBit)
        {
            if ((column[slot] & _mask) == 0)
            {
                slot = ColumnBits.NextAnyBit(column, slot + 1, _mask);
                if (slot >= column.Length) return false;
            }
        }
        else if ((column[slot] & _mask) != _expected)
        {
            slot = ColumnBits.NextMaskEqual(column, slot + 1, _mask, _expected);
            if (slot >= column.Length) return false;
        }

        Current = slot;
        _from = slot + 1;
        return true;
    }
}

/// <summary>
/// The slots below the table's high-water mark whose <see cref="CharacterHot.Task"/> in <see cref="CharacterTable.Next"/> equals a task, ascending,
/// for <c>foreach</c> (<see cref="CharacterTable.TaskSlots"/>).
/// </summary>
struct TaskSlots
{
    /// <summary>
    /// The table walked.
    /// </summary>
    readonly CharacterTable _table;

    /// <summary>
    /// The task byte looked for.
    /// </summary>
    readonly byte _task;

    /// <summary>
    /// The first slot not yet looked at.
    /// </summary>
    int _from;

    /// <summary>
    /// Walks living slots whose next task equals <paramref name="task"/>.
    /// </summary>
    internal TaskSlots(CharacterTable table, byte task)
    {
        _table = table;
        _task = task;
        Current = -1;
    }

    /// <summary>
    /// The slot given last.
    /// </summary>
    public int Current { get; private set; }

    /// <summary>
    /// The walk itself (<c>foreach</c>).
    /// </summary>
    public readonly TaskSlots GetEnumerator() => this;

    /// <summary>
    /// Moves to the next slot with the task; false at the high-water mark.
    /// </summary>
    public bool MoveNext()
    {
        var column = _table.NextTaskColumn;
        int slot = _from;
        if (slot >= column.Length) return false;

        if (column[slot] != _task)
        {
            slot = ColumnBits.Next(column, slot + 1, _task);
            if (slot >= column.Length) return false;
        }

        Current = slot;
        _from = slot + 1;
        return true;
    }
}

/// <summary>
/// Allocation-free walk of the living character slots whose <see cref="CharacterTable.Next"/> task equals either of two tasks, in ascending order
/// (<see cref="CharacterTable.TaskSlots(Movement.CharacterTask, Movement.CharacterTask)"/>).
/// </summary>
struct TwoTaskSlots
{
    /// <summary>
    /// The table walked.
    /// </summary>
    readonly CharacterTable _table;

    /// <summary>
    /// First task byte looked for.
    /// </summary>
    readonly byte _first;

    /// <summary>
    /// Second task byte looked for.
    /// </summary>
    readonly byte _second;

    /// <summary>
    /// The first slot not yet looked at.
    /// </summary>
    int _from;

    /// <summary>
    /// Walks living slots whose next task equals <paramref name="first"/> or <paramref name="second"/>.
    /// </summary>
    internal TwoTaskSlots(CharacterTable table, byte first, byte second)
    {
        _table = table;
        _first = first;
        _second = second;
        Current = -1;
    }

    /// <summary>
    /// The slot given last.
    /// </summary>
    public int Current { get; private set; }

    /// <summary>
    /// The walk itself (<c>foreach</c>).
    /// </summary>
    public readonly TwoTaskSlots GetEnumerator() => this;

    /// <summary>
    /// Moves to the next slot with either task; false at the high-water mark.
    /// </summary>
    public bool MoveNext()
    {
        var column = _table.NextTaskColumn;
        int slot = _from;
        if (slot >= column.Length) return false;

        int rel = column[slot..].IndexOfAny(_first, _second);
        if (rel < 0) return false;

        slot += rel;
        Current = slot;
        _from = slot + 1;
        return true;
    }
}
