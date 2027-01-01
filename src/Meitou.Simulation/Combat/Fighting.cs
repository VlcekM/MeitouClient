using System.Numerics;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Combat;

/// <summary>
/// Walks an attacker to its target through the path service (docs/simulation.md "Combat"). The combat system is run with <c>SelfApproach</c> off, so
/// a character with the <see cref="CharacterTask.Attack"/> task would stand still; this system, placed before the movement system, asks for a path to
/// the target, or to a point ahead of a fleeing target (a new one when the goal has moved more than <see cref="RepathDistance"/>, at most every
/// <see cref="RepathSeconds"/>) and drops the path once the target is in reach or a swing is on.
/// </summary>
public sealed class PursuitSystem(CombatSystem combat) : ITickSystem
{
    /// <summary>
    /// The goal moves this far before a new path is asked for.
    /// </summary>
    public const float RepathDistance = 12, RepathSeconds = 0.5f;

    /// <summary>
    /// The step of the ground walk to a point past a runner (<see cref="GroundAlong"/>, engine choice): a slope rises well under a standing step's
    /// 12 units over it.
    /// </summary>
    const float GroundStep = 4;

    /// <summary>
    /// How long a chase along a path lasts at least after a fighter met a blocked line (<b>Verified</b> literal 2.0, <c>FUN_14060c8b0</c>'s
    /// timer +0x14c).
    /// </summary>
    public const float PathChaseSeconds = 2;

    /// <summary>
    /// How long a target the fighter found no path to is left out of its target choice (<b>Verified</b> literal 20,
    /// <c>AITaskSytem::notifyPathImpossible</c>; read as seconds).
    /// </summary>
    public const float PathFailureSeconds = 20;

    /// <summary>
    /// Slots per job of the parallel schedule.
    /// </summary>
    const int SlotsPerJob = 32;

    /// <summary>
    /// The movement flags of a path held or asked for.
    /// </summary>
    const ushort PathFlags = (ushort)MoveFlags.AnyPath;

    #region Pursuit

    /// <summary>
    /// The pursuit's schedule (parallel by blocks of slots): each attacker writes only its own slot from its target's place and the last tick's
    /// fight states.
    /// </summary>
    public void Schedule(World world)
    {
        var table = world.Characters;
        int count = table.HighWater;
        world.ResidentLeash.Recall(world, combat);
        combat.IndexAttackers(world);   // for FightersAt: this schedule runs before combat's

        // Each attacker writes only its own slot and reads its target's place and the combat state of the last tick, so the slots run in parallel in
        // any order. A far character pursues at its step, the step covering the ticks since its last (the far cadence, World.Steps).
        world.ParallelFor((count + SlotsPerJob - 1) / SlotsPerJob, job =>
        {
            for (int i = job * SlotsPerJob, end = Math.Min(count, i + SlotsPerJob); i < end; i++)
                if (world.Steps(i)) Pursue(world, table, i, world.StepSeconds(i));
        });
    }

    /// <summary>
    /// One character's pursuit step: off the attack task (or bashing a door) its path chase ends; with a living target it chases it
    /// (<see cref="Chase"/>).
    /// </summary>
    void Pursue(World world, CharacterTable table, int i, float dt)
    {
        var next = table.Next;
        ref var n = ref next[i];
        var self = table.Cold(i);
        if (self is not null) self.FaceSlot = -1;

        // a basher walks to its door (Locks.LockSystem), one a mod steers where the mod has it (CharacterCold.PursuitPaused)
        if (!n.Alive || n.Task != (byte)CharacterTask.Attack || self?.Bashing is not null || self?.PursuitPaused == true)
        {
            // a path chase ends with the fight, and the movement leaves the fight's mode (CombatSystem.InFightMode)
            if (self?.Steer is { } over && (over.ChaseTarget >= 0 || over.Target >= 0)) (over.ChaseTarget, over.Target) = (-1, -1);
            return;
        }

        var st = combat.StateOf(new CharacterId(i, n.Generation));
        int t = st.TargetSlot;
        if (t < 0 || t >= table.HighWater || !next[t].Alive || next[t].Generation != st.TargetGeneration) return;
        if (BashesFirst(world, combat, self, in st, i, t))
        {
            DropChase(ref n, self!);
            return;
        }

        Chase(world, table, i, ref n, st, t, dt);
    }

    /// <summary>
    /// Whether an NPC's melee fight waits for the lock system's bash check instead of chasing (docs/game/locks.md "Gates"): its row 4 needs 90
    /// DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS, so with the route to the target locked the plan walks to the gate and bashes it (121, 123) before the
    /// melee task starts (<b>Verified</b>, TaskData rows 4, 122, 123), and no chase path through the gate fails and marks the target unreachable. When
    /// the check plans no bash the lock system gives the target up (<see cref="GiveUp"/>). The same goes for a target shut in a house
    /// (<see cref="Locks.LockSystem.ShutInHouse"/>): row 4 needs 59 DESTINATION_IS_ACCESSIBLE too, so the plan breaks the door first (85, 81) and a
    /// target behind it is never marked unreachable (<b>Verified</b>, TaskData; <c>FUN_140597030</c>, <c>FUN_14050d970</c>). The animals' row 227
    /// needs 59 as well, but 85 is not in their repertoire: here they break a locked door as a person does (<b>engine choice</b>, docs/game/locks.md
    /// "Animals") and give up a target behind a closed unlocked one.
    /// </summary>
    internal static bool BashesFirst(World world, CombatSystem combat, CharacterCold? self, in CombatSlot st, int s, int t) =>
        self is not null && combat.Locks is { } locks
        && (PlansThroughLocks(self, st) && locks.BlockedForFight(world, s, t, self)
            || PlansThroughDoors(self, st) && Locks.LockSystem.ShutInHouse(world, s, t));

    /// <summary>
    /// Whether the fighter's melee plan needs a house's door open before the fight (59 DESTINATION_IS_ACCESSIBLE): an NPC person's row 4 and an
    /// animal's row 227; a player's character (row 5) and a shooter have no such need.
    /// </summary>
    internal static bool PlansThroughDoors(CharacterCold cold, in CombatSlot st) => !cold.IsPlayer && !st.Ranged;

    /// <summary>
    /// Whether the fighter's melee plan reaches its target through a locked route only by bashing (<see cref="BashesFirst"/>): an NPC person's melee
    /// row 4 carries 90; a player's character (row 5) does not, and a ranged fight shoots. An animal's row 227 carries it too, but it chases on here.
    /// </summary>
    internal static bool PlansThroughLocks(CharacterCold cold, in CombatSlot st) => cold is { IsPlayer: false, Fighter.IsAnimal: false } && !st.Ranged;

