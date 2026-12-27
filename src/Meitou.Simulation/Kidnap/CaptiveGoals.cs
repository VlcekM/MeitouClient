using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Kidnap;

/// <summary>
/// The captive and slave goals as goals of the one chooser (docs/simulation.md "Captives", "Engine goals"): the prisoner's fate (135, 139, 282), the
/// eaters and worshippers (230, 232, 233, 237), the dogs' limb play (277, 278, 279), an animal's food pick-up (259), the slavers' processing, capture, carry and shouting (167, 168,
/// 183, 188, 260), their logistics (172, 173, 192, 194, 217, 218, 245) and the liberators (276). A serial look keeps what each member's finder
/// finds and the desires that read other characters or the town timers; the think's desire, finder and states read the picks; a chosen goal is
/// acted out as a <see cref="CaptiveJob"/> of its worker (<see cref="CaptiveSystem"/>), done at the original's own end.
/// </summary>
internal sealed class CaptiveGoals(CaptiveSystem captives, PopulationData data)
{
    #region Registration

    /// <summary>
    /// The captive goal types, in the order their picks are kept.
    /// </summary>
    static readonly TaskType[] Types =
    [
        TaskType.KillARandomCageOccupant, TaskType.EatARandomCageOccupantMeasuredRate, TaskType.EatARandomCageOccupant, TaskType.EatARandomDeadBody,
        TaskType.EatARandomKoBody, TaskType.FindCropsToEat, TaskType.FogmanWorshipVictim, TaskType.AnimalFetchALimb,
        TaskType.PlayBecauseIHaveALimbInMouth, TaskType.ChaseAllyDogsWithMouthLimbs, TaskType.NewSlaveProcessing, TaskType.SlaveWatching,
        TaskType.CaptureNewSlaves, TaskType.CarryWoundedSlaves, TaskType.GatherSlavesFromCages, TaskType.GatherSlavesFromCagesIfFemaleOrBeast,
        TaskType.GatherSlavesFromCagesIfItsAnExportTown, TaskType.WorkTheSlaves, TaskType.GoToSomewhereForDeliveringSlaves,
        TaskType.GiveAllMySlavesTo, TaskType.GiveAllMySlavesToIfItsAnImportTown, TaskType.SlaveGetInMyMastersCage, TaskType.LiberateAllThePrisoners,
        TaskType.EatFoodOnGround,
    ];

    /// <summary>
    /// Each type's index in <see cref="Types"/> by type number (-1: no captive goal).
    /// </summary>
    static readonly int[] IndexOfType = BuildIndex();

    /// <summary>
    /// Builds <see cref="IndexOfType"/>.
    /// </summary>
    static int[] BuildIndex()
    {
        if (Types.Length > 32) throw new InvalidOperationException("The captive goal mask holds 32 types.");

        var index = Enumerable.Repeat(-1, TaskBehaviours.TypeCount).ToArray();
        for (int k = 0; k < Types.Length; k++) index[(int)Types[k]] = k;
        return index;
    }

    /// <summary>
    /// Registers each goal with the rows of its plan its job carries out (<see cref="DutyGoals.Register"/>; leaf rows from the TaskData providers:
    /// 134 Kill prisoner, 220 Eat prisoner, 231 Eating crops, 236 Worshiping, 3 the limb's or the food's pick-up, 40 the chase, 182 / 166 / 181 the processing,
    /// cuff and strip, 170 / 25 the lift and its first aid, 174 Ordering slaves, 159 Talking, 53 the trip, 107 Imprisoned, 110 the release).
    /// </summary>
    internal void Register(DutyGoals goals)
    {
        goals.Register(TaskType.KillARandomCageOccupant, GoalOf(TaskType.KillARandomCageOccupant), TaskType.KillCageOccupant);
        foreach (var eat in new[] { TaskType.EatARandomCageOccupantMeasuredRate, TaskType.EatARandomCageOccupant, TaskType.EatARandomDeadBody,
                     TaskType.EatARandomKoBody })
            goals.Register(eat, GoalOf(eat), TaskType.EatTargetAlive);

        goals.Register(TaskType.FindCropsToEat, GoalOf(TaskType.FindCropsToEat), TaskType.EatCrops);
        goals.Register(TaskType.FogmanWorshipVictim, GoalOf(TaskType.FogmanWorshipVictim), TaskType.WorshipTarget);
        goals.Register(TaskType.AnimalFetchALimb, GoalOf(TaskType.AnimalFetchALimb), TaskType.Pickup);
        goals.Register(TaskType.EatFoodOnGround, GoalOf(TaskType.EatFoodOnGround), TaskType.Pickup);
        goals.Register(TaskType.PlayBecauseIHaveALimbInMouth, GoalOf(TaskType.PlayBecauseIHaveALimbInMouth));
        goals.Register(TaskType.ChaseAllyDogsWithMouthLimbs, GoalOf(TaskType.ChaseAllyDogsWithMouthLimbs), TaskType.GetNearTo);
        foreach (var watch in new[] { TaskType.NewSlaveProcessing, TaskType.SlaveWatching })
            goals.Register(watch, GoalOf(watch), TaskType.ProcessAndStripNewSlave, TaskType.ChainTarget, TaskType.StripTargetsWeapons);

        goals.Register(TaskType.CaptureNewSlaves, GoalOf(TaskType.CaptureNewSlaves), TaskType.ChainTarget, TaskType.StripTargetsWeapons);
        goals.Register(TaskType.CarryWoundedSlaves, GoalOf(TaskType.CarryWoundedSlaves), TaskType.LiftObjectButHealFirst, TaskType.FirstAidOrder);
        foreach (var gather in new[] { TaskType.GatherSlavesFromCages, TaskType.GatherSlavesFromCagesIfFemaleOrBeast,
                     TaskType.GatherSlavesFromCagesIfItsAnExportTown })
            goals.Register(gather, GoalOf(gather), TaskType.GetSlave);

        foreach (var talk in new[] { TaskType.WorkTheSlaves, TaskType.GiveAllMySlavesTo, TaskType.GiveAllMySlavesToIfItsAnImportTown })
            goals.Register(talk, GoalOf(talk), TaskType.SendDialogueSignal);

        goals.Register(TaskType.GoToSomewhereForDeliveringSlaves, GoalOf(TaskType.GoToSomewhereForDeliveringSlaves), TaskType.TravelToTargetTown);
        goals.Register(TaskType.SlaveGetInMyMastersCage, GoalOf(TaskType.SlaveGetInMyMastersCage), TaskType.UseCage);
        goals.Register(TaskType.LiberateAllThePrisoners, GoalOf(TaskType.LiberateAllThePrisoners), TaskType.ReleasePrisoner);
    }

    /// <summary>
    /// The chooser's view of goal <paramref name="type"/>.
    /// </summary>
    Goal GoalOf(TaskType type) => new(this, type);

    #endregion

    #region Picks

    /// <summary>
    /// What a finder found: the target as the plan holds it, the cage or farm it is in or at, the ground item, and the town.
    /// </summary>
    readonly record struct Found(PlanTarget Target, string Place, int Item, CampaignTown Town);

    /// <summary>
    /// A member's last look for one goal: who looked, the desire the look read and what the finder found.
    /// </summary>
    readonly record struct Pick(CharacterId Id, float Desire, Found Found);

    /// <summary>
    /// The picks of each goal (<see cref="Types"/> order) by slot (hashed).
    /// </summary>
    readonly SortedDictionary<int, Pick>[] _picks = Types.Select(_ => new SortedDictionary<int, Pick>()).ToArray();

    /// <summary>
    /// Goals with picks at each slot's last look, one bit per entry of <see cref="Types"/> (up to 32). Pruning may already have dropped
    /// a stale pick when the slot next comes up.
    /// </summary>
    uint[] _pickMasks = [];

    /// <summary>
    /// The table's lifecycle at the last prune. Suspending a character also makes its id stop resolving.
    /// </summary>
    long _prunedLifecycle = -1;

