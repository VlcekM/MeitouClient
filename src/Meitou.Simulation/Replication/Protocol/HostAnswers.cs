namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// One player of the server as the host's list shows it (<see cref="QueryKind.HostPlayers"/>).
/// </summary>
/// <param name="Seat">The seat number (1 or more).</param>
/// <param name="PlayerId">The player's identity (docs/replication.md "Identity"): what a kick or the allowlist names.</param>
/// <param name="Faction">The name of the faction the seat plays (empty when it has none yet).</param>
/// <param name="PingMs">The round trip to the player in milliseconds; -1 when it is not measured (not connected, or a client that does not answer pings).</param>
/// <param name="IsHost">Whether the connection holding the seat is the host's.</param>
/// <param name="Connected">Whether a connection holds the seat now (a seat of a player who left stays, away).</param>
public sealed record HostPlayer(int Seat, string PlayerId, string Faction, int PingMs, bool IsHost, bool Connected)
{
    /// <summary>
    /// The name the player joined with last (empty when none).
    /// </summary>
    public string Name { get; init; } = "";
}

/// <summary>
/// One save the server can load (<see cref="QueryKind.HostSaves"/>).
/// </summary>
/// <param name="Name">The save's name as a request names it.</param>
/// <param name="SavedUtcTicks">When it was written (UTC ticks).</param>
public sealed record HostSave(string Name, long SavedUtcTicks);

/// <summary>
/// How the answers of the host-only queries are written and read (docs/replication.md "Host and join").
/// </summary>
public static class HostAnswers
{
    /// <summary>
    /// The most entries a list holds.
    /// </summary>
    const int MaxEntries = 512;

    /// <summary>
    /// The flag bits of a player entry.
    /// </summary>
    const byte HostFlag = 1, ConnectedFlag = 2;

    /// <summary>
    /// Writes the players list.
    /// </summary>
    public static void WritePlayers(WireWriter writer, IReadOnlyList<HostPlayer> players)
    {
        int count = Math.Min(players.Count, MaxEntries);
        writer.WriteVarUInt((ulong)count);
        for (int i = 0; i < count; i++)
        {
            var player = players[i];
            writer.WriteVarUInt((ulong)player.Seat);
            writer.WriteString(player.PlayerId);
            writer.WriteString(player.Name);
            writer.WriteString(player.Faction);
            writer.WriteVarUInt((ulong)(player.PingMs + 1));
            writer.WriteByte((byte)((player.IsHost ? HostFlag : 0) | (player.Connected ? ConnectedFlag : 0)));
        }
    }

    /// <summary>
    /// Reads the players list.
    /// </summary>
    public static List<HostPlayer> ReadPlayers(WireReader reader)
    {
        int count = reader.ReadCount(32);
        var players = new List<HostPlayer>(count);
        for (int i = 0; i < count; i++)
        {
            int seat = (int)reader.ReadVarUInt();
            string id = reader.ReadString() ?? "";
            string name = reader.ReadString() ?? "";
            string faction = reader.ReadString() ?? "";
            int ping = (int)reader.ReadVarUInt() - 1;
            byte flags = reader.ReadByte();
            players.Add(new HostPlayer(seat, id, faction, ping, (flags & HostFlag) != 0, (flags & ConnectedFlag) != 0) { Name = name });
        }

        return players;
    }

    /// <summary>
    /// Writes the saves list.
    /// </summary>
    public static void WriteSaves(WireWriter writer, IReadOnlyList<HostSave> saves)
    {
        int count = Math.Min(saves.Count, MaxEntries);
        writer.WriteVarUInt((ulong)count);
        for (int i = 0; i < count; i++)
        {
            writer.WriteString(saves[i].Name);
            writer.WriteVarUInt((ulong)saves[i].SavedUtcTicks);
        }
    }

    /// <summary>
    /// Reads the saves list.
    /// </summary>
    public static List<HostSave> ReadSaves(WireReader reader)
    {
        int count = reader.ReadCount(16);
        var saves = new List<HostSave>(count);
        for (int i = 0; i < count; i++) saves.Add(new HostSave(reader.ReadString() ?? "", (long)reader.ReadVarUInt()));

        return saves;
    }
}
