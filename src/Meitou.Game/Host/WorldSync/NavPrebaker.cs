using System.Diagnostics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Navigation;

namespace Meitou.Game.Host.WorldSync;

/// <summary>
/// A dedicated server's navmesh pre-bake (docs/simulation.md "Server scaling"): asks the navmesh builder for the zones of
/// <see cref="ServerScaling.NavPrebake"/> a few at a time, from the cache or built, so that a character walking into one finds its mesh live. The
/// zones the players need are queued by the streamer too and the builder serves those first (<see cref="NavBuildQueue"/> ranks by the players'
/// characters), so a pre-bake never holds one back for more than the zones in flight.
/// </summary>
sealed class NavPrebaker
{
    /// <summary>
    /// How many zones are asked for at once (engine choice): the builder takes one at a time, so the next is queued when it finishes one and a
    /// zone a player needs waits for at most this many pre-bake zones.
    /// </summary>
    const int InFlight = 3;

    /// <summary>
    /// How many zones are done between two progress lines.
    /// </summary>
    const int ProgressEvery = 50;

    /// <summary>
    /// The zones to ask for, in order; null until <see cref="_plan"/> has them.
    /// </summary>
    Queue<ZoneCoordinate>? _todo;

    /// <summary>
    /// Working out <see cref="_todo"/> on the pool (it reads the heightmap); null when not started.
    /// </summary>
    Task<IReadOnlyList<ZoneCoordinate>>? _plan;

    /// <summary>
    /// The zones asked for and not live yet.
    /// </summary>
    readonly List<Task<NavZoneReady>> _running = [];

    /// <summary>
    /// The zones in the plan, those done and, of those, built (not read from the cache); counted on the main thread.
    /// </summary>
    int _total, _done, _built;

    /// <summary>
    /// Time since the pre-bake started.
    /// </summary>
    readonly Stopwatch _watch = new();

    /// <summary>
    /// When the last batch was submitted, so a busy server can space out speculative work.
    /// </summary>
    long _submitted;

    /// <summary>
    /// Whether the pre-bake has nothing left to do (or was never asked for).
    /// </summary>
    public bool Finished { get; private set; } = true;

    /// <summary>
    /// Starts working out the zones of <paramref name="scaling"/>'s set; nothing happens for <see cref="NavPrebakeSet.None"/>.
    /// </summary>
    public void Start(NavSystem nav, ServerScaling scaling)
    {
        if (scaling.NavPrebake == NavPrebakeSet.None) return;

        Finished = false;
        _watch.Restart();
        _plan = Task.Run(() => nav.PrebakeZones(scaling.NavPrebake, scaling.NavPrebakeTownRadius));
    }

    /// <summary>
    /// Counts finished zones between ticks. When no player waits for a mesh, requests up to <see cref="InFlight"/> at once. Ends the pre-bake at
    /// <paramref name="mostLoaded"/> loaded zones (<see cref="ServerNavBudget.LowWater"/>) to avoid evicting zones players have just left.
    /// </summary>
    public void Step(NavSystem nav, int mostLoaded)
    {
        if (Finished || !TakePlan()) return;

        CountDone();
        if (_running.Count == 0 && (_todo!.Count == 0 || !HasRoom(nav, mostLoaded)))
        {
            Finish();
            return;
        }

        int limit = nav.BackgroundBudget.PrebakeLimit(InFlight, Stopwatch.GetElapsedTime(_submitted).TotalSeconds);
        if (_running.Count >= limit || nav.PlayersWaiting) return;

        while (_running.Count < limit && HasRoom(nav, mostLoaded) && _todo!.TryDequeue(out var zone))
        {
            _running.Add(nav.LoadZone(zone));
            _submitted = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>
    /// Whether one more zone may be asked for: the loaded zones and those in flight are fewer than <paramref name="mostLoaded"/>.
    /// </summary>
    bool HasRoom(NavSystem nav, int mostLoaded) => nav.Walkability.World.ZoneCount + _running.Count < mostLoaded;

    /// <summary>
    /// Takes the plan when it is made; false while it is not (or when it failed: logged, and the pre-bake ends).
    /// </summary>
    bool TakePlan()
    {
        if (_todo is not null) return true;
        if (_plan is not { IsCompleted: true } plan) return false;

        if (plan.Status != TaskStatus.RanToCompletion)
        {
            Console.Error.WriteLine($"navmesh   pre-bake plan failed: {plan.Exception?.GetBaseException().Message}");
            Finished = true;
            return false;
        }

        _todo = new Queue<ZoneCoordinate>(plan.Result);
        _total = _todo.Count;
        Console.WriteLine($"navmesh   pre-bake of {_total} zone(s) started");
        return true;
    }

    /// <summary>
    /// Takes the zones that went live (or failed or were cancelled: not retried) off <see cref="_running"/> and logs the progress.
    /// </summary>
    void CountDone()
    {
        for (int i = _running.Count - 1; i >= 0; i--)
        {
            var task = _running[i];
            if (!task.IsCompleted) continue;

            _running.RemoveAt(i);
            _done++;
            if (task.Status == TaskStatus.RanToCompletion && task.Result.Origin == NavMeshOrigin.Built) _built++;
            if (_done % ProgressEvery == 0) Console.WriteLine($"navmesh   pre-bake {_done}/{_total} zones, {_built} built, {_watch.Elapsed.TotalSeconds:0} s");
        }
    }

    /// <summary>
    /// Logs the end of the pre-bake, with the zones of the plan it left out at the zone budget.
    /// </summary>
    void Finish()
    {
        Finished = true;
        long workingSet = Environment.WorkingSet;
        int leftOut = _todo?.Count ?? 0;
        string budget = leftOut > 0 ? $", {leftOut} left out at the zone budget" : "";
        Console.WriteLine($"navmesh   pre-bake done: {_done} zone(s), {_built} built, {_done - _built} from the cache{budget}, " +
            $"{_watch.Elapsed.TotalSeconds:0} s, working set {workingSet / 1048576} MB");
    }
}