    /// <summary>
    /// Per-partition mailbox of slots whose <see cref="Ai.AiMind.CommitEnded"/> was set during this tick's parallel think.
    /// </summary>
    readonly SlotMailbox _commitEndedMailbox = new();

    /// <summary>
    /// Reused scratch list for draining <see cref="_commitEndedMailbox"/> in ascending slot order.
    /// </summary>
    readonly List<int> _commitEndedSlots = [];

    /// <summary>
    /// Ensures <see cref="_commitEndedMailbox"/> has buckets for <paramref name="partitions"/> partitions.
    /// </summary>
    internal void PrepareCommitEndedMailbox(int partitions) => _commitEndedMailbox.Prepare(partitions);

    /// <summary>
    /// Posts <paramref name="slot"/> from <paramref name="partitionIndex"/> when its commitment ended during think.
    /// </summary>
    internal void NoteCommitEnded(int partitionIndex, int slot)
    {
        if (partitionIndex >= 0) _commitEndedMailbox.Post(partitionIndex, slot);
        else _commitEndedMailbox.PostSerial(slot);
    }

    /// <summary>
    /// The finders' look (serial, the captive step), for each character on its slot's turn every <paramref name="every"/> ticks, and for one whose
    /// <c>+0x21</c> commitment ended at this tick's think (<see cref="AiMind.CommitEnded"/>): the look skipped its goals while it was committed
    /// (<see cref="MarkListed"/>), and the original's chooser asks their finders at its next choice.
    /// </summary>
    internal void Look(World world, int every)
    {
        var table = world.Characters;
        bool hasCommitEnded = _commitEndedMailbox.Drain(_commitEndedSlots);
        int ci = 0;
        int highWater = table.HighWater;
        int period = Math.Max(1, every);
        int firstTurn = (int)(world.Tick % period);
        _looking = true;
        try
        {
            int nextTurn = firstTurn;
            while (nextTurn < highWater || hasCommitEnded && ci < _commitEndedSlots.Count)
            {
                int commitSlot = hasCommitEnded && ci < _commitEndedSlots.Count ? _commitEndedSlots[ci] : int.MaxValue;
                int s;
                if (commitSlot < nextTurn)
                {
                    s = commitSlot;
                    ci++;
                    if (s >= highWater) continue;
                    if (table.Cold(s)?.Ai is not { CommitEnded: true } mind) continue;
                    mind.CommitEnded = false;
                }
                else
                {
                    s = nextTurn;
                    nextTurn += period;
                    if (commitSlot == s) ci++;
                    if (table.Cold(s)?.Ai is { CommitEnded: true } mind) mind.CommitEnded = false;
                }

                LookAt(world, s);
            }
        }
        finally
        {
            _looking = false;
            _bodies = null;
            _mouthfuls = null;
            _farmsReady = false;
        }

        if (_prunedLifecycle == table.LifecycleVersion) return;

        foreach (var picks in _picks) GoalPicks.Prune(table, picks, static p => p.Id);
        _prunedLifecycle = table.LifecycleVersion;
    }

    /// <summary>
    /// The picks of the character at <paramref name="s"/>: for a member with a mind of its own, each captive goal its role, slave or race list holds
    /// in the hour (as <see cref="AiSystem.WeighsGoal"/> reads them) keeps its desire and target; for a player-faction mind those of its master's
    /// Slave list while it obeys (<see cref="AiSystem.ObeyedRoles"/>) and those of its own lists on the chooser's rungs (<see cref="Ladder.OnRungs"/>:
    /// an animal's race goals), looked for under the engine's empty board; else none.
    /// </summary>
    internal void LookAt(World world, int s)
    {
        if (s < 0) return;

        var table = world.Characters;
        var cold = table.Next[s].Alive ? table.Cold(s) : null;
        uint previous = s < _pickMasks.Length ? _pickMasks[s] : 0;
        uint kept = 0;

        if (cold is not null && ListsOf(world, s, cold) is { } lists)
        {
            var mind = cold.Ai!;
            var committed = TierRungs.CommittedTo(world, mind, world.Hour);
            uint listed = MarkListed(world, lists.Roles, lists.Own, mind.PlayerSide, lists.Obeyed, committed);

            // A finder can announce its choice. Run it once in Types order even when both lists name the same goal.
            for (uint bits = listed; bits != 0; bits &= bits - 1)
            {
                int k = BitOperations.TrailingZeroCount(bits);
                if (LookFor(world, k, s, cold, lists.Squad, lists.Board)) kept |= 1u << k;
            }
        }

        if (kept == previous) return;

        for (uint lost = previous & ~kept; lost != 0; lost &= lost - 1)
        {
            _picks[BitOperations.TrailingZeroCount(lost)].Remove(s);
        }

        if (s >= _pickMasks.Length) Array.Resize(ref _pickMasks, Math.Max(s + 1, _pickMasks.Length * 2));
        _pickMasks[s] = kept;
    }

    /// <summary>
    /// The squad, board and lists whose captive goals the character's look weighs: a player-faction mind its master's Slave list while it obeys, else
    /// its autonomous squad's package role, and its own lists, under its board (<see cref="AiSystem.PlayerSideBoard"/>); an NPC with a mind of its
    /// own and a squad board its role list (an obeying slave's: its master's Slave list) and race list; null for any other character.
    /// <c>Obeyed</c>: the role list is the master's Slave list.
    /// </summary>
    static (Squad Squad, Blackboard Board, IReadOnlyList<AiGoal> Roles, IReadOnlyList<AiGoal> Own, bool Obeyed)? ListsOf(World world, int s,
        CharacterCold cold)
    {
        if (cold.Ai is { PlayerSide: true, Squad: var side } player)
        {
            var obeyedSide = AiSystem.ObeyedRoles(world, side, cold);
            var sideRoles = obeyedSide ?? AiSystem.PlayerSideRoles(world, side, world.Characters.IdOf(s), cold);
            return (side, AiSystem.PlayerSideBoard(side), sideRoles, player.RaceGoals, obeyedSide is not null);
        }

        if (cold is not { IsPlayer: false, Ai: { Player: false, Squad: { Ai: { } board } squad } mind }) return null;

        var obeyed = AiSystem.ObeyedRoles(world, squad, cold);
        var roles = obeyed ?? AiSystem.PackageRoles(world, squad, board, world.Characters.IdOf(s), cold);
        return (squad, board, roles, mind.RaceGoals, obeyed is not null);
    }

    /// <summary>
    /// Marks the captive goals of the member's role and own lists (<see cref="ListsOf"/>) that hold in the hour, one bit per type. With
    /// <paramref name="rungsOnly"/> (a player-faction mind) only the own lists' types on the chooser's rungs (<see cref="Ladder.OnRungs"/>).
    /// While the member is <paramref name="committed"/> to a goal, only the goals committed mode scores (<c>FUN_140510ef0</c>, <b>Verified</b>;
    /// <see cref="TierRungs.CommittedTo"/>): that goal, those of a tier above its priority, and, of the master's Slave list
    /// (<paramref name="obeyed"/>), all of them unless it is committed above priority 2, as the urgent job pass scores them before the tiers. No
    /// other goal's desire or finder is asked, so a seated eater's finder picks and announces no victim.
    /// </summary>
    static uint MarkListed(World world, IReadOnlyList<AiGoal> roles, IReadOnlyList<AiGoal> own, bool rungsOnly, bool obeyed, AiGoal? committed)
    {
        var rolesFloor = obeyed && committed is { Task.Priority: <= TaskPriority.NonUrgent } ? null : committed;

        return Mark(roles, world.Hour, rungsOnly: false, rolesFloor) | Mark(own, world.Hour, rungsOnly, committed);
    }

