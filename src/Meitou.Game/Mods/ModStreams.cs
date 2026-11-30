using System.Numerics;
using Meitou.Game.Audio;

namespace Meitou.Modding;

/// <summary>
/// A sound a code mod makes as it plays (<see cref="ModStreams.Play"/>): its handle for <see cref="ModStreams.Move"/> and
/// <see cref="ModStreams.Stop"/>.
/// </summary>
public sealed class ModStream
{
    /// <summary>
    /// Its sound object.
    /// </summary>
    internal ulong Object { get; init; }
    /// <summary>
    /// Its playback, which stops it.
    /// </summary>
    internal uint Playing { get; init; }
    /// <summary>
    /// The audio it plays on.
    /// </summary>
    internal AudioSystem? Audio { get; init; }

    /// <summary>
    /// Whether it still plays: false once stopped, and after the main menu or another world (the host stops every mod's sounds there).
    /// </summary>
    public bool Alive { get; internal set; } = true;
}

/// <summary>
/// A code mod's generated sounds (docs/modding.md "Generated sounds"; Meitou's): <see cref="ModContext.Streams"/>. A stream
/// (<see cref="ISampleStream"/>, mono) plays on a sound object of its own at a world point through the SFX bus, heard to its reach, until stopped;
/// host thread (the mod's frame).
/// </summary>
public sealed class ModStreams
{
    /// <summary>
    /// The host's streams of every mod.
    /// </summary>
    readonly ModStreamHost _host;

    /// <summary>
    /// The facade over <paramref name="host"/>.
    /// </summary>
    internal ModStreams(ModStreamHost host) => _host = host;

    /// <summary>
    /// Plays <paramref name="stream"/> (mono at <paramref name="rate"/> samples a second) at <paramref name="at"/>, <paramref name="volumeDb"/>
    /// louder or softer, heard to <paramref name="reach"/> units (full at the point, falling linearly to silence there, times the Sound range
    /// setting); null without audio.
    /// </summary>
    public ModStream? Play(ISampleStream stream, int rate, Vector3 at, float volumeDb, float reach)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return _host.Play(stream, rate, at, volumeDb, reach);
    }

    /// <summary>
    /// Moves a playing stream to <paramref name="at"/>.
    /// </summary>
    public void Move(ModStream stream, Vector3 at) => _host.Move(stream, at);

    /// <summary>
    /// Stops a stream, fading out over <paramref name="seconds"/>.
    /// </summary>
    public void Stop(ModStream stream, float seconds = 0.4f) => _host.Stop(stream, seconds);

    /// <summary>
    /// How far <paramref name="at"/> is from the ears, squared, in the Sound range setting's units (a reach of r is heard while this is under
    /// r²); infinity without audio.
    /// </summary>
    public float HeardDistanceSquared(Vector3 at) => _host.HeardDistanceSquared(at);
}

/// <summary>
/// The code mods' generated sounds on the host (<see cref="ModStreams"/>): their sound objects from <see cref="FirstObject"/> up, forgotten once
/// their fade is over; all stopped at the main menu or another audio. Host thread, updated with the game's sounds.
/// </summary>
sealed class ModStreamHost
{
    /// <summary>
    /// The first sound object of the mods' streams (doors 2^40, turrets 2^41, fed bodies 2^42, the mods' posted sounds 2^43).
    /// </summary>
    public const ulong FirstObject = 1UL << 44;

    /// <summary>
    /// The audio and the ears of the last update.
    /// </summary>
    (AudioSystem? Audio, Vector3 Ears) _at;
    /// <summary>
    /// The streams playing.
    /// </summary>
    readonly List<ModStream> _playing = [];
    /// <summary>
    /// The objects of stopped streams and the real time they are forgotten at.
    /// </summary>
    readonly List<(ulong Object, double At)> _ending = [];
    /// <summary>
    /// The next sound object.
    /// </summary>
    ulong _next = FirstObject;
    /// <summary>
    /// The real seconds the updates have run.
    /// </summary>
    double _clock;

    /// <summary>
    /// Once a frame with the game's sounds: the ears noted, and the objects of streams whose fade is over forgotten.
    /// </summary>
    internal void Update(AudioSystem audio, Vector3 ears, double realSeconds)
    {
        if (_at.Audio is not null && _at.Audio != audio) Reset();

        _at = (audio, ears);
        _clock += realSeconds;
        for (int k = _ending.Count - 1; k >= 0; k--)
        {
            if (_ending[k].At > _clock) continue;

            audio.Player.UnregisterObject(_ending[k].Object);
            _ending.RemoveAt(k);
        }
    }

    /// <summary>
    /// The main menu or another audio: every stream stops at once.
    /// </summary>
    internal void Reset()
    {
        if (_at.Audio is { } audio)
        {
            foreach (var s in _playing) audio.Player.UnregisterObject(s.Object);
            foreach (var (o, _) in _ending) audio.Player.UnregisterObject(o);
        }

        foreach (var s in _playing) s.Alive = false;
        _playing.Clear();
        _ending.Clear();
        _at = (null, default);
    }

    /// <summary>
    /// A new stream on an object of its own; null without audio.
    /// </summary>
    internal ModStream? Play(ISampleStream stream, int rate, Vector3 at, float volumeDb, float reach)
    {
        if (_at.Audio is not { } audio) return null;

        var s = new ModStream { Object = _next++, Playing = audio.Player.NewPlaying(), Audio = audio };
        audio.Player.RegisterObject(s.Object);
        audio.Player.SetPosition(s.Object, at);
        audio.Player.PostStream(stream, rate, s.Object, volumeDb, s.Playing, reach);
        _playing.Add(s);
        return s;
    }

    /// <summary>
    /// A playing stream's object moved.
    /// </summary>
    internal void Move(ModStream s, Vector3 at)
    {
        if (s.Alive && s.Audio == _at.Audio) _at.Audio!.Player.SetPosition(s.Object, at);
    }

    /// <summary>
    /// A stream faded out; its object forgotten after the fade.
    /// </summary>
    internal void Stop(ModStream s, float seconds)
    {
        if (!s.Alive || s.Audio != _at.Audio || _at.Audio is not { } audio) return;

        s.Alive = false;
        audio.Player.StopPlaying(s.Playing, seconds);
        _playing.Remove(s);
        _ending.Add((s.Object, _clock + seconds + 0.5));
    }

    /// <summary>
    /// The heard distance to the ears, squared (infinity without audio).
    /// </summary>
    internal float HeardDistanceSquared(Vector3 at) =>
        _at.Audio is { } audio ? audio.Player.HeardDistanceSquared(at, _at.Ears) : float.PositiveInfinity;
}
