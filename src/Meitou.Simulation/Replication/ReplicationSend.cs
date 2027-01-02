using System.Collections.Concurrent;
using Meitou.Data.World;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Everything a server send encodes once, after a publish, for the I/O threads to read at once (docs/replication.md "Zone chunks and overlays"): each
/// loaded zone's public characters, the public views that belong to no zone, and a faction's and a seat's overlays, each as a delta from the previous
/// send's state (the keyframe is written when first asked for). The send owns its bytes and the state the next send diffs against; it keeps nothing of
/// the world, its snapshots or the send before it. Transport is reliable and ordered: a delta applies on top of the stream's last keyframe and every
/// delta since, so a client that newly sees a stream gets its keyframe.
/// </summary>
public sealed class ReplicationSend
{
    #region State

    /// <summary>
    /// The payload of a stream this send does not hold.
    /// </summary>
    static readonly PackedSegment Unpacked = new(default, false);

    /// <summary>
    /// How many publishes apart two sends may be for a character object seen in both to be taken as unchanged: the snapshot buffers of the ring are
    /// filled in turn (at least three of them, docs/simulation.md "Snapshots"), so an object comes back refilled only after that many publishes. A
    /// snapshot object the publish gives again is not refilled (docs/simulation.md "Far cadence").
    /// </summary>
    internal const int TrustedPublishGap = 2;

    /// <summary>
    /// Whether the clock was stopped at capture, for send gap diagnostics.
    /// </summary>
    internal bool Paused { get; private init; }

    /// <summary>
    /// The tick of the publish.
    /// </summary>
    public long Tick { get; }

    /// <summary>
    /// The epoch of the world (a load or a new game starts a new one): a client drops all its state when it changes.
    /// </summary>
    public int Epoch { get; }

    /// <summary>
    /// The strings and clips the streams name things by.
    /// </summary>
    readonly WireTables _tables;

    /// <summary>
    /// The zone streams of this send, by zone key.
    /// </summary>
    readonly Dictionary<int, ZoneStream> _zones;

    /// <summary>
    /// The global stream.
    /// </summary>
    readonly StreamState _global;

    /// <summary>
    /// The spatial members split by zone (the zone streams hold their lists; this is what the next send's split is made against).
    /// </summary>
    readonly SpatialLists _spatial;

    /// <summary>
    /// The count of publishes the world had made at this send's (<see cref="World.PublishSerial"/>).
    /// </summary>
    readonly long _publishSerial;

    /// <summary>
    /// The table sizes after this send (the next send writes the definitions from there).
    /// </summary>
    readonly (int Strings, int Clips) _counts;

    /// <summary>
    /// The faction streams, by faction index.
    /// </summary>
    readonly Dictionary<int, StreamState> _factions;

    /// <summary>
    /// The keys of the zones round each faction's characters, by faction index.
    /// </summary>
    readonly Dictionary<int, IReadOnlyList<int>> _ownZones;

    /// <summary>
    /// The seat streams, by seat id.
    /// </summary>
    readonly Dictionary<int, StreamState> _seats;

    /// <summary>
    /// The world this send is of (a send of another world is not a previous one).
    /// </summary>
    readonly WeakReference<World> _world;

    /// <summary>
    /// The last number given to a send.
    /// </summary>
    static long s_lastSequence;

    /// <summary>
    /// The send's number, unique in the process (a client's baseline is named by it without holding the send).
    /// </summary>
    internal long Sequence { get; } = Interlocked.Increment(ref s_lastSequence);

    /// <summary>
    /// The <see cref="Sequence"/> of the send this one's deltas are made against (0: none, every stream is whole).
    /// </summary>
    readonly long _baseSequence;

