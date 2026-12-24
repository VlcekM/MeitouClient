using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Meitou.Simulation;

/// <summary>
/// Dedicated worker threads for the tick's parallel phases (docs/simulation.md, "Threading"). <see cref="ForEach"/> hands out the
/// numbers 0..count-1, each exactly once, to whichever thread is free (the caller and the helpers) and returns when all are done, so a phase is a
/// barrier. Which thread takes which number is not fixed, so the body must write only what belongs to its number: then the thread count never
/// changes a result. One thread means no helpers at all: the caller runs everything.
/// </summary>
public sealed class WorkerPool : IDisposable
{
    /// <summary>
    /// One <see cref="ForEach"/> call: its body, its numbers and how far they got. Each call has its own, so a helper still on an old one never
    /// touches the next.
    /// </summary>
    sealed class Job(Action<int> body, int count)
    {
        /// <summary>
        /// The body run for each number.
        /// </summary>
        public readonly Action<int> Body = body;
        /// <summary>
        /// How many numbers the job has.
        /// </summary>
        public readonly int Count = count;
        /// <summary>
        /// The next number to hand out.
        /// </summary>
        public int Next;
        /// <summary>
        /// How many numbers have finished (run, skipped after a failure, or failed).
        /// </summary>
        public int Done;
        /// <summary>
        /// 1 once the caller is about to park on <see cref="_callerWake"/>: the thread finishing the last number then sets it.
        /// </summary>
        public int CallerParked;
        /// <summary>
        /// Whether a helper has taken the job up (<see cref="Publish"/>).
        /// </summary>
        public volatile bool Helped;
        /// <summary>
        /// The first failure; the numbers after it are skipped.
        /// </summary>
        public ExceptionDispatchInfo? Failure;

        /// <summary>
        /// Whether a helper that last ran <paramref name="last"/> has numbers to take here.
        /// </summary>
        public bool Offers(Job last) => this != last && Volatile.Read(ref Next) < Count;
    }

    /// <summary>
    /// One helper thread's parking: each has its own signal, so a job wakes only the helpers it has numbers for (<see cref="WakeFor"/>), with no
    /// shared lock to pass through.
    /// </summary>
    sealed class Helper
    {
        /// <summary>
        /// Wakes the helper when parked. No spinning of its own: the helper spun already (see <see cref="SpinIterations"/>).
        /// </summary>
        public readonly ManualResetEventSlim Wake = new(false, 0);
        /// <summary>
        /// 1 while the helper is parked on <see cref="Wake"/> or about to be: whoever publishes a job then sets it.
        /// </summary>
        public int Parked;
    }

    /// <summary>
    /// The job published between calls: it has no numbers.
    /// </summary>
    static readonly Job IdleJob = new(_ => { }, 0);

    /// <summary>
    /// How long an idle helper spins for the next job before it parks: tick phases follow each other within microseconds, and waking a parked
    /// thread costs far more; kept short so idle workers release cores and shared cache quickly.
    /// </summary>
    static readonly long HelperSpinTicks = Stopwatch.Frequency / 50_000;

    /// <summary>
    /// How long an idle helper spins for the next job inside a burst (<see cref="BeginBurst"/>): long enough to span back-to-back microsecond
    /// barriers without burning cores between longer serial gaps.
    /// </summary>
    static readonly long BurstSpinTicks = Stopwatch.Frequency / 10_000;

    /// <summary>
    /// How long the first helper spins for the next job while the pool is warm (<see cref="Warm"/>): long enough for most of a tick's serial gaps.
    /// </summary>
    static readonly long WarmSpinTicks = Stopwatch.Frequency / 1_000;

    /// <summary>
    /// How long the caller spins for the helpers' last numbers before it parks.
    /// </summary>
    static readonly long CallerSpinTicks = Stopwatch.Frequency / 20_000;

    /// <summary>
    /// The parked helpers a helper wakes when it takes up a job, the caller waking one: a wake costs the waker several microseconds, so the
    /// helpers wake each other and the caller, whose time is the tick's, starts on the numbers at once.
    /// </summary>
    const int HelperWakes = 2;

    /// <summary>
    /// The pause instructions between two looks while spinning. A spin only ever pauses: the runtime's own spin waits end in
    /// <c>Thread.Sleep(1)</c>, a whole timer tick on Windows.
    /// </summary>
    const int SpinIterations = 8;

    /// <summary>
    /// The helper threads (one fewer than <see cref="ThreadCount"/>: the caller is the other).
    /// </summary>
    readonly Thread[] _threads;
    /// <summary>
    /// Each helper thread's parking, in the threads' order.
    /// </summary>
    readonly Helper[] _helpers;
    /// <summary>
    /// Wakes the caller parked for a job's last numbers. No spinning of its own: the caller spun already (see <see cref="SpinIterations"/>).
    /// </summary>
    readonly ManualResetEventSlim _callerWake = new(false, 0);
    /// <summary>
    /// The job in flight, else <see cref="IdleJob"/>.
    /// </summary>
    Job _job = IdleJob;
    /// <summary>
    /// Whether a burst is under way (<see cref="BeginBurst"/>).
    /// </summary>
    volatile bool _burst;
    /// <summary>
    /// Whether the first helper stays awake between jobs (<see cref="Warm"/>).
    /// </summary>
    volatile bool _warm;
    /// <summary>
    /// Whether the pool is stopping.
    /// </summary>
    volatile bool _stopping;

