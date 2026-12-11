using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What a collection type is to the codec: how it is read back and what it is made of.
/// </summary>
internal enum SequenceKind
{
    /// <summary>
    /// A byte array: a count and the bytes.
    /// </summary>
    Bytes,
    /// <summary>
    /// An array, or an interface a list is read as (an array answers every one of them): a count and the elements.
    /// </summary>
    Array,
    /// <summary>
    /// An <see cref="ImmutableArray{T}"/>: a count and the elements, as an array (a default one is written empty).
    /// </summary>
    ImmutableArray,
    /// <summary>
    /// A <see cref="List{T}"/>.
    /// </summary>
    List,
    /// <summary>
    /// A set (an interface, or a <see cref="HashSet{T}"/>): read as a hash set.
    /// </summary>
    Set,
    /// <summary>
    /// A collection class of the BCL read by making one and adding to it.
    /// </summary>
    Added,
    /// <summary>
    /// A dictionary (an interface, or a <see cref="Dictionary{TKey, TValue}"/>): a count and each key and value; read as a dictionary.
    /// </summary>
    Dictionary,
    /// <summary>
    /// A dictionary class of the BCL (an ordered one) read by making one and setting each key.
    /// </summary>
    AddedDictionary
}

/// <summary>
/// A collection type's kind and element types (the value type is null but for dictionaries).
/// </summary>
internal sealed record SequenceShape(SequenceKind Kind, Type Element, Type? Value = null);

/// <summary>
/// The codecs of collections: arrays, lists, sets and dictionaries are a count (a varint) and their elements, in order; a dictionary's element is its
/// key and its value. Reading allocates once, after the count was checked against the bytes that are left.
/// </summary>
internal static class WireSequences
{
    #region Shapes

    /// <summary>
    /// The interfaces a read answers with an array.
    /// </summary>
    static readonly HashSet<Type> ArrayInterfaces =
    [
        typeof(IReadOnlyList<>), typeof(IReadOnlyCollection<>), typeof(IEnumerable<>), typeof(IList<>), typeof(ICollection<>)
    ];

    /// <summary>
    /// The shape of <paramref name="type"/> when it is a collection the codec knows; null otherwise.
    /// </summary>
    public static SequenceShape? ShapeOf(Type type)
    {
        if (type == typeof(byte[])) return new SequenceShape(SequenceKind.Bytes, typeof(byte));
        if (type.IsArray) return type.GetArrayRank() == 1 ? new SequenceShape(SequenceKind.Array, type.GetElementType()!) : null;
        if (!type.IsGenericType) return null;

        return type.IsInterface ? InterfaceShape(type) : ClassShape(type);
    }

    /// <summary>
    /// The shape of the generic interface <paramref name="type"/>.
    /// </summary>
    static SequenceShape? InterfaceShape(Type type)
    {
        var definition = type.GetGenericTypeDefinition();
        var args = type.GetGenericArguments();
        if (ArrayInterfaces.Contains(definition)) return new SequenceShape(SequenceKind.Array, args[0]);
        if (definition == typeof(ISet<>) || definition == typeof(IReadOnlySet<>)) return new SequenceShape(SequenceKind.Set, args[0]);
        if (definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>))
            return new SequenceShape(SequenceKind.Dictionary, args[0], args[1]);

