using System.Net.Sockets;

namespace Meitou.Game.Host;

/// <summary>
/// The one way a server opens a port of its own (the hub's, RCON's, the admin page's): a port it cannot open becomes a
/// <see cref="ListenFailedException"/> saying why, which the server loop logs before it ends the run. Never let a listener's socket or bind exception
/// reach the loop unhandled.
/// </summary>
static class ListenFailure
{
    /// <summary>
    /// <paramref name="open"/>'s listener for <paramref name="service"/> (the log's column: hub, rcon, admin) on <paramref name="port"/>; a socket or
    /// bind failure is thrown again as a <see cref="ListenFailedException"/>.
    /// </summary>
    internal static T Guard<T>(string service, int port, Func<T> open)
    {
        try
        {
            return open();
        }
        catch (Exception e) when (e is SocketException or IOException)
        {
            throw new ListenFailedException(service, Describe(port, e), e);
        }
    }

    /// <summary>
    /// <see cref="Guard{T}"/> for a listener started in place (<paramref name="open"/> returns nothing).
    /// </summary>
    internal static void Guard(string service, int port, Action open) => Guard(service, port, () =>
    {
        open();
        return true;
    });

    /// <summary>
    /// Why <paramref name="port"/> could not be opened, from the socket error under <paramref name="e"/> (Kestrel wraps it twice). UDP's listener
    /// reports no error, only that the bind failed.
    /// </summary>
    static string Describe(int port, Exception e) => SocketErrorOf(e) switch
    {
        SocketError.AddressAlreadyInUse => $"port {port} is already in use on this computer: another server, or another program, holds it",
        SocketError.AccessDenied => $"port {port} is reserved or blocked on this computer",
        null => $"{e.Message}: another server, or another program, may hold it",
        _ => $"port {port}: {e.Message}",
    };

    /// <summary>
    /// The error of the first <see cref="SocketException"/> in <paramref name="e"/>'s chain; null when there is none.
    /// </summary>
    static SocketError? SocketErrorOf(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is SocketException socket) return socket.SocketErrorCode;
        }

        return null;
    }
}

/// <summary>
/// A server's <see cref="Service"/> could not listen (<see cref="ListenFailure"/>): its port is taken or the transport refused; the message says
/// which, for the log.
/// </summary>
sealed class ListenFailedException(string service, string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>
    /// The service that could not listen, as the log's column names it (hub, rcon, admin).
    /// </summary>
    public string Service { get; } = service;
}
