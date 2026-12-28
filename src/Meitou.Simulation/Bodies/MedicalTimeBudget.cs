
namespace Meitou.Simulation.Bodies;

/// <summary>
/// The original character loop's round-robin update budgets (<c>FUN_140786e30</c>, docs/game/game-loop.md "The character update budget"), kept
/// for the effects the simulation needs from them: a character inside a medical budget gets the frame time added to its medical time a second time
/// (<c>FUN_1405cfd90</c>), so the medical rates run 1 to 2 x dt (docs/game/character-stats.md "Time"); its sight pass takes its next sensed
/// character on that turn (slot <c>0x278</c>, <see cref="HadTurn"/>, docs/game/dialogue.md "Sight"); and the medical and periodic turns time
/// when a change of the top speed reaches the stats and the mover (<see cref="TopSpeedDelay"/>). One <see cref="World.FrameTick"/> stands for one
/// frame of that loop (every tick at 1x, the last of each <see cref="World.SpeedSteps"/> ticks at speed) and the occupied slots in slot order for
/// its character list; each medical turn adds the frame's time (<see cref="World.TickSeconds"/> x <see cref="World.SpeedSteps"/>) to
/// <see cref="CharacterCold.MedicalBudgetSeconds"/>. A character no time passes for (<see cref="World.StandsStill"/>) gets none: the original's loop
/// walks the active characters only, and what gathered over hours would come down as one step when it wakes, enough to kill it by an untreated
/// wound (#3413). Serial, once a tick, before the body step.
/// </summary>
public sealed class MedicalTimeBudget
{
    /// <summary>
    /// Turns a frame for the characters without the update flag (<c>+0xe4</c> clear).
    /// </summary>
    public const int UnflaggedTurns = 6;

    /// <summary>
    /// The flagged characters' turns a frame when a quarter of last frame's flagged count is under 5.
    /// </summary>
    public const int FlaggedTurnsMin = 4;

    /// <summary>
    /// Periodic updates a frame (slot <c>0xe8</c> <c>periodicUpdate</c>, every character, tier A).
    /// </summary>
    public const int PeriodicTurns = 8;

    /// <summary>
    /// Target length of one periodic round on a multiplayer server (frames, ticks at 1x): keeps movement speed updates (Sneak, encumbrance, gear,
    /// injuries) responsive when multiple players' loaded zones raise the alive count (#2394), while staying wide enough that movement XP does not
    /// round away (#1968).
    /// </summary>
    public const int ServerPeriodicRoundTicks = 12;

    /// <summary>
    /// The settings' <c>npc range</c> default (settings.cfg, docs/formats/settings.md): without a camera view, within it of the camera an NPC counts
    /// as in view and so flagged. Meitou flags every NPC within this distance of <see cref="World.ViewPosition"/>.
    /// </summary>
    public const float NpcRange = 3250;

    /// <summary>
    /// The unflagged budget's cursor: the list position of its last turn of a full round (-1: start from the head).
    /// </summary>
    int _unflaggedCursor = -1;
    /// <summary>
    /// The flagged budget's cursor, as <see cref="_unflaggedCursor"/>.
    /// </summary>
    int _flaggedCursor = -1;
    /// <summary>
    /// The periodic budget's cursor, as <see cref="_unflaggedCursor"/>.
    /// </summary>
    int _periodicCursor = -1;
    /// <summary>
    /// How many characters were flagged last frame (sets this frame's flagged turns).
    /// </summary>
    int _flaggedLastFrame;
    /// <summary>
    /// Per slot: whether it had a turn this frame (<see cref="HadTurn"/>).
    /// </summary>
    bool[] _turns = [];

    /// <summary>
    /// Medical turns in slot order for sight reactions later in the tick.
    /// </summary>
    internal readonly List<int> Observers = [];
    /// <summary>
    /// Per slot: the in-view flag as this frame's pass found it, with the generation it was found for (<see cref="InViewThisFrame"/>; Seen false:
    /// not looked at).
    /// </summary>
    (bool Seen, int Generation, bool InView)[] _inView = [];

    /// <summary>
    /// Slots currently leading a war campaign, gathered once per frame before <see cref="Classify"/> runs in parallel.
    /// </summary>
    readonly HashSet<int> _campaignLeaders = [];

