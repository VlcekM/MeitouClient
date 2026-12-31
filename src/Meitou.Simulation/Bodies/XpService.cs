using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// The combat XP events of <c>FUN_1408c6980</c> (docs/game/character-stats.md "Levelling"; the numbering is the original's).
/// </summary>
public enum XpEvent
{
    /// <summary>
    /// 0: a hit landed.
    /// </summary>
    HitDealt = 0,
    /// <summary>
    /// 1: a blow the defender blocked: the same with smaller gains.
    /// </summary>
    GlancingHit = 1,
    /// <summary>
    /// 2: the defender's, for a blow it blocked.
    /// </summary>
    Defended = 2,
    /// <summary>
    /// 4: a hit taken.
    /// </summary>
    HitTaken = 4,
    /// <summary>
    /// 6: a blow the defender dodged (<c>FUN_14060a2f0</c>, <b>Verified</b>): the attacker's smallest gains, none of dexterity.
    /// </summary>
    Event6 = 6,
}

/// <summary>
/// One combat XP event of a character (<see cref="XpService.Combat(CharacterStats, RaceData, in CombatXp)"/>).
/// </summary>
/// <param name="Event">What happened.</param>
/// <param name="Unarmed">The character fights with its fists (stat-set kind 5): it trains martial arts in place of melee attack.</param>
/// <param name="WeaponStat">The current weapon's skill, none to train none.</param>
/// <param name="OpponentSkill">The opponent's defence rating for the attacker's events, its attack rating for the defender's.</param>
/// <param name="StrengthFactor"><see cref="XpService.WeaponWeightStrengthFactor"/>, or for unarmed 1 - the encumbrance factor.</param>
public readonly record struct CombatXp(XpEvent Event, bool Unarmed, StatsEnumerated WeaponStat, float OpponentSkill, float StrengthFactor)
{
    /// <summary>
    /// The incoming packet's cut + blunt + pierce + stun (<see cref="XpEvent.HitTaken"/> only).
    /// </summary>
    public float DamageTaken { get; init; }

    /// <summary>
    /// The character's effective rating (<c>FUN_140884ee0</c> attack for the attacker's events, <c>FUN_140886290(x, 0)</c> defence for the
    /// defender's), with encumbrance, gear, indoors, dust and stat scale; null: the stored stat.
    /// </summary>
    public float? OwnSkill { get; init; }

    /// <summary>
    /// The opponent's defence rating, which the weapon skill is measured against in every event (<b>Verified</b>, <c>FUN_1408c6980</c>); null:
    /// <see cref="OpponentSkill"/>.
    /// </summary>
    public float? OpponentDefence { get; init; }

    /// <summary>
    /// The share of a hit's or a blocked blow's dexterity gain the weapon gives (<see cref="Combat.WeaponInstance.CuttingShare"/>; 1 unarmed).
    /// </summary>
    public float DexterityShare { get; init; } = 1;

    /// <summary>
    /// How many fight the character (<see cref="Combat.CombatSystem.FightersAt"/>).
    /// </summary>
    public int Opponents { get; init; } = 1;

    /// <summary>
    /// Multiplier applied to this event's combat XP gains (1 normal; e.g. <see cref="ServerScaling.SparringXp"/> while sparring).
    /// </summary>
    public float Multiplier { get; init; } = 1;
}

/// <summary>
/// The XP sources: what raises which stat and by how much (docs/game/character-stats.md "Levelling (XP)"). Other systems call these with the
/// character's <see cref="CharacterStats"/> and race; each ends in <see cref="CharacterStats.Gain"/> (first aid and mass combat add straight), which
/// asks the code mods' experience filters with the entry's <see cref="ExperienceSource"/>. The service holds only constants and options, so one
/// instance serves every character on every thread.
/// <para>Time units: the continuous gains take <c>dtSeconds</c>, the game-speed-scaled frame time of game-loop.md (the original's third time
/// value); the medical code uses game hours. The per-event gains take no time.</para>
/// </summary>
public sealed class XpService(GameConstants constants, BodyOptions options)
{
    /// <summary>
    /// 0.02, the per-second factor of the continuous gains (<b>Verified</b>: the float in the exe's <c>.data</c>).
    /// </summary>
    public const float ContinuousRate = 0.02f;

