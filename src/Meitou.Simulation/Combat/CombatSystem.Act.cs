using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Combat;

/// <summary>
/// The Act step (parallel, per character): the medical tick, the defence against the blows coming at it, its swing and the blows it sends, and the
/// start of a new attack.
/// </summary>
public sealed partial class CombatSystem
{
    // ------------------------------------------------------------------ act

    #region Gear and ratings

    /// <summary>
    /// Whether the character's Block standing order is active (<c>CharStats::isBlockMode</c> <c>0x1402b2b50</c>, <b>Verified</b>): the Block toggle
    /// is on and the character is standing (<see cref="Orders.Defending"/>).
    /// </summary>
    static bool Blocking(CharacterCold c) => Orders.Defending(c);

    /// <summary>
    /// The guarding state: the fighter's own, or the active Block order (<see cref="Blocking"/>; its tooltip's +20 melee defence;
    /// docs/game/combat.md).
    /// </summary>
    static bool Guarding(CharacterCold c) => c.Fighter!.Guarding || Blocking(c);

    /// <summary>
    /// Whether <paramref name="c"/>'s movement is in the melee fight's mode (<c>CharMovement[+0x378] == 1</c>), its footwork or running at its
    /// target alike: the fight's update sets it every tick in every state but the path chase (<c>FUN_14060d6a0</c> at <c>0x14060d981</c>, states
    /// 10/11 set 0 at <c>0x14060dacd</c>, <b>Verified</b>). Such a target is never led or counted as fleeing. A shooter is not in it
    /// (<see cref="SteerState.Target"/>).
    /// </summary>
    internal static bool InFightMode(CharacterCold? c) => c is { InCombat: true } && SteersToFight(c);

    /// <summary>
    /// The steering's half of <see cref="InFightMode"/>: at somebody, on no path chase. No think, move or act writes it.
    /// </summary>
    static bool SteersToFight(CharacterCold? c) => c is { Steer: { Target: >= 0, ChaseTarget: < 0 } };

    /// <summary>
    /// The weapon's <c>indoors mod</c> (CharStats <c>+0x28</c>) while the fighter is indoors (<see cref="CloseQuarters"/>), else 0
    /// (<c>FUN_1408844c0</c>, <c>FUN_1408862d0</c>; docs/game/combat.md "Indoors"). With fists it is the fists item's (the <c>FISTS</c> record's
    /// 8), and 8 when there is no item at all (<c>FUN_140884370</c>).
    /// </summary>
    static int IndoorsMod(World world, int i, Fighter f) => CloseQuarters(world, i) ? (f.Weapon ?? f.Fists)?.Stats.IndoorsMod ?? 8 : 0;

    /// <summary>
    /// Whether the character in slot <paramref name="i"/> fights indoors: in the indoor volume of a building that is not cavernous
    /// (<see cref="SightMap.InCloseQuarters"/>), or where a code mod closes the place in (<see cref="Weather.IShelterSource"/>). Any thread.
    /// </summary>
    internal static bool CloseQuarters(World world, int i) =>
        world.Sight.InCloseQuarters(i) || world.Shelters.Encloses(world, world.Characters.Previous[i].Position);

    /// <summary>
    /// An attack bonus indoors (<c>FUN_1408844c0</c>): a positive bonus is dropped under a negative modifier, then the modifier is added.
    /// </summary>
    static float IndoorsAttackBonus(float bonus, int mod) => (bonus > 0 && mod < 0 ? 0 : bonus) + mod;

    /// <summary>
    /// A stat as the combat code reads it: the modified stat getter (<see cref="StatGetter.Get"/>, <c>FUN_140884ac0</c>), whose strength and
    /// dexterity are what the packet's and the rates' own readers compute (<c>FUN_140338090</c>, the dexterity reads of <c>FUN_140883a80</c>,
    /// <c>FUN_140883ba0</c>, <c>FUN_140885ce0</c>): dexterity already carries the gear's <c>dexterity mult</c>, and only strength and dexterity take
    /// the stats' scale. Not for a weapon skill in the damage packet (<see cref="WeaponSkillLevel"/>) or toughness (read raw x scale).
    /// </summary>
    internal static float Eff(CharacterCold c, StatsEnumerated stat) => StatGetter.Get(c, stat, unmodified: false);

    /// <summary>
    /// The weapon skill the damage packet reads (CharStats vslot 0x18, <b>Verified</b> disassembly): a person's stored level of the bound weapon's
    /// skill (<c>CharStats</c> <c>+0x1f8</c>, no scale, multiplier or gear factor); an animal's (<c>CharStatsAnimal</c>) martial arts x the stats'
    /// scale.
    /// </summary>
    internal static float WeaponSkillLevel(CharacterCold c, Fighter f) =>
        f.IsAnimal ? c.Stats![StatsEnumerated.MartialArts] * c.Stats.Scale : c.Stats![f.WeaponSkill];

    /// <summary>
    /// The HUD's "Damage:" figure of a melee fighter (the Current Skill line's tooltip) and the stats window's "Martial arts damage"
    /// (<c>FUN_140892120</c>, <c>FUN_1408b1250</c>): the sum of the four terms of its blow (<c>FUN_1408868b0</c> with no target, so no kind or race
    /// multiplier; the gear's damage output applies), unpowered: the fists' for an unarmed fighter, else the weapon's.
    /// </summary>
    internal float HudDamage(World world, int slot, CharacterCold c)
    {
        if (c is not { Fighter: { } f, Stats: not null, Medical: not null }) return 0;
        float str = Eff(c, StatsEnumerated.Strength);
        return (f.Unarmed
            ? DamageFormulas.UnarmedPacket(UnarmedRating(world, slot, c, f), c.Stats.ScaledToughness, str, f.FistsItem,
                TargetKind.None, null, f.DamageOutput, _combat, LimbUnarmedBonus(world, c.Medical))
            : DamageFormulas.Packet(WeaponSkillLevel(c, f), Eff(c, StatsEnumerated.Dexterity), str, f.Weapon!,
                TargetKind.None, null, f.DamageOutput, _combat)).Sum;
    }

    /// <summary>
    /// The HUD's crossbow accuracy (the Current Skill line in ranged mode): the crossbow's deviation at 0 skill, the effective crossbows skill and
    /// the resulting deviation in degrees (<see cref="RangedFormulas.Deviation"/>, as a shot takes it); null without a crossbow.
    /// <paramref name="stat"/>: Crossbows, or Turrets when <see cref="CharacterCold.LastWeaponCategory"/> is 7 (the crossbow's deviation with the
    /// Turrets level).
    /// </summary>
    internal static (float Weapon, float Skill, float Deviation)? HudAccuracy(CharacterCold c, StatsEnumerated stat = StatsEnumerated.Crossbows)
    {
        if (c is not { Fighter.Crossbow: { } x, Stats: not null, Medical: not null }) return null;
        float skill = Eff(c, stat);
        return (x.Stats.AccuracyDeviation, skill, RangedFormulas.Deviation(x.Stats.AccuracyDeviation, skill, Eff(c, StatsEnumerated.Perception)));
    }

    /// <summary>
    /// The worn gear's bonus added to the trained level before the multiplier (<c>FUN_140884ac0</c>): the armour's <c>perception bonus</c> for
    /// perception, else 0.
    /// </summary>
    internal static int GearBonus(CharacterCold c, StatsEnumerated stat) => stat == StatsEnumerated.Perception ? c.Fighter?.PerceptionBonus ?? 0 : 0;

    /// <summary>
    /// The fist rating (<see cref="DamageFormulas.UnarmedRating"/>, <c>FUN_140884e00</c> with its flag set, as every combat caller passes it): the
    /// raw martial arts stat (no injury multiplier), the gear's unarmed bonus with the indoors modifier inside (<see cref="IndoorsAttackBonus"/>),
    /// the dust penalty and the load, times the stats' scale (the owner's slot 0x398). A fist blow's damage, an unarmed fighter's attack rating
    /// (<c>FUN_140884ee0</c>) and its defence rating (<c>FUN_140886290</c>) are this number.
    /// </summary>
    internal static float UnarmedRating(World world, int slot, CharacterCold c, Fighter fighter) =>
        DamageFormulas.UnarmedRating(c.Stats![StatsEnumerated.MartialArts], IndoorsAttackBonus(fighter.UnarmedBonus, IndoorsMod(world, slot, fighter)),
            c.Medical!.DustAttackPenalty, fighter.EncumbranceFactor, c.Stats.Scale);

    /// <summary>
    /// The fitted prosthetics' summed <c>unarmed damage bonus</c> when <see cref="World.LimbUnarmedDamageFix"/> is on, else 0.
    /// </summary>
    internal static float LimbUnarmedBonus(World world, MedicalState medical) =>
        world.LimbUnarmedDamageFix ? medical.UnarmedDamageBonus : 0;

    /// <summary>
    /// The worn gear's factor of a stat for the readers outside the stat getter (the carry rolls): <c>ranged skill mult</c> for crossbows,
    /// <c>asassination mult</c> for assassination, else 1.
    /// </summary>
    internal static float GearFactor(CharacterCold c, StatsEnumerated stat) => stat switch
    {
        StatsEnumerated.Crossbows => c.Fighter?.Factors.Ranged ?? 1,
        StatsEnumerated.Assassination => c.Fighter?.Factors.Assassin ?? 1,
        _ => 1,
    };

    #endregion

    #region Tick timers and play rates

    /// <summary>
    /// The exact ticks a technique's clip takes at <c>anim speed mult</c> x <paramref name="rate"/> clip seconds per second
    /// (<c>SingleAnimation::update</c> advances continuous float time); the clip's length is from the fighter's skeleton (an animal's own,
    /// <see cref="AnimationLengths.For"/>: <c>attack1</c> is 0.77 s on a bonedog and 5 s on a beak thing; a person's with its linked animation files,
    /// <see cref="AnimationLengths.ForPerson"/>).
    /// </summary>
    float ExactTicks(CombatTechnique t, float rate, float dt, CharacterCold cold)
    {
        var lengths = cold.Fighter is { IsAnimal: true } ? _lengths.For(cold.Race?.StringId) : _lengths.ForPerson(cold.Appearance);
        float clip = lengths.Of(t.AnimName);
        if (clip <= 0) clip = CombatTuning.DefaultClipSeconds;
        return MathF.Max(1f, clip / (MathF.Max(t.AnimSpeedMult, 0.1f) * MathF.Max(rate, 0.05f)) / dt);
    }

    /// <summary>
    /// The creature category of the elephant techniques ("elephant type bash" <c>attack1</c>, "elephant type bite" <c>attack2</c>).
    /// </summary>
    const int ElephantCategory = 9;

    /// <summary>
    /// The category a fighter's techniques are picked by: <paramref name="own"/>, or the elephant one for an animal with a drawn weapon while
    /// <see cref="AnimalMovesFix"/> is on.
    /// </summary>
    int MovesCategory(Fighter f, int own) => AnimalMovesFix && f.WeaponDrawn ? ElephantCategory : own;

    /// <summary>
    /// The longest gap (<see cref="CombatTuning.Gap"/>) a swing of the fighter starts at: <see cref="CombatSlot.Reach"/>, and before its first choice
    /// the longest its weapon's techniques reach, so a path that brings it to a first swing does not count as ending short.
    /// </summary>
    internal float SwingReach(in CombatSlot st, CharacterCold? cold)
    {
        if (st.Reach > 0) return st.Reach;
        if (cold?.Fighter is not { } f) return CombatTuning.CloseInGap;

        float longest = TechniqueChooser.LongestReach(_techniques, MovesCategory(f, f.TechniqueCategory), f.WeaponLength);
        return MathF.Max(CombatTuning.CloseInGap, longest);
    }

    /// <summary>
    /// The seconds one swing of an animal's door bash takes (<c>Task_BashDoor</c>, <c>FUN_140887420</c>, <b>Verified</b>): the first attack
    /// technique, in data order, that fits the animal's weapon category (not <c>disabled</c>, no block or dodge) plays at speed 1; its clip's length
    /// from the animal's own skeleton over the technique's <c>anim speed mult</c>. 0 when there is none or the clip is unknown (the caller keeps the
    /// human cycle).
    /// </summary>
    public float AnimalBashSeconds(CharacterCold cold) => AnimalBashTechnique(cold) is { } t
        ? _lengths.For(cold.Race?.StringId).Of(t.AnimName) / MathF.Max(t.AnimSpeedMult, 0.1f)
        : 0;

    /// <summary>
    /// The attack technique an animal swings at a door (<c>FUN_140887420</c>, see <see cref="AnimalBashSeconds"/>); null for a human or when none
    /// fits.
    /// </summary>
    public CombatTechnique? AnimalBashTechnique(CharacterCold cold)
    {
        if (cold.Fighter is not { IsAnimal: true } f) return null;
        foreach (var t in _asWritten)
        {
            if (t.Disabled || t.IsBlock || t.IsDodge || !TechniqueChooser.Fits(t, MovesCategory(f, f.AnimalCategory))) continue;
            return t;
        }

        return null;
    }

    /// <summary>
    /// The playback rate of a technique (docs/game/combat.md "Animation speed", <b>Verified</b>): attacks lerp(t, 0.8, 1.2) x G capped at 1.2, blocks
    /// lerp(t, 0.6, 4) x G capped at 4, with t = 0.01 (0.6 dexterity + 0.4 skill) (attack, or defence with the bonuses); dodges 1. G = (0.5 + 0.5
    /// min(1, e + 0.5) (1 - f)) x the gear's <c>combat speed mult</c>, e the encumbrance factor and f the weapon-weight-over-strength factor of the
    /// strength XP.
    /// </summary>
    float PlayRate(World world, int slot, CharacterCold cold, CombatTechnique tech, bool attack)
    {
        if (!attack && (tech.IsDodge || !tech.IsBlock)) return 1;
        return Rate(world, slot, cold, attack);
    }

    /// <summary>
    /// The attack play rate of a fighter (its <see cref="PlayRate"/> for any attack; CharStats +0x188 in the original), which the chase lead also
    /// reads.
    /// </summary>
    public float AttackRate(World world, int slot, CharacterCold cold) => Rate(world, slot, cold, true);

    /// <summary>
    /// The attack rating (<c>FUN_140884ee0</c>, <b>Verified</b>): unarmed, the fist rating; else the trained melee attack (no injury or hunger
    /// multiplier) plus the gear's attack bonus and the weapon's attack mod with the indoors modifier inside, less the dust penalty, the sum times the
    /// owner's slot 0x398 factor (the stats' scale: 1 for a person, an animal's age).
    /// </summary>
    internal static float AttackRating(World world, int slot, CharacterCold c, Fighter f)
    {
        if (f.Unarmed) return UnarmedRating(world, slot, c, f);

        float bonus = IndoorsAttackBonus(f.AttackBonus + (f.Weapon?.Stats.AttackMod ?? 0), IndoorsMod(world, slot, f)) - c.Medical!.DustAttackPenalty;
        return (c.Stats![StatsEnumerated.MeleeAttack] + bonus) * c.Stats.Scale;
    }

    /// <summary>
    /// The defence rating (<c>FUN_140886290</c> → <c>FUN_140884f50</c>, <b>Verified</b>): unarmed, the fist rating; else the trained melee defence
    /// (no injury or hunger multiplier, no scale) plus the gear's defence bonus, the weapon's defence mod, the indoors modifier inside and, with
    /// <paramref name="guard"/> (the function's flag), 20 when guarding. The block contest's defence (<see cref="DefenceFormulas.Defence"/>) is the
    /// same sum.
    /// </summary>
    internal static float DefenceRating(World world, int slot, CharacterCold c, Fighter f, bool guard = true) =>
        f.Unarmed ? UnarmedRating(world, slot, c, f)
        : c.Stats![StatsEnumerated.MeleeDefence] + f.DefenceBonus + (f.Weapon?.Stats.DefenceMod ?? 0) + IndoorsMod(world, slot, f)
            + (guard && Guarding(c) ? 20 : 0);

