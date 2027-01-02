using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meitou.Simulation;

/// <summary>
/// The characters of the last tick sorted into square cells on the ground plane, for neighbour queries (separation, targets in
/// reach). Built once per tick in the serial Schedule step from the table's columns of <see cref="CharacterTable.Previous"/>, then only
/// read, so phases can query it from any thread. The entries are sorted by cell, and within a cell the slots are ascending; beside them,
/// in the same order, each one's X and Z, so <see cref="QueryWithin"/> turns away a candidate beyond its radius without reading the
/// table. <see cref="Query"/> visits cells in a fixed order, so the order neighbours are seen in depends on the state alone, never on
/// the thread count (float sums over neighbours rely on that).
/// </summary>
public sealed class SpatialGrid
{
    #region Cells

    /// <summary>
    /// The edge of a cell.
    /// </summary>
    readonly float _cellSize;
    /// <summary>
    /// Each entry's packed cell (<see cref="Pack"/>), ascending.
    /// </summary>
    long[] _cells = [];
    /// <summary>
    /// Each entry's slot, ascending within each cell.
    /// </summary>
    int[] _slots = [];
    /// <summary>
    /// Scratch buffer for stable LSD radix sort keys in <see cref="SortByCellAndSlot"/>.
    /// </summary>
    long[] _cellsTmp = [];
    /// <summary>
    /// Scratch buffer for stable LSD radix sort slots in <see cref="SortByCellAndSlot"/>.
    /// </summary>
    int[] _slotsTmp = [];
    /// <summary>
    /// Each entry's X in the last tick.
    /// </summary>
    float[] _x = [];
    /// <summary>
    /// Each entry's Z in the last tick.
    /// </summary>
    float[] _z = [];
    /// <summary>
    /// The number of entries in use.
    /// </summary>
    int _count;

    /// <summary>
    /// Large grids can retain the previous ordering of characters that stayed in their cell.
    /// </summary>
    const int LargeGrid = 64;

    /// <summary>
    /// Position of a slot in the last full-table ordering. An absent slot can have a stale position, checked against the slot there.
    /// </summary>
    int[] _place = [];

    /// <summary>
    /// Old places still occupied by the same slot and cell.
    /// </summary>
    bool[] _kept = [];

    /// <summary>
    /// New members and characters crossing a cell boundary, ordered by the same key as the full sort.
    /// </summary>
    readonly List<(long Cell, int Slot)> _insert = [];

    /// <summary>
    /// A grid of cells <paramref name="cellSize"/> on a side.
    /// </summary>
    public SpatialGrid(float cellSize)
    {
        if (!(cellSize > 0)) throw new ArgumentOutOfRangeException(nameof(cellSize));

        this._cellSize = cellSize;
    }

    /// <summary>
    /// The edge of a cell.
    /// </summary>
    public float CellSize => _cellSize;

    /// <summary>
    /// Sorts the living characters of the last tick (<paramref name="table"/>'s columns, equal to <see cref="CharacterTable.Previous"/>
    /// inside a tick) into their cells.
    /// </summary>
    internal void Build(CharacterTable table)
    {
        var alive = table.PreviousAlive;
        int before = BeginLiving(alive.Length);
        Collect(alive, table.PreviousX, table.PreviousZ);
        SortLiving(before);
        FillPositions(table.PreviousX, table.PreviousZ);
    }

    /// <summary>
    /// Sorts all living characters in <see cref="CharacterTable.Next"/> into their cells for post-movement slow-world neighbour queries.
    /// </summary>
    internal void BuildNext(CharacterTable table) => BuildLiving(table.Next);

    /// <summary>
    /// Sorts the living characters of <see cref="CharacterTable.Previous"/> into their cells between ticks, when the columns of
    /// <see cref="Build"/> are not kept equal to it.
    /// </summary>
    internal void BuildPrevious(CharacterTable table) => BuildLiving(table.Previous);

