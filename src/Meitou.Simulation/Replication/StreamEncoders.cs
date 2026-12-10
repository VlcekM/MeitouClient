using Meitou.Simulation.Production;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Makes the <see cref="StreamState"/> of the global part, of a faction and of a seat from the publish's parts, and reads them back into the values a
/// replica holds. What the two overlays carry beyond the generic members: the faction's relation row and the seat's changes to the machines list.
/// </summary>
internal static class StreamEncoders
{
    #region Global

    /// <summary>
    /// The global stream: the public members, the neutral machines list (when <see cref="WorldSnapshot.MachinesVersion"/> moved), and the tables the
    /// other streams name strings and clips by. <paramref name="previous"/> is the stream's state in the send before and <paramref name="counts"/> the
    /// table sizes then.
    /// </summary>
    public static StreamState Global(ReplicationParts parts, WireTables tables, StreamState? previous, (int Strings, int Clips) previousCounts,
        (int Strings, int Clips) counts)
    {
        var snapshot = parts.Snapshot;
        var (bytes, values, gates) = MemberEncoder.Encode(WorldMembers.Public, snapshot, previous, []);
        var machines = Machines(parts, previous);

        void Preamble(WireWriter w, bool keyframe) =>
            tables.WriteDefinitions(w, keyframe, keyframe ? WireTables.SeedStrings : previousCounts.Strings, keyframe ? 0 : previousCounts.Clips,
                counts.Strings, counts.Clips);

        bool grew = previous is not null && (counts.Strings > previousCounts.Strings || counts.Clips > previousCounts.Clips);
        return new StreamState(bytes, values, gates, [], [machines], Preamble, grew, previous);
    }

    /// <summary>
    /// The neutral machines list as elements: the previous send's list while the machines' version did not move.
    /// </summary>
    static ElementList Machines(ReplicationParts parts, StreamState? previous)
    {
        int slot = WorldMembers.Public.ToList().FindIndex(static m => m.Name == nameof(WorldSnapshot.MachinesVersion));
        var before = previous?.Lists[0];

        if (MemberEncoder.TrustReferences && before is not null && Equals(previous!.Values[slot], parts.Snapshot.MachinesVersion)) return before;

        return ElementList.Encode(parts.PublicMachines, WireCodecs.For<MachineSnapshot>(), before);
    }

    /// <summary>
    /// Reads the global stream's members and tables into <paramref name="values"/> (by <see cref="WorldMember.Index"/>) and returns the neutral machines
    /// list with the stream's changes put in <paramref name="held"/> (the list before).
    /// </summary>
    public static IReadOnlyList<MachineSnapshot> ReadGlobal(WireReader r, WireTables tables, object?[] values, IReadOnlyList<MachineSnapshot>? held)
    {
        r.ReadByte();
        tables.ReadDefinitions(r);
        ReadMembers(r, WorldMembers.Public, values, extras: 0, static (_, _) => null);
        return ElementList.Apply(r, WireCodecs.For<MachineSnapshot>(), held);
    }

    #endregion

    #region Faction

    /// <summary>
    /// A faction's stream: its members, its relation row, the characters it singles out and the sneakers it may see.
    /// </summary>
    public static StreamState Faction(FactionPart part, WireTables tables, IReadOnlyList<CharacterSnapshot> revealed, StreamState? previous)
    {
        var (bytes, values, gates) = MemberEncoder.Encode(WorldMembers.Faction, part.Views, previous, [HostileBytes(part)]);

        CharSet[] sets =
        [
            CharSetEncoder.Encode(OverlayUnits.Faction, tables, part.Characters),
            CharSetEncoder.Encode(PublicUnits.Table, tables, revealed),
        ];

        return new StreamState(bytes, values, gates, sets, [], null, false, previous);
    }

    /// <summary>
    /// The relation row <see cref="SnapshotDerive"/> reads: whether every faction is hostile, and for each faction place whether it is.
    /// </summary>
    static byte[] HostileBytes(FactionPart part)
    {
        var w = MemberEncoder.Scratch;
        w.Reset();
        w.WriteBit(part.HostileToAll);
        w.WriteVarUInt((ulong)part.HostileRow.Count);
        foreach (bool hostile in part.HostileRow) w.WriteBit(hostile);

        return w.ToArray();
    }

    /// <summary>
    /// Reads the faction stream's members into <paramref name="values"/> and its relation row.
    /// </summary>
    public static (bool HostileToAll, bool[] Row)? ReadFaction(WireReader r, object?[] values)
    {
        r.ReadByte();
        (bool, bool[])? hostile = null;
        ReadMembers(r, WorldMembers.Faction, values, extras: 1, (reader, _) =>
        {
            bool all = reader.ReadBit();
            int count = reader.ReadCount(1);
            var row = new bool[count];
            for (int i = 0; i < count; i++) row[i] = reader.ReadBit();

            hostile = (all, row);
            return null;
        });

        return hostile;
    }

    #endregion

    #region Seat

