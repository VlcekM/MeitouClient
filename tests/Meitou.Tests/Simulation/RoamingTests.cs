using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

public class RoamingTests
{
    static (SimWorld World, PopulationSystem Population) Start(int threads = 1, ulong seed = 3)
    {
        var db = SyntheticTown.Database(roaming: true);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var population = new PopulationSystem(SyntheticTown.Data(db),
                new PopulationSettings { CheckEveryTicks = 15, UnloadGraceSeconds = 600, RoamUnloadGraceSeconds = 5, RoamingShare = 0.7f });
        var world = new SimWorld(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = false }, walk,
            [population, new MovementSystem(new PathService(walk, true))]);
        world.Commands.Enqueue(new FocusCommand(SyntheticTown.Centre) { Tick = 0 });
        return (world, population);
    }

    internal static List<ulong> Scripted(int threads)
    {
        var (w, _) = Start(threads, 9);
        using var world = w;
        var hashes = new List<ulong>();
        int ran = 0;
        foreach (int target in new[] { 100, 800, 2500, 4500, 7000, 9000 })
        {
            if (target == 4500) w.Commands.Enqueue(new FocusCommand(SyntheticTown.Far) { Tick = w.Tick });
            w.RunTicks(target - ran);
            ran = target;
            hashes.Add(w.StateHash());
        }

        Assert.Equal(6, hashes.Distinct().Count());   // the state moves between every checkpoint

        return hashes;
    }
}
