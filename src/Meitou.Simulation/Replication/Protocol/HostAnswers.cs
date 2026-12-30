namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// One player of the server as the host's and the admins' list shows it (<see cref="QueryKind.HostPlayers"/>).
/// </summary>
/// <param name="Seat">The remote seat number, or zero for a guest awaiting faction recovery.</param>
/// <param name="PlayerId">The player's identity (docs/replication.md "Identity"): what a kick, a ban or the allowlist names. Only the host and the admins
/// see it.</param>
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

    /// <summary>
    /// Whether the player is muted in the chat.
    /// </summary>
    public bool Muted { get; init; }

    /// <summary>
    /// Whether the player has admin access (connected as an admin, or remembered as one on a dedicated server).
    /// </summary>
    public bool IsAdmin { get; init; }
}

/// <summary>
/// A ban in force as the host's and the admins' list shows it (<see cref="QueryKind.HostBans"/>).
/// </summary>
/// <param name="PlayerId">The banned identity.</param>
/// <param name="Name">The name the player was known by when banned (empty when not known).</param>
/// <param name="Reason">Why (empty when no reason was given).</param>
/// <param name="ByName">The name of who banned them.</param>
/// <param name="AtUtcTicks">When (UTC ticks).</param>
/// <param name="UntilUtcTicks">When it ends (UTC ticks); 0 for a ban for good.</param>
public sealed record HostBan(string PlayerId, string Name, string Reason, string ByName, long AtUtcTicks, long UntilUtcTicks)
{
    /// <summary>
    /// The banned IP address, or null for an identity-only ban (server-side; not sent over the game protocol).
    /// </summary>
    public string? Ip { get; init; }

