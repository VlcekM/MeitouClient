using System.Numerics;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Weather;

namespace Meitou.Simulation.Population;

/// <summary>
/// The player's characters meet the factions round them (docs/game/factions-squads-towns.md "Factions met"; <c>FUN_14085a8d0</c>,
/// <c>FUN_1408593d0</c>): on its turn (one tick in <see cref="PopulationSettings.CheckEveryTicks"/>, by slot), each one not unconscious, dead or
/// carried meets the faction of every character within its sight range on the ground plane, seen or not, the dead, the down and animals too, and of
/// its fight target. Inside town walls (a gate code above 0, docs/game/pathfinding.md "Gate codes") 500 takes the place of the outdoor sight.
/// The look is a parallel read of the last tick's state that lists, for each character on its turn, the factions its side did not know yet; the
/// serial apply then meets them in character and slot order, so the sides' known lists grow in the order the one-by-one scan made.
/// </summary>
internal sealed class FactionsMet
{
    #region Constants

    /// <summary>
    /// A sense update that finds this many characters in sight range also takes everyone within <see cref="CrowdReach"/> (<c>FUN_1407866d0</c>).
    /// </summary>
    const int CrowdCount = 40;

    /// <summary>
    /// The reach within which a crowded sense update also takes everyone (see <see cref="CrowdCount"/>).
    /// </summary>
    const float CrowdReach = 250;

    /// <summary>
    /// The characters on their turn one job looks at.
    /// </summary>
    const int TurnsPerJob = 32;

    #endregion

    #region State

    /// <summary>
    /// A faction a side is to meet.
    /// </summary>
    readonly record struct Meeting(PlayerFaction Side, int Faction);

    /// <summary>
    /// What one job works with: the meetings it found, in order, and the unknown factions found round the character it is looking at.
    /// </summary>
    sealed class Job
    {
        /// <summary>
        /// The meetings of the job's characters, in their order.
        /// </summary>
        public readonly List<Meeting> Meetings = [];

        /// <summary>
        /// The slots round the character looked at whose faction its side does not know: slot, squared distance and faction.
        /// </summary>
        public readonly List<(int Slot, float D2, int Faction)> Unknown = [];
    }

    /// <summary>
    /// The state of a grid query: the characters within the reach of a point, counted within the sight range, and those of a faction not known yet.
    /// </summary>
    struct Around
    {
        /// <summary>
        /// The ground-plane position of every slot (<see cref="FactionsMet._positions"/>).
        /// </summary>
        public Vector2[] Positions;

        /// <summary>
        /// The faction of every slot (<see cref="FactionsMet._factions"/>).
        /// </summary>
        public int[] Factions;

        /// <summary>
        /// The point on the ground plane.
        /// </summary>
        public Vector2 At;

        /// <summary>
        /// The squared reach of the query.
        /// </summary>
        public float Reach2;

        /// <summary>
        /// The squared sight range.
        /// </summary>
        public float Range2;

        /// <summary>
        /// The factions the looking side knows.
        /// </summary>
        public IReadOnlySet<int> Known;

        /// <summary>
        /// How many characters are within the sight range.
        /// </summary>
        public int InRange;

        /// <summary>
        /// Takes the characters of unknown factions.
        /// </summary>
        public List<(int Slot, float D2, int Faction)> Unknown;

        /// <summary>
        /// Notes a character within the reach: counted when within the range, kept when its faction is not known.
        /// </summary>
        public static void Visit(int slot, ref Around state)
        {
            float d2 = Vector2.DistanceSquared(state.At, state.Positions[slot]);
            if (d2 >= state.Reach2) return;

            if (d2 < state.Range2) state.InRange++;

            int faction = state.Factions[slot];
            if (faction >= 0 && !state.Known.Contains(faction)) state.Unknown.Add((slot, d2, faction));
        }
    }

    /// <summary>
    /// The characters in a job of the first pass (<see cref="Gather"/>).
    /// </summary>
    const int SlotsPerGather = 512;

    /// <summary>
    /// The ground-plane position of every slot as of the last tick, gathered once for the pass: the grid query reads these in place of each
    /// candidate's table entry.
    /// </summary>
    Vector2[] _positions = [];

    /// <summary>
    /// The faction of every slot (-1: none, or no character), gathered with <see cref="_positions"/>.
    /// </summary>
    int[] _factions = [];

    /// <summary>
    /// The jobs' scratch, one per job of the pass (a job runs on one thread).
    /// </summary>
    Job[] _jobs = [];

    /// <summary>
    /// The pass's inputs, set for the jobs of one <see cref="Run"/>.
    /// </summary>
    World? _world;

    /// <summary>
    /// The combat system, whose fight targets are met too (null: none).
    /// </summary>
    CombatSystem? _fights;

    /// <summary>
    /// The lock system, whose gate regions shorten the sight inside town walls (null: none).
    /// </summary>
    LockSystem? _locks;

    /// <summary>
    /// The turns' period and first slot of the pass.
    /// </summary>
    int _every, _first;

    #endregion

    #region Pass

    /// <summary>
    /// Runs the pass of this tick: every character whose slot is on the turn looks, then the sides meet what they found.
    /// </summary>
    public void Run(World world, CombatSystem? fights, LockSystem? locks, int checkEveryTicks)
    {
        if (!world.Player.Exists) return;

        (_world, _fights, _locks) = (world, fights, locks);
        _every = Math.Max(1, checkEveryTicks);
        _first = (int)(world.Tick % _every);

        int turns = Math.Max(0, (world.Characters.Previous.Length - _first + _every - 1) / _every);
        int jobs = (turns + TurnsPerJob - 1) / TurnsPerJob;
        if (_jobs.Length < jobs) PrepareJobs(jobs);

        if (jobs > 0) GatherSlots(world);

        world.ParallelFor(jobs, World.ParallelFromJobs, Look);
        for (int j = 0; j < jobs; j++) Meet(_jobs[j]);

        _world = null;
    }

