using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Replication;

/// <summary>
/// The UDP transport (docs/replication.md "UDP transport"): two LiteNetLib endpoints on the loopback address and an ephemeral port.
/// </summary>
public class UdpTransportTests
{
    /// <summary>
    /// How long a wait for the other end may take before the test fails (the waits end as soon as the thing happens).
    /// </summary>
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    /// <summary>
    /// A hello, frames (one of them larger than the datagram MTU of at most 1432 bytes, one of 600 KB) and commands go both ways whole and in the
    /// order sent; a closed link is noticed by both ends, and what was sent before the close still arrives; a client that connects again with the same
    /// player id through the hub gets the seat it had.
    /// </summary>
    [Fact]
    public void UDP_transport_round_trip_keeps_messages_whole_and_ordered_notices_a_drop_and_reseats_a_reconnect()
    {
        using var listener = new UdpServerListener(0);

        MessagesArriveWholeAndInOrder(listener);
        ADroppedLinkIsNoticedByBothEnds(listener);
        AReconnectGetsItsSeatBack();
    }

    #region Messages

    /// <summary>
    /// The client's hello and commands reach the server, and the server's welcome-sized and frame-sized messages reach the client, each equal to what was sent
    /// and in order.
    /// </summary>
    static void MessagesArriveWholeAndInOrder(UdpServerListener listener)
    {
        var (client, server) = Connect(listener);
        using (client)
        using (server)
        {
            var toServer = new List<byte[]> { Hello("alice") };
            toServer.AddRange(Enumerable.Range(0, 40).Select(i => Seeded(i, 24 + i)));
            var toClient = new[] { 60, 700, 1431, 1432, 1433, 5000, 300_000, 40, 600_000, 1 }.Select(length => Pattern(length)).ToList();

            Send(client, toServer);
            Send(server, toClient);

            AssertReceived(server, toServer);
            AssertReceived(client, toClient);
            Assert.Equal(toServer.Sum(m => (long)m.Length), server.BytesReceived);
            Assert.True(client.IsOpen && server.IsOpen);
        }
    }

    /// <summary>
    /// A message of <paramref name="length"/> bytes that no other length or seed makes: every byte says where it is.
    /// </summary>
    static byte[] Pattern(int length) => Seeded(length, length);

