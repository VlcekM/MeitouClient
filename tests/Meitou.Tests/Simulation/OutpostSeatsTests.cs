using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Production;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Population;
using static Meitou.Tests.Gameplay.EconomyTests;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The seats an outpost offers its squads' sitting around (docs/simulation.md "Sitting"): chairs in a public building or standing on their own,
/// each public itself too.
/// </summary>
public sealed class OutpostSeatsTests
{
    [Fact]
    public void A_chair_closed_to_the_public_is_no_seat_even_in_an_open_house()
    {
        var (world, data, number) = Outpost();
        using var ownedWorld = world;
        var house = Site(world, "house", "b-house", number, null);
        var open = Site(world, "open", "b-chair", number, house.Id);
        var closed = Site(world, "closed", "b-chair", number, house.Id);
        var alone = Site(world, "alone", "b-chair", number, null);
        closed.Public = false;
        alone.Public = false;

        var seen = new HashSet<string>();
        var (seats, _) = new OutpostSeats(data).Of(world, number, seen);

        Assert.Equal([open.Id], seats.Select(s => s.Building.RuntimeKey));
        Assert.DoesNotContain(closed.Id, seen);
    }

    [Fact]
    public void A_public_piece_in_a_private_or_destroyed_house_is_not_offered()
    {
        var (world, data, number) = Outpost();
        using var ownedWorld = world;
        var house = Site(world, "house", "b-house", number, null);
        Site(world, "chair", "b-chair", number, house.Id);
        var seats = new OutpostSeats(data);

        house.Public = false;
        Assert.Empty(seats.Of(world, number, []).Seats);
        house.Public = true;
        Assert.Single(seats.Of(world, number, []).Seats);
        house.Destroyed = true;
        Assert.Empty(seats.Of(world, number, []).Seats);
    }

    [Theory]
    [InlineData(TaskType.SitAround, CharacterTask.Rest)]
    public void Closing_a_claimed_seat_cancels_the_walk_or_sit_and_the_next_claim_uses_public_furniture(TaskType type, CharacterTask task)
    {
        var (world, data, number) = Outpost();
        using var ownedWorld = world;
        var house = Site(world, "house", "b-house", number, null);
        string record = type == TaskType.SitOnThrone ? "b-throne" : "b-chair";
        var seat = Site(world, "seat", record, number, house.Id);
        var other = Site(world, "other", record, number, house.Id);
        other.Public = false;

        var (squad, who) = Sitter(world, number, type);
        var board = squad.Ai!;
        var ai = new AiSystem(data);
        var places = new TownPlaceIndex(data);
        var claims = new TownPlaceClaims(data);
        places.Refresh(world, ai);
        claims.ClaimSitting(world, board, squad, places);
        Assert.Equal(seat.Id, board.SitClaims[who.Slot].Building.RuntimeKey);

        TaskStart.StartOwn(world, who.Slot, new TaskRequest(task, type, TaskSource.Goal)
        {
            Goal = task == CharacterTask.GoTo ? new Vector2(seat.Position.X, seat.Position.Z) : null,
        });
        seat.Public = false;
        other.Public = true;

        // No package refresh: the existing claim must be invalidated before movement.
        claims.RevalidateSeats(world);
        Assert.Empty(board.SitClaims);
        Assert.Equal(CharacterTask.Idle, (CharacterTask)world.Characters.Next[who.Slot].Task);

        places.Refresh(world, ai);
        claims.ClaimSitting(world, board, squad, places);
        Assert.Equal(other.Id, board.SitClaims[who.Slot].Building.RuntimeKey);

        // Reopening the original piece lets the next claim use it again.
        other.Public = false;
        seat.Public = true;
        claims.RevalidateSeats(world);
        places.Refresh(world, ai);
        claims.ClaimSitting(world, board, squad, places);
        Assert.Equal(seat.Id, board.SitClaims[who.Slot].Building.RuntimeKey);
    }

    [Fact]
    public void Sit_when_idle_passes_over_a_closed_seat_and_its_sitter_gets_up()
    {
        var (world, _, number) = Outpost();
        using var ownedWorld = world;
        world.Player.Faction = 0;
        var near = Site(world, "near", "b-chair", number, null, new Vector3(20, 0, 0));
        var far = Site(world, "far", "b-chair", number, null, new Vector3(80, 0, 0));
        var production = world.SystemOf<ProductionSystem>()!;
        production.Ensure(world, near);
        production.Ensure(world, far);
        var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = 0 };
        world.Squads.Add(squad);
        var who = world.Characters.Spawn(new CharacterHot { Position = Vector3.Zero, Health = 100, WalkSpeed = 15, MaxSpeed = 40 },
            new CharacterCold { Name = "idler", Faction = 0, IsPlayer = true, SquadId = squad.Id }, 0);
        squad.Members.Add(who);
        squad.Leader = who;

