namespace Meitou.Simulation;

/// <summary>
/// The slots worth testing for a search (<see cref="SlotFinder.Find(World, SlotGate, Func{CharacterTable, int, bool})"/>): those with any of the
/// <paramref name="Posture"/> bits, or with a value in the column <paramref name="First"/> or <paramref name="Second"/>.
/// </summary>
readonly record struct SlotGate(PostureBits Posture, ColdColumn? First = null, ColdColumn? Second = null)
{
    /// <summary>
    /// The slots from <paramref name="at"/> on that pass, one bit each, for the next <paramref name="count"/> slots (at most
    /// <see cref="ColumnBits.Word"/>).
    /// </summary>
    public ulong Bits(CharacterTable table, int at, int count)
    {
        ulong bits = ColumnBits.AnyBit(table.ColumnOf(ColdColumn.Posture).Slice(at, count), (byte)Posture);
        if (First is { } first) bits |= ColumnBits.NonZero(table.ColumnOf(first).Slice(at, count));
        if (Second is { } second) bits |= ColumnBits.NonZero(table.ColumnOf(second).Slice(at, count));

        return bits;
    }
}

/// <summary>
/// Finds the slots of the character table that pass a test, in slot order: a sweep of the slow world that looks at one flag of every character and
/// does its work for the few that have it. The test runs on the workers in blocks of slots (each test only reads), so a large table costs a
/// fraction of a serial scan, whose time goes to fetching each character's record; the caller then works the slots it was given serially, in
/// slot order, as the scan did. A small table (under <see cref="World.ParallelFromJobs"/> blocks) is tested on the calling thread: a hand-off to the
/// workers costs more than it saves. A test that first asks for a flag kept as a table column (<see cref="ColdColumn"/>) reads the column
/// instead, 64 slots a step, and tests only the slots that have the flag: a few thousand slots then cost less than the hand-off.
/// </summary>
internal sealed class SlotFinder
{
    #region State

    /// <summary>
    /// The slots one job tests.
    /// </summary>
    const int SlotsPerJob = 512;

    /// <summary>
    /// The slots each job found, by job.
    /// </summary>
    readonly List<List<int>> _blocks = [];

    /// <summary>
    /// The slots found, in slot order.
    /// </summary>
    readonly List<int> _found = [];

    /// <summary>
    /// The table of the running pass.
    /// </summary>
    CharacterTable? _table;

    /// <summary>
    /// The test of the running pass.
    /// </summary>
    Func<CharacterTable, int, bool>? _test;

    /// <summary>
    /// The slots whose column byte is set, ascending, for a pass with a column (<see cref="Find(World, ColdColumn, Func{CharacterTable, int, bool})"/>).
    /// </summary>
    readonly List<int> _hits = [];

    #endregion

    #region Find

    /// <summary>
    /// The slots below the table's high-water mark for which <paramref name="test"/> holds, ascending. The list is the finder's own: it is valid
    /// until the next call. The test reads the table and nothing else (serial phases; it may run on any thread).
    /// </summary>
    public IReadOnlyList<int> Find(World world, Func<CharacterTable, int, bool> test)
    {
        var table = world.Characters;
        int jobs = (table.HighWater + SlotsPerJob - 1) / SlotsPerJob;

        Run(world, jobs, test, TestBlock);
        return Gather(jobs);
    }

    /// <summary>
    /// <see cref="Find(World, Func{CharacterTable, int, bool})"/> for a test that holds only where <paramref name="column"/>'s byte is set (a flag
    /// the test asks for first): the column is read on the calling thread a <see cref="ColumnBits.Word"/> of slots at a time, and the test runs
    /// only on its hits, on the workers only when they are many. The same slots in the same order, provided the test implies the flag.
    /// </summary>
    public IReadOnlyList<int> Find(World world, ColdColumn column, Func<CharacterTable, int, bool> test)
    {
        CollectHits(world.Characters.ColumnOf(column));
        return FindInHits(world, test);
    }

