namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// How the answers of the hub's queries are written and read (docs/replication.md "Replica session").
/// </summary>
public static class QueryAnswers
{
    /// <summary>
    /// The most lines a list of an answer holds.
    /// </summary>
    const int MaxLines = 512;

    /// <summary>
    /// Writes the Faction tab's two lists and no Thieves Guild membership.
    /// </summary>
    public static void WriteFactionInfo(WireWriter writer, IReadOnlyList<FactionInfoLine> contracts, IReadOnlyList<FactionInfoLine> events) =>
        WriteFactionInfo(writer, contracts, events, thievesGuildMember: false);

    /// <summary>
    /// Writes the Faction tab's two lists, then whether the player is in the Thieves Guild (<see cref="Population.PopulationData.ThievesGuildMember(int)"/>).
    /// </summary>
    public static void WriteFactionInfo(WireWriter writer, IReadOnlyList<FactionInfoLine> contracts, IReadOnlyList<FactionInfoLine> events,
        bool thievesGuildMember)
    {
        WriteLines(writer, contracts);
        WriteLines(writer, events);
        writer.WriteByte(thievesGuildMember ? (byte)1 : (byte)0);
    }

    /// <summary>
    /// Reads the Faction tab's two lists.
    /// </summary>
    public static (IReadOnlyList<FactionInfoLine> Contracts, IReadOnlyList<FactionInfoLine> Events) ReadFactionInfo(WireReader reader) =>
        (ReadLines(reader), ReadLines(reader));

    /// <summary>
    /// Reads the Thieves Guild membership that follows the lists <see cref="ReadFactionInfo"/> read.
    /// </summary>
    public static bool ReadThievesGuildMember(WireReader reader) => reader.ReadByte() != 0;

    /// <summary>
    /// Writes a list of lines (at most <see cref="MaxLines"/>).
    /// </summary>
    static void WriteLines(WireWriter writer, IReadOnlyList<FactionInfoLine> lines)
    {
        int count = Math.Min(lines.Count, MaxLines);
        writer.WriteVarUInt((ulong)count);
        for (int i = 0; i < count; i++)
        {
            writer.WriteByte((byte)lines[i].Kind);
            writer.WriteString(lines[i].Label);
            writer.WriteString(lines[i].Value);
            writer.WriteDouble(lines[i].Hours);
        }
    }

    /// <summary>
    /// Reads a list of lines.
    /// </summary>
    static List<FactionInfoLine> ReadLines(WireReader reader)
    {
        int count = reader.ReadCount(24);
        var lines = new List<FactionInfoLine>(count);
        for (int i = 0; i < count; i++)
        {
            var kind = (FactionInfoKind)reader.ReadByte();
            lines.Add(new FactionInfoLine(kind, reader.ReadString() ?? "", reader.ReadString() ?? "", reader.ReadDouble()));
        }

        return lines;
    }
}
