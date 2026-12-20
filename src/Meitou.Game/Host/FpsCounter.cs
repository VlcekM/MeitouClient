using System.Globalization;

namespace Meitou.Game.Host;

/// <summary>
/// The debug overlays' lines both hosts share: the fps counter's two (Shift+F9), the frames shown a second and, in a joined game, the round trip
/// to the server; and F11's tick time.
/// </summary>
static class FpsCounter
{
    /// <summary>
    /// The first line: <paramref name="fps"/> frames shown a second.
    /// </summary>
    internal static string FpsLine(double fps) => string.Create(CultureInfo.InvariantCulture, $"FPS: {fps:0}");

    /// <summary>
    /// The second line: the round trip <paramref name="roundTripSeconds"/> to the server in ms; null (no line) for a session with no link.
    /// </summary>
    internal static string? PingLine(double? roundTripSeconds) => roundTripSeconds is not { } seconds
        ? null
        : string.Create(CultureInfo.InvariantCulture, $"Ping: {seconds * 1000:0} ms");

    /// <summary>
    /// F11's tick time line: a world tick's smoothed wall time beside the time a tick has at 1x, the session's own where it runs the world
    /// (<see cref="ClientSession.TickMs"/>), else the server's as its clock tells it (<see cref="Simulation.Session.ClockMode.TickMs"/>); null
    /// while none is measured.
    /// </summary>
    internal static string? TickLine(ClientSession session)
    {
        var clock = session.CurrentSnapshot.Clock;
        double ms = session.HasWorld ? session.TickMs : clock.Mode.TickMs;
        if (ms <= 0) return null;

        string where = session.HasWorld ? "" : " on the server";
        return string.Create(CultureInfo.InvariantCulture, $"  tick time     {ms:0.0} ms{where} (a tick has {clock.TickSeconds * 1000:0.0} ms at 1x)");
    }
}
