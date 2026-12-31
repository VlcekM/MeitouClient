using System.Numerics;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Combat;

/// <summary>
/// Target choice: whom a fighter attacks and when it chooses again, the best attacker of a character for one joining its fight, and the threat a
/// fight poses.
/// </summary>
public sealed partial class CombatSystem
{
    /// <summary>
    /// How long a fighter keeps its target before it chooses again (CombatClassAI +0x2f0, docs/game/combat.md "Attack slots and circling"): 1 s,
    /// 0.3 s on Hold.
    /// </summary>
    public const float PickSeconds = 1, HoldPickSeconds = 0.3f;

    /// <summary>
    /// The score a candidate of the lists must beat (<c>chooseAttackTarget</c>'s floor <c>DAT_1416abef4</c> = -100, <b>Verified</b>).
    /// </summary>
    const float PickFloor = -100;

    /// <summary>
    /// The protect finders cap their value at this (<c>DAT_1416852f0</c>, <b>Verified</b>).
    /// </summary>
    public const float ProtectCap = 1.2f;

    /// <summary>
    /// How far apart in height two characters inside one building may stand and still be on the same floor (engine reading of the floor test).
    /// </summary>
    public const float SameFloorHeight = 20;

    /// <summary>
    /// The height of the eyes above the feet for the alert's line test (engine choice, near <see cref="RangedTuning.BarrelHeight"/>).
    /// </summary>
    const float EyeHeight = 15;

    /// <summary>
    /// The chooser's side of a target choice and the best candidate so far.
    /// </summary>
    struct Choice
    {
        /// <summary>
        /// The chooser's slot and its current target's (-1: none).
        /// </summary>
        public int Self, Current;
        /// <summary>
        /// The chooser.
        /// </summary>
        public CharacterCold Cold;
        /// <summary>
        /// Whether the player's range clamp applies (<see cref="TargetScore.PlayerRange"/>: a player's chooser in the in-fight choice only, the clamp
        /// flag of <c>FUN_14059e300</c>; every goal finder passes 0), and whether the chooser holds, is down (prone) and is an animal.
        /// </summary>
        public bool Player, Hold, Prone, Animal;
        /// <summary>
        /// The range of the chooser's crossbow while the shooting gate holds (<see cref="CanShoot"/>), the player's clamp then reaching it; 0 while it
        /// cannot shoot.
        /// </summary>
        public float ShotRange;
        /// <summary>
        /// The current target is the player's pick (asked of the engagement filters).
        /// </summary>
        public bool Picked;
        /// <summary>
        /// Where a holding chooser holds.
        /// </summary>
        public Vector3 HoldPoint;

        /// <summary>
        /// The AI task's target whose attackers the chooser protects (a bodyguard's), -1: none.
        /// </summary>
        public int Protectee;
        /// <summary>
        /// The best candidate so far (-1: none).
        /// </summary>
        public int Best;
        /// <summary>
        /// The best candidate's score.
        /// </summary>
        public float BestScore;

        /// <summary>
        /// Fights started this tick by target, counted as attackers (the AI's serial step, <see cref="BestAttackerOf"/>; null: none).
        /// </summary>
        public IReadOnlyDictionary<int, int>? Pending;

        /// <summary>
        /// Which choice this is, as the target score filters are told.
        /// </summary>
        public TargetChoiceKind Kind;
    }

    #region Target choice

    /// <summary>
    /// The ticks a fighter keeps its target: <see cref="HoldPickSeconds"/> on Hold, else <see cref="PickSeconds"/>, at least 1.
    /// </summary>
    static int PickTicks(World world, CharacterCold cold)
    {
        float seconds = Orders.Holding(cold) ? HoldPickSeconds : PickSeconds;
        return Math.Max(1, (int)MathF.Round(seconds / world.TickSeconds));
    }

    /// <summary>
    /// A fighter's target choice (<c>CombatClassAI::chooseAttackTarget</c> <c>FUN_140666ee0</c>, <b>Verified</b>; docs/game/combat.md "Target
    /// selection"), scored by <see cref="TargetScore"/>: the best over its lists that scores above <see cref="PickFloor"/>. The lists: the attackers
    /// of its AI task's target, which the original holds only for the goals 45 Bodyguard, 17, 87, 152 and 124 (<c>FUN_14050ca70</c>; Meitou: a
    /// bodyguard's protectee), the chooser's own attackers (both engaged lists: those fighting it, then the melee alert's entries,
    /// <see cref="AlertedAttackers"/>) and its threats (<see cref="SenseBlock.Threats"/>); a candidate must not be crippled, and when a protectee is
    /// present must be sensed by the chooser or the protectee (<see cref="CharacterFacts.Knows"/>; without a protectee <c>FUN_140666ee0</c> skips
    /// the awareness filter). When none qualifies, the sensed-enemy finder (<c>FUN_14059fa70</c>, gated on <c>numEnemies</c>; the aggro mode it also
    /// tests is 0 by construction): the entries tagged enemy, not down or imprisoned, seen or heard at the last look. The current target is scored as
    /// any other (its stubbornness keeps it). Reads the last tick's state and the senses of the last look; -1 when none qualifies.
    /// </summary>
    int ChooseTarget(World world, int i, in CombatSlot s, CharacterCold cold)
    {
        var table = world.Characters;
        var prev = table.Previous;
        if (s.Picked && ValidTarget(table, prev, s.TaskSlot, s.TaskGeneration)
            && !PursuitSystem.PathImpossible(cold, new CharacterId(s.TaskSlot, s.TaskGeneration), world.Tick)
            && world.CombatEngageFilters.Allows(world, i, s.TaskSlot, EngageKind.Choice, true, false))
        {
            return s.TaskSlot;
        }

        bool hold = Orders.Holding(cold) && !s.Ranged;
        int protectee = cold.Guarding && table.TryResolveNext(cold.FollowOrder, out int p) && p != i ? p : -1;
        var q = new Choice
        {
            Self = i,
            Kind = TargetChoiceKind.Fight,
            Current = s.TargetSlot,
            Picked = s.Picked,
            Cold = cold,
            Player = cold.IsPlayer,
            ShotRange = cold.IsPlayer ? ShotRangeOf(in s, cold) : 0,
            Hold = hold,
            Prone = cold.Medical!.Prone,
            Animal = cold.Fighter!.IsAnimal,
            HoldPoint = hold ? Orders.HoldPointOf(cold, prev[i].Position) : default,
            Protectee = protectee,
            Best = -1,
            BestScore = PickFloor,
        };

        bool Known(int a)
        {
            if (protectee < 0) return true;

            var id = new CharacterId(a, table.Previous[a].Generation);
            return CharacterFacts.Knows(world, i, id) || CharacterFacts.Knows(world, protectee, id);
        }

        if (protectee >= 0) ConsiderEngaged(world, ref q, protectee, Known);
        ConsiderEngaged(world, ref q, i, Known);

        var senses = CharacterFacts.Senses(world, i);
        if (senses is not null)
            foreach (var t in senses.Threats)
                if ((uint)t.Slot < (uint)prev.Length && prev[t.Slot].Generation == t.Generation && !Crippled(table, t.Slot))
                    Consider(world, ref q, t.Slot, false);

        if (q.Best >= 0 || senses is not { Enemies: > 0 }) return q.Best;

        q.BestScore = float.NegativeInfinity;
        foreach (var e in senses.Entries)
            if (e.Now && (e.Tags & (SenseTag.Enemy | SenseTag.Ko | SenseTag.Imprisoned)) == SenseTag.Enemy
                && (uint)e.Target < (uint)prev.Length && prev[e.Target].Generation == e.Generation)
                Consider(world, ref q, e.Target, false);

        return q.Best;
    }

