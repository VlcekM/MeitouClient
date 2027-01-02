using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Towns;
using Meitou.Threading;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Who is asking for a path: the footprint radius (a portal must leave the radius clear at each end on a wall) and what the ground costs them.
/// </summary>
public sealed record NavAgent
{
    /// <summary>
    /// RACE <c>pathfind footprint radius</c> × the size factor (humans 4, Garru 7, Leviathan 40).
    /// </summary>
    public float Radius { get; init; } = 4;
    /// <summary>
    /// Cost multipliers of the water polygons by depth (<see cref="NavArea.WetState"/>): at least a + 1 for RACE <c>water avoidance</c> a ≥ 0, 1 /
    /// (1 − a) below, halved for the player's faction, and more where the agent is that much slower than on land (docs/game/pathfinding.md, "Water
    /// costs"). 7 is a Greenlander (a = 6).
    /// </summary>
    public WaterCost Water { get; init; } = WaterCost.Uniform(7);
    /// <summary>
    /// FACTION <c>road preference</c>: a long route takes the roads by the original's rule (<see cref="RoadNetwork.Route"/>); 0 never.
    /// </summary>
    public float RoadPreference { get; init; }
    /// <summary>
    /// Doors are blocked (closed, face data 5) when this is true; open doors cost <see cref="NavQuery.OpenDoorCost"/> extra.
    /// </summary>
    public bool DoorsClosed { get; init; }
    /// <summary>
    /// What the search knows beyond the map (a group's dead ends, spots to go round); null: nothing.
    /// </summary>
    internal RouteGuide? Guide { get; init; }
    /// <summary>
    /// The default agent: a human's radius 4, water cost 7, no road preference, doors open.
    /// </summary>
    public static NavAgent Human { get; } = new();

    /// <summary>
    /// The radius a walker wider than it is asked again at when its own radius finds no path (engine choice; docs/game/pathfinding.md "Wide
    /// walkers"): half <see cref="SeedPruner.MinPortalWidth"/>, so every passage the kept mesh spreads over lets it by. The portal test reads a
    /// polygon edge's length, which the triangulation sets: the neck up to Squin is 9 wide in both meshes, but its edge is 10.2 in Meitou's and 13 in
    /// the original's, so a Bonedog of radius 5.9 found no way in (#1367).
    /// </summary>
    public const float SqueezeRadius = SeedPruner.MinPortalWidth / 2;
}

/// <summary>
/// A contiguous ascending run of <see cref="NavRef.Key"/> polygon keys covered by a failed search: <see cref="Start"/> through
/// <c>Start + Length - 1</c> inclusive.
/// </summary>
internal readonly record struct NavKeyRange(long Start, int Length)
{
    /// <summary>
    /// Whether <paramref name="key"/> lies inside any sorted non-overlapping range of <paramref name="ranges"/>.
    /// </summary>
    public static bool Contains(NavKeyRange[] ranges, long key)
    {
        int lo = 0;
        int hi = ranges.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            ref readonly var range = ref ranges[mid];
            if (key < range.Start) hi = mid - 1;
            else if (key >= range.Start + range.Length) lo = mid + 1;
            else return true;
        }

        return false;
    }

    /// <summary>
    /// Sorts <paramref name="keys"/> in place and coalesces contiguous runs into non-overlapping ranges using <paramref name="scratch"/>.
    /// </summary>
    public static NavKeyRange[] Coalesce(Span<long> keys, List<NavKeyRange> scratch)
    {
        if (keys.Length == 0) return [];

        keys.Sort();
        scratch.Clear();
        long runStart = keys[0];
        int runLength = 1;
        for (int i = 1; i < keys.Length; i++)
        {
            long key = keys[i];
            if (key == runStart + runLength && runLength < int.MaxValue)
            {
                runLength++;
                continue;
            }

            scratch.Add(new NavKeyRange(runStart, runLength));
            runStart = key;
            runLength = 1;
        }

        scratch.Add(new NavKeyRange(runStart, runLength));
        return [.. scratch];
    }
}

/// <summary>
/// Path queries over a <see cref="NavWorld"/>: A* over the polygons with a portal clearance of the radius per wall end, the water cost factor and the
/// door rules, then string pulling with the portals pulled in by the radius (docs/game/pathfinding.md, "Path queries" and "What our builder needs").
/// </summary>
public sealed class NavQuery(NavWorld world, NavDoors? doors = null)
{
    /// <summary>
    /// Extra cost of an open door (the original's WaterCostModifier adds 5.0 to each cost component, Havok units).
    /// </summary>
    public const float OpenDoorCost = 50;
    /// <summary>
    /// The original's iteration limit.
    /// </summary>
    public const int MaxIterations = 100000;
    /// <summary>
    /// The most polygons a dead end round the start may hold to be left through exits too narrow for the radius (<see cref="SqueezeOut"/>; engine
    /// choice: the failed searches from #1025's ledge closed 2, #1032's pocket between two generators 4 and 5, #1554's slope band 19, 20 and 22, those of
    /// walkers really shut out 143 and 2012).
    /// </summary>
    public const int SqueezeCluster = 32;

    /// <summary>
    /// The counters behind <see cref="Stats"/>, updated with <see cref="Interlocked"/>.
    /// </summary>
    static long s_searches, s_expanded, s_exhausted;

    /// <summary>
    /// Corridor searches so far, the polygons they expanded and how many ran to <see cref="MaxIterations"/> (all threads; the exit log prints them).
    /// </summary>
    public static (long Searches, long Expanded, long Exhausted) Stats => (Interlocked.Read(ref s_searches), Interlocked.Read(ref s_expanded),
            Interlocked.Read(ref s_exhausted));
    /// <summary>
    /// How far (units) from the start / the goal a polygon may be and still count, and the goal's arrival tolerance. Engine choice: the original
    /// takes the agent's face or the one straight above it for the start and the goal face in a box of half size 300 (docs/game/pathfinding.md,
    /// "Geometry and queries"); a goal with no polygon within 30 takes the nearest within <see cref="GoalFloorReach"/>
    /// (<see cref="NavWorld.TryFindGoalPolygon"/>).
    /// </summary>
    public const float StartSnap = 60, GoalSnap = 30;
    /// <summary>
    /// How far (units, X/Z) a start polygon is looked for when none lies within <see cref="StartSnap"/>: a walker stranded off the mesh (made on a
    /// ridge the mesh leaves out) starts its path at the nearest polygon and walks there first (engine choice, after the original, <b>Observed</b>:
    /// #1995's raid leader made on a ridge 300 from the nearest ground walked straight to it and on to the target). More than a zone across, so a walker
    /// on a mountain finds the ground round it: #4858's raid stood 812 from the nearest and, looking 600 far, never moved again.
    /// </summary>
    public const float StrandedStartReach = 5000;
    /// <summary>
    /// The reach tried before <see cref="StrandedStartReach"/>, and how far a returning stand-in is set down from its place (engine choice): a polygon
    /// this near wins over one farther off at the walker's height, and the wide search is only paid for where there is none.
    /// </summary>
    public const float StrandedNearReach = 600;
    /// <summary>
    /// How far (units) above or below the goal a polygon is still on the goal's floor (<see cref="NavWorld.TryFindGoalPolygon"/>; engine choice:
    /// about half a storey of about 78, over the up to 31 a polygon sags under a hillside or a stair's mesh lies off its steps).
    /// </summary>
    public const float GoalFloorSlack = 40;
    /// <summary>
    /// How far (units, X/Z) from the goal a polygon on the goal's floor is looked for when the one found is on another floor
    /// (<see cref="NavWorld.TryFindGoalPolygon"/>): the original's goal face search box, half size 30 Havok units (<b>Verified</b>, decompile).
    /// </summary>
    public const float GoalFloorReach = 300;
    /// <summary>
    /// How near (units) a walker shut out of its goal must stand to its start polygon's point nearest the goal to have no way toward it (engine
    /// choice).
    /// </summary>
    const float PartialStandStill = 1;
    /// <summary>
    /// How far (units, X/Z) off a closed door's polygon a walker may stand and still be in it for <see cref="StartDoorAt"/>: on it, up to float error.
    /// </summary>
    const float StandsInDoor = 0.01f;

    /// <summary>
    /// The navmesh the queries search.
    /// </summary>
    public NavWorld World { get; } = world;
    /// <summary>
    /// The run-time door table the queries consult; null: every door is open.
    /// </summary>
    public NavDoors? Doors { get; } = doors;

    /// <summary>
    /// A failed exact search that can supply a partial path. The thread and query must still hold the very same failure, so an intervening
    /// search, a different mesh snapshot or a different door table cannot reuse the tree. The thread keeps no reference to the query or world.
    /// </summary>
    sealed record FailedSearch(NavRef Start, Vector3 StartPoint, NavRef Goal, Vector3 GoalPoint, NavAgent Agent, string? StartDoor, int DoorsVersion)
    {
        /// <summary>
        /// The map it was searched on, held weakly since a thread keeps its last failure for as long as it likes.
        /// </summary>
        public required WeakReference<NavWorld> World { get; init; }

        /// <summary>
        /// The door state table it was searched with.
        /// </summary>
        public required NavDoors? Doors { get; init; }

        /// <summary>
        /// Whether the failed search explored every reachable polygon without hitting <see cref="MaxIterations"/>.
        /// </summary>
        public required bool Exhaustive { get; init; }
    }