    /// <summary>
    /// Fighter <paramref name="i"/> after its living target <paramref name="t"/>: runs or keeps to its footwork, faces the target, leads a fleeing
    /// one, is steered in its footwork, stands to fight in reach, mid-swing, staggered or holding, gives up a path that ends short, else asks a new
    /// path when the old one is stale.
    /// </summary>
    void Chase(World world, CharacterTable table, int i, ref CharacterHot n, in CombatSlot st, int t, float dt)
    {
        var next = table.Next;
        var d = next[t].Position - n.Position;
        var cold = table.Cold(i)!;
        var tc = table.Cold(t);

        // the longest gap a swing starts at (3D, CombatTuning.Gap); a path ending within it still brings it to a swing
        float endReach = combat.SwingReach(in st, cold);
        NotePathFailure(world, i, cold, new CharacterId(t, next[t].Generation), endReach);
        var tv = next[t].Velocity;
        bool fights = combat.TargetFights(t);
        bool fleeing = UpdateRunning(cold, tc, fights, d, tv, dt, world.Tick, IsWaitState(world, in st));
        n.TaskTime -= dt;

        // Its swings are measured to where a target not in a melee fight will be (CombatSystem.StartAttack's aim, AimLeadSeconds ahead), so standing
        // and the run past are too: stood within reach of the target itself, a runner's aim point would be out of reach and the chaser would stand
        // there idle while the runner got away.
        var aim = CombatTuning.Aim(next[t].Position, tv, fights);
        var da = aim - n.Position;
        float aimGap = MathF.Sqrt(da.X * da.X + da.Z * da.Z) - CombatTuning.Footprint(cold) - CombatTuning.Footprint(tc);

        // After a fleeing target it aims ahead of it, and runs past it while behind (Lead).
        var goal = new Vector2(next[t].Position.X, next[t].Position.Z);
        float lead = Lead(world, i, cold, fleeing);
        var level = next[t].Position + tv * MathF.Min(lead, CombatTuning.AimLeadSeconds) - n.Position;
        bool behind = lead > 0 && tv.X * level.X + tv.Z * level.Z > 0;

        // A crossbowman walks only while closing in (out of range or the line of fire blocked), and never on Hold, whoever picked the target
        // (FUN_140438c70 reads CharStats +0x12b before it takes state 1, Verified); aiming and reloading it stands.
        bool shooting = st.Ranged && (st.RangedState != (byte)RangedStates.Closing || Orders.Has(cold, CharacterOrders.Hold));

        // In its footwork, or leading a fleeing target, with a clear line to the target, the fight steering moves it (docs/game/combat.md "Fight
        // steering"): its state sets the band, no paths.
        if (Steer(world, i, ref n, cold, st, t, lead)) return;

        // In its footwork it faces its target whichever way its path takes it, and side-steps (docs/animation.md "Side steps"; MovementSystem); a
        // path chase (states 10/11) runs in plain movement mode facing its path.
        if (!cold.CombatRunning && !CombatSystem.PathChasing(cold, t)) cold.FaceSlot = t;

        float stand = CombatTuning.StandGap(st.Reach, cold.Fighter?.WeaponLength ?? 0, cold.CombatRunning);
        bool inReach = !st.Ranged && !behind && aimGap <= stand && CombatTuning.Gap(n.Position, aim, cold, tc) <= endReach
            && !CombatSystem.OtherFloor(world, i, n.Position, t, next[t].Position) // a target on the floor below is walked to by the stairs (#292)
            && !CombatSystem.PathChasing(cold, t); // one behind bars or a wall is walked round to (#439)
        if (st.Down || st.AttackTech >= 0 || st.ReactTech >= 0 || world.Tick < st.StunUntil || shooting || inReach)
        {
            // In reach, mid-swing, defending, or staggered (the hit reaction carries it): stand and fight.
            if ((n.Flags & PathFlags) != 0) DropPath(ref n, cold);

            return;
        }

        // A path that ends short of the target is no path to it (the walkability answers an unreachable goal with the way to the reachable point
        // nearest it, an engine choice): the way the original's chase reports it, the target goes into the path failures and the fighter stands to be
        // given another (FUN_14060d6a0 -> FUN_140796ed0, docs/game/combat.md "Target score").
        if (!behind && GaveUpShortPath(world, i, ref n, cold, new CharacterId(t, next[t].Generation), st.Ranged, endReach)) return;

        if ((n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0 || n.TaskTime > 0) return;

        // The point past the runner only now, at most once per RepathSeconds: the ground walk to it is a few dozen point queries per chaser.
        float height = next[t].Position.Y;
        if (behind) (goal, height) = PassPoint(world, i, cold, tc, next[t].Position, d, tv, lead);

        bool stale = (n.Flags & (ushort)MoveFlags.HasPath) == 0 || Vector2.DistanceSquared(goal, n.Goal) > RepathDistance * RepathDistance;
        if (!stale) return;

        AskPath(ref n, cold, goal, height);
    }

    /// <summary>
    /// Whether the chaser runs (<see cref="CharacterCold.CombatRunning"/>): at the target out of the combat stance from RunGap (WaitRunGap while in
    /// fight state 6, waiting), back to its footwork under FootworkGap, and after a target that keeps moving away (faster than FleeingSpeed, out of
    /// a fight) for FleeingSeconds at any gap (<c>FUN_1402af1e0</c>). One that runs at somebody in a fight of its own is not fleeing
    /// (<see cref="CombatSystem.InFightMode"/>): two that charged each other took each other for runners and circled without a blow (#4828). Returns
    /// whether the target counts as fleeing.
    /// </summary>
    static bool UpdateRunning(CharacterCold cold, CharacterCold? tc, bool targetFights, Vector3 d, Vector3 tv, float dt, long tick,
        bool waiting)
    {
        float gap = d.Length() - CombatSteering.Radius(cold) - CombatSteering.Radius(tc);
        bool movingFast = tv.X * tv.X + tv.Z * tv.Z > CombatTuning.FleeingSpeed * CombatTuning.FleeingSpeed;
        bool away = tc is not null && !targetFights && tick >= tc.StaggeredUntil && movingFast;
        cold.TargetFleeingTime = away ? cold.TargetFleeingTime + dt : 0;
        if (gap > CombatTuning.RunGap) cold.CombatRunning = !waiting || gap > CombatTuning.WaitRunGap;
        else if (gap < CombatTuning.FootworkGap) cold.CombatRunning = false;

        bool fleeing = cold.TargetFleeingTime >= CombatTuning.FleeingSeconds;
        if (fleeing) cold.CombatRunning = true;

        return fleeing;
    }

    /// <summary>
    /// Whether the fighter is in melee fight state 6 (waiting): not ranged, not attacking, defending, stumbling, approaching or holding a defence
    /// plan, and either not engaged or in its post-swing wait.
    /// </summary>
    static bool IsWaitState(World world, in CombatSlot st) =>
        !st.Ranged && st.ReactTech < 0 && st.AttackTech < 0 && world.Tick >= st.StunUntil && world.Tick >= st.AskTick && !st.Approaching
        && (!st.Engaged || InWait(world, in st));

    /// <summary>
    /// How far ahead of the target the chaser aims (seconds of the target's way, 0 unless it flees). After a fleeing target it aims ahead of it
    /// (<see cref="CombatTuning.LeadBase"/>), so a faster chaser runs past; the lead follows the target's velocity, so it swings round when the
    /// target turns. Engine rules: the lead and the run past hold only while the chaser is behind the nearer of the lead and aim points; once
    /// level with it it turns on the target and stops with the aim point within reach, so the runner comes into its swing. A path's goal is reached
    /// and stopped at, and a fighter's speed ramps up again slowly, so the goal is put RepathSeconds of the runner's way past the lead (the lead
    /// moves that far before the next path). Bodies are solid here (the original's chaser runs through its runner), so the goal is also put
    /// PassWidth beside the runner's track, on the chaser's side (by slot when dead behind), for the chaser to pass the runner rather than push it
    /// along (<see cref="PassPoint"/>).
    /// </summary>
    float Lead(World world, int i, CharacterCold cold, bool fleeing) =>
        fleeing && cold.Fighter is not null && cold.Stats is not null && cold.Medical is not null
            ? (1 - combat.AttackRate(world, i, cold)) * CombatTuning.LeadSlope + CombatTuning.LeadBase
            : 0;

    /// <summary>
    /// Whether the fighter's Hold order keeps it from going after target <paramref name="t"/>: the player's own attack target (orders 5 and 61) is
    /// walked to all the same (the movement update <c>FUN_14065ffa0</c> skips its Hold test when the band target is the fight's focused one, and the
    /// path chase asks for a fight without one, <c>FUN_14060c8b0</c>, <b>Verified</b>).
    /// </summary>
    static bool HoldsFrom(CharacterCold cold, in CombatSlot st, Span<CharacterHot> next, int t) =>
        Orders.Has(cold, CharacterOrders.Hold) && !(st.Picked && st.TaskSlot == t && st.TaskGeneration == next[t].Generation);

    /// <summary>
    /// Whether the path the chaser holds, its request answered, was asked for the target's present place and ends short of a swing
    /// (<see cref="Unreached"/>).
    /// </summary>
    bool PathEndsShort(World world, in CharacterHot n, CharacterCold cold, int t, bool ranged, float endReach) =>
        (n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) == 0 && (n.Flags & (ushort)MoveFlags.HasPath) != 0
        && cold.Path.Length > 0 && cold.PursuitGoal.X == n.Goal.X && cold.PursuitGoal.Z == n.Goal.Y
        && Unreached(world, combat.Locks, cold, t, n.Position, cold.Path[^1], cold.PursuitGoal, ranged, endReach);

    /// <summary>
    /// A path held that ends short of <paramref name="target"/> (<see cref="PathEndsShort"/>) is dropped and noted as a path failure, the next
    /// request <see cref="RepathSeconds"/> away. True when it was.
    /// </summary>
    bool GaveUpShortPath(World world, int i, ref CharacterHot n, CharacterCold cold, CharacterId target, bool ranged, float endReach)
    {
        if (!PathEndsShort(world, in n, cold, target.Slot, ranged, endReach)) return false;

        cold.PathFailed = true;
        NotePathFailure(world, i, cold, target, endReach);
        DropPath(ref n, cold);
        n.TaskTime = RepathSeconds;
        return true;
    }

    /// <summary>
    /// Drops the fighter's path: no path flags, the cursor back to the start, no request.
    /// </summary>
    static void DropPath(ref CharacterHot n, CharacterCold cold)
    {
        n.Flags = (ushort)(n.Flags & ~PathFlags);
        n.PathCursor = 0;
        cold.PathRequest = 0;
    }

    /// <summary>
    /// Ends the fighter's own way to its target, for one whose plan opens a door or gate first (<see cref="BashesFirst"/>): the path it still holds or
    /// has asked for, its path chase and its footwork's steering. A path failure not read yet is forgotten: it was the way's that is over, and
    /// <see cref="Chase"/> would give the target up for it once the door is open.
    /// </summary>
    internal static void DropChase(ref CharacterHot n, CharacterCold cold)
    {
        DropPath(ref n, cold);
        cold.PathFailed = false;
        if (cold.Steer is { } steer) (steer.ChaseTarget, steer.Target, steer.Active) = (-1, -1, false);
    }

    /// <summary>
    /// Asks a new path to <paramref name="goal"/> on the floor at <paramref name="targetHeight"/>; the next comes RepathSeconds later at
    /// the earliest.
    /// </summary>
    static void AskPath(ref CharacterHot n, CharacterCold cold, Vector2 goal, float targetHeight)
    {
        n.Goal = goal;

        // the floor the target stands on (a target upstairs is walked to up the stairs, not to the ground below it)
        (cold.GoalHeight, cold.GoalHeightAt) = (targetHeight, goal);
        cold.PursuitGoal = new Vector3(goal.X, targetHeight, goal.Y);
        n.Mode = SpeedMode.Free;
        n.Flags |= (ushort)MoveFlags.NeedPath;
        n.TaskTime = RepathSeconds;
    }

    /// <summary>
    /// The point past a runner that a chaser behind it aims at, with the height of the ground there: beside the runner's track on the chaser's
    /// side (by slot when dead behind), RepathSeconds of the runner's way past the lead. The runner's own place stays the goal when the ground
    /// from it to that point is broken (a wall, a cliff, off the navmesh): the chaser then goes for the target itself.
    /// </summary>
    static (Vector2 Goal, float Height) PassPoint(World world, int i, CharacterCold cold, CharacterCold? tc, Vector3 target, Vector3 d, Vector3 tv,
        float lead)
    {
        var heading = Vector2.Normalize(new Vector2(tv.X, tv.Z));
        var across = new Vector2(-heading.Y, heading.X);
        float side = across.X * -d.X + across.Y * -d.Z;
        float pass = CombatTuning.PassWidth * (CombatTuning.Footprint(cold) + CombatTuning.Footprint(tc));
        float offset = side > 0 || side == 0 && (i & 1) == 0 ? pass : -pass;

        return PointAhead(world.Walkability, target, new Vector2(tv.X, tv.Z) * (lead + RepathSeconds) + across * offset);
    }

    /// <summary>
    /// The point <paramref name="way"/> on from a moving <paramref name="target"/>, with the height of the ground there: a path asked to where the
    /// target stands runs out behind it before the next request (<see cref="RepathSeconds"/>). The target's own place when the ground on the way is
    /// broken.
    /// </summary>
    internal static (Vector2 Goal, float Height) PointAhead(IWalkability walk, Vector3 target, Vector2 way)
    {
        var goal = new Vector2(target.X, target.Z);
        var ahead = goal + way;

        return GroundAlong(walk, target, ahead) is { } height ? (ahead, height) : (goal, target.Y);
    }

    /// <summary>
    /// The ground's height at <paramref name="to"/>, walked to from <paramref name="from"/> in <see cref="GroundStep"/> steps, each step's height
    /// carried on to the next (a runner's way up or down a slope stays on the ground, where a test at the runner's own height finds the point
    /// ahead out of a standing step's reach and the chaser trailed it, #1394); null when a step finds no ground to stand on.
    /// </summary>
    static float? GroundAlong(IWalkability walk, Vector3 from, Vector2 to)
    {
        var leg = to - new Vector2(from.X, from.Z);
        float length = leg.Length();
        int steps = Math.Max(1, (int)MathF.Ceiling(length / GroundStep));
        float y = from.Y;
        for (int k = 1; k <= steps; k++)
        {
            var at = new Vector2(from.X, from.Z) + leg * ((float)k / steps);
            if (!walk.TryStand(at.X, at.Y, y, out y)) return null;
        }

        return y;
    }

    /// <summary>
    /// Hands fighter <paramref name="i"/> to the fight steering (<see cref="CombatSteering"/>) when it is in its footwork or leads a fleeing target
    /// by <paramref name="lead"/> seconds (<see cref="Lead"/>), melee and not down, and the line to its target is clear
    /// (<see cref="OnPathChase"/>): its paths are dropped and its fight state sets the band (<c>combatMovementOffensive</c>'s callers,
    /// docs/game/combat.md "Fight steering"). A stumble holds it still (engine choice: the hit reaction carries it). A holder on its
    /// feet whose target is more than <see cref="CombatSteering.HoldWalkIn"/> away, and any holder behind a blocked line, stands where it is
    /// (<see cref="Stand"/>). One on Block never walks to its target on a clear line (<see cref="SteerState.NoSeek"/>). False: it walks paths.
    /// </summary>
    bool Steer(World world, int i, ref CharacterHot n, CharacterCold cold, in CombatSlot st, int t, float lead)
    {
        var steer = cold.Steer ??= new SteerState();
        bool was = steer.Active;
        steer.Active = false;
        steer.Face = LookAt(world, in st, t, steer.Face);
        if (st.Ranged) steer.Target = -1;

        // A swing or dodge has no steering: the movement is animation driven (the attack start and every swing tick set the movement's lock,
        // FUN_14065e240; any active relocating layer, including dodges, sets it too, FUN_1405b5c30; and CombatClassAI::blockState FUN_14060a190
        // returns before combatMovementOffensive FUN_1402ae900 while dodging; CharMovement update FUN_14065ffa0 then moves it by the clip's root
        // motion only), so it stands in its place (CombatSystem.FaceTechnique turns it).
        if (st.Ranged || st.Down || st.AttackTech >= 0 || combat.IsDodge(st.ReactTech)) return false;

        int band = BandTarget(world, i, cold, in st, t);
        bool holds = HoldsFrom(cold, in st, world.Characters.Next, t);
        if (OnPathChase(world, i, steer, t, band, holds)) return holds && Stand(ref n, cold);   // on Hold no path chase (FUN_14060c8b0)

        // The steering's caller gives it no seek on Hold for a target out of its reach (FUN_14065ffa0, Verified): the enemy comes to it. One that
        // crawls or stays low is not asked for Hold there and goes on.
        if (holds && Bodies.CharacterFacts.PostureZero(cold)
            && Vector3.DistanceSquared(n.Position, world.Characters.Next[t].Position) > HoldWalkIn2)
            return Stand(ref n, cold);

        // On Block it gets no seek at any distance, whoever picked the target (the same caller, Verified): it stays and lets the enemy come.
        steer.NoSeek = Orders.Defending(cold);

        // A runner on a clear line runs its path to the target, unless it leads a fleeing one: that it steers at (CharMovement mode 1 in every
        // state but the path chase, FUN_1402af1e0 seeking the lead point).
        if (cold.CombatRunning && lead <= 0 && !steer.NoSeek) return false;

        SetBand(world, i, cold, steer, in st, t, band);
        steer.LeadSeconds = lead;
        if ((n.Flags & PathFlags) != 0) DropPath(ref n, cold);

        if (world.Tick < st.StunUntil) return true;

        if (!was) steer.Reset();
        steer.Active = true;
        return true;
    }

    /// <summary>
    /// The square of <see cref="CombatSteering.HoldWalkIn"/>.
    /// </summary>
    const float HoldWalkIn2 = CombatSteering.HoldWalkIn * CombatSteering.HoldWalkIn;

    /// <summary>
    /// The fighter waits where it stands for its target to come: its path is dropped and nothing steers it. True. Engine reading: the original's
    /// steering without a seek still takes half the crowd's push (<c>FUN_1402af1e0</c>), which its dead zone nearly always swallows.
    /// </summary>
    static bool Stand(ref CharacterHot n, CharacterCold cold)
    {
        if ((n.Flags & PathFlags) != 0) DropPath(ref n, cold);
        return true;
    }

    /// <summary>
    /// Whether the fighter is on a path chase after <paramref name="t"/> (<see cref="SteerState.ChaseTarget"/>, the original's states 10/11): the
    /// line to it (<see cref="CombatSystem.SteersAt"/>) is blocked, or a chase's timer still runs. The line is tested every tick on a chase
    /// (CombatClassAI update <c>FUN_14060d6a0</c>, in the chase states), else about every <see cref="RepathSeconds"/> as the fighter decides again,
    /// a runner too: a chaser never asks to join its target's fighters (the combat system's deciding step), so guards running in from outdoors or
    /// another floor do not fill the list while one beside the target waits (#776). A blocked line met at a new pick or in the footwork starts a
    /// chase of at least <see cref="PathChaseSeconds"/> (<c>FUN_14060c8b0</c>, timer +0x14c), one that
    /// <paramref name="holds"/> its place (<see cref="HoldsFrom"/>) not.
    /// </summary>
    bool OnPathChase(World world, int i, SteerState steer, int t, int band, bool holds)
    {
        bool chasing = steer.ChaseTarget == t;
        int gen = world.Characters.Previous[t].Generation;

        if (chasing || world.Tick >= steer.LineTick || steer.Target != band || steer.LineTarget != t || steer.LineGeneration != gen)
        {
            bool clear = combat.SteersAt(world, i, t);
            if (!clear && !chasing)
                steer.PathUntil = holds ? 0 : world.Tick + (long)MathF.Ceiling(PathChaseSeconds / world.TickSeconds);

            // the band tested for, so a runner, which sets no band, tests again only on its cadence
            steer.LineClear = clear;
            steer.LineTarget = t;
            steer.LineGeneration = gen;
            steer.LineTick = world.Tick + (long)MathF.Ceiling(RepathSeconds / world.TickSeconds);
            steer.Target = band;
        }

        if (!steer.LineClear)
        {
            steer.ChaseTarget = t;
            return true;
        }

        // The line is clear, but the chase runs until its timer is out.
        if (chasing && world.Tick < steer.PathUntil) return true;

        steer.ChaseTarget = -1;
        return false;
    }

    /// <summary>
    /// The steering band of the fighter's state round <paramref name="t"/>: plain block (CombatClassAI slot 12; dodges do not steer), told to
    /// defend with no blow to meet yet (<c>FUN_14060d0b0</c>), walking in to swing (<c>FUN_1402b4af0</c>, half the engaged band), engaged (attack
    /// start, state 5 with <c>+12</c> forward-blocker standoff and bodyguard protectee tether), else waiting (state 6).
    /// </summary>
    void SetBand(World world, int i, CharacterCold cold, SteerState steer, in CombatSlot st, int t, int band)
    {
        if (steer.Margin <= 0) steer.Begin(cold);   // a fight set up without its start (the fight task's Start)

        float r = CombatTuning.Footprint(cold);
        float m = CombatSteering.LaterMargin * CombatSteering.Radius(cold);
        bool waiting = InWait(world, in st);
        bool blocker = st.Engaged && !waiting && st.CircleState && !st.Picked && HasForwardBlocker(world, i, cold, t);
        float reach = CombatTuning.StandGap(st.Reach, cold.Fighter?.WeaponLength ?? 0, blocker);
        var held = WaitBand(world, t);
        bool tethered = !st.Picked && cold.Guarding && band != t && band != st.ReactedSlot;

        var (near, far, through, limit) = st.ReactTech >= 0
            ? (r + 7.5f, tethered ? 70f : r + 19, st.Picked, st.Picked ? 18f : 16f)
            : st.AttackTech < 0 && world.Tick < st.AskTick ? (r + 7.5f, r + 19, false, 200f)
            : st.Approaching ? (0.5f * m, 0.5f * (reach + m), true, 200f)
            : st.Engaged && !waiting
                ? (tethered ? reach + m : m, tethered ? 50f : reach + m, !st.CircleState, 200f)
            : (held.Near, held.Far, false, 200f);
        (steer.Min, steer.Max) = CombatSteering.BandWithin(near, far, steer.Margin);
        (steer.PowerThrough, steer.Limit, steer.Target) = (through, limit, band);
    }

    /// <summary>
    /// State of <see cref="HasForwardBlocker"/>'s grid scan.
    /// </summary>
    struct BlockerScan
    {
        /// <summary>
        /// The combat system, for the enemy test.
        /// </summary>
        public CombatSystem Combat;
        /// <summary>
        /// The world read from.
        /// </summary>
        public World World;
        /// <summary>
        /// The fighter's slot and its target's slot.
        /// </summary>
        public int Me, Target;
        /// <summary>
        /// The fighter's cold data and position.
        /// </summary>
        public CharacterCold Cold;
        /// <summary>
        /// The fighter's position and flat forward direction toward its target.
        /// </summary>
        public Vector3 At;
        /// <summary>
        /// Flat unit vector toward the target.
        /// </summary>
        public Vector2 Forward;
        /// <summary>
        /// The fighter's scaled radius.
        /// </summary>
        public float Radius;
        /// <summary>
        /// True once a non-enemy blocker is found within 20 units inside the 60-degree forward cone.
        /// </summary>
        public bool Found;
    }

    /// <summary>
    /// Whether a non-enemy stands within 20 units inside a 60-degree cone ahead of fighter <paramref name="i"/> toward <paramref name="t"/>
    /// (<c>0x1402b327e</c> -&gt; <c>0x1402aebf0</c>, <b>Verified</b>): triggers the <c>+12</c> standoff in <c>CircleStateAI</c>.
    /// </summary>
    bool HasForwardBlocker(World world, int i, CharacterCold cold, int t)
    {
        var prev = world.Characters.Previous;
        var me = prev[i].Position;
        var to = prev[t].Position - me;
        var flat = new Vector2(to.X, to.Z);
        float len = flat.Length();
        if (len < 1e-4f) return false;

        var scan = new BlockerScan
        {
            Combat = combat,
            World = world,
            Me = i,
            Target = t,
            Cold = cold,
            At = me,
            Forward = flat / len,
            Radius = CombatSteering.Radius(cold),
        };
        float search = 20 + scan.Radius + RangedTuning.MaxBodyRadius;
        world.Grid.QueryWithin(me.X, me.Z, search, ref scan, static (int c, ref BlockerScan q) =>
        {
            if (q.Found || c == q.Me || c == q.Target) return;

            var table = q.World.Characters;
            ref readonly var p = ref table.Previous[c];
            if (!p.Alive || MathF.Abs(p.Position.Y - q.At.Y) >= 20) return;
            if (table.Cold(c) is not { } oc || CombatSteering.OutOfFlock(p, oc)) return;
            if (q.Combat.IsEnemyOf(q.World, c, oc, q.Me, q.Cold.Faction)) return;

            var delta = new Vector2(p.Position.X - q.At.X, p.Position.Z - q.At.Z);
            float dist = delta.Length();
            if (dist < 1e-4f || dist - q.Radius - CombatSteering.Radius(oc) >= 20) return;
            if (Vector2.Dot(delta, q.Forward) >= 0.5f * dist) q.Found = true;
        });
        return scan.Found;
    }

    /// <summary>
    /// Whether it is in the wait after its own swing: state 6 too, whether or not it is engaged (<c>FUN_14060d6a0</c> forces it while +0x144 is set).
    /// </summary>
    static bool InWait(World world, in CombatSlot st) => st.AttackTech < 0 && st.ReactTech < 0 && world.Tick < st.PauseUntil;

    /// <summary>
    /// The waiting band's near and far ends round target <paramref name="t"/> by the fighters at it (<see cref="CombatSystem.FightersAt"/>,
    /// <see cref="CombatTuning.CircleNear"/>, <see cref="CombatTuning.CircleFar"/>).
    /// </summary>
    (float Near, float Far) WaitBand(World world, int t)
    {
        int around = combat.FightersAt(world, t);
        return (around * 0.25f + CombatTuning.CircleNear, 3 * around + CombatTuning.CircleFar);
    }

    /// <summary>
    /// The look-at it faces (<see cref="SteerState.Face"/>): its target while it swings (the attack start, <c>FUN_140666400</c>; the swing update
    /// <c>FUN_14060a590</c>), in its footwork (state 5, <c>FUN_1402b3180</c>) and while waiting (state 6, <c>WaitingStateAI::update</c>
    /// <c>FUN_1402b3800</c> calling <c>lookatTarget</c> <c>FUN_140666400</c>, which skips turning only while <c>+0x150</c> holds a rear block 7/8/9),
    /// the swing its defence follows (the defence update, not during a block of a rear direction), else the last one (stumble and state 3
    /// <c>startupState</c> <c>FUN_14060d0b0</c> write none).
    /// </summary>
    int LookAt(World world, in CombatSlot st, int t, int last)
    {
        bool waiting = InWait(world, in st);
        if (st.ReactTech >= 0)
            return combat.DefenceFaces(st.ReactTech) && (uint)st.ReactedSlot < (uint)world.Characters.Previous.Length ? st.ReactedSlot : last;

        if (world.Tick < st.StunUntil || st.AttackTech < 0 && world.Tick < st.AskTick) return last;
        if (st.Attacking || st.Engaged && !waiting) return t;

        return st.HeldBlockTech >= 0 && !combat.DefenceFaces(st.HeldBlockTech) ? last : t;
    }

    /// <summary>
    /// Whom the band is kept to (<c>FUN_14060a190</c>, <c>CircleStateAI::update</c>): a focused fighter (<see cref="CombatSlot.Picked"/>,
    /// CombatClassAI +0x2c8) anchors its blocking and circling band to its focused target even while temporarily turned onto another attacker; an
    /// unfocused bodyguard tethers to its protectee while blocking or in <see cref="CombatSlot.CircleState"/> (<c>0x1402b330f</c>,
    /// <c>0x14060a23b</c>, <b>Verified</b>); a defender otherwise keeps its band to the swing its defence follows, and every other state uses the
    /// fight target.
    /// </summary>
    static int BandTarget(World world, int i, CharacterCold cold, in CombatSlot st, int t)
    {
        var prev = world.Characters.Previous;
        if (st.Picked && !st.Approaching && (uint)st.TaskSlot < (uint)prev.Length
            && prev[st.TaskSlot].Alive && prev[st.TaskSlot].Generation == st.TaskGeneration)
        {
            return st.TaskSlot;
        }

        if (!st.Picked && cold.Guarding && (st.ReactTech >= 0 || st.Engaged && !InWait(world, in st) && st.CircleState)
            && world.Characters.TryResolveNext(cold.FollowOrder, out int p) && p != i && (uint)p < (uint)prev.Length && prev[p].Alive)
        {
            return p;
        }

        int followed = st.ReactedSlot;
        if (st.ReactTech < 0 || (uint)followed >= (uint)prev.Length || !prev[followed].Alive) return t;

        return followed;
    }

    /// <summary>
    /// Whether a path ending at <paramref name="end"/> leaves the fighter farther from <paramref name="goal"/> than a swing reaches
    /// (<paramref name="reach"/>, the 3D gap of <see cref="CombatTuning.Gap"/>, as the attack start measures it): the walkability answers an
    /// unreachable goal with the way to the reachable point nearest it, so such a path is no path to the target (engine reading).
    /// </summary>
    internal static bool EndsShort(Vector3 end, Vector3 goal, CharacterCold me, CharacterCold? target, float reach) =>
        CombatTuning.Gap(end, goal, me, target) > reach;

    /// <summary>
    /// Whether a path ending at <paramref name="end"/> leaves <paramref name="me"/> unable to strike target <paramref name="t"/> at
    /// <paramref name="goal"/>: either farther than <paramref name="reach"/> (<see cref="EndsShort"/>), or a melee path stopped short of a wall or
    /// unbreachable shut door/gate (<see cref="CombatSystem.ClearLine"/>, as <see cref="CombatSystem.SteersAt"/> tests it on arrival).
    /// </summary>
    static bool Unreached(World world, LockSystem? locks, CharacterCold me, int t, Vector3 from, Vector3 end, Vector3 goal, bool ranged,
        float reach)
    {
        var target = world.Characters.Cold(t);
        if (EndsShort(end, goal, me, target, reach)) return true;
        if (ranged) return false;

        // the target over a hole counts as near only where SteersAt lets the fighter leave the chase, or it would stand at the path's end for good
        int place = world.Sight.PlaceAtPoint(end);
        bool together = CombatSystem.InPlaceOf(world, t, place, world.Sight.PlaceAt(end));
        bool clear = together || CombatSystem.AcrossOpenDoor(world, place, t)
            ? CombatSystem.ClearLine(world, end, together, t, goal, CombatTuning.SwingDistance(reach, me, target))
            : world.Walkability.LineOfSight(end, goal);
        if (clear) return false;

        return !CanBreachBlock(world, locks, me, from, goal);
    }

    /// <summary>
    /// Whether <paramref name="me"/> can open or bash a shut door/gate between <paramref name="from"/> and <paramref name="goal"/> rather than
    /// giving up the target.
    /// </summary>
    static bool CanBreachBlock(World world, LockSystem? locks, CharacterCold me, Vector3 from, Vector3 goal)
    {
        if (locks is null || locks.NotBlocked(world, from, goal)) return false;
        if (!me.IsPlayer) return true;

        return me.Fighter?.IsAnimal != true && !locks.LockedBetween(world, from, goal);
    }

    #endregion

    #region Path failures

    /// <summary>
    /// Lapses the path failures and, after a path request that found no way, adds <paramref name="target"/> (<see cref="CharacterCold.Ignored"/>). A
    /// lapsed one is armed for another <see cref="PathFailureSeconds"/> while there is still no path to its target, else dropped
    /// (<c>AITaskSytem::update4Frame</c>, <b>Observed</b>; at most one dropped per call; <see cref="StillNoPath"/>).
    /// </summary>
    internal static void NotePathFailure(World world, int i, CharacterCold cold, CharacterId target, float endReach)
    {
        var failures = cold.Ignored;
        long armed = world.Tick + (long)MathF.Ceiling(PathFailureSeconds / world.TickSeconds);
        bool dropped = false;
        if (failures is not null)
        {
            for (int k = failures.Count - 1; k >= 0; k--)
            {
                if (failures[k].Key.Name is not null) continue; // a site or item, not a fight target
                if (cold.PathFailed && failures[k].Key.Id == target)
                {
                    failures.RemoveAt(k);
                    continue;
                }

                if (failures[k].Until > world.Tick || dropped) continue;

                if (StillNoPath(world, i, cold, failures[k].Key.Id, endReach)) failures[k] = (failures[k].Key, armed);
                else
                {
                    failures.RemoveAt(k);
                    dropped = true;
                }
            }
        }

        if (!cold.PathFailed) return;

        cold.PathFailed = false;
        (cold.Ignored ??= []).Add((IgnoreKey.Of(target), armed));
    }

    /// <summary>
    /// Whether a lapsed path failure on <paramref name="target"/> is armed again. With synchronous paths (headless runs, tests) the walkability is
    /// asked on the spot (<see cref="PathExists"/>); with path threads (the interactive game) it is dropped, as <see cref="GiveUp"/> drops them: a
    /// search inside the tick stalled it for hundreds of milliseconds, and a chase after the target again notes its failure from the threads' answer.
    /// </summary>
    static bool StillNoPath(World world, int i, CharacterCold cold, CharacterId target, float endReach) =>
        world.SystemOf<MovementSystem>()?.Paths.IsSynchronous != false && !PathExists(world, i, cold, target, endReach);

    /// <summary>
    /// Whether fighter <paramref name="i"/> has a path to <paramref name="target"/> (<c>Character::pathExists</c>): a gone target counts as one (the
    /// entry is dropped). Engine reading: asked of the walkability on the spot, with the fighter's footprint and water costs, as its own path
    /// requests are.
    /// </summary>
    static bool PathExists(World world, int i, CharacterCold cold, CharacterId target, float endReach)
    {
        var table = world.Characters;
        int t = target.Slot;
        var prev = table.Previous;
        if ((uint)t >= (uint)prev.Length || !prev[t].Alive || prev[t].Generation != target.Generation) return true;

        var next = table.Next;
        var water = WaterCost.Of(cold);
        var path = world.Walkability is IAgentWalkability agent
            ? agent.FindPath(next[i].Position, prev[t].Position, CombatSteering.Radius(cold), water, cold.RoadPreference)
            : world.Walkability.FindPath(next[i].Position, prev[t].Position);

        if (path.Points.Count == 0) return false;

        var cs = world.SystemOf<CombatSystem>();
        var locks = cs?.Locks ?? world.SystemOf<LockSystem>();
        bool ranged = cs?.StateOf(table.IdOf(i)).Ranged == true;

        return !Unreached(world, locks, cold, t, next[i].Position, path.Points[^1], prev[t].Position, ranged, endReach);
    }

    /// <summary>
    /// Puts <paramref name="target"/> on <paramref name="cold"/>'s path failures for <see cref="PathFailureSeconds"/> (<c>notifyPathImpossible</c>
    /// <c>FUN_140796ed0</c>, as a task walk that cannot get to its target reports it: the AI plan step <c>FUN_14050d970</c> and
    /// <c>AI::isWithinChoppingRange</c> <c>FUN_14059c6d0</c>, <b>Verified</b> callers). Lapsed entries are dropped, not tested again.
    /// </summary>
    internal static void GiveUp(World world, CharacterCold cold, CharacterId target)
    {
        var failures = cold.Ignored ??= [];
        failures.RemoveAll(f => f.Key == IgnoreKey.Of(target) || f.Until <= world.Tick);
        failures.Add((IgnoreKey.Of(target), world.Tick + (long)MathF.Ceiling(PathFailureSeconds / world.TickSeconds)));
    }

    /// <summary>
    /// Whether <paramref name="cold"/> found no path to <paramref name="target"/> within the last <see cref="PathFailureSeconds"/>.
    /// </summary>
    public static bool PathImpossible(CharacterCold cold, CharacterId target, long tick) => cold.IsIgnored(IgnoreKey.Of(target), tick);

    #endregion
}

/// <summary>
/// The answer to being attacked: at once when an attacker takes it as its target and that alerts it (<see cref="CombatSystem.Alerts"/>: not through a
/// wall or from another floor for the player's side, until a blow lands; the alert ends its sneaking, puts the attacker in its senses as a threat
/// (<see cref="AggroSystem.Force"/>) and, with the target's fight off, asks it to be decided again unless it gets up or is player-side and moving).
/// Everyone defends itself by its 32 Self preservation in the chooser (row 13 on its own attacker, <see cref="Ai.AiSystem.SelfDefencePick"/>),
/// which the alert asks to think at the next tick; a character without a mind waits for one (every character has goals in the original). Nobody
/// else joins here: squad mates and allies come by their own protect goals in the chooser (AiSystem.Fights.cs), which the alert asks to think
/// (<see cref="AskProtectors"/>), and followers and bodyguards by their follow rows' plans (<see cref="Ai.FollowDefence"/>: the alert reaches only
/// the attacked character, <c>FUN_140999f00</c>). A player character's help for others (squad mates, with <see cref="SquadAi.Help"/> allied
/// factions) is its chooser's 15 Protect allies, as an NPC's (AiSystem.Fights.cs), not this pass.
/// </summary>
public sealed class RetaliationSystem(CombatSystem combat) : ITickSystem
{
    /// <summary>
    /// A player's character defends itself only against an attacker within this (Self preservation's desire is 0 beyond squared 33000,
    /// docs/game/combat.md "Fight lifecycle and orders").
    /// </summary>
    public static readonly float SelfDefenceReach = MathF.Sqrt(33000);

