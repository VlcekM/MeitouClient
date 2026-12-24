using System.Numerics;

namespace Meitou.Simulation.Cadence;

/// <summary>
/// How many characters a cadence pass found in each tier, and how many of them it skipped.
/// </summary>
record struct CadenceTally(int Near, int Middle, int Far, int Skipped, int Walking = 0, int Visible = 0, int IdleTown = 0)
{
    /// <summary>
    /// The two tallies together.
    /// </summary>
    public static CadenceTally operator +(CadenceTally a, CadenceTally b) =>
        new(a.Near + b.Near, a.Middle + b.Middle, a.Far + b.Far, a.Skipped + b.Skipped,
            a.Walking + b.Walking, a.Visible + b.Visible, a.IdleTown + b.IdleTown);
}

/// <summary>
/// The far cadence's step columns (docs/simulation.md "Far cadence"): per slot, the ticks this tick's step covers (0: skipped this tick) and the
/// tick of its last step. A pass over a range of slots writes each slot's tier into a byte column (<see cref="Classify"/>), then takes the steps
/// from that column a <see cref="ColumnBits.Word"/> of slots at a time (<see cref="TakeSteps"/>): a compare per tier gives the slots of the tier
/// as a bit mask, the turn test <c>(tick + slot) % period == 0</c> is one mask per period, and the two combined are the slots that step. The
/// masks' bit counts are the tally. A range reads the last tick's state and writes only its own slots, so ranges may run side by side.
/// </summary>
sealed class CadenceSteps
{
    #region Columns

    /// <summary>
    /// Per slot, the ticks this tick's step covers (0: skipped this tick).
    /// </summary>
    byte[] _ticks = [];
    /// <summary>
    /// The tick of each slot's last step.
    /// </summary>
    long[] _last = [];
    /// <summary>
    /// Each slot's kind for the pass under way: its <see cref="CadenceTier"/>, with <see cref="Asleep"/> added for one that gets no turn, or
    /// <see cref="Dead"/>.
    /// </summary>
    byte[] _kinds = [];

    /// <summary>
    /// The kind of a slot with no living character.
    /// </summary>
    const byte Dead = 0xFF;
    /// <summary>
    /// Added to the tier of a sleeping squad's member whose tier has turns: it gets none (it stands still away from the camera and the led
    /// characters).
    /// </summary>
    const byte Asleep = 0x10;

    /// <summary>
    /// The ticks a slot's step covers this tick, 0 when skipped; a slot the cadence has not seen yet steps.
    /// </summary>
    public int Ticks(int slot) => slot < _ticks.Length ? _ticks[slot] : 1;

    /// <summary>
    /// Whether a slot is a sleeping squad's member that gets no turn at all (<see cref="Asleep"/>), not only skipped this tick.
    /// </summary>
    public bool StandsStill(int slot) => Ticks(slot) == 0 && _kinds[slot] != Dead && (_kinds[slot] & Asleep) != 0;

    /// <summary>
    /// Whether a slot is on the full clock, including players' interaction partners.
    /// </summary>
    public bool FullRate(int slot) => (uint)slot < (uint)_kinds.Length && _kinds[slot] == (byte)CadenceTier.Near;

    /// <summary>
    /// Whether a slot the cadence has seen last stepped before <paramref name="tick"/>.
    /// </summary>
    public bool SteppedBefore(int slot, long tick) => slot < _last.Length && _last[slot] < tick;

    /// <summary>
    /// The step column of the slots 0..<paramref name="count"/>-1 (the cadence has seen them: <see cref="Grow"/>).
    /// </summary>
    public ReadOnlySpan<byte> Column(int count) => _ticks.AsSpan(0, count);

