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

    // ------------------------------------------------------------------ custom names

    /// <summary>
    /// A building's custom name (<see cref="RenameSite"/>): set on the player's own building, control characters dropped, trimmed and capped at
    /// <see cref="RenameSite.MaxLength"/>; a blank name gives back the record's name; another faction's building keeps its name. Catches a rename
    /// that reached a building the player does not own, or a blank or overlong name kept as typed.
    /// </summary>
    [Fact]
    public void A_building_the_player_built_takes_a_custom_name()
    {
        using var rig = new Rig();
        string hut = SiteId(1, HutAt), shed = SiteId(2, ShedAt);
        rig.Say(new PlaceBuildings([new PlannedBuilding(Hut, HutAt, Quaternion.Identity),
                new PlannedBuilding(Shed, ShedAt, Quaternion.Identity)]) { Tick = 2 });
        rig.World.RunTicks(3);
        var own = rig.World.Buildings.Find(hut)!;
        var other = rig.World.Buildings.Find(shed)!;
        other.Owner = Rig.PlayerFaction + 1;
        void Rename(string site, string? name)
        {
            rig.Say(new RenameSite(site, name) { Tick = rig.World.Tick });
            rig.World.RunTick();
        }

        Rename(hut, "  Water\nstore  ");
        Rename(shed, "Theirs");
        Assert.Equal(("Waterstore", null), (own.CustomName, other.CustomName));

        Rename(hut, new string('x', 60));
        Assert.Equal(RenameSite.MaxLength, own.CustomName!.Length);

        Rename(hut, "   ");
        Assert.Null(own.CustomName);
    }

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
    /// Dismantling a loaded outpost's last building removes its saved instance and states, even with no other player towns left.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dismantled_outpost_does_not_return_after_saving(bool keepOtherTown)
    {
        const string player = "204-gamedata.base";
        var save = new SaveBuilder(7).Game;
        using (var source = new Rig())
        {
            var town = source.World.Buildings.AddTown(HutAt, Rig.PlayerFaction);
            if (keepOtherTown)
            {
                // The other outpost holds a building: a reassessment removes an outpost without one.
                var otherAt = HutAt + new Vector3(8000, 0, 0);
                var other = source.World.Buildings.AddTown(otherAt, Rig.PlayerFaction);
                source.World.Buildings.Add(new BuildSite
                {
                    Id = SiteId(2, otherAt), Record = Hut, Position = otherAt, Town = other.Number, Owner = Rig.PlayerFaction,
                    Materials = [], Complete = true, Target = 1, Progress = 1,
                });
            }

            source.World.Buildings.Add(new BuildSite
            {
                Id = SiteId(1, HutAt), Record = Hut, Position = HutAt, Town = town.Number, Owner = Rig.PlayerFaction,
                Materials = [], Complete = true, Target = 1, Progress = 1,
            });
            BuildingSave.Write(save, source.World, player);
        }
        var original = save.TownInstanceList!.Instances[0];
        var oldStates = original.States.ToArray();
        var builder = new SaveBuilder(save, 7);
        var npc = builder.AddTown("NPC", "npc", "foreign", false, null, hand: new Hand(13, 100, 100, 0, 0));
        var nest = builder.AddTown("Nest", "nest", "foreign", true, null, hand: new Hand(85, 101, 101, 0, 0));
        save.TownInstanceList.Instances.Add(new FcsInstance { Id = "npc", Target = "npc", States = { npc.Record.StringId } });
        save.TownInstanceList.Instances.Add(new FcsInstance { Id = "nest", Target = "nest", States = { nest.Record.StringId } });

        using var rig = new Rig();
        BuildingSave.Read(save, rig.World, rig.Db, player, Rig.PlayerFaction);
        var worker = rig.Add(HutAt.X, HutAt.Z + 10, Unit);
        var site = rig.World.Buildings.All.Single(s => s.Id == SiteId(1, HutAt));
        rig.Say(new DismantleOrder([worker], site.Id) { Tick = rig.World.Tick });
        for (int t = 0; t < 3000 && rig.World.Buildings.Find(site.Id) is not null; t++) rig.World.RunTick();
        Assert.Equal(keepOtherTown ? 1 : 0, rig.World.Buildings.Count);
        Assert.Equal(keepOtherTown ? 1 : 0, rig.World.Buildings.Towns.Count);

        BuildingSave.Write(save, rig.World, player);
        save.Reindex();
        using var reloaded = new Rig();
        BuildingSave.Read(save, reloaded.World, reloaded.Db, player, Rig.PlayerFaction);
        Assert.Equal(keepOtherTown ? 1 : 0, reloaded.World.Buildings.Towns.Count);
        Assert.DoesNotContain(save.TownInstanceList.Instances, instance => instance.Id == original.Id);
        Assert.DoesNotContain(save.Quick.Records, state => oldStates.Contains(state.StringId));
        Assert.Contains(npc.Record, save.Quick.Records);
        Assert.Contains(nest.Record, save.Quick.Records);
        Assert.Contains(save.TownInstanceList.Instances, instance => instance.Id == "npc");
        Assert.Contains(save.TownInstanceList.Instances, instance => instance.Id == "nest");
    }

    // ------------------------------------------------------------------ a site built, a building taken apart

    /// <summary>
    /// A build order the builder can't supply names what the site still owes, once per order: a builder with only Building Materials for the hut
    /// (planks and iron) names both, and once its planks are in, only the iron.
    /// </summary>
    [Fact]
    public void A_build_order_without_materials_names_the_missing_ones_once_per_order()
    {
        using var rig = new Rig(snapshots: true);
        var builder = rig.Add(1000, 2000, Unit, (BuildingBuildData.BuildingMaterialsItem, 4));
        rig.Say(new PlaceBuildings([new PlannedBuilding(Hut, HutAt, Quaternion.Identity)]) { Tick = 0 });
        rig.World.RunTick();
        var site = Assert.Single(rig.World.Buildings.All);

        rig.Say(new BuildOrder([builder], site.Id) { Tick = rig.World.Tick });
        rig.World.RunTick();

        var bubble = Assert.Single(rig.World.Snapshot.Speech);

        Assert.Equal(builder, bubble.Speaker);
        Assert.Equal("I don't have any Plank, Iron.", bubble.Text);

        // The bubble's 5.5 s pass and the order says nothing again.
        rig.World.RunTicks(300);

        Assert.Empty(rig.World.Snapshot.Speech);

        // Given planks, the builder delivers and builds them; then the site owes only iron.
        rig.Cold(builder).Inventory!.Add(rig.Items.Create(Plank, 3)!);
        rig.Say(new BuildOrder([builder], site.Id) { Tick = rig.World.Tick });
        for (int t = 0; t < 1000 && site.Materials[0].Delivered < 3; t++) rig.World.RunTick();
        for (int t = 0; t < 4000 && !site.Stalled; t++) rig.World.RunTick();
        rig.World.RunTicks(300);

        Assert.True(site.Stalled);

        rig.Say(new BuildOrder([builder], site.Id) { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.Equal("I don't have any Iron.", Assert.Single(rig.World.Snapshot.Speech).Text);
    }

    [Fact]
    public void A_builder_completes_a_site_with_the_documented_rates_and_dismantling_refunds_60_to_100_percent()
    {
        using var rig = new Rig(snapshots: true);
        var builder = rig.Add(1000, 2000, Unit, (Plank, 3), (Iron, 2));
        rig.Say(new PlaceBuildings([new PlannedBuilding(Hut, HutAt, Quaternion.Identity),
                new PlannedBuilding("999-t", HutAt, Quaternion.Identity)]) { Tick = 0 });
        rig.World.RunTick();

        // The unknown record is dropped with the message; the hut is a site of 5 units, nothing delivered, and the snapshot has it with the
        // research's building list.
        var site = Assert.Single(rig.World.Buildings.All);

        Assert.Equal(SiteId(1, HutAt), site.Id);
        Assert.Equal(5, site.Target);
        Assert.Contains(rig.World.TakeMessages(), m => m == PlacementRules.Message(PlacementFailure.NotAvailable));

        var published = Assert.Single(rig.World.Snapshot.Buildings);

        Assert.False(published.Complete);
        Assert.Equal(3, published.Materials[0].Required);
        Assert.True(rig.World.Snapshot.BuildingsRevision > 0);
        Assert.Contains(Hut, rig.World.Snapshot.UnlockedBuildings);

        // One builder, engineering factor 1, the game's delivery (no fetch-all fix): three 5 s deliveries (planks and iron one unit per action) and
        // 5 units of work at build speed mult 2 x build speed 6 / (1200/11) = 0.11 units per second, i.e. 1364 ticks.
        rig.World.FetchAllFix = false;
        rig.Say(new BuildOrder([builder], site.Id) { Tick = rig.World.Tick });
        long started = rig.World.Tick;
        for (int t = 0; t < 4000 && !site.Complete; t++) rig.World.RunTick();
        long ticks = rig.World.Tick - started;

        Assert.True(site.Complete);
        Assert.InRange(ticks, 3 * 150 + 1364 - 12, 3 * 150 + 1364 + 12);
        Assert.Equal(5, site.Progress);
        Assert.All(site.Materials, m => Assert.Equal(m.Required, m.Delivered));
        Assert.Equal(0, rig.Carried(builder, Plank) + rig.Carried(builder, Iron));
        Assert.Contains(rig.World.TakeMessages(), m => m == "Building 'Test Hut' construction complete.");
        Assert.True(rig.World.Snapshot.Buildings[0].Complete);
        Assert.True(rig.Cold(builder).Stats![StatsEnumerated.Engineering] > Unit);   // building trains engineering

        // Taking it apart: from target - 1 down at dt x lerp(0.05, 4, e) x 4 x rate = 0.123 per second (976 ticks), then the site is gone and the
        // refund lies around it, one ground item per unit.
        rig.Say(new DismantleOrder([builder], site.Id) { Tick = rig.World.Tick });
        started = rig.World.Tick;
        for (int t = 0; t < 3000 && rig.World.Buildings.Count > 0; t++) rig.World.RunTick();

        Assert.Empty(rig.World.Buildings.All);
        Assert.InRange(rig.World.Tick - started, 960, 1000);

        foreach (var (item, delivered) in new[] { (Plank, 3), (Iron, 2) })
        {
            var back = rig.World.GroundItems.All.Where(g => g.Item.Record == item).ToList();

            Assert.InRange(back.Count, Math.Max(1, (int)(0.6f * delivered)), delivered);
            Assert.All(back, g => Assert.Equal(1, g.Item.Quantity));
            Assert.All(back, g => Assert.InRange(MathF.Max(MathF.Abs(g.Position.X - HutAt.X), MathF.Abs(g.Position.Z - HutAt.Z)), 0, 20));
        }

        Assert.Equal(0, rig.Carried(builder, Plank) + rig.Carried(builder, Iron));
        Assert.DoesNotContain(rig.World.Snapshot.Buildings, b => b.Id == site.Id);
    }

    /// <summary>
    /// A site inside a building hung on a wall's face, 36 over the floor (more than the 15 an indoor arrival allows), is measured from the floor
    /// under it: its builder delivers and builds from the floor. Catches builders that walked up with the materials and never arrived.
    /// </summary>
    [Fact]
    public void A_builder_builds_a_site_hung_on_a_wall_inside_a_building_from_the_floor_under_it()
    {
        using var rig = new Rig();
        float floor = rig.World.Walkability.GroundHeight(HutAt.X, HutAt.Z, HutAt.Y + 100);
        var builder = rig.Add(1000, 2000, Unit, (BuildingBuildData.BuildingMaterialsItem, 4));
        var hung = HutAt with { Y = floor + 36 };
        rig.Say(new PlaceBuildings([new PlannedBuilding(Shed, hung, Quaternion.Identity, Parent: "house-1")]) { Tick = 0 });
        rig.World.RunTick();
        var site = Assert.Single(rig.World.Buildings.All);

        rig.Say(new BuildOrder([builder], site.Id) { Tick = rig.World.Tick });
        for (int t = 0; t < 4000 && !site.Complete; t++) rig.World.RunTick();

        Assert.Equal(hung.Y, site.Position.Y);
        Assert.True(site.Complete);
        Assert.Equal(0, rig.Carried(builder, BuildingBuildData.BuildingMaterialsItem));
    }

    // ------------------------------------------------------------------ outposts

    /// <summary>
    /// A camp hut built in a town house joins that town and makes no outpost, though a far town lists a building of the same instance id first:
    /// instance ids are unique only within a zone (feedback #399, where a mod's <c>19-rebirth-INGAME</c> is in dozens of zones).
    /// </summary>
    [Fact]
    public void A_building_in_a_town_house_makes_no_outpost_when_a_far_zone_reuses_its_instance_id()
    {
        const string instance = "19-rebirth-INGAME";
        var farAt = HutAt + new Vector3(20000, 0, 0);
        TownSite Town(int index, Vector3 at, int zone) =>
            new(index, new TownData { Id = "town" + index, Name = "Town " + index }, at, new ZoneCoordinate(zone, 0))
            {
                Buildings = [new TownBuilding(instance, Hut, "House", at, 0, false, false, []) { Zone = new ZoneCoordinate(zone, 0) }],
            };
        var data = new PopulationData
        {
            Db = Database(), Sites = [Town(0, farAt, 9), Town(1, HutAt, 5)], Factions = [],
        };
        using var rig = new Rig(population: data);
        rig.Say(new PlaceBuildings([new PlannedBuilding(Outpost, HutAt + new Vector3(10, 0, 10), Quaternion.Identity, Parent: instance)]) { Tick = 0 });
        rig.World.RunTicks(2);

        Assert.Empty(rig.World.Buildings.Towns);
        Assert.Equal(0, Assert.Single(rig.World.Buildings.All).Town);
    }

    /// <summary>
    /// A shed out in the open has no town; a camp hut 3000 away makes "Your Outpost" at its position and takes the shed in (nearest town within
    /// 8000). The save writes the outpost as a town-list entry with its GAMESTATE_TOWN and the buildings' <c>town</c> handle; reading it back gives
    /// the same outpost, and saving again keeps its entry and handle.
    /// </summary>
    [Fact]
    public void A_creates_player_town_building_makes_an_outpost_that_round_trips_through_the_save()
    {
        const string playerFactionId = "204-gamedata.base";
        var campAt = ShedAt + new Vector3(3000, 0, 0);
        using var rig = new Rig();
        rig.Say(new PlaceBuildings([new PlannedBuilding(Shed, ShedAt, Quaternion.Identity)]) { Tick = 0 });
        rig.Say(new PlaceBuildings([new PlannedBuilding(Outpost, campAt, Quaternion.Identity)]) { Tick = 1 });
        rig.World.RunTicks(2);
        var town = Assert.Single(rig.World.Buildings.Towns);

        // Made at the hut, then reassessed: centred on its house (the shed does not move the centre), the radius 200 beyond the farthest building.
        Assert.Equal((1, PlayerTown.DefaultName, campAt, Rig.PlayerFaction), (town.Number, town.Name, town.Position, town.Owner));
        Assert.Equal(3200, town.Radius);
        Assert.All(rig.World.Buildings.All, s => Assert.Equal(1, s.Town));

        var builder = new SaveBuilder(1);
        builder.AddFaction(playerFactionId, "Nameless", true, 1000, []);
        builder.AddEmptyWorldState();
        BuildingSave.Write(builder.Game, rig.World, playerFactionId, 5);
        string dir = Path.Combine(Path.GetTempPath(), "meitou-outpost-" + Guid.NewGuid().ToString("N"));
        try
        {
            builder.Game.Write(dir);
            var save = SaveGame.Load(dir);
            var entry = Assert.Single(save.TownInstanceList!.Instances);

            Assert.Equal(PlayerTown.Template, entry.Target);

            var state = Assert.Single(save.Towns).Record;

            Assert.Equal((entry.Id + "-S5e", "Town state Your Outpost", entry.Id, playerFactionId),
                    (state.StringId, state.Name, state.Strings["instance"], state.Strings["faction"]));

            using var back = new Rig();

            Assert.Equal(2, BuildingSave.Read(save, back.World, back.Db, playerFactionId, Rig.PlayerFaction));

            var read = Assert.Single(back.World.Buildings.Towns);

            Assert.Equal((town.Name, town.Position, entry.Id, Hand.Read(state, "hand")),
                    (read.Name, read.Position, read.SaveInstance, read.SaveHandle!.Value));
            Assert.All(back.World.Buildings.All, s => Assert.Equal(read.Number, s.Town));

            var again = new SaveBuilder(save.Clone(), 1);
            BuildingSave.Write(again.Game, back.World, playerFactionId, 7);

            Assert.Equal(entry.Id, Assert.Single(again.Game.TownInstanceList!.Instances).Id);
            Assert.Equal(Hand.Read(state, "hand"), Hand.Read(Assert.Single(again.Game.Towns).Record, "hand"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// A placement within <see cref="ConstructionSystem.JoinTownRange"/> of a player outpost joins that outpost even past its current radius (so
    /// reassessment can extend the base); outside that range, a non-town-creating placement joins only a town whose radius contains it, else NO_TOWN.
    /// </summary>
    [Theory]
    [InlineData(1249, true, false)]
    [InlineData(1249, true, true)]
    [InlineData(1250, true, false)]
    [InlineData(1250, true, true)]
    [InlineData(1251, true, false)]
    [InlineData(1251, false, true)]
    [InlineData(5001, false, false)]
    [InlineData(5001, false, true)]
    public void A_placed_building_joins_only_a_town_that_contains_it(float distance, bool joined, bool levelTown)
    {
        var population = levelTown ? new PopulationData
        {
            Db = Database(), Factions = [],
            Sites = [new TownSite(0, new TownData { Id = "npc", Name = "NPC outpost", Type = TownType.Outpost },
                new Vector3(0, 300, 0), new ZoneCoordinate(32, 32))],
        } : null;
        using var rig = new Rig(population: population);
        var town = rig.World.Buildings.AddTown(new Vector3(0, 300, 0), Rig.PlayerFaction);
        town.Override = levelTown ? 1 : 1250;
        if (levelTown) town.Position = new Vector3(-10000, 300, 0);
        rig.World.Buildings.Add(new BuildSite
        {
            Id = rig.World.Buildings.NewId(new ZoneCoordinate(32, 32)), Record = Hut, Position = town.Position, Town = town.Number,
            Owner = Rig.PlayerFaction, Materials = [], Complete = true, Target = 1, Progress = 1,
        });

        rig.Say(new PlaceBuildings([new PlannedBuilding(Shed, new Vector3(distance, 300, 0), Quaternion.Identity)]) { Tick = 0 });
        rig.World.RunTicks(2);

        var placed = rig.World.Buildings.All.Single(site => site.Record == Shed);
        Assert.Equal(joined && !levelTown ? town.Number : 0, placed.Town);
        if (joined && levelTown) Assert.Equal(-1, TownLookup.KeyOf(rig.World, placed));
        Assert.Equal(!joined, placed.InNoTown);
        Assert.Equal(!joined, placed.ForeignTown is not null);
    }

    /// <summary>
    /// A new outpost adopts nearby existing player buildings in NO_TOWN and clears that association; a later refit alone does not adopt one.
    /// </summary>
    [Fact]
    public void Founding_adopts_no_town_buildings_but_refitting_does_not()
    {
        using var rig = new Rig();
        rig.Say(new PlaceBuildings([new PlannedBuilding(Shed, ShedAt, Quaternion.Identity)]) { Tick = 0 });
        rig.World.RunTicks(2);
        var orphan = rig.World.Buildings.All.Single();
        Assert.True(orphan.InNoTown);
        var foreignTown = new BuildSite
        {
            Id = rig.World.Buildings.NewId(new ZoneCoordinate(32, 32)), Record = Shed, Position = ShedAt + new Vector3(1000, 0, 0),
            Owner = Rig.PlayerFaction, Materials = [], Complete = true, Target = 1, Progress = 1,
            ForeignTown = new Hand(13, 511, -77, 0, 0),
        };
        rig.World.Buildings.Add(foreignTown);

        rig.Say(new PlaceBuildings([new PlannedBuilding(Outpost, ShedAt + new Vector3(3000, 0, 0), Quaternion.Identity)]) { Tick = 2 });
        rig.World.RunTicks(2);
        var town = Assert.Single(rig.World.Buildings.Towns);
        Assert.Equal(town.Number, orphan.Town);
        Assert.Null(orphan.ForeignTown);
        Assert.False(orphan.InNoTown);
        Assert.Equal(0, foreignTown.Town);
        Assert.Equal(new Hand(13, 511, -77, 0, 0), foreignTown.ForeignTown);

        var outsideAt = town.Position + new Vector3(10000, 0, 0);
        rig.Say(new PlaceBuildings([new PlannedBuilding(Shed, outsideAt, Quaternion.Identity)]) { Tick = rig.World.Tick });
        rig.World.RunTicks(2);
        var outside = rig.World.Buildings.All.Single(site => site.Position == outsideAt);
        Assert.True(outside.InNoTown);

        var fartherMemberAt = town.Position + new Vector3(15000, 0, 0);
        rig.World.Buildings.Add(new BuildSite
        {
            Id = rig.World.Buildings.NewId(new ZoneCoordinate(32, 32)), Record = Shed, Position = fartherMemberAt, Town = town.Number,
            Owner = Rig.PlayerFaction, Materials = [], Complete = true, Target = 1, Progress = 1,
        });
        ConstructionSystem.ReassessTown(rig.World, town);
        var fromCentre = new Vector2(outside.Position.X - town.Position.X, outside.Position.Z - town.Position.Z);
        Assert.True(fromCentre.Length() <= town.Radius);
        Assert.Equal(0, outside.Town);
        Assert.Equal(Hand.NoTown, outside.ForeignTown);
        Assert.True(outside.InNoTown);
    }

    /// <summary>
    /// A child of a placed townless building inherits its NO_TOWN association from the parent.
    /// </summary>
    [Fact]
    public void A_placed_child_inherits_its_townless_parent_association()
    {
        using var rig = new Rig();
        rig.Say(new PlaceBuildings([new PlannedBuilding(Shed, ShedAt + new Vector3(10000, 0, 0), Quaternion.Identity)]) { Tick = 0 });
        rig.World.RunTicks(2);
        var parent = rig.World.Buildings.All.Single();

        rig.Say(new PlaceBuildings([new PlannedBuilding(Shed, parent.Position + new Vector3(10, 0, 0), Quaternion.Identity,
            Parent: parent.Id)]) { Tick = 2 });
        rig.World.RunTicks(2);

        var child = rig.World.Buildings.All.Single(site => site.Id != parent.Id);
        Assert.Equal(0, child.Town);
        Assert.Equal(Hand.NoTown, child.ForeignTown);
        Assert.True(child.InNoTown);
    }

    /// <summary>
    /// A batch placement reassesses once, with the last placed building's town (<c>FUN_1404d72a0</c>, docs/game/buildings-production.md
    /// "Outposts"): a shed beside town A and one beside far town C, with A overlapping B, merge nothing, as only C's merge scan runs; a batch whose
    /// last shed is beside A merges A and B.
    /// </summary>
    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 2)]
    public void A_batch_runs_the_merge_scan_once_for_the_last_buildings_town(bool lastBesideA, int towns)
    {
        using var rig = new Rig();
        foreach (var x in new[] { 0f, 2000f, 30000f })
        {
            var town = rig.World.Buildings.AddTown(new Vector3(x, 300, 0), Rig.PlayerFaction);
            town.Override = 1500;
            var member = new BuildSite
            {
                Id = rig.World.Buildings.NewId(new ZoneCoordinate(32, 32)), Record = Hut, Position = new Vector3(x, 300, 0), Town = town.Number,
                Owner = Rig.PlayerFaction, Materials = [], Complete = true, Target = 1, Progress = 1,
            };
            rig.World.Buildings.Add(member);
        }

        float first = lastBesideA ? 30050 : 50, last = lastBesideA ? 50 : 30050;
        rig.Say(new PlaceBuildings([new PlannedBuilding(Shed, new Vector3(first, 300, 40), Quaternion.Identity),
            new PlannedBuilding(Shed, new Vector3(last, 300, 40), Quaternion.Identity)]) { Tick = 0 });
        rig.World.RunTicks(2);

        Assert.Equal(towns, rig.World.Buildings.Towns.Count);
    }

    // ------------------------------------------------------------------ walls

    /// <summary>
    /// A short piece laid at a wall's end attaches to it (<c>FUN_14029ac50</c>): a build order on the short builds the wall, and the wall's
    /// completion completes the short with nothing delivered to it. The link is not saved; reading the save attaches it again. A connector at a
    /// gate's start stays on its own (a gate is not a WallBuilding).
    /// </summary>
    [Fact]
    public void A_short_at_a_wall_end_is_built_by_its_wall_and_reattaches_after_a_save_while_a_gate_takes_no_connector()
    {
        const string playerFactionId = "204-gamedata.base";
        var wallAt = new Vector3(2000, 300, 3000);
        var gateAt = new Vector3(2600, 300, 3000);
        using var rig = new Rig();
        var builder = rig.Add(2000, 2980, Unit, (BuildingBuildData.BuildingMaterialsItem, 2));
        rig.Say(new PlaceBuildings([
            new PlannedBuilding(WallRecord, wallAt, Quaternion.Identity),
                    new PlannedBuilding(ShortRecord, wallAt + new Vector3(0, 0, 100), Quaternion.Identity),
            new PlannedBuilding(GateRecord, gateAt, Quaternion.Identity),
                    new PlannedBuilding(ConnectorRecord, gateAt, Quaternion.Identity)]) { Tick = 0 });
        rig.World.RunTick();
        var sites = rig.World.Buildings.All;
        var wall = sites.Single(s => s.Record == WallRecord);
        var piece = sites.Single(s => s.Record == ShortRecord);

        Assert.Equal(wall.Id, piece.WallParent);
        Assert.Null(sites.Single(s => s.Record == ConnectorRecord).WallParent);

        rig.Say(new BuildOrder([builder], piece.Id) { Tick = rig.World.Tick });
        for (int t = 0; t < 20000 && !wall.Complete; t++) rig.World.RunTick();

        Assert.True(wall.Complete);
        Assert.True(piece.Complete);
        Assert.Equal(piece.Target, piece.Progress);
        Assert.All(piece.Materials, m => Assert.Equal(0, m.Delivered));
        Assert.Equal(0, rig.Carried(builder, BuildingBuildData.BuildingMaterialsItem));

        var save = new SaveBuilder(1);
        save.AddFaction(playerFactionId, "Nameless", true, 1000, []);
        save.AddEmptyWorldState();
        BuildingSave.Write(save.Game, rig.World, playerFactionId, 5);
        string dir = Path.Combine(Path.GetTempPath(), "meitou-wall-" + Guid.NewGuid().ToString("N"));
        try
        {
            save.Game.Write(dir);
            using var back = new Rig();

            Assert.Equal(4, BuildingSave.Read(SaveGame.Load(dir), back.World, back.Db, playerFactionId, Rig.PlayerFaction));

            var read = back.World.Buildings.Find(piece.Id)!;

            Assert.Equal(wall.Id, read.WallParent);
            Assert.True(read.Complete);
            Assert.Null(back.World.Buildings.All.Single(s => s.Record == ConnectorRecord).WallParent);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    // ------------------------------------------------------------------ upgrades

    /// <summary>
    /// A finished gate upgraded in place (docs/game/buildings-production.md "Upgrades"): same id, the next record's name and materials with the 55
    /// delivered units carried over, unfinished with progress capped at 50. Downgrading the unfinished upgrade finishes the lower gate at once, its
    /// materials being all delivered. A storage building's upgrade takes what it still owes from its own inventory (5 of the 8), and its machine is
    /// made anew for the next record keeping the rest of the stock.
    /// </summary>
    [Fact]
    public void A_building_upgrades_in_place_taking_owed_materials_from_its_stock_and_a_downgrade_of_the_unfinished_upgrade_finishes_at_once()
    {
        using var rig = new Rig(production: true);
        rig.Say(new PlaceBuildings([new PlannedBuilding(GateMk1, HutAt, Quaternion.Identity)]) { Tick = 0 });
        rig.World.RunTick();
        var gate = Assert.Single(rig.World.Buildings.All);
        foreach (var m in gate.Materials) m.Delivered = m.Required;
        (gate.Progress, gate.Complete) = (gate.Target, true);

        rig.Say(new UpgradeSite(gate.Id) { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.Same(gate, Assert.Single(rig.World.Buildings.All));
        Assert.Equal((GateMk2, "Test Gate Mk2", 60f, false, ConstructionSystem.UpgradeProgressCap),
                (gate.Record, gate.Name, gate.Target, gate.Complete, gate.Progress));
        Assert.Equal(55, Assert.Single(gate.Materials).Delivered);
        Assert.True(gate.Upgrading);

        rig.Say(new DowngradeSite(gate.Id) { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.Equal((GateMk1, 55f, true, 55f, false), (gate.Record, gate.Target, gate.Complete, gate.Progress, gate.Upgrading));

        const string materials = BuildingBuildData.BuildingMaterialsItem;
        rig.Say(new PlaceBuildings([new PlannedBuilding(StoreMk1, ShedAt, Quaternion.Identity)]) { Tick = rig.World.Tick });
        rig.World.RunTick();
        var store = rig.World.Buildings.All.Single(s => s.Record == StoreMk1);
        foreach (var m in store.Materials) m.Delivered = m.Required;
        (store.Progress, store.Complete) = (store.Target, true);
        rig.World.RunTick();
        var stock = rig.World.Machines.Find(store.Id)!.Storage!;
        for (int i = 0; i < 5; i++) Assert.True(stock.Add(rig.Items.Create(materials, 1)!));

        Assert.True(stock.Add(rig.Items.Create(Plank, 1)!));

        rig.Say(new UpgradeSite(store.Id) { Tick = rig.World.Tick });
        rig.World.RunTicks(2);

        Assert.Equal((StoreMk2, 7f), (store.Record, Assert.Single(store.Materials).Delivered));

        var machine = rig.World.Machines.Find(store.Id)!;

        Assert.Equal(StoreMk2, machine.Data.Id);
        Assert.Equal(Plank, Assert.Single(machine.Storage!.Items).Record);
        Assert.Equal(1, rig.World.Machines.Count);
    }

    // ------------------------------------------------------------------ hauling over building

    /// <summary>
    /// A crate of Building Materials (<paramref name="stocked"/> units), a placed shed owing 4, and a builder beside the crate in a squad of its
    /// own (a character with no squad runs no chooser), <paramref name="away"/> further along X, with a "Hauling to" job on the crate when
    /// <paramref name="haul"/>, then the builder job.
    /// </summary>
    static (string Crate, BuildSite Shed, CharacterId Builder) HaulAndBuild(Rig rig, int stocked, bool haul, float away = 0)
    {
        var crateAt = new Vector3(1000, 300, 2000);
        string crate = SiteId(9, crateAt);
        rig.World.Buildings.Add(new BuildSite
        {
            Id = crate, Record = Crate, Position = crateAt, Owner = Rig.PlayerFaction, Materials = [], Complete = true, Target = 1, Progress = 1,
        });
        rig.Say(new PlaceBuildings([new PlannedBuilding(Shed, ShedAt, Quaternion.Identity)]) { Tick = rig.World.Tick });
        rig.World.RunTick();
        var stock = rig.World.Machines.Find(crate)!.Storage!;
        for (int i = 0; i < stocked; i++) Assert.True(stock.Add(rig.Items.Create(BuildingBuildData.BuildingMaterialsItem, 1)!));

        var builder = rig.Add(1000 + away, 2030, 60);
        var squad = new Meitou.Simulation.Factions.Squad { Id = rig.World.Squads.NextId(), TemplateId = "t", Faction = Rig.PlayerFaction };
        rig.World.Squads.Add(squad);
        squad.Members.Add(builder);
        squad.Leader = builder;
        rig.Cold(builder).SquadId = squad.Id;
        var shed = rig.World.Buildings.All.Single(s => s.Record == Shed);
        if (haul) rig.Say(new AddJob([builder], Meitou.Data.Gameplay.Ai.TaskType.OperateStorage, crate) { Tick = rig.World.Tick });
        return (crate, shed, builder);
    }

    /// <summary>
    /// Gives the builder its builder job on the shed, after any job <see cref="HaulAndBuild"/> gave.
    /// </summary>
    static void BuilderJob(Rig rig, CharacterId builder, BuildSite shed) =>
        rig.Say(new AddJob([builder], Meitou.Data.Gameplay.Ai.TaskType.Build, shed.Id) { Tick = rig.World.Tick });

    /// <summary>
    /// The units of <paramref name="record"/> in a storage's grid.
    /// </summary>
    static int Stored(Rig rig, string storage, string record) =>
        rig.World.Machines.Find(storage)!.Storage!.Items.Where(i => i.Record == record).Sum(i => i.Quantity);

    /// <summary>
    /// A builder whose "Hauling to" job on a Building Materials crate comes before its builder job (docs/game/buildings-production.md "Hauling",
    /// #1675): with <see cref="SimWorld.KeepMaterialsFix"/> it fetches the shed's 4 units from the crate and delivers them; off, the haul takes over
    /// once it carries them and puts them back, so the shed never gets one. Catches the haul counting what the build work fetched for its site.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_haul_job_above_the_builder_job_leaves_what_the_builder_fetched_with_the_fix(bool fix)
    {
        using var rig = new Rig(production: true);
        rig.World.KeepMaterialsFix = fix;
        var (_, site, builder) = HaulAndBuild(rig, stocked: 4, haul: true);
        BuilderJob(rig, builder, site);
        for (int t = 0; t < 4000 && site.Materials[0].Delivered < 4; t++) rig.World.RunTick();

        Assert.Equal(fix ? 4 : 0, site.Materials[0].Delivered);
    }

    /// <summary>
    /// A builder walking back with a Building Materials unit the shed no longer owes (another builder brought the rest), with a "Hauling to" job
    /// on the crate above its builder job: it keeps the unit while it helps build the shed, and once the shed is done the haul puts it away. Catches
    /// the haul taking it back as soon as the site stopped owing it, sending the builder off before the building is up.
    /// </summary>
    [Fact]
    public void A_builder_keeps_a_material_no_longer_owed_until_the_building_is_done_then_hauls_it()
    {
        const string materials = BuildingBuildData.BuildingMaterialsItem;
        using var rig = new Rig(production: true);
        var (crate, site, builder) = HaulAndBuild(rig, stocked: 1, haul: true);
        BuilderJob(rig, builder, site);
        for (int t = 0; t < 2000 && rig.Carried(builder, materials) == 0; t++) rig.World.RunTick();

        // On its way back with the unit, another builder delivers the rest.
        Assert.Equal(1, rig.Carried(builder, materials));
        site.Materials[0].Delivered = site.Materials[0].Required;
        bool keptWhileBuilding = true;
        for (int t = 0; t < 6000 && !site.Complete; t++)
        {
            rig.World.RunTick();
            keptWhileBuilding &= site.Complete || rig.Carried(builder, materials) == 1;
        }
        for (int t = 0; t < 3000 && Stored(rig, crate, materials) == 0; t++) rig.World.RunTick();

        Assert.True(site.Complete);
        Assert.True(keptWhileBuilding);
        Assert.Equal((0, 1), (rig.Carried(builder, materials), Stored(rig, crate, materials)));
    }

    /// <summary>
    /// A builder whose inventory has no room for a Building Materials unit (one cell, a plank in it) on its builder job: with the squad's Ditch
    /// items on and the crate within <see cref="Meitou.Simulation.Production.ProductionSystem.MakeRoomRange"/> its builder job ditches the plank
    /// into the crate, then fetches and delivers the shed's 4 units; with Ditch items off it never builds, and with the crate 1300 away the idle
    /// ditch (242) takes the plank first. It never walks for a unit it has no room for (state 82, docs/game/buildings-production.md "Material
    /// delivery"). Catches the builder walking to the storage, taking nothing and starting over, and the builder job's own ditch going to a far
    /// storage.
    /// </summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 1300)]
    public void A_builder_with_no_room_ditches_resources_or_passes_the_builder_job_over(bool ditch, float away)
    {
        using var rig = new Rig(production: true);
        rig.World.Player.SquadAi = ditch ? Meitou.Simulation.Player.SquadAi.Ditch : Meitou.Simulation.Player.SquadAi.None;
        var (crate, site, builder) = HaulAndBuild(rig, stocked: 4, haul: false, away);
        var cold = rig.Cold(builder);
        cold.Inventory = new Inventory(1, 1);
        Assert.True(cold.Inventory.Add(rig.Items.Create(Plank, 1)!));

        BuilderJob(rig, builder, site);
        bool fetchedFull = false, jobDitched = false;
        for (int t = 0; t < 6000 && site.Materials[0].Delivered < 4; t++)
        {
            rig.World.RunTick();
            bool fetching = rig.World.Characters.Next[builder.Slot].Task == (byte)CharacterTask.FetchMaterials;
            fetchedFull |= fetching && rig.Carried(builder, Plank) > 0;
            jobDitched |= cold.Running is { Row: Meitou.Data.Gameplay.Ai.TaskType.DitchAllResources, Implicit: false };
        }

        // A far crate: the builder job is passed over, and the idle ditch (242, the game's own range) heads there (once within reach, the
        // builder job may take the trip over).
        Assert.Equal(ditch ? (4f, 1) : (0f, 0), (site.Materials[0].Delivered, Stored(rig, crate, Plank)));
        if (away == 0) Assert.Equal(ditch, jobDitched);
        Assert.False(fetchedFull);
    }
}

/// <summary>
/// The build data over the installed game's records: the build window's estimated hours and the new game's research. Skipped without the game.
/// </summary>
[Slow]
public class ConstructionInstallTests(ITestOutputHelper output)
{
    [Fact]
    public void Base_game_buildings_give_the_documented_build_hours_and_a_new_game_unlocks_the_default_start_buildings()
    {
        Assert.SkipWhen(InstallData.BaseGame is null, "Kenshi install not found");

        var db = InstallData.BaseGame!;
        var constants = GameConstants.FromDatabase(db);

        Assert.Equal(6f, constants.BuildSpeed);   // CONSTANTS build speed, Verified in the base game

        // hours = materials / (build speed mult x 6 x option 1), the materials the sum of the `construction` first values, else `build materials`.
        var all = BuildingBuildData.LoadAll(db);

        Assert.True(all.Count > 500);

        foreach (var b in all)
        {
            var record = db.Find(b.Id)!;
            var list = record.GetReferences("construction");
            float materials = list.Count > 0 ? list.Sum(r => r.Values.Value0) : record.GetInt("build materials");
            float mult = record.GetFloat("build speed mult", 1);
            if (materials <= 0 || mult <= 0) continue;

            Assert.Equal(materials / (mult * 6), b.EstimatedHours(constants.BuildSpeed), 4);
        }

        // A few known ones, worked out by hand from their records.
        var byName = all.GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First());
        foreach (var (name, hours) in new (string, float)[] { ("Harpoon Turret", 13 / 6f), ("Small Generator", 8 / 9f), ("Hemp Farm L", 30 / 120f),
                ("Well", 5 / 12f) })
        {
            output.WriteLine($"{name}: {byName[name].EstimatedHours(constants.BuildSpeed):F4} h");

            Assert.Equal(hours, byName[name].EstimatedHours(constants.BuildSpeed), 3);
        }

        // The Wanderer start has no research of its own; the default start research unlocks the first buildings (Small Shack, Campfire, Well...).
        var wanderer = NewGameStart.Find(NewGameStart.LoadAll(db), NewGameStart.DefaultName)!;
        var start = ResearchGate.StartResearch(db, wanderer);

        Assert.Equal([ResearchGate.DefaultStartId], start);

        var unlocked = ResearchGate.Unlocked(db, start);
        output.WriteLine("unlocked at the start: " + string.Join(", ", unlocked.Select(id => db.Find(id)!.Name).Order()));

        Assert.Equal(11, unlocked.Count);
        Assert.Contains(byName["Campfire"].Id, unlocked);
    }
}
