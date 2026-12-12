using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The synthetic town run as a dedicated server's world (<see cref="WorldSettings.Server"/>, docs/simulation.md "Server scaling"), for the tests of
/// its anchors, caps and decision look: every standard system, a started game, and helpers that seat clans on it.
/// </summary>
static class ServerTown
{
    /// <summary>
    /// The id of the clan <see cref="JoinClan"/> seats.
    /// </summary>
    public const string ClanId = "server-clan";

    /// <summary>
    /// A started world (every standard system, a population check every <paramref name="checkEvery"/> ticks, no fast zone hopping) with <paramref
    /// name="server"/> as its server settings (null: a single player's world), two ticks run. <paramref name="extra"/> adds records to the
    /// synthetic database, <paramref name="parts"/> picks the systems (the population is always among them).
    /// </summary>
    public static (SimWorld World, PopulationSystem Population, PopulationData Data, Squad Squad) Started(ServerScaling? server, int threads = 1,
        IReadOnlyList<FcsRecord>? extra = null, StandardParts parts = StandardParts.All, int checkEvery = 1)
    {
        var db = SyntheticTown.Database(anatomy: true, items: true, extra: extra);
        var data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var population = new PopulationSettings { CheckEveryTicks = checkEvery, FastZoneHopping = false };
        var systems = SyntheticTown.Standard(data, walk, parts | StandardParts.Population, population);
        var world = new SimWorld(new WorldSettings { Seed = 5, Threads = threads, Server = server }, walk, systems.Systems);
        var squad = systems.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        world.RunTicks(2);

        return (world, systems.Population, systems.Population.Data, squad);
    }

    /// <summary>
    /// Gives <paramref name="command"/> now and runs the tick that applies it.
    /// </summary>
    public static void Give(SimWorld world, SimCommand command)
    {
        world.Commands.Enqueue(command);
        world.RunTicks(1);
    }

    /// <summary>
    /// Seats a new clan (<see cref="ClanId"/>) on the world, started from the test start, and returns its seat (the last one).
    /// </summary>
    public static PlayerSeat JoinClan(SimWorld world)
    {
        Give(world, new PlayerModeCommand(PlayerMode.FreeClans) { Tick = world.Tick });
        Give(world, new SeatJoinCommand(ClanId, "Joiners", "Test start") { Tick = world.Tick });

        return world.Players.Seats[^1];
    }

    /// <summary>
    /// Where the first member of <paramref name="seat"/>'s squad stands.
    /// </summary>
    public static Vector3 SquadPosition(SimWorld world, PlayerSeat seat)
    {
        var squad = world.Squads.Find(seat.Squad)!;

        return world.Characters.Next[squad.Members[0].Slot].Position;
    }
}
