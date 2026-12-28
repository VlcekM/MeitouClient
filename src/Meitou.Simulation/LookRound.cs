namespace Meitou.Simulation;

/// <summary>
/// A slow-world look that runs as a look round (<see cref="LookRound{T}"/>): what one character's turn proposes and how the proposal is
/// granted. A serial look takes the same two steps for each character in turn.
/// </summary>
/// <typeparam name="T">The proposal: what one character's look found.</typeparam>
internal interface IRoundLook<T> where T : struct
{
    /// <summary>
    /// The look of the character in <paramref name="slot"/> on a worker: it reads only state no proposal writes and writes only
    /// <paramref name="proposal"/> (cleared before the call).
    /// </summary>
    void Propose(World world, int slot, ref T proposal);

    /// <summary>
    /// Applies <paramref name="slot"/>'s proposal on the tick thread, in slot order.
    /// </summary>
    void Grant(World world, int slot, ref T proposal);
}

/// <summary>
/// A look round (docs/simulation.md "Look rounds"; <b>Engine</b>): the characters that take a turn of a slow-world look propose on the
/// workers, each reading only the state at the start of the pass and writing one proposal into its own entry; then the proposals are granted on the
/// tick thread in slot order. Proposals are made before any is granted whatever the thread count, so the result is the same at any count.
/// </summary>
/// <typeparam name="T">The proposal: what one character's look found.</typeparam>
/// <param name="slotsPerJob">Number of turns per worker job.</param>
/// <param name="parallelFrom">Minimum number of jobs to run on workers.</param>
/// <param name="independent">The finders return the same picks as a serial look. No proposal depends on an earlier grant.</param>
internal sealed class LookRound<T>(int slotsPerJob = 8, int parallelFrom = 2, bool independent = false) where T : struct
{
    #region Round

    /// <summary>
    /// Below this population keep single-player looks inline to avoid dispatching short passes.
    /// </summary>
    const int CrowdFrom = 1024;

    /// <summary>
    /// Turns per job. A round with a costly finder can fan out at fewer turns while keeping the same grant order.
    /// </summary>
    readonly int _slotsPerJob = slotsPerJob;

    /// <summary>
    /// Minimum job count at which <see cref="ProposeAll"/> fans out to the worker pool instead of running inline.
    /// </summary>
    readonly int _parallelFrom = parallelFrom;

    /// <summary>
    /// The slots that take a turn in the running round, ascending.
    /// </summary>
    readonly List<int> _turns = [];

    /// <summary>
    /// The proposals of the running round, by position in <see cref="_turns"/>.
    /// </summary>
    T[] _proposals = [];

    /// <summary>
    /// The world of the running fan-out (null outside one).
    /// </summary>
    World? _world;

    /// <summary>
    /// The look of the running fan-out (null outside one).
    /// </summary>
    IRoundLook<T>? _look;

    /// <summary>
    /// <see cref="ProposeBlock"/>, made once.
    /// </summary>
    Action<int>? _proposeBlock;

    /// <summary>
    /// Servers always use rounds. In single player only independent finders in large populations can share the work.
    /// </summary>
    public bool Applies(World world) =>
        world.Settings.Server is not null || independent && world.Settings.Threads > 1 && world.Characters.Count >= CrowdFrom;

    /// <summary>
    /// Starts gathering the turns of a round.
    /// </summary>
    public void Begin() => _turns.Clear();

    /// <summary>
    /// The character in <paramref name="slot"/> takes a turn in the round; slots are taken in ascending order.
    /// </summary>
    public void Take(int slot) => _turns.Add(slot);

    /// <summary>
    /// Runs the round: every turn's proposal on the workers (<see cref="IRoundLook{T}.Propose"/>, from <see cref="World.ParallelFromJobs"/> jobs;
    /// fewer on the tick thread), then every grant on the tick thread in slot order (<see cref="IRoundLook{T}.Grant"/>). A serial phase only: the
    /// worker pool is not reentrant, so a proposal calls nothing that fans out itself.
    /// </summary>
    public void Run(World world, IRoundLook<T> look)
    {
        if (!Applies(world))
        {
            foreach (int slot in _turns)
            {
                T proposal = default;
                look.Propose(world, slot, ref proposal);
                look.Grant(world, slot, ref proposal);
            }

            _turns.Clear();
            return;
        }

        int count = _turns.Count;
        if (_proposals.Length < count) _proposals = new T[Math.Max(count, _proposals.Length * 2)];
        Array.Clear(_proposals, 0, count);

        ProposeAll(world, look, count);

        for (int k = 0; k < count; k++) look.Grant(world, _turns[k], ref _proposals[k]);
        _turns.Clear();
    }

    /// <summary>
    /// Every turn's proposal, a job per <see cref="_slotsPerJob"/> turns.
    /// </summary>
    void ProposeAll(World world, IRoundLook<T> look, int count)
    {
        (_world, _look) = (world, look);
        try
        {
            world.ParallelFor((count + _slotsPerJob - 1) / _slotsPerJob, _parallelFrom, _proposeBlock ??= ProposeBlock);
        }
        finally
        {
            (_world, _look) = (null, null);
        }
    }

    /// <summary>
    /// Job <paramref name="job"/>: the proposals of its turns.
    /// </summary>
    void ProposeBlock(int job)
    {
        var (world, look) = (_world!, _look!);
        int end = Math.Min((job + 1) * _slotsPerJob, _turns.Count);
        for (int k = job * _slotsPerJob; k < end; k++) look.Propose(world, _turns[k], ref _proposals[k]);
    }

    #endregion
}
