namespace Meitou.Simulation.Locks;

/// <summary>
/// A character entering or leaving a bed, cage or restraint (<see cref="IHeldStateObserver"/>): the tick, the character, its
/// <see cref="HeldState"/> before and after, and the fixture id (null when none or unknown).
/// </summary>
public readonly record struct HeldStateChange(long Tick, CharacterId Character, HeldState Before, HeldState After, string? Fixture)
{
    /// <summary>
    /// How the hold changed: how a cage or restraint let the character go (<see cref="After"/> <see cref="HeldState.None"/>), or
    /// <see cref="HeldCause.LaidIn"/> for a body another laid in a bed; <see cref="HeldCause.Other"/> for anything the engine does not name.
    /// </summary>
    public HeldCause Cause { get; init; }

    /// <summary>
    /// Who did it, for <see cref="HeldCause.Released"/>, <see cref="HeldCause.Bought"/>, <see cref="HeldCause.Lifted"/> and
    /// <see cref="HeldCause.LaidIn"/>; none otherwise.
    /// </summary>
    public CharacterId By { get; init; } = CharacterId.None;
}

/// <summary>
/// How a hold changed (<see cref="HeldStateChange.Cause"/>): how a prisoner left a cage or restraint, or a body laid in a bed by another.
/// </summary>
public enum HeldCause
{
    /// <summary>
    /// Not one of the engine's named ways: getting into or out of bed by oneself, a cage entry, a mod or script changing the hold, a restored
    /// save's carry link.
    /// </summary>
    Other,

    /// <summary>
    /// Freed by someone opening the cage (Task_ReleasePrisoner: a jailer, the player's order, a liberator); <see cref="HeldStateChange.By"/> is who.
    /// </summary>
    Released,

    /// <summary>
    /// Bought free from a slaver; <see cref="HeldStateChange.By"/> is the player's character who paid.
    /// </summary>
    Bought,

    /// <summary>
    /// Lifted out of an unlocked cage by another; <see cref="HeldStateChange.By"/> is the lifter.
    /// </summary>
    Lifted,

    /// <summary>
    /// Left an unlocked cage by itself (the Get out task; an escape when the cage is another faction's).
    /// </summary>
    GotOut,

    /// <summary>
    /// Bailed out (task 133, the legitimate leave).
    /// </summary>
    Bailed,

    /// <summary>
    /// Carried to a bed and laid in it (the put-in: a player's order, an NPC's goal 106, a guard's or medic's duty); <see cref="HeldStateChange.By"/> is
    /// the carrier.
    /// </summary>
    LaidIn,
}

/// <summary>
/// A system told whenever a character enters or leaves a bed, cage or restraint (docs/modding.md "Character observers"). Called serially in slot
/// order once per tick after the slow world, or as the character leaves the world. It may read the world and update its own hashed state, and must
/// not mutate characters or other world state. One that throws is disabled for that world, and the fault enters the state hash. Engine API, not in
/// the original.
/// </summary>
public interface IHeldStateObserver : ITickSystem
{
    /// <summary>
    /// A character's held state changed.
    /// </summary>
    void HeldStateChanged(World world, in HeldStateChange change);
}