    /// <summary>
    /// Cached delegate for <see cref="ClassifyBlock"/>, avoiding a per-frame closure allocation.
    /// </summary>
    Action<int>? _classifyJob;

    /// <summary>
    /// World read by <see cref="ClassifyBlock"/> during the current <see cref="Classify"/> pass.
    /// </summary>
    World? _classifyWorld;

    /// <summary>
    /// Combat system resolved once for <see cref="ClassifyBlock"/>.
    /// </summary>
    Combat.CombatSystem? _classifyCombat;

    /// <summary>
    /// Slots per parallel block in <see cref="Classify"/>.
    /// </summary>
    const int ClassifyBlockSize = 256;

    /// <summary>
    /// The flagged characters' turns this frame: a quarter of last frame's flagged count, at least <see cref="FlaggedTurnsMin"/> while that quarter
    /// is under 5.
    /// </summary>
    public static int FlaggedTurns(int flaggedLastFrame)
    {
        int quarter = flaggedLastFrame / 4;
        return quarter < 5 ? FlaggedTurnsMin : quarter;
    }

    /// <summary>
    /// The periodic updates this frame: <see cref="PeriodicTurns"/> in single-player (vanilla parity), scaled on a server so a full round finishes
    /// within <see cref="ServerPeriodicRoundTicks"/> frames (ticks at 1x) regardless of world population (#2394).
    /// </summary>
    public static int PeriodicTurnsFor(World world, int listed) =>
        world.Settings.Server is null ? PeriodicTurns : Math.Max(PeriodicTurns, (listed + ServerPeriodicRoundTicks - 1) / ServerPeriodicRoundTicks);

    /// <summary>
    /// Whether the character in <paramref name="slot"/> had a medical turn this frame.
    /// </summary>
    public bool HadTurn(int slot) => (uint)slot < (uint)_turns.Length && _turns[slot];

    /// <summary>
    /// The in-view flag of the character in <paramref name="slot"/> (of <paramref name="generation"/>) as this frame's pass set it, once a frame as
    /// in the original, so the movement and the animation step on the same time; null when the pass did not look at it (made since).
    /// </summary>
    internal bool? InViewThisFrame(int slot, int generation) =>
        (uint)slot < (uint)_inView.Length && _inView[slot] is { Seen: true } seen && seen.Generation == generation ? seen.InView : null;

    /// <summary>
    /// One frame of the budgets over the occupied slots, on a <see cref="World.FrameTick"/>: who gets a medical turn gets the frame's time again as
    /// medical time; the job runs the medical turns before the periodic ones (<c>FUN_140787940</c>'s list order). Between frames nobody has a turn,
    /// and the in-view flags stay the last frame's, as in the original.
    /// </summary>
    public void Run(World world)
    {
        var table = world.Characters;
        Observers.Clear();
        if (!world.FrameTick)
        {
            // Between the frames of a speed step nobody has a turn (World.FrameTick).
            Array.Clear(_turns);
            return;
        }

        int listed = table.Count;
        var unflaggedRound = new Round(_unflaggedCursor, UnflaggedTurns);
        var flaggedRound = new Round(_flaggedCursor, FlaggedTurns(_flaggedLastFrame));
        var periodicRound = new Round(_periodicCursor, PeriodicTurnsFor(world, listed));
        int flagged = 0;
        int position = 0;
        if (_turns.Length < table.HighWater) _turns = new bool[Math.Max(table.HighWater, 2 * _turns.Length)];
        Array.Clear(_turns);
        Classify(world);
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!_inView[i].Seen) continue;

            var cold = table.Cold(i)!;
            bool flag = _inView[i].InView;
            bool turn = flag ? flaggedRound.Take(position, listed) : unflaggedRound.Take(position, listed);
            _turns[i] = turn;
            if (flag) flagged++;
            if (turn && cold.Medical is { Dead: false } && !world.StandsStill(i))
                cold.MedicalBudgetSeconds += world.FrameSeconds(world.TickSeconds);

            if (turn)
            {
                Observers.Add(i);
                TopSpeedDelay.MedicalTurn(cold, flag);
            }

