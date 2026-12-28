namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Dedicated storage supplied by the host. A failed operation throws IOException before the hub publishes the change.
/// </summary>
internal interface IServerStore
{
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
}
