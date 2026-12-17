using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// The control channel's socket (<c>--control-socket</c>, docs/agent-playtest.md "The socket"): a local stream socket that carries the command
/// file's lines in and the result file's lines out. A client sends <c>&lt;id&gt; &lt;console command&gt;</c> lines and reads JSON lines: the replies
/// to its own commands and every event. Connections are served on background tasks; the game thread takes the lines (<see cref="TakeLines"/>) and
/// answers (<see cref="Reply"/>, <see cref="Broadcast"/>), so commands run where the command file's do. A line is given a ticket in place of its
/// id while it runs, so two connections, or a connection and the command file, can use the same id.
/// </summary>
sealed class AgentSocket : IDisposable
{
    /// <summary>
    /// The lines one connection may have run in a frame: a client that sends thousands at once does not hold the frame, or the others' lines.
    /// </summary>
    const int LinesPerFrame = 16;

    /// <summary>
    /// The longest line taken (bytes); a connection that sends a longer one is closed.
    /// </summary>
    const int MaxLineBytes = 65536;

    /// <summary>
    /// The lines that may wait to be sent to one connection; a client that reads so little that more pile up is disconnected.
    /// </summary>
    const int MaxWaitingLines = 8192;

    /// <summary>
    /// How long the closing channel waits for the lines still to be sent (the reply to <c>quit</c>).
    /// </summary>
    static readonly TimeSpan SendOnClose = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// The first character of a ticket, which no id a client can send starts with (ids are text without control characters in practice).
    /// </summary>
    const char TicketMark = '\u0001';

    /// <summary>
    /// One connection: its socket, the lines received from it and the lines waiting to be sent to it.
    /// </summary>
    sealed class Client(Socket socket)
    {
        /// <summary>
        /// The connection.
        /// </summary>
        public readonly Socket Socket = socket;

        /// <summary>
        /// The complete lines received and not yet taken by the game thread.
        /// </summary>
        public readonly ConcurrentQueue<string> In = new();

        /// <summary>
        /// The connection ended; its lines already received are still run.
        /// </summary>
        public volatile bool Closed;

        /// <summary>
        /// The lines taken since the connection ended. Game thread.
        /// </summary>
        public int RunSinceClosed;

        /// <summary>
        /// The task sending <see cref="Out"/>, waited for a moment when the channel closes.
        /// </summary>
        public Task Sending = Task.CompletedTask;

        /// <summary>
        /// The lines not yet sent; completed when the connection ends.
        /// </summary>
        public readonly Channel<string> Out = Channel.CreateBounded<string>(MaxWaitingLines);
    }

    /// <summary>
    /// The listening socket.
    /// </summary>
    readonly Socket _listener;

    /// <summary>
    /// The Unix socket's file, deleted when the channel closes; null for a TCP port.
    /// </summary>
    readonly string? _path;

    /// <summary>
    /// The first line a new connection gets (<see cref="Open"/>'s <c>hello</c>).
    /// </summary>
    readonly Func<string> _hello;

    /// <summary>
    /// Ends the accept loop and the connections' tasks.
    /// </summary>
    readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// The open connections.
    /// </summary>
    readonly ConcurrentDictionary<Client, byte> _clients = new();

    /// <summary>
    /// The connections that may still have lines to run: the open ones, and closed ones until their lines are taken.
    /// </summary>
    readonly ConcurrentDictionary<Client, byte> _sources = new();

    /// <summary>
    /// Counts the frames' takes: each starts with the next connection, so none is always last when a frame's time runs out.
    /// </summary>
    int _turn;

    /// <summary>
    /// Each unanswered command's connection and the id its client gave it, by its ticket (game thread only).
    /// </summary>
    readonly Dictionary<string, (Client From, string Id)> _owners = [];

    /// <summary>
    /// The tickets given so far (game thread only).
    /// </summary>
    long _tickets;

    /// <summary>
    /// Listens on <paramref name="listener"/>, already bound.
    /// </summary>
    AgentSocket(Socket listener, string? path, Func<string> hello)
    {
        (_listener, _path, _hello) = (listener, path, hello);
        _ = Task.Run(AcceptLoop);
    }

