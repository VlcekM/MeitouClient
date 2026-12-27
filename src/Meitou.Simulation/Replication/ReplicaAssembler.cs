using Meitou.Simulation.Production;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Rebuilds a seat's <see cref="WorldSnapshot"/> from the frames a server sends it (docs/replication.md "Zone chunks and overlays"): the public
/// characters of the zones it holds, its faction's and its seat's overlays, the global views, and the derived members (<see cref="SnapshotDerive"/>),
/// the same as <see cref="ReplicationParts.ComposeFor"/> does on the server. Every applied frame makes a new <see cref="WorldSnapshot"/>; a character
/// object is never changed after it is in one, and one that did not change is the same object (the host interpolates between the last two). One
/// consumer thread. A frame that is not valid throws <see cref="WireException"/> and leaves the assembler half-updated: the caller drops the
/// connection and starts again with keyframes.
/// </summary>
public sealed class ReplicaAssembler
{
    #region State

    /// <summary>
    /// The seat the assembler rebuilds the snapshot of.
    /// </summary>
    public int Seat { get; }

    /// <summary>
    /// The snapshot the last applied frame made (null before the first).
    /// </summary>
    public WorldSnapshot? Current { get; private set; }

    /// <summary>
    /// The tick of the last applied frame.
    /// </summary>
    public long Tick { get; private set; }

    /// <summary>
    /// The epoch of the last applied frame (0 before the first).
    /// </summary>
    public int Epoch { get; private set; }

    /// <summary>
    /// The strings and clips the streams name things by.
    /// </summary>
    WireTables _tables = new();

    /// <summary>
    /// What each member of <see cref="WorldMembers.All"/> holds (null: not received).
    /// </summary>
    readonly object?[] _values = new object?[WorldMembers.All.Count];

    /// <summary>
    /// The characters.
    /// </summary>
    readonly ReplicaCharacters _characters = new();

    /// <summary>
    /// The characters' looks, kept across keyframes and epochs while they stay the same.
    /// </summary>
    readonly ReplicaLooks _looks = new();

    /// <summary>
    /// The spatial members' elements of each zone held, by zone key.
    /// </summary>
    readonly Dictionary<int, ZoneItems> _zoneItems = [];

    /// <summary>
    /// The immutable set of building streams the server offers this seat, including those with no sites.
    /// </summary>
    IReadOnlySet<int>? _buildingView;

    /// <summary>
    /// One bit per spatial member that must be put together again, by <see cref="SpatialMember.Ordinal"/>.
    /// </summary>
    ulong _spatialChanges = ulong.MaxValue;

    /// <summary>
    /// The sites of the machines in the server's order (strings).
    /// </summary>
    IReadOnlyList<object> _machineSites = [];

    /// <summary>
    /// The machines of the faction's overlay (neutral views).
    /// </summary>
    IReadOnlyList<object> _factionMachines = [];

    /// <summary>
    /// The seat's changes to the machines list.
    /// </summary>
    MachineChanges? _machineChanges;

    /// <summary>
    /// Whether the machines list must be put together again.
    /// </summary>
    bool _machinesChanged = true;

    /// <summary>
    /// The reader the frames are read with.
    /// </summary>
    readonly WireReader _reader = new(new WireStringPool());

    /// <summary>
    /// A copy of the frame being applied.
    /// </summary>
    byte[] _frame = [];

    /// <summary>
    /// The segments of the frame being applied.
    /// </summary>
    readonly List<FrameSegment> _segments = [];

    /// <summary>
    /// A replica of <paramref name="seat"/>; <paramref name="records"/> finds the game data's records an appearance names (the replica's own game data).
    /// </summary>
    public ReplicaAssembler(int seat, IWireRecords? records)
    {
        Seat = seat;
        _reader.Records = records;
    }

    #endregion

    #region Applying a frame

    /// <summary>
    /// Applies a frame: its header, then the global segments, the overlays, the zones (keyframes replace a stream, deltas change it) and the zone leaves,
    /// then composes the snapshot.
    /// </summary>
    public void Apply(ReadOnlySpan<byte> frame) => Apply(frame, compose: true, includeEvents: true);

    /// <summary>
    /// Applies a frame with optional snapshot composition and event unpacking (used by <see cref="Replays.ReplayDecoder"/> to skip intermediate
    /// snapshot composition during random-access seeks).
    /// </summary>
    internal void Apply(ReadOnlySpan<byte> frame, bool compose, bool includeEvents)
    {
        if (_frame.Length < frame.Length) _frame = new byte[Math.Max(frame.Length, _frame.Length * 2)];

        frame.CopyTo(_frame);
        _segments.Clear();
        var (epoch, tick, _) = ReplicationFrame.Read(_frame.AsMemory(0, frame.Length), _segments, includeEvents);
        if (epoch != Epoch) Reset(epoch);

        foreach (var kind in ApplyOrder) ApplySegments(kind);

        Tick = tick;
        if (!compose) return;

        _looks.Keep(_characters);
        Current = Compose(tick);
    }

