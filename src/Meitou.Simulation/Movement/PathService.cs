using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement;

/// <summary>
/// A path wanted by one character.
/// </summary>
public readonly record struct PathRequest(
    long Id, CharacterId Character, Vector3 From, Vector3 To, float Radius = 0, WaterCost Water = default, float RoadPreference = 0)
{
    /// <summary>
    /// A client route proposal for the path worker to validate against the server's mesh.
    /// </summary>
    internal byte[]? Route { get; init; }

    /// <summary>
    /// The common path for nearby members of this move order.
    /// </summary>
    internal SquadRoute? Squad { get; init; }

    /// <summary>
    /// Full road waypoints for a committed road route continuation (null for an ordinary search).
    /// </summary>
    internal RoadWaypoint[]? RoadWaypoints { get; init; }

    /// <summary>
    /// Start index in <see cref="RoadWaypoints"/> for the continuation.
    /// </summary>
    internal int RoadStartIndex { get; init; }

    /// <summary>
    /// Cached exit-reachability proof from the character's previous road answer so unchanged worlds skip re-checking the exit.
    /// </summary>
    internal RoadExitProof RoadExitChecked { get; init; }

    /// <summary>
    /// A player's move order: when its goal cannot be reached the way to the nearest place that can is asked for
    /// (<see cref="NavmeshWalkability.StopsNear"/>).
    /// </summary>
    internal bool Nearest { get; init; }
}

/// <summary>
/// The answer to a <see cref="PathRequest"/>: the path (empty when none).
/// </summary>
public readonly record struct PathAnswer(long Id, CharacterId Character, PathResult Path);

/// <summary>
/// Runs path queries off the tick (docs/simulation.md, "Threading": asynchronous services). In <c>synchronous</c> mode a query runs inside
/// <see cref="Submit(CharacterId, Vector3, Vector3, float, WaterCost, float)"/> and its answer is waiting at once, which is what the determinism
/// tests use; otherwise <see cref="Threads"/> threads and one for short requests answer, and an answer is taken in at the first tick after it is
/// ready, so timing can differ between runs (as for the original, whose queries go to a NavMesh thread). A request the same character has replaced
/// by a newer one before a thread took it up is dropped unanswered (the newer one's answer settles the walker). A short request
/// (<see cref="NearDistance"/>) is taken before any long one and has a thread of its own, so a follower's path to its slot does not wait behind long
/// routes. A dedicated server's world (<see cref="ServerScaling"/>) serves its owners in turn and limits each seat's requests per tick
/// (<see cref="PathQueue"/>). <see cref="IWalkability.FindPath"/> must be safe to call from several threads at once.
/// </summary>
public sealed class PathService : IDisposable
{
    /// <summary>
    /// How many failed searches are written to the log (engine choice: a surface that fails every search would fill it).
    /// </summary>
    const int ReportedFailures = 8;

    /// <summary>
    /// The straight distance up to which a request is short (engine choice): a follower's catch-up to its slot, a fighter's way to its target.
    /// </summary>
    const float NearDistance = 1000;

    /// <summary>
    /// The surface the paths are found on (its <c>FindPath</c> runs on the path threads).
    /// </summary>
    readonly IWalkability _walkability;
    /// <summary>
    /// The requests waiting for a path thread (empty for a synchronous service), guarded by <see cref="_gate"/>; replaced when the service starts
    /// as a server's.
    /// </summary>
    PathQueue _queue = new(perOwner: true, int.MaxValue);
    /// <summary>
    /// The lock over <see cref="_queue"/>, <see cref="_started"/> and <see cref="_closed"/>; the path threads wait on it for work.
    /// </summary>
    readonly object _gate = new();
    /// <summary>
    /// The answers ready, taken by <see cref="Drain"/>.
    /// </summary>
    readonly ConcurrentQueue<PathAnswer> _answers = new();

