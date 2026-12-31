using System.Numerics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// A long search planned zone by zone first: over the places where the rooms of the loaded zones lead into each other (<see cref="ZoneRooms"/>). It
/// tells whether the goal can be reached at all, and otherwise which rooms the detailed search needs to look at and how far it is from any place in
/// them to the goal.
/// </summary>
sealed class SquarePlan
{
    /// <summary>
    /// How much longer than straight a way not worked out yet is taken to be: the ones that look best are worked out until the best is known.
    /// </summary>
    const float Guess = 1.1f;

    /// <summary>
    /// The most polygons looked at for the ways of one plan, so enough of a search's limit (<see cref="NavQuery.MaxIterations"/>) is left to follow it;
    /// the rest stay guessed.
    /// </summary>
    const int MostLooked = 88000;

    readonly NavQuery _query;
    readonly NavAgent _agent;
    readonly float _least;
    readonly NavRef _goal;
    readonly Vector3 _goalPoint;

    /// <summary>
    /// The crossings by number; each stands in one zone, and its other side is <see cref="_across"/>.
    /// </summary>
    readonly List<(int Slot, ZoneRooms.Crossing C)> _all = [];
    readonly List<int> _across = [];
    readonly Dictionary<(int Slot, int Room), List<int>> _in = [];
    readonly ZoneRooms.Rooms[] _rooms;

    /// <summary>
    /// The way on to the goal from each crossing of the rooms the search may look at.
    /// </summary>
    readonly Dictionary<(int Slot, int Room), (float ToGoal, Vector3 At, ZoneRooms.Ways? Ways)[]> _ahead = [];

    /// <summary>
    /// The polygons looked at to make the plan.
    /// </summary>
    public int Expanded;

    /// <summary>
    /// The rooms that can be reached from the start when the goal's cannot; null: it can.
    /// </summary>
    public List<(int Slot, int Room)>? Shut { get; private set; }

    /// <summary>
    /// Whether a door is closed in a zone that can be reached; only told with <see cref="Shut"/>.
    /// </summary>
    public bool MetDoor => Shut!.Any(r => ZoneRooms.Of(_query.World.Mesh(r.Slot)).DoorState(_query.Doors) != 0);

    /// <summary>
    /// The polygons that can be reached (<see cref="Shut"/>) as sorted runs of their keys.
    /// </summary>
    public NavKeyRange[] Ground()
    {
        var ground = new List<NavKeyRange>();
        foreach (var (slot, room) in Shut!)
            foreach (var run in RoomsOf(slot).Runs(room)) ground.Add(new NavKeyRange(new NavRef(slot, (int)run.Start).Key, run.Length));

        ground.Sort((a, b) => a.Start.CompareTo(b.Start));
        return [.. ground];
    }

    /// <summary>
    /// The reachable polygon nearest the goal and the point of it (<see cref="Shut"/>).
    /// </summary>
    public (NavRef Face, Vector3 Point) Nearest()
    {
        var world = _query.World;
        var best = (Face: new NavRef(-1, -1), Point: default(Vector3));
        float distance = float.MaxValue;
        foreach (var zone in Shut!.GroupBy(r => r.Slot).Select(z => (z.Key, Rooms: z.Select(r => r.Room).ToHashSet(), Away: Away(z.Key))).OrderBy(z => z.Away))
        {
            if (zone.Away >= distance) break;

            var mesh = world.Mesh(zone.Key);
            var of = RoomsOf(zone.Key).Of;
            for (int p = 0; p < of.Length; p++)
            {
                if (of[p] < 0 || !zone.Rooms.Contains(of[p]) || mesh.DistanceXz(p, _goalPoint.X, _goalPoint.Z) >= distance) continue;

                var point = NavWorld.ClosestPoint(mesh, p, _goalPoint);
                if (Vector3.Distance(point, _goalPoint) is var d && d < distance) (best, distance) = ((new NavRef(zone.Key, p), point), d);
            }
        }

        return best;

        float Away(int slot)
        {
            var mesh = world.Mesh(slot);
            return Math.Max(0, Vector2.Distance(Vector2.Clamp(new(_goalPoint.X, _goalPoint.Z), mesh.BoundsMin, mesh.BoundsMax), new(_goalPoint.X, _goalPoint.Z)) - 1);
        }
    }

    SquarePlan(NavQuery query, NavAgent agent, NavRef goal, Vector3 goalPoint)
    {
        (_query, _agent, _goal, _goalPoint) = (query, agent, goal, goalPoint);
        _least = Math.Min(1f, agent.Water.Min);
        _rooms = new ZoneRooms.Rooms[query.World.ZoneCount];
    }

    ZoneRooms.Rooms RoomsOf(int slot) => _rooms[slot] ??= ZoneRooms.Of(_query.World.Mesh(slot)).For(_query, slot, _agent.Radius);

