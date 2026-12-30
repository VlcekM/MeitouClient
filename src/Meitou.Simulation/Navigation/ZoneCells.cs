using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meitou.Simulation.Ragdolls;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// One zone's gathered collision triangles of one kind (<see cref="RagdollGeometry"/>), filed under every 32-unit cell their plan bounds cover, each
/// cell's in gathering order. Unique triangles are stored once and indexed per cell. Visits reuse recently packed coordinate columns on the
/// calling thread. Cells never change once filed, so readers need no lock. A new gather or an eviction drops the whole object.
/// </summary>
internal sealed class ZoneCells
{
    /// <summary>
    /// The coordinate floats a triangle has: the X, Y and Z of its three corners.
    /// </summary>
    const int Columns = 9;
    /// <summary>
    /// Most cells the occupancy bits (<see cref="_occupied"/>) cover, 512 KB of them; filed cells spread wider are looked up in the dictionary alone
    /// (engine choice).
    /// </summary>
    const long MaxOccupancyCells = 1L << 22;

    /// <summary>
    /// Smallest pooled array length for <see cref="ZoneCells"/> backing buffers (power of two).
    /// </summary>
    const int MinPoolLength = 1024;
    /// <summary>
    /// Maximum total idle bytes kept in the <see cref="ZoneCells"/> backing buffer pool across all three typed buckets.
    /// </summary>
    const long MaxPoolIdleBytes = 64L << 20;

    /// <summary>
    /// Guards the <see cref="ZoneCells"/> array pool stacks and <see cref="s_poolIdleBytes"/>.
    /// </summary>
    static readonly Lock PoolGate = new();
    /// <summary>
    /// Idle float arrays for <see cref="_triCoords"/> by power-of-two size class.
    /// </summary>
    static readonly Stack<float[]>[] FloatPool = MakeBuckets<float>();
    /// <summary>
    /// Idle int arrays for <see cref="_cellTris"/> by power-of-two size class.
    /// </summary>
    static readonly Stack<int[]>[] IntPool = MakeBuckets<int>();
    /// <summary>
    /// Idle ulong arrays for <see cref="_occupied"/> by power-of-two size class.
    /// </summary>
    static readonly Stack<ulong[]>[] UlongPool = MakeBuckets<ulong>();
    /// <summary>
    /// Total bytes currently held idle in the <see cref="ZoneCells"/> backing buffer pool; guarded by <see cref="PoolGate"/>.
    /// </summary>
    static long s_poolIdleBytes;

    /// <summary>
    /// Largest run to keep. A single dense cell should not evict most of the runs used by nearby sight rays.
    /// </summary>
    const int MaxCachedTriangles = 512;
    /// <summary>
    /// Logical triangles per lap, a power of two. The low bits of a position address the buffer. Its high bits distinguish laps.
    /// </summary>
    const int Lap = 1 << 12;
    /// <summary>
    /// Usable triangles per lap. The 135 KiB of coordinates and 8 KiB of tags together stay below 144 KiB per visiting thread.
    /// </summary>
    const int Capacity = 3840;
    /// <summary>
    /// High bits of the mixed run key used to select the tag. All bits of the original key must match.
    /// </summary>
    const int IndexBits = 9;
    /// <summary>
    /// Last key reserved by any gather. Pooled array addresses can be reused, so they cannot identify a gather.
    /// </summary>
    static long s_lastKey;
    /// <summary>
    /// Upper end of this gather's reserved interval. Each nonempty run has a distinct start in [0, _cellTris.Length), hence a unique nonzero key.
    /// </summary>
    readonly long _keyEnd;

    /// <summary>
    /// One thread's copies. No references to zones or their pooled arrays survive the visit.
    /// </summary>
    [InlineArray(Columns * Capacity)]
    struct Coordinates
    {
        /// <summary>
        /// The first coordinate in the ring.
        /// </summary>
        float _first;
    }

    /// <summary>
    /// A tag names one entire run and its first logical triangle. An empty tag has key zero.
    /// </summary>
    [InlineArray(1 << IndexBits)]
    struct Tags
    {
        /// <summary>
        /// The first tag.
        /// </summary>
        (long Key, long Position) _first;
    }

    /// <summary>
    /// Only the visiting thread touches this cache. Visitors cannot ask for geometry again until they return.
    /// </summary>
    struct ColumnCache
    {
        /// <summary>
        /// The logical triangle after the most recent write.
        /// </summary>
        public long Next;
        /// <summary>
        /// The lookup table, independent of run size.
        /// </summary>
        public Tags Tags;
        /// <summary>
        /// The packed columns, in insertion order.
        /// </summary>
        public Coordinates Data;
    }