    /// <summary>
    /// Scores the engaged list of <paramref name="owner"/> for the target choice: those fighting it, then the melee alert's entries
    /// (<see cref="AlertedAttackers"/>), each not crippled and <paramref name="known"/>.
    /// </summary>
    void ConsiderEngaged(World world, ref Choice q, int owner, Func<int, bool> known)
    {
        var table = world.Characters;
        int generation = table.Previous[owner].Generation;
        foreach (var (_, _, _, a) in _index.AttackersOf(owner))
            if (_read[a].TargetGeneration == generation && !Crippled(table, a) && known(a)) Consider(world, ref q, a, false);

        for (int k = 0; k < _alerted.Count(owner); k++)
            if (AlertedAt(world, owner, k) is >= 0 and var a && !Crippled(table, a) && known(a)) Consider(world, ref q, a, false);
    }

    /// <summary>
    /// The chooser's lists leave out a crippled candidate (Character vslot 0x360, the crippled flag: <see cref="Bodies.MedicalState.Crawling"/>).
    /// </summary>
    static bool Crippled(CharacterTable table, int c) => table.Cold(c)?.Medical is { Crawling: true };

    /// <summary>
    /// Whether a fighter without a target leaves its fight (docs/game/combat.md "Leaving a fight"). The AI's own fight (<see cref="OwnFight"/>), an
    /// arrest's fight (<see cref="ArrestFight"/>) and an Assault order's (<see cref="AssaultOrderFight"/>) end at once. Any other one by
    /// <c>Task_MeleeAttack</c>'s test (update <c>FUN_14034ca40</c>, <b>Verified</b>): its senses count no enemy (<see cref="SenseBlock.Enemies"/>)
    /// and no threat to its allies (<see cref="SenseBlock.ThreatToAllies"/>), nobody fights it (<see cref="AttackerCount"/>, the engaged list), and
    /// its task target (<see cref="CombatSlot.TaskSlot"/>) is gone or down (dead or knocked out; carried too, engine reading). Engine choice: a task
    /// target its senses hold no entry of counts as gone, so a fighter does not wait for ever on a live target it lost (the entry decays 30 to 120
    /// sense units after it was last sensed); a world without senses never holds it. Engine choice: an enemy in a cage is not counted and a task
    /// target in a cage counts as gone. The original ends such a fight through its goal (an arrest's effect 129 holds once the target is imprisoned), which the
    /// engine's own fights (a joiner's) do not have: left in it, guards stood in combat mode at the cage and turned on the prisoner once it was let
    /// out (#629). A follow row's fight skips the enemy count (<see cref="FollowStep"/>). Reads the last tick's fights and the senses of the last
    /// look.
    /// </summary>
    bool NothingLeft(World world, int i, in CombatSlot s)
    {
        var cold = world.Characters.Cold(i)!;
        if (OwnFight(cold) || ArrestFight(cold) || AssaultOrderFight(cold)) return true;
        if (AttackerCount(world, i) > 0) return false;

        var senses = CharacterFacts.Senses(world, i);
        if (senses is { ThreatToAllies: > 0 }) return false;
        if (senses is not null && senses.Enemies > senses.CagedEnemies && !FollowStep(cold)) return false;

        var table = world.Characters;
        var prev = table.Previous;
        int t = s.TaskSlot;
        if ((uint)t >= (uint)prev.Length || !prev[t].Alive || prev[t].Generation != s.TaskGeneration || _read[t].Down
            || table.Cold(t) is not { Medical.Incapacitated: false, CarriedBy.IsNone: true, IsImprisoned: false })
            return true;

        return senses is null || !senses.Knows(new CharacterId(t, s.TaskGeneration));
    }

    /// <summary>
    /// Whether the fight is the task of the fighter's own goal, which its AI started and will ask again (<see cref="Ai.AiSystem.OwnsFight"/>: an
    /// attack goal's, a protect goal's or Self preservation's), or any fight of a player character but a follow row's (<see cref="FollowStep"/>): an
    /// order's whose pick was given up, Attack All's, a reaction's (left running, it stood by its beaten foe while an enemy it cannot choose was
    /// still sensed, #3552). Such a fight ends as soon as its target choice finds no one, whatever its senses hold: the original's fight without a
    /// choice (<c>CombatClassAI</c> state 9) sets the task system's task-ended flag once no attack animation runs, whatever task it is
    /// (<c>FUN_14060ce30</c> -> <c>FUN_14060cd80</c> -> <c>FUN_14050c730</c>, <b>Verified</b>, the same code in 1.0.65), the goal is cleared and the
    /// next choice plans afresh: the goal's own pick again (which a player character's in-fight 400 clamp does not bound, and which need not be on
    /// the in-fight choice's lists), with the Moving step in front of a target beyond 50 m (<c>AiSystem.ClosesIn</c>; docs/game/combat.md "Leaving a
    /// fight").
    /// </summary>
    static bool OwnFight(CharacterCold cold) =>
        cold.Ai is { } mind && Ai.AiSystem.OwnsFight(cold, mind)
        || cold.IsPlayer && !FollowStep(cold);

