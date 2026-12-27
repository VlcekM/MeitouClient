using System.Diagnostics;
using System.Numerics;
using Concentus;
using Concentus.Enums;
using Meitou.Game.Audio;
using Meitou.Game.Host;
using Meitou.Game.Host.Replica;
using Meitou.Game.Host.WorldSync;
using Meitou.Game.Rendering.Objects;
using Meitou.Simulation;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// A currently speaking nearby player shown in the voice HUD.
/// </summary>
/// <param name="Seat">The speaker's seat number.</param>
/// <param name="Name">The speaker's display name.</param>
/// <param name="Speaker">The speaking character's id.</param>
/// <param name="Level">Smoothed loudness (0..1).</param>
public readonly record struct VoiceSpeakerView(int Seat, string Name, CharacterId Speaker, float Level);

/// <summary>
/// Client-side proximity voice chat controller (docs/replication.md "Proximity voice chat"): captures microphone audio via <see cref="AudioCapture"/>
/// on a dedicated background thread, encodes 20 ms 24 kHz mono Opus frames with Concentus (supporting Push-to-Talk and Voice Activation with
/// holdover tails), sends frames unreliably to the server, feeds relayed frames into <see cref="VoiceMixer"/>, and tracks active speakers and local
/// per-seat mutes for the HUD, overhead tags and Players window.
/// </summary>
sealed class VoiceChat(PlayerInterface player) : IDisposable
{
    #region Constants and state

    /// <summary>
    /// Target Opus bitrate in bits per second for VOIP speech.
    /// </summary>
    const int VoiceBitrate = 24_000;

    /// <summary>
    /// Seconds to keep transmitting after Push-to-Talk is released so trailing syllables are not clipped.
    /// </summary>
    const double PttHoldoverSeconds = 0.20;

    /// <summary>
    /// Seconds to keep transmitting after Voice Activation drops below threshold so pauses between words stay smooth.
    /// </summary>
    const double VadHoldoverSeconds = 0.35;

    /// <summary>
    /// Minimum pause between retries when opening a microphone device fails.
    /// </summary>
    const double OpenRetrySeconds = 3.0;

    /// <summary>
    /// Distance at which camera height begins softly attenuating voices in camera-listener mode.
    /// </summary>
    const float ZoomAttenuationStart = 600f;

    /// <summary>
    /// Distance range over which camera height softly attenuates voices down to <see cref="MinZoomGain"/>.
    /// </summary>
    const float ZoomAttenuationSpan = 2400f;

    /// <summary>
    /// Floor gain for high camera zoom so zoomed-out players can still hear voices directly below them.
    /// </summary>
    const float MinZoomGain = 0.25f;

    /// <summary>
    /// Seats locally muted by this player on the current server.
    /// </summary>
    readonly HashSet<int> _mutedSeats = [];

    /// <summary>
    /// Remote seats already checked against persisted per-server voice mutes for the current connection.
    /// </summary>
    readonly HashSet<int> _seenSeats = [];

    /// <summary>
    /// Remote address of the server whose mutes are currently loaded in <see cref="_mutedSeats"/>; null when disconnected.
    /// </summary>
    string? _remote;

    /// <summary>
    /// Scratch list of active remote speakers populated by <see cref="VoiceMixer.Update"/> each frame.
    /// </summary>
    readonly List<ActiveVoiceSpeaker> _rawSpeakers = [];

    /// <summary>
    /// Active remote speakers resolved with display names for the HUD.
    /// </summary>
    readonly List<VoiceSpeakerView> _speakers = [];

    /// <summary>
    /// Active remote speaking character ids for O(1) overhead tag lookup.
    /// </summary>
    readonly HashSet<CharacterId> _speakingCharacters = [];

    /// <summary>
    /// Connection currently attached to <see cref="VoiceMixer"/>; null when not on a voice-enabled server.
    /// </summary>
    ReplicaConnection? _attached;

    /// <summary>
    /// Audio system currently attached for voice playback; null when stopped or without audio.
    /// </summary>
    AudioSystem? _audio;

    /// <summary>
    /// Active world building space for indoor/outdoor voice muffling queries; updated each frame.
    /// </summary>
    IObjectSpace? _objects;

