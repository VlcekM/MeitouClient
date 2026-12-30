using System.Globalization;
using System.Text;

namespace Meitou.Game.Host;

/// <summary>
/// log.txt next to MeitouClient.exe: everything the game writes to its output and error, appended across runs. Past <see cref="Cap"/> the
/// oldest lines are cut, down to <see cref="Keep"/>. Only one running game writes it; a second one started from the same folder logs nothing.
/// Text is written with the player's user name hidden (<see cref="UserName"/>), and lines an older game wrote are hidden when it opens; a piece
/// shorter than the home folder (a single character) is written as it is.
/// </summary>
sealed class GameLog : TextWriter
{
    /// <summary>
    /// The environment variable setting <see cref="Cap"/> in MiB (a whole number from 1), for any run.
    /// </summary>
    public const string CapVariable = "MEITOU_LOG_CAP_MB";
    /// <summary>
    /// The default caps in MiB: a player's logs are attached to feedback reports, a dedicated server's are read on its host.
    /// </summary>
    const long PlayerCapMiB = 10, ServerCapMiB = 200;
    /// <summary>
    /// The largest <see cref="CapVariable"/> taken (1 TiB); a larger one is ignored.
    /// </summary>
    const long MostCapMiB = 1 << 20;
    /// <summary>
    /// The piece the trim moves the kept tail in, rather than all of it at once.
    /// </summary>
    const int TrimChunk = 1 << 20;
    /// <summary>
    /// Past this many bytes the log is cut down to its last <see cref="Keep"/> (10 MiB to 8 MiB for a player, 200 to 160 for a dedicated server).
    /// </summary>
    static readonly long Cap = ChooseCap();
    /// <summary>
    /// The bytes kept when the log passes <see cref="Cap"/>: four fifths of it.
    /// </summary>
    static readonly long Keep = Cap / 5 * 4;

    /// <summary>
    /// How long (ms) <see cref="FlushToDisk"/> waits after a line before it puts the log on the disk: the lines of one burst go together, and a
    /// line written while the disk flush runs has to wait for it (over 1 ms each on the frame's thread).
    /// </summary>
    const int FlushGapMs = 250;

    /// <summary>
    /// The log file, opened for appending.
    /// </summary>
    readonly FileStream _file;
    /// <summary>
    /// The file's UTF-8 writer, flushed per write.
    /// </summary>
    readonly StreamWriter _writer;
    /// <summary>
    /// The output and the error both write here, each through its own synchronised writer; the flushing thread too.
    /// </summary>
    readonly object _gate = new();
    /// <summary>
    /// Set at each line's end, waking <see cref="FlushToDisk"/>.
    /// </summary>
    readonly AutoResetEvent _lineEnded = new(false);
    /// <summary>
    /// Set on dispose: the flushing thread ends.
    /// </summary>
    bool _disposed;
    /// <summary>
    /// Background thread that flushes completed lines to disk; joined on dispose so the file handle is released before returning.
    /// </summary>
    readonly Thread _flusher;

    /// <summary>
    /// A log writing to <paramref name="file"/>, with its flushing thread started.
    /// </summary>
    GameLog(FileStream file)
    {
        this._file = file;
        _writer = new StreamWriter(file, new UTF8Encoding(false)) { AutoFlush = true };   // flushed per write: a crash keeps its last lines
        _flusher = new Thread(FlushToDisk) { IsBackground = true, Name = "log flush" };
        _flusher.Start();
    }

