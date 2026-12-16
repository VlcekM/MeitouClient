using Meitou.Data.Gameplay.Bodies;

namespace Meitou.Data.Gameplay;

/// <summary>
/// Meitou: the gear, race and starting stats a custom start (<see cref="CustomStart"/>) puts on a character, in place of what the character
/// generator rolled for the same slot; a slot left unset keeps the rolled item.
/// </summary>
public sealed record StartKit
{
    /// <summary>
    /// The highest <see cref="Grade"/>.
    /// </summary>
    public const int MaxGrade = 5;

    /// <summary>
    /// The armour grade of the kit, 0 (Prototype) to 5 (Masterwork), as a CHARACTER's <c>armour grade</c>: the clothing's and crossbow's quality is
    /// its <see cref="Characters.CharacterGenerator.QualityOfGrade"/>, the weapons' the <c>PLAYER_WEAPONS</c> model of that quality.
    /// </summary>
    public int Grade { get; init; } = 2;

    /// <summary>
    /// The playable RACE record id for this character; null keeps the rolled race.
    /// </summary>
    public string? Race { get; init; }

    /// <summary>
    /// The ANIMAL_CHARACTER record the character is made of in place of the start's CHARACTER (its race, stats and natural weapon are the animal's);
    /// null makes a person. An animal wears only <see cref="Backpack"/>: <see cref="Race"/>, the weapons, crossbow and clothing are not read.
    /// </summary>
    public string? Animal { get; init; }

    /// <summary>
    /// The age <see cref="Animal"/> is made at (its stats multiplier and size, docs/game/animals.md "Ageing"; one of
    /// <see cref="Bodies.AnimalData.NamedAges"/>), from which it grows as any animal does; null makes it an adult (age 1). Not read for a person.
    /// </summary>
    public float? AnimalAge { get; init; }

    /// <summary>
    /// The starting level applied to all record stats (1 to 100); null keeps the rolled stats.
    /// </summary>
    public int? StatLevel { get; init; }

    /// <summary>
    /// Individual starting levels that take precedence over the shared level.
    /// </summary>
    public IReadOnlyDictionary<StatsEnumerated, int>? StatLevels { get; init; }

    /// <summary>
    /// Whether spawning must apply any starting levels.
    /// </summary>
    public bool HasStats => StatLevel.HasValue || StatLevels is { Count: > 0 };

    /// <summary>
    /// The primary WEAPON record worn in place of the rolled weapons; null keeps the rolled ones.
    /// </summary>
    public string? Weapon { get; init; }

    /// <summary>
    /// The hip-sized secondary WEAPON record worn at the hip; null for none.
    /// </summary>
    public string? Sidearm { get; init; }

    /// <summary>
    /// The CROSSBOW record worn on the back (with bolts); null keeps the rolled one.
    /// </summary>
    public string? Crossbow { get; init; }

    /// <summary>
    /// The ARMOUR records worn, each in place of the rolled item of its slot.
    /// </summary>
    public IReadOnlyList<string> Clothing { get; init; } = [];

    /// <summary>
    /// The CONTAINER record worn as the backpack in place of the rolled one; null keeps the rolled one.
    /// </summary>
    public string? Backpack { get; init; }

    /// <summary>
    /// The supplies put into the character's inventory after spawning, on top of what it was rolled with; what finds no room drops at its feet.
    /// </summary>
    public IReadOnlyList<StartSupply> Supplies { get; init; } = [];

    /// <summary>
    /// The limbs made otherwise than rolled, by limb slot (0 left arm, 1 right arm, 2 left leg, 3 right leg): the prosthetic LIMB_REPLACEMENT record
    /// fitted there, or null for a missing limb (a stump); a slot left out keeps the rolled limb. An animal's limbs are not read.
    /// </summary>
    public IReadOnlyDictionary<int, string?>? Limbs { get; init; }

    /// <summary>
    /// Whether the kit changes nothing.
    /// </summary>
    public bool IsEmpty => Race is null
        && Animal is null
        && !HasStats
        && Weapon is null
        && Sidearm is null
        && Crossbow is null
        && Clothing.Count == 0
        && Backpack is null
        && Supplies.Count == 0
        && Limbs is not { Count: > 0 };
}