    /// <summary>
    /// A send of the pieces <see cref="Encode(ReplicationCapture, ReplicationSend?, bool, Action{int, Action{int}})"/> made, its deltas against the
    /// send numbered <paramref name="baseSequence"/>.
    /// </summary>
    ReplicationSend(long tick, int epoch, long baseSequence, WeakReference<World> world, WireTables tables, Dictionary<int, ZoneStream> zones,
        StreamState global, (int, int) counts, Dictionary<int, StreamState> factions, Dictionary<int, StreamState> seats, SpatialLists spatial,
        long publishSerial, Dictionary<int, IReadOnlyList<int>> ownZones)
    {
        (Tick, Epoch, _baseSequence, _world, _tables) = (tick, epoch, baseSequence, world, tables);
        (_zones, _global, _counts, _factions, _seats) = (zones, global, counts, factions, seats);
        (_spatial, _publishSerial, _ownZones) = (spatial, publishSerial, ownZones);
        var zoneSet = new HashSet<int>(zones.Count);
        foreach (var (key, stream) in zones)
            if (stream.HasContent || stream.Delta.Length > 0) zoneSet.Add(key);
        Zones = zoneSet;
    }

    #endregion

    #region Reading a send

    /// <summary>
    /// Releases retained snapshot object references once a newer send has already encoded against this one. Overlays still shared with
    /// <paramref name="next"/> release their sources when their last use as the current overlay ends.
    /// </summary>
    internal void DetachSources(ReplicationSend next)
    {
        _global.DetachSources();
        _spatial.DetachSources();
        foreach (var zone in _zones.Values) zone.DetachSources();
        DetachOverlays(_factions, next._factions);
        DetachOverlays(_seats, next._seats);
    }

    /// <summary>
    /// A completely unchanged overlay can serve consecutive sends. Its keyframes and deltas never read the detachable sources.
    /// </summary>
    static void DetachOverlays(Dictionary<int, StreamState> current, Dictionary<int, StreamState> next)
    {
        foreach (var (key, state) in current)
        {
            if (!ReferenceEquals(state, next.GetValueOrDefault(key))) state.DetachSources();
        }
    }

    /// <summary>
    /// The keys of streams with characters or spatial members, including separate building streams, and those sending their last removals.
    /// </summary>
    public IReadOnlyCollection<int> Zones { get; }

    /// <summary>
    /// The public characters in all zones.
    /// </summary>
    public int CharacterCount => _zones.Values.Sum(static z => z.Set.Count);

    /// <summary>
    /// The whole public state of a zone (empty bytes for a zone this send does not hold).
    /// </summary>
    public ReadOnlyMemory<byte> ZoneKeyframe(int zone) => _zones.TryGetValue(zone, out var stream) ? stream.Keyframe : default;

    /// <summary>
    /// <see cref="ZoneKeyframe"/> as it goes on the wire (<see cref="SegmentPacking"/>).
    /// </summary>
    public PackedSegment ZoneKeyframePacked(int zone) => _zones.TryGetValue(zone, out var stream) ? stream.PackedKeyframe : Unpacked;

    /// <summary>
    /// <see cref="ZoneDelta"/> as it goes on the wire.
    /// </summary>
    public PackedSegment ZoneDeltaPacked(int zone) => _zones.TryGetValue(zone, out var stream) ? stream.PackedDelta : Unpacked;

    /// <summary>
    /// What changed in a zone since the send before (empty when nothing did, and for a zone this send does not hold).
    /// </summary>
    public ReadOnlyMemory<byte> ZoneDelta(int zone) => _zones.TryGetValue(zone, out var stream) ? stream.Delta : default;

    /// <summary>
    /// What changed in the public views that belong to no zone, and the string and clip tables, since the send before (empty when nothing did).
    /// </summary>
    public ReadOnlyMemory<byte> Global() => _global.Delta;

    /// <summary>
    /// The global part whole, with every table entry.
    /// </summary>
    public ReadOnlyMemory<byte> GlobalKeyframe() => _global.Keyframe;

    /// <summary>
    /// <see cref="Global"/> as it goes on the wire.
    /// </summary>
    public PackedSegment GlobalPacked() => _global.PackedDelta;

