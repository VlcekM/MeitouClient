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
        Func<CharacterId, Vector3?> resolveCharacter, Func<int, string, bool> isMuted, List<ActiveVoiceSpeaker> active)
    {
        active.Clear();
        long now = Stopwatch.GetTimestamp();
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
                stream.UpdateSpatial(pos, in listener, attenuationOrigin, zoomGain, voiceRadius, volume, muted);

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
        /// Power-of-two jitter ring buffer size (16 frames = 320 ms).
        /// </summary>
        const int RingSize = 16, RingMask = RingSize - 1;

        /// <summary>
        /// Target prefill frames before starting playout (2 frames = 40 ms).
        /// </summary>
        const int TargetPrefill = 2;

        /// <summary>
        /// Maximum consecutive packet-loss concealment frames before fading to silence (3 frames = 60 ms).
        /// </summary>
        const int MaxPlcFrames = 3;

        /// <summary>
        /// One slot in the jitter ring buffer.
        /// </summary>
        struct Slot
        {
            /// <summary>
            /// Packet sequence number stored in this slot.
            /// </summary>
            public ushort Sequence;

            /// <summary>
            /// Encoded Opus payload bytes (null for empty/end-of-speech).
            /// </summary>
            public byte[]? Payload;

            /// <summary>
            /// Whether this slot carries an end-of-speech marker.
            /// </summary>
            public bool EndOfSpeech;

            /// <summary>
            /// Whether this slot currently holds an unread packet.
            /// </summary>
            public bool Occupied;
        }

        /// <summary>
        /// Guards the jitter ring buffer between the network receive thread and the audio thread.
        /// </summary>
        readonly Lock _ringGate = new();

        /// <summary>
        /// Jitter buffer slots indexed by sequence number modulo <see cref="RingSize"/>.
        /// </summary>
        readonly Slot[] _ring = new Slot[RingSize];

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
        /// Whether playout is active (prefill met and not ended).
        /// </summary>
        bool _playing;

        /// <summary>
        /// Whether any packet has been placed into the jitter ring since the last end-of-speech reset.
        /// </summary>
        bool _hasOrigin;

        /// <summary>
        /// Next sequence number expected by the audio thread.
        /// </summary>
        ushort _nextSeq;

        /// <summary>
        /// Highest sequence number received so far in the current talk spurt.
        /// </summary>
        ushort _maxSeq;

        /// <summary>
        /// Count of unread packets currently in <see cref="_ring"/>.
        /// </summary>
        int _buffered;

        /// <summary>
        /// Consecutive frames filled with Opus PLC.
        /// </summary>
        int _plcStreak;

        /// <summary>
        /// Current smoothed stereo gains applied on the audio thread.
        /// </summary>
        float _gainLeft, _gainRight;

        /// <summary>
        /// Target stereo gains written on the game thread and read on the audio thread.
        /// </summary>
        float _targetLeft, _targetRight;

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
        /// Inserts <paramref name="packet"/> into the jitter ring buffer.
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

            lock (_ringGate)
            {
                if (!_hasOrigin)
                {
                    _nextSeq = packet.Sequence;
                    _maxSeq = packet.Sequence;
                    _hasOrigin = true;
                }
                else
                {
                    short deltaFromNext = unchecked((short)(packet.Sequence - _nextSeq));
                    if (deltaFromNext < 0)
                    {
                        // Way behind (new talk spurt after long silence or sequence wrap jump): reset ring to the new sequence.
                        if (deltaFromNext < -RingSize)
                        {
                            ClearRing();
                            _nextSeq = packet.Sequence;
                            _maxSeq = packet.Sequence;
                            _playing = false;
                        }
                        else
                        {
                            return;
                        }
                    }
                    else if (deltaFromNext >= RingSize)
                    {
                        // Far ahead (dropped burst): advance playout cursor to keep latency bounded.
                        ClearRing();
                        _nextSeq = packet.Sequence;
                        _maxSeq = packet.Sequence;
                    }

                    if (unchecked((short)(packet.Sequence - _maxSeq)) > 0) _maxSeq = packet.Sequence;
                }

                int index = packet.Sequence & RingMask;
                if (!_ring[index].Occupied) _buffered++;
                _ring[index] = new Slot
                {
                    Sequence = packet.Sequence,
                    Payload = eos ? null : packet.Payload,
                    EndOfSpeech = eos,
                    Occupied = true,
                };
            }
        }

        /// <summary>
        /// Recomputes target stereo gains from the speaker's current 3D position and listener state.
        /// </summary>
        public void UpdateSpatial(Vector3 feetPosition, in Listener listener, Vector3 attenuationOrigin, float zoomGain, float voiceRadius,
            float volume, bool muted)
        {
            if (muted || voiceRadius <= 0f || volume <= 0f)
            {
                Volatile.Write(ref _targetLeft, 0f);
                Volatile.Write(ref _targetRight, 0f);
                return;
            }

            var head = feetPosition + Vector3.UnitY * HeadHeight;
            var (_, pan) = Spatial.Locate(head, in listener);
            var (panL, panR) = Spatial.PanGains(pan);

            float dist = Vector3.Distance(attenuationOrigin, head);
            float inner = MathF.Min(150f, voiceRadius * 0.15f);
            float t = voiceRadius <= inner ? (dist <= inner ? 0f : 1f) : Math.Clamp((dist - inner) / (voiceRadius - inner), 0f, 1f);
            float attenuation = (1f - t) * (1f - t);
            float gain = volume * attenuation * zoomGain;

            Volatile.Write(ref _targetLeft, gain * panL);
            Volatile.Write(ref _targetRight, gain * panR);
        }

        /// <summary>
        /// Decodes and resamples this speaker into interleaved stereo <paramref name="mix"/> with per-sample gain smoothing.
        /// </summary>
        public void Mix(float[] mix, int frames, int outputRate)
        {
            float targetL = Volatile.Read(ref _targetLeft);
            float targetR = Volatile.Read(ref _targetRight);
            float gL = _gainLeft, gR = _gainRight;
            float stepL = (targetL - gL) / frames;
            float stepR = (targetR - gR) / frames;
            double rateRatio = (double)VoiceSampleRate / outputRate;

            bool anyAudio = false;
            float peak = 0f;
            for (int i = 0; i < frames; i++)
            {
                gL += stepL;
                gR += stepR;

                if (_cursor >= FrameSamples)
                {
                    if (!DecodeNextFrame())
                    {
                        _gainLeft = targetL;
                        _gainRight = targetR;
                        break;
                    }
                }

                int idx = (int)_cursor;
                float frac = (float)(_cursor - idx);
                float s0 = idx == 0 ? _prevSample : _pcm[idx - 1];
                float s1 = _pcm[idx];
                float sample = s0 + (s1 - s0) * frac;
                _cursor += rateRatio;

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
            float prevLevel = Volatile.Read(ref _level);
            float nextLevel = anyAudio ? MathF.Max(peak, prevLevel * 0.7f) : prevLevel * 0.6f;
            Volatile.Write(ref _level, nextLevel < 0.005f ? 0f : Math.Clamp(nextLevel, 0f, 1f));
        }

        /// <summary>
        /// Pulls the next frame from the jitter ring and decodes it (or runs Opus PLC for a brief dropout); returns false while idle.
        /// </summary>
        bool DecodeNextFrame()
        {
            byte[]? payload = null;
            bool havePacket = false;
            bool endOfSpeech = false;

            lock (_ringGate)
            {
                if (!_hasOrigin) return false;

                if (!_playing)
                {
                    int span = unchecked((short)(_maxSeq - _nextSeq)) + 1;
                    if (_buffered < TargetPrefill && span < TargetPrefill)
                    {
                        // Check if an end-of-speech arrived before prefill completed.
                        int peek = _nextSeq & RingMask;
                        if (_ring[peek].Occupied && _ring[peek].EndOfSpeech)
                        {
                            ClearRing();
                            _hasOrigin = false;
                        }
                        return false;
                    }

                    _playing = true;
                }

                int slotIndex = _nextSeq & RingMask;
                if (_ring[slotIndex].Occupied && _ring[slotIndex].Sequence == _nextSeq)
                {
                    payload = _ring[slotIndex].Payload;
                    endOfSpeech = _ring[slotIndex].EndOfSpeech;
                    _ring[slotIndex] = default;
                    _buffered = Math.Max(0, _buffered - 1);
                    _nextSeq++;
                    havePacket = true;
                }
                else
                {
                    // Skip missing sequence and run PLC if within streak limit.
                    _nextSeq++;
                }
            }

            if (endOfSpeech)
            {
                ResetPlayout();
                return false;
            }

            _prevSample = _pcm[FrameSamples - 1];
            try
            {
                if (havePacket && payload is { Length: > 0 })
                {
                    _plcStreak = 0;
                    _decoder.Decode(payload, _pcm, FrameSamples, false);
                }
                else if (_plcStreak < MaxPlcFrames)
                {
                    _plcStreak++;
                    _decoder.Decode(ReadOnlySpan<byte>.Empty, _pcm, FrameSamples, false);
                    float fade = 1f - (_plcStreak / (float)(MaxPlcFrames + 1));
                    for (int i = 0; i < FrameSamples; i++) _pcm[i] *= fade;
                }
                else
                {
                    ResetPlayout();
                    return false;
                }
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
        /// Stops active playout and resets decoder/ring state after end-of-speech or prolonged packet loss.
        /// </summary>
        void ResetPlayout()
        {
            lock (_ringGate)
            {
                if (_buffered == 0)
                {
                    _hasOrigin = false;
                    _playing = false;
                }
                else
                {
                    _playing = false;
                }
            }

            _plcStreak = 0;
            _prevSample = 0f;
            _cursor = FrameSamples;
            Array.Clear(_pcm);
            _decoder.ResetState();
        }

        /// <summary>
        /// Empties all jitter buffer slots (caller holds <see cref="_ringGate"/>).
        /// </summary>
        void ClearRing()
        {
            Array.Clear(_ring);
            _buffered = 0;
        }
    }

    #endregion
}