    /// <summary>
    /// Whether the ban list's search <paramref name="search"/> finds this ban: empty finds every ban, else a part of the name, the identity, the IP,
    /// the reason or who banned, in any case.
    /// </summary>
    public bool Matches(string search)
    {
        string text = search.Trim();
        if (text.Length == 0) return true;

        return new[] { Name, PlayerId, Ip ?? "", Reason, ByName }.Any(field => field.Contains(text, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// A warning as the host's and the admins' list shows it (<see cref="QueryKind.HostWarnings"/>), and as the warned player is shown it
/// (<see cref="ServerMessage.Warning"/>, without the identity and the name).
/// </summary>
/// <param name="Id">The warning's number in the server's moderation file.</param>
/// <param name="PlayerId">The warned identity.</param>
/// <param name="Name">The name the player was known by when warned (empty when not known).</param>
/// <param name="Reason">Why.</param>
/// <param name="ByName">The name of who warned them.</param>
/// <param name="AtUtcTicks">When (UTC ticks).</param>
/// <param name="SeenUtcTicks">When the player confirmed it (UTC ticks); 0 while they have not.</param>
public sealed record HostWarning(long Id, string PlayerId, string Name, string Reason, string ByName, long AtUtcTicks, long SeenUtcTicks);

/// <summary>
/// One save the server can load (<see cref="QueryKind.HostSaves"/>).
/// </summary>
/// <param name="Name">The save's name as a request names it.</param>
/// <param name="SavedUtcTicks">When it was written (UTC ticks).</param>
public sealed record HostSave(string Name, long SavedUtcTicks);

/// <summary>
/// One other clan on the host's and the admins' world map (<see cref="QueryKind.HostMap"/>).
/// </summary>
/// <param name="FactionIndex">The faction, a position in the world's faction list.</param>
/// <param name="Players">The names of the seats that play it, comma separated.</param>
/// <param name="Faction">The faction's name.</param>
/// <param name="Characters">Where its living characters stand (world X and Z).</param>
public sealed record HostMapClan(int FactionIndex, string Players, string Faction, IReadOnlyList<System.Numerics.Vector2> Characters);

/// <summary>
/// How the answers of the host-only queries are written and read (docs/replication.md "Host and join").
/// </summary>
public static class HostAnswers
{
    /// <summary>
    /// The most entries a list holds.
    /// </summary>
    const int MaxEntries = 8192;

    /// <summary>
    /// The flag bits of a player entry.
    /// </summary>
    const byte HostFlag = 1, ConnectedFlag = 2, MutedFlag = 4, AdminFlag = 8;

    /// <summary>
    /// Writes the players list, connected players first so any truncation drops offline seats before online ones.
    /// </summary>
    public static void WritePlayers(WireWriter writer, IReadOnlyList<HostPlayer> players)
    {
        int count = Math.Min(players.Count, MaxEntries);
        writer.WriteVarUInt((ulong)count);
        int written = WritePlayerGroup(writer, players, connected: true, count);
        WritePlayerGroup(writer, players, connected: false, count - written);
    }

    /// <summary>
    /// Writes up to <paramref name="limit"/> players matching <paramref name="connected"/>, returning how many were written.
    /// </summary>
    static int WritePlayerGroup(WireWriter writer, IReadOnlyList<HostPlayer> players, bool connected, int limit)
    {
        int written = 0;
        for (int i = 0; i < players.Count && written < limit; i++)
        {
            var player = players[i];
            if (player.Connected != connected) continue;

            writer.WriteVarUInt((ulong)player.Seat);
            writer.WriteString(player.PlayerId);
            writer.WriteString(player.Name);
            writer.WriteString(player.Faction);
            writer.WriteVarUInt((ulong)(player.PingMs + 1));
            writer.WriteByte((byte)((player.IsHost ? HostFlag : 0) | (player.Connected ? ConnectedFlag : 0) | (player.Muted ? MutedFlag : 0)
                | (player.IsAdmin ? AdminFlag : 0)));
            written++;
        }

        return written;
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
            var player = new HostPlayer(seat, id, faction, ping, (flags & HostFlag) != 0, (flags & ConnectedFlag) != 0)
            {
                Name = name,
                Muted = (flags & MutedFlag) != 0,
                IsAdmin = (flags & AdminFlag) != 0,
            };
            players.Add(player);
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

    /// <summary>
    /// Writes the bans list.
    /// </summary>
    public static void WriteBans(WireWriter writer, IReadOnlyList<HostBan> bans)
    {
        int count = Math.Min(bans.Count, MaxEntries);
        writer.WriteVarUInt((ulong)count);
        for (int i = 0; i < count; i++)
        {
            var ban = bans[i];
            writer.WriteString(ban.PlayerId);
            writer.WriteString(ban.Name);
            writer.WriteString(ban.Reason);
            writer.WriteString(ban.ByName);
            writer.WriteVarUInt((ulong)ban.AtUtcTicks);
            writer.WriteVarUInt((ulong)ban.UntilUtcTicks);
        }
    }

    /// <summary>
    /// Reads the bans list.
    /// </summary>
    public static List<HostBan> ReadBans(WireReader reader)
    {
        int count = reader.ReadCount(32);
        var bans = new List<HostBan>(count);
        for (int i = 0; i < count; i++)
        {
            string id = reader.ReadString() ?? "";
            string name = reader.ReadString() ?? "";
            string reason = reader.ReadString() ?? "";
            string by = reader.ReadString() ?? "";
            bans.Add(new HostBan(id, name, reason, by, (long)reader.ReadVarUInt(), (long)reader.ReadVarUInt()));
        }

        return bans;
    }

    /// <summary>
    /// Writes the warnings list.
    /// </summary>
    public static void WriteWarnings(WireWriter writer, IReadOnlyList<HostWarning> warnings)
    {
        int count = Math.Min(warnings.Count, MaxEntries);
        writer.WriteVarUInt((ulong)count);
        for (int i = 0; i < count; i++)
        {
            var warning = warnings[i];
            writer.WriteVarUInt((ulong)warning.Id);
            writer.WriteString(warning.PlayerId);
            writer.WriteString(warning.Name);
            writer.WriteString(warning.Reason);
            writer.WriteString(warning.ByName);
            writer.WriteVarUInt((ulong)warning.AtUtcTicks);
            writer.WriteVarUInt((ulong)warning.SeenUtcTicks);
        }
    }

    /// <summary>
    /// Reads the warnings list.
    /// </summary>
    public static List<HostWarning> ReadWarnings(WireReader reader)
    {
        int count = reader.ReadCount(32);
        var warnings = new List<HostWarning>(count);
        for (int i = 0; i < count; i++)
        {
            long id = (long)reader.ReadVarUInt();
            string playerId = reader.ReadString() ?? "";
            string name = reader.ReadString() ?? "";
            string reason = reader.ReadString() ?? "";
            string by = reader.ReadString() ?? "";
            warnings.Add(new HostWarning(id, playerId, name, reason, by, (long)reader.ReadVarUInt(), (long)reader.ReadVarUInt()));
        }

        return warnings;
    }

    /// <summary>
    /// Writes the host's and the admins' map of the other clans.
    /// </summary>
    public static void WriteMap(WireWriter writer, IReadOnlyList<HostMapClan> clans)
    {
        int count = Math.Min(clans.Count, MaxEntries);
        writer.WriteVarUInt((ulong)count);
        for (int i = 0; i < count; i++)
        {
            var clan = clans[i];
            writer.WriteVarUInt((ulong)clan.FactionIndex);
            writer.WriteString(clan.Players);
            writer.WriteString(clan.Faction);
            writer.WriteVarUInt((ulong)clan.Characters.Count);
            foreach (var at in clan.Characters) writer.WriteVector2(at);
        }
    }

    /// <summary>
    /// Reads the host's and the admins' map of the other clans.
    /// </summary>
    public static List<HostMapClan> ReadMap(WireReader reader)
    {
        int count = reader.ReadCount(32);
        var clans = new List<HostMapClan>(count);
        for (int i = 0; i < count; i++)
        {
            int faction = (int)reader.ReadVarUInt();
            string players = reader.ReadString() ?? "";
            string factionName = reader.ReadString() ?? "";
            int characters = reader.ReadCount(64);
            var positions = new System.Numerics.Vector2[characters];
            for (int k = 0; k < characters; k++) positions[k] = reader.ReadVector2();

            clans.Add(new HostMapClan(faction, players, factionName, positions));
        }

        return clans;
    }
}
