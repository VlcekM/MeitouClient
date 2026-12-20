using System.Runtime.InteropServices;

namespace Meitou.Audio;

/// <summary>
/// What OpenAL Soft needs done before its first call, in the game and in the launcher (docs/audio.md, "Output device").
/// </summary>
public static class OpenAlBackend
{
    /// <summary>
    /// PulseAudio's client library, by the name OpenAL Soft's backend asks the loader for.
    /// </summary>
    const string PulseLibrary = "libpulse.so.0";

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
