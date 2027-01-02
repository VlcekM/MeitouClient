using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Carrying;

/// <summary>
/// The kidnap (verb 246, the original's <c>Task_Kidnapping</c> over the lift; docs/game/carry-loot.md "Kidnapping"): a
/// <see cref="PickUpOrder.Kidnap"/> may also take a sleeping character, and on arrival the carrier rolls 0-100 against <see cref="KidnapChance"/>. A
/// hit knocks a sleeper out and the lift goes on; a miss wakes it, raises its town's alarm and turns it on the kidnapper. Either way the victim's
/// squad takes the kidnapper for an enemy and the kidnapping is a pending crime.
/// </summary>
public sealed partial class CarrySystem
{
    #region Kidnapping

    /// <summary>
    /// The knock-out a kidnap gives a sleeper: lerp(2, 300, the kidnapper's assassination / 100) seconds (<b>Verified</b> literals).
    /// </summary>
    public const float KidnapKoMin = 2, KidnapKoMax = 300;

    /// <summary>
    /// Asleep (the original's state 1): in a bed, or resting with the sleep behaviour; awake otherwise, and never when down.
    /// </summary>
    public static bool Asleep(CharacterTable table, int slot) =>
        table.Cold(slot) is { Medical.Incapacitated: false } c
        && (c.InSomething == Locks.HeldState.Bed || table.Next[slot].Task == (byte)CharacterTask.Rest && c.Ai?.Behaviour == AiBehaviour.Sleep);

    /// <summary>
    /// A sleeping character a kidnap may go for: of a <c>carriable</c> race, free, not carried.
    /// </summary>
    public static bool CanBeKidnapped(CharacterTable table, int slot) =>
        Asleep(table, slot) && table.Cold(slot) is { Race.Carriable: true, IsImprisoned: false } c && c.CarriedBy.IsNone;

    /// <summary>
    /// The chance in per cent that a kidnap takes <paramref name="target"/> at <paramref name="tick"/> (<c>Character::getKidnappingChance</c>,
    /// <b>Verified</b> literals): 100 for a down target (<see cref="CharacterFacts.Down"/>: out, playing dead, carried or ragdolled) that is not
    /// getting up (+0x278); else the stealth knock-out's formula (<see cref="StealthKoChance"/>) with the target's strength in the place of its
    /// toughness and no sense terms: X = the kidnapper's assassination minus the target's best of assassination, half its thievery, half its stealth
    /// term x 100, half its melee defence, its strength; 100 x (X + K) / 2K, K = 30 for X >= 0 else 15, unclamped.
    /// </summary>
    public static float KidnapChance(CharacterCold kidnapper, CharacterCold target, long tick)
    {
        if (LiftedUnrolled(target, tick)) return 100;
        if (kidnapper.Stats is not { } a || target.Stats is not { } t) return 0;
        static float Skill(CharacterCold c, CharacterStats s, StatsEnumerated stat) =>
            s[stat] * (c.Medical?.StatMultiplier(stat) ?? 1) * Combat.CombatSystem.GearFactor(c, stat);
        float defence = Skill(target, t, StatsEnumerated.Assassination);
        defence = MathF.Max(defence, Skill(target, t, StatsEnumerated.Thieving) * 0.5f);
        defence = MathF.Max(defence, Orders.Stealth(target) * 100 * 0.5f);
        defence = MathF.Max(defence, Skill(target, t, StatsEnumerated.MeleeDefence) * 0.5f);
        defence = MathF.Max(defence, Skill(target, t, StatsEnumerated.Strength));
        float x = Skill(kidnapper, a, StatsEnumerated.Assassination) - defence;
        float k = x < 0 ? 15 : 30;
        return (x + k) / (2 * k) * 100;
    }

    /// <summary>
    /// A kidnap target taken without a roll of skills (<c>Character::getKidnappingChance</c>'s 100): down and not getting up.
    /// </summary>
    static bool LiftedUnrolled(CharacterCold target, long tick) => CharacterFacts.Down(target) && !CharacterFacts.GettingUp(target, tick);

