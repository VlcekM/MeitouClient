using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Towns;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Player construction (docs/simulation.md "Buildings", docs/game/buildings-production.md "Construction"): sites, builders, materials, dismantling.
/// </summary>
public class ConstructionTests
{
    internal const string Plank = "70-t", Iron = "71-t", Hut = "80-t", Shed = "81-t", Outpost = "82-t", Research = "90-t";
    const string WallRecord = "83-t", ShortRecord = "84-t", GateRecord = "85-t", ConnectorRecord = "86-t";
    const string GateMk1 = "87-t", GateMk2 = "88-t", StoreMk1 = "91-t", StoreMk2 = "92-t", Crate = "94-t", CrateFunction = "95-t";
    /// <summary>
    /// Engineering 41.17647: lerp(0.3, 2, e/100) is 1, the factor the build window's estimate leaves out.
    /// </summary>
    const float Unit = 100 * 0.7f / 1.7f;

    /// <summary>
    /// The base game's build speed (6) and refund fraction (0.6), which the shared constants fixture lacks.
    /// </summary>
    internal static readonly GameConstants Constants = BaseGame with { BuildSpeed = 6, MinDismantleMaterialsFraction = 0.6f };

    internal static readonly Vector3 HutAt = new(1060, 300, 2000), ShedAt = new(1100, 300, 2040);

    static FcsRecord Rec(string id, FcsRecordType type, string name) => new() { StringId = id, Flags = 0x10, Name = name, RecordType = type };

