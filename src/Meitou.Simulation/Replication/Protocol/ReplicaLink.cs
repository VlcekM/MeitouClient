using System.Numerics;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// Where a <see cref="ReplicaLink"/> is.
/// </summary>
public enum LinkState
{
    /// <summary>
    /// The hello is sent; the welcome has not come.
    /// </summary>
    Joining,

    /// <summary>
    /// Seated: frames arrive and commands can be sent.
    /// </summary>
    Seated,

    /// <summary>
    /// The server refused the hello (<see cref="ReplicaLink.RejectReason"/>).
    /// </summary>
    Rejected,

    /// <summary>
    /// The connection closed.
    /// </summary>
    Closed,
}

/// <summary>
/// The client end of the hub's protocol (docs/replication.md "Transport and fan-out"): says hello, takes the welcome, feeds each frame to a
/// <see cref="ReplicaAssembler"/> and sends commands, the view and keep-alives. Used from one thread: it does no I/O of its own beyond the
/// connection's queues (<see cref="Pump"/> takes what arrived).
/// </summary>
public sealed class ReplicaLink : IDisposable
{
    #region Link

    /// <summary>
    /// How many frames in a row may fail to apply before the link gives up.
    /// </summary>
    const int MaxFailedFrames = 8;

    /// <summary>
    /// The connection.
    /// </summary>
    readonly IConnection _connection;

    /// <summary>
    /// The game data the assembler reads records from.
    /// </summary>
    readonly IWireRecords _records;

    /// <summary>
    /// Reads messages.
    /// </summary>
    readonly WireReader _reader = new();

    /// <summary>
    /// Builds messages.
    /// </summary>
    readonly WireWriter _writer = new(512);

    /// <summary>
    /// Encodes the commands.
    /// </summary>
    readonly CommandWire _wire;

    /// <summary>
    /// Frames that failed to apply since one applied.
    /// </summary>
    int _failedFrames;

    /// <summary>
    /// Whether a frame failed and the replica was made again: frames are dropped until the hub's restart arrives (<see cref="FrameFlags.Reset"/>).
    /// </summary>
    bool _awaitingReset;

