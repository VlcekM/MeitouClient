using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Threading;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// What is worked out once about a zone's walkable map and kept with it: which of its polygons a walker gets to from each other without leaving the
/// zone (its rooms), where those lead on into the next zones, and how long the ways between are. <see cref="SquarePlan"/> plans over them.
/// </summary>
/// <remarks>
/// Everything is worked out when a search first asks for it. A zone built anew has a new map, so nothing of the old one is used for it; what doors
/// change is told by <see cref="DoorState"/>, looked up when a search comes to the zone and not when a door moves. Walkers of every size and each
/// set of closed doors have their own, so what no search has used for a while is dropped (<see cref="DropUnused"/>).
/// </remarks>
sealed class ZoneRooms(ZoneNavMesh mesh)
{
    /// <summary>
    /// Crossings into the next zone nearer together than this (units) count as one.
    /// </summary>
    const float CrossingSpan = 460;

    /// <summary>
    /// The most lists of ways, rooms and lists of crossings into one next zone kept for a zone: past it those unused the longest go.
    /// </summary>
    const int MostWays = 32, MostRooms = 64, MostCrossings = 64;

    /// <summary>
    /// The game time (seconds) between two calls of <see cref="DropUnused"/>, and how many in a row have to find a thing unused to drop it.
    /// </summary>
    public const float DropSeconds = 60;
    const int DropAfter = 3;

    static readonly ConditionalWeakTable<ZoneNavMesh, ZoneRooms> All = [];

    /// <summary>
    /// The rooms for one radius and state of the doors: the room of each polygon (-1: none).
    /// </summary>
    public sealed record Rooms(int[] Of, int Count)
    {
        readonly NavKeyRange[]?[] _runs = new NavKeyRange[Count][];

        /// <summary>
        /// The polygons of a room as runs of their indices, ascending.
        /// </summary>
        public NavKeyRange[] Runs(int room)
        {
            if (_runs[room] is { } known) return known;

            var runs = new List<NavKeyRange>();
            for (int p = 0; p < Of.Length; p++)
            {
                if (Of[p] != room) continue;

                int first = p;
                while (p + 1 < Of.Length && Of[p + 1] == room) p++;
                runs.Add(new NavKeyRange(first, p - first + 1));
            }

            return _runs[room] = [.. runs];
        }
    }

    /// <summary>
    /// The ways from the polygons of a room to one place in it: what is left from where each polygon is left, and that place.
    /// </summary>
    public sealed class Ways(NavQuery.Leg[] legs)
    {
        /// <summary>
        /// The way left from <paramref name="at"/> on a polygon; <see cref="float.MaxValue"/>: the polygon is in another room.
        /// </summary>
        public float From(int polygon, Vector3 at) =>
            legs[polygon] is { Left: < float.MaxValue } leg ? leg.Left + Vector3.Distance(at, leg.Out) * leg.Factor : float.MaxValue;

        /// <summary>
        /// Where the way leaves the polygon.
        /// </summary>
        public Vector3 Out(int polygon) => legs[polygon].Out;
    }

    /// <summary>
    /// A place where a room leads into one of the next zone: a polygon on each side, and the point between them.
    /// </summary>
    public readonly record struct Crossing(int Polygon, int Room, int ToPolygon, int ToRoom, Vector3 At);

    readonly Kept<(float Radius, long Doors), Rooms> _rooms = new(MostRooms);
    readonly Kept<(float Radius, long Doors, WaterCost Water, int Polygon), Ways> _ways = new(MostWays);
    readonly ConditionalWeakTable<ZoneNavMesh, Kept<(float Radius, long Doors, long ToDoors), Crossing[]>> _crossings = [];
    Tuple<NavDoors, int, long>? _doors;

    readonly ConcurrentDictionary<(int Goal, int X, int Z), byte> _far = new();

    /// <summary>
    /// Whether an earlier search from zone (<paramref name="x"/>, <paramref name="z"/>) to polygon <paramref name="goal"/> of this one needed a plan, so
    /// the next one goes on with it at once.
    /// </summary>
    public bool WasFar(int goal, int x, int z) => _far.ContainsKey((goal, x, z));

    /// <summary>
    /// Keeps that a search needed a plan (<see cref="WasFar"/>).
    /// </summary>
    public void KeepFar(int goal, int x, int z)
    {
        if (_far.Count >= 1024) _far.Clear();
        _far[(goal, x, z)] = 0;
    }

