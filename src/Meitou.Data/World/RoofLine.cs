using System.Numerics;
using Meitou.Data.Fcs;

namespace Meitou.Data.World;

/// <summary>
/// Christmas lights follow the outside of the drawn roof. The interior's convex hull bounds the search but bridges recessed walls
/// and can extend well above a tower's parapet.
/// </summary>
public sealed class RoofLine
{
    /// <summary>
    /// The strings, each from one hanging point to the next, in world space.
    /// </summary>
    public IReadOnlyList<(Vector3 From, Vector3 To)> Strings => _strings;

    /// <summary>
    /// The strings found.
    /// </summary>
    readonly List<(Vector3 From, Vector3 To)> _strings = [];

    /// <summary>
    /// The highest drawn surface over each cell of the ground plane, row by row; NaN for none.
    /// </summary>
    readonly float[] _tops;

    /// <summary>
    /// The least corner of the cells, and how many there are along X and Z.
    /// </summary>
    readonly (Vector2 Min, int Columns, int Rows) _grid;

    /// <summary>
    /// Surfaces under this height are the building's base or a porch, no roof.
    /// </summary>
    readonly float _lowest;

    /// <summary>
    /// The side of a cell, world units.
    /// </summary>
    const float Cell = 2;

    /// <summary>
    /// Padding around the footprint for overhanging roofs, world units.
    /// </summary>
    const float Reach = 60;

    /// <summary>
    /// The drop below the hooks needed for string clearance, world units.
    /// </summary>
    const float RimDrop = 5;

    /// <summary>
    /// How high over the building's floor a roof starts, world units: a little over a man.
    /// </summary>
    const float LowestRoof = 22;

    /// <summary>
    /// About how long the strings are, and the shortest that hangs, world units.
    /// </summary>
    const float LongestString = 40, ShortestString = 8;

    /// <summary>
    /// The most strings along one straight run.
    /// </summary>
    const int MostStrings = 8;

    /// <summary>
    /// The steepest string, height over length: ends further apart in height hang from two levels of the building, and that string is left out.
    /// </summary>
    const float SteepestString = 0.5f;

    /// <summary>
    /// How far a string stands out from the rim and over it, world units.
    /// </summary>
    const float Clear = 1.5f;

    /// <summary>
    /// How far out from the rim a string goes at most to clear a round roof, world units.
    /// </summary>
    const float MostPush = 6;

    /// <summary>
    /// The strings of the building placed at <paramref name="position"/> / <paramref name="rotation"/> round <paramref name="footprint"/> (world
    /// X/Z), whose floor is at <paramref name="floor"/>. Its own exterior parts count, not its doors.
    /// </summary>
    public static RoofLine For(GameDatabase db, GameRecord building, string placementId, Vector3 position, Quaternion rotation,
        InteriorCollisions meshes, Vector2[] footprint, float floor)
    {
        var line = new RoofLine(footprint, floor + LowestRoof);
        foreach (var p in WorldObjectLayout.Building(db, building, placementId, position, rotation))
            if (p.Owner == building) line.Add(meshes.RenderTriangles(p.MeshPath), p.Transform);

        line.Hang();
        return line;
    }

    /// <summary>
    /// An empty map over <paramref name="footprint"/> and <see cref="Reach"/> round it.
    /// </summary>
    RoofLine(Vector2[] footprint, float lowest)
    {
        _lowest = lowest;
        var min = new Vector2(footprint.Min(p => p.X), footprint.Min(p => p.Y)) - new Vector2(Reach);
        var max = new Vector2(footprint.Max(p => p.X), footprint.Max(p => p.Y)) + new Vector2(Reach);
        _grid = (min, (int)MathF.Ceiling((max.X - min.X) / Cell) + 1, (int)MathF.Ceiling((max.Y - min.Y) / Cell) + 1);
        _tops = new float[_grid.Columns * _grid.Rows];
        Array.Fill(_tops, float.NaN);
    }

