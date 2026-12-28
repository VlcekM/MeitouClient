using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using static Meitou.Tests.Simulation.SyntheticTown;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The AI (docs/simulation.md "AI"): the package and goal data as docs/game/ai.md reads them, the package choice, and a town that patrols by day and
/// sleeps at night.
/// </summary>
public class AiTests
{
    #region Test setup

    static FcsRecord Task(string id, TaskType type, TaskPriority tier, TaskTargetType target = TaskTargetType.Specific)
    {
        var r = Rec(id, FcsRecordType.AiTask, type.ToString());
        r.Ints["enum"] = (int)type;
        r.Ints["classification"] = (int)tier;
        r.Ints["targeting"] = (int)target;
        r.Ints["ending"] = 0;
        return r;
    }

    /// <summary>
    /// Two packages: "Town base" (the leader keeps the shop; the others patrol 6 to 22, go to bed 22 to 6 at half weight, and have an urgent goal the
    /// engine does not act out) and "Town" inheriting it (a duplicate shop goal at weight 0.5, which the parent's beats in the leader list and which
    /// its squad list takes by the fallback, and a slave goal); a war package of a class not built (signal 20); a running patrol (signal 23: the
    /// leader patrols, the others follow); a retreat (signal 5: everyone goes home); a timed contract (signal 33: everyone sits). The resident Patrol
    /// template lists "Town" at slot 0 and the war at slot 1 unless a test gives it others.
    /// </summary>
    internal static List<FcsRecord> Records()
    {
        var shop = Task("100-t", TaskType.StandAtShopkeeperNode, TaskPriority.NonUrgent);
        var patrol = Task("101-t", TaskType.PatrolTown, TaskPriority.NonUrgent);
        var bed = Task("102-t", TaskType.GoHomeAndGoToBed, TaskPriority.NonUrgent);
        var raid = Task("103-t", TaskType.RaidTown, TaskPriority.Urgent);
        var sit = Task("105-t", TaskType.SitAround, TaskPriority.Fluff);
        var parent = Rec("110-t", FcsRecordType.AiPackage, "Town base");
        parent.References["Leader AI Goals"] = [Ref("100-t", 0, 100, 0)];
        parent.References["Squad AI Goals"] = [Ref("101-t", 6, 22, 0), Ref("102-t", 22, 6, 50), Ref("103-t", 0, 100, 0)];
        var child = Rec("111-t", FcsRecordType.AiPackage, "Town");
        child.References["inherits from"] = [Ref("110-t")];
        child.References["Leader AI Goals"] = [Ref("100-t", 0, 0, 50)];
        child.References["Slave AI Goals"] = [Ref("105-t", 0, 100, 0)];
        var war = Rec("112-t", FcsRecordType.AiPackage, "War");
        war.Ints["signal func"] = 20;
        war.References["Squad AI Goals"] = [Ref("101-t")];
        var walk = Task("120-t", TaskType.Patrol, TaskPriority.NonUrgent);
        var follow = Task("121-t", TaskType.FollowSquadleader, TaskPriority.NonUrgent, TaskTargetType.Leader);
        var retreat = Task("122-t", TaskType.RetreatHometown, TaskPriority.NonUrgent);
        var outing = Rec("113-t", FcsRecordType.AiPackage, "Go out on patrol");
        outing.Ints["signal func"] = 23;
        outing.References["Leader AI Goals"] = [Ref("120-t")];
        outing.References["Squad AI Goals"] = [Ref("121-t")];
        var refresh = Rec("114-t", FcsRecordType.AiPackage, "Retreat and refresh");
        refresh.Ints["signal func"] = 5;
        refresh.References["Leader AI Goals"] = [Ref("122-t")];
        var hired = Rec("115-t", FcsRecordType.AiPackage, "Timed contract");
        hired.Ints["signal func"] = 33;
        hired.References["Leader AI Goals"] = [Ref("105-t", 0, 100, 0)];
        return [shop, patrol, bed, raid, sit, parent, child, war, walk, follow, retreat, outing, refresh, hired];
    }

    internal static GameDatabase Database(int residentSquads = 3, params (string Id, int Slot)[] packages) =>
        SyntheticTown.Database(residentSquads, extra: Records(), changePatrol: p => p.References["AI packages"] =
            packages.Length == 0 ? [Ref("111-t", 0), Ref("112-t", 1)] : [.. packages.Select(x => Ref(x.Id, x.Slot))]);

    #endregion
    #region Weapons, packages and base game records

    static AiPackage Package(string id, int signal = 0, string? leadsTo = null) =>
        new() { Id = id, Name = id, Signal = signal, LeadsTo = leadsTo, Roles = [[], [], [], [], []] };

    static SimWorld Town(int threads, out PopulationData data) => Town(threads, out data, null, null);