    /// <summary>
    /// Whether the last search on this thread was this very one, whoever asked for it, and failed exhaustively: its tree still stands.
    /// Iteration-limited failures are excluded so retries (<see cref="PathResult.GoesOn"/>) run again with warmed caches.
    /// </summary>
    bool JustFailed(NavRef start, Vector3 startPoint, NavRef goal, Vector3 goalPoint, NavAgent agent, string? startDoor) =>
        s_searchScratch is { Failed: { Exhaustive: true } failed } && failed.Start == start && failed.StartPoint == startPoint
        && failed.Goal == goal && failed.GoalPoint == goalPoint && failed.StartDoor == startDoor && ReferenceEquals(failed.Doors, Doors)
        && failed.DoorsVersion == (Doors?.Version ?? 0) && failed.Agent.Guide is null && agent.Guide is null
        && failed.Agent with { RoadPreference = 0 } == agent with { RoadPreference = 0 }
        && failed.World.TryGetTarget(out var world) && ReferenceEquals(world, World);

    /// <summary>
    /// The last failure of this query. A concurrent caller replacing it only makes the other caller search again.
    /// </summary>
    volatile FailedSearch? _failed;

    /// <summary>
    /// Whether the door a polygon belongs to has been closed at run time.
    /// </summary>
    internal bool IsDoorClosed(ZoneNavMesh mesh, int polygon) =>
        Doors is not null && mesh.DoorOf is { } of && of[polygon] is var d and >= 0 && Doors.IsClosed(mesh.DoorIds![d]);

    /// <summary>
    /// Filters start polygons when continuing from a closed door's edge.
    /// </summary>
    internal bool ClosedStart(NavRef face) => IsDoorClosed(World.Mesh(face.Zone), face.Polygon);

    /// <summary>
    /// The closed door whose polygon <paramref name="start"/> is when the walker at <paramref name="from"/> stands in it; null otherwise. A start the
    /// search snapped to or tried beside the walker gets none, so a walker by a closed gate does not path through it.
    /// </summary>
    string? StartDoorAt(NavRef start, Vector3 from)
    {
        var mesh = World.Mesh(start.Zone);
        if (!IsDoorClosed(mesh, start.Polygon) || mesh.DistanceXz(start.Polygon, from.X, from.Z) > StandsInDoor) return null;

        return mesh.DoorIds![mesh.DoorOf![start.Polygon]];
    }

    /// <summary>
    /// Whether polygon <paramref name="polygon"/> belongs to the closed door the search starts on (<see cref="CorridorSearch.StartDoor"/>). Engine
    /// choice: Meitou's mesh cuts a door's area into polygons of at most <see cref="ZoneNavMesh.MaxVerticesPerPolygon"/> corners, so a walker the
    /// door closed on would otherwise be shut in the one it stands on (#1691: a gate's strip of a wide polygon and a sliver along one side).
    /// </summary>
    static bool OfStartDoor(in CorridorSearch search, ZoneNavMesh mesh, int polygon) =>
        search.StartDoor is { } door && mesh.DoorIds![mesh.DoorOf![polygon]] == door;

    /// <summary>
    /// Result of the polygon search before string pulling.
    /// </summary>
    public sealed record Corridor(List<NavRef> Polygons, Vector3 Start, Vector3 Goal, int Iterations);

    /// <summary>
    /// One polygon reached by a search: its cost so far and estimate, and the key of the node it was reached from (-1 for the start).
    /// </summary>
    struct Node
    {
        /// <summary>
        /// The polygon this node stands for.
        /// </summary>
        public NavRef Ref;
        /// <summary>
        /// The point the search entered the polygon at.
        /// </summary>
        public Vector3 Position;
        /// <summary>
        /// The cost from the start (G) and that plus the estimate to the goal (F, the open list's priority).
        /// </summary>
        public float G, F;
        /// <summary>
        /// What two entries into the polygon are compared by: the cost so far plus the straight way on to the goal at the polygon's own cost
        /// factor (<see cref="Relax"/>).
        /// </summary>
        public float Through;
        /// <summary>
        /// The node index of the parent node in the search tree (-1 for the start).
        /// </summary>
        public int Parent;
        /// <summary>
        /// Intrusive linked-list link inside the bucket chain (-1 for end of chain).
        /// </summary>
        public int Next;
        /// <summary>
        /// Iteration of the first expansion, retained when a narrow exit reopens this polygon. Zero for a node still waiting in the open list.
        /// </summary>
        public int FirstVisit;
        /// <summary>
        /// Whether the node has been expanded.
        /// </summary>
        public bool Closed;
        /// <summary>
        /// Whether the polygon is part of the start's dead end, left through exits too narrow for the radius (<see cref="SqueezeOut"/>).
        /// </summary>
        public bool Squeezed;
    }

    /// <summary>
    /// A thread's A* state, reused by every search on it.
    /// </summary>
    sealed class SearchScratch
    {
        /// <summary>
        /// Log2 and size of each SOH node page (1024 structs ~ 48 KB, never LOH, never copied on growth).
        /// </summary>
        const int PageShift = 10, PageSize = 1 << PageShift, PageMask = PageSize - 1;

        /// <summary>
        /// Log2 and size of each SOH bucket page (16,384 ints = 64 KB, never LOH).
        /// </summary>
        const int BucketPageShift = 14, BucketPageSize = 1 << BucketPageShift, BucketPageMask = BucketPageSize - 1;

        /// <summary>
        /// SOH hash bucket pages storing 1-based node indices (0 means empty).
        /// </summary>
        readonly List<int[]> _bucketPages = [new int[BucketPageSize]];

        /// <summary>
        /// Bitmask across all allocated bucket pages (<c>(_bucketPages.Count * BucketPageSize) - 1</c>).
        /// </summary>
        int _bucketMask = BucketPageSize - 1;

        /// <summary>
        /// The open list of node indices, by <see cref="Node.F"/>.
        /// </summary>
        public readonly PriorityQueue<int, float> Open = new();
        /// <summary>
        /// The polygon chain of an exact path, consumed by the funnel before this thread searches again. Public corridors own their lists.
        /// </summary>
        public readonly List<NavRef> Chain = [];
        /// <summary>
        /// Scratch buffer of closed polygon keys reused by <see cref="LastSearchReachedRanges"/> so failed searches avoid LOH allocations.
        /// </summary>
        public long[] ReachedKeys = [];
        /// <summary>
        /// Scratch list of coalesced polygon key ranges reused by <see cref="LastSearchReachedRanges"/>.
        /// </summary>
        public readonly List<NavKeyRange> ReachedRanges = [];
        /// <summary>
        /// Whether the last search explored all it could reach without finding its goal (not cut short by <see cref="MaxIterations"/>).
        /// </summary>
        public bool Exhaustive;
        /// <summary>
        /// Whether the last search ran to <see cref="MaxIterations"/> without finding its goal (and without a proposal deadline).
        /// </summary>
        public bool HitLimit;
        /// <summary>
        /// The exact failure whose search tree is still on this thread, if any.
        /// </summary>
        public FailedSearch? Failed;
        /// <summary>
        /// The plan that proved the last search's goal out of reach (null: the search itself did, or nothing is proven).
        /// </summary>
        public SquarePlan? Shut;
        /// <summary>
        /// Whether the search came to a closed door it could not go through.
        /// </summary>
        public bool MetDoor;
        /// <summary>
        /// <see cref="LastSearchReachedRanges"/> of the last search once asked for; null: not yet.
        /// </summary>
        public NavKeyRange[]? Ranges;
        /// <summary>
        /// The last search's iteration count, including stale entries dequeued and the iteration limit check.
        /// </summary>
        public int Iterations;
        /// <summary>
        /// Chunked node storage pages kept across searches on this thread.
        /// </summary>
        readonly List<Node[]> _pages = [];
        /// <summary>
        /// How many nodes the current search has taken.
        /// </summary>
        int _used;

        /// <summary>
        /// Number of nodes allocated in the current search.
        /// </summary>
        public int Count => _used;

        /// <summary>
        /// Reference to node <paramref name="index"/> inside its pinned page.
        /// </summary>
        public ref Node At(int index) => ref _pages[index >> PageShift][index & PageMask];

        /// <summary>
        /// Mixes a 64-bit <see cref="NavRef.Key"/> into an evenly distributed hash bucket index.
        /// </summary>
        static int HashKey(long key)
        {
            ulong x = (ulong)key;
            x ^= x >> 33;
            x *= 0xff51afd7ed558ccdUL;
            x ^= x >> 33;
            return (int)x;
        }

        /// <summary>
        /// Looks up <paramref name="key"/> in the SOH-paged hash table.
        /// </summary>
        public bool TryGetNode(long key, out int index)
        {
            int bucket = HashKey(key) & _bucketMask;
            int head = _bucketPages[bucket >> BucketPageShift][bucket & BucketPageMask];
            for (int cur = head - 1; cur >= 0;)
            {
                ref readonly var node = ref At(cur);
                if (node.Ref.Key == key)
                {
                    index = cur;
                    return true;
                }
                cur = node.Next;
            }
            index = -1;
            return false;
        }