    /// <summary>
    /// Each character's newest request: an older one still queued is skipped.
    /// </summary>
    readonly ConcurrentDictionary<CharacterId, long> _newest = new();
    /// <summary>
    /// Shared by queue releases and every worker wake-up, including those where another worker took the last request.
    /// </summary>
    readonly Predicate<PathRequest> _isStale;
    /// <summary>
    /// The path threads (none for a synchronous service, and none before the first <see cref="BeginTick"/> or request).
    /// </summary>
    Thread[] _threads = [];
    /// <summary>
    /// The last request id handed out (ids count from 1), and the requests dropped as replaced.
    /// </summary>
    long _nextId, _skipped;
    /// <summary>
    /// Client routes the server validated and used.
    /// </summary>
    long _routesAccepted;
    /// <summary>
    /// Client routes that needed a server search instead.
    /// </summary>
    long _routesRejected;
    /// <summary>
    /// Requests asked and not answered or dropped yet.
    /// </summary>
    int _pending;
    /// <summary>
    /// Searches that threw on a path thread.
    /// </summary>
    int _failed;
    /// <summary>
    /// Set by <see cref="Dispose"/>, which runs once.
    /// </summary>
    bool _disposed;
    /// <summary>
    /// Set under <see cref="_gate"/> once the threads are started (<see cref="Start"/>).
    /// </summary>
    bool _started;
    /// <summary>
    /// Set under <see cref="_gate"/> when the service stops: the threads answer what is queued and end.
    /// </summary>
    bool _closed;

    /// <summary>
    /// Ends the searches under way when the service stops.
    /// </summary>
    readonly Threading.StopSign _stop = new();

    /// <summary>
    /// The requests held back since <see cref="BeginBatch"/>, in the order asked.
    /// </summary>
    readonly List<(PathRequest Request, int Owner, int Lane)> _batch = [];

    /// <summary>
    /// Whether requests wait for <see cref="EndBatch"/>.
    /// </summary>
    bool _batching;

    /// <summary>
    /// The path threads of an asynchronous service that take any request, short ones first (engine choice: a quarter of the cores, 2 to 4; the
    /// simulation's own workers take half); one more takes only short ones. Routes across the world kept every thread 5-7 s while a squad walked,
    /// and its followers, out of steering range of their slots, stood until their short paths came (<b>Observed</b>, #2052).
    /// </summary>
    public static int Threads => Math.Clamp(Environment.ProcessorCount / 4, 2, 4);

    /// <summary>
    /// The owner of a request of a character no seat plays (every NPC shares this one's turn).
    /// </summary>
    public const int NpcOwner = -1;

    /// <summary>
    /// The owner of a direct player order's request in singleplayer, kept separate from autonomous player jobs and NPCs so player clicks respond
    /// promptly in dense worlds.
    /// </summary>
    internal const int PlayerOrderOwner = 1;

    /// <summary>
    /// The owner of an autonomous player character's request (jobs, followers, goals) in singleplayer, kept separate from NPCs.
    /// </summary>
    internal const int PlayerOwner = 2;

    /// <summary>
    /// The path threads that take only short requests when <paramref name="anyRequest"/> threads take any (engine choice: a quarter of them, at
    /// least one).
    /// </summary>
    public static int NearOnlyThreads(int anyRequest) => Math.Max(1, anyRequest / 4);

    /// <summary>
    /// A path service over <paramref name="walkability"/>: <paramref name="synchronous"/> answers each request at once on the caller's thread;
    /// otherwise <see cref="Threads"/> background threads and one for short requests answer them, started at the first <see cref="BeginTick"/> or
    /// request.
    /// </summary>
    public PathService(IWalkability walkability, bool synchronous)
    {
        this._walkability = walkability;
        _isStale = IsStale;
        IsSynchronous = synchronous;
    }

    /// <summary>
    /// Whether requests are answered at once on the caller's thread (no path threads).
    /// </summary>
    public bool IsSynchronous { get; }

    /// <summary>
    /// Queries asked so far.
    /// </summary>
    public long Submitted => Interlocked.Read(ref _nextId);

