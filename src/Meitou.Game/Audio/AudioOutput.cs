using System.Runtime.InteropServices;
using System.Text;
using Meitou.Audio;
using Silk.NET.OpenAL;

namespace Meitou.Game.Audio;

/// <summary>
/// The sound card, through OpenAL Soft: one streaming stereo source fed by a thread that asks <see cref="_fill"/> for the next block of
/// samples whenever OpenAL has played one. All mixing happens before (in <see cref="WwisePlayer"/>); OpenAL only plays the result.
/// </summary>
public sealed unsafe class AudioOutput : IDisposable
{
    #region Output

    /// <summary>
    /// Frames per block: 1024 at 44100 Hz is 23 ms; four queued blocks keep about 90 ms ahead.
    /// </summary>
    public const int BlockFrames = 1024;
    /// <summary>
    /// The blocks queued on the source.
    /// </summary>
    const int Blocks = 4;

    /// <summary>
    /// The OpenAL Soft context API (the device, its context and extensions).
    /// </summary>
    readonly ALContext _alc;
    /// <summary>
    /// The OpenAL Soft API (the source and buffers).
    /// </summary>
    readonly AL _al;
    /// <summary>
    /// The output device.
    /// </summary>
    readonly Device* _device;
    /// <summary>
    /// Context made current on the device.
    /// </summary>
    readonly Context* _context;
    /// <summary>
    /// Unmanaged <c>alcSetThreadContext</c> (<c>ALC_EXT_thread_local_context</c>); null when the extension is absent (falls back to process-wide
    /// <c>alcMakeContextCurrent</c>).
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<Context*, byte> _setThreadContext;
    /// <summary>
    /// Fills a block with interleaved stereo samples (the mixer, <see cref="WwisePlayer.Mix"/>): the array and its frame count.
    /// </summary>
    readonly Action<float[], int> _fill;
    /// <summary>
    /// Log label for this output ("output" or "voice output").
    /// </summary>
    readonly string _label;
    /// <summary>
    /// Whether this output also refreshes microphone capture devices in <see cref="List"/>.
    /// </summary>
    readonly bool _enumerateInputs;
    /// <summary>
    /// The feeding thread (<see cref="Run"/>).
    /// </summary>
    readonly Thread _thread;
    /// <summary>
    /// Cleared by <see cref="Dispose"/> to end the feeding thread.
    /// </summary>
    volatile bool _running = true;
    /// <summary>
    /// Set once the mixer has thrown: from then on the blocks are silence.
    /// </summary>
    bool _failed;