    /// <summary>
    /// Marks the captive goals of one list that hold in <paramref name="hour"/>, while <paramref name="committed"/> only it and those of a priority
    /// above it (<see cref="MarkListed"/>).
    /// </summary>
    static uint Mark(IReadOnlyList<AiGoal> list, int hour, bool rungsOnly, AiGoal? committed)
    {
        uint mask = 0;
        for (int g = 0; g < list.Count; g++)
        {
            var goal = list[g];
            var type = goal.Task.Type;
            if ((uint)type >= (uint)IndexOfType.Length || IndexOfType[(int)type] is not (>= 0 and var k)) continue;
            if (!goal.InWindow(hour)) continue;
            if (committed is not null && type != committed.Task.Type && goal.Task.Priority <= committed.Task.Priority)
                continue;

            if (!rungsOnly || Ladder.OnRungs.Contains(type)) mask |= 1u << k;
        }

        return mask;
    }

    /// <summary>
    /// One goal's look for the member: its desire first (the chooser asks the finder only for a wanted goal), then its finder, which keeps the target
    /// its job works while the goal holds the member. 278 keeps no pick: its desire is the member's own and it has no finder. Returns whether a pick
    /// is kept for the slot.
    /// </summary>
    bool LookFor(World world, int k, int s, CharacterCold cold, Squad squad, Blackboard board)
    {
        var type = Types[k];
        var id = world.Characters.IdOf(s);
        float desire = DesireOf(world, s, cold, squad, board, type, out var town);
        if (!(desire > 0) || type == TaskType.PlayBecauseIHaveALimbInMouth) return false;

        var found = captives.JobOf(id, type) is { } job
            ? new Found(job.Target, job.Cage, job.Item, job.Town)
            : FindFor(world, s, cold, squad, board, type, town);
        if (found is not { } f) return false;

        _picks[k][s] = new Pick(id, desire, f);

        return true;
    }

    /// <summary>
    /// The asker's pick for its goal; null for none or another character's.
    /// </summary>
    Pick? PickOf(in DutyAsk ask) =>
        IndexOfType[(int)ask.Type] is >= 0 and var k && _picks[k].TryGetValue(ask.Slot, out var pick) && pick.Id == ask.Id ? pick : null;

    /// <summary>
    /// Adds the picks to the state hash, only while there are any; 259's (<see cref="Types"/>' last) only while it has some, as no base race lists it
    /// (only a player-faction animal holds it), so a world without one hashes as before it was a goal.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (_picks.All(p => p.Count == 0)) return;

