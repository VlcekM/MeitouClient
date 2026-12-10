namespace Meitou.Simulation.Replication;

/// <summary>
/// How a collection member (a list, a set or a dictionary) is taken apart into elements and put together again, so a send can name the elements that
/// changed (<see cref="ElementList"/>) instead of the whole collection. A dictionary's element is a key and its value (a boxed
/// <see cref="KeyValuePair{TKey, TValue}"/>). The collection a replica makes is what the generic codec reads: an array for the list interfaces, a
/// <see cref="List{T}"/>, a <see cref="HashSet{T}"/> or a <see cref="Dictionary{TKey, TValue}"/>.
/// </summary>
internal abstract class ElementShape
{
    #region Finding the shape

    /// <summary>
    /// The shape of <paramref name="type"/> when it is a collection that can be split into elements; null otherwise (bytes, or a collection class that
    /// is made by adding).
    /// </summary>
    public static ElementShape? Of(Type type)
    {
        var shape = WireSequences.ShapeOf(type);
        if (shape is null || shape.Kind is SequenceKind.Bytes or SequenceKind.Added or SequenceKind.AddedDictionary) return null;

        if (shape.Kind == SequenceKind.Dictionary)
            return (ElementShape)Activator.CreateInstance(typeof(DictionaryShape<,>).MakeGenericType(shape.Element, shape.Value!))!;

        return (ElementShape)Activator.CreateInstance(typeof(ListShape<>).MakeGenericType(shape.Element), shape.Kind)!;
    }

    #endregion

    #region What a shape does

    /// <summary>
    /// Whether an element is a reference that is the same object while it did not change (a class): such an element need not be encoded again.
    /// </summary>
    public abstract bool IdentifiesElements { get; }

    /// <summary>
    /// The elements of <paramref name="collection"/> in order (none for null).
    /// </summary>
    public abstract IReadOnlyList<object> Split(object? collection);

    /// <summary>
    /// Writes one element.
    /// </summary>
    public abstract void Write(WireWriter w, object element);

    /// <summary>
    /// Reads one element.
    /// </summary>
    public abstract object Read(WireReader r);

    /// <summary>
    /// The collection the elements make.
    /// </summary>
    public abstract object Assemble(object[] elements);

    #endregion

    #region Lists, sets and arrays

    /// <summary>
    /// A shape of a list, array, set or list interface of <typeparamref name="TElem"/>.
    /// </summary>
    sealed class ListShape<TElem>(SequenceKind kind) : ElementShape
    {
        /// <summary>
        /// The element's codec.
        /// </summary>
        readonly WireCodec<TElem> _codec = WireCodecs.For<TElem>();

        /// <inheritdoc/>
        public override bool IdentifiesElements => !typeof(TElem).IsValueType;

        /// <inheritdoc/>
        public override IReadOnlyList<object> Split(object? collection)
        {
            if (collection is not IEnumerable<TElem> items) return [];

            var list = new List<object>(items.TryGetNonEnumeratedCount(out int count) ? count : 4);
            foreach (var item in items) list.Add(item!);

            return list;
        }

        /// <inheritdoc/>
        public override void Write(WireWriter w, object element) => _codec.Write(w, (TElem)element);

        /// <inheritdoc/>
        public override object Read(WireReader r) => _codec.Read(r)!;

        /// <inheritdoc/>
        public override object Assemble(object[] elements)
        {
            if (kind == SequenceKind.Set) return new HashSet<TElem>(elements.Select(static e => (TElem)e));

            var typed = new TElem[elements.Length];
            for (int i = 0; i < typed.Length; i++) typed[i] = (TElem)elements[i];

            return kind == SequenceKind.List ? new List<TElem>(typed) : typed;
        }
    }

    #endregion

    #region Dictionaries

    /// <summary>
    /// A shape of a dictionary or dictionary interface.
    /// </summary>
    sealed class DictionaryShape<TKey, TValue> : ElementShape where TKey : notnull
    {
        /// <summary>
        /// The key's codec.
        /// </summary>
        readonly WireCodec<TKey> _key = WireCodecs.For<TKey>();

        /// <summary>
        /// The value's codec.
        /// </summary>
        readonly WireCodec<TValue> _value = WireCodecs.For<TValue>();

        /// <inheritdoc/>
        public override bool IdentifiesElements => false;

        /// <inheritdoc/>
        public override IReadOnlyList<object> Split(object? collection)
        {
            if (collection is not IEnumerable<KeyValuePair<TKey, TValue>> pairs) return [];

            var list = new List<object>(pairs.TryGetNonEnumeratedCount(out int count) ? count : 4);
            foreach (var pair in pairs) list.Add(pair);

            return list;
        }

        /// <inheritdoc/>
        public override void Write(WireWriter w, object element)
        {
            var pair = (KeyValuePair<TKey, TValue>)element;
            _key.Write(w, pair.Key);
            _value.Write(w, pair.Value);
        }

        /// <inheritdoc/>
        public override object Read(WireReader r) => new KeyValuePair<TKey, TValue>(_key.Read(r), _value.Read(r));

        /// <inheritdoc/>
        public override object Assemble(object[] elements)
        {
            var items = new Dictionary<TKey, TValue>(elements.Length);
            foreach (var element in elements) items[((KeyValuePair<TKey, TValue>)element).Key] = ((KeyValuePair<TKey, TValue>)element).Value;

            return items;
        }
    }

    #endregion
}
