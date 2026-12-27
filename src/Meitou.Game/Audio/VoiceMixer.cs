using System.Diagnostics;
using System.Numerics;
using Concentus;
using Meitou.Simulation;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Audio;

/// <summary>
/// A currently active remote speaker reported by <see cref="VoiceMixer"/> for HUD and overhead speaking indicators.
/// </summary>
/// <param name="Seat">The speaking player's seat number.</param>
/// <param name="Speaker">The speaking character's id.</param>
/// <param name="SenderTag">The per-run HMAC tag of the sender.</param>
/// <param name="Position">The speaker's last known world position.</param>
/// <param name="Level">Smoothed voice loudness (0..1).</param>
public readonly record struct ActiveVoiceSpeaker(int Seat, CharacterId Speaker, string SenderTag, Vector3 Position, float Level);

/// <summary>
/// Software mixer for multiplayer proximity voice chat (docs/replication.md "Proximity voice chat"): decodes incoming Opus frames per remote seat
/// through a jitter buffer with packet-loss concealment, resamples 24 kHz mono to the output sample rate, and mixes 3D-spatialised stereo directly
/// into <see cref="AudioOutput"/> after <see cref="WwisePlayer.Mix"/> (so voice is unaffected by Wwise pause ducking or voice caps, while still
/// passing through the master peak limiter).
/// </summary>
public sealed class VoiceMixer : IDisposable
{
    #region Constants and state

    /// <summary>
    /// Voice capture and Opus codec sample rate in Hz (super-wideband VOIP).
    /// </summary>
    public const int VoiceSampleRate = 24000;

    /// <summary>
    /// Samples per 20 ms mono Opus frame at <see cref="VoiceSampleRate"/>.
    /// </summary>
    public const int FrameSamples = 480;

    /// <summary>
    /// Vertical offset from character feet to head for 3D voice positioning (matches <c>GameSound.EarHeight</c>).
    /// </summary>
    const float HeadHeight = 160f;

    /// <summary>
    /// Seconds without a packet after which a speaker is no longer shown as active.
    /// </summary>
    const double ActiveTimeoutSeconds = 0.35;

    /// <summary>
    /// Seconds of inactivity after which an idle speaker's decoder state is discarded.
    /// </summary>
    const double EvictTimeoutSeconds = 15.0;

    /// <summary>
    /// Guards <see cref="_streams"/> membership changes (brief lock; audio mixing snapshots references without holding it during Opus decode).
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// Active remote speaker streams keyed by seat id.
    /// </summary>
    readonly Dictionary<int, RemoteVoiceStream> _streams = [];

    /// <summary>
    /// Reusable array of streams snapshotted for the audio thread's <see cref="Mix"/> call.
    /// </summary>
    RemoteVoiceStream[] _mixScratch = [];

    /// <summary>
    /// Output sample rate in Hz (<see cref="AudioSystem.SampleRate"/>).
    /// </summary>
    readonly int _outputRate;

    /// <summary>
    /// Whether this mixer has been disposed.
    /// </summary>
    bool _disposed;

    /// <summary>
    /// Creates a proximity voice mixer targeting <paramref name="outputSampleRate"/> Hz.
    /// </summary>
    public VoiceMixer(int outputSampleRate) => _outputRate = outputSampleRate;

    #endregion

    #region Public API

    /// <summary>
    /// Enqueues a relayed proximity voice packet (called on the replica receive thread).
    /// </summary>
    public void Push(VoicePacket packet)
    {
        if (_disposed) return;

        RemoteVoiceStream stream;
        lock (_gate)
        {
            if (!_streams.TryGetValue(packet.Seat, out stream!))
            {
                stream = new RemoteVoiceStream(packet.Seat, packet.SenderTag, packet.Speaker, packet.Position);
                _streams[packet.Seat] = stream;
            }
        }

        stream.Push(packet);
    }

