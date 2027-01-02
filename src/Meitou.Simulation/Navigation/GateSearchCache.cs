using System.Buffers;
using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Many gate searches walk the same polygons toward different goals. Their mesh, closed doors and footprint are fixed for the pass.
/// Keep each polygon's portals in expansion order and index the current search's nodes directly by zone and polygon.
/// </summary>
internal sealed class GateSearchCache(NavQuery query, float footprint) : IDisposable
{
    /// <summary>
    /// A portal and its destination. A narrow portal can still be taken from a squeezed start.
    /// </summary>
    internal readonly record struct Portal(NavRef To, Vector3 Left, Vector3 Right, byte Area, bool Narrow);

    /// <summary>
    /// One polygon's cached portals and current node. Index zero means unset for both.
    /// </summary>
    struct Entry
    {
        /// <summary>
        /// First portal plus one, including for a polygon with no exits.
        /// </summary>
        public int First;

        /// <summary>
        /// Number of portals, in the same order as the ordinary search.
        /// </summary>
        public int Count;

        /// <summary>
        /// Node index plus the search's base, so a new search need not clear every zone.
        /// </summary>
        public int Node;
    }

    /// <summary>
    /// Recycle the cache between searches once it holds this many entries or portals. A pass can span thousands of zones.
    /// </summary>
    const int RecycleAt = 768 * 1024;

    /// <summary>
    /// Per-polygon entries, rented only for zones a search reaches.
    /// </summary>
    readonly Entry[]?[] _zones = new Entry[]?[query.World.ZoneCount];

    /// <summary>
    /// Total rented entries.
    /// </summary>
    int _entries;

    /// <summary>
    /// Portal slots per page. Each polygon fits entirely on one page so its exits can be read as a span.
    /// </summary>
    const int PageSize = 8192;

    /// <summary>
    /// Pages in expansion order. Growing the cache never copies previously expanded polygons.
    /// </summary>
    readonly List<Portal[]> _pages = [];

    /// <summary>
    /// Current write page.
    /// </summary>
    int _page;

    /// <summary>
    /// Slots written in the current page.
    /// </summary>
    int _used;

    /// <summary>
    /// Logical portal offset, counting the unused tail of each completed page.
    /// </summary>
    int Offset => _page * PageSize + _used;

    /// <summary>
    /// The start of this search's node indices. Every previous search's indices fall below this.
    /// </summary>
    int _first = 1;

    /// <summary>
    /// The first unused node index for the next search.
    /// </summary>
    int _next = 1;

    /// <summary>
    /// Which slots have at least one node in the current search.
    /// </summary>
    readonly bool[] _visited = new bool[query.World.ZoneCount];

    /// <summary>
    /// The slots to inspect for border dependencies, once each in order of first discovery.
    /// </summary>
    readonly List<int> _reached = [];

    /// <summary>
    /// Keeps the cached geometry and invalidates every node index. Recycle before the next search could overflow its indices.
    /// </summary>
    public void Begin()
    {
        if (_entries >= RecycleAt || Offset >= RecycleAt || _next > int.MaxValue / 2) Clear();

        foreach (int slot in _reached) _visited[slot] = false;
        _reached.Clear();
        _first = _next;
    }

    /// <summary>
    /// This search's node index, negative if the polygon has not been reached yet.
    /// </summary>
    public int NodeAt(NavRef face) => (_zones[face.Zone]?[face.Polygon].Node ?? 0) - _first;

    /// <summary>
    /// Records a newly reached polygon. The search allocates nodes consecutively from zero.
    /// </summary>
    public void AddNode(NavRef face, int index)
    {
        var zone = _zones[face.Zone] ??= RentZone(face.Zone);
        zone[face.Polygon].Node = _first + index;
        _next = _first + index + 1;
        if (_visited[face.Zone]) return;

        _visited[face.Zone] = true;
        _reached.Add(face.Zone);
    }

    /// <summary>
    /// The exits from a reached polygon, computed the first time a search expands it.
    /// </summary>
    public ReadOnlySpan<Portal> Exits(NavRef face, ZoneNavMesh mesh)
    {
        ref var entry = ref _zones[face.Zone]![face.Polygon];
        if (entry.First != 0)
        {
            int offset = entry.First - 1;
            return _pages[offset / PageSize].AsSpan(offset % PageSize, entry.Count);
        }

        var edges = mesh.EdgesOf(face.Polygon);
        var links = query.World.LinksOf(face);
        var page = Reserve(edges.MaxCount + links.Length);
        int start = _used;
        entry.First = Offset + 1;

        while (edges.Next(out int edge, out int to))
            AddPortal(page, face, edge, new NavRef(face.Zone, to));

        foreach (var link in links) AddPortal(page, face, link.Edge, link.To);

        entry.Count = _used - start;

        return page.AsSpan(start, entry.Count);
    }

