using Avalonia;
using Meitou.Steam;

namespace Meitou.Launcher;

/// <summary>
/// The launcher's entry point.
/// </summary>
static class Program
{
    /// <summary>
    /// Runs Velopack's hooks, loads the native libraries and starts the Avalonia app; with <see cref="WorkshopSyncChild.Argument"/> it only
    /// does a Workshop sync, with <see cref="WorkshopSubscribeProcess.Argument"/> it only subscribes to Workshop items, both without a window.
    /// </summary>
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is [WorkshopSyncChild.Argument])
        {
            WorkshopSyncChild.Run();
            return;
        }

        if (args is [WorkshopSubscribeProcess.Argument, _, _, ..])
        {
            WorkshopSubscribeProcess.RunChild(args[1..]);
            return;
        }

        // First: Velopack runs its install, update and uninstall hooks here and may exit (docs/launcher.md, "Self-update").
        Velopack.VelopackApp.Build().Run();
        NativeLibraries.Load();
        AppMenuEntry.Refresh();
        var x11 = new X11PlatformOptions { WmClass = AppMenuEntry.WindowClass };
        AppBuilder.Configure<App>().UsePlatformDetect().With(x11).LogToTrace().StartWithClassicDesktopLifetime(args);
    }
}