            if (periodicRound.Take(position, listed)) PeriodicTurn(cold);
            position++;
        }
        _unflaggedCursor = unflaggedRound.NextCursor;
        _flaggedCursor = flaggedRound.NextCursor;
        _periodicCursor = periodicRound.NextCursor;
        _flaggedLastFrame = flagged;
    }

    /// <summary>
    /// Visibility reads the previous tick. Workers fill disjoint ranges before the three ordered budget cursors advance.
    /// </summary>
    void Classify(World world)
    {
        var table = world.Characters;
        if (_inView.Length < table.HighWater) _inView = new (bool, int, bool)[Math.Max(table.HighWater, 2 * _inView.Length)];

        Array.Clear(_inView);
        GatherCampaignLeaders(world);
        _classifyWorld = world;
        _classifyCombat = world.SystemOf<Combat.CombatSystem>();
        try
        {
            world.ParallelFor((table.HighWater + ClassifyBlockSize - 1) / ClassifyBlockSize, World.ParallelFromJobs,
                _classifyJob ??= ClassifyBlock);
        }
        finally
        {
            _classifyWorld = null;
            _classifyCombat = null;
        }
    }

    /// <summary>
    /// Collects the slots currently leading a war campaign (<see cref="Ai.MissionFormation.LeaderOf"/>) once per frame so workers do not look up
    /// squads and platoons for every off-screen character.
    /// </summary>
    void GatherCampaignLeaders(World world)
    {
        _campaignLeaders.Clear();
        foreach (var platoon in world.Platoons.All)
        {
            if (platoon.Campaign is not { } campaign || campaign.Leader != platoon.Id) continue;
            if (Ai.MissionFormation.LeaderOf(world, campaign) is { } leader) _campaignLeaders.Add(leader);
        }
    }

    /// <summary>
    /// Classifies one contiguous block of character slots for <see cref="Classify"/>.
    /// </summary>
    void ClassifyBlock(int job)
    {
        var world = _classifyWorld!;
        var table = world.Characters;
        int end = Math.Min((job + 1) * ClassifyBlockSize, table.HighWater);
        for (int i = job * ClassifyBlockSize; i < end; i++)
        {
            ref readonly var row = ref table.Previous[i];
            if (!row.Alive || table.Cold(i) is not { } cold) continue;

            // Both the update and in-view flags are set for immune characters, otherwise both follow the camera tests.
            _inView[i] = (true, row.Generation, MedicalClock.InView(world, i, cold, row.Position, _classifyCombat, _campaignLeaders));
        }
    }

    /// <summary>
    /// A periodic update (<c>threadedUpdatePeriodic</c>, <c>FUN_1405d00b0</c>): the top speed's step, the movement XP the next body step trains, and
    /// the start of a waiting get-up order.
    /// </summary>
    static void PeriodicTurn(CharacterCold cold)
    {
        TopSpeedDelay.PeriodicTurn(cold);
        cold.PeriodicDue = true;
        if (cold.GetUpWait == Combat.GetUpWait.Waiting) cold.GetUpWait = Combat.GetUpWait.Due;
    }

    /// <summary>
    /// One budget's pass over the list: it continues after last frame's last turn, and the list's head takes what the tail leaves (the original's
    /// wrap rule).
    /// </summary>
    struct Round(int cursor, int turns)
    {
        /// <summary>
        /// The turns given so far this frame.
        /// </summary>
        int _taken;
        /// <summary>
        /// The list position of the last turn given (-1: none).
        /// </summary>
        int _last = -1;

        /// <summary>
        /// The next frame's cursor: the last turn of a full round, else -1 (start from the head).
        /// </summary>
        public readonly int NextCursor => _taken == turns ? _last : -1;

        /// <summary>
        /// Whether the character at list <paramref name="position"/> gets a turn: it lies after the cursor, or the turns so far are under what the
        /// tail after the cursor would leave of a full round (the cursor less the list length, plus one, plus the turns). The last turn of a full
        /// round becomes the next frame's cursor; a round that runs out of characters starts the next frame from the head.
        /// </summary>
        public bool Take(int position, int listed)
        {
            if (_taken >= turns || cursor >= position && _taken >= cursor - listed + 1 + turns) return false;
            _taken++;
            if (_taken == turns) _last = position;
            return true;
        }
    }
}