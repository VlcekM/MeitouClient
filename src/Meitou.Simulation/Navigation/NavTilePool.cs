using System.Numerics;
using System.Runtime.CompilerServices;
using DotRecast.Recast;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Bounded pool of transient arrays and watershed scratch used while building navmesh tiles: replaces <c>ArrayPool&lt;T&gt;.Shared</c> and
/// <c>[ThreadStatic]</c> scratch in the tile builders, whose per-core stacks and worker threads retained gigabytes of LOH arrays after a server's
/// pre-bake (docs/engine.md "Pooled buffers"). Workers share the same size classes and give up their scratch to the next worker.
/// A short idle grace period covers gaps between zone requests without pinning the buffers for the session.
/// </summary>
internal static class NavTilePool
{
    #region Shared budget

    /// <summary>
    /// Smallest array length handed out by any bucket (power of two).
    /// </summary>
    const int MinLength = 1024;

    /// <summary>
    /// Room for the walk, cut and merged fields, compact spans and region buffers per parallel worker, shared across tile phases.
    /// </summary>
    const long WorkerBytes = 16L << 20;

    /// <summary>
    /// Absolute ceiling on returned arrays, even when two large builds overlap.
    /// </summary>
    const long MaxIdleBytes = 384L << 20;

    /// <summary>
    /// Release scratch after ten seconds without a build, including builds outside the streaming queue.
    /// </summary>
    static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);

    /// <summary>
    /// One timer shared by the pool. A late callback rechecks the most recent return under the gate.
    /// </summary>
    static readonly Timer Trim = new(ReleaseIdle);

    /// <summary>
    /// Combined worker limits of the active tile loops.
    /// </summary>
    static int s_workers;

    /// <summary>
    /// Time the last loop completed in monotonic milliseconds.
    /// </summary>
    static long s_lastFinish;

    /// <summary>
    /// Shared space for geometry and sample buffers plus the current burst's worker high water mark.
    /// </summary>
    static long s_budget = BaseBytes;

    /// <summary>
    /// Base pool budget in bytes.
    /// </summary>
    const long BaseBytes = 128L << 20;

    /// <summary>
    /// Guards every bucket's stacks, <see cref="s_idleBytes"/> and <see cref="Watersheds"/>.
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// Idle watershed scratch instances kept between tiles (at most one per core, cleared by <see cref="ReleaseIdle"/>).
    /// </summary>
    static readonly Stack<NavWatershed> Watersheds = new();

    /// <summary>
    /// Total bytes of arrays currently sitting idle across all buckets; guarded by <see cref="Gate"/>.
    /// </summary>
    static long s_idleBytes;

    /// <summary>
    /// Pooled <see cref="int"/> arrays for span heads, next links, areas, starts and region buffers.
    /// </summary>
    public static Bucket<int> Ints { get; } = new();

    /// <summary>
    /// Pooled <see cref="float"/> arrays for zone geometry vertex copies and tile scratch.
    /// </summary>
    public static Bucket<float> Floats { get; } = new();

    /// <summary>
    /// Pooled polygon sample ownership marks, one buffer per tile.
    /// </summary>
    public static Bucket<bool> Bools { get; } = new();

    /// <summary>
    /// Pooled <see cref="ulong"/> arrays for occupancy bitmasks.
    /// </summary>
    public static Bucket<ulong> Ulongs { get; } = new();

    /// <summary>
    /// Pooled <see cref="NavSpan"/> arrays for heightfield rasterisation and filtered spans.
    /// </summary>
    public static Bucket<NavSpan> Spans { get; } = new();

    /// <summary>
    /// Pooled <see cref="RcCompactCell"/> arrays for compact heightfield columns.
    /// </summary>
    public static Bucket<RcCompactCell> CompactCells { get; } = new();

    /// <summary>
    /// Pooled <see cref="RcCompactSpan"/> arrays for compact heightfield spans.
    /// </summary>
    public static Bucket<RcCompactSpan> CompactSpans { get; } = new();

    /// <summary>
    /// Total bytes currently held idle across all array buckets.
    /// </summary>
    public static long IdleBytes
    {
        get
        {
            lock (Gate)
            {
                return s_idleBytes;
            }
        }
    }

    /// <summary>
    /// Rents a <see cref="NavWatershed"/> scratch instance, or creates one when none is idle.
    /// </summary>
    public static NavWatershed RentWatershed()
    {
        lock (Gate)
        {
            if (Watersheds.TryPop(out var scratch)) return scratch;
        }

        return new NavWatershed();
    }

    /// <summary>
    /// Returns a <see cref="NavWatershed"/> scratch instance to the pool while under the per-core cap; excess instances go to the GC.
    /// </summary>
    public static void ReturnWatershed(NavWatershed scratch)
    {
        lock (Gate)
        {
            if (Watersheds.Count < Environment.ProcessorCount) Watersheds.Push(scratch);
        }
    }

    /// <summary>
    /// Reserves scratch capacity for a tile loop. Any worker can borrow a returned buffer, even on a different scheduler thread.
    /// </summary>
    public static BuildScope Building(int workers)
    {
        lock (Gate)
        {
            s_workers += workers;
            s_budget = Math.Min(MaxIdleBytes, Math.Max(s_budget, BaseBytes + s_workers * WorkerBytes));
        }

        return new BuildScope(workers);
    }

    /// <summary>
    /// The workers of one build until its last samples have been packed.
    /// </summary>
    internal readonly struct BuildScope(int workers) : IDisposable
    {
        /// <summary>
        /// Arms the idle timer only after all concurrent builds finish.
        /// </summary>
        public void Dispose()
        {
            lock (Gate)
            {
                s_workers -= workers;
                if (s_workers != 0) return;

                s_lastFinish = Environment.TickCount64;
                Trim.Change(Grace, Timeout.InfiniteTimeSpan);
            }
        }
    }

    /// <summary>
    /// Releases the arrays after a quiet period. If a new build started it will arm the timer again when done.
    /// </summary>
    static void ReleaseIdle(object? state)
    {
        lock (Gate)
        {
            if (s_workers != 0) return;

            var remaining = Grace - TimeSpan.FromMilliseconds(Environment.TickCount64 - s_lastFinish);
            if (remaining > TimeSpan.Zero)
            {
                Trim.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }

            s_budget = BaseBytes;
            Bools.ClearLocked();
            Ints.ClearLocked();
            Floats.ClearLocked();
            Ulongs.ClearLocked();
            Spans.ClearLocked();
            CompactCells.ClearLocked();
            CompactSpans.ClearLocked();
            Watersheds.Clear();
            s_idleBytes = 0;
        }
    }

    #endregion

    #region Typed bucket

    /// <summary>
    /// Power-of-two array bucket for element type <typeparamref name="T"/>, sharing <see cref="Gate"/> and <see cref="MaxIdleBytes"/>.
    /// </summary>
    internal sealed class Bucket<T> where T : struct
    {
        /// <summary>
        /// Size of one element in bytes.
        /// </summary>
        static readonly long ElementBytes = Unsafe.SizeOf<T>();

        /// <summary>
        /// Idle arrays per size class (index <c>i</c> holds arrays of <see cref="MinLength"/> &lt;&lt; <c>i</c> elements); guarded by
        /// <see cref="Gate"/>.
        /// </summary>
        readonly Stack<T[]>[] _idle = [.. Enumerable.Range(0, 31 - BitOperations.Log2(MinLength)).Select(_ => new Stack<T[]>())];

        /// <summary>
        /// Rents an array of at least <paramref name="minimumLength"/> elements (not zeroed).
        /// </summary>
        public T[] Rent(int minimumLength)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(minimumLength);

            int size = SizeClass(minimumLength);
            if (size >= _idle.Length) return GC.AllocateUninitializedArray<T>(minimumLength);

            lock (Gate)
            {
                if (_idle[size].TryPop(out var array))
                {
                    s_idleBytes -= array.Length * ElementBytes;
                    return array;
                }
            }

            return GC.AllocateUninitializedArray<T>(MinLength << size);
        }

        /// <summary>
        /// Returns <paramref name="array"/> to the bucket while the shared idle total stays within <see cref="MaxIdleBytes"/>.
        /// </summary>
        public void Return(T[] array)
        {
            if (array.Length == 0) return;

            int size = SizeClass(array.Length);
            if (size >= _idle.Length || MinLength << size != array.Length) return;

            long bytes = array.Length * ElementBytes;
            lock (Gate)
            {
                if (s_idleBytes + bytes > s_budget) return;

                _idle[size].Push(array);
                s_idleBytes += bytes;
            }
        }

        /// <summary>
        /// Empties every size class. Caller holds <see cref="Gate"/>.
        /// </summary>
        internal void ClearLocked()
        {
            foreach (var stack in _idle) stack.Clear();
        }

        /// <summary>
        /// Size-class index of the smallest power-of-two length from <see cref="MinLength"/> that holds <paramref name="length"/> elements.
        /// </summary>
        static int SizeClass(int length) => length <= MinLength ? 0 : BitOperations.Log2((uint)length - 1) + 1 - BitOperations.Log2(MinLength);
    }

    #endregion
}
