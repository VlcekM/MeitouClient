using System.Numerics;
using System.Text.Json;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ogre;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Towns;
using Meitou.Tests.Combat;
using Meitou.Tests.Navigation;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Production (docs/simulation.md "Production", docs/game/buildings-production.md "Production", "Farming", "Research"): wells, farms, research
/// benches.
/// </summary>
public class ProductionTests
{
    const string Water = "50-t", Crop = "51-t", Book = "52-t", Gadget = "53-t", Well = "60-t", Farm = "61-t", Bench = "62-t", Workshop = "63-t",
        Study = "70-t", Fuel = "54-t", Generator = "64-t", Battery = "65-t", Lamp = "66-t", BigLamp = "67-t", PoweredWorkshop = "68-t",
        Tank = "69-t", Mill = "90-t", Bin = "91-t", Tinkering = "71-t", GadgetChest = "72-t", Bindings = "55-t", Lantern = "56-t",
        ElectricalComponents = "57-t", ClothingBench = "58-t";
    /// <summary>
    /// The stat that gives skill factor 1: lerp(0.5, 1.4, x/100) = 1.
    /// </summary>
    const float Unit = 100 / 1.8f;
    const int PlayerFaction = 2;
    static readonly GameConstants Constants = BaseGame with { ProductionSpeed = 2, ResearchRate = 0.3f };
    static readonly Vector3 At = new(1000, 300, 2000);

    #region Test setup

    static FcsRecord Rec(string id, FcsRecordType type, string name) => new() { StringId = id, Flags = 0x10, Name = name, RecordType = type };

    /// <summary>
    /// A well (0.1 water per second at skill 1), an indoor farm (4 plants, 1 h to grow, 2 crops each at farming 33.3, 1 water per game hour) and a
    /// level 1 research bench with a 4 x 4 grid, one research of 0.3 h costing 2 books, and a workshop crafting a gadget of 1 crop in 1 h (its
    /// section consumes water until a craft rebinds it; the output holds 3); a generator (20 power, 0.01 x P fuel a second at full load), a battery
    /// (rate 10, store 30 s), lamps drawing 4 and 8 and the workshop drawing 5; a 2 x 2 tank storing only water, its stacks x 10.
    /// </summary>
    static GameDatabase Database()
    {
        var file = new FcsFile();
        file.Records.AddRange([Item(Water, "Water"), Item(Crop, "Crop"), Item(Book, "Book"), WellFunction(), FarmFunction(), BenchFunction(),
            FarmData(), Building(Well, "Test Well", "80-t"), FarmBuilding(), BenchBuilding(), StudyResearch(), TinkeringResearch(), GadgetItem(), WorkshopFunction(),
            Building(Workshop, "Test Workshop", "84-t"), Item(Fuel, "Fuel"), GeneratorFunction(), Function("86-t", MachineData.BatteryFunction, 0),
            Function("87-t", 15, 0), Powered(Building(Generator, "Test Generator", "85-t"), 20),
            Powered(Building(Battery, "Test Battery", "86-t"), 10, 30), Powered(Building(Lamp, "Lamp", "87-t"), -4),
            Powered(Building(BigLamp, "Big Lamp", "87-t"), -8), Powered(Building(PoweredWorkshop, "Powered Workshop", "84-t"), -5),
            Function("88-t", MachineData.ResourceStorageFunction, 0), TankBuilding(), GadgetChestBuilding()]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    /// <summary>
    /// A stackable item of 1 kg.
    /// </summary>
    static FcsRecord Item(string id, string name)
    {
        var r = Rec(id, FcsRecordType.Item, name);
        r.Floats["weight kg"] = 1;
        r.Ints["stackable"] = 100;
        return r;
    }

    /// <summary>
    /// A building functionality record of the given function, run with <paramref name="stat"/>.
    /// </summary>
    static FcsRecord Function(string id, int function, int stat)
    {
        var r = Rec(id, FcsRecordType.BuildingFunctionality, id);
        r.Ints["function"] = function;
        r.Ints["stat used"] = stat;
        return r;
    }

    /// <summary>
    /// A building with the functionality <paramref name="function"/>.
    /// </summary>
    static FcsRecord Building(string id, string name, string function)
    {
        var r = Rec(id, FcsRecordType.Building, name);
        r.References["functionality"] = [new FcsReference(function, 0, 0, 0)];
        return r;
    }

    /// <summary>
    /// <paramref name="building"/> with a power output (negative: a draw) and a battery capacity.
    /// </summary>
    static FcsRecord Powered(FcsRecord building, int output, int capacity = 0)
    {
        building.Ints["power output"] = output;
        building.Ints["power capacity"] = capacity;
        return building;
    }

    /// <summary>
    /// The well's functionality: 0.1 water per second at skill 1, from labouring.
    /// </summary>
    static FcsRecord WellFunction()
    {
        var wellFn = Function("80-t", MachineData.MineFunction, (int)StatsEnumerated.Labouring);
        wellFn.Floats["production mult"] = 0.05f;
        wellFn.References["produces"] = [new FcsReference(Water, 10, 0, 0)];
        return wellFn;
    }

    /// <summary>
    /// The farm's functionality: two farmers on the ground resource, water in, crops out.
    /// </summary>
    static FcsRecord FarmFunction()
    {
        var farmFn = Function("81-t", MachineData.MineFunction, (int)StatsEnumerated.Farming);
        farmFn.Ints["world resource mining"] = MachineData.GroundResource;
        farmFn.Ints["max operators"] = 2;
        farmFn.References["consumes"] = [new FcsReference(Water, 10, 0, 0)];
        farmFn.References["produces"] = [new FcsReference(Crop, 20, 0, 0)];
        return farmFn;
    }

    /// <summary>
    /// The research bench's functionality: tech level 1, from science.
    /// </summary>
    static FcsRecord BenchFunction()
    {
        var benchFn = Function("82-t", MachineData.ResearchFunction, (int)StatsEnumerated.Science);
        benchFn.Ints["tech level"] = 1;
        return benchFn;
    }

    /// <summary>
    /// The farm's crop: 4 plants, 1 h to grow, 2 crops each.
    /// </summary>
    static FcsRecord FarmData()
    {
        var farmData = Rec("83-t", FcsRecordType.FarmData, "Test Crop");
        farmData.Ints["amount"] = 4;

        // An indoor crop (fertility effect 0) whose minimum fertility the bare test ground (0) clears, as the shipped indoor farms' -1.
        farmData.Floats["minimum fertility"] = -1;
        foreach (var (key, value) in new[] { ("growth time", 1f), ("harvest time", 48f), ("death time", 8f), ("consumption rate", 24f),
                ("harvest rate", 256f), ("clear rate", 500f), ("output per plant", 2f), ("green", 1f) })
            farmData.Floats[key] = value;
        return farmData;
    }

    /// <summary>
    /// The indoor farm, growing <see cref="FarmData"/>.
    /// </summary>
    static FcsRecord FarmBuilding()
    {
        var farm = Building(Farm, "Test Farm", "81-t");
        farm.References["farm data"] = [new FcsReference("83-t", 0, 0, 0)];
        return farm;
    }

    /// <summary>
    /// The research bench, with a 4 x 4 inventory grid.
    /// </summary>
    static FcsRecord BenchBuilding()
    {
        var bench = Building(Bench, "Test Bench", "82-t");
        bench.Bools["has inventory"] = true;
        bench.Ints["storage size width"] = 4;
        bench.Ints["storage size height"] = 4;
        return bench;
    }

    /// <summary>
    /// The level 1 research of 0.3 h, costing 2 books.
    /// </summary>
    static FcsRecord StudyResearch()
    {
        var study = Rec(Study, FcsRecordType.Research, "Test Study");
        study.Ints["level"] = 1;
        study.Ints["time"] = 1;
        study.References["cost"] = [new FcsReference(Book, 2, 0, 0)];
        return study;
    }

    /// <summary>
    /// The research that enables the gadget, finished from the start (a bench makes only what a finished research enabled).
    /// </summary>
    static FcsRecord TinkeringResearch()
    {
        var tinkering = Rec(Tinkering, FcsRecordType.Research, "Test Tinkering");
        tinkering.Ints["level"] = 1;
        tinkering.References["enable item"] = [new FcsReference(Gadget, 0, 0, 0)];
        return tinkering;
    }

    /// <summary>
    /// A bench whose only <c>consumes</c> is Fabrics, crafting a two-ingredient lantern and an ingredient-less armour (20 chest coverage, so 30
    /// total coverage; <c>fabrics amount</c> 0.2); the research unlocks both crafts.
    /// </summary>
    static GameDatabase ClothingBenchDatabase()
    {
        var function = Function("59-t", CraftBench.CraftingFunction, (int)StatsEnumerated.Engineering);
        function.References["armour crafts"] = [new FcsReference(Bindings, 1, 0, 0)];
        function.References["item crafts"] = [new FcsReference(Lantern, 1, 0, 0)];
        function.References["consumes"] = [new FcsReference(CraftBench.Fabrics, 10, 100, 0)];
        var bindings = Rec(Bindings, FcsRecordType.Armour, "Test Bindings");
        bindings.References["part coverage"] = [new FcsReference("101-gamedata.quack", 20, 0, 0)];
        bindings.Floats["fabrics amount"] = 0.2f;
        var lantern = Item(Lantern, "Lantern");
        lantern.Ints["production time"] = 1;
        lantern.References["ingredients"] = [new FcsReference(CraftBench.Fabrics, 100, 0, 0),
            new FcsReference(ElectricalComponents, 34, 0, 0)];
        var research = Rec(Tinkering, FcsRecordType.Research, "Test Tinkering");
        research.Ints["level"] = 1;
        research.References["enable armour"] = [new FcsReference(Bindings, 0, 0, 0)];
        research.References["enable item"] = [new FcsReference(Lantern, 0, 0, 0)];
        var file = new FcsFile();
        file.Records.AddRange([Item(CraftBench.Fabrics, "Fabrics"), Item(ElectricalComponents, "Electrical Components"), bindings, lantern,
            function, Building(ClothingBench, "Test Clothing Bench", "59-t"), research]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    /// <summary>
    /// The gadget: 1 crop, crafted in 1 h.
    /// </summary>
    static FcsRecord GadgetItem()
    {
        var gadget = Item(Gadget, "Gadget");
        gadget.Ints["production time"] = 1;
        gadget.References["ingredients"] = [new FcsReference(Crop, 100, 0, 0)];
        return gadget;
    }

    /// <summary>
    /// The workshop's functionality: crafts the gadget (the output holds 3), its section consuming water until a craft rebinds it.
    /// </summary>
    static FcsRecord WorkshopFunction()
    {
        var workshopFn = Function("84-t", CraftBench.CraftingFunction, (int)StatsEnumerated.Engineering);
        workshopFn.References["item crafts"] = [new FcsReference(Gadget, 3, 0, 0)];
        workshopFn.References["consumes"] = [new FcsReference(Water, 5, 100, 0)];
        return workshopFn;
    }

    /// <summary>
    /// The generator's functionality: 0.01 x P fuel a second at full load.
    /// </summary>
    static FcsRecord GeneratorFunction()
    {
        var generatorFn = Function("85-t", MachineData.GeneratorFunction, 0);
        generatorFn.Floats["production mult"] = 0.01f;
        generatorFn.References["consumes"] = [new FcsReference(Fuel, 10, 100, 0)];
        return generatorFn;
    }

    /// <summary>
    /// The 2 x 2 tank storing only water, its stacks x 10.
    /// </summary>
    static FcsRecord TankBuilding()
    {
        var tank = Building(Tank, "Test Tank", "88-t");
        tank.Bools["has inventory"] = true;
        tank.Ints["storage size width"] = 2;
        tank.Ints["storage size height"] = 2;
        tank.Floats["stackable bonus mult"] = 10;
        tank.References["limit inventory"] = [new FcsReference(Water, 0, 0, 0)];
        return tank;
    }

    /// <summary>
    /// A 1 x 1 chest storing only gadgets, 10 of them.
    /// </summary>
    static FcsRecord GadgetChestBuilding()
    {
        var chest = Building(GadgetChest, "Test Gadget Chest", "88-t");
        chest.Bools["has inventory"] = true;
        chest.Ints["storage size width"] = 1;
        chest.Ints["storage size height"] = 1;
        chest.Floats["stackable bonus mult"] = 10;
        chest.References["limit inventory"] = [new FcsReference(Gadget, 0, 0, 0)];
        return chest;
    }

    sealed class Rig : IDisposable
    {
        public SimWorld World { get; }
        public ItemFactory Items { get; }
        public ProductionSystem Production { get; }
        public List<string> Sites { get; } = [];

        /// <summary>
        /// The id of the workers' squad (<see cref="PlayerSquad"/>), -1 before the first worker.
        /// </summary>
        int _squad = -1;

        /// <summary>
        /// Creates machines on town 1 so power fixtures use a shared grid; town 0 models furniture without a player outpost.
        /// </summary>
        public Rig(GameDatabase db, GameConstants constants, string[] records, int threads = 1, bool snapshots = false, int town = 1,
            PopulationData? population = null, float spacing = 30, ITickSystem[]? extra = null, IWalkability? walk = null, IResourceNodes? nodes = null)
        {
            Items = new ItemFactory(db, constants);
            walk ??= new OpenGroundWalkability(SyntheticTown.Ground);
            Production = new ProductionSystem(db, constants, BodyOptions.Default, Items, null, nodes: nodes);
            List<ITickSystem> systems = [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), Production];
            if (population is not null) systems.Add(new PopulationSystem(population));
            systems.AddRange(extra ?? []);
            World = new SimWorld(new WorldSettings { Seed = 5, Threads = threads, PublishSnapshots = snapshots, MinPartitionSize = 1 }, walk,
                systems);
            World.Player.Faction = PlayerFaction;
            World.Research.Set(db, [Tinkering]);
            for (int i = 0; i < records.Length; i++)
            {
                // 30 apart: a character at one building is within the trading range (40) of the next.
                var p = At + new Vector3(i * spacing, 0, 0);
                string id = World.Buildings.NewId(WorldLayout.ZoneOf(p.X, p.Z));
                World.Buildings.Add(new BuildSite { Id = id, Record = records[i], Position = p, Owner = PlayerFaction, Town = town, Materials = [], Complete = true });
                Sites.Add(id);
            }
        }

        /// <summary>
        /// A player character beside site <paramref name="site"/> with one stat and what it carries (one stack each).
        /// </summary>
        public CharacterId Add(int site, StatsEnumerated stat, float level, params (string Item, int Count)[] carried) => Add(site, Vector3.Zero,
                stat, level, carried);

        /// <summary>
        /// A worker <paramref name="offset"/> further from the building than the usual 10.
        /// </summary>
        public CharacterId Add(int site, Vector3 offset, StatsEnumerated stat, float level, params (string Item, int Count)[] carried)
        {
            var p = World.Buildings.Find(Sites[site])!.Position + new Vector3(0, 0, 10) + offset;
            return AddAt(p, "worker" + site, stat, level, carried);
        }

        /// <summary>
        /// A player worker at a world position, including one away from any constructed site.
        /// </summary>
        public CharacterId AddAt(Vector3 p, string name, StatsEnumerated stat, float level, params (string Item, int Count)[] carried)
        {
            var inventory = new Inventory();
            foreach (var (item, count) in carried) inventory.Add(Items.Create(item, count)!);
            var stats = new CharacterStats();
            stats[stat] = level;
            var cold = new CharacterCold { Name = name, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = inventory, IsPlayer = true, Faction = PlayerFaction };

            // A character with no squad runs no chooser, so it would take no job or order (OrderStep.Runs).
            var squad = PlayerSquad();
            cold.SquadId = squad.Id;
            var hot = new CharacterHot { Position = p, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle };
            var id = World.Characters.Spawn(hot, cold, 0);
            squad.Members.Add(id);
            if (squad.Leader.IsNone) squad.Leader = id;
            return id;
        }

        /// <summary>
        /// The workers' squad, of the player's faction, made with the first worker.
        /// </summary>
        Squad PlayerSquad()
        {
            if (World.Squads.Find(_squad) is { } squad) return squad;

            squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = PlayerFaction };
            World.Squads.Add(squad);
            _squad = squad.Id;
            return squad;
        }

        public Inventory Carried(CharacterId id) => World.Characters.Cold(id.Slot)!.Inventory!;
        public int Count(CharacterId id, string item) => Carried(id).All().Where(i => i.Record == item).Sum(i => i.Quantity);

        /// <summary>
        /// Puts the character's first stack of <paramref name="item"/> into slot <paramref name="slot"/> of a site.
        /// </summary>
        public void Put(CharacterId who, string item, int site, int slot, int x = 0, int y = 0)
        {
            var all = Carried(who).All().ToList();
            int index = all.FindIndex(i => i.Record == item);
            var it = all[index];
            World.Commands.Enqueue(new PutInMachine(who, new InventoryItemToken(index, it.Record, it.Section, it.X, it.Y, it.Quantity, it.Quality),
                    Sites[site], slot, x, y) { Tick = World.Tick });
        }

        public Machine Machine(int site) => World.Machines.Find(Sites[site])!;
        public void Dispose() => World.Dispose();
    }

    // ------------------------------------------------------------------ determinism

    /// <summary>
    /// A well, a farm and a powered workshop are worked, water goes into the farm, books into the bench and crops into the workshop, the study and
    /// three gadgets are queued, a fuelled generator powers the workshop and charges a battery, the labourer hauls the well's water to a tank; hashes
    /// at six checkpoints, pinned in <see cref="GoldenHashTests"/>.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        using var rig = new Rig(Database(), Constants, [Well, Farm, Bench, PoweredWorkshop, Generator, Battery, Tank], threads);
        var labourer = rig.Add(0, StatsEnumerated.Labouring, Unit);
        var farmer = rig.Add(1, StatsEnumerated.Farming, 100 / 3f, (Water, 5));
        var scientist = rig.Add(2, StatsEnumerated.Science, Unit, (Book, 3));
        var crafter = rig.Add(3, StatsEnumerated.Engineering, Unit, (Crop, 5));
        rig.World.RunTick();
        rig.Production.Ensure(rig.World, rig.World.Buildings.Find(rig.Sites[4])!)!.Inputs[0].Count = 10;
        rig.World.Commands.Enqueue(new OperateOrder([labourer], rig.Sites[0]) { Tick = 2 });
        rig.World.Commands.Enqueue(new OperateOrder([farmer], rig.Sites[1]) { Tick = 2 });
        rig.World.Commands.Enqueue(new OperateOrder([scientist], rig.Sites[2]) { Tick = 2 });
        rig.World.Commands.Enqueue(new QueueCraft(rig.Sites[3], Gadget, 3) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new OperateOrder([crafter], rig.Sites[3]) { Tick = 2 });
        rig.Put(farmer, Water, 1, 0);
        rig.Put(scientist, Book, 2, -1);
        rig.Put(crafter, Crop, 3, 0);
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new QueueResearch(Study) { Tick = rig.World.Tick });
        var hashes = new List<ulong>();
        foreach (int target in new[] { 5, 60, 600, 1500, 3000, 5000 })
        {
            rig.World.RunTicks(target - (int)rig.World.Tick);
            hashes.Add(rig.World.StateHash());
        }
        var seen = (Water: rig.Machine(0).Output!.Count, Crops: rig.Machine(1).Output!.Count, Studied: rig.World.Research.IsDone(Study),
            Gadgets: rig.Machine(3).Craft!.Done.Sum(i => i.Quantity), rig.Machine(5).Charge,
                    Stored: rig.Machine(6).Storage!.Items.Sum(i => i.Quantity));

        Assert.True(seen.Water > 0 && seen.Crops > 0 && seen.Studied && seen.Gadgets == 3 && seen.Charge > 0 && seen.Stored > 0, $"{seen}");

        return hashes;
    }

