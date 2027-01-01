using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.World;

namespace Meitou.Simulation.Population;

/// <summary>
/// The placed towns of some types in a grid of cells, for the nearest-town questions asked for every character's look (<c>AiSystem.TownAt</c>) and
/// every seat of a search (<see cref="Construction.TownLookup.NearestKey"/>): the answer of a scan of every site, found by walking the cells outward
/// from the point.
/// Made for one state of the sites (<see cref="Version"/>: a replacement changes a site's type); derived, not saved or hashed.
/// </summary>
internal sealed class TownSiteIndex
{
    #region Build

    /// <summary>
    /// The side of a cell, in world units.
    /// </summary>
    readonly float _cellSize;

    /// <summary>
    /// The state of the sites it was made for. A changed roster or centre requires a new index.
    /// </summary>
    public long Version { get; }

    /// <summary>
    /// The site positions in the sites list of each cell (ascending), by column then row from the first cell; null for an empty cell.
    /// </summary>
    readonly int[]?[] _cells;

    /// <summary>
    /// The ground-plane centre of each site, by its position in the sites list.
    /// </summary>
    readonly Vector2[] _centres;

    /// <summary>
    /// The first cell's column and row, and the columns and rows of the grid.
    /// </summary>
    readonly int _minX, _minY, _columns, _rows;

    /// <summary>
    /// Indexes the sites whose town <paramref name="counts"/> takes, as <paramref name="version"/> stands.
    /// </summary>
    public TownSiteIndex(IReadOnlyList<TownSite> sites, int version, Predicate<TownData> counts)
        : this(version, sites.Count, i => new Vector2(sites[i].Position.X, sites[i].Position.Z), i => counts(sites[i].Town)) { }

    /// <summary>
    /// Nearest of a changing list of centres, in list order for ties. Concurrent readers can share a finished index for this revision.
    /// </summary>
    internal static (int Position, float D2) Nearest<T>(ref TownSiteIndex? cache, long version, IReadOnlyList<T> sites,
        Func<T, Vector2> centre, Vector2 at)
    {
        var index = Volatile.Read(ref cache);
        if (index is null || index.Version != version)
        {
            index = Build(version, sites, centre);
            Volatile.Write(ref cache, index);
        }

        return index.Nearest(at);
    }

    /// <summary>
    /// Capture the source list only on rebuild.
    /// </summary>
    static TownSiteIndex Build<T>(long version, IReadOnlyList<T> sites, Func<T, Vector2> centre) =>
        new(version, sites.Count, i => centre(sites[i]), null);

    /// <summary>
    /// The level sites use 2000-unit cells. Use coarser cells for outposts and nests so a rebuild spans at most 32 by 32 cells in the world.
    /// </summary>
    TownSiteIndex(long version, int count, Func<int, Vector2> centre, Predicate<int>? counts)
    {
        Version = version;
        _cellSize = counts is null ? 2 * WorldLayout.ZoneSize : 2000;
        _centres = new Vector2[count];
        var eligible = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            _centres[i] = centre(i);
            if (counts is null || counts(i)) eligible.Add(i);
        }

        if (eligible.Count == 0)
        {
            _cells = [];
            return;
        }

        _minX = eligible.Min(i => CellOf(_centres[i].X));
        _minY = eligible.Min(i => CellOf(_centres[i].Y));
        _columns = eligible.Max(i => CellOf(_centres[i].X)) - _minX + 1;
        _rows = eligible.Max(i => CellOf(_centres[i].Y)) - _minY + 1;

        // A short list is cheaper to visit directly. Outlying coordinates from a save must not cause an unbounded grid allocation.
        bool direct = eligible.Count <= 32 || _columns <= 0 || _rows <= 0 || (long)_columns * _rows > 65536;
        _cells = direct ? [[.. eligible]] : Fill(eligible);
    }

    /// <summary>
    /// The cells with their sites: each list in the order of the sites list.
    /// </summary>
    int[]?[] Fill(List<int> eligible)
    {
        var lists = new List<int>?[_columns * _rows];
        foreach (int i in eligible)
        {
            int cell = (CellOf(_centres[i].X) - _minX) * _rows + CellOf(_centres[i].Y) - _minY;
            (lists[cell] ??= []).Add(i);
        }

        return [.. lists.Select(list => list?.ToArray())];
    }

    /// <summary>
    /// The column or row a coordinate falls in.
    /// </summary>
    int CellOf(float v) => (int)MathF.Floor(v / _cellSize);

    #endregion

    #region Nearest

    /// <summary>
    /// The site nearest <paramref name="at"/> by its centre's squared distance: its position in the sites list (the lowest of equal ones, as a scan
    /// that keeps the first strictly nearer would find) and the distance; -1 when no site counts.
    /// </summary>
    public (int Position, float D2) Nearest(Vector2 at)
    {
        if (_cells.Length == 0) return (-1, float.MaxValue);

        var best = (Position: -1, D2: float.MaxValue);
        if (_cells.Length == 1)
        {
            Visit(at, 0, ref best);
            return best;
        }

        int cx = CellOf(at.X), cy = CellOf(at.Y);
        int first = Math.Max(Math.Max(_minX - cx, cx - (_minX + _columns - 1)), Math.Max(_minY - cy, cy - (_minY + _rows - 1)));
        int last = Math.Max(Math.Max(Math.Abs(cx - _minX), Math.Abs(cx - (_minX + _columns - 1))),
            Math.Max(Math.Abs(cy - _minY), Math.Abs(cy - (_minY + _rows - 1))));

        for (int ring = Math.Max(0, first); ring <= last; ring++)
        {
            if (best.Position >= 0 && RingBound(ring) > best.D2) break;

            ScanRing(at, cx, cy, ring, ref best);
        }

        return best;
    }

    /// <summary>
    /// The least squared distance from the point to a site in a cell <paramref name="ring"/> cells (by the larger of the column and row steps) from
    /// its own: a whole cell lies between them for each ring past the first (less a unit for rounding).
    /// </summary>
    float RingBound(int ring)
    {
        if (ring <= 1) return 0;

        float gap = (ring - 1) * _cellSize - 1;
        return gap * gap;
    }

    /// <summary>
    /// Looks at the sites in the cells of one ring round (<paramref name="cx"/>, <paramref name="cy"/>) that lie in the grid.
    /// </summary>
    void ScanRing(Vector2 at, int cx, int cy, int ring, ref (int Position, float D2) best)
    {
        int x0 = Math.Max(cx - ring, _minX), x1 = Math.Min(cx + ring, _minX + _columns - 1);
        int y0 = Math.Max(cy - ring, _minY), y1 = Math.Min(cy + ring, _minY + _rows - 1);
        for (int x = x0; x <= x1; x++)
        {
            bool edgeColumn = Math.Abs(x - cx) == ring;
            for (int y = y0; y <= y1; y++)
            {
                if (edgeColumn || Math.Abs(y - cy) == ring) Visit(at, (x - _minX) * _rows + y - _minY, ref best);
            }
        }
    }

    /// <summary>
    /// Takes the sites of one cell that are nearer than the best so far, or as near with a lower position.
    /// </summary>
    void Visit(Vector2 at, int cell, ref (int Position, float D2) best)
    {
        if (_cells[cell] is not { } sites) return;

        foreach (int i in sites)
        {
            float d2 = Vector2.DistanceSquared(at, _centres[i]);
            if (d2 < best.D2 || d2 == best.D2 && i < best.Position) best = (i, d2);
        }
    }

    #endregion
}