        /// <summary>
        /// Inserts <paramref name="index"/> (whose <see cref="Node.Ref"/> key is already populated) into the SOH-paged hash table.
        /// </summary>
        public void AddNode(long key, int index)
        {
            if (_used > _bucketMask + 1 && _bucketPages.Count < 4)
            {
                while (_bucketPages.Count < 4) _bucketPages.Add(new int[BucketPageSize]);
                _bucketMask = (_bucketPages.Count << BucketPageShift) - 1;
                for (int p = 0; p < _bucketPages.Count; p++) Array.Clear(_bucketPages[p]);
                for (int i = 0; i < _used; i++)
                {
                    if (i == index) continue;
                    ref var n = ref At(i);
                    int b = HashKey(n.Ref.Key) & _bucketMask;
                    ref int slot = ref _bucketPages[b >> BucketPageShift][b & BucketPageMask];
                    n.Next = slot - 1;
                    slot = i + 1;
                }
            }

            int bucket = HashKey(key) & _bucketMask;
            ref int head = ref _bucketPages[bucket >> BucketPageShift][bucket & BucketPageMask];
            At(index).Next = head - 1;
            head = index + 1;
        }

        /// <summary>
        /// Empties the node table and the open list for a new search, keeping their capacity and node pages.
        /// </summary>
        public void Reset()
        {
            Failed = null;
            MetDoor = false;
            Ranges = null;
            Shut = null;

            if (_used <= 512)
            {
                for (int i = 0; i < _used; i++)
                {
                    int b = HashKey(At(i).Ref.Key) & _bucketMask;
                    _bucketPages[b >> BucketPageShift][b & BucketPageMask] = 0;
                }
            }
            else
            {
                for (int p = 0; p < _bucketPages.Count; p++) Array.Clear(_bucketPages[p]);
            }
            Open.Clear();
            _used = 0;
        }

        /// <summary>
        /// Allocates and initializes a node index for polygon <paramref name="at"/> entered at <paramref name="position"/>.
        /// </summary>
        public int Take(NavRef at, Vector3 position, float g, float f)
        {
            int index = _used++;
            int page = index >> PageShift;
            if (page == _pages.Count) _pages.Add(new Node[PageSize]);
            ref var node = ref _pages[page][index & PageMask];
            node = new Node
            {
                Ref = at,
                Position = position,
                G = g,
                F = f,
                Through = float.MaxValue,
                Parent = -1,
                Next = -1,
            };
            return index;
        }
    }

    /// <summary>
    /// This thread's search state, made by its first search.
    /// </summary>
    [ThreadStatic] static SearchScratch? s_searchScratch;

    /// <summary>
    /// The state one <see cref="FindCorridor"/> search shares with its steps.
    /// </summary>
    struct CorridorSearch(SearchScratch scratch, NavAgent agent, Vector3 goalPoint, string? startDoor)
    {
        /// <summary>
        /// The plan over the zones the search keeps to (null: none).
        /// </summary>
        public SquarePlan? Plan;

        /// <summary>
        /// The closed door whose polygon the search starts on (null: none): its other polygons stay open to this search, so a walker the door
        /// closed on walks out of it (<see cref="Relax"/>).
        /// </summary>
        public readonly string? StartDoor = startDoor;

        /// <summary>
        /// The thread's table, queue and nodes.
        /// </summary>
        public readonly SearchScratch Scratch = scratch;

        /// <summary>
        /// The walker searched for.
        /// </summary>
        public readonly NavAgent Agent = agent;

        /// <summary>
        /// The point searched toward.
        /// </summary>
        public readonly Vector3 GoalPoint = goalPoint;

        /// <summary>
        /// The lowest area cost factor, which keeps the heuristic admissible.
        /// </summary>
        public readonly float MinFactor = Math.Min(1f, agent.Water.Min);

        /// <summary>
        /// How many polygons of the start's dead end were opened to their narrow exits (<see cref="SqueezeOut"/>; 0: none yet).
        /// </summary>
        public int Squeezed;
    }

    /// <summary>
    /// A path from <paramref name="from"/> to <paramref name="to"/> for <paramref name="agent"/> (null: <see cref="NavAgent.Human"/>).
    /// </summary>
    public PathResult FindPath(Vector3 from, Vector3 to, NavAgent? agent = null) => FindPath(from, to, agent ?? NavAgent.Human, null, out _);

    /// <summary>
    /// As <see cref="FindPath(Vector3, Vector3, NavAgent?)"/>, from the nearest start polygon <paramref name="skipStart"/> does not rule out;
    /// <paramref name="start"/> is the one taken (Zone −1 when none was found).
    /// </summary>
    public PathResult FindPath(Vector3 from, Vector3 to, NavAgent agent, Func<NavRef, bool>? skipStart, out NavRef start)
    {
        TryFindCorridor(from, to, agent, skipStart, out start, out var path, pull: true);
        return path;
    }

    /// <summary>
    /// Whether a navmesh corridor exists from <paramref name="from"/> to <paramref name="to"/> for <paramref name="agent"/>, without string-pulling:
    /// true when reachable, false when <paramref name="from"/> is on the mesh and no corridor reaches <paramref name="to"/>, null when
    /// <paramref name="from"/> has no start polygon on the loaded mesh.
    /// </summary>
    internal bool? TryCanReach(Vector3 from, Vector3 to, NavAgent agent, Func<NavRef, bool>? skipStart = null) =>
        TryFindCorridor(from, to, agent, skipStart, out _, out _, pull: false);

    /// <summary>
    /// Shared corridor lookup behind <see cref="FindPath(Vector3, Vector3, NavAgent, Func{NavRef, bool}?, out NavRef)"/> and
    /// <see cref="TryCanReach"/>: returns null when no start polygon exists, false when no corridor reaches <paramref name="to"/>, and true
    /// when reachable. Only trace and pull the polygon chain if the caller needs the actual path.
    /// </summary>
    bool? TryFindCorridor(Vector3 from, Vector3 to, NavAgent agent, Func<NavRef, bool>? skipStart, out NavRef start, out PathResult path, bool pull)
    {
        path = PathResult.NotFound;

        if (!TryFindStart(from, out start, out var startPoint, skipStart))
        {
            ClearLastSearch();
            start = new NavRef(-1, -1);
            return null;
        }

        if (s_searchScratch is { } last)
        {
            last.Exhaustive = false;
            last.HitLimit = false;
        }

        if (!World.TryFindGoalPolygon(to, out var goal, out var goalPoint))
        {
            ClearLastSearch();
            return false;
        }

        int doorsVersion = Doors?.Version ?? 0;
        string? startDoor = StartDoorAt(start, from);

        if (JustFailed(start, startPoint, goal, goalPoint, agent, startDoor))
        {
            s_searchScratch!.Exhaustive = true;
            _failed = s_searchScratch.Failed;
            return false;
        }

        int end = RunSearch(start, startPoint, goal, goalPoint, agent, startDoor, 0, null, out var scratch);
        if (end < 0)
        {
            var failure = new FailedSearch(start, startPoint, goal, goalPoint, agent, startDoor, doorsVersion)
            {
                World = new(World),
                Doors = Doors,
                Exhaustive = scratch.Exhaustive,
            };
            scratch.Failed = failure;
            _failed = failure;
            return false;
        }

        if (pull)
        {
            TraceChain(scratch, end, scratch.Chain);
            path = new PathResult(Pull(scratch.Chain, startPoint, goalPoint, agent));
        }

        return true;
    }

    /// <summary>
    /// Clears stale failure metadata on this thread's scratch when a query exits before running a search.
    /// </summary>
    static void ClearLastSearch()
    {
        if (s_searchScratch is not { } last) return;

        last.Exhaustive = false;
        last.HitLimit = false;
        last.Failed = null;
        last.Shut = null;
        last.Ranges = null;
        last.MetDoor = false;
    }

    /// <summary>
    /// The start polygon of a search from <paramref name="from"/>: the nearest within <see cref="StartSnap"/>, else within
    /// <see cref="StrandedNearReach"/>, else within <see cref="StrandedStartReach"/>, skipping those <paramref name="skip"/> rules out.
    /// </summary>
    bool TryFindStart(Vector3 from, out NavRef start, out Vector3 startPoint, Func<NavRef, bool>? skip = null) =>
        World.TryFindPolygon(from, StartSnap, out start, out startPoint, skip)
        || World.TryFindPolygon(from, StrandedNearReach, out start, out startPoint, skip)
        || World.TryFindPolygon(from, StrandedStartReach, out start, out startPoint, skip);

    /// <summary>
    /// Whether a search from <paramref name="from"/> has ground to start on (<see cref="TryFindStart"/>).
    /// </summary>
    internal bool HasStart(Vector3 from) => TryFindStart(from, out _, out _);

    /// <summary>
    /// When the last search on this thread failed after exploring all it could reach or hitting <see cref="MaxIterations"/>, adds the polygons it
    /// closed to <paramref name="into"/> (<see cref="NavRef.Key"/>): neighbouring off-mesh retry starts in the same component would fail the same way.
    /// </summary>
    public static void AddReachedByFailed(HashSet<long> into)
    {
        if (s_searchScratch is { Shut: not null })
        {
            foreach (long key in LastSearchReached()) into.Add(key);
        }
        else if (s_searchScratch is { } s && (s.Exhaustive || s.HitLimit))
        {
            for (int i = 0; i < s.Count; i++)
            {
                ref readonly var node = ref s.At(i);
                if (node.Closed) into.Add(node.Ref.Key);
            }
        }
    }

