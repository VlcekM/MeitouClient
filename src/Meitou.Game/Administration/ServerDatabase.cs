using System.Text.Json;
using System.Text.Json.Serialization;
using Meitou.Game.Multiplayer;
using Meitou.Simulation.Replication.Hub;
using Microsoft.Data.Sqlite;

namespace Meitou.Game.Administration;

/// <summary>
/// Owns the administration connection on the hub thread. A schema version marks a completed legacy import.
/// </summary>
internal sealed class ServerDatabase : IServerStore, IDisposable
{
    /// <summary>
    /// The only connection used by this server for administration.
    /// </summary>
    readonly SqliteConnection _connection;

    /// <summary>
    /// Serializes connection access between the hub thread and <see cref="Host.DiscordAlerts"/>.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// Last external revision read for moderation.
    /// </summary>
    long _revision = -1;

    /// <summary>
    /// Cached across dashboard polls on the hub thread until another login or external edit.
    /// </summary>
    long? _totalPlayers;

    /// <summary>
    /// Opens the store before admitting players. Never start with empty moderation on an import failure.
    /// </summary>
    internal ServerDatabase(string? password, bool dedicated)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ServerFiles.Database)!);
        _connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = ServerFiles.Database,
            Pooling = false,
            DefaultTimeout = 1,
        }.ToString());

        try
        {
            _connection.Open();
            Write(t =>
            {
                Initialize(t);
                if (!dedicated) return;

                t.Execute("CREATE INDEX IF NOT EXISTS players_seen_name ON players_seen(name)");
                t.CheckAdminPassword(password);
            });
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Import all three files in the schema transaction, so the next start can retry after a repair.
    /// </summary>
    static void Initialize(ServerTables tables)
    {
        long version = tables.Number("PRAGMA user_version");
        if (version == 5) return;
        if (version == 0) Import(tables);
        else if (version is not (1 or 2 or 3 or 4)) throw new IOException("Unsupported server.sqlite3 version.");

        if (version < 2)
        {
            tables.Execute("""
                CREATE TABLE admin_password(salt BLOB NOT NULL, verifier BLOB NOT NULL);
                CREATE TABLE admin_logins(login TEXT NOT NULL, signing_key TEXT NOT NULL, granted INTEGER NOT NULL, blue INTEGER NOT NULL,
                    PRIMARY KEY(login, signing_key));
                """);
        }

        if (!tables.HasColumn("mutes", "until")) tables.Execute("ALTER TABLE mutes ADD COLUMN until INTEGER;");
        if (!tables.HasColumn("tickets", "discord_message")) tables.Execute("ALTER TABLE tickets ADD COLUMN discord_message TEXT;");

        if (!tables.HasColumn("tickets", "details")) tables.Execute("ALTER TABLE tickets ADD COLUMN details TEXT;");

        tables.Execute("""
            CREATE TABLE IF NOT EXISTS players_seen(player TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, ip TEXT, last_seen INTEGER NOT NULL);
            PRAGMA user_version = 5;
            """);
    }

    /// <summary>
    /// Import the legacy files only on a fresh database.
    /// </summary>
    static void Import(ServerTables tables)
    {
        var tickets = Legacy<List<SupportTicket>>(ServerFiles.Tickets);
        var moderation = Legacy<ModerationFile.Content>(ServerFiles.Moderation, ModerationFile.Options);
        var channels = Legacy<ChatChannelsFile.Content>(ServerFiles.Channels, ChatChannelsFile.Options);

        if (!TicketStore.Valid(tickets)) throw new IOException("Invalid tickets.json.");
        if (moderation.Bans is null || moderation.Mutes is null || moderation.Warnings is null || moderation.RulesAccepted is null)
            throw new IOException("Missing lists in moderation.json.");

        tables.Create();
        foreach (var ticket in tickets) tables.InsertTicket(ticket);

        tables.Moderate(new(), moderation);
        tables.SaveChannels(channels);
    }

    /// <summary>
    /// Read only the proven identity's settings.
    /// </summary>
    public (bool Granted, bool Blue) Admin(string login, string key) => Run(t => t.Admin(login, key));

    /// <summary>
    /// Keep login and colour changes independent.
    /// </summary>
    public void SetAdmin(string login, string key, bool? granted, bool? blue)
    {
        Write(t => t.Execute("""
            INSERT INTO admin_logins VALUES($p0,$p1,coalesce($p2,0),coalesce($p3,1))
            ON CONFLICT(login,signing_key) DO UPDATE SET granted=coalesce($p2,granted),blue=coalesce($p3,blue)
            """, login, key, granted, blue));
    }

    /// <summary>
    /// Revokes remembered admin access for every signing key of <paramref name="login"/>.
    /// </summary>
    public void RevokeAdmin(string login) => Write(t => t.RevokeAdmin(login));

    /// <summary>
    /// Logins that currently have remembered admin access.
    /// </summary>
    public HashSet<string> AdminLogins() => Run(t => t.AdminLogins());

    /// <summary>
    /// Only an absent file means a new server.
    /// </summary>
    static T Legacy<T>(string path, JsonSerializerOptions? options = null) where T : class, new()
    {
        try
        {
            using var input = File.OpenRead(path);
            var strict = new JsonSerializerOptions(options ?? JsonSerializerOptions.Default)
            {
                PropertyNameCaseInsensitive = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                AllowDuplicateProperties = false,
            };
            return JsonSerializer.Deserialize<T>(input, strict) ?? throw new JsonException();
        }
        catch (FileNotFoundException)
        {
            return new();
        }
        catch (JsonException e)
        {
            throw new IOException($"Invalid {Path.GetFileName(path)} at {e.Path}.", e);
        }
    }

    /// <summary>
    /// Ordered inbox for the ticket cache.
    /// </summary>
    public List<SupportTicket> Tickets() => Run(t => t.Tickets());

    /// <summary>
    /// Keep pruning and ticket changes atomic.
    /// </summary>
    public void SaveTicket(SupportTicket ticket, int? removed) => Write(t => t.ChangeTicket(ticket, removed));

    /// <summary>
    /// Reads the saved Discord webhook message ID for <paramref name="id"/>, if any.
    /// </summary>
    internal string? TicketMessage(int id) => Run(t => t.TicketMessage(id));

    /// <summary>
    /// Stores or clears the Discord webhook message ID for <paramref name="id"/>.
    /// </summary>
    internal void SetTicketMessage(int id, string? messageId) => Write(t => t.SetTicketMessage(id, messageId));

    /// <summary>
    /// SQLite changes data_version only for commits by another connection.
    /// </summary>
    public ModerationFile.Content? RefreshModeration()
    {
        long revision = Run(t => t.Number("PRAGMA data_version"));
        if (revision == _revision) return null;

        _totalPlayers = null;
        var content = Run(t => t.Moderation(), snapshot: true);
        _revision = revision;
        return content;
    }

    /// <summary>
    /// Persist the moderation delta.
    /// </summary>
    public void SaveModeration(ModerationFile.Content before, ModerationFile.Content after) => Write(t => t.Moderate(before, after));

    /// <summary>
    /// Read channel settings and rosters together.
    /// </summary>
    public ChatChannelsFile.Content Channels() => Run(t => t.Channels(), snapshot: true);

    /// <summary>
    /// Commit a snapshot on a channel mutation.
    /// </summary>
    public void SaveChannels(ChatChannelsFile.Content channels) => Write(t => t.SaveChannels(channels));

    /// <summary>
    /// Logins with the exact last-seen name, including offline players.
    /// </summary>
    public List<string> PlayersNamed(string name) => Run(t => t.PlayersNamed(name));

    /// <summary>
    /// Updates the player's last-seen display name, routable IP address and timestamp.
    /// </summary>
    public void RememberPlayer(string playerId, string name, string? ip, DateTime at)
    {
        Write(t => t.RememberPlayer(playerId, name, ip, at));
        _totalPlayers = null;
    }

    /// <summary>
    /// One row per distinct login across world loads and server restarts.
    /// </summary>
    internal long TotalPlayers => _totalPlayers ??= Run(t => t.Number("SELECT COUNT(*) FROM players_seen"));

    /// <summary>
    /// Reads the player's latest known display name and routable IP address.
    /// </summary>
    public (string? Name, string? Ip) LastSeenPlayer(string playerId) => Run(t => t.LastSeenPlayer(playerId));

    /// <summary>
    /// Convert provider errors to the hub's persistence failure contract.
    /// </summary>
    T Run<T>(Func<ServerTables, T> action, bool snapshot = false, bool write = false)
    {
        lock (_gate)
        {
            try
            {
                if (!snapshot && !write) return action(new(_connection));

                using var transaction = _connection.BeginTransaction(deferred: !write);
                var result = action(new(_connection, transaction));
                transaction.Commit();
                return result;
            }
            catch (Exception e) when (e is SqliteException or InvalidCastException or OverflowException or FormatException
                or InvalidOperationException or ArgumentException)
            {
                throw new IOException(e.Message, e);
            }
        }
    }

    /// <summary>
    /// Every mutation owns its transaction, including all related row deletions.
    /// </summary>
    void Write(Action<ServerTables> action)
    {
        Run(t =>
        {
            action(t);
            return true;
        }, write: true);
    }

    /// <summary>
    /// Release the file at server shutdown.
    /// </summary>
    public void Dispose()
    {
        lock (_gate) _connection.Dispose();
    }
}
