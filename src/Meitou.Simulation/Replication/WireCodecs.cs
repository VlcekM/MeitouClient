using System.Collections.Concurrent;
using System.Reflection;
using System.Text;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What a codec is looked up by: the type and its quantisation, whether it is the form of a class that may be null, and which of the references in
/// it are never null (<see cref="NotNullIn"/>), all that its bytes depend on. Without the last, the first use of a type in a process would decide
/// for every later one, and two machines could write different bytes (#4189).
/// </summary>
internal readonly record struct CodecKey(Type Type, WireHint Hint, bool NullableReference, string NotNull = "")
{
    /// <summary>
    /// The references in <paramref name="type"/> its <paramref name="use"/> says are never null: <c>!</c> for one, <c>?</c> for any other place, in
    /// the order of its element or generic arguments and what they hold, without the <c>?</c> at the end. Of the type itself only a string counts:
    /// for another reference the member or the wrapper round it writes whether it is there. Empty when nothing is known of the use.
    /// </summary>
    public static string NotNullIn(Type type, NullabilityInfo? use)
    {
        if (use is null) return "";
        if (type == typeof(string)) return use.ReadState == NullabilityState.NotNull ? "!" : "";
        if (use.ElementType is null && use.GenericTypeArguments.Length == 0) return "";

        var marks = new StringBuilder();
        AddParts(marks, use);
        return marks.ToString().TrimEnd('?');
    }

    /// <summary>
    /// Adds the marks of what <paramref name="use"/>'s type is made of (<see cref="NotNullIn"/>).
    /// </summary>
    static void AddParts(StringBuilder marks, NullabilityInfo use)
    {
        if (use.ElementType is { } element) Add(marks, element);
        foreach (var argument in use.GenericTypeArguments) Add(marks, argument);
    }

    /// <summary>
    /// Adds the mark of <paramref name="part"/> and of what it is made of.
    /// </summary>
    static void Add(StringBuilder marks, NullabilityInfo part)
    {
        marks.Append(!part.Type.IsValueType && part.ReadState == NullabilityState.NotNull ? '!' : '?');
        AddParts(marks, part);
    }
}

/// <summary>
/// The generic codec (docs/replication.md "Generic record codec"): <see cref="For{T}"/> gives the codec of any type made of primitives, enums, strings,
/// vectors, character ids, nullables, collections, tuples, records, classes and structs (members by the rules of <see cref="RecordShape"/>) and the
/// abstract types registered with <see cref="RegisterPolymorphic"/>. A codec is built once, by reflection into compiled delegates, and kept; a type
/// it cannot handle fails then, naming the member, never when a value is sent. Thread-safe.
/// </summary>
public static class WireCodecs
{
    #region Registry

    /// <summary>
    /// Serialises builds (the builder keeps its unfinished codecs to itself until a build succeeds).
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// The codecs built, by key.
    /// </summary>
    static readonly ConcurrentDictionary<CodecKey, WireCodec> Built = new();

    /// <summary>
    /// The codecs written by hand, by type.
    /// </summary>
    static readonly ConcurrentDictionary<Type, WireCodec> Customs = new();

    /// <summary>
    /// The derived types of the registered abstract types, by base type.
    /// </summary>
    static readonly Dictionary<Type, IReadOnlyList<KeyValuePair<int, Type>>> Polymorphics = [];

    /// <summary>
    /// Registers the types that have a codec written by hand.
    /// </summary>
    static WireCodecs() => HandWrittenCodecs.Register();

    /// <summary>
    /// The codec of <typeparamref name="T"/>; throws <see cref="WireException"/> (naming the member) for a type it cannot be built for.
    /// </summary>
    public static WireCodec<T> For<T>() => (WireCodec<T>)For(typeof(T));

    /// <summary>
    /// The codec of <paramref name="type"/> (see <see cref="For{T}"/>).
    /// </summary>
    public static WireCodec For(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (Built.TryGetValue(new CodecKey(type, WireHint.None, false), out var built)) return built;
        if (CustomOf(type) is { } custom) return custom;

        lock (Gate)
        {
            var builder = new WireCodecBuilder();
            var codec = builder.Resolve(type, WireHint.None, null, type.Name);
            foreach (var (key, made) in builder.Made) Built[key] = made;

            return codec;
        }
    }

    /// <summary>
    /// Registers the codec of <typeparamref name="T"/> written by hand (<paramref name="minBits"/> is the least bits a value takes). Before any
    /// codec that holds a <typeparamref name="T"/> is built.
    /// </summary>
    public static void Register<T>(Action<WireWriter, T> write, Func<WireReader, T> read, int minBits = 8)
    {
        lock (Gate)
        {
            if (Customs.ContainsKey(typeof(T)) || Built.Keys.Any(k => k.Type == typeof(T)))
                throw new InvalidOperationException("The codec of " + typeof(T) + " is made already.");

            var codec = new WireCodec<T>();
            codec.Build(write, read, minBits, typeof(T).Name, []);
            codec.IsNamed = true;
            Customs[typeof(T)] = codec;
        }
    }

    /// <summary>
    /// Registers the types an abstract type (or interface) <paramref name="baseType"/> is written as: each concrete derived type with its key (a
    /// number the wire format keeps for good). Before any codec that holds a <paramref name="baseType"/> is built.
    /// </summary>
    public static void RegisterPolymorphic(Type baseType, IReadOnlyList<KeyValuePair<int, Type>> derived)
    {
        ArgumentNullException.ThrowIfNull(baseType);
        ArgumentNullException.ThrowIfNull(derived);
        CheckDerived(baseType, derived);

        lock (Gate)
        {
            if (Polymorphics.ContainsKey(baseType) || Built.Keys.Any(k => k.Type == baseType))
                throw new InvalidOperationException("The codec of " + baseType + " is made already.");

            Polymorphics.Add(baseType, derived.ToArray());
        }
    }

    /// <summary>
    /// Throws when a key is taken twice or a type is not a concrete type derived from <paramref name="baseType"/>.
    /// </summary>
    static void CheckDerived(Type baseType, IReadOnlyList<KeyValuePair<int, Type>> derived)
    {
        var keys = new HashSet<int>();
        var types = new HashSet<Type>();
        foreach (var (key, type) in derived)
        {
            if (key < 0 || !keys.Add(key)) throw new ArgumentException("The key " + key + " is not a unique non-negative number.", nameof(derived));
            if (!types.Add(type)) throw new ArgumentException(type + " is registered twice.", nameof(derived));
            if (type.IsAbstract || type.IsInterface || !baseType.IsAssignableFrom(type) || type.ContainsGenericParameters)
                throw new ArgumentException(type + " is not a concrete type derived from " + baseType + ".", nameof(derived));
        }
    }

    /// <summary>
    /// A built codec of <paramref name="key"/>, if there is one.
    /// </summary>
    internal static bool TryGetBuilt(CodecKey key, out WireCodec codec) => Built.TryGetValue(key, out codec!);

    /// <summary>
    /// The codec written by hand for <paramref name="type"/>; null for none.
    /// </summary>
    internal static WireCodec? CustomOf(Type type) => Customs.GetValueOrDefault(type);

    /// <summary>
    /// The derived types registered for <paramref name="type"/>; null when it is not a registered base.
    /// </summary>
    internal static IReadOnlyList<KeyValuePair<int, Type>>? PolymorphicOf(Type type) => Polymorphics.GetValueOrDefault(type);

    #endregion
}
