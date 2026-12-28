namespace Meitou.Simulation.Progression;

/// <summary>
/// Shared badge IDs, permanent award flags and the chat byte's three low bits. The remaining bits hold a rental color.
/// </summary>
public static class ChatBadge
{
    /// <summary>
    /// Server award with a single service chevron.
    /// </summary>
    public const int Veteran = 4;

    /// <summary>
    /// Server award with two chevrons and a star.
    /// </summary>
    public const int Distinguished = 5;

    /// <summary>
    /// Persistent entitlement bit. Rentals have no bit.
    /// </summary>
    public static int AwardBit(int badge) => badge switch { Veteran => 1, Distinguished => 2, _ => 0 };

    /// <summary>
    /// Whether this badge comes from an administrator.
    /// </summary>
    public static bool IsAward(int badge) => AwardBit(badge) != 0;

    /// <summary>
    /// A rental can choose its ink. Award colors belong to the badge and cannot be selected separately.
    /// </summary>
    public static byte Style(int badge, int ink) => IsAward(badge) ? (byte)badge : (byte)(badge | ink << 3);

    /// <summary>
    /// Badge carried by one chat message.
    /// </summary>
    public static int Id(int style) => style & 7;

    /// <summary>
    /// Chosen rental color.
    /// </summary>
    public static int Ink(byte style) => style >> 3;
}