    /// <summary>
    /// A threat this near is immediate (Character +0x2b0): it ends a Loot order.
    /// </summary>
    public const float ImmediateReach = 40;

    /// <summary>
    /// A mate is protected only against an attacker within this of it (<c>AI::findAttackerOf</c>, docs/game/combat.md "Fight lifecycle and orders").
    /// </summary>
    public const float ProtectReach = 150;

    /// <summary>
    /// Per attacker slot: the target (slot, generation) it last took, the tick it was taken, and whether that target has been alerted
    /// (<see cref="CombatSystem.Alerts"/>, or a shot for a shooter).
    /// </summary>
    int[] _alertSlot = [], _alertGeneration = [];
    /// <summary>
    /// Per attacker slot: the tick its target was taken.
    /// </summary>
    long[] _alertTick = [];
    /// <summary>
    /// Per attacker slot: whether its target has been alerted.
    /// </summary>
    bool[] _alerted = [];
    /// <summary>
    /// The attackers whose target this pass alerted, in slot order (scratch of <see cref="SlowWorld"/>).
    /// </summary>
    readonly List<int> _fresh = [];

    #region Alerts

    /// <summary>
    /// Slots that currently hold a non-negative <see cref="_alertSlot"/> entry, so <see cref="SlowWorld"/> clears ended alerts without sweeping
    /// every slot.
    /// </summary>
    readonly List<int> _activeAlerts = [];

