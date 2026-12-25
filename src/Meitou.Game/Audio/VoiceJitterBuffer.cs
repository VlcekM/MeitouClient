namespace Meitou.Game.Audio;

/// <summary>
/// What <see cref="VoiceJitterBuffer.Pull"/> gave for the next 20 ms of a speaker.
/// </summary>
enum VoicePull
{
    /// <summary>
    /// Nothing to play: silent, or still filling.
    /// </summary>
    Idle,

    /// <summary>
    /// The next frame.
    /// </summary>
    Frame,

    /// <summary>
    /// The next frame was lost and a later one is here: conceal it.
    /// </summary>
    Lost,

    /// <summary>
    /// The next frame is late: conceal the wait; the frame is still played when it comes.
    /// </summary>
    Late,

    /// <summary>
    /// The speaker stopped talking.
    /// </summary>
    Ended,
}

/// <summary>
/// One speaker's voice frames between the network and the audio thread (docs/replication.md "Proximity voice chat"): puts them in order and holds as
/// many back as their arrival needs. A frame that is late is waited for, which makes the delay one frame longer; frames that stay spare make it
/// shorter again, by playing slightly faster (<see cref="Rate"/>). Thread-safe.
/// </summary>
sealed class VoiceJitterBuffer
{
    #region Constants and state

    /// <summary>
    /// Power-of-two ring size (64 frames = 1.28 s).
    /// </summary>
    const int RingSize = 64, RingMask = RingSize - 1;

    /// <summary>
    /// The bounds, in 20 ms frames, of how many are gathered before a speaker is played.
    /// </summary>
    const int MinPrefill = 3, MaxPrefill = 12;

    /// <summary>
    /// Frames beyond the prefill after which the oldest are skipped, so a long stall does not leave the speaker seconds behind.
    /// </summary>
    const int MaxExcess = 12;

    /// <summary>
    /// Late frames waited for before the speaker falls silent and gathers frames anew.
    /// </summary>
    const int MaxLateFrames = 3;

    /// <summary>
    /// Lost frames in a row that are concealed; a longer gap is skipped.
    /// </summary>
    const int MaxLostFrames = 3;

    /// <summary>
    /// A frame this far behind the next one belongs to a sender that started over, not to a late packet.
    /// </summary>
    const int RestartDistance = 16;

    /// <summary>
    /// Frames played between two looks at the spare ones (1 s).
    /// </summary>
    const int SlackWindow = 50;

    /// <summary>
    /// Frames left over at the leanest moment of a window from which the delay is longer than needed.
    /// </summary>
    const int SpareFrames = 2;

    /// <summary>
    /// The playing speed while the delay is shortened.
    /// </summary>
    const double CatchUpRate = 1.03;

    /// <summary>
    /// Guards everything below between the network's thread and the audio thread.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The payloads by sequence number modulo <see cref="RingSize"/> (null: not here; empty: end of speech).
    /// </summary>
    readonly byte[]?[] _ring = new byte[]?[RingSize];

    /// <summary>
    /// The next sequence number to play and the highest received.
    /// </summary>
    ushort _next, _highest;

    /// <summary>
    /// Whether <see cref="_next"/> and <see cref="_highest"/> are known.
    /// </summary>
    bool _started;

    /// <summary>
    /// Whether the speaker is played (its frames were gathered).
    /// </summary>
    bool _playing;

    /// <summary>
    /// Frames to gather before playing, as learned from this speaker's arrivals.
    /// </summary>
    int _prefill = MinPrefill;

    /// <summary>
    /// Pulls made while gathering frames, one an output block (about a frame): what is there is played once the prefill's time has
    /// passed, however few came.
    /// </summary>
    int _gathering;

    /// <summary>
    /// Late frames waited for in a row.
    /// </summary>
    int _late;

    /// <summary>
    /// Frames played in this window and the fewest left over after one.
    /// </summary>
    int _windowFrames, _windowSpare = int.MaxValue;

    /// <summary>
    /// The playing speed.
    /// </summary>
    double _rate = 1;

    /// <summary>
    /// How fast to play now: a little above 1 while the delay is shortened. Audio thread.
    /// </summary>
    public double Rate => _rate;

    /// <summary>
    /// The sequence numbers from the next to the highest one (caller holds <see cref="_gate"/>).
    /// </summary>
    int Span => unchecked((short)(_highest - _next)) + 1;

    /// <summary>
    /// Whether the last frame received ends the speech (caller holds <see cref="_gate"/>).
    /// </summary>
    bool EndReceived => _ring[_highest & RingMask] is { Length: 0 };

    #endregion

    #region Receiving