    /// <summary>
    /// Background capture and Opus encoding thread; null while not running.
    /// </summary>
    Thread? _thread;

    /// <summary>
    /// Signals <see cref="_thread"/> to stop.
    /// </summary>
    volatile bool _stopping;

    /// <summary>
    /// Whether Push-to-Talk is currently held (written on game thread, read on capture thread).
    /// </summary>
    volatile bool _pttHeld;

    /// <summary>
    /// Whether Voice Activation mode is selected (written on game thread, read on capture thread).
    /// </summary>
    volatile bool _voiceActivation;

    /// <summary>
    /// Whether the local microphone is muted via <see cref="ToggleSelfMute"/>.
    /// </summary>
    volatile bool _selfMuted;

    /// <summary>
    /// Whether the local player is currently transmitting audio frames.
    /// </summary>
    volatile bool _transmitting;

    /// <summary>
    /// Local microphone gain multiplier (0..2).
    /// </summary>
    float _micGain = 1f;

    /// <summary>
    /// Voice activation threshold slider value (0..1).
    /// </summary>
    float _vadThreshold = 0.12f;

    /// <summary>
    /// Smoothed local microphone RMS level (0..1).
    /// </summary>
    float _micLevel;

    /// <summary>
    /// Desired capture device name (null: system default).
    /// </summary>
    volatile string? _wantedDevice;

    /// <summary>
    /// Set when the input device selection changed so the capture thread reopens it promptly.
    /// </summary>
    volatile bool _deviceChangeRequested;

    /// <summary>
    /// Local character currently treated as the local player's speaking character (for overhead indicator while transmitting).
    /// </summary>
    CharacterId _localSpeaker = CharacterId.None;

    /// <summary>
    /// Whether an open failure has already been logged for the current device attempt.
    /// </summary>
    bool _loggedOpenError;

    /// <summary>
    /// Whether the server this client is connected to has proximity voice chat enabled.
    /// </summary>
    public bool ServerEnabled { get; private set; }

    /// <summary>
    /// Whether proximity voice chat is enabled locally (mirrored from <see cref="UserConfig.VoiceChatEnabled"/>; false mutes incoming and outgoing
    /// proximity voice).
    /// </summary>
    public bool Enabled { get; private set; } = true;

    /// <summary>
    /// Notified when the player toggles proximity voice chat from the HUD so the host can persist <see cref="UserConfig.VoiceChatEnabled"/>.
    /// </summary>
    public Action<bool>? EnabledChanged { get; set; }

    /// <summary>
    /// Reads locally persisted voice-muted player names for a server address.
    /// </summary>
    public Func<string, IReadOnlyList<string>>? RememberedVoiceMutes { get; set; }

    /// <summary>
    /// Updates a locally persisted voice mute entry for a server address and player name.
    /// </summary>
    public Action<string, string, bool>? SetRememberedVoiceMute { get; set; }

    /// <summary>
    /// Whether proximity voice chat is active (on a voice-enabled server, audio available and enabled in settings).
    /// </summary>
    public bool Active => _attached is not null;

    /// <summary>
    /// Whether this player is currently transmitting voice audio.
    /// </summary>
    public bool Transmitting => _transmitting;

    /// <summary>
    /// Whether this player has toggled their own microphone muted.
    /// </summary>
    public bool SelfMuted => _selfMuted;

    /// <summary>
    /// Whether Voice Activation mode is currently active (false: Push-to-Talk).
    /// </summary>
    public bool VoiceActivation => _voiceActivation;

    /// <summary>
    /// Smoothed local microphone input level (0..1).
    /// </summary>
    public float MicLevel => Volatile.Read(ref _micLevel);

    /// <summary>
    /// Remote players currently speaking within earshot.
    /// </summary>
    public IReadOnlyList<VoiceSpeakerView> ActiveSpeakers => _speakers;

    #endregion

    #region Per-frame update and controls

    /// <summary>
    /// Sets the initial local enablement from config at startup without triggering a save.
    /// </summary>
    internal void SetInitialEnabled(bool enabled) => Enabled = enabled;

