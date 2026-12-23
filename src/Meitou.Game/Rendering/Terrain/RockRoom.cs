using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// How far a rock's surface may move when it is smoothed (<see cref="RockSmoothing"/>, docs/render-terrain.md "Rocks"), from its mesh: at each
/// position the rock's thickness behind the surface, as relief in world units turned a thin ledge or a small rock inside out, and the length of the
/// edges there, as a height read finer than the split edges can carry stands up in spikes. Both go with the geometry normal in the tangent slot, as
/// powers of two: the thickness in w, within the range <see cref="RockSmoothing.Tag"/> is told by, and the edges in the normal's length.
/// </summary>
static class RockRoom
{
    /// <summary>
    /// The powers of two a length is kept between, in mesh units (<c>MeshVertexTess</c> reads them back).
    /// </summary>
    const float LowestPower = -4, HighestPower = 12;

    /// <summary>
    /// The tangent slot of a vertex with geometry normal <paramref name="normal"/>, <paramref name="thickness"/> of rock behind it and edges
    /// <paramref name="spacing"/> long.
    /// </summary>
    public static Vector4 Pack(Vector3 normal, float thickness, float spacing) =>
        new(normal * (0.6f + 0.4f * Share(spacing)), RockSmoothing.Tag - 0.2f + 0.4f * Share(thickness));

    /// <summary>
    /// Where <paramref name="length"/> lies between the lowest and the highest power, 0 to 1.
    /// </summary>
    static float Share(float length) =>
        Math.Clamp((MathF.Log2(Math.Max(length, 1e-6f)) - LowestPower) / (HighestPower - LowestPower), 0, 1);

    /// <summary>
    /// The mean length of the edges that meet at each position.
    /// </summary>
    public static float[] Spacings(Vector3[] positions, int[] triangles)
    {
        var sum = new float[positions.Length];
        var count = new int[positions.Length];
        for (int t = 0; t < triangles.Length; t += 3)
            for (int k = 0; k < 3; k++)
            {
                int a = triangles[t + k], b = triangles[t + (k + 1) % 3];
                float length = Vector3.Distance(positions[a], positions[b]);
                sum[a] += length;
                sum[b] += length;
                count[a]++;
                count[b]++;
            }

        for (int i = 0; i < sum.Length; i++) sum[i] = count[i] > 0 ? sum[i] / count[i] : 0;
        return sum;
    }

    /// <summary>
    /// The way from each position through the rock to its other side, against its geometry normal: to the first triangle met, or where the mesh is
    /// open there (most rocks have no underside) to the end of its bounds. A triangle within a fiftieth of the edges' length
    /// (<paramref name="spacings"/>) is the same surface (a seam not quite closed), not the other side.
    /// </summary>
    public static float[] Thicknesses(Vector3[] positions, int[] triangles, Vector3[] normals, float[] spacings)
    {
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var p in positions) (min, max) = (Vector3.Min(min, p), Vector3.Max(max, p));

        var spheres = new Spheres(positions, triangles);
        var result = new float[positions.Length];
        for (int i = 0; i < result.Length; i++)
        {
            var inward = -normals[i];
            float nearest = BoundsExit(positions[i], inward, min, max), same = spacings[i] / 50;
            for (int from = 0; from < spheres.Count; from += Vector<float>.Count)
            {
                if (!spheres.AnyMet(from, positions[i], inward)) continue;

                int end = Math.Min(from + Vector<float>.Count, spheres.Count);
                for (int t = 3 * from; t < 3 * end; t += 3)
                {
                    int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                    if (a == i || b == i || c == i) continue;
                    if (FloorSurfaces.RayTriangle(positions[i], inward, positions[a], positions[b], positions[c]) is { } hit && hit > same)
                        nearest = Math.Min(nearest, hit);
                }
            }
            result[i] = nearest;
        }
        return result;
    }

    /// <summary>
    /// The triangles' bounding spheres, read several at a time: a ray misses nearly all of a rock's triangles, and testing each in full took most of
    /// a second for the largest meshes.
    /// </summary>
    sealed class Spheres
    {
        /// <summary>
        /// The centres and the squared radii, padded to whole vectors.
        /// </summary>
        readonly float[] _x, _y, _z, _radius2;

        /// <summary>
        /// The triangles.
        /// </summary>
        public int Count { get; }

        /// <summary>
        /// The spheres of <paramref name="triangles"/> (three positions each).
        /// </summary>
        public Spheres(Vector3[] positions, int[] triangles)
        {
            Count = triangles.Length / 3;
            int padded = Count + Vector<float>.Count;
            (_x, _y, _z, _radius2) = (new float[padded], new float[padded], new float[padded], new float[padded]);
            for (int t = 0; t < Count; t++)
            {
                Vector3 a = positions[triangles[3 * t]], b = positions[triangles[3 * t + 1]], c = positions[triangles[3 * t + 2]];
                var centre = (a + b + c) / 3;
                float radius2 = Math.Max(Vector3.DistanceSquared(a, centre),
                    Math.Max(Vector3.DistanceSquared(b, centre), Vector3.DistanceSquared(c, centre)));
                (_x[t], _y[t], _z[t], _radius2[t]) = (centre.X, centre.Y, centre.Z, radius2 * 1.01f);
            }
        }

        /// <summary>
        /// Whether the line through <paramref name="origin"/> along <paramref name="direction"/> (unit) meets any of the spheres from
        /// <paramref name="from"/> on, one vector of them.
        /// </summary>
        public bool AnyMet(int from, Vector3 origin, Vector3 direction)
        {
            var x = new Vector<float>(_x, from) - new Vector<float>(origin.X);
            var y = new Vector<float>(_y, from) - new Vector<float>(origin.Y);
            var z = new Vector<float>(_z, from) - new Vector<float>(origin.Z);
            var along = x * direction.X + y * direction.Y + z * direction.Z;
            var off2 = x * x + y * y + z * z - along * along;
            return Vector.LessThanOrEqualAny(off2, new Vector<float>(_radius2, from));
        }
    }

    /// <summary>
    /// How far a ray from <paramref name="p"/>, inside the bounds, travels to leave them.
    /// </summary>
    static float BoundsExit(Vector3 p, Vector3 direction, Vector3 min, Vector3 max)
    {
        float exit = float.PositiveInfinity;
        for (int axis = 0; axis < 3; axis++)
        {
            float d = direction[axis];
            if (MathF.Abs(d) < 1e-6f) continue;
            exit = Math.Min(exit, ((d > 0 ? max[axis] : min[axis]) - p[axis]) / d);
        }
        return Math.Max(exit, 0);
    }
}