    /// <summary>
    /// Takes a frame off the network: an empty <paramref name="payload"/> ends the speech.
    /// </summary>
    public void Push(ushort sequence, byte[] payload)
    {
        lock (_gate)
        {
            int ahead = unchecked((short)(sequence - _next));
            bool restarted = _started && (ahead >= RingSize || ahead < -RestartDistance);
            if (!_started || restarted) StartAt(sequence);
            else if (ahead < 0) return;

            if (unchecked((short)(sequence - _highest)) > 0) _highest = sequence;
            _ring[sequence & RingMask] = payload;
        }
    }

    /// <summary>
    /// Forgets what is held and gathers frames from <paramref name="sequence"/> on.
    /// </summary>
    void StartAt(ushort sequence)
    {
        Array.Clear(_ring);
        _next = sequence;
        _highest = sequence;
        _started = true;
        StopPlaying();
    }

    /// <summary>
    /// Back to gathering frames.
    /// </summary>
    void StopPlaying()
    {
        _playing = false;
        _gathering = 0;
        _late = 0;
        _rate = 1;
        _windowFrames = 0;
        _windowSpare = int.MaxValue;
    }

    #endregion

    #region Playing

    /// <summary>
    /// The speaker's next 20 ms; <paramref name="payload"/> is the frame, null when it is not here.
    /// </summary>
    public VoicePull Pull(out byte[]? payload)
    {
        payload = null;
        lock (_gate)
        {
            if (!_started || Span <= 0 && !_playing) return VoicePull.Idle;
            if (!_playing && !Gathered()) return VoicePull.Idle;

            if (Span > _prefill + MaxExcess) SkipTo(unchecked((ushort)(_highest - _prefill + 1)));
            if (Span <= 0) return Wait();

            _late = 0;
            payload = Take();
            if (payload is null) return Lose();
            if (payload.Length == 0) return End();

            TrackSpare();
            return VoicePull.Frame;
        }
    }

    /// <summary>
    /// Whether enough frames were gathered to play: the prefill, the whole utterance, or what came in the prefill's time.
    /// </summary>
    bool Gathered()
    {
        SkipTo(FirstHeld());
        if (Span < _prefill && !EndReceived && ++_gathering <= _prefill) return false;

        _playing = true;
        return true;
    }

    /// <summary>
    /// The first sequence number from the next one on whose frame is here (the highest always is).
    /// </summary>
    ushort FirstHeld()
    {
        ushort sequence = _next;
        while (sequence != _highest && _ring[sequence & RingMask] is null) sequence++;

        return sequence;
    }

    /// <summary>
    /// Drops the frames before <paramref name="sequence"/>.
    /// </summary>
    void SkipTo(ushort sequence)
    {
        while (_next != sequence) Take();
    }

    /// <summary>
    /// Takes the next frame out of the ring (null: it is not here) and moves on.
    /// </summary>
    byte[]? Take()
    {
        int index = _next++ & RingMask;
        var payload = _ring[index];
        _ring[index] = null;
        return payload;
    }

    /// <summary>
    /// No frame is here: the delay grows by the one waited for, and after <see cref="MaxLateFrames"/> the speaker falls silent.
    /// </summary>
    VoicePull Wait()
    {
        _prefill = Math.Min(_prefill + 1, MaxPrefill);
        _windowFrames = 0;
        _windowSpare = int.MaxValue;
        _rate = 1;
        if (++_late <= MaxLateFrames) return VoicePull.Late;

        StopPlaying();
        return VoicePull.Idle;
    }

    /// <summary>
    /// The frame just passed was lost while later ones are here; the rest of a gap longer than <see cref="MaxLostFrames"/> is skipped.
    /// </summary>
    VoicePull Lose()
    {
        ushort held = FirstHeld();
        if (unchecked((short)(held - _next)) >= MaxLostFrames) SkipTo(held);

        return VoicePull.Lost;
    }

    /// <summary>
    /// The speech ended; frames of the next one may be here already.
    /// </summary>
    VoicePull End()
    {
        StopPlaying();
        if (Span <= 0) _started = false;
        return VoicePull.Ended;
    }

    /// <summary>
    /// Once a window, shortens the delay when frames were left over all through it (not while the last frames of a speech run out).
    /// </summary>
    void TrackSpare()
    {
        if (EndReceived) return;

        _windowSpare = Math.Min(_windowSpare, Span);
        if (++_windowFrames < SlackWindow) return;

        bool spare = _windowSpare >= SpareFrames;
        _rate = spare ? CatchUpRate : 1;
        if (spare) _prefill = Math.Max(_prefill - 1, MinPrefill);
        _windowFrames = 0;
        _windowSpare = int.MaxValue;
    }

    #endregion
}
