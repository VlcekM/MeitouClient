using System.Linq.Expressions;
using System.Reflection;

namespace Meitou.Simulation.Replication;

/// <summary>
/// One member of <see cref="WorldSnapshot"/> that replication sends whole when it changes: how to read it from a snapshot, write it and read it back.
/// </summary>
internal sealed class WorldMember
{
    /// <summary>
    /// The property.
    /// </summary>
    public required PropertyInfo Property { get; init; }

    /// <summary>
    /// The member's bucket.
    /// </summary>
    public required SnapshotBucket Bucket { get; init; }

    /// <summary>
    /// Where the member is in <see cref="WorldMembers.All"/>.
    /// </summary>
    public int Index { get; set; }

    /// <summary>
    /// The member's name.
    /// </summary>
    public string Name => Property.Name;

    /// <summary>
    /// Reads the member from a snapshot.
    /// </summary>
    public required Func<WorldSnapshot, object?> Get { get; init; }

    /// <summary>
    /// Writes a value of the member's type, a reference with a presence bit.
    /// </summary>
    public required Action<WireWriter, object?> Write { get; init; }

    /// <summary>
    /// Reads what <see cref="Write"/> wrote.
    /// </summary>
    public required Func<WireReader, object?> Read { get; init; }

    /// <summary>
    /// What the member is in a snapshot that holds nothing (<see cref="WorldSnapshot.Empty"/>).
    /// </summary>
    public required object? Default { get; init; }

    /// <summary>
    /// How the member is sent element by element when it is a collection (null: it is sent whole).
    /// </summary>
    public ElementShape? Shape { get; init; }

    /// <summary>
    /// The member whose value says when this one changes (a revision), or null: the member is compared whenever its object is not the one before.
    /// </summary>
    public WorldMember? Gate { get; set; }

    /// <summary>
    /// The bytes of the member in <paramref name="snapshot"/>, as whole bytes with a string table of their own.
    /// </summary>
    public byte[] Encode(WorldSnapshot snapshot, WireWriter scratch)
    {
        scratch.Reset();
        Write(scratch, Get(snapshot));
        return scratch.ToArray();
    }
}

/// <summary>
/// The members of <see cref="WorldSnapshot"/> by bucket, found by reflection once (every member carries its <see cref="SnapshotBucketAttribute"/>), and
/// the one function that makes a snapshot from the values a replica holds. <see cref="WorldSnapshot.Machines"/> is in <see cref="All"/> for the
/// builder but in none of the three lists: the machines travel as the public list and a seat's changes to it.
/// </summary>
internal static class WorldMembers
{
    /// <summary>
    /// The public members (the global segment), but the machines.
    /// </summary>
    public static readonly IReadOnlyList<WorldMember> Public;

    /// <summary>
    /// The faction members (a faction overlay).
    /// </summary>
    public static readonly IReadOnlyList<WorldMember> Faction;

    /// <summary>
    /// The seat members (a seat overlay), but the machines.
    /// </summary>
    public static readonly IReadOnlyList<WorldMember> Seat;

    /// <summary>
    /// Every member the builder sets, by <see cref="WorldMember.Index"/>.
    /// </summary>
    public static readonly IReadOnlyList<WorldMember> All;

    /// <summary>
    /// The machines' member.
    /// </summary>
    public static readonly WorldMember Machines;

    /// <summary>
    /// Makes a snapshot from the tick, the characters and a value for each of <see cref="All"/> (null: the member's default).
    /// </summary>
    public static readonly Func<object?[], long, IReadOnlyList<CharacterSnapshot>, WorldSnapshot> Build;

    /// <summary>
    /// The members the host keeps to itself or the snapshot carries in its constructor.
    /// </summary>
    static readonly HashSet<string> NotMembers = [nameof(WorldSnapshot.Tick), nameof(WorldSnapshot.Characters), nameof(WorldSnapshot.Extras)];

