using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Where the tessellated terrain patches meet plain ones (docs/render-terrain.md "Rocks", steep cliffside relief): the plain patches' squares, and
/// per tessellated patch the sides that touch one, so the steep cliffside relief fades out there (<c>seamFade</c>) and both meet on the same unsplit,
/// unraised edge. A side next to a patch not drawn (culled) stays open: nothing shows a crack there.
/// </summary>
sealed class PatchSeams
{
    /// <summary>
    /// The points tested per side, evenly spaced: a neighbour down to an eighth of the side is found (CDLOD neighbours differ by a level or two).
    /// </summary>
    const int SamplesPerSide = 8;

    /// <summary>
    /// The plain patches' squares by side length and cell (the square's origin over its side, from the world's corner).
    /// </summary>
    readonly HashSet<(float Size, long X, long Z)> _plain = [];

    /// <summary>
    /// The side lengths in <see cref="_plain"/>.
    /// </summary>
    readonly List<float> _sizes = [];

    /// <summary>
    /// Forgets the plain squares (a new frame's split).
    /// </summary>
    public void Clear()
    {
        _plain.Clear();
        _sizes.Clear();
    }

    /// <summary>
    /// Notes a plain patch: <paramref name="node"/> (x0, z0, size, cells) drawn whole (<paramref name="part"/> 0) or a quarter (1..4).
    /// </summary>
    public void AddPlain(Vector4 node, int part)
    {
        var (x0, z0, s) = Square(node, part);
        if (!_sizes.Contains(s)) _sizes.Add(s);
        _plain.Add((s, Cell(x0, s), Cell(z0, s)));
    }

    /// <summary>
    /// The push value <c>uEdges</c> for a tessellated patch: the sides of its square that touch a plain one (bits 1 -X, 2 +X, 4 -Z, 8 +Z) plus 16
    /// times <paramref name="part"/>; 0 when none does.
    /// </summary>
    public float Encode(Vector4 node, int part)
    {
        if (_plain.Count == 0) return 0;

        var (x0, z0, s) = Square(node, part);
        float step = s * 0.01f;
        int sides = 0;
        if (SideTouchesPlain(x0 - step, z0, 0, 1, s)) sides |= 1;
        if (SideTouchesPlain(x0 + s + step, z0, 0, 1, s)) sides |= 2;
        if (SideTouchesPlain(x0, z0 - step, 1, 0, s)) sides |= 4;
        if (SideTouchesPlain(x0, z0 + s + step, 1, 0, s)) sides |= 8;

        return sides == 0 ? 0 : sides + 16 * part;
    }

    /// <summary>
    /// Whether a point of the line from (<paramref name="x"/>, <paramref name="z"/>) along (<paramref name="dx"/>, <paramref name="dz"/>) for
    /// <paramref name="length"/> lies in a plain square.
    /// </summary>
    bool SideTouchesPlain(float x, float z, float dx, float dz, float length)
    {
        for (int k = 0; k < SamplesPerSide; k++)
        {
            float t = (k + 0.5f) / SamplesPerSide * length;
            if (InPlain(x + dx * t, z + dz * t)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether (<paramref name="x"/>, <paramref name="z"/>) lies in a plain square.
    /// </summary>
    bool InPlain(float x, float z)
    {
        foreach (float s in _sizes)
            if (_plain.Contains((s, Cell(x, s), Cell(z, s)))) return true;

        return false;
    }

    /// <summary>
    /// The square a draw covers: the node's, or the quarter <paramref name="part"/> - 1 (bit 0 the +X half, bit 1 the +Z half).
    /// </summary>
    static (float X0, float Z0, float Size) Square(Vector4 node, int part)
    {
        if (part == 0) return (node.X, node.Y, node.Z);

        float half = node.Z / 2;
        int q = part - 1;
        return (node.X + (q & 1) * half, node.Y + (q >> 1) * half, half);
    }

    /// <summary>
    /// The cell of side <paramref name="size"/> holding coordinate <paramref name="v"/>, counted from the world's corner.
    /// </summary>
    static long Cell(float v, float size) => (long)Math.Floor((v + (double)WorldLayout.HalfWorldSize) / size + 1e-6);
}
