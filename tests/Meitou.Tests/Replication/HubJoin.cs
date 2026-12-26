using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Tests.Replication;

/// <summary>
/// A client's side of joining a hub, message by message as <see cref="ReplicaLink"/> does it (docs/replication.md "Identity"): the hello, the proof of
/// the challenge, the host and admin proofs and host requests, and what the hub answered.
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

        /// <summary>
        /// The answers to the host requests, in order.
        /// </summary>
        public List<(HostRequestKind Kind, HostResult Result)> HostResults { get; } = [];

        /// <summary>
        /// The answer to the admin login; null before it came.
        /// </summary>
        public AdminAnswer? AdminGrant { get; set; }

        /// <summary>
        /// The chat lines delivered, in order.
        /// </summary>
        public List<ChatLine> Chats { get; } = [];

        /// <summary>
        /// The chat refusals delivered, in order.
        /// </summary>
        public List<ChatRefusal> ChatRefusals { get; } = [];

        /// <summary>
        /// The latest custom chat channel roster received.
        /// </summary>
        public ChatChannelRoster? ChannelRoster { get; set; }

        /// <summary>
        /// The custom chat channel notices delivered, in order.
        /// </summary>
        public List<ChatChannelNotice> ChannelNotices { get; } = [];

        /// <summary>
        /// The chat translations delivered, in order.
        /// </summary>
        public List<(uint Id, string Text, Meitou.Translation.TranslatorKind By)> Translations { get; } = [];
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
    internal static void SendProof(IConnection connection, byte[] signature) => SendAnswer(connection, ClientMessage.Proof, signature);

    /// <summary>
    /// Sends the answer <paramref name="answer"/> of <paramref name="kind"/> (a proof, a host or an admin proof).
    /// </summary>
    internal static void SendAnswer(IConnection connection, ClientMessage kind, byte[] answer)
    {
        using var writer = new WireWriter();
        HubProtocol.WriteAnswer(writer, kind, answer);
        Assert.True(connection.TrySend(writer.Written));
    }

    /// <summary>
    /// Answers challenge <paramref name="nonce"/> as the host: the proof of <paramref name="token"/>, then <paramref name="key"/>'s signature.
    /// </summary>
    internal static void SendHostProof(IConnection connection, PlayerKey key, string token, byte[] nonce)
    {
        SendAnswer(connection, ClientMessage.HostAuth, JoinProof.HostAnswer(token, nonce));
        SendProof(connection, key.Sign(nonce));
    }

    /// <summary>
    /// Sends the host request <paramref name="kind"/> with <paramref name="text"/>.
    /// </summary>
    internal static void SendHostRequest(IConnection connection, HostRequestKind kind, string text)
    {
        using var writer = new WireWriter();
        HubProtocol.WriteHostRequest(writer, kind, text);
        Assert.True(connection.TrySend(writer.Written));
    }

    /// <summary>
    /// Sends a chat message on <paramref name="channel"/> with <paramref name="text"/>.
    /// </summary>
    internal static void SendChat(IConnection connection, ChatChannel channel, string text, ushort customChannelId = 0)
    {
        using var writer = new WireWriter();
        HubProtocol.WriteChat(writer, channel, text, customChannelId);
        Assert.True(connection.TrySend(writer.Written));
    }

    /// <summary>
    /// Tells the server the player reads chat in <paramref name="language"/> and what they want translated (<see cref="ClientMessage.ChatTranslation"/>).
    /// </summary>
    internal static void SendChatTranslation(IConnection connection, string language, ChatTranslationChoice choice)
    {
        using var writer = new WireWriter();
        HubProtocol.WriteChatTranslation(writer, language, choice);
        Assert.True(connection.TrySend(writer.Written));
    }

    /// <summary>
    /// Sends a custom chat channel action (<see cref="ClientMessage.ChatChannelAction"/>).
    /// </summary>
    internal static void SendChannelAction(IConnection connection, ChatChannelActionKind kind, string channel, string arg = "", byte flags = 0)
    {
        using var writer = new WireWriter();
        HubProtocol.WriteChatChannelAction(writer, kind, channel, arg, flags);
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
            case ServerMessage.HostResult:
                answers.HostResults.Add(((HostRequestKind)reader.ReadByte(), (HostResult)reader.ReadByte()));
                break;
            case ServerMessage.AdminGrant:
                answers.AdminGrant = (AdminAnswer)reader.ReadByte();
                break;
            case ServerMessage.Chat:
                answers.Chats.Add(HubProtocol.ReadChatLine(reader));
                break;
            case ServerMessage.ChatRefused:
                answers.ChatRefusals.Add((ChatRefusal)reader.ReadByte());
                break;
            case ServerMessage.ChatChannels:
                answers.ChannelRoster = HubProtocol.ReadChatChannels(reader);
                break;
            case ServerMessage.ChatChannelNotice:
                answers.ChannelNotices.Add(HubProtocol.ReadChatChannelNotice(reader));
                break;
            case ServerMessage.ChatTranslated:
                answers.Translations.Add(HubProtocol.ReadChatTranslated(reader));
                break;
        }
    }
}