    /// <summary>
    /// Copies the applied frame's event payloads in wire order so they survive reuse of the frame buffer.
    /// </summary>
    internal IReadOnlyList<ReadOnlyMemory<byte>> CopyEventSegments()
    {
        List<ReadOnlyMemory<byte>>? events = null;
        foreach (var segment in _segments)
        {
            if (segment.Kind != SegmentKind.Events) continue;

            events ??= [];
            events.Add(segment.Payload.ToArray());
        }

        return events is null ? [] : events;
    }

    /// <summary>
    /// The order segments are applied in: the global part first (its tables are what the others name things by).
    /// </summary>
    static readonly SegmentKind[] ApplyOrder =
        [SegmentKind.Global, SegmentKind.Faction, SegmentKind.Seat, SegmentKind.BuildingView, SegmentKind.Zone, SegmentKind.ZoneLeave];

    /// <summary>
    /// Resets the assembled world state before applying a random-access replay keyframe, keeping <see cref="_looks"/> so unchanged appearances are
    /// reused across seeks.
    /// </summary>
    public void ResetForSeek()
    {
        Reset(0);
        Tick = 0;
        Current = null;
    }

    /// <summary>
    /// Serializes the assembler's current state (preserving <see cref="_tables"/> indices so later server deltas still apply) as a self-contained
    /// keyframe <see cref="ReplicationFrame"/> carrying <paramref name="events"/>.
    /// </summary>
    internal byte[] EncodeKeyframe(IReadOnlyList<ReadOnlyMemory<byte>> events) =>
        ReplicaKeyframeWriter.Write(Epoch, Tick, _tables, _values, _characters, _zoneItems, _buildingView, _machineSites, _factionMachines,
            _machineChanges, events);

    /// <summary>
    /// A new epoch: nothing of the old one is kept.
    /// </summary>
    void Reset(int epoch)
    {
        Epoch = epoch;
        _tables = new WireTables();
        Array.Clear(_values);
        _characters.Clear();
        _zoneItems.Clear();
        _buildingView = null;
        _spatialChanges = ulong.MaxValue;
        _machineSites = [];
        _factionMachines = [];
        _machineChanges = null;
        _machinesChanged = true;
    }

    /// <summary>
    /// Applies the segments of one kind in the order they came.
    /// </summary>
    void ApplySegments(SegmentKind kind)
    {
        foreach (var segment in _segments)
        {
            if (segment.Kind != kind) continue;

            _reader.Reset(segment.Payload);
            Apply(segment);
        }
    }

    /// <summary>
    /// Applies one segment, whose bytes the reader holds.
    /// </summary>
    void Apply(FrameSegment segment)
    {
        switch (segment.Kind)
        {
            case SegmentKind.Global:
                ApplyGlobal();
                break;
            case SegmentKind.Faction:
                ApplyFaction(segment.Keyframe);
                break;
            case SegmentKind.Seat:
                ApplySeat(segment.Keyframe);
                break;
            case SegmentKind.BuildingView:
                ReadBuildingView();
                break;
            case SegmentKind.Zone:
                ApplyZone(segment);
                break;
            case SegmentKind.ZoneLeave:
                _characters.Zones.Remove(segment.Key);
                DropZoneItems(segment.Key);
                break;
        }
    }

    /// <summary>
    /// Reads the coverage independently of occupied chunks, so the first placement and last removal in a zone remain observable.
    /// </summary>
    void ReadBuildingView()
    {
        int count = _reader.ReadCount(8);
        var keys = new HashSet<int>();
        for (int i = 0; i < count; i++) keys.Add((int)_reader.ReadVarUInt());

        _buildingView = keys;
    }

    /// <summary>
    /// Applies the global part.
    /// </summary>
    void ApplyGlobal()
    {
        var sites = StreamEncoders.ReadGlobal(_reader, _tables, _values, _machineSites);
        if (ReferenceEquals(sites, _machineSites)) return;

        _machineSites = sites;
        _machinesChanged = true;
    }

    /// <summary>
    /// Applies the faction overlay.
    /// </summary>
    void ApplyFaction(bool keyframe)
    {
        if (keyframe)
        {
            _characters.FactionHolders.Clear();
            _characters.Revealed.Clear();
            _characters.DetailHolders.Clear();
        }

        if (StreamEncoders.ReadFaction(_reader, _values) is var (all, row)) _characters.SetHostile(all, row);

        CharSetCodec.Apply(_reader, OverlayUnits.Faction, _tables, _characters.FactionHolders, _characters);
        CharSetCodec.Apply(_reader, PublicUnits.Table, _tables, _characters.Revealed, _characters);
        CharSetCodec.Apply(_reader, OverlayUnits.Details, _tables, _characters.DetailHolders, _characters);

        var machines = StreamEncoders.ReadFactionMachines(_reader, _factionMachines);
        _machinesChanged |= !ReferenceEquals(machines, _factionMachines);
        _factionMachines = machines;
    }

