using System.Linq.Expressions;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Binds a faction or seat's compact fields to the existing wire schema. The encoder reads the fields by reference. A caller of
/// <see cref="SeatPart.Views"/> or <see cref="FactionPart.Views"/> gets the same values in a snapshot with the other buckets neutral.
/// </summary>
internal static class OverlayMembers<T>
{
    /// <summary>
    /// Read one field, retaining an equal boxed scalar when a trusted baseline supplies it.
    /// </summary>
    delegate object? Getter(in T fields, object? previous);

    /// <summary>
    /// Project this bucket onto a new snapshot at its publish tick.
    /// </summary>
    delegate WorldSnapshot Builder(in T fields, long tick);

    /// <summary>
    /// One accessor for every member of this bucket, indexed by the same global index as the decoder.
    /// </summary>
    static readonly Getter?[] Getters = new Getter?[WorldMembers.All.Count];

    /// <summary>
    /// The public view uses the same property bindings as the encoder.
    /// </summary>
    static readonly Builder Build;

    /// <summary>
    /// Bind once. A missing or mistyped field must fail here instead of silently sending a default.
    /// </summary>
    static OverlayMembers()
    {
        var bucket = typeof(T) == typeof(SeatFields) ? SnapshotBucket.Seat : SnapshotBucket.Faction;
        var fields = Expression.Parameter(typeof(T).MakeByRefType(), "fields");
        var tick = Expression.Parameter(typeof(long), "tick");
        var previous = Expression.Parameter(typeof(object), "previous");
        var bindings = new List<MemberBinding>();

        foreach (var member in WorldMembers.All)
        {
            if (member.Bucket != bucket) continue;

            var value = FieldOf(fields, member);
            bindings.Add(Expression.Bind(member.Property, value));

            Expression read = value;
            if (value.Type.IsValueType)
                read = Expression.Call(typeof(OverlayMembers<T>), nameof(Box), [value.Type], value, previous);

            Getters[member.Index] = Expression.Lambda<Getter>(read, fields, previous).Compile();
        }

        var constructor = typeof(WorldSnapshot).GetConstructor([typeof(long), typeof(IReadOnlyList<CharacterSnapshot>)])!;
        var empty = Expression.Constant(Array.Empty<CharacterSnapshot>());
        var body = Expression.MemberInit(Expression.New(constructor, tick, empty), bindings);
        Build = Expression.Lambda<Builder>(body, fields, tick).Compile();
    }

    /// <summary>
    /// The faction's second pass lives in its scan. All other fields are direct properties.
    /// </summary>
    static MemberExpression FieldOf(ParameterExpression fields, WorldMember member)
    {
        Expression source = fields;
        if (typeof(T) == typeof(World.CachedFactionViews) && typeof(T).GetProperty(member.Name) is null)
            source = Expression.Property(fields, nameof(World.CachedFactionViews.Scan));

        var value = Expression.Property(source, member.Name);
        if (value.Type != member.Property.PropertyType) throw new InvalidOperationException(member.Name);

        return value;
    }

    /// <summary>
    /// Compare before boxing. References, including collection identities, come directly from the capture.
    /// </summary>
    static object? Box<TValue>(TValue value, object? previous)
    {
        if (previous is TValue held && EqualityComparer<TValue>.Default.Equals(value, held)) return previous;

        return value;
    }

    /// <summary>
    /// Read a value for the encoder without copying the capture or constructing a snapshot.
    /// </summary>
    internal static object? Read(in T fields, WorldMember member, object? previous) => Getters[member.Index]!(in fields, previous);

    /// <summary>
    /// Retain the public view once requested, including when a second reader asks at the same time.
    /// </summary>
    internal static WorldSnapshot Snapshot(in T fields, long tick, ref WorldSnapshot? cached)
    {
        if (Volatile.Read(ref cached) is { } held) return held;

        var made = Build(in fields, tick);
        return Interlocked.CompareExchange(ref cached, made, null) ?? made;
    }
}
