using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Production;

/// <summary>
/// The production jobs of a server's decision look as a look round (docs/simulation.md "Look rounds"; <b>Engine</b>): before the look, each
/// character whose turn it is has its production jobs checked on a worker, in list order down to the first that can run, and with none its implicit
/// job picked (<see cref="ProductionSystem.ImplicitPick"/>). Each worker writes only its own characters' answers, so there is nothing to grant; the
/// look reads them, and asks itself what the round left open: a check that would write (<see cref="ProductionSystem.ChecksReadOnly"/>), a character
/// out of its turn.
/// </summary>
internal sealed class ProductionJobRound(ProductionSystem owner, IEligibleJobSource jobs)
{
    /// <summary>
    /// Characters per worker job: one's checks cost a few microseconds up to a few hundred (a builder's search).
    /// </summary>
    const int SlotsPerJob = 4;

    /// <summary>
    /// One character's answers, reused look to look.
    /// </summary>
    sealed class Answers
    {
        /// <summary>
        /// The round they are of (<see cref="_open"/>).
        /// </summary>
        public int Round;

        /// <summary>
        /// The character answered for (a slot freed and taken again holds another).
        /// </summary>
        public CharacterId Id;

        /// <summary>
        /// Per job of its list: its check, null while the round left it open.
        /// </summary>
        public (PermaJob? Job, DecisionCheck? Check)[] Checks = [];

        /// <summary>
        /// The task when the round looked. Popping an order or ending a stumble before the serial check can change it.
        /// </summary>
        public (RunningTask? Running, byte Task) AtLook;

        /// <summary>
        /// Whether its implicit job was picked, and the pick (null: none holds).
        /// </summary>
        public (bool Made, (TaskType Type, string Site)? Job) Pick;

        /// <summary>
        /// Opens them in <paramref name="round"/> for the character <paramref name="id"/> with <paramref name="jobs"/> jobs, nothing answered yet.
        /// </summary>
        public void Open(int round, CharacterId id, int jobs)
        {
            (Round, Id) = (round, id);
            Pick = default;
            if (Checks.Length < jobs) Checks = new (PermaJob?, DecisionCheck?)[Math.Max(jobs, 8)];
            else Array.Clear(Checks);
        }
    }

    /// <summary>
    /// The characters of the running round, ascending.
    /// </summary>
    readonly List<int> _turns = [];

    /// <summary>
    /// The answers by slot; those of the open round count.
    /// </summary>
    Answers?[] _answers = [];

    /// <summary>
    /// The number of the open round (0: none is open) and of the last one.
    /// </summary>
    int _open, _last;

    /// <summary>
    /// Checks the production jobs of the characters among <paramref name="slots"/> that have any, or that an implicit job may hold, before the look.
    /// Not while a code mod's hook would run on a worker: the look then asks everything itself.
    /// </summary>
    public void Begin(World world, IReadOnlyList<int> slots)
    {
        End();
        if (HooksActive(world)) return;

        _open = ++_last;
        _turns.Clear();
        var table = world.Characters;
        for (int k = 0; k < slots.Count; k++)
        {
            int slot = slots[k];
            var cold = table.Cold(slot)!;
            if (!DecisionSystem.Decides(cold) && !cold.Jobs.Exists(IsProduction)) continue;

            Take(slot, table.IdOf(slot), cold);
        }

        if (_turns.Count == 0) return;

        owner.PrepareJobChecks(world);
        try
        {
            world.ParallelFor((_turns.Count + SlotsPerJob - 1) / SlotsPerJob, parallelFrom: 2, job =>
            {
                int end = Math.Min((job + 1) * SlotsPerJob, _turns.Count);
                for (int k = job * SlotsPerJob; k < end; k++) Answer(world, _turns[k]);
            });
        }
        finally
        {
            owner.EndJobChecks();
        }
    }

    /// <summary>
    /// The look is over: its answers are dropped, so a later ask runs the finders again.
    /// </summary>
    public void End()
    {
        _open = 0;
        owner.EndJobChecks();
    }

    /// <summary>
    /// The round's check of job <paramref name="k"/> of the character at <paramref name="slot"/>; null when it has none.
    /// </summary>
    public DecisionCheck? CheckOf(World world, int slot, int k) =>
        AnswersOf(world, slot) is { } answers && k < answers.Checks.Length && answers.Checks[k] is ({ } job, { } check)
            && ReferenceEquals(job, world.Characters.Cold(slot)!.Jobs[k]) ? check : null;

