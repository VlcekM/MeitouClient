using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;

namespace Meitou.Simulation.Bodies;

/// <summary>
/// A race as the modifier table changes it for one character (<see cref="ModifierTable"/>): a copy of the race with its numbers modified, read
/// by every place that reads the character's race.
/// </summary>
static class RaceModifiers
{
    /// <summary>
    /// The most extra attack slots a modifier may give or take, so the sum with the base slots cannot overflow.
    /// </summary>
    const float MaxSlots = 1_000;

    /// <summary>
    /// <paramref name="race"/> with the body numbers and traits <paramref name="terms"/> modify changed. Blood capacity scales minimum and maximum
    /// blood together and run speed both ends of the running speed range, each end through the same terms; attack slots are rounded down.
    /// </summary>
    public static RaceData Modified(RaceData race, ModifierTerms terms) => terms.AnyTrait ? Traits(Numbers(race, terms), terms) : Numbers(race, terms);

    /// <summary>
    /// <paramref name="race"/> with the body numbers <paramref name="terms"/> modify changed.
    /// </summary>
    static RaceData Numbers(RaceData race, ModifierTerms terms) => !terms.AnyBody ? race with { } : race with
    {
        HealRate = Number(terms, BodyNumber.HealRate, race.HealRate),
        BleedRate = Number(terms, BodyNumber.BleedRate, race.BleedRate),
        HungerRate = Number(terms, BodyNumber.HungerRate, race.HungerRate),
        MinBlood = Number(terms, BodyNumber.BloodCapacity, race.MinBlood),
        MaxBlood = Number(terms, BodyNumber.BloodCapacity, race.MaxBlood),
        SpeedMinSkill = Number(terms, BodyNumber.RunSpeed, race.SpeedMinSkill),
        SpeedMaxSkill = Number(terms, BodyNumber.RunSpeed, race.SpeedMaxSkill),
        WalkSpeed = Number(terms, BodyNumber.WalkSpeed, race.WalkSpeed),
        SwimSpeedMult = Number(terms, BodyNumber.SwimSpeed, race.SwimSpeedMult),
        VisionRangeMult = Number(terms, BodyNumber.VisionRange, race.VisionRangeMult),
        CombatMoveSpeedMult = Number(terms, BodyNumber.CombatMoveSpeed, race.CombatMoveSpeedMult),
        ExtraAttackSlots = (int)MathF.Floor(Math.Clamp(Number(terms, BodyNumber.AttackSlots, race.ExtraAttackSlots), -MaxSlots, MaxSlots)),
        BuyValue = Number(terms, BodyNumber.SlavePrice, race.BuyValue),
    };

    /// <summary>
    /// <paramref name="race"/> (a copy already) with the traits <paramref name="terms"/> set changed.
    /// </summary>
    static RaceData Traits(RaceData race, ModifierTerms terms) => race with
    {
        IsRobot = terms.Switch(RaceSwitch.IsRobot) ?? race.IsRobot,
        Swims = terms.Switch(RaceSwitch.Swims) ?? race.Swims,
        Carriable = terms.Switch(RaceSwitch.Carriable) ?? race.Carriable,
        CanEnterBuildings = terms.Switch(RaceSwitch.CanEnterBuildings) ?? race.CanEnterBuildings,
        SelfHealing = terms.Switch(RaceSwitch.SelfHealing) ?? race.SelfHealing,
        NoHats = terms.Switch(RaceSwitch.NoHats) ?? race.NoHats,
        NoShirts = terms.Switch(RaceSwitch.NoShirts) ?? race.NoShirts,
        NoShoes = terms.Switch(RaceSwitch.NoShoes) ?? race.NoShoes,
        WeatherImmunity = terms.Immunities.Count == 0 ? race.WeatherImmunity : Immunities(race.WeatherImmunity, terms.Immunities),
        SpecialFood = terms.Foods.Count == 0 ? race.SpecialFood : Foods(race.SpecialFood, terms.Foods),
    };

    /// <summary>
    /// The race's weather immunities with the modifiers' on and off applied, the race's own order kept and new ones after it in weather kind order.
    /// </summary>
    static IReadOnlyList<WeatherAffecting> Immunities(IReadOnlyList<WeatherAffecting> own, IReadOnlyDictionary<WeatherAffecting, bool> set)
    {
        var list = new List<WeatherAffecting>(own.Count + set.Count);
        foreach (var kind in own)
            if (set.GetValueOrDefault(kind, true) && !list.Contains(kind)) list.Add(kind);
        foreach (var (kind, immune) in set)
            if (immune && !list.Contains(kind)) list.Add(kind);
        return list;
    }

    /// <summary>
    /// The race's special foods with the modifiers' on and off applied.
    /// </summary>
    static IReadOnlySet<string> Foods(IReadOnlySet<string> own, IReadOnlyDictionary<string, bool> set)
    {
        var foods = new HashSet<string>(own, StringComparer.Ordinal);
        foreach (var (item, eats) in set)
            if (eats) foods.Add(item);
            else foods.Remove(item);
        return foods;
    }

    /// <summary>
    /// <paramref name="value"/> through <paramref name="number"/>'s terms, unchanged when none reach it.
    /// </summary>
    static float Number(ModifierTerms terms, BodyNumber number, float value) => terms.Has(number) ? terms.Body(number).Apply(value) : value;
}