        // Open: the nearest chair.
        world.RunTicks(10);
        Assert.Equal(near.Id, world.Characters.Cold(who.Slot)!.OperateSite);

        // Closed to the public itself: the sitter leaves it for the open one.
        near.Public = false;
        world.RunTicks(300);
        Assert.Equal(far.Id, world.Characters.Cold(who.Slot)!.OperateSite);

        // Every chair closed: no seat at all (a seated character is asked again on the chooser's slower cadence).
        far.Public = false;
        world.RunTicks(300);
        Assert.Equal(CharacterTask.Idle, (CharacterTask)world.Characters.Next[who.Slot].Task);
    }

    [Fact]
    public void Private_furniture_keeps_its_flag_through_the_building_save()
    {
        var (world, data, number) = Outpost();
        using var ownedWorld = world;
        var site = Site(world, "chair", "b-chair", number, "house");
        site.Public = false;
        site.PublicUse = true;
        var state = Rec("state", FcsRecordType.Building);
        BuildingSave.WriteSiteKeys(state, site, "player", Hand.Null, Hand.Null);
        var restored = BuildingSave.SiteFrom(site.Id, data.Db.Find(site.Record)!, site.Position, site.Rotation, state, 0,
            new BuildingSave.SiteLinks(site.Parent, null, number, null, false));

        Assert.False(restored.Public);
        Assert.True(restored.PublicUse);
        Assert.Equal(site.Parent, restored.Parent);
    }

    /// <summary>
    /// A living NPC with the specified actual sitting goal and its outpost as home.
    /// </summary>
    static (Squad Squad, CharacterId Who) Sitter(SimWorld world, int number, TaskType type)
    {
        var goal = new AiGoal(new AiTask("t", "sit", type, TaskPriority.Fluff, TaskTargetType.Specific, TaskEndEvent.Nothing), 0, 100, 1);
        var board = new Blackboard([new(0, new AiPackage { Id = "p", Name = "sit", Roles = [[goal], [goal], [goal], [], []] })])
        {
            Outpost = number,
        };
        board.Update();
        var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = 0, Ai = board };
        world.Squads.Add(squad);
        var cold = new CharacterCold { Name = "sitter", Faction = 0, SquadId = squad.Id };
        cold.Ai = new AiMind { Squad = squad, Goal = goal, Behaviour = AiBehaviour.Sit };
        var who = world.Characters.Spawn(new CharacterHot { Position = Vector3.Zero, Health = 100, WalkSpeed = 15, MaxSpeed = 40 }, cold, 0);
        squad.Members.Add(who);
        squad.Leader = who;
        return (squad, who);
    }

    /// <summary>
    /// A world with one outpost of faction 0, and data with a chair (functionality 17) and a house.
    /// </summary>
    static (SimWorld World, PopulationData Data, int Number) Outpost(params ITickSystem[] extra)
    {
        var db = Db(
            Rec("f-chair", FcsRecordType.BuildingFunctionality, r => r.Ints["function"] = TownBuildings.ChairFunction),
            Rec("b-chair", FcsRecordType.Building, r => r.References["functionality"] = [new("f-chair", 0, 0, 0)]),
            Rec("f-throne", FcsRecordType.BuildingFunctionality, r => r.Ints["function"] = TownBuildings.ThroneFunction),
            Rec("b-throne", FcsRecordType.Building, r => r.References["functionality"] = [new("f-throne", 0, 0, 0)]),
            Rec("b-house", FcsRecordType.Building));
        var data = PopulationData.Create(db, []);
        var world = new SimWorld(new WorldSettings { Seed = 1 }, new OpenGroundWalkability((_, _) => 0),
            [new AiSystem(data), new ProductionSystem(data), .. extra]);
        var town = world.Buildings.AddTown(Vector3.Zero, 0);
        return (world, data, town.Number);
    }

    /// <summary>
    /// A complete piece of faction 0 in the outpost, inside <paramref name="parent"/> when given.
    /// </summary>
    static BuildSite Site(SimWorld world, string id, string record, int town, string? parent, Vector3? position = null)
    {
        var site = new BuildSite
        {
            Id = id, Record = record, Materials = [], Position = position ?? new Vector3(10, 0, 10), Complete = true, Owner = 0, Town = town,
            Parent = parent,
        };
        world.Buildings.Add(site);
        return site;
    }
}
