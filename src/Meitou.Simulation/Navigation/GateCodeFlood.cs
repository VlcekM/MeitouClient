using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The gate-code pass's walks over the navmesh under its gate filter, which never enters a door face (docs/game/pathfinding.md "Gate codes"): the
/// connection test between two points (<c>FUN_1402ec580</c>) and the flood that writes a code into a region (<c>FUN_1402ed460</c>).
/// </summary>
internal sealed class GateCodeFlood : IDisposable
{
    #region Connection

    /// <summary>
    /// The footprint radius the connection search keeps clear when no race says otherwise (Greenlander's <c>pathfind footprint radius</c>).
    /// </summary>
    public const float DefaultFootprint = 4;

    /// <summary>
    /// Maximum polygons a bounded component probe explores before treating a gate side as open ground rather than a sealed pocket.
    /// </summary>
    const int ProbeLimit = 4096;

    /// <summary>
    /// Result of probing or exhaustively searching a gate side's reachable component under the gate filter.
    /// </summary>
    sealed class Pocket(bool exhaustive, bool squeezable, NavKeyRange[] reached, ZoneCoordinate[] zones)
    {
        /// <summary>
        /// Whether <see cref="Reached"/> holds the face's entire reachable component.
        /// </summary>
        public readonly bool Exhaustive = exhaustive;

        /// <summary>
        /// Whether the face sits in a tiny dead end (<see cref="NavQuery.SqueezeCluster"/> or fewer polygons) where A* may squeeze out.
        /// </summary>
        public readonly bool Squeezable = squeezable;

        /// <summary>
        /// Coalesced reachable polygon keys when <see cref="Exhaustive"/> is true.
        /// </summary>
        public readonly NavKeyRange[] Reached = reached;

        /// <summary>
        /// Zones whose meshes and borders determine this result (all pocket zones when exhaustive, or the witness zones proving non-squeezability).
        /// </summary>
        public readonly ZoneCoordinate[] Zones = zones;
    }

    /// <summary>
    /// The navmesh walked.
    /// </summary>
    readonly NavWorld _world;

    /// <summary>
    /// The path search the connection test asks.
    /// </summary>
    readonly NavQuery _query;

    /// <summary>
    /// Who the connection search is for: the footprint radius, every door face blocked (the gate filter).
    /// </summary>
    readonly NavAgent _agent;

    /// <summary>
    /// Portal geometry and node lookup shared by this pass's connection searches.
    /// </summary>
    readonly GateSearchCache _search;

    /// <summary>
    /// The connection tests remembered from earlier passes; null: every test is searched for.
    /// </summary>
    readonly GateConnectionMemo? _memo;

    /// <summary>
    /// A dedicated server's refresh budget. Initial labelling and ordinary path requests never wait for it.
    /// </summary>
    readonly GateSearchPacer? _pacer;

    /// <summary>
    /// The zone slots the last connection search reached (a scratch set).
    /// </summary>
    readonly HashSet<int> _searched = [];

    /// <summary>
    /// Loaded-zone connected component id per zone slot: two points in different loaded islands cannot connect on the navmesh.
    /// </summary>
    readonly int[] _zoneComponent;

    /// <summary>
    /// Cached <see cref="GateFaces.TryFaceAbove"/> results for gate side points during this pass.
    /// </summary>
    readonly Dictionary<Vector3, (bool Found, NavRef Face)> _faces = [];

    /// <summary>
    /// Cached component probes and exhaustive search pockets for gate side faces during this pass.
    /// </summary>
    readonly Dictionary<long, Pocket> _pockets = [];

    /// <summary>
    /// Scratch buffer for sorting probed polygon keys into <see cref="NavKeyRange"/> runs.
    /// </summary>
    long[] _probeKeys = [];

    /// <summary>
    /// Scratch list for coalescing probed polygon keys into <see cref="NavKeyRange"/> runs.
    /// </summary>
    readonly List<NavKeyRange> _probeRanges = [];

