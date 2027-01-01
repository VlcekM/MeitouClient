using System.Text.Json;
using System.Security.Cryptography;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Microsoft.Data.Sqlite;

namespace Meitou.Game.Administration;

/// <summary>
/// Administration records. Times are UTC ticks to preserve sub-millisecond precision across imports.
/// </summary>
internal sealed class ServerTables(SqliteConnection connection, SqliteTransaction? transaction = null)
{
    #region Commands

    /// <summary>
    /// Bind all statements to the caller's transaction.
    /// </summary>
    SqliteCommand Command(string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    /// <summary>
    /// SQLite version counters.
    /// </summary>
    internal long Number(string sql)
    {
        using var command = Command(sql);
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>
    /// Whether <paramref name="table"/> already has a column named <paramref name="column"/>.
    /// </summary>
    internal bool HasColumn(string table, string column) =>
        Rows($"PRAGMA table_info({table})", r => r.GetString(1)).Any(c => string.Equals(c, column, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Bind values separately from the statement.
    /// </summary>
    internal int Execute(string sql, params object?[] values)
    {
        using var command = Command(sql);
        for (int i = 0; i < values.Length; i++) command.Parameters.AddWithValue($"$p{i}", values[i] ?? DBNull.Value);

        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// Closes each reader before moving to the next table.
    /// </summary>
    List<T> Rows<T>(string sql, Func<SqliteDataReader, T> read, params object?[] values)
    {
        using var command = Command(sql);
        for (int i = 0; i < values.Length; i++) command.Parameters.AddWithValue($"$p{i}", values[i] ?? DBNull.Value);

        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));

        return rows;
    }

    /// <summary>
    /// Required timestamp.
    /// </summary>
    static DateTime Time(SqliteDataReader r, int column) => new(r.GetInt64(column), DateTimeKind.Utc);

    /// <summary>
    /// Optional timestamp.
    /// </summary>
    static DateTime? OptionalTime(SqliteDataReader r, int column) => r.IsDBNull(column) ? null : Time(r, column);

    /// <summary>
    /// Optional text.
    /// </summary>
    static string? OptionalText(SqliteDataReader r, int column) => r.IsDBNull(column) ? null : r.GetString(column);

    /// <summary>
    /// Version one, created together with the legacy rows.
    /// </summary>
    internal void Create() => Execute("""
        CREATE TABLE tickets(id INTEGER PRIMARY KEY, owner TEXT NOT NULL, name TEXT NOT NULL, request TEXT NOT NULL,
            at INTEGER NOT NULL, reply TEXT NOT NULL, responder TEXT, resolved INTEGER, acknowledged INTEGER NOT NULL, discord_message TEXT, details TEXT);
        CREATE UNIQUE INDEX open_ticket ON tickets(owner) WHERE reply='';
        CREATE TABLE bans(player TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, reason TEXT NOT NULL, actor TEXT NOT NULL,
            actor_name TEXT NOT NULL, at INTEGER NOT NULL, until INTEGER, ip TEXT);
        CREATE TABLE mutes(player TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, actor TEXT NOT NULL, actor_name TEXT NOT NULL, at INTEGER NOT NULL,
            until INTEGER);
        CREATE TABLE warnings(id INTEGER PRIMARY KEY, player TEXT NOT NULL, name TEXT NOT NULL, reason TEXT NOT NULL,
            actor TEXT NOT NULL, actor_name TEXT NOT NULL, at INTEGER NOT NULL, seen INTEGER);
        CREATE TABLE rules_accepted(player TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, hash TEXT NOT NULL, at INTEGER NOT NULL);
        CREATE TABLE chat_settings(id INTEGER PRIMARY KEY CHECK(id=1), next_id INTEGER NOT NULL, player_channels INTEGER, global_opt_out INTEGER);
        CREATE TABLE channels(id INTEGER PRIMARY KEY, name TEXT NOT NULL, admin INTEGER NOT NULL, owner TEXT NOT NULL, owner_name TEXT NOT NULL,
            default_joined INTEGER NOT NULL, opt_out INTEGER NOT NULL, invite_only INTEGER NOT NULL, salt TEXT NOT NULL, password_hash TEXT NOT NULL);
        CREATE TABLE channel_members(channel INTEGER NOT NULL, kind TEXT NOT NULL, player TEXT NOT NULL, PRIMARY KEY(channel,kind,player));
        """);

    #endregion

    #region Admin access

    /// <summary>
    /// Invalidate remembered access before accepting connections after a password change. The server checks its own configuration once per start.
    /// </summary>
    internal void CheckAdminPassword(string? password)
    {
        var saved = Rows("SELECT salt,verifier FROM admin_password", r => (Salt: (byte[])r[0], Verifier: (byte[])r[1])).SingleOrDefault();
        if (!string.IsNullOrEmpty(password) && saved.Salt is not null &&
            CryptographicOperations.FixedTimeEquals(saved.Verifier, Verifier(password, saved.Salt))) return;

        Execute("UPDATE admin_logins SET granted=0 WHERE granted<>0");
        Execute("DELETE FROM admin_password");
        if (string.IsNullOrEmpty(password)) return;

        byte[] salt = RandomNumberGenerator.GetBytes(16);
        Execute("INSERT INTO admin_password VALUES($p0,$p1)", salt, Verifier(password, salt));
    }

    /// <summary>
    /// Salted password change detector, independent of the network challenge.
    /// </summary>
    static byte[] Verifier(string password, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32);

    /// <summary>
    /// A first login needs authentication and starts with blue enabled.
    /// </summary>
    internal (bool Granted, bool Blue) Admin(string login, string key)
    {
        using var command = Command("SELECT granted,blue FROM admin_logins WHERE login=$login AND signing_key=$key");
        command.Parameters.AddWithValue("$login", login);
        command.Parameters.AddWithValue("$key", key);
        using var reader = command.ExecuteReader();

        return reader.Read() ? (reader.GetBoolean(0), reader.GetBoolean(1)) : (false, true);
    }

    /// <summary>
    /// Revokes remembered admin access for every signing key belonging to <paramref name="login"/>.
    /// </summary>
    internal void RevokeAdmin(string login) => Execute("UPDATE admin_logins SET granted=0 WHERE login=$p0 AND granted<>0", login);

    /// <summary>
    /// Logins that currently have at least one remembered admin grant.
    /// </summary>
    internal HashSet<string> AdminLogins() =>
        [.. Rows("SELECT DISTINCT login FROM admin_logins WHERE granted<>0", r => r.GetString(0))];

    #endregion

    #region Tickets

    /// <summary>
    /// Preserve the ticket allocator's ordering.
    /// </summary>
    internal List<SupportTicket> Tickets() => Rows(
        "SELECT id, owner, name, request, at, reply, responder, resolved, acknowledged, details FROM tickets ORDER BY id", r =>
            new SupportTicket(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), Time(r, 4), r.GetString(5),
                OptionalText(r, 6), OptionalTime(r, 7), r.GetBoolean(8))
            {
                Details = OptionalText(r, 9) is { } json ? JsonSerializer.Deserialize<TicketDetails>(json) ?? throw new JsonException() : new(),
            });

    /// <summary>
    /// Insert without overwriting an existing request.
    /// </summary>
    internal void InsertTicket(SupportTicket t) =>
        Execute("""
            INSERT INTO tickets(id, owner, name, request, at, reply, responder, resolved, acknowledged, details)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9)
            """, t.Id, t.Owner, t.Name, t.Request, t.At.Ticks, t.Reply, t.By, t.Resolved?.Ticks, t.Read, JsonSerializer.Serialize(t.Details));

    /// <summary>
    /// Returns the stored Discord webhook message ID for ticket <paramref name="id"/>, if any.
    /// </summary>
    internal string? TicketMessage(int id) =>
        Rows("SELECT discord_message FROM tickets WHERE id=$p0", r => OptionalText(r, 0), id).FirstOrDefault();

    /// <summary>
    /// Stores or clears the Discord webhook message ID for ticket <paramref name="id"/>.
    /// </summary>
    internal void SetTicketMessage(int id, string? messageId) =>
        Execute("UPDATE tickets SET discord_message=$p1 WHERE id=$p0", id, messageId);

    /// <summary>
    /// Update the conversation atomically without replacing its webhook reference.
    /// </summary>
    internal void ChangeTicket(SupportTicket t, int? removed)
    {
        if (removed.HasValue) Execute("DELETE FROM tickets WHERE id=$p0 AND owner=$p1", removed, t.Owner);
        if (t.Id > Number("SELECT COALESCE(MAX(id), 0) FROM tickets"))
        {
            InsertTicket(t);
            return;
        }

        int changed = Execute("""
            UPDATE tickets SET reply=$p2,responder=$p3,resolved=$p4,acknowledged=$p5,details=$p6
            WHERE id=$p0 AND owner=$p1
            """, t.Id, t.Owner, t.Reply, t.By, t.Resolved?.Ticks, t.Read, JsonSerializer.Serialize(t.Details));

        if (changed != 1) throw new IOException("Ticket changed outside the server.");
    }

    #endregion

    #region Moderation

    /// <summary>
    /// The hub resolves overlapping IP bans in insertion order.
    /// </summary>
    internal ModerationFile.Content Moderation() => new()
    {
        Bans = Rows("SELECT * FROM bans ORDER BY rowid", r =>
            new BanRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), Time(r, 5), OptionalTime(r, 6), OptionalText(r, 7))),
        Mutes = Rows("SELECT player, name, actor, actor_name, at, until FROM mutes", r =>
            new MuteRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), Time(r, 4), OptionalTime(r, 5))),
        Warnings = Rows("SELECT * FROM warnings ORDER BY id", r =>
            new WarningRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), Time(r, 6), OptionalTime(r, 7))),
        RulesAccepted = Rows("SELECT * FROM rules_accepted", r =>
            new RulesAcceptanceRecord(r.GetString(0), r.GetString(1), r.GetString(2), Time(r, 3))),
    };

    /// <summary>
    /// Only changed records are written, including expired ban removals.
    /// </summary>
    internal void Moderate(ModerationFile.Content before, ModerationFile.Content after)
    {
        Sync(before.Bans, after.Bans, b => Execute("DELETE FROM bans WHERE player=$p0", b.PlayerId),
            b => Execute("INSERT INTO bans VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)",
                b.PlayerId, b.Name, b.Reason, b.By, b.ByName, b.At.Ticks, b.Until?.Ticks, b.Ip));
        Sync(before.Mutes, after.Mutes, m => Execute("DELETE FROM mutes WHERE player=$p0", m.PlayerId),
            m => Execute("INSERT INTO mutes(player, name, actor, actor_name, at, until) VALUES($p0,$p1,$p2,$p3,$p4,$p5)",
                m.PlayerId, m.Name, m.By, m.ByName, m.At.Ticks, m.Until?.Ticks));
        Sync(before.Warnings, after.Warnings, w => Execute("DELETE FROM warnings WHERE id=$p0", w.Id),
            w => Execute("INSERT INTO warnings VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)",
                w.Id, w.PlayerId, w.Name, w.Reason, w.By, w.ByName, w.At.Ticks, w.SeenAt?.Ticks));
        Sync(before.RulesAccepted, after.RulesAccepted, a => Execute("DELETE FROM rules_accepted WHERE player=$p0", a.PlayerId),
            a => Execute("INSERT INTO rules_accepted VALUES($p0,$p1,$p2,$p3)", a.PlayerId, a.Name, a.Hash, a.At.Ticks));
    }

    /// <summary>
    /// Remove old versions before inserting replacements with the same primary key.
    /// </summary>
    static void Sync<T>(List<T> before, List<T> after, Action<T> remove, Action<T> insert)
    {
        foreach (var record in before.Except(after)) remove(record);

        var existing = before.ToHashSet();
        foreach (var record in after)
        {
            if (record is null) throw new IOException("Empty moderation record.");
            if (!existing.Contains(record)) insert(record);
        }
    }

    /// <summary>
    /// The name index uses SQLite's default case-sensitive binary comparison.
    /// </summary>
    internal List<string> PlayersNamed(string name) => Rows("SELECT player FROM players_seen WHERE name=$p0", r => r.GetString(0), name);

    /// <summary>
    /// Keeps the last non-empty name and last routable IP recorded for <paramref name="playerId"/>.
    /// </summary>
    internal void RememberPlayer(string playerId, string name, string? ip, DateTime at) => Execute("""
        INSERT INTO players_seen VALUES($p0,$p1,$p2,$p3)
        ON CONFLICT(player) DO UPDATE SET
            name = CASE WHEN excluded.name <> '' THEN excluded.name ELSE players_seen.name END,
            ip = coalesce(excluded.ip, players_seen.ip),
            last_seen = excluded.last_seen
        """, playerId, name, ip, at.Ticks);

    /// <summary>
    /// Reads the latest known name and IP for <paramref name="playerId"/> from <c>players_seen</c>, falling back to existing history tables.
    /// </summary>
    internal (string? Name, string? Ip) LastSeenPlayer(string playerId)
    {
        var seen = Rows("SELECT name, ip FROM players_seen WHERE player=$p0",
            r => (Name: r.GetString(0), Ip: OptionalText(r, 1)), playerId).FirstOrDefault();
        string? name = !string.IsNullOrEmpty(seen.Name) ? seen.Name : FallbackPlayerName(playerId);
        string? ip = !string.IsNullOrEmpty(seen.Ip) ? seen.Ip : FallbackPlayerIp(playerId);
        return (name, ip);
    }

    /// <summary>
    /// Looks up the newest non-empty name recorded across rules acceptances, tickets, warnings, mutes and bans.
    /// </summary>
    string? FallbackPlayerName(string playerId) => Rows("""
        SELECT name FROM (
            SELECT name, at FROM rules_accepted WHERE player=$p0 AND name<>''
            UNION ALL SELECT name, at FROM tickets WHERE owner=$p0 AND name<>''
            UNION ALL SELECT name, at FROM warnings WHERE player=$p0 AND name<>''
            UNION ALL SELECT name, at FROM mutes WHERE player=$p0 AND name<>''
            UNION ALL SELECT name, at FROM bans WHERE player=$p0 AND name<>''
        ) ORDER BY at DESC LIMIT 1
        """, r => r.GetString(0), playerId).FirstOrDefault();

    /// <summary>
    /// Looks up the last non-empty IP recorded on an existing ban row for <paramref name="playerId"/>.
    /// </summary>
    string? FallbackPlayerIp(string playerId) =>
        Rows("SELECT ip FROM bans WHERE player=$p0 AND ip IS NOT NULL AND ip<>'' LIMIT 1", r => r.GetString(0), playerId).FirstOrDefault();

    #endregion

    #region Chat

    /// <summary>
    /// Restore the global settings and each channel's four independent rosters.
    /// </summary>
    internal ChatChannelsFile.Content Channels()
    {
        var settings = Rows("SELECT * FROM chat_settings", r => new ChatChannelsFile.Content
        {
            NextId = checked((ushort)r.GetInt32(1)),
            AllowPlayerChannels = r.IsDBNull(2) ? null : r.GetBoolean(2),
            AllowGlobalOptOut = r.IsDBNull(3) ? null : r.GetBoolean(3),
        }).Single();

        settings.Channels = Rows("SELECT * FROM channels ORDER BY id", r => new SavedChatChannel
        {
            Id = checked((ushort)r.GetInt32(0)),
            Name = r.GetString(1),
            AdminChannel = r.GetBoolean(2),
            OwnerId = r.GetString(3),
            OwnerName = r.GetString(4),
            DefaultJoined = r.GetBoolean(5),
            AllowOptOut = r.GetBoolean(6),
            InviteOnly = r.GetBoolean(7),
            PasswordSalt = r.GetString(8),
            PasswordHash = r.GetString(9),
        });

        var rosters = Rosters(settings).ToDictionary(x => (x.Id, x.Kind), x => x.Players);
        foreach (var member in Rows("SELECT * FROM channel_members", r => (r.GetInt32(0), r.GetString(1), r.GetString(2))))
        {
            if (!rosters.TryGetValue((member.Item1, member.Item2), out var players)) throw new IOException("Invalid channel membership.");
            players.Add(member.Item3);
        }

        return settings;
    }

    /// <summary>
    /// Channel zero represents Global, which has only opt-outs.
    /// </summary>
    static IEnumerable<(int Id, string Kind, List<string> Players)> Rosters(ChatChannelsFile.Content settings)
    {
        yield return (0, "opt_out", settings.GlobalOptedOut);
        foreach (var c in settings.Channels)
        {
            yield return (c.Id, "member", c.Members);
            yield return (c.Id, "opt_out", c.OptedOut);
            yield return (c.Id, "invited", c.Invited);
            yield return (c.Id, "kicked", c.Kicked);
        }
    }

    /// <summary>
    /// Replace the bounded channel list and apply only membership differences.
    /// </summary>
    internal void SaveChannels(ChatChannelsFile.Content settings)
    {
        if (settings.Channels is null || settings.Channels.Count > HubProtocol.MaxCustomChannels)
            throw new IOException("Invalid channel list in channels.json.");

        Execute("INSERT OR REPLACE INTO chat_settings VALUES(1,$p0,$p1,$p2)", settings.NextId, settings.AllowPlayerChannels, settings.AllowGlobalOptOut);
        Execute("DELETE FROM channels");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in settings.Channels)
        {
            if (c is null || c.Id == 0 || !HubChatChannels.TryNormalizeName(c.Name ?? "", out string name) || !names.Add(name))
                throw new IOException("Invalid or duplicate channel in channels.json.");

            Execute("INSERT INTO channels VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9)",
                c.Id, name, c.AdminChannel, c.OwnerId, c.OwnerName, c.DefaultJoined, c.AllowOptOut, c.InviteOnly, c.PasswordSalt, c.PasswordHash);
        }

        var previous = Rows("SELECT * FROM channel_members", r => (r.GetInt32(0), r.GetString(1), r.GetString(2)));
        var current = Rosters(settings).SelectMany(x => (x.Players ?? []).Select(player => (x.Id, x.Kind, player))).Distinct().ToList();
        Sync(previous, current,
            m => Execute("DELETE FROM channel_members WHERE channel=$p0 AND kind=$p1 AND player=$p2", m.Item1, m.Item2, m.Item3),
            m => Execute("INSERT INTO channel_members VALUES($p0,$p1,$p2)", m.Item1, m.Item2, m.Item3));
    }

    #endregion
}
