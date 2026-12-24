using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Combat;

/// <summary>
/// The numbers of one weapon item, computed once from its quality, the WEAPON record, the WEAPON_MANUFACTURER and the MATERIAL_SPECS_WEAPON model
/// (<c>FUN_140889cd0</c>, docs/game/combat.md "Weapons and damage", <b>Verified</b>).
/// </summary>
/// <param name="Quality">The item's quality fraction q in [0, 1] (the weapon level x 0.01: a manufacturer's model entry gives the level).</param>
/// <param name="CutMultiplier">lerp(q, 0.3, 2) x the record's cut damage multiplier x the manufacturer's cut damage mod.</param>
/// <param name="BluntMultiplier">lerp(q, 0, 2) x the record's blunt damage multiplier x the manufacturer's blunt damage mod.</param>
/// <param name="MinCut">The record's min cut damage mult x the manufacturer's min cut damage.</param>
/// <param name="Weight">The inventory weight (<c>Item +0x120</c>): the larger of <c>weight kg</c> x the manufacturer's <c>weight mod</c> and 40 x
/// blunt multiplier x <c>weight mult</c> x <c>weapon inventory weight mult</c>.</param>
/// <param name="AttackMod">The record's attack mod plus the model's.</param>
/// <param name="DefenceMod">The record's defence mod plus the model's.</param>
public readonly record struct WeaponStats(float Quality, float CutMultiplier, float BluntMultiplier, float MinCut, float Weight, int AttackMod,
    int DefenceMod, int IndoorsMod)
{
    /// <summary>
    /// The combat weight (<c>Sword +0x230</c>, <c>FUN_140889cd0</c>): the larger of <c>weight kg</c> x the manufacturer's <c>weight mod</c> and
    /// 40 x blunt multiplier (without <c>weight mult</c> or <c>weapon inventory weight mult</c>), copied into <c>CharStats +0x228</c> for attack
    /// and block speed and strength XP. Defaults to <see cref="Weight"/> when constructed directly.
    /// </summary>
    public float CombatWeight { get; init; } = Weight;

    /// <summary>
    /// The numbers of a weapon of <paramref name="quality"/> (clamped to 0..1) from its record, manufacturer and material.
    /// </summary>
    public static WeaponStats Compute(float quality, WeaponData weapon, WeaponManufacturer manufacturer, WeaponMaterial material,
        CombatConstants constants)
    {
        float q = Math.Clamp(quality, 0, 1);
        float cut = Lerp(q, 0.3f, 2f) * weapon.CutDamageMultiplier * manufacturer.CutDamageMod;
        float blunt = Lerp(q, 0f, 2f) * weapon.BluntDamageMultiplier * manufacturer.BluntDamageMod;
        float minCut = weapon.MinCutDamageMult * manufacturer.MinCutDamage;
        float floor = weapon.WeightKg * manufacturer.WeightMod;
        float bluntWeight = 40 * blunt;
        float weight = MathF.Max(floor, bluntWeight * weapon.WeightMult * constants.WeaponInventoryWeightMult);
        float combatWeight = MathF.Max(floor, bluntWeight);

        return new WeaponStats(q, cut, blunt, minCut, weight, weapon.AttackMod + material.AttackMod,
            weapon.DefenceMod + material.DefenceMod, weapon.IndoorsMod)
        {
            CombatWeight = combatWeight,
        };
    }

    /// <summary>
    /// The game's <c>lerp(t, a, b)</c> (<c>140015b63</c>): the parameter first.
    /// </summary>
    public static float Lerp(float t, float a, float b) => a + (b - a) * t;
}

/// <summary>
/// A weapon in a character's hand: the record, its computed numbers, and the skill and animation kind it uses.
/// </summary>
public sealed class WeaponInstance(WeaponData data, WeaponStats stats)
{
    /// <summary>
    /// The WEAPON record's data.
    /// </summary>
    public WeaponData Data { get; } = data;

