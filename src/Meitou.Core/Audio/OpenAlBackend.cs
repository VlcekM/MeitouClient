using System.Runtime.InteropServices;

namespace Meitou.Audio;

/// <summary>
/// What the game and the launcher both do with OpenAL Soft: what it needs before its first call and how its context is made (docs/audio.md,
/// "Output device").
/// </summary>
public static class OpenAlBackend
{
    /// <summary>
    /// PulseAudio's client library, by the name OpenAL Soft's backend asks the loader for.
    /// </summary>
    const string PulseLibrary = "libpulse.so.0";

    /// <summary>
    /// The device extension that has the HRTF context attribute (<see cref="FinishedMixAttributes"/>).
    /// </summary>
    public const string HrtfExtension = "ALC_SOFT_HRTF";

    /// <summary>
    /// ALC_HRTF_SOFT set to ALC_FALSE, then the list's end.
    /// </summary>
    static readonly int[] NoHrtf = [0x1992, 0, 0];

    /// <summary>
    /// The attributes of a context that plays finished audio, for <c>alcCreateContext</c> and again for every <c>alcReopenDeviceSOFT</c>: HRTF off.
    /// Left to itself OpenAL Soft turns it on for a device reported as headphones and filters the finished mix as two virtual speakers, which
    /// sounds muffled. Null (no attributes) for a device without <see cref="HrtfExtension"/>.
    /// </summary>
    public static int[]? FinishedMixAttributes(bool hasHrtfExtension) => hasHrtfExtension ? NoHrtf : null;

    /// <summary>
    /// On Linux, loads PulseAudio's client library, when there is one, before OpenAL Soft does at its first call. OpenAL Soft drops a backend
    /// whose library leaves a loader error behind, also when the load worked, and libpulse brings in libsystemd, whose start-up code leaves
    /// one (it looks up libc functions that may be missing). Loaded here first, nothing starts up inside OpenAL Soft's own load. The library
    /// stays loaded, as OpenAL Soft keeps it.
    /// </summary>
    public static void Preload()
    {
        if (OperatingSystem.IsLinux()) NativeLibrary.TryLoad(PulseLibrary, out _);
    }
}