    /// <summary>
    /// Makes the columns hold <paramref name="n"/> slots; a new slot steps.
    /// </summary>
    public void Grow(int n)
    {
        if (_ticks.Length >= n) return;

        int size = Math.Max(n, _ticks.Length * 2);
        int was = _ticks.Length;
        Array.Resize(ref _ticks, size);
        Array.Resize(ref _last, size);
        Array.Resize(ref _kinds, size);
        _ticks.AsSpan(was).Fill(1);
    }

    /// <summary>
    /// Every one of the first <paramref name="n"/> slots steps, a tick's worth (the cadence went off).
    /// </summary>
    public void AllStep(int n) => _ticks.AsSpan(0, n).Fill(1);

    #endregion

    #region Pass

    /// <summary>
    /// The slots one job of the pass takes: a whole number of words, so no word is shared by two jobs.
    /// </summary>
    const int Block = 8 * ColumnBits.Word;
    /// <summary>
    /// What each job of the pass under way counted.
    /// </summary>
    CadenceTally[] _tallies = [];
    /// <summary>
    /// The world and the zones the pass under way reads, and how many slots it covers.
    /// </summary>
    (World World, CadenceZones Zones, int Slots) _pass;
    /// <summary>
    /// The pass over one block, made once (<see cref="StepBlock"/>).
    /// </summary>
    Action<int>? _stepBlock;

    /// <summary>
    /// Sets the step of the first <paramref name="n"/> slots for this tick from their tiers' periods (<see cref="CadenceZones.PeriodOf"/>, as of
    /// its <see cref="CadenceZones.Gather"/>), a block of slots a job on the workers; returns the tiers' counts and how many are skipped.
    /// </summary>
    public CadenceTally Step(World world, CadenceZones zones, int n)
    {
        int jobs = (n + Block - 1) / Block;
        if (_tallies.Length < jobs) _tallies = new CadenceTally[jobs];

        _pass = (world, zones, n);
        world.ParallelFor(jobs, World.ParallelFromJobs, _stepBlock ??= StepBlock);
        var tally = default(CadenceTally);
        for (int job = 0; job < jobs; job++) tally += _tallies[job];

        return tally;
    }

    /// <summary>
    /// The pass over the slots of block <paramref name="job"/>.
    /// </summary>
    void StepBlock(int job)
    {
        var (world, zones, slots) = _pass;
        int from = job * Block, to = Math.Min(from + Block, slots);
        Classify(world, zones, from, to);
        _tallies[job] = TakeSteps(world.Tick, zones, from, to);
    }

    /// <summary>
    /// Writes each slot's kind: dead, or its tier, marked asleep when its tier has turns and it is a sleeping squad's member.
    /// </summary>
    void Classify(World world, CadenceZones zones, int from, int to)
    {
        var table = world.Characters;
        var alive = table.PreviousAlive;
        ReadOnlySpan<float> x = table.PreviousX, y = table.PreviousY, z = table.PreviousZ;

        for (int i = from; i < to; i++)
        {
            if (alive[i] == 0)
            {
                _kinds[i] = Dead;
                continue;
            }

            var cold = table.Cold(i);
            var tier = zones.TierOf(i, new Vector3(x[i], y[i], z[i]), cold, world);
            bool asleep = zones.PeriodOf(tier) > 1 && cold is { IsPlayer: true } && world.Squads.IsDormant(cold.SquadId);
            _kinds[i] = (byte)((int)tier | (asleep ? Asleep : 0));
        }
    }