    /// <summary>
    /// Enables or mutes proximity voice chat locally (both incoming playback and microphone capture) and persists the choice.
    /// </summary>
    public void SetEnabled(bool enabled)
    {
        if (Enabled == enabled) return;

        Enabled = enabled;
        player.Session.VoiceMuted = ServerEnabled && (!enabled || _selfMuted);
        EnabledChanged?.Invoke(enabled);
        if (!enabled) Stop();
    }

    /// <summary>
    /// Toggles proximity voice chat on or muted locally.
    /// </summary>
    public void ToggleEnabled() => SetEnabled(!Enabled);

    /// <summary>
    /// Toggles local microphone mute on or off.
    /// </summary>
    public void ToggleSelfMute()
    {
        _selfMuted = !_selfMuted;
        player.Session.VoiceMuted = ServerEnabled && (!Enabled || _selfMuted);
    }

    /// <summary>
    /// Whether remote <paramref name="seat"/> is locally muted by this player.
    /// </summary>
    public bool IsSeatMuted(int seat) => _mutedSeats.Contains(seat);

    /// <summary>
    /// Toggles local mute for remote <paramref name="seat"/> and persists the choice by player name for this server.
    /// </summary>
    public void ToggleSeatMute(int seat) => ToggleSeatMute(seat, SeatPlayerName(player.Session.CurrentSnapshot, seat));

    /// <summary>
    /// Toggles local mute for remote <paramref name="seat"/> and persists <paramref name="name"/> for the current server when provided.
    /// </summary>
    public void ToggleSeatMute(int seat, string? name)
    {
        bool muted = _mutedSeats.Add(seat);
        if (!muted) _mutedSeats.Remove(seat);
        if (_remote is { Length: > 0 } remote && !string.IsNullOrWhiteSpace(name))
            SetRememberedVoiceMute?.Invoke(remote, name, muted);
    }

    /// <summary>
    /// Requests the capture thread to reopen on the updated <paramref name="deviceName"/> (null: system default).
    /// </summary>
    public void UseInputDevice(string? deviceName)
    {
        _wantedDevice = deviceName;
        _deviceChangeRequested = true;
    }

    /// <summary>
    /// Whether <paramref name="characterId"/> is currently speaking (either a remote speaker or this player's own speaking character while transmitting).
    /// </summary>
    public bool IsCharacterSpeaking(CharacterId characterId)
    {
        if (characterId.IsNone) return false;
        if (_transmitting && characterId == _localSpeaker) return true;

        return _speakingCharacters.Contains(characterId);
    }

    /// <summary>
    /// Smoothed speech loudness (0..1) of <paramref name="characterId"/>, or 0 when not speaking.
    /// </summary>
    public float CharacterSpeakingLevel(CharacterId characterId)
    {
        if (characterId.IsNone) return 0f;
        if (_transmitting && characterId == _localSpeaker) return MicLevel;

        foreach (var speaker in _speakers)
        {
            if (speaker.Speaker == characterId) return speaker.Level;
        }

        return 0f;
    }

    /// <summary>
    /// Whether <paramref name="c"/>'s overhead name tag should show a muted voice icon. Sets <paramref name="locallyMuted"/> true when this player
    /// muted them locally, or false when the player muted themselves or disabled voice chat.
    /// </summary>
    public bool IsCharacterVoiceMuted(CharacterSnapshot c, bool own, out bool locallyMuted)
    {
        locallyMuted = false;

        if (own || !ServerEnabled || player.Session.VoiceMuted) return false;
        if (!c.IsPlayer || c.Id.IsNone || IsCharacterSpeaking(c.Id)) return false;

        int connected = 0;
        bool allSelfMuted = true;
        foreach (var seat in player.Session.CurrentSnapshot.Players)
        {
            if (seat.Seat == 0 || seat.Away || seat.Faction != c.Faction) continue;

            connected++;
            if (_mutedSeats.Contains(seat.Seat))
            {
                locallyMuted = true;
                return true;
            }

            if (!seat.VoiceMuted) allSelfMuted = false;
        }

        return connected > 0 && allSelfMuted;
    }

    /// <summary>
    /// Updates server enablement, persisted mutes and outbound muted state when no audio output device is active.
    /// </summary>
    internal void SyncWithoutAudio(UserConfig config)
    {
        var connection = player.HostMenu.Connection;
        var snapshot = player.Session.CurrentSnapshot;
        var rules = snapshot.Rules;
        ServerEnabled = connection is not null && rules.VoiceChat && rules.VoiceRadius > 0f;
        Enabled = config.VoiceChatEnabled;
        SyncConnection(connection, snapshot);
        player.Session.VoiceMuted = ServerEnabled;
        Stop();
        if (ServerEnabled) UpdateLocalSpeaker(snapshot);
    }

