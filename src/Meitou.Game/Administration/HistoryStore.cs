using System.Threading.Channels;
using Meitou.Content;
using Microsoft.Data.Sqlite;

namespace Meitou.Game.Administration;

/// <summary>
/// A single observed transition with real and game time, persistent character identity and world coordinates.
/// </summary>
sealed record HistoryEntry(long Id, long Time, string Stamp, string Character, string Name, string Faction, int X, int Z, string Kind, string Detail);

/// <summary>
/// Append-only server history. One background writer batches bursts while the web requests read their own snapshots.
/// </summary>
sealed class HistoryStore : IDisposable
{
    /// <summary>
    /// Database belongs to the dedicated data folder, independent of the current save slot.
    /// </summary>
    readonly string _connection = new SqliteConnectionStringBuilder { DataSource = DataFolder.Folder("characters.sqlite3") }.ToString();

    /// <summary>
    /// Limit memory use if the disk stalls.
    /// </summary>
    readonly Channel<HistoryEntry> _queue = Channel.CreateBounded<HistoryEntry>(16384);

    /// <summary>
    /// Single consumer of pending writes.
    /// </summary>
    readonly Task _writer;

    /// <summary>
    /// Report a full queue once per interruption.
    /// </summary>
    bool _overflow;

    /// <summary>
    /// Prepare a database before accepting requests.
    /// </summary>
    internal HistoryStore()
    {
        Directory.CreateDirectory(DataFolder.Root);
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS events (
                id INTEGER PRIMARY KEY, time INTEGER, stamp TEXT, character TEXT, name TEXT, faction TEXT,
                x INTEGER, z INTEGER, kind TEXT, detail TEXT, searchable TEXT
            );
            CREATE INDEX IF NOT EXISTS by_character ON events(character, id);
            CREATE INDEX IF NOT EXISTS by_kind ON events(kind, id);
            """;
        command.ExecuteNonQuery();

        _writer = Task.Run(Drain);
    }

    /// <summary>
    /// Never wait for disk on the simulation thread.
    /// </summary>
    internal void Append(HistoryEntry entry)
    {
        bool full = !_queue.Writer.TryWrite(entry);
        if (full && !_overflow) Console.WriteLine("history   write queue full, dropping character events");

        _overflow = full;
    }

    /// <summary>
    /// Page by immutable row number so new events do not move the cursor. Normalize both sides for Unicode literal searches.
    /// </summary>
    internal HistoryEntry[] Search(string? q, string? kind, string? character, long? before)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        var filters = new List<string> { "id < $before" };
        command.Parameters.AddWithValue("$before", before ?? long.MaxValue);

        if (!string.IsNullOrEmpty(character))
        {
            filters.Add("character = $character");
            command.Parameters.AddWithValue("$character", character);
        }

        if (!string.IsNullOrEmpty(kind))
        {
            filters.Add("kind = $kind");
            command.Parameters.AddWithValue("$kind", kind);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            filters.Add("instr(searchable, $term) > 0");
            command.Parameters.AddWithValue("$term", q.Trim().ToUpperInvariant());
        }

        command.CommandText = "SELECT id,time,stamp,character,name,faction,x,z,kind,detail FROM events WHERE "
            + string.Join(" AND ", filters) + " ORDER BY id DESC LIMIT 51";
        using var rows = command.ExecuteReader();
        var results = new List<HistoryEntry>();
        while (rows.Read())
        {
            results.Add(new(rows.GetInt64(0), rows.GetInt64(1), rows.GetString(2), rows.GetString(3), rows.GetString(4),
                rows.GetString(5), rows.GetInt32(6), rows.GetInt32(7), rows.GetString(8), rows.GetString(9)));
        }

        return [.. results];
    }

    /// <summary>
    /// Finish all queued writes on normal shutdown.
    /// </summary>
    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _writer.GetAwaiter().GetResult();
    }

    /// <summary>
    /// One pooled connection per operation.
    /// </summary>
    SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        return db;
    }

    /// <summary>
    /// Retry the same batch after a transient write failure, without blocking the server or hanging shutdown.
    /// </summary>
    async Task Drain()
    {
        var batch = new List<HistoryEntry>(256);
        while (await _queue.Reader.WaitToReadAsync())
        {
            batch.Clear();
            while (batch.Count < 256 && _queue.Reader.TryRead(out var entry)) batch.Add(entry);

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Save(batch);
                    break;
                }
                catch (SqliteException error)
                {
                    Console.WriteLine($"history   write attempt {attempt + 1} of 3 failed: {error.Message}");
                    await Task.Delay(500);
                }
            }
        }
    }

    /// <summary>
    /// Commit events in observation order.
    /// </summary>
    void Save(List<HistoryEntry> batch)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO events(time,stamp,character,name,faction,x,z,kind,detail,searchable)
            VALUES ($time,$stamp,$character,$name,$faction,$x,$z,$kind,$detail,$searchable)
            """;

        foreach (var e in batch)
        {
            var parameters = command.Parameters;
            parameters.Clear();
            parameters.AddWithValue("$time", e.Time);
            parameters.AddWithValue("$stamp", e.Stamp);
            parameters.AddWithValue("$character", e.Character);
            parameters.AddWithValue("$name", e.Name);
            parameters.AddWithValue("$faction", e.Faction);
            parameters.AddWithValue("$x", e.X);
            parameters.AddWithValue("$z", e.Z);
            parameters.AddWithValue("$kind", e.Kind);
            parameters.AddWithValue("$detail", e.Detail);
            string text = string.Join(" ", e.Name, e.Character, e.Faction, e.Kind, e.Detail, e.Stamp);
            parameters.AddWithValue("$searchable", text.ToUpperInvariant());
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }
}
