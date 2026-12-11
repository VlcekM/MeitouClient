using System.Runtime.InteropServices;

namespace Meitou.Content;

/// <summary>
/// Replaces the running process by another program (<c>execv</c>) on Linux and macOS: the same process id and standard streams, none of the old
/// process's memory kept (docs/replication.md "Mod parity": the game that restarts to join a server with other mods).
/// </summary>
public static partial class ProcessExec
{
    /// <summary>
    /// <c>execv</c>: returns only when it failed.
    /// </summary>
    [LibraryImport("libc", EntryPoint = "execv")]
    private static partial int Execv(nint path, nint argv);

    /// <summary>
    /// Replaces this process by the program at <paramref name="path"/> with <paramref name="arguments"/> (the first is its own name). Does not return when
    /// it works; returns when it cannot (Windows has no such call; the program was not found or not executable), and the caller starts the program as a
    /// child then.
    /// </summary>
    public static void Replace(string path, IReadOnlyList<string> arguments)
    {
        if (OperatingSystem.IsWindows()) return;

        Console.Out.Flush();
        Console.Error.Flush();
        var strings = new List<nint> { Marshal.StringToCoTaskMemUTF8(path) };
        var argv = new List<nint>(arguments.Select(Marshal.StringToCoTaskMemUTF8)) { 0 };
        nint table = Marshal.AllocCoTaskMem(argv.Count * nint.Size);
        Marshal.Copy(argv.ToArray(), 0, table, argv.Count);
        try
        {
            Execv(strings[0], table);
        }
        finally
        {
            foreach (nint pointer in strings.Concat(argv.Where(p => p != 0)).Append(table)) Marshal.FreeCoTaskMem(pointer);
        }
    }
}
