using System.Globalization;
using System.Threading.Channels;
using Meitou.Content;
using Microsoft.Data.Sqlite;

namespace Meitou.Game.Administration;

/// <summary>
/// Accumulated flow bucket for a UTC day, flow kind, and source key.
/// </summary>
readonly record struct FlowRow(string FlowKind, string Source, long Cats, long Count, long Units);

/// <summary>
/// Accumulated trading volume bucket for one mutually exclusive channel on a UTC day.
/// </summary>
readonly record struct ChannelRow(string Channel, long Cats, long Count, long Units, long DeliveredUnits, long BuybackCats, long BuybackUnits);

/// <summary>
/// Accumulated item cashflow totals for one item record on a UTC day (no cost basis assumed).
/// </summary>
sealed record ItemRow(string Record, string Name, long SellCats, long SellUnits, long SellDeals, long NpcSellCats, long PlayerSellCats,
    long BuyCats, long BuyUnits, long BuyDeals, long BuybackSellRevCats, long BuybackSellRevUnits, long BuybackBuyRevCats, long BuybackBuyRevUnits);

/// <summary>
/// Per-day reconciliation summary between circulating player cats and attributed ledger movements.
/// </summary>
readonly record struct ReconciliationRow(string UtcDay, long StartCats, long EndCats, long InflowsCats, long OutflowsCats,
    long DissolvedExitCats, long UnattributedCats, long BaselineResets);

/// <summary>
/// Point-in-time balance and wealth distribution snapshot.
/// </summary>
readonly record struct BalanceSnapshotRow(long UtcMs, string UtcDay, long Tick, double GameHours, long CirculatingCats, long ActiveFactionCats,
    long ReservedHostCats, long OwnPurseCats, long DissolvedCats, int ActiveFactions, double Gini, long P50Cats, long P90Cats,
    double Top1Share, double Top10Share);

/// <summary>
/// Per-faction daily state and flow counters.
/// </summary>
sealed record FactionDailyRow(string FactionId, string FactionName, long EndCats, long OwnPurseCats, long InflowCats, long OutflowCats,
    long TransferInCats, long TransferOutCats, long TradeDeals, int Characters, int Online, int Members = 0);

/// <summary>
/// Persisted unusual wealth growth alert.
/// </summary>
sealed record EconomyAlertRow(long Id, long UtcMs, string UtcDay, string FactionId, string FactionName, string Kind, long DeltaCats,
    long StartCats, long EndCats, double GrowthRatio, string TopSource, long InflowsCats, long OutflowsCats, long NetTransfersCats, string Detail);

/// <summary>
/// Immutable batch drained from the frame thread to SQLite on the background writer.
/// </summary>
sealed class EconomyFlushBatch
{
    /// <summary>
    /// Monotonic sequence number assigned when flushed, used to clear in-flight batches once committed.
    /// </summary>
    public long Seq { get; init; }

    /// <summary>
    /// UTC calendar date (<c>yyyy-MM-dd</c>) for these delta rows.
    /// </summary>
    public required string UtcDay { get; init; }

    /// <summary>
    /// Daily flow deltas to add into <c>daily_flows</c>.
    /// </summary>
    public required FlowRow[] Flows { get; init; }

    /// <summary>
    /// Daily trade-channel deltas to add into <c>daily_trade_channels</c>.
    /// </summary>
    public required ChannelRow[] Channels { get; init; }

    /// <summary>
    /// Daily item cashflow deltas to add into <c>daily_items</c>.
    /// </summary>
    public required ItemRow[] Items { get; init; }

    /// <summary>
    /// Production and trade deltas from the same interval as the cash flows.
    /// </summary>
    public required GdpRow[] Production { get; init; }

    /// <summary>
    /// Updated daily reconciliation row (absolute values for the day, null when not yet initialized).
    /// </summary>
    public ReconciliationRow? Reconciliation { get; init; }

    /// <summary>
    /// Periodic balance snapshot to insert into <c>snapshots</c> (null on non-snapshot flushes).
    /// </summary>
    public BalanceSnapshotRow? Snapshot { get; init; }

    /// <summary>
    /// Per-faction daily absolute balances and cumulative day flows to upsert.
    /// </summary>
    public required FactionDailyRow[] Factions { get; init; }

    /// <summary>
    /// New unusual wealth growth alerts to insert.
    /// </summary>
    public required EconomyAlertRow[] Alerts { get; init; }

    /// <summary>
    /// When true, delete rows older than the 30-day retention window during this flush.
    /// </summary>
    public bool Prune { get; init; }

    /// <summary>
    /// Cutoff UTC day (<c>yyyy-MM-dd</c>, inclusive) retained when <see cref="Prune"/> is true.
    /// </summary>
    public string PruneMinDay { get; init; } = "";

    /// <summary>
    /// Cutoff Unix milliseconds (inclusive) retained for timestamped tables when <see cref="Prune"/> is true.
    /// </summary>
    public long PruneMinUtcMs { get; init; }
}

