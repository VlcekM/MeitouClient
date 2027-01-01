using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Meitou.Localisation;

namespace Meitou.Steam;

/// <summary>
/// Subscribing to Workshop items, or unsubscribing from them, in a process of its own (<see cref="WorkshopSubscribe"/>): the program is started
/// again with <see cref="Argument"/> (or <see cref="UnsubscribeArgument"/>), the Steam API library's path and the item ids, without a window, and
/// the caller reads its answer from its standard output (<see cref="RunAsync"/>, <see cref="UnsubscribeAsync"/>; the child's end is
/// <see cref="RunChild"/>). A process of its own because Steam counts the account as playing Kenshi until the process that started Steamworks
/// exits, and so that a library that misbehaves cannot take the caller down. Every way it can go wrong (no child, a crash, no answer in time) ends
/// as a result with a reason, so the caller can offer the Workshop pages instead. Used by the launcher and by the game's mod sync
/// (docs/replication.md "Mod parity").
/// </summary>
public static class WorkshopSubscribeProcess
{
    /// <summary>
    /// The command-line argument that makes the program subscribe instead of starting.
    /// </summary>
    public const string Argument = "--workshop-subscribe";

    /// <summary>
    /// The command-line argument that makes the program unsubscribe instead of starting.
    /// </summary>
    public const string UnsubscribeArgument = "--workshop-unsubscribe";

    /// <summary>
    /// Starts every line meant for the caller; Steam's own library prints lines of its own to the same output.
    /// </summary>
    public const string Prefix = "meitou-sync:";

    /// <summary>
    /// How long the child gets: Steam's answers and the wait for the downloads (<see cref="WorkshopSubscribe"/>) fit well inside it.
    /// </summary>
    static readonly TimeSpan Timeout = TimeSpan.FromMinutes(4);

    #region Child

    /// <summary>
    /// The child's work: subscribes (or, with <paramref name="unsubscribe"/>, unsubscribes) and prints one
    /// <c>item &lt;id&gt; &lt;installed 0|1&gt; [problem]</c> line per item, or one <c>problem &lt;text&gt;</c> line when Steam could not be asked.
    /// <paramref name="arguments"/> are the library's path, then the ids. Returns the exit code.
    /// </summary>
    public static int RunChild(string[] arguments, bool unsubscribe = false)
    {
        if (arguments.Length < 2 || !arguments.Skip(1).All(a => ulong.TryParse(a, CultureInfo.InvariantCulture, out _))) return 2;

        ulong[] items = [.. arguments.Skip(1).Select(a => ulong.Parse(a, CultureInfo.InvariantCulture))];
        var result = unsubscribe ? WorkshopSubscribe.Unsubscribe(arguments[0], items) : WorkshopSubscribe.Run(arguments[0], items);
        if (result.Problem is { } problem) Print($"problem {problem}");

        foreach (var item in result.Items) Print($"item {item.Id} {(item.Installed ? 1 : 0)} {item.Problem}");

        return 0;
    }

    /// <summary>
    /// Prints one line for the caller.
    /// </summary>
    static void Print(string line) => Console.WriteLine(Prefix + line.ReplaceLineEndings(" ").TrimEnd());

    #endregion

    #region Caller