    /// <summary>
    /// The walks over <paramref name="world"/>; the connection search keeps <paramref name="footprint"/> clear, and a test
    /// <paramref name="memo"/> still holds the answer of is not searched for again.
    /// </summary>
    public GateCodeFlood(NavWorld world, float footprint, GateConnectionMemo? memo = null, GateSearchPacer? pacer = null)
    {
        _world = world;
        _query = new NavQuery(world);
        _agent = new NavAgent { Radius = footprint, DoorsClosed = true };
        _search = new GateSearchCache(_query, footprint);
        _memo = memo;
        _pacer = pacer;
        _zoneComponent = ComputeZoneComponents(world);
    }

    /// <summary>
    /// Gives back the connection search's pooled storage when the pass finishes.
    /// </summary>
    public void Dispose() => _search.Dispose();

    /// <summary>
    /// <c>FUN_1402ec580</c>: whether a path search under the gate filter, for the footprint, joins the faces at <paramref name="a"/> and
    /// <paramref name="b"/> within the search's iterations; false when either point finds no face (<c>FUN_1402ea530</c>). The answer of an
    /// earlier pass is taken while the zones that search read are as they were (<see cref="GateConnectionMemo"/>).
    /// </summary>
    public bool Connected(Vector3 a, Vector3 b)
    {
        if (!TryFace(a, out var from) || !TryFace(b, out var to)) return false;
        if (from == to) return true;
        if (_zoneComponent[from.Zone] != _zoneComponent[to.Zone]) return false;
        if (_memo is not null && _memo.TryGet(_world, a, b, out bool known)) return known;

        if (TryPocketAnswer(from, to, out bool pocketConnected, out var primary, out var witness))
        {
            RecordPocketMemo(a, b, pocketConnected, primary, witness);
            return pocketConnected;
        }

        if (_memo is null) return Search(from, a, to, b, null);

        _memo.Reading.Clear();
        bool connected = Search(from, a, to, b, _memo.Reading);
        _memo.Put(_world, a, b, connected, searched: true);
        return connected;
    }

    /// <summary>
    /// Answers reachability between <paramref name="from"/> and <paramref name="to"/> from bounded component probes when either side sits in a
    /// sealed pocket and <paramref name="from"/> cannot trigger <see cref="NavQuery.SqueezeCluster"/> escape.
    /// </summary>
    bool TryPocketAnswer(NavRef from, NavRef to, out bool connected, out Pocket? primary, out Pocket? witness)
    {
        var fromPocket = Probe(from);
        if (fromPocket.Exhaustive && !fromPocket.Squeezable)
        {
            connected = NavKeyRange.Contains(fromPocket.Reached, to.Key);
            primary = fromPocket;
            witness = null;
            return true;
        }

        if (!fromPocket.Squeezable)
        {
            var toPocket = Probe(to);
            if (toPocket.Exhaustive && !toPocket.Squeezable)
            {
                connected = NavKeyRange.Contains(toPocket.Reached, from.Key);
                primary = toPocket;
                witness = fromPocket;
                return true;
            }
        }

        connected = false;
        primary = null;
        witness = null;
        return false;
    }

    /// <summary>
    /// Stores a pocket-derived connection answer in <see cref="_memo"/> against only the endpoint blocks and pocket zones it depended on.
    /// </summary>
    void RecordPocketMemo(Vector3 a, Vector3 b, bool connected, Pocket? primary, Pocket? witness)
    {
        if (_memo is null) return;

        var read = _memo.Reading;
        read.Clear();
        AddBlock(read, a);
        AddBlock(read, b);
        if (primary is not null) AddZones(read, primary.Zones);
        if (witness is not null) AddZones(read, witness.Zones);
        _memo.Put(_world, a, b, connected, searched: false);
    }

