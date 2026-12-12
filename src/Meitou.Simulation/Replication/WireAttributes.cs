namespace Meitou.Simulation.Replication;

/// <summary>
/// The member is not part of what the generic codec writes (a value the receiver derives, or one that never crosses the wire).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class WireIgnoreAttribute : Attribute;

/// <summary>
/// The member's float (or each component of its vector, or each element of its collection of them) is written in <see cref="Bits"/> bits over
/// [<see cref="Min"/>, <see cref="Max"/>] (<see cref="WireQuantisation"/>).
/// </summary>
/// <param name="min">The lowest value kept.</param>
/// <param name="max">The highest value kept.</param>
/// <param name="bits">The bits of one value, 1 to 32.</param>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class WireQuantisedAttribute(float min, float max, int bits) : Attribute
{
    /// <summary>
    /// The lowest value kept.
    /// </summary>
    public float Min { get; } = min;

    /// <summary>
    /// The highest value kept.
    /// </summary>
    public float Max { get; } = max;

    /// <summary>
    /// The bits of one value.
    /// </summary>
    public int Bits { get; } = bits;
}

/// <summary>
/// The member's <see cref="System.Numerics.Vector3"/> (or each element of its collection of them) is a world position, written in
/// <see cref="WireQuantisation.WorldHorizontalBits"/> + <see cref="WireQuantisation.WorldHeightBits"/> + <see cref="WireQuantisation.WorldHorizontalBits"/>
/// bits (8.5 bytes instead of 12).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class WirePositionAttribute : Attribute;

/// <summary>
/// The member's float (or each element of its collection of them) is a yaw in radians, written in <see cref="Bits"/> bits over a full turn.
/// </summary>
/// <param name="bits">The bits of one yaw, 1 to 32.</param>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class WireYawAttribute(int bits = WireQuantisation.YawBits) : Attribute
{
    /// <summary>
    /// The bits of one yaw.
    /// </summary>
    public int Bits { get; } = bits;
}

/// <summary>
/// The member's <see cref="System.Numerics.Quaternion"/> (or each element of its collection of them) is written smallest-three: 2 bits and three
/// components of <see cref="Bits"/> bits each.
/// </summary>
/// <param name="bits">
/// The bits of one kept component, <see cref="WireQuantisation.MinRotationBits"/> to <see cref="WireQuantisation.MaxRotationBits"/>.
/// </param>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class WireRotationAttribute(int bits = WireQuantisation.RotationBits) : Attribute
{
    /// <summary>
    /// The bits of one kept component.
    /// </summary>
    public int Bits { get; } = bits;
}

/// <summary>
/// How a member's value is quantised (none: written whole), read off its attributes by <see cref="WireHint.Of"/>.
/// </summary>
public enum WireHintKind
{
    /// <summary>
    /// Written whole.
    /// </summary>
    None,
    /// <summary>
    /// <see cref="WireQuantisedAttribute"/>.
    /// </summary>
    Quantised,
    /// <summary>
    /// <see cref="WirePositionAttribute"/>.
    /// </summary>
    Position,
    /// <summary>
    /// <see cref="WireYawAttribute"/>.
    /// </summary>
    Yaw,
    /// <summary>
    /// <see cref="WireRotationAttribute"/>.
    /// </summary>
    Rotation
}

/// <summary>
/// A member's quantisation: its kind and the numbers of it (the range and the bits).
/// </summary>
public readonly record struct WireHint(WireHintKind Kind, float Min = 0, float Max = 0, int Bits = 0)
{
    /// <summary>
    /// No quantisation.
    /// </summary>
    public static readonly WireHint None = default;

    /// <summary>
    /// The hint the quantisation attribute on <paramref name="member"/> gives; <see cref="None"/> without one.
    /// </summary>
    public static WireHint Of(System.Reflection.MemberInfo member)
    {
        if (member.GetCustomAttributes(typeof(WireQuantisedAttribute), true) is [WireQuantisedAttribute q, ..])
            return new WireHint(WireHintKind.Quantised, q.Min, q.Max, q.Bits);

        if (member.IsDefined(typeof(WirePositionAttribute), true)) return new WireHint(WireHintKind.Position);
        if (member.GetCustomAttributes(typeof(WireYawAttribute), true) is [WireYawAttribute y, ..]) return new WireHint(WireHintKind.Yaw, Bits: y.Bits);
        if (member.GetCustomAttributes(typeof(WireRotationAttribute), true) is [WireRotationAttribute r, ..])
            return new WireHint(WireHintKind.Rotation, Bits: r.Bits);

        return None;
    }
}
