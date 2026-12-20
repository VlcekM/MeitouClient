using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;

namespace Meitou.Simulation.FirstAid;

/// <summary>
/// A server's decision look of the medic job finders (docs/simulation.md "Look rounds"): before the serial look, each character whose think's turn
/// it is proposes what the finders its job list's checks may ask find (the jobs 58, 57 and 250, <see cref="FirstAidSystem.RunFinder"/>), on the
/// state at the start of the look; the grant keeps the answers, which the look's job checks read instead of running the finder
/// (<see cref="Answer"/>). A loaded entry of the second list (an order) runs its finder in the look: its answer may end the order. Claims are made
/// only at the starts, which ask again, so the grant drops nothing. The answers are dropped when the look ends.
/// </summary>
internal sealed class MedicJobRound(FirstAidSystem owner) : IRoundLook<MedicJobRound.Answers>
{
    #region Answers

    /// <summary>
    /// The finders one character's look may ask (<see cref="Answers.Found"/>'s bits): 58's patient finder, 57's with robotics, 250's splint finder.
    /// </summary>
    const int Medic = 1, Robotics = 2, Splint = 4;

    /// <summary>
    /// What one character's finders found, and which ran.
    /// </summary>
    internal struct Answers
    {
        /// <summary>
        /// The finders that ran (<see cref="Medic"/>, <see cref="Robotics"/>, <see cref="Splint"/>).
        /// </summary>
        public int Found;
        /// <summary>
        /// The patient finder's pick.
        /// </summary>
        public (int Slot, float Score) Patient;
        /// <summary>
        /// The patient finder's pick with robotics.
        /// </summary>
        public (int Slot, float Score) Robot;
        /// <summary>
        /// The splint finder's pick.
        /// </summary>
        public (int Slot, float Score) Splinted;
    }

    /// <summary>
    /// The answers of the open look, by slot (empty outside one).
    /// </summary>
    readonly Dictionary<int, Answers> _answers = [];

    /// <summary>
    /// What job row <paramref name="row"/>'s finder found for <paramref name="slot"/> in the open look; null when its look did not run it.
    /// </summary>
    public (int Slot, float Score)? Answer(int slot, TaskType row)
    {
        if (!_answers.TryGetValue(slot, out var answers)) return null;

        int finder = FinderOf(row);
        if ((answers.Found & finder) == 0) return null;

        return finder switch { Splint => answers.Splinted, Robotics => answers.Robot, _ => answers.Patient };
    }

    /// <summary>
    /// The finder of job row <paramref name="row"/> (<see cref="FirstAidSystem.RunFinder"/>'s choice).
    /// </summary>
    static int FinderOf(TaskType row) => row switch
    {
        TaskType.SplintJob => Splint,
        TaskType.JobRepairRobot => Robotics,
        _ => Medic,
    };

    /// <summary>
    /// The finders the job checks of <paramref name="cold"/>'s look may ask: those of the medic jobs in its job list.
    /// </summary>
    static int Wants(CharacterCold cold)
    {
        int wants = 0;
        foreach (var job in cold.Jobs)
        {
            if (FirstAidSystem.IsJobEntry(job.Type)) wants |= FinderOf(job.Type);
        }

        return wants;
    }

    #endregion

    #region Round

    /// <summary>
    /// The round.
    /// </summary>
    readonly LookRound<Answers> _round = new(slotsPerJob: 2);

    /// <summary>
    /// The squads' goal list at the start of the look (null outside the round).
    /// </summary>
    SquadGoals? _taken;

    /// <summary>
    /// Runs the round for the characters of <paramref name="slots"/> with a medic job, before the look: the slots the grid cannot place, the cage list
    /// and the squads' goal list made on the tick thread first.
    /// </summary>
    public void Begin(World world, IReadOnlyList<int> slots)
    {
        _answers.Clear();
        if (!TakeTurns(world, slots)) return;

        owner.BeginJobRound(world);
        _taken = SquadGoals.Of(world);
        try
        {
            _round.Run(world, this);
        }
        finally
        {
            _taken = null;
            owner.EndJobRound();
        }
    }

    /// <summary>
    /// The look is over: its answers are dropped.
    /// </summary>
    public void End() => _answers.Clear();

    /// <summary>
    /// Takes a turn for each of <paramref name="slots"/> whose look may ask a medic finder; false when none does.
    /// </summary>
    bool TakeTurns(World world, IReadOnlyList<int> slots)
    {
        _round.Begin();
        bool any = false;
        foreach (int s in slots)
        {
            if (Wants(world.Characters.Cold(s)!) == 0) continue;

            _round.Take(s);
            any = true;
        }

        return any;
    }

    /// <summary>
    /// Runs the finders the character's look may ask.
    /// </summary>
    void IRoundLook<Answers>.Propose(World world, int slot, ref Answers answers)
    {
        answers.Found = Wants(world.Characters.Cold(slot)!);
        if ((answers.Found & Medic) != 0) answers.Patient = owner.RunFinder(world, slot, _taken!, TaskType.JobMedic);
        if ((answers.Found & Robotics) != 0) answers.Robot = owner.RunFinder(world, slot, _taken!, TaskType.JobRepairRobot);
        if ((answers.Found & Splint) != 0) answers.Splinted = owner.RunFinder(world, slot, _taken!, TaskType.SplintJob);
    }

    /// <summary>
    /// Keeps the answers for the look.
    /// </summary>
    void IRoundLook<Answers>.Grant(World world, int slot, ref Answers answers) => _answers[slot] = answers;

    #endregion
}
