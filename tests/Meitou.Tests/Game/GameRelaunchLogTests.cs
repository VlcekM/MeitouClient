using System.ComponentModel;
using System.Diagnostics;
using Meitou.Game.Host;
using Meitou.Game.Multiplayer;

namespace Meitou.Tests.Game;

/// <summary>
/// Serialises tests that rebind the process's <see cref="GameConsole"/> log and environment variables.
/// </summary>
[CollectionDefinition("GameConsole", DisableParallelization = true)]
public sealed class GameConsoleCollection;

/// <summary>
/// <see cref="GameRelaunch"/> releasing <c>log.txt</c> before starting a replacement game process so the new process can open it on Windows,
/// reopening it when the start fails, keeping it open when starting a hosted server, and releasing it through <see cref="StampWriter"/>.
/// </summary>
[Collection("GameConsole")]
public class GameRelaunchLogTests
{
    /// <summary>
    /// Runs <paramref name="body"/> with <see cref="GameConsole"/> logging to a unique temporary file beside the test binary and restores the
    /// console, environment and disk afterwards.
    /// </summary>
    static void WithConsoleLog(bool logTimes, Action<string> body)
    {
        string fileName = $"test-relaunch-{Guid.NewGuid():N}.log";
        string fullPath = Path.Combine(AppContext.BaseDirectory, fileName);
        var savedOut = Console.Out;
        var savedErr = Console.Error;
        var savedIn = Console.In;
        string? savedLogName = Environment.GetEnvironmentVariable(GameConsole.LogNameVariable);
        string? savedLogTimes = Environment.GetEnvironmentVariable("MEITOU_LOG_TIMES");

        try
        {
            GameConsole.CloseLog();
            Environment.SetEnvironmentVariable(GameConsole.LogNameVariable, fileName);
            Environment.SetEnvironmentVariable("MEITOU_LOG_TIMES", logTimes ? "1" : null);
            GameConsole.StartLog();
            body(fullPath);
        }
        finally
        {
            GameConsole.CloseLog();
            Environment.SetEnvironmentVariable(GameConsole.LogNameVariable, savedLogName);
            Environment.SetEnvironmentVariable("MEITOU_LOG_TIMES", savedLogTimes);
            Console.SetOut(savedOut);
            Console.SetError(savedErr);
            Console.SetIn(savedIn);
            DeleteQuietly(fullPath);
        }
    }

    /// <summary>
    /// Deletes <paramref name="path"/>, ignoring a file another handle still holds.
    /// </summary>
    static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// Reads <paramref name="path"/> with read-write sharing so it works while <see cref="GameLog"/> holds the file open.
    /// </summary>
    static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Counts how many run headers (<c>==== </c>) appear in <paramref name="text"/>.
    /// </summary>
    static int HeaderCount(string text) =>
        text.Split('\n').Count(line => line.StartsWith("==== ", StringComparison.Ordinal));

    /// <summary>
    /// A replacement launch (<c>releaseLog: true</c>) closes <c>log.txt</c> before invoking the starter, so the child process can open it immediately.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Replacement_launch_releases_log_before_child_starts(bool logTimes)
    {
        WithConsoleLog(logTimes, path =>
        {
            // While this process holds the log, a second opener is blocked (Windows exclusive write share).
            if (OperatingSystem.IsWindows())
                Assert.Null(GameLog.Open(path));

            bool childOpenedLog = false;
            using var started = GameRelaunch.Launch(new ProcessStartInfo("meitou"), releaseLog: true, _ =>
            {
                using var childLog = GameLog.Open(path);
                childOpenedLog = childLog is not null;
                childLog?.WriteLine("child     connected");
                return Process.GetCurrentProcess();
            });

            Assert.NotNull(started);
            Assert.True(childOpenedLog);
            Assert.Contains("child     connected", ReadShared(path));
        });
    }

    /// <summary>
    /// A hosted server launch (<c>releaseLog: false</c>) keeps <c>log.txt</c> open because the server writes its own log file while this game stays open.
    /// </summary>
    [Fact]
    public void Server_launch_keeps_log_open()
    {
        WithConsoleLog(logTimes: false, path =>
        {
            bool secondOpenBlocked = false;
            using var started = GameRelaunch.Launch(new ProcessStartInfo("meitou"), releaseLog: false, _ =>
            {
                using var probe = GameLog.Open(path);
                secondOpenBlocked = probe is null;
                return Process.GetCurrentProcess();
            });

            Assert.NotNull(started);
            if (OperatingSystem.IsWindows())
                Assert.True(secondOpenBlocked);

            Console.WriteLine("parent    still logging");
            Assert.Contains("parent    still logging", ReadShared(path));
        });
    }

    /// <summary>
    /// When starting the replacement process throws, <c>log.txt</c> is reopened without a duplicate header and receives the failure line.
    /// </summary>
    [Fact]
    public void Failed_replacement_launch_reopens_log_and_records_error()
    {
        WithConsoleLog(logTimes: false, path =>
        {
            var result = GameRelaunch.Launch(new ProcessStartInfo("missing-meitou"), releaseLog: true,
                _ => throw new Win32Exception("simulated start failure"));

            Assert.Null(result);
            Console.WriteLine("parent    after failure");

            string text = ReadShared(path);
            Assert.Equal(1, HeaderCount(text));
            Assert.Contains("multiplayer  could not start missing-meitou: simulated start failure", text);
            Assert.Contains("parent    after failure", text);
        });
    }

    /// <summary>
    /// When the starter returns null without throwing, <c>log.txt</c> is still reopened without a duplicate header so the surviving game keeps logging.
    /// </summary>
    [Fact]
    public void Null_replacement_launch_reopens_log_without_duplicate_header()
    {
        WithConsoleLog(logTimes: false, path =>
        {
            var result = GameRelaunch.Launch(new ProcessStartInfo("meitou"), releaseLog: true, _ => null);

            Assert.Null(result);
            Console.WriteLine("parent    still alive");

            string text = ReadShared(path);
            Assert.Equal(1, HeaderCount(text));
            Assert.Contains("parent    still alive", text);
        });
    }

    /// <summary>
    /// Disposing a <see cref="StampWriter"/> disposes its inner <see cref="GameLog"/> so the file handle is released.
    /// </summary>
    [Fact]
    public void Disposing_stamp_writer_releases_inner_game_log()
    {
        string path = Path.Combine(Path.GetTempPath(), $"meitou-stamp-{Guid.NewGuid():N}.log");
        try
        {
            var raw = GameLog.Open(path);
            Assert.NotNull(raw);
            var wrapped = TextWriter.Synchronized(new StampWriter(TextWriter.Synchronized(raw)));
            wrapped.WriteLine("first     stamped line");
            wrapped.Dispose();

            using var reopened = GameLog.Open(path, header: false);
            Assert.NotNull(reopened);
            reopened.WriteLine("second    line");
            reopened.Dispose();

            string text = File.ReadAllText(path);
            Assert.Equal(1, HeaderCount(text));
            Assert.Contains("first     stamped line", text);
            Assert.Contains("second    line", text);
        }
        finally
        {
            DeleteQuietly(path);
        }
    }
}
