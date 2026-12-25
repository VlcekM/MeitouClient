using System.Linq.Expressions;
using System.Reflection;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Compiles the codec of a record type from its <see cref="RecordShape"/> into expression trees, once, so a write or a read is straight-line code
/// with no reflection. A record is written as its flags (a bit for each <see cref="bool"/> member and for each member that may be absent, in wire
/// order), then the other members in wire order, an absent one nothing. The members' codecs are called through their delegates, except the leaves,
/// which are inlined.
/// </summary>
internal static class RecordCodecs
{
    #region Building

    /// <summary>
    /// The writer's <see cref="WireWriter.WriteBit"/>.
    /// </summary>
    static readonly System.Reflection.MethodInfo WriteBit = typeof(WireWriter).GetMethod(nameof(WireWriter.WriteBit))!;

    /// <summary>
    /// The reader's <see cref="WireReader.ReadBit"/>.
    /// </summary>
    static readonly System.Reflection.MethodInfo ReadBit = typeof(WireReader).GetMethod(nameof(WireReader.ReadBit))!;

    /// <summary>
    /// Gives <paramref name="shell"/> the code of the record <paramref name="shape"/>, its members written by <paramref name="memberCodecs"/> (the codec
    /// of each member's type, in the shape's order, without <see cref="Nullable{T}"/>). A derived member can be initialized from the decoded members.
    /// </summary>
    public static void Build(WireCodec shell, RecordShape shape, IReadOnlyList<WireCodec> memberCodecs,
        Func<IReadOnlyList<ParameterExpression>, MemberAssignment>? derived = null)
    {
        var plan = new RecordPlan(shape, memberCodecs);
        var write = WriterOf(plan);
        var read = ReaderOf(plan, derived);

        var description = shape.Type.Name + "{" + string.Join(",", shape.Members.Select((m, k) => Describe(m, memberCodecs[k]))) + "}";
        shell.Build(write, read, plan.MinBits, description, memberCodecs);
    }

    /// <summary>
    /// A word for the member in the record's layout.
    /// </summary>
    static string Describe(RecordMember member, WireCodec codec) => member.Name + (member.IsOptional ? "?" : "") + ":" + codec.Label;

    /// <summary>
    /// The compiled writing delegate.
    /// </summary>
    static Delegate WriterOf(RecordPlan plan)
    {
        var w = Expression.Parameter(typeof(WireWriter), "w");
        var v = Expression.Parameter(plan.Shape.Type, "v");
        var locals = plan.Shape.Members.Select(m => Expression.Variable(m.Type, m.Name)).ToList();

        var body = new List<Expression>();
        if (!plan.Shape.Type.IsValueType) body.Add(NullCheck(v, plan.Shape.Type));

        body.AddRange(plan.Shape.Members.Select((m, k) => Expression.Assign(locals[k], Expression.MakeMemberAccess(v, m.Info))));
        body.AddRange(FlagWrites(plan, w, locals));
        body.AddRange(ContentWrites(plan, w, locals));
        body.Add(Expression.Empty());

        var lambda = Expression.Lambda(typeof(Action<,>).MakeGenericType(typeof(WireWriter), plan.Shape.Type), Expression.Block(locals, body), w, v);
        return lambda.Compile();
    }

    /// <summary>
    /// The compiled reading delegate.
    /// </summary>
    static Delegate ReaderOf(RecordPlan plan, Func<IReadOnlyList<ParameterExpression>, MemberAssignment>? derived)
    {
        var r = Expression.Parameter(typeof(WireReader), "r");
        var type = plan.Shape.Type;
        var locals = plan.Shape.Members.Select(m => Expression.Variable(m.Type, m.Name)).ToList();
        var flags = plan.Shape.Members.Select(m => Expression.Variable(typeof(bool), m.Name + "Flag")).ToList();
        var result = Expression.Variable(type, "result");

        var body = new List<Expression>();
        if (!type.IsValueType) body.Add(Expression.Call(r, typeof(WireReader).GetMethod(nameof(WireReader.Enter))!));

        body.AddRange(FlagReads(plan, r, locals, flags));
        body.AddRange(ContentReads(plan, r, locals, flags));
        body.Add(Expression.Assign(result, Construction(plan, locals, derived?.Invoke(locals))));
        body.AddRange(Fills(plan, result, locals));
        if (!type.IsValueType) body.Add(Expression.Call(r, typeof(WireReader).GetMethod(nameof(WireReader.Exit))!));

        body.Add(result);
        var lambda = Expression.Lambda(typeof(Func<,>).MakeGenericType(typeof(WireReader), type),
            Expression.Block(type, locals.Concat(flags).Append(result), body), r);
        return lambda.Compile();
    }