        hasher.Add(0x43617047);   // "CapG"
        foreach (var picks in _picks)
        {
            if (picks.Count == 0 && ReferenceEquals(picks, _picks[^1])) continue;

            hasher.Add(picks.Count);
            foreach (var (slot, pick) in picks)
            {
                hasher.Add(slot);
                hasher.Add(pick.Id);
                hasher.Add(pick.Desire);
                hasher.Add(pick.Found.Target.Character ?? CharacterId.None);
                hasher.Add(Rng.StableHash(pick.Found.Target.Fixture ?? ""));
                hasher.Add(pick.Found.Target.Position);
                hasher.Add(Rng.StableHash(pick.Found.Place));
                hasher.Add(pick.Found.Item);
                hasher.Add(pick.Found.Town.Site);
                if (pick.Found.Town is { Site: < 0, IsNone: false } town) hasher.Add(CaptiveSystem.TimerKey(town));
            }
        }
    }

    #endregion

    #region Desires

    /// <summary>
    /// The goal's own desire as the look reads it (serial: the kill rate's timer, the slave lists), and the town it read.
    /// </summary>
    float DesireOf(World world, int s, CharacterCold cold, Squad squad, Blackboard board, TaskType type, out CampaignTown town)
    {
        town = CampaignTown.None;
        switch (type)
        {
            case TaskType.KillARandomCageOccupant or TaskType.EatARandomCageOccupantMeasuredRate:
                // AI slot 20 (FUN_14032e9b0): the town's timer is read (and made) before any cage test.
                town = captives.FateTown(world, s, board);
                return !town.IsNone && captives.KillDue(world, town, s) ? 1 : 0;
            case TaskType.EatARandomCageOccupant:
                town = captives.FateTown(world, s, board);
                return 1;
            case TaskType.ChaseAllyDogsWithMouthLimbs:
                return CaptiveSystem.ChaseDesire(world, cold);
            case TaskType.EatFoodOnGround:
                return Items.FeedSystem.EatDesire(world, s, cold);
            case TaskType.GatherSlavesFromCages or TaskType.GatherSlavesFromCagesIfFemaleOrBeast:
                return SlavesUp(world, squad) <= 3 ? 1 : 0;
            case TaskType.GatherSlavesFromCagesIfItsAnExportTown:
                return captives.ExportTown(world, cold, StatusSite(world, s, cold)) ? 1 : 0;
            case TaskType.WorkTheSlaves or TaskType.GoToSomewhereForDeliveringSlaves or TaskType.GiveAllMySlavesTo:
                return captives.DeliverDesire(world, squad);
            case TaskType.GiveAllMySlavesToIfItsAnImportTown:
                return InPrisonOrCamp(world, s, cold) ? captives.DeliverDesire(world, squad) : 0;
            default:
                return 1;
        }
    }

    /// <summary>
    /// AI slot 63's count (<c>FUN_14059b940</c>, <b>Verified</b>): the platoon's slaves that are not down and held in nothing.
    /// </summary>
    static int SlavesUp(World world, Squad squad)
    {
        var table = world.Characters;
        return CaptiveSystem.SlavesOf(world, squad).Count(s => table.Cold(s) is { } c && !CharacterFacts.Down(c) && c.InSomething == HeldState.None);
    }

    /// <summary>
    /// AI slot 66's gate (<c>FUN_140597c70</c>, <b>Verified</b>): the town the character stands in (its status town) is a prison or a slave camp.
    /// </summary>
    bool InPrisonOrCamp(World world, int s, CharacterCold cold) =>
        StatusSite(world, s, cold) is >= 0 and var site
        && data.Sites[site].Town.Type is TownType.Prison or TownType.SlaveCamp;

    /// <summary>
    /// The placed town the character stands in (its status town, <see cref="AiSystem.StatusTownAt"/>); -1 when none or not a placed town.
    /// </summary>
    int StatusSite(World world, int s, CharacterCold cold) =>
        AiSystem.StatusTownNow(data, world, s, cold).Site;

    /// <summary>
    /// The chooser's desire of <see cref="DutyAsk.Row"/>: the goal's own from its pick (its finder's factor is the chooser's), with the gates on the
    /// asker's own state read live; the rows on the way their own.
    /// </summary>
    float Desire(World world, in DutyAsk ask)
    {
        if (world.Characters.Cold(ask.Slot) is not { } cold) return 0;
        if (ask.Row != ask.Type) return RowDesire(world, ask, cold);

        return ask.Type switch
        {
            TaskType.PlayBecauseIHaveALimbInMouth => CaptiveSystem.PlayDesire(world, cold),
            TaskType.ChaseAllyDogsWithMouthLimbs => PickOf(ask) is null ? 0 : CaptiveSystem.ChaseDesire(world, cold),
            TaskType.EatFoodOnGround => PickOf(ask) is null ? 0 : Items.FeedSystem.EatDesire(world, ask.Slot, cold),
            TaskType.NewSlaveProcessing or TaskType.SlaveWatching or TaskType.CaptureNewSlaves => PickOf(ask) is null ? 0 : WatchDesire(ask, cold),
            TaskType.CarryWoundedSlaves => PickOf(ask) is null ? 0 : RescueDesire(cold),
            _ => PickOf(ask)?.Desire ?? 0,
        };
    }

    /// <summary>
    /// AI slot 61 (<c>FUN_140597b20</c>, <b>Verified</b>) of 167, 183 and 260: with a target kept (the goal holds the asker on its job) slot 59's, 0
    /// while carrying; with none, 1 while the character carries nothing and its posture is 0, else 0.
    /// </summary>
    float WatchDesire(in DutyAsk ask, CharacterCold cold)
    {
        if (!cold.Carrying.IsNone) return 0;
        return captives.JobOf(ask.Id, ask.Type) is not null || CharacterFacts.PostureZero(cold) ? 1 : 0;
    }

    /// <summary>
    /// 168's desire, the rescue one (<c>FUN_140599480</c>, <b>Verified</b>): 0 on the raw Hold bit (also while sneaking) or while carrying, else 1.
    /// </summary>
    static float RescueDesire(CharacterCold cold) => (cold.Orders & CharacterOrders.Hold) != 0 || !cold.Carrying.IsNone ? 0 : 1;

    /// <summary>
    /// The desire of a row on the way (<b>Verified</b>, the registration's stubs): 3 (AI slot 72) 0 while down; 170 the lift's (AI slot 59,
    /// <see cref="OrderDesire.LiftDesire"/>); 25 First aid the patient's need (<c>FUN_14099e0a0</c>,
    /// <see cref="FirstAid.FirstAidSystem.TreatOrderDesire"/>); 40 Following's (AI slot 15, <see cref="AiSystem.FollowDesire"/>); the rest slot 19's
    /// 1.0.
    /// </summary>
    static float RowDesire(World world, in DutyAsk ask, CharacterCold cold)
    {
        var target = ask.Target.Character ?? CharacterId.None;
        return ask.Row switch
        {
            TaskType.Pickup => CharacterFacts.Down(cold) ? 0 : 1,
            TaskType.LiftObjectButHealFirst => OrderDesire.LiftDesire(world, ask.Slot, cold, target),
            TaskType.FirstAidOrder => world.SystemOf<FirstAid.FirstAidSystem>()?.TreatOrderDesire(world, ask.Slot, target, robot: false) ?? 0,
            TaskType.GetNearTo => world.SystemOf<AiSystem>()?.FollowDesireOf(world, TaskType.GetNearTo, target) ?? 1,
            _ => 1,
        };
    }

    #endregion

    #region Finders

    /// <summary>
    /// The loose severed limbs 277's finder tests (<see cref="CaptiveSystem.LimbFor"/>), kept while the ground items do not change: every animal
    /// on its turn asks, and the limbs are few among the items lying about.
    /// </summary>
    readonly Items.GroundItemView _limbs = new(Items.FeedSystem.FreeLimb);

    /// <summary>
    /// The loose food for 259, in registry order. Each eater still tests its own diet, place, access and ownership.
    /// </summary>
    readonly Items.GroundItemView _food = new(static g => g.Slot is null && Items.FeedSystem.IsFood(g.Item));

    /// <summary>
    /// Farms with food and no eater, in machine order within each player town.
    /// </summary>
    readonly Dictionary<int, List<string>> _farms = [];

    /// <summary>
    /// Whether this pass has collected the farms. Neither stock nor jobs change while the finders look.
    /// </summary>
    bool _farmsReady;

    /// <summary>
    /// Whether a pass of looks is in progress. A standalone <see cref="LookAt"/> uses live slots.
    /// </summary>
    bool _looking;

    /// <summary>
    /// Gathers loose bodies in slot order when the first eater asks.
    /// </summary>
    readonly SlotFinder _bodyFinder = new();

    /// <summary>
    /// Below this many loose bodies, search the short list directly.
    /// </summary>
    const int IndexBodiesFrom = 64;

    /// <summary>
    /// The loose bodies at their post-movement positions for this pass.
    /// </summary>
    readonly SpatialGrid _bodyGrid = new(AggroSystem.OutdoorSight);

    /// <summary>
    /// The bodies in cells intersecting one eater's sight, restored to slot order before scoring.
    /// </summary>
    readonly List<int> _nearBodies = [];

    /// <summary>
    /// Gathers awake animals carrying something in their mouths in slot order when the first chaser asks.
    /// </summary>
    readonly SlotFinder _mouthFinder = new();

    /// <summary>
    /// The loose bodies for rows 230 and 233. Nothing in the look changes what makes a body loose.
    /// </summary>
    IReadOnlyList<int>? _bodies;

    /// <summary>
    /// The animals for row 279. Their mouths and consciousness do not change during the look.
    /// </summary>
    IReadOnlyList<int>? _mouthfuls;

    /// <summary>
    /// The finder of <paramref name="type"/> for the member (serial; null: nothing found). 192 has none: its pick only names the shipping town.
    /// </summary>
    Found? FindFor(World world, int s, CharacterCold cold, Squad squad, Blackboard board, TaskType type, CampaignTown town) => type switch
    {
        TaskType.KillARandomCageOccupant or TaskType.EatARandomCageOccupantMeasuredRate or TaskType.EatARandomCageOccupant =>
            FateCage(world, s, cold, board, town),
        TaskType.EatARandomDeadBody or TaskType.EatARandomKoBody =>
            OfCharacter(world, captives.BodyToEat(world, s, cold, dead: type == TaskType.EatARandomDeadBody)),
        TaskType.FindCropsToEat => Farm(world, s, cold, board),
        TaskType.FogmanWorshipVictim => captives.WorshipTarget(world, s) is { } shrine ? OfCage(shrine) : null,
        TaskType.AnimalFetchALimb => CaptiveSystem.LimbFor(world, s, cold, _limbs) is { } limb ? OfItem(limb) : null,
        TaskType.EatFoodOnGround => Items.FeedSystem.GroundFood(world, data, s, cold, _food, _limbs) is { } food ? OfItem(food)
            : OfCharacter(world, Items.FeedSystem.FoodBody(world, s, cold)),
        TaskType.ChaseAllyDogsWithMouthLimbs => OfCharacter(world, captives.MouthfulAlly(world, s, cold, Mouthfuls(world))),
        TaskType.NewSlaveProcessing or TaskType.SlaveWatching => ToProcess(world, s, cold, board, type),
        TaskType.CaptureNewSlaves => OfCharacter(world, captives.NearestDown(world, s, cold, capture: true)),
        TaskType.CarryWoundedSlaves => captives.Kidnap is null ? null : OfCharacter(world, captives.NearestDown(world, s, cold, capture: false)),
        TaskType.GatherSlavesFromCages or TaskType.GatherSlavesFromCagesIfFemaleOrBeast or TaskType.GatherSlavesFromCagesIfItsAnExportTown =>
            ToGather(world, s, cold, type),
        TaskType.WorkTheSlaves => SlaveToShout(world, s, squad),
        TaskType.GoToSomewhereForDeliveringSlaves => board.MissionTown >= 0
            ? new Found(default, "", -1, CampaignTown.OfSite(board.MissionTown)) : null,
        TaskType.GiveAllMySlavesTo or TaskType.GiveAllMySlavesToIfItsAnImportTown =>
            captives.ReceiverHere(world, s, cold, out int here) is { } receiver ? Character(world, receiver, here) : null,
        TaskType.SlaveGetInMyMastersCage => captives.OwnCage(world, s, cold) is { } cage ? OfCage(cage) : null,
        TaskType.LiberateAllThePrisoners => captives.LiberateTarget(world, s, cold) is { } freed ? Occupant(freed) : null,
        _ => null,
    };

    /// <summary>
    /// The slots a meal search tests, null (every slot) outside a look. A very large sight multiplier makes a grid search costlier than the list.
    /// </summary>
    internal IReadOnlyList<int>? Bodies(World world, Vector3 at, float range)
    {
        if (!_looking) return null;

        if (_bodies is null)
        {
            _bodies = _bodyFinder.Find(world, new SlotGate(PostureBits.Incapacitated), CaptiveSystem.LooseBody);
            if (_bodies.Count >= IndexBodiesFrom) _bodyGrid.BuildCurrent(world.Characters, _bodies);
        }

        float radius = MathF.Abs(range);
        if (_bodies.Count < IndexBodiesFrom || !(radius < 8 * _bodyGrid.CellSize)) return _bodies;

        // Allow for rounding at a cell edge. BodyToEat checks the exact 3D distance and takes the higher slot on a tie.
        var nearby = _nearBodies;
        nearby.Clear();
        _bodyGrid.Query(at.X, at.Z, radius + 1, ref nearby, static (int slot, ref List<int> list) => list.Add(slot));
        nearby.Sort();

        return nearby;
    }

    /// <summary>
    /// The farms 232 can draw from in the player's town, collected on the first request of a pass or afresh for a standalone look.
    /// </summary>
    internal IReadOnlyList<string>? Farms(World world, int town)
    {
        if (_farmsReady) return _farms.GetValueOrDefault(town);

        foreach (var list in _farms.Values) list.Clear();
        foreach (var machine in world.Machines.Steppable)
        {
            if (machine.Farm is not { } farm || !Production.ProductionSystem.HasFood(farm)) continue;
            if (world.Buildings.Find(machine.Site) is not { Complete: true, Town: > 0 } site) continue;
            if (captives.IsFarmEaten(machine.Site)) continue;

            if (!_farms.TryGetValue(site.Town, out var sites)) _farms.Add(site.Town, sites = []);
            sites.Add(machine.Site);
        }

        _farmsReady = _looking;
        return _farms.GetValueOrDefault(town);
    }

    /// <summary>
    /// The slots a dog's chase finder tests, null (every slot) outside a look.
    /// </summary>
    IReadOnlyList<int>? Mouthfuls(World world) =>
        _looking ? _mouthfuls ??= _mouthFinder.Find(world, ColdColumn.Mouth, CaptiveSystem.HasMouthful) : null;

    /// <summary>
    /// The finder of 135, 139 and 282 (<see cref="CaptiveSystem.FateTarget"/>, its memory written here): the cage's occupant, at the cage. A fresh
    /// choice has the occupant say event 10 MARKED_FOR_DEATH to the one who picked it (<c>FUN_1408d0d90</c>), as the finder runs.
    /// </summary>
    Found? FateCage(World world, int s, CharacterCold cold, Blackboard board, CampaignTown town)
    {
        if (captives.FateTarget(world, s, cold, board.OwnHome?.Key, out bool fresh) is not { } cage) return null;

        var picker = world.Characters.IdOf(s);
        if (fresh) world.Defer(new Dialogue.DialogueEvent(cage.Occupant, picker, CaptiveSystem.MarkedForDeath) { Tick = world.Tick + 1 });
        return new Found(PlanTarget.OfCharacter(cage.Occupant, cage.Position), cage.Id, -1, town);
    }

    /// <summary>
    /// 232's farm (<see cref="CaptiveSystem.CropsToEat"/>), its place the farm building's.
    /// </summary>
    Found? Farm(World world, int s, CharacterCold cold, Blackboard board) =>
        captives.CropsToEat(world, s, cold, board) is { } farm && world.Buildings.Find(farm) is { } site
            ? new Found(PlanTarget.OfPlace(site.Position), farm, -1, CampaignTown.None)
            : null;

    /// <summary>
    /// 183's and 260's captive (<c>FUN_1408cd630</c>, <c>FUN_1408cc110</c>): 183 a loose slave in sight first, else a caged one of the squad's town.
    /// </summary>
    Found? ToProcess(World world, int s, CharacterCold cold, Blackboard board, TaskType type)
    {
        if (type == TaskType.SlaveWatching && captives.FreeSlaveToProcess(world, s, cold) is >= 0 and var loose) return OfCharacter(world, loose);
        if (board.Town < 0) return null;

        return captives.ProcessTarget(world, s, cold, board.Town, watching: type == TaskType.SlaveWatching) is { } cage ? Occupant(cage) : null;
    }

    /// <summary>
    /// The gatherers' captive (<see cref="CaptiveSystem.GatherTarget"/>) in the town the gatherer stands in: 217 any cage of it, 173 and 245 its
    /// faction's within one zone cell.
    /// </summary>
    Found? ToGather(World world, int s, CharacterCold cold, TaskType type)
    {
        var at = world.Characters.Next[s].Position;
        int site = StatusSite(world, s, cold);
        bool export = type == TaskType.GatherSlavesFromCagesIfItsAnExportTown;
        if (export && site < 0) return null;

        var cages = export ? captives.CagesOf(world, site) : captives.NearbyCages(world, site, at, cold.Faction);
        return captives.GatherTarget(world, s, cold, cages, type) is { } cage ? Occupant(cage) : null;
    }

    /// <summary>
    /// 188's slave (<c>FUN_1408cd940</c>): a random live slave of the platoon's list, uncarried, held in nothing and no other job's (the squad's
    /// claims, <c>FUN_1402690e0</c>; no give-up list, <b>Verified</b>).
    /// </summary>
    Found? SlaveToShout(World world, int s, Squad squad)
    {
        var table = world.Characters;
        var slaves = new List<int>();
        foreach (int slave in CaptiveSystem.SlavesOf(world, squad))
        {
            if (table.Cold(slave) is { CarriedBy.IsNone: true, InSomething: HeldState.None } && !captives.Busy(table.IdOf(slave)))
                slaves.Add(slave);
        }

        if (slaves.Count == 0) return null;
        ulong roll = Rng.Hash(world.Seed, Rng.Key(table.IdOf(s)), RngPurpose.Slow, CaptiveSystem.ShoutSalt + (ulong)world.Tick);
        return OfCharacter(world, slaves[Rng.Int(roll, slaves.Count)]);
    }

    /// <summary>
    /// The character at <paramref name="slot"/> where it stands (-1: none).
    /// </summary>
    static Found? OfCharacter(World world, int slot) =>
        slot < 0 ? null
            : new Found(PlanTarget.OfCharacter(world.Characters.IdOf(slot), world.Characters.Next[slot].Position), "", -1, CampaignTown.None);

    /// <summary>
    /// <paramref name="who"/> where it stands, in the town <paramref name="site"/>.
    /// </summary>
    static Found? Character(World world, CharacterId who, int site) =>
        world.Characters.TryResolveNext(who, out int at)
            ? new Found(PlanTarget.OfCharacter(who, world.Characters.Next[at].Position), "", -1, CampaignTown.OfSite(site)) : null;

    /// <summary>
    /// A cage's occupant, at the cage.
    /// </summary>
    static Found Occupant(Fixture cage) =>
        new(PlanTarget.OfCharacter(cage.Occupant, cage.Position), cage.Id, -1, CampaignTown.OfSite(cage.Site));

    /// <summary>
    /// A ground item where it lies.
    /// </summary>
    static Found OfItem(Items.GroundItem item) => new(PlanTarget.OfPlace(item.Position), "", item.Id, CampaignTown.None);

    /// <summary>
    /// A cage itself.
    /// </summary>
    static Found OfCage(Fixture cage) =>
        new(PlanTarget.OfFixture(cage.Id, cage.Position), cage.Id, -1, CampaignTown.OfSite(cage.Site));

    /// <summary>
    /// The target the finder gives the asker: its job's while the goal holds it (the original keeps the current goal's finder hand), else its pick;
    /// factor 1.0 with one (<c>DAT_14167c308</c>), else 0.
    /// </summary>
    float Find(in DutyAsk ask, out PlanTarget target)
    {
        target = captives.JobOf(ask.Id, ask.Type) is { } job ? job.Target : PickOf(ask)?.Found.Target ?? default;
        return target.IsNone ? 0 : 1;
    }

    #endregion

    #region States

    /// <summary>
    /// The states of the goals' rows (parallel: <c>Previous</c> places, cold state and fixtures only serial steps write): the asker's own whatever
    /// the target (149 for 277's limb, 79 for 172's cage, 155 for 194 / 218's receiver), then a finder's target's (<see cref="PlanTarget.Found"/>: a
    /// character, a cage, a farm or a limb); null for the rest.
    /// </summary>
    bool? State(World world, in DutyAsk ask, StateType state)
    {
        if (OwnState(world, ask, state) is { } own) return own;

        var target = ask.Target;
        if (target.Kind != PlanTarget.Found) return null;
        if (target.Character is { } who) return CharacterState(world, ask, who, state);
        if (target.Fixture is { } id) return CageState(world, ask, id, state);

        return ask.Type == TaskType.FindCropsToEat ? FarmState(world, ask, state) : LimbState(world, ask, state);
    }

    /// <summary>
    /// The asker's own states the rows list: 149 gotAFoodItem (<c>FUN_140597e20</c>: a mouthful, or live edible food among its items or in its
    /// worn bag; <see cref="Items.FeedSystem.HoldsFood"/>), 79 I_AM_IMPRISONED (held in a cage), 155 iHaveSomeSlaves (<c>FUN_14059a0e0</c>: the
    /// platoon's slave list is not empty; asked only by 194 / 218, whose look's desire is 0.25 x that list),
    /// 144 "am hungry" always true and 135, 146 always false (<b>Verified</b>, docs/game/ai-tasks.md).
    /// </summary>
    bool? OwnState(World world, in DutyAsk ask, StateType state)
    {
        var cold = world.Characters.Cold(ask.Slot);
        return state switch
        {
            StateType.GotAFoodItem => cold is not null && Items.FeedSystem.HoldsFood(cold),
            StateType.AmImprisoned => cold is { InSomething: HeldState.Imprisoned },
            StateType.IHaveSomeSlaves => PickOf(ask) is { Desire: > 0 },
            StateType.AmHungry => true,
            StateType.TargetIsEaten or StateType.TargetWorshiped => false,
            _ => null,
        };
    }

    /// <summary>
    /// The states of a character target (<b>Verified</b> evaluators, each id's registry thunk followed in the 1.0.68 exe): 1 / 46 at it (its cage's
    /// reach when caged), 7 <see cref="CharacterFacts.TargetDown"/>, 22 needsFirstAid, 28 within 10, 73 false (no building), 78 caged, 98 not dead
    /// (<c>FUN_1405a1940</c>), 109 / 110 false until the job ends, 115 carried by the asker and needing no first aid (<c>FUN_14059ab30</c>), 116 its
    /// slave (<see cref="MySlave"/>), 118 unarmed, 120 looks like a slave to the asker (<c>FUN_1405a6f60</c>), 124 slave state other than 1
    /// (<c>FUN_1405a2080</c>), 125 conscious, 134 chained (<c>FUN_1405a1db0</c>, the chained flag <c>setChainedMode</c> sets:
    /// <see cref="LockSystem.Chained"/>, worn shackles locked or not), 142 dead, down or held in something (<c>FUN_1405a17a0</c>).
    /// </summary>
    bool? CharacterState(World world, in DutyAsk ask, CharacterId who, StateType state)
    {
        var table = world.Characters;
        var c = table.IsAlive(who) ? table.Cold(who.Slot) : null;
        var me = table.Cold(ask.Slot)!;
        return state switch
        {
            StateType.IsAtLocation or StateType.IsAtLocation46 => c is not null && AtCharacter(world, ask, who, c),
            StateType.IsTargetDown => CharacterFacts.TargetDown(c),
            StateType.NeedsFirstAid => c is not null && FirstAid.FirstAidSystem.NeedsFirstAid(world, c),
            StateType.IsNearTo => c is not null && Vector3.Distance(table.Previous[ask.Slot].Position, table.Previous[who.Slot].Position) <= 10,
            StateType.MachineHasFreeOperatorSlot or StateType.IsDialogDelivered or StateType.IsDialogDelivered110 => false,
            StateType.TargetIsImprisoned => c is { InSomething: HeldState.Imprisoned },
            StateType.MachineOccupantIsAlive => c is { Medical: not { Dead: true } },
            StateType.IsCarryingTargetHealthy => c is not null && me.Carrying == who && !FirstAid.FirstAidSystem.NeedsFirstAid(world, c),
            StateType.TargetIsMySlave => c is not null && MySlave(me, c),
            StateType.TargetIsUnarmed => c is not null && CharacterFacts.TargetUnarmed(c),
            StateType.TargetLooksLikeASlave => c is not null && captives.LooksLikeASlave(me, c),
            StateType.IsTargetEscapee => c is { SlaveState: not 1 },
            StateType.TargetIsConscious => c is not null && CharacterFacts.Conscious(c),
            StateType.IsChained => LockSystem.Chained(c),
            StateType.IsItemLootable when ask.Type == TaskType.EatFoodOnGround => c is not null && CarrySystem.CanBeLooted(c) && c.CarriedBy.IsNone,
            StateType.IsSubjectInInventory when ask.Type == TaskType.EatFoodOnGround => false,
            StateType.IsTargetRestrainedOrKo => c is not null && (c.Medical is { Dead: true } || CharacterFacts.Down(c) || c.InSomething != HeldState.None),
            _ => null,
        };
    }

    /// <summary>
    /// 116 TARGET_IS_MY_SLAVE (<c>FUN_1405a2170</c>, <b>Verified</b>): chained, and the asker is among its owners (Meitou: a slave of the asker's
    /// faction obeying its squad).
    /// </summary>
    static bool MySlave(CharacterCold me, CharacterCold c) =>
        LockSystem.Chained(c) && c.SlaveState == 1 && c.SlaveOwner == me.Faction && c.SlaveMaster == me.SquadId;

    /// <summary>
    /// Whether the asker is at its character target: its job is at work there, or it stands within the job's reach (the cage's use range +
    /// <see cref="CaptiveSettings.Reach"/> for a caged one; <see cref="CaptiveSettings.ShoutReach"/> for the talks; <see cref="CaptiveSettings.Reach"/>
    /// for the rest) on the last tick's places.
    /// </summary>
    bool AtCharacter(World world, in DutyAsk ask, CharacterId who, CharacterCold c)
    {
        if (captives.JobOf(ask.Id, ask.Type) is { Phase: CaptivePhase.Work }) return true;

        var table = world.Characters;
        var me = table.Previous[ask.Slot].Position;
        var settings = captives.Settings;
        if (c is { IsImprisoned: true, InWhat: { } cageId } && world.Fixtures.Find(cageId) is { } cage)
            return Near(me, cage.Position, cage.UseRange + settings.Reach);

        bool talks = ask.Type is TaskType.WorkTheSlaves or TaskType.GiveAllMySlavesTo or TaskType.GiveAllMySlavesToIfItsAnImportTown;
        return Near(me, table.Previous[who.Slot].Position, talks ? settings.ShoutReach : settings.Reach);
    }

    /// <summary>
    /// The states of a cage target (237's shrine, 172's own cage): 1 / 46 within the worship reach (236) or the cage's use range +
    /// <see cref="CaptiveSettings.Reach"/> (107), 73 the cage free.
    /// </summary>
    bool? CageState(World world, in DutyAsk ask, string id, StateType state)
    {
        if (world.Fixtures.Find(id) is not { } cage) return null;

        float reach = ask.Type == TaskType.FogmanWorshipVictim ? CaptiveSystem.WorshipReach : cage.UseRange + captives.Settings.Reach;
        return state switch
        {
            StateType.IsAtLocation or StateType.IsAtLocation46 => Near(world.Characters.Previous[ask.Slot].Position, cage.Position, reach),
            StateType.MachineHasFreeOperatorSlot => FixtureRegistry.IsFree(world.Characters, cage),
            _ => null,
        };
    }

    /// <summary>
    /// The states of 232's farm: 143 farm has food (<c>FUN_1408ca350</c>: a farm grown past 0.4 and dead below 0.9,
    /// <see cref="Production.ProductionSystem.HasFood"/>), 144 always true, 1 at the farm (or its job eating there).
    /// </summary>
    bool? FarmState(World world, in DutyAsk ask, StateType state)
    {
        var job = captives.JobOf(ask.Id, ask.Type);
        string? farm = job?.Cage ?? (PickOf(ask) is { } pick && pick.Found.Target.Position == ask.Target.Position ? pick.Found.Place : null);
        return state switch
        {
            StateType.FarmHasFood => farm is not null && world.Machines.Find(farm) is { Farm: { } f } && Production.ProductionSystem.HasFood(f),
            StateType.AmHungry => true,
            StateType.IsAtLocation => job is { Phase: CaptivePhase.Work }
                || Near(world.Characters.Previous[ask.Slot].Position, ask.Target.Position, captives.Settings.Reach + CaptiveSystem.CropReach),
            _ => null,
        };
    }

    /// <summary>
    /// The states of row 3 for 277's limb or 259's food: 1 within the pick-up's reach, 15 still on the ground, 3 no longer on it.
    /// </summary>
    bool? LimbState(World world, in DutyAsk ask, StateType state)
    {
        int item = captives.JobOf(ask.Id, ask.Type)?.Item
            ?? (PickOf(ask) is { } pick && pick.Found.Target.Position == ask.Target.Position ? pick.Found.Item : -1);
        bool onGround = item >= 0 && world.GroundItems.Find(item) is not null;
        return state switch
        {
            StateType.IsAtLocation => Items.PickUps.InReach(world.Characters.Previous[ask.Slot].Position, ask.Target.Position),
            StateType.IsItemLootable => onGround,
            StateType.IsSubjectInInventory => !onGround,
            _ => null,
        };
    }

    /// <summary>
    /// Whether <paramref name="at"/> lies within <paramref name="reach"/> of <paramref name="spot"/> on the ground plane.
    /// </summary>
    static bool Near(Vector3 at, Vector3 spot, float reach) =>
        Vector2.DistanceSquared(new Vector2(at.X, at.Z), new Vector2(spot.X, spot.Z)) <= reach * reach;

    #endregion

    #region Starts

    /// <summary>
    /// The goal's start (serial): its job on the plan's target, refused when the target is gone, no longer fits or another member's job works it
    /// (the finders' <c>FUN_1402690e0</c>).
    /// </summary>
    bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan)
    {
        var target = ask.Target.IsNone ? PlanTargetOf(plan) : ask.Target;
        if (world.Characters.Cold(ask.Slot) is not { } cold || JobFor(world, ask, cold, target) is not { } job) return false;

        captives.Begin(world, job);
        return true;
    }

    /// <summary>
    /// The finder's target in the plan (the first step on one; none without).
    /// </summary>
    static PlanTarget PlanTargetOf(IReadOnlyList<PlanStep> plan)
    {
        foreach (var step in plan)
            if (step.Target.Kind == PlanTarget.Found) return step.Target;
        return default;
    }

    /// <summary>
    /// The job of the asker's goal on <paramref name="target"/>; null when it cannot start.
    /// </summary>
    CaptiveJob? JobFor(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target) => ask.Type switch
    {
        TaskType.KillARandomCageOccupant => FateJob(world, ask, cold, target, CaptiveJobKind.Kill),
        TaskType.EatARandomCageOccupant or TaskType.EatARandomCageOccupantMeasuredRate => FateJob(world, ask, cold, target, CaptiveJobKind.Eat),
        TaskType.EatARandomDeadBody or TaskType.EatARandomKoBody => LooseJob(world, ask, cold, target, CaptiveJobKind.EatBody),
        TaskType.FindCropsToEat => CropJob(world, ask, cold, target),
        TaskType.FogmanWorshipVictim => CageOnlyJob(world, ask, cold, target, CaptiveJobKind.Worship),
        TaskType.AnimalFetchALimb => FetchJob(world, ask, cold, target),
        TaskType.EatFoodOnGround => target.Character is null ? FetchJob(world, ask, cold, target) : LootFoodJob(world, ask, cold, target),
        TaskType.PlayBecauseIHaveALimbInMouth => cold.Mouth is null ? null
            : New(ask, cold, CaptiveJobKind.DogPlay, CharacterId.None, "", CampaignTown.None, target),
        TaskType.ChaseAllyDogsWithMouthLimbs => LooseJob(world, ask, cold, target, CaptiveJobKind.DogChase),
        TaskType.NewSlaveProcessing or TaskType.SlaveWatching => ProcessJob(world, ask, cold, target),
        TaskType.CaptureNewSlaves => LooseJob(world, ask, cold, target, CaptiveJobKind.Capture),
        TaskType.CarryWoundedSlaves => captives.Kidnap is null || !CarrySystem.CanCarry(world, cold, ask.Type) ? null
            : LooseJob(world, ask, cold, target, CaptiveJobKind.Carry),
        TaskType.GatherSlavesFromCages or TaskType.GatherSlavesFromCagesIfFemaleOrBeast =>
            CagedJob(world, ask, cold, target, CaptiveJobKind.Gather, claims: ask.Type == TaskType.GatherSlavesFromCagesIfFemaleOrBeast),
        TaskType.GatherSlavesFromCagesIfItsAnExportTown => ExportJob(world, ask, cold, target),
        TaskType.WorkTheSlaves => LooseJob(world, ask, cold, target, CaptiveJobKind.Shout),
        TaskType.GoToSomewhereForDeliveringSlaves => PickOf(ask) is { Found.Town.Site: >= 0 } trip
            ? New(ask, cold, CaptiveJobKind.Deliver, CharacterId.None, "", trip.Found.Town, target) : null,
        TaskType.GiveAllMySlavesTo or TaskType.GiveAllMySlavesToIfItsAnImportTown => SellJob(world, ask, cold, target),
        TaskType.SlaveGetInMyMastersCage => CageOnlyJob(world, ask, cold, target, CaptiveJobKind.CageSelf),
        TaskType.LiberateAllThePrisoners => LiberateJob(world, ask, cold, target),
        _ => null,
    };

    /// <summary>
    /// A new job of the asker's goal.
    /// </summary>
    static CaptiveJob New(in DutyAsk ask, CharacterCold cold, CaptiveJobKind kind, CharacterId captive, string cage, CampaignTown town,
        in PlanTarget target,
        int item = -1) =>
        new()
        {
            Kind = kind, Worker = ask.Id, Captive = captive, Cage = cage, Faction = cold.Faction, Town = town, Goal = ask.Type, Target = target,
            Item = item,
        };

    /// <summary>
    /// A kill or a meal on a caged captive: the kill draws its weapon or a person's fists (refused when row 6 cannot run: row 134 needs state 5),
    /// the eater sheathes (220's !hasWeaponEquipped). The town is the one its desire read (the kill timer the captive's death resets).
    /// </summary>
    CaptiveJob? FateJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target, CaptiveJobKind kind)
    {
        if (CagedJob(world, ask, cold, target, kind, claims: true) is not { } job) return null;
        if (kind == CaptiveJobKind.Kill && !captives.DrawWeapon(cold)) return null;
        if (kind == CaptiveJobKind.Eat) cold.DrawnWeapon = WeaponKinds.None;

        return New(ask, cold, kind, job.Captive, job.Cage, PickOf(ask)?.Found.Town ?? CampaignTown.None, target);
    }

    /// <summary>
    /// A job on a live caged captive: the cage it is in still holds it, and (with <paramref name="claims"/>) no other job works the cage or the
    /// captive.
    /// </summary>
    CaptiveJob? CagedJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target, CaptiveJobKind kind, bool claims)
    {
        var table = world.Characters;
        if (target.Character is not { } captive || !table.TryResolveNext(captive, out int c) || table.Cold(c) is not { InWhat: { } cageId } cc
            || !cc.IsImprisoned || world.Fixtures.Find(cageId) is not { } cage || CaptiveSystem.OccupantSlot(world, cage) != c)
            return null;

        if (claims && (captives.Taken(cage.Id) || captives.Busy(captive))) return null;
        return New(ask, cold, kind, captive, cage.Id, CampaignTown.OfSite(cage.Site), target);
    }

    /// <summary>
    /// 217's job on a caged captive that passes its finder's squad claims at the start (<see cref="CaptiveSystem.ExportClaimed"/>): a squad mate's
    /// job started since the pick was looked at keeps the cage to itself, so the gatherers of one squad do not race for the same cage.
    /// </summary>
    CaptiveJob? ExportJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target)
    {
        if (CagedJob(world, ask, cold, target, CaptiveJobKind.Gather, claims: false) is not { } job) return null;
        if (world.Fixtures.Find(job.Cage) is not { } cage) return null;

        return CaptiveSystem.ExportClaimed(SquadGoals.Of(world), ask.Id, cold, cage, job.Captive) ? null : job;
    }

    /// <summary>
    /// 276's job on a caged captive no squad mate of the liberator works (its finder's claim, <c>FUN_1402690e0</c> on the squad's own blackboard:
    /// liberators of other squads and other goals' jobs on the captive do not count).
    /// </summary>
    CaptiveJob? LiberateJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target)
    {
        if (CagedJob(world, ask, cold, target, CaptiveJobKind.Liberate, claims: false) is not { } job) return null;
        return captives.LiberateClaimed(world, ask.Id, cold, job.Captive) ? null : job;
    }

    /// <summary>
    /// A job on a character out of any cage (a body to eat, a mouthful ally, a downed one, a slave to shout at): alive in the table, uncarried, held
    /// in nothing, and no other job's.
    /// </summary>
    CaptiveJob? LooseJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target, CaptiveJobKind kind)
    {
        var table = world.Characters;
        if (target.Character is not { } who || !table.TryResolveNext(who, out int c) || table.Cold(c) is not { } cc || !cc.CarriedBy.IsNone
            || cc.InSomething != HeldState.None || captives.Busy(who))
            return null;

        return New(ask, cold, kind, who, "", CampaignTown.None, target);
    }

    /// <summary>
    /// A processing job: a caged captive's (<see cref="CagedJob"/>), else a loose slave's.
    /// </summary>
    CaptiveJob? ProcessJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target)
    {
        if (target.Character is { } who && world.Characters.TryResolveNext(who, out int c) && world.Characters.Cold(c) is { IsImprisoned: true })
            return CagedJob(world, ask, cold, target, CaptiveJobKind.Process, claims: true);

        return LooseJob(world, ask, cold, target, CaptiveJobKind.Process) is { } loose ? New(ask, cold, loose.Kind, loose.Captive, "",
            CampaignTown.OfSite(world.SystemOf<AiSystem>() is not null ? ask.Squad.Ai?.Town ?? -1 : -1), target) : null;
    }

    /// <summary>
    /// A job at a cage itself (237's shrine, 172's own cage): the shrine still holds someone; the own cage is still free and passes its finder's
    /// squad claim (<see cref="CaptiveSystem.SquadClaimed"/>: another squad's slave may head for it too, the first in takes it).
    /// </summary>
    CaptiveJob? CageOnlyJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target, CaptiveJobKind kind)
    {
        if (target.Fixture is not { } id || world.Fixtures.Find(id) is not { } cage) return null;
        if (kind == CaptiveJobKind.Worship)
            return CaptiveSystem.OccupantSlot(world, cage) < 0 ? null
                : New(ask, cold, kind, cage.Occupant, cage.Id, CampaignTown.OfSite(cage.Site), target);

        if (!FixtureRegistry.IsFree(world.Characters, cage) || cold.InSomething != HeldState.None) return null;
        if (CaptiveSystem.SquadClaimed(world, SquadGoals.Of(world), ask.Id, cold, cage)) return null;
        return New(ask, cold, kind, ask.Id, cage.Id, CampaignTown.OfSite(cage.Site), target);
    }

    /// <summary>
    /// 232's job on the pick's farm while it still has food and no other eater is on it.
    /// </summary>
    CaptiveJob? CropJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target)
    {
        if (PickOf(ask) is not { } pick || pick.Found.Target.Position != target.Position || pick.Found.Place is not { Length: > 0 } farm) return null;
        if (world.Machines.Find(farm) is not { Farm: { } f } || !Production.ProductionSystem.HasFood(f) || captives.Taken(farm)) return null;

        return New(ask, cold, CaptiveJobKind.EatCrops, CharacterId.None, farm, CampaignTown.None, target);
    }

    /// <summary>
    /// 277's and 259's job: the pick-up (row 3, <see cref="Items.PickUps"/>) of the pick's limb or food, a walk to it or the take where the animal
    /// stands within reach, 259's food marked fetched to eat (<see cref="CharacterCold.FetchingFood"/>); null when the item is gone, another character
    /// fetches it or the row is not the animal's.
    /// </summary>
    CaptiveJob? FetchJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target)
    {
        var table = world.Characters;
        if (PickOf(ask) is not { } pick || pick.Found.Target.Position != target.Position || pick.Found.Item is not (>= 0 and var item)) return null;
        if (world.GroundItems.Find(item) is null || CarrySystem.Claimed(table).Contains(item)) return null;

        var task = Items.PickUps.InReach(table.Next[ask.Slot].Position, target.Position) ? CharacterTask.Idle : CharacterTask.GoTo;
        var request = new TaskRequest(task, TaskType.Pickup, TaskSource.Goal) { Point = target.Position, Detail = item };
        if (TaskStart.Start(world, ask.Slot, request) != StartResult.Started) return null;

        cold.FetchingFood = ask.Type == TaskType.EatFoodOnGround;

        return New(ask, cold, CaptiveJobKind.Fetch, CharacterId.None, "", CampaignTown.None, target, item);
    }

    /// <summary>
    /// 259's job on a body its finder's pass 2 found: row 3 on a character is <c>Task_Loot_AI</c>, so the body is looted
    /// (<see cref="CharacterTask.Loot"/> on row 259, the NPC loot's take: weapons it has room for, then food); null when the body is gone, no longer
    /// lootable, carried or another job works it, or the loot does not start.
    /// </summary>
    CaptiveJob? LootFoodJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target)
    {
        var table = world.Characters;
        if (target.Character is not { } body || !table.TryResolveNext(body, out int b) || table.Cold(b) is not { } victim
            || !CarrySystem.CanBeLooted(victim) || !victim.CarriedBy.IsNone || captives.Busy(body))
            return null;
        if (!CarrySystem.Start(world, ask.Slot, CharacterTask.Loot, TaskType.EatFoodOnGround, TaskSource.Goal, body, CharacterTask.Idle)) return null;

        return New(ask, cold, CaptiveJobKind.LootFood, body, "", CampaignTown.None, target);
    }

    /// <summary>
    /// 194 / 218's job on the receiver of the town the pick found it in, while the leader still has slaves.
    /// </summary>
    CaptiveJob? SellJob(World world, in DutyAsk ask, CharacterCold cold, in PlanTarget target)
    {
        if (target.Character is not { } receiver || !world.Characters.IsAlive(receiver)
            || PickOf(ask) is not { Found.Town.Site: >= 0 } pick) return null;
        if (!CaptiveSystem.SlavesOf(world, ask.Squad).Any()) return null;

        return New(ask, cold, CaptiveJobKind.Sell, receiver, "", pick.Found.Town, target);
    }

    #endregion

    #region Goals

    /// <summary>
    /// The worker is no longer held: its job goes.
    /// </summary>
    void Drop(World world, CharacterId id, TaskType type) => captives.Drop(world, id, type);

    /// <summary>
    /// One captive goal as the chooser weighs it (tier and weight from the package's or race's AI_TASK record; no commitment).
    /// </summary>
    sealed class Goal(CaptiveGoals goals, TaskType type) : IDutyGoal
    {
        /// <summary>
        /// The goal's or a plan row's desire (<see cref="CaptiveGoals.Desire"/>).
        /// </summary>
        public float Desire(World world, in DutyAsk ask) => goals.Desire(world, ask);

        /// <summary>
        /// The goal's finder (<see cref="CaptiveGoals.Find"/>).
        /// </summary>
        public float Find(World world, in DutyAsk ask, out PlanTarget target) => goals.Find(ask, out target);

        /// <summary>
        /// Its rows' states (<see cref="CaptiveGoals.State"/>).
        /// </summary>
        public bool? State(World world, in DutyAsk ask, StateType state) => goals.State(world, ask, state);

        /// <summary>
        /// Starts its job on the plan's target.
        /// </summary>
        public bool Start(World world, in DutyAsk ask, IReadOnlyList<PlanStep> plan) => goals.Start(world, ask, plan);

        /// <summary>
        /// The worker is no longer held: its job goes (<see cref="CaptiveSystem.Drop"/>).
        /// </summary>
        public void End(World world, int slot, CharacterId id, DutyEnd why) => goals.Drop(world, id, type);
    }

    #endregion
}