    /// <summary>
    /// The attack and block play rates (CharStats <c>+0x188</c> / <c>+0x18c</c>, <c>FUN_1408866b0</c> → <c>FUN_140883a80</c>,
    /// <b>Verified</b>): from dexterity and the <see cref="AttackRating"/> or <see cref="DefenceRating"/>; both x 0.8 while swimming
    /// (water state 3, <c>FUN_1405c7fd0</c>).
    /// </summary>
    float Rate(World world, int slot, CharacterCold cold, bool attack)
    {
        var fighter = cold.Fighter!;
        float weight = fighter.Unarmed ? 0 : fighter.Weapon!.Stats.CombatWeight;
        float diffMax = _constants.WeightStrengthDiffMax > 0 ? _constants.WeightStrengthDiffMax : 1;
        float raw = _xp.WeaponWeightStrengthFactor(weight, cold.Stats![StatsEnumerated.Strength] * cold.Stats.Scale,
            cold.Medical!.StatMultiplier(StatsEnumerated.Strength));
        float f = Math.Clamp(raw / diffMax, 0, 1);
        float g = (0.5f + 0.5f * MathF.Min(1, fighter.EncumbranceFactor + 0.5f) * (1 - f)) * fighter.CombatSpeed;
        float dex = Eff(cold, StatsEnumerated.Dexterity);
        float skill = attack ? AttackRating(world, slot, cold, fighter) : DefenceRating(world, slot, cold, fighter);
        float t = 0.01f * (0.6f * dex + 0.4f * skill);
        float swim = cold.WaterState == 3 ? 0.8f : 1;
        float capped = attack
            ? MathF.Min(1.2f, WeaponStats.Lerp(t, 0.8f, 1.2f) * g)
            : MathF.Min(4f, WeaponStats.Lerp(t, 0.6f, 4f) * g);
        float rate = swim * capped;
        return Filtered(world, slot, attack ? CombatSpeedKind.Attack : CombatSpeedKind.Block, rate);
    }

    /// <summary>
    /// The rate after the code mods' combat speed filters (<see cref="ICombatSpeedFilter"/>); as it is without one. Any thread.
    /// </summary>
    internal static float Filtered(World world, int slot, CombatSpeedKind kind, float rate)
    {
        if (!world.CombatSpeedFilters.Active) return rate;

        return world.CombatSpeedFilters.Pass(world, world.Characters.IdOf(slot), kind, rate);
    }

    #endregion

    #region Per-tick act

    /// <summary>
    /// Each character's fight as its body step left it, or as it stands when it takes no step this tick (<see cref="BeforeAct"/>): what
    /// <see cref="Act"/> reads of another character's fight, which that one's own Act may end meanwhile
    /// (<see cref="EndFight(CharacterTable, int, ref CombatSlot, long)"/>). False for an empty slot. Derived each tick, not hashed.
    /// </summary>
    bool[] _inFight = [];

