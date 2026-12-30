using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Raiders kidnapping the downed (docs/simulation.md "Kidnapping"; the finder in docs/game/carry-loot.md 3.2).
/// </summary>
public class KidnapTests
{
    static readonly Vector3 Centre = new(2000, 150, 2000);
    static readonly RaceData Person = new() { StringId = "17-c", Name = "Greenlander", StatMultipliers = Human.StatMultipliers,
            Anatomy = Human.Anatomy, Carriable = true };

    /// <summary>
    /// A package whose every role list holds goal 254 (find and kidnap) and 112 (find and put in a cage: the carrier's own goal cages the body once
    /// 254 is done at the lift), always in their hours.
    /// </summary>
    static AiPackage Kidnapping()
    {
        var kidnap = new AiGoal(new AiTask("t", "kidnap", TaskType.FinalKidnapperCageJob, TaskPriority.Urgent, TaskTargetType.Specific,
                TaskEndEvent.Nothing), 0, 100, 1);
        var cage = new AiGoal(new AiTask("c", "cage", TaskType.FindCageAndPutIn, TaskPriority.Urgent, TaskTargetType.Specific,
                TaskEndEvent.Nothing), 0, 100, 1);
        return new AiPackage { Id = "kidnap", Name = "kidnap", Roles = [[kidnap, cage], [kidnap, cage], [kidnap, cage], [], []] };
    }

    static CharacterId Add(SimWorld world, CharacterCold cold, Vector2 at, Squad squad)
    {
        cold.Race = Person;
        cold.SquadId = squad.Id;
        var id = world.Characters.Spawn(new CharacterHot { Position = Centre + new Vector3(at.X, 0, at.Y), Health = 100, MaxSpeed = 60,
                WalkSpeed = 15 }, cold, 0);
        squad.Members.Add(id);
        if (squad.Leader.IsNone) squad.Leader = id;
        return id;
    }

    /// <summary>
    /// The jail town of the arrest tests with a cannibal-like squad whose package has goal 254 beside a knocked-out player character.
    /// </summary>
    sealed class Raid : IDisposable
    {
        readonly PopulationSystem _population;

        public SimWorld World { get; }
        public KidnapSystem Kidnap { get; }
        public CharacterId Raider { get; }
        public CharacterId Victim { get; }

        public Raid(int threads)
        {
            var data = ArrestTests.Town();
            var carry = new CarrySystem(BaseGame, BodyOptions.Default, 1) { Relations = data.Relations };
            _population = new PopulationSystem(data);
            Kidnap = new KidnapSystem(data, _population, carry, new KidnapSettings { RecordLog = true });
            var walk = new OpenGroundWalkability((_, _) => 150);
            World = new SimWorld(new WorldSettings { Seed = 31, Threads = threads, PublishSnapshots = false, MinPartitionSize = 1 }, walk,
                [new PlayerSystem(), new AiSystem(data), new MovementSystem(new PathService(walk, true)), new BodySystem(BaseGame), carry, Kidnap,
                        new TownDutySystem(data, _population, carry)]);
            World.Fixtures.RegisterSite(World, data, 0);
            int city = data.FactionIndex("50-a");

            var board = new Blackboard([new(0, Kidnapping())]);
            board.Update();
            var raiders = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = city, Town = 0, Ai = board,
                    HomeCentre = new Vector2(Centre.X, Centre.Z), HomeRadius = 500 };
            World.Squads.Add(raiders);
            var raider = new Combatant { Name = "raider" }.MakeCold();
            raider.Faction = city;
            Raider = Add(World, raider, new Vector2(0, 0), raiders);

            var players = new Squad { Id = World.Squads.NextId(), TemplateId = "p", Faction = data.Relations.PlayerFaction };
            World.Squads.Add(players);
            var hero = new Combatant { Name = "hero" }.MakeCold();
            hero.Faction = data.Relations.PlayerFaction;
            hero.IsPlayer = true;
            Victim = Add(World, hero, new Vector2(60, 0), players);
            hero.Medical!.KnockOut(10000);
        }

        public bool Logged(KidnapEventKind kind) => Kidnap.Log.Any(e => e.Kind == kind && e.Victim == Victim);