    /// <summary>
    /// The medic skill from which an XP rate above 1 (<see cref="CharacterStats.RateOf"/>) no longer applies to <see cref="Medic"/>.
    /// </summary>
    const float MedicRateLimit = 100;

    /// <summary>
    /// Base of a per-event gain: <c>exp gain multiplier</c> (already x0.25, 0.75 in the base game) x 0.1 = 0.075.
    /// </summary>
    public float EventUnit => constants.ExpGainMultiplier * 0.1f;

    /// <summary>
    /// The ends the skill-difference factor is held to before the crowd bonus (<c>DAT_14167fad0</c>, <c>DAT_141693f2c</c>) and after it.
    /// </summary>
    const float SkillFactorMin = 0.1f, SkillFactorMax = 6, CrowdFactorMin = 0.01f, CrowdFactorMax = 10;

    /// <summary>
    /// <see cref="SkillDifferenceFactor(float, float, int)"/> against one opponent.
    /// </summary>
    public float SkillDifferenceFactor(float own, float other) => SkillDifferenceFactor(own, other, 1);

    /// <summary>
    /// The skill-difference factor (<c>FUN_1408c5fa0</c>, <b>Verified</b>, disassembly): 1 + (other - own) x 0.01 x (100 / K), K = <c>skill diff xp
    /// 2x bonus</c> (10) when the other is better, <c>skill diff xp 0x penalty</c> (25) when worse, held to 0.1..6. So +10 gives 2 and -25 or less
    /// the floor. Then x (1 + 0.1 for each of the <paramref name="opponents"/> fighting the character past the first), held to 0.01..10.
    /// </summary>
    public float SkillDifferenceFactor(float own, float other, int opponents)
    {
        float diff = other - own;
        float k = diff >= 0 ? constants.SkillDiffXp2XBonus : constants.SkillDiffXp0XPenalty;
        float factor = 1 + diff * 0.01f * (100 / k);

        // written so a NaN (a mod's K of 0 at equal skill) takes the floor, as in the original
        factor = factor > SkillFactorMin ? MathF.Min(factor, SkillFactorMax) : SkillFactorMin;
        if (opponents > 1) factor *= 1 + (opponents - 1) / 10f;

        return Math.Clamp(factor, CrowdFactorMin, CrowdFactorMax);
    }

    /// <summary>
    /// The generic continuous entry (<c>FUN_1408c6430</c>): the stat rises by the core gain of <c>0.02 x dt x exp gain multiplier x amount x
    /// race[stat]</c>, from <paramref name="source"/>.
    /// </summary>
    public float Continuous(CharacterStats stats, RaceData race, StatsEnumerated stat, float dtSeconds, float amount, ExperienceSource source) =>
        stats.Gain(stat, ContinuousRate * dtSeconds * constants.ExpGainMultiplier * amount * race.StatMultiplier(stat), CharacterStats.XpCap, source);

    /// <summary>
    /// <see cref="Continuous(CharacterStats, RaceData, StatsEnumerated, float, float, ExperienceSource)"/> from <see cref="ExperienceSource.Other"/>,
    /// as a code mod built before the sources calls it.
    /// </summary>
    public float Continuous(CharacterStats stats, RaceData race, StatsEnumerated stat, float dtSeconds, float amount) =>
        Continuous(stats, race, stat, dtSeconds, amount, ExperienceSource.Other);

    /// <summary>
    /// The continuous entry with a cap (<c>FUN_1408c64f0</c>, <b>Verified</b> by decompile; the training dummy's): nothing once the stat is at the
    /// cap, else the same gain with the core curve ((cap - stat) / cap)^2, so the stat only creeps towards the cap and never reaches it. Its
    /// source is <see cref="ExperienceSource.Training"/>.
    /// </summary>
    public float Capped(CharacterStats stats, RaceData race, StatsEnumerated stat, float dtSeconds, float amount, float cap) =>
        stats.Stored(stat) < cap
            ? stats.Gain(stat, ContinuousRate * dtSeconds * constants.ExpGainMultiplier * amount * race.StatMultiplier(stat), cap,
                ExperienceSource.Training)
            : stats.Stored(stat);