    /// <summary>
    /// Step 1 of a fighter's update, the body (bleeding, healing, waking, the arms, getting up, the fight's end on going down), for every character
    /// before any of them decides (<see cref="Act"/>): the decisions read these of their targets and candidates, so they must not depend on which
    /// partition ran first.
    /// </summary>
    public void BeforeAct(World world, Partition part)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var next = table.Next;
        int now = (int)world.Tick;
        float dt = world.TickSeconds;
        List<MedicalEvent>? events = null;
        for (int i = part.Start; i < part.End; i++)
        {
            if (!prev[i].Alive)
            {
                _inFight[i] = false;
                continue;
            }

            // the far cadence: a skipped fighter's tick timers run on, it acts on them at its step; its fight is read as it stands
            var cold = table.Cold(i)!;
            if (!prev[i].Dormant && world.Steps(i)) Body(world, i, cold, ref _write[i], now, dt, ref events);
            _inFight[i] = cold.InCombat;
        }
    }

    /// <summary>
    /// A fighter's body step (<see cref="BeforeAct"/>): the medical tick, the arms, the weapon put away out of a fight, waking and getting up, and
    /// the fight's end on going down.
    /// </summary>
    void Body(World world, int i, CharacterCold cold, ref CombatSlot s, int now, float dt, ref List<MedicalEvent>? events)
    {
        if (cold.Fighter is null || cold.Stats is null || cold.Medical is null || cold.Race is null) return;
        var table = world.Characters;
        var prev = table.Previous;
        var next = table.Next;

        // 1. The body: bleeding, healing, waking.
        if (Settings.TickMedical)
        {
            events ??= [];
            events.Clear();
            Bodies.HealthObservers.Before(world, i);
            cold.Medical.Tick(dt, MakeContext(world, i, cold), events);
            Bodies.HealthObservers.After(world, i, Bodies.HealthChangeKind.Body);
        }

        FollowArms(world, i, cold, ref s);

        // A player's character out of a fight keeps its weapon out while it walks or follows on an order, or bashes a door (the bash rows need it in
        // hand); idle or at work it sheathes (Idleness and the jobs need it away), but at a training dummy it holds what the dummy's start gave it
        // (ProductionSystem.HoldForTraining).
        if (cold.IsPlayer && !cold.InCombat && cold.DrawnWeapon != WeaponKinds.None && cold.Bashing is null
            && cold.Running is not { Row: Data.Gameplay.Ai.TaskType.UseTrainingDummy }
            && next[i].Task is not ((byte)CharacterTask.GoTo or (byte)CharacterTask.Follow or (byte)CharacterTask.Attack))
            cold.DrawnWeapon = WeaponKinds.None;

        WakeUp(world, i, cold, ref s, now, dt);

        // The leg back up (posture 2 to 0, not a waking): the posture setter queues the get-up task 65 (FUN_1405c7e20), which stands the character
        // through its get-up clip (a person's `standing up 3`) with no bone blend (no ragdoll to leave: FUN_140334a20), holding it like a waker.
        // One kneeling at a treatment stays at it instead (AtTreatment): in the original a crippled character treating itself went on kneeling until
        // the leg was fully bandaged and stood only then (Observed, original 1.0.68, docs/game/ai-tasks.md "Medic jobs", Fixing Legs). The get-up's
        // hold would stop the treatment (FirstAidSystem.Act) while the untreated damage pulls the leg back under the knock-out point, which knocks
        // it out again.
        bool crawling = cold.Medical.Crawling;
        bool atTreatment = FirstAid.FirstAidSystem.AtTreatment(cold, (CharacterTask)next[i].Task);
        bool stood = s.Crawl && !crawling && !atTreatment && !s.Down && !cold.Medical.Incapacitated && !cold.Medical.Prone && cold.CarriedBy.IsNone;
        bool rises = stood && cold.GetUpWait == GetUpWait.None;
        if (rises)
        {
            cold.BodyEvents |= BodyEvents.StoodUp;
            BodyOrders.NoteEvent();
        }

        // One a standing order stood has its 65 queued and gets up when that starts, unless an order cleared it since (BodyOrders.StandByOrder). The
        // tick it stood on only shows the posture, so the animation has seen the wait.
        if (!stood && cold.GetUpWait == GetUpWait.Due)
        {
            cold.GetUpWait = GetUpWait.None;
            rises = !cold.Medical.Incapacitated && !cold.Medical.Prone && cold.CarriedBy.IsNone && Combat.BodyOrders.QueuesGetUp(cold);
        }
        float standClip = rises ? GetUpSeconds(world, i, cold, now) : 0;
        if (standClip > 0)
        {
            cold.GettingUpUntil = now + (int)MathF.Ceiling(standClip / dt);
            cold.StaggeredUntil = Math.Max(cold.StaggeredUntil, cold.GettingUpUntil);
            if (Orders.Has(cold, CharacterOrders.Hold)) cold.HoldPoint = prev[i].Position;
        }
        s.Crawl = crawling || cold.Medical.StayingLow;   // any posture above 0: the setter queues task 65 whenever it returns to 0 (FUN_1405c7e20)

        Lie(cold, BodyOrders);
        s.Down = cold.Medical.Incapacitated;
        if (s.Down)
        {
            cold.GetUpWait = GetUpWait.None;
            cold.GettingUpUntil = 0;
            cold.StaggeredUntil = 0;
            s.AttackTech = -1;
            s.NextBlow = 0;
            s.ReactTech = -1;
            s.ClearHeldBlock();
            s.TargetSlot = -1;
            s.Engaged = false;
            s.Picked = false;
            if (cold.InCombat) EndFight(table, i, ref s, world.Tick);
            return;
        }
        if (CharacterFacts.GettingUp(cold, now))
        {
            s.AttackTech = -1;
            s.NextBlow = 0;
            s.ReactTech = -1;
            s.ClearHeldBlock();
        }
    }

    /// <summary>
    /// Going down (knocked out or dead, whichever phase did it) turns the whole-body ragdoll on, whose setter wipes the orders (<c>FUN_1405d0db0</c>):
    /// the serial <see cref="BodyOrders"/> pass does it. <see cref="BodyEvents.Lying"/> remembers the body step's last look.
    /// </summary>
    static void Lie(CharacterCold cold, BodyOrders bodyOrders)
    {
        bool down = cold.Medical!.Incapacitated;
        bool lay = (cold.BodyEvents & BodyEvents.Lying) != 0;
        if (down && !lay)
        {
            cold.BodyEvents = BodyEvents.Downed | BodyEvents.Lying;
            bodyOrders.NoteEvent();
        }
        else if (!down && lay) cold.BodyEvents &= ~BodyEvents.Lying;
    }

    /// <summary>
    /// The weapon in hand follows the arms (docs/game/combat.md "Arms"): losing one puts the weapon away and the fight goes on with what the arms
    /// still allow. In a melee it follows the place too: indoors the hip weapon with the better <c>indoors mod</c> takes over, outdoors the back one
    /// again (docs/game/combat.md "Indoors").
    /// </summary>
    void FollowArms(World world, int i, CharacterCold cold, ref CombatSlot s)
    {
        // Engine choice: a swing or a block ends with the weapon it began with. After a fight the weapon still out stays the one in hand until it is
        // put away; a door bash or a training dummy takes the usual one.
        bool kept = cold.InCombat
            ? s.AttackTech >= 0 || s.ReactTech >= 0
            : cold.DrawnWeapon != WeaponKinds.None && cold.Bashing is null
                && cold.Running is not { Row: Data.Gameplay.Ai.TaskType.UseTrainingDummy };
        bool indoors = kept ? cold.Fighter!.FightsIndoors : cold.InCombat && !s.Ranged && CloseQuarters(world, i);
        if (cold.Fighter!.SetHands(cold.Medical!.ArmWorks(left: false), cold.Medical.ArmWorks(left: true), indoors))
        {
            // The weapon put away ends the block it was held in (FUN_1405cc230 sheathes it on an arm's change); a dodge needs no weapon.
            if (s.ReactTech >= 0 && !cold.Fighter.CanBlock && !_techniques[s.ReactTech].IsDodge) s.ReactTech = -1;
            if (!cold.Fighter.CanBlock) s.ClearHeldBlock();
            if (cold.InCombat && !s.Ranged) cold.DrawnWeapon = MeleeDrawn(cold.Fighter);
            // a weapon out on a walk follows the arms too
            else if (!cold.InCombat && cold.DrawnWeapon != WeaponKinds.None
                && cold.DrawnWeapon != HandHold.OfCategory((int)WeaponCategory.Bow).Weapon)
                cold.DrawnWeapon = MeleeDrawn(cold.Fighter);
        }
    }

    /// <summary>
    /// Waking: staying low or standing, the forced crawl's end, and the hold while it gets up.
    /// </summary>
    void WakeUp(World world, int i, CharacterCold cold, ref CombatSlot s, int now, float dt)
    {
        var table = world.Characters;
        var prev = table.Previous;

        // Waking while sneaking it stays low (posture 1, docs/game/ragdolls.md "Staying low"); otherwise it stands, as an animal always does (the
        // wake branch computes no posture for one, FUN_1405d00b0): staying low would leave it only the crippled repertoire, without the animals' own
        // Staying close 289. The serial pass gives the wake order (BodyOrders).
        if (s.Down && !cold.Medical!.Incapacitated)
        {
            cold.Medical.StayingLow = !CharacterFacts.Animal(cold) && (cold.Medical.WokenLow ?? Orders.Has(cold, CharacterOrders.Sneak));
            cold.Medical.WokenLow = null;
            cold.BodyEvents |= BodyEvents.Woke;
            BodyOrders.NoteEvent();
        }

        // A leg down replaces it with the forced crawl (posture 2), which ends standing.
        if (cold.Medical!.Crawling) cold.Medical.StayingLow = false;

        // Waking: it gets up (Task_GetUp, docs/game/ragdolls.md "Getting up"), less wanted as a target and left alone by a hit while its fight is
        // off. Standing up takes the clip's played length, after the bone blend when it wakes out of a whole-body ragdoll; one staying low or
        // crawling (posture above 0) is held only for that blend, else not at all (FUN_140334a20). One carried or in a bed plays no get-up clip
        // (AnimationSystem), so it is held for none either. Without a clip (an animal with no idle) the task ends at its start and holds nothing.
        float clip = s.Down && !cold.Medical.Incapacitated ? GetUpSeconds(world, i, cold, now) : 0;
        if (clip > 0)
        {
            bool whole = world.SystemOf<Ragdolls.RagdollSystem>()?.WasWhole(table.IdOf(i)) == true;
            float hold = cold.Medical.StayingLow || cold.Medical.Crawling
                ? whole ? Ragdolls.RagdollSystem.GetUpBlend : 0
                : CharacterFacts.PlaysGetUp(cold) ? clip + (whole ? Ragdolls.RagdollSystem.GetUpBlend : 0) : 0;

            // It neither walks, works nor fights until then (Task_GetUp holds the character).
            if (hold > 0)
            {
                cold.GettingUpUntil = now + (int)MathF.Ceiling(hold / dt);
                cold.StaggeredUntil = Math.Max(cold.StaggeredUntil, cold.GettingUpUntil);
            }

            // The get-up's start puts the Hold point where it wakes (FUN_14033ca10).
            if (Orders.Has(cold, CharacterOrders.Hold)) cold.HoldPoint = prev[i].Position;
        }
    }

    /// <summary>
    /// The played seconds of the character's get-up clip, which <c>Task_GetUp</c>'s start takes from the animation class (<c>FUN_14033ca10</c>, its
    /// slot <c>+0xd8</c>): a person's <see cref="GetUpClipSeconds"/>, an animal's from one of its own idles (<see cref="AnimalGetUpSeconds"/>), drawn
    /// with a roll keyed by the character and the tick.
    /// </summary>
    float GetUpSeconds(World world, int i, CharacterCold cold, int now)
    {
        if (AnimalGetUpSeconds is not { } animal) return GetUpClipSeconds;

        ulong roll = Rng.Hash(world.Seed, Rng.Key(world.Characters.IdOf(i)), RngPurpose.Animation, (ulong)now);
        return animal(cold, Rng.Float(roll)) ?? GetUpClipSeconds;
    }

    /// <summary>
    /// Step 2 onward of each fighter's update in the partition (<see cref="ActOne"/>), after the body step (<see cref="BeforeAct"/>).
    /// </summary>
    public void Act(World world, Partition part, EffectBuffer effects)
    {
        var table = world.Characters;
        int now = (int)world.Tick;
        float dt = world.TickSeconds;
        var refusal = JoinRefusal.None;
        foreach (int i in world.Awake(part))
        {
            var cold = table.Cold(i)!;
            if (cold.Fighter is null || cold.Stats is null || cold.Medical is null || cold.Race is null) continue;
            ActOne(world, i, cold, ref _write[i], now, dt, effects, ref refusal);
        }
    }

    /// <summary>
    /// One fighter's decisions this tick: a hit reaction it may break out of, the target, the crossbow or melee mode, the swing in progress and
    /// what it does next.
    /// </summary>
    void ActOne(World world, int i, CharacterCold cold, ref CombatSlot s, int now, float dt, EffectBuffer effects, ref JoinRefusal refusal)
    {
        // Walking in to swing lasts only while each tick takes it up again: whatever ends the tick early (a stumble, the crossbow) ends it.
        bool approaching = s.Approaching;
        var walksAt = new CharacterId(s.TargetSlot, s.TargetGeneration);
        s.Approaching = false;

        // Down or getting up (the body step, BeforeAct): it neither fights nor defends.
        if (s.Down || CharacterFacts.GettingUp(cold, now)) return;
        ulong key = Rng.Key(world.Characters.IdOf(i));

        if (Helpless(world, i, ref s, cold, key, now, dt, effects)) return;
        if (SwimStopped(world, i, ref s, cold)) return;

        bool fighting = ReviewTarget(world, i, ref s, cold, now, approaching);
        approaching &= fighting && walksAt == new CharacterId(s.TargetSlot, s.TargetGeneration);

        // 3b. A crossbowman fights with the crossbow or the melee weapon; with the crossbow the ranged task runs with the melee fight off
        // (Task_RangedAttack never calls CombatClass::go, so the shooter neither defends nor dodges while shooting).
        ChooseMode(world, i, ref s, cold, fighting);
        if (s.Ranged)
        {
            // its timers are seconds: a far character's step covers several ticks
            TickRanged(world, i, ref s, cold, effects, now, world.StepSeconds(i));
            return;
        }

        // 4. The reaction and the attack in progress.
        float incoming = Incoming(world, i, now, out int yielder);
        bool skipWait = yielder >= 0 && incoming < 0 && (!s.Picked || yielder == s.TaskSlot);
        EndReaction(world, i, ref s, now, dt, skipWait);
        fighting = TurnOnYielder(world, ref s, cold, now, yielder, fighting, approaching);
        bool aborted = SwingOn(world, i, ref s, cold, now, incoming, fighting, effects);
        SwingEnd(ref s, now, dt);
        if (approaching && LosesApproach(world, i, ref s, now)) (approaching, aborted) = (false, true);

        // One that decides or circles and is asked by the winner of the contest is told to defend (its plan 1, FUN_140666a30: deadTimer = 0.2 s).
        else if (fighting && !approaching && !s.Attacking && s.ReactTech < 0 && now >= Math.Max(s.PauseUntil, s.AskTick)
            && AskedAndLost(world, i, now) >= 0)
            WaitAsDefender(world, ref s, now);

        Decide(world, i, ref s, cold, key, now, dt, effects, fighting, aborted, approaching, incoming, ref refusal);
    }

    /// <summary>
    /// Step 2: helpless in a hit reaction until its clip ends; every BreakOutSeconds of it the character may break out (the original's
    /// +0x124, FUN_1406085e0): a roll of its unarmed dodge chance against the strongest fighter swinging at it at 10 to 99 per cent of the
    /// swing; on success the stumble ends in a stumble-dodge row.
    /// True while it stays helpless (the fighter does nothing else this tick).
    /// </summary>
    bool Helpless(World world, int i, ref CombatSlot s, CharacterCold cold, ulong key, int now, float dt, EffectBuffer effects)
    {
        if (now < s.StunUntil)
        {
            s.AttackTech = -1;
            s.NextBlow = 0;
            int every = Math.Max(1, (int)MathF.Round(CombatTuning.BreakOutSeconds / dt));
            bool chance = s.StumbleClip >= 0 && now > s.StumbleStart && now >= s.BreakOutTick;
            s.ReactTech = -1;   // a hit reaction ends the defence
            if (chance && s.ReactTech < 0 && !s.Ranged && (s.TargetSlot >= 0 || cold.InCombat))
            {
                // Due, the timer stays out until a swing is in the window, then rolls on that tick; a failed roll starts it again
                // (FUN_1406085e0). A won roll clears +0x14c and starts a stumble-dodge (FUN_1406085e0 -> state 3 -> FUN_140609290): only when a dodge
                // starts does the stumble clip end; otherwise it stays stumbling in defend-wait and re-arms BreakOutTick.
                if (BreaksOut(world, i, cold, key, now, out bool rolled, out float against, out int againstSlot))
                {
                    s.DefendReadyTick = Math.Min(s.DefendReadyTick, now);
                    React(world, i, ref s, cold, key, now, dt, effects, stumbling: true);
                    if (s.ReactTech >= 0)
                    {
                        s.StunUntil = now;
                        s.StumbleClip = -1;
                    }
                    else
                    {
                        s.BreakOutTick = now + every;
                        WaitToAsk(world, ref s, now);
                        return true;
                    }
                }
                else if (rolled)
                {
                    s.BreakOutTick = now + every;
                    // a failed break-out trains dodge (FUN_1406085e0); arg carries attacker slot + 1 so sparring XP scales
                    effects.Emit(i, i, DodgeXpEffect, 0, new Vector3(against, 0, 0), againstSlot + 1);
                }
            }
            if (now < s.StunUntil) return true;
        }

        return false;
    }

    /// <summary>
    /// The melee rows' swim tests (docs/game/ai-tasks.md "Melee row gates", <b>Verified</b>): rows 4, 5 and 61 need their target out of deep water
    /// (state 140), row 4, a fight that is not the player's pick, also the fighter itself unless it is held in a bed or cage (state 139); an
    /// animal's row 227 has neither. A <paramref name="target"/> that is none (gone) passes (state 140 is false for a hand that resolves to nothing).
    /// </summary>
    internal static bool SwimBarred(CharacterCold me, CharacterCold? target, bool focused)
    {
        if (me.Fighter?.IsAnimal == true) return false;
        if (target is { WaterState: 3 }) return true;

        return !focused && me is { WaterState: 3, InSomething: Simulation.Locks.HeldState.None };
    }

    /// <summary>
    /// The plan step ends a fight whose row can no longer run (<c>FUN_14050d970</c> over <c>FUN_14060f940</c>; rows 4, 5 and 61 leave the hours
    /// flag +0x16 clear), reading list B against the task's own target: <see cref="SwimBarred"/> with <see cref="CombatSlot.TaskSlot"/>. True when
    /// it ended the fight. A player's attack order is only sent to the decision step, whose order queue ends it and keeps the order waiting
    /// (<c>IOrderOwner.StillHolds</c>; the step does not re-check a fighter's order on its own).
    /// </summary>
    bool SwimStopped(World world, int i, ref CombatSlot s, CharacterCold cold)
    {
        var table = world.Characters;
        if (!cold.InCombat) return false;

        bool order = cold.Running is { Source: Ai.TaskSource.Order };
        var target = s.TaskSlot >= 0 && table.TryResolveNext(new CharacterId(s.TaskSlot, s.TaskGeneration), out int t) ? table.Cold(t) : null;
        // An order's fight goes on while only the fighter itself swims (FightSwimBarred).
        if (!SwimBarred(cold, target, s.Picked || order)) return false;

        if (order)
        {
            Ai.DecisionSystem.Request(cold);
            return false;
        }

        s.AttackTech = -1;
        s.NextBlow = 0;
        s.ReactTech = -1;
        s.ClearHeldBlock();
        s.TargetSlot = -1;
        s.Engaged = false;
        s.Picked = false;
        EndFight(table, i, ref s, world.Tick);
        return true;
    }

    /// <summary>
    /// Step 3, the target: dropped when down or gone, chosen again on the pick timer or with none while in the fight. True when the fighter has a
    /// target after it.
    /// </summary>
    bool ReviewTarget(World world, int i, ref CombatSlot s, CharacterCold cold, int now, bool approaching)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var next = table.Next;

        // 3. The target.
        // A target down or gone is dropped (state 4, re-decide): the fight ends at once when it was the task's own target (CombatClassAI update
        // FUN_14060d6a0, refocus read as clear), else the fighter chooses again at once and, with nobody to choose, fights on without a target
        // until nothing is left (NothingLeft). While deciding, it chooses again every PickSeconds, unless the target is the player's pick (a
        // focused order returns its target without scoring). A target caged or carried is dropped the same way, the player's pick too
        // (FUN_14060d6a0: down, dead, ragdolled or carried; imprisoned unless the fighter itself stumbles, which skips this step).
        bool fighting = s.TargetSlot >= 0;

        // The target's fight ended since it let this one close in: its engaged list was emptied (FUN_1406659b0 mode 2), the fighter keeps its
        // target and asks again below.
        if (s.Engaged && fighting && (uint)s.TargetSlot < (uint)prev.Length && !Listed(in s, in _read[s.TargetSlot])) s.Engaged = false;

        bool focusedDown = s.Picked && !ValidTarget(table, prev, s.TaskSlot, s.TaskGeneration);
        if (fighting && (focusedDown || !ValidTarget(table, prev, s.TargetSlot, s.TargetGeneration))
            && !FinishingSwing(in s, prev, now))
        {
            s.AttackTech = -1;
            s.NextBlow = 0;
            s.ReactTech = -1;
            // Only a focused fight (the player's pick, rows 5 and 61) ends with its target: its start stores the target in CombatClassAI +0x2c8 and
            // clears refocus +0x2e8. Every other fight (rows 4, 13, 16, 227) starts with refocus set and no stored target, so a target down
            // leaves it deciding (state 4) and it picks the next one (FUN_14060d6a0, FUN_1406681e0, FUN_1403341f0, Verified); only the nothing-left
            // test ends it.
            bool task = focusedDown || s.Picked && s.TargetSlot == s.TaskSlot && s.TargetGeneration == s.TaskGeneration;
            int pick = task ? -1 : ChooseTarget(world, i, s, cold);
            s.PickTick = now + PickTicks(world, cold);
            if (pick >= 0)
            {
                Retarget(ref s, pick, prev[pick].Generation, now);
                next[i].TaskTime = 0;
            }   // its path is asked for at once, not after the wait the last target's failure set (PursuitSystem)
            else
            {
                fighting = false;
                s.TargetSlot = -1;
                s.Picked = false;
                if (task || NothingLeft(world, i, in s)) EndFight(table, i, ref s, world.Tick);
            }
        }

        // The periodic pick runs in the deciding state, outside a path chase (FUN_14060d6a0). A failed path still asks for a new target.
        else if (fighting && CanRepick(world, i, in s, cold, now, approaching))
        {
            int pick = ChooseTarget(world, i, s, cold);
            s.PickTick = now + PickTicks(world, cold);
            if (pick >= 0 && pick != s.TargetSlot)
            {
                Retarget(ref s, pick, prev[pick].Generation, now);
                next[i].TaskTime = 0;
            }
            else if (pick < 0)
            {
                // Nobody qualifies, not even the current target (a holder's that left its area, a player's beyond 400): the chooser has no target
                // (state 9).
                fighting = false;
                s.TargetSlot = -1;
                if (NothingLeft(world, i, in s)) EndFight(table, i, ref s, world.Tick);
            }
        }

        // In the fight without a target: it chooses again every PickSeconds and leaves the fight once nothing is left.
        else if (!fighting && cold.InCombat && now >= s.PickTick && s.AttackTech < 0 && s.ReactTech < 0)
        {
            int pick = ChooseTarget(world, i, s, cold);
            s.PickTick = now + PickTicks(world, cold);
            if (pick >= 0)
            {
                Retarget(ref s, pick, prev[pick].Generation, now);
                next[i].TaskTime = 0;
                fighting = true;
            }
            else if (NothingLeft(world, i, in s)) EndFight(table, i, ref s, world.Tick);
        }

        return fighting;
    }

    /// <summary>
    /// Whether <paramref name="slot"/> (<paramref name="generation"/>) is still a valid fight target: alive, standing, and neither imprisoned,
    /// carried nor incapacitated.
    /// </summary>
    bool ValidTarget(CharacterTable table, ReadOnlySpan<CharacterHot> prev, int slot, int generation) =>
        (uint)slot < (uint)prev.Length && prev[slot].Alive && prev[slot].Generation == generation && !_read[slot].Down
        && table.Cold(slot) is { IsImprisoned: false, CarriedBy.IsNone: true, Medical.Incapacitated: false };

    /// <summary>
    /// Whether the fighter can choose another target. A melee path chase keeps its target until the path fails; a focused order keeps its pick in
    /// <see cref="ChooseTarget"/> while advancing <see cref="CombatSlot.PickTick"/> on its normal cadence so a temporary turn onto a blocker or
    /// yielder reverts at the next pick (<c>CombatClassAI::chooseAttackTarget</c> <c>FUN_140666ee0</c>). A basher (<see cref="CharacterCold.Bashing"/>)
    /// keeps it too: its bash is a step of the attack's plan ahead of the melee task (Task_BashDoor before Task_MeleeAttack, docs/game/locks.md
    /// "Gates"), whose in-fight chooser does not run until the gate or door is through (<b>Verified</b>: only Task_MeleeAttack's update
    /// <c>FUN_14034ca40</c> runs the fight's, <c>FUN_14060cc50</c> to <c>FUN_14060d6a0</c>, which holds every call of the chooser
    /// <c>FUN_140666ee0</c>). One between two bashes, stopped by somebody in its way, keeps it as well (<see cref="PursuitSystem.BashesFirst"/>):
    /// the target behind the door need not be sensed any more. So does one <paramref name="approaching"/> to swing or told to defend
    /// (<see cref="CombatSlot.AskTick"/>): the chooser runs in the deciding state and state 5 only (FUN_14060c8b0, FUN_1402b3180).
    /// </summary>
    bool CanRepick(World world, int i, in CombatSlot s, CharacterCold cold, int now, bool approaching)
    {
        if (now < s.PickTick || s.AttackTech >= 0 || s.ReactTech >= 0 || cold.Bashing is not null) return false;
        if (PursuitSystem.PathImpossible(cold, new CharacterId(s.TargetSlot, s.TargetGeneration), now)) return true;
        if (approaching || now < s.AskTick || !s.Ranged && PathChasing(cold, s.TargetSlot)) return false;

        return !PursuitSystem.BashesFirst(world, this, cold, in s, i, s.TargetSlot);
    }

    /// <summary>
    /// Turns the fighter on the one that yielded the initiative to it; true when it has a target after it.
    /// </summary>
    bool TurnOnYielder(World world, ref CombatSlot s, CharacterCold cold, int now, int yielder, bool fighting, bool approaching)
    {
        var prev = world.Characters.Previous;

        // One that lost the initiative roll to it: it turns on that one (FUN_140666a30 sets the winner to attack the asker), unless it swings at
        // (walking in to it too) or defends against the one it fights: then the asker is only refused (Verified, FUN_140666a30 reaches the turn
        // FUN_140665650 only without a current opponent, in the wait after a swing, or in a state other than attacking or defending). A focused
        // fighter turns temporarily too while keeping Picked/TaskSlot (+0x2c8) so its next pick returns to the focused target. One whose fight task
        // does not run is never turned (its first test, +0x130, Verified): a body taken on a shoulder the tick after the roll had left its fight and
        // went on swinging from there (#3588).
        bool busy = fighting && (approaching || s.AttackTech >= 0 || s.ReactTech >= 0) || cold.Bashing is not null;
        if (yielder >= 0 && cold.InCombat && yielder != s.TargetSlot && !s.Ranged && !busy)
        {
            s.TargetSlot = yielder;
            s.TargetGeneration = prev[yielder].Generation;
            s.Engaged = false;
            fighting = true;
        }
        if (!fighting) s.Engaged = false;

        return fighting;
    }

    /// <summary>
    /// The swing in progress (<c>FUN_14060a590</c>): given up to defend against a blow past its half while still in its first half (true: aborted),
    /// else its next blow strikes when due and an incoming attack cuts the swing at the current section's <c>anim stop frame</c>.
    /// </summary>
    bool SwingOn(World world, int i, ref CombatSlot s, CharacterCold cold, int now, float incoming, bool fighting, EffectBuffer effects)
    {
        if (s.AttackTech < 0) return false;

        // Given up to defend: non-animal still in the first half of the swing while a blow at it is past its half (FUN_1406083d0(0.5, 0.5),
        // docs/game/combat.md "Pacing"). Enters state 3 / plan 1 regardless of +0x14c: React clears AskTick when a defence starts, else AskTick
        // holds the defence plan until +0x14c clears or YieldSeconds runs out (FUN_14060d0b0).
        if (AbortsSwing(in s, cold.Fighter!.IsAnimal, now, incoming))
        {
            s.AttackTech = -1;
            s.NextBlow = 0;
            WaitToAsk(world, ref s, now);
            return true;
        }

        var tech = _techniques[s.AttackTech];
        if (s.NextBlow > 0 && fighting && now >= StrikeTickOf(in s, tech, s.NextBlow))
        {
            Strike(world, i, s, cold, tech, s.NextBlow, effects);
            s.Thrown++;
            s.NextBlow = s.NextBlow < tech.Blows ? s.NextBlow + 1 : 0;

            // the last blow gives its attack slot back (FUN_14060a590)
            if (s.NextBlow == 0) effects.Emit(i, s.TargetSlot, SlotReleaseEffect);
        }

        // Someone attacking it (+0x120 in FUN_14060a970 / FUN_14060a590): checked while the clip is still active (now < s.AttackEnd) against
        // clamp(blowsPassed, 0, numBlows - 1), so a multi-hit combo only cuts after its final blow's stop frame while a ground stomp with
        // stop < strike aborts before landing.
        if (incoming >= 0 && now < s.AttackEnd)
        {
            int stop = StopTickOf(in s, tech, s.NextBlow);
            if (stop < FinishTickOf(in s, tech) && now >= stop)
            {
                s.AttackEnd = stop;
                s.NextBlow = 0;
            }
        }

        return false;
    }

    /// <summary>
    /// Ends a swing past its end (<c>FUN_14060a590</c> <c>0x14060a8cb..0x14060a90b</c>, <b>Verified</b>): a full swing stays in state 0 until both
    /// clip end and <see cref="CombatSlot.DefendReadyTick"/> pass, then always arms <see cref="CombatSlot.PauseUntil"/>; a stop-frame cut exits to
    /// state 4 immediately, arming the pause when <see cref="CombatSlot.DefendReadyTick"/> has passed and skipping it while it still runs.
    /// </summary>
    void SwingEnd(ref CombatSlot s, int now, float dt)
    {
        if (s.AttackTech < 0 || now < s.AttackEnd) return;

        bool full = s.AttackEnd >= FinishTickOf(in s, _techniques[s.AttackTech]);
        if (full && now < s.DefendReadyTick) return;

        bool waits = full || now >= s.DefendReadyTick;
        s.AttackTech = -1;
        s.NextBlow = 0;
        if (!waits) return;

        s.ReadyTick = now + PauseTicks(OutcomePause(s.LastOutcome), dt);
        s.PauseUntil = s.ReadyTick;
    }

    /// <summary>
    /// The post-swing pause in seconds for <paramref name="outcome"/> (<c>calculateDeadTime</c>, <c>FUN_140883ff0</c>).
    /// </summary>
    internal static float OutcomePause(BlowOutcome outcome) => outcome switch
    {
        BlowOutcome.Blocked => CombatTuning.BlockedPause,
        BlowOutcome.Dodged => CombatTuning.DodgedPause,
        BlowOutcome.Missed => CombatTuning.MissedPause,
        _ => CombatTuning.HitPause,
    };

    /// <summary>
    /// The simulation ticks of a pause of <paramref name="seconds"/> at step <paramref name="dt"/>.
    /// </summary>
    static int PauseTicks(float seconds, float dt) => Math.Max(1, (int)MathF.Ceiling(seconds / dt));

    /// <summary>
    /// The dead-time ticks (+0x148) preserved when leaving or replacing a fight (<c>FUN_1406659b0</c> mode 2): an active swing's outcome pause, else
    /// any remaining pause or wait to ask again (the same timer), else <see cref="CombatTuning.AfterBlockPause"/> (0.2 s).
    /// </summary>
    static int DeadTicksOf(in CombatSlot s, int now, float dt)
    {
        if (s.AttackTech >= 0) return PauseTicks(OutcomePause(s.LastOutcome), dt);

        int until = Math.Max(s.ReadyTick, s.AskTick);
        if (until > now) return until - now;

        return PauseTicks(CombatTuning.AfterBlockPause, dt);
    }

    /// <summary>
    /// Whether <paramref name="s"/> aborts its swing to defend this tick (<c>FUN_14060a970</c> -> <c>FUN_1406083d0(0.5, 0.5)</c>): non-animal,
    /// incoming blow at 0.5+, own swing under 0.5 (does not read +0x14c).
    /// </summary>
    bool AbortsSwing(in CombatSlot s, bool animal, int now, float incoming) =>
        !animal && incoming >= CombatTuning.AbortIncomingProgress && SwingProgress(in s, now) < CombatTuning.AbortOwnProgress;

    /// <summary>
    /// The tick at which blow <paramref name="blow"/> of <paramref name="tech"/> lands (<c>FUN_14060a590</c> / <c>FUN_140666520</c>).
    /// </summary>
    static int StrikeTickOf(in CombatSlot s, CombatTechnique tech, int blow) =>
        s.AttackStart + (int)MathF.Ceiling(tech.StrikeProgress(blow) * s.AttackLength);

    /// <summary>
    /// The tick at which <paramref name="tech"/>'s current blow section reaches its <c>anim stop frame</c> (<c>FUN_14060a590</c>).
    /// </summary>
    static int StopTickOf(in CombatSlot s, CombatTechnique tech, int nextBlow) =>
        s.AttackStart + (int)MathF.Ceiling(tech.StopProgress(nextBlow > 0 ? nextBlow : tech.Blows) * s.AttackLength);

    /// <summary>
    /// The tick at which <paramref name="s"/> finishes its full swing (<c>max(EndProgress, 0.98)</c>).
    /// </summary>
    static int FinishTickOf(in CombatSlot s, CombatTechnique tech) =>
        s.AttackStart + Math.Max(1, (int)MathF.Ceiling(Math.Max(tech.EndProgress, CombatTuning.SwingFinished) * s.AttackLength));

    /// <summary>
    /// Whether <paramref name="o"/> cuts its swing at a stop frame on tick <paramref name="now"/>.
    /// </summary>
    bool StopsSwing(in CombatSlot o, int now, float incoming)
    {
        var tech = _techniques[o.AttackTech];
        int finish = FinishTickOf(in o, tech);
        if (o.AttackEnd < finish && now >= o.AttackEnd) return true;
        if (incoming < 0) return false;

        int nextBlow = o.NextBlow;
        if (nextBlow > 0 && now >= StrikeTickOf(in o, tech, nextBlow))
            nextBlow = nextBlow < tech.Blows ? nextBlow + 1 : 0;

        int stop = StopTickOf(in o, tech, nextBlow);
        return stop < finish && now >= stop;
    }

    /// <summary>
    /// Step 5: deciding tries attacking first; only when that fails does the fighter defend, or a defence in progress follows the next blow.
    /// </summary>
    void Decide(World world, int i, ref CombatSlot s, CharacterCold cold, ulong key, int now, float dt, EffectBuffer effects, bool fighting,
            bool aborted, bool approaching, float incoming, ref JoinRefusal refusal)
    {
        // 5. Deciding tries attacking first (asking the target, StartAttack); only when that fails does a fighter defend against the blows
        // coming at it, from anyone (docs/game/combat.md "Pacing"). Being attacked cuts the pause after an attack short; an opponent that lost
        // the initiative to it may be swung at at once.
        if (s.ReactTech < 0 && s.AttackTech < 0)
        {
            bool blocked = fighting && BlockedMelee(world, i, cold, in s, s.TargetSlot);
            if (blocked) s.Engaged = false;

            // An attack given already: the one it walks in for, or a turn its opponent lost to it. It takes no place, slot or room
            // (FUN_140666a30 writes the winner's plan).
            bool yielded = fighting && _read[s.TargetSlot].YieldsTo(i, now);
            bool given = approaching || yielded;
            if (yielded && !approaching) s.SlotFree = true;
            if (given) s.AskTick = 0;
            bool holds = now < s.AskTick;   // told to defend, it does not ask until its wait is out (FUN_14060d0b0)

            // Deciding, it first asks to be one of the fighters its target lets close in (FUN_140666e20); a fighter left out circles
            // (PursuitSystem) and asks again each tick. A path chaser does not decide (states 10/11), so it neither joins nor is refused (#776).
            if (fighting && !blocked && !s.Engaged && !given && !holds)
            {
                s.Engaged = MayJoin(world, i, s.TargetSlot, now, in refusal);
                if (s.Engaged) s.JoinedEpoch = _read[s.TargetSlot].ListEpoch;
                else
                {
                    s.RefusedTick = now;
                    refusal = new JoinRefusal(new CharacterId(s.TargetSlot, s.TargetGeneration), i);
                }
            }
            bool paused = now < s.PauseUntil;
            if (holds) s.CircleState = false;
            else if (s.CircleState && !given && !aborted && !blocked && !paused && fighting && s.Engaged && incoming < 0)
                s.CircleState = !CirclesIn(world, i, ref s, cold, key, now, effects);
            else if (!aborted && fighting && !blocked && !paused && (now >= s.ReadyTick || incoming >= 0 || given))
            {
                s.CircleState = false;
                StartAttack(world, i, ref s, cold, key, now, dt, effects, given, incoming);

                // A failed ask: with a blow coming it defends (below), else an engaged fighter goes to state 5 (FUN_14060c8b0); an attack ends
                // it.
                s.CircleState = s.Engaged && !s.Attacking && incoming < 0 && now >= s.AskTick;
            }
            if (!s.Engaged) s.CircleState = false;

            // The Block order's slot-freeing timer ticks only inside state 5 (CircleStateAI::update 0x1402b345e, Verified) and resets on exit.
            if (fighting && s.CircleState && Blocking(cold))
            {
                if (s.BlockTimerTick == 0) s.BlockTimerTick = now + BlockTimerTicks(world, key, now);
                else if (now >= s.BlockTimerTick)
                {
                    s.SlotsCleared = now;
                    s.BlockTimerTick = now + BlockTimerTicks(world, key, now);
                }
            }
            else s.BlockTimerTick = 0;

            // Only a fighter defends, and one walking in to swing not until its approach ends (StartAttack): a target whose fight is off is simply
            // hit (the ask answers "attack", docs/game/combat.md "Fight lifecycle and orders").
            if (!s.Attacking && !paused && now >= s.DefendReadyTick && (fighting || cold.InCombat))
                React(world, i, ref s, cold, key, now, dt, effects);
        }
        else
        {
            s.BlockTimerTick = 0;
            if (s.ReactTech >= 0 && s.AttackTech < 0 && (fighting || cold.InCombat))
                // A defence in progress meets another blow: the defence update (FUN_140609c70, which does not read the +0x14c timer) follows the
                // most advanced incoming swing.
                Reconsider(world, i, ref s, cold, key, now, dt, effects);
        }
    }

    #endregion

    #region Attacks

    /// <summary>
    /// Attacks when the fighter may: it asks its target first (<see cref="Asks"/>), unless the attack is <paramref name="given"/> already, then
    /// swings with the technique the chooser picks for the gap to where its target will be. With none in reach it walks in
    /// (<see cref="CombatSlot.Approaching"/>), until a blow at it is under way (<see cref="CombatTuning.ApproachDefendProgress"/>).
    /// </summary>
    void StartAttack(World world, int i, ref CombatSlot s, CharacterCold cold, ulong key, int now, float dt, EffectBuffer effects, bool given,
        float incoming)
    {
        var fighter = cold.Fighter!;

        // the Block order or a gate bash: defends, starts no attack
        if (!fighter.CanAttack || Blocking(cold) || cold.Bashing is not null) return;

        // A fighter draws before it swings (the plan's Equipping weapon step precedes Attacking, hasWeaponEquipped, docs/game/ai-tasks.md): never a
        // swing with the weapon still sheathed.
        if (!s.Ranged && cold.DrawnWeapon != MeleeDrawn(fighter)) cold.DrawnWeapon = MeleeDrawn(fighter);
        if (!HasWay(world, i, in s, cold)) return;

        // The ask fails without an answer: left out by its target (it circles, PursuitSystem), or without room (FUN_14060c670, FUN_1402b3180).
        if (!given && (!s.Engaged || !HasBodyRoom(world, i, in s, cold)))
        {
            if (incoming >= 0) WaitToAsk(world, ref s, now);
            return;
        }

        int pick = PickTechnique(world, i, ref s, cold, key, now);
        if (given)
        {
            // Nor across a door/gate or wall that closed since the last steering check.
            if (pick >= 0 && !s.Ranged && !SteersAt(world, i, s.TargetSlot)) return;
        }
        else if (!Asks(world, i, ref s, cold, now, incoming, effects)) return;

        if (pick >= 0) BeginSwing(world, i, ref s, cold, pick, now, dt);
        else if (fighter.IsAnimal || incoming < CombatTuning.ApproachDefendProgress) s.Approaching = true;
        else WaitToAsk(world, ref s, now);
    }

    /// <summary>
    /// A circling fighter's ask (<c>CircleStateAI</c> <c>FUN_1402b3180</c>, <b>Verified</b>): whatever the answer, with a free slot and
    /// <see cref="CircleRoomFactor"/> times its body room it goes back to deciding (true), where it asks again before it swings. The answer still
    /// tells on its target: one that loses the contest defends, one that wins it has the turn.
    /// </summary>
    bool CirclesIn(World world, int i, ref CombatSlot s, CharacterCold cold, ulong key, int now, EffectBuffer effects)
    {
        var fighter = cold.Fighter!;
        if (!fighter.CanAttack || Blocking(cold) || cold.Bashing is not null || !HasWay(world, i, in s, cold)) return false;

        float space = NearestFriend(world, i, in s, cold), room = BodyRoom(cold);
        if (space < room) return false;

        PickTechnique(world, i, ref s, cold, key, now);
        var prev = world.Characters.Previous;
        int t = s.TargetSlot;
        var tc = world.Characters.Cold(t)!;
        if (!CombatTuning.InAskRange(prev[i].Position, prev[t].Position, s.Reach, cold, tc) || !s.Ranged && !SteersAt(world, i, t)) return false;
        if (!HasSlot(world, i, t, tc, now)) return false;

        bool roomy = space >= room * CircleRoomFactor, melee = InMeleeFight(t), faces = melee && FacesBlow(world, i, t, now);
        bool takes = roomy || CircleTakesSlot(world, i, in s, t, tc, melee, now);
        if (!faces && melee && HasInitiative(world, i, ref s, t, cold, tc, now, effects)) MarkWon(world, i, ref s, t, now);
        if (takes) effects.Emit(i, t, SlotGrantEffect, arg: AvailableSlots(world, t, tc, now));
        return roomy;
    }

    /// <summary>
    /// Whether a circling fighter's ask takes a slot with less than <see cref="CircleRoomFactor"/> times its body room round it: its target answers it
    /// (<see cref="Asks"/>), which one swinging at it does not, nor a guarded one it still yields to. The one rule for the ask
    /// (<see cref="CirclesIn"/>) and for those who count it (<see cref="MayAskOther"/>).
    /// </summary>
    bool CircleTakesSlot(World world, int i, in CombatSlot s, int t, CharacterCold tc, bool melee, int now) =>
        melee && !FacesBlow(world, i, t, now) && (!s.YieldsTo(t, now) || Open(world, t, tc, FightsBack(world, t, i), now, out _));

    /// <summary>
    /// Fighter <paramref name="s"/> won its ask at <paramref name="t"/>, which is told to defend unless it stumbles, is already defending, is
    /// swinging, or (fighting someone else with <c>+0x144</c> clear) is already told to defend (<c>FUN_140666a30</c>, <b>Verified</b>).
    /// </summary>
    void MarkWon(World world, int i, ref CombatSlot s, int t, int now)
    {
        ref readonly var target = ref _read[t];
        if (now < target.StunUntil || target.ReactTech >= 0 || target.AttackTech >= 0) return;
        if (!FightsBack(world, t, i) && now >= target.PauseUntil && now < target.AskTick) return;

        s.WonAskTick = now;
    }

    /// <summary>
    /// Told to defend by an attacker that won an ask at it, a defender waits <see cref="CombatTuning.AfterBlockPause"/> (0.2 s,
    /// <c>FUN_140666a30</c> → <c>calculateDeadTime(2)</c>) before deciding again without shortening an active wait.
    /// </summary>
    static void WaitAsDefender(World world, ref CombatSlot s, int now) =>
        s.AskTick = Math.Max(s.AskTick, now + PauseTicks(CombatTuning.AfterBlockPause, world.TickSeconds));

    /// <summary>
    /// Told to defend, a fighter waits <see cref="CombatTuning.YieldSeconds"/> before it asks again (<see cref="CombatSlot.AskTick"/>). So does one
    /// whose ask fails without an answer while a blow comes at it (<c>FUN_14060c8b0</c>, <b>Verified</b>: it takes the defence plan).
    /// </summary>
    static void WaitToAsk(World world, ref CombatSlot s, int now) => s.AskTick = now + PauseTicks(CombatTuning.YieldSeconds, world.TickSeconds);

    /// <summary>
    /// Whether no floor, wall or locked gate stands between the fighter and its target.
    /// </summary>
    bool HasWay(World world, int i, in CombatSlot s, CharacterCold cold)
    {
        var prev = world.Characters.Previous;
        int t = s.TargetSlot;

        // no swing through a floor: it walks round by the stairs (PursuitSystem)
        if (OtherFloor(world, i, prev[i].Position, t, prev[t].Position)) return false;

        // nor through bars or a wall: it is on a path chase round them (PursuitSystem) or about to bash a locked gate
        return s.Ranged || !PathChasing(cold, t) && !PursuitSystem.BashesFirst(world, this, cold, in s, i, t);
    }

    /// <summary>
    /// The technique the fighter would swing with now (-1: none reaches), by the gap to where its target will be; writes its longest reach
    /// (<see cref="CombatSlot.Reach"/>).
    /// </summary>
    int PickTechnique(World world, int i, ref CombatSlot s, CharacterCold cold, ulong key, int now)
    {
        var prev = world.Characters.Previous;
        int t = s.TargetSlot;
        var tc = world.Characters.Cold(t)!;
        var medical = cold.Medical!;
        var fighter = cold.Fighter!;
        // AnimAnimal::vslot_8 (0x1405b14f5) + chooseAttack (0x14088806b, Verified): an animal still turning toward its target picks no attack.
        if (fighter.IsAnimal && cold.Animation is { AnimalTurning: true }) return -1;

        // The gap to where the target will be (a target not in a melee fight is led by AimLeadSeconds, FUN_1402b4570).
        var aim = AimOf(prev, t, tc);
        var query = new AttackQuery
        {
            Category = MovesCategory(fighter, fighter.TechniqueCategory),
            Skill = WeaponSkillLevel(cold, fighter),
            UnarmedSkill = UnarmedRating(world, i, cold, fighter),
            Animal = fighter.IsAnimal,
            Prone = medical.Prone,
            Encumbrance = fighter.EncumbranceFactor,
            WeaponLength = fighter.WeaponLength,
            Scale = medical.ScaleK,
            Gap = CombatTuning.Gap(prev[i].Position, aim, cold, tc),
            Previous = s.LastTech,
            TargetStaggered = now < _read[t].StunUntil,
            LeftArm = medical.ArmWorks(left: true),
            RightArm = medical.ArmWorks(left: false),
            LegDown = LegDown(medical),
            ArmOutKick = ArmOutKickFix,
        };
        float roll = CombatRolls.Float(world.Seed, key, CombatRoll.Technique, (ulong)(s.AttackSeq + 1));
        return TechniqueChooser.ChooseAttack(_techniques, query, roll, out s.Reach);
    }

    /// <summary>
    /// The ask (<c>FUN_14060c670</c>): near enough (<see cref="CombatTuning.InAskRange"/>), with a clear way, a free attack slot and the initiative.
    /// </summary>
    bool Asks(World world, int i, ref CombatSlot s, CharacterCold cold, int now, float incoming, EffectBuffer effects)
    {
        var table = world.Characters;
        var prev = table.Previous;
        int t = s.TargetSlot;
        var tc = table.Cold(t)!;
        if (!CombatTuning.InAskRange(prev[i].Position, prev[t].Position, s.Reach, cold, tc))
        {
            if (incoming >= 0) WaitToAsk(world, ref s, now);
            return false;
        }

        // Nor across a door/gate or wall that closed since the last steering check.
        if (!s.Ranged && !SteersAt(world, i, t)) return false;

        // A target out of a melee fight answers "attack" at once, with no slot and no contest (FUN_140666a30's first test); only a fighter circling
        // in (state 5) still needs a slot to come in (CirclesIn).
        bool melee = InMeleeFight(t);
        if (melee && FacesBlow(world, i, t, now))
        {
            WaitToAsk(world, ref s, now);
            return false;
        }

        if (melee && !HasSlot(world, i, t, tc, now)) return false;

        // The slot is taken before the contest and kept when that is lost (Verified, FUN_140666a30): nobody else may ask while the loser defends. A
        // fighter still yielding does not ask, so it takes none.
        bool yields = s.YieldsTo(t, now);
        bool wins = !melee || HasInitiative(world, i, ref s, t, cold, tc, now, effects);
        if (melee && (wins || !yields)) effects.Emit(i, t, SlotGrantEffect, arg: AvailableSlots(world, t, tc, now));
        if (!wins) return false;

        s.SlotFree = !melee;
        if (melee) MarkWon(world, i, ref s, t, now);
        return true;
    }

    /// <summary>
    /// Starts the swing with technique <paramref name="pick"/> (<c>FUN_1402b4570</c>).
    /// </summary>
    void BeginSwing(World world, int i, ref CombatSlot s, CharacterCold cold, int pick, int now, float dt)
    {
        var prev = world.Characters.Previous;
        var tech = _techniques[pick];
        s.AttackSeq++;
        s.AttackTech = pick;
        s.ClearHeldBlock();
        s.LastTech = pick;
        s.AskTick = 0;
        s.AttackStart = now;
        float exact = ExactTicks(tech, PlayRate(world, i, cold, tech, attack: true), dt, cold);
        s.AttackTicks = Math.Max(2, (int)MathF.Ceiling(exact));
        s.AttackExactTicks = exact;
        s.AttackEnd = now + Math.Max(1, (int)MathF.Ceiling(Math.Max(tech.EndProgress, CombatTuning.SwingFinished) * exact));
        s.NextBlow = 1;
        s.LastOutcome = BlowOutcome.Missed;
        s.AttackFrom = prev[i].Position;

        // The attack start turns to the target's place, then builds the zone list with that heading (FUN_1402b4570 -> FUN_140666400,
        // FUN_1406087a0); the next move step writes the turn itself (FaceTechnique).
        if (!TurnsTo(prev[i].Position, prev[s.TargetSlot].Position, out var forward)) forward = HeadingOf(prev[i].Yaw);
        RecordZone(world, i, in s, cold, tech, 1, forward);

        // The bonus with the weapon's indoors modifier inside, less the dust's "Weather penalty" (FUN_140643a30, docs/formats/weather.md "Effects on
        // characters"); unarmed, the fist rating.
        s.AttackSkill = AttackRating(world, i, cold, cold.Fighter!);
    }

    /// <summary>
    /// Whether a fighter walking in to swing loses that attack because someone won an ask at it since its last step (<c>FUN_140666a30</c> writes the
    /// asked one's plan to defend, arming 0.2 s <c>deadTimer</c> only when fighting the asker or already in <c>+0x144</c>). With a winner that walks
    /// in itself it also yields to that one, not to a circling one, which asks again before it swings (<see cref="CirclesIn"/>).
    /// </summary>
    bool LosesApproach(World world, int i, ref CombatSlot s, int now)
    {
        int winner = AskedAndLost(world, i, now);
        if (winner < 0) return false;

        if (FightsBack(world, i, winner) || now < s.PauseUntil) WaitAsDefender(world, ref s, now);
        if (!_read[winner].Approaching) return true;

        s.YieldTo = winner;
        s.YieldUntil = now + PauseTicks(CombatTuning.AfterBlockPause, world.TickSeconds);
        return true;
    }

    /// <summary>
    /// The ticks between two steps of <paramref name="i"/>: a far character's step covers several.
    /// </summary>
    static int StepTicks(World world, int i) => Math.Max(1, (int)MathF.Round(world.StepSeconds(i) / world.TickSeconds));

    /// <summary>
    /// The fighter that won an ask at <paramref name="i"/> since its last step (-1: none).
    /// </summary>
    int AskedAndLost(World world, int i, int now)
    {
        int since = now - StepTicks(world, i);
        int generation = world.Characters.Previous[i].Generation, winner = -1;
        foreach (var (_, _, _, other) in _index.AttackersOf(i))
        {
            ref readonly var o = ref _read[other];
            if (other != i && o.TargetGeneration == generation && o.WonAskTick >= since && (winner < 0 || other < winner)) winner = other;
        }

        return winner;
    }

    /// <summary>
    /// The target answers "defend" before checking slots when its swing threatens the asker directly or through its attack zone
    /// (<c>FUN_140666a30</c>, <c>FUN_140665420</c>).
    /// </summary>
    bool FacesBlow(World world, int asker, int t, int now)
    {
        ref readonly var target = ref _read[t];
        if (SwingProgress(in target, now) is not (> 0 and < 1)) return false;

        return SwingsAt(world, t, asker);
    }

    /// <summary>
    /// Whether the swing of <paramref name="t"/> is at <paramref name="other"/>: its fight target, or in its attack zone (<c>FUN_140608460</c>).
    /// </summary>
    bool SwingsAt(World world, int t, int other) => FightsBack(world, t, other) || _zones.Contains(t, other);

    /// <summary>
    /// Whether the fight target of <paramref name="t"/> is <paramref name="asker"/> (its target handle, <c>+0x298</c>).
    /// </summary>
    bool FightsBack(World world, int t, int asker)
    {
        ref readonly var target = ref _read[t];
        return target.TargetSlot == asker && target.TargetGeneration == world.Characters.Previous[asker].Generation;
    }

    /// <summary>
    /// Whether <paramref name="i"/> may swing at <paramref name="t"/> after the incoming blow and slot checks (<b>Verified</b>, FUN_140666a30,
    /// docs/game/combat.md "Pacing"): yes
    /// while the target is open (staggered, defending, already under another incoming attack while not swinging, or unable to swing back); otherwise
    /// an initiative roll on both attack skills (the skill roll with <c>attack chance factor</c>, 50/50 at equal skill), drawn from the pair and tick
    /// so both sides agree. A lost roll against a target attacking someone else only refuses this tick (state 5); against a free target the winner
    /// turns on the loser, which waits <see cref="CombatTuning.YieldSeconds"/> before it asks again (<see cref="CombatSlot.AskTick"/>), unless the
    /// winner keeps to the player's pick (state 5 again).
    /// </summary>
    bool HasInitiative(World world, int i, ref CombatSlot s, int t, CharacterCold cold, CharacterCold tc, int now, EffectBuffer effects)
    {
        ref readonly var target = ref _read[t];
        bool atMe = FightsBack(world, t, i);

        bool open = Open(world, t, tc, atMe, now, out bool defending);
        if (MassCombatAnswer(in target, atMe, now, defending)) effects.Emit(i, t, MassCombatEffect);
        if (open) return true;
        if (s.YieldsTo(t, now)) return false;

        // The target is free or swinging at someone else: one draw for the pair and tick, the lower slot's view.
        int lo = Math.Min(i, t), hi = Math.Max(i, t);
        // Both sides' attack ratings (FUN_140666a30: FUN_140885e40, the same sum as FUN_140884ee0).
        float skillI = AttackRating(world, i, cold, cold.Fighter!);
        float skillT = AttackRating(world, t, tc, tc.Fighter!);
        float lowSkill = lo == i ? skillI : skillT, highSkill = lo == i ? skillT : skillI;
        float a = 1 + _combat.AttackChanceFactor * MathF.Max(0, highSkill - lowSkill);
        float b = 1 + _combat.AttackChanceFactor * MathF.Max(0, lowSkill - highSkill);
        float k = b / a, lowWins = k >= 1 ? 1 - 1 / (2 * k) : k / 2;
        ulong pair = ((ulong)(uint)lo << 32) | (uint)hi;
        float roll = CombatRolls.Float(world.Seed, pair, CombatRoll.Initiative, (ulong)(uint)now);
        if ((roll < lowWins) == (i == lo)) return true;

        // Target attacking someone else (FUN_140666a30): a lost roll returns state 5 (circle) with no yield lockout and without turning
        // the target onto the asker.
        if (!atMe && target.Attacking) return false;

        // A target still in the wait after its swing cannot take the turn (FUN_14060d6a0 puts it back in the wait), and deciding then asks anew; it
        // only turns to the asker (FUN_140665650), at its next step.
        if (s.CircleState && now < target.PauseUntil)
        {
            int seen = now + 1 + StepTicks(world, t);
            if (!atMe && seen <= target.PauseUntil) (s.YieldTo, s.YieldUntil) = (t, seen);
            return false;
        }

        s.YieldTo = t;
        s.YieldUntil = now + PauseTicks(CombatTuning.AfterBlockPause, world.TickSeconds);
        if (!s.CircleState) WaitToAsk(world, ref s, now);
        return false;
    }

    #endregion

    #region Mass combat and incoming blows

    /// <summary>
    /// The <see cref="Effect.Kind"/> of an ask whose answer adds mass combat experience to the asked character (<c>FUN_1408c5e80</c>, <c>Target</c>).
    /// </summary>
    public const int MassCombatEffect = 5;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of the dodge experience of a defence start or a failed stumble break-out (<c>FUN_1408c6360</c>, target = the
    /// defender; <c>Position.X</c> the attacker's rating, <c>Position.Y</c> 1 when a dodge was picked).
    /// </summary>
    public const int DodgeXpEffect = 6;

    /// <summary>
    /// Whether the answer to an ask (<c>FUN_140666a30</c>, <b>Verified</b>) gives the asked character mass combat XP: it is stumbling, or it fights
    /// someone other than the asker with its dead-time flag clear while actively defending (state 1) or attacking (state 0). A target without a
    /// target gives none.
    /// </summary>
    static bool MassCombatAnswer(in CombatSlot target, bool atMe, int now, bool defending)
    {
        if (now < target.StunUntil) return true;
        if (target.TargetSlot < 0 || atMe || target.Down) return false;

        return target.Attacking || defending;
    }

    /// <summary>
    /// Whether <paramref name="t"/> grants an attack without an initiative roll (<c>FUN_140666a30</c>, <b>Verified</b>): staggered, down, not
    /// fighting, shooting a crossbow or on the Block order (the ask has no Passive case). Fighting someone else, it is open while actively blocking or
    /// dodging (<c>+0x144</c> is clear during a defence, <c>FUN_140609290</c>) or told to (state 3 with plan 1, <see cref="CombatSlot.AskTick"/>), or
    /// not attacking while a blow is already coming at it
    /// (<c>+0x240</c> non-empty). Fighting the asker (<paramref name="atAsker"/>), only that blow counts, whatever it is doing: playing out a dodge
    /// gives nothing away, and the end of its own swing does not guard it.
    /// </summary>
    bool Open(World world, int t, CharacterCold tc, bool atAsker, int now, out bool defending)
    {
        ref readonly var target = ref _read[t];

        // The last blow frees its slot on impact. On the next tick EndReaction lowers the block, but _read still shows it to the next attacker.
        defending = target.ReactTech >= 0 && !ReactionEnds(world, t, in target, now, out _) || now < target.AskTick && now >= target.PauseUntil;

        if (now < target.StunUntil || target.Down || target.TargetSlot < 0 || target.Ranged || tc.Fighter is not { CanAttack: true }
            || Blocking(tc))
            return true;

        if (defending && !atAsker) return true;

        return (atAsker || !target.Attacking) && Incoming(world, t, now, out _) > 0;
    }

    /// <summary>
    /// The stumble break-out roll (<b>Verified</b>, <c>FUN_1406085e0</c> / <c>FUN_140885d80</c>): of the fighters swinging at it with the swing
    /// between 10 and 99 per cent, the one with the highest attack skill; a draw under the defender's dodge chance (<see cref="DodgeRating"/>)
    /// against that skill (0 to 95) breaks out. False with no such swing; <paramref name="against"/> is that attack skill.
    /// </summary>
    bool BreaksOut(World world, int i, CharacterCold cold, ulong key, int now, out bool rolled, out float against, out int againstSlot)
    {
        rolled = false;
        against = 0;
        againstSlot = -1;
        var prev = world.Characters.Previous;
        var range = world.Grid.Range(prev[i].Position.X, prev[i].Position.Z, CombatTuning.ReactionScanRadius);
        int generation = prev[i].Generation;
        float best = float.NegativeInfinity;
        foreach (var (_, x, z, other) in _index.AttackersOf(i))
        {
            if (other == i || !range.Holds((x, z))) continue;
            ref readonly var a = ref _read[other];
            if (a.AttackTech < 0 || a.TargetGeneration != generation || a.AttackTicks <= 0) continue;
            float progress = SwingProgress(in a, now);
            if (progress >= CombatTuning.BreakOutFrom && progress < CombatTuning.BreakOutTo && a.AttackSkill > best)
            {
                best = a.AttackSkill;
                againstSlot = other;
            }
        }
        if (float.IsNegativeInfinity(best)) return false;
        rolled = true;
        against = best;
        float chance = DefenceFormulas.BlockChance(DodgeRating(cold, guard: true), best, _combat, 0, 95);
        return CombatRolls.Float(world.Seed, key, CombatRoll.Block, (ulong)(uint)now ^ 0x42524B4FUL) * 100 < chance;
    }

    /// <summary>
    /// How far through the most advanced attack aimed at <paramref name="i"/> is (0 to 1, from the last tick's state; -1 when nobody is swinging at
    /// it), and the lowest slot that lost the initiative roll to it and still yields (<paramref name="yielder"/>, -1: none).
    /// </summary>
    float Incoming(World world, int i, int now, out int yielder)
    {
        var prev = world.Characters.Previous;

        // Its neighbours within ReactionScanRadius (the grid's cells round it) that yield to it or swing at it: the index's lists, kept to those
        // cells.
        var range = world.Grid.Range(prev[i].Position.X, prev[i].Position.Z, CombatTuning.ReactionScanRadius);
        int generation = prev[i].Generation;
        yielder = -1;
        foreach (var (_, other) in _index.YieldingTo(i))
        {
            if (other == i || !range.Holds(_index.CellOf(other))) continue;
            ref readonly var a = ref _read[other];
            if (now < a.YieldUntil && !a.Down && (yielder < 0 || other < yielder)) yielder = other;
        }
        float most = -1;
        foreach (var (_, x, z, other) in _index.AttackersOf(i))
        {
            if (other == i || !range.Holds((x, z))) continue;
            ref readonly var a = ref _read[other];
            if (a.AttackTech < 0 || a.NextBlow == 0 || a.TargetGeneration != generation || a.AttackTicks <= 0) continue;
            float v = SwingProgress(in a, now);
            if (v > 0 && v < 1) most = MathF.Max(most, v);
        }
        return most;
    }

    #endregion

    #region Swing progress and aim

    /// <summary>
    /// Whether a swing at a target that went down, died or was caged or carried plays on before the target is dropped (<b>Verified</b>, the fight
    /// tick <c>FUN_14060d6a0</c>; docs/game/combat.md "Pacing"): the drop waits while the clip's own progress is under the technique's <c>acceptable
    /// end time</c>, so a kill is followed by the rest of the clip before the next choice. A swing ending now (a stop frame), a target removed from
    /// the world or a target whose slot was reused drops at once.
    /// </summary>
    bool FinishingSwing(in CombatSlot s, ReadOnlySpan<CharacterHot> prev, int now)
    {
        if (s.AttackTech < 0 || s.AttackTicks <= 0 || now >= s.AttackEnd) return false;
        if ((uint)s.TargetSlot >= (uint)prev.Length || !prev[s.TargetSlot].Alive || prev[s.TargetSlot].Generation != s.TargetGeneration) return false;

        float clip = (now - s.AttackStart) / s.AttackLength;
        return clip < _techniques[s.AttackTech].EndProgress;
    }

    /// <summary>
    /// A swing's progress as the original keeps it (CombatClass +0x140, <c>FUN_140665cf0</c>, <b>Verified</b>): the clip's progress divided by the
    /// next blow's <c>anim blocked frame</c> fraction, so it reaches 1 at the blow's impact (not at the clip's end); 1 once every blow has passed; 0
    /// when not swinging. Defenders read it from the swinger's last tick: 0.1 to 0.99 is the break-out window, a blow at 0.5 or more cuts a swing
    /// short that is itself under 0.5.
    /// </summary>
    float SwingProgress(in CombatSlot a, int now)
    {
        if (a.AttackTech < 0 || a.AttackTicks <= 0) return 0;
        if (a.NextBlow == 0) return 1;
        float clip = Math.Clamp((now - a.AttackStart) / a.AttackLength, 0, 1);
        float strike = _techniques[a.AttackTech].StrikeProgress(a.NextBlow);
        return strike > 0 ? clip / strike : 1;
    }

    /// <summary>
    /// The way a swinging fighter turns to its target (<b>Verified</b>, the swing update <c>FUN_14060a590</c>, the attack start <c>FUN_1402b4570</c>
    /// -> <c>FUN_140666400</c>, the tracking window <c>FUN_1406084e0</c>; docs/game/combat.md "Facing and movement in a swing"): a swing has no
    /// steering (the movement is animation driven), so its heading is only set by these calls, at once: at the attack start towards the target's
    /// place when it is over 5 away, and each tick while the first blow's progress is under X and the aim point (the target's place, led by 1.2 s
    /// while it is not fighting) is over 8 away. X = max(0.6 (20 - D) / 20, max(0.1, (4 - n) / 3)), D = the target's defence rating less the
    /// swinger's attack rating, n the fighters at the target (its engaged count and overflow); alone against one, X is 1 and the heading follows the
    /// target through the whole windup.
    /// </summary>
    public bool SwingAim(World world, int i, out Vector2 dir)
    {
        dir = default;
        var table = world.Characters;
        var prev = table.Previous;
        if ((uint)i >= (uint)prev.Length) return false;
        ref readonly var s = ref _read[i];
        int t = s.TargetSlot, now = (int)world.Tick;
        if (s.AttackTech < 0 || s.NextBlow != 1 || s.Ranged || (uint)t >= (uint)prev.Length || !prev[t].Alive
            || s.TargetGeneration != prev[t].Generation)
            return false;
        if (table.Cold(t) is not { Fighter: { } target, Stats: not null, Medical: not null } tc) return false;
        // the attack start's own turn, at the target's place
        if (now <= s.AttackStart + 1 && TurnsTo(prev[i].Position, prev[t].Position, out dir)) return true;

        var aim = CombatTuning.Aim(prev[t].Position, prev[t].Velocity, InFightMode(tc));
        if (!((aim - prev[i].Position).Length() > 8)) return false;
        float defence = DefenceRating(world, t, tc, target);
        float window = MathF.Max(0.6f * (20 - (defence - s.AttackSkill)) / 20, MathF.Max(0.1f, (4 - FightersAt(world, t)) / 3f));
        return SwingProgress(in s, now) < window && TurnsTo(prev[i].Position, aim, out dir);
    }

    /// <summary>
    /// The turn an attack start or a defence makes at once towards a character's place (<b>Verified</b>, <c>FUN_140666400</c>):
    /// <paramref name="dir"/> is the horizontal heading from <paramref name="from"/> to <paramref name="place"/> when that is over 5 away in 3D;
    /// false leaves the heading as it is.
    /// </summary>
    static bool TurnsTo(Vector3 from, Vector3 place, out Vector2 dir)
    {
        dir = default;
        var to = place - from;
        if (!(to.LengthSquared() > 25)) return false;

        var flat = new Vector2(to.X, to.Z);
        float len = flat.Length();
        if (len < 1e-4f) return false;

        dir = flat / len;
        return true;
    }

    /// <summary>
    /// The defence update's turn (<c>FUN_140666400</c>, called every tick from <c>FUN_140609c70</c>): a defending fighter faces the attacker its
    /// defence follows at once when that one is over 5 away, except while it plays a block of a rear direction (7, 8 or 9), which is met turned away.
    /// A steering defender faces it through its band (PursuitSystem.BandTarget).
    /// </summary>
    public bool DefenceAim(World world, int i, out Vector2 dir)
    {
        dir = default;
        var prev = world.Characters.Previous;
        if ((uint)i >= (uint)prev.Length) return false;
        ref readonly var s = ref _read[i];
        int a = s.ReactedSlot;
        if (s.ReactTech < 0 || (uint)a >= (uint)prev.Length || a == i || !prev[a].Alive) return false;
        if (!DefenceFaces(s.ReactTech)) return false;

        return TurnsTo(prev[i].Position, prev[a].Position, out dir);
    }

    /// <summary>
    /// The heading of a fighter in a swing, a defence or a stumble: only <see cref="SwingAim"/> and <see cref="DefenceAim"/> turn it, at once, and a
    /// stumble (<c>FUN_14060cf60</c>, state 8) nothing; otherwise it keeps the heading it has, so a target can get round it. The original moves a
    /// swing, a dodge and a stumble by the clip, in a branch that never writes the heading (<c>FUN_14065ffa0</c> with +0x37c set, <b>Verified</b>);
    /// a plain block's steering faces the attacker <see cref="DefenceAim"/> does.
    /// </summary>
    void FaceTechnique(World world, int i, ref CharacterHot n)
    {
        if (SwingAim(world, i, out var dir) || DefenceAim(world, i, out dir)) n.Yaw = StrictMathF.Atan2(dir.X, dir.Y);
    }

    /// <summary>
    /// Whether a defence with technique <paramref name="tech"/> turns to the swing it follows: not a block of a rear direction (7, 8 or 9,
    /// <c>FUN_140666400</c>).
    /// </summary>
    internal bool DefenceFaces(int tech) => !(_techniques[tech].IsBlock && _techniques[tech].AttackDirection1 is 7 or 8 or 9);

    /// <summary>
    /// Whether technique index <paramref name="tech"/> is a dodge (false when negative).
    /// </summary>
    internal bool IsDodge(int tech) => (uint)tech < (uint)_techniques.Length && _techniques[tech].IsDodge;

    /// <summary>
    /// Any leg part is down (flesh - stun + rig &lt; 0): the original's two leg parts at medical +0x4d8 / +0x4e0 in the kick factor
    /// (<c>FUN_140886030</c>).
    /// </summary>
    static bool LegDown(MedicalState medical)
    {
        foreach (var p in medical.Parts) if (p.IsLeg && p.IsDown) return true;
        return false;
    }

    #endregion

    #region Attack slots and engagement

    /// <summary>
    /// Whether <paramref name="t"/>'s melee fight task is running (the original's <c>+0x130</c>, set only by a melee fight's
    /// <c>initCombatMode</c>): in a fight as its body step left it, and not shooting. Idle, working or shooting, it lets every engaged fighter in
    /// reach swing without a slot (docs/game/combat.md "Attack slots and circling").
    /// </summary>
    bool InMeleeFight(int t) => _inFight[t] && !_read[t].Ranged;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of an attack slot the target grants the source, of its first <c>Arg</c> ones (<see cref="AttackSlotTable"/>).
    /// </summary>
    const int SlotGrantEffect = 7;

    /// <summary>
    /// The <see cref="Effect.Kind"/> of the source giving its attack slot at the target back.
    /// </summary>
    const int SlotReleaseEffect = 8;

    /// <summary>
    /// Grants the slot an ask took (<see cref="SlotGrantEffect"/>).
    /// </summary>
    void ApplySlotGrant(World world, in Effect e) =>
        _attackSlots.Grant(world.Characters.IdOf(e.Target), e.Arg, world.Characters.IdOf(e.Source), (int)world.Tick);

    /// <summary>
    /// Takes back the slot of a swing whose last blow is through (<see cref="SlotReleaseEffect"/>).
    /// </summary>
    void ApplySlotRelease(World world, in Effect e) =>
        _attackSlots.Release(world.Characters.IdOf(e.Target), TimedSlots(world, e.Target), world.Characters.IdOf(e.Source), by: e.Source);

    /// <summary>
    /// A swing or hit reaction leaves one slot. Otherwise a server boss has its own limit in place of the usual race-adjusted count.
    /// </summary>
    int AvailableSlots(World world, int target, CharacterCold cold, int now)
    {
        if (_read[target].AttackTech >= 0 || now < _read[target].StunUntil) return 1;
        if (BossSlots(world, target) is { } boss) return boss;

        return Math.Clamp(AttackSlots + (cold.Race?.ExtraAttackSlots ?? 0), 1, MaxAttackSlots);
    }

    /// <summary>
    /// How many of <paramref name="target"/>'s slots are given back (<see cref="AttackSlotTable"/>): <see cref="AttackSlots"/>, all of a server
    /// boss's.
    /// </summary>
    int TimedSlots(World world, int target) => BossSlots(world, target) ?? Math.Clamp(AttackSlots, 1, MaxAttackSlots);

    /// <summary>
    /// The attack slots the server gives <paramref name="target"/> as a boss; null for anyone else or when boss slots follow the game's normal
    /// count (<c>0</c>).
    /// </summary>
    static int? BossSlots(World world, int target) =>
        world.Settings.Server is { } server && world.IsNpcBoss(target)
        && server.BossAttackSlotsFor(world.Players.Mode) is > 0 and int slots
            ? Math.Clamp(slots, 1, MaxAttackSlots)
            : null;

    /// <summary>
    /// Whether <paramref name="i"/> gets, or already holds, one of its target's attack slots (docs/game/combat.md "Attack slots and circling",
    /// <c>FUN_140666310</c> / <c>FUN_1406661d0</c>): <see cref="AttackSlots"/> plus the target race's <c>extra attack slots</c> (1 to 5), only the
    /// first while the target swings itself or plays a hit reaction (<c>FUN_1406661d0</c>, <b>Verified</b>). The slot outlasts a lost contest and a
    /// swing given up (<see cref="AttackSlotTable"/>). The original grants in its update order; here the other fighters that may ask on the same tick
    /// and come first in the round (<see cref="AttackSlotTable.AsksFirst"/>, from the one that gave the slot back) go first. Their asks are foreseen
    /// from the last tick's state only, as Act and <see cref="StartAttack"/> gate them (engaged, deciding now, out of the pause or attacked, enough
    /// body room, within their asking range, same floor, not on a path chase), so a crowded or blocked fighter does not lock the later ones out and
    /// the count is never exceeded. Asked only at a target in a melee fight or by a fighter circling in (<see cref="InMeleeFight"/>).
    /// </summary>
    bool HasSlot(World world, int i, int t, CharacterCold tc, int now)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var owner = table.IdOf(t);
        int slots = AvailableSlots(world, t, tc, now);
        if (_attackSlots.Holds(owner, slots, table.IdOf(i))) return true;

        int free = _attackSlots.Free(owner, slots);
        if (free <= 0) return false;

        int from = _attackSlots.GivenBackBy(owner);

        // The fighters at the target within EngageScanRadius of it (the index's list, kept to the grid's cells round it).
        var range = world.Grid.Range(prev[t].Position.X, prev[t].Position.Z, CombatTuning.EngageScanRadius);
        int generation = prev[t].Generation;
        var at = prev[t].Position;
        foreach (var (_, x, z, other) in _index.AttackersOf(t))
        {
            if (other == i || !AttackSlotTable.AsksFirst(from, other, i) || !range.Holds((x, z))) continue;

            ref readonly var o = ref _read[other];
            if (o.TargetGeneration != generation || o.Down || o.Ranged || _attackSlots.Holds(owner, slots, table.IdOf(other))) continue;
            if (MayAskOther(world, other, t, tc, at, now) && --free <= 0) return false;
        }

        return true;
    }

    /// <summary>
    /// The slots' timers, before the tick's asks (<c>FUN_140668000</c>, <b>Verified</b>), and the Block order's (<see cref="CombatSlot.SlotsCleared"/>).
    /// </summary>
    void ExpireSlots(World world)
    {
        for (int t = 0; t < _attackSlots.Owners; t++)
        {
            if (_attackSlots.HeldAt(t).IsNone) continue;

            int timed = TimedSlots(world, t);
            for (int k = 0; k < timed; k++)
            {
                var (holder, granted) = _attackSlots.At(t, k);
                if (!holder.IsNone && SlotExpired(world, t, holder, granted)) _attackSlots.Empty(t, k);
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="holder"/>'s attack slot at <paramref name="t"/>, granted at tick <paramref name="granted"/>, is up: past
    /// <see cref="SlotWaitSeconds"/> only one there and swinging at the owner keeps it, past <see cref="SlotHoldSeconds"/> none does; and the Block
    /// order's timer frees them all.
    /// </summary>
    bool SlotExpired(World world, int t, CharacterId holder, int granted)
    {
        if (granted < _read[t].SlotsCleared) return true;

        float held = (world.Tick - granted) * world.TickSeconds;
        if (held <= SlotWaitSeconds) return false;
        if (held > SlotHoldSeconds || !world.Characters.TryResolveNext(holder, out int h)) return true;

        return !(SwingProgress(in _read[h], (int)world.Tick) > 0 && SwingsAt(world, h, t));
    }

    /// <summary>
    /// Whether attacker <paramref name="other"/>, earlier in the round, passes <see cref="Decide"/> and <see cref="StartAttack"/>'s pre-slot gates on
    /// this tick, so its ask competes for an attack slot round <paramref name="t"/>.
    /// </summary>
    bool MayAskOther(World world, int other, int t, CharacterCold tc, Vector3 at, int now)
    {
        ref readonly var o = ref _read[other];
        if (now < o.StunUntil || now < o.PauseUntil && o.AttackTech < 0 && o.ReactTech < 0) return false;

        // One walking in, or given the turn by the target, attacks without asking.
        if (o.Approaching || _read[t].YieldsTo(other, now)) return false;
        if (now < o.AskTick) return false;   // told to defend, it asks nobody yet

        // It decides this tick when its swing or reaction ends without arming PauseUntil: a stop-frame cut while +0x14c still runs
        // (FUN_14060a590), or a finished dodge. Full swings always arm PauseUntil once +0x14c clears.
        float incomingOther = Incoming(world, other, now, out _);
        int ready = o.ReadyTick;
        if (o.AttackTech >= 0)
        {
            bool animal = world.Characters.Cold(other)?.Fighter?.IsAnimal == true;
            bool endsFree = StopsSwing(in o, now, incomingOther) && now < o.DefendReadyTick;
            if (AbortsSwing(in o, animal, now, incomingOther) || !endsFree) return false;
        }
        else if (o.ReactTech >= 0)
        {
            if (!ReactionEnds(world, other, in o, now, out bool wait) || wait) return false;
        }

        if (now < ready && incomingOther < 0) return false;

        // A fighter forced to defend never asks for a slot. Outside melee only a fighter circling in asks (StartAttack).
        bool melee = InMeleeFight(t);
        bool circles = o.CircleState && incomingOther < 0;   // else it decides (Decide)
        if (!circles && (!melee || FacesBlow(world, other, t, now))) return false;

        // A yielder asks in vain unless the target is open (HasInitiative).
        if (!circles && o.YieldsTo(t, now) && !Open(world, t, tc, FightsBack(world, t, other), now, out _)) return false;

        // Gates StartAttack checks before HasSlot (block order, another floor, out of reach, path chase, crowded body room).
        var table = world.Characters;
        var prev = table.Previous;
        var c = table.Cold(other);
        if (c?.Fighter is not { CanAttack: true } || Blocking(c)) return false;
        if (OtherFloor(world, other, prev[other].Position, t, at)) return false;
        if (o.Reach > 0 && !CombatTuning.InAskRange(prev[other].Position, at, o.Reach, c, tc)) return false;
        if (!Listed(in o, in _read[t]) && !MayJoin(world, other, t, now, in JoinRefusal.None) || ChasesOnPath(world, other, in o, t))
            return false;

        float space = NearestFriend(world, other, in o, c), room = BodyRoom(c);
        return space >= room && (!circles || space >= room * CircleRoomFactor || CircleTakesSlot(world, other, in o, t, tc, melee, now));
    }

    /// <summary>
    /// Where target <paramref name="t"/> will be when <see cref="StartAttack"/> measures reach: its last position, led by
    /// <see cref="CombatTuning.AimLeadSeconds"/> while not in a melee fight (<see cref="InFightMode"/>, its fight as <see cref="_inFight"/> has it:
    /// the target's own Act may end it meanwhile).
    /// </summary>
    Vector3 AimOf(ReadOnlySpan<CharacterHot> prev, int t, CharacterCold? tc) =>
        CombatTuning.Aim(prev[t].Position, prev[t].Velocity, _inFight[t] && SteersToFight(tc));

    /// <summary>
    /// Whether fighter <paramref name="i"/> has enough room from non-enemies to ask for an attack slot (<c>FUN_14060c670</c>,
    /// <c>FUN_1402b3180</c>).
    /// </summary>
    bool HasBodyRoom(World world, int i, in CombatSlot s, CharacterCold cold) =>
        NearestFriend(world, i, in s, cold) >= BodyRoom(cold);

    /// <summary>
    /// The Block order's slot timer: uniform 1.5 to 4.5 s (<b>Verified</b> literals, FUN_1402b3180).
    /// </summary>
    static int BlockTimerTicks(World world, ulong key, int now) =>
        Math.Max(1, (int)MathF.Ceiling((1.5f + 3 * CombatRolls.Float(world.Seed, key, CombatRoll.BlockTimer, (ulong)(uint)now)) / world.TickSeconds));

    /// <summary>
    /// A slot holder is dropped once its slot timer passes this (AttackSlotManager::periodicUpdate, <c>DAT_141683188</c>, Verified): even a swing
    /// still on.
    /// </summary>
    public const float SlotHoldSeconds = 20;

    /// <summary>
    /// A slot holder that is not swinging is dropped once its slot timer passes this (<c>FUN_140668000</c>, <c>DAT_141685340</c>, Verified).
    /// </summary>
    public const float SlotWaitSeconds = 5;

    /// <summary>
    /// The most attack slots a target can have (the slot count is clamped to 1 to 5, <c>FUN_1406661d0</c>).
    /// </summary>
    public const int MaxAttackSlots = 5;

    /// <summary>
    /// The most fighters a target lets close in at once (<c>FUN_140666e20</c> adds an asker while it has at most four).
    /// </summary>
    public const int MaxEngaged = 5;

    /// <summary>
    /// Whether fighter <paramref name="o"/> is in the engaged list of <paramref name="target"/>, its target: it joined and the target's fight has not
    /// ended since (<see cref="CombatSlot.ListEpoch"/>).
    /// </summary>
    internal static bool Listed(in CombatSlot o, in CombatSlot target) => o.Engaged && o.JoinedEpoch == target.ListEpoch;

    /// <summary>
    /// The last direct refusal in one partition's <see cref="Act"/>. Its awake fighters ask in ascending slot order.
    /// </summary>
    readonly record struct JoinRefusal(CharacterId Target, int Applicant)
    {
        /// <summary>
        /// No prior refusal, also used for <see cref="MayAskOther"/>'s out-of-order requests.
        /// </summary>
        public static readonly JoinRefusal None = new(CharacterId.None, -1);
    }

    /// <summary>
    /// Whether <paramref name="i"/> may join the fighters its target lets close in (<see cref="MaxEngaged"/>, <c>FUN_140666e20</c>): it joins while
    /// fewer are in. The ones that are not in yet ask whenever they decide, in the round after the target, whose blows make the room
    /// (<see cref="AttackSlotTable.AsksFirst"/>), counted only when they may decide this tick (not staggered, blocking or dodging, or swinging past
    /// the point where it could still give the swing up) and not on a path chase, so a fighter is not left out for one that does not ask. The melee
    /// alert's entries (<see cref="AlertedAttackers"/>) that do not fight <paramref name="t"/> and are still on the list take room too, and one the
    /// alert put there already is in (<c>FUN_140666e20</c>'s contains test comes first).
    /// </summary>
    bool MayJoin(World world, int i, int t, int now, in JoinRefusal refusal)
    {
        var prev = world.Characters.Previous;
        int generation = prev[t].Generation, count = 0;
        for (int k = 0; k < _alerted.Count(t); k++)
        {
            int a = AlertedAt(world, t, k);
            if (a == i) return true;
            if (a >= 0 && !(_read[a].TargetSlot == t && _read[a].TargetGeneration == generation)) count++;
        }

        if (count >= MaxEngaged) return false;

        // The read buffer, alerts and post-move path checks stay fixed during Act. Everyone counted against an earlier applicant in the round
        // after t still counts against a later one, unless the latter was itself on the list. Alerts above admit their own members even on a full list.
        if (refusal.Target == new CharacterId(t, generation) && refusal.Applicant >= 0
            && AttackSlotTable.AsksFirst(t, refusal.Applicant, i) && !_read[i].Engaged)
            return false;

        var range = world.Grid.Range(prev[t].Position.X, prev[t].Position.Z, CombatTuning.EngageScanRadius);
        foreach (var (_, x, z, other) in _index.AttackersOf(t))
        {
            if (other == i || !range.Holds((x, z))) continue;
            ref readonly var o = ref _read[other];
            if (o.TargetGeneration != generation || o.Down || o.Ranged) continue;

            bool counts = Listed(in o, in _read[t])
                || AttackSlotTable.AsksFirst(t, other, i) && MayDecide(world, other, in o, now) && !ChasesOnPath(world, other, in o, t);
            if (!counts) continue;

            if (++count >= MaxEngaged) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether melee engagement or an attack from fighter <paramref name="i"/> onto <paramref name="t"/> is blocked by gate bashing or a wall/door.
    /// </summary>
    bool BlockedMelee(World world, int i, CharacterCold cold, in CombatSlot s, int t)
    {
        if (cold.Bashing is not null) return true;
        if (s.Ranged) return false;
        if (PathChasing(cold, t)) return true;
        if (PursuitSystem.BashesFirst(world, this, cold, in s, i, t)) return true;

        return !LineClearFor(world, i, cold, t);
    }

    /// <summary>
    /// Whether the steering line-of-sight from <paramref name="i"/> to <paramref name="t"/> is clear, reusing this tick's cached answer when valid.
    /// </summary>
    bool LineClearFor(World world, int i, CharacterCold cold, int t)
    {
        var prev = world.Characters.Previous;
        int gen = prev[t].Generation;

        if (cold.Steer is { } steer && steer.LineTarget == t && steer.LineGeneration == gen && world.Tick < steer.LineTick)
            return steer.LineClear;

        return SteersAt(world, i, t);
    }

    /// <summary>
    /// Whether fighter <paramref name="other"/> cannot join melee around <paramref name="t"/> due to path-chasing, bashing, or blocked line of sight.
    /// </summary>
    bool ChasesOnPath(World world, int other, in CombatSlot o, int t)
    {
        if (world.Characters.Cold(other) is not { } oc) return false;
        if (oc.Bashing is not null || PathChasing(oc, t)) return true;
        if (o.Ranged) return false;
        if (PursuitSystem.BashesFirst(world, this, oc, in o, other, t)) return true;

        var prev = world.Characters.Previous;
        return oc.Steer is { } st
            && st.LineTarget == t
            && st.LineGeneration == prev[t].Generation
            && world.Tick < st.LineTick
            && !st.LineClear;
    }

    /// <summary>
    /// The room a fighter needs round it to ask: its race's <c>pathfind footprint radius</c> + 2.5 (CombatClass +0x280, <b>Observed</b>, constructor
    /// <c>FUN_14060a9e0</c>).
    /// </summary>
    internal static float BodyRoom(CharacterCold cold) => CombatTuning.Footprint(cold) + 2.5f;

    /// <summary>
    /// State 5's stricter room (<c>CircleStateAI</c> <c>FUN_1402b3180</c>).
    /// </summary>
    public const float CircleRoomFactor = 1.2f;

    /// <summary>
    /// How far above or below a body still counts (the flocking list's height test, <c>FUN_14085a070</c>).
    /// </summary>
    const float FlockHeight = 20;

    /// <summary>
    /// The state of <see cref="NearestFriend"/>'s grid query.
    /// </summary>
    struct FriendScan
    {
        /// <summary>
        /// The combat system, for the enemy test.
        /// </summary>
        public CombatSystem Self;
        /// <summary>
        /// The world the bodies are read from.
        /// </summary>
        public World World;
        /// <summary>
        /// The fighter's slot and its target's slot.
        /// </summary>
        public int Me, Target;
        /// <summary>
        /// The fighter.
        /// </summary>
        public CharacterCold Cold;
        /// <summary>
        /// The fighter's position.
        /// </summary>
        public Vector3 At;
        /// <summary>
        /// The centre distance to the nearest body that is not an enemy so far (99: none).
        /// </summary>
        public float Nearest;
    }

    /// <summary>
    /// The centre distance to the nearest body round fighter <paramref name="i"/> that is not an enemy
    /// (<c>FlockingTools::getDistanceToClosestCharacter</c> over the flocking list, <b>Observed</b>, docs/game/combat.md "Attack slots and
    /// circling"): standing characters within <see cref="FlockHeight"/> in height, an enemy being one the fighter regards as an enemy (the
    /// flocking entry's flag, its slot 125 with the disguise flag set, <c>FUN_14085a070</c>, <b>Verified</b> by decompile;
    /// <see cref="CharacterFacts.RegardsEnemy(World, Dialogue.SquadMemory?, FactionRelations?, int, CharacterCold, int, CharacterCold, bool)"/>),
    /// its target, or one fighting it (engine reading); 99 when none is near. A carried body is not counted (engine choice). Any thread after
    /// Schedule.
    /// </summary>
    float NearestFriend(World world, int i, in CombatSlot s, CharacterCold cold)
    {
        var prev = world.Characters.Previous;
        var scan = new FriendScan
        {
            Self = this,
            World = world,
            Me = i,
            Cold = cold,
            Target = s.TargetSlot,
            At = prev[i].Position,
            Nearest = 99,
        };
        float radius = BodyRoom(cold) * CircleRoomFactor;

        // Nobody beyond the radius on the ground plane changes the answer the caller compares with at most that radius (HasBodyRoom).
        world.Grid.QueryWithin(scan.At.X, scan.At.Z, radius, ref scan, static (int c, ref FriendScan q) =>
        {
            if (c == q.Me || c == q.Target) return;
            var table = q.World.Characters;
            ref readonly var p = ref table.Previous[c];
            if (!p.Alive || MathF.Abs(p.Position.Y - q.At.Y) >= FlockHeight) return;

            float d = Vector3.Distance(p.Position, q.At);
            if (d >= q.Nearest) return;
            if (table.Cold(c) is not { } oc || CombatSteering.OutOfFlock(p, oc)) return;
            ref readonly var o = ref q.Self._read[c];
            if (o.TargetSlot == q.Me && o.TargetGeneration == table.Previous[q.Me].Generation) return;
            if (CharacterFacts.RegardsEnemy(q.World, q.Self.Memory, q.Self.Relations, q.Me, q.Cold, c, oc, disguise: true)) return;

            q.Nearest = d;
        });
        return scan.Nearest;
    }

    /// <summary>
    /// Whether a fighter whose last tick's state is <paramref name="o"/> reaches Act's deciding step this tick (its swing or defence ends now, or an
    /// incoming blow stop-cuts its swing); one walking in to swing or aborting into state 3 decides nothing.
    /// </summary>
    bool MayDecide(World world, int other, in CombatSlot o, int now)
    {
        if (now < o.StunUntil || o.Approaching) return false;
        if (o.ReactTech >= 0) return ReactionEnds(world, other, in o, now, out _);
        if (o.AttackTech < 0) return true;
        if (now >= o.AttackEnd)
        {
            bool full = o.AttackEnd >= FinishTickOf(in o, _techniques[o.AttackTech]);
            return !full || now >= o.DefendReadyTick;
        }

        float incoming = Incoming(world, other, now, out _);
        bool animal = world.Characters.Cold(other)?.Fighter?.IsAnimal == true;
        return !AbortsSwing(in o, animal, now, incoming) && StopsSwing(in o, now, incoming);
    }

    #endregion

    #region Attacker index

    /// <summary>
    /// Who is after whom as of the last tick (<see cref="IndexAttackers"/>).
    /// </summary>
    readonly AttackerIndex _index = new();
    /// <summary>
    /// <see cref="FightersAt"/>'s count per target, made by <see cref="IndexAttackers"/>.
    /// </summary>
    int[] _fightersAt = [];
    /// <summary>
    /// <see cref="InFightMode"/> of each target somebody is after, as <see cref="IndexAttackers"/> found it (<see cref="TargetFights"/>).
    /// </summary>
    bool[] _targetFights = [];

    /// <summary>
    /// Lists who is after whom from the combat state as it stands (<see cref="AttackerIndex"/>), for <see cref="FightersAt"/> and the act's checks;
    /// serial phases only. Combat's schedule builds it for the act; a system asking <see cref="FightersAt"/> in its own schedule before combat's
    /// builds it first.
    /// </summary>
    public void IndexAttackers(World world)
    {
        int n = world.Characters.HighWater;
        _index.Build(_read, world.Characters, world.Grid);
        _indexedTick = world.Tick;
        _indexedSize = n;

        // FightersAt's counts, once per target: asked per attacker, a crowd round one target would walk its list once per member.
        if (_fightersAt.Length < n)
        {
            _fightersAt = new int[Math.Max(n, _fightersAt.Length * 2)];
            _targetFights = new bool[_fightersAt.Length];
        }
        for (int t = 0; t < n; t++)
        {
            bool attacked = !_index.AttackersOf(t).IsEmpty;
            _fightersAt[t] = attacked ? CountFightersAt(world, t) : 0;
            _targetFights[t] = attacked && InFightMode(world.Characters.Cold(t));
        }
    }

    /// <summary>
    /// <see cref="InFightMode"/> of the target <paramref name="t"/> of some fighter as of <see cref="IndexAttackers"/>, for the pursuit, whose
    /// parallel jobs write the steering the test reads.
    /// </summary>
    internal bool TargetFights(int t) => (uint)t < (uint)_targetFights.Length && _targetFights[t];

    /// <summary>
    /// The melee fighters (engaged or circling) at <paramref name="t"/>, as of the last tick: the original's engaged count plus the askers it turned
    /// away (<c>FUN_140666e20</c>). After <see cref="IndexAttackers"/>.
    /// </summary>
    public int FightersAt(World world, int t) => (uint)t < (uint)world.Characters.HighWater && t < _fightersAt.Length ? _fightersAt[t] : 0;

    /// <summary>
    /// The fighters at <paramref name="t"/>: its engaged list (<see cref="Listed"/>, CombatClass +0x200) and the askers it refused on the last tick
    /// (<see cref="CombatSlot.RefusedTick"/>, the overflow counter +0x210/+0x214 swapped each frame by <c>FUN_14060cc50</c>), of those that still
    /// target it.
    /// </summary>
    int CountFightersAt(World world, int t)
    {
        int generation = world.Characters.Previous[t].Generation, count = 0;
        int lastTick = (int)world.Tick - 1;
        foreach (var (_, _, _, other) in _index.AttackersOf(t))
        {
            ref readonly var o = ref _read[other];
            if (o.TargetGeneration != generation || o.Down) continue;
            if (Listed(in o, in _read[t]) || o.RefusedTick >= lastTick) count++;
        }
        return count;
    }

    /// <summary>
    /// Ends the reaction in progress when <see cref="ReactionEnds"/> says so; a plain block's wait arms both <see cref="CombatSlot.ReadyTick"/> and
    /// <see cref="CombatSlot.PauseUntil"/> (<c>FUN_140609c70</c>: +0x148 = 0.2 s and +0x144 = 1), unless <paramref name="skipWait"/> holds for a
    /// mid-defence initiative win (<c>0x140666c77..0x140666da4</c>).
    /// </summary>
    void EndReaction(World world, int i, ref CombatSlot s, int now, float dt, bool skipWait = false)
    {
        if (!ReactionEnds(world, i, in s, now, out bool wait)) return;
        if (wait)
        {
            if (!skipWait)
            {
                int until = now + PauseTicks(CombatTuning.AfterBlockPause, dt);
                s.ReadyTick = Math.Max(s.ReadyTick, until);
                s.PauseUntil = Math.Max(s.PauseUntil, until);
            }

            // Plain block leaves the active list without clearing +0x150 (FUN_140609c70 -> removeAnimation); getAnimationProgress returns 1.01.
            if (s.ReactTech >= 0 && _techniques[s.ReactTech] is { IsBlock: true, IsDodge: false })
            {
                s.HeldBlockTech = s.ReactTech;
                s.HeldBlockStart = s.ReactStart;
                s.HeldBlockTicks = s.ReactTicks;
                s.HeldBlockExactTicks = s.ReactExactTicks;
                s.HeldBlockEnded = true;
            }
        }

        s.ReactTech = -1;
    }

    #endregion

    #region Reactions

    /// <summary>
    /// A swing at the fighter whose blow has not landed yet: the attacker, its attack number, the blow, its progress (<see cref="SwingProgress"/>, 1
    /// or more on the tick it lands) and that tick.
    /// </summary>
    readonly record struct IncomingBlow(int Attacker, int Seq, int Blow, float Progress, int Lands);

    /// <summary>
    /// The swing at <paramref name="i"/> that is furthest on (the original's followed attacker +0x1a8, <c>FUN_140665e00</c>: the largest progress),
    /// from those swinging at it within ReactionScanRadius whose blow has not landed. An exact tie keeps <paramref name="keep"/>, else the lower slot
    /// (the original's <c>&lt;=</c> keeps one stable; Meitou's grid order is not, so the slot breaks it). <paramref name="landing"/>: a blow landing
    /// now counts (the hold, and the update, which waits for it); a defence starts only among 0 &lt; v &lt; 1. Attacker -1: nobody.
    /// </summary>
    IncomingBlow MostAdvanced(World world, int i, int now, int keep, bool landing)
    {
        var prev = world.Characters.Previous;
        var range = world.Grid.Range(prev[i].Position.X, prev[i].Position.Z, CombatTuning.ReactionScanRadius);
        int generation = prev[i].Generation;
        var best = new IncomingBlow(-1, 0, 0, 0, 0);
        foreach (var (_, x, z, other) in _index.AttackersOf(i))
        {
            if (other == i || !range.Holds((x, z))) continue;
            ref readonly var a = ref _read[other];
            if (a.AttackTech < 0 || a.NextBlow == 0 || a.TargetGeneration != generation || a.AttackTicks <= 0) continue;

            // A blow is on its way until the attacker's state shows it struck (a far attacker strikes at its own step, after the landing tick;
            // strikes apply after every Act).
            int lands = StrikeTickOf(in a, _techniques[a.AttackTech], a.NextBlow);
            float v = SwingProgress(in a, now);
            if (v <= 0 || !landing && v >= 1) continue;
            if (best.Attacker >= 0 && !Ahead(v, other, in best, keep)) continue;
            best = new IncomingBlow(other, a.AttackSeq, a.NextBlow, v, lands);
        }
        return best;
    }

    /// <summary>
    /// Whether a blow at <paramref name="v"/> of its swing by <paramref name="other"/> comes before <paramref name="best"/>: further along, or as far
    /// and from the kept attacker or a lower slot.
    /// </summary>
    static bool Ahead(float v, int other, in IncomingBlow best, int keep) =>
        v > best.Progress || v == best.Progress && best.Attacker != keep && (other == keep || other < best.Attacker);

    /// <summary>
    /// Whether the reaction in progress ends this tick (<c>FUN_14060a190</c> / <c>FUN_140609c70</c>, <b>Verified</b>, docs/game/combat.md "Pacing"),
    /// and whether the 0.2 s +0x148/+0x144 wait follows: a dodge (<c>param_2 = 1</c>) ignores incoming count and runs until its clip passes 0.98
    /// (state 4, deciding at once); a plain block (<c>param_2 = 0</c>) is held while blows are on the way and ends with the wait once none are.
    /// </summary>
    bool ReactionEnds(World world, int i, in CombatSlot s, int now, out bool wait)
    {
        wait = false;
        if (s.ReactTech < 0) return false;
        if (_techniques[s.ReactTech].IsDodge) return now - s.ReactStart > HitOutcomes.DodgeTo * s.ReactLength;
        if (MostAdvanced(world, i, now, s.ReactedSlot, landing: true).Attacker >= 0) return false;

        wait = true;
        return true;
    }

    /// <summary>
    /// Starts a defence against the swing furthest on (the original's <c>FUN_140609290</c>): only once that swing is 0.1 of the way to its blow and
    /// the fighter is in that attacker's attack zone list (<c>FUN_140608460</c>); else it tries again in 0.1 s. A blow decided again rolls afresh.
    /// </summary>
    /// <param name="stumbling">A break-out from a stumble that won its roll: the reaction is one of the <c>is stumble dodge</c> rows, without a
    /// block or dodge roll.</param>
    void React(World world, int i, ref CombatSlot s, CharacterCold cold, ulong key, int now, float dt, EffectBuffer effects,
        bool stumbling = false)
    {
        var swing = MostAdvanced(world, i, now, s.ReactedSlot, landing: false);
        if (swing.Attacker < 0) return;

        // The start writes the current technique (+0x150) whatever comes of it: the defence picked, or none when it is too early, the roll fails or
        // the defender is an animal (FUN_140609290, Verified). So the next attack choice has no last technique to weigh down.
        s.LastTech = -1;
        if (!stumbling && cold.Fighter!.IsAnimal)
        {
            // An animal never defends: checked before Startable (0x1406093a6..0x1406093bf, Verified); holds off the next try without clearing AskTick.
            s.ReactedSlot = swing.Attacker;
            s.DefendReadyTick = now + (int)MathF.Ceiling(CombatTuning.AnimalNoDefenceSeconds / dt);
            s.ClearHeldBlock();
            return;
        }
        if (!Startable(in swing, i))
        {
            s.DefendReadyTick = now + (int)MathF.Ceiling(CombatTuning.EarlyDefenceSeconds / dt);
            s.ClearHeldBlock();
            return;
        }
        StartDefence(world, i, ref s, cold, key, now, dt, effects, in swing, stumbling, reconsider: false);
    }

    /// <summary>
    /// The defence update (<c>FUN_140609c70</c>): a defence follows the swing furthest on (a dodge too, so it turns to it and updates the attack target);
    /// for a block, it turns towards the followed attacker first (<c>lookatTarget</c> before <c>convertCutDirection</c>, unless holding a rear block),
    /// and when that swing or its blow changes, or every 1 s, it starts a new defence if the blow's side differs from the block's. A block of the same
    /// side carries on; a dodge is never re-picked. While a blow lands nothing changes: the original stores a swing's progress and resolves its blow in
    /// one update (<c>FUN_14060d6a0</c>), so a defence never turns to the next swing before the blow it met is resolved.
    /// </summary>
    void Reconsider(World world, int i, ref CombatSlot s, CharacterCold cold, ulong key, int now, float dt, EffectBuffer effects)
    {
        // Strikes apply after every Act, so a blow landing now has still to meet the block as it stands.
        var swing = MostAdvanced(world, i, now, s.ReactedSlot, landing: true);
        if (swing.Attacker < 0 || now >= swing.Lands) return;
        bool changed = swing.Attacker != s.ReactedSlot || swing.Seq != s.ReactedSeq || swing.Blow != s.ReactedBlow;
        s.ReactedSlot = swing.Attacker;
        s.ReactedSeq = swing.Seq;
        s.ReactedBlow = swing.Blow;

        var prev = world.Characters.Previous;
        if (changed) RetargetOnBlock(ref s, swing.Attacker, prev[swing.Attacker].Generation);

        // CombatClass::blockState (FUN_140609c70) calls lookatTarget before convertCutDirection, synchronously updating the facing unless holding a
        // rear block (directions 7/8/9); write Next[i].Yaw so BlowSide, ChooseDefence and ApplyBlow read the turned heading this tick.
        float? faceYaw = null;
        if (DefenceFaces(s.ReactTech) && TurnsTo(prev[i].Position, prev[swing.Attacker].Position, out var faceDir))
        {
            faceYaw = StrictMathF.Atan2(faceDir.X, faceDir.Y);
            world.Characters.Next[i].Yaw = faceYaw.Value;
        }

        if (_techniques[s.ReactTech].IsDodge || !changed && now < s.ReactCheckTick) return;

        s.ReactCheckTick = now + (int)MathF.Ceiling(CombatTuning.DefenceRecheckSeconds / dt);
        if (_techniques[s.ReactTech].AttackDirection1 == BlowSide(world, i, in swing, faceYaw)) return;
        if (!Startable(in swing, i))
        {
            // A new start that fails (too early, or not in the attacker's zone) ends the defence (state 4) and clears +0x150 (FUN_140609290).
            s.ReactTech = -1;
            s.ClearHeldBlock();
            s.DefendReadyTick = now + (int)MathF.Ceiling(CombatTuning.EarlyDefenceSeconds / dt);
            return;
        }
        StartDefence(world, i, ref s, cold, key, now, dt, effects, in swing, stumbling: false, reconsider: true, faceYaw: faceYaw);
    }

    /// <summary>
    /// Updates the fight target to the followed attacker when starting or switching a defence (<c>CombatClass::initialiseBlock</c> /
    /// <c>CombatClass::blockState</c> -> <c>setAttackTarget</c>, <b>Verified</b>), leaving a player-picked focused target
    /// (<see cref="CombatSlot.Picked"/> / <see cref="CombatSlot.TaskSlot"/>) intact so the next pick returns to it.
    /// </summary>
    static void RetargetOnBlock(ref CombatSlot s, int attacker, int generation)
    {
        if (s.Ranged || s.TargetSlot == attacker && s.TargetGeneration == generation) return;

        s.TargetSlot = attacker;
        s.TargetGeneration = generation;
        s.Engaged = false;
        s.Approaching = false;
    }

    /// <summary>
    /// The defence start's tests on the swing it picked (<c>FUN_140609290</c>): the fighter is in the attacker's zone list and the swing is 0.1 of
    /// the way to its blow.
    /// </summary>
    bool Startable(in IncomingBlow swing, int i) => _zones.Contains(swing.Attacker, i) && swing.Progress >= CombatTuning.DefenceStartProgress;

    /// <summary>
    /// The side the blow comes from as the fighter stands now (<c>FUN_140436520</c>): the swing's own direction, or its rear counterpart when the
    /// attacker is behind. <paramref name="yawOverride"/> carries a synchronous block-update turn from this tick (<see cref="Reconsider"/>).
    /// </summary>
    int BlowSide(World world, int i, in IncomingBlow swing, float? yawOverride = null)
    {
        var prev = world.Characters.Previous;
        var tech = _techniques[_read[swing.Attacker].AttackTech];
        return HitOutcomes.Facing(tech.DirectionOf(swing.Blow),
            HitOutcomes.Behind(prev[swing.Attacker].Position, prev[i].Position, yawOverride ?? prev[i].Yaw));
    }

    #endregion

    #region Defence

    /// <summary>
    /// Starts the defence against <paramref name="swing"/>: the reaction roll, the technique for the blow's side (none tried again for a while after
    /// a failure), its clip at once, and the fight target updated to the followed attacker (<see cref="RetargetOnBlock"/>). A plain block whose clip
    /// name matches an active held plain block keeps its progress (<c>runCombatAnim</c>, <c>FUN_140609290</c> -> <c>FUN_1405b7600</c>).
    /// </summary>
    void StartDefence(World world, int i, ref CombatSlot s, CharacterCold cold, ulong key, int now, float dt, EffectBuffer effects,
        in IncomingBlow swing, bool stumbling, bool reconsider, float? faceYaw = null)
    {
        s.ReactedSlot = swing.Attacker;
        s.ReactedSeq = swing.Seq;
        s.ReactedBlow = swing.Blow;
        int pick = ChooseDefence(world, i, cold, key, now, in swing, stumbling, faceYaw);

        // No technique (a failed roll) or a dodge trains dodge against the attacker's rating (FUN_140609290 -> FUN_1408c6360, Verified);
        // arg carries attacker slot + 1 so sparring XP scales.
        if (pick < 0 || _techniques[pick].IsDodge)
            effects.Emit(i, i, DodgeXpEffect, 0, new Vector3(_read[swing.Attacker].AttackSkill, pick < 0 ? 0 : 1, 0), swing.Attacker + 1);

        if (pick < 0)
        {
            // No defence (a failed roll or no row for the side, alike: FUN_140887970 returns none for both): none is tried again for a while (the
            // original's +0x14c) and +0x150 is cleared.
            s.DefendReadyTick = now + (int)MathF.Ceiling(CombatTuning.NoDefenceSeconds / dt);
            s.ClearHeldBlock();
            if (reconsider) s.ReactTech = -1;   // the failed new start ends the defence (state 4, FUN_140609c70)
            return;
        }

        RetargetOnBlock(ref s, swing.Attacker, world.Characters.Previous[swing.Attacker].Generation);
        s.AskTick = 0;
        s.ReactCheckTick = now + (int)MathF.Ceiling(CombatTuning.DefenceRecheckSeconds / dt);
        s.DefendReadyTick = Math.Max(s.DefendReadyTick, now + (int)MathF.Ceiling(CombatTuning.DefenceStartedSeconds / dt));
        if (pick == s.ReactTech) return;   // the same technique again: its clip plays on (FUN_1405b7600 finds the playing layer)

        var reaction = _techniques[pick];
        if (reaction is { IsBlock: true, IsDodge: false } && s.HeldBlockTech >= 0 && !s.HeldBlockEnded
            && _techniques[s.HeldBlockTech].AnimName == reaction.AnimName)
        {
            // Matching plain block still in the active list (e.g. after a stumble): runCombatAnim continues its progress (FUN_140609290).
            s.ReactTech = pick;
            s.ReactStart = s.HeldBlockStart;
            s.ReactTicks = s.HeldBlockTicks;
            s.ReactExactTicks = s.HeldBlockExactTicks;
            s.HeldBlockTech = pick;
            return;
        }

        float exact = ExactTicks(reaction, PlayRate(world, i, cold, reaction, attack: false), dt, cold);
        int ticks = Math.Max(2, (int)MathF.Ceiling(exact));

        // A successful roll can still be too late to reach the block or dodge window before impact.
        s.ReactTech = pick;
        s.ReactStart = now;
        s.ReactTicks = ticks;
        s.ReactExactTicks = exact;
        if (reaction is { IsBlock: true, IsDodge: false })
        {
            s.HeldBlockTech = pick;
            s.HeldBlockStart = now;
            s.HeldBlockTicks = ticks;
            s.HeldBlockExactTicks = exact;
            s.HeldBlockEnded = false;
        }
        else s.ClearHeldBlock();
    }

    /// <summary>
    /// The block or dodge roll against the swing's attacker, and the technique it picks for the blow's side (-1: none), as the defence filters leave
    /// it (<see cref="ICombatDefenceFilter"/>); each decision draws afresh (the tick salts the blow's counter).
    /// </summary>
    int ChooseDefence(World world, int i, CharacterCold cold, ulong key, int now, in IncomingBlow swing, bool stumbling, float? faceYaw = null)
    {
        var table = world.Characters;
        ref readonly var attack = ref _read[swing.Attacker];
        var fighter = cold.Fighter!;
        float meleeDefence = cold.Stats![StatsEnumerated.MeleeDefence];   // the block contest reads it raw (FUN_1408862d0)
        ulong counter = CombatRolls.BlowCounter(swing.Attacker, attack.AttackSeq, swing.Blow, 0) ^ (ulong)(uint)now * 0x9E3779B97F4A7C15UL;
        float chanceRoll = CombatRolls.Float(world.Seed, key, CombatRoll.Block, counter);
        float pickRoll = CombatRolls.Float(world.Seed, key, CombatRoll.Reaction, counter);
        float block, dodge = 0;
        if (fighter.CanBlock)
        {
            float d = DefenceFormulas.Defence(meleeDefence, fighter.Weapon!.Stats.DefenceMod, true,
                fighter.DefenceBonus + IndoorsMod(world, i, fighter), Guarding(cold));
            block = DefenceFormulas.BlockChance(d, attack.AttackSkill, _combat);
            if (table.Cold(swing.Attacker)?.Fighter is { Unarmed: true, IsAnimal: false })
                block *= DefenceFormulas.FistBlockFactor(cold.Stats![StatsEnumerated.MartialArts]);
        }
        else
        {
            block = 0;
            dodge = DefenceFormulas.BlockChance(DodgeRating(cold, guard: true), attack.AttackSkill, _combat, 0, 95);
        }
        int direction = BlowSide(world, i, in swing, faceYaw);

        // A weapon of a data-named class without a stumble dodge of its own breaks out with its own category's (Meitou; -1: no fallback).
        int stumbleFallback = fighter.Weapon?.Data is { ClassCategory: not null } classed ? classed.SkillCategory : -1;
        int category = MovesCategory(fighter, fighter.TechniqueCategory);
        int pick = TechniqueChooser.ChooseReaction(_techniques, category, cold.Medical!.Prone, fighter.CanBlock, direction, block, dodge, chanceRoll,
            pickRoll, stumbling, stumbleFallback);
        if (!world.CombatDefenceFilters.Active) return pick;

        var ask = new DefenceChoiceAsk(world.Tick, table.IdOf(i), table.IdOf(swing.Attacker), attack.AttackSeq, swing.Blow, direction, stumbling,
            block, dodge, pick);
        return world.CombatDefenceFilters.Pass(world, _techniques, fighter.CanBlock, ask);
    }

    #endregion

}