    /// <summary>
    /// The squads asked since <see cref="_asked"/> was last cleared, each with the slot left out of its asking (<see cref="WholeSquad"/>: none is).
    /// </summary>
    readonly Dictionary<int, int> _asked = [];

    /// <summary>
    /// The value in <see cref="_asked"/> of a squad whose every member was asked.
    /// </summary>
    const int WholeSquad = -1;

    /// <summary>
    /// The answer to being attacked (<c>AI::underMeleeAttack</c>, <see cref="Alert"/>): each attack that alerts its target this pass, then the
    /// protectors those alerts ask to think (<see cref="AskProtectors"/>).
    /// </summary>
    public void SlowWorld(World world)
    {
        var table = world.Characters;
        if (_alertSlot.Length < table.HighWater) GrowAlertArrays(table.HighWater);

        // Clear tracked alert state for slots no longer attacking.
        var nextTask = table.NextTaskColumn;
        int write = 0;
        for (int k = 0; k < _activeAlerts.Count; k++)
        {
            int a = _activeAlerts[k];
            if (a < nextTask.Length && nextTask[a] == (byte)CharacterTask.Attack && TargetOf(table, a) is not null)
            {
                _activeAlerts[write++] = a;
                continue;
            }

            _alertSlot[a] = -1;
        }

        if (write < _activeAlerts.Count) _activeAlerts.RemoveRange(write, _activeAlerts.Count - write);

        _fresh.Clear();
        foreach (int a in table.TaskSlots(CharacterTask.Attack))
        {
            if (TargetOf(table, a) is not { } t)
            {
                _alertSlot[a] = -1;
                continue;
            }

            if (world.Players.Sparring.Opponent(a) == t) continue;

            bool wasTracked = _alertSlot[a] >= 0;
            Track(world, a, t);
            if (!wasTracked && _alertSlot[a] >= 0) _activeAlerts.Add(a);
            if (_alerted[a]) continue;

            var st = combat.StateOf(new CharacterId(a, table.Next[a].Generation));
            bool alerts = AlertsNow(world, a, t, st);
            // A melee target setter calls AI::underMeleeAttack once on target change (FUN_140665580 / FUN_140665650): a failed building/floor/LOS
            // test does not retry on later ticks. Shooters wait until a shot is fired.
            if (!st.Ranged) _alerted[a] = true;
            if (!alerts) continue;

            _alerted[a] = true;
            _fresh.Add(a);
            Alert(world, a, t, !st.Ranged);
        }

        _asked.Clear();
        foreach (int a in _fresh) AskProtectors(world, table, a, _alertSlot[a]);
    }