    /// <summary>
    /// Requests dropped because the same character asked again before a thread took them up.
    /// </summary>
    public long Skipped => Interlocked.Read(ref _skipped);

    /// <summary>
    /// Client proposals used in place of a path search.
    /// </summary>
    internal long RoutesAccepted => Interlocked.Read(ref _routesAccepted);

    /// <summary>
    /// Proposals that failed validation and fell back to a path search.
    /// </summary>
    internal long RoutesRejected => Interlocked.Read(ref _routesRejected);

    /// <summary>
    /// Requests asked and not answered or dropped yet (queued or being searched).
    /// </summary>
    public int Pending => Volatile.Read(ref _pending);

    /// <summary>
    /// Asks for a path of a character no seat plays; returns the request id.
    /// </summary>
    public long Submit(CharacterId character, Vector3 from, Vector3 to, float radius = 0, WaterCost water = default, float roadPreference = 0) =>
        Submit(character, NpcOwner, from, to, radius, water, roadPreference);

    /// <summary>
    /// Asks for a path of a character of <paramref name="owner"/> (a seat's number, or <see cref="NpcOwner"/>); returns the request id. The owner
    /// only matters to a server's service, which serves owners in turn and limits each seat's requests per tick.
    /// </summary>
    public long Submit(CharacterId character, int owner, Vector3 from, Vector3 to, float radius = 0, WaterCost water = default,
        float roadPreference = 0) => Submit(character, owner, from, to, radius, water, roadPreference, null);

    /// <summary>
    /// Queues a request with an optional route to check or road waypoints to continue on the same worker that would search for the path.
    /// </summary>
    internal long Submit(CharacterId character, int owner, Vector3 from, Vector3 to, float radius, WaterCost water, float roadPreference,
        byte[]? route, RoadWaypoint[]? roadWaypoints = null, int roadStartIndex = 0, RoadExitProof roadExitChecked = default,
        SquadRoute? squad = null, bool nearest = false)
    {
        long id = Interlocked.Increment(ref _nextId);
        var request = new PathRequest(id, character, from, to, radius, water, roadPreference)
        {
            Squad = squad,
            Route = route,
            RoadWaypoints = roadWaypoints,
            RoadStartIndex = roadStartIndex,
            RoadExitChecked = roadExitChecked,
            Nearest = nearest,
        };

        if (IsSynchronous)
        {
            _answers.Enqueue(Answer(request));
            return id;
        }

        _newest[character] = id;
        Interlocked.Increment(ref _pending);
        Enqueue(request, owner);
        return id;
    }

    /// <summary>
    /// Starts a tick of the world (serial, before its requests): the first call starts the threads, a server's by <paramref name="server"/> (null:
    /// a single player's); each call lets through the requests a seat's limit held back in the tick before. The answers are taken in as ever, by
    /// <see cref="Drain"/> at the next tick's inputs.
    /// </summary>
    public void BeginTick(ServerScaling? server)
    {
        if (IsSynchronous) return;

        lock (_gate)
        {
            if (_closed) return;

            if (!_started)
            {
                Start(server);
                return;
            }

            int dropped = _queue.Release(_isStale);
            if (dropped > 0)
            {
                Interlocked.Add(ref _skipped, dropped);
                Interlocked.Add(ref _pending, -dropped);
            }
            if (_queue.HasReady) Monitor.PulseAll(_gate);
        }
    }

    /// <summary>
    /// Starts the path threads (under <see cref="_gate"/>): a server's queue and counts by <paramref name="server"/>, or a single player's.
    /// </summary>
    void Start(ServerScaling? server)
    {
        _started = true;
        int anyRequest = server?.PathThreads ?? Threads;
        if (server is not null) _queue = new PathQueue(perOwner: true, Math.Max(1, server.PathRequestsPerSeatPerTick));

        _threads = new Thread[anyRequest + NearOnlyThreads(anyRequest)];
        for (int i = 0; i < _threads.Length; i++)
        {
            bool nearOnly = i >= anyRequest;
            _threads[i] = new Thread(() =>
            {
                Platform.LinuxAffinity.PinCurrentToBackground();
                Work(nearOnly);
            }) { IsBackground = true, Name = $"Meitou.Sim paths {i + 1}" };
            _threads[i].Start();
        }
    }