    /// <summary>
    /// A link over <paramref name="connection"/> that says hello for <paramref name="playerId"/> at once.
    /// </summary>
    public ReplicaLink(IConnection connection, string playerId, IWireRecords records, CommandWire? wire = null)
    {
        _connection = connection;
        _records = records;
        _wire = wire ?? new CommandWire();
        PlayerId = playerId;
        _writer.Reset();
        HubProtocol.WriteHello(_writer, playerId);
        _connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// The player id the hello gave.
    /// </summary>
    public string PlayerId { get; }

    /// <summary>
    /// Where the link is.
    /// </summary>
    public LinkState State { get; private set; } = LinkState.Joining;

    /// <summary>
    /// What the welcome said (null before it).
    /// </summary>
    public Welcome? Welcome { get; private set; }

    /// <summary>
    /// The seat's replica (null before the welcome).
    /// </summary>
    public ReplicaAssembler? Assembler { get; private set; }

    /// <summary>
    /// The server's reason, when it refused the hello.
    /// </summary>
    public string? RejectReason { get; private set; }

    /// <summary>
    /// Frames applied.
    /// </summary>
    public long FramesApplied { get; private set; }

    /// <summary>
    /// Frames that could not be applied (each asked the server for keyframes).
    /// </summary>
    public long FramesFailed { get; private set; }

    /// <summary>
    /// What the last frame that did not apply said (null: none failed).
    /// </summary>
    public string? LastFailure { get; private set; }

    /// <summary>
    /// The milliseconds the assembler took to apply the frames (the replica's CPU cost).
    /// </summary>
    public double ApplyMs { get; private set; }

    /// <summary>
    /// Message bytes received.
    /// </summary>
    public long BytesReceived => _connection.BytesReceived;

    /// <summary>
    /// Closes the connection (a goodbye first) and gives the buffers back.
    /// </summary>
    public void Dispose()
    {
        if (_connection.IsOpen) SendBare(ClientMessage.Bye);

        _connection.Close("left");
        _connection.Dispose();
        _writer.Dispose();
    }

    #endregion

    #region Receiving

    /// <summary>
    /// Takes up to <paramref name="maxMessages"/> received messages: the welcome or refusal, and frames to the assembler. Returns the frames applied.
    /// </summary>
    public int Pump(int maxMessages = int.MaxValue)
    {
        int frames = 0;
        for (int i = 0; i < maxMessages && _connection.TryReceive(out var message); i++)
        {
            using (message) frames += Handle(message) ? 1 : 0;
        }

        if (State is LinkState.Joining or LinkState.Seated && !_connection.IsOpen) State = LinkState.Closed;
        return frames;
    }

    /// <summary>
    /// Acts on one message; true when it was a frame that applied.
    /// </summary>
    bool Handle(PooledMessage message)
    {
        if (message.Length == 0) return false;

        var kind = (ServerMessage)message.Span[0];
        _reader.Reset(message.Memory[1..]);
        try
        {
            switch (kind)
            {
                case ServerMessage.Welcome:
                    Seat(HubProtocol.ReadWelcome(_reader));
                    return false;
                case ServerMessage.Reject:
                    RejectReason = _reader.ReadString();
                    State = LinkState.Rejected;
                    return false;
                case ServerMessage.Frame:
                    return ApplyFrame(message.Span[1..]);
                default:
                    return false;
            }
        }
        catch (WireException)
        {
            return false;
        }
    }

    /// <summary>
    /// The welcome: the replica of the seat is made.
    /// </summary>
    void Seat(Welcome welcome)
    {
        Welcome = welcome;
        Assembler = new ReplicaAssembler(welcome.Seat, _records);
        State = LinkState.Seated;
    }

    /// <summary>
    /// Applies a frame to the replica. One that fails makes the replica anew and asks the server for keyframes; frames are dropped until the restart
    /// comes, and too many failed restarts in a row close the link.
    /// </summary>
    bool ApplyFrame(ReadOnlySpan<byte> frame)
    {
        if (Assembler is null) return false;

        bool restart = frame.Length > 2 && (frame[2] & (byte)FrameFlags.Reset) != 0;
        if (_awaitingReset && !restart) return false;

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            Assembler.Apply(frame);
        }
        catch (Exception e) when (e is WireException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            Fail(e);
            return false;
        }

        ApplyMs += System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        (_failedFrames, _awaitingReset) = (0, false);
        FramesApplied++;
        return true;
    }

    /// <summary>
    /// A frame did not apply: the replica starts over and the server is asked to restart the streams.
    /// </summary>
    void Fail(Exception e)
    {
        FramesFailed++;
        LastFailure = e.ToString();
        Assembler = new ReplicaAssembler(Welcome!.Value.Seat, _records);
        _awaitingReset = true;
        SendBare(ClientMessage.Resync);
        if (++_failedFrames > MaxFailedFrames) _connection.Close($"frames do not apply: {e.Message}");
    }

    #endregion

    #region Sending

    /// <summary>
    /// Sends <paramref name="command"/> to the server, which stamps it with this connection's seat.
    /// </summary>
    public bool SendCommand(SimCommand command)
    {
        _writer.Reset();
        HubProtocol.WriteCommand(_writer, _wire, command);
        return _connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Tells the server where the player looks, which sets what the server sends.
    /// </summary>
    public bool SendInterest(Vector3 view)
    {
        _writer.Reset();
        HubProtocol.WriteInterest(_writer, view);
        return _connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Tells the server the connection is alive (a client that sends commands or its view often needs not).
    /// </summary>
    public bool SendKeepAlive() => SendBare(ClientMessage.KeepAlive);

    /// <summary>
    /// Asks the server for every stream's keyframe.
    /// </summary>
    public bool RequestResync() => SendBare(ClientMessage.Resync);

    /// <summary>
    /// Sends a message of <paramref name="kind"/> with no fields.
    /// </summary>
    bool SendBare(ClientMessage kind)
    {
        _writer.Reset();
        HubProtocol.WriteBare(_writer, kind);
        return _connection.TrySend(_writer.Written);
    }

    #endregion
}
