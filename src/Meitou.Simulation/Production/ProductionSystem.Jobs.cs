using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;
using StorageUse = Meitou.Simulation.Items.StorageUse;

namespace Meitou.Simulation.Production;

/// <summary>
/// Job lists (Perma-Jobs; docs/simulation.md "Production", the original's rules in docs/game/ai-tasks.md "Perma-jobs"): the decision step takes the
/// first job of a player character's list that can run (ListJobs here is the production pick's contributor), so a higher job takes over as soon as it
/// can run and a blocked one passes to the next. Meitou runs Operating machine (87, the operator below), Operating automatic machine (152: an
/// operator that only hauls for it), Hauling to (124: a machine's output carried to the job's storage, CharacterTask.Haul; on an automatic machine
/// or another production building, its inputs fetched and put in, FilledByHauler), Engineer (125: ConstructionSystem builds the site or repairs
/// the door its finder picks) and Turret guard (234: manning the job's turret as an operator). Blocked uses one test for starting and for going on.
/// </summary>
public sealed partial class ProductionSystem
{
    /// <summary>
    /// A job's look-again period (ticks) that callers wait out; the chooser itself runs on the think's turn (<see cref="DecisionSystem.Look"/>,
    /// <c>AiSettings.ThinkEveryTicks</c>) or when asked.
    /// </summary>
    public const int JobCheckTicks = 10;

    /// <summary>
    /// The production checks of a server's decision look (null: no chooser asks this system).
    /// </summary>
    ProductionJobRound? _jobRound;

    /// <summary>
    /// Cached operator counts by site during an open <see cref="ProductionJobRound"/> (null outside a round), built once per look in
    /// <see cref="PrepareJobChecks"/> so worker checks avoid rescanning <see cref="ColdColumn.Operator"/> per job.
    /// </summary>
    OperatorCounts? _roundOperators;

    /// <summary>
    /// Reused index backing <see cref="_roundOperators"/> across look rounds.
    /// </summary>
    readonly OperatorCounts _roundOperatorPool = new();

    /// <summary>
    /// Gives each player character named a job of the order's type on its site (when the site exists); a type a code mod offers on buildings goes
    /// by its offer (<see cref="GiveOffered"/>).
    /// </summary>
    void AddJobs(World world, AddJob add)
    {
        if (world.SystemOf<PlayerSystem>()?.Extensions?.JobOffers.Find(o => o.Type == add.Type) is { } offer)
        {
            GiveOffered(world, add, offer);
            return;
        }

        string siteId = CanonicalSiteId(world, add.Site);

        // A door's repair with Shift gives the engineer job on the door (FUN_1407fc6e0's 95, whose job is 125).
        bool door = world.Fixtures.Find(siteId) is { Kind: Locks.FixtureKind.Door };
        bool corpseDisposal = add.Type == TaskType.FeedCorpseIntoMachine && OrderedMachine(world, siteId) is not null;
        if (!door && !corpseDisposal && (Site(world, siteId) ?? TownMachineSite(world, siteId)) is null) return;
        var table = world.Characters;
        foreach (var id in world.Ordered(add, add.Characters))
        {
            if (table.TryResolveNext(id, out int slot) && table.Cold(slot) is { } cold)
                PermaJobs.Give(cold, add.Type, new PermaJob(add.Type, siteId));
        }
    }