    /// <summary>
    /// Drops what no search has used in the loaded zones for some minutes. Call every <see cref="DropSeconds"/> of game time; searches may run
    /// meanwhile and keep what they hold.
    /// </summary>
    public static void DropUnused(NavWorld world)
    {
        for (int slot = 0; slot < world.ZoneCount; slot++)
        {
            if (!All.TryGetValue(world.Mesh(slot), out var zone)) continue;

            zone._rooms.DropUnused();
            zone._ways.DropUnused();
            foreach (var (_, crossings) in zone._crossings) crossings.DropUnused();
        }
    }

    public static ZoneRooms Of(ZoneNavMesh mesh) => All.GetValue(mesh, static m => new ZoneRooms(m));

    /// <summary>
    /// A number for which of the zone's doors are closed; 0: none.
    /// </summary>
    public long DoorState(NavDoors? doors)
    {
        if (doors is null || mesh.DoorIds is not { } ids) return 0;

        int version = doors.Version;
        if (_doors is { } known && ReferenceEquals(known.Item1, doors) && known.Item2 == version) return known.Item3;

        long state = 0;
        bool any = false;
        for (int d = 0; d < ids.Length; d++)
        {
            if (!doors.IsClosed(ids[d])) continue;

            any = true;
            state = unchecked(state * 1000003 + d + 1);
        }

        if (any && state == 0) state = 1;
        _doors = Tuple.Create(doors, version, state);
        return state;
    }

    /// <summary>
    /// The rooms of this zone for <paramref name="radius"/> and <paramref name="query"/>'s current closed doors.
    /// </summary>
    public Rooms For(NavQuery query, int slot, float radius)
    {
        int version = query.Doors?.Version ?? 0;
        var key = (radius, DoorState(query.Doors));
        if (_rooms.Get(key) is { } known) return known;

        var built = Flood(query, slot, radius);
        return (query.Doors?.Version ?? 0) == version ? _rooms.Add(key, built) : built;
    }

    Rooms Flood(NavQuery query, int slot, float radius)
    {
        var of = new int[mesh.PolygonCount];
        Array.Fill(of, -1);
        int rooms = 0;
        var ahead = new Stack<int>();
        int looked = 0;
        for (int first = 0; first < of.Length; first++)
        {
            if (of[first] >= 0 || !Open(first)) continue;

            int room = rooms++;
            of[first] = room;
            ahead.Push(first);
            while (ahead.TryPop(out int p))
            {
                SafePoint.Every(++looked);
                var edges = mesh.EdgesOf(p);
                while (edges.Next(out int edge, out int to))
                {
                    if (of[to] >= 0 || !Open(to)) continue;

                    // Wide enough from either side: a room is never smaller than the ground a search covers.
                    if (query.Fits(new(slot, p), edge, new(slot, to), radius) || FitsBack(p, to))
                    {
                        of[to] = room;
                        ahead.Push(to);
                    }
                }
            }
        }

        return new Rooms(of, rooms);

        bool Open(int p) => mesh.Kept[p] && !query.IsDoorClosed(mesh, p);

        bool FitsBack(int p, int to)
        {
            var edges = mesh.EdgesOf(to);
            while (edges.Next(out int edge, out int back))
                if (back == p && query.Fits(new(slot, to), edge, new(slot, p), radius)) return true;

            return false;
        }
    }

