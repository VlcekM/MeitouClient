using System.Diagnostics;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Starts this game's executable again for the Multiplayer window (docs/replication.md "Host and join"): a game plays one world (the title's, a save's
/// or a server's), so Host game and Join game end this run and begin one that connects to the server (<c>--connect</c>), and a connection that fails
/// begins one that opens the title with the reason (<c>--title-notice</c>). The options of this run (the graphics, the control channel, the mods
/// file) carry over; the ones that choose a world do not.
/// </summary>
static class GameRelaunch
{
    /// <summary>
    /// The options of this run that choose what is played or how a session is run, each with a value: they stay behind.
    /// </summary>
    static readonly HashSet<string> DroppedWithValue =
    [
        "--load", "--connect", "--player-id", "--title-notice", "--listen", "--player-mode", "--exec", "--setup", "--quit-after",
        "--screenshot", "--screenshot-after", "--screenshot-out", "--send-ticks", "--bots", "--bot-order", "--transport",
        Meitou.Join.JoinParser.ConnectSwitch, Meitou.Join.JoinParser.ConnectLobbySwitch,
    ];

    /// <summary>
    /// The options of this run that choose what is played, without a value: they stay behind.
    /// </summary>
    static readonly HashSet<string> Dropped = ["--continue", "--server", "--stop-with-host", "--title-preview"];

    /// <summary>
    /// The options a hosted server takes over from this run: the plain flags, and the ones with a value.
    /// </summary>
    static readonly HashSet<string> ServerFlags = ["--low-end", "--utf8-names"], ServerValues = ["--texture-quality", "--mods-cfg"];

    /// <summary>
    /// Starts the game again with this run's kept options and <paramref name="extra"/>; releases <c>log.txt</c> first so the replacement run can
    /// open it on Windows (and reopens it if starting fails). The process, or null when it could not start.
    /// </summary>
    public static Process? Start(IEnumerable<string> extra, IReadOnlyDictionary<string, string?> environment) =>
        StartProcess(KeptArguments().Concat(extra), environment, releaseLog: true);

    /// <summary>
    /// Starts the game again as a server: the options of this run a server needs and <paramref name="serverArguments"/>. Keeps <c>log.txt</c>
    /// open here because a hosted server writes its own log file (<see cref="Host.GameConsole.LogNameVariable"/>).
    /// </summary>
    public static Process? StartServer(IEnumerable<string> serverArguments, IReadOnlyDictionary<string, string?> environment) =>
        StartProcess(ServerKeptArguments().Concat(serverArguments), environment, releaseLog: false);

    /// <summary>
    /// The variable the Multiplayer window sets on the game it starts: when that game cannot connect it starts the title again with the reason
    /// (<c>--title-notice</c>) instead of ending, since the player has no console to read it on.
    /// </summary>
    public const string ReturnToTitleVariable = "MEITOU_RETURN_TO_TITLE";

    /// <summary>
    /// The environment of a game the Multiplayer window starts: it returns to the title when it cannot connect (<see cref="ReturnToTitleVariable"/>).
    /// </summary>
    public static Dictionary<string, string?> FromTitle() => new() { [ReturnToTitleVariable] = "1" };

    /// <summary>
    /// The exit of a game that could not connect: <paramref name="exitCode"/>, or, in a game the Multiplayer window started, 0 after starting the
    /// title with <paramref name="reason"/>.
    /// </summary>
    public static int ReturnToTitle(int exitCode, string? reason) =>
        ReturnToTitleWith(exitCode, Loc.Tr("Could not join the game: {1}", reason ?? "?"));

    /// <summary>
    /// The exit of a game whose server connection ended while it played (a kick, the server stopped, the network lost): as
    /// <see cref="ReturnToTitle"/>, with <paramref name="reason"/>.
    /// </summary>
    public static int ReturnToTitleAfterPlay(int exitCode, string reason) =>
        ReturnToTitleWith(exitCode, Loc.Tr("The connection to the server ended: {1}", reason));

    /// <summary>
    /// <paramref name="exitCode"/>, or, in a game the Multiplayer window started, 0 after starting the title with the message box
    /// <paramref name="notice"/>.
    /// </summary>
    static int ReturnToTitleWith(int exitCode, string notice)
    {
        if (Environment.GetEnvironmentVariable(ReturnToTitleVariable) is not "1") return exitCode;

        return StartTitle(["--title-notice", notice]) ? 0 : exitCode;
    }

