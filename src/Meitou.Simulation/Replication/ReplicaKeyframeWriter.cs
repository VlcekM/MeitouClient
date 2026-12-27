using System.Diagnostics;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Writes a self-contained keyframe <see cref="ReplicationFrame"/> from a <see cref="ReplicaAssembler"/>'s current state while keeping its
/// <see cref="WireTables"/> string and clip IDs unchanged, so subsequent server delta frames apply cleanly on top of the keyframe during replay
/// playback and seeking.
/// </summary>
internal static class ReplicaKeyframeWriter
{
    #region Frame assembly

    /// <summary>
    /// Serializes the assembler state into a Zstd-packed keyframe <see cref="ReplicationFrame"/> carrying <paramref name="events"/>.
    /// </summary>
    public static byte[] Write(int epoch, long tick, WireTables tables, object?[] values, ReplicaCharacters characters,
        Dictionary<int, ZoneItems> zoneItems, IReadOnlySet<int>? buildingView, IReadOnlyList<object> machineSites,
        IReadOnlyList<object> factionMachines, MachineChanges? machineChanges, IReadOnlyList<ReadOnlyMemory<byte>> events)
    {
        // Work on an isolated copy with reverse lookup maps populated so the live ReplicaAssembler._tables is never mutated.
        // Every string and clip in the assembled state came from the server's live table; counts must match so subsequent raw server deltas pass
        // WireTables.CheckStart without shifting IDs.
        int baseStrings = tables.StringCount;
        int baseClips = tables.ClipCount;
        var encodedTables = tables.CloneForEncoding();

        var faction = WriteFaction(encodedTables, values, characters, factionMachines);
        var seat = WriteSeat(encodedTables, values, characters, machineChanges);
        var building = buildingView is not null ? WriteBuildingView(buildingView) : null;

        var zoneKeys = new HashSet<int>(characters.Zones.Keys);
        zoneKeys.UnionWith(zoneItems.Keys);
        var zones = new List<(int Key, byte[] Bytes)>(zoneKeys.Count);
        foreach (int key in zoneKeys)
        {
            characters.Zones.TryGetValue(key, out var zoneChars);
            zoneItems.TryGetValue(key, out var items);
            zones.Add((key, WriteZone(encodedTables, zoneChars, items)));
        }

        Debug.Assert(encodedTables.StringCount == baseStrings && encodedTables.ClipCount == baseClips,
            $"ReplicaKeyframeWriter interned unexpected table entries ({encodedTables.StringCount - baseStrings} strings, "
            + $"{encodedTables.ClipCount - baseClips} clips), which would desync subsequent server deltas.");

        var global = WriteGlobal(encodedTables, values, machineSites);

        using var frame = new WireWriter(16384);
        ReplicationFrame.WriteHeader(frame, epoch, tick, (byte)FrameFlags.Reset);

        WritePacked(frame, SegmentKind.Global, 0, keyframe: true, global);
        WritePacked(frame, SegmentKind.Faction, 0, keyframe: true, faction);
        WritePacked(frame, SegmentKind.Seat, 0, keyframe: true, seat);

        if (building is not null)
            WritePacked(frame, SegmentKind.BuildingView, 0, keyframe: true, building);

        foreach (var (key, bytes) in zones)
            WritePacked(frame, SegmentKind.Zone, key, keyframe: true, bytes);

        for (int i = 0; i < events.Count; i++)
        {
            if (events[i].Length == 0) continue;

            var packed = SegmentPacking.Pack(events[i].ToArray());
            ReplicationFrame.WriteSegment(frame, new FrameSegment(SegmentKind.Events, 0, false, packed.Bytes), packed.IsPacked);
        }

        return frame.ToArray();
    }

    /// <summary>
    /// Packs <paramref name="payload"/> with <see cref="SegmentPacking"/> and appends it to <paramref name="frame"/>.
    /// </summary>
    static void WritePacked(WireWriter frame, SegmentKind kind, int key, bool keyframe, byte[] payload)
    {
        var packed = SegmentPacking.Pack(payload);
        ReplicationFrame.WriteSegment(frame, new FrameSegment(kind, key, keyframe, packed.Bytes), packed.IsPacked);
    }

    #endregion

    #region Segments

    /// <summary>
    /// Encodes the global keyframe segment: table definitions from seed, all global world members, and the machine site order list.
    /// </summary>
    static byte[] WriteGlobal(WireTables tables, object?[] values, IReadOnlyList<object> machineSites)
    {
        using var w = new WireWriter(4096);
        w.WriteByte(1);
        tables.WriteDefinitions(w, keyframe: true, WireTables.SeedStrings, 0, tables.StringCount, tables.ClipCount);
        WriteMembers(w, SpatialMembers.Global, values, extras: 0, null);

        var siteShape = ElementShape.Of(typeof(IReadOnlyList<string>))!;
        var list = ElementList.Encode(siteShape, machineSites, null, null);
        w.WriteBytes(list.WriteKeyframe());
        return w.ToArray();
    }

    /// <summary>
    /// Encodes the faction keyframe segment: faction world members, hostile row, faction/revealed/detail character sets, and faction machines.
    /// </summary>
    static byte[] WriteFaction(WireTables tables, object?[] values, ReplicaCharacters characters, IReadOnlyList<object> factionMachines)
    {
        using var w = new WireWriter(4096);
        w.WriteByte(1);
        WriteMembers(w, WorldMembers.Faction, values, extras: 1, (writer, _) =>
        {
            writer.WriteBit(characters.HostileToAll);
            writer.WriteVarUInt((ulong)characters.HostileRow.Length);
            foreach (bool hostile in characters.HostileRow) writer.WriteBit(hostile);
        });

        WriteCharSet(w, OverlayUnits.Faction, tables, characters.FactionHolders);
        WriteCharSet(w, PublicUnits.Table, tables, characters.Revealed);
        WriteCharSet(w, OverlayUnits.Details, tables, characters.DetailHolders);

        var machines = ElementList.Encode(StreamEncoders.MachineShape, factionMachines, null, null);
        w.WriteBytes(machines.WriteKeyframe());
        return w.ToArray();
    }