    /// <summary>
    /// The keys (<see cref="NavRef.Key"/>) of the polygons the last search on this thread closed, ascending: the ground it covered, which is all
    /// its start reaches when it failed without running to <see cref="MaxIterations"/>. Empty before any search.
    /// </summary>
    public static long[] LastSearchReached()
    {
        if (s_searchScratch is not { } s) return [];
        if (s.Shut is not null) return [.. s.Ranges!.SelectMany(r => Enumerable.Range(0, r.Length).Select(k => r.Start + k))];

        int count = 0;
        for (int i = 0; i < s.Count; i++)
        {
            if (s.At(i).Closed) count++;
        }

        if (count == 0) return [];

        var keys = new long[count];
        int index = 0;
        for (int i = 0; i < s.Count; i++)
        {
            ref readonly var node = ref s.At(i);
            if (node.Closed) keys[index++] = node.Ref.Key;
        }

        Array.Sort(keys);
        return keys;
    }

    /// <summary>
    /// Whether the last search on this thread may have been blocked by a closed door (true unless the search was exhaustive and met no closed door).
    /// </summary>
    internal static bool LastSearchMetDoor => s_searchScratch is not { Exhaustive: true, MetDoor: false };

    /// <summary>
    /// Whether the last search on this thread explored all it could reach without finding its goal, so what it did not reach is proven out of reach.
    /// </summary>
    internal static bool LastSearchExhaustive => s_searchScratch is { Exhaustive: true };

    /// <summary>
    /// Whether the last search on this thread ran to <see cref="MaxIterations"/> without finding its goal.
    /// </summary>
    internal static bool LastSearchHitLimit => s_searchScratch is { HitLimit: true };

    /// <summary>
    /// The keys (<see cref="NavRef.Key"/>) of the polygons the last search on this thread closed, coalesced into sorted contiguous ranges so the
    /// remembered ground of a failed search does not allocate LOH arrays.
    /// </summary>
    internal static NavKeyRange[] LastSearchReachedRanges()
    {
        if (s_searchScratch is not { } s) return [];
        if (s.Ranges is { } known) return known;

        int count = 0;
        for (int i = 0; i < s.Count; i++)
            if (s.At(i).Closed) count++;

        if (count == 0) return [];

        if (s.ReachedKeys.Length < count)
            s.ReachedKeys = new long[Math.Max(count, s.ReachedKeys.Length * 2)];

        var keys = s.ReachedKeys;
        int index = 0;
        for (int i = 0; i < s.Count; i++)
        {
            ref readonly var node = ref s.At(i);
            if (node.Closed) keys[index++] = node.Ref.Key;
        }

        return s.Ranges = NavKeyRange.Coalesce(keys.AsSpan(0, count), s.ReachedRanges);
    }

    /// <summary>
    /// A path to <paramref name="to"/>, or, when the goal cannot be reached (or is off the mesh), to the reachable point nearest it: the first part
    /// of a long route, whose end is then left to the next query (docs/game/pathfinding.md, "Long routes").
    /// </summary>
    public PathResult FindPathToward(Vector3 from, Vector3 to, NavAgent? agent = null)
    {
        agent ??= NavAgent.Human;
        if (!TryFindStart(from, out var start, out var startPoint))
        {
            // No search ran: the last one's ground says nothing about this walker (LastSearchExhaustive).
            if (s_searchScratch is { } last) last.Exhaustive = false;
            return PathResult.NotFound;
        }

        if (!World.TryFindGoalPolygon(to, out var goal, out var goalPoint))
            (goal, goalPoint) = (new NavRef(-1, -1), to);

        string? startDoor = StartDoorAt(start, from);
        Corridor? corridor;
        var scratch = s_searchScratch!;
        if (scratch is { Failed: { } failed } && ReferenceEquals(failed, _failed)
            && failed.Start == start && failed.StartPoint == startPoint && failed.Goal == goal && failed.GoalPoint == goalPoint
            && ReferenceEquals(failed.Agent, agent) && failed.StartDoor == startDoor && failed.DoorsVersion == (Doors?.Version ?? 0)
            || JustFailed(start, startPoint, goal, goalPoint, agent, startDoor))
        {
            corridor = scratch.Shut is { } plan ? PlannedPartial(scratch, plan, start, startPoint, agent) : PartialCorridor(scratch, startPoint, goalPoint);
        }
        else corridor = FindCorridor(start, startPoint, goal, goalPoint, agent, true, startDoor);

        return corridor is null ? PathResult.NotFound : new PathResult(Pull(corridor, agent));
    }

    /// <summary>
    /// A* from the start polygon to the goal polygon; null when there is none (or the iteration limit ran out). <paramref name="partial"/>: then the
    /// corridor to the searched polygon nearest the goal point instead.
    /// </summary>
    public Corridor? FindCorridor(NavRef start, Vector3 startPoint, NavRef goal, Vector3 goalPoint, NavAgent agent, bool partial = false) =>
        FindCorridor(start, startPoint, goal, goalPoint, agent, partial, null);

    /// <summary>
    /// The replica's optional search has a deadline shared by the whole order. Only complete corridors can be proposed.
    /// </summary>
    internal Corridor? Propose(NavRef start, Vector3 startPoint, NavRef goal, Vector3 goalPoint, NavAgent agent, long deadline) =>
        FindCorridor(start, startPoint, goal, goalPoint, agent, false, null, deadline);

    /// <summary>
    /// Checks one proposed crossing against the same portal the funnel will use. A closed door or squeezed start needs the ordinary search.
    /// </summary>
    internal bool TryCross(NavRef from, NavRef to, NavAgent agent, Vector3 goal, ref Vector3 at, ref float cost)
    {
        var target = World.Mesh(to.Zone);
        if (!target.Kept[to.Polygon] || IsDoorClosed(target, to.Polygon)) return false;
        if (!FindPortal(from, to, out var left, out var right, out bool leftWall, out bool rightWall)) return false;
        if (!Clears(from, to, left, right, leftWall, rightWall, agent.Radius)) return false;

        var crossing = BestCrossing(at, left, right, goal);
        cost = CrossingCost(cost, at, crossing, TravelFactor(from, agent), target.Areas[to.Polygon]);

        at = crossing;
        return true;
    }

    /// <summary>
    /// Cost up to a portal including entering a door, in the same addition order for search and validation.
    /// </summary>
    static float CrossingCost(float cost, Vector3 at, Vector3 crossing, float factor, byte area)
    {
        cost += Vector3.Distance(at, crossing) * factor;
        if (area == NavArea.Door) cost += OpenDoorCost;

        return cost;
    }

    /// <summary>
    /// The terrain cost of travelling inside a proposed polygon.
    /// </summary>
    internal float TravelFactor(NavRef face, NavAgent agent) => Factor(World.Mesh(face.Zone).Areas[face.Polygon], agent);

    /// <summary>
    /// As the public overload, with the closed door the walker stands in (<see cref="StartDoorAt"/>; null: none), whose polygons stay open to it.
    /// </summary>
    Corridor? FindCorridor(NavRef start, Vector3 startPoint, NavRef goal, Vector3 goalPoint, NavAgent agent, bool partial, string? startDoor, long deadline = 0)
    {
        int last = RunSearch(start, startPoint, goal, goalPoint, agent, startDoor, deadline, null, out var scratch);
        if (last < 0) return !partial ? null : scratch.Shut is { } plan ? PlannedPartial(scratch, plan, start, startPoint, agent) : PartialCorridor(scratch, startPoint, goalPoint);

        return TraceCorridor(scratch, startPoint, goalPoint, last);
    }

    /// <summary>
    /// A gate connection needs the ordinary search result and its explored zones, without tracing a corridor.
    /// </summary>
    internal bool GateConnected(NavRef start, Vector3 startPoint, NavRef goal, Vector3 goalPoint, NavAgent agent, GateSearchCache cache) =>
        RunSearch(start, startPoint, goal, goalPoint, agent, null, 0, cache, out _) >= 0;

