using System.Reflection;

namespace Meitou.Simulation.Replication;

/// <summary>
/// One member of a record the codec writes: a property or a field, and how it is given back when the record is read.
/// </summary>
internal sealed class RecordMember
{
    /// <summary>
    /// The member's name.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The member's type.
    /// </summary>
    public required Type Type { get; init; }

    /// <summary>
    /// The property or field.
    /// </summary>
    public required MemberInfo Info { get; init; }

    /// <summary>
    /// The member's quantisation attribute.
    /// </summary>
    public WireHint Hint { get; init; }

    /// <summary>
    /// What the compiler knows of the member's nullability (and its elements'); null when it cannot say.
    /// </summary>
    public NullabilityInfo? Nullability { get; init; }

    /// <summary>
    /// The place of the constructor parameter that is the member's value, -1 when it is set after the construction.
    /// </summary>
    public int ConstructorIndex { get; init; } = -1;

    /// <summary>
    /// Whether the record has no way to set the member but its value is a collection that can be added to: the read fills it in place.
    /// </summary>
    public bool FillsInPlace { get; init; }

    /// <summary>
    /// The member's type without <see cref="Nullable{T}"/>.
    /// </summary>
    public Type CoreType => Nullable.GetUnderlyingType(Type) ?? Type;

    /// <summary>
    /// Whether the member may be absent, which a bit in the record's flags says: a nullable value or a reference (a string says it in its own code).
    /// </summary>
    public bool IsOptional => !Type.IsValueType ? Type != typeof(string) : Nullable.GetUnderlyingType(Type) is not null;

    /// <summary>
    /// Whether the member is a plain <see cref="bool"/>, which is a flag bit of the record and nothing else.
    /// </summary>
    public bool IsFlag => Type == typeof(bool);
}

/// <summary>
/// A record type as the codec sees it: the constructor it is made with and the members it writes, in wire order: those of the constructor's
/// parameters, then the ones set after (base class first, by name), then the collections filled in place. The rules are in docs/replication.md
/// "Generic record codec".
/// </summary>
internal sealed class RecordShape
{
    /// <summary>
    /// The type.
    /// </summary>
    public required Type Type { get; init; }

    /// <summary>
    /// The constructor the read calls (null: a struct made empty).
    /// </summary>
    public ConstructorInfo? Constructor { get; init; }

    /// <summary>
    /// The members in wire order.
    /// </summary>
    public required IReadOnlyList<RecordMember> Members { get; init; }

    /// <summary>
    /// The shape of <paramref name="type"/>; throws <see cref="WireException"/> naming <paramref name="path"/> when the type has state the codec
    /// cannot write or read back. <paramref name="nullability"/> is what is known of the type's use (a value tuple takes its elements' from it).
    /// </summary>
    public static RecordShape Of(Type type, NullabilityInfo? nullability, string path) => new RecordShapeReader(type, nullability, path).Read();
}

/// <summary>
/// Works a <see cref="RecordShape"/> out of a type by reflection.
/// </summary>
internal sealed class RecordShapeReader
{
    /// <summary>
    /// The binding flags of every instance member.
    /// </summary>
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// The type being read.
    /// </summary>
    readonly Type _type;

    /// <summary>
    /// What is known of the type's use (see <see cref="RecordShape.Of"/>).
    /// </summary>
    readonly NullabilityInfo? _nullability;

    /// <summary>
    /// Where the type is in the type being built (for the messages).
    /// </summary>
    readonly string _path;

    /// <summary>
    /// Reads the nullability of members.
    /// </summary>
    readonly NullabilityInfoContext _context = new();

    /// <summary>
    /// A reader of <paramref name="type"/>.
    /// </summary>
    public RecordShapeReader(Type type, NullabilityInfo? nullability, string path)
    {
        _type = type;
        _nullability = nullability;
        _path = path;
    }

    #region Shape

    /// <summary>
    /// The shape: the readable members, the constructor that takes some of them, and the rest sorted.
    /// </summary>
    public RecordShape Read()
    {
        var readable = ReadableMembers();
        var constructor = ChooseConstructor(readable);
        var bound = BoundMembers(constructor, readable);
        var rest = readable.Where(m => !bound.Contains(m) && !m.Ignored).ToList();

        var settable = rest.Where(m => m.CanSet).OrderBy(m => m.Depth).ThenBy(m => m.Name, StringComparer.Ordinal);
        var filled = rest.Where(m => !m.CanSet && FillsInPlace(m)).OrderBy(m => m.Depth).ThenBy(m => m.Name, StringComparer.Ordinal);
        var members = bound.Select(m => ToMember(m, bound.IndexOf(m), false))
            .Concat(settable.Select(m => ToMember(m, -1, false)))
            .Concat(filled.Select(m => ToMember(m, -1, true)))
            .ToList();

        CheckNothingIsLost(readable, rest, members);
        return new RecordShape { Type = _type, Constructor = constructor, Members = members };
    }