    /// <summary>
    /// A seat's stream: its members, its changes to the machines list, the knock-out member and the characters it singles out.
    /// </summary>
    public static StreamState Seat(SeatPart part, ReplicationParts parts, WireTables tables, StreamState? previous)
    {
        var (bytes, values, gates) = MemberEncoder.Encode(WorldMembers.Seat, part.Views, previous, [MachineChanges(part, parts), KoBytes(part)]);

        CharSet[] sets = [CharSetEncoder.Encode(OverlayUnits.Seat, tables, part.Characters)];
        return new StreamState(bytes, values, gates, sets, [], null, false, previous);
    }

    /// <summary>
    /// The seat's machines list against the neutral one: the entries that are not the neutral ones (by place) and the machines past its end.
    /// </summary>
    static byte[] MachineChanges(SeatPart part, ReplicationParts parts)
    {
        var w = MemberEncoder.Scratch;
        w.Reset();
        var codec = WireCodecs.For<MachineSnapshot>();
        var seat = part.Views.Machines;
        var neutral = parts.PublicMachines;
        int shared = Math.Min(seat.Count, neutral.Count);
        var changed = Enumerable.Range(0, shared).Where(i => !ReferenceEquals(seat[i], neutral[i])).ToList();

        w.WriteVarUInt((ulong)changed.Count);

        foreach (int i in changed)
        {
            w.WriteVarUInt((ulong)i);
            codec.Write(w, seat[i]);
        }

        w.WriteVarUInt((ulong)(seat.Count - shared));
        for (int i = shared; i < seat.Count; i++) codec.Write(w, seat[i]);

        return w.ToArray();
    }

    /// <summary>
    /// The selection's knock-out member as bytes.
    /// </summary>
    static byte[] KoBytes(SeatPart part)
    {
        var w = MemberEncoder.Scratch;
        w.Reset();
        w.WriteCharacterId(part.KoAttacker);
        return w.ToArray();
    }

    /// <summary>
    /// Reads the seat stream's members into <paramref name="values"/>; the machines' changes and the knock-out member come back through
    /// <paramref name="machineChanges"/> and the returned id when the stream carried them.
    /// </summary>
    public static CharacterId? ReadSeat(WireReader r, object?[] values, ref MachineChanges? machineChanges)
    {
        r.ReadByte();
        MachineChanges? changes = machineChanges;
        CharacterId? ko = null;

        ReadMembers(r, WorldMembers.Seat, values, extras: 2, (reader, extra) =>
        {
            if (extra == 0) changes = ReadMachineChanges(reader);
            else ko = reader.ReadCharacterId();

            return null;
        });

        machineChanges = changes;
        return ko;
    }

    /// <summary>
    /// Reads <see cref="MachineChanges(SeatPart, ReplicationParts)"/>.
    /// </summary>
    static MachineChanges ReadMachineChanges(WireReader r)
    {
        var codec = WireCodecs.For<MachineSnapshot>();
        int changed = r.ReadCount(8);
        var replaced = new List<(int Index, MachineSnapshot Machine)>(changed);
        for (int i = 0; i < changed; i++) replaced.Add(((int)r.ReadVarUInt(), codec.Read(r)));

        int tail = r.ReadCount(8);
        var extra = new List<MachineSnapshot>(tail);
        for (int i = 0; i < tail; i++) extra.Add(codec.Read(r));

        return new MachineChanges(replaced, extra);
    }

    #endregion

    #region Reading members

    /// <summary>
    /// Reads a member mask and the members it names into <paramref name="values"/> at their <see cref="WorldMember.Index"/>; the bits past the
    /// members belong to <paramref name="readExtra"/>, whose value comes back for the last extra (the global stream's machines).
    /// </summary>
    static void ReadMembers(WireReader r, IReadOnlyList<WorldMember> members, object?[] values, int extras, Func<WireReader, int, object?> readExtra)
    {
        ulong mask = r.ReadVarUInt();

        for (int i = 0; i < members.Count + extras; i++)
        {
            if ((mask & (1UL << i)) == 0) continue;

            r.ClearStrings();

            if (i < members.Count) values[members[i].Index] = ReadMember(r, members[i]);
            else readExtra(r, i - members.Count);

            r.AlignToByte();
        }
    }

    /// <summary>
    /// Reads one member, naming it in the exception of bytes that are not one.
    /// </summary>
    static object? ReadMember(WireReader r, WorldMember member)
    {
        try
        {
            return member.Read(r);
        }
        catch (WireException ex)
        {
            throw new WireException(member.Name + ": " + ex.Message);
        }
    }

    #endregion
}

/// <summary>
/// A seat's machines list against the neutral one: the machines that replace the neutral ones at a place, and the machines after its end.
/// </summary>
/// <param name="Replaced">The places and the machines that stand there.</param>
/// <param name="Extra">The machines past the neutral list (the open container's).</param>
internal sealed record MachineChanges(IReadOnlyList<(int Index, MachineSnapshot Machine)> Replaced, IReadOnlyList<MachineSnapshot> Extra);