    /// <summary>
    /// Searches to the goal or the iteration limit. Only gate labelling reuses portals across searches on one snapshot with a fixed agent.
    /// </summary>
    int RunSearch(NavRef start, Vector3 startPoint, NavRef goal, Vector3 goalPoint, NavAgent agent, string? startDoor, long deadline,
        GateSearchCache? cache, out SearchScratch scratch)
    {
        // The search's table, queue and nodes are the thread's, kept between searches: a fresh set per search was a tenth of the game's garbage
        // (docs/bench.md "Play benchmark").
        scratch = s_searchScratch ??= new SearchScratch();
        scratch.Reset();
        cache?.Begin();

        var open = scratch.Open;
        int first = scratch.Take(start, startPoint, 0, Vector3.Distance(startPoint, goalPoint));
        if (cache is null) scratch.AddNode(start.Key, first);
        else cache.AddNode(start, first);

        open.Enqueue(first, scratch.At(first).F);
        var search = new CorridorSearch(scratch, agent, goalPoint, startDoor);
        bool plans = World.PlansSquares && cache is null && deadline == 0 && startDoor is null && !agent.DoorsClosed;
        var home = World.Mesh(start.Zone);
        bool far = plans && goal.Zone >= 0 && ZoneRooms.Of(World.Mesh(goal.Zone)).WasFar(goal.Polygon, home.ZoneX, home.ZoneZ);
        var (last, iterations) = far ? (-1, 0) : Search(ref search, goal, deadline, cache, plans ? PlanAfter : MaxIterations);
        if (plans && last < 0 && (far || iterations > PlanAfter && search.Squeezed == 0))
        {
            if (!far && goal.Zone >= 0) ZoneRooms.Of(World.Mesh(goal.Zone)).KeepFar(goal.Polygon, home.ZoneX, home.ZoneZ);
            var plan = SquarePlan.Make(this, agent, start, startPoint, goal, goalPoint);
            iterations += plan?.Expanded ?? 0;

            // A start shut in a few polygons may still squeeze out of them, which only the search itself does.
            if (plan is { Shut: not null } && (!far || plan.Ground().Sum(r => r.Length) > SqueezeCluster))
            {
                Settle(scratch, iterations, plan);
                return -1;
            }

            if (plan is { Shut: null })
            {
                var planned = Restart(plan);
                (last, int used) = Search(ref planned, goal, 0, null, MaxIterations - iterations);
                iterations += used;
            }

            // The plan takes its crossings at one place each, so in rare spots only the whole search knows: with the steps that are left.
            if (last < 0 && iterations >= MaxIterations) iterations = MaxIterations + 1;
            else if (last < 0)
            {
                search = Restart(null);
                (last, int used) = Search(ref search, goal, 0, null, MaxIterations - iterations);
                iterations = scratch.Open.Count > 0 && last < 0 ? MaxIterations + 1 : iterations + used;
            }
        }

        CorridorSearch Restart(SquarePlan? plan)
        {
            var scratch = s_searchScratch!;
            scratch.Reset();
            int first = scratch.Take(start, startPoint, 0, 0);
            scratch.AddNode(start.Key, first);
            scratch.Open.Enqueue(first, 0);
            return new CorridorSearch(scratch, agent, goalPoint, startDoor) { Plan = plan };
        }

        Interlocked.Increment(ref s_searches);
        Interlocked.Add(ref s_expanded, iterations);
        if (iterations > MaxIterations) Interlocked.Increment(ref s_exhausted);
        scratch.Iterations = iterations;
        scratch.Exhaustive = deadline == 0 && last < 0 && iterations <= MaxIterations;
        scratch.HitLimit = deadline == 0 && last < 0 && iterations > MaxIterations;

        return last;
    }

    /// <summary>
    /// How many polygons a search looks at before it is planned zone by zone (<see cref="SquarePlan"/>): most are done long before.
    /// </summary>
    const int PlanAfter = 2000;

    /// <summary>
    /// Ends a search whose goal <paramref name="plan"/> proved out of reach.
    /// </summary>
    static void Settle(SearchScratch scratch, int iterations, SquarePlan plan)
    {
        Interlocked.Increment(ref s_searches);
        Interlocked.Add(ref s_expanded, iterations);
        scratch.Iterations = iterations;
        scratch.Exhaustive = true;
        scratch.HitLimit = false;
        scratch.Shut = plan;
        scratch.Ranges = plan.Ground();
        scratch.MetDoor = plan.MetDoor;
    }

    /// <summary>
    /// The corridor to the place nearest the goal among those <paramref name="plan"/> found in reach. The thread's search is afterwards still the
    /// failed one.
    /// </summary>
    Corridor? PlannedPartial(SearchScratch scratch, SquarePlan plan, NavRef start, Vector3 startPoint, NavAgent agent)
    {
        var failed = scratch.Failed;
        int iterations = scratch.Iterations;
        var (face, near) = plan.Nearest();
        Corridor? corridor = null;
        if (face.Zone >= 0 && (face != start || Vector3.Distance(near, startPoint) > PartialStandStill))
            corridor = FindCorridor(start, startPoint, face, near, agent, false, null);

        Settle(scratch, iterations, plan);
        scratch.Failed = failed;
        return corridor;
    }

    /// <summary>
    /// Picks the expanded polygon nearest the goal after a failed search. Expansion order breaks equal-distance ties, including when
    /// <see cref="SqueezeOut"/> reopened a polygon. An iteration-limited search can leave closer polygons queued but never expanded.
    /// </summary>
    Corridor? PartialCorridor(SearchScratch scratch, Vector3 startPoint, Vector3 goalPoint)
    {
        int nearest = 0;
        int visit = 0;
        float distance = float.MaxValue;
        for (int i = 0; i < scratch.Count; i++)
        {
            SafePoint.Every(i);
            ref readonly var node = ref scratch.At(i);
            if (node.FirstVisit == 0) continue;

            // Nearest in 3D, not on the X/Z plane: for a goal on a wall top the ground beside the wall is nearer on the plane than the walkway it
            // lies on.
            var point = NavWorld.ClosestPoint(World.Mesh(node.Ref.Zone), node.Ref.Polygon, goalPoint);
            float d = Vector3.Distance(point, goalPoint);
            if (d < distance || d == distance && node.FirstVisit < visit)
                (nearest, visit, distance) = (i, node.FirstVisit, d);
        }

        // The start polygon itself can be the nearest: a large one runs up to the wall between the walker and the goal, so it walks across it unless
        // it stands there already.
        var face = scratch.At(nearest).Ref;
        var near = NavWorld.ClosestPoint(World.Mesh(face.Zone), face.Polygon, goalPoint);
        if (nearest == 0 && !(Vector3.Distance(near, startPoint) > PartialStandStill)) return null;

        return TraceCorridor(scratch, startPoint, near, nearest);
    }

    /// <summary>
    /// Follows the search tree from the final polygon back to its start.
    /// </summary>
    static Corridor TraceCorridor(SearchScratch scratch, Vector3 startPoint, Vector3 goalPoint, int last)
    {
        var path = new List<NavRef>();
        TraceChain(scratch, last, path);
        return new Corridor(path, startPoint, goalPoint, scratch.Iterations);
    }

    /// <summary>
    /// Fills the caller's polygon list in walking order.
    /// </summary>
    static void TraceChain(SearchScratch scratch, int last, List<NavRef> path)
    {
        path.Clear();
        for (int idx = last; idx >= 0;)
        {
            ref readonly var n = ref scratch.At(idx);
            path.Add(n.Ref);
            idx = n.Parent;
        }

        path.Reverse();
    }

    /// <summary>
    /// The A* loop of <see cref="FindCorridor"/>: the goal's node index when reached (-1: none) and the iterations used.
    /// </summary>
    (int Last, int Iterations) Search(ref CorridorSearch search, NavRef goal, long deadline, GateSearchCache? cache, int most)
    {
        var scratch = search.Scratch;
        var open = scratch.Open;
        int iterations = 0;
        int last = -1;
        while (open.Count > 0 && iterations++ < most)
        {
            if (deadline != 0 && (iterations & 63) == 0 && Stopwatch.GetTimestamp() >= deadline) break;

            SafePoint.Every(iterations);
            int nodeIdx = open.Dequeue();
            ref var node = ref scratch.At(nodeIdx);
            if (node.Closed) continue;
            node.Closed = true;
            if (node.FirstVisit == 0) node.FirstVisit = iterations;

            if (node.Ref == goal)
            {
                last = nodeIdx;
                break;
            }

            var mesh = World.Mesh(node.Ref.Zone);
            if (cache is null) Expand(ref search, nodeIdx, mesh, node.Ref.Polygon);
            else ExpandGate(ref search, nodeIdx, mesh, cache);

            if (open.Count == 0) SqueezeOut(ref search);
        }

        return (last, iterations);
    }

    /// <summary>
    /// A search that ran dry in a dead end of at most <see cref="SqueezeCluster"/> polygons round its start, none of whose exits leaves the radius
    /// clear (a sliver by a stair or a wall the walker was pushed into, or a ledge of a few), opens them again to leave through the narrow exits:
    /// the walker stands there already (docs/game/pathfinding.md, "Own builder"). Again for each dead end the way out leads into, while the count
    /// holds.
    /// </summary>
    static void SqueezeOut(ref CorridorSearch search)
    {
        var scratch = search.Scratch;
        if (scratch.Count > SqueezeCluster || scratch.Count == search.Squeezed) return;

        search.Squeezed = scratch.Count;
        for (int i = 0; i < scratch.Count; i++)
        {
            ref var node = ref scratch.At(i);
            if (node.Squeezed) continue;

            node.Squeezed = true;
            node.Closed = false;
            scratch.Open.Enqueue(i, node.F);
        }
    }

    /// <summary>
    /// Relaxes every way out of polygon <paramref name="p"/>: its neighbours, its tile links and the world's links.
    /// </summary>
    void Expand(ref CorridorSearch search, int nodeIdx, ZoneNavMesh mesh, int p)
    {
        var nodeRef = search.Scratch.At(nodeIdx).Ref;
        float factor = Factor(mesh.Areas[p], search.Agent);
        var edges = mesh.EdgesOf(p);
        while (edges.Next(out int edge, out int to))
        {
            Relax(ref search, nodeIdx, mesh, edge, new NavRef(nodeRef.Zone, to), factor);
        }

        foreach (var link in World.LinksOf(nodeRef))
            Relax(ref search, nodeIdx, mesh, link.Edge, link.To, factor);
    }

