using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Weather;

namespace Meitou.Simulation.Carrying;

/// <summary>
/// The stealth knock-out (<see cref="CharacterTask.StealthKo"/>, the original's <c>Task_StealthKO</c>; docs/game/combat.md "Stealth knock-out"): a
/// sneaking character creeps to a point behind its target, swings the <c>knockout</c> clip at x1.2 and at half of it rolls 0-100 against
/// <see cref="StealthKoChance"/>. A hit knocks the target out for <see cref="MedicalState.PutDownKoSeconds"/> with the attacker's assassination /
/// 100; a miss turns the target on the attacker. Either trains assassination (a miss three times as much). The walk breaks off when the target has
/// spotted the attacker (its <see cref="AggroSystem"/> spot meter is full). A miss also has the target say event 56, alarm its hearing and go for the
/// attacker.
/// </summary>
public sealed partial class CarrySystem
{
    #region Stealth knock-outs

    /// <summary>
    /// The attacker's clip and the rate it plays at (<c>Task_StealthKO</c>: <c>knockout</c> at 1.2, <b>Verified</b> literals).
    /// </summary>
    public const string KnockoutClip = "knockout";
    /// <summary>
    /// The rate the attacker's <see cref="KnockoutClip"/> plays at.
    /// </summary>
    public const float KnockoutPlaySpeed = 1.2f;

    /// <summary>
    /// The fractions of the clip at which the roll is made and the task ends (0.5 and 0.85, <b>Verified</b> literals).
    /// </summary>
    public const float KnockoutStrikeAt = 0.5f, KnockoutDoneAt = 0.85f;

    /// <summary>
    /// The swing starts within this distance of the point behind the target (14, <b>Verified</b> literal).
    /// </summary>
    public const float KnockoutStartRange = 14;

    /// <summary>
    /// How far behind the target that point is: the original subtracts the target's heading from its position, a unit vector (+0xd0 of its movement
    /// object, written normalised by <c>FUN_140665250</c>, <b>Verified</b>).
    /// </summary>
    public const float KnockoutBehind = 1;

    /// <summary>
    /// The dialogue event the victim of a missed stealth knock-out says at the attacker (EV_ASSASSINATION_FAILED, 56 = the 0x38 <c>FUN_140685660</c>
    /// is called with, <b>Verified</b>).
    /// </summary>
    const int AssassinationFailed = 56;

    /// <summary>
    /// Game seconds a failed stealth knock-out holds its victim provoked (<see cref="AggroSystem.Provoke"/>) under
    /// <see cref="World.StealthKoRetaliationFix"/> (matching <see cref="Crime.CrimeSystem.WitnessTimer"/>).
    /// </summary>
    const float StealthKoProvokeSeconds = 20;

    /// <summary>
    /// This tick's stealth knock-out attempts (<see cref="Knockouts"/>).
    /// </summary>
    readonly KnockoutLog _knockouts = new();

    /// <summary>
    /// The XP service the knock-outs train with, found on first use.
    /// </summary>
    XpService? _xp;

    /// <summary>
    /// The length of the <c>knockout</c> clip in seconds (1 when the clip lengths are not known); the swing lasts this /
    /// <see cref="KnockoutPlaySpeed"/>.
    /// </summary>
    public float KnockoutSeconds { get; set; } = 1;

    /// <summary>
    /// The senses the walk checks (a target that spotted the attacker turns round); null: never spotted.
    /// </summary>
    public AggroSystem? Aggro { get; set; }

    /// <summary>
    /// The swings rolled since the last <see cref="TakeKnockouts"/> (the host shows them as "*Thunk*" or "Failed!").
    /// </summary>
    public IReadOnlyList<StealthKoEntry> Knockouts => _knockouts.Entries;

    /// <summary>
    /// The swings rolled since the last take, which empties <see cref="Knockouts"/>.
    /// </summary>
    public StealthKoEntry[] TakeKnockouts() => _knockouts.Take();

    /// <summary>
    /// A character that may be sent on a stealth knock-out: sneaking, awake, not carrying or carried (a fight it is in ends with the order's new
    /// task).
    /// </summary>
    public static bool CanKnockOut(CharacterCold cold) => (cold.Orders & CharacterOrders.Sneak) != 0 && CanRunKnockOut(cold);

