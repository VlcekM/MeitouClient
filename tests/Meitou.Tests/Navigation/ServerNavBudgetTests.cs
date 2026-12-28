using Meitou.Game.Host;
using Meitou.Game.Host.WorldSync;
using Meitou.Simulation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// A dedicated server can size its navmesh cache independently of the managed heap.
/// </summary>
public class ServerNavBudgetTests
{
    /// <summary>
    /// The file sets the eviction threshold and the command line wins. The pre-bake limit follows that same budget.
    /// </summary>
    [Fact]
    public void Configured_zone_budget_reaches_the_streamer()
    {
        string file = Path.GetTempFileName();

        try
        {
            File.WriteAllText(file, """{ "navZoneBudget": 3072 }""");

            var (configured, _) = GameOptions.Split(ServerConfigFile.PrependFromFile(file, ["--server"], out _));
            var budget = ServerNavBudget.For(configured.ServerSettings()!);
            Assert.Equal(3072, budget.Zones);
            Assert.Equal(2944, budget.LowWater);

            string[] args = ["--server", "--nav-zone-budget", "2048"];
            var (overridden, _) = GameOptions.Split(ServerConfigFile.PrependFromFile(file, args, out _));
            Assert.Equal(2048, overridden.ServerSettings()!.NavZoneBudget);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// Omission leaves dedicated servers on automatic sizing and menu-hosted games unlimited.
    /// </summary>
    [Fact]
    public void Default_budgets_are_unchanged()
    {
        var (dedicated, _) = GameOptions.Split(["--server"]);
        var (hosted, _) = GameOptions.Split(["--server", "--listen", "27015", "--stop-with-host"]);

        Assert.Null(dedicated.ServerSettings()!.NavZoneBudget);
        Assert.Equal(ServerScaling.NoNavZoneBudget, hosted.ServerSettings()!.NavZoneBudget);
    }

    /// <summary>
    /// Only a dedicated server can override the memory-based budget.
    /// </summary>
    [Fact]
    public void Zone_budget_requires_a_dedicated_server()
    {
        Assert.Throws<ArgumentException>(() => GameOptions.Split(["--nav-zone-budget", "3072"]));
        string[] hosted = ["--server", "--listen", "27015", "--stop-with-host", "--nav-zone-budget", "3072"];
        Assert.Throws<ArgumentException>(() => GameOptions.Split(hosted));
    }

    /// <summary>
    /// Reject invalid limits and the reserved unlimited value.
    /// </summary>
    [Theory]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("2147483647")]
    [InlineData("1.5")]
    public void Zone_budget_requires_a_positive_finite_count(string value)
    {
        Assert.Throws<ArgumentException>(() => GameOptions.Split(["--server", "--nav-zone-budget", value]));
    }
}
