using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Weather;
using WorldLayout = Meitou.Data.World.WorldLayout;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// The bodies of the characters (stage 7, docs/game/character-stats.md): every tick it runs each living character's <see cref="MedicalState.Tick"/>
/// (blood, bleeding, part healing, hunger, the knock-out timer), sets the top speed from the speed chain (<see cref="Speed.Run"/>: athletics, legs,
/// hunger, encumbrance) and stops a character that has just been knocked out or has died. It runs in the Act phase, before the animation system, and
/// writes only its own slots. A corpse lying free is removed <see cref="CorpseHours"/> game hours after it died (<see cref="SlowWorld"/>), one
/// luckyren Mode burst at the end of its tick (<see cref="Burst"/>).
/// </summary>
/// <remarks>
/// The medical tick takes the tick's seconds of character time (<see cref="World.TickSeconds"/>, character-stats.md "Time"); hunger converts them to
/// game hours. <see cref="BodyTimeScale"/> multiplies the time of the part and blood rates (not hunger or the knock-out timer), see
/// <see cref="MedicalContext.BodyTimeScale"/>. The bed a character lies in comes from <paramref name="db"/> (none without it).
/// </remarks>
public sealed class BodySystem(GameConstants constants, BodyOptions? options = null, float bodyTimeScale = 1, GameDatabase? db = null) : ITickSystem
{
    /// <summary>
    /// Game hours in one tick of the default length: 11/36000 h is 1/30 game s at the Verified 1200/11 s per game hour (<c>GameClock</c>). It
    /// converts a time kept in <see cref="World.ClockTick"/>, never one in <see cref="World.Tick"/>, whose length changes under Slowshift.
    /// </summary>
    public const float HoursPerTick = 11f / 36000;

    /// <summary>
    /// How long a corpse lies before it decays, in game hours (<c>FUN_1405ccd90</c>, <b>Verified</b> literal: "corpse decayed" past 12).
    /// </summary>
    public const float CorpseHours = 12;
    /// <summary>
    /// <see cref="CorpseHours"/> in ticks of the default tick length; <see cref="CorpseTicksOf"/> takes the world's.
    /// </summary>
    public const long CorpseTicks = (long)(CorpseHours / HoursPerTick);

    /// <summary>
    /// While a corpse is carried or held in a bed or cage its clock is kept at most this many game hours old (<c>FUN_1405ccd90</c>, <b>Verified</b>
    /// literal).
    /// </summary>
    public const float HeldCorpseHours = 6;

    /// <summary>
    /// The steps of <see cref="World.ClockTick"/> 12 game hours take (<see cref="World.SecondsPerGameHour"/>).
    /// </summary>
    public static long CorpseTicksOf(World world) => CorpseTicksAt(world.Settings.TickSeconds);

    /// <summary>
    /// <see cref="CorpseHours"/> in ticks of <paramref name="tickSeconds"/> long (a replica's clock knows the tick length without a world).
    /// </summary>
    public static long CorpseTicksAt(float tickSeconds) => (long)(CorpseHours * World.SecondsPerGameHour / tickSeconds);

    /// <summary>
    /// The rigs the characters are drawn with, for the size of their body meshes (<see cref="MedicalClock.InView"/>); null: everyone's is a person's.
    /// </summary>
    internal Data.Characters.CharacterRigs? Rigs { get; init; }

    /// <summary>
    /// The CONSTANTS the medical tick and the XP rates read.
    /// </summary>
    public GameConstants Constants { get; } = constants;
    /// <summary>
    /// The body options every character's medical tick gets.
    /// </summary>
    public BodyOptions Options { get; } = options ?? BodyOptions.Default;