    /// <summary>
    /// Whether the fight is the attack step of an arrest (order 240/213, <see cref="Crime.ArrestSystem"/>, or goal 204,
    /// <see cref="Crime.ArrestGoals"/>). Like an AI goal's own fight, the arrest asks it again (or gives up on a lost target) once it ends; left
    /// running without a target, the guard stood still in <see cref="Movement.CharacterTask.Attack"/> until the target's sense entry decayed
    /// (#1957).
    /// </summary>
    static bool ArrestFight(CharacterCold cold) =>
        cold.Running is { Source: Ai.TaskSource.Order, Row: Data.Gameplay.Ai.TaskType.MeleeAttack }
            && cold.OrderQueue.Front is
            {
                Started: true,
                Row: Data.Gameplay.Ai.TaskType.LiftPersonSnatchingAllowedInTownOnly or Data.Gameplay.Ai.TaskType.LiftPersonSnatchingAllowed,
            }
        || cold.Running is { Source: Ai.TaskSource.Goal, Row: Data.Gameplay.Ai.TaskType.MeleeAttack or Data.Gameplay.Ai.TaskType.RangedAttack }
            && cold.Ai is { Goal.Task.Type: Data.Gameplay.Ai.TaskType.HuntBounties };

    /// <summary>
    /// Whether the fight is the step of an NPC's Assault order (101, 248: the dialogue's attack, <see cref="Ai.EngineOrders"/>). The order plans its
    /// fight again on the member its finder picks, or leaves the queue when it picks no one; left running without a target, a speaker whose target
    /// ran out of its sight stood still in <see cref="Movement.CharacterTask.Attack"/> until the target's sense entry decayed (#1970).
    /// </summary>
    static bool AssaultOrderFight(CharacterCold cold) =>
        cold.Running is
        {
            Source: Ai.TaskSource.Order,
            Row: Data.Gameplay.Ai.TaskType.DefeatSquad or Data.Gameplay.Ai.TaskType.DefeatSquadLimitChaseRange,
        };

    /// <summary>
    /// Whether the fight is a step of a follow row (45 Bodyguard, 31 Staying close, 289) for its job or order (<see cref="Ai.FollowDefence"/>). Such a
    /// fight without a target ends on its task target alone (down, gone or no longer sensed), whatever <see cref="SenseBlock.Enemies"/> still counts: the
    /// job pass or order step then resumes the follow and plans the row again, fighting the charge's next attacker or following (docs/game/combat.md
    /// "Leaving a fight").
    /// </summary>
    static bool FollowStep(CharacterCold cold) =>
        cold.Running is { Source: Ai.TaskSource.Job or Ai.TaskSource.Order, Task: Movement.CharacterTask.Attack } run
        && Production.PermaJobs.Follows(run.Row);

    /// <summary>
    /// <c>AI::findAttackerOf</c> (<c>FUN_14099c3b0</c>, <b>Verified</b>) for a character joining <paramref name="subject"/>'s fight: the candidates
    /// of the collector <c>FUN_1405cb150</c> in its order, the subject's engaged list (those fighting it, then the melee alert's entries,
    /// <see cref="AlertedAttackers"/>), its threats list (<see cref="SenseBlock.Threats"/>) and its own target while it fights, the best by <see cref="TargetScore"/> for
    /// <paramref name="looker"/>; for a looker other than the subject only those that reach the subject (<see cref="ReachesSubject"/>),
    /// and never one the looker regards as friendly (slot 126 with the disguise counted, <see cref="CharacterFacts.RegardsFriendly"/>, so none a
    /// hired squad tags TEMP ALLY; the subject's own target also only when either side regards the other as an enemy, slot 125,
    /// <see cref="CharacterFacts.RegardsEnemy(World, Dialogue.SquadMemory?, Meitou.Data.Gameplay.FactionRelations?, int, CharacterCold, int, CharacterCold)"/>:
    /// the squad memory first, so one whose squad picked the fight with the looker's is taken whatever the faction relation). -1 when none. The
    /// finder's sense tests are left out (an attacker is put in the senses of whom it attacks). <paramref name="pending"/>: fights started this tick by
    /// target, counted as attackers of theirs (the AI's serial step).
    /// </summary>
    public int BestAttackerOf(World world, int subject, int looker, IReadOnlyDictionary<int, int>? pending = null)
    {
        var table = world.Characters;
        var prev = table.Previous;
        if ((uint)subject >= (uint)prev.Length || table.Cold(looker) is not { Fighter: { } fighter, Medical: { } medical } cold) return -1;

        var q = new Choice
        {
            Self = looker,
            Kind = TargetChoiceKind.Join,
            Current = -1,
            Cold = cold,

            // findAttackerOf scores with the clamp flag 0 (FUN_14099c3b0, Verified): a player character joins a mate's fight from any distance it senses
            // it at (#1699: a miner 430 away kept working while its squad fought).
            Player = false,
            Prone = medical.Prone,
            Animal = fighter.IsAnimal,
            Protectee = -1,
            Best = -1,
            BestScore = float.NegativeInfinity,
            Pending = pending,
        };

        int generation = prev[subject].Generation;
        int? sparOpponent = world.Players.Sparring.Opponent(subject);
        bool hasSenses = CharacterFacts.Senses(world, looker) is not null;
        bool Joinable(int c, bool checkSenses)
        {
            if (c == sparOpponent) return false;
            if (table.Cold(c) is not { } tc) return false;
            if (looker != subject && !ReachesSubject(world, c, tc, subject)) return false;

            var cId = new CharacterId(c, table.Previous[c].Generation);
            if (checkSenses && hasSenses && !CharacterFacts.Knows(world, looker, cId)
                && (looker == subject || !CharacterFacts.Knows(world, subject, cId)))
                return false;

            if (Relations is null) return true;
            if (CharacterFacts.RegardsFriendly(world, Memory, Relations, table.IdOf(looker), cold, cId, tc, disguise: true)) return false;

            bool targetsSubject = _read[c].TargetSlot == subject && _read[c].TargetGeneration == generation;
            return targetsSubject
                || CharacterFacts.RegardsEnemy(world, Memory, Relations, c, tc, looker, cold, disguise: true)
                || CharacterFacts.RegardsEnemy(world, Memory, Relations, looker, cold, c, tc, disguise: true);
        }

        // The subject's engaged list first (FUN_1405cb150): the fighters it lets close in, then those the melee alert put there.
        foreach (var (_, _, _, a) in _index.AttackersOf(subject))
            if (_read[a].TargetGeneration == generation && Joinable(a, checkSenses: !Listed(in _read[a], in _read[subject])))
                Consider(world, ref q, a, looker != subject);

        for (int k = 0; k < _alerted.Count(subject); k++)
            if (AlertedAt(world, subject, k) is >= 0 and var a && Joinable(a, checkSenses: true))
                Consider(world, ref q, a, looker != subject);

        // Then the subject's threats list (FUN_1405cb150's second list, AI +0x78) as its last look rebuilt it: those whose fight targets it, and the
        // culprits it witnesses as their crime's victim (SenseBlock.Witnessed). Another FUN_1405cb0a0 push is not there: the sense pass clears it
        // before any chooser reads the list (SenseBlock.Pushed).
        if (CharacterFacts.Senses(world, subject) is { } senses)
        {
            foreach (var t in senses.Threats)
                if ((uint)t.Slot < (uint)prev.Length && prev[t.Slot].Generation == t.Generation && Joinable(t.Slot, checkSenses: false))
                    Consider(world, ref q, t.Slot, looker != subject);
        }

        int own = _read[subject].TargetSlot;
        if (own >= 0 && own != looker && (uint)own < (uint)prev.Length && prev[own].Generation == _read[subject].TargetGeneration
            && Joinable(own, checkSenses: true))
            Consider(world, ref q, own, looker != subject);

        return q.Best;
    }