    /// <summary>
    /// Whether the round picked the implicit job of the character at <paramref name="slot"/>, and the pick (null: none holds).
    /// </summary>
    public bool PickOf(World world, int slot, out (TaskType Type, string Site)? pick)
    {
        pick = null;
        if (AnswersOf(world, slot) is not { Pick.Made: true } answers) return false;

        pick = answers.Pick.Job;
        return true;
    }

    /// <summary>
    /// The open round's answers for the character at <paramref name="slot"/>; null when it took no turn.
    /// </summary>
    Answers? AnswersOf(World world, int slot)
    {
        if (_open == 0 || slot >= _answers.Length || _answers[slot] is not { } answers) return null;

        var table = world.Characters;
        if (answers.Round != _open || answers.Id != table.IdOf(slot)) return null;
        if (answers.AtLook.Task != table.Next[slot].Task || !ReferenceEquals(answers.AtLook.Running, table.Cold(slot)!.Running)) return null;

        return answers;
    }

    /// <summary>
    /// Whether a code mod's hook takes part in a production check: those run on the tick thread only.
    /// </summary>
    static bool HooksActive(World world) =>
        world.StorageHooks.Active || world.ProductionHolds.Active || world.DitchItemFilters.Active || world.BedFilters.Active
            || world.Furniture.HasRegistered;

    /// <summary>
    /// Whether the round checks <paramref name="job"/>: one of <see cref="ProductionSystem"/>'s own act-outs. A follow job looks its character up in
    /// a loaded save, which writes, and costs little.
    /// </summary>
    static bool IsProduction(PermaJob job) => PermaJobs.Runs(job.Type);

    /// <summary>
    /// The character at <paramref name="slot"/> takes a turn: its answers opened.
    /// </summary>
    void Take(int slot, CharacterId id, CharacterCold cold)
    {
        if (_answers.Length <= slot) Array.Resize(ref _answers, Math.Max(slot + 1, _answers.Length * 2));

        (_answers[slot] ??= new Answers()).Open(_open, id, cold.Jobs.Count);
        _turns.Add(slot);
    }

    /// <summary>
    /// One character's answers, on a worker: the job of a fetch walk alone while it runs on (<see cref="DecisionSystem.TripJob"/>), else its jobs in
    /// order down to the first that can run, and with none its implicit job.
    /// </summary>
    void Answer(World world, int slot)
    {
        var cold = world.Characters.Cold(slot)!;
        if (InventoryPause.JobsWait(world, cold)) return;

        var answers = _answers[slot]!;
        answers.AtLook = (cold.Running, world.Characters.Next[slot].Task);
        int trip = DecisionSystem.TripJob(world, slot, cold);
        if (trip >= 0 && Check(world, slot, cold, trip, answers) is { Running: true }) return;

        int running = PermaJobs.ListJob(cold, (CharacterTask)world.Characters.Next[slot].Task) is { Implicit: false } run ? run.Job : -1;
        for (int k = 0; k < cold.Jobs.Count; k++)
        {
            var check = answers.Checks[k].Check ?? Check(world, slot, cold, k, answers);

            // The job it is on, left to the look, most often goes on: what stands below it is then not asked.
            if (check is { Can: true } || check is null && k == running) return;
        }

        if (owner.PicksReadOnly(world, slot, cold)) answers.Pick = (true, owner.ImplicitPick(world, slot));
    }

    /// <summary>
    /// The check of job <paramref name="k"/> as the chooser makes it (<see cref="IEligibleJobSource.CanRunEligible"/>), kept in
    /// <paramref name="answers"/>; null when it is left to the look: not a production job, one the chooser does not ask its contributor about, or one
    /// whose check would write.
    /// </summary>
    DecisionCheck? Check(World world, int slot, CharacterCold cold, int k, Answers answers)
    {
        var job = cold.Jobs[k];
        if (!IsProduction(job) || !ReferenceEquals(world.Decisions.JobSourceOf(job.Type), jobs)) return null;
        if (!PermaJobs.SwitchLets(world, cold, job.Type) || !TaskStart.Eligible(world, cold, job.Type)) return null;
        if (ListTests.JobSkipped(world, slot, job, out _) || !owner.ChecksReadOnly(world, slot, cold, job)) return null;

        var check = jobs.CanRunEligible(world, slot, k);
        answers.Checks[k] = (job, check);
        return check;
    }
}