    /// <summary>
    /// <see cref="GlobalKeyframe"/> as it goes on the wire.
    /// </summary>
    public PackedSegment GlobalKeyframePacked() => _global.PackedKeyframe;

    /// <summary>
    /// The overlay of a faction: its views, the characters it singles out and the sneakers it may see, as a change since the send before (a keyframe,
    /// flagged in its first byte, when the faction was not in that send). Empty when nothing changed and for a faction this send does not hold.
    /// </summary>
    public ReadOnlyMemory<byte> Faction(int faction) => _factions.TryGetValue(faction, out var state) ? state.Delta : default;

    /// <summary>
    /// The overlay of a faction whole.
    /// </summary>
    public ReadOnlyMemory<byte> FactionKeyframe(int faction) => _factions.TryGetValue(faction, out var state) ? state.Keyframe : default;

    /// <summary>
    /// <see cref="Faction"/> as it goes on the wire.
    /// </summary>
    public PackedSegment FactionPacked(int faction) => _factions.TryGetValue(faction, out var state) ? state.PackedDelta : Unpacked;

    /// <summary>
    /// <see cref="FactionKeyframe"/> as it goes on the wire.
    /// </summary>
    public PackedSegment FactionKeyframePacked(int faction) => _factions.TryGetValue(faction, out var state) ? state.PackedKeyframe : Unpacked;

    /// <summary>
    /// The overlay of a seat (<see cref="Faction"/>'s rules).
    /// </summary>
    public ReadOnlyMemory<byte> Seat(int seat) => _seats.TryGetValue(seat, out var state) ? state.Delta : default;

    /// <summary>
    /// The overlay of a seat whole.
    /// </summary>
    public ReadOnlyMemory<byte> SeatKeyframe(int seat) => _seats.TryGetValue(seat, out var state) ? state.Keyframe : default;

    /// <summary>
    /// <see cref="Seat"/> as it goes on the wire.
    /// </summary>
    public PackedSegment SeatPacked(int seat) => _seats.TryGetValue(seat, out var state) ? state.PackedDelta : Unpacked;

    /// <summary>
    /// <see cref="SeatKeyframe"/> as it goes on the wire.
    /// </summary>
    public PackedSegment SeatKeyframePacked(int seat) => _seats.TryGetValue(seat, out var state) ? state.PackedKeyframe : Unpacked;

    /// <summary>
    /// The keys of the zones round the characters of a faction (the 3 x 3 block of each zone they stand in); none for a faction this send holds no
    /// overlay of. A client's frame holds these zones as well as those round its camera.
    /// </summary>
    public IReadOnlyList<int> OwnZones(int faction) => _ownZones.TryGetValue(faction, out var keys) ? keys : [];

    /// <summary>
    /// The factions this send holds overlays of.
    /// </summary>
    public IReadOnlyCollection<int> Factions => _factions.Keys;

    /// <summary>
    /// The seats this send holds overlays of.
    /// </summary>
    public IReadOnlyCollection<int> SeatIds => _seats.Keys;

    /// <summary>
    /// Whether this send has both private streams for the same membership. A seat can switch between two factions present in both sends.
    /// </summary>
    internal bool Holds(int seat, int faction) =>
        _seats.TryGetValue(seat, out var state) && state.SeatFaction == faction && _factions.ContainsKey(faction);

    #endregion

    #region Deltas from an older send

    /// <summary>
    /// The deltas made for clients whose last send is an older one than this send's base, packed, by that send's number, the stream's kind and key:
    /// clients behind by the same sends share them. Null: the older send does not hold the stream, the client is sent its keyframe. Allocated on first
    /// rebase so steady sends allocate no dictionary.
    /// </summary>
    ConcurrentDictionary<(long From, SegmentKind Kind, int Key), Lazy<PackedSegment?>>? _rebased;