    /// <summary>
    /// The current thread's recently gathered columns.
    /// </summary>
    [ThreadStatic]
    static ColumnCache s_cache;

    /// <summary>
    /// Thread-local gather scratch buffer for runs larger than <see cref="MaxCachedTriangles"/>.
    /// </summary>
    [ThreadStatic]
    static float[]? s_visitBuffer;

    /// <summary>
    /// A cell's run in <see cref="_cellTris"/>: its first entry, triangle count, and vertical extent.
    /// </summary>
    struct CellRange
    {
        /// <summary>
        /// The run's first entry in <see cref="_cellTris"/>.
        /// </summary>
        public int Start;
        /// <summary>
        /// The run's triangles (while filing: those filed so far).
        /// </summary>
        public int Count;
        /// <summary>
        /// Minimum world Y of all triangles filed in this cell.
        /// </summary>
        public float MinY;
        /// <summary>
        /// Maximum world Y of all triangles filed in this cell.
        /// </summary>
        public float MaxY;
    }

    /// <summary>
    /// Each cell's run, by cell column and row.
    /// </summary>
    readonly Dictionary<(int, int), CellRange> _cells;
    /// <summary>
    /// Each unique triangle's nine corner coordinates packed contiguously (Ax, Ay, Az, Bx, By, Bz, Cx, Cy, Cz).
    /// </summary>
    readonly float[] _triCoords;
    /// <summary>
    /// Triangle indices per cell run, ordered by gathering order within each cell.
    /// </summary>
    readonly int[] _cellTris;
    /// <summary>
    /// The lowest cell column with triangles (<see cref="int.MaxValue"/> for none).
    /// </summary>
    readonly int _minX;
    /// <summary>
    /// The highest cell column with triangles (<see cref="int.MinValue"/> for none).
    /// </summary>
    readonly int _maxX;
    /// <summary>
    /// The lowest cell row with triangles (<see cref="int.MaxValue"/> for none).
    /// </summary>
    readonly int _minZ;
    /// <summary>
    /// The highest cell row with triangles (<see cref="int.MinValue"/> for none).
    /// </summary>
    readonly int _maxZ;
    /// <summary>
    /// The rows the occupancy bits have a column (set with <see cref="_occupied"/>).
    /// </summary>
    readonly int _depth;
    /// <summary>
    /// One bit a cell within the bounds, by column then row, set for a cell with triangles: an empty cell is told without the dictionary. Null when
    /// the bounds cover more than <see cref="MaxOccupancyCells"/>.
    /// </summary>
    readonly ulong[]? _occupied;
    /// <summary>
    /// Whether <see cref="_triCoords"/>, <see cref="_cellTris"/> and <see cref="_occupied"/> were rented from the <see cref="ZoneCells"/> pool.
    /// </summary>
    readonly bool _pooled;
    /// <summary>
    /// Active owner and reader count; starts at 1 for the cache entry and returns the backing arrays to the pool when it reaches 0.
    /// </summary>
    int _refs = 1;

    /// <summary>
    /// Takes the filed cells, unique triangle coordinates and per-cell triangle indices, and marks the cells with triangles.
    /// </summary>
    ZoneCells(Dictionary<(int, int), CellRange> cells, float[] triCoords, int[] cellTris, bool pooled)
    {
        _keyEnd = Interlocked.Add(ref s_lastKey, cellTris.Length);
        if (_keyEnd < 0) Environment.FailFast("Collision run identities exhausted.");

        _cells = cells;
        _triCoords = triCoords;
        _cellTris = cellTris;
        _pooled = pooled;
        (_minX, _maxX, _minZ, _maxZ) = Bounds(cells);
        _occupied = Occupancy(cells, _minX, _maxX, _minZ, _maxZ, out _depth);
    }

    /// <summary>
    /// Acquires a reader reference while this instance is still live; false once its last reference has been released.
    /// </summary>
    public bool TryAddRef()
    {
        while (true)
        {
            int refs = Volatile.Read(ref _refs);
            if (refs <= 0) return false;
            if (Interlocked.CompareExchange(ref _refs, refs + 1, refs) == refs) return true;
        }
    }