    /// <summary>
    /// Marks the height of each triangle of <paramref name="corners"/> placed with <paramref name="transform"/> in the cells it covers.
    /// </summary>
    void Add(Vector3[] corners, Matrix4x4 transform)
    {
        for (int i = 0; i + 2 < corners.Length; i += 3)
        {
            var a = Vector3.Transform(corners[i], transform);
            var b = Vector3.Transform(corners[i + 1], transform);
            var c = Vector3.Transform(corners[i + 2], transform);
            var min = (Vector2.Min(new(a.X, a.Z), Vector2.Min(new(b.X, b.Z), new(c.X, c.Z))) - _grid.Min) / Cell;
            var max = (Vector2.Max(new(a.X, a.Z), Vector2.Max(new(b.X, b.Z), new(c.X, c.Z))) - _grid.Min) / Cell;
            for (int row = Math.Max(0, (int)MathF.Ceiling(min.Y)); row <= Math.Min(_grid.Rows - 1, (int)MathF.Floor(max.Y)); row++)
            {
                for (int column = Math.Max(0, (int)MathF.Ceiling(min.X)); column <= Math.Min(_grid.Columns - 1, (int)MathF.Floor(max.X)); column++)
                    Mark(row * _grid.Columns + column, a, b, c, _grid.Min + new Vector2(column, row) * Cell);
            }
        }
    }

    /// <summary>
    /// Raises cell <paramref name="cell"/> to the triangle's height over its point <paramref name="at"/>, where the triangle covers it.
    /// </summary>
    void Mark(int cell, Vector3 a, Vector3 b, Vector3 c, Vector2 at)
    {
        float area = (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
        if (MathF.Abs(area) < 1e-6f) return;

        float v = ((at.X - a.X) * (c.Z - a.Z) - (at.Y - a.Z) * (c.X - a.X)) / area;
        float w = ((b.X - a.X) * (at.Y - a.Z) - (b.Z - a.Z) * (at.X - a.X)) / area;
        if (v < 0 || w < 0 || v + w > 1) return;

        float height = a.Y + v * (b.Y - a.Y) + w * (c.Y - a.Y);
        if (!(_tops[cell] >= height)) _tops[cell] = height;
    }

    /// <summary>
    /// The roof's height over <paramref name="at"/>; null where no roof is drawn.
    /// </summary>
    float? Top(Vector2 at)
    {
        var cell = (at - _grid.Min) / Cell;
        int column = (int)MathF.Round(cell.X);
        int row = (int)MathF.Round(cell.Y);
        if (column < 0 || row < 0 || column >= _grid.Columns || row >= _grid.Rows) return null;

        float top = _tops[row * _grid.Columns + column];
        return top >= _lowest ? top : null;
    }

    /// <summary>
    /// Trace the roof above the sloping walls. The median discounts narrow ledges and rooftop details.
    /// </summary>
    void Hang()
    {
        var heights = _tops
            .Where(y => y >= _lowest)
            .ToArray();
        if (heights.Length == 0) return;

        Array.Sort(heights);
        float deck = heights[heights.Length / 2] - Cell / 2;
        var outline = RoofOutline.Trace(_tops, _grid.Columns, deck);
        if (outline.Count < 3) return;

        var points = Hooks(outline);
        Connect(points);
    }

    /// <summary>
    /// Space hooks along straight runs, sharing one hook at each change of direction. Outline coordinates are in cells.
    /// </summary>
    List<Hook?> Hooks(List<Vector2> outline)
    {
        var points = new List<Hook?>();
        for (int i = 0; i < outline.Count; i++)
        {
            var previous = outline[(i + outline.Count - 1) % outline.Count];
            var a = outline[i];
            var b = outline[(i + 1) % outline.Count];
            var outward = Outward(a, b);
            points.Add(Rim(_grid.Min + a * Cell, Vector2.Normalize(Outward(previous, a) + outward)));

            float length = Vector2.Distance(a, b) * Cell;
            int count = Math.Clamp((int)MathF.Round(length / LongestString), 1, MostStrings);
            for (int j = 1; j < count; j++) points.Add(Rim(_grid.Min + Vector2.Lerp(a, b, j / (float)count) * Cell, outward));
        }

        return points;
    }

    /// <summary>
    /// Move shared hooks out for clearance before hanging either neighbouring string.
    /// </summary>
    void Connect(List<Hook?> points)
    {
        // On a round roof a straight string between two points of the rim runs through it: its ends stand out until it clears the roof.
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i] is not { } from || points[(i + 1) % points.Count] is not { } to) continue;