    /// <summary>
    /// Whether this send's own deltas continue <paramref name="held"/>, the last send a client was sent (null: the client holds no baseline, it is sent
    /// keyframes or this send's own deltas as before).
    /// </summary>
    internal bool Continues(ReplicationSend? held) => held is null || held.Sequence == _baseSequence;

    /// <summary>
    /// A zone's change for a client whose last send is <paramref name="held"/>, as it goes on the wire; null when <paramref name="held"/> does not hold
    /// the zone (the client is sent its keyframe).
    /// </summary>
    internal PackedSegment? ZoneDeltaPacked(int zone, ReplicationSend? held) =>
        Continues(held) ? ZoneDeltaPacked(zone) : Rebased(held!, SegmentKind.Zone, zone);

    /// <summary>
    /// The global part's change for a client whose last send is <paramref name="held"/>, as it goes on the wire: the table entries it lacks are those
    /// added since that send.
    /// </summary>
    internal PackedSegment GlobalPacked(ReplicationSend? held) =>
        Continues(held) ? GlobalPacked() : Rebased(held!, SegmentKind.Global, 0)!;

    /// <summary>
    /// A faction overlay's change for a client whose last send is <paramref name="held"/>, as it goes on the wire (<see cref="Faction"/>'s rules).
    /// </summary>
    internal PackedSegment FactionPacked(int faction, ReplicationSend? held) =>
        Continues(held) ? FactionPacked(faction) : Rebased(held!, SegmentKind.Faction, faction)!;

    /// <summary>
    /// A seat overlay's change for a client whose last send is <paramref name="held"/>, as it goes on the wire (<see cref="Seat"/>'s rules).
    /// </summary>
    internal PackedSegment SeatPacked(int seat, ReplicationSend? held) =>
        Continues(held) ? SeatPacked(seat) : Rebased(held!, SegmentKind.Seat, seat)!;

    /// <summary>
    /// Only a cache miss builds a closure over the two sends. Lazy releases the old send after computing the shared segment.
    /// </summary>
    PackedSegment? Rebased(ReplicationSend held, SegmentKind kind, int key)
    {
        var rebased = LazyInitializer.EnsureInitialized(ref _rebased);
        return rebased.GetOrAdd((held.Sequence, kind, key), static (id, pair) =>
        {
            return new Lazy<PackedSegment?>(() => pair.Current.PackFrom(pair.Held, id.Kind, id.Key));
        }, (Current: this, Held: held)).Value;
    }

