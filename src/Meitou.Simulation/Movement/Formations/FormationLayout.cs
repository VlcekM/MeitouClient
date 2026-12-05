using System.Numerics;

namespace Meitou.Simulation.Movement.Formations;

/// <summary>
/// Where each character of a dragged formation stands (docs/game/formations.md "Layout"): the drag is the front line, its length shared out between the
/// characters. Each character takes the room of its body (<see cref="HumanRadius"/> for a person, more for a beast: <see cref="Combat.CombatSteering.Radius"/>),
/// so neighbours stand body to body at the least and the drag's spare length goes into even gaps between them, up to
/// <see cref="MaxSpacing"/> - <see cref="MinSpacing"/> each. A line too short for all of them takes as many as fit and puts the rest in ranks
/// behind it, on the side the squad comes from. Pure maths on the ground plane (X, Z).
/// </summary>
public sealed class FormationLayout
{
    /// <summary>
    /// The closest two people stand, side by side or rank behind rank (world units): two <see cref="HumanRadius"/>.
    /// </summary>
    public const float MinSpacing = 8;
    /// <summary>
    /// The widest spacing of two people in a rank (the widest gap between two bodies is this less <see cref="MinSpacing"/>).
    /// </summary>
    public const float MaxSpacing = 40;
    /// <summary>
    /// The widest spacing of two ranks of people: past it the ranks no longer read as one formation.
    /// </summary>
    public const float MaxRankGap = 2 * MinSpacing;
    /// <summary>
    /// A person's body radius: the Greenlander race's <c>pathfind footprint radius</c> (the engine's default footprint).
    /// </summary>
    public const float HumanRadius = MinSpacing / 2;

    /// <summary>
    /// The places, front rank first, each rank from the drag's start to its end.
    /// </summary>
    public IReadOnlyList<Vector2> Places { get; }
    /// <summary>
    /// The body radius standing at each place (<see cref="Places"/>' order).
    /// </summary>
    public IReadOnlyList<float> Radii { get; }
    /// <summary>
    /// How many places each rank holds, front first.
    /// </summary>
    public IReadOnlyList<int> Ranks { get; }
    /// <summary>
    /// The unit direction along the front, from the drag's start to its end.
    /// </summary>
    public Vector2 Along { get; }
    /// <summary>
    /// The unit direction from the front rank to the ranks behind it (the formation faces the other way).
    /// </summary>
    public Vector2 Back { get; }
    /// <summary>
    /// The spacing of two people in a rank: <see cref="MinSpacing"/> plus the gap the drag leaves between every two bodies.
    /// </summary>
    public float Spacing { get; }

    /// <summary>
    /// A layout of its parts.
    /// </summary>
    FormationLayout(Vector2[] places, float[] radii, int[] ranks, Vector2 along, Vector2 back, float spacing) =>
        (Places, Radii, Ranks, Along, Back, Spacing) = (places, radii, ranks, along, back, spacing);

    #region Layout

