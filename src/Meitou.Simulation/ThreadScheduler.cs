using System.Collections.Concurrent;

namespace Meitou.Simulation;

/// <summary>
/// Runs tasks and parallel loops on dedicated threads at normal priority instead of the shared thread pool, so other pool work neither delays them
/// nor inherits their cores. Not below normal: a starved below-normal thread stalls every garbage collection (docs/engine.md "GC"). Nested loops
/// are safe, because a waiting loop runs queued items itself.
/// </summary>
sealed class ThreadScheduler : TaskScheduler, IDisposable
{
    /// <summary>
    /// The queued items waiting for a thread.
    /// </summary>
    readonly BlockingCollection<Task> _queue = [];

    /// <summary>
    /// The number of threads.
    /// </summary>
    readonly int _threads;

    /// <summary>
    /// Starts <paramref name="threads"/> background threads named <paramref name="name"/>-0 and up, each of which calls <paramref name="pin"/> (its
    /// cores, <see cref="Platform.LinuxAffinity"/>) and then runs the queued items until <see cref="Dispose"/> or the process's end.
    /// </summary>
    public ThreadScheduler(string name, int threads, Action pin)
    {
        _threads = threads;

        for (int i = 0; i < threads; i++)
            new Thread(() => Work(pin)) { IsBackground = true, Priority = ThreadPriority.Normal, Name = $"{name}-{i}" }.Start();
    }

    /// <summary>
    /// The most items that run at once.
    /// </summary>
    public override int MaximumConcurrencyLevel => _threads;

    /// <summary>
    /// Loop options on these threads with at most <paramref name="workers"/> items at once.
    /// </summary>
    public ParallelOptions Options(int workers) => new() { MaxDegreeOfParallelism = Math.Max(1, workers), TaskScheduler = this };

    /// <summary>
    /// Starts <paramref name="action"/> on one of the threads.
    /// </summary>
    public Task Run(Action action) => Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.DenyChildAttach, this);

    /// <summary>
    /// Lets the threads end once the queue is empty; nothing may be started after.
    /// </summary>
    public void Dispose() => _queue.CompleteAdding();

    /// <summary>
    /// A thread's loop: takes and runs queued items.
    /// </summary>
    void Work(Action pin)
    {
        pin();
        foreach (var task in _queue.GetConsumingEnumerable()) TryExecuteTask(task);
    }

    /// <summary>
    /// Queues <paramref name="task"/> for a thread.
    /// </summary>
    protected override void QueueTask(Task task) => _queue.Add(task);

    /// <summary>
    /// Runs <paramref name="task"/> on the calling thread: a loop's caller runs its first share itself, and a loop waiting for a queued share runs
    /// it rather than block (with every thread inside an outer loop, an inner loop would otherwise wait forever). A task taken off the
    /// queue later is then skipped, as it already ran.
    /// </summary>
    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => TryExecuteTask(task);

    /// <summary>
    /// The queued items, for the debugger.
    /// </summary>
    protected override IEnumerable<Task> GetScheduledTasks() => _queue.ToArray();
}
