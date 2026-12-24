using Avalonia.Media;

namespace Meitou.Launcher;

/// <summary>
/// Curated dark-theme-friendly color palette and starter categories for mod organization (List badges and Kanban columns).
/// </summary>
static class ModCategoryPalette
{
    /// <summary>
    /// Harmonious hues legible against Meitou's weathered dark-iron wells.
    /// </summary>
    public static readonly IReadOnlyList<string> Colors =
    [
        "#c48a47", // ochre gold
        "#7ea874", // sage green
        "#5fa3a8", // dusty teal
        "#6f8fc4", // steel blue
        "#c86b56", // terracotta
        "#b57aa1", // dusty plum
        "#9482c4", // slate violet
        "#c9a252", // antique brass
        "#63a884", // seafoam
        "#c46a7d", // rosewood
        "#8fa85e", // olive moss
        "#c97f4c", // burnt copper
        "#5e95b8", // slate blue
        "#a8876b", // warm sandstone
        "#a3709c", // muted mauve
        "#79a396", // lichen
    ];

    /// <summary>
    /// Starter Kenshi load-order categories offered in Kanban view when no categories exist yet.
    /// </summary>
    public static readonly IReadOnlyList<(string Name, string Color)> Starter =
    [
        ("UI & Graphics", "#5fa3a8"),
        ("Animations", "#9482c4"),
        ("Races & Factions", "#c48a47"),
        ("Weapons & Armor", "#c86b56"),
        ("World & Overhauls", "#7ea874"),
        ("Patches", "#c9a252"),
    ];

    /// <summary>
    /// Picks a random palette color not currently used by <paramref name="usedColors"/>; once all colors are used, picks randomly avoiding
    /// <paramref name="avoid"/>.
    /// </summary>
    public static string PickRandom(IEnumerable<string> usedColors, string? avoid = null)
    {
        var used = new HashSet<string>(usedColors, StringComparer.OrdinalIgnoreCase);
        var unused = Colors.Where(c => !used.Contains(c) && !c.Equals(avoid, StringComparison.OrdinalIgnoreCase)).ToList();
        var pool = unused.Count > 0
            ? unused
            : Colors.Where(c => !c.Equals(avoid, StringComparison.OrdinalIgnoreCase)).ToList();

        return pool.Count > 0 ? pool[Random.Shared.Next(pool.Count)] : Colors[0];
    }

    /// <summary>
    /// Parses a stored hex color, falling back to Meitou brass when invalid.
    /// </summary>
    public static Color Parse(string? hex) =>
        !string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var parsed) ? parsed : Color.Parse("#c4a062");

    /// <summary>
    /// Solid brush for text/dot accents of <paramref name="hex"/>.
    /// </summary>
    public static SolidColorBrush Foreground(string? hex) => new(Parse(hex));

    /// <summary>
    /// Subtle translucent fill tinted with <paramref name="hex"/>.
    /// </summary>
    public static SolidColorBrush Tint(string? hex, byte alpha = 36)
    {
        var c = Parse(hex);
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    /// <summary>
    /// Border rim tinted with <paramref name="hex"/>.
    /// </summary>
    public static SolidColorBrush Rim(string? hex, byte alpha = 128)
    {
        var c = Parse(hex);
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    /// <summary>
    /// Creates a new category with a unique id and a diversified random color.
    /// </summary>
    public static ModCategory Create(string name, IEnumerable<ModCategory> existing) =>
        new()
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = name.Trim(),
            Color = PickRandom(existing.Select(c => c.Color)),
        };
}
