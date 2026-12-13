using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Meitou.Game.Host;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Source RCON TCP server for a dedicated server (docs/dedicated-server.md "RCON"): accepts standard Valve Source RCON clients
/// (<c>mcrcon</c>, server panels), checks <see cref="PasswordVariable"/> with per-IP brute-force lockout, and hands commands to the main loop via
/// <see cref="Poll"/> so every server action runs on the frame thread.
/// </summary>
sealed class RconServer : IDisposable
{
    #region Lifecycle

    /// <summary>
    /// The environment variable holding the RCON password (never on the command line, which log.txt records).
    /// </summary>
    public const string PasswordVariable = "MEITOU_RCON_PASSWORD";

    /// <summary>
    /// The default bind address when <c>--rcon-bind</c> is omitted: loopback only, since Source RCON sends its password in plaintext.
    /// </summary>
    public const string DefaultBind = "127.0.0.1";

    /// <summary>
    /// The most simultaneous RCON client connections accepted at once.
    /// </summary>
    const int MaxClients = 8;

    /// <summary>
    /// The idle read timeout before a quiet client connection is closed.
    /// </summary>
    static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The TCP listener accepting RCON clients.
    /// </summary>
    readonly TcpListener _listener;

    /// <summary>
    /// SHA-256 hash of the configured password for constant-time verification without leaking password length.
    /// </summary>
    readonly byte[] _passwordHash;

    /// <summary>
    /// Cancels the accept loop and all active client tasks on disposal.
    /// </summary>
    readonly CancellationTokenSource _shutdown = new();

    /// <summary>
    /// Commands received from authenticated clients waiting to run on the frame thread.
    /// </summary>
    readonly ConcurrentQueue<PendingCommand> _pending = [];

    /// <summary>
    /// Limits the number of concurrent client connections.
    /// </summary>
    readonly SemaphoreSlim _clientSlots = new(MaxClients, MaxClients);

    /// <summary>
    /// Whether this server has been disposed.
    /// </summary>
    int _disposed;

    /// <summary>
    /// A command queued from a client connection together with its reply sink.
    /// </summary>
    readonly record struct PendingCommand(string Line, TaskCompletionSource<string> Reply);

    /// <summary>
    /// Starts the RCON listener on <paramref name="address"/>:<paramref name="port"/> with <paramref name="password"/>.
    /// </summary>
    RconServer(IPAddress address, int port, string password)
    {
        _passwordHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        _listener = new TcpListener(address, port);
        _listener.Start();
        Endpoint = (IPEndPoint)_listener.LocalEndpoint;
        Console.WriteLine($"rcon      listening on {Endpoint}");
        _ = Task.Run(AcceptLoop);
    }

    /// <summary>
    /// The bound TCP endpoint.
    /// </summary>
    public IPEndPoint Endpoint { get; }

    /// <summary>
    /// Starts the RCON server when <c>--rcon-port</c> and <see cref="PasswordVariable"/> are both configured; null otherwise.
    /// </summary>
    public static RconServer? Start(GameOptions options)
    {
        if (options.RconPort is not { } port) return null;

        string? password = Environment.GetEnvironmentVariable(PasswordVariable);
        if (string.IsNullOrEmpty(password))
        {
            Console.WriteLine($"rcon      not started: {PasswordVariable} is not set");
            return null;
        }

        var address = IPAddress.Parse(options.RconBind ?? DefaultBind);
        return new RconServer(address, port, password);
    }

    /// <summary>
    /// Drains queued RCON commands on the frame thread, invoking <paramref name="execute"/> for each with its reply callback.
    /// </summary>
    public void Poll(Action<string, Action<string>> execute)
    {
        while (_pending.TryDequeue(out var item)) execute(item.Line, text => item.Reply.TrySetResult(text));
    }

    /// <summary>
    /// Stops listening, cancels active client tasks and cancels any queued commands.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _shutdown.Cancel();
        try
        {
            _listener.Stop();
        }
        catch (SocketException)
        {
        }