    /// <summary>
    /// A per-event gain: the core gain of <c>0.075 x factor x race[stat]</c> (<paramref name="factor"/> carries the event's coefficient and the
    /// skill-difference factor), from <paramref name="source"/>.
    /// </summary>
    public float PerEvent(CharacterStats stats, RaceData race, StatsEnumerated stat, float factor, ExperienceSource source) =>
        stats.Gain(stat, EventUnit * factor * race.StatMultiplier(stat), CharacterStats.XpCap, source);

    /// <summary>
    /// <see cref="PerEvent(CharacterStats, RaceData, StatsEnumerated, float, ExperienceSource)"/> from <see cref="ExperienceSource.Other"/>, as a
    /// code mod built before the sources calls it.
    /// </summary>
    public float PerEvent(CharacterStats stats, RaceData race, StatsEnumerated stat, float factor) =>
        PerEvent(stats, race, stat, factor, ExperienceSource.Other);

    /// <summary>
    /// The weapon-weight factor for strength XP (<c>FUN_1408838e0</c>): <c>min strength xp mult</c> + clamp((weapon weight - strength x injury
    /// multiplier) / <c>weight strength diff 1x</c>, 0, <c>weight strength diff max</c>). A heavy weapon trains strength faster.
    /// </summary>
    public float WeaponWeightStrengthFactor(float weaponWeight, float strength, float strengthInjuryMultiplier) =>
        constants.MinStrengthXpMult
            + Math.Clamp((weaponWeight - strength * strengthInjuryMultiplier) / constants.WeightStrengthDiff1X, 0, constants.WeightStrengthDiffMax);

    /// <summary>
    /// <see cref="Combat(CharacterStats, RaceData, in CombatXp)"/> from the stored skills, against one opponent.
    /// </summary>
    public void Combat(CharacterStats stats, RaceData race, XpEvent ev, bool unarmed, StatsEnumerated weaponStat, float opponentSkill,
        float strengthFactor, float damageTaken = 0) =>
        Combat(stats, race, ev, unarmed, weaponStat, opponentSkill, strengthFactor, damageTaken, ownSkill: null);

    /// <summary>
    /// <see cref="Combat(CharacterStats, RaceData, in CombatXp)"/> against one opponent, with the character's effective rating
    /// (<see cref="CombatXp.OwnSkill"/>).
    /// </summary>
    public void Combat(CharacterStats stats, RaceData race, XpEvent ev, bool unarmed, StatsEnumerated weaponStat, float opponentSkill,
        float strengthFactor, float damageTaken, float? ownSkill) =>
        Combat(stats, race, new CombatXp(ev, unarmed, weaponStat, opponentSkill, strengthFactor)
        {
            DamageTaken = damageTaken,
            OwnSkill = ownSkill,
        });

    /// <summary>
    /// A combat event for one character (<c>FUN_1408c6980</c>, <b>Verified</b> coefficients by decompile, docs/game/character-stats.md "Levelling"):
    /// per event, which stats gain and by how much. The gains are scaled by the Global damage multiplier option.
    /// </summary>
    public void Combat(CharacterStats stats, RaceData race, in CombatXp xp)
    {
        switch (xp.Event)
        {
            case XpEvent.HitDealt:
                AttackXp(stats, race, xp, attack: 1, dexterity: 1);
                WeaponXp(stats, race, xp, 1);
                StrengthXp(stats, race, xp, 1);
                break;
            case XpEvent.GlancingHit:
                AttackXp(stats, race, xp, attack: 0.5f, dexterity: 0.5f);
                WeaponXp(stats, race, xp, 0.4f);
                StrengthXp(stats, race, xp, 1);
                break;
            case XpEvent.Event6:
                DodgedAttackXp(stats, race, xp);
                WeaponXp(stats, race, xp, 0.1f);
                StrengthXp(stats, race, xp, 1);
                break;
            case XpEvent.Defended:
                BlockXp(stats, race, xp);
                WeaponXp(stats, race, xp, 0.1f);
                StrengthXp(stats, race, xp, 0.4f);
                break;
            case XpEvent.HitTaken:
                HitTakenXp(stats, race, xp);
                StrengthXp(stats, race, xp, 0.1f);
                break;
        }
    }