    /// <summary>
    /// Releases one owner or reader reference and returns the pooled backing arrays once no reader remains.
    /// </summary>
    public void Release()
    {
        if (Interlocked.Decrement(ref _refs) != 0 || !_pooled) return;

        Return(FloatPool, _triCoords);
        Return(IntPool, _cellTris);
        if (_occupied is not null) Return(UlongPool, _occupied);
    }

    /// <summary>
    /// Files the triangles (three points each, world space) under every cell their plan bounds cover, in their order.
    /// </summary>
    public static ZoneCells File(List<Vector3> triangles)
    {
        int triCount = triangles.Count / 3;
        if (triCount == 0) return new ZoneCells([], [], [], pooled: false);

        var triCoords = PackTriangles(triangles, triCount);
        var cells = new Dictionary<(int, int), CellRange>();
        int entries = Pass(triangles, triCount, cells, null);
        Place(cells);

        var cellTris = entries == 0 ? [] : Rent(IntPool, entries);
        Pass(triangles, triCount, cells, cellTris);
        return new ZoneCells(cells, triCoords, cellTris, pooled: true);
    }

    /// <summary>
    /// The 32-unit cell (<see cref="RagdollSystem.TileSize"/>) of a world X or Z.
    /// </summary>
    public static int Cell(float v) => (int)MathF.Floor(v / RagdollSystem.TileSize);

    /// <summary>
    /// Hands the visitor the triangles of the cells in the box (cell columns <paramref name="cx0"/> to <paramref name="cx1"/>, rows
    /// <paramref name="cz0"/> to <paramref name="cz1"/>), a cell at a time, column by column and each column's rows in order; the cells outside the
    /// filed bounds, which have none, are skipped unasked.
    /// </summary>
    public void Visit<TVisitor>(int cx0, int cx1, int cz0, int cz1, ref TVisitor visitor) where TVisitor : struct, ITriangleColumnsVisitor =>
        Visit(cx0, cx1, cz0, cz1, float.NegativeInfinity, float.PositiveInfinity, ref visitor);

    /// <summary>
    /// Hands the visitor the triangles of the cells in the box whose vertical bounds overlap [<paramref name="minY"/>, <paramref name="maxY"/>],
    /// skipping cells completely above or below the query without gathering their triangle columns.
    /// </summary>
    public void Visit<TVisitor>(int cx0, int cx1, int cz0, int cz1, float minY, float maxY, ref TVisitor visitor)
        where TVisitor : struct, ITriangleColumnsVisitor
    {
        int x1 = Math.Min(cx1, _maxX);
        int z0 = Math.Max(cz0, _minZ);
        int z1 = Math.Min(cz1, _maxZ);
        for (int x = Math.Max(cx0, _minX); x <= x1; x++)
        {
            for (int z = z0; z <= z1; z++)
            {
                if (!TryGetRange(x, z, out var range) || range.MaxY < minY || range.MinY > maxY) continue;

                var buf = GatherColumns(range);
                var run = new TriangleColumns(buf, range.Count, 0, range.Count);
                visitor.Visit(in run);
            }
        }
    }

    /// <summary>
    /// Reuse a run until the next write passes its first triangle on the following lap. A hit does not move data or update the tag.
    /// </summary>
    ReadOnlySpan<float> GatherColumns(CellRange range)
    {
        if (range.Count > MaxCachedTriangles)
        {
            int needed = range.Count * Columns;
            var buf = s_visitBuffer;
            if (buf is null || buf.Length < needed)
                s_visitBuffer = buf = new float[Math.Max(needed, 2 * (buf?.Length ?? 0))];

            PackColumns(range, buf);
            return buf;
        }

        // The hash selects a tag only. Compare the full key, including the gather's identity.
        long key = _keyEnd - range.Start;
        uint hash = unchecked((uint)key * 2654435761u);
        ref var cache = ref s_cache;
        ref var tag = ref cache.Tags[(int)(hash >> (32 - IndexBits))];
        long next = cache.Next;
        Span<float> data = cache.Data;
        int length = range.Count * Columns;

        // At exactly one lap the next write starts at the old run. No part of it has been overwritten yet.
        if (tag.Key == key && next - tag.Position <= Lap)
            return data.Slice((int)(tag.Position & (Lap - 1)) * Columns, length);

        // Each run must be contiguous. Skip the end if this one would straddle the wrap.
        int offset = (int)(next & (Lap - 1));
        if (offset + range.Count > Capacity)
        {
            next += Lap - offset;
            offset = 0;
        }

        cache.Next = next + range.Count;
        if (cache.Next <= 0) Environment.FailFast("Collision column cursor exhausted.");

        var destination = data.Slice(offset * Columns, length);
        PackColumns(range, destination);
        tag = (key, next);
        return destination;
    }

