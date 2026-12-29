using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Meitou.Content;

namespace Meitou.Game.Host;

/// <summary>
/// The file one server run writes its combat data to (docs/dedicated-server.md "Combat data"): numbered CSV files in one folder, which together
/// stay under a size limit. Rows only join a queue; a background task writes them.
/// </summary>
sealed class CombatDataFile : IDisposable
{
    /// <summary>
    /// The most bytes all files of the folder hold together. At about 60 bytes a row that is over a million events.
    /// </summary>
    internal const long DefaultMaxBytes = 64L << 20;

    /// <summary>
    /// The columns, the first line of every file.
    /// </summary>
    internal const string Header =
        "seconds,event,attacker,attacker_clan,victim,victim_clan,x,z,attacker_group,victim_group,item,units";

    /// <summary>
    /// Limit memory use if the disk stalls.
    /// </summary>
    readonly Channel<string> _queue = Channel.CreateBounded<string>(16384);

    /// <summary>
    /// The sole consumer of <see cref="_queue"/>.
    /// </summary>
    readonly Task _writer;

    /// <summary>
    /// The bytes this run may still write.
    /// </summary>
    long _left;

    /// <summary>
    /// Warn once per full queue.
    /// </summary>
    bool _overflow;

    /// <summary>
    /// Starts the next numbered file of <paramref name="folder"/> with the bytes its older files leave of <paramref name="maxBytes"/>.
    /// </summary>
    internal CombatDataFile(string folder, long maxBytes = DefaultMaxBytes)
    {
        Directory.CreateDirectory(folder);
        var older = new DirectoryInfo(folder).GetFiles("combat-*.csv");
        _left = maxBytes - older.Sum(f => f.Length);
        Path = System.IO.Path.Combine(folder, NextName(older));
        _writer = Task.Run(Drain);
    }

    /// <summary>
    /// The file in the server's data folder, or null, logged, when that cannot be used: the server runs without the recording.
    /// </summary>
    internal static CombatDataFile? OpenDefault()
    {
        try
        {
            return new CombatDataFile(DataFolder.Folder("combat-data"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"combat    not recording: {error.Message}");
            return null;
        }
    }

    /// <summary>
    /// The file this run writes, made with its first row.
    /// </summary>
    internal string Path { get; }

    /// <summary>
    /// Queues a row without waiting for the disk; a full queue drops it.
    /// </summary>
    internal void Add(string row)
    {
        bool full = !_queue.Writer.TryWrite(row);
        if (full && !_overflow) Console.WriteLine("combat    write queue full, dropping rows");

        _overflow = full;
    }

    /// <summary>
    /// Writes what is queued, then closes the file.
    /// </summary>
    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _writer.GetAwaiter().GetResult();
    }

    /// <summary>
    /// One more than the highest number in use: <c>combat-0001.csv</c> in an empty folder.
    /// </summary>
    static string NextName(FileInfo[] older)
    {
        int highest = 0;
        foreach (var file in older)
        {
            string number = System.IO.Path.GetFileNameWithoutExtension(file.Name)["combat-".Length..];
            if (int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) highest = Math.Max(highest, n);
        }

        return string.Create(CultureInfo.InvariantCulture, $"combat-{highest + 1:0000}.csv");
    }

    /// <summary>
    /// Writes the queue until the run ends, the size limit is reached or the disk refuses; the last two are logged once, and later rows are dropped.
    /// </summary>
    async Task Drain()
    {
        try
        {
            await WriteRows();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"combat    recording stopped: {error.Message}");
        }

        await foreach (string _ in _queue.Reader.ReadAllAsync())
        {
        }
    }

    /// <summary>
    /// The rows to the file, flushed whenever the queue is empty, up to the size limit.
    /// </summary>
    async Task WriteRows()
    {
        if (!await _queue.Reader.WaitToReadAsync() || !Reserve(Header)) return;

        await using var file = new StreamWriter(Path, append: false, new UTF8Encoding(false)) { NewLine = "\n" };
        file.WriteLine(Header);

        do
        {
            while (_queue.Reader.TryRead(out string? row))
            {
                if (!Reserve(row)) return;

                file.WriteLine(row);
            }

            await file.FlushAsync();
        }
        while (await _queue.Reader.WaitToReadAsync());
    }

    /// <summary>
    /// Takes one line's bytes from the limit, or logs that it is reached. Rows are ASCII, one byte a character.
    /// </summary>
    bool Reserve(string row)
    {
        if (_left < row.Length + 1)
        {
            Console.WriteLine("combat    recording stopped: the size limit is reached; move the older files away and restart to record more");
            return false;
        }

        _left -= row.Length + 1;
        return true;
    }
}