    /// <summary>
    /// The slot of the character <paramref name="a"/> attacks (its fight's target), null when it fights no one.
    /// </summary>
    int? TargetOf(CharacterTable table, int a)
    {
        var next = table.Next;
        if (!next[a].Alive || next[a].Task != (byte)CharacterTask.Attack) return null;

        int t = combat.StateOf(new CharacterId(a, next[a].Generation)).TargetSlot;
        return t >= 0 && t < table.HighWater ? t : null;
    }

    /// <summary>
    /// Notes the target <paramref name="t"/> attacker <paramref name="a"/> took: a new one (another slot or generation) is not alerted yet.
    /// </summary>
    void Track(World world, int a, int t)
    {
        int generation = world.Characters.Next[t].Generation;
        if (_alertSlot[a] == t && _alertGeneration[a] == generation) return;

        _alertSlot[a] = t;
        _alertGeneration[a] = generation;
        _alertTick[a] = world.Tick;
        _alerted[a] = false;
    }

    /// <summary>
    /// Grows the per-slot alert arrays to at least <paramref name="highWater"/> (doubling).
    /// </summary>
    void GrowAlertArrays(int highWater)
    {
        int size = Math.Max(highWater, _alertSlot.Length * 2);
        Array.Resize(ref _alertSlot, size);
        Array.Resize(ref _alertGeneration, size);
        Array.Resize(ref _alertTick, size);
        Array.Resize(ref _alerted, size);
    }

