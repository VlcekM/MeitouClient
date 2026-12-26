using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The NPC bed search (<c>FUN_1408cfe00</c> -> <c>FUN_1409fc450</c> / <c>FUN_1409fb880</c>, docs/game/locks.md "Beds"): the 3x3 zones around the
/// character, restricted to its current status town when it has one, never the town a hired mercenary was hired in (#3251).
/// </summary>
public class NpcBedSearchTests
{
    /// <summary>
    /// An outpost of the player's more than 8 zones from the hiring town, and one within a zone of it.
    /// </summary>
    static readonly Vector3 FarOutpost = new(44000, 150, 2000), NearOutpost = new(4500, 150, 2000);

    /// <summary>
    /// A mercenary at an outpost of a neutral player takes none of its beds, and does not walk back to the town it was hired in.
    /// </summary>
    [Fact]
    public void A_mercenary_at_a_neutral_outpost_finds_no_bed()
    {
        using var rig = new Rig();
        rig.AddOutpost(FarOutpost);
        rig.StandAt(FarOutpost);

        Assert.Null(rig.FindBed());
    }

    /// <summary>
    /// Allied with the outpost's owner, it sleeps in the outpost's bed.
    /// </summary>
    [Fact]
    public void A_mercenary_at_an_allied_outpost_takes_its_bed()
    {
        using var rig = new Rig();
        var bed = rig.AddOutpost(FarOutpost);
        rig.Data.Relations.Set(rig.Data.PlayerFaction, rig.Mercenaries, 100);
        rig.Data.Relations.Set(rig.Mercenaries, rig.Data.PlayerFaction, 100);
        rig.StandAt(FarOutpost);

        Assert.Equal(bed.Id, rig.FindBed()?.Id);
    }

    /// <summary>
    /// Outside any town and far from the hiring town it finds no bed.
    /// </summary>
    [Fact]
    public void A_mercenary_in_the_wild_finds_no_bed()
    {
        using var rig = new Rig();
        rig.StandAt(new Vector3(44000, 150, 12000));

        Assert.Null(rig.FindBed());
    }

    /// <summary>
    /// An outpost within a zone of the hiring town keeps the search of one who stands in it to itself; in the hiring town its bed is found.
    /// </summary>
    [Fact]
    public void The_town_one_stands_in_bounds_the_search()
    {
        using var rig = new Rig();
        rig.AddOutpost(NearOutpost);

        rig.StandAt(NearOutpost);
        Assert.Null(rig.FindBed());

        rig.StandAt(Rig.HiringTown);
        Assert.Equal(rig.BarBed.Id, rig.FindBed()?.Id);
    }

    /// <summary>
    /// The bedroll of a wild camp is found by one who belongs to the camp.
    /// </summary>
    [Fact]
    public void A_camp_bedroll_is_found_by_one_of_the_camp()
    {
        const int camp = 7;
        var at = new Vector3(44000, 150, 22000);
        using var rig = new Rig();
        var piece = new NestPiece("camp-bed", "63-m", at + new Vector3(15, 0, 0), Quaternion.Identity);
        rig.World.Fixtures.RegisterNestBuilding(rig.World, rig.Data, piece, rig.Mercenaries, wild: camp);
        rig.StandAt(at);
        rig.Cold.StatusTown = CampaignTown.OfNest(camp);

        Assert.Equal(rig.World.Fixtures.OfBuilding(piece.Id).Single().Id, rig.FindBed()?.Id);
    }

    /// <summary>
    /// The bar a homeless squad sleeps in is no home of its while it works off a contract.
    /// </summary>
    [Fact]
    public void A_squad_under_contract_has_no_home_beds_in_the_bar()
    {
        using var rig = new Rig();
        var board = new Blackboard([]) { OwnHome = rig.Bar, Home = rig.Bar };
        var mind = new AiMind { Squad = rig.Squad };
        rig.StandAt(NearOutpost);
        Assert.True(HomeBedClaims.HasBeds(rig.World, board, mind, rig.Mercenary.Slot));

        board.StartContract(new AiPackage { Id = "guard-pkg", Name = "Guard", Signal = 15, Roles = [[], [], [], []] }, 0, 48);

        Assert.False(HomeBedClaims.HasBeds(rig.World, board, mind, rig.Mercenary.Slot));
        Assert.Null(HomeBedClaims.Of(rig.World, board, mind, rig.Mercenary.Slot));
    }

    /// <summary>
    /// A home of the squad's own gives its beds only to a member within a zone of it.
    /// </summary>
    [Fact]
    public void Home_beds_out_of_the_zones_around_one_are_left_out()
    {
        using var rig = new Rig();
        rig.Squad.HomeBuilding = rig.Bar;
        var board = new Blackboard([]) { OwnHome = rig.Bar, Home = rig.Bar };
        var mind = new AiMind { Squad = rig.Squad };

        rig.StandAt(NearOutpost);
        Assert.Equal(rig.BarBed.Id, HomeBedClaims.Of(rig.World, board, mind, rig.Mercenary.Slot)?.Id);

        rig.StandAt(FarOutpost);
        Assert.False(HomeBedClaims.HasBeds(rig.World, board, mind, rig.Mercenary.Slot));
        Assert.Null(HomeBedClaims.Of(rig.World, board, mind, rig.Mercenary.Slot));
        Assert.Null(rig.FindBed());
    }