    /// <summary>
    /// Opens the socket at <paramref name="address"/>: a number is a TCP port on the loopback address, anything else the path of a Unix socket
    /// (made for its user alone; a socket's file left by a game that is gone is replaced). <paramref name="hello"/> gives the line every new connection
    /// gets first; it is called off the game thread. Null, with the reason logged, when the socket cannot be opened.
    /// </summary>
    public static AgentSocket? Open(string address, Func<string> hello)
    {
        bool tcp = int.TryParse(address, out int port);
        string? path = tcp ? null : Path.GetFullPath(address);
        Socket? listener = null;
        try
        {
            if (path is not null && !ClearStale(path)) return null;

            listener = tcp ? new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
                : new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(tcp ? new IPEndPoint(IPAddress.Loopback, port) : new UnixDomainSocketEndPoint(path!));
            if (path is not null && !OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(8);
            Console.WriteLine($"control   socket {(tcp ? listener.LocalEndPoint : path)}");
            return new AgentSocket(listener, path, hello);
        }
        catch (Exception e) when (e is SocketException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            listener?.Dispose();
            Console.WriteLine($"control   cannot open the socket {address}: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Makes way for a Unix socket at <paramref name="path"/>: a socket's file nobody listens on is deleted; false, logged, when a game answers
    /// there, or when the file holds data (a socket's is empty), so no other file is ever deleted.
    /// </summary>
    static bool ClearStale(string path)
    {
        if (!File.Exists(path)) return true;

        if (new FileInfo(path).Length > 0)
        {
            Console.WriteLine($"control   cannot open the socket {path}: a file that is not a socket is there");
            return false;
        }

        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            probe.Connect(new UnixDomainSocketEndPoint(path));
            Console.WriteLine($"control   cannot open the socket {path}: another game listens on it");
            return false;
        }
        catch (SocketException)
        {
            File.Delete(path);
            return true;
        }
    }

    /// <summary>
    /// Accepts connections until the channel closes.
    /// </summary>
    async Task AcceptLoop()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = new Client(await _listener.AcceptAsync(_stop.Token).ConfigureAwait(false));
                _clients[client] = 0;
                _sources[client] = 0;
                client.Out.Writer.TryWrite(_hello());
                client.Sending = Task.Run(() => Send(client));
                _ = Task.Run(() => Receive(client));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // the channel closed
        }
    }

    /// <summary>
    /// Reads <paramref name="client"/>'s lines into its queue until it hangs up. Only complete lines count: what a connection sent before it
    /// closed without a line end is dropped, so a command cut short never runs.
    /// </summary>
    async Task Receive(Client client)
    {
        var buffer = new byte[4096];
        var line = new MemoryStream();
        try
        {
            while (await client.Socket.ReceiveAsync(buffer, SocketFlags.None, _stop.Token).ConfigureAwait(false) is > 0 and var read)
                if (!TakeBytes(client, line, buffer.AsSpan(0, read))) break;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // the connection ended
        }
        finally
        {
            Drop(client);
        }
    }

    /// <summary>
    /// Adds received <paramref name="bytes"/> to the unfinished <paramref name="line"/> and queues every line they complete; false, logged, when
    /// the line grows past <see cref="MaxLineBytes"/>.
    /// </summary>
    static bool TakeBytes(Client client, MemoryStream line, ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            if (b == (byte)'\n')
            {
                client.In.Enqueue(Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length));
                line.SetLength(0);
            }
            else if (line.Length >= MaxLineBytes)
            {
                Console.WriteLine($"control   a socket client sent a line over {MaxLineBytes} bytes: disconnected");
                return false;
            }
            else line.WriteByte(b);
        }
        return true;
    }

    /// <summary>
    /// Sends <paramref name="client"/> its waiting lines until the connection ends.
    /// </summary>
    async Task Send(Client client)
    {
        try
        {
            await foreach (string line in client.Out.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
                await client.Socket.SendAsync(Encoding.UTF8.GetBytes(line + "\n"), SocketFlags.None, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // the connection ended
        }
        finally
        {
            Drop(client);
        }
    }

    /// <summary>
    /// Ends <paramref name="client"/>'s connection, once.
    /// </summary>
    void Drop(Client client)
    {
        if (!_clients.TryRemove(client, out _)) return;

        client.Closed = true;
        client.Out.Writer.TryComplete();
        try
        {
            client.Socket.Shutdown(SocketShutdown.Both);   // the client reads an end, not a reset
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // it is gone already
        }
        client.Socket.Dispose();
    }

    /// <summary>
    /// The lines to run this frame, at most <see cref="LinesPerFrame"/> of each connection in its order, each with a ticket in place of its id
    /// (<see cref="ClientId"/> gives the id back). A line is taken when it is asked for, so a caller that stops early leaves the rest for the
    /// next frame, which starts with another connection. Of what a connection that has ended had sent, <see cref="LinesPerFrame"/> lines
    /// still run and the rest is dropped. Game thread.
    /// </summary>
    public IEnumerable<string> TakeLines()
    {
        var sources = _sources.Keys.ToArray();
        _turn++;
        for (int i = 0; i < sources.Length; i++)
        {
            var client = sources[(i + _turn) % sources.Length];
            for (int taken = 0; taken < LinesPerFrame && !Finished(client) && client.In.TryDequeue(out string? received); taken++)
            {
                if (client.Closed) client.RunSinceClosed++;
                if (Ticketed(client, received) is { } line) yield return line;
            }
            if (client.Closed && client.In.IsEmpty) _sources.TryRemove(client, out _);
        }
    }

    /// <summary>
    /// Whether <paramref name="client"/>, its connection ended, has had its lines after that: the rest of what it sent is dropped.
    /// </summary>
    static bool Finished(Client client)
    {
        if (!client.Closed || client.RunSinceClosed < LinesPerFrame) return false;

        client.In.Clear();
        return true;
    }

    /// <summary>
    /// <paramref name="received"/> with a ticket in place of its id, the ticket noted as <paramref name="client"/>'s; null for an empty line.
    /// </summary>
    string? Ticketed(Client client, string received)
    {
        string line = received.Trim();
        if (line.Length == 0) return null;

        int space = line.IndexOf(' ');
        string ticket = $"{TicketMark}{++_tickets}";
        _owners[ticket] = (client, space < 0 ? line : line[..space]);
        return space < 0 ? ticket : ticket + line[space..];
    }

    /// <summary>
    /// The id the client gave the command with <paramref name="ticket"/>; <paramref name="ticket"/> itself when it is none of the socket's (the
    /// command file's id, the setup list's). Game thread.
    /// </summary>
    public string ClientId(string ticket) => _owners.TryGetValue(ticket, out var owner) ? owner.Id : ticket;

    /// <summary>
    /// Sends reply <paramref name="line"/> to the connection the command with <paramref name="ticket"/> came from; false when it came from none
    /// (the command file's, the setup list's). Game thread.
    /// </summary>
    public bool Reply(string ticket, string line)
    {
        if (!_owners.Remove(ticket, out var owner)) return false;

        Queue(owner.From, line);
        return true;
    }

    /// <summary>
    /// Sends event <paramref name="line"/> to every connection.
    /// </summary>
    public void Broadcast(string line)
    {
        foreach (var client in _clients.Keys) Queue(client, line);
    }

    /// <summary>
    /// Queues <paramref name="line"/> for <paramref name="client"/>; a client whose queue is full (<see cref="MaxWaitingLines"/>) is disconnected.
    /// </summary>
    void Queue(Client client, string line)
    {
        if (client.Out.Writer.TryWrite(line) || client.Closed) return;

        Console.WriteLine($"control   a socket client left {MaxWaitingLines} lines unread: disconnected");
        Drop(client);
    }

    /// <summary>
    /// Closes the listener, sends the connections what still waits for them, closes them and deletes the Unix socket's file.
    /// </summary>
    public void Dispose()
    {
        _listener.Dispose();
        var clients = _clients.Keys.ToArray();
        foreach (var client in clients) client.Out.Writer.TryComplete();
        Task.WaitAll(clients.Select(c => c.Sending).ToArray(), SendOnClose);
        _stop.Cancel();
        foreach (var client in clients) Drop(client);
        if (_path is null) return;

        try
        {
            File.Delete(_path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"control   cannot delete the socket {_path}: {e.Message}");
        }
    }
}
