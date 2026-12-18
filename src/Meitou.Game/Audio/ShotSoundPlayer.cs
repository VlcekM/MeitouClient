using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Combat;
using Meitou.Modding;
using Meitou.Simulation;

namespace Meitou.Game.Audio;

/// <summary>
/// The sound of a crossbow, turret or mod bolt shot (docs/modding.md "Shot sounds"): the game's <c>Attack</c>, or the CROSSBOW or GUN_DATA
/// record's <c>meitou shoot sound</c> when it names one, then every mod's shot sound filter in load order (<see cref="ModShotSounds"/>).
/// With no record naming a sound and no filter, each shot plays as before through <see cref="CharacterSounds.Shot"/> and
/// <see cref="CharacterSounds.TurretShot(Vector3, int)"/>. Any other sound plays as a mod's posted one (<see cref="ModSoundPosts.Post"/>).
/// Host thread.
/// </summary>
sealed class ShotSoundPlayer
{
    #region Loading

    /// <summary>
    /// Each CROSSBOW and GUN_DATA record's own shot sound by string id, as it plays (a bank event, or a <c>.wav</c> by its full path); records
    /// without one, or whose file is missing or unreadable, are not listed.
    /// </summary>
    readonly Dictionary<string, PostedSound> _recordSounds = new(StringComparer.Ordinal);

    /// <summary>
    /// The code mods' sound objects, made on first use (<see cref="CharacterAudio"/>'s).
    /// </summary>
    readonly Func<ModSoundPosts> _posts;

    /// <summary>
    /// The sound player, for the hearing distance.
    /// </summary>
    readonly WwisePlayer _player;

    /// <summary>
    /// Whether a sound a mod chose can play (a <c>.wav</c> the host reads as a short 16-bit PCM WAV); made once.
    /// </summary>
    readonly Func<string, bool> _playable;

    /// <summary>
    /// Reads every crossbow's and turret gun's own shot sound once, at load, with the <c>.wav</c> files they and the mods' filters name
    /// (<paramref name="mods"/>), so no shot reads a declared file during play; a record's file that is not there or cannot be read is logged and
    /// left out (the weapon keeps the game's sound).
    /// </summary>
    public ShotSoundPlayer(GameInstall install, GameDatabase db, WwisePlayer player, ModShotSounds? mods, Func<ModSoundPosts> posts)
    {
        _player = player;
        _posts = posts;
        _playable = sound => !ModSoundPosts.IsLooseName(sound) || _posts().Loose(sound) is not null;
        foreach (var type in (ReadOnlySpan<FcsRecordType>)[FcsRecordType.Crossbow, FcsRecordType.GunData])
        {
            foreach (var r in db.OfType(type)) ReadRecord(install, r);
        }

        if (mods is null) return;

        foreach (string sound in mods.Preload) _posts().Loose(sound);
    }

    /// <summary>
    /// Lists <paramref name="r"/>'s own shot sound when it names one that can play: a bank event as it is, a <c>.wav</c> as the file its path names
    /// (<see cref="Data.Physics.CollisionPaths.Resolve"/>, the record paths' one resolver), read now.
    /// </summary>
    void ReadRecord(GameInstall install, GameRecord r)
    {
        if (GunData.OwnShootSound(r) is not { } sound) return;

        if (!ModSoundPosts.IsLooseName(sound))
        {
            _recordSounds[r.StringId] = new PostedSound(sound);
            return;
        }

        if (Data.Physics.CollisionPaths.Resolve(install, sound) is { } path && _playable(path))
        {
            _recordSounds[r.StringId] = new PostedSound(path);
            return;
        }

        string where = $"{r.Name} ({r.StringId}) {GunData.OwnShootSoundField}";
        Console.WriteLine($"warning   {where}: '{sound}' is no playable file; it plays the game's sound");
    }

    #endregion

    #region Playing

    /// <summary>
    /// Plays the shot <paramref name="e"/> (<see cref="SoundKind.Shot"/> or <see cref="SoundKind.TurretShot"/>) on <paramref name="subject"/>'s
    /// sound object or at its muzzle, as its record and <paramref name="mods"/> choose. The mods are asked only about a shot near enough to be heard
    /// (<see cref="CharacterSounds.EventLimit"/> from <paramref name="eye"/>); a farther one plays the game's sound as before (which drops it).
    /// </summary>
    public void Play(CharacterSounds sounds, ModShotSounds? mods, in SoundEvent e, ulong subject, Vector3 eye)
    {
        var own = e.Item is { } id ? _recordSounds.GetValueOrDefault(id) : null;
        bool asked = mods is { Any: true };
        if (own is null && !asked)
        {
            GameSound(sounds, in e, subject);
            return;
        }

        if (_player.HeardDistanceSquared(e.Position, eye) >= CharacterSounds.EventLimit)
        {
            if (own is null) GameSound(sounds, in e, subject);
            return;
        }

        var choice = asked ? mods!.Choose(Shot(in e, own), _playable) : ShotSoundChoice.Keep;
        var posted = Posted(choice, own);

        if (choice.Action == ShotSoundAction.Keep && own is null) GameSound(sounds, in e, subject);
        else if (posted is not null) _posts().Post(sounds, posted, false, e.Kind == SoundKind.TurretShot ? null : subject, e.Position, eye, 0);
    }

    /// <summary>
    /// What plays for the mods' <paramref name="choice"/>: the record's own sound for <see cref="ShotSoundAction.Keep"/>, the chosen sound for
    /// <see cref="ShotSoundAction.Play"/>, none for <see cref="ShotSoundAction.Silence"/>.
    /// </summary>
    static PostedSound? Posted(in ShotSoundChoice choice, PostedSound? own) => choice.Action switch
    {
        ShotSoundAction.Keep => own,
        ShotSoundAction.Play => new PostedSound(choice.Sound!) { Volume = choice.Volume },
        _ => null,
    };

    /// <summary>
    /// The shot as the mods are asked about it.
    /// </summary>
    static ShotSound Shot(in SoundEvent e, PostedSound? own)
    {
        bool turret = e.Kind == SoundKind.TurretShot;
        var source = !turret ? ShotSoundSource.Crossbow : e.Item is null ? ShotSoundSource.ModBolt : ShotSoundSource.Turret;
        string? weaponsSwitch = turret && own is null ? CharacterSounds.GunSwitch(e.ShootSound) : null;
        return new ShotSound(source, e.Subject, e.Item, e.Position, own?.Event ?? "Attack", weaponsSwitch);
    }

    /// <summary>
    /// The game's own shot: <c>Attack</c> on the shooter, or on the turret's muzzle with the gun's <c>Weapons</c> switch.
    /// </summary>
    static void GameSound(CharacterSounds sounds, in SoundEvent e, ulong subject)
    {
        if (e.Kind == SoundKind.TurretShot) sounds.TurretShot(e.Position, e.ShootSound);
        else sounds.Shot(subject);
    }

    #endregion
}