    /// <summary>
    /// Sorts the living characters among <paramref name="rows"/> into their cells.
    /// </summary>
    void BuildLiving(ReadOnlySpan<CharacterHot> rows)
    {
        int before = BeginLiving(rows.Length);
        _count = 0;
        for (int slot = 0; slot < rows.Length; slot++)
        {
            if (!rows[slot].Alive) continue;

            var at = rows[slot].Position;
            _cells[_count] = CellOf(at.X, at.Z);
            _slots[_count] = slot;
            _count++;
        }

        SortLiving(before);
        for (int k = 0; k < _count; k++)
        {
            var at = rows[_slots[k]].Position;
            (_x[k], _z[k]) = (at.X, at.Z);
        }
    }

    /// <summary>
    /// Keep a full grid's sorted entries in the radix scratch arrays while collecting the next set in slot order.
    /// </summary>
    int BeginLiving(int capacity)
    {
        if (_cells.Length < capacity || _place.Length < _cells.Length)
        {
            Reserve(capacity);
            _place = new int[_cells.Length];
            _kept = new bool[_cells.Length];
            return 0;
        }

        if (_count < LargeGrid) return 0;

        (_cells, _cellsTmp) = (_cellsTmp, _cells);
        (_slots, _slotsTmp) = (_slotsTmp, _slots);
        return _count;
    }

    /// <summary>
    /// Merge sparse cell changes into the existing order. A first build or widespread change uses the full stable sort.
    /// </summary>
    void SortLiving(int before)
    {
        if (before == 0 || _count < LargeGrid || !MergeChanges(before)) SortByCellAndSlot(slotsAscending: true);
        for (int k = 0; k < _count; k++) _place[_slots[k]] = k;
    }

    /// <summary>
    /// Entries are just slot numbers and cell keys. Even a reused slot in the same cell gets its new exact coordinates after this merge.
    /// </summary>
    bool MergeChanges(int before)
    {
        Array.Clear(_kept, 0, before);
        _insert.Clear();
        for (int k = 0; k < _count; k++)
        {
            int slot = _slots[k];
            int old = _place[slot];
            if (old < before && _slotsTmp[old] == slot && _cellsTmp[old] == _cells[k])
            {
                _kept[old] = true;
                continue;
            }

            // Limit the comparison sort to a small fraction of the full radix input. The original slot-ordered columns are still intact.
            if (_insert.Count >= _count / 8) return false;
            _insert.Add((_cells[k], slot));
        }

        _insert.Sort();
        int next = 0;
        int write = 0;
        foreach (var entry in _insert)
        {
            while (next < before && (_cellsTmp[next] < entry.Cell || _cellsTmp[next] == entry.Cell && _slotsTmp[next] < entry.Slot))
            {
                if (_kept[next]) CopyKept(next, write++);
                next++;
            }

            _cells[write] = entry.Cell;
            _slots[write++] = entry.Slot;
        }

        for (; next < before; next++)
            if (_kept[next]) CopyKept(next, write++);

        return true;
    }

    /// <summary>
    /// Carry one unchanged place through to the new ordered columns.
    /// </summary>
    void CopyKept(int source, int destination)
    {
        _cells[destination] = _cellsTmp[source];
        _slots[destination] = _slotsTmp[source];
    }

    /// <summary>
    /// Index a stable subset after movement for one slow-world search round. Only the supplied slots occupy storage.
    /// </summary>
    internal void BuildCurrent(CharacterTable table, IReadOnlyList<int> slots)
    {
        // A subset is not indexed by the table's slot range. Only a new full build can establish that ordering again.
        _place = [];
        Reserve(slots.Count);
        _count = slots.Count;
        var next = table.Next;
        bool ascending = true;
        int prevSlot = -1;
        for (int k = 0; k < _count; k++)
        {
            int slot = slots[k];
            if (slot <= prevSlot) ascending = false;
            prevSlot = slot;
            var at = next[slot].Position;
            _cells[k] = CellOf(at.X, at.Z);
            _slots[k] = slot;
        }

        SortByCellAndSlot(ascending);
        for (int k = 0; k < _count; k++)
        {
            var at = next[_slots[k]].Position;
            (_x[k], _z[k]) = (at.X, at.Z);
        }
    }

