using System.Numerics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// One portal of a zone's mesh whose width was measured between the collision shapes at its ends (<see cref="NavPortalMeasure"/>): the edge's
/// two ends on (X, Z) and the width.
/// </summary>
internal readonly record struct NavPortalWidth(Vector2 A, Vector2 B, float Width);

/// <summary>
/// The measured widths of a zone mesh's narrow portals, found by the portal's ends, so they hold however the polygons are renumbered
/// (docs/game/pathfinding.md, "Measured portals").
/// </summary>
internal sealed class NavPortalWidths
{
    /// <summary>
    /// How many key steps a unit holds: mesh vertices stand on the cell grid, stitched ones on fractions of it.
    /// </summary>
    const float KeyScale = 4;

    /// <summary>
    /// The width per portal, by the key of its ends.
    /// </summary>
    readonly Dictionary<(int, int, int, int), float> _widths = [];

    /// <summary>
    /// The measured portals, as built and cached.
    /// </summary>
    public NavPortalWidth[] Entries { get; }

    /// <summary>
    /// The widths of <paramref name="entries"/>.
    /// </summary>
    public NavPortalWidths(NavPortalWidth[] entries)
    {
        Entries = entries;
        foreach (var e in entries) _widths[Key(e.A, e.B)] = e.Width;
    }

    /// <summary>
    /// The measured width of the portal from <paramref name="left"/> to <paramref name="right"/>, in either direction; null when it was not
    /// measured.
    /// </summary>
    public float? Width(Vector3 left, Vector3 right) =>
        _widths.TryGetValue(Key(new(left.X, left.Z), new(right.X, right.Z)), out float width) ? width : null;

    /// <summary>
    /// The key of an edge by its two ends, the same in both directions.
    /// </summary>
    static (int, int, int, int) Key(Vector2 a, Vector2 b)
    {
        var ka = (X: (int)MathF.Round(a.X * KeyScale), Z: (int)MathF.Round(a.Y * KeyScale));
        var kb = (X: (int)MathF.Round(b.X * KeyScale), Z: (int)MathF.Round(b.Y * KeyScale));
        bool swap = ka.X > kb.X || (ka.X == kb.X && ka.Z > kb.Z);
        return swap ? (kb.X, kb.Z, ka.X, ka.Z) : (ka.X, ka.Z, kb.X, kb.Z);
    }
}
