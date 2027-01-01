namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// A private action on the ticket currently shown, or on zero for a new request.
/// </summary>
public enum TicketAction : byte
{
    /// <summary>
    /// Show a ticket by number or the first available one.
    /// </summary>
    Show,

    /// <summary>
    /// Open a new request.
    /// </summary>
    Submit,

    /// <summary>
    /// Save a reply and close an open request.
    /// </summary>
    Resolve,

    /// <summary>
    /// The owner read the answer.
    /// </summary>
    Read,

    /// <summary>
    /// Add a message without closing.
    /// </summary>
    Reply,

    /// <summary>
    /// Request more information.
    /// </summary>
    Ask,

    /// <summary>
    /// Set the responsible moderator.
    /// </summary>
    Assign,

    /// <summary>
    /// Resume a closed conversation.
    /// </summary>
    Reopen,

    /// <summary>
    /// Close a duplicate under another open incident.
    /// </summary>
    Merge,

    /// <summary>
    /// Record a public issue number.
    /// </summary>
    Link,
}

/// <summary>
/// The result of a ticket operation, distinct from unsolicited inbox updates.
/// </summary>
public enum TicketResult : byte
{
    /// <summary>
    /// Current view, including on join and role changes.
    /// </summary>
    Update,

    /// <summary>
    /// The submission or reply was saved.
    /// </summary>
    Saved,

    /// <summary>
    /// Refused or unavailable. The client should keep the draft.
    /// </summary>
    Failed,
}

/// <summary>
/// One row in the admin ticket browser list.
/// </summary>
public sealed record TicketListEntry(int Id, string Name, string Preview, bool Resolved);

/// <summary>
/// A private message in addition to the initial request and final answer.
/// </summary>
public sealed record TicketMessage(bool Admin, string Text, DateTime At);

/// <summary>
/// A single ticket visible to this connection. The arrows refer only to other visible tickets. Zero means no ticket in that direction.
/// </summary>
public sealed record TicketPage(bool Admin, int Open, int Previous, int Next, int Id, string Name, string Request, string Reply, bool Unread,
    TicketResult Result)
{
    /// <summary>
    /// Maximum length of a request or reply.
    /// </summary>
    public const int Limit = 1000;

    /// <summary>
    /// Maximum number of browser rows included in an admin ticket page.
    /// </summary>
    public const int MaxItems = 200;

    /// <summary>
    /// Maximum length of a request preview in a browser row.
    /// </summary>
    public const int PreviewLimit = 60;

    /// <summary>
    /// Browser rows visible to an admin (open oldest first, then resolved newest first). Empty for players.
    /// </summary>
    public IReadOnlyList<TicketListEntry> Items { get; init; } = [];

    /// <summary>
    /// Server display name.
    /// </summary>
    public string Server { get; init; } = "";

    /// <summary>
    /// Private context for the administrator.
    /// </summary>
    public string Context { get; init; } = "";

    /// <summary>
    /// Moderator handling the ticket.
    /// </summary>
    public string Assignee { get; init; } = "";

    /// <summary>
    /// The admin requested additional information.
    /// </summary>
    public bool Waiting { get; init; }

    /// <summary>
    /// Conversation in chronological order.
    /// </summary>
    public TicketMessage[] Messages { get; init; } = [];

    /// <summary>
    /// Bounded conversation per page.
    /// </summary>
    internal const int MaxMessages = 32;

    /// <summary>
    /// Sends display data only, never account identifiers.
    /// </summary>
    internal void Write(WireWriter writer)
    {
        writer.WriteByte((byte)ServerMessage.Ticket);
        writer.WriteByte((byte)Result);
        writer.WriteByte(Admin ? (byte)1 : (byte)0);
        writer.WriteVarInt(Open);
        writer.WriteVarInt(Previous);
        writer.WriteVarInt(Next);
        writer.WriteVarInt(Id);
        writer.WriteString(Name);
        writer.WriteString(Request);
        writer.WriteString(Reply);
        writer.WriteByte(Unread ? (byte)1 : (byte)0);

        writer.WriteString(Server);
        writer.WriteString(Context);
        writer.WriteString(Assignee);
        writer.WriteByte(Waiting ? (byte)1 : (byte)0);
        writer.WriteVarInt(Messages.Length);
        foreach (var message in Messages)
        {
            writer.WriteByte(message.Admin ? (byte)1 : (byte)0);
            writer.WriteString(message.Text);
            writer.WriteVarInt(message.At.Ticks);
        }

        int count = Math.Min(Items.Count, MaxItems);
        writer.WriteVarInt(count);
        for (int i = 0; i < count; i++)
        {
            var item = Items[i];
            writer.WriteVarInt(item.Id);
            writer.WriteString(item.Name);
            writer.WriteString(item.Preview);
            writer.WriteByte(item.Resolved ? (byte)1 : (byte)0);
        }
    }

    /// <summary>
    /// Decodes a page after its message kind.
    /// </summary>
    internal static TicketPage Read(WireReader reader)
    {
        var result = (TicketResult)reader.ReadByte();
        bool admin = reader.ReadByte() != 0;
        int open = (int)reader.ReadVarInt();
        int previous = (int)reader.ReadVarInt();
        int next = (int)reader.ReadVarInt();
        int id = (int)reader.ReadVarInt();
        string name = reader.ReadString() ?? "";
        string request = reader.ReadString() ?? "";
        string reply = reader.ReadString() ?? "";
        bool unread = reader.ReadByte() != 0;

        string server = reader.ReadString() ?? "";
        string context = reader.ReadString() ?? "";
        string assignee = reader.ReadString() ?? "";
        bool waiting = reader.ReadByte() != 0;
        var messages = ReadMessages(reader);

        long rawCount = reader.ReadVarInt();
        if (rawCount is < 0 or > MaxItems) throw new WireException($"Ticket list count {rawCount} out of range.");

        int count = (int)rawCount;
        var items = count == 0 ? [] : new TicketListEntry[count];
        for (int i = 0; i < count; i++)
        {
            int itemId = (int)reader.ReadVarInt();
            string itemName = reader.ReadString() ?? "";
            string itemPreview = reader.ReadString() ?? "";
            bool itemResolved = reader.ReadByte() != 0;
            items[i] = new(itemId, itemName, itemPreview, itemResolved);
        }

        return new(admin, open, previous, next, id, name, request, reply, unread, result)
        {
            Items = items, Server = server, Context = context, Assignee = assignee, Waiting = waiting, Messages = messages,
        };
    }

    /// <summary>
    /// Validate lengths and times before allocating and displaying the thread.
    /// </summary>
    static TicketMessage[] ReadMessages(WireReader reader)
    {
        long count = reader.ReadVarInt();
        if (count is < 0 or > MaxMessages) throw new WireException("Invalid ticket message count.");

        var messages = new TicketMessage[count];
        for (int i = 0; i < count; i++)
        {
            bool admin = reader.ReadByte() != 0;
            string text = reader.ReadString() ?? "";
            long ticks = reader.ReadVarInt();
            if (text.Length > Limit || ticks < 0 || ticks > DateTime.MaxValue.Ticks) throw new WireException("Invalid ticket message.");

            messages[i] = new(admin, text, new DateTime(ticks, DateTimeKind.Utc));
        }

        return messages;
    }
}