    /// <summary>
    /// Whether attacker <paramref name="a"/> alerts its target <paramref name="t"/> this pass: a melee fighter on taking it
    /// (<see cref="CombatSystem.Alerts"/>); a shooter only once it has fired at it since (its target setter alerts nobody; the shot calls the
    /// victim's shot handler, docs/game/combat.md "Being targeted"). The state read lags a tick, so a shot of the tick before the target was seen
    /// counts.
    /// </summary>
    bool AlertsNow(World world, int a, int t, in CombatSlot st)
    {
        if (!st.Ranged) return combat.Alerts(world, a, t);

        return st.Shots > 0 && st.ShotTick >= _alertTick[a] - 1;
    }

    /// <summary>
    /// <c>AI::underMeleeAttack</c> (<c>FUN_140999f00</c>) called from outside a fight, as a failed stealth knock-out calls it on its victim
    /// (<c>FUN_1405c9290</c>): the melee alert of <paramref name="target"/> by <paramref name="attacker"/> (<see cref="Alert"/>). Serial phases only.
    /// </summary>
    internal void UnderMeleeAttack(World world, int attacker, int target) => Alert(world, attacker, target, melee: true);

    /// <summary>
    /// The shot handler on a turret's target (<c>FUN_14043a730</c> → <c>FUN_140999d50</c> with its flag set, <b>Verified</b>): every harpoon fired
    /// alerts <paramref name="target"/> about <paramref name="gunner"/> as a bowman's shot does (<see cref="Alert"/>), and the protectors are asked
    /// to think (<see cref="AskProtectors"/>). The gunner's engaged-list entry is the turret's (<c>CombatSystem.TurretShotAlert</c>). Serial phases only.
    /// </summary>
    internal void TurretShot(World world, int gunner, int target)
    {
        Alert(world, gunner, target, melee: false);
        _asked.Clear();
        AskProtectors(world, world.Characters, gunner, target);
    }

