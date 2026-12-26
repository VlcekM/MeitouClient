using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Who owns the loose items a loaded save has in a town's buildings (<see cref="ItemSlots"/>, #3272).
/// </summary>
public class LooseItemOwnerTests
{
    /// <summary>
    /// Items belong to nobody while the residents are still on their way in; then the bar's are the residents', and the empty building's stay
    /// nobody's.
    /// </summary>
    [Fact]
    public void Residents_own_the_items_of_their_building_once_they_are_in()
    {
        using var rig = new Rig();
        rig.World.ItemSlots.Step(rig.World, rig.Data);
        Assert.Equal((-1, -1), (rig.OwnerOf(rig.EmptyItem), rig.OwnerOf(rig.BarItem)));

        rig.ResidentsComeIn();
        rig.World.ItemSlots.Step(rig.World, rig.Data);

        Assert.Equal((-1, rig.City), (rig.OwnerOf(rig.EmptyItem), rig.OwnerOf(rig.BarItem)));
    }

    /// <summary>
    /// A building handed to a player's faction takes its items along.
    /// </summary>
    [Fact]
    public void A_building_handed_over_takes_its_items_along()
    {
        using var rig = new Rig();
        rig.ResidentsComeIn();
        rig.World.ItemSlots.Step(rig.World, rig.Data);
        Assert.Equal(rig.City, rig.OwnerOf(rig.BarItem));

        rig.World.ItemSlots.TransferBuilding(rig.World, rig.Bar, rig.Data.PlayerFaction);

        Assert.Equal(rig.Data.PlayerFaction, rig.OwnerOf(rig.BarItem));
    }

    /// <summary>
    /// A town with an empty building and a bar whose residents are being brought in, a loose item without an owner in each.
    /// </summary>
    sealed class Rig : IDisposable
    {
        /// <summary>
        /// The middle of the town.
        /// </summary>
        static readonly Vector3 Centre = new(2000, 150, 2000);

        /// <summary>
        /// The zone the town is in.
        /// </summary>
        static readonly ZoneCoordinate Zone = WorldLayout.ZoneOf(Centre.X, Centre.Z);

        /// <summary>
        /// The bar's residents, not in the world yet.
        /// </summary>
        readonly Platoon _residents;

        /// <summary>
        /// The world under test.
        /// </summary>
        public SimWorld World { get; }

        /// <summary>
        /// The town, its buildings and the factions.
        /// </summary>
        public PopulationData Data { get; }

        /// <summary>
        /// The building with residents.
        /// </summary>
        public TownBuilding Bar { get; } = Building("bar-b", Centre + new Vector3(40, 0, 0), "bar_res");

        /// <summary>
        /// The town's faction.
        /// </summary>
        public int City { get; }

        /// <summary>
        /// The loose item in the empty building.
        /// </summary>
        public int EmptyItem { get; }

        /// <summary>
        /// The loose item in <see cref="Bar"/>.
        /// </summary>
        public int BarItem { get; }

        /// <summary>
        /// The world as a save's load leaves it: the items lie there, the bar's residents are still coming in.
        /// </summary>
        public Rig()
        {
            var empty = Building("empty-b", Centre, "");
            var buildings = new Dictionary<string, List<TownBuilding>> { ["t0"] = [empty, Bar] };
            Data = PopulationData.Create(Database(), [new TownPlacement("t0", "town", Centre, null)], buildings: buildings);
            City = Data.FactionIndex("city");
            World = new SimWorld(new WorldSettings { Seed = 11, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 150), []);
            World.Player.Faction = Data.PlayerFaction;
            World.ActiveZones = new HashSet<ZoneCoordinate> { Zone };

            EmptyItem = PlaceIn(empty);
            BarItem = PlaceIn(Bar);
            _residents = new Platoon
            {
                Id = 1, Key = 1UL, TemplateId = "bar_res", Faction = City, Origin = 0, State = PlatoonState.Activating,
                Stored = new StoredSquad { Name = "bar", HomeBuilding = Bar },
            };
            World.Platoons.Add(_residents);
            World.ItemSlots.RegisterSite(World, Data, 0);
            Assert.Equal(2, World.ItemSlots.Filled);
        }

        /// <summary>
        /// A building with one item slot; <paramref name="residents"/> is its residents' template (empty: nobody lives there).
        /// </summary>
        static TownBuilding Building(string id, Vector3 at, string residents) => new(id, "b", id, at, 0, false, residents.Length > 0, [])
        {
            Zone = Zone, ResidentsTemplate = residents,
            ItemSlots = [new TownItemSlot($"{Zone.X}.{Zone.Y}:{id}/item0", "shelf", at + new Vector3(5, 0, 0), Quaternion.Identity, 0)],
        };

        /// <summary>
        /// The records: an item, the shelf that offers it, the town and its faction.
        /// </summary>
        static GameDatabase Database()
        {
            var shelf = SyntheticTown.Rec("shelf", FcsRecordType.ItemPlacementGroup, "Shelf Group");
            shelf.Ints["min respawn time"] = 1;
            shelf.Ints["max respawn time"] = 1;
            shelf.References["items"] = [SyntheticTown.Ref("jug", 1, 100)];
            var town = SyntheticTown.Rec("town", FcsRecordType.Town, "Test Town");
            town.Ints["type"] = 2;
            town.Floats["size radius"] = 500;
            town.References["faction"] = [SyntheticTown.Ref("city")];

            var file = new FcsFile();
            file.Records.AddRange([SyntheticTown.Rec("jug", FcsRecordType.Item, "Water Jug"), shelf,
                SyntheticTown.Rec("city", FcsRecordType.Faction, "Town Faction"),
                SyntheticTown.Rec("204-gamedata.base", FcsRecordType.Faction, "Nameless"), town]);
            var db = new GameDatabase();
            db.Apply(file, "test.mod");
            return db;
        }

        /// <summary>
        /// Lays a saved item without an owner at the building's slot.
        /// </summary>
        int PlaceIn(TownBuilding building) => World.GroundItems.Place(
            new ItemInstance { Record = "jug", Name = "Water Jug", Type = FcsRecordType.Item, Saved = new FcsRecord() },
            building.ItemSlots[0].Position, 0, null, -1);

        /// <summary>
        /// The faction that owns the item, or -1.
        /// </summary>
        public int OwnerOf(int item) => World.GroundItems.Find(item)!.OwnedBy;

        /// <summary>
        /// The bar's residents are in the world: a barman, the leader of their squad.
        /// </summary>
        public void ResidentsComeIn()
        {
            _residents.State = PlatoonState.Loaded;
            var squad = new Squad { Id = 10, TemplateId = "bar_res", Faction = City, Town = 0, HomeBuilding = Bar };
            var barman = World.Characters.Spawn(new CharacterHot { Position = Bar.Position, Health = 100 },
                new CharacterCold { Name = "Barman", Faction = City, SquadId = squad.Id }, 0);
            squad.Leader = barman;
            squad.Members.Add(barman);
            World.Squads.Add(squad);
            World.RunTick();
        }

        /// <summary>
        /// Releases the world.
        /// </summary>
        public void Dispose() => World.Dispose();
    }
}
