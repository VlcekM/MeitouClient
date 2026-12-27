using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replays;

/// <summary>
/// Packs one <see cref="ReplicationSend"/> and its world events into a single <see cref="ReplicationFrame"/> payload suitable for
/// <see cref="ReplayWriter"/> and <see cref="ReplayBuffer"/>.
/// </summary>
internal static class ReplayFramePacker
{
    /// <summary>
    /// Encodes <paramref name="send"/> (for <paramref name="seatId"/> and <paramref name="factionIndex"/>) together with optional
    /// <paramref name="eventSegment"/> bytes into one wire frame, updating <paramref name="activeZones"/> to track which zone streams are currently live.
    /// </summary>
    public static byte[] Pack(ReplicationSend send, int seatId, int factionIndex, bool isKeyframe, HashSet<int> activeZones,
        ReadOnlyMemory<byte> eventSegment)
    {
        using var writer = new WireWriter(16384);
        var flags = isKeyframe ? FrameFlags.Reset : FrameFlags.None;
        ReplicationFrame.WriteHeader(writer, send.Epoch, send.Tick, (byte)flags);

        WritePacked(writer, SegmentKind.Global, 0, isKeyframe, isKeyframe ? send.GlobalKeyframePacked() : send.GlobalPacked());
        WritePacked(writer, SegmentKind.Faction, factionIndex, isKeyframe,
            isKeyframe ? send.FactionKeyframePacked(factionIndex) : send.FactionPacked(factionIndex));
        WritePacked(writer, SegmentKind.Seat, seatId, isKeyframe,
            isKeyframe ? send.SeatKeyframePacked(seatId) : send.SeatPacked(seatId));

        if (isKeyframe) activeZones.Clear();

        var buildingKeys = CollectBuildingKeys(send.Zones);
        WriteBuildingView(writer, buildingKeys);

        // Emit ZoneLeave for zones that were live on the previous frame and vanished from this send.
        if (!isKeyframe && activeZones.Count > 0)
        {
            List<int>? left = null;
            foreach (int key in activeZones)
            {
                if (!send.Zones.Contains(key)) (left ??= []).Add(key);
            }

            if (left is not null)
            {
                for (int i = 0; i < left.Count; i++)
                {
                    int key = left[i];
                    activeZones.Remove(key);
                    ReplicationFrame.WriteSegment(writer, new FrameSegment(SegmentKind.ZoneLeave, key, false, ReadOnlyMemory<byte>.Empty));
                }
            }
        }

        // Emit keyframes for newly seen zones (or every zone on a keyframe), deltas for continuing zones.
        foreach (int zone in send.Zones)
        {
            bool zoneKey = isKeyframe || activeZones.Add(zone);
            var packed = zoneKey ? send.ZoneKeyframePacked(zone) : send.ZoneDeltaPacked(zone);
            WritePacked(writer, SegmentKind.Zone, zone, zoneKey, packed);
        }

        if (eventSegment.Length > 0)
        {
            var packed = SegmentPacking.Pack(eventSegment.ToArray());
            ReplicationFrame.WriteSegment(writer, new FrameSegment(SegmentKind.Events, 0, false, packed.Bytes), packed.IsPacked);
        }

        return writer.ToArray();
    }

    /// <summary>
    /// Appends a non-empty packed segment to <paramref name="writer"/>.
    /// </summary>
    static void WritePacked(WireWriter writer, SegmentKind kind, int key, bool isKeyframe, PackedSegment packed)
    {
        if (packed.Bytes.Length == 0) return;

        ReplicationFrame.WriteSegment(writer, new FrameSegment(kind, key, isKeyframe, packed.Bytes), packed.IsPacked);
    }

    /// <summary>
    /// Collects building-stream zone keys from <paramref name="zones"/>.
    /// </summary>
    static List<int> CollectBuildingKeys(IReadOnlyCollection<int> zones)
    {
        var keys = new List<int>();
        foreach (int key in zones)
        {
            if (ZoneKeys.IsBuilding(key)) keys.Add(key);
        }

        return keys;
    }

    /// <summary>
    /// Writes a <see cref="SegmentKind.BuildingView"/> segment listing the active building stream keys.
    /// </summary>
    static void WriteBuildingView(WireWriter writer, List<int> keys)
    {
        using var body = new WireWriter(64);
        body.WriteVarUInt((ulong)keys.Count);
        for (int i = 0; i < keys.Count; i++) body.WriteVarUInt((uint)keys[i]);

        ReplicationFrame.WriteSegment(writer, new FrameSegment(SegmentKind.BuildingView, 0, true, body.ToArray()));
    }
}
