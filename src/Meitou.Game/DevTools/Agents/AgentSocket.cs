using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// Loopback playtest listener. All I/O is nonblocking on the frame thread. A connection prefix follows even deferred commands until reply.
/// </summary>
sealed class AgentSocket : IDisposable
{
    /// <summary>
    /// Accepts only local agents.
    /// </summary>
    readonly TcpListener _listener;

    /// <summary>
    /// Live connections by their unique routing prefix.
    /// </summary>
    readonly Dictionary<string, AgentPeer> _peers = [];

    /// <summary>
    /// Never reuse a disconnected agent's prefix while its commands might still finish.
    /// </summary>
    long _serial;

    /// <summary>
    /// Starts listening on the requested port.
    /// </summary>
    internal AgentSocket(int port)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _listener.Server.Blocking = false;
        Console.WriteLine($"control   listening on {_listener.LocalEndpoint}");
    }

    /// <summary>
    /// Accepts new connections and pumps each peer once per frame.
    /// </summary>
    internal void Poll(Func<string, string, bool> run)
    {
        while (_peers.Count < 8 && _listener.Pending())
        {
            try
            {
                string key = (++_serial).ToString(System.Globalization.CultureInfo.InvariantCulture);
                _peers.Add(key, new AgentPeer(_listener.AcceptSocket(), key));
            }
            catch (SocketException)
            {
                break;
            }
        }

        foreach (var (key, peer) in _peers)
        {
            if (peer.Pump(run)) continue;

            peer.Dispose();
            _peers.Remove(key);
        }
    }

    /// <summary>
    /// Removes the internal prefix and finds the requester. Unprefixed setup output goes to all peers.
    /// </summary>
    internal Action<byte[]>? Destination(ref string id)
    {
        int split = id.IndexOf(':');
        if (split < 0) return Broadcast;
        if (!_peers.TryGetValue(id[..split], out var peer)) return null;

        id = id[(split + 1)..];
        return peer.Queue;
    }

    /// <summary>
    /// Delivers one JSON line to all connected agents.
    /// </summary>
    internal void Broadcast(byte[] line)
    {
        foreach (var peer in _peers.Values) peer.Queue(line);
    }

    /// <summary>
    /// Releases the port and all agent connections.
    /// </summary>
    public void Dispose()
    {
        _listener.Stop();
        foreach (var peer in _peers.Values) peer.Dispose();
        _peers.Clear();
    }
}

/// <summary>
/// A single UTF-8 line stream. Partial commands and unwritten reply tails survive across frames.
/// </summary>
sealed class AgentPeer : IDisposable
{
    /// <summary>
    /// Maximum queued output before disconnecting a stalled reader.
    /// </summary>
    const int MaxPending = 32 * 1024 * 1024;

    /// <summary>
    /// Nonblocking connection to the agent.
    /// </summary>
    readonly Socket _socket;

    /// <summary>
    /// Prefix for routing replies.
    /// </summary>
    readonly string _key;

    /// <summary>
    /// Bounded input for incomplete lines.
    /// </summary>
    readonly byte[] _input = new byte[65536];

    /// <summary>
    /// Bytes of input retained between reads.
    /// </summary>
    int _used;

    /// <summary>
    /// Queued replies and events in wire order.
    /// </summary>
    readonly Queue<byte[]> _output = [];

    /// <summary>
    /// Remaining output bytes.
    /// </summary>
    long _pending;

    /// <summary>
    /// First unsent byte of the current line.
    /// </summary>
    int _offset;

    /// <summary>
    /// Takes ownership of an accepted connection.
    /// </summary>
    internal AgentPeer(Socket socket, string key)
    {
        _socket = socket;
        _socket.Blocking = false;
        _socket.NoDelay = true;
        _key = key;
    }

    /// <summary>
    /// Retains a complete line until sent. A stalled reader is dropped at the next pump.
    /// </summary>
    internal void Queue(byte[] line)
    {
        _pending += line.Length;
        if (_pending <= MaxPending) _output.Enqueue(line);
    }

    /// <summary>
    /// Runs complete requests and sends queued output without waiting for a slow client.
    /// </summary>
    internal bool Pump(Func<string, string, bool> run)
    {
        if (_pending > MaxPending) return false;

        if (_used > 0 && _input.AsSpan(0, _used).Contains((byte)'\n')) return Dispatch(run) && Flush();

        int count = _socket.Receive(_input.AsSpan(_used), SocketFlags.None, out var error);
        if (error == SocketError.WouldBlock) return Flush();
        if (error != SocketError.Success || count == 0) return false;

        _used += count;
        return Dispatch(run) && Flush();
    }

    /// <summary>
    /// Splits on LF before decoding so reads can divide UTF-8 characters. Rejects HTTP requests from browsers.
    /// </summary>
    bool Dispatch(Func<string, string, bool> run)
    {
        int start = 0;
        for (int i = 0; i < 32; i++)
        {
            int end = Array.IndexOf(_input, (byte)'\n', start, _used - start);
            if (end < 0) break;

            string line = Encoding.UTF8.GetString(_input, start, end - start).Trim();
            start = end + 1;
            if (line.Length == 0) continue;
            if (line.Contains(" HTTP/1.", StringComparison.OrdinalIgnoreCase)) return false;

            int space = line.IndexOf(' ');
            if (space < 0) return false;

            run($"{_key}:{line[..space]}", line[(space + 1)..].Trim());
        }

        _used -= start;
        if (start > 0) Array.Copy(_input, start, _input, 0, _used);
        return _used < _input.Length || start > 0;
    }

    /// <summary>
    /// Sends as much as the socket accepts, retaining a partial line on backpressure.
    /// </summary>
    bool Flush()
    {
        while (_output.TryPeek(out var line))
        {
            int sent = _socket.Send(line.AsSpan(_offset), SocketFlags.None, out var error);
            if (error == SocketError.WouldBlock) return true;
            if (error != SocketError.Success || sent == 0) return false;

            _pending -= sent;
            _offset += sent;
            if (_offset < line.Length) return true;

            _output.Dequeue();
            _offset = 0;
        }

        return true;
    }

    /// <summary>
    /// Closes the connection.
    /// </summary>
    public void Dispose() => _socket.Dispose();
}
