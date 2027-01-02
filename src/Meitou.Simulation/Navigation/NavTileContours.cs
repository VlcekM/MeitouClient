using System.Numerics;
using DotRecast.Core;
using DotRecast.Recast;
using static DotRecast.Recast.RcRecast;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Outlines a tile with pooled edge masks and raw points. Adapted from DotRecast's RcContours (zlib licence, THIRD_PARTY_NOTICES.md).
/// DotRecast handles tiles with holes, including the choice and insertion of their bridges.
/// </summary>
internal sealed class NavTileContours(RcCompactHeightfield field) : IDisposable
{
    /// <summary>
    /// Only this set owns rented arrays. A fallback set belongs to DotRecast.
    /// </summary>
    readonly RcContourSet _set = new();

    /// <summary>
    /// Indices of the corners selected from the current raw outline.
    /// </summary>
    readonly List<int> _selected = new(32);

    /// <summary>
    /// Builds one outline set. The raw points must remain available until the tile's contour joints have been inserted.
    /// </summary>
    public RcContourSet Build(RcContext ctx, float maxError, int maxEdgeLength)
    {
        SetBounds(maxError);
        int[] edges = NavTilePool.Ints.Rent(field.spanCount);
        try
        {
            MarkEdges(edges);
            if (Trace(edges, maxEdgeLength)) return _set;
        }
        finally
        {
            NavTilePool.Ints.Return(edges);
        }

        return RcContours.BuildContours(ctx, field, maxError, maxEdgeLength, 1);
    }

    /// <summary>
    /// Releases the raw outlines, including partial results when DotRecast took over or the partition failed.
    /// </summary>
    public void Dispose()
    {
        foreach (var contour in _set.conts) NavTilePool.Ints.Return(contour.rverts);
        _set.conts.Clear();
    }

    /// <summary>
    /// Removes the padded border from the tile bounds and dimensions.
    /// </summary>
    void SetBounds(float maxError)
    {
        _set.bmin = field.bmin;
        _set.bmax = field.bmax;
        float pad = field.borderSize * field.cs;
        _set.bmin.X += pad;
        _set.bmin.Z += pad;
        _set.bmax.X -= pad;
        _set.bmax.Z -= pad;
        _set.cs = field.cs;
        _set.ch = field.ch;
        _set.width = field.width - 2 * field.borderSize;
        _set.height = field.height - 2 * field.borderSize;
        _set.borderSize = field.borderSize;
        _set.maxError = maxError;
    }