    /// <summary>
    /// <c>findAttackerOf</c>'s reach test for a looker other than the subject (<c>FUN_14099c3b0</c>, <b>Verified</b>): a candidate shooting at a
    /// target that is not down (<c>FUN_1404366b0</c>: its ranged controller active, which manning a turret and the shooting task set) reaches the
    /// subject while the subject is within its gun's range (<c>FUN_140436860</c>, <see cref="ShooterReaches"/>); any other one within
    /// <see cref="RetaliationSystem.ProtectReach"/> of it in 3D. Reads the last tick's state.
    /// </summary>
    bool ReachesSubject(World world, int c, CharacterCold tc, int subject)
    {
        if (ShooterReaches(world, c, tc, subject) is { } shooter) return shooter;

        var gap = world.Characters.Previous[c].Position - world.Characters.Previous[subject].Position;
        return gap.LengthSquared() <= RetaliationSystem.ProtectReach * RetaliationSystem.ProtectReach;
    }

    /// <summary>
    /// Whether the subject is within the gun range of <paramref name="c"/> (<c>FUN_140436860</c>: squared distance under h x range², the height
    /// factor h from the shooter, <see cref="RangedFormulas.InRange"/>) while <paramref name="c"/> shoots at one not down: the turret it mans and its
    /// target, else its crossbow in ranged mode and its fight's target. Null when it shoots at no one.
    /// </summary>
    bool? ShooterReaches(World world, int c, CharacterCold tc, int subject)
    {
        var prev = world.Characters.Previous;
        var to = prev[subject].Position;
        if (tc.Gunning is { } key && _turretManning.TryGet(key, out var turret) && turret.Manned && turret.Gunner == c)
        {
            if (!ShootsAt(world, turret.Target, turret.TargetGeneration)) return null;

            float h = RangedFormulas.HeightFactor(prev[c].Position.Y, to.Y);
            return RangedFormulas.InRange(Vector3.DistanceSquared(prev[c].Position, to), turret.Gun.Gun.Range, h);
        }

        if (!tc.RangedCombatMode || tc.Fighter?.Crossbow is not { } x || !ShootsAt(world, _read[c].TargetSlot, _read[c].TargetGeneration))
            return null;

        var barrel = Barrel(prev[c]);
        var (range, _) = Flight(x, _read[c].LoadedKind);
        return RangedFormulas.InRange(Vector3.DistanceSquared(prev[c].Position, to), range, RangedFormulas.HeightFactor(barrel.Y, to.Y));
    }

    /// <summary>
    /// <c>FUN_1404366b0</c>'s target test: the shot's target (slot and generation) is there and not down.
    /// </summary>
    static bool ShootsAt(World world, int target, int generation)
    {
        var table = world.Characters;
        if (target < 0 || !table.IsAlive(new CharacterId(target, generation))) return false;

        return table.Cold(target) is { } tc && !CharacterFacts.Down(tc);
    }

    /// <summary>
    /// Whether <paramref name="slot"/> (<paramref name="cold"/>) is in ranged combat mode with a living, conscious target
    /// (<c>Character::isInRangedCombatMode</c> <c>FUN_1404366b0</c>, <b>Verified</b>): either manning a turret aimed at a live target or aiming a
    /// crossbow in ranged combat mode at one. Reads the last tick's state; any thread after Schedule.
    /// </summary>
    internal bool IsRangedCombat(World world, int slot, CharacterCold cold)
    {
        if (cold.Gunning is { } key)
            return _turretManning.TryGet(key, out var t) && t.Manned && t.Gunner == slot && ShootsAt(world, t.Target, t.TargetGeneration);

        return cold.RangedCombatMode && (uint)slot < (uint)_read.Length && ShootsAt(world, _read[slot].TargetSlot, _read[slot].TargetGeneration);
    }

    /// <summary>
    /// The crippled flag of the target score (<c>FUN_14059e300</c> :249-252): vslot 0x360 (<c>isCrippled</c>: crawling, or unable to attack,
    /// stand-in) or the maimed test <c>FUN_140644170</c> (<see cref="Bodies.MedicalState.Maimed"/>).
    /// </summary>
    public static bool IsCrippled(CharacterCold c) => c.Medical is { Crawling: true } or { Maimed: true } || c.Fighter is not { CanAttack: true };

