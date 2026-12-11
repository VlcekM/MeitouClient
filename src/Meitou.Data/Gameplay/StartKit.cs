namespace Meitou.Data.Gameplay;

/// <summary>
/// Meitou: the gear a custom start (<see cref="CustomStart"/>) puts on every one of its characters, in place of what the character generator rolled
/// for the same slot; a slot left unset keeps the rolled item.
/// </summary>
public sealed record StartKit
{
    /// <summary>
    /// The armour grade of the kit, 0 (Prototype) to 5 (Masterwork), as a CHARACTER's <c>armour grade</c>: the clothing's quality is its
    /// <see cref="Characters.CharacterGenerator.QualityOfGrade"/>, the weapon's the <c>PLAYER_WEAPONS</c> model of that quality.
    /// </summary>
    public int Grade { get; init; } = 2;

    /// <summary>
    /// The WEAPON record worn in place of the rolled weapons; null: the rolled ones.
    /// </summary>
    public string? Weapon { get; init; }

    /// <summary>
    /// The ARMOUR records worn, each in place of the rolled item of its slot.
    /// </summary>
    public IReadOnlyList<string> Clothing { get; init; } = [];

    /// <summary>
    /// The CONTAINER record worn as the backpack in place of the rolled one; null: the rolled one.
    /// </summary>
    public string? Backpack { get; init; }

    /// <summary>
    /// The highest <see cref="Grade"/>.
    /// </summary>
    public const int MaxGrade = 5;

    /// <summary>
    /// Whether the kit changes nothing.
    /// </summary>
    public bool IsEmpty => Weapon is null && Clothing.Count == 0 && Backpack is null;
}
