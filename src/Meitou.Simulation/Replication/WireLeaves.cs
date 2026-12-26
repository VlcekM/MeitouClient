using System.Linq.Expressions;
using System.Numerics;

namespace Meitou.Simulation.Replication;

/// <summary>
/// How a leaf type (a number, a string, a vector, an enum, a character id) is written and read, as code to put into a record's: the least bits it
/// takes, a word for the layout, and the two expressions.
/// </summary>
/// <param name="MinBits">The fewest bits one value takes.</param>
/// <param name="Description">A word for the layout (<see cref="WireCodec.Description"/>).</param>
/// <param name="Write">The statement writing a value (writer, a variable of the type).</param>
/// <param name="Read">The expression reading a value (reader).</param>
internal sealed record WireLeaf(int MinBits, string Description, Func<Expression, Expression, Expression> Write, Func<Expression, Expression> Read);

/// <summary>
/// The leaf types of the wire format and their quantised forms (<see cref="WireHint"/>).
/// </summary>
internal static class WireLeaves
{
    #region Plain leaves

    /// <summary>
    /// The leaves that need no hint, by type.
    /// </summary>
    static readonly Dictionary<Type, WireLeaf> Plain = new()
    {
        [typeof(bool)] = Direct(1, "bit", "WriteBit", "ReadBit"),
        [typeof(byte)] = Direct(8, "u8", "WriteByte", "ReadByte"),
        [typeof(float)] = Direct(32, "f32", "WriteFloat", "ReadFloat"),
        [typeof(double)] = Direct(64, "f64", "WriteDouble", "ReadDouble"),
        [typeof(Half)] = Direct(16, "f16", "WriteHalf", "ReadHalf"),
        [typeof(string)] = Direct(8, "string", "WriteInterned", "ReadInterned"),
        [typeof(Vector2)] = Direct(64, "v2", "WriteVector2", "ReadVector2"),
        [typeof(Vector3)] = Direct(96, "v3", "WriteVector3", "ReadVector3"),
        [typeof(Vector4)] = Direct(128, "v4", "WriteVector4", "ReadVector4"),
        [typeof(Quaternion)] = Direct(128, "q4", "WriteQuaternion", "ReadQuaternion"),
        [typeof(Matrix4x4)] = Direct(512, "m16", "WriteMatrix4x4", "ReadMatrix4x4"),
        [typeof(Guid)] = Direct(128, "guid", "WriteGuid", "ReadGuid"),
        [typeof(CharacterId)] = Direct(16, "charid", "WriteCharacterId", "ReadCharacterId"),
        [typeof(sbyte)] = Converted(typeof(sbyte), typeof(byte), "i8", "WriteByte", "ReadByte"),
        [typeof(short)] = Converted(typeof(short), typeof(long), "i16", "WriteVarInt", "ReadVarInt"),
        [typeof(int)] = Converted(typeof(int), typeof(long), "i32", "WriteVarInt", "ReadVarInt"),
        [typeof(long)] = Converted(typeof(long), typeof(long), "i64", "WriteVarInt", "ReadVarInt"),
        [typeof(ushort)] = Converted(typeof(ushort), typeof(ulong), "u16", "WriteVarUInt", "ReadVarUInt"),
        [typeof(uint)] = Converted(typeof(uint), typeof(ulong), "u32", "WriteVarUInt", "ReadVarUInt"),
        [typeof(ulong)] = Converted(typeof(ulong), typeof(ulong), "u64", "WriteVarUInt", "ReadVarUInt"),
        [typeof(char)] = Converted(typeof(char), typeof(ulong), "char", "WriteVarUInt", "ReadVarUInt")
    };

    /// <summary>
    /// A string that the type says is never null: a strict reader refuses a null.
    /// </summary>
    static readonly WireLeaf StrictString = Direct(8, "string!", "WriteInterned", "ReadInternedNotNull");

    /// <summary>
    /// The leaf for <paramref name="type"/> written as it is: <paramref name="write"/> and <paramref name="read"/> name the writer's and the reader's
    /// methods.
    /// </summary>
    static WireLeaf Direct(int minBits, string description, string write, string read) =>
        new(minBits, description, (w, v) => Call(w, write, v), r => Call(r, read));

    /// <summary>
    /// The leaf for a number of <paramref name="type"/> that goes through <paramref name="wire"/> (the type of the writer's and the reader's method).
    /// </summary>
    static WireLeaf Converted(Type type, Type wire, string description, string write, string read) =>
        new(8, description, (w, v) => Call(w, write, Expression.Convert(v, wire)), r => Expression.Convert(Call(r, read), type));

    /// <summary>
    /// The leaf for the enum <paramref name="type"/>: its number, as the numbers of its underlying type are.
    /// </summary>
    static WireLeaf Enum(Type type)
    {
        var underlying = System.Enum.GetUnderlyingType(type);
        bool signed = underlying == typeof(sbyte) || underlying == typeof(short) || underlying == typeof(int) || underlying == typeof(long);
        var wire = signed ? typeof(long) : typeof(ulong);
        string write = signed ? "WriteVarInt" : "WriteVarUInt";
        string read = signed ? "ReadVarInt" : "ReadVarUInt";

        return new WireLeaf(8, "enum:" + underlying.Name,
            (w, v) => Call(w, write, Expression.Convert(Expression.Convert(v, underlying), wire)),
            r => Expression.Call(typeof(WireEnums).GetMethod(nameof(WireEnums.Checked))!.MakeGenericMethod(type),
                Expression.Convert(Expression.Convert(Call(r, read), underlying), type), r));
    }

    #endregion

    #region Lookup

