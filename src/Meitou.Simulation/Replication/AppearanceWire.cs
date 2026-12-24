using System.Linq.Expressions;
using Meitou.Data.Characters;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Writes a character look in a public or private appearance unit. A body shared with the loadout is sent once, in the loadout.
/// </summary>
internal static class AppearanceWire
{
    /// <summary>
    /// The full look, used when there is no shared body.
    /// </summary>
    static readonly WireCodec<CharacterAppearance> Full = WireCodecs.For<CharacterAppearance>();

    /// <summary>
    /// The look with its body restored from the loadout. An opaque custom codec takes the full path.
    /// </summary>
    static readonly WireCodec<CharacterAppearance>? WithoutBody = BuildWithoutBody();

    /// <summary>
    /// Writes a shared-body bit and then the record.
    /// </summary>
    public static void Write(WireWriter writer, CharacterAppearance look)
    {
        bool sharedBody = WithoutBody is not null && look.Body is not null && ReferenceEquals(look.Body, look.Loadout?.Appearance);
        writer.WriteBit(sharedBody);

        (sharedBody ? WithoutBody! : Full).Write(writer, look);
    }

    /// <summary>
    /// Reads the record after its shared-body bit.
    /// </summary>
    public static CharacterAppearance Read(WireReader reader)
    {
        if (!reader.ReadBit()) return Full.Read(reader);

        var codec = WithoutBody ?? throw new WireException("The shared body codec is unavailable.");
        return codec.Read(reader);
    }

    /// <summary>
    /// Compiles the full look's shape and member codecs with the body omitted and initialized from the decoded loadout instead.
    /// </summary>
    static WireCodec<CharacterAppearance>? BuildWithoutBody()
    {
        var type = typeof(CharacterAppearance);
        var shape = RecordShape.Of(type, null, type.Name);
        if (Full.Parts.Count != shape.Members.Count) return null;

        var body = shape.Members.Single(m => m.Name == nameof(CharacterAppearance.Body));
        var included = shape.Members
            .Zip(Full.Parts)
            .Where(pair => pair.First != body)
            .ToArray();
        var compact = new RecordShape
        {
            Type = type,
            Constructor = shape.Constructor,
            Members = included.Select(pair => pair.First).ToArray(),
        };

        var codec = new WireCodec<CharacterAppearance>();
        RecordCodecs.Build(codec, compact, included.Select(pair => pair.Second).ToArray(), locals => BindBody(body, locals));
        return codec;
    }

    /// <summary>
    /// Initializes the body using the already decoded loadout, in the same object initializer as the other members.
    /// </summary>
    static MemberAssignment BindBody(RecordMember body, IReadOnlyList<ParameterExpression> locals)
    {
        var loadout = locals.Single(v => v.Name == nameof(CharacterAppearance.Loadout));
        Func<Loadout?, AppearanceFile> getBody = SharedBodyOf;

        return Expression.Bind(body.Info, Expression.Invoke(Expression.Constant(getBody), loadout));
    }

    /// <summary>
    /// The loadout's body, which must be present in a record marked as sharing it.
    /// </summary>
    static AppearanceFile SharedBodyOf(Loadout? loadout) =>
        loadout?.Appearance ?? throw new WireException("A shared body requires a loadout appearance.");
}