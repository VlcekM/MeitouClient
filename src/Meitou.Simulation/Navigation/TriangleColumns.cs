using System.Numerics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// A run of collision triangles kept as nine coordinate columns (the X, Y and Z of each triangle's first, second and third corner), one entry per
/// triangle, in the order they were gathered (<see cref="ZoneCells"/>).
/// </summary>
internal readonly ref struct TriangleColumns
{
    /// <summary>
    /// The first corners' X.
    /// </summary>
    public readonly ReadOnlySpan<float> Ax;
    /// <summary>
    /// The first corners' Y.
    /// </summary>
    public readonly ReadOnlySpan<float> Ay;
    /// <summary>
    /// The first corners' Z.
    /// </summary>
    public readonly ReadOnlySpan<float> Az;
    /// <summary>
    /// The second corners' X.
    /// </summary>
    public readonly ReadOnlySpan<float> Bx;
    /// <summary>
    /// The second corners' Y.
    /// </summary>
    public readonly ReadOnlySpan<float> By;
    /// <summary>
    /// The second corners' Z.
    /// </summary>
    public readonly ReadOnlySpan<float> Bz;
    /// <summary>
    /// The third corners' X.
    /// </summary>
    public readonly ReadOnlySpan<float> Cx;
    /// <summary>
    /// The third corners' Y.
    /// </summary>
    public readonly ReadOnlySpan<float> Cy;
    /// <summary>
    /// The third corners' Z.
    /// </summary>
    public readonly ReadOnlySpan<float> Cz;

    /// <param name="coords">
    /// The nine columns one after another, each <paramref name="stride"/> long.
    /// </param>
    /// <param name="start">
    /// The run's first entry in every column.
    /// </param>
    /// <param name="count">
    /// The run's triangles.
    /// </param>
    public TriangleColumns(ReadOnlySpan<float> coords, int stride, int start, int count)
    {
        Ax = coords.Slice(start, count);
        Ay = coords.Slice(stride + start, count);
        Az = coords.Slice(2 * stride + start, count);
        Bx = coords.Slice(3 * stride + start, count);
        By = coords.Slice(4 * stride + start, count);
        Bz = coords.Slice(5 * stride + start, count);
        Cx = coords.Slice(6 * stride + start, count);
        Cy = coords.Slice(7 * stride + start, count);
        Cz = coords.Slice(8 * stride + start, count);
    }

    /// <summary>
    /// The run's triangles.
    /// </summary>
    public int Count => Ax.Length;

    /// <summary>
    /// Triangle <paramref name="i"/>'s first corner.
    /// </summary>
    public Vector3 A(int i) => new(Ax[i], Ay[i], Az[i]);

    /// <summary>
    /// Triangle <paramref name="i"/>'s second corner.
    /// </summary>
    public Vector3 B(int i) => new(Bx[i], By[i], Bz[i]);

    /// <summary>
    /// Triangle <paramref name="i"/>'s third corner.
    /// </summary>
    public Vector3 C(int i) => new(Cx[i], Cy[i], Cz[i]);

    /// <summary>
    /// Writes the triangles as points, three a triangle in corner order (the layout of <see cref="Ragdolls.ITriangleVisitor"/>'s runs);
    /// <paramref name="points"/> holds at least three times <see cref="Count"/>.
    /// </summary>
    public void CopyTo(Span<Vector3> points)
    {
        for (int i = 0; i < Count; i++)
        {
            points[3 * i] = A(i);
            points[3 * i + 1] = B(i);
            points[3 * i + 2] = C(i);
        }
    }
}

/// <summary>
/// Takes collision triangles a run of columns at a time (<see cref="RagdollGeometry"/>'s cells, read where they are kept).
/// </summary>
internal interface ITriangleColumnsVisitor
{
    /// <summary>
    /// Takes a run of triangles; the columns are valid only during the call, and the visitor must not ask the geometry again.
    /// </summary>
    void Visit(in TriangleColumns run);
}
