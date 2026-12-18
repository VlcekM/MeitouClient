using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Replication;

/// <summary>
/// A client as a replication hub would drive it, minimally (the hub's own framing is not part of these tests): for each send it builds a frame of the
/// global part, its faction's and seat's overlays and the zones of its view (a keyframe for a stream it has no baseline of, else the delta), with a
/// leave for a zone that left the view, and feeds it to its <see cref="ReplicaAssembler"/>.
/// </summary>
sealed class FakeClient(PlayerSeat seat)
{
    /// <summary>
    /// The seat the client plays.
    /// </summary>
    public PlayerSeat Seat { get; } = seat;

    /// <summary>
    /// The replica.
    /// </summary>
    public ReplicaAssembler Replica { get; } = new(seat.Id, null);

    /// <summary>
    /// The zones the client holds (it has a baseline of).
    /// </summary>
    readonly HashSet<int> _held = [];

    /// <summary>
    /// Whether the global, faction and seat streams have a baseline.
    /// </summary>
    bool _baseline;

    /// <summary>
    /// The epoch of the last send.
    /// </summary>
    int _epoch;

    /// <summary>
    /// How many bytes the frames took.
    /// </summary>
    public long Bytes { get; private set; }

    /// <summary>
    /// The zone the client's view is centred on: where its squad leader stands.
    /// </summary>
    public int CentreOf(SimWorld world)
    {
        var squad = world.Squads.Find(Seat.Squad)!;
        var at = world.Characters.Previous[squad.Leader.Slot].Position;
        return ZoneKeys.KeyAt(at.X, at.Z);
    }

    /// <summary>
    /// The zone keys of the 3 x 3 view round the squad leader.
    /// </summary>
    public HashSet<int> ViewOf(SimWorld world) => [.. ZoneKeys.Around(CentreOf(world))];

    /// <summary>
    /// Builds the frame of <paramref name="send"/> for the view and applies it.
    /// </summary>
    public void Receive(ReplicationSend send, HashSet<int> view)
    {
        var frame = Frame(send, view);
        Bytes += frame.Length;
        Replica.Apply(frame);
    }

    /// <summary>
    /// The frame.
    /// </summary>
    byte[] Frame(ReplicationSend send, HashSet<int> view)
    {
        if (send.Epoch != _epoch)
        {
            (_epoch, _baseline) = (send.Epoch, false);
            _held.Clear();
        }

        using var w = new WireWriter(4096);
        ReplicationFrame.WriteHeader(w, send.Epoch, send.Tick);
        Add(w, SegmentKind.Global, 0, send.GlobalKeyframe, send.Global);
        Add(w, SegmentKind.Faction, Seat.Faction.Index, () => send.FactionKeyframe(Seat.Faction.Index), () => send.Faction(Seat.Faction.Index));
        Add(w, SegmentKind.Seat, Seat.Id, () => send.SeatKeyframe(Seat.Id), () => send.Seat(Seat.Id));
        _baseline = true;

        foreach (int zone in _held.Where(z => !view.Contains(z)).ToList())
        {
            ReplicationFrame.WriteSegment(w, new FrameSegment(SegmentKind.ZoneLeave, zone, false, default));
            _held.Remove(zone);
        }

        foreach (int zone in send.Zones.Where(view.Contains))
            Add(w, SegmentKind.Zone, zone, () => send.ZoneKeyframe(zone), () => send.ZoneDelta(zone), _held.Add(zone));

        return w.ToArray();
    }

    /// <summary>
    /// Adds a segment: the keyframe when the stream has no baseline, else the delta (nothing when it is empty).
    /// </summary>
    void Add(WireWriter w, SegmentKind kind, int key, Func<ReadOnlyMemory<byte>> keyframe, Func<ReadOnlyMemory<byte>> delta, bool? isNew = null)
    {
        bool whole = isNew ?? !_baseline;
        var payload = whole ? keyframe() : delta();
        if (!payload.IsEmpty) ReplicationFrame.WriteSegment(w, new FrameSegment(kind, key, whole, payload));
    }
}

/// <summary>
/// Compares what a replica rebuilt with what the server holds, member by member, over every member that is sent (not the host's), with the tolerance
/// of the quantised ones (docs/replication.md "Wire format").
/// </summary>
static class SnapshotCompare
{
    /// <summary>
    /// Metres of a position's error: the quantisation step 0.0176 over two, plus the float's rounding, with room.
    /// </summary>
    const float PositionTolerance = 0.02f;

    /// <summary>
    /// Radians of a yaw's error: half a step of 12 bits (0.00077) with room.
    /// </summary>
    const float YawTolerance = 0.001f;

