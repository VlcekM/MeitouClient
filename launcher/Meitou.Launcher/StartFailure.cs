using System.Runtime.InteropServices;
using Meitou.Localisation;

namespace Meitou.Launcher;

/// <summary>
/// Says why the launcher closes when an error ends it (docs/launcher.md "Launcher errors"): without a console such an error leaves nothing to see,
/// above all one before the window opens.
/// </summary>
static partial class StartFailure
{
    /// <summary>
    /// The file with the last error, in <see cref="LauncherConfig.HomeDirectory"/>.
    /// </summary>
    const string FileName = "launcher-error.txt";

    /// <summary>
    /// The code Windows gives for a file an App Control policy such as Smart App Control refused (<c>ERROR_SYSTEM_INTEGRITY_POLICY_VIOLATION</c>).
    /// </summary>
    const int PolicyBlocked = 0x11C7;

    /// <summary>
    /// <c>MB_ICONERROR | MB_TOPMOST | MB_SETFOREGROUND</c>.
    /// </summary>
    const uint ErrorBox = 0x10 | 0x40000 | 0x10000;

    /// <summary>
    /// Reports every error nothing catches from now on.
    /// </summary>
    public static void Watch() => AppDomain.CurrentDomain.UnhandledException += (_, e) => Report(e.ExceptionObject);

    /// <summary>
    /// Writes <paramref name="error"/> to the error file and shows it in a message box (Windows).
    /// </summary>
    static void Report(object error)
    {
        string details = error.ToString() ?? "";
        ChooseLanguage();
        string text = IsPolicyBlock(error as Exception)
            ? LauncherText.Translate("Windows blocked one of the launcher's files, so the launcher has to close. Smart App Control stops programs "
                + "without a signature. To use the launcher, turn Smart App Control off in Windows Security, under App & browser control. On some "
                + "Windows versions it cannot be turned back on without reinstalling Windows.")
            : LauncherText.Translate("The launcher has to close because of an error: {1}", (error as Exception)?.GetBaseException().Message ?? details);
        if (Write(details) is { } path) text = string.Join("\n\n", text, path);

        Console.Error.WriteLine(text);
        if (OperatingSystem.IsWindows()) _ = MessageBoxW(0, text, "Meitou Launcher", ErrorBox);
    }

    /// <summary>
    /// The launcher's saved language, for an error before the window that chooses it opens.
    /// </summary>
    static void ChooseLanguage()
    {
        if (LauncherText.Code != GameLanguage.DefaultCode) return;

        try
        {
            LauncherText.Use(LauncherConfig.Load().Language, null);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);   // the first error is the one to report: this one only costs the translation
        }
    }

    /// <summary>
    /// Whether <paramref name="error"/> or an error inside it is Windows refusing a file under an App Control policy. The released launcher's
    /// runtime (Native AOT) gives a native library's load error only as Windows' own message, without the code.
    /// </summary>
    static bool IsPolicyBlock(Exception? error)
    {
        if (!OperatingSystem.IsWindows()) return false;

        string message = Marshal.GetPInvokeErrorMessage(PolicyBlocked).Trim();
        for (; error is not null; error = error.InnerException)
        {
            if (error.HResult == unchecked((int)0x80070000 | PolicyBlocked) || error.Message.Contains("0x800711C7", StringComparison.OrdinalIgnoreCase)
                || message.Length > 0 && error.Message.Contains(message, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Writes the error file, replacing the last one; its path, or null when it cannot be written.
    /// </summary>
    static string? Write(string details)
    {
        try
        {
            Directory.CreateDirectory(LauncherConfig.HomeDirectory);
            string path = Path.Combine(LauncherConfig.HomeDirectory, FileName);
            var version = typeof(StartFailure).Assembly.GetName().Version;
            string stamp = string.Join(' ', DateTime.Now.ToString("s"), version, RuntimeInformation.OSDescription);
            File.WriteAllLines(path, [stamp, details]);

            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Windows' message box.
    /// </summary>
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint window, string text, string caption, uint type);
}