    /// <summary>
    /// Updates 3D attenuation, stereo panning and mute state for every speaker stream and returns currently speaking remote players in
    /// <paramref name="active"/>. Called once per frame on the game thread.
    /// </summary>
    public void Update(in Listener listener, Vector3 attenuationOrigin, float zoomGain, float voiceRadius, float volume, bool enabled,
        Func<CharacterId, Vector3?> resolveCharacter, Func<int, string, bool> isMuted, List<ActiveVoiceSpeaker> active) =>
        Update(in listener, attenuationOrigin, zoomGain, voiceRadius, volume, enabled, resolveCharacter, isMuted, active, 0f, null, null);

    /// <summary>
    /// Updates 3D attenuation, stereo panning, indoor/outdoor wall muffling and mute state for every speaker stream and returns currently speaking
    /// remote players in <paramref name="active"/>. Called once per frame on the game thread.
    /// </summary>
    public void Update(in Listener listener, Vector3 attenuationOrigin, float zoomGain, float voiceRadius, float volume, bool enabled,
        Func<CharacterId, Vector3?> resolveCharacter, Func<int, string, bool> isMuted, List<ActiveVoiceSpeaker> active,
        float interiorMuffle, string? listenerInterior, Func<Vector3, string?>? resolveInterior)
    {
        active.Clear();
        long now = Stopwatch.GetTimestamp();
        float muffleStrength = Math.Clamp(interiorMuffle, 0f, 1f);
        List<int>? stale = null;

        lock (_gate)
        {
            foreach (var (seat, stream) in _streams)
            {
                double silentSeconds = Stopwatch.GetElapsedTime(stream.LastPacketAt, now).TotalSeconds;
                if (silentSeconds > EvictTimeoutSeconds)
                {
                    (stale ??= []).Add(seat);
                    continue;
                }

                bool muted = !enabled || volume <= 0f || voiceRadius <= 0f || isMuted(seat, stream.SenderTag);
                var pos = resolveCharacter(stream.Speaker) ?? stream.PacketPosition;
                float muffle = !muted && muffleStrength > 0.001f && resolveInterior is not null
                    && !string.Equals(listenerInterior, resolveInterior(pos), StringComparison.Ordinal)
                    ? muffleStrength
                    : 0f;
                stream.UpdateSpatial(pos, in listener, attenuationOrigin, zoomGain, voiceRadius, volume, muted, muffle, _outputRate);

                if (!muted && stream.IsSpeaking(now, ActiveTimeoutSeconds))
                    active.Add(new ActiveVoiceSpeaker(seat, stream.Speaker, stream.SenderTag, pos, stream.Level));
            }

            if (stale is not null)
            {
                foreach (int seat in stale) _streams.Remove(seat);
            }
        }
    }

    /// <summary>
    /// Clears all remote speaker streams (called when disconnecting or leaving a server).
    /// </summary>
    public void Clear()
    {
        lock (_gate) _streams.Clear();
    }

    /// <summary>
    /// Mixes all active remote speaker streams into interleaved stereo <paramref name="mix"/> (<paramref name="frames"/> stereo frames). Called on
    /// the audio output thread immediately after <see cref="WwisePlayer.Mix"/>.
    /// </summary>
    public void Mix(float[] mix, int frames)
    {
        if (_disposed) return;

        int count;
        lock (_gate)
        {
            count = _streams.Count;
            if (count == 0) return;
            if (_mixScratch.Length < count) _mixScratch = new RemoteVoiceStream[Math.Max(count, 8)];

            int i = 0;
            foreach (var stream in _streams.Values) _mixScratch[i++] = stream;
        }

        for (int i = 0; i < count; i++)
        {
            _mixScratch[i].Mix(mix, frames, _outputRate);
            _mixScratch[i] = null!;
        }
    }