    /// <summary>
    /// The attack stat and dexterity of a blow that landed or was blocked, both with the attack's skill difference. The attack gain takes the race's
    /// melee attack entry (map[2]) even when unarmed (<b>Verified</b>, <c>FUN_1408c6980</c>).
    /// </summary>
    void AttackXp(CharacterStats stats, RaceData race, in CombatXp xp, float attack, float dexterity)
    {
        var stat = AttackStat(xp);
        float g = options.GlobalDamageMultiplier * xp.Multiplier;
        float difference = SkillDifferenceFactor(xp.OwnSkill ?? stats.Stored(stat), xp.OpponentSkill, xp.Opponents);

        CombatGain(stats, stat, EventUnit * g * attack * difference * race.StatMultiplier(StatsEnumerated.MeleeAttack));
        PerEvent(stats, race, StatsEnumerated.Dexterity, g * dexterity * difference * xp.DexterityShare, ExperienceSource.Combat);
    }

    /// <summary>
    /// The attack stat of a dodged blow: the race entry (map[2]) scales the skill inside the difference, not the gain.
    /// </summary>
    void DodgedAttackXp(CharacterStats stats, RaceData race, in CombatXp xp)
    {
        var stat = AttackStat(xp);
        float own = (xp.OwnSkill ?? stats.Stored(stat)) * race.StatMultiplier(StatsEnumerated.MeleeAttack);
        float difference = SkillDifferenceFactor(own, xp.OpponentSkill, xp.Opponents);

        CombatGain(stats, stat, EventUnit * options.GlobalDamageMultiplier * xp.Multiplier * 0.25f * difference);
    }

    /// <summary>
    /// The stat an attack trains: martial arts for fists, else melee attack.
    /// </summary>
    static StatsEnumerated AttackStat(in CombatXp xp) => xp.Unarmed ? StatsEnumerated.MartialArts : StatsEnumerated.MeleeAttack;

    /// <summary>
    /// The current weapon's skill against the opponent's defence: the gain takes no race factor, the race's STAT_WEAPONS entry (map[20]) scales the
    /// skill inside the difference instead.
    /// </summary>
    void WeaponXp(CharacterStats stats, RaceData race, in CombatXp xp, float share)
    {
        if (xp.WeaponStat == StatsEnumerated.None) return;

        float own = stats.Stored(xp.WeaponStat) * stats.Scale * race.StatMultiplier(StatsEnumerated.Weapons);
        float difference = SkillDifferenceFactor(own, xp.OpponentDefence ?? xp.OpponentSkill, xp.Opponents);
        CombatGain(stats, xp.WeaponStat, EventUnit * options.GlobalDamageMultiplier * xp.Multiplier * share * difference);
    }

    /// <summary>
    /// Melee defence for a blocked blow: the race entry (map[19]) scales the skill inside the difference.
    /// </summary>
    void BlockXp(CharacterStats stats, RaceData race, in CombatXp xp)
    {
        float own = (xp.OwnSkill ?? stats.Stored(StatsEnumerated.MeleeDefence)) * race.StatMultiplier(StatsEnumerated.MeleeDefence);
        CombatGain(stats, StatsEnumerated.MeleeDefence,
            EventUnit * options.GlobalDamageMultiplier * xp.Multiplier * 0.25f * SkillDifferenceFactor(own, xp.OpponentSkill, xp.Opponents));
    }

    /// <summary>
    /// Melee defence and toughness for a hit taken. An unarmed fighter trains dodge in place of defence (<c>FUN_1408c6360</c>; the caller's
    /// <see cref="Dodge(CharacterStats, RaceData, float, float, float, bool, int)"/>). Toughness compares toughness x CharStats +0x34 (the stat
    /// scale) with the packet's four terms.
    /// </summary>
    void HitTakenXp(CharacterStats stats, RaceData race, in CombatXp xp)
    {
        float g = options.GlobalDamageMultiplier * xp.Multiplier;
        if (!xp.Unarmed)
        {
            float own = xp.OwnSkill ?? stats.Stored(StatsEnumerated.MeleeDefence);
            PerEvent(stats, race, StatsEnumerated.MeleeDefence, g * 2 * SkillDifferenceFactor(own, xp.OpponentSkill, xp.Opponents),
                ExperienceSource.Combat);
        }

        float toughness = stats.Stored(StatsEnumerated.Toughness) * stats.Scale;
        float difference = SkillDifferenceFactor(toughness, xp.DamageTaken, xp.Opponents);
        CombatGain(stats, StatsEnumerated.Toughness,
            EventUnit * g * constants.XpRateToughness * difference * race.StatMultiplier(StatsEnumerated.Toughness));
    }