    /// <summary>
    /// The cell column and row of a point (the cell <see cref="Build"/> files it in).
    /// </summary>
    internal (int X, int Z) Cell(Vector3 at) => (Index(at.X), Index(at.Z));

    /// <summary>
    /// The cells <see cref="Query"/> visits for a circle: a character is visited exactly when its <see cref="Cell"/> lies in this range.
    /// </summary>
    internal CellRange Range(float x, float z, float radius) =>
        new(Index(x - radius), Index(x + radius), Index(z - radius), Index(z + radius));

    /// <summary>
    /// A rectangle of cells, the ends included.
    /// </summary>
    internal readonly record struct CellRange(int X0, int X1, int Z0, int Z1)
    {
        /// <summary>
        /// Whether <paramref name="cell"/> lies in the range.
        /// </summary>
        public bool Holds((int X, int Z) cell) => cell.X >= X0 && cell.X <= X1 && cell.Z >= Z0 && cell.Z <= Z1;
    }

    /// <summary>
    /// Makes room for <paramref name="slots"/> entries.
    /// </summary>
    void Reserve(int slots)
    {
        if (_cells.Length >= slots) return;

        int size = Math.Max(slots, _cells.Length * 2);
        _cells = new long[size];
        _slots = new int[size];
        _cellsTmp = new long[size];
        _slotsTmp = new int[size];
        _x = new float[size];
        _z = new float[size];
    }

    /// <summary>
    /// Lists the (cell, slot) pair of every living slot, in slot order.
    /// </summary>
    void Collect(ReadOnlySpan<byte> alive, ReadOnlySpan<float> x, ReadOnlySpan<float> z)
    {
        _count = 0;

        for (int at = 0; at < alive.Length; at += ColumnBits.Word)
        {
            var word = alive.Slice(at, Math.Min(ColumnBits.Word, alive.Length - at));

            for (ulong bits = ColumnBits.NonZero(word); bits != 0; bits &= bits - 1)
            {
                int slot = at + BitOperations.TrailingZeroCount(bits);
                _cells[_count] = CellOf(x[slot], z[slot]);
                _slots[_count] = slot;
                _count++;
            }
        }
    }

    /// <summary>
    /// Sorts <see cref="_cells"/> and <see cref="_slots"/> by cell ascending, then slot ascending within each equal-cell run. Uses a branchless O(N)
    /// stable LSD radix sort over varying key bytes when <paramref name="slotsAscending"/> holds (preserving ascending slot order inside equal cells
    /// without a second sort pass), and falls back to Introsort for tiny or unsorted inputs.
    /// </summary>
    void SortByCellAndSlot(bool slotsAscending)
    {
        if (_count <= 1) return;

        if (slotsAscending && _count >= LargeGrid)
        {
            RadixSortByCell();
            return;
        }

        Array.Sort(_cells, _slots, 0, _count);

        // Introsort is not stable for equal cells: sort each equal-cell run by slot ascending.
        int start = 0;
        while (start < _count)
        {
            long cell = _cells[start];
            int end = start + 1;
            while (end < _count && _cells[end] == cell) end++;

            if (end - start > 1) Array.Sort(_slots, start, end - start);
            start = end;
        }
    }

