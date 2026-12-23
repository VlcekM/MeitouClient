using System.Numerics;

namespace Meitou.Simulation;

/// <summary>
/// What the parallel phases run over in a tick: the slots that take a turn, as dense ascending lists, and the partitions with each one's part of
/// the lists. A phase's loop walks its partition's list instead of testing every slot of the range, so a slot the far cadence skips, a dead one
/// and a dormant one cost it nothing. Made in the schedule from the last tick's alive and dormant columns (<see cref="HotColumns"/>) and the
/// cadence's step column, none of which changes again before the commit; a character spawned later in the tick is not alive in the last tick's
/// state, so no phase would have taken it either.
/// </summary>
sealed class PhaseSlots
{
    #region Lists

    /// <summary>
    /// The slots alive as of the last tick that step this tick, ascending.
    /// </summary>
    int[] _stepping = [];
    /// <summary>
    /// How many slots <see cref="_stepping"/> holds.
    /// </summary>
    int _steppingCount;
    /// <summary>
    /// The slots of <see cref="_stepping"/> that are not dormant, ascending.
    /// </summary>
    int[] _awake = [];
    /// <summary>
    /// How many slots <see cref="_awake"/> holds.
    /// </summary>
    int _awakeCount;

    /// <summary>
    /// The complete ordered candidate list for the schedule's decision pass.
    /// </summary>
    internal ReadOnlyMemory<int> AllAwake => _awake.AsMemory(0, _awakeCount);

    /// <summary>
    /// All slots alive at tick start that step this tick (dormant included), ascending.
    /// </summary>
    internal ReadOnlySpan<int> AllStepping => _stepping.AsSpan(0, _steppingCount);
    /// <summary>
    /// How many slots are alive as of the last tick and not dormant, whether or not they step this tick.
    /// </summary>
    int _activeCount;
    /// <summary>
    /// How many slots are alive as of the last tick and dormant.
    /// </summary>
    int _dormantCount;

    /// <summary>
    /// How many slots take a turn and are not dormant, over every partition.
    /// </summary>
    public int AwakeCount => _awakeCount;

    /// <summary>
    /// How many slots the tick simulates: alive as of the last tick and not dormant, each stepping as often as its tier.
    /// </summary>
    public int ActiveCount => _activeCount;

    /// <summary>
    /// How many slots are alive as of the last tick and dormant: no tick updates them.
    /// </summary>
    public int DormantCount => _dormantCount;

    /// <summary>
    /// Lists the slots that take a turn, from the columns of the slots in use: a word of slots at a time, the three tests are bit masks and the
    /// listed slots their set bits.
    /// </summary>
    public void Gather(ReadOnlySpan<byte> alive, ReadOnlySpan<byte> dormant, ReadOnlySpan<byte> steps)
    {
        int slots = alive.Length;
        if (_stepping.Length < slots) Grow(slots);

        _steppingCount = 0;
        _awakeCount = 0;
        _activeCount = 0;
        _dormantCount = 0;

        for (int at = 0; at < slots; at += ColumnBits.Word)
        {
            int count = Math.Min(ColumnBits.Word, slots - at);
            ulong living = ColumnBits.NonZero(alive.Slice(at, count)), asleep = ColumnBits.NonZero(dormant.Slice(at, count));
            ulong turn = living & ColumnBits.NonZero(steps.Slice(at, count));
            _steppingCount = Append(_stepping, _steppingCount, at, turn);
            _awakeCount = Append(_awake, _awakeCount, at, turn & ~asleep);

            // The host's figures (a server's dashboard): two bit counts a word.
            _activeCount += BitOperations.PopCount(living & ~asleep);
            _dormantCount += BitOperations.PopCount(living & asleep);
        }
    }

    /// <summary>
    /// Makes room for <paramref name="slots"/> slots in both lists.
    /// </summary>
    void Grow(int slots)
    {
        int size = Math.Max(slots, _stepping.Length * 2);
        _stepping = new int[size];
        _awake = new int[size];
    }