    /// <summary>
    /// Runs once per frame from <see cref="GameSound.UpdateAudio"/>: syncs server/config enablement, capture state and 3D proximity spatialisation.
    /// </summary>
    public void Update(AudioSystem audio, Vector3 ears, Vector3 front, Vector3 up, Vector3 cameraTarget, Vector3 eye, UserConfig config,
        bool pttHeld, Vector3? selectedFeet = null, IObjectSpace? objects = null)
    {
        var connection = player.HostMenu.Connection;
        var snapshot = player.Session.CurrentSnapshot;
        var rules = snapshot.Rules;
        ServerEnabled = connection is not null && rules.VoiceChat && rules.VoiceRadius > 0f;
        Enabled = config.VoiceChatEnabled;
        SyncConnection(connection, snapshot);
        player.Session.VoiceMuted = ServerEnabled && (!Enabled || _selfMuted);

        if (connection is null || !ServerEnabled || !config.VoiceChatEnabled)
        {
            Stop();
            if (ServerEnabled) UpdateLocalSpeaker(snapshot);
            return;
        }

        EnsureStarted(connection, audio, config);
        PublishControls(config, pttHeld);
        UpdateLocalSpeaker(snapshot);

        var listener = new Listener(ears, front, up);
        Vector3 attenuationOrigin = config.HearFromSelected ? ears : cameraTarget;
        float zoomGain = config.HearFromSelected
            ? 1f
            : Math.Clamp(1f - MathF.Max(0f, Vector3.Distance(eye, cameraTarget) - ZoomAttenuationStart) / ZoomAttenuationSpan, MinZoomGain, 1f);

        _objects = objects;
        string? listenerInterior = objects is null
            ? null
            : (selectedFeet is { } feet
                ? objects.InteriorAt(feet, InteriorView.InsideMargin)
                : objects.InteriorUnder(cameraTarget.X, cameraTarget.Z))?.PlacementId;

        audio.Voice.Update(in listener, attenuationOrigin, zoomGain, rules.VoiceRadius, config.VoiceVolume, config.VoiceChatEnabled,
            ResolveCharacterFeet, IsMuted, _rawSpeakers, config.VoiceInteriorMuffle, listenerInterior, objects is null ? null : ResolveInterior);

        RebuildSpeakerViews(snapshot);
    }

    /// <summary>
    /// Resets local mute sets when switching servers or disconnecting, and seeds persisted mutes on first sight of each remote seat.
    /// </summary>
    void SyncConnection(ReplicaConnection? connection, WorldSnapshot snapshot)
    {
        if (connection is null)
        {
            if (_remote is not null || _mutedSeats.Count > 0 || _seenSeats.Count > 0)
            {
                _remote = null;
                _mutedSeats.Clear();
                _seenSeats.Clear();
            }
            return;
        }

        if (_remote != connection.Remote)
        {
            _remote = connection.Remote;
            _mutedSeats.Clear();
            _seenSeats.Clear();
        }

        int ownSeat = connection.Welcome?.Seat ?? -1;
        var saved = RememberedVoiceMutes?.Invoke(connection.Remote);
        foreach (var seat in snapshot.Players)
        {
            if (seat.Seat == 0 || seat.Seat == ownSeat || !_seenSeats.Add(seat.Seat)) continue;
            if (saved is { Count: > 0 } && seat.PlayerName is { Length: > 0 } playerName && ContainsName(saved, playerName))
                _mutedSeats.Add(seat.Seat);
        }
    }