    /// <summary>
    /// The kidnap chance against a boss the server keeps from it (<see cref="BossImmune"/>): below every roll (a roll may be 0), shown as 0.
    /// </summary>
    const float NoKidnapChance = -1;

    /// <summary>
    /// The live kidnap chance of the character in <paramref name="kidnapper"/> against the one in <paramref name="target"/>, the one the
    /// interface shows and the arrival rolls: <see cref="KidnapChance(CharacterCold, CharacterCold, long)"/>, but none against a boss the server
    /// keeps from it (<see cref="BossImmune"/>) that is not down (a sleeper), where the kidnap is the knock-out by another name; a down one is
    /// lifted as ever.
    /// </summary>
    public static float KidnapChance(World world, int kidnapper, int target)
    {
        var table = world.Characters;
        if (table.Cold(kidnapper) is not { } cold || table.Cold(target) is not { } victim) return 0;
        if (BossImmune(world, target) && !LiftedUnrolled(victim, world.Tick)) return NoKidnapChance;

        return KidnapChance(cold, victim, world.Tick);
    }

    /// <summary>
    /// The kidnap's roll on arrival (<c>Task_Kidnapping</c> vfunc 1, <b>Observed</b>); true when the lift goes on. First the victim's squad tags the
    /// kidnapper TEMP_ENEMY and the kidnapping becomes a pending crime on it. A hit (roll &lt;= chance) knocks an awake victim out
    /// (<see cref="KidnapKoMin"/>..<see cref="KidnapKoMax"/>) and trains assassination by 100. A miss: the victim's town alarm is raised at the
    /// kidnapper; its squad remembers it (long-term intruder) and says event 8 to it; assassination trains by 300; a sleeping victim wakes (order 116)
    /// with the kidnapper on its threats list (<see cref="Threaten"/>). The victim notices the kidnapper for 5 s (<see cref="AggroSystem.Alarm"/>).
    /// Engine: the kidnapper's field +0x110 = 250 (<b>Unknown</b>) are not modelled.
    /// </summary>
    bool Kidnap(World world, CharacterTable table, int i)
    {
        var cold = table.Cold(i)!;
        if (!table.TryResolveNext(cold.CarryTarget, out int b) || table.Cold(b) is not { } victim) return false;
        var kidnapperId = table.IdOf(i);
        var victimId = table.IdOf(b);
        var talk = world.SystemOf<Dialogue.DialogueSystem>();
        talk?.TagEnemy(world, b, i);
        Crimes?.SetPending(world, i, Crime.CrimeCode.Kidnapping, victim.Faction, victimId, Crime.CrimeSystem.MinTimer);
        float chance = KidnapChance(world, i, b);
        float roll = Rng.Float(Rng.Hash(world.RollSeed, Rng.Key(kidnapperId), RngPurpose.Kidnap, (ulong)world.Tick)) * 100;
        bool success = roll <= chance;

        // A miss always trains assassination by 300; a hit by 100 only on a victim neither out nor dead (the branch that knocks it out,
        // FUN_14034ffa0).
        void Train(float amount)
        {
            if (cold.Stats is not { } stats || cold.Race is not { } race) return;

            var xp = _xp ??= new XpService(Constants, _bodyOptions);
            xp.Continuous(stats, race, StatsEnumerated.Assassination, 1, amount, ExperienceSource.Assassination);
        }
        if (success)
        {
            // Task_Kidnapping vfunc 2 flags the victim of a roll that took (status +0xe9); only the player's order 246 builds that task, so an NPC
            // kidnapper's sleeper is never flagged (docs/game/carry-loot.md "The kidnap victim flag").
            if (cold.Running is { Row: Meitou.Data.Gameplay.Ai.TaskType.KidnapOrder }) victim.KidnapVictim = true;
            if (victim.Medical is { Incapacitated: false } medical)
            {
                float assassination = cold.Stats?[StatsEnumerated.Assassination] ?? 0;
                medical.KnockOut(MedicalState.CapKoSeconds(KidnapKoMin + (KidnapKoMax - KidnapKoMin) * assassination * 0.01f, world.MaxKoSeconds));
                TaskStart.Stand(table, b);
                table.Next[b].Velocity = System.Numerics.Vector3.Zero;
                Train(100);
            }
            return true;
        }
        Train(300);
        bool asleep = Asleep(table, b);
        // The alarm goes to the town the victim stands in, not its squad's home town.
        var town = Crime.CrimeSystem.StandingTown(world, b);
        Crimes?.TownAlarm(world, i, town, Crime.CrimeCode.Kidnapping, victim.Faction);

        // The kidnapper is marked recently wanted (its status +0x110 = 250), so a looker who knows it recognises it at once.
        if (table.Cold(i) is { } kidnapper) kidnapper.RecentlyWanted = Crime.CrimeSystem.RecentlyWantedSeconds;
        if (talk is not null && victim.SquadId >= 0) talk.Memory.Remember(world, victim.SquadId, kidnapperId, Dialogue.MemoryTag.Intruder);
        world.Defer(new Dialogue.DialogueEvent(victimId, kidnapperId, 8) { Tick = world.Tick + 1 });

        // Every victim notices the kidnapper for 5 s: the forced sense with the alarm flag (FUN_14034ffa0:73 -> FUN_140858f40, entry seen flag set,
        // timer +0x3c = 5). The kidnap gives no fight: the victim's own chooser decides, for every faction.
        Aggro?.Alarm(world, victimId, kidnapperId);
        if (!asleep) return false;

        // The kidnap clears the in-bed state itself, then gives any victim order 116 Getting out of bed with the clear flag (FUN_1405d20d0, no
        // faction test): its list A (not in bed) holds, so it leaves the queue at once and no order holds the victim any more. Then the kidnapper
        // goes on the sleeper's threats list (FUN_1405cb0a0).
        if (victim.InSomething == Locks.HeldState.Bed) world.Fixtures.LeaveBed(world, victimId);
        OutOfBed(world, b);
        Threaten(world, b, i);

        return false;
    }