    /// <summary>
    /// Two items, a hut (3 planks, 2 iron, build speed mult 2), a shed (4 Building Materials) and a camp hut that creates a player town (2 Building
    /// Materials), unlocked by one research.
    /// </summary>
    internal static GameDatabase Database()
    {
        FcsRecord Item(string id, string name)
        {
            var r = Rec(id, FcsRecordType.Item, name);
            r.Floats["weight kg"] = 1;
            return r;
        }
        var hut = Rec(Hut, FcsRecordType.Building, "Test Hut");
        hut.References["construction"] = [new FcsReference(Plank, 3, 0, 0), new FcsReference(Iron, 2, 0, 0)];
        hut.Floats["build speed mult"] = 2;
        var shed = Rec(Shed, FcsRecordType.Building, "Test Shed");
        shed.Ints["build materials"] = 4;
        var research = Rec(Research, FcsRecordType.Research, "Test Research");
        var outpost = Rec(Outpost, FcsRecordType.Building, "Test Camp Hut");
        outpost.Ints["build materials"] = 2;
        outpost.Bools["creates player town"] = true;
        outpost.References["interior"] = [new FcsReference("93-t", 0, 0, 0)];   // a house: it alone sets the outpost's centre
        FcsRecord Wall(string id, string name, int linkType, float length, int materials)
        {
            var r = Rec(id, FcsRecordType.Building, name);
            r.Bools["links together"] = true;
            r.Ints["link type"] = linkType;
            r.Floats["link length"] = length;
            r.Ints["build materials"] = materials;
            return r;
        }
        var wall = Wall(WallRecord, "Test Wall", 0, 100, 2);
        wall.References["wall subsections"] = [new FcsReference(ShortRecord, 0, 0, 0), new FcsReference(ConnectorRecord, 0, 0, 0)];
        var gate = Wall(GateRecord, "Test Gate", 3, 100, 2);
        gate.Bools["is wall gate"] = true;
        gate.References["wall subsections"] = [new FcsReference(ConnectorRecord, 0, 0, 0)];

        // A gate chain whose upgrade costs more than the 50 units an upgrade keeps.
        var mk1 = Wall(GateMk1, "Test Gate Mk1", 3, 100, 55);
        mk1.Bools["is wall gate"] = true;
        mk1.References["upgrades to"] = [new FcsReference(GateMk2, 0, 0, 0)];
        var mk2 = Wall(GateMk2, "Test Gate Mk2", 3, 100, 60);
        mk2.Bools["is wall gate"] = true;

        // A storage chain: its machine's inventory is where an upgrade takes materials from.
        FcsRecord Store(string id, string name, int materials, int size)
        {
            var r = Rec(id, FcsRecordType.Building, name);
            r.Ints["build materials"] = materials;
            r.Bools["has inventory"] = true;
            (r.Ints["storage size width"], r.Ints["storage size height"]) = (size, size);
            return r;
        }
        var store1 = Store(StoreMk1, "Test Store Mk1", 2, 4);
        store1.References["upgrades to"] = [new FcsReference(StoreMk2, 0, 0, 0)];
        var store2 = Store(StoreMk2, "Test Store Mk2", 10, 6);

        // A resource storage keeping Building Materials and planks (two items: its storage size, not one item's footprint), which a "Hauling to"
        // job on it takes from a carrier.
        var crate = Store(Crate, "Test Materials Crate", 2, 4);
        crate.References["functionality"] = [new FcsReference(CrateFunction, 0, 0, 0)];
        var kept = new FcsReference(BuildingBuildData.BuildingMaterialsItem, 0, 0, 0);
        crate.References["limit inventory"] = [kept, new FcsReference(Plank, 0, 0, 0)];
        var crateFunction = Rec(CrateFunction, FcsRecordType.BuildingFunctionality, "Test Resource Storage");
        crateFunction.Ints["function"] = MachineData.ResourceStorageFunction;
        research.References["enable buildings"] = [new FcsReference(Hut, 0, 0, 0), new FcsReference(Shed, 0, 0, 0),
                new FcsReference(Outpost, 0, 0, 0),
            new FcsReference(WallRecord, 0, 0, 0), new FcsReference(GateRecord, 0, 0, 0), new FcsReference(GateMk1, 0, 0, 0),
                    new FcsReference(GateMk2, 0, 0, 0),
            new FcsReference(StoreMk1, 0, 0, 0), new FcsReference(StoreMk2, 0, 0, 0)];
        var file = new FcsFile();
        file.Records.AddRange([Item(Plank, "Plank"), Item(Iron, "Iron"), Item(BuildingBuildData.BuildingMaterialsItem, "Building Materials"), hut,
                shed, outpost, research,
            wall, gate, mk1, mk2, store1, store2, crate, crateFunction, Wall(ShortRecord, "Test Wall Short", 4, 50, 1),
                    Wall(ConnectorRecord, "Test Wall Connector", 1, 20, 1)]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    sealed class Rig : IDisposable
    {
        public const int PlayerFaction = 2;
        public SimWorld World { get; }
        public GameDatabase Db { get; }
        public ItemFactory Items { get; }
        public List<CharacterId> Ids { get; } = [];

        public Rig(int threads = 1, bool snapshots = false, ulong seed = 6, bool production = false,
            PopulationData? population = null)
        {
            var db = Db = Database();
            Items = new ItemFactory(db, Constants);
            var walk = new OpenGroundWalkability(SyntheticTown.Ground);
            var construction = new ConstructionSystem(db, Constants, BodyOptions.Default, Items, [], "", new ConstructionSettings());
            var systems = new List<ITickSystem> { new PlayerSystem(), new MovementSystem(new PathService(walk, true)), construction };
            if (production)
            {
                systems.Add(new ProductionSystem(db, Constants, BodyOptions.Default, Items, null)
                {
                    Construction = construction,
                });
            }
            if (population is not null) systems.Add(new PopulationSystem(population));
            World = new SimWorld(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = snapshots, MinPartitionSize = 1 }, walk,
                    systems);
            World.Player.Faction = PlayerFaction;
            World.Research.Set(db, [Research]);
        }

        /// <summary>
        /// A player character at a spot with an engineering level and what it carries.
        /// </summary>
        public CharacterId Add(float x, float z, float engineering, params (string Item, int Count)[] carried)
        {
            var inventory = new Inventory();
            foreach (var (item, count) in carried) inventory.Add(Items.Create(item, count)!);
            var stats = new CharacterStats();
            stats[StatsEnumerated.Engineering] = engineering;
            var cold = new CharacterCold { Name = "builder" + Ids.Count, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = inventory, IsPlayer = true, Faction = PlayerFaction };
            var id = World.Characters.Spawn(new CharacterHot { Position = new Vector3(x, 300, z), MaxSpeed = 40, WalkSpeed = 15,
                    Task = (byte)CharacterTask.Idle }, cold, 0);
            Ids.Add(id);
            return id;
        }

        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;
        public void Say(SimCommand c) => World.Commands.Enqueue(c);
        public int Carried(CharacterId id, string item) => Cold(id).Inventory!.All().Where(i => i.Record == item).Sum(i => i.Quantity);
        public void Dispose() => World.Dispose();
    }

    internal static string SiteId(int n, Vector3 at) => BuildingRegistry.IdOf(n, WorldLayout.ZoneOf(at.X, at.Z));

    // ------------------------------------------------------------------ determinism (the golden hash)

    /// <summary>
    /// A hut and a shed are placed; one builder carries the hut's materials, another the shed's. The first finishes the hut, the shed is paused for a
    /// while, and the hut is taken apart (its refund falls on the ground). Hashes at eight checkpoints.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        using var rig = new Rig(threads, seed: 9);
        var a = rig.Add(1000, 2000, 60, (Plank, 3), (Iron, 2));
        var b = rig.Add(1010, 2000, 20, (BuildingBuildData.BuildingMaterialsItem, 4));
        string hut = SiteId(1, HutAt), shed = SiteId(2, ShedAt);
        rig.Say(new PlaceBuildings([new PlannedBuilding(Hut, HutAt, Quaternion.Identity),
                new PlannedBuilding(Shed, ShedAt, Quaternion.Identity)]) { Tick = 2 });
        rig.Say(new BuildOrder([a], hut) { Tick = 5 });
        rig.Say(new BuildOrder([b], shed) { Tick = 5 });
        rig.Say(new PauseSite(shed, true) { Tick = 1200 });
        rig.Say(new PauseSite(shed, false) { Tick = 1600 });
        rig.Say(new DismantleOrder([a], hut) { Tick = 2300 });
        var hashes = new List<ulong>();
        foreach (int target in new[] { 1, 5, 60, 600, 1500, 2000, 2400, 3200 })
        {
            rig.World.RunTicks(target - (int)rig.World.Tick);
            hashes.Add(rig.World.StateHash());
        }
        return hashes;
    }

