using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A bed a code mod registered (<see cref="FurnitureUse"/>) lies each sleeper at a use node of its own (Meitou, docs/game/locks.md "Beds"); any
/// other bed keeps the original's rule.
/// </summary>
public class SharedBedTests
{
    static readonly Vector3 Left = new(-12, 0, 0), Right = new(12, 0, 0);
    static readonly Vector3 BedAt = new(500, 150, 500);

    sealed record BedWorld(SimWorld World, Fixture Bed, PopulationData Data, BedSystem Beds, CarrySystem Carry) : IDisposable
    {
        public Vector3 At(CharacterId id) => World.Characters.Next[id.Slot].Position;

        public void Dispose() => World.Dispose();
    }

    static BedWorld Rig(int operators, int nodes = 2, bool registered = true, FurnitureUse? customUse = null)
    {
        var node = SyntheticTown.Rec("70-b", FcsRecordType.Building, "Use node");
        node.Bools["is node"] = true;
        node.Ints["node type"] = 4;
        var function = SyntheticTown.Rec("71-b", FcsRecordType.BuildingFunctionality, "Bed");
        function.Ints["function"] = TownBuildings.BedFunction;
        var bed = SyntheticTown.Rec("72-b", FcsRecordType.Building, "Double Bed");
        bed.Ints["max operators"] = operators;
        bed.References["functionality"] = [SyntheticTown.Ref("71-b")];
        bed.Instances.Add(new FcsInstance { Id = "a", Target = "70-b", Position = Left });
        bed.Instances.Add(new FcsInstance { Id = "b", Target = "70-b", Position = Right });

        for (int i = 2; i < nodes; i++)
            bed.Instances.Add(new FcsInstance { Id = $"a{i}", Target = "70-b", Position = new Vector3(100 + i, 0, 0) });

        var data = ArrestTests.Town([node, function, bed]);

        var production = new ProductionSystem(data)
        {
            Furniture = registered
                ? new Dictionary<string, FurnitureUse> { ["72-b"] = customUse ?? new("72-b", []) }
                : null,
        };
        var walk = new OpenGroundWalkability((_, _) => 150);
        var carry = new CarrySystem(BaseGame, BodyOptions.Default, 1);
        var beds = new BedSystem(data) { Carry = carry };
        var world = new SimWorld(new WorldSettings { Seed = 3, PublishSnapshots = false }, walk,
            [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), production, carry, beds]);
        world.Player.Faction = data.PlayerFaction;
        var site = new BuildSite
        {
            Id = world.Buildings.NewId(WorldLayout.ZoneOf(BedAt.X, BedAt.Z)), Record = "72-b", Position = BedAt, Owner = data.PlayerFaction,
            Materials = [], Complete = true,
        };
        world.Buildings.Add(site);
        world.Fixtures.RegisterPlayerBuilding(world, data, site);
        return new BedWorld(world, world.Fixtures.OfBuilding(site.Id).Single(), data, beds, carry);
    }

    static CharacterId Spawn(SimWorld world, Vector3 at, int faction = 0, bool isPlayer = false)
    {
        var cold = new CharacterCold
        {
            Name = "S", Race = Human, Stats = new CharacterStats(), Medical = MedicalState.Create(Human, 50), Inventory = new(),
            Faction = faction, IsPlayer = isPlayer,
        };
        return world.Characters.Spawn(new CharacterHot { Position = at, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle }, cold, 0);
    }

    [Fact]
    public void Two_sleepers_take_separate_nodes()
    {
        using var rig = Rig(operators: 2);
        var first = Spawn(rig.World, BedAt + new Vector3(-40, 0, 0));
        var second = Spawn(rig.World, BedAt + new Vector3(-30, 0, 0));

        Assert.True(rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed));

        Assert.Equal(BedAt + Left, rig.At(first));
        Assert.Equal(BedAt + Right, rig.At(second));
    }

    [Fact]
    public void An_unregistered_bed_for_two_keeps_the_nearest_node()
    {
        using var rig = Rig(operators: 2, registered: false);
        var first = Spawn(rig.World, BedAt + new Vector3(-40, 0, 0));
        var second = Spawn(rig.World, BedAt + new Vector3(-30, 0, 0));

        Assert.True(rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed));

        Assert.Equal(BedAt + Left, rig.At(first));
        Assert.Equal(BedAt + Left, rig.At(second));
        Assert.Null(rig.World.Characters.Cold(second.Slot)!.OperateClipStart);
    }

    [Fact]
    public void Held_sleepers_stay_apart()
    {
        using var rig = Rig(operators: 2);
        var first = Spawn(rig.World, BedAt + new Vector3(-40, 0, 0));
        var second = Spawn(rig.World, BedAt + new Vector3(-30, 0, 0));
        rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed);
        rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed);

        rig.World.Fixtures.HoldCaged(rig.World);
        rig.World.Fixtures.HoldCaged(rig.World);

        Assert.Equal(BedAt + Left, rig.At(first));
        Assert.Equal(BedAt + Right, rig.At(second));
    }

    [Fact]
    public void A_lone_sleeper_takes_the_nearest_node()
    {
        using var rig = Rig(operators: 2);
        var first = Spawn(rig.World, BedAt + new Vector3(-40, 0, 0));
        var second = Spawn(rig.World, BedAt + new Vector3(-30, 0, 0));
        rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed);
        rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed);

        Assert.True(rig.World.Fixtures.LeaveBed(rig.World, first));
        var third = Spawn(rig.World, BedAt + new Vector3(30, 0, 0));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, third, rig.Bed));

        Assert.Equal(BedAt + Right, rig.At(second));
        Assert.Equal(BedAt + Left, rig.At(third));
    }

    [Fact]
    public void A_one_person_bed_keeps_the_nearest_node()
    {
        using var rig = Rig(operators: 1);
        var sleeper = Spawn(rig.World, BedAt + new Vector3(30, 0, 0));

        Assert.True(rig.World.Fixtures.EnterBed(rig.World, sleeper, rig.Bed));

        Assert.Equal(BedAt + Right, rig.At(sleeper));
    }

    [Theory]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(1025)]
    public void A_high_node_does_not_hide_a_low_node(int nodes)
    {
        using var rig = Rig(2, nodes);
        var first = Spawn(rig.World, BedAt + Right);
        var second = Spawn(rig.World, BedAt + Right);

        Assert.True(rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed));
        rig.World.Fixtures.HoldCaged(rig.World);

        Assert.Equal(BedAt + Right, rig.At(first));
        Assert.Equal(BedAt + Left, rig.At(second));
    }

    /// <summary>
    /// A free bad node beats refusal, and once every node on a registered bed is occupied an extra sleeper is refused cleanly rather than stacked
    /// onto an occupied mattress spot.
    /// </summary>
    [Fact]
    public void Free_bad_nodes_come_before_refusal_and_full_nodes_never_overlap()
    {
        using var rig = Rig(3);
        FixtureRegistry.MarkBadNode(rig.World, rig.Bed, BedAt + Right);
        var first = Spawn(rig.World, BedAt + Left);
        var second = Spawn(rig.World, BedAt + Left);
        var third = Spawn(rig.World, BedAt + Right);

        Assert.True(rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed));
        Assert.False(rig.World.Fixtures.EnterBed(rig.World, third, rig.Bed));
        rig.World.Fixtures.HoldCaged(rig.World);

        Assert.Equal(BedAt + Left, rig.At(first));
        Assert.Equal(BedAt + Right, rig.At(second));
        Assert.Equal(HeldState.None, rig.World.Characters.Cold(third.Slot)!.InSomething);
    }

    /// <summary>
    /// Private bed nodes turn outsiders away in <see cref="FixtureRegistry.FindBed"/>, <see cref="FixtureRegistry.EnterBed"/>, and carrier
    /// <see cref="PutInBedOrder"/> (without dropping the carried body on the floor).
    /// </summary>
    [Fact]
    public void Private_bed_nodes_turn_outsiders_away_in_FindBed_EnterBed_and_LayIn()
    {
        FurnitureNode own = new() { Private = true };
        using var rig = Rig(operators: 2, customUse: new FurnitureUse("72-b", [own, own]));
        int ownerFaction = rig.Data.PlayerFaction;
        int outsiderFaction = ownerFaction + 1;

        var owner = Spawn(rig.World, BedAt + new Vector3(-20, 0, 0), faction: ownerFaction, isPlayer: true);
        var outsider = Spawn(rig.World, BedAt + new Vector3(20, 0, 0), faction: outsiderFaction, isPlayer: false);

        Assert.Null(rig.World.Fixtures.FindBed(rig.World, outsider.Slot, rig.Data.Relations));
        Assert.False(rig.World.Fixtures.EnterBed(rig.World, outsider, rig.Bed));
        Assert.Equal(HeldState.None, rig.World.Characters.Cold(outsider.Slot)!.InSomething);

        // Carrier carrying the outsider: FindForCarrier checks the carried body's eligibility (not the carrier's), and named PutInBed refuses before letting go.
        rig.World.Characters.Cold(outsider.Slot)!.Medical!.KnockOut(60);
        rig.World.Characters.Cold(owner.Slot)!.Carrying = outsider;
        rig.World.Characters.Cold(outsider.Slot)!.CarriedBy = owner;
        Assert.Null(rig.Beds.FindForCarrier(rig.World, owner.Slot));
        rig.World.Commands.Enqueue(new PutInBedOrder([owner], rig.Bed.Id) { Tick = rig.World.Tick });
        rig.World.RunTicks(60);

        Assert.Equal(outsider, rig.World.Characters.Cold(owner.Slot)!.Carrying);
        Assert.Equal(HeldState.None, rig.World.Characters.Cold(outsider.Slot)!.InSomething);

        // Owner still enters cleanly after letting go.
        rig.Carry.LetGo(rig.World, owner.Slot);
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, owner, rig.Bed));
    }

    sealed class DynamicBedPolicy(Func<CharacterId, bool> allow) : IFurniturePolicy
    {
        public bool AllowsNode(SimWorld world, in FurnitureNodeAsk ask) => ask.Allowed && allow(ask.Character);
    }

    /// <summary>
    /// If a dynamic <see cref="IFurniturePolicy"/> starts refusing a sleeper who is already lying in a registered bed, their node remains pinned
    /// while they stay in the bed so a second sleeper never lies on top of them.
    /// </summary>
    [Fact]
    public void Dynamic_policy_refusal_does_not_allow_second_sleeper_to_overlap_existing_sleeper()
    {
        bool allowFirst = true;
        CharacterId first = CharacterId.None;
        var policy = new DynamicBedPolicy(id => id != first || allowFirst);

        var node = SyntheticTown.Rec("70-b", FcsRecordType.Building, "Use node");
        node.Bools["is node"] = true;
        node.Ints["node type"] = 4;
        var function = SyntheticTown.Rec("71-b", FcsRecordType.BuildingFunctionality, "Bed");
        function.Ints["function"] = TownBuildings.BedFunction;
        var bedRec = SyntheticTown.Rec("72-b", FcsRecordType.Building, "Double Bed");
        bedRec.Ints["max operators"] = 2;
        bedRec.References["functionality"] = [SyntheticTown.Ref("71-b")];
        bedRec.Instances.Add(new FcsInstance { Id = "a", Target = "70-b", Position = Left });
        bedRec.Instances.Add(new FcsInstance { Id = "b", Target = "70-b", Position = Right });

        var data = ArrestTests.Town([node, function, bedRec]);
        var production = new ProductionSystem(data)
        {
            Furniture = new Dictionary<string, FurnitureUse> { ["72-b"] = new("72-b", []) },
        };
        var walk = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { Seed = 3, PublishSnapshots = false }, walk, [new PlayerSystem(), production, policy]);
        var site = new BuildSite
        {
            Id = world.Buildings.NewId(WorldLayout.ZoneOf(BedAt.X, BedAt.Z)), Record = "72-b", Position = BedAt, Owner = data.PlayerFaction,
            Materials = [], Complete = true,
        };
        world.Buildings.Add(site);
        world.Fixtures.RegisterPlayerBuilding(world, data, site);
        var bed = world.Fixtures.OfBuilding(site.Id).Single();

        first = Spawn(world, BedAt + Left, faction: data.PlayerFaction);
        var second = Spawn(world, BedAt + Left, faction: data.PlayerFaction);
        Assert.True(world.Fixtures.EnterBed(world, first, bed));
        Assert.Equal(BedAt + Left, world.Characters.Next[first.Slot].Position);

        // Policy now refuses first; HoldSleepers keeps first pinned on Left so second takes Right instead of overlapping Left.
        allowFirst = false;
        world.Fixtures.HoldCaged(world);
        Assert.True(world.Fixtures.EnterBed(world, second, bed));
        Assert.Equal(BedAt + Left, world.Characters.Next[first.Slot].Position);
        Assert.Equal(BedAt + Right, world.Characters.Next[second.Slot].Position);
    }

    /// <summary>
    /// Two-pass <see cref="FixtureRegistry.Bind"/> admits all loaded sleepers before positioning them so a sleeper in slot 1 already lying on node 0
    /// keeps node 0 even when slot 0 was loaded off-node closer to node 0.
    /// </summary>
    [Fact]
    public void Bind_two_pass_preserves_loaded_sleepers_without_stealing_nodes()
    {
        using var rig = Rig(operators: 2);
        var slot0 = Spawn(rig.World, BedAt + new Vector3(-20, 0, 0));   // closer to Left, not on a node
        var slot1 = Spawn(rig.World, BedAt + Left);                    // already lying on Left

        rig.World.Characters.Cold(slot0.Slot)!.InSomething = HeldState.Bed;
        rig.World.Characters.Cold(slot0.Slot)!.InWhat = rig.Bed.Id;
        rig.World.Characters.Cold(slot1.Slot)!.InSomething = HeldState.Bed;
        rig.World.Characters.Cold(slot1.Slot)!.InWhat = rig.Bed.Id;

        rig.World.Fixtures.Bind(rig.World);

        Assert.Equal(BedAt + Left, rig.At(slot1));
        Assert.Equal(BedAt + Right, rig.At(slot0));
    }

    [Fact]
    public void Holding_a_shared_bed_does_not_allocate()
    {
        using var rig = Rig(2);
        var world = rig.World;
        FixtureRegistry.MarkBadNode(world, rig.Bed, BedAt + Right);
        Assert.True(world.Fixtures.EnterBed(world, Spawn(world, BedAt + Left), rig.Bed));
        Assert.True(world.Fixtures.EnterBed(world, Spawn(world, BedAt + Left), rig.Bed));
        world.Fixtures.HoldCaged(world);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) world.Fixtures.HoldCaged(world);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    /// <summary>
    /// NPC bed search (<c>FUN_1408cfe00</c> -> <c>FUN_1409fc450</c> / <c>FUN_1409fb880</c>) searches the 3x3 zones around the character restricted
    /// to its current status town when set, never pulling a hired mercenary guarding a player outpost back to the town it was hired in (#3251).
    /// </summary>
    [Fact]
    public void Npc_bed_search_uses_status_town_and_nearby_zones_not_hiring_town()
    {
        var city = SyntheticTown.Rec("50-a", FcsRecordType.Faction, "city");
        var nameless = SyntheticTown.Rec("204-gamedata.base", FcsRecordType.Faction, "Nameless");
        var mercFaction = SyntheticTown.Rec("60-m", FcsRecordType.Faction, "Mercenary Guild");
        var bedFn = SyntheticTown.Rec("62-m", FcsRecordType.BuildingFunctionality, "Bed");
        bedFn.Ints["function"] = TownBuildings.BedFunction;
        var bedRec = SyntheticTown.Rec("63-m", FcsRecordType.Building, "Bed");
        bedRec.Ints["max operators"] = 1;
        bedRec.References["functionality"] = [SyntheticTown.Ref("62-m")];
        var townRec = SyntheticTown.Rec("64-m", FcsRecordType.Town, "Hiring Town");
        townRec.Ints["type"] = 2;
        townRec.Floats["size radius"] = 500;
        townRec.References["faction"] = [SyntheticTown.Ref("50-a")];

        var file = new FcsFile();
        file.Records.AddRange([city, nameless, mercFaction, bedFn, bedRec, townRec]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");

        var hiringCentre = new Vector3(2000, 150, 2000);
        var hiringBarBed = new TownBuilding("bar-bed", "63-m", "Bed", hiringCentre + new Vector3(30, 0, 0), 0, false, true, []);
        var buildings = new Dictionary<string, List<TownBuilding>> { ["hiring"] = [hiringBarBed] };
        var data = PopulationData.Create(db, [new TownPlacement("hiring", "64-m", hiringCentre, null)], buildings: buildings);
        int mercIdx = data.FactionIndex("60-m");
        int playerIdx = data.PlayerFaction;

        var walk = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false }, walk,
            [new PlayerSystem(), new Meitou.Simulation.Ai.AiSystem(data)]);
        world.Player.Faction = playerIdx;
        world.Fixtures.RegisterSite(world, data, 0);
        var hiringBed = world.Fixtures.OfBuilding(hiringBarBed.Key).Single();

        // Far player outpost (>8 zones away from hiring town) with a player-owned bed.
        var farOutpostPos = new Vector3(44000, 150, 2000);
        var farTown = world.Buildings.AddTown(farOutpostPos, playerIdx);
        var farSite = new BuildSite
        {
            Id = world.Buildings.NewId(WorldLayout.ZoneOf(farOutpostPos.X, farOutpostPos.Z)), Record = "63-m", Position = farOutpostPos,
            Owner = playerIdx, Town = farTown.Number, Materials = [], Complete = true,
        };
        world.Buildings.Add(farSite);
        world.Fixtures.RegisterPlayerBuilding(world, data, farSite);
        var farBed = world.Fixtures.OfBuilding(farSite.Id).Single();

        // Mercenary squad spawned in site 0 (hiring town) with no home building, currently defending the far player outpost.
        var squad = new Meitou.Simulation.Factions.Squad { Id = 42, TemplateId = "merc", Faction = mercIdx, Town = 0 };
        world.Squads.Add(squad);
        var merc = Spawn(world, farOutpostPos + new Vector3(20, 0, 0), faction: mercIdx, isPlayer: false);
        var mercCold = world.Characters.Cold(merc.Slot)!;
        mercCold.SquadId = squad.Id;
        squad.Members.Add(merc);

        // 1. Neutral to player at far outpost: must NOT walk back to hiring town (site 0) and must NOT take neutral player bed.
        Assert.Null(world.Fixtures.FindBed(world, merc.Slot, data.Relations));

        // 2. Allied to player at far outpost: sleeps in the player outpost's bed, NOT the hiring town's bed.
        data.Relations.Set(playerIdx, mercIdx, 100);
        data.Relations.Set(mercIdx, playerIdx, 100);
        Assert.Equal(farBed.Id, world.Fixtures.FindBed(world, merc.Slot, data.Relations)?.Id);

        // 3. Standing outside any town far away from hiring town (>8 zones away) with neutral player: finds no bed.
        data.Relations.Set(playerIdx, mercIdx, 0);
        data.Relations.Set(mercIdx, playerIdx, 0);
        world.Characters.Next[merc.Slot].Position = new Vector3(44000, 150, 12000);
        Assert.Null(world.Fixtures.FindBed(world, merc.Slot, data.Relations));

        // 4. Even when the player outpost is within 1 zone of the hiring town, standing inside the outpost restricts the search to the outpost.
        var nearOutpostPos = new Vector3(4500, 150, 2000);
        var nearTown = world.Buildings.AddTown(nearOutpostPos, playerIdx);
        var nearSite = new BuildSite
        {
            Id = world.Buildings.NewId(WorldLayout.ZoneOf(nearOutpostPos.X, nearOutpostPos.Z)), Record = "63-m", Position = nearOutpostPos,
            Owner = playerIdx, Town = nearTown.Number, Materials = [], Complete = true,
        };
        world.Buildings.Add(nearSite);
        world.Fixtures.RegisterPlayerBuilding(world, data, nearSite);
        world.Characters.Next[merc.Slot].Position = nearOutpostPos + new Vector3(10, 0, 0);
        Assert.Null(world.Fixtures.FindBed(world, merc.Slot, data.Relations));

        // 5. Normal homeless resident standing inside site 0 still finds site 0's bed.
        world.Characters.Next[merc.Slot].Position = hiringCentre + new Vector3(10, 0, 0);
        Assert.Equal(hiringBed.Id, world.Fixtures.FindBed(world, merc.Slot, data.Relations)?.Id);

        // 6. Wild camp / nest bedroll registered with wild >= 0 is usable by an NPC standing in that nest (#3251 review).
        var nestPos = new Vector3(44000, 150, 22000);
        var campPiece = new NestPiece("camp-bed", "63-m", nestPos + new Vector3(15, 0, 0), Quaternion.Identity);
        world.Fixtures.RegisterNestBuilding(world, data, campPiece, mercIdx, wild: 7);
        var nestBed = world.Fixtures.OfBuilding(campPiece.Id).Single();
        world.Characters.Next[merc.Slot].Position = nestPos;
        mercCold.StatusTown = CampaignTown.OfNest(7);
        Assert.Equal(nestBed.Id, world.Fixtures.FindBed(world, merc.Slot, data.Relations)?.Id);

        // 7. HomeBedClaims skips AssignHome's bar fallback on a contract squad with no real HomeBuilding (even within 1 zone) and skips any
        //    HomeBuilding outside the 3x3 zones around the character (#3251).
        mercCold.StatusTown = CampaignTown.None;
        var contractPkg = new Meitou.Data.Gameplay.Ai.AiPackage
        {
            Id = "guard-pkg", Name = "Guard", Signal = 15, Roles = [[], [], [], []],
        };
        var board = new Meitou.Simulation.Ai.Blackboard([]) { OwnHome = hiringBarBed, Home = hiringBarBed };
        board.StartContract(contractPkg, 0, 48);
        var mind = new Meitou.Simulation.Ai.AiMind { Squad = squad };
        world.Characters.Next[merc.Slot].Position = nearOutpostPos + new Vector3(10, 0, 0);
        Assert.False(Meitou.Simulation.Ai.HomeBedClaims.HasBeds(world, board, mind, merc.Slot));
        Assert.Null(Meitou.Simulation.Ai.HomeBedClaims.Of(world, board, mind, merc.Slot));

        // Even with a real HomeBuilding, being >1 zone away excludes home beds from both HomeBedClaims and FindBedNpc step 1.
        squad.HomeBuilding = hiringBarBed;
        world.Characters.Next[merc.Slot].Position = farOutpostPos + new Vector3(20, 0, 0);
        Assert.False(Meitou.Simulation.Ai.HomeBedClaims.HasBeds(world, board, mind, merc.Slot));
        Assert.Null(Meitou.Simulation.Ai.HomeBedClaims.Of(world, board, mind, merc.Slot));
        Assert.Null(world.Fixtures.FindBed(world, merc.Slot, data.Relations));
    }
}