    /// <summary>
    /// The weapon's numbers at its quality.
    /// </summary>
    public WeaponStats Stats { get; } = stats;

    /// <summary>
    /// The cut and pierce multipliers' share of all three, which scales the dexterity XP of a blow (CharStats +0x19c cut, +0x1a0 blunt, +0x1a8 the
    /// record's pierce, <c>FUN_1408c6980</c>, <b>Verified</b>): 1 with no blunt, 0 for a purely blunt weapon, 1 when all are 0.
    /// </summary>
    public float CuttingShare { get; } = CutShare(stats.CutMultiplier, stats.BluntMultiplier, data.PierceDamageMultiplier);

    /// <summary>
    /// <see cref="CuttingShare"/> of the three multipliers.
    /// </summary>
    static float CutShare(float cut, float blunt, float pierce)
    {
        float sum = cut + blunt + pierce;
        return sum > 0 ? (cut + pierce) / sum : 1;
    }

    /// <summary>
    /// The skill the weapon's category uses (<c>FUN_140897f30</c>, <b>Observed</b>): katanas, sabres, hackers, heavy weapons, blunt, polearms;
    /// martial arts for fists and creature attacks. A weapon whose <see cref="WeaponData.ModSkill"/> names a code mod's skill uses that skill's
    /// number (<see cref="ModSkill.Stat"/>) instead; one naming no added skill keeps its category's.
    /// </summary>
    public StatsEnumerated Skill { get; } = SkillOf(data);

    /// <summary>
    /// The weapon kind the animations and techniques are matched with.
    /// </summary>
    public WeaponKinds Kind { get; } = KindOf(data.AnimationCategory);

    /// <summary>
    /// Whether the weapon can block (its record's).
    /// </summary>
    public bool CanBlock => Data.CanBlock;

    /// <summary>
    /// A weapon of <paramref name="quality"/> from its record; a missing manufacturer or material is the neutral one.
    /// </summary>
    public static WeaponInstance Create(float quality, WeaponData data, WeaponManufacturer? manufacturer, WeaponMaterial? material,
        CombatConstants constants) =>
        new(data, WeaponStats.Compute(quality, data, manufacturer ?? WeaponManufacturer.Neutral, material ?? WeaponMaterial.None, constants));

    /// <summary>
    /// The skill a weapon record uses: the code mod's skill it names (<see cref="WeaponData.ModSkill"/>) once a mod added it, else its category's.
    /// </summary>
    public static StatsEnumerated SkillOf(WeaponData data) =>
        data.ModSkill is { } id && ModSkills.Find(id) is { } skill ? skill.Stat : SkillOf(data.SkillCategory);

    /// <summary>
    /// The skill of weapon category <paramref name="category"/> (martial arts for any other).
    /// </summary>
    public static StatsEnumerated SkillOf(int category) => category switch
    {
        (int)WeaponCategory.Katanas => StatsEnumerated.Katanas,
        (int)WeaponCategory.Sabres => StatsEnumerated.Sabres,
        (int)WeaponCategory.Blunt => StatsEnumerated.Blunt,
        (int)WeaponCategory.Heavy => StatsEnumerated.HeavyWeapons,
        (int)WeaponCategory.Hackers => StatsEnumerated.Hackers,
        (int)WeaponCategory.Polearms => StatsEnumerated.Polearms,
        (int)WeaponCategory.Bow => StatsEnumerated.Crossbows,
        (int)WeaponCategory.Turret => StatsEnumerated.Turrets,
        _ => StatsEnumerated.MartialArts,
    };

    /// <summary>
    /// The weapon type bit of a category, what a technique's validity flags are matched with (a technique's "1 handed" flag is not tested: how it
    /// splits one- and two-handed weapons is <b>Unknown</b>).
    /// </summary>
    public static WeaponKinds KindOf(int category) => WeaponCategories.TechniqueKind(category);
}