    /// <summary>
    /// The units of <paramref name="record"/> in a storage's grid.
    /// </summary>
    static int Stored(Rig rig, string storage, string record) =>
        rig.World.Machines.Find(storage)!.Storage!.Items.Where(i => i.Record == record).Sum(i => i.Quantity);

    /// <summary>
    /// A town deleted in the level editor (<see cref="TownEdits.RemoveTown"/>) no longer blocks outpost placement in the running world and resolves to
    /// null on replicas, while a real FCS <see cref="TownType.Null"/> town still blocks within <see cref="PlacementRules.OutpostMinimumDistance"/>.
    /// </summary>
    [Fact]
    public void Deleted_town_no_longer_blocks_outpost_placement_or_resolves_on_replicas()
    {
        var bm = Rec(BuildingBuildData.BuildingMaterialsItem, FcsRecordType.Item, "Building Materials");
        bm.Floats["weight kg"] = 1;
        var outpost = Rec(Outpost, FcsRecordType.Building, "Test Camp Hut");
        outpost.Ints["build materials"] = 2;
        outpost.Bools["creates player town"] = true;
        outpost.References["interior"] = [new FcsReference("93-t", 0, 0, 0)];
        const string testResearch = "98-t";
        var research = Rec(testResearch, FcsRecordType.Research, "Test Research");
        research.References["enable buildings"] = [new FcsReference(Outpost, 0, 0, 0)];
        var nullTown = Rec("32-t", FcsRecordType.Town, "Null Marker");
        nullTown.Ints["type"] = (int)TownType.Null;

        var db = SyntheticTown.Database(extra: [bm, outpost, research, nullTown]);
        var nullAt = new Vector3(5000, 300, 2000);
        var data = PopulationData.Create(db, [new TownPlacement("inst", "30-t", SyntheticTown.Centre, null),
            new TownPlacement("null-inst", "32-t", nullAt, null)]);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var construction = new ConstructionSystem(data);
        using var population = new PopulationSystem(data);
        using var world = new SimWorld(new WorldSettings { Seed = 7, Threads = 1, PublishSnapshots = true, MinPartitionSize = 1 }, walk,
            [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), construction, population]);
        world.Player.Faction = data.PlayerFaction;
        world.RunTick();
        world.Research.Set(db, [testResearch]);

        // Blocked before deletion.
        world.Commands.Enqueue(new PlaceBuildings([new PlannedBuilding(Outpost, SyntheticTown.Centre, Quaternion.Identity)]) { Tick = world.Tick + 1 });
        world.RunTicks(3);
        Assert.Empty(world.Buildings.All);

        // Removing the town live clears its placement block and prevents replicas from resolving it.
        TownEdits.RemoveTown(world, data, "inst");
        Assert.True(data.Sites[0].Removed);
        world.RunTicks(2);
        Assert.Null(world.Snapshot.Sites[0].Resolve(db));

        world.Commands.Enqueue(new PlaceBuildings([new PlannedBuilding(Outpost, SyntheticTown.Centre, Quaternion.Identity)]) { Tick = world.Tick + 1 });
        world.RunTicks(3);
        Assert.Single(world.Buildings.All);

        // A real FCS TownType.Null town (not removed) still blocks outpost placement.
        world.Commands.Enqueue(new PlaceBuildings([new PlannedBuilding(Outpost, nullAt, Quaternion.Identity)]) { Tick = world.Tick + 1 });
        world.RunTicks(3);
        Assert.Single(world.Buildings.All);
    }
}