    /// <summary>
    /// The strength every event ends with: core(0.075 x 0.55 x 2 x xp rate strength x race[1]), scaled by the event's
    /// <paramref name="share"/> and the weight factor.
    /// </summary>
    void StrengthXp(CharacterStats stats, RaceData race, in CombatXp xp, float share) =>
        CombatGain(stats, StatsEnumerated.Strength, 0.075f * 0.55f * 2 * constants.XpRateStrength * race.StatMultiplier(StatsEnumerated.Strength)
            * share * xp.StrengthFactor * options.GlobalDamageMultiplier * xp.Multiplier);

    /// <summary>
    /// <see cref="Dodge(CharacterStats, RaceData, float, float, float, bool, int)"/> against one opponent.
    /// </summary>
    public float Dodge(CharacterStats stats, RaceData race, float effectiveDodge, float attackerRating, float encumbrance, bool dodged) =>
        Dodge(stats, race, effectiveDodge, attackerRating, encumbrance, dodged, 1);

    /// <summary>
    /// Dodge from a defence (<c>FUN_1408c6360</c>, <b>Verified</b>): 0.075 x k x the encumbrance factor x race[dodge] x the skill difference of the
    /// effective dodge against the attacker's rating, k = 0.4 when a dodge was picked, 0.8 for a failed defence roll, a failed stumble break-out
    /// or an unarmed hit taken. <paramref name="opponents"/>: how many fight the character.
    /// </summary>
    public float Dodge(CharacterStats stats, RaceData race, float effectiveDodge, float attackerRating, float encumbrance, bool dodged,
        int opponents) =>
        Dodge(stats, race, effectiveDodge, attackerRating, encumbrance, dodged, opponents, multiplier: 1);

    /// <summary>
    /// <see cref="Dodge(CharacterStats, RaceData, float, float, float, bool, int)"/> scaled by <paramref name="multiplier"/>.
    /// </summary>
    internal float Dodge(CharacterStats stats, RaceData race, float effectiveDodge, float attackerRating, float encumbrance, bool dodged,
        int opponents, float multiplier)
    {
        float difference = SkillDifferenceFactor(effectiveDodge, attackerRating, opponents);
        return PerEvent(stats, race, StatsEnumerated.Dodge,
            options.GlobalDamageMultiplier * multiplier * (dodged ? 0.4f : 0.8f) * encumbrance * difference, ExperienceSource.Combat);
    }

    /// <summary>
    /// One core gain of a combat event (<see cref="ExperienceSource.Combat"/>).
    /// </summary>
    static void CombatGain(CharacterStats stats, StatsEnumerated stat, float amount) =>
        stats.Gain(stat, amount, CharacterStats.XpCap, ExperienceSource.Combat);

    /// <summary>
    /// Toughness from a martial artist's own punch (<c>FUN_1408c68e0</c>, called only from <c>MedicalSystem::punchSomething</c>): 0.075 x k x <c>xp
    /// rate toughness</c> x race[toughness] x the Global damage multiplier, k = 0.25 for hit material 1 (metal), 0.5 for 5 (blocked), else 0.05.
    /// </summary>
    public float ToughnessFromDamage(CharacterStats stats, RaceData race, int material) =>
        ToughnessFromDamage(stats, race, material, multiplier: 1);

