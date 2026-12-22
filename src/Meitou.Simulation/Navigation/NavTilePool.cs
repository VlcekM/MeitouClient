using System.Numerics;
using System.Runtime.CompilerServices;
using DotRecast.Recast;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Bounded pool of transient arrays and watershed scratch used while building navmesh tiles: replaces <c>ArrayPool&lt;T&gt;.Shared</c> and
/// <c>[ThreadStatic]</c> scratch in the tile builders, whose per-core stacks and worker threads retained gigabytes of LOH arrays after a server's
/// pre-bake (docs/engine.md "Pooled buffers"). Every typed bucket shares one total idle-byte cap (<see cref="MaxIdleBytes"/>); returns past the cap
/// go to the GC, and <see cref="Clear"/> drops all idle buffers when the build queue empties.
/// </summary>
internal static class NavTilePool
{
    #region Shared budget

    /// <summary>
    /// Smallest array length handed out by any bucket (power of two).
    /// </summary>
    const int MinLength = 1024;

    /// <summary>
    /// Maximum total idle bytes kept across all typed array buckets together (engine choice: enough to keep active tile workers hot without pinning
    /// gigabytes on the LOH).
    /// </summary>
    const long MaxIdleBytes = 128L << 20;

    /// <summary>
    /// Guards every bucket's stacks, <see cref="s_idleBytes"/> and <see cref="Watersheds"/>.
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// Idle watershed scratch instances kept between tiles (at most one per core, cleared by <see cref="Clear"/>).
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
    /// Drops all idle arrays and watershed scratch so no tile-build LOH buffers remain retained once building goes idle.
    /// </summary>
    public static void Clear()
    {
        lock (Gate)
        {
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
                if (s_idleBytes + bytes > MaxIdleBytes) return;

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