    /// <summary>
    /// The member as the shape holds it.
    /// </summary>
    RecordMember ToMember(Candidate c, int constructorIndex, bool fills) => new()
    {
        Name = c.Name,
        Type = c.Type,
        Info = c.Info,
        Hint = c.Hint,
        Nullability = c.Nullability,
        ConstructorIndex = constructorIndex,
        FillsInPlace = fills
    };

    #endregion

    #region Candidates

    /// <summary>
    /// A readable instance member of the type, before it is decided what is done with it.
    /// </summary>
    sealed class Candidate
    {
        /// <summary>
        /// The member's name.
        /// </summary>
        public required string Name { get; init; }

        /// <summary>
        /// The member's type.
        /// </summary>
        public required Type Type { get; init; }

        /// <summary>
        /// The property or field.
        /// </summary>
        public required MemberInfo Info { get; init; }

        /// <summary>
        /// Whether a value can be assigned after the construction: a setter of any kind, or a field that is not read-only.
        /// </summary>
        public required bool CanSet { get; init; }

        /// <summary>
        /// Whether the member is an automatic property without a setter (its value is set by an initialiser or a constructor).
        /// </summary>
        public required bool IsGetOnlyAuto { get; init; }

        /// <summary>
        /// How many base classes the declaring type has (the order members of a base class come first in).
        /// </summary>
        public required int Depth { get; init; }

        /// <summary>
        /// Whether <see cref="WireIgnoreAttribute"/> is on the member.
        /// </summary>
        public required bool Ignored { get; init; }

        /// <summary>
        /// The member's quantisation attribute.
        /// </summary>
        public WireHint Hint { get; init; }

        /// <summary>
        /// What the compiler knows of the member's nullability.
        /// </summary>
        public NullabilityInfo? Nullability { get; init; }
    }