    /// <summary>
    /// Applies the seat overlay.
    /// </summary>
    void ApplySeat(bool keyframe)
    {
        if (keyframe) _characters.SeatHolders.Clear();

        var before = _machineChanges;
        var knockOut = StreamEncoders.ReadSeat(_reader, _values, ref _machineChanges);
        if (knockOut is { } ko) _characters.SetKnockOut(ko);
        if (!ReferenceEquals(before, _machineChanges)) _machinesChanged = true;

        CharSetCodec.Apply(_reader, OverlayUnits.Seat, _tables, _characters.SeatHolders, _characters);
    }

    /// <summary>
    /// Applies a zone's characters and lists. A keyframe starts the zone again, including lists omitted because they are now empty.
    /// </summary>
    void ApplyZone(FrameSegment segment)
    {
        if (segment.Keyframe || !_characters.Zones.TryGetValue(segment.Key, out var zone)) _characters.Zones[segment.Key] = zone = [];

        CharSetCodec.Apply(_reader, PublicUnits.Table, _tables, zone, _characters);

        if (segment.Keyframe) DropZoneItems(segment.Key);
        if (!_zoneItems.TryGetValue(segment.Key, out var items)) _zoneItems[segment.Key] = items = new ZoneItems();

        _spatialChanges |= items.Read(_reader);
    }

    /// <summary>
    /// Removes a zone's contribution to each spatial member it held.
    /// </summary>
    void DropZoneItems(int key)
    {
        if (_zoneItems.Remove(key, out var items)) _spatialChanges |= items.PopulatedMask;
    }

    #endregion

    #region Composing

    /// <summary>
    /// The machines list: the machines of the zones held and of the faction's buildings in the order of the server's list, the seat's shown ones in
    /// place of theirs, then the ones past the server's list (the open container's).
    /// </summary>
    IReadOnlyList<MachineSnapshot> ComposeMachines()
    {
        var held = new Dictionary<string, MachineSnapshot>();
        int ordinal = SpatialMembers.Named(nameof(WorldSnapshot.Machines)).Ordinal;

        foreach (var items in _zoneItems.Values)
        {
            foreach (var machine in items.Held[ordinal] ?? []) held[((MachineSnapshot)machine).Site] = (MachineSnapshot)machine;
        }

        foreach (var machine in _factionMachines) held[((MachineSnapshot)machine).Site] = (MachineSnapshot)machine;
        foreach (var machine in _machineChanges?.Replaced ?? []) held[machine.Site] = machine;

        var machines = new List<MachineSnapshot>(held.Count);
        foreach (string site in _machineSites)
        {
            if (held.Remove(site, out var machine)) machines.Add(machine);
        }

        machines.AddRange(held.Values);
        machines.AddRange(_machineChanges?.Extra ?? []);
        return machines;
    }

    /// <summary>
    /// The snapshot of the frame: the held values, the composed characters and the machines (the list of the frame before when neither changed).
    /// </summary>
    WorldSnapshot Compose(long tick)
    {
        if (_spatialChanges != 0) ComposeSpatial();
        if (_machinesChanged || _values[WorldMembers.Machines.Index] is null) _values[WorldMembers.Machines.Index] = ComposeMachines();

        _machinesChanged = false;

        var snapshot = WorldMembers.Build(_values, tick, _characters.Compose());
        snapshot.BuildingView = _buildingView;
        snapshot.ReplicaBuildingsRevision = BuildingRevision(snapshot);

        return snapshot;
    }

    /// <summary>
    /// Invalidate local caches for changed coverage or visible structural changes. Progress updates alone need no overlay rebuild.
    /// </summary>
    long BuildingRevision(WorldSnapshot snapshot)
    {
        if (Current is not { } before) return 0;

        long revision = before.ReplicaBuildingsRevision;
        if (!ReferenceEquals(snapshot.BuildingView, before.BuildingView)) return revision + 1;
        if (ReferenceEquals(snapshot.Buildings, before.Buildings)) return revision;

        if (snapshot.BuildingsRevision != before.BuildingsRevision || snapshot.Buildings.Count != before.Buildings.Count) return revision + 1;

        // A moving carrier can take sites across the view boundary without a construction change.
        for (int i = 0; i < snapshot.Buildings.Count; i++)
        {
            if (snapshot.Buildings[i].Id != before.Buildings[i].Id) return revision + 1;
        }

        return revision;
    }

    /// <summary>
    /// Rebuilds changed spatial members in zone key order. Machines follow the server's list and are composed separately.
    /// </summary>
    void ComposeSpatial()
    {
        int[]? zones = null;

        foreach (var spatial in SpatialMembers.All)
        {
            if ((_spatialChanges & (1UL << spatial.Ordinal)) == 0) continue;

            if (spatial.Member == WorldMembers.Machines)
            {
                _machinesChanged = true;
                continue;
            }

            zones ??= _zoneItems.Keys
                .Order()
                .ToArray();

            var elements = new List<object>();
            foreach (int zone in zones) elements.AddRange(_zoneItems[zone].Held[spatial.Ordinal] ?? []);

            _values[spatial.Member.Index] = spatial.Member.Shape!.Assemble([.. elements]);
        }

        _spatialChanges = 0;
    }

    #endregion
}
