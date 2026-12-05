using System.Numerics;

namespace Meitou.Simulation.Movement.Formations;

/// <summary>
/// The shapes a squad can take on a drag (docs/game/formations.md "Shapes"), chosen per squad on the Squads tab with Advanced squad formations on (<see cref="Factions.Squad.Shape"/>).
/// </summary>
public enum FormationShape
{
    /// <summary>
    /// The drag is the front line; who does not fit stands in ranks behind it.
    /// </summary>
    Line,
    /// <summary>
    /// The drag is the front edge of a filled block about as deep as it is wide.
    /// </summary>
    Box,
    /// <summary>
    /// The drag is the ring's diameter; everyone faces outward.
    /// </summary>
    Circle,
    /// <summary>
    /// The drag's middle is the point of a V whose arms run back to the drag's ends.
    /// </summary>
    Wedge,
    /// <summary>
    /// Files two or three wide, close together, running back from the drag's middle.
    /// </summary>
    Column,
}

/// <summary>
/// Where each character of a dragged formation of any <see cref="FormationShape"/> stands and which way it faces: the places in the characters'
/// order (place i is character i's), sized by each body's radius, and each place's unit facing on the ground plane (X, Z). The line, box and column
/// are ranks (<see cref="FormationLayout"/>); the circle and the wedge are laid here. Pure maths.
/// </summary>
public static class FormationShapes
{
    /// <summary>
    /// The shapes in the order the Squads tab's button cycles them.
    /// </summary>
    public static IReadOnlyList<FormationShape> All { get; } = Enum.GetValues<FormationShape>();

    /// <summary>
    /// The least gap between bodies in a column, half a person's width: a longer drag spreads the files (and the ranks as far) up to a line's
    /// widest.
    /// </summary>
    public const float ColumnGap = FormationLayout.HumanRadius;

    /// <summary>
    /// A column's width: two files for up to this many characters, three for more.
    /// </summary>
    public const int TwoFiles = 6;

    /// <summary>
    /// The shape after <paramref name="shape"/>, the last going round to the first.
    /// </summary>
    public static FormationShape Next(FormationShape shape) => All[(Array.IndexOf([.. All], shape) + 1) % All.Count];

    /// <summary>
    /// A shape's name as the button shows it.
    /// </summary>
    public static string Name(FormationShape shape) => shape.ToString();

    /// <summary>
    /// The places and facings of characters standing at <paramref name="positions"/> with body <paramref name="radii"/>, dragged from
    /// <paramref name="from"/> to <paramref name="to"/>, the formation's back toward <paramref name="rear"/>.
    /// </summary>
    public static ShapedLayout Arrange(FormationShape shape, Vector2 from, Vector2 to, IReadOnlyList<Vector2> positions, IReadOnlyList<float> radii,
        Vector2 rear)
    {
        if (positions.Count != radii.Count) throw new ArgumentException("One radius per position.", nameof(radii));
        if (radii.Count < 1) throw new ArgumentException("At least one body.", nameof(radii));

        return shape switch
        {
            FormationShape.Box => Ranked(from, to, positions, radii, rear, new RankRule(SquareColumns: true, SquareRanks: true)),
            FormationShape.Column => Ranked(from, to, positions, radii, rear,
                new RankRule(MostColumns: radii.Count <= TwoFiles ? 2 : 3, SquareRanks: true, MinGap: ColumnGap)),
            FormationShape.Circle => Circle(from, to, positions, radii, rear),
            FormationShape.Wedge => Wedge(from, to, positions, radii, rear),
            _ => Ranked(from, to, positions, radii, rear, RankRule.Line),
        };
    }

    /// <summary>
    /// The least room between two squads side by side on one drag (world units): a person's width twice over.
    /// </summary>
    public const float SquadGap = 2 * FormationLayout.MinSpacing;

