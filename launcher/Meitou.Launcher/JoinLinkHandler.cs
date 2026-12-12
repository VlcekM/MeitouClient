using System.Diagnostics;
using Meitou.Content;
using Meitou.Desktop;

namespace Meitou.Launcher;

/// <summary>
/// The launcher as the handler of <c>meitou://</c> links (docs/replication.md "## Steam"): a click on an invite link in a browser or a chat starts the
/// launcher with the link as its argument, and the launcher starts the game on it. Registered per user, only when the player asks: on Windows under
/// <c>HKEY_CURRENT_USER\Software\Classes\meitou</c>, on Linux as a desktop entry that handles <c>x-scheme-handler/meitou</c>. macOS takes the scheme from the
/// app bundle's <c>Info.plist</c>, which the packaging makes, so nothing is registered there.
/// </summary>
static class JoinLinkHandler
{
    /// <summary>
    /// The URL scheme.
    /// </summary>
    const string Scheme = "meitou";

    /// <summary>
    /// The Linux desktop entry's id (its file name without <c>.desktop</c>).
    /// </summary>
    const string DesktopId = "wiki.kenshi.meitou.join";

    /// <summary>
    /// The MIME type a desktop entry names to handle the scheme.
    /// </summary>
    const string MimeType = "x-scheme-handler/" + Scheme;

