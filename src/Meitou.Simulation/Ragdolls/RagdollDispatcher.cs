using BepuUtilities;
using BepuUtilities.Memory;

namespace Meitou.Simulation.Ragdolls;

/// <summary>
/// Runs Bepu's parallel stages on the world's dedicated workers. The physics step runs in the serial part of slow world, outside any pool job.
/// </summary>
internal sealed class RagdollDispatcher : IThreadDispatcher, IDisposable
{
    /// <summary>
    /// The world lending its workers for this step, cleared when the final stage has joined.
    /// </summary>
    World? _world;

    /// <summary>
    /// One memory pool per solver index. Bepu's pair cache can retain their buffers even over single-threaded steps.
    /// </summary>
    readonly List<BufferPool> _pools = [];

    /// <summary>
    /// The caller and its dedicated helpers. All must be able to run concurrently for the solver's barriers.
    /// </summary>
    public int ThreadCount => _world!.Settings.Threads;

    /// <summary>
    /// A solver index is exclusive for this dispatch, whichever thread takes it.
    /// </summary>
    public BufferPool GetThreadMemoryPool(int workerIndex) => _pools[workerIndex];

    /// <summary>
    /// Hands out each requested index once and waits for every callback before the next stage.
    /// </summary>
    public void DispatchWorkers(Action<int> workerBody, int maximumWorkerCount = int.MaxValue) =>
        _world!.ParallelFor(Math.Min(ThreadCount, maximumWorkerCount), workerBody);

    /// <summary>
    /// Keeps helpers warm between physics stages. A server already runs the whole slow world in a burst.
    /// </summary>
    public void Step(World world, RagdollPhysics physics, float dt)
    {
        if (_world is not null) throw new InvalidOperationException();

        // Same 16 KiB blocks as Bepu's default dispatcher. Only grow the table while no workers are using it.
        while (_pools.Count < world.Settings.Threads) _pools.Add(new BufferPool(16 * 1024));

        _world = world;
        bool burst = world.Settings.Server is null;
        if (burst) world.BeginWorkerBurst();
        try
        {
            physics.Step(dt, this);
        }
        finally
        {
            if (burst) world.EndWorkerBurst();
            _world = null;
        }
    }

    /// <summary>
    /// Releases the worker buffers after the physics scene has released its pair cache.
    /// </summary>
    public void Dispose()
    {
        foreach (var pool in _pools) pool.Clear();
    }
}