    /// <summary>
    /// <see cref="Find(World, ColdColumn, Func{CharacterTable, int, bool})"/> for a test that holds only where <paramref name="gate"/> passes.
    /// </summary>
    public IReadOnlyList<int> Find(World world, SlotGate gate, Func<CharacterTable, int, bool> test)
    {
        CollectHits(world.Characters, gate);
        return FindInHits(world, test);
    }

    /// <summary>
    /// The slots of <see cref="_hits"/> that pass <paramref name="test"/>.
    /// </summary>
    List<int> FindInHits(World world, Func<CharacterTable, int, bool> test)
    {
        int jobs = (_hits.Count + SlotsPerJob - 1) / SlotsPerJob;

        Run(world, jobs, test, TestHits);
        return Gather(jobs);
    }

    /// <summary>
    /// Runs <paramref name="job"/> for <paramref name="jobs"/> jobs with <paramref name="test"/> as the pass's test.
    /// </summary>
    void Run(World world, int jobs, Func<CharacterTable, int, bool> test, Action<int> job)
    {
        while (_blocks.Count < jobs) _blocks.Add([]);

        (_table, _test) = (world.Characters, test);
        world.ParallelFor(jobs, World.ParallelFromJobs, job);
        (_table, _test) = (null, null);
    }

    /// <summary>
    /// The slots the first <paramref name="jobs"/> jobs found, in job order (slot order).
    /// </summary>
    List<int> Gather(int jobs)
    {
        _found.Clear();
        for (int j = 0; j < jobs; j++) _found.AddRange(_blocks[j]);

        return _found;
    }

    /// <summary>
    /// Job <paramref name="j"/>: the slots of its block that pass the test.
    /// </summary>
    void TestBlock(int j)
    {
        var table = _table!;
        var test = _test!;
        var block = _blocks[j];
        block.Clear();
        int end = Math.Min((j + 1) * SlotsPerJob, table.HighWater);
        for (int s = j * SlotsPerJob; s < end; s++)
        {
            if (test(table, s)) block.Add(s);
        }
    }

    /// <summary>
    /// Fills <see cref="_hits"/> with the slots whose byte of <paramref name="column"/> is set.
    /// </summary>
    void CollectHits(ReadOnlySpan<byte> column)
    {
        _hits.Clear();
        for (int at = 0; at < column.Length; at += ColumnBits.Word)
            AddHits(at, ColumnBits.NonZero(column.Slice(at, Math.Min(ColumnBits.Word, column.Length - at))));
    }

    /// <summary>
    /// Fills <see cref="_hits"/> with the slots <paramref name="gate"/> passes.
    /// </summary>
    void CollectHits(CharacterTable table, SlotGate gate)
    {
        _hits.Clear();
        for (int at = 0; at < table.HighWater; at += ColumnBits.Word)
            AddHits(at, gate.Bits(table, at, Math.Min(ColumnBits.Word, table.HighWater - at)));
    }

    /// <summary>
    /// Adds the slots of the set <paramref name="bits"/>, the first being slot <paramref name="at"/>, to <see cref="_hits"/>.
    /// </summary>
    void AddHits(int at, ulong bits)
    {
        for (; bits != 0; bits &= bits - 1) _hits.Add(at + System.Numerics.BitOperations.TrailingZeroCount(bits));
    }

    /// <summary>
    /// Job <paramref name="j"/> of a pass with a column: the hits of its block that pass the test.
    /// </summary>
    void TestHits(int j)
    {
        var table = _table!;
        var test = _test!;
        var block = _blocks[j];
        block.Clear();
        int end = Math.Min((j + 1) * SlotsPerJob, _hits.Count);
        for (int k = j * SlotsPerJob; k < end; k++)
        {
            if (test(table, _hits[k])) block.Add(_hits[k]);
        }
    }

    #endregion
}
