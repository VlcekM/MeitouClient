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
    /// Each turn searches a whole sight radius. A few turns can cover hundreds of grid columns even when few player slots are due.
    /// </summary>
    const int TurnsPerJob = 2;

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
        /// Character table read directly by the query (no whole-table pre-gather needed when few player characters are on their turn).
        /// </summary>
        public CharacterTable Table;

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
            int faction = state.Table.FactionColumn[slot];
            bool unknown = faction >= 0 && !state.Known.Contains(faction);

            // An already known neighbour matters only until the crowded sense can no longer extend the range.
            if (!unknown && (state.Range2 >= state.Reach2 || state.InRange >= CrowdCount)) return;

            var pos = state.Table.Previous[slot].Position;
            float d2 = Vector2.DistanceSquared(state.At, new Vector2(pos.X, pos.Z));
            if (d2 >= state.Reach2) return;

            if (d2 < state.Range2) state.InRange++;
            if (unknown) state.Unknown.Add((slot, d2, faction));
        }
    }

    /// <summary>
    /// Player character slots due on the current tick, collected before any parallel work so ticks with no due players return immediately.
    /// </summary>
    readonly List<(int Slot, CharacterCold Cold, PlayerFaction Side)> _dueSlots = [];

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

    #endregion

    #region Pass

    /// <summary>
    /// Runs the pass of this tick: every character whose slot is on the turn looks, then the sides meet what they found.
    /// </summary>
    public void Run(World world, CombatSystem? fights, LockSystem? locks, int checkEveryTicks)
    {
        if (!world.Player.Exists) return;

        int every = Math.Max(1, checkEveryTicks);
        int first = (int)(world.Tick % every);
        var table = world.Characters;
        var prev = table.Previous;
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            if (slot >= prev.Length || slot % every != first) continue;
            if (!prev[slot].Alive || table.Cold(slot) is not { } cold || !PopulationSystem.MeetsFactions(cold)) continue;
            if (world.Players.OfCharacter(cold) is not { InCreation: false } side) continue;

            _dueSlots.Add((slot, cold, side));
        }

        if (_dueSlots.Count == 0) return;

        (_world, _fights, _locks) = (world, fights, locks);
        int jobs = (_dueSlots.Count + TurnsPerJob - 1) / TurnsPerJob;
        if (_jobs.Length < jobs) PrepareJobs(jobs);

        world.ParallelFor(jobs, World.ParallelFromJobs, Look);
        for (int j = 0; j < jobs; j++) Meet(_jobs[j]);

        _dueSlots.Clear();
        _world = null;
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
        job.Meetings.Clear();
    }

    #endregion

    #region Look

    /// <summary>
    /// Job <paramref name="j"/>: the due player characters in its slice, each listing what its side has yet to meet.
    /// </summary>
    void Look(int j)
    {
        var world = _world!;
        var job = _jobs[j];
        int start = j * TurnsPerJob;
        int end = Math.Min(start + TurnsPerJob, _dueSlots.Count);
        for (int k = start; k < end; k++)
        {
            var (slot, cold, side) = _dueSlots[k];
            LookFrom(world, job, slot, cold, side);
        }
    }

    /// <summary>
    /// The character at slot <paramref name="i"/> on its turn: its unknown factions round it, then its fight target's.
    /// </summary>
    void LookFrom(World world, Job job, int i, CharacterCold cold, PlayerFaction side)
    {
        var table = world.Characters;
        var prev = table.Previous;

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
            Table = world.Characters, At = at, Reach2 = reach * reach, Range2 = range * range, Known = side.KnownFactions,
            Unknown = job.Unknown,
        };
        world.Grid.QueryWithin(at.X, at.Y, reach, ref gather, Around.Visit);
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