    /// <summary>
    /// A message of <paramref name="length"/> bytes made from <paramref name="seed"/>.
    /// </summary>
    static byte[] Seeded(int seed, int length)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++) bytes[i] = (byte)(seed * 31 + i * 7 + (i >> 8));

        return bytes;
    }

    /// <summary>
    /// A hello message of <paramref name="playerId"/>.
    /// </summary>
    static byte[] Hello(string playerId)
    {
        using var writer = new WireWriter();
        HubProtocol.WriteHello(writer, playerId);
        return writer.ToArray();
    }

    /// <summary>
    /// Sends every message of <paramref name="messages"/> in order; each must be taken.
    /// </summary>
    static void Send(IConnection connection, List<byte[]> messages)
    {
        foreach (var message in messages) Assert.True(connection.TrySend(message), $"a message of {message.Length} bytes was refused");
    }

    /// <summary>
    /// Waits for as many messages as <paramref name="expected"/> has and checks each is the one sent in its place.
    /// </summary>
    static void AssertReceived(IConnection connection, List<byte[]> expected)
    {
        var received = new List<byte[]>();
        WaitUntil(() => TakeAll(connection, received) >= expected.Count, $"{expected.Count} messages (got {received.Count})");

        Assert.Equal(expected.Count, received.Count);
        for (int i = 0; i < expected.Count; i++) Assert.True(expected[i].AsSpan().SequenceEqual(received[i]), $"message {i} ({expected[i].Length} bytes) differs");
    }

    /// <summary>
    /// Moves what <paramref name="connection"/> has received into <paramref name="received"/>; returns how many that holds now.
    /// </summary>
    static int TakeAll(IConnection connection, List<byte[]> received)
    {
        while (connection.TryReceive(out var message))
        {
            using (message) received.Add(message.Span.ToArray());
        }

        return received.Count;
    }

    #endregion

    #region Dropped links

    /// <summary>
    /// A client that closes with a last message: the server gets the message, then sees the link closed with the client's reason. A server that closes: the
    /// client sees it closed with the server's reason.
    /// </summary>
    static void ADroppedLinkIsNoticedByBothEnds(UdpServerListener listener)
    {
        var (client, server) = Connect(listener);
        using (client)
        using (server)
        {
            var farewell = Pattern(3000);
            Assert.True(client.TrySend(farewell));
            client.Close("client left");

            Assert.False(client.IsOpen);
            WaitUntil(() => !server.IsOpen, "the server to see the client leave");
            Assert.Equal("client left", server.CloseReason);
            AssertReceived(server, [farewell]);
        }

        var (second, secondServer) = Connect(listener);
        using (second)
        using (secondServer)
        {
            secondServer.Close("server stopped");

            Assert.False(secondServer.IsOpen);
            WaitUntil(() => !second.IsOpen, "the client to see the server leave");
            Assert.Equal("server stopped", second.CloseReason);
            Assert.False(second.TrySend([1]));
        }
    }

    #endregion

    #region Reconnecting

    /// <summary>
    /// Through a hub on a UDP listener (a synthetic server world ticked while the clients join): alice gets a seat, drops, and connects again as alice
    /// to the same seat; bob gets another.
    /// </summary>
    static void AReconnectGetsItsSeatBack()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default);
        using var worldScope = world;
        var listener = new UdpServerListener(0);
        using var hub = new ReplicationHub(listener);

        var (first, firstSeat) = Join(world, hub, listener.Port, "alice");
        first.Dispose();
        var (again, againSeat) = Join(world, hub, listener.Port, "alice");
        var (other, otherSeat) = Join(world, hub, listener.Port, "bob");
        again.Dispose();
        other.Dispose();

        Assert.True(firstSeat >= 1);
        Assert.Equal(firstSeat, againSeat);
        Assert.NotEqual(firstSeat, otherSeat);
    }

    /// <summary>
    /// Connects as <paramref name="playerId"/> and ticks <paramref name="world"/> and the hub until the welcome arrives; returns the connection and the seat.
    /// </summary>
    static (UdpConnection Connection, int Seat) Join(SimWorld world, ReplicationHub hub, int port, string playerId)
    {
        var connection = UdpConnection.ConnectAsync("127.0.0.1", port).WaitAsync(Patience).GetAwaiter().GetResult();
        Assert.True(connection.TrySend(Hello(playerId)));

        int? seat = null;
        WaitUntil(() =>
        {
            world.RunTicks(1);
            hub.Frame(world);
            seat ??= TakeWelcome(connection);
            return seat is not null;
        }, $"{playerId}'s welcome");

        return (connection, seat!.Value);
    }

    /// <summary>
    /// The seat of a welcome among the messages <paramref name="connection"/> has received; null when none came (frames are dropped).
    /// </summary>
    static int? TakeWelcome(IConnection connection)
    {
        int? seat = null;
        var reader = new WireReader();
        while (connection.TryReceive(out var message))
        {
            using (message)
            {
                if (message.Length == 0 || (ServerMessage)message.Span[0] != ServerMessage.Welcome) continue;

                reader.Reset(message.Memory[1..]);
                seat = HubProtocol.ReadWelcome(reader).Seat;
            }
        }

        return seat;
    }

    #endregion

    #region Waiting

    /// <summary>
    /// A client connected to <paramref name="listener"/> and the server's end of the same link.
    /// </summary>
    static (UdpConnection Client, IConnection Server) Connect(UdpServerListener listener)
    {
        var client = UdpConnection.ConnectAsync("127.0.0.1", listener.Port).WaitAsync(Patience).GetAwaiter().GetResult();

        IConnection? server = null;
        WaitUntil(() => listener.TryAccept(out server), "the server to accept");
        return (client, server!);
    }

    /// <summary>
    /// Calls <paramref name="done"/> until it is true; fails naming <paramref name="what"/> after <see cref="Patience"/>.
    /// </summary>
    static void WaitUntil(Func<bool> done, string what)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!done())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail($"timed out waiting for {what}");

            Thread.Sleep(1);
        }
    }

    #endregion
}