    /// <summary>
    /// Several squads on one drag, each in its own shape, side by side along it with their fronts on the dragged line (a circle stands behind
    /// it, touching it). Each squad's share of the drag is its <see cref="NaturalWidth"/> and the drag's spare length shared out in proportion,
    /// at least <see cref="SquadGap"/> between squads; a drag too short for them all lays them at their natural widths about its middle. The
    /// squads keep their order along the drag (by where their members stand now), so they do not cross. The answer holds every character, the
    /// squads' characters one after another in the order given.
    /// </summary>
    public static ShapedLayout ArrangeSquads(IReadOnlyList<(FormationShape Shape, Vector2[] Positions, float[] Radii)> squads, Vector2 from,
        Vector2 to, Vector2 rear)
    {
        if (squads.Count == 0) throw new ArgumentException("At least one squad.", nameof(squads));
        if (squads.Count == 1) return Arrange(squads[0].Shape, from, to, squads[0].Positions, squads[0].Radii, rear);

        var (along, back, length) = Frame(from, to, rear);
        var centre = (from + to) / 2;
        float[] widths = [.. squads.Select(q => NaturalWidth(q.Shape, q.Radii))];
        float natural = widths.Sum() + SquadGap * (squads.Count - 1);
        float spare = MathF.Max(0, length - natural);
        int[] order = [.. Enumerable.Range(0, squads.Count)
            .OrderBy(k => squads[k].Positions.Average(p => Vector2.Dot(p, along)))
            .ThenBy(k => k)];

        var parts = new ShapedLayout[squads.Count];
        float start = -(natural + spare) / 2;
        foreach (int k in order)
        {
            float width = widths[k] + spare * widths[k] / widths.Sum();
            var a = centre + along * start;
            var b = centre + along * (start + width);
            var part = Arrange(squads[k].Shape, a, b, squads[k].Positions, squads[k].Radii, (a + b) / 2 + back);
            parts[k] = squads[k].Shape == FormationShape.Circle ? Shift(part, back * Reach(part, (a + b) / 2, -back)) : part;
            start += width + SquadGap;
        }

        var front = -back;
        return new ShapedLayout([.. parts.SelectMany(p => p.Places)], [.. parts.SelectMany(p => p.Radii)], [.. parts.SelectMany(p => p.Facings)],
            front);
    }

    /// <summary>
    /// How wide a squad of bodies <paramref name="radii"/> stands across the front in <paramref name="shape"/> at its closest: a line all in one
    /// rank, a box its square front, a column its files, a wedge or circle as laid on a drag of no length.
    /// </summary>
    public static float NaturalWidth(FormationShape shape, IReadOnlyList<float> radii)
    {
        int n = radii.Count;
        float person = 2 * radii.Average();
        switch (shape)
        {
            case FormationShape.Line:
                return 2 * radii.Sum();
            case FormationShape.Box:
                return (int)MathF.Ceiling(MathF.Sqrt(n)) * person;
            case FormationShape.Column:
                int files = Math.Min(n, n <= TwoFiles ? 2 : 3);
                return files * person + (files - 1) * ColumnGap;
            default:
                var standing = Enumerable.Range(0, n).Select(i => new Vector2(i, -10)).ToArray();
                var laid = Arrange(shape, Vector2.Zero, Vector2.Zero, standing, radii, new Vector2(0, -10));
                return laid.Places.Select((p, i) => p.X + laid.Radii[i]).Max() - laid.Places.Select((p, i) => p.X - laid.Radii[i]).Min();
        }
    }

    /// <summary>
    /// How far a layout's bodies reach ahead of <paramref name="centre"/> toward <paramref name="front"/>: moved back by it, a ring touches the line.
    /// </summary>
    static float Reach(ShapedLayout layout, Vector2 centre, Vector2 front) =>
        layout.Places.Select((p, i) => Vector2.Dot(p - centre, front) + layout.Radii[i]).Max();

    /// <summary>
    /// A layout moved by <paramref name="offset"/>.
    /// </summary>
    static ShapedLayout Shift(ShapedLayout layout, Vector2 offset) => layout with { Places = [.. layout.Places.Select(p => p + offset)] };

    /// <summary>
    /// A ranked shape: everyone faces the front.
    /// </summary>
    static ShapedLayout Ranked(Vector2 from, Vector2 to, IReadOnlyList<Vector2> positions, IReadOnlyList<float> radii, Vector2 rear, RankRule rule)
    {
        var layout = FormationLayout.Arrange(from, to, positions, radii, rear, rule);
        var front = -layout.Back;
        return new ShapedLayout([.. layout.Places], [.. layout.Radii], [.. layout.Places.Select(_ => front)], front);
    }

