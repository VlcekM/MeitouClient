using Meitou.Game.Multiplayer;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Replication;

/// <summary>
/// RCON's cheats on the synthetic town run as a server with a seated clan (docs/dedicated-server.md "RCON"): applied at once as the named player's
/// seat, never through the first faction's.
/// </summary>
public sealed class RconCheatsTests
{
    /// <summary>
    /// A player's money goes to their clan alone: the first faction (the host's) keeps its purse.
    /// </summary>
    [Fact]
    public void MoneyPaysTheNamedPlayersFaction()
    {
        var (world, data, seat) = Scene();
        long host = world.Players.Factions[0].Money;
        long clan = seat.Faction.Money;

        Assert.True(Cheats(world, data).TryRun("money", [seat.Name, "500"], out string reply));

        Assert.Equal(clan + 500, seat.Faction.Money);
        Assert.Equal(host, world.Players.Factions[0].Money);
        Assert.Contains($"{clan + 500}", reply);
    }

    /// <summary>
    /// A character cheat by id takes effect before the next tick, as on a paused server.
    /// </summary>
    [Fact]
    public void KillByIdAppliesWithoutATick()
    {
        var (world, data, seat) = Scene();
        var target = world.Characters.IdOf(world.Squads.Find(seat.Squad)!.Members[0].Slot);
        long tick = world.Tick;

        Assert.True(Cheats(world, data).TryRun("kill", ["--id", $"c:{target.Slot}.{target.Generation}"], out string reply));

        Assert.Equal(tick, world.Tick);
        Assert.True(world.Characters.TryResolveNext(target, out int slot));
        Assert.True(world.Characters.Cold(slot)!.Medical!.Dead, reply);
    }

    /// <summary>
    /// The server town with one clan seated and its creation finished.
    /// </summary>
    static (SimWorld World, PopulationData Data, PlayerSeat Seat) Scene()
    {
        var (world, _, data, _) = ServerTown.Started(ServerScaling.Default);
        var seat = ServerTown.JoinClan(world);

        // A clan still making its starter is held out of the world: its characters resolve to no one.
        ServerTown.Give(world, new Meitou.Simulation.Editing.FinishCreation { Tick = world.Tick, Seat = seat.Id });
        return (world, data, seat);
    }

    /// <summary>
    /// The cheats on <paramref name="world"/>.
    /// </summary>
    static RconCheats Cheats(SimWorld world, PopulationData data) => new(() => (world, data));
}
