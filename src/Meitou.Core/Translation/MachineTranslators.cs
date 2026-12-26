using System.Net.Http.Headers;
using System.Text.Json;

namespace Meitou.Translation;

/// <summary>
/// Makes the configured <see cref="IMachineTranslator"/>, and what the three share: language codes, batches, JSON requests and the services'
/// errors (read without the key, which never leaves the request's headers or body). JSON is written and read by hand: Meitou.Core is built for
/// Native AOT.
/// </summary>
public static class MachineTranslators
{
    #region Making

    /// <summary>
    /// The failed requests in a row after which a translation stops asking until its settings change or the game restarts (a wrong key or
    /// address): <see cref="ShownTranslation"/> and <see cref="ChatLineTranslation"/> alike.
    /// </summary>
    public const int MaxFailures = 6;

    /// <summary>
    /// The translator <paramref name="settings"/> name, sending through <paramref name="http"/>; null when off, or when a service that needs a key
    /// (Google, Azure) has none.
    /// </summary>
    public static IMachineTranslator? Create(TranslatorSettings settings, HttpClient http)
    {
        if (!ValidUrl(settings.Url)) return null;

        string key = settings.Key.Trim();
        string region = settings.Region.Trim();
        if (!ValidHeaderValue(key) || !ValidHeaderValue(region)) return null;

        return settings.Kind switch
        {
            TranslatorKind.LibreTranslate => new LibreTranslateTranslator(http, settings.Url, key),
            TranslatorKind.Google when key.Length > 0 => new GoogleTranslator(http, settings.Url, key),
            TranslatorKind.Azure when key.Length > 0 => new AzureTranslator(http, settings.Url, key, region),
            _ => null,
        };
    }

    /// <summary>
    /// Whether <paramref name="url"/> is empty (the service's default) or an absolute <c>http</c> or <c>https</c> address.
    /// </summary>
    public static bool ValidUrl(string url) =>
        string.IsNullOrWhiteSpace(url) || (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https");

    /// <summary>
    /// Whether <paramref name="value"/> contains no control characters that would break an HTTP header.
    /// </summary>
    static bool ValidHeaderValue(string value)
    {
        foreach (char c in value)
            if (char.IsControl(c)) return false;

        return true;
    }

    /// <summary>
    /// Whether <paramref name="kind"/>'s results must be shown with the service's attribution (Google's terms: "translated by Google").
    /// </summary>
    public static bool NeedsAttribution(TranslatorKind kind) => kind == TranslatorKind.Google;

    #endregion

    #region Languages

    /// <summary>
    /// The language part of a locale or service code: <c>de</c> of <c>de_DE</c> or <c>de-DE</c>, lower case.
    /// </summary>
    public static string LanguageOf(string code)
    {
        int cut = code.IndexOfAny(['_', '-']);
        return (cut < 0 ? code : code[..cut]).ToLowerInvariant();
    }

    /// <summary>
    /// Whether the service's detected language <paramref name="detected"/> is the language of <paramref name="locale"/> (Chinese scripts apart).
    /// </summary>
    public static bool Same(string? detected, string locale)
    {
        if (string.IsNullOrEmpty(detected)) return false;
        if (LanguageOf(detected) != LanguageOf(locale)) return false;

        return LanguageOf(locale) != "zh" || Traditional(detected) == Traditional(locale);
    }

    /// <summary>
    /// Whether a Chinese code is of the traditional script (Taiwan, Hong Kong, <c>Hant</c>).
    /// </summary>
    static bool Traditional(string code) =>
        code.Contains("TW", StringComparison.OrdinalIgnoreCase) || code.Contains("HK", StringComparison.OrdinalIgnoreCase)
        || code.Contains("Hant", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The codes a service may know <paramref name="locale"/> by, the most exact first: <c>pt-BR</c>, then <c>zh-Hans</c> or <c>zh-Hant</c> for
    /// Chinese, then <c>pt</c>.
    /// </summary>
    public static IReadOnlyList<string> Candidates(string locale)
    {
        string language = LanguageOf(locale);
        var codes = new List<string>();
        if (locale.Length > language.Length + 1) codes.Add(language + "-" + locale[(language.Length + 1)..]);
        if (language == "zh") codes.Add(Traditional(locale) ? "zh-Hant" : "zh-Hans");
        codes.Add(language);
        return codes;
    }

    #endregion

    #region Batches

    /// <summary>
    /// <paramref name="texts"/>' indices in runs of at most <paramref name="maxCount"/> texts and <paramref name="maxChars"/> characters (a text
    /// longer than that alone in its run), in order.
    /// </summary>
    public static IEnumerable<(int Start, int Count)> Batches(IReadOnlyList<string> texts, int maxCount, int maxChars)
    {
        int start = 0, chars = 0;
        for (int i = 0; i < texts.Count; i++)
        {
            bool full = i - start >= maxCount || (i > start && chars + texts[i].Length > maxChars);
            if (full)
            {
                yield return (start, i - start);
                start = i;
                chars = 0;
            }

            chars += texts[i].Length;
        }

        if (texts.Count > start) yield return (start, texts.Count - start);
    }

    #endregion

    #region Requests

    /// <summary>
    /// The JSON <paramref name="write"/> writes, as a request body.
    /// </summary>
    internal static ByteArrayContent Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) write(writer);

        var content = new ByteArrayContent(buffer.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return content;
    }

    /// <summary>
    /// Sends <paramref name="request"/> and reads its JSON answer; a refusal (an error status) throws <see cref="MachineTranslationException"/>
    /// with the status and the service's own message.
    /// </summary>
    internal static async Task<JsonDocument> SendAsync(HttpClient http, HttpRequestMessage request, string service, CancellationToken cancel)
    {
        using var response = await http.SendAsync(request, cancel).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new MachineTranslationException($"{service} refused ({(int)response.StatusCode}): {ErrorOf(body)}");

        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            throw new MachineTranslationException($"{service} gave an answer that is not JSON.");
        }
    }

    /// <summary>
    /// The message of a service's error answer (<c>{"error": "..."}</c> or <c>{"error": {"message": "..."}}</c>), cut to a line; the answer's start
    /// when it has none.
    /// </summary>
    static string ErrorOf(string body)
    {
        string message = body;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("error", out var error))
            {
                message = error.ValueKind == JsonValueKind.String ? error.GetString() ?? ""
                    : error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var text) ? text.GetString() ?? "" : message;
            }
        }
        catch (JsonException)
        {
        }

        message = message.ReplaceLineEndings(" ").Trim();
        return message.Length > 200 ? message[..200] : message;
    }

    /// <summary>
    /// <paramref name="url"/> without a trailing slash, or <paramref name="fallback"/> when blank.
    /// </summary>
    internal static string BaseUrl(string url, string fallback) =>
        (string.IsNullOrWhiteSpace(url) ? fallback : url.Trim()).TrimEnd('/');

    /// <summary>
    /// A text property of <paramref name="element"/>, or null.
    /// </summary>
    internal static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    #endregion
}