    /// <summary>
    /// One bit per direction leaving the region. All spans, including the border and unassigned ones, overwrite their previous masks.
    /// </summary>
    void MarkEdges(int[] edges)
    {
        for (int z = 0; z < field.height; z++)
        {
            for (int x = 0; x < field.width; x++)
            {
                var cell = field.cells[x + z * field.width];
                for (int i = cell.index; i < cell.index + cell.count; i++)
                {
                    int region = field.spans[i].reg;
                    edges[i] = 0;
                    if (region == 0 || (region & RC_BORDER_REG) != 0) continue;

                    for (int dir = 0; dir < 4; dir++)
                    {
                        int next = NavTileRegions.Neighbour(field, x, z, i, dir);
                        if (next < 0 || field.spans[next].reg != region) edges[i] |= 1 << dir;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Walks boundaries in cell order. Recast rounds the signed area before deciding whether a contour is a hole.
    /// </summary>
    bool Trace(int[] edges, int maxEdgeLength)
    {
        for (int z = 0; z < field.height; z++)
        {
            for (int x = 0; x < field.width; x++)
            {
                var cell = field.cells[x + z * field.width];
                for (int i = cell.index; i < cell.index + cell.count; i++)
                {
                    if (edges[i] is 0 or 15)
                    {
                        edges[i] = 0;
                        continue;
                    }

                    var contour = Outline(edges, x, z, i, maxEdgeLength);
                    if (contour is null) continue;

                    _set.conts.Add(contour);
                    if ((NavUncoveredArea.Doubled(contour) + 1) / 2 < 0) return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Simplifies in padded coordinates to keep the floating point rounding of Recast's distances. The contour takes ownership of the raw points.
    /// </summary>
    RcContour? Outline(int[] edges, int x, int z, int i, int maxEdgeLength)
    {
        int[] raw = NavTilePool.Ints.Rent(1024);
        try
        {
            int count = Walk(edges, x, z, i, ref raw);
            var simplify = new NavContourSimplifier(raw.AsSpan(0, count * 4), _selected);
            if (!simplify.Select(_set.maxError, maxEdgeLength)) return null;

            for (int j = 0; j < count * 4; j += 4)
            {
                raw[j] -= field.borderSize;
                raw[j + 2] -= field.borderSize;
            }

            var contour = new RcContour
            {
                area = field.areas[i],
                reg = field.spans[i].reg,
                nverts = _selected.Count,
                verts = simplify.Vertices(),
                nrverts = count,
                rverts = raw
            };
            raw = [];
            return contour;
        }
        finally
        {
            if (raw.Length > 0) NavTilePool.Ints.Return(raw);
        }
    }

    /// <summary>
    /// Recast's boundary walk starts on the first marked side. Turn clockwise after a corner, counterclockwise after crossing a cell.
    /// </summary>
    int Walk(int[] edges, int x, int z, int start, ref int[] raw)
    {
        int first = BitOperations.TrailingZeroCount((uint)edges[start]);
        int dir = first;
        int i = start;
        int count = 0;
        for (int step = 1; step < 40000; step++)
        {
            int next = NavTileRegions.Neighbour(field, x, z, i, dir);
            if ((edges[i] & (1 << dir)) != 0)
            {
                if (count * 4 == raw.Length) Grow(ref raw);

                int flags = next < 0 ? 0 : field.spans[next].reg;
                if (next >= 0 && field.areas[start] != field.areas[next]) flags |= RC_AREA_BORDER;

                raw[count * 4] = dir is 1 or 2 ? x + 1 : x;
                raw[count * 4 + 1] = CornerHeight(x, z, i, dir, next);
                raw[count * 4 + 2] = dir is 0 or 1 ? z + 1 : z;
                raw[count * 4 + 3] = flags;
                count++;
                edges[i] &= ~(1 << dir);
                dir = (dir + 1) & 3;
            }
            else
            {
                if (next < 0) break;

                i = next;
                x += GetDirOffsetX(dir);
                z += GetDirOffsetY(dir);
                dir = (dir + 3) & 3;
            }

            if (i == start && dir == first) break;
        }

        return count;
    }

    /// <summary>
    /// Highest corner reachable from either side. Omit Recast's optional border-vertex removal flag because
    /// <see cref="NavContourJoints.KeepBorderVertices"/> clears it unconditionally before triangulation.
    /// </summary>
    int CornerHeight(int x, int z, int i, int dir, int next)
    {
        int other = (dir + 1) & 3;
        int height = field.spans[i].y;
        height = Raise(height, next, x, z, dir, other);
        return Raise(height, NavTileRegions.Neighbour(field, x, z, i, other), x, z, other, dir);
    }

    /// <summary>
    /// Includes a connected neighbour and the diagonal reached through it.
    /// </summary>
    int Raise(int height, int next, int x, int z, int dir, int other)
    {
        if (next < 0) return height;

        height = Math.Max(height, field.spans[next].y);
        int diagonal = NavTileRegions.Neighbour(field, x + GetDirOffsetX(dir), z + GetDirOffsetY(dir), next, other);
        return diagonal < 0 ? height : Math.Max(height, field.spans[diagonal].y);
    }

    /// <summary>
    /// Doubles a full outline buffer.
    /// </summary>
    static void Grow(ref int[] raw)
    {
        int[] larger = NavTilePool.Ints.Rent(raw.Length * 2);
        raw.CopyTo(larger, 0);
        NavTilePool.Ints.Return(raw);
        raw = larger;
    }
}
