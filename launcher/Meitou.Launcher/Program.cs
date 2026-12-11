using Avalonia;

namespace Meitou.Launcher;

/// <summary>
/// The launcher's entry point.
/// </summary>
static class Program
{
    /// <summary>
    /// Runs Velopack's hooks, loads the native libraries and starts the Avalonia app; with <see cref="WorkshopSyncChild.Argument"/> it only
    /// does a Workshop sync, with <see cref="WorkshopSubscribeChild.Argument"/> it only subscribes to Workshop items and with
    /// <see cref="WorkshopSubscribeChild.UnsubscribeArgument"/> it only unsubscribes from them, all without a window.
    /// </summary>
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--macos-workshop-sync"] or [WorkshopSyncChild.Argument] or [WorkshopSyncChild.Argument, _])
        {
            WorkshopSyncChild.Run(args.Length == 2 ? args[1] : null);
            return;
        }

        if (args is [WorkshopSubscribeChild.Argument, _, _, ..])
        {
            WorkshopSubscribeChild.Run(args[1..], unsubscribe: false);
            return;
        }

        if (args is [WorkshopSubscribeChild.UnsubscribeArgument, _, _, ..])
        {
            WorkshopSubscribeChild.Run(args[1..], unsubscribe: true);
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
