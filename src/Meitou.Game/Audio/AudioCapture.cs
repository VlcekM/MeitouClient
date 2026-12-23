using System.Runtime.InteropServices;
using System.Text;
using Meitou.Audio;
using Silk.NET.OpenAL;

namespace Meitou.Game.Audio;

/// <summary>
/// Microphone capture through OpenAL Soft (<c>ALC_EXT_CAPTURE</c>, OpenAL 1.1 core): enumerates input devices and captures 16-bit mono PCM
/// frames for proximity voice chat. Only used when audio is active; never loads OpenAL in headless or <c>--no-audio</c> runs.
/// </summary>
public sealed unsafe class AudioCapture : IDisposable
{
    #region OpenAL constants and pointers

    /// <summary>
    /// OpenAL capture specifier for all input devices (<c>ALC_CAPTURE_DEVICE_SPECIFIER</c>).
    /// </summary>
    const int AlcCaptureDeviceSpecifier = 0x310;

    /// <summary>
    /// OpenAL capture specifier for the system default input device (<c>ALC_CAPTURE_DEFAULT_DEVICE_SPECIFIER</c>).
    /// </summary>
    const int AlcCaptureDefaultDeviceSpecifier = 0x311;

    /// <summary>
    /// OpenAL integer parameter returning captured samples waiting to be read (<c>ALC_CAPTURE_SAMPLES</c>).
    /// </summary>
    const int AlcCaptureSamples = 0x312;

    /// <summary>
    /// OpenAL 16-bit signed mono sample format (<c>AL_FORMAT_MONO16</c>).
    /// </summary>
    const int AlFormatMono16 = 0x1101;

    /// <summary>
    /// OpenAL context API handle used to resolve capture entry points.
    /// </summary>
    readonly ALContext _alc;

    /// <summary>
    /// Unmanaged <c>alcCaptureOpenDevice</c>.
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<byte*, uint, int, int, Device*> _openDevice;

    /// <summary>
    /// Unmanaged <c>alcCaptureCloseDevice</c>.
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<Device*, byte> _closeDevice;

    /// <summary>
    /// Unmanaged <c>alcCaptureStart</c>.
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<Device*, void> _start;

    /// <summary>
    /// Unmanaged <c>alcCaptureStop</c>.
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<Device*, void> _stop;

    /// <summary>
    /// Unmanaged <c>alcCaptureSamples</c>.
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<Device*, void*, int, void> _samples;

    /// <summary>
    /// Unmanaged <c>alcGetIntegerv</c>.
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<Device*, int, int, int*, void> _getIntegerv;

    /// <summary>
    /// Unmanaged <c>alcGetString</c>.
    /// </summary>
    readonly delegate* unmanaged[Cdecl]<Device*, int, byte*> _getString;

    /// <summary>
    /// Open capture device handle; null while closed.
    /// </summary>
    Device* _device;

    /// <summary>
    /// Whether capture is currently started on <see cref="_device"/>.
    /// </summary>
    bool _capturing;

    /// <summary>
    /// Whether this instance has been disposed.
    /// </summary>
    bool _disposed;

    /// <summary>
    /// Capture sample rate in Hz.
    /// </summary>
    public int SampleRate { get; }

    /// <summary>
    /// Name of the currently open capture device, or null while closed.
    /// </summary>
    public string? OpenedDeviceName { get; private set; }

    /// <summary>
    /// Whether a capture device is currently open.
    /// </summary>
    public bool IsOpen => _device != null;

    /// <summary>
    /// Whether capture is currently running on the open device.
    /// </summary>
    public bool IsCapturing => _capturing;

    /// <summary>
    /// Creates an inactive capture wrapper bound to OpenAL Soft's capture exports at <paramref name="sampleRate"/> Hz.
    /// </summary>
    AudioCapture(ALContext alc, int sampleRate,
        delegate* unmanaged[Cdecl]<byte*, uint, int, int, Device*> openDevice,
        delegate* unmanaged[Cdecl]<Device*, byte> closeDevice,
        delegate* unmanaged[Cdecl]<Device*, void> start,
        delegate* unmanaged[Cdecl]<Device*, void> stop,
        delegate* unmanaged[Cdecl]<Device*, void*, int, void> samples,
        delegate* unmanaged[Cdecl]<Device*, int, int, int*, void> getIntegerv,
        delegate* unmanaged[Cdecl]<Device*, int, byte*> getString)
    {
        _alc = alc;
        SampleRate = sampleRate;
        _openDevice = openDevice;
        _closeDevice = closeDevice;
        _start = start;
        _stop = stop;
        _samples = samples;
        _getIntegerv = getIntegerv;
        _getString = getString;
    }

    #endregion

    #region Factory and device enumeration

    /// <summary>
    /// Resolves OpenAL Soft's capture entry points; returns null with <paramref name="error"/> when unavailable.
    /// </summary>
    public static AudioCapture? TryCreate(int sampleRate, out string? error)
    {
        error = null;
        try
        {
            OpenAlBackend.Preload();
            var alc = ALContext.GetApi(soft: true);
            var openDevice = (delegate* unmanaged[Cdecl]<byte*, uint, int, int, Device*>)alc.GetProcAddress(null, "alcCaptureOpenDevice");
            var closeDevice = (delegate* unmanaged[Cdecl]<Device*, byte>)alc.GetProcAddress(null, "alcCaptureCloseDevice");
            var start = (delegate* unmanaged[Cdecl]<Device*, void>)alc.GetProcAddress(null, "alcCaptureStart");
            var stop = (delegate* unmanaged[Cdecl]<Device*, void>)alc.GetProcAddress(null, "alcCaptureStop");
            var samples = (delegate* unmanaged[Cdecl]<Device*, void*, int, void>)alc.GetProcAddress(null, "alcCaptureSamples");
            var getIntegerv = (delegate* unmanaged[Cdecl]<Device*, int, int, int*, void>)alc.GetProcAddress(null, "alcGetIntegerv");
            var getString = (delegate* unmanaged[Cdecl]<Device*, int, byte*>)alc.GetProcAddress(null, "alcGetString");

            if (openDevice == null || closeDevice == null || start == null || stop == null || samples == null || getIntegerv == null)
            {
                alc.Dispose();
                error = "OpenAL capture extension not available";
                return null;
            }

            return new AudioCapture(alc, sampleRate, openDevice, closeDevice, start, stop, samples, getIntegerv, getString);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or FileNotFoundException or InvalidOperationException)
        {
            error = $"OpenAL capture could not be loaded: {e.Message}";
            return null;
        }
    }