    /// <summary>
    /// Starts the game again at its title with <paramref name="extra"/>, without this run's server or host token (a server's client leaving it) and
    /// on the player's own mods when this run used a server's (the session's list of a mod switch, docs/replication.md "Mod parity"); false when it
    /// could not start.
    /// </summary>
    public static bool StartTitle(IEnumerable<string> extra)
    {
        var environment = new Dictionary<string, string?> { [ReturnToTitleVariable] = null, [Host.ServerHubHost.HostTokenVariable] = null };
        var arguments = WithoutSessionMods(KeptArguments()).Concat(extra);
        if (StartProcess(arguments, environment, releaseLog: true) is not { } title) return false;

        title.Dispose();
        return true;
    }

    /// <summary>
    /// The text of this run's option <paramref name="name"/> (<c>--control-dir</c>), or null without it.
    /// </summary>
    public static string? ValueOf(string name)
    {
        var args = Environment.GetCommandLineArgs();
        int at = Array.IndexOf(args, name);
        return at >= 1 && at + 1 < args.Length ? args[at + 1] : null;
    }

    /// <summary>
    /// The command line of this run without the options that choose the world, a script or a session (and without the program).
    /// </summary>
    internal static IEnumerable<string> KeptArguments()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (DroppedWithValue.Contains(arg)) i++;
            else if (arg == "--new-game" && i + 1 < args.Length && !args[i + 1].StartsWith('-')) i++;
            else if (arg != "--new-game" && !Dropped.Contains(arg) && !Meitou.Join.JoinParser.IsLink(arg)) yield return arg;
        }
    }

    /// <summary>
    /// <paramref name="arguments"/> without a <c>--mods-cfg</c> that names the session's list (<see cref="Data.Parity.ModSession.IsSessionList"/>).
    /// </summary>
    static IEnumerable<string> WithoutSessionMods(IEnumerable<string> arguments)
    {
        var list = arguments.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            bool session = list[i] == "--mods-cfg" && i + 1 < list.Count && Data.Parity.ModSession.IsSessionList(list[i + 1]);
            if (session) i++;
            else yield return list[i];
        }
    }

    /// <summary>
    /// The options of this run a server takes over (<see cref="ServerFlags"/>, <see cref="ServerValues"/>).
    /// </summary>
    static IEnumerable<string> ServerKeptArguments()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length; i++)
        {
            if (ServerFlags.Contains(args[i])) yield return args[i];
            else if (ServerValues.Contains(args[i]) && i + 1 < args.Length)
            {
                yield return args[i];
                yield return args[++i];
            }
        }
    }

    /// <summary>
    /// Starts this executable with <paramref name="arguments"/> in this working directory; a value of null in <paramref name="environment"/> removes
    /// the variable for the new process. When <paramref name="releaseLog"/> is true, closes <c>log.txt</c> before starting and reopens it if the
    /// start fails.
    /// </summary>
    static Process? StartProcess(IEnumerable<string> arguments, IReadOnlyDictionary<string, string?> environment, bool releaseLog)
    {
        var (file, prefix) = Executable();
        if (file is null) return null;

        var info = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Directory.GetCurrentDirectory() };
        foreach (string arg in prefix.Concat(arguments)) info.ArgumentList.Add(arg);
        foreach (var (name, value) in environment)
        {
            if (value is null) info.Environment.Remove(name);
            else info.Environment[name] = value;
        }

        return Launch(info, releaseLog, Process.Start);
    }

    /// <summary>
    /// Starts <paramref name="info"/> through <paramref name="starter"/>, releasing <c>log.txt</c> first when <paramref name="releaseLog"/> is true
    /// and reopening it if the start fails.
    /// </summary>
    internal static Process? Launch(ProcessStartInfo info, bool releaseLog, Func<ProcessStartInfo, Process?> starter)
    {
        bool releasedLog = releaseLog && Host.GameConsole.CloseLog();

        try
        {
            Process? started = starter(info);
            if (started is null && releasedLog) Host.GameConsole.ReopenLog();
            return started;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            if (releasedLog) Host.GameConsole.ReopenLog();   // before the line below, so it reaches log.txt
            Console.Error.WriteLine($"multiplayer  could not start {info.FileName}: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// What starts this game: its own executable, or <c>dotnet</c> and the game's assembly when it was started that way.
    /// </summary>
    static (string? File, string[] Prefix) Executable()
    {
        string? path = Environment.ProcessPath;
        if (path is null) return (null, []);

        bool viaDotnet = Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        return (path, viaDotnet ? [Environment.GetCommandLineArgs()[0]] : []);
    }
}
