using System.Collections.Concurrent;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Where the world view's streaming work runs (file reads, decodes, layout): a few dedicated threads at normal priority, below the render thread
/// and its job threads (above normal), so a burst of decoding never takes the render thread's time slices (frames of 40 ms and more when the
/// render thread was at normal priority too). Not below normal: a starved below-normal thread stalls every garbage collection, which waits for
/// each thread running managed code to stop (docs/engine.md "GC").
/// </summary>
public static class BackgroundWork
{
    /// <summary>
    /// The task scheduler behind <see cref="Run{T}(Func{T})"/>: a fixed set of background threads that take queued jobs, urgent ones first.
    /// </summary>
    sealed class Scheduler : TaskScheduler
    {
        /// <summary>
        /// Synchronizes access to the pending task queues.
        /// </summary>
        readonly object _gate = new();

        /// <summary>
        /// The jobs waiting for a thread: the ordinary ones and the urgent ones (<see cref="RunUrgent"/>).
        /// </summary>
        readonly Queue<Task> _queue = [], _urgent = [];

        /// <summary>
        /// The jobs running on a thread now.
        /// </summary>
        int _running;

        /// <summary>
        /// Jobs waiting for a thread (urgent, other) and running on one now.
        /// </summary>
        public (int Urgent, int Queued, int Running) Load
        {
            get
            {
                lock (_gate)
                    return (_urgent.Count, _queue.Count, Volatile.Read(ref _running));
            }
        }

        /// <summary>
        /// Starts <paramref name="threads"/> background threads that run the queued jobs until the process ends.
        /// </summary>
        public Scheduler(int threads)
        {
            // A free thread takes the oldest urgent job first, then the oldest ordinary one.
            for (int i = 0; i < threads; i++)
            {
                new Thread(() =>
                {
                    while (true)
                    {
                        Task task;
                        lock (_gate)
                        {
                            while (_urgent.Count == 0 && _queue.Count == 0)
                                Monitor.Wait(_gate);

                            task = _urgent.Count > 0 ? _urgent.Dequeue() : _queue.Dequeue();
                        }

                        Interlocked.Increment(ref _running);
                        try
                        {
                            TryExecuteTask(task);
                        }
                        finally
                        {
                            Interlocked.Decrement(ref _running);
                        }
                    }
                })
                { IsBackground = true, Priority = ThreadPriority.Normal, Name = $"meitou-stream-{i}" }.Start();
            }
        }

        protected override void QueueTask(Task task)
        {
            lock (_gate)
            {
                (task.AsyncState is UrgentMark ? _urgent : _queue).Enqueue(task);
                Monitor.Pulse(_gate);
            }
        }

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

        protected override IEnumerable<Task> GetScheduledTasks()
        {
            lock (_gate)
                return [.. _urgent, .. _queue];
        }

        /// <inheritdoc/>
        public override int MaximumConcurrencyLevel => Math.Max(2, Environment.ProcessorCount - 3);
    }

    /// <summary>
    /// The state object that marks a job as urgent (<see cref="RunUrgent"/>).
    /// </summary>
    sealed class UrgentMark;

    /// <summary>
    /// The mark <see cref="RunUrgent"/> passes as a job's state so the scheduler queues it ahead of the others.
    /// </summary>
    static readonly UrgentMark Urgent = new();

    /// <summary>
    /// The streaming threads.
    /// </summary>
    public static readonly int Threads = Math.Max(2, Environment.ProcessorCount - 3);

    /// <summary>
    /// The one scheduler every streaming job runs on, with <see cref="Threads"/> threads.
    /// </summary>
    static readonly Scheduler WorkScheduler = new(Threads);

    /// <summary>
    /// The queue, for the loading log: jobs waiting (urgent, other) and running.
    /// </summary>
    public static string Describe() =>
        WorkScheduler.Load is var (urgent, queued, running) ? $"{running}/{Threads} running, {urgent} urgent and {queued} queued" : "";

    /// <summary>
    /// Queues <paramref name="work"/> on the streaming threads behind the jobs already waiting; the task completes with its result.
    /// </summary>
    public static Task<T> Run<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.None, WorkScheduler);

    /// <summary>
    /// Like <see cref="Run{T}(Func{T})"/>, but ahead of every job that is not urgent: for work whose lateness shows near the camera
    /// (the foliage's whole zone layouts), which otherwise waited behind a burst of grass pages and texture decodes.
    /// </summary>
    public static Task<T> RunUrgent<T>(Func<T> work) =>
        Task.Factory.StartNew(_ => work(), Urgent, CancellationToken.None, TaskCreationOptions.None, WorkScheduler);

    /// <summary>
    /// Queues <paramref name="work"/> on the streaming threads behind the jobs already waiting.
    /// </summary>
    public static Task Run(Action work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.None, WorkScheduler);

    /// <summary>
    /// Writes <paramref name="line"/> to the output from a streaming thread, for a line the render thread logs in the middle of a frame. Observed
    /// (Windows, the shark-flyby benchmark, a timer round the line): the material cache's resize line took 10 to 16 ms on the render thread in
    /// most resizes, 1.5 to 4 ms in the others.
    /// </summary>
    public static void Log(string line) => Run(() => Console.WriteLine(line));
}