        return null;
    }

    /// <summary>
    /// The shape of the generic class or struct <paramref name="type"/>: the common ones, and the collections of System.Collections made by adding.
    /// </summary>
    static SequenceShape? ClassShape(Type type)
    {
        var definition = type.GetGenericTypeDefinition();
        var args = type.GetGenericArguments();
        if (definition == typeof(List<>)) return new SequenceShape(SequenceKind.List, args[0]);
        if (definition == typeof(ImmutableArray<>)) return new SequenceShape(SequenceKind.ImmutableArray, args[0]);
        if (definition == typeof(HashSet<>)) return new SequenceShape(SequenceKind.Set, args[0]);
        if (definition == typeof(Dictionary<,>)) return new SequenceShape(SequenceKind.Dictionary, args[0], args[1]);
        if (type.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) != true || type.GetConstructor(Type.EmptyTypes) is null) return null;

        return AddedShape(type);
    }

    /// <summary>
    /// The shape of a collection class of System.Collections by what it implements: a dictionary, a set or a collection (<see cref="ICollection{T}"/>).
    /// </summary>
    static SequenceShape? AddedShape(Type type)
    {
        var interfaces = type.GetInterfaces().Where(i => i.IsGenericType).ToList();
        if (Implemented(interfaces, typeof(IDictionary<,>)) is { } dictionary)
            return new SequenceShape(SequenceKind.AddedDictionary, dictionary.GetGenericArguments()[0], dictionary.GetGenericArguments()[1]);

        if (Implemented(interfaces, typeof(ICollection<>)) is { } collection)
            return new SequenceShape(SequenceKind.Added, collection.GetGenericArguments()[0]);

        return null;
    }

    /// <summary>
    /// The one of <paramref name="interfaces"/> that is a closed form of <paramref name="definition"/>; null for none.
    /// </summary>
    static Type? Implemented(List<Type> interfaces, Type definition) => interfaces.FirstOrDefault(i => i.GetGenericTypeDefinition() == definition);

    #endregion

    #region Building

    /// <summary>
    /// Gives <paramref name="shell"/> the code of a collection of <paramref name="shape"/>, its elements (and a dictionary's values) written by
    /// <paramref name="element"/> and <paramref name="value"/>.
    /// </summary>
    public static void Build(WireCodec shell, SequenceShape shape, WireCodec element, WireCodec? value)
    {
        string name = shape.Kind switch
        {
            SequenceKind.Bytes => nameof(BuildBytes),
            SequenceKind.Dictionary or SequenceKind.AddedDictionary => nameof(BuildDictionary),
            SequenceKind.Array => nameof(BuildArray),
            SequenceKind.ImmutableArray => nameof(BuildImmutableArray),
            _ => nameof(BuildCollection)
        };

        var method = typeof(WireSequences).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;
        Type[] arguments = shape.Kind switch
        {
            SequenceKind.Bytes => [],
            SequenceKind.Dictionary or SequenceKind.AddedDictionary => [shell.Type, element.Type, value!.Type],
            SequenceKind.ImmutableArray => [element.Type],
            _ => [shell.Type, element.Type]
        };

        var made = arguments.Length == 0 ? method : method.MakeGenericMethod(arguments);
        object?[] values = shape.Kind switch
        {
            SequenceKind.Bytes => [shell],
            SequenceKind.Dictionary or SequenceKind.AddedDictionary => [shell, element, value, shape.Kind],
            SequenceKind.ImmutableArray => [shell, element],
            _ => [shell, element, shape.Kind]
        };
        made.Invoke(null, values);
    }

    /// <summary>
    /// A byte array: a count and the bytes in one copy.
    /// </summary>
    static void BuildBytes(WireCodec<byte[]> shell)
    {
        void Write(WireWriter w, byte[] bytes)
        {
            w.WriteVarUInt((ulong)(bytes?.Length ?? 0));
            if (bytes is not null) w.WriteBytes(bytes);
        }

        byte[] Read(WireReader r) => r.ReadBytes(r.ReadCount(8)).ToArray();

        shell.Build(Write, Read, 8, "bytes", []);
    }

    /// <summary>
    /// An array, or an interface answered by one.
    /// </summary>
    static void BuildArray<TColl, TElem>(WireCodec<TColl> shell, WireCodec<TElem> element, SequenceKind kind)
    {
        void Write(WireWriter w, TColl items) => WriteItems(w, (IEnumerable<TElem>?)(object?)items, element);

        TColl Read(WireReader r) => (TColl)(object)ReadArray(r, element);

        shell.Build(Write, Read, 8, "[" + element.Label + "]", [element]);
    }

    /// <summary>
    /// An immutable array: written as an array (a default one as empty), read back over the array without a copy.
    /// </summary>
    static void BuildImmutableArray<TElem>(WireCodec<ImmutableArray<TElem>> shell, WireCodec<TElem> element)
    {
        void Write(WireWriter w, ImmutableArray<TElem> items)
        {
            var array = items.IsDefault ? null : ImmutableCollectionsMarshal.AsArray(items);
            WriteItems(w, array, element);
        }

        ImmutableArray<TElem> Read(WireReader r) => ImmutableCollectionsMarshal.AsImmutableArray(ReadArray(r, element));

        shell.Build(Write, Read, 8, "[" + element.Label + "]", [element]);
    }

    /// <summary>
    /// A list, a set, or a collection class made by adding.
    /// </summary>
    static void BuildCollection<TColl, TElem>(WireCodec<TColl> shell, WireCodec<TElem> element, SequenceKind kind)
    {
        void Write(WireWriter w, TColl items) => WriteItems(w, (IEnumerable<TElem>?)(object?)items, element);

        TColl Read(WireReader r)
        {
            int count = r.ReadCount(element.MinBits);
            var items = kind switch
            {
                SequenceKind.List => new List<TElem>(count),
                SequenceKind.Set => new HashSet<TElem>(count),
                _ => (ICollection<TElem>)Activator.CreateInstance(typeof(TColl))!
            };
            for (int k = 0; k < count; k++) items.Add(element.Read(r));

            return (TColl)(object)items;
        }

        shell.Build(Write, Read, 8, "{" + element.Label + "}", [element]);
    }

    /// <summary>
    /// A dictionary: each key and value in turn.
    /// </summary>
    static void BuildDictionary<TColl, TKey, TValue>(WireCodec<TColl> shell, WireCodec<TKey> key, WireCodec<TValue> value, SequenceKind kind)
        where TKey : notnull
    {
        void Write(WireWriter w, TColl items) => WritePairs(w, (IEnumerable<KeyValuePair<TKey, TValue>>?)(object?)items, key, value);

        TColl Read(WireReader r)
        {
            int count = r.ReadCount(key.MinBits + value.MinBits);
            var items = kind == SequenceKind.Dictionary
                ? new Dictionary<TKey, TValue>(count)
                : (IDictionary<TKey, TValue>)Activator.CreateInstance(typeof(TColl))!;
            for (int k = 0; k < count; k++) items[key.Read(r)] = value.Read(r);

            return (TColl)(object)items;
        }

        shell.Build(Write, Read, 8, "{" + key.Label + ":" + value.Label + "}", [key, value]);
    }

    #endregion

    #region Writing and reading

    /// <summary>
    /// Writes a count (0 for null) and the elements of <paramref name="items"/>; the common shapes are walked without an enumerator.
    /// </summary>
    static void WriteItems<TElem>(WireWriter w, IEnumerable<TElem>? items, WireCodec<TElem> element)
    {
        switch (items)
        {
            case null:
                w.WriteVarUInt(0);
                break;
            case TElem[] array:
                WriteSpan(w, array, element);
                break;
            case List<TElem> list:
                WriteSpan(w, CollectionsMarshal.AsSpan(list), element);
                break;
            case IReadOnlyList<TElem> readOnly:
                WriteIndexed(w, readOnly, element);
                break;
            default:
                WriteEnumerated(w, items, element);
                break;
        }
    }

    /// <summary>
    /// Writes the elements of <paramref name="span"/> after their count.
    /// </summary>
    static void WriteSpan<TElem>(WireWriter w, ReadOnlySpan<TElem> span, WireCodec<TElem> element)
    {
        w.WriteVarUInt((ulong)span.Length);
        for (int k = 0; k < span.Length; k++) element.Write(w, span[k]);
    }

    /// <summary>
    /// Writes the elements of <paramref name="list"/> by index after their count.
    /// </summary>
    static void WriteIndexed<TElem>(WireWriter w, IReadOnlyList<TElem> list, WireCodec<TElem> element)
    {
        int count = list.Count;
        w.WriteVarUInt((ulong)count);
        for (int k = 0; k < count; k++) element.Write(w, list[k]);
    }

    /// <summary>
    /// Writes <paramref name="items"/> after their count (counted first, or copied when it has none).
    /// </summary>
    static void WriteEnumerated<TElem>(WireWriter w, IEnumerable<TElem> items, WireCodec<TElem> element)
    {
        if (!items.TryGetNonEnumeratedCount(out int count))
        {
            WriteSpan(w, items.ToArray(), element);
            return;
        }

        w.WriteVarUInt((ulong)count);
        foreach (var item in items) element.Write(w, item);
    }

    /// <summary>
    /// Writes a count (0 for null) and each key and value of <paramref name="pairs"/>.
    /// </summary>
    static void WritePairs<TKey, TValue>(WireWriter w, IEnumerable<KeyValuePair<TKey, TValue>>? pairs, WireCodec<TKey> key, WireCodec<TValue> value)
    {
        if (pairs is null)
        {
            w.WriteVarUInt(0);
            return;
        }

        var all = pairs as IReadOnlyCollection<KeyValuePair<TKey, TValue>> ?? pairs.ToList();
        w.WriteVarUInt((ulong)all.Count);
        foreach (var pair in all)
        {
            key.Write(w, pair.Key);
            value.Write(w, pair.Value);
        }
    }

    /// <summary>
    /// Reads a count and that many elements into an array (the shared empty one for none).
    /// </summary>
    static TElem[] ReadArray<TElem>(WireReader r, WireCodec<TElem> element)
    {
        int count = r.ReadCount(element.MinBits);
        if (count == 0) return [];

        var array = new TElem[count];
        for (int k = 0; k < array.Length; k++) array[k] = element.Read(r);

        return array;
    }

    #endregion
}