    /// <summary>
    /// The revision that says a member changed: the member is compared only when its revision moved.
    /// </summary>
    static readonly Dictionary<string, string> Gates = new()
    {
        [nameof(WorldSnapshot.NestBuildings)] = nameof(WorldSnapshot.NestBuildingsRevision),
        [nameof(WorldSnapshot.NestMeshes)] = nameof(WorldSnapshot.NestBuildingsRevision),
        [nameof(WorldSnapshot.Ruins)] = nameof(WorldSnapshot.RuinsRevision),
        [nameof(WorldSnapshot.EmptiedHouses)] = nameof(WorldSnapshot.EmptiedHousesRevision),
        [nameof(WorldSnapshot.GroundItems)] = nameof(WorldSnapshot.GroundItemsRevision),
        [nameof(WorldSnapshot.Machines)] = nameof(WorldSnapshot.MachinesVersion),
        [nameof(WorldSnapshot.Rules)] = nameof(WorldSnapshot.RulesRevision),
        [nameof(WorldSnapshot.HumanFactions)] = nameof(WorldSnapshot.FactionsRevision),
        [nameof(WorldSnapshot.Treaties)] = nameof(WorldSnapshot.FactionsRevision),
        [nameof(WorldSnapshot.Coalitions)] = nameof(WorldSnapshot.FactionsRevision),
        [nameof(WorldSnapshot.ActiveWars)] = nameof(WorldSnapshot.FactionsRevision),
        [nameof(WorldSnapshot.WeatherRegions)] = nameof(WorldSnapshot.WeatherRegionsRevision),
        [nameof(WorldSnapshot.ForcedWeatherId)] = nameof(WorldSnapshot.ForcedWeatherRevision),
        [nameof(WorldSnapshot.HazardZones)] = nameof(WorldSnapshot.HazardZonesRevision),
        [nameof(WorldSnapshot.TerrainPatches)] = nameof(WorldSnapshot.TerrainPatchesRevision),
        [nameof(WorldSnapshot.MapPatches)] = nameof(WorldSnapshot.MapPatchesRevision),
        [nameof(WorldSnapshot.MapOrigin)] = nameof(WorldSnapshot.MapPatchesRevision),
        [nameof(WorldSnapshot.MapOriginShiftSeq)] = nameof(WorldSnapshot.MapPatchesRevision),
        [nameof(WorldSnapshot.MapOriginCameraOffset)] = nameof(WorldSnapshot.MapPatchesRevision),
        [nameof(WorldSnapshot.MapFeatureEdits)] = nameof(WorldSnapshot.MapFeatureEditsRevision),
        [nameof(WorldSnapshot.FogVolumeEdits)] = nameof(WorldSnapshot.FogVolumeEditsRevision),
        [nameof(WorldSnapshot.FogVolumeEditsActive)] = nameof(WorldSnapshot.FogVolumeEditsRevision),
        [nameof(WorldSnapshot.LevelBuildings)] = nameof(WorldSnapshot.LevelBuildingsRevision),
        [nameof(WorldSnapshot.NavShapes)] = nameof(WorldSnapshot.NavShapesRevision),
        [nameof(WorldSnapshot.Standings)] = nameof(WorldSnapshot.StandingsRevision),
    };

    /// <summary>
    /// Whether the property is in a bucket the replication sends (not host-only or derived).
    /// </summary>
    static bool IsSent(PropertyInfo property) =>
        property.GetCustomAttribute<SnapshotBucketAttribute>() is { Bucket: not (SnapshotBucket.Host or SnapshotBucket.Derived) };

