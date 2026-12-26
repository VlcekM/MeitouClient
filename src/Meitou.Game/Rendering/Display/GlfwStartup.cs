using Silk.NET.GLFW;
#if MEITOU_METAL
using SharpMetal.ObjectiveCCore;
#endif

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// What must be set on macOS before GLFW, and AppKit with it, starts (before the first window).
/// </summary>
static class GlfwStartup
{
    /// <summary>
    /// Sets it, whichever renderer makes the window. Does nothing off macOS and once GLFW has started.
    /// </summary>
    public static void Prepare()
    {
        if (!OperatingSystem.IsMacOS() || GlfwProvider.GLFW.IsValueCreated) return;

        KeepWorkingDirectory();
#if MEITOU_METAL
        IgnoreSavedWindows();
#endif
    }

    /// <summary>
    /// Keeps the working directory: GLFW's start otherwise changes it to <c>Contents/Resources</c> when the program runs from an app bundle
    /// (GLFW_COCOA_CHDIR_RESOURCES, on by default), and the game's settings and saves are found from the working directory the launcher gives it
    /// (docs/macos-port.md "App bundle").
    /// </summary>
    static void KeepWorkingDirectory() => GlfwProvider.UninitializedGLFW.Value.InitHint(InitHint.CocoaChdirResources, false);

#if MEITOU_METAL
    /// <summary>
    /// Keeps macOS from asking, at the first start after a crash, whether to reopen the windows: the question holds the start until it is answered,
    /// and GLFW's windows are never restored (docs/macos-port.md "App bundle"). Set for this run only, nothing is saved.
    /// </summary>
    static void IgnoreSavedWindows()
    {
        nint text = ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("NSString"), "stringWithUTF8String:",
            "{ ApplePersistenceIgnoreState = YES; }");
        nint defaults = ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("NSUserDefaults"), "standardUserDefaults");
        ObjectiveC.objc_msgSend(defaults, "registerDefaults:", ObjectiveC.IntPtr_objc_msgSend(text, "propertyList"));
    }
#endif
}