    /// <summary>
    /// Runs a bounded breadth-first probe from <paramref name="start"/> under the gate filter, caching whether it sits in a squeezable dead end,
    /// a sealed pocket of at most <see cref="ProbeLimit"/> polygons, or a larger open component.
    /// </summary>
    Pocket Probe(NavRef start)
    {
        if (_pockets.TryGetValue(start.Key, out var cached)) return cached;

        _seen.Clear();
        _reached.Clear();
        _searched.Clear();
        _seen.Add(start.Key);
        _reached.Add(start);
        _searched.Add(start.Zone);

        bool exhausted = true;
        for (int i = 0; i < _reached.Count; i++)
        {
            if (_reached.Count > ProbeLimit)
            {
                exhausted = false;
                break;
            }

            var from = _reached[i];
            var mesh = _world.Mesh(from.Zone);
            var edges = mesh.EdgesOf(from.Polygon);
            while (edges.Next(out int edge, out int to))
                VisitProbe(from, mesh, edge, new NavRef(from.Zone, to));

            foreach (var link in _world.LinksOf(from))
                VisitProbe(from, mesh, link.Edge, link.To);
        }

        var pocket = BuildPocket(exhausted);
        _pockets[start.Key] = pocket;
        return pocket;
    }

    /// <summary>
    /// Enqueues an unseen passable neighbour during a bounded component probe.
    /// </summary>
    void VisitProbe(NavRef from, ZoneNavMesh mesh, int edge, NavRef to)
    {
        if (_seen.Contains(to.Key) || !Passable(to) || !_query.Fits(from, edge, to, _agent.Radius)) return;

        _seen.Add(to.Key);
        _reached.Add(to);
        if (_reached.Count <= ProbeLimit) _searched.Add(to.Zone);
    }

    /// <summary>
    /// Materialises the current probe buffers into a compact <see cref="Pocket"/> summary.
    /// </summary>
    Pocket BuildPocket(bool exhausted)
    {
        if (!exhausted) return new Pocket(exhaustive: false, squeezable: false, [], CollectWitnessZones());
        if (_reached.Count <= NavQuery.SqueezeCluster) return new Pocket(exhaustive: false, squeezable: true, [], []);

        int count = _reached.Count;
        if (_probeKeys.Length < count) _probeKeys = new long[Math.Max(count, _probeKeys.Length * 2)];
        for (int i = 0; i < count; i++) _probeKeys[i] = _reached[i].Key;

        var ranges = NavKeyRange.Coalesce(_probeKeys.AsSpan(0, count), _probeRanges);
        return new Pocket(exhaustive: true, squeezable: false, ranges, CollectSearchedZones());
    }

    /// <summary>
    /// Returns the zones of the first <see cref="NavQuery.SqueezeCluster"/> + 1 probed polygons, enough to certify non-squeezability.
    /// </summary>
    ZoneCoordinate[] CollectWitnessZones()
    {
        _searched.Clear();
        int limit = Math.Min(_reached.Count, NavQuery.SqueezeCluster + 1);
        for (int i = 0; i < limit; i++) _searched.Add(_reached[i].Zone);
        return CollectSearchedZones();
    }

    /// <summary>
    /// Converts the current <see cref="_searched"/> zone slots into zone coordinates.
    /// </summary>
    ZoneCoordinate[] CollectSearchedZones()
    {
        var zones = new ZoneCoordinate[_searched.Count];
        int i = 0;
        foreach (int slot in _searched)
        {
            var mesh = _world.Mesh(slot);
            zones[i++] = new ZoneCoordinate(mesh.ZoneX, mesh.ZoneZ);
        }

        return zones;
    }

    /// <summary>
    /// Adds every zone in <paramref name="zones"/> to <paramref name="read"/>.
    /// </summary>
    static void AddZones(HashSet<ZoneCoordinate> read, ZoneCoordinate[] zones)
    {
        foreach (var zone in zones) read.Add(zone);
    }

    /// <summary>
    /// Resolves and caches <see cref="GateFaces.TryFaceAbove"/> for <paramref name="at"/> for the duration of this pass.
    /// </summary>
    bool TryFace(Vector3 at, out NavRef face)
    {
        if (_faces.TryGetValue(at, out var cached))
        {
            face = cached.Face;
            return cached.Found;
        }

        bool found = GateFaces.TryFaceAbove(_world, at, out face);
        _faces[at] = (found, face);
        return found;
    }