    static SimWorld Town(int threads, out PopulationData data, PopulationData? given, AiSettings? settings, double startHours = 24 + 13,
            ITickSystem? extra = null,
        StandardParts more = StandardParts.None, IWalkability? ground = null)
    {
        data = given ?? SyntheticTown.Data(Database());
        var walk = ground ?? new OpenGroundWalkability(Ground);
        var systems = StandardSystems.Build(data, walk, new StandardSystemOptions
        {
            Parts = StandardParts.Population | StandardParts.Movement | StandardParts.Ai | more, SynchronousPaths = true, Ai = settings,
            Population = new PopulationSettings { RoamingShare = 0.7f },   // the roaming tests' towns make roaming squads
        }).Systems;
        var world = new SimWorld(new WorldSettings { Seed = 5, Threads = threads, StartHours = startHours, MinPartitionSize = 4 }, walk,
                extra is null ? systems : [.. systems, extra]);
        world.Commands.Enqueue(new FocusCommand(Centre) { Tick = 0 });
        return world;
    }

    /// <summary>
    /// The town's AI by day, then from 23:00 on; pinned in <see cref="GoldenHashTests"/>.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        using var world = Town(threads, out _);
        world.RunTicks(120);
        var hashes = new List<ulong> { world.StateHash() };
        world.GameHours = 24 + 23;
        world.RunTicks(240);
        hashes.Add(world.StateHash());
        return hashes;
    }

    #endregion

    // ------------------------------------------------------------------ homes, package classes, stances, platoons

    #region Homes, sleeping and shops

    /// <summary>
    /// The synthetic town with two buildings: a shop (a shopkeeper node, two beds) east of the centre and a house (three beds,
    /// <paramref name="bedGap"/> apart) west of it.
    /// </summary>
    internal static PopulationData WithHomes(GameDatabase db, out TownBuilding shop, out TownBuilding house, float bedGap = 10, bool chair = false)
    {
        Vector3 At(float dx, float dz) => new(Centre.X + dx, 300, Centre.Z + dz);
        shop = new TownBuilding("shop", "b-shop", "Shop", At(80, 0), 0, true, false,
            [new HomeSpot(HomeSpotKind.Shopkeeper, At(80, 12), 0), new HomeSpot(HomeSpotKind.Bed, At(90, 0), 0),
                    new HomeSpot(HomeSpotKind.Bed, At(90, -10), 0)]);
        List<HomeSpot> spots =
            [
                new HomeSpot(HomeSpotKind.Bed, At(-90, 0), 0), new HomeSpot(HomeSpotKind.Bed, At(-90, bedGap), 0),
                new HomeSpot(HomeSpotKind.Bed, At(-90, 2 * bedGap), 0),
            ];
        if (chair) spots.Add(new HomeSpot(HomeSpotKind.Chair, At(-70, -10), 0));   // a piece 43 Staying home sits on
        house = new TownBuilding("house", "b-house", "House", At(-80, 0), 0, false, false, spots);
        return PopulationData.Create(db, [new TownPlacement("inst", "30-t", Centre, null)], buildings: new Dictionary<string,
                List<TownBuilding>> { ["inst"] = [shop, house] });
    }

    static float Off(SimWorld world, CharacterId id, Vector3 spot)
    {
        var p = world.Characters.Previous[id.Slot].Position;
        return Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(spot.X, spot.Z));
    }

    /// <summary>
    /// A stand-in for another system: runs one action in the next tick's inputs.
    /// </summary>
    sealed class Outside : ITickSystem
    {
        public Action<SimWorld>? Next { get; set; }

        public void Inputs(SimWorld world, IReadOnlyList<SimCommand> commands)
        {
            var act = Next;
            Next = null;
            act?.Invoke(world);
        }
    }

    #endregion
    #region Work and workplaces
    #endregion
    #region Guards and posts

    /// <summary>
    /// The open ground of <see cref="Ground"/> with door leaves: door <c>i</c> of any building 10 north of its origin and 60 x <c>i</c> east,
    /// facing north, so each door's two town guard posts lie 58 north of the building, 60 apart from the next door's.
    /// </summary>
    sealed class DoorGround : IWalkability, IDoorGate
    {
        /// <summary>
        /// The ground walked on.
        /// </summary>
        readonly OpenGroundWalkability _ground = new(Ground);

        public float GroundHeight(float x, float z) => _ground.GroundHeight(x, z);

        public bool IsWalkable(float x, float z) => _ground.IsWalkable(x, z);

        public PathResult FindPath(Vector3 from, Vector3 to) => _ground.FindPath(from, to);

        public void SetDoorsBlocked(string buildingInstance, bool blocked) { }

        public void ResetDoors() { }

        public DoorSpot? DoorSpotOf(string buildingRecordId, int doorIndex) => new(new Vector3(60 * doorIndex, 0, 10), Vector3.UnitZ, 15);
    }

    #endregion
    #region Beds and workmasters

    /// <summary>
    /// A character's world for the planner: in bed or not, at the node or not; nothing drawn, carried or attacking; the rest held true.
    /// </summary>
    sealed class PlanStub(bool inBed, bool atNode, int category = 1) : IPlanWorld
    {
        public int Category => category;
        public bool Squadless => false;
        public float Desire(TaskDataRow row, in PlanTarget target) => 1;
        public PlanTarget Find(TaskDataRow row, in PlanTarget from) => new(1, new Vector3(10, 0, 10));
        public bool Holds(TaskCondition c, in PlanTarget target) => c.Holds == c.State switch
        {
            StateType.IsInBed => inBed,
            StateType.IsAtLocation or StateType.AtNode => atNode,
            StateType.HasWeaponEquipped or StateType.HasWeaponEquipped156 or StateType.HasWeaponEquipped157 or StateType.IsCarryingSomething
                or StateType.IAmBeingMeleeAttackedImmediate or StateType.IsCrouching or StateType.IsCrouchingOrLying or StateType.IAmProne => false,
            _ => true,
        };
    }

    #endregion
    #region Goal plans and schedules

    /// <summary>
    /// Three members of a squad at home in <see cref="WithHomes"/>'s house at noon, whose urgent goal is <paramref name="urgent"/> and whose other is
    /// patrolling the town, after two seconds. The house has a chair with <paramref name="chair"/>, and <paramref name="doors"/> doors.
    /// </summary>
    static SimWorld HomeSquad(TaskType urgent, out Squad squad, bool chair = false, int doors = 0)
    {
        var goal = Task("106-t", urgent, TaskPriority.Urgent);
        var pkg = Rec("200-t", FcsRecordType.AiPackage, "hive-test");
        pkg.References["Squad AI Goals"] = [Ref("106-t", 0, 0, 100), Ref("101-t", 0, 0, 100)];
        pkg.References["Leader AI Goals"] = [Ref("106-t", 0, 0, 100), Ref("101-t", 0, 0, 100)];
        var template = Rec("201-t", FcsRecordType.SquadTemplate, "hive-workers");
        template.References["AI packages"] = [Ref("200-t", 0)];
        var building = Rec("b-house", FcsRecordType.Building, "House");
        building.References["doors"] = [.. Enumerable.Range(0, doors).Select(i => Ref($"door{i}-t"))];

        var db = Database();
        var extra = new FcsFile();
        extra.Records.AddRange([goal, pkg, template, building]);
        db.Apply(extra, "home-squad.mod");

        var data = WithHomes(db, out _, out var house, chair: chair);
        var walk = new DoorGround();
        var world = new SimWorld(new WorldSettings { Seed = 5, StartHours = 12, MinPartitionSize = 1 }, walk,
            [new PlayerSystem(), new AiSystem(data), new MovementSystem(new PathService(walk, true))]);

        squad = new Squad
        {
            Id = 1, TemplateId = template.StringId, Faction = data.FactionIndex("10-t"), Town = 0, HomeBuilding = house, Position = house.Position,
        };
        for (int i = 0; i < 3; i++)
        {
            var id = world.Characters.Spawn(
                new CharacterHot { Position = house.Position + new Vector3(i * 4, 0, 0), Alive = true },
                new CharacterCold { Name = $"Drone{i}", Faction = squad.Faction, SquadId = squad.Id }, 0);
            squad.Members.Add(id);
        }
        squad.Leader = squad.Members[0];
        world.Squads.Add(squad);

        world.RunTicks(60);
        return world;
    }

    /// <summary>
    /// How many of <paramref name="squad"/>'s members have the goal <paramref name="type"/>.
    /// </summary>
    static int OnGoal(SimWorld world, Squad squad, TaskType type) =>
        squad.Members.Count(id => world.Characters.Cold(id.Slot)!.Ai?.Goal?.Task.Type == type);

    /// <summary>
    /// #2498: Staying home (43) only scores active for members that claimed a piece of staying furniture in the home; seatless squadmates fall
    /// through to patrolling/wandering instead of clumping idle at the building origin.
    /// </summary>
    [Fact]
    public void StayInHome_without_claimed_furniture_falls_through_to_patrol()
    {
        using var world = HomeSquad(TaskType.StayInHome, out var squad, chair: true);

        Assert.Equal(1, OnGoal(world, squad, TaskType.StayInHome));
        Assert.Equal(2, OnGoal(world, squad, TaskType.PatrolTown));
    }

    /// <summary>
    /// #4126: Static town guard (157) is only for members with a guard post of the town, two off each door: in a town without doors (a Hive
    /// Village) everyone patrols instead of going home, and with one door the third guard does.
    /// </summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    public void Town_guards_without_a_free_post_patrol(int doors, int guarding)
    {
        using var world = HomeSquad(TaskType.StandAtGuardNodeHometownOutside, out var squad, doors: doors);

        Assert.Equal(guarding, OnGoal(world, squad, TaskType.StandAtGuardNodeHometownOutside));
        Assert.Equal(guarding, squad.Members.Count(id => world.Characters.Cold(id.Slot)!.Ai?.TownPost is not null));
        Assert.Equal(3 - guarding, OnGoal(world, squad, TaskType.PatrolTown));
    }

    #endregion
    #region Saves and roaming platoons

    #endregion
}
