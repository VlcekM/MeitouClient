using System.Collections;
using System.Runtime.InteropServices;

namespace Meitou.Content;

/// <summary>
/// Replaces the running process by another program (<c>execve</c>) on Linux and macOS: the same process id and standard streams, none of the old
/// process's memory kept (docs/replication.md "Mod parity": the game that restarts to join a server with other mods).
/// </summary>
public static partial class ProcessExec
{
    /// <summary>
    /// <c>execve</c>: returns only when it failed.
    /// </summary>
    [LibraryImport("libc", EntryPoint = "execve")]
    private static partial int Execve(nint path, nint argv, nint envp);

    /// <summary>
    /// Replaces this process by the program at <paramref name="path"/> with <paramref name="arguments"/> (the first is its own name) and this process's
    /// environment as .NET has it: a variable set with <see cref="Environment.SetEnvironmentVariable(string, string)"/> is not in the C library's
    /// environment, which <c>execv</c> would pass. Does not return when it works; returns when it cannot (Windows has no such call; the program was not
    /// found or not executable), and the caller starts the program as a child then.
    /// </summary>
    public static void Replace(string path, IReadOnlyList<string> arguments)
    {
        if (OperatingSystem.IsWindows()) return;

        Console.Out.Flush();
        Console.Error.Flush();
        nint file = Marshal.StringToCoTaskMemUTF8(path);
        var (argv, argStrings) = NullTerminated(arguments);
        var (envp, envStrings) = NullTerminated(EnvironmentEntries());
        try
        {
            Execve(file, argv, envp);
        }
        finally
        {
            foreach (nint pointer in argStrings.Concat(envStrings).Append(argv).Append(envp).Append(file)) Marshal.FreeCoTaskMem(pointer);
        }
    }

    /// <summary>
    /// This process's environment as <c>name=value</c> entries.
    /// </summary>
    static IEnumerable<string> EnvironmentEntries() =>
        Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(e => $"{e.Key}={e.Value}");

    /// <summary>
    /// A C table of <paramref name="texts"/> as UTF-8 strings, ended by a null pointer, and the strings to free with it.
    /// </summary>
    static (nint Table, List<nint> Strings) NullTerminated(IEnumerable<string> texts)
    {
        var strings = texts.Select(Marshal.StringToCoTaskMemUTF8).ToList();
        nint table = Marshal.AllocCoTaskMem((strings.Count + 1) * nint.Size);
        Marshal.Copy(strings.Append(0).ToArray(), 0, table, strings.Count + 1);
        return (table, strings);
    }
}
