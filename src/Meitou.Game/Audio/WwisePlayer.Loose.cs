using Meitou.Data.Audio;

namespace Meitou.Game.Audio;

/// <summary>
/// Loose sound files (docs/modding.md "Sounds"): a code mod's 16-bit PCM WAV played as one Wwise sound made for it, on a game object, through the
/// SFX bus when placed (so the SFX slider and the pause ducking take it, as the game's effects) or the master bus on the interface.
/// </summary>
public sealed partial class WwisePlayer
{
    /// <summary>
    /// The SFX bus (<c>Init.bnk</c>, docs/audio.md "Pause and speed").
    /// </summary>
    public const uint SfxBus = 0x59927CD0;

    /// <summary>
    /// The first media and object id of the loose sounds: above what bank hashes take in practice (Meitou's choice).
    /// </summary>
    const uint FirstLooseId = 0xFFF00000;

    /// <summary>
    /// The attenuation of a placed loose sound (Meitou's choice): full at the object, falling linearly to silence at
    /// <see cref="LooseReach"/> units (times <see cref="Reach"/>).
    /// </summary>
    const float LooseReach = 1000;

    /// <summary>
    /// The longest loose sound, in seconds.
    /// </summary>
    public const double MaxLooseSeconds = 20;

    /// <summary>
    /// The loose sounds' media ids by file (the audio thread's).
    /// </summary>
    readonly Dictionary<string, uint> _looseMedia = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The attenuation of the placed loose sounds.
    /// </summary>
    static readonly WwiseAttenuation LooseAttenuation = new(FirstLooseId, null, [0, -1, 0, -1],
        [new WwiseAttenuationCurve(2, [new WwiseCurvePoint(0, 0, 4), new WwiseCurvePoint(LooseReach, -1, 4)])], []);

    /// <summary>
    /// The attenuations of the generated sounds by their reach (the audio thread's).
    /// </summary>
    readonly Dictionary<float, WwiseAttenuation> _streamAttenuations = [];

    /// <summary>
    /// The next object id a loose sound's node takes.
    /// </summary>
    uint _nextLoose = FirstLooseId + 1;

    /// <summary>
    /// Reads a loose sound: its samples, or null when the file is not a 16-bit PCM WAV of at most <see cref="MaxLooseSeconds"/> with a frame.
    /// </summary>
    public static WwisePcm? ReadLoose(string path)
    {
        var pcm = WwisePcm.TryRead(File.ReadAllBytes(path));
        if (pcm is null || pcm.Frames == 0 || pcm.Frames > MaxLooseSeconds * pcm.SampleRate) return null;

        return pcm;
    }

    /// <summary>
    /// Plays <paramref name="sound"/> (read by <see cref="ReadLoose"/>, kept by <paramref name="key"/>, its file) once on
    /// <paramref name="gameObject"/>, <paramref name="volumeDb"/> louder or softer: placed at the object and attenuated by distance when
    /// <paramref name="placed"/>, else heard at the listener (any thread; run at the next block); tagged with <paramref name="playing"/>
    /// (<see cref="NewPlaying"/>, 0 none) for <see cref="StopPlaying"/>.
    /// </summary>
    public void PostLoose(string key, WwisePcm sound, ulong gameObject, float volumeDb, bool placed, uint playing = 0)
    {
        ObjectState(gameObject);
        _commands.Enqueue(() => PlayLoose(key, sound, gameObject, volumeDb, placed, playing));
    }

    /// <summary>
    /// The signature before <c>playing</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void PostLoose(string key, WwisePcm sound, ulong gameObject, float volumeDb, bool placed) =>
        PostLoose(key, sound, gameObject, volumeDb, placed, 0);

    /// <summary>
    /// On the audio thread: files the samples once, then plays them as a new sound node on the object.
    /// </summary>
    void PlayLoose(string key, WwisePcm sound, ulong gameObject, float volumeDb, bool placed, uint playing)
    {
        if (!_looseMedia.TryGetValue(key, out uint media))
        {
            media = _nextLoose++;
            _looseMedia[key] = media;
            _media[media] = new MediaClip(media, [], sound.Channels, sound.SampleRate, sound.Frames, sound.Samples);
            _objects.TryAdd(LooseAttenuation.Id, LooseAttenuation);
        }

        var node = new WwiseSound(_nextLoose++, new WwiseSource(0x00010001, 0, media, 0, 0, 0, 0, []), LooseNode(volumeDb, placed));
        _postingObject = gameObject;
        _postingPlay = playing;
        try
        {
            if (Create(node, null) is not { } instance) return;

            _roots.Add(instance);
            instance.Start();
        }
        finally
        {
            _postingObject = 0;
            _postingPlay = 0;
        }
    }

