using System.Numerics;

namespace Meitou.Simulation.Combat;

/// <summary>
/// Meitou (docs/modding.md "Shots"): a bolt a mod fires in a character's name (<see cref="CombatSystem.ModShot"/>): the shooter and the target it
/// is meant for (slots of the character table), where it starts and the way it flies (any length), its speed in units a second, the range it
/// flies before its nose drops and its pierce damage. The numbers are final: the mod applies its own deviation, height and skill rules.
/// </summary>
public readonly record struct ModBolt(int Shooter, int Target, Vector3 From, Vector3 Direction, float Speed, float Range, float Damage)
{
    /// <summary>
    /// The mesh shown in flight and stuck where it lands (an ammunition's <c>live ammo</c>); empty: none.
    /// </summary>
    public string Mesh { get; init; } = "";

    /// <summary>
    /// A turret's shot, not a crossbow's: the shooter's Turrets level, a player shooter's Assault and a turret shot's alert.
    /// </summary>
    public bool Turret { get; init; }

    /// <summary>
    /// The game's turret shot sound played where it starts (a GUN_DATA's <c>shoot sound</c> number); null: none, the sound is the mod's.
    /// </summary>
    public int? ShootSound { get; init; }

    /// <summary>
    /// The length in units of the tracer drawn behind it in flight (the Meitou <c>tracers</c> switch); null: the game's, 0.2 s of its flight.
    /// Display only: neither hashed nor saved.
    /// </summary>
    public float? TracerLength { get; init; }
}
