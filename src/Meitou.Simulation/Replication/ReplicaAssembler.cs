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
    /// The neutral machines list.
    /// </summary>
    IReadOnlyList<MachineSnapshot> _neutralMachines = [];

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
    public void Apply(ReadOnlySpan<byte> frame)
    {
        if (_frame.Length < frame.Length) _frame = new byte[Math.Max(frame.Length, _frame.Length * 2)];

        frame.CopyTo(_frame);
        _segments.Clear();
        var (epoch, tick, _) = ReplicationFrame.Read(_frame.AsMemory(0, frame.Length), _segments);
        if (epoch != Epoch) Reset(epoch);

        foreach (var kind in ApplyOrder) ApplySegments(kind);

        Tick = tick;
        Current = Compose(tick);
    }

    /// <summary>
    /// The order segments are applied in: the global part first (its tables are what the others name things by).
    /// </summary>
    static readonly SegmentKind[] ApplyOrder = [SegmentKind.Global, SegmentKind.Faction, SegmentKind.Seat, SegmentKind.Zone, SegmentKind.ZoneLeave];

    /// <summary>
    /// A new epoch: nothing of the old one is kept.
    /// </summary>
    void Reset(int epoch)
    {
        Epoch = epoch;
        _tables = new WireTables();
        Array.Clear(_values);
        _characters.Clear();
        _neutralMachines = [];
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
            case SegmentKind.Zone:
                ApplyZone(segment);
                break;
            case SegmentKind.ZoneLeave:
                _characters.Zones.Remove(segment.Key);
                break;
        }
    }

    /// <summary>
    /// Applies the global part.
    /// </summary>
    void ApplyGlobal()
    {
        var machines = StreamEncoders.ReadGlobal(_reader, _tables, _values, _neutralMachines);
        if (ReferenceEquals(machines, _neutralMachines)) return;

        _neutralMachines = machines;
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
        }

        if (StreamEncoders.ReadFaction(_reader, _values) is var (all, row)) _characters.SetHostile(all, row);

        CharSetCodec.Apply(_reader, OverlayUnits.Faction, _tables, _characters.FactionHolders);
        CharSetCodec.Apply(_reader, PublicUnits.Table, _tables, _characters.Revealed);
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

        CharSetCodec.Apply(_reader, OverlayUnits.Seat, _tables, _characters.SeatHolders);
    }

    /// <summary>
    /// Applies a zone's characters: a keyframe starts the zone again.
    /// </summary>
    void ApplyZone(FrameSegment segment)
    {
        if (segment.Keyframe || !_characters.Zones.TryGetValue(segment.Key, out var zone)) _characters.Zones[segment.Key] = zone = [];

        CharSetCodec.Apply(_reader, PublicUnits.Table, _tables, zone);
    }

    #endregion

    #region Composing

    /// <summary>
    /// The machines list: the neutral one with the seat's changes put in.
    /// </summary>
    IReadOnlyList<MachineSnapshot> ComposeMachines()
    {
        if (_machineChanges is not { } changes || changes.Replaced.Count == 0 && changes.Extra.Count == 0) return _neutralMachines;

        var machines = new List<MachineSnapshot>(_neutralMachines);
        foreach (var (index, machine) in changes.Replaced) machines[index] = machine;

        machines.AddRange(changes.Extra);
        return machines;
    }

    /// <summary>
    /// The snapshot of the frame: the held values, the composed characters and the machines (the list of the frame before when neither changed).
    /// </summary>
    WorldSnapshot Compose(long tick)
    {
        if (_machinesChanged || _values[WorldMembers.Machines.Index] is null) _values[WorldMembers.Machines.Index] = ComposeMachines();

        _machinesChanged = false;
        return WorldMembers.Build(_values, tick, _characters.Compose());
    }

    #endregion
}
