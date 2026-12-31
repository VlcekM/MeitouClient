using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A ban as the moderation file keeps it (docs/replication.md "Moderation").
/// </summary>
/// <param name="PlayerId">The banned identity.</param>
/// <param name="Name">The name the player was known by when banned (empty when not known).</param>
/// <param name="Reason">Why (empty when no reason was given).</param>
/// <param name="By">The identity of who banned them (<see cref="ModerationActor.ServerId"/>: the server's operator).</param>
/// <param name="ByName">The name of who banned them.</param>
/// <param name="At">When (UTC).</param>
/// <param name="Until">When it ends (UTC); null for a ban for good.</param>
/// <param name="Ip">The banned IP address, or null for an identity-only ban.</param>
sealed record BanRecord(string PlayerId, string Name, string Reason, string By, string ByName, DateTime At, DateTime? Until,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Ip = null)
{
    /// <summary>
    /// Whether the ban is in force at <paramref name="now"/>.
    /// </summary>
    public bool InForce(DateTime now) => Until is not { } until || now < until;
}

/// <summary>
/// A mute as the moderation file keeps it.
/// </summary>
/// <param name="PlayerId">The muted identity.</param>
/// <param name="Name">The name the player was known by when muted.</param>
/// <param name="By">The identity of who muted them.</param>
/// <param name="ByName">The name of who muted them.</param>
/// <param name="At">When (UTC).</param>
/// <param name="Until">When it ends (UTC); null for a mute for good.</param>
sealed record MuteRecord(string PlayerId, string Name, string By, string ByName, DateTime At,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? Until = null)
{
    /// <summary>
    /// Whether the mute is in force at <paramref name="now"/>.
    /// </summary>
    public bool InForce(DateTime now) => Until is not { } until || now < until;
}

/// <summary>
/// A warning as the moderation file keeps it: shown to the warned player until they confirm it, then kept for the moderators.
/// </summary>
/// <param name="Id">The warning's number, unique in the file (one more than the highest before it).</param>
/// <param name="PlayerId">The warned identity.</param>
/// <param name="Name">The name the player was known by when warned (empty when not known).</param>
/// <param name="Reason">Why.</param>
/// <param name="By">The identity of who warned them (<see cref="ModerationActor.ServerId"/>: the server's operator).</param>
/// <param name="ByName">The name of who warned them.</param>
/// <param name="At">When (UTC).</param>
/// <param name="SeenAt">When the player confirmed it (UTC); null while they have not.</param>
sealed record WarningRecord(long Id, string PlayerId, string Name, string Reason, string By, string ByName, DateTime At, DateTime? SeenAt);

/// <summary>
/// A player's acceptance of the server's join rules (<see cref="HubRules"/>): kept per identity so joining again skips the rules prompt until the
/// rules file changes.
/// </summary>
/// <param name="PlayerId">The accepting player's identity.</param>
/// <param name="Name">The name the player was known by when accepting.</param>
/// <param name="Hash">The SHA-256 hex digest of the accepted rules list.</param>
/// <param name="At">When the player accepted (UTC).</param>
sealed record RulesAcceptanceRecord(string PlayerId, string Name, string Hash, DateTime At);

/// <summary>
/// The server's bans, mutes and warnings (docs/replication.md "Moderation"): kept by the server, apart from the world's saves, so a
/// restart or a load keeps them. The file is read again whenever it changed, so the server's operator can edit it while the server runs. A file that cannot be read
/// is never written over: <see cref="Readable"/> turns false and every change is refused until it can be read. Without a file (null) the lists live in
/// memory for the run.
/// </summary>
sealed class ModerationFile(string? path, IServerStore? store = null)
{
    /// <summary>
    /// The file's shape.
    /// </summary>
    internal sealed class Content
    {
        /// <summary>
        /// The bans, expired ones dropped on each write.
        /// </summary>
        public List<BanRecord> Bans { get; set; } = [];

        /// <summary>
        /// The mutes.
        /// </summary>
        public List<MuteRecord> Mutes { get; set; } = [];

        /// <summary>
        /// The warnings, never dropped.
        /// </summary>
        public List<WarningRecord> Warnings { get; set; } = [];

        /// <summary>
        /// The players who accepted the server's join rules, one latest record per identity.
        /// </summary>
        public List<RulesAcceptanceRecord> RulesAccepted { get; set; } = [];
    }

    /// <summary>
    /// How the file is written: indented, for the operator to read.
    /// </summary>
    internal static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// The lists as last read or written.
    /// </summary>
    Content _content = new();

    /// <summary>
    /// When the file was written as last read; null while it was not read (or did not exist).
    /// </summary>
    DateTime? _readAt;

    /// <summary>
    /// Whether the file could not be read when last tried.
    /// </summary>
    bool _unreadable;

    /// <summary>
    /// The file (null: none, the lists live in memory).
    /// </summary>
    public string? Path => path;