            float push = Overlap(from, to);
            from.Push = MathF.Max(from.Push, push);
            to.Push = MathF.Max(to.Push, push);
        }

        for (int i = 0; i < points.Count; i++)
        {
            if (points[i] is not { } from || points[(i + 1) % points.Count] is not { } to || !Hangs(from.At, to.At)) continue;

            _strings.Add((from.At, to.At));
        }
    }

    /// <summary>
    /// A point of the rim a string hangs from, the way out from the building there, and how far it stands out further for its strings to clear the
    /// roof.
    /// </summary>
    sealed class Hook(Vector3 rim, Vector2 outward)
    {
        /// <summary>
        /// How far it stands out from the rim, world units.
        /// </summary>
        public float Push { get; set; }

        /// <summary>
        /// Where it is.
        /// </summary>
        public Vector3 At => Out(Push);

        /// <summary>
        /// Where it would be <paramref name="push"/> out from the rim.
        /// </summary>
        public Vector3 Out(float push) => rim + new Vector3(outward.X, 0, outward.Y) * push;
    }

    /// <summary>
    /// How far out both ends of a string must stand for the string to clear the roof between them; 0 when it would take more than
    /// <see cref="MostPush"/>, beside a higher part of the building.
    /// </summary>
    float Overlap(Hook from, Hook to)
    {
        for (float push = 0; push <= MostPush; push += Cell / 2)
            if (Clears(from.Out(push), to.Out(push))) return push;

        return 0;
    }

    /// <summary>
    /// Whether the string from <paramref name="a"/> to <paramref name="b"/> passes beside the roof: no roof under it that its slack would touch.
    /// </summary>
    bool Clears(Vector3 a, Vector3 b)
    {
        for (int k = 1; k < 8; k++)
        {
            var p = Vector3.Lerp(a, b, k / 8f);
            if (Top(new Vector2(p.X, p.Z)) is { } top && top > p.Y - RimDrop) return false;
        }

        return true;
    }

    /// <summary>
    /// The outward normal of the roof's edge from <paramref name="a"/> to <paramref name="b"/>.
    /// </summary>
    static Vector2 Outward(Vector2 a, Vector2 b) => Vector2.Normalize(new Vector2(b.Y - a.Y, a.X - b.X));

    /// <summary>
    /// Whether a string can hang between two points: they are apart, and not too steep.
    /// </summary>
    static bool Hangs(Vector3 a, Vector3 b)
    {
        float length = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
        return length >= ShortestString && MathF.Abs(a.Y - b.Y) <= SteepestString * length;
    }

    /// <summary>
    /// Pick the crest of the parapet just inside the outline, allowing for the straightened edge and the width of the wall cap.
    /// </summary>
    Hook? Rim(Vector2 at, Vector2 outward)
    {
        float height = float.NegativeInfinity;
        for (int i = -2; i <= 8; i++)
        {
            if (Top(at - outward * (i * Cell)) is { } y) height = MathF.Max(height, y);
        }

        if (!float.IsFinite(height)) return null;

        var rim = at + outward * Clear;
        return new Hook(new Vector3(rim.X, height + Clear, rim.Y), outward);
    }
}