    /// <summary>
    /// The layout of <paramref name="count"/> people on the line dragged from <paramref name="from"/> to <paramref name="to"/>, the ranks behind it
    /// toward <paramref name="rear"/> (where the squad stands now).
    /// </summary>
    public static FormationLayout Of(Vector2 from, Vector2 to, int count, Vector2 rear)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);

        return Of(from, to, [.. Enumerable.Repeat(HumanRadius, count)], rear);
    }

    /// <summary>
    /// The layout of bodies of <paramref name="radii"/> on the line dragged from <paramref name="from"/> to <paramref name="to"/>, in place
    /// order: the first radii fill the front rank from the drag's start.
    /// </summary>
    public static FormationLayout Of(Vector2 from, Vector2 to, IReadOnlyList<float> radii, Vector2 rear)
    {
        if (radii.Count < 1) throw new ArgumentException("At least one body.", nameof(radii));

        var (along, length) = Direction(from, to);
        var back = BackOf(along, (from + to) / 2, rear);
        int[] ranks = RankSizes(radii.Count, Columns(length, radii));
        return Lay(from, to, along, back, length, ranks, [.. radii], RankRule.Line);
    }

    /// <summary>
    /// The layout of characters standing at <paramref name="positions"/> with body <paramref name="radii"/>: the places are in the characters'
    /// order (place i is character i's), each rank filled by the characters nearest the front, keeping their order along it (<see cref="Assign"/>).
    /// </summary>
    public static FormationLayout Arrange(Vector2 from, Vector2 to, IReadOnlyList<Vector2> positions, IReadOnlyList<float> radii, Vector2 rear) =>
        Arrange(from, to, positions, radii, rear, RankRule.Line);

    /// <summary>
    /// <see cref="Arrange(Vector2, Vector2, IReadOnlyList{Vector2}, IReadOnlyList{float}, Vector2)"/> with the ranks shaped by
    /// <paramref name="rule"/>: a line's, a box's or a column's (<see cref="FormationShapes"/>).
    /// </summary>
    public static FormationLayout Arrange(Vector2 from, Vector2 to, IReadOnlyList<Vector2> positions, IReadOnlyList<float> radii, Vector2 rear,
        RankRule rule)
    {
        if (positions.Count != radii.Count) throw new ArgumentException("One radius per position.", nameof(radii));
        if (radii.Count < 1) throw new ArgumentException("At least one body.", nameof(radii));

        var (along, length) = Direction(from, to);
        var back = BackOf(along, (from + to) / 2, rear);
        int[] ranks = RankSizes(radii.Count, rule.Columns(Columns(length, radii), radii.Count));
        int[] order = Order(positions, ranks, along, back);
        var slots = Lay(from, to, along, back, length, ranks, [.. order.Select(i => radii[i])], rule);

        var places = new Vector2[order.Length];
        var placed = new float[order.Length];
        for (int s = 0; s < order.Length; s++) (places[order[s]], placed[order[s]]) = (slots.Places[s], slots.Radii[s]);

        return new FormationLayout(places, placed, ranks, along, back, slots.Spacing);
    }

    /// <summary>
    /// Lays the ranks: bodies of <paramref name="radii"/> (place order) side by side with the gap the front rank's drag leaves (or the rule's own),
    /// each rank centred on the drag's middle, and each rank behind the one before by the two ranks' largest radii and the gap (at most
    /// <see cref="MaxRankGap"/>'s, unless the rule keeps the ranks as far apart as the bodies in them).
    /// </summary>
    static FormationLayout Lay(Vector2 from, Vector2 to, Vector2 along, Vector2 back, float length, int[] ranks, float[] radii, RankRule rule)
    {
        float gap = rule.Gap ?? Math.Max(rule.MinGap, Gap(length, radii.AsSpan(0, ranks[0])));
        float rankGap = rule.SquareRanks ? gap : Math.Min(gap, MaxRankGap - MinSpacing);
        var centre = (from + to) / 2;

        var places = new Vector2[radii.Length];
        int first = 0;
        float depth = 0;
        for (int r = 0; r < ranks.Length; r++)
        {
            var rank = radii.AsSpan(first, ranks[r]);
            if (r > 0) depth += Max(radii.AsSpan(first - ranks[r - 1], ranks[r - 1])) + Max(rank) + rankGap;

            PlaceRank(places.AsSpan(first, ranks[r]), rank, centre + back * depth, along, gap);
            first += ranks[r];
        }

        return new FormationLayout(places, radii, ranks, along, back, MinSpacing + gap);
    }

    /// <summary>
    /// Puts one rank's bodies along <paramref name="along"/>, each pair <paramref name="gap"/> apart body to body, the rank centred on
    /// <paramref name="middle"/>.
    /// </summary>
    static void PlaceRank(Span<Vector2> places, ReadOnlySpan<float> radii, Vector2 middle, Vector2 along, float gap)
    {
        var offsets = new float[radii.Length];
        for (int i = 1; i < radii.Length; i++) offsets[i] = offsets[i - 1] + radii[i - 1] + radii[i] + gap;

        float half = offsets[^1] / 2;
        for (int i = 0; i < radii.Length; i++) places[i] = middle + along * (offsets[i] - half);
    }

    /// <summary>
    /// The gap between two bodies of the front rank: the drag's length less the bodies' own room, shared between the pairs, from 0 up to
    /// <see cref="MaxSpacing"/> - <see cref="MinSpacing"/>.
    /// </summary>
    static float Gap(float length, ReadOnlySpan<float> front)
    {
        if (front.Length < 2) return 0;

        float bodies = 0;
        for (int i = 1; i < front.Length; i++) bodies += front[i - 1] + front[i];
        return Math.Clamp((length - bodies) / (front.Length - 1), 0, MaxSpacing - MinSpacing);
    }

    /// <summary>
    /// The largest of some radii.
    /// </summary>
    static float Max(ReadOnlySpan<float> radii)
    {
        float max = 0;
        foreach (float r in radii) max = MathF.Max(max, r);
        return max;
    }

    #endregion

    #region Assignment

    /// <summary>
    /// Which place each character takes so that no paths cross needlessly: the characters nearest the front fill the front rank, and within a
    /// rank they keep their order along the front. <paramref name="positions"/> are where they stand now; the answer is a place index per character.
    /// </summary>
    public int[] Assign(IReadOnlyList<Vector2> positions)
    {
        if (positions.Count != Places.Count) throw new ArgumentException("One position per place.", nameof(positions));

        int[] order = Order(positions, [.. Ranks], Along, Back);
        var result = new int[positions.Count];
        for (int s = 0; s < order.Length; s++) result[order[s]] = s;
        return result;
    }

    /// <summary>
    /// The characters in place order: by depth into rank groups of <paramref name="ranks"/>, then along the front within a rank.
    /// </summary>
    static int[] Order(IReadOnlyList<Vector2> positions, int[] ranks, Vector2 along, Vector2 back)
    {
        var byDepth = Enumerable.Range(0, positions.Count)
            .OrderBy(i => Vector2.Dot(positions[i], back))
            .ThenBy(i => i)
            .ToArray();

        var order = new List<int>(positions.Count);
        int first = 0;
        foreach (int size in ranks)
        {
            var rank = byDepth.Skip(first).Take(size)
                .OrderBy(i => Vector2.Dot(positions[i], along))
                .ThenBy(i => i);
            order.AddRange(rank);
            first += size;
        }

        return [.. order];
    }

    #endregion

    #region Shape

    /// <summary>
    /// The unit direction from <paramref name="from"/> to <paramref name="to"/> and their distance; +X for two points that are the same.
    /// </summary>
    static (Vector2 Along, float Length) Direction(Vector2 from, Vector2 to)
    {
        var axis = to - from;
        float length = axis.Length();
        return length > 1e-3f ? (axis / length, length) : (Vector2.UnitX, 0);
    }

    /// <summary>
    /// The normal of <paramref name="along"/> pointing from <paramref name="centre"/> toward <paramref name="rear"/>'s side (the right-hand
    /// normal when the rear is on the line).
    /// </summary>
    static Vector2 BackOf(Vector2 along, Vector2 centre, Vector2 rear)
    {
        var normal = new Vector2(-along.Y, along.X);
        return Vector2.Dot(rear - centre, normal) < 0 ? -normal : normal;
    }

    /// <summary>
    /// How many characters stand in the front rank: as many as fit body to body on a line of <paramref name="length"/> at the bodies' mean
    /// width, at least one.
    /// </summary>
    static int Columns(float length, IReadOnlyList<float> radii)
    {
        float width = 2 * radii.Average();
        return Math.Clamp((int)MathF.Floor(length / width + 1e-4f) + 1, 1, radii.Count);
    }

    /// <summary>
    /// The ranks' sizes: full ranks of <paramref name="columns"/>, the last one holding the rest.
    /// </summary>
    static int[] RankSizes(int count, int columns)
    {
        int ranks = (count + columns - 1) / columns;
        var sizes = new int[ranks];
        for (int r = 0; r < ranks; r++) sizes[r] = Math.Min(columns, count - r * columns);
        return sizes;
    }

    #endregion
}