    /// <summary>
    /// Takes the camera view commands: the last one is kept and set as the world's view.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var c in commands)
            if (c is CameraViewCommand v) world.View = v;
    }

    /// <summary>
    /// The <see cref="MedicalContext.BodyTimeScale"/> every character gets (default 1: the documented rates).
    /// </summary>
    public float BodyTimeScale { get; } = bodyTimeScale;
    /// <summary>
    /// The XP rates and level-ups of training.
    /// </summary>
    readonly XpService _xp = new(constants, options ?? BodyOptions.Default);

    /// <summary>
    /// A bed record's kind and healing value without research (<see cref="BedOf"/>); filled from the parallel phase.
    /// </summary>
    readonly ConcurrentDictionary<string, (BedKind Kind, float Factor)> _beds = new();

    /// <summary>
    /// How far from a bed's spot an AI sleeper counts as lying in it (it sleeps at the spot without being held in the bed).
    /// </summary>
    const float BedReach = 3;

    /// <summary>
    /// The health word tooltip's "Recovery rate: {1}x" (<c>FUN_14088a8f0</c>): in a bed (state 1) of class 6 whose rate is above 1, that rate; null
    /// otherwise. A repair bed has none.
    /// </summary>
    public float? BedRecoveryRate(World world, CharacterCold cold, in CharacterHot n) =>
        cold.InSomething == Locks.HeldState.Bed && BedOf(world, cold, in n) is (BedKind.Bed, var factor) && factor > 1 ? factor : null;

    /// <summary>
    /// The bed a character lies in (character state 1; <c>FUN_140652000</c>, character-stats.md "Beds"): the one it is held in (the player's beds,
    /// <see cref="Locks.BedSystem"/>), else for an AI asleep at its home's bed spot the bed fixture there. Its kind is the functionality's
    /// <c>function</c> (6 BF_BED, 25 BF_SKELETON_BED) and its factor the Building's <c>+0x3c0</c>: <c>output rate</c> x <c>production mult</c> x the
    /// research production multiplier, for a repair bed times its condition x power share (<see cref="RepairShare"/>), for a BF_BED times the bed or
    /// bedroll heal rate (<see cref="World.BedHealRate"/>). None outside a bed.
    /// </summary>
    (BedKind Kind, float Factor) BedOf(World world, CharacterCold cold, in CharacterHot n)
    {
        if (db is null) return (BedKind.None, 1);
        var fixture = cold.InSomething == Locks.HeldState.Bed && cold.InWhat is { } id ? world.Fixtures.Find(id)
            : n.Task == (byte)CharacterTask.Rest && cold.Ai?.Behaviour == AiBehaviour.Sleep ? world.Fixtures.BedAt(n.Position, BedReach) : null;
        if (fixture is null) return cold.InSomething == Locks.HeldState.Bed ? (BedKind.Bed, 1) : (BedKind.None, 1);

        return BedEffect(world, fixture);
    }

    /// <summary>
    /// The same effective multiplier for a sleeper and the selected bed's panel, including research and server rules.
    /// </summary>
    internal (BedKind Kind, float Factor) BedEffect(World world, Locks.Fixture fixture)
    {
        if (db is null) return (BedKind.None, 1);

        var (kind, factor) = _beds.GetOrAdd(fixture.RecordId, rid =>
        {
            if (db.Find(rid) is not { } bed) return (BedKind.Bed, 1);
            foreach (var f in bed.GetReferences("functionality").Select(r => db.Find(r.TargetStringId)))
                if (f?.GetInt("function") is (int)BedKind.Bed or (int)BedKind.RepairBed)
                    return ((BedKind)f.GetInt("function"), bed.GetFloat("output rate", 1) * f.GetFloat("production mult", 1));
            return (BedKind.Bed, bed.GetFloat("output rate", 1));
        });
        factor *= world.Players.UpgradeOf(fixture.RecordId, fixture.Owner).ProductionMult;
        if (kind == BedKind.RepairBed) factor *= RepairShare(world, fixture);
        else factor *= world.BedHealRate(fixture.Bed.OnFloor);

        return (kind, factor);
    }

    /// <summary>
    /// A repair bed's slot 0x368 (<c>FUN_140296e00</c> of the <c>UseableStuff</c> the factory makes for function 25, <b>Verified</b>): its
    /// condition (construction progress / target, at most 1) x the granted share of its draw, 1 with no draw; so a damaged bed repairs slower and an
    /// unpowered one not at all. A bed with no machine (a town's placed one) reads 1.
    /// </summary>
    static float RepairShare(World world, Locks.Fixture bed) =>
        world.Machines.Find(bed.Building) is { } m ? m.Health * m.Power : 1;

    /// <summary>
    /// A living animal grows (<c>CharacterAnimal</c> slot 0xe8, <c>FUN_1405cdf00</c>, docs/game/animals.md "Ageing", <b>Observed</b>): while its age
    /// is below <see cref="AnimalData.GrowUntil"/> it gains <paramref name="dt"/> / (day length x <c>lifespan</c>) per update. The age is its stats
    /// multiplier; its size lerp(age, scale min, scale max) is the parts' HP multiplier, the blood capacity's and the hunger rate's k at once (the
    /// original reads slot 0x390 each time); a multiplier a code mod raised grows with it (<see cref="MedicalState.SetAnimalBody"/>). The drawn size
    /// follows only in steps: once the age has moved more than 0.05 past
    /// <see cref="CharacterCold.ShownAge"/> it is noted, and below 0.95 the look is refreshed to it.
    /// </summary>
    static void Age(CharacterCold cold, AnimalData animal, CharacterStats stats, float dt)
    {
        if (stats.Scale >= AnimalData.GrowUntil || animal.AgePerSecond <= 0) return;
        SetAnimalAge(cold, stats.Scale + dt * animal.AgePerSecond);
    }

    /// <summary>
    /// Updates an animal's live age, stat multiplier and medical size through the growth path. An explicit debug edit also refreshes the drawn
    /// size immediately, in either direction; natural growth keeps its stepped refresh below 0.95. No wounds, blood or base skills are changed.
    /// Returns false for an incomplete animal body or an invalid age.
    /// </summary>
    public static bool SetAnimalAge(CharacterCold cold, float age, bool refreshLook = false)
    {
        if (!float.IsFinite(age) || age < 0 || cold is not { Animal: { } animal, Stats: { } stats, Medical: { } medical }) return false;

        stats.Scale = age;
        medical.SetAnimalBody(animal.Scale(age), animal.HpMult);
        if (refreshLook || age - cold.ShownAge > AnimalData.ResizeStep && age < AnimalData.ResizeBelow) cold.ShownAge = age;
        return true;
    }

    /// <summary>
    /// The character loop's update budgets, for the second add to the medical time (<see cref="MedicalContext.BudgetSeconds"/>); run by
    /// <see cref="Schedule"/>.
    /// </summary>
    readonly MedicalTimeBudget _medicalBudget = new();

    /// <summary>
    /// Per slot: not safe to get up this tick (<see cref="MedicalContext.PlayDead"/>), from <see cref="Schedule"/>.
    /// </summary>
    bool[] _playDead = [];

    /// <summary>
    /// Per slot: the get-up test could not be asked this tick (<see cref="MedicalContext.GetUpUnasked"/>), from <see cref="Schedule"/>.
    /// </summary>
    bool[] _unasked = [];

    /// <summary>
    /// Whether the character in <paramref name="slot"/> had an update budget's turn this tick (<see cref="MedicalTimeBudget.HadTurn"/>): its sight
    /// pass takes its next sensed character then.
    /// </summary>
    public bool UpdateTurn(int slot) => _medicalBudget.HadTurn(slot);

    /// <summary>
    /// Slots whose medical turn permits a sight reaction, in the order the dialogue system consumes them.
    /// </summary>
    internal List<int> SightTurns => _medicalBudget.Observers;

    /// <summary>
    /// The in-view flag of the character in <paramref name="slot"/> (of <paramref name="generation"/>) as this frame's update pass set it
    /// (<see cref="MedicalTimeBudget.InViewThisFrame"/>; null: not looked at).
    /// </summary>
    internal bool? InViewThisFrame(int slot, int generation) => _medicalBudget.InViewThisFrame(slot, generation);

    /// <summary>
    /// The update budgets' turns of this tick (<see cref="MedicalTimeBudget"/>); then who may not get up this tick: a knocked-out person (not an
    /// animal, not in a bed or a cage) whose knockout ends or is over, or who plays dead, when <see cref="SafeToGetUp"/> fails, and who is kept
    /// down until it has looked (<see cref="Unasked"/>). Serial, from the last tick's state.
    /// </summary>
    public void Schedule(World world)
    {
        _medicalBudget.Run(world);
        var table = world.Characters;
        if (_playDead.Length < table.HighWater) Array.Resize(ref _playDead, table.HighWater);
        if (_unasked.Length < table.HighWater) Array.Resize(ref _unasked, table.HighWater);
        Array.Clear(_unasked, 0, table.HighWater);
        var combat = world.SystemOf<Combat.CombatSystem>();
        var prevAlive = table.PreviousAlive;
        var held = table.ColumnOf(ColdColumn.Held);
        var posture = table.ColumnOf(ColdColumn.Posture);
        const byte mask = (byte)PostureBits.Incapacitated;
        const byte wanted = (byte)PostureBits.Unconscious;

        // Clear _playDead for slots no longer unconscious, then evaluate only unconscious non-held living slots.
        for (int i = 0; i < table.HighWater; i++)
        {
            if (_playDead[i] && ((posture[i] & mask) != wanted || prevAlive[i] == 0 || held[i] != 0)) _playDead[i] = false;
        }

        foreach (int i in table.MaskSlots(ColdColumn.Posture, mask, wanted))
        {
            bool was = _playDead[i];
            _playDead[i] = false;
            if (prevAlive[i] == 0 || held[i] != 0
                || table.Cold(i) is not { Animal: null, Medical: { Unconscious: true, Dead: false, HasStatsObject: true } medical } cold)
                continue;

            // One playing dead looks again whether it is safe on its periodic turns, whose posture block chooses it (FUN_1405d00b0, Verified).
            // A pending wake from being eaten (Character +0xec playerWantsMeToGetUp) overrides isItSafeToGetUp so the character wakes instead of
            // entering or staying in PlayingDead.
            if (medical.PendingStandUp is not null) continue;
            if (medical.PlayingDead && was && !cold.PeriodicDue)
            {
                _playDead[i] = true;
                continue;
            }
            if (Unasked(world, combat, i, cold))
            {
                _unasked[i] = true;
                continue;
            }

            // The window is the longest step Act may take (a far or skipped character's), so a knockout on a timer is asked on the tick it ends.
            float step = Math.Max(world.SpeedSteps, world.StepTicks(i)) * world.TickSeconds;
            if (medical.PlayingDead || medical.WakesWithin(step + cold.MedicalBudgetSeconds)) _playDead[i] = !SafeToGetUp(world, combat, i, cold);
        }
    }

    /// <summary>
    /// The get-up test cannot be asked yet (<see cref="MedicalContext.GetUpUnasked"/>): the knocked-out person's last look faded its senses, so the
    /// counts are those of its last pass before the knockout, or none, where the original's test reads the pass of the tick its medical update
    /// ended the knockout (docs/game/ragdolls.md "Playing dead"). A vital part or the blood ends a knockout on the tick it heals, which no window
    /// foresees; the character lies on until its next look (<c>AggroSystem.AwakeLying</c>). Not for one that is never asked (carried, a slave),
    /// nor without senses at all.
    /// </summary>
    static bool Unasked(World world, Combat.CombatSystem? combat, int me, CharacterCold cold) =>
        combat is not null && !cold.Medical!.PlayingDead && cold.SlaveState != 1 && cold.CarriedBy.IsNone
            && CharacterFacts.Senses(world, me) is { Faded: true };

    /// <summary>
    /// <c>Character::isItSafeToGetUp</c> (docs/game/ragdolls.md "Playing dead", <b>Observed</b>): a slave, or no enemy sensed, or a conscious ally
    /// sensed. A carried character is not asked: the original's get-up test fails for it (<c>FUN_140598c20</c>, <b>Verified</b>), and its senses
    /// only fade, so the counts it keeps are not for this test.
    /// </summary>
    static bool SafeToGetUp(World world, Combat.CombatSystem? combat, int me, CharacterCold cold)
    {
        if (cold.SlaveState == 1 || combat is null || !cold.CarriedBy.IsNone) return true;
        var (enemies, _, allies) = Senses(world, combat, me, cold);
        return enemies == 0 || allies > 0;
    }

    /// <summary>
    /// The sense counts playing dead and the ordered get-up read (<c>SensoryData</c> <c>numEnemies</c>, <c>numNeutrals</c>,
    /// <c>numConsciousAllies</c>, tallied by <c>FUN_1408593d0</c> and <c>FUN_1408580d0</c>, <b>Verified</b>): the character's senses as of its last
    /// look (<see cref="CharacterFacts.Senses"/>); none before it.
    /// </summary>
    internal static (int Enemies, int Neutrals, int Allies) Senses(World world, Combat.CombatSystem combat, int me, CharacterCold cold) =>
        CharacterFacts.Senses(world, me) is { } b ? (b.Enemies, b.Neutrals, b.Allies) : (0, 0, 0);

    /// <summary>
    /// Getting up on the player's order (<c>Task_GetUp</c> start <c>FUN_14033ca10</c> with <c>playerWantsMeToGetUp</c>, then <c>FUN_1408c6780</c>,
    /// <b>Observed</b>; the Toughness tooltip's "Get up and fight instead of playing dead"): with an enemy or neutral sensed and no conscious ally,
    /// toughness gains <see cref="XpService.ToughnessFromGettingUp"/> for the enemies sensed.
    /// </summary>
    internal void GotUpByOrder(World world, int slot, CharacterCold cold)
    {
        cold.OrderedUp = true;
        if (world.SystemOf<Combat.CombatSystem>() is not { } combat || cold is not { Stats: { } stats, Race: { } race, Medical: { } medical }) return;
        var (enemies, neutrals, allies) = Senses(world, combat, slot, cold);
        if (enemies + neutrals >= 1 && allies == 0) _xp.ToughnessFromGettingUp(stats, race, medical, enemies);
    }

    /// <summary>
    /// Steps the body of every live, stepping character in <paramref name="part"/>.
    /// </summary>
    public void Act(World world, Partition part, EffectBuffer effects)
    {
        List<MedicalEvent>? events = null;
        foreach (int i in world.Awake(part)) ActOn(world, i, ref events, effects);
    }

    /// <summary>
    /// The effect of a part a worsening wound cut off in the tick (<see cref="Effect.Arg"/> the part, <see cref="Effect.Amount"/> 1 when the
    /// character was conscious at the cut), committed by <see cref="Apply"/>.
    /// </summary>
    const int SeveredEffect = 1;

    /// <summary>
    /// Commits a part a worsening wound cut off (<see cref="SeveredEffect"/>): what every cut does (<see cref="LimbCut"/>), the limb's item dropping
    /// (the wound tick <c>FUN_14064f5c0</c> severs with the item flag 1, <b>Verified</b> by decompile).
    /// </summary>
    public void Apply(World world, in Effect effect)
    {
        if (effect.Kind != SeveredEffect || world.Characters.Cold(effect.Target) is not { Medical: { } medical } cold) return;

        var cut = new MedicalEvent(MedicalEventKind.PartSevered, effect.Arg) { Conscious = effect.Amount > 0 };
        LimbCut.Apply(world, effect.Target, cold, medical, cut, _xp, limbDrops: true);
    }

    /// <summary>
    /// One character's body step: its medical tick with the context of the moment, its speeds, the XP of moving and sneaking, and the stops a
    /// knockout or death makes; a part cut off goes to <paramref name="effects"/>. <paramref name="events"/> is the reused list of the medical events.
    /// </summary>
    void ActOn(World world, int i, ref List<MedicalEvent>? events, EffectBuffer effects)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var cold = table.Cold(i)!;
        if (cold.Medical is not { } medical || cold.Race is not { } race || cold.Stats is not { } stats) return;
        ref var n = ref table.Next[i];
        if (medical.Dead && cold.DiedTick < 0) cold.DiedTick = world.ClockTick;   // also when something outside the tick killed it (a hit)
        StopIncapacitated(table, i, cold, medical, ref n);
        SheatheRagdolled(cold);
        if (medical.Dead) return;
        bool squad = world.Players.Includes(cold);
        stats.XpRate = squad ? Options.SquadXp : Options.OthersXp;
        stats.SkillXpRates = squad ? Options.SquadSkillXp : null;
        if (!TryStartStep(world, i, cold, medical, out float dt)) return;
        if (cold.Animal is { } animal) Age(cold, animal, stats, dt);

        // The light level the stat multiplier's light term reads (the original's Character +0xd8, kept by the senses).
        medical.Light = world.Sight.Light(i);

        bool carrying = !cold.Carrying.IsNone;
        float encumbrance = EncumbranceOf(world, cold, medical, stats, carrying);
        var ctx = ContextOf(world, i, cold, medical, race, stats, in n, encumbrance);
        float senseDt = SenseTime(cold, dt);
        cold.MedicalBudgetSeconds = 0;

        // The combat system's own context (hits) reads the encumbrance from the fighter, so it matches the one used here.
        if (cold.Fighter is { } fighter) fighter.EncumbranceFactor = encumbrance;
        if (world.BloodMarks is { } marks && medical.Bleeding > 0 && cold.WaterState == 0)
            BloodTrail(world, marks, i, cold, medical.Bleeding, race, in n, dt + MathF.Max(0, ctx.BudgetSeconds));
        events ??= [];
        events.Clear();
        HealthObservers.Before(world, i);
        world.PartMaxFilters.Apply(world, i, medical);
        bool knockedOut = medical.KnockedOut;
        bool wasUnconscious = medical.Unconscious, wasPlayingDead = medical.PlayingDead;
        bool wakeRequested = medical.TakePendingStandUp(out bool wakeStayLow);
        if (wakeRequested && wasPlayingDead) medical.StandUp(wakeStayLow);
        medical.Tick(dt, ctx, events);
        if (wakeRequested && wasUnconscious && !wasPlayingDead && !medical.Unconscious) medical.WokenLow = false;
        HealthObservers.After(world, i, HealthChangeKind.Body);
        cold.SwimSpeed = Speed.Swim(race, stats, medical, encumbrance);
        float dry = DryTopSpeed(world, i, cold, race, stats, medical, encumbrance);
        cold.WaterTime = WaterTime(dry, cold, race, medical);
        cold.DrySpeed = dry;
        float now = TopSpeedIn(cold.WaterState, dry, cold, race, medical);
        cold.TopSpeedNow = now;

        // The periodic update's stats step comes after its medical step (FUN_1405d00b0, Verified): the top speed is recomputed right after the
        // knockout ends, so the mover takes the crawl's at the get-up turn (docs/game/ragdolls.md "Staying low").
        if (knockedOut && !medical.KnockedOut) TopSpeedDelay.AfterKnockout(cold);
        TopSpeedDelay.Stats(cold, now);
        n.MaxSpeed = TopSpeedDelay.Mover(cold);

        TrainOnTheStep(world, i, cold, stats, race, medical, in n, carrying, encumbrance, dt, senseDt);

        // The panel reads the stats' S (CharStats +0x17c), which takes a change one periodic update before the mover does.
        if (cold.IsPlayer || world.Players.Inspects(table.IdOf(i)))
            cold.Extended = ExtendedOf(cold, stats, race, medical, TopSpeedDelay.Stats(cold, now), encumbrance, in ctx, carrying);
        n.Health = Math.Clamp(medical.Blood / MathF.Max(MedicalState.BloodCapacity(race, stats.Strength), 1) * 100, 0, 100);
        foreach (var e in events)
        {
            if (e.Kind is MedicalEventKind.Died or MedicalEventKind.KnockedOut) PutDown(table, i, cold);
            else if (e.Kind == MedicalEventKind.PartSevered) effects.Emit(i, i, SeveredEffect, e.Conscious ? 1 : 0, arg: e.Part);
        }
    }

    /// <summary>
    /// The one way to stop a character on knock-out or death: clears its task off a seat or machine and zeroes its velocity, while keeping one
    /// lying in a bed in it; never call <see cref="TaskStart.Stand"/> directly on a medical knock-out or death event.
    /// </summary>
    internal static void PutDown(CharacterTable table, int slot, CharacterCold cold)
    {
        if (cold.InSomething != Locks.HeldState.Bed) TaskStart.Stand(table, slot);   // one in a bed stays in it
        table.Next[slot].Velocity = Vector3.Zero;
    }

    /// <summary>
    /// A character that goes limp or is carried (the whole-body or carry ragdoll) puts its weapon away, as the original's ragdoll setter does
    /// (docs/game/ragdolls.md "Triggers", slot 90).
    /// </summary>
    static void SheatheRagdolled(CharacterCold cold)
    {
        if (cold.DrawnWeapon != WeaponKinds.None && Ragdolls.RagdollSystem.IsRagdoll(cold)) cold.DrawnWeapon = WeaponKinds.None;
    }

    /// <summary>
    /// An incapacitated character stops: its task and path go, or only its path when it lies in a bed or treats itself playing dead.
    /// </summary>
    static void StopIncapacitated(CharacterTable table, int i, CharacterCold cold, MedicalState medical, ref CharacterHot n)
    {
        // One lying in a bed keeps its task there (it would get up with any other, BedSystem); only its path goes. One playing dead is awake to the
        // original's AI (posture 3, docs/game/ragdolls.md "Playing dead"): it keeps the first aid it gives itself, lying (FirstAidSystem).
        bool keeps = cold.InSomething == Locks.HeldState.Bed && n.Task == (byte)CharacterTask.Sleep
            || medical.PlayingDead && n.Task == (byte)CharacterTask.Treat;
        if (medical.Incapacitated && keeps)
        {
            n.Flags = (ushort)(n.Flags & ~(ushort)MoveFlags.AnyPath);
        }
        else if (medical.Incapacitated && (n.Task != (byte)CharacterTask.Idle || (n.Flags & (ushort)MoveFlags.AnyPath) != 0))
        {
            TaskStart.Stand(table, i);
            n.Velocity = Vector3.Zero;
        }
    }

    /// <summary>
    /// Whether the character's body steps this tick, and then the time <paramref name="dt"/> it covers (the step tick is recorded).
    /// </summary>
    static bool TryStartStep(World world, int i, CharacterCold cold, MedicalState medical, out float dt)
    {
        // At 2x and 5x (World.SpeedSteps) a character no fight, injury or player touches steps on its slot's turn with the time since its last
        // step: the rates come out the same and the body costs per real second what it does at 1x. The rest step every tick, so knock-outs,
        // deaths and the HUD keep their timing. a far character's step covers the ticks since its last (the far cadence, World.StepTicks)
        dt = 0;
        int steps = Math.Max(world.SpeedSteps, world.StepTicks(i));
        bool waits = steps > 1 && world.StepTicks(i) == 1 && !cold.IsPlayer && !cold.InCombat && !medical.Incapacitated && !(medical.Bleeding > 0)
            && i % steps != world.Tick % steps
            && cold.BodyStepTick >= 0 && world.Tick - cold.BodyStepTick < steps;
        if (waits) return false;

        dt = cold.BodyStepTick < 0 ? world.TickSeconds : Math.Clamp(world.Tick - cold.BodyStepTick, 1, steps) * world.TickSeconds;
        cold.BodyStepTick = world.Tick;
        return true;
    }

    /// <summary>
    /// The medical context of one character's step.
    /// </summary>
    MedicalContext ContextOf(
        World world, int i, CharacterCold cold, MedicalState medical, RaceData race, CharacterStats stats, in CharacterHot n, float encumbrance,
        bool readOnly = false)
    {
        var (bed, bedFactor) = BedOf(world, cold, in n);
        bool idle = readOnly ? IdleOf(world, cold, medical, in n) : AmIdle(world, cold, medical, in n);
        return new MedicalContext(Constants, Options, race)
        {
            EncumbranceFactor = encumbrance,
            Toughness = stats.ScaledToughness,
            Strength = stats.Strength,
            Seed = world.Seed,
            CharacterKey = Rng.Key(world.Characters.IdOf(i)),
            BodyTimeScale = BodyTimeScale,
            MaxKoSeconds = world.MaxKoSeconds,
            // In a bed (state 1) a character rests: degeneration stops, the bed scales healing, blood and hunger take the resting rates; held
            // (state 2) the organic rate doubles.
            Bed = bed,
            BedFactor = bedFactor,
            RepairRate = bed == BedKind.RepairBed ? bedFactor : 0,
            Resting = bed != BedKind.None,
            HungerFloor = HungerFloor(world, cold, medical),
            HoldHungerFloor = world.HungerFloorFix,
            NoProstheticLegKo = world.ProstheticLegKoFix,
            HungerStopped = world.Departures.Unattended(cold),
            HealMult = cold.InSomething == Locks.HeldState.Imprisoned ? 2 : 1,
            AnimalDownHeal = cold.IsPlayer && cold.Fighter is { IsAnimal: true } && CharacterFacts.Down(cold),
            PlayDead = i < _playDead.Length && _playDead[i],
            GetUpUnasked = i < _unasked.Length && _unasked[i],
            PeriodicTurn = cold.PeriodicDue,
            Still = Still(cold, in n),
            UseHungerRate = UseHungerRate(cold, in n),
            Idle = idle,
            BudgetSeconds = cold.MedicalBudgetSeconds,
            Needs = !readOnly && world.NeedRateFilters.Active ? world : null,
            NeedsOf = world.Characters.IdOf(i),
        };
    }

    /// <summary>
    /// The time the sense update's sneak XP pays this step (<c>FUN_1405cf130</c> hands it Character <c>+0xc8</c>, the medical clock's running sum,
    /// <b>Verified</b>): this step's time, its medical turn's extra time, and what gathered since the last turn, which that turn clears
    /// (<c>FUN_1405c7d40</c>, after the update has read it). With a turn every P steps a call pays ((P + 1) / 2 + 1 / P) steps on average, 2 with a
    /// turn every step; one step's gain of a high stealth is under half a float step and rounds away (docs/game/character-stats.md "XP below a float
    /// step").
    /// </summary>
    static float SenseTime(CharacterCold cold, float dt)
    {
        float time = cold.SenseSeconds + dt + cold.MedicalBudgetSeconds;

        cold.SenseSeconds = cold.MedicalBudgetSeconds > 0 ? 0 : time;

        return time;
    }

    /// <summary>
    /// The XP of one character's step: moving (on its periodic update), the listeners' hearing checks, and sneaking (on <paramref name="senseDt"/>,
    /// <see cref="SenseTime"/>).
    /// </summary>
    void TrainOnTheStep(
        World world, int i, CharacterCold cold, CharacterStats stats, RaceData race, MedicalState medical, in CharacterHot n, bool carrying,
        float encumbrance, float dt, float senseDt)
    {
        MovementXp(world, cold, stats, race, medical, in n, carrying, encumbrance, dt);

        // The stealth XP the listeners' hearing checks gave since the last tick (FUN_1408c7330, summed by AggroSystem.Apply;
        // docs/game/character-stats.md "Stealth (heard check)").
        if (cold.HearingXp != 0)
        {
            _xp.HearingCheck(stats, race, cold.HearingXp);
            cold.HearingXp = 0;
        }

        // Sneak XP (FUN_1408586d0 / FUN_1408c65a0, Verified): once a frame (World.FrameSeconds), with the player (FUN_140856bc0), not in a bed or
        // cage or carried, while moving, and only with someone about; a watcher of the last 4 s gives the noticed rate. The original also pays x0.1
        // to a sneaker standing still that a hostile targets (not modelled: none then).
        if ((cold.Orders & CharacterOrders.Sneak) != 0 && !medical.Incapacitated && world.FrameSeconds(dt) > 0
            && world.Players.WithHuman(world, cold)
            && cold.InSomething == Locks.HeldState.None && cold.CarriedBy.IsNone)
        {
            SneakXp(world, i, cold, stats, race, n.Velocity.X * n.Velocity.X + n.Velocity.Z * n.Velocity.Z > SneakMoving * SneakMoving, senseDt);
        }
    }

    /// <summary>
    /// Movement XP, trained on a periodic update over the time since the last one (FUN_1405d00b0 hands Character +0xcc to the mover and clears it,
    /// <b>Verified</b>): the gates are read at that update, as there. One tick's gain of a high stat is under half a float step of it and would round
    /// away (strength from carrying stalled near 82, issue #1968).
    /// </summary>
    void MovementXp(
        World world, CharacterCold cold, CharacterStats stats, RaceData race, MedicalState medical, in CharacterHot n, bool carrying,
        float encumbrance, float dt)
    {
        cold.PeriodicSeconds += dt;
        if (!cold.PeriodicDue) return;

        float since = cold.PeriodicSeconds;
        cold.PeriodicSeconds = 0;
        cold.PeriodicDue = false;

        // Only for the player's faction and not while fight steering or swinging (FUN_140660dc0, Verified; Meitou: not on the Attack task). The
        // mover that pays it runs only for a character neither carried nor ragdolled, and not in a bed or cage (FUN_1405d00b0, Verified): a body
        // awake on its carrier's shoulder trains nothing.
        bool player = world.Players.Includes(cold);
        bool moves = !Ragdolls.RagdollSystem.IsRagdoll(cold) && cold.InSomething == Locks.HeldState.None;
        if (player && moves && n.Task != (byte)CharacterTask.Attack)
            TrainOnTheMove(stats, race, medical, in n, cold.WaterState == 3, carrying, encumbrance, since);
    }

    /// <summary>
    /// The blood a bleeding character out of the water leaves (<c>FUN_140652000</c>, docs/game/blood-decals.md). One that is down or low (posture
    /// not 0) grows its pool while still (by its carrier's speed when carried) and crawls on a smear every 4 units, as opaque as the bleeding (at
    /// most 1). Everyone else, upright or carried along, leaves drops of min(0.5, bleeding / 10) once a build-up of random × bleeding ×
    /// <paramref name="dt"/> (the medical time) × 10 passes 1, where it has moved more than a unit. Display only (<see cref="World.BloodMarks"/>): the trail's state
    /// on the cold row is not hashed.
    /// </summary>
    static void BloodTrail(
        World world, ConcurrentQueue<BloodMark> marks, int slot, CharacterCold cold, float bleeding, RaceData race, in CharacterHot n, float dt)
    {
        var table = world.Characters;
        var id = table.IdOf(slot);
        var velocity = table.IsAlive(cold.CarriedBy) ? table.Previous[cold.CarriedBy.Slot].Velocity : n.Velocity;
        var at = n.Position;
        float moved = Vector2.DistanceSquared(new Vector2(cold.BloodMark.X, cold.BloodMark.Z), new Vector2(at.X, at.Z));
        bool low = !CharacterFacts.PostureZero(cold);
        if (low && velocity.X == 0 && velocity.Z == 0)
        {
            marks.Enqueue(new BloodMark(BloodMarkKind.Pool, id, at, default, bleeding, race.BloodColour));
            cold.BloodMark = at;
        }
        else if (low && cold.CarriedBy.IsNone)
        {
            if (moved <= 16) return;
            cold.BloodMark = at;
            marks.Enqueue(new BloodMark(
                BloodMarkKind.Smear, id, at, new Vector2(velocity.X, velocity.Z), Math.Clamp(bleeding, 0, 1), race.BloodColour));
        }
        else if (bleeding > 0.01f)
        {
            float roll = Rng.Float(Rng.Hash(world.Seed, Rng.Key(id), RngPurpose.BloodTrail, (ulong)world.Tick * 3));
            cold.BloodDrip += roll * bleeding * dt * 10;
            if (cold.BloodDrip <= 1) return;
            cold.BloodDrip = 0;
            if (moved <= 1) return;
            float x = Rng.Float(Rng.Hash(world.Seed, Rng.Key(id), RngPurpose.BloodTrail, (ulong)world.Tick * 3 + 1));
            float z = Rng.Float(Rng.Hash(world.Seed, Rng.Key(id), RngPurpose.BloodTrail, (ulong)world.Tick * 3 + 2));
            marks.Enqueue(new BloodMark(
                BloodMarkKind.Drip, id, at, new Vector2(x - 0.5f, z - 0.5f), MathF.Min(bleeding * 0.1f, 0.5f), race.BloodColour));
            cold.BloodMark = at;
        }
    }

    /// <summary>
    /// The functionality <c>hunger rate</c> of the machine a character works or the chair it sits on, while it stands still out of combat
    /// (<see cref="MedicalContext.UseHungerRate"/>); null otherwise.
    /// </summary>
    static float? UseHungerRate(CharacterCold cold, in CharacterHot n)
    {
        if (!Still(cold, in n)) return null;
        if (n.Task == (byte)CharacterTask.Operate && cold.Operating) return cold.OperateHungerRate;
        if (n.Task == (byte)CharacterTask.Rest && cold.Ai is { SitClip: not null } mind) return mind.SitHungerRate;

        // A worker at its town building (AiBehaviour.Work, at its work clip; a player-faction slave's too), which the original works through
        // Task_OperateMachine.
        if (cold.Ai is { WorkActive: true, WorkClip: { } clip } worker && cold.ActionClip == clip) return worker.WorkHungerRate;
        return null;
    }

    /// <summary>
    /// Neither moving nor fighting (<see cref="MedicalContext.Still"/>, the first test of <c>FUN_1408837a0</c>).
    /// </summary>
    static bool Still(CharacterCold cold, in CharacterHot n) => !cold.InCombat && n.Velocity.LengthSquared() <= 1;

    /// <summary>
    /// The original's <c>CharBody::amIdle</c> (<see cref="MedicalContext.Idle"/>, <see cref="CharacterCold.AmIdle"/>): <c>CharBody::update</c>
    /// (<c>FUN_1405c6d20</c>) sets it while the character has no current action (here: standing still out of combat with no task, and not getting up,
    /// the get-up being task 65) and leaves it alone while the character is down, so a knock-out keeps the value from before it.
    /// </summary>
    static bool AmIdle(World world, CharacterCold cold, MedicalState medical, in CharacterHot n)
    {
        if (!medical.Incapacitated) cold.AmIdle = IdleNow(world, cold, in n);
        return cold.AmIdle;
    }

    /// <summary>
    /// <see cref="AmIdle"/> without keeping the result: an incapacitated character's kept flag, else whether it is idle now.
    /// </summary>
    static bool IdleOf(World world, CharacterCold cold, MedicalState medical, in CharacterHot n) =>
        medical.Incapacitated ? cold.AmIdle : IdleNow(world, cold, in n);

    /// <summary>
    /// Whether a character is idle now: still, with no task or sitting on the player's rest order (<see cref="FirstAid.RestOrder"/>, which the
    /// original does not have: engine choice, sitting down to rest counts as doing nothing), and not getting up.
    /// </summary>
    static bool IdleNow(World world, CharacterCold cold, in CharacterHot n) =>
        Still(cold, in n) && (n.Task == (byte)CharacterTask.Idle || RestingOnOrder(cold, in n)) && !CharacterFacts.GettingUp(cold, world.Tick);

    /// <summary>
    /// Sitting on the player's rest order (<see cref="FirstAid.RestOrder"/>), not an AI sitting or sleeping with <see cref="CharacterTask.Rest"/>.
    /// </summary>
    static bool RestingOnOrder(CharacterCold cold, in CharacterHot n) =>
        n.Task == (byte)CharacterTask.Rest && cold.Running is { Row: TaskType.Rest, Source: TaskSource.Order };

    /// <summary>
    /// The top speed S as a recompute would make it now (<c>FUN_140886460</c>, docs/game/pathfinding.md "Speed and orders"): the run speed, in
    /// stealth mode with the sneaking cap (<see cref="Orders.TopSpeed"/>), then the water state (<see cref="Speed.InWater"/>, of the last movement
    /// step), a crawler's speed overriding both.
    /// </summary>
    static float TopSpeedNow(World world, int i, CharacterCold cold, RaceData race, CharacterStats stats, MedicalState medical, float encumbrance) =>
        TopSpeedIn(cold.WaterState, DryTopSpeed(world, i, cold, race, stats, medical, encumbrance), cold, race, medical);

    /// <summary>
    /// The top speed S out of the water: the run speed, in stealth mode with the sneaking cap (<see cref="Orders.TopSpeed"/>); a crawler's speed.
    /// </summary>
    static float DryTopSpeed(World world, int i, CharacterCold cold, RaceData race, CharacterStats stats, MedicalState medical, float encumbrance)
    {
        float run = Speed.Run(race, stats, medical, encumbrance, statsFactor: cold.Fighter?.AthleticsFactor ?? 1);
        if (medical.Crippled || medical.Prone) return run;

        return Orders.TopSpeed(run, cold, CharacterFacts.StealthMode(world, i, cold));
    }

    /// <summary>
    /// The top speed S in water state <paramref name="waterState"/> of a character whose top speed out of the water is <paramref name="dry"/>
    /// (<see cref="Speed.InWater"/>); a crawler keeps its speed.
    /// </summary>
    static float TopSpeedIn(int waterState, float dry, CharacterCold cold, RaceData race, MedicalState medical) =>
        medical.Crippled || medical.Prone ? dry : Speed.InWater(waterState, dry, race, cold.SwimSpeed);

    /// <summary>
    /// <see cref="CharacterCold.WaterTime"/>: <paramref name="dry"/> over the top speed in each wet state. A race that does not <c>swim</c> has no
    /// shallow state (<see cref="Speed.WaterState"/>): the shallows take it no longer than dry ground.
    /// </summary>
    static WaterCost WaterTime(float dry, CharacterCold cold, RaceData race, MedicalState medical)
    {
        return new(race.Swims ? Time(1) : 1, Time(2), Time(3));

        float Time(int state)
        {
            float speed = TopSpeedIn(state, dry, cold, race, medical);
            return speed > 0 ? dry / speed : 0;
        }
    }

    /// <summary>
    /// The numbers behind the information panel's extended lines (<c>FUN_140895350</c>, docs/game/ui-screens.md section 4). Toughness XP
    /// (<c>FUN_1408c5f40</c>, <b>Verified</b> in game, #82): 1, or 2 with the left arm crippled, plus 2 for the right arm, 2 while the blood-loss
    /// trauma flag is set, and 2 for the "Critical wounds" term, which tests the worst part's fraction (at most 1) against 15 and so is always on: a
    /// whole character reads 3x. Strength XP is the carrying rate here; the published HUD replaces it in combat mode (<see cref="WithCombatMode"/>),
    /// which needs the fight and turret state of other characters.
    /// </summary>
    ExtendedStats ExtendedOf(CharacterCold cold, CharacterStats stats, RaceData race, MedicalState medical, float speed, float encumbrance,
        in MedicalContext ctx, bool carrying)
    {
        float runValue = Speed.RunValue(race, stats);
        float toughness = XpService.ToughnessFactor(medical);
        bool rest = ctx.Resting || medical.Unconscious || medical.Dead;
        float hunger = NeedRateFilters.Hunger(ctx,
            race.HungerRate * MedicalState.HungerSituationFactor(Constants, rest, ctx.Still, ctx.Idle, encumbrance, ctx.UseHungerRate));
        return new ExtendedStats(XpService.AthleticsRate(encumbrance, speed, runValue), _xp.StrengthCarryRate(encumbrance, carrying), toughness,
            MedicalState.KoPoint(Constants, stats.ScaledToughness), speed, runValue, hunger, rest, WorkHungerRate: ctx.UseHungerRate, Idle: ctx.Idle);
    }

    /// <summary>
    /// The extended numbers as the HUD shows them (<c>FUN_140895350</c>): in combat mode (<c>Character::isInCombatMode(1, 1)</c>,
    /// <paramref name="combatMode"/>) Strength XP is CharStats <c>+0x184</c>, <see cref="XpService.WeaponWeightStrengthFactor"/> of the drawn
    /// weapon's weight (<see cref="Combat.CombatSystem.HandWeight"/>, a crossbow's too), or with nothing drawn (current weapon type 5) 1 - the
    /// encumbrance factor.
    /// </summary>
    internal ExtendedStats WithCombatMode(ExtendedStats x, CharacterCold cold, bool combatMode)
    {
        if (!combatMode || cold.Stats is not { } stats || cold.Medical is not { } medical) return x;
        bool fists = Combat.CombatSystem.HandCategory(cold) == (int)Data.Gameplay.Combat.WeaponCategory.Unarmed;
        float rate = fists ? 1 - (cold.Fighter?.EncumbranceFactor ?? 1)
            : _xp.WeaponWeightStrengthFactor(Combat.CombatSystem.HandWeight(cold), stats.Strength, medical.StatMultiplier(StatsEnumerated.Strength));
        return x with { StrengthXp = rate, Fighting = true, Fists = fists };
    }

    /// <summary>
    /// Read-only raw extended HUD numbers (before <see cref="WithCombatMode"/>) for a published character, so an inspected NPC or a freshly loaded
    /// save still shows live values while paused without mutating simulation state or firing code-mod need-rate filters outside the body step.
    /// </summary>
    internal ExtendedStats ExtendedFor(World world, int i, CharacterCold cold, MedicalState medical, RaceData race, CharacterStats stats,
        in CharacterHot hot)
    {
        bool carrying = !cold.Carrying.IsNone;
        float encumbrance = EncumbranceOf(world, cold, medical, stats, carrying);
        float speed = cold.StatsTopSpeed ?? cold.TopSpeedNow ?? TopSpeedNow(world, i, cold, race, stats, medical, encumbrance);
        var ctx = ContextOf(world, i, cold, medical, race, stats, in hot, encumbrance, readOnly: true);
        return ExtendedOf(cold, stats, race, medical, speed, encumbrance, in ctx, carrying);
    }

    /// <summary>
    /// The encumbrance factor: inventory weight without a living owner's death items, plus carry person weight, against the strength the injuries
    /// leave (character-stats.md "Encumbrance and carrying"), with code mods' carry modifiers.
    /// </summary>
    float EncumbranceOf(World world, CharacterCold cold, MedicalState medical, CharacterStats stats, bool carrying)
    {
        float load = cold.Inventory is { } inventory ? world.Players.WeightOf(inventory, skipDeath: !medical.Dead) : 0;
        if (load <= 0 && !carrying) return 1;

        float strengthMult = medical.StatMultiplier(StatsEnumerated.Strength);
        return Encumbrance.Factor(
            Constants, load, carrying, stats.Strength * stats.Scale, strengthMult, stats.CarryModifiersOrNull, stats.Terms);
    }

    /// <summary>
    /// A sneaker's exposure for its stealth XP: an exposure older than a second (a looker's scan interval with room to spare) has lapsed.
    /// </summary>
    internal static StealthExposure ExposureOf(World world, CharacterCold cold) =>
        cold.StealthExposureTick >= world.Tick - (long)MathF.Ceiling(1 / world.TickSeconds) ? cold.StealthExposure : StealthExposure.Unobserved;

    /// <summary>
    /// The exposure a sneaker's stealth XP is paid at: <see cref="StealthExposure.Unobserved"/> unless it counts as observed (<see cref="Observed"/>),
    /// however closely a neutral looks at it; then <see cref="StealthExposure.Noticed"/> with a looker that noticed it now or in the last 4 s, else
    /// <see cref="StealthExposure.Near"/>. The Stealth tooltip's "XP rate:" shows its rate (the original prints the rate its XP call stored,
    /// <c>FUN_14088f9a0</c>, <c>FUN_1408c65a0</c>), so both read this.
    /// </summary>
    internal static StealthExposure PaidExposureOf(World world, int slot, CharacterCold cold)
    {
        if (!Observed(world, slot, cold)) return StealthExposure.Unobserved;

        bool noticed = ExposureOf(world, cold) >= StealthExposure.Noticed || Watched(world, cold);
        return noticed ? StealthExposure.Noticed : StealthExposure.Near;
    }

    /// <summary>
    /// The 'observed' argument of the sneak XP (<c>FUN_1408586d0</c>, <b>Verified</b>): the sneaker senses an enemy, is a slave (slave state 1) or
    /// has a pending crime. The original's fourth case, a building of an allied faction that is not public, is not modelled.
    /// </summary>
    static bool Observed(World world, int slot, CharacterCold cold) =>
        cold.Pending is not null || cold.SlaveState == 1 || CharacterFacts.Senses(world, slot) is { Enemies: > 0 };

    /// <summary>
    /// One sneaker's stealth XP (<c>FUN_1408586d0</c> calls <c>FUN_1408c65a0</c> when someone is watched or sensed and the sneaker is moving or has a
    /// pending crime, <b>Verified</b>), at the rate of <see cref="PaidExposureOf"/>, x0.1 for one standing still.
    /// </summary>
    void SneakXp(World world, int i, CharacterCold cold, CharacterStats stats, RaceData race, bool moving, float dt)
    {
        if (!moving && cold.Pending is null) return;
        if (!Watched(world, cold) && !SomeoneAbout(world, i)) return;

        cold.StealthFactor = 1;   // the sneak XP step resets the hearing checks' exposure factor (FUN_1408c65a0)
        _xp.Sneaking(stats, race, PaidExposureOf(world, i, cold), dt, moving);
    }

    /// <summary>
    /// The speed above which a sneaker counts as moving for its XP (engine stand-in for the movement's moving flag).
    /// </summary>
    const float SneakMoving = 0.1f;

    /// <summary>
    /// A watcher of the last <see cref="AggroSystem.WatcherSeconds"/> that noticed or detected it and is alive and not carried (the original's
    /// watcher list scan).
    /// </summary>
    static bool Watched(World world, CharacterCold cold)
    {
        if (cold.Watchers is not { Count: > 0 } list) return false;
        long lapse = world.Tick - (long)MathF.Ceiling(AggroSystem.WatcherSeconds / world.TickSeconds);
        var table = world.Characters;
        foreach (var w in list)
            if (w.Tick >= lapse && w.Level >= StealthExposure.Noticed && table.TryResolveNext(w.Looker, out int s)
                && table.Cold(s) is { CarriedBy.IsNone: true })
                return true;
        return false;
    }

    /// <summary>
    /// Someone the sneaker senses (<c>FUN_1408586d0</c>, <b>Verified</b>: <c>SensoryData</c> <c>numEnemies</c> + <c>numNeutrals</c> &gt;= 1):
    /// reads the character's <see cref="Perception.SenseBlock"/> counts (<see cref="CharacterFacts.Senses"/>), respecting daylight, weather,
    /// indoor sight cap, line of sight, and ally exclusion.
    /// </summary>
    static bool SomeoneAbout(World world, int slot) =>
        CharacterFacts.Senses(world, slot) is { } b && b.Enemies + b.Neutrals > 0;

    /// <summary>
    /// XP outside combat (character-stats.md "Levelling"; the movement tick <c>FUN_1408c6660</c>): athletics while running, strength while carrying a
    /// load, walking included: any speed above <see cref="MoveXpSpeed"/> trains (<b>Verified</b>, <c>FUN_140660dc0</c>). In deep water (<paramref name="deepWater"/>) swimming trains instead of athletics (<b>Verified</b>, <c>FUN_1408c6660</c>).
    /// Strength rises only when the load encumbers it, and only while it moves. The speed the stat sees is the velocity the movement system left this
    /// tick.
    /// </summary>
    void TrainOnTheMove(CharacterStats stats, RaceData race, MedicalState medical, in CharacterHot n, bool deepWater, bool carrying,
        float encumbrance, float dt)
    {
        if (medical.Incapacitated) return;
        float speed = MathF.Sqrt(n.Velocity.X * n.Velocity.X + n.Velocity.Z * n.Velocity.Z);

        // One gate, speed above 2 (FUN_140660dc0, Verified): walking trains too. In deep water only swimming (FUN_1408c6660).
        if (speed <= MoveXpSpeed) return;
        if (deepWater)
        {
            _xp.SwimmingInWater(stats, race, carrying, dt);
            return;
        }
        _xp.AthleticsFromRunning(stats, race, encumbrance, speed, Speed.RunValue(race, stats), dt);
        if (encumbrance < 1) _xp.StrengthFromCarrying(stats, race, encumbrance, dt, carrying);
    }

    /// <summary>
    /// The speed above which moving trains (<c>DAT_141682ad0</c>).
    /// </summary>
    const float MoveXpSpeed = 2;

    /// <summary>
    /// The hunger level a character is kept at for free (character slot <c>0x348</c>, <c>FUN_1405c9ca0</c>, <b>Verified</b> decompile;
    /// docs/game/character-stats.md "Free food"): a slave 1; held in a cage or restraint, none when the player's faction holds it, else 2 (1.15 for
    /// an escaped slave); the player's faction none (-10); anyone else its squad's level, 3, or 1 + 1.2 x a random number once per squad for a
    /// SQUAD_TEMPLATE with <c>malnourished</c> (the platoon constructor <c>FUN_1407ee2d0</c>). Without a database (tests) only slaves and prisoners
    /// are fed. The original's first case, an animal 3, applies only with the gameplay option <c>animalsEat</c> off; it is on in every game (default
    /// 1, no UI binding, never saved), so animals take the cases above like anyone else: the player's animals get hungry. A code mod's level
    /// (<see cref="CharacterCold.FedTo"/>, engine API) comes before them all.
    /// </summary>
    internal float HungerFloor(World world, CharacterCold cold, MedicalState medical)
    {
        const float none = MedicalContext.NoHungerFloor;
        if (cold.FedTo is { } fed && float.IsFinite(fed)) return Math.Min(fed, MedicalState.MaxHunger);   // a code mod's floor (engine API)
        if (cold.SlaveState == 1) return 1;
        if (cold.IsImprisoned)
        {
            var holder = cold.InWhat is { } id ? world.Fixtures.Find(id) : null;
            if (holder is not null && holder.Owner >= 0 && world.Players.Of(holder.Owner) is not null) return none;
            return cold.SlaveState == 0 ? 2 : 1.15f;
        }
        if (world.Players.Includes(cold)) return none;
        if (db is null) return none;   // a world without data (tests, tools): nobody is fed for free
        if (cold.SquadId < 0 || world.Squads.Find(cold.SquadId) is not { } squad) return MedicalState.MaxHunger;

        float cached = Volatile.Read(ref squad.MalnourishedFloor);
        if (!float.IsNaN(cached)) return cached;

        float floor = db.Find(squad.TemplateId)?.GetBool("malnourished") == true
            ? 1 + 1.2f * Rng.Float(Rng.Hash(world.Seed, (ulong)squad.Id, RngPurpose.Malnourished, 0))
            : MedicalState.MaxHunger;
        Volatile.Write(ref squad.MalnourishedFloor, floor);
        return floor;
    }

    /// <summary>
    /// The finder of the characters the serial step has work for (<see cref="NeedsSlowStep"/>).
    /// </summary>
    readonly SlotFinder _stepping = new();

    /// <summary>
    /// Whether the serial step has work for the character at <paramref name="i"/>: a collapse, a burst or a corpse.
    /// </summary>
    static bool NeedsSlowStep(CharacterTable table, int i) =>
        table.Next[i].Alive && table.Cold(i) is { } c && (c.Medical is { CollapseOnset: true } || c.Burst is not null || c.DiedTick >= 0);

    /// <summary>
    /// Per-chunk corpse/collapse/burst slots collected during the unified parallel slow-world pass.
    /// </summary>
    List<int>[] _bodyChunks = [];

    /// <summary>
    /// Tick for which <see cref="_bodyChunks"/> was populated (-1: none).
    /// </summary>
    long _bodyCollectedTick = -1;

    /// <summary>
    /// Number of chunks populated in <see cref="_bodyChunks"/>.
    /// </summary>
    int _bodyCollectedChunks;

    /// <summary>
    /// Prepares per-chunk buckets for the unified parallel slow-world collect pass.
    /// </summary>
    internal bool BeginSlowWorldCollect(World world, int chunks)
    {
        _bodyCollectedChunks = chunks;
        _bodyCollectedTick = world.Tick;
        if (_bodyChunks.Length < chunks)
        {
            int old = _bodyChunks.Length;
            Array.Resize(ref _bodyChunks, chunks);
            for (int c = old; c < chunks; c++) _bodyChunks[c] = [];
        }

        for (int c = 0; c < chunks; c++) _bodyChunks[c].Clear();
        return true;
    }

    /// <summary>
    /// Scans slots in <c>[from, to)</c> using the posture column and collects dead, newly collapsed, or burst slots into
    /// <see cref="_bodyChunks"/>[<paramref name="chunk"/>].
    /// </summary>
    internal void CollectSlowWorldChunk(World world, int chunk, int from, int to)
    {
        var table = world.Characters;
        var nextTask = table.NextTaskColumn;
        var posture = table.ColumnOf(ColdColumn.Posture);
        var bucket = _bodyChunks[chunk];
        bool luckyren = world.Luckyren;
        const byte interesting = (byte)(PostureBits.Dead | PostureBits.LimbDown);

        for (int i = from; i < to; i++)
        {
            if (nextTask[i] == HotColumns.DeadTask) continue;
            if (!luckyren && (posture[i] & interesting) == 0) continue;
            if (NeedsSlowStep(table, i)) bucket.Add(i);
        }
    }

    /// <summary>
    /// The serial corpse and collapse step: a leg's first collapse stops the character, a burst blows, and a corpse past <see cref="CorpseTicksOf"/>
    /// (or in a zone that is not loaded) is removed; unless the server expires a prisoner, a held body is kept at most <see cref="HeldCorpseHours"/> old.
    /// </summary>
    public void SlowWorld(World world)
    {
        var table = world.Characters;
        if (_bodyCollectedTick == world.Tick)
        {
            _bodyCollectedTick = -1;
            for (int c = 0; c < _bodyCollectedChunks; c++)
            {
                var bucket = _bodyChunks[c];
                for (int k = 0; k < bucket.Count; k++) StepSlowSlot(world, table, bucket[k]);
            }

            return;
        }

        if (!world.Luckyren)
        {
            const byte interesting = (byte)(PostureBits.Dead | PostureBits.LimbDown);
            foreach (int i in table.AnyBitSlots(ColdColumn.Posture, interesting))
                if (NeedsSlowStep(table, i)) StepSlowSlot(world, table, i);
            return;
        }

        foreach (int i in _stepping.Find(world, NeedsSlowStep)) StepSlowSlot(world, table, i);
    }

    /// <summary>
    /// Use the configured prisoner lifetime. Other held bodies keep at most six hours of age, leaving six more once released.
    /// </summary>
    static long CorpseLifetime(World world, CharacterCold cold)
    {
        if (cold.IsImprisoned && world.Settings.Server is { } server && server.PrisonerDecayFor(world.Players.Mode) is > 0 and float decayHours
            && Population.NpcRedress.IsNpc(world, cold))
            return (long)(decayHours * World.SecondsPerGameHour / world.Settings.TickSeconds);

        if (!cold.CarriedBy.IsNone || cold.InSomething != Locks.HeldState.None)
            cold.KeepDeadAtMost(world.ClockTick, (long)(HeldCorpseHours * World.SecondsPerGameHour / world.Settings.TickSeconds));

        return CorpseTicksOf(world);
    }

    /// <summary>
    /// Applies collapse, luckyren burst, or corpse decay/unload for one slot <paramref name="i"/>.
    /// </summary>
    void StepSlowSlot(World world, CharacterTable table, int i)
    {
        if (table.Next[i].Alive && table.Cold(i) is { Medical.CollapseOnset: true } collapsed) Collapse(world, i, collapsed);
        if (table.Next[i].Alive && table.Cold(i) is { Burst: { } blow } burst) Burst(world, i, burst, blow);
        else if (table.Next[i].Alive && table.Cold(i) is { DiedTick: >= 0 } cold)
        {
            long lifetime = CorpseLifetime(world, cold);

            // "corpse unloaded": a corpse in a zone of the map that is not active goes at once, carried or not (FUN_1405ccd90, after the decay
            // test; Verified). Meitou (engine choice): once its zone is no longer asked for, not while the zone is still loading, as loose items
            // go (GroundItemUnload): Meitou ticks while zones load, where the original runs no tick behind its loading screen, so a save's
            // corpses (the player's dead, a body carried at the save) went in the first tick after a load.
            bool unloaded = world.RequestedZones is { } requested
                && WorldLayout.ZoneOf(table.Next[i].Position.X, table.Next[i].Position.Z) is { IsInsideGrid: true } zone
                && !requested.Contains(zone);
            if (!unloaded && cold.DeadTicks(world.ClockTick) <= lifetime)
            {
                Flies(world, i, cold);
                return;
            }
            var corpse = new CharacterId(i, table.Next[i].Generation);
            if (world.RemovalVetoes.Keeps(world, corpse, unloaded ? RemovalKind.CorpseUnloaded : RemovalKind.CorpseDecayed)) return;

            if (cold.IsImprisoned) world.Fixtures.ClearHold(world, corpse);
            Deaths.RemoveBody(world, corpse);
        }
    }

    /// <summary>
    /// The first tick a leg is down (<see cref="MedicalState.CollapseOnset"/>): the character is stopped (<see cref="Stop"/>), not one carried or in
    /// a bed or cage (the original tests both). Runs in the serial slow world, the tick the medical tick set it.
    /// </summary>
    static void Collapse(World world, int slot, CharacterCold cold)
    {
        cold.Medical!.CollapseOnset = false;
        if (cold.InSomething != Locks.HeldState.None || !cold.CarriedBy.IsNone) return;

        Stop(world, slot);
    }

    /// <summary>
    /// The stop <c>FUN_1405c8330</c> (<b>Verified</b>, docs/game/ragdolls.md "Forced crawl"; a leg giving out, the dialogue's DA 6, 7, 34, 55 and 57):
    /// it deletes the running task, empties the plan and runs <c>FUN_140507530</c> (the second list and the current goal), so the running task and
    /// fight end (<see cref="TaskStart.End"/>, which asks for a new decision) while the order queue stays: its front is planned again from its start
    /// (<see cref="PlayerOrders.Interrupt"/>); the second list (a loaded queue) and an AI's plan and goal go. Nothing while its task is a running
    /// Stumbling (147) or Getting up (65), rows with TaskData <c>+0x22</c> (28 Standing too; Meitou has no such task: Stand Up is at once). Serial
    /// phases.
    /// </summary>
    internal static void Stop(World world, int slot)
    {
        var cold = world.Characters.Cold(slot)!;
        var task = (CharacterTask)world.Characters.Next[slot].Task;
        bool spared = cold.Running is { Source: TaskSource.Order, Row: TaskType.GetUp or TaskType.StumbleTaskForced } run && run.Runs(task);
        if (spared) return;

        PlayerOrders.Interrupt(cold);
        PlayerOrders.ClearSecond(cold);
        if (cold.Ai is { } mind)
        {
            mind.ResetPlan();
            mind.Goal = null;
        }

        TaskStart.End(world, slot, TaskEnd.Stopped);
    }

    /// <summary>
    /// Game hours after death before flies come (<c>FUN_1405ccd90</c>, <b>Verified</b> literal).
    /// </summary>
    public const float FliesHours = 4;

    /// <summary>
    /// Corpse flies (<c>FUN_1405ccd90</c>, docs/game/character-stats.md "Corpses"): a corpse of a race that is not a robot gets them
    /// <see cref="FliesHours"/> after its death while the weather there acts on no one (<see cref="Meitou.Data.World.WeatherAffecting.None"/>) and
    /// loses them while it does, unless a code mod shelters it (<see cref="IShelterSource"/>). A world without weather has none.
    /// </summary>
    static void Flies(World world, int slot, CharacterCold cold)
    {
        var at = world.Characters.Next[slot].Position;
        bool calm = cold.Race is { IsRobot: false } && world.Weather?.At(at.X, at.Z) is { } here
            && (here.Affect == Data.World.WeatherAffecting.None || world.Shelters.At(world, at) != Shelter.None);
        if (!calm) cold.HasFlies = false;
        else if (!cold.HasFlies && cold.DeadTicks(world.ClockTick) * world.Settings.TickSeconds > FliesHours * World.SecondsPerGameHour)
            cold.HasFlies = true;
    }

    /// <summary>
    /// How far a burst character's gear falls (an engine choice).
    /// </summary>
    public const float BurstSpread = 30;

    /// <summary>
    /// luckyren Mode (<see cref="World.Luckyren"/>): a character a fatal hit burst. Everything it had (worn, carried, fitted) falls within
    /// <see cref="BurstSpread"/> units around it, an <see cref="BloodMarkKind.Explosion"/> goes to the host and the body is gone at once.
    /// </summary>
    static void Burst(World world, int slot, CharacterCold cold, Vector2 blow)
    {
        var table = world.Characters;
        var id = new CharacterId(slot, table.Next[slot].Generation);
        var at = table.Next[slot].Position;
        if (cold.Inventory is { } inventory)
        {
            ulong n = 0;
            foreach (var item in inventory.Items)
            {
                float angle = Rng.Float(Rng.Hash(world.Seed, Rng.Key(id), RngPurpose.Luckyren, n++)) * MathF.Tau;
                float far = MathF.Sqrt(Rng.Float(Rng.Hash(world.Seed, Rng.Key(id), RngPurpose.Luckyren, n++))) * BurstSpread;
                float yaw = Rng.Float(Rng.Hash(world.Seed, Rng.Key(id), RngPurpose.Luckyren, n++)) * MathF.Tau;
                item.Section = "main";
                var spot = at + new Vector3(StrictMathF.Sin(angle), 0, StrictMathF.Cos(angle)) * far;
                spot.Y = world.Walkability.GroundHeight(spot.X, spot.Z, at.Y);
                world.GroundItems.Drop(item, spot, yaw);
            }
            inventory.Items.Clear();
        }
        if (world.BloodMarks is { } marks && cold.Race is { } race)
            marks.Enqueue(new BloodMark(BloodMarkKind.Explosion, id, at, blow, race.BleedRate > 0 ? 1 : 0, race.BloodColour, race.StringId));
        world.Uniques.Left(id);
        table.Remove(id);
    }
}
