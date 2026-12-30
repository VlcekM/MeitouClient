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

    /// <summary>
    /// A package whose every role list holds only goal 254, with no goal that takes a carried body on (112, 281, 224, 274).
    /// </summary>
    static AiPackage KidnapOnly(int signal = 0)
    {
        var kidnap = new AiGoal(new AiTask("t", "kidnap", TaskType.FinalKidnapperCageJob, TaskPriority.Urgent, TaskTargetType.Specific,
                TaskEndEvent.Nothing), 0, 100, 1);
        return new AiPackage { Id = "kidnap-only", Name = "kidnap-only", Signal = signal, Roles = [[kidnap], [kidnap], [kidnap], [], []] };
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

        public Raid(int threads, AiPackage? package = null, bool? liftFix = null, float koSeconds = 10000)
        {
            var data = ArrestTests.Town();
            var carry = new CarrySystem(BaseGame, BodyOptions.Default, 1) { Relations = data.Relations };
            _population = new PopulationSystem(data);
            Kidnap = new KidnapSystem(data, _population, carry, new KidnapSettings { RecordLog = true });
            var walk = new OpenGroundWalkability((_, _) => 150);
            var systems = new List<ITickSystem>
            {
                new PlayerSystem(),
                new AiSystem(data),
                new MovementSystem(new PathService(walk, true)),
                new BodySystem(BaseGame),
                carry,
                Kidnap,
                new TownDutySystem(data, _population, carry),
            };
            if (liftFix is { } fix)
                systems.Add(new ArrestSystem(new CrimeSystem(data.Relations), BaseGame, new ArrestSettings { LiftFix = fix }) { Carry = carry });
            World = new SimWorld(new WorldSettings { Seed = 31, Threads = threads, PublishSnapshots = false, MinPartitionSize = 1 }, walk, systems);
            World.Fixtures.RegisterSite(World, data, 0);
            int city = data.FactionIndex("50-a");

            var board = new Blackboard([new(0, package ?? Kidnapping())]);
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
            hero.Medical!.KnockOut(koSeconds);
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
    /// A mod package listing goal 254 without any goal that takes a carried body on (112, 281, 224, 274) leaves the victim stuck on the shoulder
    /// even after waking; with <see cref="ArrestSettings.LiftFix"/> enabled, 254 must not lift.
    /// </summary>
    [Fact]
    public void Goal_254_without_cage_or_putdown_goal_does_not_lift_when_lift_fix_is_on()
    {
        using var raid = new Raid(1, package: KidnapOnly(), liftFix: true, koSeconds: 10);
        raid.World.RunTicks(600);

        var raider = raid.World.Characters.Cold(raid.Raider.Slot)!;
        var victim = raid.World.Characters.Cold(raid.Victim.Slot)!;
        Assert.True(raider.Carrying.IsNone, $"raider stayed carrying victim (lifted={raid.Logged(KidnapEventKind.Lifted)}, victimAwake={!victim.Medical!.Incapacitated})");
        Assert.False(raid.Logged(KidnapEventKind.Lifted));
    }

    /// <summary>
    /// Preserves vanilla lift behavior when <see cref="ArrestSettings.LiftFix"/> is off, and during war assaults whose phase ends by carriers.
    /// </summary>
    [Fact]
    public void Goal_254_without_cage_goal_still_lifts_when_lift_fix_is_off_or_in_war_assault()
    {
        using (var off = new Raid(1, package: KidnapOnly(), liftFix: false, koSeconds: 10000))
        {
            off.World.RunTicks(600);
            Assert.True(off.Logged(KidnapEventKind.Lifted), "LiftFix=false should keep vanilla 254 lift");
        }

        using (var assault = new Raid(1, package: KidnapOnly(signal: 32), liftFix: true, koSeconds: 10000))
        {
            assault.World.RunTicks(600);
            Assert.True(assault.Logged(KidnapEventKind.Lifted), "WarAssaultCannibal should still lift under LiftFix=true");
        }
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