    /// <summary>
    /// The leaf of <paramref name="type"/> with <paramref name="hint"/> (<paramref name="notNull"/>: a string the type says is never null); null when
    /// the type is not a leaf. Throws when the hint does not fit the
    /// type or its numbers are wrong, naming <paramref name="path"/>.
    /// </summary>
    public static WireLeaf? Of(Type type, WireHint hint, string path, bool notNull = false)
    {
        if (hint.Kind != WireHintKind.None) return Hinted(type, hint, path);
        if (type == typeof(string) && notNull) return StrictString;

        if (type.IsEnum) return Enum(type);

        return Plain.GetValueOrDefault(type);
    }

    /// <summary>
    /// Whether <paramref name="type"/> is a leaf.
    /// </summary>
    public static bool IsLeaf(Type type) => type.IsEnum || Plain.ContainsKey(type);

    #endregion

    #region Quantised leaves

    /// <summary>
    /// The quantised leaf <paramref name="hint"/> asks of <paramref name="type"/>.
    /// </summary>
    static WireLeaf Hinted(Type type, WireHint hint, string path)
    {
        Check(hint, path);
        return hint.Kind switch
        {
            WireHintKind.Quantised => Quantised(type, hint, path),
            WireHintKind.Position when type == typeof(Vector3) => Direct(68, "position", "WritePosition", "ReadPosition"),
            WireHintKind.Yaw when type == typeof(float) => Yaw(hint.Bits),
            WireHintKind.Rotation when type == typeof(Quaternion) => Rotation(hint.Bits),
            _ => throw new WireException(path + ": the " + hint.Kind + " attribute does not apply to " + type.Name + ".")
        };
    }

    /// <summary>
    /// Throws when the numbers of <paramref name="hint"/> cannot be used.
    /// </summary>
    static void Check(WireHint hint, string path)
    {
        bool bitsFit = hint.Kind switch
        {
            WireHintKind.Rotation => hint.Bits is >= WireQuantisation.MinRotationBits and <= WireQuantisation.MaxRotationBits,
            WireHintKind.Quantised or WireHintKind.Yaw => hint.Bits is >= 1 and <= 32,
            _ => true
        };
        if (!bitsFit) throw new WireException(path + ": " + hint.Bits + " bits is not a width the " + hint.Kind + " attribute can have.");

        bool rangeFits = hint.Kind != WireHintKind.Quantised || (float.IsFinite(hint.Min) && float.IsFinite(hint.Max) && hint.Min < hint.Max);
        if (!rangeFits) throw new WireException(path + ": the range " + hint.Min + " to " + hint.Max + " is not a range.");
    }

    /// <summary>
    /// A float, or each component of a vector, over the hint's range.
    /// </summary>
    static WireLeaf Quantised(Type type, WireHint hint, string path)
    {
        string[] names = ComponentsOf(type) ?? throw new WireException(path + ": the Quantised attribute does not apply to " + type.Name + ".");

        var bits = Expression.Constant(hint.Bits);
        var range = new[] { Expression.Constant(hint.Min), Expression.Constant(hint.Max), bits };
        return new WireLeaf(names.Length * hint.Bits, "q" + hint.Bits + "x" + names.Length + "[" + hint.Min + "," + hint.Max + "]",
            (w, v) => Expression.Block(names.Select(n => Call(w, "WriteQuantised", [Component(v, n), .. range]))),
            r => Rebuild(type, names.Select(_ => Call(r, "ReadQuantised", range))));
    }

    /// <summary>
    /// The names of the components of a float (one, nameless) or a vector; null for another type.
    /// </summary>
    static string[]? ComponentsOf(Type type)
    {
        if (type == typeof(float)) return [""];
        if (type == typeof(Vector2)) return ["X", "Y"];
        if (type == typeof(Vector3)) return ["X", "Y", "Z"];

        return type == typeof(Vector4) ? ["X", "Y", "Z", "W"] : null;
    }

    /// <summary>
    /// A yaw of <paramref name="bits"/> bits.
    /// </summary>
    static WireLeaf Yaw(int bits) => new(bits, "yaw" + bits,
        (w, v) => Call(w, "WriteYaw", v, Expression.Constant(bits)),
        r => Call(r, "ReadYaw", Expression.Constant(bits)));

    /// <summary>
    /// A smallest-three rotation of <paramref name="bits"/> bits a component.
    /// </summary>
    static WireLeaf Rotation(int bits) => new(2 + 3 * bits, "rot" + bits,
        (w, v) => Call(w, "WriteRotation", v, Expression.Constant(bits)),
        r => Call(r, "ReadRotation", Expression.Constant(bits)));

    /// <summary>
    /// <paramref name="value"/>'s component <paramref name="name"/> (the value itself for no name).
    /// </summary>
    static Expression Component(Expression value, string name) => name.Length == 0 ? value : Expression.Field(value, name);

    /// <summary>
    /// A <paramref name="type"/> (a float or a vector) made of the component values <paramref name="components"/>.
    /// </summary>
    static Expression Rebuild(Type type, IEnumerable<Expression> components)
    {
        var list = components.ToList();
        if (type == typeof(float)) return list[0];

        var constructor = type.GetConstructor(list.Select(c => c.Type).ToArray())!;
        return Expression.New(constructor, list);
    }

    #endregion

    #region Calls

    /// <summary>
    /// A call of the writer's or reader's public method <paramref name="method"/> on <paramref name="target"/>.
    /// </summary>
    static MethodCallExpression Call(Expression target, string method, params Expression[] arguments) =>
        Expression.Call(target, target.Type.GetMethod(method)!, arguments);

    #endregion
}