    /// <summary>
    /// Whether the file can be read now (always without one).
    /// </summary>
    public bool Readable
    {
        get
        {
            Refresh();
            return !_unreadable;
        }
    }

    /// <summary>
    /// The ban of <paramref name="playerId"/> in force at <paramref name="now"/>; null when there is none (as last read: check <see cref="Readable"/>).
    /// </summary>
    public BanRecord? BanOf(string playerId, DateTime now) => BanOf(playerId, null, now);

    /// <summary>
    /// The ban of <paramref name="playerId"/> or <paramref name="ip"/> in force at <paramref name="now"/>; null when there is none (as last read:
    /// check <see cref="Readable"/>). An identity match wins over an IP match.
    /// </summary>
    public BanRecord? BanOf(string playerId, string? ip, DateTime now)
    {
        Refresh();
        if (_content.Bans.LastOrDefault(b => b.PlayerId == playerId && b.InForce(now)) is { } byId) return byId;
        if (HubModeration.ParseBanIp(ip) is not { } targetIp) return null;

        return _content.Bans.LastOrDefault(b => b.InForce(now) && HubModeration.ParseBanIp(b.Ip) == targetIp);
    }

    /// <summary>
    /// The bans in force at <paramref name="now"/>, the newest first.
    /// </summary>
    public IReadOnlyList<BanRecord> Bans(DateTime now)
    {
        Refresh();
        return [.. _content.Bans.Where(b => b.InForce(now)).OrderByDescending(b => b.At)];
    }

    /// <summary>
    /// The mute of <paramref name="playerId"/> in force at <paramref name="now"/>; null when there is none.
    /// </summary>
    public MuteRecord? MuteOf(string playerId, DateTime now)
    {
        Refresh();
        return _content.Mutes.LastOrDefault(m => m.PlayerId == playerId && m.InForce(now));
    }

    /// <summary>
    /// Whether <paramref name="playerId"/> is muted.
    /// </summary>
    public bool IsMuted(string playerId) => MuteOf(playerId, DateTime.UtcNow) is not null;

    /// <summary>
    /// Writes <paramref name="ban"/>, replacing any ban of the same identity; false when the file cannot be read or written (nothing changed).
    /// </summary>
    public bool Ban(BanRecord ban) => Change(c => c.Bans = [.. c.Bans.Where(b => b.PlayerId != ban.PlayerId), ban]);

    /// <summary>
    /// Drops the bans of <paramref name="playerId"/>; false when the file cannot be read or written.
    /// </summary>
    public bool Unban(string playerId) => Change(c => c.Bans.RemoveAll(b => b.PlayerId == playerId));

    /// <summary>
    /// Writes <paramref name="mute"/>, replacing any mute of the same identity; false when the file cannot be read or written.
    /// </summary>
    public bool Mute(MuteRecord mute) => Change(c => c.Mutes = [.. c.Mutes.Where(m => m.PlayerId != mute.PlayerId), mute]);

    /// <summary>
    /// Drops the mute of <paramref name="playerId"/>; false when the file cannot be read or written.
    /// </summary>
    public bool Unmute(string playerId) => Change(c => c.Mutes.RemoveAll(m => m.PlayerId == playerId));

    /// <summary>
    /// Every warning, the newest first.
    /// </summary>
    public IReadOnlyList<WarningRecord> Warnings()
    {
        Refresh();
        return [.. _content.Warnings.OrderByDescending(w => w.At)];
    }

    /// <summary>
    /// The warnings of <paramref name="playerId"/> they have not confirmed, the oldest first.
    /// </summary>
    public IReadOnlyList<WarningRecord> Unseen(string playerId)
    {
        Refresh();
        return [.. _content.Warnings.Where(w => w.PlayerId == playerId && w.SeenAt is null).OrderBy(w => w.At)];
    }

    /// <summary>
    /// Writes <paramref name="warning"/> under the next free number; the warning as written, or null when the file cannot be read or written.
    /// </summary>
    public WarningRecord? Warn(WarningRecord warning)
    {
        WarningRecord? written = null;
        bool changed = Change(c =>
        {
            long next = c.Warnings.Count == 0 ? 1 : c.Warnings.Max(w => w.Id) + 1;
            written = warning with { Id = next };
            c.Warnings.Add(written);
        });

        return changed ? written : null;
    }

    /// <summary>
    /// Marks the warning <paramref name="id"/> of <paramref name="playerId"/> confirmed at <paramref name="at"/>; false when it is not theirs, was
    /// confirmed before, or the file cannot be read or written.
    /// </summary>
    public bool MarkSeen(string playerId, long id, DateTime at)
    {
        if (!Unseen(playerId).Any(w => w.Id == id)) return false;

        return Change(c => c.Warnings = [.. c.Warnings.Select(w => w.Id == id ? w with { SeenAt = at } : w)]);
    }

