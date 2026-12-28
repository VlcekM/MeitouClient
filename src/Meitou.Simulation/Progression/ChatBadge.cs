namespace Meitou.Simulation.Progression;

/// <summary>
/// Shared badge IDs, permanent award flags and the chat byte's three low bits. The remaining bits hold a rental color.
/// </summary>
public static class ChatBadge
{
    /// <summary>
    /// Holy Nation faction title.
    /// </summary>
    public const int Inquisitor = 1;

    /// <summary>
    /// United Cities faction title.
    /// </summary>
    public const int Noble = 2;

    /// <summary>
    /// Shek Kingdom faction title.
    /// </summary>
    public const int Unbroken = 3;

    /// <summary>
    /// Server award with a single service chevron.
    /// </summary>
    public const int Veteran = 4;

    /// <summary>
    /// Server award with two chevrons and a star.
    /// </summary>
    public const int Distinguished = 5;

    /// <summary>
    /// Every grantable badge in menu order.
    /// </summary>
    public static readonly int[] All = [Inquisitor, Noble, Unbroken, Veteran, Distinguished];

    /// <summary>
    /// Persistent entitlement bit for an admin-granted title.
    /// </summary>
    public static int AwardBit(int badge) => badge switch
    {
        Veteran => 1,
        Distinguished => 2,
        Inquisitor => 4,
        Noble => 8,
        Unbroken => 16,
        _ => 0,
    };

    /// <summary>
    /// Whether <paramref name="awards"/> grants <paramref name="badge"/>.
    /// </summary>
    public static bool HasAward(int awards, int badge) => AwardBit(badge) is int bit && bit != 0 && (awards & bit) != 0;

    /// <summary>
    /// Whether this badge is a fixed-color service award rather than a faction title.
    /// </summary>
    public static bool IsAward(int badge) => badge is Veteran or Distinguished;

    /// <summary>
    /// Command key for <paramref name="badge"/>, or empty for unknown IDs.
    /// </summary>
    public static string Key(int badge) => badge switch
    {
        Inquisitor => "inquisitor",
        Noble => "noble",
        Unbroken => "unbroken",
        Veteran => "veteran",
        Distinguished => "distinguished-veteran",
        _ => "",
    };

    /// <summary>
    /// Parses a title command key into its badge ID, or zero when unrecognized.
    /// </summary>
    public static int ParseKey(string key) => key.ToLowerInvariant() switch
    {
        "inquisitor" => Inquisitor,
        "noble" => Noble,
        "unbroken" => Unbroken,
        "veteran" => Veteran,
        "distinguished-veteran" => Distinguished,
        _ => 0,
    };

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