    /// <summary>
    /// A pool of <paramref name="threadCount"/> threads: the caller and <paramref name="threadCount"/> - 1 helpers above normal priority, like the
    /// render jobs, so another process or a navmesh build does not preempt one in the middle of a phase (1: no helpers).
    /// </summary>
    public WorkerPool(int threadCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threadCount, 1);
        ThreadCount = threadCount;
        _threads = new Thread[threadCount - 1];
        _helpers = new Helper[threadCount - 1];

        for (int i = 0; i < _threads.Length; i++)
        {
            int workerIndex = i;
            var helper = _helpers[i] = new Helper();
            _threads[i] = new Thread(() => Work(helper, workerIndex)) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = $"Meitou.Sim {i}" };
            _threads[i].Start();
        }
    }

    /// <summary>
    /// The number of threads (the caller included).
    /// </summary>
    public int ThreadCount { get; }

    /// <summary>
    /// Runs <paramref name="action"/> for 0..<paramref name="count"/>-1 on the caller and the helpers and waits. Not reentrant; one caller at a
    /// time. No body runs after it returns; the first failure is rethrown once every number is done.
    /// </summary>
    public void ForEach(int count, Action<int> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (count <= 0) return;

        if (_threads.Length == 0 || count == 1)
        {
            for (int i = 0; i < count; i++) action(i);

            return;
        }

        ObjectDisposedException.ThrowIf(_stopping, this);
        var job = new Job(action, count);
        Publish(job);

        // The caller takes numbers too: when it finishes them all before a parked helper wakes, there is nothing to wait for.
        RunNext(job);
        if (_warm && !job.Helped) WakeFor(job, 1);

        Run(job);
        AwaitDone(job);

        Volatile.Write(ref _job, IdleJob);
        job.Failure?.Throw();
    }

    /// <summary>
    /// A run of calls follows at once (the tick's think, move and act phases): until <see cref="EndBurst"/> an idle helper spins for the next
    /// job for up to <see cref="BurstSpinTicks"/> instead of parking after <see cref="HelperSpinTicks"/>, so a phase does not start by waking
    /// the helpers the last one left idle.
    /// </summary>
    public void BeginBurst() => _burst = true;

    /// <summary>
    /// Ends the burst begun by <see cref="BeginBurst"/>.
    /// </summary>
    public void EndBurst() => _burst = false;

    /// <summary>
    /// While true, the first helper spins up to <see cref="WarmSpinTicks"/> between jobs instead of parking and is the one that wakes the others: a
    /// server's tick hands out dozens of small jobs, and each wake would cost its serial thread several microseconds. It keeps one processor busy.
    /// </summary>
    public bool Warm
    {
        set => _warm = value;
    }

    /// <summary>
    /// Makes <paramref name="job"/> the one in flight and wakes a parked helper, which wakes the next ones (<see cref="HelperWakes"/>; a helper not
    /// parked finds the job by itself). The exchange is a full fence before a helper's <see cref="Helper.Parked"/> is read, and a helper marks
    /// itself parked before it looks at the job once more: so either the helper sees the job or the caller sees it parked. A helper missed all the
    /// same costs only its share: the caller takes every number no one else does. A warm pool's first helper, when awake, does the waking; one the
    /// system holds up is made up for after the caller's first number (<see cref="ForEach"/>).
    /// </summary>
    void Publish(Job job)
    {
        Interlocked.Exchange(ref _job, job);
        if (_warm && Volatile.Read(ref _helpers[0].Parked) == 0) return;

        WakeFor(job, 1);
    }

    /// <summary>
    /// Wakes up to <paramref name="most"/> parked helpers, no more than <paramref name="job"/> has numbers for besides the calling thread's own.
    /// </summary>
    void WakeFor(Job job, int most)
    {
        int wanted = Math.Min(most, job.Count - Volatile.Read(ref job.Next) - 1);
        for (int i = 0; i < _helpers.Length && wanted > 0; i++)
        {
            var helper = _helpers[i];
            if (Volatile.Read(ref helper.Parked) == 0 || Interlocked.Exchange(ref helper.Parked, 0) == 0) continue;

            helper.Wake.Set();
            wanted--;
        }
    }

    /// <summary>
    /// Waits for the numbers the helpers still run: spins briefly, then parks until the last one sets <see cref="_callerWake"/>.
    /// </summary>
    void AwaitDone(Job job)
    {
        if (SpinForDone(job)) return;

        // Reset before the flag, and again on each round: a set left over from an earlier job then only costs one more round. The flag's
        // exchange and the finisher's increment are both full fences, so either the finisher sees the flag or the caller sees the count.
        while (Volatile.Read(ref job.Done) < job.Count)
        {
            _callerWake.Reset();
            Interlocked.Exchange(ref job.CallerParked, 1);
            if (Volatile.Read(ref job.Done) >= job.Count) break;

            _callerWake.Wait();
        }
    }

    /// <summary>
    /// Takes and runs <paramref name="job"/>'s numbers until none are left; the caller and the helpers all run it. A failure is kept and the numbers
    /// after it are skipped (the rest of the job is moot), but each still counts as done.
    /// </summary>
    void Run(Job job)
    {
        while (RunNext(job))
        {
        }
    }

    /// <summary>
    /// Takes and runs <paramref name="job"/>'s next number (<see cref="Run"/>); false when none was left.
    /// </summary>
    bool RunNext(Job job)
    {
        int i = Interlocked.Increment(ref job.Next) - 1;
        if (i >= job.Count) return false;

        try
        {
            if (Volatile.Read(ref job.Failure) is null) job.Body(i);
        }
        catch (Exception e)
        {
            Interlocked.CompareExchange(ref job.Failure, ExceptionDispatchInfo.Capture(e), null);
        }
        finally
        {
            Finish(job);
        }

        return true;
    }

    /// <summary>
    /// Counts one of <paramref name="job"/>'s numbers done, and wakes the parked caller when it was the last.
    /// </summary>
    void Finish(Job job)
    {
        if (Interlocked.Increment(ref job.Done) < job.Count) return;
        if (Volatile.Read(ref job.CallerParked) != 0) _callerWake.Set();
    }

    /// <summary>
    /// A helper's loop: pins to its worker core (when configured) and runs each new job it finds until the pool stops.
    /// </summary>
    void Work(Helper helper, int workerIndex)
    {
        Platform.LinuxAffinity.PinCurrentToWorker(workerIndex);
        var last = IdleJob;
        while (NextJob(helper, last) is { } job)
        {
            last = job;
            job.Helped = true;
            WakeFor(job, HelperWakes);
            Run(job);
        }
    }

    /// <summary>
    /// The next job with numbers to take after <paramref name="last"/>, spinning briefly and then parked; null once the pool stops.
    /// </summary>
    Job? NextJob(Helper helper, Job last)
    {
        while (true)
        {
            if (SpinForJob(helper, last) is { } spun) return spun;
            if (_stopping) return null;

            // Reset before the mark, and again on each round: a set left over from an earlier round then only costs one more round. Marked
            // parked before the last look at the job and at the stop (see Publish, Dispose).
            helper.Wake.Reset();
            Interlocked.Exchange(ref helper.Parked, 1);
            if (!_stopping && !Volatile.Read(ref _job).Offers(last)) helper.Wake.Wait();

            Interlocked.Exchange(ref helper.Parked, 0);
        }
    }

    /// <summary>
    /// Spins up to <see cref="CallerSpinTicks"/>, in a warm pool <see cref="WarmSpinTicks"/>, for <paramref name="job"/>'s numbers to be done;
    /// whether they are.
    /// </summary>
    bool SpinForDone(Job job)
    {
        long end = Stopwatch.GetTimestamp() + (_warm ? WarmSpinTicks : CallerSpinTicks);
        int spins = 0;
        while (Volatile.Read(ref job.Done) < job.Count)
        {
            if ((++spins & 15) == 0 && Stopwatch.GetTimestamp() >= end) return false;

            Thread.SpinWait(SpinIterations);
        }

        return true;
    }

    /// <summary>
    /// Spins up to <see cref="SpinTicksOf"/> for a job after <paramref name="last"/>; the job, or null when the time ran out or the pool stops (the
    /// helper then goes to park, or finds the stop there).
    /// </summary>
    Job? SpinForJob(Helper helper, Job last)
    {
        long start = Stopwatch.GetTimestamp();
        int spins = 0;
        while (!_stopping)
        {
            var job = Volatile.Read(ref _job);
            if (job.Offers(last)) return job;
            if ((++spins & 15) == 0 && Stopwatch.GetTimestamp() - start >= SpinTicksOf(helper)) return null;

            Thread.SpinWait(SpinIterations);
        }

        return null;
    }

    /// <summary>
    /// How long <paramref name="helper"/> spins for a job now: <see cref="WarmSpinTicks"/> for the first of a warm pool, <see cref="BurstSpinTicks"/>
    /// while a burst lasts, else <see cref="HelperSpinTicks"/>.
    /// </summary>
    long SpinTicksOf(Helper helper)
    {
        if (_warm && helper == _helpers[0]) return WarmSpinTicks;

        return _burst ? BurstSpinTicks : HelperSpinTicks;
    }

    /// <summary>
    /// Stops the helpers and frees the caller's signal.
    /// </summary>
    public void Dispose()
    {
        if (_stopping) return;

        _stopping = true;
        foreach (var helper in _helpers) helper.Wake.Set();
        foreach (var t in _threads) t.Join();
        foreach (var helper in _helpers) helper.Wake.Dispose();

        _callerWake.Dispose();
    }
}