    /// <summary>
    /// Stable LSD 8-bit radix sort on signed <see cref="_cells"/> keys, skipping bytes that do not vary across the current entries.
    /// </summary>
    void RadixSortByCell()
    {
        int n = _count;
        var srcCells = _cells;
        var srcSlots = _slots;
        var dstCells = _cellsTmp;
        var dstSlots = _slotsTmp;

        ulong first = (ulong)srcCells[0] ^ 0x8000_0000_0000_0000UL;
        ulong diff = 0;
        for (int i = 1; i < n; i++) diff |= ((ulong)srcCells[i] ^ 0x8000_0000_0000_0000UL) ^ first;
        if (diff == 0) return;

        Span<int> counts = stackalloc int[256];
        for (int shift = 0; shift < 64; shift += 8)
        {
            if (((diff >> shift) & 0xFF) == 0) continue;

            counts.Clear();
            bool topByte = shift == 56;
            for (int i = 0; i < n; i++)
            {
                int b = (int)((ulong)srcCells[i] >> shift) & 0xFF;
                if (topByte) b ^= 0x80;
                counts[b]++;
            }

            int sum = 0;
            for (int b = 0; b < 256; b++)
            {
                int c = counts[b];
                counts[b] = sum;
                sum += c;
            }

            for (int i = 0; i < n; i++)
            {
                long cell = srcCells[i];
                int b = (int)((ulong)cell >> shift) & 0xFF;
                if (topByte) b ^= 0x80;
                int at = counts[b]++;
                dstCells[at] = cell;
                dstSlots[at] = srcSlots[i];
            }

            (srcCells, dstCells) = (dstCells, srcCells);
            (srcSlots, dstSlots) = (dstSlots, srcSlots);
        }

        if (!ReferenceEquals(srcCells, _cells))
        {
            (_cells, _cellsTmp) = (srcCells, dstCells);
            (_slots, _slotsTmp) = (srcSlots, dstSlots);
        }
    }

    /// <summary>
    /// Fills the position columns from the sorted slots.
    /// </summary>
    void FillPositions(ReadOnlySpan<float> x, ReadOnlySpan<float> z)
    {
        for (int k = 0; k < _count; k++)
        {
            int slot = _slots[k];
            _x[k] = x[slot];
            _z[k] = z[slot];
        }
    }

    /// <summary>
    /// The packed cell of a point.
    /// </summary>
    long CellOf(float x, float z) => Pack(Index(x), Index(z));

    /// <summary>
    /// The column or row of a coordinate. One absurdly far out, or not a number, counts as at the limit: short of where a loop over cells could
    /// never pass its end, and near nobody.
    /// </summary>
    int Index(float at) => (int)MathF.Max(float.MinNumber(MathF.Floor(at / _cellSize), 1e9f), -1e9f);

    /// <summary>
    /// Packs a cell's column and row into one sort key (the row unsigned).
    /// </summary>
    static long Pack(int cx, int cz) => ((long)cx << 32) | (uint)cz;

    #endregion

    #region Queries

    /// <summary>
    /// Calls <paramref name="visit"/> with the slot of every character whose cell is within the cells overlapping the circle of
    /// <paramref name="radius"/> round (<paramref name="x"/>, <paramref name="z"/>); the caller tests the exact distance. The
    /// order is by cell (row by row), then slot.
    /// </summary>
    public void Query<TState>(float x, float z, float radius, ref TState state, QueryVisitor<TState> visit)
    {
        var cells = Range(x, z, radius);

        for (int cx = cells.X0; cx <= cells.X1; cx++)
        {
            var (first, second) = Runs(cx, cells);
            for (int i = first.From; i < first.To; i++) visit(_slots[i], ref state);
            for (int i = second.From; i < second.To; i++) visit(_slots[i], ref state);
        }
    }

    /// <summary>
    /// <see cref="Query"/> less the characters beyond the circle on the ground plane: a candidate is passed over when, with
    /// <c>dx</c> and <c>dz</c> its last tick's X and Z less <paramref name="x"/> and <paramref name="z"/>, <c>dx * dx + dz * dz</c> is
    /// greater than <c>radius * radius</c> (float arithmetic; a NaN distance is visited). The rest are visited in <see cref="Query"/>'s
    /// order. A visitor that turns those away itself, measuring the last tick's positions from the same centre with the same or a
    /// smaller squared radius, sees the same characters in the same order as with <see cref="Query"/>.
    /// </summary>
    public void QueryWithin<TState>(float x, float z, float radius, ref TState state, QueryVisitor<TState> visit)
    {
        var cells = Range(x, z, radius);
        var disc = new Disc(x, z, radius * radius);

        for (int cx = cells.X0; cx <= cells.X1; cx++)
        {
            var (first, second) = Runs(cx, cells);
            VisitWithin(first, disc, ref state, visit);
            VisitWithin(second, disc, ref state, visit);
        }
    }

