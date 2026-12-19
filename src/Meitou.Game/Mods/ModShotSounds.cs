using Meitou.Game.Audio;

namespace Meitou.Modding;

/// <summary>
/// One mod's shot sound filter (<see cref="ModContext.AddShotSound"/>) with the mod's own sound name resolver (a <c>.wav</c> under its folder).
/// </summary>
/// <param name="Choose">The filter: the shot and the answer so far, giving its answer.</param>
/// <param name="Resolve">A bank event's name as it is, or the mod's <c>.wav</c> as its full path; null for a file that is not there.</param>
/// <param name="Preload">The full paths of the <c>.wav</c> files the mod declared, read at load.</param>
sealed record ModShotSoundFilter(Func<ShotSound, ShotSoundChoice, ShotSoundChoice> Choose, Func<string, string?> Resolve,
    IReadOnlyList<string> Preload);

/// <summary>
/// Every mod's shot sound filters (docs/modding.md "Shot sounds"), asked in load order on the host thread when a crossbow, a turret or a mod's bolt
/// is heard firing: each is handed the answer before it, starting from <see cref="ShotSoundChoice.Keep"/>. Display only: zero simulation or
/// <c>World.StateHash</c> impact. A filter that throws, or answers a sound that cannot play, is turned off.
/// </summary>
internal sealed class ModShotSounds
{
    /// <summary>
    /// The filters, in load order.
    /// </summary>
    readonly List<ModHookEntry<ModShotSoundFilter>> _entries = [];

    /// <summary>
    /// Each filter's sound names already resolved (a <c>.wav</c> looked up on disk once, not on every shot); at most <see cref="ResolvedCap"/>.
    /// </summary>
    readonly Dictionary<(ModShotSoundFilter Filter, string Sound), string?> _resolved = [];

    /// <summary>
    /// The most resolved names kept; past it a new name is looked up each time it plays.
    /// </summary>
    const int ResolvedCap = 512;

    /// <summary>
    /// Whether any mod added a filter.
    /// </summary>
    public bool Any => _entries.Count > 0;

    /// <summary>
    /// The <c>.wav</c> files every filter declared (full paths), for the host to read at load.
    /// </summary>
    public IEnumerable<string> Preload => _entries.SelectMany(e => e.Hook.Preload);

    /// <summary>
    /// Commits one mod's filters, after the mods before it.
    /// </summary>
    public void Add(string owner, IReadOnlyList<ModShotSoundFilter> filters)
    {
        foreach (var f in filters) _entries.Add(new(owner, f));
    }

    /// <summary>
    /// The answer after every filter: <see cref="ShotSoundAction.Keep"/>, <see cref="ShotSoundAction.Silence"/>, or the sound to play (a bank
    /// event's name, or a <c>.wav</c>'s full path, resolved by the mod that named it) with its volume. <paramref name="playable"/> says whether a
    /// resolved sound can play (a <c>.wav</c> the host can read).
    /// </summary>
    public ShotSoundChoice Choose(in ShotSound shot, Func<string, bool> playable)
    {
        var choice = ShotSoundChoice.Keep;
        string? resolved = null;
        foreach (var e in _entries)
        {
            if (e.Faulted) continue;

            try
            {
                var next = e.Hook.Choose(shot, choice);
                if (next == choice) continue;

                resolved = Resolved(e.Hook, next, choice, resolved, in shot, playable);
                choice = next;
            }
            catch (Exception ex)
            {
                e.Fault(nameof(ModContext.AddShotSound), ex);
            }
        }

        return choice.Action == ShotSoundAction.Play ? choice with { Sound = resolved } : choice;
    }

    /// <summary>
    /// The sound <paramref name="next"/> plays (null when it plays none): the one it was handed (<paramref name="handedPath"/>, resolved by the mod
    /// that named it) when it passes that on, perhaps at another volume; the shot's own <see cref="ShotSound.Sound"/>; else its own, by
    /// <paramref name="filter"/>'s mod. Throws for an answer that cannot play: no sound, a volume outside 0 to 4, a <c>.wav</c> that is not under
    /// the mod's folder or cannot be read.
    /// </summary>
    string? Resolved(ModShotSoundFilter filter, in ShotSoundChoice next, in ShotSoundChoice handed, string? handedPath, in ShotSound shot,
        Func<string, bool> playable)
    {
        if (next.Action != ShotSoundAction.Play) return null;

        ArgumentException.ThrowIfNullOrEmpty(next.Sound, nameof(ShotSoundChoice.Sound));
        if (!ModSoundPosts.IsVolume(next.Volume))
            throw new ArgumentOutOfRangeException(nameof(ShotSoundChoice.Volume), next.Volume, "a shot sound's volume is 0 to 4");

        if (handed.Action == ShotSoundAction.Play && next.Sound == handed.Sound) return handedPath;
        if (next.Sound == shot.Sound) return shot.Sound;

        string path = OwnSound(filter, next.Sound) ?? throw new FileNotFoundException("no such sound file under the mod's folder", next.Sound);
        if (!playable(path)) throw new InvalidDataException($"'{next.Sound}' is not a 16-bit PCM WAV of at most 20 s");
        return path;
    }

    /// <summary>
    /// <paramref name="sound"/> resolved by <paramref name="filter"/>'s mod, remembered.
    /// </summary>
    string? OwnSound(ModShotSoundFilter filter, string sound)
    {
        var key = (filter, sound);
        if (_resolved.TryGetValue(key, out string? path)) return path;

        path = filter.Resolve(sound);
        if (_resolved.Count < ResolvedCap) _resolved[key] = path;
        return path;
    }
}
