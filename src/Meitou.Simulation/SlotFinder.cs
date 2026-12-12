namespace Meitou.Simulation;

/// <summary>
/// Finds the slots of the character table that pass a test, in slot order: a sweep of the slow world that looks at one flag of every character and
/// does its work for the few that have it. The test runs on the workers in blocks of slots (each test only reads), so a large table costs a
/// fraction of a serial scan, whose time goes to fetching each character's record; the caller then works the slots it was given serially, in
/// slot order, as the scan did. A small table (under <see cref="World.ParallelFromJobs"/> blocks) is tested on the calling thread: a hand-off to the
/// workers costs more than it saves.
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
        while (_blocks.Count < jobs) _blocks.Add([]);

        (_table, _test) = (table, test);
        world.ParallelFor(jobs, World.ParallelFromJobs, TestBlock);
        (_table, _test) = (null, null);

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

    #endregion
}