    /// <summary>
    /// Scores candidate <paramref name="c"/> for the chooser (<see cref="TargetScore"/>) and keeps it when it beats the best; one down, caged,
    /// carried, of the chooser's faction or squad (but the current target), off its hold post, found unreachable lately or refused by an engagement
    /// filter (<see cref="ICombatEngageFilter"/>) is left out.
    /// </summary>
    void Consider(World world, ref Choice q, int c, bool protect)
    {
        var table = world.Characters;
        var prev = table.Previous;
        int i = q.Self;
        if (c == i || (uint)c >= (uint)prev.Length || !prev[c].Alive || _read[c].Down) return;
        if (table.Cold(c) is not { Medical.Incapacitated: false, IsImprisoned: false, CarriedBy.IsNone: true } tc) return;

        if (world.ResidentLeash.Refuses(world, prev, q.Cold, c)) return;

        // A carried one is dropped by Act's target test. One it found no path to lately is left out (AITaskSytem::isPathImpossible).
        if (PursuitSystem.PathImpossible(q.Cold, new CharacterId(c, prev[c].Generation), world.Tick)) return;

        // The current target is whoever the order named, of any faction.
        if (c != q.Current && (tc.Faction == q.Cold.Faction || q.Cold.SquadId >= 0 && tc.SquadId == q.Cold.SquadId)) return;

        // An ally of another faction is left out unless it is the focused target (orders 5 and 61 are not scored: docs/game/combat.md "Target
        // selection").
        bool focused = q.Picked && c == q.Current;
        if (tc.Faction != q.Cold.Faction && !focused && TargetScore.SparesAlly(Relations, q.Cold, tc)) return;
        if (TargetScore.SparesSlave(q.Cold, tc)) return;
        if (LeaveAlone.Spares(world, new LeaveAlone.Kit(Relations, Memory, this), i, q.Cold, c, tc)) return;
        if (!world.CombatEngageFilters.Allows(world, i, c, EngageKind.Choice, focused, false)) return;

        ref readonly var o = ref _read[c];
        bool downed = tc.Medical is { Crawling: true } || o.AttackTech >= 0;
        if (q.Hold && !Orders.HoldPost(prev[i].Position, q.HoldPoint, prev[c].Position, prev[c].Velocity, prev[c].Yaw, downed, o.TargetSlot >= 0))
            return;

        var candidate = CandidateOf(world, in q, c, tc, protect);
        float? limit = q.Player ? PlayerLimit(world, in q, c) : null;
        float? score = TargetScore.Score(candidate, limit, q.Hold, q.Prone, q.Animal, q.Cold.Manoeuvre);
        if (world.TargetScoreFilters.Pass(world, i, c, q.Kind, candidate, score) is { } kept && kept > q.BestScore)
        {
            q.Best = c;
            q.BestScore = kept;
        }
    }

    /// <summary>
    /// The range of <paramref name="cold"/>'s crossbow and loaded ammunition while the shooting gate holds (<see cref="CanShoot"/>), else 0.
    /// </summary>
    static float ShotRangeOf(in CombatSlot s, CharacterCold cold)
    {
        if (cold.Fighter?.Crossbow is not { } x || !CanShoot(s, cold, x)) return 0;

        return Flight(x, s.LoadedKind).Range;
    }

    /// <summary>
    /// How far a player-faction chooser's in-fight choice reaches for candidate <paramref name="c"/> (<c>FUN_14059e300</c> with the clamp flag,
    /// <b>Verified</b>): <see cref="TargetScore.PlayerRange"/> while it cannot shoot; while it can (<c>FUN_1407f2840</c>), its crossbow's range times
    /// the height factor from its barrel to the candidate (<c>FUN_140436910</c>), so a shooter keeps a target it can hit beyond 400 (#2042: one on
    /// Hold dropped its target 700 away every re-pick and never fired).
    /// </summary>
    static float PlayerLimit(World world, in Choice q, int c)
    {
        if (q.ShotRange <= 0) return TargetScore.PlayerRange;

        var prev = world.Characters.Previous;
        float h = RangedFormulas.HeightFactor(Barrel(prev[q.Self]).Y, prev[c].Position.Y);
        return q.ShotRange * h;
    }

    /// <summary>
    /// The facts the target score weighs of candidate <paramref name="c"/> (<paramref name="tc"/>) for the chooser of <paramref name="q"/>.
    /// </summary>
    TargetCandidate CandidateOf(World world, in Choice q, int c, CharacterCold tc, bool protect)
    {
        ref readonly var o = ref _read[c];
        int attackers = FightersAt(world, c) + (q.Pending is { } pending ? pending.GetValueOrDefault(c) : 0);

        // +10 for one on the AI task's target (the protectee) that does not fight it back, with under two attackers (FUN_14059e300).
        bool guards = (protect || q.Protectee >= 0 && o.TargetSlot == q.Protectee && _read[q.Protectee].TargetSlot != c) && attackers < 2;
        return CandidateOf(world, q.Self, q.Cold, q.Current, c, tc, attackers, guards);
    }

    /// <summary>
    /// The facts of candidate <paramref name="c"/> (<paramref name="tc"/>, fought by <paramref name="attackers"/>) for the chooser
    /// <paramref name="chooser"/> (<paramref name="chooserCold"/>, whose current target is <paramref name="current"/>, -1 none), as a fighter's
    /// choice and a turret's (<see cref="TargetChoiceKind.Turret"/>) give them to the target score filters.
    /// </summary>
    TargetCandidate CandidateOf(World world, int chooser, CharacterCold chooserCold, int current, int c, CharacterCold tc, int attackers,
        bool protect)
    {
        var prev = world.Characters.Previous;
        ref readonly var o = ref _read[c];
        bool rangedCombat = IsRangedCombat(world, c, tc);
        bool fighting = o.TargetSlot >= 0 || rangedCombat;
        float dx = prev[c].Position.X - prev[chooser].Position.X;
        float dz = prev[c].Position.Z - prev[chooser].Position.Z;
        return new TargetCandidate
        {
            Current = c == current,
            ChooserHasTarget = current >= 0,
            Staggered = o.StumbleClip >= 0 && world.Tick < o.StunUntil,
            Attackers = attackers,
            ChooserAttacks = c == current,
            Taunt = Orders.Has(tc, CharacterOrders.Taunt),
            Passive = Orders.Has(tc, CharacterOrders.Passive),
            Protect = protect,
            Distance = MathF.Sqrt(dx * dx + dz * dz),
            Fighting = fighting,
            Gunner = rangedCombat,
            Crippled = IsCrippled(tc),
            Peaceful = !fighting && Relations is { } relations && !AggroSystem.IsEnemy(relations, tc.Faction, chooserCold.Faction),
            GettingUp = CharacterFacts.GettingUp(tc, world.Tick),
        };
    }