    #region Circle

    /// <summary>
    /// A ring about the drag's middle, its diameter the drag's length or more when the bodies need it, the gaps between bodies even (at most a
    /// line's widest); the characters keep their order around the squad, so paths do not cross, and each faces out of the ring.
    /// </summary>
    static ShapedLayout Circle(Vector2 from, Vector2 to, IReadOnlyList<Vector2> positions, IReadOnlyList<float> radii, Vector2 rear)
    {
        var (along, back, length) = Frame(from, to, rear);
        var centre = (from + to) / 2;
        int n = radii.Count;
        var front = -back;
        if (n == 1) return new ShapedLayout([centre], [radii[0]], [front], front);

        // The order around the squad's own middle, starting behind it, so the ring's cut is at its back.
        var middle = positions.Aggregate(Vector2.Zero, (sum, p) => sum + p) / n;
        var order = Enumerable.Range(0, n).OrderBy(i => Angle(positions[i] - middle, along, back)).ThenBy(i => i).ToArray();

        // Neighbours stand a chord apart: each pair's bodies and the gap. The ring is as small as the touching bodies allow, as wide as the drag,
        // and no wider than a line's widest gaps make it; the gap then closes the ring.
        float[] pairs = [.. Enumerable.Range(0, n).Select(k => radii[order[k]] + radii[order[(k + 1) % n]])];
        float widest = FormationLayout.MaxSpacing - FormationLayout.MinSpacing;
        float least = RingFor(pairs, 0);
        float ring = MathF.Max(least, MathF.Min(length / 2, RingFor(pairs, widest)));
        float gap = GapFor(pairs, ring);

        var places = new Vector2[n];
        var facings = new Vector2[n];
        float theta = Angle(positions[order[0]] - middle, along, back);
        for (int k = 0; k < n; k++)
        {
            int i = order[k];
            if (k > 0) theta += Sweep(pairs[k - 1] + gap, ring);
            var outward = along * StrictMathF.Sin(theta) + back * StrictMathF.Cos(theta);
            places[i] = centre + outward * ring;
            facings[i] = outward;
        }

        return new ShapedLayout(places, [.. radii], facings, front);
    }

    /// <summary>
    /// The angle at a ring's centre between two places <paramref name="apart"/> apart on a ring of radius <paramref name="ring"/>.
    /// </summary>
    static float Sweep(float apart, float ring) => 2 * StrictMathF.Asin(MathF.Min(1, apart / (2 * ring)));

    /// <summary>
    /// The angle all the neighbours' chords take with <paramref name="gap"/> added to each pair: 2π closes the ring.
    /// </summary>
    static float Total(float[] pairs, float gap, float ring) => pairs.Sum(p => Sweep(p + gap, ring));

    /// <summary>
    /// The ring radius whose chords, each pair with <paramref name="gap"/>, close the ring (by halving: the angle falls as the ring grows).
    /// </summary>
    internal static float RingFor(float[] pairs, float gap)
    {
        float low = (pairs.Max() + gap) / 2, high = MathF.Max(low, (pairs.Sum() + pairs.Length * gap) / 2);
        while (Total(pairs, gap, high) > 2 * MathF.PI) high *= 2;
        for (int step = 0; step < 50; step++)
        {
            float mid = (low + high) / 2;
            if (Total(pairs, gap, mid) > 2 * MathF.PI) low = mid;
            else high = mid;
        }

        return high;
    }

    /// <summary>
    /// The gap between bodies that closes a ring of radius <paramref name="ring"/> (by halving: the angle grows with the gap).
    /// </summary>
    static float GapFor(float[] pairs, float ring)
    {
        float low = 0, high = MathF.Max(0, 2 * ring - pairs.Min());
        if (Total(pairs, 0, ring) >= 2 * MathF.PI) return 0;
        for (int step = 0; step < 50; step++)
        {
            float mid = (low + high) / 2;
            if (Total(pairs, mid, ring) < 2 * MathF.PI) low = mid;
            else high = mid;
        }

        return low;
    }

