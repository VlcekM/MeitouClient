using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Production;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Server job preparation keeps slot order and reads changes between looks, even within a tick.
/// </summary>
public class DecisionRoundTests
{
    /// <summary>
    /// A keyed job that records the slots the decision look sent to its workers.
    /// </summary>
    sealed class Recorder : IJobSource, ILookRoundSource
    {
        /// <summary>
        /// Ordered slots from the last round.
        /// </summary>
        public int[] Slots { get; private set; } = [];

        /// <summary>
        /// Records the list before the chooser reuses it.
        /// </summary>
        public void BeginLook(SimWorld world, IReadOnlyList<int> slots) => Slots = [.. slots];

        /// <summary>
        /// The copy survives the look.
        /// </summary>
        public void EndLook() { }

        /// <summary>
        /// Never takes a job.
        /// </summary>
        public DecisionCheck CanRun(SimWorld world, int slot, int k) => default;

        /// <summary>
        /// Nothing to start.
        /// </summary>
        public void Start(SimWorld world, int slot, int k) { }
    }

    /// <summary>
    /// A full block, an empty block and a partial tail must be read identically by one or several workers.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Rounds_compact_turns_in_order_and_keep_off_turn_requests(int threads)
    {
        var settings = new WorldSettings { Threads = threads, Server = new ServerScaling() };
        using var world = new SimWorld(settings, new OpenGroundWalkability(SyntheticTown.Ground));
        var recorder = new Recorder();
        world.Decisions.RegisterJob(TaskType.JobMedic, recorder);
        world.Decisions.Bind(1);
        for (int i = 0; i < 131; i++)
        {
            var cold = new CharacterCold { SquadId = 0 };
            if (i is < 64 or >= 128) cold.Jobs.Add(PermaJob.Untargeted(TaskType.JobMedic));

            world.Characters.Spawn(default, cold, 0);
        }

        world.Decisions.Look(world);
        Assert.Equal(Enumerable.Range(0, 64).Concat([128, 129, 130]), recorder.Slots);

        world.Decisions.Bind(15);
        world.Characters.Cold(1)!.Replan = true;
        world.Characters.Cold(30)!.Jobs.Clear();
        world.Decisions.Look(world);

        Assert.Equal([0, 15, 45, 60], recorder.Slots);
        Assert.True(world.Decisions.RowOf(world, 1)!.WasAsked);
    }

    /// <summary>
    /// A work post, operator and pretend action can describe the same worker. Town keys must never collide with bare outpost ids.
    /// </summary>
    [Fact]
    public void Operators_count_once_per_site_and_release_their_place_on_the_next_look()
    {
        using var world = new SimWorld(new WorldSettings(), new OpenGroundWalkability(SyntheticTown.Ground));
        var town = new TownBuilding("site", "mine", "Mine", Vector3.Zero, 0, false, false, []);
        string site = ProductionSystem.TownWorkId(town);
        world.Machines.Add(new Machine { Site = site, Data = new MachineData { Id = "mine", Name = "Mine" } });
        var spot = new HomeSpot(HomeSpotKind.Workstation, Vector3.Zero, 0) { Piece = town.Key };
        var squad = new Squad { Id = 0, TemplateId = "workers" };
        var first = new AiMind { Squad = squad, WorkPost = town, WorkOperate = town };
        var second = new AiMind { Squad = squad, WorkPost = town, Behaviour = AiBehaviour.Sit, PretendAt = spot };
        var worker = new CharacterCold { Ai = first, OperateSite = site };
        var id = world.Characters.Spawn(new CharacterHot { Task = (byte)CharacterTask.Operate }, worker, 0);
        world.Characters.Spawn(new CharacterHot { Task = (byte)CharacterTask.Idle }, new CharacterCold { Ai = second }, 0);

        var counts = new ProductionSystem.OperatorCounts();
        counts.Gather(world);
        world.IdleSeats.StampOperators(world);
        Assert.Equal(2, counts.Count(site));
        Assert.False(world.IdleSeats.Allows(world, id, town, spot));

        worker.OperateSite = null;
        first.WorkOperate = null;
        first.WorkPost = town with { RuntimeKey = town.Key };
        counts.Gather(world);
        world.IdleSeats.StampOperators(world);
        Assert.Equal(1, counts.Count(site));
        Assert.Equal(1, counts.Count(town.Key));
        Assert.True(world.IdleSeats.Allows(world, id, town, spot));
    }

    /// <summary>
    /// Foraging finds only unclaimed unconscious animals with something to take, including changes to the posture and inventory in place.
    /// </summary>
    [Fact]
    public void Foraging_candidates_follow_medical_changes_and_loot_claims()
    {
        using var world = new SimWorld(new WorldSettings(), new OpenGroundWalkability(SyntheticTown.Ground));
        var dog = new CharacterCold { Fighter = new Fighter(null) { IsAnimal = true }, Inventory = new Inventory(), Medical = Healthy() };
        int slot = world.Characters.Spawn(default, dog, 0).Slot;
        var found = new List<int>();
        dog.Medical!.KnockOut(120);
        CarrySystem.CollectForageBodies(world.Characters, [], found);
        Assert.Empty(found);

        dog.Inventory!.Items.Add(new ItemInstance { Record = "meat" });
        CarrySystem.CollectForageBodies(world.Characters, [], found);
        Assert.Equal([slot], found);
        CarrySystem.CollectForageBodies(world.Characters, [slot], found);
        Assert.Empty(found);

        dog.Medical!.WakeUp();
        CarrySystem.CollectForageBodies(world.Characters, [], found);
        Assert.Empty(found);
    }
}