    /// <summary>
    /// Makes a change from the held baseline on the first request for this stream.
    /// </summary>
    PackedSegment? PackFrom(ReplicationSend held, SegmentKind kind, int key)
    {
        switch (kind)
        {
            case SegmentKind.Zone:
                if (!_zones.TryGetValue(key, out var stream)) return Unpacked;
                if (!held._zones.TryGetValue(key, out var before)) return null;

                return SegmentPacking.PackDelta(stream.DeltaFrom(before));
            case SegmentKind.Global:
                var preamble = StreamEncoders.TablePreamble(_tables, held._counts, _counts);
                bool grew = StreamEncoders.TablesGrew(held._counts, _counts);
                return SegmentPacking.PackDelta(_global.DeltaFrom(held._global, preamble, grew));
            case SegmentKind.Faction:
                return OverlayFrom(key, _factions, held._factions);
            case SegmentKind.Seat:
                return OverlayFrom(key, _seats, held._seats);
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    /// <summary>
    /// An overlay's change from its state in the held send: its keyframe (flagged in its first byte) when that send did not hold it, as
    /// this send's own delta is when the send before did not.
    /// </summary>
    static PackedSegment OverlayFrom(int key, Dictionary<int, StreamState> streams, Dictionary<int, StreamState> heldStreams)
    {
        if (!streams.TryGetValue(key, out var state)) return Unpacked;

        var bytes = heldStreams.TryGetValue(key, out var before) ? state.DeltaFrom(before, null, false) : state.Keyframe;
        return SegmentPacking.PackDelta(bytes);
    }

    #endregion

    #region Encoding

    /// <summary>
    /// Maximum streams encoded per parallel work item so worker scheduling stays coarse without stalling on tail batches.
    /// </summary>
    const int StreamBatch = 16;

    /// <summary>
    /// Encodes the world's last publish (<see cref="World.PublishedParts"/>) as a change from <paramref name="previous"/> (null: nothing before, so
    /// every stream is a keyframe), with overlays for every seat but the host's. Serial, after the publish, on the thread that ticks the world.
    /// </summary>
    public static ReplicationSend Encode(World world, ReplicationSend? previous) => Encode(world, previous, null, false);

    /// <summary>
    /// <see cref="Encode(World, ReplicationSend?)"/> with overlays for <paramref name="seats"/> only (null: every seat but the host's), and a new
    /// epoch when <paramref name="newEpoch"/> (a load the send cannot tell by itself). A different world or a rewind starts a new epoch.
    /// The capture and the encode both run on the calling thread (the world's workers share the encode).
    /// </summary>
    public static ReplicationSend Encode(World world, ReplicationSend? previous, IReadOnlyCollection<int>? seats, bool newEpoch) =>
        Encode(ReplicationCapture.Take(world, seats), previous, newEpoch, world.ParallelFor);

    /// <summary>
    /// Encodes <paramref name="capture"/> as <see cref="Encode(World, ReplicationSend?, IReadOnlyCollection{int}?, bool)"/> does, from nothing but
    /// the capture: may run on any thread beside the world's ticks while <see cref="ReplicationCapture.IsIntact"/> holds. The parts of the work that
    /// are independent run through <paramref name="parallelFor"/> (a count and the body for each index).
    /// </summary>
    internal static ReplicationSend Encode(ReplicationCapture capture, ReplicationSend? previous, bool newEpoch, Action<int, Action<int>> parallelFor)
    {
        var parts = capture.Parts;
        var worldRef = capture.WorldRef;
        bool continues = !newEpoch && Continues(previous, capture, worldRef);
        var before = continues ? previous : null;
        var tables = before?._tables ?? new WireTables();

        var spatial = SpatialLists.Encode(parts, before?._spatial, parallelFor);
        var (zones, factions, seatStates, ownZones) = EncodeStreams(capture, spatial, tables, before, parallelFor);

        // The tables are final once every stream that names an entry is encoded, and the global stream carries their new entries.
        var counts = (tables.StringCount, tables.ClipCount);
        var global = StreamEncoders.Global(parts, tables, before?._global, before?._counts ?? (WireTables.SeedStrings, 0), counts);

        int epoch = previous is null ? 1 : previous.Epoch + (continues ? 0 : 1);
        return new ReplicationSend(parts.Tick, epoch, before?.Sequence ?? 0, worldRef, tables, zones, global, counts, factions, seatStates, spatial,
            parts.PublishSerial, ownZones) { Paused = capture.Paused };
    }

    /// <summary>
    /// A later tick in the same world continues the stream. While paused, only a newer publish at the same tick can do so.
    /// </summary>
    static bool Continues(ReplicationSend? previous, ReplicationCapture capture, WeakReference<World> worldRef)
    {
        if (previous is null || !previous._world.TryGetTarget(out var was)) return false;
        if (!worldRef.TryGetTarget(out var now) || !ReferenceEquals(was, now)) return false;

        return previous.Tick < capture.Tick || (previous.Tick == capture.Tick && previous._publishSerial < capture.PublishSerial);
    }

    /// <summary>
    /// Encodes every zone stream, faction overlay, and seat overlay in a single parallel pass so worker threads stay saturated without a barrier
    /// between zones and overlays.
    /// </summary>
    static (Dictionary<int, ZoneStream>, Dictionary<int, StreamState>, Dictionary<int, StreamState>, Dictionary<int, IReadOnlyList<int>>) EncodeStreams(
        ReplicationCapture capture, SpatialLists spatial, WireTables tables, ReplicationSend? before, Action<int, Action<int>> parallelFor)
    {
        var parts = capture.Parts;
        using var groups = ZoneCharacters.Group(parts, capture.Masks);
        var current = groups.Lists;
        var keys = groups.Keys;
        keys.UnionWith(current.Keys);
        keys.UnionWith(spatial.ByZone.Keys);
        if (before is not null)
        {
            foreach (var (key, stream) in before._zones)
                if (stream.HasContent) keys.Add(key);
        }

        bool consecutive = IsConsecutive(before, parts);
        var zoneKeys = keys.ToArray();
        var zoneStreams = new ZoneStream[zoneKeys.Length];
        var factionKeys = new int[capture.Factions.Length];
        var seatKeys = new int[capture.Seats.Length];
        var factionStates = new StreamState[factionKeys.Length];
        var seatStates = new StreamState[seatKeys.Length];
        var ownZones = new IReadOnlyList<int>[factionKeys.Length];
        var singledOut = new SharedCharSets(OverlayUnits.Faction, tables);
        var sharedMachines = new ConcurrentDictionary<object, byte[]>(ReferenceEqualityComparer.Instance);

        int zoneCount = zoneKeys.Length;
        int factionEnd = zoneCount + factionKeys.Length;
        int total = factionEnd + seatKeys.Length;
        int batch = Math.Clamp(total / 128, 1, StreamBatch);
        int jobs = (total + batch - 1) / batch;

        parallelFor(jobs, EncodeBatch);

        return (ByKey(zoneKeys, zoneStreams), ByKey(factionKeys, factionStates), ByKey(seatKeys, seatStates), ByKey(factionKeys, ownZones));

        void EncodeBatch(int job)
        {
            int first = job * batch;
            int end = Math.Min(total, first + batch);
            for (int i = first; i < end; i++) EncodeOne(i);
        }

        void EncodeOne(int i)
        {
            if (i < zoneCount)
            {
                int key = zoneKeys[i];
                var previous = before is not null && before._zones.TryGetValue(key, out var held) ? held : null;
                IReadOnlyList<CharacterSnapshot> characters = current.TryGetValue(key, out var list) ? list : Array.Empty<CharacterSnapshot>();
                zoneStreams[i] = ZoneStream.Encode(characters, spatial.ByZone.GetValueOrDefault(key), previous, tables, consecutive);
            }
            else if (i < factionEnd)
            {
                int index = i - zoneCount;
                var (faction, part) = capture.Factions[index];
                factionKeys[index] = faction;
                var held = before?._factions.GetValueOrDefault(faction);
                ownZones[index] = capture.ZonesAround(part);
                factionStates[index] = StreamEncoders.Faction(capture, faction, part, tables, held, singledOut, sharedMachines, consecutive);
            }
            else
            {
                int index = i - factionEnd;
                var (seat, part) = capture.Seats[index];
                seatKeys[index] = seat;
                seatStates[index] = StreamEncoders.Seat(part, capture, tables, before?._seats.GetValueOrDefault(seat), consecutive);
            }
        }
    }

    /// <summary>
    /// Pairs parallel results with the keys in their original order.
    /// </summary>
    static Dictionary<int, T> ByKey<T>(int[] keys, T[] values)
    {
        var result = new Dictionary<int, T>(keys.Length);
        for (int i = 0; i < keys.Length; i++) result[keys[i]] = values[i];

        return result;
    }

    /// <summary>
    /// Whether the publish of <paramref name="parts"/> is close enough after <paramref name="before"/>'s for the objects they share to be unchanged.
    /// </summary>
    static bool IsConsecutive(ReplicationSend? before, ReplicationParts parts) =>
        before is not null && MemberEncoder.TrustReferences && before._publishSerial < parts.PublishSerial
            && parts.PublishSerial - before._publishSerial <= TrustedPublishGap;

    #endregion
}