    /// <summary>
    /// A woken sleeper's order 116 (<see cref="Combat.BodyOrders.OutOfBed"/>), whose act-out stands it; one whose 116 does not start (an animal,
    /// whose repertoire lacks the row, or a character without a squad) stands from its sleep where it lies.
    /// </summary>
    static void OutOfBed(World world, int victim)
    {
        world.SystemOf<Combat.CombatSystem>()?.BodyOrders.OutOfBed(world, victim);
        if (world.Characters.Next[victim].Task == (byte)CharacterTask.Sleep) TaskStart.Stand(world.Characters, victim);
    }

    /// <summary>
    /// The timer of the pending Kidnapping a carrier gets for letting a kidnap victim go (<c>FUN_1405ce1e0</c>'s argument, <b>Observed</b>).
    /// </summary>
    const float LetGoCrimeTimer = 10;

    /// <summary>
    /// A carrier lets a kidnap victim go (<c>FUN_1405ce1e0</c>, <b>Verified</b>; <see cref="CharacterCold.KidnapVictim"/>): a victim that does not
    /// regard it as friendly has its squad tag it TEMP_ENEMY, and one that is conscious also makes the kidnapping a pending crime again and
    /// notices the carrier. Nothing without a dialogue system.
    /// </summary>
    void LetKidnapVictimGo(World world, int carrier, int body)
    {
        var table = world.Characters;
        if (table.Cold(body) is not { KidnapVictim: true } victim || world.SystemOf<Dialogue.DialogueSystem>() is not { } talk) return;
        if (CharacterFacts.RegardsFriendly(talk, world, body, carrier)) return;

        talk.TagEnemy(world, body, carrier);
        if (victim.Medical is { Incapacitated: true }) return;

        var victimId = table.IdOf(body);
        Crimes?.SetPending(world, carrier, Crime.CrimeCode.Kidnapping, victim.Faction, victimId, LetGoCrimeTimer);
        Aggro?.Alarm(world, victimId, table.IdOf(carrier));
    }

    #endregion
}