    /// <summary>
    /// Finds the members.
    /// </summary>
    static WorldMembers()
    {
        var all = typeof(WorldSnapshot).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(static p => p.Name, StringComparer.Ordinal)
            .Where(static p => !NotMembers.Contains(p.Name) && p.GetIndexParameters().Length == 0 && IsSent(p))
            .Select(Make)
            .ToList();

        for (int i = 0; i < all.Count; i++) all[i].Index = i;

        foreach (var (name, gate) in Gates) all.Single(m => m.Name == name).Gate = all.Single(m => m.Name == gate);

        All = all;
        Machines = all.Single(static m => m.Name == nameof(WorldSnapshot.Machines));
        Public = [.. all.Where(static m => m.Bucket == SnapshotBucket.Public)];
        Faction = [.. all.Where(static m => m.Bucket == SnapshotBucket.Faction)];
        Seat = [.. all.Where(static m => m.Bucket == SnapshotBucket.Seat && m != Machines)];
        Build = MakeBuilder(all);
    }

    /// <summary>
    /// The member of a property.
    /// </summary>
    static WorldMember Make(PropertyInfo property) =>
        (WorldMember)typeof(WorldMembers).GetMethod(nameof(MakeTyped), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(property.PropertyType).Invoke(null, [property])!;

    /// <summary>
    /// The member of a property of type <typeparamref name="T"/>.
    /// </summary>
    static WorldMember MakeTyped<T>(PropertyInfo property)
    {
        var codec = WireCodecs.For<T>();
        bool reference = !typeof(T).IsValueType && typeof(T) != typeof(string);
        var parameter = Expression.Parameter(typeof(WorldSnapshot));
        var read = Expression.Convert(Expression.Property(parameter, property), typeof(object));
        var get = Expression.Lambda<Func<WorldSnapshot, object?>>(read, parameter).Compile();

        return new WorldMember
        {
            Property = property,
            Bucket = property.GetCustomAttribute<SnapshotBucketAttribute>()!.Bucket,
            Get = get,
            Write = (w, value) => WriteValue(w, codec, reference, value),
            Read = r => ReadValue(r, codec, reference),
            Default = property.GetValue(WorldSnapshot.Empty),
            Shape = ElementShape.Of(typeof(T)),
        };
    }

    /// <summary>
    /// Writes a value, a reference behind a presence bit.
    /// </summary>
    static void WriteValue<T>(WireWriter w, WireCodec<T> codec, bool reference, object? value)
    {
        if (reference)
        {
            w.WriteBit(value is not null);
            if (value is null) return;
        }

        codec.Write(w, (T)value!);
    }

    /// <summary>
    /// Reads <see cref="WriteValue"/>.
    /// </summary>
    static object? ReadValue<T>(WireReader r, WireCodec<T> codec, bool reference) => reference && !r.ReadBit() ? null : codec.Read(r);

    /// <summary>
    /// Compiles the function that makes a snapshot from the values of <paramref name="members"/>.
    /// </summary>
    static Func<object?[], long, IReadOnlyList<CharacterSnapshot>, WorldSnapshot> MakeBuilder(IReadOnlyList<WorldMember> members)
    {
        var values = Expression.Parameter(typeof(object?[]));
        var tick = Expression.Parameter(typeof(long));
        var characters = Expression.Parameter(typeof(IReadOnlyList<CharacterSnapshot>));
        var constructor = typeof(WorldSnapshot).GetConstructor([typeof(long), typeof(IReadOnlyList<CharacterSnapshot>)])!;
        var bindings = members.Select(m => Expression.Bind(m.Property, ValueOf(m, values))).ToArray();
        var body = Expression.MemberInit(Expression.New(constructor, tick, characters), bindings);

        return Expression.Lambda<Func<object?[], long, IReadOnlyList<CharacterSnapshot>, WorldSnapshot>>(body, values, tick, characters).Compile();
    }

    /// <summary>
    /// The value of a member from the array, or its default when the array has none.
    /// </summary>
    static ConditionalExpression ValueOf(WorldMember member, ParameterExpression values)
    {
        var type = member.Property.PropertyType;
        var held = Expression.ArrayIndex(values, Expression.Constant(member.Index));

        return Expression.Condition(Expression.NotEqual(held, Expression.Constant(null)), Expression.Convert(held, type),
            Expression.Constant(member.Default, type));
    }
}