    #endregion
    #region Machines and crafting

    // ------------------------------------------------------------------ items and research costs

    /// <summary>
    /// A building's grid takes a bag holding items as well as an empty one: the original refuses a full bag only into a CONTAINER's inventory.
    /// </summary>
    [Fact]
    public void A_building_grid_takes_a_bag_holding_items_and_an_empty_one()
    {
        using var rig = new Rig(Database(), Constants, [Well, Farm, Bench]);
        var worker = rig.Add(2, StatsEnumerated.Science, Unit);
        var carried = rig.Carried(worker);
        var full = new Inventory(2, 2);
        full.Add(rig.Items.Create(Book, 1)!);
        carried.Items.Add(new ItemInstance { Record = "full-bag", Section = "main", X = 0, Y = 0, Contents = full });
        carried.Items.Add(new ItemInstance { Record = "empty-bag", Section = "main", X = 2, Y = 0, Contents = new Inventory(2, 2) });
        rig.World.RunTick();
        rig.World.TakeMessages();

        rig.Put(worker, "full-bag", 2, -1);
        rig.Put(worker, "empty-bag", 2, -1, x: 1);
        rig.World.RunTick();

        var stored = rig.Machine(2).Storage!.Items.Select(i => i.Record).Order().ToList();
        Assert.Equal(["empty-bag", "full-bag"], stored);
        Assert.Single(rig.Machine(2).Storage!.Items, i => i.Record == "full-bag").Contents!.Items.Single();
        Assert.DoesNotContain(rig.World.TakeMessages(), m => m == "Container cannot be placed here unless it is empty.");
    }

