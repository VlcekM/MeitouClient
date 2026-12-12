using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Tests.Replication;

/// <summary>
/// A client's side of joining a hub, message by message as <see cref="ReplicaLink"/> does it (docs/replication.md "Identity"): the hello, the proof of
/// the challenge, and what the hub answered.
/// </summary>
static class HubJoin
{
    /// <summary>
    /// What the hub has answered a joining connection so far.
    /// </summary>
    internal sealed class Answers
    {
        /// <summary>
        /// The challenges that came, in order.
        /// </summary>
        public List<byte[]> Challenges { get; } = [];

        /// <summary>
        /// The seat of the welcome; null before it came.
        /// </summary>
        public int? Seat { get; set; }

        /// <summary>
        /// The reason of the refusal; null before one came.
        /// </summary>
        public string? Rejected { get; set; }
    }

    /// <summary>
    /// Sends the hello of the player named <paramref name="name"/> holding <paramref name="key"/>.
    /// </summary>
    internal static void SendHello(IConnection connection, string name, PlayerKey key)
    {
        using var writer = new WireWriter();
        HubProtocol.WriteHello(writer, name, null, key.PublicKey);
        Assert.True(connection.TrySend(writer.Written));
    }

    /// <summary>
    /// Sends the proof <paramref name="signature"/>.
    /// </summary>
    internal static void SendProof(IConnection connection, byte[] signature)
    {
        using var writer = new WireWriter();
        HubProtocol.WriteAnswer(writer, ClientMessage.Proof, signature);
        Assert.True(connection.TrySend(writer.Written));
    }

    /// <summary>
    /// Takes what <paramref name="connection"/> has received into <paramref name="answers"/>, answering a challenge with <paramref name="key"/>'s
    /// signature when one is given (frames are dropped).
    /// </summary>
    internal static void Take(IConnection connection, Answers answers, PlayerKey? key)
    {
        var reader = new WireReader();
        while (connection.TryReceive(out var message))
        {
            using (message)
            {
                if (message.Length == 0) continue;

                reader.Reset(message.Memory[1..]);
                Read(connection, answers, key, (ServerMessage)message.Span[0], reader);
            }
        }
    }

    /// <summary>
    /// Takes one message of <paramref name="kind"/>, its fields in <paramref name="reader"/>.
    /// </summary>
    static void Read(IConnection connection, Answers answers, PlayerKey? key, ServerMessage kind, WireReader reader)
    {
        switch (kind)
        {
            case ServerMessage.Challenge:
                byte[] nonce = HubProtocol.ReadChallenge(reader);
                answers.Challenges.Add(nonce);
                if (key is not null) SendProof(connection, key.Sign(nonce));
                break;
            case ServerMessage.Welcome:
                answers.Seat = HubProtocol.ReadWelcome(reader).Seat;
                break;
            case ServerMessage.Reject:
                answers.Rejected = reader.ReadString();
                break;
        }
    }
}