    /// <summary>
    /// Walks the same exits as <see cref="Expand"/> in the same order with the gate filter and portal clearances already applied.
    /// A squeezed polygon may use narrow portals just as in <see cref="Relax"/>.
    /// </summary>
    static void ExpandGate(ref CorridorSearch search, int nodeIdx, ZoneNavMesh mesh, GateSearchCache cache)
    {
        var scratch = search.Scratch;
        ref readonly var from = ref scratch.At(nodeIdx);
        float factor = Factor(mesh.Areas[from.Ref.Polygon], search.Agent);
        foreach (ref readonly var exit in cache.Exits(from.Ref, mesh))
        {
            if (exit.Narrow && !from.Squeezed) continue;

            int existing = cache.NodeAt(exit.To);
            if (existing >= 0 && scratch.At(existing).Closed) continue;

            RelaxPortal(ref search, nodeIdx, exit.To, factor, existing, exit.Area, exit.Left, exit.Right, cache);
        }
    }

    /// <summary>
    /// One A* edge: the way from <paramref name="fromIdx"/> through its edge <paramref name="edge"/> into <paramref name="to"/>, when open and wide
    /// enough, improves <paramref name="to"/>'s node.
    /// </summary>
    void Relax(ref CorridorSearch search, int fromIdx, ZoneNavMesh mesh, int edge, NavRef to, float factor)
    {
        var scratch = search.Scratch;
        int nodeIdx = -1;
        if (scratch.TryGetNode(to.Key, out int existing))
        {
            if (scratch.At(existing).Closed) return;
            nodeIdx = existing;
        }

        ref readonly var from = ref scratch.At(fromIdx);
        var agent = search.Agent;
        var target = from.Ref.Zone == to.Zone ? mesh : World.Mesh(to.Zone);
        if (!target.Kept[to.Polygon]) return;

        byte area = target.Areas[to.Polygon];
        if (area == NavArea.Door && (agent.DoorsClosed || IsDoorClosed(target, to.Polygon) && !OfStartDoor(in search, target, to.Polygon)))
        {
            scratch.MetDoor = true;
            return;
        }

        if (search.Plan is { } plan && !plan.Has(to)) return;
        if (!Portal(from.Ref, edge, to, out var left, out var right, out bool leftWall, out bool rightWall)) return;
        if (agent.Guide is { } guide && !guide.Allows(this, to, left, right)) return;

        // Only an end on a wall takes the radius off the portal (as Pull insets it); a tile-border, seam or area-change end has walkable ground
        // beyond.
        if (!Clears(from.Ref, to, left, right, leftWall, rightWall, agent.Radius) && !from.Squeezed) return;

        RelaxPortal(ref search, fromIdx, to, factor, nodeIdx, area, left, right, null);
    }

    /// <summary>
    /// Updates the search tree and queue across a usable portal. Gate and movement searches share all cost and tie decisions.
    /// </summary>
    static void RelaxPortal(ref CorridorSearch search, int fromIdx, NavRef to, float factor, int nodeIdx, byte area,
        Vector3 left, Vector3 right, GateSearchCache? cache)
    {
        var scratch = search.Scratch;
        ref readonly var from = ref scratch.At(fromIdx);

        // A planned way seldom leads straight to the goal, so it looks to where the plan goes on.
        var mid = BestCrossing(from.Position, left, right, search.Plan is null ? search.GoalPoint : search.Plan.Next(to, from.Position));
        float g = CrossingCost(from.G, from.Position, mid, factor, area);

        if (nodeIdx < 0)
        {
            nodeIdx = scratch.Take(to, mid, float.MaxValue, 0);
            if (cache is null) scratch.AddNode(to.Key, nodeIdx);
            else cache.AddNode(to, nodeIdx);
        }

        ref var node = ref scratch.At(nodeIdx);

        // A polygon keeps one entry point. Of two, the cheaper so far is not the better one when it lies farther from the goal across a large
        // polygon of costly ground: the way on is counted at the polygon's own factor (docs/game/pathfinding.md, "Search cost").
        float toGoal = Vector3.Distance(mid, search.GoalPoint);
        float ahead = search.Plan is { } plan ? plan.Left(to, mid) : toGoal * search.MinFactor;
        float through = g + (search.Plan is null ? toGoal * Factor(area, search.Agent) : ahead);
        if (through >= node.Through) return;

        // A dead end's polygons are open again while nodes reached through them stand (SqueezeOut): entered from one of those, the two would be
        // each other's parent and the corridor's walk back to the start would never end.
        if (node.Squeezed && Descends(scratch, fromIdx, nodeIdx)) return;

        node.Through = through;
        node.G = g;
        node.Position = mid;
        node.Parent = fromIdx;
        node.F = g + ahead;
        scratch.Open.Enqueue(nodeIdx, node.F);
    }

    /// <summary>
    /// Whether <paramref name="nodeIdx"/> is <paramref name="ancestorIdx"/> or was reached through it.
    /// </summary>
    static bool Descends(SearchScratch scratch, int nodeIdx, int ancestorIdx)
    {
        for (int idx = nodeIdx; idx >= 0; idx = scratch.At(idx).Parent)
        {
            if (idx == ancestorIdx) return true;
        }
        return false;
    }

    /// <summary>
    /// The point of the portal that makes the way from <paramref name="prev"/> through it to the goal shortest (the portal's ends clamp it), so the
    /// search sees near-straight legs even through thin polygons.
    /// </summary>
    static Vector3 BestCrossing(Vector3 prev, Vector3 left, Vector3 right, Vector3 goal)
    {
        // Exact 3D minimum of |P(t) - prev| + |P(t) - goal| along the portal line: projecting both points onto the edge yields two right triangles
        // of perpendicular distances h1 and h2 whose legs along the edge balance at t = (t1 * h2 + t2 * h1) / (h1 + h2), clamped to [0, 1] because
        // the sum of distances is convex along the line (docs/game/pathfinding.md "Search cost").
        var edge = right - left;
        float e2 = edge.LengthSquared();
        if (e2 < 1e-12f) return left;

        float invE2 = 1f / e2;
        var d1 = prev - left;
        var d2 = goal - left;
        float t1 = Vector3.Dot(d1, edge) * invE2;
        float t2 = Vector3.Dot(d2, edge) * invE2;
        float h1 = (d1 - edge * t1).Length();
        float h2 = (d2 - edge * t2).Length();
        float denom = h1 + h2;
        float t = denom > 1e-12f ? (t1 * h2 + t2 * h1) / denom : 0.5f * (t1 + t2);

        return Vector3.Lerp(left, right, Math.Clamp(t, 0f, 1f));
    }

    /// <summary>
    /// The cost factor of a polygon of <paramref name="area"/> for <paramref name="agent"/>: its water cost for the polygon's wet state, 1 on
    /// dry ground.
    /// </summary>
    static float Factor(byte area, NavAgent agent) => NavArea.WetState(area) is var state and > 0 ? agent.Water[state] : 1;

    /// <summary>
    /// Whether an agent of <paramref name="radius"/> passes from <paramref name="from"/> through its edge <paramref name="edge"/> into
    /// <paramref name="to"/>: the search's clearance rule (a portal end on a wall takes the radius off it).
    /// </summary>
    internal bool Fits(NavRef from, int edge, NavRef to, float radius) =>
        TryPortal(from, edge, to, radius, out _, out _, out bool narrow) && !narrow;