    /// <summary>
    /// The sample rate the blocks are played at, in Hz.
    /// </summary>
    public int SampleRate { get; }
    /// <summary>
    /// Starts the feeding thread on an opened device and context, moved first to <paramref name="deviceName"/> while it is listed (null: the system
    /// default).
    /// </summary>
    AudioOutput(ALContext alc, AL al, Device* device, Context* context, delegate* unmanaged[Cdecl]<Context*, byte> setThreadContext,
        int sampleRate, Action<float[], int> fill, string? deviceName, string label, string threadName, bool enumerateInputs)
    {
        this._alc = alc;
        this._al = al;
        this._device = device;
        this._context = context;
        _setThreadContext = setThreadContext;
        this._fill = fill;
        _label = label;
        _enumerateInputs = enumerateInputs;
        SampleRate = sampleRate;

        _getString = (delegate* unmanaged[Cdecl]<Device*, int, byte*>)alc.GetProcAddress(null, "alcGetString");
        _enumerates = _getString != null && alc.IsExtensionPresent(null, "ALC_ENUMERATE_ALL_EXT");
        _wantedDevice = deviceName;
        FollowDevice(List(), atStart: true);

        _thread = new Thread(Run) { Name = threadName, IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>
    /// Opens the default output device; null (with the reason) when there is none or OpenAL cannot start.
    /// </summary>
    public static AudioOutput? TryOpen(int sampleRate, Action<float[], int> fill, out string? error) => TryOpen(sampleRate, fill, null, out error);

    /// <summary>
    /// Opens the output <paramref name="deviceName"/> as <see cref="Devices"/> names it, the system default when it is null or not there; null
    /// (with the reason) when there is no device or OpenAL cannot start.
    /// </summary>
    public static AudioOutput? TryOpen(int sampleRate, Action<float[], int> fill, string? deviceName, out string? error) =>
        TryOpen(sampleRate, fill, deviceName, "output", "Meitou audio", enumerateInputs: true, requireThreadLocal: false, out error);

    /// <summary>
    /// Opens an output with a custom log label, thread name and device-enumeration flags. When <paramref name="requireThreadLocal"/> is true,
    /// refuses to open unless <c>ALC_EXT_thread_local_context</c> is available so a secondary output never hijacks the main output's context.
    /// </summary>
    internal static AudioOutput? TryOpen(int sampleRate, Action<float[], int> fill, string? deviceName, string label, string threadName,
        bool enumerateInputs, bool requireThreadLocal, out string? error)
    {
        error = null;
        try
        {
            OpenAlBackend.Preload();
            var alc = ALContext.GetApi(soft: true);
            var al = AL.GetApi(soft: true);
            var setThreadContext = (delegate* unmanaged[Cdecl]<Context*, byte>)alc.GetProcAddress(null, "alcSetThreadContext");
            if (requireThreadLocal && setThreadContext == null)
            {
                al.Dispose();
                alc.Dispose();
                error = "OpenAL thread-local context extension not available";
                return null;
            }

            var device = alc.OpenDevice("");
            if (device == null)
            {
                al.Dispose();
                alc.Dispose();
                error = "no audio output device";
                return null;
            }

            var context = CreateContext(alc, device);
            if (context == null || !VerifyContext(alc, setThreadContext, context))
            {
                if (context != null) alc.DestroyContext(context);
                alc.CloseDevice(device);
                al.Dispose();
                alc.Dispose();
                error = "OpenAL could not create a context";
                return null;
            }

            return new AudioOutput(alc, al, device, context, setThreadContext, sampleRate, fill, deviceName, label, threadName, enumerateInputs);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or FileNotFoundException or InvalidOperationException)
        {
            error = $"OpenAL Soft could not be loaded: {e.Message}";
            return null;
        }
    }

    /// <summary>
    /// Verifies that <paramref name="context"/> can be bound, then leaves the calling thread unbound.
    /// </summary>
    static bool VerifyContext(ALContext alc, delegate* unmanaged[Cdecl]<Context*, byte> setThreadContext, Context* context)
    {
        if (setThreadContext != null)
        {
            if (setThreadContext(context) == 0) return false;
            setThreadContext(null);
            return true;
        }

        if (!alc.MakeContextCurrent(context)) return false;
        alc.MakeContextCurrent(null);
        return true;
    }

    /// <summary>
    /// Binds or unbinds <paramref name="context"/> on the current thread (preferring <c>alcSetThreadContext</c>).
    /// </summary>
    bool BindContext(Context* context) => _setThreadContext != null ? _setThreadContext(context) != 0 : _alc.MakeContextCurrent(context);

    /// <summary>
    /// A context on the device with <see cref="ContextAttributes"/>; null when OpenAL cannot make one.
    /// </summary>
    static Context* CreateContext(ALContext alc, Device* device)
    {
        fixed (int* attributes = ContextAttributes(alc, device)) return alc.CreateContext(device, attributes);
    }

    /// <summary>
    /// The attributes the device's context is made with, and reopened with: <see cref="OpenAlBackend.FinishedMixAttributes"/>.
    /// </summary>
    static int[]? ContextAttributes(ALContext alc, Device* device) =>
        OpenAlBackend.FinishedMixAttributes(alc.IsExtensionPresent(device, OpenAlBackend.HrtfExtension));

    /// <summary>
    /// The feeding thread: binds its context, creates and queues every buffer, starts the source, then every 5 ms refills the buffers OpenAL has
    /// played (restarting the source when it starved) and checks the device is still connected; a fault in the mixer silences the sound once, with
    /// a report, and never stops the host.
    /// </summary>
    void Run()
    {
        if (!BindContext(_context))
        {
            Console.Error.WriteLine($"audio     {_label} could not bind OpenAL context");
            return;
        }

        uint source = 0;
        uint[]? buffers = null;
        try
        {
            source = _al.GenSource();
            buffers = _al.GenBuffers(Blocks);
            var mix = new float[BlockFrames * 2];
            var pcm = new short[BlockFrames * 2];
            void Queue(uint buffer)
            {
                Array.Clear(mix);
                if (!_failed)
                {
                    // A fault in the mixer stops the sound, never the host: report it once and play silence from then on.
                    try
                    {
                        _fill(mix, BlockFrames);
                    }
                    catch (Exception e)
                    {
                        _failed = true;
                        Array.Clear(mix);
                        Console.Error.WriteLine($"audio     {_label} stopped: {e.GetType().Name}: {e.Message}");
                    }
                }
                Limit(mix);
                for (int i = 0; i < mix.Length; i++) pcm[i] = (short)Math.Clamp(mix[i] * 32767f, -32768f, 32767f);
                fixed (short* p = pcm) _al.BufferData(buffer, BufferFormat.Stereo16, p, pcm.Length * sizeof(short), SampleRate);
                _al.SourceQueueBuffers(source, 1, &buffer);
            }

            foreach (var b in buffers) Queue(b);
            _al.SourcePlay(source);
            while (_running)
            {
                _al.GetSourceProperty(source, GetSourceInteger.BuffersProcessed, out int processed);
                while (processed-- > 0)
                {
                    uint buffer;
                    _al.SourceUnqueueBuffers(source, 1, &buffer);
                    Queue(buffer);
                }
                // Starved (the machine stalled for longer than the queue): start again.
                _al.GetSourceProperty(source, GetSourceInteger.SourceState, out int state);
                if (state != (int)SourceState.Playing) _al.SourcePlay(source);
                KeepConnected();
                Thread.Sleep(5);
            }
        }
        finally
        {
            if (source != 0)
            {
                _al.SourceStop(source);
                _al.DeleteSource(source);
            }

            if (buffers is not null) _al.DeleteBuffers(buffers);
            BindContext(null);
        }
    }

    /// <summary>
    /// Ends the feeding thread (which frees its source and buffers), then frees the context and the device.
    /// </summary>
    public void Dispose()
    {
        if (!_running) return;
        _running = false;
        _thread.Join();
        if (_listing is { } listing) Task.WaitAny(listing);
        _alc.DestroyContext(_context);
        _alc.CloseDevice(_device);
        _al.Dispose();
        _alc.Dispose();
    }

    #endregion

    #region Limiter

    /// <summary>
    /// The limiter's ceiling (about −1 dB) and its release time (seconds).
    /// </summary>
    const float LimitCeiling = 0.89f, LimitRelease = 0.15f;
    /// <summary>
    /// The limiter's envelope carried from one block to the next (0 after a non-finite one).
    /// </summary>
    float _limitEnvelope;

    /// <summary>
    /// A peak limiter on the finished block (Meitou's, in both modes; docs/audio.md "Voice cap"): the louder of the two sides is followed with an
    /// instant attack and a <see cref="LimitRelease"/> release, and the gain keeps it at <see cref="LimitCeiling"/>, so a big fight's sum is turned
    /// down smoothly instead of clipped hard by the 16-bit conversion. Below the ceiling it changes nothing.
    /// </summary>
    void Limit(float[] mix)
    {
        float release = MathF.Exp(-1f / (LimitRelease * SampleRate)), envelope = _limitEnvelope;
        for (int i = 0; i + 1 < mix.Length; i += 2)
        {
            float peak = MathF.Max(MathF.Abs(mix[i]), MathF.Abs(mix[i + 1]));
            envelope = peak > envelope ? peak : envelope * release + peak * (1 - release);
            if (envelope <= LimitCeiling) continue;
            float gain = LimitCeiling / envelope;
            mix[i] *= gain;
            mix[i + 1] *= gain;
        }
        _limitEnvelope = float.IsFinite(envelope) ? envelope : 0;
    }

    #endregion

    #region Device choice and reconnect

    /// <summary>
    /// ALC_CONNECTED (ALC_EXT_disconnect): 0 once the device is gone (unplugged headset, switched or disabled output).
    /// </summary>
    const int AlcConnected = 0x313;
    /// <summary>
    /// ALC_DEFAULT_ALL_DEVICES_SPECIFIER and ALC_ALL_DEVICES_SPECIFIER (ALC_ENUMERATE_ALL_EXT): the system default output's name and, asked of no
    /// device, every output's name; asked of an open device, the output it plays on. The plain ALC_DEFAULT_DEVICE_SPECIFIER and ALC_DEVICE_SPECIFIER
    /// name every output "OpenAL Soft" (docs/audio.md "Output device").
    /// </summary>
    const int AlcDefaultAllDevicesSpecifier = 0x1012, AlcAllDevicesSpecifier = 0x1013;
    /// <summary>
    /// Serialises <c>alcGetString(null, ...)</c> across concurrent outputs: OpenAL Soft keeps each device-list string in one static buffer and
    /// overwrites it on the next query.
    /// </summary>
    static readonly Lock ListLock = new();
    /// <summary>
    /// Milliseconds between two device checks.
    /// </summary>
    const int ReconnectCheckMs = 500;
    /// <summary>
    /// <c>alcGetString</c>, called directly: Silk's wrapper reads only the first name of a list.
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<Device*, int, byte*> _getString;
    /// <summary>
    /// Whether OpenAL names the outputs (ALC_ENUMERATE_ALL_EXT); without it there is no list and the device stays on the default.
    /// </summary>
    readonly bool _enumerates;
    /// <summary>
    /// The output asked for by name (<see cref="UseDevice"/>); null: the system default.
    /// </summary>
    volatile string? _wantedDevice;
    /// <summary>
    /// Set by <see cref="UseDevice"/> so the feeding thread's next pass checks the device at once instead of after <see cref="ReconnectCheckMs"/>.
    /// </summary>
    volatile bool _deviceRequested;
    /// <summary>
    /// The output names as of the last check.
    /// </summary>
    volatile IReadOnlyList<string> _devices = [];

    /// <summary>
    /// The capture (microphone) names as of the last check.
    /// </summary>
    volatile IReadOnlyList<string> _inputDevices = [];
    /// <summary>
    /// The chosen output the device was last moved to; null when it plays on the system default.
    /// </summary>
    string? _openedOn;
    /// <summary>
    /// What the machine has: the outputs, the system default output (null when unknown) and the microphones.
    /// </summary>
    readonly record struct Listing(IReadOnlyList<string> Outputs, string? Default, IReadOnlyList<string> Inputs);

    /// <summary>
    /// The listing being made on a worker thread (<see cref="KeepConnected"/>); null between checks. One at a time: OpenAL keeps each list in one
    /// place and overwrites it with the next.
    /// </summary>
    Task<Listing>? _listing;

    /// <summary>
    /// The <see cref="Environment.TickCount64"/> of the next device check.
    /// </summary>
    long _nextReconnectCheck;
    /// <summary>
    /// Whether the lost device has been reported and not reopened since, so a device that stays lost is reported once.
    /// </summary>
    bool _reportedDisconnect;
    /// <summary>
    /// The system default output as of the last open or reopen; a different one later means the user (or Windows) switched the default.
    /// </summary>
    string? _defaultName;

    /// <summary>
    /// The output's name as OpenAL reports it ("OpenAL Soft on Speakers (...)"); "default" when it reports none.
    /// </summary>
    public string DeviceName { get; private set; } = "default";

    /// <summary>
    /// The outputs there are, by the names <see cref="UseDevice"/> takes, as of the last check (every <see cref="ReconnectCheckMs"/>); empty when
    /// OpenAL cannot list them.
    /// </summary>
    public IReadOnlyList<string> Devices => _devices;

    /// <summary>
    /// The capture (microphone) inputs there are, as of the last check (every <see cref="ReconnectCheckMs"/>); empty when OpenAL cannot list them.
    /// </summary>
    public IReadOnlyList<string> InputDevices => _inputDevices;

    /// <summary>
    /// Plays on the output <paramref name="deviceName"/> from <see cref="Devices"/> (null: the system default, followed when it changes); the feeding
    /// thread moves the device on its next pass.
    /// </summary>
    public void UseDevice(string? deviceName)
    {
        _wantedDevice = deviceName;
        _deviceRequested = true;
    }

    /// <summary>
    /// A lost device stays silent forever in OpenAL, and a device that merely stops being the default (a powered-off speaker still listed) keeps
    /// playing into nothing, so every <see cref="ReconnectCheckMs"/>, and at once after <see cref="UseDevice"/>, the device is checked. A worker
    /// lists the devices: Windows can take longer over it than the queued blocks last, and the sound broke off meanwhile (issue #3822).
    /// </summary>
    void KeepConnected()
    {
        if (_listing is null)
        {
            long now = Environment.TickCount64;
            if (!_deviceRequested && now < _nextReconnectCheck) return;

            _nextReconnectCheck = now + ReconnectCheckMs;
            _deviceRequested = false;
            _listing = Task.Run(List);
        }
        else if (_listing.IsCompleted)
        {
            var listed = _listing;
            _listing = null;
            if (listed.IsCompletedSuccessfully) FollowDevice(listed.Result, atStart: false);
        }
    }

    /// <summary>
    /// Asks OpenAL for the outputs, the default and (when enabled) the microphones: tens of milliseconds, so not on the feeding thread.
    /// </summary>
    Listing List()
    {
        lock (ListLock)
        {
            var outputs = ListDevices();
            var defaultName = ReadString(null, AlcDefaultAllDevicesSpecifier);
            var inputs = _enumerateInputs ? AudioCapture.ListDevices(_alc) : [];
            return new(outputs, defaultName, inputs);
        }
    }

    /// <summary>
    /// Moves the device (ALC_SOFT_reopen_device; the context, source and queue survive it) to the chosen output while it is listed, else to the
    /// system default: when it is lost, when that target differs from where it plays (a chosen output unplugged or back), or when the default it
    /// follows has changed, as <paramref name="listed"/> has them. <paramref name="atStart"/>: the first check, made before the
    /// feeding thread starts.
    /// </summary>
    void FollowDevice(in Listing listed, bool atStart)
    {
        _devices = listed.Outputs;
        _inputDevices = listed.Inputs;
        string? wanted = _wantedDevice;
        string? target = wanted is not null && _devices.Contains(wanted) ? wanted : null;
        string? defaultName = listed.Default;
        if (atStart) RecordOutput(null, defaultName);

        int connected = 1;
        _alc.GetContextProperty(_device, (GetContextInteger)AlcConnected, 1, &connected);
        bool defaultChanged = target is null && defaultName is not null && defaultName != _defaultName;
        if (connected != 0 && !defaultChanged && target == _openedOn) return;

        bool reopened = Reopen(target);
        if (reopened) RecordOutput(target, defaultName);
        ReportReopen(reopened);
    }

    /// <summary>
    /// Where the device plays now (<paramref name="chosen"/>, null for the default) and the default as of now.
    /// </summary>
    void RecordOutput(string? chosen, string? defaultName)
    {
        _openedOn = chosen;
        _defaultName = defaultName;
        DeviceName = ReadString(_device, AlcAllDevicesSpecifier) ?? "default";
    }

    /// <summary>
    /// Logs a reopen, or a lost device once until it is reopened.
    /// </summary>
    void ReportReopen(bool reopened)
    {
        if (reopened || !_reportedDisconnect)
            Console.Error.WriteLine(reopened ? $"audio     {_label} on {DeviceName}" : $"audio     {_label} device lost");
        _reportedDisconnect = !reopened;
    }

    /// <summary>
    /// The names of every output (UTF-8 strings one after another, ended by an empty one); empty without ALC_ENUMERATE_ALL_EXT.
    /// </summary>
    IReadOnlyList<string> ListDevices()
    {
        if (!_enumerates) return [];

        var names = new List<string>();
        byte* p = _getString(null, AlcAllDevicesSpecifier);
        while (p != null && *p != 0)
        {
            int length = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(p).Length;
            names.Add(Encoding.UTF8.GetString(p, length));
            p += length + 1;
        }

        return names;
    }

    /// <summary>
    /// One string of <c>alcGetString</c>; null when OpenAL reports none or cannot name the outputs.
    /// </summary>
    string? ReadString(Device* device, int name)
    {
        if (!_enumerates) return null;

        byte* p = _getString(device, name);
        return p == null ? null : Marshal.PtrToStringUTF8((nint)p);
    }

    /// <summary>
    /// Reopens the device on the output <paramref name="name"/>, null for the system default (<c>alcReopenDeviceSOFT</c>), with
    /// <see cref="ContextAttributes"/> again: without them the reopened device takes OpenAL Soft's own. False when the extension is missing or the
    /// reopen fails (the device then stays where it was).
    /// </summary>
    bool Reopen(string? name)
    {
        var reopen = (delegate* unmanaged[Cdecl]<Device*, byte*, int*, byte>)_alc.GetProcAddress(_device, "alcReopenDeviceSOFT");
        if (reopen == null) return false;

        // A null array pins as a null pointer: no name is the system default.
        var utf8 = name is null ? null : Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = utf8)
        fixed (int* attributes = ContextAttributes(_alc, _device))
            return reopen(_device, p, attributes) != 0;
    }

    #endregion
}