    /// <summary>
    /// The plan of a search; null: it can't be made (one end stands in a closed door).
    /// </summary>
    public static SquarePlan? Make(NavQuery query, NavAgent agent, NavRef start, Vector3 startPoint, NavRef goal, Vector3 goalPoint)
    {
        var plan = new SquarePlan(query, agent, goal, goalPoint);
        int from = plan.RoomsOf(start.Zone).Of[start.Polygon], to = goal.Zone < 0 ? -1 : plan.RoomsOf(goal.Zone).Of[goal.Polygon];
        if (from < 0) return null;
        if (!plan.Reach((start.Zone, from), goal.Zone < 0 ? null : (goal.Zone, to))) return plan;

        plan.Choose(start, from, startPoint, to);
        return plan;
    }

    /// <summary>
    /// The four cardinal neighbour directions across zone borders.
    /// </summary>
    static readonly (int Dx, int Dz)[] Sides = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    /// <summary>
    /// Follows the crossings from the start's room; false: they don't lead to the goal's. All crossings between the rooms come into the lists.
    /// </summary>
    bool Reach((int Slot, int Room) start, (int Slot, int Room)? goal)
    {
        var world = _query.World;
        var seen = new HashSet<(int, int)> { start };
        var ahead = new Queue<(int Slot, int Room)>([start]);
        var order = new List<(int, int)>();
        while (ahead.TryDequeue(out var at))
        {
            order.Add(at);
            var mesh = world.Mesh(at.Slot);
            foreach (var (dx, dz) in Sides)
            {
                if (!world.TryGetSlot(new(mesh.ZoneX + dx, mesh.ZoneZ + dz), out int next)) continue;

                // The two sides of a border find the same middles, each its own: the lower slot's are taken for both.
                bool mine = at.Slot < next;
                var crossings = mine
                    ? ZoneRooms.Of(mesh).Into(_query, at.Slot, next, dx, dz, _agent.Radius)
                    : ZoneRooms.Of(world.Mesh(next)).Into(_query, next, at.Slot, -dx, -dz, _agent.Radius);
                foreach (var found in crossings)
                {
                    var c = mine ? found : new ZoneRooms.Crossing(found.ToPolygon, found.ToRoom, found.Polygon, found.Room, found.At);
                    if (c.Room != at.Room) continue;

                    int number = _all.Count;
                    _all.Add((at.Slot, c));
                    if (!_in.TryGetValue(at, out var list)) _in[at] = list = [];
                    list.Add(number);
                    if (seen.Add((next, c.ToRoom))) ahead.Enqueue((next, c.ToRoom));
                }
            }
        }

        if (goal is not { } g || !seen.Contains(g))
        {
            Shut = order;
            return false;
        }

        var sides = new Dictionary<(int, int, int, int), int>();
        for (int i = 0; i < _all.Count; i++)
        {
            var (slot, c) = _all[i];
            sides[(slot, c.Polygon, c.ToPolygon, c.ToRoom)] = i;
        }

        foreach (var (slot, c) in _all)
        {
            var mesh = world.Mesh(slot);
            int other = -1;
            foreach (var (dx, dz) in Sides)
                if (world.TryGetSlot(new(mesh.ZoneX + dx, mesh.ZoneZ + dz), out int next)
                    && sides.TryGetValue((next, c.ToPolygon, c.Polygon, c.Room), out int k) && _all[k].C.At == c.At)
                    other = k;
            _across.Add(other);
        }

        return true;
    }