/// <summary>
/// Persisted state loaded on startup to continue today's ledger and reconciliation across restarts.
/// </summary>
sealed record EconomySeedState(ReconciliationRow? TodayReconciliation, long? LastEndCats, FactionDailyRow[] TodayFactions,
    EconomyAlertRow[] RecentAlerts);

/// <summary>
/// Persistent 30-day SQLite store (<c>economy.sqlite3</c>) for dedicated server economy statistics. One background writer consumes bounded
/// flush batches; read queries open short-lived WAL connections so requests never block the simulation thread.
/// </summary>
sealed class EconomyStore : IDisposable
{
    #region State and lifetime

    /// <summary>
    /// Number of real UTC calendar days retained across restarts (inclusive of today).
    /// </summary>
    internal const int RetentionDays = 30;

    /// <summary>
    /// Bounded batch queue to cap memory usage if disk I/O stalls.
    /// </summary>
    readonly Channel<EconomyFlushBatch> _queue = Channel.CreateBounded<EconomyFlushBatch>(16);

    /// <summary>
    /// Database file location under the server's dedicated data folder.
    /// </summary>
    readonly string _dbPath = DataFolder.Folder("economy.sqlite3");

    /// <summary>
    /// Single background writer task draining flush batches.
    /// </summary>
    readonly Task _writer;

    /// <summary>
    /// Coordinates SQLite commits with report reads so in-flight batches are never double-counted or missed. Never taken on the simulation thread.
    /// </summary>
    readonly object _dbLock = new();

    /// <summary>
    /// Callback invoked under <see cref="_dbLock"/> after a batch commits, passing its <see cref="EconomyFlushBatch.Seq"/>.
    /// </summary>
    readonly Action<long>? _onCommitted;

    /// <summary>
    /// Logs a full write queue once per outage.
    /// </summary>
    bool _overflow;

    /// <summary>
    /// Initializes schema, prunes expired rows, and starts the background writer.
    /// </summary>
    internal EconomyStore(Action<long>? onCommitted = null)
    {
        _onCommitted = onCommitted;
        EnsureSchemaAndPrune();
        _writer = Task.Run(Drain);
    }

    /// <summary>
    /// Runs a consistent report read synchronized with batch commits so in-flight deltas are never missed or double-counted.
    /// </summary>
    internal T ReadConsistent<T>(Func<T> read)
    {
        lock (_dbLock)
        {
            return read();
        }
    }

    /// <summary>
    /// Queues a flush batch without blocking the frame or simulation thread.
    /// </summary>
    internal void Enqueue(EconomyFlushBatch batch)
    {
        bool full = !_queue.Writer.TryWrite(batch);
        if (full && !_overflow) Console.WriteLine("economy   write queue full, dropping flush batch");

        _overflow = full;
    }