    /// <summary>
    /// Takes the steps of the range from its kinds, a word of slots at a time.
    /// </summary>
    CadenceTally TakeSteps(long tick, CadenceZones zones, int from, int to)
    {
        int middle = zones.PeriodOf(CadenceTier.Middle), far = zones.PeriodOf(CadenceTier.Far);
        var tally = default(CadenceTally);
        var dormant = _pass.World.Characters.PreviousDormant;

        for (int at = from; at < to; at += ColumnBits.Word)
        {
            int count = Math.Min(ColumnBits.Word, to - at);
            var word = _kinds.AsSpan(at, count);
            ulong dead = ColumnBits.Equal(word, Dead), nearOnes = ColumnBits.Equal(word, (byte)CadenceTier.Near);
            ulong middleOnes = ColumnBits.Equal(word, (byte)CadenceTier.Middle), farOnes = ColumnBits.Equal(word, (byte)CadenceTier.Far);
            ulong steps = nearOnes | middleOnes & Turns(tick + at, middle) | farOnes & Turns(tick + at, far);

            ulong active = ColumnBits.Equal(dormant.Slice(at, count), 0);
            tally.Near += BitOperations.PopCount(nearOnes & active);
            tally.Middle += Count(word, CadenceTier.Middle, middleOnes, active);
            tally.Far += Count(word, CadenceTier.Far, farOnes, active);
            if (zones.Busy) steps |= BusySteps(zones, word, tick + at, active, ref tally);

            tally.Skipped += BitOperations.PopCount(~dead & ~steps & ColumnBits.Low(count));
            Write(at, count, dead, steps, tick, zones.LongestStep);
        }

        return tally;
    }

    /// <summary>
    /// Count a sleeping squad in its tier but omit characters in unloaded zones.
    /// </summary>
    static int Count(ReadOnlySpan<byte> word, CadenceTier tier, ulong awake, ulong active) =>
        BitOperations.PopCount(active & (awake | ColumnBits.Equal(word, (byte)((int)tier | Asleep))));

    /// <summary>
    /// Extra tiers on a loaded server, spread by slot like the two distant tiers.
    /// </summary>
    static ulong BusySteps(CadenceZones zones, ReadOnlySpan<byte> word, long first, ulong active, ref CadenceTally tally)
    {
        ulong walking = ColumnBits.Equal(word, (byte)CadenceTier.Walking);
        ulong visible = ColumnBits.Equal(word, (byte)CadenceTier.Visible);
        ulong idle = ColumnBits.Equal(word, (byte)CadenceTier.IdleTown);

        tally.Walking += BitOperations.PopCount(walking & active);
        tally.Visible += BitOperations.PopCount(visible & active);
        tally.IdleTown += BitOperations.PopCount(idle & active);

        return walking & Turns(first, zones.PeriodOf(CadenceTier.Walking))
            | visible & Turns(first, zones.PeriodOf(CadenceTier.Visible))
            | idle & Turns(first, zones.PeriodOf(CadenceTier.IdleTown));
    }

    /// <summary>
    /// The slots of the word starting at tick + slot <paramref name="first"/> whose turn it is at <paramref name="period"/>: every one at a period
    /// of 1, else those where tick + slot is a multiple of the period.
    /// </summary>
    static ulong Turns(long first, int period)
    {
        if (period <= 1) return ulong.MaxValue;

        ulong bits = 0;
        for (int b = (int)((period - first % period) % period); b < ColumnBits.Word; b += period) bits |= 1UL << b;

        return bits;
    }

    /// <summary>
    /// Writes one word's steps: a stepping slot's step covers the ticks since its last (at most <paramref name="longest"/>), a skipped one's is 0,
    /// and a dead slot steps a tick's worth from this tick on, so a character spawned into it starts with a whole step.
    /// </summary>
    void Write(int at, int count, ulong dead, ulong steps, long tick, int longest)
    {
        _ticks.AsSpan(at, count).Clear();

        for (ulong bits = steps; bits != 0; bits &= bits - 1)
        {
            int slot = at + BitOperations.TrailingZeroCount(bits);
            _ticks[slot] = (byte)Math.Clamp(tick - _last[slot], 1, longest);
            _last[slot] = tick;
        }

        for (ulong bits = dead; bits != 0; bits &= bits - 1)
        {
            int slot = at + BitOperations.TrailingZeroCount(bits);
            _ticks[slot] = 1;
            _last[slot] = tick;
        }
    }

    #endregion
}