    /// <summary>
    /// Finds the best way over the crossings, working out the real length of those that look best until every one on it is known.
    /// </summary>
    void Choose(NavRef start, int startRoom, Vector3 startPoint, int goalRoom)
    {
        var world = _query.World;
        var goalWays = ZoneRooms.Of(world.Mesh(_goal.Zone)).WaysTo(_query, _goal.Zone, _agent, _goal.Polygon, _goalPoint, ref Expanded);
        var ways = new ZoneRooms.Ways?[_all.Count];
        for (int i = 0; i < ways.Length; i++) ways[i] = ZoneRooms.Of(world.Mesh(_all[i].Slot)).Known(_query, _agent, _all[i].C.Polygon);

        var cost = new float[_all.Count];
        var next = new int[_all.Count];
        var done = new bool[_all.Count];
        var open = new PriorityQueue<int, float>();
        List<int> way;
        while (true)
        {
            // From the goal back, so the lengths left also serve the detailed search.
            Array.Fill(cost, float.MaxValue);
            Array.Fill(next, -1);
            Array.Clear(done);
            open.Clear();
            if (_in.TryGetValue((_goal.Zone, goalRoom), out var last))
                foreach (int i in last) Lower(i, goalWays.From(_all[i].C.Polygon, _all[i].C.At), -1);

            float best = (start.Zone, startRoom) == (_goal.Zone, goalRoom) ? goalWays.From(start.Polygon, startPoint) : float.MaxValue;
            int first = -1;
            while (open.TryDequeue(out int at, out float f))
            {
                if (done[at]) continue;
                if (f >= best) break;

                done[at] = true;
                // Over the border, then through that zone's room.
                if (_across[at] is not (>= 0 and var over)) continue;

                var (slot, c) = _all[over];
                if (cost[at] < cost[over]) (cost[over], next[over]) = (cost[at], at);
                if ((slot, c.Room) == (start.Zone, startRoom) && Begin(over) is var begin && cost[at] + begin < best) (best, first) = (cost[at] + begin, over);
                foreach (int i in _in[(slot, c.Room)])
                    if (i != over && !done[i]) Lower(i, cost[at] + Between(i, over), over);
            }

            // The way found: pairs of a zone's crossings, first the one it comes in by.
            way = [];
            bool known = first < 0 || ways[first] is not null;
            if (!known && Expanded < MostLooked) ways[first] = Work(first);
            for (int out1 = first, steps = 0; out1 >= 0 && steps < _all.Count; steps++)
            {
                way.Add(out1);
                int into = next[out1];
                if (into < 0) break;

                way.Add(into);
                int leave = next[into];
                if (leave >= 0 && ways[into] is null && ways[leave] is null)
                {
                    known = false;
                    if (Expanded < MostLooked) ways[leave] = Work(leave);
                }

                out1 = leave;
            }

            if (known || Expanded >= MostLooked) break;
        }

        // The detailed search follows the ways to where each room is left.
        for (int k = 0; k < way.Count && Expanded < MostLooked; k += 2)
            ways[way[k]] ??= Work(way[k]);

        ZoneRooms.Ways Work(int i) => ZoneRooms.Of(world.Mesh(_all[i].Slot)).WaysTo(_query, _all[i].Slot, _agent, _all[i].C.Polygon, _all[i].C.At, ref Expanded);

        // From the start to where its room is left: by the ways there, which the next search uses again, not by the start's own.
        float Begin(int i) => ways[i] is { } to ? to.From(start.Polygon, startPoint) : Vector3.Distance(startPoint, _all[i].C.At) * _least * Guess;

        void Lower(int i, float to, int by)
        {
            if (to >= cost[i]) return;

            (cost[i], next[i]) = (to, by);
            open.Enqueue(i, to + Vector3.Distance(_all[i].C.At, startPoint) * _least);
        }

        float Between(int a, int b) =>
            ways[b] is { } to ? to.From(_all[a].C.Polygon, _all[a].C.At) : ways[a] is { } from ? from.From(_all[b].C.Polygon, _all[b].C.At) : Vector3.Distance(_all[a].C.At, _all[b].C.At) * _least * Guess;

        // The rooms on the way, each with where it leads on.
        var rooms = way.Select(i => (_all[i].Slot, _all[i].C.Room)).Append((start.Zone, startRoom)).Append((_goal.Zone, goalRoom)).ToHashSet();
        foreach (var room in rooms)
        {
            var on = new List<(float, Vector3, ZoneRooms.Ways?)>();

            var leading = (_in.GetValueOrDefault(room) ?? []).Where(i => _across[i] is >= 0 and var over && next[i] == over && cost[i] < float.MaxValue
                && rooms.Contains((_all[over].Slot, _all[over].C.Room))).ToList();

            // A guess looks shorter than the ways known and would draw the search all over the room, so where a known way leads on only those count.
            if (leading.Exists(i => ways[i] is not null && Sure(i))) leading.RemoveAll(i => ways[i] is null || !Sure(i));
            foreach (int i in leading) on.Add((cost[i], _all[i].C.At, ways[i]));
            if (room == (_goal.Zone, goalRoom)) on.Add((0, _goalPoint, goalWays));

            _ahead[room] = [.. on];
        }

        // Whether the way on from a crossing is known all the way.
        bool Sure(int i)
        {
            for (int steps = 0; i >= 0 && steps < 1000; steps++)
            {
                int into = next[i];
                if (into < 0) return cost[i] < float.MaxValue && (_all[i].Slot, _all[i].C.Room) == (_goal.Zone, goalRoom);

                // Over a border the next zone's own leg is counted, not this one.
                if (into != _across[i] && ways[i] is null && ways[into] is null) return false;

                i = into;
            }

            return false;
        }

    }

    /// <summary>
    /// Whether the search has any business on a polygon.
    /// </summary>
    public bool Has(NavRef at) => _ahead.TryGetValue((at.Zone, RoomsOf(at.Zone).Of[at.Polygon]), out var on) && on.Length > 0;

    /// <summary>
    /// The way left to the goal from a place on a polygon that <see cref="Has"/> tells of.
    /// </summary>
    public float Left(NavRef at, Vector3 point) => Best(at, point).Left;

    /// <summary>
    /// Where the way on to the goal leaves a polygon that <see cref="Has"/> tells of.
    /// </summary>
    public Vector3 Next(NavRef at, Vector3 point) => Best(at, point).Next;

    (float Left, Vector3 Next) Best(NavRef at, Vector3 point)
    {
        var best = (Left: float.MaxValue, Next: _goalPoint);
        foreach (var (toGoal, place, ways) in _ahead[(at.Zone, RoomsOf(at.Zone).Of[at.Polygon])])
        {
            float left = toGoal + (ways is null ? Vector3.Distance(point, place) * _least : ways.From(at.Polygon, point));
            if (left < best.Left) best = (left, ways is null ? place : ways.Out(at.Polygon));
        }

        return best;
    }
}
