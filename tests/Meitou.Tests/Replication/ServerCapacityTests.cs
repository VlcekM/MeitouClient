using Meitou.Data.Parity;
using Meitou.Game.Host;
using Meitou.Online;
using Meitou.Simulation.Session;
using Meitou.Tests.Simulation;

namespace Meitou.Tests.Replication;

/// <summary>
/// Player limits, login capacity and public listings agree for large dedicated servers.
/// </summary>
public class ServerCapacityTests
{
    /// <summary>
    /// A large file limit survives parsing, the command line can override it, and UDP can hold the full queue and handshake reserve.
    /// </summary>
    [Fact]
    public void Dedicated_limits_reach_the_listener_and_browser()
    {
        string file = Path.GetTempFileName();

        try
        {
            File.WriteAllText(file, """{ "listen": 27015, "maxPlayers": 400, "maxQueue": 500 }""");
            var (configured, _) = GameOptions.Split(ServerConfigFile.PrependFromFile(file, ["--server"], out _));
            Assert.Equal(400, configured.MaxPlayers);

            string[] args = ["--server", "--max-players", "450"];
            var (options, _) = GameOptions.Split(ServerConfigFile.PrependFromFile(file, args, out _));
            Assert.Equal(450, options.MaxPlayers);
            Assert.Equal(966, options.ClientLimit);
            Assert.Equal(options.ClientLimit, options.UdpLimit);

            var parity = new ModParityManifest("test", new Dictionary<string, string>(), [], []);
            var info = new ServerIdentity(options, parity, false).Info with { Players = 400 };
            Assert.True(ServerQuery.TryReadReply(ServerQuery.Reply(1, info), 1, out var listed));
            Assert.Equal(400, listed.Players);
            Assert.Equal(450, listed.MaxPlayers);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// Later transport and hosting flags still select the right ceiling. The ordinary UDP ceiling stays in place for smaller limits.
    /// </summary>
    [Fact]
    public void Explicit_limits_follow_the_transport_and_server_mode()
    {
        string[] args = ["--server", "--listen", "27015", "--max-players", "600"];
        var (tcp, _) = GameOptions.Split([.. args, "--transport", "tcp"]);
        var (steam, _) = GameOptions.Split([.. args, "--transport", "steam"]);
        var (hosted, _) = GameOptions.Split([.. args, "--stop-with-host"]);

        Assert.Equal(500, tcp.MaxPlayers);
        Assert.Equal(200, steam.MaxPlayers);
        Assert.Equal(200, hosted.MaxPlayers);
        Assert.Equal(716, hosted.UdpLimit);
    }

    /// <summary>
    /// The fixed clock stays at 15 Hz through a long idle period. Only measured overload should slow admission.
    /// </summary>
    [Fact]
    public void Fixed_slowshift_keeps_the_budget_without_marking_an_idle_server_overloaded()
    {
        var (options, _) = GameOptions.Split(["--server", "--listen", "27015", "--slowshift", "always"]);
        var (world, _, _, _) = ServerTown.Started(options.ServerSettings());
        using var scope = world;
        var clock = new SimulationClock();
        var workload = new ServerWorkload();
        workload.Observe(world, clock, 0, 0);

        for (int i = 0; i < 75; i++)
        {
            world.RunTicks(1);
            workload.Observe(world, clock, clock.TickSeconds, 0.01);
        }

        Assert.True(clock.Slowshift);
        Assert.Equal(1d / 15, clock.TickSeconds, 6);
        Assert.Equal((float)clock.TickSeconds, world.TickSeconds);
        Assert.False(workload.IsOverloaded(world, clock));

        world.RunTicks(1);
        workload.Observe(world, clock, 1, 1);
        Assert.True(workload.IsOverloaded(world, clock));
    }

    /// <summary>
    /// Zero still disables the total connection cap while reserving the normal login queue.
    /// </summary>
    [Fact]
    public void Uncapped_servers_keep_unlimited_connections()
    {
        var (options, _) = GameOptions.Split(["--server", "--listen", "27015", "--max-players", "0"]);

        Assert.Equal(0, options.ClientLimit);
        Assert.Equal(0, options.UdpLimit);
        Assert.Equal(64, options.QueueSlots);
    }
}
