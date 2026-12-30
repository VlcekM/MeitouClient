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
    /// Tells <paramref name="client"/> its place in the login queue.
    /// </summary>
    public void QueueStatus(HubClient client, QueueStatus status)
    {
        _writer.Reset();
        HubProtocol.WriteQueueStatus(_writer, status);
        client.Connection.TrySend(_writer.Written);
    }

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
    /// Sends the configured greeting and optional community links to the new seat alone.
    /// </summary>
    public void Greet(HubClient client, string? message, string? discordUrl = null, string? kofiUrl = null)
    {
        _writer.Reset();
        string text = string.IsNullOrWhiteSpace(message) ? "" : message.ReplaceLineEndings("\n").Trim();
        HubProtocol.WriteMotd(_writer, text, discordUrl, kofiUrl);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Shows <paramref name="client"/>'s player a moderator's warning.
    /// </summary>
    public void Warn(HubClient client, HostWarning warning)
    {
        _writer.Reset();
        HubProtocol.WriteWarning(_writer, warning);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Sends a private ticket to its authorized viewer.
    /// </summary>
    public void Ticket(HubClient client, TicketPage page)
    {
        _writer.Reset();
        page.Write(_writer);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Sends the server's join rules to <paramref name="client"/> after seating.
    /// </summary>
    public void ServerRules(HubClient client, ServerRulesPayload payload)
    {
        _writer.Reset();
        HubProtocol.WriteServerRules(_writer, payload);
        client.Connection.TrySend(_writer.Written);
    }

    /// <summary>
    /// Sends <paramref name="client"/> the settings the server's world plays by, <paramref name="json"/>.
    /// </summary>
    public void WorldSettings(HubClient client, string json)
    {
        _writer.Reset();
        HubProtocol.WriteWorldSettings(_writer, json);
        client.Connection.TrySend(_writer.Written);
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
        Manifest(client, manifest);
        Reject(client, "the mods are not the server's");
    }

    /// <summary>
    /// Answers <paramref name="client"/>'s question for the server's mods with its <paramref name="manifest"/> and closes the connection.
    /// </summary>
    public void ModList(HubClient client, Data.Parity.ModParityManifest manifest)
    {
        Manifest(client, manifest);
        client.Connection.Close("mod list sent");
    }

    /// <summary>
    /// Sends <paramref name="client"/> the server's <paramref name="manifest"/>.
    /// </summary>
    void Manifest(HubClient client, Data.Parity.ModParityManifest manifest)
    {
        _writer.Reset();
        HubProtocol.WriteModManifest(_writer, manifest.Encode());
        client.Connection.TrySend(_writer.Written);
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
        if (answer == AdminAnswer.Granted && !client.BlueAdminName) AdminColour(client);
    }

    /// <summary>
    /// Echo the sender's own chat preference to their F10 menu.
    /// </summary>
    public void AdminColour(HubClient client)
    {
        _writer.Reset();
        _writer.WriteByte((byte)ServerMessage.AdminColour);
        _writer.WriteByte(client.BlueAdminName ? (byte)1 : (byte)0);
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