    #endregion

    #region Threat and fight counts

    /// <summary>
    /// The fight threat of a character (<c>FUN_14099a190</c> on its <c>CombatClassAI</c>, <b>Verified</b>; docs/game/ai-tasks.md "Combat goals"), the
    /// value the protect finders give an ally or squad mate (143, 15, 288): 0 when it is down; 0.01 when exactly one attacker fights it and someone
    /// else already fights that attacker; else 0.25 n - 0.2 for n attackers (at most 5; none: 0), raised to 0.1 x the threat sum of its senses
    /// (<see cref="SenseBlock.ThreatToMe"/>, <paramref name="senses"/>, its own); and 0.01 at least while it is in a fight. n is its engaged list
    /// (the original's count <c>+0x200</c>, at most 5): the standing fighters whose target it is that are on it (<see cref="OnEngagedList"/>) and
    /// the alerts' entries that do not fight it (<see cref="AlertedNotFighting"/>), so a fighter still walking a path to it counts only once an
    /// alert pushed it (#1744). Engine reading: "someone else fights the attacker" is that attacker's own count above 1 (the original adds its
    /// refused askers, an approximation); Meitou's threat sum adds 1 per threat where the original adds its aggression. As of the last tick; any
    /// thread after Schedule.
    /// </summary>
    public float FightThreat(World world, int slot, SenseBlock? senses)
    {
        var table = world.Characters;
        var prev = table.Previous;
        if ((uint)slot >= (uint)table.HighWater || !prev[slot].Alive || table.Cold(slot) is not { } c) return 0;
        if (CharacterFacts.Down(c) || c.Medical is { Dead: true }) return 0;

        int? sparOpponent = world.Players.Sparring.Opponent(slot);
        int n = 0, only = -1, generation = prev[slot].Generation;
        foreach (var (_, _, _, a) in _index.AttackersOf(slot))
            if (a != sparOpponent && _read[a].TargetGeneration == generation && !_read[a].Down && OnEngagedList(world, slot, a))
            {
                n++;
                only = a;
            }

        n += AlertedNotFighting(world, slot, generation, ref only);
        if (n == 1 && AttackerCount(world, only) > 1) return 0.01f;

        float v = n > 0 ? 0.25f * Math.Min(n, 5) - 0.2f : 0;
        if (senses is not null) v = MathF.Max(v, 0.1f * senses.ThreatToMe);

        return v <= 0 && c.InCombat && sparOpponent is null ? 0.01f : v;
    }

    /// <summary>
    /// Whether fighter <paramref name="a"/>, whose target <paramref name="slot"/> is, is on that one's engaged list: it asked and joined
    /// (<see cref="Listed"/>; a path chaser does not ask), it shoots (a shooter stands on the list while it targets, <see cref="CombatSlot.Ranged"/>),
    /// or an alert pushed it (<see cref="AlertedAttackers"/>). As of the last tick.
    /// </summary>
    bool OnEngagedList(World world, int slot, int a)
    {
        if (Listed(in _read[a], in _read[slot]) || _read[a].Ranged) return true;

        for (int k = 0; k < _alerted.Count(slot); k++)
            if (AlertedAt(world, slot, k) == a) return true;

        return false;
    }

    /// <summary>
    /// The alerts' entries on <paramref name="slot"/>'s engaged list (<see cref="AlertedAttackers"/>) that do not fight it, such as a turret's gunner
    /// or a failed knock-out's attacker: the original's list count (<c>+0x200</c>) holds them beside the askers, which <see cref="FightThreat"/>
    /// counts as fighters. <paramref name="only"/> becomes the last one. As of the last tick.
    /// </summary>
    int AlertedNotFighting(World world, int slot, int generation, ref int only)
    {
        int n = 0;
        for (int k = 0; k < _alerted.Count(slot); k++)
        {
            int a = AlertedAt(world, slot, k);
            bool fights = a >= 0 && _read[a].TargetSlot == slot && _read[a].TargetGeneration == generation;
            if (a < 0 || fights) continue;

            n++;
            only = a;
        }

        return n;
    }

    /// <summary>
    /// How many fight the character in <paramref name="slot"/> (standing fighters whose target it is), as of the last tick; any thread
    /// after Schedule.
    /// </summary>
    public int AttackerCount(World world, int slot)
    {
        int n = 0, generation = world.Characters.Previous[slot].Generation;
        foreach (var (_, _, _, a) in _index.AttackersOf(slot))
            if (_read[a].TargetGeneration == generation && !_read[a].Down) n++;

        return n;
    }

    /// <summary>
    /// Adds to <paramref name="into"/> every character whose fight targets <paramref name="slot"/> as of the last tick. Any thread after Schedule.
    /// </summary>
    internal void AttackersOn(int slot, HashSet<int> into)
    {
        foreach (var (_, _, _, a) in _index.AttackersOf(slot)) into.Add(a);
    }

    /// <summary>
    /// The alerts' push (<c>AI::underMeleeAttack</c> <c>FUN_140999f00</c>, a harpoon's shot handler <c>FUN_140999d50</c> → <c>FUN_140666e20</c>,
    /// <b>Verified</b>): <paramref name="a"/> goes on
    /// <paramref name="t"/>'s engaged list (<see cref="AlertedAttackers"/>) unless it is in as an asker already or the list, the askers that fight
    /// <paramref name="t"/> counted, is full. Serial.
    /// </summary>
    internal void PushAlerted(World world, int t, int a)
    {
        var table = world.Characters;
        if (a == t || (uint)t >= (uint)_read.Length || (uint)a >= (uint)table.HighWater) return;

        var live = Live(world);
        if ((uint)a >= (uint)live.Length) return;

        int askers = 0;
        foreach (var (_, _, _, f) in _index.AttackersOf(t))
        {
            if (f >= live.Length || live[f].TargetSlot != t || !Listed(in live[f], in live[t])) continue;
            if (f == a) return;

            askers++;
        }

        int generation = table.Next[t].Generation;
        bool targeted = live[a].TargetSlot == t && live[a].TargetGeneration == generation;
        _alerted.Push(t, generation, live[t].ListEpoch, table.IdOf(a), targeted, askers, e => !table.TryResolveNext(e.Item1, out _) || LeftList(live, t, generation, e));
    }