    /// <summary>
    /// Appends the slots of a word (its first slot <paramref name="at"/>) whose bit is set; returns the list's new count.
    /// </summary>
    static int Append(int[] list, int count, int at, ulong bits)
    {
        for (; bits != 0; bits &= bits - 1) list[count++] = at + BitOperations.TrailingZeroCount(bits);

        return count;
    }

    #endregion

    #region Partitions

    /// <summary>
    /// The partitions of the slots: contiguous ranges that together cover every slot in use.
    /// </summary>
    Partition[] _partitions = [];
    /// <summary>
    /// Where each partition's slots start in <see cref="_stepping"/>, and after the last where they end.
    /// </summary>
    int[] _steppingFrom = [0];
    /// <summary>
    /// Where each partition's slots start in <see cref="_awake"/>, and after the last where they end.
    /// </summary>
    int[] _awakeFrom = [0];

    /// <summary>
    /// How many partitions there are.
    /// </summary>
    public int Count => _partitions.Length;

    /// <summary>
    /// Partition <paramref name="i"/>.
    /// </summary>
    public Partition this[int i] => _partitions[i];

    /// <summary>
    /// The slots of <paramref name="partition"/> that take a turn: alive as of the last tick and stepping, the dormant ones included.
    /// </summary>
    public ReadOnlySpan<int> Stepping(Partition partition) =>
        _stepping.AsSpan(_steppingFrom[partition.Index], _steppingFrom[partition.Index + 1] - _steppingFrom[partition.Index]);

    /// <summary>
    /// The slots of <paramref name="partition"/> that take a turn and are not dormant.
    /// </summary>
    public ReadOnlySpan<int> Awake(Partition partition) =>
        _awake.AsSpan(_awakeFrom[partition.Index], _awakeFrom[partition.Index + 1] - _awakeFrom[partition.Index]);

    /// <summary>
    /// Splits the <paramref name="slots"/> slots in use into partitions (after <see cref="Gather"/>): as many as <paramref name="most"/> allows,
    /// each holding the same number of awake slots, at least <paramref name="fewest"/>. The work of a phase is in its awake slots, and they are
    /// not spread evenly over the slots (a busy town's characters sit in neighbouring slots, a far or dormant region's cost nothing), so ranges
    /// of equal width would leave one worker with most of a phase. The ranges still cover every slot, for a loop that walks its range.
    /// </summary>
    public void Cut(int slots, int most, int fewest)
    {
        int wanted = Math.Max(1, Math.Min(most, _awakeCount / Math.Max(fewest, 1)));
        if (_partitions.Length != wanted) Resize(wanted);

        for (int i = 0; i < wanted; i++) _partitions[i] = new Partition(i, Edge(i, wanted, slots), Edge(i + 1, wanted, slots));

        Index(_stepping, _steppingCount, _steppingFrom);
        Index(_awake, _awakeCount, _awakeFrom);
    }

    /// <summary>
    /// The first slot of partition <paramref name="i"/> of <paramref name="wanted"/>: the first slot of its share of the awake list; the first
    /// partition starts at slot 0 and the one past the last at <paramref name="slots"/>.
    /// </summary>
    int Edge(int i, int wanted, int slots) =>
        i <= 0 ? 0
        : i >= wanted ? slots
        : _awake[(int)((long)_awakeCount * i / wanted)];

    /// <summary>
    /// Makes the partition arrays hold <paramref name="count"/> partitions.
    /// </summary>
    void Resize(int count)
    {
        _partitions = new Partition[count];
        _steppingFrom = new int[count + 1];
        _awakeFrom = new int[count + 1];
    }

    /// <summary>
    /// Finds where each partition's slots start in an ascending <paramref name="list"/>.
    /// </summary>
    void Index(int[] list, int count, int[] from)
    {
        int at = 0;
        for (int i = 0; i < _partitions.Length; i++)
        {
            while (at < count && list[at] < _partitions[i].Start) at++;

            from[i] = at;
        }

        from[_partitions.Length] = count;
    }

    #endregion
}
