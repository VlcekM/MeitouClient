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
    static AiPackage KidnapOnly(int signal = 0) => GoalPackage("kidnap-only", signal, TaskType.FinalKidnapperCageJob);

    /// <summary>
    /// A test package of <paramref name="signal"/> whose three main role lists (Squad, Squad2, Leader) hold <paramref name="types"/>.
    /// </summary>
    static AiPackage GoalPackage(string id, int signal, params TaskType[] types)
    {
        var goals = new AiGoal[types.Length];
        for (int i = 0; i < types.Length; i++)
            goals[i] = new AiGoal(new AiTask($"g-{(int)types[i]}", $"goal {types[i]}", types[i], TaskPriority.Urgent, TaskTargetType.Specific,
                    TaskEndEvent.Nothing), 0, 100, 1);
        return new AiPackage { Id = id, Name = id, Signal = signal, Roles = [goals, goals, goals, [], []] };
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

        public Raid(int threads, AiPackage? package = null, bool? liftFix = null, float koSeconds = 10000, Blackboard? blackboard = null)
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

            var board = blackboard ?? new Blackboard([new(0, package ?? Kidnapping())]);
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
    /// A split mod board whose running package (<c>Patrol</c> or <c>Plain</c>) lists only 254 while a non-current
    /// <c>CannibalRetreat</c> or <c>CannibalsAtHome</c> package on the same blackboard lists 112: under LiftFix the lift must go ahead so the
    /// carrier's retreat/home package can take the body on (asking only the running lists would deadlock both packages).
    /// </summary>
    [Theory]
    [InlineData(0, 1)]    // Plain + CannibalRetreat (signal 1)
    [InlineData(6, 1)]    // Patrol (signal 6) + CannibalRetreat (signal 1)
    [InlineData(0, 25)]   // Plain + CannibalRetreat (signal 25)
    [InlineData(0, 27)]   // Plain + CannibalsAtHome (signal 27)
    [InlineData(6, 27)]   // Patrol (signal 6) + CannibalsAtHome (signal 27)
    public void Goal_254_on_running_package_lifts_when_112_is_on_non_current_retreat_or_home_package(int patrolSignal, int retreatSignal)
    {
        var kidnapPkg = GoalPackage("split-kidnap", patrolSignal, TaskType.FinalKidnapperCageJob);
        var retreatPkg = GoalPackage("split-destination", retreatSignal, TaskType.FindCageAndPutIn);
        // Higher slot number runs first on a blackboard: kidnapPkg in slot 1 runs while retreatPkg in slot 0 is on the same board, not Current.
        var board = new Blackboard([new(0, retreatPkg), new(1, kidnapPkg)]);

        using var raid = new Raid(1, liftFix: true, koSeconds: 10000, blackboard: board);
        // Resume as on a load so a Patrol package is Current even inside a town (PatrolCanStart's start-only town test does not gate it).
        board.Resume(kidnapPkg);
        board.PatrolStart = raid.World.GameHours;
        raid.World.RunTicks(5);
        Assert.Same(kidnapPkg, board.Current);
        Assert.False(AiSystem.WeighsGoal(raid.World, raid.Raider.Slot, TaskType.FindCageAndPutIn));

        raid.World.RunTicks(600);

        Assert.True(raid.Logged(KidnapEventKind.Lifted), "split board with 112 on a non-current CannibalRetreat/CannibalsAtHome package deadlocked");
    }

    /// <summary>
    /// A timed override package (a running contract holding only 254) with 112 on a slot's <c>CannibalRetreat</c> or <c>CannibalsAtHome</c>
    /// package of the same blackboard: still lifts under LiftFix.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(27)]
    public void Goal_254_on_timed_override_lifts_when_112_is_on_a_slot_retreat_or_home_package(int retreatSignal)
    {
        var retreatPkg = GoalPackage("slot-destination", retreatSignal, TaskType.FindCageAndPutIn);
        var overridePkg = KidnapOnly(signal: 12);   // PackageClass.Contract
        var board = new Blackboard([new(0, retreatPkg)]);
        board.StartContract(overridePkg, now: 0, hours: 10000);

        using var raid = new Raid(1, liftFix: true, koSeconds: 10000, blackboard: board);
        raid.World.RunTicks(5);
        Assert.Same(overridePkg, board.Current);
        Assert.Equal(PackageClass.Contract, board.CurrentClass);
        Assert.False(AiSystem.WeighsGoal(raid.World, raid.Raider.Slot, TaskType.FindCageAndPutIn));

        raid.World.RunTicks(600);

        Assert.True(raid.Logged(KidnapEventKind.Lifted), "254 on a timed override with 112 on a slot package deadlocked");
    }

    /// <summary>
    /// Without any cage/throw-out goal (112, 281, 224, 274) anywhere on the blackboard, 254 still stays down under LiftFix even with several
    /// packages on the board (only non-carry goals listed elsewhere do not count).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void Goal_254_with_no_destination_goal_on_any_board_package_still_does_not_lift(bool? liftFix)
    {
        var secondOnly = KidnapOnly(signal: 0);
        var finderOnly = GoalPackage("kidnap-finder-only", 0, TaskType.FindAndKidnap);
        var board = new Blackboard([new(1, KidnapOnly()), new(1, finderOnly), new(0, secondOnly)]);

        using var raid = new Raid(1, liftFix: liftFix, koSeconds: 10, blackboard: board);
        raid.World.RunTicks(600);

        Assert.True(raid.World.Characters.Cold(raid.Raider.Slot)!.Carrying.IsNone);
        Assert.False(raid.Logged(KidnapEventKind.Lifted));
    }

    /// <summary>
    /// Explicit <c>PackageClass.WarAssault</c> (signal 20) case for a 254-only package under LiftFix=true.
    /// </summary>
    [Fact]
    public void Goal_254_without_cage_goal_still_lifts_in_war_assault_signal_20()
    {
        var pkg = KidnapOnly(signal: 20);
        var board = new Blackboard([new(0, pkg)]);
        using var raid = new Raid(1, liftFix: true, koSeconds: 10000, blackboard: board);

        raid.World.RunTicks(600);

        Assert.Equal(PackageClass.WarAssault, board.CurrentClass);
        Assert.True(raid.Logged(KidnapEventKind.Lifted), "WarAssault (signal 20) should still lift under LiftFix=true");
    }

    /// <summary>
    /// 281 (cage, any body), 224 (Intruder out) and 274 (Throwing out) are all carried-body destinations that keep 254 lifting, whether on
    /// 254's own package or on another package of the blackboard.
    /// </summary>
    [Theory]
    [InlineData(TaskType.FindCageAndPutIn)]
    [InlineData(TaskType.FindCageAndPutDeadguyIn)]
    [InlineData(TaskType.TakeIntruderOutside)]
    [InlineData(TaskType.TakeIntruderOutsideTown)]
    public void Goal_254_paired_with_a_carry_destination_goal_still_lifts(TaskType destination)
    {
        var pkg = GoalPackage("kidnap-with-destination", 0, TaskType.FinalKidnapperCageJob, destination);
        using var raid = new Raid(1, package: pkg, liftFix: true, koSeconds: 10000);

        raid.World.RunTicks(600);

        Assert.True(raid.Logged(KidnapEventKind.Lifted), $"254 with {destination} listed on the same package should still lift");
    }

    [Theory]
    [InlineData(TaskType.FindCageAndPutDeadguyIn)]
    [InlineData(TaskType.TakeIntruderOutside)]
    [InlineData(TaskType.TakeIntruderOutsideTown)]
    public void Goal_254_lifts_when_carry_out_or_dead_body_cage_goal_is_on_a_non_current_package(TaskType destination)
    {
        var kidnapPkg = KidnapOnly();
        var otherPkg = GoalPackage("other-destination-package", 27, destination);
        var board = new Blackboard([new(0, otherPkg), new(1, kidnapPkg)]);

        using var raid = new Raid(1, liftFix: true, koSeconds: 10000, blackboard: board);
        raid.World.RunTicks(5);
        Assert.Same(kidnapPkg, board.Current);

        raid.World.RunTicks(600);

        Assert.True(raid.Logged(KidnapEventKind.Lifted), $"254 should lift with {destination} on another blackboard package");
    }

    /// <summary>
    /// The liftFix: null path (no ArrestSystem in the rig, so the default LiftFix lookup applies, on by default as ArrestSettings.LiftFix): a
    /// 254-only package still stays down while a split package with 112 on the board still lifts.
    /// </summary>
    [Fact]
    public void LiftFix_default_lookup_when_no_arrest_system_applies_lift_fix()
    {
        using (var noCage = new Raid(1, package: KidnapOnly(), liftFix: null, koSeconds: 10))
        {
            noCage.World.RunTicks(600);
            Assert.True(noCage.World.Characters.Cold(noCage.Raider.Slot)!.Carrying.IsNone);
            Assert.False(noCage.Logged(KidnapEventKind.Lifted));
        }

        var kidnapPkg = KidnapOnly();
        var retreatPkg = GoalPackage("default-retreat", 1, TaskType.FindCageAndPutIn);
        var board = new Blackboard([new(0, retreatPkg), new(1, kidnapPkg)]);
        using (var split = new Raid(1, liftFix: null, koSeconds: 10000, blackboard: board))
        {
            split.World.RunTicks(600);
            Assert.True(split.Logged(KidnapEventKind.Lifted));
        }
    }

    /// <summary>
    /// A member already carrying a kidnap victim under 254-only KidnapOnly: 254 never starts a lift while carrying, and under LiftFix it does
    /// not hold the body on its shoulder for another 254 lift (WantsAgain false); with LiftFix off the carry hold still applies.
    /// </summary>
    [Fact]
    public void Already_carrying_member_under_KidnapOnly_holds_or_drops_wants_again_by_lift_fix()
    {
        using (var on = new Raid(1, package: KidnapOnly(), liftFix: true, koSeconds: 10000))
        {
            var table = on.World.Characters;
            table.Cold(on.Raider.Slot)!.Carrying = on.Victim;
            table.Cold(on.Victim.Slot)!.CarriedBy = on.Raider;
            on.World.RunTicks(150);

            Assert.False(on.Logged(KidnapEventKind.Lifted));
            Assert.False(on.Kidnap.WantsAgain(on.World, on.Raider.Slot, table.Cold(on.Raider.Slot)!), "WantsAgain true for KidnapOnly under LiftFix");
        }

        using (var off = new Raid(1, package: KidnapOnly(), liftFix: false, koSeconds: 10000))
        {
            var table = off.World.Characters;
            table.Cold(off.Raider.Slot)!.Carrying = off.Victim;
            table.Cold(off.Victim.Slot)!.CarriedBy = off.Raider;
            off.World.RunTicks(150);

            Assert.True(off.World.Characters.Cold(off.Raider.Slot)!.Carrying == off.Victim, "LiftFix=false control stopped carrying victim");
            Assert.True(off.Kidnap.WantsAgain(off.World, off.Raider.Slot, table.Cold(off.Raider.Slot)!), "LiftFix=false control WantsAgain false");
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
