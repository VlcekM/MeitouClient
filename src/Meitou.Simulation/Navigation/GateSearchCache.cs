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
    /// Cached portals in consecutive runs per polygon.
    /// </summary>
    Portal[] _portals = [];

    /// <summary>
    /// Used length of the portal buffer.
    /// </summary>
    int _count;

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
        if (_entries >= RecycleAt || _count >= RecycleAt || _next > int.MaxValue / 2) Clear();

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
        if (entry.First == 0)
        {
            entry.First = _count + 1;
            var edges = mesh.EdgesOf(face.Polygon);
            while (edges.Next(out int edge, out int to))
                AddPortal(face, edge, new NavRef(face.Zone, to));

            foreach (var link in query.World.LinksOf(face))
                AddPortal(face, link.Edge, link.To);

            entry.Count = _count - entry.First + 1;
        }

        return _portals.AsSpan(entry.First - 1, entry.Count);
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
        if (_portals.Length > 0) ArrayPool<Portal>.Shared.Return(_portals);

        _portals = [];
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
    void AddPortal(NavRef from, int edge, NavRef to)
    {
        var mesh = query.World.Mesh(to.Zone);
        if (!GateFaces.Passable(mesh, to.Polygon)) return;
        if (!query.TryPortal(from, edge, to, footprint, out var left, out var right, out bool narrow)) return;

        if (_count == _portals.Length) Grow();

        _portals[_count++] = new Portal(to, left, right, mesh.Areas[to.Polygon], narrow);
    }

    /// <summary>
    /// Grows the portal buffer without retaining the old one.
    /// </summary>
    void Grow()
    {
        var larger = ArrayPool<Portal>.Shared.Rent(Math.Max(1024, _count * 2));
        if (_count > 0)
        {
            _portals.CopyTo(larger, 0);
            ArrayPool<Portal>.Shared.Return(_portals);
        }

        _portals = larger;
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
        _count = 0;
        _next = 1;
    }
}