    /// <summary>
    /// Like <see cref="QueryWithin{TState}"/>, stopping as soon as <paramref name="visit"/> returns false.
    /// </summary>
    internal void QueryWithinWhile<TState>(float x, float z, float radius, ref TState state, QueryWhileVisitor<TState> visit)
    {
        var cells = Range(x, z, radius);
        var disc = new Disc(x, z, radius * radius);

        for (int cx = cells.X0; cx <= cells.X1; cx++)
        {
            var (first, second) = Runs(cx, cells);
            if (!VisitWithinWhile(first, disc, ref state, visit)) return;
            if (!VisitWithinWhile(second, disc, ref state, visit)) return;
        }
    }

    /// <summary>
    /// Visits one found slot with the caller's state.
    /// </summary>
    public delegate void QueryVisitor<TState>(int slot, ref TState state);

    /// <summary>
    /// Visits one found slot with the caller's state; return false to stop scanning further entries.
    /// </summary>
    internal delegate bool QueryWhileVisitor<TState>(int slot, ref TState state);

    /// <summary>
    /// The entries from <see cref="From"/> up to <see cref="To"/> (excluded).
    /// </summary>
    readonly record struct Run(int From, int To);

    /// <summary>
    /// The centre and squared radius of a <see cref="QueryWithin"/>.
    /// </summary>
    internal readonly record struct Disc(float X, float Z, float Radius2);

    /// <summary>
    /// The entries of column <paramref name="cx"/> in the rows of <paramref name="cells"/>, as runs in visiting order. The cells of one
    /// column with the row ascending are adjacent in the sorted entries, so a run is the same entries in the same order as a search per
    /// cell would give. The packed row is unsigned, so negative rows sort after the others: a column crossing row 0 is two runs, the
    /// negative one first; otherwise the second run is empty.
    /// </summary>
    (Run First, Run Second) Runs(int cx, CellRange cells)
    {
        if (cells.Z0 < 0 && cells.Z1 >= 0) return (RunOf(Pack(cx, cells.Z0), Pack(cx, -1)), RunOf(Pack(cx, 0), Pack(cx, cells.Z1)));

        return (RunOf(Pack(cx, cells.Z0), Pack(cx, cells.Z1)), default);
    }

    /// <summary>
    /// The entries from the cell <paramref name="first"/> to <paramref name="last"/>; empty when <paramref name="last"/> sorts before.
    /// </summary>
    Run RunOf(long first, long last)
    {
        int from = Bound(first, false, 0);

        return new Run(from, Bound(last, true, from));
    }

    /// <summary>
    /// The index, from <paramref name="lo"/> on, of the first entry of cell <paramref name="key"/> or after it, or with
    /// <paramref name="after"/> of the first entry after it.
    /// </summary>
    int Bound(long key, bool after, int lo)
    {
        int hi = _count;

        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            long cell = _cells[mid];
            if (cell < key || after && cell == key) lo = mid + 1; else hi = mid;
        }

