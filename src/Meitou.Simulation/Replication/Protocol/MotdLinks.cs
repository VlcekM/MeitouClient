namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// The server's MOTD payload (<see cref="ServerMessage.Motd"/>): optional greeting text plus optional verified Discord and Ko-fi links.
/// </summary>
/// <param name="Text">The server's greeting text (empty when only links are configured).</param>
/// <param name="DiscordUrl">Optional verified Discord invite URL (empty when unset).</param>
/// <param name="KofiUrl">Optional verified Ko-fi page URL (empty when unset).</param>
public sealed record MotdPayload(string Text, string DiscordUrl, string KofiUrl);

/// <summary>
/// Single-source validation and display formatting for optional dedicated-server Discord and Ko-fi MOTD links.
/// </summary>
public static class MotdLinks
{
    /// <summary>
    /// Maximum accepted character length for a MOTD link URL.
    /// </summary>
    public const int MaxUrlChars = 256;

    /// <summary>
    /// Validates and normalises a configured Discord invite URL (<c>https://discord.gg/…</c> or <c>https://discord.com/invite/…</c>);
    /// returns null when empty, or throws <see cref="ArgumentException"/> when invalid.
    /// </summary>
    public static string? ParseDiscord(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (TryNormalizeDiscord(value) is { } url) return url;

        throw new ArgumentException("Expected a Discord invite URL (https://discord.gg/… or https://discord.com/invite/…).");
    }

    /// <summary>
    /// Validates and normalises a configured Ko-fi page URL (<c>https://ko-fi.com/…</c>); returns null when empty,
    /// or throws <see cref="ArgumentException"/> when invalid.
    /// </summary>
    public static string? ParseKofi(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (TryNormalizeKofi(value) is { } url) return url;

        throw new ArgumentException("Expected a Ko-fi URL (https://ko-fi.com/…).");
    }

    /// <summary>
    /// Returns the trimmed canonical Discord invite URL when <paramref name="value"/> is a valid HTTPS Discord invite, or null otherwise.
    /// </summary>
    public static string? TryNormalizeDiscord(string? value)
    {
        if (!TryParseHttps(value, out var uri)) return null;

        string host = uri.Host;
        string path = uri.AbsolutePath;
        bool valid = host.Equals("discord.gg", StringComparison.OrdinalIgnoreCase)
            || host.Equals("www.discord.gg", StringComparison.OrdinalIgnoreCase)
                ? HasNonEmptySegment(path, "/")
                : (host.Equals("discord.com", StringComparison.OrdinalIgnoreCase)
                    || host.Equals("www.discord.com", StringComparison.OrdinalIgnoreCase)
                    || host.Equals("discordapp.com", StringComparison.OrdinalIgnoreCase)
                    || host.Equals("www.discordapp.com", StringComparison.OrdinalIgnoreCase))
                  && HasNonEmptySegment(path, "/invite/");

        return valid ? uri.AbsoluteUri : null;
    }

    /// <summary>
    /// Returns the trimmed canonical Ko-fi URL when <paramref name="value"/> is a valid HTTPS Ko-fi page URL, or null otherwise.
    /// </summary>
    public static string? TryNormalizeKofi(string? value)
    {
        if (!TryParseHttps(value, out var uri)) return null;

        string host = uri.Host;
        bool isKofi = host.Equals("ko-fi.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("www.ko-fi.com", StringComparison.OrdinalIgnoreCase);

        return isKofi && HasNonEmptySegment(uri.AbsolutePath, "/") ? uri.AbsoluteUri : null;
    }

    /// <summary>
    /// Formats a validated URL into a compact display label without scheme, <c>www.</c> prefix, or trailing slash.
    /// </summary>
    public static string DisplayLabel(string url)
    {
        ReadOnlySpan<char> span = url.AsSpan().Trim();
        if (span.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) span = span[8..];
        else if (span.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) span = span[7..];

        if (span.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) span = span[4..];
        span = span.TrimEnd('/');
        return span.ToString();
    }

    /// <summary>
    /// Parses a bounded absolute HTTPS URI with no embedded credentials, control characters, or non-default port.
    /// </summary>
    static bool TryParseHttps(string? value, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(value)) return false;

        string trimmed = value.Trim();
        if (trimmed.Length > MaxUrlChars) return false;

        for (int i = 0; i < trimmed.Length; i++)
        {
            if (char.IsControl(trimmed[i]) || char.IsWhiteSpace(trimmed[i])) return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme != Uri.UriSchemeHttps || !parsed.IsDefaultPort || parsed.UserInfo.Length > 0) return false;

        uri = parsed;
        return true;
    }

    /// <summary>
    /// Whether <paramref name="path"/> begins with <paramref name="prefix"/> followed by at least one non-slash character.
    /// </summary>
    static bool HasNonEmptySegment(string path, string prefix)
    {
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

        string rest = path[prefix.Length..].Trim('/');
        return rest.Length > 0;
    }
}