    #endregion

    #region Writing

    /// <summary>
    /// The statement that throws for a null record.
    /// </summary>
    static Expression NullCheck(Expression value, Type type)
    {
        var isNull = Expression.ReferenceEqual(value, Expression.Constant(null, type));
        return Expression.IfThen(isNull, ThrowWire("A " + type.Name + " that is null cannot be written."));
    }

    /// <summary>
    /// The statement that throws a <see cref="WireException"/> with <paramref name="message"/>.
    /// </summary>
    static Expression ThrowWire(string message) =>
        Expression.Throw(Expression.New(typeof(WireException).GetConstructor([typeof(string)])!, Expression.Constant(message)));


    /// <summary>
    /// The bits that open a record: a flag member's value, an optional member's presence.
    /// </summary>
    static IEnumerable<Expression> FlagWrites(RecordPlan plan, ParameterExpression w, List<ParameterExpression> locals)
    {
        var members = plan.Shape.Members;
        for (int k = 0; k < members.Count; k++)
        {
            if (members[k].IsFlag) yield return Expression.Call(w, WriteBit, locals[k]);
            else if (members[k].IsOptional) yield return Expression.Call(w, WriteBit, Present(members[k], locals[k]));
        }
    }

    /// <summary>
    /// The members after the flags; an optional member only when it is present.
    /// </summary>
    static IEnumerable<Expression> ContentWrites(RecordPlan plan, ParameterExpression w, List<ParameterExpression> locals)
    {
        var members = plan.Shape.Members;
        for (int k = 0; k < members.Count; k++)
        {
            if (members[k].IsFlag) continue;

            var write = WriteOf(plan.Codecs[k], w, CoreValue(members[k], locals[k]));
            yield return members[k].IsOptional ? Expression.IfThen(Present(members[k], locals[k]), write) : write;
        }
    }

    /// <summary>
    /// Whether an optional member has a value.
    /// </summary>
    static Expression Present(RecordMember member, Expression value) =>
        Nullable.GetUnderlyingType(member.Type) is not null
            ? Expression.Property(value, nameof(Nullable<int>.HasValue))
            : Expression.ReferenceNotEqual(value, Expression.Constant(null, member.Type));

    /// <summary>
    /// The member's value as its core type (the value of a nullable one).
    /// </summary>
    static Expression CoreValue(RecordMember member, Expression value) =>
        Nullable.GetUnderlyingType(member.Type) is not null ? Expression.Property(value, nameof(Nullable<int>.Value)) : value;

    /// <summary>
    /// The statement writing <paramref name="value"/> with <paramref name="codec"/>.
    /// </summary>
    static Expression WriteOf(WireCodec codec, Expression w, Expression value) =>
        codec.InlineWrite is { } inline
            ? inline(w, value)
            : Expression.Call(Expression.Constant(codec), codec.GetType().GetMethod(nameof(WireCodec<int>.Write))!, w, value);

    #endregion

    #region Reading

    /// <summary>
    /// Reads the flag bits into the members' flag variables (a flag member's own value too).
    /// </summary>
    static IEnumerable<Expression> FlagReads(RecordPlan plan, ParameterExpression r, List<ParameterExpression> locals, List<ParameterExpression> flags)
    {
        var members = plan.Shape.Members;
        for (int k = 0; k < members.Count; k++)
        {
            if (!members[k].IsFlag && !members[k].IsOptional) continue;

            yield return Expression.Assign(flags[k], Expression.Call(r, ReadBit));
            if (members[k].IsFlag) yield return Expression.Assign(locals[k], flags[k]);
        }
    }

    /// <summary>
    /// Reads the members after the flags into their variables.
    /// </summary>
    static IEnumerable<Expression> ContentReads(RecordPlan plan, ParameterExpression r, List<ParameterExpression> locals, List<ParameterExpression> flags)
    {
        var members = plan.Shape.Members;
        for (int k = 0; k < members.Count; k++)
        {
            if (members[k].IsFlag) continue;

            Expression read = Expression.Convert(ReadOf(plan.Codecs[k], r), members[k].Type);
            if (members[k].IsOptional) read = Expression.Condition(flags[k], read, Expression.Default(members[k].Type));

            yield return Expression.Assign(locals[k], read);
            if (RefusesNull(members[k])) yield return StrictNullCheck(r, flags[k], members[k]);
        }
    }

    /// <summary>
    /// Whether the member is a reference the type says is never null (so a strict reader refuses an absent one).
    /// </summary>
    static bool RefusesNull(RecordMember member) =>
        member.IsOptional && !member.Type.IsValueType && member.Nullability?.ReadState == NullabilityState.NotNull;