    /// <summary>
    /// The public instance properties with a public getter, and the public instance fields.
    /// </summary>
    List<Candidate> ReadableMembers()
    {
        var list = new List<Candidate>();
        foreach (var p in _type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            if (p.GetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0) list.Add(OfProperty(p));

        foreach (var f in _type.GetFields(BindingFlags.Instance | BindingFlags.Public)) list.Add(OfField(f));

        return list;
    }

    /// <summary>
    /// The candidate for property <paramref name="p"/>.
    /// </summary>
    Candidate OfProperty(PropertyInfo p) => new()
    {
        Name = p.Name,
        Type = p.PropertyType,
        Info = p,
        CanSet = p.SetMethod is not null,
        IsGetOnlyAuto = p.SetMethod is null && HasBackingField(p),
        Depth = DepthOf(p.DeclaringType!),
        Ignored = Derived(p),
        Hint = WireHint.Of(p),
        Nullability = NullabilityOf(p.Name, () => _context.Create(p))
    };

    /// <summary>
    /// The candidate for field <paramref name="f"/>.
    /// </summary>
    Candidate OfField(FieldInfo f) => new()
    {
        Name = f.Name,
        Type = f.FieldType,
        Info = f,
        CanSet = !f.IsInitOnly,
        IsGetOnlyAuto = false,
        Depth = DepthOf(f.DeclaringType!),
        Ignored = Derived(f),
        Hint = WireHint.Of(f),
        Nullability = NullabilityOf(f.Name, () => _context.Create(f))
    };

    /// <summary>
    /// What is known of a member's nullability: from the use of the type when it is a value tuple's item, else from the member's declaration.
    /// </summary>
    NullabilityInfo? NullabilityOf(string name, Func<NullabilityInfo> declared)
    {
        if (_type.IsGenericType && _type.FullName!.StartsWith("System.ValueTuple`", StringComparison.Ordinal))
        {
            int item = name.StartsWith("Item", StringComparison.Ordinal) && int.TryParse(name.AsSpan(4), out int number) ? number - 1 : -1;
            return _nullability is { } use && item >= 0 && item < use.GenericTypeArguments.Length ? use.GenericTypeArguments[item] : null;
        }

        return declared();
    }

    /// <summary>
    /// Whether the property has a compiler-made backing field.
    /// </summary>
    static bool HasBackingField(PropertyInfo p) =>
        p.DeclaringType!.GetField("<" + p.Name + ">k__BackingField", Instance | BindingFlags.DeclaredOnly) is not null;

    /// <summary>
    /// How many base classes <paramref name="type"/> has.
    /// </summary>
    static int DepthOf(Type type)
    {
        int depth = 0;
        for (var t = type.BaseType; t is not null; t = t.BaseType) depth++;

        return depth;
    }

    #endregion

    #region Constructor

    /// <summary>
    /// The constructor with the most parameters that are all members (by name, ignoring case, and type); null when the type is a struct nothing
    /// better is found for, or has no such constructor and a parameterless one is wanted.
    /// </summary>
    ConstructorInfo? ChooseConstructor(List<Candidate> readable)
    {
        var best = _type.GetConstructors(Instance)
            .Where(c => !IsCopyConstructor(c) && c.GetParameters().All(p => MemberFor(readable, p) is not null))
            .OrderByDescending(c => c.GetParameters().Length)
            .ThenByDescending(c => c.IsPublic)
            .FirstOrDefault();

        if (best is not null && (best.GetParameters().Length > 0 || !_type.IsValueType)) return best;
        if (_type.IsValueType) return null;

        throw new WireException(_path + ": " + _type.Name + " has no constructor whose parameters are all its members and no parameterless one.");
    }

    /// <summary>
    /// Whether <paramref name="c"/> copies another of its type (a record's, which is not a way to make one from members).
    /// </summary>
    bool IsCopyConstructor(ConstructorInfo c) => c.GetParameters() is [{ } only] && only.ParameterType == _type;

    /// <summary>
    /// The member a constructor parameter is: the same name ignoring case, and the same type.
    /// </summary>
    static Candidate? MemberFor(List<Candidate> readable, ParameterInfo parameter) =>
        readable.FirstOrDefault(m => string.Equals(m.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) && m.Type == parameter.ParameterType);

    /// <summary>
    /// The members the constructor's parameters are, in the parameters' order.
    /// </summary>
    List<Candidate> BoundMembers(ConstructorInfo? constructor, List<Candidate> readable)
    {
        var bound = new List<Candidate>();
        foreach (var parameter in constructor?.GetParameters() ?? [])
        {
            var member = MemberFor(readable, parameter)!;
            if (member.Ignored) throw new WireException(_path + "." + member.Name + ": is a constructor parameter, so it cannot be ignored.");

            bound.Add(member);
        }

        return bound;
    }

    #endregion

    #region State the codec cannot reach

    /// <summary>
    /// Whether the get-only member <paramref name="m"/> is an array or a collection that can be added to, so the read fills the one the record made.
    /// </summary>
    bool FillsInPlace(Candidate m)
    {
        if (m.Info is not PropertyInfo) return false;
        if (m.Type.IsArray) return m.Type.GetArrayRank() == 1;
        if (m.Type.IsInterface) return IsMutableInterface(m.Type);

        return m.Type.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true
            && m.Type.GetInterfaces().Any(i => i.IsGenericType && IsMutableInterface(i));
    }

    /// <summary>
    /// Whether <paramref name="type"/> is one of the collection interfaces that can be added to.
    /// </summary>
    static bool IsMutableInterface(Type type)
    {
        if (!type.IsGenericType) return false;

        var definition = type.GetGenericTypeDefinition();
        return definition == typeof(ICollection<>) || definition == typeof(IList<>) || definition == typeof(ISet<>) || definition == typeof(IDictionary<,>);
    }

    /// <summary>
    /// Throws when the type has state that the members the codec writes do not reach: a get-only automatic property nothing sets, or a field
    /// that no member stands for.
    /// </summary>
    void CheckNothingIsLost(List<Candidate> readable, List<Candidate> rest, List<RecordMember> members)
    {
        foreach (var m in rest)
        {
            if (m.IsGetOnlyAuto && !members.Any(w => w.Name == m.Name))
                throw new WireException(_path + "." + m.Name + ": is a get-only property no constructor parameter sets; give it a setter or [WireIgnore].");
        }

        foreach (var field in HiddenFields())
        {
            if (!members.Any(w => Covers(w.Name, field)) && !readable.Any(r => r.Ignored && Covers(r.Name, field)))
                throw new WireException(HiddenFieldMessage(field));
        }
    }

    /// <summary>
    /// Whether the receiver derives <paramref name="member"/>, so the wire leaves it out: <see cref="WireIgnoreAttribute"/>, or on a field
    /// <see cref="NonSerializedAttribute"/> (a cache in Meitou.Data, which cannot see the former). The one test of it; never ask either attribute
    /// directly.
    /// </summary>
    static bool Derived(MemberInfo member) =>
        member.IsDefined(typeof(WireIgnoreAttribute), true) || member is FieldInfo && member.IsDefined(typeof(NonSerializedAttribute), false);

    /// <summary>
    /// The message for state in <paramref name="field"/> that no member reaches.
    /// </summary>
    string HiddenFieldMessage(FieldInfo field) =>
        _path + ": " + _type.Name + " keeps state in the field '" + field.Name + "' that no member reaches; [WireIgnore] it or write a codec.";

    /// <summary>
    /// The instance fields of the type and its base classes that are not public, not a property's compiler-made backing field and not
    /// <see cref="Derived"/>.
    /// </summary>
    IEnumerable<FieldInfo> HiddenFields()
    {
        for (var t = _type; t is not null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
        {
            foreach (var field in t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!field.Name.StartsWith('<') && !Derived(field)) yield return field;
            }
        }
    }

    /// <summary>
    /// Whether the member called <paramref name="member"/> stands for the field <paramref name="field"/>: the same name, ignoring case and a leading
    /// underscore.
    /// </summary>
    static bool Covers(string member, FieldInfo field) => string.Equals(member, field.Name.TrimStart('_'), StringComparison.OrdinalIgnoreCase);

    #endregion
}