    /// <summary>
    /// A finished line goes to the disk, not just the OS cache: a hard reset (a GPU driver taking the PC down, #55) keeps it. On a thread of its own,
    /// at once: the flush took milliseconds a line on the thread that wrote it, and a save's load logs hundreds (a fifth of a second in one frame).
    /// </summary>
    void FlushToDisk()
    {
        while (true)
        {
            _lineEnded.WaitOne();
            Microsoft.Win32.SafeHandles.SafeFileHandle handle;
            lock (_gate)
            {
                if (!_disposed) Monitor.Wait(_gate, FlushGapMs);
                if (_disposed) return;

                try
                {
                    handle = _file.SafeFileHandle;   // the writes are already with the OS (AutoFlush): writers need not wait for the disk
                }
                catch (IOException)
                {
                    continue;   // it writes what a full disk refused (Put) again
                }
            }
            try
            {
                RandomAccess.FlushToDisk(handle);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (IOException)
            {
            }
        }
    }

    /// <inheritdoc/>
    public override Encoding Encoding => _writer.Encoding;

    /// <summary>
    /// When the previous run that wrote this file started (its header, local time); null for a new file.
    /// </summary>
    public DateTime? PreviousStart { get; private init; }

    /// <summary>
    /// The log of this run, or null when it cannot be opened (another game has it, or the folder is read-only): log.txt, or another log
    /// (<paramref name="name"/>, a path relative to the executable's folder, its folder made when missing: log_actions.txt) kept the same way.
    /// When <paramref name="header"/> is false (reopening the same run's log after a failed relaunch), it appends without writing a new run header.
    /// </summary>
    public static GameLog? Open(string name = "log.txt", bool header = true)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            DateTime? previousStart = null;
            if (header)
            {
                string earlier = ReadEarlier(file);
                HideEarlier(file, earlier);
                previousStart = LastStart(earlier);
            }
            file.Seek(0, SeekOrigin.End);
            var log = new GameLog(file) { PreviousStart = previousStart };
            if (header) log.WriteLine($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} meitou{Arguments(name)}");
            return log;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// <see cref="Cap"/>: <see cref="CapVariable"/>'s when set, else a dedicated server's or a player's default.
    /// </summary>
    static long ChooseCap()
    {
        string? set = Environment.GetEnvironmentVariable(CapVariable);
        if (long.TryParse(set, NumberStyles.None, CultureInfo.InvariantCulture, out long mib) && mib is > 0 and <= MostCapMiB) return mib << 20;

        bool server = ServerConfigFile.IsDedicated(Environment.GetCommandLineArgs());
        return (server ? ServerCapMiB : PlayerCapMiB) << 20;
    }

    /// <summary>
    /// The run's command line for the header of log.txt; none for the other logs, which every feedback report attaches: the
    /// launcher's <c>--load</c> names a save folder under the player's user folder.
    /// </summary>
    static string Arguments(string name)
    {
        if (name != "log.txt") return "";

        var args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i - 1] is "--ticket-webhook" or "--moderation-webhook" || args[i].Contains("/api/webhooks/", StringComparison.OrdinalIgnoreCase))
                args[i] = "[redacted]";
        }

        return " " + string.Join(' ', args.Skip(1));
    }

    /// <summary>
    /// What earlier runs left in <paramref name="file"/>; empty for a new file.
    /// </summary>
    static string ReadEarlier(FileStream file)
    {
        if (file.Length == 0) return "";

        using var reader = new StreamReader(file, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// When the last run in <paramref name="text"/> started, from its <c>==== </c> header (local time); null without one.
    /// </summary>
    static DateTime? LastStart(string text)
    {
        const string header = "==== ", format = "yyyy-MM-dd HH:mm:ss";
        int at = text.StartsWith(header, StringComparison.Ordinal) ? 0 : -1;
        int last = text.LastIndexOf("\n" + header, StringComparison.Ordinal);
        if (last >= 0) at = last + 1;
        if (at < 0 || text.Length < at + header.Length + format.Length) return null;

        string stamp = text.Substring(at + header.Length, format.Length);
        return DateTime.TryParseExact(stamp, format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var start) ? start : null;
    }

    /// <summary>
    /// Rewrites the lines earlier runs left in <paramref name="file"/> (<paramref name="text"/>) with the user name hidden (<see cref="UserName"/>)
    /// when they hold it: a game from before the logs hid it wrote it, and the file is kept across runs until it passes <see cref="Cap"/>.
    /// </summary>
    static void HideEarlier(FileStream file, string text)
    {
        if (text.Length == 0) return;

        string hidden = UserName.Hide(text);
        if (ReferenceEquals(hidden, text)) return;

        file.SetLength(0);
        file.Write(new UTF8Encoding(false).GetBytes(hidden));
    }

    /// <inheritdoc/>
    public override void Write(char value) => Put([value], newLine: false);

    /// <inheritdoc/>
    public override void Write(string? value) => Put(value is null ? null : UserName.Hide(value), newLine: false);

    /// <inheritdoc/>
    public override void Write(char[] buffer, int index, int count)
    {
        if (UserName.Shortest is > 0 and var shortest && count >= shortest) Write(new string(buffer, index, count));
        else Put(buffer.AsSpan(index, count), newLine: false);
    }

    /// <inheritdoc/>
    public override void WriteLine(string? value) => Put(value is null ? null : UserName.Hide(value), newLine: true);

    /// <summary>
    /// Writes <paramref name="text"/> to the file, with a line end after it when <paramref name="newLine"/>. A failed write (a full disk) drops the
    /// text rather than end the game, whose every logged line comes through here.
    /// </summary>
    void Put(ReadOnlySpan<char> text, bool newLine)
    {
        lock (_gate)
        {
            if (_disposed) return;

            try
            {
                if (newLine) _writer.WriteLine(text);
                else _writer.Write(text);
                Trim(newLine || text is [.., '\n']);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <inheritdoc/>
    public override void Write(StringBuilder? value) => Write(value?.ToString());

    /// <summary>
    /// Wakes the flushing thread at a line's end, and past <see cref="Cap"/> keeps only the last <see cref="Keep"/> bytes from a whole line.
    /// </summary>
    void Trim(bool lineEnd)
    {
        if (lineEnd) _lineEnded.Set();   // FlushToDisk
        if (_file.Length <= Cap) return;

        var chunk = new byte[TrimChunk];
        long start = LineStartFrom(_file.Length - Keep, chunk);
        long kept = _file.Length - start;
        MoveToStart(start, kept, chunk);
        _file.SetLength(kept);
        _file.Seek(0, SeekOrigin.End);
    }

    /// <summary>
    /// Where the first whole line from <paramref name="from"/> starts (just past a line end); <paramref name="from"/> itself when none ends after it.
    /// </summary>
    long LineStartFrom(long from, byte[] chunk)
    {
        for (long at = from; at < _file.Length; at += chunk.Length)
        {
            _file.Seek(at, SeekOrigin.Begin);
            int read = _file.Read(chunk);
            int end = Array.IndexOf(chunk, (byte)'\n', 0, read);
            if (end >= 0) return at + end + 1;
        }
        return from;
    }

    /// <summary>
    /// Moves the file's last <paramref name="length"/> bytes, from <paramref name="start"/>, to its beginning, a chunk at a time.
    /// </summary>
    void MoveToStart(long start, long length, byte[] chunk)
    {
        for (long done = 0; done < length;)
        {
            int count = (int)Math.Min(chunk.Length, length - done);
            _file.Seek(start + done, SeekOrigin.Begin);
            _file.ReadExactly(chunk, 0, count);
            _file.Seek(done, SeekOrigin.Begin);
            _file.Write(chunk, 0, count);
            done += count;
        }
    }

    /// <summary>
    /// Puts what is written on the disk and closes the file; on a full disk what does not fit is dropped (<see cref="Put"/>).
    /// </summary>
    void CloseFile()
    {
        try
        {
            using (_writer)
            {
                _writer.Flush();
                _file.Flush(flushToDisk: true);
            }
        }
        catch (IOException)
        {
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            bool closing;
            lock (_gate)
            {
                closing = !_disposed;
                if (closing)
                {
                    _disposed = true;
                    CloseFile();
                    _lineEnded.Set();
                    Monitor.PulseAll(_gate);
                }
            }
            if (closing)
            {
                if (Thread.CurrentThread != _flusher) _flusher.Join();
                _lineEnded.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// Writes to two writers: the log and the console (or wherever the output was redirected).
/// </summary>
sealed class TeeWriter(TextWriter first, TextWriter second) : TextWriter
{
    /// <inheritdoc/>
    public override Encoding Encoding => second.Encoding;

    /// <inheritdoc/>
    public override void Write(char value)
    {
        first.Write(value);
        second.Write(value);
    }

    /// <inheritdoc/>
    public override void Write(string? value)
    {
        first.Write(value);
        second.Write(value);
    }

    /// <inheritdoc/>
    public override void Write(char[] buffer, int index, int count)
    {
        first.Write(buffer, index, count);
        second.Write(buffer, index, count);
    }

    /// <inheritdoc/>
    public override void WriteLine(string? value)
    {
        first.WriteLine(value);
        second.WriteLine(value);
    }

    /// <inheritdoc/>
    public override void Flush()
    {
        first.Flush();
        second.Flush();
    }
}

/// <summary>
/// MEITOU_LOG_TIMES=1: each line starts with the seconds since the process started (to time the phases of a start or a load from the log).
/// </summary>
sealed class StampWriter(TextWriter inner) : TextWriter
{
    /// <summary>
    /// When the process started, which the stamps count from.
    /// </summary>
    static readonly DateTime ProcessStart = System.Diagnostics.Process.GetCurrentProcess().StartTime;

    /// <summary>
    /// Whether the next character written starts a line (and so gets a stamp first).
    /// </summary>
    bool _atLineStart = true;

    /// <inheritdoc/>
    public override Encoding Encoding => inner.Encoding;

    /// <inheritdoc/>
    public override void Write(char value)
    {
        Begin();
        inner.Write(value);
        _atLineStart = value == '\n';
    }

    /// <inheritdoc/>
    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value)) return;

        Begin();
        inner.Write(value);
        _atLineStart = value[^1] == '\n';
    }

    /// <inheritdoc/>
    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    /// <inheritdoc/>
    public override void WriteLine(string? value)
    {
        Begin();
        inner.WriteLine(value);
        _atLineStart = true;
    }

    /// <inheritdoc/>
    public override void Flush() => inner.Flush();

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>
    /// The stamp: the seconds since the process started, in brackets.
    /// </summary>
    string Stamp() => $"[{(DateTime.Now - ProcessStart).TotalSeconds,7:0.00}] ";

    /// <summary>
    /// Writes the stamp when a line starts.
    /// </summary>
    void Begin()
    {
        if (!_atLineStart) return;

        inner.Write(Stamp());
        _atLineStart = false;
    }
}