    /// <summary>
    /// <see cref="ToughnessFromDamage(CharacterStats, RaceData, int)"/> scaled by <paramref name="multiplier"/>.
    /// </summary>
    internal float ToughnessFromDamage(CharacterStats stats, RaceData race, int material, float multiplier)
    {
        float k = material == 1 ? 0.25f : material == 5 ? 0.5f : 0.05f;
        return stats.Gain(StatsEnumerated.Toughness,
            0.075f * k * constants.XpRateToughness * race.StatMultiplier(StatsEnumerated.Toughness) * options.GlobalDamageMultiplier * multiplier,
            CharacterStats.XpCap, ExperienceSource.Injury);
    }

    /// <summary>
    /// Toughness from losing a limb (<c>FUN_14064edc0</c>): the generic entry with dt 1 and amount 300, a large one-off gain.
    /// </summary>
    public float ToughnessFromLimbLoss(CharacterStats stats, RaceData race) =>
        Continuous(stats, race, StatsEnumerated.Toughness, 1, 300, ExperienceSource.Injury);

    /// <summary>
    /// Strength from carrying (<c>FUN_1408c60c0</c>, called by the movement tick): amount = (1 - e)^2 capped at 0.5, <paramref name="doubled"/> while
    /// the character carries something (Character <c>+0x388</c>, the type of its <c>carryingObject</c> handle, is not 11 NULL_ITEM; KenshiLib
    /// 1ce4a16), times <c>xp rate strength from walking</c>, through the continuous entry.
    /// </summary>
    public float StrengthFromCarrying(CharacterStats stats, RaceData race, float encumbranceFactor, float dtSeconds, bool doubled) =>
        Continuous(stats, race, StatsEnumerated.Strength, dtSeconds, StrengthCarryRate(encumbranceFactor, doubled), ExperienceSource.Movement);

    /// <summary>
    /// The amount <see cref="StrengthFromCarrying"/> feeds the continuous entry, which the information panel shows as "Strength XP:"
    /// (<c>FUN_1408c60c0</c>; 0 when unencumbered).
    /// </summary>
    public float StrengthCarryRate(float encumbranceFactor, bool doubled) =>
        1 - encumbranceFactor <= 0
            ? 0
            : MathF.Min((1 - encumbranceFactor) * (1 - encumbranceFactor), 0.5f) * (doubled ? 2 : 1) * constants.XpRateStrengthFromWalking;

    /// <summary>
    /// What the information panel shows as "Athletics XP:" (<c>FUN_1408c5ec0</c>): the encumbrance factor, x1.5 above 80 % of the run value;
    /// <see cref="AthleticsFromRunning"/> scales it by <c>xp rate athletics</c>.
    /// </summary>
    public static float AthleticsRate(float encumbranceFactor, float speed, float runValue) =>
        MathF.Max(encumbranceFactor, 0) * (runValue * 0.8f < speed ? 1.5f : 1);

    /// <summary>
    /// Athletics from moving (<c>FUN_1408c6660</c>, <c>FUN_1408c5ec0</c>, <b>Verified</b>): <see cref="AthleticsRate"/> (x1.5 when the speed is over
    /// 80% of the run value <paramref name="runValue"/>, not the current maximum) times <c>xp rate athletics</c> through the continuous entry.
    /// </summary>
    public float AthleticsFromRunning(CharacterStats stats, RaceData race, float encumbranceFactor, float speed, float runValue, float dtSeconds)
    {
        float amount = AthleticsRate(encumbranceFactor, speed, runValue) * constants.XpRateAthletics;
        return Continuous(stats, race, StatsEnumerated.Athletics, dtSeconds, amount, ExperienceSource.Movement);
    }

    /// <summary>
    /// Swimming (stat 23) gains 5, or 10 when carrying, while in water (through the continuous entry).
    /// </summary>
    public float SwimmingInWater(CharacterStats stats, RaceData race, bool carrying, float dtSeconds) =>
        Continuous(stats, race, StatsEnumerated.Swimming, dtSeconds, carrying ? 10 : 5, ExperienceSource.Movement);

