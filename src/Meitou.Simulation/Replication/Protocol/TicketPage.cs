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

        return new(admin, open, previous, next, id, reader.ReadString() ?? "", reader.ReadString() ?? "", reader.ReadString() ?? "",
            reader.ReadByte() != 0, result);
    }
}