    /// <summary>
    /// Queues a request of <paramref name="owner"/> for the path threads on its lane (<see cref="NearDistance"/>) and wakes them.
    /// </summary>
    void Enqueue(PathRequest request, int owner)
    {
        var flat = new Vector2(request.To.X - request.From.X, request.To.Z - request.From.Z);
        int lane = flat.LengthSquared() <= NearDistance * NearDistance ? PathQueue.NearLane : PathQueue.FarLane;

        if (_batching)
        {
            _batch.Add((request, owner, lane));
            return;
        }

        lock (_gate)
        {
            if (!_started && !_closed) Start(null);

            _queue.Add(request, owner, lane);
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>
    /// Holds the requests that follow back until <see cref="EndBatch"/>, for a serial pass that asks for many: each one queued by itself wakes every
    /// path thread, and the pass then waits for the gate they hold.
    /// </summary>
    internal void BeginBatch() => _batching = !IsSynchronous;

    /// <summary>
    /// Queues the requests since <see cref="BeginBatch"/> in their order and wakes the path threads once.
    /// </summary>
    internal void EndBatch()
    {
        _batching = false;
        if (_batch.Count == 0) return;

        lock (_gate)
        {
            if (!_started && !_closed) Start(null);

            foreach (var (request, owner, lane) in _batch) _queue.Add(request, owner, lane);
            Monitor.PulseAll(_gate);
        }

        _batch.Clear();
    }

    /// <summary>
    /// Whether the character of <paramref name="request"/> has asked again since.
    /// </summary>
    bool IsStale(PathRequest request) => _newest.TryGetValue(request.Character, out long latest) && latest != request.Id;

    /// <summary>
    /// Uses a validated route when available. Otherwise searches through <see cref="IAgentWalkability"/> when the request has a radius, water costs
    /// or a road preference and the surface takes them, else the plain query.
    /// </summary>
    PathAnswer Answer(PathRequest r)
    {
        var answer = Search(r);
        if (!r.Nearest || !answer.Path.Unreachable || answer.Path.GoesOn || NavmeshWalkability.Of(_walkability) is not { StopsNear: true } nav)
            return answer;

        return answer with { Path = nav.NearestTo(r.From, r.To, NavAdapter.AgentFor(r.Radius, r.Water, 0)) };
    }

    /// <summary>
    /// The path of a request as the search finds it.
    /// </summary>
    PathAnswer Search(PathRequest r)
    {
        if (r.Squad?.PathFor(r) is { } shared) return new(r.Id, r.Character, shared);

        if (r.RoadWaypoints is { } waypoints
            && NavAdapter.ContinueRoad(_walkability, r.From, r.To, waypoints, r.RoadStartIndex, r.RoadExitChecked, r.Radius, r.Water,
                r.RoadPreference) is { } roadPath)
        {
            return new(r.Id, r.Character, roadPath);
        }

        List<(Vector2 Point, float Width)>? roadVia = null;
        bool roadsChecked = false;
        if (r.Route is { } route)
        {
            if (ClientCorridor.Validate(_walkability, r, route, out roadVia, out roadsChecked) is { } validated)
            {
                Interlocked.Increment(ref _routesAccepted);
                return new(r.Id, r.Character, validated);
            }

            Interlocked.Increment(ref _routesRejected);
        }

        if (roadVia is not null
            && NavAdapter.FindPathWithRoad(_walkability, r.From, r.To, r.Radius, r.Water, r.RoadPreference, roadVia) is { } fromRoad)
        {
            return new(r.Id, r.Character, fromRoad);
        }

        float roadPref = roadsChecked ? 0 : r.RoadPreference;
        bool agentQuery = r.Radius > 0 || r.Water.IsSet || roadPref > 0;
        var path = agentQuery && _walkability is IAgentWalkability agent
            ? agent.FindPath(r.From, r.To, r.Radius, r.Water, roadPref)
            : _walkability.FindPath(r.From, r.To);

        return new(r.Id, r.Character, path);
    }

    /// <summary>
    /// A path thread's loop: answers each queued request it takes (only short ones when <paramref name="nearOnly"/>) unless the same character has
    /// asked again since.
    /// </summary>
    void Work(bool nearOnly)
    {
        Threading.SafePoint.EndsWith(_stop);
        try
        {
            while (Take(nearOnly) is { } r)
            {
                if (IsStale(r))
                    Interlocked.Increment(ref _skipped);
                else
                {
                    _answers.Enqueue(AnswerOrNone(r));
                    _newest.TryRemove(new KeyValuePair<CharacterId, long>(r.Character, r.Id));
                }

                Interlocked.Decrement(ref _pending);
            }
        }
        finally
        {
            Threading.SafePoint.EndsWith(null);
        }
    }

    /// <summary>
    /// The next request for a path thread (<see cref="PathQueue.TryTake(bool, Predicate{PathRequest}, out PathRequest, out int)"/>); it drops stale
    /// queued entries in place, waits for a live one, and gives null once the service has stopped and nothing it takes is left.
    /// </summary>
    PathRequest? Take(bool nearOnly)
    {
        lock (_gate)
        {
            while (true)
            {
                bool found = _queue.TryTake(nearOnly, _isStale, out var request, out int dropped);
                if (dropped > 0)
                {
                    Interlocked.Add(ref _skipped, dropped);
                    Interlocked.Add(ref _pending, -dropped);
                }

                if (found) return request;
                if (_closed) return null;

                Monitor.Wait(_gate);
            }
        }
    }

    /// <summary>
    /// How often a search that failed with an error is made again, as an ordinary one: no path means the order is lost, and an error does not say
    /// that there is none.
    /// </summary>
    const int Again = 2;

    /// <summary>
    /// <see cref="Answer"/> on a path thread, where a search that throws would end the process: it is answered as no path (the walker hears what
    /// it hears of an unreachable goal) and the first <see cref="ReportedFailures"/> are reported.
    /// </summary>
    PathAnswer AnswerOrNone(PathRequest r, int again = Again)
    {
        try
        {
            return Answer(r);
        }
        catch (OperationCanceledException)
        {
            return new(r.Id, r.Character, PathResult.NotFound);
        }
        catch (Exception e)
        {
            if (Interlocked.Increment(ref _failed) <= ReportedFailures)
                Console.Error.WriteLine($"paths     the search from {r.From} to {r.To} failed: {e}");

            return again > 0 ? AnswerOrNone(Ordinary(r), again - 1) : new(r.Id, r.Character, PathResult.NotFound);
        }
    }

    /// <summary>
    /// The request without its group's plan, its road and the client's route: what the ordinary search answers. The walker goes that way by itself.
    /// </summary>
    static PathRequest Ordinary(PathRequest r)
    {
        r.Squad?.Failed();
        return r with { Squad = null, Route = null, RoadWaypoints = null };
    }

    /// <summary>
    /// The answers ready now, by request id.
    /// </summary>
    public List<PathAnswer> Drain()
    {
        var list = new List<PathAnswer>();
        while (_answers.TryDequeue(out var a))
            list.Add(a);

        list.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        return list;
    }

    /// <summary>
    /// Stops the threads; safe to call twice (the owning system and the host may both dispose it).
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        lock (_gate)
        {
            _closed = true;
            // Nobody waits for the answers any more: what is queued goes, and the searches under way end at their next safe point.
            int dropped = _queue.Clear();
            Interlocked.Add(ref _skipped, dropped);
            Interlocked.Add(ref _pending, -dropped);
            _stop.Stopped = true;
            Monitor.PulseAll(_gate);
        }

        foreach (var thread in _threads)
            thread.Join();
    }
}
