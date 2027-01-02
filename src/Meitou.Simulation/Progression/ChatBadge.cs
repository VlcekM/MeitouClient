using System.Globalization;
using System.Text;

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
    /// Admin-granted custom title with no icon and an optional hex color.
    /// </summary>
    public const int Custom = 6;

    /// <summary>
    /// Maximum character length of a custom admin title name.
    /// </summary>
    public const int MaxCustomTitleChars = 40;

    /// <summary>
    /// Maximum number of distinct custom titles stored per player identity.
    /// </summary>
    public const int MaxCustomTitlesPerPlayer = 32;

    /// <summary>
    /// Every grantable built-in badge in menu order.
    /// </summary>
    public static readonly int[] All = [Inquisitor, Noble, Unbroken, Veteran, Distinguished];

    /// <summary>
    /// Persistent entitlement bit for an admin-granted built-in title.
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
    /// Whether this badge is an admin award with its own fixed color rather than a faction title.
    /// </summary>
    public static bool IsAward(int badge) => badge is Veteran or Distinguished or Custom;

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
    /// Parses a built-in title command key into its badge ID, or zero when unrecognized.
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
    /// Normalizes a custom title name into one trimmed, single-spaced line clamped to <see cref="MaxCustomTitleChars"/>.
    /// </summary>
    public static string SanitizeCustomName(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var sb = new StringBuilder(Math.Min(text.Length, MaxCustomTitleChars));
        bool pendingSpace = false;
        foreach (char ch in text)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0) pendingSpace = true;
                continue;
            }

            if (pendingSpace)
            {
                if (sb.Length >= MaxCustomTitleChars) break;
                sb.Append(' ');
                pendingSpace = false;
            }

            if (sb.Length >= MaxCustomTitleChars) break;
            sb.Append(ch);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Validates and normalizes an optional <c>#RRGGBB</c> hex color string.
    /// </summary>
    public static bool TryNormalizeHexColor(string? text, out string hex)
    {
        hex = "";
        if (string.IsNullOrWhiteSpace(text)) return false;

        string trimmed = text.Trim();
        if (trimmed.Length != 7 || trimmed[0] != '#') return false;

        for (int i = 1; i < 7; i++)
        {
            if (!Uri.IsHexDigit(trimmed[i])) return false;
        }

        hex = trimmed.ToUpperInvariant();
        return true;
    }

    /// <summary>
    /// Parses a <c>#RRGGBB</c> hex color string into normalized <c>[0, 1]</c> RGB components.
    /// </summary>
    public static bool TryParseHexColor(string? hex, out float r, out float g, out float b)
    {
        r = g = b = 0f;
        if (!TryNormalizeHexColor(hex, out string normalized)) return false;

        r = byte.Parse(normalized.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255f;
        g = byte.Parse(normalized.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255f;
        b = byte.Parse(normalized.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255f;
        return true;
    }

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