    /// <summary>
    /// Gathers the triangles of <paramref name="range"/> as nine contiguous columns of length <see cref="CellRange.Count"/>.
    /// </summary>
    void PackColumns(CellRange range, Span<float> buf)
    {
        int count = range.Count;
        var triCoords = _triCoords;
        var cellTris = _cellTris;
        int start = range.Start;
        int o1 = count, o2 = 2 * count, o3 = 3 * count, o4 = 4 * count;
        int o5 = 5 * count, o6 = 6 * count, o7 = 7 * count, o8 = 8 * count;
        for (int i = 0; i < count; i++)
        {
            int src = cellTris[start + i] * Columns;
            buf[i] = triCoords[src];
            buf[o1 + i] = triCoords[src + 1];
            buf[o2 + i] = triCoords[src + 2];
            buf[o3 + i] = triCoords[src + 3];
            buf[o4 + i] = triCoords[src + 4];
            buf[o5 + i] = triCoords[src + 5];
            buf[o6 + i] = triCoords[src + 6];
            buf[o7 + i] = triCoords[src + 7];
            buf[o8 + i] = triCoords[src + 8];
        }
    }

    /// <summary>
    /// Packs <paramref name="triCount"/> unique triangles contiguously into nine floats per triangle.
    /// </summary>
    static float[] PackTriangles(List<Vector3> triangles, int triCount)
    {
        var coords = Rent(FloatPool, triCount * Columns);
        for (int t = 0; t < triCount; t++)
        {
            Vector3 a = triangles[t * 3];
            Vector3 b = triangles[t * 3 + 1];
            Vector3 c = triangles[t * 3 + 2];
            int dst = t * Columns;
            coords[dst] = a.X;
            coords[dst + 1] = a.Y;
            coords[dst + 2] = a.Z;
            coords[dst + 3] = b.X;
            coords[dst + 4] = b.Y;
            coords[dst + 5] = b.Z;
            coords[dst + 6] = c.X;
            coords[dst + 7] = c.Y;
            coords[dst + 8] = c.Z;
        }

        return coords;
    }

    /// <summary>
    /// The run of a cell within the bounds; false for a cell with none, told by its occupancy bit where there are bits.
    /// </summary>
    bool TryGetRange(int x, int z, out CellRange range)
    {
        if (_occupied is not null && !Occupied(_occupied, Bit(x, z, _minX, _minZ, _depth)))
        {
            range = default;
            return false;
        }

        return _cells.TryGetValue((x, z), out range);
    }

    /// <summary>
    /// The lowest and highest cell column and row with triangles; the empty bounds (minimums above maximums) for none.
    /// </summary>
    static (int MinX, int MaxX, int MinZ, int MaxZ) Bounds(Dictionary<(int, int), CellRange> cells)
    {
        int minX = int.MaxValue;
        int maxX = int.MinValue;
        int minZ = int.MaxValue;
        int maxZ = int.MinValue;
        foreach (var (x, z) in cells.Keys)
        {
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minZ = Math.Min(minZ, z);
            maxZ = Math.Max(maxZ, z);
        }

        return (minX, maxX, minZ, maxZ);
    }

    /// <summary>
    /// The occupancy bits of the cells within the bounds (<see cref="_occupied"/>) and their rows a column; null (and no rows) for no cells or
    /// bounds wider than <see cref="MaxOccupancyCells"/>.
    /// </summary>
    static ulong[]? Occupancy(Dictionary<(int, int), CellRange> cells, int minX, int maxX, int minZ, int maxZ, out int depth)
    {
        depth = 0;
        if (cells.Count == 0) return null;

        long rows = (long)maxZ - minZ + 1;
        long columns = (long)maxX - minX + 1;
        if (columns > MaxOccupancyCells / rows) return null;

        long size = columns * rows;

        depth = (int)rows;
        int words = (int)((size + 63) >> 6);
        var bits = Rent(UlongPool, words);
        Array.Clear(bits, 0, words);
        foreach (var (x, z) in cells.Keys)
        {
            long bit = Bit(x, z, minX, minZ, depth);
            bits[bit >> 6] |= 1UL << (int)bit;
        }

        return bits;
    }

