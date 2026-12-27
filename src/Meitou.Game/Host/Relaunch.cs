using System.Diagnostics;
using Meitou.Content;
using Meitou.Join;
using Meitou.Steam;

namespace Meitou.Game.Host;

/// <summary>
/// Starts the game again with other arguments once this run has ended (docs/replication.md "Mod parity"): a client whose mods must change to join a
/// server needs a clean process, since code mods load into it for good. The new process gets this one's arguments with the session's <c>--mods-cfg</c>,
/// the join (<see cref="JoinOptions"/>) and <c>--player-id</c> put in place of any given.
/// </summary>
static class Relaunch
{
    /// <summary>
    /// The options a relaunch replaces, each followed by its value (an invite link, which has none, is replaced too).
    /// </summary>
    static readonly string[] Replaced =
        ["--mods-cfg", "--connect", "--transport", JoinParser.ConnectSwitch, JoinParser.ConnectLobbySwitch, "--player-id", "--title-notice"];

    /// <summary>
    /// The environment variable that carries the server password the player typed over the restart of a mod switch (not a command line argument, which
    /// <c>log.txt</c> records and other processes can read).
    /// </summary>
    internal const string JoinPasswordVariable = "MEITOU_JOIN_PASSWORD";

    /// <summary>
    /// This process's command-line arguments.
    /// </summary>
    static string[] s_arguments = [];

    /// <summary>
    /// The arguments of the process to start after this one ends; null for none.
    /// </summary>
    static string[]? s_pending;

    /// <summary>
    /// The runtime settings of a server and their values. The client disables tiering for frame pacing, where a server can specialize hot
    /// simulation code after warmup, and collects at 16 MB a heap for short pauses, where a server gains more from half the collections (32 MB,
    /// hexadecimal; docs/engine.md "GC").
    /// </summary>
    static readonly (string Name, string Value)[] ServerSettings =
        [("TieredCompilation", "1"), ("TieredPGO", "1"), ("GCgen0MaxBudget", "0x2000000")];

    /// <summary>
    /// Supplies server defaults before the runtime starts, respecting explicit settings in either runtime variable convention.
    /// </summary>
    public static void ServerDefaults(Action<string, string> set)
    {
        foreach (var (key, value) in ServerSettings)
        {
            string name = "DOTNET_" + key;
            if (Environment.GetEnvironmentVariable(name) is not null) continue;
            if (Environment.GetEnvironmentVariable("COMPlus_" + key) is not null) continue;

            set(name, value);
        }
    }

    /// <summary>
    /// The CLR reads tiering settings before Main. A direct server launch therefore needs one restart unless the host already supplied them.
    /// </summary>
    public static int? StartServer(string[] args)
    {
        bool changed = false;
        ServerDefaults((name, value) =>
        {
            Environment.SetEnvironmentVariable(name, value);
            changed = true;
        });

        return changed ? Restart(args) : null;
    }

    /// <summary>
    /// Keeps the command line this process was started with.
    /// </summary>
    public static void Remember(string[] arguments) => s_arguments = arguments;

    /// <summary>
    /// The options that join as <paramref name="game"/> did: its <c>+connect</c> target again (a Steam lobby is looked up again, so its host is joined
    /// over the Steam transport), else <c>--connect</c> with its <c>--transport</c>.
    /// </summary>
    public static string[] JoinOptions(GameOptions game)
    {
        if (game.Join is { } join) return [JoinParser.ConnectSwitch, join.ConnectValue];
        if (game.Transport is { } transport) return ["--connect", game.Connect!, "--transport", transport];

        return ["--connect", game.Connect!];
    }

    /// <summary>
    /// The arguments of a process that joins by <paramref name="join"/> (<see cref="JoinOptions"/>) as <paramref name="playerId"/> with the mods of
    /// <paramref name="modsCfg"/>: this process's arguments with the mods file, the join and the player id replaced.
    /// </summary>
    public static string[] ArgumentsForJoin(string modsCfg, IReadOnlyList<string> join, string playerId) =>
        [.. WithoutReplaced(s_arguments), "--mods-cfg", modsCfg, .. join, "--player-id", playerId];

    /// <summary>
    /// Leaves <paramref name="password"/>, the password typed for the server the next process joins, to that process; null for none.
    /// </summary>
    public static void LeaveJoinPassword(string? password) => Environment.SetEnvironmentVariable(JoinPasswordVariable, password);

    /// <summary>
    /// The password the process before this one left for the server this run joins (<see cref="LeaveJoinPassword"/>), taken out of the environment, so
    /// no process this one starts has it (a run that ends before it joins leaves it out of its title's environment,
    /// <see cref="Multiplayer.GameRelaunch.StartTitle"/>); null for none.
    /// </summary>
    public static string? TakeJoinPassword()
    {
        string? password = Environment.GetEnvironmentVariable(JoinPasswordVariable);
        LeaveJoinPassword(null);
        return password is { Length: > 0 } ? password : null;
    }

    /// <summary>
    /// Asks for <paramref name="arguments"/> to be started once this run has ended.
    /// </summary>
    public static void Request(string[] arguments) => s_pending = arguments;

    /// <summary>
    /// After the run: when a relaunch was asked for, replaces this process by it (Linux, macOS: nothing of this run stays in memory, the process id and
    /// unit are kept) or, where that cannot be done, starts it, waits for it and gives its exit code; otherwise <paramref name="exitCode"/>.
    /// </summary>
    public static int RunPending(int exitCode)
    {
        if (s_pending is not { } arguments) return exitCode;

        Console.WriteLine($"mods      starting again: {string.Join(' ', arguments)}");
        GameConsole.CloseLog();
        return Restart(arguments) ?? exitCode;
    }

    /// <summary>
    /// Restarts the apphost or its dotnet host with the current environment and unmodified argument boundaries.
    /// </summary>
    static int? Restart(string[] arguments)
    {
        string program = Environment.ProcessPath ?? "";
        string[] full = WorkshopSubscribeProcess.IsRuntimeHost(program) ? [Environment.GetCommandLineArgs()[0], .. arguments] : arguments;
        ProcessExec.Replace(program, [program, .. full]);

        return StartAndWait(program, full);
    }

    /// <summary>
    /// Starts <paramref name="program"/> with <paramref name="arguments"/> and waits for it; its exit code, or null when it did not start. The memory of
    /// this run is released first.
    /// </summary>
    static int? StartAndWait(string program, string[] arguments)
    {
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);

        using var child = Process.Start(start);
        child?.WaitForExit();
        return child?.ExitCode;
    }

    /// <summary>
    /// <paramref name="arguments"/> without <see cref="Replaced"/>, their values and an invite link.
    /// </summary>
    static IEnumerable<string> WithoutReplaced(string[] arguments)
    {
        for (int i = 0; i < arguments.Length; i++)
        {
            if (Replaced.Contains(arguments[i])) i++;
            else if (!JoinParser.IsLink(arguments[i])) yield return arguments[i];
        }
    }
}
