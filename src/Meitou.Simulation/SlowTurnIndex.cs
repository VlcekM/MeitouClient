namespace Meitou.Simulation;

/// <summary>
/// Share turns across systems without freezing eligibility. Only cadence is fixed at this point in the tick.
/// </summary>
internal sealed class SlowTurnIndex
{
    /// <summary>
    /// Number of slots per job, as in SlotFinder.
    /// </summary>
    const int Block = 512;

    /// <summary>
    /// Reusable results for a sweep period.
    /// </summary>
    sealed class Sweep(int every)
    {
        /// <summary>
        /// Ticks between turns.
        /// </summary>
        public readonly int Every = every;

        /// <summary>
        /// Ordered slots for the consumers on the tick thread.
        /// </summary>
        public readonly List<int> Slots = [];

        /// <summary>
        /// Each job owns a separate list.
        /// </summary>
        public readonly List<List<int>> Blocks = [];

        /// <summary>
        /// Last tick that requested the period. Preparing a sweep alone does not keep it active.
        /// </summary>
        public long Requested = -1;

        /// <summary>
        /// Tick covered by Slots.
        /// </summary>
        public long Tick = -1;

        /// <summary>
        /// Upper bound already covered.
        /// </summary>
        public int Size;
    }

    /// <summary>
    /// Periods seen by this world.
    /// </summary>
    readonly Dictionary<int, Sweep> _periods = [];

    /// <summary>
    /// Periods used last tick, batched into one worker dispatch.
    /// </summary>
    readonly List<Sweep> _active = [];

    /// <summary>
    /// World read by the jobs.
    /// </summary>
    World? _world;

    /// <summary>
    /// Jobs per period in the current dispatch.
    /// </summary>
    int _blocks;

    /// <summary>
    /// Precompute only when enough work is available to share the hand-off.
    /// </summary>
    public bool Prepare(World world)
    {
        int count = world.Characters.HighWater;
        _blocks = (count + Block - 1) / Block;
        _active.Clear();
        foreach (var sweep in _periods.Values)
            if (sweep.Requested == world.Tick - 1) _active.Add(sweep);

        int jobs = _active.Count * _blocks;
        if (jobs < World.ParallelFromJobs) return false;

        foreach (var sweep in _active)
            while (sweep.Blocks.Count < _blocks) sweep.Blocks.Add([]);

        _world = world;
        world.ParallelFor(jobs, Find);
        _world = null;

        foreach (var sweep in _active)
        {
            sweep.Slots.Clear();
            for (int i = 0; i < _blocks; i++) sweep.Slots.AddRange(sweep.Blocks[i]);
            sweep.Tick = world.Tick;
            sweep.Size = count;
        }

        return true;
    }

    /// <summary>
    /// One block of one period. The join above restores slot order.
    /// </summary>
    void Find(int job)
    {
        var world = _world!;
        var sweep = _active[job / _blocks];
        int block = job % _blocks;
        var slots = sweep.Blocks[block];
        slots.Clear();
        Append(world, sweep.Every, block * Block, Math.Min((block + 1) * Block, world.Characters.HighWater), slots);
    }

    /// <summary>
    /// Fill a new period on demand and include slots added since preparation.
    /// </summary>
    public List<int> For(World world, int every)
    {
        if (!_periods.TryGetValue(every, out var sweep)) _periods.Add(every, sweep = new Sweep(every));

        int count = world.Characters.HighWater;
        if (sweep.Tick != world.Tick || sweep.Size > count)
        {
            sweep.Slots.Clear();
            sweep.Size = 0;
        }

        Append(world, every, sweep.Size, count, sweep.Slots);
        sweep.Requested = world.Tick;
        sweep.Tick = world.Tick;
        sweep.Size = count;
        return sweep.Slots;
    }

    /// <summary>
    /// Keep empty slots too, so consumers can discard stale picks.
    /// </summary>
    static void Append(World world, int every, int start, int end, List<int> slots)
    {
        for (int i = start; i < end; i++)
            if (world.Turn(i, every)) slots.Add(i);
    }
}