    /// <summary>
    /// An input takes only up to its capacity, the output comes back into the character's inventory, the study's books are paid from the bench once
    /// (cancelling and queueing again costs nothing) and it completes after hours x G/24 seconds at rate 1; the save keys hold it.
    /// </summary>
    [Fact]
    public void Inputs_clamp_to_capacity_outputs_are_taken_and_a_research_is_paid_once()
    {
        var db = Database();
        using var rig = new Rig(db, Constants, [Well, Farm, Bench]);
        var worker = rig.Add(1, StatsEnumerated.Science, Unit, (Water, 15), (Book, 4));
        rig.World.RunTick();
        rig.Put(worker, Water, 1, 0);
        rig.World.RunTick();

        Assert.Equal(10, rig.Machine(1).Inputs[0].Count + (int)MathF.Ceiling(rig.Machine(1).Inputs[0].Level));
        Assert.Equal(5, rig.Count(worker, Water));

        rig.Machine(0).Output!.Count = 3;
        rig.World.Commands.Enqueue(new TakeFromMachine(worker, rig.Sites[0], -2) { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.Equal(0, rig.Machine(0).Output!.Count);
        Assert.Equal(8, rig.Count(worker, Water));

        rig.Put(worker, Book, 2, -1);
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new QueueResearch(Study) { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.Equal(2, rig.Machine(2).Storage!.Items.Sum(i => i.Quantity));

        rig.World.Commands.Enqueue(new CancelResearch(Study) { Tick = rig.World.Tick });
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new QueueResearch(Study) { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.Equal(2, rig.Machine(2).Storage!.Items.Sum(i => i.Quantity));
        Assert.Contains(Study, rig.World.Research.Paid);

        // The worker, science at skill factor 1, operates the level 1 bench (output rate 1): 0.3 h = 0.3 x G/24 s.
        rig.World.Commands.Enqueue(new OperateOrder([worker], rig.Sites[2]) { Tick = rig.World.Tick });
        long started = rig.World.Tick;
        for (int t = 0; t < 4000 && !rig.World.Research.IsDone(Study); t++) rig.World.RunTick();
        float seconds = (rig.World.Tick - started) * rig.World.TickSeconds;

        Assert.True(rig.World.Research.IsDone(Study));
        Assert.InRange(seconds, 0.3f * MachineData.DaySeconds / 24, 0.3f * MachineData.DaySeconds / 24 * 1.15f);
        Assert.Contains(rig.World.TakeMessages(), m => m == "Research complete: Test Study");
    }

    /// <summary>
    /// A bench with a Fabrics-only <c>consumes</c> and a two-ingredient lantern has two physical input sections, but an ingredient-less armour draws
    /// only the bench's raw Fabrics at its coverage; binding leaves section 2 idle, while the lantern still draws both. Catches passing
    /// <see cref="MachineData.Inputs"/> instead of <see cref="MachineData.CraftConsumes"/> into <see cref="CraftBench.Recipe"/>.
    /// </summary>
    [Fact]
    public void Bench_sections_added_for_one_recipe_do_not_become_ingredients_of_another()
    {
        using var rig = new Rig(ClothingBenchDatabase(), Constants, [ClothingBench]);
        rig.World.RunTick();
        var machine = rig.Machine(0);

        Assert.Equal([CraftBench.Fabrics, ElectricalComponents], machine.Data.Inputs.Select(i => i.Item));
        Assert.Equal(CraftBench.Fabrics, Assert.Single(machine.Data.CraftConsumes).Item);

        var options = rig.Production.CraftOptions(rig.World, rig.Sites[0]);
        var bindings = options.Single(o => o.Key == Bindings);
        var ingredient = Assert.Single(bindings.Inputs);
        Assert.Equal("Fabrics", ingredient.Name);
        Assert.Equal(0.06f, ingredient.PerItem, 4);

        var lantern = options.Single(o => o.Key == Lantern);
        Assert.Equal(["Fabrics", "Electrical Components"], lantern.Inputs.Select(i => i.Name));
        Assert.Equal(1f, lantern.Inputs[0].PerItem, 4);
        Assert.Equal(0.34f, lantern.Inputs[1].PerItem, 4);

        rig.World.Commands.Enqueue(new QueueCraft(rig.Sites[0], Bindings) { Tick = rig.World.Tick });
        rig.World.RunTick();

        var first = machine.Inputs[0];
        var second = machine.Inputs[1];
        Assert.Equal((CraftBench.Fabrics, false), (first.Item, first.Idle));
        Assert.Equal(0.06f, first.Rate, 4);
        Assert.True(second.Idle);
        Assert.Equal(0f, second.Rate);
    }

    /// <summary>
    /// Queueing a gadget rebinds the workshop's water section to crops (the water stays as a leftover the operator takes); two gadgets draw 2 crops
    /// and wait in the output until taken; a half-made third and the rebound section survive a save round-trip (docs/game/buildings-production.md "Crafting").
    /// </summary>
    [Fact]
    public void A_craft_rebinds_its_section_draws_ingredients_waits_to_be_taken_and_saves()
    {
        const string playerFactionId = "204-gamedata.base";
        var db = Database();
        using var rig = new Rig(db, Constants, [Workshop]);
        var worker = rig.Add(0, StatsEnumerated.Engineering, Unit, (Water, 2), (Crop, 5));
        rig.World.RunTick();
        rig.Put(worker, Water, 0, 0);
        rig.World.RunTick();

        Assert.Equal((Water, 2), (rig.Machine(0).Inputs[0].Item, rig.Machine(0).Inputs[0].Count));

        rig.World.Commands.Enqueue(new QueueCraft(rig.Sites[0], Gadget, 2) { Tick = rig.World.Tick });
        rig.World.RunTick();
        var section = rig.Machine(0).Inputs[0];

        Assert.Equal((Crop, 0, 1f), (section.Item, section.Count, section.Rate));
        Assert.Equal([(Water, 2)], section.Strays.Select(s => (s.Item, s.Count)));
        Assert.DoesNotContain(rig.World.GroundItems.All, g => g.Item.Record == Water);

        rig.Put(worker, Crop, 0, 0);
        rig.World.Commands.Enqueue(new OperateOrder([worker], rig.Sites[0]) { Tick = rig.World.Tick });
        var craft = rig.Machine(0).Craft!;
        for (int t = 0; t < 4000 && craft.Queue.Count > 0; t++) rig.World.RunTick();

        Assert.Empty(craft.Queue);
        Assert.Equal(2, craft.Done.Sum(i => i.Quantity));
        Assert.Equal(3, section.Count + section.Level, 0.01f);
        Assert.Empty(section.Strays);
        Assert.Equal(2, rig.Count(worker, Water));

        rig.World.Commands.Enqueue(new TakeFromMachine(worker, rig.Sites[0], -2) { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.Empty(craft.Done);
        Assert.Equal(2, rig.Count(worker, Gadget));

        rig.World.Commands.Enqueue(new QueueCraft(rig.Sites[0], Gadget) { Tick = rig.World.Tick });
        for (int t = 0; t < 4000 && (craft.Queue.Count == 0 || craft.Queue[0].Progress < 0.3f); t++) rig.World.RunTick();
        var job = Assert.Single(craft.Queue);

        var builder = new Meitou.Data.Save.SaveBuilder(1);
        builder.AddFaction(playerFactionId, "Nameless", true, 1000, []);
        builder.AddEmptyWorldState();
        Meitou.Simulation.Saving.BuildingSave.Write(builder.Game, rig.World, playerFactionId, 5);
        Meitou.Simulation.Saving.MachineSave.Write(builder.Game, rig.World);
        string dir = Path.Combine(Path.GetTempPath(), "meitou-craft-" + Guid.NewGuid().ToString("N"));
        try
        {
            builder.Game.Write(dir);
            var save = Data.Save.SaveGame.Load(dir);
            using var back = new Rig(db, Constants, []);
            Meitou.Simulation.Saving.BuildingSave.Read(save, back.World, db, playerFactionId, PlayerFaction);
            Meitou.Simulation.Saving.MachineSave.Read(save, back.World, back.Production, back.Items);
            var read = back.World.Machines.Find(rig.Sites[0])!;
            var again = Assert.Single(read.Craft!.Queue);

            Assert.Equal((job.Option.Key, job.Progress, job.Critical), (again.Option.Key, again.Progress, again.Critical));
            Assert.Equal((section.Item, section.Count, section.Level, section.Rate),
                    (read.Inputs[0].Item, read.Inputs[0].Count, read.Inputs[0].Level, read.Inputs[0].Rate));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Marks each finished item with its batch before the workshop stacks it.
    /// </summary>
    sealed class BatchTags(Queue<string> batches) : IItemCreatedObserver
    {
        /// <summary>
        /// Only crafting consumes a batch tag.
        /// </summary>
        public void Created(SimWorld world, in ItemCreated item)
        {
            if (item.Kind == ItemCreatedKind.Crafted) item.Item.SetTag("batch", batches.Dequeue());
        }
    }

    /// <summary>
    /// The third gadget joins the first batch and the second keeps its own tag.
    /// </summary>
    [Fact]
    public void Crafted_items_stack_only_when_their_mod_tags_match()
    {
        var batches = new Queue<string>(["A", "B", "A"]);
        using var rig = new Rig(Database(), Constants, [Workshop], extra: [new BatchTags(batches)]);
        var world = rig.World;
        world.Player.FastCraft = true;
        var worker = rig.Add(0, StatsEnumerated.Engineering, Unit, (Crop, 3));
        world.RunTick();

        world.Commands.Enqueue(new QueueCraft(rig.Sites[0], Gadget, 3) { Tick = world.Tick });
        world.RunTick();
        rig.Put(worker, Crop, 0, 0);
        world.Commands.Enqueue(new OperateOrder([worker], rig.Sites[0]) { Tick = world.Tick });
        var craft = rig.Machine(0).Craft!;
        for (int t = 0; t < 600 && craft.Queue.Count > 0; t++) world.RunTick();

        Assert.Equal([("A", 2), ("B", 1)], craft.Done.Select(i => (i.TagOf("batch"), i.Quantity)));
    }

    #endregion

    // ------------------------------------------------------------------ power

    #region Power and mines

    /// <summary>
    /// A 20 generator powers lamps of 4 and 8 and charges the battery (rate 10) from the 8 left until its 30 s store is full, then runs at load
    /// 12/20; out of fuel, the battery takes over the tick after and its 10 is shared smallest demand first (4, then 6 of 8), draining 1 s of store a
    /// second (docs/game/buildings-production.md "Power").
    /// </summary>
    [Fact]
    public void A_town_shares_generator_power_charges_its_battery_and_falls_back_on_it()
    {
        using var rig = new Rig(Database(), Constants, [Generator, Lamp, BigLamp, Battery]);
        rig.World.RunTick();
        var generator = rig.Production.Ensure(rig.World, rig.World.Buildings.Find(rig.Sites[0])!)!;
        generator.Inputs[0].Count = 10;
        rig.World.RunTicks(2);
        var (lamp, big, battery) = (rig.Machine(1), rig.Machine(2), rig.Machine(3));

        Assert.Equal((4f, 8f, 8f, 1f, 1f), (lamp.Granted, big.Granted, battery.Granted, lamp.Power, big.Power));

        for (int t = 0; t < 4000 && battery.Charge < 30; t++) rig.World.RunTick();
        rig.World.RunTick();

        Assert.Equal(30, battery.Charge);
        Assert.Equal(0.6f, generator.Usage, 0.001f);

        generator.Inputs[0].Count = 0;
        generator.Inputs[0].Level = 0;
        rig.World.RunTicks(2);

        Assert.Equal((4f, 6f, -10f, 1f, 0.75f), (lamp.Granted, big.Granted, battery.Granted, lamp.Power, big.Power));

        float charge = battery.Charge;
        int ticks = (int)(10 / rig.World.TickSeconds);
        rig.World.RunTicks(ticks);

        Assert.Equal(charge - ticks * rig.World.TickSeconds, battery.Charge, 0.01f);
    }

    /// <summary>
    /// Two towns share power each tick. The batteries of every town still integrate each tick, including after a battery joins another grid.
    /// </summary>
    [Fact]
    public void Parallel_town_power_matches_serial_through_a_battery_move()
    {
        Assert.Equal(PowerRounds(1), PowerRounds(4));
    }

    /// <summary>
    /// Thirty-one towns with sixty-four machines per pair exercise concurrent sharing, mixed supplies and a cursor wrap.
    /// </summary>
    static (ulong Charged, ulong Moved) PowerRounds(int threads)
    {
        const int machines = 32;
        string[] group = [Generator, Lamp, BigLamp, Battery];
        var records = new string[31 * machines];
        for (int i = 0; i < records.Length; i++) records[i] = group[i % group.Length];

        using var rig = new Rig(Database(), Constants, records, threads, spacing: 1);
        var world = rig.World;
        for (int i = 0; i < records.Length; i++) world.Buildings.Find(rig.Sites[i])!.Town = i / machines + 1;

        world.RunTick();
        for (int i = 0; i < records.Length; i += group.Length)
            if (i / machines % 2 == 0) rig.Machine(i).Inputs[0].Count = 10;

        world.RunTicks(32);
        var battery = rig.Machine(3);
        Assert.True(battery.Charge > 0);
        Assert.Equal(0f, rig.Machine(machines + 3).Charge);
        ulong charged = world.StateHash();

        world.Buildings.Find(battery.Site)!.Town = 2;
        world.RunTicks(64);
        Assert.Equal(0f, battery.Charge);
        Assert.True(rig.Machine(7).Charge > 0);

        return (charged, world.StateHash());
    }

    // ------------------------------------------------------------------ ore

    sealed class Rocks(params ResourceNode[] nodes) : IResourceNodes
    {
        public IReadOnlyList<ResourceNode> Near(int resource, float x, float z, float range) =>
            [.. nodes.Where(n => n.Resource == resource && Vector2.Distance(new(n.Position.X, n.Position.Z), new(x, z)) <= range)];
    }

    /// <summary>
    /// The same wind speed everywhere, no other weather.
    /// </summary>
    sealed class Wind(float speed) : IWeatherSource
    {
        public WeatherHere? At(float x, float z) => new WeatherHere(WeatherAffecting.None, 0, 0, 0, speed);
        public IReadOnlyList<WeatherAffectZone> Zones => [];
    }

    /// <summary>
    /// An ore mine yields the nearest rock of its resource x (1 - (d² - 625) / (1500² - 625)) (docs/game/buildings-production.md "Resources"): the
    /// rock's own yield is the resources record's iron mult (0.6), 0.1 for copper which the record lacks; nothing beyond 1500, for a resource with no
    /// rock, or with no rock source at all.
    /// </summary>
    [Fact]
    public void An_ore_mine_yields_its_nearest_rock_with_distance_falloff()
    {
        var resources = Rec("91-t", FcsRecordType.EnvironmentResources, "Ore ground");
        resources.Floats["iron mult"] = 0.6f;
        var group = Rec("90-t", FcsRecordType.BiomeGroup, "Ore lands");
        group.References["resources"] = [new FcsReference("91-t", 0, 0, 0)];
        var file = new FcsFile();
        file.Records.AddRange([resources, group]);
        var db = new GameDatabase();
        db.Apply(file, "ore.mod");
        var cells = new int[WeatherAreas.Cells * WeatherAreas.Cells];
        var map = new BiomeMap(BiomeGroupData.LoadAll(db), cells);
        var rock = new Vector3(1000, 300, 2000);
        var field = new ResourceField(db, map, new Rocks(
            new ResourceNode(rock, ResourceField.IronResource, 25),
            new ResourceNode(rock + new Vector3(1000, 0, 0), ResourceField.IronResource, 25),
            new ResourceNode(rock + new Vector3(0, 0, 500), ResourceField.CopperResource, 25)));
        float Falloff(float d) => 1 - (d * d - 625) / (1500f * 1500f - 625);

        Assert.Equal(0.6f, field.Yield(ResourceField.IronResource, rock), 0.0001f);
        Assert.Equal(0.6f * Falloff(400), field.Yield(ResourceField.IronResource, rock + new Vector3(-400, 0, 0)), 0.0001f);
        Assert.Equal(0.6f * Falloff(100), field.Yield(ResourceField.IronResource, rock + new Vector3(900, 0, 0)), 0.0001f);
        Assert.Equal(0, field.Yield(ResourceField.IronResource, rock + new Vector3(-1600, 0, 0)));
        Assert.Equal(0.1f, field.Yield(ResourceField.CopperResource, rock + new Vector3(0, 0, 500)), 0.0001f);
        Assert.Equal(0, field.Yield(ResourceField.CarbonResource, rock));
        Assert.Equal(0, new ResourceField(db, map).Yield(ResourceField.IronResource, rock));
    }

    #endregion

    // ------------------------------------------------------------------ the installed game

    /// <summary>
    /// #3525: the original's four connected tiles lead from Stack to the copper. A manual walk to its east edge works even when terrain inside
    /// the adjacent CinderBall boulder catches the automatic goal on an isolated patch of ground.
    /// </summary>
    [Fact, Slow]
    public async Task A_mining_job_reaches_the_copper_inside_Stack()
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "Kenshi install not found");

        var db = InstallData.BaseGame!;
        var levels = InstallData.LevelsWithInteriors!;
        using var rocks = new FoliageResourceNodes(new FoliageWorld(install!, db, levels), db, new AssetLocator(install!).Find);
        var rock = Assert.Single(rocks.Near(ResourceField.CopperResource, -55364, -15143, 10));
        string site = ProductionSystem.NaturalId(rock.Record, rock.Position);

        var cache = Directory.CreateTempSubdirectory("meitou-stack-");
        try
        {
            using var map = TerrainHeightmap.Open(install!);
            float Height(float x, float z) => (float)map.HeightAt(x, z);
            using var nav = new NavSystem(install!, db, levels, Height, InstallNavmesh.Settings, new NavMeshCache(cache.FullName));
            await nav.LoadZone(new(19, 28));
            await nav.LoadZone(new(20, 28));
            await nav.LoadZone(new(19, 29));
            await nav.LoadZone(new(20, 29));

            var walk = new NavAdapter(nav.Walkability);
            var start = new Vector3(-55849, Height(-55849, -14790), -14790);
            var edge = new Vector3(-55304, Height(-55304, -15143), -15143);
            Assert.True(walk.FindPath(start, edge).Found);

            using var rig = new Rig(db, GameConstants.FromDatabase(db), [], walk: walk, nodes: rocks);
            var worker = rig.AddAt(start, "miner", StatsEnumerated.Labouring, 50);
            rig.World.Commands.Enqueue(new AddJob([worker], Meitou.Data.Gameplay.Ai.TaskType.OperateMachinery, site) { Tick = rig.World.Tick });
            rig.World.RunTicks(30000);

            Assert.True(rig.World.Characters.Cold(worker.Slot)!.Operating);
            Assert.True(rig.World.Machines.Find(site)!.Output!.Count > 0);

            // The old snap inside CinderBall01, absent from Kenshi's tile19.28.hkt.
            Assert.False(walk.IsWalkable(-55426, -15104));
        }
        finally
        {
            cache.Delete(recursive: true);
        }
    }

    /// <summary>
    /// The installed Weapon Smith (2033) and Leather Armour Crafting Bench (2262) offer the documented crafts (docs/game/buildings-production.md
    /// "Crafting"): every PLAYER_WEAPONS weapon type in each listed model, a katana at level 30 taking (0.3² x 100 x value/300 x 2/P) h and its
    /// material cost in iron plates; a Tricorn Hat taking coverage/100 x lerp(0.4, 1, 5) x 0.6 h and drawing coverage/100 leather and that x fabrics
    /// amount of fabrics. With no research the weapons are locked; with all of it some are not.
    /// </summary>
    // ------------------------------------------------------------------ hauling

    #region Haulage and job lists

    /// <summary>
    /// A single-item store fits one stack. A mixed store like the Animal Feeder (#3839) still has room when the first stack fills.
    /// Built machines and town fixtures should agree with the build menu and use the building's content name for the mixed grid.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    public void Storage_capacity_only_describes_a_single_item_bin(bool town, bool mixed)
    {
        var tank = TankBuilding();
        if (mixed)
        {
            tank.References["limit inventory"].Add(SyntheticTown.Ref(Crop));
            tank.Floats["stackable bonus mult"] = 1;
            tank.Strings["inventory content name"] = "Food Items";
        }

        var function = Function("88-t", MachineData.ResourceStorageFunction, 0);
        var db = SyntheticTown.Database(extra: [Item(Water, "Water"), Item(Crop, "Crop"), function, tank]);
        var at = SyntheticTown.Centre;
        var (width, height) = MachineData.StorageGrid(db, db.Find(Tank)!);
        var bin = new TownFixture("bin", Tank, false, at, 0)
        {
            Function = MachineData.ResourceStorageFunction, StorageWidth = width, StorageHeight = height,
        };
        var store = new TownBuilding("store", "house-t", "Store", at, 0, false, false, [])
        {
            Zone = WorldLayout.ZoneOf(at.X, at.Z), Fixtures = [bin],
        };
        var data = PopulationData.Create(db, [new TownPlacement("inst", "30-t", at, null)],
            buildings: new Dictionary<string, List<TownBuilding>> { ["inst"] = [store] });
        using var rig = new Rig(db, Constants, town ? [] : [Tank], population: data);
        var world = rig.World;
        var water = rig.Items.Create(Water, mixed ? 1 : 10)!;
        MachineSnapshot view;
        if (town)
        {
            world.Fixtures.RegisterSite(world, data, 0);
            var fixture = world.Fixtures.Find(bin.Id)!;
            Assert.True(fixture.Contents!.Add(water));
            world.Player.OpenContainer = fixture.Id;
            world.Publish();
            view = world.Snapshot.Machines.Single(m => m.Site == fixture.Id);
        }
        else
        {
            world.RunTick();
            var machine = rig.Machine(0);
            Assert.True(machine.Storage!.Add(water));
            view = MachineSnapshot.Of(machine, rig.Items);
        }

        Assert.Single(view.Storage!.Items);
        Assert.Equal(mixed ? 0 : 10, view.StorageCapacity);
        Assert.Equal(mixed ? "Food Items" : "Water", view.StorageLimitName);
        Assert.Equal(BuildingBuildData.From(db.Find(Tank)!, db).StorageCapacity, view.StorageCapacity);
    }

    /// <summary>
    /// Taking an output into an empty inventory moves it (once); the labourer carries the well's full output to the tank, the farmer fetches it for
    /// the farm's empty input with no water made or lost on the way; the tank refuses crops, by hand and as the farm's output (docs/simulation.md
    /// "Production", Hauling).
    /// </summary>
    [Fact]
    public void Operators_haul_a_full_output_to_a_storage_that_takes_it_and_fetch_an_empty_input()
    {
        // The tank stands nearer the well than the farm does: the well's output goes to the nearest building whose slot 0x4a0 takes it.
        using var rig = new Rig(Database(), Constants, [Well, Tank, Farm]);
        var taker = rig.Add(0, StatsEnumerated.Labouring, Unit);
        var labourer = rig.Add(0, StatsEnumerated.Labouring, Unit);
        var farmer = rig.Add(2, StatsEnumerated.Farming, Unit, (Crop, 1));
        rig.World.RunTick();
        var (well, farm, tank) = (rig.Machine(0), rig.Machine(2), rig.Machine(1).Storage!);
        well.Output!.Count = 3;
        rig.World.Commands.Enqueue(new TakeFromMachine(taker, rig.Sites[0], -2) { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.Equal((0, 3), (well.Output.Count, rig.Count(taker, Water)));

        rig.Put(farmer, Crop, 1, -1);
        rig.World.RunTick();

        Assert.Equal((1, 0), (rig.Count(farmer, Crop), tank.Items.Count));
        Assert.Contains(rig.World.TakeMessages(), m => m == "Test Tank does not take Crop.");

        // The well makes nothing more, so the 10 water and the taker's 3 only move.
        well.Output.Count = 10;
        well.Yield = 0;
        rig.World.Commands.Enqueue(new OperateOrder([labourer], rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new OperateOrder([farmer], rig.Sites[2]) { Tick = rig.World.Tick });
        int TotalWater() => well.Output.Count + farm.Inputs[0].Count + tank.Items.Where(i => i.Record == Water)
                .Sum(i => i.Quantity) + rig.Count(labourer, Water) + rig.Count(farmer, Water) + rig.Count(taker, Water);
        bool stored = false;
        for (int t = 0; t < 30000 && farm.Inputs[0].Count == 0; t++)
        {
            rig.World.RunTick();
            stored |= tank.Items.Any(i => i.Record == Water);

            Assert.Equal(13, TotalWater());
        }

        Assert.True(stored && farm.Inputs[0].Count > 0, $"tank {tank.Items.Count}, farm {farm.Inputs[0].Count}");
        Assert.Equal((1, 0), (rig.Count(farmer, Crop), tank.Items.Count(i => i.Record == Crop)));
    }

    /// <summary>
    /// Adds a job on site <paramref name="site"/> to the worker's list.
    /// </summary>
    static void AddJob(Rig rig, CharacterId who, Data.Gameplay.Ai.TaskType type, int site) =>
        rig.World.Commands.Enqueue(new AddJob([who], type, rig.Sites[site]) { Tick = rig.World.Tick });

    /// <summary>
    /// Fills a storage with <paramref name="item"/> until it has no room for another unit.
    /// </summary>
    static void FillStorage(Rig rig, int site, string item)
    {
        var storage = rig.Machine(site).Storage!;
        while (storage.Add(rig.Items.Create(item, 1)!)) { }
    }

    /// <summary>
    /// An operator at a full machine with nowhere to put its output carries it unless a hauling job of its own names a storage for it in range: a full
    /// tank nobody assigned, a job for another resource's storage and a job for a tank out of range all let it carry.
    /// </summary>
    [Theory]
    [InlineData(Tank, false, 30f)]
    [InlineData(GadgetChest, true, 30f)]
    [InlineData(Tank, true, 6600f)]
    public void An_operator_with_no_hauling_job_for_its_output_in_range_carries_it(string store, bool assigned, float spacing)
    {
        using var rig = new Rig(Database(), Constants, [Well, store], spacing: spacing);
        rig.World.CarryUnstoredOutput = true;
        var worker = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        FillStorage(rig, 1, store == Tank ? Water : Gadget);
        rig.Machine(0).Output!.Count = 10;
        rig.Machine(0).Yield = 0;
        AddJob(rig, worker, Data.Gameplay.Ai.TaskType.OperateMachinery, 0);
        if (assigned) AddJob(rig, worker, Data.Gameplay.Ai.TaskType.OperateStorage, 1);
        rig.World.RunTicks(100);

        Assert.Equal((0, 10), (rig.Machine(0).Output!.Count, rig.Count(worker, Water)));
    }

    /// <summary>
    /// With the assigned tank full the operator leaves the output in the well and works its next job; once the tank has room it hauls the output.
    /// </summary>
    [Fact]
    public void An_operator_whose_assigned_storage_is_full_works_its_next_job_until_there_is_room()
    {
        using var rig = new Rig(Database(), Constants, [Well, Tank, Workshop]);
        rig.World.CarryUnstoredOutput = true;
        var worker = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        FillStorage(rig, 1, Water);
        rig.Machine(0).Output!.Count = 10;
        rig.Machine(0).Yield = 0;
        rig.World.Commands.Enqueue(new QueueCraft(rig.Sites[2], Gadget, 3) { Tick = rig.World.Tick });
        rig.World.RunTick();
        rig.Machine(2).Inputs[0].Count = 5;
        AddJob(rig, worker, Data.Gameplay.Ai.TaskType.OperateMachinery, 0);
        AddJob(rig, worker, Data.Gameplay.Ai.TaskType.OperateStorage, 1);
        AddJob(rig, worker, Data.Gameplay.Ai.TaskType.OperateMachinery, 2);
        var cold = rig.World.Characters.Cold(worker.Slot)!;
        for (int t = 0; t < 200; t++)
        {
            rig.World.RunTick();

            Assert.Equal((10, 0), (rig.Machine(0).Output!.Count, rig.Count(worker, Water)));
        }

        Assert.Equal((rig.Sites[2], 2), (cold.OperateSite, JobOf(rig.World, worker)));

        var tank = rig.Machine(1).Storage!;
        tank.Items.Clear();
        for (int t = 0; t < 1000 && tank.Items.Count == 0; t++) rig.World.RunTick();

        Assert.Equal((0, 0, 10), (rig.Machine(0).Output!.Count, rig.Count(worker, Water), tank.Items.Sum(i => i.Quantity)));
    }

    /// <summary>
    /// A smith at a full bench keeps the finished items, as in the game, unless its own hauling job names a full storage for them.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_smith_leaves_finished_items_in_a_full_bench_only_while_its_assigned_storage_is_full(bool assigned)
    {
        using var rig = new Rig(Database(), Constants, [Workshop, GadgetChest]);
        rig.World.CarryUnstoredOutput = true;
        var worker = rig.Add(0, StatsEnumerated.Engineering, Unit);
        rig.World.RunTick();
        FillStorage(rig, 1, Gadget);
        rig.World.Commands.Enqueue(new QueueCraft(rig.Sites[0], Gadget, 3) { Tick = rig.World.Tick });
        rig.World.RunTick();
        rig.Machine(0).Inputs[0].Count = 5;
        rig.Machine(0).Craft!.Done.Add(rig.Items.Create(Gadget, 3)!);
        AddJob(rig, worker, Data.Gameplay.Ai.TaskType.OperateMachinery, 0);
        if (assigned) AddJob(rig, worker, Data.Gameplay.Ai.TaskType.OperateStorage, 1);
        rig.World.RunTicks(100);

        Assert.Equal(assigned, rig.Count(worker, Gadget) == 0);
    }

    /// <summary>
    /// Two haulers assigned to a chest with room for 3 more gadgets, each with a full bench to empty: the chest is filled and neither is left
    /// holding a gadget, as each takes only what still fits beside the other's load.
    /// </summary>
    [Fact]
    public void Two_haulers_to_one_nearly_full_storage_take_only_what_fits()
    {
        using var rig = new Rig(Database(), Constants, [Workshop, GadgetChest, Workshop], spacing: 100);
        CharacterId[] haulers = [rig.Add(0, StatsEnumerated.Labouring, Unit), rig.Add(2, StatsEnumerated.Labouring, Unit)];
        rig.World.RunTick();
        var chest = rig.Machine(1).Storage!;
        FillStorage(rig, 1, Gadget);
        chest.Items[0].Quantity -= 3;
        foreach (int bench in new[] { 0, 2 }) rig.Machine(bench).Craft!.Done.Add(rig.Items.Create(Gadget, 10)!);
        int full = chest.Items.Sum(i => i.Quantity) + 3;
        foreach (var hauler in haulers) AddJob(rig, hauler, Data.Gameplay.Ai.TaskType.OperateStorage, 1);
        rig.World.RunTicks(1500);

        Assert.Equal(full, chest.Items.Sum(i => i.Quantity));
        Assert.Equal([0, 0], haulers.Select(h => rig.Count(h, Gadget)));
        Assert.Equal(17, rig.Machine(0).Craft!.Done.Concat(rig.Machine(2).Craft!.Done).Sum(i => i.Quantity));
    }

    // ------------------------------------------------------------------ storage priorities

    /// <summary>
    /// A storage priority system answering from a function of the storage and the use.
    /// </summary>
    sealed class Ranks(Func<string, StorageUse, StoragePriority> rank) : IStoragePriority
    {
        public StoragePriority Priority(SimWorld world, CharacterId who, string storage, StorageUse use, string? record) => rank(storage, use);
    }

    /// <summary>
    /// A storage filter refusing one storage.
    /// </summary>
    sealed class Refuses(string storage) : IStorageFilter
    {
        public bool Allows(SimWorld world, CharacterId who, string storage1, StorageUse use, string? record) => storage1 != storage;
    }

    // ------------------------------------------------------------------ job lists

    /// <summary>
    /// The index of the list job the character is on (<see cref="PermaJobs.ListJob"/>), -1 when none.
    /// </summary>
    static int JobOf(SimWorld world, CharacterId id) =>
        PermaJobs.ListJob(world.Characters.Cold(id.Slot)!,
                (CharacterTask)world.Characters.Next[id.Slot].Task) is { Implicit: false } job ? job.Job : -1;

    [Fact]
    public void A_job_list_runs_the_first_job_that_can_run_and_goes_back_to_a_higher_one()
    {
        using var rig = new Rig(Database(), Constants, [Well, Well]);
        var w = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new AddJob([w], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new AddJob([w], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[1]) { Tick = rig.World.Tick });
        var cold = rig.World.Characters.Cold(w.Slot)!;
        void Look() => rig.World.RunTicks(2 * ProductionSystem.JobCheckTicks);
        Look();

        Assert.Equal((rig.Sites[0], 0), (cold.OperateSite, JobOf(rig.World, w)));

        // A full output with no storage blocks A: on to B; emptied, A takes over again.
        rig.Machine(0).Output!.Count = 10;
        Look();

        Assert.Equal((rig.Sites[1], 1), (cold.OperateSite, JobOf(rig.World, w)));

        rig.Machine(0).Output!.Count = 0;
        Look();

        Assert.Equal((rig.Sites[0], 0), (cold.OperateSite, JobOf(rig.World, w)));

        // An order takes it off its job; once the move leaves the queue (within 12 of its point), the list takes over.
        rig.World.Commands.Enqueue(new MoveOrder([w], At + new Vector3(0, 0, 150)) { Tick = rig.World.Tick });
        rig.World.RunTicks(2);

        Assert.Equal(-1, JobOf(rig.World, w));

        for (int t = 0; t < 3000 && cold.OrderQueue.Count > 0; t++) rig.World.RunTick();
        Look();

        Assert.Equal((rig.Sites[0], 0), (cold.OperateSite, JobOf(rig.World, w)));

        // Removing the job it is on: the next one runs.
        rig.World.Commands.Enqueue(new RemoveJob(w, 0) { Tick = rig.World.Tick });
        Look();

        Assert.Equal((rig.Sites[1], 0, 1), (cold.OperateSite, JobOf(rig.World, w), cold.Jobs.Count));
    }

    /// <summary>
    /// Jobs farm then well, the farm dry and no water anywhere: the farmer pumps the well full, carries its water into the farm and then leaves the
    /// growing crop for the well again (docs/simulation.md "Production", Hauling and 87).
    /// </summary>
    [Fact]
    public void A_farmer_takes_the_wells_first_water_to_the_farm_and_leaves_the_growing_crop()
    {
        using var rig = new Rig(Database(), Constants, [Farm, Well]);
        var farmer = rig.Add(0, StatsEnumerated.Farming, Unit);
        rig.World.RunTick();
        var (farm, well) = (rig.Machine(0), rig.Machine(1).Output!);
        rig.World.Commands.Enqueue(new AddJob([farmer], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new AddJob([farmer], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[1]) { Tick = rig.World.Tick });
        var cold = rig.World.Characters.Cold(farmer.Slot)!;
        bool pumped = false;
        bool filled = false;
        for (int t = 0; t < 30000 && farm.Inputs[0].Count == 0; t++)
        {
            rig.World.RunTick();
            pumped |= cold.OperateSite == rig.Sites[1];
            filled |= well.Full;
        }

        // The fill finder takes any producer output holding the water, the well its own operator pumps too (#1652), so the farm job takes the
        // first water over: the well never fills.
        Assert.True(pumped && !filled && farm.Inputs[0].Count > 0, $"well {well.Count}, farm {farm.Inputs[0].Count}, filled {filled}");

        for (int t = 0; t < 600 && cold.OperateSite != rig.Sites[1]; t++)
        {
            rig.World.RunTick();
            Assert.False(cold.Operating && cold.OperateSite == rig.Sites[0], $"hoeing growing crop at growth {farm.Farm!.Growth}");
        }

        Assert.True(cold.OperateSite == rig.Sites[1] && farm.Farm!.Growth < 1,
                $"operating {cold.Operating} at {cold.OperateSite}, growth {farm.Farm!.Growth}");
    }

    /// <summary>
    /// Jobs farm (empty input) then well, separated by distance: when the well yields water and the higher-priority farm job takes over, the
    /// operator starts fetching at the well right away instead of walking empty-handed to the farm first (#4038).
    /// </summary>
    [Fact]
    public void An_operator_switching_to_an_empty_machine_fetches_its_input_before_walking_there()
    {
        using var rig = new Rig(Database(), Constants, [Farm, Well], spacing: 100);
        var worker = rig.Add(1, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new AddJob([worker], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new AddJob([worker], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[1]) { Tick = rig.World.Tick });
        var cold = rig.World.Characters.Cold(worker.Slot)!;
        bool fetchedAtWell = false;
        for (int t = 0; t < 15000 && rig.Machine(0).Inputs[0].Count == 0; t++)
        {
            rig.World.RunTick();
            float x = rig.World.Characters.Next[worker.Slot].Position.X;
            if (!fetchedAtWell && cold.OperateSite == rig.Sites[0] && cold.HaulSite == rig.Sites[1] && cold.HaulFetch == Water)
            {
                Assert.True(x > At.X + 50, $"fetch started at x={x} instead of near the well ({At.X + 100})");
                fetchedAtWell = true;
            }

            Assert.False(x < At.X + 20 && rig.Count(worker, Water) == 0, $"reached empty farm at x={x} empty-handed");
        }

        Assert.True(fetchedAtWell && rig.Machine(0).Inputs[0].Count > 0,
                $"fetchedAtWell={fetchedAtWell}, farm input={rig.Machine(0).Inputs[0].Count}");
    }

    /// <summary>
    /// Two dry farms, one well holding a single water, both farmers by the well: one sets off for the water, the other neither goes for the same
    /// unit nor walks to its own dry farm empty-handed (a fetch claims its unit at the source); both farms get the well's water in the end.
    /// </summary>
    [Fact]
    public void Farmers_do_not_both_go_for_a_wells_last_water()
    {
        using var rig = new Rig(Database(), Constants, [Farm, Farm, Well], spacing: 100);
        var a = rig.Add(2, StatsEnumerated.Farming, Unit);
        var b = rig.Add(2, new Vector3(5, 0, 0), StatsEnumerated.Farming, Unit);
        rig.World.RunTick();
        rig.Machine(2).Output!.Count = 1;
        rig.World.Commands.Enqueue(new AddJob([a], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new AddJob([b], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[1]) { Tick = rig.World.Tick });
        var colds = new[] { rig.World.Characters.Cold(a.Slot)!, rig.World.Characters.Cold(b.Slot)! };
        var wasAtFarm = new bool[2];
        bool fetched = false;
        for (int t = 0; t < 6000; t++)
        {
            rig.World.RunTick();
            int going = colds.Count(c => c.HaulSite == rig.Sites[2] && c.HaulFetch == Water);
            fetched |= going > 0;

            Assert.True(going <= 1, $"{going} farmers on their way to the well's one water at tick {t}");
            foreach (var (id, farm) in new[] { (a, 0), (b, 1) })
            {
                float x = rig.World.Characters.Next[id.Slot].Position.X;
                bool atFarm = MathF.Abs(x - (At.X + 100 * farm)) < 20;
                bool arrived = atFarm && !wasAtFarm[farm];
                wasAtFarm[farm] = atFarm;
                Assert.False(arrived && Machine.IsEmptyInput(rig.Machine(farm).Inputs[0]) && rig.Count(id, Water) == 0,
                    $"farmer of farm {farm} walked to its dry farm empty-handed at tick {t}");
            }
        }

        Assert.True(fetched && !rig.Machine(0).HasEmptyInputs && !rig.Machine(1).HasEmptyInputs,
            $"fetched {fetched}, farms dry {rig.Machine(0).HasEmptyInputs} and {rig.Machine(1).HasEmptyInputs}");
    }

    /// <summary>
    /// A farmer whose well is emptied by someone else while it walks there goes on from that well to the next one with water, not back to its dry
    /// farm first.
    /// </summary>
    [Fact]
    public void A_farmer_whose_well_ran_dry_on_the_way_goes_on_to_the_next_well()
    {
        using var rig = new Rig(Database(), Constants, [Farm, Well, Well], spacing: 100);
        var farmer = rig.Add(0, StatsEnumerated.Farming, Unit);
        rig.World.RunTick();
        rig.Machine(1).Output!.Count = 1;
        rig.Machine(2).Output!.Count = 1;
        rig.World.Commands.Enqueue(new AddJob([farmer], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[0]) { Tick = rig.World.Tick });
        var cold = rig.World.Characters.Cold(farmer.Slot)!;
        bool drained = false;
        bool onToSecond = false;
        for (int t = 0; t < 15000 && rig.Machine(0).Inputs[0].Count == 0; t++)
        {
            rig.World.RunTick();
            float x = rig.World.Characters.Next[farmer.Slot].Position.X;
            if (!drained && cold.HaulSite == rig.Sites[1] && x > At.X + 50)
            {
                rig.Machine(1).Output!.Count = 0;
                drained = true;
            }

            onToSecond |= drained && cold.HaulSite == rig.Sites[2];
            if (drained && !onToSecond) Assert.True(x > At.X + 50, $"walked back toward the farm to x={x} before going on");
        }

        Assert.True(drained && onToSecond && rig.Machine(0).Inputs[0].Count > 0,
            $"drained {drained}, on to the second well {onToSecond}, farm {rig.Machine(0).Inputs[0].Count}");
    }

    /// <summary>
    /// A farmer whose only well is emptied by someone else while it walks there never turns back toward its dry farm with nothing to bring: it
    /// goes on to the well and takes its next water there once it has some.
    /// </summary>
    [Fact]
    public void A_farmer_whose_only_well_ran_dry_on_the_way_stays_off_the_dry_farm()
    {
        using var rig = new Rig(Database(), Constants, [Farm, Well], spacing: 100);
        var farmer = rig.Add(0, StatsEnumerated.Farming, Unit);
        rig.World.RunTick();
        rig.Machine(1).Output!.Count = 1;
        rig.World.Commands.Enqueue(new AddJob([farmer], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[0]) { Tick = rig.World.Tick });
        var cold = rig.World.Characters.Cold(farmer.Slot)!;
        int drainedAt = -1;
        float drainedX = 0;
        for (int t = 0; t < 6000 && (drainedAt < 0 || rig.Machine(0).HasEmptyInputs); t++)
        {
            rig.World.RunTick();
            float x = rig.World.Characters.Next[farmer.Slot].Position.X;
            if (drainedAt < 0 && cold.HaulSite == rig.Sites[1] && x > At.X + 50)
            {
                rig.Machine(1).Output!.Count = 0;
                drainedAt = t;
                drainedX = x;
            }

            if (drainedAt >= 0)
            {
                bool brings = rig.Count(farmer, Water) > 0 || !rig.Machine(0).HasEmptyInputs;
                Assert.True(x > drainedX - 10 || brings, $"turned back toward the dry farm empty-handed to x={x}, {t - drainedAt} ticks after");
            }
        }

        Assert.True(drainedAt >= 0 && !rig.Machine(0).HasEmptyInputs, $"drained at {drainedAt}, farm dry {rig.Machine(0).HasEmptyInputs}");
    }

    /// <summary>
    /// Two dry farms with room for several waters each and one well holding two: a fetch claims what it will take, so no farmer reaches the well to
    /// find its water gone to the other farmer (a claim of one unit let both set off, and the first took both).
    /// </summary>
    [Fact]
    public void A_fetch_claims_every_unit_it_takes()
    {
        using var rig = new Rig(Database(), Constants, [Farm, Farm, Well], spacing: 100);
        var a = rig.Add(2, StatsEnumerated.Farming, Unit);
        var b = rig.Add(2, new Vector3(5, 0, 0), StatsEnumerated.Farming, Unit);
        rig.World.RunTick();
        rig.Machine(2).Output!.Count = 2;
        rig.World.Commands.Enqueue(new AddJob([a], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new AddJob([b], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[1]) { Tick = rig.World.Tick });
        var farmers = new[] { a, b };
        var wasFetching = new bool[2];
        int fetches = 0;
        for (int t = 0; t < 6000; t++)
        {
            rig.World.RunTick();
            for (int k = 0; k < 2; k++)
            {
                var cold = rig.World.Characters.Cold(farmers[k].Slot)!;
                bool fetching = cold.HaulSite == rig.Sites[2] && cold.HaulFetch == Water;
                if (wasFetching[k] && !fetching)
                {
                    fetches++;
                    Assert.True(rig.Count(farmers[k], Water) > 0, $"farmer {k} reached the well and found nothing at tick {t}");
                }

                wasFetching[k] = fetching;
            }
        }

        Assert.True(fetches > 0, "nobody fetched");
    }

    /// <summary>
    /// A player's order to operate a dry farm with no water anywhere still walks the farmer there, as the original's does: only a job skips the
    /// walk when nothing can be brought.
    /// </summary>
    [Fact]
    public void A_players_order_to_a_dry_farm_walks_there()
    {
        using var rig = new Rig(Database(), Constants, [Farm, Well], spacing: 100);
        var farmer = rig.Add(1, StatsEnumerated.Farming, Unit);
        rig.World.RunTick();
        rig.Machine(1).Output!.Count = 0;
        rig.World.Commands.Enqueue(new OperateOrder([farmer], rig.Sites[0]) { Tick = rig.World.Tick });
        var cold = rig.World.Characters.Cold(farmer.Slot)!;
        for (int t = 0; t < 120; t++) rig.World.RunTick();

        float x = rig.World.Characters.Next[farmer.Slot].Position.X;
        Assert.True(cold.OperateSite == rig.Sites[0] && x < At.X + 50, $"operating {cold.OperateSite}, x={x - At.X}");
    }

    /// <summary>
    /// A crafting bench with no items left and only a floating-point residual (<c>0 &lt; Level &lt;= 0.001</c>) counts as empty: the operator stops
    /// instead of looping and gains no crafting XP (#4082).
    /// </summary>
    [Fact]
    public void An_empty_crafting_bench_with_residual_input_stops_and_awards_no_xp()
    {
        using var rig = new Rig(Database(), Constants, [Workshop]);
        var worker = rig.Add(0, StatsEnumerated.Engineering, Unit);
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new QueueCraft(rig.Sites[0], Gadget) { Tick = rig.World.Tick });
        rig.World.RunTick();
        var machine = rig.Machine(0);
        machine.Inputs[0].Count = 0;
        machine.Inputs[0].Level = 0.0005f;

        Assert.True(machine.HasEmptyInputs);
        Assert.True(Machine.IsEmptyInput(machine.Inputs[0]));

        var cold = rig.World.Characters.Cold(worker.Slot)!;
        float before = cold.Stats![StatsEnumerated.Engineering];
        rig.World.Commands.Enqueue(new OperateOrder([worker], rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.RunTicks(120);

        Assert.False(cold.Operating);
        Assert.Null(cold.OperateSite);
        Assert.Equal(before, cold.Stats[StatsEnumerated.Engineering]);
    }

    #endregion
    #region Benches, wells and blueprints
    #endregion
    #region Installed world and farms

    /// <summary>
    /// The farm catch-up (docs/game/buildings-production.md "Farm catch-up"): watered, the crop moves on h hours and w x rate water is used; dry,
    /// only the watered hours (water / (rate x h), the per-second rate with the game hours, as the game mixes them) count in full and the rest grows
    /// at the drought multiplier while the death rises.
    /// </summary>
    [Fact]
    public void A_farm_catches_up_its_unloaded_hours_watered_or_in_drought()
    {
        using var rig = new Rig(Database(), Constants, [Farm]);
        rig.World.RunTick();
        var m = rig.Machine(0);
        Machine Copy(float level, int count)
        {
            var copy = new Machine
            {
                Site = m.Site, Position = m.Position,
                        Data = m.Data with { Farm = m.Data.Farm! with { DroughtMultiplier = 0.5f, DroughtDeathTime = 100 } },
                Inputs = m.Inputs, Farm = new FarmState(4), WaterRate = 1,
            };
            (m.Inputs[0].Level, m.Inputs[0].Count) = (level, count);
            return copy;
        }

        // Watered: 10 water gives w = 10 / (1 x 2) = 5, more than the 2 h away; the 1 h growth time and 1 h of the 48 h harvest time pass; 5 water
        // drawn, the level full.
        var wet = Copy(0, 10);
        rig.Production.TimeSkip(rig.World, wet, 2, false);

        Assert.Equal(1 + 1 / 48f, wet.Farm!.Growth, 4);
        Assert.Equal(0, wet.Farm.Death);
        Assert.Equal(5, wet.Inputs[0].Count);
        Assert.Equal(1, wet.Inputs[0].Level);

        // Dry: 0.2 water over 4 h counts 0.2 / (1 x 4) = 0.05 h; the other 3.95 h pass unstretched (FUN_1400df6e0: the drought only stretches the
        // growth phase, here 1 / 0.5 = 2 h) and reach 4 h of the cycle: ripening, 1 + (4 - 2) / 48 of the harvest time; the death 3.95 / 100. The
        // water left is less than it needs: the level empties.
        var dry = Copy(0.2f, 0);
        rig.Production.TimeSkip(rig.World, dry, 4, false);

        Assert.Equal(1 + 2f / 48, dry.Farm!.Growth, 4);
        Assert.Equal(0.0395f, dry.Farm.Death, 4);
        Assert.Equal(0, dry.Inputs[0].Level);
    }

    /// <summary>
    /// #2708: a natural rock id whose record and X/Z match a complete zone-saved building canonicalizes to that building's id so workers are never
    /// split across two machines for the same physical rock, and RestoreRock skips creating a duplicate natural machine.
    /// </summary>
    [Fact]
    public void Natural_rock_id_canonicalizes_to_matching_zone_saved_building()
    {
        using var rig = new Rig(Database(), Constants, [Well]);
        var saved = new BuildSite
        {
            Id = "765-zone21.25-INGAME",
            Record = Well,
            Name = "Iron Resource",
            Position = new Vector3(-48139.35f, 328.02f, -28106.11f),
            Owner = rig.World.Player.Faction,
            Materials = [],
            Complete = true,
        };
        rig.World.Buildings.Add(saved);

        string naturalId = ProductionSystem.NaturalId(Well, new Vector3(-48140f, 314.39f, -28107f));
        Assert.Equal(saved.Id, rig.Production.CanonicalSiteId(rig.World, naturalId));
        Assert.Null(rig.Production.RestoreRock(rig.World, naturalId, rig.World.Player.Faction, 0));

        // AddJob targeting the natural rock id stores the canonical zone-saved building id instead.
        var worker = rig.Add(0, StatsEnumerated.Labouring, 50);
        rig.World.Commands.Enqueue(new AddJob([worker], Meitou.Data.Gameplay.Ai.TaskType.OperateMachinery, naturalId) { Tick = rig.World.Tick });
        rig.World.RunTicks(2);

        var jobs = rig.World.Characters.Cold(worker.Slot)!.Jobs;
        Assert.Contains(jobs, j => j.Type == Meitou.Data.Gameplay.Ai.TaskType.OperateMachinery && j.Site == saved.Id);
        Assert.DoesNotContain(jobs, j => j.Site == naturalId);
    }

    #endregion

    #region Production holds

    /// <summary>
    /// A code mod's production hold that pauses every (site, item) in <see cref="Paused"/>, or throws with <see cref="Broken"/>.
    /// </summary>
    sealed class TestHold : IProductionHold
    {
        /// <summary>
        /// The paused (site, item) pairs.
        /// </summary>
        public HashSet<(string Site, string Item)> Paused { get; } = [];

        /// <summary>
        /// Whether every ask throws.
        /// </summary>
        public bool Broken { get; init; }

        public bool Holds(SimWorld world, in ProductionHoldAsk ask) =>
            Broken ? throw new InvalidOperationException("broken hold") : Paused.Contains((ask.Site, ask.Item));
    }

    #endregion

    // ------------------------------------------------------------------ crafting bills

    /// <summary>
    /// Fixed bills retain their identities and leave completed rows in place while the next bill runs.
    /// </summary>
    [Fact]
    public void Fixed_crafting_bills_count_down_and_skip_completed_rows()
    {
        using var rig = new Rig(Database(), Constants, [Workshop], snapshots: true);
        var world = rig.World;
        var worker = rig.Add(0, StatsEnumerated.Engineering, Unit, (Crop, 5));
        world.RunTick();

        string site = rig.Sites[0];
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        world.Commands.Enqueue(new QueueCraft(site, Gadget) { BillId = first, Tick = world.Tick });
        world.Commands.Enqueue(new AdjustCraftBill(site, first, 1) { Tick = world.Tick });
        world.Commands.Enqueue(new QueueCraft(site, Gadget) { BillId = second, Tick = world.Tick });
        world.ApplyPausedInterfaceCommands();

        var craft = rig.Machine(0).Craft!;
        Assert.Equal(2, craft.NextCraft!.Bill!.Settings.Remaining);

        rig.Put(worker, Crop, 0, 0);
        world.Commands.Enqueue(new OperateOrder([worker], site) { Tick = world.Tick });
        for (int i = 0; i < 4000 && craft.Queue[0].Bill!.Active; i++) world.RunTick();

        Assert.Equal(2, craft.Done.Sum(item => item.Quantity));
        Assert.Equal((first, 0), (craft.Queue[0].Bill!.Id, craft.Queue[0].Bill!.Settings.Remaining));
        Assert.Equal(second, craft.NextCraft!.Bill!.Id);
        Assert.Equal(0, world.Snapshot.Machines.Single(machine => machine.Site == site).Craft!.BillAt(0)!.Settings.Remaining);

        world.Commands.Enqueue(new AdjustCraftBill(site, second, -1) { Tick = world.Tick });
        world.ApplyPausedInterfaceCommands();
        Assert.Null(craft.NextCraft);
        Assert.Equal(2, craft.Queue.Count);
    }

    /// <summary>
    /// The command gate and the local handler accept only arrow steps. A large step stops at either end of the quantity range.
    /// </summary>
    [Theory]
    [InlineData(0, -1, 0)]
    [InlineData(0, 1, 1)]
    [InlineData(10, 100, 110)]
    [InlineData(12, -10, 2)]
    [InlineData(9, -100, 0)]
    [InlineData(int.MaxValue - 2, 10, int.MaxValue)]
    [InlineData(20, 0, null)]
    [InlineData(20, 2, null)]
    [InlineData(20, -99, null)]
    [InlineData(20, int.MinValue, null)]
    public void Bill_adjustments_accept_only_supported_steps(int initial, int delta, int? expected)
    {
        using var rig = new Rig(Database(), Constants, [Workshop]);
        var world = rig.World;
        world.RunTick();

        string site = rig.Sites[0];
        var id = Guid.NewGuid();
        var adjust = new AdjustCraftBill(site, id, delta) { Tick = world.Tick };
        Assert.Equal(expected.HasValue, CommandGuards.Guard(world, world.Players.Seat(0)!, adjust) is not null);

        world.Commands.Enqueue(new QueueCraft(site, Gadget) { BillId = id, BillSettings = new("", initial), Tick = world.Tick });
        world.Commands.Enqueue(adjust);
        world.ApplyPausedInterfaceCommands();

        Assert.Equal(expected ?? initial, Assert.Single(rig.Machine(0).Craft!.Queue).Bill!.Settings.Remaining);
    }

    /// <summary>
    /// Stepping down a stock target caps its resume threshold and preserves the fixed count.
    /// </summary>
    [Fact]
    public void Bill_adjustments_update_stock_target_and_resume_threshold_together()
    {
        using var rig = new Rig(Database(), Constants, [Workshop]);
        var world = rig.World;
        world.RunTick();

        string site = rig.Sites[0];
        var id = Guid.NewGuid();
        world.Commands.Enqueue(new QueueCraft(site, Gadget) { BillId = id, BillSettings = new("Stock", 3, 105, 90), Tick = world.Tick });
        world.Commands.Enqueue(new AdjustCraftBill(site, id, -100) { Tick = world.Tick });
        world.ApplyPausedInterfaceCommands();

        var job = Assert.Single(rig.Machine(0).Craft!.Queue);
        Assert.Equal(new CraftBillSettings("Stock", 3, 5, 4), job.Bill!.Settings);

        world.Commands.Enqueue(new AdjustCraftBill(site, id, -10) { Tick = world.Tick });
        world.ApplyPausedInterfaceCommands();

        Assert.Equal(new CraftBillSettings("Stock", 3, 0), job.Bill!.Settings);
        Assert.False(job.Bill.Active);
    }

    /// <summary>
    /// Stock bills use only this settlement's machine inventories, latch at the target and survive a save while latched.
    /// </summary>
    [Fact]
    public void Stock_crafting_bills_use_settlement_stock_and_save_their_resume_latch()
    {
        const string factionId = "204-gamedata.base";
        var db = Database();
        using var rig = new Rig(db, Constants, [Workshop, Workshop, Workshop], snapshots: true);
        var world = rig.World;
        world.Buildings.Find(rig.Sites[2])!.Town = 2;
        var worker = rig.Add(0, StatsEnumerated.Engineering, Unit, (Crop, 5));
        rig.Add(1, StatsEnumerated.Engineering, Unit, (Gadget, 10));
        world.RunTick();

        var craft = rig.Machine(0).Craft!;
        var neighbor = rig.Machine(1).Craft!;
        var away = rig.Machine(2).Craft!;
        neighbor.Done.Add(rig.Items.Create(Gadget, 2)!);
        away.Done.Add(rig.Items.Create(Gadget, 10)!);
        rig.Machine(1).Inputs[0].Count = 4;

        string site = rig.Sites[0];
        var id = Guid.NewGuid();
        var settings = new CraftBillSettings("Restock", 1, 3, 1);
        world.Commands.Enqueue(new QueueCraft(site, Gadget) { BillId = id, BillSettings = settings, Tick = world.Tick });
        world.ApplyPausedInterfaceCommands();
        Assert.True(craft.Queue[0].Bill!.Active);

        rig.Put(worker, Crop, 0, 0);
        world.Commands.Enqueue(new OperateOrder([worker], site) { Tick = world.Tick });
        for (int i = 0; i < 4000 && craft.Queue[0].Bill!.Active; i++) world.RunTick();

        Assert.False(craft.Queue[0].Bill!.Active);
        Assert.Equal(1, Assert.Single(craft.Done).Quantity);
        var view = world.Snapshot.Machines.Single(machine => machine.Site == site).Craft!;
        Assert.Equal(3, view.BaseStock[Gadget]);
        Assert.Equal(4, view.BaseStock[Water]);

        craft.Done.Clear();
        world.RunTick();
        Assert.False(craft.Queue[0].Bill!.Active);

        var builder = new Meitou.Data.Save.SaveBuilder(1);
        builder.AddFaction(factionId, "Nameless", true, 1000, []);
        builder.AddEmptyWorldState();
        Meitou.Simulation.Saving.BuildingSave.Write(builder.Game, world, factionId, 5);
        Meitou.Simulation.Saving.MachineSave.Write(builder.Game, world);
        string dir = Path.Combine(Path.GetTempPath(), "meitou-bills-" + Guid.NewGuid().ToString("N"));
        try
        {
            builder.Game.Write(dir);
            var save = Data.Save.SaveGame.Load(dir);
            using var back = new Rig(db, Constants, []);
            Meitou.Simulation.Saving.BuildingSave.Read(save, back.World, db, factionId, PlayerFaction);
            Meitou.Simulation.Saving.MachineSave.Read(save, back.World, back.Production, back.Items);
            var restored = back.World.Machines.Find(site)!;
            var saved = Assert.Single(restored.Craft!.Queue).Bill;
            Assert.Equal(new CraftBill(id, settings, StockPaused: true), saved);
            Assert.Equal((Crop, rig.Machine(0).Inputs[0].Count), (restored.Inputs[0].Item, restored.Inputs[0].Count));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        neighbor.Done[0].Quantity = 1;
        world.RunTick();
        Assert.True(craft.Queue[0].Bill!.Active);
    }

    /// <summary>
    /// A counted row moves the existing jobs together in either direction, retaining progress, critical rolls and input binding.
    /// </summary>
    [Fact]
    public void Moving_a_crafting_group_preserves_each_job_in_both_directions()
    {
        using var rig = new Rig(Database(), Constants, [Workshop], snapshots: true);
        var world = rig.World;
        world.RunTick();
        string site = rig.Sites[0];
        world.Commands.Enqueue(new QueueCraft(site, Gadget, 3) { Tick = world.Tick });
        world.ApplyPausedInterfaceCommands();
        var machine = rig.Machine(0);
        var craft = machine.Craft!;
        var originals = craft.Queue.ToArray();
        originals[0].Progress = 0.4f;
        originals[0].Critical = 1;
        var book = new CraftJob(originals[0].Recipe with { Option = originals[0].Option with { Item = Book }, Inputs = [new(Water, 1)] });
        craft.Queue.Add(book);
        long revision = craft.QueueRevision;

        world.Commands.Enqueue(new MoveCraft(site, 0, 3, [Gadget, Gadget, Gadget, Book])
            { Tick = world.Tick, Count = 3, ExpectedRevision = revision });
        world.ApplyPausedInterfaceCommands();

        Assert.Equal([book, .. originals], craft.Queue);
        Assert.Equal((Book, Water), (craft.Bound, machine.Inputs[0].Item));
        Assert.Equal((0.4f, 1), (originals[0].Progress, (int)originals[0].Critical));

        world.Commands.Enqueue(new MoveCraft(site, 1, 0, [Book, Gadget, Gadget, Gadget])
            { Tick = world.Tick, Count = 3, ExpectedRevision = craft.QueueRevision });
        world.ApplyPausedInterfaceCommands();

        Assert.Equal([.. originals, book], craft.Queue);
        Assert.Equal((Gadget, Crop), (craft.Bound, machine.Inputs[0].Item));
        Assert.Equal(revision + 2, craft.QueueRevision);
    }

    /// <summary>
    /// Group movement refuses invalid ranges, mixed recipes, a destination inside itself and revisions from before a queue mutation.
    /// </summary>
    [Theory]
    [InlineData(0, 2, 2, true)]
    public void Invalid_or_stale_crafting_group_moves_leave_the_queue_unchanged(int from, int to, int count, bool stale)
    {
        using var rig = new Rig(Database(), Constants, [Workshop], snapshots: true);
        var world = rig.World;
        world.RunTick();
        string site = rig.Sites[0];
        world.Commands.Enqueue(new QueueCraft(site, Gadget, 2) { Tick = world.Tick });
        world.ApplyPausedInterfaceCommands();
        var craft = rig.Machine(0).Craft!;
        craft.Queue.Add(new(craft.Queue[0].Recipe with { Option = craft.Queue[0].Option with { Item = Book } }));
        var before = craft.Queue.ToArray();
        long revision = craft.QueueRevision;

        world.Commands.Enqueue(new MoveCraft(site, from, to, [Gadget, Gadget, Book])
            { Tick = world.Tick, Count = count, ExpectedRevision = revision - (stale ? 1 : 0) });
        world.ApplyPausedInterfaceCommands();

        Assert.Equal(before, craft.Queue);
        Assert.Equal(revision, craft.QueueRevision);
    }

    /// <summary>
    /// A grouped cancel removes only its last copy and ignores an action from the old queue, preserving the active job's work.
    /// </summary>
    [Fact]
    public void Grouped_cancellation_preserves_active_work_and_rejects_a_stale_revision()
    {
        using var rig = new Rig(Database(), Constants, [Workshop], snapshots: true);
        var world = rig.World;
        world.RunTick();
        string site = rig.Sites[0];
        world.Commands.Enqueue(new QueueCraft(site, Gadget, 3) { Tick = world.Tick });
        world.ApplyPausedInterfaceCommands();
        var craft = rig.Machine(0).Craft!;
        var active = craft.Queue[0];
        active.Progress = 0.3f;
        long revision = craft.QueueRevision;

        world.Commands.Enqueue(new CancelCraft(site, 2) { Tick = world.Tick, ExpectedRevision = revision });
        world.ApplyPausedInterfaceCommands();
        world.Commands.Enqueue(new CancelCraft(site, 1) { Tick = world.Tick, ExpectedRevision = revision });
        world.ApplyPausedInterfaceCommands();

        Assert.Equal(2, craft.Queue.Count);
        Assert.Same(active, craft.Queue[0]);
        Assert.Equal(0.3f, active.Progress);
        Assert.Equal(revision + 1, craft.QueueRevision);
    }
}