    /// <summary>
    /// Whether <paramref name="playerId"/> has already accepted the server rules matching <paramref name="hash"/>.
    /// </summary>
    public bool HasAcceptedRules(string playerId, string hash)
    {
        Refresh();
        return _content.RulesAccepted.Any(r => r.PlayerId == playerId && r.Hash == hash);
    }

    /// <summary>
    /// Records that <paramref name="playerId"/> accepted the server rules <paramref name="hash"/> at <paramref name="at"/>, replacing any earlier
    /// acceptance by that identity; false when the file cannot be read or written.
    /// </summary>
    public bool AcceptRules(string playerId, string name, string hash, DateTime at)
    {
        var record = new RulesAcceptanceRecord(playerId, name, hash, at);
        return Change(c => c.RulesAccepted = [.. c.RulesAccepted.Where(r => r.PlayerId != playerId), record]);
    }

    /// <summary>
    /// Returns the newest non-empty name recorded for <paramref name="playerId"/> across rules acceptances, warnings, mutes and bans.
    /// </summary>
    public string? LastKnownName(string playerId)
    {
        Refresh();
        return _content.RulesAccepted.Where(r => r.PlayerId == playerId && r.Name.Length > 0).Select(r => (r.Name, r.At))
            .Concat(_content.Warnings.Where(w => w.PlayerId == playerId && w.Name.Length > 0).Select(w => (w.Name, w.At)))
            .Concat(_content.Mutes.Where(m => m.PlayerId == playerId && m.Name.Length > 0).Select(m => (m.Name, m.At)))
            .Concat(_content.Bans.Where(b => b.PlayerId == playerId && b.Name.Length > 0).Select(b => (b.Name, b.At)))
            .OrderByDescending(x => x.At)
            .Select(x => x.Name)
            .FirstOrDefault();
    }

    /// <summary>
    /// Returns the last non-empty IP recorded on an existing ban row for <paramref name="playerId"/>.
    /// </summary>
    public string? LastKnownIp(string playerId)
    {
        Refresh();
        return _content.Bans.LastOrDefault(b => b.PlayerId == playerId && b.Ip is { Length: > 0 })?.Ip;
    }

    /// <summary>
    /// Changes the lists as read now and writes them (the bans that ended dropped); false, with nothing changed, when the file cannot be read or written.
    /// </summary>
    bool Change(Action<Content> edit)
    {
        Refresh();
        if (_unreadable) return false;

        var changed = new Content
        {
            Bans = [.. _content.Bans],
            Mutes = [.. _content.Mutes],
            Warnings = [.. _content.Warnings],
            RulesAccepted = [.. _content.RulesAccepted],
        };
        edit(changed);
        var now = DateTime.UtcNow;
        changed.Bans.RemoveAll(b => !b.InForce(now));
        changed.Mutes.RemoveAll(m => !m.InForce(now));
        if (path is not null && !Write(path, changed)) return false;

        _content = changed;
        return true;
    }

    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="file"/> through a new file moved over it; false (logged) when it cannot be written.
    /// </summary>
    bool Write(string file, Content content)
    {
        try
        {
            if (store is not null)
            {
                store.SaveModeration(_content, content);
                return true;
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!);
            string written = file + ".new";
            File.WriteAllText(written, JsonSerializer.Serialize(content, Options));
            File.Move(written, file, overwrite: true);
            _readAt = File.GetLastWriteTimeUtc(file);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"hub       the moderation file {file} cannot be written: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Keep the last known state on failure but refuse admissions and writes.
    /// </summary>
    void RefreshStore(IServerStore database)
    {
        try
        {
            _content = database.RefreshModeration() ?? _content;
            _unreadable = false;
        }
        catch (IOException)
        {
            if (!_unreadable) Console.Error.WriteLine("hub       cannot read moderation database");
            _unreadable = true;
        }
    }

    /// <summary>
    /// Reads the file again when it was written since it was last read; one that cannot be read leaves the lists as they were and
    /// <see cref="_unreadable"/> set.
    /// </summary>
    void Refresh()
    {
        if (path is null) return;
        if (store is not null)
        {
            RefreshStore(store);
            return;
        }

        if (!File.Exists(path))
        {
            (_content, _readAt, _unreadable) = (new Content(), null, false);
            return;
        }

        try
        {
            var writtenAt = File.GetLastWriteTimeUtc(path);
            if (_readAt == writtenAt && !_unreadable) return;

            var read = JsonSerializer.Deserialize<Content>(File.ReadAllText(path), Options) ?? throw new JsonException("the file is empty");
            _content = new Content
            {
                Bans = [.. read.Bans ?? []],
                Mutes = [.. read.Mutes ?? []],
                Warnings = [.. read.Warnings ?? []],
                RulesAccepted = [.. read.RulesAccepted ?? []],
            };
            (_readAt, _unreadable) = (writtenAt, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            if (!_unreadable) Console.Error.WriteLine($"hub       the moderation file {path} cannot be read: {e.Message}");
            _unreadable = true;
        }
    }
}