    /// <summary>
    /// The occupancy bit of a cell within the bounds: by column from <paramref name="minX"/>, then by row from <paramref name="minZ"/>.
    /// </summary>
    static long Bit(int x, int z, int minX, int minZ, int depth) => ((long)x - minX) * depth + ((long)z - minZ);

    /// <summary>
    /// Whether occupancy bit <paramref name="bit"/> is set.
    /// </summary>
    static bool Occupied(ulong[] bits, long bit) => (bits[bit >> 6] & (1UL << (int)bit)) != 0;

    /// <summary>
    /// One pass over the triangles and the cells each covers: without <paramref name="cellTris"/> it counts each cell's triangles (adding the
    /// cells), with it writes each triangle's index at its cell's next entry. Returns the total entries (a triangle once per overlapped cell).
    /// </summary>
    static int Pass(List<Vector3> triangles, int triCount, Dictionary<(int, int), CellRange> cells, int[]? cellTris)
    {
        int entries = 0;
        for (int t = 0; t < triCount; t++)
        {
            Vector3 a = triangles[t * 3];
            Vector3 b = triangles[t * 3 + 1];
            Vector3 c = triangles[t * 3 + 2];
            var lo = Vector3.Min(a, Vector3.Min(b, c));
            var hi = Vector3.Max(a, Vector3.Max(b, c));
            for (int x = Cell(lo.X); x <= Cell(hi.X); x++)
            {
                for (int z = Cell(lo.Z); z <= Cell(hi.Z); z++)
                {
                    ref var range = ref CollectionsMarshal.GetValueRefOrAddDefault(cells, (x, z), out bool exists);
                    if (!exists)
                    {
                        range.MinY = lo.Y;
                        range.MaxY = hi.Y;
                    }
                    else if (cellTris is null)
                    {
                        if (lo.Y < range.MinY) range.MinY = lo.Y;
                        if (hi.Y > range.MaxY) range.MaxY = hi.Y;
                    }

                    int at = range.Start + range.Count++;
                    if (cellTris is not null) cellTris[at] = t;

                    entries++;
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// Gives each counted cell its first entry, one after another, and sets its count back to none for the filling pass.
    /// </summary>
    static void Place(Dictionary<(int, int), CellRange> cells)
    {
        int next = 0;
        foreach (var key in cells.Keys)
        {
            ref var range = ref CollectionsMarshal.GetValueRefOrNullRef(cells, key);
            range.Start = next;
            next += range.Count;
            range.Count = 0;
        }
    }

    /// <summary>
    /// Allocates empty size-class stacks for a pooled element type.
    /// </summary>
    static Stack<T[]>[] MakeBuckets<T>() =>
        [.. Enumerable.Range(0, 31 - BitOperations.Log2(MinPoolLength)).Select(_ => new Stack<T[]>())];

    /// <summary>
    /// Power-of-two size class for <paramref name="length"/> elements.
    /// </summary>
    static int PoolClass(int length) =>
        length <= MinPoolLength ? 0 : BitOperations.Log2((uint)length - 1) + 1 - BitOperations.Log2(MinPoolLength);

    /// <summary>
    /// Rents an uninitialized array of at least <paramref name="minimumLength"/> elements from <paramref name="buckets"/>.
    /// </summary>
    static T[] Rent<T>(Stack<T[]>[] buckets, int minimumLength) where T : struct
    {
        int size = PoolClass(minimumLength);
        if (size >= buckets.Length) return GC.AllocateUninitializedArray<T>(minimumLength);

        lock (PoolGate)
        {
            if (buckets[size].TryPop(out var array))
            {
                s_poolIdleBytes -= (long)array.Length * Unsafe.SizeOf<T>();
                return array;
            }
        }

        return GC.AllocateUninitializedArray<T>(MinPoolLength << size);
    }

    /// <summary>
    /// Returns <paramref name="array"/> to <paramref name="buckets"/> while the total idle bytes remain within <see cref="MaxPoolIdleBytes"/>.
    /// </summary>
    static void Return<T>(Stack<T[]>[] buckets, T[] array) where T : struct
    {
        if (array.Length == 0) return;

        int size = PoolClass(array.Length);
        if (size >= buckets.Length || MinPoolLength << size != array.Length) return;

        long bytes = (long)array.Length * Unsafe.SizeOf<T>();
        lock (PoolGate)
        {
            if (s_poolIdleBytes + bytes > MaxPoolIdleBytes) return;

            buckets[size].Push(array);
            s_poolIdleBytes += bytes;
        }
    }
}