    /// <summary>
    /// Child process shared with the temporary Workshop download path.
    /// </summary>
    internal static ProcessStartInfo Child(string argument, string libraryPath, IReadOnlyList<ulong> items)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath ?? "")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        if (IsRuntimeHost(Environment.ProcessPath)) start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);

        start.ArgumentList.Add(argument);
        start.ArgumentList.Add(libraryPath);
        foreach (ulong id in items) start.ArgumentList.Add(id.ToString(CultureInfo.InvariantCulture));

        return start;
    }

    /// <summary>
    /// Subscribes to <paramref name="items"/> through the Steam API library at <paramref name="libraryPath"/> in a child process.
    /// </summary>
    public static Task<WorkshopSubscribeResult> RunAsync(string libraryPath, IReadOnlyList<ulong> items) =>
        RunAsync(libraryPath, items, default);

    /// <summary>
    /// A cancellable subscription for an explicitly accepted executable mod.
    /// </summary>
    internal static Task<WorkshopSubscribeResult> RunAsync(string libraryPath, IReadOnlyList<ulong> items, CancellationToken cancel) =>
        StartAsync(libraryPath, items, unsubscribe: false, cancel);

    /// <summary>
    /// Unsubscribes from <paramref name="items"/> through the Steam API library at <paramref name="libraryPath"/>.
    /// </summary>
    public static Task<WorkshopSubscribeResult> UnsubscribeAsync(string libraryPath, IReadOnlyList<ulong> items) =>
        StartAsync(libraryPath, items, unsubscribe: true);

    /// <summary>
    /// Starts the child that subscribes to <paramref name="items"/>, or with <paramref name="unsubscribe"/> unsubscribes from them, and follows it.
    /// </summary>
    static async Task<WorkshopSubscribeResult> StartAsync(string libraryPath, IReadOnlyList<ulong> items, bool unsubscribe,
        CancellationToken cancel = default)
    {
        var start = Child(unsubscribe ? UnsubscribeArgument : Argument, libraryPath, items);

        try
        {
            using var child = Process.Start(start);
            if (child is null) return Failed(unsubscribe ? "Unsubscribing could not be started." : "Subscribing could not be started.");

            using var registration = cancel.Register(() => Kill(child));
            return await Follow(child, unsubscribe);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return Failed(unsubscribe
                ? Loc.Tr("Unsubscribing could not be started: {1}", e.Message)
                : $"Subscribing could not be started: {e.Message}");
        }
    }

    /// <summary>
    /// Whether <paramref name="path"/> is the .NET runtime's own host (<c>dotnet</c>, a program started from its assembly): that assembly is then the
    /// first argument.
    /// </summary>
    public static bool IsRuntimeHost(string? path) =>
        string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the child's lines until it ends, or ends it after <see cref="Timeout"/>, and turns them into the result.
    /// </summary>
    static async Task<WorkshopSubscribeResult> Follow(Process child, bool unsubscribe)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        string? problem = null;
        List<WorkshopSubscription> subscriptions = [];
        try
        {
            while (await child.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                if (!line.StartsWith(Prefix, StringComparison.Ordinal)) continue;

                string[] parts = line[Prefix.Length..].Split(' ', 4);
                if (parts is ["problem", ..]) problem = string.Join(' ', parts[1..]);
                else if (Subscription(parts) is { } subscription) subscriptions.Add(subscription);
            }

            await child.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(child);
            return Failed("Steam did not answer in time.");
        }

        if (problem is not null) return Failed(problem);

        return subscriptions.Count > 0 ? new(null, subscriptions) : Failed(EndedUnexpectedly(child, unsubscribe));
    }

    /// <summary>
    /// The problem of a child that ended without an answer.
    /// </summary>
    static string EndedUnexpectedly(Process child, bool unsubscribe) => unsubscribe
        ? Loc.Tr("Unsubscribing ended unexpectedly (exit code {1}).", child.ExitCode)
        : $"Subscribing ended unexpectedly (exit code {child.ExitCode}).";

    /// <summary>
    /// The child's <c>item &lt;id&gt; &lt;installed&gt; [problem]</c> line; null for another line.
    /// </summary>
    static WorkshopSubscription? Subscription(string[] parts)
    {
        if (parts is not ["item", var id, var installed, ..] || !ulong.TryParse(id, CultureInfo.InvariantCulture, out ulong item)) return null;

        return new(item, parts.Length > 3 ? parts[3] : null, installed == "1");
    }

    /// <summary>
    /// Ends a child that ran out of time.
    /// </summary>
    internal static void Kill(Process child)
    {
        try
        {
            child.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // It ended by itself meanwhile.
        }
    }

    /// <summary>
    /// A result for subscribing that could not run.
    /// </summary>
    static WorkshopSubscribeResult Failed(string problem) => new(problem, []);

    #endregion
}
