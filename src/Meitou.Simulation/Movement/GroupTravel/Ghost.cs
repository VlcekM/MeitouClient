using System.Numerics;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// A body that walks a path in advance, in small steps with the walkers' own rules, to find what would stop a real one.
/// </summary>
sealed class Ghost(Vector3 at, int cursor)
{
    /// <summary>
    /// The usual length of a step in units.
    /// </summary>
    public const float StepLength = 3;

    /// <summary>
    /// Where it is.
    /// </summary>
    public Vector3 At = at;

    /// <summary>
    /// The path's point it walks to.
    /// </summary>
    public int Cursor = cursor;

    /// <summary>
    /// The steps in a row without getting on, and the point of the path it was last let past without reaching.
    /// </summary>
    int _stuck, _turned = -1;

    /// <summary>
    /// One step towards the path's next point. The spot where the body is stopped for good, after which it goes on from the next point; else null.
    /// </summary>
    public Vector3? Step(NavmeshWalkability nav, Vector3[] path, int end, float radius, float length)
    {
        var target = path[Cursor];
        var way = new Vector2(target.X - At.X, target.Z - At.Z);
        float left = way.Length();
        if (left <= 1)
        {
            Cursor++;
            _stuck = 0;
            return null;
        }

        var slid = nav.Slide(At, way / left * MathF.Min(length, left), radius);
        var to = At + new Vector3(slid.X, 0, slid.Y);
        bool stands = nav.TryStand(to.X, to.Z, At.Y, out float y);
        float gained = left - Vector2.Distance(new(target.X, target.Z), new(to.X, to.Z));
        if (stands) At = to with { Y = y };
        _stuck = stands && gained > 0.3f ? Math.Max(0, _stuck - 1) : _stuck + 1;
        if (_stuck < 6) return null;

        _stuck = 0;
        // Rubbing along the corner itself is no block: a walker turns for the next point there.
        if (left <= radius + 25 && Cursor + 1 < end && _turned != Cursor)
        {
            _turned = ++Cursor;
            return null;
        }

        // A body pushed against an edge slips past it to one side.
        if (Sidestep(nav, At, way / left, radius) is { } beside)
        {
            At = beside;
            return null;
        }

        var spot = At + new Vector3(way.X / left, 0, way.Y / left) * radius;
        At = target;
        Cursor++;
        return spot;
    }

    /// <summary>
    /// Whether a body of this radius is stopped at a spot too, where a larger one was.
    /// </summary>
    public bool StopsAt(NavmeshWalkability nav, Vector3[] path, int end, float radius, Vector3 spot)
    {
        const float near = 40;
        var from = At;
        for (int k = 0; k < 40 && Cursor < end && Vector3.Distance(from, At) < near; k++)
            if (Step(nav, path, end, radius, StepLength) is { } stopped) return Vector3.Distance(stopped, spot) < near;

        return false;
    }

    /// <summary>
    /// Starts at the beginning of its path again, from the front member's place.
    /// </summary>
    public void Restart(Vector3 at) => (At, Cursor, _stuck, _turned) = (at, 0, 0, -1);

    /// <summary>
    /// Goes on along another path, which starts at <paramref name="from"/>, from where it is; false: that path does not come by here.
    /// </summary>
    public bool MoveOnto(Vector3 from, Vector3[] path)
    {
        const float near = 30;
        float best = near;
        int leg = -1;
        for (int i = 0; i < path.Length; i++)
        {
            var start = i == 0 ? from : path[i - 1];
            float d = SharedWay.SegmentDistance(new(At.X, At.Z), new(start.X, start.Z), new(path[i].X, path[i].Z), out _);
            if (d < best) (best, leg) = (d, i);
        }

        if (leg < 0) return false;

        (Cursor, _stuck, _turned) = (leg, 0, -1);
        return true;
    }

    /// <summary>
    /// How far along the path each of its points is.
    /// </summary>
    public static float[] Lengths(Vector3[] path)
    {
        var lengths = new float[path.Length];
        for (int i = 1; i < path.Length; i++) lengths[i] = lengths[i - 1] + Flat(path[i - 1], path[i]);
        return lengths;
    }

    /// <summary>
    /// How far along the path a body at <paramref name="at"/> is that walks to its point <paramref name="cursor"/>.
    /// </summary>
    public static float Way(Vector3[] path, float[] lengths, int cursor, Vector3 at) =>
        cursor >= path.Length ? lengths[^1] : lengths[cursor] - Flat(at, path[cursor]);

    /// <summary>
    /// How far along the path it is.
    /// </summary>
    public float Way(Vector3[] path, float[] lengths) => Way(path, lengths, Cursor, At);

    /// <summary>
    /// The distance on the X/Z plane.
    /// </summary>
    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    /// <summary>
    /// A place up to about a body to the side of <paramref name="at"/> from which the way on is free; null: none.
    /// </summary>
    static Vector3? Sidestep(NavmeshWalkability nav, Vector3 at, Vector2 way, float radius)
    {
        for (float side = 3; side <= radius + 3; side += 3)
            foreach (int sign in (ReadOnlySpan<int>)[1, -1])
            {
                var across = new Vector2(-way.Y, way.X) * side * sign;
                if (!Step(ref at, across, side * 0.7f, out var beside)) continue;

                var on = beside;
                bool free = true;
                for (int k = 0; k < 4 && free; k++) free = Step(ref on, way * StepLength, StepLength * 0.7f, out on);
                if (free) return beside;
            }

        return null;

        bool Step(ref Vector3 from, Vector2 step, float least, out Vector3 to)
        {
            var slid = nav.Slide(from, step, radius);
            to = from + new Vector3(slid.X, 0, slid.Y);
            if (Vector2.Dot(slid, Vector2.Normalize(step)) < least || !nav.TryStand(to.X, to.Z, from.Y, out float y)) return false;

            to.Y = y;
            return true;
        }
    }
}
