namespace Meitou.Simulation.Navigation;

/// <summary>
/// Where the navmesh and foliage builds' parallel loops run: dedicated threads (<see cref="ThreadScheduler"/>), below the simulation's workers
/// (above normal). On the default thread pool a background zone build preempted the simulation's workers in the middle of a tick phase, and every
/// phase then waited for the one preempted.
/// </summary>
static class NavBuildScheduler
{
    /// <summary>
    /// The one scheduler every build loop shares.
    /// </summary>
    static readonly ThreadScheduler Shared =
        new("meitou-navbuild", Math.Max(1, Environment.ProcessorCount - 1), Platform.LinuxAffinity.PinCurrentToBackground);

    /// <summary>
    /// Loop options on the build threads with at most <paramref name="workers"/> items at once.
    /// </summary>
    public static ParallelOptions Options(int workers) => Shared.Options(workers);
}