    /// <summary>
    /// Seconds an animation's time is off by: half a step of 16 bits over 256 s (0.002) with room.
    /// </summary>
    const float TimeTolerance = 0.003f;

    /// <summary>
    /// A layer's weight is off by: half a step of 10 bits over 2 (0.001) with room.
    /// </summary>
    const float WeightTolerance = 0.002f;

    /// <summary>
    /// The name of the first member of the characters that differs (null: none does).
    /// </summary>
    public static string? FirstDifference(CharacterSnapshot server, CharacterSnapshot replica)
    {
        foreach (var p in SentMembers(typeof(CharacterSnapshot)))
        {
            if (!MemberEquals(p.Name, p.GetValue(server), p.GetValue(replica))) return p.Name;
        }

        return null;
    }

    /// <summary>
    /// The names of the world members that differ, but the characters and the ones the test leaves out.
    /// </summary>
    public static List<string> WorldDifferences(WorldSnapshot server, WorldSnapshot replica, params string[] except)
    {
        return [.. SentMembers(typeof(WorldSnapshot))
            .Where(p => p.Name is not (nameof(WorldSnapshot.Characters) or nameof(WorldSnapshot.Tick)) && !except.Contains(p.Name))
            .Where(p => Dump(p.GetValue(server)) != Dump(p.GetValue(replica)))
            .Select(static p => p.Name)];
    }

    /// <summary>
    /// The members of <paramref name="type"/> a replica rebuilds: every classified one but the host's.
    /// </summary>
    public static IEnumerable<PropertyInfo> SentMembers(Type type) =>
        type.GetProperties().Where(static p => p.GetCustomAttribute<SnapshotBucketAttribute>() is { Bucket: not SnapshotBucket.Host });

    /// <summary>
    /// Whether two values of a member are equal, within the quantisation of the members that have it.
    /// </summary>
    static bool MemberEquals(string name, object? a, object? b) => name switch
    {
        nameof(CharacterSnapshot.Position) => Near((Vector3)a!, (Vector3)b!),
        nameof(CharacterSnapshot.Yaw) => AngleNear((float)a!, (float)b!),
        nameof(CharacterSnapshot.DrawYaw) => DrawYawNear((float)a!, (float)b!),
        nameof(CharacterSnapshot.Animations) => LayersNear((IReadOnlyList<AnimationLayer>)a!, (IReadOnlyList<AnimationLayer>)b!),
        _ => Dump(a) == Dump(b),
    };

    /// <summary>
    /// Whether positions are within <see cref="PositionTolerance"/> on every axis.
    /// </summary>
    static bool Near(Vector3 a, Vector3 b) =>
        MathF.Abs(a.X - b.X) <= PositionTolerance && MathF.Abs(a.Y - b.Y) <= PositionTolerance && MathF.Abs(a.Z - b.Z) <= PositionTolerance;

    /// <summary>
    /// Whether two angles are the same turn within <see cref="YawTolerance"/> (the wire reads back in [-pi, pi)).
    /// </summary>
    static bool AngleNear(float a, float b)
    {
        float turn = MathF.Abs(a - b) % (2 * MathF.PI);
        return MathF.Min(turn, 2 * MathF.PI - turn) <= YawTolerance;
    }

    /// <summary>
    /// Whether two draw yaws are both none or near.
    /// </summary>
    static bool DrawYawNear(float a, float b) => float.IsNaN(a) ? float.IsNaN(b) : !float.IsNaN(b) && AngleNear(a, b);

    /// <summary>
    /// Whether two animation lists play the same clips at near times and weights.
    /// </summary>
    static bool LayersNear(IReadOnlyList<AnimationLayer> a, IReadOnlyList<AnimationLayer> b)
    {
        if (a.Count != b.Count) return false;

        for (int i = 0; i < a.Count; i++)
        {
            bool same = a[i].Name == b[i].Name && a[i].Length == b[i].Length && a[i].Definition == b[i].Definition && a[i].Loops == b[i].Loops
                && a[i].RecordId == b[i].RecordId;
            if (!same || MathF.Abs(a[i].Time - b[i].Time) > TimeTolerance || MathF.Abs(a[i].Weight - b[i].Weight) > WeightTolerance) return false;
        }

        return true;
    }

    /// <summary>
    /// A text of a value by its public members, lists in order, maps by key: equal values make equal texts.
    /// </summary>
    public static string Dump(object? value)
    {
        var text = new StringBuilder();
        Write(text, value, 0, []);
        return text.ToString();
    }

