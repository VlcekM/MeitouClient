using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A walkability that logs the paths asked of it and holds the first search until <see cref="Release"/>, so a test can queue requests behind a
/// busy path thread and read the order the queue serves them in. A request is identified by <c>from.X</c>.
/// </summary>
sealed class GatedWalkability : IWalkability
{
    /// <summary>
    /// The ground the paths run over.
    /// </summary>
    readonly OpenGroundWalkability _ground = new(SyntheticTown.Ground);

    /// <summary>
    /// Opened by <see cref="Release"/>; the first search waits for it.
    /// </summary>
    readonly ManualResetEventSlim _gate = new();

    /// <summary>
    /// Set when the first search has started and is waiting at the gate.
    /// </summary>
    readonly ManualResetEventSlim _entered = new();

    /// <summary>
    /// The <c>from.X</c> of every search, in the order they started.
    /// </summary>
    readonly ConcurrentQueue<float> _calls = new();

    /// <summary>
    /// Whether the first search has been let in.
    /// </summary>
    int _first;

    /// <summary>
    /// The searches started so far, by <c>from.X</c>.
    /// </summary>
    public float[] Calls => [.. _calls];

    /// <summary>
    /// Waits until the first search is held at the gate.
    /// </summary>
    public void WaitUntilBusy() => Assert.True(_entered.Wait(TestWaits.Deadline), "a path thread took the first request");

    /// <summary>
    /// Lets the held search (and every later one) through.
    /// </summary>
    public void Release() => _gate.Set();

    /// <summary>
    /// Polls <paramref name="done"/> until it holds, failing the test at the deadline.
    /// </summary>
    public static void WaitFor(Func<bool> done, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(watch.Elapsed < TestWaits.Deadline, what);
            Thread.Sleep(1);
        }
    }

    /// <summary>
    /// The terrain height.
    /// </summary>
    public float GroundHeight(float x, float z) => _ground.GroundHeight(x, z);

    /// <summary>
    /// Whether the terrain is walkable.
    /// </summary>
    public bool IsWalkable(float x, float z) => _ground.IsWalkable(x, z);

    /// <summary>
    /// Logs the request; the first one waits at the gate before answering with a straight path.
    /// </summary>
    public PathResult FindPath(Vector3 from, Vector3 to)
    {
        _calls.Enqueue(from.X);

        if (Interlocked.Exchange(ref _first, 1) == 0)
        {
            _entered.Set();
            _gate.Wait(TestWaits.Deadline);
        }

        return _ground.FindPath(from, to);
    }
}