    /// <summary>
    /// Assigns each loaded zone slot of <paramref name="world"/> a connected component id over 8-neighbour loaded zone adjacency.
    /// </summary>
    static int[] ComputeZoneComponents(NavWorld world)
    {
        int count = world.ZoneCount;
        var comp = new int[count];
        if (count == 0) return comp;

        var queue = new Queue<int>();
        int next = 0;
        for (int s = 0; s < count; s++)
        {
            if (comp[s] != 0) continue;

            comp[s] = ++next;
            queue.Enqueue(s);
            while (queue.Count > 0)
            {
                var mesh = world.Mesh(queue.Dequeue());
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0) continue;

                        if (world.TryGetSlot(new ZoneCoordinate(mesh.ZoneX + dx, mesh.ZoneZ + dz), out int neighbour) && comp[neighbour] == 0)
                        {
                            comp[neighbour] = next;
                            queue.Enqueue(neighbour);
                        }
                    }
                }
            }
        }

        return comp;
    }

    /// <summary>
    /// The connection test itself. The zones its answer comes from are added to <paramref name="read"/> (null: not wanted): the 3 x 3 blocks
    /// the two points' faces are looked for in (<see cref="GateFaces.TryFaceAbove"/>) and the zones the search reached.
    /// </summary>
    bool Search(NavRef from, Vector3 a, NavRef to, Vector3 b, HashSet<ZoneCoordinate>? read)
    {
        if (read is not null)
        {
            AddBlock(read, a);
            AddBlock(read, b);
        }

        _pacer?.BeforeSearch();
        bool found = _query.GateConnected(from, a, to, b, _agent, _search);
        if (!found && NavQuery.LastSearchExhaustive)
        {
            _searched.Clear();
            NavQuery.AddZonesOfLastSearch(_searched);
            _pockets[from.Key] = new Pocket(exhaustive: true, squeezable: false, NavQuery.LastSearchReachedRanges(), CollectSearchedZones());
        }

        if (read is not null) AddSearched(read);
        return found;
    }

    /// <summary>
    /// Adds the zone of <paramref name="at"/> and the eight round it, loaded or not.
    /// </summary>
    static void AddBlock(HashSet<ZoneCoordinate> read, Vector3 at)
    {
        var zone = WorldLayout.ZoneOf(at.X, at.Z);
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
                read.Add(new ZoneCoordinate(zone.X + dx, zone.Y + dz));
        }
    }

    /// <summary>
    /// Adds the zones the search just run reached (<see cref="NavQuery.AddZonesOfLastSearch"/>). A zone's stamp covers its mesh, its links
    /// and the meshes next to it (<see cref="NavWorld.StampOf"/>), which is all the search read while it expanded that zone's polygons.
    /// </summary>
    void AddSearched(HashSet<ZoneCoordinate> read)
    {
        _searched.Clear();
        NavQuery.AddZonesOfLastSearch(_searched);
        foreach (int slot in _searched)
        {
            var mesh = _world.Mesh(slot);
            read.Add(new ZoneCoordinate(mesh.ZoneX, mesh.ZoneZ));
        }
    }

    /// <summary>
    /// <c>NavMesh::getGateCode</c> at <paramref name="at"/> over <paramref name="codes"/>.
    /// </summary>
    public int CodeAt(Vector3 at, int[]?[] codes) => GateFaces.CodeAt(_world, codes, at);

    #endregion

    #region Flood

    /// <summary>
    /// Breadth-first walk order, also the list to label after a successful flood. Reused for each seed of this pass.
    /// </summary>
    readonly List<NavRef> _reached = [];

    /// <summary>
    /// Polygon keys enqueued for the current seed.
    /// </summary>
    readonly HashSet<long> _seen = [];

    /// <summary>
    /// The flood crosses only edges whose nearest point lies within this of its start, seen from above (<b>Verified</b>, <c>FUN_1402ed460</c>: search
    /// radius 900 Havok units).
    /// </summary>
    public const float FloodRadius = 9000;

    /// <summary>
    /// A flood that takes more steps than this fails (<b>Verified</b>, <c>FUN_140ce4a50</c>: 100 000 iterations).
    /// </summary>
    public const int FloodIterations = 100_000;

    /// <summary>
    /// A boundary edge at least this long on the zone's outer side, joined to nothing, is the loaded navmesh's open edge (<b>Verified</b>,
    /// <c>FUN_1402ea7a0</c>: squared length 4 Havok units).
    /// </summary>
    public const float OpenEdgeLength = 20;

    /// <summary>
    /// What a flood did.
    /// </summary>
    public enum Outcome
    {
        /// <summary>
        /// It wrote its code.
        /// </summary>
        Written,
        /// <summary>
        /// Its start point finds no face ("Floodfill has no starting polygon"): nothing written, not a failure.
        /// </summary>
        NoStart,
        /// <summary>
        /// Its start face has a code already: nothing done.
        /// </summary>
        Labelled,
        /// <summary>
        /// It reached the loaded navmesh's open edge or ran out of steps ("LIMIT REACHED"): nothing written, the code failed.
        /// </summary>
        Failed,
    }

    /// <summary>
    /// <c>FUN_1402ed460</c> for one code: floods from the face at <paramref name="seed"/> under the gate filter, within <see cref="FloodRadius"/>,
    /// and writes <paramref name="code"/> into every face reached, unless the start face has a code already or the flood fails.
    /// </summary>
    public Outcome Flood(int code, Vector3 seed, int[]?[] codes)
    {
        if (!GateFaces.TryFaceAbove(_world, seed, out var start)) return Outcome.NoStart;
        if (codes[start.Zone] is { } startZone && startZone[start.Polygon] > 0) return Outcome.Labelled;
        if (Reach(start, new Vector2(seed.X, seed.Z)) is not { } reached) return Outcome.Failed;

        foreach (var r in reached)
        {
            var mesh = _world.Mesh(r.Zone);
            if (GateFaces.IsDoor(mesh, r.Polygon)) continue;

            var zone = codes[r.Zone] ??= new int[mesh.PolygonCount];
            zone[r.Polygon] = code;
        }

        return Outcome.Written;
    }

    /// <summary>
    /// The faces a flood from <paramref name="start"/> reaches through portals wide enough for the footprint (<c>FUN_140ce5e60</c> takes half the
    /// agent's diameter as its radius), null when one of them is at the open edge (the fill callback refuses it and the
    /// search stops) or it takes more than <see cref="FloodIterations"/> steps.
    /// </summary>
    List<NavRef>? Reach(NavRef start, Vector2 seed)
    {
        if (AtOpenEdge(start)) return null;

        _seen.Clear();
        _seen.Add(start.Key);
        _reached.Clear();
        _reached.Add(start);

        for (int i = 0; i < _reached.Count; i++)
        {
            if (i >= FloodIterations) return null;

            var from = _reached[i];
            var mesh = _world.Mesh(from.Zone);
            var edges = mesh.EdgesOf(from.Polygon);
            while (edges.Next(out int edge, out int to))
            {
                if (!Visit(seed, from, mesh, edge, new NavRef(from.Zone, to))) return null;
            }

            foreach (var link in _world.LinksOf(from))
            {
                if (!Visit(seed, from, mesh, link.Edge, link.To)) return null;
            }
        }

        return _reached;
    }

    /// <summary>
    /// Enqueues an unseen neighbour across a usable portal. Reaching an open navmesh boundary or expanding past <see cref="FloodRadius"/> (an
    /// unbounded open-world region on a large loaded cluster) aborts the flood so open ground is not painted with a non-zero interior code.
    /// </summary>
    bool Visit(Vector2 seed, NavRef from, ZoneNavMesh mesh, int edge, NavRef to)
    {
        if (_seen.Contains(to.Key) || !Passable(to)) return true;

        var poly = mesh.Polygons[from.Polygon];
        var a = mesh.Vertices[poly[edge]];
        var b = mesh.Vertices[poly[(edge + 1) % poly.Length]];
        if (!_query.Fits(from, edge, to, _agent.Radius)) return true;
        if (DistanceToEdge(seed, a, b) > FloodRadius || AtOpenEdge(to)) return false;

        _seen.Add(to.Key);
        _reached.Add(to);
        return true;
    }

    /// <summary>
    /// <c>FUN_1402ea7a0</c>: an exterior face with a boundary edge at least <see cref="OpenEdgeLength"/> long lying on its zone's outer side and
    /// joined to nothing. Meitou reading: only toward a zone with no mesh loaded (the original's tiles join across every loaded border; Meitou's stitching
    /// leaves short gaps there, Stack's yard over the 19.29 / 20.29 border).
    /// </summary>
    bool AtOpenEdge(NavRef r)
    {
        var m = _world.Mesh(r.Zone);
        if (r.Polygon >= m.InteriorStart) return false;

        var zone = new ZoneCoordinate(m.ZoneX, m.ZoneZ);
        var (ox, oz) = WorldLayout.ZoneOrigin(zone);
        var lo = new Vector2((float)ox, (float)oz);
        var hi = lo + new Vector2(WorldLayout.ZoneSize);
        var poly = m.Polygons[r.Polygon];
        for (int k = 0; k < poly.Length; k++)
        {
            if (m.Neighbours[r.Polygon][k] >= 0 || m.HasLink(r.Polygon, k)) continue;

            var a = m.Vertices[poly[k]];
            var b = m.Vertices[poly[(k + 1) % poly.Length]];
            if (Vector3.Distance(a, b) >= OpenEdgeLength && SideOf(a, b, lo, hi) is var (dx, dz) && !Loaded(zone, dx, dz)) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the zone next to <paramref name="zone"/> in direction (<paramref name="dx"/>, <paramref name="dz"/>) has a mesh loaded.
    /// </summary>
    bool Loaded(ZoneCoordinate zone, int dx, int dz) => _world.Contains(new ZoneCoordinate(zone.X + dx, zone.Y + dz));

    /// <summary>
    /// The side of the zone's box both ends of an edge lie on, as a direction; null when they lie on none.
    /// </summary>
    static (int Dx, int Dz)? SideOf(Vector3 a, Vector3 b, Vector2 lo, Vector2 hi)
    {
        if (NavGeometry.OnLine(a.X, b.X, lo.X)) return (-1, 0);
        if (NavGeometry.OnLine(a.X, b.X, hi.X)) return (1, 0);
        if (NavGeometry.OnLine(a.Z, b.Z, lo.Y)) return (0, -1);
        if (NavGeometry.OnLine(a.Z, b.Z, hi.Y)) return (0, 1);

        return null;
    }

    /// <summary>
    /// The distance seen from above from <paramref name="p"/> to the edge <paramref name="a"/>-<paramref name="b"/>.
    /// </summary>
    static float DistanceToEdge(Vector2 p, Vector3 a, Vector3 b)
    {
        var a2 = new Vector2(a.X, a.Z);
        var ab = new Vector2(b.X, b.Z) - a2;
        float len2 = ab.LengthSquared();
        float t = len2 > 0 ? Math.Clamp(Vector2.Dot(p - a2, ab) / len2, 0, 1) : 0;
        return Vector2.Distance(p, a2 + ab * t);
    }

    #endregion

    #region Mesh walking

    /// <summary>
    /// Whether the gate filter lets a walk enter the polygon: kept and not a door's (<c>GateFilter</c>: face data 4 and 5 are refused).
    /// </summary>
    bool Passable(NavRef r) => GateFaces.Passable(_world.Mesh(r.Zone), r.Polygon);

    #endregion
}
