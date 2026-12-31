using System.Numerics;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// The route a group shares. <see cref="Exact"/>: how many points, from the start, lie on the detailed map; the rest is a rough guess.
/// </summary>
sealed record SharedWay(Vector3[] Points, int Exact, int Version)
{
    /// <summary>
    /// Whether part of it is still the rough guess.
    /// </summary>
    public bool IsProvisional => Exact < Points.Length;

    /// <summary>
    /// The distance of <paramref name="p"/> from the line between two points; <paramref name="t"/>: how far along it the nearest place is, 0 to 1.
    /// </summary>
    public static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b, out float t)
    {
        var ab = b - a;
        float l2 = ab.LengthSquared();
        t = l2 < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>
    /// The place on the X/Z plane.
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    /// <summary>
    /// The old route up to where <paramref name="head"/> starts, then the new one, so those behind keep to the way the leader took. Points on a
    /// straight line between their neighbours are dropped.
    /// </summary>
    public static SharedWay After(SharedWay? old, IReadOnlyList<Vector3> head, int exact, int version)
    {
        const float behind = 3000;
        var points = new List<Vector3>();
        if (old is not null)
        {
            int leg = old.Nearest(head[0], out _, out float distance);
            // A leader who stands before where the old route began starts the new one: going there first would turn the route back on itself.
            bool before = leg == 1 && SegmentDistance(Flat(head[0]), Flat(old.Points[0]), Flat(old.Points[1]), out float t) >= 0 && t == 0;
            if (distance < 100 && !before)
            {
                float length = Vector2.Distance(Flat(old.Points[leg - 1]), Flat(head[0]));
                int first = leg - 1;
                while (first > 0 && length < behind) length += Vector2.Distance(Flat(old.Points[first - 1]), Flat(old.Points[first--]));
                for (int i = first; i < leg; i++) points.Add(old.Points[i]);
            }
        }

        int history = points.Count;
        points.AddRange(head);
        int end = exact >= head.Count ? int.MaxValue : exact + history;
        for (int i = points.Count - 2; i > 0; i--)
        {
            // The last turn and the end of the detailed part stay.
            if (i == end - 1 || i > Math.Max(history, 1)) continue;
            if (SegmentDistance(Flat(points[i]), Flat(points[i - 1]), Flat(points[i + 1]), out _) > 2) continue;

            points.RemoveAt(i);
            if (end != int.MaxValue) end--;
        }

        return new SharedWay([.. points], end, version);
    }

    /// <summary>
    /// The index of the end of the leg nearest <paramref name="at"/> (1 or more), the nearest point on it and its distance.
    /// </summary>
    public int Nearest(Vector3 at, out Vector3 on, out float distance)
    {
        var legs = NearestLegs(at, 1);
        (int leg, on, distance) = legs[0];
        return leg;
    }

    /// <summary>
    /// The nearest legs, nearest first, a leg's end index with the point on it nearest <paramref name="at"/>.
    /// </summary>
    public List<(int Leg, Vector3 On, float Distance)> NearestLegs(Vector3 at, int count)
    {
        var legs = new List<(int, Vector3, float)>();
        for (int i = 1; i < Points.Length; i++)
        {
            float d = SegmentDistance(Flat(at), Flat(Points[i - 1]), Flat(Points[i]), out float t);
            var on = Vector3.Lerp(Points[i - 1], Points[i], t);
            // Another floor over or under is not near.
            legs.Add((i, on, d + MathF.Max(0, MathF.Abs(on.Y - at.Y) - 40)));
        }

        legs.Sort((a, b) => a.Item3 != b.Item3 ? a.Item3.CompareTo(b.Item3) : b.Item1.CompareTo(a.Item1));
        if (legs.Count > count) legs.RemoveRange(count, legs.Count - count);
        return legs;
    }

    /// <summary>
    /// How far along each point is; worked out at the first need.
    /// </summary>
    float[]? _lengths;

    float[] Lengths
    {
        get
        {
            if (_lengths is { } known) return known;

            var lengths = new float[Points.Length];
            for (int i = 1; i < lengths.Length; i++) lengths[i] = lengths[i - 1] + Vector2.Distance(Flat(Points[i - 1]), Flat(Points[i]));
            return _lengths = lengths;
        }
    }

    /// <summary>
    /// The length of the whole route on the X/Z plane.
    /// </summary>
    public float Whole => Lengths[^1];

    /// <summary>
    /// How far along the route the point nearest <paramref name="at"/> lies. Where the route comes back beside itself, the place nearest
    /// <paramref name="last"/>, the one found before, unless the member has clearly left that one.
    /// </summary>
    public float Along(Vector3 at, float? last)
    {
        const float beside = 40, most = 100;
        var p = Flat(at);
        float length = 0, best = float.MaxValue, found = 0;
        if (last is { } near)
        {
            // Any place farther from the last one counts at least the most on top, so nothing beyond these legs is better than one that counts less.
            var lengths = Lengths;
            int first = Array.BinarySearch(lengths, near - beside - most), i = Math.Max(1, first < 0 ? ~first : first);
            for (; i < lengths.Length && lengths[i - 1] <= near + beside + most; i++) Look(i, lengths[i - 1]);
            if (best < most) return found;

            (best, found) = (float.MaxValue, 0);
        }

        for (int i = 1; i < Points.Length; i++) length = Look(i, length);
        return found;

        float Look(int i, float length)
        {
            var (a, b) = (Flat(Points[i - 1]), Flat(Points[i]));
            float leg = Vector2.Distance(a, b);
            float off = SegmentDistance(p, a, b, out float t);
            // Those behind where the route begins are that much farther back.
            float along = i == 1 && t == 0 ? -off : length + leg * t;
            float score = last is { } before ? off + Math.Clamp(MathF.Abs(along - before) - beside, 0, most) : off;
            if (score < best) (best, found) = (score, along);
            return length + leg;
        }
    }

    /// <summary>
    /// The length of a path on the X/Z plane.
    /// </summary>
    public static float Length(IReadOnlyList<Vector3> points)
    {
        float l = 0;
        for (int i = 1; i < points.Count; i++) l += Vector2.Distance(Flat(points[i - 1]), Flat(points[i]));
        return l;
    }
}