    /// <summary>
    /// Stealth while sneaking (<c>FUN_1408c65a0</c>, from the sneaker's sense update): the continuous entry with amount 0.2 when no hostile NPC is
    /// about, 0.9 when one has it within sight range unseen, 1.5 when a looker's spot meter on it is filling or full (Verified literals; the "about"
    /// and "seen" gates are <b>Observed</b> readings of the original's flags). The per-hearing-check gain of <c>FUN_1408c7330</c> is
    /// <see cref="HearingCheck"/>.
    /// </summary>
    public float Sneaking(CharacterStats stats, RaceData race, StealthExposure exposure, float dtSeconds, bool moving = true) =>
        Continuous(stats, race, StatsEnumerated.Stealth, dtSeconds, SneakRate(exposure) * (moving ? 1 : NotMovingFactor), ExperienceSource.Stealth);

    /// <summary>
    /// The factor on the sneak rate while the sneaker is not moving (<c>FUN_1408c65a0</c>, double <c>DAT_14168a318</c> = 0.1, <b>Verified</b>).
    /// </summary>
    public const float NotMovingFactor = 0.1f;

    /// <summary>
    /// The amount <see cref="Sneaking"/> feeds the continuous entry (<c>CharStats +0x170</c>, which the Stealth line's tooltip shows as "XP rate:").
    /// </summary>
    public static float SneakRate(StealthExposure exposure) =>
        exposure switch { StealthExposure.Unobserved => 0.2f, StealthExposure.Near => 0.9f, _ => 1.5f };

    /// <summary>
    /// The factor after each hearing check (<c>FUN_1408c7330</c>: <c>DAT_1416ae650</c> = 0.7, <b>Verified</b>).
    /// </summary>
    public const float HearingFactorDecay = 0.7f;

    /// <summary>
    /// The amount of one hearing check's stealth XP before the exposure factor (<c>FUN_1408c7330</c>, <b>Verified</b>): 2 when the listener regards
    /// the heard character as an enemy, 2 more when <paramref name="home"/> (<see cref="AggroSystem"/> reads the rule), x20 (<c>DAT_141683188</c>)
    /// when it was heard.
    /// </summary>
    public static float HearingAmount(bool enemy, bool home, bool heard) => ((enemy ? 2 : 0) + (home ? 2 : 0)) * (heard ? 20 : 1);

    /// <summary>
    /// Stealth from the hearing checks: the generic entry with dt 1 (<c>DAT_14167c308</c>) and the summed amounts.
    /// </summary>
    public float HearingCheck(CharacterStats stats, RaceData race, float amount) =>
        Continuous(stats, race, StatsEnumerated.Stealth, 1, amount, ExperienceSource.Stealth);

    /// <summary>
    /// Lockpicking (<c>FUN_1408c62e0</c>): 1.2 x race[37] on success, 0.24 x on failure, straight into the core curve.
    /// </summary>
    public float Lockpicking(CharacterStats stats, RaceData race, bool success) =>
        stats.Gain(StatsEnumerated.Lockpicking, (success ? 1.2f : 0.24f) * race.StatMultiplier(StatsEnumerated.Lockpicking), CharacterStats.XpCap,
            ExperienceSource.Lockpicking);

    /// <summary>
    /// Engineering (<c>FUN_1408c6250</c>): <c>0.02 x dt x 0.75 x race[5] x 0.75</c>, i.e. the continuous entry with amount 0.75.
    /// </summary>
    public float Engineering(CharacterStats stats, RaceData race, float dtSeconds) =>
        Continuous(stats, race, StatsEnumerated.Engineering, dtSeconds, 0.75f, ExperienceSource.Building);

    /// <summary>
    /// Medic (<c>FUN_1408c6130</c>, <b>Verified</b> decompile): <c>dt / T x exp gain multiplier x race[stat]</c> added straight to the stat (no core
    /// curve, no cap), T seconds per point = lerp(<c>XP rate medic 1</c>, <c>XP rate medic 99</c>, skill / 100) and nothing when T is not above 0
    /// (the order of the lerp's ends is read from the editor's field names). The race factor is the medic race's entry for the patient race's <c>heal
    /// stat</c>. Meitou: the time counts the stat's XP rate times (<see cref="CharacterStats.RateOf"/>), a raise only below 100 (the gain has no cap
    /// to stop it).
    /// </summary>
    public float Medic(CharacterStats stats, RaceData patientRace, RaceData medicRace, float dtSeconds, StatsEnumerated? healStat = null)
    {
        var stat = healStat ?? patientRace.HealStat;
        float skill = stats.Stored(stat);
        float t = skill * 0.01f;
        float secondsPerPoint = constants.XpRateMedic1 + (constants.XpRateMedic99 - constants.XpRateMedic1) * t;
        if (!(secondsPerPoint > 0)) return skill;

        float own = stats.RateOf(stat);
        float rate = own > 1 && skill >= MedicRateLimit ? 1 : own;
        float gain = dtSeconds * rate / secondsPerPoint * constants.ExpGainMultiplier * medicRace.StatMultiplier(patientRace.HealStat);
        return stats[stat] = skill + stats.FilterStraight(stat, gain, ExperienceSource.FirstAid, MedicRateLimit);
    }

