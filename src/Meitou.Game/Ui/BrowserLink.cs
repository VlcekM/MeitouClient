using System.Diagnostics;

namespace Meitou.Game.Ui;

/// <summary>
/// Opens an external HTTP(S) URL in the system browser, guarded safely on headless or sandboxed hosts.
/// </summary>
internal static class BrowserLink
{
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