    /// <summary>
    /// Case-insensitive membership check against a persisted mute list.
    /// </summary>
    static bool ContainsName(IReadOnlyList<string> list, string name)
    {
        foreach (string item in list)
        {
            if (string.Equals(item, name, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>
    /// Returns the raw player name of <paramref name="seat"/> from <paramref name="snapshot"/>, or null when missing or unnamed.
    /// </summary>
    static string? SeatPlayerName(WorldSnapshot snapshot, int seat)
    {
        foreach (var listing in snapshot.Players)
        {
            if (listing.Seat == seat) return listing.PlayerName;
        }

        return null;
    }

    /// <summary>
    /// Detaches from the server connection, stops microphone capture and clears playback streams.
    /// </summary>
    public void Stop()
    {
        _pttHeld = false;
        _transmitting = false;
        _localSpeaker = CharacterId.None;
        _speakers.Clear();
        _speakingCharacters.Clear();
        Volatile.Write(ref _micLevel, 0f);

        if (_attached is { } conn)
        {
            conn.OnVoice = null;
            _attached = null;
        }

        if (_thread is { } thread)
        {
            _stopping = true;
            thread.Join(TimeSpan.FromSeconds(1));
            _thread = null;
        }

        _audio?.Voice.Clear();
        _audio = null;
    }

    /// <summary>
    /// Stops capture and clears all state.
    /// </summary>
    public void Dispose() => Stop();

    /// <summary>
    /// Starts the capture thread and hooks <see cref="ReplicaConnection.OnVoice"/> when entering a voice-enabled session.
    /// </summary>
    void EnsureStarted(ReplicaConnection connection, AudioSystem audio, UserConfig config)
    {
        if (ReferenceEquals(_attached, connection) && ReferenceEquals(_audio, audio) && _thread is not null) return;

        Stop();
        _attached = connection;
        _audio = audio;
        _wantedDevice = config.VoiceInputDevice;
        _deviceChangeRequested = false;
        _loggedOpenError = false;
        connection.OnVoice = audio.Voice.Push;

        _stopping = false;
        _thread = new Thread(CaptureLoop) { Name = "Meitou.Voice", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>
    /// Copies current settings and input state to volatile fields read by the capture thread.
    /// </summary>
    void PublishControls(UserConfig config, bool pttHeld)
    {
        _pttHeld = pttHeld;
        _voiceActivation = config.VoiceActivation;
        Volatile.Write(ref _micGain, Math.Clamp(config.VoiceMicGain, UserConfig.MinVoiceGain, UserConfig.MaxVoiceGain));
        Volatile.Write(ref _vadThreshold, Math.Clamp(config.VoiceThreshold, 0f, 1f));
        if (_wantedDevice != config.VoiceInputDevice) UseInputDevice(config.VoiceInputDevice);
    }

    /// <summary>
    /// Updates <see cref="_localSpeaker"/> to match the server's speaker selection rule (first living selected own character, else first living own).
    /// </summary>
    void UpdateLocalSpeaker(WorldSnapshot snapshot)
    {
        CharacterId fallback = CharacterId.None;
        foreach (var c in snapshot.Characters)
        {
            if (!player.IsViewers(c) || c.Body is { Dead: true }) continue;
            if (c.Selected)
            {
                _localSpeaker = c.Id;
                return;
            }

            if (fallback.IsNone) fallback = c.Id;
        }

        _localSpeaker = fallback;
    }

    /// <summary>
    /// Resolves a character's interpolated feet position in the current snapshot, or null when not present.
    /// </summary>
    Vector3? ResolveCharacterFeet(CharacterId id)
    {
        if (id.IsNone) return null;

        foreach (var c in player.Session.CurrentSnapshot.Characters)
        {
            if (c.Id == id) return player.Where(c);
        }

        return null;
    }

    /// <summary>
    /// Resolves the building placement id containing <paramref name="feet"/>, or null when outdoors.
    /// </summary>
    string? ResolveInterior(Vector3 feet) => _objects?.InteriorAt(feet, InteriorView.InsideMargin)?.PlacementId;

    /// <summary>
    /// Whether a remote speaker is locally muted (either by seat mute in the Players window or by <c>/ignore</c> in chat or the Players window).
    /// </summary>
    bool IsMuted(int seat, string senderTag) =>
        _mutedSeats.Contains(seat) || player.Chat.Log.IsIgnored(senderTag)
        || player.Chat.Log.IsIgnoredName(SeatName(player.Session.CurrentSnapshot, seat));

    /// <summary>
    /// Maps <see cref="_rawSpeakers"/> into <see cref="_speakers"/> with player names from <paramref name="snapshot"/>.
    /// </summary>
    void RebuildSpeakerViews(WorldSnapshot snapshot)
    {
        _speakers.Clear();
        _speakingCharacters.Clear();
        foreach (var active in _rawSpeakers)
        {
            if (!active.Speaker.IsNone) _speakingCharacters.Add(active.Speaker);

            string name = SeatName(snapshot, active.Seat);
            _speakers.Add(new VoiceSpeakerView(active.Seat, name, active.Speaker, active.Level));
        }
    }

    /// <summary>
    /// Display name of <paramref name="seat"/> from <paramref name="snapshot"/>.
    /// </summary>
    static string SeatName(WorldSnapshot snapshot, int seat)
    {
        foreach (var listing in snapshot.Players)
        {
            if (listing.Seat == seat) return listing.Name;
        }

        return Loc.Tr("Player {1}", seat);
    }

    #endregion

    #region Capture and encoding thread

    /// <summary>
    /// Background loop: opens OpenAL Soft microphone capture, encodes 20 ms Opus frames while transmitting, and sends them unreliably.
    /// </summary>
    void CaptureLoop()
    {
        AudioCapture? capture = AudioCapture.TryCreate(VoiceMixer.VoiceSampleRate, out string? error);
        if (capture is null)
        {
            Console.Error.WriteLine($"voice     capture unavailable: {error}");
            return;
        }

        IOpusEncoder encoder = CreateEncoder();
        short[] pcm = new short[VoiceMixer.FrameSamples];
        byte[] opus = new byte[HubProtocol.MaxVoiceFrameBytes];
        ushort sequence = 0;
        bool wasTransmitting = false;
        long holdUntil = 0;
        long nextOpenTryAt = 0;

        try
        {
            while (!_stopping)
            {
                StepCapture(capture, encoder, pcm, opus, ref sequence, ref wasTransmitting, ref holdUntil, ref nextOpenTryAt);
                Thread.Sleep(10);
            }

            if (wasTransmitting && _attached is { State: LinkState.Seated } endConn)
                endConn.SendVoice(++sequence, ReadOnlySpan<byte>.Empty);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"voice     capture stopped: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            _transmitting = false;
            Volatile.Write(ref _micLevel, 0f);
            capture.Dispose();
        }
    }

    /// <summary>
    /// Creates and configures the 24 kHz mono VOIP Opus encoder.
    /// </summary>
    static IOpusEncoder CreateEncoder()
    {
        var encoder = OpusCodecFactory.CreateEncoder(VoiceMixer.VoiceSampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        encoder.Bitrate = VoiceBitrate;
        encoder.UseInbandFEC = true;
        encoder.PacketLossPercent = 5;
        encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
        return encoder;
    }

    /// <summary>
    /// One 10 ms tick of the capture loop: ensures device open/switch, manages capture start/stop, encodes ready frames and handles holdover/EOS.
    /// </summary>
    void StepCapture(AudioCapture capture, IOpusEncoder encoder, short[] pcm, byte[] opus, ref ushort sequence, ref bool wasTransmitting,
        ref long holdUntil, ref long nextOpenTryAt)
    {
        var conn = _attached;
        if (conn is not { State: LinkState.Seated })
        {
            EndSpeech(capture, encoder, conn, ref sequence, ref wasTransmitting, stopDevice: true);
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (!EnsureCaptureOpen(capture, now, ref nextOpenTryAt)) return;

        bool vad = _voiceActivation;
        bool muted = _selfMuted;
        bool ptt = _pttHeld;

        if (muted)
        {
            EndSpeech(capture, encoder, conn, ref sequence, ref wasTransmitting, stopDevice: true);
            return;
        }

        if (!vad)
        {
            if (ptt) holdUntil = now + (long)(PttHoldoverSeconds * Stopwatch.Frequency);

            bool wantSend = ptt || (wasTransmitting && now < holdUntil);
            if (!wantSend)
            {
                EndSpeech(capture, encoder, conn, ref sequence, ref wasTransmitting, stopDevice: true);
                return;
            }

            if (!capture.IsCapturing) capture.Start();
            DrainAndSend(capture, encoder, conn, pcm, opus, vadMode: false, ref sequence, ref wasTransmitting, ref holdUntil);
        }
        else
        {
            if (!capture.IsCapturing) capture.Start();
            DrainAndSend(capture, encoder, conn, pcm, opus, vadMode: true, ref sequence, ref wasTransmitting, ref holdUntil);
        }
    }

    /// <summary>
    /// Ensures the OpenAL capture device is open on the requested input device, backing off briefly on failure.
    /// </summary>
    bool EnsureCaptureOpen(AudioCapture capture, long now, ref long nextOpenTryAt)
    {
        if (_deviceChangeRequested)
        {
            _deviceChangeRequested = false;
            _loggedOpenError = false;
            capture.Close();
        }

        if (capture.IsOpen) return true;
        if (now < nextOpenTryAt) return false;

        if (capture.Open(_wantedDevice))
        {
            _loggedOpenError = false;
            Console.WriteLine($"voice     input on {capture.OpenedDeviceName}");
            return true;
        }

        nextOpenTryAt = now + (long)(OpenRetrySeconds * Stopwatch.Frequency);
        if (!_loggedOpenError)
        {
            _loggedOpenError = true;
            Console.Error.WriteLine("voice     could not open microphone capture device");
        }

        return false;
    }

    /// <summary>
    /// Reads all ready 20 ms PCM frames from <paramref name="capture"/>, applies gain, runs VAD when enabled, encodes and transmits.
    /// </summary>
    void DrainAndSend(AudioCapture capture, IOpusEncoder encoder, ReplicaConnection conn, short[] pcm, byte[] opus, bool vadMode,
        ref ushort sequence, ref bool wasTransmitting, ref long holdUntil)
    {
        float gain = Volatile.Read(ref _micGain);
        float slider = Volatile.Read(ref _vadThreshold);
        float rmsThreshold = slider * slider * 0.25f;

        while (!_stopping && capture.TryRead(pcm))
        {
            float rms = ApplyGainAndMeasure(pcm, gain);
            float prev = Volatile.Read(ref _micLevel);
            Volatile.Write(ref _micLevel, MathF.Max(rms, prev * 0.7f));

            long now = Stopwatch.GetTimestamp();
            if (vadMode)
            {
                if (rms >= rmsThreshold) holdUntil = now + (long)(VadHoldoverSeconds * Stopwatch.Frequency);

                if (now >= holdUntil)
                {
                    if (wasTransmitting) EndSpeech(capture, encoder, conn, ref sequence, ref wasTransmitting, stopDevice: false);
                    continue;
                }
            }

            int encoded = encoder.Encode(pcm, VoiceMixer.FrameSamples, opus, opus.Length);
            if (encoded > 0)
            {
                conn.SendVoice(++sequence, opus.AsSpan(0, encoded));
                wasTransmitting = true;
                _transmitting = true;
            }
        }
    }

    /// <summary>
    /// Applies <paramref name="gain"/> to <paramref name="pcm"/> with soft saturation and returns the normalised RMS level (0..1).
    /// </summary>
    static float ApplyGainAndMeasure(short[] pcm, float gain)
    {
        double sumSq = 0;
        for (int i = 0; i < pcm.Length; i++)
        {
            float sample = (pcm[i] / 32768f) * gain;
            if (MathF.Abs(sample) > 0.9f) sample = MathF.Tanh(sample);
            pcm[i] = (short)Math.Clamp(sample * 32767f, -32768f, 32767f);
            sumSq += sample * sample;
        }

        return Math.Clamp(MathF.Sqrt((float)(sumSq / pcm.Length)), 0f, 1f);
    }

    /// <summary>
    /// Sends a 0-byte end-of-speech packet when transitioning from talking to silent and optionally stops the capture device.
    /// </summary>
    void EndSpeech(AudioCapture capture, IOpusEncoder encoder, ReplicaConnection? conn, ref ushort sequence, ref bool wasTransmitting,
        bool stopDevice)
    {
        if (wasTransmitting)
        {
            wasTransmitting = false;
            _transmitting = false;
            conn?.SendVoice(++sequence, ReadOnlySpan<byte>.Empty);
            encoder.ResetState();
        }

        if (stopDevice && capture.IsCapturing)
        {
            capture.Stop();
            Volatile.Write(ref _micLevel, 0f);
        }
    }

    #endregion
}