    /// <summary>
    /// Completes the queue and waits for pending batches to commit on graceful shutdown.
    /// </summary>
    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _writer.GetAwaiter().GetResult();
    }

    #endregion

    #region Queries

    /// <summary>
    /// Loads today's reconciliation, the latest recorded end balance, today's faction counters, and recent alerts.
    /// </summary>
    internal EconomySeedState LoadSeed(string todayUtc)
    {
        try
        {
            using var db = Open();
            var today = ReadReconciliation(db, todayUtc);
            long? lastEnd = today?.EndCats ?? ReadLatestEndCats(db);
            var factions = ReadTodayFactions(db, todayUtc);
            var alerts = ReadAlerts(db, minUtcMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - RetentionDays * 86_400_000L, limit: 50);
            return new EconomySeedState(today, lastEnd, factions, alerts);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"economy   could not read seed state: {error.Message}");
            return new EconomySeedState(null, null, [], []);
        }
    }

    /// <summary>
    /// Reads aggregated flow rows across the inclusive UTC day range <paramref name="minDay"/>..<paramref name="maxDay"/>.
    /// </summary>
    internal FlowRow[] ReadFlows(string minDay, string maxDay)
    {
        try
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT flow_kind, source, SUM(cats), SUM(tx_count), SUM(units)
                FROM daily_flows
                WHERE utc_day >= $min AND utc_day <= $max
                GROUP BY flow_kind, source
                ORDER BY flow_kind, SUM(cats) DESC
                """;
            cmd.Parameters.AddWithValue("$min", minDay);
            cmd.Parameters.AddWithValue("$max", maxDay);

            using var rows = cmd.ExecuteReader();
            var list = new List<FlowRow>();
            while (rows.Read())
                list.Add(new FlowRow(rows.GetString(0), rows.GetString(1), rows.GetInt64(2), rows.GetInt64(3), rows.GetInt64(4)));

            return [.. list];
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"economy   read flows failed: {error.Message}");
            return [];
        }
    }

    /// <summary>
    /// Reads aggregated trade channel rows across <paramref name="minDay"/>..<paramref name="maxDay"/>.
    /// </summary>
    internal ChannelRow[] ReadChannels(string minDay, string maxDay)
    {
        try
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT channel, SUM(cats), SUM(tx_count), SUM(units), SUM(delivered_units), SUM(buyback_cats), SUM(buyback_units)
                FROM daily_trade_channels
                WHERE utc_day >= $min AND utc_day <= $max
                GROUP BY channel
                ORDER BY channel
                """;
            cmd.Parameters.AddWithValue("$min", minDay);
            cmd.Parameters.AddWithValue("$max", maxDay);

            using var rows = cmd.ExecuteReader();
            var list = new List<ChannelRow>();
            while (rows.Read())
            {
                list.Add(new ChannelRow(rows.GetString(0), rows.GetInt64(1), rows.GetInt64(2), rows.GetInt64(3),
                    rows.GetInt64(4), rows.GetInt64(5), rows.GetInt64(6)));
            }

            return [.. list];
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"economy   read channels failed: {error.Message}");
            return [];
        }
    }

    /// <summary>
    /// Reads aggregated item rows across <paramref name="minDay"/>..<paramref name="maxDay"/>.
    /// </summary>
    internal ItemRow[] ReadItems(string minDay, string maxDay)
    {
        try
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT item_record, MAX(item_name),
                    SUM(sell_cats), SUM(sell_units), SUM(sell_deals), SUM(npc_sell_cats), SUM(player_sell_cats),
                    SUM(buy_cats), SUM(buy_units), SUM(buy_deals),
                    SUM(buyback_sell_rev_cats), SUM(buyback_sell_rev_units), SUM(buyback_buy_rev_cats), SUM(buyback_buy_rev_units)
                FROM daily_items
                WHERE utc_day >= $min AND utc_day <= $max
                GROUP BY item_record
                """;
            cmd.Parameters.AddWithValue("$min", minDay);
            cmd.Parameters.AddWithValue("$max", maxDay);

            using var rows = cmd.ExecuteReader();
            var list = new List<ItemRow>();
            while (rows.Read())
            {
                list.Add(new ItemRow(rows.GetString(0), rows.GetString(1),
                    rows.GetInt64(2), rows.GetInt64(3), rows.GetInt64(4), rows.GetInt64(5), rows.GetInt64(6),
                    rows.GetInt64(7), rows.GetInt64(8), rows.GetInt64(9),
                    rows.GetInt64(10), rows.GetInt64(11), rows.GetInt64(12), rows.GetInt64(13)));
            }

            return [.. list];
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"economy   read items failed: {error.Message}");
            return [];
        }
    }

    /// <summary>
    /// Reads daily reconciliation rows across <paramref name="minDay"/>..<paramref name="maxDay"/>, oldest first.
    /// </summary>
    internal ReconciliationRow[] ReadReconciliations(string minDay, string maxDay)
    {
        try
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT utc_day, start_cats, end_cats, inflows_cats, outflows_cats, dissolved_exit_cats, unattributed_cats, baseline_resets
                FROM daily_reconciliation
                WHERE utc_day >= $min AND utc_day <= $max
                ORDER BY utc_day ASC
                """;
            cmd.Parameters.AddWithValue("$min", minDay);
            cmd.Parameters.AddWithValue("$max", maxDay);

            using var rows = cmd.ExecuteReader();
            var list = new List<ReconciliationRow>();
            while (rows.Read())
            {
                list.Add(new ReconciliationRow(rows.GetString(0), rows.GetInt64(1), rows.GetInt64(2), rows.GetInt64(3),
                    rows.GetInt64(4), rows.GetInt64(5), rows.GetInt64(6), rows.GetInt64(7)));
            }

            return [.. list];
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"economy   read reconciliations failed: {error.Message}");
            return [];
        }
    }

    /// <summary>
    /// Reads up to <paramref name="limit"/> recent balance snapshots since <paramref name="minUtcMs"/>, oldest first.
    /// </summary>
    internal BalanceSnapshotRow[] ReadSnapshots(long minUtcMs, int limit)
    {
        try
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT utc_ms, utc_day, tick, game_hours, circulating_cats, active_faction_cats, reserved_host_cats, own_purse_cats,
                    dissolved_cats, active_factions, gini, p50_cats, p90_cats, top1_share, top10_share
                FROM (
                    SELECT * FROM snapshots WHERE utc_ms >= $min ORDER BY utc_ms DESC LIMIT $limit
                )
                ORDER BY utc_ms ASC
                """;
            cmd.Parameters.AddWithValue("$min", minUtcMs);
            cmd.Parameters.AddWithValue("$limit", limit);

            using var rows = cmd.ExecuteReader();
            var list = new List<BalanceSnapshotRow>();
            while (rows.Read())
            {
                list.Add(new BalanceSnapshotRow(rows.GetInt64(0), rows.GetString(1), rows.GetInt64(2), rows.GetDouble(3),
                    rows.GetInt64(4), rows.GetInt64(5), rows.GetInt64(6), rows.GetInt64(7), rows.GetInt64(8),
                    rows.GetInt32(9), rows.GetDouble(10), rows.GetInt64(11), rows.GetInt64(12), rows.GetDouble(13), rows.GetDouble(14)));
            }

            return [.. list];
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"economy   read snapshots failed: {error.Message}");
            return [];
        }
    }

    /// <summary>
    /// Reads up to <paramref name="limit"/> newest alerts since <paramref name="minUtcMs"/>.
    /// </summary>
    internal EconomyAlertRow[] ReadAlerts(long minUtcMs, int limit)
    {
        try
        {
            using var db = Open();
            return ReadAlerts(db, minUtcMs, limit);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"economy   read alerts failed: {error.Message}");
            return [];
        }
    }

    /// <summary>
    /// Reads alerts from an open connection, newest first.
    /// </summary>
    static EconomyAlertRow[] ReadAlerts(SqliteConnection db, long minUtcMs, int limit)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT id, utc_ms, utc_day, faction_id, faction_name, kind, delta_cats, start_cats, end_cats, growth_ratio,
                top_source, inflows_cats, outflows_cats, net_transfers_cats, detail
            FROM alerts
            WHERE utc_ms >= $min
            ORDER BY utc_ms DESC, id DESC
            LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$min", minUtcMs);
        cmd.Parameters.AddWithValue("$limit", limit);

        using var rows = cmd.ExecuteReader();
        var list = new List<EconomyAlertRow>();
        while (rows.Read())
        {
            list.Add(new EconomyAlertRow(rows.GetInt64(0), rows.GetInt64(1), rows.GetString(2), rows.GetString(3), rows.GetString(4),
                rows.GetString(5), rows.GetInt64(6), rows.GetInt64(7), rows.GetInt64(8), rows.GetDouble(9),
                rows.GetString(10), rows.GetInt64(11), rows.GetInt64(12), rows.GetInt64(13), rows.GetString(14)));
        }

        return [.. list];
    }

    /// <summary>
    /// Reads one UTC day's reconciliation row, or null when missing.
    /// </summary>
    static ReconciliationRow? ReadReconciliation(SqliteConnection db, string utcDay)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT utc_day, start_cats, end_cats, inflows_cats, outflows_cats, dissolved_exit_cats, unattributed_cats, baseline_resets
            FROM daily_reconciliation
            WHERE utc_day = $day
            """;
        cmd.Parameters.AddWithValue("$day", utcDay);
        using var rows = cmd.ExecuteReader();
        if (!rows.Read()) return null;

        return new ReconciliationRow(rows.GetString(0), rows.GetInt64(1), rows.GetInt64(2), rows.GetInt64(3),
            rows.GetInt64(4), rows.GetInt64(5), rows.GetInt64(6), rows.GetInt64(7));
    }

    /// <summary>
    /// Reads the most recent recorded end balance across all days, or null on an empty database.
    /// </summary>
    static long? ReadLatestEndCats(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT end_cats FROM daily_reconciliation ORDER BY utc_day DESC LIMIT 1";
        return cmd.ExecuteScalar() is long value ? value : null;
    }

    /// <summary>
    /// Reads faction daily counters stored for <paramref name="utcDay"/>.
    /// </summary>
    static FactionDailyRow[] ReadTodayFactions(SqliteConnection db, string utcDay)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT faction_id, faction_name, end_cats, own_purse_cats, inflow_cats, outflow_cats,
                transfer_in_cats, transfer_out_cats, trade_deals, characters, online
            FROM faction_daily
            WHERE utc_day = $day
            """;
        cmd.Parameters.AddWithValue("$day", utcDay);
        using var rows = cmd.ExecuteReader();
        var list = new List<FactionDailyRow>();
        while (rows.Read())
        {
            list.Add(new FactionDailyRow(rows.GetString(0), rows.GetString(1), rows.GetInt64(2), rows.GetInt64(3),
                rows.GetInt64(4), rows.GetInt64(5), rows.GetInt64(6), rows.GetInt64(7), rows.GetInt64(8),
                rows.GetInt32(9), rows.GetInt32(10)));
        }

        return [.. list];
    }

    #endregion

    #region Player GDP

    /// <summary>
    /// Read daily player production, including the comparison period when still retained.
    /// </summary>
    internal List<GdpRow> ReadProduction(string first, string last)
    {
        try
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT utc_day, faction_id, faction_name, mining, agriculture, manufacturing, construction, imports, exports
                FROM player_gdp WHERE utc_day BETWEEN $first AND $last ORDER BY utc_day, faction_id
                """;
            cmd.Parameters.AddWithValue("$first", first);
            cmd.Parameters.AddWithValue("$last", last);

            using var reader = cmd.ExecuteReader();
            var result = new List<GdpRow>();
            while (reader.Read())
            {
                result.Add(new GdpRow(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetDouble(3), reader.GetDouble(4), reader.GetDouble(5), reader.GetDouble(6), reader.GetInt64(7), reader.GetInt64(8)));
            }

            return result;
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"economy   read production failed: {error.Message}");
            return [];
        }
    }

    /// <summary>
    /// Commit production in the same transaction as the corresponding trade flows.
    /// </summary>
    static void SaveProduction(SqliteConnection db, SqliteTransaction tx, GdpRow[] rows)
    {
        if (rows.Length == 0) return;

        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO player_gdp(utc_day, faction_id, faction_name, mining, agriculture, manufacturing, construction, imports, exports)
            VALUES ($day, $id, $name, $mining, $farm, $industry, $built, $imports, $exports)
            ON CONFLICT(utc_day, faction_id) DO UPDATE SET
                faction_name = excluded.faction_name,
                mining = mining + excluded.mining,
                agriculture = agriculture + excluded.agriculture,
                manufacturing = manufacturing + excluded.manufacturing,
                construction = construction + excluded.construction,
                imports = imports + excluded.imports,
                exports = exports + excluded.exports
            """;

        foreach (var row in rows)
        {
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$day", row.Day);
            cmd.Parameters.AddWithValue("$id", row.Id);
            cmd.Parameters.AddWithValue("$name", row.Name);
            cmd.Parameters.AddWithValue("$mining", row.Mining);
            cmd.Parameters.AddWithValue("$farm", row.Agriculture);
            cmd.Parameters.AddWithValue("$industry", row.Manufacturing);
            cmd.Parameters.AddWithValue("$built", row.Construction);
            cmd.Parameters.AddWithValue("$imports", row.Imports);
            cmd.Parameters.AddWithValue("$exports", row.Exports);
            cmd.ExecuteNonQuery();
        }
    }

    #endregion

    #region Writer and schema

    /// <summary>
    /// Opens a fresh WAL connection without pooling so readers and writers coexist safely.
    /// </summary>
    SqliteConnection Open()
    {
        Directory.CreateDirectory(DataFolder.Root);
        var settings = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            DefaultTimeout = 1,
            Pooling = false,
        };
        var db = new SqliteConnection(settings.ToString());
        db.Open();
        return db;
    }

    /// <summary>
    /// Creates tables and prunes entries older than <see cref="RetentionDays"/> on startup.
    /// </summary>
    void EnsureSchemaAndPrune()
    {
        try
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS daily_flows (
                    utc_day TEXT, flow_kind TEXT, source TEXT, cats INTEGER, tx_count INTEGER, units INTEGER,
                    PRIMARY KEY (utc_day, flow_kind, source)
                );
                CREATE TABLE IF NOT EXISTS daily_trade_channels (
                    utc_day TEXT, channel TEXT, cats INTEGER, tx_count INTEGER, units INTEGER,
                    delivered_units INTEGER, buyback_cats INTEGER, buyback_units INTEGER,
                    PRIMARY KEY (utc_day, channel)
                );
                CREATE TABLE IF NOT EXISTS daily_items (
                    utc_day TEXT, item_record TEXT, item_name TEXT,
                    sell_cats INTEGER, sell_units INTEGER, sell_deals INTEGER, npc_sell_cats INTEGER, player_sell_cats INTEGER,
                    buy_cats INTEGER, buy_units INTEGER, buy_deals INTEGER,
                    buyback_sell_rev_cats INTEGER, buyback_sell_rev_units INTEGER,
                    buyback_buy_rev_cats INTEGER, buyback_buy_rev_units INTEGER,
                    PRIMARY KEY (utc_day, item_record)
                );
                CREATE TABLE IF NOT EXISTS daily_reconciliation (
                    utc_day TEXT PRIMARY KEY, start_cats INTEGER, end_cats INTEGER,
                    inflows_cats INTEGER, outflows_cats INTEGER, dissolved_exit_cats INTEGER,
                    unattributed_cats INTEGER, baseline_resets INTEGER
                );
                CREATE TABLE IF NOT EXISTS snapshots (
                    utc_ms INTEGER PRIMARY KEY, utc_day TEXT, tick INTEGER, game_hours REAL,
                    circulating_cats INTEGER, active_faction_cats INTEGER, reserved_host_cats INTEGER,
                    own_purse_cats INTEGER, dissolved_cats INTEGER, active_factions INTEGER,
                    gini REAL, p50_cats INTEGER, p90_cats INTEGER, top1_share REAL, top10_share REAL
                );
                CREATE INDEX IF NOT EXISTS snapshots_by_day ON snapshots(utc_day);
                CREATE TABLE IF NOT EXISTS player_gdp (
                    utc_day TEXT, faction_id TEXT, faction_name TEXT,
                    mining REAL, agriculture REAL, manufacturing REAL, construction REAL, imports INTEGER, exports INTEGER,
                    PRIMARY KEY (utc_day, faction_id)
                );
                CREATE TABLE IF NOT EXISTS faction_daily (
                    utc_day TEXT, faction_id TEXT, faction_name TEXT, end_cats INTEGER, own_purse_cats INTEGER,
                    inflow_cats INTEGER, outflow_cats INTEGER, transfer_in_cats INTEGER, transfer_out_cats INTEGER,
                    trade_deals INTEGER, characters INTEGER, online INTEGER,
                    PRIMARY KEY (utc_day, faction_id)
                );
                CREATE TABLE IF NOT EXISTS alerts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT, utc_ms INTEGER, utc_day TEXT,
                    faction_id TEXT, faction_name TEXT, kind TEXT,
                    delta_cats INTEGER, start_cats INTEGER, end_cats INTEGER, growth_ratio REAL,
                    top_source TEXT, inflows_cats INTEGER, outflows_cats INTEGER, net_transfers_cats INTEGER, detail TEXT
                );
                CREATE INDEX IF NOT EXISTS alerts_by_utc ON alerts(utc_ms);
                """;
            cmd.ExecuteNonQuery();

            string minDay = MinRetainedDay(DateTime.UtcNow);
            long minUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - RetentionDays * 86_400_000L;
            Prune(db, null, minDay, minUtcMs);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"economy   could not initialize database: {error.Message}");
        }
    }

    /// <summary>
    /// Computes the oldest UTC calendar date (<c>yyyy-MM-dd</c>) retained under the 30-day window.
    /// </summary>
    internal static string MinRetainedDay(DateTime utcNow) =>
        utcNow.Date.AddDays(-(RetentionDays - 1)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Drains queued flush batches sequentially, reopening after transient storage errors.
    /// </summary>
    async Task Drain()
    {
        SqliteConnection? db = null;
        bool failed = false;
        await foreach (var batch in _queue.Reader.ReadAllAsync())
        {
            try
            {
                db ??= Open();
                lock (_dbLock)
                {
                    WriteBatch(db, batch);
                    _onCommitted?.Invoke(batch.Seq);
                }

                failed = false;
            }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
            {
                db?.Dispose();
                db = null;
                if (!failed) Console.WriteLine($"economy   dropping flush batches until storage recovers: {error.Message}");

                failed = true;
            }
        }

        db?.Dispose();
    }

    /// <summary>
    /// Commits one flush batch atomically in a single transaction.
    /// </summary>
    static void WriteBatch(SqliteConnection db, EconomyFlushBatch batch)
    {
        using var tx = db.BeginTransaction();
        SaveFlows(db, tx, batch.UtcDay, batch.Flows);
        SaveChannels(db, tx, batch.UtcDay, batch.Channels);
        SaveItems(db, tx, batch.UtcDay, batch.Items);
        SaveProduction(db, tx, batch.Production);
        if (batch.Reconciliation is { } rec) SaveReconciliation(db, tx, rec);
        if (batch.Snapshot is { } snap) SaveSnapshot(db, tx, snap);
        SaveFactions(db, tx, batch.UtcDay, batch.Factions);
        SaveAlerts(db, tx, batch.Alerts);
        if (batch.Prune) Prune(db, tx, batch.PruneMinDay, batch.PruneMinUtcMs);
        tx.Commit();
    }

    /// <summary>
    /// Adds daily flow delta rows into <c>daily_flows</c>.
    /// </summary>
    static void SaveFlows(SqliteConnection db, SqliteTransaction tx, string day, FlowRow[] rows)
    {
        if (rows.Length == 0) return;

        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO daily_flows(utc_day, flow_kind, source, cats, tx_count, units)
            VALUES ($day, $kind, $source, $cats, $count, $units)
            ON CONFLICT(utc_day, flow_kind, source) DO UPDATE SET
                cats = cats + excluded.cats,
                tx_count = tx_count + excluded.tx_count,
                units = units + excluded.units
            """;
        foreach (var r in rows)
        {
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$day", day);
            cmd.Parameters.AddWithValue("$kind", r.FlowKind);
            cmd.Parameters.AddWithValue("$source", r.Source);
            cmd.Parameters.AddWithValue("$cats", r.Cats);
            cmd.Parameters.AddWithValue("$count", r.Count);
            cmd.Parameters.AddWithValue("$units", r.Units);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Adds daily trade channel delta rows into <c>daily_trade_channels</c>.
    /// </summary>
    static void SaveChannels(SqliteConnection db, SqliteTransaction tx, string day, ChannelRow[] rows)
    {
        if (rows.Length == 0) return;

        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO daily_trade_channels(utc_day, channel, cats, tx_count, units, delivered_units, buyback_cats, buyback_units)
            VALUES ($day, $channel, $cats, $count, $units, $delivered, $bbCats, $bbUnits)
            ON CONFLICT(utc_day, channel) DO UPDATE SET
                cats = cats + excluded.cats,
                tx_count = tx_count + excluded.tx_count,
                units = units + excluded.units,
                delivered_units = delivered_units + excluded.delivered_units,
                buyback_cats = buyback_cats + excluded.buyback_cats,
                buyback_units = buyback_units + excluded.buyback_units
            """;
        foreach (var r in rows)
        {
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$day", day);
            cmd.Parameters.AddWithValue("$channel", r.Channel);
            cmd.Parameters.AddWithValue("$cats", r.Cats);
            cmd.Parameters.AddWithValue("$count", r.Count);
            cmd.Parameters.AddWithValue("$units", r.Units);
            cmd.Parameters.AddWithValue("$delivered", r.DeliveredUnits);
            cmd.Parameters.AddWithValue("$bbCats", r.BuybackCats);
            cmd.Parameters.AddWithValue("$bbUnits", r.BuybackUnits);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Adds daily item cashflow delta rows into <c>daily_items</c>.
    /// </summary>
    static void SaveItems(SqliteConnection db, SqliteTransaction tx, string day, ItemRow[] rows)
    {
        if (rows.Length == 0) return;

        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO daily_items(utc_day, item_record, item_name,
                sell_cats, sell_units, sell_deals, npc_sell_cats, player_sell_cats,
                buy_cats, buy_units, buy_deals,
                buyback_sell_rev_cats, buyback_sell_rev_units, buyback_buy_rev_cats, buyback_buy_rev_units)
            VALUES ($day, $rec, $name, $sc, $su, $sd, $nsc, $psc, $bc, $bu, $bd, $bsrc, $bsru, $bbrc, $bbru)
            ON CONFLICT(utc_day, item_record) DO UPDATE SET
                item_name = excluded.item_name,
                sell_cats = sell_cats + excluded.sell_cats,
                sell_units = sell_units + excluded.sell_units,
                sell_deals = sell_deals + excluded.sell_deals,
                npc_sell_cats = npc_sell_cats + excluded.npc_sell_cats,
                player_sell_cats = player_sell_cats + excluded.player_sell_cats,
                buy_cats = buy_cats + excluded.buy_cats,
                buy_units = buy_units + excluded.buy_units,
                buy_deals = buy_deals + excluded.buy_deals,
                buyback_sell_rev_cats = buyback_sell_rev_cats + excluded.buyback_sell_rev_cats,
                buyback_sell_rev_units = buyback_sell_rev_units + excluded.buyback_sell_rev_units,
                buyback_buy_rev_cats = buyback_buy_rev_cats + excluded.buyback_buy_rev_cats,
                buyback_buy_rev_units = buyback_buy_rev_units + excluded.buyback_buy_rev_units
            """;
        foreach (var r in rows)
        {
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$day", day);
            cmd.Parameters.AddWithValue("$rec", r.Record);
            cmd.Parameters.AddWithValue("$name", r.Name);
            cmd.Parameters.AddWithValue("$sc", r.SellCats);
            cmd.Parameters.AddWithValue("$su", r.SellUnits);
            cmd.Parameters.AddWithValue("$sd", r.SellDeals);
            cmd.Parameters.AddWithValue("$nsc", r.NpcSellCats);
            cmd.Parameters.AddWithValue("$psc", r.PlayerSellCats);
            cmd.Parameters.AddWithValue("$bc", r.BuyCats);
            cmd.Parameters.AddWithValue("$bu", r.BuyUnits);
            cmd.Parameters.AddWithValue("$bd", r.BuyDeals);
            cmd.Parameters.AddWithValue("$bsrc", r.BuybackSellRevCats);
            cmd.Parameters.AddWithValue("$bsru", r.BuybackSellRevUnits);
            cmd.Parameters.AddWithValue("$bbrc", r.BuybackBuyRevCats);
            cmd.Parameters.AddWithValue("$bbru", r.BuybackBuyRevUnits);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Replaces today's reconciliation summary with the latest cumulative totals.
    /// </summary>
    static void SaveReconciliation(SqliteConnection db, SqliteTransaction tx, ReconciliationRow r)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO daily_reconciliation(utc_day, start_cats, end_cats, inflows_cats, outflows_cats,
                dissolved_exit_cats, unattributed_cats, baseline_resets)
            VALUES ($day, $start, $end, $in, $out, $diss, $unattr, $resets)
            ON CONFLICT(utc_day) DO UPDATE SET
                start_cats = excluded.start_cats,
                end_cats = excluded.end_cats,
                inflows_cats = excluded.inflows_cats,
                outflows_cats = excluded.outflows_cats,
                dissolved_exit_cats = excluded.dissolved_exit_cats,
                unattributed_cats = excluded.unattributed_cats,
                baseline_resets = excluded.baseline_resets
            """;
        cmd.Parameters.AddWithValue("$day", r.UtcDay);
        cmd.Parameters.AddWithValue("$start", r.StartCats);
        cmd.Parameters.AddWithValue("$end", r.EndCats);
        cmd.Parameters.AddWithValue("$in", r.InflowsCats);
        cmd.Parameters.AddWithValue("$out", r.OutflowsCats);
        cmd.Parameters.AddWithValue("$diss", r.DissolvedExitCats);
        cmd.Parameters.AddWithValue("$unattr", r.UnattributedCats);
        cmd.Parameters.AddWithValue("$resets", r.BaselineResets);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Inserts one periodic balance and wealth distribution snapshot.
    /// </summary>
    static void SaveSnapshot(SqliteConnection db, SqliteTransaction tx, BalanceSnapshotRow s)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO snapshots(utc_ms, utc_day, tick, game_hours, circulating_cats, active_faction_cats,
                reserved_host_cats, own_purse_cats, dissolved_cats, active_factions, gini, p50_cats, p90_cats, top1_share, top10_share)
            VALUES ($utc, $day, $tick, $hours, $circ, $act, $res, $own, $diss, $count, $gini, $p50, $p90, $t1, $t10)
            """;
        cmd.Parameters.AddWithValue("$utc", s.UtcMs);
        cmd.Parameters.AddWithValue("$day", s.UtcDay);
        cmd.Parameters.AddWithValue("$tick", s.Tick);
        cmd.Parameters.AddWithValue("$hours", s.GameHours);
        cmd.Parameters.AddWithValue("$circ", s.CirculatingCats);
        cmd.Parameters.AddWithValue("$act", s.ActiveFactionCats);
        cmd.Parameters.AddWithValue("$res", s.ReservedHostCats);
        cmd.Parameters.AddWithValue("$own", s.OwnPurseCats);
        cmd.Parameters.AddWithValue("$diss", s.DissolvedCats);
        cmd.Parameters.AddWithValue("$count", s.ActiveFactions);
        cmd.Parameters.AddWithValue("$gini", s.Gini);
        cmd.Parameters.AddWithValue("$p50", s.P50Cats);
        cmd.Parameters.AddWithValue("$p90", s.P90Cats);
        cmd.Parameters.AddWithValue("$t1", s.Top1Share);
        cmd.Parameters.AddWithValue("$t10", s.Top10Share);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Upserts cumulative daily balances and flow totals for each active faction.
    /// </summary>
    static void SaveFactions(SqliteConnection db, SqliteTransaction tx, string day, FactionDailyRow[] rows)
    {
        if (rows.Length == 0) return;

        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO faction_daily(utc_day, faction_id, faction_name, end_cats, own_purse_cats,
                inflow_cats, outflow_cats, transfer_in_cats, transfer_out_cats, trade_deals, characters, online)
            VALUES ($day, $id, $name, $end, $own, $in, $out, $tin, $tout, $deals, $chars, $online)
            ON CONFLICT(utc_day, faction_id) DO UPDATE SET
                faction_name = excluded.faction_name,
                end_cats = excluded.end_cats,
                own_purse_cats = excluded.own_purse_cats,
                inflow_cats = excluded.inflow_cats,
                outflow_cats = excluded.outflow_cats,
                transfer_in_cats = excluded.transfer_in_cats,
                transfer_out_cats = excluded.transfer_out_cats,
                trade_deals = excluded.trade_deals,
                characters = excluded.characters,
                online = excluded.online
            """;
        foreach (var r in rows)
        {
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$day", day);
            cmd.Parameters.AddWithValue("$id", r.FactionId);
            cmd.Parameters.AddWithValue("$name", r.FactionName);
            cmd.Parameters.AddWithValue("$end", r.EndCats);
            cmd.Parameters.AddWithValue("$own", r.OwnPurseCats);
            cmd.Parameters.AddWithValue("$in", r.InflowCats);
            cmd.Parameters.AddWithValue("$out", r.OutflowCats);
            cmd.Parameters.AddWithValue("$tin", r.TransferInCats);
            cmd.Parameters.AddWithValue("$tout", r.TransferOutCats);
            cmd.Parameters.AddWithValue("$deals", r.TradeDeals);
            cmd.Parameters.AddWithValue("$chars", r.Characters);
            cmd.Parameters.AddWithValue("$online", r.Online);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Inserts newly detected unusual wealth growth alerts.
    /// </summary>
    static void SaveAlerts(SqliteConnection db, SqliteTransaction tx, EconomyAlertRow[] rows)
    {
        if (rows.Length == 0) return;

        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO alerts(utc_ms, utc_day, faction_id, faction_name, kind, delta_cats, start_cats, end_cats,
                growth_ratio, top_source, inflows_cats, outflows_cats, net_transfers_cats, detail)
            VALUES ($utc, $day, $id, $name, $kind, $delta, $start, $end, $ratio, $source, $in, $out, $tx, $detail)
            """;
        foreach (var r in rows)
        {
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$utc", r.UtcMs);
            cmd.Parameters.AddWithValue("$day", r.UtcDay);
            cmd.Parameters.AddWithValue("$id", r.FactionId);
            cmd.Parameters.AddWithValue("$name", r.FactionName);
            cmd.Parameters.AddWithValue("$kind", r.Kind);
            cmd.Parameters.AddWithValue("$delta", r.DeltaCats);
            cmd.Parameters.AddWithValue("$start", r.StartCats);
            cmd.Parameters.AddWithValue("$end", r.EndCats);
            cmd.Parameters.AddWithValue("$ratio", r.GrowthRatio);
            cmd.Parameters.AddWithValue("$source", r.TopSource);
            cmd.Parameters.AddWithValue("$in", r.InflowsCats);
            cmd.Parameters.AddWithValue("$out", r.OutflowsCats);
            cmd.Parameters.AddWithValue("$tx", r.NetTransfersCats);
            cmd.Parameters.AddWithValue("$detail", r.Detail);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Removes rows older than the 30-day retention window from every table.
    /// </summary>
    static void Prune(SqliteConnection db, SqliteTransaction? tx, string minDay, long minUtcMs)
    {
        string[] dayTables = ["daily_flows", "daily_trade_channels", "daily_items", "daily_reconciliation", "faction_daily", "player_gdp"];
        foreach (string table in dayTables)
        {
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {table} WHERE utc_day < $min";
            cmd.Parameters.AddWithValue("$min", minDay);
            cmd.ExecuteNonQuery();
        }

        string[] tsTables = ["snapshots", "alerts"];
        foreach (string table in tsTables)
        {
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {table} WHERE utc_ms < $min";
            cmd.Parameters.AddWithValue("$min", minUtcMs);
            cmd.ExecuteNonQuery();
        }
    }

    #endregion
}
