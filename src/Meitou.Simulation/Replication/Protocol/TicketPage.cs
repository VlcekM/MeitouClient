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
/// A single ticket visible to this connection. The arrows refer only to other visible tickets. Zero means no ticket in that direction.
/// </summary>
public sealed record TicketPage(bool Admin, int Open, int Previous, int Next, int Id, string Name, string Request, string Reply, bool Unread,
    TicketResult Result)
{
    /// <summary>
    /// Maximum length of a request or reply.
    /// </summary>
    public const int Limit = 300;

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

        return new(admin, open, previous, next, id, name, request, reply, unread, result) { Items = items };
    }
}