    /// <summary>
    /// A mercenary hired in a town whose bar has a bed.
    /// </summary>
    sealed class Rig : IDisposable
    {
        /// <summary>
        /// The middle of the town the mercenary was hired in.
        /// </summary>
        public static readonly Vector3 HiringTown = new(2000, 150, 2000);

        /// <summary>
        /// The world under test.
        /// </summary>
        public SimWorld World { get; }

        /// <summary>
        /// The towns, the beds and the factions, neutral to each other.
        /// </summary>
        public PopulationData Data { get; }

        /// <summary>
        /// The bar of the hiring town.
        /// </summary>
        public TownBuilding Bar { get; } = new("bar-bed", "63-m", "Bed", HiringTown + new Vector3(30, 0, 0), 0, false, true, []);

        /// <summary>
        /// The bed in <see cref="Bar"/>.
        /// </summary>
        public Fixture BarBed => World.Fixtures.OfBuilding(Bar.Key).Single();

        /// <summary>
        /// The mercenaries' faction.
        /// </summary>
        public int Mercenaries { get; }

        /// <summary>
        /// The mercenary's squad, hired in the town and without a home of its own.
        /// </summary>
        public Squad Squad { get; }

        /// <summary>
        /// The mercenary who looks for a bed.
        /// </summary>
        public CharacterId Mercenary { get; }

        /// <summary>
        /// The mercenary's state.
        /// </summary>
        public CharacterCold Cold => World.Characters.Cold(Mercenary.Slot)!;

        /// <summary>
        /// The world with the hiring town, its bar's bed and the mercenary.
        /// </summary>
        public Rig()
        {
            var buildings = new Dictionary<string, List<TownBuilding>> { ["hiring"] = [Bar] };
            Data = PopulationData.Create(Database(), [new TownPlacement("hiring", "64-m", HiringTown, null)], buildings: buildings);
            Mercenaries = Data.FactionIndex("60-m");
            World = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 150),
                [new PlayerSystem(), new AiSystem(Data)]);
            World.Player.Faction = Data.PlayerFaction;
            World.Fixtures.RegisterSite(World, Data, 0);

            Squad = new Squad { Id = 42, TemplateId = "merc", Faction = Mercenaries, Town = 0 };
            World.Squads.Add(Squad);
            Mercenary = World.Characters.Spawn(
                new CharacterHot { Position = HiringTown, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle },
                new CharacterCold
                {
                    Name = "Mercenary", Race = Human, Stats = new CharacterStats(), Medical = MedicalState.Create(Human, 50), Inventory = new(),
                    Faction = Mercenaries, SquadId = Squad.Id,
                }, 0);
            Squad.Members.Add(Mercenary);
        }

        /// <summary>
        /// The records: a bed for one, the hiring town of the city, and the three factions.
        /// </summary>
        static GameDatabase Database()
        {
            var function = SyntheticTown.Rec("62-m", FcsRecordType.BuildingFunctionality, "Bed");
            function.Ints["function"] = TownBuildings.BedFunction;
            var bed = SyntheticTown.Rec("63-m", FcsRecordType.Building, "Bed");
            bed.Ints["max operators"] = 1;
            bed.References["functionality"] = [SyntheticTown.Ref("62-m")];
            var town = SyntheticTown.Rec("64-m", FcsRecordType.Town, "Hiring Town");
            town.Ints["type"] = 2;
            town.Floats["size radius"] = 500;
            town.References["faction"] = [SyntheticTown.Ref("50-a")];

            var file = new FcsFile();
            file.Records.AddRange([SyntheticTown.Rec("50-a", FcsRecordType.Faction, "city"),
                SyntheticTown.Rec("204-gamedata.base", FcsRecordType.Faction, "Nameless"),
                SyntheticTown.Rec("60-m", FcsRecordType.Faction, "Mercenary Guild"), function, bed, town]);
            var db = new GameDatabase();
            db.Apply(file, "test.mod");
            return db;
        }

        /// <summary>
        /// Founds a town of the player's at <paramref name="at"/> with a finished bed of the player's, and returns the bed.
        /// </summary>
        public Fixture AddOutpost(Vector3 at)
        {
            var town = World.Buildings.AddTown(at, Data.PlayerFaction);
            var site = new BuildSite
            {
                Id = World.Buildings.NewId(WorldLayout.ZoneOf(at.X, at.Z)), Record = "63-m", Position = at, Owner = Data.PlayerFaction,
                Town = town.Number, Materials = [], Complete = true,
            };
            World.Buildings.Add(site);
            World.Fixtures.RegisterPlayerBuilding(World, Data, site);
            return World.Fixtures.OfBuilding(site.Id).Single();
        }

        /// <summary>
        /// Puts the mercenary beside <paramref name="place"/>.
        /// </summary>
        public void StandAt(Vector3 place) => World.Characters.Next[Mercenary.Slot].Position = place + new Vector3(10, 0, 0);

        /// <summary>
        /// The bed the search gives the mercenary now.
        /// </summary>
        public Fixture? FindBed() => World.Fixtures.FindBed(World, Mercenary.Slot, Data.Relations);

        /// <summary>
        /// Releases the world.
        /// </summary>
        public void Dispose() => World.Dispose();
    }
}