    /// <summary>
    /// Whether the launcher can be the handler here: Windows, or Linux with a user applications folder, and a launcher executable to run.
    /// </summary>
    public static bool IsAvailable => Executable() is not null && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && EntryPath() is not null);

    /// <summary>
    /// Whether this launcher is the registered handler.
    /// </summary>
    public static bool IsRegistered => Executable() is { } exe && (OperatingSystem.IsWindows() ? WindowsIsCurrent(exe) : LinuxEntryIsCurrent(exe));

    /// <summary>
    /// Makes this launcher the handler. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot write the registration.
    /// </summary>
    public static void Register()
    {
        if (Executable() is not { } exe) return;

        if (OperatingSystem.IsWindows()) RegisterWindows(exe);
        else if (OperatingSystem.IsLinux()) RegisterLinux(exe);
    }

    /// <summary>
    /// Takes the registration away (what <see cref="Register"/> wrote, nothing else). Throws as <see cref="Register"/> does.
    /// </summary>
    public static void Unregister()
    {
        if (OperatingSystem.IsWindows()) UnregisterWindows();
        else if (OperatingSystem.IsLinux()) UnregisterLinux();
    }

    /// <summary>
    /// The launcher to run for a link: the AppImage on Linux, else this process's executable (not the <c>dotnet</c> host a development run goes through).
    /// </summary>
    static string? Executable()
    {
        string? appImage = Environment.GetEnvironmentVariable("APPIMAGE");
        if (OperatingSystem.IsLinux() && appImage is not null && Path.IsPathFullyQualified(appImage) && File.Exists(appImage)) return appImage;

        string? path = Environment.ProcessPath;
        bool isHost = path is not null && Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        return path is not null && !isHost && Path.IsPathFullyQualified(path) ? path : null;
    }

    #region Windows

    /// <summary>
    /// The registry key of the scheme under the user's classes.
    /// </summary>
    const string WindowsKey = @"Software\Classes\" + Scheme;

    /// <summary>
    /// The command the registry runs for a link: the launcher and the link as its one argument.
    /// </summary>
    static string WindowsCommandFor(string exe) => $"\"{exe}\" \"%1\"";

    /// <summary>
    /// Whether the registry runs <paramref name="exe"/> for a link.
    /// </summary>
    static bool WindowsIsCurrent(string exe) => WindowsCommand() == WindowsCommandFor(exe);

    /// <summary>
    /// The command the registry holds now; null when the scheme is not registered.
    /// </summary>
    static string? WindowsCommand() => OperatingSystem.IsWindows()
        ? Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\" + WindowsKey + @"\shell\open\command", "", null) as string
        : null;

    /// <summary>
    /// Writes the three keys Windows needs for a URL protocol.
    /// </summary>
    static void RegisterWindows(string exe)
    {
        if (!OperatingSystem.IsWindows()) return;

        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(WindowsKey);
        key.SetValue("", "URL:Meitou join link");
        key.SetValue("URL Protocol", "");
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue("", WindowsCommandFor(exe));
    }

    /// <summary>
    /// Deletes the scheme's keys.
    /// </summary>
    static void UnregisterWindows()
    {
        if (OperatingSystem.IsWindows()) Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(WindowsKey, throwOnMissingSubKey: false);
    }

    #endregion

    #region Linux

    /// <summary>
    /// The entry's path in the user's applications folder; null without one.
    /// </summary>
    static string? EntryPath() => XdgDesktopEntry.ApplicationsDirectory() is { } folder ? Path.Combine(folder, DesktopId + ".desktop") : null;

    /// <summary>
    /// The entry's text: hidden from menus, run with the link (<c>%u</c>) as its argument.
    /// </summary>
    static string LinuxEntry(string exe)
    {
        string exec = XdgDesktopEntry.QuoteArgument(exe);
        string mime = $"MimeType={MimeType};";
        return "[Desktop Entry]\nType=Application\nName=Meitou join link\nNoDisplay=true\n" + $"Exec={exec}" + $" %u\n{mime}\n";
    }

    /// <summary>
    /// Whether the entry exists and runs <paramref name="exe"/>.
    /// </summary>
    static bool LinuxEntryIsCurrent(string exe) => EntryPath() is { } path && File.Exists(path) && File.ReadAllText(path) == LinuxEntry(exe);

    /// <summary>
    /// Writes the entry and makes it the default handler of the scheme (<c>xdg-mime default</c>, which records it in the user's <c>mimeapps.list</c>).
    /// </summary>
    static void RegisterLinux(string exe)
    {
        if (EntryPath() is not { } path) return;

        XdgDesktopEntry.WriteEntry(path, LinuxEntry(exe));
        RunTool("xdg-mime", "default", DesktopId + ".desktop", MimeType);
    }

    /// <summary>
    /// Deletes the entry and the line of the user's <c>mimeapps.list</c> that named it.
    /// </summary>
    static void UnregisterLinux()
    {
        if (EntryPath() is { } path) File.Delete(path);

        RemoveDefault(Path.Combine(ConfigHome(), "mimeapps.list"));
    }

    /// <summary>
    /// Removes the <c>x-scheme-handler/meitou=...</c> line that names this entry from the file at <paramref name="mimeApps"/>; other lines stay.
    /// </summary>
    static void RemoveDefault(string mimeApps)
    {
        if (!File.Exists(mimeApps)) return;

        string[] lines = File.ReadAllLines(mimeApps);
        string[] kept = [.. lines.Where(line => line.Trim() != $"{MimeType}={DesktopId}.desktop")];
        if (kept.Length != lines.Length) AtomicFile.WriteAllText(mimeApps, string.Join('\n', kept) + "\n");
    }

    /// <summary>
    /// The user's config folder (<c>$XDG_CONFIG_HOME</c>, else <c>~/.config</c>).
    /// </summary>
    static string ConfigHome()
    {
        string? configured = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return configured is not null && Path.IsPathFullyQualified(configured)
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
    }

    /// <summary>
    /// Runs <paramref name="tool"/> with <paramref name="arguments"/> and waits; an <see cref="IOException"/> when it is missing or fails.
    /// </summary>
    static void RunTool(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(start) ?? throw new IOException($"{tool} did not start");
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException($"{tool} failed: {process.StandardError.ReadToEnd().Trim()}");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new IOException($"{tool} is not available: {e.Message}", e);
        }
    }

    #endregion
}
