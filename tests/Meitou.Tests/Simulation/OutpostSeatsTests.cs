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
    public void Every_chair_of_an_open_house_is_a_seat_by_default()
    {
        var (world, data, number) = Outpost();
        using var ownedWorld = world;
        var house = Site(world, "house", "b-house", number, null);
        Site(world, "a", "b-chair", number, house.Id);
        Site(world, "b", "b-chair", number, house.Id);

        var (seats, _) = new OutpostSeats(data).Of(world, number, []);

        Assert.Equal(2, seats.Count);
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
    [InlineData(TaskType.SitAround, CharacterTask.GoTo)]
    [InlineData(TaskType.SitAround, CharacterTask.Rest)]
    [InlineData(TaskType.SitOnThrone, CharacterTask.GoTo)]
    [InlineData(TaskType.SitOnThrone, CharacterTask.Rest)]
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

    [Theory]
    [InlineData(TaskType.SitAround, "b-chair")]
    [InlineData(TaskType.SitOnThrone, "b-throne")]
    public void The_world_revalidates_a_live_sitting_goal_before_the_next_package_pass(TaskType type, string record)
    {
        var starter = new SeatStarter();
        var (world, data, number) = Outpost(starter);
        using var ownedWorld = world;
        var seat = Site(world, "seat", record, number, null, Vector3.Zero);
        var (squad, who) = Sitter(world, number, type);

        // The random desire of 275 need not win in the small synthetic world. Seed its own task after the claim,
        // then exercise the real schedule; the throne goal is selected and acted out by the chooser itself.
        if (type == TaskType.SitAround)
        {
            starter.Slot = who.Slot;
            starter.Goal = world.Characters.Cold(who.Slot)!.Ai!.Goal;
        }
        for (int i = 0; i < 120 && world.Characters.Previous[who.Slot].Task != (byte)CharacterTask.Rest; i++) world.RunTicks(1);
        Assert.Equal(CharacterTask.Rest, (CharacterTask)world.Characters.Previous[who.Slot].Task);
        Assert.Equal(seat.Id, squad.Ai!.SitClaims[who.Slot].Building.RuntimeKey);

        seat.Public = false;
        world.RunTicks(1);
        Assert.Empty(squad.Ai!.SitClaims);
        Assert.NotEqual(CharacterTask.Rest, (CharacterTask)world.Characters.Previous[who.Slot].Task);
    }

    [Fact]
    public void Multiple_mod_filters_can_reserve_the_same_seat_without_overriding_one_another()
    {
        var first = new ReserveSeat("held");
        var second = new ReserveSeat("held");
        var (world, data, number) = Outpost(first, second);
        using var ownedWorld = world;
        var house = Site(world, "house", "b-house", number, null);
        Site(world, "held", "b-chair", number, house.Id);
        var (squad, who) = Sitter(world, number, TaskType.SitAround);
        var board = squad.Ai!;
        var places = new TownPlaceIndex(data);
        places.Refresh(world, new AiSystem(data));
        var claims = new TownPlaceClaims(data);

        claims.ClaimSitting(world, board, squad, places);
        Assert.Empty(board.SitClaims);
        first.Seat = null;
        claims.ClaimSitting(world, board, squad, places);
        Assert.Empty(board.SitClaims);

        second.Seat = null;
        claims.ClaimSitting(world, board, squad, places);
        Assert.Equal("held", board.SitClaims[who.Slot].Building.RuntimeKey);
    }

    [Theory]
    [InlineData(TaskType.RelaxInTownPackage)]
    [InlineData(TaskType.StayInHome)]
    public void A_mod_can_reserve_a_town_chair_from_bar_and_home_claims(TaskType type)
    {
        var closed = new HomeSpot(HomeSpotKind.Chair, new Vector3(1, 0, 1), 0) { Record = "b-chair" };
        var open = new HomeSpot(HomeSpotKind.Chair, new Vector3(10, 0, 10), 0) { Record = "b-chair" };
        var house = new TownBuilding("house", "b-house", "House", Vector3.Zero, 0, false, true,
            [new HomeSpot(HomeSpotKind.General, Vector3.Zero, 0), closed, open]);
        var reservation = new ReserveSeat($"{house.Key}@seat0");
        var (world, data, number) = Outpost(reservation);
        using var ownedWorld = world;
        var (squad, who) = Sitter(world, number, type);
        var board = squad.Ai!;
        board.Home = board.OwnHome = house;
        board.BarTable = 0;
        var claims = new TownPlaceClaims(data);

        claims.ClaimSeats(world, board, squad);
        Assert.Equal(open, board.SeatClaims[who.Slot]);

        reservation.Seat = $"{house.Key}@seat1";
        claims.RevalidateSeats(world);
        Assert.Empty(board.SeatClaims);
        claims.ClaimSeats(world, board, squad);
        Assert.Equal(closed, board.SeatClaims[who.Slot]);
    }

    [Fact]
    public void Explicit_mod_seating_can_take_a_private_chair_and_reserves_it_while_walking()
    {
        var (world, data, number) = Outpost();
        using var ownedWorld = world;
        var seat = Site(world, "seat", "b-chair", number, null);
        seat.Public = false;
        var (squad, _) = Sitter(world, number, TaskType.SitAround);
        var guest = world.Characters.Spawn(new CharacterHot { Position = Vector3.Zero, Health = 100, WalkSpeed = 15 },
            new CharacterCold { Name = "guest", Faction = 0 }, 0);
        var production = world.SystemOf<ProductionSystem>()!;
        Assert.Equal(SeatAnswer.Seated, production.CanSit(world, guest.Slot, seat.Id));
        Assert.Equal(SeatAnswer.Seated, production.SitOn(world, guest.Slot, seat.Id,
            (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal));

        // Public again, but the explicit sitter is still walking to its chosen seat.
        seat.Public = true;
        world.IdleSeats.StampOperators(world);
        var places = new TownPlaceIndex(data);
        places.Refresh(world, new AiSystem(data));
        new TownPlaceClaims(data).ClaimSitting(world, squad.Ai!, squad, places);
        Assert.Empty(squad.Ai!.SitClaims);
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
    /// Starts one autonomous chair task in the synthetic world after the AI has claimed it.
    /// </summary>
    sealed class SeatStarter : ITickSystem
    {
        public int Slot { get; set; } = -1;
        public AiGoal? Goal { get; set; }

        public void SlowWorld(SimWorld world)
        {
            if (Goal is not { } goal || world.Characters.Cold(Slot) is not { Ai: { } mind }
                || mind.Squad.Ai is not { } board || !board.SitClaims.ContainsKey(Slot)) return;

            mind.Goal = goal;
            mind.Behaviour = AiBehaviour.Sit;
            TaskStart.StartOwn(world, Slot, new TaskRequest(CharacterTask.Rest, goal.Task.Type, TaskSource.Goal));
            Goal = null;
        }
    }

    /// <summary>
    /// A mod keeps its own seat reservation; it may not undo another mod's refusal.
    /// </summary>
    sealed class ReserveSeat(string seat) : IIdleSeatFilter
    {
        public string? Seat { get; set; } = seat;
        public bool Allows(SimWorld world, in IdleSeatAsk ask) => Seat is null || ask.Seat != Seat;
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
