using System.Linq.Expressions;

namespace Meitou.Simulation.Replication;

/// <summary>
/// How one type is written to the wire and read back, without the type parameter: what the builders compose codecs from. Made once per type by
/// <see cref="WireCodecs"/> and kept; never made by hand.
/// </summary>
public abstract class WireCodec
{
    /// <summary>
    /// The type the codec writes.
    /// </summary>
    public Type Type { get; }

    /// <summary>
    /// The fewest bits one value takes on the wire (what a reader checks a count against).
    /// </summary>
    public int MinBits { get; private protected set; } = 8;

    /// <summary>
    /// A one-line description of the layout (the types of its members, in wire order): what the schema hash is made of.
    /// </summary>
    public string Description { get; private protected set; } = "";

    /// <summary>
    /// The codecs of the types this one is made of.
    /// </summary>
    public IReadOnlyList<WireCodec> Parts { get; private protected set; } = [];

    /// <summary>
    /// Whether the codec is of a type of its own (a record, a custom or a polymorphic one): the layouts of the codecs made of it name it by its
    /// type instead of spelling it out.
    /// </summary>
    public bool IsNamed { get; internal set; }

    /// <summary>
    /// What the layouts of the codecs made of this one call it: its type's name when it is named, else its layout.
    /// </summary>
    public string Label => IsNamed ? Type.Name : Description;

    /// <summary>
    /// How to write a value straight into a record's code (writer, value: a statement), null when the codec is called through its delegate.
    /// </summary>
    internal Func<Expression, Expression, Expression>? InlineWrite { get; set; }

    /// <summary>
    /// How to read a value straight into a record's code (reader: the value), null when the codec is called through its delegate.
    /// </summary>
    internal Func<Expression, Expression>? InlineRead { get; set; }

    /// <summary>
    /// A codec for <paramref name="type"/> that is not built yet.
    /// </summary>
    private protected WireCodec(Type type) => Type = type;

    /// <summary>
    /// Gives the codec its code: the writing and the reading delegate (<c>Action&lt;WireWriter, T&gt;</c> and <c>Func&lt;WireReader, T&gt;</c>), the
    /// least bits a value takes, and what it is made of.
    /// </summary>
    internal abstract void Build(Delegate write, Delegate read, int minBits, string description, IReadOnlyList<WireCodec> parts);

    /// <summary>
    /// An empty codec for <paramref name="type"/>, to be given its code by <see cref="Build"/>: a type that contains itself finds its own codec
    /// here while it is still being built.
    /// </summary>
    internal static WireCodec Shell(Type type) =>
        (WireCodec)Activator.CreateInstance(typeof(WireCodec<>).MakeGenericType(type), nonPublic: true)!;
}

/// <summary>
/// The codec of <typeparamref name="T"/>: <see cref="Write"/> and <see cref="Read"/>, compiled once (docs/replication.md "Generic record codec").
/// Both are safe to call from any thread.
/// </summary>
public sealed class WireCodec<T> : WireCodec
{
    /// <summary>
    /// The writing code (until it is built, one that throws).
    /// </summary>
    Action<WireWriter, T> _write = static (_, _) => throw new WireException("The codec of " + typeof(T) + " is not built.");

    /// <summary>
    /// The reading code (until it is built, one that throws).
    /// </summary>
    Func<WireReader, T> _read = static _ => throw new WireException("The codec of " + typeof(T) + " is not built.");

    /// <summary>
    /// An empty codec, to be given its code by <see cref="Build"/>.
    /// </summary>
    internal WireCodec() : base(typeof(T))
    {
    }

    /// <summary>
    /// Writes <paramref name="value"/>.
    /// </summary>
    public void Write(WireWriter writer, T value) => _write(writer, value);

    /// <summary>
    /// Reads a value <see cref="Write"/> wrote; throws <see cref="WireException"/> for bytes that are not one.
    /// </summary>
    public T Read(WireReader reader) => _read(reader);

    /// <summary>
    /// Gives the codec its code (see <see cref="WireCodec.Build"/>).
    /// </summary>
    internal override void Build(Delegate write, Delegate read, int minBits, string description, IReadOnlyList<WireCodec> parts) =>
        Build((Action<WireWriter, T>)write, (Func<WireReader, T>)read, minBits, description, parts);

    /// <summary>
    /// Gives the codec its code, typed.
    /// </summary>
    internal void Build(Action<WireWriter, T> write, Func<WireReader, T> read, int minBits, string description, IReadOnlyList<WireCodec> parts)
    {
        _write = write;
        _read = read;
        MinBits = minBits;
        Description = description;
        Parts = parts;
    }
}