    /// <summary>
    /// Plays <paramref name="stream"/> (mono at <paramref name="sampleRate"/>, made as it plays) on <paramref name="gameObject"/> until it is
    /// stopped by <paramref name="playing"/> (<see cref="NewPlaying"/>, <see cref="StopPlaying"/>), <paramref name="volumeDb"/> louder or softer,
    /// placed at the object and heard to <paramref name="reach"/> units (full at the object, falling linearly to silence there, times the Sound
    /// range setting), through the SFX bus (docs/audio.md "Generated sounds"). Any thread; run at the next block.
    /// </summary>
    public void PostStream(ISampleStream stream, int sampleRate, ulong gameObject, float volumeDb, uint playing, float reach = LooseReach)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ObjectState(gameObject);
        _commands.Enqueue(() => PlayStream(stream, sampleRate, gameObject, volumeDb, playing, reach));
    }

    /// <summary>
    /// On the audio thread: a clip of its own for the stream, played on the object as a looping sound node; the clip is dropped from the media
    /// once its voice holds it.
    /// </summary>
    void PlayStream(ISampleStream stream, int sampleRate, ulong gameObject, float volumeDb, uint playing, float reach)
    {
        uint media = _nextLoose++;
        _media[media] = new MediaClip(media, [], 1, sampleRate, sampleRate, null, stream);
        var attenuation = StreamAttenuation(reach);
        var node = new WwiseSound(_nextLoose++, new WwiseSource(0x00010001, 0, media, 0, 0, 0, 0, []),
            LooseNode(volumeDb, true, loop: true, attenuation.Id));
        _postingObject = gameObject;
        _postingPlay = playing;
        try
        {
            if (Create(node, null) is not { } instance) return;

            _roots.Add(instance);
            instance.Start();
        }
        finally
        {
            _postingObject = 0;
            _postingPlay = 0;
            _media.Remove(media);
        }
    }

    /// <summary>
    /// The attenuation of a generated sound heard to <paramref name="reach"/> units, made once and filed with the objects.
    /// </summary>
    WwiseAttenuation StreamAttenuation(float reach)
    {
        if (_streamAttenuations.TryGetValue(reach, out var known)) return known;

        var made = new WwiseAttenuation(_nextLoose++, null, [0, -1, 0, -1],
            [new WwiseAttenuationCurve(2, [new WwiseCurvePoint(0, 0, 4), new WwiseCurvePoint(reach, -1, 4)])], []);
        _objects.TryAdd(made.Id, made);
        _streamAttenuations[reach] = made;
        return made;
    }

    /// <summary>
    /// A loose sound's node: its volume, the SFX bus and the loose attenuation when placed, else 2D on the master bus; with
    /// <paramref name="loop"/>, it plays until stopped; <paramref name="attenuation"/> another attenuation than the loose sounds' (0: theirs).
    /// </summary>
    static WwiseNodeBase LooseNode(float volumeDb, bool placed, bool loop = false, uint attenuation = 0)
    {
        var values = new Dictionary<byte, uint> { [WwisePropertyId.Volume] = BitConverter.SingleToUInt32Bits(volumeDb) };
        if (loop) values[WwisePropertyId.Loop] = 0;
        var properties = new WwiseProperties(values, new Dictionary<byte, (float, float)>());
        uint shape = attenuation != 0 ? attenuation : LooseAttenuation.Id;
        var positioning = new WwisePositioning(placed ? (byte)9 : (byte)1, 0, placed ? shape : 0, 0, 0, [], [], []);
        return new WwiseNodeBase(false, [], 0, 0, placed ? SfxBus : 0, 0, 0, properties, positioning, 0, [], 0, 0, 0, 0, 0, [], []);
    }
}
