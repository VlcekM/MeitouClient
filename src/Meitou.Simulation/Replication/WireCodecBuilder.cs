using System.Linq.Expressions;
using System.Reflection;

namespace Meitou.Simulation.Replication;

/// <summary>
/// One build of a codec and everything it is made of: works out what kind of type each is and gives its codec the code. The codecs it makes are
/// kept here, unfinished while the build runs (a type that contains itself finds its own), and <see cref="WireCodecs"/> publishes them only when the
/// whole build worked.
/// </summary>
internal sealed class WireCodecBuilder
{
    /// <summary>
    /// The codecs made by this build.
    /// </summary>
    readonly Dictionary<CodecKey, WireCodec> _made = [];

    /// <summary>
    /// The codecs made by this build.
    /// </summary>
    public IReadOnlyDictionary<CodecKey, WireCodec> Made => _made;

    #region Resolving

    /// <summary>
    /// The codec of <paramref name="type"/> with <paramref name="hint"/>, made if it is not yet. <paramref name="nullability"/> is what is known of
    /// the type's use (its elements'); <paramref name="path"/> is where the type is in the one being built, for the messages.
    /// </summary>
    public WireCodec Resolve(Type type, WireHint hint, NullabilityInfo? nullability, string path)
    {
        if (WireCodecs.CustomOf(type) is { } custom) return custom;

        var key = new CodecKey(type, hint, false, type == typeof(string) && nullability?.ReadState == NullabilityState.NotNull);
        if (WireCodecs.TryGetBuilt(key, out var built)) return built;
        if (_made.TryGetValue(key, out var made)) return made;

        RejectUnwritable(type, path);
        var shell = WireCodec.Shell(type);
        _made[key] = shell;
        Fill(shell, hint, key.NotNull, nullability, path);
        return shell;
    }

    /// <summary>
    /// The codec of an element of a collection (or a tuple): that of <paramref name="type"/>, with a presence bit when the element may be null.
    /// </summary>
    WireCodec ResolveElement(Type type, WireHint hint, NullabilityInfo? nullability, string path)
    {
        var core = Resolve(type, hint, nullability, path);
        bool mayBeNull = !type.IsValueType && type != typeof(string) && nullability?.ReadState != NullabilityState.NotNull;
        if (!mayBeNull) return core;

        var key = new CodecKey(type, hint, true);
        if (_made.TryGetValue(key, out var wrapper)) return wrapper;

        wrapper = WireCodec.Shell(type);
        _made[key] = wrapper;
        typeof(WireNullables).GetMethod(nameof(WireNullables.BuildReference))!.MakeGenericMethod(type).Invoke(null, [wrapper, core]);
        return wrapper;
    }

    /// <summary>
    /// Throws for a type no codec can be made for: <see cref="object"/>, a delegate, a pointer, a ref struct.
    /// </summary>
    static void RejectUnwritable(Type type, string path)
    {
        if (type == typeof(object)) throw new WireException(path + ": object has no layout; give the member a type or [WireIgnore] it.");
        if (typeof(Delegate).IsAssignableFrom(type)) throw new WireException(path + ": a delegate (" + type.Name + ") cannot be written.");
        if (type.IsPointer || type.IsByRef || type.IsByRefLike) throw new WireException(path + ": " + type.Name + " cannot be written.");
        if (type.ContainsGenericParameters) throw new WireException(path + ": " + type + " is an open generic type.");
        if (typeof(Type).IsAssignableFrom(type)) throw new WireException(path + ": a System.Type cannot be written.");
    }

    #endregion

    #region Kinds

    /// <summary>
    /// Gives <paramref name="shell"/> its code by what its type is.
    /// </summary>
    void Fill(WireCodec shell, WireHint hint, bool notNull, NullabilityInfo? nullability, string path)
    {
        var type = shell.Type;
        if (Nullable.GetUnderlyingType(type) is { } underlying) FillNullable(shell, underlying, hint, nullability, path);
        else if (WireSequences.ShapeOf(type) is { } shape) FillSequence(shell, shape, hint, nullability, path);
        else if (WireLeaves.Of(type, hint, path, notNull) is { } leaf) FillLeaf(shell, leaf);
        else if (hint.Kind != WireHintKind.None) throw new WireException(path + ": the " + hint.Kind + " attribute does not apply to " + type.Name + ".");
        else if (WireCodecs.PolymorphicOf(type) is { } derived) FillPolymorphic(shell, derived, path);
        else FillRecord(shell, nullability, path);
    }