    /// <summary>
    /// Encodes the seat keyframe segment: seat world members, machine changes, knock-out attacker, and seat character holders.
    /// </summary>
    static byte[] WriteSeat(WireTables tables, object?[] values, ReplicaCharacters characters, MachineChanges? machineChanges)
    {
        using var w = new WireWriter(4096);
        w.WriteByte(1);
        WriteMembers(w, WorldMembers.Seat, values, extras: 2, (writer, extra) =>
        {
            if (extra == 0) WriteMachineChanges(writer, machineChanges);
            else writer.WriteCharacterId(characters.KnockOut);
        });

        WriteCharSet(w, OverlayUnits.Seat, tables, characters.SeatHolders);
        return w.ToArray();
    }

    /// <summary>
    /// Encodes the building view coverage set.
    /// </summary>
    static byte[] WriteBuildingView(IReadOnlySet<int> buildingView)
    {
        using var w = new WireWriter(128);
        w.WriteVarUInt((ulong)buildingView.Count);
        foreach (int key in buildingView) w.WriteVarUInt((uint)key);

        return w.ToArray();
    }

    /// <summary>
    /// Encodes one zone's keyframe: its characters and every populated spatial member list.
    /// </summary>
    static byte[] WriteZone(WireTables tables, Dictionary<CharacterId, CharacterSnapshot>? chars, ZoneItems? items)
    {
        using var w = new WireWriter(4096);
        WriteCharSet(w, PublicUnits.Table, tables, chars);

        ulong mask = 0;
        byte[]?[]? lists = null;
        if (items is not null)
        {
            lists = new byte[]?[SpatialMembers.All.Count];
            for (int k = 0; k < SpatialMembers.All.Count; k++)
            {
                if (items.Held[k] is not { Count: > 0 } held) continue;

                var shape = SpatialMembers.All[k].Member.Shape!;
                lists[k] = ElementList.Encode(shape, held, null, null).WriteKeyframe();
                mask |= 1UL << k;
            }
        }

        w.WriteVarUInt(mask);
        if (lists is not null)
        {
            for (int k = 0; k < lists.Length; k++)
            {
                if ((mask & (1UL << k)) != 0) w.WriteBytes(lists[k]!);
            }
        }

        return w.ToArray();
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Writes a full member bitmask and every member value (plus <paramref name="extras"/>) matching <see cref="StreamEncoders"/>.
    /// </summary>
    static void WriteMembers(WireWriter w, IReadOnlyList<WorldMember> members, object?[] values, int extras, Action<WireWriter, int>? writeExtra)
    {
        int total = members.Count + extras;
        ulong mask = total >= 64 ? ulong.MaxValue : (1UL << total) - 1;
        w.WriteVarUInt(mask);

        using var scratch = new WireWriter(1024);
        for (int i = 0; i < total; i++)
        {
            if (i < members.Count)
            {
                var member = members[i];
                var value = values[member.Index] ?? member.Default;
                if (member.Shape is { } shape)
                {
                    w.WriteBytes(ElementList.Encode(shape, value, null).WriteKeyframe());
                }
                else
                {
                    scratch.Reset();
                    member.Write(scratch, value);
                    w.WriteBytes(scratch.Written);
                }
            }
            else
            {
                scratch.Reset();
                writeExtra!(scratch, i - members.Count);
                w.WriteBytes(scratch.Written);
            }
        }
    }

    /// <summary>
    /// Writes a character dictionary sorted by slot and generation as a full <see cref="CharSet"/> keyframe.
    /// </summary>
    static void WriteCharSet(WireWriter w, UnitTable table, WireTables tables, Dictionary<CharacterId, CharacterSnapshot>? holders)
    {
        if (holders is null || holders.Count == 0)
        {
            w.WriteByte(0);
            w.WriteByte(0);
            return;
        }

        var list = new List<CharacterSnapshot>(holders.Values);
        list.Sort(static (a, b) => a.Id.Slot != b.Id.Slot ? a.Id.Slot.CompareTo(b.Id.Slot) : a.Id.Generation.CompareTo(b.Id.Generation));
        var set = CharSetEncoder.Encode(table, tables, list, previous: null, consecutive: false);
        CharSetCodec.WriteKeyframeInto(set, w);
    }

    /// <summary>
    /// Writes seat <see cref="MachineChanges"/> matching <c>StreamEncoders.ReadMachineChanges</c>.
    /// </summary>
    static void WriteMachineChanges(WireWriter w, MachineChanges? changes)
    {
        if (changes is null)
        {
            w.WriteByte(0);
            w.WriteByte(0);
            return;
        }

        var codec = WireCodecs.For<MachineSnapshot>();
        w.WriteVarUInt((ulong)changes.Replaced.Count);
        for (int i = 0; i < changes.Replaced.Count; i++) codec.Write(w, changes.Replaced[i]);

        w.WriteVarUInt((ulong)changes.Extra.Count);
        for (int i = 0; i < changes.Extra.Count; i++) codec.Write(w, changes.Extra[i]);
    }

    #endregion
}
