using System.Numerics;

namespace Meitou.Simulation.Carriers;

/// <summary>
/// A mod holding a character in place (docs/modding.md "Carriers"; Meitou's, the original has none): <see cref="CharacterCold.ModHold"/>, beside
/// the game's own holds (a carrier's shoulder, a bed, a cage). The mod puts the character where it belongs every tick; meanwhile its own movement,
/// separation and facing stop, and it is drawn where it is put, leaning by <see cref="Lean"/>. What it plays is the mod's
/// (<see cref="CharacterCold.ModClip"/>).
/// </summary>
/// <param name="by">The carrier holding it.</param>
public sealed class CharacterHold(CarrierId by)
{
    /// <summary>
    /// The carrier holding the character.
    /// </summary>
    public CarrierId By { get; } = by;

    /// <summary>
    /// A seat supports the body like furniture. Keep the seated clip even during unconsciousness, without changing medical state.
    /// </summary>
    internal bool Seated { get; init; }

    /// <summary>
    /// The holder's tilt without its yaw, applied after the character's yaw where it is drawn (null: upright). The mod sets it as the holder moves.
    /// </summary>
    public Quaternion? Lean { get; set; }
}

/// <summary>
/// A clip a mod has a character play (<see cref="CharacterCold.ModClip"/>): held, whatever its task, while the tick is no later than
/// <see cref="Until"/> + 1, so a mod that sets it every tick it works stops it by no longer setting it.
/// </summary>
/// <param name="Name">The animation's name (one the character lacks: what it would play anyway).</param>
/// <param name="Until">The last tick it is set for (<see cref="long.MaxValue"/>: until the mod clears it).</param>
public readonly record struct ModClip(string Name, long Until)
{
    /// <summary>
    /// The tick the clip started (null: it keeps its own time): the clip's time is then the seconds since this tick times its rate, so characters
    /// given the same start play in step, whenever each began playing it.
    /// </summary>
    public long? Start { get; init; }

    /// <summary>
    /// The clip's flat rate, in seconds of clip per second, replacing the task's rate and the clip's own <c>play speed</c> (null: keep the task's
    /// rate; in a bed 0.1). Negative or non-finite values count as 0.
    /// </summary>
    public float? Rate { get; init; }

    /// <summary>
    /// Display-only root world position and full world rotation while this clip is actively played (null: drawn where the character stands). Does not
    /// change simulation position, <see cref="CharacterSnapshot.Position"/>, or the state hash.
    /// </summary>
    public ModClipPose? Drawn { get; init; }

    /// <summary>
    /// Whether the clip is current at <paramref name="tick"/>: no later than <see cref="Until"/> + 1.
    /// </summary>
    public bool IsCurrent(long tick) => tick == long.MinValue ? Until == long.MinValue : Until >= tick - 1;
}

/// <summary>
/// A display-only world root pose for a character playing a <see cref="ModClip"/> (with the clip's root at the origin).
/// </summary>
/// <param name="Position">Where its root is drawn, in world coordinates.</param>
/// <param name="Rotation">Its full drawn world rotation (yaw included).</param>
public readonly record struct ModClipPose(Vector3 Position, Quaternion Rotation)
{
    /// <summary>
    /// Returns this pose with a unit-length <see cref="Rotation"/>, or null when <see cref="Position"/> or <see cref="Rotation"/> is non-finite or
    /// degenerate.
    /// </summary>
    internal ModClipPose? Normalized()
    {
        if (!float.IsFinite(Position.X) || !float.IsFinite(Position.Y) || !float.IsFinite(Position.Z)) return null;
        if (!float.IsFinite(Rotation.X) || !float.IsFinite(Rotation.Y) || !float.IsFinite(Rotation.Z) || !float.IsFinite(Rotation.W))
            return null;

        float lenSq = Rotation.LengthSquared();
        if (!float.IsFinite(lenSq) || !(lenSq > 1e-12f)) return null;

        return new ModClipPose(Position, Quaternion.Normalize(Rotation));
    }
}

/// <summary>
/// A turret a mod has a character man from where it is (<see cref="CharacterCold.CarriedTurret"/>; one no building site holds, a carrier's own):
/// the gunner aims and fires it where the mod has it this tick, at efficiency 1 (it needs no power), awake with a working arm, also in a fight.
/// </summary>
/// <param name="key">The turret's key, unique in the world (its loaded shots and aim are kept by it).</param>
/// <param name="building">The BUILDING record of the turret.</param>
public sealed class CarriedTurret(string key, string building)
{
    /// <summary>
    /// The turret's key.
    /// </summary>
    public string Key { get; } = key;

    /// <summary>
    /// The BUILDING record of the turret.
    /// </summary>
    public string Building { get; } = building;

    /// <summary>
    /// Where its foot stands in the world now; the mod sets it each tick.
    /// </summary>
    public Vector3 Position { get; set; }

    /// <summary>
    /// Its facing in the world now (radians); the mod sets it each tick.
    /// </summary>
    public float Yaw { get; set; }
}
