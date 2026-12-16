namespace Meitou.Data.Gameplay;

/// <summary>
/// Meitou: one stack of supplies (food, first aid, building materials and other ITEMs) a custom start's character carries
/// (<see cref="StartKit.Supplies"/>).
/// </summary>
public sealed record StartSupply
{
    /// <summary>
    /// The ITEM record.
    /// </summary>
    public required string Item { get; init; }

    /// <summary>
    /// How many units, at least 1.
    /// </summary>
    public int Quantity { get; init; } = 1;
}
