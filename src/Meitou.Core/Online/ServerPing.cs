using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Meitou.Online;

/// <summary>
/// A server's answer to <see cref="ServerPing"/>.
/// </summary>
/// <param name="Info">What the server said of itself.</param>
/// <param name="PingMs">The round trip of the question and its answer, in ms.</param>
public sealed record ServerAnswer(ServerInfo Info, int PingMs);

/// <summary>
/// Asks a server what it is (<see cref="ServerQuery"/>) from a plain UDP socket and times the answer: the browser's ping, and the list service's
/// check that a server can be reached.
/// </summary>
public static class ServerPing
{
    /// <summary>
    /// The room for an answer's datagram.
    /// </summary>
    const int BufferBytes = ServerQuery.PayloadBytes + 64;

    /// <summary>
    /// Asks <paramref name="server"/> up to <paramref name="attempts"/> times, waiting <paramref name="timeout"/> for each answer; null when none
    /// came (a datagram lost, no server, a firewall).
    /// </summary>
    public static async Task<ServerAnswer?> AskAsync(IPEndPoint server, TimeSpan timeout, int attempts = 1, CancellationToken cancel = default)
    {
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (await AskOnceAsync(server, timeout, cancel).ConfigureAwait(false) is { } answer) return answer;
        }

        return null;
    }

    /// <summary>
    /// One question from a socket of its own: the answer must come from <paramref name="server"/> and repeat the question's nonce.
    /// </summary>
    static async Task<ServerAnswer?> AskOnceAsync(IPEndPoint server, TimeSpan timeout, CancellationToken cancel)
    {
        ulong nonce = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(sizeof(ulong)));
        byte[] question = ServerQuery.Datagram(ServerQuery.Request(nonce));
        byte[] buffer = new byte[BufferBytes];
        using var socket = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        waiting.CancelAfter(timeout);

        try
        {
            long sent = Stopwatch.GetTimestamp();
            await socket.SendToAsync(question, SocketFlags.None, server, waiting.Token).ConfigureAwait(false);
            while (true)
            {
                var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, server, waiting.Token).ConfigureAwait(false);
                int ms = (int)Stopwatch.GetElapsedTime(sent).TotalMilliseconds;
                if (received.RemoteEndPoint.Equals(server) && TryRead(buffer, received.ReceivedBytes, nonce, out var info)) return new(info, ms);
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return null;
        }
        catch (SocketException)
        {
            // Windows reports a closed port (ICMP port unreachable) as a reset on the next receive.
            return null;
        }
    }

    /// <summary>
    /// Reads the answer in the first <paramref name="count"/> bytes of <paramref name="buffer"/>.
    /// </summary>
    static bool TryRead(byte[] buffer, int count, ulong nonce, out ServerInfo info)
    {
        info = null!;
        return ServerQuery.TryPayload(buffer.AsSpan(0, count), out var payload) && ServerQuery.TryReadReply(payload, nonce, out info);
    }
}
