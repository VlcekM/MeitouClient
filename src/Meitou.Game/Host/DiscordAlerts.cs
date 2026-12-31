using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Meitou.Content;
using Meitou.Game.Administration;
using Meitou.Game.Multiplayer;
using Meitou.Simulation.Replication.Hub;

namespace Meitou.Game.Host;

/// <summary>
/// Optional dedicated server alerts. Each channel has its own destination. The game never needs a Discord bot token.
/// </summary>
sealed class DiscordAlerts : IDisposable
{
    #region Delivery

    /// <summary>
    /// Validates Discord snowflake IDs before inserting them into a webhook edit URL.
    /// </summary>
    static readonly Regex MessageIdPattern = new(@"\A[0-9]{17,20}\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// No redirect can carry server data to another host.
    /// </summary>
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>
    /// Finite backlog during a Discord outage. The tick thread never waits for space.
    /// </summary>
    readonly Channel<ServerNotice> _pending = Channel.CreateBounded<ServerNotice>(64);

    /// <summary>
    /// Dedicated server name, independent of any player input.
    /// </summary>
    readonly string _server;

    /// <summary>
    /// Optional notification targets.
    /// </summary>
    readonly string? _tickets, _moderation;

    /// <summary>
    /// Server database storing Discord webhook message IDs on ticket rows.
    /// </summary>
    readonly ServerDatabase? _database;

    /// <summary>
    /// Single sender to preserve order and respect rate limits.
    /// </summary>
    readonly Task _sender;

    /// <summary>
    /// No background work or Discord access on an unconfigured server.
    /// </summary>
    public static DiscordAlerts? Start(GameOptions options, string server, ServerDatabase? database) =>
        options.TicketWebhook is null && options.ModerationWebhook is null
            ? null
            : new(server, options.TicketWebhook, options.ModerationWebhook, database);

    /// <summary>
    /// Accept only Discord's incoming webhook URL. Keep the secret out of errors and logs.
    /// </summary>
    public static string Destination(string value, bool moderation)
    {
        if (moderation && value == "outbox") return value;
        if (Regex.IsMatch(value, @"\Ahttps://discord\.com/api/webhooks/[0-9]{1,20}/[a-zA-Z0-9_-]{1,256}\z"))
            return value + "?wait=true";

        throw new ArgumentException("Expected a Discord webhook URL (https://discord.com/api/webhooks/…).");
    }

    /// <summary>
    /// Starts a single reader for the configured destinations.
    /// </summary>
    DiscordAlerts(string server, string? tickets, string? moderation, ServerDatabase? database)
    {
        _server = server;
        _tickets = tickets;
        _moderation = moderation;
        _database = database;
        _sender = Task.Run(Deliver);
    }

    /// <summary>
    /// Called only for a committed action.
    /// </summary>
    public void Enqueue(ServerNotice notice)
    {
        if (Target(notice) is null) return;
        if (!_pending.Writer.TryWrite(notice)) Console.Error.WriteLine("alerts    backlog full, notification skipped");
    }

    /// <summary>
    /// Give pending messages a brief chance to finish on shutdown.
    /// </summary>
    public void Dispose()
    {
        _pending.Writer.TryComplete();
        _sender.Wait(TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// No fallback from one channel to another.
    /// </summary>
    string? Target(ServerNotice notice) => notice.TicketId > 0 ? _tickets : _moderation;

    /// <summary>
    /// Keeps failures local to the individual notice. HTTP exceptions may contain credentials.
    /// </summary>
    async Task Deliver()
    {
        await foreach (var notice in _pending.Reader.ReadAllAsync())
        {
            try
            {
                string target = Target(notice)!;
                if (target == "outbox") SaveForBot(ModerationText(notice));
                else if (notice.TicketId > 0 && notice.Reply.Length > 0) await UpdateTicket(target, notice);
                else if (notice.TicketId > 0) await PostTicket(target, notice);
                else await Send(() => Http.PostAsJsonAsync(target, WebhookBody(notice)), captureBody: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException)
            {
                Console.Error.WriteLine("alerts    could not deliver staff notification");
            }
        }
    }

    /// <summary>
    /// Atomically makes a plain message available to the local bot.
    /// </summary>
    static void SaveForBot(string message)
    {
        string folder = ServerFiles.ModerationOutbox;
        Directory.CreateDirectory(folder);
        AtomicFile.WriteAllText(Path.Combine(folder, $"{DateTime.UtcNow.Ticks}-{Guid.NewGuid():N}.txt"), message);
    }

    /// <summary>
    /// Posts a new ticket embed and saves its Discord message ID in SQLite so a later resolution can edit it.
    /// </summary>
    async Task PostTicket(string target, ServerNotice notice)
    {
        var (status, body) = await Send(() => Http.PostAsJsonAsync(target, WebhookBody(notice)), captureBody: true);
        if (status is null || (int)status is < 200 or >= 300 || body is null || _database is null) return;

        string? messageId = ExtractMessageId(body);
        if (messageId is not null) _database.SetTicketMessage(notice.TicketId, messageId);
    }

    /// <summary>
    /// Edits the original ticket embed to mark it resolved and clears its stored message ID once updated or deleted on Discord.
    /// </summary>
    async Task UpdateTicket(string target, ServerNotice notice)
    {
        if (_database?.TicketMessage(notice.TicketId) is not { } messageId || !MessageIdPattern.IsMatch(messageId)) return;

        string url = TicketMessageUrl(target, messageId);
        var (status, _) = await Send(() => PatchJsonAsync(url, WebhookBody(notice)), captureBody: false);
        if (status is null) return;
        if ((int)status is >= 200 and < 300 || status == HttpStatusCode.NotFound) _database.SetTicketMessage(notice.TicketId, null);
    }

    /// <summary>
    /// Builds the webhook message edit URL from the configured <c>?wait=true</c> post URL.
    /// </summary>
    static string TicketMessageUrl(string target, string messageId)
    {
        string baseUrl = target.EndsWith("?wait=true", StringComparison.Ordinal) ? target[..^"?wait=true".Length] : target;
        return $"{baseUrl}/messages/{messageId}";
    }

    /// <summary>
    /// Creates a fresh PATCH request per attempt so rate-limit retries never reuse a sent request.
    /// </summary>
    static async Task<HttpResponseMessage> PatchJsonAsync(string url, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, url) { Content = JsonContent.Create(body) };
        return await Http.SendAsync(request);
    }

    /// <summary>
    /// Retry an explicit rate refusal once. Ambiguous delivery failures are not replayed.
    /// </summary>
    static async Task<(HttpStatusCode? Status, string? Body)> Send(Func<Task<HttpResponseMessage>> request, bool captureBody)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var response = await request();
            if (response.IsSuccessStatusCode)
                return (response.StatusCode, captureBody ? await response.Content.ReadAsStringAsync() : null);

            if (attempt == 0 && response.StatusCode == HttpStatusCode.TooManyRequests && response.Headers.RetryAfter?.Delta is { } delay
                && delay > TimeSpan.Zero && delay <= TimeSpan.FromSeconds(30))
            {
                await Task.Delay(delay);
                continue;
            }

            Console.Error.WriteLine($"alerts    Discord returned {(int)response.StatusCode}");
            return (response.StatusCode, null);
        }

        return (null, null);
    }

    /// <summary>
    /// Extracts and validates the snowflake <c>id</c> from Discord's <c>?wait=true</c> webhook response.
    /// </summary>
    static string? ExtractMessageId(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) return null;

            string? value = id.GetString();
            return value is not null && MessageIdPattern.IsMatch(value) ? value : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    #endregion

    #region Content

    /// <summary>
    /// Embed accent color for an open ticket (amber).
    /// </summary>
    const int OpenTicketColor = 0xD6A54A;

    /// <summary>
    /// Embed accent color for a resolved ticket (green, matching release announcements).
    /// </summary>
    const int ResolvedTicketColor = 0x40A060;

    /// <summary>
    /// Addresses and account identifiers can also occur in typed reasons or display names.
    /// </summary>
    static readonly Regex PrivateText = new(
        @"(?:steam_|key_)[a-z0-9]+|\b[0-9]{17}\b|(?:[0-9]{1,3}\.){3}[0-9]{1,3}|(?:[0-9a-f]{0,4}:){2,}[0-9a-f:]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>
    /// Formats a ticket embed or plain-text moderation notice with mentions disabled.
    /// </summary>
    object WebhookBody(ServerNotice notice)
    {
        var mentions = new { parse = Array.Empty<string>() };
        if (notice.TicketId <= 0) return new { content = ModerationText(notice), flags = 4, allowed_mentions = mentions };

        bool resolved = notice.Reply.Length > 0;
        string title = resolved
            ? FormattableString.Invariant($"Resolved ticket #{notice.TicketId}")
            : FormattableString.Invariant($"New ticket #{notice.TicketId}");
        var ticket = new
        {
            title,
            description = TicketDescription(notice),
            color = resolved ? ResolvedTicketColor : OpenTicketColor,
            footer = new { text = PrivateText.Replace(_server, "[redacted]") },
            timestamp = notice.At.ToUniversalTime(),
        };
        return new { embeds = new[] { ticket }, allowed_mentions = mentions };
    }

    /// <summary>
    /// Builds the ticket embed body with sanitized player name, request text and either reply instructions or the admin's answer.
    /// </summary>
    static string TicketDescription(ServerNotice notice)
    {
        const string replyHint = "Log in with **F10**, then open **Esc → Tickets** to reply in game.";
        string player = notice.Player.Length == 0 ? "Unknown player" : Plain(notice.Player);
        string request = Plain(notice.Reason);
        string actor = notice.Actor.Length == 0 ? "Admin" : Plain(notice.Actor);
        string tail = notice.Reply.Length == 0 ? replyHint : $"**Reply ({actor}):** {Plain(notice.Reply)}";
        if (request.Length == 0) return tail;

        return $"**{player}:** {request}\n\n{tail}";
    }

    /// <summary>
    /// Shared text for the moderation webhook and bot relay.
    /// </summary>
    string ModerationText(ServerNotice notice)
    {
        string header = FormattableString.Invariant($"{Plain(_server)} · {notice.At:yyyy-MM-dd HH:mm} UTC");
        string action = notice.BanMinutes switch
        {
            null => "Warning",
            0 => "Permanent ban",
            int minutes => FormattableString.Invariant($"Ban ({minutes} min)"),
        };
        string player = notice.Player.Length == 0 ? "Unknown player" : Plain(notice.Player);
        string reason = notice.Reason.Length == 0 ? "" : " · " + Plain(notice.Reason);
        return $"{header} · {action} · {player} · by {Plain(notice.Actor)}{reason}";
    }

    /// <summary>
    /// Keep moderation text on one line and neutralize Discord formatting.
    /// </summary>
    static string Plain(string text)
    {
        string clean = PrivateText.Replace(text, "[redacted]");
        return Regex.Replace(clean, @"[\\`*_~|<>\[\]#@]", @"\$0");
    }

    #endregion
}