    /// <summary>
    /// The most characters a dump may take: more means a graph the codec does not carry, which the test must not walk.
    /// </summary>
    const int MaxLength = 4_000_000;

    /// <summary>
    /// The deepest nesting the dump follows.
    /// </summary>
    const int MaxDepth = 12;

    /// <summary>
    /// Writes <paramref name="value"/>.
    /// </summary>
    static void Write(StringBuilder text, object? value, int depth, List<string> path)
    {
        if (text.Length > MaxLength) throw new InvalidOperationException("The dump of " + string.Join('.', path) + " is too large.");

        switch (value)
        {
            case null:
                text.Append("null");
                return;
            case string s:
                text.Append('"').Append(s).Append('"');
                return;
            case float f:
                text.Append(f.ToString("R", CultureInfo.InvariantCulture));
                return;
            case double d:
                text.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            case Enum or bool or byte or sbyte or short or ushort or int or uint or long or ulong or char:
                text.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            case Delegate or Type:
                return;
            case GameRecord record:
                text.Append("record ").Append(record.StringId);
                return;
            case CharacterAppearance look:
                text.Append(WireBytes(look));
                return;
        }

        if (depth > MaxDepth) return;

        if (IsMap(value)) WriteMap(text, (IEnumerable)value, depth, path);
        else if (value is IEnumerable items) WriteItems(text, items, depth, path);
        else WriteMembers(text, value, depth, path);
    }

    /// <summary>
    /// An appearance (a graph of game data, not worth walking) as the bytes the generic codec makes of it, in hex.
    /// </summary>
    static string WireBytes(CharacterAppearance look)
    {
        using var w = new WireWriter(4096);
        WireCodecs.For<CharacterAppearance>().Write(w, look);
        return Convert.ToHexString(w.Written);
    }

    /// <summary>
    /// Writes a sequence, or a set in the order of its elements' texts.
    /// </summary>
    static void WriteItems(StringBuilder text, IEnumerable items, int depth, List<string> path)
    {
        var parts = items.Cast<object?>().Select(i => { var t = new StringBuilder(); Write(t, i, depth + 1, path); return t.ToString(); }).ToList();
        if (items.GetType().Name.Contains("Set")) parts.Sort(StringComparer.Ordinal);

        text.Append('[').AppendJoin(',', parts).Append(']');
    }

    /// <summary>
    /// Whether the value is a dictionary of either kind.
    /// </summary>
    static bool IsMap(object value) =>
        value is IDictionary
        || value.GetType().GetInterfaces().Any(static i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>));

    /// <summary>
    /// The key and value of one dictionary entry, whichever dictionary kind it came from.
    /// </summary>
    static (object? Key, object? Value) EntryOf(object entry)
    {
        if (entry is DictionaryEntry pair) return (pair.Key, pair.Value);

        var type = entry.GetType();
        return (type.GetProperty("Key")!.GetValue(entry), type.GetProperty("Value")!.GetValue(entry));
    }

    /// <summary>
    /// Writes a dictionary by sorted key text.
    /// </summary>
    static void WriteMap(StringBuilder text, IEnumerable map, int depth, List<string> path)
    {
        var entries = map.Cast<object>().Select(EntryOf).Select(static e => (Key: Dump(e.Key), e.Value)).OrderBy(static e => e.Key, StringComparer.Ordinal);

        text.Append('{');
        foreach (var (key, entry) in entries)
        {
            text.Append(key).Append('=');
            Write(text, entry, depth + 1, path);
            text.Append(';');
        }

        text.Append('}');
    }

    /// <summary>
    /// Writes an object by its public properties and fields, in name order.
    /// </summary>
    static void WriteMembers(StringBuilder text, object value, int depth, List<string> path)
    {
        var type = value.GetType();
        var flags = BindingFlags.Public | BindingFlags.Instance;
        var properties = type.GetProperties(flags).Where(static p => p.GetIndexParameters().Length == 0 && p.CanRead).Cast<MemberInfo>();
        var members = properties.Concat(type.GetFields(flags)).OrderBy(static m => m.Name, StringComparer.Ordinal);

        text.Append(type.Name).Append('(');

        foreach (var member in members)
        {
            if (member is PropertyInfo p && p.GetCustomAttribute<WireIgnoreAttribute>() is not null) continue;

            text.Append(member.Name).Append(':');
            path.Add(type.Name + "." + member.Name);
            Write(text, member is PropertyInfo prop ? prop.GetValue(value) : ((FieldInfo)member).GetValue(value), depth + 1, path);
            path.RemoveAt(path.Count - 1);
            text.Append(',');
        }

        text.Append(')');
    }
}
