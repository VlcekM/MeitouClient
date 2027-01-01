using System.Collections.Concurrent;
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
    /// The global stream: the public members that are not spatial, the machines' sites in the order of the neutral list, and the tables the other
    /// streams name strings and clips by. <paramref name="previous"/> is the stream's state in the send before and <paramref name="counts"/> the table
    /// sizes then.
    /// </summary>
    public static StreamState Global(ReplicationParts parts, WireTables tables, StreamState? previous, (int Strings, int Clips) previousCounts,
        (int Strings, int Clips) counts)
    {
        var members = MemberEncoder.Encode(SpatialMembers.Global, parts.Snapshot, previous, []);
        var order = ElementList.Encode(SiteShape, parts.MachineSites, previous?.Lists[0]);
        var clock = ClockDelta.Capture(parts.Snapshot.Clock, previous);

        bool grew = previous is not null && TablesGrew(previousCounts, counts);
        return new StreamState(members, [], [order], TablePreamble(tables, previousCounts, counts), grew, previous, clock);
    }

    /// <summary>
    /// The global stream's preamble: the table entries a reader that holds the tables up to <paramref name="from"/> lacks of those up to
    /// <paramref name="to"/> (every entry in a keyframe).
    /// </summary>
    public static Action<WireWriter, bool> TablePreamble(WireTables tables, (int Strings, int Clips) from, (int Strings, int Clips) to) =>
        (w, keyframe) => tables.WriteDefinitions(w, keyframe, keyframe ? WireTables.SeedStrings : from.Strings, keyframe ? 0 : from.Clips, to.Strings,
            to.Clips);

    /// <summary>
    /// Whether the tables have entries at <paramref name="to"/> that they had not at <paramref name="from"/>.
    /// </summary>
    public static bool TablesGrew((int Strings, int Clips) from, (int Strings, int Clips) to) => to.Strings > from.Strings || to.Clips > from.Clips;

    /// <summary>
    /// How the machines' sites are taken apart into elements.
    /// </summary>
    static readonly ElementShape SiteShape = ElementShape.Of(typeof(IReadOnlyList<string>))!;

    /// <summary>
    /// How a list of machines is taken apart into elements.
    /// </summary>
    public static readonly ElementShape MachineShape = ElementShape.Of(typeof(IReadOnlyList<MachineSnapshot>))!;

    /// <summary>
    /// Reads the global stream's members and tables into <paramref name="values"/> (by <see cref="WorldMember.Index"/>) and returns the machines' sites
    /// in order (strings) with the stream's changes put in <paramref name="held"/> (the list before).
    /// </summary>
    public static IReadOnlyList<object> ReadGlobal(WireReader r, WireTables tables, object?[] values, IReadOnlyList<object>? held)
    {
        byte flags = r.ReadByte();
        bool compactClock = (flags & ClockDelta.Flag) != 0;
        if (compactClock && (flags & 1) != 0) throw new WireException("Clock delta in a keyframe");

        tables.ReadDefinitions(r);
        ReadMembers(r, SpatialMembers.Global, values, extras: 0, static (_, _) => null, compactClock);

        return ElementList.Apply(r, SiteShape, held);
    }

    #endregion

    #region Faction

    /// <summary>
    /// A faction's stream: its members, its relation row, the characters it singles out, the sneakers it may see and the details of the characters its
    /// seats select or inspect (<see cref="ReplicationCapture.DetailsOf"/>). <paramref name="singledOut"/> holds the sets of the characters singled
    /// out that this send's faction streams share.
    /// </summary>
    public static StreamState Faction(ReplicationCapture capture, int faction, FactionPart part, WireTables tables, StreamState? previous,
        SharedCharSets singledOut, ConcurrentDictionary<object, byte[]>? sharedMachines = null)
    {
        var characters = capture.Masks.VisibleTo(faction, part.Characters);
        var details = capture.Masks.VisibleTo(faction, capture.DetailsOf(faction));
        var revealed = capture.Masks.RevealedTo(faction);

        int hostileIndex = WorldMembers.Faction.Count;
        var all = Boxed(part.HostileToAll, previous?.GateValues, hostileIndex);
        var hostile = new EncodedMember(HostileBytes(part, previous, hostileIndex), part.HostileRow, all);
        var members = MemberEncoder.Encode(WorldMembers.Faction, part.Views, previous, [hostile]);

        CharSet[] sets =
        [
            singledOut.Of(characters, previous?.Sets[0]),
            CharSetEncoder.Encode(PublicUnits.Table, tables, revealed, previous?.Sets[1]),
            CharSetEncoder.Encode(OverlayUnits.Details, tables, details, previous?.Sets[2], reuseUnits: true),
        ];

        var machines = ElementList.Encode(MachineShape, part.Machines, previous?.Lists[0], sharedMachines);
        ElementList[] lists = previous is not null && ReferenceEquals(previous.Lists[0], machines) ? previous.Lists : [machines];

        return new StreamState(members, sets, lists, null, false, previous);
    }

    /// <summary>
    /// Reuses a scalar extra's box when the previous send held the same value.
    /// </summary>
    static object Boxed<T>(T value, object?[]? previous, int index) where T : struct, IEquatable<T>
    {
        if (previous is not null && index < previous.Length && previous[index] is T held && value.Equals(held))
            return previous[index]!;

        return value;
    }

    /// <summary>
    /// Reads the machines of a faction stream (after its character sets) and returns them with the stream's changes put in <paramref name="held"/>.
    /// </summary>
    public static IReadOnlyList<object> ReadFactionMachines(WireReader r, IReadOnlyList<object>? held) => ElementList.Apply(r, MachineShape, held);

    /// <summary>
    /// The relation row <see cref="SnapshotDerive"/> reads: whether every faction is hostile, and for each faction place whether it is.
    /// </summary>
    static byte[] HostileBytes(FactionPart part, StreamState? previous, int index)
    {
        if (previous is not null && MemberEncoder.TrustReferences && index < previous.Values.Length
            && ReferenceEquals(part.HostileRow, previous.Values[index])
            && index < previous.GateValues.Length && previous.GateValues[index] is bool prevAll && prevAll == part.HostileToAll)
        {
            return previous.Members[index];
        }

        var w = MemberEncoder.Scratch;
        w.Reset();
        w.WriteBit(part.HostileToAll);
        w.WriteVarUInt((ulong)part.HostileRow.Count);
        foreach (bool hostile in part.HostileRow) w.WriteBit(hostile);

        return MemberEncoder.SameAs(w.Written, previous, index);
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
    /// Encoded <see cref="MachineChanges"/> when no machine differs from the neutral list.
    /// </summary>
    static readonly byte[] EmptyMachineChanges = [0, 0];

    /// <summary>
    /// Scratch indices of replaced machines for <see cref="MachineChanges"/>, one per thread.
    /// </summary>
    [ThreadStatic]
    static List<int>? s_changedMachines;

    /// <summary>
    /// A seat's stream: its members, its changes to the machines list, the knock-out member and the characters it singles out.
    /// </summary>
    public static StreamState Seat(SeatPart part, ReplicationCapture capture, WireTables tables, StreamState? previous)
    {
        var parts = capture.Parts;
        var characters = capture.Masks.VisibleTo(part.FactionIndex, part.Characters);
        int extras = WorldMembers.Seat.Count;
        var machines = new EncodedMember(MachineChanges(part, parts, previous, extras));
        var attacker = new EncodedMember(KoBytes(part, previous, extras + 1), Boxed(part.KoAttacker, previous?.Values, extras + 1));
        var members = MemberEncoder.Encode(WorldMembers.Seat, part.Views, previous, [machines, attacker]);

        CharSet[] sets = [CharSetEncoder.Encode(OverlayUnits.Seat, tables, characters, previous?.Sets[0], reuseUnits: true)];
        return new StreamState(members, sets, [], null, false, previous) { SeatFaction = part.FactionIndex };
    }

    /// <summary>
    /// The seat's machines list against the neutral one: the entries that are not the neutral ones (by place) and the machines past its end, each
    /// written whole (a replica puts them in place by their sites).
    /// </summary>
    static byte[] MachineChanges(SeatPart part, ReplicationParts parts, StreamState? previous, int index)
    {
        var seat = part.Views.Machines;
        var neutral = parts.PublicMachines;
        if (ReferenceEquals(seat, neutral)) return EmptyMachineChanges;

        if (seat is Production.ShownMachineList overlay && ReferenceEquals(overlay.Neutral, neutral))
        {
            if (overlay.Replaced.Length == 0 && overlay.Extra is null) return EmptyMachineChanges;

            var ow = MemberEncoder.Scratch;
            ow.Reset();
            var ocodec = WireCodecs.For<MachineSnapshot>();

            ow.WriteVarUInt((ulong)overlay.Replaced.Length);
            for (int k = 0; k < overlay.Replaced.Length; k++) ocodec.Write(ow, overlay.Replaced[k].View);

            ow.WriteVarUInt(overlay.Extra is null ? 0UL : 1UL);
            if (overlay.Extra is not null) ocodec.Write(ow, overlay.Extra);

            return MemberEncoder.SameAs(ow.Written, previous, index);
        }

        int shared = Math.Min(seat.Count, neutral.Count);
        var changed = s_changedMachines ??= [];
        changed.Clear();
        for (int i = 0; i < shared; i++)
        {
            if (!ReferenceEquals(seat[i], neutral[i])) changed.Add(i);
        }

        if (changed.Count == 0 && seat.Count == shared) return EmptyMachineChanges;

        var w = MemberEncoder.Scratch;
        w.Reset();
        var codec = WireCodecs.For<MachineSnapshot>();

        w.WriteVarUInt((ulong)changed.Count);
        for (int k = 0; k < changed.Count; k++) codec.Write(w, seat[changed[k]]);

        w.WriteVarUInt((ulong)(seat.Count - shared));
        for (int i = shared; i < seat.Count; i++) codec.Write(w, seat[i]);

        return MemberEncoder.SameAs(w.Written, previous, index);
    }

    /// <summary>
    /// The selection's knock-out member as bytes.
    /// </summary>
    static byte[] KoBytes(SeatPart part, StreamState? previous, int index)
    {
        if (previous is not null && MemberEncoder.TrustReferences && index < previous.Values.Length
            && previous.Values[index] is CharacterId prev && prev == part.KoAttacker)
            return previous.Members[index];

        var w = MemberEncoder.Scratch;
        w.Reset();
        w.WriteCharacterId(part.KoAttacker);
        return MemberEncoder.SameAs(w.Written, previous, index);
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
        var replaced = new List<MachineSnapshot>(changed);
        for (int i = 0; i < changed; i++) replaced.Add(codec.Read(r));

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
    static void ReadMembers(WireReader r, IReadOnlyList<WorldMember> members, object?[] values, int extras, Func<WireReader, int, object?> readExtra,
        bool compactClock = false)
    {
        ulong mask = r.ReadVarUInt();
        if (compactClock && (mask & (1UL << ClockDelta.Ordinal)) == 0) throw new WireException("Clock delta without a clock member");

        for (int i = 0; i < members.Count + extras; i++)
        {
            if ((mask & (1UL << i)) == 0) continue;

            r.ClearStrings();

            if (i < members.Count) ReadMember(r, members[i], values, compactClock && i == ClockDelta.Ordinal);
            else readExtra(r, i - members.Count);

            r.AlignToByte();
        }
    }

    /// <summary>
    /// Reads one member into <paramref name="values"/>, naming it in the exception of bytes that are not one. A collection member's elements are
    /// applied to the elements of the collection held.
    /// </summary>
    static void ReadMember(WireReader r, WorldMember member, object?[] values, bool compactClock)
    {
        try
        {
            var held = values[member.Index];

            values[member.Index] = compactClock ? ClockDelta.Read(r, held)
                : member.Shape is { } shape ? ReadCollection(r, shape, held)
                : member.Read(r);
        }
        catch (WireException ex)
        {
            throw new WireException(member.Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// Applies a collection member's elements to <paramref name="held"/> (null: none held) and gives the collection back: the held one when nothing
    /// changed.
    /// </summary>
    static object ReadCollection(WireReader r, ElementShape shape, object? held)
    {
        var items = held is null ? null : shape.Split(held);
        var applied = ElementList.Apply(r, shape, items);

        return ReferenceEquals(applied, items) ? held! : shape.Assemble([.. applied]);
    }

    #endregion
}

/// <summary>
/// A seat's machines list against the neutral one: the machines that replace the neutral ones of the same site (their storage shown), and the machines
/// after its end.
/// </summary>
/// <param name="Replaced">The machines that replace the neutral ones of their sites.</param>
/// <param name="Extra">The machines past the neutral list (the open container's).</param>
internal sealed record MachineChanges(IReadOnlyList<MachineSnapshot> Replaced, IReadOnlyList<MachineSnapshot> Extra);
