using System.Diagnostics;

namespace Meitou.Game.Ui;

/// <summary>
/// Opens an external HTTP(S) URL in the system browser, guarded safely on headless or sandboxed hosts.
/// </summary>
internal static class BrowserLink
{
    /// <summary>
    /// Canonical Kenshi Wiki base URL opened by in-game wiki buttons and links.
    /// </summary>
    internal const string KenshiWikiUrl = "https://kenshiwiki.com";

    /// <summary>
    /// MeitouClient Multiplayer guide path on the Kenshi Wiki.
    /// </summary>
    internal const string KenshiWikiMultiplayerPath = "/meitouclient/multiplayer";

    /// <summary>
    /// Display label for the MeitouClient Multiplayer guide on the Kenshi Wiki.
    /// </summary>
    internal const string KenshiWikiMultiplayerLabel = "kenshiwiki.com" + KenshiWikiMultiplayerPath;

    /// <summary>
    /// Builds a full Kenshi Wiki URL from a relative path or anchor (e.g. <c>"/meitouclient/multiplayer#boss-loot-claims"</c>).
    /// </summary>
    internal static string KenshiWiki(string path) => KenshiWikiUrl + path;

    /// <summary>
    /// Opens <paramref name="url"/> in the system browser if it is an absolute HTTP or HTTPS URI.
    /// </summary>
    internal static void Open(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return;

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
        }
    }
}