    /// <summary>
    /// A character the stealth knock-out order may start on: the sneaking is not asked, the task switches it on when it starts (<c>FUN_140345eb0</c>
    /// calls <c>FUN_1405ca9a0(attacker, 1)</c> unless the attacker is in stealth mode, <b>Verified</b>), so a queued order whose character stopped
    /// sneaking meanwhile still runs.
    /// </summary>
    static bool CanRunKnockOut(CharacterCold cold) =>
        cold is { Medical.Incapacitated: false, Race: not null, Stats: not null } && cold.Carrying.IsNone && cold.CarriedBy.IsNone;

    /// <summary>
    /// A character that may be knocked out from behind: alive (a downed one too, the verb list offers 228 on it), with a body, not carried, not an
    /// animal (the verb list's <c>isAnimal</c> gate, so no cleansers).
    /// </summary>
    public static bool CanBeKnockedOut(CharacterCold cold) =>
        cold is { Medical.Dead: false, Race: not null } && cold.CarriedBy.IsNone && !CharacterFacts.Animal(cold);

    /// <summary>
    /// A target the task goes on against: one that <see cref="CanBeKnockedOut"/> and is not down. The original's update ends the task silently on
    /// every tick its target is down (vfunc 0x30 <c>isDown</c>, checked before the swing state logic, <c>FUN_14034cd80</c>, <b>Verified</b>), so an
    /// unconscious target is offered the verb but never swung at, rolled or trained on.
    /// </summary>
    static bool CanBeSwungAt(CharacterCold cold) => CanBeKnockedOut(cold) && cold.Medical is { Incapacitated: false };

    /// <summary>
    /// The chance in per cent that a stealth knock-out lands (<c>FUN_1408852f0</c>, <b>Verified</b> literals; docs/game/combat.md "Stealth
    /// knock-out"). X = the attacker's assassination minus the target's best of: assassination, half its thievery, half its stealth term x 100, half
    /// its melee defence, its toughness (each skill times its injury multiplier); then 100 x (X + K) / 2K with K = 30 for X >= 0 and 15 below,
    /// unclamped (50 at X = 0, 100 at +30, 0 at -15). 0 when the target sees the attacker (<paramref name="spotted"/>: <see cref="TargetSees"/>),
    /// or is fighting, aware of it and the attacker is not unseen (<paramref name="noticedInFight"/>); halved when it only heard the attacker.
    /// </summary>
    public static float StealthKoChance(CharacterCold attacker, CharacterCold target, bool spotted = false, bool heard = false,
        bool noticedInFight = false)
    {
        if (spotted || noticedInFight || attacker.Stats is not { } a || target.Stats is not { } t) return 0;
        static float Skill(CharacterCold c, CharacterStats s, StatsEnumerated stat) =>
            s[stat] * (c.Medical?.StatMultiplier(stat) ?? 1) * CombatSystem.GearFactor(c, stat);
        float defence = Skill(target, t, StatsEnumerated.Assassination);
        defence = MathF.Max(defence, Skill(target, t, StatsEnumerated.Thieving) * 0.5f);
        defence = MathF.Max(defence, Orders.Stealth(target) * 100 * 0.5f);
        defence = MathF.Max(defence, Skill(target, t, StatsEnumerated.MeleeDefence) * 0.5f);
        defence = MathF.Max(defence, Skill(target, t, StatsEnumerated.Toughness));
        float x = Skill(attacker, a, StatsEnumerated.Assassination) - defence;
        float k = x < 0 ? 15 : 30;
        return (x + k) / (2 * k) * 100 * (heard ? 0.5f : 1);
    }

    /// <summary>
    /// Maximum extra attempts stacked by repeated clicks during one stealth knock-out swing (caps rapid packet bursts in multiplayer).
    /// </summary>
    const int MaxKnockoutExtra = 8;

