using System.Reflection.PortableExecutable;

namespace Meitou.Launcher;

/// <summary>
/// What a game that stopped with an error can be told about: whether it got as far as its log, and whether .NET refused to start it.
/// </summary>
static class GameExit
{
    /// <summary>
    /// <c>COR_E_EXECUTIONENGINE</c>: .NET stopped itself. Before the game's own first line it does so for an executable marked for
    /// hardware-enforced stack protection (CET) on a processor that has it, when Windows lacks the updates .NET needs for it. .NET says so only in
    /// a console, which the game has none of.
    /// </summary>
    const int RuntimeStopped = unchecked((int)0x80131506);

    /// <summary>
    /// <c>IMAGE_DEBUG_TYPE_EX_DLLCHARACTERISTICS</c>: the debug directory entry that holds an executable's extended flags.
    /// </summary>
    const int ExtendedFlags = 20;

    /// <summary>
    /// <c>IMAGE_DLLCHARACTERISTICS_EX_CET_COMPAT</c>: the extended flag that asks for hardware-enforced stack protection.
    /// </summary>
    const int StackProtection = 1;

    /// <summary>
    /// What the player can do about <see cref="WindowsLacksUpdate"/>.
    /// </summary>
    public static string WindowsAdvice => LauncherText.Translate("This version of Meitou needs a Windows update that seems to be missing. "
        + "Install a newer version of Meitou, or install every update Windows offers and restart the computer.");

    /// <summary>
    /// The last-write timestamp of <paramref name="log"/> (UTC), or null when it does not exist yet. Recorded before starting the game so
    /// <see cref="WroteLog"/> does not compare a coarse filesystem timestamp against <see cref="DateTime.UtcNow"/>.
    /// </summary>
    public static DateTime? LogWriteTime(string log) => File.Exists(log) ? File.GetLastWriteTimeUtc(log) : null;

    /// <summary>
    /// Whether the game wrote to <paramref name="log"/> since <paramref name="before"/>: a log.txt is kept across runs, so one that is there may
    /// be an older run's.
    /// </summary>
    public static bool WroteLog(string log, DateTime? before) => File.Exists(log) && File.GetLastWriteTimeUtc(log) != before;

    /// <summary>
    /// Whether a run of <paramref name="exe"/> that ended with <paramref name="code"/> before it wrote a log was most likely refused by .NET for a
    /// missing Windows update: only an executable marked for stack protection is, and newer versions are not marked (Directory.Build.props).
    /// </summary>
    public static bool WindowsLacksUpdate(int code, string exe) =>
        OperatingSystem.IsWindows() && code == RuntimeStopped && MarkedForStackProtection(exe);

    /// <summary>
    /// Whether <paramref name="exe"/> carries the <see cref="StackProtection"/> flag; false for a file that cannot be read.
    /// </summary>
    static bool MarkedForStackProtection(string exe)
    {
        try
        {
            using var stream = File.OpenRead(exe);
            using var pe = new PEReader(stream);
            foreach (var entry in pe.ReadDebugDirectory())
            {
                if ((int)entry.Type != ExtendedFlags || entry.DataPointer <= 0 || entry.DataSize == 0) continue;

                stream.Position = entry.DataPointer;
                return stream.ReadByte() is var flags and >= 0 && (flags & StackProtection) != 0;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
        }

        return false;
    }
}