    /// <summary>
    /// The zone slots of all reached polygons, including nodes still in the open list.
    /// </summary>
    public IReadOnlyCollection<int> Reached => _reached;

    /// <summary>
    /// The meshes A* read, including missing neighbours across any reached border. A new link can change this search only at a polygon
    /// it reached. NavWorld.LinkZones builds links exclusively from BorderEdges, so an untouched side needs no neighbour dependency.
    /// </summary>
    public void AddDependencies(HashSet<ZoneCoordinate> read)
    {
        foreach (int slot in _reached)
        {
            var mesh = query.World.Mesh(slot);
            read.Add(new ZoneCoordinate(mesh.ZoneX, mesh.ZoneZ));

            var sides = ZoneKeptClosure.SideOffsets;
            for (int i = 0; i < sides.Count; i++)
            {
                var (dx, dz) = sides[i];
                var neighbour = new ZoneCoordinate(mesh.ZoneX + dx, mesh.ZoneZ + dz);
                if (query.World.TryGetSlot(neighbour, out int other) && _visited[other]) continue;

                if (ReachedBorder(slot, mesh, dx, dz)) read.Add(neighbour);
            }
        }
    }

    /// <summary>
    /// Whether this search reached any polygon that can have a link across this side, even if the exit was blocked or absent.
    /// </summary>
    bool ReachedBorder(int slot, ZoneNavMesh mesh, int dx, int dz)
    {
        foreach (var (polygon, _) in mesh.BorderEdges(dx, dz))
        {
            if (NodeAt(new NavRef(slot, polygon)) >= 0) return true;
        }

        return false;
    }

    /// <summary>
    /// Returns the pass's scratch storage.
    /// </summary>
    public void Dispose()
    {
        Clear();
        foreach (var page in _pages) ArrayPool<Portal>.Shared.Return(page);
        _pages.Clear();
    }

    /// <summary>
    /// Allocates entries for the polygons in a newly reached zone.
    /// </summary>
    Entry[] RentZone(int slot)
    {
        int count = query.World.Mesh(slot).PolygonCount;
        var entries = ArrayPool<Entry>.Shared.Rent(count);
        Array.Clear(entries, 0, count);
        _entries += entries.Length;

        return entries;
    }

    /// <summary>
    /// Adds an exit under the closed-door gate filter, including its clearance for this pass's fixed footprint.
    /// </summary>
    void AddPortal(Portal[] page, NavRef from, int edge, NavRef to)
    {
        var mesh = query.World.Mesh(to.Zone);
        if (!GateFaces.Passable(mesh, to.Polygon)) return;
        if (!query.TryPortal(from, edge, to, footprint, out var left, out var right, out bool narrow)) return;

        page[_used++] = new Portal(to, left, right, mesh.Areas[to.Polygon], narrow);
    }

    /// <summary>
    /// Reserves a contiguous run before filtering exits. An unusually connected polygon can take a larger page on its own.
    /// </summary>
    Portal[] Reserve(int maximum)
    {
        if (_used != 0 && (_used >= PageSize || maximum > PageSize - _used))
        {
            _page++;
            _used = 0;
        }

        if (_page == _pages.Count)
        {
            _pages.Add(ArrayPool<Portal>.Shared.Rent(Math.Max(PageSize, maximum)));
        }
        else if (_pages[_page].Length < maximum)
        {
            var previous = _pages[_page];
            _pages[_page] = ArrayPool<Portal>.Shared.Rent(maximum);
            ArrayPool<Portal>.Shared.Return(previous);
        }

        return _pages[_page];
    }

    /// <summary>
    /// Discards all cached polygons between searches, keeping the portal buffer.
    /// </summary>
    void Clear()
    {
        foreach (var zone in _zones)
            if (zone is not null) ArrayPool<Entry>.Shared.Return(zone);

        Array.Clear(_zones);
        _entries = 0;
        _page = 0;
        _used = 0;
        _next = 1;
    }
}