    /// <summary>
    /// A leaf: its two expressions compiled, and kept for the records that inline them.
    /// </summary>
    static void FillLeaf(WireCodec shell, WireLeaf leaf)
    {
        var w = Expression.Parameter(typeof(WireWriter), "w");
        var v = Expression.Parameter(shell.Type, "v");
        var r = Expression.Parameter(typeof(WireReader), "r");
        var write = Expression.Lambda(typeof(Action<,>).MakeGenericType(typeof(WireWriter), shell.Type), leaf.Write(w, v), w, v).Compile();
        var read = Expression.Lambda(typeof(Func<,>).MakeGenericType(typeof(WireReader), shell.Type), leaf.Read(r), r).Compile();

        shell.Build(write, read, leaf.MinBits, leaf.Description, []);
        shell.InlineWrite = leaf.Write;
        shell.InlineRead = leaf.Read;
    }

    /// <summary>
    /// A <see cref="Nullable{T}"/> of <paramref name="underlying"/>.
    /// </summary>
    void FillNullable(WireCodec shell, Type underlying, WireHint hint, NullabilityInfo? nullability, string path)
    {
        var inner = Resolve(underlying, hint, nullability?.GenericTypeArguments.FirstOrDefault(), path);
        typeof(WireNullables).GetMethod(nameof(WireNullables.BuildValue))!.MakeGenericMethod(underlying).Invoke(null, [shell, inner]);
    }

    /// <summary>
    /// A collection of <paramref name="shape"/>: its elements' codecs (and a dictionary's values') resolved first.
    /// </summary>
    void FillSequence(WireCodec shell, SequenceShape shape, WireHint hint, NullabilityInfo? nullability, string path)
    {
        var arguments = nullability?.GenericTypeArguments ?? [];
        var elementInfo = nullability?.ElementType ?? (arguments.Length > 0 ? arguments[0] : null);
        var valueInfo = arguments.Length > 1 ? arguments[1] : null;

        var element = ResolveElement(shape.Element, hint, elementInfo, path + "[]");
        var value = shape.Value is null ? null : ResolveElement(shape.Value, hint, valueInfo, path + "[]");
        if (element.MinBits < 1 || (value is not null && element.MinBits + value.MinBits < 1))
            throw new WireException(path + ": the elements write nothing, so a count of them could not be checked against the bytes.");

        WireSequences.Build(shell, shape, element, value);
    }

    /// <summary>
    /// A registered abstract type: its derived types' codecs resolved first.
    /// </summary>
    void FillPolymorphic(WireCodec shell, IReadOnlyList<KeyValuePair<int, Type>> derived, string path)
    {
        shell.IsNamed = true;
        var codecs = derived.Select(d => Resolve(d.Value, WireHint.None, null, path + "<" + d.Value.Name + ">")).ToList();
        WirePolymorphism.Build(shell, derived, codecs);
    }

    /// <summary>
    /// A record, class or struct, by its shape.
    /// </summary>
    void FillRecord(WireCodec shell, NullabilityInfo? nullability, string path)
    {
        var type = shell.Type;
        if (type.IsInterface || type.IsAbstract)
            throw new WireException(path + ": " + type.Name + " is abstract or an interface; register its derived types with RegisterPolymorphic.");

        shell.IsNamed = true;
        var shape = RecordShape.Of(type, nullability, path);
        var codecs = shape.Members.Select(m => MemberCodec(m, path + "." + m.Name)).ToList();
        RecordCodecs.Build(shell, shape, codecs);
    }

    /// <summary>
    /// The codec of a member's type (without its <see cref="Nullable{T}"/>).
    /// </summary>
    WireCodec MemberCodec(RecordMember member, string path)
    {
        if (member.CoreType == member.Type) return Resolve(member.Type, member.Hint, member.Nullability, path);

        return Resolve(member.CoreType, member.Hint, member.Nullability?.GenericTypeArguments.FirstOrDefault(), path);
    }

    #endregion
}