    /// <summary>
    /// Lists all available capture device names reported by OpenAL Soft.
    /// </summary>
    public static IReadOnlyList<string> ListDevices(ALContext alc)
    {
        var getString = (delegate* unmanaged[Cdecl]<Device*, int, byte*>)alc.GetProcAddress(null, "alcGetString");
        if (getString == null) return [];

        return ParseDeviceList(getString(null, AlcCaptureDeviceSpecifier));
    }

    /// <summary>
    /// Lists all available capture device names reported by this instance's OpenAL Soft handle.
    /// </summary>
    public IReadOnlyList<string> ListDevices() => _disposed || _getString == null ? [] : ParseDeviceList(_getString(null, AlcCaptureDeviceSpecifier));

    /// <summary>
    /// Parses OpenAL's double-null-terminated UTF-8 device name list.
    /// </summary>
    static IReadOnlyList<string> ParseDeviceList(byte* p)
    {
        var names = new List<string>();
        while (p != null && *p != 0)
        {
            int length = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(p).Length;
            names.Add(Encoding.UTF8.GetString(p, length));
            p += length + 1;
        }

        return names;
    }

    /// <summary>
    /// Reads a single UTF-8 string from <c>alcGetString</c>.
    /// </summary>
    string? ReadString(Device* device, int param)
    {
        if (_getString == null) return null;

        byte* p = _getString(device, param);
        return p == null ? null : Marshal.PtrToStringUTF8((nint)p);
    }

    #endregion

    #region Capture lifecycle

    /// <summary>
    /// Opens <paramref name="deviceName"/> (null: system default) with a 0.5-second internal ring buffer; returns false on failure.
    /// </summary>
    public bool Open(string? deviceName)
    {
        if (_disposed) return false;

        Close();
        int bufferSamples = Math.Max(SampleRate / 2, 4800);
        if (string.IsNullOrEmpty(deviceName))
        {
            _device = _openDevice(null, (uint)SampleRate, AlFormatMono16, bufferSamples);
        }
        else
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(deviceName + "\0");
            fixed (byte* name = utf8) _device = _openDevice(name, (uint)SampleRate, AlFormatMono16, bufferSamples);
        }

        if (_device == null && !string.IsNullOrEmpty(deviceName))
            _device = _openDevice(null, (uint)SampleRate, AlFormatMono16, bufferSamples);

        if (_device == null) return false;

        OpenedDeviceName = ReadString(_device, AlcCaptureDeviceSpecifier) ?? ReadString(null, AlcCaptureDefaultDeviceSpecifier) ?? "default";
        return true;
    }

    /// <summary>
    /// Starts capturing audio into OpenAL's ring buffer.
    /// </summary>
    public void Start()
    {
        if (_device == null || _capturing) return;

        _start(_device);
        _capturing = true;
    }

    /// <summary>
    /// Stops capturing audio and discards any buffered samples.
    /// </summary>
    public void Stop()
    {
        if (_device == null || !_capturing) return;

        _stop(_device);
        _capturing = false;
        Drain();
    }

    /// <summary>
    /// Number of mono 16-bit samples currently buffered and ready to read.
    /// </summary>
    public int AvailableSamples()
    {
        if (_device == null) return 0;

        int available = 0;
        _getIntegerv(_device, AlcCaptureSamples, 1, &available);
        return Math.Max(0, available);
    }

    /// <summary>
    /// Reads exactly <paramref name="destination"/>.Length samples when enough are available; returns false if fewer are ready.
    /// </summary>
    public bool TryRead(Span<short> destination)
    {
        if (_device == null || !_capturing || destination.Length == 0) return false;
        if (AvailableSamples() < destination.Length) return false;

        fixed (short* p = destination) _samples(_device, p, destination.Length);
        return true;
    }

    /// <summary>
    /// Discards any samples currently sitting in OpenAL's capture ring buffer.
    /// </summary>
    public void Drain()
    {
        if (_device == null) return;

        int available = AvailableSamples();
        if (available <= 0) return;

        short[] discard = new short[Math.Min(available, SampleRate)];
        while (available > 0)
        {
            int take = Math.Min(available, discard.Length);
            fixed (short* p = discard) _samples(_device, p, take);
            available -= take;
        }
    }

    /// <summary>
    /// Stops and closes the active capture device, keeping the OpenAL handle usable for a later <see cref="Open"/>.
    /// </summary>
    public void Close()
    {
        if (_device == null) return;

        if (_capturing)
        {
            _stop(_device);
            _capturing = false;
        }

        _closeDevice(_device);
        _device = null;
        OpenedDeviceName = null;
    }

    /// <summary>
    /// Closes any open capture device and releases the OpenAL context handle.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;

        Close();
        _disposed = true;
        _alc.Dispose();
    }

    #endregion
}
