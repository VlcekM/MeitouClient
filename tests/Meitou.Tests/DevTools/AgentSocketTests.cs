using System.Net.Sockets;
using System.Text;
using Meitou.Game.DevTools.Agents;

namespace Meitou.Tests.DevTools;

public class AgentSocketTests
{
    [Fact]
    public void A_reply_reaches_only_the_connection_that_sent_the_id_and_an_event_reaches_all()
    {
        string path = SocketPath();
        using var socket = AgentSocket.Open(path, () => "hello")!;
        using var first = new Client(path);
        using var second = new Client(path);
        Assert.Equal("hello", first.ReadLine());
        Assert.Equal("hello", second.ReadLine());

        // Both use id 1 and both commands are pending at once: each reply follows its connection.
        first.Send("1 state");
        string[] fromFirst = TakeLines(socket, 1)[0].Split(' ');
        second.Send("1 help");
        string[] fromSecond = TakeLines(socket, 1)[0].Split(' ');
        Assert.Equal(("state", "help"), (fromFirst[1], fromSecond[1]));
        Assert.Equal(("1", "1"), (socket.ClientId(fromFirst[0]), socket.ClientId(fromSecond[0])));
        Assert.True(socket.Reply(fromSecond[0], "for the second"));
        Assert.False(socket.Reply(fromSecond[0], "answered already"));
        socket.Broadcast("an event");
        Assert.True(socket.Reply(fromFirst[0], "for the first"));

        Assert.Equal("for the second", second.ReadLine());
        Assert.Equal("an event", second.ReadLine());
        Assert.Equal("an event", first.ReadLine());
        Assert.Equal("for the first", first.ReadLine());
    }

    [Fact]
    public void A_socket_file_left_behind_is_replaced_and_one_in_use_is_refused()
    {
        string path = SocketPath();
        File.WriteAllBytes(path, []);   // as a killed game leaves its socket: an empty file nobody listens on

        using var socket = AgentSocket.Open(path, () => "hello");
        Assert.NotNull(socket);
        Assert.Null(AgentSocket.Open(path, () => "hello"));

        using var client = new Client(path);
        Assert.Equal("hello", client.ReadLine());
        socket.Dispose();
        Assert.False(File.Exists(path));
    }

    /// <summary>
    /// A short path for a Unix socket (its length is limited to about a hundred bytes), gone before the test starts.
    /// </summary>
    static string SocketPath()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mt-{Guid.NewGuid():N}"[..11] + ".sock");
        File.Delete(path);
        return path;
    }

    /// <summary>
    /// The next <paramref name="count"/> lines the socket received, waited for up to five seconds.
    /// </summary>
    static List<string> TakeLines(AgentSocket socket, int count)
    {
        var lines = new List<string>();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (lines.Count < count && DateTime.UtcNow < deadline)
        {
            lines.AddRange(socket.TakeLines());
            if (lines.Count < count) Thread.Sleep(5);
        }
        return lines;
    }

    /// <summary>
    /// A connection to the socket at a path, read and written a line at a time.
    /// </summary>
    sealed class Client : IDisposable
    {
        readonly Socket _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { ReceiveTimeout = 5000 };
        readonly StreamReader _reader;

        public Client(string path)
        {
            _socket.Connect(new UnixDomainSocketEndPoint(path));
            _reader = new StreamReader(new NetworkStream(_socket), Encoding.UTF8);
        }

        public void Send(string line) => _socket.Send(Encoding.UTF8.GetBytes(line + "\n"));

        public string? ReadLine() => _reader.ReadLine();

        public void Dispose() => _socket.Dispose();
    }
}