    /// <summary>
    /// Resolves the crossing and the result of its clearance check together, including narrow exits for a squeezed start.
    /// </summary>
    internal bool TryPortal(NavRef from, int edge, NavRef to, float radius, out Vector3 left, out Vector3 right, out bool narrow)
    {
        narrow = false;
        if (!Portal(from, edge, to, out left, out right, out bool leftWall, out bool rightWall)) return false;

        narrow = !Clears(from, to, left, right, leftWall, rightWall, radius);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="radius"/> fits the portal from <paramref name="left"/> to <paramref name="right"/>: each end on a wall takes the
    /// radius off its width. The width is the edge's length, or between two wall ends the distance measured between the collision shapes there
    /// (<see cref="NavPortalMeasure"/>), which the mesh's cells narrow.
    /// </summary>
    bool Clears(NavRef from, NavRef to, Vector3 left, Vector3 right, bool leftWall, bool rightWall, float radius)
    {
        float needed = ((leftWall ? 1 : 0) + (rightWall ? 1 : 0)) * radius;
        float width = Vector2.Distance(new(left.X, left.Z), new(right.X, right.Z));
        if (width >= needed) return true;
        if (!leftWall || !rightWall || from.Zone != to.Zone) return false;

        return World.Mesh(from.Zone).PortalWidths?.Width(left, right) >= needed;
    }

    /// <summary>
    /// The shared segment between a polygon's edge and the polygon behind it: the overlap of the two collinear edges. Left and right are as seen when
    /// walking from <paramref name="from"/> into <paramref name="to"/> (polygons are counter-clockwise on the X/Z plane, so the edge's end is on the
    /// left); also whether each end of the portal is a wall vertex (where the radius must be left clear).
    /// </summary>
    bool Portal(NavRef from, int edge, NavRef to, out Vector3 left, out Vector3 right, out bool leftWall, out bool rightWall)
    {
        var ma = World.Mesh(from.Zone);
        var pa = ma.Polygons[from.Polygon];
        int next = (edge + 1) % pa.Length;
        var a0 = ma.Vertices[pa[edge]];
        var a1 = ma.Vertices[pa[next]];
        left = a1;
        right = a0;
        leftWall = ma.IsWallVertex(pa[next]);
        rightWall = ma.IsWallVertex(pa[edge]);

        bool direct = from.Zone == to.Zone && edge < ZoneNavMesh.MaxVerticesPerPolygon && ma.Neighbours[from.Polygon][edge] == to.Polygon;
        if (direct && ma.IsFullEdge(from.Polygon, edge)) return true;

        // Overlap with the facing edge of the other polygon (the edge that leads back, nearest in position); with no facing edge at all (a degenerate
        // stitch), the whole edge.
        var mb = World.Mesh(to.Zone);
        var pb = mb.Polygons[to.Polygon];
        int best = StrictFacingEdge(a0, a1, mb, pb, out float lo, out float hi);
        if (best < 0) best = LooseFacingEdge(a0, a1, mb, pb, out lo, out hi);
        if (best < 0) return true;

        // The overlap is clamped to the source edge. A full overlap cannot widen or change either wall flag.
        if (lo == 0 && hi == 1)
        {
            if (direct) ma.RememberFullEdge(from.Polygon, edge);

            return true;
        }

        var (loVertex, hiVertex) = WidenOverSplitEdges(from, a0, a1, to, best, ref lo, ref hi);
        right = Vector3.Lerp(a0, a1, lo);
        left = Vector3.Lerp(a0, a1, hi);
        if (hi < 1 - 1e-4f) leftWall = mb.IsWallVertex(hiVertex);
        if (lo > 1e-4f) rightWall = mb.IsWallVertex(loVertex);
        return true;
    }

    /// <summary>
    /// The edge of <paramref name="pb"/> on a0 a1's line (both ends within 0.2 of it) that runs the opposite way and overlaps it, the nearest by
    /// midpoint, with the overlap as fractions along a0 a1; -1 for none.
    /// </summary>
    static int StrictFacingEdge(Vector3 a0, Vector3 a1, ZoneNavMesh mb, int[] pb, out float lo, out float hi)
    {
        lo = hi = 0;
        var d = a1 - a0;
        float len2 = d.X * d.X + d.Z * d.Z;
        if (len2 < 1e-9f) return -1;

        int best = -1;
        float bestDistance = float.MaxValue;
        var mid = (a0 + a1) * 0.5f;
        for (int k = 0; k < pb.Length; k++)
        {
            var b0 = mb.Vertices[pb[k]];
            var b1 = mb.Vertices[pb[(k + 1) % pb.Length]];
            if (DistanceToLine(a0, d, b0) > 0.2f || DistanceToLine(a0, d, b1) > 0.2f) continue;

            float t0 = Along(a0, d, len2, b0);
            float t1 = Along(a0, d, len2, b1);
            if (t1 > t0) continue; // facing edges run the opposite way
            float l = Math.Max(0, t1);
            float h = Math.Min(1, t0);
            if (h - l < 1e-4f) continue;

            float score = Vector3.Distance(mid, (b0 + b1) * 0.5f);
            if (score >= bestDistance) continue;

            (best, bestDistance, lo, hi) = (k, score, l, h);
            if (score == 0) break;
        }

        return best;
    }

    /// <summary>
    /// A near-miss seam (docs/game/pathfinding.md, "Inner seams") or a door join: the facing edge strays off the line, so the overlap is taken with a
    /// looser gap, as loose as the join's (a tighter one cuts a slanted door edge down to a sliver no one fits through). As
    /// <see cref="StrictFacingEdge"/> otherwise.
    /// </summary>
    static int LooseFacingEdge(Vector3 a0, Vector3 a1, ZoneNavMesh mb, int[] pb, out float lo, out float hi)
    {
        lo = hi = 0;
        float gap = Math.Max(NavGeometry.NearMissGap + 0.5f, NavInteriors.JoinDistance);
        int best = -1;
        float bestDistance = float.MaxValue;
        var mid = (a0 + a1) * 0.5f;
        for (int k = 0; k < pb.Length; k++)
        {
            var b0 = mb.Vertices[pb[k]];
            var b1 = mb.Vertices[pb[(k + 1) % pb.Length]];
            if (!NavGeometry.FacingOverlap(a0, a1, b0, b1, gap, out float l, out float h, out _, out _)) continue;

            float score = Vector3.Distance(mid, (b0 + b1) * 0.5f);
            if (score >= bestDistance) continue;

            (best, bestDistance, lo, hi) = (k, score, l, h);
            if (score == 0) break;
        }

        return best;
    }

    /// <summary>
    /// Widens the overlap with the facing edge <paramref name="best"/> of <paramref name="to"/> over the edges either side of it that go on along
    /// a0 a1 (within <see cref="NavGeometry.NearMissGap"/>) and lead back to <paramref name="from"/>: a near-miss T seam splits the other side of
    /// one edge at a vertex off its line, and the part on the line can be a sliver (docs/game/pathfinding.md "Inner seams"). Returns the
    /// vertices of <paramref name="to"/> at the overlap's two ends.
    /// </summary>
    (int Lo, int Hi) WidenOverSplitEdges(NavRef from, Vector3 a0, Vector3 a1, NavRef to, int best, ref float lo, ref float hi)
    {
        var pb = World.Mesh(to.Zone).Polygons[to.Polygon];
        int n = pb.Length;
        // The polygons wind the opposite ways, so the edges after the facing one run on towards a0 (lower fractions), those before it towards a1.
        int last = best;
        for (int k = (best + 1) % n; k != best; k = (k + 1) % n)
        {
            if (!GoesOn(from, a0, a1, to, k, out float l, out float h) || h < lo - 1e-3f || l >= lo) break;
            lo = l;
            last = k;
        }

        int first = best;
        for (int k = (best + n - 1) % n; k != last; k = (k + n - 1) % n)
        {
            if (!GoesOn(from, a0, a1, to, k, out float l, out float h) || l > hi + 1e-3f || h <= hi) break;
            hi = h;
            first = k;
        }

        return (pb[(last + 1) % n], pb[first]);
    }

    /// <summary>
    /// Whether edge <paramref name="k"/> of <paramref name="to"/> faces a0 a1 within <see cref="NavGeometry.NearMissGap"/> and leads back to
    /// <paramref name="from"/>, with its overlap as fractions along a0 a1.
    /// </summary>
    bool GoesOn(NavRef from, Vector3 a0, Vector3 a1, NavRef to, int k, out float lo, out float hi)
    {
        var mb = World.Mesh(to.Zone);
        var pb = mb.Polygons[to.Polygon];
        var b0 = mb.Vertices[pb[k]];
        var b1 = mb.Vertices[pb[(k + 1) % pb.Length]];
        if (!NavGeometry.FacingOverlap(a0, a1, b0, b1, NavGeometry.NearMissGap, out lo, out hi, out _, out _)) return false;

        return LeadsBack(to, k, from);
    }

    /// <summary>
    /// Whether edge <paramref name="k"/> of <paramref name="to"/> leads into <paramref name="from"/>: a shared edge, a link in the zone or a border link.
    /// </summary>
    bool LeadsBack(NavRef to, int k, NavRef from)
    {
        if (to.Zone == from.Zone)
        {
            var mesh = World.Mesh(to.Zone);
            if (mesh.Neighbours[to.Polygon][k] == from.Polygon) return true;

            var links = mesh.LinksOf(to.Polygon);
            for (int i = 0; i < links.Length; i += 2)
                if (links[i] == k && links[i + 1] == from.Polygon) return true;
        }

        foreach (var link in World.LinksOf(to))
            if (link.Edge == k && link.To == from) return true;

        return false;
    }

    /// <summary>
    /// How far along a0 a1 the foot of <paramref name="p"/> lies, as a fraction of it (<paramref name="d"/> = a1 − a0, <paramref name="len2"/> its
    /// squared X/Z length).
    /// </summary>
    static float Along(Vector3 a0, Vector3 d, float len2, Vector3 p) => ((p.X - a0.X) * d.X + (p.Z - a0.Z) * d.Z) / len2;

    /// <summary>
    /// The distance on the X/Z plane from <paramref name="p"/> to the line through <paramref name="a"/> along <paramref name="d"/>.
    /// </summary>
    static float DistanceToLine(Vector3 a, Vector3 d, Vector3 p)
    {
        float len = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
        return MathF.Abs((p.X - a.X) * d.Z - (p.Z - a.Z) * d.X) / len;
    }

    /// <summary>
    /// The place between <paramref name="left"/> and <paramref name="right"/> nearest <paramref name="p"/>.
    /// </summary>
    static Vector3 Nearest(Vector3 left, Vector3 right, Vector3 p)
    {
        var line = right - left;
        return line.LengthSquared() is var l and > 1e-9f ? left + line * Math.Clamp(Vector3.Dot(p - left, line) / l, 0, 1) : left;
    }

    /// <summary>
    /// How long the ways are from the polygons of a zone to <paramref name="polygon"/> without leaving its room (<paramref name="rooms"/>), counted
    /// as a search does; none from those of other rooms.
    /// </summary>
    internal Leg[] WaysTo(int slot, int polygon, Vector3 at, NavAgent agent, int[] rooms, ref int expanded)
    {
        var mesh = World.Mesh(slot);
        var legs = new Leg[mesh.PolygonCount];
        var done = new bool[mesh.PolygonCount];
        Array.Fill(legs, new Leg(float.MaxValue, default, 1));
        var open = new PriorityQueue<int, float>();
        legs[polygon] = new Leg(0, at, Factor(mesh.Areas[polygon], agent));
        open.Enqueue(polygon, 0);
        while (open.TryDequeue(out int p, out _))
        {
            if (done[p]) continue;

            done[p] = true;
            SafePoint.Every(++expanded);
            var leg = legs[p];
            float door = mesh.Areas[p] == NavArea.Door ? OpenDoorCost : 0;
            var edges = mesh.EdgesOf(p);
            while (edges.Next(out int edge, out int to))
            {
                if (rooms[to] != rooms[polygon] || done[to]) continue;
                if (!TryPortal(new(slot, p), edge, new(slot, to), agent.Radius, out var left, out var right, out bool narrow) || narrow) continue;

                var place = Nearest(left, right, leg.Out);
                float way = leg.Left + Vector3.Distance(leg.Out, place) * leg.Factor + door;
                if (way >= legs[to].Left) continue;

                legs[to] = new Leg(way, place, Factor(mesh.Areas[to], agent));
                open.Enqueue(to, way);
            }
        }

        return legs;
    }

    /// <summary>
    /// One polygon on the ways to a place (<see cref="WaysTo"/>): what is left from the point it is left at, and what a unit costs on it.
    /// </summary>
    internal readonly record struct Leg(float Left, Vector3 Out, float Factor);

    // ---- string pulling ----

    /// <summary>
    /// The straight path through a corridor: the funnel over the portals, each pulled in by the agent's radius.
    /// </summary>
    public List<Vector3> Pull(Corridor c, NavAgent agent) => Pull(c.Polygons, c.Start, c.Goal, agent);

    /// <summary>
    /// The portal ends are temporary. Keep up to 768 bytes on the stack and rent a single buffer for longer corridors.
    /// </summary>
    List<Vector3> Pull(List<NavRef> polys, Vector3 start, Vector3 goal, NavAgent agent)
    {
        int capacity = Math.Max(2, polys.Count + 1);
        PortalEnds[]? rented = null;
        Span<PortalEnds> portals = capacity <= 32 ? stackalloc PortalEnds[capacity] : (rented = ArrayPool<PortalEnds>.Shared.Rent(capacity));
        List<Vector3> path;

        try
        {
            int count = Portals(polys, start, goal, agent, portals);
            path = Funnel(portals[..count]);
        }
        finally
        {
            if (rented is not null) ArrayPool<PortalEnds>.Shared.Return(rented);
        }

        // Heights: the surface of the corridor polygon the point lies in.
        for (int i = 0; i < path.Count; i++) path[i] = OnSurface(path[i], polys);

        return path;
    }

    /// <summary>
    /// The two ends of a crossing after wall clearance.
    /// </summary>
    readonly record struct PortalEnds(Vector3 Left, Vector3 Right);

    /// <summary>
    /// The corridor's portals from its start to its goal, as left and right ends, each pulled in by the agent's radius where it touches a wall.
    /// </summary>
    int Portals(List<NavRef> polys, Vector3 start, Vector3 goal, NavAgent agent, Span<PortalEnds> portals)
    {
        int count = 0;
        portals[count++] = new(start, start);

        for (int i = 0; i + 1 < polys.Count; i++)
        {
            var from = polys[i];
            var to = polys[i + 1];
            if (!FindPortal(from, to, out var l, out var r, out bool lw, out bool rw))
            {
                l = r = World.Mesh(to.Zone).Centre(to.Polygon);
            }

            var d = r - l;
            float len = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
            bool OnPortal(Vector3 p) =>
                DistanceToLine(l, d, p) < 1e-3f && (p.X - l.X) * d.X + (p.Z - l.Z) * d.Z is var t && t >= 0 && t <= len * len;

            // A start on the portal's own line (a point on a shared edge) already stands past it: the funnel from a point on its line is degenerate
            // and swung out to the portal's end (Observed, Swamp Village stair foot: 153 for 83).
            if (len > 1e-4f && count == 1 && OnPortal(start)) continue;

            // Pull in by the radius the ends that touch a wall (an obstacle or a drop), never past the middle; the other ends are open ground.
            if (len > 1e-4f)
            {
                var u = d / len;
                float ins = Math.Min(agent.Radius, len / 2);
                float insetL = lw ? ins : 0, insetR = rw ? ins : 0;
                if (lw && rw && insetL + insetR > len) insetL = insetR = len / 2;
                l += u * insetL;
                r -= u * insetR;
            }

            portals[count++] = new(l, r);
        }

        portals[count++] = new(goal, goal);
        return count;
    }

    /// <summary>
    /// The funnel over the portals: the straight path from the corridor's start to its goal, at the portals' heights.
    /// </summary>
    static List<Vector3> Funnel(ReadOnlySpan<PortalEnds> portals)
    {
        var apex = portals[0].Left;
        var path = new List<Vector3> { apex };
        var left = apex;
        var right = apex;
        int apexIndex = 0, leftIndex = 0, rightIndex = 0;

        for (int i = 1; i < portals.Length; i++)
        {
            var (nl, nr) = portals[i];

            // Tighten the right side.
            if (Cross(apex, right, nr) >= 0)
            {
                if (Same(apex, right) || Cross(apex, left, nr) < 0)
                {
                    right = nr;
                    rightIndex = i;
                }
                else
                {
                    path.Add(left);
                    apex = left;
                    apexIndex = leftIndex;
                    left = right = apex;
                    leftIndex = rightIndex = apexIndex;
                    i = apexIndex;
                    continue;
                }
            }
            // Tighten the left side.
            if (Cross(apex, left, nl) <= 0)
            {
                if (Same(apex, left) || Cross(apex, right, nl) > 0)
                {
                    left = nl;
                    leftIndex = i;
                }
                else
                {
                    path.Add(right);
                    apex = right;
                    apexIndex = rightIndex;
                    left = right = apex;
                    leftIndex = rightIndex = apexIndex;
                    i = apexIndex;
                    continue;
                }
            }
        }

        var goal = portals[^1].Left;
        if (!Same(path[^1], goal)) path.Add(goal);
        else path[^1] = goal;

        return path;
    }

    /// <summary>
    /// The point at the height of the corridor polygon it lies in; of stacked ones (a corridor through a ground floor and up onto the roof above it)
    /// the one nearest its own height, so a goal on the roof is not put on the floor under it (Observed: the Bughouse roof beds at Squin).
    /// </summary>
    Vector3 OnSurface(Vector3 p, List<NavRef> polys)
    {
        float best = float.MaxValue, bestRise = float.MaxValue;
        var result = p;
        foreach (var r in polys)
        {
            var m = World.Mesh(r.Zone);
            var onPoly = NavWorld.ClosestPoint(m, r.Polygon, p);
            float d = (onPoly.X - p.X) * (onPoly.X - p.X) + (onPoly.Z - p.Z) * (onPoly.Z - p.Z), rise = MathF.Abs(onPoly.Y - p.Y);
            if (d < 1e-6f && best < 1e-6f ? rise < bestRise - StackedGap : d < best - 1e-6f)
            {
                (best, bestRise) = (d, rise);
                result = new Vector3(p.X, onPoly.Y, p.Z);

                // On this footprint another floor can win only by more than StackedGap, and rise cannot be negative.
                if (best < 1e-6f && bestRise <= StackedGap) break;
            }
        }
        return result;
    }

    /// <summary>
    /// How much nearer in height another polygon under a path point must be to count as the layer it stands on (engine choice: below a storey, as
    /// <see cref="NavmeshWalkability.StandRise"/>; overlapping stair polygons differ by ~1.3 at the Hub).
    /// </summary>
    const float StackedGap = 12;

    /// <summary>
    /// Whether two points coincide on the X/Z plane (within 1e-3).
    /// </summary>
    static bool Same(Vector3 a, Vector3 b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z) < 1e-6f;

    /// <summary>
    /// Positive when c is to the left of the line a → b on the X/Z plane (X right, Z up).
    /// </summary>
    static float Cross(Vector3 a, Vector3 b, Vector3 c) => (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);

    /// <summary>
    /// The portal between two adjacent polygons: across a shared edge or a link in the same zone, else across a border link; false (both ends walls)
    /// when they do not touch.
    /// </summary>
    bool FindPortal(NavRef from, NavRef to, out Vector3 left, out Vector3 right, out bool leftWall, out bool rightWall)
    {
        var m = World.Mesh(from.Zone);
        if (from.Zone == to.Zone)
        {
            var nb = m.Neighbours[from.Polygon];
            for (int e = 0; e < nb.Length; e++)
                if (nb[e] == to.Polygon) return Portal(from, e, to, out left, out right, out leftWall, out rightWall);
            var tl = m.LinksOf(from.Polygon);
            for (int i = 0; i < tl.Length; i += 2)
                if (tl[i + 1] == to.Polygon)
                    return Portal(from, tl[i], to, out left, out right, out leftWall, out rightWall);
        }
        foreach (var link in World.LinksOf(from))
            if (link.To == to) return Portal(from, link.Edge, to, out left, out right, out leftWall, out rightWall);
        left = right = default;
        leftWall = rightWall = true;
        return false;
    }
}
