namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Dedicated storage supplied by the host. A failed operation throws IOException before the hub publishes the change.
/// </summary>
internal interface IServerStore
{
    /// <summary>
    /// Saved login and chat colour for this exact login and signing key.
    /// </summary>
    (bool Granted, bool Blue) Admin(string login, string key);

    /// <summary>
    /// Change only the requested preference, keeping colour across explicit logout.
    /// </summary>
    void SetAdmin(string login, string key, bool? granted, bool? blue);

    /// <summary>
    /// Revokes remembered admin access for every signing key of <paramref name="login"/>.
    /// </summary>
    void RevokeAdmin(string login);

    /// <summary>
    /// Logins that currently have remembered admin access.
    /// </summary>
    HashSet<string> AdminLogins();

    /// <summary>
    /// Committed ticket history in numeric order.
    /// </summary>
    List<SupportTicket> Tickets();

    /// <summary>
    /// Stores one ticket and prunes the owner's oldest entry in the same transaction.
    /// </summary>
    void SaveTicket(SupportTicket ticket, int? removed);

    /// <summary>
    /// Returns the latest moderation state on first use and after external edits.
    /// </summary>
    ModerationFile.Content? RefreshModeration();

    /// <summary>
    /// Commits the changed moderation rows.
    /// </summary>
    void SaveModeration(ModerationFile.Content before, ModerationFile.Content after);

    /// <summary>
    /// Loads the channel roster at startup and on operator reload.
    /// </summary>
    ChatChannelsFile.Content Channels();

    /// <summary>
    /// Commits channel changes and membership changes together.
    /// </summary>
    void SaveChannels(ChatChannelsFile.Content channels);

    /// <summary>
    /// Logins last seen under this exact name. Older servers allowed duplicates.
    /// </summary>
    List<string> PlayersNamed(string name);

    /// <summary>
    /// Stores the latest known display name and routable IP address for <paramref name="playerId"/>.
    /// </summary>
    void RememberPlayer(string playerId, string name, string? ip, DateTime at);

    /// <summary>
    /// Returns the latest known display name and routable IP address for <paramref name="playerId"/>, falling back to existing moderation and
    /// ticket records when the player has not connected since history tracking started.
    /// </summary>
    (string? Name, string? Ip) LastSeenPlayer(string playerId);
}
