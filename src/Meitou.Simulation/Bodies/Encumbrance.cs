using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// Carrying capacity and the encumbrance factor (docs/game/character-stats.md "Encumbrance and carrying", <b>Verified</b> in game,
/// <c>FUN_1408838b0</c>, <c>FUN_140884780</c>).
/// </summary>
public static class Encumbrance
{
    /// <summary>
    /// Carried weight W: the inventory's total weight (weapons already scaled by <c>weapon inventory weight mult</c>, see <see cref="WeaponWeight"/>)
    /// plus <c>carry person weight</c> when carrying a person.
    /// </summary>
    public static float CarriedWeight(GameConstants c, float inventoryWeight, bool carryingPerson) =>
        inventoryWeight + (carryingPerson ? c.CarryPersonWeight : 0);

    /// <summary>
    /// A weapon's weight in the inventory total: <c>weapon inventory weight mult</c> (0.5) times its weight.
    /// </summary>
    public static float WeaponWeight(GameConstants c, float weaponWeight) => weaponWeight * c.WeaponInventoryWeightMult;

    /// <summary>
    /// Capacity C = <c>carry weight mult</c> x strength x strengthInjuryMultiplier + <c>encumbrance base</c>.
    /// <paramref name="strengthInjuryMultiplier"/> is the stat multiplier of strength (<see cref="MedicalState.StatMultiplier"/> with strength, 1
    /// when unhurt).
    /// </summary>
    public static float Capacity(GameConstants c, float strength, float strengthInjuryMultiplier = 1) =>
        c.CarryWeightMult * strength * strengthInjuryMultiplier + c.EncumbranceBase;

    /// <summary>
    /// <see cref="Capacity(GameConstants, float, float)"/> with a code mod's <paramref name="modifiers"/> (<see cref="CharacterStats.CarryModifiers"/>,
    /// null: none) applied to the whole of C.
    /// </summary>
    public static float Capacity(GameConstants c, float strength, float strengthInjuryMultiplier, CarryModifiers? modifiers)
    {
        float capacity = Capacity(c, strength, strengthInjuryMultiplier);
        return modifiers is null ? capacity : modifiers.Apply(capacity);
    }

    /// <summary>
    /// The maximum the inventory window prints (<b>Observed</b>, docs/game/ui-screens.md "Total Weight"): the strength (times the stats
    /// multiplier, which is an animal's age, and its injury multiplier) plus <c>encumbrance base</c>, truncated. It has no <c>carry weight mult</c>:
    /// that only enters the capacity of the encumbrance factor (<see cref="Capacity(GameConstants, float, float)"/>).
    /// </summary>
    public static float WindowCapacity(GameConstants c, float strength, float strengthInjuryMultiplier = 1) =>
        MathF.Floor(strength * strengthInjuryMultiplier + c.EncumbranceBase);

    /// <summary>
    /// <see cref="WindowCapacity(GameConstants, float, float)"/> with a code mod's <paramref name="modifiers"/> (null: none) applied before the
    /// truncation.
    /// </summary>
    public static float WindowCapacity(GameConstants c, float strength, float strengthInjuryMultiplier, CarryModifiers? modifiers)
    {
        float capacity = strength * strengthInjuryMultiplier + c.EncumbranceBase;
        return MathF.Floor(modifiers is null ? capacity : modifiers.Apply(capacity));
    }

    /// <summary>
    /// The encumbrance factor e = clamp((C - 0.05 W) / (0.95 W), 0, 1): 1 while W &lt;= C, about 0.47 at W = 2C, 0 at W = 20C. It multiplies run
    /// speed, raises the hunger rate (1 + (1 - e) x <c>encumbrance hunger rate</c>) and feeds strength and athletics XP.
    /// </summary>
    public static float Factor(float carriedWeight, float capacity)
    {
        if (carriedWeight <= 0) return 1;
        return Math.Clamp((capacity - 0.05f * carriedWeight) / (0.95f * carriedWeight), 0, 1);
    }

    /// <summary>
    /// The factor of a character: weight and capacity from its strength and injuries.
    /// </summary>
    public static float Factor(GameConstants c, float inventoryWeight, bool carryingPerson, float strength, float strengthInjuryMultiplier = 1) =>
        Factor(CarriedWeight(c, inventoryWeight, carryingPerson), Capacity(c, strength, strengthInjuryMultiplier));

    /// <summary>
    /// The factor of a character with a code mod's carry <paramref name="modifiers"/> (null: none) on its capacity.
    /// </summary>
    public static float Factor(GameConstants c, float inventoryWeight, bool carryingPerson, float strength, float strengthInjuryMultiplier,
        CarryModifiers? modifiers) =>
        Factor(CarriedWeight(c, inventoryWeight, carryingPerson), Capacity(c, strength, strengthInjuryMultiplier, modifiers));

    /// <summary>
    /// <see cref="Factor(GameConstants, float, bool, float, float, CarryModifiers?)"/> for a character the modifier table reaches
    /// (<paramref name="terms"/>, null: none).
    /// </summary>
    internal static float Factor(GameConstants c, float inventoryWeight, bool carryingPerson, float strength, float strengthInjuryMultiplier,
        CarryModifiers? modifiers, ModifierTerms? terms) =>
        Factor(CarriedWeight(c, inventoryWeight, carryingPerson), Modified(Capacity(c, strength, strengthInjuryMultiplier), modifiers, terms));

    /// <summary>
    /// <see cref="WindowCapacity(GameConstants, float, float, CarryModifiers?)"/> for a character the modifier table reaches
    /// (<paramref name="terms"/>, null: none).
    /// </summary>
    internal static float WindowCapacity(GameConstants c, float strength, float strengthInjuryMultiplier, CarryModifiers? modifiers,
        ModifierTerms? terms) =>
        MathF.Floor(Modified(strength * strengthInjuryMultiplier + c.EncumbranceBase, modifiers, terms));

    /// <summary>
    /// <paramref name="capacity"/> with the character's carry modifiers: the modifier table's <see cref="BodyNumber.Carry"/> terms, the
    /// <see cref="CarryModifiers"/> folded in as a scale and kilograms added, at least 0; without table terms exactly
    /// <see cref="CarryModifiers.Apply"/>.
    /// </summary>
    internal static float Modified(float capacity, CarryModifiers? modifiers, ModifierTerms? terms)
    {
        if (terms is null || !terms.Has(BodyNumber.Carry)) return modifiers is null ? capacity : modifiers.Apply(capacity);
        return MathF.Max(terms.Body(BodyNumber.Carry).Apply(capacity, modifiers?.Scale ?? 0, modifiers?.Kilograms ?? 0), 0);
    }
}