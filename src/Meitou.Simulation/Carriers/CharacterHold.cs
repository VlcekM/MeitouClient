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
    /// The tick the clip started (null: it keeps its own time): the clip's time is then the seconds since this tick times its rate, so two
    /// characters given the same start play in step, whenever each began playing it.
    /// </summary>
    public long? Start { get; init; }

    /// <summary>
    /// The clip's rate, in seconds of clip per second, whatever its record's <c>play speed</c> (null: the task's own; in a bed 0.1). Below 0 counts as 0.
    /// </summary>
    public float? Rate { get; init; }

    /// <summary>
    /// Where the character is drawn while the clip plays (null: where it is): display only, its place in the world does not move.
    /// </summary>
    public ModClipPose? Drawn { get; init; }

    /// <summary>
    /// Whether the clip is set for <paramref name="tick"/>: no later than <see cref="Until"/> + 1.
    /// </summary>
    public bool IsCurrent(long tick) => Until >= tick - 1;
}

/// <summary>
/// The drawn root of a character playing a <see cref="ModClip"/>: its place and whole rotation in the world (the clip's root at the origin).
/// </summary>
/// <param name="Position">Where its root is drawn, in the world.</param>
/// <param name="Rotation">Its whole drawn rotation in the world (yaw included).</param>
public readonly record struct ModClipPose(Vector3 Position, Quaternion Rotation);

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