    /// <summary>
    /// The crossings from this zone into the one in <paramref name="to"/>, which lies at (<paramref name="dx"/>, <paramref name="dz"/>) from it.
    /// </summary>
    public Crossing[] Into(NavQuery query, int slot, int to, int dx, int dz, float radius)
    {
        var world = query.World;
        var there = Of(world.Mesh(to));
        int version = query.Doors?.Version ?? 0;
        var key = (radius, DoorState(query.Doors), there.DoorState(query.Doors));
        var known = _crossings.GetValue(world.Mesh(to), static _ => new(MostCrossings));
        if (known.Get(key) is { } crossings) return crossings;

        var (mine, others) = (For(query, slot, radius), there.For(query, to, radius));
        var all = new List<Crossing>();
        var seen = new HashSet<(int, int)>();
        foreach (var (polygon, _) in mesh.BorderEdges(dx, dz))
        {
            if (mine.Of[polygon] is not (>= 0 and var room)) continue;

            var from = new NavRef(slot, polygon);
            foreach (var link in world.LinksOf(from))
            {
                if (link.To.Zone != to || others.Of[link.To.Polygon] is not (>= 0 and var next) || !seen.Add((polygon, link.To.Polygon))) continue;
                if (!query.TryPortal(from, link.Edge, link.To, radius, out var left, out var right, out bool narrow)) continue;
                if (narrow && !FitsBack(link.To, from)) continue;

                all.Add(new Crossing(polygon, room, link.To.Polygon, next, (left + right) / 2));
            }
        }

        // Neighbours along the border that join the same two rooms are one, kept as the one in the middle.
        var found = new List<Crossing>();
        foreach (var pair in all.GroupBy(c => (c.Room, c.ToRoom)))
        {
            var along = pair.OrderBy(c => dx != 0 ? c.At.Z : c.At.X).ToList();
            for (int i = 0; i < along.Count;)
            {
                int last = i;
                while (last + 1 < along.Count && Along(along[last + 1]) - Along(along[i]) <= CrossingSpan) last++;
                found.Add(along[(i + last) / 2]);
                i = last + 1;
            }
        }

        Crossing[] built = [.. found];
        return (query.Doors?.Version ?? 0) == version ? known.Add(key, built) : built;

        float Along(Crossing c) => dx != 0 ? c.At.Z : c.At.X;

        bool FitsBack(NavRef a, NavRef b)
        {
            foreach (var link in world.LinksOf(a))
                if (link.To == b && query.Fits(a, link.Edge, b, radius)) return true;

            return false;
        }
    }

    /// <summary>
    /// How long the ways are from every polygon of a room to <paramref name="polygon"/> of it without leaving the zone, at the agent's costs; null:
    /// not worked out yet.
    /// </summary>
    public Ways? Known(NavQuery query, NavAgent agent, int polygon) =>
        _ways.Get((agent.Radius, DoorState(query.Doors), agent.Water, polygon));

    /// <summary>
    /// As <see cref="Known"/>, worked out when it is not known; <paramref name="expanded"/> counts the polygons looked at for it.
    /// </summary>
    public Ways WaysTo(NavQuery query, int slot, NavAgent agent, int polygon, Vector3 at, ref int expanded)
    {
        int version = query.Doors?.Version ?? 0;
        var key = (agent.Radius, DoorState(query.Doors), agent.Water, polygon);
        if (_ways.Get(key) is { } known) return known;

        var built = new Ways(query.WaysTo(slot, polygon, at, agent, For(query, slot, agent.Radius).Of, ref expanded));
        return (query.Doors?.Version ?? 0) == version ? _ways.Add(key, built) : built;
    }

    /// <summary>
    /// Things worked out once and kept while they are used. Any thread may ask.
    /// </summary>
    /// <param name="most">The most things kept.</param>
    internal sealed class Kept<TKey, TValue>(int most) where TKey : notnull where TValue : class
    {
        sealed class Entry(TValue value)
        {
            public readonly TValue Value = value;
            public int Used;
            public long Last;
        }

        readonly ConcurrentDictionary<TKey, Entry> _all = new();
        int _turn;
        long _uses;

        public int Count => _all.Count;

        /// <summary>
        /// What is kept under a key; null: nothing.
        /// </summary>
        public TValue? Get(TKey key)
        {
            if (!_all.TryGetValue(key, out var entry)) return null;

            Use(entry);
            return entry.Value;
        }

        /// <summary>
        /// Keeps a thing, or gives back the one another thread has kept under the key meanwhile.
        /// </summary>
        public TValue Add(TKey key, TValue value)
        {
            // A quarter at once, so a zone at its limit does not sort them all for each new one.
            if (_all.Count >= most)
                foreach (var (old, _) in _all.ToArray().OrderBy(e => Volatile.Read(ref e.Value.Last)).Take(Math.Max(1, most / 4))) _all.TryRemove(old, out _);

            var entry = _all.GetOrAdd(key, new Entry(value));
            Use(entry);
            return entry.Value;
        }

        void Use(Entry entry)
        {
            Volatile.Write(ref entry.Used, Volatile.Read(ref _turn));
            Volatile.Write(ref entry.Last, Interlocked.Increment(ref _uses));
        }

        /// <summary>
        /// Drops what was not asked for since <see cref="DropAfter"/> calls ago.
        /// </summary>
        public void DropUnused()
        {
            int turn = Interlocked.Increment(ref _turn);
            foreach (var (key, entry) in _all)
                if (turn - Volatile.Read(ref entry.Used) > DropAfter) _all.TryRemove(key, out _);
        }
    }
}