    /// <summary>
    /// A code mod's offered job (docs/modding.md "Mod jobs"): when the site is a finished building of an owner the offer is for
    /// (<see cref="ModJobOffer.OwnedBy"/>) and of one of the offer's records, each living player character named that the offer is for takes the job there (<see cref="PermaJobs.GiveOffered"/>).
    /// </summary>
    void GiveOffered(World world, AddJob add, ModJobOffer offer)
    {
        if (world.Buildings.Find(add.Site) is not { Complete: true } site) return;
        if (!offer.OwnedBy(site.Owner, world.Players.FactionIndexOf(add)) || !offer.On(site.Record)) return;

        var table = world.Characters;
        foreach (var id in world.Ordered(add, add.Characters))
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            if (cold is { IsPlayer: true, DiedTick: < 0 } && offer.Takes(CharacterFacts.Animal(cold)))
                PermaJobs.GiveOffered(cold, offer.Type, site.Id);
        }
    }

    /// <summary>
    /// Gives a character the job an order makes (a first aid on a robot makes the Robotics job).
    /// </summary>
    void AddOrderJobs(World world, AddOrderJob add)
    {
        var table = world.Characters;
        var ordered = add.Ordered;

        // A first aid on a robot is the original's robot repair order (60), whose job is Robotics.
        if (ordered == TaskType.FirstAidOrder && table.TryResolveNext(add.Target, out int t) && table.Cold(t)?.Race is { IsRobot: true })
            ordered = TaskType.FirstAidRobot;

        // Follow (31) and Bodyguard (45) on a character become the jobs that follow it (docs/game/ai-tasks.md "Finders of the jobs": they act on the
        // job's own target).
        bool onCharacter = ordered is TaskType.Bodyguard or TaskType.StayCloseToTarget;
        foreach (var id in world.Ordered(add, add.Characters))
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            if (!onCharacter) PermaJobs.Give(cold, ordered, PermaJob.Untargeted(ordered));
            else if (id != add.Target && table.IsAlive(add.Target))
            {
                PermaJobs.Give(cold, ordered, PermaJob.OfCharacter(ordered, add.Target));

                // The order giver then drops what would close a circle back to the ordered character (FUN_1405c8c10), whether or not the job was new.
                MovementSystem.BreakCircle(world, id);
            }
        }
    }

    /// <summary>
    /// Removes a job from a character's list.
    /// </summary>
    void RemoveJobAt(World world, RemoveJob remove)
    {
        var table = world.Characters;
        if (table.TryResolveNext(remove.Character, out int slot)) RemoveJob(world, slot, remove.Index);
    }

    /// <summary>
    /// Takes the job at <paramref name="index"/> out of a character's list (the list's X, and the circle break of <see cref="MovementSystem"/>): the
    /// task of the job it is on ends, the running index follows (serial phases only).
    /// </summary>
    internal static void RemoveJob(World world, int slot, int index)
    {
        var table = world.Characters;
        if (table.Cold(slot) is not { } cold || (uint)index >= (uint)cold.Jobs.Count) return;
        if (PermaJobs.ListJob(cold, (CharacterTask)table.Next[slot].Task) is { Implicit: false } on && on.Job == index) End(world, slot);
        cold.Jobs.RemoveAt(index);
        DecisionSystem.Request(cold);

        // Any job's provenance keeps pointing at its job; a treatment, lift or loot whose job left the list runs on as a job pass's (no index).
        if (cold.Running is { Source: TaskSource.Job, Implicit: false, Job: >= 0 } job && job.Job >= index)
            cold.Running = job with { Job = job.Job == index ? -1 : job.Job - 1 };
    }

    /// <summary>
    /// Moves a job within a character's list.
    /// </summary>
    void MoveJobTo(World world, MoveJob move)
    {
        if (!world.Characters.TryResolveNext(move.Character, out int slot) || world.Characters.Cold(slot) is not { } cold) return;
        int count = cold.Jobs.Count;
        if ((uint)move.From >= (uint)count || (uint)move.To >= (uint)count || move.From == move.To) return;
        var job = cold.Jobs[move.From];
        cold.Jobs.RemoveAt(move.From);
        cold.Jobs.Insert(move.To, job);
        DecisionSystem.Replan(cold);

        // The job's provenance keeps pointing at it.
        if (cold.Running is not { Source: TaskSource.Job, Implicit: false, Job: >= 0 } run) return;
        int k = run.Job;
        if (k == move.From) k = move.To;
        else if (move.From < k && k <= move.To) k--;
        else if (move.To <= k && k < move.From) k++;
        if (k != run.Job) cold.Running = run with { Job = k };
    }

    /// <summary>
    /// Sets the per-job Haul to storage reach (<see cref="PermaJob.HaulReach"/>) of a production or hauling job in the character's list and replans.
    /// </summary>
    void SetJobHaulReachAt(World world, SetJobHaulReach set)
    {
        if (set.Reach is { } reach && !Enum.IsDefined(reach)) return;
        if (!world.Characters.TryResolveNext(set.Character, out int slot) || world.Characters.Cold(slot) is not { } cold) return;
        if ((uint)set.Index >= (uint)cold.Jobs.Count) return;

        var job = cold.Jobs[set.Index];
        if (!PermaJobs.HasHaulReach(job.Type) || job.HaulReach == set.Reach) return;

        cold.Jobs[set.Index] = job with { HaulReach = set.Reach };
        DecisionSystem.Replan(cold);
    }

    /// <summary>
    /// The per-job Haul to storage override of <paramref name="cold"/>'s currently running list job, or null to follow the faction's
    /// <see cref="PlayerFaction.HaulReach"/>.
    /// </summary>
    internal static HaulReach? RunningJobReach(CharacterCold cold) =>
        cold.Running is { Source: TaskSource.Job, Implicit: false, Job: >= 0 } run && run.Job < cold.Jobs.Count
            ? cold.Jobs[run.Job].HaulReach
            : null;

    /// <summary>
    /// The production pick's list jobs as the decision step's contributor (<see cref="IJobSource"/>, step 5; 234 also step 3): Operating machine 87,
    /// Operating automatic machine 152, Hauling to 124, Training 97, Turret guard 234, Engineer 125 and the follow jobs 31, 45, 289; and the carrying
    /// jobs 138, 137, 223, 273 (<see cref="ErrandJobs"/>). A job runs while <see cref="Runnable"/> holds; one that no longer does and that nothing
    /// replaces ends (<see cref="End"/>).
    /// </summary>
    void IDecisionOwner.RegisterSources(DecisionSystem decisions)
    {
        var jobs = new ListJobs(this);
        _jobRound = new ProductionJobRound(this, jobs);
        foreach (var type in (ReadOnlySpan<TaskType>)[TaskType.OperateMachinery, TaskType.OperateAutomaticMachinery, TaskType.OperateStorage,
            TaskType.UseTrainingDummy, TaskType.ManATurretPlayerJob, TaskType.JobBuilder, TaskType.Bodyguard, TaskType.StayCloseToTarget,
            TaskType.Unnamed289])
            decisions.RegisterJob(type, jobs);

        var errands = new ErrandJobs(this);
        foreach (var type in (ReadOnlySpan<TaskType>)[TaskType.FindADeadGuy, TaskType.DeadGuysGoInThePot, TaskType.PickupIntruders,
            TaskType.PickupIntrudersTown])
            decisions.RegisterJob(type, errands);

        decisions.Register(new BedCommitment(this));
        decisions.Register(new SitCommitment(this));
        decisions.Register(new ImplicitJobs(this));
    }

    /// <summary>
    /// The production's job contributor (<see cref="IJobSource"/>) of the list's job types.
    /// </summary>
    sealed class ListJobs(ProductionSystem owner) : IEligibleJobSource, ILookRoundSource
    {
        /// <summary>
        /// A server's decision look: the checks of <paramref name="slots"/> run as a look round before it (<see cref="ProductionJobRound"/>).
        /// </summary>
        public void BeginLook(World world, IReadOnlyList<int> slots) => owner._jobRound!.Begin(world, slots);

        /// <summary>
        /// The decision look is over: its answers are dropped.
        /// </summary>
        public void EndLook() => owner._jobRound!.End();

        /// <summary>
        /// Whether list job <paramref name="k"/> can run (or runs already) for the character.
        /// </summary>
        public DecisionCheck CanRun(World world, int slot, int k) =>
            owner._jobRound!.CheckOf(world, slot, k) ?? Check(world, slot, k, eligible: false);

        /// <summary>
        /// The chooser has checked the switch and repertoire for this job already.
        /// </summary>
        public DecisionCheck CanRunEligible(World world, int slot, int k) =>
            owner._jobRound!.CheckOf(world, slot, k) ?? Check(world, slot, k, eligible: true);

        /// <summary>
        /// Whether the job can run, including a fight that belongs to a follow job.
        /// </summary>
        DecisionCheck Check(World world, int slot, int k, bool eligible)
        {
            var table = world.Characters;
            var cold = table.Cold(slot)!;
            var task = (CharacterTask)table.Next[slot].Task;
            var type = cold.Jobs[k].Type;
            bool extraRuns = world.Decisions.ExtraRuns(world, slot);
            bool runs = !extraRuns && PermaJobs.ListJob(cold, task) is { Implicit: false } on && on.Job == k;
            if (!extraRuns && PermaJobs.Follows(type) && cold.Running is { Source: TaskSource.Job, Implicit: false } follow && follow.Job == k
                && PermaJobs.Follows(follow.Row))
            {
                // Its fight is a step of the row (31 and 45 need state 16, which 13 gives): it runs; once over, the follow is taken up again.
                if (task == CharacterTask.Attack && follow.Runs(task)) return DecisionCheck.Runs;
                if (MovementSystem.FightStepOver(table, slot, cold))
                    return FollowedBy(world, slot, cold, k) is not null ? DecisionCheck.Run : DecisionCheck.No("its character is gone");
            }

            // One carried or down looks at no job (and keeps the one it is on); a carrier looks at most (AbleFor).
            bool onErrand = owner._errands.ContainsKey(table.IdOf(slot));
            if (!AbleFor(cold, type, task, onErrand)) return runs ? DecisionCheck.Runs : DecisionCheck.No("carried, down, or carrying for it");

            // 234's effect (using the turret) is planned through 146, whose list B has !158: not while a melee attacker is within 40
            // (docs/game/ai-tasks.md "Precedence").
            if (type == TaskType.ManATurretPlayerJob && world.SystemOf<CombatSystem>() is { } combat
                && CharacterFacts.ImmediateThreat(combat, world, slot))
                return DecisionCheck.No("a melee threat within 40 (146 needs !158)");

            if (!eligible && (!TaskStart.Eligible(world, cold, type) || !PermaJobs.SwitchLets(world, cold, type)))
                return DecisionCheck.Blocked("blocked", default);

            if (PermaJobs.Follows(type)) return FollowCheck(world, slot, cold, k, runs);

            // The engineer job goes on with the work it is on, whatever its finder would pick from here. When that work is out of range the job
            // plans again, so it starts on the finder's pick.
            bool replans = runs && type == TaskType.JobBuilder;
            if (replans && owner.EngineerGoesOn(world, slot, cold)) return DecisionCheck.Runs;
            if (!owner.Runnable(world, slot, cold, k, out var stuck)) return DecisionCheck.Blocked("blocked", stuck);

            return runs && !replans ? DecisionCheck.Runs : DecisionCheck.Run;
        }

        /// <summary>
        /// A follow job resolves its charge once for both the follow and its defence.
        /// </summary>
        static DecisionCheck FollowCheck(World world, int slot, CharacterCold cold, int k, bool runs)
        {
            if (FollowedBy(world, slot, cold, k) is not { } charge)
            {
                // A character only down is followed again once up, and a loaded one not found yet may still be: only one that left the world is gone.
                var target = cold.Jobs[k].Character;
                bool gone = !target.IsNone && !world.Characters.TryResolveNext(target, out _);
                return DecisionCheck.Blocked("blocked", gone ? Stuck(JobStuckKind.NoOneToFollow) : default);
            }

            if (Defends(world, slot, cold.Jobs[k].Type, charge) is { } foe)
                return foe.IsNone ? DecisionCheck.No("its plan's 13 has no attacker it can fight") : DecisionCheck.Run;

            return runs ? DecisionCheck.Runs : DecisionCheck.Run;
        }

        /// <summary>
        /// A follow job whose row's plan starts with 13 (<see cref="FollowDefence"/>: its character threatened within 40, for 45 also itself): the
        /// attacker it fights, <see cref="CharacterId.None"/> when the plan fails; null when the row plans no fight.
        /// </summary>
        static CharacterId? Defends(World world, int slot, TaskType type, CharacterId charge)
        {
            if (!FollowDefence.Wanted(world, slot, type, charge)) return null;

            return FollowDefence.Foe(world, slot, type, charge);
        }

        /// <summary>
        /// Starts list job <paramref name="k"/> for the character: a follow job whose fight is over follows again, one whose plan starts with 13
        /// follows (unless it does already) and fights the attacker from the next tick (<see cref="FollowDefence.Start"/>).
        /// </summary>
        public void Start(World world, int slot, int k)
        {
            var table = world.Characters;
            var cold = table.Cold(slot)!;
            if (MovementSystem.FightStepOver(table, slot, cold) && cold.Running is { Source: TaskSource.Job } run && run.Job == k
                && MovementSystem.FollowAgain(world, slot, cold))
                return;

            var type = cold.Jobs[k].Type;
            if (!PermaJobs.Follows(type) || FollowedBy(world, slot, cold, k) is not { } charge
                || Defends(world, slot, type, charge) is not { IsNone: false } foe)
            {
                owner.StartJob(world, slot, k);
                return;
            }

            bool follows = cold.Running is { Source: TaskSource.Job, Task: CharacterTask.Follow } on && on.Job == k;
            if (!follows) owner.StartJob(world, slot, k);
            FollowDefence.Start(world, slot, foe, type, TaskSource.Job, k);
        }

        /// <summary>
        /// A Turret guard (234, kind 2) is urgent while enemies are sensed (AI <c>+0xbc</c>, the senses' <c>numEnemies</c>,
        /// <see cref="SenseBlock.Enemies"/>; <c>FUN_14050e5b0</c>).
        /// </summary>
        public bool Urgent(World world, int slot, int k) =>
            world.Characters.Cold(slot)!.Jobs[k].Type == TaskType.ManATurretPlayerJob && CharacterFacts.Senses(world, slot) is { Enemies: > 0 };

        /// <summary>
        /// Ends the character's list job.
        /// </summary>
        public void Stop(World world, int slot, int k) => End(world, slot);
    }

    /// <summary>
    /// The chooser's committed stop before step 5 (<c>FUN_140510ef0</c>, <b>Verified</b>; docs/game/ai-tasks.md "Perma-jobs"): the implicit 153
    /// "Sleep when injured" job is a priority-2 goal with the commit flag, so while its commitment runs the job list and the implicit jobs are not
    /// asked, and a list job that turns runnable does not get the sleeper up (#1034). Orders, urgent jobs and the priority-3 goals are asked before it.
    /// </summary>
    sealed class BedCommitment(ProductionSystem owner) : IDecisionSource
    {
        /// <summary>
        /// The trace name.
        /// </summary>
        public string Name => "153 Going to bed (committed)";
        /// <summary>
        /// Step 5, the jobs.
        /// </summary>
        public DecisionStep Step => DecisionStep.Jobs;
        /// <summary>
        /// Before the list (its key 0).
        /// </summary>
        public int Key => -1;

        /// <summary>
        /// Runs while the character's bed trip or sleep is committed (<see cref="BedCommitted"/>).
        /// </summary>
        public DecisionCheck CanRun(World world, int slot) =>
            owner.BedCommitted(world, slot) ? DecisionCheck.Runs : DecisionCheck.No("not committed to a bed");

        /// <summary>
        /// Nothing to start: it only keeps the running job.
        /// </summary>
        public void Start(World world, int slot) { }
    }

    /// <summary>
    /// The chooser's committed stop above priority 0 (<c>FUN_140510ef0</c>, <b>Verified</b>; docs/game/ai-tasks.md "Perma-jobs"): the implicit 275
    /// "Sit when idle" job is a priority-1 goal that commits, so while its commitment runs a sitter the implicit pass no longer offers the seat to
    /// (selected, holding position, the switch or option off) stays seated (#2740). The job list, the implicit jobs and the priority-2 goals are asked
    /// before it, so any of them still takes the sitter up.
    /// </summary>
    sealed class SitCommitment(ProductionSystem owner) : IDecisionSource
    {
        /// <summary>
        /// The trace name.
        /// </summary>
        public string Name => "275 Sitting around (committed)";
        /// <summary>
        /// Step 6, the fallback.
        /// </summary>
        public DecisionStep Step => DecisionStep.Fallback;
        /// <summary>
        /// After the priority-2 goals, before the priority-1 ones (<see cref="Ladder.FluffKeys"/>).
        /// </summary>
        public int Key => Ladder.FluffKeys - 1;

        /// <summary>
        /// Runs while the character's seat is committed (<see cref="SitCommitted"/>).
        /// </summary>
        public DecisionCheck CanRun(World world, int slot) =>
            owner.SitCommitted(world, slot) ? DecisionCheck.Runs : DecisionCheck.No("not committed to a seat");

        /// <summary>
        /// Nothing to start: it only keeps the running job.
        /// </summary>
        public void Start(World world, int slot) { }
    }

    /// <summary>
    /// The implicit jobs (squad AI options) as step 5's source after the list (the original's lowest keys, <c>FUN_14050e5b0</c>): a character idle,
    /// on a standing task or on a job's task (a list job's that could not run on, or an implicit one) takes the one <see cref="ImplicitPick"/> gives;
    /// it runs while that is the one it is on (the same type and site). One on an implicit job that no longer holds ends it (<see cref="Passed"/>:
    /// the original rebuilds the entry on every pass, so nothing carries over).
    /// </summary>
    sealed class ImplicitJobs(ProductionSystem owner) : IDecisionSource
    {
        /// <summary>
        /// What the last <see cref="CanRun"/> picked: the tick, the slot, the job type and its site (tick -1: nothing).
        /// </summary>
        (long Tick, int Slot, TaskType Type, string Site) _picked = (-1, -1, TaskType.None, "");

        /// <summary>
        /// The trace name.
        /// </summary>
        public string Name => "Implicit jobs";
        /// <summary>
        /// Step 5, the jobs.
        /// </summary>
        public DecisionStep Step => DecisionStep.Jobs;
        /// <summary>
        /// After the list (its key 0).
        /// </summary>
        public int Key => 1;

        /// <summary>
        /// Whether an implicit job can run for the character: one out of a fight, idle, on a standing task or on a job's task, that
        /// <see cref="ImplicitPick"/> gives a job.
        /// </summary>
        public DecisionCheck CanRun(World world, int slot)
        {
            var table = world.Characters;
            var cold = table.Cold(slot)!;
            var task = (CharacterTask)table.Next[slot].Task;
            if (NoPick(cold, task) is { } no) return no;

            var pick = owner._jobRound!.PickOf(world, slot, out var made) ? made : owner.ImplicitPick(world, slot);
            if (pick is not { } chosen) return DecisionCheck.No("none holds");

            var job = PermaJobs.ListJob(cold, task);
            string? current = chosen.Type == TaskType.DitchAllResources ? cold.HaulTo : cold.OperateSite;
            if (job is { Implicit: true } && chosen.Type == job.Row && chosen.Site == current) return DecisionCheck.Runs;
            _picked = (world.Tick, slot, chosen.Type, chosen.Site);
            return DecisionCheck.Run;
        }

        /// <summary>
        /// The answer of a character no implicit job is looked for: in a fight, on another plan's task, carried or down (null: one is).
        /// </summary>
        public static DecisionCheck? NoPick(CharacterCold cold, CharacterTask task)
        {
            var job = PermaJobs.ListJob(cold, task);
            if (task == CharacterTask.Attack || cold.InCombat) return DecisionCheck.No("fighting");
            if (job is null && task is not (CharacterTask.Idle or CharacterTask.Wander or CharacterTask.Follow)) return DecisionCheck.No("busy");
            if (Able(cold)) return null;

            return job is { Implicit: true } ? DecisionCheck.Runs : DecisionCheck.No("carried or down");
        }

        /// <summary>
        /// Starts the implicit job <see cref="CanRun"/> picked this tick.
        /// </summary>
        public void Start(World world, int slot)
        {
            if (_picked.Tick == world.Tick && _picked.Slot == slot) owner.StartImplicit(world, slot, _picked.Type, _picked.Site);
        }

        /// <summary>
        /// The step passed over it: a character on an implicit job that no longer holds ends it, unless it sits committed (<see cref="SitCommitment"/>
        /// keeps it further down), and a healed one asleep in a bed for no job (one loaded so) gets up (<see cref="GetsUpHealed"/>).
        /// </summary>
        public void Passed(World world, int slot, in DecisionCheck check)
        {
            var table = world.Characters;
            var cold = table.Cold(slot)!;
            if (!Able(cold) || owner.SitCommitted(world, slot)) return;

            var job = PermaJobs.ListJob(cold, (CharacterTask)table.Next[slot].Task);
            if (job is { Implicit: true } || job is null && owner.GetsUpHealed(world, slot, cold)) End(world, slot);
        }
    }

    /// <summary>
    /// The seats (<see cref="MachineRegistry.Seats"/>) within an idle character's walk (<see cref="FindSeat"/>), shared across workers until the
    /// layout changes.
    /// </summary>
    readonly MachineNeighborhood _chairs = new(MathF.Sqrt(ConstructionSystem.SourceRangeSquared));

    /// <summary>
    /// Supplier buckets cover the horizontal projection of the item finder's sphere.
    /// </summary>
    readonly MachineNeighborhood _sourcesInReach = new(MathF.Sqrt(ConstructionSystem.SourceRangeSquared));

    /// <summary>
    /// The storages (<see cref="MachineRegistry.Stores"/>) within the item finder's range, as <see cref="_sourcesInReach"/>.
    /// </summary>
    readonly MachineNeighborhood _storesInReach = new(MathF.Sqrt(ConstructionSystem.SourceRangeSquared));

    /// <summary>
    /// The put targets (<see cref="MachineRegistry.PutTargets"/>) within the storage finder's range, as <see cref="_sourcesInReach"/>.
    /// </summary>
    readonly MachineNeighborhood _putTargetsInReach = new(MathF.Sqrt(ConstructionSystem.SourceRangeSquared));

    /// <summary>
    /// How far (X/Z) from where it idles a character sits down on a chair that is not of the player town it stands in, such as one in a bought
    /// house (engine choice: the original's sitter looks in the player town it stands in only, <see cref="SeatTown"/>).
    /// </summary>
    public const float SeatRange = 600;

    /// <summary>
    /// How far a builder making room (<see cref="MakeRoom"/>) takes resources: a storage within the reach the game finds loose items in
    /// (<see cref="LooseSource.Radius"/>, 1200), so it ditches nearby and goes back to its work, not across the outpost (Meitou, #1675).
    /// </summary>
    internal const float MakeRoomRange = LooseSource.Radius;

    /// <summary>
    /// The implicit job of a character whose list has none to run (docs/game/ai-tasks.md "Perma-jobs": the original's lowest keys, in this order),
    /// with the jobs switch on and not sneaking (the tail has no slave test); Sleep and Sit not while it holds position, carries someone or is selected. <see cref="SquadAi.Ditch"/>: carried items a
    /// storage or machine takes go there (242; only with no queued orders). <see cref="SquadAi.Sleep"/>: an injured character lies in the bed the bed search
    /// finds (153, whose target finder it is, <b>Verified</b>; <see cref="Locks.FixtureRegistry.FindBed"/>) until healed (then 257 gets it up).
    /// <see cref="SquadAi.Sit"/>: a free chair (275, <see cref="FindSeat"/>). The one it is on is kept while it holds (a bed within
    /// <see cref="Locks.FixtureRegistry.BedSearchRange"/>). Distances are from the character.
    /// </summary>
    internal (TaskType Type, string Site)? ImplicitPick(World world, int slot)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        var options = SquadAiRules.For(world, cold);

        // None while sneaking (FUN_1405c9750; a fighting character is not Able anyway).
        if ((cold.Orders & CharacterOrders.Jobs) == 0 || (cold.Orders & CharacterOrders.Sneak) != 0 || options == SquadAi.None) return null;

        var at = table.Next[slot].Position;
        var on = PermaJobs.ListJob(cold, (CharacterTask)table.Next[slot].Task) is { Implicit: true } running ? running.Row : TaskType.None;
        if ((options & SquadAi.Ditch) != 0)
        {
            // The 242 entry is rebuilt every pass (FUN_14050e5b0): the trip goes on only while no order is queued and its target, one the
            // faction's Haul to storage still takes, still takes something carried.
            if (on == TaskType.DitchAllResources && cold.HaulTo is { } keep && !PlayerOrders.Holds(world, slot) && cold.Inventory is { } held
                && Site(world, keep) is { Complete: true } keptSite
                && world.Players.MayPick(cold, keptSite, world.Players.StoreReachOf(world, cold))
                && Ensure(world, keptSite) is { } keptStore && TakesDitched(world, cold, held, keptStore)
                && world.StorageRank(cold, keep, StorageUse.Put, DitchRecord(world, cold, held)) != StoragePriority.Forbidden)
                return (TaskType.DitchAllResources, keep);

            if (DitchStore(world, slot, cold, at) is { } store) return (TaskType.DitchAllResources, store);
        }

        // Sleep and Sit not while holding position (FUN_1402b2b90), carrying someone (+0x348) or selected by the player (FUN_1407f4d20, the
        // interface's selection set; FUN_14050e5b0, Verified).
        if (Orders.Holding(cold) || !cold.Carrying.IsNone || world.Players.Selects(table.IdOf(slot))) return null;
        if ((options & SquadAi.Sleep) != 0 && WantsBed(world, _towns, slot, cold) && Beds is not null)
        {
            if (on == TaskType.GoHomeAndGoToBed && cold.OperateSite is { } bed && world.Fixtures.Find(bed) is { } kept
                && Gap(kept.Position, at) <= Locks.FixtureRegistry.BedSearchRange)
                return (TaskType.GoHomeAndGoToBed, bed);

            if (Beds.FindFor(world, slot) is { } free) return (TaskType.GoHomeAndGoToBed, free.Id);
        }

        // Sit when idle passes over a seat closed to the public itself (BuildSite.Public, a code mod's reserved seat), as the AI goal's sitting
        // around does (Ai.IdleSeatPolicy); the building's own flag is not asked, so the player's people still sit in their private houses.
        if ((options & SquadAi.Sit) != 0)
        {
            CampaignTown? town = null;
            if (on == TaskType.SitAround && cold.OperateSite is { } seat && Site(world, seat) is { Public: true } kept
                && SeatInReach(world, slot, cold, kept, at, ref town))
                return (TaskType.SitAround, seat);

            if (FindSeat(world, slot, cold, at, ref town) is { } free) return (TaskType.SitAround, free);
        }

        return null;
    }

    /// <summary>
    /// The town whose seats an idle character takes wherever they stand in it: the one it stands in when its side owns it (275's finder
    /// <c>FUN_1408caf00</c>, <b>Verified</b>: the character's current town, vfunc 0x78, owned by a player's faction); none otherwise.
    /// </summary>
    CampaignTown SeatTown(World world, int slot, CharacterCold cold)
    {
        if (_towns is not { } towns) return CampaignTown.None;

        var town = Ai.AiSystem.StatusTownNow(towns, world, slot, cold);
        return !town.IsNone && world.Players.SideOwns(cold, town.Owner(world, towns)) ? town : CampaignTown.None;
    }

    /// <summary>
    /// Whether an idle character at <paramref name="at"/> goes to the seat <paramref name="site"/>: one of <paramref name="town"/>
    /// (<see cref="SeatTown"/>; <c>FUN_1408cebe0</c> keeps the pieces whose town it is, <see cref="TownLookup.TownOf"/>, whatever their distance)
    /// within the bound of a job's walk (<c>FUN_1405a3370</c>, docs/game/ai-tasks.md "Perma-jobs", Range), or any within <see cref="SeatRange"/>.
    /// The town is asked for with the first seat it matters to (null before).
    /// </summary>
    bool SeatInReach(World world, int slot, CharacterCold cold, BuildSite site, Vector3 at, ref CampaignTown? town)
    {
        if (Gap(site.Position, at) <= SeatRange) return true;
        if (!InFinderRange(site.Position, at)) return false;

        var own = town ??= SeatTown(world, slot, cold);
        return !own.IsNone && TownLookup.TownOf(world, site) == own;
    }

    /// <summary>
    /// The seat an idle character sits down on (275's finder <c>FUN_1408caf00</c>, <b>Verified</b>): in reach (<see cref="SeatInReach"/>), one it
    /// may use, open to the public itself, not one it just found no way to (<c>FUN_1405b0290</c>) and not taken by another, walkers to it included.
    /// The nearest, ties to the lower site id (engine choice: the original takes the first of an arbitrary order). Null when there is none.
    /// </summary>
    string? FindSeat(World world, int slot, CharacterCold cold, Vector3 at, ref CampaignTown? town)
    {
        if (world.Machines.Seats.Count == 0) return null;

        var seats = _chairs.WithinFor(world, SiteStamp(world), world.Machines.Seats, at, world.Players.OfCharacter(cold)?.Index ?? -1,
            includeOpen: true, world.Machines.SeatsRevision);

        // Outside a look round (the tick thread) the operators are counted once for this search, with the first seat that could do.
        bool counted = false;
        string? best = null;
        float bestGap = float.MaxValue;
        for (int k = 0; k < seats.Count; k++)
        {
            var m = seats[k];
            if (Site(world, m) is not { Complete: true, Public: true } site) continue;

            float gap = Gap(site.Position, at);
            if (gap > bestGap || (gap == bestGap && string.CompareOrdinal(m.Site, best) > 0) || !SeatInReach(world, slot, cold, site, at, ref town))
                continue;
            if (!world.Players.MayUse(cold, site) || cold.IsUnreachable(site.Id, world.Tick)) continue;
            if (_roundOperators is null)
            {
                BuildRoundOperators(world);
                counted = true;
            }
            if (!Free(world, slot, cold, site, m)) continue;

            (best, bestGap) = (m.Site, gap);
        }

        if (counted) _roundOperators = null;
        return best;
    }

    /// <summary>
    /// Whether a worker picks the character's implicit job (<see cref="ImplicitPick"/>, <see cref="ProductionJobRound"/>): the chooser looks for one,
    /// and the storage of the trip it is on has its machine, so the pick makes none.
    /// </summary>
    internal bool PicksReadOnly(World world, int slot, CharacterCold cold)
    {
        if (!DecisionSystem.Decides(cold)) return false;
        if (ImplicitJobs.NoPick(cold, (CharacterTask)world.Characters.Next[slot].Task) is not null) return false;

        return cold.HaulTo is not { } store || world.Machines.Find(store) is not null;
    }

    /// <summary>
    /// Whether the check of <paramref name="job"/> (<see cref="Runnable"/>) writes nothing, so a worker may make it (<see cref="ProductionJobRound"/>):
    /// for the engineer job, the towns whose materials it looks for are registered; for any other, its site is named by its own id and has its
    /// machine and a known power town.
    /// </summary>
    internal bool ChecksReadOnly(World world, int slot, CharacterCold cold, PermaJob job)
    {
        if (job.Type == TaskType.JobBuilder)
        {
            return world.SystemOf<PopulationSystem>()?.Data is not { } data
                || world.Fixtures.CandidateTownsRegistered(world, data, cold, world.Characters.Next[slot].Position);
        }

        if (job.Site is not { } id || CanonicalSiteId(world, id) != id || world.Machines.Find(id) is null) return false;

        return IsTownWork(id) || Site(world, id) is { } site && KnownPowerTown(world, site) is not null;
    }

    /// <summary>
    /// Makes the indexes the checks on the workers read (<see cref="ProductionJobRound"/>), on the tick thread.
    /// </summary>
    internal void PrepareJobChecks(World world)
    {
        world.Fixtures.PrepareBedSearches();
        TownBuildingIndex();
        BuildRoundOperators(world);
        _claims.BeginRound(world);
    }

    /// <summary>
    /// Clears the per-round operator count map and haul loads when <see cref="ProductionJobRound"/> closes.
    /// </summary>
    internal void EndJobChecks()
    {
        _roundOperators = null;
        _claims.EndRound();
    }

    /// <summary>
    /// Counts living operators per site once across <see cref="ColdColumn.Operator"/> for O(1) lookups during <see cref="ProductionJobRound"/>.
    /// </summary>
    void BuildRoundOperators(World world)
    {
        _roundOperatorPool.Gather(world);
        _roundOperators = _roundOperatorPool;
    }

    /// <summary>
    /// Operators per site for a single read-only sweep. Keep town keys separate so an AI workstation or layout piece needs no prefixed string.
    /// </summary>
    internal sealed class OperatorCounts
    {
        /// <summary>
        /// Player-built sites, indexed by site id.
        /// </summary>
        readonly Dictionary<string, (int Last, int Count)> _sites = new(StringComparer.Ordinal);

        /// <summary>
        /// Town workplaces and pieces, indexed by their unprefixed keys.
        /// </summary>
        readonly Dictionary<string, (int Last, int Count)> _town = new(StringComparer.Ordinal);

        /// <summary>
        /// Operators counted for a site, excluding the additional pretend users of training dummies, which are checked live.
        /// </summary>
        public int Count(string site)
        {
            if (!IsTownWork(site)) return _sites.GetValueOrDefault(site).Count;

            var key = site.AsSpan(TownWorkPrefix.Length);
            return _town.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out var entry) ? entry.Count : 0;
        }

        /// <summary>
        /// Each character contributes once to every site it works, even when it also holds that site as an AI post.
        /// </summary>
        public void Gather(World world)
        {
            _sites.Clear();
            _town.Clear();

            var table = world.Characters;
            foreach (int i in table.Slots(ColdColumn.Operator))
            {
                ref readonly var next = ref table.Next[i];
                if (!next.Alive || table.Cold(i) is not { } cold) continue;

                if (next.Task == (byte)CharacterTask.Operate && cold.OperateSite is { } site)
                {
                    var machine = world.Machines.Find(site);
                    if (OnOperateTask(in next, cold, site, machine)) AddSite(i, site, machine);
                }

                if (cold.Ai is not { } mind) continue;

                if (mind.WorkPost is { } post) AddWorkplace(i, post);
                if (mind.WorkOperate is { } work && !ReferenceEquals(work, mind.WorkPost)) AddWorkplace(i, work);
                if (PretendPiece(in next, cold) is { } piece) Add(_town, piece, i);
            }
        }

        /// <summary>
        /// Counts a work post or an AI's current workplace under the same id as <see cref="WorkSiteId"/>.
        /// </summary>
        void AddWorkplace(int slot, TownBuilding building)
        {
            if (building.RuntimeKey is { } site) AddSite(slot, site, null);
            else Add(_town, building.Key, slot);
        }

        /// <summary>
        /// Uses a machine's cached key when it has one. A workplace can be held before its machine exists.
        /// </summary>
        void AddSite(int slot, string site, Machine? machine)
        {
            if (IsTownWork(site)) Add(_town, machine?.Place ?? WorkplaceKey(site), slot);
            else Add(_sites, site, slot);
        }

        /// <summary>
        /// Within a single slot's turn, a second mention of the same key counts no extra operator.
        /// </summary>
        static void Add(Dictionary<string, (int Last, int Count)> counts, string key, int slot)
        {
            ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(counts, key, out bool exists);
            if (exists && entry.Last == slot) return;

            entry.Last = slot;
            entry.Count++;
        }
    }

    /// <summary>
    /// The training dummy's gain per second of the continuous entry (<b>Verified</b>, <c>UseableStuff</c> vfunc 0x4b0: <c>FUN_1408c64f0</c> with
    /// 2.0).
    /// </summary>
    public const float TrainingRate = 2;

    /// <summary>
    /// A user at a training dummy (<c>Task_UseTrainingDummy</c> slot 2 and <c>UseableStuff</c> vfunc 0x4b0, <b>Verified</b> by decompile): facing it,
    /// the building's <c>stat used</c> rises every tick through <see cref="XpService.Capped"/> at <see cref="TrainingRate"/>, up to the building's
    /// cap (<c>output rate</c>: MkI 6, MkII 11, MkIII 16, whose descriptions promise levels 5, 10 and 15, <b>Observed</b>; the field read as the cap
    /// is +0x1a4, not traced to the record). The gain also depends on the raw stat, not the injured one.
    /// </summary>
    void Train(World world, int i, ref CharacterHot n, CharacterCold cold, BuildSite site, Machine m, float dt, WorkSpot? spot)
    {
        if (m.Operators >= m.Data.MaxOperators)
        {
            End(world, i);
            return;
        }

        if (spot is { } s)
        {
            if (AwaitsCoworkers(world, i, ref n, cold, site, m, in s)) return;
            StandAtWork(world, i, ref n, cold, site, m, in s);
            cold.OperateClipStart = world.Furniture.ClipClock(world, site.Id, site.Record);
        }
        else
        {
            if (n.Velocity.X == 0 && n.Velocity.Z == 0) n.Yaw = StrictMathF.Atan2(site.Position.X - n.Position.X, site.Position.Z - n.Position.Z);
            cold.OperateClipStart = null;
        }

        HoldForTraining(cold, m.Data.Stat);
        cold.UseSkill((Meitou.Data.Gameplay.Bodies.StatsEnumerated)m.Data.Stat, world.Tick);
        CountOperators(m, m.Operators + 1);
        cold.Operating = true;
        TrainingXp(world, cold, m.Data, dt);
    }

    /// <summary>
    /// The weapon a dummy's user holds (<c>Task_UseTrainingDummy</c>'s start <c>FUN_1403513a0</c>, <b>Verified</b> by decompile): at a Melee Attack
    /// dummy the first item of <c>back</c>, else of <c>hip</c>, that the arms can wield (a crossbow included), with nothing wieldable the hand as it
    /// was; at any other dummy the weapon put away. Set every update at the dummy, as the operator's tool is.
    /// </summary>
    static void HoldForTraining(CharacterCold cold, int stat)
    {
        if (stat != (int)Meitou.Data.Gameplay.Bodies.StatsEnumerated.MeleeAttack)
        {
            cold.DrawnWeapon = WeaponKinds.None;
            return;
        }

        if (cold.Fighter is not { } f) return;

        var held = TrainingWeapon(f, cold.Medical is not { BothArmsWork: false });
        if (held != WeaponKinds.None) cold.DrawnWeapon = held;
    }

    /// <summary>
    /// The hold of the weapon <see cref="HoldForTraining"/> draws (AI slot 0x68 <c>FUN_1409991d0</c>: a crossbow, category 6, needs both arms):
    /// the back crossbow, the back melee weapon, the hip crossbow, the hip melee weapon. Meitou's hand weapon is <see cref="Fighter.Weapon"/>.
    /// </summary>
    static WeaponKinds TrainingWeapon(Fighter f, bool bothArms)
    {
        var bow = HandHold.OfCategory((int)Meitou.Data.Gameplay.Combat.WeaponCategory.Bow).Weapon;
        if (bothArms && f.Crossbow is { AtBack: true }) return bow;
        if (f.WeaponIsBack) return CombatSystem.MeleeDrawn(f);
        if (bothArms && f.Crossbow is { AtBack: false }) return bow;

        return CombatSystem.MeleeDrawn(f);
    }

    /// <summary>
    /// A training dummy's work step (<c>UseableStuff</c> vfunc 0x4b0, <see cref="Train"/>): <paramref name="data"/>'s <c>stat used</c> rises at
    /// <see cref="TrainingRate"/> up to its cap.
    /// </summary>
    void TrainingXp(World world, CharacterCold cold, Meitou.Data.Gameplay.Construction.MachineData data, float dt)
    {
        if (cold.Stats is { } stats && cold.Race is { } race)
            _xp.Capped(stats, race, (Meitou.Data.Gameplay.Bodies.StatsEnumerated)data.Stat, world.FrameSeconds(dt), TrainingRate, data.OutputValue);
    }

    /// <summary>
    /// BF_CHAIR and BF_THRONE (17, 24; docs/game/ai-tasks.md "Town goals").
    /// </summary>
    static bool IsSeat(Machine m) => m.Data.IsSeat;

    /// <summary>
    /// BF_THRONE.
    /// </summary>
    const int ThroneFunction = 24;

    /// <summary>
    /// Whether machine <paramref name="m"/> takes the character as an operator (<c>FUN_1400f7c90</c>, <b>Verified</b>): it operates it already, or
    /// fewer than its <c>max operators</c> do. Never an automatic machine: its raw <c>max operators</c> is 0, so <c>tryOperate</c> takes nobody on
    /// and its hauler is no operator (Meitou's <see cref="MachineData.MaxOperators"/> is at least 1).
    /// </summary>
    internal static bool TakesOperator(World world, CharacterCold cold, Machine m)
    {
        if (m.Data.IsAutomatic) return false;

        return OperatesAt(cold, m.Site, m) || CountOperators(world, m.Site) < m.Data.MaxOperators;
    }

    /// <summary>
    /// Nobody else lies or sits on it, and a registered shared seat still has an allowed node for <paramref name="slot"/>.
    /// </summary>
    bool Free(World world, int slot, CharacterCold cold, BuildSite site, Machine m) =>
        OperatorsOf(world, site.Id) - (cold.OperateSite == site.Id ? 1 : 0) < m.Data.MaxOperators && HasFurnitureSpot(world, slot, site, m);

    /// <summary>
    /// The player branch of row 98 Sleeping's desire (<c>FUN_1405a0880</c>, <b>Verified</b>; 153 plans into 98, and a node whose desire is 0 is
    /// dropped): it stands in a player place (<see cref="InPlayerPlace"/>), its organic first aid need is 0 (everything bandaged) and it is
    /// <see cref="Unrested"/>. <paramref name="towns"/>: the world's town data (null: none built).
    /// </summary>
    internal static bool WantsBed(World world, Population.PopulationData? towns, int slot, CharacterCold cold) =>
        Unrested(cold) && FirstAid.FirstAidSystem.OrganicAidNeed(world, cold) <= 0 && InPlayerPlace(world, towns, slot, cold);

    /// <summary>
    /// The player branch's place test (<c>FUN_1405a0880</c>, <b>Verified</b> decompile): the character's status town (status <c>+0x88</c>) is set,
    /// and that town's faction is the player's, or the building it stands in (its <c>isIndoors</c> handle, vfunc <c>0x1d8</c>) is the player's.
    /// So a character out in the wild, or outdoors in another faction's town, is not sent to bed. A world built without town data has no towns to
    /// test, so there it is not asked.
    /// </summary>
    static bool InPlayerPlace(World world, Population.PopulationData? data, int slot, CharacterCold cold)
    {
        if (data is not { } towns) return true;

        var town = Ai.AiSystem.StatusTownNow(towns, world, slot, cold);
        if (town.IsNone) return false;
        if (world.Players.SideOwns(cold, town.Owner(world, towns))) return true;

        return world.Sight.BuildingOf(slot) is { } building && world.Players.SideOwns(cold, world.Fixtures.OwnerOf(building));
    }

    /// <summary>
    /// A living character whose rested level (<see cref="MedicalState.RestedLevel"/>, medical <c>+0xb0</c>) is at most
    /// <see cref="RowStates.RestedPast"/> (0.9, which <c>FUN_1405a0880</c> and state 72's <c>FUN_140643cd0</c> both read): the sleeping desire's
    /// injury test, and the opposite of state 72 <c>isFullyRested</c>, row 98's done test. A robot's is 1, so it never is. <b>Engine choice</b>: a
    /// part within <see cref="HealedSlack"/> of its maximum counts as full.
    /// </summary>
    static bool Unrested(CharacterCold cold) =>
        cold is { Medical: { Dead: false } medical, Race: { } race } && medical.RestedLevel(race, HealedSlack) <= RowStates.RestedPast;

    /// <summary>
    /// How far below its maximum a part may stay and count as full: the HUD shows it full, and healing from the treated pool can stop a hundredth
    /// short, which nothing heals (#500: a healed sleeper kept going back to bed). The rested level stores a part's raw health, so without it a
    /// part whose maximum is 90 or less would never read as rested with that residue.
    /// </summary>
    const float HealedSlack = 0.5f;

    /// <summary>
    /// The original's 257 "Getting out of bed once healed", above 153 in the implicit list (docs/game/ai-tasks.md "Perma-jobs"): a player character
    /// of the player's faction asleep in a bed with no order, under the <see cref="SquadAi.Sleep"/> option and the jobs switch, not sneaking, not
    /// holding position, and rested (the tail has no slave test). Engine reading: it applies to any such sleeper, not only one the 153 job put there.
    /// </summary>
    bool GetsUpHealed(World world, int slot, CharacterCold cold) =>
        DecisionSystem.Decides(cold) && cold.InSomething == Locks.HeldState.Bed && world.Characters.Next[slot].Task == (byte)CharacterTask.Sleep
        && (SquadAiRules.For(world, cold) & SquadAi.Sleep) != 0 && (cold.Orders & CharacterOrders.Jobs) != 0
        && (cold.Orders & CharacterOrders.Sneak) == 0 && !Orders.Holding(cold) && !PlayerOrders.Holds(world, slot) && !Unrested(cold)
        && Locks.BedSystem.CanLeave(world, cold);

    /// <summary>
    /// Whether the character is on the implicit 153 job (walking to its bed or lying in it) and committed to it (<see cref="ImplicitCommitted"/>) and
    /// still <see cref="Unrested"/> (row 98 is done by state 72, which ends the plan and with it the goal). The switches the implicit pass tests are
    /// not asked again, as the original's committed chooser returns before that pass.
    /// </summary>
    bool BedCommitted(World world, int slot) =>
        ImplicitCommitted(world, slot, TaskType.GoHomeAndGoToBed) && Unrested(world.Characters.Cold(slot)!);

    /// <summary>
    /// Whether the character is on the implicit 275 job (walking to its seat or sitting) and committed to it (<see cref="ImplicitCommitted"/>). The
    /// selection, the switches and the options the implicit pass tests are not asked again: the original's committed chooser stops before the
    /// default task whatever they say.
    /// </summary>
    bool SitCommitted(World world, int slot) => ImplicitCommitted(world, slot, TaskType.SitAround);

    /// <summary>
    /// Whether the character is on the implicit job <paramref name="row"/>, able to act, its commitment
    /// (<see cref="CharacterCold.ImplicitCommitUntil"/>) not passed, and the job's place still there (a bed's fixture, a seat's built site still open
    /// to the public itself, <see cref="BuildSite.Public"/>: a sitter on a seat closed that way gets up whatever its commitment).
    /// </summary>
    bool ImplicitCommitted(World world, int slot, TaskType row)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        if (PermaJobs.ListJob(cold, (CharacterTask)table.Next[slot].Task) is not { Implicit: true } job || job.Row != row) return false;
        if (world.GameHours >= cold.ImplicitCommitUntil || !Able(cold) || cold.OperateSite is not { } place) return false;

        return row == TaskType.GoHomeAndGoToBed ? world.Fixtures.Find(place) is not null : Site(world, place) is { Complete: true, Public: true };
    }

    /// <summary>
    /// The seated implicit sitter's task timer (<see cref="CharacterCold.ImplicitTaskUntil"/>): row 275 ends with its task's timer (TaskData
    /// <c>+0x21</c>: the frame step <c>FUN_14050f0b0</c> ends the task and the chooser picks anew, <b>Verified</b>; docs/game/ai-tasks.md "Desire
    /// and commitment"), rolled when it sits down. When it passes the job is picked here: a sitter still committed (<see cref="SitCommitted"/>, the
    /// chooser's committed stop, before the implicit pass) sits on; else one still offered the same seat commits again and sits on; any other gets
    /// up, and the next decision starts what was offered, if anything.
    /// </summary>
    void SitTimer(World world, int slot, CharacterCold cold)
    {
        if (cold.Running is not { Implicit: true, Row: TaskType.SitAround }) return;

        if (cold.ImplicitTaskUntil == 0)
        {
            RollSitTimer(world, slot, cold);
            return;
        }

        if (world.GameHours < cold.ImplicitTaskUntil) return;

        if (SitCommitted(world, slot))
        {
            RollSitTimer(world, slot, cold);
            return;
        }

        if (ImplicitPick(world, slot) is { Type: TaskType.SitAround } offered && offered.Site == cold.OperateSite)
        {
            Commit(world, slot, cold, TaskType.SitAround);
            RollSitTimer(world, slot, cold);
            return;
        }

        End(world, slot);
    }

    /// <summary>
    /// Starts the sitter's task timer: row 275's commitment from now (the task start <c>FUN_14050d540</c> -> <c>FUN_14050d130</c>, <b>Verified</b>).
    /// </summary>
    static void RollSitTimer(World world, int slot, CharacterCold cold) =>
        cold.ImplicitTaskUntil = TaskProfiles.CommitEnd(world, slot, TaskType.SitAround, SeedSalts.AiTaskCommit);

    /// <summary>
    /// Starts the commitment of an implicit job, 153 or 275 (the goal setter <c>FUN_14050caf0</c>, <b>Verified</b>: a new committing goal's expiry
    /// is now plus the row's min + r x range game hours, <see cref="TaskProfiles"/>: 2 + r x 8 for 153, 0.2 + r x 0.8 for 275).
    /// </summary>
    static void Commit(World world, int slot, CharacterCold cold, TaskType type) =>
        cold.ImplicitCommitUntil = TaskProfiles.CommitEnd(world, slot, type, SeedSalts.AiCommit);

    /// <summary>
    /// The player's complete building nearest <paramref name="at"/> within <paramref name="range"/> whose machine passes <paramref name="ok"/> (ties:
    /// the lower site id). <paramref name="kind"/> is a test of the machine alone that <paramref name="ok"/> implies, asked first so the other
    /// machines' sites are not looked up.
    /// </summary>
    string? NearestSite(World world, CharacterCold by, Vector3 at, float range, Func<Machine, bool> kind, Func<BuildSite, Machine, bool> ok) =>
        NearestSite(world, by, at, range, world.Machines.All, kind, ok);

    /// <summary>
    /// <see cref="NearestSite(World, CharacterCold, Vector3, float, Func{Machine, bool}, Func{BuildSite, Machine, bool})"/> over
    /// <paramref name="machines"/>, a list of the registry's machines in its order that holds every machine <paramref name="kind"/> and
    /// <paramref name="ok"/> can both pass (the seats' list for a chair, the suppliers' for a fetch: the registry holds hundreds of machines, a few
    /// dozen of them seats).
    /// </summary>
    string? NearestSite(World world, CharacterCold by, Vector3 at, float range, IReadOnlyList<Machine> machines, Func<Machine, bool> kind,
        Func<BuildSite, Machine, bool> ok)
    {
        string? best = null;
        float bestGap = float.MaxValue;
        var all = machines;
        for (int k = 0; k < all.Count; k++)
        {
            var m = all[k];
            if (!kind(m) || Site(world, m) is not { Complete: true } site || !world.Players.MayUse(by, site)) continue;
            float gap = Gap(site.Position, at);
            if (gap > range || gap > bestGap || (gap == bestGap && string.CompareOrdinal(m.Site, best) > 0) || !ok(site, m)) continue;
            best = m.Site;
            bestGap = gap;
        }

        return best;
    }

    /// <summary>
    /// <see cref="NearestSite"/> for a storage or put-target search over <paramref name="targets"/>: the player's complete building that
    /// <paramref name="by"/>'s faction's Haul to storage takes (<see cref="Player.PlayerRoster.MayPick"/> under
    /// <see cref="Player.PlayerRoster.StoreReachOf"/>) and whose <paramref name="rank"/> (a test of the site and machine that answers
    /// <see cref="StoragePriority.Forbidden"/> for one that fails, else its storage priority,
    /// <see cref="World.StorageRank(CharacterCold, string, StorageUse, string?)"/>) is highest; among equals the nearest (ties: the lower site id).
    /// With no priority system every rank is Normal or Forbidden, so it is the nearest that passes. Every <paramref name="rank"/> forbids a building out
    /// of the item finder's range, so <paramref name="targets"/> may leave those out (<see cref="MachineNeighborhood.Within"/>).
    /// When supplied, <paramref name="candidate"/> rules out machines by their contents alone.
    /// </summary>
    string? BestTarget(World world, CharacterCold by, Vector3 at, IReadOnlyList<Machine> targets, Func<BuildSite, Machine, StoragePriority> rank,
        HaulReach? overrideReach = null, Func<Machine, bool>? candidate = null)
    {
        string? best = null;
        float bestGap = float.MaxValue;
        var bestRank = StoragePriority.Forbidden;
        var reach = world.Players.StoreReachOf(world, by, overrideReach);
        for (int k = 0; k < targets.Count; k++)
        {
            var m = targets[k];
            if (candidate is not null && !candidate(m)) continue;
            if (Site(world, m) is not { Complete: true } site) continue;

            float gap = Gap(site.Position, at);
            bool nearer = gap < bestGap || gap == bestGap && string.CompareOrdinal(m.Site, best) < 0;
            if (!nearer && !world.StorageMayOutrank(bestRank)) continue;

            // Whose it is comes after the distance: the tenant of a site is a lookup by its id.
            if (!world.Players.MayPick(by, site, reach)) continue;

            var r = rank(site, m);
            if (r == StoragePriority.Forbidden || r < bestRank || r == bestRank && !nearer) continue;

            (best, bestGap, bestRank) = (m.Site, gap, r);
        }

        return best;
    }

    /// <summary>
    /// The storage or machine 242 Ditch all resources takes the character's ditchable items to (<see cref="Ditchable"/>; <c>FUN_1405a59a0</c> ->
    /// <c>FUN_14059acd0</c>, <b>Verified</b>), the best within the finder's range of <paramref name="at"/> (and within <paramref name="range"/>) by
    /// the storage priorities; null with a queued order holding it, nothing ditchable or no storage or machine that takes any.
    /// </summary>
    string? DitchStore(World world, int slot, CharacterCold cold, Vector3 at, float range = float.MaxValue)
    {
        if (PlayerOrders.Holds(world, slot) || cold.Inventory is not { } carried) return null;
        if (!HasDitchable(world, cold, carried)) return null;

        return FindDitchTarget(world, cold, carried, at, range);
    }

    /// <summary>
    /// Creates the storage ranking callback only after the character found something to ditch.
    /// </summary>
    string? FindDitchTarget(World world, CharacterCold cold, Inventory carried, Vector3 at, float range)
    {
        var reach = world.Players.StoreReachOf(world, cold);
        int owner = world.Players.OfCharacter(cold)?.Index ?? -1;
        var targets = _putTargetsInReach.WithinFor(world, SiteStamp(world), world.Machines.PutTargets, at, owner,
            reach.Reach != HaulReach.Private, world.Machines.PutTargetsRevision);
        return BestTarget(world, cold, at, targets, Ditches);

        StoragePriority Ditches(BuildSite s, Machine m) =>
            InFinderRange(s.Position, at) && Gap(s.Position, at) <= range && TakesDitched(world, cold, carried, m)
            ? world.StorageRank(cold, s.Id, StorageUse.Put, DitchRecord(world, cold, carried))
            : StoragePriority.Forbidden;
    }

    /// <summary>
    /// Whether a builder can make room for a material (<see cref="MakeRoom"/>): its squad's Ditch items is on and a storage within
    /// <see cref="MakeRoomRange"/> takes something it carries.
    /// </summary>
    internal bool CanMakeRoom(World world, int slot) => RoomStore(world, slot) is not null;

    /// <summary>
    /// The storage a builder making room ditches into (<see cref="DitchStore"/> within <see cref="MakeRoomRange"/>); null with Ditch items off.
    /// </summary>
    string? RoomStore(World world, int slot)
    {
        var cold = world.Characters.Cold(slot)!;
        if ((SquadAiRules.For(world, cold) & SquadAi.Ditch) == 0) return null;

        return DitchStore(world, slot, cold, world.Characters.Next[slot].Position, MakeRoomRange);
    }

    /// <summary>
    /// A builder with no room for the material its list job <paramref name="job"/> needs makes some (<see cref="World.KeepMaterialsFix"/>): with
    /// its squad's Ditch items on, it ditches resources into the storage <see cref="DitchStore"/> finds, as a step of that job (the job keeps
    /// running through the trip, and the builder fetches once it ends), to a storage within <see cref="MakeRoomRange"/>. False when Ditch items
    /// is off or no storage that near takes anything it carries.
    /// </summary>
    internal bool MakeRoom(World world, int slot, int job)
    {
        if (RoomStore(world, slot) is not { } store) return false;

        var request = new TaskRequest(CharacterTask.Haul, TaskType.DitchAllResources, TaskSource.Job) { Site = store, Job = job };
        return TaskStart.Start(world, slot, request) == StartResult.Started;
    }

    /// <summary>
    /// Starts an implicit job: a bed's sleep, a ditch's haul, else operating the site; a committing row (153, 275) commits.
    /// </summary>
    void StartImplicit(World world, int slot, TaskType type, string siteId)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        var task = type switch { TaskType.GoHomeAndGoToBed => CharacterTask.Sleep, TaskType.DitchAllResources => CharacterTask.Haul,
            _ => CharacterTask.Operate };

        // A bed fixture: the bed system walks it there and lays it in (task Sleep); the job keeps the bed's id.
        if (task == CharacterTask.Sleep && (world.Fixtures.Find(siteId) is null || Beds is null)) return;
        if (TaskStart.Start(world, slot, new TaskRequest(task, type, TaskSource.Job) { Site = siteId, Implicit = true }) != StartResult.Started) return;
        if (task == CharacterTask.Sleep)
        {
            if (table.Next[slot].Task != (byte)CharacterTask.Sleep) return;

            cold.OperateSite = siteId;
        }

        if (TaskProfiles.Of(type).Commits) Commit(world, slot, cold, type);
    }

    /// <summary>
    /// A sitter or sleeper at its chair or bed: on its reserved node when registered in <see cref="World.Furniture"/>, else on the seat's origin
    /// facing its way, as the original's <c>Task_OperateMachine</c> (docs/game/ai-tasks.md "Town goals"); a seat playing a bed's clip lies it at its
    /// nearest use node with <see cref="World.SeatBedFix"/>.
    /// </summary>
    void Settle(World world, int i, ref CharacterHot n, CharacterCold cold, BuildSite site, Machine m, WorkSpot? spot)
    {
        if (spot is { } s)
        {
            (n.Position, n.Yaw) = (s.At, s.Yaw);
            cold.OperateClip = world.Furniture.ClipOf(world, world.Characters.IdOf(i), site.Id, site.Record, FurnitureKind.Seat, site.Owner, s.Use,
                s.Node, m.Data.Animation);
            cold.OperateClipStart = world.Furniture.ClipClock(world, site.Id, site.Record);
        }
        else
        {
            (n.Position, n.Yaw) = world.SeatBedFix && _seatBeds.LieSpot(site, m.Data.Animation, n.Position) is { } lie ? lie
                : (site.Position, SeatFacing(world, site, m));
            cold.OperateClipStart = null;
        }

        n.Velocity = default;
        CountOperators(m, m.Operators + 1);
        cold.Operating = true;
    }

    /// <summary>
    /// The square of how far (3D) from the character a job's target may be (<b>Verified</b>, <c>AI::isTargetInRangeForOrders</c> <c>FUN_140597790</c>
    /// in the default ROAM_FAR mode: the walk a job plans needs StateType 27 <c>isMovementAllowed</c>; about 6517 units). Farther, the job is
    /// skipped, so a character away from its base does not walk back for a job there.
    /// </summary>
    public const float JobRangeSq = 4.246733e7f;

    /// <summary>
    /// An eligible production job that may run now: Meitou runs its type, the character is not getting up, its
    /// target is within <see cref="JobRangeSq"/>, and it is not blocked. When it may not, <paramref name="stuck"/> is the cause the job queue shows
    /// (<see cref="JobStuckKind.None"/>: none).
    /// </summary>
    bool Runnable(World world, int slot, CharacterCold cold, int k, out JobStuck stuck)
    {
        stuck = default;
        var job = cold.Jobs[k];
        if (!PermaJobs.Runs(job.Type)) return false;

        // The walk to a job needs state 27, false while the character gets up (FUN_1405a3370).
        if (CharacterFacts.GettingUp(cold, world.Tick)) return false;
        var at = world.Characters.Next[slot].Position;

        // The engineer job ignores its target: its finder picks any site or door (the original's row 125 finder, docs/game/buildings-production.md
        // "Builders and dismantle"); a pick out of range fails the job, and so does a character with no working arm (row 2's state 38).
        if (job.Type == TaskType.JobBuilder)
        {
            if (!ConstructionSystem.HasWorkingArm(cold))
            {
                stuck = Stuck(JobStuckKind.NoArm);
                return false;
            }

            // The job starts on the finder's pick (EngineerGoesOn keeps one at work). A pick whose plan fails on state 82 (no room for the
            // material to fetch) fails the job (ConstructionSystem.EngineerPlans).
            return Construction?.EngineerWork(world, slot) is { } pick
                && Vector3.DistanceSquared(at, pick.Position) < JobRangeSq && Construction.EngineerPlans(world, slot, pick);
        }

        if (job.Site is { } rawSite && IsNatural(rawSite))
        {
            string canonical = CanonicalSiteId(world, rawSite);
            if (!ReferenceEquals(canonical, rawSite))
            {
                job = job with { Site = canonical };
                cold.Jobs[k] = job;
            }
        }

        if (Blocked(world, slot, cold, job, at) is not { } cause) return true;

        stuck = cause;
        return false;
    }

    /// <summary>
    /// Whether the engineer job the character is on goes on with its work (<b>Verified</b>, <c>FUN_140510650</c> with <c>FUN_140506c00</c>:
    /// docs/game/ai-tasks.md "Pick"): the pick keeps the running goal while its finder's score is above 0, whatever it would pick now, and plans
    /// nothing again. The walk under way needs state 27 on its own target, so the character is not getting up and has the target in range.
    /// </summary>
    bool EngineerGoesOn(World world, int slot, CharacterCold cold) =>
        Construction is { } sites && ConstructionSystem.HasWorkingArm(cold) && !CharacterFacts.GettingUp(cold, world.Tick)
            && sites.EngineerTargetInRange(world, slot, cold) && sites.EngineerHasWork(world, slot, cold);

    /// <summary>
    /// A blocked job with no cause to show.
    /// </summary>
    static JobStuck Nothing => default;

    /// <summary>
    /// A blocked job's cause, naming the item <paramref name="item"/> (its shown name; null: none).
    /// </summary>
    static JobStuck Stuck(JobStuckKind kind, string? item = null) => new(kind, item);

    /// <summary>
    /// The character a Bodyguard (45), Staying close (31) or animal Staying close (289) job follows (the row has no finder: it acts on the job's own
    /// target, docs/game/ai-tasks.md "Finders of the jobs"): the job's character, found again from its saved handle after a load, alive and not the
    /// follower itself; for 31 and 289 also standing (the rows' state 7, <c>!isTargetDown</c>). Null: the job is blocked.
    /// </summary>
    static CharacterId? FollowedBy(World world, int slot, CharacterCold cold, int k)
    {
        var table = world.Characters;
        var job = cold.Jobs[k];
        var target = job.Character;
        if (target.IsNone && !job.Saved.IsNull)
        {
            target = Saving.OrderSave.FindCharacter(table, job.Saved);
            if (!target.IsNone) cold.Jobs[k] = job with { Character = target };
        }

        if (target.IsNone || target.Slot == slot || !table.TryResolveNext(target, out int t)) return null;
        return job.Type != TaskType.Bodyguard && CharacterFacts.TargetDown(table.Cold(t)) ? null : target;
    }

    /// <summary>
    /// Why a job cannot run (the original skips such a job: an unmet start condition the planner cannot meet, or the target finder found nothing;
    /// docs/game/ai-tasks.md "Perma-jobs"): null when it can, <see cref="JobStuckKind.None"/> when it has nothing to do or no cause to show.
    /// Operating: <see cref="OperateBlocked"/>. Hauling to: <see cref="HaulBlocked"/>. At an automatic machine 152 by <see cref="AutoHaulScore"/>.
    /// </summary>
    JobStuck? Blocked(World world, int slot, CharacterCold cold, PermaJob job, Vector3 at)
    {
        // A site not found may only lie in a town not loaded, so it has no cause to show.
        if (job.Site is not { } id || Site(world, id) is not { } site) return Nothing;
        if (Vector3.DistanceSquared(at, site.Position) >= JobRangeSq) return Stuck(JobStuckKind.TooFar);
        if (!site.Complete) return Stuck(JobStuckKind.Unbuilt);
        if (WorkFrozen(world, site)) return Stuck(JobStuckKind.OwnerOffline, AbsentHolder(world, site));
        if (Ensure(world, site) is not { } m) return Nothing;

        switch (job.Type)
        {
            case TaskType.OperateMachinery:
                return OperateBlocked(world, slot, site, id, m, cold, job.HaulReach);
            case TaskType.ManATurretPlayerJob:
                // Turret guard (234, the job a Shift order to man a turret becomes): the building is a turret no one else mans.
                if (m.Data.Function != ObjectRanges.TurretFunction) return Nothing;
                if (!HasWorkingArm(cold)) return Stuck(JobStuckKind.NoArm);
                return Staffed(world, slot, site, id, m, cold) ? Stuck(JobStuckKind.InUse) : null;
            case TaskType.UseTrainingDummy:
                // Training (97): a dummy with a place free for a character with an arm that works (the row's state 38; the rest of its conditions,
                // 73, is Unknown). It goes on at the cap, as the original's has no end.
                if (!m.Data.IsTraining) return Nothing;
                if (Staffed(world, slot, site, id, m, cold)) return Stuck(JobStuckKind.InUse);
                return HasWorkingArm(cold) ? null : Stuck(JobStuckKind.NoArm);
            case TaskType.OperateAutomaticMachinery:
                // The job pass skips 152 at desire x finder 0 or less (its list A is empty, and it has an effect): the trip under way goes on.
                if (!m.Data.IsHauledAutomatic || Held(world, m, m.Output?.Recipe.Item)) return Nothing;
                if (cold.HaulSite is not null && cold.OperateSite == id) return null;
                return AutoHaulScore(world, slot, cold, id, job.HaulReach) <= 0 ? Nothing : null;
            case TaskType.OperateStorage:
                return HaulBlocked(world, slot, cold, id, site, m, at, job.HaulReach);
            default:
                return Nothing;
        }
    }

    /// <summary>
    /// Operating machine (87), as <see cref="Blocked"/>: a seat taken (no cause shown), every operator place taken by others, no working arm, or
    /// no work (<see cref="NoWork"/>).
    /// </summary>
    JobStuck? OperateBlocked(World world, int slot, BuildSite site, string id, Machine m, CharacterCold cold, HaulReach? reach = null)
    {
        if (IsSeat(m))
        {
            bool shared = world.Furniture.IsSharedSeat(site.Record);
            return SeatTaken(world, site, id, -1, cold.OperateSite == id ? 1 : 0, m.Data.MaxOperators, checkResting: !shared)
                || !HasFurnitureSpot(world, slot, site, m)
                ? Nothing
                : null;
        }
        if (IsShopCounter(m))
            return OperatorsOf(world, id) - (OperatesAt(cold, id, m) ? 1 : 0) >= 1 ? Nothing : null;
        if (!m.Data.Operable) return Nothing;
        if (Staffed(world, slot, site, id, m, cold)) return Stuck(JobStuckKind.InUse);
        if (!HasWorkingArm(cold)) return Stuck(JobStuckKind.NoArm);

        return NoWork(world, site, m, cold, reach);
    }

    /// <summary>
    /// Whether others take every operator place of machine <paramref name="m"/> at site <paramref name="id"/> (the character itself not counted),
    /// or a registered shared furniture rule leaves no allowed node for <paramref name="slot"/>.
    /// </summary>
    bool Staffed(World world, int slot, BuildSite site, string id, Machine m, CharacterCold cold) =>
        OperatorsOf(world, id) - (OperatesAt(cold, id, m) ? 1 : 0) >= m.Data.MaxOperators || !HasFurnitureSpot(world, slot, site, m);

    /// <summary>
    /// Item function 17 (severed limbs): the only item <c>FurnaceBuilding::canHaveSomeOfThese</c> (<c>FUN_14029cbc0</c>) accepts for hauling.
    /// </summary>
    const int SeveredLimbFunction = 17;

    /// <summary>
    /// Whether <paramref name="m"/> can be named by a "Hauling to" job or Auto-Haul order (function 2 storage or item furnace with a grid).
    /// </summary>
    static bool CanHaulTo(Machine m) => (m.Data.IsStorageBuilding || m.Data.IsFurnace) && m.Storage is not null;

    /// <summary>
    /// A production building worked by hand, other than a storage or item furnace (a farm, mine, refinery or crafting bench,
    /// <see cref="MachineData.IsProductionBuilding"/>), whose "Hauling to" job fills its inputs and works nothing: row 124 needs 67
    /// <c>haveSomeResourcesFor</c> its target, which the fetch (94) gives, and Task_FillMachine puts the carried items into the target's inputs
    /// (docs/game/buildings-production.md "Hauling").
    /// </summary>
    static bool FilledByHauler(Machine m) => m.Data.IsProductionBuilding && !m.Data.IsAutomatic && !CanHaulTo(m);

    /// <summary>
    /// Hauling to (124), as <see cref="Blocked"/>. On an automatic machine (152's companion, the original's Task_FillMachine into it, which 94
    /// feeds) or a machine worked by hand that its hauler fills (<see cref="FilledByHauler"/>): its inputs (<see cref="AutoWork"/>). On a storage
    /// (or item furnace for severed limbs): the character at <paramref name="at"/> carries nothing it takes, fetches no loose item for it
    /// (<see cref="FetchesLoose"/>), no loose item it wants lies near (<see cref="LooseFor"/>) and no machine within <see cref="InFinderRange"/>
    /// has an output it takes; stuck when an item it carries for the storage finds no room there (<see cref="CarriesFor"/>), else it has nothing to
    /// do.
    /// </summary>
    JobStuck? HaulBlocked(World world, int slot, CharacterCold cold, string id, BuildSite site, Machine m, Vector3 at, HaulReach? reach = null)
    {
        if (m.Data.IsHauledAutomatic || FilledByHauler(m)) return AutoWork(world, site, m, cold, reach) ? null : Nothing;
        if (!CanHaulTo(m) || m.Closed || cold.Inventory is not { } inv) return Nothing;
        if (CarriesFor(world, slot, cold, m, inv, out var full)) return null;
        if (FetchesLoose(world, cold, id)) return null;
        if (LooseFor(world, cold, at, m) is not null || (!m.Data.IsFurnace && HaulSource(world, cold, site, m, inv, reach) is not null)) return null;

        return full is null ? Nothing : Stuck(JobStuckKind.StorageFull, ShownItemName(full.Record));
    }

    /// <summary>
    /// Whether a carried item can go to <paramref name="store"/>. Keep the first item blocked by space on the same walk, for the case where
    /// there is nothing to fetch either.
    /// </summary>
    bool CarriesFor(World world, int slot, CharacterCold cold, Machine store, Inventory inv, out ItemInstance? full)
    {
        full = null;
        if (store.Storage is not { } grid) return false;

        foreach (var item in inv.Searched(carriedBags: false))
        {
            if (!Accepted(store, item) && !AcceptsBackLoad(cold, store, item)) continue;

            bool fits = Fits(grid, item);
            if (!fits && full is not null) continue;
            if (!HaulWants(world, store, item) || ForBuilding(world, slot, item) || ForMachine(world, slot, item)) continue;
            if (fits) return true;

            full = item;
        }

        return false;
    }

    /// <summary>
    /// A carried item the character's running build work still owes its site (<see cref="World.KeepMaterialsFix"/>): a "Hauling to" job does not
    /// count it, so the job does not take over and put back what the builder fetched (#1675).
    /// </summary>
    static bool ForBuilding(World world, int slot, Items.ItemInstance item) =>
        world.KeepMaterialsFix && ConstructionSystem.BuildsWith(world, slot, item.Record);

    /// <summary>
    /// A carried item the operator puts into the machine it works, an input with room for it (<see cref="PutCarried"/>): a "Hauling to" job does not
    /// count it, so a job above the machine's does not put back what Auto haul has just fetched for the machine, trip after trip (#3428). Engine
    /// choice. Not for a "Hauling to" hauler that fills a machine, a job of the
    /// original's.
    /// </summary>
    bool ForMachine(World world, int slot, Items.ItemInstance item)
    {
        if (!Settings.AutoHaul || world.Characters.Next[slot].Task != (byte)CharacterTask.Operate) return false;
        if (world.Characters.Cold(slot) is not { OperateSite: { } id } cold || HaulsTo(cold)) return false;

        return world.Machines.Find(id) is { } machine && InputRoom(machine, item.Record) > 0;
    }

    /// <summary>
    /// The character is on its way to the loose item it took for this storage (<see cref="CharacterCold.HaulItem"/>) and the item still lies there:
    /// its trip goes on whatever else lies within <see cref="LooseSource.Radius"/> of where it now stands (engine: a detour taking it out of that
    /// reach of every wanted item blocked the job and ended the trip halfway).
    /// </summary>
    static bool FetchesLoose(World world, CharacterCold cold, string storage) =>
        cold.HaulTo == storage && cold.HaulItem is { } item && world.GroundItems.Find(item) is not null;

    /// <summary>
    /// State 38 <c>hasOneWorkingArm</c>, which rows 87, 97, 146 and 234 need and no row provides, so the job cannot run without it.
    /// </summary>
    static bool HasWorkingArm(CharacterCold cold) => cold.Medical is { } m && (m.ArmWorks(left: true) || m.ArmWorks(left: false));

    /// <summary>
    /// Why an operator cannot work the machine (null: it can; the original's start conditions of task 87: output not full, inputs not empty,
    /// power; docs/game/ai-tasks.md): it has power and is not broken, and a bench a queued research or craft; a farm a dead crop to clear, a ripe
    /// one to harvest or a growing one with an empty input to fill; inputs that hold something or that the operator can fill
    /// (<see cref="Unsupplied"/>); a bench with leftovers in a drawn section, with AutoHaul, room to carry its first listed record
    /// (<see cref="LeftoversBlock"/>); and room in the output or, with AutoHaul, a way to clear it (<see cref="NoRoom"/>,
    /// <see cref="OutputStuck"/>).
    /// </summary>
    JobStuck? NoWork(World world, BuildSite site, Machine m, CharacterCold cold, HaulReach? reach = null)
    {
        // Power is state 93 (the town's supply), not the granted share: a machine nobody works draws nothing and reads full power, so the share
        // started the job and ended it as the operator arrived, over and over (#546).
        if (!Powered(world, site, m)) return Stuck(JobStuckKind.NoPower);
        if (m.Health * m.ProductionMult <= 0) return m.Health <= 0 ? Stuck(JobStuckKind.Broken) : Nothing;
        if (m.Data.IsResearch) return world.Players.ResearchOf(site.Owner).Queue.Count > 0 ? null : Stuck(JobStuckKind.QueueEmpty);
        if (m.Farm is { } f) return FarmNoWork(world, site, m, f, cold, reach);

        // A held output is no work: the operator goes on to the next job (a code mod's production hold). A bench's front craft is held only when
        // every queued item is (FrontUnheld brings a free one forward).
        if (m.Craft is not { } craft)
        {
            if (Held(world, m, m.Output?.Recipe.Item)) return Nothing;
            return NoSupply(world, site, m, cold, reach) ?? NoRoom(world, site, m, cold, reach);
        }

        if (craft.NextCraft is not { } next) return Stuck(JobStuckKind.QueueEmpty);
        if (Held(world, m, next.Option.Item)) return Nothing;
        if (NoSupply(world, site, m, cold, reach) is { } lacking) return lacking;

        // Leftovers in a drawn section (state 169): row 92's desire (FUN_1405a6860) needs room for the bench's first listed record.
        if (Array.Exists(m.Inputs, i => i.Invalid)) return LeftoversBlock(m, cold);

        return OutputStuck(world, site, m, cold, reach);
    }

    /// <summary>
    /// Why an operator cannot work a machine whose output is full (null: it has room, or the operator can clear it), for jobs and orders alike: row
    /// 87's <c>!63</c> <c>isMachineOutputFull</c> (<b>Verified</b>: production <c>FUN_140296fb0</c>, bench <c>FUN_1402b5320</c>, a farm only once its
    /// harvest found no room, <c>FUN_1400deed0</c>), which row 92 meets by taking the output (docs/game/buildings-production.md "Blocked output").
    /// </summary>
    JobStuck? OutputStuck(World world, BuildSite site, Machine m, CharacterCold cold, HaulReach? reach = null)
    {
        if (!IsOutputFull(m)) return null;

        return m.Craft is { } craft ? BenchStuck(world, site, craft, cold, reach) : NoRoom(world, site, m, cold, reach);
    }

    /// <summary>
    /// Whether a full output stops a machine's operator: a bench's (<see cref="CraftFull"/>), a farm's once its harvest found no room, or a
    /// producer's.
    /// </summary>
    static bool IsOutputFull(Machine m)
    {
        if (m.Craft is { } craft) return CraftFull(craft);

        return m.Output is { Full: true } && m.Farm is null or { Status: FarmStatus.OutputFull };
    }

    /// <summary>
    /// <see cref="OutputStuck"/> of a full bench: with AutoHaul the operator takes its finished items into its own inventory when no storage takes
    /// them (<see cref="FitsPack"/>) and it waits for none (<see cref="WaitsForStorage"/>), else the first one has to go to a storage (#762).
    /// </summary>
    JobStuck? BenchStuck(World world, BuildSite site, CraftState craft, CharacterCold cold, HaulReach? reach = null)
    {
        var done = craft.Done is [var first, ..] ? first : null;
        bool waits = done is not null && WaitsForStorage(world, site, cold, done);
        if (!waits && Settings.AutoHaul && cold.Inventory is { } inv && FitsPack(craft, inv)) return null;

        return Unhauled(world, site, cold, done, reach);
    }

    /// <summary>
    /// <see cref="NoWork"/> of a farm <paramref name="f"/>: a dead crop to clear, a ripe one to harvest with room for it, or a growing one with an
    /// empty input the operator can fill.
    /// </summary>
    JobStuck? FarmNoWork(World world, BuildSite site, Machine m, FarmState f, CharacterCold cold, HaulReach? reach = null)
    {
        bool unharvested = f.Harvested < f.Plants.Length;
        if (f.Death >= m.Data.Farm!.DeathThreshold) return unharvested ? null : Nothing;
        if (f.Growth >= 1) return unharvested ? NoRoom(world, site, m, cold, reach) : Nothing;

        // A growing crop is no work while it holds water: the original's operate row needs a free operator place, false while the farm's
        // status is 3 (growing), so a farmer goes on to his next job (#913). Its status is 0 once an input runs empty (state 62), and he
        // fills it.
        if (!m.HasEmptyInputs) return Nothing;

        return NoSupply(world, site, m, cold, reach);
    }

    /// <summary>
    /// An empty input the operator cannot fill (<see cref="Unsupplied"/>) as a stuck cause naming its item; null when every input is supplied. No
    /// cause when a source holds the item but others' fetches have claimed it all (<see cref="Claimed"/>): the well is not dry.
    /// </summary>
    JobStuck? NoSupply(World world, BuildSite site, Machine m, CharacterCold cold, HaulReach? reach = null)
    {
        if (Unsupplied(world, site, m, cold, reach) is not { } missing) return null;
        if (Settings.AutoHaul && NearestSource(world, site, missing, cold, reach, claimed: false) is not null) return Nothing;

        return Stuck(JobStuckKind.NoSupply, ShownItemName(missing));
    }

    /// <summary>
    /// Leftovers in a drawn section of a bench (state 169): hauled away only with AutoHaul and room to carry the first listed record
    /// (<see cref="RidOf"/>); null when the operator can.
    /// </summary>
    JobStuck? LeftoversBlock(Machine m, CharacterCold cold)
    {
        if (!Settings.AutoHaul) return Stuck(JobStuckKind.Leftovers);
        if (cold.Inventory is not { } inv || RidOf(m) is not [var first, ..]) return Nothing;

        return CanFit(inv, first.Item) ? null : Stuck(JobStuckKind.NoRoomToCarry, ShownItemName(first.Item));
    }

    /// <summary>
    /// Every input holds something, or the operator has something to fill (<see cref="Unsupplied"/>).
    /// </summary>
    bool Supplied(World world, BuildSite site, Machine m, CharacterCold cold, HaulReach? reach = null) =>
        Unsupplied(world, site, m, cold, reach) is null;

    /// <summary>
    /// The item of the first input that is empty and that the operator can neither fill from what it carries nor, with AutoHaul, fetch
    /// (<see cref="CanFetch"/>); null when every input is supplied. Also null while it carries something an input has room for
    /// (<see cref="CarriesFill"/>): it puts that in first, whether or not it can get the rest, and what it carries may leave no room to fetch it
    /// (docs/game/buildings-production.md "Hauling").
    /// </summary>
    string? Unsupplied(World world, BuildSite site, Machine m, CharacterCold cold, HaulReach? reach = null)
    {
        if (cold.Inventory is { } held && CarriesFill(held, m)) return null;

        foreach (var input in m.Inputs)
        {
            if (!Machine.IsEmptyInput(input)) continue;
            if (cold.Inventory is { } inv && CarriesLoose(inv, input.Item)) continue;
            if (Settings.AutoHaul && CanFetch(world, site, m, cold, input.Item, reach)) continue;
            return input.Item;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="inv"/> holds something the fill puts into <paramref name="m"/> (<see cref="PutCarried"/>: room after leftovers, loose
    /// stacks).
    /// </summary>
    static bool CarriesFill(Inventory inv, Machine m)
    {
        foreach (var input in m.Inputs)
        {
            if (input.FillRoom > 0 && CarriesLoose(inv, input.Item)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="cold"/> can fetch <paramref name="record"/> for <paramref name="m"/>: <see cref="NearestSource"/> finds it, and
    /// either a unit fits in its inventory or backpack (state 82) or it carries output of <paramref name="m"/> that a storage takes
    /// (<see cref="OutputStorage"/>, which <see cref="StartHaul"/> unloads first to make room).
    /// </summary>
    bool CanFetch(World world, BuildSite site, Machine m, CharacterCold cold, string record, HaulReach? reach = null)
    {
        if (cold.Inventory is not { } inv) return false;
        if (!CanFit(inv, record) && OutputStorage(world, site, m, cold, reach: reach) is null) return false;

        return NearestSource(world, site, record, cold, reach) is not null;
    }

    /// <summary>
    /// Hauling to (124) at a machine its hauler fills: the character is on a trip for it, carries an item an input has room for, or can fetch one
    /// (<see cref="CanFetch"/>) for an input the fill finder walks: an empty one or, with none empty, one with room (<see cref="Refills"/>, the trip
    /// <see cref="StartHaul"/> makes). Row 124's desire is always 1 (slot 19) and its list B needs 67, which row 94 gives through that finder
    /// (<b>Verified</b>), so the hauler tops a machine up as soon as it has used a unit.
    /// </summary>
    bool AutoWork(World world, BuildSite site, Machine m, CharacterCold cold, HaulReach? reach = null)
    {
        if (cold.Inventory is not { } inv || Held(world, m, m.Output?.Recipe.Item)) return false;
        if (cold.HaulSite is not null && cold.OperateSite == site.Id) return true;
        if (FilledByHauler(m) && m.Craft is { NextCraft: null }) return false;

        // The carried test is the fill's own, so a job never runs on what it cannot put in.
        if (CarriesFill(inv, m)) return true;

        bool unstocked = m.HasUnstockedInput;
        foreach (var input in m.Inputs)
        {
            if (Refills(input, unstocked) && CanFetch(world, site, m, cold, input.Item, reach)) return true;
        }

        return false;
    }

    /// <summary>
    /// Why the output has no room for the operator's work (null: it has room, the operator can haul it away, <see cref="Unhauled"/>, or carry it
    /// with no storage, <see cref="CarriesUnstored"/>). A machine with no product is never full (state 63, <c>FUN_140296fb0</c>, <b>Verified</b>).
    /// </summary>
    JobStuck? NoRoom(World world, BuildSite site, Machine m, CharacterCold cold, HaulReach? reach = null)
    {
        if (m.Data.IsProductless) return null;
        if (m.Output is not { } o) return Nothing;
        if (!o.Full) return null;

        var one = _items.Create(o.Recipe.Item, 1);
        if (CarriesUnstored(world, site, cold, one, m)) return null;

        return Unhauled(world, site, cold, one, reach);
    }

    /// <summary>
    /// Whether an operator takes a unit <paramref name="one"/> of a full output into its own inventory whether or not a storage takes it
    /// (<see cref="World.CarryUnstoredOutput"/>, Meitou, with AutoHaul): a unit fits its inventory or backpack. The game's take moves only what
    /// the town's storages take, so its operator stands idle at the full machine (#2428). At a machine <paramref name="m"/> whose goods the Loot
    /// window would mark as stolen (<see cref="TheftMark"/>) the switch changes nothing: an operator's take is never a crime, so it would empty a
    /// lived-in house's machine for free (engine choice). Nor does it for an operator that waits for a storage (<see cref="WaitsForStorage"/>).
    /// </summary>
    bool CarriesUnstored(World world, BuildSite site, CharacterCold cold, ItemInstance? one, Machine m) =>
        world.CarryUnstoredOutput && Settings.AutoHaul && one is not null && cold.Inventory is { } inv && inv.HasRoomFor(one)
        && (TheftMark(world, TownGoods(m.Site), cold) ?? StolenMark.None) == StolenMark.None
        && !WaitsForStorage(world, site, cold, one);

    /// <summary>
    /// Whether an operator leaves <paramref name="item"/> in the full machine or bench at <paramref name="site"/> when no storage has room for it
    /// (<see cref="World.CarryUnstoredOutput"/>, Meitou): its job list has a "Hauling to" job (124), within the storage finder's range of the
    /// machine, for a storage or machine that takes the item once it has room (<see cref="AcceptsOutput"/>). The assigned job says the item has
    /// somewhere to go, so the operator keeps its inventory free and its list passes on to the next job. The job check (<see cref="NoWork"/>) and
    /// the take (<see cref="StartHaul"/>) both ask this, or the job would start and end over and over.
    /// </summary>
    bool WaitsForStorage(World world, BuildSite site, CharacterCold cold, ItemInstance item)
    {
        if (!world.CarryUnstoredOutput) return false;

        string? own = world.Machines.Find(site.Id)?.Data.Id;
        foreach (var job in cold.Jobs)
        {
            if (job.Type != TaskType.OperateStorage || job.Site is not { } id || id == site.Id) continue;
            if (Site(world, id) is not { Complete: true } target || !InFinderRange(target.Position, site.Position)) continue;
            if (world.Machines.Find(target.Id) is { } store && AcceptsOutput(store, own, item)) return true;
        }

        return false;
    }

    /// <summary>
    /// Why the operator cannot haul a unit <paramref name="one"/> of a full output or bench away (null: it can): only with AutoHaul (else the
    /// machine is full, state 63), when it can take some (<see cref="CanTake"/>) and a storage or machine it uses takes it
    /// (<see cref="StorageFor"/>, which does not tell a full storage from none).
    /// </summary>
    JobStuck? Unhauled(World world, BuildSite site, CharacterCold cold, ItemInstance? one, HaulReach? reach = null)
    {
        if (!Settings.AutoHaul) return Stuck(JobStuckKind.MachineFull);
        if (one is null) return Nothing;
        if (!CanTake(cold, one)) return Stuck(JobStuckKind.NoRoomToCarry, ShownItemName(one.Record));

        return StorageFor(world, site, one, cold, reach: reach) is null ? Stuck(JobStuckKind.NowhereToStore, ShownItemName(one.Record)) : null;
    }

    /// <summary>
    /// Whether an operator can haul a full output or bench's <paramref name="item"/>: it carries some loose already (<see cref="StartHaul"/> takes
    /// that to the storage; a worn or wielded one stays on it) or a unit finds room (<see cref="CanCarry"/>; state 82, which the original's
    /// take, row 92, needs). Without either the haul moves nothing, so the job is skipped as the original skips operating a full machine and the
    /// character goes down its list (#1484: an operator with a cluttered inventory stood at a full mine).
    /// </summary>
    static bool CanTake(CharacterCold cold, ItemInstance item) =>
        cold.Inventory is { } inv && (CarriesLoose(inv, item.Record) || CanCarry(cold, inv, item)
            || inv.Items.Exists(i => i.Record == item.Record && IsBackLoad(cold, i)));

    /// <summary>
    /// A carried item a "Hauling to" job takes to its storage: a loose stack (not the character's own kit) or the load on its back
    /// (<see cref="AcceptsBackLoad"/>), that the storage takes and has room for,
    /// of a record its <c>limit inventory</c> lists (what <see cref="LooseFor"/> picks up), of the type of a storage that takes any of it
    /// (<see cref="MachineData.HaulsAnyOfType"/>), or that a player machine makes or crafts.
    /// </summary>
    static bool Takes(World world, CharacterCold cold, Machine store, Items.ItemInstance item) =>
        (Stores(store, item) || AcceptsBackLoad(cold, store, item) && Fits(store.Storage!, item)) && HaulWants(world, store, item);

    /// <summary>
    /// Whether a "Hauling to" job brings <paramref name="item"/> to <paramref name="store"/>: its record is in the storage's <c>limit inventory</c>,
    /// the storage takes any item of its type, or a player machine makes or crafts it.
    /// </summary>
    static bool HaulWants(World world, Machine store, Items.ItemInstance item) =>
        store.Data.IsFurnace
            ? item.ItemFunction == SeveredLimbFunction
            : store.Data.StorageLimit.Contains(item.Record) || store.Data.HaulsAnyOfType
                || world.Machines.PlayerSupplierMakes(item.Record);

    /// <summary>
    /// The loose item a "Hauling to" trip picks up for <paramref name="store"/> (<b>Verified</b>, decompile: job 124 needs state 67 at its storage,
    /// which row 94 Try filling machine achieves; 94's finder <c>FUN_14059d9b0</c> asks the storage for the records it wants, <c>StorageBuilding</c>
    /// slot <c>0x560</c> <c>FUN_140299c30</c>: its item list while it has room, and passes them to <c>FUN_14059d000</c>, whose first pass is the
    /// loose one; docs/game/buildings-production.md "Hauling"): for each record of the storage's <c>limit inventory</c> it has room for, the
    /// nearest loose item of it (<see cref="LooseSource.Nearest"/> from <paramref name="at"/>), while a unit fits the hauler's main grid (row 92
    /// Collecting resource needs state 82, room for it). Engine choices: an item another faction owns is never picked up, so a hauler steals
    /// nothing (the ownership test alone lets one in a player town take such an item, which marks it stolen); a storage for one kind of gear
    /// (<see cref="MachineData.HaulsAnyOfType"/>) takes the nearest loose item of its type, but no backpack somebody put down with things in it; any
    /// other storage with no <c>limit inventory</c> wants nothing from the ground.
    /// </summary>
    GroundItem? LooseFor(World world, CharacterCold cold, Vector3 at, Machine store)
    {
        if (store.Storage is not { } grid || store.Closed || cold.Inventory is not { } inv) return null;
        if (store.Data.IsFurnace || store.Data.HaulsAnyOfType)
            return LooseSource.Nearest(world, _towns, cold, at, g => PicksUpAnyOfType(world, store, cold, inv, g.Item), ownOnly: true);

        foreach (string record in store.Data.StorageLimit)
        {
            if (!world.GroundItems.Holds(record)) continue;
            if (_items.Create(record, 1) is not { } one || !store.Data.Accepts(record, one.Type) || !Fits(grid, one) || !Fits(inv, one)) continue;
            if (LooseSource.Nearest(world, _towns, cold, at, record, ownOnly: true) is { } loose && RoomLeft(world, store, loose.Item, cold))
                return loose;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="cold"/> picks <paramref name="item"/> off the ground for a <paramref name="store"/> that takes any item of its kind: no
    /// backpack with things in it, one the storage still has room for beside the loads on their way (<see cref="RoomLeft"/>), and one that fits
    /// <paramref name="inv"/>.
    /// </summary>
    bool PicksUpAnyOfType(World world, Machine store, CharacterCold cold, Items.Inventory inv, Items.ItemInstance item) =>
        item.Contents is not { Items.Count: > 0 } && StoresLoose(store, item) && Fits(inv, item) && RoomLeft(world, store, item, cold);

    /// <summary>
    /// A loose item on the ground the storage takes and has room for. Its section is not asked: a loose item keeps the one it was saved or dropped
    /// with (<b>Observed</b>, the owner's save: an item spawned on the ground has an empty section; one taken off the body keeps its equipment
    /// section), and picking it up puts it in <c>main</c>. A backpack goes with what it holds, as in <see cref="Accepted"/>.
    /// </summary>
    static bool StoresLoose(Machine store, Items.ItemInstance item) =>
        !item.LockedOn && !store.Closed
            && (store.Data.IsFurnace ? item.ItemFunction == SeveredLimbFunction : Keeps(store, item))
            && store.Storage is { } grid && Fits(grid, item);

    /// <summary>
    /// A loose stack (not the character's own kit) the storage takes and has room for.
    /// </summary>
    internal static bool Stores(Machine store, Items.ItemInstance item) => Accepted(store, item) && store.Storage is { } grid && Fits(grid, item);

    /// <summary>
    /// A loose stack (not the character's own kit) the storage takes, room aside. A backpack in the main grid goes whole with what it holds: the
    /// original's movers (<see cref="MachineData.Accepts(FcsRecordType, IReadOnlyList{string}, string, FcsRecordType)"/>) never ask for the contents
    /// (<c>FUN_140340f10</c> the record, <c>FUN_140343780</c> the record type and the worn flag; <b>Verified</b>).
    /// </summary>
    static bool Accepted(Machine store, Items.ItemInstance item) =>
        InGrid(item) && !store.Closed
            && (store.Data.IsFurnace ? item.ItemFunction == SeveredLimbFunction : Keeps(store, item));

    /// <summary>
    /// Whether an open storage takes the load a hauler has on its back (<see cref="IsBackLoad"/>), room aside: one for weapons, or one that takes
    /// the weapon among other things, since the hauler took it up for a storage that does (<see cref="HaulCarries"/>).
    /// </summary>
    static bool AcceptsBackLoad(CharacterCold cold, Machine store, Items.ItemInstance item) =>
        store is { Closed: false, Storage: not null, Data.IsFurnace: false } && IsBackLoad(cold, item) && Keeps(store, item);

    /// <summary>
    /// A stack 184 Ditching loot puts in the storage (<see cref="Data.Gameplay.Construction.MachineData.TakesLoot"/>) with room for it, out of
    /// where <see cref="MovesLoot"/> takes it from.
    /// </summary>
    internal static bool StoresLoot(Machine store, Items.ItemInstance item) =>
        MovesLoot(item, !store.Data.IsStorageBuilding, store.Data.ItemTypeLimit) && store.Data.TakesLoot(item.Record, item.Type)
            && InventoryCommands.KeptIn(store.Data.Id, item) && store.Storage is { } grid && Fits(grid, item);

    /// <summary>
    /// Whether 184 Ditching loot moves the item out of where its carrier has it (#3578). Into a <paramref name="general"/> storage (function 13)
    /// also what the carrier wears: its mover <c>FUN_140340da0</c> goes over the finder's own list (<c>FUN_140748bc0</c>,
    /// <see cref="Kidnap.TownDutySystem.LootOf"/>), worn weapons and armour included. A bag goes whole with what it holds: neither the list, the
    /// mover nor the store's add (<c>FUN_140745c80</c>) asks for its contents. Into a function 2 one (<c>FUN_140343780</c>) no item whose worn flag
    /// (<c>+0x129</c>) is set, but where it holds weapons (<paramref name="type"/>) also the one on the back (<c>FUN_140747e00</c>).
    /// <b>Verified</b>. The original does not ask whether that one is stolen; here only stolen ones are asked about (engine choice), and a fitted
    /// limb stays on.
    /// </summary>
    internal static bool MovesLoot(Items.ItemInstance item, bool general, FcsRecordType type) =>
        InGrid(item)
            || !item.LockedOn && (general ? !InventoryCommands.IsLimbSection(item.Section) : type == FcsRecordType.Weapon && item.Section == "back");

    /// <summary>
    /// The record the storage filters are asked about for a ditch trip: the one every ditchable item shares, else null; none without a filter.
    /// </summary>
    static string? DitchRecord(World world, CharacterCold cold, Items.Inventory inv) =>
        world.StorageHooks.Active
            ? Meitou.Simulation.Items.StorageHooks.OneRecord(Ditchable(world, cold, inv))
            : null;

    /// <summary>
    /// Whether <paramref name="m"/> takes <paramref name="item"/> during 242 Ditch all resources (the per-item storage finder
    /// <c>FUN_14059acd0</c>, slot <c>0x4a0</c>, <b>Verified</b>): a function 2 storage that accepts it and has room, or a machine of the finder's
    /// mask whose input of it has room (<see cref="TakesOutput"/>), such as a Campfire taking Raw Meat.
    /// </summary>
    static bool DitchesInto(Machine m, ItemInstance item) => IsLoose(item) && !m.Closed && TakesOutput(m, own: null, item);

    /// <summary>
    /// A storage or machine that takes something 242 Ditch all resources carries off from <paramref name="inv"/> (<see cref="DitchesInto"/>).
    /// </summary>
    static bool TakesDitched(World world, CharacterCold cold, Inventory inv, Machine m) =>
        m.IsPutTarget && HasDitchable(world, cold, inv, m);

    /// <summary>
    /// Whether there is a ditchable item, optionally one this target accepts. Without a worn bag or a filter the search visits only the
    /// inventory's own list, so an idle character needs no iterators for the implicit job check.
    /// </summary>
    static bool HasDitchable(World world, CharacterCold cold, Inventory inv, Machine? target = null)
    {
        if (world.DitchItemFilters.Active || inv.Backpack?.Contents is not null)
        {
            foreach (var item in Ditchable(world, cold, inv))
            {
                if (target is null || DitchesInto(target, item)) return true;
            }

            return false;
        }

        bool fed = false;
        foreach (var item in inv.Items)
        {
            if (IsDitchable(item, ref fed) && (target is null || DitchesInto(target, item))) return true;
        }

        return false;
    }

    /// <summary>
    /// What 242 Ditch all resources carries off (finder <c>FUN_1405a59a0</c>, its item collection <c>FUN_140749490</c>, <b>Verified</b>): ITEMs with
    /// <c>item function</c> 0 or 15, and food (function 3) but the first, in inventory order; an item a code mod's ditch filter keeps with
    /// <paramref name="cold"/> (<see cref="Items.IDitchItemFilter"/>) is left out.
    /// </summary>
    internal static IEnumerable<Items.ItemInstance> Ditchable(World world, CharacterCold cold, Items.Inventory inv)
    {
        var all = Ditchable(inv);
        var filters = world.DitchItemFilters;
        return filters.Active ? all.Where(item => !filters.Keeps(world, cold.Id, Meitou.Simulation.Items.DitchKind.Resources, item)) : all;
    }

    /// <summary>
    /// <see cref="Ditchable(World, CharacterCold, Items.Inventory)"/> before the code mods' filters.
    /// </summary>
    static IEnumerable<Items.ItemInstance> Ditchable(Items.Inventory inv)
    {
        bool fed = false;
        foreach (var item in inv.Searched(carriedBags: false))
        {
            if (IsDitchable(item, ref fed)) yield return item;
        }
    }

    /// <summary>
    /// One step of the item collection's walk (<see cref="Ditchable(World, CharacterCold, Items.Inventory)"/>): whether it lists
    /// <paramref name="item"/>. <paramref name="fed"/> starts false and turns true at the first food, which stays with the character.
    /// </summary>
    static bool IsDitchable(Items.ItemInstance item, ref bool fed)
    {
        if (item.Type != Meitou.Data.Fcs.FcsRecordType.Item) return false;
        if (item.ItemFunction != Meitou.Simulation.Items.FeedSystem.FoodFunction)
            return item.ItemFunction is 0 or Meitou.Simulation.Items.FeedSystem.RawFoodFunction;

        bool spare = fed;
        fed = true;
        return spare;
    }

    /// <summary>
    /// What <paramref name="cold"/>, on its way to <paramref name="store"/> with a load, puts in there if it has the room: a hauler's
    /// <see cref="Delivered"/> before the room is asked, an operator's carried output of its machine (<see cref="HaulAt"/>).
    /// </summary>
    internal static IEnumerable<ItemInstance> HaulLoad(World world, CharacterCold cold, Machine store)
    {
        if (cold.Inventory is not { } inv) return [];
        if (cold.HaulTo is null)
        {
            return cold.OperateSite is { } at && world.Machines.Find(at) is { } machine
                ? CarriedMade(cold, inv, machine).Where(i => AcceptsOutput(store, own: null, i))
                : [];
        }

        return Ditching(cold)
            ? Ditchable(world, cold, inv).Where(i => IsLoose(i) && AcceptsOutput(store, own: null, i))
            : inv.Searched(carriedBags: false).Where(i => (Accepted(store, i) || AcceptsBackLoad(cold, store, i)) && HaulWants(world, store, i));
    }

    /// <summary>
    /// What a hauler puts into the target: for a ditch run what <see cref="Ditchable"/> lists and <see cref="DitchesInto"/> takes, else what
    /// <see cref="Takes"/> allows.
    /// </summary>
    static IEnumerable<Items.ItemInstance> Delivered(World world, CharacterCold cold, Items.Inventory inv, Machine store, bool ditch) =>
        ditch
            ? Ditchable(world, cold, inv).Where(i => DitchesInto(store, i))
            : inv.Searched(carriedBags: false).Where(i => Takes(world, cold, store, i));

    /// <summary>
    /// The player's complete machine (not a storage) nearest a storage within <see cref="InFinderRange"/> whose output (a bench's:
    /// its finished items) holds items the storage takes and <paramref name="inv"/> has room to carry (ties: the lower site id); another faction's
    /// public one only as <paramref name="by"/>'s faction's Haul to storage takes it (<see cref="Player.PlayerRoster.StoreReachOf"/>).
    /// </summary>
    string? HaulSource(World world, CharacterCold by, BuildSite storage, Machine store, Inventory inv, HaulReach? overrideReach = null)
    {
        if (store.Data.IsFurnace) return null;

        string? best = null;
        float bestGap = float.MaxValue;
        var reach = world.Players.StoreReachOf(world, by, overrideReach);
        int owner = world.Players.OfCharacter(by)?.Index ?? -1;
        foreach (var s in _sourcesInReach.WithinFor(world, SiteStamp(world), world.Machines.Suppliers, storage.Position, owner,
            reach.Reach != HaulReach.Private, world.Machines.SuppliersRevision))
        {
            bool holds = s.Output is { Count: > 0 } || s.Craft is { Done.Count: > 0 };
            if (!holds || Site(world, s) is not { Complete: true } site || !world.Players.MayPick(by, site, reach)) continue;

            float gap = Gap(site.Position, storage.Position);
            if (gap > bestGap || (gap == bestGap && string.CompareOrdinal(s.Site, best) > 0)) continue;
            if (!InFinderRange(site.Position, storage.Position) || !Offers(world, s, store, by, inv)) continue;

            best = s.Site;
            bestGap = gap;
        }

        return best;
    }

    /// <summary>
    /// Starts list job <paramref name="k"/> by its type: building, operating, hauling or a turret.
    /// </summary>
    void StartJob(World world, int slot, int k)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        var job = cold.Jobs[k];
        if (job.Type == TaskType.JobBuilder)
        {
            End(world, slot);
            if (Construction!.EngineerWork(world, slot) is { } work) Construction.StartBuilding(world, slot, work, k);
            return;
        }

        if (PermaJobs.Follows(job.Type))
        {
            if (FollowedBy(world, slot, cold, k) is not { } target) return;
            End(world, slot);

            // The Bodyguard job's follow runs row 45, whose fights the contributor plans (FollowDefence); the verb always gives the job. The circle was
            // broken when the job was added.
            MovementSystem.Follow(world, slot, target, TaskSource.Job, k, job.Type);
            return;
        }

        var site = Site(world, job.Site!)!;
        var m = Ensure(world, site)!;
        var request = new TaskRequest(CharacterTask.Haul, job.Type, TaskSource.Job) { Job = k, Site = site.Id };
        if (job.Type is TaskType.OperateMachinery or TaskType.ManATurretPlayerJob or TaskType.UseTrainingDummy or TaskType.OperateAutomaticMachinery
            || !(m.Data.IsStorage || m.Data.IsFurnace) || m.Storage is null)
        {
            bool there = cold.OperateSite == site.Id && table.Next[slot].Task == (byte)CharacterTask.Operate;
            if (!there) TaskStart.Start(world, slot, request with { Task = CharacterTask.Operate });
            else if (cold.Running is { } running && running.Runs(CharacterTask.Operate))
                cold.Running = running with { Source = TaskSource.Job, Row = job.Type, Job = k, Implicit = false, Resume = CharacterTask.Idle };
        }
        else TaskStart.Start(world, slot, request);
    }

    /// <summary>
    /// Whether <paramref name="store"/> is a valid destination for a <see cref="CharacterTask.Haul"/> trip: a storage or item furnace with an open
    /// grid, or for a ditch trip (<paramref name="ditch"/>) any put-target machine with inputs (<see cref="Machine.IsPutTarget"/>).
    /// </summary>
    static bool ValidHaulTarget(Machine store, bool ditch) =>
        (store.Data.IsStorage || store.Data.IsFurnace) && store.Storage is not null && !store.Closed
        || ditch && store.IsPutTarget && !store.Data.IsStorage && store.Inputs.Length > 0;

    /// <summary>
    /// A <see cref="CharacterTask.Haul"/> trip to a storage or ditch target: what the character already carries for it goes there first; else a
    /// "Hauling to" job picks up a loose item (<see cref="LooseFor"/>, the finder's first pass); else it fetches a machine's output.
    /// </summary>
    void StartHaulTrip(World world, int slot, BuildSite storage, Machine store, bool ditch = false)
    {
        var table = world.Characters;
        if (!ValidHaulTarget(store, ditch))
        {
            TaskStart.Stand(table, slot);
            TaskStart.End(world, slot, TaskEnd.Done);
            return;
        }

        var cold = table.Cold(slot)!;
        cold.OperateSite = null;
        cold.HaulFetch = null;
        cold.Operating = false;
        ref var n = ref table.Next[slot];
        TaskStart.Stand(table, slot);
        table.SetTask(slot, CharacterTask.Haul);
        n.Mode = MoveStart.Start(cold);
        n.TaskTime = 0;
        bool carries = cold.Inventory is { } inv && Delivered(world, cold, inv, store, ditch).Any();
        cold.HaulTo = storage.Id;
        cold.HaulItem = null;
        if (!carries && !ditch && LooseFor(world, cold, n.Position, store) is { } loose)
        {
            cold.HaulItem = loose.Id;
            cold.HaulSite = storage.Id;
            _sweep = true;
            return;
        }

        cold.HaulSite = carries
            ? storage.Id
            : !ditch && cold.Inventory is { } bag
                ? HaulSource(world, cold, storage, store, bag, RunningJobReach(cold))
                : null;
        _sweep = true;
    }

    /// <summary>
    /// Puts what the hauler delivers into <paramref name="store"/>: into its matching inputs for a production machine
    /// (<see cref="DepositInputs"/>), else into its grid until one does not fit, which goes back into its inventory (or onto the ground). A storage
    /// that clears marks (<see cref="Player.HeldItemTheft.ClearsMarks"/>) takes each item unmarked.
    /// </summary>
    void Deposit(World world, CharacterCold cold, Items.Inventory inv, Machine store)
    {
        var items = Delivered(world, cold, inv, store, Ditching(cold)).ToList();
        if (!(store.Data.IsStorage || store.Data.IsFurnace) || store.Storage is not { } grid)
        {
            DepositInputs(inv, store, items);
            return;
        }

        bool clears = Player.HeldItemTheft.ClearsMarks(world, world.Players.OfCharacter(cold), store.Site);
        foreach (var item in items)
        {
            var mark = item.Mark;
            bool onBack = IsBackLoad(cold, item);
            inv.Remove(item);
            if (clears) item.Mark = StolenMark.None;
            if (grid.Add(item))
            {
                if (onBack) Assembly?.RefreshEquipment(cold);
                continue;
            }

            item.Mark = mark;
            if (!KeepLoad(cold, inv, item, onBack)) world.GroundItems.Drop(item, store.Position, 0);
            break;
        }
    }

    /// <summary>
    /// Puts the delivered items <paramref name="items"/> into <paramref name="machine"/>'s matching inputs up to each input's
    /// <see cref="InputSlot.FillRoom"/>, removing what moved from <paramref name="inv"/>.
    /// </summary>
    static void DepositInputs(Inventory inv, Machine machine, List<ItemInstance> items)
    {
        foreach (var item in items)
        {
            foreach (var input in machine.Inputs)
            {
                if (!input.Takes(item.Record)) continue;

                int n = Math.Min(input.FillRoom, item.Quantity);
                if (n <= 0) continue;

                input.Count += n;
                item.Quantity -= n;
                if (item.Quantity == 0)
                {
                    inv.Remove(item);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// The haul trip is a ditching (242): the implicit job's, or a builder making room (<see cref="MakeRoom"/>).
    /// </summary>
    static bool Ditching(CharacterCold cold) => cold.Running is { Row: TaskType.DitchAllResources } run && run.Runs(CharacterTask.Haul);

    /// <summary>
    /// A hauler at the end of a leg (serial): at the source it takes the output, then makes for the storage; at the destination it puts in what it
    /// takes and the job's trip ends.
    /// </summary>
    void HaulStep(World world, int slot)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        ref var n = ref table.Next[slot];
        if (Lingers(cold))
        {
            Linger(world, slot, ref n);
            return;
        }

        if (cold.HaulTo is not { } storeId || cold.HaulSite is not { } at
            || Site(world, storeId) is not { Complete: true }
            || world.Machines.Find(storeId) is not { } store || !ValidHaulTarget(store, Ditching(cold))
            || Site(world, at) is not { Complete: true } atSite || world.Machines.Find(at) is not { } there || !Able(cold)
            || cold.Inventory is not { } inv)
        {
            End(world, slot);
            return;
        }

        if (cold.HaulItem is { } loose)
        {
            PickUpLoose(world, slot, cold, inv, store, loose);
            return;
        }

        if (!AtSite(world, n, atSite, there)) return;
        if (at != storeId)
        {
            TakeForHaul(world, cold, inv, there, store);

            // The walk stops here, as at a loose item (PickUpLoose), so the leg to the storage starts after the beat.
            StopWalk(ref n, cold);
            if (Delivered(world, cold, inv, store, Ditching(cold)).Any()) cold.HaulSite = storeId;
            else End(world, slot);
            return;
        }

        Deposit(world, cold, inv, store);

        // The hauler stands the beat at the storage (Linger) before the trip ends.
        world.Machines.Touch();
        StopWalk(ref n, cold);
        cold.HaulSite = null;
    }

    /// <summary>
    /// A "Hauling to" job's take at its source (row 92, <c>Task_EmptyMachine</c> with flag 0, <see cref="FillDemand"/>): of what
    /// <paramref name="store"/> accepts, a producer's output, or while a bench's output holds an item (<see cref="BenchOffers"/>) the entry of its
    /// list the source pick offered (<see cref="HaulOffer"/>), up to <see cref="StorageLoad"/>: the original's count for a storage that takes the
    /// item, which the job's storage is.
    /// </summary>
    void TakeForHaul(World world, CharacterCold cold, Inventory inv, Machine there, Machine store)
    {
        if (there.Output is { Count: > 0 } output && Accepts(store, output.Recipe.Item))
        {
            int before = output.Count;
            TakeOutput(there, output.Recipe.Item, StorageLoad(world, store, cold, Units(output.Recipe.Item, before)), inv);
            if (output.Count != before) world.Machines.Touch();
        }

        if (there.Craft is not { Done.Count: > 0 }) return;

        var entry = HaulOffer(world, there, store, cold, inv);
        if (entry.Item is null) return;

        int count = StorageLoad(world, store, cold, Listed(there, entry.Slot, entry.Item));
        TakeListed(world, cold, inv, there, entry.Slot, entry.Item, count);
    }

    /// <summary>
    /// Whether <paramref name="store"/> accepts items of record <paramref name="record"/> (<see cref="MachineData.Accepts"/>).
    /// </summary>
    bool Accepts(Machine store, string record) => _items.Create(record, 1) is { } unit && store.Data.Accepts(unit.Record, unit.Type);

    /// <summary>
    /// A hauler standing at its storage after the drop-off (<see cref="HaulStep"/>): the trip has a storage but no leg or loose item left.
    /// </summary>
    static bool Lingers(CharacterCold cold) => cold.HaulTo is not null && cold.HaulSite is null && cold.HaulItem is null;

    /// <summary>
    /// The beat after a drop-off (<see cref="StepPauseSeconds"/>, set by <see cref="StopWalk"/>): the trip ends once it has passed, so the next job's
    /// walk starts after it.
    /// </summary>
    static void Linger(World world, int slot, ref CharacterHot n)
    {
        n.TaskTime -= world.TickSeconds;
        if (n.TaskTime <= 0) End(world, slot);
    }

    /// <summary>
    /// A hauler at the loose item it fetches (<c>Task_Pickup</c>, docs/game/buildings-production.md "Hauling"): the stack goes into the inventory
    /// (what does not fit, or with <see cref="World.FullHaulLoads"/> finds no room in the storage, stays on the ground), then it makes for the storage with what the storage takes; with nothing it can take the trip ends.
    /// The walk to the item stops at the pick-up, so the leg to the storage starts after <see cref="StepPauseSeconds"/>: a walk left to end by
    /// itself set the idle wait of a finished path, and the hauler stood up to 10 s with its load. Not there yet: nothing happens (the walk is <see cref="ApproachLoose"/>'s).
    /// </summary>
    void PickUpLoose(World world, int slot, CharacterCold cold, Items.Inventory inv, Machine store, int item)
    {
        ref var n = ref world.Characters.Next[slot];
        if (world.GroundItems.Find(item) is not { } loose || loose.OwnedBy >= 0 && loose.OwnedBy != cold.Faction)
        {
            End(world, slot);
            return;
        }

        if (!PickUps.InReach(n.Position, loose.Position)) return;

        int before = loose.Item.Quantity;
        int wanted = world.FullHaulLoads ? StorageLoad(world, store, cold, [loose.Item]) : before;
        if (TakeLoose(world, inv, loose, wanted) > 0) world.EmitSound(SoundKind.PickedUp, slot, n.Position);

        cold.HaulItem = null;
        StopWalk(ref n, cold);
        if (Delivered(world, cold, inv, store, ditch: false).Any()) cold.HaulSite = store.Site;
        else End(world, slot);
    }

    /// <summary>
    /// Moves up to <paramref name="wanted"/> units of a loose stack into <paramref name="inv"/>, the rest staying on the ground; the units moved.
    /// </summary>
    static int TakeLoose(World world, Inventory inv, GroundItem loose, int wanted)
    {
        var stack = loose.Item;
        if (wanted >= stack.Quantity)
        {
            int before = stack.Quantity;
            if (!inv.Add(stack)) return before - stack.Quantity;

            world.GroundItems.Take(loose.Id);
            return before;
        }

        if (wanted <= 0) return 0;

        int moved = Placed(inv, stack.WithQuantity(wanted));
        stack.Quantity -= moved;
        return moved;
    }

    /// <summary>
    /// The walk of a hauler to the loose item it fetches: it stands once in reach (<see cref="PickUps.InReach"/>); a path that ended short leaves the
    /// item out for <see cref="ConstructionSystem.UnreachableSeconds"/> (<see cref="LooseSource.Key"/>) and ends the trip, so the next pick is
    /// another source.
    /// </summary>
    void ApproachLoose(World world, int slot, ref CharacterHot n, CharacterCold cold, int item, float dt)
    {
        if (world.GroundItems.Find(item) is not { } loose || !Able(cold))
        {
            End(world, slot);
            return;
        }

        if (PickUps.InReach(n.Position, loose.Position))
        {
            StopWalk(ref n, cold);
            return;
        }

        if ((n.Flags & (ushort)MoveFlags.OnItsWay) != 0) return;
        if (n.TaskTime > 0)
        {
            cold.NoteUnreachable(LooseSource.Key(item), world.Tick + (long)MathF.Ceiling(ConstructionSystem.UnreachableSeconds / world.TickSeconds));
            End(world, slot);
            return;
        }

        n.Goal = new Vector2(loose.Position.X, loose.Position.Z);
        (cold.GoalHeight, cold.GoalHeightAt) = (loose.Position.Y, n.Goal);
        n.Mode = MoveStart.Start(cold);
        n.Flags |= (ushort)MoveFlags.NeedPath;
        n.TaskTime = PursuitSystem.RepathSeconds;
    }
}
