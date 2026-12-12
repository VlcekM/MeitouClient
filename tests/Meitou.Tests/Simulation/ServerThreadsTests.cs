using Meitou.Simulation;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The simulation thread count of a dedicated server (<see cref="ServerScaling.ThreadsFor"/>, docs/simulation.md "Server scaling", "Cores, status
/// towns, ragdoll limbs"): all cores but <see cref="ServerScaling.ReservedCores"/>, at most <see cref="ServerScaling.MaxAutoThreads"/>, at least 1,
/// unless <see cref="ServerScaling.Threads"/> says otherwise.
/// </summary>
public class ServerThreadsTests
{
    /// <summary>
    /// With no explicit count a server takes all cores but two, never fewer than one thread (a 1 or 2 core machine) and never more than sixteen.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(8, 6)]
    [InlineData(16, 14)]
    [InlineData(18, 16)]
    [InlineData(19, 16)]
    [InlineData(64, 16)]
    public void Without_a_set_count_a_server_takes_all_cores_but_two_between_one_and_sixteen(int cores, int expected)
    {
        Assert.Equal(expected, new ServerScaling().ThreadsFor(cores));
        Assert.Equal(expected, ServerScaling.Default.ThreadsFor(cores));
    }

    /// <summary>
    /// A set <see cref="ServerScaling.Threads"/> is used as given on any machine: above the sixteen of the automatic pick, above the cores, and
    /// at least one when it is zero or negative.
    /// </summary>
    [Theory]
    [InlineData(2, 5, 5)]
    [InlineData(1, 3, 3)]
    [InlineData(64, 4, 4)]
    [InlineData(8, 40, 40)]
    [InlineData(8, 0, 1)]
    [InlineData(8, -3, 1)]
    public void A_set_thread_count_overrides_the_cores(int cores, int threads, int expected)
    {
        var server = new ServerScaling { Threads = threads };

        Assert.Equal(expected, server.ThreadsFor(cores));
    }
}