    /// <summary>
    /// Meitou (<see cref="CombatSystem.ModBlow"/>): a mod's blow in <paramref name="attacker"/>'s name landed on <paramref name="target"/>: its
    /// melee alert (<see cref="Alert"/>: its squad tags the attacker TEMP_ENEMY), the protectors of both asked to think, and, the blow being loud,
    /// each of the target's squad mates within twice its sight range of it has its hearing of the attacker alarmed
    /// (<see cref="AggroSystem.Alarm"/>), so they sense who did it though the target lies out cold. Serial phases only.
    /// </summary>
    internal void ModBlow(World world, int attacker, int target)
    {
        var table = world.Characters;
        Alert(world, attacker, target, melee: true);
        _asked.Clear();
        AskProtectors(world, table, attacker, target);
        var aggro = world.SystemOf<AggroSystem>();
        if (aggro is null || table.Cold(target) is not { SquadId: >= 0 and var id } || world.Squads.Find(id) is not { } squad) return;

        var at = table.Next[target].Position;
        foreach (var m in squad.Members)
        {
            if (!table.TryResolveNext(m, out int s) || s == target || table.Cold(s) is not { } cold) continue;

            float reach = 2 * AggroSystem.RangeOf(cold, aggro.Settings.SightRange);
            if (Vector3.DistanceSquared(table.Next[s].Position, at) <= reach * reach) aggro.Alarm(world, m, table.IdOf(attacker));
        }
    }

