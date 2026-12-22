using System.Numerics;
using System.Threading.Channels;
using Meitou.Content;
using Meitou.Simulation;
using Meitou.Simulation.Replication.Hub;
using Microsoft.Data.Sqlite;

namespace Meitou.Game.Host;

/// <summary>
/// Anonymous samples of the dedicated server's player map for real-time and game-time heatmaps.
/// </summary>
sealed class PlayerPositionHistory : IDisposable
{
    #region Sampling

    /// <summary>
    /// Real milliseconds between samples, independent of simulation speed.
    /// </summary>
    const long Interval = 5000;

    /// <summary>
    /// Next deadline on the monotonic clock.
    /// </summary>
    long _next = Environment.TickCount64 + Interval;

    /// <summary>
    /// A minute of buffering if the disk stalls.
    /// </summary>
    readonly Channel<SampleData> _queue = Channel.CreateBounded<SampleData>(12);

    /// <summary>
    /// Warn once per full queue.
    /// </summary>
    bool _overflow;

    /// <summary>
    /// Only copied values cross the thread boundary. The hub and published character buffers can change on the next frame.
    /// </summary>
    sealed record SampleData(long UtcMs, ulong Seed, long Tick, double GameHours, List<(Vector3 Position, bool Camera)> Points);

    /// <summary>
    /// Capture the first frame after each deadline. Skip missed intervals without shifting the remaining deadlines.
    /// </summary>
    internal void Sample(ReplicationHub hub, World world)
    {
        long now = Environment.TickCount64;
        if (now < _next) return;

        _next += ((now - _next) / Interval + 1) * Interval;
        long utcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // A server can defer publication while nobody is connected. Keep the clock moving even for empty samples.
        var sample = new SampleData(utcMs, world.Seed, world.Tick, world.GameHours, []);

        foreach (var (_, point, camera) in hub.PlayerLocations())
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z)) continue;

            sample.Points.Add((point, camera));
        }

        bool full = !_queue.Writer.TryWrite(sample);
        if (full && !_overflow) Console.WriteLine("positions write queue full, dropping samples");

        _overflow = full;
    }

    #endregion

    #region Storage

    /// <summary>
    /// The sole consumer of queued samples.
    /// </summary>
    readonly Task _writer;

    /// <summary>
    /// Open the database lazily on the background worker.
    /// </summary>
    internal PlayerPositionHistory() => _writer = Task.Run(Drain);

    /// <summary>
    /// Finish pending samples during graceful shutdown.
    /// </summary>
    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _writer.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Reopen on the next sample after a storage failure and report each outage once.
    /// </summary>
    async Task Drain()
    {
        SqliteConnection? db = null;
        bool failed = false;
        await foreach (var sample in _queue.Reader.ReadAllAsync())
        {
            try
            {
                db ??= Open();
                Save(db, sample);
                failed = false;
            }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
            {
                db?.Dispose();
                db = null;
                if (!failed) Console.WriteLine($"positions dropping samples until storage recovers: {error.Message}");

                failed = true;
            }
        }

        db?.Dispose();
    }

    /// <summary>
    /// Keep time indexes on the smaller snapshot table so each player costs only one point and its snapshot reference.
    /// </summary>
    static SqliteConnection Open()
    {
        Directory.CreateDirectory(DataFolder.Root);
        var settings = new SqliteConnectionStringBuilder
        {
            DataSource = DataFolder.Folder("positions.sqlite3"),
            DefaultTimeout = 1,
            Pooling = false,
        };
        var db = new SqliteConnection(settings.ToString());
        try
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS snapshots (
                    id INTEGER PRIMARY KEY, utc_ms INTEGER, seed TEXT, tick INTEGER, game_hours REAL
                );
                CREATE INDEX IF NOT EXISTS by_utc ON snapshots(utc_ms);
                CREATE INDEX IF NOT EXISTS by_game ON snapshots(game_hours);
                CREATE TABLE IF NOT EXISTS points (
                    snapshot_id INTEGER REFERENCES snapshots(id), x REAL, y REAL, z REAL, camera INTEGER
                );
                CREATE INDEX IF NOT EXISTS by_snapshot ON points(snapshot_id);
                """;
            command.ExecuteNonQuery();

            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Commit the timestamp and its points together, including empty frames.
    /// </summary>
    static void Save(SqliteConnection db, SampleData sample)
    {
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO snapshots(utc_ms, seed, tick, game_hours) VALUES ($utc, $seed, $tick, $hours) RETURNING id
            """;
        command.Parameters.AddWithValue("$utc", sample.UtcMs);
        command.Parameters.AddWithValue("$seed", sample.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$tick", sample.Tick);
        command.Parameters.AddWithValue("$hours", sample.GameHours);
        long id = (long)command.ExecuteScalar()!;

        SavePoints(command, id, sample);
        transaction.Commit();
    }

    /// <summary>
    /// Reuse the insert and its parameters across all players in this sample.
    /// </summary>
    static void SavePoints(SqliteCommand command, long id, SampleData sample)
    {
        command.CommandText = "INSERT INTO points(snapshot_id, x, y, z, camera) VALUES ($id, $x, $y, $z, $camera)";
        command.Parameters.Clear();
        command.Parameters.AddWithValue("$id", id);
        var x = command.Parameters.Add("$x", SqliteType.Real);
        var y = command.Parameters.Add("$y", SqliteType.Real);
        var z = command.Parameters.Add("$z", SqliteType.Real);
        var camera = command.Parameters.Add("$camera", SqliteType.Integer);

        foreach (var point in sample.Points)
        {
            x.Value = point.Position.X;
            y.Value = point.Position.Y;
            z.Value = point.Position.Z;
            camera.Value = point.Camera;
            command.ExecuteNonQuery();
        }
    }

    #endregion
}
