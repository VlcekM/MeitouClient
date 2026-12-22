using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Meitou.Services;

/// <summary>
/// Posts in-game feature requests as forum threads in the Discord #suggestions channel as the Tinfist bot (when <see cref="Config.DiscordBotToken"/>
/// is set).
/// </summary>
sealed class DiscordSuggestions(Config config, IHttpClientFactory http, ILogger<DiscordSuggestions> log)
{
    /// <summary>
    /// Discord's Cloudflare answers a bot call with a browser-like User-Agent with 40333 "internal network error".
    /// </summary>
    const string UserAgent = "DiscordBot (https://github.com/VlcekM/MeitouClient, 1.0)";

    /// <summary>
    /// Discord message content cap (2000 chars), kept slightly below so chunking has headroom.
    /// </summary>
    const int MessageMax = 1950;

    /// <summary>
    /// Whether the Discord bot token is set.
    /// </summary>
    public bool Configured => config.DiscordBotToken is not null;

    /// <summary>
    /// Creates a forum post in <see cref="Config.DiscordSuggestionsChannel"/> for <paramref name="row"/>; returns its clickable Discord URL, or why
    /// it could not be posted.
    /// </summary>
    public async Task<(string? Url, string? Error)> Post(FeedbackRow row)
    {
        if (!Configured) return (null, "feedback is not set up on the server");

        var chunks = SplitChunks(row.Body is { } body ? Feedback.Unmention(body) : "_No description._");
        var payload = BuildThreadPayload(row, chunks[0]);
        try
        {
            var (ok, status, text) = await Send($"channels/{config.DiscordSuggestionsChannel}/threads", payload);
            if (!ok)
            {
                log.LogWarning("Discord suggestion post not created: {Status} {Body}", (int)status, text);
                return (null, "Discord did not take the suggestion, try again later");
            }

            var created = JsonNode.Parse(text)!;
            string threadId = (string)created["id"]!;
            string guildId = (string)created["guild_id"]!;
            await PostFollowUpChunks(threadId, chunks);
            return ($"https://discord.com/channels/{guildId}/{threadId}", null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.LogWarning("Discord suggestion post not created: {Error}", e.Message);
            return (null, "Discord could not be reached, try again later");
        }
    }

    /// <summary>
    /// The JSON body for <c>POST /channels/{id}/threads</c> in a forum channel: thread title, tag (required by #suggestions), starter text, details
    /// embed (with the screenshot when attached) and no mentions allowed.
    /// </summary>
    JsonObject BuildThreadPayload(FeedbackRow row, string firstChunk)
    {
        var message = new JsonObject
        {
            ["content"] = firstChunk,
            ["embeds"] = new JsonArray(DetailsEmbed(row)),
            ["allowed_mentions"] = NoMentions(),
        };

        var thread = new JsonObject
        {
            ["name"] = row.Title,
            ["message"] = message,
        };

        if (config.DiscordSuggestionsTag is { Length: > 0 } tag) thread["applied_tags"] = new JsonArray { (JsonNode)tag };
        return thread;
    }

    /// <summary>
    /// A compact embed carrying reporter contact (when given), Meitou version/platform/mode, the screenshot (when attached) and the footer.
    /// </summary>
    JsonNode DetailsEmbed(FeedbackRow row)
    {
        var fields = new JsonArray();
        if (row.Discord is { } discord) fields.Add(Field("Discord", Feedback.Code(discord)));
        if (row.Github is { } github) fields.Add(Field("GitHub", Feedback.GithubAccount(github)));

        string commit = row.Commit is { } c ? $" ({Feedback.Code(c)})" : "";
        string mode = row.Mode is { } m ? $" · {Feedback.ModeLabel(m)}" : "";
        fields.Add(Field("Build", $"{Feedback.Code(row.Version)}{commit} · {row.Platform}{mode}"));

        var embed = new JsonObject
        {
            ["fields"] = fields,
            ["footer"] = new JsonObject { ["text"] = "Sent with the in-game feedback button" },
        };

        if (row.ScreenshotSize is not null)
        {
            string url = new Uri(config.PublicUrl, $"feedback/{row.Token}/{Feedback.FileName("screenshot")}").AbsoluteUri;
            embed["image"] = new JsonObject { ["url"] = url };
        }

        return embed;
    }

    /// <summary>
    /// Posts any extra chunks of a long suggestion (over <see cref="MessageMax"/> chars) as replies in the new thread; failures are logged and do
    /// not fail the submission because the forum post already exists.
    /// </summary>
    async Task PostFollowUpChunks(string threadId, List<string> chunks)
    {
        for (int i = 1; i < chunks.Count; i++)
        {
            var body = new JsonObject
            {
                ["content"] = chunks[i],
                ["allowed_mentions"] = NoMentions(),
            };
            var (ok, status, text) = await Send($"channels/{threadId}/messages", body);
            if (!ok) log.LogWarning("Discord suggestion follow-up {Index} failed: {Status} {Body}", i, (int)status, text);
        }
    }

    /// <summary>
    /// One POST to the Discord v10 REST API as the bot, retrying once on a short 429 rate limit.
    /// </summary>
    async Task<(bool Ok, HttpStatusCode Status, string Text)> Send(string path, JsonObject body)
    {
        string json = body.ToJsonString();
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://discord.com/api/v10/{path}")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bot", config.DiscordBotToken);

            using var response = await http.CreateClient().SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt == 0 && RetryDelay(text) is { } delay)
            {
                await Task.Delay(delay);
                continue;
            }

            return (response.IsSuccessStatusCode, response.StatusCode, text);
        }
    }

    /// <summary>
    /// A short Discord rate-limit wait (at most 5 s) parsed from a 429 body, or null.
    /// </summary>
    static TimeSpan? RetryDelay(string body)
    {
        try
        {
            double seconds = (double?)JsonNode.Parse(body)?["retry_after"] ?? 0;
            return seconds is > 0 and <= 5 ? TimeSpan.FromSeconds(seconds) : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// One inline embed field.
    /// </summary>
    static JsonNode Field(string name, string value) => new JsonObject { ["name"] = name, ["value"] = value, ["inline"] = true };

    /// <summary>
    /// <c>allowed_mentions</c> that pings nobody.
    /// </summary>
    static JsonObject NoMentions() => new() { ["parse"] = new JsonArray() };

    /// <summary>
    /// Splits <paramref name="text"/> into chunks of at most <see cref="MessageMax"/> characters, preferring newline or space boundaries and never
    /// splitting a UTF-16 surrogate pair.
    /// </summary>
    static List<string> SplitChunks(string text)
    {
        var chunks = new List<string>();
        int start = 0;
        while (start < text.Length)
        {
            int left = text.Length - start;
            if (left <= MessageMax)
            {
                chunks.Add(text[start..]);
                break;
            }

            int cut = FindBreak(text, start, start + MessageMax);
            chunks.Add(text[start..cut].TrimEnd());
            start = cut;
            while (start < text.Length && text[start] is ' ' or '\n') start++;
        }

        return chunks.Count > 0 ? chunks : ["_No description._"];
    }

    /// <summary>
    /// A break index in <paramref name="text"/> between <paramref name="start"/> and <paramref name="limit"/>, preferring a newline, else a space,
    /// else <paramref name="limit"/> adjusted off a high surrogate.
    /// </summary>
    static int FindBreak(string text, int start, int limit)
    {
        int floor = start + MessageMax / 2;
        int nl = text.LastIndexOf('\n', limit - 1, limit - floor);
        if (nl >= floor) return nl;

        int space = text.LastIndexOf(' ', limit - 1, limit - floor);
        if (space >= floor) return space;

        return char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
    }
}