    /// <summary>
    /// Mass combat (<c>FUN_1408c5e80</c>, <b>Verified</b> decompile): +0x9c rises by the exp gain multiplier x 0.05 per call, added straight (no core
    /// curve). Its one caller is the answer to a slot ask (<c>FUN_140666a30</c>, docs/game/combat.md "Attack slots and circling"): the asked
    /// character's, when it is stumbling or already fighting. The stat is save-only (nothing reads it). Called from
    /// <c>CombatSystem.MassCombatEffect</c>.
    /// </summary>
    public float MassCombat(CharacterStats stats) => MassCombat(stats, multiplier: 1);

    /// <summary>
    /// <see cref="MassCombat(CharacterStats)"/> scaled by <paramref name="multiplier"/>.
    /// </summary>
    internal float MassCombat(CharacterStats stats, float multiplier) =>
        stats[StatsEnumerated.MassCombat] = stats.Stored(StatsEnumerated.MassCombat)
            + stats.FilterStraight(StatsEnumerated.MassCombat, constants.ExpGainMultiplier * 0.05f * stats.XpRate * multiplier,
                ExperienceSource.Combat, float.PositiveInfinity);

    /// <summary>
    /// Toughness for every hit that leaves a vital part under 0, conscious or not (<c>FUN_1408c6720</c>, from the part damage <c>FUN_14064f300</c>,
    /// <b>Verified</b> decompile; not for a blood-loss or leg knock-out): the core gain of 0.075 (exp gain multiplier x 0.1) x race[toughness].
    /// </summary>
    public float ToughnessFromKnockOut(CharacterStats stats, RaceData race) => ToughnessFromKnockOut(stats, race, multiplier: 1);

    /// <summary>
    /// <see cref="ToughnessFromKnockOut(CharacterStats, RaceData)"/> scaled by <paramref name="multiplier"/>.
    /// </summary>
    internal float ToughnessFromKnockOut(CharacterStats stats, RaceData race, float multiplier) =>
        stats.Gain(StatsEnumerated.Toughness, EventUnit * race.StatMultiplier(StatsEnumerated.Toughness) * multiplier, CharacterStats.XpCap,
            ExperienceSource.Injury);

    /// <summary>
    /// The Toughness XP multiplier f (the HUD's, <c>FUN_1408c6780</c>): 1, or 2 with the left arm crippled, plus 2 for the right arm, 2 while the
    /// blood-loss trauma flag is set, and 2 for the "Critical wounds" term, which tests the worst part's fraction (at most 1) against 15 and so is
    /// always on.
    /// </summary>
    public static float ToughnessFactor(MedicalState medical)
    {
        var arms = medical.Aggregates();
        return (arms.LeftArmDisabled ? 2 : 1) + (arms.RightArmDisabled ? 2 : 0) + (medical.BloodKo ? 2 : 0) + 2;
    }

    /// <summary>
    /// Toughness for getting up on the player's order near enemies (<c>FUN_1408c6780</c>, <b>Observed</b>): the core gain of 0.075 x f x
    /// (<paramref name="enemies"/> + 10) x race[toughness], f = <see cref="ToughnessFactor"/>.
    /// </summary>
    public float ToughnessFromGettingUp(CharacterStats stats, RaceData race, MedicalState medical, int enemies) =>
        PerEvent(stats, race, StatsEnumerated.Toughness, ToughnessFactor(medical) * (enemies + 10), ExperienceSource.Injury);
}