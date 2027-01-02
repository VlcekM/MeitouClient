using Meitou.Game.Host;

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// The Monitor setting's monitor, known by its name as well as its number. The order the monitors are listed in (<see cref="GlfwMonitors"/>) is the
/// one the desktop announced them in, which on Linux changes when one wakes later than another or is plugged in again, so a number alone named
/// another monitor at the next start (#4848).
/// </summary>
static class RememberedMonitor
{
    /// <summary>
    /// The number now of the monitor <paramref name="config"/> names, in the list <paramref name="names"/>; null: automatic, as for one not
    /// connected. A number set without its name (the launcher's, an older file's) is taken as it is. On Wayland, where a window's own monitor cannot
    /// be asked and the first listed one stood for it, Automatic is the monitor it was the last time (engine choice). Of several with the name, the
    /// first when none is at the number.
    /// </summary>
    public static int? Find(UserConfig config, IReadOnlyList<string> names, bool wayland)
    {
        int number = config.Monitor;
        if (number <= 0 && !wayland) return null;
        if (config.MonitorName is not { } name || config.MonitorNamed != number) return number > 0 ? number : null;
        if (number > 0 && number <= names.Count && names[number - 1] == name) return number;   // two monitors can have one name

        for (int i = 0; i < names.Count; i++)
            if (names[i] == name) return i + 1;

        return null;
    }

    /// <summary>
    /// Keeps the name of the monitor a start goes to with the setting, and the number it has now. One not connected keeps what is saved, so the
    /// game goes back to it when it is there again; so does one whose name another monitor shares, unless it is still at its number.
    /// </summary>
    public static void Keep(UserConfig config, IReadOnlyList<string> names, bool wayland)
    {
        int? found = Find(config, names, wayland);
        if (config.Monitor > 0)
        {
            if (found is { } number && number <= names.Count && (number == config.Monitor || names.Count(n => n == names[number - 1]) == 1))
                Choose(config, number, names);
        }
        else if (wayland && names.Count > 0 && (config.MonitorName is null || config.MonitorNamed != 0))
        {
            (config.MonitorName, config.MonitorNamed) = (names[0], 0);
        }
    }

    /// <summary>
    /// Sets the setting to monitor <paramref name="number"/> of <paramref name="names"/>, 0 for Automatic.
    /// </summary>
    public static void Choose(UserConfig config, int number, IReadOnlyList<string> names) =>
        (config.Monitor, config.MonitorNamed, config.MonitorName) = (number, number, number > 0 && number <= names.Count ? names[number - 1] : null);
}