        public void Dispose()
        {
            World.Dispose();
            _population.Dispose();
        }
    }

    /// <summary>
    /// A carrier that walks takes its captive to the cage at a jog (docs/game/pathfinding.md "Force speed"), as the original's; measured there at 55
    /// with a top speed of 87. Catches the walk to the cage having a mode of its own again: the carrier then runs at its top speed.
    /// </summary>
    [Fact]
    public void A_walking_carrier_jogs_to_the_cage_with_its_captive()
    {
        using var raid = new Raid(1);
        var table = raid.World.Characters;
        var raider = table.Cold(raid.Raider.Slot)!;
        bool ToCage() => raider.Running?.Row == TaskType.FindCageAndPutIn && table.Next[raid.Raider.Slot].Task == (byte)CharacterTask.GoTo;
        for (int i = 0; i < 600 && !ToCage(); i++)
        {
            if (raid.Logged(KidnapEventKind.Lifted)) raider.RunSpeed = SpeedMode.Walk;
            raid.World.RunTick();
        }

        Assert.True(ToCage());
        Assert.Equal(raid.Victim, raider.Carrying);
        Assert.Equal(SpeedMode.Run, table.Next[raid.Raider.Slot].Mode);
    }

    /// <summary>
    /// Putting shackles on a downed character requires standing on the same floor (within <see cref="MovementSystem.FloorSlack"/>): a worker directly
    /// beneath the target on another storey cannot shackle through the ceiling.
    /// </summary>
    [Fact]
    public void Shackling_requires_the_same_floor()
    {
        var walk = new OpenGroundWalkability((_, _) => 150);
        var locks = new LockSystem(BaseGame, BodyOptions.Default);
        using var world = new SimWorld(new WorldSettings { Seed = 33, Threads = 1, PublishSnapshots = false }, walk,
            [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), locks]);
        world.Player.Faction = 1;

        var inv = new Inventory();
        Assert.True(inv.Add(new ItemInstance
        {
            Record = CaptiveSystem.ShacklesRecord, EquipmentSection = "boots", AttachSlot = (int)Meitou.Data.Characters.AttachSlot.Boots,
            Width = 1, Height = 1, IsLocked = true, Quantity = 1, Lock = new LockState { Level = 10, Locked = true },
        }));
        var worker = world.Characters.Spawn(new CharacterHot { Position = new Vector3(2000, 150, 2000), Alive = true, Health = 100, MaxSpeed = 40, WalkSpeed = 15 },
            new CharacterCold { Name = "worker", Race = Person, IsPlayer = true, Faction = 1, Inventory = inv, Medical = MedicalState.Create(Person, 50) }, 0);
        var targetCold = new CharacterCold { Name = "target", Race = Person, Faction = 2, Inventory = new Inventory(), Medical = MedicalState.Create(Person, 50) };
        targetCold.Medical.KnockOut(10000);
        var target = world.Characters.Spawn(new CharacterHot { Position = new Vector3(2000, 190, 2000), Alive = true, Health = 100 }, targetCold, 0);

        world.Commands.Enqueue(new PutShacklesOrder([worker], target) { Tick = 1 });
        world.RunTicks(30);
        Assert.Null(LockSystem.WornShackles(targetCold));

        // On the same floor, shackling succeeds.
        var nearCold = new CharacterCold { Name = "near", Race = Person, Faction = 2, Inventory = new Inventory(), Medical = MedicalState.Create(Person, 50) };
        nearCold.Medical.KnockOut(10000);
        var near = world.Characters.Spawn(new CharacterHot { Position = new Vector3(2000, 150, 2000), Alive = true, Health = 100 }, nearCold, 0);
        world.Commands.Enqueue(new PutShacklesOrder([worker], near) { Tick = world.Tick + 1 });
        world.RunTicks(30);
        Assert.NotNull(LockSystem.WornShackles(nearCold));
    }

    /// <summary>
    /// A slaver running <see cref="TaskType.CaptureNewSlaves"/> on floor 1 cannot capture and shackle an unconscious character directly above on
    /// floor 2 (#4564).
    /// </summary>
    [Fact]
    public void Slaver_capture_does_not_shackle_target_on_another_floor()
    {
        var data = ArrestTests.Town();
        var walk = new OpenGroundWalkability((_, _) => 150);
        var carry = new CarrySystem(BaseGame, BodyOptions.Default, 1) { Relations = data.Relations };
        using var population = new PopulationSystem(data);
        var captives = new CaptiveSystem(data, null, new CaptiveSettings { StripSeconds = 0.05f, CuffSeconds = 0.05f });
        using var world = new SimWorld(new WorldSettings { Seed = 34, Threads = 1, PublishSnapshots = false, MinPartitionSize = 1 }, walk,
            [new PlayerSystem(), new AiSystem(data), new MovementSystem(new PathService(walk, true)), new BodySystem(BaseGame), carry, captives]);
        int city = data.FactionIndex("50-a");

        var captureGoal = new AiGoal(new AiTask("cap", "capture", TaskType.CaptureNewSlaves, TaskPriority.Urgent, TaskTargetType.Specific,
            TaskEndEvent.Nothing), 0, 100, 1);
        var board = new Blackboard([new(0, new AiPackage { Id = "slaver", Name = "slaver", Roles = [[captureGoal], [captureGoal], [], [], []] })]);
        board.Update();
        var slavers = new Squad { Id = world.Squads.NextId(), TemplateId = "s", Faction = city, Town = 0, Ai = board,
            HomeCentre = new Vector2(Centre.X, Centre.Z), HomeRadius = 500 };
        world.Squads.Add(slavers);
        var slaverCold = new Combatant { Name = "slaver" }.MakeCold();
        slaverCold.Faction = city;
        Add(world, slaverCold, Vector2.Zero, slavers);

        var players = new Squad { Id = world.Squads.NextId(), TemplateId = "p", Faction = data.Relations.PlayerFaction };
        world.Squads.Add(players);
        var victimCold = new Combatant { Name = "victim" }.MakeCold();
        victimCold.Faction = data.Relations.PlayerFaction;
        victimCold.IsPlayer = true;
        victimCold.Race = Person;
        victimCold.SquadId = players.Id;
        victimCold.Medical!.KnockOut(10000);
        var victim = world.Characters.Spawn(new CharacterHot { Position = Centre + new Vector3(0, 40, 0), Health = 100 }, victimCold, 0);
        players.Members.Add(victim);
        players.Leader = victim;

        world.RunTicks(120);
        Assert.Equal(0, victimCold.SlaveState);
        Assert.Null(LockSystem.WornShackles(victimCold));
    }

    /// <summary>
    /// The raid (<see cref="Raid"/>): lift, carry, cage; pinned in <see cref="GoldenHashTests"/>.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        using var raid = new Raid(threads);
        var world = raid.World;

        var hashes = new List<ulong>();
        foreach (int target in new[] { 1, 60, 300, 900, 1800 })
        {
            world.RunTicks(target - (int)world.Tick);
            hashes.Add(world.StateHash());
        }
        var cold = world.Characters.Cold(raid.Victim.Slot)!;
        var seen = (Caged: cold.IsImprisoned && cold.InWhat is "0.0:cageA" or "0.0:cageB", cold.Kidnapped,
            Logged: raid.Logged(KidnapEventKind.Lifted) && raid.Logged(KidnapEventKind.Caged));

        // It covers what it is for: the downed player character was lifted, carried to a cage of the raiders' town and held there as kidnapped.
        Assert.True(seen.Caged && seen.Kidnapped && seen.Logged, $"{seen}");

        return hashes;
    }

    /// <summary>
    /// The house's first door has its leaf at the house's position, facing +Z; the second has none.
    /// </summary>
    sealed class HouseDoor : IDoorGate
    {
        public void SetDoorsBlocked(string buildingInstance, bool blocked) { }
        public void ResetDoors() { }
        public DoorSpot? DoorSpotOf(string buildingRecordId, int doorIndex) => doorIndex == 0 ? new(Vector3.Zero, Vector3.UnitZ, 15) : null;
    }
}
