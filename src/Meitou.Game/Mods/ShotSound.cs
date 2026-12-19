using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Modding;

/// <summary>
/// What fired a shot (<see cref="ShotSound.Source"/>).
/// </summary>
public enum ShotSoundSource
{
    /// <summary>
    /// A character's crossbow (any CROSSBOW record: bows, guns, harpoon guns carried in the hands).
    /// </summary>
    Crossbow,
    /// <summary>
    /// A turret's gun (a GUN_DATA record).
    /// </summary>
    Turret,
    /// <summary>
    /// A code mod's bolt fired with one of the game's turret shot sounds (<see cref="Simulation.Combat.ModBolt.ShootSound"/>).
    /// </summary>
    ModBolt,
}

/// <summary>
/// A ranged shot about to be heard (docs/modding.md "Shot sounds"), as a code mod's shot sound hook is asked about it
/// (<see cref="ModContext.AddShotSound"/>).
/// </summary>
/// <param name="Source">What fired it.</param>
/// <param name="Shooter">The character who fired it (a turret's gunner).</param>
/// <param name="Weapon">The CROSSBOW or GUN_DATA record's string id; null for a mod's bolt.</param>
/// <param name="At">Where it sounds: the shooter's place, or the turret's muzzle.</param>
/// <param name="Sound">What the game plays: the record's <c>meitou shoot sound</c> when it names one (a bank event, or a <c>.wav</c> file's full
/// path), else <c>Attack</c>.</param>
/// <param name="WeaponsSwitch">The <c>Weapons</c> switch the game sets for <see cref="Sound"/>: a turret's gun sound (<c>Crossbow_Turret</c>...);
/// null when the game sets none (a crossbow's <c>Attack</c> plays with the character's own switch, a record's own sound with none).</param>
public readonly record struct ShotSound(ShotSoundSource Source, CharacterId Shooter, string? Weapon, Vector3 At, string Sound, string? WeaponsSwitch);

/// <summary>
/// What a code mod's shot sound hook does with a shot (<see cref="ShotSoundChoice.Action"/>).
/// </summary>
public enum ShotSoundAction
{
    /// <summary>
    /// The game's sound plays (<see cref="ShotSound.Sound"/>).
    /// </summary>
    Keep,
    /// <summary>
    /// Nothing plays (the mod plays its own, for instance layered or varied).
    /// </summary>
    Silence,
    /// <summary>
    /// <see cref="ShotSoundChoice.Sound"/> plays instead.
    /// </summary>
    Play,
}

/// <summary>
/// A code mod's answer about a shot's sound (docs/modding.md "Shot sounds"), handed on to the next mod in load order.
/// <see cref="Play(string, float)"/> names a bank event or a 16-bit PCM <c>.wav</c> under the folder of the mod that chose it (a relative path),
/// as <see cref="ModContext.PostSound(string, EffectAnchor, float)"/> takes them. A later mod answering <c>Play</c> with the sound it was handed
/// (another volume, say) plays the file of the mod that named it; with <see cref="ShotSound.Sound"/>, the record's own.
/// </summary>
/// <param name="Action">Keep the game's sound, silence it, or play <paramref name="Sound"/>.</param>
/// <param name="Sound">The sound <see cref="ShotSoundAction.Play"/> plays.</param>
/// <param name="Volume">A <c>.wav</c>'s volume, 0 to 4 (a bank event keeps its own level).</param>
public readonly record struct ShotSoundChoice(ShotSoundAction Action, string? Sound = null, float Volume = 1)
{
    /// <summary>
    /// The game's sound plays (the answer the first mod is handed). A filter with nothing to say about a shot returns the answer it was handed,
    /// not this: this undoes the mods' before it.
    /// </summary>
    public static ShotSoundChoice Keep => new(ShotSoundAction.Keep);

    /// <summary>
    /// Nothing plays.
    /// </summary>
    public static ShotSoundChoice Silence => new(ShotSoundAction.Silence);

    /// <summary>
    /// <paramref name="sound"/> (a bank event, or a <c>.wav</c> under the mod's folder) plays instead, a <c>.wav</c> at <paramref name="volume"/>.
    /// </summary>
    public static ShotSoundChoice Play(string sound, float volume = 1) => new(ShotSoundAction.Play, sound, volume);
}
