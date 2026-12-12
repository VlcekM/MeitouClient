using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The hub's small messages to a client (a welcome, a refusal), written on the tick thread with one writer.
/// </summary>
sealed class HubReplies : IDisposable
{
    /// <summary>
    /// The writer every reply is built in.
    /// </summary>
    readonly WireWriter _writer = new(128);

    /// <summary>
    /// Tells <paramref name="client"/> it is seated.
    /// </summary>
    public void Welcome(HubClient client, Welcome welcome)
    {
        _writer.Reset();
        HubProtocol.WriteWelcome(_writer, welcome);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Sends the configured greeting to the new seat alone, respecting the chat line limit.
    /// </summary>
    public void Greet(HubClient client, string message)
    {
        foreach (string line in message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            for (int start = 0; start < line.Length;)
            {
                int count = Math.Min(HubProtocol.MaxChatChars, line.Length - start);
                if (count > 1 && char.IsHighSurrogate(line[start + count - 1])) count--;

                _writer.Reset();
                HubProtocol.WriteChatLine(_writer, new ChatLine(ChatChannel.Global, "Server", "", line.Substring(start, count)));
                if (!client.Connection.TrySend(_writer.Written)) return;

                start += count;
            }
        }
    }

    /// <summary>
    /// Tells <paramref name="client"/> why it is refused and closes its connection once the message is written.
    /// </summary>
    public void Reject(HubClient client, string reason)
    {
        _writer.Reset();
        HubProtocol.WriteReject(_writer, reason);
        client.Connection.TrySend(_writer.Written);
        client.Connection.Close(reason);
    }

    /// <summary>
    /// Refuses <paramref name="client"/> because its mods are not the server's: sends the server's <paramref name="manifest"/> and then the reason,
    /// and closes the connection.
    /// </summary>
    public void RejectMods(HubClient client, Data.Parity.ModParityManifest manifest)
    {
        _writer.Reset();
        HubProtocol.WriteModManifest(_writer, manifest.Encode());
        client.Connection.TrySend(_writer.Written);
        Reject(client, "the mods are not the server's");
    }

    /// <summary>
    /// Answers <paramref name="client"/>'s ping <paramref name="token"/> with the world's <paramref name="tick"/>.
    /// </summary>
    public void Pong(HubClient client, uint token, long tick)
    {
        _writer.Reset();
        HubProtocol.WritePong(_writer, token, tick);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Sends <paramref name="client"/> its challenge.
    /// </summary>
    public void Challenge(HubClient client, ReadOnlySpan<byte> nonce)
    {
        _writer.Reset();
        HubProtocol.WriteChallenge(_writer, nonce);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Tells <paramref name="client"/> whether its host proof was taken.
    /// </summary>
    public void HostGrant(HubClient client, bool granted)
    {
        _writer.Reset();
        HubProtocol.WriteHostGrant(_writer, granted);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Tells <paramref name="client"/> how its admin login ended.
    /// </summary>
    public void AdminGrant(HubClient client, AdminAnswer answer)
    {
        _writer.Reset();
        HubProtocol.WriteAdminGrant(_writer, answer);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Tells <paramref name="client"/> how its host request ended.
    /// </summary>
    public void HostAnswered(HubClient client, HostRequestKind kind, HostResult result)
    {
        _writer.Reset();
        HubProtocol.WriteHostResult(_writer, kind, result);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Queues a message built elsewhere (a query's answer) on <paramref name="client"/>'s connection.
    /// </summary>
    public void Send(HubClient client, ReadOnlySpan<byte> message) => client.Connection.TrySend(message);

    /// <summary>
    /// Gives the writer's buffer back.
    /// </summary>
    public void Dispose() => _writer.Dispose();
}