    /// <summary>
    /// The angle of <paramref name="offset"/> from <paramref name="back"/> toward <paramref name="along"/>, from 0 to 2π.
    /// </summary>
    static float Angle(Vector2 offset, Vector2 along, Vector2 back)
    {
        float a = StrictMathF.Atan2(Vector2.Dot(offset, along), Vector2.Dot(offset, back));
        return a < 0 ? a + 2 * MathF.PI : a;
    }

    #endregion

    #region Wedge

    /// <summary>
    /// A V: the character nearest the front at the drag's middle, the rest down two arms running back at 45° on either side, the drag's ends
    /// at the mouth (bodies never closer than touching, gaps at most a line's widest). Each character joins the arm on its own side, nearest the
    /// point first, and everyone faces the front.
    /// </summary>
    static ShapedLayout Wedge(Vector2 from, Vector2 to, IReadOnlyList<Vector2> positions, IReadOnlyList<float> radii, Vector2 rear)
    {
        var (along, back, length) = Frame(from, to, rear);
        var centre = (from + to) / 2;
        int n = radii.Count;
        var front = -back;

        int point = Enumerable.Range(0, n).OrderBy(i => Vector2.Dot(positions[i], back)).ThenBy(i => i).First();
        var rest = Enumerable.Range(0, n).Where(i => i != point).OrderBy(i => Vector2.Dot(positions[i], along)).ThenBy(i => i).ToArray();
        int leftCount = rest.Length / 2;
        int[] left = [.. rest.Take(leftCount).OrderBy(i => Vector2.Dot(positions[i], back)).ThenBy(i => i)];
        int[] right = [.. rest.Skip(leftCount).OrderBy(i => Vector2.Dot(positions[i], back)).ThenBy(i => i)];

        // One gap for both arms: the longer arm's last body reaches the drag's end across the front.
        int[] longer = right.Length >= left.Length ? right : left;
        float reach = length / 2 * MathF.Sqrt(2);
        float bodies = 0;
        for (int k = 0; k < longer.Length; k++) bodies += (k == 0 ? radii[point] : radii[longer[k - 1]]) + radii[longer[k]];
        float gap = longer.Length > 0 ? Math.Clamp((reach - bodies) / longer.Length, 0, FormationLayout.MaxSpacing - FormationLayout.MinSpacing) : 0;

        var places = new Vector2[n];
        places[point] = centre;
        LayArm(places, left, point, radii, centre, Vector2.Normalize(back - along), gap);
        LayArm(places, right, point, radii, centre, Vector2.Normalize(back + along), gap);

        return new ShapedLayout(places, [.. radii], [.. places.Select(_ => front)], front);
    }

    /// <summary>
    /// Puts an arm's characters (<paramref name="arm"/>, nearest the point first) down <paramref name="direction"/> from the point, body to body
    /// with <paramref name="gap"/> between.
    /// </summary>
    static void LayArm(Vector2[] places, int[] arm, int point, IReadOnlyList<float> radii, Vector2 apex, Vector2 direction, float gap)
    {
        float distance = 0;
        int previous = point;
        foreach (int i in arm)
        {
            distance += radii[previous] + radii[i] + gap;
            places[i] = apex + direction * distance;
            previous = i;
        }
    }

    #endregion

    /// <summary>
    /// The drag's unit direction, the unit direction toward the formation's back (the side of <paramref name="rear"/>) and the drag's length.
    /// </summary>
    static (Vector2 Along, Vector2 Back, float Length) Frame(Vector2 from, Vector2 to, Vector2 rear)
    {
        var axis = to - from;
        float length = axis.Length();
        var along = length > 1e-3f ? axis / length : Vector2.UnitX;
        var normal = new Vector2(-along.Y, along.X);
        var back = Vector2.Dot(rear - (from + to) / 2, normal) < 0 ? -normal : normal;
        return (along, back, length > 1e-3f ? length : 0);
    }
}

/// <summary>
/// A shaped formation: each character's place, body radius and unit facing (X, Z), in the characters' order, and the way the formation's front
/// faces (a circle's too, though its characters face out).
/// </summary>
public sealed record ShapedLayout(Vector2[] Places, float[] Radii, Vector2[] Facings, Vector2 Front);