    /// <summary>
    /// Releases all stream state.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        Clear();
    }

    #endregion

    #region Per-speaker stream

    /// <summary>
    /// Jitter buffer, Opus decoder, linear resampler and smooth 3D stereo panner for one remote seat.
    /// </summary>
    sealed class RemoteVoiceStream
    {
        /// <summary>
        /// Loudness lost over each concealed frame in a row.
        /// </summary>
        const float ConcealFade = 0.25f;

        /// <summary>
        /// Low-pass cutoff endpoints (Hz) for indoor/outdoor wall muffling: subtle rolloff near 0, heavy muffling at 1.
        /// </summary>
        const float MuffleCutoffHighHz = 4500f, MuffleCutoffLowHz = 400f;

        /// <summary>
        /// Maximum volume reduction fraction applied at full wall muffling (1.0).
        /// </summary>
        const float MuffleMaxAttenuation = 0.35f;

        /// <summary>
        /// Orders the frames and holds back as many as their arrival needs.
        /// </summary>
        readonly VoiceJitterBuffer _jitter = new();

        /// <summary>
        /// Opus mono 24 kHz decoder for this speaker.
        /// </summary>
        readonly IOpusDecoder _decoder = OpusCodecFactory.CreateDecoder(VoiceSampleRate, 1);

        /// <summary>
        /// Current decoded 20 ms mono PCM frame (24 kHz).
        /// </summary>
        readonly float[] _pcm = new float[FrameSamples];

        /// <summary>
        /// Last sample of the previous decoded frame, for linear interpolation across frame boundaries.
        /// </summary>
        float _prevSample;

        /// <summary>
        /// Current fractional sample cursor within <see cref="_pcm"/>; <see cref="FrameSamples"/> when exhausted.
        /// </summary>
        double _cursor = FrameSamples;

        /// <summary>
        /// Loudness at the end of the last concealed frame (1 after a real one).
        /// </summary>
        float _concealGain = 1f;

        /// <summary>
        /// Current smoothed stereo gains applied on the audio thread.
        /// </summary>
        float _gainLeft, _gainRight;

        /// <summary>
        /// Target stereo gains written on the game thread and read on the audio thread.
        /// </summary>
        float _targetLeft, _targetRight;

        /// <summary>
        /// One-pole low-pass filter state for indoor/outdoor wall muffling.
        /// </summary>
        float _lowPassState;

        /// <summary>
        /// Current smoothed low-pass coefficient on the audio thread (1: unmuffled).
        /// </summary>
        float _lowPass = 1f;

        /// <summary>
        /// Target low-pass coefficient written on the game thread and read on the audio thread (1: unmuffled).
        /// </summary>
        float _targetLowPass = 1f;

        /// <summary>
        /// Whether the speaker ended speech cleanly (cleared on next non-empty packet).
        /// </summary>
        bool _ended;

        /// <summary>
        /// Stopwatch timestamp of the last non-empty voice packet received.
        /// </summary>
        long _lastPacketAt;

        /// <summary>
        /// Smoothed output loudness (0..1) for UI speaking indicators.
        /// </summary>
        float _level;

        /// <summary>
        /// Latest speaker character id from relayed packets.
        /// </summary>
        CharacterId _speaker;

        /// <summary>
        /// Latest speaker world position from relayed packets.
        /// </summary>
        Vector3 _packetPosition;

        /// <summary>
        /// Seat id of this remote speaker.
        /// </summary>
        public int Seat { get; }

        /// <summary>
        /// Per-run sender HMAC tag (shared with chat ignores).
        /// </summary>
        public string SenderTag { get; private set; }

        /// <summary>
        /// Speaking character id as last reported.
        /// </summary>
        public CharacterId Speaker => _speaker;

        /// <summary>
        /// World position as last reported in a voice packet.
        /// </summary>
        public Vector3 PacketPosition => _packetPosition;

        /// <summary>
        /// Stopwatch timestamp of the last non-empty voice packet.
        /// </summary>
        public long LastPacketAt => Volatile.Read(ref _lastPacketAt);

        /// <summary>
        /// Smoothed audio level (0..1).
        /// </summary>
        public float Level => Volatile.Read(ref _level);

        /// <summary>
        /// Creates a remote speaker stream seeded with its first packet metadata.
        /// </summary>
        public RemoteVoiceStream(int seat, string senderTag, CharacterId speaker, Vector3 position)
        {
            Seat = seat;
            SenderTag = senderTag;
            _speaker = speaker;
            _packetPosition = position;
            _lastPacketAt = Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// Whether this speaker should currently show as talking in the UI.
        /// </summary>
        public bool IsSpeaking(long now, double timeoutSeconds) =>
            !Volatile.Read(ref _ended) && Stopwatch.GetElapsedTime(LastPacketAt, now).TotalSeconds <= timeoutSeconds;

        /// <summary>
        /// Takes a <paramref name="packet"/> off the network.
        /// </summary>
        public void Push(VoicePacket packet)
        {
            SenderTag = packet.SenderTag;
            _speaker = packet.Speaker;
            _packetPosition = packet.Position;

            bool eos = packet.Payload.Length == 0;
            if (!eos)
            {
                Volatile.Write(ref _lastPacketAt, Stopwatch.GetTimestamp());
                Volatile.Write(ref _ended, false);
            }
            else
            {
                Volatile.Write(ref _ended, true);
            }

            _jitter.Push(packet.Sequence, packet.Payload);
        }

        /// <summary>
        /// Recomputes target stereo gains and wall-muffling low-pass coefficient from the speaker's current 3D position and listener state.
        /// </summary>
        public void UpdateSpatial(Vector3 feetPosition, in Listener listener, Vector3 attenuationOrigin, float zoomGain, float voiceRadius,
            float volume, bool muted, float muffle, int outputRate)
        {
            if (muted || voiceRadius <= 0f || volume <= 0f)
            {
                Volatile.Write(ref _targetLeft, 0f);
                Volatile.Write(ref _targetRight, 0f);
                Volatile.Write(ref _targetLowPass, 1f);
                return;
            }

            var head = feetPosition + Vector3.UnitY * HeadHeight;
            var (_, pan) = Spatial.Locate(head, in listener);
            var (panL, panR) = Spatial.PanGains(pan);

            float dist = Vector3.Distance(attenuationOrigin, head);
            float inner = MathF.Min(150f, voiceRadius * 0.15f);
            float t = voiceRadius <= inner ? (dist <= inner ? 0f : 1f) : Math.Clamp((dist - inner) / (voiceRadius - inner), 0f, 1f);
            float attenuation = (1f - t) * (1f - t);
            float muffleGain = 1f - MuffleMaxAttenuation * muffle;
            float gain = volume * attenuation * zoomGain * muffleGain;

            Volatile.Write(ref _targetLeft, gain * panL);
            Volatile.Write(ref _targetRight, gain * panR);
            Volatile.Write(ref _targetLowPass, MuffleLowPass(muffle, outputRate));
        }

        /// <summary>
        /// Maps wall-muffling strength (0..1) to a one-pole low-pass coefficient at <paramref name="outputRate"/> Hz (1: unmuffled).
        /// </summary>
        static float MuffleLowPass(float muffle, int outputRate)
        {
            if (muffle <= 0.001f) return 1f;

            float cutoff = MuffleCutoffHighHz * MathF.Pow(MuffleCutoffLowHz / MuffleCutoffHighHz, Math.Clamp(muffle, 0f, 1f));
            return Math.Clamp(1f - MathF.Exp(-2f * MathF.PI * cutoff / outputRate), 0.01f, 1f);
        }

        /// <summary>
        /// Decodes and resamples this speaker into interleaved stereo <paramref name="mix"/> with per-sample gain and low-pass smoothing.
        /// </summary>
        public void Mix(float[] mix, int frames, int outputRate)
        {
            float targetL = Volatile.Read(ref _targetLeft);
            float targetR = Volatile.Read(ref _targetRight);
            float targetLp = Volatile.Read(ref _targetLowPass);
            float gL = _gainLeft, gR = _gainRight, lp = _lowPass;
            float stepL = (targetL - gL) / frames;
            float stepR = (targetR - gR) / frames;
            float stepLp = (targetLp - lp) / frames;
            double rateRatio = _jitter.Rate * VoiceSampleRate / outputRate;

            bool anyAudio = false;
            float peak = 0f;
            for (int i = 0; i < frames; i++)
            {
                gL += stepL;
                gR += stepR;
                lp += stepLp;

                if (_cursor >= FrameSamples)
                {
                    if (!DecodeNextFrame())
                    {
                        _gainLeft = targetL;
                        _gainRight = targetR;
                        _lowPass = targetLp;
                        break;
                    }
                }

                int idx = (int)_cursor;
                float frac = (float)(_cursor - idx);
                float s0 = idx == 0 ? _prevSample : _pcm[idx - 1];
                float s1 = _pcm[idx];
                float sample = s0 + (s1 - s0) * frac;
                _cursor += rateRatio;

                if (lp < 0.999f)
                {
                    _lowPassState += lp * (sample - _lowPassState);
                    sample = _lowPassState;
                }
                else
                {
                    _lowPassState = sample;
                }

                if (gL > 1e-5f || gR > 1e-5f)
                {
                    mix[i * 2] += sample * gL;
                    mix[i * 2 + 1] += sample * gR;
                    anyAudio = true;
                    float abs = MathF.Abs(sample);
                    if (abs > peak) peak = abs;
                }
            }

            _gainLeft = gL;
            _gainRight = gR;
            _lowPass = lp;
            float prevLevel = Volatile.Read(ref _level);
            float nextLevel = anyAudio ? MathF.Max(peak, prevLevel * 0.7f) : prevLevel * 0.6f;
            Volatile.Write(ref _level, nextLevel < 0.005f ? 0f : Math.Clamp(nextLevel, 0f, 1f));
        }

        /// <summary>
        /// The next 20 ms into <see cref="_pcm"/>: a frame decoded, or one concealed while the next is lost or late; returns false while idle.
        /// </summary>
        bool DecodeNextFrame()
        {
            var pull = _jitter.Pull(out byte[]? payload);
            if (pull is VoicePull.Idle or VoicePull.Ended)
            {
                ResetPlayout(decoder: pull == VoicePull.Ended);
                return false;
            }

            _prevSample = _pcm[FrameSamples - 1];
            try
            {
                if (pull == VoicePull.Frame) DecodeFrame(payload);
                else Conceal();
            }
            catch (OpusException)
            {
                Array.Clear(_pcm);
            }

            _cursor -= FrameSamples;
            if (_cursor < 0 || _cursor >= FrameSamples) _cursor = 0;
            return true;
        }

        /// <summary>
        /// Decodes a received frame.
        /// </summary>
        void DecodeFrame(byte[]? payload)
        {
            _concealGain = 1f;
            _decoder.Decode(payload, _pcm, FrameSamples, false);
        }

        /// <summary>
        /// Fills in for a missing frame by Opus concealment, faded further with each one in a row.
        /// </summary>
        void Conceal()
        {
            _decoder.Decode(ReadOnlySpan<byte>.Empty, _pcm, FrameSamples, false);
            float from = _concealGain;
            _concealGain = MathF.Max(0f, from - ConcealFade);
            for (int i = 0; i < FrameSamples; i++) _pcm[i] *= from + (_concealGain - from) * i / FrameSamples;
        }

        /// <summary>
        /// Stops playing; <paramref name="decoder"/>: the speech ended, so the decoder starts the next one afresh.
        /// </summary>
        void ResetPlayout(bool decoder)
        {
            _concealGain = 1f;
            _cursor = FrameSamples;
            _prevSample = 0f;
            _lowPassState = 0f;
            Array.Clear(_pcm);
            if (decoder) _decoder.ResetState();
        }
    }

    #endregion
}