    /// <summary>
    /// Gives the stealth knock-out order to the first of the order's attackers (the selection's order) that can run it, so the chance the interface
    /// showed is the one rolled; nothing when the target cannot be knocked out. Clicking again on the same target while already swinging stacks an
    /// extra attempt instead of restarting the swing (#3719).
    /// </summary>
    void BeginKnockOut(World world, StealthKoOrder order)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(order.Target, out int target) || !CanBeKnockedOut(table.Cold(target)!)) return;

        // The first that can go, in the order given (the selection's order), so the chance the interface showed is the one rolled.
        var entry = new OrderEntry(Meitou.Data.Gameplay.Ai.TaskType.StealthKnockout, this) { Target = order.Target };
        foreach (var id in world.Ordered(order, order.Attackers))
            if (table.TryResolveNext(id, out int attacker) && PlayerOrders.CanRun(world, attacker, entry).CanRun)
            {
                if (!order.Queued && table.Next[attacker].Task == (byte)CharacterTask.StealthKo
                    && table.Cold(attacker) is { } cold && cold.CarryTarget == order.Target)
                {
                    if (cold.LiftTime >= 0) cold.KnockoutExtra = Math.Min(cold.KnockoutExtra + 1, MaxKnockoutExtra);
                    return;
                }

                PlayerOrders.Give(world, attacker, entry, order.Queued);
                return;
            }
    }

    /// <summary>
    /// The point behind the target the attacker creeps to.
    /// </summary>
    static Vector2 Behind(in CharacterHot target) =>
        new(target.Position.X - StrictMathF.Sin(target.Yaw) * KnockoutBehind, target.Position.Z - StrictMathF.Cos(target.Yaw) * KnockoutBehind);

    /// <summary>
    /// Where the attacker walks (<c>Task_StealthKO</c> <c>FUN_14034cd80</c>, <b>Verified</b>): the point behind the target, or, for a target in a bed
    /// or imprisoned, that building's position marker nearest the attacker on its floor (<see cref="Locks.FixtureRegistry.FloorMarker"/>: the
    /// nearest use node with a floor beside it, else its marker); with the height of the floor walked to. When the exact point behind a seated or
    /// backed-up target lies off the walkable surface (e.g. inside a throne backrest), falls back to the nearest walkable spot behind the obstacle on
    /// the same floor and building (#3719).
    /// </summary>
    static Vector3 KnockoutGoal(World world, CharacterCold target, in CharacterHot targetHot, in CharacterHot attacker)
    {
        if (target.InSomething != Locks.HeldState.None && target.InWhat is { } id
            && world.Fixtures.FloorMarker(id, attacker.Position, world.Walkability, world.GameHours) is { } marker) return marker;

        var behind = Behind(targetHot);
        if (world.Walkability.IsOnSurface(behind.X, behind.Y, targetHot.Position.Y))
            return new Vector3(behind.X, targetHot.Position.Y, behind.Y);

        return BlockedBehindGoal(world, targetHot) ?? new Vector3(behind.X, targetHot.Position.Y, behind.Y);
    }

    /// <summary>
    /// Finds the closest walkable point behind <paramref name="targetHot"/> on the same floor and building when <see cref="Behind"/> is blocked by a
    /// chair, throne or obstacle, probing straight back and rear ±30°/±60° arcs up to 24 units.
    /// </summary>
    static Vector3? BlockedBehindGoal(World world, in CharacterHot targetHot)
    {
        var pos = targetHot.Position;
        string? building = Ai.DestinationAccess.BuildingAt(world, pos);
        ReadOnlySpan<float> angles = [0f, 0.5235988f, -0.5235988f, 1.0471976f, -1.0471976f];

        for (float dist = 4f; dist <= 24f; dist += 4f)
        {
            foreach (float offset in angles)
            {
                float yaw = targetHot.Yaw + offset;
                float px = pos.X - StrictMathF.Sin(yaw) * dist;
                float pz = pos.Z - StrictMathF.Cos(yaw) * dist;
                if (!world.Walkability.TryStand(px, pz, pos.Y, out float py)) continue;
                if (MathF.Abs(py - pos.Y) > MovementSystem.FloorSlack || !world.Walkability.IsOnSurface(px, pz, py)) continue;

                var probe = new Vector3(px, py, pz);
                if (Ai.DestinationAccess.BuildingAt(world, probe) == building) return probe;
            }
        }

        return null;
    }

    /// <summary>
    /// The walk cannot get to the target: no path, or one that ends farther than <see cref="KnockoutStartRange"/> from the goal or off its floor (the
    /// walkability answers an unreachable goal with the way to the reachable point nearest it). <c>AITaskSytem::update</c> ends a task whose target
    /// the movement cannot reach (<c>FUN_14050d970</c>, <b>Verified</b>, docs/game/combat.md); before, the attacker stood on the task for good (#649).
    /// </summary>
    static bool Unreachable(CharacterCold cold, in CharacterHot n)
    {
        if (cold.PathFailed) return true;
        if ((n.Flags & (ushort)MoveFlags.HasPath) == 0 || cold.Path.Length == 0) return false;

        var end = MovementSystem.PathEnd(cold, n);
        return Vector2.Distance(new Vector2(end.X, end.Z), n.Goal) > KnockoutStartRange
            || !float.IsNaN(cold.GoalHeight) && MathF.Abs(end.Y - cold.GoalHeight) > MovementSystem.FloorSlack;
    }

    /// <summary>
    /// The walk of a stealth knock-out (Schedule, serial): to the goal behind the target, re-aimed as it moves, through the swing too (the goal is
    /// set every update before the state logic, and the knockout clip has no <c>disables movement</c>, so only reaching the point stops the
    /// attacker); within reach the swing starts.
    /// </summary>
    void ScheduleKnockOuts(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        float dt = world.TickSeconds;
        foreach (int i in table.TaskSlots(CharacterTask.StealthKo))
        {
            ref var n = ref next[i];
            if (!n.Alive || n.Task != (byte)CharacterTask.StealthKo) continue;
            var cold = table.Cold(i)!;

            // Only the target's sensing the attacker cancels the walk (FUN_14034cd80, no combat-state test of either side: orders beat goals); the
            // roll's fight zero is in Strike.
            if (cold.Medical is not { Incapacitated: false } || !table.TryResolveNext(cold.CarryTarget, out int t) || table.Cold(t) is not { } target
                || !CanBeSwungAt(target) || Senses(world, table, t, i))
            {
                End(world, i);
                continue;
            }
            if (cold.LiftTime >= 0)
            {
                n.Flags &= (ushort)~MoveFlags.AnyPath;
                n.PathCursor = 0;
                cold.PathRequest = 0;
                n.TaskTime = 0;
                continue;
            }

            var aim = KnockoutGoal(world, target, next[t], n);
            var goal = new Vector2(aim.X, aim.Z);
            bool sameFloor = MathF.Abs(n.Position.Y - aim.Y) <= MovementSystem.FloorSlack;   // not swung at through a floor (#292)
            if (sameFloor && Vector2.Distance(new Vector2(n.Position.X, n.Position.Z), goal) < KnockoutStartRange)
            {
                // The target's sense entry: heard on this last step (the sneaking hearing roll at the step's speed; the original's pass cadence is
                // not traced).
                float stealth = Orders.Stealth(cold), step = new Vector2(n.Velocity.X, n.Velocity.Z).Length();
                float hear = step > 0.01f
                    ? Orders.SneakHearChance(Vector3.Distance(n.Position, next[t].Position),
                        Orders.SneakNoise(stealth, WeatherSystem.NoiseFactor(cold)), stealth, !Asleep(table, t))
                    : 0;
                cold.KnockoutHeard = hear > 0
                    && Rng.Float(Rng.Hash(world.Seed, Rng.Key(table.IdOf(i)), RngPurpose.KnockoutHear, (ulong)world.Tick)) < hear;
                cold.LiftTime = 0;
                n.Flags &= (ushort)~MoveFlags.AnyPath;
                n.PathCursor = 0;
                cold.PathRequest = 0;
                n.TaskTime = 0;
                Face(ref n, next[t]);
                continue;
            }
            n.TaskTime -= dt;
            bool asking = (n.Flags & (ushort)(MoveFlags.NeedPath | MoveFlags.Pending)) != 0;
            if (!asking && Unreachable(cold, n))
            {
                cold.PathFailed = false;
                End(world, i);
                continue;
            }

            bool stale = (n.Flags & (ushort)MoveFlags.HasPath) == 0
                || Vector2.DistanceSquared(goal, n.Goal) > PursuitSystem.RepathDistance * PursuitSystem.RepathDistance;
            if (asking || !stale || n.TaskTime > 0) continue;
            n.Goal = goal;
            (cold.GoalHeight, cold.GoalHeightAt) = (aim.Y, goal);   // the target's floor, not the attacker's (#292)
            n.Mode = cold.RunSpeed;
            n.Flags |= (ushort)MoveFlags.NeedPath;
            n.TaskTime = PursuitSystem.RepathSeconds;
        }
    }

    /// <summary>
    /// <c>FUN_140855830</c>: the target's sense entry for the attacker has its seen flag (<see cref="Perception.SenseBlock.Sees"/>: it saw the
    /// attacker at its last look), or the attacker fights the target (the sight test <c>FUN_140857b10</c> sees at once a character whose fight is
    /// on and aimed at the looker, <b>Verified</b>; it stands for the looks between). Not the spot meter: it stays full for minutes after the
    /// target last saw the attacker, and read alone it ended every later order on that target at once with a 0 chance (#2229). The target's own
    /// fight on the attacker is no sight: a sneaking attacker is still spotted through the meter (<c>FUN_140856cb0</c>), so a target that fights
    /// back after a miss leaves the task to its swing's end or to a blow that staggers the attacker, behind which the order starts again. Checked
    /// every tick, in every state, by the original's update; a hit cancels the task silently.
    /// </summary>
    bool Senses(World world, CharacterTable table, int target, int attacker)
    {
        var targetId = table.IdOf(target);
        return Sees(target, table.IdOf(attacker))
            || world.SystemOf<CombatSystem>()?.StateOf(table.IdOf(attacker)) is { } fight
                && fight.TargetSlot == target && fight.TargetGeneration == targetId.Generation;
    }

    /// <summary>
    /// Whether <paramref name="target"/> sees <paramref name="attacker"/> as the stealth knock-out asks (<c>FUN_140855830</c>, read by the task and
    /// by the chance <c>FUN_1408852f0</c>): its last look saw it (<see cref="Perception.SenseBlock.Sees"/>); false without senses. A full block
    /// holding no entry of the attacker may have refused it (<see cref="Perception.SenseBlock.Cap"/>, an engine bound the original's map does not
    /// have), so there its spot meter on the attacker answers (<see cref="AggroSystem.Spotted"/>).
    /// </summary>
    public static bool TargetSees(AggroSystem? aggro, int target, CharacterId attacker)
    {
        if (aggro?.SensesOf(target) is not { } senses) return false;
        if (senses.Knows(attacker)) return senses.Sees(attacker);

        return senses.Entries.Count >= Perception.SenseBlock.Cap && aggro.Spotted(target, attacker);
    }

    /// <summary>
    /// Whether <paramref name="target"/> hears <paramref name="attacker"/> right now: its sense entry's heard flag (<c>+0x39</c>), or the attacker's
    /// last-step hearing roll (<see cref="CharacterCold.KnockoutHeard"/>) once its swing at <paramref name="target"/> has begun.
    /// </summary>
    public static bool TargetHears(AggroSystem? aggro, CharacterTable table, int target, int attacker, bool published = false)
    {
        var attackerId = table.IdOf(attacker);
        if (aggro?.SensesOf(target) is { } senses && senses.TryGet(attackerId, out var entry) && entry.Heard) return true;
        var state = published ? table.Previous : table.Next;
        return table.Cold(attacker) is { KnockoutHeard: true, LiftTime: >= 0 } cold && cold.CarryTarget == table.IdOf(target)
            && state[attacker].Task == (byte)CharacterTask.StealthKo;
    }

    /// <summary>
    /// Whether <paramref name="target"/> is aware of <paramref name="attacker"/> as <c>FUN_1408852f0</c> and its No-XP test ask: an entry in its
    /// senses, heard on the last step, or currently fighting <paramref name="attacker"/>. Not <see cref="CharacterFacts.Knows"/>, which answers true
    /// for a target without senses yet and would make every fighting target aware.
    /// </summary>
    static bool TargetAware(World world, AggroSystem? aggro, int target, int attacker, bool heard)
    {
        var table = world.Characters;
        var attackerId = table.IdOf(attacker);
        if (aggro?.SensesOf(target)?.Knows(attackerId) == true || heard) return true;
        return world.SystemOf<CombatSystem>()?.StateOf(table.IdOf(target)) is { } fight
            && fight.TargetSlot == attacker && fight.TargetGeneration == attackerId.Generation;
    }

    /// <summary>
    /// The live stealth knock-out chance of <paramref name="attacker"/> against <paramref name="target"/> (<c>FUN_1408852f0</c>): the one place both
    /// the UI (<see cref="World"/> publish) and the swing roll (<see cref="Strike"/>) read the target's sight, hearing and fight-awareness gates.
    /// </summary>
    public static float StealthKoChance(World world, AggroSystem? aggro, int attacker, int target, bool published = false) =>
        EvaluateChance(world, aggro, attacker, target, published).Chance;

    /// <summary>
    /// Evaluates the live stealth knock-out chance and whether the target is aware of the attacker (shared by <see cref="StealthKoChance(World,
    /// AggroSystem?, int, int, bool)"/> and <see cref="Strike"/>). 0 against a boss the server keeps from it (<see cref="BossImmune"/>).
    /// </summary>
    static (float Chance, bool Aware) EvaluateChance(World world, AggroSystem? aggro, int attacker, int target, bool published = false)
    {
        var table = world.Characters;
        var attackerCold = table.Cold(attacker);
        var targetCold = table.Cold(target);
        if (attackerCold is null || targetCold is null) return (0, false);

        var attackerId = table.IdOf(attacker);
        bool spotted = TargetSees(aggro, target, attackerId);
        bool heard = TargetHears(aggro, table, target, attacker, published);
        bool aware = TargetAware(world, aggro, target, attacker, heard);
        bool noticed = targetCold.InCombat && aware && aggro?.Unseen(table, attackerId) == false;
        if (BossImmune(world, target)) return (0, aware);

        return (StealthKoChance(attackerCold, targetCold, spotted, heard, noticed), aware);
    }

    /// <summary>
    /// The server's no boss assassination (<see cref="World.NoBossAssassination"/>; Meitou, docs/simulation.md "No boss assassination"): whether
    /// the character in <paramref name="target"/> is a boss (<see cref="Factions.UniqueCharacters.IsBoss"/>) no player plays, against which the
    /// stealth knock-out (<see cref="EvaluateChance"/>) and the kidnap of one that is not down (<see cref="KidnapChance(World, int, int)"/>)
    /// have no chance. The one place the rule is asked: the rolls and the interface's figures read it.
    /// </summary>
    public static bool BossImmune(World world, int target) =>
        world.NoBossAssassination && world.IsNpcBoss(target);

    /// <summary>
    /// <see cref="TargetSees"/> with this system's senses.
    /// </summary>
    bool Sees(int target, CharacterId attacker) => TargetSees(Aggro, target, attacker);

    /// <summary>
    /// Turns <paramref name="n"/> to face <paramref name="target"/> (unchanged when they stand on one spot).
    /// </summary>
    static void Face(ref CharacterHot n, in CharacterHot target)
    {
        float dx = target.Position.X - n.Position.X, dz = target.Position.Z - n.Position.Z;
        if (dx * dx + dz * dz > 1e-4f) n.Yaw = StrictMathF.Atan2(dx, dz);
    }

    /// <summary>
    /// The swing (SlowWorld, serial): the roll at <see cref="KnockoutStrikeAt"/> of the clip, the end at <see cref="KnockoutDoneAt"/>.
    /// </summary>
    void Swing(World world, CharacterTable table, int i, float dt)
    {
        var cold = table.Cold(i)!;
        if (cold.LiftTime < 0) return;   // still creeping
        float length = KnockoutSeconds / KnockoutPlaySpeed;
        float before = cold.LiftTime;
        cold.LiftTime += dt;
        if (cold.Medical is not { Incapacitated: false } || !table.TryResolveNext(cold.CarryTarget, out int t) || table.Cold(t) is not { } target)
        {
            End(world, i);
            return;
        }

        // A target that senses the attacker cancels the swing too, every tick before the roll: silently, no "Failed!", event or XP (FUN_14034cd80).
        if (Senses(world, table, t, i))
        {
            End(world, i);
            return;
        }
        Face(ref table.Next[i], table.Next[t]);
        float strikeAt = KnockoutStrikeAt * length;
        if (before < strikeAt && cold.LiftTime >= strikeAt)
        {
            // The swing has no distance end: a target that walked off mid-swing is still rolled (FUN_14034cd80); one that went down is not.
            if (!CanBeSwungAt(target))
            {
                End(world, i);
                return;
            }
            Strike(world, table, i, t);
        }
        else if (before >= strikeAt && cold.KnockoutExtra > 0)
        {
            if (!CanBeSwungAt(target))
            {
                cold.KnockoutExtra = 0;
                End(world, i);
                return;
            }
            cold.KnockoutExtra--;
            Strike(world, table, i, t);
        }

        if (cold.LiftTime >= KnockoutDoneAt * length && cold.KnockoutExtra == 0) End(world, i);
    }

    /// <summary>
    /// The swing lands: the chance is rolled against the target's awareness, the attacker trains, the target is knocked out or turns on the
    /// attacker, and the assault is booked either way.
    /// </summary>
    void Strike(World world, CharacterTable table, int i, int t)
    {
        var cold = table.Cold(i)!;
        var target = table.Cold(t)!;
        var attackerId = table.IdOf(i);
        var targetId = table.IdOf(t);

        // Fighting and aware of the attacker while the attacker is not unseen: no chance (FUN_1408852f0). Aware is having an entry for it at all
        // (FUN_1408852f0's entry lookup, FUN_140855960 with its flag clear for the No XP test, Verified): seen or heard now or not, as long as the
        // entry has not decayed. Spotted is never true here (the swing ends before the roll when the target senses the attacker); the hearing
        // roll of the last step and the target's own fight on the attacker stand in for an entry the look has not written yet.
        var (chance, aware) = EvaluateChance(world, Aggro, i, t);
        float roll = Rng.Float(Rng.Hash(world.Seed, Rng.Key(attackerId), RngPurpose.StealthKo, (ulong)world.Tick)) * 100;
        bool success = chance > roll;

        // XP: assassination through the generic entry with dt 1, 100 on a hit and 300 on a miss (Verified literals); x0.07 on a target in prison,
        // x0.5 on a sleeping one (Observed, +0x2f8). A miss on a target that is fighting and aware of the attacker gives none: "Failed! (No XP)"
        // (Observed).
        bool noXp = !success && target.InCombat && aware;
        if (!noXp && cold.Stats is { } stats && cold.Race is { } race)
        {
            float f = target.IsImprisoned ? 0.07f : Asleep(table, t) ? 0.5f : 1;
            (_xp ??= new XpService(Constants, _bodyOptions))
                .Continuous(stats, race, StatsEnumerated.Assassination, 1, f * (success ? 100 : 300), ExperienceSource.Assassination);
        }

        // The swing books an Assault on the target's faction at the roll, hit or miss, before its outcome (the pending-crime setter FUN_140852c80
        // with code 5, called unconditionally first, Verified), so a missed target that notices the attacker witnesses it.
        Crimes?.SetPending(world, i, Crime.CrimeCode.Assault, target.Faction, targetId, Crime.CrimeSystem.MinTimer);

        if (success)
        {
            KnockOutTarget(table, t, cold, target);
            cold.KnockoutExtra = 0;
            cold.KnockoutMissed = false;
        }
        else if (!target.Medical!.Incapacitated)
        {
            // Defer retaliation until stacked extra clicks finish so Aggro.Force doesn't immediately set Seen=true and abort them (#3719).
            if (cold.KnockoutExtra > 0) cold.KnockoutMissed = true;
            else
            {
                cold.KnockoutMissed = false;
                Missed(world, i, t, attackerId, targetId);
            }
        }

        // The floater over the attacker, shown to anyone (Verified): "*Thunk*" or "Failed!" + " (No XP)".
        world.Floaters?.Enqueue(Floater.Strike(attackerId, table.Next[i].Position, success, noXp));
        _knockouts.Add(new StealthKoEntry(world.Tick, attackerId, targetId, chance, success, noXp));
    }

    /// <summary>
    /// A hit: the target is knocked out for the put-down time its toughness and the attacker's assassination give, and stands still; one in a bed lies on in it.
    /// </summary>
    void KnockOutTarget(CharacterTable table, int t, CharacterCold cold, CharacterCold target)
    {
        if (target.Medical is { } medical && target.Race is { } targetRace)
        {
            var ctx = new MedicalContext(Constants, _bodyOptions, targetRace)
            {
                Toughness = target.Stats?.ScaledToughness ?? 0,
                Strength = target.Stats?.Strength ?? 50,
                HasStats = target.Stats is not null,
            };
            float assassination = StatGetter.Get(cold, StatsEnumerated.Assassination, unmodified: false);
            medical.KnockOut(medical.PutDownKoSeconds(ctx, assassination * 0.01f));

            // The hit only sets the KO time (FUN_14034cd80, Verified): a sleeper stays in its bed, as it would not if its Sleep task ended (#994).
            if (target.InSomething == Locks.HeldState.Bed) return;
            TaskStart.Stand(table, t);
            table.Next[t].Velocity = Vector3.Zero;
        }
    }

    /// <summary>
    /// A miss (Task_StealthKO, FUN_14034cd80, <b>Verified</b>), the same for every victim: it says event 56 ASSASSINATION_FAILED at the attacker,
    /// notices it (its hearing of it is alarmed for 5 s), each side's squad tags the other TEMP_ENEMY, the victim is under melee attack from it
    /// (<c>FUN_1405c9290</c> → <c>AI::underMeleeAttack</c> <c>FUN_140999f00</c>: <see cref="RetaliationSystem.UnderMeleeAttack"/>) and has it on its
    /// threats list (<c>FUN_1405cb0a0</c>, <see cref="Threaten"/>). No fight is pushed: the victim's chooser answers by 32 Self preservation. With
    /// <see cref="World.StealthKoRetaliationFix"/>, an awake, non-friendly NPC victim also holds the attacker as an active threat
    /// (<see cref="AggroSystem.Provoke"/>) so neutral bosses that book no crimes still retaliate (#2683).
    /// </summary>
    void Missed(World world, int i, int t, CharacterId attackerId, CharacterId targetId)
    {
        var talk = world.SystemOf<Dialogue.DialogueSystem>();
        var victimCold = world.Characters.Cold(t);
        var attackerCold = world.Characters.Cold(i);
        bool friendly = victimCold is null || attackerCold is null || victimCold.Faction == attackerCold.Faction
            || talk?.RegardsFriendly(world, t, i) == true;

        world.Defer(new Dialogue.DialogueEvent(targetId, attackerId, AssassinationFailed) { Tick = world.Tick + 1 });
        Aggro?.Alarm(world, targetId, attackerId);
        if (talk is not null)
        {
            talk.TagEnemy(world, t, i);
            talk.TagEnemy(world, i, t);
        }

        world.SystemOf<RetaliationSystem>()?.UnderMeleeAttack(world, i, t);
        Threaten(world, t, i);

        if (world.StealthKoRetaliationFix && !friendly && victimCold is { IsPlayer: false, IsImprisoned: false })
            Aggro?.Provoke(world, t, i, world.Tick + (long)Math.Ceiling(StealthKoProvokeSeconds / world.TickSeconds));
    }

    /// <summary>
    /// <c>FUN_1405cb0a0</c> (<b>Verified</b>; a failed stealth knock-out's and a woken kidnap victim's): <paramref name="attacker"/> goes on
    /// <paramref name="victim"/>'s threats list (SensoryData <c>+0x50</c>, <see cref="AggroSystem.Threaten"/>: forced sense, the entry), its squad
    /// tags the attacker TEMP_ENEMY, and the victim's AI is updated at once (the immediate-update queue; Meitou: the think at the next tick, asked by
    /// the replan bits). The push raises the immediate-threat flag at the victim's next think and is in no list its chooser reads, so 32 Self
    /// preservation is no candidate on it alone (not current, its threats list empty: <c>FUN_14050df10</c>); once the attacker fights it, the look
    /// puts it on the list and row 13 (<see cref="CombatSystem.BestAttackerOf"/>) finds it. No faction test. Serial.
    /// </summary>
    void Threaten(World world, int victim, int attacker)
    {
        Aggro?.Threaten(world, victim, attacker);
        world.SystemOf<Dialogue.DialogueSystem>()?.TagEnemy(world, victim, attacker);
        if (world.Characters.Cold(victim) is not { } cold) return;

        DecisionSystem.Request(cold);
        if (cold.Ai is { } mind) mind.Replan = true;
    }

    #endregion
}