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
    /// The jail town of the arrest tests with a cannibal-like squad whose package has goal 254 beside a knocked-out player character: lift, carry,
    /// cage; pinned in <see cref="GoldenHashTests"/>.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        var data = ArrestTests.Town();
        var carry = new CarrySystem(BaseGame, BodyOptions.Default, 1) { Relations = data.Relations };
        using var population = new PopulationSystem(data);
        var kidnap = new KidnapSystem(data, population, carry, new KidnapSettings { RecordLog = true });
        var walk = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { Seed = 31, Threads = threads, PublishSnapshots = false, MinPartitionSize = 1 }, walk,
            [new PlayerSystem(), new AiSystem(data), new MovementSystem(new PathService(walk, true)), new BodySystem(BaseGame), carry, kidnap,
                    new TownDutySystem(data, population, carry)]);
        world.Fixtures.RegisterSite(world, data, 0);
        int city = data.FactionIndex("50-a");

        var board = new Blackboard([new(0, Kidnapping())]);
        board.Update();
        var raiders = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = city, Town = 0, Ai = board,
                HomeCentre = new Vector2(Centre.X, Centre.Z), HomeRadius = 500 };
        world.Squads.Add(raiders);
        var raider = new Combatant { Name = "raider" }.MakeCold();
        raider.Faction = city;
        Add(world, raider, new Vector2(0, 0), raiders);

        var players = new Squad { Id = world.Squads.NextId(), TemplateId = "p", Faction = data.Relations.PlayerFaction };
        world.Squads.Add(players);
        var hero = new Combatant { Name = "hero" }.MakeCold();
        hero.Faction = data.Relations.PlayerFaction;
        hero.IsPlayer = true;
        var victim = Add(world, hero, new Vector2(60, 0), players);
        hero.Medical!.KnockOut(10000);

        var hashes = new List<ulong>();
        foreach (int target in new[] { 1, 60, 300, 900, 1800 })
        {
            world.RunTicks(target - (int)world.Tick);
            hashes.Add(world.StateHash());
        }
        var cold = world.Characters.Cold(victim.Slot)!;
        var seen = (Caged: cold.IsImprisoned && cold.InWhat is "0.0:cageA" or "0.0:cageB", cold.Kidnapped,
            Logged: kidnap.Log.Any(e => e.Kind == KidnapEventKind.Lifted && e.Victim == victim)
                    && kidnap.Log.Any(e => e.Kind == KidnapEventKind.Caged && e.Victim == victim));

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