    /// <summary>
    /// The statement that throws when a strict reader finds the member absent.
    /// </summary>
    static Expression StrictNullCheck(ParameterExpression r, ParameterExpression present, RecordMember member)
    {
        var strict = Expression.Property(r, nameof(WireReader.Strict));
        return Expression.IfThen(Expression.AndAlso(strict, Expression.Not(present)), ThrowWire(member.Name + " cannot be null."));
    }

    /// <summary>
    /// The expression reading a value with <paramref name="codec"/>.
    /// </summary>
    static Expression ReadOf(WireCodec codec, Expression r)
    {
        if (codec.InlineRead is { } inline) return inline(r);

        return Expression.Call(Expression.Constant(codec), codec.GetType().GetMethod(nameof(WireCodec<int>.Read))!, r);
    }

    /// <summary>
    /// The record made: the constructor with its parameters' members, the other settable members bound, including any derived member.
    /// </summary>
    static Expression Construction(RecordPlan plan, List<ParameterExpression> locals, MemberAssignment? derived)
    {
        var indexed = plan.Shape.Members.Select((member, k) => (Member: member, Local: locals[k])).ToList();
        var arguments = indexed.Where(p => p.Member.ConstructorIndex >= 0).OrderBy(p => p.Member.ConstructorIndex).Select(p => (Expression)p.Local);
        var made = plan.Shape.Constructor is { } constructor ? Expression.New(constructor, arguments) : Expression.New(plan.Shape.Type);

        var set = indexed.Where(p => p.Member.ConstructorIndex < 0 && !p.Member.FillsInPlace);
        var bindings = set.Select(p => Expression.Bind(p.Member.Info, p.Local)).ToList();
        if (derived is not null) bindings.Add(derived);

        return bindings.Count == 0 ? made : Expression.MemberInit(made, bindings);
    }

    /// <summary>
    /// The calls that add what was read to the collections the record made.
    /// </summary>
    static IEnumerable<Expression> Fills(RecordPlan plan, ParameterExpression result, List<ParameterExpression> locals)
    {
        var members = plan.Shape.Members;
        for (int k = 0; k < members.Count; k++)
        {
            if (!members[k].FillsInPlace) continue;

            yield return FillCall(members[k], Expression.MakeMemberAccess(result, members[k].Info), locals[k]);
        }
    }

    /// <summary>
    /// The call that fills <paramref name="target"/> from <paramref name="source"/>.
    /// </summary>
    static Expression FillCall(RecordMember member, Expression target, Expression source)
    {
        if (member.Type.IsArray)
            return Expression.Call(typeof(WireFill).GetMethod(nameof(WireFill.Array))!.MakeGenericMethod(member.Type.GetElementType()!), target, source);

        var interfaces = member.Type.IsInterface ? member.Type.GetInterfaces().Append(member.Type) : member.Type.GetInterfaces();
        var dictionary = interfaces.FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));
        if (dictionary is not null)
        {
            var method = typeof(WireFill).GetMethod(nameof(WireFill.Dictionary))!.MakeGenericMethod(dictionary.GetGenericArguments());
            return Expression.Call(method, target, source);
        }

        var collection = interfaces.First(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>));
        var add = typeof(WireFill).GetMethod(nameof(WireFill.Collection))!.MakeGenericMethod(collection.GetGenericArguments());
        return Expression.Call(add, target, source);
    }

    #endregion
}

/// <summary>
/// What building one record's code needs besides the shape: the codecs of its members and the least bits a record takes.
/// </summary>
internal sealed class RecordPlan
{
    /// <summary>
    /// The record's shape.
    /// </summary>
    public RecordShape Shape { get; }

    /// <summary>
    /// The codec of each member's type (the core type, for a nullable member), in the shape's order.
    /// </summary>
    public IReadOnlyList<WireCodec> Codecs { get; }

    /// <summary>
    /// The least bits one record takes: its flags, and the members that are always there.
    /// </summary>
    public int MinBits { get; }

    /// <summary>
    /// The plan of <paramref name="shape"/> with the members' <paramref name="codecs"/>.
    /// </summary>
    public RecordPlan(RecordShape shape, IReadOnlyList<WireCodec> codecs)
    {
        Shape = shape;
        Codecs = codecs;

        int flags = shape.Members.Count(m => m.IsFlag || m.IsOptional);
        int always = shape.Members.Select((m, k) => m.IsFlag || m.IsOptional ? 0 : codecs[k].MinBits).Sum();
        MinBits = flags + always;
    }
}