    /// <summary>
    /// The target's side of an alert (<c>AI::underMeleeAttack</c> for a melee attacker, the shot handler <c>FUN_140999d50</c> for a shooter): it
    /// senses the attacker (seen), stops sneaking (<c>Character::setStealthMode</c>, which leaves <see cref="Bodies.MedicalState.StayingLow"/>
    /// alone), its squad tags the attacker TEMP_ENEMY, and with its fight off it replans and its conversation breaks off. Only a melee attacker rolls
    /// the knock-down of one getting up.
    /// </summary>
    void Alert(World world, int a, int t, bool melee)
    {
        var aggro = world.SystemOf<AggroSystem>();
        aggro?.Force(world, t, a);

        // The shot handler's forced sense carries the alarm flag (the bolt hit's FUN_140999d50 call does the same, CombatSystem's bolt hit).
        if (!melee) aggro?.Alarm(world, world.Characters.IdOf(t), world.Characters.IdOf(a));
        world.SystemOf<Dialogue.DialogueSystem>()?.TagEnemy(world, t, a);
        if (world.Characters.Cold(t) is not { } tc) return;

        world.ResidentLeash.UnderAttack(world, tc, a);
        tc.Orders &= ~CharacterOrders.Sneak;
        bool gettingUp = CharacterFacts.GettingUp(tc, world.Tick);
        if (melee)
        {
            // The attacker goes on the target's engaged list (FUN_140666e20), where its row 13 and its fight's target choice find it. The shot
            // handler pushes the shooter too and takes it off when it aims elsewhere (FUN_1404371f0), which the fighters whose target it is stand for.
            combat.PushAlerted(world, t, a);
            combat.UnderAttackGettingUp(world, t, tc, (ulong)(uint)a);
        }

        // AI::underMeleeAttack tests isInCombatMode(1, 1) (shooters count as in a fight) and skips a moving player-side character;
        // AI::underRangedAttack tests melee +0x130 alone (shooters replan and break off speech) with no moving exception (docs/game/combat.md
        // "Being targeted").
        bool fightOff = combat.FightOff(world.Characters, world.Characters.IdOf(t), tc, ranged: !melee);
        if (fightOff && !gettingUp && !(melee && world.Players.WithHuman(world, tc) && world.Characters.Next[t].Velocity.LengthSquared() > 1))
        {
            DecisionSystem.Replan(tc);
        }

        combat.BasherReplans(world, t, tc);

        // With its fight off its conversation breaks off (FUN_1406855c0) and a campaign it marches in may start (FUN_140999c30): under a melee
        // attack even while it gets up, under a shot only when not.
        if (fightOff && (melee || !gettingUp)) FightOffAttacked(world, t, a);
    }

    /// <summary>
    /// The end of both alerts for a target whose fight is off: its conversation breaks off (<c>FUN_1406855c0</c>) and a campaign it marches in starts
    /// when its target town's people attack it (<c>FUN_140999c30</c>, <see cref="Population.PopulationSystem.MarcherAttacked"/>). Serial phases only.
    /// </summary>
    internal static void FightOffAttacked(World world, int target, int attacker)
    {
        world.SystemOf<Dialogue.DialogueSystem>()?.SpeechInterrupted(world, target, attacker);
        world.SystemOf<Population.PopulationSystem>()?.MarcherAttacked(world, target, attacker);
    }

    /// <summary>
    /// An alert asks the squad mates of the attacked character and of the attacker that have a mind to think at the next tick
    /// (<see cref="Ai.AiMind.Replan"/>; a replan trigger, engine stand-in for the original's), whatever their goals: their protect goals then decide
    /// in the chooser (AiSystem.Fights.cs). Others that sense the fight (15, 288) weigh it at their next think. Not those fighting already.
    /// </summary>
    void AskProtectors(World world, CharacterTable table, int attacker, int attacked)
    {
        AskMates(world, table, attacked);
        AskMates(world, table, attacker);
    }

    /// <summary>
    /// Asks the squad mates of <paramref name="slot"/> to think, walking each squad once in a pass: another alert in the same squad only adds the
    /// one the first left out (a battle's squads of thousands were walked again for each alert).
    /// </summary>
    void AskMates(World world, CharacterTable table, int slot)
    {
        if (table.Cold(slot) is not { SquadId: >= 0 and var id } || world.Squads.Find(id) is not { } squad) return;

        if (_asked.TryGetValue(id, out int leftOut))
        {
            if (leftOut == WholeSquad || leftOut == slot) return;

            AskToThink(table, leftOut);
            _asked[id] = WholeSquad;
            return;
        }

        foreach (var m in squad.Members)
        {
            if (m.Slot != slot && table.TryResolveNext(m, out int s)) AskToThink(table, s);
        }

        _asked[id] = slot;
    }

    /// <summary>
    /// Asks the character in <paramref name="slot"/> to think at the next tick, unless it fights already or has no mind.
    /// </summary>
    static void AskToThink(CharacterTable table, int slot)
    {
        if (table.Cold(slot) is { InCombat: false, Ai: { } mind }) mind.Replan = true;
    }

    #endregion
}
