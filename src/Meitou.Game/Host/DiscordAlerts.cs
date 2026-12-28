using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Meitou.Content;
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
    /// Single sender to preserve order and respect rate limits.
    /// </summary>
    readonly Task _sender;

    /// <summary>
    /// No background work or Discord access on an unconfigured server.
    /// </summary>
    public static DiscordAlerts? Start(GameOptions options, string server) =>
        options.TicketWebhook is null && options.ModerationWebhook is null
            ? null
            : new(server, options.TicketWebhook, options.ModerationWebhook);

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
    DiscordAlerts(string server, string? tickets, string? moderation)
    {
        _server = server;
        _tickets = tickets;
        _moderation = moderation;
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
                else await Post(target, WebhookBody(notice));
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
    /// Retry an explicit rate refusal once. Ambiguous delivery failures are not replayed.
    /// </summary>
    static async Task Post(string url, object body)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var response = await Http.PostAsJsonAsync(url, body);
            if (response.IsSuccessStatusCode) return;

            if (attempt == 0 && response.StatusCode == HttpStatusCode.TooManyRequests && response.Headers.RetryAfter?.Delta is { } delay
                && delay > TimeSpan.Zero && delay <= TimeSpan.FromSeconds(30))
            {
                await Task.Delay(delay);
                continue;
            }

            Console.Error.WriteLine($"alerts    Discord returned {(int)response.StatusCode}");
            return;
        }
    }

    #endregion

    #region Content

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

        var ticket = new
        {
            title = FormattableString.Invariant($"New ticket #{notice.TicketId}"),
            description = TicketDescription(notice),
            color = 0xD6A54A,
            footer = new { text = PrivateText.Replace(_server, "[redacted]") },
            timestamp = notice.At.ToUniversalTime(),
        };
        return new { embeds = new[] { ticket }, allowed_mentions = mentions };
    }

    /// <summary>
    /// Builds the ticket embed body with sanitized player name and request text.
    /// </summary>
    static string TicketDescription(ServerNotice notice)
    {
        const string replyHint = "Log in with **F10**, then open **Esc → Tickets** to reply in game.";
        string player = notice.Player.Length == 0 ? "Unknown player" : Plain(notice.Player);
        string request = Plain(notice.Reason);
        if (request.Length == 0) return replyHint;

        return $"**{player}:** {request}\n\n{replyHint}";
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