    /// <summary>
    /// Gathers every slot's position and faction (the first, parallel pass): a character's look reads those of hundreds round it, which are a few
    /// bytes each here and a cache line of two records each in the table.
    /// </summary>
    void GatherSlots(World world)
    {
        int length = world.Characters.HighWater;
        if (_positions.Length < length) (_positions, _factions) = (new Vector2[length * 2], new int[length * 2]);

        world.ParallelFor((length + SlotsPerGather - 1) / SlotsPerGather, World.ParallelFromJobs, GatherJob);
    }

    /// <summary>
    /// Job <paramref name="j"/> of the first pass: the positions and factions of its slots.
    /// </summary>
    void GatherJob(int j)
    {
        var table = _world!.Characters;
        var prev = table.Previous;
        int end = Math.Min((j + 1) * SlotsPerGather, table.HighWater);
        for (int s = j * SlotsPerGather; s < end; s++)
        {
            _positions[s] = new Vector2(prev[s].Position.X, prev[s].Position.Z);
            _factions[s] = table.Cold(s)?.Faction ?? -1;
        }
    }

    /// <summary>
    /// Makes the scratch of <paramref name="jobs"/> jobs, keeping the ones made.
    /// </summary>
    void PrepareJobs(int jobs)
    {
        int made = _jobs.Length;
        Array.Resize(ref _jobs, jobs);
        for (int j = made; j < jobs; j++) _jobs[j] = new Job();
    }

    /// <summary>
    /// The apply (serial): the job's meetings, in order.
    /// </summary>
    static void Meet(Job job)
    {
        foreach (var (side, faction) in job.Meetings) side.Meet(faction);
    }

    #endregion

    #region Look

    /// <summary>
    /// Job <paramref name="j"/>: the characters on turn <c>j * TurnsPerJob</c> and the next ones, each listing what its side has yet to meet.
    /// </summary>
    void Look(int j)
    {
        var world = _world!;
        var job = _jobs[j];
        job.Meetings.Clear();
        int length = world.Characters.Previous.Length;

        for (int turn = j * TurnsPerJob, end = turn + TurnsPerJob; turn < end; turn++)
        {
            int i = _first + turn * _every;
            if (i >= length) break;

            LookFrom(world, job, i);
        }
    }

    /// <summary>
    /// The character at slot <paramref name="i"/> on its turn: its unknown factions round it, then its fight target's.
    /// </summary>
    void LookFrom(World world, Job job, int i)
    {
        var table = world.Characters;
        var prev = table.Previous;
        if (!prev[i].Alive || table.Cold(i) is not { } cold || !PopulationSystem.MeetsFactions(cold)) return;
        if (world.Players.OfCharacter(cold) is not { InCreation: false } side) return;

        float range = SightRange(world, cold, prev[i].Position);
        LookAround(world, job, side, i, new Vector2(prev[i].Position.X, prev[i].Position.Z), range);

        if (_fights?.StateOf(new CharacterId(i, prev[i].Generation)) is { TargetSlot: >= 0 and var t } fight && t < prev.Length && prev[t].Alive
            && prev[t].Generation == fight.TargetGeneration && table.Cold(t) is { } target && target.Faction >= 0
            && !side.KnownFactions.Contains(target.Faction))
        {
            job.Meetings.Add(new Meeting(side, target.Faction));
        }
    }

    /// <summary>
    /// How far the character senses from <paramref name="at"/>: the indoor sight inside town walls, else the outdoor one by its race and the weather,
    /// both by the daylight.
    /// </summary>
    float SightRange(World world, CharacterCold cold, Vector3 at) =>
        (_locks?.Regions?.CodeAt(at) > 0
            ? SightMap.IndoorSight * WeatherSystem.SightFactor(cold)
            : AggroSystem.RangeOf(cold, AggroSystem.OutdoorSight))
        * (0.5f + 0.5f * world.Sight.Daylight);

    /// <summary>
    /// Lists the factions <paramref name="side"/> does not know yet of the characters within <paramref name="range"/> of character
    /// <paramref name="i"/> at <paramref name="at"/> on the ground plane, or within <see cref="CrowdReach"/> when it finds <see cref="CrowdCount"/>
    /// of them (itself included, as the grid lookup's count is), in slot order. The characters come from the grid (the last tick's positions).
    /// </summary>
    void LookAround(World world, Job job, PlayerFaction side, int i, Vector2 at, float range)
    {
        float reach = MathF.Max(range, CrowdReach);
        job.Unknown.Clear();
        var gather = new Around
        {
            Positions = _positions, Factions = _factions, At = at, Reach2 = reach * reach, Range2 = range * range, Known = side.KnownFactions,
            Unknown = job.Unknown,
        };
        world.Grid.Query(at.X, at.Y, reach, ref gather, Around.Visit);
        if (job.Unknown.Count == 0) return;

        if (gather.InRange >= CrowdCount) range = MathF.Max(range, CrowdReach);

        job.Unknown.Sort(static (a, b) => a.Slot.CompareTo(b.Slot));
        foreach (var (slot, d2, faction) in job.Unknown)
        {
            if (slot != i && d2 < range * range) job.Meetings.Add(new Meeting(side, faction));
        }
    }

    #endregion
}
