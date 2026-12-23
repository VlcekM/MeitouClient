using System.Diagnostics;
using System.Runtime.InteropServices;
using Silk.NET.GLFW;
using Silk.NET.Windowing;
using EngineKey = Meitou.Game.Host.Input.Key;
using SilkKey = Silk.NET.Input.Key;

namespace Meitou.Game.Host;

/// <summary>
/// The current keyboard layout's printable key names. GLFW's key tokens identify physical US keyboard positions; their names follow the
/// active layout. Keep the names separate from the engine's binding IDs and read GLFW only on the window thread.
/// </summary>
static unsafe class KeyboardLabels
{
    /// <summary>
    /// The API of a GLFW window, or null when the host has no GLFW window.
    /// </summary>
    static Glfw? s_glfw;

    /// <summary>
    /// <c>glfwGetKeyName</c> itself: its names are UTF-8, and Silk's own call reads them in the system's code page on Windows, which garbles every
    /// letter outside ASCII.
    /// </summary>
    static delegate* unmanaged[Cdecl]<int, int, byte*> s_getKeyName;

    /// <summary>
    /// The last complete snapshot of printable key names, safe to read without contacting the windowing library.
    /// </summary>
    static volatile IReadOnlyDictionary<EngineKey, string> s_names = new Dictionary<EngineKey, string>();

    /// <summary>
    /// The additional printable international key's name, if the layout exposes one. For display only, not a binding.
    /// </summary>
    internal static string? InternationalLabel { get; private set; }

    /// <summary>
    /// The timestamp at which the next layout refresh may run.
    /// </summary>
    static long s_nextRefresh;

    /// <summary>
    /// Reads the initial layout of a GLFW window; other window hosts keep the engine's default names.
    /// </summary>
    internal static void Connect(IWindow? window)
    {
        if (window?.Native?.Glfw is null) return;

        s_glfw ??= Glfw.GetApi();
        s_getKeyName = (delegate* unmanaged[Cdecl]<int, int, byte*>)s_glfw.Context.GetProcAddress("glfwGetKeyName");
        s_nextRefresh = 0;
        Refresh();
    }

    /// <summary>
    /// Picks up layout changes while settings are open or the keyboard is used, at most once per second.
    /// </summary>
    internal static void Refresh()
    {
        if (s_glfw is not { } api) return;
        long now = Stopwatch.GetTimestamp();
        if (now < s_nextRefresh) return;

        s_nextRefresh = now + Stopwatch.Frequency;
        var names = new Dictionary<EngineKey, string>();
        foreach (var key in Enum.GetValues<SilkKey>())
        {
            // These are the printable GLFW tokens in Silk's enum, excluding the space bar and the separately labelled keypad.
            if (key is < SilkKey.Apostrophe or > SilkKey.GraveAccent || KeyMap.Map(key) is not { } mapped) continue;

            if (ReadName(api, key) is { } name) names[mapped] = name;
        }

        s_names = names;
        InternationalLabel = ReadName(api, SilkKey.World2) ?? ReadName(api, SilkKey.World1);
    }

    /// <summary>
    /// The window library's printable label, or null when the current platform/layout has none for the token. A token without a
    /// scancode on this platform (World1 on Windows; which tokens lack one differs by platform) is skipped: GLFW raises "Invalid
    /// scancode -1" for its name, which Silk throws.
    /// </summary>
    static string? ReadName(Glfw api, SilkKey key)
    {
        if (api.GetKeyScancode((int)key) < 0) return null;

        string? name = Marshal.PtrToStringUTF8((nint)s_getKeyName((int)key, 0));
        return string.IsNullOrWhiteSpace(name) ? null : name.ToUpperInvariant();
    }

    /// <summary>
    /// The printable name of an engine key, or null to keep its ordinary display label.
    /// </summary>
    internal static string? Label(EngineKey key) => s_names.GetValueOrDefault(key);
}
