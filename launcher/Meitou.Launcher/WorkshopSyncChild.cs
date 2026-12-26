using Meitou.Content;
using Meitou.Steam;

namespace Meitou.Launcher;

/// <summary>
/// The process that does a Workshop sync: the launcher started again with <see cref="Argument"/>, without a window. Steam ties "Kenshi is running"
/// to the process that initialised Steamworks as Kenshi, and <c>SteamAPI_Shutdown</c> does not end that (docs/launcher.md "Workshop sync"), so the
/// sync lives in a process of its own that exits when it is done. It talks to <see cref="WorkshopSyncRunner"/> in lines on its standard output.
/// </summary>
static class WorkshopSyncChild
{
    /// <summary>
    /// The command-line argument that makes the launcher run a sync instead of opening its window.
    /// </summary>
    public const string Argument = "--workshop-sync";

    /// <summary>
    /// Starts every line meant for the runner; Steam's own library prints lines of its own to the same output.
    /// </summary>
    public const string Prefix = WorkshopSubscribeProcess.Prefix;

    /// <summary>
    /// Environment variable set to <c>1</c> by <see cref="WorkshopSyncRunner"/> so the child stops if its parent dies and closes standard input.
    /// </summary>
    public const string WatchParentVariable = "MEITOU_SYNC_WATCH_PARENT";

    /// <summary>
    /// Runs the sync and prints <c>progress &lt;installed&gt; &lt;total&gt;</c> lines, then an <c>unsubscribed &lt;id&gt;...</c> line (the folders
    /// of items no longer subscribed) and one <c>result &lt;total&gt; &lt;installed&gt; &lt;refused&gt; &lt;stopped 0|1&gt;</c> line, or one
    /// <c>problem &lt;text&gt;</c> line. It ends when the runner kills it, its parent closes standard input, every item is installed, or the sync
    /// stalls.
    /// </summary>
    public static void Run(string? installRoot)
    {
        using var stop = WatchParent();
        var install = installRoot is not null && GameInstall.IsValid(installRoot) ? GameInstall.Open(installRoot) : null;
        try
        {
            var result = WorkshopSync.Run(install, (installed, total) => Console.WriteLine($"{Prefix}progress {installed} {total}"), stop.Token);
            if (result.Problem is null) Console.WriteLine($"{Prefix}unsubscribed {string.Join(' ', result.Unsubscribed)}");

            int stopped = result.Stopped ? 1 : 0;
            Console.WriteLine(result.Problem is { } problem
                ? $"{Prefix}problem {problem.ReplaceLineEndings(" ")}"
                : $"{Prefix}result {result.Total} {result.Installed} {result.Refused} {stopped}");
        }
        catch (IOException)
        {
            // Parent exited before reading the rest of the output.
        }
    }

    /// <summary>
    /// Cancels when standard input reaches EOF (parent exited or crashed), if <see cref="WatchParentVariable"/> is set.
    /// </summary>
    static CancellationTokenSource WatchParent()
    {
        var stop = new CancellationTokenSource();
        if (Environment.GetEnvironmentVariable(WatchParentVariable) != "1") return stop;

        new Thread(() => CancelOnInputClosed(stop)) { IsBackground = true, Name = "workshop-sync-parent" }.Start();
        return stop;
    }

    /// <summary>
    /// Waits for EOF on standard input and cancels <paramref name="stop"/> so the sync exits instead of keeping Kenshi open on Steam.
    /// </summary>
    static void CancelOnInputClosed(CancellationTokenSource stop)
    {
        try
        {
            using var input = Console.OpenStandardInput();
            byte[] buffer = new byte[16];
            while (input.Read(buffer, 0, buffer.Length) > 0)
            {
            }
        }
        catch (IOException)
        {
            // Pipe closed as the parent exited.
        }

        try
        {
            stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Sync already finished and disposed the source.
        }
    }
}