/// <summary>
/// How a ranked formation (<see cref="FormationLayout.Arrange(Vector2, Vector2, IReadOnlyList{Vector2}, IReadOnlyList{float}, Vector2, RankRule)"/>)
/// sizes its ranks: <paramref name="MostColumns"/> caps the front rank (0: as many as fit on the drag), <paramref name="SquareColumns"/> caps it at
/// the square root of the count (a box), <paramref name="Gap"/> fixes the gap between bodies (null: the drag's length shares it out, at least
/// <paramref name="MinGap"/>) and <paramref name="SquareRanks"/> keeps the ranks as far apart as the bodies in a rank.
/// </summary>
public sealed record RankRule(int MostColumns = 0, bool SquareColumns = false, float? Gap = null, bool SquareRanks = false, float MinGap = 0)
{
    /// <summary>
    /// A line: as many in front as fit on the drag, the rest in ranks close behind.
    /// </summary>
    public static RankRule Line { get; } = new();

    /// <summary>
    /// The front rank's size for <paramref name="count"/> characters when <paramref name="fit"/> fit on the drag.
    /// </summary>
    public int Columns(int fit, int count)
    {
        int columns = fit;
        if (SquareColumns) columns = Math.Min(columns, (int)MathF.Ceiling(MathF.Sqrt(count)));
        if (MostColumns > 0) columns = MostColumns;
        return Math.Clamp(columns, 1, count);
    }
}