    /// <summary>
    /// Whether the alert entry <paramref name="entry"/> on <paramref name="owner"/>'s engaged list (of generation <paramref name="generation"/>) has
    /// left it, judged on <paramref name="slots"/> (its character known to be there): it is down (<c>FUN_140665e00</c>), or it fought the owner when
    /// pushed and fights another now (<c>FUN_140665580</c>).
    /// </summary>
    static bool LeftList(CombatSlot[] slots, int owner, int generation, (CharacterId Attacker, bool Targeted) entry)
    {
        int a = entry.Attacker.Slot;
        if (a >= slots.Length || slots[a].Down) return true;

        return entry.Targeted && !(slots[a].TargetSlot == owner && slots[a].TargetGeneration == generation);
    }

    /// <summary>
    /// Entry <paramref name="k"/> of the alert entries on <paramref name="owner"/>'s engaged list (<see cref="AlertedAttackers"/>) as of the last
    /// tick: the attacker's slot, or -1 when the entry is no longer on the list or has left it (<see cref="LeftList"/>). Any thread after the schedule.
    /// </summary>
    int AlertedAt(World world, int owner, int k)
    {
        var prev = world.Characters.Previous;
        int generation = prev[owner].Generation;
        var entry = _alerted.At(owner, generation, _read[owner].ListEpoch, k);
        var id = entry.Attacker;
        if (id.IsNone || (uint)id.Slot >= (uint)prev.Length || !prev[id.Slot].Alive || prev[id.Slot].Generation != id.Generation) return -1;
        if (LeftList(_read, owner, generation, entry)) return -1;

        return id.Slot;
    }

    #endregion

    #region Alerts and steering

    /// <summary>
    /// Whether attacker <paramref name="a"/> taking <paramref name="t"/> as its target alerts it (<c>AI::underMeleeAttack</c> from the targeting
    /// path, <c>0x140999f42</c>, <b>Verified</b>; docs/game/combat.md "Fight lifecycle and orders"): always, unless the target is the player's, or
    /// the attacker is and the target does not know it in its senses (<see cref="CharacterFacts.Knows"/>); then only when both stand in the same
    /// place (<see cref="SightMap.PlaceOf"/>), on the same floor (<see cref="SameFloorHeight"/>) and with a clear line between their eyes (terrain
    /// and buildings, <see cref="SolidHits"/>). A blow landed by the attacker alerts in any case (the hit path). Reads the last tick's state; any
    /// thread after Schedule.
    /// </summary>
    public bool Alerts(World world, int a, int t)
    {
        var table = world.Characters;
        if (table.Cold(a) is not { } ac || table.Cold(t) is not { } tc) return false;

        bool aware = CharacterFacts.Knows(world, t, table.IdOf(a));
        if (!world.Players.Includes(tc) && !(world.Players.Includes(ac) && !aware)) return true;

        var prev = table.Previous;
        if (world.Sight.PlaceOf(a) != world.Sight.PlaceOf(t)) return false;

        var from = prev[a].Position + new Vector3(0, EyeHeight, 0);
        var seg = prev[t].Position + new Vector3(0, EyeHeight, 0) - from;
        if (world.Sight.Inside(t) && MathF.Abs(seg.Y) > SameFloorHeight) return false;

        // collision still being read counts as a wall
        return SolidHits.Hit(world.Walkability, Buildings, from, seg, RangedTuning.TerrainStep, out _, out bool ready) < 0 && ready;
    }

    /// <summary>
    /// Whether <paramref name="c"/> counts as an enemy of <paramref name="me"/> for the steering's repulsion (its <c>isEnemy</c>, engine reading): by
    /// its enemy test (<c>CharacterFacts.RegardsEnemy</c>: the squads' temporary enemies, else a hostile faction, another faction when there is no
    /// relation table), or fighting <paramref name="me"/>, or fought by it. Last tick's state; any thread after Schedule.
    /// </summary>
    public bool IsEnemyOf(World world, int c, CharacterCold oc, int me, int myFaction)
    {
        var prev = world.Characters.Previous;
        if (_read[c].TargetSlot == me && _read[c].TargetGeneration == prev[me].Generation) return true;
        if (_read[me].TargetSlot == c && _read[me].TargetGeneration == prev[c].Generation) return true;

        if (world.Characters.Cold(me) is { } mc) return CharacterFacts.RegardsEnemy(world, Memory, Relations, c, oc, me, mc, disguise: true);

        return CharacterFacts.RegardsEnemy(Relations, oc.Faction, myFaction);
    }

    /// <summary>
    /// Whether fighter <paramref name="a"/> may steer at <paramref name="t"/> rather than walk a path (<c>CombatClassAI::vfunc_9</c>'s chase test,
    /// docs/game/combat.md "Combat stance"): the same place (<see cref="InPlaceOf"/>) or either side of an open doorway
    /// (<see cref="AcrossOpenDoor"/>), and the navmesh line of sight between them clear (<see cref="IWalkability.LineOfSight"/>, the face walk of
    /// <c>FUN_1403a56e0</c>; <see cref="ClearLine"/>). Last tick's places; any thread after Sight's update.
    /// </summary>
    public bool SteersAt(World world, int a, int t)
    {
        int place = world.Sight.PlaceOf(a);
        bool together = InPlaceOf(world, t, place, world.Sight.LocationOf(a));
        if (!together && !AcrossOpenDoor(world, place, t)) return false;

        var table = world.Characters;
        var prev = table.Previous;
        if (OtherFloor(world, a, prev[a].Position, t, prev[t].Position)) return false;

        float swing = CombatTuning.SwingDistance(SwingReach(in _read[a], table.Cold(a)), table.Cold(a), table.Cold(t));
        return ClearLine(world, prev[a].Position, together, t, prev[t].Position, swing);
    }