        while (_pending.TryDequeue(out var item)) item.Reply.TrySetCanceled();
        _shutdown.Dispose();
        _clientSlots.Dispose();
    }

    /// <summary>
    /// Accepts incoming TCP connections until shutdown, enforcing <see cref="MaxClients"/>.
    /// </summary>
    async Task AcceptLoop()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_shutdown.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (_shutdown.IsCancellationRequested) break;
                continue;
            }

            if (!_clientSlots.Wait(0))
            {
                client.Dispose();
                continue;
            }

            _ = Task.Run(() => ServeClient(client));
        }
    }

    #endregion

    #region Protocol

    /// <summary>
    /// Source RCON packet type: client authentication request.
    /// </summary>
    const int TypeAuth = 3;

    /// <summary>
    /// Source RCON packet type: command execution (client to server) or authentication response (server to client).
    /// </summary>
    const int TypeExecOrAuthResponse = 2;

    /// <summary>
    /// Source RCON packet type: command response (server to client) or multi-packet probe (client to server).
    /// </summary>
    const int TypeResponseValue = 0;

    /// <summary>
    /// Minimum valid packet body-plus-header size: 4-byte id + 4-byte type + 2 null terminators.
    /// </summary>
    const int MinPacketSize = 10;

    /// <summary>
    /// Maximum incoming packet size accepted from a client (standard Source RCON limit).
    /// </summary>
    const int MaxIncomingSize = 4096;

    /// <summary>
    /// Maximum UTF-8 bytes per outgoing response packet body before splitting into multiple packets.
    /// </summary>
    const int MaxResponseBytes = 3900;

    /// <summary>
    /// Handles a single RCON TCP connection from authentication through command execution until disconnect or error.
    /// </summary>
    async Task ServeClient(TcpClient client)
    {
        string address = RemoteAddress(client);
        try
        {
            using (client)
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                await SessionLoop(stream, address).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (SocketException)
        {
        }
        finally
        {
            _clientSlots.Release();
        }
    }

    /// <summary>
    /// Reads and answers packets on <paramref name="stream"/> until the client disconnects, fails auth or times out.
    /// </summary>
    async Task SessionLoop(NetworkStream stream, string address)
    {
        bool authenticated = false;
        while (!_shutdown.IsCancellationRequested)
        {
            var packet = await ReadPacket(stream).ConfigureAwait(false);
            if (packet is not { } req) return;

            if (req.Type == TypeAuth)
            {
                authenticated = await HandleAuth(stream, address, req.Id, req.Body).ConfigureAwait(false);
                if (!authenticated) return;
                continue;
            }

            if (!authenticated)
            {
                await WritePacket(stream, -1, TypeExecOrAuthResponse, "").ConfigureAwait(false);
                return;
            }

            if (req.Type == TypeResponseValue)
            {
                await WritePacket(stream, req.Id, TypeResponseValue, "").ConfigureAwait(false);
                continue;
            }

            if (req.Type == TypeExecOrAuthResponse)
            {
                string reply = await Dispatch(req.Body).ConfigureAwait(false);
                await WriteResponse(stream, req.Id, reply).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Verifies an authentication packet and sends the standard Source RCON empty response followed by the auth response.
    /// </summary>
    async Task<bool> HandleAuth(NetworkStream stream, string address, int id, string password)
    {
        var result = CheckPassword(address, password);
        if (result is AuthResult.Granted or AuthResult.Wrong) Console.WriteLine($"rcon      auth from {address}: {result}");

        await WritePacket(stream, id, TypeResponseValue, "").ConfigureAwait(false);
        await WritePacket(stream, result == AuthResult.Granted ? id : -1, TypeExecOrAuthResponse, "").ConfigureAwait(false);
        return result == AuthResult.Granted;
    }

    /// <summary>
    /// Enqueues <paramref name="command"/> onto the frame thread and awaits its reply text.
    /// </summary>
    Task<string> Dispatch(string command)
    {
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending.Enqueue(new PendingCommand(command, reply));
        return reply.Task.WaitAsync(_shutdown.Token);
    }

    /// <summary>
    /// Reads one Source RCON packet from <paramref name="stream"/>; null on clean EOF, invalid size or idle timeout.
    /// </summary>
    async Task<(int Id, int Type, string Body)?> ReadPacket(NetworkStream stream)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        timeout.CancelAfter(IdleTimeout);

        byte[] sizeBuf = new byte[4];
        if (!await ReadExact(stream, sizeBuf, timeout.Token).ConfigureAwait(false)) return null;

        int size = BinaryPrimitives.ReadInt32LittleEndian(sizeBuf);
        if (size < MinPacketSize || size > MaxIncomingSize) return null;

        byte[] payload = new byte[size];
        if (!await ReadExact(stream, payload, timeout.Token).ConfigureAwait(false)) return null;

        int id = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(0, 4));
        int type = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4, 4));
        int bodyLen = size - MinPacketSize;
        string body = bodyLen > 0 ? Encoding.UTF8.GetString(payload, 8, bodyLen).TrimEnd('\0') : "";
        return (id, type, body);
    }

    /// <summary>
    /// Reads exactly <paramref name="buffer"/>.Length bytes from <paramref name="stream"/>; false on EOF before completion.
    /// </summary>
    static async Task<bool> ReadExact(NetworkStream stream, byte[] buffer, CancellationToken token)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset), token).ConfigureAwait(false);
            if (read == 0) return false;

            offset += read;
        }

        return true;
    }

    /// <summary>
    /// Sends <paramref name="text"/> as one or more <see cref="TypeResponseValue"/> packets, splitting on UTF-8 boundaries when long.
    /// </summary>
    async Task WriteResponse(NetworkStream stream, int id, string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        if (utf8.Length <= MaxResponseBytes)
        {
            await WritePacketBytes(stream, id, TypeResponseValue, utf8).ConfigureAwait(false);
            return;
        }

        int offset = 0;
        while (offset < utf8.Length)
        {
            int count = ChunkLength(utf8, offset, MaxResponseBytes);
            await WritePacketBytes(stream, id, TypeResponseValue, utf8.AsMemory(offset, count)).ConfigureAwait(false);
            offset += count;
        }
    }

    /// <summary>
    /// Largest byte count up to <paramref name="max"/> from <paramref name="offset"/> that does not split a multi-byte UTF-8 sequence.
    /// </summary>
    static int ChunkLength(byte[] utf8, int offset, int max)
    {
        int end = Math.Min(utf8.Length, offset + max);
        if (end == utf8.Length) return end - offset;

        while (end > offset && (utf8[end] & 0b1100_0000) == 0b1000_0000) end--;
        return end > offset ? end - offset : Math.Min(utf8.Length - offset, max);
    }

    /// <summary>
    /// Encodes and writes a single Source RCON packet with string <paramref name="body"/>.
    /// </summary>
    Task WritePacket(NetworkStream stream, int id, int type, string body) =>
        WritePacketBytes(stream, id, type, Encoding.UTF8.GetBytes(body));

    /// <summary>
    /// Encodes and writes a single Source RCON packet with UTF-8 <paramref name="body"/>.
    /// </summary>
    async Task WritePacketBytes(NetworkStream stream, int id, int type, ReadOnlyMemory<byte> body)
    {
        int size = MinPacketSize + body.Length;
        byte[] packet = new byte[4 + size];
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(0, 4), size);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4, 4), id);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(8, 4), type);
        body.Span.CopyTo(packet.AsSpan(12));
        await stream.WriteAsync(packet, _shutdown.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// The IP address of <paramref name="client"/> without its port, for logging and lockout tracking.
    /// </summary>
    static string RemoteAddress(TcpClient client) =>
        client.Client.RemoteEndPoint is IPEndPoint ep ? ep.Address.ToString() : "unknown";

    #endregion

    #region Authentication

    /// <summary>
    /// Wrong passwords from one IP before it is locked out (matches <c>HubAdmins</c>).
    /// </summary>
    const int MaxFailures = 5;

    /// <summary>
    /// Lockout duration after <see cref="MaxFailures"/> wrong passwords (matches <c>HubAdmins</c>).
    /// </summary>
    static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Cap on tracked IP entries before expired entries are pruned.
    /// </summary>
    const int PruneAbove = 1024;

    /// <summary>
    /// Guards <see cref="_failures"/> across concurrent client tasks.
    /// </summary>
    readonly Lock _authLock = new();

    /// <summary>
    /// Failed authentication counts and lockout timestamps by client IP address.
    /// </summary>
    readonly Dictionary<string, (int Failures, long LockedUntil)> _failures = [];

    /// <summary>
    /// Outcome of a password check.
    /// </summary>
    enum AuthResult
    {
        /// <summary>
        /// Password matched.
        /// </summary>
        Granted,

        /// <summary>
        /// Password did not match.
        /// </summary>
        Wrong,

        /// <summary>
        /// Client IP is temporarily locked out after too many wrong attempts.
        /// </summary>
        LockedOut,
    }

    /// <summary>
    /// Checks <paramref name="password"/> for <paramref name="address"/>, updating the per-IP lockout state.
    /// </summary>
    AuthResult CheckPassword(string address, string password)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        lock (_authLock)
        {
            if (IsLockedOut(address)) return AuthResult.LockedOut;

            if (CryptographicOperations.FixedTimeEquals(_passwordHash, hash))
            {
                _failures.Remove(address);
                return AuthResult.Granted;
            }

            CountFailure(address);
            return AuthResult.Wrong;
        }
    }

    /// <summary>
    /// Whether <paramref name="address"/> is currently locked out; clears an expired lock.
    /// </summary>
    bool IsLockedOut(string address)
    {
        if (!_failures.TryGetValue(address, out var entry) || entry.LockedUntil == 0) return false;
        if (Stopwatch.GetTimestamp() < entry.LockedUntil) return true;

        _failures.Remove(address);
        return false;
    }

    /// <summary>
    /// Records one failed attempt for <paramref name="address"/> and locks it out on the <see cref="MaxFailures"/>th.
    /// </summary>
    void CountFailure(string address)
    {
        if (_failures.Count > PruneAbove) Prune();

        int failures = (_failures.TryGetValue(address, out var entry) ? entry.Failures : 0) + 1;
        long lockedUntil = failures >= MaxFailures ? Stopwatch.GetTimestamp() + (long)(LockFor.TotalSeconds * Stopwatch.Frequency) : 0;
        _failures[address] = (failures, lockedUntil);
    }

    /// <summary>
    /// Drops entries that are no longer locked out.
    /// </summary>
    void Prune()
    {
        long now = Stopwatch.GetTimestamp();
        foreach (var (address, entry) in _failures.ToList())
        {
            if (entry.LockedUntil <= now) _failures.Remove(address);
        }
    }

    #endregion
}