        return lo;
    }

    /// <summary>
    /// Visits the entries of <paramref name="run"/> that are not beyond <paramref name="disc"/>, in order: <see cref="ColumnBits.Word"/>
    /// entries are tested at once (<see cref="Within"/>), then the hits of the mask are visited lowest first.
    /// </summary>
    void VisitWithin<TState>(Run run, Disc disc, ref TState state, QueryVisitor<TState> visit)
    {
        for (int at = run.From; at < run.To; at += ColumnBits.Word)
        {
            int count = Math.Min(ColumnBits.Word, run.To - at);

            for (ulong hits = Within(_x, _z, at, count, disc); hits != 0; hits &= hits - 1)
                visit(_slots[at + BitOperations.TrailingZeroCount(hits)], ref state);
        }
    }

    /// <summary>
    /// Visits the entries of <paramref name="run"/> that are not beyond <paramref name="disc"/>, in order, stopping as soon as
    /// <paramref name="visit"/> returns false.
    /// </summary>
    bool VisitWithinWhile<TState>(Run run, Disc disc, ref TState state, QueryWhileVisitor<TState> visit)
    {
        for (int at = run.From; at < run.To; at += ColumnBits.Word)
        {
            int count = Math.Min(ColumnBits.Word, run.To - at);

            for (ulong hits = Within(_x, _z, at, count, disc); hits != 0; hits &= hits - 1)
                if (!visit(_slots[at + BitOperations.TrailingZeroCount(hits)], ref state)) return false;
        }

        return true;
    }

    /// <summary>
    /// The mask of the <paramref name="count"/> entries from <paramref name="at"/> (at most <see cref="ColumnBits.Word"/>) that are not beyond
    /// <paramref name="disc"/>: bit i is entry <paramref name="at"/> + i. Sixteen entries a step with 512-bit vectors, eight with 256-bit, four with
    /// 128-bit ones (ARM64), one at a time for the rest; each lane does the scalar test's subtractions, multiplications, addition and
    /// compare in its order (no fused multiply-add), so the mask is the same on every CPU.
    /// </summary>
    internal static ulong Within(float[] xs, float[] zs, int at, int count, Disc disc)
    {
        ulong beyond = 0;
        int i = 0;
        ref float x = ref MemoryMarshal.GetArrayDataReference(xs);
        ref float z = ref MemoryMarshal.GetArrayDataReference(zs);

        // The same test at three widths: a platform split. Short runs still use the narrower vectors.
        if (Vector512.IsHardwareAccelerated && count >= Vector512<float>.Count)
        {
            var (cx, cz, r2) = (Vector512.Create(disc.X), Vector512.Create(disc.Z), Vector512.Create(disc.Radius2));
            for (; i + Vector512<float>.Count <= count; i += Vector512<float>.Count)
            {
                var dx = Vector512.LoadUnsafe(ref x, (nuint)(at + i)) - cx;
                var dz = Vector512.LoadUnsafe(ref z, (nuint)(at + i)) - cz;
                beyond |= Vector512.GreaterThan(dx * dx + dz * dz, r2).ExtractMostSignificantBits() << i;
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            var (cx, cz, r2) = (Vector256.Create(disc.X), Vector256.Create(disc.Z), Vector256.Create(disc.Radius2));
            for (; i + Vector256<float>.Count <= count; i += Vector256<float>.Count)
            {
                var dx = Vector256.LoadUnsafe(ref x, (nuint)(at + i)) - cx;
                var dz = Vector256.LoadUnsafe(ref z, (nuint)(at + i)) - cz;
                beyond |= (ulong)Vector256.GreaterThan(dx * dx + dz * dz, r2).ExtractMostSignificantBits() << i;
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            var (cx, cz, r2) = (Vector128.Create(disc.X), Vector128.Create(disc.Z), Vector128.Create(disc.Radius2));
            for (; i + Vector128<float>.Count <= count; i += Vector128<float>.Count)
            {
                var dx = Vector128.LoadUnsafe(ref x, (nuint)(at + i)) - cx;
                var dz = Vector128.LoadUnsafe(ref z, (nuint)(at + i)) - cz;
                beyond |= (ulong)Vector128.GreaterThan(dx * dx + dz * dz, r2).ExtractMostSignificantBits() << i;
            }
        }

        for (; i < count; i++)
            if (Beyond(xs[at + i], zs[at + i], disc)) beyond |= 1UL << i;

        return ~beyond & ColumnBits.Low(count);
    }

    /// <summary>
    /// Whether the point (<paramref name="x"/>, <paramref name="z"/>) is beyond <paramref name="disc"/> on the ground plane (false for a NaN
    /// distance).
    /// </summary>
    static bool Beyond(float x, float z, Disc disc)
    {
        float dx = x - disc.X, dz = z - disc.Z;

        return dx * dx + dz * dz > disc.Radius2;
    }

    #endregion
}
