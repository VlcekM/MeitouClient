namespace Meitou.Simulation.Bodies;

/// <summary>
/// A body part's <see cref="LimbState"/> changing (<see cref="ILimbObserver"/>): the tick, the character, the part's index in
/// <see cref="MedicalState.Parts"/>, the part's template name, and its state before and after (severed to <see cref="LimbState.Stump"/>, crushed to
/// <see cref="LimbState.Crushed"/>, or fitted/removed prosthetic <see cref="LimbState.Replaced"/>).
/// </summary>
public readonly record struct LimbChange(long Tick, CharacterId Character, int Part, string PartName, LimbState Before, LimbState After)
{
    /// <summary>
    /// The limb was just severed or crushed (entered <see cref="LimbState.Stump"/> or <see cref="LimbState.Crushed"/>).
    /// </summary>
    public bool Lost => After is LimbState.Stump or LimbState.Crushed && Before is not (LimbState.Stump or LimbState.Crushed);

    /// <summary>
    /// Why the limb was lost, when <see cref="Lost"/>: the engine's own severing says how; anything else (a mod or script setting the state, a
    /// prosthetic coming off, a loaded save) is <see cref="LimbCause.Other"/>.
    /// </summary>
    public LimbCause Cause { get; init; }

    /// <summary>
    /// For <see cref="LimbCause.Blow"/>: who landed the blow, bolt or execution that cut it off; for <see cref="LimbCause.Surgery"/>: who the mod
    /// says did it; none otherwise.
    /// </summary>
    public CharacterId By { get; init; } = CharacterId.None;
}

/// <summary>
/// How the engine cut a limb off (<see cref="LimbChange.Cause"/>).
/// </summary>
public enum LimbCause
{
    /// <summary>
    /// Not by the engine's severing: a mod or script setting the limb state or calling <c>MedicalState.Sever</c>, a prosthetic
    /// coming off, or not known.
    /// </summary>
    Other,

    /// <summary>
    /// A landed blow, bolt or execution (the dismemberment rule of a hit); <see cref="LimbChange.By"/> names the attacker.
    /// </summary>
    Blow,

    /// <summary>
    /// A wound worsening over time (the dismemberment rule of a tick, at the Frequent setting).
    /// </summary>
    Wound,

    /// <summary>
    /// Eaten by an animal while down.
    /// </summary>
    Eaten,

    /// <summary>
    /// Stretched off on a torture rack.
    /// </summary>
    Rack,

    /// <summary>
    /// Taken off on purpose by a code mod through <see cref="LimbSurgery"/>, a prosthetic too; <see cref="LimbChange.By"/> names who did it.
    /// </summary>
    Surgery,
}

/// <summary>
/// A system told whenever a character's body part changes its <see cref="LimbState"/> (docs/modding.md "Character observers"): severed, crushed,
/// or prosthetic fitted/removed. Called serially in slot order once per tick after the slow world, or as the character leaves the world. It may
/// read the world and update its own hashed state, and must not mutate characters or other world state. One that throws is disabled for that world,
/// and the fault enters the state hash. Engine API, not in the original.
/// </summary>
public interface ILimbObserver : ITickSystem
{
    /// <summary>
    /// A body part's limb state changed.
    /// </summary>
    void LimbChanged(World world, in LimbChange change);
}
