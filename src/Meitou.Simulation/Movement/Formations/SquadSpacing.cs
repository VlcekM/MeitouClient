using System.Numerics;

namespace Meitou.Simulation.Movement.Formations;

/// <summary>
/// The spacing a drag gave each squad (docs/game/formations.md "Following"): the gap between neighbouring bodies in the squad's places, which its
/// followers then keep on the march.
/// </summary>
public static class SquadSpacing
{
    /// <summary>
    /// The widest gap kept: a line's widest (<see cref="FormationLayout.MaxSpacing"/> less <see cref="FormationLayout.MinSpacing"/>).
    /// </summary>
    public const float MaxGap = FormationLayout.MaxSpacing - FormationLayout.MinSpacing;
    /// <summary>
    /// A change of spacing smaller than this is not sent again.
    /// </summary>
    public const float Tolerance = 0.5f;

    /// <summary>
    /// The gap between neighbouring bodies of some places (ground plane) with their body radii: the median over the bodies of each one's gap to
    /// its nearest neighbour, clamped to 0..<see cref="MaxGap"/>; null for fewer than two.
    /// </summary>
    public static float? Of(IReadOnlyList<Vector2> places, IReadOnlyList<float> radii)
    {
        if (places.Count < 2) return null;

        var nearest = new float[places.Count];
        for (int a = 0; a < places.Count; a++)
        {
            nearest[a] = float.MaxValue;
            for (int b = 0; b < places.Count; b++)
                if (a != b) nearest[a] = MathF.Min(nearest[a], Vector2.Distance(places[a], places[b]) - radii[a] - radii[b]);
        }

        Array.Sort(nearest);
        int mid = nearest.Length / 2;
        float median = nearest.Length % 2 == 1 ? nearest[mid] : (nearest[mid - 1] + nearest[mid]) / 2;
        return Math.Clamp(median, 0, MaxGap);
    }
}