    /// <summary>
    /// Whether the navmesh line from <paramref name="from"/> to target <paramref name="t"/> at <paramref name="to"/> is clear
    /// (<see cref="IWalkability.LineOfSight(Vector3, Vector3, float)"/>). For a target with no mesh under it (<see cref="OffMesh"/>) it also is from
    /// any point of the same place (<paramref name="together"/>, <see cref="InPlaceOf"/>) within <paramref name="swing"/> of it, whatever the mesh
    /// between: the original asks no line of a character without a face and counts it clear (<c>FUN_1403a56e0</c>, <b>Verified</b>). Engine choice:
    /// only so near and in the same place, as here the path chase a blocked line keeps is what finds a target out of reach (a slope too steep to
    /// climb, a locked house). A path to a sleeper ends at the hole its bed cuts, where the walker's radius lets it, and a corner of the hole can lie
    /// between.
    /// </summary>
    internal static bool ClearLine(World world, Vector3 from, bool together, int t, Vector3 to, float swing)
    {
        if (world.Walkability.LineOfSight(from, to, swing)) return true;

        return together && Vector3.DistanceSquared(from, to) <= swing * swing && OffMesh(world, t, to);
    }

    /// <summary>
    /// Whether <paramref name="place"/> (<see cref="SightMap.PlaceOf"/>) is where target <paramref name="t"/> is. One in a bed or cage is in its
    /// building with no word on whether it lies on top, so whoever is in <paramref name="location"/> (<see cref="SightMap.LocationOf"/>, the roof
    /// too) is in its place: a bed on a roof terrace is reached there.
    /// </summary>
    internal static bool InPlaceOf(World world, int t, int place, int location) =>
        place == world.Sight.PlaceOf(t) || Held(world, t) && location == world.Sight.LocationOf(t);

    /// <summary>
    /// Whether character <paramref name="t"/> at <paramref name="at"/> has no mesh under it. One in a bed or cage lies where the fixture puts it, so
    /// the mesh beside its hole does not count; any other may stand a little off the edge (<see cref="IWalkability.IsOnSurface"/>).
    /// </summary>
    static bool OffMesh(World world, int t, Vector3 at) => Held(world, t)
        ? !world.Walkability.IsOnSurface(at.X, at.Z, at.Y)
        : !world.Walkability.IsWalkable(at.X, at.Z, at.Y);

    /// <summary>
    /// Whether character <paramref name="t"/> is in a bed or cage (<see cref="CharacterCold.InSomething"/>).
    /// </summary>
    static bool Held(World world, int t) => world.Characters.Cold(t) is { InSomething: not HeldState.None };

    /// <summary>
    /// Whether one of <paramref name="place"/> (<see cref="SightMap.PlaceOf"/>, a fighter's) and the target <paramref name="t"/>'s place is outdoors
    /// and the other inside a building with a door open or broken (<see cref="FixtureRegistry.HasOpenDoor"/>):
    /// the line test then decides, as the original's navmesh line query knows no places (engine reading, #632: a fighter on the step of a bar's
    /// broken door and its foe inside, 8 apart, path-chased each other on paths that ended where they stood and never swung). Across closed doors
    /// it stays a blocked line: the line test does not see doors.
    /// </summary>
    internal static bool AcrossOpenDoor(World world, int place, int t)
    {
        int other = world.Sight.PlaceOf(t);
        if (place < 0 == other < 0) return false;

        return world.Fixtures.HasOpenDoor(world.Sight.PlaceKey(Math.Max(place, other)));
    }

    /// <summary>
    /// Whether fighter <paramref name="cold"/> is on a path chase after <paramref name="t"/> (<see cref="SteerState.ChaseTarget"/>: its line to it was
    /// blocked, or the chase's timer still runs). The original's fight is then in state 11, whose update never reaches the attack start
    /// (<c>FUN_14060d6a0</c>): it neither stands in reach nor swings, so a target across bars or a wall is walked round to, or dropped (#439).
    /// </summary>
    public static bool PathChasing(CharacterCold cold, int t) => cold.Steer is { } steer && steer.ChaseTarget == t;

    /// <summary>
    /// Whether <paramref name="a"/> at <paramref name="from"/> and <paramref name="t"/> at <paramref name="to"/> stand on different floors (engine
    /// reading, #292): either is in or on a building (<see cref="SightMap.Outdoors"/>) and they are over <see cref="SameFloorHeight"/> apart in
    /// height, or one stands on a carrier's closed floor the other is not on. A fighter does not swing through a floor or stop its chase there;
    /// outdoors a ledge is reached by the 3D gap alone
    /// (<see cref="CombatTuning.Gap"/>). Last tick's places; any thread after Sight's update.
    /// </summary>
    public static bool OtherFloor(World world, int a, Vector3 from, int t, Vector3 to) =>
        (!world.Sight.Outdoors(a) || !world.Sight.Outdoors(t)) && MathF.Abs(to.Y - from.Y) > SameFloorHeight || OtherDeck(world, a, t);

    /// <summary>
    /// Meitou: whether one of the two stands on a carrier's closed floor the other is not on (<see cref="Carriers.CarrierPlace"/>): its walls and
    /// floor are between them, as a floor is.
    /// </summary>
    static bool OtherDeck(World world, int a, int t) =>
        (world.Characters.Cold(a)?.Aboard?.Carrier ?? default) != (world.Characters.Cold(t)?.Aboard?.Carrier ?? default);

    /// <summary>
    /// Turns a fighter on a new target: it asks its target again for a place and weighs its techniques afresh. A crossbowman closing in on the old
    /// one has its closing timer set to <see cref="RangedTuning.NewTargetClear"/> (<c>FUN_1404371f0</c>), so the first closing ray to pass stops it.
    /// </summary>
    static void Retarget(ref CombatSlot s, int target, int generation, int now)
    {
        if (s.RangedState == (byte)RangedStates.Closing && (s.TargetSlot != target || s.TargetGeneration != generation))
            s.ClearTime = RangedTuning.NewTargetClear;

        s.TargetSlot = target;
        s.TargetGeneration = generation;
        s.Engaged = false;
        s.Approaching = false;
        s.AskTick = 0;
        s.LastTech = -1;
        s.Picked = s.Picked && target == s.TaskSlot && generation == s.TaskGeneration;
    }

    #endregion
}
